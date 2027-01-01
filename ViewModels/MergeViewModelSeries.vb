Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Was aus einer Reihe eines Auftrags mit mehreren Reihen wurde.</summary>
    Public NotInheritable Class MergeSeriesOutcome
        ''' <summary>Die Nummer der Reihe im Auftrag, ab 1.</summary>
        Public Property Number As Integer
        Public Property Paths As New List(Of String)()
        Public Property TargetPath As String = ""
        Public Property Success As Boolean
        Public Property Cancelled As Boolean
        ''' <summary>Gescheitert, weil der Arbeitsspeicher nicht reichte.</summary>
        Public Property NotEnoughMemory As Boolean
        ''' <summary>Fertig uebersetzt: der Name des Ergebnisses samt Hinweisen oder der Grund des Scheiterns.</summary>
        Public Property Message As String = ""
    End Class

    ' Mehrere Reihen in einem Auftrag (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 10). Die Galerie teilt die
    ' Auswahl (MergeSeriesSplitter) und zeigt die Reihen zum Nachstellen; gerechnet wird hier, weil die
    ' Einstellungen der Arbeitsflaeche gelten (Geister, Mischung, Startrezept, Zuschnitt, Halo-Schutz,
    ' Entrauschen). Jede Reihe rechnet ohne Ansicht in einen Zwischenordner und geht dann neben die
    ' Reihe, mit denselben Regeln wie "Speichern": Name mit Zusatz, eine belegte Datei wird nicht
    ' ueberschrieben, sondern nummeriert, der Arbeitsstand steckt in der Datei (sie laesst sich wieder
    ' in der Arbeitsflaeche oeffnen). Bezugsaufnahme ist die Vorgabe der Arbeitsflaeche (die mittlere).
    Partial Public Class MergeViewModel

        ''' <summary>Ersetzt fuer die Pruefung das Lesen der Aufnahmen, nur in deren Ausfuehrungskontext, bei
        ''' mehreren Reihen und bei der Einzelreihe der Arbeitsflaeche (DecodeFrame).</summary>
        Friend Shared ReadOnly SeriesLoaderForChecks As New AsyncLocal(Of Func(Of String, LinearDngImage))()

        ''' <summary>Rechnet die Reihen nacheinander. Laeuft schon ein Auftrag der Arbeitsflaeche, wartet
        ''' der erste Schritt auf ihn (dieselbe Warteschlange); Decodes gehen wie sonst einzeln durch die
        ''' Schleuse. Eine Reihe, die nicht passt, nicht auf das Laufwerk passt oder scheitert, wird
        ''' gemeldet und die naechste beginnt. Knapper Speicher laesst keine Reihe aus; fehlt er im Lauf
        ''' wirklich, faellt nur diese aus, und ihre Puffer sind vor der naechsten frei. Ein Abbruch beendet die laufende Reihe ohne
        ''' Rueckstand am Ziel; fertige Ergebnisse bleiben.</summary>
        ''' <param name="progress">Bekommt den fertigen Text des Fortschritts (aus dem Hintergrund).</param>
        Friend Async Function RunSeriesAsync(kind As MergeKind, series As IReadOnlyList(Of IReadOnlyList(Of String)),
                                             progress As Action(Of String), cancel As CancellationToken) As Task(Of List(Of MergeSeriesOutcome))
            Dim outcomes As New List(Of MergeSeriesOutcome)()
            If series Is Nothing OrElse series.Count = 0 Then Return outcomes
            ' Die Einstellungen einmal am UI-Faden lesen. Geister und Mischung setzt das Laden je Art
            ' zurueck; haelt die Arbeitsflaeche gerade eine Reihe derselben Art, gelten ihre Werte.
            Dim sameKind = _kind = kind AndAlso _check IsNot Nothing
            Dim focusStack = kind = MergeKind.FocusStack
            ' Die Stufe ab Werk haengt davon ab, ob eine Reihe aus fertigen Bildern besteht; das zeigt erst
            ' die Pruefung je Reihe. Die Stufe der Arbeitsflaeche gilt nur fuer Reihen derselben Sorte.
            Dim ghostLevel As MergeGhostLevel? = If(sameKind, _ghostLevel, CType(Nothing, MergeGhostLevel?))
            Dim workspaceImages = IsImageSeries
            Dim blend = If(sameKind, _blendMethod, FocusBlendMethod.Pyramid)
            Dim autoStart = _autoStartRecipe
            Dim cropToCommon = _cropToCommon
            Dim finish = FinishForRun()
            Dim settings As New MergeCheckpoint With {
                .Blend = blend, .HaloProtection = _haloProtection, .SmoothFeaturelessPercent = _smoothFeaturelessPercent,
                .DenoiseMode = _denoiseMode, .DenoiseStrength = _denoiseStrength, .DenoiseGrain = _denoiseGrain,
                .AutoStartRecipe = autoStart, .CropToCommon = cropToCommon}
            Dim denoise = If(AiModelService.RuntimeAvailable, DenoiseRequestFromSettings(), Nothing)
            progress?.Invoke(If(focusStack, LocalizationService.T("Fokusstapel wartet auf den laufenden Auftrag"), LocalizationService.T("HDR wartet auf den laufenden Auftrag")))
            Try
                Await _mergeQueue.WaitAsync(cancel)
            Catch ex As OperationCanceledException
                Return outcomes
            End Try
            Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Reihen werden zusammengefügt…"))
            Try
                For i = 0 To series.Count - 1
                    If cancel.IsCancellationRequested Then Exit For
                    Dim number = i + 1
                    Dim done = i
                    Dim paths = series(i).ToList()
                    Dim report As Action(Of String, Double) =
                        Sub(text, percent)
                            Dim overall = 100.0 * (done + percent / 100.0) / series.Count
                            progress?.Invoke(String.Format(LocalizationService.T("Reihe {0} von {1}: {2} ({3} % insgesamt)"),
                                                           number, series.Count, text, Math.Floor(overall).ToString(CultureInfo.CurrentCulture)))
                        End Sub
                    Dim outcome = Await Task.Run(Function() RunOneSeries(kind, paths, ghostLevel, workspaceImages, settings, finish, denoise, report, cancel))
                    outcome.Number = number
                    outcomes.Add(outcome)
                    If outcome.Cancelled Then Exit For
                    ' Erst hier: solange RunOneSeries laeuft, haelt es seine Puffer selbst noch.
                    If outcome.NotEnoughMemory Then Await Task.Run(Sub() PanoramaMemory.ReleaseAfterShortage())
                Next
            Finally
                awake.Dispose()
                _mergeQueue.Release()
            End Try
            Return outcomes
        End Function

        ''' <summary>Eine Reihe von der Vorpruefung bis zur Uebernahme der Quelldaten, im Hintergrund.</summary>
        ''' <param name="settings">Mischung, Nachstufen, Entrauschen, Startrezept und Zuschnitt der
        ''' Arbeitsflaeche, wie sie im Arbeitsstand stehen.</param>
        Private Shared Function RunOneSeries(kind As MergeKind, paths As List(Of String), workspaceGhostLevel As MergeGhostLevel?,
                                             workspaceImages As Boolean, settings As MergeCheckpoint,
                                             finish As FocusStackFinish, denoise As DenoiseModelService.DenoiseRequest,
                                             report As Action(Of String, Double), cancel As CancellationToken) As MergeSeriesOutcome
            Dim blend = settings.Blend
            Dim autoStart = settings.AutoStartRecipe
            Dim cropToCommon = settings.CropToCommon
            Dim workFolder = ""
            Dim focusStack = kind = MergeKind.FocusStack
            Dim outcome As New MergeSeriesOutcome With {.Paths = paths}
            Dim failedText = If(focusStack, LocalizationService.T("Fokusstapel konnte nicht erstellt werden"), LocalizationService.T("HDR konnte nicht erstellt werden"))
            Dim runFailure = ""
            Dim target = ""
            ' Was die Automatik des Entrauschens schon gelesen hat, fuer das Zusammenfuegen danach.
            Dim store As New MergeFrameStore()
            Dim trace = If(focusStack, MergeRunTrace.Begin("mehrere Reihen"), Nothing)
            Try
                Dim check = CheckSeries(kind, paths, throwWithoutMemory:=True)
                If Not check.CanMerge Then
                    outcome.Message = SeriesProblemText(check, focusStack)
                    Return outcome
                End If
                ' Die Schaetzung des Speichers haelt keine Reihe auf (sie kennt den Auslagerungsspeicher
                ' nicht); im Protokoll steht sie, falls die Reihe daran scheitert.
                If check.MemoryTight Then
                    DiagnosticLogService.LogAlways("MergeSeries", $"Speicher knapp: Bedarf geschaetzt {check.RequiredBytes \ (1024 * 1024)} MB, frei {check.AvailableBytes \ (1024 * 1024)} MB")
                End If
                ' Bei HDR die Reihenfolge der Vorpruefung (dunkelste zuerst) wie in der Arbeitsflaeche, das
                ' Ergebnis neben der ersten Aufnahme nach dem Namen; beim Fokusstapel die Folge der Aufnahme.
                Dim ordered = check.Sources.Select(Function(s) s.Path).ToList()
                Dim reference = ordered(Math.Min(check.DefaultReference, ordered.Count - 1))
                Dim firstSource = If(focusStack, paths(0), paths.OrderBy(Function(p) Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).First())
                Dim space = DiskSpaceWarning(check, firstSource)
                If space.Length > 0 Then
                    outcome.Message = space
                    Return outcome
                End If
                Dim images = check.IsImageSeries
                Dim ghostLevel = If(workspaceGhostLevel.HasValue AndAlso workspaceImages = images,
                                    workspaceGhostLevel.Value, DefaultGhostLevelFor(kind, images))
                ' Entrauschen mit Modell wie im vollen Lauf: eine Staerke je Reihe, an der Bezugsaufnahme gemessen.
                Dim strength As Double? = Nothing
                Dim denoiseNote = ""
                Dim denoiseHint = ""
                If denoise IsNot Nothing AndAlso Not images Then
                    report(If(focusStack, LocalizationService.T("Entrauschen: Stärke an der Bezugsaufnahme messen"), LocalizationService.T("Entrauschen: Stärke an der Reihe messen")), 0)
                    Dim measuringSince = Diagnostics.Stopwatch.GetTimestamp()
                    Dim plan = If(focusStack, MergeDenoise.PlanFor(reference, denoise),
                                  MergeDenoise.PlanForHdr(ordered, reference, denoise, cancel, cropToCommon, store))
                    trace?.AddFront("Staerke des Entrauschens messen", measuringSince)
                    strength = plan.Strength
                    If plan.Strength.HasValue Then
                        denoiseNote = plan.Method.KeyText & " " & plan.Strength.Value.ToString("0", CultureInfo.InvariantCulture)
                    ElseIf plan.ModelMissing Then
                        denoiseHint = EditorViewModel.MissingModelHint
                    End If
                End If
                trace?.SetNote("Entrauschen", If(strength.HasValue, "an, " & denoiseNote, "aus oder ausgelassen"))
                trace?.SetNote("Geister entfernen", If(ghostLevel <> MergeGhostLevel.Off, "an, " & ghostLevel.ToString(), "aus"))
                cancel.ThrowIfCancellationRequested()
                Dim loader = SeriesLoaderForChecks.Value
                Dim denoiseFailed = False
                If strength.HasValue OrElse store.Count > 0 Then
                    loader = Function(p)
                                 Dim image = If(store.Take(p), RawDecodeService.DecodeCameraRgb(p, throwWithoutMemory:=True, keepForDenoise:=strength.HasValue, sensorLevels:=Not focusStack))
                                 If image IsNot Nothing AndAlso strength.HasValue AndAlso MergeDenoise.Apply(p, image, strength.Value, cancel).Length = 0 Then denoiseFailed = True
                                 Return image
                             End Function
                End If
                Dim stageProgress As Action(Of HdrMergeStage, Integer, Integer) =
                    Sub(stage, k, n) report(If(focusStack, FocusStackProgressText(stage, k, n), HdrProgressText(stage, k, n)), StagePercent(stage, k, n))
                Dim suffix = If(focusStack, FocusStackService.FileSuffix, HdrMergeService.FileSuffix)
                Dim extension = If(images, FocusStackImageInput.ResultExtension, ".dng")
                workFolder = Path.Combine(Path.GetTempPath(), WorkFolderPrefix & Guid.NewGuid().ToString("N"))
                Directory.CreateDirectory(workFolder)
                Dim workTarget = Path.Combine(workFolder, Path.GetFileName(HdrMergeService.TargetPathFor(firstSource, suffix, extension)))
                Dim checkpoint As New MergeCheckpoint With {
                    .Reference = reference, .Included = New HashSet(Of String)(ordered, StringComparer.Ordinal), .MapPaths = ordered,
                    .GhostLevel = ghostLevel, .WorkResultPath = workTarget, .Blend = blend,
                    .HaloProtection = settings.HaloProtection,
                    .SmoothFeaturelessPercent = settings.SmoothFeaturelessPercent, .DenoiseMode = settings.DenoiseMode,
                    .DenoiseStrength = settings.DenoiseStrength, .DenoiseGrain = settings.DenoiseGrain,
                    .AutoStartRecipe = autoStart, .CropToCommon = cropToCommon}
                Dim success As Boolean
                Dim cancelled As Boolean
                Dim start As ImageAdjustments = Nothing
                Dim width, height As Integer
                Dim common As SkiaSharp.SKRectI? = Nothing
                If focusStack Then
                    Dim removeGhosts = ghostLevel <> MergeGhostLevel.Off
                    Dim run = FocusStackService.Run(ordered, reference, stageProgress, cancel, workTarget, removeGhosts,
                                                    adoptSources:=False, loadFrame:=loader, blendMethod:=blend, denoiseNote:=denoiseNote,
                                                    ghostStrength:=If(removeGhosts, ghostLevel, MergeGhostLevel.Medium), finish:=finish,
                                                    denoiseComplete:=Function() Not denoiseFailed)
                    trace?.SetOutcome(If(run.Success, "fertig", If(run.Cancelled, "abgebrochen", "gescheitert")))
                    success = run.Success
                    cancelled = run.Cancelled
                    outcome.NotEnoughMemory = run.NotEnoughMemory
                    runFailure = RunFailureText(run.NotEnoughMemory, run.FrameProblem, run.FailedCheck, focusStack)
                    start = run.StartRecipe
                    width = run.ResultWidth
                    height = run.ResultHeight
                    common = run.Result?.CommonRect
                    If run.Result IsNot Nothing Then run.Result.Image = Nothing
                    MergeKnownAlignments.MarkFound(run.Result?.Frames, strength.HasValue AndAlso Not denoiseFailed)
                    checkpoint.LastStack = run
                Else
                    Dim options As New HdrMergeOptions With {.GhostLevel = ghostLevel, .DenoiseNote = denoiseNote, .DenoiseComplete = Function() Not denoiseFailed,
                                                             .AutoStartRecipe = autoStart, .CropToCommon = cropToCommon}
                    Dim run = HdrMergeService.Run(ordered, reference, options, stageProgress, cancel, workTarget,
                                                  adoptSources:=False, loadFrame:=loader)
                    success = run.Success
                    cancelled = run.Cancelled
                    outcome.NotEnoughMemory = run.NotEnoughMemory
                    runFailure = RunFailureText(run.NotEnoughMemory, run.FrameProblem, run.FailedCheck, focusStack)
                    start = run.StartRecipe
                    width = run.ResultWidth
                    height = run.ResultHeight
                    common = run.Result?.CommonRect
                    If run.Result IsNot Nothing Then run.Result.Image = Nothing
                    MergeKnownAlignments.MarkFound(run.Result?.Frames, strength.HasValue AndAlso Not denoiseFailed)
                    checkpoint.LastHdr = run
                End If
                If cancelled OrElse cancel.IsCancellationRequested Then
                    outcome.Cancelled = True
                    outcome.Message = CancelledText(focusStack)
                    Return outcome
                End If
                If Not success Then
                    outcome.Message = runFailure
                    Return outcome
                End If
                checkpoint.Width = width
                checkpoint.Height = height
                ' Der Name erst jetzt: eine vorige Reihe im selben Ordner kann einen belegt haben. Der
                ' Arbeitsstand kommt wie beim Speichern im selben atomaren Schreiben dazu; seine erste
                ' Aufnahme ist die, die dem Ergebnis den Namen gibt.
                target = HdrMergeService.TargetPathFor(firstSource, suffix, extension)
                Dim named = If(focusStack, paths, paths.OrderBy(Function(p) Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToList())
                Dim patch = MergeSessionFile.PreparePatch(workTarget, BuildSessionFor(checkpoint, target, kind, images, named, {checkpoint}))
                If Not CopyResult(workTarget, target, patch) Then
                    outcome.Message = failedText
                    Return outcome
                End If
                Dim message As String
                If focusStack Then
                    checkpoint.LastStack.TargetPath = target
                    message = FocusStackResultText(checkpoint.LastStack)
                Else
                    checkpoint.LastHdr.TargetPath = target
                    message = HdrResultText(checkpoint.LastHdr)
                End If
                ' Wie beim Speichern: der Zuschnitt auf den gemeinsamen Bereich nur ins Rezept.
                If cropToCommon AndAlso common.HasValue AndAlso Not MergeCommonCrop.IsFull(common.Value, width, height) Then
                    start = StartRecipeWithCrop(start, target, common.Value, width, height)
                End If
                HdrMergeService.AdoptSourceData(target, paths, start, width, height)
                outcome.Success = True
                outcome.TargetPath = target
                If denoiseFailed Then denoiseHint = LocalizationService.T("Entrauschen fehlgeschlagen")
                outcome.Message = WithSentence(message, denoiseHint)
                If patch Is Nothing Then
                    outcome.Message = WithSentence(outcome.Message, LocalizationService.T("Der Arbeitsstand konnte nicht in der Datei vermerkt werden; sie lässt sich nicht wieder im Zusammenfügen öffnen."))
                End If
                Return outcome
            Catch ex As OperationCanceledException
                DeleteQuietly(target)
                outcome.Cancelled = True
                outcome.Message = CancelledText(focusStack)
                trace?.SetOutcome("abgebrochen")
                Return outcome
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSeries", ex)
                DeleteQuietly(target)
                outcome.NotEnoughMemory = PanoramaMemory.IsShortageOrNoBitmap(ex)
                outcome.Message = If(outcome.NotEnoughMemory, SeriesShortageText(), failedText)
                Return outcome
            Finally
                trace?.Finish()
                store.Dispose()
                DeleteFolderQuietly(workFolder)
            End Try
        End Function

        ''' <summary>Die Meldung einer Reihe, der im Lauf der Speicher fehlte.</summary>
        Private Shared Function SeriesShortageText() As String
            Return LocalizationService.T("Der Arbeitsspeicher hat für diese Reihe nicht gereicht.")
        End Function

        ''' <summary>Warum ein Lauf ohne Ergebnis blieb, fuer die Arbeitsflaeche und mehrere Reihen: fehlender
        ''' Speicher, die Aufnahme, die sich nicht lesen liess oder andere Masse hat, die Vorpruefung;
        ''' sonst der allgemeine Satz.</summary>
        Private Shared Function RunFailureText(notEnoughMemory As Boolean, problem As MergeFrameProblem, failedCheck As HdrMergeCheck,
                                               focusStack As Boolean) As String
            If notEnoughMemory Then Return SeriesShortageText()
            If problem IsNot Nothing Then
                Dim name = Path.GetFileName(problem.Path)
                If problem.Kind = MergeFrameProblemKind.DifferentSize Then
                    Return String.Format(LocalizationService.T("Andere Maße als die Bezugsaufnahme: {0}"), name)
                End If
                Return String.Format(If(RawPreviewService.IsCameraRaw(problem.Path), LocalizationService.T("Nicht als RAW lesbar: {0}"), LocalizationService.T("Nicht lesbar: {0}")), name)
            End If
            If failedCheck IsNot Nothing Then Return SeriesProblemText(failedCheck, focusStack)
            Return If(focusStack, LocalizationService.T("Fokusstapel konnte nicht erstellt werden"), LocalizationService.T("HDR konnte nicht erstellt werden"))
        End Function

        ''' <summary>Warum eine Reihe nicht passt, mit denselben Saetzen wie die Arbeitsflaeche.</summary>
        Private Shared Function SeriesProblemText(check As HdrMergeCheck, focusStack As Boolean) As String
            If check.Unsupported.Count > 0 Then
                Return String.Format(If(focusStack OrElse Not check.Unsupported.All(Function(p) RawPreviewService.IsCameraRaw(p)),
                                        LocalizationService.T("Nicht lesbar: {0}"), LocalizationService.T("Nicht als RAW lesbar: {0}")),
                                     String.Join(", ", check.Unsupported.Select(Function(p) Path.GetFileName(p))))
            End If
            If check.MixedKinds Then Return LocalizationService.T("RAW und fertige Bilder lassen sich nicht zusammen stapeln. Entweder nur RAW oder nur TIFF, JPEG und PNG wählen.")
            If Not check.SameCamera Then Return LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera.")
            If Not check.SameSize Then Return LocalizationService.T("Die Aufnahmen haben nicht dieselben Maße.")
            If Not check.SameRotation Then Return LocalizationService.T("Die Kamera hat die Aufnahmen verschieden gedreht gespeichert. Zum Zusammenfügen müssen alle dieselbe Drehung haben.")
            Return If(focusStack, LocalizationService.T("Fokusstapel konnte nicht erstellt werden"), LocalizationService.T("HDR konnte nicht erstellt werden"))
        End Function

        ''' <summary>Loescht eine angefangene Ergebnisdatei; ein Fehler dabei bleibt still.</summary>
        Private Shared Sub DeleteQuietly(path As String)
            Try
                If Not String.IsNullOrEmpty(path) AndAlso File.Exists(path) Then File.Delete(path)
            Catch ex As Exception
                DiagnosticLogService.LogAlways("MergeSeries", $"Nicht geloescht: {IO.Path.GetFileName(path)}: {ex.Message}")
            End Try
        End Sub

        ''' <summary>Der Anteil eines Laufs in Prozent: je Aufnahme lesen, ausrichten und mischen, dazu
        ''' einmal schreiben.</summary>
        Friend Shared Function StagePercent(stage As HdrMergeStage, k As Integer, n As Integer) As Double
            If stage = HdrMergeStage.Writing Then Return 100.0 * (3 * n) / (3 * n + 1)
            Return 100.0 * ((k - 1) * 3 + CInt(stage)) / (3 * n + 1)
        End Function

    End Class

End Namespace
