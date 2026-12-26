Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports System.Text
Imports System.Threading

Namespace Services

    ''' <summary>
    ''' Wo bei EINEM vollen Fokusstapel die Zeit bleibt, vom Klick bis zum gezeigten Ergebnis. Am Ende, auch nach
    ''' Abbruch oder Fehler, steht im Diagnoseprotokoll ein zusammenhaengender Block <c>[StapelZeiten]</c>.
    '''
    ''' <para>IM LAUF UND NEBENHER. Was auf dem Faden des Laufs geschieht, folgt aufeinander und ergibt mit dem Rest
    ''' ohne Messpunkt die Gesamtzeit. Was auf anderen Faeden laeuft (Vorauslesen mit Entrauschen, Mischen auf der
    ''' Karte), ueberlappt sich damit und steht getrennt; es darf nicht dazugezaehlt werden.</para>
    '''
    ''' <para>VERSCHACHTELT. Ein Messpunkt innerhalb eines anderen steht eingerueckt unter ihm und zaehlt nur dort.</para>
    '''
    ''' <para>Der Lauf reist als <see cref="AsyncLocal(Of T)"/> mit, auch auf die Faeden, die er selbst beginnt. So
    ''' brauchen die Rechenwege keinen eigenen Parameter, und ein Decode fuer eine Kachel nebenan zaehlt nicht mit.
    ''' Ohne eingeschaltetes Diagnoseprotokoll gibt es keinen Lauf, und jeder Messpunkt kehrt sofort zurueck. Die
    ''' Messpunkte aendern an der Rechnung nichts.</para>
    ''' </summary>
    Friend NotInheritable Class MergeRunTrace

        Private Shared ReadOnly _current As New AsyncLocal(Of MergeRunTrace)()

        ''' <summary>Rechnet dieser Faden gerade den Lauf selbst?</summary>
        <ThreadStatic> Private Shared _isFront As Boolean
        ''' <summary>Der Pfad der offenen Messpunkte auf diesem Faden.</summary>
        <ThreadStatic> Private Shared _path As String
        ''' <summary>Die Aufnahme, an der dieser Faden rechnet.</summary>
        <ThreadStatic> Private Shared _frame As String

        Private NotInheritable Class Total
            Public Count As Integer
            Public Sum As Double
            Public Largest As Double
        End Class

        Private NotInheritable Class FrameTimes
            Public Name As String
            Public FirstMs As Double
            Public ReadOnly Parts As New List(Of (Name As String, Front As Boolean, Ms As Double))()
        End Class

        Private ReadOnly _lock As New Object()
        Private ReadOnly _started As Long = Stopwatch.GetTimestamp()
        Private ReadOnly _front As New Dictionary(Of String, Total)(StringComparer.Ordinal)
        Private ReadOnly _beside As New Dictionary(Of String, Total)(StringComparer.Ordinal)
        Private ReadOnly _counts As New SortedDictionary(Of String, Integer)(StringComparer.Ordinal)
        Private ReadOnly _notes As New List(Of (Name As String, Text As String))()
        Private ReadOnly _frames As New List(Of FrameTimes)()
        Private ReadOnly _pauseAtStart As TimeSpan = GC.GetTotalPauseDuration()
        Private ReadOnly _fullCollectionsAtStart As Integer = GC.CollectionCount(2)
        Private ReadOnly _allocatedAtStart As Long = GC.GetTotalAllocatedBytes()
        Private _largestWorkingSet As Long
        Private _smallestAvailable As Long = Long.MaxValue
        Private _outcome As String = "gescheitert"
        Private _closed As Boolean

        Private Sub New()
            SampleMemory()
        End Sub

        ''' <summary>Der Lauf, zu dem dieser Faden gehoert, oder Nothing.</summary>
        Friend Shared ReadOnly Property Current As MergeRunTrace
            Get
                Dim trace = _current.Value
                Return If(trace Is Nothing OrElse Volatile.Read(trace._closed), Nothing, trace)
            End Get
        End Property

        ''' <summary>Beginnt die Messung eines Laufs; Nothing ohne Diagnoseprotokoll. Der Aufrufer schliesst sie mit
        ''' <see cref="Finish"/>.</summary>
        Friend Shared Function Begin(title As String) As MergeRunTrace
            If Not PerformanceTraceService.IsActive Then Return Nothing
            Dim trace As New MergeRunTrace()
            trace._notes.Add(("Lauf", title))
            _current.Value = trace
            Return trace
        End Function

        ''' <summary>Ein offener Messpunkt; endet mit Dispose auf demselben Faden.</summary>
        Private NotInheritable Class OpenSection
            Implements IDisposable
            Friend Trace As MergeRunTrace
            Friend FullPath As String
            Friend Before As String
            Friend FrontBefore As Boolean
            Friend FrameBefore As String
            Friend Timed As Boolean
            Friend Since As Long

            Public Sub Dispose() Implements IDisposable.Dispose
                If Timed Then Trace.Add(FullPath, _isFront, _frame, Stopwatch.GetElapsedTime(Since).TotalMilliseconds)
                _path = Before
                _isFront = FrontBefore
                _frame = FrameBefore
            End Sub
        End Class

        ''' <summary>Misst, bis das Ergebnis freigegeben wird; Nothing ausserhalb eines Laufs (Using vertraegt das).
        ''' Mit <paramref name="shotPath"/> zaehlt alles darin auch zu dieser Aufnahme.</summary>
        Friend Shared Function Section(name As String, Optional shotPath As String = Nothing) As IDisposable
            Dim trace = Current
            If trace Is Nothing Then Return Nothing
            Dim before = _path
            Dim opened As New OpenSection With {
                .Trace = trace, .Before = before, .FrontBefore = _isFront, .FrameBefore = _frame, .Timed = True,
                .FullPath = If(String.IsNullOrEmpty(before), name, before & " > " & name), .Since = Stopwatch.GetTimestamp()}
            _path = opened.FullPath
            If shotPath IsNot Nothing Then _frame = IO.Path.GetFileName(shotPath)
            Return opened
        End Function

        ''' <summary>Bis zur Freigabe rechnet dieser Faden den Lauf selbst; ohne eigene Zeit.</summary>
        Friend Shared Function Front() As IDisposable
            Dim trace = Current
            If trace Is Nothing Then Return Nothing
            Dim opened As New OpenSection With {.Trace = trace, .Before = _path, .FrontBefore = _isFront, .FrameBefore = _frame}
            _isFront = True
            _path = Nothing
            Return opened
        End Function

        Private NotInheritable Class SuspendedRun
            Implements IDisposable
            Friend Trace As MergeRunTrace

            Public Sub Dispose() Implements IDisposable.Dispose
                _current.Value = Trace
            End Sub
        End Class

        ''' <summary>Bis zur Freigabe zaehlt nichts darin einzeln, auch nicht auf Faeden, die dort beginnen: fuer die
        ''' Selbstpruefung der Karte, die selbst eine kleine Reihe stapelt. Ein umschliessender Messpunkt misst sie mit.</summary>
        Friend Shared Function Suspend() As IDisposable
            Dim trace = Current
            If trace Is Nothing Then Return Nothing
            _current.Value = Nothing
            Return New SuspendedRun With {.Trace = trace}
        End Function

        Friend Shared ReadOnly Property IsFrontThread As Boolean
            Get
                Return _isFront
            End Get
        End Property

        ''' <summary>Ab jetzt rechnet dieser Faden an der Aufnahme <paramref name="shotPath"/>.</summary>
        Friend Shared Sub SetFrame(shotPath As String)
            Dim trace = Current
            If trace Is Nothing Then Return
            _frame = IO.Path.GetFileName(If(shotPath, ""))
            trace.SampleMemory()
        End Sub

        ''' <summary>Eine schon gemessene Dauer, unter dem offenen Messpunkt dieses Fadens.</summary>
        Friend Shared Sub Record(name As String, milliseconds As Double)
            Dim trace = Current
            If trace Is Nothing Then Return
            trace.Add(If(String.IsNullOrEmpty(_path), name, _path & " > " & name), _isFront, _frame, milliseconds)
        End Sub

        ''' <summary>Eine Wartezeit des Laufs, die in einer asynchronen Methode gemessen ist.</summary>
        Friend Sub AddFront(name As String, since As Long)
            Add(name, True, Nothing, Stopwatch.GetElapsedTime(since).TotalMilliseconds)
        End Sub

        ''' <summary>Eine Dauer neben dem Lauf, von einem Faden, der ihn nicht mittraegt (Anzeige).</summary>
        Friend Sub AddBeside(name As String, since As Long)
            Add(name, False, Nothing, Stopwatch.GetElapsedTime(since).TotalMilliseconds)
        End Sub

        Friend Shared Sub Count(name As String)
            Dim trace = Current
            If trace Is Nothing Then Return
            SyncLock trace._lock
                Dim value As Integer
                trace._counts.TryGetValue(name, value)
                trace._counts(name) = value + 1
            End SyncLock
        End Sub

        ''' <summary>Eine Angabe zum Lauf; dieselbe noch einmal ersetzt die erste.</summary>
        Friend Shared Sub Note(name As String, text As String)
            Current?.SetNote(name, text)
        End Sub

        Friend Sub SetNote(name As String, text As String)
            SyncLock _lock
                _notes.RemoveAll(Function(n) n.Name = name)
                _notes.Add((name, text))
            End SyncLock
        End Sub

        Friend Sub SetOutcome(text As String)
            _outcome = text
        End Sub

        Private Sub SampleMemory()
            Dim used = Environment.WorkingSet, available = AvailableMemoryService.AvailableBytes()
            SyncLock _lock
                _largestWorkingSet = Math.Max(_largestWorkingSet, used)
                If available > 0 Then _smallestAvailable = Math.Min(_smallestAvailable, available)
            End SyncLock
        End Sub

        Private Sub Add(name As String, front As Boolean, frame As String, milliseconds As Double)
            ' Ein Blick auf den Speicher nach jedem laengeren Schritt, nicht nach jedem kurzen.
            If milliseconds >= 100.0 Then SampleMemory()
            SyncLock _lock
                If _closed Then Return
                Dim totals = If(front, _front, _beside)
                Dim entry As Total = Nothing
                If Not totals.TryGetValue(name, entry) Then
                    entry = New Total()
                    totals(name) = entry
                End If
                entry.Count += 1
                entry.Sum += milliseconds
                entry.Largest = Math.Max(entry.Largest, milliseconds)
                If String.IsNullOrEmpty(frame) Then Return
                Dim times = _frames.FirstOrDefault(Function(f) f.Name = frame)
                If times Is Nothing Then
                    times = New FrameTimes With {.Name = frame, .FirstMs = Stopwatch.GetElapsedTime(_started).TotalMilliseconds - milliseconds}
                    _frames.Add(times)
                End If
                times.Parts.Add((name.Substring(name.LastIndexOf(">"c) + 1).Trim(), front, milliseconds))
            End SyncLock
        End Sub

        ''' <summary>Schliesst die Messung und schreibt den Block.</summary>
        Friend Sub Finish()
            SampleMemory()
            Dim text As String
            SyncLock _lock
                If _closed Then Return
                text = BlockText()
                Volatile.Write(_closed, True)
            End SyncLock
            If _current.Value Is Me Then _current.Value = Nothing
            DiagnosticLogService.LogAlways("StapelZeiten", text)
        End Sub

        Private Shared Function Seconds(milliseconds As Double) As String
            Return (milliseconds / 1000.0).ToString("0.00", CultureInfo.InvariantCulture)
        End Function

        Private Function BlockText() As String
            Const MiB As Double = 1048576.0
            Dim whole = Stopwatch.GetElapsedTime(_started).TotalMilliseconds
            Dim text As New StringBuilder()
            text.Append($"{_outcome} nach {Seconds(whole)} s ab dem Klick")
            For Each entry In _notes
                text.AppendLine().Append($"  {entry.Name}: {entry.Text}")
            Next
            text.AppendLine().Append($"  Speicher (Stichproben nach jedem laengeren Schritt): Prozess hoechstens {_largestWorkingSet / MiB:0} MiB")
            If _smallestAvailable <> Long.MaxValue Then text.Append($", frei mindestens {_smallestAvailable / MiB:0} MiB")
            text.Append($"; Bereinigung: {GC.CollectionCount(2) - _fullCollectionsAtStart} volle, alle Faeden standen {Seconds((GC.GetTotalPauseDuration() - _pauseAtStart).TotalMilliseconds)} s; angefordert {(GC.GetTotalAllocatedBytes() - _allocatedAtStart) / MiB / 1024.0:0.0} GiB")
            If _counts.Count > 0 Then text.AppendLine().Append("  Gezaehlt: " & String.Join(", ", _counts.Select(Function(c) $"{c.Key} {c.Value}x")))
            text.AppendLine().Append("  IM LAUF, nacheinander (Summe s | Anzahl | Mittel s | groesste s)")
            AppendTotals(text, _front)
            Dim known = _front.Where(Function(e) Not e.Key.Contains(">"c)).Sum(Function(e) e.Value.Sum)
            text.AppendLine().Append($"    ohne Messpunkt: {Seconds(whole - known)}")
            If _beside.Count > 0 Then
                text.AppendLine().Append("  NEBENHER, ueberlappt sich mit dem Lauf und untereinander, nicht dazuzaehlen")
                AppendTotals(text, _beside)
            End If
            If _frames.Count > 0 Then text.AppendLine().Append("  JE AUFNAHME (Beginn s ab Klick; * nebenher)")
            For Each frame In _frames
                Dim parts = frame.Parts.GroupBy(Function(p) (p.Name, p.Front)).Select(Function(g) (g.Key.Name, g.Key.Front, Ms:=g.Sum(Function(p) p.Ms))).
                    Where(Function(p) p.Ms >= 100.0).Select(Function(p) $"{p.Name}{If(p.Front, "", "*")} {Seconds(p.Ms)}")
                text.AppendLine().Append($"    {Seconds(frame.FirstMs)} {frame.Name}: {String.Join(", ", parts)}")
            Next
            Return text.ToString()
        End Function

        Private Shared Sub AppendTotals(text As StringBuilder, totals As Dictionary(Of String, Total))
            AppendLevel(text, totals, "", 0)
        End Sub

        Private Shared Sub AppendLevel(text As StringBuilder, totals As Dictionary(Of String, Total), parent As String, depth As Integer)
            Dim children = totals.Where(Function(e) e.Key.StartsWith(parent, StringComparison.Ordinal) AndAlso Not e.Key.Substring(parent.Length).Contains(">"c)).
                OrderByDescending(Function(e) e.Value.Sum)
            For Each entry In children
                Dim t = entry.Value
                text.AppendLine().Append($"    {New String(" "c, depth * 2)}{entry.Key.Substring(parent.Length)}: {Seconds(t.Sum)} | {t.Count} | {Seconds(t.Sum / t.Count)} | {Seconds(t.Largest)}")
                AppendLevel(text, totals, entry.Key & " > ", depth + 1)
            Next
        End Sub

    End Class

End Namespace
