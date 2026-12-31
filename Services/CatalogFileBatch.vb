Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Eine Angabe an vielen Bildern: der Katalog steht sofort, die Begleitdateien (.fpxmp und
    ''' XMP-Beistelldatei) schreibt ein Hintergrundfaden der Reihe nach, und der Oberflaechenfaden bleibt frei.
    '''
    ''' WER SAMMELT: nur ein Aufrufer mit <see cref="Collect"/>, auf seinem Faden. Bis
    ''' <see cref="InlineLimit"/> Dateien schreibt schon sein Ende, wie ohne ihn.
    '''
    ''' KEIN GEDAECHTNIS: was aussteht, lebt nur bis zum Ende des Laufs. Deshalb wartet das Beenden ohne
    ''' Grenze (<see cref="PendingFileWriters.FlushOnExit"/>), und wer eine Datei anfasst, ruft vorher
    ''' <see cref="Settle"/>: beim Einlesen gewinnt die .fpxmp ueber den Katalog, ein Stand von vor der
    ''' Angabe naehme sie wieder weg.
    '''
    ''' KEIN SPALT ZWISCHEN KATALOG UND DATEI: wer eine Angabe setzt oder einliest, nimmt sich die Datei
    ''' vorher (<see cref="Reserve"/>). Sonst laese ein Einlesen genau dazwischen den alten Stand der Datei
    ''' und truege ihn ueber die Angabe in den Katalog ein.
    '''
    ''' WER EINE DATEI VERSCHIEBT, haelt ihren Pfad an (<see cref="HoldMoving"/>), bis Begleitdateien und
    ''' Katalogzeilen am neuen sind: eine Angabe aus der Zwischenzeit wird dort geschrieben statt am alten.
    '''
    ''' SPERREN: hier wird nur gewartet, wenn der Rufer keine Sperre haelt, die das Schreiben braucht
    ''' (<see cref="MayWait"/>).
    ''' </summary>
    Friend NotInheritable Class CatalogFileBatch

        ''' <summary>So viele Dateien schreibt der Aufrufer selbst.</summary>
        Friend Const InlineLimit As Integer = 25

        ''' <summary>Was an einer Datei aussteht, in der Reihenfolge der Eingaben. Die Varianten einer Datei
        ''' teilen sich ihre .fpxmp und stehen deshalb zusammen.</summary>
        Private NotInheritable Class Entry
            Public FilePath As String
            Public ReadOnly Writes As New List(Of (VariantId As String, Write As Action(Of String)))()
        End Class

        ''' <summary>Der Rahmen eines Aufrufers. Ein innerer gehoert zum aeusseren.</summary>
        Private NotInheritable Class Scope
            Implements IDisposable

            Public Depth As Integer = 1
            Public ReadOnly Entries As New List(Of Entry)()
            Public ReadOnly Reservations As New List(Of Reservation)()
            Private ReadOnly _byPath As New Dictionary(Of String, Entry)(PathIdentity.Comparer)

            Public Sub Add(itemPath As String, write As Action(Of String))
                Dim variantId As String = Nothing
                Dim filePath = VariantKey.Split(itemPath, variantId)
                Dim entry As Entry = Nothing
                If Not _byPath.TryGetValue(filePath, entry) Then
                    entry = New Entry With {.FilePath = filePath}
                    _byPath(filePath) = entry
                    Entries.Add(entry)
                End If
                entry.Writes.Add((variantId, write))
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Depth -= 1
                If Depth > 0 Then Return
                _scope = Nothing
                Try
                    If Entries.Count > InlineLimit OrElse (Entries.Count > 0 AndAlso (IsRunning OrElse AnyMoving(Entries))) Then
                        Start(Entries)
                    Else
                        For Each entry In Entries
                            Execute(entry)
                        Next
                    End If
                Finally
                    For Each held In Reservations
                        held.Release()
                    Next
                End Try
            End Sub
        End Class

        ''' <summary>Dateien, die ein Faden fuer Katalog UND Begleitdatei haelt. In einem Rahmen
        ''' (<see cref="Collect"/>) bis zu dessen Ende.</summary>
        Private NotInheritable Class Reservation
            Implements IDisposable

            Public ReadOnly Paths As New List(Of String)()

            Public Sub Dispose() Implements IDisposable.Dispose
                If _scope IsNot Nothing Then _scope.Reservations.Add(Me) Else Release()
            End Sub

            Public Sub Release()
                If Paths.Count = 0 Then Return
                SyncLock _gate
                    For Each path In Paths
                        Dim owner = _reserved(path)
                        If owner.Count > 1 Then _reserved(path) = (owner.ThreadId, owner.Count - 1) Else _reserved.Remove(path)
                    Next
                    Monitor.PulseAll(_gate)
                End SyncLock
                Paths.Clear()
            End Sub
        End Class

        <ThreadStatic>
        Private Shared _scope As Scope
        ''' <summary>Dieser Faden schreibt gerade: was er dabei liest, wartet nicht auf ihn selbst.</summary>
        <ThreadStatic>
        Private Shared _isWriting As Boolean

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _waiting As New LinkedList(Of Entry)()
        Private Shared ReadOnly _waitingByPath As New Dictionary(Of String, LinkedListNode(Of Entry))(PathIdentity.Comparer)
        Private Shared ReadOnly _inProgress As New HashSet(Of String)(PathIdentity.Comparer)
        ''' <summary>Gehaltene Dateien (<see cref="Reserve"/>), je mit ihrem Faden und wie oft er sie haelt.</summary>
        Private Shared ReadOnly _reserved As New Dictionary(Of String, (ThreadId As Integer, Count As Integer))(PathIdentity.Comparer)
        ''' <summary>Offene Dateien, wartend oder gerade geschrieben; 0 heisst: kein Lauf.</summary>
        Private Shared _open As Integer
        Private Shared _total As Integer
        Private Shared _holds As Integer
        ''' <summary>Dateien und Ordner, die gerade umziehen (<see cref="HoldMoving"/>).</summary>
        Private Shared ReadOnly _moving As New List(Of String)()
        Private Shared _workerRunning As Boolean
        Private Shared _idle As TaskCompletionSource(Of Boolean)

        ''' <summary>Fertige und alle Dateien des Laufs, nach jeder Datei, vom schreibenden Faden. Am Ende
        ''' sind beide 0.</summary>
        Friend Shared Event ProgressChanged As Action(Of Integer, Integer)

        Private Sub New()
        End Sub

        Friend Shared ReadOnly Property IsRunning As Boolean
            Get
                Return Volatile.Read(_open) > 0
            End Get
        End Property

        Friend Shared ReadOnly Property Progress As (Done As Integer, Total As Integer)
            Get
                SyncLock _gate
                    Return (_total - _open, _total)
                End SyncLock
            End Get
        End Property

        ''' <summary>Sammelt bis zum Ende des Using, was <see cref="Write"/> auf diesem Faden schreiben soll.</summary>
        ''' <param name="itemPaths">Alle Bilder, wenn im Rahmen mehrere Angaben nacheinander gesetzt werden
        ''' (<see cref="Reserve"/>).</param>
        Friend Shared Function Collect(Optional itemPaths As IEnumerable(Of String) = Nothing) As IDisposable
            Dim reserved = If(itemPaths Is Nothing, Nothing, Reserve(itemPaths))
            If _scope Is Nothing Then
                _scope = New Scope()
            Else
                _scope.Depth += 1
            End If
            reserved?.Dispose()
            Return _scope
        End Function

        ''' <summary>Schreibt die Begleitdateien eines Bildes: gleich, oder am Ende des Rahmens.</summary>
        ''' <param name="write">Bekommt den Schluessel, unter dem das Bild dann liegt. Den Stand liest es
        ''' erst beim Schreiben aus dem Katalog.</param>
        Friend Shared Sub Write(itemPath As String, write As Action(Of String))
            If String.IsNullOrWhiteSpace(itemPath) Then
                write(itemPath)
            ElseIf _scope IsNot Nothing Then
                _scope.Add(itemPath, write)
            Else
                Dim variantId As String = Nothing
                Dim entry As New Entry With {.FilePath = VariantKey.Split(itemPath, variantId)}
                If AnyMoving({entry}) Then
                    entry.Writes.Add((variantId, write))
                    Start({entry})
                Else
                    write(itemPath)
                End If
            End If
        End Sub

        Private Shared Function AnyMoving(entries As IEnumerable(Of Entry)) As Boolean
            SyncLock _gate
                Return _moving.Count > 0 AndAlso entries.Any(Function(e) IsMoving(e.FilePath))
            End SyncLock
        End Function

        ''' <summary>Nur unter der Sperre.</summary>
        Private Shared Function IsMoving(filePath As String) As Boolean
            Return _moving.Any(Function(p) PathIdentity.IsAncestorOrSelf(p, filePath))
        End Function

        Private Shared Sub Start(entries As IEnumerable(Of Entry))
            SyncLock _gate
                For Each entry In entries
                    Dim known As LinkedListNode(Of Entry) = Nothing
                    If _waitingByPath.TryGetValue(entry.FilePath, known) Then
                        known.Value.Writes.AddRange(entry.Writes)
                        Continue For
                    End If
                    _waitingByPath(entry.FilePath) = _waiting.AddLast(entry)
                    _open += 1
                    _total += 1
                Next
                If _idle Is Nothing Then _idle = New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
                If _workerRunning Then Return
                _workerRunning = True
            End SyncLock
            Dim worker As New Thread(AddressOf Run) With {.IsBackground = True, .Name = "Catalog.FileBatch"}
            worker.Start()
        End Sub

        Private Shared Sub Run()
            Do
                Dim entry As Entry
                SyncLock _gate
                    While _holds > 0 AndAlso _waiting.Count > 0
                        Monitor.Wait(_gate)
                    End While
                    ' Eine Datei, die gerade ein anderer Faden schreibt oder die umzieht, kommt danach.
                    Dim node = _waiting.First
                    While node IsNot Nothing AndAlso (_inProgress.Contains(node.Value.FilePath) OrElse IsMoving(node.Value.FilePath))
                        node = node.Next
                    End While
                    If node Is Nothing Then
                        If _waiting.Count > 0 Then
                            Monitor.Wait(_gate)
                            Continue Do
                        End If
                        _workerRunning = False
                        Return
                    End If
                    entry = Take(node)
                End SyncLock
                Finish(entry)
            Loop
        End Sub

        ''' <summary>Nur unter der Sperre.</summary>
        Private Shared Function Take(node As LinkedListNode(Of Entry)) As Entry
            _waiting.Remove(node)
            _waitingByPath.Remove(node.Value.FilePath)
            _inProgress.Add(node.Value.FilePath)
            Return node.Value
        End Function

        Private Shared Sub Finish(entry As Entry)
            Try
                Execute(entry)
            Finally
                Dim done, total As Integer
                Dim idle As TaskCompletionSource(Of Boolean) = Nothing
                SyncLock _gate
                    _inProgress.Remove(entry.FilePath)
                    _open -= 1
                    If _open = 0 Then
                        _total = 0
                        idle = _idle
                        _idle = Nothing
                    End If
                    total = _total
                    done = total - _open
                    Monitor.PulseAll(_gate)
                End SyncLock
                PendingFileWriters.NoteFileDone()
                Try
                    RaiseEvent ProgressChanged(done, total)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Catalog.FileBatch.Progress", ex)
                End Try
                idle?.TrySetResult(True)
            End Try
        End Sub

        Private Shared Sub Execute(entry As Entry)
            Dim outer = _isWriting
            _isWriting = True
            Try
                For Each item In entry.Writes
                    Dim itemPath = VariantKey.Make(entry.FilePath, item.VariantId)
                    Try
                        item.Write(itemPath)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Catalog.FileBatch", ex)
                        LibraryService.Instance.ReportXmpSidecarNotWritten(itemPath)
                    End Try
                Next
            Finally
                _isWriting = outer
            End Try
        End Sub

        Private Shared Function MayWait() As Boolean
            Return Not _isWriting AndAlso Not RawSidecarService.HoldsWriteLock AndAlso Not ExifService.HoldsSidecarWriteLock AndAlso
                   Not Monitor.IsEntered(LibraryService.Instance.KeywordGate)
        End Function

        ''' <summary>Haelt Dateien, bis Katalog und Begleitdatei denselben Stand tragen oder das Schreiben
        ''' eingereiht ist; davor steht an ihnen nichts mehr aus (wie <see cref="Settle"/>).
        '''
        ''' KEINE VERKLEMMUNG: alle Pfade in fester Reihenfolge, und wer mehrmals nacheinander haelt (ein
        ''' Rahmen), nennt alle gleich bei <see cref="Collect"/>.</summary>
        Friend Shared Function Reserve(itemPath As String) As IDisposable
            Return Reserve({itemPath})
        End Function

        Friend Shared Function Reserve(itemPaths As IEnumerable(Of String)) As IDisposable
            Dim result As New Reservation()
            Dim threadId = Environment.CurrentManagedThreadId
            Dim mayWait = CatalogFileBatch.MayWait()
            Dim files = itemPaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Select(Function(p) VariantKey.FileOf(p)).
                Distinct(PathIdentity.Comparer).OrderBy(Function(p) p, PathIdentity.Comparer)
            For Each filePath In files.ToList()
                If mayWait Then Settle(filePath, result, threadId) Else TryReserve(filePath, result, threadId)
            Next
            Return result
        End Function

        ''' <summary>Nur unter der Sperre. Haelt ein anderer Faden die Datei, bleibt es dabei.</summary>
        Private Shared Sub TryReserve(filePath As String, reservation As Reservation, threadId As Integer)
            SyncLock _gate
                Dim owner As (ThreadId As Integer, Count As Integer) = Nothing
                If _reserved.TryGetValue(filePath, owner) AndAlso owner.ThreadId <> threadId Then Return
                _reserved(filePath) = (threadId, owner.Count + 1)
                reservation.Paths.Add(filePath)
            End SyncLock
        End Sub

        ''' <summary>Danach steht an dieser Datei nichts mehr aus: was wartet, schreibt der Rufer selbst, was
        ''' gerade geschrieben wird, wartet er ab. Ohne Lauf nur ein Vergleich.</summary>
        Friend Shared Sub Settle(itemPath As String)
            If Not IsAnythingHeld OrElse String.IsNullOrWhiteSpace(itemPath) OrElse Not MayWait() Then Return
            Settle(VariantKey.FileOf(itemPath), Nothing, Environment.CurrentManagedThreadId)
        End Sub

        Private Shared ReadOnly Property IsAnythingHeld As Boolean
            Get
                SyncLock _gate
                    Return _open > 0 OrElse _reserved.Count > 0
                End SyncLock
            End Get
        End Property

        ''' <param name="reservation">Uebernimmt die Datei, sobald sie frei ist; Nothing: nur abwarten.</param>
        Private Shared Sub Settle(filePath As String, reservation As Reservation, threadId As Integer)
            Do
                Dim entry As Entry
                SyncLock _gate
                    ' Zieht sie um, wartet niemand: was aussteht, wird am neuen Pfad geschrieben.
                    If IsMoving(filePath) Then
                        If reservation IsNot Nothing Then TryReserve(filePath, reservation, threadId)
                        Return
                    End If
                    Dim owner As (ThreadId As Integer, Count As Integer) = Nothing
                    While _inProgress.Contains(filePath) OrElse
                          (_reserved.TryGetValue(filePath, owner) AndAlso owner.ThreadId <> threadId)
                        Monitor.Wait(_gate)
                    End While
                    Dim node As LinkedListNode(Of Entry) = Nothing
                    If Not _waitingByPath.TryGetValue(filePath, node) Then
                        If reservation IsNot Nothing Then TryReserve(filePath, reservation, threadId)
                        Return
                    End If
                    entry = Take(node)
                End SyncLock
                Finish(entry)
            Loop
        End Sub

        Friend Shared Sub Settle(itemPaths As IEnumerable(Of String))
            If Not IsAnythingHeld Then Return
            For Each itemPath In itemPaths
                Settle(itemPath)
            Next
        End Sub

        ''' <summary>Wie <see cref="Settle"/>, fuer eine Datei oder alles unter einem Ordner.</summary>
        Friend Shared Sub SettleUnder(path As String)
            If Not IsAnythingHeld OrElse String.IsNullOrWhiteSpace(path) Then Return
            Dim affected As List(Of String)
            SyncLock _gate
                affected = _waitingByPath.Keys.Concat(_inProgress).Concat(_reserved.Keys).Where(Function(p) PathIdentity.IsAncestorOrSelf(path, p)).ToList()
            End SyncLock
            Settle(affected)
        End Sub

        ''' <summary>Fuer den Umzug einer Datei oder eines Ordners, vom ersten Umbenennen bis hinter
        ''' <see cref="MovePath"/>: davor steht dort nichts mehr aus, und was bis zur Freigabe dazukommt,
        ''' wartet, statt mit altem Pfad zu schreiben. Ueber eine lange Kopie hinweg ausgesetzt
        ''' (<see cref="SuspendMoving"/>).</summary>
        Friend Shared Function HoldMoving(path As String) As IDisposable
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            BeginMoving(path)
            Return New Undo(Sub() EndMoving(path))
        End Function

        ''' <summary>Setzt <see cref="HoldMoving"/> bis zum Ende des Using aus: solange gehen Angaben noch an
        ''' die Quelle, danach steht dort wieder nichts aus. Ohne gehaltenen Umzug Nothing.</summary>
        Friend Shared Function SuspendMoving(path As String) As IDisposable
            SyncLock _gate
                If Not _moving.Contains(path) Then Return Nothing
            End SyncLock
            EndMoving(path)
            Return New Undo(Sub() BeginMoving(path))
        End Function

        Private Shared Sub BeginMoving(path As String)
            Dim threadId = Environment.CurrentManagedThreadId
            Do
                SettleUnder(path)
                SyncLock _gate
                    If MayWait() AndAlso
                       _waitingByPath.Keys.Concat(_inProgress).Concat(_reserved.Where(Function(r) r.Value.ThreadId <> threadId).Select(Function(r) r.Key)).
                           Any(Function(p) PathIdentity.IsAncestorOrSelf(path, p) AndAlso Not IsMoving(p)) Then Continue Do
                    _moving.Add(path)
                    Return
                End SyncLock
            Loop
        End Sub

        Private Shared Sub EndMoving(path As String)
            SyncLock _gate
                _moving.Remove(path)
                Monitor.PulseAll(_gate)
            End SyncLock
        End Sub

        Private NotInheritable Class Undo
            Implements IDisposable

            Private _action As Action

            Public Sub New(action As Action)
                _action = action
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Interlocked.Exchange(_action, Nothing)?.Invoke()
            End Sub
        End Class

        ''' <summary>Eine Datei oder ein Ordner liegt jetzt unter einem anderen Namen: Wartendes zieht mit.</summary>
        Friend Shared Sub MovePath(oldPath As String, newPath As String)
            If Not IsRunning OrElse String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) Then Return
            SyncLock _gate
                For Each node In _waitingByPath.Values.ToList()
                    Dim moved = ShareStore.MovedPath(node.Value.FilePath, oldPath, newPath)
                    If moved Is Nothing OrElse String.Equals(moved, node.Value.FilePath, StringComparison.Ordinal) Then Continue For
                    _waitingByPath.Remove(node.Value.FilePath)
                    node.Value.FilePath = moved
                    Dim known As LinkedListNode(Of Entry) = Nothing
                    If _waitingByPath.TryGetValue(moved, known) Then
                        known.Value.Writes.AddRange(node.Value.Writes)
                        _waiting.Remove(node)
                        _open -= 1
                        _total -= 1
                    Else
                        _waitingByPath(moved) = node
                    End If
                Next
            End SyncLock
        End Sub

        ''' <summary>Wartet ohne Grenze, bis alles geschrieben ist.</summary>
        Friend Shared Sub WaitIdle()
            If Not IsRunning OrElse Not MayWait() Then Return
            SyncLock _gate
                While _open > 0
                    Monitor.Wait(_gate)
                End While
            End SyncLock
        End Sub

        Friend Shared Function WhenIdle() As Task
            SyncLock _gate
                Return If(_idle Is Nothing, Task.CompletedTask, CType(_idle.Task, Task))
            End SyncLock
        End Function

        ''' <summary>Schreibt fertig, was aussteht, und haelt einen spaeteren Lauf an, bis das Ergebnis
        ''' freigegeben wird (Stapel-Umbenennen, <see cref="PendingFileQueue.Hold"/>).</summary>
        Friend Shared Function Hold() As IDisposable
            WaitIdle()
            SyncLock _gate
                _holds += 1
            End SyncLock
            Return New HeldBatch()
        End Function

        Private NotInheritable Class HeldBatch
            Implements IDisposable

            Private _released As Integer

            Public Sub Dispose() Implements IDisposable.Dispose
                If Interlocked.Exchange(_released, 1) <> 0 Then Return
                SyncLock _gate
                    _holds -= 1
                    Monitor.PulseAll(_gate)
                End SyncLock
            End Sub
        End Class

    End Class

End Namespace
