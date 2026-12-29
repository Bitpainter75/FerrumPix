Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ' Dunst an Raendern zur Transparenz (ImageAdjustments.TransparentEdgeModel, Fassung 1).
    '
    ' Der Dunst schaetzt aus dem dunkelsten Punkt einer Umgebung. Leere Bildpunkte zaehlen in der
    ' Fassung 0 als Schwarz: der Rand eines freigestellten Motivs gilt als klar, und das Entfernen wirkt
    ' dort zu schwach, das Hinzufuegen auch. Auffuellen wie bei den anderen Stufen
    ' (ImageProcessorTransparentEdge.vb) hilft hier nicht: die Fuellung ist glatt, hat keine dunklen
    ' Einzelpunkte und gilt selbst als dunstig.
    '
    ' In der Fassung 1 zaehlt deshalb nur, was deckt, wie ueber den Bildrand hinaus auch nichts zaehlt:
    ' - die Zellmittel sind nach Deckkraft gewichtet,
    ' - Zellen, die kaum decken, haben das Gewicht 0: Minimum, Dunstlicht und Mittelungen lassen sie aus,
    ' - die fertige Karte laeuft vom Rand in diese Zellen weiter, denn der Rand liest beim Vergroessern
    '   seine Nachbarzellen mit.
    ' Raster, Reichweiten und die Zahl der dunstigsten Zellen richten sich nach der gedeckten Flaeche statt
    ' nach dem Bild (ImageProcessorTransparentExtent.vb): auf wie viel leerer Ebene ein Objekt liegt,
    ' aendert seinen Dunst nicht. Ein deckendes Bild bekommt kein Gewicht (Nothing) und rechnet wie
    ' immer.
    Partial Public Class ImageProcessor

        ''' <summary>Unter diesem Anteil der groessten Deckung zaehlt eine Zelle nicht: ihre Farbe
        ''' kaeme aus wenigen oder stark gerundeten Bildpunkten. Kein glatter Bruch, damit eine
        ''' genau zu einem Viertel gedeckte Zelle auf Prozessor und Karte gleich entschieden wird.</summary>
        Private Const HazeCellMinimumCoverage As Double = 0.249

        ''' <summary>Hoechstens so viele Zellen hat das Raster eines Bilds mit Transparenz; mehr als die 512
        ''' mal 512 eines deckenden entstehen, wenn wenig Flaeche weit verstreut liegt.</summary>
        Private Const CoveredHazeMaxCells As Double = 4194304.0
        ''' <summary>Zellgroessen je Verdopplung.</summary>
        Private Const CoveredHazeCellSteps As Double = 4.0

        ''' <summary>Die Deckung je Zelle (0 bis 1) und die Kanten der gedeckten Flaeche in Zellen.</summary>
        Private NotInheritable Class HazeCoverage
            Public ReadOnly Cells As Double()
            Public ReadOnly LongCells As Double
            Public ReadOnly ShortCells As Double

            Public Sub New(cells As Double(), longCells As Double, shortCells As Double)
                Me.Cells = cells
                Me.LongCells = longCells
                Me.ShortCells = shortCells
            End Sub
        End Class

        ''' <summary>Die Kante einer Zelle in Bildpunkten: die lange Kante der gedeckten Flaeche hat
        ''' rund DehazeWorkMaxDimension Zellen, wie die eines deckenden Bilds. In festen Stufen: ein
        ''' anderes Raster aendert die Schaetzung an jeder feinen Einzelheit ein wenig, und so bleibt es
        ''' stehen, solange die gedeckte Flaeche nur um ein paar Prozent waechst.</summary>
        Private Shared Function CoveredHazeCellEdge(width As Integer, height As Integer, area As TransparentEdgeArea) As Double
            Dim wanted = Math.Pow(2.0, Math.Round(CoveredHazeCellSteps * Math.Log2(Math.Max(1.0, area.LongEdge / DehazeWorkMaxDimension))) / CoveredHazeCellSteps)
            Dim least = Math.Sqrt(CDbl(width) * height / CoveredHazeMaxCells)
            If least <= wanted Then Return wanted
            Return Math.Pow(2.0, Math.Ceiling(CoveredHazeCellSteps * Math.Log2(least)) / CoveredHazeCellSteps)
        End Function

        ''' <summary>Das Raster der Zellmittel ueber dem Ausschnitt um die gedeckte Flaeche.</summary>
        Private Shared Function CoveredHazeCellGrid(width As Integer, height As Integer, area As TransparentEdgeArea) As (Width As Integer, Height As Integer)
            Dim edge = CoveredHazeCellEdge(width, height, area)
            Return (Math.Max(1, CInt(Math.Round(width / edge))), Math.Max(1, CInt(Math.Round(height / edge))))
        End Function

        Private Shared Function NewHazeCoverage(cells As Double(), width As Integer, height As Integer, area As TransparentEdgeArea) As HazeCoverage
            Dim edge = CoveredHazeCellEdge(width, height, area)
            Return New HazeCoverage(cells, area.LongEdge / edge, area.ShortEdge / edge)
        End Function

        ''' <summary>Wie HazeCellMeans, nach Deckkraft gewichtet, dazu je Zelle die Deckung (0 bis 1).
        ''' Summiert werden die vormultiplizierten Bytes, wie auf der Karte
        ''' (CoveredHazeCellMeansOnGpu).</summary>
        Private Shared Sub CoveredHazeCellMeans(buf As Byte(), stride As Integer, ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                                width As Integer, height As Integer, area As TransparentEdgeArea,
                                                ByRef lw As Integer, ByRef lh As Integer,
                                                ByRef lowR As Double(), ByRef lowG As Double(), ByRef lowB As Double(),
                                                ByRef lowOwn As Double(), ByRef coverage As HazeCoverage)
            Dim grid = CoveredHazeCellGrid(width, height, area)
            Dim cw = grid.Width, ch = grid.Height
            Dim count = cw * ch
            Dim r(count - 1) As Double, g(count - 1) As Double, b(count - 1) As Double, own(count - 1) As Double, cover(count - 1) As Double
            ForEachRow(cw, ch,
                Sub(ly)
                    Dim y0 = CInt(CLng(ly) * height \ ch)
                    Dim y1 = Math.Max(y0 + 1, CInt(CLng(ly + 1) * height \ ch))
                    For lx = 0 To cw - 1
                        Dim x0 = CInt(CLng(lx) * width \ cw)
                        Dim x1 = Math.Max(x0 + 1, CInt(CLng(lx + 1) * width \ cw))
                        Dim sr = 0L, sg = 0L, sb = 0L, so = 0L, sa = 0L
                        For y = y0 To y1 - 1
                            For x = x0 To x1 - 1
                                Dim o = y * stride + x * 4
                                Dim cr = CInt(buf(o + ri)), cg = CInt(buf(o + gi)), cb = CInt(buf(o + bi))
                                sr += cr : sg += cg : sb += cb : so += Math.Min(cr, Math.Min(cg, cb)) : sa += buf(o + ai)
                            Next
                        Next
                        Dim i = ly * cw + lx
                        Dim weight = CDbl(Math.Max(1L, sa))
                        r(i) = sr / weight : g(i) = sg / weight : b(i) = sb / weight : own(i) = so / weight
                        cover(i) = sa / (255.0 * (y1 - y0) * (x1 - x0))
                    Next
                End Sub)
            lw = cw : lh = ch
            lowR = r : lowG = g : lowB = b : lowOwn = own : coverage = NewHazeCoverage(cover, width, height, area)
        End Sub

        ''' <summary>Das Gewicht je Zelle aus ihrer Deckung: 0, wenn sie nicht zaehlt. Nothing fuer ein
        ''' deckendes Bild (<paramref name="coverage"/> Nothing).</summary>
        Private Shared Function HazeCellWeights(coverage As HazeCoverage) As Double()
            If coverage Is Nothing Then Return Nothing
            Dim least = coverage.Cells.Max() * HazeCellMinimumCoverage
            Return coverage.Cells.Select(Function(c) If(c > least, c, 0.0)).ToArray()
        End Function

        ''' <summary>Ein Radius in Zellen: ganz bei einem deckenden Bild, sonst mit Bruchteil. Jeder Strich
        ''' aendert die gedeckte Flaeche ein wenig, und mit ganzen Radien spraenge der Dunst dabei hin und
        ''' wieder im ganzen Bild.</summary>
        Private Shared Function HazeRadius(value As Double, weight As Double()) As Double
            Return Math.Max(1.0, If(weight Is Nothing, Math.Round(value), value))
        End Function

        ''' <summary>Wie viele Zellen zaehlen; ohne Gewicht alle.</summary>
        Private Shared Function CountedHazeCells(count As Integer, weight As Double()) As Integer
            Return If(weight Is Nothing, count, weight.Count(Function(w) w > 0))
        End Function

        ''' <summary>Setzt Zellen ohne Gewicht so, dass MinFilter sie nie nimmt.</summary>
        Private Shared Sub ExcludeFromMinimum(values As Double(), weight As Double())
            If weight Is Nothing Then Return
            For i = 0 To values.Length - 1
                If weight(i) <= 0 Then values(i) = Double.MaxValue
            Next
        End Sub

        ''' <summary>Die Zellen mit dem hoechsten Wert in <paramref name="dark"/>, hoechstens
        ''' <paramref name="taken"/>, ohne solche ohne Gewicht.</summary>
        Private Shared Function HaziestCells(dark As Double(), taken As Integer, weight As Double()) As Integer()
            ' Sortiert werden nur die Zellen ab dem Fach, in dem die letzte gesuchte liegt.
            Const bins As Integer = 1024
            Dim highest = 0.0
            For i = 0 To dark.Length - 1
                If (weight Is Nothing OrElse weight(i) > 0) AndAlso dark(i) > highest Then highest = dark(i)
            Next
            Dim scale = If(highest > 0, (bins - 1) / highest, 0.0)
            Dim counts(bins - 1) As Integer
            For i = 0 To dark.Length - 1
                If weight Is Nothing OrElse weight(i) > 0 Then counts(HazeBin(dark(i), scale)) += 1
            Next
            Dim lowest = bins - 1, found = counts(lowest)
            While found < taken AndAlso lowest > 0
                lowest -= 1
                found += counts(lowest)
            End While
            Dim cells As New List(Of Integer)(found)
            For i = 0 To dark.Length - 1
                If (weight Is Nothing OrElse weight(i) > 0) AndAlso HazeBin(dark(i), scale) >= lowest Then cells.Add(i)
            Next
            Return cells.OrderByDescending(Function(i) dark(i)).Take(taken).ToArray()
        End Function

        Private Shared Function HazeBin(value As Double, scale As Double) As Integer
            Return CInt(Math.Floor(Math.Max(0.0, value) * scale))
        End Function

        ''' <summary>BoxMean, gewichtet mit <paramref name="weight"/> und dessen eigenem Mittel ueber
        ''' dasselbe Fenster; ohne Gewicht BoxMean selbst.</summary>
        Private Shared Function WeightedBoxMean(values As Double(), weight As Double(), weightMean As Double(),
                                                width As Integer, height As Integer, radius As Double) As Double()
            If weight Is Nothing Then Return BoxMean(values, width, height, radius)
            Dim weighted(values.Length - 1) As Double
            For i = 0 To values.Length - 1
                If weight(i) > 0 Then weighted(i) = values(i) * weight(i)
            Next
            Dim result = BoxMean(weighted, width, height, radius)
            For i = 0 To result.Length - 1
                ' Die laufenden Summen lassen in einem leeren Fenster einen Rundungsrest zurueck.
                result(i) = If(weightMean(i) > 0.000000001, result(i) / weightMean(i), 0.0)
            Next
            Return result
        End Function

        ''' <summary>Fuehrt <paramref name="values"/> in die Zellen ohne Gewicht fort: Ring um Ring das
        ''' Mittel der Nachbarn, die schon einen Wert haben.</summary>
        Private Shared Sub ExtendIntoEmptyCells(values As Double(), weight As Double(), width As Integer, height As Integer)
            If weight Is Nothing Then Return
            Dim ring(values.Length - 1) As Integer
            Dim current As New List(Of Integer)()
            For i = 0 To values.Length - 1
                If weight(i) > 0 Then
                    ring(i) = 1
                    ' Nur der Rand gibt weiter; das Innere hat keinen leeren Nachbarn.
                    If HasEmptyNeighbour(weight, i Mod width, i \ width, width, height) Then current.Add(i)
                End If
            Next
            Dim number = 1
            While current.Count > 0
                number += 1
                Dim following As New List(Of Integer)()
                For Each i In current
                    For ny = Math.Max(0, i \ width - 1) To Math.Min(height - 1, i \ width + 1)
                        For nx = Math.Max(0, i Mod width - 1) To Math.Min(width - 1, i Mod width + 1)
                            Dim n = ny * width + nx
                            If ring(n) <> 0 Then Continue For
                            ring(n) = number
                            following.Add(n)
                        Next
                    Next
                Next
                For Each i In following
                    Dim sum = 0.0, count = 0
                    For ny = Math.Max(0, i \ width - 1) To Math.Min(height - 1, i \ width + 1)
                        For nx = Math.Max(0, i Mod width - 1) To Math.Min(width - 1, i Mod width + 1)
                            Dim n = ny * width + nx
                            If ring(n) = 0 OrElse ring(n) >= number Then Continue For
                            sum += values(n)
                            count += 1
                        Next
                    Next
                    values(i) = sum / count
                Next
                current = following
            End While
        End Sub

        Private Shared Function HasEmptyNeighbour(weight As Double(), x As Integer, y As Integer, width As Integer, height As Integer) As Boolean
            For ny = Math.Max(0, y - 1) To Math.Min(height - 1, y + 1)
                For nx = Math.Max(0, x - 1) To Math.Min(width - 1, x + 1)
                    If weight(ny * width + nx) <= 0 Then Return True
                Next
            Next
            Return False
        End Function

        ''' <summary>CoveredHazeCellMeans auf der Karte.</summary>
        Private Shared Function CoveredHazeCellMeansOnGpu(gr As GRContext, image As SKImage, lw As Integer, lh As Integer,
                                                          lowR As Double(), lowG As Double(), lowB As Double(), lowOwn As Double(),
                                                          coverage As Double()) As Boolean
            Dim effect = StageEffect("Dunst Zellmittel gedeckt", FloatShaderCommon & CoveredHazeCellShader)
            For mode = 0 To 2
                Dim u = New SKRuntimeEffectUniforms(effect)
                u("mode") = CSng(mode)
                u("size") = New Single() {image.Width, image.Height}
                u("lowSize") = New Single() {lw, lh}
                Dim values = ReadHazeCells(gr, image, lw, lh, effect, u)
                If values Is Nothing Then Return False
                Dim first = If(mode = 0, lowR, If(mode = 1, lowB, coverage))
                Dim second = If(mode = 0, lowG, If(mode = 1, lowOwn, Nothing))
                For i = 0 To lw * lh - 1
                    first(i) = CDbl(values(i * 4)) + values(i * 4 + 1)
                    If second IsNot Nothing Then second(i) = CDbl(values(i * 4 + 2)) + values(i * 4 + 3)
                Next
            Next
            Return True
        End Function

        ' mode 0: Rot und Gruen, 1: Blau und der kleinste Kanal, 2: die Deckung; zwei Kanaele je Wert.
        Private Const CoveredHazeCellShader As String = "
uniform shader src;
uniform float mode;
uniform float2 size;
uniform float2 lowSize;
half4 main(float2 p) {
    float2 c = floor(p);
    float2 a = floor(c * size / lowSize + 0.0001);
    float2 b = max(a + 1.0, floor((c + 1.0) * size / lowSize + 0.0001));
    float4 sum = float4(0.0);
    float own = 0.0;
    float n = 0.0;
    for (int y = 0; y < 24; y++) {
        float qy = a.y + float(y);
        if (qy >= b.y) break;
        for (int x = 0; x < 24; x++) {
            float qx = a.x + float(x);
            if (qx >= b.x) break;
            float4 v = toBytes(src.eval(float2(qx + 0.5, qy + 0.5)));
            sum += v;
            own += min(v.r, min(v.g, v.b));
            n += 1.0;
        }
    }
    float w = max(1.0, sum.a);
    float2 pair = mode < 0.5 ? sum.rg / w : (mode < 1.5 ? float2(sum.b, own) / w : float2(sum.a / (255.0 * n), 0.0));
    float2 first = splitValue(pair.x);
    float2 second = splitValue(pair.y);
    return half4(half(first.x), half(first.y), half(second.x), half(second.y));
}
"

    End Class

End Namespace
