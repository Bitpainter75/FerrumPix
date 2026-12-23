Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Gleicht die Helligkeit der Aufnahmen an: ein Faktor je Aufnahme aus allen Ueberlappungen zugleich, bei
    ''' fertigen Bildern je Kanal (Weissabgleich und Tonkurve der Kamera duerfen dort wandern, eine RAW traegt
    ''' in allen Kanaelen dasselbe Licht).
    '''
    ''' AUSGLEICH im Logarithmus: je Zelle, die zwei Aufnahmen zeigen, soll
    '''   ln a + x_a + s(r_a) = ln b + x_b + s(r_b)
    ''' gelten, mit s(r) = s1 r^2 + s2 r^4 als gemeinsamer Aufhellung zum Rand. s rechnet nur mit, wenn kein
    ''' Profil eine Vignette kennt (Gedanke nach Goldman 2010, dort mit Kennlinie der Kamera); sonst bliebe an
    ''' jeder Naht der Abfall beider Raender stehen. Gewichte nach Huber gegen Parallaxe und Bewegung,
    ''' gesaettigte und fast schwarze Zellen zaehlen nicht. Das Mittel der x ist 0.
    ''' </summary>
    Friend NotInheritable Class PanoramaExposure

        Private Sub New()
        End Sub

        ''' <summary>Darunter traegt eine Zelle Rauschen und den Rest des Schwarzabzugs.</summary>
        Private Const DarkestLevel As Single = 0.002F
        Private Const Iterations As Integer = 12
        Private Const HuberFactor As Double = 1.5
        Private Const SmallestThreshold As Double = 0.01
        ''' <summary>So viele Zellen eines Paares rechnen hoechstens mit, gleichmaessig verteilt.</summary>
        Private Const MaxCells As Integer = 20000
        ''' <summary>So viele Zellen braucht ein Paar.</summary>
        Private Const MinCells As Integer = 30
        ''' <summary>Rueckhaltung gegen 0 im Verhaeltnis zur Zahl der Zellen; zaehlt nur ohne Ueberlappung.</summary>
        Private Const Spring As Double = 0.000001
        ''' <summary>Mehr als vier Blenden Aufhellung in der Ecke oder eine Abdunkelung sind kein Objektiv.</summary>
        Private Const MaxShading As Double = 2.8

        Friend NotInheritable Class Solution
            ''' <summary>Je Aufnahme der Gruppe der Logarithmus des Faktors je Kanal.</summary>
            Public Gains As Double()()
            Public ShadingQuadratic As Double
            Public ShadingQuartic As Double
        End Class

        ''' <summary>Die gemeinsamen Zellen zweier Aufnahmen.</summary>
        Private NotInheritable Class Overlap
            Public First As Integer
            Public Second As Integer
            Public CellsFirst As New List(Of Integer)()
            Public CellsSecond As New List(Of Integer)()
        End Class

        Public Shared Function Solve(cells As PanoramaCells, perChannel As Boolean, balance As IReadOnlyList(Of Double()), estimateShading As Boolean,
                                     parallel As ParallelOptions) As Solution
            Dim count = cells.Layers.Length, channels = If(perChannel, 3, 1)
            Dim overlaps = FindOverlaps(cells, parallel)
            Dim solved = Adjust(cells, overlaps, channels, balance, estimateShading, parallel)
            Dim places = count * channels
            If estimateShading Then
                Dim s1 = solved(places), s2 = solved(places + 1)
                ' Aufhellung zum Rand, nirgends fallend und begrenzt; sonst war es nicht die Vignette.
                If Not (s1 >= 0 AndAlso s1 + 2.0 * s2 >= 0 AndAlso s1 + s2 <= MaxShading) Then
                    estimateShading = False
                    solved = Adjust(cells, overlaps, channels, balance, False, parallel)
                End If
            End If
            Dim result As New Solution With {.Gains = New Double(count - 1)() {}}
            For i = 0 To count - 1
                Dim place = i * channels
                result.Gains(i) = If(perChannel, {solved(place), solved(place + 1), solved(place + 2)}, {solved(place), solved(place), solved(place)})
            Next
            For k = 0 To 2
                Dim channel = k
                Dim mean = result.Gains.Average(Function(g) g(channel))
                For i = 0 To count - 1
                    result.Gains(i)(k) -= mean
                Next
            Next
            If estimateShading Then
                result.ShadingQuadratic = solved(places)
                result.ShadingQuartic = solved(places + 1)
            End If
            Return result
        End Function

        Private Shared Function FindOverlaps(cells As PanoramaCells, parallel As ParallelOptions) As List(Of Overlap)
            Dim pairs As New List(Of Overlap)()
            For a = 0 To cells.Layers.Length - 2
                For b = a + 1 To cells.Layers.Length - 1
                    pairs.Add(New Overlap With {.First = a, .Second = b})
                Next
            Next
            System.Threading.Tasks.Parallel.For(0, pairs.Count, parallel,
                Sub(index)
                    Dim pair = pairs(index)
                    Dim first = cells.Layers(pair.First), second = cells.Layers(pair.Second)
                    For y = Math.Max(first.Top, second.Top) To Math.Min(first.Top + first.Height, second.Top + second.Height) - 1
                        For x = 0 To first.Width - 1
                            Dim i = (y - first.Top) * first.Width + x
                            If Not IsUsable(first, i) Then Continue For
                            Dim j = cells.IndexIn(second, cells.CanvasColumn(first, x), y)
                            If j < 0 OrElse Not IsUsable(second, j) Then Continue For
                            pair.CellsFirst.Add(i)
                            pair.CellsSecond.Add(j)
                        Next
                    Next
                    Dim thin = (pair.CellsFirst.Count + MaxCells - 1) \ MaxCells
                    If thin > 1 Then
                        pair.CellsFirst = pair.CellsFirst.Where(Function(cell, n) n Mod thin = 0).ToList()
                        pair.CellsSecond = pair.CellsSecond.Where(Function(cell, n) n Mod thin = 0).ToList()
                    End If
                End Sub)
            Return pairs.Where(Function(p) p.CellsFirst.Count >= MinCells).ToList()
        End Function

        Private Shared Function IsUsable(layer As PanoramaCells.Layer, index As Integer) As Boolean
            If layer.State(index) <> 1 Then Return False
            Return layer.Values(index * 3) > DarkestLevel AndAlso layer.Values(index * 3 + 1) > DarkestLevel AndAlso layer.Values(index * 3 + 2) > DarkestLevel
        End Function

        ''' <summary>Kleinste Quadrate mit wiederholter Gewichtung. Unbekannte: je Aufnahme und Kanal x, danach
        ''' s1 und s2.</summary>
        Private Shared Function Adjust(cells As PanoramaCells, overlaps As List(Of Overlap), channels As Integer, balance As IReadOnlyList(Of Double()),
                                       estimateShading As Boolean, parallel As ParallelOptions) As Double()
            Dim places = cells.Layers.Length * channels
            Dim unknowns = places + If(estimateShading, 2, 0)
            Dim solution(places + 1) As Double
            If overlaps.Count = 0 Then Return solution
            Dim threshold = Double.PositiveInfinity
            For iteration = 1 To Iterations
                parallel.CancellationToken.ThrowIfCancellationRequested()
                Dim parts(overlaps.Count - 1) As (Matrix As Double(), Vector As Double(), Rests As List(Of Double))
                Dim current = solution, limit = threshold
                System.Threading.Tasks.Parallel.For(0, overlaps.Count, parallel,
                    Sub(index)
                        parts(index) = Accumulate(cells, overlaps(index), channels, balance, current, places, limit)
                    End Sub)
                Dim matrix(unknowns * unknowns - 1) As Double, vector(unknowns - 1) As Double
                Dim rests As New List(Of Double)()
                Dim total = 0.0
                For index = 0 To overlaps.Count - 1
                    Dim part = parts(index)
                    rests.AddRange(part.Rests)
                    ' Je Paar und Kanal vier Unbekannte: x_a, x_b, s1, s2.
                    For c = 0 To channels - 1
                        Dim at = {overlaps(index).First * channels + c, overlaps(index).Second * channels + c, places, places + 1}
                        For i = 0 To 3
                            If at(i) >= unknowns Then Continue For
                            vector(at(i)) += part.Vector(c * 4 + i)
                            For j = 0 To 3
                                If at(j) >= unknowns OrElse at(j) > at(i) Then Continue For
                                matrix(at(i) * unknowns + at(j)) += part.Matrix(c * 16 + i * 4 + j)
                            Next
                        Next
                        total += part.Matrix(c * 16)
                    Next
                Next
                For i = 0 To unknowns - 1
                    matrix(i * unknowns + i) += Spring * Math.Max(1.0, total)
                Next
                Dim solved = PanoramaMath.SolveSymmetric(matrix, vector, unknowns)
                If solved Is Nothing Then Exit For
                Dim updated(places + 1) As Double
                Array.Copy(solved, updated, unknowns)
                solution = updated
                threshold = Math.Max(SmallestThreshold, HuberFactor * PanoramaMath.Median(rests))
            Next
            Return solution
        End Function

        ''' <summary>Die Summen eines Paares, je Kanal 4 x 4 und 4, dazu eine Auswahl der Betraege seiner Reste am
        ''' bisherigen Stand.</summary>
        Private Shared Function Accumulate(cells As PanoramaCells, pair As Overlap, channels As Integer, balance As IReadOnlyList(Of Double()),
                                           current As Double(), places As Integer, limit As Double) As (Matrix As Double(), Vector As Double(), Rests As List(Of Double))
            Dim matrix(channels * 16 - 1) As Double, vector(channels * 4 - 1) As Double
            Dim rests As New List(Of Double)()
            Dim first = cells.Layers(pair.First), second = cells.Layers(pair.Second)
            Dim a(3) As Double
            a(0) = 1.0 : a(1) = -1.0
            Dim thin = Math.Max(1, pair.CellsFirst.Count \ 400)
            For n = 0 To pair.CellsFirst.Count - 1
                Dim i = pair.CellsFirst(n), j = pair.CellsSecond(n)
                Dim ri = CDbl(first.RadiusSquared(i)), rj = CDbl(second.RadiusSquared(j))
                a(2) = ri - rj
                a(3) = ri * ri - rj * rj
                For c = 0 To channels - 1
                    ' Gesucht ist a * Unbekannte = target.
                    Dim target = Math.Log(ValueOf(second, j, c, channels, balance(pair.Second)) / ValueOf(first, i, c, channels, balance(pair.First)))
                    Dim rest = Math.Abs(current(pair.First * channels + c) - current(pair.Second * channels + c) +
                                        a(2) * current(places) + a(3) * current(places + 1) - target)
                    If n Mod thin = 0 Then rests.Add(rest)
                    Dim weight = If(rest <= limit, 1.0, limit / rest)
                    For row = 0 To 3
                        vector(c * 4 + row) += weight * a(row) * target
                        For column = 0 To 3
                            matrix(c * 16 + row * 4 + column) += weight * a(row) * a(column)
                        Next
                    Next
                Next
            Next
            Return (matrix, vector, rests)
        End Function

        ''' <summary>Ein Kanal oder, fuer eine RAW, die Summe der abgeglichenen Kanaele, nach der Aufhellung des
        ''' Profils.</summary>
        Private Shared Function ValueOf(layer As PanoramaCells.Layer, index As Integer, channel As Integer, channels As Integer, balance As Double()) As Double
            Dim v = layer.Values
            If channels = 3 Then Return v(index * 3 + channel) * layer.Brightening(index)
            Return (v(index * 3) * balance(0) + v(index * 3 + 1) * balance(1) + v(index * 3 + 2) * balance(2)) * layer.Brightening(index)
        End Function
    End Class

End Namespace
