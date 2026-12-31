Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Runtime.InteropServices
Imports System.Threading

Namespace Services

    ''' <summary>Geordnetes Ende, wenn das System das Beenden verlangt: SIGTERM (kill, docker stop,
    ''' Abmelden), SIGHUP (Terminal geschlossen) und SIGINT (STRG+C im Terminal). Unter Windows sind
    ''' das die Meldungen einer angehaengten Konsole.
    '''
    ''' Ohne eigene Anmeldung beendet das Betriebssystem den Prozess auf der Stelle: seit .NET 10
    ''' meldet die Laufzeit sich nicht mehr selbst an, <c>ProcessExit</c> kommt dann nicht.
    '''
    ''' DER WEG IST DER DES FENSTERS: <c>Shutdown</c> der Anwendung schliesst es mit
    ''' <c>ApplicationShutdown</c>. MainWindow fragt dabei nichts und speichert kein Bild, schreibt
    ''' aber alles Ausstehende; danach endet Main, und ProcessExit raeumt den Rest auf.
    '''
    ''' DREI STUFEN GEGEN HAENGEN: antwortet der Anzeigefaden nicht rechtzeitig, beendet der Faden des
    ''' Signals den Prozess (ProcessExit kommt trotzdem); haengt auch das, wird er hart beendet.
    '''
    ''' Ein beim Start ignoriertes Signal (nohup) bleibt ignoriert, das achtet die Laufzeit.</summary>
    Public NotInheritable Class TerminationSignalService

        ''' <summary>So lange darf der Weg ueber das Fenster dauern. Unter zehn Sekunden, der Frist von
        ''' docker stop; Windows laesst einer geschlossenen Konsole nur rund fuenf.</summary>
        Private Shared ReadOnly OrderlyLimitMs As Integer = If(OperatingSystem.IsWindows(), 3000, 7000)

        ''' <summary>Danach endet der Prozess in jedem Fall. Laenger als die Fristen von
        ''' <see cref="RawDecodeService"/> und <see cref="GpuShutdownService"/> hinter der ersten Stufe.</summary>
        Private Const HardLimitMs As Integer = 20000

        ''' Die Anmeldungen muessen leben, solange der Prozess lebt.
        Private Shared ReadOnly _registrations As New List(Of PosixSignalRegistration)()
        Private Shared ReadOnly _loopEnded As New ManualResetEventSlim(False)
        Private Shared _requestShutdown As Func(Of Boolean)
        Private Shared _installed As Integer
        Private Shared _requested As Integer

        Private Sub New()
        End Sub

        ''' <summary>True, sobald ein Signal das Ende verlangt hat.</summary>
        Friend Shared ReadOnly Property IsRequested As Boolean
            Get
                Return Volatile.Read(_requested) <> 0
            End Get
        End Property

        ''' <summary>Meldet die Signale an, einmal je Prozess. NICHT waehrend eines Umzugs des
        ''' Datenordners: bis dahin gilt das Verhalten des Betriebssystems.</summary>
        ''' <param name="requestShutdown">Stoesst das Beenden an und kehrt sofort zurueck; kommt auf
        ''' einem beliebigen Faden. False, solange es noch keine Anwendung gibt: dann ist kein Fenster zu
        ''' schliessen, und der Prozess endet gleich.</param>
        Friend Shared Sub Install(requestShutdown As Func(Of Boolean))
            If Interlocked.Exchange(_installed, 1) <> 0 Then Return
            _requestShutdown = requestShutdown
            For Each signal In {PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGINT}
                Try
                    _registrations.Add(PosixSignalRegistration.Create(signal, AddressOf OnSignal))
                Catch ex As Exception
                    DiagnosticLogService.LogException("TerminationSignal.Install", ex)
                End Try
            Next
        End Sub

        ''' <summary>Main meldet: das Fenster ist zu, das Ausstehende geschrieben.</summary>
        Friend Shared Sub NoteLoopEnded()
            _loopEnded.Set()
        End Sub

        Private Shared Sub OnSignal(context As PosixSignalContext)
            If Interlocked.Exchange(_requested, 1) <> 0 Then
                ' Ein zweites STRG+C heisst: sofort. SIGTERM und SIGHUP kommen beim Abmelden oft
                ' zusammen, das zweite darf das Aufraeumen nicht abbrechen.
                If context.Signal = PosixSignal.SIGINT Then Return
                context.Cancel = True
                HoldWindowsConsole()
                Return
            End If
            context.Cancel = True
            StartHardLimit()
            DiagnosticLogService.LogAlways("App.Exit", $"signal={context.Signal}")
            Dim accepted = False
            Try
                accepted = _requestShutdown()
            Catch ex As Exception
                DiagnosticLogService.LogException("TerminationSignal", ex)
            End Try
            If Not accepted AndAlso Not _loopEnded.IsSet Then Environment.Exit(0)
            If _loopEnded.Wait(OrderlyLimitMs) Then
                HoldWindowsConsole()
                Return
            End If
            DiagnosticLogService.LogAlways("App.Exit", $"Fenster nach {OrderlyLimitMs} ms nicht geschlossen, Prozess endet")
            Environment.Exit(0)
        End Sub

        ''' <summary>Windows beendet den Prozess, sobald die Behandlung einer geschlossenen Konsole
        ''' zurueckkehrt, also mitten im Aufraeumen: hier warten, bis Main ihn selbst beendet.</summary>
        Private Shared Sub HoldWindowsConsole()
            If OperatingSystem.IsWindows() Then Thread.Sleep(HardLimitMs)
        End Sub

        ''' <summary>Fuer ein Beenden, das auf nichts mehr warten soll: der Prozess endet spaetestens nach
        ''' <see cref="HardLimitMs"/>, auch wenn ein Faden in einem Dateiaufruf haengt oder eine Sperre haelt,
        ''' auf die das Aufraeumen wartet. Ersetzen darf das nur der Pruefstand.</summary>
        Friend Shared Property GuardExit As Action = AddressOf StartHardLimit

        Private Shared Sub StartHardLimit()
            Dim guard As New Thread(
                Sub()
                    Thread.Sleep(HardLimitMs)
                    Process.GetCurrentProcess().Kill()
                End Sub) With {.IsBackground = True, .Name = "TerminationSignal"}
            guard.Start()
        End Sub

    End Class

End Namespace
