Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Das sichtbare Mosaik einer RAW, wie LibRaw es ausgepackt hat, samt den Pegeln,
    ''' mit denen LibRaw danach rechnet: ein gewoehnliches Bayer-Mosaik oder Fujis 6x6-Muster
    ''' (X-Trans). Eine Kopie: das Entrauschen auf dem Mosaik (DenoiseModelServiceMosaic.vb) laeuft,
    ''' waehrend LibRaw laengst wieder geschlossen ist.
    '''
    ''' Normiert wird (roh - Schwarz) / (Weiss - Schwarz), ohne Weissabgleich. Schwarz gilt je STELLE:
    ''' Grundwert, Wert je Farbe und ein sich wiederholendes Muster, wie in LibRaws Schwarzabzug.
    ''' Gehalten werden nur die Rohwerte (zwei Byte je Stelle); normiert wird beim Lesen. Als
    ''' Gleitkommabilder waeren Wert, Schwarz und Bereich das Sechsfache.</summary>
    Friend NotInheritable Class SensorMosaic

        ''' <summary>Breite und Hoehe in Sensorlage, also vor LibRaws Drehung.</summary>
        Public ReadOnly Width As Integer
        Public ReadOnly Height As Integer
        ''' <summary>Die Rohwerte, Zeile an Zeile ohne Rand.</summary>
        Public ReadOnly Samples As UShort()
        ''' <summary>LibRaws Drehung: 4 vertauscht die Achsen, 2 spiegelt die Zeilen, 1 die Spalten.</summary>
        Public ReadOnly Flip As Integer
        ''' <summary>Zeile und Spalte der ersten roten Stelle, je 0 oder 1. Nur Bayer.</summary>
        Public ReadOnly RedRow As Integer
        Public ReadOnly RedColumn As Integer
        ''' <summary>Fujis 6x6-Muster statt Bayer?</summary>
        Public ReadOnly IsXTrans As Boolean
        ''' <summary>Zeile und Spalte (je 0 bis 5), ab der das X-Trans-Muster dieser Datei das
        ''' <see cref="CanonicalXTrans"/> ist. Dort beginnt jede Kachel des Netzes. Nur X-Trans.</summary>
        Public ReadOnly PatternRow As Integer
        Public ReadOnly PatternColumn As Integer

        ''' <summary>Das X-Trans-Muster, wie das Netz es in jeder Kachel sieht (0 Rot, 1 Gruen, 2 Blau),
        ''' sechs Zeilen zu sechs Spalten.</summary>
        Public Shared ReadOnly CanonicalXTrans As Integer() = {
            1, 2, 1, 1, 0, 1,
            0, 1, 0, 2, 1, 2,
            1, 2, 1, 1, 0, 1,
            1, 0, 1, 1, 2, 1,
            2, 1, 2, 0, 1, 0,
            1, 0, 1, 1, 2, 1}

        Private ReadOnly _periodY As Integer
        Private ReadOnly _periodX As Integer
        ''' Schwarz und Bereich je Stelle, einmal je Wiederholung von Farbmuster und Schwarzmuster.
        Private ReadOnly _black As Single()
        Private ReadOnly _range As Single()
        ''' Nur X-Trans: die Farbe je Stelle des 6x6-Musters dieser Datei, und je Stelle des Musters die
        ''' gleichfarbigen Nachbarn im Feld 5x5 sowie je Richtung die Stellen fuer den Schein
        ''' (IsSingleBrightSite), als Paare aus Zeilen- und Spaltenversatz.
        Private ReadOnly _colors As Integer()
        Private ReadOnly _sameColor As Integer()()
        Private ReadOnly _glow As Integer()()()

        Private Sub New(width As Integer, height As Integer, samples As UShort(), flip As Integer,
                        redRow As Integer, redColumn As Integer, colors As Integer(), patternRow As Integer, patternColumn As Integer,
                        periodY As Integer, periodX As Integer, black As Single(), range As Single())
            Me.Width = width
            Me.Height = height
            Me.Samples = samples
            Me.Flip = flip
            Me.RedRow = redRow
            Me.RedColumn = redColumn
            _periodY = periodY
            _periodX = periodX
            _black = black
            _range = range
            If colors Is Nothing Then Return
            IsXTrans = True
            _colors = colors
            Me.PatternRow = patternRow
            Me.PatternColumn = patternColumn
            _sameColor = New Integer(35)() {}
            _glow = New Integer(35)()() {}
            For py = 0 To 5
                For px = 0 To 5
                    Dim own = ColorAt(py, px)
                    Dim same As New List(Of Integer)
                    For dy = -2 To 2
                        For dx = -2 To 2
                            If (dy <> 0 OrElse dx <> 0) AndAlso ColorAt(py + 6 + dy, px + 6 + dx) = own Then
                                same.Add(dy)
                                same.Add(dx)
                            End If
                        Next
                    Next
                    _sameColor(py * 6 + px) = same.ToArray()
                    ' Je direkter Nachbar die Stellen seiner Farbe im Feld 3x3 um den Punkt drei Schritte
                    ' weiter aussen; jedes Feld 3x3 des Musters traegt jede Farbe.
                    Dim directions As New List(Of Integer())
                    For dy = -1 To 1
                        For dx = -1 To 1
                            If dy = 0 AndAlso dx = 0 Then Continue For
                            Dim nearColor = ColorAt(py + 6 + dy, px + 6 + dx)
                            Dim sites As New List(Of Integer)
                            For wy = -1 To 1
                                For wx = -1 To 1
                                    If ColorAt(py + 6 + 3 * dy + wy, px + 6 + 3 * dx + wx) = nearColor Then
                                        sites.Add(3 * dy + wy)
                                        sites.Add(3 * dx + wx)
                                    End If
                                Next
                            Next
                            directions.Add(sites.ToArray())
                        Next
                    Next
                    _glow(py * 6 + px) = directions.ToArray()
                Next
            Next
        End Sub

        ''' <summary>Das Mosaik aus Rohwerten und Pegeln, oder Nothing mit Grund, wenn es keines ist,
        ''' auf dem das Netz rechnen kann.</summary>
        ''' <param name="filters">LibRaws Farbmuster (iparams.filters).</param>
        ''' <param name="black">Grundwert des Schwarzpunkts.</param>
        ''' <param name="blackPerColor">Aufschlag je Farbe, vier Werte.</param>
        ''' <param name="blackPattern">Aufschlag je Stelle, <paramref name="patternRows"/> mal
        ''' <paramref name="patternColumns"/> Werte, oder Nothing.</param>
        ''' <param name="white">Der rohe Weisspunkt; gilt nur ohne <paramref name="fixedRange"/>.</param>
        ''' <param name="fixedRange">Tonumfang ueber dem Schwarzpunkt (params.user_sat), 0 fuer keinen.</param>
        Public Shared Function Create(width As Integer, height As Integer, samples As UShort(), filters As UInteger, flip As Integer,
                                      black As Integer, blackPerColor As Integer(),
                                      blackPattern As Integer(), patternRows As Integer, patternColumns As Integer,
                                      white As Integer, fixedRange As Integer, ByRef reason As String) As SensorMosaic
            reason = ""
            Dim redRow = 0, redColumn = 0
            If Not TryBayerPhase(filters, redRow, redColumn) Then
                reason = $"Muster {filters:X8} ist kein gewoehnliches Bayer-Muster"
                Return Nothing
            End If
            Dim periodY = 0, periodX = 0
            Dim blacks As Single() = Nothing, ranges As Single() = Nothing
            If Not TryLevels(2, Function(y, x) FilterIndex(filters, y, x), black, blackPerColor, blackPattern, patternRows, patternColumns,
                             white, fixedRange, periodY, periodX, blacks, ranges, reason) Then Return Nothing
            Return New SensorMosaic(width, height, samples, flip, redRow, redColumn, Nothing, 0, 0, periodY, periodX, blacks, ranges)
        End Function

        ''' <summary>Dasselbe fuer Fujis 6x6-Muster. <paramref name="pattern"/> sind LibRaws 36 Farben
        ''' (iparams.xtrans, 0 Rot, 1 Gruen, 2 Blau) fuer den sichtbaren Bereich. Nothing mit Grund, wenn
        ''' das Muster nicht das bekannte X-Trans-Muster in irgendeiner Lage ist.</summary>
        Public Shared Function CreateXTrans(width As Integer, height As Integer, samples As UShort(), pattern As Integer(), flip As Integer,
                                            black As Integer, blackPerColor As Integer(),
                                            blackPattern As Integer(), patternRows As Integer, patternColumns As Integer,
                                            white As Integer, fixedRange As Integer, ByRef reason As String) As SensorMosaic
            reason = ""
            Dim row = 0, column = 0
            If Not TryXTransPhase(pattern, row, column) Then
                reason = "das 6x6-Muster ist nicht das bekannte X-Trans-Muster"
                Return Nothing
            End If
            Dim colors = CType(pattern.Clone(), Integer())
            Dim periodY = 0, periodX = 0
            Dim blacks As Single() = Nothing, ranges As Single() = Nothing
            If Not TryLevels(6, Function(y, x) colors((y Mod 6) * 6 + x Mod 6), black, blackPerColor, blackPattern, patternRows, patternColumns,
                             white, fixedRange, periodY, periodX, blacks, ranges, reason) Then Return Nothing
            Return New SensorMosaic(width, height, samples, flip, 0, 0, colors, row, column, periodY, periodX, blacks, ranges)
        End Function

        ''' <summary>Schwarz und Bereich je Stelle ueber eine Wiederholung von Farbmuster (Kante
        ''' <paramref name="colorPeriod"/>) und Schwarzmuster.</summary>
        Private Shared Function TryLevels(colorPeriod As Integer, colorIndex As Func(Of Integer, Integer, Integer),
                                          black As Integer, blackPerColor As Integer(),
                                          blackPattern As Integer(), patternRows As Integer, patternColumns As Integer,
                                          white As Integer, fixedRange As Integer,
                                          ByRef periodY As Integer, ByRef periodX As Integer,
                                          ByRef blacks As Single(), ByRef ranges As Single(), ByRef reason As String) As Boolean
            Dim hasPattern = blackPattern IsNot Nothing AndAlso patternRows > 0 AndAlso patternColumns > 0
            periodY = If(hasPattern, CommonPeriod(colorPeriod, patternRows), colorPeriod)
            periodX = If(hasPattern, CommonPeriod(colorPeriod, patternColumns), colorPeriod)
            blacks = New Single(periodY * periodX - 1) {}
            ranges = New Single(periodY * periodX - 1) {}
            For y = 0 To periodY - 1
                For x = 0 To periodX - 1
                    Dim site = black + blackPerColor(colorIndex(y, x))
                    If hasPattern Then site += blackPattern((y Mod patternRows) * patternColumns + x Mod patternColumns)
                    Dim range = If(fixedRange > 0, fixedRange, white - site)
                    If range <= 0 Then
                        reason = $"Weisspunkt {white} liegt nicht ueber dem Schwarzpunkt {site}"
                        Return False
                    End If
                    blacks(y * periodX + x) = site
                    ranges(y * periodX + x) = range
                Next
            Next
            Return True
        End Function

        ''' <summary>Die kleinste Laenge, nach der sich Farbmuster und Schwarzmuster gemeinsam
        ''' wiederholen.</summary>
        Private Shared Function CommonPeriod(colorPeriod As Integer, length As Integer) As Integer
            Dim a = colorPeriod, b = length
            While b <> 0
                Dim t = a Mod b
                a = b
                b = t
            End While
            Return (colorPeriod \ a) * length
        End Function

        ''' <summary>Ab welcher Zeile und Spalte (je 0 bis 5) das Muster das <see cref="CanonicalXTrans"/>
        ''' ist; die erste Lage in der Reihenfolge Zeile, dann Spalte. Das Muster ist um drei Zeilen und
        ''' drei Spalten verschoben dasselbe, es gibt also immer zwei Lagen; genommen wird wie im
        ''' Messprogramm die erste, davon haengt die Lage der Kacheln ab.</summary>
        Public Shared Function TryXTransPhase(pattern As Integer(), ByRef row As Integer, ByRef column As Integer) As Boolean
            If pattern Is Nothing OrElse pattern.Length <> 36 Then Return False
            For dy = 0 To 5
                For dx = 0 To 5
                    Dim same = True
                    For i = 0 To 5
                        For j = 0 To 5
                            If pattern(((dy + i) Mod 6) * 6 + (dx + j) Mod 6) <> CanonicalXTrans(i * 6 + j) Then
                                same = False
                                Exit For
                            End If
                        Next
                        If Not same Then Exit For
                    Next
                    If same Then
                        row = dy
                        column = dx
                        Return True
                    End If
                Next
            Next
            Return False
        End Function

        ''' <summary>LibRaws Farbnummer einer Stelle: 0 Rot, 1 Gruen, 2 Blau, 3 das zweite Gruen.</summary>
        Private Shared Function FilterIndex(filters As UInteger, y As Integer, x As Integer) As Integer
            Return CInt((filters >> ((((y << 1) And 14) Or (x And 1)) << 1)) And 3UI)
        End Function

        ''' <summary>Ist das Muster EIN 2x2-Feld aus Rot, zweimal Gruen und Blau, und wo steht Rot?
        ''' LibRaws Muster reicht ueber acht Zeilen. Nur wenn sich dasselbe Feld darin viermal
        ''' wiederholt und die Gruenen ueber Eck liegen, ist es ein gewoehnlicher Bayer-Sensor. Ein
        ''' Vierfach-Bayer (2x2 gleiche Stellen) und jedes andere Muster faellt hier heraus.</summary>
        Public Shared Function TryBayerPhase(filters As UInteger, ByRef redRow As Integer, ByRef redColumn As Integer) As Boolean
            Dim field = CULng(filters And &HFFUI)
            If field * &H1010101UL <> CULng(filters) Then Return False
            For y = 0 To 1
                For x = 0 To 1
                    If FilterIndex(filters, y, x) = 0 AndAlso FilterIndex(filters, y Xor 1, x Xor 1) = 2 AndAlso
                       (FilterIndex(filters, y, x Xor 1) And 1) = 1 AndAlso (FilterIndex(filters, y Xor 1, x) And 1) = 1 Then
                        redRow = y
                        redColumn = x
                        Return True
                    End If
                Next
            Next
            Return False
        End Function

        ''' <summary>0 Rot, 1 Gruen, 2 Blau. Nicht fuer negative Stellen.</summary>
        Public Function ColorAt(y As Integer, x As Integer) As Integer
            If _colors IsNot Nothing Then Return _colors((y Mod 6) * 6 + x Mod 6)
            Return ((y Xor RedRow) And 1) + ((x Xor RedColumn) And 1)
        End Function

        ''' <summary>Der normierte Wert einer Stelle, NICHT geklemmt: unter Schwarz ist er negativ.</summary>
        Public Function ValueAt(y As Integer, x As Integer) As Single
            Dim level = (y Mod _periodY) * _periodX + x Mod _periodX
            Return (CSng(Samples(y * Width + x)) - _black(level)) / _range(level)
        End Function

        ''' <summary>Steht diese helle Stelle ALLEIN, ist sie also ein heisser Pixel und kein Licht? Ein echtes
        ''' Licht trifft durch das Objektiv immer mehrere Stellen, auch die der anderen Farben.
        ''' Allein heisst: die acht direkten Nachbarn und die acht gleichfarbigen im Abstand zwei bleiben
        ''' unter einem Viertel ihres Werts, und die direkten liegen im Mittel hoechstens 0,02 ueber den
        ''' Stellen ihrer Farbe zwei Schritte weiter aussen. Ohne die zweite Bedingung gingen kleine
        ''' scharfe Glanzpunkte mit: ihr Schein hebt die Nachbarn, ein heisser Pixel nicht. Im Zweifel
        ''' und am aeussersten Rand False.
        '''
        ''' X-TRANS: dieselbe Regel mit den gleichfarbigen Nachbarn aus dem 6x6-Muster. Statt der acht im
        ''' Abstand zwei zaehlen alle gleichfarbigen im Feld 5x5 (bei Rot und Blau fuenf, bei Gruen zwoelf
        ''' oder sechzehn), und der Schein misst jeden direkten Nachbarn gegen das Mittel seiner Farbe im
        ''' Feld 3x3 drei Schritte weiter aussen: in derselben Richtung liegt dort nicht immer eine Stelle
        ''' seiner Farbe, im Feld 3x3 immer.</summary>
        Public Function IsSingleBrightSite(y As Integer, x As Integer) As Boolean
            If _colors IsNot Nothing Then Return IsSingleBrightXTransSite(y, x)
            If y < 3 OrElse x < 3 OrElse y >= Height - 3 OrElse x >= Width - 3 Then Return False
            Dim limit = 0.25F * ValueAt(y, x)
            Dim lift = 0.0F
            For dy = -1 To 1
                For dx = -1 To 1
                    If dy = 0 AndAlso dx = 0 Then Continue For
                    Dim near = ValueAt(y + dy, x + dx)
                    If near >= limit OrElse ValueAt(y + 2 * dy, x + 2 * dx) >= limit Then Return False
                    lift += near - ValueAt(y + 3 * dy, x + 3 * dx)
                Next
            Next
            Return lift < 8.0F * 0.02F
        End Function

        Private Function IsSingleBrightXTransSite(y As Integer, x As Integer) As Boolean
            If y < 4 OrElse x < 4 OrElse y >= Height - 4 OrElse x >= Width - 4 Then Return False
            Dim limit = 0.25F * ValueAt(y, x)
            Dim phase = (y Mod 6) * 6 + x Mod 6
            Dim same = _sameColor(phase)
            For k = 0 To same.Length - 1 Step 2
                If ValueAt(y + same(k), x + same(k + 1)) >= limit Then Return False
            Next
            Dim glow = _glow(phase)
            Dim lift = 0.0F
            Dim direction = 0
            For dy = -1 To 1
                For dx = -1 To 1
                    If dy = 0 AndAlso dx = 0 Then Continue For
                    Dim near = ValueAt(y + dy, x + dx)
                    If near >= limit Then Return False
                    Dim sites = glow(direction)
                    Dim outer = 0.0F
                    For k = 0 To sites.Length - 1 Step 2
                        outer += ValueAt(y + sites(k), x + sites(k + 1))
                    Next
                    lift += near - outer / (sites.Length \ 2)
                    direction += 1
                Next
            Next
            Return lift < 8.0F * 0.02F
        End Function

        ''' <summary>Der Wert, den die gleichfarbigen Nachbarn einer Stelle nahelegen: bei Bayer die acht
        ''' im Abstand zwei, bei X-Trans alle im Feld 5x5. Nicht fuer die zwei aeussersten Zeilen und
        ''' Spalten.</summary>
        Public Function SameColorMean(y As Integer, x As Integer) As Single
            If _colors IsNot Nothing Then
                Dim same = _sameColor((y Mod 6) * 6 + x Mod 6)
                Dim total = 0.0F
                For k = 0 To same.Length - 1 Step 2
                    total += ValueAt(y + same(k), x + same(k + 1))
                Next
                Return total / (same.Length \ 2)
            End If
            Dim sum = 0.0F
            For dy = -2 To 2 Step 2
                For dx = -2 To 2 Step 2
                    If dy <> 0 OrElse dx <> 0 Then sum += ValueAt(y + dy, x + dx)
                Next
            Next
            Return sum / 8.0F
        End Function

        ''' <summary>Eine ganze Zeile normiert, mit <paramref name="clamped"/> unten bei 0 geklemmt, wie das
        ''' Netz sie sieht.</summary>
        Public Sub ReadRow(y As Integer, target As Single(), offset As Integer, clamped As Boolean)
            Dim source = y * Width
            Dim levelRow = (y Mod _periodY) * _periodX
            Dim column = 0
            For x = 0 To Width - 1
                Dim level = levelRow + column
                Dim value = (CSng(Samples(source + x)) - _black(level)) / _range(level)
                target(offset + x) = If(clamped, MathF.Max(0.0F, value), value)
                column += 1
                If column = _periodX Then column = 0
            Next
        End Sub

        ''' <summary>Ein normierter Wert zurueck als Rohwert dieser Stelle.</summary>
        Public Function ToSample(y As Integer, x As Integer, value As Single) As UShort
            Dim level = (y Mod _periodY) * _periodX + x Mod _periodX
            Dim raw = MathF.Round(value * _range(level) + _black(level))
            If Not raw > 0.0F Then Return 0US
            If raw >= 65535.0F Then Return 65535US
            Return CUShort(raw)
        End Function

        ''' <summary>Breite und Hoehe nach LibRaws Drehung, also die des entwickelten Bildes.</summary>
        Public ReadOnly Property OrientedWidth As Integer
            Get
                Return If((Flip And 4) <> 0, Height, Width)
            End Get
        End Property

        Public ReadOnly Property OrientedHeight As Integer
            Get
                Return If((Flip And 4) <> 0, Width, Height)
            End Get
        End Property

        ''' <summary>Die Mittel des Mosaiks je 16er Zelle des entwickelten (gedrehten) Bildes und je
        ''' Farbe, UNGEKLEMMT. Daran holt der Abgleich nach dem Netz die Helligkeit grober Flaechen
        ''' zurueck (DenoiseModelServiceMosaicLevels.vb): ein Mittel ueber das Mosaik kennt die
        ''' Anhebung nicht, die das Klemmen unter Schwarz in tiefen Schatten erzeugt.</summary>
        Public Function CollectCells() As MosaicCells
            Dim cells As New MosaicCells(OrientedWidth, OrientedHeight)
            Dim swapped = (Flip And 4) <> 0, mirrorRows = (Flip And 2) <> 0, mirrorColumns = (Flip And 1) <> 0
            Parallel.For(0, cells.GridHeight,
                Sub(by)
                    For oy = by * MosaicCells.Edge To Math.Min(cells.Height, (by + 1) * MosaicCells.Edge) - 1
                        For ox = 0 To cells.Width - 1
                            Dim y = If(swapped, ox, oy)
                            Dim x = If(swapped, oy, ox)
                            If mirrorRows Then y = Height - 1 - y
                            If mirrorColumns Then x = Width - 1 - x
                            Dim i = (by * cells.GridWidth + ox \ MosaicCells.Edge) * 3 + ColorAt(y, x)
                            Dim v = ValueAt(y, x)
                            cells.Sum(i) += v
                            cells.Count(i) += 1
                            If v < 0.0F Then cells.BelowBlack(i) += 1
                        Next
                    Next
                End Sub)
            Return cells
        End Function

    End Class

    ''' <summary>Summen des Mosaiks je Zelle und Farbe (<see cref="SensorMosaic.CollectCells"/>).</summary>
    Friend NotInheritable Class MosaicCells

        ''' <summary>Kantenlaenge einer Zelle in Bildpunkten.</summary>
        Public Const Edge As Integer = 16

        Public ReadOnly Width As Integer
        Public ReadOnly Height As Integer
        Public ReadOnly GridWidth As Integer
        Public ReadOnly GridHeight As Integer
        Public ReadOnly Sum As Double()
        Public ReadOnly Count As Integer()
        ''' <summary>Wie viele Stellen der Zelle unter dem Schwarzpunkt liegen.</summary>
        Public ReadOnly BelowBlack As Integer()

        Public Sub New(width As Integer, height As Integer)
            Me.Width = width
            Me.Height = height
            GridWidth = (width + Edge - 1) \ Edge
            GridHeight = (height + Edge - 1) \ Edge
            Dim cells = GridWidth * GridHeight
            Sum = New Double(cells * 3 - 1) {}
            Count = New Integer(cells * 3 - 1) {}
            BelowBlack = New Integer(cells * 3 - 1) {}
        End Sub

        ''' <summary>Das Mittel, oder NaN fuer eine Zelle ohne Stelle dieser Farbe (nur in einem
        ''' Randstreifen von einem Punkt moeglich).</summary>
        Public Function Mean(cell As Integer, color As Integer) As Double
            Dim n = Count(cell * 3 + color)
            Return If(n > 0, Sum(cell * 3 + color) / n, Double.NaN)
        End Function

    End Class

End Namespace
