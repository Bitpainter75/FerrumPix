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
        ''' <summary>Fertig uebersetzt: der Name des Ergebnisses samt Hinweisen oder der Grund des Scheiterns.</summary>
        Public Property Message As String = ""
    End Class

    ' Mehrere Reihen in einem Auftrag (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 10). Die Galerie teilt die
    ' Auswahl (MergeSeriesSplitter) und zeigt die Reihen zum Nachstellen; gerechnet wird hier, weil die
    ' Einstellungen der Arbeitsflaeche gelten (Geister, Mischung, Startrezept, Zuschnitt, Halo-Schutz,
    ' Entrauschen). Jede Reihe geht ohne Ansicht und ohne Zwischenordner direkt an ihr Ziel neben der
    ' Reihe, mit denselben Regeln wie "Speichern": Name mit Zusatz, eine belegte Datei wird nicht
    ' ueberschrieben, sondern nummeriert. Bezugsaufnahme ist die Vorgabe der Arbeitsflaeche (die mittlere).
    Partial Public Class MergeViewModel

        ''' <summary>Rechnet die Reihen nacheinander. Laeuft schon ein Auftrag der Arbeitsflaeche, wartet
        ''' der erste Schritt auf ihn (dieselbe Warteschlange); Decodes gehen wie sonst einzeln durch die
        ''' Schleuse. Eine Reihe, die nicht passt, nicht in den Speicher oder auf das Laufwerk passt oder
        ''' scheitert, wird gemeldet und die naechste beginnt. Ein Abbruch beendet die laufende Reihe ohne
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
            Dim ghostLevel = If(sameKind, _ghostLevel, DefaultGhostLevelFor(kind))
            Dim blend = If(sameKind, _blendMethod, FocusBlendMethod.Pyramid)
            Dim autoStart = _autoStartRecipe
            Dim cropToCommon = _cropToCommon
            Dim finish = FinishForRun()
            Dim denoise = If(AiModelService.RuntimeAvailable, DenoiseRequestFromSettings(), Nothing)
            progress?.Invoke(If(focusStack, LocalizationService.T("Fokusstapel wartet auf den laufenden Auftrag"), LocalizationService.T("HDR wartet auf den laufenden Auftrag")))
            Try
                Await _mergeQueue.WaitAsync(cancel)
            Catch ex As OperationCanceledException
                Return outcomes
            End Try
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
                    Dim outcome = Await Task.Run(Function() RunOneSeries(kind, paths, ghostLevel, blend, autoStart, cropToCommon, finish, denoise, report, cancel))
                    outcome.Number = number
                    outcomes.Add(outcome)
                    If outcome.Cancelled Then Exit For
                Next
            Finally
                _mergeQueue.Release()
            End Try
            Return outcomes
        End Function

        ''' <summary>Eine Reihe von der Vorpruefung bis zur Uebernahme der Quelldaten, im Hintergrund.</summary>
        Private Shared Function RunOneSeries(kind As MergeKind, paths As List(Of String), ghostLevel As MergeGhostLevel,
                                             blend As FocusBlendMethod, autoStart As Boolean, cropToCommon As Boolean,
                                             finish As FocusStackFinish, denoise As DenoiseModelService.DenoiseRequest,
                                             report As Action(Of String, Double), cancel As CancellationToken) As MergeSeriesOutcome
            Dim focusStack = kind = MergeKind.FocusStack
            Dim outcome As New MergeSeriesOutcome With {.Paths = paths}
            Dim failedText = If(focusStack, LocalizationService.T("Fokusstapel konnte nicht erstellt werden"), LocalizationService.T("HDR konnte nicht erstellt werden"))
            Dim target = ""
            Try
                Dim check = HdrMergeService.CheckSources(paths, keepOrder:=focusStack,
                                                         pixelBytes:=If(focusStack, FocusStackService.BytesPerPixel, HdrMergeService.BytesPerPixel),
                                                         allowImages:=focusStack)
                If Not check.CanMerge Then
                    outcome.Message = SeriesProblemText(check, focusStack)
                    Return outcome
                End If
                ' Vorpruefung je Reihe: ohne Ansicht wartet niemand auf eine Warnung, also auslassen statt
                ' den Speicher zu sprengen und alle folgenden Reihen mitzureissen.
                If check.MemoryTight Then
                    outcome.Message = LocalizationService.T("Der freie Arbeitsspeicher reicht für diese Reihe vermutlich nicht.")
                    Return outcome
                End If
                ' Bei HDR die Reihenfolge der Vorpruefung (dunkelste zuerst) wie in der Arbeitsflaeche, das
                ' Ergebnis neben der ersten Aufnahme nach dem Namen; beim Fokusstapel die Folge der Aufnahme.
                Dim ordered = check.Sources.Select(Function(s) s.Path).ToList()
                Dim reference = ordered(Math.Min(check.DefaultReference, ordered.Count - 1))
                Dim firstSource = If(focusStack, paths(0), paths.OrderBy(Function(p) Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).First())
                Dim usable = check.Sources.First(Function(s) s.Supported)
                Dim needed = EstimatedResultBytes(usable.Width, usable.Height)
                Dim targetFree = FreeBytesAt(If(Path.GetDirectoryName(firstSource), ""))
                If targetFree >= 0 AndAlso targetFree < needed Then
                    outcome.Message = String.Format(LocalizationService.T("Für das Ergebnis sind rund {0} MB Platz nötig, auf dem Laufwerk ist weniger frei."),
                                                    (needed \ (1024L * 1024L)).ToString(CultureInfo.CurrentCulture))
                    Return outcome
                End If
                Dim images = check.IsImageSeries
                ' Entrauschen mit Modell wie im vollen Lauf: eine Staerke je Reihe, an der Bezugsaufnahme gemessen.
                Dim strength As Double? = Nothing
                Dim denoiseNote = ""
                Dim denoiseHint = ""
                If denoise IsNot Nothing AndAlso Not images Then
                    report(LocalizationService.T("Entrauschen: Stärke an der Bezugsaufnahme messen"), 0)
                    Dim plan = If(focusStack, MergeDenoise.PlanFor(reference, denoise),
                                  MergeDenoise.PlanForHdr(ordered, reference, denoise, cancel, cropToCommon))
                    strength = plan.Strength
                    If plan.Strength.HasValue Then
                        denoiseNote = plan.Method.KeyText & " " & plan.Strength.Value.ToString("0", CultureInfo.InvariantCulture)
                    ElseIf plan.ModelMissing Then
                        denoiseHint = EditorViewModel.MissingModelHint
                    End If
                End If
                cancel.ThrowIfCancellationRequested()
                Dim loader As Func(Of String, LinearDngImage) = Nothing
                If strength.HasValue Then
                    loader = Function(p)
                                 Dim image = RawDecodeService.TryDecodeCameraRgb(p)
                                 If image IsNot Nothing Then MergeDenoise.Apply(p, image, strength.Value, cancel)
                                 Return image
                             End Function
                End If
                Dim stageProgress As Action(Of HdrMergeStage, Integer, Integer) =
                    Sub(stage, k, n) report(If(focusStack, FocusStackProgressText(stage, k, n), HdrProgressText(stage, k, n)), StagePercent(stage, k, n))
                ' Der Name erst jetzt: eine vorige Reihe im selben Ordner kann einen belegt haben.
                target = HdrMergeService.TargetPathFor(firstSource, If(focusStack, FocusStackService.FileSuffix, HdrMergeService.FileSuffix),
                                                       If(images, FocusStackImageInput.ResultExtension, ".dng"))
                Dim success As Boolean
                Dim cancelled As Boolean
                Dim start As ImageAdjustments = Nothing
                Dim width, height As Integer
                Dim common As SkiaSharp.SKRectI? = Nothing
                Dim message = ""
                If focusStack Then
                    Dim removeGhosts = ghostLevel <> MergeGhostLevel.Off
                    Dim run = FocusStackService.Run(ordered, reference, stageProgress, cancel, target, removeGhosts,
                                                    adoptSources:=False, loadFrame:=loader, blendMethod:=blend, denoiseNote:=denoiseNote,
                                                    ghostStrength:=If(removeGhosts, ghostLevel, MergeGhostLevel.Medium), finish:=finish)
                    success = run.Success
                    cancelled = run.Cancelled
                    start = run.StartRecipe
                    width = run.ResultWidth
                    height = run.ResultHeight
                    common = run.Result?.CommonRect
                    If success Then message = FocusStackResultText(run)
                Else
                    Dim options As New HdrMergeOptions With {.GhostLevel = ghostLevel, .DenoiseNote = denoiseNote,
                                                             .AutoStartRecipe = autoStart, .CropToCommon = cropToCommon}
                    Dim run = HdrMergeService.Run(ordered, reference, options, stageProgress, cancel, target,
                                                  adoptSources:=False, loadFrame:=loader)
                    success = run.Success
                    cancelled = run.Cancelled
                    start = run.StartRecipe
                    width = run.ResultWidth
                    height = run.ResultHeight
                    common = run.Result?.CommonRect
                    If success Then message = HdrResultText(run)
                End If
                If cancelled OrElse cancel.IsCancellationRequested Then
                    DeleteQuietly(target)
                    outcome.Cancelled = True
                    outcome.Message = CancelledText(focusStack)
                    Return outcome
                End If
                If Not success Then
                    DeleteQuietly(target)
                    outcome.Message = failedText
                    Return outcome
                End If
                ' Wie beim Speichern: der Zuschnitt auf den gemeinsamen Bereich nur ins Rezept.
                If cropToCommon AndAlso common.HasValue AndAlso Not MergeCommonCrop.IsFull(common.Value, width, height) Then
                    start = StartRecipeWithCrop(start, target, common.Value, width, height)
                End If
                HdrMergeService.AdoptSourceData(target, paths, start, width, height)
                outcome.Success = True
                outcome.TargetPath = target
                outcome.Message = WithSentence(message, denoiseHint)
                Return outcome
            Catch ex As OperationCanceledException
                DeleteQuietly(target)
                outcome.Cancelled = True
                outcome.Message = CancelledText(focusStack)
                Return outcome
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSeries", ex)
                DeleteQuietly(target)
                outcome.Message = failedText
                Return outcome
            End Try
        End Function

        ''' <summary>Warum eine Reihe nicht passt, mit denselben Saetzen wie die Arbeitsflaeche.</summary>
        Private Shared Function SeriesProblemText(check As HdrMergeCheck, focusStack As Boolean) As String
            If check.Unsupported.Count > 0 Then
                Return String.Format(If(focusStack, LocalizationService.T("Nicht lesbar: {0}"), LocalizationService.T("Nicht als RAW lesbar: {0}")),
                                     String.Join(", ", check.Unsupported.Select(Function(p) Path.GetFileName(p))))
            End If
            If check.MixedKinds Then Return LocalizationService.T("RAW und fertige Bilder lassen sich nicht zusammen stapeln. Entweder nur RAW oder nur TIFF, JPEG und PNG wählen.")
            If Not check.SameCamera Then Return LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera.")
            If Not check.SameSize Then Return LocalizationService.T("Die Aufnahmen haben nicht dieselben Maße.")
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
