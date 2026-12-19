Imports System
Imports System.Globalization
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Der Hinweis auf eine neue Fassung unter macOS: statt zur Release-Seite zu führen,
    ''' lädt FerrumPix das Paket selbst und setzt es beim Beenden ein (MacSelfUpdateService). Auf
    ''' allen anderen Wegen bleibt der Hinweis ein Verweis auf die Release-Seite.</summary>
    Partial Public Class MainWindowViewModel

        ''' <summary>Führt den Hinweis aus. True heißt: der Aufrufer soll das Hauptfenster jetzt
        ''' schließen, damit der Austausch beginnt (über den normalen Weg mit allen Rückfragen;
        ''' bricht der Nutzer dort ab, geschieht der Austausch beim nächsten Beenden). False heißt:
        ''' nichts weiter tun, alles Nötige wurde gesagt oder die Release-Seite geöffnet.</summary>
        Public Async Function RunMacSelfUpdateAsync() As Task(Of Boolean)
            ' Ein zweiter Klick, waehrend der erste noch laeuft, taete nichts Gutes: zwei Laeufe
            ' auf denselben Arbeitsordner loeschten einander die Dateien.
            If _macSelfUpdateRunning Then Return False
            _macSelfUpdateRunning = True
            Try
                Return Await RunMacSelfUpdateCoreAsync()
            Finally
                _macSelfUpdateRunning = False
            End Try
        End Function

        Private _macSelfUpdateRunning As Boolean

        Private Async Function RunMacSelfUpdateCoreAsync() As Task(Of Boolean)
            If MacSelfUpdateService.HasPendingUpdate Then Return Await AskRestartForUpdateAsync()

            Dim package As MacSelfUpdateService.ReleasePackage = Nothing
            Try
                BeginBusyOverlay(LocalizationService.T("Aktualisierung wird gesucht…"))
                package = Await MacSelfUpdateService.FindReleasePackageAsync(CancellationToken.None)
            Catch ex As Exception
                DiagnosticLogService.LogException("MacSelfUpdate.Find", ex)
            Finally
                EndBusyOverlay()
            End Try

            If package Is Nothing Then
                Dim open = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                                  LocalizationService.T("Für diesen Mac liegt im Release noch kein passendes Paket bereit. Die Release-Seite öffnen?"),
                                                  LocalizationService.T("Release-Seite öffnen"))
                If open Then ShellOpenService.Open(UpdateCheckService.ReleasesAddress, "MacSelfUpdate.ReleasePage")
                Return False
            End If
            If Not UpdateCheckService.IsDifferent(package.Version, Settings.DisplayVersion) Then
                Await ShowMessageAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                       String.Format(LocalizationService.T("Das Paket für diesen Mac ist noch Fassung {0}. Die neue Fassung folgt in Kürze."), package.Version))
                Return False
            End If

            Dim sizeMb = Math.Max(1L, package.Size \ (1024L * 1024L))
            Dim go = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                            String.Format(LocalizationService.T("FerrumPix {0} herunterladen ({1} MB) und einsetzen? Eingesetzt wird beim Beenden, danach startet FerrumPix neu. Einstellungen, Katalog und Bilder bleiben, wie sie sind."),
                                                          package.Version, sizeMb.ToString(CultureInfo.CurrentCulture)),
                                            LocalizationService.T("Laden und einsetzen"))
            If Not go Then Return False

            Dim problem As String = ""
            Dim cancel = BeginBusyOverlayCancellation()
            Try
                BeginBusyOverlay(String.Format(LocalizationService.T("FerrumPix {0} wird geladen…"), package.Version))
                Dim progress As New Progress(Of Double)(
                    Sub(share) UpdateBusyOverlay(String.Format(LocalizationService.T("FerrumPix {0} wird geladen… {1} %"),
                                                               package.Version, CInt(share * 100).ToString(CultureInfo.CurrentCulture))))
                problem = Await MacSelfUpdateService.PrepareAsync(package, progress, cancel)
            Catch ex As OperationCanceledException
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException("MacSelfUpdate.Run", ex)
                problem = LocalizationService.T("Die Aktualisierung ist fehlgeschlagen. Die laufende Fassung bleibt unverändert.")
            Finally
                EndBusyOverlay()
                EndBusyOverlayCancellation()
            End Try
            If problem.Length > 0 Then
                Await ShowMessageAsync(LocalizationService.T("Aktualisierung fehlgeschlagen"), problem)
                Return False
            End If
            Return Await AskRestartForUpdateAsync()
        End Function

        Private Async Function AskRestartForUpdateAsync() As Task(Of Boolean)
            Dim now = Await ShowConfirmAsync(LocalizationService.T("Aktualisierung bereit"),
                                             LocalizationService.T("Die neue Fassung ist geladen und geprüft. FerrumPix jetzt beenden und neu starten? Sonst wird sie beim nächsten Beenden eingesetzt."),
                                             LocalizationService.T("Jetzt neu starten"),
                                             LocalizationService.T("Später"))
            MacSelfUpdateService.RelaunchAfterSwap = now
            Return now
        End Function

    End Class

End Namespace
