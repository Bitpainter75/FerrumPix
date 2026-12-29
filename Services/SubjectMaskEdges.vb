Imports System
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Das Bild, das der Kodierer gelesen hat, in der Form, die die Kantenrechnung der Objektmaske
    ''' braucht: voll aufgeloest (drei Bytes je Punkt) und verkleinert auf das Arbeitsraster. Haengt nur am
    ''' Bild und lebt so lange wie die Einbettung.</summary>
    Public NotInheritable Class SubjectEdgeGuide

        ''' <summary>Punkte des Arbeitsrasters je Rasterfeld des Modells, hoechstens. Bei kleinen Bildern ist
        ''' ein Feld kleiner als das, dann ist das Arbeitsraster das Bild selbst.</summary>
        Friend Const CellsPerField As Double = 8.0

        Friend ReadOnly Width As Integer, Height As Integer
        ''' <summary>Blau, Gruen, Rot je Bildpunkt.</summary>
        Friend ReadOnly Pixels As Byte()
        Friend ReadOnly GridWidth As Integer, GridHeight As Integer
        ''' <summary>Blau, Gruen, Rot je Punkt des Arbeitsrasters, 0 bis 1.</summary>
        Friend ReadOnly Grid As Single()
        ''' <summary>Seitenlaenge eines Modellfelds in Bildpunkten und in Punkten des Arbeitsrasters.</summary>
        Friend ReadOnly FieldPixels As Double, FieldCells As Double

        Private Sub New(width As Integer, height As Integer)
            Me.Width = width
            Me.Height = height
            FieldPixels = Math.Max(width, height) / CDbl(SubjectMaskService.MaskGridEdge)
            FieldCells = Math.Min(CellsPerField, FieldPixels)
            Dim scale = FieldCells / FieldPixels
            GridWidth = Math.Max(1, CInt(Math.Round(width * scale)))
            GridHeight = Math.Max(1, CInt(Math.Round(height * scale)))
            Pixels = New Byte(width * height * 3 - 1) {}
            Grid = New Single(GridWidth * GridHeight * 3 - 1) {}
        End Sub

        ''' <summary>False, wenn ein Bild dieser Groesse zu klein ist, um an einem Modellfeld etwas zu verbessern,
        ''' oder zu gross fuer ein Feld im Speicher.</summary>
        Friend Shared Function SuitsSize(width As Integer, height As Integer) As Boolean
            Return Math.Max(width, height) >= 2 * SubjectMaskService.MaskGridEdge AndAlso
                   CLng(width) * height * 3 <= Integer.MaxValue - 64
        End Function

        ''' <summary>Nothing, wenn die Groesse nicht passt (<see cref="SuitsSize"/>).</summary>
        Friend Shared Function FromImage(image As SKBitmap) As SubjectEdgeGuide
            If image Is Nothing OrElse Not SuitsSize(image.Width, image.Height) Then Return Nothing
            Dim guide = New SubjectEdgeGuide(image.Width, image.Height)
            Using bgra = If(image.ColorType = SKColorType.Bgra8888, Nothing, ImageProcessor.CopyBitmap(image, SKColorType.Bgra8888))
                Dim src = If(bgra, image)
                If src Is Nothing Then Return Nothing
                Dim basePtr = src.GetPixels(), stride = src.RowBytes, w = guide.Width
                ImageProcessor.ForEachRow(w, guide.Height,
                    Sub(y)
                        Dim row(w * 4 - 1) As Byte
                        Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, row.Length)
                        Dim o = y * w * 3
                        For x = 0 To w - 1
                            guide.Pixels(o + x * 3) = row(x * 4)
                            guide.Pixels(o + x * 3 + 1) = row(x * 4 + 1)
                            guide.Pixels(o + x * 3 + 2) = row(x * 4 + 2)
                        Next
                    End Sub)
            End Using
            ImageProcessor.ForEachRow(guide.GridWidth, guide.GridHeight,
                Sub(gy)
                    Dim y0 = 0, y1 = 0
                    CellRange(gy, guide.GridHeight, guide.Height, y0, y1)
                    For gx = 0 To guide.GridWidth - 1
                        Dim x0 = 0, x1 = 0
                        CellRange(gx, guide.GridWidth, guide.Width, x0, x1)
                        Dim b = 0, g = 0, r = 0
                        For y = y0 To y1 - 1
                            Dim i = (y * guide.Width + x0) * 3
                            For x = x0 To x1 - 1
                                b += guide.Pixels(i)
                                g += guide.Pixels(i + 1)
                                r += guide.Pixels(i + 2)
                                i += 3
                            Next
                        Next
                        Dim n = 255.0F * (y1 - y0) * (x1 - x0), t = (gy * guide.GridWidth + gx) * 3
                        guide.Grid(t) = b / n
                        guide.Grid(t + 1) = g / n
                        guide.Grid(t + 2) = r / n
                    Next
                End Sub)
            Return guide
        End Function

        ''' <summary>Welche Bildpunkte ein Punkt des Arbeitsrasters zusammenfasst: [from, upTo).</summary>
        Friend Shared Sub CellRange(cell As Integer, cells As Integer, pixels As Integer, ByRef from As Integer, ByRef upTo As Integer)
            from = CInt(CLng(cell) * pixels \ cells)
            upTo = Math.Max(from + 1, CInt((CLng(cell) + 1) * pixels \ cells))
        End Sub
    End Class

    ''' <summary>Legt die Kante der Objektmaske an das Bild an, ohne Modell, nur in einem schmalen Streifen.
    '''
    ''' <para>Das Modell antwortet auf 256 Feldern; bei 24 Megapixeln ist ein Feld rund 23 Bildpunkte breit.
    ''' Daraus kommen Treppen, Wellen und kleine Loecher. Der Weg:</para>
    ''' <list type="number">
    ''' <item>Kleine Inseln und Loecher kippen, an denen sich das Modell nirgends sicher ist.</item>
    ''' <item>Fuehrungsfilter im Umkreis eines Felds, danach die Rampe angeschaerft: die Kante springt auf die
    ''' Bildkante, ohne dass der Uebergang breiter wird.</item>
    ''' <item>Wo die oertliche Farbe von Objekt und Grund etwas anderes sagt als der Filter UND der Rohwert
    ''' nahe null liegt, gilt die Farbe. Das nimmt breiten Ueberlauf weg, den der Filter stehen laesst.</item>
    ''' <item>Wo die Farbe weder zum Objekt noch zum Grund passt (ein farbig beleuchteter Rand), bleibt es bei
    ''' der Maske des Modells, ebenso statt jeder kleinen Insel und jedes kleinen Lochs, das erst hier
    ''' entstuende.</item>
    ''' </list>
    ''' <para>Gerechnet wird auf dem Arbeitsraster (<see cref="SubjectEdgeGuide"/>), voll aufgeloest nur die
    ''' letzte Zeile je Punkt im Streifen: die Koeffizienten des Filters sind glatt, das Bild ist es nicht.</para></summary>
    Friend NotInheritable Class SubjectMaskEdges

        ' Laengen in Modellfeldern, Flaechen in Feldflaechen.
        Private Const FilterRadius As Double = 1.0
        Private Const FilterEpsilon As Double = 0.001
        Private Const FilterBand As Double = 2.0
        Private Const FilterSteepness As Single = 5.0F
        Private Const ColorRadius As Double = 0.4
        Private Const ColorEpsilon As Double = 0.0001
        Private Const ColorBandWidth As Double = 1.5
        Private Const ColorSteepness As Single = 3.0F
        Private Const ColorRounds As Integer = 2
        Private Const ColorPasses As Integer = 40
        Private Const ColorNoise As Double = 0.03
        ''' <summary>Unter diesem mittleren Rohwert gilt das Modell als unsicher, dann entscheidet die Farbe.</summary>
        Private Const DoubtLimit As Double = 1.5
        Private Const SmallArea As Double = 12.0
        Private Const SureLogit As Single = 4.0F
        ''' <summary>Ab diesem Abstand (in Streuungen) von der Strecke zwischen Grund- und Objektfarbe ist eine
        ''' Farbe eine dritte.</summary>
        Private Const ThirdColorDistance As Single = 3.0F
        ''' <summary>Halbe Breite, bis zu der ein Stueck in einer dritten Farbe als Rand gilt.</summary>
        Private Const BroadHalfWidth As Double = 0.5
        ''' <summary>Unterschied der Motivdeckung zwischen beiden Seiten der Grenze: ab hier zaehlt ihre Kante, und ab
        ''' hier ganz.</summary>
        Private Const TrustFrom As Single = 0.45F, TrustFull As Single = 0.75F
        ''' <summary>Punkte des Arbeitsrasters je Punkt des Farbrasters (oertliche Farbmittel sind glatt).</summary>
        Private Const StatStep As Integer = 4

        Private ReadOnly _guide As SubjectEdgeGuide
        Private ReadOnly _w As Integer, _h As Integer
        Private ReadOnly _r As Double
        Private ReadOnly _cancelled As Func(Of Boolean)
        ''' <summary>Rohwerte auf dem Arbeitsraster, geputzt: unveraendert und leicht geglaettet.</summary>
        Private _plain As Single(), _smooth As Single()
        Private ReadOnly _free As New Stack(Of Single())()

        Private Sub New(guide As SubjectEdgeGuide, cancelled As Func(Of Boolean))
            _guide = guide
            _w = guide.GridWidth
            _h = guide.GridHeight
            _r = guide.FieldCells
            _cancelled = cancelled
        End Sub

        ''' <summary>Um so viele Punkte des Arbeitsrasters liegt die Maske in der Vorgabe ausserhalb des
        ''' Nulldurchgangs.</summary>
        Private Function ExtentCells() As Single
            Return CSng(SubjectMaskService.DefaultExtentPixels * _r / _guide.FieldPixels)
        End Function

        Private Sub ThrowIfCancelled()
            If _cancelled IsNot Nothing AndAlso _cancelled() Then Throw New OperationCanceledException()
        End Sub

        ''' <summary>Erster Teil: die Rohwerte des Modells (256er Raster, <paramref name="offset"/> ist der
        ''' Anfang des gewaehlten Kanals) auf das Arbeitsraster bringen und putzen.</summary>
        ''' <param name="points">Die geklickten Punkte; getrennte Flaechen ohne Klick fallen weg. Nothing beim
        ''' Rahmen.</param>
        Friend Shared Function Prepare(guide As SubjectEdgeGuide, logits As Single(), offset As Integer,
                                       points As IList(Of SubjectMaskService.Point), cancelled As Func(Of Boolean)) As SubjectMaskEdges
            Dim edges = New SubjectMaskEdges(guide, cancelled)
            Const Fields As Integer = SubjectMaskService.MaskGridEdge
            Dim fw = Math.Max(1, Math.Min(Fields, CInt(Math.Ceiling(guide.Width / guide.FieldPixels - 0.001))))
            Dim fh = Math.Max(1, Math.Min(Fields, CInt(Math.Ceiling(guide.Height / guide.FieldPixels - 0.001))))
            Dim field(fw * fh - 1) As Single
            For y = 0 To fh - 1
                Array.Copy(logits, offset + y * Fields, field, y * fw, fw)
            Next
            If points IsNot Nothing Then KeepClickedArea(field, fw, fh, guide.FieldPixels, points)
            edges._plain = edges.Upsample(field, fw, fh)
            edges.Clean(edges._plain)
            edges._smooth = edges.Upsample(Blur(field, fw, fh, 0.6), fw, fh)
            edges.Clean(edges._smooth)
            edges.ThrowIfCancelled()
            Return edges
        End Function

        ''' <summary>Der geputzte Rohwert an einem Bildpunkt entscheidet, ob er innen liegt.</summary>
        Friend Sub FillInside(inside As Byte())
            Dim w = _guide.Width, h = _guide.Height
            Dim map = New GridMap(w, _w)
            Dim rows = New GridMap(h, _h)
            ImageProcessor.ForEachRow(w, h,
                Sub(y)
                    Dim a = rows.First(y) * _w, b = rows.Second(y) * _w, ty = rows.Weight(y), o = y * w
                    For x = 0 To w - 1
                        Dim c = map.First(x), d = map.Second(x), tx = map.Weight(x)
                        Dim top = _plain(a + c) + (_plain(a + d) - _plain(a + c)) * tx
                        Dim bottom = _plain(b + c) + (_plain(b + d) - _plain(b + c)) * tx
                        If top + (bottom - top) * ty >= 0.0F Then inside(o + x) = 1
                    Next
                End Sub)
        End Sub

        ''' <summary>Zweiter Teil: die fertige Maske in Bildgroesse (<paramref name="coverage"/>, Vorgaben fuer
        ''' Umfang und Kante) im Streifen um ihre Grenze an das Bild anlegen.</summary>
        Friend Sub Apply(coverage As Byte())
            Dim n = _w * _h
            Dim baseGrid = Downsample(coverage)
            Dim distance = SignedDistance(_plain, CInt(Math.Ceiling(_r * 4)) + 2)
            Dim band = Rent()
            Dim outer = CSng((FilterBand + 0.5) * _r), ramp = CSng(0.5 * _r)
            Dim any = False
            For i = 0 To n - 1
                Dim s = (outer - Math.Abs(distance(i))) / ramp
                If s > 0.0F Then
                    band(i) = Math.Min(1.0F, s)
                    any = True
                End If
            Next
            If Not any Then Return

            ' Der Filter. Das tiefe Innere behaelt, was es war; die Maske liegt um den Umfang weiter
            ' aussen als der Nulldurchgang.
            Dim filter = New Coefficients(Me, baseGrid, band, FilterRadius * _r, FilterEpsilon)
            ThrowIfCancelled()
            Dim grown = ExtentCells()
            Dim near = CSng(0.5 * FilterRadius * _r)
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For i = y * _w To y * _w + _w - 1
                        If band(i) <= 0.0F Then Continue For
                        Dim deep = distance(i) + grown - near
                        If deep > 0.0F Then band(i) *= Math.Max(0.0F, 1.0F - deep / near)
                    Next
                End Sub)
            Release(distance)
            Dim result = Rent()
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For i = y * _w To y * _w + _w - 1
                        result(i) = If(band(i) <= 0.0F, baseGrid(i), Mix(baseGrid(i), Steepen(filter.AtCell(i), FilterSteepness), band(i)))
                    Next
                End Sub)

            ' Die Farbe, nur wo das Modell zweifelt.
            Dim stats As ColorStats = Nothing
            Dim colorCoverage = ColorDecision(stats)
            ThrowIfCancelled()
            Dim color As Coefficients = Nothing
            Dim colorShare As Single() = Nothing
            If colorCoverage IsNot Nothing Then
                Dim colorBand = BandAround(_smooth, ColorBandWidth)
                color = New Coefficients(Me, colorCoverage, colorBand, ColorRadius * _r, ColorEpsilon)
                Dim colorGrid = Rent()
                Dim differs(n - 1) As Byte
                For i = 0 To n - 1
                    colorGrid(i) = If(colorBand(i) > 0.0F, Mix(colorCoverage(i), Steepen(color.AtCell(i), ColorSteepness), colorBand(i)), colorCoverage(i))
                    If Math.Abs(colorGrid(i) - result(i)) > 0.4F Then differs(i) = 1
                Next
                Dim doubtful = False
                Dim chosen(n - 1) As Byte
                For Each area In Areas(differs)
                    Dim sum = 0.0
                    For Each i In area
                        sum += Math.Abs(_smooth(i))
                    Next
                    If sum / area.Count >= DoubtLimit Then Continue For
                    doubtful = True
                    For Each i In area
                        chosen(i) = 1
                    Next
                Next
                If doubtful Then
                    colorShare = Soften(Grow(chosen, 2))
                    For i = 0 To n - 1
                        If colorShare(i) > 0.0F Then result(i) = Mix(result(i), colorGrid(i), colorShare(i))
                    Next
                End If
                Release(colorBand, colorGrid, colorCoverage)
            End If
            ThrowIfCancelled()

            ' Zurueck zur Maske des Modells: dritte Farben, danach neue kleine Inseln und Loecher.
            Dim keep(n - 1) As Byte
            Dim keepsAny = False
            If stats IsNot Nothing Then keepsAny = MarkThirdColors(stats, baseGrid, result, keep)
            If keepsAny Then
                For i = 0 To n - 1
                    If keep(i) <> 0 Then result(i) = baseGrid(i)
                Next
            End If
            Dim keepShare = If(keepsAny, Soften(Grow(keep, 2)), Nothing)

            ' Inseln und Loecher, die erst hier entstanden sind, verschwinden in ihrer Umgebung. Was auch die
            ' Maske des Modells schon als kleine Flaeche hat, bleibt.
            Dim limit = SmallArea * _r * _r
            Dim known = SmallAreas(baseGrid, 1, limit), knownHoles = SmallAreas(baseGrid, 0, limit)
            Dim force As Single() = Nothing
            For Each wanted In {1, 0}
                Dim existing = If(wanted = 1, known, knownHoles)
                Dim crumbs(n - 1) As Byte
                Dim anyCrumb = False
                For Each area In Areas(SideOf(result, wanted), limit)
                    Dim old = False
                    For Each i In area
                        If existing(i) <> 0 Then
                            old = True
                            Exit For
                        End If
                    Next
                    If old Then Continue For
                    anyCrumb = True
                    For Each i In area
                        crumbs(i) = 1
                        result(i) = 1.0F - wanted
                    Next
                Next
                If Not anyCrumb Then Continue For
                Dim share = Soften(Grow(crumbs, 1))
                If force Is Nothing Then force = Rent()
                For i = 0 To n - 1
                    If share(i) > 0.0F Then force(i) += If(wanted = 1, -share(i), share(i))
                Next
                Release(share)
            Next
            ThrowIfCancelled()

            WriteFullSize(coverage, band, filter, color, colorShare, result, keepShare, force)
        End Sub

        ''' <summary>Die letzte Zeile je Bildpunkt: Koeffizienten und Gewichte zwischen den Punkten des
        ''' Arbeitsrasters interpoliert, die Farbe voll aufgeloest.</summary>
        Private Sub WriteFullSize(coverage As Byte(), band As Single(), filter As Coefficients, color As Coefficients,
                                  colorShare As Single(), decided As Single(), keepShare As Single(), force As Single())
            Dim w = _guide.Width, h = _guide.Height
            Dim columns = New GridMap(w, _w), rows = New GridMap(h, _h)
            ImageProcessor.ForEachRow(w, h,
                Sub(y)
                    If (y And 63) = 0 AndAlso _cancelled IsNot Nothing AndAlso _cancelled() Then Return
                    Dim a = rows.First(y) * _w, b = rows.Second(y) * _w, ty = rows.Weight(y), o = y * w
                    For x = 0 To w - 1
                        Dim c = columns.First(x), d = columns.Second(x)
                        Dim i00 = a + c, i01 = a + d, i10 = b + c, i11 = b + d
                        Dim tx = columns.Weight(x)
                        Dim share = Bilinear(band, i00, i01, i10, i11, tx, ty)
                        Dim second = If(colorShare Is Nothing, 0.0F, Bilinear(colorShare, i00, i01, i10, i11, tx, ty))
                        If share <= 0.0F AndAlso second <= 0.0F Then Continue For
                        Dim p = (o + x) * 3
                        Dim blue = _guide.Pixels(p) / 255.0F, green = _guide.Pixels(p + 1) / 255.0F, red = _guide.Pixels(p + 2) / 255.0F
                        Dim start = coverage(o + x) / 255.0F
                        Dim value = start
                        If share > 0.0F Then value = Mix(start, Steepen(filter.At(i00, i01, i10, i11, tx, ty, blue, green, red), FilterSteepness), share)
                        If second > 0.0F Then
                            Dim q = Steepen(color.At(i00, i01, i10, i11, tx, ty, blue, green, red), ColorSteepness)
                            value = Mix(value, q, second)
                        End If
                        If keepShare IsNot Nothing Then value = Mix(value, start, Bilinear(keepShare, i00, i01, i10, i11, tx, ty))
                        If force IsNot Nothing Then
                            Dim f = Math.Max(-1.0F, Math.Min(1.0F, Bilinear(force, i00, i01, i10, i11, tx, ty)))
                            If f <> 0.0F Then value = Mix(value, If(f > 0.0F, 1.0F, 0.0F), Math.Abs(f))
                        End If
                        ' Innen oder aussen ist auf dem Arbeitsraster entschieden und von Kruemeln befreit; der
                        ' einzelne Bildpunkt kippt nur, wo daneben beides vorkommt.
                        If value >= 0.5F Then
                            If decided(i00) < 0.5F AndAlso decided(i01) < 0.5F AndAlso decided(i10) < 0.5F AndAlso decided(i11) < 0.5F Then value = 0.49F
                        ElseIf decided(i00) >= 0.5F AndAlso decided(i01) >= 0.5F AndAlso decided(i10) >= 0.5F AndAlso decided(i11) >= 0.5F Then
                            value = 0.51F
                        End If
                        coverage(o + x) = CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, value)) * 255.0F))
                    Next
                End Sub)
            ThrowIfCancelled()
        End Sub

        ' ── Feine Kante ─────────────────────────────────────────────────────────

        ''' <summary>Nach <see cref="Apply"/>: im Streifen um die Grenze gilt die weiche Deckung des Motivmodells, aber nur
        ''' dort, wo es beiderseits der Grenze dasselbe sagt wie die Objektmaske: innen voll, aussen leer. Sonst
        ''' (etwa an einem Gegenstand davor, den es mitnimmt) bleibt die Kante, wie sie ist.</summary>
        Friend Sub ApplyFine(coverage As Byte(), fine As SubjectFineCover)
            Dim w = _guide.Width, h = _guide.Height
            Dim distance = SignedDistance(_plain, CInt(Math.Ceiling(3 * _r)))
            Dim near = CSng(0.5 * _r), far = CSng(2.5 * _r)
            Dim insideShare = Rent(), outsideShare = Rent(), insideSum = Rent(), outsideSum = Rent()
            Dim band = Rent()
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For x = 0 To _w - 1
                        Dim i = y * _w + x, d = Math.Abs(distance(i))
                        band(i) = Math.Max(0.0F, Math.Min(1.0F, (far - d) / near))
                        If d <= near OrElse d >= far Then Continue For
                        Dim v = fine.At((x + 0.5) * w / _w, (y + 0.5) * h / _h)
                        If distance(i) > 0.0F Then
                            insideShare(i) = 1.0F
                            insideSum(i) = v
                        Else
                            outsideShare(i) = 1.0F
                            outsideSum(i) = v
                        End If
                    Next
                End Sub)
            ThrowIfCancelled()
            Dim reach = 1.5 * _r
            Dim a = Blur(insideSum, _w, _h, reach), an = Blur(insideShare, _w, _h, reach)
            Dim b = Blur(outsideSum, _w, _h, reach), bn = Blur(outsideShare, _w, _h, reach)
            Release(insideShare, outsideShare, insideSum, outsideSum, distance)
            ThrowIfCancelled()
            Dim trust = Rent()
            For i = 0 To trust.Length - 1
                Dim gap = a(i) / Math.Max(0.0001F, an(i)) - b(i) / Math.Max(0.0001F, bn(i))
                trust(i) = Math.Max(0.0F, Math.Min(1.0F, (gap - TrustFrom) / (TrustFull - TrustFrom)))
            Next
            Dim share = Blur(trust, _w, _h, 0.5 * _r), soft = Blur(band, _w, _h, 0.25 * _r)
            For i = 0 To share.Length - 1
                share(i) *= soft(i)
            Next
            Release(trust, band)
            ThrowIfCancelled()
            Dim columns = New GridMap(w, _w), rows = New GridMap(h, _h)
            ImageProcessor.ForEachRow(w, h,
                Sub(y)
                    Dim r0 = rows.First(y) * _w, r1 = rows.Second(y) * _w, ty = rows.Weight(y), o = y * w
                    For x = 0 To w - 1
                        Dim c = columns.First(x), d = columns.Second(x)
                        Dim s = Bilinear(share, r0 + c, r0 + d, r1 + c, r1 + d, columns.Weight(x), ty)
                        If s <= 0.002F Then Continue For
                        Dim value = Mix(coverage(o + x) / 255.0F, fine.At(x + 0.5, y + 0.5), s)
                        coverage(o + x) = CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, value)) * 255.0F))
                    Next
                End Sub)
        End Sub

        ' ── Farbe ───────────────────────────────────────────────────────────────

        ''' <summary>Im Streifen um die Modellgrenze entscheidet je Punkt die oertliche Farbe von Objekt und
        ''' Grund zusammen mit dem Rohwert, und gleichfarbige Nachbarn halten zusammen (Mittelfeldnaeherung).
        ''' Deckung 0 bis 1 auf dem Arbeitsraster, ausserhalb des Streifens hart.</summary>
        ''' <param name="stats">Die Farben der ERSTEN Runde: sie stammen nur aus der Mitte beider Seiten, ein
        ''' beleuchteter Rand steckt noch in keiner.</param>
        Private Function ColorDecision(ByRef stats As ColorStats) As Single()
            Dim band = BandAround(_smooth, ColorBandWidth)
            Dim x0 = _w, x1 = -1, y0 = _h, y1 = -1
            Dim starts(_h - 1) As Integer, ends(_h - 1) As Integer
            For y = 0 To _h - 1
                starts(y) = _w
                ends(y) = -1
                For x = 0 To _w - 1
                    If band(y * _w + x) <= 0.3F Then Continue For
                    If starts(y) > x Then starts(y) = x
                    ends(y) = x
                Next
                If ends(y) < 0 Then Continue For
                x0 = Math.Min(x0, starts(y))
                x1 = Math.Max(x1, ends(y))
                If y0 = _h Then y0 = y
                y1 = y
            Next
            If x1 < 0 Then Return Nothing
            Dim margin = CInt(Math.Round(9 * _r))
            x0 = Math.Max(0, x0 - margin)
            y0 = Math.Max(0, y0 - margin)
            x1 = Math.Min(_w - 1, x1 + margin)
            y1 = Math.Min(_h - 1, y1 + margin)

            Dim n = _w * _h
            Dim current = Rent(), following = Rent()
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For i = y * _w To y * _w + _w - 1
                        Dim v = If(band(i) > 0.3F, Squash((_smooth(i) + 1.0F) / 4.0F), If(_smooth(i) >= 0.0F, 1.0F, -1.0F))
                        current(i) = v
                        following(i) = v
                    Next
                End Sub)
            Dim links = NeighbourLinks(band, x0, y0, x1, y1)
            Dim distance = SignedDistance(_smooth, CInt(Math.Ceiling(_r)) + 1)
            Dim evidence = Rent()
            stats = Nothing
            For round = 0 To ColorRounds - 1
                ThrowIfCancelled()
                Dim weights = Rent()
                Dim first = round = 0
                Dim state = current
                ImageProcessor.ForEachRow(_w, y1 - y0 + 1,
                    Sub(row)
                        For i = (y0 + row) * _w + x0 To (y0 + row) * _w + x1
                            If first Then
                                Dim a = Math.Max(0.02F, Math.Min(1.0F, Math.Abs(_smooth(i)) / 4.0F))
                                Dim b = Math.Max(0.02F, Math.Min(1.0F, CSng(Math.Abs(distance(i)) / (0.75 * _r))))
                                weights(i) = a * a * b * b
                            Else
                                weights(i) = If(band(i) > 0.3F, state(i) * state(i) * 0.5F, 1.0F)
                            End If
                        Next
                    End Sub)
                Dim local = New ColorStats(Me, weights, state, x0, y0, x1, y1, If(first, 2.0, 0.8) * _r)
                Release(weights)
                If first Then stats = local
                ImageProcessor.ForEachRow(_w, _h,
                    Sub(y)
                        If ends(y) < 0 Then Return
                        For x = starts(y) To ends(y)
                            Dim i = y * _w + x
                            If band(i) <= 0.3F Then Continue For
                            evidence(i) = Math.Max(-4.0F, Math.Min(4.0F, local.LogRatio(x, y, _guide.Grid, i * 3))) +
                                          0.25F * Math.Max(-4.0F, Math.Min(4.0F, _smooth(i) + 1.0F))
                        Next
                    End Sub)
                For pass = 1 To ColorPasses
                    If (pass And 7) = 0 Then ThrowIfCancelled()
                    Dim source = current, target = following
                    ImageProcessor.ForEachRow(_w, _h,
                        Sub(y)
                            If ends(y) < 0 Then Return
                            For x = starts(y) To ends(y)
                                Dim i = y * _w + x
                                If band(i) <= 0.3F Then Continue For
                                Dim pull = 0.0F
                                If x < _w - 1 Then pull += links(0)(i) * source(i + 1)
                                If x > 0 Then pull += links(0)(i - 1) * source(i - 1)
                                If y < _h - 1 Then
                                    pull += links(1)(i) * source(i + _w)
                                    If x < _w - 1 Then pull += links(2)(i) * source(i + _w + 1)
                                    If x > 0 Then pull += links(3)(i) * source(i + _w - 1)
                                End If
                                If y > 0 Then
                                    pull += links(1)(i - _w) * source(i - _w)
                                    If x > 0 Then pull += links(2)(i - _w - 1) * source(i - _w - 1)
                                    If x < _w - 1 Then pull += links(3)(i - _w + 1) * source(i - _w + 1)
                                End If
                                target(i) = 0.5F * source(i) + 0.5F * Squash(0.5F * (evidence(i) + 1.5F * pull))
                            Next
                        End Sub)
                    current = target
                    following = source
                Next
            Next
            Dim final = current
            Release(following, evidence, distance, band)
            Release(links)
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For i = y * _w To y * _w + _w - 1
                        final(i) = final(i) * 0.5F + 0.5F
                    Next
                End Sub)
            Return final
        End Function

        ''' <summary>Bindung zu den Nachbarn rechts, unten, unten rechts, unten links: stark in gleicher
        ''' Farbe, schwach ueber eine Farbkante.</summary>
        Private Function NeighbourLinks(band As Single(), x0 As Integer, y0 As Integer, x1 As Integer, y1 As Integer) As Single()()
            Dim dx = {1, 0, 1, -1}, dy = {0, 1, 1, 1}
            Dim links = New Single(3)() {}
            Dim total = 0.0
            For k = 0 To 3
                Dim layer = Rent(), sx = dx(k), sy = dy(k)
                Dim sums(_h - 1) As Double
                Dim grid = _guide.Grid
                ImageProcessor.ForEachRow(_w, y1 - y0 + 1,
                    Sub(row)
                        Dim y = y0 + row
                        If y + sy >= _h Then Return
                        Dim sum = 0.0
                        For x = Math.Max(x0, -sx) To Math.Min(x1, _w - 1 - Math.Max(0, sx))
                            Dim i = y * _w + x, a = i * 3, b = (i + sy * _w + sx) * 3
                            Dim d0 = grid(a) - grid(b), d1 = grid(a + 1) - grid(b + 1), d2 = grid(a + 2) - grid(b + 2)
                            Dim d = d0 * d0 + d1 * d1 + d2 * d2
                            layer(i) = d
                            sum += d
                        Next
                        sums(y) = sum
                    End Sub)
                For Each s In sums
                    total += s
                Next
                links(k) = layer
            Next
            Dim mean = 2.0 * total / (4.0 * (x1 - x0 + 1) * (y1 - y0 + 1)) + 0.000001
            For k = 0 To 3
                Dim layer = links(k), strength = If(k < 2, 1.0F, 0.707F), sx = dx(k), sy = dy(k)
                ImageProcessor.ForEachRow(_w, y1 - y0 + 1,
                    Sub(row)
                        Dim y = y0 + row
                        If y + sy >= _h Then Return
                        ' Auch eine Bindung, die ausserhalb des Streifens beginnt und in ihm endet: der Punkt
                        ' darin liest sie von der anderen Seite.
                        For i = y * _w + Math.Max(x0, -sx) To y * _w + Math.Min(x1, _w - 1 - Math.Max(0, sx))
                            If band(i) > 0.0F OrElse band(i + sy * _w + sx) > 0.0F Then layer(i) = strength * CSng(Math.Exp(-layer(i) / mean))
                        Next
                    End Sub)
            Next
            Return links
        End Function

        ''' <summary>Punkte, an denen Ergebnis und Modellmaske verschieden entscheiden und deren Farbe weder
        ''' Objekt noch Grund noch eine Mischung aus beiden ist.</summary>
        Private Function MarkThirdColors(stats As ColorStats, baseGrid As Single(), result As Single(), keep As Byte()) As Boolean
            Dim n = _w * _h
            Dim share = Rent(), seen = Rent()
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For x = 0 To _w - 1
                        Dim i = y * _w + x
                        If (baseGrid(i) >= 0.5F) = (result(i) >= 0.5F) OrElse Not stats.Covers(x, y) Then Continue For
                        seen(i) = 1.0F
                        If stats.OffTheLine(x, y, _guide.Grid, i * 3) > ThirdColorDistance Then share(i) = 1.0F
                    Next
                End Sub)
            ' Ein beleuchteter Rand ist schmal. Was breiter als ein Feld wegfaellt oder dazukommt, ist
            ' Ueberlauf oder ein fehlendes Stueck und bleibt entschieden.
            ' Der Umfang der Vorgabe liegt noch aussen auf dem Rand und zaehlt nicht zu seiner Breite.
            Dim half = CSng(BroadHalfWidth * _r) + ExtentCells() / 2.0F
            Dim depth = Rent()
            For i = 0 To n - 1
                depth(i) = seen(i) - 0.5F
            Next
            Dim inner = SignedDistance(depth, CInt(Math.Ceiling(half)) + 2)
            Dim broad = False
            For i = 0 To n - 1
                depth(i) = If(inner(i) > half, 0.5F, -0.5F)
                If depth(i) > 0.0F Then broad = True
            Next
            If broad Then
                Dim back = SignedDistance(depth, CInt(Math.Ceiling(half)) + 3)
                For i = 0 To n - 1
                    If back(i) > -(half + 1.0F) Then share(i) = 0.0F
                Next
                Release(back)
            End If
            Release(depth, inner)
            Dim sigma = 0.3 * _r
            Dim third = Blur(share, _w, _h, sigma)
            Dim around = Blur(seen, _w, _h, sigma)
            Dim any = False
            For i = 0 To n - 1
                If seen(i) > 0.0F AndAlso third(i) > 0.5F * around(i) Then
                    keep(i) = 1
                    any = True
                End If
            Next
            Release(share, seen)
            Return any
        End Function

        ''' <summary>Oertliche Farbe von Objekt und Grund: Mittel und Streuung im Umkreis, auf einem groben
        ''' Raster gerechnet und dazwischen interpoliert.</summary>
        Private NotInheritable Class ColorStats
            Private ReadOnly _x0 As Integer, _y0 As Integer, _x1 As Integer, _y1 As Integer
            Private ReadOnly _sw As Integer, _sh As Integer
            ' Je Klasse (0 Objekt, 1 Grund) drei Mittel und drei Streuungen.
            Private ReadOnly _values(11)() As Single

            Friend Sub New(owner As SubjectMaskEdges, weights As Single(), state As Single(),
                           x0 As Integer, y0 As Integer, x1 As Integer, y1 As Integer, near As Double)
                _x0 = x0
                _y0 = y0
                _x1 = x1
                _y1 = y1
                _sw = (x1 - x0) \ StatStep + 1
                _sh = (y1 - y0) \ StatStep + 1
                Dim sums(13)() As Single
                For k = 0 To 13
                    sums(k) = New Single(_sw * _sh - 1) {}
                Next
                Dim w = owner._w, grid = owner._guide.Grid
                Dim sw = _sw
                ImageProcessor.ForEachRow(_sw * StatStep, _sh,
                    Sub(sy)
                        For y = y0 + sy * StatStep To Math.Min(y1, y0 + sy * StatStep + StatStep - 1)
                            For x = x0 To x1
                                Dim i = y * w + x, g = weights(i)
                                Dim s = sy * sw + (x - x0) \ StatStep
                                Dim k = If(state(i) >= 0.0F, 0, 7)
                                sums(k)(s) += g
                                For c = 0 To 2
                                    Dim v = grid(i * 3 + c)
                                    sums(k + 1 + c)(s) += g * v
                                    sums(k + 4 + c)(s) += g * v * v
                                Next
                            Next
                        Next
                    End Sub)
                ' Nah zaehlt, weit weg nur ein Rest, damit es ueberall eine Farbe gibt.
                Dim far = 6.0 * owner._r
                Dim blurred(13)() As Single
                Parallel.For(0, 14,
                    Sub(k)
                        Dim a = Blur(sums(k), _sw, _sh, near / StatStep, serial:=True)
                        Dim b = Blur(sums(k), _sw, _sh, far / StatStep, serial:=True)
                        For i = 0 To a.Length - 1
                            a(i) += 0.05F * b(i)
                        Next
                        blurred(k) = a
                    End Sub)
                Dim noise = CSng(ColorNoise * ColorNoise)
                For part = 0 To 1
                    Dim total = blurred(part * 7)
                    For c = 0 To 2
                        Dim mean = blurred(part * 7 + 1 + c), square = blurred(part * 7 + 4 + c)
                        For i = 0 To total.Length - 1
                            Dim t = Math.Max(0.00000001F, total(i))
                            mean(i) /= t
                            square(i) = Math.Max(0.0F, square(i) / t - mean(i) * mean(i)) + noise
                        Next
                        _values(part * 6 + c) = mean
                        _values(part * 6 + 3 + c) = square
                    Next
                Next
            End Sub

            Friend Function Covers(x As Integer, y As Integer) As Boolean
                Return x >= _x0 AndAlso x <= _x1 AndAlso y >= _y0 AndAlso y <= _y1
            End Function

            Private Sub Position(x As Integer, y As Integer, ByRef i00 As Integer, ByRef i01 As Integer, ByRef i10 As Integer,
                                 ByRef i11 As Integer, ByRef tx As Single, ByRef ty As Single)
                Dim fx = Math.Max(0.0F, (x - _x0 + 0.5F) / StatStep - 0.5F), fy = Math.Max(0.0F, (y - _y0 + 0.5F) / StatStep - 0.5F)
                Dim cx = Math.Min(_sw - 1, CInt(Math.Floor(fx))), cy = Math.Min(_sh - 1, CInt(Math.Floor(fy)))
                tx = fx - cx
                ty = fy - cy
                Dim right = Math.Min(_sw - 1, cx + 1), below = Math.Min(_sh - 1, cy + 1)
                i00 = cy * _sw + cx
                i01 = cy * _sw + right
                i10 = below * _sw + cx
                i11 = below * _sw + right
            End Sub

            ''' <summary>Logarithmus des Verhaeltnisses "gehoert zum Objekt" zu "gehoert zum Grund".</summary>
            Friend Function LogRatio(x As Integer, y As Integer, grid As Single(), p As Integer) As Single
                Dim i00 = 0, i01 = 0, i10 = 0, i11 = 0, tx = 0.0F, ty = 0.0F
                Position(x, y, i00, i01, i10, i11, tx, ty)
                Dim sum = 0.0F
                For c = 0 To 2
                    Dim own = grid(p + c) - Bilinear(_values(c), i00, i01, i10, i11, tx, ty)
                    Dim ownSpread = Bilinear(_values(3 + c), i00, i01, i10, i11, tx, ty)
                    Dim other = grid(p + c) - Bilinear(_values(6 + c), i00, i01, i10, i11, tx, ty)
                    Dim otherSpread = Bilinear(_values(9 + c), i00, i01, i10, i11, tx, ty)
                    sum += other * other / otherSpread - own * own / ownSpread + CSng(Math.Log(otherSpread / ownSpread))
                Next
                Return sum * 0.5F
            End Function

            ''' <summary>Abstand der Farbe von der Strecke zwischen Grund und Objekt, in Streuungen. Punkte der
            ''' Kante selbst sind Mischungen und liegen auf ihr.</summary>
            Friend Function OffTheLine(x As Integer, y As Integer, grid As Single(), p As Integer) As Single
                Dim i00 = 0, i01 = 0, i10 = 0, i11 = 0, tx = 0.0F, ty = 0.0F
                Position(x, y, i00, i01, i10, i11, tx, ty)
                Dim along = 0.0F, length = 0.0000001F
                For c = 0 To 2
                    Dim other = Bilinear(_values(6 + c), i00, i01, i10, i11, tx, ty)
                    Dim direction = Bilinear(_values(c), i00, i01, i10, i11, tx, ty) - other
                    along += (grid(p + c) - other) * direction
                    length += direction * direction
                Next
                Dim t = Math.Max(0.0F, Math.Min(1.0F, along / length))
                Dim sum = 0.0F
                For c = 0 To 2
                    Dim own = Bilinear(_values(c), i00, i01, i10, i11, tx, ty)
                    Dim other = Bilinear(_values(6 + c), i00, i01, i10, i11, tx, ty)
                    Dim spread = Mix(Bilinear(_values(9 + c), i00, i01, i10, i11, tx, ty), Bilinear(_values(3 + c), i00, i01, i10, i11, tx, ty), t)
                    Dim off = grid(p + c) - Mix(other, own, t)
                    sum += off * off / spread
                Next
                Return CSng(Math.Sqrt(sum))
            End Function
        End Class

        ' ── Fuehrungsfilter ─────────────────────────────────────────────────────

        ''' <summary>Der Fuehrungsfilter in Farbe (He, Sun und Tang) auf dem Arbeitsraster, als Koeffizienten:
        ''' Deckung = a mal Farbe plus b. Nur in Kacheln, die der Streifen beruehrt.</summary>
        Private NotInheritable Class Coefficients
            Private ReadOnly _owner As SubjectMaskEdges
            Private ReadOnly _c(3)() As Single
            Private Const TileEdge As Integer = 128

            Friend Sub New(owner As SubjectMaskEdges, mask As Single(), band As Single(), radius As Double, epsilon As Double)
                _owner = owner
                Dim w = owner._w, h = owner._h, r = Math.Max(1, CInt(Math.Round(radius)))
                For k = 0 To 3
                    _c(k) = owner.Rent()
                Next
                Dim tiles As New List(Of SKRectI)()
                For ty = 0 To h - 1 Step TileEdge
                    For tx = 0 To w - 1 Step TileEdge
                        Dim tile = New SKRectI(tx, ty, Math.Min(w, tx + TileEdge), Math.Min(h, ty + TileEdge))
                        If Touches(band, w, h, tile) Then tiles.Add(tile)
                    Next
                Next
                Dim room = Math.Min(w, TileEdge + 4 * r) * Math.Min(h, TileEdge + 4 * r)
                Parallel.ForEach(tiles, New ParallelOptions With {.MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount)},
                    Function() New TileRoom(room, Math.Min(w, TileEdge + 4 * r)),
                    Function(tile, state, scratch)
                        Solve(mask, tile, r, epsilon, scratch)
                        Return scratch
                    End Function,
                    Sub(scratch)
                    End Sub)
            End Sub

            ''' <summary>Die Felder einer Kachel, je Faden einmal angelegt.</summary>
            Private NotInheritable Class TileRoom
                ''' <summary>p, drei Farben, drei Farben mal p, sechs Farbprodukte.</summary>
                Friend ReadOnly Moments(12)() As Single
                Friend ReadOnly Across As Single()
                Friend ReadOnly Line As Double()
                Friend Sub New(cells As Integer, width As Integer)
                    For k = 0 To 12
                        Moments(k) = New Single(cells - 1) {}
                    Next
                    Across = New Single(cells - 1) {}
                    Line = New Double(width - 1) {}
                End Sub
            End Class

            ''' <summary>Ein Punkt Rand, weil zwischen den Koeffizienten interpoliert wird.</summary>
            Private Shared Function Touches(band As Single(), w As Integer, h As Integer, tile As SKRectI) As Boolean
                For y = Math.Max(0, tile.Top - 1) To Math.Min(h - 1, tile.Bottom)
                    For x = Math.Max(0, tile.Left - 1) To Math.Min(w - 1, tile.Right)
                        If band(y * w + x) > 0.0F Then Return True
                    Next
                Next
                Return False
            End Function

            Private Sub Solve(mask As Single(), tile As SKRectI, r As Integer, epsilon As Double, scratch As TileRoom)
                Dim w = _owner._w, h = _owner._h, grid = _owner._guide.Grid
                Dim x0 = Math.Max(0, tile.Left - 2 * r), y0 = Math.Max(0, tile.Top - 2 * r)
                Dim x1 = Math.Min(w, tile.Right + 2 * r), y1 = Math.Min(h, tile.Bottom + 2 * r)
                Dim ew = x1 - x0, eh = y1 - y0, n = ew * eh
                Dim tmp = scratch.Across, line = scratch.Line, m = scratch.Moments
                For y = 0 To eh - 1
                    For x = 0 To ew - 1
                        Dim s = (y0 + y) * w + x0 + x, i = y * ew + x
                        Dim p = mask(s), b = grid(s * 3), g = grid(s * 3 + 1), q = grid(s * 3 + 2)
                        m(0)(i) = p
                        m(1)(i) = b
                        m(2)(i) = g
                        m(3)(i) = q
                        m(4)(i) = b * p
                        m(5)(i) = g * p
                        m(6)(i) = q * p
                        m(7)(i) = b * b
                        m(8)(i) = b * g
                        m(9)(i) = b * q
                        m(10)(i) = g * g
                        m(11)(i) = g * q
                        m(12)(i) = q * q
                    Next
                Next
                For k = 0 To 12
                    Box(m(k), ew, eh, r, tmp, line)
                Next
                For i = 0 To n - 1
                    Dim mp As Double = m(0)(i), m0 As Double = m(1)(i), m1 As Double = m(2)(i), m2 As Double = m(3)(i)
                    Dim c0 = m(4)(i) - m0 * mp, c1 = m(5)(i) - m1 * mp, c2 = m(6)(i) - m2 * mp
                    Dim s00 = m(7)(i) - m0 * m0 + epsilon, s01 = m(8)(i) - m0 * m1, s02 = m(9)(i) - m0 * m2
                    Dim s11 = m(10)(i) - m1 * m1 + epsilon, s12 = m(11)(i) - m1 * m2, s22 = m(12)(i) - m2 * m2 + epsilon
                    Dim i00 = s11 * s22 - s12 * s12, i01 = s02 * s12 - s01 * s22, i02 = s01 * s12 - s02 * s11
                    Dim i11 = s00 * s22 - s02 * s02, i12 = s01 * s02 - s00 * s12, i22 = s00 * s11 - s01 * s01
                    Dim det = s00 * i00 + s01 * i01 + s02 * i02
                    Dim a0 = 0.0, a1 = 0.0, a2 = 0.0
                    If Math.Abs(det) > 1.0E-18 Then
                        a0 = (i00 * c0 + i01 * c1 + i02 * c2) / det
                        a1 = (i01 * c0 + i11 * c1 + i12 * c2) / det
                        a2 = (i02 * c0 + i12 * c1 + i22 * c2) / det
                    End If
                    m(0)(i) = CSng(a0)
                    m(1)(i) = CSng(a1)
                    m(2)(i) = CSng(a2)
                    m(3)(i) = CSng(mp - a0 * m0 - a1 * m1 - a2 * m2)
                Next
                For k = 0 To 3
                    Box(m(k), ew, eh, r, tmp, line)
                    For y = tile.Top To tile.Bottom - 1
                        Array.Copy(m(k), (y - y0) * ew + tile.Left - x0, _c(k), y * w + tile.Left, tile.Right - tile.Left)
                    Next
                Next
            End Sub

            ''' <summary>Mittel ueber (2r+1) zum Quadrat an Ort und Stelle, am Rand gekuerzt.</summary>
            Private Shared Sub Box(values As Single(), w As Integer, h As Integer, r As Integer, tmp As Single(), line As Double())
                For y = 0 To h - 1
                    Dim o = y * w, sum = 0.0, lo = 0, hi = -1
                    For x = 0 To w - 1
                        Dim last = Math.Min(w - 1, x + r), first = Math.Max(0, x - r)
                        While hi < last
                            hi += 1
                            sum += values(o + hi)
                        End While
                        While lo < first
                            sum -= values(o + lo)
                            lo += 1
                        End While
                        tmp(o + x) = CSng(sum / (hi - lo + 1))
                    Next
                Next
                Array.Clear(line, 0, w)
                Dim top = 0, bottom = -1
                For y = 0 To h - 1
                    Dim last = Math.Min(h - 1, y + r), first = Math.Max(0, y - r)
                    While bottom < last
                        bottom += 1
                        For x = 0 To w - 1
                            line(x) += tmp(bottom * w + x)
                        Next
                    End While
                    While top < first
                        For x = 0 To w - 1
                            line(x) -= tmp(top * w + x)
                        Next
                        top += 1
                    End While
                    Dim share = 1.0 / (bottom - top + 1), o = y * w
                    For x = 0 To w - 1
                        values(o + x) = CSng(line(x) * share)
                    Next
                Next
            End Sub

            Friend Function AtCell(i As Integer) As Single
                Dim g = _owner._guide.Grid
                Return _c(0)(i) * g(i * 3) + _c(1)(i) * g(i * 3 + 1) + _c(2)(i) * g(i * 3 + 2) + _c(3)(i)
            End Function

            Friend Function At(i00 As Integer, i01 As Integer, i10 As Integer, i11 As Integer, tx As Single, ty As Single,
                               blue As Single, green As Single, red As Single) As Single
                Return Bilinear(_c(0), i00, i01, i10, i11, tx, ty) * blue + Bilinear(_c(1), i00, i01, i10, i11, tx, ty) * green +
                       Bilinear(_c(2), i00, i01, i10, i11, tx, ty) * red + Bilinear(_c(3), i00, i01, i10, i11, tx, ty)
            End Function
        End Class

        Private Function SideOf(values As Single(), wanted As Integer) As Byte()
            Dim side(values.Length - 1) As Byte
            For i = 0 To values.Length - 1
                If (values(i) >= 0.5F) = (wanted = 1) Then side(i) = 1
            Next
            Return side
        End Function

        Private Function SmallAreas(values As Single(), wanted As Integer, limit As Double) As Byte()
            Dim marked(values.Length - 1) As Byte
            For Each area In Areas(SideOf(values, wanted), limit)
                For Each i In area
                    marked(i) = 1
                Next
            Next
            Return marked
        End Function

        ''' <summary>Ein genulltes Feld in Groesse des Arbeitsrasters. Zurueckgegebene werden wieder verwendet:
        ''' die Rechnung braucht nacheinander ueber dreissig davon, aber nie mehr als die Haelfte zugleich.</summary>
        Private Function Rent() As Single()
            If _free.Count = 0 Then Return New Single(_w * _h - 1) {}
            Dim values = _free.Pop()
            Array.Clear(values, 0, values.Length)
            Return values
        End Function

        Private Sub Release(ParamArray fields As Single()())
            For Each f In fields
                If f IsNot Nothing Then _free.Push(f)
            Next
        End Sub

        ' ── Werkzeug ────────────────────────────────────────────────────────────

        ''' <summary>Zu jedem Bildpunkt einer Achse die beiden Nachbarn auf dem Raster und das Gewicht des
        ''' zweiten, Mitte auf Mitte.</summary>
        Private NotInheritable Class GridMap
            Friend ReadOnly First As Integer(), Second As Integer(), Weight As Single()
            Friend Sub New(pixels As Integer, cells As Integer)
                First = New Integer(pixels - 1) {}
                Second = New Integer(pixels - 1) {}
                Weight = New Single(pixels - 1) {}
                For i = 0 To pixels - 1
                    Dim f = (i + 0.5) * cells / pixels - 0.5
                    Dim c = CInt(Math.Floor(f))
                    First(i) = Math.Max(0, Math.Min(cells - 1, c))
                    Second(i) = Math.Max(0, Math.Min(cells - 1, c + 1))
                    Weight(i) = CSng(f - c)
                Next
            End Sub
        End Class

        Private Shared Function Bilinear(v As Single(), i00 As Integer, i01 As Integer, i10 As Integer, i11 As Integer, tx As Single, ty As Single) As Single
            Dim top = v(i00) + (v(i01) - v(i00)) * tx, bottom = v(i10) + (v(i11) - v(i10)) * tx
            Return top + (bottom - top) * ty
        End Function

        Private Shared Function Mix(a As Single, b As Single, share As Single) As Single
            Return a + (b - a) * share
        End Function

        Private Shared Function Steepen(value As Single, steepness As Single) As Single
            Return Math.Max(0.0F, Math.Min(1.0F, (value - 0.5F) * steepness + 0.5F))
        End Function

        ''' <summary>Tangens hyperbolicus als Bruch, auf ein paar Hundertstel genau; er laeuft je Punkt des
        ''' Streifens achtzigmal.</summary>
        Private Shared Function Squash(x As Single) As Single
            If x >= 3.0F Then Return 1.0F
            If x <= -3.0F Then Return -1.0F
            Dim q = x * x
            Return x * (27.0F + q) / (27.0F + 9.0F * q)
        End Function

        ''' <summary>Rohwerte vom Modellraster auf das Arbeitsraster, bilinear, Feldmitte auf Feldmitte.</summary>
        Private Function Upsample(field As Single(), fw As Integer, fh As Integer) As Single()
            Dim result(_w * _h - 1) As Single
            Dim sx = _guide.Width / _guide.FieldPixels / _w, sy = _guide.Height / _guide.FieldPixels / _h
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    Dim fy = (y + 0.5) * sy - 0.5
                    Dim ya = CInt(Math.Floor(fy)), ty = CSng(fy - ya)
                    Dim a = Math.Max(0, Math.Min(fh - 1, ya)) * fw, b = Math.Max(0, Math.Min(fh - 1, ya + 1)) * fw
                    For x = 0 To _w - 1
                        Dim fx = (x + 0.5) * sx - 0.5
                        Dim xa = CInt(Math.Floor(fx))
                        Dim c = Math.Max(0, Math.Min(fw - 1, xa)), d = Math.Max(0, Math.Min(fw - 1, xa + 1))
                        result(y * _w + x) = Bilinear(field, a + c, a + d, b + c, b + d, CSng(fx - xa), ty)
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Nur die Flaechen, in die geklickt wurde; liegt kein Klick auf einer, bleibt alles.</summary>
        Private Shared Sub KeepClickedArea(field As Single(), w As Integer, h As Integer, fieldPixels As Double,
                                           points As IList(Of SubjectMaskService.Point))
            Dim kept(field.Length - 1) As Boolean
            Dim open As New Stack(Of Integer)()
            For Each p In points
                If Not p.Dazu Then Continue For
                Dim x = Math.Max(0, Math.Min(w - 1, CInt(Math.Floor(p.XPixel / fieldPixels))))
                Dim y = Math.Max(0, Math.Min(h - 1, CInt(Math.Floor(p.YPixel / fieldPixels))))
                If field(y * w + x) >= 0.0F Then open.Push(y * w + x)
            Next
            If open.Count = 0 Then Return
            While open.Count > 0
                Dim i = open.Pop()
                If kept(i) OrElse field(i) < 0.0F Then Continue While
                kept(i) = True
                Dim x = i Mod w
                If x > 0 Then open.Push(i - 1)
                If x < w - 1 Then open.Push(i + 1)
                If i >= w Then open.Push(i - w)
                If i < field.Length - w Then open.Push(i + w)
            End While
            For i = 0 To field.Length - 1
                If field(i) >= 0.0F AndAlso Not kept(i) Then field(i) = -0.05F
            Next
        End Sub

        ''' <summary>Kleine Inseln und Loecher kippen, wenn das Modell sich dort nirgends sicher ist. Eine echte
        ''' Oeffnung hat in ihrer Mitte einen deutlichen Rohwert und bleibt.</summary>
        Private Sub Clean(values As Single())
            Dim side(values.Length - 1) As Byte
            Dim inside = 0
            For i = 0 To values.Length - 1
                If values(i) >= 0.0F Then inside += 1
            Next
            Dim fieldArea = _r * _r
            For Each wanted In {1, 0}
                For i = 0 To values.Length - 1
                    side(i) = CByte(If((values(i) >= 0.0F) = (wanted = 1), 1, 0))
                Next
                ' Bei einem kleinen Objekt darf eine Insel nicht mehr als einen kleinen Teil davon ausmachen.
                Dim limit = SmallArea * fieldArea
                If wanted = 1 Then limit = Math.Min(limit, Math.Max(fieldArea, 0.004 * inside))
                For Each area In Areas(side, limit)
                    Dim sure = False
                    For Each i In area
                        If Math.Abs(values(i)) >= SureLogit Then
                            sure = True
                            Exit For
                        End If
                    Next
                    If sure Then Continue For
                    For Each i In area
                        values(i) = If(wanted = 1, -0.05F, 0.05F)
                    Next
                Next
            Next
        End Sub

        ''' <summary>Zusammenhaengende Flaechen (vier Nachbarn) aller Punkte ungleich null, nur die unter
        ''' <paramref name="below"/> Punkten.</summary>
        Private Function Areas(marked As Byte(), Optional below As Double = Double.MaxValue) As List(Of List(Of Integer))
            ' Je Zeile die Strecken, verbunden mit den ueberlappenden der Zeile darueber.
            Dim starts As New List(Of Integer)(), lengths As New List(Of Integer)(), parent As New List(Of Integer)()
            Dim root As Func(Of Integer, Integer) =
                Function(k)
                    While parent(k) <> k
                        parent(k) = parent(parent(k))
                        k = parent(k)
                    End While
                    Return k
                End Function
            Dim aboveFirst = 0, aboveEnd = 0
            For y = 0 To _h - 1
                Dim row = y * _w, x = 0, first = starts.Count, above = aboveFirst
                While x < _w
                    If marked(row + x) = 0 Then
                        x += 1
                        Continue While
                    End If
                    Dim from = x
                    While x < _w AndAlso marked(row + x) <> 0
                        x += 1
                    End While
                    Dim own = starts.Count
                    starts.Add(row + from)
                    lengths.Add(x - from)
                    parent.Add(own)
                    ' Anfang und Ende dieser Strecke, eine Zeile hoeher.
                    Dim low = row + from - _w, high = row + x - _w
                    While above < aboveEnd AndAlso starts(above) + lengths(above) <= low
                        above += 1
                    End While
                    Dim k = above
                    While k < aboveEnd AndAlso starts(k) < high
                        Dim a = root(k), b = root(own)
                        If a <> b Then parent(Math.Max(a, b)) = Math.Min(a, b)
                        k += 1
                    End While
                End While
                aboveFirst = first
                aboveEnd = starts.Count
            Next
            Dim sizes(Math.Max(0, starts.Count - 1)) As Integer
            For k = 0 To starts.Count - 1
                sizes(root(k)) += lengths(k)
            Next
            Dim found As New List(Of List(Of Integer))()
            Dim places As New Dictionary(Of Integer, List(Of Integer))()
            For k = 0 To starts.Count - 1
                Dim r = root(k)
                If sizes(r) >= below Then Continue For
                Dim area As List(Of Integer) = Nothing
                If Not places.TryGetValue(r, area) Then
                    area = New List(Of Integer)(sizes(r))
                    places(r) = area
                    found.Add(area)
                End If
                For i = starts(k) To starts(k) + lengths(k) - 1
                    area.Add(i)
                Next
            Next
            Return found
        End Function

        ''' <summary>Abstand zum Vorzeichenwechsel auf dem Arbeitsraster, innen positiv, gekappt bei
        ''' <paramref name="reach"/>. Der Bildrand ist keine Grenze.</summary>
        Private Function SignedDistance(values As Single(), reach As Integer) As Single()
            Const Diagonal As Single = 1.41421356F
            Dim d = Rent()
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For x = 0 To _w - 1
                        Dim i = y * _w + x, own = values(i) >= 0.0F
                        Dim edge = (x > 0 AndAlso (values(i - 1) >= 0.0F) <> own) OrElse (x < _w - 1 AndAlso (values(i + 1) >= 0.0F) <> own) OrElse
                                   (y > 0 AndAlso (values(i - _w) >= 0.0F) <> own) OrElse (y < _h - 1 AndAlso (values(i + _w) >= 0.0F) <> own)
                        d(i) = If(edge, 0.5F, reach)
                    Next
                End Sub)
            For y = 0 To _h - 1
                For x = 0 To _w - 1
                    Dim i = y * _w + x, best = d(i)
                    If best <= 0.5F Then Continue For
                    If x > 0 Then best = Math.Min(best, d(i - 1) + 1.0F)
                    If y > 0 Then
                        best = Math.Min(best, d(i - _w) + 1.0F)
                        If x > 0 Then best = Math.Min(best, d(i - _w - 1) + Diagonal)
                        If x < _w - 1 Then best = Math.Min(best, d(i - _w + 1) + Diagonal)
                    End If
                    d(i) = best
                Next
            Next
            For y = _h - 1 To 0 Step -1
                For x = _w - 1 To 0 Step -1
                    Dim i = y * _w + x, best = d(i)
                    If best > 0.5F Then
                        If x < _w - 1 Then best = Math.Min(best, d(i + 1) + 1.0F)
                        If y < _h - 1 Then
                            best = Math.Min(best, d(i + _w) + 1.0F)
                            If x < _w - 1 Then best = Math.Min(best, d(i + _w + 1) + Diagonal)
                            If x > 0 Then best = Math.Min(best, d(i + _w - 1) + Diagonal)
                        End If
                        d(i) = best
                    End If
                Next
            Next
            For i = 0 To d.Length - 1
                If values(i) < 0.0F Then d(i) = -d(i)
            Next
            Return d
        End Function

        ''' <summary>1 im Streifen um den Vorzeichenwechsel, nach aussen ueber ein halbes Feld auslaufend.</summary>
        Private Function BandAround(values As Single(), fields As Double) As Single()
            Dim band = SignedDistance(values, CInt(Math.Ceiling((fields + 1) * _r)))
            Dim outer = CSng((fields + 0.5) * _r), ramp = CSng(0.5 * _r)
            For i = 0 To band.Length - 1
                band(i) = Math.Max(0.0F, Math.Min(1.0F, (outer - Math.Abs(band(i))) / ramp))
            Next
            Return band
        End Function

        ''' <summary>Die Maske in Bildgroesse auf das Arbeitsraster gemittelt.</summary>
        Private Function Downsample(coverage As Byte()) As Single()
            Dim result = Rent()
            Dim w = _guide.Width, h = _guide.Height
            ImageProcessor.ForEachRow(_w, _h,
                Sub(gy)
                    Dim y0 = 0, y1 = 0
                    SubjectEdgeGuide.CellRange(gy, _h, h, y0, y1)
                    For gx = 0 To _w - 1
                        Dim x0 = 0, x1 = 0
                        SubjectEdgeGuide.CellRange(gx, _w, w, x0, x1)
                        Dim sum = 0
                        For y = y0 To y1 - 1
                            For x = x0 To x1 - 1
                                sum += coverage(y * w + x)
                            Next
                        Next
                        result(gy * _w + gx) = sum / (255.0F * (y1 - y0) * (x1 - x0))
                    Next
                End Sub)
            Return result
        End Function

        Private Function Grow(marked As Byte(), amount As Integer) As Byte()
            Dim result(marked.Length - 1) As Byte
            ImageProcessor.ForEachRow(_w, _h,
                Sub(y)
                    For x = 0 To _w - 1
                        For yy = Math.Max(0, y - amount) To Math.Min(_h - 1, y + amount)
                            For xx = Math.Max(0, x - amount) To Math.Min(_w - 1, x + amount)
                                If marked(yy * _w + xx) <> 0 Then
                                    result(y * _w + x) = 1
                                    GoTo found
                                End If
                            Next
                        Next
found:
                    Next
                End Sub)
            Return result
        End Function

        Private Function Soften(marked As Byte()) As Single()
            Dim values = Rent()
            For i = 0 To values.Length - 1
                values(i) = marked(i)
            Next
            Dim soft = Blur(values, _w, _h, 0.15 * _r)
            Release(values)
            Return soft
        End Function

        ''' <summary>Gaussglocke, getrennt nach Zeilen und Spalten, der Rand wird fortgesetzt.</summary>
        Private Shared Function Blur(values As Single(), w As Integer, h As Integer, sigma As Double, Optional serial As Boolean = False) As Single()
            Dim reach = Math.Max(1, CInt(Math.Ceiling(3 * sigma)))
            Dim kernel(2 * reach) As Single
            Dim total = 0.0
            For k = -reach To reach
                total += Math.Exp(-k * k / (2 * sigma * sigma))
            Next
            For k = -reach To reach
                kernel(k + reach) = CSng(Math.Exp(-k * k / (2 * sigma * sigma)) / total)
            Next
            Dim across(values.Length - 1) As Single, result(values.Length - 1) As Single
            Dim rowPass As Action(Of Integer) =
                Sub(y)
                    Dim o = y * w
                    For x = 0 To w - 1
                        Dim sum = 0.0F
                        For k = -reach To reach
                            sum += kernel(k + reach) * values(o + Math.Max(0, Math.Min(w - 1, x + k)))
                        Next
                        across(o + x) = sum
                    Next
                End Sub
            Dim columnPass As Action(Of Integer) =
                Sub(y)
                    Dim o = y * w
                    For k = -reach To reach
                        Dim s = Math.Max(0, Math.Min(h - 1, y + k)) * w, f = kernel(k + reach)
                        For x = 0 To w - 1
                            result(o + x) += f * across(s + x)
                        Next
                    Next
                End Sub
            If serial Then
                For y = 0 To h - 1
                    rowPass(y)
                Next
                For y = 0 To h - 1
                    columnPass(y)
                Next
            Else
                ImageProcessor.ForEachRow(w, h, rowPass)
                ImageProcessor.ForEachRow(w, h, columnPass)
            End If
            Return result
        End Function
    End Class

End Namespace
