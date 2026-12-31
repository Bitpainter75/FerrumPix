Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Fuehrt zu Ende oder nimmt zurueck, was ein Verschieben oder Kopieren offen liess, das mitten in
    ''' einer Datei endete (<see cref="FileTransferJournal"/>). Beim Start im Hintergrund und ohne
    ''' Rueckfrage, danach jede Minute, solange etwas offen ist.
    '''
    ''' WOHIN: liegt die Quelle noch da oder steckt das Bild unter seinem Zwischennamen, geht alles zurueck.
    ''' Liegt es am Ziel, kommen Begleitdateien und Katalogzeilen nach.
    '''
    ''' NICHTS GEHT VERLOREN: geloescht wird nur, was dieser Vorgang selbst als Kopie anlegte, und eine
    ''' Quelle nur, wenn ihre Kopie Byte fuer Byte gleich ist. Ersetzt wird nie etwas
    ''' (<see cref="BatchRenameTransaction.RenameToFreeName"/>). Was fehlt und auf einem Laufwerk liegen
    ''' kann, das gerade nicht da ist, wartet.
    ''' </summary>
    Friend NotInheritable Class FileTransferRecovery

        Private Sub New()
        End Sub

        Private Shared ReadOnly RetryInterval As TimeSpan = TimeSpan.FromMinutes(1)
        Private Shared ReadOnly _gate As New Object()
        Private Shared _report As Action(Of String)
        Private Shared _retryTimer As Timer
        ''' <summary>Journale, deren Fehler in dieser Sitzung schon gemeldet ist.</summary>
        Private Shared ReadOnly _reported As New HashSet(Of String)(StringComparer.Ordinal)

        ''' <summary><paramref name="report"/> bekommt je Vorgang einen Text, auf einem Hintergrundfaden.</summary>
        Friend Shared Sub StartRecovery(report As Action(Of String))
            Volatile.Write(_report, report)
            Task.Run(AddressOf RecoverInBackground)
        End Sub

        Friend Shared Sub ScheduleRetry()
            Interlocked.Exchange(_retryTimer, New Timer(Sub(state) RecoverInBackground(), Nothing, RetryInterval, Timeout.InfiniteTimeSpan))?.Dispose()
        End Sub

        Private Shared Sub RecoverInBackground()
            Try
                SyncLock _gate
                    Dim messages As New List(Of String)()
                    Dim complete = True
                    ' Ist der gewaehlte Datenordner nicht erreichbar, liegt das Journal am Ort ab Werk.
                    For Each root In {AppFolders.DataRoot, AppFolders.DefaultDataRoot}.
                        Where(Function(r) Not String.IsNullOrEmpty(r)).Distinct(PathIdentity.Comparer)
                        If Not RecoverIn(root, messages) Then complete = False
                    Next
                    If Not complete Then ScheduleRetry()
                    Dim report = Volatile.Read(_report)
                    For Each message In messages
                        report?.Invoke(message)
                    Next
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("FileTransfer.Recover", ex)
            End Try
        End Sub

        ''' <summary>Die liegengebliebenen Vorgaenge eines Datenordners. False, wenn einer liegen bleiben
        ''' muss und spaeter noch einmal versucht wird.</summary>
        Friend Shared Function RecoverIn(dataRoot As String, messages As List(Of String)) As Boolean
            Dim complete = True
            For Each journal In FileTransferJournal.OpenAbandoned(dataRoot)
                Dim done = False
                Try
                    done = RecoverOne(journal, messages)
                Catch ex As Exception
                    DiagnosticLogService.LogException("FileTransfer.RecoverOne", ex)
                    If _reported.Add(journal.FilePath) Then Report(messages, UnfinishedText(journal.Data), {journal.Data.Source, journal.Data.Target})
                Finally
                    journal.Release(done)
                End Try
                If Not done Then complete = False
            Next
            Return complete
        End Function

        ''' <summary>True, wenn der Eintrag erledigt ist.</summary>
        Private Shared Function RecoverOne(journal As FileTransferJournal, messages As List(Of String)) As Boolean
            Dim data = journal.Data
            Using closingHold = GpuShutdownService.TryEnter()
                If closingHold Is Nothing Then Return False
                Using guard = If(data.IsMove, UserAccountService.GuardFolderMove(data.Source, data.Target), Nothing),
                      moving = If(data.IsMove, CatalogFileBatch.HoldMoving(data.Source), Nothing)
                    journal.MakeCurrent()
                    Try
                        Return If(data.IsMove, RecoverMove(journal, messages), RecoverCopy(journal))
                    Finally
                        XmpSidecarService.ForgetFolderListing(Path.GetDirectoryName(data.Source))
                        XmpSidecarService.ForgetFolderListing(Path.GetDirectoryName(data.Target))
                    End Try
                End Using
            End Using
        End Function

        ' ── Verschieben ──────────────────────────────────────────────────────────

        Private Shared Function RecoverMove(journal As FileTransferJournal, messages As List(Of String)) As Boolean
            Dim data = journal.Data
            Dim part = PartOf(journal)

            If Exists(data.Staging) Then
                ' Umbenannt, aber noch nicht am Ziel. Liegt an der Quelle inzwischen etwas anderes, wirft das.
                RestoreSetAside(journal)
                If Not Exists(data.Target) AndAlso
                   (data.MustFinish OrElse (Not Directory.Exists(Path.GetDirectoryName(data.Source)) AndAlso Not MayBeOffline(data.Source))) Then
                    BatchRenameTransaction.RenameToFreeName(data.Staging, data.Target)
                    Return FinishMove(journal, messages)
                End If
                BatchRenameTransaction.RenameToFreeName(data.Staging, data.Source)
                Report(messages, UndoneText(data), {data.Source})
                Return True
            End If

            If CaseOnlyRename.HasOldName(data.Source, data.Target) Then
                ' Ohne Teildatei hat nichts begonnen, ausser zwischen den zwei Schritten von File.Move, das auf
                ' manchen Laufwerken erst einen harten Link anlegt und dann den alten Namen entfernt.
                If part Is Nothing Then
                    If IsLinkOfSource(journal) Then
                        File.Delete(data.Source)
                        Return FinishMove(journal, messages)
                    End If
                    Return Not data.MustFinish OrElse RenameLate(journal, messages)
                End If
                If Exists(part) Then
                    DeleteOwnPart(part)
                    RestoreSetAside(journal)
                    Report(messages, UndoneText(data), {data.Source})
                    Return True
                End If
                If Not TargetMayBeOurs(journal) Then
                    RestoreSetAside(journal)
                    Return True
                End If
                If PathIdentity.IsSameFileOnDisk(data.Source, data.Target) OrElse Not SameContent(data.Source, data.Target) Then
                    ' War beiseitegelegt und liegt dort nicht mehr, ist es die alte Fassung: ein frueheres
                    ' Nachholen hat sie schon zurueckgebracht.
                    If Not SetAsideNotes(journal).Any() Then Report(messages, UnfinishedText(data), {data.Source, data.Target})
                    Return True
                End If
                StagedFileTransfer.RemoveSourceAfterCopy(data.Source, data.Target)
                Return FinishMove(journal, messages)
            End If

            If TargetMayBeOurs(journal) Then
                If journal.Has(FileTransferJournal.NoteKind.Arrived) OrElse Matches(data, ignoreTime:=part IsNot Nothing) Then Return FinishMove(journal, messages)
                Report(messages, UnfinishedText(data), {data.Target})
                Return True
            End If

            ' Weder Quelle noch Zwischenname noch ein neues Ziel.
            If MayBeOffline(data.Source) OrElse MayBeOffline(data.Target) Then Return False
            RestoreSetAside(journal)
            Return True
        End Function

        ''' <summary>Das Bild liegt am Ziel: Begleitdateien, Katalog und zuletzt die alte Fassung. Jeder
        ''' Schritt darf nach einem weiteren Abbruch noch einmal laufen.</summary>
        Private Shared Function FinishMove(journal As FileTransferJournal, messages As List(Of String)) As Boolean
            Dim data = journal.Data
            If Not journal.Has(FileTransferJournal.NoteKind.Arrived) Then journal.Append(New FileTransferJournal.Note With {.Kind = FileTransferJournal.NoteKind.Arrived})
            ' Ohne den Katalog (ein anderer Rechner hat ihn) ginge der Umzug in einen leeren.
            If Not CatalogLock.HasCatalog Then Return False

            Dim left As New List(Of String)()
            If Not data.IsFolder AndAlso Not journal.Has(FileTransferJournal.NoteKind.CompanionsDone) Then
                If MayBeOffline(data.Source) Then Return False
                left.AddRange(SettleCarried(journal))
                left.AddRange(RawSidecarService.AccompanyMove(data.Source, data.Target))
                journal.NoteCompanionsDone()
            End If

            If Not journal.Has(FileTransferJournal.NoteKind.CatalogDone) Then
                Dim replaced = SetAsideNotes(journal).FirstOrDefault()
                Dim stale = If(replaced IsNot Nothing AndAlso Not replaced.SourceHasRows, {data.Target}, Array.Empty(Of String)())
                UserAccountService.MoveFolderRules(data.Source, data.Target)
                LibraryService.Instance.MoveCatalogEntriesOfBatch({(data.Source, data.Target, data.IsFolder)}, skipIfTargetHasRows:=False, clearAfterwards:=stale)
                LibraryService.Instance.MoveAttachmentsOfBatch(data.Source, data.Target, data.Target, data.IsFolder)
                journal.Append(New FileTransferJournal.Note With {.Kind = FileTransferJournal.NoteKind.CatalogDone})
            End If

            RemoveSetAside(journal)
            Report(messages, FinishedText(data), {data.Target})
            ' Zuletzt: jede davon bekommt ihr eigenes Journal.
            For Each partner In data.Following.Where(Function(f) CaseOnlyRename.HasOldName(f.Source, f.Target)).ToList()
                If CaseOnlyRename.IsTaken(partner.Source, partner.Target) Then
                    left.Add(partner.Source)
                    Continue For
                End If
                partner.MayStay = True
                left.AddRange(FileRename.Run({partner}, continuing:=True))
                If Not CaseOnlyRename.HasOldName(partner.Source, partner.Target) Then Report(messages, FinishedText(data), {partner.Target})
            Next
            If left.Count > 0 Then Report(messages, UnfinishedText(data), left.Distinct(StringComparer.Ordinal))
            Return True
        End Function

        ''' <summary>Eine Datei, die einer schon umbenannten folgt und selbst noch wartet. Ist ihr Name
        ''' vergeben, bleibt sie und wird genannt.</summary>
        Private Shared Function RenameLate(journal As FileTransferJournal, messages As List(Of String)) As Boolean
            Dim data = journal.Data
            If Not CatalogLock.HasCatalog Then Return False
            Try
                ViewModels.GalleryViewModel.ThrowIfTargetSidecarConflict(data.Source, data.Target, replaceConfirmed:=False)
                CaseOnlyRename.Rename(data.Source, data.Target)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("FileTransfer.RenameLate", ex)
                Report(messages, UnfinishedText(data), {data.Source})
                Return True
            End Try
            Return FinishMove(journal, messages)
        End Function

        ' ── Kopieren ─────────────────────────────────────────────────────────────

        ''' <summary>Raeumt die Teildatei weg. Liegt die Kopie schon am Ziel, kommen ihre Begleitdateien
        ''' nach. Gemeldet wird nichts: die Quelle war nie in Gefahr.</summary>
        Private Shared Function RecoverCopy(journal As FileTransferJournal) As Boolean
            Dim data = journal.Data
            Dim part = PartOf(journal)
            If part Is Nothing Then Return True
            If Not Exists(data.Source) Then
                If MayBeOffline(data.Source) Then Return False
                ' Die Quelle gibt es nicht mehr: eine Teildatei kann dann das Einzige sein und bleibt.
                If Not Exists(data.Target) Then RestoreSetAside(journal)
                Return True
            End If
            If Exists(part) Then
                DeleteOwnPart(part)
                RestoreSetAside(journal)
                Return True
            End If
            If Not TargetMayBeOurs(journal) Then
                If MayBeOffline(data.Target) Then Return False
                RestoreSetAside(journal)
                Return True
            End If
            If Not data.IsFolder AndAlso Not SameContent(data.Source, data.Target) Then Return True
            If Not data.IsFolder AndAlso Not journal.Has(FileTransferJournal.NoteKind.CompanionsDone) Then
                SettleCarried(journal)
                RawSidecarService.AccompanyCopy(data.Source, data.Target)
                journal.NoteCompanionsDone()
            End If
            If SetAsideNotes(journal).Any() Then
                If Not CatalogLock.HasCatalog Then Return False
                LibraryService.Instance.CopyCatalogEntries(data.Source, data.Target)
                RemoveSetAside(journal)
            End If
            Return True
        End Function

        ' ── Begleitdateien ───────────────────────────────────────────────────────

        ''' <summary>Klaert die Begleitdateien, die schon unterwegs waren. Liefert, was nicht gelang.</summary>
        Private Shared Function SettleCarried(journal As FileTransferJournal) As List(Of String)
            Dim failed As New List(Of String)()
            Dim data = journal.Data
            For Each entry In journal.Notes.Where(Function(n) n.Kind = FileTransferJournal.NoteKind.Carry).ToList()
                Try
                    If File.Exists(entry.Via) Then
                        If File.Exists(entry.From) Then
                            DeleteOwnPart(entry.Via)
                        Else
                            BatchRenameTransaction.RenameToFreeName(entry.Via, entry.To)
                        End If
                        Continue For
                    End If
                    If Not data.IsMove OrElse Not File.Exists(entry.From) OrElse Not File.Exists(entry.To) Then Continue For
                    ' Die Kopie steht am Ziel, die Quelle ist noch da. Was nur den Stamm des Bildes traegt,
                    ' kann auch einem Bild gehoeren, das dort bleibt.
                    Dim isStemFile = String.Equals(Path.GetFileNameWithoutExtension(entry.From), Path.GetFileNameWithoutExtension(data.Source), PathIdentity.Comparison)
                    If If(isStemFile, RawSidecarService.HasStemSibling(data.Source), Not entry.Moves) Then Continue For
                    If PathIdentity.IsSameFileOnDisk(entry.From, entry.To) OrElse Not SameContent(entry.From, entry.To) Then Continue For
                    StagedFileTransfer.RemoveSourceAfterCopy(entry.From, entry.To)
                Catch ex As Exception
                    DiagnosticLogService.LogException("FileTransfer.Carried", ex)
                    failed.Add(If(File.Exists(entry.Via), entry.Via, entry.From))
                End Try
            Next
            Return failed
        End Function

        ' ── Das ersetzte Ziel ────────────────────────────────────────────────────

        Private Shared Function SetAsideNotes(journal As FileTransferJournal) As IEnumerable(Of FileTransferJournal.Note)
            Return journal.Notes.Where(Function(n) n.Kind = FileTransferJournal.NoteKind.SetAside)
        End Function

        ''' <summary>Die alte Fassung samt Begleitdateien zurueck an ihren Platz, das Bild zuletzt: solange es
        ''' beiseiteliegt, ist zu erkennen, dass noch etwas fehlt.</summary>
        Private Shared Sub RestoreSetAside(journal As FileTransferJournal)
            For Each entry In SetAsideNotes(journal).Reverse()
                If Exists(entry.To) Then BatchRenameTransaction.RenameToFreeName(entry.To, entry.From)
            Next
        End Sub

        ''' <summary>Die alte Fassung ist ersetzt und geht. Eine Datei, die auch einem anderen Bild des Stamms
        ''' gehoeren kann, kommt zurueck, falls ein solches jetzt danebenliegt.</summary>
        Private Shared Sub RemoveSetAside(journal As FileTransferJournal)
            For Each entry In SetAsideNotes(journal)
                If entry.IsStemFile AndAlso File.Exists(entry.To) AndAlso Not Exists(entry.From) AndAlso RawSidecarService.HasStemSibling(journal.Data.Target) Then
                    BatchRenameTransaction.RenameToFreeName(entry.To, entry.From)
                ElseIf File.Exists(entry.To) Then
                    File.Delete(entry.To)
                ElseIf Directory.Exists(entry.To) Then
                    Directory.Delete(entry.To, recursive:=True)
                End If
            Next
        End Sub

        ' ── Fragen ───────────────────────────────────────────────────────────────

        Private Shared Function Exists(candidate As String) As Boolean
            Return File.Exists(candidate) OrElse Directory.Exists(candidate)
        End Function

        Private Shared Function PartOf(journal As FileTransferJournal) As String
            Return journal.Notes.LastOrDefault(Function(n) n.Kind = FileTransferJournal.NoteKind.Part)?.Via
        End Function

        ''' <summary>Kann das, was am Ziel liegt, von diesem Vorgang stammen? Lag dort vorher etwas und wurde es
        ''' nicht beiseitegelegt, ist es noch das alte.</summary>
        Private Shared Function TargetMayBeOurs(journal As FileTransferJournal) As Boolean
            Return Exists(journal.Data.Target) AndAlso (Not journal.Data.TargetExisted OrElse SetAsideNotes(journal).Any())
        End Function

        ''' <summary>Fuehren beide Namen als harte Links zu derselben Datei? Beide muessen in der Liste des
        ''' Ordners stehen: unterscheidet das Laufwerk Gross und Klein nicht, fuehrt auch EIN Eintrag unter
        ''' beiden Namen zu ihr, und mit ihm ginge die Datei. Ein Verweis zaehlt nicht: ohne die Quelle
        ''' fuehrte er ins Leere.</summary>
        Private Shared Function IsLinkOfSource(journal As FileTransferJournal) As Boolean
            Dim data = journal.Data
            Return Not data.IsFolder AndAlso IsRename(data) AndAlso TargetMayBeOurs(journal) AndAlso
                   New FileInfo(data.Source).LinkTarget Is Nothing AndAlso New FileInfo(data.Target).LinkTarget Is Nothing AndAlso
                   CaseOnlyRename.IsListedAs(data.Source) AndAlso CaseOnlyRename.IsListedAs(data.Target) AndAlso
                   PathIdentity.IsSameFileOnDisk(data.Source, data.Target)
        End Function

        ''' <summary>Passt das Ziel zu dem, was sich das Journal von der Quelle gemerkt hat? Bei einem Ordner
        ''' genuegt, dass es einer ist: seine Zeit aendert jede neue Datei darin.</summary>
        Private Shared Function Matches(data As FileTransferJournal.Header, ignoreTime As Boolean) As Boolean
            If data.IsFolder Then Return Directory.Exists(data.Target)
            Dim info As New FileInfo(data.Target)
            If Not info.Exists OrElse info.Length <> data.Length Then Return False
            Return ignoreTime OrElse Math.Abs(info.LastWriteTimeUtc.Ticks - data.WriteTicks) <= TimeSpan.TicksPerSecond * 2
        End Function

        ''' <summary>Fehlt die Datei nur, weil ihr Laufwerk gerade nicht da ist? Ein leerer Ordner zaehlt nicht
        ''' als Zweifel: genau so sieht er nach dem Verschieben seiner letzten Datei aus.</summary>
        Private Shared Function MayBeOffline(filePath As String) As Boolean
            Return VolumePresence.Snapshot().UnprovenRootOf(filePath, LibraryService.Instance.SeenMounts(), askForEmptyFolder:=False).Length > 0
        End Function

        ''' <summary>Loescht eine Teildatei oder einen Teilordner. Der Name muss dem Schema folgen, was auch
        ''' immer im Journal steht.</summary>
        Private Shared Sub DeleteOwnPart(part As String)
            Dim createdAt As DateTimeOffset
            If Not StagedFileTransfer.TryParsePartName(Path.GetFileName(part), createdAt) Then Throw New IOException("keine Teildatei: " & part)
            If Directory.Exists(part) Then Directory.Delete(part, recursive:=True) Else File.Delete(part)
        End Sub

        Private Shared Function SameContent(first As String, second As String) As Boolean
            Using a As New FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read, 1),
                  b As New FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read, 1)
                If a.Length <> b.Length Then Return False
                Dim left(1024 * 1024 - 1) As Byte, right(1024 * 1024 - 1) As Byte
                Do
                    Dim count = a.ReadAtLeast(left, left.Length, throwOnEndOfStream:=False)
                    If b.ReadAtLeast(right, right.Length, throwOnEndOfStream:=False) <> count Then Return False
                    If count = 0 Then Return True
                    If Not left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)) Then Return False
                Loop
            End Using
        End Function

        ' ── Texte ────────────────────────────────────────────────────────────────

        ''' <summary>Im selben Ordner war es ein Umbenennen.</summary>
        Private Shared Function IsRename(data As FileTransferJournal.Header) As Boolean
            Return String.Equals(Path.GetDirectoryName(data.Source), Path.GetDirectoryName(data.Target), StringComparison.Ordinal)
        End Function

        Private Shared Function FinishedText(data As FileTransferJournal.Header) As String
            Return If(IsRename(data), LocalizationService.T("Ein unterbrochenes Umbenennen wurde abgeschlossen: {0}"),
                                      LocalizationService.T("Ein unterbrochenes Verschieben wurde abgeschlossen: {0}"))
        End Function

        Private Shared Function UndoneText(data As FileTransferJournal.Header) As String
            Return If(IsRename(data), LocalizationService.T("Ein unterbrochenes Umbenennen wurde zurückgenommen: {0}"),
                                      LocalizationService.T("Ein unterbrochenes Verschieben wurde zurückgenommen: {0}"))
        End Function

        Private Shared Function UnfinishedText(data As FileTransferJournal.Header) As String
            Return If(IsRename(data), LocalizationService.T("Ein unterbrochenes Umbenennen ließ sich nicht abschließen. Bitte diese Dateien prüfen: {0}"),
                                      LocalizationService.T("Ein unterbrochenes Verschieben ließ sich nicht abschließen. Bitte diese Dateien prüfen: {0}"))
        End Function

        Private Shared Sub Report(messages As List(Of String), text As String, files As IEnumerable(Of String))
            Dim message = String.Format(text, String.Join(", ", files))
            ' Die Dateien einer Gruppe koennen in zwei Journalen stehen.
            If messages.Contains(message) Then Return
            DiagnosticLogService.LogAlways("FileTransfer.Recover", message)
            messages.Add(message)
        End Sub

    End Class

End Namespace
