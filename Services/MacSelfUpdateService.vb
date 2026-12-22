Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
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

    ''' <summary>Aktualisiert das macOS-Bündel aus dem ZIP des Releases selbst.
    '''
    ''' WARUM: Das Bündel ist nur ad hoc signiert. Ein ZIP aus dem Browser trägt die
    ''' Quarantänemarke, und macOS verlangt danach bei jeder neuen Fassung die Freigabe unter
    ''' Datenschutz und Sicherheit. Lädt FerrumPix das ZIP selbst, bekommt es keine Marke (gemessen
    ''' auf macOS 26: HttpClient und ZipFile setzen keine, das Siegel bleibt gültig), und die neue
    ''' Fassung startet ohne Rückfrage.
    '''
    ''' ABLAUF: Paket des Releases zur Architektur suchen, laden, gegen die Prüfsumme des Releases
    ''' prüfen, neben dem Bündel entpacken, das Siegel prüfen. Ausgetauscht wird erst, wenn
    ''' FerrumPix beendet ist: .NET lädt manche Bibliotheken erst beim ersten Gebrauch, ein
    ''' Austausch im Lauf ergäbe einen Mischstand. Das übernimmt ein kleines Skript, das auf das
    ''' Ende des Prozesses wartet, das alte Bündel beiseitelegt, das neue an seinen Platz setzt und
    ''' es startet. Scheitert ein Schritt, kommt das alte zurück.
    '''
    ''' Nur für das Bündel aus dem macOS-ZIP. Im Browser-Modus nicht: dort sitzt niemand vor dem
    ''' Fenster, das neu startet.</summary>
    Public NotInheritable Class MacSelfUpdateService

        Private Sub New()
        End Sub

        Private Shared _stagedBundle As String = ""
        Private Shared _stagingFolder As String = ""
        Private Shared _swapStarted As Boolean

        ''' <summary>Neu starten nach dem Austausch? Sonst wird nur beim Beenden ausgetauscht.</summary>
        Public Shared Property RelaunchAfterSwap As Boolean

        ''' <summary>Liegt eine geprüfte neue Fassung bereit, die beim Beenden eingesetzt wird?</summary>
        Public Shared ReadOnly Property HasPendingUpdate As Boolean
            Get
                Return _stagedBundle.Length > 0
            End Get
        End Property

        ''' <summary>Kann diese Fassung sich selbst aktualisieren?</summary>
        Public Shared ReadOnly Property IsSupported As Boolean
            Get
                Return OperatingSystem.IsMacOS() AndAlso Not BrowserBridge.IsActive AndAlso
                       CurrentBundlePath.Length > 0
            End Get
        End Property

        ''' <summary>Das laufende Bündel (".../FerrumPix.app"), leer außerhalb eines Bündels.</summary>
        Public Shared ReadOnly Property CurrentBundlePath As String
            Get
                Return BundlePathFrom(AppContext.BaseDirectory)
            End Get
        End Property

        ''' <summary>Aus ".../Name.app/Contents/MacOS/" das Bündel. Friend für den Prüfstand.</summary>
        Friend Shared Function BundlePathFrom(baseDirectory As String) As String
            If String.IsNullOrWhiteSpace(baseDirectory) Then Return ""
            Dim macos = baseDirectory.TrimEnd("/"c)
            If Not String.Equals(Path.GetFileName(macos), "MacOS", StringComparison.Ordinal) Then Return ""
            Dim contents = Path.GetDirectoryName(macos)
            If contents Is Nothing OrElse Not String.Equals(Path.GetFileName(contents), "Contents", StringComparison.Ordinal) Then Return ""
            Dim bundle = Path.GetDirectoryName(contents)
            If bundle Is Nothing OrElse Not bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) Then Return ""
            Return bundle
        End Function

        ''' <summary>Der Teil des Paketnamens für diese Architektur.</summary>
        Friend Shared Function ArchitectureTag(arch As Architecture) As String
            Return If(arch = Architecture.Arm64, "arm64", "x64")
        End Function

        ''' <summary>Sucht im Release "latest" das ZIP für diese Architektur. Nothing, wenn es
        ''' (noch) keines gibt: zwischen dem Release-Lauf und dem macOS-Lauf steht eine neue
        ''' Fassung ohne macOS-Pakete da.</summary>
        Public Shared Function FindReleasePackageAsync(cancel As CancellationToken) As Task(Of ReleasePackage)
            Dim archTag = ArchitectureTag(RuntimeInformation.ProcessArchitecture)
            Return SelfUpdateService.FindPackageAsync(Function(body) ParseReleasePackage(body, archTag), cancel)
        End Function

        ''' <summary>Liest aus der Antwort der Release-Schnittstelle das passende Paket. Fehlt die
        ''' Prüfsumme, gilt das Paket als nicht vorhanden: ungeprüft wird nichts eingesetzt.
        ''' Friend für den Prüfstand.</summary>
        Friend Shared Function ParseReleasePackage(json As String, archTag As String) As ReleasePackage
            Dim pattern = New Regex("^FerrumPix-(?<ver>[0-9][0-9A-Za-z.\-]{0,30})-osx-" & Regex.Escape(archTag) & "-unsigned\.app\.zip$")
            Return SelfUpdateService.ParsePackage(json, pattern, "MacSelfUpdate.Parse")
        End Function

        ''' <summary>Lädt, prüft und entpackt das Paket neben das laufende Bündel. Zurück kommt
        ''' leerer Text bei Erfolg, sonst der Satz für die Anzeige. <paramref name="progress"/>
        ''' bekommt den Anteil von 0 bis 1.</summary>
        Public Shared Async Function PrepareAsync(package As ReleasePackage, progress As IProgress(Of Double),
                                                  cancel As CancellationToken) As Task(Of String)
            Dim bundle = CurrentBundlePath
            If bundle.Length = 0 OrElse package Is Nothing Then Return LocalizationService.T("Diese Fassung kann sich nicht selbst aktualisieren.")
            Dim parent = Path.GetDirectoryName(bundle)
            ' Von Hand ins Bündel gelegte Modelle gingen mit dem alten Bündel verloren, und sie ins
            ' neue zu legen, veränderte dessen versiegelten Inhalt. Der Modellordner des Nutzers
            ' wird zuerst durchsucht, dort wirken sie genauso.
            Dim bundledModels = FindBundledUserModels(bundle)
            If bundledModels.Length > 0 Then
                DiagnosticLogService.LogAlways("MacSelfUpdate", $"eigene Modelle im Bündel: {bundledModels}")
                Return String.Format(LocalizationService.T("Im Programmbündel liegen eigene Modelle ({0}). Sie gingen beim Aktualisieren verloren. Bitte sie in den Modellordner verschieben ({1}), dort findet FerrumPix sie ebenso, und dann erneut aktualisieren."),
                                     bundledModels, AiModelService.ModelFolder)
            End If
            If Not SelfUpdateService.AcquireLock() Then
                Return LocalizationService.T("Ein anderes laufendes FerrumPix hat bereits eine Aktualisierung geladen oder lädt sie gerade. Sie wird eingesetzt, wenn es beendet wird.")
            End If
            If _stagingFolder.Length > 0 Then TryDelete(_stagingFolder)
            ClearPending()
            ' Neben dem Bündel, damit der Austausch ein Umbenennen auf derselben Platte ist; je Lauf
            ' ein eigener Ordner.
            Dim prefix = "." & Path.GetFileNameWithoutExtension(bundle) & "-update"
            SelfUpdateService.RemoveOrphanedStaging(parent, prefix, DateTime.UtcNow, AddressOf SelfUpdateService.IsProcessAlive, "MacSelfUpdate.Cleanup")
            Dim staging = Path.Combine(parent, SelfUpdateService.NewStagingName(prefix))
            Try
                Directory.CreateDirectory(staging)
            Catch ex As Exception When TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is IOException
                DiagnosticLogService.LogException("MacSelfUpdate.Staging", ex)
                SelfUpdateService.ReleaseLock()
                Return String.Format(LocalizationService.T("FerrumPix darf in {0} nicht schreiben. Bitte die neue Fassung von der Release-Seite laden und von Hand ersetzen."), parent)
            End Try

            Dim zipPath = Path.Combine(staging, "update.zip")
            Try
                Dim downloadProblem = Await SelfUpdateService.DownloadVerifiedAsync(package, zipPath, progress, cancel, "MacSelfUpdate")
                If downloadProblem.Length > 0 Then Return downloadProblem

                Dim unpacked = Path.Combine(staging, "unpacked")
                Await Task.Run(Sub() ZipFile.ExtractToDirectory(zipPath, unpacked), cancel)
                File.Delete(zipPath)
                Dim apps = Directory.GetDirectories(unpacked, "*.app")
                Dim main = If(apps.Length = 1, Path.Combine(apps(0), "Contents", "MacOS", "FerrumPix"), "")
                If main.Length = 0 OrElse Not File.Exists(main) OrElse
                   (File.GetUnixFileMode(main) And UnixFileMode.UserExecute) = 0 Then
                    Return LocalizationService.T("Das Paket enthält kein vollständiges FerrumPix.")
                End If
                If Not Await VerifySealAsync(apps(0), cancel) Then
                    Return LocalizationService.T("Das Siegel der neuen Fassung ist nicht gültig. Sie wurde nicht eingesetzt.")
                End If
                _stagedBundle = apps(0)
                _stagingFolder = staging
                Return ""
            Catch ex As OperationCanceledException
                TryDelete(staging)
                Throw
            Catch ex As Exception When TypeOf ex Is HttpRequestException OrElse TypeOf ex Is IOException OrElse
                                       TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is InvalidDataException OrElse
                                       TypeOf ex Is TimeoutException
                DiagnosticLogService.LogException("MacSelfUpdate.Prepare", ex)
                TryDelete(staging)
                Return LocalizationService.T("Die Aktualisierung ist fehlgeschlagen. Die laufende Fassung bleibt unverändert.")
            Finally
                If _stagedBundle.Length = 0 Then
                    TryDelete(staging)
                    SelfUpdateService.ReleaseLock()
                End If
            End Try
        End Function

        ''' <summary>Der Ordner "Modelle" neben dem Programm im Bündel (Contents/MacOS/Modelle; dort
        ''' sucht AiModelService.SearchPaths), wenn er etwas enthält; sonst leer. Das Paket bringt
        ''' keinen mit (package.sh), was dort liegt, hat also jemand von Hand dazugelegt. Friend für
        ''' den Prüfstand.</summary>
        Friend Shared Function FindBundledUserModels(bundle As String) As String
            If String.IsNullOrEmpty(bundle) Then Return ""
            Dim models = Path.Combine(bundle, "Contents", "MacOS", "Modelle")
            Try
                If Directory.Exists(models) AndAlso Directory.EnumerateFileSystemEntries(models).Any() Then Return models
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("MacSelfUpdate.Models", ex)
                Return models
            End Try
            Return ""
        End Function

        ''' <summary>Prüft das Siegel mit dem Werkzeug des Systems. Was es nicht gibt oder was
        ''' scheitert, gilt als ungültig.</summary>
        Private Shared Async Function VerifySealAsync(app As String, cancel As CancellationToken) As Task(Of Boolean)
            Try
                Dim info As New ProcessStartInfo("/usr/bin/codesign") With {
                    .UseShellExecute = False, .RedirectStandardError = True, .RedirectStandardOutput = True}
                For Each arg In {"--verify", "--deep", "--strict", app}
                    info.ArgumentList.Add(arg)
                Next
                Using p = Process.Start(info)
                    If p Is Nothing Then Return False
                    Dim errText = p.StandardError.ReadToEndAsync(cancel)
                    Await p.WaitForExitAsync(cancel)
                    If p.ExitCode <> 0 Then DiagnosticLogService.LogAlways("MacSelfUpdate", "codesign " & Await errText)
                    Return p.ExitCode = 0
                End Using
            Catch ex As Exception When TypeOf ex Is System.ComponentModel.Win32Exception OrElse TypeOf ex Is InvalidOperationException
                DiagnosticLogService.LogException("MacSelfUpdate.Seal", ex)
                Return False
            End Try
        End Function

        ''' <summary>Wird beim endgültigen Schließen des Hauptfensters gerufen, NACHDEM die
        ''' Einstellungen geschrieben sind. Startet das Austauschskript, das auf das Ende dieses
        ''' Prozesses wartet. Ohne bereitliegende Fassung tut es nichts.</summary>
        Public Shared Sub LaunchPendingSwap()
            If _swapStarted OrElse _stagedBundle.Length = 0 Then Return
            Dim bundle = CurrentBundlePath
            If bundle.Length = 0 Then Return
            Try
                Dim script = Path.Combine(_stagingFolder, "swap.sh")
                File.WriteAllText(script, SwapScript, New UTF8Encoding(False))
                ' Den Ordner anlegen: das Protokoll legt ihn erst beim ersten Eintrag an, und eine
                ' Umleitung in einen fehlenden Ordner liesse die Shell den Befehl gar nicht starten.
                Directory.CreateDirectory(DiagnosticLogService.LogFolder)
                Dim log = Path.Combine(DiagnosticLogService.LogFolder, "macos-update.log")
                ' Ueber eine Shell mit "&" abgekoppelt: das Skript ueberlebt das Ende dieses
                ' Prozesses und haengt an keiner seiner Ausgaben. Ohne nohup: eine aus der
                ' Oberflaeche gestartete Anwendung hat kein Terminal, das ein SIGHUP schicken
                ' koennte, und nohup bricht ohne Terminal unter Umstaenden selbst ab.
                Dim info As New ProcessStartInfo("/bin/sh") With {.UseShellExecute = False}
                info.ArgumentList.Add("-c")
                info.ArgumentList.Add("/bin/sh ""$0"" ""$1"" ""$2"" ""$3"" ""$4"" ""$5"" >>""$6"" 2>&1 </dev/null &")
                For Each arg In {script, Environment.ProcessId.ToString(Globalization.CultureInfo.InvariantCulture),
                                 bundle, _stagedBundle, _stagingFolder, If(RelaunchAfterSwap, "1", "0"), log}
                    info.ArgumentList.Add(arg)
                Next
                Using Process.Start(info)
                End Using
                _swapStarted = True
            Catch ex As Exception
                DiagnosticLogService.LogException("MacSelfUpdate.Launch", ex)
            End Try
        End Sub

        ''' <summary>Das Austauschskript. Argumente: Prozess, Bündel, neues Bündel, Arbeitsordner,
        ''' Neustart (1/0). Friend für den Prüfstand.</summary>
        Friend Const SwapScript As String =
"#!/bin/sh
pid=""$1""; app=""$2""; new=""$3""; staging=""$4""; relaunch=""$5""
# Laeuft ein Programm aus ""$1/Contents/MacOS/""? Verglichen wird als feste Zeichenkette mit den
# Befehlszeilen aller Prozesse; Klammern, Plus oder Sterne im Pfad sind dabei keine Muster. Scheitert
# ps oder liefert es nichts, gilt das Buendel als in Gebrauch: im Zweifel bleibt es liegen.
in_use() {
  list=$(ps -A -ww -o command= 2>/dev/null) || return 0
  [ -n ""$list"" ] || return 0
  case ""$list"" in
    *""$1/Contents/MacOS/""*) return 0 ;;
  esac
  return 1
}
echo ""$(date) Austausch wartet auf Prozess $pid""
i=0
while kill -0 ""$pid"" 2>/dev/null; do
  i=$((i+1))
  if [ ""$i"" -gt 1500 ]; then echo ""Prozess endet nicht, Austausch abgebrochen""; exit 1; fi
  sleep 0.2
done
if [ ! -x ""$new/Contents/MacOS/FerrumPix"" ]; then echo ""neue Fassung unvollstaendig, nichts getauscht""; rm -rf ""$staging""; exit 1; fi
if command -v codesign >/dev/null 2>&1 && ! codesign --verify --deep --strict ""$new""; then
  echo ""Siegel der neuen Fassung ungueltig, nichts getauscht""; rm -rf ""$staging""; exit 1
fi
# Je Lauf ein eigener Name: ein Rest eines frueheren Laufs kann noch in Gebrauch sein.
old=""$app.update-old-$(date +%Y%m%d%H%M%S)-$$""
if ! mv ""$app"" ""$old""; then echo ""altes Buendel nicht verschiebbar""; rm -rf ""$staging""; exit 1; fi
if ! mv ""$new"" ""$app""; then
  echo ""neues Buendel nicht einsetzbar, altes zurueck""
  mv ""$old"" ""$app""
  rm -rf ""$staging""
  exit 1
fi
# Ein zweites FerrumPix, das noch aus dem alten Buendel laeuft, traegt in seiner Befehlszeile den
# Pfad, unter dem es gestartet wurde, also ""$app""; die neue Fassung startet erst weiter unten. Dann
# bleibt das alte Buendel liegen, und ein spaeterer Austausch raeumt es weg.
if in_use ""$app"" || in_use ""$old""; then
  echo ""altes Buendel noch in Gebrauch, bleibt unter $old liegen""
else
  rm -rf ""$old""
  for rest in ""$app"".update-old*; do
    [ -d ""$rest"" ] || continue
    if in_use ""$rest""; then continue; fi
    rm -rf ""$rest""
  done
fi
rm -rf ""$staging""
echo ""$(date) Austausch fertig""
if [ ""$relaunch"" = ""1"" ]; then open -n ""$app""; fi
"

        Private Shared Sub ClearPending()
            _stagedBundle = ""
            _stagingFolder = ""
        End Sub

        Private Shared Sub TryDelete(folder As String)
            Try
                If Directory.Exists(folder) Then Directory.Delete(folder, True)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("MacSelfUpdate.Cleanup", ex)
            End Try
        End Sub

    End Class

End Namespace
