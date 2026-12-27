Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Der Farbquerfehler, gemessen am Bild: welche Werte der Regler Rot/Cyan und Blau/Gelb
    ''' (ImageAdjustments.LensTcaRed, LensTcaBlue) die Kanaele Rot und Blau auf Gruen legen.
    '''
    ''' DAS VERFAHREN IST DAS DES MESSPROGRAMMS, Zeile fuer Zeile uebertragen
    ''' (FerrumBuild/FerrumPix/Diagnostics/Farbsaummessung/querfehler.py, kanten_punkte und schaetzung_kanten).
    ''' An jeder harten Kante liegt quer zur Kante ein Profil je Kanal; dessen 50-Prozent-Durchgang
    ''' ist die Lage der Kante in diesem Kanal. Eine symmetrische Unschaerfe (Laengsfehler)
    ''' verschiebt ihn nicht, ein radial verschobener Kanal schon, und zwar um den Versatz mal dem
    ''' Kosinus zwischen Kantenrichtung und Radius. Der Lageunterschied gegen Gruen wird robust
    ''' (Tukey, drei Runden) auf c * 0,00002 * r regrediert, mit einem konstanten Glied fuer den
    ''' Anteil, der nicht von der Lage abhaengt, und einem tangentialen Glied: bei einem echten
    ''' Querfehler ist es null, sonst ist es der Rauschboden der Schaetzung in Reglerschritten.
    '''
    ''' Gemessen auf einer Fassung mit rund 3000 Punkten langer Kante (Flaechenmittel wie die
    ''' BOX-Verkleinerung des Messprogramms). Der Reglerwert haengt nicht von der Groesse ab:
    ''' 0,00002 * Wert * r ist ein Anteil des Radius.
    '''
    ''' Geliefert wird ein Wert je Kanal nur, wenn (Messung C, querfehler_b2.txt):
    ''' - mindestens 2000 gueltige Kantenpunkte zwischen 20 und 95 Prozent des Radius da sind
    '''   (gezaehlt auf der verkleinerten Fassung, auf der gemessen wird),
    ''' - der Versatz bei 95 Prozent des Radius mindestens 0,08 Punkte betraegt (in Punkten des
    '''   ganzen Bildes),
    ''' - und der tangentiale Rauschboden nicht groesser ist als der Wert selbst. Diese Sicherung
    '''   verwirft Faelle wie die SX260 HS vor blauem Himmel, an denen sich die Masse widersprechen.
    ''' Sonst bleibt der Kanal bei 0, wie ohne Schaetzung.
    '''
    ''' Eine Abweichung vom Messprogramm gibt es: liegen mehr als 400000 Kandidaten vor, waehlt
    ''' das Messprogramm sie zufaellig aus (numpy), hier gleichmaessig verteilt in Lesereihenfolge.
    ''' Darunter rechnen beide dieselben Punkte.
    '''
    ''' Reine Rechnung, ohne Zustand ausser dem Zwischenspeicher der Ergebnisse je Datei
    ''' (<see cref="Remember"/>, <see cref="TryRecall"/>), damit Betrachter und Editor dieselbe Datei
    ''' nicht zweimal messen.
    ''' </summary>
    Public NotInheritable Class ChromaticAberrationEstimator

        ''' <summary>Die Fassung dieser Schaetzung, wie sie im Rezept steht
        ''' (ImageAdjustments.LensTcaAuto). Eine neue Fassung, die andere Werte liefert, bekommt eine
        ''' neue Nummer; gespeicherte Rezepte behalten ihre Werte.</summary>
        Public Const CurrentVersion As Integer = 1

        ''' <summary>Verschiebung je Reglerschritt als Anteil des Radius
        ''' (LensDataService.FineChromaticAberrationFactor).</summary>
        Public Const ShiftPerStep As Double = 0.00002
        ''' <summary>Lange Kante der Fassung, auf der gemessen wird.</summary>
        Public Const TargetLongEdge As Integer = 3000
        Public Const MinEdgePoints As Integer = 2000
        Public Const MinCornerShiftPixels As Double = 0.08
        Private Const MaxCandidates As Integer = 400000
        Private Const Border As Integer = 10
        Private Const ProfileHalfWidth As Single = 6.0F
        Private Const ProfileStep As Single = 0.25F

        Private Sub New()
        End Sub

        ''' <summary>Die verkleinerte Fassung eines Bildes: drei Ebenen, Werte 0 bis 1 in der
        ''' Kodierung des Bildes (sRGB), dazu die Masse des ganzen Bildes, an denen die Schwelle von
        ''' 0,08 Punkten gilt.</summary>
        Public NotInheritable Class ReducedImage
            Public Property Width As Integer
            Public Property Height As Integer
            Public Property Red As Single()
            Public Property Green As Single()
            Public Property Blue As Single()
            Public Property FullWidth As Integer
            Public Property FullHeight As Integer
        End Class

        ''' <summary>Das Ergebnis einer Schaetzung. Die Rohwerte stehen fuer Protokoll und Pruefung
        ''' da, in die Regler gehen <see cref="SliderRed"/> und <see cref="SliderBlue"/>.</summary>
        Public NotInheritable Class EstimateResult
            ''' <summary>Gueltige Kantenpunkte zwischen 20 und 95 Prozent des Radius.</summary>
            Public Property EdgePoints As Integer
            ''' <summary>Kandidaten nach der Kantensuche, vor der Auswahl von hoechstens 400000.</summary>
            Public Property Candidates As Integer
            Public Property RedValue As Double = Double.NaN
            Public Property BlueValue As Double = Double.NaN
            Public Property RedTangential As Double = Double.NaN
            Public Property BlueTangential As Double = Double.NaN
            Public Property RedDelivered As Boolean
            Public Property BlueDelivered As Boolean
            ''' <summary>Die Reglerwerte, ganzzahlig und auf -100 bis 100 begrenzt; 0 fuer einen
            ''' Kanal ohne Ergebnis.</summary>
            Public Property SliderRed As Integer
            Public Property SliderBlue As Integer
            ''' <summary>Rechenzeit der Schaetzung selbst (ohne Verkleinern), in Millisekunden.</summary>
            Public Property Milliseconds As Double

            ''' <summary>Hat wenigstens ein Kanal einen Wert?</summary>
            Public ReadOnly Property Found As Boolean
                Get
                    Return SliderRed <> 0 OrElse SliderBlue <> 0
                End Get
            End Property

            Public Function Describe() As String
                Return String.Format(Globalization.CultureInfo.InvariantCulture,
                    "n={0}; rot={1:F1} (tang {2:F1}) {3}; blau={4:F1} (tang {5:F1}) {6}; regler={7}/{8}; ms={9:F0}",
                    EdgePoints, RedValue, RedTangential, If(RedDelivered, "ja", "nein"),
                    BlueValue, BlueTangential, If(BlueDelivered, "ja", "nein"), SliderRed, SliderBlue, Milliseconds)
            End Function
        End Class

        ' ── Verkleinern ─────────────────────────────────────────────────────────

        ''' <summary>Die Gewichte einer Achse fuer die Verkleinerung, wie Pillow sie fuer den Filter
        ''' BOX rechnet (precompute_coeffs): je Zielpunkt die Quellpunkte, deren Mitte im Fenster
        ''' liegt, gleich gewichtet.</summary>
        Private NotInheritable Class AxisWeights
            Public Start As Integer()
            Public Count As Integer()
            Public Weights As Double()()
        End Class

        Private Shared Function BoxWeights(inSize As Integer, outSize As Integer) As AxisWeights
            Dim scale = CDbl(inSize) / outSize
            Dim filterScale = Math.Max(1.0, scale)
            Dim support = 0.5 * filterScale
            Dim ss = 1.0 / filterScale
            Dim result = New AxisWeights With {
                .Start = New Integer(outSize - 1) {},
                .Count = New Integer(outSize - 1) {},
                .Weights = New Double(outSize - 1)() {}}
            For xx = 0 To outSize - 1
                Dim center = (xx + 0.5) * scale
                Dim xmin = CInt(Math.Truncate(center - support + 0.5))
                If xmin < 0 Then xmin = 0
                Dim xmax = CInt(Math.Truncate(center + support + 0.5))
                If xmax > inSize Then xmax = inSize
                xmax -= xmin
                Dim k = New Double(Math.Max(0, xmax) - 1) {}
                Dim sum = 0.0
                For x = 0 To xmax - 1
                    Dim arg = (x + xmin - center + 0.5) * ss
                    Dim w = If(arg > -0.5 AndAlso arg <= 0.5, 1.0, 0.0)
                    k(x) = w
                    sum += w
                Next
                If sum <> 0.0 Then
                    For x = 0 To xmax - 1
                        k(x) /= sum
                    Next
                End If
                result.Start(xx) = xmin
                result.Count(xx) = Math.Max(0, xmax)
                result.Weights(xx) = k
            Next
            Return result
        End Function

        ''' <summary>Die Groesse der Fassung, auf der gemessen wird. Wie das Messprogramm: erst ab
        ''' einem Faktor ueber 1,05 wird verkleinert, gerundet wie in Python (zur geraden Zahl).</summary>
        Public Shared Function ReducedSize(width As Integer, height As Integer) As (Width As Integer, Height As Integer)
            Dim factor = Math.Max(width, height) / CDbl(TargetLongEdge)
            If factor <= 1.05 Then Return (width, height)
            Return (CInt(Math.Round(width / factor, MidpointRounding.ToEven)),
                    CInt(Math.Round(height / factor, MidpointRounding.ToEven)))
        End Function

        ''' <summary>Verkleinert ein Bild aus drei Ebenen (Werte 0 bis 1). Fuer die Pruefung und fuer
        ''' Bilder, die schon als Ebenen vorliegen; die Anwendung liest den Zwischenspeicher des
        ''' Decodes mit <see cref="ReduceBgra"/>.</summary>
        Public Shared Function ReducePlanes(red As Single(), green As Single(), blue As Single(),
                                            width As Integer, height As Integer) As ReducedImage
            If red Is Nothing OrElse green Is Nothing OrElse blue Is Nothing OrElse width < 1 OrElse height < 1 Then Return Nothing
            Dim planes = {red, green, blue}
            Return Reduce(width, height,
                          Sub(y As Integer, rows As Single()(), scratch As Byte())
                              For c = 0 To 2
                                  Array.Copy(planes(c), y * width, rows(c), 0, width)
                              Next
                          End Sub)
        End Function

        ''' <summary>Verkleinert ein Bild im Speicherformat Bgra8888 (deckend), wie es der
        ''' Zwischenspeicher des RAW-Decodes haelt. Die Werte werden wie im Messprogramm als
        ''' Anteil (Byte durch 255) gelesen.</summary>
        Friend Shared Function ReduceBgra(pixels As IntPtr, rowBytes As Integer, width As Integer, height As Integer) As ReducedImage
            If pixels = IntPtr.Zero OrElse width < 1 OrElse height < 1 Then Return Nothing
            Return Reduce(width, height,
                          Sub(y As Integer, rows As Single()(), scratch As Byte())
                              Marshal.Copy(IntPtr.Add(pixels, y * rowBytes), scratch, 0, width * 4)
                              Dim r = rows(0), g = rows(1), b = rows(2)
                              For x = 0 To width - 1
                                  b(x) = CSng(scratch(x * 4)) / 255.0F
                                  g(x) = CSng(scratch(x * 4 + 1)) / 255.0F
                                  r(x) = CSng(scratch(x * 4 + 2)) / 255.0F
                              Next
                          End Sub)
        End Function

        ''' <summary>Die Zeilenpuffer eines Fadens beim Verkleinern.</summary>
        Private NotInheritable Class ReduceBuffers
            Friend ReadOnly Rows As Single()()
            Friend ReadOnly Reduced As Single()()
            Friend ReadOnly Sums As Double()()
            ''' <summary>Eine Quellzeile im Speicherformat, vier Byte je Punkt.</summary>
            Friend ReadOnly Scratch As Byte()

            Friend Sub New(width As Integer, outWidth As Integer)
                Rows = {New Single(width - 1) {}, New Single(width - 1) {}, New Single(width - 1) {}}
                Reduced = {New Single(outWidth - 1) {}, New Single(outWidth - 1) {}, New Single(outWidth - 1) {}}
                Sums = {New Double(outWidth - 1) {}, New Double(outWidth - 1) {}, New Double(outWidth - 1) {}}
                Scratch = New Byte(width * 4 - 1) {}
            End Sub
        End Class

        ''' <summary>Die Verkleinerung selbst, getrennt in zwei Durchgaenge wie bei Pillow: erst
        ''' waagerecht (Summe in doppelter Genauigkeit, Ablage in einfacher), dann senkrecht. Je
        ''' Zielzeile werden die Quellzeilen frisch gelesen; so braucht es keinen Zwischenpuffer von
        ''' Bildgroesse. Die Zeilenpuffer gehoeren dem Faden (<see cref="ReduceBuffers"/>).</summary>
        Private Shared Function Reduce(width As Integer, height As Integer,
                                       readRow As Action(Of Integer, Single()(), Byte())) As ReducedImage
            Dim size = ReducedSize(width, height)
            Dim result = New ReducedImage With {
                .Width = size.Width, .Height = size.Height, .FullWidth = width, .FullHeight = height,
                .Red = New Single(size.Width * size.Height - 1) {},
                .Green = New Single(size.Width * size.Height - 1) {},
                .Blue = New Single(size.Width * size.Height - 1) {}}
            Dim targets = {result.Red, result.Green, result.Blue}
            If size.Width = width AndAlso size.Height = height Then
                Parallel.For(0, height,
                    Function() New ReduceBuffers(width, 0),
                    Function(y As Integer, state As ParallelLoopState, buffers As ReduceBuffers) As ReduceBuffers
                        readRow(y, buffers.Rows, buffers.Scratch)
                        For c = 0 To 2
                            Array.Copy(buffers.Rows(c), 0, targets(c), y * width, width)
                        Next
                        Return buffers
                    End Function,
                    Sub(buffers As ReduceBuffers)
                    End Sub)
                Return result
            End If
            Dim horizontal = BoxWeights(width, size.Width)
            Dim vertical = BoxWeights(height, size.Height)
            Dim outWidth = size.Width
            Parallel.For(0, size.Height,
                Function() New ReduceBuffers(width, outWidth),
                Function(yy As Integer, state As ParallelLoopState, buffers As ReduceBuffers) As ReduceBuffers
                    Dim rows = buffers.Rows
                    Dim reduced = buffers.Reduced
                    Dim sums = buffers.Sums
                    For c = 0 To 2
                        Array.Clear(sums(c))
                    Next
                    Dim ky = vertical.Weights(yy)
                    For j = 0 To vertical.Count(yy) - 1
                        readRow(vertical.Start(yy) + j, rows, buffers.Scratch)
                        For c = 0 To 2
                            Dim row = rows(c)
                            Dim line = reduced(c)
                            For xx = 0 To outWidth - 1
                                Dim kx = horizontal.Weights(xx)
                                Dim start = horizontal.Start(xx)
                                Dim s = 0.0
                                For x = 0 To horizontal.Count(xx) - 1
                                    s += row(start + x) * kx(x)
                                Next
                                line(xx) = CSng(s)
                            Next
                            Dim acc = sums(c)
                            For xx = 0 To outWidth - 1
                                acc(xx) += line(xx) * ky(j)
                            Next
                        Next
                    Next
                    For c = 0 To 2
                        Dim acc = sums(c)
                        Dim target = targets(c)
                        Dim offset = yy * outWidth
                        For xx = 0 To outWidth - 1
                            target(offset + xx) = CSng(acc(xx))
                        Next
                    Next
                    Return buffers
                End Function,
                Sub(buffers As ReduceBuffers)
                End Sub)
            Return result
        End Function

        ' ── Schaetzung ──────────────────────────────────────────────────────────

        ''' <summary>sRGB-Kodierung zurueck ins lineare Licht (linear() im Messprogramm).</summary>
        Private Shared Function ToLinear(v As Single) As Single
            If v <= 0.04045F Then Return v / 12.92F
            Return CSng(Math.Pow((v + 0.055F) / 1.055F, 2.4))
        End Function

        ''' <summary>Gaussfilter mit Breite 1 (falte() des Messprogramms): Kern ueber drei Punkte je
        ''' Seite, Rand wiederholt, erst senkrecht, dann waagerecht.</summary>
        Private Shared Function GaussBlur1(source As Single(), width As Integer, height As Integer) As Single()
            Const radius = 3
            Dim kernel = New Single(2 * radius) {}
            Dim sum = 0.0
            Dim raw = New Double(2 * radius) {}
            For i = 0 To 2 * radius
                Dim x = CDbl(i - radius)
                raw(i) = Math.Exp(-0.5 * x * x)
                sum += raw(i)
            Next
            For i = 0 To 2 * radius
                kernel(i) = CSng(raw(i) / sum)
            Next
            Dim between = GC.AllocateUninitializedArray(Of Single)(source.Length)
            Parallel.For(0, height,
                Sub(y)
                    Dim offset = y * width
                    For x = 0 To width - 1
                        Dim acc = 0.0F
                        For i = 0 To 2 * radius
                            Dim sy = Math.Min(height - 1, Math.Max(0, y + i - radius))
                            acc += kernel(i) * source(sy * width + x)
                        Next
                        between(offset + x) = acc
                    Next
                End Sub)
            Dim result = GC.AllocateUninitializedArray(Of Single)(source.Length)
            Parallel.For(0, height,
                Sub(y)
                    Dim offset = y * width
                    For x = 0 To width - 1
                        Dim acc = 0.0F
                        For i = 0 To 2 * radius
                            Dim sx = Math.Min(width - 1, Math.Max(0, x + i - radius))
                            acc += kernel(i) * between(offset + sx)
                        Next
                        result(offset + x) = acc
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Bilineare Abtastung wie bilinear() des Messprogramms: auf das Bild geklemmt,
        ''' Gewichte in einfacher Genauigkeit.</summary>
        Private Shared Function Bilinear(image As Single(), width As Integer, height As Integer, x As Double, y As Double) As Single
            x = Math.Min(Math.Max(x, 0.0), width - 1.001)
            y = Math.Min(Math.Max(y, 0.0), height - 1.001)
            Dim x0 = CInt(Math.Truncate(x))
            Dim y0 = CInt(Math.Truncate(y))
            Dim fx = CSng(x - x0)
            Dim fy = CSng(y - y0)
            Dim row0 = y0 * width
            Dim row1 = row0 + width
            Dim upper = image(row0 + x0) * (1.0F - fx) + image(row0 + x0 + 1) * fx
            Dim lower = image(row1 + x0) * (1.0F - fx) + image(row1 + x0 + 1) * fx
            Return upper * (1.0F - fy) + lower * fy
        End Function

        ''' <summary>Die Kantenpunkte (kanten_punkte im Messprogramm): je Punkt Radius als Anteil der
        ''' halben Diagonale, die Kosinus radial und tangential, die Lageunterschiede von Rot und
        ''' Blau gegen Gruen und ob der Punkt gilt.</summary>
        Private NotInheritable Class EdgeSamples
            Public Count As Integer
            Public Candidates As Integer
            Public RadiusFraction As Double()
            Public Radial As Double()
            Public Tangential As Double()
            Public RedOffset As Single()
            Public BlueOffset As Single()
            Public Valid As Boolean()
            Public Half As Double
        End Class

        Private Shared Function FindEdgePoints(image As ReducedImage) As EdgeSamples
            Dim w = image.Width, h = image.Height
            Dim encoded = {image.Red, image.Green, image.Blue}
            Dim linear = New Single(2)() {}
            For c = 0 To 2
                Dim source = encoded(c)
                Dim target = GC.AllocateUninitializedArray(Of Single)(source.Length)
                Parallel.For(0, h,
                    Sub(y)
                        Dim offset = y * w
                        For x = 0 To w - 1
                            target(offset + x) = ToLinear(source(offset + x))
                        Next
                    End Sub)
                linear(c) = target
            Next
            ' Der Gradient am GEFILTERTEN Gruen in der Kodierung des Bildes, wie im Messprogramm.
            Dim g = GaussBlur1(image.Green, w, h)
            Dim gx = GC.AllocateUninitializedArray(Of Single)(g.Length)
            Dim gy = GC.AllocateUninitializedArray(Of Single)(g.Length)
            Dim magnitude = GC.AllocateUninitializedArray(Of Single)(g.Length)
            Parallel.For(0, h,
                Sub(y)
                    Dim offset = y * w
                    For x = 0 To w - 1
                        Dim dx = 0.0F, dy = 0.0F
                        If x > 0 AndAlso x < w - 1 Then dx = (g(offset + x + 1) - g(offset + x - 1)) * 0.5F
                        If y > 0 AndAlso y < h - 1 Then dy = (g(offset + w + x) - g(offset - w + x)) * 0.5F
                        gx(offset + x) = dx
                        gy(offset + x) = dy
                        magnitude(offset + x) = CSng(Math.Sqrt(CDbl(dx) * dx + CDbl(dy) * dy))
                    Next
                End Sub)
            ' Kandidaten: Gradient ueber der Schwelle im Inneren, und nur das oertliche Maximum quer
            ' zur Kante (eine Kante, ein Punkt). Je Zeile gesammelt, damit die Reihenfolge die
            ' Lesereihenfolge bleibt.
            Dim perRow(h - 1) As List(Of Integer)
            Parallel.For(Border, Math.Max(Border, h - Border),
                Sub(y)
                    Dim found = New List(Of Integer)()
                    Dim offset = y * w
                    For x = Border To w - Border - 1
                        Dim m0 = magnitude(offset + x)
                        If Not (m0 > 0.05F) Then Continue For
                        Dim nx = gx(offset + x) / m0
                        Dim ny = gy(offset + x) / m0
                        Dim m1 = Bilinear(magnitude, w, h, x + CDbl(nx), y + CDbl(ny))
                        Dim m2 = Bilinear(magnitude, w, h, x - CDbl(nx), y - CDbl(ny))
                        If m0 >= m1 AndAlso m0 >= m2 Then found.Add(x)
                    Next
                    perRow(y) = found
                End Sub)
            Dim xsAll = New List(Of Integer)()
            Dim ysAll = New List(Of Integer)()
            For y = 0 To h - 1
                If perRow(y) Is Nothing Then Continue For
                For Each x In perRow(y)
                    xsAll.Add(x)
                    ysAll.Add(y)
                Next
            Next
            Dim total = xsAll.Count
            Dim count = Math.Min(total, MaxCandidates)
            Dim xs = New Integer(count - 1) {}
            Dim ys = New Integer(count - 1) {}
            For i = 0 To count - 1
                Dim source = If(total > MaxCandidates, CInt((CLng(i) * total) \ MaxCandidates), i)
                xs(i) = xsAll(source)
                ys(i) = ysAll(source)
            Next

            Dim steps = CInt(Math.Round(2 * ProfileHalfWidth / ProfileStep)) + 1
            Dim offsets = New Single(steps - 1) {}
            For i = 0 To steps - 1
                offsets(i) = -ProfileHalfWidth + i * ProfileStep
            Next
            Dim positions = New Single(2)() {}
            For c = 0 To 2
                positions(c) = New Single(count - 1) {}
            Next
            Dim valid = New Boolean(count - 1) {}
            Dim cx = (w - 1) / 2.0, cy = (h - 1) / 2.0
            Dim half = Math.Sqrt(CDbl(w) * w + CDbl(h) * h) / 2.0
            Dim radiusFraction = New Double(count - 1) {}
            Dim radial = New Double(count - 1) {}
            Dim tangential = New Double(count - 1) {}
            Parallel.For(0, count,
                Function() New Single(steps - 1) {},
                Function(i As Integer, state As ParallelLoopState, profile As Single()) As Single()
                    Dim x = xs(i), y = ys(i)
                    Dim offset = y * w + x
                    Dim m = magnitude(offset)
                    Dim nx = gx(offset) / m
                    Dim ny = gy(offset) / m
                    Dim ok = True
                    For c = 0 To 2
                        Dim plane = linear(c)
                        For s = 0 To steps - 1
                            Dim t = offsets(s)
                            Dim px = x + CDbl(t * nx)
                            Dim py = y + CDbl(t * ny)
                            profile(s) = Bilinear(plane, w, h, px, py)
                        Next
                        Dim lo = (((profile(0) + profile(1)) + profile(2)) + profile(3)) + profile(4)
                        lo /= 5.0F
                        Dim hi = (((profile(steps - 5) + profile(steps - 4)) + profile(steps - 3)) + profile(steps - 2)) + profile(steps - 1)
                        hi /= 5.0F
                        Dim span = hi - lo
                        ' Ein deutlicher Sprung von dunkel nach hell, die helle Seite nicht ausgefressen.
                        Dim channelOk = span > 0.02F + 0.3F * Math.Max(lo, 0.0F) AndAlso hi < 0.85F
                        Dim divisor = If(span > 0.000001F, span, 1.0F)
                        ' Der erste Durchgang durch 0,5 von unten, linear dazwischen.
                        Dim first = -1
                        For s = 0 To steps - 1
                            If (profile(s) - lo) / divisor >= 0.5F Then
                                first = s
                                Exit For
                            End If
                        Next
                        If first <= 0 Then channelOk = False
                        Dim index = Math.Min(steps - 1, Math.Max(1, If(first < 0, 0, first)))
                        Dim a = (profile(index - 1) - lo) / divisor
                        Dim b = (profile(index) - lo) / divisor
                        Dim position = offsets(index - 1) + 0.25F * (0.5F - a) / Math.Max(b - a, 0.000001F)
                        ' Monoton genug: nach dem Durchgang nicht wieder unter 0,3 (keine Doppelkante).
                        Dim after = 1.0F
                        For s = index + 1 To steps - 1
                            after = Math.Min(after, (profile(s) - lo) / divisor)
                        Next
                        If Not (after > 0.3F) Then channelOk = False
                        positions(c)(i) = position
                        If Not channelOk Then ok = False
                    Next
                    valid(i) = ok
                    Dim rx = x - cx, ry = y - cy
                    Dim rr = Math.Sqrt(rx * rx + ry * ry)
                    Dim norm = Math.Max(rr, 1.0)
                    radial(i) = (nx * rx + ny * ry) / norm
                    tangential(i) = (-nx * ry + ny * rx) / norm
                    radiusFraction(i) = rr / half
                    Return profile
                End Function,
                Sub(profile As Single())
                End Sub)
            Dim redOffset = New Single(count - 1) {}
            Dim blueOffset = New Single(count - 1) {}
            For i = 0 To count - 1
                redOffset(i) = positions(0)(i) - positions(1)(i)
                blueOffset(i) = positions(2)(i) - positions(1)(i)
            Next
            Return New EdgeSamples With {
                .Count = count, .Candidates = total, .RadiusFraction = radiusFraction, .Radial = radial, .Tangential = tangential,
                .RedOffset = redOffset, .BlueOffset = blueOffset, .Valid = valid, .Half = half}
        End Function

        ''' <summary>Median wie numpy: bei gerader Anzahl das Mittel der beiden mittleren Werte.</summary>
        Private Shared Function Median(values As Double()) As Double
            If values.Length = 0 Then Return 0.0
            Dim sorted = DirectCast(values.Clone(), Double())
            Array.Sort(sorted)
            Dim middle = sorted.Length \ 2
            If sorted.Length Mod 2 = 1 Then Return sorted(middle)
            Return (sorted(middle - 1) + sorted(middle)) / 2.0
        End Function

        ''' <summary>Loest das gewichtete Ausgleichsproblem mit drei Spalten ueber die
        ''' Normalgleichungen (Gauss mit Spaltenpivot). Nothing, wenn es singulaer ist.</summary>
        Private Shared Function SolveWeighted(columns As Double()(), target As Double(), weights As Double()) As Double()
            Const k = 3
            Dim n = target.Length
            Dim a = New Double(k - 1, k) {}
            For r = 0 To k - 1
                For c = r To k - 1
                    Dim s = 0.0
                    Dim cr = columns(r), cc = columns(c)
                    For i = 0 To n - 1
                        s += weights(i) * cr(i) * cc(i)
                    Next
                    a(r, c) = s
                    a(c, r) = s
                Next
                Dim t = 0.0
                Dim colR = columns(r)
                For i = 0 To n - 1
                    t += weights(i) * colR(i) * target(i)
                Next
                a(r, k) = t
            Next
            For p = 0 To k - 1
                Dim best = p
                For r = p + 1 To k - 1
                    If Math.Abs(a(r, p)) > Math.Abs(a(best, p)) Then best = r
                Next
                If Math.Abs(a(best, p)) < 1.0E-300 Then Return Nothing
                If best <> p Then
                    For c = 0 To k
                        Dim tmp = a(p, c) : a(p, c) = a(best, c) : a(best, c) = tmp
                    Next
                End If
                For r = p + 1 To k - 1
                    Dim f = a(r, p) / a(p, p)
                    For c = p To k
                        a(r, c) -= f * a(p, c)
                    Next
                Next
            Next
            Dim result = New Double(k - 1) {}
            For r = k - 1 To 0 Step -1
                Dim s = a(r, k)
                For c = r + 1 To k - 1
                    s -= a(r, c) * result(c)
                Next
                result(r) = s / a(r, r)
            Next
            Return result
        End Function

        ''' <summary>Die robuste Regression je Kanal (schaetzung_kanten, Ordnung 0): Lageunterschied
        ''' = k + c * Schritt * r_px * Wert + ct * Schritt * r_px * t, Tukey-Gewichte, drei Runden.
        ''' Rueckgabe (Wert, tangential) oder Nothing.</summary>
        Private Shared Function FitChannel(points As EdgeSamples, selected As Integer(), red As Boolean) As (Value As Double, Tangential As Double)?
            Dim n = selected.Length
            Dim ones = New Double(n - 1) {}
            Dim radialColumn = New Double(n - 1) {}
            Dim tangentialColumn = New Double(n - 1) {}
            Dim target = New Double(n - 1) {}
            For j = 0 To n - 1
                Dim i = selected(j)
                Dim basis = ShiftPerStep * points.RadiusFraction(i) * points.Half
                ones(j) = 1.0
                radialColumn(j) = points.Radial(i) * basis
                tangentialColumn(j) = points.Tangential(i) * basis
                target(j) = If(red, points.RedOffset(i), points.BlueOffset(i))
            Next
            Dim columns = {ones, radialColumn, tangentialColumn}
            Dim weights = New Double(n - 1) {}
            For j = 0 To n - 1
                weights(j) = 1.0
            Next
            Dim coef As Double() = Nothing
            For round = 1 To 3
                coef = SolveWeighted(columns, target, weights)
                If coef Is Nothing Then Return Nothing
                Dim residual = New Double(n - 1) {}
                Dim absolute = New List(Of Double)(n)
                For j = 0 To n - 1
                    residual(j) = target(j) - (coef(0) + radialColumn(j) * coef(1) + tangentialColumn(j) * coef(2))
                    If weights(j) > 0 Then absolute.Add(Math.Abs(residual(j)))
                Next
                Dim mad = 1.4826 * Median(absolute.ToArray()) + 0.000001
                For j = 0 To n - 1
                    Dim u = residual(j) / (4.685 * mad)
                    weights(j) = If(Math.Abs(u) < 1.0, (1.0 - u * u) * (1.0 - u * u), 0.0)
                Next
            Next
            Return (coef(1), coef(2))
        End Function

        ''' <summary>Schaetzt die beiden Reglerwerte aus einer verkleinerten Fassung.</summary>
        Public Shared Function Estimate(image As ReducedImage) As EstimateResult
            Dim clock = Stopwatch.StartNew()
            Dim result = New EstimateResult()
            If image Is Nothing OrElse image.Width < 2 * Border + 3 OrElse image.Height < 2 * Border + 3 Then Return result
            Dim points = FindEdgePoints(image)
            Dim selected = New List(Of Integer)()
            For i = 0 To points.Count - 1
                If points.Valid(i) AndAlso Math.Abs(points.Radial(i)) > 0.3 AndAlso
                   points.RadiusFraction(i) >= 0.2 AndAlso points.RadiusFraction(i) < 0.95 Then selected.Add(i)
            Next
            result.EdgePoints = selected.Count
            result.Candidates = points.Candidates
            If selected.Count >= 200 Then
                Dim chosen = selected.ToArray()
                Dim fitRed = FitChannel(points, chosen, red:=True)
                Dim fitBlue = FitChannel(points, chosen, red:=False)
                If fitRed.HasValue Then
                    result.RedValue = fitRed.Value.Value
                    result.RedTangential = fitRed.Value.Tangential
                End If
                If fitBlue.HasValue Then
                    result.BlueValue = fitBlue.Value.Value
                    result.BlueTangential = fitBlue.Value.Tangential
                End If
            End If
            ' Die Schwelle in Punkten des GANZEN Bildes, wie sie die Messung festgelegt hat.
            Dim fullHalf = Math.Sqrt(CDbl(image.FullWidth) * image.FullWidth + CDbl(image.FullHeight) * image.FullHeight) / 2.0
            result.RedDelivered = Delivers(result.EdgePoints, result.RedValue, result.RedTangential, fullHalf)
            result.BlueDelivered = Delivers(result.EdgePoints, result.BlueValue, result.BlueTangential, fullHalf)
            result.SliderRed = If(result.RedDelivered, ToSlider(result.RedValue), 0)
            result.SliderBlue = If(result.BlueDelivered, ToSlider(result.BlueValue), 0)
            result.Milliseconds = clock.Elapsed.TotalMilliseconds
            Return result
        End Function

        Private Shared Function Delivers(pointCount As Integer, value As Double, tangential As Double, fullHalf As Double) As Boolean
            If pointCount < MinEdgePoints OrElse Double.IsNaN(value) Then Return False
            If Math.Abs(value) * ShiftPerStep * 0.95 * fullHalf < MinCornerShiftPixels Then Return False
            If Double.IsNaN(tangential) OrElse Math.Abs(tangential) > Math.Abs(value) Then Return False
            Return True
        End Function

        Private Shared Function ToSlider(value As Double) As Integer
            Return CInt(Math.Max(-100.0, Math.Min(100.0, Math.Round(value, MidpointRounding.AwayFromZero))))
        End Function

        ' ── Zwischenspeicher je Datei ───────────────────────────────────────────

        ' Die Ergebnisse der letzten Dateien, damit Betrachter und Editor dieselbe Datei nicht zweimal
        ' messen und ein erneutes Oeffnen in derselben Sitzung nicht neu rechnet. Der Schluessel
        ' traegt alles, was das gemessene Bild aendert (RawDecodeService.ChromaticEstimateKey).
        Private Shared ReadOnly _memoryLock As New Object()
        Private Shared ReadOnly _memory As New Dictionary(Of String, EstimateResult)(StringComparer.Ordinal)
        Private Shared ReadOnly _memoryOrder As New LinkedList(Of String)()
        Private Const MemorySize As Integer = 64

        Friend Shared Sub Remember(key As String, value As EstimateResult)
            If String.IsNullOrEmpty(key) OrElse value Is Nothing Then Return
            SyncLock _memoryLock
                If _memory.ContainsKey(key) Then _memoryOrder.Remove(key)
                _memory(key) = value
                _memoryOrder.AddLast(key)
                While _memoryOrder.Count > MemorySize
                    _memory.Remove(_memoryOrder.First.Value)
                    _memoryOrder.RemoveFirst()
                End While
            End SyncLock
        End Sub

        Friend Shared Function TryRecall(key As String) As EstimateResult
            If String.IsNullOrEmpty(key) Then Return Nothing
            SyncLock _memoryLock
                Dim value As EstimateResult = Nothing
                Return If(_memory.TryGetValue(key, value), value, Nothing)
            End SyncLock
        End Function

        ''' <summary>Den Zwischenspeicher der Ergebnisse leeren (Pruefstand, Messprogramme).</summary>
        Public Shared Sub Forget()
            SyncLock _memoryLock
                _memory.Clear()
                _memoryOrder.Clear()
            End SyncLock
        End Sub
    End Class
End Namespace
