Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Sucht die Aufnahmen, die sich ueberlappen, ueber Merkmale (<see cref="FeatureAlignment"/>) mit einer
    ''' Homographie je Paar, und die groesste zusammenhaengende Gruppe.
    '''
    ''' EIN PAAR GILT nach Brown und Lowe (2007): tragende Treffer ueber 8 + 0,3 mal der Treffer in der
    ''' Ueberlappung, dazu eine Mindestzahl. Treffer ausserhalb der Ueberlappung koennen nicht stimmen und
    ''' sagen nichts ueber das Paar; sie mitzuzaehlen, benachteiligte schmale Ueberlappungen.
    '''
    ''' BIS <see cref="AllPairsLimit"/> AUFNAHMEN alle Paare, darueber die Nachbarn in der Reihenfolge der
    ''' Eingabe und je Aufnahme die besten weiteren nach einer billigen Vorauswahl.
    ''' </summary>
    Friend NotInheritable Class PanoramaPairFinder

        Private Sub New()
        End Sub

        Public Const AllPairsLimit As Integer = 10
        Private Const NeighborReach As Integer = 3
        Private Const ExtraPerFrame As Integer = 4
        Private Const QuickPerCell As Integer = 10
        ''' <summary>So viele Treffer der Vorauswahl braucht ein Paar, um geprueft zu werden.</summary>
        Private Const QuickMinimum As Integer = 12
        Private Const MinInliers As Integer = 20
        Private Const InlierBase As Double = 8.0
        Private Const InlierShare As Double = 0.3

        ''' <summary>Weite Grenzen: Nachbarn duerfen sich auf einem schmalen Streifen ueberlappen, und bei
        ''' grossem Bildwinkel verzerrt die Drehung diesen Streifen stark. Falsche Paare haelt die Regel fuer die
        ''' Treffer fern und danach der Rest im Ausgleich.</summary>
        Private Shared Function Limits() As FeatureLimits
            Return New FeatureLimits With {.OverlapOnly = True, .MaxOffsetShare = 1.0, .MaxRotationDegrees = 60.0, .MaxScale = 4.0,
                                           .MinInliers = MinInliers, .MinInlierShare = InlierShare, .MinCells = 2}
        End Function

        ''' <summary>Die geprueften Paare mit Treffern, nach (First, Second) geordnet.</summary>
        Public Shared Function Find(frames As IReadOnlyList(Of PanoramaFrame), parallel As ParallelOptions) As List(Of PanoramaPair)
            Dim found As New List(Of PanoramaPair)()
            Dim chosenLimits = Limits()
            For Each candidate In Candidates(frames, parallel)
                parallel.CancellationToken.ThrowIfCancellationRequested()
                Dim first = frames(candidate.First), second = frames(candidate.Second)
                Dim estimate = FeatureAlignment.Estimate(first.Working, second.Working, AlignmentModel.Homography, parallel, chosenLimits)
                If estimate Is Nothing OrElse estimate.Matches = 0 Then Continue For
                Dim pair As New PanoramaPair With {.First = candidate.First, .Second = candidate.Second,
                                                   .Matches = estimate.Matches, .OverlapMatches = estimate.OverlapMatches}
                ' Von der kleinen Fassung auf volle Punkte: x_voll = f x_klein + (f - 1) / 2.
                Dim f = CDbl(first.Factor), c = (f - 1) / 2.0
                For Each p In estimate.InlierPoints
                    pair.Points.Add((p.X * f + c, p.Y * f + c, p.U * f + c, p.V * f + c))
                Next
                For Each p In FeatureAlignment.MatchAll(first.Working, second.Working, estimate.Detector, parallel)
                    pair.AllPoints.Add((p.X * f + c, p.Y * f + c, p.U * f + c, p.V * f + c))
                Next
                If estimate.Transform IsNot Nothing Then
                    Dim toSmall = {1 / f, 0.0, -c / f, 0.0, 1 / f, -c / f, 0.0, 0.0, 1.0}
                    Dim toFull = {f, 0.0, c, 0.0, f, c, 0.0, 0.0, 1.0}
                    pair.Transform = ImageAlignmentService.Compose(ImageAlignmentService.Compose(toSmall, estimate.Transform), toFull)
                End If
                pair.Accepted = estimate.Confident AndAlso pair.Transform IsNot Nothing AndAlso
                                pair.Inliers > InlierBase + InlierShare * pair.OverlapMatches
                found.Add(pair)
            Next
            Return found
        End Function

        ''' <summary>Die Paare, die geprueft werden, aufsteigend geordnet.</summary>
        Private Shared Function Candidates(frames As IReadOnlyList(Of PanoramaFrame), parallel As ParallelOptions) As List(Of (First As Integer, Second As Integer))
            Dim count = frames.Count
            Dim chosen As New HashSet(Of (First As Integer, Second As Integer))()
            If count <= AllPairsLimit Then
                For i = 0 To count - 2
                    For j = i + 1 To count - 1
                        chosen.Add((i, j))
                    Next
                Next
            Else
                Dim scores(count * count - 1) As Integer
                For i = 0 To count - 2
                    For j = i + 1 To count - 1
                        If j - i <= NeighborReach Then
                            chosen.Add((i, j))
                            Continue For
                        End If
                        parallel.CancellationToken.ThrowIfCancellationRequested()
                        Dim score = FeatureAlignment.QuickMatchCount(frames(i).Working, frames(j).Working, QuickPerCell, parallel)
                        scores(i * count + j) = score
                        scores(j * count + i) = score
                    Next
                Next
                For i = 0 To count - 1
                    Dim row = i
                    Dim best = Enumerable.Range(0, count).Where(Function(j) scores(row * count + j) >= QuickMinimum).
                        OrderByDescending(Function(j) scores(row * count + j)).ThenBy(Function(j) j).Take(ExtraPerFrame)
                    For Each j In best
                        chosen.Add((Math.Min(i, j), Math.Max(i, j)))
                    Next
                Next
            End If
            Return chosen.OrderBy(Function(p) p.First).ThenBy(Function(p) p.Second).ToList()
        End Function

        ''' <summary>Die groesste ueber gueltige Paare zusammenhaengende Gruppe, aufsteigend; bei gleicher Groesse
        ''' die mit mehr tragenden Treffern, dann die mit der ersten Aufnahme. Leer, wenn kein Paar gilt.</summary>
        Public Shared Function LargestGroup(count As Integer, pairs As IReadOnlyList(Of PanoramaPair)) As List(Of Integer)
            Dim accepted = pairs.Where(Function(p) p.Accepted).ToList()
            If accepted.Count = 0 Then Return New List(Of Integer)()
            Dim labels = Components(count, accepted)
            Dim best = Enumerable.Range(0, count).GroupBy(Function(i) labels(i)).
                Select(Function(g) (Members:=g.ToList(), Inliers:=accepted.Where(Function(p) labels(p.First) = g.Key).Sum(Function(p) p.Inliers))).
                OrderByDescending(Function(g) g.Members.Count).ThenByDescending(Function(g) g.Inliers).ThenBy(Function(g) g.Members(0)).First()
            Return best.Members
        End Function

        ''' <summary>Haengen die Aufnahmen der Gruppe ueber diese Paare zusammen?</summary>
        Public Shared Function IsConnected(count As Integer, group As IReadOnlyList(Of Integer), pairs As IEnumerable(Of PanoramaPair)) As Boolean
            Dim labels = Components(count, pairs)
            Return group.All(Function(i) labels(i) = labels(group(0)))
        End Function

        ''' <summary>Je Aufnahme die kleinste Stelle ihrer zusammenhaengenden Gruppe.</summary>
        Private Shared Function Components(count As Integer, pairs As IEnumerable(Of PanoramaPair)) As Integer()
            Dim labels = Enumerable.Range(0, count).ToArray()
            Dim links = pairs.ToList()
            Dim changed = True
            While changed
                changed = False
                For Each link In links
                    Dim lowest = Math.Min(labels(link.First), labels(link.Second))
                    If labels(link.First) <> lowest OrElse labels(link.Second) <> lowest Then
                        labels(link.First) = lowest
                        labels(link.Second) = lowest
                        changed = True
                    End If
                Next
            End While
            Return labels
        End Function
    End Class

End Namespace
