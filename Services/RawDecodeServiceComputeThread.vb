Imports System
Imports System.Collections.Concurrent
Imports System.Runtime.ExceptionServices
Imports System.Threading

Namespace Services

    ' ── Ein fester Faden fuer die rechnenden LibRaw-Aufrufe ─────────────────────
    '
    ' Die mitgelieferte libraw_r traegt ihre OpenMP-Laufzeit statisch in sich. Jeder Faden, der dort
    ' eine parallele Region startet, bekommt ein eigenes Team aus Kerne minus 1 Arbeitsfaeden, und
    ' das bleibt bis zum Prozessende stehen. Kamen die Decodes von wechselnden Faeden des
    ' Fadenvorrats, wuchs der Prozess so auf mehrere hundert schlafende Faeden, und die Speicherarenen
    ' der C-Bibliothek, die je Faden entstehen, hielten mehrere hundert MB mehr fest (Messung
    ' FerrumBuild/FerrumPix/Diagnostics/OmpFaeden). Auf einem festen Faden bleibt es bei einem Team,
    ' Zeit und Bild sind gleich.
    '
    ' WELCHE AUFRUFE: eine parallele Region starten libraw_unpack (CR3, komprimierte RAF) und
    ' libraw_dcraw_process (jedes Format mit Demosaic); init, open_file, open_buffer, unpack_thumb,
    ' make_mem_thumb, make_mem_image und close starten keine (gemessen je Stufe auf einem eigenen
    ' Faden, OmpFaeden/regionen.c). make_mem_image geht trotzdem mit: es legt den groessten Block
    ' des Laufs an, das fertige Bild, und gehoert damit in dieselbe Speicherarena wie die Puffer
    ' von unpack und process. Die Kachelwege (unpack_thumb, make_mem_thumb) bleiben auf ihrem Faden,
    ' sie laufen parallel und starten keine Region.
    '
    ' DAS HANDLE bleibt beim Aufrufer. Er oeffnet es, setzt die Schalter und schliesst es; nur der
    ' einzelne rechnende Aufruf laeuft auf dem festen Faden, und der Aufrufer wartet, bis er
    ' zurueckkehrt. Die Regel aus RawDecodeServiceShutdown.vb gilt damit unveraendert: geschlossen
    ' wird erst nach der Rueckkehr des nativen Aufrufs, vom oeffnenden Faden. Das Warten laesst sich
    ' deshalb NICHT abbrechen; abgebrochen wird nur ueber LibRaws Rueckruf (Prozessende, oder die
    ' Frage aus RunWhileWanted), danach kehrt der Aufruf von selbst zurueck. Init und Close mit auf den
    ' festen Faden zu legen braechte nichts: sie starten keine Region, und das Handle muesste dann
    ' fuer jeden Lauf ueber alle Schritte auf diesem einen Faden leben.
    '
    ' DIE FRAGE "noch gebraucht?" stellt weiter der Faden, der sie mitgebracht hat. Waehrend er
    ' wartet, fragt er alle AbortPollMs und merkt sich am Handle, wenn die Antwort nein war; der
    ' Rueckruf auf dem festen Faden liest nur diese Marke. So laeuft fremder Code (die Frage greift
    ' auf Schloesser und Felder ihres Aufrufers zu) nie auf dem festen Faden, und ein Schloss, das
    ' der wartende Aufrufer haelt, kann den festen Faden nicht anhalten.
    '
    ' WIEDEREINTRITT: ruft der feste Faden selbst hier herein, laeuft die Arbeit sofort auf ihm.
    ' Ohne geladene Bibliothek gibt es keinen festen Faden, dann laeuft sie wie bisher auf dem
    ' Aufrufer. Eine Ausnahme aus dem nativen Aufruf geht unveraendert an den Aufrufer.
    '
    ' DER FADEN ist der, der die Bibliothek geladen hat (EnsureLoaded): er darf nie enden, weil die
    ' OpenMP-Laufzeit beim Laden an ihm haengt, und statt zu schlafen rechnet er jetzt. Die
    ' Anwendung nutzt genau einen, das passt zu DecodeGate. Messprogramme, die parallel dekodieren
    ' (EnableParallelDecodesForMeasurement, RawDecodeServiceParallelMeasurement.vb), holen sich mit
    ' EnsureComputeThreads einen festen Satz weiterer Faeden, so viele wie Decodes gleichzeitig; alle
    ' nehmen aus derselben Schlange, es bleibt also bei hoechstens so vielen OpenMP-Teams.
    '
    ' DIE FARBFAKTEN (ReadCameraColorFacts) haben einen zweiten festen Faden mit eigener Schlange.
    ' Sie laufen ausserhalb von DecodeGate, oft auf dem Anzeigefaden (Startwerte beim Oeffnen im
    ' Editor, waehrend das Vorwaermen aus der Galerie dieselbe Datei noch entwickelt), und entpacken
    ' nur, wenn open_file keine brauchbaren Multiplikatoren liefert (X3F, CRW, Monochrom-DNG,
    ' Scanner-DNG, einige aeltere Formate; 69 von 1993 RAWs der Ablage). In der Schlange des Decodes
    ' warteten sie hinter dessen laufendem process, gemessen bis rund 1 s statt 0,5 s
    ' (Diagnostics/Farbfaktenwarten). Der zweite Faden haelt die Zahl begrenzt: die entpackten
    ' Formate starten beim unpack keine parallele Region, und kaeme doch einmal eine CR3 oder RAF
    ' hierher, haengt hoechstens ein zweites Team an diesem einen Faden. Der Messweg mit
    ' dcraw_process (includeProcessed) bleibt auf dem Rechenfaden, damit hier nie ein Team entsteht.
    ' Angelegt erst beim ersten Bedarf; die meisten Sitzungen brauchen ihn nie.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Stapelgroesse der festen Faeden. LibRaw rechnet dort mit allem, was bisher auf den
        ''' Faeden des Vorrats lief; dieselbe Groesse wie in der Messung.</summary>
        Private Const ComputeThreadStackBytes As Integer = 16 * 1024 * 1024

        ''' <summary>Wie oft ein wartender Aufrufer seine Frage stellt, ob das Ergebnis noch
        ''' gebraucht wird. Kurz gegen die Abstaende der LibRaw-Rueckrufe (bis rund 170 ms).</summary>
        Private Const AbortPollMs As Integer = 5

        Private Shared ReadOnly _computeQueue As New BlockingCollection(Of ComputeItem)()
        ''' Die Schlange des Farbfakten-Fadens (siehe Kopf der Datei).
        Private Shared ReadOnly _colorFactsQueue As New BlockingCollection(Of ComputeItem)()
        ''' 1, sobald der Farbfakten-Faden laeuft; unter _computeThreadsLock angelegt.
        Private Shared _colorFactsThreadStarted As Integer
        Private Shared ReadOnly _computeThreadsLock As New Object()
        ''' Wie viele feste Faeden die Schlange abarbeiten; 0, solange LibRaw nicht geladen ist.
        Private Shared _computeThreadCount As Integer

        <ThreadStatic> Private Shared _isComputeThread As Boolean

        ''' <summary>Wie viele feste Faeden die rechnenden LibRaw-Aufrufe abarbeiten (fuer den
        ''' Pruefstand und die Messprogramme).</summary>
        Friend Shared ReadOnly Property ComputeThreadCount As Integer
            Get
                Return Volatile.Read(_computeThreadCount)
            End Get
        End Property

        ''' <summary>True auf einem der festen Faeden.</summary>
        Friend Shared ReadOnly Property IsComputeThread As Boolean
            Get
                Return _isComputeThread
            End Get
        End Property

        ''' <summary>NUR FUER MESSPROGRAMME, die mehrere Decodes nebeneinander rechnen: sorgt fuer
        ''' mindestens <paramref name="count"/> feste Faeden. Weniger werden es nie, jeder Faden
        ''' bleibt bis zum Prozessende. Die Anwendung ruft das nicht; ihr reicht der eine Faden
        ''' aus EnsureLoaded, weil DecodeGate ohnehin nur einen Decode laufen laesst. Messprogramme
        ''' gehen ueber EnableParallelDecodesForMeasurement, das auch die Schleuse oeffnet.</summary>
        Friend Shared Sub EnsureComputeThreads(count As Integer)
            EnsureLoaded()
            If _library = IntPtr.Zero Then Return
            SyncLock _computeThreadsLock
                Do While Volatile.Read(_computeThreadCount) < count
                    Dim number = Volatile.Read(_computeThreadCount) + 1
                    Dim worker As New Thread(Sub() RunQueueLoop(_computeQueue), ComputeThreadStackBytes)
                    worker.IsBackground = True
                    worker.Name = $"LibRaw worker {number}"
                    worker.Start()
                    Volatile.Write(_computeThreadCount, number)
                Loop
            End SyncLock
        End Sub

        ''' <summary>Die Schleife eines festen Fadens. Kehrt nie zurueck: der erste Faden ist der, an
        ''' dem die OpenMP-Laufzeit seit dem Laden haengt.</summary>
        Private Shared Sub RunComputeLoop()
            RunQueueLoop(_computeQueue)
        End Sub

        ''' <summary>Arbeitet <paramref name="queue"/> ab, bis zum Prozessende.</summary>
        Private Shared Sub RunQueueLoop(queue As BlockingCollection(Of ComputeItem))
            _isComputeThread = True
            Do
                Try
                    For Each item In queue.GetConsumingEnumerable()
                        item.Execute()
                    Next
                Catch
                    ' Die Schlange wird nie abgeschlossen; kommt trotzdem etwas, weiter warten.
                    Thread.Sleep(10)
                End Try
            Loop
        End Sub

        ''' <summary>Fuehrt <paramref name="work"/> auf einem festen Faden aus und wartet, bis es
        ''' zurueckkehrt. <paramref name="handle"/> ist das LibRaw-Handle des Aufrufs: steht es in
        ''' einer RunWhileWanted-Klammer, stellt der wartende Aufrufer deren Frage.</summary>
        Private Shared Function RunOnComputeThread(Of T)(handle As IntPtr, work As Func(Of T)) As T
            Return RunQueued(_computeQueue, handle, work)
        End Function

        ''' <summary>Wie <see cref="RunOnComputeThread"/>, aber auf dem Farbfakten-Faden, der beim
        ''' ersten Aufruf angelegt wird.</summary>
        Private Shared Function RunOnColorFactsThread(Of T)(handle As IntPtr, work As Func(Of T)) As T
            If Volatile.Read(_colorFactsThreadStarted) = 0 AndAlso Volatile.Read(_computeThreadCount) > 0 Then
                SyncLock _computeThreadsLock
                    If _colorFactsThreadStarted = 0 Then
                        Dim worker As New Thread(Sub() RunQueueLoop(_colorFactsQueue), ComputeThreadStackBytes)
                        worker.IsBackground = True
                        worker.Name = "LibRaw facts"
                        worker.Start()
                        Volatile.Write(_colorFactsThreadStarted, 1)
                    End If
                End SyncLock
            End If
            Return RunQueued(_colorFactsQueue, handle, work)
        End Function

        Private Shared Function RunQueued(Of T)(queue As BlockingCollection(Of ComputeItem), handle As IntPtr, work As Func(Of T)) As T
            If _isComputeThread OrElse Volatile.Read(_computeThreadCount) = 0 Then Return work()
            Dim item As New ComputeItem(Of T)(work)
            queue.Add(item)
            Dim state As AbortState = Nothing
            If handle = IntPtr.Zero OrElse Not _abortStateByHandle.TryGetValue(handle, state) Then
                item.Done.Wait()
            Else
                Do Until item.Done.Wait(AbortPollMs)
                    state.Ask()
                Loop
            End If
            Return item.Finish()
        End Function

        ' ── Die rechnenden Aufrufe ─────────────────────────────────────────────
        ' Der Einstieg wird auf dem Aufrufer gelesen: fehlt er (LibRawHiddenForTest), wirft der
        ' Aufruf auf dem festen Faden und die Ausnahme kommt beim Aufrufer an, wie bisher.

        ''' <summary>libraw_unpack auf dem festen Faden.</summary>
        Private Shared Function NativeUnpack(handle As IntPtr) As Integer
            Dim fn = _unpack
            Return RunOnComputeThread(handle, Function() fn(handle))
        End Function

        ''' <summary>libraw_unpack auf dem Farbfakten-Faden, nur fuer ReadCameraColorFacts.</summary>
        Private Shared Function NativeUnpackForColorFacts(handle As IntPtr) As Integer
            Dim fn = _unpack
            Return RunOnColorFactsThread(handle, Function() fn(handle))
        End Function

        ''' <summary>libraw_dcraw_process auf dem festen Faden.</summary>
        Private Shared Function NativeProcess(handle As IntPtr) As Integer
            Dim fn = _process
            Return RunOnComputeThread(handle, Function() fn(handle))
        End Function

        ''' <summary>libraw_dcraw_make_mem_image auf dem festen Faden.</summary>
        Private Shared Function NativeMakeMemImage(handle As IntPtr, ByRef errc As Integer) As IntPtr
            Dim fn = _makeMemImage
            Dim result = RunOnComputeThread(handle,
                Function()
                    Dim errorCode = 0
                    Dim memImage = fn(handle, errorCode)
                    Return (Image:=memImage, Code:=errorCode)
                End Function)
            errc = result.Code
            Return result.Image
        End Function

        ''' <summary>Ein Auftrag in der Schlange.</summary>
        Private MustInherit Class ComputeItem
            ''' Gesetzt, sobald die Arbeit zurueckgekehrt ist; erst danach liest der Aufrufer.
            Public ReadOnly Done As New ManualResetEventSlim(False)
            Protected Failure As ExceptionDispatchInfo

            Public Sub Execute()
                Try
                    Run()
                Catch ex As Exception
                    Failure = ExceptionDispatchInfo.Capture(ex)
                Finally
                    Done.Set()
                End Try
            End Sub

            Protected MustOverride Sub Run()
        End Class

        Private NotInheritable Class ComputeItem(Of T)
            Inherits ComputeItem

            Private ReadOnly _work As Func(Of T)
            Private _result As T

            Public Sub New(work As Func(Of T))
                _work = work
            End Sub

            Protected Overrides Sub Run()
                _result = _work()
            End Sub

            ''' <summary>Das Ergebnis, oder die Ausnahme der Arbeit mit ihrem Stapel.</summary>
            Public Function Finish() As T
                Failure?.Throw()
                Return _result
            End Function
        End Class

        ''' <summary>Die Frage einer RunWhileWanted-Klammer an einem laufenden Handle.</summary>
        Private NotInheritable Class AbortState
            Private ReadOnly _check As Func(Of Boolean)
            ''' Der Faden, der die Frage mitgebracht hat. Nur er stellt sie.
            Public ReadOnly Owner As Thread
            Private _abandoned As Integer

            Public Sub New(check As Func(Of Boolean), owner As Thread)
                _check = check
                Me.Owner = owner
            End Sub

            ''' <summary>True, sobald die Frage einmal mit nein beantwortet wurde.</summary>
            Public ReadOnly Property IsAbandoned As Boolean
                Get
                    Return Volatile.Read(_abandoned) <> 0
                End Get
            End Property

            ''' <summary>Stellt die Frage und merkt sich ein Nein. Wirft nicht; im Zweifel wird
            ''' weitergerechnet.</summary>
            Public Function Ask() As Boolean
                If IsAbandoned Then Return False
                Try
                    If _check() Then Return True
                Catch
                    Return True
                End Try
                Volatile.Write(_abandoned, 1)
                Return False
            End Function
        End Class

    End Class

End Namespace
