Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Buendelausgleich eines Panoramas: je Aufnahme eine Drehung, dazu eine gemeinsame Brennweite und
    ''' auf Wunsch eine gemeinsame radiale Verzeichnung k1 und optische Mitte (<see cref="PanoramaCamera"/>).
    '''
    ''' REST: der Punkt einer Aufnahme wird ueber seine Richtung in die andere abgebildet und dort mit dem
    ''' Merkmal verglichen, in vollen Punkten, je Paar in beiden Richtungen. Verlust nach Huber (1964).
    '''
    ''' VERFAHREN: Levenberg-Marquardt mit den Ableitungen von Hand. Eine Drehung wird als
    ''' Rodrigues-Vektor w fortgeschrieben, R wird exp([w]) R; die Brennweite als ihr Logarithmus. Die erste
    ''' Kamera des Baums bleibt fest, weil eine gemeinsame Drehung aller nichts aendert.
    '''
    ''' RUECKHALTUNG: k1 und eine nur geschaetzte Brennweite haengen mit einer schwachen Feder an ihrem
    ''' Ausgangswert, soviel wert wie ein einzelnes Merkmal. Sie zaehlt nur, wo die Bilder nichts sagen
    ''' (schmaler Bildwinkel). Eine Brennweite aus den Aufnahmedaten haelt staerker, im Verhaeltnis zum
    ''' Verlust: Parallaxe aus der Hand zoege sie sonst um zehn Prozent weg.
    '''
    ''' DIE OPTISCHE MITTE liegt bei echten Kameras um bis zu ein Prozent der Diagonale neben der Bildmitte;
    ''' ohne sie bleibt bei grossem Bildwinkel ein Rest von mehreren Punkten. Bei einer einzelnen Reihe ohne
    ''' Neigung und bei Parallaxe ist sie aber kaum bestimmt und liefe um halbe Bildhoehen davon. Ihre Feder
    ''' richtet sich deshalb ebenso nach dem Verlust: ein Versatz muss ihn deutlich senken, sonst bleibt er klein.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: jedes Paar rechnet seine Summen fuer sich, addiert wird in der
    ''' Reihenfolge der Paare.
    ''' </summary>
    Friend NotInheritable Class PanoramaBundleAdjustment

        Private Const MaxIterations As Integer = 60
        Private Const FirstDamping As Double = 0.001
        ''' <summary>Schwelle nach Huber in Vielfachen des mittleren Rests (Median des Abstands).</summary>
        Private Const HuberFactor As Double = 2.0
        ''' <summary>Eine Abweichung um diesen Anteil von den Aufnahmedaten kostet <see cref="SpringCostShare"/>.</summary>
        Private Const FocalSpring As Double = 0.05
        Private Const LooseFocalSpring As Double = 0.5
        Private Const DistortionSpring As Double = 0.05
        Private Const RefinedShare As Double = 0.25
        ''' <summary>Dasselbe fuer einen Versatz der Mitte um diesen Anteil der Diagonale.</summary>
        Private Const ShiftSpring As Double = 0.01
        ''' <summary>Anteil des Verlusts, den eine Feder an ihrem Spielraum kostet.</summary>
        Private Const SpringCostShare As Double = 0.05
        ''' <summary>Um so viel darf der Verlust steigen, damit eine Brennweite noch als vertraeglich gilt.</summary>
        Private Const ToleranceCostShare As Double = 0.05
        Private Const Passes As Integer = 3
        ''' <summary>Je Paar acht Unbekannte: Drehung der ersten (0 bis 2) und zweiten Aufnahme (3 bis 5),
        ''' Logarithmus der Brennweite (6), k1 (7), Versatz der Mitte (8 und 9).</summary>
        Private Const Block As Integer = 10

        Private ReadOnly _frames As IReadOnlyList(Of PanoramaFrame)
        Private ReadOnly _group As IReadOnlyList(Of Integer)
        Private ReadOnly _parallel As ParallelOptions
        Private ReadOnly _estimateDistortion As Boolean
        Private ReadOnly _estimateShift As Boolean
        ''' <summary>Gewichte der Federn: Logarithmus der Brennweite und je Punkt Versatz der Mitte, neu je
        ''' Durchgang.</summary>
        Private _focalWeight As Double
        Private _shiftWeight As Double
        ''' <summary>Normalgleichung und Verlust am Ergebnis.</summary>
        Private _finalMatrix As Double()
        Private _finalCost As Double
        ''' <summary>Der Ausgangswert, an dem die Feder haengt.</summary>
        Private ReadOnly _initialFocal As Double
        Private ReadOnly _trustedFocal As Boolean
        Private ReadOnly _noise As Double
        ''' <summary>Je Aufnahme ihre Stelle unter den Unbekannten, -1 fuer die feste.</summary>
        Private ReadOnly _slots As Integer()

        ''' <summary>Der Stand der Unbekannten.</summary>
        Private NotInheritable Class State
            Public Rotations As Double()()
            Public Focal As Double
            Public K1 As Double
            Public ShiftX As Double
            Public ShiftY As Double
        End Class

        ''' <summary>Die Summen eines Paares: obere Haelfte der Normalgleichung, Gradient, Verlust.</summary>
        Private NotInheritable Class PairSums
            Public ReadOnly Matrix As Double() = New Double(Block * Block - 1) {}
            Public ReadOnly Gradient As Double() = New Double(Block - 1) {}
            Public Cost As Double
        End Class

        Private _state As State

        Private Sub New(frames As IReadOnlyList(Of PanoramaFrame), group As IReadOnlyList(Of Integer), root As Integer, focalLength As Double,
                        trustedFocal As Boolean, estimateDistortion As Boolean, noise As Double, parallel As ParallelOptions)
            _frames = frames
            _group = group
            _parallel = parallel
            _estimateDistortion = estimateDistortion
            ' Hoch und quer gemischt: der Versatz haengt am Sensor, nicht am aufgerichteten Bild.
            _estimateShift = estimateDistortion AndAlso group.All(Function(i) frames(i).Width = frames(group(0)).Width)
            _initialFocal = focalLength
            _trustedFocal = trustedFocal
            _noise = noise
            _slots = New Integer(frames.Count - 1) {}
            Array.Fill(_slots, -1)
            Dim nextSlot = 0
            For Each index In group
                If index = root Then Continue For
                _slots(index) = nextSlot
                nextSlot += 1
            Next
        End Sub

        Public ReadOnly Property FocalLength As Double
            Get
                Return _state.Focal
            End Get
        End Property

        Public ReadOnly Property K1 As Double
            Get
                Return _state.K1
            End Get
        End Property

        Public Function CameraOf(index As Integer) As PanoramaCamera
            Return UnturnedCamera(index).WithRotation(_state.Rotations(index))
        End Function

        ''' <summary>Die Kameradaten ohne Drehung, auch fuer eine Aufnahme ausserhalb der Gruppe.</summary>
        Public Function UnturnedCamera(index As Integer) As PanoramaCamera
            Return CameraFor(_state, index)
        End Function

        Private Function CameraFor(state As State, index As Integer) As PanoramaCamera
            Return New PanoramaCamera With {.FocalLength = state.Focal, .K1 = state.K1, .ShiftX = state.ShiftX, .ShiftY = state.ShiftY,
                                            .Width = _frames(index).Width, .Height = _frames(index).Height}
        End Function

        ''' <summary>Wie weit die Brennweite abweichen darf (Anteil), bis der Verlust um
        ''' <see cref="ToleranceCostShare"/> steigt, wenn alles andere nachzieht. Der Verlust kommt meist von
        ''' Parallaxe und nicht vom Rauschen; die uebliche Streuung aus der Zahl der Treffer waere viel zu klein.</summary>
        Public Function FocalLengthTolerance() As Double
            Dim unknowns = CInt(Math.Sqrt(_finalMatrix.Length))
            Dim place = (_group.Count - 1) * 3
            Dim unit(unknowns - 1) As Double
            unit(place) = 1.0
            Dim column = PanoramaMath.SolveSymmetric(CType(_finalMatrix.Clone(), Double()), unit, unknowns)
            If column Is Nothing OrElse Not (column(place) >= 0.0) Then Return Double.PositiveInfinity
            Return Math.Sqrt(ToleranceCostShare * _finalCost * column(place))
        End Function

        ''' <summary>Legt die Drehungen ueber den Baum der staerksten Paare vor und gleicht aus. Nothing, wenn die
        ''' Rechnung nicht aufgeht.</summary>
        ''' <param name="pairs">Die gueltigen Paare innerhalb der Gruppe, die sie zusammenhalten.</param>
        ''' <param name="trustedFocal">Kommt die Brennweite aus den Aufnahmedaten?</param>
        ''' <param name="previous">Ein frueherer Ausgleich, dessen Kameradaten den Start geben; die Federn
        ''' haengen weiter an <paramref name="focalLength"/> und 0.</param>
        Public Shared Function Run(frames As IReadOnlyList(Of PanoramaFrame), group As IReadOnlyList(Of Integer), pairs As IReadOnlyList(Of PanoramaPair),
                                   focalLength As Double, trustedFocal As Boolean, estimateDistortion As Boolean,
                                   parallel As ParallelOptions, Optional previous As PanoramaBundleAdjustment = Nothing) As PanoramaBundleAdjustment
            ' Wurzel des Baums: die Aufnahme mit den meisten tragenden Treffern, bei Gleichstand die erste.
            Dim root = group.OrderByDescending(Function(i) pairs.Where(Function(p) p.First = i OrElse p.Second = i).Sum(Function(p) p.Inliers)).ThenBy(Function(i) i).First()
            ' Die Genauigkeit eines Merkmals: das Raster der kleinen Fassung oder, verfeinert, ein Viertel davon.
            Dim noise = group.Max(Function(i) frames(i).Factor) * If(pairs.All(Function(p) p.Refined), RefinedShare, 1.0)
            Dim result As New PanoramaBundleAdjustment(frames, group, root, focalLength, trustedFocal, estimateDistortion, noise, parallel)
            result._state = result.StartFromTree(root, pairs, If(previous Is Nothing, New State With {.Focal = focalLength}, previous._state))
            ' Mehrmals: Schwelle und Feder der Mitte richten sich nach dem Rest, und der ist am Anfang groesser.
            For pass = 1 To Passes
                Dim threshold = Math.Max(result._noise, HuberFactor * result.MedianResidual(result._state, pairs))
                If Not result.Minimize(pairs, threshold) Then Return Nothing
            Next
            Return result
        End Function

        ''' <summary>Setzt den Rest jedes Paares am Ergebnis und gibt das quadratische Mittel ueber alle
        ''' zurueck.</summary>
        Public Function MeasureResiduals(pairs As IReadOnlyList(Of PanoramaPair)) As Double
            Dim distances = Residuals(_state, pairs)
            Dim total = 0.0
            Dim count = 0L
            For p = 0 To pairs.Count - 1
                Dim sum = 0.0
                For Each d In distances(p)
                    sum += d * d
                Next
                pairs(p).ResidualRms = Math.Sqrt(sum / distances(p).Length)
                total += sum
                count += distances(p).Length
            Next
            Return Math.Sqrt(total / count)
        End Function

        ''' <summary>Drehungen entlang des Baums mit den meisten tragenden Treffern (Prim): das staerkste Paar, das
        ''' eine schon gelegte mit einer neuen Aufnahme verbindet, legt diese.</summary>
        Private Function StartFromTree(root As Integer, pairs As IReadOnlyList(Of PanoramaPair), start As State) As State
            Dim rotations(_frames.Count - 1)() As Double
            rotations(root) = PanoramaMath.Identity()
            For stepIndex = 2 To _group.Count
                Dim best As PanoramaPair = Nothing
                For Each pair In pairs
                    If (rotations(pair.First) Is Nothing) = (rotations(pair.Second) Is Nothing) Then Continue For
                    If best Is Nothing OrElse pair.Inliers > best.Inliers Then best = pair
                Next
                If best Is Nothing Then Exit For
                ' relative: Richtung in der ersten auf Richtung in der zweiten Kamera, also R2 = relative * R1.
                Dim relative = RelativeRotation(best, CameraFor(start, best.First), CameraFor(start, best.Second))
                If rotations(best.Second) Is Nothing Then
                    rotations(best.Second) = PanoramaMath.Multiply(relative, rotations(best.First))
                Else
                    rotations(best.First) = PanoramaMath.Multiply(PanoramaMath.Transpose(relative), rotations(best.Second))
                End If
            Next
            Return New State With {.Rotations = rotations, .Focal = start.Focal, .K1 = start.K1,
                                   .ShiftX = If(_estimateShift, start.ShiftX, 0.0), .ShiftY = If(_estimateShift, start.ShiftY, 0.0)}
        End Function

        ''' <summary>Die Drehung eines Paares aus den Richtungen seiner tragenden Treffer; die Kameras sind
        ''' ungedreht.</summary>
        Friend Shared Function RelativeRotation(pair As PanoramaPair, first As PanoramaCamera, second As PanoramaCamera) As Double()
            Dim sums(8) As Double
            For Each p In pair.Points
                Dim a = first.Ray(p.X, p.Y), b = second.Ray(p.U, p.V)
                If Double.IsNaN(a.X) OrElse Double.IsNaN(b.X) Then Continue For
                sums(0) += a.X * b.X : sums(1) += a.X * b.Y : sums(2) += a.X * b.Z
                sums(3) += a.Y * b.X : sums(4) += a.Y * b.Y : sums(5) += a.Y * b.Z
                sums(6) += a.Z * b.X : sums(7) += a.Z * b.Y : sums(8) += a.Z * b.Z
            Next
            Return PanoramaMath.BestRotation(sums)
        End Function

        Private Function MedianResidual(state As State, pairs As IReadOnlyList(Of PanoramaPair)) As Double
            Dim all As New List(Of Double)()
            For Each list In Residuals(state, pairs)
                all.AddRange(list)
            Next
            Return PanoramaMath.Median(all)
        End Function

        ''' <summary>Je Paar die Abstaende aller Treffer, erst in der zweiten, dann in der ersten Aufnahme.</summary>
        Private Function Residuals(state As State, pairs As IReadOnlyList(Of PanoramaPair)) As Double()()
            Dim result(pairs.Count - 1)() As Double
            System.Threading.Tasks.Parallel.For(0, pairs.Count, _parallel,
                Sub(index)
                    Dim pair = pairs(index)
                    Dim n = pair.Points.Count
                    Dim list(n * 2 - 1) As Double
                    Dim forward = PanoramaMath.Multiply(state.Rotations(pair.Second), PanoramaMath.Transpose(state.Rotations(pair.First)))
                    Dim backward = PanoramaMath.Transpose(forward)
                    Dim jx(Block - 1) As Double, jy(Block - 1) As Double
                    Dim ex = 0.0, ey = 0.0
                    For i = 0 To n - 1
                        Dim p = pair.Points(i)
                        list(i) = If(Evaluate(state, forward, pair.First, pair.Second, p.X, p.Y, p.U, p.V, 0, 3, False, ex, ey, jx, jy),
                                     Math.Sqrt(ex * ex + ey * ey), InvalidDistance(pair.Second))
                        list(n + i) = If(Evaluate(state, backward, pair.Second, pair.First, p.U, p.V, p.X, p.Y, 3, 0, False, ex, ey, jx, jy),
                                         Math.Sqrt(ex * ex + ey * ey), InvalidDistance(pair.First))
                    Next
                    result(index) = list
                End Sub)
            Return result
        End Function

        ''' <summary>Der Rest, der fuer einen Treffer zaehlt, den die Kameras gar nicht abbilden: die Diagonale
        ''' des Bildes, ohne Richtung.</summary>
        Private Function InvalidDistance(index As Integer) As Double
            Dim w = CDbl(_frames(index).Width), h = CDbl(_frames(index).Height)
            Return Math.Sqrt(w * w + h * h)
        End Function

        ''' <summary>Levenberg-Marquardt bei fester Schwelle. False, wenn schon der Start keinen endlichen Verlust
        ''' hat.</summary>
        Private Function Minimize(pairs As IReadOnlyList(Of PanoramaPair), threshold As Double) As Boolean
            Dim rotationCount = (_group.Count - 1) * 3
            Dim unknowns = rotationCount + If(_estimateShift, 4, If(_estimateDistortion, 2, 1))
            Dim matrix(unknowns * unknowns - 1) As Double
            Dim gradient(unknowns - 1) As Double
            ' Der Verlust ohne diese Federn.
            _shiftWeight = 0.0
            _focalWeight = 0.0
            Dim free = Assemble(_state, pairs, threshold, New Double(matrix.Length - 1) {}, New Double(unknowns - 1) {})
            _shiftWeight = Math.Sqrt(SpringCostShare * free) / (ShiftSpring * InvalidDistance(_group(0)))
            _focalWeight = If(_trustedFocal, Math.Sqrt(SpringCostShare * free) / FocalSpring, _noise / LooseFocalSpring)
            Dim cost = Assemble(_state, pairs, threshold, matrix, gradient)
            If Not Double.IsFinite(cost) Then Return False
            Dim damping = FirstDamping
            For iteration = 1 To MaxIterations
                _parallel.CancellationToken.ThrowIfCancellationRequested()
                Dim accepted = False
                Dim converged = False
                While Not accepted AndAlso damping < 1.0E+12
                    Dim damped = CType(matrix.Clone(), Double())
                    Dim target(unknowns - 1) As Double
                    For i = 0 To unknowns - 1
                        damped(i * unknowns + i) *= 1.0 + damping
                        target(i) = -gradient(i)
                    Next
                    Dim delta = PanoramaMath.SolveSymmetric(damped, target, unknowns)
                    If delta IsNot Nothing AndAlso delta.All(Function(v) Double.IsFinite(v)) Then
                        Dim trial = Advance(_state, delta, rotationCount)
                        Dim trialMatrix(matrix.Length - 1) As Double
                        Dim trialGradient(unknowns - 1) As Double
                        Dim trialCost = Assemble(trial, pairs, threshold, trialMatrix, trialGradient)
                        If trialCost <= cost Then
                            converged = cost - trialCost <= 1.0E-10 * cost
                            _state = trial
                            cost = trialCost
                            matrix = trialMatrix
                            gradient = trialGradient
                            damping = Math.Max(damping * 0.1, 1.0E-9)
                            accepted = True
                            Continue While
                        End If
                    End If
                    damping *= 10.0
                End While
                If Not accepted OrElse converged Then Exit For
            Next
            _finalMatrix = matrix
            _finalCost = cost
            Return True
        End Function

        ''' <summary>Der Stand nach einem Schritt.</summary>
        Private Function Advance(state As State, delta As Double(), rotationCount As Integer) As State
            Dim rotations(state.Rotations.Length - 1)() As Double
            For Each index In _group
                Dim slot = _slots(index)
                If slot < 0 Then
                    rotations(index) = state.Rotations(index)
                Else
                    rotations(index) = PanoramaMath.Multiply(PanoramaMath.RotationFromVector(delta(slot * 3), delta(slot * 3 + 1), delta(slot * 3 + 2)), state.Rotations(index))
                End If
            Next
            ' Hoechstens ein Faktor e je Schritt: weiter traegt die Naeherung ohnehin nicht.
            Dim logChange = Math.Max(-1.0, Math.Min(1.0, delta(rotationCount)))
            Return New State With {.Rotations = rotations, .Focal = state.Focal * Math.Exp(logChange),
                                   .K1 = If(_estimateDistortion, state.K1 + delta(rotationCount + 1), 0.0),
                                   .ShiftX = If(_estimateShift, state.ShiftX + delta(rotationCount + 2), 0.0),
                                   .ShiftY = If(_estimateShift, state.ShiftY + delta(rotationCount + 3), 0.0)}
        End Function

        ''' <summary>Verlust samt Normalgleichung (nur das untere Dreieck) und Gradient eines Stands.</summary>
        Private Function Assemble(state As State, pairs As IReadOnlyList(Of PanoramaPair), threshold As Double,
                                  matrix As Double(), gradient As Double()) As Double
            Dim sums(pairs.Count - 1) As PairSums
            System.Threading.Tasks.Parallel.For(0, pairs.Count, _parallel,
                Sub(index)
                    sums(index) = AccumulatePair(state, pairs(index), threshold)
                End Sub)
            Dim unknowns = gradient.Length
            Dim rotationCount = (_group.Count - 1) * 3
            Dim places(Block - 1) As Integer
            Dim cost = 0.0
            For index = 0 To pairs.Count - 1
                Dim part = sums(index)
                Dim firstSlot = _slots(pairs(index).First), secondSlot = _slots(pairs(index).Second)
                For i = 0 To 2
                    places(i) = If(firstSlot < 0, -1, firstSlot * 3 + i)
                    places(3 + i) = If(secondSlot < 0, -1, secondSlot * 3 + i)
                Next
                places(6) = rotationCount
                places(7) = If(_estimateDistortion, rotationCount + 1, -1)
                places(8) = If(_estimateShift, rotationCount + 2, -1)
                places(9) = If(_estimateShift, rotationCount + 3, -1)
                cost += part.Cost
                For i = 0 To Block - 1
                    If places(i) < 0 Then Continue For
                    gradient(places(i)) += part.Gradient(i)
                    For j = i To Block - 1
                        If places(j) < 0 Then Continue For
                        ' Das untere Dreieck: Zeile ist die groessere Stelle.
                        Dim row = Math.Max(places(i), places(j)), column = Math.Min(places(i), places(j))
                        matrix(row * unknowns + column) += part.Matrix(i * Block + j)
                    Next
                Next
            Next
            ' Die Federn: Gewicht mal Abweichung vom Ausgangswert.
            Dim focalRest = _focalWeight * Math.Log(state.Focal / _initialFocal)
            cost += focalRest * focalRest
            gradient(rotationCount) += _focalWeight * focalRest
            matrix(rotationCount * unknowns + rotationCount) += _focalWeight * _focalWeight
            If _estimateDistortion Then
                Dim place = rotationCount + 1
                Dim weight = _noise / DistortionSpring
                Dim rest = weight * state.K1
                cost += rest * rest
                gradient(place) += weight * rest
                matrix(place * unknowns + place) += weight * weight
            End If
            If _estimateShift Then
                Dim squared = _shiftWeight * _shiftWeight
                Dim place = rotationCount + 2
                cost += squared * (state.ShiftX * state.ShiftX + state.ShiftY * state.ShiftY)
                gradient(place) += squared * state.ShiftX
                gradient(place + 1) += squared * state.ShiftY
                matrix(place * unknowns + place) += squared
                matrix((place + 1) * unknowns + place + 1) += squared
            End If
            Return cost
        End Function

        Private Function AccumulatePair(state As State, pair As PanoramaPair, threshold As Double) As PairSums
            Dim sums As New PairSums()
            Dim forward = PanoramaMath.Multiply(state.Rotations(pair.Second), PanoramaMath.Transpose(state.Rotations(pair.First)))
            Dim backward = PanoramaMath.Transpose(forward)
            Dim jx(Block - 1) As Double, jy(Block - 1) As Double
            Dim ex = 0.0, ey = 0.0
            For Each p In pair.Points
                If Evaluate(state, forward, pair.First, pair.Second, p.X, p.Y, p.U, p.V, 0, 3, True, ex, ey, jx, jy) Then
                    AddPoint(sums, ex, ey, jx, jy, threshold)
                Else
                    sums.Cost += HuberCost(InvalidDistance(pair.Second), threshold)
                End If
                If Evaluate(state, backward, pair.Second, pair.First, p.U, p.V, p.X, p.Y, 3, 0, True, ex, ey, jx, jy) Then
                    AddPoint(sums, ex, ey, jx, jy, threshold)
                Else
                    sums.Cost += HuberCost(InvalidDistance(pair.First), threshold)
                End If
            Next
            Return sums
        End Function

        ''' <summary>Quadratisch bis zur Schwelle t, danach gerade: e^2 bzw. 2 t e - t^2.</summary>
        Private Shared Function HuberCost(distance As Double, threshold As Double) As Double
            Return If(distance <= threshold, distance * distance, 2.0 * threshold * distance - threshold * threshold)
        End Function

        Private Shared Sub AddPoint(sums As PairSums, ex As Double, ey As Double, jx As Double(), jy As Double(), threshold As Double)
            Dim distance = Math.Sqrt(ex * ex + ey * ey)
            sums.Cost += HuberCost(distance, threshold)
            Dim weight = If(distance <= threshold, 1.0, threshold / distance)
            For i = 0 To Block - 1
                sums.Gradient(i) += weight * (jx(i) * ex + jy(i) * ey)
                For j = i To Block - 1
                    sums.Matrix(i * Block + j) += weight * (jx(i) * jx(j) + jy(i) * jy(j))
                Next
            Next
        End Sub

        ''' <summary>
        ''' Rest eines Treffers: (px, py) der Aufnahme source, abgebildet in die Aufnahme target, gegen (qx, qy).
        ''' False, wenn die Kameras ihn nicht abbilden.
        '''
        ''' RECHNUNG, relative = R_target R_source^T:
        '''   a = (p - Mitte) / f, u mit u (1 + k |u|^2) = a, d = (u, 1), b = relative d, v = (b.x, b.y) / b.z,
        '''   e = f v (1 + k |v|^2) - (q - Mitte).
        '''
        ''' ABLEITUNGEN: exp([w]) R statt R gibt an der Zielkamera b + w x b und an der Quellkamera
        ''' b - relative (w x d). Mit P = de/db (2 x 3) also
        '''   de/dw_target = P (-[b]),  de/dw_source = P relative [d].
        ''' Fuer den Logarithmus von f ist da = -a und damit du = -u (1 + k s) / (1 + 3 k s), s = |u|^2; dazu
        ''' kommt f v (1 + k |v|^2) aus dem Vorfaktor. Fuer k ist du = -u s / (1 + 3 k s), dazu f v |v|^2.
        ''' Der Versatz der Mitte zaehlt zu ihr: da = -1 / f je Achse, du = (1 + k s)^-1 (E - 2 k u u^T / (1 + 3 k s)) da,
        ''' dazu 1 in der eigenen Achse des Rests.
        ''' </summary>
        ''' <param name="sourceSlot">Erste Stelle der Drehung der Quelle in jx und jy (0 oder 3).</param>
        ''' <param name="targetSlot">Dasselbe fuer das Ziel.</param>
        Private Function Evaluate(state As State, relative As Double(), source As Integer, target As Integer,
                                  px As Double, py As Double, qx As Double, qy As Double,
                                  sourceSlot As Integer, targetSlot As Integer, withDerivatives As Boolean,
                                  ByRef ex As Double, ByRef ey As Double, jx As Double(), jy As Double()) As Boolean
            Dim f = state.Focal, k = state.K1
            Dim ax = (px - (_frames(source).Width - 1) / 2.0 - state.ShiftX) / f, ay = (py - (_frames(source).Height - 1) / 2.0 - state.ShiftY) / f
            Dim distorted = Math.Sqrt(ax * ax + ay * ay)
            Dim undistort = If(distorted > 0.0, PanoramaCamera.UndistortRadius(distorted, k) / distorted, 1.0)
            If Double.IsNaN(undistort) Then Return False
            Dim ux = ax * undistort, uy = ay * undistort
            Dim s = ux * ux + uy * uy
            Dim bx = relative(0) * ux + relative(1) * uy + relative(2)
            Dim by = relative(3) * ux + relative(4) * uy + relative(5)
            Dim bz = relative(6) * ux + relative(7) * uy + relative(8)
            ' Fast 90 Grad neben der Blickachse oder dahinter.
            If Not (bz > 0.01 * Math.Sqrt(s + 1.0)) Then Return False
            Dim vx = bx / bz, vy = by / bz
            Dim t = vx * vx + vy * vy
            If Not (1.0 + 3.0 * k * t > 0.02) Then Return False
            Dim g = 1.0 + k * t
            ex = f * vx * g - (qx - (_frames(target).Width - 1) / 2.0 - state.ShiftX)
            ey = f * vy * g - (qy - (_frames(target).Height - 1) / 2.0 - state.ShiftY)
            If Not withDerivatives Then Return True

            ' P = f * d(v g)/dv * dv/db
            Dim p00 = f * (g + 2.0 * k * vx * vx) / bz, p01 = f * 2.0 * k * vx * vy / bz
            Dim p10 = p01, p11 = f * (g + 2.0 * k * vy * vy) / bz
            Dim p02 = -(p00 * vx + p01 * vy), p12 = -(p10 * vx + p11 * vy)
            ' Ziel: Spalten von -[b] sind (0, -bz, by), (bz, 0, -bx), (-by, bx, 0).
            jx(targetSlot) = -p01 * bz + p02 * by : jy(targetSlot) = -p11 * bz + p12 * by
            jx(targetSlot + 1) = p00 * bz - p02 * bx : jy(targetSlot + 1) = p10 * bz - p12 * bx
            jx(targetSlot + 2) = -p00 * by + p01 * bx : jy(targetSlot + 2) = -p10 * by + p11 * bx
            ' Q = P * relative
            Dim q00 = p00 * relative(0) + p01 * relative(3) + p02 * relative(6)
            Dim q01 = p00 * relative(1) + p01 * relative(4) + p02 * relative(7)
            Dim q02 = p00 * relative(2) + p01 * relative(5) + p02 * relative(8)
            Dim q10 = p10 * relative(0) + p11 * relative(3) + p12 * relative(6)
            Dim q11 = p10 * relative(1) + p11 * relative(4) + p12 * relative(7)
            Dim q12 = p10 * relative(2) + p11 * relative(5) + p12 * relative(8)
            ' Quelle: Spalten von [d] mit d = (ux, uy, 1) sind (0, 1, -uy), (-1, 0, ux), (uy, -ux, 0).
            jx(sourceSlot) = q01 - q02 * uy : jy(sourceSlot) = q11 - q12 * uy
            jx(sourceSlot + 1) = -q00 + q02 * ux : jy(sourceSlot + 1) = -q10 + q12 * ux
            jx(sourceSlot + 2) = q00 * uy - q01 * ux : jy(sourceSlot + 2) = q10 * uy - q11 * ux
            Dim slope = 1.0 + 3.0 * k * s
            Dim byFocal = -(1.0 + k * s) / slope
            jx(6) = f * vx * g + (q00 * ux + q01 * uy) * byFocal
            jy(6) = f * vy * g + (q10 * ux + q11 * uy) * byFocal
            Dim byK1 = -s / slope
            jx(7) = f * vx * t + (q00 * ux + q01 * uy) * byK1
            jy(7) = f * vy * t + (q10 * ux + q11 * uy) * byK1
            Dim outer = -1.0 / (f * (1.0 + k * s)), bend = 2.0 * k / slope
            Dim i00 = outer * (1.0 - bend * ux * ux), i01 = -outer * bend * ux * uy, i11 = outer * (1.0 - bend * uy * uy)
            jx(8) = 1.0 + q00 * i00 + q01 * i01 : jy(8) = q10 * i00 + q11 * i01
            jx(9) = q00 * i01 + q01 * i11 : jy(9) = 1.0 + q10 * i01 + q11 * i11
            Return True
        End Function
    End Class

End Namespace
