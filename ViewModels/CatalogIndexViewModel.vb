Imports System
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>
    ''' Der Katalogindex fuer die Oberflaeche. Anzeige, Drossel und Dispatcher-Wechsel stehen in
    ''' <see cref="BackgroundRunViewModel"/>; hier steht nur, was diesen Lauf ausmacht.
    '''
    ''' EIN Objekt fuer beide Anzeigeorte. Der Fortschritt steht in den Einstellungen und in der
    ''' Fusszeile der Galerie; mit einem Zustand je Ansicht haetten die beiden auseinanderlaufen
    ''' koennen, sobald einer der Wege den Lauf anstoesst und der andere nichts davon mitbekommt.
    ''' Galerie und Einstellungen zeigen deshalb auf dasselbe Objekt (siehe MainWindowViewModel).
    ''' </summary>
    Public Class CatalogIndexViewModel
        Inherits BackgroundRunViewModel

        ''' <summary>Wie lange nach dem Start gewartet wird, bevor der Lauf beginnt.
        '''
        ''' Nicht sofort: der Start baut Fenster, Ordnerbaum und die ersten Kacheln auf, und genau
        ''' das braucht Platte und Kerne. Ein Indexlauf mittendrin macht den Start sichtbar zaeh,
        ''' obwohl auf ihn selbst niemand wartet. Fuenf Sekunden reichen, bis die Galerie steht.</summary>
        Public Const StartupDelayMilliseconds As Integer = 5000

        ''' <summary>Startbar, solange keiner laeuft UND ueberhaupt ein Ordner eingetragen ist.</summary>
        Public Overrides ReadOnly Property CanStart As Boolean
            Get
                Return Not IsRunning AndAlso CatalogIndexRunner.ConfiguredFolders().Count > 0
            End Get
        End Property

        Protected Overrides Sub RequestCancel()
            CatalogIndexRunner.RequestCancel()
        End Sub

        ''' <summary>Der Lauf kurz nach dem Programmstart, wenn die Einstellung es verlangt.
        '''
        ''' Er wird NICHT erwartet: der Start soll weiterlaufen. Was schiefgeht, steht im Protokoll
        ''' und nicht in einem Dialog - niemand hat diesen Lauf gerade angestossen, also darf er
        ''' auch niemanden mit einer Meldung aufhalten.</summary>
        Public Sub StartAfterStartupIfConfigured()
            If Not AppSettingsService.Load().CatalogIndexOnStartup Then Return
            If CatalogIndexRunner.ConfiguredFolders().Count = 0 Then Return

            Dim ignored = Task.Run(Async Function()
                                       Try
                                           Await Task.Delay(StartupDelayMilliseconds).ConfigureAwait(False)
                                           Await StartAsync().ConfigureAwait(False)
                                       Catch ex As Exception
                                           DiagnosticLogService.LogException("CatalogIndex.Start", ex)
                                       End Try
                                   End Function)
        End Sub

        ' --- Regelmaessiger Lauf ---
        '
        ' Ein Zeitgeber im Prozess, kein Dateiwaechter: ueber NFS und SMB meldet das System
        ' Aenderungen anderer Rechner nicht, und ein Waechter ueber zehntausende Ordner kostete
        ' selbst etwas. Der Lauf liest ohnehin nur Geaendertes (siehe CatalogIndexRunner), ein
        ' Durchgang ohne Neues fragt je Datei nur die Aenderungszeit ab.
        '
        ' Der Zeitgeber haengt an diesem ViewModel und damit am Prozess, nicht an einem sichtbaren
        ' Fenster. Im Browserbetrieb entsteht es beim Start der Anwendung ohne Fenstersystem
        ' (Program.BuildBrowserApp, App.StartMainWindow) und lebt, solange der Behaelter laeuft,
        ' auch ohne verbundenen Browser.
        '
        ' Abstand ab dem ENDE des letzten Versuchs, nicht starr nach der Uhr: dauert ein Lauf
        ' laenger als der Abstand, folgt der naechste nicht sofort hinterher.

        Private ReadOnly _repeatLock As New Object()
        Private _repeatTimer As Threading.Timer
        Private _repeatGeneration As Integer
        Private _repeatMinutes As Integer

        ''' <summary>Wie viele Millisekunden eine Minute des Abstands dauert. Nur der Pruefstand
        ''' verkuerzt sie, statt Viertelstunden zu warten.</summary>
        Friend Shared MinuteMilliseconds As Integer = 60000

        ''' <summary>Wie lange ein zurueckgestellter Lauf wartet, bevor er es erneut versucht. Eine
        ''' Minute: lang genug, dass ein Export nicht bei jedem Blick gestoert wird, kurz genug,
        ''' dass der Lauf nach dem Ende nicht einen ganzen Abstand verliert.</summary>
        Friend Shared BusyRetryMilliseconds As Integer = 60000

        ''' <summary>Arbeitet der Nutzer gerade an etwas Schwerem (Bild oeffnen, Stapel, Export,
        ''' Aufraeumen)? Setzt das Hauptfenster; Nothing heisst nein.</summary>
        Public Property IsForegroundBusy As Func(Of Boolean)

        ''' <summary>Der gerade gestellte Abstand in Minuten, 0 heisst aus.</summary>
        Public ReadOnly Property RepeatIntervalMinutes As Integer
            Get
                SyncLock _repeatLock
                    Return _repeatMinutes
                End SyncLock
            End Get
        End Property

        ''' <summary>Liest den Abstand aus den Einstellungen und stellt den Zeitgeber danach. Beim
        ''' Start und nach jeder Aenderung in den Einstellungen gerufen. Ein unveraenderter Abstand
        ''' laesst einen laufenden Zeitgeber stehen, sonst verschoebe jedes Speichern den Lauf.</summary>
        Public Sub ApplyRepeatInterval()
            Dim minutes = AppSettingsService.NormalizeCatalogIndexIntervalMinutes(
                AppSettingsService.Load().CatalogIndexIntervalMinutes)
            SyncLock _repeatLock
                If minutes = _repeatMinutes AndAlso (minutes = 0 OrElse _repeatTimer IsNot Nothing) Then Return
                _repeatMinutes = minutes
                _repeatGeneration += 1
                _repeatTimer?.Dispose()
                _repeatTimer = Nothing
                If minutes > 0 Then ScheduleRepeatLocked(CLng(minutes) * MinuteMilliseconds)
            End SyncLock
        End Sub

        ''' <summary>Haelt den Zeitgeber an, etwa wenn das Hauptfenster schliesst.</summary>
        Public Sub StopRepeat()
            SyncLock _repeatLock
                _repeatGeneration += 1
                _repeatMinutes = 0
                _repeatTimer?.Dispose()
                _repeatTimer = Nothing
            End SyncLock
        End Sub

        Private Sub ScheduleRepeatLocked(delayMilliseconds As Long)
            Dim generation = _repeatGeneration
            _repeatTimer?.Dispose()
            _repeatTimer = New Threading.Timer(Sub(state) OnRepeatTimerFired(generation), Nothing,
                                               Math.Max(1L, delayMilliseconds), Threading.Timeout.Infinite)
        End Sub

        ''' <summary>Ein Schlag des Zeitgebers. Gehoert er zu einem inzwischen umgestellten Abstand,
        ''' geschieht nichts; sonst ein Versuch und danach der naechste Termin.</summary>
        Private Sub OnRepeatTimerFired(generation As Integer)
            SyncLock _repeatLock
                If generation <> _repeatGeneration Then Return
            End SyncLock
            Dim ignored = Task.Run(Async Function()
                                       Dim outcome = CatalogIndexRepeatOutcome.Off
                                       Try
                                           outcome = Await RunRepeatTickAsync().ConfigureAwait(False)
                                       Catch ex As Exception
                                           DiagnosticLogService.LogException("CatalogIndex.Repeat", ex)
                                       End Try
                                       SyncLock _repeatLock
                                           If generation <> _repeatGeneration OrElse _repeatMinutes <= 0 Then Return
                                           ' In den Einstellungen inzwischen aus, ohne dass dieser
                                           ' Zeitgeber davon hoerte (ein zweites Hauptfenster, der
                                           ' Pruefstand): dann endet er hier, statt leer zu schlagen.
                                           If outcome = CatalogIndexRepeatOutcome.Off Then
                                               _repeatMinutes = 0
                                               _repeatTimer?.Dispose()
                                               _repeatTimer = Nothing
                                               Return
                                           End If
                                           ScheduleRepeatLocked(If(outcome = CatalogIndexRepeatOutcome.Postponed,
                                                                   CLng(BusyRetryMilliseconds),
                                                                   CLng(_repeatMinutes) * MinuteMilliseconds))
                                       End SyncLock
                                   End Function)
        End Sub

        ''' <summary>Ein regelmaessiger Versuch. Kein Lauf, wenn der Abstand inzwischen aus ist,
        ''' wenn schon einer laeuft (vom Start, vom Knopf, von der Ordner-Nachanalyse) oder wenn
        ''' der Nutzer gerade Schweres tut; im letzten Fall versucht es der Zeitgeber nach
        ''' <see cref="BusyRetryMilliseconds"/> erneut.
        '''
        ''' Zwei Decodes gleichzeitig entstehen dabei nie: der Lauf selbst dekodiert nur hinter
        ''' der Schleuse (DecodeGate), und wartet dort jemand, beginnt er gar nicht erst.</summary>
        Friend Async Function RunRepeatTickAsync() As Task(Of CatalogIndexRepeatOutcome)
            If AppSettingsService.NormalizeCatalogIndexIntervalMinutes(
                   AppSettingsService.Load().CatalogIndexIntervalMinutes) <= 0 Then
                Return CatalogIndexRepeatOutcome.Off
            End If
            If CatalogIndexRunner.IsRunning OrElse IsRunning Then Return CatalogIndexRepeatOutcome.AlreadyRunning
            If CatalogIndexRunner.ConfiguredFolders().Count = 0 Then Return CatalogIndexRepeatOutcome.NoFolders
            If IsHeavyWorkRunning() Then
                DiagnosticLogService.LogAlways("CatalogIndex.Repeat", "postponed, other work is running")
                Return CatalogIndexRepeatOutcome.Postponed
            End If
            DiagnosticLogService.LogAlways("CatalogIndex.Repeat", "started")
            Await StartAsync().ConfigureAwait(False)
            Return CatalogIndexRepeatOutcome.Started
        End Function

        ''' <summary>Laeuft gerade etwas, dem der Index Platte oder Kern wegnaehme? Die
        ''' Gesichtssuche ueber dieselben Ordner, ein Decode (oder einer, der darauf wartet), ein
        ''' Zusammenfuegen zu HDR oder Fokusstapel (es rechnet zwischen den Decodes lange ohne die
        ''' Schleuse und haelt mehrere Gigabyte), und was das Hauptfenster als schwer meldet.</summary>
        Private Function IsHeavyWorkRunning() As Boolean
            If FaceScanRunner.IsRunning Then Return True
            If MergeViewModel.IsMergeRunning Then Return True
            If DecodeGate.IsBusy OrElse DecodeGate.WaitingCount > 0 Then Return True
            Dim busy = IsForegroundBusy
            If busy Is Nothing Then Return False
            Try
                Return busy()
            Catch ex As Exception
                DiagnosticLogService.LogException("CatalogIndex.Repeat.Busy", ex)
                Return False
            End Try
        End Function

        ''' <summary>Startet einen Lauf und haelt die Anzeige nach. Laeuft schon einer, geschieht
        ''' nichts - der Dienst laesst ohnehin nur einen zu, und hier faengt es der Knopf ab.</summary>
        Public Overrides Async Function StartAsync() As Task
            Await StartForFoldersAsync(Nothing).ConfigureAwait(False)
        End Function

        ''' <summary>Startet denselben sicheren Kataloglauf für ausdrücklich gewählte Wurzeln.
        ''' Der Ordner-Aktionsweg nutzt dies für KI-Stichwörter: auch unveränderte Dateien werden
        ''' dabei auf fehlende bzw. veraltete KI-Ergebnisse geprüft, normale Metadaten bleiben
        ''' unangetastet, solange sie frisch sind.</summary>
        Public Async Function StartForFoldersAsync(folders As IReadOnlyList(Of String)) As Task
            If CatalogIndexRunner.IsRunning Then Return

            ' Der Riegel VOR jeder Anzeige - siehe BackgroundRunViewModel.TryEnterRun. Hier greift
            ' er, wenn der Lauf nach dem Programmstart und ein Klick auf "Starten" sich ueberholen.
            If Not TryEnterRun() Then Return

            Await SetRunningAsync(True).ConfigureAwait(False)
            Await SetStatusAsync(LocalizationService.T("Bilder werden gesucht..."), 0, False).ConfigureAwait(False)

            ' Der Merker oben ist nur die BILLIGE Vorabsage. Zwischen ihm und dem Start kann ein
            ' anderer Lauf beginnen - etwa wenn der Start nach dem Programmstart und ein Klick auf
            ' "Starten" sich ueberholen. Wer dann abgewiesen wird, darf die Anzeige NICHT
            ' zuruecksetzen: sie gehoert dem Lauf, der wirklich arbeitet.
            Dim result As CatalogIndexResult = Nothing
            Try
                ' Der Fortschritt kommt vom Hintergrund-Thread und geht in gebundene Eigenschaften -
                ' also ueber den Dispatcher. Progress(Of T) faengt den Kontext des ERZEUGERS ein, und
                ' der ist hier bereits der Hintergrund: deshalb wechselt ReportThrottled ausdruecklich.
                Dim progress = New Progress(Of CatalogIndexProgress)(
                    Sub(p) ReportThrottled(
                        String.Format(LocalizationService.T("Indiziere {0} von {1}"), p.Done, p.Total),
                        p.Done, p.Total))
                result = Await CatalogIndexRunner.RunAsync(folders:=folders, progress:=progress).ConfigureAwait(False)
            Catch ex As Exception
                DiagnosticLogService.LogException("CatalogIndex.Run", ex)
            End Try

            ' Die Anzeige zurueckstellen, und ERST DANACH den Riegel freigeben (siehe LeaveRun).
            '
            ' AUF JEDEM WEG, auch nach einem Nichtstart. Die Anzeige gehoert diesem Aufruf: er hat
            ' sie oben gesetzt, und ein Lauf, der nicht ueber dieses ViewModel kam, meldet hier
            ' ohnehin nichts hinein. Blieb sie nach einem Nichtstart stehen (kein Katalog in dieser
            ' Sitzung), stand "Bilder werden gesucht..." fuer den Rest der Sitzung da.
            '
            ' NICHT in einem Finally: VB laesst dort kein Await zu. Der Block faengt deshalb selbst,
            ' damit LeaveRun auf jedem Weg erreicht wird - sonst bliebe der Riegel liegen und der
            ' Index waere fuer den Rest der Sitzung gesperrt.
            Try
                Await SetRunningAsync(False).ConfigureAwait(False)
                If result IsNot Nothing AndAlso result.NotStarted Then
                    Await SetStatusAsync(DescribeNotStarted(result.NotStartedReason, folders), 0, False).ConfigureAwait(False)
                Else
                    Await SetStatusAsync(SummarizeResult(result), 100, False).ConfigureAwait(False)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("CatalogIndex.Finish", ex)
            End Try
            LeaveRun()
        End Function

        ''' <summary>Warum der Lauf nicht begonnen hat, in einem Satz. Jeder Grund sagt, was zu tun
        ''' ist: auf den anderen Rechner oder das andere Fenster warten, den Ordner einhaengen.</summary>
        ''' <param name="folders">Nothing heisst: die ueberwachten Ordner aus den Einstellungen.</param>
        Friend Shared Function DescribeNotStarted(reason As CatalogIndexNotStartedReason,
                                                  folders As IReadOnlyList(Of String)) As String
            Select Case reason
                Case CatalogIndexNotStartedReason.NoReachableFolders
                    Return If(folders Is Nothing,
                              LocalizationService.T("Keiner der überwachten Ordner ist erreichbar"),
                              LocalizationService.T("Keiner der gewählten Ordner ist erreichbar"))
                Case CatalogIndexNotStartedReason.CatalogHeldElsewhere
                    Return LocalizationService.T("Der Index läuft in dieser Sitzung nicht: ein anderer Rechner benutzt den Katalog")
                Case CatalogIndexNotStartedReason.CatalogUnavailable
                    Return LocalizationService.T("Der Index läuft in dieser Sitzung nicht: der Datenordner ist nicht erreichbar")
                Case CatalogIndexNotStartedReason.AlreadyRunning
                    Return LocalizationService.T("Der Katalogindex läuft bereits")
                Case Else
                    Return LocalizationService.T("Ein anderes Fenster arbeitet gerade am Katalog")
            End Select
        End Function

        ''' <summary>So viele nicht erreichbare Ordner nennt die Abschlussmeldung mit Pfad, darueber
        ''' steht nur die Anzahl.</summary>
        Private Const MaxNamedUnreachableFolders As Integer = 3

        ''' <summary>Die Abschlussmeldung: was der Lauf gebracht hat, und danach die Ordner, die er
        ''' nicht erreicht hat. Der zweite Teil steht auch nach einem Abbruch und ohne Bilder da,
        ''' denn gerade dann erklaert er das Ergebnis.</summary>
        Friend Shared Function SummarizeResult(result As CatalogIndexResult) As String
            If result Is Nothing Then Return LocalizationService.T("Die Indizierung ist fehlgeschlagen")
            Dim text = SummarizeCounts(result)
            Dim missing = result.UnreachableFolders
            If missing Is Nothing OrElse missing.Count = 0 Then Return text
            If missing.Count > MaxNamedUnreachableFolders Then
                Return text & ". " & String.Format(LocalizationService.T("{0} Ordner nicht erreichbar"), missing.Count)
            End If
            Return text & ". " & String.Format(LocalizationService.T("Nicht erreichbar: {0}"), String.Join(", ", missing))
        End Function

        ''' <summary>Fasst zusammen, was der Lauf gebracht hat. Bewusst in Saetzen, die ein Mensch
        ''' liest - Zahlen ohne Wort sagen niemandem, was sie zaehlen.</summary>
        Private Shared Function SummarizeCounts(result As CatalogIndexResult) As String
            If result.Cancelled Then
                Return String.Format(LocalizationService.T("Abgebrochen nach {0} Bildern"), result.Indexed)
            End If
            If result.Indexed = 0 AndAlso result.Unchanged = 0 Then
                Return LocalizationService.T("Keine Bilder gefunden")
            End If
            Dim text = String.Format(LocalizationService.T("{0} Bilder indiziert, {1} unverändert"),
                                     result.Indexed, result.Unchanged)
            If result.ThumbnailsCreated > 0 Then
                text &= ", " & String.Format(LocalizationService.T("{0} Vorschaubilder"), result.ThumbnailsCreated)
            End If
            If result.PlacesResolved > 0 Then
                text &= ", " & String.Format(LocalizationService.T("{0} Aufnahmeorte"), result.PlacesResolved)
            End If
            If result.AiTagged > 0 Then
                text &= ", " & String.Format(LocalizationService.T("{0} KI-analysiert"), result.AiTagged)
            End If
            ' WAS INS LEERE ZEIGT, wird hier gesagt und nicht still weggeraeumt: Bewertungen,
            ' Stichwoerter und Personen sind Handarbeit. Wegraeumen kann man sie in den Einstellungen
            ' mit "Datenbank bereinigen" - dann aber auf Ansage.
            If result.Orphaned > 0 Then
                text &= ", " & String.Format(LocalizationService.T("{0} Einträge ohne Datei"), result.Orphaned)
            End If
            Return text
        End Function

    End Class

    ''' <summary>Eine Stufe des regelmaessigen Index fuer die Auswahl in den Einstellungen. Der
    ''' Name wird beim Lesen uebersetzt, damit er einen Sprachwechsel mitmacht.</summary>
    Public NotInheritable Class CatalogIndexIntervalOption
        Public Property Minutes As Integer

        Public ReadOnly Property Name As String
            Get
                Select Case Minutes
                    Case 15
                        Return LocalizationService.T("Alle 15 Minuten")
                    Case 60
                        Return LocalizationService.T("Jede Stunde")
                    Case 360
                        Return LocalizationService.T("Alle 6 Stunden")
                    Case 1440
                        Return LocalizationService.T("Täglich")
                    Case Else
                        Return LocalizationService.T("Aus")
                End Select
            End Get
        End Property
    End Class

    ''' <summary>Was ein Schlag des regelmaessigen Index getan hat.</summary>
    Public Enum CatalogIndexRepeatOutcome
        ''' <summary>Der Abstand ist aus.</summary>
        Off
        ''' <summary>Kein Ordner eingetragen.</summary>
        NoFolders
        ''' <summary>Es lief schon ein Lauf; er bleibt der einzige.</summary>
        AlreadyRunning
        ''' <summary>Anderes Schweres lief; der naechste Versuch kommt bald.</summary>
        Postponed
        ''' <summary>Ein Lauf ist gelaufen.</summary>
        Started
    End Enum

End Namespace
