Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Keine Arbeit auf der Grafikkarte und kein Laden von Modellen ueber das Prozessende hinaus.
    '''
    ''' Endet der Prozess, bauen exit() und die Treiberbibliotheken ihren Zustand ab. Rechnet ein
    ''' Faden dann noch auf der Karte, stuerzt er dort ab. Ebenso, wenn die Modelllaufzeit gerade
    ''' startet oder ein Modell laedt, auch auf dem Prozessor. Bildkette (<see cref="GpuImageService"/>),
    ''' Modelllaeufe (<see cref="GpuModelRunService"/>), Start der Laufzeit, Abfrage der Karten und jeder
    ''' Sitzungsaufbau (AiModelService, GpuAccelerationService) melden sich deshalb hier an. Beim
    ''' Prozessende nimmt <see cref="TryEnter"/> nichts mehr an, und gewartet wird begrenzt auf das,
    ''' was laeuft, mit EINER Frist fuer beide. Dasselbe Verfahren wie bei LibRaw
    ''' (RawDecodeServiceShutdown.vb), nur ohne Abbruch: ein Auftrag im Treiber laesst sich nicht
    ''' anhalten.
    '''
    ''' Die Frist ist zugleich der Schutz vor einer Verklemmung: wartet der Auftrag selbst auf den
    ''' Faden, der gerade beendet, endet der Prozess nach ihrem Ablauf trotzdem.
    '''
    ''' DATEIEN: ein Stapel laeuft weiter, waehrend hier gewartet wird. Damit keine Datei entsteht, der ein
    ''' abgelehnter Schritt fehlt, bricht zuerst <see cref="ClosingToken"/> ab; und wer schon schreibt, wird
    ''' mit abgewartet (<see cref="TryCommitFile"/>), damit keine Zwischendatei liegen bleibt. Ebenso ein Import, bis
    ''' er aufgeraeumt hat (<see cref="CardImportService.RunAndRecord"/>).
    '''
    ''' DIE SITZUNGEN AUF DER KARTE schliessen sich danach, und nur, wenn nichts mehr lief
    ''' (<see cref="GpuModelRunService.CloseSessionsAtExit"/>): der Treiber uebersetzt nach dem Laden eines Modells noch
    ''' Sekunden lang in eigenen Faeden, und exit() baute ihn unter ihnen ab.
    '''
    ''' NACH DEM WARTEN fallen die Marken dieses Prozesses (GpuModelBlockService, NativeStartGuard):
    ''' langsam ist nicht abgestuerzt, und wer beendet, waehrend ein Modell laedt, soll es beim naechsten
    ''' Start nicht gesperrt finden. Stuerzt der Treiber waehrend des Wartens ab, liegen sie noch.</summary>
    Public NotInheritable Class GpuShutdownService

        ''' <summary>Laengste Wartezeit beim Prozessende. Die schwerste Stufe der Bildkette braucht
        ''' weit unter einer Sekunde (GpuImageService.JobTimeout).</summary>
        Friend Const ShutdownWaitMs As Integer = 3000

        ''' <summary>Laengste Wartezeit danach fuer das Schliessen der Sitzungen auf der Karte.</summary>
        Friend Const SessionCloseMs As Integer = 2000

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _running As New HashSet(Of RunningWork)()
        Private Shared _shuttingDown As Boolean
        Private Shared _hooked As Boolean
        ''' Neu anlegen darf sie nur der Pruefstand.
        Private Shared _closing As New CancellationTokenSource()
        ''' Die Datei, an der dieser Faden gerade arbeitet, siehe BeginFile.
        <ThreadStatic> Private Shared _file As FileScope

        Private Sub New()
        End Sub

        ''' <summary>True, sobald das Prozessende begonnen hat.</summary>
        Friend Shared ReadOnly Property IsShuttingDown As Boolean
            Get
                Return Volatile.Read(_shuttingDown)
            End Get
        End Property

        ''' <summary>Abgebrochen, sobald das Prozessende beginnt, und zwar BEVOR ein Modelllauf, ein Laden oder
        ''' LibRaw abgelehnt wird. Wer daraufhin einen Schritt auslassen und trotzdem speichern wuerde, fragt danach
        ''' diese Marke und schreibt nichts (ImageProcessor.SaveImage, die Stapel der Galerie).</summary>
        Friend Shared ReadOnly Property ClosingToken As CancellationToken
            Get
                Return Volatile.Read(_closing).Token
            End Get
        End Property

        ''' <summary>Das Prozessende beginnt. Darf mehrfach kommen, wirft nicht.</summary>
        Friend Shared Sub BeginClosing()
            Try
                Volatile.Read(_closing).Cancel()
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuShutdown", ex)
            End Try
        End Sub

        ''' <summary>Der Rahmen um EINE Datei eines Stapels, vom Rechnen bis zum letzten Handgriff (Ersetzen des
        ''' Originals, Wegraeumen des eingerechneten Rezepts und der Zwischendatei). Er haelt das Beenden noch
        ''' nicht auf; das tut erst <see cref="TryCommitFile"/>. Geschachtelt gilt der aeussere.</summary>
        Friend Shared Function BeginFile() As IDisposable
            If _file IsNot Nothing Then Return Nothing
            _file = New FileScope()
            Return _file
        End Function

        ''' <summary>Das Bild ist fertig gerechnet, jetzt wird geschrieben: ab hier wartet das Beenden, bis der Rahmen
        ''' <see cref="BeginFile"/> zu Ende ist. False, wenn es schon begonnen hat: dann nichts schreiben.</summary>
        Friend Shared Function TryCommitFile() As Boolean
            If _file.Work Is Nothing Then _file.Work = TryEnter()
            Return _file.Work IsNot Nothing
        End Function

        ''' <summary>Der Fehler fuer Arbeit, die beim Prozessende nicht mehr beginnt. Ein Abbruch, kein
        ''' Fehler der Karte oder des Modells: niemand versucht danach einen anderen Weg.</summary>
        Friend Shared Function ClosingError() As OperationCanceledException
            Return New OperationCanceledException("the application is closing")
        End Function

        ''' <summary>Vor jeder Arbeit auf der Karte, auf dem Faden, der sie ausfuehrt. Dispose meldet
        ''' sie ab. Nothing beim Prozessende: dann wird sie nicht mehr begonnen.</summary>
        Friend Shared Function TryEnter() As IDisposable
            SyncLock _gate
                If _shuttingDown Then Return Nothing
                If Not _hooked Then
                    _hooked = True
                    AddHandler AppDomain.CurrentDomain.ProcessExit,
                        Sub(sender As Object, e As EventArgs)
                            Dim idle = StopAndWait(ShutdownWaitMs)
                            GpuImageService.DisarmMarkerAtExit()
                            GpuModelBlockService.ReleaseMarkersAtExit()
                            NativeStartGuard.ReleaseMarkersAtExit()
                            ' Nach den Marken: geht dabei im Treiber etwas schief, sperrt es kein Modell.
                            If idle Then GpuModelRunService.CloseSessionsAtExit(SessionCloseMs)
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
                BeginClosing()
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
                       $"laufende Arbeit abgewartet in {clock.ElapsedMilliseconds} ms",
                       $"nach {clock.ElapsedMilliseconds} ms rechnet oder laedt noch etwas ({remaining})"))
                Return remaining = 0
            Catch
                Return False
            End Try
        End Function

        Private NotInheritable Class FileScope
            Implements IDisposable

            Public Work As IDisposable

            Public Sub Dispose() Implements IDisposable.Dispose
                If _file Is Me Then _file = Nothing
                Work?.Dispose()
            End Sub
        End Class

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
