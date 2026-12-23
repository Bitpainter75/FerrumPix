Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Rechnet aus einer bestimmten Lage das Bild (Plan PANORAMA.md, Rechenkern 5 bis 8): Objektiv, Helligkeit,
    ''' Naht, Ueberblendung, Zuschnitt. Helligkeit und Naht entstehen auf den kleinen Fassungen, die die Lage
    ''' behalten hat; danach liest der Mischer jede Aufnahme noch einmal voll, eine nach der anderen.
    '''
    ''' Ein Abbruch kommt als OperationCanceledException heraus, jeder andere Ausgang als
    ''' <see cref="PanoramaImage.Failure"/>.
    ''' </summary>
    Public NotInheritable Class PanoramaRenderService

        Private Sub New()
        End Sub

        ''' <param name="loadImage">Liest die Aufnahme an einer Stelle der Eingabe, mit denselben Werten wie fuer die
        ''' Lage; ohne Angabe <see cref="PanoramaFrame.LoadImage"/> mit ihrem Pfad. Sie gehoert danach dem Lauf,
        ''' der ihre Bildpunkte veraendert.</param>
        ''' <param name="progress">Abschnitt, fertige und alle Schritte darin.</param>
        Public Shared Function Render(alignment As PanoramaAlignment, Optional options As PanoramaRenderOptions = Nothing,
                                      Optional parallel As ParallelOptions = Nothing,
                                      Optional cancellation As CancellationToken = Nothing,
                                      Optional loadImage As Func(Of Integer, LinearDngImage) = Nothing,
                                      Optional progress As Action(Of PanoramaRenderStage, Integer, Integer) = Nothing) As PanoramaImage
            Try
                Return RenderCore(alignment, options, parallel, cancellation, loadImage, progress)
            Catch ex As Exception When PanoramaMemory.IsShortage(ex)
                DiagnosticLogService.LogException("PanoramaRender", ex)
                Return New PanoramaImage With {.Failure = PanoramaRenderFailure.NotEnoughMemory}
            End Try
        End Function

        Private Shared Function RenderCore(alignment As PanoramaAlignment, options As PanoramaRenderOptions,
                                           parallel As ParallelOptions, cancellation As CancellationToken,
                                           loadImage As Func(Of Integer, LinearDngImage),
                                           progress As Action(Of PanoramaRenderStage, Integer, Integer)) As PanoramaImage
            Dim result As New PanoramaImage()
            If alignment Is Nothing OrElse Not alignment.Success OrElse alignment.Frames Is Nothing Then
                result.Failure = PanoramaRenderFailure.NoAlignment
                Return result
            End If
            If alignment.Group.Count >= PanoramaSeamMap.None Then
                result.Failure = PanoramaRenderFailure.TooManyFrames
                Return result
            End If
            If options Is Nothing Then options = New PanoramaRenderOptions()
            Dim running = PanoramaAlignmentService.WithCancellation(parallel, cancellation)
            Dim group = alignment.Group
            Dim frames = group.Select(Function(i) alignment.Frames(i)).ToList()
            Dim cameras = group.Select(Function(i) alignment.Cameras(i)).ToList()
            Dim thumbnails = frames.Select(Function(f) f.Thumbnail).ToList()
            Dim balance = thumbnails.Select(Function(t) t.WhiteBalance).ToList()
            Dim projection = alignment.Projection
            Dim periodic = alignment.IsFullCircle AndAlso projection.Kind = PanoramaProjectionKind.Cylindrical

            progress?.Invoke(PanoramaRenderStage.Seams, 0, 1)
            Dim lenses = frames.Select(Function(f) New PanoramaLens(LensFor(f, options), f.Width, f.Height)).ToList()
            result.LensName = lenses(0).Name
            Dim cells = PanoramaCells.Create(projection, periodic, cameras, thumbnails, lenses, running)
            Dim chosen = group.IndexOf(options.ReferenceIndex)
            Dim reference = If(chosen >= 0, chosen, ReferenceOf(cameras, projection))
            result.ReferenceIndex = group(reference)
            Dim gains = group.Select(Function(i) New Double(2) {}).ToArray()
            Dim shading = (Quadratic:=0.0, Quartic:=0.0)
            If options.MatchBrightness Then
                Dim perChannel = Not thumbnails.All(Function(t) t.IsCameraRgb)
                Dim solution = PanoramaExposure.Solve(cells, perChannel, balance, Not lenses.Any(Function(l) l.HasVignetting), running)
                gains = solution.Gains
                ' Der Ausgleich legt nur Verhaeltnisse fest, sein Mittel ist gesetzt. Eine gewaehlte Aufnahme
                ' bekommt den Faktor 1, alle anderen wandern gleich weit mit.
                If chosen >= 0 Then
                    Dim origin = gains(chosen).ToArray()
                    gains = gains.Select(Function(g) g.Select(Function(value, c) value - origin(c)).ToArray()).ToArray()
                End If
                shading = (solution.ShadingQuadratic, solution.ShadingQuartic)
                For Each lens In lenses
                    lens.ShadingQuadratic = shading.Quadratic
                    lens.ShadingQuartic = shading.Quartic
                Next
            End If
            result.ShadingQuadratic = shading.Quadratic
            result.ShadingQuartic = shading.Quartic
            result.Gains = New Double(alignment.Frames.Count - 1)() {}
            For i = 0 To group.Count - 1
                result.Gains(group(i)) = gains(i).Select(Function(g) Math.Exp(g)).ToArray()
            Next
            Dim finder = PanoramaSeamFinder.Find(cells, gains, balance, shading, running)
            result.SeamMap = New PanoramaSeamMap With {.Cell = cells.Cell, .Width = cells.Width, .Height = cells.Height, .Labels = finder.Labels}
            result.Seams = finder.Describe(group, gains, balance, shading)
            progress?.Invoke(PanoramaRenderStage.Seams, 1, 1)

            Dim blender As New PanoramaBlender(projection, cells, result.SeamMap, periodic, cameras, lenses,
                                               group.Select(Function(i) result.Gains(i)).ToArray(), running)
            cells = Nothing
            finder = Nothing
            result.Strips = If(options.Strips > 0, options.Strips, blender.StripsFor(AvailableMemoryService.AvailableBytes()))
            If result.Strips = 0 Then
                result.Failure = PanoramaRenderFailure.NotEnoughMemory
                Return result
            End If
            Dim facts As LinearDngImage = Nothing
            Dim pixels = blender.Run(
                Function(place)
                    Dim image = If(loadImage Is Nothing, PanoramaFrame.LoadImage(frames(place).Path), loadImage(group(place)))
                    If place = reference AndAlso image IsNot Nothing Then facts = image.WithoutPixels()
                    Return image
                End Function,
                result.Strips,
                Sub(done, total) progress?.Invoke(PanoramaRenderStage.Blending, done, total))
            If pixels Is Nothing Then
                result.Failure = PanoramaRenderFailure.FrameUnreadable
                Return result
            End If
            progress?.Invoke(PanoramaRenderStage.Finishing, 0, 1)
            ' Die Bezugsaufnahme kann ganz verdeckt sein, dann las der Mischer sie nicht.
            If facts Is Nothing Then facts = If(loadImage Is Nothing, PanoramaFrame.LoadImage(frames(reference).Path), loadImage(group(reference)))?.WithoutPixels()
            If facts Is Nothing Then
                result.Failure = PanoramaRenderFailure.FrameUnreadable
                Return result
            End If
            facts.Width = projection.CanvasWidth
            facts.Height = projection.CanvasHeight
            facts.Pixels = pixels
            facts.LensCorrected = True
            facts.LensName = result.LensName
            facts.Origin = "pano"
            result.Image = facts
            result.Crop = MergeCommonCrop.LargestRectangle(blender.Covered, facts.Width, facts.Height)
            running.CancellationToken.ThrowIfCancellationRequested()
            progress?.Invoke(PanoramaRenderStage.Finishing, 1, 1)
            Return result
        End Function

        ''' <summary>Das Profil einer RAW; ein fertiges Bild hat die Kamera schon korrigiert, oder niemand weiss
        ''' es.</summary>
        Private Shared Function LensFor(frame As PanoramaFrame, options As PanoramaRenderOptions) As LensDataService.Korrektur
            If Not options.LensCorrection OrElse String.IsNullOrEmpty(frame.Path) OrElse Not frame.Thumbnail.IsCameraRgb Then Return Nothing
            Return RawDecodeService.LensCorrectionForCameraRgb(frame.Path, options.LensChoice)
        End Function

        ''' <summary>Die Bezugsaufnahme der Automatik als Stelle der Eingabe, wie
        ''' <see cref="PanoramaImage.ReferenceIndex"/>.</summary>
        Friend Shared Function ReferenceIndexOf(alignment As PanoramaAlignment) As Integer
            Return alignment.Group(ReferenceOf(alignment.Group.Select(Function(i) alignment.Cameras(i)).ToList(), alignment.Projection))
        End Function

        ''' <summary>Die Aufnahme, deren Bildmitte der Mitte der Leinwand am naechsten liegt.</summary>
        Private Shared Function ReferenceOf(cameras As IReadOnlyList(Of PanoramaCamera), projection As PanoramaProjection) As Integer
            Dim best = 0
            Dim nearest = Double.PositiveInfinity
            For i = 0 To cameras.Count - 1
                Dim p = projection.FrameToCanvas(cameras(i), (cameras(i).Width - 1) / 2.0, (cameras(i).Height - 1) / 2.0)
                Dim dx = p.U - projection.CanvasWidth / 2.0, dy = p.V - projection.CanvasHeight / 2.0
                If dx * dx + dy * dy < nearest Then
                    nearest = dx * dx + dy * dy
                    best = i
                End If
            Next
            Return best
        End Function
    End Class

End Namespace
