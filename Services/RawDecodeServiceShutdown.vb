Imports System
Imports System.Collections.Concurrent
Imports System.Threading

Namespace Services

    ' ── Kein LibRaw-Lauf ueber das Prozessende hinaus ───────────────────────────
    '
    ' Endet der Prozess (Main kehrt nach dem Schliessen des Fensters zurueck, oder Environment.Exit),
    ' ruft die C-Bibliothek in exit() die Abbauroutinen aller geladenen Bibliotheken. Die
    ' mitgelieferte libraw_r traegt ihre OpenMP-Laufzeit statisch in sich, und deren Abbau laeuft
    ' dabei mit. Die Faeden des Fadenvorrats haelt niemand an: rechnete einer noch in LibRaw
    ' (Vorwaermen aus Galerie oder Betrachter, Vorlauf, Kachel, Editor), stuerzte er in der
    ' OpenMP-Laufzeit ab, waehrend der Hauptfaden schon in exit() stand (Speicherabbild: Hauptfaden
    ' in exit() bei den Abbauroutinen von libSkiaSharp, der Absturz in __kmpc_fork_call aus
    ' LibRaw::copy_bayer, beziehungsweise in einem OpenMP-Arbeitsfaden mitten in der Schleife).
    '
    ' Deshalb zaehlt RawDecodeService jedes offene LibRaw-Handle (InitHandle/CloseHandle), und
    ' jedes bekommt den Fortschrittsrueckruf. Beim Prozessende (ProcessExit, das vor exit() kommt)
    ' nimmt AbortForShutdown keine neuen Handles mehr an, laesst jeden laufenden Lauf im naechsten
    ' Rueckruf abbrechen und wartet begrenzt, bis alle Handles geschlossen sind. Das Handle gibt
    ' immer der Faden frei, der es geoeffnet hat, erst nach der Rueckkehr des nativen Aufrufs; der
    ' Abbruch geht nur ueber LibRaws eigenen Rueckruf. Die rechnenden Aufrufe (unpack, process,
    ' make_mem_image) laufen auf dem festen Rechenfaden, das Entpacken der Farbfakten auf einem
    ' zweiten festen Faden (beides RawDecodeServiceComputeThread.vb); der
    ' oeffnende Faden wartet dort ohne Abbruch auf ihre Rueckkehr und schliesst erst danach. Auch
    ' ein Auftrag, der noch in der Schlange steht, bricht im ersten Rueckruf ab.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Laengste Wartezeit beim Prozessende. LibRaw ruft zurueck zwischen seinen
        ''' Stufen; die laengste Strecke ohne Rueckruf liegt mit FBDD zwischen Vorinterpolation und
        ''' Interpolation (bis 2,5 s, LIBRAW_ANBINDUNG.md). Laeuft die Zeit ab, endet der Prozess
        ''' trotzdem. Das Fenster ist dann schon zu, gewartet wird unsichtbar.</summary>
        Friend Const ShutdownWaitMs As Integer = 5000

        Private Shared ReadOnly _handleGate As New Object()
        Private Shared _openHandleCount As Integer
        Private Shared _shuttingDown As Boolean
        Private Shared _shutdownHooked As Integer
        ''' Je offenem Handle der Dateiname, fuer das Protokoll beim Prozessende.
        Private Shared ReadOnly _openHandleFiles As New ConcurrentDictionary(Of IntPtr, String)()

        ''' <summary>Wie viele LibRaw-Handles gerade offen sind (fuer den Pruefstand).</summary>
        Friend Shared ReadOnly Property OpenHandleCount As Integer
            Get
                SyncLock _handleGate
                    Return _openHandleCount
                End SyncLock
            End Get
        End Property

        ''' <summary>True, sobald das Prozessende begonnen hat: dann oeffnet kein Weg mehr ein
        ''' Handle, und jeder laufende Lauf bricht im naechsten Rueckruf ab.</summary>
        Friend Shared ReadOnly Property IsShuttingDown As Boolean
            Get
                Return Volatile.Read(_shuttingDown)
            End Get
        End Property

        ''' <summary>Oeffnet ein LibRaw-Handle, oder IntPtr.Zero (auch beim Prozessende). Jedes
        ''' Handle aus dieser Funktion geht ueber <see cref="CloseHandle"/> wieder zu.</summary>
        Private Shared Function InitHandle(path As String) As IntPtr
            SyncLock _handleGate
                If _shuttingDown Then Return IntPtr.Zero
                _openHandleCount += 1
            End SyncLock
            Dim handle = IntPtr.Zero
            Try
                handle = _init(0UI)
            Finally
                If handle = IntPtr.Zero Then ReleaseHandleCount()
            End Try
            If handle = IntPtr.Zero Then Return IntPtr.Zero
            _openHandleFiles(handle) = If(String.IsNullOrEmpty(path), "", IO.Path.GetFileName(path))
            ' Jeder Lauf bekommt den Rueckruf, damit das Prozessende ihn abbrechen kann. Ohne
            ' Abbruchwunsch liefert er 0, und LibRaw rechnet wie ohne ihn.
            If _setProgressHandler IsNot Nothing AndAlso _progressCallbackPointer <> IntPtr.Zero Then
                _setProgressHandler.Invoke(handle, _progressCallbackPointer, handle)
            End If
            Return handle
        End Function

        ''' <summary>Schliesst ein Handle aus <see cref="InitHandle"/>, nachdem der native Aufruf
        ''' zurueckgekehrt ist (derselbe Faden).</summary>
        Private Shared Sub CloseHandle(handle As IntPtr)
            If handle = IntPtr.Zero Then Return
            Dim ignored As String = Nothing
            _openHandleFiles.TryRemove(handle, ignored)
            Try
                _close.Invoke(handle)
            Finally
                ReleaseHandleCount()
            End Try
        End Sub

        Private Shared Sub ReleaseHandleCount()
            SyncLock _handleGate
                _openHandleCount -= 1
                If _openHandleCount <= 0 Then Monitor.PulseAll(_handleGate)
            End SyncLock
        End Sub

        ''' <summary>Einmal je Prozess, sobald LibRaw geladen ist.</summary>
        Private Shared Sub HookShutdownAbort()
            If Interlocked.Exchange(_shutdownHooked, 1) <> 0 Then Return
            AddHandler AppDomain.CurrentDomain.ProcessExit,
                Sub(sender As Object, e As EventArgs) AbortForShutdown(ShutdownWaitMs)
        End Sub

        ''' <summary>Bricht jeden laufenden LibRaw-Lauf ab und wartet hoechstens
        ''' <paramref name="timeoutMs"/>, bis alle Handles geschlossen sind. Danach oeffnet kein
        ''' Weg mehr ein Handle. True, wenn keines mehr offen ist. Wirft nicht.</summary>
        Friend Shared Function AbortForShutdown(timeoutMs As Integer) As Boolean
            Try
                Dim clock = Diagnostics.Stopwatch.StartNew()
                Dim inFlight As String
                Dim remaining As Integer
                ' Zuerst: eine abgebrochene RAW wird sonst aus ihrer eingebetteten Vorschau gespeichert.
                GpuShutdownService.BeginClosing()
                ' Auf dem festen Rechenfaden selbst wird nicht gewartet: die offenen Handles warten
                ' dann auf genau diesen Faden.
                If _isComputeThread Then timeoutMs = 0
                SyncLock _handleGate
                    Volatile.Write(_shuttingDown, True)
                    If _openHandleCount <= 0 Then Return True
                    inFlight = String.Join(", ", _openHandleFiles.Values)
                    Do While _openHandleCount > 0
                        Dim left = timeoutMs - CInt(clock.ElapsedMilliseconds)
                        If left <= 0 Then Exit Do
                        Monitor.Wait(_handleGate, left)
                    Loop
                    remaining = _openHandleCount
                End SyncLock
                DiagnosticLogService.LogAlways("RawDecodeService.Shutdown",
                    If(remaining = 0,
                       $"laufende LibRaw-Laeufe abgebrochen und abgewartet in {clock.ElapsedMilliseconds} ms: {inFlight}",
                       $"nach {clock.ElapsedMilliseconds} ms noch {remaining} LibRaw-Handle offen: {inFlight}"))
                Return remaining = 0
            Catch
                Return False
            End Try
        End Function

    End Class

End Namespace
