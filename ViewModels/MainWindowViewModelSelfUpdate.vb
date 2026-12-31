Imports System
Imports System.Globalization
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Der Hinweis auf eine neue Fassung unter macOS und für die Windows-Pakete aus dem
    ''' Release (Setup und ZIP): statt zur Release-Seite zu führen, lädt FerrumPix das Paket selbst
    ''' und setzt es beim Beenden ein (SelfUpdateService). Auf allen anderen Wegen bleibt der
    ''' Hinweis ein Verweis auf die Release-Seite.</summary>
    Partial Public Class MainWindowViewModel

        ''' <summary>Führt den Hinweis aus. True heißt: der Aufrufer soll das Hauptfenster jetzt
        ''' schließen, damit der Austausch beginnt (über den normalen Weg mit allen Rückfragen;
        ''' bricht der Nutzer dort ab, geschieht der Austausch beim nächsten Beenden). False heißt:
        ''' nichts weiter tun, alles Nötige wurde gesagt oder die Release-Seite geöffnet.</summary>
        Public Async Function RunSelfUpdateAsync() As Task(Of Boolean)
            ' Ein zweiter Klick, waehrend der erste noch laeuft, taete nichts Gutes: zwei Laeufe
            ' auf denselben Arbeitsordner loeschten einander die Dateien.
            If _selfUpdateRunning Then Return False
            _selfUpdateRunning = True
            Try
                Return Await RunSelfUpdateCoreAsync()
            Finally
                _selfUpdateRunning = False
            End Try
        End Function

        Private _selfUpdateRunning As Boolean

        Private Async Function RunSelfUpdateCoreAsync() As Task(Of Boolean)
            If SelfUpdateService.HasPendingUpdate Then Return Await AskRestartForUpdateAsync()
            Dim onWindows = OperatingSystem.IsWindows()

            Dim package As SelfUpdateService.ReleasePackage = Nothing
            Dim unreachable = False
            Try
                BeginBusyOverlay(LocalizationService.T("Aktualisierung wird gesucht…"))
                package = Await SelfUpdateService.FindReleasePackageAsync(CancellationToken.None)
            Catch ex As Exception
                ' Netz, Zeitgrenze oder eine abgelehnte Abfrage (Ratenlimit): das ist etwas anderes
                ' als ein Release ohne passendes Paket und wird auch anders gesagt.
                DiagnosticLogService.LogException("SelfUpdate.Find", ex)
                unreachable = True
            Finally
                EndPassingBusyOverlay()
            End Try

            If unreachable Then
                Dim openPage = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                                      LocalizationService.T("Die Angaben zum Release lassen sich gerade nicht abrufen (keine Verbindung oder zu viele Anfragen). Bitte später erneut versuchen. Die Release-Seite öffnen?"),
                                                      LocalizationService.T("Release-Seite öffnen"))
                If openPage Then ShellOpenService.Open(UpdateCheckService.ReleasesAddress, "SelfUpdate.ReleasePage")
                Return False
            End If
            If package Is Nothing Then
                Dim open = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                                  If(onWindows,
                                                     LocalizationService.T("Im Release liegt noch kein passendes Paket für diese Installation bereit. Die Release-Seite öffnen?"),
                                                     LocalizationService.T("Für diesen Mac liegt im Release noch kein passendes Paket bereit. Die Release-Seite öffnen?")),
                                                  LocalizationService.T("Release-Seite öffnen"))
                If open Then ShellOpenService.Open(UpdateCheckService.ReleasesAddress, "SelfUpdate.ReleasePage")
                Return False
            End If
            If Not UpdateCheckService.IsDifferent(package.Version, Settings.DisplayVersion) Then
                Await ShowMessageAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                       String.Format(If(onWindows,
                                                        LocalizationService.T("Das Paket im Release ist noch Fassung {0}. Die neue Fassung folgt in Kürze."),
                                                        LocalizationService.T("Das Paket für diesen Mac ist noch Fassung {0}. Die neue Fassung folgt in Kürze.")),
                                                     package.Version))
                Return False
            End If

            Dim sizeMb = Math.Max(1L, package.Size \ (1024L * 1024L))
            Dim go As Boolean
            If SelfUpdateService.UsesInstaller Then
                ' Das Setup verlangt Administratorrechte; die Rueckfrage von Windows kommt erst
                ' nach dem Beenden und darf niemanden ueberraschen.
                go = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                            String.Format(LocalizationService.T("FerrumPix {0} herunterladen ({1} MB) und installieren? Das Setup läuft beim Beenden ohne eigenes Fenster; Windows fragt dabei nach Administratorrechten. Danach startet FerrumPix neu. Einstellungen, Katalog und Bilder bleiben, wie sie sind."),
                                                          package.Version, sizeMb.ToString(CultureInfo.CurrentCulture)),
                                            LocalizationService.T("Laden und installieren"))
            Else
                go = Await ShowConfirmAsync(LocalizationService.T("FerrumPix aktualisieren"),
                                            String.Format(LocalizationService.T("FerrumPix {0} herunterladen ({1} MB) und einsetzen? Eingesetzt wird beim Beenden, danach startet FerrumPix neu. Einstellungen, Katalog und Bilder bleiben, wie sie sind."),
                                                          package.Version, sizeMb.ToString(CultureInfo.CurrentCulture)),
                                            LocalizationService.T("Laden und einsetzen"))
            End If
            If Not go Then Return False

            Dim problem As String = ""
            Dim shown = String.Format(LocalizationService.T("FerrumPix {0} wird geladen…"), package.Version)
            Dim cancel = BeginBusyOverlayCancellation(False, Function() shown)
            Try
                BeginBusyOverlay(shown)
                Dim progress As New Progress(Of Double)(
                    Sub(share)
                        shown = String.Format(LocalizationService.T("FerrumPix {0} wird geladen… {1} %"),
                                              package.Version, CInt(share * 100).ToString(CultureInfo.CurrentCulture))
                        UpdateBusyOverlay(shown)
                    End Sub)
                problem = Await SelfUpdateService.PrepareAsync(package, progress, cancel)
            Catch ex As OperationCanceledException
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException("SelfUpdate.Run", ex)
                problem = LocalizationService.T("Die Aktualisierung ist fehlgeschlagen. Die laufende Fassung bleibt unverändert.")
            Finally
                EndBusyOverlay()
                EndBusyOverlayCancellation(cancel)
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
            SelfUpdateService.RelaunchAfterSwap = now
            Return now
        End Function

    End Class

End Namespace
