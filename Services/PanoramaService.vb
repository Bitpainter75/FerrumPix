Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Warum keine Datei entstand. Die Oberflaeche macht daraus ihren Text.</summary>
    Public Enum PanoramaRunFailure
        None = 0
        ''' <summary>Dateien, die sich nicht verwenden lassen (<see cref="PanoramaOutcome.UnsupportedPaths"/>).</summary>
        UnsupportedSource = 1
        ''' <summary>RAW und fertige Bilder gemischt.</summary>
        MixedKinds = 2
        ''' <summary>RAWs verschiedener Kameras: das Ergebnis haette nur eine Farbmatrix.</summary>
        DifferentCameras = 3
        ''' <summary>Die Lage ging nicht auf (<see cref="PanoramaAlignment.Failure"/>).</summary>
        Alignment = 4
        ''' <summary>Das Bild ging nicht auf (<see cref="PanoramaImage.Failure"/>).</summary>
        Rendering = 5
        ''' <summary>Der freie Arbeitsspeicher reicht nicht, gleich in welchem Abschnitt.</summary>
        NotEnoughMemory = 6
        ''' <summary>Das Schreiben scheiterte.</summary>
        Writing = 7
        ''' <summary>Die gewaehlte Bezugsaufnahme (<see cref="PanoramaRunOptions.ReferencePath"/>) passt zu keiner
        ''' anderen.</summary>
        ReferenceOmitted = 8
    End Enum

    ''' <summary>Die Abschnitte von <see cref="PanoramaService.Run"/>, fuer den Fortschritt.</summary>
    Public Enum PanoramaRunStage
        ''' <summary>Aufnahmen lesen und ihre Merkmale suchen.</summary>
        Reading = 0
        ''' <summary>Lage bestimmen, Helligkeit und Naht.</summary>
        Aligning = 1
        ''' <summary>Aufnahmen ein zweites Mal lesen und mischen.</summary>
        Blending = 2
        Writing = 3
    End Enum

    Public NotInheritable Class PanoramaRunOptions
        ''' <summary>Projektion, Verzeichnung und Obergrenze der Bildgroesse.</summary>
        Public Property Alignment As New PanoramaOptions()
        ''' <summary>Objektiv, Helligkeit und Streifen. Ist die Objektivkorrektur in den Einstellungen aus, gilt
        ''' das auch hier; ohne eigene Wahl des Objektivs gilt die aus dem Rezept der Bezugsaufnahme.</summary>
        Public Property Rendering As New PanoramaRenderOptions()
        ''' <summary>Das Ergebnis oeffnet auf das groesste ganz gedeckte Rechteck zugeschnitten. Der Zuschnitt steht
        ''' nur im Rezept, die Datei behaelt die ganze Leinwand.</summary>
        Public Property CropToCovered As Boolean = True
        ''' <summary>Die gewaehlte Bezugsaufnahme: ihre Helligkeit und bei RAWs ihr Rezept gelten fuer das Panorama. Leer
        ''' laesst die Automatik gelten (<see cref="PanoramaRenderOptions.ReferenceIndex"/>).</summary>
        Public Property ReferencePath As String = ""
        ''' <summary>Vermerk eines Entrauschens beim Lesen, wie bei HDR und Fokusstapel.</summary>
        Public Property DenoiseNote As String = ""
    End Class

    ''' <summary>Wie ein Lauf ueber Dateien ausging.</summary>
    Public NotInheritable Class PanoramaOutcome
        Public ReadOnly Property Success As Boolean
            Get
                Return Not Cancelled AndAlso Failure = PanoramaRunFailure.None AndAlso TargetPath.Length > 0
            End Get
        End Property
        Public Property Cancelled As Boolean
        Public Property Failure As PanoramaRunFailure = PanoramaRunFailure.None
        Public Property UnsupportedPaths As New List(Of String)()
        ''' <summary>Die Bezugsaufnahme, wenn sich ihre Bearbeitung nicht lesen liess: das Ergebnis beginnt dann
        ''' ohne sie. Sonst leer.</summary>
        Public Property UnreadableReference As String = ""
        ''' <summary>Fertige Bilder: das Ergebnis ist ein TIFF, keine DNG.</summary>
        Public Property IsImageSeries As Boolean
        ''' <summary>Die geschriebene Datei, leer ohne.</summary>
        Public Property TargetPath As String = ""
        Public Property Alignment As PanoramaAlignment
        ''' <summary>Das Bild mit Naht, Faktoren und Zuschnitt; seine Bildpunkte sind nach dem Schreiben frei.</summary>
        Public Property Image As PanoramaImage
        ''' <summary>Masse der Datei, also der ganzen Leinwand.</summary>
        Public Property ResultWidth As Integer
        Public Property ResultHeight As Integer
        ''' <summary>Musste das Ergebnis kleiner werden, als die Aufnahmen hergeben? Dann nennen
        ''' <see cref="FullWidth"/> und <see cref="FullHeight"/> die Masse ohne Obergrenze.</summary>
        Public Property IsReduced As Boolean
        Public Property FullWidth As Long
        Public Property FullHeight As Long
        ''' <summary>Das Rezept, mit dem das Ergebnis oeffnet; Nothing ohne Zuschnitt und ohne uebernommene
        ''' Werte.</summary>
        Public Property StartRecipe As ImageAdjustments
        ''' <summary>Kopfraum der DNG in Blendenstufen.</summary>
        Public Property HeadroomStops As Integer
        ''' <summary>Werte, die in der Datei keinen Platz haben: bei einer DNG die ueber dem groessten Kopfraum,
        ''' bei einem TIFF alle ueber dem Weiss. Gestauchte Lichter liegen nicht mehr darueber.</summary>
        Public Property ClippedSamples As Long
        ''' <summary>TIFF: die Lichter sind weich unter das Weiss gestaucht, weil sonst nennenswert Zeichnung verloren
        ''' ginge.</summary>
        Public Property HighlightsCompressed As Boolean
        ''' <summary>TIFF: Anteil der gedeckten Leinwand (0 bis 1), dessen Zeichnung nach dem Angleich ueber dem Weiss
        ''' liegt, vor dem Stauchen.</summary>
        Public Property HighlightDetailShare As Double
        ''' <summary>TIFF: dasselbe mit den Flaechen, die schon in der Aufnahme ausgefressen waren.</summary>
        Public Property AboveWhiteShare As Double
    End Class

    ''' <summary>
    ''' Der Weg ueber Dateien (Plan PANORAMA.md, Stufe P3): Vorpruefung, Lage, Bild, Datei neben der ersten
    ''' Quelle. RAWs ergeben eine lineare DNG in Kamera-RGB, fertige Bilder ein TIFF mit 16 Bit und dem Profil der
    ''' Bezugsaufnahme, beides ueber dieselben Schreiber wie HDR und Fokusstapel.
    '''
    ''' LICHTER UEBER DEM WEISS entstehen durch Angleich, Vignette und wieder aufgebaute Kanaele. Die DNG traegt sie wie
    ''' beim HDR im Kopfraum (halbe Gleitkommazahl, BaselineExposure hebt die Mitten wieder an); ein TIFF
    ''' hat keinen Kopfraum. Liegt dort nennenswert Zeichnung, staucht <see cref="PanoramaHighlights"/> die
    ''' Lichter unter das Weiss, sonst schneidet das Schreiben sie ab.
    '''
    ''' DAS REZEPT der Bezugsaufnahme gibt bei RAWs Weissabgleich, Tonwerte, Farbe und Kameraprofil her
    ''' (<see cref="AdoptedEntries"/>), mehr nicht: Zuschnitt, Masken und Retusche meinen Stellen einer einzelnen
    ''' Aufnahme. Auch die benannten Gesichter bleiben zurueck, ihre Lage im Ergebnis ist eine andere.
    '''
    ''' Nach Abbruch oder Fehler liegt keine neue Datei da.
    ''' </summary>
    Public NotInheritable Class PanoramaService

        Private Sub New()
        End Sub

        ''' <summary>Der Zusatz am Dateinamen, in jeder Sprache gleich.</summary>
        Public Const FileSuffix As String = "-pano"

        ''' <summary>Was aus dem Rezept der Bezugsaufnahme ins Startrezept geht, als Eintraege aus
        ''' <see cref="AdjustmentEntries"/>; jeder bringt die Fassung seiner Rechnung mit. Alles andere startet wie bei
        ''' einer Datei ohne Rezept.</summary>
        Friend Shared ReadOnly AdoptedEntries As String() = {
            "color.white-balance",
            "light.exposure", "light.brightness", "light.contrast", "light.highlights", "light.midtones",
            "light.shadows", "light.whites", "light.blacks",
            "curve.rgb", "curve.red", "curve.green", "curve.blue", "curve.luminance",
            "color.saturation", "color.vibrance",
            "hsl.red", "hsl.orange", "hsl.yellow", "hsl.green", "hsl.aqua", "hsl.blue", "hsl.purple", "hsl.magenta", "hsl.point-color",
            "color-grading.shadow", "color-grading.midtone", "color-grading.highlight", "color-grading.global",
            "color-grading.balance", "color-grading.blending",
            AdjustmentEntries.CameraProfileKey}

        ''' <summary>Dazu die Kalibrierung. Sie ist auf die Matrizen eingestellt, mit denen die Aufnahme entwickelt wird, und
        ''' geht deshalb nur mit, wenn das Panorama dieselben hat.</summary>
        Friend Shared ReadOnly CalibrationEntries As String() = {
            "calibration.shadow-tint", "calibration.red-hue", "calibration.red-saturation", "calibration.green-hue",
            "calibration.green-saturation", "calibration.blue-hue", "calibration.blue-saturation"}

        ''' <summary>Aus einem Bild mit wenigstens dieser laengeren Seite entsteht die Vorschau, das Doppelte ihrer
        ''' eigenen.</summary>
        Private Const PreviewSourceSide As Integer = 2 * LinearDngWriterService.PreviewLongSide

        ''' <summary>Setzt die Dateien zusammen und schreibt das Ergebnis.</summary>
        ''' <param name="paths">Die Aufnahmen in beliebiger Reihenfolge; die erste bestimmt Ort und Namen.</param>
        ''' <param name="progress">Abschnitt, fertige und alle Schritte darin.</param>
        ''' <param name="targetPath">Fester Zielname statt des naechsten freien neben der ersten Quelle.</param>
        ''' <param name="adoptSources">False schreibt nur die Datei: Stichwoerter und Rezept legt dann erst
        ''' <see cref="AdoptSourceData"/> in den Bestand.</param>
        ''' <param name="loadImage">Ersetzt <see cref="PanoramaFrame.LoadImage"/>, etwa durch entrauschte
        ''' Aufnahmen; wird je Aufnahme zweimal gefragt, mit <paramref name="prepared"/> nur zum Mischen.</param>
        ''' <param name="prepared">Was die Arbeitsflaeche von frueheren Laeufen behaelt: kleine Fassungen und Lage
        ''' kommen daraus, soweit sie noch gelten. Die Datei ist dieselbe wie ohne.</param>
        ''' <param name="isPreview">Gemischt wird aus den verkleinerten Kopien in <paramref name="prepared"/>, statt die
        ''' Aufnahmen ein zweites Mal zu lesen; Masse und Lage zaehlen dann in ihren Punkten.</param>
        Public Shared Function Run(paths As IReadOnlyList(Of String), Optional options As PanoramaRunOptions = Nothing,
                                   Optional progress As Action(Of PanoramaRunStage, Integer, Integer) = Nothing,
                                   Optional cancellation As CancellationToken = Nothing,
                                   Optional targetPath As String = Nothing,
                                   Optional adoptSources As Boolean = True,
                                   Optional loadImage As Func(Of String, LinearDngImage) = Nothing,
                                   Optional prepared As PanoramaPreparedSeries = Nothing,
                                   Optional isPreview As Boolean = False) As PanoramaOutcome
            If isPreview AndAlso prepared Is Nothing Then Throw New ArgumentNullException(NameOf(prepared))
            If options Is Nothing Then options = New PanoramaRunOptions()
            Dim outcome As New PanoramaOutcome()
            Dim started = Diagnostics.Stopwatch.StartNew()
            Try
                RunCore(outcome, paths, options, progress, cancellation, targetPath, adoptSources, loadImage, prepared, isPreview)
            Catch ex As OperationCanceledException
                outcome.Cancelled = True
            Catch ex As Exception When PanoramaMemory.IsShortageOrNoBitmap(ex)
                DiagnosticLogService.LogException("Panorama", ex)
                outcome.Failure = PanoramaRunFailure.NotEnoughMemory
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama", ex)
                outcome.Failure = If(outcome.Alignment Is Nothing, PanoramaRunFailure.Alignment,
                                     If(outcome.Image Is Nothing, PanoramaRunFailure.Rendering, PanoramaRunFailure.Writing))
            Finally
                ' Auch bei einem Fehler: der Aufrufer behaelt den Ausgang, nicht ein Gigabyte.
                If outcome.Image?.Image IsNot Nothing Then outcome.Image.Image.Pixels = Nothing
            End Try
            If Not outcome.Success Then outcome.TargetPath = ""
            DiagnosticLogService.LogAlways("Panorama",
                $"{paths?.Count} Aufnahmen, Datei {Path.GetFileName(outcome.TargetPath)}, abgebrochen {outcome.Cancelled}, Fehler {outcome.Failure}, " &
                $"Lage {outcome.Alignment?.Failure}, {outcome.ResultWidth} x {outcome.ResultHeight}, verkleinert {outcome.IsReduced}, " &
                $"Kopfraum {outcome.HeadroomStops}, geschnitten {outcome.ClippedSamples}, gestaucht {outcome.HighlightsCompressed}, {started.Elapsed.TotalSeconds:0.0} s")
            Return outcome
        End Function

        Private Shared Sub RunCore(outcome As PanoramaOutcome, paths As IReadOnlyList(Of String), options As PanoramaRunOptions,
                                   progress As Action(Of PanoramaRunStage, Integer, Integer), cancellation As CancellationToken,
                                   targetPath As String, adoptSources As Boolean, loadImage As Func(Of String, LinearDngImage),
                                   prepared As PanoramaPreparedSeries, isPreview As Boolean)
            outcome.Failure = CheckSources(outcome, paths)
            If outcome.Failure <> PanoramaRunFailure.None Then Return
            cancellation.ThrowIfCancellationRequested()

            prepared?.DropOutdated()
            If isPreview Then
                loadImage = AddressOf prepared.SmallCopy
                ' Blieben bei knappem Speicher nur die Kopien, bestimmt die Vorschau ihre Lage aus ihnen.
                If Not prepared.CanPrepare(paths) Then
                    If Not prepared.HaveSameFullSize(paths) Then
                        outcome.Alignment = New PanoramaAlignment With {.Failure = PanoramaFailure.DifferentSizes}
                        outcome.Failure = PanoramaRunFailure.Alignment
                        Return
                    End If
                    prepared = Nothing
                End If
            End If
            Dim alignment = PanoramaAlignmentService.SolveFiles(paths, options.Alignment, Nothing, cancellation, loadImage,
                Sub(done, total) progress?.Invoke(PanoramaRunStage.Reading, done, total), prepared, forSmallCopies:=isPreview AndAlso prepared IsNot Nothing)
            outcome.Alignment = alignment
            If Not alignment.Success Then
                outcome.Failure = If(alignment.Failure = PanoramaFailure.NotEnoughMemory, PanoramaRunFailure.NotEnoughMemory, PanoramaRunFailure.Alignment)
                Return
            End If
            outcome.IsReduced = alignment.Projection.IsReduced
            outcome.FullWidth = alignment.Projection.FullWidth
            outcome.FullHeight = alignment.Projection.FullHeight

            Dim chosen = If(String.IsNullOrEmpty(options.ReferencePath), -1, paths.ToList().IndexOf(options.ReferencePath))
            If Not String.IsNullOrEmpty(options.ReferencePath) AndAlso Not alignment.Group.Contains(chosen) Then
                outcome.Failure = PanoramaRunFailure.ReferenceOmitted
                Return
            End If
            Dim referencePath = paths(If(chosen >= 0, chosen, PanoramaRenderService.ReferenceIndexOf(alignment)))
            ' Bei fertigen Bildern geht aus dem Rezept nichts ein (StartRecipeFor).
            Dim recipe As ImageAdjustments = Nothing
            If RawSidecarService.ReadRecipeBeside(referencePath, recipe) = RawSidecarService.SidecarReadResult.Unreadable AndAlso Not outcome.IsImageSeries Then outcome.UnreadableReference = referencePath
            Dim loadPlace As Func(Of Integer, LinearDngImage) = Nothing
            If loadImage IsNot Nothing Then loadPlace = Function(index) loadImage(paths(index))
            Dim rendered = PanoramaRenderService.Render(alignment, RenderOptionsFor(options.Rendering, recipe, chosen), Nothing, cancellation, loadPlace,
                Sub(stage, done, total)
                    If stage = PanoramaRenderStage.Seams Then progress?.Invoke(PanoramaRunStage.Aligning, done, total)
                    If stage = PanoramaRenderStage.Blending Then progress?.Invoke(PanoramaRunStage.Blending, done, total)
                End Sub)
            outcome.Image = rendered
            If Not rendered.Success Then
                outcome.Failure = If(rendered.Failure = PanoramaRenderFailure.NotEnoughMemory, PanoramaRunFailure.NotEnoughMemory, PanoramaRunFailure.Rendering)
                Return
            End If
            outcome.ResultWidth = rendered.Image.Width
            outcome.ResultHeight = rendered.Image.Height
            ' Das Schreiben braucht selbst mehrere Gigabyte; die Reste des Mischens vorher freigeben.
            GC.Collect()

            progress?.Invoke(PanoramaRunStage.Writing, 0, 1)
            Dim used = alignment.Group.Select(Function(i) paths(i)).ToList()
            Dim target = If(String.IsNullOrWhiteSpace(targetPath),
                            HdrMergeService.TargetPathFor(paths(0), FileSuffix, If(outcome.IsImageSeries, FocusStackImageInput.ResultExtension, ".dng")),
                            targetPath)
            Dim existedBefore = File.Exists(target)
            Dim crop = If(options.CropToCovered, rendered.Crop, Nothing)
            Dim written = If(outcome.IsImageSeries, WriteTiff(outcome, target, referencePath, cancellation),
                             WriteDng(outcome, target, paths, used, options, recipe, cancellation))
            If cancellation.IsCancellationRequested Then
                ' Der Abbruch kann noch kommen, waehrend die fertige Datei ihren Namen erhaelt.
                If written AndAlso Not existedBefore Then DeleteQuietly(target)
                cancellation.ThrowIfCancellationRequested()
            End If
            If Not written Then
                outcome.Failure = PanoramaRunFailure.Writing
                Return
            End If
            outcome.TargetPath = target
            outcome.StartRecipe = StartRecipeFor(target, recipe, crop, outcome.ResultWidth, outcome.ResultHeight)
            If adoptSources Then AdoptSourceData(target, used, outcome.StartRecipe)
            progress?.Invoke(PanoramaRunStage.Writing, 1, 1)
        End Sub

        ''' <summary>Prueft die Quellen, ohne sie zu entwickeln. Ob ihre Masse passen und sie sich ueberlappen,
        ''' sagt erst die Lage; hoch und quer gemischt ist erlaubt.</summary>
        Private Shared Function CheckSources(outcome As PanoramaOutcome, paths As IReadOnlyList(Of String)) As PanoramaRunFailure
            Dim check = HdrMergeService.CheckSources(paths, keepOrder:=True, allowImages:=True)
            outcome.IsImageSeries = check.IsImageSeries
            outcome.UnsupportedPaths = check.Unsupported
            If check.Unsupported.Count > 0 Then Return PanoramaRunFailure.UnsupportedSource
            If check.MixedKinds Then Return PanoramaRunFailure.MixedKinds
            If check.Sources.Count > 0 AndAlso Not check.SameCamera Then Return PanoramaRunFailure.DifferentCameras
            If check.Sources.Count > 0 Then PanoramaMemory.RequireForReading(check.Sources(0).Width, check.Sources(0).Height)
            Return PanoramaRunFailure.None
        End Function

        ''' <summary>Die Angaben des Aufrufers, ergaenzt um die Wahl des Objektivs aus dem Rezept der Bezugsaufnahme. Was
        ''' sie offen laesst, entscheidet die Einstellung, wie im Editor (LensDataService.Filtere).</summary>
        Private Shared Function RenderOptionsFor(asked As PanoramaRenderOptions, recipe As ImageAdjustments, chosen As Integer) As PanoramaRenderOptions
            Dim choice = asked.LensChoice
            If choice Is Nothing AndAlso recipe IsNot Nothing Then choice = ImageProcessor.LensChoiceForMerge(recipe)
            Return New PanoramaRenderOptions With {
                .LensCorrection = asked.LensCorrection,
                .LensChoice = choice, .MatchBrightness = asked.MatchBrightness, .Strips = asked.Strips,
                .ReferenceIndex = If(chosen >= 0, chosen, asked.ReferenceIndex)}
        End Function

        Private Shared Function WriteTiff(outcome As PanoramaOutcome, target As String, referencePath As String, cancellation As CancellationToken) As Boolean
            Dim image = outcome.Image.Image
            Dim highlights = PanoramaHighlights.Measure(outcome.Alignment, outcome.Image, cancellation)
            outcome.HighlightDetailShare = highlights.DetailShare
            outcome.AboveWhiteShare = highlights.AboveShare
            outcome.HighlightsCompressed = highlights.NeedsCompression
            If outcome.HighlightsCompressed Then highlights.Compress(image, cancellation)
            outcome.ClippedSamples = CountAbove(image, 1.0F)
            PanoramaMemory.RequireForTiff(image.Width, image.Height)
            Return FocusStackImageInput.WriteResult(target, image, referencePath, cancellation)
        End Function

        Private Shared Function WriteDng(outcome As PanoramaOutcome, target As String, paths As IReadOnlyList(Of String), used As IReadOnlyList(Of String),
                                         options As PanoramaRunOptions, recipe As ImageAdjustments, cancellation As CancellationToken) As Boolean
            Dim image = outcome.Image.Image
            image.Keywords = HdrMergeService.SourceKeywords(used)
            image.Denoise = If(options.DenoiseNote, "")
            image.Recipe = ProvenanceText(paths, outcome)
            outcome.HeadroomStops = LinearDngWriterService.HeadroomStopsFor(image)
            If outcome.HeadroomStops = LinearDngWriterService.MaxHeadroomStops Then outcome.ClippedSamples = CountAbove(image, CSng(1 << outcome.HeadroomStops))
            cancellation.ThrowIfCancellationRequested()
            Dim preview = RenderPreview(image, recipe, outcome.HeadroomStops, cancellation)
            cancellation.ThrowIfCancellationRequested()
            Return LinearDngWriterService.Write(target, image, LinearDngWriterService.HdrSampleFormat, outcome.HeadroomStops, cancellation, preview)
        End Function

        ''' <summary>Die eingebettete Vorschau: die ganze Flaeche, sonst so entwickelt, wie die Datei oeffnet. Der Weg von
        ''' <see cref="LinearDngWriterService.WriteWithPreview"/>, aber ueber eine verkleinerte DNG im
        ''' Zwischenordner: die ganze zu entwickeln braucht bei 100 MP rund zwei Gigabyte mehr als das Mischen.
        ''' Nothing, wenn sie nicht gelingt; dann entsteht die Datei ohne.</summary>
        Private Shared Function RenderPreview(image As LinearDngImage, recipe As ImageAdjustments, headroomStops As Integer,
                                              cancellation As CancellationToken) As LinearDngPreview
            Dim probe = Path.Combine(Path.GetTempPath(), "ferrumpix-pano-" & Guid.NewGuid().ToString("N") & ".dng")
            Try
                If LinearDngWriterService.Write(probe, Shrunk(image, cancellation), LinearDngWriterService.HdrSampleFormat, headroomStops, cancellation) Then
                    Return LinearDngWriterService.RenderPreview(probe, StartRecipeFor(probe, recipe, Nothing, image.Width, image.Height))
                End If
            Catch ex As Exception When TypeOf ex IsNot OperationCanceledException
                DiagnosticLogService.LogException("Panorama.Preview", ex)
            Finally
                DeleteQuietly(probe)
            End Try
            Return Nothing
        End Function

        ''' <summary>Das Bild als Mittel ganzer Bloecke, die laengere Seite zwischen <see cref="PreviewSourceSide"/> und dem
        ''' Doppelten; ein angeschnittener Block am Rand faellt weg.</summary>
        Private Shared Function Shrunk(image As LinearDngImage, cancellation As CancellationToken) As LinearDngImage
            Dim block = Math.Max(1, Math.Max(image.Width, image.Height) \ PreviewSourceSide)
            block = Math.Min(block, Math.Min(image.Width, image.Height))
            If block = 1 Then Return image
            Dim result = image.WithoutPixels()
            result.Width = image.Width \ block
            result.Height = image.Height \ block
            Dim source = image.Pixels, values(result.Width * result.Height * 3 - 1) As Single
            Parallel.For(0, result.Height, New ParallelOptions With {.CancellationToken = cancellation},
                Sub(y)
                    For x = 0 To result.Width - 1
                        For c = 0 To 2
                            Dim sum = 0.0F
                            For dy = 0 To block - 1
                                Dim o = ((y * block + dy) * image.Width + x * block) * 3 + c
                                For dx = 0 To block - 1
                                    sum += source(o + dx * 3)
                                Next
                            Next
                            values((y * result.Width + x) * 3 + c) = sum / (block * block)
                        Next
                    Next
                End Sub)
            result.Pixels = values
            Return result
        End Function

        Private Shared Function CountAbove(image As LinearDngImage, limit As Single) As Long
            Return image.Pixels.AsParallel().LongCount(Function(v) v > limit)
        End Function

        ''' <summary>Die Startwerte mit dem Aussehen der Bezugsaufnahme (nur RAW) und dem Zuschnitt; Nothing, wenn beides
        ''' nichts aendert, dann oeffnet die Datei wie jede ohne Rezept.</summary>
        ''' <param name="recipe">Das Rezept der Bezugsaufnahme oder Nothing.</param>
        Private Shared Function StartRecipeFor(resultPath As String, recipe As ImageAdjustments, crop As SKRectI?, width As Integer, height As Integer) As ImageAdjustments
            Dim cropped = crop.HasValue AndAlso Not MergeCommonCrop.IsFull(crop.Value, width, height)
            If Not RawPreviewService.IsCameraRaw(resultPath) Then
                Return If(cropped, MergeCommonCrop.WithCrop(Nothing, Function() New ImageAdjustments(), crop.Value, width, height), Nothing)
            End If
            If Not cropped AndAlso recipe Is Nothing Then Return Nothing
            Dim start = ImageAdjustments.ForUneditedRaw(resultPath)
            Dim adopted = AdoptLook(start, recipe, resultPath)
            If Not cropped Then Return If(adopted, start, Nothing)
            Return MergeCommonCrop.WithCrop(start, Function() start, crop.Value, width, height,
                                            RawDecodeService.SensorEdgeCropFor(resultPath, ImageProcessor.LensChoiceFrom(start)))
        End Function

        ''' <summary>Setzt die Werte aus <see cref="AdoptedEntries"/> in das Startrezept; True, wenn sich etwas aendert. Ein
        ''' Filmnegativ gibt nichts her: seine Werte gelten dem umgekehrten Bild, und die Umkehr geht nicht mit.</summary>
        Friend Shared Function AdoptLook(start As ImageAdjustments, recipe As ImageAdjustments, resultPath As String) As Boolean
            If recipe Is Nothing OrElse recipe.NegativeEnabled Then Return False
            Dim before = start.Clone()
            ' Das Profil, das die Aufnahme selbst traegt (DNG), steht nicht in der Datei des Panoramas: dann der Standard,
            ' ebenso, wenn das Rezept keines nennt. Eine Vorgabe des Nutzers fuer die Kamera galt der Aufnahme nicht.
            Dim fromFile = CameraProfileLibrary.IsFileProfileKey(recipe.CameraProfile)
            start.ApplyTransferredCameraProfileFrom(If(fromFile OrElse Not recipe.CameraProfileKnown,
                                                       New ImageAdjustments With {.CameraProfile = ""}, recipe), resultPath)
            AdjustmentEntries.Apply(start, recipe, If(fromFile, AdoptedEntries, AdoptedEntries.Concat(CalibrationEntries)).
                                                       Select(Function(key) AdjustmentEntries.Find(key)))
            If Not CaptureWhiteBalanceService.IsWhiteBalanceUntouched(recipe) Then
                ' Die Zahlen gelten nur in ihrem Modell. Das Aufnahmeweiss dazu gilt fuer die Matrizen, mit denen
                ' entwickelt wird, also nur mit demselben Kameraprofil oder auf beiden Seiten ohne.
                start.WhiteBalanceMode = recipe.WhiteBalanceMode
                start.WhiteBalanceModel = recipe.WhiteBalanceModel
                If If(String.IsNullOrEmpty(recipe.CameraProfile), String.IsNullOrEmpty(start.CameraProfile),
                      Not String.IsNullOrEmpty(start.CameraProfile) AndAlso String.Equals(recipe.CameraProfileDigest, start.CameraProfileDigest, StringComparison.OrdinalIgnoreCase)) Then
                    start.WhiteBalanceAnchorX = recipe.WhiteBalanceAnchorX
                    start.WhiteBalanceAnchorY = recipe.WhiteBalanceAnchorY
                    start.WhiteBalanceCamera = recipe.WhiteBalanceCamera
                    start.WhiteBalanceBakedGains = recipe.WhiteBalanceBakedGains
                End If
            End If
            Return start.IsEditedComparedTo(before)
        End Function

        ''' <summary>Legt das Ergebnis in den Bestand: Stichwoerter aller Aufnahmen in den Katalog, das Startrezept neben die
        ''' Datei.</summary>
        Public Shared Sub AdoptSourceData(target As String, paths As IReadOnlyList(Of String), start As ImageAdjustments)
            Try
                Dim keywords = HdrMergeService.SourceKeywords(paths)
                If keywords.Count > 0 Then KeywordImportService.Import(target, keywords)
                If start IsNot Nothing Then RawSidecarService.TryWrite(target, start, developedThumbnail:=MergeCommonCrop.TileFlagFor(start), requireAbsent:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.AdoptSourceData", ex)
            End Try
        End Sub

        Private Shared Sub DeleteQuietly(path As String)
            Try
                If File.Exists(path) Then File.Delete(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.Delete", ex)
            End Try
        End Sub

        ''' <summary>Das Herkunftsfeld als JSON: Projektion, gemeinsame Kamera und je Quelle Name, Groesse,
        ''' Schnellsumme, Drehung und Faktor. Eine ausgelassene Aufnahme steht ohne Drehung darin.</summary>
        Private Shared Function ProvenanceText(paths As IReadOnlyList(Of String), outcome As PanoramaOutcome) As String
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Dim alignment = outcome.Alignment, projection = alignment.Projection
            Using buffer As New MemoryStream()
                Using json As New Text.Json.Utf8JsonWriter(buffer)
                    json.WriteStartObject()
                    json.WriteString("kind", "pano")
                    json.WriteNumber("version", 1)
                    json.WriteNumber("reference", outcome.Image.ReferenceIndex)
                    json.WriteString("projection", projection.Kind.ToString().ToLowerInvariant())
                    json.WriteNumber("scale", Math.Round(projection.RelativeScale, 6))
                    json.WriteBoolean("fullCircle", alignment.IsFullCircle)
                    json.WriteNumber("focalLength", Math.Round(alignment.FocalLength, 3))
                    json.WriteNumber("k1", Math.Round(alignment.K1, 8))
                    json.WriteStartArray("sources")
                    For i = 0 To paths.Count - 1
                        json.WriteStartObject()
                        json.WriteString("name", Path.GetFileName(paths(i)))
                        Dim length = 0L
                        Try
                            length = New FileInfo(paths(i)).Length
                        Catch
                        End Try
                        json.WriteNumber("size", length)
                        json.WriteString("quickSum", HdrMergeService.QuickSum(paths(i)))
                        If alignment.Cameras(i) IsNot Nothing AndAlso outcome.Image.Gains(i) IsNot Nothing Then
                            json.WriteString("rotation", String.Join(" ", alignment.Cameras(i).Rotation.Select(Function(v) v.ToString("R", inv))))
                            json.WriteNumber("factor", Math.Round(outcome.Image.Gains(i)(1), 6))
                        End If
                        json.WriteEndObject()
                    Next
                    json.WriteEndArray()
                    json.WriteEndObject()
                End Using
                Return Text.Encoding.UTF8.GetString(buffer.ToArray())
            End Using
        End Function

    End Class

End Namespace
