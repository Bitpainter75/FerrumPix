Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Das Journal EINER Datei (oder eines Ordners), die gerade verschoben oder kopiert wird. Es steht im
    ''' Datenordner, bevor an der Datei etwas geschieht, und ist leer, sobald Bild, Begleitdateien und
    ''' Katalogzeilen am neuen Ort sind. Steht beim Start noch etwas darin, endete das Programm mittendrin.
    '''
    ''' AUFBAU: die erste Zeile (<see cref="Header"/>) sagt, was wohin gehoert, jede weitere
    ''' (<see cref="Note"/>) haelt fest, was gleich geschieht, mit den zufaelligen Zwischennamen. Eine letzte
    ''' Zeile, die nur halb ankam, zaehlt nicht: ihr Schritt hat nicht begonnen.
    '''
    ''' WEM ES GEHOERT: die Datei selbst bleibt offen und gesperrt (FileShare.None), das Betriebssystem gibt
    ''' sie mit dem Prozess frei. Wer sie sperren kann, findet also ein Journal, dessen Lauf nicht mehr lebt.
    ''' Der Name traegt den Rechner: ueber eine Freigabe laesst sich von hier nicht sagen, ob ein anderer noch
    ''' laeuft. Ist der Eintrag erledigt, wird die Datei geleert und fuer die naechste benutzt; ein Lauf ueber
    ''' tausend Bilder legt so nicht tausend an.
    '''
    ''' EIN KOPIEREN steht nur darin, damit seine Teildatei weggeraeumt wird; ohne Journal wird trotzdem
    ''' kopiert. Ein VERSCHIEBEN beginnt nicht ohne.
    ''' </summary>
    Friend NotInheritable Class FileTransferJournal
        Implements IDisposable

        Friend Const FolderName As String = "transfer-journals"
        Private Const Extension As String = ".journal"
        Private Const CurrentVersion As Integer = 1

        Friend NotInheritable Class Header
            Public Property Version As Integer = CurrentVersion
            Public Property MachineId As String = ""
            Public Property Machine As String = ""
            Public Property ProcessId As Integer
            Public Property StartedUtc As DateTime
            Public Property IsMove As Boolean
            Public Property IsFolder As Boolean
            Public Property Source As String = ""
            Public Property Target As String = ""
            ''' <summary>Der Zwischenname, wenn nur umbenannt wird.</summary>
            Public Property Staging As String = ""
            ''' <summary>Am Ziel lag schon etwas. Solange kein Beiseitelegen vermerkt ist, liegt es dort noch.</summary>
            Public Property TargetExisted As Boolean
            ''' <summary>Groesse und Aenderungszeit der Quelle: daran ist sie am Ziel zu erkennen.</summary>
            Public Property Length As Long
            Public Property WriteTicks As Long
            ''' <summary>Was nach dieser Datei noch umbenannt wird, damit die Gruppe zusammenbleibt.</summary>
            Public Property Following As New List(Of FileRename.Item)()
            ''' <summary>Eine andere Datei der Gruppe traegt ihren neuen Namen schon: diese folgt ihr auch
            ''' dann, wenn mit ihr noch nichts geschehen ist.</summary>
            Public Property MustFinish As Boolean
        End Class

        Friend Enum NoteKind
            ''' <summary>Kopiert wird nach <see cref="Note.Via"/>.</summary>
            Part
            ''' <summary>Das alte Ziel oder eine seiner Begleitdateien geht von From nach To.</summary>
            SetAside
            ''' <summary>Eine Begleitdatei geht von From ueber Via nach To.</summary>
            Carry
            ''' <summary>Alle Begleitdateien sind durch.</summary>
            CompanionsDone
            ''' <summary>Beim Nachholen festgestellt: am Ziel liegt unsere Datei.</summary>
            Arrived
            ''' <summary>Beim Nachholen erledigt: der Katalog ist umgezogen.</summary>
            CatalogDone
        End Enum

        Friend NotInheritable Class Note
            Public Property Kind As NoteKind
            Public Property From As String = ""
            Public Property Via As String = ""
            Public Property [To] As String = ""
            ''' <summary>Bei Carry: die Datei zieht um, sonst wird sie kopiert.</summary>
            Public Property Moves As Boolean
            ''' <summary>Bei SetAside: eine Datei, die nur den Stamm des Bildes traegt und auch einem anderen
            ''' gehoeren kann.</summary>
            Public Property IsStemFile As Boolean
            ''' <summary>Bei SetAside: die Quelle hat Katalogzeilen. Ohne sie raeumt der Umzug die des alten
            ''' Ziels nicht weg.</summary>
            Public Property SourceHasRows As Boolean
        End Class

        Private ReadOnly _filePath As String
        Private _stream As FileStream
        Private _finished As Boolean
        Private _dropped As Boolean
        Friend ReadOnly Property Data As Header
        Friend ReadOnly Property Notes As New List(Of Note)()

        <ThreadStatic>
        Private Shared _current As FileTransferJournal

        Private Shared ReadOnly OwnStart As New Lazy(Of DateTime)(
            Function()
                Using own = Diagnostics.Process.GetCurrentProcess()
                    Return own.StartTime.ToUniversalTime()
                End Using
            End Function)

        ''' <summary>Leere, weiter gesperrte Dateien dieses Prozesses.</summary>
        Private Shared ReadOnly _idle As New Stack(Of (FilePath As String, Stream As FileStream))()

        Private Sub New(filePath As String, stream As FileStream, data As Header)
            _filePath = filePath
            _stream = stream
            Me.Data = data
        End Sub

        Friend ReadOnly Property FilePath As String
            Get
                Return _filePath
            End Get
        End Property

        ' ── Der laufende Vorgang ─────────────────────────────────────────────────

        ''' <summary>Haelt fest, dass <paramref name="source"/> nach <paramref name="target"/> geht. Bis Dispose
        ''' gehoeren die Vermerke dieses Fadens dazu. Wirft beim Verschieben, wenn sich nichts schreiben laesst;
        ''' beim Kopieren dann Nothing.</summary>
        Friend Shared Function Begin(source As String, target As String, isMove As Boolean,
                                     Optional following As IEnumerable(Of FileRename.Item) = Nothing,
                                     Optional mustFinish As Boolean = False) As FileTransferJournal
            Dim opened As (FilePath As String, Stream As FileStream) = Nothing
            Try
                Dim isFolder = Directory.Exists(source)
                Dim info As FileSystemInfo = If(isFolder, CType(New DirectoryInfo(source), FileSystemInfo), New FileInfo(source))
                Dim data As New Header With {
                    .Machine = AppFolders.ThisMachineName, .MachineId = CatalogLock.OwnMachineId,
                    .ProcessId = Environment.ProcessId, .StartedUtc = OwnStart.Value, .IsMove = isMove, .IsFolder = isFolder,
                    .TargetExisted = (File.Exists(target) OrElse Directory.Exists(target)) AndAlso Not CaseOnlyRename.IsSameEntry(source, target),
                    .Following = If(following, Enumerable.Empty(Of FileRename.Item)()).ToList(), .MustFinish = mustFinish,
                    .Source = Path.GetFullPath(source), .Target = Path.GetFullPath(target), .Staging = StagedFileTransfer.StagingPathFor(target),
                    .Length = If(isFolder, 0L, CType(info, FileInfo).Length), .WriteTicks = info.LastWriteTimeUtc.Ticks}
                opened = OpenOwn()
                ' Vor einem Verschieben bis auf die Platte, sonst kann nach einem Stromausfall das Umbenennen
                ' gelten und das Journal fehlen. Eine Kopie laesst die Quelle stehen und wartet nicht.
                AppendLine(opened.Stream, JsonSerializer.Serialize(data), toDisk:=isMove)
                Dim result As New FileTransferJournal(opened.FilePath, opened.Stream, data)
                _current = result
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.JournalBegin", ex)
                If opened.Stream IsNot Nothing Then
                    ' Nach einem halben Schreiben (Platte voll) nicht weiterbenutzen; begonnen hat noch nichts.
                    TryClear(opened.Stream)
                    opened.Stream.Dispose()
                    DeleteEmpty(opened.FilePath)
                End If
                If isMove Then Throw New IOException(AppFolders.DataRoot & ": " & ex.Message, ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Vorgang, zu dem dieser Faden gerade arbeitet, oder Nothing.</summary>
        Friend Shared ReadOnly Property Current As FileTransferJournal
            Get
                Return _current
            End Get
        End Property

        Friend Sub NotePart(partPath As String)
            Append(New Note With {.Kind = NoteKind.Part, .Via = partPath})
        End Sub

        ''' <summary>Vor dem Beiseitelegen, alles auf einmal und bis auf die Platte: ohne diese Namen faende
        ''' niemand die alte Fassung wieder.</summary>
        Friend Sub NoteSetAside(entries As IEnumerable(Of (Original As String, Aside As String, IsStemFile As Boolean)))
            If _dropped Then Return
            Dim sourceHasRows = LibraryService.Instance.HasCatalogRows(Data.Source)
            Dim added = entries.Select(Function(e) New Note With {.Kind = NoteKind.SetAside, .From = e.Original, .To = e.Aside,
                                                                  .IsStemFile = e.IsStemFile, .SourceHasRows = sourceHasRows}).ToList()
            AppendLine(_stream, String.Join(ControlChars.Lf, added.Select(Function(n) JsonSerializer.Serialize(n))), toDisk:=True)
            Notes.AddRange(added)
        End Sub

        ''' <summary>Vor dem Bewegen einer Begleitdatei. Laesst es sich nicht festhalten, geht sie trotzdem
        ''' mit: ohne Vermerk bliebe nach einem Absturz hoechstens ihr Zwischenname liegen.</summary>
        Friend Shared Sub NoteCarry(source As String, via As String, target As String, moves As Boolean)
            Dim journal = _current
            If journal Is Nothing Then Return
            Try
                journal.Append(New Note With {.Kind = NoteKind.Carry, .From = source, .Via = via, .To = target, .Moves = moves})
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.JournalCarry", ex)
            End Try
        End Sub

        ''' <summary>Der Zwischenname fuer eine Aenderung nur in Gross und Klein, vorher vermerkt: fuer das
        ''' Bild selbst der des Journals, fuer eine Begleitdatei ein eigener.</summary>
        Friend Shared Function NoteSpelling(source As String, target As String) As String
            Dim journal = _current
            If journal IsNot Nothing AndAlso String.Equals(journal.Data.Source, source, StringComparison.Ordinal) AndAlso
               String.Equals(journal.Data.Target, target, StringComparison.Ordinal) Then Return journal.Data.Staging
            Dim between = StagedFileTransfer.StagingPathFor(target)
            NoteCarry(source, between, target, moves:=True)
            Return between
        End Function

        Friend Sub NoteCompanionsDone()
            Try
                Append(New Note With {.Kind = NoteKind.CompanionsDone})
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.JournalCompanions", ex)
            End Try
        End Sub

        ''' <summary>Hat der Vorgang diese Begleitdatei schon ans Ziel gebracht? Nur nach einem Abbruch: im
        ''' ersten Lauf kommt jede einmal vor. Ohne die Frage hielte das Nachholen die eigene Datei am Ziel
        ''' fuer eine fremde und legte eine zweite daneben.</summary>
        Friend Shared Function WasCarried(source As String) As Boolean
            Dim journal = _current
            Return journal IsNot Nothing AndAlso
                   journal.Notes.Any(Function(n) n.Kind = NoteKind.Carry AndAlso PathIdentity.AreSame(n.From, source) AndAlso File.Exists(n.To))
        End Function

        Friend Sub Append(note As Note)
            If _dropped Then Return
            AppendLine(_stream, JsonSerializer.Serialize(note), toDisk:=False)
            Notes.Add(note)
        End Sub

        Friend Function Has(kind As NoteKind) As Boolean
            Return Notes.Any(Function(n) n.Kind = kind)
        End Function

        ''' <summary>Alles steht am neuen Ort, oder alles ist wieder am alten.</summary>
        Friend Sub Complete()
            _finished = True
        End Sub

        ''' <summary>Aus dem Verschieben wurde eine Kopie, weil die Quelle sich nicht entfernen laesst: ab hier
        ''' darf nichts mehr sie nachtraeglich entfernen.</summary>
        Friend Sub Drop()
            TryClear(_stream)
            _dropped = True
            _finished = True
        End Sub

        ''' <summary>Gibt das Journal frei. Ohne <see cref="Complete"/> ist der Vorgang gescheitert: liegt die
        ''' Quelle da, hat er selbst alles zurueckgenommen, sonst bleibt der Eintrag fuer das Nachholen.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            Dim stream = _stream
            If stream Is Nothing Then Return
            _stream = Nothing
            If _current Is Me Then _current = Nothing
            If Not _finished AndAlso Not CaseOnlyRename.HasOldName(Data.Source, Data.Target) Then
                stream.Dispose()
                FileTransferRecovery.ScheduleRetry()
                Return
            End If
            If TryClear(stream) Then
                SyncLock _idle
                    _idle.Push((_filePath, stream))
                End SyncLock
            Else
                stream.Dispose()
            End If
        End Sub

        Private Shared Function OpenOwn() As (FilePath As String, Stream As FileStream)
            Dim folder = Path.Combine(AppFolders.DataRoot, FolderName)
            SyncLock _idle
                While _idle.Count > 0
                    Dim waiting = _idle.Pop()
                    If String.Equals(Path.GetDirectoryName(waiting.FilePath), folder, StringComparison.Ordinal) AndAlso File.Exists(waiting.FilePath) Then Return waiting
                    waiting.Stream.Dispose()
                    DeleteEmpty(waiting.FilePath)
                End While
            End SyncLock
            Directory.CreateDirectory(folder)
            Dim attempt = 0
            Do
                attempt += 1
                Dim filePath = Path.Combine(folder, AppFolders.MachineTag & "." & Guid.NewGuid().ToString("N") & Extension)
                Dim stream As FileStream = Nothing
                Try
                    stream = New FileStream(filePath, New FileStreamOptions With {
                        .Mode = FileMode.CreateNew, .Access = FileAccess.ReadWrite, .Share = FileShare.None, .BufferSize = 0})
                    ' Zwischen Anlegen und Sperren kann ein anderes Fenster die leere Datei weggeraeumt haben.
                    If File.Exists(filePath) Then Return (filePath, stream)
                    stream.Dispose()
                Catch ex As IOException When attempt < 3
                End Try
                If attempt >= 3 Then Throw New IOException(filePath)
            Loop
        End Function

        Private Shared Sub AppendLine(stream As FileStream, json As String, toDisk As Boolean)
            Dim bytes = Encoding.UTF8.GetBytes(json & ControlChars.Lf)
            stream.Position = stream.Length
            stream.Write(bytes, 0, bytes.Length)
            If toDisk Then stream.Flush(flushToDisk:=True)
        End Sub

        Private Shared Function TryClear(stream As FileStream) As Boolean
            Try
                stream.SetLength(0)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.JournalClear", ex)
                Return False
            End Try
        End Function

        Private Shared Sub DeleteEmpty(filePath As String)
            Try
                If File.Exists(filePath) AndAlso New FileInfo(filePath).Length = 0 Then File.Delete(filePath)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
            End Try
        End Sub

        ' ── Liegengebliebene ─────────────────────────────────────────────────────

        ''' <summary>Die Journale dieses Rechners, die kein laufender Vorgang haelt, jedes gesperrt fuer den
        ''' Aufrufer. Leere fallen dabei weg; ein beschaedigtes oder eines einer neueren Fassung bleibt
        ''' unberuehrt.</summary>
        Friend Shared Iterator Function OpenAbandoned(dataRoot As String) As IEnumerable(Of FileTransferJournal)
            Dim files As String()
            Try
                Dim folder = Path.Combine(dataRoot, FolderName)
                If Not Directory.Exists(folder) Then Return
                files = Directory.GetFiles(folder, AppFolders.MachineTag & ".*" & Extension)
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.Journals", ex)
                Return
            End Try
            For Each found In files
                Dim journal = TryOpen(found)
                If journal IsNot Nothing Then Yield journal
            Next
        End Function

        Private Shared Function TryOpen(filePath As String) As FileTransferJournal
            Dim stream As FileStream = Nothing
            Try
                stream = New FileStream(filePath, New FileStreamOptions With {
                    .Mode = FileMode.Open, .Access = FileAccess.ReadWrite, .Share = FileShare.None, .BufferSize = 0})
                If stream.Length = 0 Then
                    ' Mit der Sperre loeschen, damit kein anderes Fenster dazwischen hineinschreibt. Windows
                    ' laesst das nicht zu, legt dort aber auch schon gesperrt an.
                    If Not OperatingSystem.IsWindows() Then File.Delete(filePath)
                    stream.Dispose()
                    If OperatingSystem.IsWindows() Then DeleteEmpty(filePath)
                    Return Nothing
                End If
                Dim bytes(CInt(stream.Length) - 1) As Byte
                stream.ReadExactly(bytes, 0, bytes.Length)
                Dim text = Encoding.UTF8.GetString(bytes)
                Dim lines = text.Substring(0, text.LastIndexOf(ControlChars.Lf) + 1).Split(ControlChars.Lf, StringSplitOptions.RemoveEmptyEntries)
                Dim data = If(lines.Length = 0, Nothing, JsonSerializer.Deserialize(Of Header)(lines(0)))
                If Not IsUsable(data) Then
                    stream.Dispose()
                    DiagnosticLogService.LogAlways("FileTransfer.Journal", "nicht lesbar oder nicht von hier, bleibt liegen: " & filePath)
                    Return Nothing
                End If
                ' Nicht jedes Dateisystem kennt Sperren: ein anderer lebender Prozess behaelt seines.
                If data.ProcessId <> Environment.ProcessId AndAlso CatalogLock.IsAlive(data.ProcessId, data.StartedUtc) Then
                    stream.Dispose()
                    Return Nothing
                End If
                Dim result As New FileTransferJournal(filePath, stream, data)
                result.Notes.AddRange(lines.Skip(1).Select(Function(l) JsonSerializer.Deserialize(Of Note)(l)))
                Return result
            Catch ex As Exception
                ' Gehalten (ein laufender Vorgang, auch in einem anderen Fenster), eben geloescht oder nicht lesbar.
                stream?.Dispose()
                If Not (TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException) Then
                    DiagnosticLogService.LogException("FileTransfer.Journal", ex)
                End If
                Return Nothing
            End Try
        End Function

        Private Shared Function IsUsable(data As Header) As Boolean
            Return data IsNot Nothing AndAlso data.Version = CurrentVersion AndAlso
                   Path.IsPathFullyQualified(If(data.Source, "")) AndAlso Path.IsPathFullyQualified(If(data.Target, "")) AndAlso
                   Path.IsPathFullyQualified(If(data.Staging, "")) AndAlso
                   CatalogLock.IsOwnMachine(New CatalogLockHolder With {.Machine = data.Machine, .MachineId = data.MachineId})
        End Function

        ''' <summary>Der Faden arbeitet dieses liegengebliebene ab: was er bewegt, wird darin vermerkt.</summary>
        Friend Sub MakeCurrent()
            _current = Me
        End Sub

        ''' <summary>Gibt ein liegengebliebenes frei; ist es erledigt, faellt die Datei weg.</summary>
        Friend Sub Release(done As Boolean)
            If _current Is Me Then _current = Nothing
            Dim stream = _stream
            If stream Is Nothing Then Return
            _stream = Nothing
            Dim cleared = done AndAlso TryClear(stream)
            stream.Dispose()
            If cleared Then DeleteEmpty(_filePath)
        End Sub

    End Class

End Namespace
