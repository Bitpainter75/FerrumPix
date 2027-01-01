Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Was die Vorpruefung ueber eine Quelle weiss, ohne sie zu entwickeln.</summary>
    Public NotInheritable Class HdrSourceInfo
        Public Property Path As String = ""
        Public Property Make As String = ""
        Public Property Model As String = ""
        Public Property Width As Integer
        Public Property Height As Integer
        Public Property ExposureSeconds As Double
        Public Property Aperture As Double
        Public Property Iso As Double
        ''' <summary>Eine RAW, die sich als lineares Kamera-RGB lesen laesst (keine eigene lineare DNG,
        ''' kein lineares Licht, LibRaw kennt sie).</summary>
        Public Property Supported As Boolean
        ''' <summary>Ein fertiges Bild (TIFF, JPEG, PNG) statt einer RAW; nur beim Fokusstapel
        ''' (<see cref="FocusStackImageInput"/>).</summary>
        Public Property IsImage As Boolean
        ''' <summary>Die von der Kamera vermerkte Drehung (LibRaws Flip), -1 wenn unbekannt.</summary>
        Public Property Flip As Integer = -1
        ''' <summary>Was die Aufnahmedaten ueber die Brennweite sagen; nur beim Panorama, sonst Nothing.</summary>
        Public Property FocalData As PanoramaFrameMetadata
    End Class

    ''' <summary>Das Ergebnis der Vorpruefung (<see cref="HdrMergeService.CheckSources"/>).</summary>
    Public NotInheritable Class HdrMergeCheck
        ''' <summary>Die Quellen in der Reihenfolge der Belichtung, die dunkelste zuerst.</summary>
        Public Property Sources As New List(Of HdrSourceInfo)()
        Public Property SameCamera As Boolean
        Public Property SameSize As Boolean
        ''' <summary>Alle Aufnahmen tragen dieselbe Drehung. Bei senkrecht gehaltener Kamera springt der
        ''' Lagesensor manchmal mitten in der Reihe um; gedreht gelesen passten die Bilder nicht aufeinander.</summary>
        Public Property SameRotation As Boolean = True
        ''' <summary>Die Quellen, die sich nicht zusammenfuegen lassen.</summary>
        Public Property Unsupported As New List(Of String)()
        ''' <summary>Geschaetzter Bedarf an Arbeitsspeicher in Byte.</summary>
        Public Property RequiredBytes As Long
        ''' <summary>Freier Arbeitsspeicher jetzt, 0 wenn unbekannt.</summary>
        Public Property AvailableBytes As Long
        ''' <summary>Index der mittleren Stufe in <see cref="Sources"/>.</summary>
        Public Property DefaultReference As Integer

        ''' <summary>Laesst sich zusammenfuegen (Speicher ist nur ein Hinweis).</summary>
        Public ReadOnly Property CanMerge As Boolean
            Get
                Return Sources.Count >= 2 AndAlso Unsupported.Count = 0 AndAlso SameCamera AndAlso SameSize AndAlso SameRotation AndAlso Not MixedKinds
            End Get
        End Property

        ''' <summary>RAW und fertige Bilder gemischt: das laesst sich nicht stapeln, es gibt keinen
        ''' gemeinsamen Arbeitsraum.</summary>
        Public Property MixedKinds As Boolean

        ''' <summary>Alle Aufnahmen sind fertige Bilder (TIFF, JPEG, PNG): das Ergebnis wird ein TIFF.</summary>
        Public ReadOnly Property IsImageSeries As Boolean
            Get
                Return Sources.Count > 0 AndAlso Sources.All(Function(s) s.IsImage)
            End Get
        End Property

        ''' <summary>Reicht der freie Speicher nach der Schaetzung nicht?</summary>
        Public ReadOnly Property MemoryTight As Boolean
            Get
                Return AvailableBytes > 0 AndAlso RequiredBytes > AvailableBytes
            End Get
        End Property

        ''' <summary>Blenden zwischen der dunkelsten und der hellsten Aufnahme (<see cref="HdrAutoStart"/>); 0 ohne
        ''' Zeiten.</summary>
        Public Function StopsAcrossSeries() As Double
            Dim frames = Sources.Select(Function(s) New HdrMergeFrame With {.ExposureSeconds = s.ExposureSeconds, .Aperture = s.Aperture, .Iso = s.Iso}).ToList()
            Dim values = frames.Select(Function(f) HdrMergeService.RelativeExposure(f, frames)).ToList()
            If values.Count = 0 OrElse values.Any(Function(v) Not (v > 0)) Then Return 0.0
            Return Math.Log(values.Max() / values.Min(), 2.0)
        End Function

        ''' <summary>Blenden zwischen der Aufnahme <paramref name="reference"/> und der dunkelsten
        ''' (wie viel Licht ueber dem Weiss der Bezugsaufnahme die Reihe traegt); NaN ohne Zeiten.</summary>
        Public Function StopsAboveReference(reference As Integer) As Double
            If reference < 0 OrElse reference >= Sources.Count Then Return Double.NaN
            Dim frames = Sources.Select(Function(s) New HdrMergeFrame With {.ExposureSeconds = s.ExposureSeconds, .Aperture = s.Aperture, .Iso = s.Iso}).ToList()
            Dim values = frames.Select(Function(f) HdrMergeService.RelativeExposure(f, frames)).ToList()
            If values.Any(Function(v) Not (v > 0)) Then Return Double.NaN
            Return Math.Log(values(reference) / values.Min(), 2.0)
        End Function
    End Class

    ''' <summary>Wie ein Lauf ausging.</summary>
    Public NotInheritable Class HdrMergeOutcome
        Public Property Success As Boolean
        Public Property Cancelled As Boolean
        ''' <summary>Gescheitert, weil der Arbeitsspeicher nicht reichte (keine unlesbare Datei).</summary>
        Public Property NotEnoughMemory As Boolean
        ''' <summary>Gescheitert an dieser Aufnahme (nicht lesbar oder andere Masse), sonst Nothing.</summary>
        Public Property FrameProblem As MergeFrameProblem
        ''' <summary>Gescheitert an der Vorpruefung: ihr Ergebnis, sonst Nothing.</summary>
        Public Property FailedCheck As HdrMergeCheck
        ''' <summary>Die geschriebene Datei, leer ohne.</summary>
        Public Property TargetPath As String = ""
        Public Property Result As HdrMergeResult
        ''' <summary>Werte ueber dem groessten Kopfraum, die abgeschnitten wurden.</summary>
        Public Property ClippedSamples As Long
        Public Property HeadroomStops As Integer
        ''' <summary>Das Rezept, mit dem das Ergebnis beginnt (<see cref="HdrMergeService.StartRecipeFrom"/>),
        ''' Nothing ohne Rezept der Bezugsaufnahme. Die Arbeitsflaeche braucht es fuer ihre Vorschau und
        ''' beim spaeteren Speichern.</summary>
        Public Property StartRecipe As ImageAdjustments
        ''' <summary>Breite und Hoehe des Ergebnisses. Eigene Werte und nicht die der Bezugsaufnahme:
        ''' ein spaeteres Panorama hat eine eigene Flaeche.</summary>
        Public Property ResultWidth As Integer
        Public Property ResultHeight As Integer
        ''' <summary>Fruehere Ergebnisse als Pinselquelle, die nicht passten (MergeResultLayers).</summary>
        Public Property SkippedResultLayers As New List(Of String)()
        ''' <summary>Das Ergebnis aus fertigen Bildern, verkleinert fuer die Anzeige
        ''' (<see cref="HdrMergeOptions.DisplayLongSide"/>), damit die Datei dafuer nicht zurueckgelesen wird;
        ''' Nothing, wenn der Speicher dafuer knapp war. Besitz beim Aufrufer.</summary>
        Public Property DisplaySource As SkiaSharp.SKBitmap
        ''' <summary>Fruehere Ergebnisse als Pinselquelle, deren Datei fehlte oder nicht lesbar war (ein Fehler).</summary>
        Public Property UnreadableResultLayers As New List(Of String)()
        ''' <summary>Die Bezugsaufnahme, wenn sich ihre Bearbeitung nicht lesen liess: das Ergebnis beginnt dann
        ''' ohne sie. Sonst leer.</summary>
        Public Property UnreadableReference As String = ""
    End Class

    ' Der Weg ueber Dateien: Vorpruefung, Zielname, Lauf samt Objektivkorrektur, Herkunftsfeld und
    ' Schreiben, danach Stichwoerter, Personen und Rezept fuer das neue Bild.
    Partial Public NotInheritable Class HdrMergeService

        ''' <summary>Der Zusatz am Dateinamen, in jeder Sprache gleich.</summary>
        Public Const FileSuffix As String = "-HDR"

        ''' <summary>Prueft die Quellen, ohne sie zu entwickeln: Kamera, Masse, Belichtung, Bedarf an
        ''' Speicher. Die Quellen kommen nach der Belichtung geordnet zurueck (dunkelste zuerst), die
        ''' Vorgabe der Bezugsaufnahme ist die mittlere Stufe.</summary>
        ''' <param name="keepOrder">Die Reihenfolge der Eingabe behalten (Fokusstapel: die Reihenfolge der
        ''' Schaerfeebenen), statt nach der Belichtung zu ordnen.</param>
        ''' <param name="pixelBytes">Bedarf je Punkt fuer die Schaetzung, ab Werk der des HDR.</param>
        ''' <param name="allowImages">Auch fertige Bilder (TIFF mit Ganzzahlen, JPEG, PNG) annehmen: der
        ''' Fokusstapel im Farbraum der Bilder, HDR als Belichtungsverschmelzung. Gemischt mit RAW nie.</param>
        ''' <param name="throwWithoutMemory">Fehlender Speicher beim Lesen eines fertigen Bildes wird zur
        ''' OutOfMemoryException, statt das Bild als nicht lesbar zu melden.</param>
        Public Shared Function CheckSources(paths As IEnumerable(Of String), Optional keepOrder As Boolean = False,
                                            Optional pixelBytes As Long = BytesPerPixel,
                                            Optional allowImages As Boolean = False,
                                            Optional throwWithoutMemory As Boolean = False) As HdrMergeCheck
            Dim result As New HdrMergeCheck()
            For Each path In If(paths, Enumerable.Empty(Of String)()).Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal)
                Dim info As New HdrSourceInfo With {.Path = path}
                If allowImages AndAlso FocusStackImageInput.IsStackImage(path) Then
                    ' Fertiges Bild: die Groesse und, fuer Reihenfolge und Faktor der Belichtungsverschmelzung,
                    ' Zeit, Blende und ISO aus dem EXIF (fehlen sie, bleibt die Reihenfolge der Auswahl).
                    Dim size = FocusStackImageInput.ReadSize(path, throwWithoutMemory)
                    info.IsImage = True
                    info.Width = size.Width
                    info.Height = size.Height
                    If Not keepOrder Then
                        Dim shot = MergeSeriesShot.Read(path)
                        info.ExposureSeconds = shot.ExposureSeconds
                        info.Aperture = shot.Aperture
                        info.Iso = shot.Iso
                    End If
                    info.Supported = size.Width > 0 AndAlso size.Height > 0
                    If Not info.Supported Then result.Unsupported.Add(path)
                    result.Sources.Add(info)
                    Continue For
                End If
                Dim supported = File.Exists(path) AndAlso RawPreviewService.IsCameraRaw(path) AndAlso
                                Not RawDecodeService.IsLinearLightSource(path) AndAlso
                                Not IsOwnLinearDng(path)
                Dim meta = If(supported, RawDecodeService.ReadFileMetadata(path), Nothing)
                If meta IsNot Nothing Then
                    info.Make = If(meta.Make, "").Trim()
                    info.Model = If(meta.Model, "").Trim()
                    info.Width = meta.Width
                    info.Height = meta.Height
                    info.Flip = meta.Flip
                    info.ExposureSeconds = meta.ShutterSeconds
                    info.Aperture = meta.Aperture
                    info.Iso = meta.Iso
                End If
                info.Supported = meta IsNot Nothing AndAlso info.Width > 0 AndAlso info.Height > 0
                If Not info.Supported Then result.Unsupported.Add(path)
                result.Sources.Add(info)
            Next
            ' Dunkelste zuerst; ohne Zeiten bleibt die Reihenfolge der Auswahl.
            Dim frames = result.Sources.Select(Function(s) New HdrMergeFrame With {.ExposureSeconds = s.ExposureSeconds, .Aperture = s.Aperture, .Iso = s.Iso}).ToList()
            Dim exposures = frames.Select(Function(f) RelativeExposure(f, frames)).ToList()
            If Not keepOrder AndAlso exposures.All(Function(e) e > 0) Then
                Dim ordered = result.Sources.Select(Function(s, i) (Source:=s, Exposure:=exposures(i), Index:=i)).
                    OrderBy(Function(t) t.Exposure).ThenBy(Function(t) t.Index).Select(Function(t) t.Source).ToList()
                result.Sources.Clear()
                result.Sources.AddRange(ordered)
            End If
            Dim usable = result.Sources.Where(Function(s) s.Supported).ToList()
            result.SameCamera = usable.Count > 0 AndAlso
                usable.All(Function(s) String.Equals(s.Make, usable(0).Make, StringComparison.OrdinalIgnoreCase) AndAlso
                                       String.Equals(s.Model, usable(0).Model, StringComparison.OrdinalIgnoreCase))
            result.SameSize = usable.Count > 0 AndAlso usable.All(Function(s) s.Width = usable(0).Width AndAlso s.Height = usable(0).Height)
            result.SameRotation = usable.Where(Function(s) s.Flip >= 0).Select(Function(s) s.Flip).Distinct().Count() <= 1
            result.MixedKinds = result.Sources.Any(Function(s) s.IsImage) AndAlso result.Sources.Any(Function(s) Not s.IsImage)
            result.DefaultReference = Math.Max(0, (result.Sources.Count - 1) \ 2)
            If usable.Count > 0 Then result.RequiredBytes = CLng(usable(0).Width) * usable(0).Height * pixelBytes
            result.AvailableBytes = AvailableMemoryService.AvailableBytes()
            Return result
        End Function

        Friend Shared Function IsOwnLinearDng(path As String) As Boolean
            If Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return False
            Try
                Return LinearDngWriterService.IsOwnLinearDng(ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False))
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Der Name des Ergebnisses neben der ersten Quelle: Stamm mit <see cref="FileSuffix"/>
        ''' und ".dng"; liegt dort schon eine Datei, mit "_2", "_3" und so weiter.</summary>
        Public Shared Function TargetPathFor(firstSource As String, Optional suffix As String = FileSuffix,
                                             Optional extension As String = ".dng") As String
            Dim folder = If(Path.GetDirectoryName(firstSource), "")
            Dim stem = Path.GetFileNameWithoutExtension(firstSource) & suffix
            Dim candidate = Path.Combine(folder, stem & extension)
            Dim index = 2
            While File.Exists(candidate)
                candidate = Path.Combine(folder, $"{stem}_{index}{extension}")
                index += 1
            End While
            Return candidate
        End Function

        ''' <summary>Fuegt die Dateien zusammen und schreibt das Ergebnis neben die erste Quelle.
        ''' Die Quellen werden nacheinander durch die Schleuse entwickelt (DecodeGate); ein Abbruch oder
        ''' Fehler hinterlaesst keine Datei.</summary>
        ''' <param name="paths">Die Quellen; die erste bestimmt den Ort des Ergebnisses.</param>
        ''' <param name="referencePath">Die Bezugsaufnahme, eine der Quellen.</param>
        ''' <param name="targetPath">Fester Zielname, sonst <see cref="TargetPathFor"/> der ersten Quelle.</param>
        ''' <param name="adoptSources">False schreibt nur die Datei: Stichwoerter, Personen und Rezept
        ''' der Quellen uebernimmt dann erst <see cref="AdoptSourceData"/> beim Speichern. So rechnet die
        ''' Arbeitsflaeche in einen Zwischenordner und legt erst auf "Speichern" etwas in den Bestand.</param>
        Public Shared Function Run(paths As IReadOnlyList(Of String), referencePath As String, options As HdrMergeOptions,
                                   Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                   Optional cancellation As CancellationToken = Nothing,
                                   Optional targetPath As String = Nothing,
                                   Optional adoptSources As Boolean = True,
                                   Optional loadFrame As Func(Of String, LinearDngImage) = Nothing) As HdrMergeOutcome
            Dim outcome As New HdrMergeOutcome()
            If paths Is Nothing OrElse paths.Count < 2 Then Return outcome
            Dim referenceIndex = -1
            For i = 0 To paths.Count - 1
                If String.Equals(paths(i), referencePath, StringComparison.Ordinal) Then referenceIndex = i
            Next
            If referenceIndex < 0 Then Return outcome
            Dim check As HdrMergeCheck
            Try
                check = CheckSources(paths, allowImages:=True, throwWithoutMemory:=True)
            Catch ex As OutOfMemoryException
                DiagnosticLogService.LogException("HdrMerge", ex)
                outcome.NotEnoughMemory = True
                Return outcome
            End Try
            If Not check.CanMerge Then
                outcome.FailedCheck = check
                DiagnosticLogService.LogAlways("HdrMerge", $"Quellen passen nicht: Kamera gleich {check.SameCamera}, Masse gleich {check.SameSize}, Drehung gleich {check.SameRotation}, gemischt {check.MixedKinds}, nicht lesbar {check.Unsupported.Count}")
                Return outcome
            End If
            ' Fertige Bilder (TIFF, JPEG, PNG): Belichtungsverschmelzung, Ergebnis ein TIFF (Fahrplan Punkt 9).
            Dim images = check.IsImageSeries
            If images Then
                If options Is Nothing Then options = New HdrMergeOptions()
                options.ExposureFusion = True
            End If
            Dim infoByPath = check.Sources.ToDictionary(Function(s) s.Path, StringComparer.Ordinal)
            Dim frames = paths.Select(Function(p) New HdrMergeFrame With {
                .Path = p, .ExposureSeconds = infoByPath(p).ExposureSeconds,
                .Aperture = infoByPath(p).Aperture, .Iso = infoByPath(p).Iso,
                .Load = If(loadFrame IsNot Nothing, Function() loadFrame(p),
                           If(images, Function() FocusStackImageInput.LoadValues(p, throwWithoutMemory:=True),
                              Function() RawDecodeService.DecodeCameraRgb(p, throwWithoutMemory:=True, sensorLevels:=True)))}).ToList()
            Dim watch As New MergeFrameWatch(referencePath)
            Dim reads = frames.Select(Function(f) f.Load).ToList()
            Dim ahead As MergeFrameReadAhead = Nothing
            For i = 0 To frames.Count - 1
                Dim index = i
                ' Die Wache liegt aussen: sie sieht eine Aufnahme erst, wenn der Kern sie holt.
                frames(i).Load = watch.Watch(frames(i).Path, Function() If(ahead Is Nothing, reads(index)(), ahead.Load(index)))
            Next
            Dim openAhead As Action(Of IReadOnlyList(Of Integer)) =
                Sub(order)
                    ' Entrauscht ein Modell beim Lesen, rechnet es selbst auf allen Kernen oder der Karte.
                    If Not String.IsNullOrEmpty(options?.DenoiseNote) Then Return
                    Dim extra = If(images, MergeFrameReadAhead.ExtraBytesPerPixel, MergeFrameReadAhead.ExtraRawBytesPerPixel)
                    Dim runBytes = If(images, ExposureFusion.BytesPerPixel, BytesPerPixel)
                    ahead = New MergeFrameReadAhead(order, check.Sources(0).Width, check.Sources(0).Height, runBytes + extra, Function(index) reads(index)())
                End Sub
            Dim started = Diagnostics.Stopwatch.StartNew()
            Try
                Dim result As HdrMergeResult
                Try
                    result = MergeCore(frames, referenceIndex, options, progress, cancellation, openAhead)
                Finally
                    ahead?.Dispose()
                End Try
                If result Is Nothing Then
                    outcome.FrameProblem = watch.Problem()
                    DiagnosticLogService.LogAlways("HdrMerge", $"Zusammenfuegen fehlgeschlagen: {Path.GetFileName(outcome.FrameProblem?.Path)} {outcome.FrameProblem?.Kind}")
                    Return outcome
                End If
                outcome.Result = result
                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Writing, paths.Count, paths.Count)
                Dim image = result.Image
                If images Then
                    If options.ResultLayers IsNot Nothing Then outcome.SkippedResultLayers = MergeResultLayers.Apply(image, options.ResultLayers, cancellation, result.OriginMap, outcome.UnreadableResultLayers)
                    ' TIFF mit 16 Bit, Profil und Aufnahmedaten der Bezugsaufnahme, wie der Fokusstapel aus
                    ' fertigen Bildern; ohne Objektivkorrektur, Kopfraum und Startrezept.
                    Dim imageTarget = If(String.IsNullOrWhiteSpace(targetPath),
                                         TargetPathFor(paths(0), FileSuffix, FocusStackImageInput.ResultExtension), targetPath)
                    Dim keepDisplay As Action(Of SkiaSharp.SKBitmap, Byte()) =
                        Sub(written, icc) outcome.DisplaySource = DisplaySourceOf(written, icc, options.DisplayLongSide)
                    If Not FocusStackImageInput.WriteResult(imageTarget, image, referencePath, cancellation, written:=If(options.DisplayLongSide > 0, keepDisplay, Nothing)) Then
                        cancellation.ThrowIfCancellationRequested()
                        Return outcome
                    End If
                    outcome.Success = True
                    outcome.TargetPath = imageTarget
                    outcome.ClippedSamples = result.ClampedSamples
                    outcome.ResultWidth = image.Width
                    outcome.ResultHeight = image.Height
                    If adoptSources Then AdoptSourceData(imageTarget, paths, Nothing, image.Width, image.Height)
                    DiagnosticLogService.LogAlways("HdrMerge",
                        $"{Path.GetFileName(imageTarget)}: {paths.Count} Bilder verschmolzen, Bezug {Path.GetFileName(referencePath)}, " &
                        $"geklemmt {result.ClampedSamples}, gescheitert {result.FailedAlignments}, {started.Elapsed.TotalSeconds:0.0} s")
                    Return outcome
                End If
                Dim recipe As ImageAdjustments = Nothing
                If RawSidecarService.ReadRecipeBeside(referencePath, recipe) = RawSidecarService.SidecarReadResult.Unreadable Then outcome.UnreadableReference = referencePath
                ' Die Wahl im Rezept geht vor der Einstellung, wie im Editor (LensDataService.Filtere).
                Dim lens = RawDecodeService.LensCorrectionForCameraRgb(referencePath, ImageProcessor.LensChoiceForMerge(recipe))
                If lens IsNot Nothing AndAlso (lens.HasVignetting OrElse lens.HasChromaticAberration OrElse lens.HasDistortion) Then
                    LinearDngConversionService.ApplyLensCorrection(image, lens)
                    image.LensCorrected = True
                    image.LensName = If(lens.LensName, "")
                End If
                image.Drawn = Nothing
                cancellation.ThrowIfCancellationRequested()
                ' Fruehere Ergebnisse als Pinselquelle: nach der Objektivkorrektur, in deren Lage sie stehen.
                If options?.ResultLayers IsNot Nothing Then outcome.SkippedResultLayers = MergeResultLayers.Apply(image, options.ResultLayers, cancellation, result.OriginMap, outcome.UnreadableResultLayers)
                image.Keywords = SourceKeywords(paths)
                image.Denoise = If(options?.DenoiseComplete Is Nothing OrElse options.DenoiseComplete.Invoke(), If(options?.DenoiseNote, ""), "")
                image.Recipe = ProvenanceText(paths, referenceIndex, options, result, image.LensCorrected)
                outcome.HeadroomStops = LinearDngWriterService.HeadroomStopsFor(image)
                Dim limit = CSng(Math.Pow(2.0, outcome.HeadroomStops))
                outcome.ClippedSamples = image.Pixels.AsParallel().LongCount(Function(v) v > limit)
                Dim target = If(String.IsNullOrWhiteSpace(targetPath), TargetPathFor(paths(0)), targetPath)
                Dim start = StartRecipeFrom(recipe, referencePath)
                ' Automatische Einstellungen als Startrezept (Fahrplan Punkt 1): die Automatik des Editors
                ' und danach Belichtung, Lichter und Weiss nach dem Kopfraum der DNG (HdrAutoStart), gemessen an
                ' der DNG im Zwischenordner. So zeigt die eingebettete Vorschau das Rezept, mit dem das Bild
                ' oeffnet, und das Ziel wird nur einmal geschrieben.
                Dim auto As ImageAdjustments = Nothing
                Dim measure As Func(Of String, ImageAdjustments) =
                    Function(dngPath)
                        cancellation.ThrowIfCancellationRequested()
                        Dim measured = If(start?.Clone(), ImageAdjustments.ForUneditedRaw(dngPath))
                        HdrAutoStart.ApplyTo(measured, dngPath, image, If(options.CropToCommon, MergeCommonCrop.RegionOf(result.CommonRect, image.Width, image.Height), Nothing),
                                              check.StopsAcrossSeries())
                        auto = measured
                        Return measured
                    End Function
                Dim automatic = options IsNot Nothing AndAlso options.AutoStartRecipe
                If Not LinearDngWriterService.WriteWithPreview(target, image, start, cancellation, LinearDngWriterService.HdrSampleFormat, throwWithoutMemory:=True,
                                                               prepareRecipe:=If(automatic, measure, Nothing)) Then
                    cancellation.ThrowIfCancellationRequested()
                    Return outcome
                End If
                If automatic AndAlso auto Is Nothing Then
                    ' Im Zwischenordner war kein Platz fuer die DNG: am Ziel messen und es noch einmal schreiben.
                    measure(target)
                    If Not LinearDngWriterService.WriteWithPreview(target, image, auto, cancellation, LinearDngWriterService.HdrSampleFormat, throwWithoutMemory:=True) Then
                        cancellation.ThrowIfCancellationRequested()
                        Return outcome
                    End If
                End If
                If auto IsNot Nothing Then start = auto
                outcome.Success = True
                outcome.TargetPath = target
                outcome.StartRecipe = start
                outcome.ResultWidth = image.Width
                outcome.ResultHeight = image.Height
                If adoptSources Then AdoptSourceData(target, paths, start, image.Width, image.Height)
                DiagnosticLogService.LogAlways("HdrMerge",
                    $"{Path.GetFileName(target)}: {paths.Count} Aufnahmen, Bezug {Path.GetFileName(referencePath)}, " &
                    $"Kopfraum {outcome.HeadroomStops}, geschnitten {outcome.ClippedSamples}, alle gesaettigt {result.AllSaturatedPixels}, " &
                    $"Objektiv {image.LensCorrected}, {started.Elapsed.TotalSeconds:0.0} s")
                Return outcome
            Catch ex As OperationCanceledException
                outcome.Cancelled = True
                outcome.Success = False
                Return outcome
            Catch ex As Exception
                DiagnosticLogService.LogException("HdrMerge", ex)
                outcome.NotEnoughMemory = Not outcome.Success AndAlso PanoramaMemory.IsShortageOrNoBitmap(ex)
                Return outcome
            End Try
        End Function

        ''' <summary>Bedarf fuer <see cref="HdrMergeOutcome.DisplaySource"/> in Byte je Punkt: das Bild mit 16
        ''' Bit im Farbraum der Anzeige (8) und zweimal mit 8 Bit (8), dazu Luft.</summary>
        Private Const DisplayBytesPerPixel As Long = 24

        ''' <summary>Die Fassung fuer die Anzeige, solange die Werte noch im Speicher stehen; Nothing bei
        ''' knappem Speicher oder Fehler, dann liest der Aufrufer die Datei.</summary>
        Private Shared Function DisplaySourceOf(written As SkiaSharp.SKBitmap, icc As Byte(), longSide As Integer) As SkiaSharp.SKBitmap
            If AvailableMemoryService.AvailableBytes() < CLng(written.Width) * written.Height * DisplayBytesPerPixel Then Return Nothing
            Try
                Return ImageProcessor.PreviewSourceFromWritten(written, icc, longSide)
            Catch ex As Exception
                DiagnosticLogService.LogException("HdrMerge.DisplaySource", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Stichwoerter aller Quellen vereinigt: Katalog und Datei samt Beistelldatei.</summary>
        Friend Shared Function SourceKeywords(paths As IEnumerable(Of String)) As List(Of String)
            Dim lists As New List(Of IEnumerable(Of String))()
            For Each source In paths
                Try
                    lists.Add(CatalogMetadataService.ReadCatalog(source).Keywords)
                    lists.Add(CatalogMetadataService.ReadFile(source).Effective.Keywords)
                Catch ex As Exception
                    DiagnosticLogService.LogException("HdrMerge.Keywords", ex)
                End Try
            Next
            Return CatalogMetadataService.MergeKeywords(lists.ToArray())
        End Function

        ''' <summary>Nach dem Schreiben: Stichwoerter und Personen aller Quellen in den Katalog, und das
        ''' Rezept der Bezugsaufnahme als Startpunkt, ohne Belichtung und ohne Entrauschen mit Modell
        ''' (die Mischung ist schon rauscharm, und das Modell rechnet auf dem Muster des Sensors, das die
        ''' lineare DNG nicht mehr hat). Die Objektivkorrektur im Rezept darf stehen bleiben: ist sie
        ''' eingerechnet, greift beim Oeffnen ohnehin kein Profil (OwnLinearDngLensCorrected).</summary>
        Friend Shared Sub AdoptSourceData(target As String, paths As IReadOnlyList(Of String),
                                           start As ImageAdjustments, width As Integer, height As Integer)
            Try
                Dim keywords = SourceKeywords(paths)
                If keywords.Count > 0 Then KeywordImportService.Import(target, keywords)
                LibraryService.Instance.CopyNamedFaces(paths, target, width, height)
                If start IsNot Nothing Then RawSidecarService.TryWrite(target, start, developedThumbnail:=MergeCommonCrop.TileFlagFor(start), requireAbsent:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("HdrMerge.AdoptSourceData", ex)
            End Try
        End Sub

        ''' <summary>Das Rezept, mit dem das Ergebnis beginnt: das der Bezugsaufnahme, statt mit ihrer
        ''' Belichtung mit der, die der Editor ihrer Datei ohne Rezept gibt (ImageAdjustments.ForUneditedRaw),
        ''' ohne Entrauschen mit Modell und ohne gebackene Vorgaenge; Nothing ohne Rezept. Dasselbe
        ''' rechnet die eingebettete Vorschau, damit Kachel und Editor zusammenpassen.</summary>
        Friend Shared Function StartRecipeFrom(recipe As ImageAdjustments, referencePath As String) As ImageAdjustments
            If recipe Is Nothing Then Return Nothing
            Dim start = recipe.Clone()
            start.Exposure = 0
            Dim before = start.Clone()
            start.Exposure = ImageAdjustments.ForUneditedRaw(referencePath, forNegative:=recipe.NegativeEnabled, withCaptureWhiteBalance:=False).Exposure
            start.AdoptToneVersions(before)
            start.RawModelDenoise = False
            start.BakedOperations.Clear()
            start.BakedOperationsApplied = False
            Return start
        End Function

        ''' <summary>Das Herkunftsfeld: Art, Fassung, Bezugsaufnahme, Optionen und je Quelle Name,
        ''' Groesse, Schnellsumme, Faktor und Verschiebung, als JSON. Damit laesst sich das Bild spaeter
        ''' aus den Quellen neu rechnen.</summary>
        Private Shared Function ProvenanceText(paths As IReadOnlyList(Of String), referenceIndex As Integer,
                                               options As HdrMergeOptions, result As HdrMergeResult,
                                               lensCorrected As Boolean) As String
            Using buffer As New MemoryStream()
                Using json As New Text.Json.Utf8JsonWriter(buffer)
                    json.WriteStartObject()
                    json.WriteString("kind", "hdr")
                    json.WriteNumber("version", 1)
                    json.WriteNumber("reference", referenceIndex)
                    json.WriteBoolean("removeGhosts", options IsNot Nothing AndAlso options.RemoveGhosts)
                    If options IsNot Nothing AndAlso options.RemoveGhosts Then
                        json.WriteString("ghostLevel", options.GhostLevel.ToString().ToLowerInvariant())
                        Dim baseIndex = -1
                        For i = 0 To paths.Count - 1
                            If String.Equals(paths(i), options.GhostBasePath, StringComparison.Ordinal) Then baseIndex = i
                        Next
                        json.WriteNumber("ghostBase", If(baseIndex >= 0, baseIndex, referenceIndex))
                    End If
                    json.WriteBoolean("alignShift", options Is Nothing OrElse options.AlignShift)
                    json.WriteBoolean("lensCorrected", lensCorrected)
                    json.WriteStartArray("sources")
                    For i = 0 To paths.Count - 1
                        Dim report = result.Frames(i)
                        json.WriteStartObject()
                        json.WriteString("name", Path.GetFileName(paths(i)))
                        Dim length = 0L
                        Try
                            length = New FileInfo(paths(i)).Length
                        Catch
                        End Try
                        json.WriteNumber("size", length)
                        json.WriteString("quickSum", QuickSum(paths(i)))
                        json.WriteNumber("factor", Math.Round(report.Factor, 6))
                        json.WriteNumber("shiftX", report.ShiftX)
                        json.WriteNumber("shiftY", report.ShiftY)
                        json.WriteEndObject()
                    Next
                    json.WriteEndArray()
                    json.WriteEndObject()
                End Using
                Return Text.Encoding.UTF8.GetString(buffer.ToArray())
            End Using
        End Function

        ''' <summary>Schnellsumme einer Datei: SHA-256 ueber Laenge, das erste und das letzte MiB, die
        ''' ersten 16 Hexzeichen. Erkennt eine andere Datei gleichen Namens, ohne grosse RAWs ganz zu
        ''' lesen; leer, wenn die Datei nicht lesbar ist.</summary>
        Friend Shared Function QuickSum(path As String) As String
            Const part As Integer = 1 << 20
            Try
                Using stream = File.OpenRead(path), sha = Security.Cryptography.SHA256.Create()
                    Dim length = stream.Length
                    Dim head(CInt(Math.Min(part, length)) - 1) As Byte
                    stream.ReadExactly(head, 0, head.Length)
                    Dim tail(CInt(Math.Min(part, length)) - 1) As Byte
                    stream.Seek(length - tail.Length, SeekOrigin.Begin)
                    stream.ReadExactly(tail, 0, tail.Length)
                    Dim lengthBytes = BitConverter.GetBytes(length)
                    sha.TransformBlock(lengthBytes, 0, lengthBytes.Length, Nothing, 0)
                    sha.TransformBlock(head, 0, head.Length, Nothing, 0)
                    sha.TransformFinalBlock(tail, 0, tail.Length)
                    Return Convert.ToHexString(sha.Hash).Substring(0, 16).ToLowerInvariant()
                End Using
            Catch
                Return ""
            End Try
        End Function

    End Class

End Namespace
