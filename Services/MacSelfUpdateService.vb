Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Net.Http
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks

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

        Public Const ReleaseApiAddress As String = "https://api.github.com/repos/Bitpainter75/FerrumPix/releases/tags/latest"

        ''' <summary>Ein gefundenes Paket im Release.</summary>
        Public NotInheritable Class ReleasePackage
            Public Property Version As String = ""
            Public Property Url As String = ""
            Public Property Sha256 As String = ""
            Public Property Size As Long
        End Class

        Private Shared ReadOnly _client As New Lazy(Of HttpClient)(
            Function()
                Dim client = New HttpClient()
                ' Das Paket ist über 100 MB groß; die Zeit begrenzt der Abbruch des Nutzers.
                client.Timeout = Timeout.InfiniteTimeSpan
                client.DefaultRequestHeaders.UserAgent.ParseAdd("FerrumPix")
                Return client
            End Function)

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
        Public Shared Async Function FindReleasePackageAsync(cancel As CancellationToken) As Task(Of ReleasePackage)
            ' Eigene Grenze fuer die Abfrage: der Client hat keine (das Paket ist gross), und eine
            ' haengende Verbindung liesse "wird gesucht" sonst ohne Ende stehen.
            Using limit = CancellationTokenSource.CreateLinkedTokenSource(cancel)
                limit.CancelAfter(TimeSpan.FromSeconds(20))
                Return Await FindReleasePackageCoreAsync(limit.Token)
            End Using
        End Function

        Private Shared Async Function FindReleasePackageCoreAsync(cancel As CancellationToken) As Task(Of ReleasePackage)
            Using request As New HttpRequestMessage(HttpMethod.Get, ReleaseApiAddress)
                request.Headers.Accept.ParseAdd("application/vnd.github+json")
                Using response = Await _client.Value.SendAsync(request, cancel)
                    If Not response.IsSuccessStatusCode Then Return Nothing
                    Dim body = Await response.Content.ReadAsStringAsync(cancel)
                    Return ParseReleasePackage(body, ArchitectureTag(RuntimeInformation.ProcessArchitecture))
                End Using
            End Using
        End Function

        ''' <summary>Liest aus der Antwort der Release-Schnittstelle das passende Paket. Fehlt die
        ''' Prüfsumme, gilt das Paket als nicht vorhanden: ungeprüft wird nichts eingesetzt.
        ''' Friend für den Prüfstand.</summary>
        Friend Shared Function ParseReleasePackage(json As String, archTag As String) As ReleasePackage
            If String.IsNullOrWhiteSpace(json) Then Return Nothing
            Dim pattern = New Regex("^FerrumPix-(?<ver>[0-9][0-9A-Za-z.\-]{0,30})-osx-" & Regex.Escape(archTag) & "-unsigned\.app\.zip$")
            Try
                Using doc = JsonDocument.Parse(json)
                    Dim assets As JsonElement
                    If Not doc.RootElement.TryGetProperty("assets", assets) OrElse assets.ValueKind <> JsonValueKind.Array Then Return Nothing
                    For Each asset In assets.EnumerateArray()
                        Dim name = asset.GetProperty("name").GetString()
                        Dim m = pattern.Match(If(name, ""))
                        If Not m.Success Then Continue For
                        Dim version = UpdateCheckService.Sanitize(m.Groups("ver").Value)
                        If version.Length = 0 Then Return Nothing
                        Dim digestElement As JsonElement
                        Dim digest = If(asset.TryGetProperty("digest", digestElement) AndAlso digestElement.ValueKind = JsonValueKind.String,
                                        digestElement.GetString(), "")
                        If Not digest.StartsWith("sha256:", StringComparison.Ordinal) Then Return Nothing
                        Dim sha = digest.Substring(7).ToLowerInvariant()
                        If Not Regex.IsMatch(sha, "^[0-9a-f]{64}$") Then Return Nothing
                        Dim url = asset.GetProperty("browser_download_url").GetString()
                        If Not If(url, "").StartsWith("https://github.com/Bitpainter75/FerrumPix/releases/download/", StringComparison.Ordinal) Then Return Nothing
                        Dim sizeElement As JsonElement
                        Dim size As Long = 0
                        If asset.TryGetProperty("size", sizeElement) AndAlso sizeElement.ValueKind = JsonValueKind.Number Then
                            sizeElement.TryGetInt64(size)
                        End If
                        Return New ReleasePackage With {.Version = version, .Url = url, .Sha256 = sha, .Size = size}
                    Next
                End Using
            Catch ex As Exception When TypeOf ex Is JsonException OrElse TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is KeyNotFoundException
                DiagnosticLogService.LogException("MacSelfUpdate.Parse", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Lädt, prüft und entpackt das Paket neben das laufende Bündel. Zurück kommt
        ''' leerer Text bei Erfolg, sonst der Satz für die Anzeige. <paramref name="progress"/>
        ''' bekommt den Anteil von 0 bis 1.</summary>
        Public Shared Async Function PrepareAsync(package As ReleasePackage, progress As IProgress(Of Double),
                                                  cancel As CancellationToken) As Task(Of String)
            Dim bundle = CurrentBundlePath
            If bundle.Length = 0 OrElse package Is Nothing Then Return LocalizationService.T("Diese Fassung kann sich nicht selbst aktualisieren.")
            Dim parent = Path.GetDirectoryName(bundle)
            ' Neben dem Bündel, damit der Austausch ein Umbenennen auf derselben Platte ist.
            Dim staging = Path.Combine(parent, "." & Path.GetFileNameWithoutExtension(bundle) & "-update")
            Try
                If Directory.Exists(staging) Then Directory.Delete(staging, True)
                Directory.CreateDirectory(staging)
            Catch ex As Exception When TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is IOException
                DiagnosticLogService.LogException("MacSelfUpdate.Staging", ex)
                Return String.Format(LocalizationService.T("FerrumPix darf in {0} nicht schreiben. Bitte die neue Fassung von der Release-Seite laden und von Hand ersetzen."), parent)
            End Try
            ClearPending()

            Dim zipPath = Path.Combine(staging, "update.zip")
            Try
                Using response = Await _client.Value.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancel)
                    If Not response.IsSuccessStatusCode Then
                        Return String.Format(LocalizationService.T("Das Paket ließ sich nicht laden (HTTP {0})."), CInt(response.StatusCode))
                    End If
                    Dim total = If(response.Content.Headers.ContentLength, package.Size)
                    Using source = Await response.Content.ReadAsStreamAsync(cancel),
                          target = New FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync:=True),
                          hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                        Dim buffer(65535) As Byte
                        Dim done As Long = 0
                        Do
                            Dim read = Await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancel)
                            If read <= 0 Then Exit Do
                            hash.AppendData(buffer, 0, read)
                            Await target.WriteAsync(buffer.AsMemory(0, read), cancel)
                            done += read
                            If total > 0 Then progress?.Report(Math.Min(1.0, done / CDbl(total)))
                        Loop
                        Dim actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()
                        If Not String.Equals(actual, package.Sha256, StringComparison.Ordinal) Then
                            DiagnosticLogService.LogAlways("MacSelfUpdate", $"Prüfsumme {actual} statt {package.Sha256}")
                            Return LocalizationService.T("Das geladene Paket stimmt nicht mit der Prüfsumme des Releases überein und wurde verworfen.")
                        End If
                    End Using
                End Using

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
                                       TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is InvalidDataException
                DiagnosticLogService.LogException("MacSelfUpdate.Prepare", ex)
                TryDelete(staging)
                Return LocalizationService.T("Die Aktualisierung ist fehlgeschlagen. Die laufende Fassung bleibt unverändert.")
            Finally
                If _stagedBundle.Length = 0 Then TryDelete(staging)
            End Try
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
old=""$app.update-old""
rm -rf ""$old""
if ! mv ""$app"" ""$old""; then echo ""altes Buendel nicht verschiebbar""; rm -rf ""$staging""; exit 1; fi
if ! mv ""$new"" ""$app""; then
  echo ""neues Buendel nicht einsetzbar, altes zurueck""
  mv ""$old"" ""$app""
  rm -rf ""$staging""
  exit 1
fi
# Laeuft noch ein zweites FerrumPix aus dem alten Buendel, bleibt es liegen; der naechste
# Austausch raeumt es weg.
if pgrep -f ""$old/Contents/MacOS/"" >/dev/null 2>&1; then
  echo ""altes Buendel noch in Gebrauch, bleibt liegen""
  rm -rf ""$staging""
else
  rm -rf ""$old"" ""$staging""
fi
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
