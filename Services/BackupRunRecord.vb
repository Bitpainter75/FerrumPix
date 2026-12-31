Imports System
Imports System.IO
Imports System.Linq
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Der Vermerk EINER laufenden Sicherung im Datenordner: wo ihr Arbeitsordner und ihre halbe ZIP liegen.
    ''' Im Arbeitsordner steckt eine Kopie des Katalogs und der Einstellungen; endet das Programm hart, blieben
    ''' beide sonst liegen, und die halbe ZIP faende niemand mehr, denn der Nutzer waehlt ihren Ort frei.
    '''
    ''' WEM ER GEHOERT, regelt dasselbe Verfahren wie beim Stapel-Umbenennen (<see cref="BatchRenameJournal"/>):
    ''' die laufende Sicherung haelt daneben eine Sperrdatei offen, die das Betriebssystem mit dem Prozess
    ''' freigibt. Aufgeraeumt wird nur, was von diesem Rechner stammt und dessen Sperre niemand haelt.
    '''
    ''' Laesst sich der Vermerk nicht schreiben, wird trotzdem gesichert.
    ''' </summary>
    Friend NotInheritable Class BackupRunRecord
        Implements IDisposable

        Friend Const FolderName As String = "backup-runs"
        Private Const AliveExtension As String = ".alive"
        Private Const WorkPrefix As String = "ferrumpix-backup-"
        Private Const PartEnding As String = ".zip.part"

        ''' <summary>So lange bleibt ein Arbeitsordner ohne Vermerk unberuehrt: er kann einer laufenden
        ''' Sicherung einer frueheren Fassung oder eines anderen Datenordners gehoeren.</summary>
        Friend Shared ReadOnly UnrecordedAge As TimeSpan = TimeSpan.FromDays(1)

        Private Shared ReadOnly WorkName As New Regex("^" & WorkPrefix & "[0-9a-f]{32}$", RegexOptions.CultureInvariant)

        ''' <summary>Der Inhalt der Datei.</summary>
        Friend NotInheritable Class Content
            Public Property Machine As String = ""
            Public Property MachineId As String = ""
            Public Property WorkFolder As String = ""
            Public Property PartFile As String = ""
        End Class

        Private ReadOnly _filePath As String
        Private _alive As FileStream

        Private Sub New(filePath As String, alive As FileStream)
            _filePath = filePath
            _alive = alive
        End Sub

        Friend Shared Function NewWorkFolderPath() As String
            Return Path.Combine(Path.GetTempPath(), WorkPrefix & Guid.NewGuid().ToString("N"))
        End Function

        ''' <summary>Vor dem Anlegen der beiden rufen. Nothing, wenn der Vermerk nicht geschrieben werden konnte.</summary>
        Friend Shared Function TryBegin(dataRoot As String, workFolder As String, partFile As String) As BackupRunRecord
            Dim record As BackupRunRecord = Nothing
            Try
                Dim folder = Path.Combine(dataRoot, FolderName)
                Directory.CreateDirectory(folder)
                Dim filePath = Path.Combine(folder, AppFolders.MachineTag & "." & Guid.NewGuid().ToString("N") & ".json")
                ' Erst die Sperre, dann die Datei: wer die Datei sieht, findet sie schon gehalten.
                record = New BackupRunRecord(filePath, OpenAlive(filePath))
                File.WriteAllText(filePath, JsonSerializer.Serialize(New Content With {
                    .Machine = AppFolders.ThisMachineName, .MachineId = CatalogLock.OwnMachineId,
                    .WorkFolder = Path.GetFullPath(workFolder), .PartFile = Path.GetFullPath(partFile)}))
                Return record
            Catch ex As Exception
                DiagnosticLogService.LogException("Backup.Record", ex)
                record?.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Sicherung ist zu Ende. Der Vermerk faellt nur, wenn auch die beiden Reste weg sind.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            If _alive Is Nothing Then Return
            Dim finished = True
            Try
                Dim data = If(File.Exists(_filePath), Read(_filePath), Nothing)
                ' Ist der Ordner der ZIP nicht zu erreichen, liegt der Rest auf einer getrennten Freigabe
                ' vielleicht noch dort: dann raeumt der naechste Start (CleanUpRecorded).
                finished = data Is Nothing OrElse
                           Not (Directory.Exists(data.WorkFolder) OrElse File.Exists(data.PartFile) OrElse
                                Not Directory.Exists(Path.GetDirectoryName(data.PartFile)))
                If finished Then File.Delete(_filePath)
            Catch ex As Exception
                finished = False
                DiagnosticLogService.LogException("Backup.Record", ex)
            End Try
            _alive.Dispose()
            _alive = Nothing
            If finished Then DeleteQuietly(Path.ChangeExtension(_filePath, AliveExtension))
        End Sub

        Private Shared Function Read(filePath As String) As Content
            Return JsonSerializer.Deserialize(Of Content)(File.ReadAllText(filePath))
        End Function

        Private Shared Function OpenAlive(filePath As String) As FileStream
            Return New FileStream(Path.ChangeExtension(filePath, AliveExtension), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
        End Function

        Private Shared Sub DeleteQuietly(filePath As String)
            Try
                File.Delete(filePath)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
            End Try
        End Sub

        ' ── Reste frueherer Laeufe ───────────────────────────────────────────────

        ''' <summary>Beim Start, im Hintergrund: raeumt weg, was unterbrochene Sicherungen liegen liessen.</summary>
        Friend Shared Sub CleanUpSoon()
            Task.Run(Sub() CleanUp(AppFolders.DataRoot, DateTime.UtcNow))
        End Sub

        Friend Shared Sub CleanUp(dataRoot As String, nowUtc As DateTime)
            Try
                Dim folder = Path.Combine(dataRoot, FolderName)
                If Directory.Exists(folder) Then
                    For Each found In Directory.GetFiles(folder, "*.json")
                        CleanUpRecorded(found)
                    Next
                End If
                CleanUpUnrecorded(nowUtc)
            Catch ex As Exception
                DiagnosticLogService.LogException("Backup.CleanUp", ex)
            End Try
        End Sub

        Private Shared Sub CleanUpRecorded(filePath As String)
            Try
                If Not IsOwn(Read(filePath)) Then Return
                Dim alive = OpenAlive(filePath)
                Try
                    ' Mit der Sperre noch einmal: bis eben kann die Sicherung gelaufen sein.
                    Dim data = If(File.Exists(filePath), Read(filePath), Nothing)
                    If data IsNot Nothing Then
                        If Not IsOwn(data) Then Return
                        If IsWorkFolder(data.WorkFolder) Then Directory.Delete(data.WorkFolder, True)
                        If IsPartFile(data.PartFile) Then
                            ' Auf einer getrennten Freigabe: beim naechsten Start noch einmal.
                            If Not Directory.Exists(Path.GetDirectoryName(data.PartFile)) Then Return
                            ' Der Name folgt aus dem der ZIP: vielleicht schreibt gerade eine andere Sicherung dorthin.
                            If IsPartInUse(data.PartFile, filePath) Then Return
                            File.Delete(data.PartFile)
                        End If
                        File.Delete(filePath)
                        DiagnosticLogService.LogAlways("Backup.CleanUp", "remains of an interrupted backup removed")
                    End If
                Finally
                    alive.Dispose()
                    If Not File.Exists(filePath) Then DeleteQuietly(Path.ChangeExtension(filePath, AliveExtension))
                End Try
            Catch ex As IOException
                ' Gehalten: die Sicherung laeuft in einem anderen Fenster.
            Catch ex As Exception
                DiagnosticLogService.LogException("Backup.CleanUp", ex)
            End Try
        End Sub

        Private Shared Function IsPartInUse(partFile As String, ownRecord As String) As Boolean
            For Each other In Directory.GetFiles(Path.GetDirectoryName(ownRecord), "*.json")
                If String.Equals(other, ownRecord, StringComparison.Ordinal) Then Continue For
                Try
                    If Not PathIdentity.AreSame(Read(other).PartFile, partFile) Then Continue For
                    Using OpenAlive(other)
                    End Using
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is JsonException
                    ' Gehalten oder nicht lesbar: im Zweifel laeuft sie.
                    Return True
                End Try
            Next
            Return False
        End Function

        ''' <summary>Arbeitsordner ohne Vermerk. Der Ordner fuer Zwischendateien ist unter Linux und macOS fuer
        ''' alle Benutzer da; weg darf nur einer mit genau unserem Namen und den Rechten 0700, denn in den
        ''' eines anderen kaeme nur root, und dort wird deshalb nichts angefasst.</summary>
        Private Shared Sub CleanUpUnrecorded(nowUtc As DateTime)
            If Not OperatingSystem.IsWindows() AndAlso Environment.IsPrivilegedProcess Then Return
            For Each found In Directory.GetDirectories(Path.GetTempPath(), WorkPrefix & "*")
                Try
                    If Not IsWorkFolder(found) Then Continue For
                    If Not OperatingSystem.IsWindows() AndAlso File.GetUnixFileMode(found) <> PrivateFiles.OwnerFolderMode Then Continue For
                    Dim latest = Directory.EnumerateFileSystemEntries(found, "*", SearchOption.AllDirectories).
                        Select(Function(e) File.GetLastWriteTimeUtc(e)).Append(Directory.GetLastWriteTimeUtc(found)).Max()
                    If nowUtc - latest < UnrecordedAge Then Continue For
                    Directory.Delete(found, True)
                    DiagnosticLogService.LogAlways("Backup.CleanUp", "old work folder removed")
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                    ' Der Ordner eines anderen Benutzers, oder eben verschwunden.
                End Try
            Next
        End Sub

        Private Shared Function IsOwn(data As Content) As Boolean
            Return data IsNot Nothing AndAlso
                   CatalogLock.IsOwnMachine(New CatalogLockHolder With {.Machine = data.Machine, .MachineId = data.MachineId})
        End Function

        ''' <summary>Ein vorhandener Ordner mit unserem Namen, kein Verweis.</summary>
        Private Shared Function IsWorkFolder(folder As String) As Boolean
            If String.IsNullOrEmpty(folder) OrElse Not WorkName.IsMatch(Path.GetFileName(folder)) Then Return False
            Dim info As New DirectoryInfo(folder)
            Return info.Exists AndAlso info.LinkTarget Is Nothing
        End Function

        ''' <summary>Der Name einer halben ZIP, wie <see cref="CatalogBackupService.Create"/> ihn vergibt.</summary>
        Private Shared Function IsPartFile(filePath As String) As Boolean
            If String.IsNullOrEmpty(filePath) Then Return False
            Dim name = Path.GetFileName(filePath)
            Return name.EndsWith(PartEnding, StringComparison.OrdinalIgnoreCase) AndAlso
                   (name.StartsWith("."c) OrElse name.StartsWith("ferrumpix-", StringComparison.Ordinal))
        End Function

    End Class

End Namespace
