Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Net.Http
Imports System.Security.Cryptography
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Die Selbstaktualisierung aus dem GitHub-Release: das Gemeinsame der beiden Wege
    ''' (macOS: <see cref="MacSelfUpdateService"/>, Windows: <see cref="WindowsSelfUpdateService"/>)
    ''' und die eine Stelle, die Oberfläche und Hauptfenster fragen.
    '''
    ''' GEMEINSAM: das Paket kommt aus der Release-Schnittstelle (releases/tags/latest) mit seiner
    ''' SHA-256 aus dem Feld "digest", nur von Adressen des eigenen Releases; ohne Prüfsumme gilt es
    ''' als nicht vorhanden. Beim Laden wird mitgerechnet, ein abweichendes Paket verworfen. Die
    ''' Suche hat eine eigene Zeitgrenze, der Download keine (er ist abbrechbar). Eingesetzt wird
    ''' erst nach dem Ende des Prozesses, durch ein abgekoppeltes Hilfsskript, das im Ereignis Closed
    ''' des Hauptfensters startet. Jeder Lauf hat seinen eigenen Arbeitsordner, und eine Sperrdatei
    ''' hält ein zweites FerrumPix davon ab, parallel eine Aktualisierung vorzubereiten.</summary>
    Public NotInheritable Class SelfUpdateService

        Private Sub New()
        End Sub

        Public Const ReleaseApiAddress As String = "https://api.github.com/repos/Bitpainter75/FerrumPix/releases/tags/latest"

        ''' <summary>Nur Pakete unter dieser Adresse werden geladen.</summary>
        Friend Const ReleaseDownloadPrefix As String = "https://github.com/Bitpainter75/FerrumPix/releases/download/"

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

        ' --- Die Weiche fuer die Oberflaeche ------------------------------------------------

        ''' <summary>Kann diese Fassung sich selbst aktualisieren? Sonst führt der Hinweis zur
        ''' Release-Seite.</summary>
        Public Shared ReadOnly Property IsSupported As Boolean
            Get
                Return MacSelfUpdateService.IsSupported OrElse WindowsSelfUpdateService.IsSupported
            End Get
        End Property

        ''' <summary>Liegt eine geprüfte neue Fassung bereit, die beim Beenden eingesetzt wird?</summary>
        Public Shared ReadOnly Property HasPendingUpdate As Boolean
            Get
                Return MacSelfUpdateService.HasPendingUpdate OrElse WindowsSelfUpdateService.HasPendingUpdate
            End Get
        End Property

        ''' <summary>Läuft der Windows-Weg über das Setup? Dann fragt Windows beim Einsetzen nach
        ''' Administratorrechten, und der Dialog sagt das vorher.</summary>
        Public Shared ReadOnly Property UsesInstaller As Boolean
            Get
                Return WindowsSelfUpdateService.IsSupported AndAlso
                       WindowsSelfUpdateService.InstallKind = WindowsInstallKind.Setup
            End Get
        End Property

        ''' <summary>Neu starten nach dem Einsetzen? Sonst wird nur beim Beenden eingesetzt.</summary>
        Public Shared Property RelaunchAfterSwap As Boolean
            Get
                Return If(OperatingSystem.IsWindows(), WindowsSelfUpdateService.RelaunchAfterSwap, MacSelfUpdateService.RelaunchAfterSwap)
            End Get
            Set(value As Boolean)
                If OperatingSystem.IsWindows() Then
                    WindowsSelfUpdateService.RelaunchAfterSwap = value
                Else
                    MacSelfUpdateService.RelaunchAfterSwap = value
                End If
            End Set
        End Property

        ''' <summary>Sucht das Paket für diese Installation. Nothing, wenn es keines gibt.</summary>
        Public Shared Function FindReleasePackageAsync(cancel As CancellationToken) As Task(Of ReleasePackage)
            If WindowsSelfUpdateService.IsSupported Then Return WindowsSelfUpdateService.FindReleasePackageAsync(cancel)
            Return MacSelfUpdateService.FindReleasePackageAsync(cancel)
        End Function

        ''' <summary>Lädt und prüft das Paket. Leerer Text bei Erfolg, sonst der Satz für die Anzeige.</summary>
        Public Shared Function PrepareAsync(package As ReleasePackage, progress As IProgress(Of Double),
                                            cancel As CancellationToken) As Task(Of String)
            If WindowsSelfUpdateService.IsSupported Then Return WindowsSelfUpdateService.PrepareAsync(package, progress, cancel)
            Return MacSelfUpdateService.PrepareAsync(package, progress, cancel)
        End Function

        ''' <summary>Aus dem Ereignis Closed des Hauptfensters: startet das Hilfsskript, wenn eine
        ''' Fassung bereitliegt. Jeder Weg tut ohne bereitliegende Fassung nichts.</summary>
        Public Shared Sub LaunchPendingSwap()
            MacSelfUpdateService.LaunchPendingSwap()
            WindowsSelfUpdateService.LaunchPendingSwap()
        End Sub

        ' --- Gemeinsam -------------------------------------------------------------------

        ''' <summary>Fragt die Release-Schnittstelle und reicht die Antwort an
        ''' <paramref name="parse"/>. Eigene Grenze für die Abfrage: der Client hat keine (das Paket
        ''' ist groß), und eine hängende Verbindung ließe "wird gesucht" sonst ohne Ende stehen.
        ''' Ist die Schnittstelle nicht erreichbar (Netz, Zeitgrenze, abgelehnte Abfrage wie das
        ''' Ratenlimit mit 403), kommt eine Ausnahme; Nothing heißt nur: die Antwort kam, aber ohne
        ''' passendes Paket.</summary>
        Friend Shared Async Function FindPackageAsync(parse As Func(Of String, ReleasePackage),
                                                      cancel As CancellationToken) As Task(Of ReleasePackage)
            Using limit = CancellationTokenSource.CreateLinkedTokenSource(cancel)
                limit.CancelAfter(TimeSpan.FromSeconds(20))
                Using request As New HttpRequestMessage(HttpMethod.Get, ReleaseApiAddress)
                    request.Headers.Accept.ParseAdd("application/vnd.github+json")
                    Using response = Await _client.Value.SendAsync(request, limit.Token)
                        Return Await ReadReleaseResponseAsync(response, parse, limit.Token)
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Wertet die Antwort der Schnittstelle aus. Ein Status außerhalb von 2xx wirft
        ''' <see cref="HttpRequestException"/> mit dem Status, damit die Oberfläche "nicht erreichbar"
        ''' von "kein passendes Paket" unterscheiden kann. Friend für den Prüfstand.</summary>
        Friend Shared Async Function ReadReleaseResponseAsync(response As HttpResponseMessage, parse As Func(Of String, ReleasePackage),
                                                              cancel As CancellationToken) As Task(Of ReleasePackage)
            If Not response.IsSuccessStatusCode Then
                Throw New HttpRequestException($"Release-Schnittstelle antwortet mit {CInt(response.StatusCode)}", Nothing, response.StatusCode)
            End If
            Dim body = Await response.Content.ReadAsStringAsync(cancel)
            Return parse(body)
        End Function

        ' --- Arbeitsordner und Sperre ---------------------------------------------------------

        ''' <summary>Die Sperre dieses Prozesses, offen von der Vorbereitung bis zum Prozessende,
        ''' wenn eine Fassung bereitliegt. Nothing, solange keine gehalten wird.</summary>
        Private Shared _lock As FileStream

        ''' <summary>Die Sperrdatei, je Nutzer eine (der Ordner für temporäre Dateien ist unter
        ''' Windows und macOS je Nutzer getrennt).</summary>
        Friend Shared ReadOnly Property LockFilePath As String
            Get
                Return Path.Combine(Path.GetTempPath(), "FerrumPix-update.lock")
            End Get
        End Property

        ''' <summary>Öffnet <paramref name="lockFile"/> exklusiv; Nothing, wenn ein anderer sie hält
        ''' oder sie sich nicht öffnen lässt. Unter Windows sperrt FileShare.None über die
        ''' Freigabe der Datei, unter macOS und Linux nimmt .NET dafür flock. Friend für den
        ''' Prüfstand.</summary>
        Friend Shared Function TryOpenLock(lockFile As String) As FileStream
            Try
                Return New FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogAlways("SelfUpdate", $"Sperre {lockFile} nicht frei: {ex.Message}")
                Return Nothing
            End Try
        End Function

        ''' <summary>Nimmt die Sperre für diesen Prozess. False: ein anderes FerrumPix bereitet
        ''' gerade eine Aktualisierung vor oder hat eine bereitliegen; dann bleibt dessen
        ''' Arbeitsordner unberührt. Ein Prozess, der sie schon hält, bekommt True.</summary>
        Friend Shared Function AcquireLock() As Boolean
            If _lock IsNot Nothing Then Return True
            _lock = TryOpenLock(LockFilePath)
            Return _lock IsNot Nothing
        End Function

        ''' <summary>Gibt die Sperre frei, wenn keine Fassung bereitliegt. Liegt eine bereit, hält
        ''' der Prozess sie bis zu seinem Ende.</summary>
        Friend Shared Sub ReleaseLock()
            If _lock Is Nothing Then Return
            _lock.Dispose()
            _lock = Nothing
        End Sub

        ''' <summary>Ein eigener Arbeitsordner je Lauf: "<paramref name="prefix"/>-Prozess-Zufall".
        ''' Zwei FerrumPix-Prozesse kommen sich so nie in denselben Ordner.</summary>
        Friend Shared Function NewStagingName(prefix As String) As String
            Return prefix & "-" & Environment.ProcessId.ToString(Globalization.CultureInfo.InvariantCulture) & "-" &
                   Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()
        End Function

        ''' <summary>Wie lange ein verwaister Arbeitsordner unberührt sein muss, bevor er weg darf.
        ''' Das Skript schreibt beim Beenden seine Datei hinein, der Ordner gilt dann als frisch;
        ''' es läuft danach Minuten, nicht Stunden.</summary>
        Friend Shared ReadOnly OrphanAge As TimeSpan = TimeSpan.FromHours(24)

        ''' <summary>Räumt verwaiste Arbeitsordner in <paramref name="parent"/> weg. Nur Ordner, die
        ''' genau "<paramref name="prefix"/>" (die feste Form bis zu dieser Fassung) oder
        ''' "prefix-Prozess-Zufall" heißen; nie den eigenen, nie den eines laufenden Prozesses
        ''' (<paramref name="isAlive"/>), und nur, was seit <see cref="OrphanAge"/> unberührt ist.
        ''' Friend für den Prüfstand.</summary>
        Friend Shared Sub RemoveOrphanedStaging(parent As String, prefix As String, nowUtc As DateTime,
                                                isAlive As Func(Of Integer, Boolean), logTag As String)
            Dim pattern = New Regex("^" & Regex.Escape(prefix) & "(?:-(?<pid>[0-9]{1,10})-[0-9a-f]{8})?$")
            Dim candidates As String()
            Try
                candidates = Directory.GetDirectories(parent)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException(logTag, ex)
                Return
            End Try
            For Each folder In candidates
                Dim m = pattern.Match(Path.GetFileName(folder))
                If Not m.Success Then Continue For
                If m.Groups("pid").Success Then
                    Dim pid As Integer
                    If Not Integer.TryParse(m.Groups("pid").Value, Globalization.NumberStyles.None,
                                            Globalization.CultureInfo.InvariantCulture, pid) Then Continue For
                    If pid = Environment.ProcessId OrElse isAlive(pid) Then Continue For
                End If
                Try
                    If nowUtc - Directory.GetLastWriteTimeUtc(folder) < OrphanAge Then Continue For
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                    Continue For
                End Try
                DiagnosticLogService.LogAlways(logTag, $"verwaister Arbeitsordner wird entfernt: {folder}")
                TryDelete(folder, logTag)
            Next
        End Sub

        ''' <summary>Läuft ein Prozess mit dieser Nummer?</summary>
        Friend Shared Function IsProcessAlive(pid As Integer) As Boolean
            Try
                Using p = Process.GetProcessById(pid)
                    Return Not p.HasExited
                End Using
            Catch ex As Exception When TypeOf ex Is ArgumentException OrElse TypeOf ex Is InvalidOperationException
                Return False
            Catch ex As ComponentModel.Win32Exception
                ' Ohne Zugriff auf einen fremden Prozess: lieber als laufend werten.
                Return True
            End Try
        End Function

        ''' <summary>Liest aus der Antwort der Release-Schnittstelle das erste Paket, dessen Name
        ''' auf <paramref name="pattern"/> passt; die Gruppe "ver" ist die Fassung. Fehlt die
        ''' Prüfsumme oder ist die Adresse fremd, gilt das Paket als nicht vorhanden: ungeprüft
        ''' wird nichts eingesetzt.</summary>
        Friend Shared Function ParsePackage(json As String, pattern As Regex, logTag As String) As ReleasePackage
            If String.IsNullOrWhiteSpace(json) Then Return Nothing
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
                        If Not If(url, "").StartsWith(ReleaseDownloadPrefix, StringComparison.Ordinal) Then Return Nothing
                        Dim sizeElement As JsonElement
                        Dim size As Long = 0
                        If asset.TryGetProperty("size", sizeElement) AndAlso sizeElement.ValueKind = JsonValueKind.Number Then
                            sizeElement.TryGetInt64(size)
                        End If
                        Return New ReleasePackage With {.Version = version, .Url = url, .Sha256 = sha, .Size = size}
                    Next
                End Using
            Catch ex As Exception When TypeOf ex Is JsonException OrElse TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is KeyNotFoundException
                DiagnosticLogService.LogException(logTag, ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Lädt das Paket nach <paramref name="targetFile"/> und rechnet dabei die
        ''' Prüfsumme mit. Leerer Text bei Erfolg, sonst der Satz für die Anzeige; bei einer
        ''' abweichenden Prüfsumme bleibt die Datei liegen, der Aufrufer räumt seinen Arbeitsordner.
        ''' Ausnahmen aus Netz und Platte gehen an den Aufrufer.</summary>
        Friend Shared Async Function DownloadVerifiedAsync(package As ReleasePackage, targetFile As String,
                                                           progress As IProgress(Of Double), cancel As CancellationToken,
                                                           logTag As String) As Task(Of String)
            Using response = Await _client.Value.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancel)
                If Not response.IsSuccessStatusCode Then
                    Return String.Format(LocalizationService.T("Das Paket ließ sich nicht laden (HTTP {0})."), CInt(response.StatusCode))
                End If
                Dim total = If(response.Content.Headers.ContentLength, package.Size)
                Using source = Await response.Content.ReadAsStreamAsync(cancel),
                      target = New FileStream(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync:=True),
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
                        DiagnosticLogService.LogAlways(logTag, $"Prüfsumme {actual} statt {package.Sha256}")
                        Return LocalizationService.T("Das geladene Paket stimmt nicht mit der Prüfsumme des Releases überein und wurde verworfen.")
                    End If
                End Using
            End Using
            Return ""
        End Function

        ''' <summary>Löscht einen Arbeitsordner; was nicht geht, landet nur im Protokoll.</summary>
        Friend Shared Sub TryDelete(folder As String, logTag As String)
            Try
                If Directory.Exists(folder) Then Directory.Delete(folder, True)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException(logTag, ex)
            End Try
        End Sub

    End Class

End Namespace
