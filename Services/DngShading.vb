Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Die Abschattungskarte einer DNG (OpcodeList2, <see cref="DngGainMapService"/>), beiseitegelegt
    ''' statt auf die Rohdaten gerechnet. Nur fuer das Zusammenfuegen zu HDR.
    '''
    ''' WARUM: die Karte hellt die Ecken um ein bis zwei Blenden auf und schneidet dabei am Weiss des Sensors ab.
    ''' HDR entscheidet am Wert des Sensors, wo eine Aufnahme ausgebrannt ist und wie stark sie rauscht; am
    ''' aufgehellten Wert gaelte eine Ecke als ausgebrannt, die der Sensor gezeichnet hat, und in der dunkelsten
    ''' Aufnahme ginge ihre Zeichnung verloren. Die Aufnahmen werden deshalb ohne die Karte gemischt, und die der
    ''' Bezugsaufnahme kommt genau einmal auf das Ergebnis (HdrMergeService.MergeCore), wie die Vignettierung eines
    ''' Objektivprofils. Jeder andere Weg rechnet die Karte wie der Editor vor dem Demosaic ein.
    '''
    ''' NACH DEM DEMOSAIC gibt es drei Kanaele statt vier Stellen des Farbfilters: Rot und Blau nehmen die Karte
    ''' ihrer Stelle, Gruen das Mittel seiner beiden.</summary>
    Public NotInheritable Class DngShading

        ' Je Kanal die Stellen des Farbfilters mit verschiedenen Karten, je Stelle ihre Karten.
        Private ReadOnly _maps As DngGainMapService.GainMap()()()
        Private ReadOnly _activeWidth, _activeHeight, _flip As Integer
        ' Das ganze Bild in der Lage der Ausgabe, und wo dieses Bild darin liegt.
        Private ReadOnly _fullWidth, _fullHeight As Double
        Private ReadOnly _left, _top, _scale As Double

        Private Sub New(maps As DngGainMapService.GainMap()()(), activeWidth As Integer, activeHeight As Integer, flip As Integer,
                        fullWidth As Double, fullHeight As Double, left As Double, top As Double, scale As Double)
            _maps = maps
            _activeWidth = activeWidth
            _activeHeight = activeHeight
            _flip = flip
            _fullWidth = fullWidth
            _fullHeight = fullHeight
            _left = left
            _top = top
            _scale = scale
        End Sub

        ''' <summary>Aus den Karten einer Datei, fuer eine Ausgabe dieser Masse mit LibRaws Drehung
        ''' <paramref name="flip"/>. Nothing, wenn der Farbfilter kein Muster aus zwei mal zwei Stellen ist, eine
        ''' Karte in anderen Schritten liegt oder die Masse nicht zur ActiveArea passen (auf zwei Prozent).</summary>
        Friend Shared Function Create(source As DngGainMapService.GainMapSet, flip As Integer, width As Integer, height As Integer) As DngShading
            If source Is Nothing OrElse source.CfaPattern Is Nothing OrElse width < 2 OrElse height < 2 Then Return Nothing
            If source.Maps.Any(Function(m) m.RowPitch > 2 OrElse m.ColPitch > 2) Then Return Nothing
            Dim swap = (flip And 4) <> 0
            If Math.Abs(source.ActiveWidth / CDbl(If(swap, height, width)) - 1.0) > 0.02 OrElse
               Math.Abs(source.ActiveHeight / CDbl(If(swap, width, height)) - 1.0) > 0.02 Then Return Nothing
            Dim channels = Enumerable.Range(0, 3).Select(Function(i) New List(Of DngGainMapService.GainMap())()).ToArray()
            For row = 0 To 1
                For column = 0 To 1
                    Dim atRow = row, atColumn = column
                    Dim maps = source.Maps.Where(Function(m) (atRow + m.Top) Mod m.RowPitch = 0 AndAlso (atColumn + m.Left) Mod m.ColPitch = 0).ToArray()
                    Dim channel = channels(source.CfaPattern(row * 2 + column))
                    If Not channel.Any(Function(known) known.SequenceEqual(maps)) Then channel.Add(maps)
                Next
            Next
            If channels.Any(Function(c) c.Count = 0) Then Return Nothing
            Return New DngShading(channels.Select(Function(c) c.ToArray()).ToArray(), source.ActiveWidth, source.ActiveHeight, flip,
                                  width, height, 0, 0, 1)
        End Function

        ''' <summary>Dieselbe Karte fuer das um <paramref name="factor"/> verkleinerte Bild.</summary>
        Friend Function Reduced(factor As Integer) As DngShading
            Return New DngShading(_maps, _activeWidth, _activeHeight, _flip, _fullWidth, _fullHeight, _left, _top, _scale * factor)
        End Function

        ''' <summary>Dieselbe Karte fuer einen Ausschnitt, der bei diesem Bildpunkt beginnt.</summary>
        Friend Function Cropped(left As Integer, top As Integer) As DngShading
            Return New DngShading(_maps, _activeWidth, _activeHeight, _flip, _fullWidth, _fullHeight,
                                  _left + left * _scale, _top + top * _scale, _scale)
        End Function

        ''' <summary>Die Verstaerkung eines Kanals am Bildpunkt (x, y).</summary>
        Friend Function GainAt(x As Integer, y As Integer, channel As Integer) As Double
            Dim across = (_left + (x + 0.5) * _scale) / _fullWidth
            Dim down = (_top + (y + 0.5) * _scale) / _fullHeight
            ' Zurueck in die Lage des Sensors, wie LibRaws flip_index.
            Dim v = If((_flip And 4) <> 0, across, down), h = If((_flip And 4) <> 0, down, across)
            If (_flip And 2) <> 0 Then v = 1.0 - v
            If (_flip And 1) <> 0 Then h = 1.0 - h
            Dim sites = _maps(channel)
            Dim sum = 0.0
            For i = 0 To sites.Length - 1
                Dim gain = 1.0
                For Each map In sites(i)
                    ' Eine Stelle weiter als ihr Bereich: die Karten der anderen Stellen beginnen dort.
                    If v * _activeHeight < map.Top - 1 OrElse v * _activeHeight >= map.Bottom + 1 OrElse
                       h * _activeWidth < map.Left - 1 OrElse h * _activeWidth >= map.Right + 1 Then Continue For
                    gain *= DngGainMapService.BilinearAt(map, DngGainMapService.MapIndex(v, map.OriginV, map.SpacingV, map.PointsV),
                                                         DngGainMapService.MapIndex(h, map.OriginH, map.SpacingH, map.PointsH), 0)
                Next
                sum += gain
            Next
            Return sum / sites.Length
        End Function

        ''' <summary>Rechnet die Karte auf Kamera-RGB (<paramref name="inverse"/>: wieder heraus). Wo
        ''' <paramref name="drawn"/> 0 ist, hat keine Aufnahme gezeichnet: dort steigen alle Kanaele gleich, sonst
        ''' bekaeme das Weiss den Farbstich, den die Karte an gezeichneten Stellen ausgleicht.</summary>
        Friend Sub Apply(pixels As Single(), width As Integer, height As Integer, parallel As ParallelOptions,
                         Optional inverse As Boolean = False, Optional drawn As Byte() = Nothing)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim o = p * 3
                        Dim green = GainAt(x, y, 1)
                        Dim even = drawn IsNot Nothing AndAlso drawn(p) = 0
                        Dim red = If(even, green, GainAt(x, y, 0)), blue = If(even, green, GainAt(x, y, 2))
                        If inverse Then
                            red = 1.0 / red : green = 1.0 / green : blue = 1.0 / blue
                        End If
                        pixels(o) = CSng(pixels(o) * red)
                        pixels(o + 1) = CSng(pixels(o + 1) * green)
                        pixels(o + 2) = CSng(pixels(o + 2) * blue)
                    Next
                End Sub)
        End Sub
    End Class

End Namespace
