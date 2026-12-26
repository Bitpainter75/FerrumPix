Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Der Speicher der Karte hat fuer diesen Lauf nicht gereicht, sicher erkannt an der Meldung der
    ''' Laufzeit (<see cref="GpuMemoryBudget.IsMemoryMessage"/>). Ein eigener Typ, weil das ein Zustand des
    ''' Augenblicks ist: der Auftrag geht mit kleinerer Kachel oder auf dem Prozessor weiter, und das Modell
    ''' bleibt nicht bis zum Programmende von der Karte weg.</summary>
    Public NotInheritable Class GpuMemoryShortException
        Inherits Exception

        Public Sub New(message As String, Optional inner As Exception = Nothing)
            MyBase.New(message, inner)
        End Sub
    End Class

    ''' <summary>Reicht der freie Speicher der Karte fuer diesen Auftrag? Die eine Stelle dafuer: Bedarf und
    ''' Reserve gegen das, was gerade ueber alle Programme frei ist.
    '''
    ''' REIHENFOLGE, wenn es nicht reicht: zuerst eigene, gerade unbenutzte Sitzungen freigeben und neu fragen,
    ''' dann eine kleinere Kachel, zuletzt der Prozessor. Ist der freie Speicher unbekannt (kein Vulkan, kein
    ''' VK_EXT_memory_budget, zwei gleiche Karten, Grafik im Prozessor) oder der Bedarf eines Modells nicht
    ''' gemessen, entscheidet hier niemand: gerechnet wird mit der ersten Kachel auf der Karte.
    '''
    ''' GEFRAGT WIRD JE AUFTRAG, nicht je Kachel, und nie auf dem Anzeigefaden: die Abfrage legt eine
    ''' Vulkan-Instanz an. Hat ein Modell seine Kachel auf der Karte schon gerechnet, haelt die Laufzeit den
    ''' Speicher dafuer; dann wird gar nicht gefragt und nichts doppelt gezaehlt.
    '''
    ''' FREIGEBEN geht nur ganz: alle Sitzungen einer Karte teilen sich ein Geraet, und das gibt seinen Speicher
    ''' erst mit der letzten Sitzung her. Geschlossen wird nichts von Hand. Die Sitzungen verschwinden aus der
    ''' Liste, und die Speicherbereinigung raeumt die ab, auf die niemand mehr zeigt; eine benutzte bleibt heil.
    '''
    ''' BILDFLAECHEN NEBEN MODELLEN: das Mischen des Fokusstapels rechnet zugleich mit dem Netz des Entrauschens.
    ''' Es fragt hier an (<see cref="ClaimForImage"/>), und beide sehen, was dem anderen schon zugesagt ist.
    '''
    ''' NACH EINEM SPEICHERMANGEL scheitert auf dieser Karte jede Sitzung des Programms, auch eine neue, bis
    ''' alle weg sind. Bis dahin gilt die Karte hier als erschoepft und bekommt keine Auftraege.</summary>
    Friend NotInheritable Class GpuMemoryBudget

        Private Sub New()
        End Sub

        ''' <summary>So viel bleibt neben dem Bedarf frei, fuer Anzeige, Bildbearbeitung und Treiber. Auf kleinen
        ''' Karten hoechstens ein Achtel ihres Speichers.</summary>
        Friend Const ReserveMiB As Integer = 512

        ''' <summary>Nach einem Speichermangel muss fuer dieselbe Kachel so viel mehr frei sein als beim
        ''' gescheiterten Versuch.</summary>
        Friend Const RetryGainMiB As Integer = 256

        ''' <summary>So oft darf ein Modell je Programmlauf am Speicher scheitern, danach bleibt es auf dem
        ''' Prozessor: ein Stapel soll nicht bei jedem Bild erneut gegen die volle Karte laufen.</summary>
        Friend Const FailureLimit As Integer = 3

        ''' <summary>Die Kachel eines Modells, das nur eine Groesse kennt.</summary>
        Friend Const SingleSize As Integer = 1

        ''' <summary>Belegung auf der Karte in MiB beim Rechnen, je Modell und Kante des EINGANGS (das Bayer-Netz
        ''' bekommt halbe Aufloesung). Gemessen mit dem Messprogramm Kartenspeicher im Build-Repo, Spitze samt
        ''' Gewichten.</summary>
        Private Shared ReadOnly _needs As New Dictionary(Of String, (Edge As Integer, MiB As Integer)())(StringComparer.OrdinalIgnoreCase) From {
            {"treenet-v2.onnx", {(512, 1165), (256, 358)}},
            {"treenet-v1.onnx", {(512, 1165), (256, 358)}},
            {"nafnet-v1.onnx", {(512, 605), (256, 261)}},
            {"raw-denoise-bayer-v1.onnx", {(336, 450), (224, 250)}},
            {"raw-denoise-xtrans-v1.onnx", {(672, 470), (432, 270)}},
            {"lama-v1.onnx", {(1024, 2726), (512, 879)}},
            {"realesrgan-x4-v1.onnx", {(192, 1272)}},
            {"realesrgan-x2-v1.onnx", {(256, 563)}},
            {"realesrgan-fast-x4-v1.onnx", {(192, 434), (96, 98)}},
            {"realesrgan-fast-wdn-x4-v1.onnx", {(192, 434), (96, 98)}},
            {"realesrgan-anime-x4-v1.onnx", {(192, 1206)}},
            {"depth-anything-v2-small-v1.onnx", {(SingleSize, 615)}},
            {"arcface-r100-v1.onnx", {(SingleSize, 470)}},
            {"mobilesam-encoder-v1.onnx", {(SingleSize, 808)}}}

        ''' <summary>Fuer Pruefungen und Messungen, je Karte: der freie Speicher statt der Abfrage (0 heisst
        ''' unbekannt).</summary>
        Friend Shared ReadOnly FreeForChecks As New ConcurrentDictionary(Of String, Func(Of Integer))(StringComparer.Ordinal)

        ''' <summary>Fuer Pruefungen, je Karte: ersetzt das Freigeben der eigenen Sitzungen; die Karte gilt dann als
        ''' eine mit offenen Sitzungen.</summary>
        Friend Shared ReadOnly ReleaseForChecks As New ConcurrentDictionary(Of String, Func(Of Boolean))(StringComparer.Ordinal)

        ''' <summary>Ein laufender Auftrag auf einer Karte. Mit dem Freigeben endet er.</summary>
        Friend NotInheritable Class Job
            Implements IDisposable

            Friend FileName As String = ""
            Friend DeviceKey As String = ""
            ''' <summary>Die Kachel, die passt; 0 heisst Prozessor.</summary>
            Friend Edge As Integer
            ''' <summary>Was der Auftrag noch belegen wird; 0, sobald seine Kachel einmal gerechnet ist.</summary>
            Friend PendingMiB As Integer
            ''' <summary>Was bei der Zusage frei war; 0, wenn nicht gefragt wurde.</summary>
            Friend FreeWhenGrantedMiB As Integer

            Public Sub Dispose() Implements IDisposable.Dispose
                SyncLock _stateLock
                    _jobs.Remove(Me)
                End SyncLock
            End Sub
        End Class

        Private NotInheritable Class ShortState
            Public Edge As Integer
            Public FreeMiB As Integer
            Public Failures As Integer
        End Class

        ''' Entscheidung und Eintragen des Auftrags in einem Stueck, sonst bekaemen zwei Auftraege denselben
        ''' freien Speicher zugesagt. Reihenfolge: erst dieses, darunter _stateLock oder das der Modelle.
        Private Shared ReadOnly _decideLock As New Object()
        Private Shared ReadOnly _stateLock As New Object()
        Private Shared ReadOnly _jobs As New HashSet(Of Job)()
        ''' Zugesagter Speicher fuer Bildflaechen, die gleich angelegt werden, in MiB.
        Private Shared _claimedMiB As Integer
        ''' Laeufe, deren Modell zwischen zwei Auftraegen geladen bleiben soll (KeepSessions).
        Private Shared _keeping As Integer
        ''' Modell und Karte: die groesste Kachel, deren Speicher die Laufzeit schon haelt.
        Private Shared ReadOnly _held As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
        Private Shared ReadOnly _short As New Dictionary(Of String, ShortState)(StringComparer.OrdinalIgnoreCase)
        ''' Modell und Karte, fuer die zuletzt der Prozessor gewaehlt wurde.
        Private Shared ReadOnly _heldBack As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Private Shared ReadOnly _exhausted As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Private Shared _memoryErrors As Integer
        Private Shared _lastMemoryMessage As Long = -1000000

        Private Shared Function PairKey(fileName As String, deviceKey As String) As String
            Return fileName & "|" & deviceKey
        End Function

        ' ── Erkennen ─────────────────────────────────────────────────────────────────────────

        ''' <summary>Meldet diese Zeile der Laufzeit fehlenden Kartenspeicher? Die Ausnahme danach nennt ihn
        ''' nicht ("Invalid Buffer ... due to a previous error"); sicher steht er nur in deren Protokoll. Die 3
        ''' ist in WebGPU der Fehler OutOfMemory, unabhaengig davon, was darunter rechnet.</summary>
        Friend Shared Function IsMemoryMessage(message As String) As Boolean
            If String.IsNullOrEmpty(message) Then Return False
            Return message.Contains("WebGPU device error(3)", StringComparison.Ordinal) OrElse
                   message.Contains("VK_ERROR_OUT_OF_DEVICE_MEMORY", StringComparison.Ordinal)
        End Function

        ''' <summary>Jede Zeile aus dem Protokoll der Laufzeit kommt hier vorbei. Falsch, wenn sie nicht mehr
        ''' ausgegeben werden soll: ein einziger Speichermangel meldet sich hundertfach.</summary>
        Friend Shared Function NoteRuntimeMessage(message As String) As Boolean
            If Not IsMemoryMessage(message) Then Return True
            Interlocked.Increment(_memoryErrors)
            Dim now = Environment.TickCount64
            Return now - Interlocked.Exchange(_lastMemoryMessage, now) > 1000
        End Function

        ''' <summary>Wie viele solcher Meldungen es bisher gab. Vor einem Lauf gemerkt, danach
        ''' <see cref="RanShort"/>.</summary>
        Friend Shared ReadOnly Property MemoryErrors As Integer
            Get
                Return Volatile.Read(_memoryErrors)
            End Get
        End Property

        ''' <summary>Kam seit <paramref name="errorsBefore"/> eine Meldung ueber fehlenden Speicher, oder ist die
        ''' Karte schon erschoepft? Vermerkt sie dann als erschoepft.</summary>
        Friend Shared Function RanShort(deviceKey As String, errorsBefore As Integer) As Boolean
            SyncLock _stateLock
                If MemoryErrors <> errorsBefore Then _exhausted.Add(deviceKey)
                Return _exhausted.Contains(deviceKey)
            End SyncLock
        End Function

        ''' <summary>Soll die naechste Sitzung dieses Modells auf dem Prozessor stehen? Nach einer Entscheidung
        ''' dafuer und solange die Karte erschoepft ist. Beides vergeht mit dem naechsten Auftrag, fuer den der
        ''' Speicher reicht.</summary>
        Friend Shared Function IsHeldBack(fileName As String, deviceKey As String) As Boolean
            If String.IsNullOrEmpty(deviceKey) Then Return False
            SyncLock _stateLock
                Return _exhausted.Contains(deviceKey) OrElse _heldBack.Contains(PairKey(fileName, deviceKey))
            End SyncLock
        End Function

        ' ── Entscheiden ──────────────────────────────────────────────────────────────────────

        ''' <summary>Der gemessene Bedarf, 0 wenn unbekannt. Fuer eine Kante dazwischen gilt die naechstgroessere
        ''' gemessene.</summary>
        Friend Shared Function NeedMiB(fileName As String, edge As Integer) As Integer
            Dim entries As (Edge As Integer, MiB As Integer)() = Nothing
            If Not _needs.TryGetValue(If(fileName, ""), entries) Then Return 0
            Dim need = 0
            For Each entry In entries
                If entry.Edge >= edge Then need = entry.MiB
            Next
            Return need
        End Function

        Friend Shared Function ReserveFor(totalMiB As Integer) As Integer
            If totalMiB <= 0 Then Return ReserveMiB
            Return Math.Min(ReserveMiB, totalMiB \ 8)
        End Function

        Private Shared Function FreeMiB(deviceKey As String) As Integer
            Dim given As Func(Of Integer) = Nothing
            If FreeForChecks.TryGetValue(deviceKey, given) Then Return given()
            Return VulkanMemoryService.AvailableMiBFor(deviceKey)
        End Function

        ''' <summary>Sucht zu einem Auftrag die groesste Kachel, die auf die Karte passt, und traegt ihn ein. Der
        ''' Aufrufer gibt den Auftrag frei, wenn er fertig ist.</summary>
        ''' <param name="edges">Die moeglichen Kacheln, die groesste zuerst.</param>
        Friend Shared Function BeginJob(fileName As String, deviceKey As String, edges As Integer()) As Job
            Dim job As New Job With {.FileName = fileName, .DeviceKey = If(deviceKey, "")}
            If String.IsNullOrEmpty(deviceKey) OrElse edges Is Nothing OrElse edges.Length = 0 Then Return job
            SyncLock _decideLock
                job.Edge = Decide(fileName, deviceKey, edges, job.FreeWhenGrantedMiB)
                SyncLock _stateLock
                    If job.Edge <= 0 Then
                        _heldBack.Add(PairKey(fileName, deviceKey))
                    Else
                        _heldBack.Remove(PairKey(fileName, deviceKey))
                        If HeldEdge(fileName, deviceKey) < job.Edge Then job.PendingMiB = NeedMiB(fileName, job.Edge)
                        _jobs.Add(job)
                    End If
                End SyncLock
            End SyncLock
            Return job
        End Function

        Private Shared Function Decide(fileName As String, deviceKey As String, edges As Integer(), ByRef free As Integer) As Integer
            free = 0
            Dim exhausted As Boolean
            SyncLock _stateLock
                exhausted = _exhausted.Contains(deviceKey)
            End SyncLock
            If exhausted AndAlso Not ReleaseSessions(deviceKey) Then
                DiagnosticLogService.LogAlways("KiModell", $"{fileName}: die Karte ist nach einem Speichermangel noch belegt, weiter auf dem Prozessor")
                Return 0
            End If
            If Not HasSessions(deviceKey) Then ForgetHeld(deviceKey)

            Dim failed As Boolean
            SyncLock _stateLock
                If HeldEdge(fileName, deviceKey) >= edges(0) Then Return edges(0)
                failed = _short.ContainsKey(PairKey(fileName, deviceKey))
            End SyncLock
            If NeedMiB(fileName, edges(0)) <= 0 Then Return If(failed, 0, edges(0))

            free = FreeMiB(deviceKey)
            If free <= 0 Then Return If(failed, 0, edges(0))
            Dim reserve = ReserveFor(GpuAccelerationService.DeviceMemoryMiBFor(deviceKey))
            Dim edge = LargestFitting(fileName, deviceKey, edges, free, reserve)
            If edge = edges(0) Then Return edge

            ' Freigeben lohnt nur, wenn danach eine groessere Kachel passen kann, sonst lueden die Modelle bei
            ' jedem Bild neu. Rechnet gerade etwas auf der Karte, wird dadurch nichts frei.
            Dim released = False
            If (edge = 0 OrElse LargestFitting(fileName, deviceKey, edges, free + HeldMiB(deviceKey), reserve) > edge) AndAlso
               Not IsBusy(deviceKey) AndAlso HasSessions(deviceKey) AndAlso ReleaseSessions(deviceKey) Then
                released = True
                Dim before = free
                free = FreeMiB(deviceKey)
                DiagnosticLogService.LogAlways("KiModell", $"unbenutzte Modelle von der Karte genommen: {before} MiB frei, danach {free} MiB")
                If free <= 0 Then Return If(failed, 0, edges(0))
                edge = LargestFitting(fileName, deviceKey, edges, free, reserve)
            End If
            If edge < edges(0) Then
                DiagnosticLogService.LogAlways("KiModell",
                    $"{fileName}: {free} MiB der Karte frei, {NeedMiB(fileName, edges(0))} MiB und {reserve} MiB Reserve noetig" &
                    If(released, " (nach dem Freigeben)", "") & If(edge = 0, ", weiter auf dem Prozessor", $", Kachel {edge} statt {edges(0)}"))
            End If
            Return edge
        End Function

        ''' <summary>Die groesste Kachel, die in den freien Speicher passt, 0 wenn keine.</summary>
        Private Shared Function LargestFitting(fileName As String, deviceKey As String, edges As Integer(), free As Integer, reserve As Integer) As Integer
            SyncLock _stateLock
                Dim held = HeldEdge(fileName, deviceKey)
                Dim last As ShortState = Nothing
                _short.TryGetValue(PairKey(fileName, deviceKey), last)
                Dim available = free - PendingOn(deviceKey) - _claimedMiB
                For Each edge In edges
                    If edge <= held Then Return edge
                    Dim required = NeedMiB(fileName, edge) + reserve
                    If last IsNot Nothing AndAlso edge >= last.Edge Then required = Math.Max(required, last.FreeMiB + RetryGainMiB)
                    If available >= required Then Return edge
                Next
                Return 0
            End SyncLock
        End Function

        ' Die beiden folgenden nur unter _stateLock.

        Private Shared Function HeldEdge(fileName As String, deviceKey As String) As Integer
            Dim edge = 0
            _held.TryGetValue(PairKey(fileName, deviceKey), edge)
            Return edge
        End Function

        Private Shared Function PendingOn(deviceKey As String) As Integer
            Return _jobs.Where(Function(j) String.Equals(j.DeviceKey, deviceKey, StringComparison.Ordinal)).Sum(Function(j) j.PendingMiB)
        End Function

        ' Ab hier nehmen sie das Schloss selbst.

        ''' <summary>Was die eigenen Auftraege auf allen Karten noch belegen werden, Modelle und zugesagte Bildflaechen,
        ''' in MiB.</summary>
        Friend Shared Function PendingMiB() As Integer
            SyncLock _stateLock
                Return _jobs.Sum(Function(j) j.PendingMiB) + _claimedMiB
            End SyncLock
        End Function

        ' ── Bildflaechen neben den Modellen ──────────────────────────────────────────────────

        Private NotInheritable Class Undo
            Implements IDisposable
            Public Work As Action

            Public Sub Dispose() Implements IDisposable.Dispose
                Interlocked.Exchange(Work, Nothing)?.Invoke()
            End Sub
        End Class

        ''' <summary>Sagt einer Rechnung, die keine Modelle braucht (das Mischen des Fokusstapels), Speicher fuer ihre
        ''' Flaechen zu, oder gibt Nothing zurueck. Gefragt und eingetragen wird unter demselben Schloss wie bei den
        ''' Modellen: so bekommen beide nie denselben freien Speicher. Reicht er nicht, werden zuerst eigene unbenutzte
        ''' Sitzungen freigegeben. Der Aufrufer gibt die Zusage frei, sobald die Flaechen liegen; dann zeigt der freie
        ''' Speicher sie selbst.</summary>
        ''' <param name="freeNow">Der freie Speicher, schon ohne <see cref="PendingMiB"/>; 0 heisst unbekannt.</param>
        ''' <param name="free">Was zuletzt frei war.</param>
        Friend Shared Function ClaimForImage(neededMiB As Integer, reserveMiB As Integer, freeNow As Func(Of Integer), ByRef free As Integer) As IDisposable
            SyncLock _decideLock
                free = freeNow()
                If free > 0 AndAlso free < neededMiB + reserveMiB AndAlso ReleaseIdle() Then free = freeNow()
                If free <= 0 OrElse free < neededMiB + reserveMiB Then Return Nothing
                Interlocked.Add(_claimedMiB, neededMiB)
                Return New Undo With {.Work = Sub() Interlocked.Add(_claimedMiB, -neededMiB)}
            End SyncLock
        End Function

        ''' <summary>Fuer einen Lauf, der viele Auftraege mit demselben Modell stellt: bis zum Freigeben gilt keine
        ''' Sitzung als unbenutzt, auch nicht zwischen zwei Auftraegen. Sonst naehme das Mischen dem Entrauschen sein
        ''' Modell weg, und die naechste Aufnahme luede es neu. Nach einem Speichermangel wird trotzdem freigegeben.</summary>
        Friend Shared Function KeepSessions() As IDisposable
            Interlocked.Increment(_keeping)
            Return New Undo With {.Work = Sub() Interlocked.Decrement(_keeping)}
        End Function

        ''' <summary>Halten Modelle Speicher, die ein Lauf mit Entrauschen nicht braucht? Dessen eigene Netze zaehlen
        ''' nicht: sie freizugeben braechte nichts, der Lauf luede sie gleich wieder.</summary>
        Friend Shared Function HoldsMoreThanDenoising() As Boolean
            SyncLock _stateLock
                Return _held.Keys.Any(Function(k) Not k.StartsWith("raw-denoise-", StringComparison.OrdinalIgnoreCase))
            End SyncLock
        End Function

        ''' <summary>Ungefaehr, was die eigenen Sitzungen auf dieser Karte halten, in MiB.</summary>
        Private Shared Function HeldMiB(deviceKey As String) As Integer
            SyncLock _stateLock
                Return _held.Where(Function(kv) kv.Key.EndsWith("|" & deviceKey, StringComparison.OrdinalIgnoreCase)).
                             Sum(Function(kv) NeedMiB(kv.Key.Substring(0, kv.Key.IndexOf("|"c)), kv.Value))
            End SyncLock
        End Function

        Private Shared Function IsBusy(deviceKey As String) As Boolean
            If Volatile.Read(_keeping) > 0 Then Return True
            SyncLock _stateLock
                Return _jobs.Any(Function(j) String.Equals(j.DeviceKey, deviceKey, StringComparison.Ordinal))
            End SyncLock
        End Function

        Private Shared Sub ForgetHeld(deviceKey As String)
            SyncLock _stateLock
                For Each key In _held.Keys.Where(Function(k) k.EndsWith("|" & deviceKey, StringComparison.OrdinalIgnoreCase)).ToList()
                    _held.Remove(key)
                Next
            End SyncLock
        End Sub

        ' ── Nach einem Lauf ──────────────────────────────────────────────────────────────────

        ''' <summary>Ein Lauf ist gelungen. War es die ganze Kachel des Auftrags, haelt die Laufzeit jetzt deren
        ''' Speicher, und er steht nicht mehr aus. Ein kleinerer Lauf (die Probe des Massstabs, ein kleines Bild)
        ''' sagt darueber nichts.</summary>
        Friend Shared Sub NoteRunDone(fileName As String, deviceKey As String, inputArea As Long)
            SyncLock _stateLock
                For Each job In _jobs
                    If job.PendingMiB <= 0 OrElse Not String.Equals(job.FileName, fileName, StringComparison.OrdinalIgnoreCase) OrElse
                       Not String.Equals(job.DeviceKey, deviceKey, StringComparison.Ordinal) Then Continue For
                    If inputArea < CLng(job.Edge) * job.Edge Then Continue For
                    job.PendingMiB = 0
                    _held(PairKey(fileName, deviceKey)) = Math.Max(job.Edge, HeldEdge(fileName, deviceKey))
                Next
            End SyncLock
        End Sub

        ''' <summary>Dieses Modell ist mit dieser Kachel am Speicher gescheitert. Der naechste Auftrag versucht es
        ''' wieder, wenn deutlich mehr frei ist. Laesst sich das nicht feststellen oder geschah es zu oft, bleibt
        ''' das Modell bis zum Programmende auf dem Prozessor.</summary>
        Friend Shared Sub NoteShort(fileName As String, deviceKey As String, edge As Integer, freeWhenGrantedMiB As Integer)
            Dim free = If(freeWhenGrantedMiB > 0, freeWhenGrantedMiB, FreeMiB(deviceKey))
            Dim failures As Integer
            SyncLock _stateLock
                Dim state As ShortState = Nothing
                If Not _short.TryGetValue(PairKey(fileName, deviceKey), state) Then
                    state = New ShortState()
                    _short(PairKey(fileName, deviceKey)) = state
                End If
                state.Edge = edge
                state.FreeMiB = free
                state.Failures += 1
                failures = state.Failures
            End SyncLock
            Dim forGood = free <= 0 OrElse failures >= FailureLimit
            If forGood Then AiModelService.NoteGpuRunFailed(fileName, deviceKey)
            DiagnosticLogService.LogAlways("KiModell",
                $"Speicher der Karte reicht nicht: {fileName}, Kachel {edge}, {free} MiB waren frei" &
                If(forGood, ", bis zum Programmende auf dem Prozessor", ""))
        End Sub

        ' ── Freigeben ────────────────────────────────────────────────────────────────────────

        ''' <summary>Nimmt die eigenen Sitzungen von allen Karten, auf denen gerade keine rechnet. Fuer andere, die
        ''' Speicher der Karte brauchen. Falsch, wenn es nichts freizugeben gab.</summary>
        Friend Shared Function ReleaseIdle() As Boolean
            Dim any = False
            SyncLock _decideLock
                For Each deviceKey In GpuModelBlockService.DevicesWithSessions()
                    If Not IsBusy(deviceKey) AndAlso ReleaseSessions(deviceKey) Then any = True
                Next
            End SyncLock
            Return any
        End Function

        ''' <summary>Alle Sitzungen dieser Karte loslassen und einsammeln. Wahr, wenn keine uebrig ist; erst dann
        ''' ist ihr Speicher frei und eine erschoepfte Karte wieder brauchbar.</summary>
        Private Shared Function ReleaseSessions(deviceKey As String) As Boolean
            Dim freed As Boolean
            Dim given As Func(Of Boolean) = Nothing
            If ReleaseForChecks.TryGetValue(deviceKey, given) Then
                freed = given()
            Else
                AiModelService.DropSessionsOn(deviceKey)
                For attempt = 1 To 2
                    ' Das Freigeben fuehrt in den Treiber; haengt er, wartet der Auftrag nicht mit.
                    If Not Task.Run(Sub()
                                        GC.Collect()
                                        GC.WaitForPendingFinalizers()
                                    End Sub).Wait(TimeSpan.FromSeconds(10)) Then Exit For
                    If Not HasSessions(deviceKey) Then Exit For
                Next
                freed = Not HasSessions(deviceKey)
            End If
            If freed Then
                ForgetHeld(deviceKey)
                SyncLock _stateLock
                    _exhausted.Remove(deviceKey)
                End SyncLock
            End If
            Return freed
        End Function

        ''' Nicht einbauen lassen: die Aufzaehlung haelt die Sitzungen, solange ihr Rahmen steht.
        <MethodImpl(MethodImplOptions.NoInlining)>
        Private Shared Function HasSessions(deviceKey As String) As Boolean
            Return ReleaseForChecks.ContainsKey(deviceKey) OrElse GpuModelBlockService.DevicesWithSessions().Contains(deviceKey)
        End Function

    End Class

End Namespace
