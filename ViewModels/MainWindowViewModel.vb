Imports System.Windows.Input
Imports System.Linq
Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Text.RegularExpressions
Imports System.Globalization
Imports ReactiveUI
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    Public Enum SaveChangesDialogResult
        Save
        Discard
        Cancelled
    End Enum

    ''' <summary>Die Antwort auf die Frage, wie eine Affinity-Datei aufgehen soll, von der nicht alles
    ''' ankommt.</summary>
    Public Enum AffinityOpenChoice
        Cancelled
        WithLayers
        ''' Die kleine eingebettete Vorschau als flaches Bild.
        PreviewOnly
    End Enum

    ''' <summary>Die Antwort auf die Frage, wenn "Speichern" ins Rezept gehen soll, die Bearbeitung
    ''' aber nicht hineinpasst (IEditorHost.ShowRecipeDoesNotFitAsync).</summary>
    Public Enum RecipeDoesNotFitChoice
        Cancelled
        ''' Als Projekt (.fpx) mit dem Namen des Bildes in seinen Ordner.
        ProjectBeside
        ''' Der gewohnte Dialog "Speichern unter".
        SaveAs
    End Enum

    ''' <summary>Die Antwort auf die Frage, wenn "Speichern" ueber eine Datei ginge, die ein anderes
    ''' Programm seit dem Oeffnen geaendert hat (IEditorHost.ShowSourceChangedOnDiskAsync).</summary>
    Public Enum SourceChangedChoice
        Cancelled
        ''' Die fremde Fassung durch die Bearbeitung ersetzen.
        Overwrite
        ''' Der gewohnte Dialog "Speichern unter", die Datei bleibt, wie sie ist.
        SaveAs
    End Enum

    Public Class MainWindowViewModel
        Inherits ViewModelBase
        Implements IDenoiseFormHost
        ' Betrachter und Editor kennen nur noch je eine schmale Sicht auf den Rahmen (siehe
        ' IViewerHost und IEditorHost) - nicht mehr die ganze Klasse. Die Implements-Klauseln unten
        ' sind die Liste dessen, was sie anfassen duerfen.
        Implements IViewerHost, IEditorHost

        Private _currentMode As AppMode
        Private _previousModeBeforeSettings As AppMode = AppMode.Gallery
        Private _previousModeBeforeFullscreen As AppMode = AppMode.Viewer
        Private _title As String = "FerrumPix"
        Private _fileWarning As String = ""
        Public Property FileWarning As String
            Get
                Return _fileWarning
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_fileWarning, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasFileWarning))
            End Set
        End Property

        Public ReadOnly Property HasFileWarning As Boolean
            Get
                Return Not String.IsNullOrEmpty(_fileWarning)
            End Get
        End Property

        Public ReadOnly Property DismissFileWarningCommand As ICommand

        ''' <summary>Haengt eine Meldung an die Warnung des Fensters an (eine, die dort schon steht,
        ''' nicht). Fuer Fehlschlaege an Dateien, die bis zum Schliessen sichtbar bleiben sollen, ohne
        ''' einen Ablauf auf einen Dialog warten zu lassen. Nur auf dem Anzeigefaden.</summary>
        Friend Sub ReportFileWarning(message As String)
            If String.IsNullOrWhiteSpace(message) Then Return
            If String.IsNullOrEmpty(FileWarning) Then
                FileWarning = message
            ElseIf Not ContainsWholeLines(FileWarning, message) Then
                FileWarning &= ControlChars.Lf & message
            End If
        End Sub

        ''' <summary>Die Hinweise auf beiseitegelegte Ablagen in die Warnung des Fensters, jeder genau
        ''' einmal (<see cref="SetAsideFileNotices.TakePending"/>). Nur auf dem Anzeigefaden.</summary>
        Friend Sub ReportSetAsideFiles()
            Try
                For Each notice In SetAsideFileNotices.TakePending()
                    ReportFileWarning(SetAsideFileNotices.Message(notice))
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindow.SetAsideFiles", ex)
            End Try
        End Sub

        ''' <summary>Das Arbeitsbild eines Projekts passt nicht zu seinem Original
        ''' (<see cref="FpxService.StageFitsBase"/>): was darin eingerechnet ist, fehlt im Bild.</summary>
        Private Sub ReportUnfittingWorkingImage(path As String)
            ReportFileWarning(String.Format(LocalizationService.T("Im Projekt {0} passen die eingerechneten Bearbeitungen (zum Beispiel Retusche) nicht zum Originalbild und werden nicht gezeigt. Beim Speichern bleiben sie im Projekt erhalten."),
                                            IO.Path.GetFileName(path)))
        End Sub

        ''' <summary>Steht <paramref name="block"/> als zusammenhaengende Folge GANZER Zeilen in
        ''' <paramref name="text"/>? Die Meldungen der Stapel sind mehrzeilig (Kopfzeile und Pfade);
        ''' ein Vergleich Zeile gegen ganze Meldung faende sie nie und haengte sie bei jedem Lauf
        ''' erneut an.</summary>
        Private Shared Function ContainsWholeLines(text As String, block As String) As Boolean
            Dim lines = text.Split(ControlChars.Lf)
            Dim wanted = block.Split(ControlChars.Lf)
            For start = 0 To lines.Length - wanted.Length
                Dim match = True
                For i = 0 To wanted.Length - 1
                    If Not String.Equals(lines(start + i), wanted(i), StringComparison.Ordinal) Then
                        match = False
                        Exit For
                    End If
                Next
                If match Then Return True
            Next
            Return False
        End Function

        ' Die Katalogaenderungen, die nicht in die .fpxmp kamen. Gesammelt wird ueber alle Faeden
        ' (das Ereignis kommt auch aus Hintergrundlaeufen), gezaehlt auf dem Anzeigefaden.
        Private ReadOnly _pendingCatalogSidecarFailures As New List(Of String)()
        Private _catalogSidecarFlushScheduled As Boolean
        Private ReadOnly _reportedCatalogSidecarFailures As New HashSet(Of String)(PathIdentity.Comparer)
        Private _firstCatalogSidecarFailure As String
        Private _catalogSidecarWarningLine As String

        ''' <summary>Fasst die gesammelten Fehlschlaege zu EINER Zeile der Fensterwarnung zusammen. Eine
        ''' einzelne Datei bekommt die Meldung mit ihrem Pfad wie bisher; mehrere bekommen die Zahl
        ''' und den ersten Pfad. Kommen waehrend eines langen Stapels weitere dazu, waechst dieselbe
        ''' Zeile mit, statt dass je Schub eine neue erscheint. Nach dem Schliessen der Warnung
        ''' beginnt die Zaehlung neu.</summary>
        Private Sub ReportCatalogSidecarFailures()
            Dim batch As List(Of String)
            SyncLock _pendingCatalogSidecarFailures
                batch = _pendingCatalogSidecarFailures.ToList()
                _pendingCatalogSidecarFailures.Clear()
                _catalogSidecarFlushScheduled = False
            End SyncLock
            If batch.Count = 0 Then Return

            Dim lines = If(String.IsNullOrEmpty(FileWarning), New List(Of String)(), FileWarning.Split(ControlChars.Lf).ToList())
            Dim previousIndex = If(_catalogSidecarWarningLine Is Nothing, -1, lines.IndexOf(_catalogSidecarWarningLine))
            If previousIndex < 0 Then
                _reportedCatalogSidecarFailures.Clear()
                _firstCatalogSidecarFailure = Nothing
            End If
            For Each path In batch
                If _reportedCatalogSidecarFailures.Add(path) AndAlso _firstCatalogSidecarFailure Is Nothing Then
                    _firstCatalogSidecarFailure = path
                End If
            Next

            Dim line = If(_reportedCatalogSidecarFailures.Count = 1,
                String.Format(LocalizationService.T("Für {0} steht die Änderung nur im Katalog: die Begleitdatei ließ sich nicht lesen oder schreiben"),
                              _firstCatalogSidecarFailure),
                String.Format(LocalizationService.T("Für {0} Dateien steht die Änderung nur im Katalog: die Begleitdatei ließ sich nicht lesen oder schreiben. Die erste ist {1}"),
                              _reportedCatalogSidecarFailures.Count, _firstCatalogSidecarFailure))
            If previousIndex >= 0 Then
                lines(previousIndex) = line
                FileWarning = String.Join(ControlChars.Lf, lines)
            Else
                ReportFileWarning(line)
            End If
            _catalogSidecarWarningLine = line
        End Sub
        Private _isFullscreen As Boolean
        Private _dialogTitle As String = ""
        Private _dialogMessage As String = ""
        Private _dialogInputText As String = ""
        Private _dialogCaptureDate As DateTimeOffset? = DateTimeOffset.Now.Date
        Private _dialogCaptureTime As String = "12:00:00"
        Private _dialogCaptureIncrement As String = "0"
        Private _dialogCaptureUsesShift As Boolean = False
        Private _dialogCaptureShiftBackward As Boolean = False
        Private _dialogCaptureShiftDays As String = "0"
        Private _dialogCaptureShiftHours As String = "0"
        Private _dialogCaptureShiftMinutes As String = "0"
        Private _dialogCaptureShiftSeconds As String = "0"
        Private _dialogConfirmText As String = "OK"
        Private _dialogCancelText As String = "Abbrechen"
        Private _dialogSecondaryText As String = ""
        Private _dialogConflictRenameText As String = ""
        Private _dialogKind As AppDialogKind = AppDialogKind.Message
        Private _dialogCompletion As TaskCompletionSource(Of String)
        Private _dialogSelectedFormat As String = "JPG"
        Private _dialogSaveAsTarget As String = "Local"
        Private _dialogSaveAsTargetFolder As String = ""
        Private _dialogFolderChoiceCurrent As String = ""
        Private _dialogFolderChoiceLastSaved As String = ""
        Private _dialogJpgQuality As Integer = AppSettingsService.Load().JpgSaveQuality
        Private _dialogExistingFile As FileConflictInfo
        Private _dialogIncomingFile As FileConflictInfo
        Private _dialogBatchRenamePattern As String = "{name}_###"
        Private _dialogBatchRenameStart As Integer = 1
        Private _dialogBatchRenameStep As Integer = 1
        Private _dialogBatchRenamePaths As List(Of String) = New List(Of String)()
        Private ReadOnly _dialogBatchRenameExifCache As New Dictionary(Of String, ExifData)(PathIdentity.Comparer)
        Private _dialogSearchName As String = ""
        Private _dialogSearchSource As String = "Local"
        Private _dialogSearchText As String = ""
        Private _dialogSearchRootFolder As String = ""
        Private _dialogSearchIncludeSubfolders As Boolean = True
        Private _dialogSearchFavoriteMode As String = "Any"
        Private _dialogSearchRatingMin As Integer = -1
        Private ReadOnly _dialogSearchRatings As New HashSet(Of Integer)()
        Private _dialogSearchConditionCombinator As String = "AND"
        Private _dialogBatchResizeWidthText As String = ""
        Private _dialogBatchResizeHeightText As String = ""
        Private _dialogBatchResizeLockAspect As Boolean = True
        Private _dialogBatchResizeInterpolation As ResizeInterpolationMode = ResizeInterpolationMode.Bilinear
        Private _dialogBatchResizeScalePercent As Integer = 0
        ''' Mehrere Bilder: "Original" heisst dann, dass jedes seine eigene Groesse behaelt.
        Private _dialogBatchResizeManyImages As Boolean = False
        Private _dialogBatchResizeSourceWidth As Integer = 0
        Private _dialogBatchResizeSourceHeight As Integer = 0
        Private _dialogBatchResizeOverwrite As Boolean = True
        Private _dialogBatchResizeNoUpscale As Boolean
        Private _dialogBatchResizeLongEdge As Boolean
        Private _dialogBatchResizeRotateBox As Boolean = True
        Private _dialogBatchWatermarkOverwrite As Boolean = True
        Private _dialogSelectedWatermarkPresetName As String = ""
        Private ReadOnly _dialogWatermarkPresets As New List(Of WatermarkPresetSettings)()

        Public Property Gallery As GalleryViewModel Implements IViewerHost.Gallery, IEditorHost.Gallery
        Public Property Viewer As ViewerViewModel Implements IEditorHost.Viewer
        Public Property Editor As EditorViewModel Implements IViewerHost.Editor
        Public Property Settings As SettingsViewModel Implements IViewerHost.Settings, IEditorHost.Settings

        ''' <summary>Die Personenverwaltung. Eigener Bereich, kein Abschnitt der Einstellungen:
        ''' dort legt man fest, WIE das Programm arbeitet, hier arbeitet man am Bestand.</summary>
        Public Property People As PeopleViewModel

        ''' <summary>Die Arbeitsflaeche zum Zusammenfuegen. Eigene Ansicht wie der Editor, mit eigenem
        ''' Rueckweg dorthin, woher man kam.</summary>
        Public Property Merge As MergeViewModel

        Private _previousModeBeforeMerge As AppMode = AppMode.Gallery

        ''' <summary>Die Ansicht zum Zusammenfuegen eines Panoramas, mit eigenem Rueckweg wie
        ''' <see cref="Merge"/>.</summary>
        Public Property Panorama As PanoramaViewModel

        Private _previousModeBeforePanorama As AppMode = AppMode.Gallery

        ' ── Ein Bild wird geoeffnet ─────────────────────────────────────────────
        '
        ' Der Editor wechselt den Modus ERST, wenn das Bild offen ist - vorher weiss niemand, ob es
        ' ueberhaupt aufgeht. Bei einem RAW dauert das Sekunden, und in dieser Zeit passierte
        ' sichtbar gar nichts: man haelt den Klick fuer danebengegangen und klickt noch einmal
        ' (Nutzerbefund). Deshalb zwei Dinge, und beide gehoeren HIERHIN, weil hier ALLE
        ' Wege in den Editor zusammenlaufen - aus der Galerie, aus dem Betrachter, aus dem
        ' Filmstreifen.

        ''' <summary>Wie lange geoeffnet werden darf, bevor es angezeigt wird. Dieselbe
        ''' Viertelsekunde wie beim Beschaeftigt-Zustand des Editors: ein JPEG ist vorher da, und
        ''' fuer das waere die Anzeige nur ein Aufblitzen.</summary>
        Private Const DocumentOpenDelayMs As Integer = 250

        Private _documentOpenInFlight As Boolean = False
        Private _showsDocumentOpen As Boolean = False
        Private _documentOpenRun As Integer = 0

        ''' <summary>Der sichtbare Zustand - es wird geoeffnet, und es dauert schon merklich.</summary>
        Public ReadOnly Property ShowsDocumentOpen As Boolean
            Get
                Return _showsDocumentOpen
            End Get
        End Property

        ''' Ohne Dateinamen: welches Bild man angeklickt hat, weiss man gerade selbst am besten.
        ''' Ein STAPELLAUF setzt hier seinen eigenen Text (siehe BeginBusyOverlay).
        Public ReadOnly Property DocumentOpenText As String
            Get
                If Not String.IsNullOrEmpty(_busyOverlayText) Then Return _busyOverlayText
                Return LocalizationService.T("Bild wird geöffnet…")
            End Get
        End Property

        ''' Text eines laufenden Stapels - leer heisst "es wird ein Bild geoeffnet".
        Private _busyOverlayText As String = ""

        ''' <summary>Dieselbe Anzeige fuer einen LANGEN VORGANG, der kein Bildoeffnen ist: Stapel
        ''' schreiben, Hochskalieren, Konvertieren. Ohne sie sass die Oberflaeche waehrend eines
        ''' Stapels still da - bei einem Modelllauf ueber mehrere Bilder minutenlang, und nichts
        ''' unterschied das von einem Haenger (Nutzerbefund zum Hochskalieren).
        '''
        ''' <paramref name="text"/> kommt FERTIG UEBERSETZT herein: T() liest seinen Schluessel aus
        ''' dem Literal, ein T(variable) fiele aus der Lokalisierung heraus.</summary>
        Public Sub BeginBusyOverlay(text As String)
            _busyOverlayText = If(text, "")
            Me.RaisePropertyChanged(NameOf(DocumentOpenText))
            _documentOpenInFlight = True
            BeginDocumentOpenIndicator()
        End Sub

        ''' <summary>Den Text eines LAUFENDEN Vorgangs nachziehen, ohne die Anzeige neu anzustossen.
        ''' Ein zweites <c>BeginBusyOverlay</c> wuerde die Viertelsekunde Verzoegerung erneut starten
        ''' und die Anzeige mitten im Lauf kurz verschwinden lassen.</summary>
        Public Sub UpdateBusyOverlay(text As String)
            Dim wanted = If(text, "")
            If wanted = _busyOverlayText Then Return
            _busyOverlayText = wanted
            Me.RaisePropertyChanged(NameOf(DocumentOpenText))
        End Sub

        Private _modalModelDownload As Boolean

        ''' <summary>Duerfen die Einstellungen jetzt geschlossen werden? Laeuft dort ein Download,
        ''' wird gefragt, ob er abgebrochen werden soll; ein Haengen der Verbindung soll niemanden in
        ''' den Einstellungen festhalten. True, wenn danach nichts mehr laedt.</summary>
        Public Function ConfirmLeaveSettingsAsync() As Task(Of Boolean)
            Return ConfirmCancelModelDownloadsAsync(LocalizationService.T("Einstellungen"),
                LocalizationService.T("Es wird noch ein Modell heruntergeladen. Den Download abbrechen und die Einstellungen schließen?"))
        End Function

        ''' <summary>Laeuft ein Download aus den Einstellungen (auch aus dem Einrichtungsassistenten,
        ''' der dieselben Knoepfe nutzt), fragt diese Rueckfrage, ob er abgebrochen werden soll,
        ''' bevor die Oberflaeche geschlossen wird, die ihn gestartet hat. True heisst: es laeuft
        ''' keiner mehr, schliessen ist erlaubt.</summary>
        Public Async Function ConfirmCancelModelDownloadsAsync(title As String, message As String) As Task(Of Boolean)
            If Not ModelDownloadService.AnyRunning Then Return True
            Dim cancelDownloads = Await ShowConfirmAsync(title, message, "Download abbrechen", "Weiter laden")
            If Not cancelDownloads Then Return False
            ' Das Warten auf das Ende der Downloads ist ebenso MODAL wie ein Download aus einer
            ' Rueckfrage: sonst waeren die Einstellungen bis zu zehn Sekunden bedienbar, ein
            ' anschliessendes Zuruecknehmen verwuerfe Aenderungen aus dieser Zeit, und ein dann
            ' gestarteter Download entginge dem Abbruch.
            BeginModalModelDownload(LocalizationService.T("Download wird abgebrochen…"))
            Try
                If Settings IsNot Nothing Then Await Settings.CancelModelGroupDownloadsAsync()
            Finally
                EndModalModelDownload()
            End Try
            Return Not ModelDownloadService.AnyRunning
        End Function

        Private Async Function LeaveSettingsAfterDownloadsAsync(target As AppMode) As Task
            Try
                If Await ConfirmLeaveSettingsAsync() Then CurrentMode = target
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.LeaveSettingsAfterDownloads", ex)
            End Try
        End Function

        ''' <summary>Ein Modell wird geladen, und danach laeuft ein schon bestaetigter Stapel weiter
        ''' (SettingsViewModel.RequestModelsAsync mit modal). Bis dahin darf nichts dazwischen.
        '''
        ''' ZWEI SPERREN, weil eine nicht reicht. Die Anzeige faengt die Maus ab, und zwar SOFORT,
        ''' nicht erst nach der Viertelsekunde des Bildoeffnens; dazwischen liesse sich sonst noch
        ''' klicken. Tastenkuerzel erreicht sie aber nicht, und STRG+R oeffnete einen zweiten
        ''' Stapeldialog. Deshalb oeffnet ShowDialogAsync waehrend dieser Zeit gar keinen Dialog.</summary>
        Public Sub BeginModalModelDownload(text As String)
            _modalModelDownload = True
            BeginBusyOverlay(text)
            If Not _showsDocumentOpen Then
                _showsDocumentOpen = True
                Me.RaisePropertyChanged(NameOf(ShowsDocumentOpen))
            End If
        End Sub

        Public Sub EndModalModelDownload()
            _modalModelDownload = False
            EndPassingBusyOverlay()
        End Sub

        Public ReadOnly Property IsModalModelDownloadRunning As Boolean
            Get
                Return _modalModelDownload
            End Get
        End Property

        Public Sub EndBusyOverlay()
            _documentOpenInFlight = False
            EndDocumentOpenIndicator()
            If _busyOverlayText = "" Then Return
            _busyOverlayText = ""
            Me.RaisePropertyChanged(NameOf(DocumentOpenText))
        End Sub

        ' ── Abbrechen eines Stapellaufs ─────────────────────────────────────────
        '
        ' Dasselbe Dreigespann wie im Editor (BeginCancellableBusy): der Lauf holt sich eine Marke,
        ' das X in der Anzeige legt sie um, und das Ende raeumt sie weg. Ohne das Abraeumen bliebe
        ' ein Knopf stehen, der auf einen Vorgang zeigt, den es nicht mehr gibt.
        '
        ' BEWUSST NICHT an <see cref="EndBusyOverlay"/> gehaengt: ein Stapel zeigt die Anzeige
        ' mehrfach (erst die lokalen Dateien, dann die Serverbilder) und muss zwischendurch
        ' abbrechbar bleiben. Die Marke gehoert dem ganzen Lauf, die Anzeige nur einem Abschnitt.
        '
        ' MEHRERE LAEUFE ZUGLEICH (ein Import, waehrend ein Stapel rechnet) teilen sich Anzeige und X: das X
        ' bricht alle ab. Jeder hat aber seine eigene Marke und raeumt nur die weg.
        Private NotInheritable Class BusyOverlayRun
            Public Source As Threading.CancellationTokenSource
            Public Text As Func(Of String)
        End Class

        ''' <summary>Die laufenden abbrechbaren Vorgaenge. Nur auf dem Anzeigefaden.</summary>
        Private ReadOnly _busyOverlayRuns As New List(Of BusyOverlayRun)()
        ''' <summary>Hat <see cref="ResumeBusyOverlay"/> die Anzeige wieder geoeffnet? Dann schliesst sie
        ''' spaetestens der letzte Lauf.</summary>
        Private _busyOverlayResumed As Boolean

        ''' <summary>Laesst sich der laufende Vorgang abbrechen? Steuert das X in der Anzeige.</summary>
        Public ReadOnly Property CanCancelBusyOverlay As Boolean
            Get
                Return _busyOverlayRuns.Count > 0
            End Get
        End Property

        ''' <summary>Beginn eines ABBRECHBAREN Laufs. Zurueck kommt die Marke, die in die
        ''' Schreibschleife und von dort in die Modelldienste geht. Die Anzeige selbst schaltet der
        ''' Aufrufer mit <see cref="BeginBusyOverlay"/> - sie soll erst stehen, wenn wirklich
        ''' gerechnet wird, und nicht schon waehrend der Rueckfragen davor.</summary>
        ''' <param name="stopWhenClosing">Bricht auch das Beenden der Anwendung den Lauf ab?</param>
        ''' <param name="text">Der jetzige Text des Laufs, falls ein anderer die Anzeige schliesst.</param>
        Public Function BeginBusyOverlayCancellation(stopWhenClosing As Boolean, text As Func(Of String)) As Threading.CancellationToken
            Dim source = If(stopWhenClosing,
                Threading.CancellationTokenSource.CreateLinkedTokenSource(GpuShutdownService.ClosingToken),
                New Threading.CancellationTokenSource())
            _busyOverlayRuns.Add(New BusyOverlayRun With {.Source = source, .Text = text})
            Me.RaisePropertyChanged(NameOf(CanCancelBusyOverlay))
            Return source.Token
        End Function

        ''' <summary>Alle laufenden Vorgaenge dieser Anzeige abbrechen. Wirkt nicht sofort: das Bild, an dem gerade
        ''' gerechnet wird, steigt an der naechsten Kachelgrenze aus und wird NICHT geschrieben.
        ''' Deshalb sagt die Anzeige danach "wird abgebrochen" - sonst haelt man den Knopf fuer
        ''' kaputt und drueckt weiter.</summary>
        Public Sub RequestBusyOverlayCancel()
            ' Eine Kopie: Cancel ruft Fortsetzungen sofort, und die koennen ihren Lauf beenden.
            For Each run In _busyOverlayRuns.ToList()
                Try
                    run.Source.Cancel()
                Catch ex As ObjectDisposedException
                    ' Der Lauf war in derselben Sekunde fertig - dann gibt es nichts abzubrechen.
                End Try
            Next
            If _busyOverlayRuns.Count = 0 Then Return
            UpdateBusyOverlay(LocalizationService.T("Wird abgebrochen…"))
        End Sub

        ''' <summary>Ende des Laufs mit dieser Marke - egal ob fertig, abgebrochen oder fehlgeschlagen. Wird
        ''' der Aufruf vergessen, zeigt das X auf einen Lauf, den es nicht mehr gibt. Laeuft daneben noch ein
        ''' anderer, behaelt er das X und bekommt die Anzeige zurueck.</summary>
        Public Sub EndBusyOverlayCancellation(token As Threading.CancellationToken)
            Dim run = _busyOverlayRuns.FirstOrDefault(Function(r) r.Source.Token = token)
            If run Is Nothing Then Return
            _busyOverlayRuns.Remove(run)
            run.Source.Dispose()
            If _busyOverlayRuns.Count = 0 Then
                If _busyOverlayResumed Then EndBusyOverlay()
                _busyOverlayResumed = False
            End If
            Me.RaisePropertyChanged(NameOf(CanCancelBusyOverlay))
            ResumeBusyOverlay()
        End Sub

        ''' <summary>Schliesst die Anzeige eines kurzen Vorgangs ohne eigenes X. Rechnet daneben ein
        ''' abbrechbarer Lauf, steht sie danach wieder mit dessen Text.</summary>
        Public Sub EndPassingBusyOverlay()
            EndBusyOverlay()
            ResumeBusyOverlay()
        End Sub

        ''' <summary>Der zuletzt begonnene Lauf, der noch nicht abgebrochen ist, bekommt die Anzeige
        ''' zurueck, die ein anderer geschlossen hat. Unter einem Dialog stoert sie nicht.</summary>
        Private Sub ResumeBusyOverlay()
            Dim run = _busyOverlayRuns.LastOrDefault(Function(r) Not r.Source.IsCancellationRequested)
            If run Is Nothing Then Return
            _busyOverlayResumed = True
            BeginBusyOverlay(run.Text())
        End Sub

        ''' <summary>Eigenes Try, weil es ein <c>Async Sub</c> ist: eine Ausnahme darin landet sonst
        ''' beim Dispatcher und beendet den Prozess (siehe FALLEN_UND_ENTSCHEIDUNGEN.md).</summary>
        Private Async Sub BeginDocumentOpenIndicator()
            Try
                _documentOpenRun += 1
                Dim run = _documentOpenRun
                Await Task.Delay(DocumentOpenDelayMs)
                ' Schon fertig oder ein neuer Versuch dazwischen? Dann gehoert die Anzeige nicht mehr uns.
                If run <> _documentOpenRun OrElse Not _documentOpenInFlight OrElse _showsDocumentOpen Then Return
                _showsDocumentOpen = True
                Me.RaisePropertyChanged(NameOf(ShowsDocumentOpen))
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.BeginDocumentOpenIndicator", ex)
            End Try
        End Sub

        Private Sub EndDocumentOpenIndicator()
            _documentOpenRun += 1
            If Not _showsDocumentOpen Then Return
            _showsDocumentOpen = False
            Me.RaisePropertyChanged(NameOf(ShowsDocumentOpen))
        End Sub

        ''' <summary>Meldet die Fensterbreite an alle Leisten. Wird von MainWindow bei jeder
        ''' Größenänderung gerufen; meldet nur, wenn sich an mindestens einer Schwelle etwas
        ''' ändert - sonst liefe bei jedem Pixel Ziehen eine Runde Bindungsaktualisierungen.</summary>
        Public Sub UpdateWindowWidth(width As Double)
            If Double.IsNaN(width) OrElse Double.IsInfinity(width) Then Return

            ' ZWEI Schwellen je Leiste, nicht eine: die Filterknöpfe der Galerie behalten ihre
            ' Beschriftung länger als der Rest. Wird nur die erste verglichen, bleibt die zweite
            ' beim Überschreiten ihrer eigenen Schwelle stumm und die Beschriftungen hängen fest.
            Dim targets = {CType(Me, ViewModelBase), Gallery, Viewer, Editor, Settings, People}
            Dim beforeToolbar = targets.Select(Function(vm) vm IsNot Nothing AndAlso vm.AreToolbarLabelsVisible).ToArray()
            Dim beforeFilter = targets.Select(Function(vm) vm IsNot Nothing AndAlso vm.AreFilterLabelsVisible).ToArray()
            ViewModelBase.SetWindowWidth(width)

            For index = 0 To targets.Length - 1
                Dim target = targets(index)
                If target Is Nothing Then Continue For
                If target.AreToolbarLabelsVisible <> beforeToolbar(index) OrElse
                   target.AreFilterLabelsVisible <> beforeFilter(index) Then target.RaiseToolbarLabelsChanged()
            Next
        End Sub

        Public ReadOnly Property DialogFormatOptions As ObservableCollection(Of String) = New ObservableCollection(Of String) From {
            "JPG",
            "PNG",
            "WEBP",
            "TIFF"
        }
        Public ReadOnly Property DialogBatchRenamePreview As ObservableCollection(Of BatchRenamePreviewItem) = New ObservableCollection(Of BatchRenamePreviewItem)()
        Public ReadOnly Property DialogWatermarkPresetNames As ObservableCollection(Of String) = New ObservableCollection(Of String)()

        Public Property CurrentMode As AppMode Implements IViewerHost.CurrentMode, IEditorHost.CurrentMode
            Get
                Return _currentMode
            End Get
            Set(value As AppMode)
                ' WAEHREND EINES DOWNLOADS BLEIBEN DIE EINSTELLUNGEN OFFEN. Der Knopf dort laedt nicht
                ' modal und zeigt seinen Fortschritt in der Gruppe; ausserhalb liefe er unsichtbar
                ' weiter, und eine Funktion koennte waehrenddessen nach derselben Datei fragen. Hier
                ' und nicht an "Fertig": jeder Rueckweg (Leiste, Personen, Tasten) kommt hier vorbei.
                If _currentMode = AppMode.Settings AndAlso value <> AppMode.Settings AndAlso ModelDownloadService.AnyRunning Then
                    Me.RaisePropertyChanged(NameOf(CurrentMode))
                    Dim ignoriert = LeaveSettingsAfterDownloadsAsync(value)
                    Return
                End If
                Dim previousMode = _currentMode
                Me.RaiseAndSetIfChanged(_currentMode, value)
                ' Mit Messpunkt: an dieser Meldung baut das Fenster die neue Ansicht und haengt sie
                ' samt Stilen in den Baum. Ohne ihn meldete der Waechter bei jedem Wechsel eine
                ' Stockung "ohne Messpunkt".
                PerformanceTraceService.Measure("Moduswechsel: Ansicht aufbauen",
                                                Sub() Me.RaisePropertyChanged(NameOf(CurrentContent)))
                Me.RaisePropertyChanged(NameOf(TitleSuffix))
                RefreshWindowTitle()
                Me.RaisePropertyChanged(NameOf(IsFullscreenViewer))

                ' Beim Verlassen des Viewers (egal ob aus Fenster- oder Vollbildmodus heraus)
                ' läuft ein gerade abgespieltes Video sonst im Hintergrund weiter (Ton bleibt
                ' hörbar, obwohl nichts mehr zu sehen ist).
                If previousMode = AppMode.Viewer AndAlso value <> AppMode.Viewer Then
                    Viewer?.StopVideoPlayback()
                End If

                If previousMode <> AppMode.Editor AndAlso value = AppMode.Editor Then
                    Editor?.ActivateDefaultToolForModeEntry()
                    ' Herkunft merken: Wer aus der GALERIE in den Editor kam, soll beim Verlassen
                    ' wieder in der Galerie landen (auf dem Bild), nicht im Viewer
                    '.
                    Editor?.SetEntryMode(previousMode)
                End If

                ' Zurueck aus den EINSTELLUNGEN: das offene Bild neu laden, bewusst so (siehe
                ' FALLEN_UND_ENTSCHEIDUNGEN.md). Nach diesem Ausflug stand der Editor mit leerer Flaeche da - bei
                ' einer .fpx sichtbar als blosses Schachbrett.
                '
                ' Neu laden ist hier gefahrlos, weil der WEG in die Einstellungen die Speicherfrage
                ' stellt (siehe OpenSettings): was hier ankommt, ist entweder gespeichert oder
                ' bewusst verworfen. Und es ist die einzige Stelle, die den Zustand vollstaendig
                ' wiederherstellt, statt einzelne Teile davon nachzuziehen.
                If previousMode = AppMode.Settings AndAlso value = AppMode.Editor Then
                    ReloadEditorDocumentAfterSettings()
                End If

                ' Zurueck in die Galerie: Sterne, Herz, Etikett und Stichwoerter, die Betrachter oder
                ' Editor gesetzt haben, stehen im Katalog, aber nicht an den Kacheln - die Galerie
                ' haelt ihre Elemente im Speicher. Hier und nicht in BackToGallery, weil jeder
                ' Rueckweg (Taste, Knopf, Filmstreifen) hier vorbeikommt.
                If (previousMode = AppMode.Viewer OrElse previousMode = AppMode.Editor) AndAlso value = AppMode.Gallery Then
                    Gallery?.RefreshCatalogStateFromLibrary()
                End If

                UpdateInfoPanelActivation()
            End Set
        End Property

        ''' <summary>Sagt den drei Info-Leisten, welche von ihnen gerade jemand vor sich hat.
        '''
        ''' Galerie, Betrachter und Editor bestehen die ganze Sitzung ueber, und jeder merkt sich
        ''' seinen eigenen Ausklappzustand. Ohne diese Meldung rechneten alle drei ihr Analysebild -
        ''' zwei davon fuer eine Leiste, die niemand sieht, und jeder Lauf kostet einen vollen
        ''' Decode. Die dann aktive holt beim Betreten nach, was in der Zwischenzeit ausfiel.</summary>
        Private Sub UpdateInfoPanelActivation()
            Gallery?.SetViewActive(_currentMode = AppMode.Gallery)
            Viewer?.SetViewActive(_currentMode = AppMode.Viewer)
            Editor?.SetViewActive(_currentMode = AppMode.Editor)
        End Sub

        ''' <summary>Dateiname und Farbetikett des gerade offenen Bildes, fuer die Mitte der
        ''' Fensterleiste. Der Rahmen liest sie aus dem AKTIVEN Modus - Betrachter und Editor
        ''' bieten dieselben Eigenschaften, die Galerie hat kein einzelnes Bild.</summary>
        Public ReadOnly Property WindowTitleFileName As String
            Get
                ' Hinter dem Namen steht in Klammern, welche Variante der Datei zu sehen ist, sobald
                ' sie mehr als eine hat (GalleryViewModel.VariantTitle). Gesperrt leer: die
                ' Fensterleiste bleibt dann sichtbar und darf kein Bild nennen.
                If IsAppLocked Then Return ""
                Select Case CurrentMode
                    Case AppMode.Viewer
                        Return Models.ImageItem.VariantFileName(If(Viewer?.CurrentFileName, ""),
                                                                GalleryViewModel.VariantTitle(Viewer?.CurrentItemPath))
                    Case AppMode.Editor
                        Return Models.ImageItem.VariantFileName(If(Editor?.CurrentFileName, ""),
                                                                GalleryViewModel.VariantTitle(Editor?.CurrentItemPath))
                    Case Else : Return ""
                End Select
            End Get
        End Property

        Private _windowTitleFacts As IReadOnlyList(Of String) = Array.Empty(Of String)()

        ''' <summary>Die gewaehlten Aufnahmedaten hinter dem Dateinamen, aus der Info-Leiste der aktiven
        ''' Ansicht (<see cref="WindowTitleFacts"/>). Leer in der Galerie, ohne Bild und gesperrt.
        ''' Steht fest, seit <see cref="RefreshWindowTitle"/> zuletzt lief, und damit immer auf demselben
        ''' Bild wie der Name.</summary>
        Public ReadOnly Property WindowTitleFactTexts As IReadOnlyList(Of String)
            Get
                Return _windowTitleFacts
            End Get
        End Property

        ''' <summary>Ist fuer die Fensterleiste wenigstens eine Angabe gewaehlt? Erst dann folgt der
        ''' Titel dem freien Platz der Leiste (MainWindow.PlaceWindowBreadcrumb).</summary>
        Public ReadOnly Property ShowsWindowTitleFacts As Boolean
            Get
                Return WindowTitleFacts.IsAnyVisible
            End Get
        End Property

        Private Sub UpdateWindowTitleFacts()
            Dim data As ExifData = Nothing
            If Not String.IsNullOrEmpty(WindowTitleFileName) Then
                data = If(CurrentMode = AppMode.Editor, Editor?.InfoPanel?.ExifInfo, Viewer?.InfoPanel?.ExifInfo)
            End If
            Dim texts = WindowTitleFacts.Build(data)
            ' Gemeldet nur bei anderem Inhalt: der Titel wird oft erneuert, und jede Meldung baute die
            ' Texte in der Leiste neu.
            If texts.SequenceEqual(_windowTitleFacts) Then Return
            _windowTitleFacts = texts
            Me.RaisePropertyChanged(NameOf(WindowTitleFactTexts))
        End Sub

        ''' <summary>Die Aufnahmedaten von Betrachter und Editor kommen nach dem Bildwechsel an oder
        ''' aendern sich mit einer Bearbeitung; die Fensterleiste zieht dann nach.</summary>
        Private Sub WatchWindowTitleFacts()
            Dim follow = Sub(s As Object, e As System.ComponentModel.PropertyChangedEventArgs)
                             If e.PropertyName = NameOf(InfoPanelViewModel.ExifInfo) AndAlso WindowTitleFacts.IsAnyVisible Then RefreshWindowTitle()
                         End Sub
            AddHandler Viewer.InfoPanel.PropertyChanged, follow
            AddHandler Editor.InfoPanel.PropertyChanged, follow
            AddHandler WindowTitleFacts.Changed,
                Sub()
                    Me.RaisePropertyChanged(NameOf(ShowsWindowTitleFacts))
                    RefreshWindowTitle()
                End Sub
        End Sub

        ''' <summary>In der Galerie steht statt des Dateinamens der Pfad in der Fensterleiste.
        ''' Gesperrt nicht: die Leiste bleibt dann sichtbar und darf keinen Ordner nennen.</summary>
        Public ReadOnly Property IsWindowBreadcrumbVisible As Boolean
            Get
                Return Not IsAppLocked AndAlso CurrentMode = AppMode.Gallery
            End Get
        End Property

        Public ReadOnly Property HasWindowTitleColorLabel As Boolean
            Get
                If IsAppLocked Then Return False
                Select Case CurrentMode
                    Case AppMode.Viewer : Return Viewer IsNot Nothing AndAlso Viewer.HasColorLabel
                    Case AppMode.Editor : Return Editor IsNot Nothing AndAlso Editor.HasColorLabel
                    Case Else : Return False
                End Select
            End Get
        End Property

        Public ReadOnly Property WindowTitleColorLabelBrush As Object
            Get
                Select Case CurrentMode
                    Case AppMode.Viewer : Return Viewer?.ColorLabelBrush
                    Case AppMode.Editor : Return Editor?.ColorLabelBrush
                    Case Else : Return Nothing
                End Select
            End Get
        End Property

        ''' <summary>True, wenn im Betrachter oder Editor ein WIRKLICH entwickeltes RAW zu sehen
        ''' ist. Der Dateiname in der Fensterleiste steht dann in der Akzentfarbe, damit auf einen
        ''' Blick sichtbar ist, ob echte Sensordaten gezeigt werden oder nur die eingebettete
        ''' Vorschau.</summary>
        Public ReadOnly Property IsWindowTitleRawDeveloped As Boolean
            Get
                If IsAppLocked Then Return False
                Select Case CurrentMode
                    Case AppMode.Viewer : Return Viewer IsNot Nothing AndAlso Viewer.IsRawDeveloped
                    Case AppMode.Editor : Return Editor IsNot Nothing AndAlso Editor.IsRawDeveloped
                    Case Else : Return False
                End Select
            End Get
        End Property

        ''' <summary>Meldet die Titel-Eigenschaften neu. Wird beim Moduswechsel und bei jedem
        ''' Bildwechsel gerufen - sie leiten sich ab und melden sonst nie von selbst.</summary>
        Public Sub RefreshWindowTitle() Implements IViewerHost.RefreshWindowTitle, IEditorHost.RefreshWindowTitle
            Me.RaisePropertyChanged(NameOf(WindowTitleFileName))
            UpdateWindowTitleFacts()
            Me.RaisePropertyChanged(NameOf(IsWindowBreadcrumbVisible))
            Me.RaisePropertyChanged(NameOf(HasWindowTitleColorLabel))
            Me.RaisePropertyChanged(NameOf(WindowTitleColorLabelBrush))
            Me.RaisePropertyChanged(NameOf(IsWindowTitleRawDeveloped))
        End Sub

        Public Property Title As String
            Get
                Return _title
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_title, value)
                Me.RaisePropertyChanged(NameOf(WindowTitle))
            End Set
        End Property

        Public Property IsFullscreen As Boolean Implements IViewerHost.IsFullscreen
            Get
                Return _isFullscreen
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isFullscreen, value)
                Me.RaisePropertyChanged(NameOf(IsWindowChromeVisible))
                Me.RaisePropertyChanged(NameOf(IsFullscreenViewer))
                Me.RaisePropertyChanged(NameOf(IsFullscreenNavigationLocked))
                If value Then
                    ' Das Vollbild IST eine angehaltene Diashow: Bedienleiste, "Angehalten", Zoomen
                    ' mit dem Rad, Fortsetzen mit LEERTASTE. Startet die Diashow selbst, setzt sie
                    ' danach nur den Takt in Gang.
                    Viewer?.EnterPausedSlideshowSession()
                    ' Ins Vollbild: die Vollbildflaeche erst zeigen, wenn das Betriebssystem das
                    ' Fenster wirklich aufgezogen hat. Sonst ist das Bild kurz auf die normale
                    ' Fenstergroesse beschnitten zu sehen.
                    Dispatcher.UIThread.Post(Sub() Viewer?.RaiseFullscreenChanged(), DispatcherPriority.Background)
                Else
                    ' Aus dem Vollbild: die Flaeche sofort ausblenden. Das Verkleinern des Fensters
                    ' ist bereits in ApplyFullscreenState verzoegert.
                    Viewer?.RaiseFullscreenChanged()
                End If
            End Set
        End Property

        Public ReadOnly Property IsWindowChromeVisible As Boolean
            Get
                Return Not _isFullscreen
            End Get
        End Property

        Public ReadOnly Property IsFullscreenViewer As Boolean
            Get
                Return _isFullscreen AndAlso _currentMode = AppMode.Viewer
            End Get
        End Property

        ''' <summary>Vollbild darf eine offene Editorbearbeitung ansehen, aber nicht unbemerkt zu einem
        ''' anderen Bild wechseln. Beim Verlassen kehrt die Bearbeitung unverändert in den Editor zurück.</summary>
        Public ReadOnly Property IsFullscreenNavigationLocked As Boolean Implements IViewerHost.IsFullscreenNavigationLocked
            Get
                Return _isFullscreen AndAlso _previousModeBeforeFullscreen = AppMode.Editor AndAlso
                       Editor IsNot Nothing AndAlso Editor.HasUnsavedChanges
            End Get
        End Property

        Public ReadOnly Property TitleSuffix As String
            Get
                Select Case _currentMode
                    Case AppMode.Editor : Return " Editor"
                    Case AppMode.Viewer : Return " Viewer"
                    Case AppMode.Settings : Return " - " & LocalizationService.T("Einstellungen")
                    Case AppMode.People : Return " - " & LocalizationService.T("Personen verwalten")
                    Case AppMode.Merge : Return " - " & If(Merge?.Title, "")
                    Case AppMode.Panorama : Return " - " & If(Panorama?.Title, "")
                    Case Else : Return ""
                End Select
            End Get
        End Property

        Public ReadOnly Property IsLightLogoVisible As Boolean
            Get
                Return Settings IsNot Nothing AndAlso Settings.ThemeMode = "Light"
            End Get
        End Property

        Public ReadOnly Property IsDarkLogoVisible As Boolean
            Get
                Return Not IsLightLogoVisible
            End Get
        End Property

        ''' <summary>Der Hinweis neben dem Logo. Kein eigener Zustand: das Ergebnis der einen
        ''' Abfrage beim Start liegt im SettingsViewModel und wird hier nur weitergereicht. Auch
        ''' eine neue Paketfassung derselben Fassung zaehlt (0.9.67-4 auf 0.9.67-5).</summary>
        Public ReadOnly Property IsUpdateAvailable As Boolean
            Get
                Return Settings IsNot Nothing AndAlso Settings.IsUpdateAvailable
            End Get
        End Property

        ''' <summary>Der Hinweis in der Fensterleiste: gesperrt verborgen, weil er dort ein Knopf
        ''' ist und die Fensterleiste waehrend der Sperre nur die Fensterfunktionen anbietet.</summary>
        Public ReadOnly Property IsUpdateNoticeVisible As Boolean
            Get
                Return IsUpdateAvailable AndAlso Not IsAppLocked
            End Get
        End Property

        Public ReadOnly Property AvailableVersion As String
            Get
                Return If(Settings?.AvailableVersion, "")
            End Get
        End Property

        Public ReadOnly Property CurrentContent As ViewModelBase
            Get
                Select Case _currentMode
                    Case AppMode.Gallery : Return Gallery
                    Case AppMode.Viewer : Return Viewer
                    Case AppMode.Editor : Return Editor
                    Case AppMode.Settings : Return Settings
                    Case AppMode.People : Return People
                    Case AppMode.Merge : Return Merge
                    Case AppMode.Panorama : Return Panorama
                    Case Else : Return Gallery
                End Select
            End Get
        End Property

        Public ReadOnly Property DialogConfirmCommand As ICommand
        Public ReadOnly Property DialogCancelCommand As ICommand
        Public ReadOnly Property DialogSecondaryCommand As ICommand
        Public ReadOnly Property DialogSkipCommand As ICommand
        Public ReadOnly Property DialogRenameCommand As ICommand
        Public ReadOnly Property DialogSkipAllCommand As ICommand
        Public ReadOnly Property DialogOverwriteAllCommand As ICommand

        ''' <summary>Das X in der Warteanzeige. Steht nur bei einem Lauf da, der sich abbrechen
        ''' laesst (siehe <see cref="CanCancelBusyOverlay"/>).</summary>
        Public ReadOnly Property CancelBusyOverlayCommand As ICommand

        ''' <summary>Der Katalog meldet neue Bewertungen, Favoriten oder Etiketten. Die Elemente in
        ''' Galerie und Filmstreifen von Betrachter und Editor tragen danach dieselben Werte; die
        ''' Info-Leiste der Galerie zieht ueber ihre beobachteten Elemente mit, Betrachter und Editor
        ''' lesen ihr gezeigtes Bild neu.
        '''
        ''' Vorher setzte nur die Galerie ihre eigenen Elemente. Was im Betrachter (auch in der
        ''' Diashow) oder im Editor vergeben wurde, stand im Katalog, aber nicht an Kacheln,
        ''' Filmstreifen und Info-Leisten der anderen Ansichten.</summary>
        Private Sub OnCatalogAttributesChanged(sender As Object, change As CatalogAttributeChange)
            If change Is Nothing OrElse change.Paths.Count = 0 Then Return
            Dispatcher.UIThread.Post(Sub() ApplyCatalogAttributesToItems(change))
        End Sub

        Private Sub ApplyCatalogAttributesToItems(change As CatalogAttributeChange)
            Try
                Dim wanted As New HashSet(Of String)(change.Paths, PathIdentity.Comparer)
                Dim refresh = Sub(items As IEnumerable(Of ImageItem))
                                  If items Is Nothing Then Return
                                  For Each item In items
                                      ' Nach dem Schluessel der Kachel: eine zusaetzliche Variante
                                      ' traegt eigene Angaben, die der Datei gehen sie nichts an.
                                      If item Is Nothing OrElse String.IsNullOrEmpty(item.FilePath) OrElse
                                         Not wanted.Contains(item.ItemPath) Then Continue For
                                      If change.Rating.HasValue Then item.Rating = change.Rating.Value
                                      If change.IsFavorite.HasValue Then item.IsFavorite = change.IsFavorite.Value
                                      If change.ColorLabel IsNot Nothing Then item.ColorLabel = change.ColorLabel
                                      If change.PickState.HasValue Then item.PickState = change.PickState.Value
                                      ' Eigene Liste je Element: der Setter verwirft den Suchtext,
                                      ' das Stichwort ist damit sofort auffindbar.
                                      If change.Tags IsNot Nothing Then item.Tags = New List(Of String)(change.Tags)
                                  Next
                              End Sub
                ' Der ganze Bestand der Galerie, nicht nur die Kacheln: das JPEG hinter einem
                ' zugeklappten RAW oder eine weggefilterte Datei steht nicht in Items, traegt aber
                ' dieselbe Markierung, sobald der Betrachter das Paar markiert. Items ist eine
                ' Teilmenge davon.
                Dim galleryItems = Gallery?.AllItemsSnapshot()
                refresh(galleryItems)
                ' In Betrachter oder Editor markiert: vor einer Serie kann jetzt eine andere Aufnahme
                ' stehen. Was die Galerie selbst gesetzt hat, ist hier schon nachgezogen.
                If change.PickState.HasValue AndAlso galleryItems IsNot Nothing Then
                    Gallery.RefreshStackLeads(galleryItems.Where(Function(i) i?.Stack IsNot Nothing AndAlso wanted.Contains(i.ItemPath)), bundled:=True)
                End If
                refresh(Viewer?.FilmstripItems)
                refresh(Editor?.FilmstripItems)
                Viewer?.RefreshCatalogState(change.Paths, tagsChanged:=change.Tags IsNot Nothing)
                If change.PickState.HasValue Then Viewer?.FollowRejectedMark(change.Paths, change.PickState.Value)
                Editor?.RefreshCatalogState(change.Paths, tagsChanged:=change.Tags IsNot Nothing)
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.ApplyCatalogAttributesToItems", ex)
            End Try
        End Sub

        Public Sub New(Optional initialImagePath As String = Nothing, Optional initialFolderPath As String = Nothing)
            Settings = New SettingsViewModel(Me)
            ' Die Rueckfrage nach fehlenden Modellen, fuer Stellen ohne eigenen Weg hierher.
            ModelRequestService.Handler = Function(feature, keys) Settings.RequestModelsAsync(feature, keys)
            AddHandler Settings.PropertyChanged,
                Sub(s, e)
                    If e.PropertyName = NameOf(SettingsViewModel.IsUpdateAvailable) Then
                        Me.RaisePropertyChanged(NameOf(IsUpdateAvailable))
                        Me.RaisePropertyChanged(NameOf(IsUpdateNoticeVisible))
                    ElseIf e.PropertyName = NameOf(SettingsViewModel.AvailableVersion) Then
                        Me.RaisePropertyChanged(NameOf(AvailableVersion))
                    End If
                End Sub
            People = New PeopleViewModel(Me)
            Merge = New MergeViewModel(Me)
            Panorama = New PanoramaViewModel(Me)
            ' Zwischenordner abgestuerzter Sitzungen still wegraeumen; juengere als ein Tag bleiben, sie
            ' koennen einer zweiten laufenden Anwendung gehoeren.
            Task.Run(Function() MergeViewModel.DeleteStaleWorkFolders(TimeSpan.FromDays(1)))
            Gallery = New GalleryViewModel(Me)
            Viewer = New ViewerViewModel(Me)
            Editor = New EditorViewModel(Me)
            WatchWindowTitleFacts()
            ' Bewertung, Favorit und Etikett: wer sie auch setzt, alle Ansichten ziehen nach.
            AddHandler LibraryService.Instance.AttributesChanged, AddressOf OnCatalogAttributesChanged
            ' Das Anmeldefenster (MainWindowViewModelLock.vb).
            InitializeAppLock()

            ' Gleich zu Anfang klarstellen, wer vorne steht: der Setter von CurrentMode meldet es
            ' danach bei jedem Wechsel, aber ein Start in der Galerie wechselt nichts.
            UpdateInfoPanelActivation()

            ' Ein waehrend der Sitzung geladenes Modell soll auch hier ankommen: die Auswahl zum
            ' Hochskalieren liest den Bestand und haette ihn sonst bis zum Neustart als leer in
            ' Erinnerung. Der Editor meldet sich selbst an, siehe dort.
            AddHandler AiModelService.InventoryChanged,
                Sub(s, e)
                    Dispatcher.UIThread.Post(
                        Sub()
                            Me.RaisePropertyChanged(NameOf(IsDialogUpscaleAvailable))
                            Me.RaisePropertyChanged(NameOf(DialogUpscaleModelOptions))
                            ' Gesichtsmodell und Ortstabelle entscheiden ueber zwei Filterknoepfe.
                            Gallery?.RefreshModelFeatures()
                        End Sub)
                End Sub

            ' Katalog- und Einstellungsfehler werden im Fenster angezeigt: die ausloesende Ansicht
            ' muss nicht die Galerie sein, und mehrere Meldungen bleiben bis zum Schliessen stehen.
            ' Ein Stapel ueber viele Dateien meldet JEDE einzeln; gesammelt wird deshalb kurz und
            ' zu EINER Zeile zusammengefasst (ReportCatalogSidecarFailures).
            AddHandler LibraryService.CatalogSidecarNotWritten,
                Sub(s, path)
                    SyncLock _pendingCatalogSidecarFailures
                        _pendingCatalogSidecarFailures.Add(path)
                        If _catalogSidecarFlushScheduled Then Return
                        _catalogSidecarFlushScheduled = True
                    End SyncLock
                    Task.Delay(400).ContinueWith(
                        Sub(t) Dispatcher.UIThread.Post(AddressOf ReportCatalogSidecarFailures),
                        TaskScheduler.Default)
                End Sub

            ' Eine Einstellung, die nicht auf die Platte kam, galt bisher still als gespeichert und
            ' war nach dem Neustart weg. Der Stand bleibt vorgemerkt; gesagt wird es hier.
            AddHandler AppSettingsService.WriteFailed,
                Sub(s, e)
                    Dispatcher.UIThread.Post(
                        Sub()
                            ReportFileWarning(LocalizationService.T("Die Einstellungen ließen sich nicht speichern"))
                        End Sub)
                End Sub

            ' Eine unlesbare Ablage, die beiseitegelegt wurde: einmal sichtbar, mit dem Ort der
            ' Sicherung (zum Kopieren in der Warnung) und dem Hinweis auf die Vorgaben. Was vor dem
            ' Fenster oder in einem frueheren Lauf entstand, liegt vermerkt bereit und kommt mit
            ' dem ersten Durchgang; was spaeter entsteht, meldet SetAsideFileNotices hierher.
            SetAsideFileNotices.SetListener(Sub() Dispatcher.UIThread.Post(AddressOf ReportSetAsideFiles))
            FpxService.SetUnfittingStageListener(Sub(path) Dispatcher.UIThread.Post(Sub() ReportUnfittingWorkingImage(path)))
            Dispatcher.UIThread.Post(AddressOf ReportSetAsideFiles)

            ' Ein Stapel-Umbenennen, das ein Absturz oder eine getrennte Freigabe unterbrach: im
            ' Hintergrund nachholen und danach sagen, was geschah.
            BatchRenameTransaction.StartRecovery(Sub(message) Dispatcher.UIThread.Post(Sub() ReportFileWarning(message)))

            DialogConfirmCommand = ReactiveCommand.Create(Sub() ConfirmDialog())
            DismissFileWarningCommand = ReactiveCommand.Create(Sub() FileWarning = "")
            DialogCancelCommand = ReactiveCommand.Create(Sub() CancelDialog())
            DialogSecondaryCommand = ReactiveCommand.Create(Sub() CompleteDialog("Secondary"))
            DialogSkipCommand = ReactiveCommand.Create(Sub() SkipDialog())
            DialogRenameCommand = ReactiveCommand.Create(Sub() RenameConflictDialog())
            SetDialogWatermarkAnchorCommand = ReactiveCommand.Create(Of String)(Sub(anchor) DialogWatermarkAnchor = anchor)
            DialogSkipAllCommand = ReactiveCommand.Create(Sub() CompleteDialog("SkipAll"))
            DialogOverwriteAllCommand = ReactiveCommand.Create(Sub() CompleteDialog("OverwriteAll"))
            CancelBusyOverlayCommand = ReactiveCommand.Create(Sub() RequestBusyOverlayCancel())

            If Not String.IsNullOrEmpty(initialImagePath) Then
                OpenInitialImage(initialImagePath)
            ElseIf Not String.IsNullOrEmpty(initialFolderPath) Then
                OpenInitialFolder(initialFolderPath)
            Else
                OpenStartupWithoutImage()
            End If

            ' GANZ ZUM SCHLUSS und selbst nochmal verzoegert (siehe StartupDelayMilliseconds): der
            ' Lauf soll dem Start nicht die Platte wegnehmen, waehrend Ordnerbaum und erste Kacheln
            ' entstehen. Ohne eingetragene Ordner oder mit abgeschaltetem Schalter tut er nichts.
            CatalogIndex.StartAfterStartupIfConfigured()
            ' Der regelmaessige Lauf, falls eingestellt. Er wartet, solange hier ein Bild geoeffnet
            ' wird, ein Stapel oder Export laeuft (dieselbe Anzeige, BeginBusyOverlay) oder die
            ' Einstellungen aufraeumen.
            CatalogIndex.IsForegroundBusy = Function() _documentOpenInFlight OrElse
                                                       (Settings IsNot Nothing AndAlso Settings.Cleanup.IsRunning)
            CatalogIndex.ApplyRepeatInterval()
            ' Vorschaubilder und Katalogzeilen aus versteckten Ordnern weg, solange sie nicht
            ' angezeigt werden. Sofort im Hintergrund: so kommt es vor dem verzoegerten Index dran.
            HiddenFolderCleanup.StartAfterStartupIfNeeded()
            ' Kameranamen aus frueheren Fassungen (aufgefuellte Marke, doppelte Marke) in die
            ' heutige Form, damit dieselbe Kamera nur einmal in Filtern und Suche steht.
            Dim cameraNames = Task.Run(Sub()
                                           Try
                                               Dim rows = LibraryService.Instance.NormalizeCameraNames()
                                               If rows > 0 Then DiagnosticLogService.LogAlways("Library.CameraNames", $"{rows} camera names rewritten")
                                           Catch ex As Exception
                                               DiagnosticLogService.LogException("Library.CameraNames", ex)
                                           End Try
                                       End Sub)
        End Sub

        ''' <summary>Der Katalogindex - EIN Zustand fuer beide Anzeigeorte, Einstellungen und
        ''' Fusszeile der Galerie.</summary>
        Public ReadOnly Property CatalogIndex As New CatalogIndexViewModel()

        ''' <summary>Die Gesichtssuche ueber dieselben ueberwachten Ordner. Eigener Lauf, eigener
        ''' Zustand: er dauert ein Vielfaches und wird getrennt gestartet und angehalten.</summary>
        Public ReadOnly Property FaceIndex As New FaceIndexViewModel()

        ''' <summary>Start ohne Bildparameter - Einstellung „Start ohne Bilddatei".
        ''' Die Galerie wird IMMER aufgebaut, auch wenn Betrachter oder Editor nach vorn kommen:
        ''' sonst führte „Zurück zur Galerie" in eine leere Ansicht.</summary>
        Private Sub OpenStartupWithoutImage()
            OpenStartupGallery()
            CurrentMode = AppMode.Gallery

            Select Case AppSettingsService.NormalizeStartupNoImageMode(AppSettingsService.Load().StartupNoImageMode)
                Case "Viewer"
                    ' Ein Betrachter ohne Bild wäre eine leere Fläche - deshalb das erste Bild des
                    ' Startordners öffnen. Ist dort keins (oder zeigt der Start auf Immich), bleibt
                    ' es bei der Galerie.
                    Dim resolved = ResolveStartupFolder()
                    If Not String.IsNullOrEmpty(resolved.ImmichTarget) Then Return
                    Dim paths = Gallery.GetFolderImagePaths(resolved.LocalFolder)
                    If paths.Count = 0 Then Return
                    Viewer.OpenImage(paths(0), paths)
                    CurrentMode = AppMode.Viewer

                Case "Editor"
                    ' Kein OpenImageAsync: der Editor zeigt seinen Platzhalter (HasDocument = False),
                    ' und der Neu-Dialog legt sich darüber. Der Dialog wird nachgelagert geöffnet,
                    ' weil die EditorView im Konstruktor noch nicht realisiert ist.
                    CurrentMode = AppMode.Editor
                    Dispatcher.UIThread.Post(Sub() Editor?.ShowNewDocumentDialog(), DispatcherPriority.Background)
            End Select
        End Sub

        ''' <summary>Der Baustein wird in "... bevor du {0}?" eingesetzt und muss deshalb in der
        ''' ZWEITEN PERSON stehen: "den Betrachter oeffnest", nicht "den Betrachter zu oeffnen".
        ''' Sonst steht dort "bevor du den Betrachter zu oeffnen?", und in der englischen Fassung
        ''' "before you to open the viewer?". Dasselbe gilt fuer den Baustein des Betrachters.</summary>
        Private Async Function ConfirmEditorLeaveAsync(actionDescription As String) As Task(Of Boolean)
            If Editor Is Nothing OrElse Not Editor.HasUnsavedChanges Then Return True
            Return Await Editor.ConfirmSaveBeforeLeavingAsync(actionDescription)
        End Function

        ''' <summary>Speichert der Betrachter gerade einen Zuschnitt, wartet jeder Weg, der ihm das Bild
        ''' oder die Ansicht nimmt, bis das fertig ist.</summary>
        Private Function WaitForViewerCropAsync() As Task
            Return If(Viewer?.WaitForCropSaveAsync(), Task.CompletedTask)
        End Function

        ''' <summary>Holt einen Aufruf nach, der waehrend des Speicherns kam, wenn der Betrachter dann
        ''' noch vorne steht.</summary>
        Private Async Sub RunAfterViewerCropSave(action As Action)
            Try
                Await WaitForViewerCropAsync()
                If CurrentMode = AppMode.Viewer Then action()
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.RunAfterViewerCropSave", ex)
            End Try
        End Sub

        Private Async Function ConfirmViewerLeaveAsync(actionDescription As String) As Task(Of Boolean)
            If CurrentMode <> AppMode.Viewer OrElse Viewer Is Nothing Then Return True
            Return Await Viewer.ConfirmPendingRotationAsync(actionDescription)
        End Function

        ''' <summary>Bilder im Betrachter nebeneinander vergleichen: zwei, oder ab drei in vier
        ''' Feldern (ViewerViewModel.OpenCompare). Derselbe Weg wie beim normalen Oeffnen, nur mit
        ''' mehreren Eintraegen - inklusive der Rueckfragen, die ein ungespeichertes Rezept oder
        ''' eine offene Drehung sonst still verwerfen wuerden.</summary>
        Public Async Sub OpenCompareInViewer(entries As System.Collections.Generic.IReadOnlyList(Of String),
                                             Optional allPaths As System.Collections.Generic.List(Of String) = Nothing,
                                             Optional cacheScopeId As String = Nothing,
                                             Optional cacheScopeName As String = Nothing)
            Try
                If entries Is Nothing OrElse entries.Count < 2 OrElse String.IsNullOrWhiteSpace(entries(0)) Then Return
                Dim firstEntry = entries(0)
                Await WaitForViewerCropAsync()
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("den Viewer öffnest") Then Return
                End If
                If CurrentMode = AppMode.Viewer AndAlso Viewer IsNot Nothing AndAlso
                   Not String.Equals(Viewer.CurrentImagePath, firstEntry, PathIdentity.Comparison) Then
                    If Not Await ConfirmViewerLeaveAsync("ein anderes Bild öffnest") Then Return
                End If
                Viewer.OpenCompare(entries, allPaths, cacheScopeId, cacheScopeName)
                CurrentMode = AppMode.Viewer
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenCompareInViewer", ex)
            End Try
        End Sub

        ''' <summary>Zwei bis vier Ordner im Ordnervergleich oeffnen: je Ordner eine Flaeche, nur
        ''' Bilder, deren Name in allen vorkommt (ViewerViewModelFolderCompare.vb). Die Ordner
        ''' werden im Hintergrund gelesen. Gibt es keinen gemeinsamen Namen, sagt eine Meldung das,
        ''' statt dass der Klick wortlos nichts tut.</summary>
        Public Async Sub OpenFolderCompareInViewer(folders As System.Collections.Generic.IReadOnlyList(Of String))
            Try
                If folders Is Nothing OrElse folders.Count < FolderCompareGroups.MinFolders OrElse
                   folders.Count > FolderCompareGroups.MaxFolders Then Return
                Await WaitForViewerCropAsync()
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("den Viewer öffnest") Then Return
                End If
                If CurrentMode = AppMode.Viewer AndAlso Viewer IsNot Nothing Then
                    If Not Await ConfirmViewerLeaveAsync("ein anderes Bild öffnest") Then Return
                End If
                Dim groups = Await Task.Run(Function() FolderCompareGroups.Build(folders))
                If groups.Count = 0 OrElse Not Viewer.OpenFolderCompare(folders, groups) Then
                    Await ShowMessageAsync(LocalizationService.T("Vergleichen"),
                                           LocalizationService.T("In den markierten Ordnern gibt es kein Bild, dessen Name in allen vorkommt."))
                    Return
                End If
                CurrentMode = AppMode.Viewer
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenFolderCompareInViewer", ex)
            End Try
        End Sub

        Public Async Sub OpenImageInViewer(imagePath As String, Optional allPaths As System.Collections.Generic.List(Of String) = Nothing, Optional bypassEditorPrompt As Boolean = False, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing)
            Await OpenImageInViewerAsync(imagePath, allPaths, bypassEditorPrompt, cacheScopeId, cacheScopeName)
        End Sub

        ''' <summary>Oeffnet ein Bild im Betrachter, mit den Rueckfragen davor. False, wenn es dabei blieb,
        ''' wo man war. <paramref name="deferFolderContext"/> wie bei ViewerViewModel.OpenImage: das Bild
        ''' zuerst, Nachbarn und Filmstreifen danach.</summary>
        Private Async Function OpenImageInViewerAsync(imagePath As String, Optional allPaths As System.Collections.Generic.List(Of String) = Nothing, Optional bypassEditorPrompt As Boolean = False, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional deferFolderContext As Boolean = False) As Task(Of Boolean)
            Try
                ' Der letzte Riegel fuer jeden Weg in den Betrachter: auf einem nicht erreichbaren
                ' Laufwerk gibt es nichts zu laden (Galerie offline, siehe OfflineVolumes), in einem
                ' Ordner, den es nicht mehr gibt, ebenso wenig (FolderListing).
                If RefuseCatalogOnlyPath(imagePath) Then Return False
                Await WaitForViewerCropAsync()
                If CurrentMode = AppMode.Editor AndAlso Not bypassEditorPrompt Then
                    If Not Await ConfirmEditorLeaveAsync("den Viewer öffnest") Then Return False
                End If
                ' Auch dasselbe Bild noch einmal: das Oeffnen setzt seine Drehung zurueck.
                If CurrentMode = AppMode.Viewer AndAlso
                   Viewer IsNot Nothing AndAlso
                   (Viewer.HasPendingRotationQuestion OrElse
                    Not String.Equals(Viewer.CurrentImagePath, imagePath, PathIdentity.Comparison)) Then
                    If Not Await ConfirmViewerLeaveAsync("ein anderes Bild öffnest") Then Return False
                End If
                ShowInViewer(imagePath, allPaths, cacheScopeId, cacheScopeName, deferFolderContext)
                Return True
            Catch ex As Exception
                ' Absicherung: der Aufrufer OpenImageInViewer ist ein Async Sub, eine Ausnahme landete
                ' dort beim Dispatcher und beendete den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.OpenImageInViewer", ex)
                Return False
            End Try
        End Function

        ''' <summary>Das Bild in den Betrachter und den Betrachter nach vorn, ohne Rueckfragen. Beim Start
        ''' mit einer Datei und hinter <see cref="OpenImageInViewerAsync"/>.</summary>
        Private Sub ShowInViewer(imagePath As String, Optional allPaths As System.Collections.Generic.List(Of String) = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional deferFolderContext As Boolean = False)
            Viewer.OpenImage(imagePath, allPaths, cacheScopeId, cacheScopeName, deferFolderContext)
            CurrentMode = AppMode.Viewer
        End Sub

        ''' <summary>Der letzte Riegel vor Betrachter und Editor: liegt die Datei auf einem nicht
        ''' erreichbaren Laufwerk oder in einem Ordner, den es nicht mehr gibt, steht der Grund in
        ''' der Statuszeile der Galerie, und es wird nichts geoeffnet.</summary>
        Private Function RefuseCatalogOnlyPath(path As String) As Boolean
            Dim missing As Boolean
            If OfflineVolumes.IsUnreachable(path) Then
                missing = False
            ElseIf FolderListing.IsInMissingFolder(path) Then
                missing = True
            Else
                Return False
            End If
            If Gallery IsNot Nothing Then Gallery.StatusText = FolderListing.ReasonText(missing)
            Return True
        End Function

        ''' <summary>Öffnet eine Immich-Sitzung im Betrachter: der Filmstreifen zeigt das ganze Album
        ''' (Pseudo-Pfade), das aktuelle Bild wird on-demand heruntergeladen.</summary>
        Public Async Sub OpenImmichViewer(startPseudoPath As String, sessionItems As System.Collections.Generic.List(Of Models.ImageItem), Optional immichAlbumId As String = Nothing)
            Try
                Await WaitForViewerCropAsync()
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("den Viewer öffnest") Then Return
                End If
                Viewer.OpenImmichSession(startPseudoPath, sessionItems, immichAlbumId)
                CurrentMode = AppMode.Viewer
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.OpenImmichViewer", ex)
            End Try
        End Sub

        Public Async Function OpenImageInEditor(path As String, Optional allPaths As System.Collections.Generic.List(Of String) = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional forceSaveAsOnly As Boolean = False, Optional immichAlbumId As String = Nothing, Optional nextcloudSource As Models.NextcloudOrigin = Nothing, Optional displayFileName As String = Nothing) As Task Implements IViewerHost.OpenImageInEditor
            ' EIN Oeffnen zur Zeit. Der zweite Klick auf dasselbe Bild - der, mit dem man nachhilft,
            ' weil scheinbar nichts passiert - startete sonst einen zweiten Decode neben dem ersten.
            ' Die Rueckfragen unten stehen bewusst INNERHALB der Sperre: sie gehoeren zum Oeffnen,
            ' und zwei Speicherabfragen uebereinander waeren das Gegenteil einer Hilfe.
            If _documentOpenInFlight Then Return
            ' Wie beim Betrachter: ohne erreichbares Laufwerk keine Datei, also kein Editor.
            If RefuseCatalogOnlyPath(path) Then Return
            _documentOpenInFlight = True
            Try
                If CurrentMode = AppMode.Editor AndAlso Not String.Equals(Editor?.CurrentImagePath, path, PathIdentity.Comparison) Then
                    If Not Await ConfirmEditorLeaveAsync("ein anderes Bild öffnest") Then Return
                End If
                If CurrentMode = AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("den Editor öffnest") Then Return
                End If
                ' SVG und die Bilder aus Malprogrammen (.kra, .ora) sind nur zum Ansehen da: wer sie
                ' im Editor oeffnen will (etwa ueber "Bild oeffnen" im leeren Editor, dessen Dialog
                ' jedes Format der Galerie anbietet), bekommt den Betrachter. Der Editor selbst lehnt
                ' sie ohnehin ab (EditorViewModel.OpenImageAsync).
                If EditorViewModel.IsViewOnlyDocument(path) AndAlso Viewer IsNot Nothing Then
                    Viewer.OpenImage(VariantKey.FileOf(path), allPaths, cacheScopeId, cacheScopeName)
                    CurrentMode = AppMode.Viewer
                    Return
                End If
                ' Erst NACH den Rueckfragen: solange ein Dialog offen steht, wird nichts geoeffnet,
                ' und eine Warteanzeige hinter der Frage waere schlicht falsch.
                BeginDocumentOpenIndicator()
                ' Kommt das Bild aus dem Betrachter, hat der es schon dekodiert: das Bild geht an den
                ' Editor, statt dass er die Datei ein zweites Mal liest. Nur voll aufgeloest und nie
                ' bei RAW (siehe DecodedImageHandoff); passt etwas nicht, dekodiert der Editor selbst.
                If CurrentMode = AppMode.Viewer AndAlso Viewer IsNot Nothing Then
                    Dim handed = Viewer.TakeFullSizeSourceForEditor(path)
                    If handed.Bitmap IsNot Nothing Then DecodedImageHandoff.Offer(path, handed.WriteTimeUtc, handed.Bitmap)
                End If
                ' Galerie und Betrachter treten schon jetzt zurueck, nicht erst mit dem Moduswechsel
                ' nach dem Decode. Sonst gilt ihre Info-Leiste waehrenddessen als sichtbar: der
                ' Doppelklick hat das Bild dort eben ausgewaehlt, und 300 ms spaeter baut sie ihr
                ' Analysebild ueber eine halbe Entwicklung derselben RAW. Die stand am Decode-Tor
                ' VOR dem Editor, der darauf wartete (im Protokoll bis 0,5 s), und gesehen hat das
                ' Analysebild niemand. Scheitert das Oeffnen, stellt Finally den Stand wieder her.
                ' VOR dem Vorbereiten der Editor-Ansicht: das haelt beim ersten Oeffnen den
                ' Anzeigefaden rund 1,4 s fest, und stand das Abtreten dahinter, rechnete das
                ' Analysebild in dieser Zeit ungestoert zu Ende (im Protokoll "fertig, aber nicht
                ' mehr gebraucht nach 1717 ms", der Editor wartete 400 ms am Decode-Tor).
                If CurrentMode <> AppMode.Editor Then
                    Gallery?.SetViewActive(False)
                    Viewer?.SetViewActive(False)
                End If
                ' ERST DAS OEFFNEN ANSTOSSEN, DANN DIE ANSICHT. OpenImageAsync laeuft synchron bis zu
                ' seinem ersten echten Warten: Rezept lesen, Objektivwahl, Felder zuruecksetzen, und
                ' bei einer RAW der Start des Decodes im Hintergrund (PreparePreviewSourceAsync). Erst
                ' danach kommt der Aufruf hierher zurueck, und das Fenster haengt die Editor-Ansicht
                ' unsichtbar ein (MainWindow.PrepareEditorView). Bauen und Einhaengen halten den
                ' Anzeigefaden beim ersten Oeffnen 0,6 bis 1,2 s fest; stand das Ereignis vor dem
                ' Aufruf, lief der Decode erst danach los, und die Zeit kam obendrauf. So laufen
                ' beide nebeneinander. Die Fortsetzung nach dem Decode wartet auf den Anzeigefaden,
                ' kommt also erst nach dem Einhaengen an; gezeigt wird weiter erst das fertige Bild.
                ' Ist das Oeffnen schon fertig (abgelehnt, ehe etwas zu rechnen war), braucht es
                ' keine Ansicht.
                Dim openClock = Diagnostics.Stopwatch.StartNew()
                Dim opening = Editor.OpenImageAsync(path, allPaths, cacheScopeId, cacheScopeName, forceSaveAsOnly, immichAlbumId, nextcloudSource,
                                                    displayFileName:=displayFileName)
                If CurrentMode <> AppMode.Editor AndAlso Not opening.IsCompleted Then RaiseEvent EditorViewWanted(Me, EventArgs.Empty)
                Dim opened = Await opening
                ' Mit dem Bau der Ansicht: "Editor oeffnen: gesamt" beginnt erst in OpenImageAsync.
                PerformanceTraceService.Record("Editor oeffnen: mit Ansicht", openClock.ElapsedMilliseconds)
                If Not opened Then Return
                CurrentMode = AppMode.Editor
            Finally
                ' Nicht genommen (der Editor lehnte das Oeffnen ab oder las das Bild woanders her):
                ' nichts davon bleibt liegen.
                DecodedImageHandoff.Clear()
                _documentOpenInFlight = False
                EndDocumentOpenIndicator()
                If CurrentMode <> AppMode.Editor Then
                    RaiseEvent EditorViewNotNeeded(Me, EventArgs.Empty)
                    UpdateInfoPanelActivation()
                End If
            End Try
        End Function

        ''' <summary>Ein Oeffnen im Editor laeuft: das Fenster darf die Editor-Ansicht schon
        ''' unsichtbar vorbereiten (MainWindow.PrepareEditorView). Ausgeloest erst, nachdem
        ''' EditorViewModel.OpenImageAsync den Decode angestossen hat, damit beides nebeneinander
        ''' laeuft.</summary>
        Public Event EditorViewWanted As EventHandler

        ''' <summary>Das Oeffnen endete, ohne in den Editor zu wechseln: eine vorbereitete Ansicht
        ''' wird wieder ausgeblendet.</summary>
        Public Event EditorViewNotNeeded As EventHandler

        Public Sub OpenSettings() Implements IEditorHost.OpenSettings
            OpenSettingsAt("")
        End Sub

        ''' <summary>Oeffnet die Einstellungen an einer bestimmten Zeile (Kennung aus SettingsCatalog);
        ''' leer oeffnet sie wie gewohnt. Bleibt der Nutzer bei der Rueckfrage im Editor, verfaellt der
        ''' Wunsch.</summary>
        Public Async Sub OpenSettingsAt(entryId As String)
            Try
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("die Einstellungen öffnest") Then Return
                End If
                If CurrentMode = AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("die Einstellungen öffnest") Then Return
                End If
                If CurrentMode <> AppMode.Settings Then
                    ' Personenverwaltung und Einstellungen sind Geschwister mit demselben
                    ' Rückweg. Beim Sprung People -> Settings darf der ursprüngliche Modus
                    ' (z.B. Galerie) nicht durch People überschrieben werden, sonst führt
                    ' "Fertig" wieder in die Personenverwaltung zurück.
                    If CurrentMode <> AppMode.People Then
                        _previousModeBeforeSettings = CurrentMode
                    End If
                    Settings?.BeginEditSession()
                End If
                Settings?.RefreshThumbnailCacheFolders()
                ' Keine Abfrage nach einer neueren Fassung: die lief beim Start (siehe
                ' SettingsViewModel.BeginUpdateCheck), die Einstellungen zeigen deren Ergebnis.
                CurrentMode = AppMode.Settings
                Settings?.RequestEntry(entryId)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.OpenSettings", ex)
            End Try
        End Sub

        ''' <summary>Oeffnet die Personenverwaltung. Eigener Bereich neben den Einstellungen, mit
        ''' demselben Rueckweg: geschlossen wird dorthin, wo man herkam.
        '''
        ''' Die Wand wird beim Oeffnen aufgebaut - die Abfrage kostet nichts, die Gesichter kommen
        ''' im Hintergrund nach. Ein Bereich, der erst nach einem Knopfdruck etwas zeigt, sieht beim
        ''' ersten Blick aus, als gaebe es nichts.</summary>
        Public Async Sub OpenPeople()
            Try
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("die Personen öffnest") Then Return
                End If
                If CurrentMode = AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("die Personen öffnest") Then Return
                End If
                If CurrentMode <> AppMode.People AndAlso CurrentMode <> AppMode.Settings Then
                    _previousModeBeforeSettings = CurrentMode
                End If
                People?.RefreshPeople()
                CurrentMode = AppMode.People
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenPeople", ex)
            End Try
        End Sub

        ''' <summary>Das offene Bild nach der Rueckkehr aus den Einstellungen neu laden. WAS dabei
        ''' wiederhergestellt wird, entscheidet der Editor selbst - nur dort sind Filmstreifen und
        ''' Cache-Bereich bekannt.
        '''
        ''' Async Sub mit eigenem Fang: eine Ausnahme in einem Async Sub landet sonst beim
        ''' Dispatcher und beendet den Prozess - dieselbe Absicherung wie bei den uebrigen
        ''' Moduswechseln hier.</summary>
        Private Async Sub ReloadEditorDocumentAfterSettings()
            Try
                If Editor Is Nothing Then Return
                Await Editor.ReloadCurrentDocumentAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.ReloadEditorAfterSettings", ex)
            End Try
        End Sub

        Public Sub CloseSettings()
            ' Die ueberwachten Ordner koennen sich gerade geaendert haben, und sie sind zugleich die
            ' zusaetzlichen Anfaenge im Ordnerbaum. Der Abgleich laesst alles Aufgeklappte stehen.
            Gallery?.SyncExtraFolderRoots()
            CurrentMode = _previousModeBeforeSettings
        End Sub

        ''' <summary>Oeffnet die Arbeitsflaeche zum Zusammenfuegen mit den Aufnahmen. Haelt sie noch ein
        ''' Ergebnis oder einen Lauf (auch verdeckt, etwa hinter den Einstellungen verlassen), fragt sie
        ''' vorher nach.</summary>
        Friend Async Function OpenMergeAsync(kind As MergeKind, paths As List(Of String), firstSource As String) As Task
            If Merge Is Nothing Then Return
            If Merge.NeedsLeaveConfirmation AndAlso Not Await Merge.ConfirmLeaveAsync() Then Return
            If IsReturnTarget(CurrentMode) Then _previousModeBeforeMerge = CurrentMode
            Await Merge.LoadAsync(kind, paths, firstSource)
            CurrentMode = AppMode.Merge
        End Function

        ''' <summary>Oeffnet die Arbeitsflaeche aus einem gespeicherten Ergebnis mit Arbeitsstand (Stufe V5).
        ''' Traegt die Datei keinen oder einen kaputten Arbeitsstand, bleibt alles, wie es ist, und die
        ''' Statuszeile der Galerie sagt es.</summary>
        Friend Async Function OpenMergeSessionAsync(resultPath As String) As Task
            If Merge Is Nothing OrElse String.IsNullOrEmpty(resultPath) Then Return
            Dim read = Await Task.Run(Function() MergeSessionFile.Read(resultPath))
            If read.Status <> MergeSessionReadStatus.Ok OrElse read.Session Is Nothing Then
                If Gallery IsNot Nothing Then
                    Gallery.StatusText = If(read.Status = MergeSessionReadStatus.Corrupt,
                        LocalizationService.T("Der Arbeitsstand in dieser Datei ist beschädigt und lässt sich nicht lesen."),
                        LocalizationService.T("Diese Datei trägt keinen Arbeitsstand des Zusammenfügens."))
                End If
                Return
            End If
            If Merge.NeedsLeaveConfirmation AndAlso Not Await Merge.ConfirmLeaveAsync() Then Return
            If IsReturnTarget(CurrentMode) Then _previousModeBeforeMerge = CurrentMode
            Await Merge.LoadSessionAsync(resultPath, read)
            CurrentMode = AppMode.Merge
        End Function

        ''' <summary>Verlaesst die Arbeitsflaeche in den Editor, mit dem gespeicherten Ergebnis. Der
        ''' Filmstreifen zeigt den Ordner der Galerie, das Ergebnis hinter der ersten Aufnahme; steht dort ein
        ''' anderer Ordner, nur das Ergebnis. Nimmt der Editor die Datei nicht, geht es zurueck wie sonst.</summary>
        Friend Async Function OpenMergeResultInEditorAsync(path As String, firstSource As String) As Task
            Await OpenResultInEditorAsync(path, firstSource)
            If CurrentMode = AppMode.Merge Then CloseMerge()
        End Function

        Private Async Function OpenResultInEditorAsync(path As String, firstSource As String) As Task
            Dim siblings = If(Gallery?.EditablePathsOf(IO.Path.GetDirectoryName(path)), New List(Of String)())
            If Not siblings.Contains(path, PathIdentity.Comparer) Then
                Dim index = siblings.FindIndex(Function(p) PathIdentity.Comparer.Equals(p, firstSource))
                siblings.Insert(If(index >= 0, index + 1, siblings.Count), path)
            End If
            Await OpenImageInEditor(path, siblings, Gallery?.CurrentThumbnailCacheScopeId, Gallery?.CurrentThumbnailCacheScopeName)
        End Function

        ''' <summary>Zurueck aus der Arbeitsflaeche dorthin, woher man kam (die Galerie).</summary>
        Friend Sub CloseMerge()
            CurrentMode = If(_previousModeBeforeMerge = AppMode.Merge, AppMode.Gallery, _previousModeBeforeMerge)
        End Sub

        ''' <summary>Oeffnet die Ansicht fuer ein Panorama mit den Aufnahmen und beginnt die Vorschau. Haelt sie
        ''' noch ein Ergebnis oder einen vollen Lauf, fragt sie vorher nach.</summary>
        Friend Async Function OpenPanoramaAsync(paths As List(Of String), firstSource As String) As Task
            If Panorama Is Nothing Then Return
            If Panorama.NeedsLeaveConfirmation AndAlso Not Await Panorama.ConfirmLeaveAsync() Then Return
            If IsReturnTarget(CurrentMode) Then _previousModeBeforePanorama = CurrentMode
            If Not Await Panorama.LoadAsync(paths, firstSource) Then Return
            CurrentMode = AppMode.Panorama
            Panorama.StartRun(preview:=True)
        End Function

        ''' <summary>Fuehrt der Rueckweg aus einer Ansicht zum Zusammenfuegen hierher? Nicht in eine zweite solche
        ''' Ansicht und nicht in Einstellungen oder Personenverwaltung.</summary>
        Private Shared Function IsReturnTarget(mode As AppMode) As Boolean
            Return mode <> AppMode.Merge AndAlso mode <> AppMode.Panorama AndAlso mode <> AppMode.Settings AndAlso mode <> AppMode.People
        End Function

        ''' <summary>Wie <see cref="OpenMergeResultInEditorAsync"/>, aus der Ansicht des Panoramas.</summary>
        Friend Async Function OpenPanoramaResultInEditorAsync(path As String, firstSource As String) As Task
            Await OpenResultInEditorAsync(path, firstSource)
            If CurrentMode = AppMode.Panorama Then ClosePanorama()
        End Function

        ''' <summary>Zurueck aus der Ansicht des Panoramas dorthin, woher man kam (die Galerie).</summary>
        Friend Sub ClosePanorama()
            CurrentMode = _previousModeBeforePanorama
        End Sub

        ''' <summary>Zurueck aus Einstellungen oder Personenverwaltung an die Stelle, von der aus
        ''' geoeffnet wurde. Beide teilen sich denselben Merker: man ist immer nur in einem von
        ''' beiden, und von einem zum anderen zu wechseln soll den Rueckweg nicht verlieren.</summary>
        Public Sub CloseSecondaryMode()
            Gallery?.SyncExtraFolderRoots()
            CurrentMode = _previousModeBeforeSettings
        End Sub

        ''' <summary>Aus Betrachter oder Editor zur Galerie wechseln und dort alle Bilder mit diesem
        ''' Stichwort zeigen. Bewusst OHNE den Umweg ueber den Ordner des aktuellen Bildes: das Ziel
        ''' ist der ganze Bestand, nicht der Ort, an dem man gerade stand.</summary>
        Public Async Sub OpenTagSearchInGallery(tag As String) Implements IViewerHost.OpenTagSearchInGallery, IEditorHost.OpenTagSearchInGallery
            Try
                If String.IsNullOrWhiteSpace(tag) OrElse Gallery Is Nothing Then Return
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("zur Galerie wechselst") Then Return
                End If
                If CurrentMode = AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("zur Galerie wechselst") Then Return
                End If
                CurrentMode = AppMode.Gallery
                Gallery.OpenTagSearch(tag)
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenTagSearchInGallery", ex)
            End Try
        End Sub

        Public Async Sub BackToGallery(Optional sourcePath As String = Nothing) Implements IViewerHost.BackToGallery
            Try
                If CurrentMode = AppMode.Editor Then
                    If Not Await ConfirmEditorLeaveAsync("zur Galerie wechselst") Then Return
                End If
                If CurrentMode = AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("zur Galerie wechselst") Then Return
                End If
                If String.IsNullOrEmpty(sourcePath) AndAlso Viewer IsNot Nothing Then
                    sourcePath = Viewer.CurrentItemPath
                End If

                If Not String.IsNullOrEmpty(sourcePath) Then
                    ' Der Schluessel einer zusaetzlichen Variante waehlt IHRE Kachel. Steht die nicht
                    ' in der Ansicht, geht es mit der Datei weiter: gesucht, geoeffnet und geprueft
                    ' wird ab hier der Pfad.
                    If Services.VariantKey.IsVariant(sourcePath) Then
                        If Gallery IsNot Nothing AndAlso Gallery.SelectImageInCurrentView(sourcePath) Then
                            CurrentMode = AppMode.Gallery
                            Return
                        End If
                        sourcePath = Services.VariantKey.FileOf(sourcePath)
                    End If
                    ' Nicht nur gespeicherte Suchen, auch ein normaler Ordner kann aktuell durch
                    ' Favoriten-, Bewertungs- oder Dateitypfilter eingeschränkt sein. Ist das Bild
                    ' bereits in dieser Ansicht, darf der Rückweg den Ordner nicht neu öffnen -
                    ' das wäre eine Navigation und würde die gerade aktive Filterauswahl löschen.
                    If Gallery IsNot Nothing AndAlso Gallery.SelectImageInCurrentView(sourcePath) Then
                        CurrentMode = AppMode.Gallery
                        Return
                    End If
                    ' Der Betrachter gibt bei einem Serverbild den Pfad der geholten KOPIE zurück. Ist
                    ' das Element in der Ansicht nicht (mehr) zu finden, darf daraus kein Ordnerwechsel
                    ' werden: der Nutzer stünde im Temp-Ordner der Kopien, den er nie geöffnet hat.
                    ' Dann lieber bleiben, wo die Galerie steht.
                    If LibraryService.IsServerTempPath(sourcePath) Then
                        CurrentMode = AppMode.Gallery
                        Return
                    End If
                    If IO.File.Exists(sourcePath) Then
                        Await Gallery.OpenFolderForImage(sourcePath)
                    ElseIf IO.Directory.Exists(sourcePath) Then
                        Gallery.SetInitialFolderNodeForPath(sourcePath)
                        Gallery.NavigateToFolder(sourcePath)
                    End If
                End If
                CurrentMode = AppMode.Gallery
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.BackToGallery", ex)
            End Try
        End Sub

        ''' <summary>Vollbild umschalten. Dieselbe Wirkung wie F11, aber aus einem Menue heraus
        ''' aufrufbar - Galerie, Betrachter und Editor teilen sich diesen einen Weg.</summary>
        Public Sub ToggleFullscreen() Implements IViewerHost.ToggleFullscreen, IEditorHost.ToggleFullscreen
            If IsFullscreen Then ExitFullscreen() Else EnterFullscreen()
        End Sub

        ''' <summary>In den Editor wechseln und dort den Dialog fuer ein neues Bild oeffnen.
        ''' Aus Galerie und Betrachter gab es dafuer bisher keinen Weg.</summary>
        Public Sub ShowNewDocumentDialog() Implements IViewerHost.ShowNewDocumentDialog, IEditorHost.ShowNewDocumentDialog
            If CurrentMode = AppMode.Viewer AndAlso Viewer IsNot Nothing AndAlso Viewer.IsSavingCrop Then
                RunAfterViewerCropSave(AddressOf ShowNewDocumentDialog)
                Return
            End If
            CurrentMode = AppMode.Editor
            Editor?.ShowNewDocumentDialogCommand.Execute(Nothing)
        End Sub

        Public Sub EnterFullscreen() Implements IViewerHost.EnterFullscreen
            Try
                If CurrentMode = AppMode.Viewer AndAlso Viewer IsNot Nothing AndAlso Viewer.IsSavingCrop Then
                    RunAfterViewerCropSave(Sub() If Not IsFullscreen Then EnterFullscreen())
                    Return
                End If
                If CurrentMode = AppMode.Gallery AndAlso Gallery.SelectedItem IsNot Nothing AndAlso Gallery.SelectedItem.IsOffline Then
                    ' Galerie offline: das Vollbild ist der Betrachter, und der braucht die Datei.
                    Gallery.StatusText = GalleryViewModel.OfflineReasonText({Gallery.SelectedItem})
                    Return
                ElseIf CurrentMode = AppMode.Gallery AndAlso Gallery.SelectedItem IsNot Nothing AndAlso (Gallery.SelectedItem.IsImage OrElse Gallery.SelectedItem.IsVideoFile) Then
                    _previousModeBeforeFullscreen = AppMode.Gallery
                    If Gallery.SelectedItem.IsRemoteAsset Then
                        ' Ein Serverbild hat keine Datei unter seinem Pfad: es geht als Sitzung in den
                        ' Betrachter, wie bei einem Doppelklick.
                        If Not Gallery.OpenRemoteItemInViewer(Gallery.SelectedItem) Then Return
                        IsFullscreen = True
                        Return
                    End If
                    OpenImageInViewer(Gallery.SelectedItem.ItemPath, Gallery.Items.Where(Function(i) (i.IsImage OrElse i.IsVideoFile) AndAlso Not i.IsOffline).Select(Function(i) i.ItemPath).ToList(),
                                      cacheScopeId:=Gallery.CurrentThumbnailCacheScopeId, cacheScopeName:=Gallery.CurrentThumbnailCacheScopeName)
                ElseIf CurrentMode = AppMode.Editor AndAlso Editor.IsNewDocument Then
                    ' Ein nie gespeichertes neues Bild hat auf der Platte nur seine LEERE Temp-Datei -
                    ' Vollbild zeigte also eine leere Fläche und zöge den Betrachter in den Temp-Ordner.
                    ' Wie beim bildlosen Betrachter unten: nichts tun.
                    Return
                ElseIf CurrentMode = AppMode.Editor AndAlso Not String.IsNullOrEmpty(Editor.CurrentImagePath) Then
                    ' Das Vollbild ist nur eine andere Ansicht desselben Bildes, kein Verlassen der
                    ' Bearbeitung. Die Änderungen bleiben im Editor erhalten; der Viewer sperrt seine
                    ' Bildnavigation dafür über IsFullscreenNavigationLocked. Entscheidend ist die
                    ' Momentaufnahme der Editor-Szene: OpenImage allein dekodiert die Originaldatei
                    ' und würde damit alle noch nicht gespeicherten Änderungen unterschlagen.
                    _previousModeBeforeFullscreen = AppMode.Editor
                    Viewer.OpenEditorPreview(Editor.CurrentImagePath, Editor.CreateFullscreenPreviewSnapshot())
                    CurrentMode = AppMode.Viewer
                ElseIf CurrentMode = AppMode.Viewer AndAlso String.IsNullOrEmpty(Viewer.CurrentImagePath) Then
                    Return
                ElseIf CurrentMode = AppMode.Gallery Then
                    Return
                Else
                    _previousModeBeforeFullscreen = CurrentMode
                End If
                IsFullscreen = True
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.EnterFullscreen", ex)
            End Try
        End Sub

        Public Async Sub ExitFullscreen()
            Try
                If CurrentMode = AppMode.Viewer AndAlso _previousModeBeforeFullscreen <> AppMode.Viewer Then
                    If Not Await ConfirmViewerLeaveAsync("den Vollbildmodus verlässt") Then Return
                End If
                IsFullscreen = False
                Viewer.StopSlideshow()
                CurrentMode = _previousModeBeforeFullscreen
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.ExitFullscreen", ex)
            End Try
        End Sub

        ''' <summary>Der Start MIT einer Bilddatei (aus dem Dateimanager, von der Kommandozeile).
        '''
        ''' Betrachter und Editor zeigen EIN Bild - die Nachbarbilder werden dort nachgereicht, damit
        ''' das gewünschte Bild nicht auf das Lesen eines womöglich riesigen Ordners wartet. In der
        ''' Galerie geht das nicht: dort IST die Liste der Inhalt, ohne sie bliebe die Ansicht leer.</summary>
        Private Sub OpenInitialImage(imagePath As String)
            Select Case AppSettingsService.Load().StartupImageMode
                Case "Gallery"
                    ' Beim Programmstart: das Laden läuft an, die Auswahl setzt sich, sobald es fertig ist.
                    Dim ignored = Gallery.OpenFolderForImage(imagePath)
                    CurrentMode = AppMode.Gallery
                Case "Editor"
                    ' SVG und die Bilder aus Malprogrammen oeffnet der Editor nicht.
                    If EditorViewModel.IsViewOnlyDocument(imagePath) Then
                        ShowInViewer(imagePath, deferFolderContext:=True)
                    Else
                        Editor.OpenImage(imagePath, deferFolderContext:=True)
                        CurrentMode = AppMode.Editor
                    End If
                Case "Fullscreen"
                    _previousModeBeforeFullscreen = AppMode.Viewer
                    ShowInViewer(imagePath, deferFolderContext:=True)
                    IsFullscreen = True
                Case Else
                    ShowInViewer(imagePath, deferFolderContext:=True)
            End Select
        End Sub

        ''' <summary>Startet die Galerie unmittelbar in einem Ordner, der der Anwendung als
        ''' Kommandozeilenargument übergeben wurde. Anders als ein bildloser Start richtet sich
        ''' dieser Weg nicht nach der eingestellten Startansicht: der Ordner ist ein eindeutiger
        ''' Navigationswunsch.</summary>
        Private Sub OpenInitialFolder(folderPath As String)
            If String.IsNullOrWhiteSpace(folderPath) OrElse Not Directory.Exists(folderPath) Then
                OpenStartupWithoutImage()
                Return
            End If

            ShowFolderInGallery(folderPath)
        End Sub

        ''' <summary>Der Ordner in die Galerie und die Galerie nach vorn, ohne Rueckfragen. Beim Start mit
        ''' einem Ordner und hinter <see cref="OpenPathFromOutsideAsync"/>.</summary>
        Private Sub ShowFolderInGallery(folderPath As String)
            Gallery.SetInitialFolderNodeForPath(folderPath)
            Gallery.NavigateToFolder(folderPath)
            CurrentMode = AppMode.Gallery
        End Sub

        ''' <summary>Sorgt dafür, dass die Galerie auf einem ECHTEN Ordner steht, und zeigt sie an.
        ''' Gebraucht beim Verwerfen eines nie gespeicherten neuen Bildes: dessen Pfad zeigt in einen
        ''' Temp-Ordner, der als Ziel nicht taugt. Ein bereits geöffneter Ordner bleibt stehen - nur
        ''' wenn gar keiner da ist (Start MIT Bildparameter baut die Galerie nie auf), wird der
        ''' Startordner nachgeladen.</summary>
        Public Sub ShowGalleryAtRealFolder() Implements IEditorHost.ShowGalleryAtRealFolder
            Dim current = Gallery?.CurrentFolder
            If String.IsNullOrEmpty(current) OrElse
               current.StartsWith("immich://", StringComparison.OrdinalIgnoreCase) OrElse
               Not Directory.Exists(current) Then
                OpenStartupGallery()
            End If
            CurrentMode = AppMode.Gallery
        End Sub

        ''' <summary>Wohin die Galerie beim Start zeigt - nur ermittelt, nichts navigiert.
        ''' Herausgezogen, damit „Start ohne Bilddatei = Betrachter" denselben Ordner benutzt, statt
        ''' die Leiter (Letzter/Benutzerdefiniert/Immich/Bilder) ein zweites Mal nachzubauen.
        ''' Ein Immich-Ziel kommt zusätzlich zum lokalen Ordner zurück: der lokale Ordner ist dann
        ''' die Grundlage, die stehen bleibt, falls Immich nicht erreichbar ist.</summary>
        Private Function ResolveStartupFolder() As (LocalFolder As String, ImmichTarget As String)
            Dim settings = AppSettingsService.Load()
            Dim targetFolder As String = Nothing
            ' Mit festen Fotoordnern ist die erste Wurzel der Bilderordner (FolderRoots).
            Dim pictures = FolderRoots.PicturesFolder()

            Select Case AppSettingsService.NormalizeGalleryStartupFolderMode(settings.GalleryStartupFolderMode)
                Case "Last"
                    ' Auch ein Immich-Ziel (Alle Fotos/Album/Person/Ort) kann der zuletzt geöffnete
                    ' „Ordner" sein. Erst den Bilder-Ordner als Basis
                    ' laden, dann asynchron das Immich-Ziel öffnen - bei ausgeschaltetem/nicht
                    ' erreichbarem Immich bleibt so der Bilder-Ordner als Fallback stehen.
                    If If(settings.LastGalleryFolder, "").StartsWith("immich://", StringComparison.OrdinalIgnoreCase) Then
                        If ImmichService.IsConfigured Then Return (pictures, settings.LastGalleryFolder)
                    ElseIf If(settings.LastGalleryFolder, "").StartsWith("nextcloud://", StringComparison.OrdinalIgnoreCase) Then
                        If NextcloudService.IsConfigured Then Return (pictures, settings.LastGalleryFolder)
                    ElseIf Directory.Exists(settings.LastGalleryFolder) Then
                        targetFolder = settings.LastGalleryFolder
                    End If
                Case "Custom"
                    If Directory.Exists(settings.GalleryStartupCustomFolder) Then
                        targetFolder = settings.GalleryStartupCustomFolder
                    End If
                Case "Immich"
                    ' Fester Start in Immich „Alle Fotos" (Einstellungsdialog)
                    ' - gleiche Mechanik wie der Letzter-Ordner-Fall.
                    If ImmichService.IsConfigured Then Return (pictures, "immich://all")
                Case "Nextcloud"
                    If NextcloudService.IsConfigured Then Return (pictures, "nextcloud://all")
            End Select

            ' Ein gemerkter oder eingestellter Ordner ausserhalb der festen Fotoordner zaehlt nicht.
            If String.IsNullOrEmpty(targetFolder) OrElse Not Directory.Exists(targetFolder) OrElse
               Not FolderRoots.Allows(targetFolder) Then
                targetFolder = pictures
            End If
            Return (targetFolder, Nothing)
        End Function

        Private Sub OpenStartupGallery()
            Dim resolved = ResolveStartupFolder()

            If Not String.IsNullOrEmpty(resolved.LocalFolder) AndAlso Directory.Exists(resolved.LocalFolder) Then
                Gallery.SetInitialFolderNodeForPath(resolved.LocalFolder)
                Gallery.NavigateToFolder(resolved.LocalFolder)
            End If

            ' Das Startziel kann von JEDER Serverquelle kommen - unterschieden wird am Schema.
            ' Der Normalfall ist KEIN Serverziel, das Feld ist dann Nothing: erst absichern, dann
            ' fragen.
            If If(resolved.ImmichTarget, "").StartsWith("nextcloud://", StringComparison.OrdinalIgnoreCase) Then
                Dim ignored = Gallery.OpenNextcloudStartupTargetAsync(resolved.ImmichTarget)
            ElseIf Not String.IsNullOrEmpty(resolved.ImmichTarget) Then
                Dim ignored = Gallery.OpenImmichStartupTargetAsync(resolved.ImmichTarget)
            End If
        End Sub

        Public Sub RefreshThemeBindings()
            Me.RaisePropertyChanged(NameOf(IsLightLogoVisible))
            Me.RaisePropertyChanged(NameOf(IsDarkLogoVisible))
        End Sub

        ''' <summary>Wo die Fensterknoepfe sitzen und in welcher Reihenfolge. Keine Bindung im XAML,
        ''' sondern das Signal fuer MainWindow: daran haengen Ausrichtung, Rand, die Reihenfolge der
        ''' Knoepfe und die Seite des Logos - das laesst sich nicht an eine einzelne Eigenschaft
        ''' binden. Dieselbe Bauart wie die Fensterdekoration auf macOS.</summary>
        Public ReadOnly Property WindowButtonLayout As WindowButtonLayout
            Get
                Return WindowButtonSideService.Resolve(AppSettingsService.Load().WindowButtonsSide)
            End Get
        End Property

        ''' Die Seite wurde in den Einstellungen umgestellt - das Fenster soll die Knoepfe umsetzen.
        Public Sub RefreshWindowButtonsSide()
            Me.RaisePropertyChanged(NameOf(WindowButtonLayout))
        End Sub

        Public Sub RefreshLayoutBindings()
            ' Runde Ecken und Rahmen der Kacheln: eine Einstellung fuer die Galerie, eine fuer den
            ' Filmstreifen. Beide sind nur gelesene Eigenschaften - ohne diese Meldungen bliebe die
            ' Aenderung bis zum naechsten Neuaufbau der Ansicht unsichtbar.
            ' DER KACHELABSTAND GEHOERT HIER NICHT HIN. Er laesst die ganze Kacheltabelle der
            ' Fotowand neu bauen, und dieser Weg hier laeuft bei JEDER Layout-Einstellung - auch bei
            ' Fusszeilen und dem Rahmen des Filmstreifens, die mit dem Abstand nichts zu tun haben.
            ' Bei einem grossen Ordner waere das jedes Mal ein Neuaufbau fuer nichts. Den Abstand
            ' meldet allein sein eigener Setter (SettingsViewModel.GalleryTileGap).
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.TilesAreFlat))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.TileBadgesOnHover))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.TileImageCornerRadius))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.TileImageStretch))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.TileListImageCornerRadius))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.FilmstripTilesAreFlat))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.FilmstripTilesKeepAspect))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripTilesKeepAspect))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripTilesKeepAspect))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.FilmstripTileMargin))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripTileMargin))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripTileMargin))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.FilmstripImageCornerRadius))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.ShowFilmstripItemBadges))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.ShowFilmstripPickBadge))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.ShowFilmstripEditedBadge))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.ShowFilmstripEditedBadge))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ShowFilmstripEditedBadge))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripKeepSelectionCentered))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripKeepSelectionCentered))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripTilesAreFlat))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripImageCornerRadius))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripTilesAreFlat))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripImageCornerRadius))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.ShowFilmstrip))
            ' Die Seite des Streifens: die Ansichten haengen die Liste daraufhin um
            ' (FilmstripPlacement), die Kacheln wechseln Breite und Abstand.
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.FilmstripPosition))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.IsFilmstripVertical))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.FilmstripPosition))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsFilmstripVertical))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.ShowFilmstripItemBadges))
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.ShowFilmstripPickBadge))
            Viewer?.RefreshFilmstripItemBadges()
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.ShowFooter))
            ' Haengt an BEIDEN Schaltern darueber - jeder von ihnen kann den unteren Rand als
            ' Ganzes kommen oder gehen lassen.
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.IsBottomBarVisible))
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.ShowFooter))
            ' Der Knopf der linken Leiste sitzt in der Fusszeile (siehe IsFolderSidebarVisible).
            Gallery?.RaisePropertyChanged(NameOf(GalleryViewModel.IsFolderSidebarVisible))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ShowFooter))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsBottomBarVisible))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ShowFilmstrip))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ShowFilmstripItemBadges))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ShowFilmstripPickBadge))
            Editor?.RefreshFilmstripItemBadges()
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsInfoSidebarVisible))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsLayersPanelVisible))
            ' Die Werkzeugleiste: der Modus hat keinen Knopf in der Leiste, sondern steht in den
            ' Einstellungen, und was an Zeigerzeit noch ausstand, gehoert dem alten Modus nicht mehr.
            Editor?.CancelToolSelectorHover()
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsToolSidebarCollapsed))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.AreToolSidebarLabelsVisible))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolGroupHeadingOpacity))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.AreToolGroupSeparatorsVisible))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolSidebarWidth))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsAdjustmentsPanelOnLeft))
            ' Und auf welcher Seite die Werkzeugleiste jetzt steht. Die Ansicht verankert sie damit
            ' neu (siehe der Fall in EditorView), und die vier Knopfepaare darunter gelten ebenfalls.
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolSelectorSide))
            ' Und was auf welcher Seite der Zeile steht: Symbol, Beschriftung, ihre Ausrichtung und
            ' der Abstand zwischen beiden. Der faengt in der schmalen Leiste weg; bliebe er, schuebe er
            ' das Symbol dort zehn Punkte nach aussen (siehe ToolRowColumnSpacing).
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolRowColumnSpacing))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolIconColumn))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolLabelColumn))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolSelectorContentAlignment))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.ToolGroupHeadingAlignment))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.AdjustmentsVerticalScrollBarVisibility))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.AdjustmentsScrollBarAutoHide))
            Editor?.RaiseToolSwitcherChanged()
            ' Die Seite des Panels verschiebt die Mitte der Buehne und damit die Schwelle, ab der
            ' die Beschriftungen der Kopfleiste weichen. Ohne diese Zeile bliebe der alte Stand bis
            ' zur naechsten Groessenaenderung des Fensters stehen.
            Editor?.RaiseToolbarLabelsChanged()
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.EditorGridSize))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.EditorShowRulers))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.EditorShowGrid))
            Gallery?.RefreshInfoSidebarState()
            Editor?.RefreshInfoSidebarState()
        End Sub

        ''' <summary>Der Ort des Analysebildes hat gewechselt. Alle drei Infopanels muessen ihre
        ''' Sichtbarkeit neu bewerten, und der Editor zusaetzlich den Block in den Anpassungspanels -
        ''' plus das Nachrechnen: war das Bild bisher nirgends sichtbar, wurde es auch nicht
        ''' gerechnet, und ohne diesen Anstoss bliebe der Kasten beim Einschalten leer.</summary>
        Public Sub RefreshScopePlacement()
            Gallery?.InfoPanel?.RaisePropertyChanged(NameOf(InfoPanelViewModel.HasScope))
            Viewer?.InfoPanel?.RaisePropertyChanged(NameOf(InfoPanelViewModel.HasScope))
            Editor?.InfoPanel?.RaisePropertyChanged(NameOf(InfoPanelViewModel.HasScope))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.IsScopeInAdjustmentPanelsVisible))
            Gallery?.RefreshScopeAfterPlacementChange()
            Viewer?.RefreshScopeAfterPlacementChange()
            Editor?.RefreshScopeAfterPlacementChange()
        End Sub

        Public Sub RefreshDisplayBindings()
            Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.TransparencyBackgroundBrush))
            Editor?.RaisePropertyChanged(NameOf(EditorViewModel.TransparencyBackgroundBrush))
        End Sub

        Public Sub RefreshLocalization()
            Me.RaisePropertyChanged(NameOf(TitleSuffix))
            Gallery?.RefreshLocalization()
            Viewer?.RefreshLocalization()
            Editor?.RefreshLocalization()
            Merge?.RefreshLocalization()
            Panorama?.RefreshLocalization()
            Settings?.RefreshLocalization()
            _setupAssistant?.RefreshTexts()
        End Sub

        Public Property DialogTitle As String
            Get
                Return _dialogTitle
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogTitle, value)
            End Set
        End Property

        Private _dialogIconSource As String = ""

        ''' <summary>Das Symbol vor der Überschrift des Dialogs, als Quelle für SvgIcon; leer ohne
        ''' eines. Es folgt der Aktion, zu der der Dialog gehört (siehe DialogIcons).</summary>
        Public Property DialogIconSource As String
            Get
                Return _dialogIconSource
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogIconSource, If(value, ""))
            End Set
        End Property

        Public Property DialogMessage As String
            Get
                Return _dialogMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogMessage, value)
            End Set
        End Property

        Public Property DialogInputText As String
            Get
                Return _dialogInputText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogInputText, value)
            End Set
        End Property

        Public Property DialogSelectedFormat As String
            Get
                Return _dialogSelectedFormat
            End Get
            Set(value As String)
                Dim normalized = NormalizeSaveAsFormat(value)
                If _dialogSelectedFormat = normalized Then Return
                Me.RaiseAndSetIfChanged(_dialogSelectedFormat, normalized)
                Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
                RaiseDialogJpgQualityText()
                Me.RaisePropertyChanged(NameOf(IsDialogOverwriteJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertLosslessJpegVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertDenoiseVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertLensCorrectionVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogBitDepthVisible))
                ' Verfügbarkeit des Immich-Ziels hängt vom Format ab (FPX: nur lokal); ein zuvor gewähltes
                ' Immich-Ziel auf Lokal zurücksetzen, damit keine ausgeblendete Option aktiv bleibt.
                Me.RaisePropertyChanged(NameOf(IsSaveAsImmichAvailable))
                If Not IsSaveAsImmichAvailable AndAlso String.Equals(_dialogSaveAsTarget, "Immich", StringComparison.OrdinalIgnoreCase) Then
                    DialogSaveAsTarget = "Local"
                End If
            End Set
        End Property

        ' ── Farbtiefe der Ausgabe: 8 oder 16 Bit je Kanal ────────────────────────
        '
        ' Die Zeile erscheint nur, wenn beides zutrifft: das gewaehlte Format traegt 16 Bit (TIFF,
        ' PNG, JPEG XL und der PSD-Export des Editors), und unter den Quellen des Dialogs ist eine, aus der eine Datei mit 16 Bit
        ' entstehen kann (eine RAW-Datei, die durch die RAW-Stufe laeuft, siehe
        ' ImageProcessor.CanSourceGoDeep). Bei einer 8-Bit-Quelle gibt es keine Ausgabe in 16 Bit,
        ' und die Wahl bleibt dann weg, statt ohne Wirkung dazustehen. PSD zaehlt nur in "Speichern
        ' unter": nur der Editor schreibt eine PSD, die Stapelwege gehen ueber SaveImage, und das
        ' lehnt ein Ziel mit dieser Endung ab.
        '
        ' Die Wahl wird gemerkt (AppSettings.LastSaveBitDepth) und kommt in jedem Dialog wieder, auch
        ' nach dem Neustart: wer TIFF mit 16 Bit ausgibt, tut es meist mehrmals hintereinander. Ob
        ' die Quellen sie hergeben, sagt dagegen jeder Dialog beim Oeffnen neu (SetDialogDeepSource).
        Private _dialogBitDepth As Integer = 8
        Private _dialogDeepSourceAvailable As Boolean = False

        ''' <summary>Beim Oeffnen eines Dialogs mit Formatwahl: geben die Quellen 16 Bit her?</summary>
        Private Sub SetDialogDeepSource(available As Boolean)
            _dialogDeepSourceAvailable = available
            _dialogBitDepth = If(AppSettingsService.Load().LastSaveBitDepth = 16, 16, 8)
            Me.RaisePropertyChanged(NameOf(IsDialogBitDepthVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogBitDepth8))
            Me.RaisePropertyChanged(NameOf(IsDialogBitDepth16))
        End Sub

        Public ReadOnly Property IsDialogBitDepthVisible As Boolean
            Get
                Return DialogShowsSaveAsOptions AndAlso _dialogDeepSourceAvailable AndAlso
                       (String.Equals(_dialogSelectedFormat, "TIFF", StringComparison.OrdinalIgnoreCase) OrElse
                        String.Equals(_dialogSelectedFormat, "PNG", StringComparison.OrdinalIgnoreCase) OrElse
                        String.Equals(_dialogSelectedFormat, "JXL", StringComparison.OrdinalIgnoreCase) OrElse
                        (_dialogKind = AppDialogKind.SaveAs AndAlso
                         String.Equals(_dialogSelectedFormat, "PSD", StringComparison.OrdinalIgnoreCase)))
            End Get
        End Property

        Public ReadOnly Property IsDialogBitDepth16 As Boolean
            Get
                Return _dialogBitDepth = 16
            End Get
        End Property

        Public ReadOnly Property IsDialogBitDepth8 As Boolean
            Get
                Return _dialogBitDepth <> 16
            End Get
        End Property

        ''' <summary>Die Wahl der beiden Knoepfe; alles ausser 16 gilt als 8.</summary>
        Public Sub SetDialogBitDepth(value As Integer)
            Dim normalized = If(value = 16, 16, 8)
            If _dialogBitDepth = normalized Then Return
            _dialogBitDepth = normalized
            AppSettingsService.SaveLastSaveBitDepth(normalized)
            Me.RaisePropertyChanged(NameOf(IsDialogBitDepth8))
            Me.RaisePropertyChanged(NameOf(IsDialogBitDepth16))
        End Sub

        ''' <summary>Was der Dialog an SaveImage weitergibt: 16 nur, wenn die Zeile sichtbar ist und
        ''' 16 gewaehlt wurde. Eine stehengebliebene Wahl gilt also nicht fuer ein Format oder eine
        ''' Quelle, bei denen sie gar nicht angeboten wird.</summary>
        Private ReadOnly Property DialogBitDepth As Integer
            Get
                Return If(IsDialogBitDepthVisible AndAlso _dialogBitDepth = 16, 16, 8)
            End Get
        End Property

        Public Property DialogJpgQuality As Integer
            Get
                Return _dialogJpgQuality
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogJpgQuality, AppSettingsService.NormalizeJpgSaveQuality(value))
                Me.RaisePropertyChanged(NameOf(DialogJpgQualityDefault))
                RaiseDialogJpgQualityText()
            End Set
        End Property

        ''' <summary>Was neben dem Qualitätsregler im Speichern-unter-Block steht: die Zahl in Prozent,
        ''' bei JPEG XL und 100 "Verlustfrei". Dort wechselt das Verfahren und die Datei wird auf
        ''' einen Schlag grösser (<see cref="JxlEncodeService"/>), und das sah man der Zahl nicht an.</summary>
        Public ReadOnly Property DialogJpgQualityText As String
            Get
                If IsDialogFormatJxl AndAlso _dialogJpgQuality >= 100 Then Return LocalizationService.T("Verlustfrei")
                Return _dialogJpgQuality.ToString(CultureInfo.InvariantCulture) & "%"
            End Get
        End Property

        ''' <summary>Der breiteste Text, der bei diesem Format neben dem Regler stehen kann, für den
        ''' freigehaltenen Platz.</summary>
        Public ReadOnly Property DialogJpgQualityReserveText As String
            Get
                Return If(IsDialogFormatJxl, LocalizationService.T("Verlustfrei"), "")
            End Get
        End Property

        Private ReadOnly Property IsDialogFormatJxl As Boolean
            Get
                Return String.Equals(_dialogSelectedFormat, "JXL", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Private Sub RaiseDialogJpgQualityText()
            Me.RaisePropertyChanged(NameOf(DialogJpgQualityText))
            Me.RaisePropertyChanged(NameOf(DialogJpgQualityReserveText))
        End Sub

        ''' <summary>Worauf ein Doppelklick den Qualitätsregler zurücksetzt: auf den Wert, mit dem
        ''' der Dialog GESTARTET ist. Ohne diesen Wert fiele er auf das Minimum des Reglers, also
        ''' auf die SCHLECHTESTE Qualität - das wäre kein Zurücksetzen. Eine feste Zahl im XAML
        ''' ginge nicht, weil der Startwert von der Einstellung abhängt.
        '''
        ''' Beim Überschreiben des Originals ist der Startwert 95 und NICHT die Einstellung -
        ''' dieselbe Fallunterscheidung wie in <see cref="DialogBatchFilterOverwrite"/>. Stünde hier
        ''' nur die Einstellung, führte der Doppelklick woandershin, als der Dialog begonnen hat.</summary>
        Public ReadOnly Property DialogJpgQualityDefault As Double
            Get
                Return If(_dialogBatchFilterOverwrite, 95, DefaultJpgQuality())
            End Get
        End Property

        ''' <summary>Rückfallwert des Reglers "Stärke" beim Entrauschen im Stapel, aus derselben
        ''' Einstellung wie sein Startwert (siehe DialogJpgQualityDefault). Ohne ihn sprang der
        ''' Doppelklick auf 0, also auf "kein Entrauschen".</summary>
        Public ReadOnly Property DialogBatchDenoiseStrengthDefault As Double
            Get
                Return Math.Round(EditorViewModel.ClampDenoiseStrength(AppSettingsService.Load().BatchDenoiseStrength))
            End Get
        End Property

        ''' <summary>Zielort im Speichern-unter-Dialog: "Local" oder "Immich" (nur wählbar, wenn konfiguriert).</summary>
        Public Property DialogSaveAsTarget As String
            Get
                Return _dialogSaveAsTarget
            End Get
            Set(value As String)
                Dim v = "Local"
                If String.Equals(value, "Immich", StringComparison.OrdinalIgnoreCase) AndAlso IsSaveAsImmichAvailable Then v = "Immich"
                If String.Equals(value, "Nextcloud", StringComparison.OrdinalIgnoreCase) AndAlso IsSaveAsNextcloudAvailable Then v = "Nextcloud"
                If String.Equals(value, SaveAsTargetDownload, StringComparison.OrdinalIgnoreCase) AndAlso IsSaveAsDownloadAvailable Then v = SaveAsTargetDownload
                If _dialogSaveAsTarget = v Then Return
                Me.RaiseAndSetIfChanged(_dialogSaveAsTarget, v)
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetLocal))
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetImmich))
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetNextcloud))
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetDownload))
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetFolderVisible))
                Me.RaisePropertyChanged(NameOf(IsSaveAsTargetRowVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentActive))
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedActive))
            End Set
        End Property

        Public Property DialogSaveAsTargetFolder As String
            Get
                Return _dialogSaveAsTargetFolder
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSaveAsTargetFolder, AppSettingsService.NormalizeFolderPath(value))
                ' Aktiv-Zustand und Bedienbarkeit haengen am Feldinhalt - deshalb hier und nicht
                ' nur beim Oeffnen melden.
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentEnabled))
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedEnabled))
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentActive))
                Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedActive))
            End Set
        End Property

        ''' <summary>Die zwei Ordner, zwischen denen ein Overlay-Dialog umschalten laesst: der
        ''' Ordner, in dem der Nutzer gerade steht, und der zuletzt als Ziel benutzte. Vorbelegt
        ''' bleibt der aktuelle - wer regelmaessig in denselben Ausgabeordner schreibt, kommt mit
        ''' einem Klick dorthin, statt den Pfad jedes Mal neu zu suchen.</summary>
        Public ReadOnly Property DialogFolderChoiceCurrent As String
            Get
                Return _dialogFolderChoiceCurrent
            End Get
        End Property

        Public ReadOnly Property DialogFolderChoiceLastSaved As String
            Get
                Return _dialogFolderChoiceLastSaved
            End Get
        End Property

        ''' <summary>Bedienbar, sobald es den Ordner gibt. Die Knoepfe sind IMMER sichtbar und
        ''' werden ohne Ordner nur ausgegraut - eine Zeile, in der Knoepfe je nach Aufrufweg
        ''' auftauchen und verschwinden, ist schwerer zu lesen als eine stabile.
        ''' Frueher versteckte die Regel die Schaltflaeche komplett, und aus Viewer und Editor
        ''' fehlte der Knopf "Aktueller Ordner" dadurch ganz.</summary>
        Public ReadOnly Property IsDialogFolderChoiceCurrentEnabled As Boolean
            Get
                Return _dialogFolderChoiceCurrent <> ""
            End Get
        End Property

        Public ReadOnly Property IsDialogFolderChoiceLastSavedEnabled As Boolean
            Get
                Return _dialogFolderChoiceLastSaved <> ""
            End Get
        End Property

        ''' <summary>Der zuletzt gewaehlte Ordnerknopf, "Current" oder "LastSaved": aus den
        ''' Einstellungen vorbelegt (SaveAsFolderChoice) und mit jedem Klick nachgezogen. Er entscheidet,
        ''' welcher Knopf leuchtet, wenn beide denselben Ordner meinen, und was beim Bestaetigen
        ''' gemerkt wird. Aus den Ordnern allein liess sich das nicht ablesen: zeigten beide auf
        ''' denselben, leuchteten beide, ein Klick aenderte sichtbar nichts und gemerkt wurde nichts
        ''' (Nutzerbefund).</summary>
        Private _dialogFolderChoiceSelected As String = "Current"

        Public ReadOnly Property IsDialogFolderChoiceCurrentActive As Boolean
            Get
                Return IsDialogFolderChoiceActive(_dialogFolderChoiceCurrent, _dialogFolderChoiceLastSaved, "Current")
            End Get
        End Property

        Public ReadOnly Property IsDialogFolderChoiceLastSavedActive As Boolean
            Get
                Return IsDialogFolderChoiceActive(_dialogFolderChoiceLastSaved, _dialogFolderChoiceCurrent, "LastSaved")
            End Get
        End Property

        ''' <summary>Ein Ordnerknopf leuchtet, wenn sein Ordner das Ziel ist. Meint der andere Knopf
        ''' denselben Ordner, leuchtet nur der gewaehlte.</summary>
        Private Function IsDialogFolderChoiceActive(ownFolder As String, otherFolder As String, choice As String) As Boolean
            If Not IsSaveAsTargetLocal OrElse ownFolder = "" Then Return False
            If Not PathIdentity.AreSame(ownFolder, _dialogSaveAsTargetFolder) Then Return False
            If otherFolder <> "" AndAlso PathIdentity.AreSame(otherFolder, ownFolder) Then
                Return String.Equals(_dialogFolderChoiceSelected, choice, StringComparison.Ordinal)
            End If
            Return True
        End Function

        ''' <summary>Der Ordner des Bildes, das gerade offen ist - oder "", wenn es keines gibt oder
        ''' sein Ordner als Ziel nicht taugt.
        '''
        ''' Zwei Faelle liegen im TEMP-Verzeichnis und sind deshalb ausgeschlossen: ein nie
        ''' gespeichertes neues Bild und die Arbeitskopie eines Bildes von einem Server. Beide
        ''' verschwinden wieder, ein Ziel darf dort nicht vorgeschlagen werden.</summary>
        Private Function CurrentImageFolderOrEmpty() As String
            Dim pfad As String = ""
            Select Case CurrentMode
                Case AppMode.Editor
                    If Editor IsNot Nothing AndAlso Not Editor.IsNewDocument Then pfad = If(Editor.CurrentImagePath, "")
                Case AppMode.Viewer
                    pfad = If(Viewer?.CurrentImagePath, "")
            End Select
            If String.IsNullOrWhiteSpace(pfad) Then Return ""

            Dim ordner As String
            Try
                ordner = Path.GetDirectoryName(Path.GetFullPath(pfad))
            Catch
                ' Ein Serverpfad ("immich://...") ist kein Dateipfad und wirft hier.
                Return ""
            End Try
            If String.IsNullOrWhiteSpace(ordner) OrElse Not Directory.Exists(ordner) Then Return ""

            ' AN DER PFADGRENZE vergleichen, nicht am Wortanfang: "/tmpfotos" faengt mit "/tmp" an,
            ' liegt aber nicht darin. Ein reiner Praefixvergleich haette den Ordner daneben
            ' mitgesperrt und einen gueltigen Zielordner verschwiegen.
            Dim temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
            Dim voll = Path.GetFullPath(ordner).TrimEnd(Path.DirectorySeparatorChar)
            If String.Equals(voll, temp, StringComparison.OrdinalIgnoreCase) OrElse
               voll.StartsWith(temp & Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) Then Return ""
            Return ordner
        End Function

        ''' <summary>Die Auswahl ueber dem Zielordner, wie beim Import (GitHub #102): der aktuelle Ordner,
        ''' der zuletzt benutzte und die Ordnervorlagen aus den Einstellungen
        ''' (AppSettings.SaveAsFolderTemplates). Eine Wahl schreibt ihren Ordner oder ihre Vorlage
        ''' ins Feld, dort bleibt sie aenderbar; aufgeloest wird eine Vorlage erst beim Speichern, je
        ''' Bild (ExpandTargetFolderTemplate). Die beiden Ordner gehen ueber dieselbe Umschaltung wie
        ''' frueher ihre Knoepfe (SetDialogSaveAsTarget).</summary>
        Public ReadOnly Property DialogSaveAsFolderChoices As New ObservableCollection(Of ImportTargetChoice)()

        Private _dialogSaveAsSelectedFolderChoice As ImportTargetChoice
        Public Property DialogSaveAsSelectedFolderChoice As ImportTargetChoice
            Get
                Return _dialogSaveAsSelectedFolderChoice
            End Get
            Set(value As ImportTargetChoice)
                If ReferenceEquals(_dialogSaveAsSelectedFolderChoice, value) Then Return
                Me.RaiseAndSetIfChanged(_dialogSaveAsSelectedFolderChoice, value)
                If value Is Nothing Then Return
                If value.Kind = "Current" OrElse value.Kind = "LastSaved" Then
                    SetDialogSaveAsTarget(value.Kind)
                Else
                    DialogSaveAsTarget = "Local"
                    _dialogFolderChoiceSelected = "Template"
                    DialogSaveAsTargetFolder = value.Pattern
                End If
            End Set
        End Property

        ''' <summary>Die Auswahl ueber dem Dateinamen: bei Speichern unter zuerst der Vorschlag, bei den
        ''' Stapelfunktionen der Name der Quelle, danach die Namensvorlagen aus den Einstellungen
        ''' (AppSettings.SaveAsNameTemplates). Die Wahl schreibt ins Namensfeld; aufgeloest wird beim
        ''' Speichern, je Bild.</summary>
        Public ReadOnly Property DialogSaveAsNameChoices As New ObservableCollection(Of ImportTargetChoice)()

        Private _dialogSaveAsSelectedNameChoice As ImportTargetChoice
        Public Property DialogSaveAsSelectedNameChoice As ImportTargetChoice
            Get
                Return _dialogSaveAsSelectedNameChoice
            End Get
            Set(value As ImportTargetChoice)
                If ReferenceEquals(_dialogSaveAsSelectedNameChoice, value) Then Return
                Me.RaiseAndSetIfChanged(_dialogSaveAsSelectedNameChoice, value)
                If value Is Nothing Then Return
                DialogTargetNamePattern = value.Pattern
            End Set
        End Property

        ''' <summary>Die Namensauswahl neu fuellen. Der erste Eintrag ist der Grundfall: bei Speichern
        ''' unter der Vorschlag, sonst der Name der Quelle (leeres Muster). Steht im Feld schon ein
        ''' anderes Muster (das zuletzt benutzte), ist sein Eintrag gewaehlt, notfalls ein eigener
        ''' "Zuletzt benutzt".</summary>
        Private Sub FillDialogSaveAsNameChoices(firstPattern As String, firstLabel As String,
                                                Optional currentPattern As String = Nothing)
            DialogSaveAsNameChoices.Clear()
            Dim first = New ImportTargetChoice With {.Pattern = If(firstPattern, ""), .Label = firstLabel}
            DialogSaveAsNameChoices.Add(first)
            For Each defined In If(AppSettingsService.Load().SaveAsNameTemplates, New List(Of ImportTargetSettings)())
                If defined Is Nothing OrElse String.IsNullOrWhiteSpace(defined.Template) Then Continue For
                DialogSaveAsNameChoices.Add(New ImportTargetChoice With {
                    .Pattern = defined.Template.Trim(),
                    .Label = If(String.IsNullOrWhiteSpace(defined.Name), defined.Template.Trim(), defined.Name & ": " & defined.Template.Trim())})
            Next
            Dim current = If(currentPattern, If(firstPattern, "")).Trim()
            Dim selected = DialogSaveAsNameChoices.FirstOrDefault(Function(c) c.Pattern = current)
            If selected Is Nothing Then
                selected = New ImportTargetChoice With {.Pattern = current,
                                                        .Label = String.Format(LocalizationService.T("Zuletzt benutzt: {0}"), current)}
                DialogSaveAsNameChoices.Insert(1, selected)
            End If
            _dialogSaveAsSelectedNameChoice = selected
            Me.RaisePropertyChanged(NameOf(DialogSaveAsSelectedNameChoice))
        End Sub

        ''' <summary>Die Ordnerauswahl neu fuellen, nachdem InitDialogTargetFolder die beiden Ordner
        ''' bestimmt hat; gewaehlt ist der Eintrag, der zum vorbelegten Feld passt.</summary>
        Private Sub FillDialogSaveAsFolderChoices()
            DialogSaveAsFolderChoices.Clear()
            If _dialogFolderChoiceCurrent <> "" Then
                DialogSaveAsFolderChoices.Add(New ImportTargetChoice With {
                    .Kind = "Current", .Pattern = _dialogFolderChoiceCurrent,
                    .Label = String.Format(LocalizationService.T("Aktueller Ordner: {0}"), _dialogFolderChoiceCurrent)})
            End If
            If _dialogFolderChoiceLastSaved <> "" AndAlso
               Not (_dialogFolderChoiceCurrent <> "" AndAlso PathIdentity.AreSame(_dialogFolderChoiceLastSaved, _dialogFolderChoiceCurrent)) Then
                DialogSaveAsFolderChoices.Add(New ImportTargetChoice With {
                    .Kind = "LastSaved", .Pattern = _dialogFolderChoiceLastSaved,
                    .Label = String.Format(LocalizationService.T("Zuletzt benutzt: {0}"), _dialogFolderChoiceLastSaved)})
            End If
            For Each defined In If(AppSettingsService.Load().SaveAsFolderTemplates, New List(Of ImportTargetSettings)())
                If defined Is Nothing OrElse String.IsNullOrWhiteSpace(defined.Template) Then Continue For
                Dim template = defined.Template.Trim()
                If DialogSaveAsFolderChoices.Any(Function(c) c.Pattern = template) Then Continue For
                DialogSaveAsFolderChoices.Add(New ImportTargetChoice With {
                    .Pattern = template,
                    .Label = If(String.IsNullOrWhiteSpace(defined.Name), template, defined.Name & ": " & template)})
            Next
            ' Die Liste traegt jeden Ordner nur einmal (der zuletzt benutzte faellt weg, wenn er der
            ' aktuelle ist, doppelte Vorlagen ebenso), der passende Eintrag ist also eindeutig.
            Dim vorbelegt = _dialogSaveAsTargetFolder
            _dialogSaveAsSelectedFolderChoice = DialogSaveAsFolderChoices.FirstOrDefault(Function(c) c.Pattern = vorbelegt)
            Me.RaisePropertyChanged(NameOf(DialogSaveAsSelectedFolderChoice))
        End Sub

        ''' <summary>Belegt den Zielordner vor und merkt sich beide Wahlmoeglichkeiten. Alle
        ''' Dialoge, die einen Zielordner zeigen, gehen hier durch - sonst haetten die einen die
        ''' Schnellwahl und die anderen nicht.</summary>
        Private Sub InitDialogTargetFolder(currentFolder As String)
            Dim settings = AppSettingsService.Load()
            Dim zuletzt = settings.LastSaveAsTargetFolder
            ' Die Haelfte der Dialoge bekommt gar keinen Ordner uebergeben - dort fehlte der Knopf
            ' "Aktueller Ordner" deshalb ganz. Der Ordner, in dem der Nutzer steht, ist aber immer
            ' bekannt: er steht in der Galerie. In einer Suchliste oder in Immich ist er leer, dann
            ' bleibt es beim Ausblenden, denn dort gibt es keinen echten Ordner.
            Dim folder = currentFolder
            If String.IsNullOrWhiteSpace(folder) Then folder = If(Gallery?.CurrentFolder, "")
            ' DIE GALERIE KANN LEER SEIN. Wer die Anwendung MIT einer Bilddatei startet, landet
            ' gleich im Betrachter oder im Editor - die Galerie wird dabei nie aufgebaut, und ihr
            ' Ordner ist leer (siehe OpenInitialImage). "Speichern unter" zeigte dann keinen
            ' aktuellen Ordner an und schlug den zuletzt benutzten vor, obwohl der Ordner des
            ' offenen Bildes bekannt ist (Nutzerbefund). Derselbe Fall tritt ein, wenn
            ' die Galerie auf einer Suchliste oder auf Immich steht: dort gibt es keinen Ordner,
            ' das offene Bild kann trotzdem eines auf der Platte sein.
            If String.IsNullOrWhiteSpace(folder) OrElse Not Directory.Exists(folder) Then
                folder = CurrentImageFolderOrEmpty()
            End If
            _dialogFolderChoiceCurrent = If(Not String.IsNullOrWhiteSpace(folder) AndAlso Directory.Exists(folder) AndAlso
                                            FolderRoots.Allows(folder),
                                            folder, "")
            ' Ein zuletzt benutzter Ordner ausserhalb der festen Fotoordner wird nicht vorgeschlagen;
            ' eine Vorlage zaehlt mit ihrem festen Anfang.
            If FolderRoots.IsActive AndAlso Not String.IsNullOrWhiteSpace(zuletzt) Then
                Dim fixedStart = TargetFolderTemplate.FixedRoot(zuletzt)
                If IO.Path.IsPathRooted(fixedStart) AndAlso Not FolderRoots.Allows(fixedStart) Then zuletzt = ""
            End If
            ' Eine zuletzt benutzte VORLAGE existiert als Ordner nicht und bleibt trotzdem: ein Muster
            ' tippt niemand bei jedem Export neu (wie beim Import).
            _dialogFolderChoiceLastSaved = If(Not String.IsNullOrWhiteSpace(zuletzt) AndAlso
                                              (Directory.Exists(zuletzt) OrElse TargetFolderTemplate.HasPlaceholders(zuletzt)),
                                              zuletzt, "")
            ' Beim ersten Mal gibt es noch keinen zuletzt benutzten Ordner. Dann traegt der Knopf
            ' denselben wie der aktuelle, statt zu fehlen: eine Zeile mit wechselnder Knopfzahl ist
            ' schwerer zu lesen als eine, in der einmal beide dasselbe meinen.
            If _dialogFolderChoiceLastSaved = "" Then _dialogFolderChoiceLastSaved = _dialogFolderChoiceCurrent
            ' Der Knopf, der beim letzten Speichern aktiv war, ist es wieder (SaveAsFolderChoice).
            ' Ohne den gemerkten Ordner faellt die Wahl auf den aktuellen zurueck.
            _dialogFolderChoiceSelected = AppSettingsService.NormalizeSaveAsFolderChoice(settings.SaveAsFolderChoice)
            Dim wantsLastSaved = _dialogFolderChoiceSelected = "LastSaved"
            If wantsLastSaved AndAlso _dialogFolderChoiceLastSaved <> "" Then
                DialogSaveAsTargetFolder = _dialogFolderChoiceLastSaved
            Else
                DialogSaveAsTargetFolder = If(_dialogFolderChoiceCurrent <> "",
                                              _dialogFolderChoiceCurrent,
                                              ResolveDefaultSaveAsTargetFolder())
            End If
            Me.RaisePropertyChanged(NameOf(DialogFolderChoiceCurrent))
            Me.RaisePropertyChanged(NameOf(DialogFolderChoiceLastSaved))
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentEnabled))
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedEnabled))
            Me.RaisePropertyChanged(NameOf(IsSaveAsTargetRowVisible))
            FillDialogSaveAsFolderChoices()
        End Sub

        Public Sub SetDialogTargetFolderChoice(welche As String)
            If String.Equals(welche, "Current", StringComparison.Ordinal) Then
                If _dialogFolderChoiceCurrent = "" Then Return
                _dialogFolderChoiceSelected = "Current"
                DialogSaveAsTargetFolder = _dialogFolderChoiceCurrent
            ElseIf String.Equals(welche, "LastSaved", StringComparison.Ordinal) Then
                If _dialogFolderChoiceLastSaved = "" Then Return
                _dialogFolderChoiceSelected = "LastSaved"
                DialogSaveAsTargetFolder = _dialogFolderChoiceLastSaved
            End If
            ' Bei gleichem Ordner aendert sich das Ziel nicht, die Hervorhebung aber schon.
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentActive))
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedActive))
            ' Die Auswahlliste zeigt denselben Ordner. Meinen beide denselben, steht dort nur einer.
            Dim passend = DialogSaveAsFolderChoices.FirstOrDefault(Function(c) c.Kind = _dialogFolderChoiceSelected)
            If passend Is Nothing Then passend = DialogSaveAsFolderChoices.FirstOrDefault(Function(c) c.Kind <> "" AndAlso c.Pattern = _dialogSaveAsTargetFolder)
            If passend IsNot Nothing AndAlso Not ReferenceEquals(passend, _dialogSaveAsSelectedFolderChoice) Then
                _dialogSaveAsSelectedFolderChoice = passend
                Me.RaisePropertyChanged(NameOf(DialogSaveAsSelectedFolderChoice))
            End If
        End Sub

        ''' <summary>Ein Klick in der Ziel-Zeile. "Immich" schaltet das Ziel um, die beiden
        ''' Ordner-Knoepfe setzen das Ziel auf lokal UND tragen ihren Ordner ein - sonst muesste
        ''' der Nutzer zwei Dinge anklicken, um dasselbe zu meinen.</summary>
        Public Sub SetDialogSaveAsTarget(target As String)
            Select Case target
                Case "Current", "LastSaved"
                    DialogSaveAsTarget = "Local"
                    SetDialogTargetFolderChoice(target)
                Case Else
                    DialogSaveAsTarget = target
            End Select
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceCurrentActive))
            Me.RaisePropertyChanged(NameOf(IsDialogFolderChoiceLastSavedActive))
        End Sub

        Public ReadOnly Property IsSaveAsImmichAvailable As Boolean
            Get
                ' FPX ist ein lokales, nicht-destruktives Projektformat - ein Upload nach Immich (das Bilder
                ' als Assets führt) ergibt keinen Sinn, daher als Ziel ausschließen. PDF genauso:
                ' Immich verwaltet Bild-Assets, keine Dokumente. PSD ebenso, es ist eine Arbeitsdatei.
                Return ImmichService.IsConfigured AndAlso
                       Not String.Equals(_dialogSelectedFormat, "FPX", StringComparison.OrdinalIgnoreCase) AndAlso
                       Not String.Equals(_dialogSelectedFormat, "PSD", StringComparison.OrdinalIgnoreCase) AndAlso
                       Not String.Equals(_dialogSelectedFormat, "PDF", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Nextcloud als Ziel. ANDERS ALS BEI IMMICH ist .fpx hier ausdruecklich erlaubt:
        ''' Nextcloud fuehrt Dateien, keine Bild-Assets. Es zeigt ein Projektbuendel zwar nicht an,
        ''' aber wer seine Bearbeitung dort ablegen will, soll das koennen. PDF und PSD ebenso - es
        ''' sind schlicht Dateien.</summary>
        Public ReadOnly Property IsSaveAsNextcloudAvailable As Boolean
            Get
                Return NextcloudService.IsConfigured
            End Get
        End Property

        Public ReadOnly Property IsSaveAsTargetNextcloud As Boolean
            Get
                Return String.Equals(_dialogSaveAsTarget, "Nextcloud", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsSaveAsTargetLocal As Boolean
            Get
                Return Not IsSaveAsTargetImmich AndAlso Not IsSaveAsTargetNextcloud AndAlso Not IsSaveAsTargetDownload
            End Get
        End Property

        ''' <summary>Der Wert von <see cref="DialogSaveAsTarget"/> fuer das Ziel "Herunterladen".</summary>
        Public Const SaveAsTargetDownload As String = "Download"

        ''' <summary>"Herunterladen" auf das Geraet des Browsers, nur im Browser: dort schreibt die
        ''' Anwendung in einen eigenen Ordner im Datenordner und bietet das Ergebnis gleich zum
        ''' Herunterladen an (BrowserBridge.CreateDownloadFolder, OfferDownloadFolder). Am Rechner
        ''' gibt es die Wahl nicht.</summary>
        Public ReadOnly Property IsSaveAsDownloadAvailable As Boolean
            Get
                Return BrowserBridge.IsActive
            End Get
        End Property

        Public ReadOnly Property IsSaveAsTargetDownload As Boolean
            Get
                Return String.Equals(_dialogSaveAsTarget, SaveAsTargetDownload, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Das Ziel beim Oeffnen eines Dialogs: ein Ordner, im Browser "Herunterladen",
        ''' wenn es zuletzt gewaehlt war (AppSettings.SaveAsTargetDownload). Immich und Nextcloud
        ''' werden wie bisher nicht gemerkt.</summary>
        Private Sub ResetDialogSaveAsTarget()
            DialogSaveAsTarget = If(IsSaveAsDownloadAvailable AndAlso AppSettingsService.Load().SaveAsTargetDownload,
                                    SaveAsTargetDownload, "Local")
            Me.RaisePropertyChanged(NameOf(IsSaveAsDownloadAvailable))
        End Sub

        Public ReadOnly Property IsSaveAsTargetImmich As Boolean
            Get
                Return String.Equals(_dialogSaveAsTarget, "Immich", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Das Ordner-FELD. Bei Ziel Immich wird kein Ordner gebraucht, es faellt weg.</summary>
        Public ReadOnly Property IsSaveAsTargetFolderVisible As Boolean
            Get
                Return IsSaveAsTargetLocal
            End Get
        End Property

        ''' <summary>Die ZIEL-ZEILE mit ihren Knoepfen. Sie haengt ausdruecklich NICHT am gewaehlten
        ''' Ziel: an die Sichtbarkeit des Ordner-Feldes gebunden verschwand sie bei Immich mitsamt
        ''' dem Immich-Knopf, und es gab keinen Weg zurueck zu einem Ordner. Seit die Ordner-Knoepfe
        ''' immer sichtbar sind (ohne Ordner nur ausgegraut), ist die Zeile schlicht immer da.</summary>
        Public ReadOnly Property IsSaveAsTargetRowVisible As Boolean
            Get
                Return True
            End Get
        End Property

#Region "Dialog: Anpassungen anwenden (Stapel)"

        Private _dialogFilterSourceKind As String = BatchFilterDialogResult.SourceFilter
        Private _dialogSelectedFilterChoice As String = ""
        Private _dialogFilterStrength As Integer = 100
        Private _dialogBatchFilterOverwrite As Boolean = False
        Private _dialogBatchFilterAppendName As Boolean = True
        ''' Anzeigename -> Dateipfad. Bei den eingebauten Filtern leer: sie stehen als Name in den
        ''' Anpassungen, nicht als Datei.
        Private ReadOnly _dialogFilterChoicePaths As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        ''' Sichtbarer Name -> technischer Filtername. Die Mehrregler-Looks werden im Dialog
        ''' übersetzt angezeigt, müssen aber mit ihrem stabilen Rezeptnamen weitergereicht werden.
        Private ReadOnly _dialogFilterChoiceNames As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

        ''' Die Auswahlliste zur aktuellen Quelle - eingebaute Filter, gespeicherte XMP-Presets oder
        ''' gespeicherte LUTs. Wird bei jedem Quellenwechsel neu aufgebaut.
        Public ReadOnly Property DialogFilterChoices As New ObservableCollection(Of String)()

        Public Property DialogFilterSourceKind As String
            Get
                Return _dialogFilterSourceKind
            End Get
            Set(value As String)
                Dim normalized = If(String.IsNullOrWhiteSpace(value), BatchFilterDialogResult.SourceFilter, value.Trim())
                If String.Equals(_dialogFilterSourceKind, normalized, StringComparison.OrdinalIgnoreCase) Then Return
                _dialogFilterSourceKind = normalized
                RebuildDialogFilterChoices()
                Me.RaisePropertyChanged(NameOf(DialogFilterSourceKind))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceFilter))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceAdjustmentPreset))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceXmpPreset))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceLut))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceAuto))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterSourceNone))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterNoneHintVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterFileVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterStrengthVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterChoiceVisible))
                ' Die neue Quelle bringt ihre eigene Liste mit - und die kann leer sein.
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        ''' <summary>Darf "Ohne Filter" angeboten werden? Nur in "Filter anwenden": dort steht das
        ''' Entrauschen darunter, und es ist dann der ganze Lauf. "Exportieren nach" hat keinen
        ''' Entrausch-Bereich und fuer den Look ohnehin einen eigenen Schalter.</summary>
        Private _dialogFilterNoneAllowed As Boolean = False

        ''' <summary>Der Knopf "Ohne Filter" steht nur da, wo er etwas bewirken kann: in "Filter
        ''' anwenden" und mit wenigstens einem Entrausch-Modell.</summary>
        Public ReadOnly Property IsDialogFilterSourceNoneVisible As Boolean
            Get
                Return _dialogFilterNoneAllowed AndAlso IsDialogBatchDenoiseAvailable
            End Get
        End Property

        Public ReadOnly Property IsDialogFilterSourceNone As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceNone, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Ohne Filter UND ohne Entrauschen gaebe es nichts zu tun; dann sagt eine Zeile,
        ''' warum der Knopf gesperrt ist.</summary>
        Public ReadOnly Property IsDialogFilterNoneHintVisible As Boolean
            Get
                Return IsDialogFilterSourceNone AndAlso IsDialogBatchDenoiseOff
            End Get
        End Property

        Public Sub SetDialogFilterSourceKind(kind As String)
            DialogFilterSourceKind = kind
        End Sub

        Public ReadOnly Property IsDialogFilterSourceFilter As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceFilter, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' Die im Anpassen-Werkzeug gespeicherten Regler-Zusammenstellungen. Sie stehen unter ihrem
        ''' Namen in den Einstellungen, nicht in einer Datei - deshalb kein Datei-Knopf.
        Public ReadOnly Property IsDialogFilterSourceAdjustmentPreset As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceAdjustmentPreset, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDialogFilterSourceXmpPreset As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceXmpPreset, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDialogFilterSourceLut As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceLut, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDialogFilterSourceAuto As Boolean
            Get
                Return String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceAuto, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' Nur Presets aus Dateien lassen sich hinzuladen - die eingebauten Filter sind fest, die
        ''' Anpassungsvorlagen stehen in den Einstellungen, und die automatische Bildverbesserung
        ''' misst jedes Bild selbst.
        Public ReadOnly Property IsDialogFilterFileVisible As Boolean
            Get
                Return IsDialogFilterSourceXmpPreset OrElse IsDialogFilterSourceLut
            End Get
        End Property

        ''' Ein XMP-Preset ist eine Sammlung einzelner Regler, kein Effekt mit einem Mischregler -
        ''' eine "Stärke" gäbe es dort nur als willkürliche Skalierung aller Werte. Für eine
        ''' Anpassungsvorlage gilt dasselbe: sie ist derselbe Satz Reglerwerte. Die automatische
        ''' Bildverbesserung setzt gemessene Absolutwerte - auch dort wäre eine Stärke willkürlich.
        Public ReadOnly Property IsDialogFilterStrengthVisible As Boolean
            Get
                Return IsDialogFilterSourceFilter OrElse IsDialogFilterSourceLut
            End Get
        End Property

        ''' Bei der automatischen Bildverbesserung gibt es keine Vorgabenliste - die Zeile entfällt.
        Public ReadOnly Property IsDialogFilterChoiceVisible As Boolean
            Get
                ' Ohne Filter gibt es ebenso wenig etwas zu waehlen.
                Return Not IsDialogFilterSourceAuto AndAlso Not IsDialogFilterSourceNone
            End Get
        End Property

        Public Property DialogSelectedFilterChoice As String
            Get
                Return _dialogSelectedFilterChoice
            End Get
            Set(value As String)
                Dim normalized = If(value, "")
                If String.Equals(_dialogSelectedFilterChoice, normalized, StringComparison.Ordinal) Then Return
                _dialogSelectedFilterChoice = normalized
                ApplyDialogStartStrength()
                Me.RaisePropertyChanged(NameOf(DialogSelectedFilterChoice))
                Me.RaisePropertyChanged(NameOf(DialogSelectedFilterChoiceRow))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        ''' <summary>Jeder eingebaute Filter bringt seine eigene Startstärke mit - genau die, mit der er
        ''' auch im Editor anfängt (die gemerkte, sonst seine Vorgabe). Sonst sähe derselbe Filter im
        ''' Stapel anders aus als in der Einzelbearbeitung. Nur gelesen: was im Dialog verstellt wird,
        ''' gilt für diesen Lauf.</summary>
        Private Sub ApplyDialogStartStrength()
            If Not IsDialogFilterSourceFilter OrElse String.IsNullOrEmpty(_dialogSelectedFilterChoice) Then Return
            Editor?.CommitPendingFilterStrength()
            DialogFilterStrength = CInt(FilterStrengthMemory.StartStrength(DialogFilterChoiceName(_dialogSelectedFilterChoice)))
        End Sub

        ''' <summary>Die Vorgaben als Zeilen fuer die Auswahlliste. Bei der Quelle
        ''' Anpassungsvorlage zeigen sie die Ordner als Hierarchie: Ordner als nicht waehlbare
        ''' Ueberschriften, darunter eingerueckt ihre Anpassungen (AdjustmentPresetChoiceRow). Jede
        ''' andere Quelle hat flache Zeilen. Der Schluessel einer Zeile ist ihr Eintrag in
        ''' <see cref="DialogFilterChoices"/>; gefuehrt wird die Wahl weiter dort.</summary>
        Public ReadOnly Property DialogFilterChoiceRows As New ObservableCollection(Of AdjustmentPresetChoiceRow)()

        ''' <summary>Die Zeile der gewaehlten Vorgabe. Will die Liste eine Ordner-Ueberschrift
        ''' waehlen, gilt die naechste Vorgabe in der Richtung des Wegs.</summary>
        Public Property DialogSelectedFilterChoiceRow As AdjustmentPresetChoiceRow
            Get
                Dim chosen = _dialogSelectedFilterChoice
                If String.IsNullOrEmpty(chosen) Then Return Nothing
                Return DialogFilterChoiceRows.FirstOrDefault(
                    Function(r) Not r.IsHeader AndAlso String.Equals(r.Key, chosen, StringComparison.Ordinal))
            End Get
            Set(value As AdjustmentPresetChoiceRow)
                ' Die Liste meldet beim Neuaufbau kurz Nothing; die Wahl setzt danach der Aufbau.
                If value Is Nothing Then Return
                Dim resolved = AdjustmentPresetChoiceRow.Resolve(DialogFilterChoiceRows, value, DialogSelectedFilterChoiceRow)
                If resolved IsNot Nothing AndAlso Not resolved.IsHeader Then DialogSelectedFilterChoice = resolved.Key
                If resolved IsNot value Then Me.RaisePropertyChanged(NameOf(DialogSelectedFilterChoiceRow))
            End Set
        End Property

        ''' <summary>Baut die Zeilen der Auswahlliste aus <see cref="DialogFilterChoices"/> neu.</summary>
        Private Sub RebuildDialogFilterChoiceRows()
            DialogFilterChoiceRows.Clear()
            Dim rows As List(Of AdjustmentPresetChoiceRow)
            Dim listing = If(IsDialogFilterSourceAdjustmentPreset, AdjustmentPresetStore.Cached, Nothing)
            If listing IsNot Nothing Then
                ' Ueber die Kennung: zwei Anpassungen koennen denselben Anzeigepfad tragen, der
                ' Eintrag der zweiten traegt dann eine Zahl dahinter (DialogPresetChoiceLabels).
                Dim labelById As New Dictionary(Of String, String)(StringComparer.Ordinal)
                For Each pair In _dialogFilterChoiceIds
                    labelById(pair.Value) = pair.Key
                Next
                rows = AdjustmentPresetChoiceRow.BuildTree(
                    listing.Presets.Where(Function(p) labelById.ContainsKey(p.Id)),
                    Function(p) labelById(p.Id))
            Else
                rows = AdjustmentPresetChoiceRow.BuildFlat(DialogFilterChoices)
            End If
            For Each row In rows
                DialogFilterChoiceRows.Add(row)
            Next
        End Sub

        Public Property DialogFilterStrength As Integer
            Get
                Return _dialogFilterStrength
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogFilterStrength, Math.Max(0, Math.Min(100, value)))
            End Set
        End Property

        ''' Überschreiben blendet Format, Ziel und Namenszusatz aus: die Datei behält Pfad und Endung.
        Public Property DialogBatchFilterOverwrite As Boolean
            Get
                Return _dialogBatchFilterOverwrite
            End Get
            Set(value As Boolean)
                If _dialogBatchFilterOverwrite = value Then Return
                _dialogBatchFilterOverwrite = value
                ' Die Wahl bleibt über Sitzungen erhalten.
                AppSettingsService.SaveBatchFilterOverwriteOriginals(value)
                ' Beim Ueberschreiben startet die Qualitaet auf 95 (dem frueheren festen Wert),
                ' bei Kopien gilt wieder die Einstellung.
                DialogJpgQuality = If(value, 95, DefaultJpgQuality())
                ' Der Rückfallwert des Doppelklicks hängt an derselben Wahl und muss mitgemeldet
                ' werden - die Bindung am Regler liest ihn sonst nie neu.
                Me.RaisePropertyChanged(NameOf(DialogJpgQualityDefault))
                Me.RaisePropertyChanged(NameOf(DialogBatchFilterOverwrite))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsOptions))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsMetaOptions))
                Me.RaisePropertyChanged(NameOf(DialogWidth))
                Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogOverwriteJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogFilterAppendNameVisible))
                ' Trifft das Ueberschreiben Photoshop-Dateien, faellt das Entrauschen weg
                ' und mit ihm "Ohne Filter", das allein aus dem Entrauschen besteht.
                If IsDialogBatchDenoiseLockedByRecipes AndAlso IsDialogFilterSourceNone Then
                    DialogFilterSourceKind = BatchFilterDialogResult.SourceFilter
                End If
                RaiseDialogBatchDenoiseChanged()
            End Set
        End Property

        ' ── Gebackene Vorgänge im Stapel ────────────────────────────────────────
        '
        ' Bei einer RAW- oder PSD-Quelle stecken Entrauschen, Objektentfernen, Retusche und Striche
        ' NICHT in der Datei, sondern nur als Vermerk daneben (siehe
        ' ImageProcessor.HasPendingBakedOperations). Ein Stapel, der sie stillschweigend mitrechnet,
        ' liefe je Bild minutenlang; einer, der sie stillschweigend weglässt, gäbe Bilder ohne die
        ' Arbeit aus, die man hineingesteckt hat. Deshalb ein Kästchen - und zwar nur dann, wenn in
        ' der Auswahl wirklich etwas offen ist. Ein Kästchen, das bei jedem Stapel dasteht und
        ' meistens nichts tut, ist schlimmer als keines.
        Private _dialogPendingBakedCount As Integer = 0
        Private _dialogApplyPendingBaked As Boolean = False

        ''' <summary>Wie viele Bilder der Auswahl einen offenen Vorgang tragen. Wird vor dem Öffnen
        ''' eines Stapel-Dialogs gesetzt.</summary>
        Public Property DialogPendingBakedCount As Integer
            Get
                Return _dialogPendingBakedCount
            End Get
            Set(value As Integer)
                If _dialogPendingBakedCount = value Then Return
                _dialogPendingBakedCount = Math.Max(0, value)
                Me.RaisePropertyChanged(NameOf(DialogPendingBakedCount))
                Me.RaisePropertyChanged(NameOf(IsDialogPendingBakedAvailable))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertPendingBakedVisible))
                Me.RaisePropertyChanged(NameOf(DialogPendingBakedLabel))
            End Set
        End Property

        Public ReadOnly Property IsDialogPendingBakedAvailable As Boolean
            Get
                Return _dialogPendingBakedCount > 0
            End Get
        End Property

        ''' <summary>Derselbe Haken im KONVERTIEREN-Dialog. Er sitzt dort im gemeinsamen
        ''' Speichern-unter-Block, und der steht auch beim Speichern aus dem Editor und beim
        ''' Sammel-Export - beide bringen ihre eigene Frage danach schon mit (der Export als eigenes
        ''' Kaestchen, der Editor gar nicht, weil dort das Arbeitsbild gilt). Deshalb haengt die
        ''' Sichtbarkeit hier zusaetzlich an der Dialogart, sonst stuende das Kaestchen zweimal
        ''' oder an einer Stelle, an der es nichts entscheidet.</summary>
        Public ReadOnly Property IsDialogConvertPendingBakedVisible As Boolean
            Get
                Return _dialogPendingBakedCount > 0 AndAlso _dialogKind = AppDialogKind.BatchConvert
            End Get
        End Property

        ''' <summary>Die Gruppe "Entrauschen" im KONVERTIEREN-Dialog, wie in "Exportieren nach".
        ''' Nicht beim Ziel DNG: das packt die RAW nur um (DngConverterService), ein Entrauschen
        ''' kaeme darin nicht an. Bei "DNG linear" schon: dort wird es eingerechnet.</summary>
        Public ReadOnly Property IsDialogConvertDenoiseVisible As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchConvert AndAlso
                       Not String.Equals(_dialogSelectedFormat, "DNG", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Private _dialogConvertLensCorrection As Boolean = True

        ''' <summary>Nur im KONVERTIEREN-Dialog mit Ziel "DNG linear": die Objektivkorrektur in die
        ''' Datei rechnen. Vorbelegt mit der Einstellung zur Objektivkorrektur.</summary>
        Public ReadOnly Property IsDialogConvertLensCorrectionVisible As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchConvert AndAlso
                       String.Equals(_dialogSelectedFormat, SaveAsDialogResult.LinearDngFormat, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public Property DialogConvertLensCorrection As Boolean
            Get
                Return _dialogConvertLensCorrection
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogConvertLensCorrection, value)
            End Set
        End Property

        Private _dialogLosslessJpegToJxl As Boolean = True

        ''' <summary>Nur im KONVERTIEREN-Dialog und nur mit Ziel JPEG XL: unbearbeitete JPEG
        ''' verlustfrei umpacken. Vorgabe AN - umgepackt ist die Datei kleiner UND ohne jeden
        ''' Verlust; neu kodiert ginge beides nur auf Kosten des anderen.</summary>
        Public ReadOnly Property IsDialogConvertLosslessJpegVisible As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchConvert AndAlso
                       String.Equals(_dialogSelectedFormat, "JXL", StringComparison.OrdinalIgnoreCase) AndAlso
                       JxlEncodeService.CanTranscodeJpeg
            End Get
        End Property

        Public Property DialogLosslessJpegToJxl As Boolean
            Get
                Return _dialogLosslessJpegToJxl
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogLosslessJpegToJxl, value)
            End Set
        End Property

        ''' <summary>Die Beschriftung nennt die ANZAHL: "mitrechnen" allein sagt nicht, ob es um ein
        ''' Bild oder um zweihundert geht - und genau daran hängt, ob man Minuten oder Stunden
        ''' wartet.</summary>
        Public ReadOnly Property DialogPendingBakedLabel As String
            Get
                ' Einzahl als eigener Text statt "(1 Bilder)". Eine Zahl in Klammern haette das
                ' umgangen, sagt aber nicht, WOVON sie eine ist.
                If _dialogPendingBakedCount = 1 Then
                    Return LocalizationService.T("Gespeicherte Bearbeitung mitrechnen (1 Bild)")
                End If
                Return String.Format(LocalizationService.T("Gespeicherte Bearbeitung mitrechnen ({0} Bilder)"),
                                     _dialogPendingBakedCount)
            End Get
        End Property

        ''' <summary>Der Haken selbst. Vorgabe AUS: es kostet mehrere Minuten je Bild, und was so
        ''' lange dauert, sagt man an.</summary>
        Public Property DialogApplyPendingBaked As Boolean
            Get
                Return _dialogApplyPendingBaked
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogApplyPendingBaked, value)
            End Set
        End Property

        ''' <summary>Vor einem Stapel-Dialog aufzurufen: zählt die betroffenen Bilder und setzt den
        ''' Haken zurück. Zurückgesetzt wird bewusst - die Entscheidung gehört zum Lauf und nicht
        ''' zum Programm.
        '''
        ''' ZÄHLEN KOSTET DATEIZUGRIFFE: je markiertem RAW oder PSD wird die Begleitdatei geöffnet
        ''' und gelesen. Bei mehreren hundert Bildern auf einem Netzlaufwerk steht die Oberfläche
        ''' still, bis der Dialog aufgeht - deshalb läuft das Lesen im Hintergrund.</summary>
        Public Async Function PreparePendingBakedOptionAsync(paths As IEnumerable(Of String)) As Task
            DialogApplyPendingBaked = False
            ' Die Aufzählung wird VOR dem Wechsel auf den Hintergrund festgehalten: sie kommt aus
            ' einer Auswahl der Oberfläche, und die darf sich nebenher ändern.
            Dim fixedPaths = If(paths, Enumerable.Empty(Of String)()).ToList()
            Dim affected = 0
            Try
                affected = Await Task.Run(Function() ImageProcessor.CountPathsWithPendingBakedOperations(fixedPaths))
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.PreparePendingBakedOption", ex)
            End Try
            DialogPendingBakedCount = affected
        End Function

        Public Property DialogBatchFilterAppendName As Boolean
            Get
                Return _dialogBatchFilterAppendName
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogBatchFilterAppendName, value)
            End Set
        End Property

        Public ReadOnly Property IsDialogFilterAppendNameVisible As Boolean
            Get
                Return Not _dialogBatchFilterOverwrite
            End Get
        End Property

        Private Sub RebuildDialogFilterChoices()
            DialogFilterChoices.Clear()
            _dialogFilterChoicePaths.Clear()
            _dialogFilterChoiceNames.Clear()
            _dialogFilterChoiceIds.Clear()

            If IsDialogFilterSourceFilter Then
                ' "Keine" ist der neutrale Eintrag des Editors und im Stapel sinnlos.
                For Each name In ImageAdjustments.FilterPresetNames.Where(Function(n) Not String.Equals(n, "Keine", StringComparison.OrdinalIgnoreCase))
                    Dim label = If(ImageAdjustments.IsBuiltInLook(name), LocalizationService.T(name), name)
                    _dialogFilterChoiceNames(label) = name
                    DialogFilterChoices.Add(label)
                Next
            ElseIf IsDialogFilterSourceNone Then
                ' Wie bei der Automatik ein fester Eintrag, damit die Auswahl nicht leer ist. Ob der
                ' Knopf frei ist, entscheidet hier das Entrauschen (BatchFilterHasNothingToDo).
                DialogFilterChoices.Add(LocalizationService.T("Ohne Filter"))
            ElseIf IsDialogFilterSourceAuto Then
                ' Genau ein fester Eintrag: er hält die Auswahl nicht-leer, damit
                ' IsDialogPrimaryEnabled den Knopf freigibt. Sichtbar ist die Zeile hier ohnehin
                ' nicht - gemessen wird an der Auswahl, nicht an der Anzeige.
                DialogFilterChoices.Add(LocalizationService.T("Automatische Bildverbesserung"))
            ElseIf IsDialogFilterSourceAdjustmentPreset Then
                ' Anpassungsvorlagen liegen als Dateien im Ordner der Anpassungen. Die Liste zeigt
                ' sie mit Ordnerpfad, gefunden werden sie ueber ihre KENNUNG: zwei gleichen Namens
                ' in verschiedenen Ordnern bleiben auseinander. Kein Pfad zum Waehlen, also bleibt
                ' _dialogFilterChoicePaths leer.
                '
                ' NUR DER GEMERKTE STAND, kein Plattenzugriff: der Ordner kann entfernt liegen.
                ' Gelesen wird im Hintergrund, wenn der Dialog aufgeht
                ' (RefreshDialogAdjustmentPresets); kommt dabei etwas anderes heraus, wird die
                ' Liste neu aufgebaut.
                Dim listing = AdjustmentPresetStore.Cached
                If listing IsNot Nothing Then
                    For Each entry In DialogPresetChoiceLabels(listing)
                        _dialogFilterChoiceNames(entry.Label) = entry.Preset.Name
                        _dialogFilterChoiceIds(entry.Label) = entry.Preset.Id
                        DialogFilterChoices.Add(entry.Label)
                    Next
                End If
            Else
                Dim settings = AppSettingsService.Load()
                Dim entries = If(IsDialogFilterSourceXmpPreset,
                                 settings.LightroomPresets.Select(Function(p) (p.Name, p.Path)),
                                 settings.LutPresets.Select(Function(p) (p.Name, p.Path)))
                For Each entry In entries
                    If String.IsNullOrWhiteSpace(entry.Path) OrElse Not File.Exists(entry.Path) Then Continue For
                    Dim label = If(String.IsNullOrWhiteSpace(entry.Name), IO.Path.GetFileNameWithoutExtension(entry.Path), entry.Name)
                    If _dialogFilterChoicePaths.ContainsKey(label) Then Continue For
                    _dialogFilterChoicePaths(label) = entry.Path
                    DialogFilterChoices.Add(label)
                Next
            End If

            ' Eine LUT ist ein fertiger Look, kein Effekt mit halber Grundstärke: sie startet voll.
            If Not IsDialogFilterSourceFilter Then DialogFilterStrength = 100
            RebuildDialogFilterChoiceRows()
            DialogSelectedFilterChoice = If(DialogFilterChoices.Count > 0, DialogFilterChoices(0), "")
            ' Auch wenn die Wahl dieselbe blieb und ihr Setter deshalb ausstieg: sonst stünde noch die
            ' Stärke aus dem vorigen Lauf da.
            ApplyDialogStartStrength()
            ' Auch wenn der Eintrag gleich heisst wie vorher: die Zeilen sind neu.
            Me.RaisePropertyChanged(NameOf(DialogSelectedFilterChoiceRow))
            ' HIER und nicht nur im Setter darüber: der steigt aus, wenn sich der Wert nicht ändert -
            ' und von "keine Auswahl" auf "keine Auswahl" ändert sich nichts, während die LISTE
            ' darunter gewechselt hat. Ohne diese Meldung bliebe der Knopf aus einer früheren Quelle
            ' bedienbar, obwohl jetzt nichts mehr zu wählen ist.
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        Private Function DialogFilterChoiceName(label As String) As String
            Dim name As String = Nothing
            If _dialogFilterChoiceNames.TryGetValue(If(label, ""), name) Then Return name
            Return If(label, "")
        End Function

        ''' Sichtbarer Eintrag -> Kennung der Anpassungsvorlage. Der Eintrag traegt den Ordnerpfad,
        ''' der Lauf findet die Vorlage ueber die Kennung, auch wenn sie inzwischen verschoben oder
        ''' umbenannt wurde.
        Private ReadOnly _dialogFilterChoiceIds As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

        ''' <summary>Die Eintraege der Anpassungsvorlagen im Stapeldialog, in der Reihenfolge des
        ''' Baums, wie die Auswahlliste sie zeigt: der Hauptordner zuerst, dann jeder Ordner vor
        ''' seinen Unterordnern. Der Eintrag ist der Anzeigepfad.
        '''
        ''' JEDE ANPASSUNG BEKOMMT EINEN EIGENEN EINTRAG. Zwei koennen denselben Anzeigepfad tragen
        ''' ("A / B" im Hauptordner und "B" im Ordner "A", oder zwei Namen, die sich nur in Gross
        ''' und Klein unterscheiden). Weil der Dialog ueber den Eintrag zur Kennung findet, bekommt
        ''' die zweite eine Zahl dahinter; sonst liesse sie sich gar nicht waehlen.</summary>
        Private Shared Function DialogPresetChoiceLabels(listing As AdjustmentPresetListing) As List(Of (Label As String, Preset As AdjustmentPresetFile))
            Dim result As New List(Of (Label As String, Preset As AdjustmentPresetFile))()
            Dim used As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each preset In AdjustmentPresetChoiceRow.BuildTree(listing.Presets).
                                   Where(Function(r) r.Preset IsNot Nothing).Select(Function(r) r.Preset)
                Dim baseLabel = preset.DisplayPath
                If String.IsNullOrWhiteSpace(baseLabel) Then Continue For
                Dim label = baseLabel
                Dim counter = 2
                While used.Contains(label)
                    label = baseLabel & " (" & counter.ToString(Globalization.CultureInfo.InvariantCulture) & ")"
                    counter += 1
                End While
                used.Add(label)
                result.Add((label, preset))
            Next
            Return result
        End Function

        ''' <summary>Die Kennung der gewaehlten Anpassungsvorlage, leer bei jeder anderen Quelle.</summary>
        Private Function DialogFilterChoiceId(label As String) As String
            Dim id As String = Nothing
            If _dialogFilterChoiceIds.TryGetValue(If(label, ""), id) Then Return id
            Return ""
        End Function

        ''' <summary>Liest den Ordner der Anpassungen im Hintergrund, wenn "Anpassungen anwenden"
        ''' oder "Exportieren nach" aufgeht, ohne das Oeffnen aufzuhalten. Steht die Quelle
        ''' Anpassungsvorlage dann gerade offen und hat sich die Liste geaendert, wird sie neu
        ''' aufgebaut; die gewaehlte bleibt gewaehlt, solange es sie noch gibt.</summary>
        Private Async Sub RefreshDialogAdjustmentPresets()
            Try
                Await Task.Run(Function() AdjustmentPresetStore.LoadCurrent())
                If Not IsDialogFilterSourceAdjustmentPreset Then Return
                If _dialogKind <> AppDialogKind.BatchFilter AndAlso _dialogKind <> AppDialogKind.ExportTo Then Return
                Dim listing = AdjustmentPresetStore.Cached
                If listing Is Nothing Then Return
                ' Unveraendert, wenn jeder Eintrag noch dieselbe Kennung meint und keiner fehlt oder
                ' dazukam (umbenannt oder verschoben aendert den Eintrag).
                Dim fresh = DialogPresetChoiceLabels(listing)
                Dim existingId As String = Nothing
                If fresh.Count = _dialogFilterChoiceIds.Count AndAlso
                   fresh.All(Function(e) _dialogFilterChoiceIds.TryGetValue(e.Label, existingId) AndAlso
                                         String.Equals(existingId, e.Preset.Id, StringComparison.Ordinal)) Then Return
                Dim selectedId = DialogFilterChoiceId(_dialogSelectedFilterChoice)
                RebuildDialogFilterChoices()
                Dim again = _dialogFilterChoiceIds.FirstOrDefault(Function(pair) String.Equals(pair.Value, selectedId, StringComparison.Ordinal)).Key
                If Not String.IsNullOrEmpty(again) Then DialogSelectedFilterChoice = again
            Catch ex As Exception
                ' Async Sub: eine Ausnahme landete sonst beim Dispatcher.
                DiagnosticLogService.LogException("MainWindowViewModel.RefreshDialogAdjustmentPresets", ex)
            End Try
        End Sub

        ' ── „Exportieren nach" (Galerie): Sammel-Export ─────────────────────────
        ' Ein Look aus EINER Liste (eingebaute Filter + gespeicherte XMP-/LUT-Vorgaben),
        ' dazu Auto-Verbesserung, Wasserzeichen-Vorgabe, Bildgröße und Metadaten. Der Dialog
        ' nutzt den gemeinsamen SaveAs-Block (Format/Qualität/Ziel/Muster/Übernehmen).

        Private _dialogExportUseFilter As Boolean
        Private _dialogExportUseWatermark As Boolean
        Private _dialogExportUseResize As Boolean
        Private _dialogWatermarkKeepSize As Boolean
        Private _dialogExportPreserveMetadata As Boolean = True
        Private _dialogSaveAsPreserveExif As Boolean = True
        Private _dialogCopyright As String = ""

        ''' Die Sektionen des Sammel-Exports. Ist eine aus, bleibt ihr Formular verborgen UND ihre
        ''' Einstellungen wirken nicht - der Nutzer sieht genau das, was angewendet wird.
        Public Property DialogExportUseFilter As Boolean
            Get
                Return _dialogExportUseFilter
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogExportUseFilter, value)
                ' Abgeschaltet wirkt die Vorgabe nicht, dann darf eine leere Liste den Export auch
                ' nicht aufhalten.
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogExportUseWatermark As Boolean
            Get
                Return _dialogExportUseWatermark
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogExportUseWatermark, value)
            End Set
        End Property

        Private _dialogExportUseCrop As Boolean
        Private _dialogExportCropAspect As String = ""

        Public Property DialogExportUseCrop As Boolean
            Get
                Return _dialogExportUseCrop
            End Get
            Set(value As Boolean)
                If _dialogExportUseCrop = value Then Return
                Me.RaiseAndSetIfChanged(_dialogExportUseCrop, value)
                RefreshDialogExportBaseSize()
            End Set
        End Property

        ''' <summary>Das Verhaeltnis, auf das der Export zuschneidet; leer ohne Zuschnitt.</summary>
        Private ReadOnly Property DialogExportCropInUse As String
            Get
                Return If(_dialogExportUseCrop, _dialogExportCropAspect, "")
            End Get
        End Property

        ''' <summary>Die Verhaeltnisse des Zuschneiderahmens samt den eigenen, jedes einmal: hoch oder quer
        ''' folgt beim Export dem Bild.</summary>
        Public ReadOnly Property DialogExportCropAspects As New ObservableCollection(Of String)(
            CropAspectRatios.WithoutOrientation(CropAspectRatios.FixedNames, Array.Empty(Of String)()))

        Public Property DialogExportCropAspect As String
            Get
                Return _dialogExportCropAspect
            End Get
            Set(value As String)
                ' Faellt der gewaehlte Eintrag aus der Liste, meldet das Auswahlfeld Nothing.
                If String.IsNullOrEmpty(value) OrElse _dialogExportCropAspect = value Then Return
                Me.RaiseAndSetIfChanged(_dialogExportCropAspect, value)
                If _dialogExportUseCrop Then RefreshDialogExportBaseSize()
            End Set
        End Property

        ''' <summary>Fuellt die Liste und stellt die gemerkte Wahl wieder her. Gibt es ein gemerktes eigenes
        ''' Verhaeltnis nicht mehr, ist der Zuschnitt aus.</summary>
        Private Sub PrepareDialogExportCrop(settings As AppSettings)
            DialogExportCropAspect = CropAspectRatios.FixedNames(0)
            CropAspectRatios.SyncChoices(DialogExportCropAspects, CropAspectRatios.FixedNames)
            Dim remembered = DialogExportCropAspects.FirstOrDefault(
                Function(name) CropAspectRatios.AreSame(name, CropAspectRatios.LongSideFirst(settings.ExportToCropAspect)))
            DialogExportUseCrop = settings.ExportToUseCrop AndAlso remembered IsNot Nothing
            DialogExportCropAspect = If(remembered, CropAspectRatios.FixedNames(0))
        End Sub

        Public Property DialogExportUseResize As Boolean
            Get
                Return _dialogExportUseResize
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogExportUseResize, value)
                ' Ohne Größenänderung gibt es nichts, wovon das Wasserzeichen sich abkoppeln könnte.
                Me.RaisePropertyChanged(NameOf(IsDialogWatermarkKeepSizeVisible))
            End Set
        End Property

        ''' <summary>„Wasserzeichen nicht mitskalieren": normalerweise gelten Größe und Randabstand
        ''' der Vorlage für das ORIGINALBILD und schrumpfen mit der Verkleinerung mit. Ist der
        ''' Schalter an, gelten sie für das FERTIGE Bild - das Wasserzeichen wird also erst nach dem
        ''' Verkleinern in seiner eingestellten Größe aufgebracht und ist auf jeder Ausgabegröße
        ''' gleich groß.</summary>
        Public Property DialogWatermarkKeepSize As Boolean
            Get
                Return _dialogWatermarkKeepSize
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogWatermarkKeepSize, value)
            End Set
        End Property

        ''' Nur im Sammel-Export und nur bei aktiver Größenänderung sinnvoll - das Wasserzeichen-
        ''' Formular teilen sich beide Dialoge, im Einzeldialog wird nichts skaliert.
        Public ReadOnly Property IsDialogWatermarkKeepSizeVisible As Boolean
            Get
                Return _dialogKind = AppDialogKind.ExportTo AndAlso _dialogExportUseResize
            End Get
        End Property


        ''' <summary>Bereitet die eingebetteten Formulare vor: sie binden DIESELBEN Eigenschaften
        ''' wie die Einzeldialoge, also muessen deren Listen/Startwerte hier genauso gefuellt werden.</summary>
        Private Sub PrepareDialogExportForms(settings As AppSettings, samplePath As String)
            ' Filter-Formular (Quelle/Vorgabe/Staerke)
            _dialogFilterNoneAllowed = False
            _dialogFilterSourceKind = BatchFilterDialogResult.SourceFilter
            _dialogFilterStrength = 100
            RebuildDialogFilterChoices()

            ' Wasserzeichen-Liste
            _dialogWatermarkPresets.Clear()
            DialogWatermarkPresetNames.Clear()
            For Each preset In settings.WatermarkPresets
                _dialogWatermarkPresets.Add(preset)
                DialogWatermarkPresetNames.Add(preset.Name)
            Next
            Dim lastName = AppSettingsService.NormalizePresetName(settings.LastWatermarkPresetName)
            Dim selectedPreset = _dialogWatermarkPresets.FirstOrDefault(Function(p) String.Equals(p.Name, lastName, StringComparison.OrdinalIgnoreCase))
            If selectedPreset Is Nothing Then selectedPreset = _dialogWatermarkPresets.FirstOrDefault()
            DialogSelectedWatermarkPresetName = If(selectedPreset?.Name, "")
            LoadWatermarkPresetIntoDialogFields(selectedPreset)

            ' Groessen-Formular - wie in ShowBatchResizeAsync, inklusive Beispielmasse fuer die
            ' Seitenverhaeltnis-Rechnung.
            _dialogBatchResizeWidthText = If(settings.LastBatchResizeWidth > 0, settings.LastBatchResizeWidth.ToString(CultureInfo.InvariantCulture), "")
            _dialogBatchResizeHeightText = If(settings.LastBatchResizeHeight > 0, settings.LastBatchResizeHeight.ToString(CultureInfo.InvariantCulture), "")
            _dialogBatchResizeLockAspect = settings.LastBatchResizeLockAspect
            _dialogBatchResizeNoUpscale = settings.LastBatchResizeNoUpscale
            _dialogBatchResizeLongEdge = settings.LastBatchResizeLongEdge
            _dialogBatchResizeRotateBox = settings.LastBatchResizeRotateBox
            If _dialogBatchResizeLongEdge Then _dialogBatchResizeLockAspect = True
            _dialogBatchResizeInterpolation = ParseResizeInterpolationMode(settings.LastBatchResizeInterpolation)
            _dialogBatchResizeScalePercent = settings.LastBatchResizeScalePercent
            _dialogBatchResizeSourceWidth = 0
            _dialogBatchResizeSourceHeight = 0
            _dialogExportSamplePath = If(samplePath, "")
            If Not String.IsNullOrWhiteSpace(samplePath) AndAlso File.Exists(VariantKey.FileOf(samplePath)) Then
                Try
                    Dim size = GalleryViewModel.BatchResizeBaseSize(samplePath, _dialogExportUseDenoise, DialogExportCropInUse)
                    _dialogBatchResizeSourceWidth = size.Width
                    _dialogBatchResizeSourceHeight = size.Height
                Catch
                End Try
            End If
            If _dialogBatchResizeScalePercent > 0 Then SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
            If _dialogBatchResizeLongEdge Then CollapseBatchResizeToLongEdge()
            _dialogBatchResizeEdgeEditing = False
            RaiseDialogBatchResizeProperties()

            For Each name In {NameOf(DialogFilterSourceKind), NameOf(IsDialogFilterSourceFilter),
                              NameOf(IsDialogFilterSourceAdjustmentPreset),
                              NameOf(IsDialogFilterSourceXmpPreset), NameOf(IsDialogFilterSourceLut),
                              NameOf(IsDialogFilterSourceAuto),
                              NameOf(IsDialogFilterFileVisible), NameOf(IsDialogFilterStrengthVisible),
                              NameOf(IsDialogFilterChoiceVisible), NameOf(DialogSelectedWatermarkPresetName)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        Public Async Function ShowExportToAsync(fileCount As Integer, Optional currentFolder As String = "",
                                                Optional samplePath As String = Nothing,
                                                Optional deepSourceAvailable As Boolean = False,
                                                Optional denoiseSources As IReadOnlyList(Of String) = Nothing) As Task(Of ExportToDialogResult)
            ' <denoiseSources>: die Quellen, damit nach dem Dialog nur nach den Modellen gefragt wird,
            ' die sie brauchen (EnsureBatchModelsAsync).
            ' <deepSourceAvailable>: unter den Quellen ist eine, aus der eine Datei mit 16 Bit
            ' entstehen kann; dann bietet der Dialog die Farbtiefe an (IsDialogBitDepthVisible).
            SetDialogDeepSource(deepSourceAvailable)
            RefreshDialogAdjustmentPresets()
            Dim settings = AppSettingsService.Load()
            ' Zuletzt benutzte Zusammenstellung wiederherstellen - ein Sammel-Export wird meist mit
            ' denselben Bausteinen wiederholt.
            _dialogBatchOverwriteAvailable = True
            ResetDialogUpscaleModel()
            ' Entrauschen: Gruppe aus, und ohne den Knopf "Aus" - im Export schaltet der Haken.
            ResetDialogBatchDenoise()
            _dialogDenoiseOffAllowed = False
            _dialogDenoiseInExport = True
            RaiseDialogBatchDenoiseChanged()
            DialogExportUseFilter = settings.ExportToUseFilter
            DialogExportUseWatermark = settings.ExportToUseWatermark
            DialogExportUseResize = settings.ExportToUseResize
            PrepareDialogExportCrop(settings)
            DialogWatermarkKeepSize = settings.ExportToWatermarkKeepSize
            DialogTargetNamePattern = AppSettingsService.Load().LastTargetNamePattern
            FillDialogSaveAsNameChoices("", LocalizationService.T("Name der Quelle"), DialogTargetNamePattern)
            ' Aufnahmedaten fuer die Muster-Platzhalter nicht ueber Dialogoeffnungen hinweg
            ' mitschleppen: sonst stehen geaenderte Dateien mit alten Werten im Namen.
            _dialogBatchRenameExifCache.Clear()
            ResetDialogSaveAsMetaOptions()
            ' FPX auch hier: ein Sammel-Export darf weiterbearbeitbare Projekte liefern,
            ' nicht nur fertige Bilder (SaveImage schreibt das Buendel).
            SetDialogFormats(includeFpx:=True)
            DialogSelectedFormat = NormalizeSaveAsFormat(DefaultSaveFormat(allowFpx:=True))
            DialogJpgQuality = DefaultJpgQuality()
            ResetDialogSaveAsTarget()
            InitDialogTargetFolder(currentFolder)
            _dialogBatchResizeManyImages = fileCount > 1
            PrepareDialogExportForms(settings, samplePath)
            Me.RaisePropertyChanged(NameOf(IsSaveAsImmichAvailable))

            Dim title = String.Format(LocalizationService.T("Exportieren nach ({0} Dateien)"), fileCount)
            Dim result = Await ShowDialogAsync(AppDialogKind.ExportTo,
                                               title,
                                               "Stelle den Export zusammen - die Originale bleiben unangetastet.",
                                               "",
                                               "Exportieren",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing

            PersistDialogTargetFolderIfLocal()
            PersistDialogTargetNamePattern()
            PersistDialogTakeOverOptions()
            AppSettingsService.SaveExportToSections(_dialogExportUseFilter, _dialogExportUseWatermark, _dialogExportUseResize,
                                                    _dialogWatermarkKeepSize, _dialogExportUseCrop, _dialogExportCropAspect)

            ' Nur AKTIVE Sektionen fliessen ins Ergebnis - was der Dialog verbirgt, wirkt auch nicht.
            ' Die automatische Bildverbesserung ist die vierte QUELLE des Filter-Formulars, kein
            ' eigener Schalter - so steht sie im Dialog nur einmal.
            Dim lookKind = ""
            Dim lookName = ""
            Dim lookId = ""
            Dim lookPath = ""
            Dim autoEnhance = False
            If _dialogExportUseFilter Then
                If String.Equals(_dialogFilterSourceKind, BatchFilterDialogResult.SourceAuto, StringComparison.OrdinalIgnoreCase) Then
                    autoEnhance = True
                Else
                    lookKind = _dialogFilterSourceKind
                    Dim selectedLabel = If(_dialogSelectedFilterChoice, "")
                    lookName = DialogFilterChoiceName(selectedLabel)
                    lookId = DialogFilterChoiceId(selectedLabel)
                    _dialogFilterChoicePaths.TryGetValue(selectedLabel, lookPath)
                    If String.IsNullOrWhiteSpace(lookName) Then lookKind = ""
                End If
            End If

            Dim width = 0
            Dim height = 0
            Dim scalePercent = 0
            If _dialogExportUseResize Then
                width = ParseResizeDimension(_dialogBatchResizeWidthText)
                height = ParseResizeDimension(_dialogBatchResizeHeightText)
                scalePercent = _dialogBatchResizeScalePercent
                If width > 0 OrElse height > 0 OrElse scalePercent > 0 Then
                    AppSettingsService.SaveLastBatchResizeSettings(width, height, scalePercent,
                                                                   _dialogBatchResizeLockAspect, _dialogBatchResizeInterpolation,
                                                                   _dialogBatchResizeNoUpscale, _dialogBatchResizeLongEdge,
                                                                   _dialogBatchResizeRotateBox)
                End If
            End If

            ' Ohne Größenänderung gibt es nichts zu skalieren - der Wasserzeichen-Schalter darf dann
            ' auch nichts bedeuten, sonst wirkte eine unsichtbare Einstellung.
            Dim keepWatermarkSize = _dialogExportUseResize AndAlso _dialogWatermarkKeepSize
            ' Das Hochskalieren gehoert zum Bildgroessen-Teil und gilt nur, wenn der eingeschaltet
            ' ist - sonst wirkte eine Einstellung, die der Nutzer gerade nicht sieht. Dieselbe
            ' Regel wie beim Wasserzeichen eine Zeile darueber. Steht HIER und nicht im
            ' Initialisierer darunter: ein Kommentar innerhalb einer solchen Liste bricht in VB
            ' die Zeilenfortsetzung nach dem Komma ab.
            Dim upscaleModel = If(_dialogExportUseResize, If(_dialogUpscaleModelKey, ""), "")
            ' Und beim Hochskalieren bestimmt das Modell die Groesse allein: die Felder sind dann
            ' gar nicht zu sehen, also darf auch nichts wirken, was vom letzten Mal darin steht.
            If upscaleModel.Length > 0 Then
                width = 0
                height = 0
                scalePercent = 0
            End If

            Dim exportDenoise = If(_dialogExportUseDenoise, TakeDialogBatchDenoiseRequest(), Nothing)
            Dim order = New ExportToDialogResult With {
                .ApplyPendingBaked = _dialogApplyPendingBaked,
                .AutoEnhance = autoEnhance,
                .LookKind = lookKind,
                .LookName = lookName,
                .LookId = lookId,
                .LookPath = If(lookPath, ""),
                .LookStrength = _dialogFilterStrength,
                .WatermarkPresetName = If(_dialogExportUseWatermark, If(DialogSelectedWatermarkPresetName, ""), ""),
                .WatermarkPreset = If(_dialogExportUseWatermark,
                                      BuildWatermarkPresetForRun(_dialogWatermarkPresets.FirstOrDefault(
                                          Function(pr) String.Equals(pr.Name, DialogSelectedWatermarkPresetName, StringComparison.OrdinalIgnoreCase))),
                                      Nothing),
                .WatermarkKeepSize = keepWatermarkSize,
                .CropAspect = DialogExportCropInUse,
                .ResizeWidth = width,
                .ResizeHeight = height,
                .ResizeScalePercent = scalePercent,
                .LockAspect = _dialogBatchResizeLockAspect,
                .RotateBox = _dialogBatchResizeRotateBox,
                .NoUpscale = _dialogBatchResizeNoUpscale,
                .ResizeInterpolation = _dialogBatchResizeInterpolation,
                .UpscaleModel = upscaleModel,
                .Denoise = exportDenoise,
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright,
                .NamePattern = If(_dialogTargetNamePattern, "").Trim(),
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords
            }
            ' ERST der Auftrag, DANN die Rueckfrage: waehrend des Downloads bleibt die Anwendung
            ' bedienbar, und ein anderer Dialog koennte dieselben Felder (Ziel, Format, Ueberschreiben)
            ' umstellen. Der Auftrag haelt, was bestaetigt wurde.
            If Not Await EnsureBatchModelsAsync(exportDenoise, upscaleModel, denoiseSources) Then Return Nothing
            Return order
        End Function

        ''' Vom Dialog aufgerufen, wenn der Nutzer eine .xmp/.cube-Datei außerhalb der gespeicherten
        ''' Vorgaben wählt: der Eintrag kommt oben in die Liste und wird gleich ausgewählt.
        Public Sub AddDialogFilterFileChoice(path As String)
            If String.IsNullOrWhiteSpace(path) OrElse Not File.Exists(path) Then Return
            Dim label = IO.Path.GetFileNameWithoutExtension(path)
            If String.IsNullOrWhiteSpace(label) Then Return
            If Not _dialogFilterChoicePaths.ContainsKey(label) Then
                DialogFilterChoices.Insert(0, label)
                RebuildDialogFilterChoiceRows()
            End If
            _dialogFilterChoicePaths(label) = path
            DialogSelectedFilterChoice = label
            Me.RaisePropertyChanged(NameOf(DialogSelectedFilterChoiceRow))
        End Sub

        ' ── Entrauschen im Stapel ──────────────────────────────────────────────────────────────
        '
        ' Zusaetzlich zum Look und unabhaengig von dessen Quelle. Drei Stellungen: aus, eine feste
        ' Staerke fuer alle Bilder, oder je Bild gemessen (DenoiseModelService.SuggestFor). RAWs in
        ' der RAW-Stufe, alles andere mit dem Bildmodell. Die Stellung steht bei jedem Oeffnen auf aus, Staerke und
        ' Restkorn werden gemerkt - Begruendung bei AppSettings.BatchDenoiseStrength.

        Public Const BatchDenoiseOff As String = "Off"
        Public Const BatchDenoiseFixed As String = "Fixed"
        Public Const BatchDenoiseAuto As String = "Auto"

        Private _dialogBatchDenoiseMode As String = BatchDenoiseOff
        Private _dialogBatchDenoiseStrength As Integer = 100
        Private _dialogBatchDenoiseGrain As Integer = 50

        ''' <summary>Gibt es ueberhaupt ein Modell? Sonst steht statt der Knoepfe ein Hinweis da.
        ''' Ebenso, wenn das Ueberschreiben Photoshop-Dateien trifft (siehe
        ''' <see cref="IsDialogBatchDenoiseLockedByRecipes"/>).</summary>
        Public ReadOnly Property IsDialogBatchDenoiseAvailable As Boolean
            Get
                If IsDialogBatchDenoiseLockedByRecipes Then Return False
                ' Ein fehlendes Modell wird vor dem Lauf nachgefragt, siehe EnsureBatchModelsAsync.
                Return AiModelService.RuntimeAvailable
            End Get
        End Property

        Public ReadOnly Property DialogBatchDenoiseMissingHint As String
            Get
                If IsDialogBatchDenoiseLockedByRecipes Then
                    Return LocalizationService.T("Beim Überschreiben bekommen Photoshop-Dateien nur neue Anpassungen, Entrauschen braucht dort neue Bilddaten. Zum Entrauschen neue Dateien schreiben lassen.")
                End If
                Return EditorViewModel.MissingModelHint
            End Get
        End Property

        ''' <summary>Wie viele Dateien der Auswahl beim Ueberschreiben ihr Rezept in die .fpxmp
        ''' bekommen statt neuer Bilddaten (RAW und PSD, siehe GalleryViewModel.IsBatchRecipeWritable).
        ''' Gesetzt von "Anpassungen anwenden", zurueckgesetzt von jedem Dialog mit Entrauschen, damit
        ''' ein stehengebliebener Wert den Export nicht sperrt.</summary>
        Private _dialogBatchRecipeCount As Integer = 0

        ''' <summary>Wie viele dieser Dateien beim Ueberschreiben kein Entrauschen aufnehmen koennen:
        ''' die Photoshop-Dateien und die DNGs mit fertigem Bild (DenoiseModelService.UsesRawStage). Eine
        ''' RAW mit Muster nimmt es als Einstellung der RAW-Stufe ins Rezept, die anderen braeuchten
        ''' neue Bilddaten. Gesetzt und zurueckgesetzt wie _dialogBatchRecipeCount.</summary>
        Private _dialogBatchDenoiseBlockedCount As Integer = 0

        ''' <summary>Beim Ueberschreiben bekommen RAWs das Entrauschen als Rezeptwert (RawModelDenoise),
        ''' JPEGs und PNGs neue Bilddaten. Eine PHOTOSHOP-Datei oder eine DNG mit fertigem Bild kann es
        ''' nicht aufnehmen: dort waere es gebacken, und neue Bilddaten haben im Rezept keinen Platz.
        ''' Trifft das Ueberschreiben eine solche Datei, gibt es deshalb kein Entrauschen, auch nicht
        ''' fuer die Dateien daneben: ein Lauf, der
        ''' die Haelfte der Auswahl entrauscht und die andere nicht, waere nicht zu erklaeren. Die
        ''' automatische Bildverbesserung dagegen setzt nur Reglerwerte und laeuft mit.</summary>
        Public ReadOnly Property IsDialogBatchDenoiseLockedByRecipes As Boolean
            Get
                Return _dialogBatchFilterOverwrite AndAlso _dialogBatchDenoiseBlockedCount > 0
            End Get
        End Property

        ''' <summary>Was beim Ueberschreiben mit RAW- und Photoshop-Dateien geschieht. Ohne den Satz
        ''' fragt man sich, wie eine RAW-Datei ueberschrieben werden soll.</summary>
        Public ReadOnly Property IsDialogBatchRecipeHintVisible As Boolean
            Get
                Return _dialogBatchFilterOverwrite AndAlso _dialogBatchRecipeCount > 0
            End Get
        End Property

        Public Property DialogBatchDenoiseMode As String
            Get
                Return _dialogBatchDenoiseMode
            End Get
            Set(value As String)
                Dim normalized = If(value, "")
                If Not {BatchDenoiseOff, BatchDenoiseFixed, BatchDenoiseAuto}.Contains(normalized) Then normalized = BatchDenoiseOff
                If String.Equals(_dialogBatchDenoiseMode, normalized, StringComparison.Ordinal) Then Return
                _dialogBatchDenoiseMode = normalized
                RaiseDialogBatchDenoiseChanged()
            End Set
        End Property

        Public Sub SetDialogBatchDenoiseMode(mode As String) Implements IDenoiseFormHost.SetDialogBatchDenoiseMode
            DialogBatchDenoiseMode = mode
        End Sub

        ''' <summary>Den Knopf "Aus" gibt es nur in "Filter anwenden". Im Export ist das
        ''' Entrauschen eine zuschaltbare Gruppe; dort schaltet ihr Haken.</summary>
        Private _dialogDenoiseOffAllowed As Boolean = True

        Public ReadOnly Property IsDialogBatchDenoiseOffVisible As Boolean
            Get
                Return _dialogDenoiseOffAllowed
            End Get
        End Property

        Private _dialogExportUseDenoise As Boolean = False
        ''' <summary>Das Bild, dessen Groesse die Felder im Export nennen; leer in den anderen Dialogen.</summary>
        Private _dialogExportSamplePath As String = ""

        ''' <summary>Die Gruppe "Entrauschen" in "Exportieren nach". Eingeschaltet steht die
        ''' Stellung nie auf aus - sonst waere die Gruppe an und taete nichts; ausgeschaltet wirkt
        ''' sie nicht, egal was darin steht.</summary>
        Public Property DialogExportUseDenoise As Boolean
            Get
                Return _dialogExportUseDenoise
            End Get
            Set(value As Boolean)
                Dim v = value AndAlso IsDialogBatchDenoiseAvailable
                If _dialogExportUseDenoise = v Then Return
                _dialogExportUseDenoise = v
                If v AndAlso _dialogBatchDenoiseMode = BatchDenoiseOff Then DialogBatchDenoiseMode = BatchDenoiseAuto
                Me.RaisePropertyChanged(NameOf(DialogExportUseDenoise))
                RefreshDialogExportBaseSize()
            End Set
        End Property

        ''' <summary>Mit Entrauschen wird eine RAW entwickelt, ohne kommt sie je nach Einstellung aus der
        ''' eingebetteten Vorschau: die Groesse, auf die sich die Prozentwerte im Export beziehen,
        ''' wechselt mit dem Haken. Ebenso mit dem Zuschnitt auf ein Seitenverhaeltnis, der vor der
        ''' Groesse kommt.</summary>
        Private Sub RefreshDialogExportBaseSize()
            If String.IsNullOrWhiteSpace(_dialogExportSamplePath) OrElse Not File.Exists(VariantKey.FileOf(_dialogExportSamplePath)) Then Return
            Dim size = GalleryViewModel.BatchResizeBaseSize(_dialogExportSamplePath, _dialogExportUseDenoise, DialogExportCropInUse)
            If size.Width = _dialogBatchResizeSourceWidth AndAlso size.Height = _dialogBatchResizeSourceHeight Then Return
            _dialogBatchResizeSourceWidth = size.Width
            _dialogBatchResizeSourceHeight = size.Height
            If _dialogBatchResizeScalePercent <= 0 Then Return
            SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
            If _dialogBatchResizeLongEdge Then CollapseBatchResizeToLongEdge()
            RaiseDialogBatchResizeProperties()
        End Sub

        Public ReadOnly Property DialogExportDenoiseHint As String
            Get
                If Not IsDialogBatchDenoiseAvailable Then Return EditorViewModel.MissingModelHint
                Return LocalizationService.T("Entrauscht jedes Bild mit einem gelernten Modell, mit fester Stärke oder je Bild gemessen. RAW-Dateien vor Belichtung und Farbe, fertige Bilder in die Bildpunkte.")
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseOff As Boolean
            Get
                Return _dialogBatchDenoiseMode = BatchDenoiseOff
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseFixed As Boolean
            Get
                Return _dialogBatchDenoiseMode = BatchDenoiseFixed
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseAuto As Boolean
            Get
                Return _dialogBatchDenoiseMode = BatchDenoiseAuto
            End Get
        End Property

        ''' <summary>Der Hinweis "nur RAW", Staerke und Restkorn stehen nur da, wenn entrauscht wird.</summary>
        Public ReadOnly Property IsDialogBatchDenoiseModelVisible As Boolean
            Get
                Return _dialogBatchDenoiseMode <> BatchDenoiseOff AndAlso IsDialogBatchDenoiseAvailable
            End Get
        End Property

        Public Property DialogBatchDenoiseStrength As Integer
            Get
                Return _dialogBatchDenoiseStrength
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogBatchDenoiseStrength, Math.Max(0, Math.Min(100, value)))
            End Set
        End Property

        ''' <summary>Restkorn der Automatik: 50 laesst so viel Korn wie eine saubere Aufnahme mit
        ''' niedrigem ISO, jede 50 Schritte halbieren oder verdoppeln es.</summary>
        Public Property DialogBatchDenoiseGrain As Integer
            Get
                Return _dialogBatchDenoiseGrain
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogBatchDenoiseGrain, Math.Max(0, Math.Min(100, value)))
            End Set
        End Property

        ''' <summary>Die Dialoge mit Entrauschen sind "Anpassungen anwenden" und "Exportieren nach";
        ''' gesetzt beim Oeffnen. Nur fuer die Frage, ob neue Dateien entstehen
        ''' (<see cref="IsDialogBatchDenoiseNoteVisible"/>): der Export schreibt immer neue, und der
        ''' Schalter "Originale ueberschreiben" gehoert nur zum anderen Dialog.</summary>
        Private _dialogDenoiseInExport As Boolean = False

        Private _dialogBatchDenoiseNoteInRecipe As Boolean = False

        ''' <summary>"Entrauschen auch in der Beistelldatei vermerken": eine RAW, die der Stapel beim Schreiben
        ''' neuer Dateien mit Modell entrauscht, bekommt das Entrauschen auch in ihr eigenes Rezept,
        ''' das Ergebnis als .fpdnz daneben (DenoiseModelService.DenoiseRequest.NoteInRecipe).
        ''' Steht bei jedem Oeffnen auf aus, wie die Stellung des Entrauschens selbst: der Haken
        ''' schreibt neben die Originale, und das soll nie ein vergessener Haken vom letzten Mal tun.</summary>
        Public Property DialogBatchDenoiseNoteInRecipe As Boolean
            Get
                Return _dialogBatchDenoiseNoteInRecipe
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogBatchDenoiseNoteInRecipe, value)
            End Set
        End Property

        ''' <summary>Der Haken steht nur da, wenn entrauscht wird und neue Dateien entstehen. Beim
        ''' Ueberschreiben in "Anpassungen anwenden" bekommt eine RAW das Entrauschen ohnehin in ihr
        ''' Rezept (GalleryViewModel.WriteRecipesInPlaceAsync), der Haken waere dort ohne Wirkung. Ist
        ''' das Entrauschen durch die Rezepte gesperrt (<see cref="IsDialogBatchDenoiseLockedByRecipes"/>,
        ''' nur beim Ueberschreiben), gibt es nichts zu vermerken, und er fehlt ebenso.</summary>
        Public ReadOnly Property IsDialogBatchDenoiseNoteVisible As Boolean
            Get
                Return IsDialogBatchDenoiseModelVisible AndAlso (_dialogDenoiseInExport OrElse Not _dialogBatchFilterOverwrite)
            End Get
        End Property

        Private Sub RaiseDialogBatchDenoiseChanged()
            For Each name In {NameOf(DialogBatchDenoiseMode), NameOf(IsDialogBatchDenoiseOff),
                              NameOf(IsDialogBatchDenoiseFixed), NameOf(IsDialogBatchDenoiseAuto),
                              NameOf(IsDialogBatchDenoiseModelVisible), NameOf(IsDialogBatchDenoiseAvailable),
                              NameOf(DialogBatchDenoiseStrength), NameOf(DialogBatchDenoiseGrain),
                              NameOf(IsDialogFilterNoneHintVisible), NameOf(IsDialogPrimaryEnabled),
                              NameOf(IsDialogBatchDenoiseOffVisible), NameOf(DialogExportUseDenoise),
                              NameOf(DialogExportDenoiseHint), NameOf(DialogBatchDenoiseMissingHint),
                              NameOf(IsDialogBatchDenoiseLockedByRecipes), NameOf(IsDialogBatchRecipeHintVisible),
                              NameOf(IsDialogFilterSourceNoneVisible), NameOf(DialogBatchDenoiseNoteInRecipe),
                              NameOf(IsDialogBatchDenoiseNoteVisible)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        ''' <summary>Vor dem Oeffnen: Stellung aus, der Rest aus den Einstellungen.</summary>
        Private Sub ResetDialogBatchDenoise()
            Dim settings = AppSettingsService.Load()
            _dialogBatchDenoiseMode = BatchDenoiseOff
            _dialogBatchRecipeCount = 0
            _dialogBatchDenoiseBlockedCount = 0
            _dialogDenoiseOffAllowed = True
            _dialogExportUseDenoise = False
            _dialogExportSamplePath = ""
            _dialogDenoiseInExport = False
            _dialogBatchDenoiseNoteInRecipe = False
            _dialogBatchDenoiseStrength =CInt(Math.Round(EditorViewModel.ClampDenoiseStrength(settings.BatchDenoiseStrength)))
            _dialogBatchDenoiseGrain = CInt(Math.Round(Math.Max(0.0, Math.Min(100.0,
                If(Double.IsNaN(settings.BatchDenoiseGrain), 50.0, settings.BatchDenoiseGrain)))))
            RaiseDialogBatchDenoiseChanged()
        End Sub

        ''' <summary>Der Auftrag aus der Dialogstellung, Nothing bei aus. Die Stellung wird dabei
        ''' gemerkt - nur, wenn wirklich entrauscht wird: wer den Dialog mit aus bestaetigt, hat an
        ''' der Staerke nichts gemeint.</summary>
        Private Function TakeDialogBatchDenoiseRequest() As DenoiseModelService.DenoiseRequest
            If _dialogBatchDenoiseMode = BatchDenoiseOff OrElse Not IsDialogBatchDenoiseAvailable Then Return Nothing
            AppSettingsService.SaveBatchDenoise(_dialogBatchDenoiseStrength, _dialogBatchDenoiseGrain)
            Return New DenoiseModelService.DenoiseRequest With {
                .Automatic = _dialogBatchDenoiseMode = BatchDenoiseAuto,
                .Strength = _dialogBatchDenoiseStrength,
                .Grain = _dialogBatchDenoiseGrain,
                .NoteInRecipe = _dialogBatchDenoiseNoteInRecipe AndAlso IsDialogBatchDenoiseNoteVisible
            }
        End Function

        ''' <param name="currentFolder">Der Ordner, in dem die Galerie gerade steht. Er ist die naheliegende
        ''' Vorgabe für neue Dateien - anders als beim Konvertieren, wo der zuletzt gewählte Exportordner
        ''' gemeint ist. Leer (z.B. in einer Suchliste oder in Immich) fällt es auf diesen zurück.</param>
        Public Async Function ShowBatchFilterAsync(fileCount As Integer, Optional currentFolder As String = "",
                                                   Optional allowOverwrite As Boolean = True,
                                                   Optional sourcesIncludeJpg As Boolean = False,
                                                   Optional recipeCount As Integer = 0,
                                                   Optional denoiseBlockedCount As Integer = 0,
                                                   Optional deepSourceAvailable As Boolean = False,
                                                   Optional denoiseSources As IReadOnlyList(Of String) = Nothing) As Task(Of BatchFilterDialogResult)
            SetDialogDeepSource(deepSourceAvailable)
            RefreshDialogAdjustmentPresets()
            _dialogFilterSourceKind = BatchFilterDialogResult.SourceFilter
            _dialogFilterNoneAllowed = True
            _dialogBatchOverwriteAvailable = allowOverwrite
            _dialogBatchFilterOverwrite = allowOverwrite AndAlso AppSettingsService.Load().BatchFilterOverwriteOriginals
            _dialogBatchSourcesIncludeJpg = sourcesIncludeJpg
            _dialogBatchFilterAppendName = True
            ResetDialogBatchDenoise()
            ' NACH dem Zuruecksetzen: das raeumt den Wert fuer alle anderen Dialoge weg.
            _dialogBatchRecipeCount = Math.Max(0, recipeCount)
            _dialogBatchDenoiseBlockedCount = Math.Max(0, denoiseBlockedCount)
            RaiseDialogBatchDenoiseChanged()
            ResetDialogSaveAsMetaOptions()
            DialogTargetNamePattern = AppSettingsService.Load().LastTargetNamePattern
            FillDialogSaveAsNameChoices("", LocalizationService.T("Name der Quelle"), DialogTargetNamePattern)
            DialogSelectedFormat = NormalizeSaveAsFormat(DefaultSaveFormat())
            DialogJpgQuality = If(_dialogBatchFilterOverwrite, 95, DefaultJpgQuality())
            ResetDialogSaveAsTarget()
            InitDialogTargetFolder(currentFolder)
            ' Nach dem Neuaufbau steht der erste Filter in der Auswahl - dessen Setter setzt die Stärke.
            RebuildDialogFilterChoices()
            ' IsDialogFilterSourceAuto/IsDialogFilterChoiceVisible MUESSEN mitgemeldet werden: das
            ' Feld wird oben am Setter vorbei zurueckgesetzt. Ohne die Meldung blieb nach einer
            ' Auto-Auswahl die Vorgabenliste unsichtbar und der Auto-Knopf aktiv - der Dialog war
            ' fuer Filter unbedienbar.
            For Each name In {NameOf(DialogFilterSourceKind), NameOf(IsDialogFilterSourceFilter),
                              NameOf(IsDialogFilterSourceAdjustmentPreset),
                              NameOf(IsDialogFilterSourceXmpPreset), NameOf(IsDialogFilterSourceLut),
                              NameOf(IsDialogFilterSourceAuto), NameOf(IsDialogFilterChoiceVisible),
                              NameOf(IsDialogFilterSourceNone), NameOf(IsDialogFilterSourceNoneVisible),
                              NameOf(IsDialogFilterNoneHintVisible),
                              NameOf(IsDialogFilterFileVisible), NameOf(IsDialogFilterStrengthVisible),
                              NameOf(DialogBatchFilterOverwrite), NameOf(DialogBatchFilterAppendName),
                              NameOf(IsDialogFilterAppendNameVisible), NameOf(DialogShowsSaveAsOptions),
                              NameOf(DialogShowsSaveAsMetaOptions), NameOf(DialogWidth),
                              NameOf(IsDialogJpgQualityVisible), NameOf(IsSaveAsImmichAvailable)}
                Me.RaisePropertyChanged(name)
            Next

            ' Titel vorab zusammensetzen: ShowDialogAsync übersetzt ihn zwar, aber ein interpolierter Text
            ' mit der Dateizahl darin hätte in keiner Sprache einen Schlüssel (siehe LocalizationService).
            Dim title = String.Format(LocalizationService.T("Anpassungen anwenden ({0} Dateien)"), fileCount)
            Dim result = Await ShowDialogAsync(AppDialogKind.BatchFilter,
                                               title,
                                               "Wähle den Look und wohin die Bilder geschrieben werden.",
                                               "",
                                               "Anwenden",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing
            If String.IsNullOrWhiteSpace(_dialogSelectedFilterChoice) Then Return Nothing

            If Not _dialogBatchFilterOverwrite Then PersistDialogTargetFolderIfLocal()
            PersistDialogTargetNamePattern()
            PersistDialogTakeOverOptions()

            Dim path As String = Nothing
            _dialogFilterChoicePaths.TryGetValue(_dialogSelectedFilterChoice, path)
            Dim selectedName = DialogFilterChoiceName(_dialogSelectedFilterChoice)
            Dim filterDenoise = TakeDialogBatchDenoiseRequest()
            Dim order = New BatchFilterDialogResult With {
                .ApplyPendingBaked = _dialogApplyPendingBaked,
                .SourceKind = _dialogFilterSourceKind,
                .DisplayName = If(IsDialogFilterSourceAuto, "Auto",
                                  If(IsDialogFilterSourceNone, LocalizationService.T("Entrauscht"), selectedName)),
                .PresetPath = If(path, ""),
                .PresetId = DialogFilterChoiceId(_dialogSelectedFilterChoice),
                .Strength = _dialogFilterStrength,
                .Overwrite = _dialogBatchFilterOverwrite,
                .AppendNameToFileName = _dialogBatchFilterAppendName,
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords,
                .NamePattern = If(_dialogTargetNamePattern, "").Trim(),
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright,
                .Denoise = filterDenoise
            }
            ' ERST der Auftrag, DANN die Rueckfrage: waehrend des Downloads bleibt die Anwendung
            ' bedienbar, und ein anderer Dialog koennte dieselben Felder (Ziel, Format, Ueberschreiben)
            ' umstellen. Der Auftrag haelt, was bestaetigt wurde.
            If Not Await EnsureBatchModelsAsync(filterDenoise, "", denoiseSources) Then Return Nothing
            Return order
        End Function

#End Region

        Public Property DialogConfirmText As String
            Get
                Return _dialogConfirmText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogConfirmText, value)
            End Set
        End Property

        Public Property DialogCancelText As String
            Get
                Return _dialogCancelText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCancelText, value)
                Me.RaisePropertyChanged(NameOf(IsDialogCancelVisible))
            End Set
        End Property

        Public Property DialogSecondaryText As String
            Get
                Return _dialogSecondaryText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSecondaryText, value)
                Me.RaisePropertyChanged(NameOf(IsDialogSecondaryVisible))
            End Set
        End Property

        Public Property DialogConflictRenameText As String
            Get
                Return _dialogConflictRenameText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogConflictRenameText, value)
                Me.RaisePropertyChanged(NameOf(IsDialogConflictRenameEnabled))
            End Set
        End Property

        ''' <summary>Ohne Namen gibt es nichts umzubenennen: der Knopf "Umbenennen" bleibt gesperrt.</summary>
        Public ReadOnly Property IsDialogConflictRenameEnabled As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(_dialogConflictRenameText)
            End Get
        End Property

        Public Property DialogBatchRenamePattern As String
            Get
                Return _dialogBatchRenamePattern
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogBatchRenamePattern, If(value, ""))
                RebuildBatchRenamePreview()
            End Set
        End Property

        Public Property DialogBatchRenameStart As Integer
            Get
                Return _dialogBatchRenameStart
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogBatchRenameStart, Math.Max(0, value))
                RebuildBatchRenamePreview()
            End Set
        End Property

        Public Property DialogBatchRenameStep As Integer
            Get
                Return _dialogBatchRenameStep
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogBatchRenameStep, Math.Max(1, value))
                RebuildBatchRenamePreview()
            End Set
        End Property

        Public Property DialogSearchName As String
            Get
                Return _dialogSearchName
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSearchName, If(value, ""))
            End Set
        End Property

        Public Property DialogSearchText As String
            Get
                Return _dialogSearchText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSearchText, If(value, ""))
            End Set
        End Property

        Public Property DialogSearchRootFolder As String
            Get
                Return _dialogSearchRootFolder
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSearchRootFolder, If(value, ""))
            End Set
        End Property

        Public Property DialogSearchIncludeSubfolders As Boolean
            Get
                Return _dialogSearchIncludeSubfolders
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSearchIncludeSubfolders, value)
            End Set
        End Property

        ''' <summary>Suchquelle des Dialogs: "Local", "Immich" oder "Nextcloud".
        '''
        ''' Der Dialog FRAGT sie nicht mehr ab. Sie kommt aus dem Bereich, in dem "Neue Suche"
        ''' angeklickt wurde, und beim Bearbeiten aus der gespeicherten Liste - eine Suche im
        ''' Nextcloud-Bereich ist eine Nextcloud-Suche, da gibt es nichts zu wählen. Sichtbar wird
        ''' die Quelle nur daran, welche Felder der Dialog zeigt.</summary>
        Public Property DialogSearchSource As String
            Get
                Return _dialogSearchSource
            End Get
            Set(value As String)
                Dim v = SearchListService.NormalizeSource(value)
                If _dialogSearchSource = v Then Return
                Me.RaiseAndSetIfChanged(_dialogSearchSource, v)
                Me.RaisePropertyChanged(NameOf(IsDialogSourceLocal))
                Me.RaisePropertyChanged(NameOf(IsDialogSourceNextcloud))
                Me.RaisePropertyChanged(NameOf(IsDialogSourceServer))
            End Set
        End Property

        ''' <summary>Startordner und Umfang gelten nur beim Durchsuchen des Dateisystems. Alles
        ''' Übrige - Suchtext, Favorit, Bewertung, Bedingungen - steht bei JEDER Quelle zur
        ''' Verfügung: was der Server nicht filtern kann, beantwortet der Katalog.</summary>
        Public ReadOnly Property IsDialogSourceLocal As Boolean
            Get
                Return String.Equals(_dialogSearchSource, "Local", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDialogSourceNextcloud As Boolean
            Get
                Return String.Equals(_dialogSearchSource, "Nextcloud", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>True für jede Server-Quelle. Der Dialog sieht überall gleich aus; unterschiedlich
        ''' ist nur der Hinweis darunter, wie weit die Kriterien am Server reichen.</summary>
        Public ReadOnly Property IsDialogSourceServer As Boolean
            Get
                Return Not IsDialogSourceLocal
            End Get
        End Property

        Public Property DialogSearchFavoriteMode As String
            Get
                Return _dialogSearchFavoriteMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeSearchFavoriteMode(value)
                If _dialogSearchFavoriteMode = value Then Return
                Me.RaiseAndSetIfChanged(_dialogSearchFavoriteMode, value)
                RaiseDialogSearchFavoriteState()
            End Set
        End Property

        Public ReadOnly Property DialogSearchConditions As New ObservableCollection(Of SearchCondition)()

        Public ReadOnly Property DialogSearchConditionFieldOptions As New ObservableCollection(Of String)(SearchCondition.ValidFields)

        Public ReadOnly Property DialogSearchConditionOperatorOptions As New ObservableCollection(Of String)(SearchCondition.ValidOperators)

        Public Property DialogSearchConditionCombinator As String
            Get
                Return _dialogSearchConditionCombinator
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSearchConditionCombinator, If(String.Equals(value, "OR", StringComparison.OrdinalIgnoreCase), "OR", "AND"))
                Me.RaisePropertyChanged(NameOf(IsDialogSearchConditionAnd))
                Me.RaisePropertyChanged(NameOf(IsDialogSearchConditionOr))
            End Set
        End Property

        Public ReadOnly Property IsDialogSearchConditionAnd As Boolean
            Get
                Return _dialogSearchConditionCombinator = "AND"
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchConditionOr As Boolean
            Get
                Return _dialogSearchConditionCombinator = "OR"
            End Get
        End Property

        Public Sub AddDialogSearchCondition()
            DialogSearchConditions.Add(New SearchCondition With {.Field = "Width", .Operator = ">", .Value = ""})
        End Sub

        Public Sub RemoveDialogSearchCondition(condition As SearchCondition)
            If condition Is Nothing Then Return
            DialogSearchConditions.Remove(condition)
        End Sub

        Public Property DialogSearchRatingMin As Integer
            Get
                Return _dialogSearchRatingMin
            End Get
            Set(value As Integer)
                value = Math.Max(-1, Math.Min(5, value))
                If _dialogSearchRatingMin = value Then Return
                Me.RaiseAndSetIfChanged(_dialogSearchRatingMin, value)
                RaiseDialogSearchRatingState()
            End Set
        End Property

        Public Sub ToggleDialogSearchRating(valueText As String)
            Dim value As Integer
            If Not Integer.TryParse(valueText, value) Then Return
            If value < 0 Then
                If _dialogSearchRatings.Count = 0 Then Return
                _dialogSearchRatings.Clear()
            Else
                value = Math.Max(0, Math.Min(5, value))
                If _dialogSearchRatings.Contains(value) Then
                    _dialogSearchRatings.Remove(value)
                Else
                    _dialogSearchRatings.Add(value)
                End If
            End If
            RaiseDialogSearchRatingState()
        End Sub

        ' ---- Markierung und Etikett im Suchdialog: Schalter, angehakt heisst "danach suchen".
        ' Mehrere angehakte Werte derselben Art sind eine ODER-Liste, keiner heisst egal.

        Private ReadOnly _dialogSearchPicks As New HashSet(Of Integer)()

        Public ReadOnly Property IsDialogSearchPickKeep As Boolean
            Get
                Return _dialogSearchPicks.Contains(1)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchPickReject As Boolean
            Get
                Return _dialogSearchPicks.Contains(-1)
            End Get
        End Property

        Public Sub ToggleDialogSearchPick(value As Integer)
            If value <> 1 AndAlso value <> -1 Then Return
            If Not _dialogSearchPicks.Remove(value) Then _dialogSearchPicks.Add(value)
            Me.RaisePropertyChanged(NameOf(IsDialogSearchPickKeep))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchPickReject))
        End Sub

        ''' <summary>Die Palette der Etiketten, dieselbe wie in der Infoleiste.</summary>
        Private Shared ReadOnly SearchLabelPalette As (Hex As String, Name As String)() = {
            ("#F08A1A", "Orange"), ("#E74C3C", "Rot"), ("#F03B88", "Pink"), ("#8B5CF6", "Lila"),
            ("#3B82F6", "Blau"), ("#0891B2", "Cyan"), ("#0F766E", "Türkis"), ("#22C55E", "Grün"),
            ("#FACC15", "Gelb")}

        Private _dialogSearchLabelOptions As ObservableCollection(Of SearchLabelOption)

        ''' <summary>Die Etiketten als Schalter. Entstehen beim ersten Zugriff, also auf dem
        ''' Anzeigefaden; der Name steht als Tooltip und wird erst dort uebersetzt.</summary>
        Public ReadOnly Property DialogSearchLabelOptions As ObservableCollection(Of SearchLabelOption)
            Get
                If _dialogSearchLabelOptions Is Nothing Then
                    _dialogSearchLabelOptions = New ObservableCollection(Of SearchLabelOption)()
                    For Each entry In SearchLabelPalette
                        Dim item As New SearchLabelOption With {
                            .Hex = entry.Hex,
                            .Brush = New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(entry.Hex)),
                            .ToolTip = LocalizationService.T(entry.Name)}
                        item.ToggleCommand = ReactiveCommand.Create(Sub() item.IsActive = Not item.IsActive)
                        _dialogSearchLabelOptions.Add(item)
                    Next
                End If
                Return _dialogSearchLabelOptions
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchFavoriteOnly As Boolean
            Get
                Return _dialogSearchFavoriteMode = "Only"
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchFavoriteNot As Boolean
            Get
                Return _dialogSearchFavoriteMode = "Not"
            End Get
        End Property

        Public ReadOnly Property DialogSearchRatingLabel As String
            Get
                If _dialogSearchRatings.Count = 0 Then Return LocalizationService.T("Alle")
                Return String.Join(", ", _dialogSearchRatings.OrderBy(Function(r) r).Select(Function(r)
                    If r = 0 Then Return LocalizationService.T("Nicht bewertet")
                    Return If(r = 1, LocalizationService.T("1 Stern"),
                              String.Format(Globalization.CultureInfo.CurrentUICulture, LocalizationService.T("{0} Sterne"), r))
                End Function))
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRatingAll As Boolean
            Get
                Return _dialogSearchRatings.Count = 0
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRatingUnrated As Boolean
            Get
                Return _dialogSearchRatings.Contains(0)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRating1 As Boolean
            Get
                Return _dialogSearchRatings.Contains(1)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRating2 As Boolean
            Get
                Return _dialogSearchRatings.Contains(2)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRating3 As Boolean
            Get
                Return _dialogSearchRatings.Contains(3)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRating4 As Boolean
            Get
                Return _dialogSearchRatings.Contains(4)
            End Get
        End Property

        Public ReadOnly Property IsDialogSearchRating5 As Boolean
            Get
                Return _dialogSearchRatings.Contains(5)
            End Get
        End Property

        Public Property DialogKind As AppDialogKind
            Get
                Return _dialogKind
            End Get
            Set(value As AppDialogKind)
                Me.RaiseAndSetIfChanged(_dialogKind, value)
                Me.RaisePropertyChanged(NameOf(DialogShowsInput))
                ' Haengt an der Dialogart UND am Haken fuers Verkleinern. ShowExportToAsync setzt den
                ' Haken aus den Einstellungen, BEVOR die Art feststeht - ohne diese Meldung blieb
                ' „Wasserzeichen nicht mitskalieren" unsichtbar, sobald man mit eingeschaltetem
                ' Verkleinern in den Dialog kam, und das Wasserzeichen schrumpfte unbemerkt mit.
                Me.RaisePropertyChanged(NameOf(IsDialogWatermarkKeepSizeVisible))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsOptions))
                ' Haengt an der Dialogart UND am Zaehler - beim Wechsel der Art also mitmelden.
                Me.RaisePropertyChanged(NameOf(IsDialogConvertPendingBakedVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertLosslessJpegVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertDenoiseVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogConvertLensCorrectionVisible))
                ' MUSS hier stehen: ResetDialogSaveAsMetaOptions läuft VOR dem Öffnen, also bevor
                ' _dialogKind gesetzt ist - die Zeile „Übernehmen" wurde dort mit der Art des VORIGEN
                ' Dialogs gemeldet und blieb je nach Vorgeschichte weg („mal drin, mal
                ' draußen").
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsMetaOptions))
                ' Aus demselben Grund und seit derselben Stelle: der Urheberrechtshinweis traegt
                ' jetzt die Sichtbarkeit seines ganzen Blocks (siehe DialogOverlayView), und der
                ' Wert aus ResetDialogSaveAsMetaOptions gehoert noch zum vorigen Dialog.
                Me.RaisePropertyChanged(NameOf(DialogShowsCopyright))
                Me.RaisePropertyChanged(NameOf(DialogShowsFileConflict))
                Me.RaisePropertyChanged(NameOf(DialogShowsStandardActions))
                Me.RaisePropertyChanged(NameOf(DialogShowsBatchRename))
                Me.RaisePropertyChanged(NameOf(DialogShowsMergeSeries))
                Me.RaisePropertyChanged(NameOf(DialogShowsShortcuts))
                Me.RaisePropertyChanged(NameOf(DialogShowsSearch))
                Me.RaisePropertyChanged(NameOf(DialogShowsBatchResize))
                Me.RaisePropertyChanged(NameOf(DialogShowsBatchFilter))
                Me.RaisePropertyChanged(NameOf(DialogShowsWatermarkPreset))
                Me.RaisePropertyChanged(NameOf(DialogShowsExportTo))
                Me.RaisePropertyChanged(NameOf(DialogShowsSetPlace))
                Me.RaisePropertyChanged(NameOf(DialogShowsGpxTrack))
                Me.RaisePropertyChanged(NameOf(DialogShowsCaptureDate))
                Me.RaisePropertyChanged(NameOf(DialogShowsImageDescription))
                Me.RaisePropertyChanged(NameOf(DialogShowsRemoveMetadata))
                Me.RaisePropertyChanged(NameOf(DialogShowsCatalogTransfer))
                Me.RaisePropertyChanged(NameOf(DialogShowsCompareMetadata))
                Me.RaisePropertyChanged(NameOf(DialogShowsAdjustmentPresetSave))
                Me.RaisePropertyChanged(NameOf(DialogShowsAdjustmentPresetManager))
                Me.RaisePropertyChanged(NameOf(DialogShowsWatermarkManager))
                Me.RaisePropertyChanged(NameOf(DialogShowsModelDownload))
                Me.RaisePropertyChanged(NameOf(DialogShowsImport))
                Me.RaisePropertyChanged(NameOf(DialogShowsBackup))
                Me.RaisePropertyChanged(NameOf(DialogShowsRestore))
                Me.RaisePropertyChanged(NameOf(DialogShowsBackupOrRestore))
                Me.RaisePropertyChanged(NameOf(DialogShowsExtensionDownload))
                Me.RaisePropertyChanged(NameOf(DialogShowsDiagnosticLog))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
                Me.RaisePropertyChanged(NameOf(IsDialogBatchOverwriteAvailable))
                Me.RaisePropertyChanged(NameOf(IsDialogNamePatternVisible))
                Me.RaisePropertyChanged(NameOf(DialogUsesWideLayout))
                Me.RaisePropertyChanged(NameOf(DialogWidth))
                Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogOverwriteJpgQualityVisible))
            End Set
        End Property

        Public ReadOnly Property IsDialogOpen As Boolean
            Get
                Return _dialogCompletion IsNot Nothing
            End Get
        End Property

        ''' <summary>Steht fuer den gerade offenen Dialog, bei jedem Oeffnen ein anderes Objekt; Nothing
        ''' ohne Dialog. Nur zum Vergleichen.</summary>
        Friend ReadOnly Property OpenDialogToken As Object
            Get
                Return _dialogCompletion
            End Get
        End Property

        Private _dialogConfirmNeedsFocus As Boolean

        ''' <summary>RETURN gehört in diesem Dialog nur dem Knopf, der den Fokus hat, und bestätigt sonst
        ''' nicht. Für die Rückfragen vor allem ohne Rückweg (<see cref="ShowDeleteConfirmAsync"/>): ein
        ''' noch gehaltenes oder zweites RETURN löschte sonst ungelesen.</summary>
        Public ReadOnly Property DialogConfirmNeedsFocus As Boolean
            Get
                Return _dialogConfirmNeedsFocus
            End Get
        End Property

        ''' <summary>Ob Fensterleiste, Inhalt und Fensterknoepfe die Maus bekommen: nicht, solange ein
        ''' Dialog offen ist. GESPERRT aber immer, auch mit einem Dialog darunter: dann liegt das
        ''' Anmeldefenster ueber allem ausser der Fensterleiste, und deren Fensterfunktionen
        ''' (Ziehen, Doppelklick, Fensterknoepfe) muessen bedienbar bleiben
        ''' (MainWindow.ApplyLockChrome).</summary>
        Public ReadOnly Property IsAppContentHitTestVisible As Boolean
            Get
                Return Not IsDialogOpen OrElse IsAppLocked
            End Get
        End Property

        ''' <summary>Das allgemeine Eingabefeld des Dialograhmens.
        '''
        ''' ACHTUNG, AUSSCHLUSSLISTE: hier steht, wer es NICHT bekommt. Eine neue Dialogart, die
        ''' hier fehlt, bekommt es also stillschweigend - und dann steht ueber ihrem eigenen Inhalt
        ''' ein zweites, leeres Feld, das nichts tut. Genau das ist beim Ortsdialog passiert
        ''' (Nutzerbefund: "fuer was ist das obere Eingabefeld"). Jede Dialogart mit
        ''' eigenem Inhalt gehoert in diese Liste.</summary>
        Public ReadOnly Property DialogShowsInput As Boolean
            Get
                Return _dialogKind <> AppDialogKind.Message AndAlso
                       _dialogKind <> AppDialogKind.FileConflict AndAlso
                       _dialogKind <> AppDialogKind.BatchRename AndAlso
                       _dialogKind <> AppDialogKind.MergeSeries AndAlso
                       _dialogKind <> AppDialogKind.Search AndAlso
                       _dialogKind <> AppDialogKind.BatchConvert AndAlso
                       _dialogKind <> AppDialogKind.BatchResize AndAlso
                       _dialogKind <> AppDialogKind.BatchFilter AndAlso
                       _dialogKind <> AppDialogKind.WatermarkPreset AndAlso
                       _dialogKind <> AppDialogKind.ExportTo AndAlso
                       _dialogKind <> AppDialogKind.SetPlace AndAlso
                       _dialogKind <> AppDialogKind.CaptureDate AndAlso
                       _dialogKind <> AppDialogKind.ImageDescription AndAlso
                       _dialogKind <> AppDialogKind.RemoveMetadata AndAlso
                       _dialogKind <> AppDialogKind.CatalogTransfer AndAlso
                       _dialogKind <> AppDialogKind.CompareMetadata AndAlso
                       _dialogKind <> AppDialogKind.ModelDownload AndAlso
                       _dialogKind <> AppDialogKind.Import AndAlso
                       _dialogKind <> AppDialogKind.Backup AndAlso
                       _dialogKind <> AppDialogKind.Restore AndAlso
                       _dialogKind <> AppDialogKind.Shortcuts AndAlso
                       _dialogKind <> AppDialogKind.ExtensionDownload AndAlso
                       _dialogKind <> AppDialogKind.DiagnosticLog AndAlso
                       _dialogKind <> AppDialogKind.AdjustmentPresetSave AndAlso
                       _dialogKind <> AppDialogKind.AdjustmentPresetManager AndAlso
                       _dialogKind <> AppDialogKind.WatermarkManager AndAlso
                       _dialogKind <> AppDialogKind.SaveAs
            End Get
        End Property

        ''' Zeigt den Format+Qualität-Block - sowohl für "Speichern unter" (mit Dateiname) als auch
        ''' für die Stapel-Konvertierung (ohne Dateiname, DialogShowsInput ist dafür oben ausgeschlossen).
        ''' Format, Qualität, Ziel und Zielordner. Beim Stapel-Filter nur dann, wenn NEUE Dateien
        ''' geschrieben werden - beim Überschreiben behält jede Datei ihren Pfad und ihre Endung.
        Public ReadOnly Property DialogShowsSaveAsOptions As Boolean
            Get
                Return _dialogKind = AppDialogKind.SaveAs OrElse
                       _dialogKind = AppDialogKind.BatchConvert OrElse
                       (_dialogKind = AppDialogKind.BatchFilter AndAlso Not _dialogBatchFilterOverwrite) OrElse
                       (_dialogKind = AppDialogKind.WatermarkPreset AndAlso Not _dialogBatchWatermarkOverwrite) OrElse
                       (_dialogKind = AppDialogKind.BatchResize AndAlso Not _dialogBatchResizeOverwrite) OrElse
                       _dialogKind = AppDialogKind.ExportTo
            End Get
        End Property

        Public ReadOnly Property DialogShowsBatchFilter As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchFilter
            End Get
        End Property

        ''' Einzeloptionen „Katalog-Metadaten übernehmen" - überall dort, wo
        ''' aus EINER Quelldatei eine neue Datei entsteht: Speichern-unter, Konvertieren-nach sowie
        ''' Bildgröße-ändern und Filter-anwenden als Kopie. Beim Überschreiben behält die Datei ihren
        ''' Katalog-Eintrag, dort wäre die Zeile sinnlos.
        Public ReadOnly Property DialogShowsSaveAsMetaOptions As Boolean
            Get
                Return _dialogKind = AppDialogKind.SaveAs OrElse
                       _dialogKind = AppDialogKind.BatchConvert OrElse
                       (_dialogKind = AppDialogKind.BatchResize AndAlso Not _dialogBatchResizeOverwrite) OrElse
                       (_dialogKind = AppDialogKind.WatermarkPreset AndAlso Not _dialogBatchWatermarkOverwrite) OrElse
                       (_dialogKind = AppDialogKind.BatchFilter AndAlso Not _dialogBatchFilterOverwrite) OrElse
                       _dialogKind = AppDialogKind.ExportTo
            End Get
        End Property

        Private _dialogSaveAsCopyRating As Boolean = True
        Private _dialogSaveAsCopyFavorite As Boolean = True
        Private _dialogSaveAsCopyColorLabel As Boolean = True
        Private _dialogSaveAsCopyPickState As Boolean = True
        Private _dialogSaveAsCopyKeywords As Boolean = True
        Private _dialogSaveAsCopyDescription As Boolean = True
        Private _dialogSaveAsCopyCopyright As Boolean = True
        Private _dialogSaveAsCopyPlace As Boolean = True

        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe in der Zieldatei.</summary>
        Public Property DialogSaveAsCopyDescription As Boolean
            Get
                Return _dialogSaveAsCopyDescription
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyDescription, value)
            End Set
        End Property

        ''' <summary>Der Urheberrechtshinweis der Quelle in der Zieldatei. Ein im Dialog eingetragener
        ''' Hinweis gilt unabhaengig davon.</summary>
        Public Property DialogSaveAsCopyCopyright As Boolean
            Get
                Return _dialogSaveAsCopyCopyright
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyCopyright, value)
            End Set
        End Property

        ''' <summary>Der Aufnahmeort der Quelle in der Zieldatei.</summary>
        Public Property DialogSaveAsCopyPlace As Boolean
            Get
                Return _dialogSaveAsCopyPlace
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyPlace, value)
            End Set
        End Property

        ''' <summary>Die Schalter der Zeile "Uebernehmen" als Auftrag an SaveImage: was die neue
        ''' Datei selbst traegt. Bewertung, Etikett, Markierung und Stichworte gelten zugleich fuer den
        ''' Katalogeintrag (MetaCopy), der Favorit nur dort.</summary>
        Friend Function DialogSaveAsMetadataParts() As ImageProcessor.SavedMetadataParts
            Dim parts = ImageProcessor.SavedMetadataParts.None
            If _dialogSaveAsCopyRating Then parts = parts Or ImageProcessor.SavedMetadataParts.Rating
            If _dialogSaveAsCopyColorLabel Then parts = parts Or ImageProcessor.SavedMetadataParts.ColorLabel
            If _dialogSaveAsCopyPickState Then parts = parts Or ImageProcessor.SavedMetadataParts.PickState
            If _dialogSaveAsCopyKeywords Then parts = parts Or ImageProcessor.SavedMetadataParts.Keywords
            If _dialogSaveAsCopyDescription Then parts = parts Or ImageProcessor.SavedMetadataParts.Description
            If _dialogSaveAsCopyCopyright Then parts = parts Or ImageProcessor.SavedMetadataParts.Copyright
            If _dialogSaveAsCopyPlace Then parts = parts Or ImageProcessor.SavedMetadataParts.Place
            Return parts
        End Function

        Public Property DialogSaveAsCopyRating As Boolean
            Get
                Return _dialogSaveAsCopyRating
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyRating, value)
            End Set
        End Property

        Public Property DialogSaveAsCopyFavorite As Boolean
            Get
                Return _dialogSaveAsCopyFavorite
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyFavorite, value)
            End Set
        End Property

        Public Property DialogSaveAsCopyColorLabel As Boolean
            Get
                Return _dialogSaveAsCopyColorLabel
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyColorLabel, value)
            End Set
        End Property

        ''' <summary>Die Markierung (Behalten, Verworfen) der Quelle fuer die Zieldatei.</summary>
        Public Property DialogSaveAsCopyPickState As Boolean
            Get
                Return _dialogSaveAsCopyPickState
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyPickState, value)
            End Set
        End Property

        Public Property DialogSaveAsCopyKeywords As Boolean
            Get
                Return _dialogSaveAsCopyKeywords
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogSaveAsCopyKeywords, value)
            End Set
        End Property

        ''' Vom Dialog aufgerufen (Klick auf einen der Übernehmen-Buttons): Option umschalten.
        Public Sub ToggleDialogSaveAsMetaOption(kind As String)
            Select Case If(kind, "")
                Case "Rating"
                    DialogSaveAsCopyRating = Not DialogSaveAsCopyRating
                Case "Favorite"
                    DialogSaveAsCopyFavorite = Not DialogSaveAsCopyFavorite
                Case "Label"
                    DialogSaveAsCopyColorLabel = Not DialogSaveAsCopyColorLabel
                Case "PickState"
                    DialogSaveAsCopyPickState = Not DialogSaveAsCopyPickState
                Case "Keywords"
                    DialogSaveAsCopyKeywords = Not DialogSaveAsCopyKeywords
                Case "Exif"
                    DialogSaveAsPreserveExif = Not DialogSaveAsPreserveExif
                Case "Description"
                    DialogSaveAsCopyDescription = Not DialogSaveAsCopyDescription
                Case "Copyright"
                    DialogSaveAsCopyCopyright = Not DialogSaveAsCopyCopyright
                Case "Place"
                    DialogSaveAsCopyPlace = Not DialogSaveAsCopyPlace
            End Select
        End Sub

        ''' <summary>Datei-Metadaten (EXIF/XMP) in die Zieldatei uebernehmen. Steht bewusst im
        ''' selben "Uebernehmen"-Bereich wie Bewertung/Favorit/Etikett/Stichworte: fuer den Nutzer
        ''' ist das dieselbe Frage - was von der Quelle mitkommt. Vorher war es im Export eine
        ''' einzelne Checkbox weiter oben und in den uebrigen Stapelfunktionen gar nicht sichtbar.
        ''' Vorbelegt aus der Einstellung "Metadaten beim Speichern erhalten".</summary>
        Public Property DialogSaveAsPreserveExif As Boolean
            Get
                Return _dialogSaveAsPreserveExif
            End Get
            Set(value As Boolean)
                If _dialogSaveAsPreserveExif = value Then Return
                _dialogSaveAsPreserveExif = value
                Me.RaisePropertyChanged(NameOf(DialogSaveAsPreserveExif))
            End Set
        End Property

        ''' <summary>Der Urheberrechtshinweis für die Dateien, die ein Stapellauf schreibt. LEER
        ''' heißt „dieses Feld nicht anfassen" - deshalb beginnt er bei jedem Öffnen leer und wird
        ''' NICHT aus den Einstellungen vorbelegt: eine Vorbelegung schriebe den Hinweis sonst
        ''' unbemerkt in jeden Stapellauf, auch in den, bei dem niemand daran gedacht hat.</summary>
        Public Property DialogCopyright As String
            Get
                Return _dialogCopyright
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCopyright, If(value, ""))
            End Set
        End Property

        ''' Überall dort, wo ein Lauf Dateien schreibt - anders als die Katalog-Optionen daneben auch
        ''' beim ÜBERSCHREIBEN: der Hinweis gehört in die Datei, gleich ob sie neu entsteht.
        Public ReadOnly Property DialogShowsCopyright As Boolean
            Get
                Return _dialogKind = AppDialogKind.SaveAs OrElse
                       _dialogKind = AppDialogKind.BatchConvert OrElse
                       _dialogKind = AppDialogKind.BatchResize OrElse
                       _dialogKind = AppDialogKind.WatermarkPreset OrElse
                       _dialogKind = AppDialogKind.BatchFilter OrElse
                       _dialogKind = AppDialogKind.ExportTo
            End Get
        End Property

        Private Sub ResetDialogSaveAsMetaOptions()
            _dialogCopyright = ""
            Me.RaisePropertyChanged(NameOf(DialogCopyright))
            Me.RaisePropertyChanged(NameOf(DialogShowsCopyright))
            ' Die letzte Stellung (AppSettings.LastTakeOver*); EXIF aus der Einstellung dafuer.
            Dim settings = AppSettingsService.Load()
            _dialogSaveAsCopyRating = settings.LastTakeOverRating
            _dialogSaveAsCopyFavorite = settings.LastTakeOverFavorite
            _dialogSaveAsCopyColorLabel = settings.LastTakeOverColorLabel
            _dialogSaveAsCopyPickState = settings.LastTakeOverPickState
            _dialogSaveAsCopyKeywords = settings.LastTakeOverKeywords
            _dialogSaveAsCopyDescription = settings.LastTakeOverDescription
            _dialogSaveAsCopyCopyright = settings.LastTakeOverCopyright
            _dialogSaveAsCopyPlace = settings.LastTakeOverPlace
            _dialogSaveAsPreserveExif = settings.PreserveMetadataOnSave
            For Each name In {NameOf(DialogSaveAsCopyRating), NameOf(DialogSaveAsCopyFavorite),
                              NameOf(DialogSaveAsCopyColorLabel), NameOf(DialogSaveAsCopyPickState),
                              NameOf(DialogSaveAsCopyKeywords),
                              NameOf(DialogSaveAsCopyDescription), NameOf(DialogSaveAsCopyCopyright),
                              NameOf(DialogSaveAsCopyPlace), NameOf(DialogSaveAsPreserveExif),
                              NameOf(DialogShowsSaveAsMetaOptions)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        Public ReadOnly Property DialogShowsFileConflict As Boolean
            Get
                Return _dialogKind = AppDialogKind.FileConflict
            End Get
        End Property

        Public ReadOnly Property DialogShowsStandardActions As Boolean
            Get
                Return Not DialogShowsFileConflict
            End Get
        End Property

        Public ReadOnly Property DialogShowsShortcuts As Boolean
            Get
                Return _dialogKind = AppDialogKind.Shortcuts
            End Get
        End Property

        ''' <summary>F1: die Tastenkuerzel als Dialog, mit derselben Liste wie in den Einstellungen.
        ''' Ein zweites F1 bei offenem Dialog tut nichts, ein anderer offener Dialog bleibt stehen.</summary>
        Public Async Sub ShowShortcutsDialog()
            Try
                If IsDialogOpen Then Return
                Await ShowDialogAsync(AppDialogKind.Shortcuts, "Tastenkürzel", "", "", "Schließen", "")
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.ShowShortcutsDialog", ex)
            End Try
        End Sub

        Public ReadOnly Property DialogShowsBatchRename As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchRename
            End Get
        End Property

        Public ReadOnly Property DialogShowsSearch As Boolean
            Get
                Return _dialogKind = AppDialogKind.Search
            End Get
        End Property

        Public ReadOnly Property DialogShowsBatchResize As Boolean
            Get
                Return _dialogKind = AppDialogKind.BatchResize
            End Get
        End Property

        Public ReadOnly Property DialogShowsWatermarkPreset As Boolean
            Get
                Return _dialogKind = AppDialogKind.WatermarkPreset
            End Get
        End Property

        Private _dialogBatchOverwriteAvailable As Boolean = True

        ''' <summary>Ob "Originale ueberschreiben" in den Stapel-Dialogen angeboten wird. Falsch,
        ''' sobald die Auswahl ein Format enthaelt, fuer das es keinen Encoder gibt (BMP/GIF) -
        ''' der Schreibversuch waere dort still wirkungslos (ImageProcessor.CanEncodeToTargetExtension
        ''' weist das Ziel ab). Dann entstehen ausschliesslich neue Dateien.</summary>
        Public ReadOnly Property IsDialogBatchOverwriteAvailable As Boolean
            Get
                Return _dialogBatchOverwriteAvailable
            End Get
        End Property

        ''' Hinweis unter dem ausgeblendeten Haken - sonst raetselt der Nutzer, warum die Option fehlt.
        Public ReadOnly Property DialogBatchOverwriteUnavailableHint As String
            Get
                Return LocalizationService.T("Diese Auswahl lässt sich nicht zurückschreiben - es entstehen neue Dateien.")
            End Get
        End Property

        Public ReadOnly Property DialogShowsExportTo As Boolean
            Get
                Return _dialogKind = AppDialogKind.ExportTo
            End Get
        End Property

        ' ── Aufnahmeort setzen ──────────────────────────────────────────────────────────────────
        '
        ' EIN Eingabefeld statt drei Betriebsarten: was hineingetippt oder hineingeworfen wird, ist
        ' entweder eine Koordinate (dann wird sie gelesen) oder ein Ortsname (dann wird in der
        ' Ortstabelle gesucht). Der Nutzer soll nicht erst sagen muessen, was er gleich schreibt.
        '
        ' Die Ortssuche laeuft LOKAL ueber dieselbe Tabelle, die den Ortsnamen zu einer Koordinate
        ' liefert - nur in der Gegenrichtung. Es geht dabei keine Anfrage nach draussen, und genau
        ' deshalb braucht der Dialog auch keine Karte.

        Public ReadOnly Property DialogShowsSetPlace As Boolean
            Get
                Return _dialogKind = AppDialogKind.SetPlace
            End Get
        End Property

        Public ReadOnly Property DialogShowsCaptureDate As Boolean
            Get
                Return _dialogKind = AppDialogKind.CaptureDate
            End Get
        End Property

        ' Alle drei Felder melden den Zustand des Knopfes mit: er ist gesperrt, solange die Eingabe
        ' nicht taugt (siehe HasDialogCaptureDate), und das muss sich beim Tippen sofort zeigen.
        Public Property DialogCaptureDate As DateTimeOffset?
            Get
                Return _dialogCaptureDate
            End Get
            Set(value As DateTimeOffset?)
                Me.RaiseAndSetIfChanged(_dialogCaptureDate, value)
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureTime As String
            Get
                Return _dialogCaptureTime
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureTime, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureIncrement As String
            Get
                Return _dialogCaptureIncrement
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureIncrement, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        ''' <summary>Der gewaehlte Weg. Zwei Eigenschaften fuer EINEN Zustand, weil die beiden
        ''' Auswahlknoepfe je eine eigene Bindung brauchen; die zweite ist die Umkehrung der ersten
        ''' und meldet sie mit, sonst bliebe der andere Knopf beim Umschalten stehen.</summary>
        Public Property DialogCaptureUsesShift As Boolean
            Get
                Return _dialogCaptureUsesShift
            End Get
            Set(value As Boolean)
                If _dialogCaptureUsesShift = value Then Return
                Me.RaiseAndSetIfChanged(_dialogCaptureUsesShift, value)
                Me.RaisePropertyChanged(NameOf(DialogCaptureUsesFixedValue))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureUsesFixedValue As Boolean
            Get
                Return Not _dialogCaptureUsesShift
            End Get
            Set(value As Boolean)
                DialogCaptureUsesShift = Not value
            End Set
        End Property

        ''' <summary>Die Richtung, nach demselben Muster wie der Weg darueber.</summary>
        Public Property DialogCaptureShiftBackward As Boolean
            Get
                Return _dialogCaptureShiftBackward
            End Get
            Set(value As Boolean)
                If _dialogCaptureShiftBackward = value Then Return
                Me.RaiseAndSetIfChanged(_dialogCaptureShiftBackward, value)
                Me.RaisePropertyChanged(NameOf(DialogCaptureShiftForward))
            End Set
        End Property

        Public Property DialogCaptureShiftForward As Boolean
            Get
                Return Not _dialogCaptureShiftBackward
            End Get
            Set(value As Boolean)
                DialogCaptureShiftBackward = Not value
            End Set
        End Property

        Public Property DialogCaptureShiftDays As String
            Get
                Return _dialogCaptureShiftDays
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureShiftDays, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureShiftHours As String
            Get
                Return _dialogCaptureShiftHours
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureShiftHours, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureShiftMinutes As String
            Get
                Return _dialogCaptureShiftMinutes
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureShiftMinutes, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCaptureShiftSeconds As String
            Get
                Return _dialogCaptureShiftSeconds
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogCaptureShiftSeconds, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        ''' <summary>Ob sich der offene Dialog bestaetigen laesst. Die EINE Quelle dafuer: der Knopf
        ''' ist daran gebunden, und <see cref="ConfirmDialog"/>, wo auch RETURN ankommt, fragt sie
        ''' ebenso. Ein neuer Dialog mit einer Bedingung traegt sie nur hier ein.
        '''
        ''' Ein Knopf, der nichts tut, laesst den Nutzer raten, ob seine Eingabe angekommen ist.
        '''
        ''' Der ORTSDIALOG braucht etwas Lesbares im Feld.
        '''
        ''' "Filter anwenden" und "Exportieren nach" brauchen eine gewaehlte Vorgabe. Ist die Liste
        ''' leer - noch keine Anpassungsvorlage gespeichert, keine XMP-Vorgabe hinterlegt -, gab es
        ''' bisher keinen Hinweis: beim Stapel brach der Lauf wortlos ab, beim Export entstanden
        ''' Dateien ganz OHNE Look. Die Liste selbst sagt "Keine Vorgabe gespeichert"; ab hier sagt
        ''' es auch der Knopf.</summary>
        Public ReadOnly Property IsDialogPrimaryEnabled As Boolean
            Get
                If _dialogKind = AppDialogKind.SetPlace Then Return HasDialogPlace
                ' Ohne eine Reihe aus mindestens zwei Aufnahmen gaebe es nichts zu rechnen.
                If _dialogKind = AppDialogKind.MergeSeries Then Return DialogMergeSeriesPlan().Count > 0
                ' Kein Treffer, nichts zu setzen: der Knopf bliebe sonst offen und taete nichts.
                If _dialogKind = AppDialogKind.GpxTrack Then Return HasDialogGpxMatch
                If _dialogKind = AppDialogKind.CaptureDate Then Return HasDialogCaptureDate
                ' Ohne einen einzigen Haken gaebe es nichts zu uebertragen.
                If _dialogKind = AppDialogKind.CatalogTransfer Then Return DialogCatalogFields <> CatalogField.None
                If _dialogKind = AppDialogKind.RemoveMetadata Then
                    Return _dialogRemoveMetadataScope <> RemoveMetadataScope.None AndAlso EffectiveRemoveWhat <> MetadataRemovalFields.None
                End If
                ' Ohne Namen oder ohne einen einzigen Haken gaebe es nichts zu speichern.
                If _dialogKind = AppDialogKind.AdjustmentPresetSave Then
                    Return _dialogAdjustmentPresetSave IsNot Nothing AndAlso _dialogAdjustmentPresetSave.CanConfirm
                End If
                If _dialogKind = AppDialogKind.ModelDownload Then Return IsModelDialogPrimaryEnabled
                If _dialogKind = AppDialogKind.Import Then Return IsDialogImportPrimaryEnabled()
                If _dialogKind = AppDialogKind.Backup OrElse _dialogKind = AppDialogKind.Restore Then Return IsBackupDialogPrimaryEnabled()
                If BatchFilterHasNothingToDo() Then Return False
                If NeedsFilterChoice() Then Return Not String.IsNullOrWhiteSpace(_dialogSelectedFilterChoice)
                Return True
            End Get
        End Property

        ''' <summary>Taugt, was im Datumsdialog steht? Der Knopf haengt daran, und das ist Absicht:
        ''' vorher nahm der Dialog eine krumme Uhrzeit an, schloss sich und tat dann nichts - der
        ''' Nutzer sah nur, dass nichts passierte, und erfuhr nirgends warum.
        '''
        ''' Geprueft wird nur der GEWAEHLTE Weg. Die Felder des anderen stehen zwar noch da, sind
        ''' aber ausgeblendet - an einer Eingabe, die niemand sieht, darf der Knopf nicht haengen.</summary>
        Private ReadOnly Property HasDialogCaptureDate As Boolean
            Get
                If _dialogCaptureUsesShift Then Return TryReadDialogCaptureOffset() <> TimeSpan.Zero
                If Not _dialogCaptureDate.HasValue Then Return False
                Dim time As TimeSpan
                If Not CaptureDateService.TryParseTime(_dialogCaptureTime, time) Then Return False
                Dim increment As Integer
                Return Integer.TryParse(_dialogCaptureIncrement, increment)
            End Get
        End Property

        ''' <summary>Die eingetippte Zeitspanne, vorzeichenbehaftet. TimeSpan.Zero heisst "taugt
        ''' nicht ODER ist null" - beides ist derselbe Fall: es gibt nichts zu verschieben, und der
        ''' Knopf bleibt gesperrt.
        '''
        ''' Die vier Felder werden ADDIERT, nicht einzeln begrenzt: "90 Minuten" ist eine gueltige
        ''' Angabe, und wer sie so denkt, soll sie nicht in Stunden umrechnen muessen. Negative
        ''' Zahlen nimmt kein Feld an - die Richtung steht an den zwei Knoepfen darueber, und ein
        ''' Minus im Feld hiesse bei "zurueckstellen" eine doppelte Verneinung.</summary>
        Private Function TryReadDialogCaptureOffset() As TimeSpan
            Dim days, hours, minutes, seconds As Integer
            If Not Integer.TryParse(_dialogCaptureShiftDays, days) OrElse days < 0 Then Return TimeSpan.Zero
            If Not Integer.TryParse(_dialogCaptureShiftHours, hours) OrElse hours < 0 Then Return TimeSpan.Zero
            If Not Integer.TryParse(_dialogCaptureShiftMinutes, minutes) OrElse minutes < 0 Then Return TimeSpan.Zero
            If Not Integer.TryParse(_dialogCaptureShiftSeconds, seconds) OrElse seconds < 0 Then Return TimeSpan.Zero
            ' Als Sekunden in einem Long rechnen: vier Felder mit je einer ganzen Zahl kommen sonst
            ' beim Aufaddieren ueber den Bereich eines TimeSpan, und das waere eine Ausnahme statt
            ' einer gesperrten Schaltflaeche.
            Dim total = CLng(days) * 86400L + CLng(hours) * 3600L + CLng(minutes) * 60L + CLng(seconds)
            If total <= 0 OrElse total > MaxCaptureShiftSeconds Then Return TimeSpan.Zero
            Dim offset = TimeSpan.FromSeconds(total)
            Return If(_dialogCaptureShiftBackward, offset.Negate(), offset)
        End Function

        ''' <summary>Hundert Jahre. Eine Kamerauhr geht falsch, sie geht nicht in ein anderes
        ''' Jahrhundert - was darueber liegt, ist ein Vertipper.</summary>
        Private Const MaxCaptureShiftSeconds As Long = 100L * 366L * 86400L

        ''' <summary>Zeigt dieser Dialog gerade eine Vorgabenliste, aus der etwas gewaehlt sein MUSS?
        ''' Beim Export nur, solange die Filter-Sektion eingeschaltet ist - ist sie aus, wirkt die
        ''' Auswahl ohnehin nicht. Die automatische Bildverbesserung braucht keine: sie misst jedes
        ''' Bild selbst und stellt sich einen festen Eintrag in die Liste.</summary>
        Private Function NeedsFilterChoice() As Boolean
            If _dialogKind <> AppDialogKind.BatchFilter AndAlso _dialogKind <> AppDialogKind.ExportTo Then Return False
            If _dialogKind = AppDialogKind.ExportTo AndAlso Not _dialogExportUseFilter Then Return False
            Return IsDialogFilterChoiceVisible
        End Function

        ''' <summary>Ohne Filter besteht der Lauf allein aus dem Entrauschen. Steht das auf aus, gibt es
        ''' nichts zu tun: der Knopf bleibt dann gesperrt, statt die Bilder unveraendert neu zu
        ''' schreiben.</summary>
        Private Function BatchFilterHasNothingToDo() As Boolean
            Return _dialogKind = AppDialogKind.BatchFilter AndAlso IsDialogFilterSourceNone AndAlso
                   (IsDialogBatchDenoiseOff OrElse Not IsDialogBatchDenoiseAvailable)
        End Function

        Private _dialogPlaceQuery As String = ""
        Private _dialogPlaceLatitude As Double?
        Private _dialogPlaceLongitude As Double?
        Private _dialogPlaceLabel As String = ""
        Private _dialogPlaceTargetSummary As String = ""
        Private _dialogPlaceSearchToken As CancellationTokenSource
        Private _dialogPlaceMap As PlaceMapViewModel
        Private _dialogPlaceMapRequested As Boolean

        ''' <summary>Der zuletzt gesetzte Aufnahmeort, gesetzt oder eingefuegt. Dort oeffnet die Karte
        ''' des Dialogs, wenn das Bild noch keinen Ort hat. Gilt nur bis zum Beenden.</summary>
        Friend Property LastSetPlace As MapCoordinate

        ''' <summary>Die Karte des Ortsdialogs. Nothing, solange die Kartenansicht nicht freigegeben
        ''' oder der Dialog zu ist.</summary>
        Public Property DialogPlaceMap As PlaceMapViewModel
            Get
                Return _dialogPlaceMap
            End Get
            Private Set(value As PlaceMapViewModel)
                If _dialogPlaceMap Is value Then Return
                _dialogPlaceMap = value
                Me.RaisePropertyChanged()
                Me.RaisePropertyChanged(NameOf(HasDialogPlaceMap))
                Me.RaisePropertyChanged(NameOf(IsDialogPlaceMapHintVisible))
                Me.RaisePropertyChanged(NameOf(DialogWidth))
            End Set
        End Property

        Public ReadOnly Property HasDialogPlaceMap As Boolean
            Get
                Return _dialogPlaceMap IsNot Nothing
            End Get
        End Property

        ''' <summary>Was man mit der Karte tun kann, an der Stelle der Ergebniszeile, solange es noch
        ''' kein Ergebnis gibt.</summary>
        Public ReadOnly Property IsDialogPlaceMapHintVisible As Boolean
            Get
                Return HasDialogPlaceMap AndAlso Not HasDialogPlace
            End Get
        End Property

        ''' <summary>Der Knopf "Karte einschalten". Die Rueckfrage ist selbst ein Dialog, und es gibt
        ''' immer nur einen: der Ortsdialog tritt fuer sie ab und kommt danach mit seinem Stand wieder
        ''' (<see cref="ShowSetPlaceAsync"/>).</summary>
        Public ReadOnly Property EnableDialogPlaceMapCommand As ICommand =
            ReactiveCommand.Create(Sub()
                                       If Not DialogShowsSetPlace OrElse Not IsDialogOpen Then Return
                                       _dialogPlaceMapRequested = True
                                       CompleteDialog(Nothing)
                                   End Sub)

        Private Function CreatePlaceMap() As PlaceMapViewModel
            Return New PlaceMapViewModel(MapTileService.NormalizeTemplate(AppSettingsService.Load().MapTileUrl),
                                         LastSetPlace, AddressOf TakePlaceFromMap) With {.Pin = CurrentDialogPlace()}
        End Function

        ''' <summary>Die Nadel wurde gesetzt: ihre Stelle geht ins Feld, und von dort laeuft alles wie
        ''' beim Tippen.</summary>
        Private Sub TakePlaceFromMap(place As MapCoordinate)
            If place Is Nothing Then Return
            DialogPlaceQuery = GeotagService.FormatForInput(place.Latitude, place.Longitude)
        End Sub

        Private Function CurrentDialogPlace() As MapCoordinate
            If Not HasDialogPlace Then Return Nothing
            Return New MapCoordinate(_dialogPlaceLatitude.Value, _dialogPlaceLongitude.Value)
        End Function

        ''' <summary>Das eine Feld. Jede Aenderung stoesst die Auswertung an.</summary>
        Public Property DialogPlaceQuery As String
            Get
                Return _dialogPlaceQuery
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_dialogPlaceQuery, wanted, StringComparison.Ordinal) Then Return
                _dialogPlaceQuery = wanted
                Me.RaisePropertyChanged()
                EvaluatePlaceQuery()
            End Set
        End Property

        ''' <summary>Die Treffer der Ortssuche. Leer, sobald eine Koordinate erkannt wurde - dann
        ''' gibt es nichts mehr auszuwaehlen.</summary>
        Public ReadOnly Property DialogPlaceMatches As New ObservableCollection(Of PlaceMatch)()

        Private _dialogSelectedPlaceMatch As PlaceMatch

        Public Property DialogSelectedPlaceMatch As PlaceMatch
            Get
                Return _dialogSelectedPlaceMatch
            End Get
            Set(value As PlaceMatch)
                If _dialogSelectedPlaceMatch Is value Then Return
                _dialogSelectedPlaceMatch = value
                Me.RaisePropertyChanged()
                If value IsNot Nothing Then
                    _dialogPlaceLatitude = value.Latitude
                    _dialogPlaceLongitude = value.Longitude
                    _dialogPlaceLabel = value.DisplayText
                    RaisePlaceDialogProperties()
                End If
            End Set
        End Property

        Public ReadOnly Property HasDialogPlaceMatches As Boolean
            Get
                Return DialogPlaceMatches.Count > 0
            End Get
        End Property

        ''' <summary>Was tatsaechlich geschrieben wird - Koordinate und, wenn bekannt, der Ort dazu.
        ''' Leer, solange nichts erkannt ist; dann bleibt die Zeile weg statt zu raten.</summary>
        Public ReadOnly Property DialogPlacePreview As String
            Get
                If Not HasDialogPlace Then Return ""
                Dim text = GeotagService.FormatCoordinates(_dialogPlaceLatitude.Value, _dialogPlaceLongitude.Value)
                If _dialogPlaceLabel.Length > 0 Then text &= "  -  " & _dialogPlaceLabel
                Return text
            End Get
        End Property

        ''' <summary>Wohin es geht, nach Format getrennt. Vorher hinschreiben ist ehrlicher als ein
        ''' Ankreuzfeld: an einem JPEG wird die Datei selbst geaendert, bei allem anderen entsteht
        ''' eine Beistelldatei daneben.</summary>
        Public ReadOnly Property DialogPlaceTargetSummary As String
            Get
                Return _dialogPlaceTargetSummary
            End Get
        End Property

        Public ReadOnly Property HasDialogPlace As Boolean
            Get
                Return _dialogPlaceLatitude.HasValue AndAlso _dialogPlaceLongitude.HasValue
            End Get
        End Property

        ''' <summary>Der Hinweis IM Feld: was das Feld ueberhaupt annimmt. Ohne die
        ''' Ortstabelle nimmt es nur Koordinaten, und dann muss das auch dastehen.</summary>
        Public ReadOnly Property DialogPlaceHint As String
            Get
                If PlaceLookupService.Enabled Then
                    Return LocalizationService.T("Koordinate oder Ortsname, auch aus einer Karte kopiert")
                End If
                Return LocalizationService.T("Koordinate, auch aus einer Karte kopiert - für die Ortssuche fehlt die Ortstabelle")
            End Get
        End Property

        ''' <summary>Ein Beispiel unter dem Feld. Es sagt in einer Zeile mehr als jede Beschreibung
        ''' darueber - man sieht, dass beides in dasselbe Feld darf.</summary>
        Public ReadOnly Property DialogPlaceExample As String
            Get
                If PlaceLookupService.Enabled Then
                    Return LocalizationService.T("Zum Beispiel: 48.137154, 11.576124 oder Marburg")
                End If
                Return LocalizationService.T("Zum Beispiel: 48.137154, 11.576124")
            End Get
        End Property

        ''' <summary>Gesucht und nichts gefunden. Ohne diesen Satz wartet man auf eine Liste, die
        ''' nicht mehr kommt.</summary>
        Public ReadOnly Property HasDialogPlaceNoMatch As Boolean
            Get
                Return _dialogPlaceSearchedEmpty AndAlso Not HasDialogPlace AndAlso DialogPlaceMatches.Count = 0
            End Get
        End Property

        Public ReadOnly Property DialogPlaceNoMatchText As String
            Get
                Return LocalizationService.T("Kein Ort dieses Namens in der Ortstabelle")
            End Get
        End Property

        Private _dialogPlaceSearchedEmpty As Boolean

        Private Sub RaisePlaceDialogProperties()
            If _dialogPlaceMap IsNot Nothing Then _dialogPlaceMap.Pin = CurrentDialogPlace()
            Me.RaisePropertyChanged(NameOf(IsDialogPlaceMapHintVisible))
            Me.RaisePropertyChanged(NameOf(DialogPlacePreview))
            Me.RaisePropertyChanged(NameOf(HasDialogPlace))
            Me.RaisePropertyChanged(NameOf(HasDialogPlaceMatches))
            Me.RaisePropertyChanged(NameOf(HasDialogPlaceNoMatch))
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        ''' <summary>Wertet aus, was im Feld steht: erst Koordinate, sonst Ortsname.
        '''
        ''' Die Ortssuche laeuft VERZOEGERT und im Hintergrund. Bei jedem Tastendruck sofort in die
        ''' Tabelle zu greifen hiesse, den Bedienfaden fuer jeden Buchstaben anzuhalten - gemessen
        ''' rund sieben Millisekunden je Abfrage ueber 170540 Zeilen, und getippt wird schneller.</summary>
        Private Sub EvaluatePlaceQuery()
            _dialogPlaceSearchToken?.Cancel()
            _dialogPlaceSearchToken = Nothing

            Dim text = If(_dialogPlaceQuery, "").Trim()
            Dim latitude As Double, longitude As Double
            If GeotagService.TryParseCoordinates(text, latitude, longitude) Then
                _dialogPlaceLatitude = latitude
                _dialogPlaceLongitude = longitude
                ' Zur Koordinate den Ortsnamen dazu, wenn die Tabelle einen kennt - dann steht in
                ' der Vorschau nicht nur eine Zahl.
                Dim hit = If(PlaceLookupService.Enabled, PlaceLookupService.Nearest(latitude, longitude), Nothing)
                _dialogPlaceLabel = If(hit Is Nothing, "",
                                       hit.Name & ", " & PlaceLookupService.LocalizedCountry(hit.CountryCode, hit.Country))
                DialogPlaceMatches.Clear()
                _dialogSelectedPlaceMatch = Nothing
                _dialogPlaceSearchedEmpty = False
                Me.RaisePropertyChanged(NameOf(DialogSelectedPlaceMatch))
                RaisePlaceDialogProperties()
                Return
            End If

            ' Kein Koordinatenpaar: dann ist es ein Ortsname - oder noch gar nichts.
            _dialogPlaceLatitude = Nothing
            _dialogPlaceLongitude = Nothing
            _dialogPlaceLabel = ""
            _dialogSelectedPlaceMatch = Nothing
            Me.RaisePropertyChanged(NameOf(DialogSelectedPlaceMatch))
            If text.Length < 2 OrElse Not PlaceLookupService.Enabled Then
                DialogPlaceMatches.Clear()
                _dialogPlaceSearchedEmpty = False
                RaisePlaceDialogProperties()
                Return
            End If

            Dim cts As New CancellationTokenSource()
            _dialogPlaceSearchToken = cts
            Dim token = cts.Token
            Dim ignored = SearchPlacesAsync(text, token)
            RaisePlaceDialogProperties()
        End Sub

        Private Async Function SearchPlacesAsync(text As String, token As CancellationToken) As Task
            Try
                Await Task.Delay(250, token).ConfigureAwait(False)
                Dim matches = Await Task.Run(Function() PlaceLookupService.Search(text), token).ConfigureAwait(False)
                If token.IsCancellationRequested Then Return
                Await Dispatcher.UIThread.InvokeAsync(Sub()
                                                          If token.IsCancellationRequested Then Return
                                                          DialogPlaceMatches.Clear()
                                                          For Each match In matches
                                                              DialogPlaceMatches.Add(match)
                                                          Next
                                                          ' Erst JETZT gilt "gesucht und nichts gefunden" - vorher
                                                          ' war die Suche nur noch nicht gelaufen.
                                                          _dialogPlaceSearchedEmpty = matches.Count = 0
                                                          RaisePlaceDialogProperties()
                                                      End Sub)
            Catch ex As OperationCanceledException
                ' Der naechste Tastendruck hat uebernommen.
            Catch ex As Exception
                DiagnosticLogService.LogException("Dialog.Ortssuche", ex)
            End Try
        End Function

        ''' <summary>Fragt nach einem Aufnahmeort fuer diese Bilder. Nothing, wenn abgebrochen wurde
        ''' oder nichts Brauchbares im Feld stand.</summary>
        ''' <param name="initialQuery">Vorbelegung des Feldes. Bei EINEM Bild, das schon eine
        ''' Koordinate hat, steht sie beim Oeffnen drin - dann sieht man, was gilt, und kann sie
        ''' korrigieren statt sie neu zu tippen.</param>
        Public Async Function ShowSetPlaceAsync(paths As IList(Of String),
                                                Optional initialQuery As String = "") As Task(Of SetPlaceDialogResult)
            _dialogPlaceQuery = ""
            _dialogPlaceLatitude = Nothing
            _dialogPlaceLongitude = Nothing
            _dialogPlaceLabel = ""
            _dialogSelectedPlaceMatch = Nothing
            _dialogPlaceSearchedEmpty = False
            DialogPlaceMatches.Clear()
            _dialogPlaceTargetSummary = BuildPlaceTargetSummary(paths)

            Me.RaisePropertyChanged(NameOf(DialogPlaceQuery))
            Me.RaisePropertyChanged(NameOf(DialogSelectedPlaceMatch))
            Me.RaisePropertyChanged(NameOf(DialogPlaceTargetSummary))
            Me.RaisePropertyChanged(NameOf(DialogPlaceHint))
            Me.RaisePropertyChanged(NameOf(DialogPlaceExample))
            RaisePlaceDialogProperties()

            ' Ueber die Eigenschaft setzen, nicht ueber das Feld: so laeuft die Auswertung mit und
            ' die Vorschau steht sofort da.
            If Not String.IsNullOrWhiteSpace(initialQuery) Then DialogPlaceQuery = initialQuery

            _dialogPlaceMapRequested = False
            If AppSettingsService.Load().MapViewEnabled Then DialogPlaceMap = CreatePlaceMap()
            Dim result As String = Nothing
            Try
                Do
                    result = Await ShowDialogAsync(AppDialogKind.SetPlace,
                                                   "Aufnahmeort setzen",
                                                   "Tippe eine Koordinate oder einen Ortsnamen. Die Ortssuche läuft auf diesem Gerät.",
                                                   "",
                                                   "Setzen",
                                                   "Abbrechen")
                    If Not _dialogPlaceMapRequested Then Exit Do
                    ' "Karte einschalten": erst die Rueckfrage, dann derselbe Dialog mit demselben Stand,
                    ' nach einem Ja mit Karte.
                    _dialogPlaceMapRequested = False
                    If Await Settings.AskAndEnableMapViewAsync() Then DialogPlaceMap = CreatePlaceMap()
                Loop
            Finally
                DialogPlaceMap = Nothing
            End Try
            _dialogPlaceSearchToken?.Cancel()
            _dialogPlaceSearchToken = Nothing
            If result Is Nothing Then Return Nothing
            If Not HasDialogPlace Then Return Nothing
            Return New SetPlaceDialogResult With {
                .Latitude = _dialogPlaceLatitude.Value,
                .Longitude = _dialogPlaceLongitude.Value,
                .Label = _dialogPlaceLabel}
        End Function

        ''' <summary>"2 JPEG bekommen den Ort in die Datei, 1 weitere Datei eine Beistelldatei" -
        ''' der Satz, der im Dialog steht, bevor irgendetwas geschrieben wird.</summary>
        Private Shared Function BuildPlaceTargetSummary(paths As IList(Of String)) As String
            If paths Is Nothing OrElse paths.Count = 0 Then Return ""
            ' Enumerable.Count und nicht paths.Count(...): bei einer IList verdeckt die Eigenschaft
            ' Count die Erweiterungsmethode, und der Ausdruck laesst sich dann nicht uebersetzen.
            Dim jpegCount = Enumerable.Count(paths, Function(p) GeotagService.IsJpegPath(p))
            Dim otherCount = paths.Count - jpegCount
            Dim parts As New List(Of String)()
            If jpegCount > 0 Then
                parts.Add(String.Format(LocalizationService.T("{0} JPEG bekommen den Ort in die Datei"), jpegCount))
            End If
            If otherCount > 0 Then
                parts.Add(String.Format(LocalizationService.T("{0} Dateien bekommen eine Beistelldatei daneben"), otherCount))
            End If
            Return String.Join(", ", parts)
        End Function

        ' ── Aufnahmeort aus einer GPS-Aufzeichnung ──────────────────────────────
        '
        ' Der Dialog stellt genau ZWEI Fragen, und beide muss er stellen:
        '
        ' DER ZEITVERSATZ ist unvermeidlich. In der Aufzeichnung steht UTC, im Bild eine Ortszeit
        ' ohne Zeitzone - ohne den Versatz gibt es keinen Abgleich, sondern nur Raten. Der
        ' Vorschlag steht im Feld (siehe GpxTrackService.SuggestOffset), und daneben zaehlt die
        ' Vorschau mit, wie viele Bilder damit einen Ort bekaemen. Das ist die einzige
        ' Rueckmeldung, die VOR dem Schreiben moeglich ist.
        '
        ' DER ABSTAND entscheidet ueber die Raender: ob eine Aufnahme kurz vor dem Einschalten des
        ' Geraets noch dazugehoert und ob eine Luecke mitten in der Aufzeichnung ueberbrueckt
        ' werden darf. Zehn Minuten sind die Vorgabe, aenderbar, weil beides vom Geraet abhaengt.

        Private _dialogGpxTrack As GpxTrack
        Private _dialogGpxCaptureTimes As New List(Of DateTime)()
        Private _dialogGpxOffset As String = "+00:00"
        Private _dialogGpxTolerance As String = GpxTrackService.DefaultToleranceMinutes.ToString(CultureInfo.InvariantCulture)
        Private _dialogGpxTrackSummary As String = ""
        Private _dialogGpxSelectionSummary As String = ""
        Private _dialogGpxHint As String = ""

        Public ReadOnly Property DialogShowsGpxTrack As Boolean
            Get
                Return _dialogKind = AppDialogKind.GpxTrack
            End Get
        End Property

        ''' <summary>Was in der Datei steht: Name, Zeitraum und Anzahl der Punkte. Ohne diese Zeile
        ''' waere nicht zu sehen, ob ueberhaupt die gemeinte Aufzeichnung offen ist.</summary>
        Public ReadOnly Property DialogGpxTrackSummary As String
            Get
                Return _dialogGpxTrackSummary
            End Get
        End Property

        ''' <summary>Wie viele Bilder gemeint sind und wie viele davon ueberhaupt eine Aufnahmezeit
        ''' tragen. Ein Bild ohne Zeit ist nicht zuzuordnen, und das gehoert vorher gesagt.</summary>
        Public ReadOnly Property DialogGpxSelectionSummary As String
            Get
                Return _dialogGpxSelectionSummary
            End Get
        End Property

        Public Property DialogGpxOffset As String
            Get
                Return _dialogGpxOffset
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_dialogGpxOffset, wanted, StringComparison.Ordinal) Then Return
                _dialogGpxOffset = wanted
                Me.RaisePropertyChanged()
                RaiseGpxDialogProperties()
            End Set
        End Property

        Public Property DialogGpxTolerance As String
            Get
                Return _dialogGpxTolerance
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_dialogGpxTolerance, wanted, StringComparison.Ordinal) Then Return
                _dialogGpxTolerance = wanted
                Me.RaisePropertyChanged()
                RaiseGpxDialogProperties()
            End Set
        End Property

        ''' <summary>Warum der Versatz so im Feld steht. Leer, wenn er einfach die Zeitzone dieses
        ''' Rechners ist - dann gibt es nichts zu erklaeren.</summary>
        Public ReadOnly Property DialogGpxHint As String
            Get
                Return _dialogGpxHint
            End Get
        End Property

        Public ReadOnly Property HasDialogGpxHint As Boolean
            Get
                Return _dialogGpxHint.Length > 0
            End Get
        End Property

        ''' <summary>Wie viele Bilder mit den Werten im Feld einen Ort bekaemen. Sie zaehlt beim
        ''' Tippen mit: wer am Versatz dreht, sieht sofort, ob er naeher herankommt.</summary>
        Public ReadOnly Property DialogGpxPreview As String
            Get
                If _dialogGpxTrack Is Nothing Then Return ""
                Dim matched = CountDialogGpxMatches()
                If matched <= 0 Then Return LocalizationService.T("Kein Bild liegt in der Aufzeichnung")
                Return String.Format(LocalizationService.T("{0} von {1} Bildern bekommen einen Aufnahmeort"),
                                     matched, _dialogGpxCaptureTimes.Count)
            End Get
        End Property

        Public ReadOnly Property HasDialogGpxMatch As Boolean
            Get
                Return CountDialogGpxMatches() > 0
            End Get
        End Property

        ''' <summary>Die Werte aus den beiden Feldern. Nothing, solange eines davon nicht taugt -
        ''' daran haengt der Knopf.</summary>
        Private Function TryReadDialogGpxValues() As GpxTrackDialogResult
            Dim offset As TimeSpan
            If Not GpxTrackService.TryParseOffset(_dialogGpxOffset, offset) Then Return Nothing
            Dim minutes As Integer
            If Not Integer.TryParse(If(_dialogGpxTolerance, "").Trim(), NumberStyles.Integer,
                                    CultureInfo.InvariantCulture, minutes) Then Return Nothing
            If minutes < 0 OrElse minutes > 1440 Then Return Nothing
            Return New GpxTrackDialogResult With {.CameraOffset = offset, .ToleranceMinutes = minutes}
        End Function

        Private Function CountDialogGpxMatches() As Integer
            Dim values = TryReadDialogGpxValues()
            If values Is Nothing OrElse _dialogGpxTrack Is Nothing Then Return 0
            Return GpxTrackService.CountMatches(_dialogGpxTrack, _dialogGpxCaptureTimes,
                                                values.CameraOffset,
                                                TimeSpan.FromMinutes(values.ToleranceMinutes))
        End Function

        Private Sub RaiseGpxDialogProperties()
            Me.RaisePropertyChanged(NameOf(DialogGpxPreview))
            Me.RaisePropertyChanged(NameOf(HasDialogGpxMatch))
            Me.RaisePropertyChanged(NameOf(DialogGpxHint))
            Me.RaisePropertyChanged(NameOf(HasDialogGpxHint))
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        ''' <summary>Fragt Zeitversatz und Abstand fuer diese Aufzeichnung ab. Nothing, wenn
        ''' abgebrochen wurde.</summary>
        ''' <param name="track">Die gelesene Aufzeichnung.</param>
        ''' <param name="captureTimes">Die Aufnahmezeiten der gewaehlten Bilder - nur die, die eine
        ''' haben.</param>
        ''' <param name="selectedCount">Wie viele Bilder insgesamt gewaehlt sind. Die Differenz zu
        ''' den Aufnahmezeiten steht im Dialog, damit niemand raten muss, warum weniger Bilder
        ''' gemeint sind als markiert.</param>
        Public Async Function ShowGpxTrackAsync(track As GpxTrack,
                                                captureTimes As IReadOnlyList(Of DateTime),
                                                selectedCount As Integer) As Task(Of GpxTrackDialogResult)
            _dialogGpxTrack = track
            _dialogGpxCaptureTimes = If(captureTimes Is Nothing, New List(Of DateTime)(), captureTimes.ToList())
            _dialogGpxTolerance = GpxTrackService.DefaultToleranceMinutes.ToString(CultureInfo.InvariantCulture)

            Dim tolerance = TimeSpan.FromMinutes(GpxTrackService.DefaultToleranceMinutes)
            Dim suggested = GpxTrackService.SuggestOffset(track, _dialogGpxCaptureTimes, tolerance)
            _dialogGpxOffset = GpxTrackService.FormatOffset(suggested)

            ' Der Hinweis steht nur da, wo der Vorschlag NICHT die hiesige Zeitzone ist: dann ist er
            ' aus den Daten gerechnet, und der Nutzer soll wissen, dass er geraten wurde.
            Dim localOffset = TimeSpan.Zero
            If _dialogGpxCaptureTimes.Count > 0 Then
                localOffset = TimeZoneInfo.Local.GetUtcOffset(
                    DateTime.SpecifyKind(_dialogGpxCaptureTimes(0), DateTimeKind.Local))
            End If
            _dialogGpxHint = If(suggested = localOffset, "",
                                LocalizationService.T("Vorgeschlagen, weil die Aufnahmezeiten sonst außerhalb der Aufzeichnung liegen"))

            _dialogGpxTrackSummary = BuildGpxTrackSummary(track)
            _dialogGpxSelectionSummary = String.Format(
                LocalizationService.T("{0} Bilder gewählt, {1} davon mit Aufnahmezeit"),
                selectedCount, _dialogGpxCaptureTimes.Count)

            Me.RaisePropertyChanged(NameOf(DialogGpxOffset))
            Me.RaisePropertyChanged(NameOf(DialogGpxTolerance))
            Me.RaisePropertyChanged(NameOf(DialogGpxTrackSummary))
            Me.RaisePropertyChanged(NameOf(DialogGpxSelectionSummary))
            RaiseGpxDialogProperties()

            Dim result = Await ShowDialogAsync(AppDialogKind.GpxTrack,
                                               "Aufnahmeort aus Aufzeichnung",
                                               "Jedes Bild bekommt den Ort, an dem die Aufzeichnung zu seiner Aufnahmezeit war. Der Zeitversatz bringt die Kamerauhr mit der Aufzeichnung zur Deckung.",
                                               "",
                                               "Setzen",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing
            Return TryReadDialogGpxValues()
        End Function

        ''' <summary>"Wanderung Norddeich, 4212 Punkte, 14.06.2026 09:12 bis 17:40 Uhr". Die Zeiten
        ''' stehen in der Zeitzone DIESES Rechners da und nicht in UTC: so steht es auch auf der
        ''' Uhr, mit der der Nutzer den Versatz abschaetzt.</summary>
        Private Shared Function BuildGpxTrackSummary(track As GpxTrack) As String
            If track Is Nothing OrElse track.IsEmpty Then Return ""
            Dim parts As New List(Of String)()
            Dim name = If(track.Name, "").Trim()
            If name.Length = 0 Then name = Path.GetFileName(track.SourcePath)
            If name.Length > 0 Then parts.Add(name)
            parts.Add(String.Format(LocalizationService.T("{0} Punkte"), track.Points.Count))
            Dim startLocal = track.StartUtc.ToLocalTime()
            Dim endLocal = track.EndUtc.ToLocalTime()
            parts.Add(String.Format(LocalizationService.T("{0} bis {1}"),
                                    LocalizationService.FormatDateTime(startLocal),
                                    If(startLocal.Date = endLocal.Date,
                                       LocalizationService.FormatTime(endLocal),
                                       LocalizationService.FormatDateTime(endLocal))))
            Return String.Join(", ", parts)
        End Function

        ''' Das Zieldateinamen-Muster ueberall, wo NEUE Dateien entstehen, auch bei Speichern unter:
        ''' dort fuehrt dieses Feld den Namen (vorbelegt mit dem Vorschlag), mit derselben Auswahl,
        ''' denselben Platzhaltern und an derselben Stelle unter dem Ordner wie beim Exportieren.
        ''' Beim Ueberschreiben behaelt jede Datei ihren Namen (dann ist der Block ohnehin aus).
        Public ReadOnly Property IsDialogNamePatternVisible As Boolean
            Get
                Return DialogShowsSaveAsOptions
            End Get
        End Property

        ''' <summary>Bekommt das Namensfeld beim Oeffnen den Fokus? Bei Speichern unter, denn dort
        ''' steht der Name in diesem Feld statt im allgemeinen Eingabefeld.</summary>
        Public ReadOnly Property DialogFocusesNamePattern As Boolean
            Get
                Return _dialogKind = AppDialogKind.SaveAs
            End Get
        End Property

        Private _dialogTargetNamePattern As String = ""

        ''' <summary>Dateinamen-Muster fuer die ZIELDATEIEN der Stapel-Funktionen (leer = Originalname
        ''' behalten). Gleiche Platzhalter wie beim Stapel-Umbenennen (ExpandTargetNamePattern).</summary>
        Public Property DialogTargetNamePattern As String
            Get
                Return _dialogTargetNamePattern
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogTargetNamePattern, value)
            End Set
        End Property

        ''' Speichern-unter und Konvertieren-nach zählen mit dazu: die Zeile „Übernehmen" trägt vier
        ''' Umschalt-Buttons nebeneinander, die bei 440 px nicht mehr aufs Formular passen
        '''.
        Public ReadOnly Property DialogUsesWideLayout As Boolean
            Get
                Return DialogShowsFileConflict OrElse DialogShowsBatchRename OrElse DialogShowsMergeSeries OrElse DialogShowsSearch OrElse
                       DialogShowsBatchResize OrElse DialogShowsSaveAsMetaOptions OrElse DialogShowsShortcuts
            End Get
        End Property

        Public ReadOnly Property DialogWidth As Double
            Get
                ' Der Suchdialog: Feld, Vergleich und Wert jeder Bedingung nebeneinander, dazu die
                ' Beschriftungsspalte von 200; "ist nicht leer" und die langen Feldnamen brauchen
                ' mehr als die 820 von vorher.
                If DialogShowsSearch Then Return 980
                ' Erweiterungen herunterladen: Beispielbild, Beschreibung und Knopf nebeneinander;
                ' schmaler bricht die Beschreibung in viele kurze Zeilen.
                If DialogShowsExtensionDownload Then Return 960
                ' Das Protokoll: lange Zeilen, die nicht umbrechen sollen.
                If DialogShowsDiagnosticLog Then Return 960
                ' Die Tastenkuerzel brauchen die Breite fuer ihre zwei Spalten (Taste 230, Wirkung).
                If DialogShowsFileConflict OrElse DialogShowsBatchRename OrElse DialogShowsMergeSeries OrElse
                   DialogShowsShortcuts Then Return 820
                ' Die Stapel-Dialoge teilen sich mit „Exportieren nach“ umfangreiche Formulare
                ' und den Speichern-unter-Block; Einlesen zeigt Quelle und Ziel als Pfade. Alle
                ' gehen in DERSELBEN Breite auf, damit ein langer Zielordner lesbar bleibt, die
                ' Schalterzeilen Luft haben und die Dialoge beim Wechsel nicht springen.
                ' Vorher 840, Einlesen 680.
                '
                ' NICHT SCHMALER ALS 840: bei 780 blieben von den fünfzehn Größen-Vorgaben genau
                ' zwei Bildpunkte zu wenig, und die letzte („32") rutschte allein in eine zweite
                ' Zeile (Nutzerbefund mit Bildschirmaufnahme). Bei 570 fiel in Speichern unter im
                ' Englischen mit groesserer Schrift EXIF aus der Zeile "Uebernehmen"
                ' (Forumsbefund mit Bildschirmaufnahme).
                If DialogShowsBatchResize OrElse DialogShowsExportTo OrElse DialogShowsImport OrElse
                   _dialogKind = AppDialogKind.BatchConvert OrElse
                   _dialogKind = AppDialogKind.BatchFilter OrElse
                   _dialogKind = AppDialogKind.WatermarkPreset OrElse
                   _dialogKind = AppDialogKind.SaveAs Then Return 960
                ' Aufnahmedatum: die beiden Wege stehen als Optionen nebeneinander, und bei 440
                ' wurde "Um eine Zeitspanne verschieben" abgeschnitten (Nutzerbefund).
                If DialogShowsCaptureDate Then Return 570
                ' Aufnahmeort in derselben Breite: die beiden Metadaten-Dialoge stehen im selben
                ' Untermenue nebeneinander und sollen nicht unterschiedlich breit aufgehen.
                ' Mit Karte breiter: auf 570 sieht man von einer Stadt zu wenig, um sich zurechtzufinden.
                If DialogShowsSetPlace Then Return If(HasDialogPlaceMap, 720, 570)
                ' Titel und Beschreibung: dasselbe Untermenue, dieselbe Breite. Die Beschreibung
                ' ist mehrzeilig und braucht die Breite fuer lesbare Zeilen.
                If DialogShowsImageDescription Then Return 570
                ' Die beiden Metadaten-Rueckfragen mit Optionen: dieselbe Breite, die laengste
                ' Option ("zusaetzlich Bewertung, Etikett ...") bricht sonst in drei Zeilen um.
                If DialogShowsRemoveMetadata OrElse DialogShowsCatalogTransfer Then Return 570
                ' Der Vergleich hat zwei Wertspalten nebeneinander, dazu Beschriftung, Pfeile,
                ' Loeschknoepfe und im Fuss drei Bedienelemente. Bei 840 ueberlappten sich die
                ' Bedienelemente (Nutzerbefund); 1100 gibt jeder Wertspalte gut 400 Punkte.
                If DialogShowsCompareMetadata Then Return 1100
                ' Anpassung speichern: Gruppenname, Zaehler und Haken in einer Zeile, darunter die
                ' Regler eingerueckt.
                If DialogShowsAdjustmentPresetSave Then Return 520
                ' Anpassungen verwalten: Ordnerbaum und Liste nebeneinander. Jede Zeile der Liste
                ' traegt Name, "Anwenden" und vier Symbolknoepfe, aufgeklappt stehen die Regler in
                ' drei Spalten; der Baum braucht Platz fuer Einrueckung, Zaehler und drei Knoepfe.
                If DialogShowsAdjustmentPresetManager Then Return 1040
                ' Wasserzeichen verwalten: die Vorschau ist die Hauptflaeche, daneben stehen die
                ' Bedienelemente in der Breite des Editors. In einem kleineren Fenster so breit, wie
                ' dort Platz ist.
                If DialogShowsWatermarkManager Then Return Math.Min(1320, Math.Max(640, _dialogAreaWidth - 32))
                If DialogShowsBackupOrRestore Then Return 620
                Return 440
            End Get
        End Property

        Public Property DialogExistingFile As FileConflictInfo
            Get
                Return _dialogExistingFile
            End Get
            Set(value As FileConflictInfo)
                Me.RaiseAndSetIfChanged(_dialogExistingFile, value)
            End Set
        End Property

        Public Property DialogIncomingFile As FileConflictInfo
            Get
                Return _dialogIncomingFile
            End Get
            Set(value As FileConflictInfo)
                Me.RaiseAndSetIfChanged(_dialogIncomingFile, value)
            End Set
        End Property

        ''' <summary>Startwert des Qualitätsreglers: die in den Einstellungen gepflegte
        ''' JPEG-Qualität. Die Stapel- und Export-Dialoge starteten mit einer fest verdrahteten 90
        ''' und gingen damit ausgerechnet an der Einstellung vorbei, die dafür da ist.</summary>
        Private Shared Function DefaultJpgQuality() As Integer
            Return AppSettingsService.NormalizeJpgSaveQuality(AppSettingsService.Load().JpgSaveQuality)
        End Function

        ''' <summary>Vorgewähltes Zielformat aus den Einstellungen. FPX gibt es NUR beim Speichern
        ''' unter; wo es nicht in der Auswahlliste steht (Stapel, Export), fällt die Vorgabe auf JPG
        ''' zurück - sonst stünde in der Liste eine Auswahl, die es dort gar nicht gibt.</summary>
        Public Shared Function DefaultSaveFormat(Optional allowFpx As Boolean = False) As String
            Dim value = AppSettingsService.NormalizeDefaultSaveFormat(AppSettingsService.Load().DefaultSaveFormat)
            If String.Equals(value, "FPX", StringComparison.OrdinalIgnoreCase) AndAlso
               (Not allowFpx OrElse Not FpxService.Enabled) Then Return "JPG"
            If String.Equals(value, "JXL", StringComparison.OrdinalIgnoreCase) AndAlso Not JxlEncodeService.IsAvailable Then Return "JPG"
            Return value
        End Function

        Public ReadOnly Property IsDialogJpgQualityVisible As Boolean
            Get
                ' JPEG XL nimmt dieselbe Zahl wie JPEG, 100 heisst dort verlustfrei.
                Return DialogShowsSaveAsOptions AndAlso
                       (String.Equals(_dialogSelectedFormat, "JPG", StringComparison.OrdinalIgnoreCase) OrElse
                        String.Equals(_dialogSelectedFormat, "JXL", StringComparison.OrdinalIgnoreCase))
            End Get
        End Property

        ''' <summary>Die EIGENE Qualitaetszeile fuer das UEBERSCHREIBEN: der Speichern-unter-Block
        ''' (Format, Ziel, Qualitaet) ist dann komplett ausgeblendet, neu encodiert wird die Datei
        ''' trotzdem. Vorher wurde still mit einem festen bzw. dem Vorgabewert gespeichert, ohne
        ''' dass man es sehen oder aendern konnte. Sichtbar nur, wenn
        ''' JPG-Quellen im Stapel sind - bei reinen PNG-Stapeln gibt es nichts einzustellen.</summary>
        Public ReadOnly Property IsDialogOverwriteJpgQualityVisible As Boolean
            Get
                Return DialogOverwriteActive AndAlso _dialogBatchSourcesIncludeJpg
            End Get
        End Property

        ''' <summary>Ueberschreibt der GERADE OFFENE Stapeldialog die Originale? Die drei Haken
        ''' leben in getrennten Feldern, die nur ihr eigener Dialog beim Oeffnen zuruecksetzt -
        ''' ohne die Weiche ueber die Dialogart zoege ein stehengebliebener Haken eines anderen
        ''' Dialogs den Qualitaetsregler mit herein.</summary>
        Private ReadOnly Property DialogOverwriteActive As Boolean
            Get
                Return (_dialogKind = AppDialogKind.BatchResize AndAlso _dialogBatchResizeOverwrite) OrElse
                       (_dialogKind = AppDialogKind.BatchFilter AndAlso _dialogBatchFilterOverwrite) OrElse
                       (_dialogKind = AppDialogKind.WatermarkPreset AndAlso _dialogBatchWatermarkOverwrite)
            End Get
        End Property

        ''' <summary>Sind JPG-Dateien im Stapel des offenen Dialogs? Entscheidet zusammen mit dem
        ''' Ueberschreiben-Haken ueber den Qualitaetsregler.</summary>
        Private _dialogBatchSourcesIncludeJpg As Boolean = False

        ''' Überschreiben blendet Format, Ziel und Namenszusatz aus - wie beim Stapel-Filter.
        Public Property DialogBatchResizeOverwrite As Boolean
            Get
                Return _dialogBatchResizeOverwrite
            End Get
            Set(value As Boolean)
                If _dialogBatchResizeOverwrite = value Then Return
                _dialogBatchResizeOverwrite = value
                ' Die Wahl bleibt über Sitzungen erhalten.
                AppSettingsService.SaveBatchResizeOverwriteOriginals(value)
                ' Beim Ueberschreiben startet die Qualitaet auf 95 (dem frueheren festen Wert),
                ' bei Kopien gilt wieder die Einstellung.
                DialogJpgQuality = If(value, 95, DefaultJpgQuality())
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeOverwrite))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsOptions))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsMetaOptions))
                Me.RaisePropertyChanged(NameOf(DialogWidth))
                Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogOverwriteJpgQualityVisible))
            End Set
        End Property

        Public ReadOnly Property DialogBatchResizeInterpolationOptions As IReadOnlyList(Of String)
            Get
                Return New String() {"Nächstgelegen", "Bilinear", "Bikubisch"}
            End Get
        End Property

        ''' <summary>Die Auswahl fuer das Hochskalieren mit Modell. Der erste Eintrag ist das
        ''' Abschalten; danach kommt, was an Modelldateien wirklich vorliegt.
        '''
        ''' Gespeichert wird der deutsche TEXT und nicht der Modellschluessel - so wie bei der
        ''' Neuberechnung daneben. Angezeigt wird er uebersetzt, verglichen im Quelltext.</summary>
        Public ReadOnly Property DialogUpscaleModelOptions As IReadOnlyList(Of String)
            Get
                Dim liste As New List(Of String) From {UpscaleOffLabel}
                liste.AddRange(OfferedUpscaleModels().Select(Function(m) m.Label))
                Return liste
            End Get
        End Property

        ''' <summary>Der Text fuer "nicht vergroessern". Steht als Konstante hier, weil er an drei
        ''' Stellen verglichen wird und ein Tippfehler den Schalter still wirkungslos machte.</summary>
        Private Const UpscaleOffLabel As String = "Nicht vergrößern"

        ''' <summary>Gibt es ueberhaupt ein Modell? Ohne eines bleibt die Zeile weg - eine Auswahl
        ''' mit nur "aus" waere eine Frage ohne Antwortmoeglichkeit.</summary>
        Public ReadOnly Property IsDialogUpscaleAvailable As Boolean
            Get
                ' Auch ohne geladene Datei: ein fehlendes Modell wird vor dem Lauf nachgefragt
                ' (EnsureBatchModelsAsync).
                Return AiModelService.RuntimeAvailable
            End Get
        End Property

        ''' <summary>Was die Auswahl anbietet: jedes bekannte Modell, sobald die Laufzeit da ist.</summary>
        Private Shared Function OfferedUpscaleModels() As IReadOnlyList(Of UpscaleModelService.UpscaleModel)
            If Not AiModelService.RuntimeAvailable Then Return New List(Of UpscaleModelService.UpscaleModel)()
            Return UpscaleModelService.KnownModels
        End Function

        ''' <summary>Fehlt ein Modell, das der Stapel braucht, wird NACH dem Dialog gefragt: der
        ''' Dialog ist dann zu, und eine zweite Rueckfrage stuende nicht ueber ihm.
        '''
        ''' DER DOWNLOAD IST MODAL, und erst deshalb darf der Stapel danach weiterlaufen. Er steht in
        ''' der Busy-Anzeige mit Abbrechen, und die faengt die Maus ab: kein zweiter Stapel, kein
        ''' zweiter Dialog, der Felder umstellt, die erst beim Lauf gelesen werden (der Haken fuer
        ''' gespeicherte Bearbeitungen etwa), und kein Ende eines fremden Laufs. Ohne Weiterlaufen
        ''' muesste man den Dialog neu oeffnen, und der setzt Modellwahl und Entrauschen zurueck.</summary>
        Private Async Function EnsureBatchModelsAsync(denoise As DenoiseModelService.DenoiseRequest, upscaleKey As String,
                                                      denoiseSources As IReadOnlyList(Of String)) As Task(Of Boolean)
            If denoise IsNot Nothing Then
                Dim needed = If(denoiseSources Is Nothing, DenoiseModelService.RequiredModelsFor(RawDenoiseMethod.TreeNet),
                                Await Task.Run(Function() DenoiseModelService.RequiredModelsForFiles(denoiseSources)))
                If Not Await Settings.RequestModelsAsync(LocalizationService.T("Entrauschen"), needed) Then Return False
            End If
            If Not String.IsNullOrEmpty(upscaleKey) AndAlso
               Not Await Settings.RequestModelsAsync(LocalizationService.T("Hochskalieren"), {upscaleKey}) Then Return False
            Return True
        End Function

        ''' <summary>Sind die gewoehnlichen Groessenfelder zu sehen? Beim Hochskalieren NICHT.
        '''
        ''' Der Grund ist nicht Platzersparnis: das Modell bringt seinen eigenen Massstab mit, und
        ''' daneben eine Zielbreite anzubieten hiesse, zwei Wege zur selben Groesse gleichzeitig zu
        ''' oeffnen. Wer beides ausfuellt, hat eine Erwartung, die einer der beiden Wege enttaeuschen
        ''' muss. Weggeblendet UND nicht angewandt - siehe die Ergebnisse der beiden Dialoge, die
        ''' die Groessenfelder in diesem Fall auf null setzen.</summary>
        Public ReadOnly Property IsDialogResizeSizeVisible As Boolean
            Get
                Return String.IsNullOrEmpty(_dialogUpscaleModelKey)
            End Get
        End Property

        Public Property DialogUpscaleModelLabel As String
            Get
                ' UNUEBERSETZT zurueckgeben. Die Auswahlliste traegt die deutschen Quelltexte, und
                ' uebersetzt wird erst in der Anzeige (ItemTemplate). Gaebe der Getter den
                ' uebersetzten Text zurueck, faende die Liste ihn in einer anderen Sprache nicht
                ' wieder und stuende leer da - der Wert ist der Vergleichsschluessel, nicht die
                ' Anzeige.
                Dim treffer = OfferedUpscaleModels().FirstOrDefault(
                    Function(m) String.Equals(m.Key, _dialogUpscaleModelKey, StringComparison.OrdinalIgnoreCase))
                Return If(treffer Is Nothing, UpscaleOffLabel, treffer.Label)
            End Get
            Set(value As String)
                Dim treffer = OfferedUpscaleModels().FirstOrDefault(
                    Function(m) String.Equals(m.Label, value, StringComparison.Ordinal))
                _dialogUpscaleModelKey = If(treffer Is Nothing, "", treffer.Key)
                Me.RaisePropertyChanged(NameOf(DialogUpscaleModelLabel))
                Me.RaisePropertyChanged(NameOf(DialogUpscaleModelHint))
                ' Mit der Wahl verschwinden die gewoehnlichen Groessenfelder - oder kommen zurueck.
                Me.RaisePropertyChanged(NameOf(IsDialogResizeSizeVisible))
            End Set
        End Property

        ''' <summary>Was das gewaehlte Modell tut und was es kostet.</summary>
        Public ReadOnly Property DialogUpscaleModelHint As String
            Get
                Dim treffer = OfferedUpscaleModels().FirstOrDefault(
                    Function(m) String.Equals(m.Key, _dialogUpscaleModelKey, StringComparison.OrdinalIgnoreCase))
                If treffer Is Nothing Then
                    Return LocalizationService.T("Vergrößert jedes Bild mit einem gelernten Modell, statt seine Bildpunkte nur zu mitteln. Das kostet Sekunden bis Minuten je Bild.")
                End If
                Return LocalizationService.T(treffer.Hint)
            End Get
        End Property

        ''' <summary>Der Schluessel des gewaehlten Modells, leer heisst "nicht vergroessern".</summary>
        Private _dialogUpscaleModelKey As String = ""

        ''' <summary>Die Wahl bei jedem Dialogstart zuruecksetzen - ABSICHTLICH anders als bei den
        ''' uebrigen Dialogwerten, die sich der Benutzer merken laesst.
        '''
        ''' Der Grund ist der Preis: ein Modelldurchlauf kostet Sekunden bis Minuten JE BILD. Eine
        ''' Wahl, die vom letzten Mal stehen bleibt, liesse einen Stapel von hundert Fotos
        ''' stundenlang rechnen, ohne dass jemand sie in diesem Durchgang getroffen haette.
        ''' Wiederholung ist hier nicht die Regel, sondern die Ausnahme.</summary>
        Private Sub ResetDialogUpscaleModel()
            _dialogUpscaleModelKey = ""
            Me.RaisePropertyChanged(NameOf(DialogUpscaleModelLabel))
            Me.RaisePropertyChanged(NameOf(DialogUpscaleModelHint))
            Me.RaisePropertyChanged(NameOf(DialogUpscaleModelOptions))
            Me.RaisePropertyChanged(NameOf(IsDialogUpscaleAvailable))
            Me.RaisePropertyChanged(NameOf(IsDialogResizeSizeVisible))
        End Sub

        Public Property DialogBatchResizeWidthText As String
            Get
                Return _dialogBatchResizeWidthText
            End Get
            Set(value As String)
                _dialogBatchResizeScalePercent = 0
                Dim normalized = NormalizeResizeDimensionText(value)
                ' Das Verhaeltnis VOR der Aenderung merken - danach ist es ja schon verstellt.
                Dim oldWidth = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
                Dim oldHeight = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
                Me.RaiseAndSetIfChanged(_dialogBatchResizeWidthText, normalized)
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
                ' Waehrend im Feld getippt wird, bleibt die andere Kante stehen - sie zieht beim
                ' Verlassen nach (CommitBatchResizeEdgeEdit).
                If _dialogBatchResizeEdgeEditing Then Return
                CoupleBatchResizeEdge(fromWidth:=True, oldWidth:=oldWidth, oldHeight:=oldHeight)
            End Set
        End Property

        Public Property DialogBatchResizeHeightText As String
            Get
                Return _dialogBatchResizeHeightText
            End Get
            Set(value As String)
                _dialogBatchResizeScalePercent = 0
                Dim normalized = NormalizeResizeDimensionText(value)
                Dim oldWidth = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
                Dim oldHeight = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
                Me.RaiseAndSetIfChanged(_dialogBatchResizeHeightText, normalized)
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
                If _dialogBatchResizeEdgeEditing Then Return
                CoupleBatchResizeEdge(fromWidth:=False, oldWidth:=oldWidth, oldHeight:=oldHeight)
            End Set
        End Property

        ''' Laeuft gerade eine gekoppelte Aenderung? Sonst riefe der eine Setter den anderen und der
        ''' wieder den ersten.
        Private _dialogBatchResizeSyncing As Boolean = False

        ''' <summary>Zieht bei gesperrtem Seitenverhaeltnis die jeweils andere Kante mit - im
        ''' Verhaeltnis der BEIDEN EINGETRAGENEN WERTE.
        '''
        ''' Wichtig ist, WORAUS das Verhaeltnis kommt. Eine frühere Fassung nahm es aus einem
        ''' Beispielbild des Stapels; bei einem quadratischen Beispiel liessen sich dann nur noch
        ''' identische Werte eintragen, und einem gemischten Stapel war das Format dieses einen
        ''' Bildes aufgezwungen. Das Verhaeltnis der beiden Felder ist dagegen genau das, was der
        ''' Nutzer selbst hingeschrieben hat.
        '''
        ''' Gekoppelt wird nur, wenn BEIDE Felder gefuellt sind: ein einzelner Wert bedeutet
        ''' weiterhin "laengste Kante" und haette gar kein Verhaeltnis, aus dem sich etwas ableiten
        ''' liesse.</summary>
        Private Sub CoupleBatchResizeEdge(fromWidth As Boolean, oldWidth As Integer, oldHeight As Integer)
            If _dialogBatchResizeSyncing OrElse Not _dialogBatchResizeLockAspect Then Return
            If oldWidth <= 0 OrElse oldHeight <= 0 Then Return
            Dim ratio = oldWidth / CDbl(oldHeight)
            If ratio <= 0.0001 Then Return

            _dialogBatchResizeSyncing = True
            Try
                If fromWidth Then
                    Dim width = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
                    If width <= 0 Then Return
                    Dim height = Math.Max(1, CInt(Math.Round(width / ratio)))
                    _dialogBatchResizeHeightText = height.ToString(CultureInfo.InvariantCulture)
                    Me.RaisePropertyChanged(NameOf(DialogBatchResizeHeightText))
                Else
                    Dim height = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
                    If height <= 0 Then Return
                    Dim width = Math.Max(1, CInt(Math.Round(height * ratio)))
                    _dialogBatchResizeWidthText = width.ToString(CultureInfo.InvariantCulture)
                    Me.RaisePropertyChanged(NameOf(DialogBatchResizeWidthText))
                End If
            Finally
                _dialogBatchResizeSyncing = False
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
            End Try
        End Sub

        ''' Steht die Tastatur gerade in einem der beiden Kantenfelder? Dann bleibt die Kopplung
        ''' liegen, samt dem Verhaeltnis, das beim Betreten des Feldes galt.
        Private _dialogBatchResizeEdgeEditing As Boolean = False
        Private _dialogBatchResizeEdgeWidth As Integer = 0
        Private _dialogBatchResizeEdgeHeight As Integer = 0

        ''' <summary>Das Feld wurde betreten: ab jetzt zieht die andere Kante NICHT mehr bei jedem
        ''' Anschlag nach, sondern erst beim Verlassen.
        '''
        ''' Der Grund ist das Verhaeltnis, aus dem gekoppelt wird: es kommt aus den beiden
        ''' eingetragenen Werten. Bei jedem Anschlag gerechnet, ist jeder Zwischenstand eine neue
        ''' Vorgabe - wer in 1000x500 eine 1500 tippt, sieht die Hoehe ueber 1, 5 und 50 wandern,
        ''' und jede dieser Zwischenrundungen ist ein Fehler, der in der naechsten steckt. Gemerkt
        ''' wird deshalb das Verhaeltnis von VOR der Eingabe, angewandt wird es einmal am
        ''' Ende.</summary>
        Public Sub BeginBatchResizeEdgeEdit()
            _dialogBatchResizeEdgeWidth = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
            _dialogBatchResizeEdgeHeight = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
            _dialogBatchResizeEdgeEditing = True
        End Sub

        ''' <summary>Das Feld ist verlassen (oder mit der Eingabetaste bestaetigt): jetzt zieht die
        ''' andere Kante nach, im Verhaeltnis von vor der Eingabe.</summary>
        Public Sub CommitBatchResizeEdgeEdit(fromWidth As Boolean)
            If Not _dialogBatchResizeEdgeEditing Then Return
            _dialogBatchResizeEdgeEditing = False
            CoupleBatchResizeEdge(fromWidth, _dialogBatchResizeEdgeWidth, _dialogBatchResizeEdgeHeight)
        End Sub

        Private Shared Function ParseBatchResizeDimension(text As String) As Integer
            Dim value As Integer
            If Not Integer.TryParse(If(text, "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, value) Then Return 0
            Return Math.Max(0, value)
        End Function

        Public Property DialogBatchResizeLockAspect As Boolean
            Get
                Return _dialogBatchResizeLockAspect
            End Get
            Set(value As Boolean)
                ' Umschalten rechnet nichts um: die eingetragenen Werte bleiben stehen und
                ' bedeuten je nach Schalter Zielkasten (an) oder exakte Zielmasse (aus).
                Me.RaiseAndSetIfChanged(_dialogBatchResizeLockAspect, value)
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
            End Set
        End Property

        ''' <summary>„Lange Kante": EIN Wert statt Breite und Höhe. Er begrenzt bei jedem Bild die
        ''' längere Kante - ein Stapel aus Quer- und Hochformaten kommt so einheitlich heraus, ohne
        ''' dass man für jede Ausrichtung getrennt rechnen müsste. Technisch ist das genau der schon
        ''' vorhandene Fall „nur eine Kante gesetzt" (siehe ImageProcessor.ApplyResize); der Schalter
        ''' macht ihn bedienbar, statt ihn im leeren Höhenfeld zu verstecken. Das Seitenverhältnis
        ''' ist dabei zwingend gehalten - ohne zweite Kante gäbe es sonst nichts zu strecken.</summary>
        Public Property DialogBatchResizeLongEdge As Boolean
            Get
                Return _dialogBatchResizeLongEdge
            End Get
            Set(value As Boolean)
                If _dialogBatchResizeLongEdge = value Then Return
                _dialogBatchResizeLongEdge = value
                If value Then
                    _dialogBatchResizeLockAspect = True
                    CollapseBatchResizeToLongEdge()
                End If
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeLongEdge))
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeLockAspect))
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeLockAspectEnabled))
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
                Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeEdgeFieldsVisible))
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeWidthText))
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeHeightText))
            End Set
        End Property

        ''' Im Lange-Kante-Modus ist das Seitenverhältnis zwingend gehalten - der Haken bleibt
        ''' sichtbar und gesetzt, damit man sieht was gilt, ist aber nicht abwählbar.
        Public ReadOnly Property IsDialogBatchResizeLockAspectEnabled As Boolean
            Get
                Return Not _dialogBatchResizeLongEdge
            End Get
        End Property

        ''' Breite und Höhe weichen im Lange-Kante-Modus dem einen Kantenfeld.
        Public ReadOnly Property IsDialogBatchResizeEdgeFieldsVisible As Boolean
            Get
                Return Not _dialogBatchResizeLongEdge
            End Get
        End Property

        ''' <summary>Führt zwei eingetragene Kanten auf die längere zusammen: sie wird zur Kantenlänge,
        ''' die zweite bleibt leer. Nur so bedeutet der Wert für ApplyResize „längste Kante".</summary>
        Private Sub CollapseBatchResizeToLongEdge()
            Dim width = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
            Dim height = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
            Dim edge = Math.Max(width, height)
            _dialogBatchResizeWidthText = If(edge > 0, edge.ToString(CultureInfo.InvariantCulture), "")
            _dialogBatchResizeHeightText = ""
        End Sub

        ''' <summary>"Rahmen nach Bildformat drehen": Breite und Höhe gelten für ein Hochformat getauscht,
        ''' wenn der Kasten quer liegt, und umgekehrt (siehe ImageAdjustments.ResizeRotateBox).</summary>
        Public Property DialogBatchResizeRotateBox As Boolean
            Get
                Return _dialogBatchResizeRotateBox
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogBatchResizeRotateBox, value)
            End Set
        End Property

        ''' Ohne einen Kasten, der quer oder hoch liegt, gibt es nichts zu drehen.
        Public ReadOnly Property IsDialogBatchResizeRotateBoxEnabled As Boolean
            Get
                If _dialogBatchResizeLongEdge OrElse Not _dialogBatchResizeLockAspect OrElse
                   _dialogBatchResizeScalePercent > 0 Then Return False
                Dim width = ParseBatchResizeDimension(_dialogBatchResizeWidthText)
                Dim height = ParseBatchResizeDimension(_dialogBatchResizeHeightText)
                Return width > 0 AndAlso height > 0 AndAlso width <> height
            End Get
        End Property

        ''' <summary>"Nicht vergroessern": Bilder unterhalb der Zielgroesse bleiben unveraendert
        ''' (Gegenstueck zu "Don't Enlarge" in gaengigen Export-Dialogen).</summary>
        Public Property DialogBatchResizeNoUpscale As Boolean
            Get
                Return _dialogBatchResizeNoUpscale
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogBatchResizeNoUpscale, value)
            End Set
        End Property

        Public Property DialogBatchResizeInterpolationLabel As String
            Get
                Select Case _dialogBatchResizeInterpolation
                    Case ResizeInterpolationMode.Nearest
                        Return LocalizationService.T("Nächstgelegen")
                    Case ResizeInterpolationMode.Bicubic
                        Return LocalizationService.T("Bikubisch")
                    Case Else
                        Return LocalizationService.T("Bilinear")
                End Select
            End Get
            Set(value As String)
                Select Case value
                    Case "Nächstgelegen"
                        _dialogBatchResizeInterpolation = ResizeInterpolationMode.Nearest
                    Case "Bikubisch"
                        _dialogBatchResizeInterpolation = ResizeInterpolationMode.Bicubic
                    Case Else
                        _dialogBatchResizeInterpolation = ResizeInterpolationMode.Bilinear
                End Select
                Me.RaisePropertyChanged(NameOf(DialogBatchResizeInterpolationLabel))
            End Set
        End Property

        Public Property DialogSelectedWatermarkPresetName As String
            Get
                Return _dialogSelectedWatermarkPresetName
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_dialogSelectedWatermarkPresetName, If(value, "").Trim())
                ' Eine andere Vorlage bringt eigene Lage und Groesse mit - die Felder muessen ihr
                ' folgen, sonst stuenden die Werte der vorigen darin.
                LoadWatermarkPresetIntoDialogFields(
                    _dialogWatermarkPresets.FirstOrDefault(
                        Function(pr) String.Equals(pr.Name, _dialogSelectedWatermarkPresetName, StringComparison.OrdinalIgnoreCase)))
            End Set
        End Property

        ' --- Wasserzeichen im Stapel: Lage und Groesse -------------------------------------
        ' Die Vorlage bringt Anker und Groesse mit, aber ein Stapel braucht sie oft anders als der
        ' Einzelfall (anderes Zielformat, kleinere Bilder). Beides ist hier fuer diesen Lauf
        ' aenderbar, OHNE die gespeicherte Vorlage zu veraendern - der Dialog gibt eine Kopie
        ' zurueck (siehe ShowWatermarkPresetDialogAsync).

        Private _dialogWatermarkAnchor As String = "BottomRight"
        Private _dialogWatermarkWidthPixels As Integer = 480
        Private _dialogWatermarkHeightPixels As Integer = 180
        Private _dialogWatermarkWidthText As String = "480"
        ''' Traegt die gewaehlte Vorlage eine Bilddatei? Nur dann hat die Breite eine eindeutige
        ''' Bedeutung (siehe IsDialogWatermarkWidthVisible).
        Private _dialogWatermarkHasImage As Boolean = False
        Private _dialogWatermarkLockAspect As Boolean = True
        ''' Breite/Hoehe der gewaehlten Vorlage. Bezugsverhaeltnis fuer die gekoppelte Hoehe:
        ''' bei einem BILD-Wasserzeichen hat der Editor die Box bereits auf das Bildformat
        ''' geschnappt, bei einem TEXT-Wasserzeichen ist es das gewaehlte Kaestchen. In beiden
        ''' Faellen ist es genau das Verhaeltnis, das der Nutzer in der Vorlage gesehen hat -
        ''' die Bilddatei dafuer zu oeffnen waere teurer und koennte gar nicht mehr da sein.
        Private _dialogWatermarkAspect As Double = 480.0 / 180.0
        ''' Deckkraft (0 bis 100) und Randabstand von der Ankerecke in Bildpunkten. Anders als die
        ''' Breite gelten beide fuer Bild- UND Textwasserzeichen eindeutig und sind deshalb immer
        ''' einstellbar. Wie die Breite nur fuer diesen Lauf; die Vorlage bleibt unveraendert.
        Private _dialogWatermarkOpacity As Double = 100
        ''' Die Deckkraft der gewaehlten Vorlage: Startwert des Reglers und Ziel seines Doppelklicks.
        Private _dialogWatermarkOpacityDefault As Double = 100
        Private _dialogWatermarkOffsetXPixels As Integer = 24
        Private _dialogWatermarkOffsetYPixels As Integer = 24
        Private _dialogWatermarkOffsetXText As String = "24"
        Private _dialogWatermarkOffsetYText As String = "24"

        ''' <summary>Deckkraft in Prozent, ein Regler wie die JPG-Qualitaet im selben Dialog. Ganze
        ''' Prozent, mehr unterscheidet niemand an einem Wasserzeichen.</summary>
        Public Property DialogWatermarkOpacity As Double
            Get
                Return _dialogWatermarkOpacity
            End Get
            Set(value As Double)
                Dim clamped = Math.Round(Math.Max(0.0, Math.Min(100.0, value)))
                If clamped = _dialogWatermarkOpacity Then Return
                _dialogWatermarkOpacity = clamped
                Me.RaisePropertyChanged(NameOf(DialogWatermarkOpacity))
            End Set
        End Property

        ''' <summary>Wohin der Doppelklick auf den Regler zurueckstellt: die Deckkraft der Vorlage.</summary>
        Public ReadOnly Property DialogWatermarkOpacityDefault As Double
            Get
                Return _dialogWatermarkOpacityDefault
            End Get
        End Property

        ''' <summary>Waagrechter Randabstand von der Ankerecke in Bildpunkten. Darf negativ sein: die
        ''' Vorlage aus dem Editor kann das Wasserzeichen ueber den Rand hinaus schieben.</summary>
        Public Property DialogWatermarkOffsetXText As String
            Get
                Return _dialogWatermarkOffsetXText
            End Get
            Set(value As String)
                Dim normalized = NormalizeWatermarkNumberText(value, allowNegative:=True, maxDigits:=6)
                Me.RaiseAndSetIfChanged(_dialogWatermarkOffsetXText, normalized)
                Dim parsed As Integer
                If Integer.TryParse(normalized, Globalization.NumberStyles.AllowLeadingSign,
                                    Globalization.CultureInfo.InvariantCulture, parsed) Then
                    _dialogWatermarkOffsetXPixels = parsed
                End If
            End Set
        End Property

        ''' <summary>Senkrechter Randabstand, wie <see cref="DialogWatermarkOffsetXText"/>.</summary>
        Public Property DialogWatermarkOffsetYText As String
            Get
                Return _dialogWatermarkOffsetYText
            End Get
            Set(value As String)
                Dim normalized = NormalizeWatermarkNumberText(value, allowNegative:=True, maxDigits:=6)
                Me.RaiseAndSetIfChanged(_dialogWatermarkOffsetYText, normalized)
                Dim parsed As Integer
                If Integer.TryParse(normalized, Globalization.NumberStyles.AllowLeadingSign,
                                    Globalization.CultureInfo.InvariantCulture, parsed) Then
                    _dialogWatermarkOffsetYPixels = parsed
                End If
            End Set
        End Property

        ''' Ziffern und, wo erlaubt, ein fuehrendes Minus. Anders als bei der Breite bleibt eine
        ''' einzelne Null stehen: ein Randabstand von 0 ist ein gueltiger Wert, keine leere Eingabe.
        Private Shared Function NormalizeWatermarkNumberText(value As String, allowNegative As Boolean,
                                                             maxDigits As Integer) As String
            Dim text = If(value, "").Trim()
            Dim negative = allowNegative AndAlso text.StartsWith("-", StringComparison.Ordinal)
            Dim digits = New String(text.Where(AddressOf Char.IsDigit).ToArray())
            If digits.Length > maxDigits Then digits = digits.Substring(0, maxDigits)
            If digits.Length > 1 Then digits = digits.TrimStart("0"c)
            If digits.Length = 0 AndAlso text.Contains("0"c) Then digits = "0"
            If negative AndAlso digits.Length > 0 AndAlso digits <> "0" Then Return "-" & digits
            If negative AndAlso digits.Length = 0 Then Return "-"
            Return digits
        End Function

        Public Property DialogWatermarkAnchor As String
            Get
                Return _dialogWatermarkAnchor
            End Get
            Set(value As String)
                Dim normalized = AppSettingsService.NormalizeAnnotationAnchorName(value)
                If String.Equals(_dialogWatermarkAnchor, normalized, StringComparison.Ordinal) Then Return
                _dialogWatermarkAnchor = normalized
                Me.RaisePropertyChanged(NameOf(DialogWatermarkAnchor))
            End Set
        End Property

        ''' <summary>Breite als TEXT, nicht als Zahl - wie in den uebrigen Stapel-Formularen.
        ''' Ein NumericUpDown liefert beim Leeren Nothing und warf beim Binden auf ein Integer eine
        ''' InvalidCastException mitten im Dialog; ausserdem bringt es sein eigenes Aussehen mit,
        ''' das neben den Feldern der Nachbarzeilen fremd wirkt. Ein leeres Feld zaehlt hier als
        ''' "unveraendert" und faellt auf den Wert der Vorlage zurueck.</summary>
        Public Property DialogWatermarkWidthText As String
            Get
                Return _dialogWatermarkWidthText
            End Get
            Set(value As String)
                Dim normalized = NormalizeWatermarkSizeText(value)
                Me.RaiseAndSetIfChanged(_dialogWatermarkWidthText, normalized)
                Dim widthValue = ParseWatermarkSize(normalized, 0)
                If widthValue <= 0 Then Return
                _dialogWatermarkWidthPixels = widthValue
                ' Gesperrtes Verhaeltnis: die Hoehe folgt der Breite. Der umgekehrte Weg ist
                ' gesperrt (Feld deaktiviert), sonst zoegen sich beide gegenseitig.
                If _dialogWatermarkLockAspect AndAlso _dialogWatermarkAspect > 0.0001 Then
                    _dialogWatermarkHeightPixels = Math.Max(1, Math.Min(100000, CInt(Math.Round(widthValue / _dialogWatermarkAspect))))
                    Me.RaisePropertyChanged(NameOf(DialogWatermarkHeightText))
                End If
            End Set
        End Property

        ''' Nur Ziffern durchlassen, Laenge begrenzen - dieselbe Haltung wie bei der Bildgroesse:
        ''' das Feld wehrt Unsinn ab, statt ihn erst beim Bestaetigen zu melden.
        Private Shared Function NormalizeWatermarkSizeText(value As String) As String
            Dim digits = New String(If(value, "").Where(AddressOf Char.IsDigit).ToArray())
            If digits.Length > 6 Then digits = digits.Substring(0, 6)
            Return digits.TrimStart("0"c)
        End Function

        Private Shared Function ParseWatermarkSize(value As String, fallback As Integer) As Integer
            Dim parsed As Integer
            If Not Integer.TryParse(If(value, "").Trim(), Globalization.NumberStyles.Integer,
                                    Globalization.CultureInfo.InvariantCulture, parsed) Then Return fallback
            Return Math.Max(0, Math.Min(100000, parsed))
        End Function


        ''' <summary>Die mitlaufende Hoehe - NUR zum Anzeigen. Sie ist kein zweiter Regler, sondern
        ''' das Ergebnis aus Breite und Seitenverhaeltnis der Vorlage; sichtbar, damit man beim
        ''' Eintippen einer Breite sofort sieht, wie gross das Wasserzeichen wirklich wird, statt es
        ''' im Kopf auszurechnen.</summary>
        Public ReadOnly Property DialogWatermarkHeightText As String
            Get
                Return _dialogWatermarkHeightPixels.ToString(Globalization.CultureInfo.InvariantCulture)
            End Get
        End Property

        ''' <summary>Die Breite ist nur dort einstellbar, wo sie EINDEUTIG ist: bei einem
        ''' BILD-Wasserzeichen mit gesperrtem Seitenverhaeltnis folgt die Hoehe zwingend. Bei einem
        ''' Textwasserzeichen bestimmt die Schriftgroesse die Ausdehnung, und ohne Sperre waeren es
        ''' zwei unabhaengige Werte - beides gehoert in die Vorlage, nicht in den Stapeldialog.
        ''' Ein zweiter Sperrschalter hier waere eine zweite Wahrheit ueber dieselbe Sache.</summary>
        Public ReadOnly Property IsDialogWatermarkWidthVisible As Boolean
            Get
                Return _dialogWatermarkHasImage AndAlso _dialogWatermarkLockAspect
            End Get
        End Property

        Public ReadOnly Property SetDialogWatermarkAnchorCommand As ICommand

        ''' Uebernimmt Anker, Groesse und Sperre der gewaehlten Vorlage in die Dialogfelder.
        Private Sub LoadWatermarkPresetIntoDialogFields(preset As WatermarkPresetSettings)
            If preset Is Nothing Then Return
            _dialogWatermarkAnchor = AppSettingsService.NormalizeAnnotationAnchorName(preset.Anchor)
            _dialogWatermarkWidthPixels = Math.Max(1, Math.Min(100000, CInt(Math.Round(preset.WidthPixels))))
            _dialogWatermarkHeightPixels = Math.Max(1, Math.Min(100000, CInt(Math.Round(preset.HeightPixels))))
            _dialogWatermarkLockAspect = preset.LockAspect
            _dialogWatermarkHasImage = Not String.IsNullOrWhiteSpace(preset.ImagePath)
            _dialogWatermarkAspect = If(_dialogWatermarkHeightPixels > 0,
                                        _dialogWatermarkWidthPixels / CDbl(_dialogWatermarkHeightPixels), 1.0)
            _dialogWatermarkWidthText = _dialogWatermarkWidthPixels.ToString(Globalization.CultureInfo.InvariantCulture)
            _dialogWatermarkOpacity = Math.Round(Math.Max(0.0, Math.Min(100.0, preset.Opacity)))
            _dialogWatermarkOpacityDefault = _dialogWatermarkOpacity
            _dialogWatermarkOffsetXPixels = CInt(Math.Max(-100000.0, Math.Min(100000.0, Math.Round(preset.OffsetXPixels))))
            _dialogWatermarkOffsetYPixels = CInt(Math.Max(-100000.0, Math.Min(100000.0, Math.Round(preset.OffsetYPixels))))
            _dialogWatermarkOffsetXText = _dialogWatermarkOffsetXPixels.ToString(Globalization.CultureInfo.InvariantCulture)
            _dialogWatermarkOffsetYText = _dialogWatermarkOffsetYPixels.ToString(Globalization.CultureInfo.InvariantCulture)
            For Each name In {NameOf(DialogWatermarkAnchor), NameOf(DialogWatermarkWidthText),
                              NameOf(DialogWatermarkHeightText), NameOf(IsDialogWatermarkWidthVisible),
                              NameOf(DialogWatermarkOpacity), NameOf(DialogWatermarkOpacityDefault),
                              NameOf(DialogWatermarkOffsetXText),
                              NameOf(DialogWatermarkOffsetYText)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        Public Property DialogBatchWatermarkOverwrite As Boolean
            Get
                Return _dialogBatchWatermarkOverwrite
            End Get
            Set(value As Boolean)
                If _dialogBatchWatermarkOverwrite = value Then Return
                _dialogBatchWatermarkOverwrite = value
                AppSettingsService.SaveBatchWatermarkOverwriteOriginals(value)
                ' Beim Ueberschreiben startet die Qualitaet auf 95 (dem frueheren festen Wert),
                ' bei Kopien gilt wieder die Einstellung.
                DialogJpgQuality = If(value, 95, DefaultJpgQuality())
                Me.RaisePropertyChanged(NameOf(DialogBatchWatermarkOverwrite))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsOptions))
                Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsMetaOptions))
                Me.RaisePropertyChanged(NameOf(DialogWidth))
                Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
                Me.RaisePropertyChanged(NameOf(IsDialogOverwriteJpgQualityVisible))
            End Set
        End Property

        Public Sub SetDialogBatchResizePreset(preset As String)
            _dialogBatchResizeScalePercent = 0
            Select Case If(preset, "")
                Case "Original"
                    ' Als Anteil gemerkt, nicht als Masse: die Masse des ersten Bildes waeren fuer die
                    ' anderen ein Kasten, ebenso fuer das naechste, wenn der Dialog wieder aufgeht.
                    _dialogBatchResizeScalePercent = 100
                    SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
                Case "75%"
                    _dialogBatchResizeScalePercent = 75
                    SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
                Case "50%"
                    _dialogBatchResizeScalePercent = 50
                    SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
                Case "25%"
                    _dialogBatchResizeScalePercent = 25
                    SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
                Case "UHD"
                    _dialogBatchResizeWidthText = "3840"
                    _dialogBatchResizeHeightText = "2160"
                Case "Full-HD"
                    _dialogBatchResizeWidthText = "1920"
                    _dialogBatchResizeHeightText = "1080"
                Case "SD"
                    _dialogBatchResizeWidthText = "1280"
                    _dialogBatchResizeHeightText = "720"
                Case Else
                    ' Reine Kantenlaenge: EIN Wert, der bei gehaltenem Seitenverhaeltnis die
                    ' laengste Kante jedes Bildes begrenzt (siehe ImageProcessor.ApplyResize).
                    Dim edge As Integer
                    If Integer.TryParse(preset, edge) AndAlso edge > 0 Then
                        _dialogBatchResizeWidthText = edge.ToString(CultureInfo.InvariantCulture)
                        _dialogBatchResizeHeightText = ""
                    End If
            End Select
            ' Die Kasten-Vorgaben (UHD, Full-HD, SD) und die Prozentwerte tragen zwei Kanten ein -
            ' im Lange-Kante-Modus zählt davon nur die längere.
            If _dialogBatchResizeLongEdge Then CollapseBatchResizeToLongEdge()
            RaiseDialogBatchResizeProperties()
        End Sub

        Private Sub RaiseDialogBatchResizeProperties()
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeWidthText))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeHeightText))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeLockAspect))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeLongEdge))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeLockAspectEnabled))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeEdgeFieldsVisible))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeRotateBox))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchResizeRotateBoxEnabled))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeNoUpscale))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeInterpolationLabel))
            Me.RaisePropertyChanged(NameOf(DialogBatchResizeOverwrite))
            Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsOptions))
            Me.RaisePropertyChanged(NameOf(DialogShowsSaveAsMetaOptions))
            Me.RaisePropertyChanged(NameOf(DialogWidth))
            Me.RaisePropertyChanged(NameOf(IsDialogJpgQualityVisible))
            Me.RaisePropertyChanged(NameOf(IsSaveAsImmichAvailable))
        End Sub

        Private Shared Function NormalizeResizeDimensionText(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return ""

            Dim parsed As Integer
            If Integer.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, parsed) OrElse
               Integer.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, parsed) Then
                Return Math.Max(0, Math.Min(50000, parsed)).ToString(CultureInfo.InvariantCulture)
            End If

            Return ""
        End Function

        Private Shared Function ParseResizeDimension(value As String) As Integer
            Dim parsed As Integer
            If Integer.TryParse(If(value, "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, parsed) OrElse
               Integer.TryParse(If(value, "").Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, parsed) Then
                Return Math.Max(0, Math.Min(50000, parsed))
            End If

            Return 0
        End Function



        Private Sub SetDialogBatchResizeTextsFromScale(scalePercent As Integer)
            ' "Original" bei mehreren Bildern: keine Groesse gilt fuer alle, die Felder bleiben leer.
            If (scalePercent = 100 AndAlso _dialogBatchResizeManyImages) OrElse
               _dialogBatchResizeSourceWidth <= 0 OrElse _dialogBatchResizeSourceHeight <= 0 OrElse scalePercent <= 0 Then
                _dialogBatchResizeWidthText = ""
                _dialogBatchResizeHeightText = ""
                Return
            End If

            Dim width = Math.Max(1, CInt(Math.Round(_dialogBatchResizeSourceWidth * scalePercent / 100.0)))
            Dim height = Math.Max(1, CInt(Math.Round(_dialogBatchResizeSourceHeight * scalePercent / 100.0)))
            _dialogBatchResizeWidthText = width.ToString(CultureInfo.InvariantCulture)
            _dialogBatchResizeHeightText = height.ToString(CultureInfo.InvariantCulture)
        End Sub

        ' Die Knopfbeschriftungen sind Optional-Vorgaben und müssen deshalb Konstanten bleiben
        ' (VB verlangt konstante Ausdrücke) - übersetzt wird daher IM RUMPF, nicht in der Signatur.
        ' Genau daran lag es, dass „OK"/„Abbrechen" in jeder Sprache deutsch blieben.
        Public Async Function ShowMessageAsync(titleText As String, messageText As String, Optional confirmText As String = "OK") As Task Implements IViewerHost.ShowMessageAsync, IEditorHost.ShowMessageAsync
            Await ShowDialogAsync(AppDialogKind.Message, titleText, messageText, "", LocalizationService.T(confirmText), "")
        End Function

        ''' <summary>Vor einem Ausgabeweg fragen, ob vermerkte Vorgaenge mitgerechnet werden sollen.
        '''
        ''' Sie stecken bei einem RAW oder PSD nicht in der Datei, sondern nur als Vermerk daneben
        ''' (siehe <see cref="ImageProcessor.HasPendingBakedOperations"/>). Sie mitzurechnen kostet
        ''' Minuten je Bild - deshalb wird gefragt und nicht entschieden. Ist nichts offen, kommt
        ''' auch keine Frage.</summary>
        Public Async Function AskApplyPendingBakedAsync(paths As IEnumerable(Of String)) As Task(Of Boolean)
            Dim affected = ImageProcessor.CountPathsWithPendingBakedOperations(paths)
            If affected <= 0 Then Return False
            Return Await ShowConfirmAsync(
                LocalizationService.T("Gespeicherte Bearbeitung anwenden?"),
                String.Format(LocalizationService.T("Bei {0} Bild(ern) ist eine Bearbeitung gespeichert, die noch in die Bildpunkte gerechnet werden muss - etwa Entrauschen oder eine entfernte Stelle. Mitrechnen kostet mehrere Minuten je Bild; ohne kommt das Bild ohne diese Bearbeitung heraus."), affected),
                LocalizationService.T("Mitrechnen"), LocalizationService.T("Ohne"))
        End Function

        ''' <summary>Vor Druck und Collage fragen, wenn sich zu einem der Bilder die Bearbeitung nicht
        ''' lesen laesst: es kaeme unbearbeitet heraus, und das sieht man dem Ergebnis nicht an.
        ''' Nothing heisst abgebrochen, True: trotzdem ausgeben, False: es war nichts zu fragen.</summary>
        Public Async Function AskUnreadableRecipesAsync(paths As IEnumerable(Of String)) As Task(Of Boolean?)
            Dim distinctPaths = paths.Distinct(PathIdentity.Comparer).ToList()
            Dim affected = Await Task.Run(Function() distinctPaths.Where(Function(p) RawSidecarService.HasUnreadableRecipe(p)).ToList())
            If affected.Count = 0 Then Return False
            Dim newerVersion = Await Task.Run(Function() affected.Where(Function(p) RawSidecarService.IsFromNewerVersion(p)).ToList())
            Dim broken = affected.Except(newerVersion).ToList()
            Dim parts As New List(Of String)()
            If broken.Count > 0 Then
                parts.Add(String.Format(LocalizationService.T("Bei {0} Bild(ern) lässt sich die gespeicherte Bearbeitung nicht lesen. Sie kommen ohne ihre Bearbeitung heraus:"), broken.Count))
                parts.AddRange(broken.Take(10).Select(Function(p) IO.Path.GetFileName(p)))
            End If
            If newerVersion.Count > 0 Then
                parts.Add(String.Format(LocalizationService.T("Bei {0} Bild(ern) stammt die gespeicherte Bearbeitung aus einer neueren Version von FerrumPix. Sie kommen ohne ihre Bearbeitung heraus:"), newerVersion.Count))
                parts.AddRange(newerVersion.Take(10).Select(Function(p) IO.Path.GetFileName(p)))
            End If
            If Await ShowConfirmAsync(LocalizationService.T("Bearbeitung nicht lesbar"), String.Join(ControlChars.Lf, parts),
                                      LocalizationService.T("Trotzdem fortfahren"), LocalizationService.T("Abbrechen")) Then Return True
            Return Nothing
        End Function

        ''' <summary>Nennt die Bilder, die in einem Ausdruck oder einer Collage fehlen, weil sich ihre
        ''' Bearbeitung erst nach der Rueckfrage nicht mehr lesen liess.</summary>
        Friend Sub ReportUnreadableOutput(sources As IReadOnlyCollection(Of String))
            If sources Is Nothing OrElse sources.Count = 0 Then Return
            ReportFileWarning(String.Join(ControlChars.Lf,
                {String.Format(LocalizationService.T("{0} Datei(en) ausgelassen: die Begleitdatei ließ sich nicht lesen und bleibt unverändert."), sources.Count)}.
                Concat(sources.Take(10).Select(Function(p) IO.Path.GetFileName(p)))))
        End Sub

        ''' <summary>Nennt die Bilder, denen in einem Ausdruck oder einer Collage gespeicherte Schritte
        ''' fehlen.</summary>
        Friend Sub ReportIncompleteOutput(sources As IEnumerable(Of String))
            Dim affected = sources.Distinct(PathIdentity.Comparer).ToList()
            If affected.Count = 0 Then Return
            Dim lines As New List(Of String) From {
                String.Format(LocalizationService.T("Bei {0} Bild(ern) fehlen im Ergebnis gespeicherte Schritte wie Objektentfernung oder Retusche:"), affected.Count)}
            lines.AddRange(affected.Take(10).Select(Function(p) IO.Path.GetFileName(p)))
            ReportFileWarning(WithOpenProjectHint(String.Join(ControlChars.Lf, lines), affected))
        End Sub

        ''' <summary>Haengt an eine Meldung ueber fehlende Schritte, was bei einem Projekt hilft: mit
        ''' Arbeitsbild zieht nur der Editor Offenes nach.</summary>
        Friend Shared Function WithOpenProjectHint(message As String, sources As IEnumerable(Of String)) As String
            If Not sources.Any(Function(p) FpxService.IsFpx(p)) Then Return message
            Return message & ControlChars.Lf &
                LocalizationService.T("Projekte (.fpx) im Editor öffnen, die offenen Schritte anwenden und speichern. Danach sind sie im Bild.")
        End Function

        Public Async Function ShowConfirmAsync(titleText As String, messageText As String, Optional confirmText As String = "OK", Optional cancelText As String = "Abbrechen") As Task(Of Boolean) Implements IViewerHost.ShowConfirmAsync, IEditorHost.ShowConfirmAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message, titleText, messageText, "",
                                               LocalizationService.T(confirmText), LocalizationService.T(cancelText))
            Return result IsNot Nothing
        End Function

        ''' <summary>Der Dialog, den das zugestimmte Schließen unbeantwortet ließ.</summary>
        Private _abandonedDialog As TaskCompletionSource(Of String)

        ''' <summary>Die laufenden Rückfragen vor dem Schließen, sonst Nothing. Das Ergebnis ist ihre Antwort;
        ''' nach einem Ja bleibt es stehen, denn das Fenster geht zu. Scheitert das Schließen danach, leert
        ''' es <see cref="NoteCloseFailed"/>.</summary>
        Private _closeQuestions As TaskCompletionSource(Of Boolean)

        ''' <summary>Trägt der Ablauf, der die Rückfragen stellt, auch über Await und den Arbeitsfaden hinweg.
        ''' Daran erkennt <see cref="MayShowDialogAsync"/> seine Dialoge; ein Lauf dahinter hat den Wert nicht.</summary>
        Private Shared ReadOnly _askingFlow As New AsyncLocal(Of TaskCompletionSource(Of Boolean))()

        Private Function WaitsForCloseQuestions() As Boolean
            Return _closeQuestions IsNot Nothing AndAlso _askingFlow.Value IsNot _closeQuestions
        End Function

        ''' <summary>Ein Lauf, der im Hintergrund weiterarbeitet, stellt keinen Dialog vor die Rückfragen beim
        ''' Schließen: ein RETURN für "Jetzt beenden" beantwortete sonst dessen "Überschreiben". Er wartet
        ''' hier, bis sie beantwortet sind und kein anderer Dialog mehr offen ist. False heißt, das Fenster
        ''' schließt; der Dialog gilt dann als abgebrochen.
        '''
        ''' <see cref="ShowDialogAsync"/> fragt selbst. Vorher fragen muss nur, wer für seinen Dialog schon
        ''' etwas setzt, das der Dialog davor auch benutzt.</summary>
        Private Async Function MayShowDialogAsync() As Task(Of Boolean)
            If Not WaitsForCloseQuestions() Then Return True
            Do
                If WaitsForCloseQuestions() Then
                    If Await _closeQuestions.Task Then Return False
                ElseIf _dialogCompletion IsNot Nothing Then
                    Await _dialogCompletion.Task
                Else
                    Return True
                End If
            Loop
        End Function

        ''' <summary>Stellt die Rückfragen vor dem Schließen. Dialoge aus laufenden Arbeiten warten so lange
        ''' (<see cref="MayShowDialogAsync"/>). Ein Dialog, der schon offen ist und auf seine Antwort wartet
        ''' (der Dateikonflikt eines Stapels), wird mit <paramref name="setAsideOpenDialog"/> beiseitegelegt
        ''' und steht nach einem Nein wieder da, wie er war; sonst beantwortet ihn die erste Frage mit
        ''' Abbrechen.</summary>
        ''' <param name="questions">Die Rückfragen; True heißt zugestimmt, dann bleibt der Dialog weg
        ''' (<see cref="FinishMovesBeforeClosingAsync"/>).</param>
        Friend Async Function AskOverOpenDialogAsync(questions As Func(Of Task(Of Boolean)),
                                                     Optional setAsideOpenDialog As Boolean = True) As Task(Of Boolean)
            Dim asking = New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
            _closeQuestions = asking
            _askingFlow.Value = asking
            Dim agreed = False
            Try
                agreed = If(setAsideOpenDialog, Await AskWithDialogSetAsideAsync(questions), Await questions())
            Finally
                If Not agreed Then
                    _closeQuestions = Nothing
                    asking.TrySetResult(False)
                End If
            End Try
            Return agreed
        End Function

        Private Async Function AskWithDialogSetAsideAsync(questions As Func(Of Task(Of Boolean))) As Task(Of Boolean)
            Dim waiting = _dialogCompletion
            If waiting Is Nothing Then Return Await questions()
            Dim kind = DialogKind, title = DialogTitle, icon = DialogIconSource, message = DialogMessage, input = DialogInputText
            Dim confirm = DialogConfirmText, cancel = DialogCancelText, secondary = DialogSecondaryText
            Dim needsFocus = _dialogConfirmNeedsFocus
            _dialogCompletion = Nothing
            Dim agreed = False
            Try
                agreed = Await questions()
            Finally
                If agreed Then
                    _abandonedDialog = waiting
                Else
                    If _dialogCompletion IsNot Nothing Then
                        ' Inzwischen kam ein anderer Dialog: dann gilt wie sonst, der ältere ist abgebrochen.
                        waiting.TrySetResult(Nothing)
                    Else
                        _dialogCompletion = waiting
                        _dialogConfirmNeedsFocus = needsFocus
                        DialogKind = kind
                        DialogTitle = title
                        DialogIconSource = icon
                        DialogMessage = message
                        DialogInputText = input
                        DialogConfirmText = confirm
                        DialogCancelText = cancel
                        DialogSecondaryText = secondary
                        RaiseDialogOpenState()
                    End If
                End If
            End Try
            Return agreed
        End Function

        ''' <summary>Muss das Schließen des Fensters nach einem laufenden Stapel oder Import oder
        ''' nach einem Verschieben fragen? Nicht, solange ein Modell geladen wird: dann öffnet sich kein Dialog, und das Fenster ließe sich nicht
        ''' schließen.</summary>
        Friend ReadOnly Property RunNeedsCloseQuestion As Boolean
            Get
                Return (IsImportRunning OrElse (Gallery IsNot Nothing AndAlso (Gallery.IsBatchRunning OrElse Gallery.IsMoveRunning))) AndAlso
                       Not _modalModelDownload
            End Get
        End Property

        ''' <summary>Fragt vor dem Schließen des Fensters nach einem laufenden Stapel oder Import und nach
        ''' einem Verschieben, bei mehreren zusammen einmal. True ohne solches oder wenn der Rest liegen
        ''' bleiben darf; angehalten wird erst nach allen Rückfragen (<see cref="FinishMovesBeforeClosingAsync"/>,
        ''' Stapel und Import durch das Beenden).</summary>
        Friend Async Function ConfirmAbandonRunAsync() As Task(Of Boolean)
            If Not RunNeedsCloseQuestion Then Return True
            Dim lines As New List(Of String)()
            If Gallery IsNot Nothing AndAlso Gallery.IsBatchRunning Then
                lines.Add(LocalizationService.T("Ein Stapel läuft noch. Wenn du FerrumPix jetzt beendest, bleiben die restlichen Bilder unbearbeitet."))
            End If
            If IsImportRunning Then
                lines.Add(LocalizationService.T("Ein Import läuft noch. Wenn du FerrumPix jetzt beendest, fehlen die restlichen Dateien am Ziel."))
                lines.Add(LocalizationService.T("Ein erneuter Import macht mit den übrigen Dateien weiter."))
            End If
            If Gallery IsNot Nothing AndAlso Gallery.IsMoveRunning Then
                lines.Add(LocalizationService.T("Es werden noch Dateien verschoben. Wenn du FerrumPix jetzt beendest, bleiben die restlichen, wo sie sind."))
                lines.Add(LocalizationService.T("Die laufende Datei wird noch fertig verschoben."))
            End If
            Return Await ShowConfirmAsync(LocalizationService.T("Schließen"), String.Join(vbLf & vbLf, lines),
                                          LocalizationService.T("Jetzt beenden"), LocalizationService.T("Weiterrechnen"))
        End Function

        ''' <summary>Nach der letzten Rückfrage und vor dem Schließen des Fensters: hält das Verschieben an und
        ''' wartet, bis die laufende Datei samt Rezept und Katalog am Ziel ist. Wartet der Lauf auf die
        ''' Antwort eines Dialogs, den <see cref="AskOverOpenDialogAsync"/> beiseitelegte, ist sie
        ''' Abbrechen.</summary>
        ''' <returns>False: das Laufwerk antwortet nicht, und der Nutzer beendet trotzdem.</returns>
        Friend Async Function FinishMovesBeforeClosingAsync() As Task(Of Boolean)
            Dim abandoned = _abandonedDialog
            _abandonedDialog = Nothing
            Try
                Dim moving = Gallery IsNot Nothing AndAlso Gallery.IsMoveRunning
                ' Erst anhalten, dann antworten: sonst begaenne der Lauf noch die naechste Datei.
                Dim ended = If(moving, Gallery.StopMovesAsync(), Task.CompletedTask)
                _closeQuestions?.TrySetResult(True)
                If Not moving Then Return True
                abandoned?.TrySetResult(Nothing)
                Return Await WaitOrQuitAnywayAsync(ended, Function() LocalizationService.T("Die laufende Datei wird noch fertig verschoben."))
            Catch
                abandoned?.TrySetResult(Nothing)
                NoteCloseFailed()
                Throw
            End Try
        End Function

        ''' <summary>Die Rückfrage vor einem Löschen und vor anderem ohne Rückweg (ein ungespeichertes
        ''' Ergebnis verwerfen, Personen, KI-Stichwörter, Katalogordner, Serveralben oder Benutzer
        ''' entfernen, eine Freigabe widerrufen). Ist es endgültig, bestätigt RETURN nur
        ''' auf dem angewählten Knopf (siehe <see cref="DialogConfirmNeedsFocus"/>); geht es in einen
        ''' Papierkorb, verhält sie sich wie <see cref="ShowConfirmAsync"/>.</summary>
        Public Async Function ShowDeleteConfirmAsync(titleText As String, messageText As String, permanent As Boolean, Optional confirmText As String = "OK", Optional cancelText As String = "Abbrechen") As Task(Of Boolean) Implements IViewerHost.ShowDeleteConfirmAsync
            If Not Await MayShowDialogAsync() Then Return False
            Dim answer = ShowConfirmAsync(titleText, messageText, confirmText, cancelText)
            ' Der Dialog steht schon, Tasten kommen aber erst nach diesem Schritt des Bedienfadens an.
            If permanent AndAlso Not answer.IsCompleted Then _dialogConfirmNeedsFocus = True
            Return Await answer
        End Function

        ''' <summary>Die Rückfrage vor dem Einfügen von Anpassungen in Dateien ohne Begleitdatei
        ''' (JPG, PNG, WebP): dort gehen sie in die Bildpunkte. Die Kopie steht vorn, weil sie nichts
        ''' kaputt machen kann; Überschreiben ist die zweite Wahl.</summary>
        Public Async Function ShowPastePixelTargetsAsync(fileCount As Integer) As Task(Of PastePixelTarget)
            Dim result = Await ShowDialogAsync(AppDialogKind.Message, LocalizationService.T("Anpassungen einfügen"),
                                               String.Format(LocalizationService.T("{0} JPG-, PNG- oder WebP-Datei(en) haben keine Begleitdatei, die Anpassungen gehen dort in die Bildpunkte. Als Kopie entsteht daneben eine neue Datei nach dem Namensmuster von Speichern unter, das Original bleibt. RAW- und PSD-Dateien bekommen die Anpassungen in ihre Begleitdatei."), fileCount),
                                               "",
                                               LocalizationService.T("Als Kopie speichern"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Überschreiben"))
            If result Is Nothing Then Return PastePixelTarget.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return PastePixelTarget.Overwrite
            Return PastePixelTarget.Copy
        End Function

        ''' <summary>Die Kopie steht vorn: ein doppeltes ENTER beim Uebernehmen bestaetigt den Dialog,
        ''' und das darf das Original nicht kosten.</summary>
        Public Async Function AskCropSaveTargetAsync(fileName As String) As Task(Of CropSaveTarget) Implements IViewerHost.AskCropSaveTargetAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message, LocalizationService.T("Zuschnitt speichern"),
                                               String.Format(LocalizationService.T("{0} wird beim Speichern in der Datei zugeschnitten, der Rest des Bildes ist danach weg. Als Kopie bleibt die Datei, wie sie ist, und der Ausschnitt kommt in eine neue Datei daneben."), fileName),
                                               "",
                                               LocalizationService.T("Als Kopie speichern"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Speichern"))
            If result Is Nothing Then Return CropSaveTarget.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return CropSaveTarget.Original
            Return CropSaveTarget.Copy
        End Function

        Public Enum PastePixelTarget
            Cancelled
            Copy
            Overwrite
        End Enum

        Public Async Function ShowSaveChangesAsync(titleText As String, messageText As String) As Task(Of SaveChangesDialogResult) Implements IEditorHost.ShowSaveChangesAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message, titleText, messageText, "",
                                               LocalizationService.T("Speichern"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Nicht speichern"))
            If result Is Nothing Then Return SaveChangesDialogResult.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return SaveChangesDialogResult.Discard
            Return SaveChangesDialogResult.Save
        End Function

        Public Async Function ShowApplyOrDiscardAsync(titleText As String, messageText As String) As Task(Of SaveChangesDialogResult) Implements IEditorHost.ShowApplyOrDiscardAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message, titleText, messageText, "",
                                               LocalizationService.T("Anwenden"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Verwerfen"))
            If result Is Nothing Then Return SaveChangesDialogResult.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return SaveChangesDialogResult.Discard
            Return SaveChangesDialogResult.Save
        End Function

        ''' <summary>Die Frage, wenn die Bearbeitung nicht in die Begleitdatei passt. Das Projekt steht
        ''' vorn: es macht nichts kaputt, haelt alles bearbeitbar und liegt neben dem Bild, wo man es
        ''' wiederfindet. "Doch in die Datei schreiben" gibt es hier bewusst nicht: wer das will,
        ''' schaltet "neben dem Bild speichern" aus.</summary>
        Public Async Function ShowRecipeDoesNotFitAsync(fileName As String) As Task(Of RecipeDoesNotFitChoice) Implements IEditorHost.ShowRecipeDoesNotFitAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message,
                                               LocalizationService.T("Bearbeitung passt nicht in die Begleitdatei"),
                                               String.Format(LocalizationService.T("Pinsel, Retusche, Stempel, gerasterte Ebenen, Verzerren und Objekte lassen sich nicht in der Begleitdatei neben {0} festhalten. Als Projekt (.fpx) neben dem Bild bleibt alles bearbeitbar und das Original unverändert. Speichern unter schreibt eine neue Datei."), fileName),
                                               "",
                                               LocalizationService.T("Als Projekt speichern"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Speichern unter"))
            If result Is Nothing Then Return RecipeDoesNotFitChoice.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return RecipeDoesNotFitChoice.SaveAs
            Return RecipeDoesNotFitChoice.ProjectBeside
        End Function

        ''' <summary>Die Frage beim Oeffnen einer Affinity-Datei, von der nicht alles ankommt. Die Ebenen
        ''' stehen vorn: nur sie haben die volle Groesse des Dokuments.</summary>
        Public Async Function ShowAffinityOpenAsync(message As String) As Task(Of AffinityOpenChoice) Implements IEditorHost.ShowAffinityOpenAsync
            Dim result = Await ShowDialogAsync(AppDialogKind.Message,
                                               LocalizationService.T("Nicht alles lässt sich als Ebene übernehmen"),
                                               message, "",
                                               LocalizationService.T("Mit Ebenen öffnen"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Nur Vorschau"))
            If result Is Nothing Then Return AffinityOpenChoice.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return AffinityOpenChoice.PreviewOnly
            Return AffinityOpenChoice.WithLayers
        End Function

        ''' <summary>Die Frage, wenn "Speichern" ueber die geoeffnete Datei ginge, ein anderes
        ''' Programm sie aber seit dem Oeffnen geaendert oder geloescht hat. Speichern unter steht
        ''' vorn: es macht nichts kaputt. Ueberschreiben ist die zweite Wahl, wie beim Einfuegen von
        ''' Anpassungen in Bildpunkte (ShowPastePixelTargetsAsync).</summary>
        Public Async Function ShowSourceChangedOnDiskAsync(fileName As String,
                                                           Optional recipeBeside As Boolean = False) As Task(Of SourceChangedChoice) Implements IEditorHost.ShowSourceChangedOnDiskAsync
            ' Geht Speichern ins Rezept neben der Datei, ersetzt Ueberschreiben nicht die Datei,
            ' sondern legt das Rezept neben die neue Fassung; der Text sagt das.
            Dim message = If(recipeBeside,
                             String.Format(LocalizationService.T("{0} wurde seit dem Öffnen außerhalb des Editors geändert oder gelöscht. Überschreiben legt deine Bearbeitung trotzdem als Rezept neben die Datei, wie sie jetzt ist. Speichern unter schreibt eine neue Datei mit deiner Bearbeitung."), fileName),
                             String.Format(LocalizationService.T("{0} wurde seit dem Öffnen außerhalb des Editors geändert oder gelöscht. Überschreiben ersetzt diese Fassung durch deine Bearbeitung. Speichern unter schreibt eine neue Datei und lässt sie, wie sie ist."), fileName))
            Dim result = Await ShowDialogAsync(AppDialogKind.Message,
                                               LocalizationService.T("Datei wurde inzwischen geändert"),
                                               message,
                                               "",
                                               LocalizationService.T("Speichern unter"), LocalizationService.T("Abbrechen"),
                                               LocalizationService.T("Überschreiben"))
            If result Is Nothing Then Return SourceChangedChoice.Cancelled
            If String.Equals(result, "Secondary", StringComparison.Ordinal) Then Return SourceChangedChoice.Overwrite
            Return SourceChangedChoice.SaveAs
        End Function

        Public Function ShowInputAsync(kind As AppDialogKind, titleText As String, messageText As String, initialText As String, Optional confirmText As String = "OK", Optional cancelText As String = "Abbrechen") As Task(Of String)
            Return ShowDialogAsync(kind, titleText, messageText, initialText,
                                   LocalizationService.T(confirmText), LocalizationService.T(cancelText))
        End Function

        ' ---------------------------------------------------------------- Titel und Beschreibung

        Private ReadOnly _dialogDescriptionValues As New Dictionary(Of ImageDescriptionField, String)()
        Private ReadOnly _dialogDescriptionInitial As New Dictionary(Of ImageDescriptionField, String)()
        Private ReadOnly _dialogDescriptionMixed As New HashSet(Of ImageDescriptionField)()

        Public ReadOnly Property DialogShowsImageDescription As Boolean
            Get
                Return _dialogKind = AppDialogKind.ImageDescription
            End Get
        End Property

        Public Property DialogDescriptionTitle As String
            Get
                Return GetDialogDescriptionValue(ImageDescriptionField.Title)
            End Get
            Set(value As String)
                SetDialogDescriptionValue(ImageDescriptionField.Title, value, NameOf(DialogDescriptionTitle))
            End Set
        End Property

        Public Property DialogDescriptionHeadline As String
            Get
                Return GetDialogDescriptionValue(ImageDescriptionField.Headline)
            End Get
            Set(value As String)
                SetDialogDescriptionValue(ImageDescriptionField.Headline, value, NameOf(DialogDescriptionHeadline))
            End Set
        End Property

        Public Property DialogDescriptionText As String
            Get
                Return GetDialogDescriptionValue(ImageDescriptionField.Description)
            End Get
            Set(value As String)
                SetDialogDescriptionValue(ImageDescriptionField.Description, value, NameOf(DialogDescriptionText))
            End Set
        End Property

        Public Property DialogDescriptionCreator As String
            Get
                Return GetDialogDescriptionValue(ImageDescriptionField.Creator)
            End Get
            Set(value As String)
                SetDialogDescriptionValue(ImageDescriptionField.Creator, value, NameOf(DialogDescriptionCreator))
            End Set
        End Property

        Public Property DialogDescriptionCredit As String
            Get
                Return GetDialogDescriptionValue(ImageDescriptionField.Credit)
            End Get
            Set(value As String)
                SetDialogDescriptionValue(ImageDescriptionField.Credit, value, NameOf(DialogDescriptionCredit))
            End Set
        End Property

        ' Der Platzhalter sagt bei einer Auswahl, dass die Bilder hier verschiedene Werte tragen.
        ' Ein leeres Feld hiesse sonst "steht nichts drin", und das stimmt dann nicht.
        Public ReadOnly Property DialogDescriptionTitleHint As String
            Get
                Return DialogDescriptionHint(ImageDescriptionField.Title)
            End Get
        End Property

        Public ReadOnly Property DialogDescriptionHeadlineHint As String
            Get
                Return DialogDescriptionHint(ImageDescriptionField.Headline)
            End Get
        End Property

        Public ReadOnly Property DialogDescriptionTextHint As String
            Get
                Return DialogDescriptionHint(ImageDescriptionField.Description)
            End Get
        End Property

        Public ReadOnly Property DialogDescriptionCreatorHint As String
            Get
                Return DialogDescriptionHint(ImageDescriptionField.Creator)
            End Get
        End Property

        Public ReadOnly Property DialogDescriptionCreditHint As String
            Get
                Return DialogDescriptionHint(ImageDescriptionField.Credit)
            End Get
        End Property

        Private Function GetDialogDescriptionValue(field As ImageDescriptionField) As String
            Dim value As String = Nothing
            Return If(_dialogDescriptionValues.TryGetValue(field, value), value, "")
        End Function

        Private Sub SetDialogDescriptionValue(field As ImageDescriptionField, value As String, propertyName As String)
            If String.Equals(GetDialogDescriptionValue(field), If(value, ""), StringComparison.Ordinal) Then Return
            _dialogDescriptionValues(field) = If(value, "")
            Me.RaisePropertyChanged(propertyName)
        End Sub

        Private Function DialogDescriptionHint(field As ImageDescriptionField) As String
            Return If(_dialogDescriptionMixed.Contains(field), LocalizationService.T("Verschiedene Werte"), "")
        End Function

        ''' <summary>Der Dialog "Titel und Beschreibung". Die Felder stehen beim Oeffnen so da, wie sie
        ''' gelten: bei einem Bild seine Werte, bei mehreren der gemeinsame Wert, wo alle denselben
        ''' tragen, sonst leer mit dem Hinweis "Verschiedene Werte".
        '''
        ''' Zurueck kommt NUR, was sich gegenueber diesem Stand geaendert hat. Ein Feld mit
        ''' verschiedenen Werten, das man nicht anfasst, bleibt deshalb an jedem Bild, wie es war,
        ''' und ein geleertes Feld, das vorher einen gemeinsamen Wert trug, wird entfernt. Nothing
        ''' heisst abgebrochen; eine leere Liste heisst bestaetigt ohne Aenderung.</summary>
        Public Async Function ShowImageDescriptionAsync(common As ImageDescription,
                                                        mixed As IEnumerable(Of ImageDescriptionField),
                                                        imageCount As Integer) As Task(Of Dictionary(Of ImageDescriptionField, String))
            _dialogDescriptionValues.Clear()
            _dialogDescriptionInitial.Clear()
            _dialogDescriptionMixed.Clear()
            If mixed IsNot Nothing Then _dialogDescriptionMixed.UnionWith(mixed)
            For Each field In ImageDescription.AllFields
                Dim value = If(common, New ImageDescription()).GetValue(field)
                _dialogDescriptionValues(field) = value
                _dialogDescriptionInitial(field) = value
            Next
            For Each name In {NameOf(DialogDescriptionTitle), NameOf(DialogDescriptionHeadline), NameOf(DialogDescriptionText),
                              NameOf(DialogDescriptionCreator), NameOf(DialogDescriptionCredit),
                              NameOf(DialogDescriptionTitleHint), NameOf(DialogDescriptionHeadlineHint),
                              NameOf(DialogDescriptionTextHint), NameOf(DialogDescriptionCreatorHint),
                              NameOf(DialogDescriptionCreditHint)}
                Me.RaisePropertyChanged(name)
            Next

            Dim message = If(imageCount > 1,
                             String.Format(LocalizationService.T("Gilt für {0} Bilder. Ein Feld mit verschiedenen Werten bleibt unverändert, solange es leer bleibt. Mehrere Urheber werden mit Semikolon getrennt."), imageCount),
                             LocalizationService.T("JPEG, PNG und WebP bekommen die Angaben in die Datei, alle anderen Formate in eine XMP-Beistelldatei. Mehrere Urheber werden mit Semikolon getrennt."))
            Dim confirmed = Await ShowDialogAsync(AppDialogKind.ImageDescription, "Titel und Beschreibung", message,
                                                  "", "Speichern", "Abbrechen")
            If confirmed Is Nothing Then Return Nothing

            Dim changes As New Dictionary(Of ImageDescriptionField, String)()
            For Each field In ImageDescription.AllFields
                Dim before = ImageDescriptionService.NormalizeValue(field, _dialogDescriptionInitial(field))
                Dim after = ImageDescriptionService.NormalizeValue(field, GetDialogDescriptionValue(field))
                If String.Equals(before, after, StringComparison.Ordinal) Then Continue For
                changes(field) = after
            Next
            Return changes
        End Function

        ' ---------------------------------------------------------------- Metadaten entfernen

        Private _dialogRemoveMetadataScope As RemoveMetadataScope = RemoveMetadataScope.File

        Public ReadOnly Property DialogShowsRemoveMetadata As Boolean
            Get
                Return _dialogKind = AppDialogKind.RemoveMetadata
            End Get
        End Property

        ' Drei Haken, jeder fuer sich: Datei, Beistelldatei und Katalog sind drei Orte, und wer nur
        ' den Katalog leeren will, soll dafuer nicht die Datei neu schreiben muessen.
        Public Property DialogRemoveMetadataFile As Boolean
            Get
                Return (_dialogRemoveMetadataScope And RemoveMetadataScope.File) <> 0
            End Get
            Set(value As Boolean)
                SetDialogRemoveMetadataFlag(RemoveMetadataScope.File, value)
            End Set
        End Property

        Public Property DialogRemoveMetadataSidecar As Boolean
            Get
                Return (_dialogRemoveMetadataScope And RemoveMetadataScope.Sidecar) <> 0
            End Get
            Set(value As Boolean)
                SetDialogRemoveMetadataFlag(RemoveMetadataScope.Sidecar, value)
            End Set
        End Property

        Public Property DialogRemoveMetadataCatalog As Boolean
            Get
                Return (_dialogRemoveMetadataScope And RemoveMetadataScope.Catalog) <> 0
            End Get
            Set(value As Boolean)
                SetDialogRemoveMetadataFlag(RemoveMetadataScope.Catalog, value)
            End Set
        End Property

        ' Welche Angaben. "Alles" schliesst die einzelnen ein; solange es angehakt ist, sind die
        ' einzelnen Haken gesperrt, damit nicht zwei Antworten auf dieselbe Frage dastehen.
        Private _dialogRemoveWhat As MetadataRemovalFields = MetadataRemovalFields.Everything

        Public Property DialogRemoveEverything As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Everything)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Everything, value)
            End Set
        End Property

        Public ReadOnly Property DialogRemoveSelective As Boolean
            Get
                Return Not HasRemoveWhat(MetadataRemovalFields.Everything)
            End Get
        End Property

        Public Property DialogRemoveRating As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Rating)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Rating, value)
            End Set
        End Property

        Public Property DialogRemoveColorLabel As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.ColorLabel)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.ColorLabel, value)
            End Set
        End Property

        Public Property DialogRemovePickState As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.PickState)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.PickState, value)
            End Set
        End Property

        Public Property DialogRemoveKeywords As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Keywords)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Keywords, value)
            End Set
        End Property

        Public Property DialogRemoveDescription As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Description)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Description, value)
            End Set
        End Property

        Public Property DialogRemoveCopyright As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Copyright)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Copyright, value)
            End Set
        End Property

        Public Property DialogRemovePlace As Boolean
            Get
                Return HasRemoveWhat(MetadataRemovalFields.Place)
            End Get
            Set(value As Boolean)
                SetRemoveWhat(MetadataRemovalFields.Place, value)
            End Set
        End Property

        Private Function HasRemoveWhat(flag As MetadataRemovalFields) As Boolean
            Return (_dialogRemoveWhat And flag) <> 0
        End Function

        Private Sub SetRemoveWhat(flag As MetadataRemovalFields, value As Boolean)
            Dim what = If(value, _dialogRemoveWhat Or flag, _dialogRemoveWhat And Not flag)
            If what = _dialogRemoveWhat Then Return
            _dialogRemoveWhat = what
            RaiseRemoveWhat()
        End Sub

        Private Sub RaiseRemoveWhat()
            For Each name In {NameOf(DialogRemoveEverything), NameOf(DialogRemoveSelective), NameOf(DialogRemoveRating),
                              NameOf(DialogRemoveColorLabel), NameOf(DialogRemovePickState), NameOf(DialogRemoveKeywords),
                              NameOf(DialogRemoveDescription), NameOf(DialogRemoveCopyright), NameOf(DialogRemovePlace),
                              NameOf(IsDialogPrimaryEnabled)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        ''' <summary>Was beim Bestaetigen wirklich gilt: "Alles", sonst die einzelnen Haken.</summary>
        Private ReadOnly Property EffectiveRemoveWhat As MetadataRemovalFields
            Get
                If HasRemoveWhat(MetadataRemovalFields.Everything) Then Return MetadataRemovalFields.Everything
                Return _dialogRemoveWhat
            End Get
        End Property

        Private _dialogRemoveFileAvailable As Boolean = True
        Private _dialogRemovePartialFiles As Boolean

        ''' <summary>Laesst sich wenigstens eine der Dateien selbst bereinigen (JPEG, PNG, WebP)?</summary>
        Public ReadOnly Property DialogRemoveMetadataFileAvailable As Boolean
            Get
                Return _dialogRemoveFileAvailable
            End Get
        End Property

        ''' <summary>Der Hinweis, dass RAW und andere Formate nur ueber Beistelldatei und Katalog
        ''' gehen: wenn keine oder nur ein Teil der Dateien selbst bereinigt werden kann.</summary>
        Public ReadOnly Property DialogRemoveMetadataShowsFormatHint As Boolean
            Get
                Return Not _dialogRemoveFileAvailable OrElse _dialogRemovePartialFiles
            End Get
        End Property

        Private Sub SetDialogRemoveMetadataFlag(flag As RemoveMetadataScope, value As Boolean)
            Dim scope = If(value, _dialogRemoveMetadataScope Or flag, _dialogRemoveMetadataScope And Not flag)
            SetDialogRemoveMetadataScope(scope)
        End Sub

        Private Sub SetDialogRemoveMetadataScope(scope As RemoveMetadataScope)
            If _dialogRemoveMetadataScope = scope Then Return
            _dialogRemoveMetadataScope = scope
            Me.RaisePropertyChanged(NameOf(DialogRemoveMetadataFile))
            Me.RaisePropertyChanged(NameOf(DialogRemoveMetadataSidecar))
            Me.RaisePropertyChanged(NameOf(DialogRemoveMetadataCatalog))
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        ''' <summary>Die Rueckfrage zu "Metadaten entfernen": WELCHE Angaben (alles oder einzelne)
        ''' und WO (Datei, Beistelldatei, Katalog), je fuer sich. Vorgabe ist "alles, nur in der
        ''' Datei" wie bisher; Beistelldatei und Katalog loeschen Arbeit, die sich nicht
        ''' wiederherstellen laesst, und muessen bewusst angehakt werden. Ohne Haken in einer der
        ''' beiden Gruppen bleibt der Knopf gesperrt. Nothing heisst abgebrochen.</summary>
        Public Async Function ShowRemoveMetadataAsync(fileCount As Integer, Optional writableCount As Integer = -1) As Task(Of RemoveMetadataDialogResult)
            ' Die Bilddatei laesst sich nur bei JPEG, PNG und WebP bereinigen. Ist keine davon
            ' dabei (etwa nur RAWs), ist der Haken gesperrt und die Vorgabe die Beistelldatei.
            If writableCount < 0 Then writableCount = fileCount
            _dialogRemoveFileAvailable = writableCount > 0
            _dialogRemovePartialFiles = writableCount > 0 AndAlso writableCount < fileCount
            Me.RaisePropertyChanged(NameOf(DialogRemoveMetadataFileAvailable))
            Me.RaisePropertyChanged(NameOf(DialogRemoveMetadataShowsFormatHint))
            SetDialogRemoveMetadataScope(If(_dialogRemoveFileAvailable, RemoveMetadataScope.File, RemoveMetadataScope.Sidecar))
            _dialogRemoveWhat = MetadataRemovalFields.Everything
            RaiseRemoveWhat()
            Dim message = String.Format(
                LocalizationService.T("Welche Metadaten von {0} Bild(ern) sollen wo entfernt werden? Das lässt sich nicht rückgängig machen."),
                fileCount)
            Dim confirmed = Await ShowDialogAsync(AppDialogKind.RemoveMetadata, "Metadaten entfernen", message,
                                                  "", "Entfernen", "Abbrechen")
            If confirmed Is Nothing OrElse _dialogRemoveMetadataScope = RemoveMetadataScope.None OrElse
               EffectiveRemoveWhat = MetadataRemovalFields.None Then Return Nothing
            Return New RemoveMetadataDialogResult With {.Where = _dialogRemoveMetadataScope, .What = EffectiveRemoveWhat}
        End Function

        ' ---------------------------------------------------------------- Metadaten vergleichen

        Private _dialogMetadataCompare As MetadataCompareViewModel

        Public ReadOnly Property DialogShowsCompareMetadata As Boolean
            Get
                Return _dialogKind = AppDialogKind.CompareMetadata
            End Get
        End Property

        ''' <summary>Der Inhalt des Vergleichs; eigener Datenkontext der Ansicht.</summary>
        Public Property DialogMetadataCompare As MetadataCompareViewModel
            Get
                Return _dialogMetadataCompare
            End Get
            Private Set(value As MetadataCompareViewModel)
                Me.RaiseAndSetIfChanged(_dialogMetadataCompare, value)
            End Set
        End Property

        ''' <summary>Zeigt den Vergleich. True heisst: mit "Anwenden" bestaetigt; was dann zu
        ''' schreiben ist, sagt compare.BuildChanges(). Der Vergleich bleibt danach nicht stehen,
        ''' damit er nicht ueber den naechsten Dialog hinweg Speicher haelt.</summary>
        Public Async Function ShowMetadataCompareAsync(compare As MetadataCompareViewModel) As Task(Of Boolean)
            If compare Is Nothing Then Return False
            compare.BuildRows()
            DialogMetadataCompare = compare
            Try
                Dim confirmed = Await ShowDialogAsync(AppDialogKind.CompareMetadata, "Metadaten vergleichen",
                                                      "", "", "Anwenden", "Abbrechen")
                Return confirmed IsNot Nothing
            Finally
                DialogMetadataCompare = Nothing
            End Try
        End Function

        ' ---------------------------------------------------------------- Anpassung speichern

        Private _dialogAdjustmentPresetSave As AdjustmentPresetSaveDialogViewModel

        Public ReadOnly Property DialogShowsAdjustmentPresetSave As Boolean
            Get
                Return _dialogKind = AppDialogKind.AdjustmentPresetSave
            End Get
        End Property

        ''' <summary>Der Inhalt von "Anpassung speichern"; eigener Datenkontext der Ansicht.</summary>
        Public Property DialogAdjustmentPresetSave As AdjustmentPresetSaveDialogViewModel
            Get
                Return _dialogAdjustmentPresetSave
            End Get
            Private Set(value As AdjustmentPresetSaveDialogViewModel)
                Me.RaiseAndSetIfChanged(_dialogAdjustmentPresetSave, value)
            End Set
        End Property

        ''' <summary>Zeigt "Anpassung speichern" mit Name und Auswahl der Regler. True heisst
        ''' bestaetigt; Name und Auswahl stehen dann in <paramref name="dialog"/>. Der Knopf haengt
        ''' an dessen CanConfirm, deshalb hoert der Rahmen solange auf seine Aenderungen.</summary>
        Public Async Function ShowAdjustmentPresetSaveAsync(dialog As AdjustmentPresetSaveDialogViewModel) As Task(Of Boolean) Implements IEditorHost.ShowAdjustmentPresetSaveAsync
            If dialog Is Nothing Then Return False
            Dim onChanged As System.ComponentModel.PropertyChangedEventHandler =
                Sub(sender, e)
                    If e.PropertyName = NameOf(AdjustmentPresetSaveDialogViewModel.CanConfirm) Then
                        Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
                    End If
                End Sub
            DialogAdjustmentPresetSave = dialog
            AddHandler dialog.PropertyChanged, onChanged
            Try
                Dim confirmed As String
                If dialog.IsPaste Then
                    confirmed = Await ShowDialogAsync(AppDialogKind.AdjustmentPresetSave, "Einfügen mit Auswahl",
                                                      "Eingefügt wird nur, was hier angehakt ist. Diese Regler ersetzen die des Bildes, alle anderen bleiben, wie sie sind.",
                                                      "", "Einfügen", "Abbrechen")
                Else
                    confirmed = Await ShowDialogAsync(AppDialogKind.AdjustmentPresetSave, "Anpassung speichern",
                                                      "Die Anpassung enthält nur, was hier angehakt ist. Beim Anwenden ersetzt sie genau diese Regler, alle anderen am Bild bleiben, wie sie sind.",
                                                      "", "Speichern", "Abbrechen")
                End If
                Return confirmed IsNot Nothing AndAlso dialog.CanConfirm
            Finally
                RemoveHandler dialog.PropertyChanged, onChanged
                DialogAdjustmentPresetSave = Nothing
            End Try
        End Function

        ' ---------------------------------------------------------------- Anpassungen verwalten

        Private _dialogAdjustmentPresetManager As AdjustmentPresetManagerViewModel

        Public ReadOnly Property DialogShowsAdjustmentPresetManager As Boolean
            Get
                Return _dialogKind = AppDialogKind.AdjustmentPresetManager
            End Get
        End Property

        ''' <summary>Der Inhalt von "Anpassungen verwalten"; eigener Datenkontext der Ansicht.</summary>
        Public Property DialogAdjustmentPresetManager As AdjustmentPresetManagerViewModel
            Get
                Return _dialogAdjustmentPresetManager
            End Get
            Private Set(value As AdjustmentPresetManagerViewModel)
                Me.RaiseAndSetIfChanged(_dialogAdjustmentPresetManager, value)
            End Set
        End Property

        ''' <summary>Zeigt "Anpassungen verwalten", bis es geschlossen wird. Das Fenster hat nur
        ''' "Schließen": jede Aktion darin wirkt sofort auf die Dateien, es gibt nichts zu
        ''' bestaetigen oder zu verwerfen. Der Inhalt kann das Fenster selbst schliessen
        ''' (AdjustmentPresetManagerViewModel.CloseRequested: der Weg zur Einstellung).</summary>
        Public Async Function ShowAdjustmentPresetManagerAsync(manager As AdjustmentPresetManagerViewModel) As Task Implements IEditorHost.ShowAdjustmentPresetManagerAsync
            If manager Is Nothing Then Return
            DialogAdjustmentPresetManager = manager
            Dim closeRequested As Action = Sub() CancelDialog()
            AddHandler manager.CloseRequested, closeRequested
            Try
                Await ShowDialogAsync(AppDialogKind.AdjustmentPresetManager, "Anpassungen verwalten",
                                      "Jede Anpassung ist eine Datei, jeder Ordner ein echter Ordner. Zum Weitergeben genügt es, Dateien oder einen Ordner zu kopieren.",
                                      "", "Schließen", "")
            Finally
                RemoveHandler manager.CloseRequested, closeRequested
                DialogAdjustmentPresetManager = Nothing
            End Try
        End Function

        ' ---------------------------------------------------------------- Wasserzeichen verwalten

        Private _dialogWatermarkManager As WatermarkManagerViewModel
        Private _dialogAreaWidth As Double = 1400

        Public ReadOnly Property DialogShowsWatermarkManager As Boolean
            Get
                Return _dialogKind = AppDialogKind.WatermarkManager
            End Get
        End Property

        ''' <summary>Der Inhalt von "Wasserzeichen verwalten"; eigener Datenkontext der Ansicht.</summary>
        Public Property DialogWatermarkManager As WatermarkManagerViewModel
            Get
                Return _dialogWatermarkManager
            End Get
            Private Set(value As WatermarkManagerViewModel)
                Me.RaiseAndSetIfChanged(_dialogWatermarkManager, value)
            End Set
        End Property

        ''' <summary>Wie breit das Fenster ist, in dem der Dialog steht (DialogOverlayView).</summary>
        Friend Sub NoteDialogAreaWidth(width As Double)
            If width <= 0 OrElse Math.Abs(width - _dialogAreaWidth) < 0.5 Then Return
            _dialogAreaWidth = width
            If DialogShowsWatermarkManager Then Me.RaisePropertyChanged(NameOf(DialogWidth))
        End Sub

        ''' <summary>Der Menueeintrag "Wasserzeichen verwalten". Arbeitet an keinem Bild und wechselt
        ''' die Ansicht nicht.</summary>
        Public Async Sub ShowWatermarkManager() Implements IViewerHost.ShowWatermarkManager, IEditorHost.ShowWatermarkManager
            Try
                Await ShowWatermarkManagerAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindow.WatermarkManager", ex)
            End Try
        End Sub

        ''' <summary>Zeigt das Fenster, bis es geschlossen wird. "Speichern" schreibt alle Aenderungen,
        ''' "Abbrechen" und ESC fragen nach, wenn es welche gibt
        ''' (<see cref="AskToSaveWatermarksAsync"/>). Danach kennt auch ein offener Editor den neuen Stand;
        ''' was auf einem Bild schon gesetzt ist, aendert sich nicht.</summary>
        Friend Async Function ShowWatermarkManagerAsync() As Task
            Dim manager As New WatermarkManagerViewModel()
            DialogWatermarkManager = manager
            Try
                Dim confirmed = Await ShowDialogAsync(AppDialogKind.WatermarkManager, "Wasserzeichen verwalten",
                                                      "Vorlagen für den Editor, zum Anwenden auf Bilder und für den Export.",
                                                      "", "Speichern", "Abbrechen")
                If confirmed IsNot Nothing AndAlso manager.Save() Then Editor?.ReloadWatermarkPresets()
            Finally
                manager.Release()
                If DialogWatermarkManager Is manager Then DialogWatermarkManager = Nothing
            End Try
        End Function

        ''' <summary>Die Rueckfrage vor dem Schliessen mit ungespeicherten Aenderungen. Das Fenster liegt
        ''' solange beiseite und steht danach wieder da, wie es war; bei "Abbrechen" bleibt es dabei.</summary>
        Private Async Function AskToSaveWatermarksAsync() As Task
            Dim manager = _dialogCompletion
            Dim choice = SaveChangesDialogResult.Cancelled
            Await AskWithDialogSetAsideAsync(
                Async Function()
                    choice = Await ShowSaveChangesAsync(LocalizationService.T("Änderungen speichern"),
                                                        LocalizationService.T("Es gibt ungespeicherte Änderungen. Möchtest du sie speichern?"))
                    Return False
                End Function)
            If _dialogCompletion IsNot manager Then Return
            If choice = SaveChangesDialogResult.Save Then
                ConfirmDialog()
            ElseIf choice = SaveChangesDialogResult.Discard Then
                CompleteDialog(Nothing)
            End If
        End Function

        Private Async Sub AskToSaveWatermarks()
            Try
                Await AskToSaveWatermarksAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindow.AskToSaveWatermarks", ex)
            End Try
        End Sub

        ' ---------------------------------------------------------------- Katalog und Dateien

        Private _dialogCatalogTransferToCatalog As Boolean
        Private _dialogCatalogRating As Boolean = True
        Private _dialogCatalogColorLabel As Boolean = True
        Private _dialogCatalogPickState As Boolean = True
        Private _dialogCatalogKeywords As Boolean = True
        Private _dialogCatalogMergeKeywords As Boolean = True

        Public ReadOnly Property DialogShowsCatalogTransfer As Boolean
            Get
                Return _dialogKind = AppDialogKind.CatalogTransfer
            End Get
        End Property

        ''' <summary>Die Wahl "ersetzen oder zusammenfuehren" gibt es nur in Richtung Katalog: in
        ''' die Datei geschrieben ist der Katalog die Quelle, und die Liste dort wird ersetzt.</summary>
        Public ReadOnly Property DialogCatalogTransferShowsKeywordMode As Boolean
            Get
                Return _dialogCatalogTransferToCatalog
            End Get
        End Property

        Public Property DialogCatalogRating As Boolean
            Get
                Return _dialogCatalogRating
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogCatalogRating, value)
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCatalogColorLabel As Boolean
            Get
                Return _dialogCatalogColorLabel
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogCatalogColorLabel, value)
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCatalogPickState As Boolean
            Get
                Return _dialogCatalogPickState
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogCatalogPickState, value)
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCatalogKeywords As Boolean
            Get
                Return _dialogCatalogKeywords
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogCatalogKeywords, value)
                Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
            End Set
        End Property

        Public Property DialogCatalogMergeKeywords As Boolean
            Get
                Return _dialogCatalogMergeKeywords
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_dialogCatalogMergeKeywords, value)
                Me.RaisePropertyChanged(NameOf(DialogCatalogReplaceKeywords))
            End Set
        End Property

        Public Property DialogCatalogReplaceKeywords As Boolean
            Get
                Return Not _dialogCatalogMergeKeywords
            End Get
            Set(value As Boolean)
                DialogCatalogMergeKeywords = Not value
            End Set
        End Property

        Private ReadOnly Property DialogCatalogFields As CatalogField
            Get
                Dim fields = CatalogField.None
                If _dialogCatalogRating Then fields = fields Or CatalogField.Rating
                If _dialogCatalogColorLabel Then fields = fields Or CatalogField.ColorLabel
                If _dialogCatalogPickState Then fields = fields Or CatalogField.PickState
                If _dialogCatalogKeywords Then fields = fields Or CatalogField.Keywords
                Return fields
            End Get
        End Property

        ''' <summary>"Metadaten in den Katalog uebernehmen" (<paramref name="toCatalog"/>) bzw.
        ''' "Katalogdaten in die Dateien schreiben": welche Angaben, und bei Stichwoertern in den
        ''' Katalog, ob ersetzt oder zusammengefuehrt wird. Die Haken bleiben zwischen zwei Aufrufen
        ''' stehen, die Vorgabe fuer Stichwoerter ist "zusammenfuehren", weil es nichts loescht.
        ''' Nothing heisst abgebrochen.</summary>
        Public Async Function ShowCatalogTransferAsync(toCatalog As Boolean, imageCount As Integer) As Task(Of CatalogTransferDialogResult)
            _dialogCatalogTransferToCatalog = toCatalog
            Me.RaisePropertyChanged(NameOf(DialogCatalogTransferShowsKeywordMode))
            Dim title = If(toCatalog, "Metadaten in den Katalog übernehmen", "Katalogdaten in die Dateien schreiben")
            Dim message = If(toCatalog,
                             String.Format(LocalizationService.T("Gilt für {0} Bilder. Die Werte aus Datei und Beistelldatei ersetzen die im Katalog."), imageCount),
                             String.Format(LocalizationService.T("Gilt für {0} Bilder. JPEG, PNG und WebP bekommen die Werte in die Datei, alle anderen Formate in eine XMP-Beistelldatei."), imageCount))
            Dim confirmed = Await ShowDialogAsync(AppDialogKind.CatalogTransfer, title, message, "",
                                                  If(toCatalog, "Anwenden", "Schreiben"), "Abbrechen")
            If confirmed Is Nothing OrElse DialogCatalogFields = CatalogField.None Then Return Nothing
            Return New CatalogTransferDialogResult With {
                .Fields = DialogCatalogFields,
                .MergeKeywords = toCatalog AndAlso _dialogCatalogMergeKeywords}
        End Function

        Public Async Function ShowCaptureDateAsync(initial As DateTime?) As Task(Of CaptureDateDialogResult)
            ' Die Vorgabe ist die Zeit des angeklickten Bildes - dann sieht man, was gilt, und
            ' korrigiert sie, statt sie neu zu tippen. Eine Zeit ausserhalb des sinnvollen Bereichs
            ' wird dabei NICHT uebernommen: DateTimeOffset kennt unterhalb des Jahres 1 nichts mehr
            ' und wirft in jeder Zeitzone oestlich von Greenwich schon bei DateTime.MinValue.
            Dim start = If(initial, DateTime.Now)
            If Not CaptureDateService.IsInRange(start) Then start = DateTime.Now
            DialogCaptureDate = New DateTimeOffset(start.Date)
            DialogCaptureTime = start.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            DialogCaptureIncrement = "0"
            Dim confirmed = Await ShowDialogAsync(AppDialogKind.CaptureDate, "Aufnahmedatum setzen",
                                                  "Setzt die Aufnahmezeit oder verschiebt eine vorhandene, etwa nach einer falsch gestellten Kamerauhr. Das Änderungsdatum bekommt denselben Wert.",
                                                  "", "Setzen", "Abbrechen")
            If confirmed Is Nothing Then Return Nothing

            ' Dass es hier noch scheitern KANN, ist nur die Absicherung: der Knopf war gesperrt,
            ' solange die Eingabe nicht taugte (IsDialogPrimaryEnabled). Nothing heisst fuer den
            ' Aufrufer damit eindeutig "abgebrochen" und nie "falsch getippt".
            If DialogCaptureUsesShift Then
                Dim offset = TryReadDialogCaptureOffset()
                If offset = TimeSpan.Zero Then Return Nothing
                Return New CaptureDateDialogResult With {.UsesShift = True, .Offset = offset}
            End If

            If Not DialogCaptureDate.HasValue Then Return Nothing
            Dim time As TimeSpan
            Dim increment As Integer
            If Not CaptureDateService.TryParseTime(DialogCaptureTime, time) OrElse
               Not Integer.TryParse(DialogCaptureIncrement, increment) Then Return Nothing
            Return New CaptureDateDialogResult With {
                .CapturedAt = DialogCaptureDate.Value.Date.Add(time),
                .IncrementSeconds = increment}
        End Function

        ''' <param name="currentFolder">Der Ordner, in dem die Galerie gerade steht - Vorgabe für den
        ''' Zielordner, wenn Kopien geschrieben werden (wie beim Stapel-Filter).</param>
        ''' <param name="singleImage">Genau EIN Bild. Dann tragen Breite und Höhe seine tatsächliche
        ''' Größe, nicht die zuletzt benutzten Werte: bei einem einzelnen Bild ist die aktuelle Größe
        ''' der Ausgangspunkt, den man ändern will. Bei einem Stapel gibt es die eine Größe nicht,
        ''' dort bleiben die zuletzt benutzten Werte richtig.</param>
        Public Async Function ShowBatchResizeAsync(Optional samplePath As String = Nothing, Optional currentFolder As String = "",
                                                   Optional allowOverwrite As Boolean = True,
                                                   Optional singleImage As Boolean = False,
                                                   Optional sourcesIncludeJpg As Boolean = False,
                                                   Optional deepSourceAvailable As Boolean = False) As Task(Of BatchResizeResult)
            SetDialogDeepSource(deepSourceAvailable)
            Dim settings = AppSettingsService.Load()
            _dialogBatchOverwriteAvailable = allowOverwrite
            _dialogBatchSourcesIncludeJpg = sourcesIncludeJpg
            _dialogBatchResizeWidthText = If(settings.LastBatchResizeWidth > 0, settings.LastBatchResizeWidth.ToString(CultureInfo.InvariantCulture), "")
            _dialogBatchResizeHeightText = If(settings.LastBatchResizeHeight > 0, settings.LastBatchResizeHeight.ToString(CultureInfo.InvariantCulture), "")
            _dialogBatchResizeLockAspect = settings.LastBatchResizeLockAspect
            _dialogBatchResizeNoUpscale = settings.LastBatchResizeNoUpscale
            _dialogBatchResizeLongEdge = settings.LastBatchResizeLongEdge
            _dialogBatchResizeRotateBox = settings.LastBatchResizeRotateBox
            If _dialogBatchResizeLongEdge Then _dialogBatchResizeLockAspect = True
            _dialogBatchResizeInterpolation = ParseResizeInterpolationMode(settings.LastBatchResizeInterpolation)
            _dialogBatchResizeScalePercent = settings.LastBatchResizeScalePercent
            _dialogBatchResizeManyImages = Not singleImage
            _dialogBatchResizeSourceWidth = 0
            _dialogBatchResizeSourceHeight = 0
            _dialogBatchResizeOverwrite = allowOverwrite AndAlso settings.BatchResizeOverwriteOriginals
            ResetDialogUpscaleModel()
            ResetDialogSaveAsMetaOptions()
            DialogTargetNamePattern = AppSettingsService.Load().LastTargetNamePattern
            FillDialogSaveAsNameChoices("", LocalizationService.T("Name der Quelle"), DialogTargetNamePattern)
            DialogSelectedFormat = NormalizeSaveAsFormat(DefaultSaveFormat())
            DialogJpgQuality = If(_dialogBatchResizeOverwrite, 95, DefaultJpgQuality())
            ResetDialogSaveAsTarget()
            InitDialogTargetFolder(currentFolder)

            If Not String.IsNullOrWhiteSpace(samplePath) AndAlso File.Exists(VariantKey.FileOf(samplePath)) Then
                Try
                    Dim size = GalleryViewModel.BatchResizeBaseSize(samplePath, denoises:=False)
                    _dialogBatchResizeSourceWidth = size.Width
                    _dialogBatchResizeSourceHeight = size.Height
                Catch
                End Try
            End If

            ' Einzelbild: die Felder zeigen seine tatsaechliche Groesse. Der gemerkte
            ' Prozentsatz wird dabei zurueckgesetzt - sonst rechnete er sofort wieder darueber
            ' hinweg, und der Nutzer saehe erneut nicht, wie gross das Bild ueberhaupt ist.
            If singleImage AndAlso _dialogBatchResizeSourceWidth > 0 AndAlso _dialogBatchResizeSourceHeight > 0 Then
                _dialogBatchResizeWidthText = _dialogBatchResizeSourceWidth.ToString(CultureInfo.InvariantCulture)
                _dialogBatchResizeHeightText = _dialogBatchResizeSourceHeight.ToString(CultureInfo.InvariantCulture)
                _dialogBatchResizeScalePercent = 0
            End If

            If _dialogBatchResizeScalePercent > 0 Then SetDialogBatchResizeTextsFromScale(_dialogBatchResizeScalePercent)
            If _dialogBatchResizeLongEdge Then CollapseBatchResizeToLongEdge()

            ' Kein Feld ist betreten: eine liegengebliebene Eingabe des letzten Dialogs haette die
            ' Kopplung stumm ausgeschaltet.
            _dialogBatchResizeEdgeEditing = False
            RaiseDialogBatchResizeProperties()

            Dim result = Await ShowDialogAsync(AppDialogKind.BatchResize,
                                               "Bildgröße ändern",
                                               "Lege Zielgröße und Neuberechnung für die ausgewählten Bilder fest.",
                                               "",
                                               "Anwenden",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing
            Dim width = ParseResizeDimension(_dialogBatchResizeWidthText)
            Dim height = ParseResizeDimension(_dialogBatchResizeHeightText)

            ' Bewusst NICHT die fehlende Kante aus dem Beispielbild ergaenzen: ein einzeln
            ' eingetragener Wert bedeutet bei gehaltenem Seitenverhaeltnis die LAENGSTE KANTE
            ' (ApplyResize entscheidet das pro Bild). Die Ergaenzung aus EINEM Beispielbild
            ' haette einem gemischten Stapel dessen Ausrichtung aufgezwungen.

            Dim upscaleModel = If(_dialogUpscaleModelKey, "")

            ' Ohne Zielgroesse gaebe es sonst nichts zu tun - MIT gewaehltem Modell aber schon.
            If upscaleModel.Length = 0 AndAlso
               _dialogBatchResizeScalePercent <= 0 AndAlso width <= 0 AndAlso height <= 0 Then Return Nothing

            ' GEMERKT wird, was in den Feldern STEHT, und zwar BEVOR das Modell sie beiseiteschiebt.
            ' Sonst kostet ein einziger Lauf mit Modell dem Benutzer seine zuletzt benutzten Masse:
            ' er findet den Dialog beim naechsten Mal leer vor, ohne je etwas geloescht zu haben.
            AppSettingsService.SaveLastBatchResizeSettings(width, height, _dialogBatchResizeScalePercent, _dialogBatchResizeLockAspect, _dialogBatchResizeInterpolation, _dialogBatchResizeNoUpscale,
                                                           _dialogBatchResizeLongEdge, _dialogBatchResizeRotateBox)
            If Not _dialogBatchResizeOverwrite Then PersistDialogTargetFolderIfLocal()
            PersistDialogTargetNamePattern()
            PersistDialogTakeOverOptions()

            ' Beim Hochskalieren bestimmt das Modell die Groesse allein: die Felder sind dann gar
            ' nicht zu sehen, und was in ihnen vom letzten Mal stehen geblieben ist, darf auch nicht
            ' wirken. Deshalb hier auf null - weggeblendet UND nicht angewandt. Genullt werden dabei
            ' nur die ORTLICHEN Werte dieses Laufs, nie die gemerkten Felder.
            Dim scalePercent = _dialogBatchResizeScalePercent
            If upscaleModel.Length > 0 Then
                width = 0
                height = 0
                scalePercent = 0
            End If

            Dim order = New BatchResizeResult With {
                .ApplyPendingBaked = _dialogApplyPendingBaked,
                .Width = width,
                .Height = height,
                .ScalePercent = scalePercent,
                .LockAspect = _dialogBatchResizeLockAspect,
                .RotateBox = _dialogBatchResizeRotateBox,
                .NoUpscale = _dialogBatchResizeNoUpscale,
                .Interpolation = _dialogBatchResizeInterpolation,
                .UpscaleModel = upscaleModel,
                .Overwrite = _dialogBatchResizeOverwrite,
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords,
                .NamePattern = If(_dialogTargetNamePattern, "").Trim(),
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright
            }
            ' ERST der Auftrag, DANN die Rueckfrage: waehrend des Downloads bleibt die Anwendung
            ' bedienbar, und ein anderer Dialog koennte dieselben Felder (Ziel, Format, Ueberschreiben)
            ' umstellen. Der Auftrag haelt, was bestaetigt wurde.
            If Not Await EnsureBatchModelsAsync(Nothing, upscaleModel, Nothing) Then Return Nothing
            Return order
        End Function

        Public Async Function ShowWatermarkPresetDialogAsync(Optional allowOverwrite As Boolean = True,
                                                             Optional currentFolder As String = "",
                                                             Optional sourcesIncludeJpg As Boolean = False,
                                                             Optional deepSourceAvailable As Boolean = False) As Task(Of WatermarkPresetDialogResult)
            SetDialogDeepSource(deepSourceAvailable)
            Dim settings = AppSettingsService.Load()
            SetDialogFormats(includeFpx:=False)
            _dialogWatermarkPresets.Clear()
            DialogWatermarkPresetNames.Clear()
            _dialogBatchOverwriteAvailable = allowOverwrite
            _dialogBatchWatermarkOverwrite = allowOverwrite AndAlso settings.BatchWatermarkOverwriteOriginals
            _dialogBatchSourcesIncludeJpg = sourcesIncludeJpg
            ResetDialogSaveAsMetaOptions()
            ' Das gemerkte Muster vorbelegen wie in den uebrigen Stapeln. Ohne diese Zeilen stand im
            ' Feld, was der vorige Dialog dort liess, und genau das wurde beim Bestaetigen gemerkt.
            DialogTargetNamePattern = settings.LastTargetNamePattern
            FillDialogSaveAsNameChoices("", LocalizationService.T("Name der Quelle"), DialogTargetNamePattern)
            DialogSelectedFormat = NormalizeSaveAsFormat(DefaultSaveFormat())
            DialogJpgQuality = If(_dialogBatchWatermarkOverwrite, 95, DefaultJpgQuality())
            ResetDialogSaveAsTarget()
            InitDialogTargetFolder(currentFolder)

            For Each preset In settings.WatermarkPresets
                _dialogWatermarkPresets.Add(preset)
                DialogWatermarkPresetNames.Add(preset.Name)
            Next

            If _dialogWatermarkPresets.Count = 0 Then
                ' Ohne Await: der Stapel endet hier, angewendet wird danach nichts von selbst.
                If Await ShowConfirmAsync(LocalizationService.T("Wasserzeichen anwenden"), LocalizationService.T("Es ist noch kein Wasserzeichen gespeichert."),
                                          "Wasserzeichen verwalten", "Schließen") Then ShowWatermarkManager()
                Return Nothing
            End If

            Dim lastName = AppSettingsService.NormalizePresetName(settings.LastWatermarkPresetName)
            Dim selectedPreset = _dialogWatermarkPresets.FirstOrDefault(Function(p) String.Equals(p.Name, lastName, StringComparison.OrdinalIgnoreCase))
            If selectedPreset Is Nothing Then selectedPreset = _dialogWatermarkPresets(0)
            DialogSelectedWatermarkPresetName = selectedPreset.Name
            LoadWatermarkPresetIntoDialogFields(selectedPreset)
            For Each name In {NameOf(DialogBatchWatermarkOverwrite), NameOf(DialogShowsSaveAsOptions),
                              NameOf(DialogShowsSaveAsMetaOptions), NameOf(DialogWidth),
                              NameOf(IsDialogJpgQualityVisible), NameOf(IsSaveAsImmichAvailable)}
                Me.RaisePropertyChanged(name)
            Next

            Dim result = Await ShowDialogAsync(AppDialogKind.WatermarkPreset,
                                               "Wasserzeichen anwenden",
                                               "Wähle ein gespeichertes Wasserzeichen für die ausgewählten Bilder aus.",
                                               "",
                                               "Anwenden",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing

            selectedPreset = _dialogWatermarkPresets.FirstOrDefault(Function(p) String.Equals(p.Name, DialogSelectedWatermarkPresetName, StringComparison.OrdinalIgnoreCase))
            If selectedPreset Is Nothing Then Return Nothing

            AppSettingsService.SaveLastWatermarkPresetName(selectedPreset.Name)
            If Not _dialogBatchWatermarkOverwrite Then PersistDialogTargetFolderIfLocal()
            PersistDialogTargetNamePattern()
            PersistDialogTakeOverOptions()
            Return New WatermarkPresetDialogResult With {
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright,
                .Preset = BuildWatermarkPresetForRun(selectedPreset),
                .Overwrite = _dialogBatchWatermarkOverwrite,
                .NamePattern = If(_dialogTargetNamePattern, "").Trim(),
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords
            }
        End Function

        Private Shared Function ParseResizeInterpolationMode(value As String) As ResizeInterpolationMode
            Select Case AppSettingsService.NormalizeResizeInterpolationModeName(value)
                Case "Nearest"
                    Return ResizeInterpolationMode.Nearest
                Case "Bicubic"
                    Return ResizeInterpolationMode.Bicubic
                Case Else
                    Return ResizeInterpolationMode.Bilinear
            End Select
        End Function

        ''' prefill: Ist eine bestehende Suchliste angegeben, wird der Dialog mit deren Parametern
        ''' vorbelegt (Bearbeiten-Modus) statt mit den Standardwerten (Neuanlage).
        ''' source: Bereich, aus dem "Neue Suche" aufgerufen wurde ("Local", "Immich", "Nextcloud").
        ''' Beim Bearbeiten bleibt die Quelle der gespeicherten Liste maßgeblich.
        Public Async Function ShowSearchDialogAsync(initialText As String,
                                                   Optional prefill As SearchListEntry = Nothing,
                                                   Optional source As String = "Local") As Task(Of SearchDialogResult)
            Dim isEdit = prefill IsNot Nothing
            _dialogSearchRatings.Clear()
            _dialogSearchPicks.Clear()
            If isEdit Then _dialogSearchPicks.UnionWith(If(prefill.PickStates, New List(Of Integer)()))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchPickKeep))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchPickReject))
            Dim wantedLabels = If(isEdit, If(prefill.ColorLabels, New List(Of String)()), New List(Of String)())
            For Each labelOption In DialogSearchLabelOptions
                labelOption.IsActive = wantedLabels.Contains(labelOption.Hex, StringComparer.OrdinalIgnoreCase)
            Next
            DialogSearchConditions.Clear()
            If isEdit Then
                DialogSearchName = If(prefill.Name, "")
                DialogSearchSource = prefill.Source
                DialogSearchText = If(prefill.TextQuery, "").Trim()
                DialogSearchRootFolder = If(prefill.RootFolder, "")
                DialogSearchIncludeSubfolders = prefill.IncludeSubfolders
                DialogSearchFavoriteMode = If(prefill.FavoriteMode, "Any")
                DialogSearchRatingMin = -1
                For Each r In If(prefill.Ratings, New List(Of Integer)())
                    _dialogSearchRatings.Add(r)
                Next
                For Each c In If(prefill.Conditions, New List(Of SearchCondition)())
                    DialogSearchConditions.Add(New SearchCondition With {.Field = c.Field, .Operator = c.Operator, .Value = c.Value})
                Next
                DialogSearchConditionCombinator = If(prefill.ConditionCombinator, "AND")
            Else
                DialogSearchName = ""
                DialogSearchSource = source
                DialogSearchText = If(initialText, "").Trim()
                DialogSearchRootFolder = ""
                DialogSearchIncludeSubfolders = True
                DialogSearchFavoriteMode = "Any"
                DialogSearchRatingMin = -1
                DialogSearchConditionCombinator = "AND"
            End If
            RaiseDialogSearchRatingState()

            Dim result = Await ShowDialogAsync(AppDialogKind.Search,
                                               If(isEdit, "Suche bearbeiten", "Suchen"),
                                               If(isEdit,
                                                  "Die geänderte Suche ersetzt die bisherige im Bereich Suchen.",
                                                  "Die Suche wird gespeichert und steht danach im Bereich Suchen."),
                                               "",
                                               If(isEdit, "Speichern", "Suchen"),
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing

            Dim name = DialogSearchName.Trim()
            Dim textQuery = DialogSearchText.Trim()
            Dim rootFolder = DialogSearchRootFolder.Trim()
            If Not String.IsNullOrWhiteSpace(rootFolder) AndAlso Not Directory.Exists(rootFolder) Then
                Await ShowMessageAsync(LocalizationService.T("Suche fehlgeschlagen"), LocalizationService.T("Bitte wähle einen gültigen Startordner."))
                Return Nothing
            End If
            If String.IsNullOrWhiteSpace(name) Then
                name = BuildSearchDisplayName(textQuery, DialogSearchFavoriteMode, _dialogSearchRatings, rootFolder)
            End If
            If String.IsNullOrWhiteSpace(name) Then Return Nothing

            ' Startordner und Umfang sind das Einzige, was eine Server-Suche nicht speichert - dort
            ' gibt es keinen Ordner zum Starten. Alle uebrigen Kriterien gelten ueberall.
            Return New SearchDialogResult With {
                .Name = name,
                .Source = DialogSearchSource,
                .TextQuery = textQuery,
                .RootFolder = If(IsDialogSourceLocal, rootFolder, ""),
                .IncludeSubfolders = DialogSearchIncludeSubfolders,
                .FavoriteMode = DialogSearchFavoriteMode,
                .RatingMin = -1,
                .Ratings = _dialogSearchRatings.OrderBy(Function(r) r).ToList(),
                .PickStates = _dialogSearchPicks.OrderBy(Function(p) p).ToList(),
                .ColorLabels = DialogSearchLabelOptions.Where(Function(o) o.IsActive).Select(Function(o) o.Hex).ToList(),
                .Conditions = DialogSearchConditions.
                    Where(Function(c) Not String.IsNullOrWhiteSpace(c.Value) OrElse SearchCondition.IsPresenceOperator(c.Operator)).
                    Select(Function(c) New SearchCondition With {
                        .Field = c.Field, .Operator = c.Operator,
                        .Value = If(SearchCondition.IsPresenceOperator(c.Operator), "", If(c.Value, "").Trim())}).
                    ToList(),
                .ConditionCombinator = DialogSearchConditionCombinator
            }
        End Function

        Public Async Function ShowBatchRenameAsync(paths As IEnumerable(Of String)) As Task(Of BatchRenameResult)
            _dialogBatchRenamePaths = If(paths, Enumerable.Empty(Of String)()).
                Where(Function(p) Not String.IsNullOrEmpty(p) AndAlso (IO.File.Exists(p) OrElse IO.Directory.Exists(p))).
                ToList()
            If _dialogBatchRenamePaths.Count < 2 Then Return Nothing

            ' EXIF wird pro Datei nur einmal beim Öffnen gelesen und für die Dauer des Dialogs
            ' gecacht - RebuildBatchRenamePreview läuft sonst bei jedem Tastenanschlag im
            ' Muster-Textfeld erneut über alle Dateien.
            _dialogBatchRenameExifCache.Clear()
            Await Task.Run(Sub()
                For Each p In _dialogBatchRenamePaths
                    If Not IO.File.Exists(p) Then Continue For
                    Dim data = ExifService.ReadExif(p)
                    _dialogBatchRenameExifCache(p) = data
                    ' Dieser Lesevorgang war ohnehin fällig (Muster-Vorschau) - direkt mit dem
                    ' Katalog-Eintrag abgleichen, statt die Gelegenheit ungenutzt verstreichen zu lassen.
                    Dim searchFields = ExifService.ExtractSearchFields(data, p)
                    LibraryService.Instance.SyncExifData(p, searchFields, ExifService.BuildCatalogSummary(data, searchFields))
                Next
            End Sub)

            Dim settings = AppSettingsService.Load()
            DialogBatchRenamePattern = settings.LastBatchRenamePattern
            DialogBatchRenameStart = settings.LastBatchRenameStart
            DialogBatchRenameStep = settings.LastBatchRenameStep
            RebuildBatchRenamePreview()

            Dim result = Await ShowDialogAsync(AppDialogKind.BatchRename,
                                               String.Format(LocalizationService.T("Umbenennen ({0} Dateien)"),
                                                             _dialogBatchRenamePaths.Count),
                                               "Lege eine Namensvorlage fest und prüfe die Vorschau vor dem Umbenennen.",
                                               "",
                                               "Umbenennen",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing

            AppSettingsService.SaveLastBatchRenameSettings(DialogBatchRenamePattern, DialogBatchRenameStart, DialogBatchRenameStep)
            RebuildBatchRenamePreview()
            If DialogBatchRenamePreview.Any(Function(i) i.HasProblem) Then
                Await ShowMessageAsync(LocalizationService.T("Stapel-Umbenennen fehlgeschlagen"), LocalizationService.T("Bitte behebe Namenskonflikte oder ungültige Namen in der Vorschau."))
                Return Nothing
            End If

            Return New BatchRenameResult With {
                .Mappings = DialogBatchRenamePreview.
                    Where(Function(i) Not String.Equals(i.SourcePath, i.TargetPath, StringComparison.Ordinal)).
                    Select(Function(i) New BatchRenameMapping With {.SourcePath = i.SourcePath, .TargetPath = i.TargetPath}).
                    ToList()
            }
        End Function

        Public Async Function ShowFileConflictAsync(existingPath As String, incomingPath As String,
                                                    Optional incomingIsPlanned As Boolean = False) As Task(Of FileConflictDialogResult) Implements IEditorHost.ShowFileConflictAsync
            If Not Await MayShowDialogAsync() Then Return New FileConflictDialogResult With {.Choice = FileConflictChoice.Cancel}
            ' Schreibt der Lauf auf die Datei, die er gerade LIEST? Dann ist "eine Datei mit diesem
            ' Namen existiert bereits" die falsche Auskunft - es ist dieselbe Datei, und sie wird
            ' ersetzt. Kommt vor, wenn der Zielordner der Ordner der Quelle ist und das Namensmuster
            ' nichts anhaengt (Nutzerbefund: Bildgroesse aendern in den aktuellen Ordner).
            Dim targetIsSource = incomingIsPlanned AndAlso PathIdentity.AreSame(existingPath, incomingPath)

            ' ERST FERTIG BAUEN, DANN ZUWEISEN. FileConflictInfo meldet keine Aenderungen; die
            ' Bindung liest Ueberschrift und Unterzeile genau einmal, beim Zuweisen der Eigenschaft.
            ' Vorher wurden beide erst danach gesetzt, und beide Karten standen mit leerem Kopf da.
            Dim existing = FileConflictInfo.FromPath(existingPath)
            existing.Headline = LocalizationService.T("Datei im Zielordner")
            existing.Subtitle = If(targetIsSource,
                                   LocalizationService.T("die gerade bearbeitete Datei"),
                                   LocalizationService.T("bereits vorhanden"))

            Dim incoming = If(incomingIsPlanned,
                              FileConflictInfo.ForPlannedWrite(existingPath, incomingPath),
                              FileConflictInfo.FromPath(incomingPath))
            incoming.Headline = If(incomingIsPlanned,
                                   LocalizationService.T("Datei, die geschrieben wird"),
                                   LocalizationService.T("Datei, die kopiert/verschoben wird"))
            incoming.Subtitle = If(incomingIsPlanned,
                                   LocalizationService.T("entsteht erst beim Speichern"),
                                   LocalizationService.T("neue Datei"))

            DialogExistingFile = existing
            DialogIncomingFile = incoming

            DialogConflictRenameText = CreateUniqueConflictName(existingPath)
            Dim question = If(targetIsSource,
                           LocalizationService.T("Diese Datei ist zugleich die Quelle. Wird sie überschrieben, ist das Original ersetzt."),
                           LocalizationService.T("Eine Datei mit diesem Namen existiert bereits. Möchten Sie die bestehende Datei wirklich überschreiben?"))
            Dim result = Await ShowDialogAsync(AppDialogKind.FileConflict,
                                               "Datei überschreiben?",
                                               question,
                                               "",
                                               "Überschreiben",
                                               "Abbrechen")
            Select Case result
                Case "Overwrite"
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.Overwrite}
                Case "OverwriteAll"
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.OverwriteAll}
                Case "Rename"
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.Rename, .NewName = DialogConflictRenameText}
                Case "Skip"
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.Skip}
                Case "SkipAll"
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.SkipAll}
                Case Else
                    Return New FileConflictDialogResult With {.Choice = FileConflictChoice.Cancel}
            End Select
        End Function

        Public Async Function ShowSaveAsAsync(titleText As String,
                                             messageText As String,
                                             initialBaseName As String,
                                             initialFormat As String,
                                             Optional initialJpgQuality As Integer = 0,
                                             Optional confirmText As String = "Speichern",
                                             Optional cancelText As String = "Abbrechen",
                                             Optional deepSourceAvailable As Boolean = False) As Task(Of SaveAsDialogResult) Implements IEditorHost.ShowSaveAsAsync
            SetDialogDeepSource(deepSourceAvailable)
            SetDialogFormats(includeFpx:=True)
            DialogSelectedFormat = NormalizeSaveAsFormat(initialFormat)
            ' 0 = kein eigener Startwert, dann gilt die Einstellung.
            DialogJpgQuality = If(initialJpgQuality > 0, initialJpgQuality, DefaultJpgQuality())
            ResetDialogSaveAsTarget()
            InitDialogTargetFolder("")
            ResetDialogSaveAsMetaOptions()
            Me.RaisePropertyChanged(NameOf(IsSaveAsImmichAvailable))
            ' Der Name steht im selben Feld wie das Muster der Stapel (DialogTargetNamePattern), unter
            ' dem Ordner. Erster Eintrag der Auswahl ist der Vorschlag selbst; eine Vorlage im Feld
            ' loest der Editor beim Speichern auf, leer bleibt der Name der Quelle (SaveImageAsync).
            ' Ein zuletzt benutztes MUSTER kommt wieder und ist gewaehlt, wie der Ordner darueber;
            ' ohne eines gilt der Vorschlag.
            Dim lastPattern = AppSettingsService.Load().LastSaveAsNamePattern
            Dim usesLast = Not String.IsNullOrWhiteSpace(lastPattern)
            DialogTargetNamePattern = If(usesLast, lastPattern, If(initialBaseName, ""))
            FillDialogSaveAsNameChoices(initialBaseName, String.Format(LocalizationService.T("Vorschlag: {0}"), initialBaseName),
                                        If(usesLast, lastPattern, Nothing))

            Dim result = Await ShowDialogAsync(AppDialogKind.SaveAs, titleText, messageText, "", confirmText, cancelText)
            If result Is Nothing Then Return Nothing

            ' Gemerkt wird ein Muster (Platzhalter oder Zaehler), kein fester Name: der gehoert zu
            ' genau diesem Bild. Ein fester Name oder der Vorschlag raeumen das Gemerkte, dann kommt
            ' beim naechsten Mal wieder der Vorschlag. Das Muster der Stapel bleibt unberuehrt.
            Dim typed = If(DialogTargetNamePattern, "").Trim()
            AppSettingsService.SaveLastSaveAsNamePattern(
                If(typed <> If(initialBaseName, "").Trim() AndAlso (typed.Contains("{"c) OrElse typed.Contains("#"c)), typed, ""))
            PersistDialogTargetFolderIfLocal()
            PersistDialogTakeOverOptions()
            ' EXIF und Urheberrechtshinweis gehoeren mit hinein: ohne sie blieb der Schalter EXIF
            ' im Editor wirkungslos (Vorgabe True) und der eingetragene Hinweis kam nie an.
            Return New SaveAsDialogResult With {
                .BaseName = If(DialogTargetNamePattern, "").Trim(),
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords,
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright
            }
        End Function

        ''' Wiederverwendet denselben Format+Qualität-Block wie ShowSaveAsAsync, aber ohne
        ''' Dateinamen-Feld (BatchConvert lässt die Originalnamen unangetastet, ändert nur die Endung).
        Public Async Function ShowBatchConvertAsync(fileCount As Integer, initialFormat As String, Optional initialJpgQuality As Integer = 0,
                                                    Optional currentFolder As String = "",
                                                    Optional deepSourceAvailable As Boolean = False,
                                                    Optional denoiseSources As IReadOnlyList(Of String) = Nothing) As Task(Of SaveAsDialogResult)
            SetDialogDeepSource(deepSourceAvailable)
            SetDialogFormats(includeFpx:=False, includeDng:=True)
            DialogSelectedFormat = NormalizeSaveAsFormat(initialFormat)
            DialogLosslessJpegToJxl = True
            DialogConvertLensCorrection = AppSettingsService.Load().LensCorrectionEnabled
            ' Entrauschen wie in "Exportieren nach": Gruppe aus, der Haken schaltet, und es
            ' entstehen immer neue Dateien.
            ResetDialogBatchDenoise()
            _dialogDenoiseOffAllowed = False
            _dialogDenoiseInExport = True
            RaiseDialogBatchDenoiseChanged()
            ' 0 = kein eigener Startwert, dann gilt die Einstellung.
            DialogJpgQuality = If(initialJpgQuality > 0, initialJpgQuality, DefaultJpgQuality())
            ResetDialogSaveAsTarget()
            DialogTargetNamePattern = AppSettingsService.Load().LastTargetNamePattern
            FillDialogSaveAsNameChoices("", LocalizationService.T("Name der Quelle"), DialogTargetNamePattern)
            InitDialogTargetFolder(currentFolder)
            ResetDialogSaveAsMetaOptions()
            Me.RaisePropertyChanged(NameOf(IsSaveAsImmichAvailable))

            ' Mit Platzhalter uebersetzen: der fertig eingesetzte Text hat keinen Schluessel.
            Dim result = Await ShowDialogAsync(AppDialogKind.BatchConvert,
                                               String.Format(Globalization.CultureInfo.CurrentCulture,
                                                             LocalizationService.T("In anderes Format konvertieren ({0} Dateien)"), fileCount),
                                               "Wähle das Zielformat. Die Dateien werden mit neuer Endung im selben Ordner gespeichert.",
                                               "",
                                               "Konvertieren",
                                               "Abbrechen")
            If result Is Nothing Then Return Nothing

            PersistDialogTargetFolderIfLocal()
            PersistDialogTargetNamePattern()
            PersistDialogTakeOverOptions()
            ' Nur was der Dialog zeigt, wirkt: beim Ziel DNG ist die Gruppe verborgen.
            Dim convertDenoise = If(_dialogExportUseDenoise AndAlso IsDialogConvertDenoiseVisible, TakeDialogBatchDenoiseRequest(), Nothing)
            If Not Await EnsureBatchModelsAsync(convertDenoise, "", denoiseSources) Then Return Nothing
            Return New SaveAsDialogResult With {
                .Denoise = convertDenoise,
                .LensCorrection = IsDialogConvertLensCorrectionVisible AndAlso _dialogConvertLensCorrection,
                .Format = DialogSelectedFormat,
                .JpgQuality = DialogJpgQuality,
                .BitDepth = DialogBitDepth,
                .LosslessJpegToJxl = IsDialogConvertLosslessJpegVisible AndAlso _dialogLosslessJpegToJxl,
                .Target = DialogSaveAsTarget,
                .TargetFolder = DialogSaveAsTargetFolder,
                .CopyRating = _dialogSaveAsCopyRating,
                .CopyFavorite = _dialogSaveAsCopyFavorite,
                .CopyColorLabel = _dialogSaveAsCopyColorLabel,
                .CopyPickState = _dialogSaveAsCopyPickState,
                .CopyKeywords = _dialogSaveAsCopyKeywords,
                .NamePattern = If(_dialogTargetNamePattern, "").Trim(),
                .PreserveMetadata = _dialogSaveAsPreserveExif,
                .MetadataParts = DialogSaveAsMetadataParts(),
                .Copyright = _dialogCopyright
            }
        End Function

        Private Function ResolveDefaultSaveAsTargetFolder() As String
            Dim settings = AppSettingsService.Load()
            ' Mit festen Fotoordnern nur Ordner darin, sonst deren erste Wurzel (FolderRoots).
            For Each candidate In {settings.LastSaveAsTargetFolder, settings.LastGalleryFolder, settings.GalleryStartupCustomFolder}
                If Directory.Exists(candidate) AndAlso FolderRoots.Allows(candidate) Then Return candidate
            Next
            Return FolderRoots.PicturesFolder()
        End Function

        ''' <summary>Die gewaehlte Vorlage MIT den Dialogwerten (Anker, Breite/Hoehe) - bewusst als
        ''' KOPIE. Direkt in die gespeicherte Vorlage zu schreiben veraenderte sie als Nebenwirkung
        ''' eines einzelnen Stapellaufs.</summary>
        Private Function BuildWatermarkPresetForRun(vorlage As WatermarkPresetSettings) As WatermarkPresetSettings
            If vorlage Is Nothing Then Return Nothing
            ' Die GANZE Vorlage, nur Lage, Groesse und Deckkraft kommen aus dem Dialog. Eine Kopie
            ' Feld fuer Feld liess Mischmodus, Kontur, Verlauf, Schatten, Schein und Schriftschnitt
            ' fallen; das Wasserzeichen im Export sah dann anders aus als die Vorlage.
            Dim run = vorlage.Clone()
            run.WidthPixels = _dialogWatermarkWidthPixels
            run.HeightPixels = _dialogWatermarkHeightPixels
            run.Anchor = _dialogWatermarkAnchor
            run.Opacity = _dialogWatermarkOpacity
            run.OffsetXPixels = _dialogWatermarkOffsetXPixels
            run.OffsetYPixels = _dialogWatermarkOffsetYPixels
            Return run
        End Function

        ''' <summary>Zieldateinamen-Muster merken. Bewusst NUR beim Bestaetigen eines Dialogs und
        ''' nicht im Setter: der feuert bei jedem Tastendruck, und jedes Speichern schreibt die
        ''' Einstellungsdatei.</summary>
        Private Sub PersistDialogTargetNamePattern()
            AppSettingsService.SaveLastTargetNamePattern(DialogTargetNamePattern)
        End Sub

        ''' <summary>Die Stellung der Schalter "Uebernehmen" fuer das naechste Oeffnen, beim
        ''' Bestaetigen. Beim Ueberschreiben im Stapel ist die Zeile ausgeblendet; dann steht hier
        ''' unveraendert, was beim Oeffnen geladen wurde.</summary>
        Private Sub PersistDialogTakeOverOptions()
            AppSettingsService.SaveLastTakeOver(_dialogSaveAsCopyRating, _dialogSaveAsCopyFavorite, _dialogSaveAsCopyColorLabel,
                                                _dialogSaveAsCopyKeywords, _dialogSaveAsCopyDescription,
                                                _dialogSaveAsCopyCopyright, _dialogSaveAsCopyPlace,
                                                _dialogSaveAsCopyPickState)
        End Sub

        Private Sub PersistDialogTargetFolderIfLocal()
            ' Im Browser merkt der Dialog sich auch, ob zuletzt "Herunterladen" das Ziel war; ein
            ' Ordner, Immich oder Nextcloud heben das wieder auf. Am Rechner bleibt der Merker, wie er ist.
            If IsSaveAsDownloadAvailable Then AppSettingsService.SaveSaveAsTargetDownload(IsSaveAsTargetDownload)
            If Not IsSaveAsTargetLocal Then Return
            Dim folder = AppSettingsService.NormalizeFolderPath(DialogSaveAsTargetFolder)
            If String.IsNullOrWhiteSpace(folder) Then Return
            ' Merken, welcher Ordnerknopf aktiv war, bevor der letzte Ordner gleich auf diesen
            ' wechselt. Auch bei gleichem Ordner unter beiden leuchtet nur der gewaehlte (siehe
            ' _dialogFolderChoiceSelected). Ist es keiner (eigener Ordner), bleibt die bisherige Wahl.
            ' Eine Vorlage kommt beim naechsten Mal als "Zuletzt benutzt" wieder und ist dann gewaehlt.
            If IsDialogFolderChoiceLastSavedActive OrElse TargetFolderTemplate.HasPlaceholders(folder) Then
                AppSettingsService.SaveSaveAsFolderChoice("LastSaved")
            ElseIf IsDialogFolderChoiceCurrentActive Then
                AppSettingsService.SaveSaveAsFolderChoice("Current")
            End If
            AppSettingsService.SaveLastSaveAsTargetFolder(folder)
        End Sub

        Private Function ShowDialogAsync(kind As AppDialogKind, titleText As String, messageText As String, initialText As String, confirmText As String, cancelText As String, Optional secondaryText As String = "") As Task(Of String)
            ' Waehrend ein Stapel sein Modell laedt, oeffnet sich kein Dialog, auch nicht ueber ein
            ' Tastenkuerzel (siehe BeginModalModelDownload). Nothing ist dieselbe Antwort wie Abbrechen.
            If _modalModelDownload Then Return Task.FromResult(Of String)(Nothing)
            If WaitsForCloseQuestions() Then
                Return ShowDialogAfterCloseQuestionsAsync(kind, titleText, messageText, initialText, confirmText, cancelText, secondaryText)
            End If
            ' Erst leeren, dann abschliessen: wer auf den alten Dialog wartet und sofort weiterlaeuft, darf ihn
            ' nicht noch als offen sehen (MayShowDialogAsync drehte sich sonst endlos).
            Dim previous = _dialogCompletion
            _dialogCompletion = Nothing
            previous?.TrySetResult(Nothing)
            ' War der alte eine Rueckfrage ueber einem beiseitegelegten Dialog, steht der eben wieder da
            ' (AskWithDialogSetAsideAsync). Auch er weicht, sonst wartete sein Ablauf fuer immer.
            Dim behind = _dialogCompletion
            _dialogCompletion = Nothing
            behind?.TrySetResult(Nothing)

            _dialogCompletion = New TaskCompletionSource(Of String)()
            _dialogConfirmNeedsFocus = False
            DialogKind = kind
            DialogTitle = LocalizationService.T(titleText)
            DialogIconSource = DialogIcons.SourceFor(kind, titleText, Not String.IsNullOrEmpty(cancelText))
            DialogMessage = LocalizationService.T(messageText)
            DialogInputText = initialText
            DialogConfirmText = LocalizationService.T(confirmText)
            DialogCancelText = LocalizationService.T(cancelText)
            DialogSecondaryText = LocalizationService.T(secondaryText)
            RaiseDialogOpenState()
            Return _dialogCompletion.Task
        End Function

        Private Async Function ShowDialogAfterCloseQuestionsAsync(kind As AppDialogKind, titleText As String, messageText As String, initialText As String, confirmText As String, cancelText As String, secondaryText As String) As Task(Of String)
            If Not Await MayShowDialogAsync() Then Return Nothing
            Return Await ShowDialogAsync(kind, titleText, messageText, initialText, confirmText, cancelText, secondaryText)
        End Function

        ''' <summary>Meldet, dass ein Dialog offen steht, samt allem, was daran haengt.</summary>
        Private Sub RaiseDialogOpenState()
            Me.RaisePropertyChanged(NameOf(IsDialogOpen))
            Me.RaisePropertyChanged(NameOf(IsAppContentHitTestVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogCancelVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogSecondaryVisible))
            ' Bleibt die Art dieselbe wie beim vorigen Dialog, meldet ihr Setter nichts; der Knopf
            ' zeigte dann noch den Stand von damals.
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        Public Sub ConfirmDialog()
            ' RETURN kommt am gesperrten Knopf vorbei hierher. Was der Knopf nicht darf, darf die Taste
            ' auch nicht: der Dialog bleibt offen, statt sich ohne Wirkung zu schliessen oder mit einer
            ' Eingabe zu laufen, die er gerade ablehnt.
            If Not IsDialogPrimaryEnabled Then Return
            If DialogShowsModelDownload Then
                ConfirmModelDialog()
            ElseIf DialogShowsFileConflict Then
                CompleteDialog("Overwrite")
            ElseIf DialogShowsBatchRename Then
                CompleteDialog("BatchRename")
            ElseIf DialogShowsSearch Then
                CompleteDialog("Search")
            ElseIf DialogShowsBatchResize Then
                CompleteDialog("BatchResize")
            ElseIf DialogShowsWatermarkPreset Then
                CompleteDialog(DialogSelectedWatermarkPresetName)
            Else
                CompleteDialog(DialogInputText)
            End If
        End Sub

        ''' <summary>Das Herz und das gebrochene Herz sind Schalter: ein Klick auf den angehakten
        ''' nimmt ihn zurueck ("egal"), ein Klick auf den anderen wechselt.</summary>
        Public Sub SetDialogSearchFavoriteMode(mode As String)
            Dim normalized = AppSettingsService.NormalizeSearchFavoriteMode(mode)
            DialogSearchFavoriteMode = If(String.Equals(normalized, _dialogSearchFavoriteMode, StringComparison.Ordinal), "Any", normalized)
        End Sub

        Public Sub SetDialogSearchRatingMin(valueText As String)
            ToggleDialogSearchRating(valueText)
        End Sub

        Private Sub RaiseDialogSearchFavoriteState()
            Me.RaisePropertyChanged(NameOf(IsDialogSearchFavoriteOnly))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchFavoriteNot))
        End Sub

        Private Sub RaiseDialogSearchRatingState()
            Me.RaisePropertyChanged(NameOf(DialogSearchRatingLabel))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRatingAll))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRatingUnrated))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRating1))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRating2))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRating3))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRating4))
            Me.RaisePropertyChanged(NameOf(IsDialogSearchRating5))
        End Sub

        Private Shared Function BuildSearchDisplayName(textQuery As String, favoriteMode As String, ratings As IEnumerable(Of Integer), rootFolder As String) As String
            Dim parts As New List(Of String)()
            textQuery = If(textQuery, "").Trim()
            If Not String.IsNullOrWhiteSpace(textQuery) Then parts.Add(textQuery)
            Select Case AppSettingsService.NormalizeSearchFavoriteMode(favoriteMode)
                Case "Only"
                    parts.Add(LocalizationService.T("Favoriten"))
                Case "Not"
                    parts.Add(LocalizationService.T("Ohne Favoriten"))
            End Select
            Dim ratingList = If(ratings, Enumerable.Empty(Of Integer)()).
                Select(Function(r) Math.Max(0, Math.Min(5, r))).
                Distinct().
                OrderBy(Function(r) r).
                ToList()
            If ratingList.Count > 0 Then
                parts.Add(String.Join(", ", ratingList.Select(Function(r)
                    If r = 0 Then Return LocalizationService.T("Nicht bewertet")
                    If r = 1 Then Return LocalizationService.T("1 Stern")
                    Return String.Format(LocalizationService.T("{0} Sterne"), r)
                End Function)))
            End If
            If parts.Count = 0 AndAlso Not String.IsNullOrWhiteSpace(rootFolder) Then
                Dim folderName = Path.GetFileName(rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                parts.Add(If(String.IsNullOrWhiteSpace(folderName), rootFolder, folderName))
            End If
            If parts.Count = 0 Then parts.Add(LocalizationService.T("Katalog"))
            Return String.Join(" · ", parts)
        End Function

        Public Sub SkipDialog()
            CompleteDialog("Skip")
        End Sub

        Public Sub RenameConflictDialog()
            ' ENTER im Namensfeld kommt am gesperrten Knopf vorbei hierher, wie bei ConfirmDialog.
            If Not IsDialogConflictRenameEnabled Then Return
            CompleteDialog("Rename")
        End Sub

        Public Sub CancelDialog()
            ' Der Modelldialog bleibt ueber Download und Probe offen; Abbrechen heisst dort je nach
            ' Phase etwas anderes (siehe CancelModelDialog).
            If DialogShowsModelDownload AndAlso _dialogCompletion IsNot Nothing Then
                CancelModelDialog()
                Return
            End If
            If DialogShowsWatermarkManager AndAlso _dialogCompletion IsNot Nothing AndAlso
               _dialogWatermarkManager IsNot Nothing AndAlso _dialogWatermarkManager.HasUnsavedChanges() Then
                AskToSaveWatermarks()
                Return
            End If
            CompleteDialog(Nothing)
        End Sub

        Private Sub CompleteDialog(result As String)
            Dim completion = _dialogCompletion
            If completion Is Nothing Then Return
            _dialogCompletion = Nothing
            Me.RaisePropertyChanged(NameOf(IsDialogOpen))
            Me.RaisePropertyChanged(NameOf(IsAppContentHitTestVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogCancelVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogSecondaryVisible))
            completion.TrySetResult(result)
        End Sub

        Public ReadOnly Property IsDialogCancelVisible As Boolean
            Get
                Return Not String.IsNullOrEmpty(_dialogCancelText)
            End Get
        End Property

        Public ReadOnly Property IsDialogSecondaryVisible As Boolean
            Get
                Return Not String.IsNullOrEmpty(_dialogSecondaryText)
            End Get
        End Property

        Private Sub RebuildBatchRenamePreview()
            If DialogBatchRenamePreview Is Nothing Then Return

            DialogBatchRenamePreview.Clear()
            If _dialogBatchRenamePaths Is Nothing OrElse _dialogBatchRenamePaths.Count = 0 Then Return

            Dim usedTargets As New HashSet(Of String)(PathIdentity.Comparer)
            Dim folderNames As New CaseOnlyRename.FolderNames()
            Dim counter = _dialogBatchRenameStart
            Dim newNames As New List(Of String)()
            For Each sourcePath In _dialogBatchRenamePaths
                newNames.Add(BuildBatchRenameName(sourcePath, counter))
                counter += _dialogBatchRenameStep
            Next
            ' Den Namen einer Datei, die selbst umbenannt wird, macht der Lauf frei: Tauschen und
            ' Weiterzaehlen gehen (BatchRenameTransaction). Behaelt sie ihn, bleibt er belegt.
            Dim vacated = _dialogBatchRenamePaths.
                Where(Function(path, position) Not String.Equals(IO.Path.GetFileName(path), newNames(position), PathIdentity.Comparison)).
                Select(Function(path) NormalizePath(path)).ToHashSet(PathIdentity.Comparer)

            For index = 0 To _dialogBatchRenamePaths.Count - 1
                Dim sourcePath = _dialogBatchRenamePaths(index)
                Dim directoryPath = IO.Path.GetDirectoryName(sourcePath)
                Dim oldName = IO.Path.GetFileName(sourcePath)
                Dim newName = newNames(index)

                Dim targetPath = If(String.IsNullOrEmpty(directoryPath), newName, IO.Path.Combine(directoryPath, newName))
                ''' Nothing statt "" - ToolTip.Tip zeigt sonst eine leere Blase an, auch wenn kein
                ''' Problem vorliegt (Avalonia unterscheidet zwischen "kein Tip" (Nothing) und "leerer Tip").
                Dim status As String = Nothing
                Dim hasProblem As Boolean = False

                If String.IsNullOrWhiteSpace(newName) OrElse HasInvalidFileNameChars(newName) Then
                    status = LocalizationService.T("Ungültiger Name")
                    hasProblem = True
                Else
                    ' Ein Namenskonflikt haelt den Lauf nicht auf: die erste Datei behaelt den Namen,
                    ' jede folgende bekommt _1, _2 ... vor die Endung. Das trifft vor allem Muster
                    ' aus Datum und Uhrzeit, bei denen eine Serie dieselbe Sekunde traegt. Konflikt
                    ' ist ein Name, den schon eine Datei dieses Laufs bekommt, oder eine fremde Datei
                    ' im Ordner; Dateien des Laufs zaehlen nicht, sie werden ja umbenannt, auch nicht
                    ' unter anderer Schreibweise auf einem Laufwerk, das sie nicht unterscheidet.
                    ' Nur eine BEKANNTE Endung abtrennen: ohne angehaengte Endung wurde aus "f1.4"
                    ' sonst "f1_1.4".
                    Dim extension = MediaFileTypes.KnownExtension(newName)
                    Dim stem = newName.Substring(0, newName.Length - extension.Length)
                    Dim suffix = 0
                    Do While usedTargets.Contains(NormalizePath(targetPath)) OrElse
                             (Not vacated.Contains(NormalizePath(targetPath)) AndAlso CaseOnlyRename.IsTaken(sourcePath, targetPath, folderNames))
                        suffix += 1
                        newName = $"{stem}_{suffix}{extension}"
                        targetPath = If(String.IsNullOrEmpty(directoryPath), newName, IO.Path.Combine(directoryPath, newName))
                    Loop
                    usedTargets.Add(NormalizePath(targetPath))
                End If

                DialogBatchRenamePreview.Add(New BatchRenamePreviewItem With {
                    .SourcePath = sourcePath,
                    .TargetPath = targetPath,
                    .OldName = oldName,
                    .NewName = newName,
                    .DirectoryPath = If(directoryPath, ""),
                    .StatusText = status,
                    .HasProblem = hasProblem
                })
            Next
        End Sub

        ''' <summary>Die erste Zahl eines EXIF-Anzeigetexts, siehe ExifService.LeadingNumberText;
        ''' dieselbe Stelle wie beim Einlesen von der Karte.</summary>
        Private Shared Function ExtractLeadingNumberText(text As String) As String
            Return ExifService.LeadingNumberText(text)
        End Function

        Private Function BuildBatchRenameName(sourcePath As String, counter As Integer) As String
            Dim pattern = If(_dialogBatchRenamePattern, "").Trim()
            If String.IsNullOrEmpty(pattern) Then pattern = "{name}_###"
            Return ExpandTargetNamePattern(pattern, sourcePath, counter, appendSourceExtension:=True)
        End Function

        ''' <summary>Expandiert ein Dateinamen-Muster ({name}, {ext}, {camera}, {make}, {model}, {iso}, {aperture},
        ''' {focal}, {width}, {height}, {date:...}, {datetaken:...}, #/### als Zähler) für eine
        ''' Quelldatei. Öffentlich, weil neben dem Stapel-Umbenennen auch die Zieldateinamen der
        ''' Stapel-Funktionen (Konvertieren/Größe/Filter/Exportieren) dasselbe Muster sprechen -
        ''' zwei Muster-Dialekte wären eine Falle. EXIF kommt aus dem Dialog-Cache; fehlt der
        ''' Eintrag (Stapellauf ohne Umbenennen-Dialog), wird er nachgelesen.</summary>
        Public Function ExpandTargetNamePattern(pattern As String, sourcePath As String, counter As Integer,
                                                Optional appendSourceExtension As Boolean = False,
                                                Optional baseNameOverride As String = Nothing) As String Implements IEditorHost.ExpandTargetNamePattern
            Dim extension = IO.Path.GetExtension(sourcePath)
            ' Bei externen Bildern kann sourcePath eine technische Arbeitskopie sein. Der Editor
            ' reicht dann den vom Benutzer gesehenen Namen ein, während Metadaten weiter aus der
            ' Arbeitskopie gelesen werden. Der eingereichte Name kommt schon ohne Endung; weg faellt
            ' hoechstens noch eine bekannte, nicht alles hinter einem Punkt im Namen.
            Dim baseName = If(String.IsNullOrWhiteSpace(baseNameOverride),
                              IO.Path.GetFileNameWithoutExtension(sourcePath),
                              MediaFileTypes.WithoutKnownExtension(baseNameOverride))
            Dim modified = If(IO.File.Exists(sourcePath),
                              IO.File.GetLastWriteTime(sourcePath),
                              If(IO.Directory.Exists(sourcePath), IO.Directory.GetLastWriteTime(sourcePath), DateTime.Now))

            ' NUR fuer echte EXIF-Platzhalter lesen: "{name}_###" braucht keine Aufnahmedaten,
            ' bei RAW kostet ein ExifService.ReadExif je Datei sonst spuerbar Zeit.
            Static exifPlatzhalter As String() = {"{camera}", "{make}", "{model}", "{iso}", "{aperture}", "{focal}",
                                                  "{width}", "{height}", "{datetaken:"}
            Dim brauchtExif = exifPlatzhalter.Any(Function(ph) pattern.IndexOf(ph, StringComparison.OrdinalIgnoreCase) >= 0)
            Dim exif As ExifData = Nothing
            If brauchtExif AndAlso Not _dialogBatchRenameExifCache.TryGetValue(sourcePath, exif) AndAlso
               IO.File.Exists(sourcePath) Then
                Try
                    exif = ExifService.ReadExif(sourcePath)
                    _dialogBatchRenameExifCache(sourcePath) = exif
                Catch
                End Try
            End If
            ' Wie beim Import: {camera} ohne doppelten Hersteller, {make} ohne Firmenzusatz, {model}
            ' wie in der Datei.
            Dim camera = SanitizeForFileName(ImageInfoService.DisplayCameraName(If(exif?.Camera, "")))
            Dim make = SanitizeForFileName(ImageInfoService.MakeForPlaceholder(If(exif?.CameraMake, "")))
            Dim model = SanitizeForFileName(If(exif?.CameraModel, ""))
            Dim width = ExtractLeadingNumberText(exif?.ImageWidth)
            Dim height = ExtractLeadingNumberText(exif?.ImageHeight)
            Dim iso = ExtractLeadingNumberText(exif?.ISO)
            Dim aperture = ExtractLeadingNumberText(exif?.Aperture)
            ' Kleinbild-Äquivalent bevorzugen: "28" im Dateinamen sagt mehr als die "4" einer Handyoptik.
            Dim focal = ExtractLeadingNumberText(ExifService.GetComparableFocalLength(exif))
            Dim dateTakenRaw = If(exif?.DateTaken, "")
            Dim dateTaken = DateTime.MinValue
            Dim dateTakenParsed = Not String.IsNullOrWhiteSpace(dateTakenRaw) AndAlso
                DateTime.TryParseExact(dateTakenRaw, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, dateTaken)

            ' JEDE Folge von # im MUSTER wird zur Zahl, so viele Stellen wie Zeichen ("#" 1, "###" 001).
            ' Zuerst, vor den Platzhaltern: ein "#" im Namen der Quelle ("Foto #3") ist kein Zaehler und
            ' bleibt stehen, wie beim Einlesen von der Karte (CardImportService.TargetFileNameFor).
            Dim result = Regex.Replace(pattern, "#+", Function(m) counter.ToString(New String("0"c, m.Length)))
            result = result.Replace("{name}", baseName).
                                 Replace("{filename}", baseName).
                                 Replace("{ext}", extension.TrimStart("."c).ToLowerInvariant()).
                                 Replace("{width}", width).
                                 Replace("{height}", height).
                                 Replace("{camera}", camera).
                                 Replace("{make}", make).
                                 Replace("{model}", model).
                                 Replace("{iso}", iso).
                                 Replace("{aperture}", aperture).
                                 Replace("{focal}", focal)
            ' Dieselbe Kultur wie beim Import (LocalizationService.NameCulture): Monatsnamen in der
            ' Sprache der Region, Jahre immer gregorianisch. Vorher stand hier die Kultur des
            ' Prozesses, also unter Linux die SPRACHE statt LC_TIME, und unter Thai ein
            ' buddhistisches Jahr.
            result = Regex.Replace(result, "\{date:([^}]+)\}", Function(m)
                                                                   Try
                                                                       Return modified.ToString(m.Groups(1).Value, LocalizationService.NameCulture)
                                                                   Catch
                                                                       Return ""
                                                                   End Try
                                                               End Function)
            result = Regex.Replace(result, "\{datetaken:([^}]+)\}", Function(m)
                                                                        If Not dateTakenParsed Then Return ""
                                                                        Try
                                                                            Return dateTaken.ToString(m.Groups(1).Value, LocalizationService.NameCulture)
                                                                        Catch
                                                                            Return ""
                                                                        End Try
                                                                    End Function)

            ''' Kein automatisches Anhängen eines Zählers mehr, wenn das Muster kein #/### enthält -
            ''' der Nutzer kann bewusst ein rein datums-/EXIF-basiertes Muster ohne Zähler verwenden
            ''' (z.B. {datetaken:yyyyMMdd_HHmmss}), das pro Bild schon eindeutig genug ist. Echte
            ''' Namenskollisionen fängt die Duplikat-Prüfung in RebuildBatchRenamePreview ohnehin ab.
            If appendSourceExtension AndAlso
               String.IsNullOrEmpty(MediaFileTypes.KnownExtension(result)) AndAlso Not String.IsNullOrEmpty(extension) Then
                result &= extension
            End If
            ' Ein Dateiname, nicht nur ein Stamm: die Endung kleinschreiben, egal ob sie von der
            ' Quelle kommt (IMG_0001.JPG) oder im Muster steht.
            If appendSourceExtension Then result = MediaFileTypes.WithLowerCaseExtension(result)
            Return result
        End Function

        ''' <summary>Eine Ordnervorlage fuer ein Bild aufgeloest (TargetFolderTemplate). Stueck fuer
        ''' Stueck: {folder}, {pictures} und {home} setzen einen ganzen Pfad ein und werden nicht
        ''' entschaerft (ein Laufwerksbuchstabe "C:" ginge sonst verloren), {foldername} den Namen des
        ''' Bildordners, alles Uebrige geht durch ExpandTargetNamePattern und damit durch dieselben
        ''' Platzhalter und dieselbe Entschaerfung wie ein Dateiname, sodass kein Wert eine
        ''' Ordnerebene erfindet. Ein Stueck, das leer ausgeht (ein fehlendes Aufnahmedatum), faellt
        ''' weg. Ohne Platzhalter kommt der Text unveraendert zurueck.</summary>
        ''' <param name="sourceFolder">Der Ordner fuer {folder}, wenn er nicht der des Pfads ist
        ''' (eine Arbeitskopie vom Server liegt im Temp-Ordner).</param>
        Public Function ExpandTargetFolderTemplate(template As String, sourcePath As String,
                                                   Optional sourceFolder As String = Nothing) As String Implements IEditorHost.ExpandTargetFolderTemplate
            Dim text = If(template, "").Trim()
            If Not TargetFolderTemplate.HasPlaceholders(text) Then Return text
            Dim folder = If(sourceFolder, "")
            If folder.Length = 0 AndAlso Not String.IsNullOrEmpty(sourcePath) Then
                folder = If(IO.Path.GetDirectoryName(sourcePath), "")
            End If
            Dim folderName = SanitizeForFileName(IO.Path.GetFileName(folder.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)))
            Dim parts As New List(Of String)()
            Dim first = True
            For Each segment In TargetFolderTemplate.Segments(text)
                Dim value As String
                Select Case segment
                    Case "{folder}" : value = folder.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                    Case "{pictures}" : value = FolderRoots.PicturesFolder()
                    Case "{home}" : value = FolderRoots.HomeFolder()
                    Case Else
                        If segment.Contains("{"c) OrElse segment.Contains("#"c) Then
                            value = ExpandTargetNamePattern(segment.Replace("{foldername}", folderName), sourcePath, 1).Trim()
                        Else
                            value = segment
                        End If
                End Select
                ' Das erste leere Stueck ist die Wurzel eines absoluten Pfads ("/home/..."), jedes
                ' spaetere ein Platzhalter ohne Wert.
                If value.Length > 0 OrElse first Then parts.Add(value)
                first = False
            Next
            Return String.Join(IO.Path.DirectorySeparatorChar, parts)
        End Function

        ''' <summary>Ein relativer Zielordner liegt im Ordner des Bildes ("export" heisst der
        ''' Unterordner daneben), nicht im Arbeitsverzeichnis des Prozesses, das niemand kennt. Ein
        ''' absoluter bleibt, wie er ist.</summary>
        Public Shared Function AnchorTargetFolder(folder As String, sourceFolder As String) As String
            Dim text = If(folder, "").Trim()
            If text.Length = 0 OrElse IO.Path.IsPathRooted(text) OrElse String.IsNullOrWhiteSpace(sourceFolder) Then Return text
            Return IO.Path.Combine(sourceFolder, text)
        End Function

        Private Shared Function NormalizePath(path As String) As String
            If String.IsNullOrEmpty(path) Then Return ""
            Try
                Return IO.Path.GetFullPath(path).TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Catch
                Return path
            End Try
        End Function

        Private Shared Function NormalizeSaveAsFormat(value As String) As String
            Select Case If(value, "").Trim().ToUpperInvariant()
                Case "JPEG", "JPG"
                    Return "JPG"
                Case "PNG"
                    Return "PNG"
                Case "WEBP"
                    Return "WEBP"
                Case "JXL", "JPEGXL", "JPEG XL"
                    ' Ohne Encoder steht JPEG XL nicht in der Liste; eine gemerkte Vorgabe faellt
                    ' dann auf JPG, statt ein Format vorzuwaehlen, das es nicht gibt.
                    Return If(JxlEncodeService.IsAvailable, "JXL", "JPG")
                Case "TIFF", "TIF"
                    Return "TIFF"
                Case "FPX"
                    Return If(FpxService.Enabled, "FPX", "JPG")
                Case "PDF"
                    Return "PDF"
                Case "PSD"
                    Return "PSD"
                Case "DNG"
                    Return "DNG"
                Case "DNG LINEAR"
                    Return SaveAsDialogResult.LinearDngFormat
                Case Else
                    Return "JPG"
            End Select
        End Function

        ''' <summary>Setzt die Formatliste des Speichern-Dialogs. FPX (nicht-destruktives Projektformat) nur beim
        ''' Editor-"Speichern unter" anbieten, nicht beim Stapel-Konvertieren (dort gibt es keinen Ebenenstand).</summary>
        Private Sub SetDialogFormats(includeFpx As Boolean, Optional includeDng As Boolean = False)
            DialogFormatOptions.Clear()
            DialogFormatOptions.Add("JPG")
            DialogFormatOptions.Add("PNG")
            DialogFormatOptions.Add("WEBP")
            ' JPEG XL nur, wenn libjxl mit Encoder geladen ist - ein Format, das beim Klick scheitert,
            ' waere schlechter als keins. Wie TIFF immer als neue Datei.
            If JxlEncodeService.IsAvailable Then DialogFormatOptions.Add("JXL")
            ' TIFF mit 8 oder 16 Bit (Zeile Farbtiefe), siehe TiffWriterService. Immer als neue Datei,
            ' deshalb in beiden Dialogen.
            DialogFormatOptions.Add("TIFF")
            ' PDF in BEIDEN Dialogen: einzeln als druckfertige Datei speichern und stapelweise
            ' konvertieren (dort entsteht wie bei allen Formaten eine Zieldatei je Bild).
            DialogFormatOptions.Add("PDF")
            ' DNG ist ausschliesslich eine RAW-zu-RAW-Konvertierung. Es gehoert weder in den
            ' Export noch in "Speichern unter", da sichtbare Editor-Bearbeitungen darin nicht
            ' als gewoehnliches gerendertes Bild landen koennen.
            If includeDng Then DialogFormatOptions.Add("DNG")
            ' Daneben die lineare DNG aus eigenem Schreiber (LinearDngConversionService): ebenso nur
            ' aus RAW, ohne dnglab, auf Wunsch mit Objektivkorrektur und Entrauschen darin.
            If includeDng Then DialogFormatOptions.Add(SaveAsDialogResult.LinearDngFormat)
            ' PSD an derselben Bedingung wie FPX: es traegt den Ebenenstapel hinaus, und den gibt es
            ' nur beim Speichern aus dem Editor. Im Stapel-Konvertieren waere jede Datei einebnig.
            If includeFpx Then DialogFormatOptions.Add("PSD")
            If includeFpx AndAlso FpxService.Enabled Then DialogFormatOptions.Add("FPX")
        End Sub

        Private Shared Function CreateUniqueConflictName(path As String) As String
            Return IO.Path.GetFileName(CopyFileNames.UniqueCopyPath(path))
        End Function

        ''' <param name="beforeDelete">Läuft direkt nach der Rückfrage und VOR dem eigentlichen Löschen -
        ''' die Ansicht blendet die Elemente damit sofort aus, statt auf den Papierkorb zu warten. Ein
        ''' fehlgeschlagenes Löschen holt sie über den Abgleich in <paramref name="afterDelete"/> zurück.</param>
        Public Async Sub RequestDeletePaths(paths As IEnumerable(Of String), Optional afterDelete As Action = Nothing,
                                            Optional beforeDelete As Action = Nothing,
                                            Optional listFileNames As Boolean = False) Implements IViewerHost.RequestDeletePaths, IEditorHost.RequestDeletePaths
            ' Eine Ausnahme in einem Async Sub landet beim Dispatcher und beendet den Prozess. Der
            ' Ablauf steht deshalb in einer eigenen Funktion, und hier wird abgefangen.
            Try
                Await RequestDeletePathsCoreAsync(paths, afterDelete, beforeDelete, listFileNames)
            Catch ex As Exception
                DiagnosticLogService.LogException("Delete.RequestDeletePaths", ex)
            End Try
        End Sub

        ''' <summary>Der Text, wenn nichts geloescht werden darf: je Grund ein eigener Satz, bei
        ''' gemischter Auswahl alle beteiligten Gruende untereinander.</summary>
        Friend Shared Function DeleteDenialMessage(reasons As IEnumerable(Of FileOperationDenial)) As String
            Dim lines As New List(Of String)()
            For Each reason In reasons.Distinct()
                Select Case reason
                    Case FileOperationDenial.UnreachableVolume
                        lines.Add(LocalizationService.T("Das Laufwerk oder die Netzfreigabe dieser Dateien ist gerade nicht erreichbar. Löschen geht erst, wenn es wieder verbunden ist."))
                    Case FileOperationDenial.HiddenOrTrash
                        lines.Add(LocalizationService.T("Diese Dateien liegen in einem versteckten Ordner oder im Papierkorb. Dort löscht FerrumPix nichts."))
                    Case FileOperationDenial.SystemFolder
                        lines.Add(LocalizationService.T("Diese Dateien liegen in einem Ordner des Systems. Dort löscht FerrumPix nie etwas, auch nicht mit erlaubten Dateioperationen außerhalb des persönlichen Ordners."))
                    Case FileOperationDenial.OutsidePersonalFolder
                        lines.Add(LocalizationService.T("Diese Dateien liegen außerhalb des persönlichen Ordners. FerrumPix löscht dort nichts. Erlauben lässt sich das unter Einstellungen, Allgemein, Dateioperationen außerhalb des persönlichen Ordners erlauben."))
                    Case FileOperationDenial.OutsideFolderRoots
                        lines.Add(LocalizationService.T("Diese Dateien liegen außerhalb der freigegebenen Fotoordner. FerrumPix löscht dort nichts."))
                    Case FileOperationDenial.ProtectedFolder
                        lines.Add(LocalizationService.T("Dieser Ordner ist geschützt, etwa der persönliche Ordner, der Bilderordner oder ein Laufwerk oder eine Netzfreigabe selbst. FerrumPix löscht ihn nicht, nur was darin liegt."))
                End Select
            Next
            Return String.Join(Environment.NewLine & Environment.NewLine, lines)
        End Function

        ''' <summary>Warum sich die Pfade nicht umbenennen lassen, je Grund einmal. Leer, wenn keiner gesperrt ist;
        ''' eine Datei, die es nicht mehr gibt, zaehlt nicht. Die Bedingungen sind dieselben wie beim Loeschen
        ''' (<see cref="FileOperationPolicy.CanRename"/>), deshalb auch die Gruende.</summary>
        Friend Shared Function RenameDenialMessage(paths As IEnumerable(Of String)) As String
            Dim all = paths.ToList()
            Dim denied = all.Select(Function(p) FileOperationPolicy.GetDeleteDenial(p)).
                             Where(Function(r) r <> FileOperationDenial.None AndAlso r <> FileOperationDenial.Missing).ToList()
            If denied.Count = 0 Then Return ""
            Dim lines As New List(Of String)()
            If all.Count > 1 Then lines.Add(String.Format(LocalizationService.T("{0} von {1} Dateien sind gesperrt."), denied.Count, all.Count))
            For Each reason In denied.Distinct()
                Select Case reason
                    Case FileOperationDenial.UnreachableVolume
                        lines.Add(LocalizationService.T("Das Laufwerk oder die Netzfreigabe ist gerade nicht erreichbar. Umbenennen geht erst, wenn es wieder verbunden ist."))
                    Case FileOperationDenial.HiddenOrTrash
                        lines.Add(LocalizationService.T("In versteckten Ordnern und im Papierkorb benennt FerrumPix nichts um."))
                    Case FileOperationDenial.SystemFolder
                        lines.Add(LocalizationService.T("In Ordnern des Systems benennt FerrumPix nie etwas um."))
                    Case FileOperationDenial.OutsidePersonalFolder
                        lines.Add(LocalizationService.T("Außerhalb des persönlichen Ordners benennt FerrumPix nichts um. Erlauben lässt sich das unter Einstellungen, Allgemein, Dateioperationen außerhalb des persönlichen Ordners erlauben."))
                    Case FileOperationDenial.OutsideFolderRoots
                        lines.Add(LocalizationService.T("Außerhalb der freigegebenen Fotoordner benennt FerrumPix nichts um."))
                    Case FileOperationDenial.ProtectedFolder
                        lines.Add(LocalizationService.T("Dieser Ordner ist geschützt. FerrumPix benennt ihn nicht um."))
                End Select
            Next
            Return String.Join(Environment.NewLine & Environment.NewLine, lines)
        End Function

        ''' <summary>Meldet, was sich von <paramref name="paths"/> nicht umbenennen laesst und warum. Ohne gesperrte
        ''' Datei geschieht nichts.</summary>
        Friend Async Function ReportRenameDenialAsync(paths As IEnumerable(Of String)) As Task
            Dim message = RenameDenialMessage(paths)
            If message.Length > 0 Then Await ShowMessageAsync(LocalizationService.T("Umbenennen nicht möglich"), message)
        End Function

        Private Async Function RequestDeletePathsCoreAsync(paths As IEnumerable(Of String), afterDelete As Action,
                                                           beforeDelete As Action,
                                                           Optional listFileNames As Boolean = False) As Task
            Dim angefragt = If(paths, Enumerable.Empty(Of String)()).ToList()
            ' LIVE PHOTO: Bild und Film gehen zusammen, wer auch immer loescht (Galerie, Betrachter,
            ' Editor) und ob Stapel eingeschaltet sind oder nicht. Hier und nicht bei den Aufrufern,
            ' aus demselben Grund wie das Abraeumen der Galerie weiter unten. Vor der Rueckfrage,
            ' damit sie die Zahl nennt, die wirklich geht. Liest Ordner und im Zweifel Dateien,
            ' deshalb im Hintergrund.
            Dim requested = angefragt
            angefragt = Await Task.Run(Function() LivePhotoService.WithPartners(requested))
            Dim pathList = angefragt.
                Where(Function(p) Not String.IsNullOrEmpty(p) AndAlso (IO.File.Exists(p) OrElse IO.Directory.Exists(p))).
                Where(Function(p) FileOperationPolicy.CanDelete(p)).
                Distinct(PathIdentity.Comparer).
                ToList()
            If pathList.Count = 0 Then
                ' Ein wortloser Abbruch ist die schlimmste Sorte: der Nutzer bestaetigt nichts, es
                ' passiert nichts, und niemand erfaehrt warum. Der Grund steht im Log UND in der
                ' Meldung - beim Nutzerbefund lagen die Bilder im Systempapierkorb,
                ' und dort ist Loeschen zu Recht gesperrt. Die Meldung nennt den GRUND, den
                ' FileOperationPolicy unterscheidet: der Hinweis auf die Einstellung steht nur
                ' dort, wo sie auch hilft.
                Dim reasons As New List(Of FileOperationDenial)()
                For Each p In angefragt
                    Dim reason = FileOperationPolicy.GetDeleteDenial(p)
                    DiagnosticLogService.LogAlways("Delete", $"uebergangen: {p} - {reason}")
                    If reason <> FileOperationDenial.None AndAlso reason <> FileOperationDenial.Missing AndAlso
                       Not reasons.Contains(reason) Then reasons.Add(reason)
                Next
                If reasons.Count > 0 Then
                    Await ShowMessageAsync(LocalizationService.T("Löschen nicht möglich"), DeleteDenialMessage(reasons))
                End If
                Return
            End If

            Dim settings = AppSettingsService.Load()
            Dim useTrash = Not settings.DeleteSkipTrash
            Dim skipConfirmation = settings.DeleteSkipConfirmation

            If Not skipConfirmation Then
                Dim verb = If(useTrash, LocalizationService.T("in den Papierkorb verschieben"),
                                        LocalizationService.T("endgültig löschen"))
                Dim message = If(pathList.Count = 1,
                                 $"{IO.Path.GetFileName(pathList(0))} {verb}?",
                                 String.Format(LocalizationService.T("{0} Elemente {1}?"), pathList.Count, verb))
                ' Auf Wunsch stehen die Namen darunter, je Zeile einer: wer aus einer Gruppe des
                ' Ordnervergleichs die uebrigen Bilder loescht, soll sehen, welche es sind. Mit dem
                ' Namen des Ordners davor: dort tragen alle Dateien denselben Namen.
                If listFileNames AndAlso pathList.Count > 1 Then
                    message &= Environment.NewLine & Environment.NewLine &
                               String.Join(Environment.NewLine, pathList.Select(
                                   Function(p) IO.Path.Combine(If(IO.Path.GetFileName(IO.Path.GetDirectoryName(p)), ""),
                                                               IO.Path.GetFileName(p))))
                End If
                ' Mit einer RAW oder PSD gehen ihre zusaetzlichen Varianten: sie stehen alle in der
                ' einen Begleitdatei, die mit der Datei geloescht wird. Das soll niemand erst
                ' danach merken.
                Dim variantCount = Await Task.Run(Function() pathList.
                    Where(Function(p) IO.File.Exists(p) AndAlso RawSidecarService.IsReadOnlyFormat(p)).
                    Sum(Function(p) RawSidecarService.ReadVariants(p).Count))
                If variantCount > 0 Then
                    message &= Environment.NewLine & Environment.NewLine &
                               String.Format(LocalizationService.T("{0} Variante(n) werden mit gelöscht."), variantCount)
                End If
                Dim confirmText = If(useTrash, "In den Papierkorb", "Löschen")
                If Not Await ShowDeleteConfirmAsync("Löschen", message, Not useTrash, confirmText, "Abbrechen") Then Return
            End If

            Viewer.ReleaseCurrentImageIfAny(pathList)
            ' DER EDITOR MIT UNGESPEICHERTER BEARBEITUNG gibt sein Bild erst frei, wenn die Datei
            ' wirklich weg ist. Die Freigabe wirft Vorschauquelle und Temp-Ordner weg, und zurueck
            ' kommt man danach nur ueber ein neues Oeffnen, das Bearbeitung und Verlauf zuruecksetzt.
            ' Scheitert das Loeschen (Papierkorb nicht erreichbar, keine Rechte), bleibt so der
            ' ungespeicherte Stand erhalten.
            Dim editorKeepsEdits = Editor IsNot Nothing AndAlso Editor.HasUnsavedChanges AndAlso
                                   Not String.IsNullOrEmpty(Editor.CurrentImagePath) AndAlso
                                   pathList.Any(Function(p) String.Equals(p, Editor.CurrentImagePath, PathIdentity.Comparison))
            Await CatalogInputQueue.WhenIdleAsync()
            If Not editorKeepsEdits Then Editor?.ReleaseCurrentImageIfAny(pathList)

            beforeDelete?.Invoke()

            ' Pro Element abfangen, damit ein einzelner Fehler (z.B. Papierkorb nicht verfügbar) den Rest
            ' nicht abbricht und die Ansicht trotzdem aktualisiert wird.
            ' Im Hintergrund: "gio trash" ist ein eigener Prozess je Datei - auf dem UI-Thread stand das
            ' Fenster so lange still, und die Ansicht konnte das Ausblenden gar nicht erst zeigen.
            Dim notTrashed As New List(Of TrashRefusal)()
            Dim failures = Await Task.Run(Function() DeletePathsCollecting(pathList, useTrash, notTrashed))
            DiagnosticLogService.LogAlways("Delete", $"{pathList.Count} Element(e), Papierkorb={useTrash}, Fehler={failures.Count}, nicht im Papierkorb={notTrashed.Count}")

            ' DER PAPIERKORB NIMMT ES NICHT: den Grund des Systems zeigen und fragen, ob stattdessen
            ' endgültig gelöscht werden soll. Gefragt wird immer, auch wenn die Rückfrage vor dem
            ' Löschen abgeschaltet ist: zugestimmt wurde dem Papierkorb, nicht dem endgültigen Löschen.
            If notTrashed.Count > 0 Then
                For Each refusal In notTrashed
                    DiagnosticLogService.LogAlways("Delete", $"Papierkorb abgelehnt: {refusal.Path} - {If(refusal.Reason.Length = 0, "ohne Angabe", refusal.Reason)}")
                Next
                If Await ShowDeleteConfirmAsync("Papierkorb nicht verfügbar", TrashRefusalQuestion(notTrashed), True, "Endgültig löschen", "Abbrechen") Then
                    Dim refusedPaths = notTrashed.Select(Function(r) r.Path).ToList()
                    Dim permanentFailures = Await Task.Run(Function() DeletePathsCollecting(refusedPaths, False, Nothing))
                    DiagnosticLogService.LogAlways("Delete", $"{refusedPaths.Count} Element(e) nach abgelehntem Papierkorb endgültig, Fehler={permanentFailures.Count}")
                    failures.AddRange(permanentFailures)
                End If
            End If

            ' AUS DER GALERIE NEHMEN, WER AUCH IMMER GELOESCHT HAT. Hier und nicht bei den drei
            ' Aufrufern: die Galerie raeumte bisher nur ihre EIGENE Loeschung ab, und der Betrachter
            ' kannte nur seinen Filmstreifen. In einer Ordneransicht fiel das nicht auf, weil der
            ' Ruecksprung den Ordner neu einliest; in einer Suchansicht gibt es weder Neueinlesen
            ' noch Ordnerbeobachter - dort stand das geloeschte Bild danach weiter in der Galerie
            ' (Nutzerbefund).
            '
            ' Nur, was WIRKLICH weg ist: was sich nicht loeschen liess, bleibt stehen, statt aus der
            ' Ansicht zu verschwinden und beim naechsten Einlesen wieder aufzutauchen.
            Dim reallyGone = pathList.Where(Function(p) Not IO.File.Exists(p) AndAlso Not IO.Directory.Exists(p)).ToList()
            If reallyGone.Count > 0 Then Gallery?.RemovePathsFromCurrentView(reallyGone)
            If editorKeepsEdits AndAlso reallyGone.Count > 0 Then Editor?.ReleaseCurrentImageIfAny(reallyGone)

            afterDelete?.Invoke()

            If failures.Count > 0 Then
                Dim title = If(useTrash, LocalizationService.T("In den Papierkorb fehlgeschlagen"),
                                         LocalizationService.T("Löschen fehlgeschlagen"))
                Await ShowMessageAsync(title, String.Join(Environment.NewLine, failures))
            End If
        End Function

        ''' <summary>Ein Element, das der Papierkorb des Systems nicht genommen hat, mit dem Grund,
        ''' den das System nennt (leer, wenn es keinen nennt).</summary>
        Friend NotInheritable Class TrashRefusal
            Public Property Path As String = ""
            Public Property Reason As String = ""
        End Class

        ''' <summary>Der Papierkorb hat ein Element abgelehnt. Eigene Ausnahme, damit der Aufrufer
        ''' diesen Fall von jedem anderen Fehler beim Löschen trennen und nachfragen kann.</summary>
        Private NotInheritable Class TrashRefusedException
            Inherits IOException

            Public Sub New(reason As String)
                MyBase.New(If(reason, ""))
            End Sub
        End Class

        ''' <summary>Löscht die Elemente nacheinander und sammelt, was nicht ging. Läuft auf einem
        ''' Hintergrundfaden. Was der Papierkorb ablehnt, kommt nach <paramref name="notTrashed"/>
        ''' und nicht in die Fehlerliste; darüber entscheidet erst die Rückfrage.</summary>
        Private Function DeletePathsCollecting(paths As IReadOnlyList(Of String), useTrash As Boolean,
                                               notTrashed As List(Of TrashRefusal)) As List(Of String)
            Dim errors As New List(Of String)()
            ' Ueber geteilte Stamm-XMP entscheidet erst das Ende des
            ' Stapels, mit frisch gelesenem Ordner (RawSidecarService.BatchScope).
            Using batch = RawSidecarService.BatchScope()
                For Each itemPath In paths
                    Try
                        DeletePath(itemPath, useTrash)
                    Catch ex As TrashRefusedException When notTrashed IsNot Nothing
                        notTrashed.Add(New TrashRefusal With {.Path = itemPath, .Reason = ex.Message})
                    Catch ex As Exception
                        errors.Add($"{IO.Path.GetFileName(itemPath)}: {ex.Message}")
                    End Try
                Next
                Dim leftover = batch.Finish()
                If leftover.Count > 0 Then
                    errors.Add(String.Format(LocalizationService.T("Die Datei wurde entfernt, aber diese Begleitdateien blieben zurück: {0}"),
                                             String.Join(", ", leftover)))
                End If
            End Using
            Return errors
        End Function

        ''' <summary>Der Text der Rückfrage nach einem abgelehnten Papierkorb: was nicht ging, die
        ''' Gründe des Systems (jeder einmal, höchstens drei) und die Frage nach dem endgültigen
        ''' Löschen.</summary>
        Friend Shared Function TrashRefusalQuestion(notTrashed As IReadOnlyList(Of TrashRefusal)) As String
            Dim lines As New List(Of String)()
            If notTrashed.Count = 1 Then
                lines.Add(String.Format(LocalizationService.T("{0} ließ sich nicht in den Papierkorb verschieben."),
                                        IO.Path.GetFileName(notTrashed(0).Path)))
            Else
                lines.Add(String.Format(LocalizationService.T("{0} Elemente ließen sich nicht in den Papierkorb verschieben."),
                                        notTrashed.Count))
            End If
            lines.AddRange(notTrashed.Select(Function(r) r.Reason).
                               Where(Function(reason) Not String.IsNullOrWhiteSpace(reason)).
                               Distinct(StringComparer.Ordinal).
                               Take(3))
            lines.Add("")
            lines.Add(LocalizationService.T("Stattdessen endgültig löschen? Das lässt sich nicht rückgängig machen."))
            Return String.Join(Environment.NewLine, lines)
        End Function

        Private Sub DeletePath(itemPath As String, useTrash As Boolean)
            If String.IsNullOrEmpty(itemPath) Then Return
            CatalogFileBatch.SettleUnder(itemPath)

            If useTrash Then
                ' Ob es eine DATEI war, vorher festhalten: danach ist sie weg und laesst sich nicht
                ' mehr fragen. Ein Ordner hat keine Begleitdateien. "Urlaub.xmp" neben dem Ordner
                ' Urlaub gehoert zu Urlaub.cr2 und darf nicht mit in den Papierkorb.
                Dim isFile = IO.File.Exists(itemPath)
                ' Bewusst KEIN stiller Rückfall auf dauerhaftes Löschen, wenn der Papierkorb scheitert -
                ' das wäre die gefährliche Überraschung, die dieser Schalter gerade verhindern soll.
                ' Der Aufrufer zeigt den Grund und fragt.
                Dim reason As String = Nothing
                If Not TrashService.MoveToTrash(itemPath, reason) Then
                    Throw New TrashRefusedException(reason)
                End If
                If isFile Then ReportFailedCompanionDeletion(RawSidecarService.AccompanyDelete(itemPath, useTrash:=True))
                Return
            End If

            If IO.File.Exists(itemPath) Then
                IO.File.Delete(itemPath)
                LibraryService.Instance.ForgetImportPath(itemPath)
                ImageItem.ForgetRetainedThumbnails(itemPath)
                ReportFailedCompanionDeletion(RawSidecarService.AccompanyDelete(itemPath, useTrash:=False))
            ElseIf IO.Directory.Exists(itemPath) Then
                IO.Directory.Delete(itemPath, True)
                LibraryService.Instance.ForgetImportPath(itemPath)
                ' Endgueltig weg: Katalogzeilen und Kacheln gehen mit, sonst stuende der Ordner
                ' danach als "nicht mehr vorhanden" im Baum. Der Weg in den Papierkorb oben
                ' behaelt beides, der Ordner kann zurueckkommen (TrashedFolders).
                GalleryViewModel.ForgetDeletedFolder(itemPath)
            End If
        End Sub

        Private Shared Sub ReportFailedCompanionDeletion(failed As List(Of String))
            If failed Is Nothing OrElse failed.Count = 0 Then Return
            Throw New IOException(String.Format(LocalizationService.T("Die Datei wurde entfernt, aber diese Begleitdateien blieben zurück: {0}"),
                                                String.Join(", ", failed)))
        End Sub

        ''' <summary>Laedt die Vorschaubilder EINER Datei in allen drei Ansichten neu: Galerie-Kacheln
        ''' und die Filmstreifen von Viewer und Editor.
        '''
        ''' Gebraucht, wenn sich das ANGEZEIGTE Bild aendert, ohne dass die Datei angefasst wird -
        ''' bislang genau ein Fall: die Drehung einer RAW/PSD landet im .fpxmp-Sidecar. Bewusst hier
        ''' und nicht je Ansicht: Viewer und Editor koennen beide einen Sidecar schreiben, und die
        ''' erste Fassung hatte in genau dieser Doppelung den Editor-Fall vergessen
        ''' ("auch bei Thumbnails wird nicht korrekt gedreht").</summary>
        Public Sub ReloadThumbnailsForFile(path As String) Implements IViewerHost.ReloadThumbnailsForFile, IEditorHost.ReloadThumbnailsForFile
            If String.IsNullOrWhiteSpace(path) Then Return
            Gallery?.RefreshThumbnailFor(path)
            ImageItem.ReloadThumbnailsFor(Viewer?.FilmstripItems, path)
            ImageItem.ReloadThumbnailsFor(Editor?.FilmstripItems, path)
        End Sub

        ''' Bei Dateien (nicht Ordnern) wird nur der Basisname ohne Endung im Eingabefeld angezeigt -
        ''' die Endung wird nach der Eingabe automatisch wieder angehängt, damit sie beim Umbenennen
        ''' nicht versehentlich mit überschrieben/entfernt werden kann.
        Public Async Sub RequestRenamePath(itemPath As String, Optional afterRename As Action(Of String) = Nothing,
                                           Optional pairPartner As String = Nothing) Implements IViewerHost.RequestRenamePath, IEditorHost.RequestRenamePath
            If String.IsNullOrEmpty(itemPath) Then Return
            If Not FileOperationPolicy.CanRename(itemPath) Then
                Await ReportRenameDenialAsync({itemPath})
                Return
            End If
            If pairPartner IsNot Nothing AndAlso Not IO.File.Exists(pairPartner) Then pairPartner = Nothing
            If pairPartner IsNot Nothing AndAlso Not FileOperationPolicy.CanRename(pairPartner) Then
                Await ReportRenameDenialAsync({pairPartner})
                Return
            End If
            If Not (IO.File.Exists(itemPath) OrElse IO.Directory.Exists(itemPath)) Then Return
            Dim oldName = IO.Path.GetFileName(itemPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar))
            Dim isDirectory = IO.Directory.Exists(itemPath)
            ' Die Endung wird kleingeschrieben wieder angehaengt, wie bei jedem neu vergebenen Namen.
            Dim extension = If(isDirectory, "", IO.Path.GetExtension(oldName).ToLowerInvariant())
            Dim baseName = If(isDirectory, oldName, IO.Path.GetFileNameWithoutExtension(oldName))
            ' ERST uebersetzen, dann die Endung anhaengen: "Neuen Namen eingeben (.nef)" hat keinen
            ' Schluessel, und ShowInputAsync uebersetzt nur, was es wortgleich findet.
            Dim prompt = LocalizationService.T("Neuen Namen eingeben")
            Dim promptMessage = If(String.IsNullOrEmpty(extension), prompt, $"{prompt} ({extension})")
            Dim newBaseName = Await ShowInputAsync(AppDialogKind.Rename, "Umbenennen", promptMessage, baseName, "Umbenennen", "Abbrechen")
            If String.IsNullOrWhiteSpace(newBaseName) OrElse String.Equals(newBaseName, baseName, StringComparison.Ordinal) Then Return
            Dim newName = newBaseName & extension
            Await CatalogInputQueue.WhenIdleAsync()

            Dim errorMessage As String = Nothing
            Try
                If HasInvalidFileNameChars(newName) Then Throw New IOException("Der Name enthält ungültige Zeichen.")
                Dim parent = IO.Path.GetDirectoryName(itemPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar))
                If String.IsNullOrEmpty(parent) Then Return
                Dim target = IO.Path.Combine(parent, newName)
                If CaseOnlyRename.IsTaken(itemPath, target) Then Throw New IOException("Ein Element mit diesem Namen existiert bereits.")
                If pairPartner IsNot Nothing AndAlso IO.File.Exists(itemPath) Then
                    Dim renames = Await Task.Run(Function() PairRenames(itemPath, target, pairPartner))
                    Await Gallery.RenameTogetherAsync(renames)
                    afterRename?.Invoke(target)
                    Return
                End If
                If IO.File.Exists(itemPath) Then
                    GalleryViewModel.ThrowIfTargetSidecarConflict(itemPath, target, replaceConfirmed:=False)
                    ' LIVE PHOTO: Bild und Film tragen denselben Stamm, daran haengt das Paar. Die
                    ' andere Haelfte bekommt deshalb den neuen Stamm mit. Gefragt wird VOR dem
                    ' Umbenennen (danach passt der Stamm nicht mehr), und ist ihr neuer Name schon
                    ' vergeben, wird gar nichts umbenannt.
                    Dim livePartner = Await Task.Run(Function() LivePhotoService.FindPartnerPath(itemPath))
                    Dim livePartnerTarget = If(livePartner Is Nothing, Nothing, LivePhotoService.PartnerTargetFor(livePartner, target))
                    If livePartnerTarget IsNot Nothing AndAlso CaseOnlyRename.IsTaken(livePartner, livePartnerTarget) Then
                        Throw New IOException(String.Format(
                            LocalizationService.T("Zu diesem Live Photo gehört {0}. Der Name {1} ist dafür schon vergeben."),
                            IO.Path.GetFileName(livePartner), IO.Path.GetFileName(livePartnerTarget)))
                    End If
                    Viewer.ReleaseCurrentImageIfAny({itemPath})
                    Editor.ReleaseCurrentImageIfAny({itemPath}, renaming:=True)
                    Dim failed As List(Of String)
                    Using closingHold = GpuShutdownService.TryEnter()
                        If closingHold Is Nothing Then Return
                        Using CatalogFileBatch.HoldMoving(itemPath)
                            CaseOnlyRename.Rename(itemPath, target)
                            failed = RawSidecarService.AccompanyMove(itemPath, target)
                            LibraryService.Instance.MoveEverythingForPath(itemPath, target)
                        End Using
                        ' Traegt die andere Haelfte den neuen Stamm schon ("img.heic" zu "IMG.mov"), ist fuer
                        ' sie nichts zu tun.
                        If livePartner IsNot Nothing AndAlso Not String.Equals(livePartner, livePartnerTarget, StringComparison.Ordinal) Then
                            Try
                                GalleryViewModel.ThrowIfTargetSidecarConflict(livePartner, livePartnerTarget, replaceConfirmed:=False)
                                Using CatalogFileBatch.HoldMoving(livePartner)
                                    CaseOnlyRename.Rename(livePartner, livePartnerTarget)
                                    failed.AddRange(RawSidecarService.AccompanyMove(livePartner, livePartnerTarget))
                                    LibraryService.Instance.MoveEverythingForPath(livePartner, livePartnerTarget)
                                End Using
                            Catch ex As Exception
                                ' Die Datei selbst IST umbenannt; die Haelfte, die nicht mitkam, steht in
                                ' der Warnung, wie eine liegen gebliebene Begleitdatei.
                                DiagnosticLogService.LogException("Rename.LivePartner", ex)
                                failed.Add(livePartner)
                            End Try
                        End If
                    End Using
                    afterRename?.Invoke(target)
                    ' Die Datei IST umbenannt. Eine liegen gebliebene Begleitdatei gehoert deshalb in
                    ' die Warnung des Fensters und nicht in "Umbenennen fehlgeschlagen": das lud dazu
                    ' ein, eine gelungene Umbenennung noch einmal oder von Hand zurueck zu machen.
                    If failed.Count > 0 Then
                        ReportFileWarning(LocalizationService.T("Begleitdatei konnte nicht geschrieben werden") & ": " & String.Join(", ", failed))
                    End If
                    Return
                Else
                    ' Bis die Ordnerregeln nachgezogen sind, gelten sie an beiden Namen.
                    Using closingHold = GpuShutdownService.TryEnter(), guard = UserAccountService.GuardFolderMove(itemPath, target),
                          moving = CatalogFileBatch.HoldMoving(itemPath)
                        If closingHold Is Nothing Then Return
                        CaseOnlyRename.Rename(itemPath, target)
                        ' Katalog und Kacheln hängen am PFAD. Ohne diesen Schritt verlor jedes Umbenennen
                        ' Bewertung, Etikett, Stichwörter und Personen, und der ganze Ordner wurde neu
                        ' gerechnet - siehe LibraryService.MoveEverythingForPath.
                        LibraryService.Instance.MoveEverythingForPath(itemPath, target)
                    End Using
                End If
                afterRename?.Invoke(target)
            Catch ex As Exception
                errorMessage = ex.Message
            End Try
            If errorMessage IsNot Nothing Then Await ShowMessageAsync(LocalizationService.T("Umbenennen fehlgeschlagen"), errorMessage)
        End Sub

        ''' <summary>Was ein RAW+JPEG-Paar beim Umbenennen bewegt: beide Dateien und die Filme ihrer
        ''' Live Photos. Liest Ordner und im Zweifel Dateien: im Hintergrund rufen.</summary>
        Private Shared Function PairRenames(itemPath As String, target As String, pairPartner As String) As List(Of (Source As String, Target As String))
            Dim renames As New List(Of (Source As String, Target As String)) From {
                (itemPath, target), (pairPartner, ImageStackService.PairTargetFor(pairPartner, target))}
            For Each pair In renames.ToList()
                Dim film = LivePhotoService.FindPartnerPath(pair.Source)
                If film Is Nothing OrElse renames.Any(Function(r) PathIdentity.AreSame(r.Source, film)) Then Continue For
                renames.Add((film, LivePhotoService.PartnerTargetFor(film, pair.Target)))
            Next
            Return renames
        End Function

        ''' Entfernt Zeichen aus einem eingesetzten Platzhalterwert (z.B. Kameramodell), die in
        ''' Dateinamen nicht erlaubt sind - der übrige Wert (Muster, Zähler, etc.) wird bereits
        ''' separat über HasInvalidFileNameChars in der Vorschau geprüft.
        Private Shared Function SanitizeForFileName(value As String) As String
            If String.IsNullOrEmpty(value) Then Return ""
            Dim invalidChars = IO.Path.GetInvalidFileNameChars()
            Dim builder As New Text.StringBuilder(value.Length)
            For Each c In value
                If Array.IndexOf(invalidChars, c) < 0 Then builder.Append(c)
            Next
            Return builder.ToString()
        End Function

        Private Shared Function HasInvalidFileNameChars(fileName As String) As Boolean
            If String.IsNullOrEmpty(fileName) Then Return True
            If fileName.IndexOf(IO.Path.DirectorySeparatorChar) >= 0 OrElse
               fileName.IndexOf(IO.Path.AltDirectorySeparatorChar) >= 0 Then Return True

            Dim invalidChars = IO.Path.GetInvalidFileNameChars()
            Return invalidChars IsNot Nothing AndAlso invalidChars.Length > 0 AndAlso fileName.IndexOfAny(invalidChars) >= 0
        End Function

#Region "Drucken"

        ' Der Druckdialog hängt - anders als der Collage-Dialog - am MainWindowViewModel, weil er
        ' aus allen drei Modi (Galerie, Betrachter, Editor) geöffnet wird. Aufbau ansonsten genau
        ' wie der Collage-Dialog: Overlay-View mit Live-Vorschau, entprellt und mit Request-ID
        ' gegen veraltete Ergebnisse abgesichert.

        Private _isPrintDialogOpen As Boolean
        Private _printPaths As New List(Of String)()
        Private _printTitle As String = ""
        Private _printPreviewImage As Avalonia.Media.Imaging.Bitmap
        Private _printPreviewRequestId As Integer
        Private _printPreviewTimer As DispatcherTimer
        ''' Temporär gerenderte Datei (Editor-Bearbeitungsstand), die nach dem Dialog wieder weg muss.
        Private _printTempFile As String

        Private _printPageSize As String = "A4"
        Private _printLandscape As Boolean
        Private _printMarginMm As Double = 10
        Private _printFitMode As String = "Fit"
        Private _printImagesPerPage As Integer = 1
        Private _printShowCaption As Boolean
        Private _printBorderless As Boolean
        Private _printCopies As Integer = 1

        ''' Logikschlüssel, NIE der übersetzte Anzeigetext - sonst bricht die Auswahl in jeder
        ''' anderen Sprache. Die View zeigt sie über PrintPageSizeDisplay/... übersetzt an.
        Public ReadOnly Property PrintPageSizeOptions As New ObservableCollection(Of String) From {"A4", "A3", "A5", "Letter", "Legal"}

        Public Property IsPrintDialogOpen As Boolean
            Get
                Return _isPrintDialogOpen
            End Get
            Set
                Me.RaiseAndSetIfChanged(_isPrintDialogOpen, value)
                ' Die Bilder der Vorschau gehoeren nur dem offenen Dialog.
                If Not value Then PreviewImageCache.Clear()
            End Set
        End Property

        Public Property PrintPreviewImage As Avalonia.Media.Imaging.Bitmap
            Get
                Return _printPreviewImage
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printPreviewImage, value)
            End Set
        End Property

        Public Property PrintPageSize As String
            Get
                Return _printPageSize
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printPageSize, If(value, "A4"))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        Public Property PrintLandscape As Boolean
            Get
                Return _printLandscape
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printLandscape, value)
                Me.RaisePropertyChanged(NameOf(IsPrintPortrait))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        ''' Für die Segment-Schalter „Hoch"/„Quer" in der View.
        Public ReadOnly Property IsPrintPortrait As Boolean
            Get
                Return Not _printLandscape
            End Get
        End Property

        Public Property PrintMarginMm As Double
            Get
                Return _printMarginMm
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printMarginMm, Math.Max(0, Math.Min(50, value)))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        Public Property PrintFitMode As String
            Get
                Return _printFitMode
            End Get
            Set
                Dim v = If(String.Equals(value, "Fill", StringComparison.OrdinalIgnoreCase), "Fill", "Fit")
                Me.RaiseAndSetIfChanged(_printFitMode, v)
                Me.RaisePropertyChanged(NameOf(IsPrintFitModeFit))
                Me.RaisePropertyChanged(NameOf(IsPrintFitModeFill))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        Public ReadOnly Property IsPrintFitModeFit As Boolean
            Get
                Return String.Equals(_printFitMode, "Fit", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsPrintFitModeFill As Boolean
            Get
                Return String.Equals(_printFitMode, "Fill", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public Property PrintImagesPerPage As Integer
            Get
                Return _printImagesPerPage
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printImagesPerPage, value)
                RaisePrintPerPageChanged()
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        ''' Die Bildunterschrift ergibt nur im Kontaktabzug Sinn - bei einem Bild pro Seite
        ''' verdeckt sie nur das Motiv.
        Public ReadOnly Property IsPrintContactSheet As Boolean
            Get
                Return _printImagesPerPage > 1
            End Get
        End Property

        ' Aktiv-Zustand der Rasterschalter. Einzelne Boolesche statt eines Converters - dasselbe
        ' Vorgehen wie IsCollageGridMode/IsCollageHeroMode im Collage-Dialog.
        Public ReadOnly Property IsPrintPerPage1 As Boolean
            Get
                Return _printImagesPerPage <= 1
            End Get
        End Property

        Public ReadOnly Property IsPrintPerPage4 As Boolean
            Get
                Return _printImagesPerPage = 4
            End Get
        End Property

        Public ReadOnly Property IsPrintPerPage9 As Boolean
            Get
                Return _printImagesPerPage = 9
            End Get
        End Property

        Public ReadOnly Property IsPrintPerPage16 As Boolean
            Get
                Return _printImagesPerPage = 16
            End Get
        End Property

        Public Property PrintShowCaption As Boolean
            Get
                Return _printShowCaption
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printShowCaption, value)
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        ''' <summary>Randlos drucken: Rand 0 und Seite füllen. Die zuletzt gewählten Werte für Rand
        ''' und Skalierung bleiben im ViewModel stehen (PrintOptions entscheidet erst beim Zeichnen) -
        ''' beim Abschalten steht wieder das da, was der Nutzer vorher eingestellt hatte.</summary>
        Public Property PrintBorderless As Boolean
            Get
                Return _printBorderless
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printBorderless, value)
                Me.RaisePropertyChanged(NameOf(CanEditPrintPageFit))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        ''' <summary>Rand und Skalierung sind bei „randlos" wirkungslos - die Bedienelemente werden
        ''' deshalb ausgegraut statt still ignoriert zu werden.</summary>
        Public ReadOnly Property CanEditPrintPageFit As Boolean
            Get
                Return Not _printBorderless
            End Get
        End Property

        ''' <summary>Wie oft dasselbe Bild gedruckt wird. Zusammen mit „Bilder pro Seite" ergibt das
        ''' den Wunschfall „ein Bild 4x auf einer Seite". Nur bei Einzelauswahl sichtbar - bei mehreren
        ''' Bildern wäre unklar, ob sich die Zahl auf die Auswahl oder auf jedes Bild bezieht.</summary>
        Public Property PrintCopies As Integer
            Get
                Return _printCopies
            End Get
            Set
                Me.RaiseAndSetIfChanged(_printCopies, Math.Max(1, Math.Min(PrintService.MaxCopies, value)))
                SchedulePrintPreviewUpdate()
            End Set
        End Property

        Public ReadOnly Property PrintMaxCopies As Integer
            Get
                Return PrintService.MaxCopies
            End Get
        End Property

        ''' <summary>Nur bei genau einem ausgewählten Bild ergibt die Wiederholung Sinn.</summary>
        Public ReadOnly Property IsPrintSingleImage As Boolean
            Get
                Return _printPaths IsNot Nothing AndAlso _printPaths.Count = 1
            End Get
        End Property

        Public ReadOnly Property PrintDialogTitle As String
            Get
                Return If(String.IsNullOrWhiteSpace(_printTitle), LocalizationService.T("Drucken"), _printTitle)
            End Get
        End Property

        Public ReadOnly Property PrintSummaryText As String
            Get
                Dim options = BuildPrintOptions()
                Dim pages = PrintService.GetPageCount(_printPaths, options)
                ' Die Wiederholungen mitzählen, sonst behauptet die Zeile "1 Bild · 1 Seite",
                ' während vier Abzüge auf der Seite liegen.
                Dim prints = _printPaths.Count * Math.Max(1, options.Copies)
                Return $"{prints} {LocalizationService.T("Bilder")} · {pages} {LocalizationService.T("Seiten")}"
            End Get
        End Property

        Private Function BuildPrintOptions() As PrintOptions
            Return New PrintOptions With {
                .PageSize = _printPageSize,
                .Landscape = _printLandscape,
                .MarginMm = _printMarginMm,
                .FitMode = _printFitMode,
                .ImagesPerPage = _printImagesPerPage,
                .ShowCaption = _printShowCaption,
                .Borderless = _printBorderless,
                .Copies = If(IsPrintSingleImage, _printCopies, 1)
            }
        End Function

        ''' <summary>Öffnet den Druckdialog für die übergebenen Bilder. tempFile wird nach dem
        ''' Schließen gelöscht - der Editor rendert seinen Bearbeitungsstand dorthin.</summary>
        Public Sub ShowPrintDialog(imagePaths As IEnumerable(Of String),
                                   Optional title As String = Nothing,
                                   Optional tempFile As String = Nothing) Implements IViewerHost.ShowPrintDialog, IEditorHost.ShowPrintDialog
            Dim paths = If(imagePaths, Enumerable.Empty(Of String)()).
                Where(Function(p) Not String.IsNullOrWhiteSpace(p) AndAlso File.Exists(p)).
                ToList()
            If paths.Count = 0 Then
                ' Ohne diesen Zweig entstünde ein Dialog mit leerer Vorschau, dessen „Drucken"
                ' wortlos nichts tut.
                DeletePrintTempFile(tempFile)
                Dim unused = ShowMessageAsync(LocalizationService.T("Drucken"),
                                              LocalizationService.T("Es sind keine druckbaren Bilder ausgewählt."))
                Return
            End If

            _printPaths = paths
            _printTitle = title
            _printTempFile = tempFile

            ' Zuletzt bestätigte Optionen vorbelegen.
            Dim settings = AppSettingsService.Load()
            _printPageSize = If(settings.PrintPageSize, "A4")
            _printLandscape = settings.PrintLandscape
            _printMarginMm = settings.PrintMarginMm
            _printFitMode = If(String.Equals(settings.PrintFitMode, "Fill", StringComparison.OrdinalIgnoreCase), "Fill", "Fit")
            _printImagesPerPage = settings.PrintImagesPerPage
            _printShowCaption = settings.PrintShowCaption
            _printBorderless = settings.PrintBorderless
            ' Wiederholungen sind eine bewusste Einzelentscheidung, kein Dauerzustand - sonst
            ' druckt der naechste Auftrag ungefragt wieder alles vierfach.
            _printCopies = 1
            RaisePrintOptionChanged()

            IsPrintDialogOpen = True
            RefreshPrintPreviewAsync()
        End Sub

        Private Sub RaisePrintPerPageChanged()
            Me.RaisePropertyChanged(NameOf(IsPrintContactSheet))
            Me.RaisePropertyChanged(NameOf(IsPrintPerPage1))
            Me.RaisePropertyChanged(NameOf(IsPrintPerPage4))
            Me.RaisePropertyChanged(NameOf(IsPrintPerPage9))
            Me.RaisePropertyChanged(NameOf(IsPrintPerPage16))
        End Sub

        Private Sub RaisePrintOptionChanged()
            Me.RaisePropertyChanged(NameOf(PrintPageSize))
            Me.RaisePropertyChanged(NameOf(PrintLandscape))
            Me.RaisePropertyChanged(NameOf(IsPrintPortrait))
            Me.RaisePropertyChanged(NameOf(PrintMarginMm))
            Me.RaisePropertyChanged(NameOf(PrintFitMode))
            Me.RaisePropertyChanged(NameOf(IsPrintFitModeFit))
            Me.RaisePropertyChanged(NameOf(IsPrintFitModeFill))
            Me.RaisePropertyChanged(NameOf(PrintImagesPerPage))
            RaisePrintPerPageChanged()
            Me.RaisePropertyChanged(NameOf(PrintShowCaption))
            Me.RaisePropertyChanged(NameOf(PrintBorderless))
            Me.RaisePropertyChanged(NameOf(CanEditPrintPageFit))
            Me.RaisePropertyChanged(NameOf(PrintCopies))
            Me.RaisePropertyChanged(NameOf(IsPrintSingleImage))
            Me.RaisePropertyChanged(NameOf(PrintDialogTitle))
            Me.RaisePropertyChanged(NameOf(PrintSummaryText))
        End Sub

        Public Sub ClosePrintDialog()
            IsPrintDialogOpen = False
            _printPreviewTimer?.Stop()
            PrintPreviewImage = Nothing
            DeletePrintTempFile(_printTempFile)
            _printTempFile = Nothing
            _printPaths = New List(Of String)()
        End Sub

        ''' <summary>Die Temp-Datei des Editor-Bearbeitungsstands wegräumen. Fehler sind hier
        ''' bedeutungslos - im schlimmsten Fall bleibt eine Datei im Temp-Ordner liegen.</summary>
        Private Shared Sub DeletePrintTempFile(path As String)
            If String.IsNullOrWhiteSpace(path) Then Return
            Try
                If File.Exists(path) Then File.Delete(path)
            Catch
            End Try
        End Sub

        Private Sub SchedulePrintPreviewUpdate()
            Me.RaisePropertyChanged(NameOf(PrintSummaryText))
            If Not IsPrintDialogOpen Then Return
            If _printPreviewTimer Is Nothing Then
                _printPreviewTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(180)}
                AddHandler _printPreviewTimer.Tick, Sub()
                                                        _printPreviewTimer.Stop()
                                                        RefreshPrintPreviewAsync()
                                                    End Sub
            End If
            _printPreviewTimer.Stop()
            _printPreviewTimer.Start()
        End Sub

        ''' <summary>Rendert die Vorschau der ersten Seite im Hintergrund. Die Request-ID verwirft
        ''' Ergebnisse, die während des Renderns von einer neueren Einstellung überholt wurden -
        ''' sonst würde beim schnellen Reglerdrehen ein veraltetes Bild „gewinnen".</summary>
        Private Async Sub RefreshPrintPreviewAsync()
            Try
                Dim requestId = Interlocked.Increment(_printPreviewRequestId)
                If Not IsPrintDialogOpen Then Return

                Dim paths = _printPaths.ToList()
                Dim options = BuildPrintOptions()
                ' 1200 Punkte: der Dialog waechst mit dem Fenster, die Vorschau mit ihm.
                ' Die Marke des Zwischenspeichers HIER, vor dem Hintergrund: schliesst der Dialog,
                ' waehrend der Render noch Dateien liest, traegt er danach nichts mehr ein.
                Dim cacheGeneration = PreviewImageCache.Generation
                Dim preview = Await Task.Run(Function() PrintService.RenderPreview(paths, options, 1200, cacheGeneration))
                If requestId <> _printPreviewRequestId OrElse Not IsPrintDialogOpen Then Return
                PrintPreviewImage = preview
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.RefreshPrintPreviewAsync", ex)
            End Try
        End Sub

        ''' <summary>Erzeugt das PDF und übergibt es dem System. Der Dialog schließt vorher, damit
        ''' der Systemviewer nicht hinter dem Overlay auftaucht.</summary>
        Public Async Sub ConfirmPrint()
            Try
                Dim paths = _printPaths.ToList()
                Dim options = BuildPrintOptions()
                Dim tempFile = _printTempFile

                AppSettingsService.SavePrintOptions(options)

                ' Die Frage nach den gebackenen Vorgaengen kommt VOR dem Schliessen des Dialogs und
                ' vor dem Rendern: danach laeuft der Auftrag durch, und ein Bild, das erst im
                ' Drucker auffaellt, ist zu spaet. Gefragt wird nur, wenn wirklich etwas offen ist.
                ' Davor, ob sich jede Bearbeitung lesen laesst; Abbrechen fuehrt in den Dialog zurueck.
                Dim unreadableAnswer = Await AskUnreadableRecipesAsync(paths)
                If Not unreadableAnswer.HasValue Then Return
                options.AllowUnreadableRecipes = unreadableAnswer.Value
                options.ApplyPendingBakedOperations = Await AskApplyPendingBakedAsync(paths)

                IsPrintDialogOpen = False
                _printPreviewTimer?.Stop()
                PrintPreviewImage = Nothing
                ' Die Temp-Datei erst NACH dem Rendern löschen - sie ist die Druckquelle.
                _printTempFile = Nothing

                Dim ok = Await PrintService.PrintAsync(paths, options)
                DeletePrintTempFile(tempFile)
                _printPaths = New List(Of String)()
                ReportUnreadableOutput(options.UnreadableSources)
                If ok Then ReportIncompleteOutput(options.IncompleteSources)

                If Not ok Then
                    Await ShowMessageAsync(LocalizationService.T("Drucken fehlgeschlagen"),
                                           LocalizationService.T("Das PDF konnte nicht erzeugt oder geöffnet werden."))
                End If
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindowViewModel.ConfirmPrint", ex)
            End Try
        End Sub

#End Region

    End Class

End Namespace
