Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Die Warteschlange der Schreiber, die Katalogangaben in die Bilddatei nachziehen
    ''' (<see cref="KeywordFileWriter"/> und <see cref="CatalogMarkFileWriter"/>): je Datei ein
    ''' Eintrag, abgearbeitet nacheinander auf einem Hintergrundfaden.
    '''
    ''' DIE DATEI KANN ZWISCHEN EINREIHEN UND SCHREIBEN UMZIEHEN. Umbenannt wird zuerst auf der
    ''' Platte, danach zieht der Katalog nach (LibraryService.MoveEverythingForPath), und das ruft
    ''' <see cref="MovePath"/>. In der Luecke dazwischen fehlt die Datei unter ihrem alten Namen. Ein
    ''' solcher Eintrag wird deshalb nicht verworfen, sondern beiseitegelegt und mit dem Umzug unter
    ''' dem neuen Namen wieder eingereiht. Dasselbe gilt fuer die Datei, die gerade geschrieben wird:
    ''' das Schreiben ersetzt nur eine vorhandene Datei (ImageProcessor.ReplaceFileAtomic) und legt
    ''' unter dem alten Namen nichts an.
    ''' </summary>
    Friend NotInheritable Class PendingFileQueue

        ''' <summary>So lange wartet ein beiseitegelegter Eintrag auf den Umzug seiner Datei. Kommt
        ''' keiner, ist sie geloescht.</summary>
        Private Const ParkedLifetimeMs As Long = 10 * 60 * 1000

        Private ReadOnly _gate As New Object()
        Private ReadOnly _pending As New List(Of String)()
        Private ReadOnly _pendingSet As New HashSet(Of String)(StringComparer.Ordinal)
        Private ReadOnly _parked As New Dictionary(Of String, Long)(StringComparer.Ordinal)
        Private ReadOnly _write As Action(Of String)
        Private ReadOnly _logName As String
        Private _running As Boolean
        Private _current As String
        Private _currentMovedTo As String
        Private _holds As Integer

        ''' <param name="write">Schreibt eine Datei; laeuft auf dem Hintergrundfaden und nur fuer eine
        ''' Datei, die gerade vorhanden ist. Eine Ausnahme wird protokolliert.</param>
        Public Sub New(logName As String, write As Action(Of String))
            _logName = logName
            _write = write
        End Sub

        Public Sub Add(path As String)
            SyncLock _gate
                _parked.Remove(path)
                Enqueue(path)
                StartIfNeeded()
            End SyncLock
        End Sub

        ''' <summary>Eine Datei oder ein Ordner liegt jetzt unter einem anderen Namen. Alle Eintraege
        ''' darunter ziehen mit.</summary>
        Public Sub MovePath(oldPath As String, newPath As String)
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) OrElse
               String.Equals(oldPath, newPath, StringComparison.Ordinal) Then Return
            SyncLock _gate
                If _current IsNot Nothing Then
                    ' War die Datei waehrend des Schreibens schon umgezogen, zaehlt ihr letzter Ort.
                    Dim moved = ShareStore.MovedPath(If(_currentMovedTo, _current), oldPath, newPath)
                    If moved IsNot Nothing Then _currentMovedTo = moved
                End If
                For Each waiting In _pending.ToList()
                    Dim moved = ShareStore.MovedPath(waiting, oldPath, newPath)
                    If moved Is Nothing Then Continue For
                    _pending.Remove(waiting)
                    _pendingSet.Remove(waiting)
                    Enqueue(moved)
                Next
                For Each waiting In _parked.Keys.ToList()
                    Dim moved = ShareStore.MovedPath(waiting, oldPath, newPath)
                    If moved Is Nothing Then Continue For
                    _parked.Remove(waiting)
                    Enqueue(moved)
                Next
                StartIfNeeded()
            End SyncLock
        End Sub

        ''' <summary>Haelt die Schlange an, bis das Ergebnis freigegeben wird, und wartet auf die
        ''' Datei, die gerade geschrieben wird. Fuer das Stapel-Umbenennen: tauschen zwei Bilder ihre
        ''' Namen, liegt unter dem alten Pfad kurz das ANDERE Bild, und ein Schreiben ersetzte es oder
        ''' gaebe ihm fremde Angaben. Was waehrenddessen dazukommt, wartet.</summary>
        Public Function Hold() As IDisposable
            SyncLock _gate
                _holds += 1
            End SyncLock
            Do
                SyncLock _gate
                    If _current Is Nothing Then Return New QueueHold(Me)
                End SyncLock
                Thread.Sleep(20)
            Loop
        End Function

        Private Sub ReleaseHold()
            SyncLock _gate
                _holds -= 1
                StartIfNeeded()
            End SyncLock
        End Sub

        Private NotInheritable Class QueueHold
            Implements IDisposable

            Private _queue As PendingFileQueue

            Friend Sub New(queue As PendingFileQueue)
                _queue = queue
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Interlocked.Exchange(_queue, Nothing)?.ReleaseHold()
            End Sub
        End Class

        ''' <summary>Wartet, bis die Schlange leer und die letzte Datei geschrieben ist, hoechstens
        ''' <paramref name="timeoutMs"/>. Beiseitegelegte Eintraege halten nicht auf.</summary>
        Public Function WaitIdle(timeoutMs As Integer) As Boolean
            Dim deadline = Environment.TickCount64 + timeoutMs
            Do
                SyncLock _gate
                    If Not _running AndAlso _pending.Count = 0 Then Return True
                End SyncLock
                If Environment.TickCount64 >= deadline Then Return False
                Thread.Sleep(20)
            Loop
        End Function

        ' Nur unter _gate.
        Private Sub Enqueue(path As String)
            If _pendingSet.Add(path) Then _pending.Add(path)
        End Sub

        ' Nur unter _gate.
        Private Sub StartIfNeeded()
            If _running OrElse _holds > 0 OrElse _pending.Count = 0 Then Return
            _running = True
            Dim ignored = Task.Run(AddressOf Run)
        End Sub

        Private Sub Run()
            While True
                Dim path As String
                SyncLock _gate
                    If _pending.Count = 0 OrElse _holds > 0 Then
                        _running = False
                        Return
                    End If
                    path = _pending(0)
                    _pending.RemoveAt(0)
                    _pendingSet.Remove(path)
                    _current = path
                    _currentMovedTo = Nothing
                End SyncLock

                Dim present = False
                Try
                    If IO.File.Exists(path) Then _write(path)
                    ' Danach noch einmal: verschwand sie waehrend des Schreibens, kam nichts an.
                    present = IO.File.Exists(path)
                Catch ex As Exception
                    DiagnosticLogService.LogException(_logName, ex)
                    present = IO.File.Exists(path)
                End Try

                SyncLock _gate
                    If _currentMovedTo IsNot Nothing Then
                        Enqueue(_currentMovedTo)
                    ElseIf Not present Then
                        Park(path)
                    End If
                    _current = Nothing
                    _currentMovedTo = Nothing
                End SyncLock
            End While
        End Sub

        ' Nur unter _gate.
        Private Sub Park(path As String)
            Dim now = Environment.TickCount64
            For Each expired In _parked.Where(Function(entry) now - entry.Value > ParkedLifetimeMs).Select(Function(entry) entry.Key).ToList()
                _parked.Remove(expired)
            Next
            _parked(path) = now
        End Sub

    End Class

End Namespace
