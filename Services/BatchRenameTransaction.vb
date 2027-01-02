Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Text.Json
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Wie weit ein Stapel ist. Steht im Journal, BEVOR der naechste Abschnitt beginnt.</summary>
    Friend Enum BatchRenameStage
        ''' <summary>Die Dateien gehen auf ihre Zwischennamen, oder von dort zurueck auf die alten.</summary>
        Aside
        ''' <summary>Alle liegen unter Zwischennamen und gehen auf die neuen.</summary>
        Final
        ''' <summary>Alle haben ihren neuen Namen, geteilte Begleitdateien werden kopiert.</summary>
        Copies
        ''' <summary>Die Dateien sind fertig; die Eintraege des Katalogs gehen beiseite.</summary>
        CatalogAside
        ''' <summary>Die Eintraege des Katalogs gehen auf die neuen Pfade.</summary>
        CatalogFinal
    End Enum

    ''' <summary>
    ''' Das Journal EINES Stapels: eine Datei im Datenordner, geschrieben vor dem ersten Umbenennen und
    ''' geloescht, wenn alles steht oder alles zurueckgenommen ist. Liegt beim Start noch eines da, wurde
    ''' der Stapel unterbrochen.
    '''
    ''' DEN DATENORDNER BENUTZEN MEHRERE: ein zweites Fenster, ein anderer Rechner. Wie bei der
    ''' Katalogsperre (<see cref="CatalogLock"/>) haelt der laufende Stapel neben seiner Datei eine
    ''' zweite (".alive") mit FileShare.None offen; das Betriebssystem gibt sie frei, wenn der Prozess
    ''' endet. Zurueckgenommen wird nur, was von DIESEM Rechner stammt und dessen Sperre niemand haelt:
    ''' auf einem anderen Rechner kann derselbe Pfad etwas anderes meinen, und ob sein Lauf noch lebt,
    ''' laesst sich von hier nicht sagen.
    ''' </summary>
    Friend NotInheritable Class BatchRenameJournal
        Implements IDisposable

        Friend Const FolderName As String = "rename-journals"
        Private Const AliveExtension As String = ".alive"
        Private Const CurrentVersion As Integer = 1

        ''' <summary>Der Inhalt der Datei.</summary>
        Friend NotInheritable Class Content
            Public Property Version As Integer = CurrentVersion
            Public Property Machine As String = ""
            Public Property MachineId As String = ""
            Public Property Stage As BatchRenameStage
            ''' <summary>Der Nutzer weiss schon, dass sich etwas nicht zuruecknehmen liess.</summary>
            Public Property Reported As Boolean
            Public Property Steps As List(Of BatchRenameStep) = New List(Of BatchRenameStep)()
            Public Property Copies As List(Of BatchRenameCopy) = New List(Of BatchRenameCopy)()
            Public Property Moves As List(Of BatchRenameMove) = New List(Of BatchRenameMove)()
        End Class

        Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {.WriteIndented = True}

        Private ReadOnly _filePath As String
        Private _alive As FileStream
        Friend ReadOnly Data As Content

        Private Sub New(filePath As String, alive As FileStream, data As Content)
            _filePath = filePath
            _alive = alive
            Me.Data = data
        End Sub

        Friend ReadOnly Property FilePath As String
            Get
                Return _filePath
            End Get
        End Property

        ''' <summary>Legt das Journal an. Wirft, wenn es sich nicht schreiben laesst: ohne Journal
        ''' beginnt kein Stapel.</summary>
        Friend Shared Function Create(dataRoot As String, plan As BatchRenamePlan) As BatchRenameJournal
            Dim folder = Path.Combine(dataRoot, FolderName)
            Directory.CreateDirectory(folder)
            Dim filePath = Path.Combine(folder, AppFolders.MachineTag & "." & Guid.NewGuid().ToString("N") & ".json")
            ' Erst die Sperre, dann die Datei: wer die Datei sieht, findet sie schon gehalten.
            Dim alive = OpenAlive(filePath)
            Dim journal As New BatchRenameJournal(filePath, alive, New Content With {
                .Machine = AppFolders.ThisMachineName, .MachineId = CatalogLock.OwnMachineId,
                .Stage = BatchRenameStage.Aside, .Steps = plan.Steps, .Copies = plan.Copies, .Moves = plan.Moves})
            Try
                journal.Write()
                Return journal
            Catch
                journal.TryRemove()
                journal.Dispose()
                Throw
            End Try
        End Function

        ''' <summary>Die Journale dieses Rechners, die kein laufender Stapel haelt, jedes gesperrt fuer
        ''' den Aufrufer. Ein unlesbares oder eines einer neueren Fassung bleibt unberuehrt.</summary>
        Friend Shared Iterator Function OpenAbandoned(dataRoot As String) As IEnumerable(Of BatchRenameJournal)
            Dim folder = Path.Combine(dataRoot, FolderName)
            Dim files As String()
            Try
                If Not Directory.Exists(folder) Then Return
                files = Directory.GetFiles(folder, "*.json")
            Catch ex As Exception
                DiagnosticLogService.LogException("BatchRename.Journals", ex)
                Return
            End Try
            For Each found In files.OrderBy(Function(f) f, StringComparer.Ordinal)
                Dim journal = TryOpen(found)
                If journal IsNot Nothing Then Yield journal
            Next
        End Function

        Private Shared Function TryOpen(filePath As String) As BatchRenameJournal
            Dim alive As FileStream = Nothing
            Try
                If Not IsOwn(Read(filePath)) Then Return Nothing
                alive = OpenAlive(filePath)
                ' Mit der Sperre noch einmal: bis eben kann der Stapel gelaufen sein.
                Dim data = If(File.Exists(filePath), Read(filePath), Nothing)
                If Not IsOwn(data) Then
                    alive.Dispose()
                    If Not File.Exists(filePath) Then File.Delete(AlivePath(filePath))
                    Return Nothing
                End If
                Return New BatchRenameJournal(filePath, alive, data)
            Catch ex As Exception
                ' Gehalten (ein laufender Stapel), eben geloescht oder nicht lesbar.
                alive?.Dispose()
                If Not (TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException) Then
                    DiagnosticLogService.LogException("BatchRename.Journal", ex)
                End If
                Return Nothing
            End Try
        End Function

        Private Shared Function Read(filePath As String) As Content
            Return JsonSerializer.Deserialize(Of Content)(File.ReadAllText(filePath), JsonOptions)
        End Function

        Private Shared Function IsOwn(data As Content) As Boolean
            Return data IsNot Nothing AndAlso data.Version = CurrentVersion AndAlso data.Steps IsNot Nothing AndAlso
                   data.Copies IsNot Nothing AndAlso data.Moves IsNot Nothing AndAlso
                   CatalogLock.IsOwnMachine(New CatalogLockHolder With {.Machine = data.Machine, .MachineId = data.MachineId})
        End Function

        Private Shared Function AlivePath(filePath As String) As String
            Return Path.ChangeExtension(filePath, AliveExtension)
        End Function

        Private Shared Function OpenAlive(filePath As String) As FileStream
            Return New FileStream(AlivePath(filePath), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
        End Function

        ''' <summary>Vermerkt den naechsten Abschnitt, bis auf die Platte. Scheitert das, bleibt es beim
        ''' bisherigen, und die Ausnahme fliegt weiter.</summary>
        Friend Sub Enter(stage As BatchRenameStage)
            Dim before = Data.Stage
            Data.Stage = stage
            Try
                Write()
            Catch
                Data.Stage = before
                Throw
            End Try
        End Sub

        Friend Sub Write()
            JsonStoreService.WriteAtomicOrThrow(_filePath, JsonSerializer.Serialize(Data, JsonOptions))
        End Sub

        ''' <summary>Wie <see cref="Write"/>, ein Fehler steht nur im Protokoll.</summary>
        Friend Sub TryWrite()
            Try
                Write()
            Catch ex As Exception
                DiagnosticLogService.LogException("BatchRename.JournalWrite", ex)
            End Try
        End Sub

        ''' <summary>Der Stapel ist fertig oder ganz zurueckgenommen.</summary>
        Friend Sub TryRemove()
            Try
                File.Delete(_filePath)
                File.Delete(AlivePath(_filePath))
            Catch ex As Exception
                ' Unter Windows laesst sich die gehaltene Sperrdatei nicht loeschen; das holt Dispose nach.
                If File.Exists(_filePath) Then DiagnosticLogService.LogException("BatchRename.JournalRemove", ex)
            End Try
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            Dim held = Interlocked.Exchange(_alive, Nothing)
            If held Is Nothing Then Return
            held.Dispose()
            Try
                If Not File.Exists(_filePath) Then File.Delete(AlivePath(_filePath))
            Catch ex As Exception
                DiagnosticLogService.LogException("BatchRename.JournalRelease", ex)
            End Try
        End Sub
    End Class

    ''' <summary>
    ''' Das Stapel-Umbenennen, ALLES ODER NICHTS: am Ende tragen alle Dateien ihre neuen Namen oder alle
    ''' ihre alten.
    '''
    ''' DER ABLAUF: ein Plan (<see cref="BatchRenamePlan"/>), das Journal, dann jede Datei auf einen
    ''' versteckten Zwischennamen im selben Ordner, erst danach jede auf ihren neuen. Dazwischen ist
    ''' jeder Name des Stapels frei, deshalb gehen ein Tausch und eine geaenderte Schreibweise. Geteilte
    ''' Begleitdateien werden zuletzt kopiert. Katalog, Vorschaubilder und Freigaben ziehen erst um,
    ''' wenn alle Dateien fertig sind.
    '''
    ''' EIN FEHLER, auch an einer Begleitdatei, nimmt alles zurueck. Gelingt das nicht ganz (die Freigabe
    ''' ist weg), bleibt das Journal liegen, und es wird nachgeholt: beim naechsten Start und solange
    ''' das Programm laeuft alle <see cref="RetryInterval"/>.
    '''
    ''' NUR UMBENENNEN, nie Bilddaten kopieren, und NIE eine vorhandene Datei ersetzen, auch nicht beim
    ''' Zuruecknehmen (<see cref="RenameToFreeName"/>).
    '''
    ''' NACH EINEM ABSTURZ wird ohne Rueckfrage zurueckgenommen. Waren alle Dateien schon fertig, wird
    ''' stattdessen der Katalog nachgezogen.
    ''' </summary>
    Friend NotInheritable Class BatchRenameTransaction

        Private Sub New()
        End Sub

        ''' <summary>Fuer den Pruefstand: wird vor jedem Schritt gerufen (Abschnitt, Pfad) und wirft, um
        ''' einen Fehler nachzustellen.</summary>
        Friend Shared FaultProbe As Action(Of String, String)

        ''' <summary>Fuer den Pruefstand: das Programm endet an dieser Stelle. Nichts wird
        ''' zurueckgenommen, das Journal bleibt liegen, seine Sperre faellt.</summary>
        Friend NotInheritable Class SimulatedCrashException
            Inherits Exception
        End Class

        Private Shared ReadOnly RetryInterval As TimeSpan = TimeSpan.FromMinutes(1)
        ''' <summary>So viele Dateien nennt eine Meldung hoechstens.</summary>
        Private Const MaxReportedFiles As Integer = 20

        ''' <summary>Stapel, deren haengende Dateien in dieser Sitzung schon gemeldet sind.</summary>
        Private Shared ReadOnly _reportedThisSession As New HashSet(Of String)(StringComparer.Ordinal)

        ''' <summary>Ein Stapel zur Zeit.</summary>
        Private Shared ReadOnly _runGate As New Object()
        ''' <summary>Das Nachholen hat eine eigene Sperre: haengt es an einer Freigabe, die nicht
        ''' antwortet, darf es keinen neuen Stapel aufhalten. Welches Journal wem gehoert, regelt die
        ''' Sperrdatei daneben.</summary>
        Private Shared ReadOnly _recoverGate As New Object()
        Private Shared _report As Action(Of String)
        Private Shared _retryTimer As Timer

        ' ── Der Stapel ───────────────────────────────────────────────────────────

        ''' <summary>Benennt alle Dateien und Ordner um oder keine. Eine Ausnahme traegt den Text fuer
        ''' den Nutzer. Liest und schreibt Dateien: nicht auf dem Anzeigefaden rufen.</summary>
        Friend Shared Sub Run(renames As IEnumerable(Of (Source As String, Target As String)))
            SyncLock _runGate
                Dim plan = BuildPlan(renames)
                If plan.Steps.Count = 0 Then Return

                Using PendingFileWriters.Hold()
                    Dim journal As BatchRenameJournal
                    Try
                        journal = BatchRenameJournal.Create(AppFolders.DataRoot, plan)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("BatchRename.JournalCreate", ex)
                        Throw New IOException(NothingRenamed(AppFolders.DataRoot & ": " & ex.Message), ex)
                    End Try
                    Using journal
                        Dim guards = GuardFolders(journal.Data)
                        Try
                            RenameFiles(journal)
                            Try
                                MoveCatalog(journal)
                                journal.TryRemove()
                            Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                                ' Die Dateien sind fertig. Der Katalog wird aus dem Journal nachgezogen.
                                DiagnosticLogService.LogException("BatchRename.Catalog", ex)
                                ScheduleRetry()
                            End Try
                        Finally
                            ReleaseGuards(guards)
                            ForgetListings(journal.Data)
                        End Try
                    End Using
                End Using
            End SyncLock
        End Sub

        ''' <summary>Wirft mit demselben Text wie <see cref="Run"/>, wenn ein Name schon vergeben ist.
        ''' Aendert nichts. Fuer Ansichten, die ihr Bild erst freigeben sollen, wenn es auch weitergeht.
        ''' Liest Ordner: nicht auf dem Anzeigefaden rufen.</summary>
        Friend Shared Sub Check(renames As IEnumerable(Of (Source As String, Target As String)))
            BuildPlan(renames)
        End Sub

        Private Shared Function BuildPlan(renames As IEnumerable(Of (Source As String, Target As String))) As BatchRenamePlan
            Try
                Return BatchRenamePlan.Build(renames)
            Catch ex As BatchRenameConflictException
                Throw New IOException(NothingRenamed(ShortList(ex.Lines)), ex)
            Catch ex As Exception
                DiagnosticLogService.LogException("BatchRename.Plan", ex)
                Throw New IOException(NothingRenamed(ex.Message), ex)
            End Try
        End Function

        ''' <summary>Die Dateien, vor und zurueck. Kehrt nur zurueck, wenn alle ihren neuen Namen haben
        ''' und das im Journal steht.</summary>
        Private Shared Sub RenameFiles(journal As BatchRenameJournal)
            Dim data = journal.Data
            Dim current = ""
            Try
                For Each entry In data.Steps
                    current = entry.Source
                    FaultProbe?.Invoke("aside", current)
                    RenameToFreeName(entry.Source, entry.Via)
                Next
                current = journal.FilePath
                FaultProbe?.Invoke("journal", current)
                journal.Enter(BatchRenameStage.Final)
                For Each entry In data.Steps
                    current = entry.Target
                    FaultProbe?.Invoke("final", current)
                    RenameToFreeName(entry.Via, entry.Target)
                Next
                If data.Copies.Count > 0 Then
                    current = journal.FilePath
                    FaultProbe?.Invoke("journal", current)
                    journal.Enter(BatchRenameStage.Copies)
                    For Each entry In data.Copies
                        current = entry.Target
                        FaultProbe?.Invoke("copy", current)
                        File.Copy(entry.Source, entry.Via, overwrite:=False)
                        StagedFileTransfer.EnsureCopyOnDisk(entry.Source, entry.Via)
                        RenameToFreeName(entry.Via, entry.Target)
                        entry.Created = True
                    Next
                End If
                current = journal.FilePath
                FaultProbe?.Invoke("journal", current)
                journal.Enter(BatchRenameStage.CatalogAside)
            Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                DiagnosticLogService.LogException("BatchRename.Rename", ex)
                Dim reason = Path.GetFileName(current) & ": " & ex.Message
                Dim stuck = Undo(journal, afterCrash:=False)
                If stuck.Count = 0 Then
                    journal.TryRemove()
                    Throw New IOException(NothingRenamed(reason), ex)
                End If
                data.Reported = True
                journal.TryWrite()
                ScheduleRetry()
                Throw New IOException(reason & Environment.NewLine & NotUndone(stuck), ex)
            End Try
        End Sub

        ' ── Zuruecknehmen ────────────────────────────────────────────────────────

        ''' <summary>Gibt allen Dateien ihre alten Namen zurueck, wieder ueber die Zwischennamen: erst
        ''' dann sind alle alten Namen frei. Liefert, was sich nicht zuruecknehmen liess (alter Name und
        ''' wo die Datei liegt); leer heisst, alles ist wie vorher.</summary>
        Private Shared Function Undo(journal As BatchRenameJournal, afterCrash As Boolean) As List(Of String)
            Dim data = journal.Data
            Dim stuck As New List(Of String)()
            If data.Stage = BatchRenameStage.Copies Then
                For Each entry In data.Copies
                    Try
                        FaultProbe?.Invoke("undo-copy", entry.Target)
                        RemoveCopy(entry, afterCrash)
                    Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                        DiagnosticLogService.LogException("BatchRename.UndoCopy", ex)
                        stuck.Add(entry.Target)
                    End Try
                Next
                ' Eine Kopie, die noch daliegt, findet ihre Vorlage nur unter deren neuem Namen: der
                ' Rest bleibt mit ihr stehen und wird zusammen nachgeholt.
                If stuck.Count > 0 Then Return stuck
            End If

            For Each entry In Enumerable.Reverse(data.Steps)
                If Locate(entry, data.Stage) <> StepPlace.AtTarget Then Continue For
                Try
                    FaultProbe?.Invoke("undo-final", entry.Target)
                    RenameToFreeName(entry.Target, entry.Via)
                    entry.Stuck = False
                Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                    DiagnosticLogService.LogException("BatchRename.UndoFinal", ex)
                    entry.Stuck = True
                    stuck.Add(NowAt(entry, entry.Target))
                End Try
            Next
            ' Ab hier liegt nichts mehr unter einem neuen Namen, ausser was vermerkt ist. Scheitert das
            ' Schreiben, unterscheiden Groesse und Zeit die Dateien (Locate).
            data.Stage = BatchRenameStage.Aside
            journal.TryWrite()

            For Each entry In Enumerable.Reverse(data.Steps)
                If Locate(entry, data.Stage) <> StepPlace.AtVia Then Continue For
                Try
                    FaultProbe?.Invoke("undo-aside", entry.Source)
                    RenameToFreeName(entry.Via, entry.Source)
                Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                    DiagnosticLogService.LogException("BatchRename.UndoAside", ex)
                    stuck.Add(NowAt(entry, entry.Via))
                End Try
            Next
            Return stuck
        End Function

        Private Shared Function NowAt(entry As BatchRenameStep, place As String) As String
            Return entry.Source & ": " & Path.GetFileName(place)
        End Function

        ''' <summary>Entfernt eine selbst angelegte Kopie. Was nicht bytegleich mit der Vorlage ist,
        ''' stammt nicht von hier oder wurde inzwischen geaendert und bleibt.</summary>
        Private Shared Sub RemoveCopy(entry As BatchRenameCopy, afterCrash As Boolean)
            If File.Exists(entry.Via) Then
                ' Unter dem Zwischennamen liegt nur, was dieser Stapel anlegte, vielleicht halb. Am Ziel
                ' ist dann noch nichts von ihm.
                File.Delete(entry.Via)
                Return
            End If
            If Not entry.Created AndAlso Not afterCrash Then Return
            If Not File.Exists(entry.Target) Then Return
            If Not File.ReadAllBytes(entry.Source).AsSpan().SequenceEqual(File.ReadAllBytes(entry.Target)) Then Return
            File.Delete(entry.Target)
        End Sub

        Private Enum StepPlace
            AtSource
            AtVia
            AtTarget
        End Enum

        ''' <summary>Wo die Datei eines Schritts gerade liegt. Der Zwischenname ist einmalig und
        ''' entscheidet zuerst, dann der Abschnitt. Alter und neuer Name koennen dagegen beide belegt
        ''' sein, bei einem Tausch von der jeweils anderen Datei: dort zaehlt zusaetzlich, ob Groesse
        ''' und Zeit nur unter dem alten Namen passen.</summary>
        Private Shared Function Locate(entry As BatchRenameStep, stage As BatchRenameStage) As StepPlace
            If Exists(entry.Via) Then Return StepPlace.AtVia
            If stage = BatchRenameStage.Aside AndAlso Not entry.Stuck Then Return StepPlace.AtSource
            If Matches(entry, entry.Source) AndAlso Not Matches(entry, entry.Target) Then Return StepPlace.AtSource
            Return If(Exists(entry.Target), StepPlace.AtTarget, StepPlace.AtSource)
        End Function

        Private Shared Function Matches(entry As BatchRenameStep, candidate As String) As Boolean
            Dim info As FileSystemInfo = If(entry.IsFolder, CType(New DirectoryInfo(candidate), FileSystemInfo), New FileInfo(candidate))
            If Not info.Exists Then Return False
            If Not entry.IsFolder AndAlso CType(info, FileInfo).Length <> entry.Length Then Return False
            Return Math.Abs(info.LastWriteTimeUtc.Ticks - entry.WriteTicks) <= TimeSpan.TicksPerSecond * 2
        End Function

        ' ── Katalog ──────────────────────────────────────────────────────────────

        ''' <summary>Zieht nach, was am Pfad haengt: Rechte der Browser-Benutzer, Katalogzeilen,
        ''' Vorschaubilder, Freigaben. Wer das Ziel eines anderen verlaesst, geht ueber den
        ''' Zwischennamen, sonst ueberschriebe ein Tausch die Eintraege. Jeder der beiden Abschnitte
        ''' darf nach einem Abbruch noch einmal laufen.</summary>
        Private Shared Sub MoveCatalog(journal As BatchRenameJournal)
            Dim data = journal.Data
            Dim library = LibraryService.Instance
            If data.Stage = BatchRenameStage.CatalogAside Then
                Dim detours = data.Moves.Where(Function(m) m.Detour).ToList()
                For Each move In detours.Where(Function(m) m.IsFolder)
                    UserAccountService.MoveFolderRules(move.OldPath, move.ViaPath)
                Next
                ' Was an einem neuen Pfad noch steht, beschreibt eine Datei, die es nicht mehr gibt.
                library.MoveCatalogEntriesOfBatch(
                    detours.Select(Function(m) (m.OldPath, m.ViaPath, m.IsFolder)), skipIfTargetHasRows:=True,
                    clearAfterwards:=data.Moves.Where(Function(m) Not PathIdentity.AreSame(m.OldPath, m.NewPath)).Select(Function(m) m.NewPath))
                For Each move In detours
                    library.MoveAttachmentsOfBatch(move.OldPath, move.ViaPath, move.NewPath, move.IsFolder)
                Next
                FaultProbe?.Invoke("catalog", journal.FilePath)
                journal.Enter(BatchRenameStage.CatalogFinal)
            End If
            Dim starts = data.Moves.Select(Function(m) (OldPath:=If(m.Detour, m.ViaPath, m.OldPath), m.NewPath, m.IsFolder)).ToList()
            For Each move In starts.Where(Function(m) m.IsFolder)
                UserAccountService.MoveFolderRules(move.OldPath, move.NewPath)
            Next
            library.MoveCatalogEntriesOfBatch(starts, skipIfTargetHasRows:=False, clearAfterwards:=Array.Empty(Of String)())
            For Each move In starts
                library.MoveAttachmentsOfBatch(move.OldPath, move.NewPath, move.NewPath, move.IsFolder)
            Next
            FaultProbe?.Invoke("catalog", journal.FilePath)
        End Sub

        ''' <summary>Solange der Stapel laeuft: die Ordnerregeln gelten an allen Namen, und was jemand unter einem
        ''' davon liest, kommt nicht in den Katalog.</summary>
        Private Shared Function GuardFolders(data As BatchRenameJournal.Content) As List(Of IDisposable)
            Return data.Moves.Where(Function(m) m.IsFolder).
                Select(Function(m) UserAccountService.GuardFolderMove(m.OldPath, m.ViaPath, m.NewPath)).
                Append(MovedPaths.BeginMoving(data.Moves.SelectMany(Function(m) {m.OldPath, m.NewPath}))).ToList()
        End Function

        Private Shared Sub ReleaseGuards(guards As List(Of IDisposable))
            For Each guard In guards
                guard.Dispose()
            Next
        End Sub

        Private Shared Sub ForgetListings(data As BatchRenameJournal.Content)
            For Each folder In FoldersOf(data)
                XmpSidecarService.ForgetFolderListing(folder)
            Next
        End Sub

        Private Shared Function FoldersOf(data As BatchRenameJournal.Content) As List(Of String)
            Return data.Steps.Select(Function(s) Path.GetDirectoryName(s.Source)).Distinct(StringComparer.Ordinal).ToList()
        End Function

        ' ── Nach einem Abbruch ───────────────────────────────────────────────────

        ''' <summary>Holt beim Start nach, was ein unterbrochener Stapel offen liess, im Hintergrund und
        ''' ohne Rueckfrage. <paramref name="report"/> bekommt danach je Stapel einen Text; es wird auf
        ''' einem Hintergrundfaden gerufen.</summary>
        Friend Shared Sub StartRecovery(report As Action(Of String))
            Volatile.Write(_report, report)
            Task.Run(AddressOf RecoverInBackground)
        End Sub

        Private Shared Sub RecoverInBackground()
            Try
                SyncLock _recoverGate
                    RecoverAll()
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("BatchRename.Recover", ex)
            End Try
        End Sub

        Private Shared Sub ScheduleRetry()
            Dim before = _retryTimer
            _retryTimer = New Timer(Sub(state) RecoverInBackground(), Nothing, RetryInterval, Timeout.InfiniteTimeSpan)
            before?.Dispose()
        End Sub

        Private Shared Sub RecoverAll()
            ' Ist der gewaehlte Datenordner nicht erreichbar, liegt das Journal am Ort ab Werk.
            Dim roots = {AppFolders.DataRoot, AppFolders.DefaultDataRoot}.
                Where(Function(r) Not String.IsNullOrEmpty(r)).Distinct(PathIdentity.Comparer)
            Dim messages As New List(Of String)()
            Dim waiting = False
            For Each root In roots
                waiting = Not RecoverIn(root, messages) OrElse waiting
            Next
            If waiting Then ScheduleRetry()
            Dim report = Volatile.Read(_report)
            For Each message In messages
                DiagnosticLogService.LogAlways("BatchRename.Recover", message)
                report?.Invoke(message)
            Next
        End Sub

        ''' <summary>Die liegengebliebenen Stapel eines Datenordners. False, wenn einer liegen bleiben
        ''' muss und spaeter noch einmal versucht wird.</summary>
        Friend Shared Function RecoverIn(dataRoot As String, messages As List(Of String)) As Boolean
            Dim complete = True
            For Each journal In BatchRenameJournal.OpenAbandoned(dataRoot)
                Using journal
                    Try
                        If Not RecoverOne(journal, messages) Then complete = False
                    Catch ex As Exception When TypeOf ex IsNot SimulatedCrashException
                        DiagnosticLogService.LogException("BatchRename.RecoverOne", ex)
                        complete = False
                    End Try
                End Using
            Next
            Return complete
        End Function

        Private Shared Function RecoverOne(journal As BatchRenameJournal, messages As List(Of String)) As Boolean
            Dim data = journal.Data
            Dim folders = FoldersOf(data)
            If data.Stage < BatchRenameStage.CatalogAside Then
                ' Ein Ordner fehlt: alles bleibt liegen, bis er wieder da ist.
                If Not folders.All(Function(f) IsReachable(f, data)) Then Return False
            End If
            Dim writers = PendingFileWriters.Hold()
            Dim guards = GuardFolders(data)
            Try
                If data.Stage < BatchRenameStage.CatalogAside AndAlso FilesAreDone(data) Then journal.Enter(BatchRenameStage.CatalogAside)
                If data.Stage >= BatchRenameStage.CatalogAside Then
                    ' Ohne den Katalog (ein anderer Rechner hat ihn) ginge der Umzug in einen leeren.
                    If Not CatalogLock.HasCatalog Then Return False
                    MoveCatalog(journal)
                    journal.TryRemove()
                    messages.Add(String.Format(LocalizationService.T("Ein unterbrochenes Stapel-Umbenennen wurde abgeschlossen. Alle Dateien tragen ihre neuen Namen: {0}"),
                                               String.Join(", ", folders)))
                    Return True
                End If

                Dim touched = data.Reported OrElse data.Stage <> BatchRenameStage.Aside OrElse
                              data.Steps.Any(Function(s) Locate(s, data.Stage) <> StepPlace.AtSource)
                Dim stuck = Undo(journal, afterCrash:=True)
                If stuck.Count > 0 Then
                    ' Je Programmstart einmal: bis dahin tragen die Dateien einen versteckten Namen, und
                    ' wer die erste Meldung uebersah, hielte sie fuer verloren.
                    Dim firstThisSession As Boolean
                    SyncLock _reportedThisSession
                        firstThisSession = _reportedThisSession.Add(String.Join(vbLf, data.Steps.Select(Function(s) s.Via)))
                    End SyncLock
                    If firstThisSession Then messages.Add(NotUndone(stuck))
                    data.Reported = True
                    journal.TryWrite()
                    Return False
                End If
                journal.TryRemove()
                If touched Then
                    messages.Add(String.Format(LocalizationService.T("Ein unterbrochenes Stapel-Umbenennen wurde zurückgenommen. Alle Dateien tragen wieder ihre alten Namen: {0}"),
                                               String.Join(", ", folders)))
                End If
                Return True
            Finally
                ReleaseGuards(guards)
                writers.Dispose()
                ForgetListings(data)
            End Try
        End Function

        ''' <summary>Alle Dateien unter ihrem neuen Namen und alle Kopien angelegt? Dann fehlte nur der
        ''' Vermerk davon. Ist dem Nutzer schon gesagt, dass zurueckgenommen wird, bleibt es dabei.</summary>
        Private Shared Function FilesAreDone(data As BatchRenameJournal.Content) As Boolean
            If data.Reported OrElse data.Stage = BatchRenameStage.Aside Then Return False
            If data.Copies.Count > 0 AndAlso data.Stage <> BatchRenameStage.Copies Then Return False
            Return data.Steps.All(Function(s) Locate(s, data.Stage) = StepPlace.AtTarget) AndAlso
                   data.Copies.All(Function(c) Not File.Exists(c.Via) AndAlso File.Exists(c.Target))
        End Function

        ''' <summary>Ist der Ordner da? Der leere Einhaengepunkt einer getrennten Freigabe ist es auch;
        ''' findet sich darin keine einzige Datei des Stapels, zaehlt er als nicht erreichbar.</summary>
        Private Shared Function IsReachable(folder As String, data As BatchRenameJournal.Content) As Boolean
            If Not Directory.Exists(folder) Then Return False
            Return data.Steps.Where(Function(s) String.Equals(Path.GetDirectoryName(s.Source), folder, StringComparison.Ordinal)).
                Any(Function(s) Exists(s.Via) OrElse Exists(s.Source) OrElse Exists(s.Target))
        End Function

        ' ── Texte ────────────────────────────────────────────────────────────────

        Private Shared Function NothingRenamed(reason As String) As String
            Return LocalizationService.T("Nichts wurde umbenannt.") & Environment.NewLine & reason
        End Function

        Private Shared Function NotUndone(files As List(Of String)) As String
            Return LocalizationService.T("Das Stapel-Umbenennen ließ sich nicht ganz zurücknehmen. FerrumPix holt das nach, sobald die Dateien wieder erreichbar sind. Betroffen:") &
                   Environment.NewLine & ShortList(files)
        End Function

        Private Shared Function ShortList(lines As IReadOnlyList(Of String)) As String
            Return String.Join(Environment.NewLine, lines.Take(MaxReportedFiles)) &
                   If(lines.Count > MaxReportedFiles, Environment.NewLine & "… (" & lines.Count & ")", "")
        End Function

        ' ── Umbenennen ohne Ersetzen ─────────────────────────────────────────────

        Private Shared Function Exists(candidate As String) As Boolean
            If File.Exists(candidate) OrElse Directory.Exists(candidate) Then Return True
            Try
                ' Ein Verweis, dessen Ziel fehlt, belegt den Namen ebenso.
                Return New FileInfo(candidate).LinkTarget IsNot Nothing
            Catch ex As IOException
                Return False
            Catch ex As UnauthorizedAccessException
                Return False
            End Try
        End Function

        ''' <summary>Benennt eine Datei oder einen Ordner im selben Ordner um. Ist der Name belegt,
        ''' fliegt eine IOException, und nichts ist geschehen.
        '''
        ''' File.Move taugt dafuer nicht: ohne harte Links (FAT, viele Freigaben) kopiert es die Datei.
        ''' Directory.Move prueft unter Unix das Ziel und benennt danach um; was dazwischen dort
        ''' entsteht, waere ersetzt. Deshalb zuerst der Aufruf, der beides in einem tut. Kennt ihn das
        ''' Dateisystem nicht (NFS), bleibt Directory.Move mit seiner Pruefung.</summary>
        Friend Shared Sub RenameToFreeName(source As String, target As String)
            If TryRenameExclusive(source, target) Then Return
            If Exists(target) Then Throw NameTaken()
            Directory.Move(source, target)
            ' Sind beide Namen harte Links derselben Datei, tut rename() nichts und meldet Erfolg.
            If Exists(source) AndAlso Exists(target) Then Throw NameTaken()
        End Sub

        Private Shared Function NameTaken() As IOException
            Return New IOException(LocalizationService.T("Ein Element mit diesem Namen existiert bereits."))
        End Function

        Private Const ErrnoExists As Integer = 17
        Private Const CurrentFolderHandle As Integer = -100
        Private Const LinuxNoReplace As UInteger = 1UI
        Private Const MacExclusive As UInteger = 4UI

        Private Shared _exclusiveRenameMissing As Boolean

        <DllImport("libc", EntryPoint:="renameat2", SetLastError:=True)>
        Private Shared Function LinuxRename(oldFolder As Integer, <MarshalAs(UnmanagedType.LPUTF8Str)> oldPath As String,
                                            newFolder As Integer, <MarshalAs(UnmanagedType.LPUTF8Str)> newPath As String,
                                            flags As UInteger) As Integer
        End Function

        <DllImport("libc", EntryPoint:="renamex_np", SetLastError:=True)>
        Private Shared Function MacRename(<MarshalAs(UnmanagedType.LPUTF8Str)> oldPath As String,
                                          <MarshalAs(UnmanagedType.LPUTF8Str)> newPath As String, flags As UInteger) As Integer
        End Function

        ''' <summary>True, wenn umbenannt. False, wenn es auf dem gewoehnlichen Weg versucht werden soll;
        ''' der nennt dann auch den Grund, wenn es daran nicht lag.</summary>
        Private Shared Function TryRenameExclusive(source As String, target As String) As Boolean
            If _exclusiveRenameMissing OrElse OperatingSystem.IsWindows() Then Return False
            Try
                Dim result = If(OperatingSystem.IsMacOS(),
                                MacRename(source, target, MacExclusive),
                                LinuxRename(CurrentFolderHandle, source, CurrentFolderHandle, target, LinuxNoReplace))
                If result = 0 Then Return True
                If Marshal.GetLastPInvokeError() = ErrnoExists Then Throw NameTaken()
                Return False
            Catch ex As Exception When TypeOf ex Is EntryPointNotFoundException OrElse TypeOf ex Is DllNotFoundException
                _exclusiveRenameMissing = True
                Return False
            End Try
        End Function

    End Class

End Namespace
