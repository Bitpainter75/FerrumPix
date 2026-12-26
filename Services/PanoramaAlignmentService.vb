Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Bestimmt die Lage der Aufnahmen eines Panoramas: Paare, Gruppe, Kameras, Horizont, Projektion und
    ''' Leinwand (Plan PANORAMA.md, Rechenkern 1 bis 4). Bildpunkte rechnet erst die Ausgabe.
    '''
    ''' ANNAHME: die Kamera wurde nur gedreht, und alle Aufnahmen haben dieselbe Brennweite. Eine Verschiebung
    ''' aus der Hand bleibt als Rest stehen.
    '''
    ''' SPEICHER: die Aufnahmen werden nacheinander gelesen, behalten wird je Aufnahme nur die kleine Fassung
    ''' (<see cref="PanoramaFrame"/>). Eine RAW laeuft beim Lesen durch die Schleuse (DecodeGate).
    '''
    ''' Ein Abbruch kommt als OperationCanceledException heraus, jeder andere Ausgang als
    ''' <see cref="PanoramaAlignment.Failure"/>.
    ''' </summary>
    Public NotInheritable Class PanoramaAlignmentService

        Private Sub New()
        End Sub

        ''' <summary>So oft fallen Paare mit grossem Rest heraus und der Ausgleich rechnet neu.</summary>
        Private Const MaxPruningRounds As Integer = 3
        ''' <summary>Ab dieser Abweichung von den Aufnahmedaten (Logarithmus) gilt die Brennweite als
        ''' unsicher; Rundung und Fokusatmung bleiben darunter.</summary>
        Private Const MaxFocalChange As Double = 0.05
        ''' <summary>Dasselbe ohne Aufnahmedaten, gegen den Spielraum der Rechnung.</summary>
        Private Const MaxFocalTolerance As Double = 0.05
        Private Const MinStepDegrees As Double = 1.0
        Private Const GapStepFactor As Double = 1.6
        ''' <summary>So oft werden die Treffer mit den gefundenen Kameradaten neu gewaehlt.</summary>
        Private Const MaxMatchingRounds As Integer = 3
        ''' <summary>Ein Paar hat einen grossen Rest, wenn er das Dreifache des mittleren Paares ...</summary>
        Private Const PruneMedianFactor As Double = 3.0
        ''' <summary>... und zwei Punkte der kleinen Fassung uebersteigt.</summary>
        Private Const PruneNoiseFactor As Double = 2.0
        ''' <summary>Ein Rest ueber diesem Anteil der Diagonale ist keine Loesung mehr.</summary>
        Private Const MaxResidualShare As Double = 0.03

        ''' <summary>Liest die Dateien nacheinander und bestimmt ihre Lage.</summary>
        ''' <param name="loadImage">Ersetzt <see cref="PanoramaFrame.LoadImage"/>, etwa durch entrauschte
        ''' Aufnahmen.</param>
        ''' <param name="progress">Nach jeder gelesenen Aufnahme: wie viele von wie vielen.</param>
        ''' <param name="prepared">Was die Arbeitsflaeche aus einem frueheren Lauf behalten hat: gelesen und gerechnet
        ''' wird nur, was darin fehlt, und das Neue kommt hinein. <paramref name="loadImage"/> gilt dann nicht.</param>
        ''' <param name="forSmallCopies">Die Lage kommt in Punkten der verkleinerten Kopien aus
        ''' <paramref name="prepared"/> heraus statt in denen der vollen Aufnahmen.</param>
        Public Shared Function SolveFiles(paths As IReadOnlyList(Of String), Optional options As PanoramaOptions = Nothing,
                                          Optional parallel As ParallelOptions = Nothing,
                                          Optional cancellation As CancellationToken = Nothing,
                                          Optional loadImage As Func(Of String, LinearDngImage) = Nothing,
                                          Optional progress As Action(Of Integer, Integer) = Nothing,
                                          Optional prepared As PanoramaPreparedSeries = Nothing,
                                          Optional forSmallCopies As Boolean = False) As PanoramaAlignment
            Try
                Return SolveFilesCore(paths, If(options, New PanoramaOptions()), parallel, cancellation, loadImage, progress, prepared, forSmallCopies)
            Catch ex As Exception When PanoramaMemory.IsShortage(ex)
                DiagnosticLogService.LogException("PanoramaAlignment", ex)
                Return New PanoramaAlignment With {.Failure = PanoramaFailure.NotEnoughMemory}
            End Try
        End Function

        Private Shared Function SolveFilesCore(paths As IReadOnlyList(Of String), options As PanoramaOptions,
                                               parallel As ParallelOptions, cancellation As CancellationToken,
                                               loadImage As Func(Of String, LinearDngImage),
                                               progress As Action(Of Integer, Integer),
                                               prepared As PanoramaPreparedSeries, forSmallCopies As Boolean) As PanoramaAlignment
            Dim result As New PanoramaAlignment()
            If paths Is Nothing OrElse paths.Count < 2 Then
                result.Failure = PanoramaFailure.TooFewFrames
                Return result
            End If
            Dim running = WithCancellation(parallel, cancellation)
            Dim frames As New List(Of PanoramaFrame)()
            Dim metadata As New List(Of PanoramaFrameMetadata)()
            For Each path In paths
                running.CancellationToken.ThrowIfCancellationRequested()
                Dim shot As (Frame As PanoramaFrame, Metadata As PanoramaFrameMetadata) = Nothing
                If prepared IsNot Nothing Then shot = prepared.Find(path)
                If shot.Frame Is Nothing Then
                    ' Vor der ersten Aufnahme ist die Groesse noch nicht bekannt.
                    If frames.Count > 0 Then PanoramaMemory.RequireForReading(frames(0).Width, frames(0).Height)
                    If prepared IsNot Nothing Then
                        shot = prepared.Read(path, running)
                    Else
                        shot.Frame = PanoramaFrame.FromImage(If(loadImage Is Nothing, PanoramaFrame.LoadImage(path), loadImage(path)), running)
                        If shot.Frame IsNot Nothing Then
                            shot.Frame.Path = path
                            shot.Metadata = PanoramaFrameMetadata.Read(path)
                        End If
                    End If
                End If
                If shot.Frame Is Nothing Then
                    result.UnreadablePaths.Add(path)
                Else
                    frames.Add(shot.Frame)
                    metadata.Add(shot.Metadata)
                End If
                progress?.Invoke(frames.Count + result.UnreadablePaths.Count, paths.Count)
            Next
            If result.UnreadablePaths.Count > 0 Then
                result.Failure = PanoramaFailure.FrameUnreadable
                Return result
            End If
            Dim solution = prepared?.SolutionFor(frames, options)
            If solution Is Nothing Then
                solution = SolveCameras(frames, metadata, options, running)
                prepared?.Keep(solution)
            End If
            Return solution.ToAlignment(options, If(forSmallCopies, frames(0).Factor, 1))
        End Function

        ''' <summary>Bestimmt die Lage schon gelesener Aufnahmen.</summary>
        ''' <param name="images">Die Aufnahmen in ihrer kleinen Fassung, in beliebiger Reihenfolge; ab
        ''' elf sucht die Rechnung Nachbarn zuerst in dieser Reihenfolge.</param>
        ''' <param name="metadata">Je Aufnahme die Angaben zur Brennweite, an derselben Stelle; darf fehlen.</param>
        Public Shared Function Solve(images As IReadOnlyList(Of PanoramaFrame), Optional metadata As IReadOnlyList(Of PanoramaFrameMetadata) = Nothing,
                                     Optional options As PanoramaOptions = Nothing,
                                     Optional parallel As ParallelOptions = Nothing,
                                     Optional cancellation As CancellationToken = Nothing) As PanoramaAlignment
            If options Is Nothing Then options = New PanoramaOptions()
            Return SolveCameras(images, metadata, options, WithCancellation(parallel, cancellation)).ToAlignment(options, 1)
        End Function

        ''' <summary>Alles, was von Projektion und Hoechstgroesse der Leinwand nicht abhaengt.</summary>
        Private Shared Function SolveCameras(images As IReadOnlyList(Of PanoramaFrame), metadata As IReadOnlyList(Of PanoramaFrameMetadata),
                                             options As PanoramaOptions, running As ParallelOptions) As PanoramaSolution
            Dim result As New PanoramaAlignment()
            Dim solution As New PanoramaSolution(result, images, options.EstimateDistortion)
            If images Is Nothing OrElse images.Count < 2 Then
                result.Failure = PanoramaFailure.TooFewFrames
                Return solution
            End If
            Dim count = images.Count
            result.Cameras = New PanoramaCamera(count - 1) {}
            result.Frames = images
            If Not HaveSameSize(images) Then
                result.Failure = PanoramaFailure.DifferentSizes
                Return solution
            End If

            result.Pairs = PanoramaPairFinder.Find(images, running)
            Dim used = ChooseGroup(count, result)
            If result.Group.Count < 2 Then
                result.Failure = PanoramaFailure.NoOverlap
                Return solution
            End If
            result.HomographyFocalLength = PanoramaFocalLength.FromHomographies(images, used)
            Dim start = PanoramaFocalLength.Choose(images, metadata, result.Group, result.HomographyFocalLength)
            result.InitialFocalLength = start.FocalLength
            result.FocalSource = start.Source
            result.MixedFocalLengths = start.Mixed

            Dim adjusted = Adjust(images, result, used, options, running, Nothing)
            ' Mit Brennweite und Verzeichnung noch einmal ueber alle Treffer: das holt Paare zurueck, die
            ' eine Homographie wegen der Verzeichnung nicht traegt.
            For round = 1 To MaxMatchingRounds
                If adjusted Is Nothing Then Exit For
                If Not PanoramaRotationMatcher.Improve(images, result.Pairs, adjusted, running) Then Exit For
                used = ChooseGroup(count, result)
                adjusted = Adjust(images, result, used, options, running, adjusted)
            Next
            If adjusted IsNot Nothing Then
                PanoramaPointRefiner.Refine(images, used, adjusted, running)
                adjusted = Adjust(images, result, used, options, running, adjusted)
            End If
            If adjusted Is Nothing Then
                result.Failure = PanoramaFailure.NotSolvable
                Return solution
            End If
            For Each pair In used
                pair.Used = True
            Next
            result.FocalLength = adjusted.FocalLength
            result.K1 = adjusted.K1
            result.CenterShiftX = adjusted.UnturnedCamera(result.Group(0)).ShiftX
            result.CenterShiftY = adjusted.UnturnedCamera(result.Group(0)).ShiftY
            result.FocalLengthTolerance = adjusted.FocalLengthTolerance()
            Dim change = Math.Abs(Math.Log(result.FocalLength / result.InitialFocalLength))
            result.FocalLengthUncertain = If(IsTrusted(result.FocalSource), change > MaxFocalChange, result.FocalLengthTolerance > MaxFocalTolerance)

            Dim solved = result.Group.Select(Function(i) adjusted.CameraOf(i)).ToList()
            Dim straight = PanoramaHorizon.Straighten(solved.Select(Function(c) c.Rotation).ToList())
            result.HorizonFromAxes = straight.FromAxes
            solved = Rebased(solved, straight.World)
            Dim coverage = PanoramaProjection.Measure(solved)
            If coverage IsNot Nothing Then
                ' Die Mitte des gedeckten Bereichs nach vorn; am gedeckten Winkel aendert das nichts.
                solved = Rebased(solved, PanoramaHorizon.TurnedBy(coverage.CenterYaw))
                result.HorizontalDegrees = coverage.HorizontalAngle * 180.0 / Math.PI
                result.VerticalDegrees = coverage.VerticalAngle * 180.0 / Math.PI
                result.IsFullCircle = coverage.IsFullCircle
            End If
            For i = 0 To result.Group.Count - 1
                result.Cameras(result.Group(i)) = solved(i)
            Next
            result.Gaps = FindGaps(result, used)
            solution.Coverage = coverage
            Return solution
        End Function

        ''' <summary>Kommt die Brennweite aus den Aufnahmedaten?</summary>
        Private Shared Function IsTrusted(source As PanoramaFocalSource) As Boolean
            Return source <= PanoramaFocalSource.CameraCropFactor
        End Function

        ''' <summary>Geht die Aufnahmen von links nach rechts durch: eine Luecke ist, wo kein Paar hinueberreicht
        ''' (nur beim Kreis moeglich) oder wo Aufnahmen ausgelassen sind und der Schritt viel groesser ist als
        ''' sonst.</summary>
        Private Shared Function FindGaps(result As PanoramaAlignment, used As IReadOnlyList(Of PanoramaPair)) As List(Of PanoramaGap)
            Dim yaw = Function(index As Integer) result.Cameras(index).YawDegrees
            Dim turn = Function(first As Double, second As Double) second - first - 360.0 * Math.Floor((second - first) / 360.0)
            Dim ordered = result.Group.OrderBy(Function(i) yaw(i)).ThenBy(Function(i) i).ToList()
            Dim steps As New List(Of PanoramaGap)()
            For place = 0 To ordered.Count - If(result.IsFullCircle, 1, 2)
                Dim left = ordered(place), right = ordered((place + 1) Mod ordered.Count)
                Dim middle = yaw(left) + turn(yaw(left), yaw(right)) / 2.0
                Dim spanned = used.Any(
                    Function(pair)
                        Dim width = turn(yaw(pair.First), yaw(pair.Second))
                        ' Der kuerzere Bogen des Paares, nach rechts gelesen.
                        If width <= 180.0 Then Return turn(yaw(pair.First), middle) <= width
                        Return turn(yaw(pair.Second), middle) <= 360.0 - width
                    End Function)
                steps.Add(New PanoramaGap With {.Left = left, .Right = right, .Degrees = turn(yaw(left), yaw(right)), .Unconnected = Not spanned})
            Next
            ' Uebereinander liegende Aufnahmen (mehrere Zeilen) sagen nichts ueber den ueblichen Schritt.
            Dim usual = PanoramaMath.Median(steps.Where(Function(s) s.Degrees > MinStepDegrees).Select(Function(s) s.Degrees).ToList())
            Return steps.Where(Function(s) s.Unconnected OrElse (result.Omitted.Count > 0 AndAlso s.Degrees > GapStepFactor * usual)).ToList()
        End Function

        ''' <summary>Setzt Gruppe und Ausgelassene und gibt die gueltigen Paare der Gruppe zurueck.</summary>
        Private Shared Function ChooseGroup(count As Integer, result As PanoramaAlignment) As List(Of PanoramaPair)
            result.Group = PanoramaPairFinder.LargestGroup(count, result.Pairs)
            result.Omitted = Enumerable.Range(0, count).Except(result.Group).ToList()
            Dim members As New HashSet(Of Integer)(result.Group)
            Return result.Pairs.Where(Function(p) p.Accepted AndAlso members.Contains(p.First)).ToList()
        End Function

        ''' <summary>Ausgleich mit Aussortieren: Paare mit grossem Rest fallen heraus, die schlechtesten zuerst,
        ''' solange die Gruppe ohne sie zusammenhaengt. Kuerzt <paramref name="used"/> und setzt den
        ''' Rest der Paare. Nothing, wenn keine Loesung herauskommt.</summary>
        Private Shared Function Adjust(images As IReadOnlyList(Of PanoramaFrame), result As PanoramaAlignment, used As List(Of PanoramaPair),
                                       options As PanoramaOptions, parallel As ParallelOptions, previous As PanoramaBundleAdjustment) As PanoramaBundleAdjustment
            Dim trusted = IsTrusted(result.FocalSource)
            Dim noise = CDbl(result.Group.Max(Function(i) images(i).Factor))
            Dim adjusted As PanoramaBundleAdjustment = Nothing
            For round = 0 To MaxPruningRounds
                adjusted = PanoramaBundleAdjustment.Run(images, result.Group, used, result.InitialFocalLength, trusted, options.EstimateDistortion, parallel, If(adjusted, previous))
                If adjusted Is Nothing Then Return Nothing
                result.ResidualRms = adjusted.MeasureResiduals(used)
                If round = MaxPruningRounds Then Exit For
                Dim limit = Math.Max(PruneNoiseFactor * noise, PruneMedianFactor * PanoramaMath.Median(used.Select(Function(p) p.ResidualRms).ToList()))
                Dim removed = False
                For Each pair In used.Where(Function(p) p.ResidualRms > limit).OrderByDescending(Function(p) p.ResidualRms).ThenBy(Function(p) p.First).ThenBy(Function(p) p.Second).ToList()
                    If Not PanoramaPairFinder.IsConnected(images.Count, result.Group, used.Where(Function(p) p IsNot pair)) Then Continue For
                    used.Remove(pair)
                    removed = True
                Next
                If Not removed Then Exit For
            Next
            Dim first = images(result.Group(0))
            Dim diagonal = Math.Sqrt(CDbl(first.Width) * first.Width + CDbl(first.Height) * first.Height)
            If Not (result.ResidualRms <= MaxResidualShare * diagonal) Then Return Nothing
            Return adjusted
        End Function

        Private Shared Function Rebased(cameras As IEnumerable(Of PanoramaCamera), world As Double()) As List(Of PanoramaCamera)
            Return cameras.Select(Function(c) c.WithRotation(PanoramaHorizon.Rebase(c.Rotation, world))).ToList()
        End Function

        ''' <summary>Gleiche Masse und gleich kleine Fassung; hoch und quer darf gemischt sein.</summary>
        Private Shared Function HaveSameSize(images As IReadOnlyList(Of PanoramaFrame)) As Boolean
            Dim longSide = Math.Max(images(0).Width, images(0).Height), shortSide = Math.Min(images(0).Width, images(0).Height)
            Return images.All(Function(f) Math.Max(f.Width, f.Height) = longSide AndAlso Math.Min(f.Width, f.Height) = shortSide AndAlso f.Factor = images(0).Factor)
        End Function

        ''' <summary>Fadenzahl und Planer des Aufrufers mit dem Abbruch; ohne eigenen Abbruch gilt der des
        ''' Aufrufers.</summary>
        Friend Shared Function WithCancellation(parallel As ParallelOptions, cancellation As CancellationToken) As ParallelOptions
            If parallel Is Nothing Then Return New ParallelOptions With {.CancellationToken = cancellation}
            Return New ParallelOptions With {.MaxDegreeOfParallelism = parallel.MaxDegreeOfParallelism, .TaskScheduler = parallel.TaskScheduler,
                                             .CancellationToken = If(cancellation.CanBeCanceled, cancellation, parallel.CancellationToken)}
        End Function
    End Class

End Namespace
