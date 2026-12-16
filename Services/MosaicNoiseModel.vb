Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Das Rauschen einer Aufnahme, geschaetzt aus ihrem Mosaik: Varianz = a mal Pegel plus b,
    ''' je Farbe, auf dem normierten Mosaik vor dem Weissabgleich. a ist das Photonenrauschen, b das
    ''' Leserauschen. Das Netz auf dem Mosaik bekommt seinen Eingang damit stabilisiert
    ''' (<see cref="NoiseStabilizer"/>); ISO und Kamera braucht es nicht.
    '''
    ''' ABLAUF. Bloecke von 16 mal 16; je Stelle der Abstand zum Mittel ihrer vier gleichfarbigen
    ''' Nachbarn im Abstand zwei, bei X-Trans zu allen gleichfarbigen im Feld 5x5, so gewichtet, dass
    ''' eine schraege Ebene genau herauskommt (<see cref="XTransNeighbours"/>). Bloecke mit einer Stelle
    ''' nahe Weiss fallen weg. Je Farbe nach der
    ''' Wurzel des Pegels in 32 Faecher, je Fach das ruhigste Viertel der Bloecke (dort ist am wenigsten
    ''' Zeichnung), um die Auswahl der ruhigsten berichtigt. Durch die Faecher eine gewichtete Gerade;
    ''' Faecher mit Zeichnung und zu ruhige fallen in Runden weg, danach die, deren Pegel unter dem
    ''' eigenen Rauschen liegt.
    '''
    ''' UNTERGRENZE DER STEIGUNG. Liegt a einer Farbe unter der Haelfte der anderen (wenig Licht in
    ''' diesem Kanal, kaum Faecher), wird es auf diese Haelfte gehoben und b so gesenkt, dass die
    ''' Varianz am mittleren Pegel des Kanals bleibt. Photonenrauschen gehoert dem Sensor, nicht der
    ''' Farbe.
    '''
    ''' Ob am geklemmten Mosaik geschaetzt wird, wie das Netz es sieht, oder am ungeklemmten, sagt die
    ''' Netzfassung (MosaicProcessing.NoiseFromClampedMosaic). Messung und Herkunft der Zahlen:
    ''' das Messprogramm fuer Netze auf dem Mosaik im Build-Repo.</summary>
    Friend NotInheritable Class MosaicNoiseModel

        ''' <summary>Je Farbe (Rot, Gruen, Blau); die beiden Gruenen zaehlen als eine.</summary>
        Public ReadOnly A(2) As Double
        Public ReadOnly B(2) As Double
        ''' <summary>Wie viele Bloecke in die Schaetzung eingingen, zugleich das Gewicht der Farbe.</summary>
        Public ReadOnly Blocks(2) As Integer
        Private ReadOnly _bins(2) As Integer
        Private ReadOnly _level(2) As Double

        Private Const BlockEdge As Integer = 16
        Private Const BinCount As Integer = 32
        Private Const MinimumBlocksPerBin As Integer = 8
        Private Const MinimumSites As Integer = 32
        Private Const ClipLevel As Single = 0.98F
        ''' Varianz des Abstands zum Mittel von vier Nachbarn, in Varianzen einer Stelle (1 + 1/4).
        Private Const ResidualFactor As Double = 1.25
        Private Const TextureLimit As Double = 3.0
        Private Const StartFloor As Double = 16.0
        Private Const QuietFloor As Double = 16.0
        Private Const ShotNoiseFloor As Double = 0.5

        Private Structure BlockMeasure
            Public Mean As Double
            Public Variance As Double
            Public Sites As Integer
        End Structure

        ''' Ein Fach der Geraden: mittlerer Pegel, Varianz, Gewicht.
        Private Structure LinePoint
            Implements IEquatable(Of LinePoint)

            Public X As Double
            Public Y As Double
            Public W As Double

            Public Sub New(x As Double, y As Double, w As Double)
                Me.X = x
                Me.Y = y
                Me.W = w
            End Sub

            Public Overloads Function Equals(other As LinePoint) As Boolean Implements IEquatable(Of LinePoint).Equals
                Return X = other.X AndAlso Y = other.Y AndAlso W = other.W
            End Function
        End Structure

        Public Overrides Function ToString() As String
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Return String.Join(" ", Enumerable.Range(0, 3).Select(
                Function(c) $"{"RGB"(c)} a={A(c).ToString("E3", inv)} b={B(c).ToString("E3", inv)}"))
        End Function

        Public Shared Function Estimate(mosaic As SensorMosaic, clamped As Boolean) As MosaicNoiseModel
            Dim model As New MosaicNoiseModel()
            Dim width = mosaic.Width, height = mosaic.Height
            If width < BlockEdge + 4 OrElse height < BlockEdge + 4 Then Return model

            Dim blockRows = (height - 4) \ BlockEdge
            Dim measured(blockRows - 1)() As List(Of BlockMeasure)
            Dim neighbours = If(mosaic.IsXTrans, XTransNeighbours(mosaic, width), Nothing)
            Parallel.For(0, blockRows,
                Sub(index)
                    measured(index) = MeasureBlockRow(mosaic, 2 + index * BlockEdge, clamped, neighbours)
                End Sub)

            For c = 0 To 2
                Dim points As New List(Of LinePoint)
                For bin = 0 To BinCount - 1
                    Dim blocks As New List(Of BlockMeasure)
                    For Each row In measured
                        blocks.AddRange(row(c * BinCount + bin))
                    Next
                    model.Blocks(c) += blocks.Count
                    If blocks.Count < MinimumBlocksPerBin Then Continue For
                    blocks.Sort(Function(p, q) p.Variance.CompareTo(q.Variance))
                    Dim quiet = Math.Max(blocks.Count \ 4, 2)
                    Dim mean = 0.0, variance = 0.0, sites = 0.0
                    For k = 0 To quiet - 1
                        mean += blocks(k).Mean
                        variance += blocks(k).Variance
                        sites += blocks(k).Sites
                    Next
                    mean /= quiet
                    variance /= quiet
                    sites /= quiet
                    ' Das ruhigste Viertel von Schaetzungen mit Streuung sqrt(2/n) liegt im Mittel bei
                    ' 1 - 1,271 sqrt(2/n) der wahren Varianz.
                    Dim bias = 1.0 - 1.271 * Math.Sqrt(2.0 / sites)
                    points.Add(New LinePoint(mean, variance / Math.Max(bias, 0.5), blocks.Count))
                Next
                model._bins(c) = points.Count
                If points.Count = 0 Then Continue For
                Dim weight = points.Sum(Function(p) p.W)
                model._level(c) = points.Sum(Function(p) p.X * p.W) / weight
                Dim line = FitAboveNoise(points)
                model.A(c) = line.Slope
                model.B(c) = line.Offset
            Next
            model.ShareShotNoise()
            Return model
        End Function

        ''' <summary>Die gleichfarbigen Nachbarn einer X-Trans-Stelle im Feld 5x5, je Stelle des 6x6-Musters:
        ''' Versatz in einer Zeile der Breite <paramref name="width"/>, Gewicht und der Faktor, der die
        ''' Varianz des Abstands auf die einer Stelle bringt (mal <see cref="ResidualFactor"/>, das beim
        ''' Ablegen wieder herausfaellt). Die Gewichte geben eine Ebene genau wieder und haben dabei die
        ''' kleinste Quadratsumme; der Abstand streut dann um 1 plus diese Summe.</summary>
        Friend NotInheritable Class NeighbourSet
            Public Offsets As Integer()
            Public Weights As Single()
            Public Factor As Single
        End Class

        Friend Shared Function XTransNeighbours(mosaic As SensorMosaic, width As Integer) As NeighbourSet()
            Dim sets(35) As NeighbourSet
            For py = 0 To 5
                For px = 0 To 5
                    Dim own = mosaic.ColorAt(py + 6, px + 6)
                    Dim rows As New List(Of Integer), columns As New List(Of Integer)
                    For dy = -2 To 2
                        For dx = -2 To 2
                            If (dy <> 0 OrElse dx <> 0) AndAlso mosaic.ColorAt(py + 6 + dy, px + 6 + dx) = own Then
                                rows.Add(dy)
                                columns.Add(dx)
                            End If
                        Next
                    Next
                    Dim weights = PlaneWeights(rows, columns)
                    Dim squares = 0.0
                    For Each w In weights
                        squares += w * w
                    Next
                    sets(py * 6 + px) = New NeighbourSet With {
                        .Offsets = Enumerable.Range(0, rows.Count).Select(Function(k) rows(k) * width + columns(k)).ToArray(),
                        .Weights = weights.Select(Function(w) CSng(w)).ToArray(),
                        .Factor = CSng(ResidualFactor / (1.0 + squares))}
                Next
            Next
            Return sets
        End Function

        ''' <summary>Gewichte, die eine Ebene genau wiedergeben und die kleinste Quadratsumme haben:
        ''' w = l0 + l1 dy + l2 dx, mit l aus den Normalgleichungen (Cramersche Regel).</summary>
        Private Shared Function PlaneWeights(rows As List(Of Integer), columns As List(Of Integer)) As Double()
            Dim m(2, 2) As Double
            For k = 0 To rows.Count - 1
                Dim r = New Double() {1.0, rows(k), columns(k)}
                For i = 0 To 2
                    For j = 0 To 2
                        m(i, j) += r(i) * r(j)
                    Next
                Next
            Next
            Dim d = Determinant(m)
            If Math.Abs(d) < 0.000000000001 Then Throw New InvalidOperationException("Nachbarn spannen keine Ebene auf")
            Dim target = New Double() {1.0, 0.0, 0.0}
            Dim lambda(2) As Double
            For k = 0 To 2
                Dim a = CType(m.Clone(), Double(,))
                For i = 0 To 2
                    a(i, k) = target(i)
                Next
                lambda(k) = Determinant(a) / d
            Next
            Return Enumerable.Range(0, rows.Count).Select(Function(k) lambda(0) + rows(k) * lambda(1) + columns(k) * lambda(2)).ToArray()
        End Function

        Private Shared Function Determinant(a As Double(,)) As Double
            Return a(0, 0) * (a(1, 1) * a(2, 2) - a(1, 2) * a(2, 1)) - a(0, 1) * (a(1, 0) * a(2, 2) - a(1, 2) * a(2, 0)) +
                   a(0, 2) * (a(1, 0) * a(2, 1) - a(1, 1) * a(2, 0))
        End Function

        ''' <summary>Eine Blockzeile: je Farbe und Fach die Messungen der Bloecke.</summary>
        Private Shared Function MeasureBlockRow(mosaic As SensorMosaic, top As Integer, clamped As Boolean,
                                                neighbours As NeighbourSet()) As List(Of BlockMeasure)()
            Dim width = mosaic.Width
            Dim bins(3 * BinCount - 1) As List(Of BlockMeasure)
            For k = 0 To bins.Length - 1
                bins(k) = New List(Of BlockMeasure)
            Next
            ' Die Zeilen des Blocks und je zwei darueber und darunter.
            Dim rows((BlockEdge + 4) * width - 1) As Single
            For r = 0 To BlockEdge + 3
                mosaic.ReadRow(top - 2 + r, rows, r * width, clamped)
            Next
            Dim sums(2) As Double, squares(2) As Double, counts(2) As Integer
            For blockLeft = 2 To width - 2 - BlockEdge Step BlockEdge
                Array.Clear(sums, 0, 3)
                Array.Clear(squares, 0, 3)
                Array.Clear(counts, 0, 3)
                Dim clipped = False
                For r = 2 To BlockEdge + 1
                    For x = blockLeft To blockLeft + BlockEdge - 1
                        Dim i = r * width + x
                        Dim v = rows(i)
                        If v >= ClipLevel Then
                            clipped = True
                            Exit For
                        End If
                        Dim c = mosaic.ColorAt(top - 2 + r, x)
                        sums(c) += v
                        If neighbours Is Nothing Then
                            Dim near = (rows(i - 2) + rows(i + 2) + rows(i - 2 * width) + rows(i + 2 * width)) * 0.25F
                            Dim residual = v - near
                            squares(c) += residual * residual
                        Else
                            Dim own = neighbours(((top - 2 + r) Mod 6) * 6 + x Mod 6)
                            Dim near = 0.0F
                            For k = 0 To own.Offsets.Length - 1
                                near += own.Weights(k) * rows(i + own.Offsets(k))
                            Next
                            Dim residual = v - near
                            squares(c) += residual * residual * own.Factor
                        End If
                        counts(c) += 1
                    Next
                    If clipped Then Exit For
                Next
                If clipped Then Continue For
                For c = 0 To 2
                    If counts(c) < MinimumSites Then Continue For
                    Dim mean = sums(c) / counts(c)
                    Dim bin = Math.Min(BinCount - 1, CInt(Math.Floor(Math.Sqrt(Math.Max(0.0, mean)) * BinCount)))
                    bins(c * BinCount + bin).Add(New BlockMeasure With {
                        .Mean = mean, .Variance = squares(c) / counts(c) / ResidualFactor, .Sites = counts(c)})
                Next
            Next
            Return bins
        End Function

        ''' <summary>Die Gerade, danach noch einmal nur durch die Faecher, deren Pegel ueber dem
        ''' eigenen Rauschen liegt: darunter hat das Klemmen bei 0 die Varianz verkleinert.</summary>
        Private Shared Function FitAboveNoise(points As List(Of LinePoint)) As (Slope As Double, Offset As Double)
            Dim line = FitWithoutTexture(points)
            Dim kept = points
            For pass = 1 To 3
                Dim slope = line.Slope, offset = line.Offset
                Dim clear = points.Where(Function(p) p.X * p.X >= slope * p.X + offset).ToList()
                If clear.Count < 2 OrElse clear.SequenceEqual(kept) Then Exit For
                line = FitWithoutTexture(clear)
                kept = clear
            Next
            Return line
        End Function

        Private Shared Function FitWithoutTexture(points As List(Of LinePoint)) As (Slope As Double, Offset As Double)
            Const tiny = 1.0E-30
            Dim variances = points.Select(Function(p) p.Y).OrderBy(Function(v) v).ToList()
            Dim low = Math.Max(variances(variances.Count \ 2) / StartFloor, tiny)
            Dim line = FitLine(Balance(points.Select(Function(p) New LinePoint(p.X, p.Y, p.W / Math.Max(p.Y, low))).ToList()))
            Dim previous As Boolean() = Nothing
            For pass = 1 To 4
                Dim slope = line.Slope, offset = line.Offset
                Dim expected = Function(x As Double) Math.Max(slope * x + offset, tiny)
                Dim keep = points.Select(Function(p) p.Y <= TextureLimit * expected(p.X) AndAlso
                                                     p.Y * QuietFloor >= expected(p.X)).ToArray()
                If (previous IsNot Nothing AndAlso keep.SequenceEqual(previous)) OrElse Not keep.Contains(True) Then Exit For
                Dim chosen = points.Where(Function(p, k) keep(k)).Select(
                    Function(p) New LinePoint(p.X, p.Y, p.W / expected(p.X))).ToList()
                line = FitLine(Balance(chosen))
                previous = keep
            Next
            Return line
        End Function

        ''' <summary>Gewichte auf Mittel 1, damit die Schwelle der Determinante unten etwas heisst.</summary>
        Private Shared Function Balance(points As List(Of LinePoint)) As List(Of LinePoint)
            Dim mean = If(points.Count > 0, points.Sum(Function(p) p.W) / points.Count, 0.0)
            If mean <= 0 Then Return points
            Return points.Select(Function(p) New LinePoint(p.X, p.Y, p.W / mean)).ToList()
        End Function

        ''' <summary>Gewichtete Gerade mit Steigung und Versatz nicht unter null.</summary>
        Private Shared Function FitLine(points As List(Of LinePoint)) As (Slope As Double, Offset As Double)
            Dim sw = 0.0, swx = 0.0, swy = 0.0, swxx = 0.0, swxy = 0.0
            For Each p In points
                sw += p.W
                swx += p.W * p.X
                swy += p.W * p.Y
                swxx += p.W * p.X * p.X
                swxy += p.W * p.X * p.Y
            Next
            If sw <= 0 Then Return (0.0, 0.0)
            Dim det = sw * swxx - swx * swx
            Dim slope, offset As Double
            If points.Count >= 2 AndAlso Math.Abs(det) > 1.0E-18 Then
                slope = (sw * swxy - swx * swy) / det
                offset = (swxx * swy - swx * swxy) / det
            Else
                slope = 0.0
                offset = swy / sw
            End If
            If slope < 0 Then
                slope = 0.0
                offset = swy / sw
            End If
            If offset < 0 Then
                offset = 0.0
                slope = If(swxx > 0, swxy / swxx, 0.0)
            End If
            Return (slope, offset)
        End Function

        ''' <summary>Die Untergrenze der Steigung (siehe oben). Eine Farbe ganz ohne Messung uebernimmt
        ''' das Rauschen der anderen.</summary>
        Private Sub ShareShotNoise()
            Dim weights = Blocks.Select(Function(n) CDbl(Math.Max(n, 1))).ToArray()
            Dim slopes = CType(A.Clone(), Double())
            Dim weak(2) As Boolean
            For c = 0 To 2
                Dim first = (c + 1) Mod 3, second = (c + 2) Mod 3
                Dim others = (slopes(first) * weights(first) + slopes(second) * weights(second)) / (weights(first) + weights(second))
                weak(c) = slopes(c) < ShotNoiseFloor * others
            Next
            If Not weak.Contains(True) OrElse Not weak.Contains(False) Then Return
            Dim total = 0.0, sharedA = 0.0, sharedB = 0.0
            For c = 0 To 2
                If weak(c) Then Continue For
                total += weights(c)
                sharedA += slopes(c) * weights(c)
                sharedB += B(c) * weights(c)
            Next
            sharedA /= total
            sharedB /= total
            For c = 0 To 2
                If Not weak(c) Then Continue For
                If _bins(c) = 0 Then
                    A(c) = sharedA
                    B(c) = sharedB
                    Continue For
                End If
                Dim raised = Math.Max(slopes(c), ShotNoiseFloor * sharedA)
                B(c) = Math.Max(0.0, B(c) - (raised - slopes(c)) * _level(c))
                A(c) = raised
            Next
        End Sub

    End Class

    ''' <summary>Bringt das Rauschen einer Farbe auf ueberall gleiche Streuung (verallgemeinerter
    ''' Anscombe) und zurueck. Das Netz sieht so jede Aufnahme mit demselben Rauschen, gleich welche
    ''' Kamera und ISO. Die Umkehr ist die algebraische, wie im Training.</summary>
    Friend Structure NoiseStabilizer

        Private ReadOnly _a As Single
        Private ReadOnly _s0 As Single

        Public Sub New(a As Double, b As Double)
            If a <= 0 AndAlso b <= 0 Then
                a = 0.0
                b = 0.00000001
            End If
            _a = CSng(a)
            _s0 = CSng(Math.Sqrt(3.0 / 8.0 * a * a + b))
        End Sub

        Public Function Forward(value As Single) As Single
            Return 2.0F * value / (MathF.Sqrt(MathF.Max(0.0F, _a * value + _s0 * _s0)) + _s0)
        End Function

        Public Function Back(value As Single) As Single
            Return _a * value * value / 4.0F + value * _s0
        End Function

    End Structure

End Namespace
