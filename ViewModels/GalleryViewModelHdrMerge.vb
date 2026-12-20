Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Eine Aufnahme in der Liste des HDR-Dialogs: Name, Belichtung und ob sie die
    ''' Bezugsaufnahme ist. Die Wahl der Bezugsaufnahme meldet die Zeile an den Dialog zurueck.</summary>
    Public NotInheritable Class HdrMergeRow
        Inherits ViewModelBase

        Private _isReference As Boolean
        Private _offsetText As String = ""
        Private ReadOnly _onChosen As Action(Of HdrMergeRow)

        Public Sub New(source As HdrSourceInfo, onChosen As Action(Of HdrMergeRow))
            Me.Source = source
            _onChosen = onChosen
        End Sub

        Public ReadOnly Property Source As HdrSourceInfo

        Public ReadOnly Property FileName As String
            Get
                Return Path.GetFileName(Source.Path)
            End Get
        End Property

        ''' <summary>Zeit, Blende und ISO, wie die Kamera sie nennt.</summary>
        Public ReadOnly Property ExposureText As String
            Get
                Dim parts As New List(Of String)()
                If Source.ExposureSeconds > 0 Then
                    parts.Add(If(Source.ExposureSeconds < 1.0,
                                 "1/" & Math.Round(1.0 / Source.ExposureSeconds).ToString(CultureInfo.CurrentCulture),
                                 Source.ExposureSeconds.ToString("0.#", CultureInfo.CurrentCulture)) & " s")
                End If
                If Source.Aperture > 0 Then parts.Add("f/" & Source.Aperture.ToString("0.#", CultureInfo.CurrentCulture))
                If Source.Iso > 0 Then parts.Add("ISO " & Math.Round(Source.Iso).ToString(CultureInfo.CurrentCulture))
                Return String.Join(", ", parts)
            End Get
        End Property

        ''' <summary>Abstand zur Bezugsaufnahme in Blenden, leer ohne Belichtungsangaben.</summary>
        Public Property OffsetText As String
            Get
                Return _offsetText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_offsetText, If(value, ""))
            End Set
        End Property

        Public Property IsReference As Boolean
            Get
                Return _isReference
            End Get
            Set(value As Boolean)
                If _isReference = value Then Return
                Me.RaiseAndSetIfChanged(_isReference, value)
                If value Then _onChosen?.Invoke(Me)
            End Set
        End Property

        ''' <summary>Setzt die Wahl ohne Rueckmeldung (fuer den Dialog selbst).</summary>
        Friend Sub SetReferenceQuietly(value As Boolean)
            If _isReference = value Then Return
            _isReference = value
            Me.RaisePropertyChanged(NameOf(IsReference))
        End Sub
    End Class

    ' "Zu HDR zusammenfuegen" in der Galerie (HdrMergeService, Plan ZUSAMMENFUEGEN.md Stufe 1 und 2):
    ' der schmale Dialog ohne Regler (Aufnahmen, Bezugsaufnahme, Geister, Ziel, Vorpruefung) und der
    ' Auftrag im Hintergrund mit Fortschritt und Abbruch in der Anzeige der laufenden Vorgaenge. Ein
    ' zweiter Auftrag wartet, bis der erste fertig ist.
    Partial Public Class GalleryViewModel

        ''' <summary>Immer nur ein Zusammenfuegen zur Zeit: jedes haelt mehrere Gigabyte, und die
        ''' Entwicklung der Aufnahmen geht ohnehin einzeln durch die Schleuse.</summary>
        Private Shared ReadOnly _hdrMergeQueue As New SemaphoreSlim(1, 1)

        ''' <summary>Laeuft gerade ein Zusammenfuegen (HDR oder Fokusstapel)? Zwischen zwei Decodes
        ''' rechnet es lange ohne die Schleuse; der regelmaessige Index wartet trotzdem
        ''' (CatalogIndexViewModel.IsHeavyWorkRunning).</summary>
        Friend Shared ReadOnly Property IsMergeRunning As Boolean
            Get
                Return _hdrMergeQueue.CurrentCount = 0
            End Get
        End Property

        Private _isHdrMergeDialogOpen As Boolean
        Private _hdrRemoveGhosts As Boolean
        Private _hdrMergeCheck As HdrMergeCheck
        Private _hdrMergePaths As New List(Of String)()
        Private _hdrMergeTarget As String = ""
        ''' <summary>Die Quelle, neben der das Ergebnis entsteht (bei Serverbildern im offenen Ordner).</summary>
        Private _hdrMergeFirstSource As String = ""
        Private _hdrSummaryText As String = ""
        Private _hdrProblemText As String = ""
        Private _hdrMemoryText As String = ""
        Private _hdrWarningText As String = ""

        Public ReadOnly Property HdrMergeRows As New ObservableCollection(Of HdrMergeRow)()

        Public Property IsHdrMergeDialogOpen As Boolean
            Get
                Return _isHdrMergeDialogOpen
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isHdrMergeDialogOpen, value)
            End Set
        End Property

        Public Property HdrRemoveGhosts As Boolean
            Get
                Return _hdrRemoveGhosts
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_hdrRemoveGhosts, value)
            End Set
        End Property

        ''' <summary>Was zusammengefuegt wird: Zahl, Kamera, Masse.</summary>
        Public Property HdrSummaryText As String
            Get
                Return _hdrSummaryText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_hdrSummaryText, If(value, ""))
            End Set
        End Property

        ''' <summary>Warum es nicht geht (andere Kamera, andere Masse, nicht lesbar); leer, wenn es geht.</summary>
        Public Property HdrProblemText As String
            Get
                Return _hdrProblemText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_hdrProblemText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasHdrProblem))
                Me.RaisePropertyChanged(NameOf(HdrCanMerge))
            End Set
        End Property

        Public ReadOnly Property HasHdrProblem As Boolean
            Get
                Return _hdrProblemText.Length > 0
            End Get
        End Property

        Public Property HdrMemoryText As String
            Get
                Return _hdrMemoryText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_hdrMemoryText, If(value, ""))
            End Set
        End Property

        ''' <summary>Hinweise, die den Lauf nicht verhindern: knapper Speicher, abgeschnittenes Licht.</summary>
        Public Property HdrWarningText As String
            Get
                Return _hdrWarningText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_hdrWarningText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasHdrWarning))
            End Set
        End Property

        Public ReadOnly Property HasHdrWarning As Boolean
            Get
                Return _hdrWarningText.Length > 0
            End Get
        End Property

        Public ReadOnly Property HdrTargetText As String
            Get
                Return String.Format(LocalizationService.T("Ziel: {0}"), Path.GetFileName(_hdrMergeTarget))
            End Get
        End Property

        Public ReadOnly Property HdrCanMerge As Boolean
            Get
                Return _hdrMergeCheck IsNot Nothing AndAlso _hdrMergeCheck.CanMerge AndAlso
                       HdrMergeRows.Any(Function(r) r.IsReference) AndAlso _hdrMergeTarget.Length > 0
            End Get
        End Property

        ''' <summary>Die Aufnahmen, die der Eintrag meint: bei EINER Kachel einer Serie mit
        ''' Belichtungsreihe die RAWs der Reihe, in der sie steht (sonst der ersten der Serie); sonst
        ''' die markierten RAWs. Nach dem Namen geordnet, damit "neben der ersten Quelle" die erste
        ''' Aufnahme der Reihe meint. Eine Reihe nur aus JPEGs ergibt keine Quelle; das Kontextmenue
        ''' bietet den Eintrag erst ab zwei RAWs an.</summary>
        Friend Shared Function HdrMergeSources(selected As IEnumerable(Of ImageItem)) As List(Of ImageItem)
            Dim items = If(selected, Enumerable.Empty(Of ImageItem)()).Where(Function(i) i IsNot Nothing).ToList()
            If items.Count = 1 AndAlso items(0).Stack IsNot Nothing AndAlso items(0).Stack.HasExposureBracket Then
                Dim stack = items(0).Stack
                Dim shot = stack.ShotOf(items(0))
                Dim bracket = If(stack.Brackets.FirstOrDefault(Function(b) b.Contains(shot)), stack.Brackets(0))
                ' Beim Paar fuehrt das RAW (StackShot.Primary); ein JPEG allein bleibt draussen.
                Return bracket.Select(Function(s) s.Primary).Where(AddressOf IsMergeableRaw).
                    OrderBy(Function(i) i.FileName, StringComparer.OrdinalIgnoreCase).ToList()
            End If
            Return items.Where(AddressOf IsMergeableRaw).
                OrderBy(Function(i) i.FileName, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Taugt diese Datei als Aufnahme fuer HDR: ein Bild, kein Video, eine RAW.</summary>
        Private Shared Function IsMergeableRaw(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.IsImage AndAlso Not item.IsVideoFile AndAlso
                   (item.IsRawFile OrElse RawPreviewService.IsCameraRaw(item.FileName))
        End Function

        ''' <summary>Zeigt der Dialog gerade einen Fokusstapel statt HDR? Derselbe schmale Dialog: Aufnahmen,
        ''' Bezugsaufnahme, Geister, Ziel, Vorpruefung; ohne Abstand in Blenden.</summary>
        Private _isFocusStackDialog As Boolean

        Public ReadOnly Property IsFocusStackDialog As Boolean
            Get
                Return _isFocusStackDialog
            End Get
        End Property

        Public ReadOnly Property IsHdrDialog As Boolean
            Get
                Return Not _isFocusStackDialog
            End Get
        End Property

        Public ReadOnly Property HdrDialogTitle As String
            Get
                Return If(_isFocusStackDialog, LocalizationService.T("Zu Fokusstapel zusammenfügen"), LocalizationService.T("Zu HDR zusammenfügen"))
            End Get
        End Property

        Public ReadOnly Property HdrDialogDescription As String
            Get
                Return If(_isFocusStackDialog,
                          LocalizationService.T("Die Aufnahmen werden zu einer linearen DNG zusammengefügt, die überall die schärfste Stelle trägt und sich danach wie jede RAW entwickeln lässt."),
                          LocalizationService.T("Die Aufnahmen werden zu einer linearen DNG zusammengefügt, die sich danach wie jede RAW entwickeln lässt."))
            End Get
        End Property

        ''' <summary>Gebunden statt im XAML: der Hinweis daran wechselt je Art (siehe
        ''' <see cref="HdrReferenceHint"/>), und der Baumdurchlauf der Uebersetzung ersetzte sonst die Bindung.</summary>
        Public ReadOnly Property HdrReferenceLabel As String
            Get
                Return LocalizationService.T("Bezugsaufnahme")
            End Get
        End Property

        Public ReadOnly Property HdrReferenceHint As String
            Get
                Return If(_isFocusStackDialog,
                          LocalizationService.T("Ihr Ausschnitt, ihre Helligkeit und ihr Rezept gelten für das Ergebnis"),
                          LocalizationService.T("Ihre Mitteltöne und ihr Rezept gelten für das Ergebnis; Licht bis fünf Blenden über ihr bleibt erhalten"))
            End Get
        End Property

        ''' <summary>Die Aufnahmen eines Fokusstapels: die markierten RAWs in der Reihenfolge der Aufnahme
        ''' (Zeit, dann der Name mit Zahlen nach ihrem Wert, also burst_2 vor burst_10); die Kette der
        ''' Ausrichtung geht von Nachbar zu Nachbar.</summary>
        Friend Shared Function FocusStackSources(selected As IEnumerable(Of ImageItem)) As List(Of ImageItem)
            Return If(selected, Enumerable.Empty(Of ImageItem)()).
                Where(Function(i) i IsNot Nothing AndAlso i.IsImage AndAlso Not i.IsVideoFile AndAlso
                                  (i.IsRawFile OrElse RawPreviewService.IsCameraRaw(i.FileName))).
                OrderBy(Function(i) If(i.ExifDateTaken, DateTime.MinValue)).
                ThenBy(Function(i) NaturalFileKey(i.FileName), StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Der Dateiname mit jeder Zahl auf zehn Stellen aufgefuellt, zum Ordnen nach dem Wert.</summary>
        Friend Shared Function NaturalFileKey(name As String) As String
            Return Text.RegularExpressions.Regex.Replace(If(name, ""), "\d+", Function(m) m.Value.PadLeft(10, "0"c))
        End Function

        Public Async Sub OpenFocusStackDialog()
            Try
                Await OpenHdrMergeDialogAsync(SelectedItems, focusStack:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.OpenFocusStackDialog", ex)
            End Try
        End Sub

        Public Async Sub OpenHdrMergeDialog()
            Try
                Await OpenHdrMergeDialogAsync(SelectedItems)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher.
                DiagnosticLogService.LogException("Gallery.OpenHdrMergeDialog", ex)
            End Try
        End Sub

        ''' <summary>Holt Serverbilder (wie die Collage), prueft die Quellen und oeffnet den Dialog.</summary>
        Friend Async Function OpenHdrMergeDialogAsync(selected As IEnumerable(Of ImageItem), Optional focusStack As Boolean = False) As Task
            Dim items = If(focusStack, FocusStackSources(selected), HdrMergeSources(selected))
            Dim tooFew = If(focusStack,
                            LocalizationService.T("Für einen Fokusstapel müssen mindestens zwei RAW-Aufnahmen ausgewählt sein."),
                            LocalizationService.T("Für HDR müssen mindestens zwei RAW-Aufnahmen ausgewählt sein."))
            If items.Count < 2 Then
                StatusText = tooFew
                Return
            End If
            Dim resolved = Await ResolveLocalPathsAsync(items)
            Dim paths = resolved.Paths
            If paths.Count < 2 Then
                StatusText = tooFew
                Return
            End If
            _isFocusStackDialog = focusStack
            Me.RaisePropertyChanged(NameOf(IsFocusStackDialog))
            Me.RaisePropertyChanged(NameOf(IsHdrDialog))
            Me.RaisePropertyChanged(NameOf(HdrDialogTitle))
            Me.RaisePropertyChanged(NameOf(HdrDialogDescription))
            Me.RaisePropertyChanged(NameOf(HdrReferenceHint))
            ' Das Ergebnis kommt neben die erste LOKALE Quelle; ein geholtes Serverbild liegt nur im
            ' Zwischenordner, dann gilt der offene Ordner.
            Dim firstLocal = items.FirstOrDefault(Function(i) Not i.IsRemoteAsset)
            Dim folder = If(firstLocal IsNot Nothing, Path.GetDirectoryName(firstLocal.FilePath),
                            If(Not _isVirtualFolder AndAlso Directory.Exists(If(CurrentFolder, "")), CurrentFolder, ""))
            Dim firstName = If(firstLocal IsNot Nothing, firstLocal.FileName, items(0).FileName)
            Dim check = Await Task.Run(Function() HdrMergeService.CheckSources(paths, keepOrder:=focusStack,
                                                                                pixelBytes:=If(focusStack, FocusStackService.BytesPerPixel, HdrMergeService.BytesPerPixel)))

            _hdrMergeCheck = check
            _hdrMergePaths = paths
            _hdrMergeFirstSource = If(String.IsNullOrEmpty(folder), "", Path.Combine(folder, firstName))
            _hdrMergeTarget = If(_hdrMergeFirstSource.Length = 0, "",
                                 HdrMergeService.TargetPathFor(_hdrMergeFirstSource, If(focusStack, FocusStackService.FileSuffix, HdrMergeService.FileSuffix)))
            HdrMergeRows.Clear()
            For Each source In check.Sources
                HdrMergeRows.Add(New HdrMergeRow(source, AddressOf OnHdrReferenceChosen))
            Next
            If HdrMergeRows.Count > 0 Then HdrMergeRows(Math.Min(check.DefaultReference, HdrMergeRows.Count - 1)).SetReferenceQuietly(True)
            HdrRemoveGhosts = False

            Dim problems As New List(Of String)()
            For Each unreadable In check.Unsupported
                problems.Add(String.Format(LocalizationService.T("Nicht als RAW lesbar: {0}"), Path.GetFileName(unreadable)))
            Next
            If Not check.SameCamera Then problems.Add(LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera."))
            If Not check.SameSize Then problems.Add(LocalizationService.T("Die Aufnahmen haben nicht dieselben Maße."))
            If String.IsNullOrEmpty(_hdrMergeTarget) Then problems.Add(LocalizationService.T("Für Bilder vom Server einen lokalen Ordner öffnen; dort entsteht das Ergebnis."))
            HdrProblemText = String.Join(Environment.NewLine, problems)
            Dim usable = check.Sources.FirstOrDefault(Function(s) s.Supported)
            HdrSummaryText = If(usable Is Nothing, "",
                String.Format(LocalizationService.T("{0} Aufnahmen, {1}, je {2} x {3} Punkte"),
                              check.Sources.Count, ImageInfoService.DisplayCameraName((usable.Make & " " & usable.Model).Trim()),
                              usable.Width, usable.Height))
            Dim gigabyte = 1024.0 * 1024.0 * 1024.0
            HdrMemoryText = If(check.AvailableBytes > 0,
                String.Format(LocalizationService.T("Speicherbedarf rund {0} GB, frei {1} GB"),
                              (check.RequiredBytes / gigabyte).ToString("0.0", CultureInfo.CurrentCulture),
                              (check.AvailableBytes / gigabyte).ToString("0.0", CultureInfo.CurrentCulture)),
                String.Format(LocalizationService.T("Speicherbedarf rund {0} GB"),
                              (check.RequiredBytes / gigabyte).ToString("0.0", CultureInfo.CurrentCulture)))
            UpdateHdrReferenceTexts()
            Me.RaisePropertyChanged(NameOf(HdrTargetText))
            Me.RaisePropertyChanged(NameOf(HdrCanMerge))
            IsHdrMergeDialogOpen = True
        End Function

        Private Sub OnHdrReferenceChosen(chosen As HdrMergeRow)
            For Each row In HdrMergeRows
                If row IsNot chosen Then row.SetReferenceQuietly(False)
            Next
            UpdateHdrReferenceTexts()
            Me.RaisePropertyChanged(NameOf(HdrCanMerge))
        End Sub

        ''' <summary>Abstand jeder Aufnahme zur Bezugsaufnahme und die Hinweise, die an ihr haengen.</summary>
        Private Sub UpdateHdrReferenceTexts()
            Dim check = _hdrMergeCheck
            If check Is Nothing Then Return
            Dim reference = HdrMergeRows.ToList().FindIndex(Function(r) r.IsReference)
            For i = 0 To HdrMergeRows.Count - 1
                ' Blenden, die die Aufnahme HELLER ist als die Bezugsaufnahme.
                Dim stops = check.StopsAboveReference(i) - check.StopsAboveReference(reference)
                HdrMergeRows(i).OffsetText = If(Double.IsNaN(stops) OrElse reference < 0 OrElse _isFocusStackDialog, "",
                    stops.ToString("+0.0;-0.0;0.0", CultureInfo.CurrentCulture) & " EV")
            Next
            Dim warnings As New List(Of String)()
            If check.MemoryTight Then
                warnings.Add(LocalizationService.T("Der freie Arbeitsspeicher reicht vermutlich nicht. Andere Programme schließen oder weniger Aufnahmen wählen."))
            End If
            Dim span = check.StopsAboveReference(reference)
            If Not _isFocusStackDialog AndAlso Not Double.IsNaN(span) AndAlso span > LinearDngWriterService.MaxHeadroomStops + 0.05 Then
                warnings.Add(LocalizationService.T("Licht mehr als fünf Blenden über der Bezugsaufnahme wird abgeschnitten. Eine dunklere Bezugsaufnahme wählen."))
            End If
            HdrWarningText = String.Join(Environment.NewLine, warnings)
        End Sub

        Public Sub CloseHdrMergeDialog()
            IsHdrMergeDialogOpen = False
        End Sub

        ''' <summary>"Zusammenfuegen" im Dialog: schliesst ihn und reiht den Auftrag ein.</summary>
        Public Sub StartHdrMerge()
            If Not HdrCanMerge Then Return
            Dim reference = HdrMergeRows.First(Function(r) r.IsReference).Source.Path
            Dim options As New HdrMergeOptions With {.RemoveGhosts = HdrRemoveGhosts}
            Dim paths = _hdrMergePaths.ToList()
            Dim firstSource = _hdrMergeFirstSource
            IsHdrMergeDialogOpen = False
            If _isFocusStackDialog Then
                RunFocusStack(paths, reference, firstSource, options.RemoveGhosts)
            Else
                RunHdrMerge(paths, reference, options, firstSource)
            End If
        End Sub

        Private Async Sub RunFocusStack(paths As List(Of String), reference As String, firstSource As String, removeGhosts As Boolean)
            Try
                Await RunFocusStackAsync(paths, reference, firstSource, removeGhosts)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.RunFocusStack", ex)
                StatusText = LocalizationService.T("Fokusstapel konnte nicht erstellt werden")
            End Try
        End Sub

        ''' <summary>Der Auftrag eines Fokusstapels, wie <see cref="RunHdrMergeAsync"/> an derselben
        ''' Schleuse: einer zur Zeit, Fortschritt und Abbruch in der Anzeige der laufenden Vorgaenge.</summary>
        Friend Async Function RunFocusStackAsync(paths As List(Of String), reference As String, firstSource As String,
                                                 Optional removeGhosts As Boolean = False) As Task(Of FocusStackOutcome)
            Using cancel As New CancellationTokenSource()
                Dim row = BeginGalleryRun(Sub() cancel.Cancel())
                row.Text = LocalizationService.T("Fokusstapel wartet auf den laufenden Auftrag")
                Dim entered = False
                Try
                    Try
                        Await _hdrMergeQueue.WaitAsync(cancel.Token)
                        entered = True
                    Catch ex As OperationCanceledException
                        StatusText = LocalizationService.T("Fokusstapel abgebrochen")
                        Return New FocusStackOutcome With {.Cancelled = True}
                    End Try
                    Dim folder = If(Path.GetDirectoryName(firstSource), "")
                    Dim target = HdrMergeService.TargetPathFor(firstSource, FocusStackService.FileSuffix)
                    Dim progress As Action(Of HdrMergeStage, Integer, Integer) =
                        Sub(stage, k, n)
                            Dim text = FocusStackProgressText(stage, k, n)
                            Dim percent = If(stage = HdrMergeStage.Writing, 100.0 * (3 * n) / (3 * n + 1),
                                             100.0 * ((k - 1) * 3 + CInt(stage)) / (3 * n + 1))
                            Dispatcher.UIThread.Post(
                                Sub()
                                    If cancel.IsCancellationRequested Then Return
                                    row.Text = text
                                    row.Percent = percent
                                    row.HasProgress = True
                                End Sub)
                        End Sub
                    Dim outcome = Await Task.Run(Function() FocusStackService.Run(paths, reference, progress, cancel.Token, target, removeGhosts))
                    If outcome.Success Then
                        StatusText = FocusStackResultText(outcome)
                        If Not _isVirtualFolder AndAlso PathIdentity.Comparer.Equals(If(CurrentFolder, ""), folder) Then SyncFolderItems()
                    ElseIf outcome.Cancelled Then
                        StatusText = LocalizationService.T("Fokusstapel abgebrochen")
                    Else
                        StatusText = LocalizationService.T("Fokusstapel konnte nicht erstellt werden")
                    End If
                    Return outcome
                Finally
                    If entered Then _hdrMergeQueue.Release()
                    EndGalleryRun(row)
                End Try
            End Using
        End Function

        ''' <summary>Die Meldung nach einem gelungenen Fokusstapel, mit denselben Hinweisen wie bei HDR.</summary>
        Friend Shared Function FocusStackResultText(outcome As FocusStackOutcome) As String
            Dim text = String.Format(LocalizationService.T("Fokusstapel gespeichert: {0}"), Path.GetFileName(outcome.TargetPath))
            Dim result = outcome.Result
            If result Is Nothing Then Return text
            If result.FailedAlignments > 0 Then
                text = WithSentence(text, String.Format(LocalizationService.T("Bei {0} Aufnahme(n) blieb die Ausrichtung unsicher; Kanten können doppelt erscheinen."),
                                                        result.FailedAlignments))
            End If
            If result.CommonAreaFraction < HdrCommonAreaNotice Then
                text = WithSentence(text, String.Format(LocalizationService.T("Nur {0} % der Fläche liegen in allen Aufnahmen; am Rand lohnt ein Zuschnitt."),
                                                        Math.Floor(result.CommonAreaFraction * 100).ToString(CultureInfo.CurrentCulture)))
            End If
            Return text
        End Function

        Friend Shared Function FocusStackProgressText(stage As HdrMergeStage, k As Integer, n As Integer) As String
            Select Case stage
                Case HdrMergeStage.Reading
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} lesen"), k, n)
                Case HdrMergeStage.Aligning
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} ausrichten"), k, n)
                Case HdrMergeStage.Merging
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} mischen"), k, n)
                Case Else
                    Return LocalizationService.T("Fokusstapel: schreiben")
            End Select
        End Function

        Private Async Sub RunHdrMerge(paths As List(Of String), reference As String, options As HdrMergeOptions, firstSource As String)
            Try
                Await RunHdrMergeAsync(paths, reference, options, firstSource)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.RunHdrMerge", ex)
                StatusText = LocalizationService.T("HDR konnte nicht erstellt werden")
            End Try
        End Sub

        ''' <summary>Der Auftrag: wartet auf einen laufenden, zeigt Fortschritt und Abbruch an der Stelle
        ''' der laufenden Vorgaenge, waehlt den Namen erst beim Start (ein vorheriger Auftrag kann ihn
        ''' inzwischen belegt haben) und laesst nach dem Schreiben die Galerie den Ordner neu lesen.</summary>
        ''' <param name="firstSource">Die Quelle, neben der das Ergebnis entsteht (HdrMergeService.TargetPathFor).</param>
        Friend Async Function RunHdrMergeAsync(paths As List(Of String), reference As String, options As HdrMergeOptions,
                                               firstSource As String) As Task(Of HdrMergeOutcome)
            Using cancel As New CancellationTokenSource()
                Dim row = BeginGalleryRun(Sub() cancel.Cancel())
                row.Text = LocalizationService.T("HDR wartet auf den laufenden Auftrag")
                Dim entered = False
                Try
                    Try
                        Await _hdrMergeQueue.WaitAsync(cancel.Token)
                        entered = True
                    Catch ex As OperationCanceledException
                        StatusText = LocalizationService.T("HDR abgebrochen")
                        Return New HdrMergeOutcome With {.Cancelled = True}
                    End Try
                    Dim folder = If(Path.GetDirectoryName(firstSource), "")
                    Dim target = HdrMergeService.TargetPathFor(firstSource)
                    Dim progress As Action(Of HdrMergeStage, Integer, Integer) =
                        Sub(stage, k, n)
                            Dim text = HdrProgressText(stage, k, n)
                            Dim percent = If(stage = HdrMergeStage.Writing, 100.0 * (3 * n) / (3 * n + 1),
                                             100.0 * ((k - 1) * 3 + CInt(stage)) / (3 * n + 1))
                            Dispatcher.UIThread.Post(
                                Sub()
                                    If cancel.IsCancellationRequested Then Return
                                    row.Text = text
                                    row.Percent = percent
                                    row.HasProgress = True
                                End Sub)
                        End Sub
                    Dim outcome = Await Task.Run(Function() HdrMergeService.Run(paths, reference, options, progress, cancel.Token, target))
                    If outcome.Success Then
                        StatusText = HdrResultText(outcome)
                        If Not _isVirtualFolder AndAlso PathIdentity.Comparer.Equals(If(CurrentFolder, ""), folder) Then SyncFolderItems()
                    ElseIf outcome.Cancelled Then
                        StatusText = LocalizationService.T("HDR abgebrochen")
                    Else
                        StatusText = LocalizationService.T("HDR konnte nicht erstellt werden")
                    End If
                    Return outcome
                Finally
                    If entered Then _hdrMergeQueue.Release()
                    EndGalleryRun(row)
                End Try
            End Using
        End Function

        ''' <summary>Unter diesem Anteil gemeinsamer Flaeche sagt die Meldung, dass der Rand schmaler belegt ist.</summary>
        Friend Const HdrCommonAreaNotice As Double = 0.95

        ''' <summary>Die Meldung nach einem gelungenen Lauf: der Name, und falls noetig, dass eine
        ''' Ausrichtung unsicher blieb oder die Aufnahmen am Rand nicht alle ueberdecken (aus der Hand).
        ''' Je ein ganzer Satz mit eigenem Schluessel.</summary>
        Friend Shared Function HdrResultText(outcome As HdrMergeOutcome) As String
            Dim text = String.Format(LocalizationService.T("HDR gespeichert: {0}"), Path.GetFileName(outcome.TargetPath))
            Dim result = outcome.Result
            If result Is Nothing Then Return text
            If result.FailedAlignments > 0 Then
                text = WithSentence(text, String.Format(LocalizationService.T("Bei {0} Aufnahme(n) blieb die Ausrichtung unsicher; Kanten können doppelt erscheinen."),
                                                        result.FailedAlignments))
            End If
            If result.CommonAreaFraction < HdrCommonAreaNotice Then
                text = WithSentence(text, String.Format(LocalizationService.T("Nur {0} % der Fläche liegen in allen Aufnahmen; am Rand lohnt ein Zuschnitt."),
                                                        Math.Floor(result.CommonAreaFraction * 100).ToString(CultureInfo.CurrentCulture)))
            End If
            Return text
        End Function

        ''' <summary>Haengt einen Satz an; endet der Text ohne Satzzeichen, kommt ein Punkt dazwischen.</summary>
        Private Shared Function WithSentence(text As String, sentence As String) As String
            Dim trimmed = text.TrimEnd()
            If trimmed.Length > 0 AndAlso Not ".!?。".Contains(trimmed(trimmed.Length - 1)) Then trimmed &= "."
            Return trimmed & " " & sentence
        End Function

        ''' <summary>Die Zeile der Anzeige je Abschnitt: "Aufnahme k von n lesen / ausrichten /
        ''' mischen", zuletzt "schreiben".</summary>
        Friend Shared Function HdrProgressText(stage As HdrMergeStage, k As Integer, n As Integer) As String
            Select Case stage
                Case HdrMergeStage.Reading
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} lesen"), k, n)
                Case HdrMergeStage.Aligning
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} ausrichten"), k, n)
                Case HdrMergeStage.Merging
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} mischen"), k, n)
                Case Else
                    Return LocalizationService.T("HDR: schreiben")
            End Select
        End Function

    End Class

End Namespace
