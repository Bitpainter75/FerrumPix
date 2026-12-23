Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Zweiter Durchgang ueber die Treffer eines Paares, wenn Brennweite und Verzeichnung ungefaehr bekannt
    ''' sind: gesucht wird nur noch eine Drehung (RANSAC mit 2 Treffern statt 4).
    '''
    ''' WARUM: eine Homographie kennt keine Verzeichnung. Bei einem Weitwinkel mit k1 um -0,05 liegen die
    ''' Raender ueber hundert Punkte daneben, sie traegt dann nur einen Teil der Ueberlappung, und Paare mit
    ''' schmaler Ueberlappung (die nur aus Rand besteht) fallen ganz weg.
    ''' </summary>
    Friend NotInheritable Class PanoramaRotationMatcher

        Private Sub New()
        End Sub

        Private Const Iterations As Integer = 500
        Private Const RandomSeed As Integer = 4711
        ''' <summary>EIGENE REGEL fuer ein gueltiges Paar, lockerer als die fuer Homographien: bei bekannter
        ''' Brennweite legen drei Zahlen statt acht das Paar fest, und ein falsches traegt zufaellig nur zwei
        ''' oder drei Treffer. In Raeumen mit wenig Zeichnung stimmen oft nur 25 bis 40 Prozent der Treffer.</summary>
        Private Const MinInliers As Integer = 15
        Private Const InlierBase As Double = 5.0
        Private Const InlierShare As Double = 0.15
        ''' <summary>Die Treffer muessen in so vielen Feldern (acht je Seite) der ersten Aufnahme liegen: ein
        ''' einzelner wiederkehrender Gegenstand traegt sonst eine falsche Drehung.</summary>
        Private Const MinCells As Integer = 4
        Private Const CellsPerSide As Integer = 8

        ''' <summary>Prueft alle Paare mit den gegebenen Kameradaten. Ein Paar uebernimmt das Ergebnis, wenn es
        ''' damit gilt und mehr Treffer traegt als bisher. True, wenn sich etwas geaendert hat.</summary>
        Public Shared Function Improve(frames As IReadOnlyList(Of PanoramaFrame), pairs As IReadOnlyList(Of PanoramaPair),
                                       adjusted As PanoramaBundleAdjustment, parallel As ParallelOptions) As Boolean
            Dim found(pairs.Count - 1) As (Points As List(Of (X As Double, Y As Double, U As Double, V As Double)), Overlap As Integer)
            System.Threading.Tasks.Parallel.For(0, pairs.Count, parallel,
                Sub(index)
                    Dim pair = pairs(index)
                    found(index) = Match(adjusted.UnturnedCamera(pair.First), adjusted.UnturnedCamera(pair.Second), pair.AllPoints,
                                         FeatureAlignment.InlierThreshold * frames(pair.First).Factor)
                End Sub)
            Dim changed = False
            For index = 0 To pairs.Count - 1
                Dim pair = pairs(index)
                If found(index).Points Is Nothing OrElse Not IsConvincing(found(index).Points, found(index).Overlap, frames(pair.First)) Then Continue For
                If pair.Accepted AndAlso found(index).Points.Count <= pair.Inliers Then Continue For
                pair.Points = found(index).Points
                pair.OverlapMatches = found(index).Overlap
                pair.Accepted = True
                changed = True
            Next
            Return changed
        End Function

        Private Shared Function IsConvincing(points As List(Of (X As Double, Y As Double, U As Double, V As Double)), overlap As Integer,
                                             frame As PanoramaFrame) As Boolean
            If points.Count < MinInliers OrElse Not (points.Count > InlierBase + InlierShare * overlap) Then Return False
            Return points.Select(Function(p) (CInt(Math.Floor(p.X * CellsPerSide / frame.Width)), CInt(Math.Floor(p.Y * CellsPerSide / frame.Height)))).
                Distinct().Count() >= MinCells
        End Function

        Private Shared Function Match(a As PanoramaCamera, b As PanoramaCamera, matches As List(Of (X As Double, Y As Double, U As Double, V As Double)),
                                      limit As Double) As (Points As List(Of (X As Double, Y As Double, U As Double, V As Double)), Overlap As Integer)
            Dim usable As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
            Dim raysA As New List(Of (X As Double, Y As Double, Z As Double))()
            Dim raysB As New List(Of (X As Double, Y As Double, Z As Double))()
            For Each m In matches
                Dim ra = a.Ray(m.X, m.Y), rb = b.Ray(m.U, m.V)
                If Double.IsNaN(ra.X) OrElse Double.IsNaN(rb.X) Then Continue For
                usable.Add(m)
                raysA.Add(ra)
                raysB.Add(rb)
            Next
            If usable.Count < 2 Then Return (Nothing, 0)
            Dim random As New Random(RandomSeed)
            Dim best As List(Of Integer) = Nothing
            Dim bestRotation As Double() = Nothing
            For iteration = 1 To Iterations
                Dim i = random.Next(usable.Count), j = random.Next(usable.Count)
                If i = j Then Continue For
                ' Eine Drehung laesst den Winkel zwischen zwei Richtungen stehen; das wirft die meisten
                ' falschen Stichproben billig hinaus.
                Dim chordA = Distance(raysA(i), raysA(j)), chordB = Distance(raysB(i), raysB(j))
                If chordA < 0.02 OrElse Math.Abs(chordA - chordB) * a.FocalLength > 2.0 * limit Then Continue For
                Dim rotation = Fit(raysA, raysB, {i, j})
                Dim inliers = Count(b, rotation, raysA, usable, limit)
                If best Is Nothing OrElse inliers.Count > best.Count Then
                    best = inliers
                    bestRotation = rotation
                End If
            Next
            If best Is Nothing OrElse best.Count < 2 Then Return (Nothing, 0)
            For round = 1 To 3
                Dim rotation = Fit(raysA, raysB, best)
                Dim inliers = Count(b, rotation, raysA, usable, limit)
                If inliers.Count < best.Count Then Exit For
                best = inliers
                bestRotation = rotation
            Next
            b.Rotation = bestRotation
            Dim overlap = 0
            For Each r In raysA
                Dim p = b.Project(r.X, r.Y, r.Z)
                If b.Contains(p.X, p.Y) Then overlap += 1
            Next
            Return (best.Select(Function(m) usable(m)).ToList(), overlap)
        End Function

        ''' <summary>Die Drehung von den ersten auf die zweiten Richtungen ueber die gewaehlten Treffer.</summary>
        Private Shared Function Fit(raysA As List(Of (X As Double, Y As Double, Z As Double)), raysB As List(Of (X As Double, Y As Double, Z As Double)),
                                    chosen As IEnumerable(Of Integer)) As Double()
            Dim sums(8) As Double
            For Each m In chosen
                Dim a = raysA(m), b = raysB(m)
                sums(0) += a.X * b.X : sums(1) += a.X * b.Y : sums(2) += a.X * b.Z
                sums(3) += a.Y * b.X : sums(4) += a.Y * b.Y : sums(5) += a.Y * b.Z
                sums(6) += a.Z * b.X : sums(7) += a.Z * b.Y : sums(8) += a.Z * b.Z
            Next
            Return PanoramaMath.BestRotation(sums)
        End Function

        Private Shared Function Count(camera As PanoramaCamera, rotation As Double(), rays As List(Of (X As Double, Y As Double, Z As Double)),
                                      points As List(Of (X As Double, Y As Double, U As Double, V As Double)), limit As Double) As List(Of Integer)
            camera.Rotation = rotation
            Dim result As New List(Of Integer)()
            For m = 0 To points.Count - 1
                Dim p = camera.Project(rays(m).X, rays(m).Y, rays(m).Z)
                Dim dx = p.X - points(m).U, dy = p.Y - points(m).V
                ' NaN (hinter der Kamera) ist nie kleiner.
                If dx * dx + dy * dy <= limit * limit Then result.Add(m)
            Next
            Return result
        End Function

        Private Shared Function Distance(a As (X As Double, Y As Double, Z As Double), b As (X As Double, Y As Double, Z As Double)) As Double
            Return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z))
        End Function
    End Class

End Namespace
