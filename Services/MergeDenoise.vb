Imports System
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Entrauschen mit Modell in der Arbeitsflaeche zum Zusammenfuegen (Plan ZUSAMMENFUEGEN.md,
    ''' Entscheidung 7 vor V5). Gerechnet je Aufnahme beim Lesen auf dem Sensormuster, VOR dem
    ''' Ausrichten, mit denselben Bausteinen wie "DNG linear" (RawDecodeService.ApplyModelDenoiseToCameraRgb).
    '''
    ''' EINE STAERKE FUER DIE GANZE REIHE, gemessen an der Bezugsaufnahme mit der Automatik des Exports
    ''' (DenoiseModelService.StrengthForRequest samt "lohnt nicht" und "zu klein"): so tragen alle
    ''' Aufnahmen dasselbe Restkorn, und zwischen Flaechen aus verschiedenen Aufnahmen entsteht keine
    ''' Naht. Eine feste Staerke gilt so, wie sie ist. Nur RAW; die schnelle Vorschau rechnet ohne Modell.</summary>
    Public NotInheritable Class MergeDenoise

        Private Sub New()
        End Sub

        ''' <summary>Wie der Lauf entrauscht: Nothing = gar nicht (aus, Automatik laesst aus, Modell
        ''' fehlt), sonst die Staerke fuer jede Aufnahme und ob das Modell fehlte.</summary>
        Public NotInheritable Class SeriesPlan
            Public Property Strength As Double?
            ''' <summary>Das Verfahren der Bezugsaufnahme (Netz und Muster).</summary>
            Public Property Method As RawDenoiseMethod
            ''' <summary>Das Modell fuer diese Kamera ist nicht da; der Lauf rechnet ohne.</summary>
            Public Property ModelMissing As Boolean
            ''' <summary>Die Automatik hielt den Lauf fuer unnoetig (oder das Bild fuer zu klein).</summary>
            Public Property Skipped As Boolean
        End Class

        ''' <summary>Die Staerke fuer die Reihe, gemessen an der Bezugsaufnahme (Automatik) oder fest.
        ''' Liest bei der Automatik die Bezugsaufnahme einmal entwickelt (durch DecodeGate).</summary>
        Public Shared Function PlanFor(referencePath As String, request As DenoiseModelService.DenoiseRequest) As SeriesPlan
            Dim plan As New SeriesPlan()
            If request Is Nothing OrElse String.IsNullOrWhiteSpace(referencePath) OrElse
               Not DenoiseModelService.SupportsFile(referencePath) Then Return plan
            plan.Method = ImageAdjustments.ModelDenoiseMethodForDevelopment(referencePath, ImageAdjustments.CurrentChdkDevelopmentVersion)
            If Not DenoiseModelService.AvailableFor(plan.Method) Then
                plan.ModelMissing = True
                DiagnosticLogService.LogAlways("Entrauschen", $"{IO.Path.GetFileName(referencePath)}: Reihe ohne Entrauschen, das Modell fehlt")
                Return plan
            End If
            Dim name = IO.Path.GetFileName(referencePath) & " (Reihe)"
            If request.Automatic Then
                Using developed = RawDecodeService.TryDecode(referencePath)
                    If developed Is Nothing Then Return plan
                    plan.Strength = DenoiseModelService.StrengthForRequest(developed, request, name, rawStage:=True, method:=plan.Method)
                End Using
                plan.Skipped = Not plan.Strength.HasValue
            Else
                plan.Strength = DenoiseModelService.StrengthForRequest(Nothing, request, name, rawStage:=True, method:=plan.Method)
            End If
            Return plan
        End Function

        ''' <summary>Breite und Hoehe des Ausschnitts, an dem die Automatik bei HDR misst: gross genug fuer
        ''' das Mass der Automatik (DenoiseModelService.AutoMinimumPixels, 3 MP), klein genug, dass das
        ''' Mischen ohne Modell wenig kostet.</summary>
        Public Const HdrCropWidth As Integer = 2048
        Public Const HdrCropHeight As Integer = 1536

        ''' <summary>HDR: die Automatik misst NICHT an der Bezugsaufnahme (das gemischte Ergebnis rauscht
        ''' rund halb so stark, gemessen im Plan), sondern an einem Ausschnitt in voller Aufloesung aus
        ''' der Mitte, der vorher ohne Modell gemischt wird (Entscheidung Koordinator 2026-12-21). Die
        ''' Aufnahmen des Ausschnitts richtet der Kern selbst aus. Ist das Mass dort nicht belastbar
        ''' (Rauschen 0 oder nicht messbar), bleibt das Entrauschen aus und das Protokoll sagt es. Eine
        ''' feste Staerke gilt wie bei <see cref="PlanFor"/>.</summary>
        ''' <param name="store">Nimmt die dafuer voll gelesenen Aufnahmen fuer den Lauf danach auf.</param>
        Public Shared Function PlanForHdr(paths As IReadOnlyList(Of String), referencePath As String,
                                          request As DenoiseModelService.DenoiseRequest,
                                          Optional cancel As CancellationToken = Nothing,
                                          Optional cropToCommon As Boolean = False,
                                          Optional store As MergeFrameStore = Nothing) As SeriesPlan
            If request Is Nothing OrElse Not request.Automatic Then Return PlanFor(referencePath, request)
            Dim plan As New SeriesPlan()
            If String.IsNullOrWhiteSpace(referencePath) OrElse Not DenoiseModelService.SupportsFile(referencePath) Then Return plan
            plan.Method = ImageAdjustments.ModelDenoiseMethodForDevelopment(referencePath, ImageAdjustments.CurrentChdkDevelopmentVersion)
            If Not DenoiseModelService.AvailableFor(plan.Method) Then
                plan.ModelMissing = True
                DiagnosticLogService.LogAlways("Entrauschen", $"{IO.Path.GetFileName(referencePath)}: Reihe ohne Entrauschen, das Modell fehlt")
                Return plan
            End If
            Dim noise = HdrCropNoise(paths, referencePath, cancel, cropToCommon, store)
            Dim name = IO.Path.GetFileName(referencePath) & " (HDR-Ausschnitt)"
            If Single.IsNaN(noise) OrElse noise <= 0.0F Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{name}: Rauschen nicht belastbar messbar ({noise:F2}) - ausgelassen")
                plan.Skipped = True
                Return plan
            End If
            Dim suggestion = DenoiseModelService.SuggestFor(noise, request.Grain, rawStage:=True, method:=plan.Method)
            If Not suggestion.Worthwhile Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{name}: Rauschen {noise:F2}, Staerke waere {suggestion.Strength:F0} - ausgelassen")
                plan.Skipped = True
                Return plan
            End If
            DiagnosticLogService.LogAlways("Entrauschen", $"{name}: Rauschen {noise:F2}, Staerke {suggestion.Strength:F0}")
            plan.Strength = suggestion.Strength
            Return plan
        End Function

        ''' <summary>Das Rauschen des ohne Modell gemischten Ausschnitts aus der Mitte, entwickelt mit den
        ''' Startwerten einer RAW und mit dem Mass der Automatik geschaetzt; NaN, wenn es nicht ging.</summary>
        Public Shared Function HdrCropNoise(paths As IReadOnlyList(Of String), referencePath As String,
                                            Optional cancel As CancellationToken = Nothing,
                                            Optional cropToCommon As Boolean = False,
                                            Optional store As MergeFrameStore = Nothing) As Single
            Dim check = HdrMergeService.CheckSources(paths)
            Dim ordered = check.Sources
            Dim referenceIndex = ordered.FindIndex(Function(s) String.Equals(s.Path, referencePath, StringComparison.Ordinal))
            If referenceIndex < 0 Then Return Single.NaN
            Dim frames = ordered.Select(Function(src) New HdrMergeFrame With {
                .Path = src.Path, .ExposureSeconds = src.ExposureSeconds, .Aperture = src.Aperture, .Iso = src.Iso,
                .Load = Function()
                            Dim whole = RawDecodeService.DecodeCameraRgb(src.Path, throwWithoutMemory:=False, sensorLevels:=True)
                            Dim part = CenterCrop(whole, HdrCropWidth, HdrCropHeight)
                            ' Ein kleines Bild IST sein Ausschnitt und gehoert dann dem Kern.
                            If Not Object.ReferenceEquals(whole, part) Then store?.Keep(src.Path, whole)
                            Return part
                        End Function}).ToList()
            Dim result = HdrMergeService.Merge(frames, referenceIndex, New HdrMergeOptions(), cancellation:=cancel)
            If result?.Image Is Nothing OrElse cancel.IsCancellationRequested Then Return Single.NaN
            ' Zugeschnitten oeffnet das Ergebnis nur mit dem gemeinsamen Bereich: der Rand des Ausschnitts,
            ' den nicht alle Aufnahmen decken, zaehlt dann nicht mit (Fahrplan Punkt 3).
            If cropToCommon AndAlso result.CommonRect.HasValue AndAlso
               Not MergeCommonCrop.IsFull(result.CommonRect.Value, result.Image.Width, result.Image.Height) Then
                result.Image = Subset(result.Image, result.CommonRect.Value)
            End If
            Dim folder = IO.Path.Combine(IO.Path.GetTempPath(), "ferrumpix-hdrcrop-" & Guid.NewGuid().ToString("N"))
            IO.Directory.CreateDirectory(folder)
            Try
                Dim target = IO.Path.Combine(folder, "ausschnitt.dng")
                If Not LinearDngWriterService.WriteWithPreview(target, result.Image, Nothing, cancel, LinearDngWriterService.HdrSampleFormat) Then Return Single.NaN
                Using developed = RawDecodeService.TryDecode(target)
                    If developed Is Nothing Then Return Single.NaN
                    Return ImageProcessor.EstimateNoiseLevel(developed)
                End Using
            Finally
                Try
                    IO.Directory.Delete(folder, True)
                Catch
                End Try
            End Try
        End Function

        ''' <summary>Ein Rechteck eines Kamera-RGB samt seinen Angaben.</summary>
        Friend Shared Function Subset(image As LinearDngImage, rect As SkiaSharp.SKRectI) As LinearDngImage
            Dim w = rect.Width, h = rect.Height
            Dim pixels(w * h * 3 - 1) As Single
            For y = 0 To h - 1
                Array.Copy(image.Pixels, ((rect.Top + y) * image.Width + rect.Left) * 3, pixels, y * w * 3, w * 3)
            Next
            Return New LinearDngImage With {
                .Width = w, .Height = h, .Pixels = pixels,
                .ColorMatrix = image.ColorMatrix, .AsShotNeutral = image.AsShotNeutral,
                .Make = image.Make, .Model = image.Model, .BaselineExposure = image.BaselineExposure,
                .CameraBaseOffset = image.CameraBaseOffset, .SourceLevelEv = image.SourceLevelEv,
                .CameraName = image.CameraName, .MetadataSourcePath = image.MetadataSourcePath,
                .Shading = image.Shading?.Cropped(rect.Left, rect.Top)}
        End Function

        ''' <summary>Ein Ausschnitt aus der Mitte eines Kamera-RGB samt seinen Angaben; das ganze Bild, wenn
        ''' es kleiner ist.</summary>
        Friend Shared Function CenterCrop(image As LinearDngImage, width As Integer, height As Integer) As LinearDngImage
            If image Is Nothing Then Return Nothing
            Dim w = Math.Min(width, image.Width), h = Math.Min(height, image.Height)
            If w = image.Width AndAlso h = image.Height Then Return image
            Dim left = (image.Width - w) \ 2, top = (image.Height - h) \ 2
            Dim pixels(w * h * 3 - 1) As Single
            For y = 0 To h - 1
                Array.Copy(image.Pixels, ((top + y) * image.Width + left) * 3, pixels, y * w * 3, w * 3)
            Next
            Return New LinearDngImage With {
                .Width = w, .Height = h, .Pixels = pixels,
                .ColorMatrix = image.ColorMatrix, .AsShotNeutral = image.AsShotNeutral,
                .Make = image.Make, .Model = image.Model, .BaselineExposure = image.BaselineExposure,
                .CameraBaseOffset = image.CameraBaseOffset, .SourceLevelEv = image.SourceLevelEv,
                .CameraName = image.CameraName, .MetadataSourcePath = image.MetadataSourcePath,
                .Shading = image.Shading?.Cropped(left, top)}
        End Function

        ''' <summary>Entrauscht eine gelesene Aufnahme mit der Staerke der Reihe. Zurueck der Vermerk
        ''' wie bei "DNG linear" (Verfahren und Staerke), leer, wenn es nicht ging.</summary>
        Public Shared Function Apply(path As String, image As LinearDngImage, strength As Double, cancel As CancellationToken) As String
            If image Is Nothing Then Return ""
            Using MergeRunTrace.Section("Entrauschen")
                Return RawDecodeService.ApplyModelDenoiseToCameraRgb(path, image,
                    New DenoiseModelService.DenoiseRequest With {.Automatic = False, .Strength = strength}, cancel)
            End Using
        End Function

    End Class

End Namespace
