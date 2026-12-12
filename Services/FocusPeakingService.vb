Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Fokus-Peaking: eine Ebene, die scharfe Kanten des angezeigten Bildes farbig
    ''' markiert, damit man beim Aussortieren sieht, wo das Bild scharf ist, ohne auf 100 Prozent zu
    ''' gehen.
    '''
    ''' <para>WIE: entschieden wird nach der UNSCHAERFE der Kante, nicht nach ihrer Hoehe. Das Bild
    ''' wird mit bekannter Staerke (Gauss, <see cref="ReblurSigma"/>) noch einmal weichgezeichnet. Eine
    ''' Kante der Unschaerfe s hat vorher die Steilheit h/s, nachher h/Wurzel(s^2 + s0^2); im
    ''' Verhaeltnis beider kuerzt sich die Hoehe h weg, uebrig bleibt die Unschaerfe.
    ''' Eine harte Stufe ergibt mit unserem Kantenmass rund 1,57, Unschaerfe 0,7 rund 1,40, 1,0 rund
    ''' 1,28, 1,4 rund 1,18, 2,0 rund 1,10. So zeigt auch ein kontrastarmes Bild, wo es scharf ist, und
    ''' ein ganz unscharfes bleibt leer, gleich wie hoch seine Kanten sind.</para>
    '''
    ''' <para>Kantenmass ist der Sobel-Betrag der Helligkeit (Rec. 709 auf den sRGB-Werten) durch vier,
    ''' damit eine harte Stufe der Hoehe h den Wert h ergibt. Eine deutliche Kante (ab
    ''' <see cref="ClearHeight"/>) gilt als scharf, solange sie nicht klar verwaschen ist
    ''' (<see cref="ClearRatio"/>). Eine schwaechere muss scharf SEIN (<see cref="FaintRatio"/>),
    ''' zusammenhaengen und ueber dem Rauschen liegen: Rauschen ist selbst fein und saehe im Verhaeltnis
    ''' scharf aus. Seine Staerke kommt aus den ruhigsten Kacheln des Bildes; in einem stark
    ''' verrauschten Bild steigt die Schwelle bis <see cref="ClearHeight"/>.</para>
    '''
    ''' <para>Markiert wird um einen Bildpunkt verbreitert, sonst gingen die Linien beim Einpassen in
    ''' der Verkleinerung unter. Gerechnet wird auf hoechstens <see cref="MaxEdge"/> Bildpunkten der
    ''' laengeren Kante, die Ebene wird wie das Bild auf die Anzeige gestreckt.</para></summary>
    Public NotInheritable Class FocusPeakingService
        Private Sub New()
        End Sub

        Public Const MaxEdge As Integer = 3000

        ''' <summary>Ab dieser Hoehe ist eine Kante deutlich: es genuegt, dass sie nicht verwaschen
        ''' ist. Zugleich die Obergrenze der Schwelle fuer schwaechere Kanten.</summary>
        Public Const ClearHeight As Double = 0.2

        ''' <summary>Darunter wird nie markiert, auch im rauschfreien Bild nicht. Tiefer liesse feine
        ''' Textur ganze Flaechen zudecken.</summary>
        Public Const FaintHeight As Double = 0.1

        ''' <summary>Steilheit vorher zu nachher, die eine deutliche Kante mindestens braucht
        ''' (Unschaerfe bis rund 1,4 Bildpunkte).</summary>
        Private Const ClearRatio As Single = 1.18F

        ''' <summary>Dasselbe fuer eine schwache Kante (bis rund 1,0 Bildpunkte).</summary>
        Private Const FaintRatio As Single = 1.29F

        ''' <summary>Staerke der zweiten Weichzeichnung in Bildpunkten.</summary>
        Private Const ReblurSigma As Double = 1.0

        ''' <summary>So viel Steilheit, als Anteil der Schwelle, muss nach der Weichzeichnung uebrig
        ''' sein. Einzelne helle Punkte verschwinden darin, Kanten nicht.</summary>
        Private Const RemainingShare As Single = 0.35F

        ''' <summary>Schwelle ueber dem Rauschen der Kantenwerte, in Standardabweichungen.</summary>
        Private Const NoiseFactor As Double = 7.0

        ''' <summary>So viele Treffer braucht eine schwache Kante in ihrer 3x3-Umgebung, sie selbst
        ''' eingeschlossen.</summary>
        Private Const FaintNeighbours As Integer = 4

        ''' <summary>Die Farbe der Markierung: ein kraeftiges Rot, das auf Haut, Laub und Himmel
        ''' gleichermassen heraussticht.</summary>
        Public Shared ReadOnly MarkColor As New SKColor(255, 40, 40, 255)

        ''' <summary>Die Markierungsebene zu <paramref name="source"/>: durchsichtig, scharfe Kanten in
        ''' <see cref="MarkColor"/>. Nothing bei leerer Quelle. Beliebiger Faden; die Quelle wird nur
        ''' gelesen.</summary>
        Public Shared Function Build(source As SKBitmap) As SKBitmap
            If source Is Nothing OrElse source.Width < 3 OrElse source.Height < 3 Then Return Nothing
            Dim scale = Math.Min(1.0, MaxEdge / CDbl(Math.Max(source.Width, source.Height)))
            Dim width = Math.Max(3, CInt(Math.Round(source.Width * scale)))
            Dim height = Math.Max(3, CInt(Math.Round(source.Height * scale)))

            Dim luma(width * height - 1) As Single
            Using work = If(scale < 1.0, ImageProcessor.ResizeFast(source, New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)), Nothing)
                Dim pixels = If(work, source)
                If pixels Is Nothing Then Return Nothing
                Using readable = If(pixels.ColorType = SKColorType.Bgra8888, Nothing, ImageProcessor.CopyBitmap(pixels, SKColorType.Bgra8888))
                    Dim bgra = If(readable, pixels)
                    Dim bytes = bgra.Bytes
                    Dim stride = bgra.RowBytes
                    Parallel.For(0, height,
                        Sub(y)
                            Dim row = y * stride
                            Dim o = y * width
                            For x = 0 To width - 1
                                Dim i = row + x * 4
                                luma(o + x) = CSng((0.0722 * bytes(i) + 0.7152 * bytes(i + 1) + 0.2126 * bytes(i + 2)) / 255.0)
                            Next
                        End Sub)
                End Using
            End Using

            Dim steepness = EdgeSteepness(luma, width, height)
            Dim faintLimit = CSng(Math.Min(ClearHeight, Math.Max(FaintHeight, NoiseFactor * EstimateEdgeNoise(luma, steepness, width, height))))
            Dim reblurred = EdgeSteepness(Reblur(luma, width, height), width, height)

            ' 0 nichts, 1 schwache Kante (braucht Nachbarn), 2 deutliche Kante.
            Dim marks(width * height - 1) As Byte
            Dim clearLimit = CSng(ClearHeight)
            Dim remaining = RemainingShare * faintLimit
            Parallel.For(1, height - 1,
                Sub(y)
                    For i = y * width + 1 To y * width + width - 2
                        Dim before = steepness(i)
                        If before < faintLimit Then Continue For
                        Dim after = reblurred(i)
                        If after < remaining Then Continue For
                        If before >= clearLimit Then
                            If before >= ClearRatio * after Then marks(i) = 2
                        ElseIf before >= FaintRatio * after Then
                            marks(i) = 1
                        End If
                    Next
                End Sub)

            Dim marked(width * height - 1) As Boolean
            Parallel.For(1, height - 1,
                Sub(y)
                    For i = y * width + 1 To y * width + width - 2
                        If marks(i) = 0 Then Continue For
                        If marks(i) = 2 Then marked(i) = True : Continue For
                        Dim hits = 0
                        For o = i - width To i + width Step width
                            If marks(o - 1) <> 0 Then hits += 1
                            If marks(o) <> 0 Then hits += 1
                            If marks(o + 1) <> 0 Then hits += 1
                        Next
                        If hits >= FaintNeighbours Then marked(i) = True
                    Next
                End Sub)

            ' Um einen Bildpunkt verbreitern und in die Ebene schreiben.
            Dim overlay = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))
            Dim target = overlay.GetPixels()
            Dim outStride = overlay.RowBytes
            Dim cb = MarkColor.Blue, cg = MarkColor.Green, cr = MarkColor.Red, ca = MarkColor.Alpha
            Parallel.For(0, height,
                Function() New Byte(width * 4 - 1) {},
                Function(y, state, line)
                    Array.Clear(line, 0, line.Length)
                    For yy = Math.Max(0, y - 1) To Math.Min(height - 1, y + 1)
                        Dim o = yy * width
                        ' Der Rand ist nie markiert, x - 1 und x + 1 liegen also im Bild.
                        For x = 1 To width - 2
                            If Not marked(o + x) Then Continue For
                            For i = (x - 1) * 4 To (x + 1) * 4 Step 4
                                line(i) = cb : line(i + 1) = cg : line(i + 2) = cr : line(i + 3) = ca
                            Next
                        Next
                    Next
                    Marshal.Copy(line, 0, IntPtr.Add(target, y * outStride), line.Length)
                    Return line
                End Function,
                Sub(line)
                End Sub)
            Return overlay
        End Function

        ''' <summary>Sobel-Betrag durch vier je Bildpunkt. Der Rand bleibt 0, dort fehlt die
        ''' Nachbarschaft.</summary>
        Private Shared Function EdgeSteepness(luma As Single(), width As Integer, height As Integer) As Single()
            Dim result(width * height - 1) As Single
            Parallel.For(1, height - 1,
                Sub(y)
                    For b = y * width + 1 To y * width + width - 2
                        Dim a = b - width
                        Dim c = b + width
                        Dim gx = (luma(a + 1) + 2.0F * luma(b + 1) + luma(c + 1)) - (luma(a - 1) + 2.0F * luma(b - 1) + luma(c - 1))
                        Dim gy = (luma(c - 1) + 2.0F * luma(c) + luma(c + 1)) - (luma(a - 1) + 2.0F * luma(a) + luma(a + 1))
                        result(b) = MathF.Sqrt(gx * gx + gy * gy) * 0.25F
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Gauss mit <see cref="ReblurSigma"/>, am Rand wird der letzte Bildpunkt
        ''' wiederholt.</summary>
        Private Shared Function Reblur(luma As Single(), width As Integer, height As Integer) As Single()
            Const Radius As Integer = 3
            Dim weights(Radius) As Single
            Dim total = 0.0
            For k = -Radius To Radius
                total += Math.Exp(-0.5 * k * k / (ReblurSigma * ReblurSigma))
            Next
            For k = 0 To Radius
                weights(k) = CSng(Math.Exp(-0.5 * k * k / (ReblurSigma * ReblurSigma)) / total)
            Next
            Dim w0 = weights(0), w1 = weights(1), w2 = weights(2), w3 = weights(3)

            Dim result(width * height - 1) As Single
            ' Erst senkrecht in eine Zeile mit Rand, dann waagerecht ins Ergebnis.
            Parallel.For(0, height,
                Function() New Single(width + 2 * Radius - 1) {},
                Function(y, state, line)
                    Dim r0 = y * width
                    Dim u1 = Math.Max(0, y - 1) * width, u2 = Math.Max(0, y - 2) * width, u3 = Math.Max(0, y - 3) * width
                    Dim d1 = Math.Min(height - 1, y + 1) * width, d2 = Math.Min(height - 1, y + 2) * width, d3 = Math.Min(height - 1, y + 3) * width
                    For x = 0 To width - 1
                        line(x + Radius) = w0 * luma(r0 + x) + w1 * (luma(u1 + x) + luma(d1 + x)) +
                                           w2 * (luma(u2 + x) + luma(d2 + x)) + w3 * (luma(u3 + x) + luma(d3 + x))
                    Next
                    For k = 0 To Radius - 1
                        line(k) = line(Radius)
                        line(width + Radius + k) = line(width + Radius - 1)
                    Next
                    For x = 0 To width - 1
                        Dim m = x + Radius
                        result(r0 + x) = w0 * line(m) + w1 * (line(m - 1) + line(m + 1)) +
                                         w2 * (line(m - 2) + line(m + 2)) + w3 * (line(m - 3) + line(m + 3))
                    Next
                    Return line
                End Function,
                Sub(line)
                End Sub)
            Return result
        End Function

        ''' <summary>Das Rauschen der Kantenwerte (Standardabweichung je Richtung), geschaetzt aus den
        ''' ruhigsten Kacheln: je Kachel der Median, davon das untere Fuenftel. Fast schwarze und
        ''' ausgefressene Kacheln zaehlen nicht, dort ist das Rauschen abgeschnitten. In einem Bild
        ''' ganz aus Textur liest das die Textur mit; die Schwelle steigt dann bis
        ''' <see cref="ClearHeight"/>, wo genug deutliche Kanten uebrig bleiben.</summary>
        Private Shared Function EstimateEdgeNoise(luma As Single(), steepness As Single(), width As Integer, height As Integer) As Double
            Const Tile As Integer = 32
            Const Bins As Integer = 512
            Const BinsPerUnit As Single = 4096.0F
            Dim columns = width \ Tile
            Dim rows = height \ Tile
            If columns = 0 OrElse rows = 0 Then Return 0.0

            Dim medians(columns * rows - 1) As Double
            Parallel.For(0, rows,
                Sub(row)
                    Dim histogram(Bins - 1) As Integer
                    For column = 0 To columns - 1
                        Array.Clear(histogram, 0, Bins)
                        Dim sum = 0.0F
                        For y = row * Tile To row * Tile + Tile - 1
                            For i = y * width + column * Tile To y * width + column * Tile + Tile - 1
                                sum += luma(i)
                                histogram(Math.Min(Bins - 1, CInt(Math.Floor(steepness(i) * BinsPerUnit)))) += 1
                            Next
                        Next
                        Dim mean = sum / (Tile * Tile)
                        Dim index = row * columns + column
                        If mean <= 0.03F OrElse mean >= 0.97F Then medians(index) = -1.0 : Continue For
                        Dim seen = 0
                        For bin = 0 To Bins - 1
                            seen += histogram(bin)
                            If seen * 2 >= Tile * Tile Then medians(index) = (bin + 0.5) / BinsPerUnit : Exit For
                        Next
                    Next
                End Sub)

            Dim usable = Array.FindAll(medians, Function(m) m >= 0.0)
            If usable.Length = 0 Then Return 0.0
            Array.Sort(usable)
            ' Der Betrag zweier gleich verrauschter Richtungen hat den Median 1,177 Sigma.
            Return usable(CInt(Math.Floor((usable.Length - 1) * 0.2))) / 1.177
        End Function
    End Class

End Namespace
