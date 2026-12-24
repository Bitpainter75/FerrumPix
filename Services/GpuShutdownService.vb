Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Keine Arbeit auf der Grafikkarte ueber das Prozessende hinaus.
    '''
    ''' Endet der Prozess, bauen exit() und die Treiberbibliotheken ihren Zustand ab. Rechnet ein
    ''' Faden dann noch auf der Karte, stuerzt er dort ab. Bildkette (<see cref="GpuImageService"/>)
    ''' und Modelle (<see cref="GpuModelRunService"/>) melden deshalb jeden Auftrag hier an. Beim
    ''' Prozessende nimmt <see cref="TryEnter"/> nichts mehr an, und gewartet wird begrenzt auf das,
    ''' was laeuft, mit EINER Frist fuer beide. Dasselbe Verfahren wie bei LibRaw
    ''' (RawDecodeServiceShutdown.vb), nur ohne Abbruch: ein Auftrag im Treiber laesst sich nicht
    ''' anhalten.
    '''
    ''' Die Frist ist zugleich der Schutz vor einer Verklemmung: wartet der Auftrag selbst auf den
    ''' Faden, der gerade beendet, endet der Prozess nach ihrem Ablauf trotzdem.</summary>
    Public NotInheritable Class GpuShutdownService

        ''' <summary>Laengste Wartezeit beim Prozessende. Die schwerste Stufe der Bildkette braucht
        ''' weit unter einer Sekunde (GpuImageService.JobTimeout).</summary>
        Friend Const ShutdownWaitMs As Integer = 3000

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _running As New HashSet(Of RunningWork)()
        Private Shared _shuttingDown As Boolean
        Private Shared _hooked As Boolean

        Private Sub New()
        End Sub

        ''' <summary>True, sobald das Prozessende begonnen hat.</summary>
        Friend Shared ReadOnly Property IsShuttingDown As Boolean
            Get
                Return Volatile.Read(_shuttingDown)
            End Get
        End Property

        ''' <summary>Vor jeder Arbeit auf der Karte, auf dem Faden, der sie ausfuehrt. Dispose meldet
        ''' sie ab. Nothing beim Prozessende: dann wird sie nicht mehr begonnen.</summary>
        Friend Shared Function TryEnter() As IDisposable
            SyncLock _gate
                If _shuttingDown Then Return Nothing
                If Not _hooked Then
                    _hooked = True
                    AddHandler AppDomain.CurrentDomain.ProcessExit,
                        Sub(sender As Object, e As EventArgs)
                            StopAndWait(ShutdownWaitMs)
                            GpuImageService.DisarmMarkerAtExit()
                        End Sub
                End If
                Dim work As New RunningWork(Environment.CurrentManagedThreadId)
                _running.Add(work)
                Return work
            End SyncLock
        End Function

        ''' <summary>Nimmt ab jetzt nichts mehr an und wartet hoechstens <paramref name="timeoutMs"/>
        ''' auf das, was laeuft. True, wenn nichts mehr laeuft. Wirft nicht.</summary>
        Friend Shared Function StopAndWait(timeoutMs As Integer) As Boolean
            Try
                Dim clock = Stopwatch.StartNew()
                Dim remaining As Integer
                SyncLock _gate
                    Volatile.Write(_shuttingDown, True)
                    If _running.Count = 0 Then Return True
                    ' Beendet ein Auftrag selbst den Prozess, wartete er hier auf sich.
                    Dim ownThread = Environment.CurrentManagedThreadId
                    If _running.Any(Function(w) w.ThreadId = ownThread) Then timeoutMs = 0
                    Do While _running.Count > 0
                        Dim left = timeoutMs - CInt(clock.ElapsedMilliseconds)
                        If left <= 0 Then Exit Do
                        Monitor.Wait(_gate, left)
                    Loop
                    remaining = _running.Count
                End SyncLock
                DiagnosticLogService.LogAlways("GpuShutdown",
                    If(remaining = 0,
                       $"laufende Arbeit auf der Grafikkarte abgewartet in {clock.ElapsedMilliseconds} ms",
                       $"nach {clock.ElapsedMilliseconds} ms rechnet die Grafikkarte noch ({remaining})"))
                Return remaining = 0
            Catch
                Return False
            End Try
        End Function

        Private NotInheritable Class RunningWork
            Implements IDisposable

            Public ReadOnly ThreadId As Integer

            Public Sub New(threadId As Integer)
                Me.ThreadId = threadId
            End Sub

            ''' <summary>Darf mehrfach und von einem anderen Faden kommen: wer eine haengende Arbeit
            ''' aufgibt, meldet sie ab, damit das Beenden nicht noch auf sie wartet.</summary>
            Public Sub Dispose() Implements IDisposable.Dispose
                SyncLock _gate
                    If _running.Remove(Me) AndAlso _running.Count = 0 Then Monitor.PulseAll(_gate)
                End SyncLock
            End Sub
        End Class

    End Class

End Namespace
