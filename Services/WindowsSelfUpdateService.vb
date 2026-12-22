Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Net.Http
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks
Imports ReleasePackage = FerrumPix.Services.SelfUpdateService.ReleasePackage

Namespace Services

    ''' <summary>Wie FerrumPix unter Windows eingerichtet ist, soweit es die Selbstaktualisierung
    ''' betrifft. Die Fassung aus dem Store kommt hier nicht vor: sie fragt gar nicht nach
    ''' (<see cref="UpdateCheckService.IsStorePackage"/>).</summary>
    Public Enum WindowsInstallKind
        ''' <summary>Kein Windows oder kein Programmordner.</summary>
        None
        ''' <summary>Über das Setup aus dem Release: es hat seinen Ordner in HKLM eingetragen, und
        ''' das Programm läuft aus genau diesem Ordner.</summary>
        Setup
        ''' <summary>Alles andere, also das portable ZIP aus dem Release.</summary>
        Zip
    End Enum

    ''' <summary>Aktualisiert die Windows-Pakete aus dem Release selbst: das Setup (NSIS, win-x64)
    ''' und das portable ZIP (win-x64, win-arm64).
    '''
    ''' ABLAUF: Paket zur Installationsart (und beim ZIP zur Architektur) im Release suchen, laden
    ''' und gegen die Prüfsumme des Releases prüfen. Eingesetzt wird erst, wenn FerrumPix beendet
    ''' ist: Windows sperrt die laufende .exe und ihre Bibliotheken, und das Setup selbst bricht im
    ''' stillen Lauf ab, solange FerrumPix läuft (1618, siehe package.sh, RequireAppClosed). Das
    ''' übernimmt ein PowerShell-Skript, das auf das Ende des Prozesses wartet.
    '''
    ''' SETUP: das neue Setup läuft still (/S) mit dem bisherigen Ordner (/D=...). Es verlangt
    ''' Administratorrechte, Windows fragt also einmal nach; das sagt der Dialog vorher. Danach
    ''' startet das Skript FerrumPix mit den Rechten des Nutzers, nicht mit denen des Setups.
    '''
    ''' ZIP: nur, wenn der Programmordner nachweislich nur FerrumPix enthält: jeder Eintrag steht in
    ''' der Inhaltsliste des Pakets (<see cref="PackageListName"/>) oder liegt unter
    ''' <see cref="KeptFolderName"/>. Ein ZIP, das flach in einen allgemeinen Ordner entpackt
    ''' wurde, wird abgelehnt. Entpackt wird neben den Programmordner, damit der Tausch ein
    ''' Umbenennen auf derselben Platte ist. Der alte Ordner wird beiseitegelegt, der neue an
    ''' seinen Platz gesetzt, der Modellordner wandert zurück; gelöscht wird der alte nur, wenn
    ''' darin nichts als das alte Paket liegt. Scheitert das Einsetzen, kommt der alte Ordner
    ''' zurück.
    '''
    ''' WARUM POWERSHELL: Windows PowerShell 5.1 gehört zum Lieferumfang von Windows 10 und 11; das
    ''' Skript nutzt nichts, was erst PowerShell 7 kennt. Mit cmd wären Warten auf einen Prozess, Wiederholen bei gesperrten Dateien und das Zurückholen
    ''' einzelner Einträge nur über Umwege zu haben, und Batchdateien lesen ihren Text in der
    ''' OEM-Codepage. Die Pfade gehen hier als Argumente hinein (UTF-16 über die Befehlszeile), der
    ''' Skripttext selbst ist reines ASCII.</summary>
    Public NotInheritable Class WindowsSelfUpdateService

        Private Sub New()
        End Sub

        ''' <summary>Wo das Setup seinen Ordner einträgt (package.sh, write_nsis_script).</summary>
        Friend Const RegistryKeyPath As String = "Software\FerrumPix"
        Friend Const RegistryValueName As String = "InstallDir"
        ''' <summary>Legt nur das Setup in den Programmordner.</summary>
        Friend Const UninstallerName As String = "Uninstall.exe"
        Friend Const ProgramFileName As String = "FerrumPix.exe"

        Private Shared _pendingKind As WindowsInstallKind = WindowsInstallKind.None
        Private Shared _stagedPath As String = ""
        Private Shared _stagingFolder As String = ""
        Private Shared _swapStarted As Boolean

        ''' <summary>Neu starten nach dem Einsetzen? Sonst wird nur beim Beenden eingesetzt.</summary>
        Public Shared Property RelaunchAfterSwap As Boolean

        ''' <summary>Liegt eine geprüfte neue Fassung bereit, die beim Beenden eingesetzt wird?</summary>
        Public Shared ReadOnly Property HasPendingUpdate As Boolean
            Get
                Return _stagedPath.Length > 0
            End Get
        End Property

        ''' <summary>Kann diese Fassung sich selbst aktualisieren? Nicht im Store (dort aktualisiert
        ''' der Store) und nicht im Browser-Modus (dort sitzt niemand vor dem Fenster, das neu
        ''' startet).</summary>
        Public Shared ReadOnly Property IsSupported As Boolean
            Get
                Return OperatingSystem.IsWindows() AndAlso Not BrowserBridge.IsActive AndAlso
                       Not UpdateCheckService.IsStorePackage AndAlso InstallKind <> WindowsInstallKind.None
            End Get
        End Property

        ''' <summary>Der Ordner des laufenden Programms, ohne Trenner am Ende.</summary>
        Public Shared ReadOnly Property ProgramFolder As String
            Get
                Return NormalizeFolder(AppContext.BaseDirectory)
            End Get
        End Property

        ''' <summary>Wie diese Fassung eingerichtet ist; einmal je Programmlauf erhoben.</summary>
        Public Shared ReadOnly Property InstallKind As WindowsInstallKind
            Get
                Return _installKind.Value
            End Get
        End Property

        Private Shared ReadOnly _installKind As New Lazy(Of WindowsInstallKind)(
            Function()
                If Not OperatingSystem.IsWindows() Then Return WindowsInstallKind.None
                Dim folder = ProgramFolder
                Dim kind = DetectInstallKind(folder, ReadRegisteredInstallDir(),
                                             folder.Length > 0 AndAlso File.Exists(Path.Combine(folder, UninstallerName)))
                DiagnosticLogService.LogAlways("WindowsSelfUpdate", $"Installationsart {kind}")
                Return kind
            End Function)

        ''' <summary>Setup, wenn das Setup einen Ordner eingetragen hat, das Programm aus genau
        ''' diesem Ordner läuft und der Deinstaller dort liegt; sonst ZIP. Ein ZIP, das jemand
        ''' anderswo entpackt hat, während ein Setup eingerichtet ist, bleibt damit ein ZIP. Rein
        ''' rechnend, Friend für den Prüfstand.</summary>
        Friend Shared Function DetectInstallKind(programFolderPath As String, registeredInstallDir As String,
                                                 uninstallerExists As Boolean) As WindowsInstallKind
            If NormalizeFolder(programFolderPath).Length = 0 Then Return WindowsInstallKind.None
            If uninstallerExists AndAlso NormalizeFolder(registeredInstallDir).Length > 0 AndAlso
               SameFolder(programFolderPath, registeredInstallDir) Then
                Return WindowsInstallKind.Setup
            End If
            Return WindowsInstallKind.Zip
        End Function

        ''' <summary>Ein Ordner in Windows-Schreibweise: "/" wird "\", ohne Trenner am Ende. Rein
        ''' über den Text, damit der Prüfstand unter Linux Windows-Pfade prüfen kann.</summary>
        Friend Shared Function NormalizeFolder(folder As String) As String
            If String.IsNullOrWhiteSpace(folder) Then Return ""
            Return folder.Trim().Replace("/"c, "\"c).TrimEnd("\"c)
        End Function

        ''' <summary>Derselbe Ordner unter Windows: ohne Rücksicht auf Groß- und Kleinschreibung.</summary>
        Friend Shared Function SameFolder(a As String, b As String) As Boolean
            Dim left = NormalizeFolder(a)
            Return left.Length > 0 AndAlso String.Equals(left, NormalizeFolder(b), StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Liegt <paramref name="candidate"/> in <paramref name="folder"/> oder ist er es?</summary>
        Friend Shared Function IsInsideFolder(candidate As String, folder As String) As Boolean
            Dim inner = NormalizeFolder(candidate)
            Dim outer = NormalizeFolder(folder)
            If inner.Length = 0 OrElse outer.Length = 0 Then Return False
            Return String.Equals(inner, outer, StringComparison.OrdinalIgnoreCase) OrElse
                   inner.StartsWith(outer & "\", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der erste der <paramref name="folders"/>, der im Programmordner liegt, sonst
        ''' leer. Ein Datenordner dort würde beim Tausch des Programmordners mitbewegt; das ZIP-Update
        ''' lehnt dann ab, statt Einstellungen oder Katalog aufs Spiel zu setzen.</summary>
        Friend Shared Function FindFolderInside(programFolderPath As String, folders As IEnumerable(Of String)) As String
            For Each folder In folders
                If IsInsideFolder(folder, programFolderPath) Then Return folder
            Next
            Return ""
        End Function

        ''' <summary>Der Ordner, den das Setup eingetragen hat. Das Setup schreibt ihn nach
        ''' SetRegView 64, also in die 64-Bit-Ansicht; leer, wenn es keinen gibt.</summary>
        Private Shared Function ReadRegisteredInstallDir() As String
            If Not OperatingSystem.IsWindows() Then Return ""
            Try
                Using hive = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,
                                                                     Microsoft.Win32.RegistryView.Registry64)
                    Using key = hive.OpenSubKey(RegistryKeyPath)
                        If key Is Nothing Then Return ""
                        Return If(TryCast(key.GetValue(RegistryValueName), String), "")
                    End Using
                End Using
            Catch ex As Exception When TypeOf ex Is Security.SecurityException OrElse TypeOf ex Is UnauthorizedAccessException OrElse
                                       TypeOf ex Is IOException
                DiagnosticLogService.LogException("WindowsSelfUpdate.Registry", ex)
                Return ""
            End Try
        End Function

        ''' <summary>Der Teil des Paketnamens für diese Architektur.</summary>
        Friend Shared Function ArchitectureTag(arch As Architecture) As String
            Return If(arch = Architecture.Arm64, "arm64", "x64")
        End Function

        ''' <summary>Sucht im Release "latest" das Paket für diese Installation. Nothing, wenn es
        ''' keines gibt.</summary>
        Public Shared Function FindReleasePackageAsync(cancel As CancellationToken) As Task(Of ReleasePackage)
            Dim kind = InstallKind
            Dim archTag = ArchitectureTag(RuntimeInformation.ProcessArchitecture)
            Return SelfUpdateService.FindPackageAsync(Function(body) ParseReleasePackage(body, kind, archTag), cancel)
        End Function

        ''' <summary>Das Setup gibt es nur für x64 (unter Windows auf ARM läuft es emuliert, und mit
        ''' ihm das Programm); das ZIP je Architektur des laufenden Programms. Friend für den
        ''' Prüfstand.</summary>
        Friend Shared Function ParseReleasePackage(json As String, kind As WindowsInstallKind, archTag As String) As ReleasePackage
            Dim pattern As Regex
            Select Case kind
                Case WindowsInstallKind.Setup
                    pattern = New Regex("^FerrumPix-(?<ver>[0-9][0-9A-Za-z.\-]{0,30})-win-x64-Setup\.exe$")
                Case WindowsInstallKind.Zip
                    pattern = New Regex("^FerrumPix-(?<ver>[0-9][0-9A-Za-z.\-]{0,30})-win-" & Regex.Escape(archTag) & "\.zip$")
                Case Else
                    Return Nothing
            End Select
            Return SelfUpdateService.ParsePackage(json, pattern, "WindowsSelfUpdate.Parse")
        End Function

        ''' <summary>Lädt und prüft das Paket. Leerer Text bei Erfolg, sonst der Satz für die
        ''' Anzeige. <paramref name="progress"/> bekommt den Anteil von 0 bis 1.</summary>
        Public Shared Async Function PrepareAsync(package As ReleasePackage, progress As IProgress(Of Double),
                                                  cancel As CancellationToken) As Task(Of String)
            Dim kind = InstallKind
            Dim folder = ProgramFolder
            If package Is Nothing OrElse folder.Length = 0 OrElse kind = WindowsInstallKind.None Then
                Return LocalizationService.T("Diese Fassung kann sich nicht selbst aktualisieren.")
            End If

            Dim parent As String
            Dim prefix As String
            If kind = WindowsInstallKind.Setup Then
                ' Das Setup braucht keinen Platz neben dem Programm; es kopiert selbst.
                parent = Path.GetTempPath()
                prefix = "FerrumPix-update"
            Else
                parent = Path.GetDirectoryName(folder)
                If String.IsNullOrEmpty(parent) Then Return LocalizationService.T("Diese Fassung kann sich nicht selbst aktualisieren.")
                Dim inside = FindFolderInside(folder, {AppFolders.ConfigRoot, AppFolders.DataRoot, AppFolders.ConfiguredDataFolder,
                                                       AppFolders.PendingDataFolder, ExtensionService.UserFolder,
                                                       DiagnosticLogService.LogFolder})
                If inside.Length > 0 Then
                    DiagnosticLogService.LogAlways("WindowsSelfUpdate", $"Daten im Programmordner: {inside}")
                    Return String.Format(LocalizationService.T("Einstellungen oder Daten liegen im Programmordner ({0}). Damit nichts davon verloren geht, bitte die neue Fassung von der Release-Seite laden und von Hand einsetzen."), inside)
                End If
                ' Getauscht wird der ganze Ordner. Das geht nur, wenn er nachweislich nur FerrumPix
                ' enthaelt; ein ZIP, das flach in Downloads oder auf den Desktop entpackt wurde, darf
                ' nie mitsamt fremden Dateien beiseitegelegt werden.
                Dim listed = ReadPackageList(folder)
                If listed Is Nothing Then
                    DiagnosticLogService.LogAlways("WindowsSelfUpdate", $"keine {PackageListName} in {folder}")
                    Return LocalizationService.T("Diese Fassung kann sich nicht selbst aktualisieren.")
                End If
                Dim foreign = FindForeignEntry(folder, listed)
                If foreign.Length > 0 Then
                    DiagnosticLogService.LogAlways("WindowsSelfUpdate", $"fremder Eintrag im Programmordner: {foreign}")
                    Return String.Format(LocalizationService.T("Im Programmordner liegt mehr als FerrumPix ({0}). Damit nichts davon verloren geht, bitte die neue Fassung von der Release-Seite laden und in einen eigenen Ordner entpacken."), foreign)
                End If
                ' Neben dem Programmordner, damit der Tausch ein Umbenennen auf derselben Platte ist.
                prefix = "." & Path.GetFileName(folder) & "-update"
            End If

            If Not SelfUpdateService.AcquireLock() Then
                Return LocalizationService.T("Ein anderes laufendes FerrumPix hat bereits eine Aktualisierung geladen oder lädt sie gerade. Sie wird eingesetzt, wenn es beendet wird.")
            End If
            ' Ein frueherer Lauf dieses Prozesses (sollte nicht vorkommen, der Hinweis fragt dann
            ' nur noch nach dem Neustart) gibt seinen Ordner frei.
            If _stagingFolder.Length > 0 Then SelfUpdateService.TryDelete(_stagingFolder, "WindowsSelfUpdate.Cleanup")
            ClearPending()
            SelfUpdateService.RemoveOrphanedStaging(parent, prefix, DateTime.UtcNow, AddressOf SelfUpdateService.IsProcessAlive, "WindowsSelfUpdate.Cleanup")
            Dim staging = Path.Combine(parent, SelfUpdateService.NewStagingName(prefix))
            Try
                Directory.CreateDirectory(staging)
            Catch ex As Exception When TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is IOException
                DiagnosticLogService.LogException("WindowsSelfUpdate.Staging", ex)
                SelfUpdateService.ReleaseLock()
                Return String.Format(LocalizationService.T("FerrumPix darf in {0} nicht schreiben. Bitte die neue Fassung von der Release-Seite laden und von Hand ersetzen."),
                                     parent)
            End Try

            Dim staged As String = ""
            Try
                If kind = WindowsInstallKind.Setup Then
                    Dim setupPath = Path.Combine(staging, "FerrumPix-Setup.exe")
                    Dim problem = Await SelfUpdateService.DownloadVerifiedAsync(package, setupPath, progress, cancel, "WindowsSelfUpdate")
                    If problem.Length > 0 Then Return problem
                    staged = setupPath
                Else
                    Dim zipPath = Path.Combine(staging, "update.zip")
                    Dim problem = Await SelfUpdateService.DownloadVerifiedAsync(package, zipPath, progress, cancel, "WindowsSelfUpdate")
                    If problem.Length > 0 Then Return problem
                    Dim unpacked = Path.Combine(staging, "unpacked")
                    Await Task.Run(Sub() ZipFile.ExtractToDirectory(zipPath, unpacked), cancel)
                    File.Delete(zipPath)
                    ' Das ZIP traegt das Programm flach im Wurzelordner (package.sh: zip -r aus dem
                    ' Ausgabeordner heraus).
                    If Not File.Exists(Path.Combine(unpacked, ProgramFileName)) Then
                        Return LocalizationService.T("Das Paket enthält kein vollständiges FerrumPix.")
                    End If
                    staged = unpacked
                End If
                _pendingKind = kind
                _stagedPath = staged
                _stagingFolder = staging
                Return ""
            Catch ex As OperationCanceledException
                SelfUpdateService.TryDelete(staging, "WindowsSelfUpdate.Cleanup")
                Throw
            Catch ex As Exception When TypeOf ex Is HttpRequestException OrElse TypeOf ex Is IOException OrElse
                                       TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is InvalidDataException OrElse
                                       TypeOf ex Is TimeoutException
                DiagnosticLogService.LogException("WindowsSelfUpdate.Prepare", ex)
                SelfUpdateService.TryDelete(staging, "WindowsSelfUpdate.Cleanup")
                Return LocalizationService.T("Die Aktualisierung ist fehlgeschlagen. Die laufende Fassung bleibt unverändert.")
            Finally
                If _stagedPath.Length = 0 Then
                    SelfUpdateService.TryDelete(staging, "WindowsSelfUpdate.Cleanup")
                    SelfUpdateService.ReleaseLock()
                End If
            End Try
        End Function

        ''' <summary>Die Inhaltsliste im Wurzelordner des ZIPs (package.sh,
        ''' write_package_file_list): jede Datei des Pakets, relativ, mit "/".</summary>
        Friend Const PackageListName As String = "FerrumPix-files.txt"

        ''' <summary>Der einzige Eintrag, der im Programmordner liegen darf, ohne zum Paket zu
        ''' gehören: dort sucht AiModelService von Hand dazugelegte Modelle. Er wandert beim Tausch
        ''' in den neuen Ordner.</summary>
        Friend Const KeptFolderName As String = "Modelle"

        ''' <summary>Die Inhaltsliste des laufenden Pakets, Nothing ohne Liste oder unlesbar.</summary>
        Friend Shared Function ReadPackageList(programFolderPath As String) As List(Of String)
            Dim listFile = Path.Combine(programFolderPath, PackageListName)
            Try
                If Not File.Exists(listFile) Then Return Nothing
                Return File.ReadAllLines(listFile).ToList()
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("WindowsSelfUpdate.List", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein relativer Pfad mit "/" als Trenner, ohne Trenner an den Enden.</summary>
        Private Shared Function NormalizeRelative(relative As String) As String
            Return If(relative, "").Trim().Replace("\"c, "/"c).Trim("/"c)
        End Function

        ''' <summary>Der erste Eintrag im Programmordner (relativ, mit "/"), der weder in
        ''' <paramref name="listedFiles"/> steht noch ein Ordner auf dem Weg zu einer gelisteten
        ''' Datei ist noch unter <see cref="KeptFolderName"/> liegt; leer, wenn es keinen gibt. Ein
        ''' Ordner, der sich nicht ganz lesen lässt, gilt selbst als fremd. Ohne Rücksicht auf Groß-
        ''' und Kleinschreibung wie unter Windows. Friend für den Prüfstand; dieselbe Regel steht im
        ''' Skript (Find-Foreign), weil sich der Ordner bis zum Beenden noch ändern kann.</summary>
        Friend Shared Function FindForeignEntry(programFolderPath As String, listedFiles As IEnumerable(Of String)) As String
            Dim files As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim folders As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each line In listedFiles
                Dim relative = NormalizeRelative(line)
                If relative.Length = 0 Then Continue For
                files.Add(relative)
                Dim cut = relative.LastIndexOf("/"c)
                While cut > 0
                    relative = relative.Substring(0, cut)
                    folders.Add(relative)
                    cut = relative.LastIndexOf("/"c)
                End While
            Next
            Try
                For Each entry In Directory.EnumerateFileSystemEntries(programFolderPath, "*", SearchOption.AllDirectories)
                    Dim relative = NormalizeRelative(Path.GetRelativePath(programFolderPath, entry))
                    If String.Equals(relative, KeptFolderName, StringComparison.OrdinalIgnoreCase) OrElse
                       relative.StartsWith(KeptFolderName & "/", StringComparison.OrdinalIgnoreCase) Then Continue For
                    If Directory.Exists(entry) Then
                        If Not folders.Contains(relative) Then Return relative
                    ElseIf Not files.Contains(relative) Then
                        Return relative
                    End If
                Next
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("WindowsSelfUpdate.Foreign", ex)
                Return programFolderPath
            End Try
            Return ""
        End Function

        ''' <summary>Wird beim endgültigen Schließen des Hauptfensters gerufen, NACHDEM die
        ''' Einstellungen geschrieben sind. Startet das Skript, das auf das Ende dieses Prozesses
        ''' wartet. Ohne bereitliegende Fassung tut es nichts.</summary>
        Public Shared Sub LaunchPendingSwap()
            If _swapStarted OrElse _stagedPath.Length = 0 OrElse Not OperatingSystem.IsWindows() Then Return
            Try
                Dim script = Path.Combine(_stagingFolder, "swap.ps1")
                ' Mit BOM: Windows PowerShell 5.1 liest ein Skript ohne BOM in der ANSI-Codepage.
                ' Der Text ist ASCII, die BOM sichert nur ab, falls das einmal nicht mehr gilt.
                File.WriteAllText(script, UpdateScript, New UTF8Encoding(True))
                ' Den Ordner anlegen: das Protokoll legt ihn erst beim ersten Eintrag an.
                Directory.CreateDirectory(DiagnosticLogService.LogFolder)
                Dim log = Path.Combine(DiagnosticLogService.LogFolder, "windows-update.log")
                ' Mit vollem Pfad aus dem Systemordner, nicht ueber PATH. Ohne Fenster: das Skript
                ' hat keine Ausgabe fuer jemanden, und ein Konsolenfenster nach dem Beenden irritiert.
                ' Unter Windows endet ein Kindprozess nicht mit dem Elternprozess; abgekoppelt ist
                ' es damit schon.
                Dim shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
                Dim info = ScriptStartInfo(shell, ScriptArguments(script, Environment.ProcessId, _pendingKind, ProgramFolder, _stagedPath,
                                                                  _stagingFolder, RelaunchAfterSwap, log))
                Using Process.Start(info)
                End Using
                _swapStarted = True
            Catch ex As Exception
                DiagnosticLogService.LogException("WindowsSelfUpdate.Launch", ex)
            End Try
        End Sub

        ''' <summary>Der Start des Skripts. MIT EIGENEM ARBEITSORDNER: ohne ihn erbt PowerShell den
        ''' von FerrumPix, und der ist beim ZIP oft der Programmordner (der Explorer startet ein
        ''' Programm mit dessen Ordner als Arbeitsordner). Windows sperrt dann das Umbenennen des
        ''' Programmordners, solange das Skript läuft, und der Tausch scheiterte jedes Mal. Der
        ''' Ordner für temporäre Dateien liegt nie im Programmordner und bleibt bestehen; der
        ''' Arbeitsordner des Updates nicht, ihn löscht das Skript am Ende. Friend für den
        ''' Prüfstand.</summary>
        Friend Shared Function ScriptStartInfo(shell As String, arguments As IEnumerable(Of String)) As ProcessStartInfo
            Dim info As New ProcessStartInfo(shell) With {.UseShellExecute = False, .CreateNoWindow = True,
                                                          .WorkingDirectory = Path.GetTempPath()}
            For Each arg In arguments
                info.ArgumentList.Add(arg)
            Next
            Return info
        End Function

        ''' <summary>Die Befehlszeile für PowerShell. -ExecutionPolicy Bypass gilt nur für diesen
        ''' Aufruf; eine per Gruppenrichtlinie erzwungene Richtlinie geht trotzdem vor. Friend für
        ''' den Prüfstand, der das Skript mit denselben Argumenten unter pwsh laufen lässt.</summary>
        Friend Shared Function ScriptArguments(script As String, processId As Integer, kind As WindowsInstallKind,
                                               programFolderPath As String, staged As String, staging As String,
                                               relaunch As Boolean, log As String) As List(Of String)
            Return New List(Of String) From {
                "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-ProcessId", processId.ToString(CultureInfo.InvariantCulture),
                "-Kind", If(kind = WindowsInstallKind.Setup, "Setup", "Zip"),
                "-Program", programFolderPath,
                "-Staged", staged,
                "-Staging", staging,
                "-Relaunch", If(relaunch, "1", "0"),
                "-Log", log}
        End Function

        ''' <summary>Das Skript zum Einsetzen, für Windows PowerShell 5.1 (keine Sprachmittel aus
        ''' PowerShell 7). Rückgabe 0: eingesetzt; 1: nichts verändert, die bisherige Fassung gilt;
        ''' 2: die neue Fassung ließ sich nicht einsetzen UND die alte nicht zurückholen, sie liegt
        ''' unter "...update-old-Zeitstempel" (steht im Protokoll); 3: das Setup ist nach 30 Minuten
        ''' nicht fertig, kein Neustart. Pfade nur über die .NET-Aufrufe,
        ''' nie über Befehle mit Platzhaltern: eckige Klammern im Pfad wären dort Muster. Friend für
        ''' den Prüfstand.</summary>
        Friend Const UpdateScript As String =
"param(
  [int]$ProcessId,
  [string]$Kind,
  [string]$Program,
  [string]$Staged,
  [string]$Staging,
  [string]$Relaunch,
  [string]$Log
)
$ErrorActionPreference = 'Stop'

function Write-Log([string]$text) {
  $line = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') + ' ' + $text + [Environment]::NewLine
  try { [System.IO.File]::AppendAllText($Log, $line) } catch { }
}

# Arbeitsordner ausserhalb des Programmordners: ein Prozess, dessen Arbeitsordner im Programmordner
# liegt, sperrt unter Windows dessen Umbenennen. Set-Location allein aendert den Ordner des
# Prozesses nicht, darum beides.
$SafeFolder = [System.IO.Path]::GetTempPath()
try {
  [System.IO.Directory]::SetCurrentDirectory($SafeFolder)
  Set-Location -LiteralPath $SafeFolder
} catch { Write-Log ('Arbeitsordner nicht gewechselt: ' + $_.Exception.Message) }
Write-Log ('Arbeitsordner ' + [System.IO.Directory]::GetCurrentDirectory())

$ListName = 'FerrumPix-files.txt'
$KeptName = 'Modelle'

# Die Inhaltsliste des Pakets als Menge: 'f:' vor Dateien, 'd:' vor den Ordnern auf dem Weg dorthin.
function Get-Listed([string]$root) {
  $file = [System.IO.Path]::Combine($root, $ListName)
  if (-not [System.IO.File]::Exists($file)) { return $null }
  $set = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
  foreach ($line in [System.IO.File]::ReadAllLines($file)) {
    $rel = $line.Trim().Replace('\', '/').Trim('/')
    if ($rel.Length -eq 0) { continue }
    $null = $set.Add('f:' + $rel)
    $cut = $rel.LastIndexOf('/')
    while ($cut -gt 0) {
      $rel = $rel.Substring(0, $cut)
      $null = $set.Add('d:' + $rel)
      $cut = $rel.LastIndexOf('/')
    }
  }
  return ,$set
}

# Der erste Eintrag unter $root, der nicht zum Paket gehoert und nicht unter Modelle liegt; leer,
# wenn es keinen gibt. Dieselbe Regel wie FindForeignEntry in FerrumPix.
function Find-Foreign([string]$root, $listed) {
  $all = [System.IO.SearchOption]::AllDirectories
  foreach ($entry in [System.IO.Directory]::EnumerateFileSystemEntries($root, '*', $all)) {
    $rel = $entry.Substring($root.Length).Replace('\', '/').Trim('/')
    if (($rel -ieq $KeptName) -or $rel.StartsWith($KeptName + '/', [System.StringComparison]::OrdinalIgnoreCase)) { continue }
    if ([System.IO.Directory]::Exists($entry)) {
      if (-not $listed.Contains('d:' + $rel)) { return $rel }
    } elseif (-not $listed.Contains('f:' + $rel)) { return $rel }
  }
  return ''
}

function Remove-Staging {
  try {
    if ([System.IO.Directory]::Exists($Staging)) { [System.IO.Directory]::Delete($Staging, $true) }
  } catch { Write-Log ('Arbeitsordner bleibt liegen: ' + $_.Exception.Message) }
}

# Startet FerrumPix aus dem Programmordner mit den Rechten dieses Skripts, also des Nutzers. Nicht,
# wenn in dieser Sitzung schon eines laeuft (von Hand gestartet, waehrend das Setup lief). Arbeitsordner
# ist das Profil des Nutzers, nicht der Programmordner: FerrumPix braucht keinen dort, und so
# sperrt der neu gestartete Prozess das naechste Umbenennen nicht.
function Start-FerrumPix {
  if ($Relaunch -ne '1') { return }
  try {
    $session = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
    $others = @(Get-Process -Name 'FerrumPix' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session })
    if ($others.Count -gt 0) { Write-Log 'FerrumPix laeuft bereits, kein zweiter Start'; return }
  } catch { Write-Log ('Pruefung auf laufendes FerrumPix gescheitert: ' + $_.Exception.Message) }
  $exe = [System.IO.Path]::Combine($Program, 'FerrumPix.exe')
  if (-not [System.IO.File]::Exists($exe)) { Write-Log 'kein Programm zum Neustart'; return }
  $startFolder = [Environment]::GetFolderPath('UserProfile')
  if ([string]::IsNullOrEmpty($startFolder) -or -not [System.IO.Directory]::Exists($startFolder)) { $startFolder = $SafeFolder }
  try {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.WorkingDirectory = $startFolder
    $info.UseShellExecute = $true
    $null = [System.Diagnostics.Process]::Start($info)
  } catch { Write-Log ('Neustart gescheitert: ' + $_.Exception.Message) }
}

# Wiederholt einen Schritt, bis Sperren (Virenscanner, Explorer, ausklingender Prozess) weg sind.
function Invoke-Retry([scriptblock]$Action, [int]$Tries) {
  for ($i = 1; $i -le $Tries; $i++) {
    try { $null = & $Action; return $true } catch {
      if ($i -eq $Tries) { Write-Log ('gescheitert: ' + $_.Exception.Message) }
      Start-Sleep -Milliseconds 400
    }
  }
  return $false
}

Write-Log ('Aktualisierung (' + $Kind + ') wartet auf Prozess ' + $ProcessId)
$running = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
if ($null -ne $running) {
  if (-not $running.WaitForExit(300000)) { Write-Log 'Prozess endet nicht, nichts eingesetzt'; Remove-Staging; exit 1 }
}

if ($Kind -eq 'Setup') {
  if (-not [System.IO.File]::Exists($Staged)) { Write-Log 'Setup fehlt, nichts eingesetzt'; Remove-Staging; Start-FerrumPix; exit 1 }
  # Im stillen Lauf bricht das Setup ab (1618), solange irgendein FerrumPix.exe laeuft.
  $waited = 0
  while (@(Get-Process -Name 'FerrumPix' -ErrorAction SilentlyContinue).Count -gt 0) {
    $waited++
    if ($waited -gt 300) { Write-Log 'ein anderes FerrumPix laeuft noch, Setup nicht gestartet'; Remove-Staging; exit 1 }
    Start-Sleep -Milliseconds 200
  }
  $code = -1
  try {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Staged
    # /D muss als Letztes stehen und ohne Anfuehrungszeichen, auch mit Leerzeichen im Pfad.
    $info.Arguments = '/S /D=' + $Program
    $info.Verb = 'runas'
    $info.UseShellExecute = $true
    $setup = [System.Diagnostics.Process]::Start($info)
  } catch {
    Write-Log ('Setup nicht gestartet (Rueckfrage abgelehnt?): ' + $_.Exception.Message)
    Remove-Staging; Start-FerrumPix; exit 1
  }
  if ($null -eq $setup) { Write-Log 'Setup nicht gestartet'; Remove-Staging; Start-FerrumPix; exit 1 }
  # Mit Grenze: ein Setup, das nach einer halben Stunde nicht fertig ist, haengt oder wartet auf
  # etwas. Dann kein Neustart (er liefe in eine halbe Installation) und das Setup bleibt liegen,
  # es ist ja noch in Gebrauch.
  if (-not $setup.WaitForExit(1800000)) {
    Write-Log 'Setup nach 30 Minuten nicht fertig, kein Neustart'
    exit 3
  }
  $code = $setup.ExitCode
  Write-Log ('Setup beendet mit ' + $code)
  Remove-Staging
  Start-FerrumPix
  if ($code -eq 0) { exit 0 }
  exit 1
}

if ($Kind -ne 'Zip') { Write-Log ('unbekannte Art ' + $Kind); Remove-Staging; exit 1 }

if (-not [System.IO.File]::Exists([System.IO.Path]::Combine($Staged, 'FerrumPix.exe'))) {
  Write-Log 'neue Fassung unvollstaendig, nichts getauscht'; Remove-Staging; Start-FerrumPix; exit 1
}
# Getauscht wird nur ein Ordner, der nachweislich nur FerrumPix enthaelt. FerrumPix hat das vor dem
# Laden schon geprueft; bis zum Beenden kann aber etwas dazugekommen sein.
$listed = $null
try { $listed = Get-Listed $Program } catch { Write-Log ('Inhaltsliste unlesbar: ' + $_.Exception.Message) }
if ($null -eq $listed) { Write-Log 'keine Inhaltsliste im Programmordner, nichts getauscht'; Remove-Staging; Start-FerrumPix; exit 1 }
$foreign = ''
try { $foreign = Find-Foreign $Program $listed } catch { $foreign = '(Programmordner nicht lesbar: ' + $_.Exception.Message + ')' }
if ($foreign.Length -gt 0) {
  Write-Log ('im Programmordner liegt mehr als FerrumPix (' + $foreign + '), nichts getauscht'); Remove-Staging; Start-FerrumPix; exit 1
}
# Eigener Name je Lauf: ein Rest eines frueheren Laufs kann Zurueckgeholtes enthalten und wird
# nie geloescht.
$old = $Program + '.update-old-' + (Get-Date).ToString('yyyyMMddHHmmss')
if (-not (Invoke-Retry { [System.IO.Directory]::Move($Program, $old) } 150)) {
  Write-Log 'Programmordner gesperrt, nichts getauscht'; Remove-Staging; Start-FerrumPix; exit 1
}
if (-not (Invoke-Retry { [System.IO.Directory]::Move($Staged, $Program) } 25)) {
  Write-Log 'neue Fassung nicht einsetzbar, die alte kommt zurueck'
  if (Invoke-Retry { [System.IO.Directory]::Move($old, $Program) } 150) {
    Remove-Staging; Start-FerrumPix; exit 1
  }
  Write-Log ('DIE BISHERIGE FASSUNG LIEGT UNTER ' + $old)
  exit 2
}
# Was nicht im alten Paket stand (nach der Pruefung oben nur Modelle), wandert zurueck. Was im alten
# Paket stand, bleibt zurueck, auch eine Bibliothek, die die neue Fassung nicht mehr mitbringt.
$complete = $true
foreach ($entry in [System.IO.Directory]::GetFileSystemEntries($old)) {
  $name = [System.IO.Path]::GetFileName($entry)
  if ($listed.Contains('f:' + $name) -or $listed.Contains('d:' + $name)) { continue }
  $target = [System.IO.Path]::Combine($Program, $name)
  if ([System.IO.File]::Exists($target) -or [System.IO.Directory]::Exists($target)) {
    $complete = $false
    Write-Log ('nicht zurueckgeholt, die neue Fassung bringt es selbst mit: ' + $name)
    continue
  }
  try {
    if ([System.IO.Directory]::Exists($entry)) { [System.IO.Directory]::Move($entry, $target) }
    else { [System.IO.File]::Move($entry, $target) }
    Write-Log ('behalten: ' + $name)
  } catch {
    $complete = $false
    Write-Log ('nicht zurueckgeholt: ' + $name + ': ' + $_.Exception.Message)
  }
}
# Geloescht wird die bisherige Fassung nur, wenn darin nachweislich nichts als das alte Paket liegt;
# im Zweifel bleibt sie stehen.
if ($complete) {
  $rest = ''
  try { $rest = Find-Foreign $old $listed } catch { $rest = '(nicht lesbar)' }
  if ($rest.Length -eq 0) {
    try { [System.IO.Directory]::Delete($old, $true) } catch { Write-Log ('bisherige Fassung bleibt unter ' + $old + ': ' + $_.Exception.Message) }
  } else {
    Write-Log ('bisherige Fassung bleibt unter ' + $old + ', darin liegt noch ' + $rest)
  }
} else {
  Write-Log ('bisherige Fassung bleibt unter ' + $old)
}
Remove-Staging
Write-Log 'Austausch fertig'
Start-FerrumPix
exit 0
"

        Private Shared Sub ClearPending()
            _pendingKind = WindowsInstallKind.None
            _stagedPath = ""
            _stagingFolder = ""
        End Sub

    End Class

End Namespace
