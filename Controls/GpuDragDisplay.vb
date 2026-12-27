Imports System
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia
Imports Avalonia.Media
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports Avalonia.Rendering.SceneGraph
Imports Avalonia.Skia
Imports FerrumPix.Services
Imports SkiaSharp

Namespace Controls

    ''' <summary>Die Anzeige im Reglerzug auf der Grafikkarte des Fensters (siehe
    ''' ImageProcessorGpuDisplay.vb). Der Editor legt einen Rahmen fuer seine Anzeige-Bitmap ab
    ''' (<see cref="Show"/>); solange er liegt, zeichnet <see cref="ColorManagedBitmap"/> statt der
    ''' Bitmap den Rahmen, gerechnet auf dem Renderfaden mit dem Kontext des Fensters.
    '''
    ''' <para>WARUM UEBER DIE HUELLE UND NICHT UEBER EINE EIGENE BILDQUELLE: die Quelle des
    ''' Bild-Elements ist gebunden; sie fuer die Dauer des Zugs zu tauschen hiesse, die Bindung zu
    ''' ueberschreiben und danach wiederherzustellen. Ueber die Huelle bleiben Bindung, Layout,
    ''' Zoom und Vergleichslinie, wie sie sind; nur das Zeichnen nimmt einen anderen Weg.</para>
    '''
    ''' <para>RUECKFALL: ohne Kontext des Fensters (Software-Rendering, manche Flatpak- und
    ''' VM-Umgebungen), bei durchgefallener Selbstpruefung und bei einem Fehler im Rahmen zeichnet
    ''' die Huelle wieder die Bitmap und meldet das dem Editor (<see cref="Failed"/>), der den Zug auf
    ''' dem bisherigen Weg weiterrechnet; der Weg ist dann fuer die Sitzung aus. Drei langsame Rahmen
    ''' in Folge beenden dagegen nur den laufenden Zug, denn meist rechnet gerade etwas anderes. Erst
    ''' drei solche Zuege hintereinander schalten den Weg fuer die Sitzung aus
    ''' (<see cref="NoteFrameTime"/>).</para></summary>
    Public NotInheritable Class GpuDragDisplay

        Private Sub New()
        End Sub

        ''' <summary>Schuetzt, was Anzeigefaden und Renderfaden teilen: Ziel und Rahmen, die Zaehler der
        ''' Zeitwache und die vorbereitete Selbstpruefung. Nur fuer Zuweisungen gehalten, NIE beim Rechnen
        ''' oder bei einem Aufruf der Karte. Darf unter DisplayRenderLock genommen werden, nicht umgekehrt.</summary>
        Private Shared ReadOnly _stateLock As New Object()

        Private Shared _target As Bitmap
        Private Shared _frame As ImageProcessor.DisplayFrame
        Private Shared ReadOnly _residency As New ImageProcessor.DisplayResidency()
        Private Shared _checkedContext As GRContext
        Private Shared _checkPassed As Boolean
        Private Shared _slowFrames As Integer
        ''' <summary>Der laufende Zug: seine Rahmen, und ob er schon wegen langsamer Rahmen endete.
        ''' Wie <see cref="_slowDrags"/> nur unter _stateLock.</summary>
        Private Shared _dragRunning As Boolean
        ''' <summary>Der wievielte Zug: was der Renderfaden ueber einen Rahmen meldet, gilt nur dem Zug,
        ''' in dem er ihn uebernommen hat. Der naechste kann inzwischen laufen.</summary>
        Private Shared _dragNumber As Long
        Private Shared _dragFrames As Integer
        Private Shared _dragEndedSlow As Boolean
        ''' <summary>Zuege hintereinander, die wegen langsamer Rahmen endeten.</summary>
        Private Shared _slowDrags As Integer
        Private Shared _lastFailure As String = ""
        Private Shared _framesDrawn As Integer
        Private Shared _markerArmed As Boolean
        Private Shared _failurePosted As Integer
        Private Shared _framesRenderedTotal As Long

        ''' <summary>Wie viele Rahmen bisher auf der Karte gezeichnet wurden. Der Editor merkt sich
        ''' den Stand beim Ablegen und erkennt so einen Rahmen, den nie jemand zeichnet (etwa weil
        ''' gerade ein anderes Bild angezeigt wird); dann rechnet er auf dem bisherigen Weg.</summary>
        Friend Shared ReadOnly Property FramesRenderedTotal As Long
            Get
                Return Interlocked.Read(_framesRenderedTotal)
            End Get
        End Property

        ''' <summary>Aus fuer diese Sitzung, mit Grund (fuer Einstellungen und Protokoll).</summary>
        Public Shared ReadOnly Property SwitchedOff As Boolean
            Get
                Return Not String.IsNullOrEmpty(Volatile.Read(_offReason))
            End Get
        End Property

        Private Shared _offReason As String = ""

        Public Shared ReadOnly Property OffReason As String
            Get
                Return If(Volatile.Read(_offReason), "")
            End Get
        End Property

        ''' <summary>Der Grund des letzten Rueckfalls, auch wenn er nur einen Zug betraf.</summary>
        Friend Shared ReadOnly Property LastFailure As String
            Get
                Return If(Volatile.Read(_lastFailure), "")
            End Get
        End Property

        ''' <summary>Endete der Zug nur, weil die Karte zu langsam war? Sein letzter Rahmen stimmt dann.</summary>
        Friend Shared ReadOnly Property DragEndedSlow As Boolean
            Get
                SyncLock _stateLock
                    Return _dragEndedSlow
                End SyncLock
            End Get
        End Property

        ''' <summary>True, wenn Sitzungen wiederholt mitten in den ersten Bildern der Kartenanzeige
        ''' endeten und der Weg deshalb aus bleibt.</summary>
        Public Shared Property SwitchedOffAfterCrash As Boolean

        ''' <summary>Gemeldet auf dem Anzeigefaden, wenn ein Rahmen nicht auf der Karte entstand und
        ''' die Bitmap gezeichnet wurde. Der Editor rechnet den Zug dann auf dem bisherigen Weg.</summary>
        Public Shared Event Failed As EventHandler

        ''' <summary>Laeuft der Weg auf dieser Plattform? Unter Windows (ANGLE) und macOS (Metal)
        ''' ist er am Geraet nicht geprueft und bleibt aus.</summary>
        Public Shared ReadOnly Property PlatformSupported As Boolean
            Get
                Return OperatingSystem.IsLinux()
            End Get
        End Property

        ''' <summary>So viele Versuche in Folge, die in den ersten Bildern endeten, schalten den Weg
        ''' ab. Einer genuegt nicht: ein harter Abbruch der Anwendung sieht genauso aus.</summary>
        Friend Const AttemptLimit As Integer = 2
        ''' <summary>Gescheiterte Versuche in Folge, wie die gefundene Marke sie zaehlt.</summary>
        Private Shared _failedAttempts As Integer
        Private Shared _exitHooked As Boolean

        ''' <summary>Beim Start: nennt die liegengebliebene Marke genug gescheiterte Versuche, bleibt der
        ''' Weg aus und die Marke liegen, bis der Schalter einmal aus und wieder an geht oder eine neue
        ''' Programmfassung oder ein neuer Treiber kommt. Darunter gibt es einen weiteren Versuch, der sie
        ''' ueberschreibt.</summary>
        Public Shared Sub StartFromSettings()
            Try
                _failedAttempts = ReadFailedAttempts()
                If _failedAttempts >= AttemptLimit Then
                    SwitchedOffAfterCrash = True
                    SwitchOff("Sitzungen endeten wiederholt in den ersten Bildern der Kartenanzeige")
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuDragDisplay", ex)
            End Try
        End Sub

        ''' <summary>Die Marke traegt Zeit, Prozess, die Nummer des Versuchs und den Stempel
        ''' (<see cref="GpuCrashStamp"/>), je eine Zeile. Mit anderem oder ohne Stempel zaehlt sie nicht:
        ''' sie stammt aus einer anderen Programmfassung oder von einem anderen Treiber. Der laufende
        ''' Versuch eines zweiten FerrumPix ist nicht gescheitert.</summary>
        Private Shared Function ReadFailedAttempts() As Integer
            If Not IO.File.Exists(AppFolders.GpuDragDisplayMarkerPath) Then Return 0
            Dim lines = IO.File.ReadAllLines(AppFolders.GpuDragDisplayMarkerPath)
            Dim pid = 0, attempts = 0
            If lines.Length <= 3 OrElse Not GpuCrashStamp.Matches(lines(3)) Then Return 0
            Integer.TryParse(lines(1), pid)
            If Not Integer.TryParse(lines(2), attempts) Then attempts = 1
            If NativeStartGuard.IsOtherRunningInstance(pid) Then attempts -= 1
            Return Math.Max(0, attempts)
        End Function

        ''' <summary>Der Schalter wurde neu eingeschaltet: Marke weg, neuer Versuch.</summary>
        Public Shared Sub ResetAfterSwitch()
            Try
                IO.File.Delete(AppFolders.GpuDragDisplayMarkerPath)
            Catch
            End Try
            SwitchedOffAfterCrash = False
            _failedAttempts = 0
            Volatile.Write(_offReason, "")
            _checkedContext = Nothing
            _checkPassed = False
            SyncLock _stateLock
                _slowFrames = 0
                _slowDrags = 0
                _dragEndedSlow = False
            End SyncLock
            _framesDrawn = 0
            _markerArmed = False
        End Sub

        Private Shared Sub SwitchOff(reason As String)
            If SwitchedOff Then Return
            Volatile.Write(_offReason, reason)
            DiagnosticLogService.LogAlways("GpuDragDisplay", "aus fuer diese Sitzung: " & reason)
            ReleasePreparedCheck()
        End Sub

        ' ── Vorbereitung der Selbstpruefung ─────────────────────────────────────

        ''' <summary>Pruefrahmen und Gegenbild, fertig vorbereitet; Nothing bis dahin. Gelesen und
        ''' freigegeben unter _stateLock. Bleibt fuer die Sitzung liegen: ein neuer Kontext des
        ''' Fensters prueft damit noch einmal.</summary>
        Private Shared _preparedCheck As ImageProcessor.DisplayCheck
        ''' <summary>1, solange der Faden der Vorbereitung laeuft.</summary>
        Private Shared _checkPreparing As Integer
        ''' <summary>1, solange <see cref="PrepareCheckWhenQuiet"/> auf Ruhe wartet.</summary>
        Private Shared _checkWaiting As Integer
        ''' <summary>Pause bis zum naechsten Blick, ob die Anwendung ruht.</summary>
        Private Const QuietRetryMs As Integer = 4000

        ''' <summary>Darf ein Zug jetzt auf die Karte? In der Anwendung erst, wenn die Selbstpruefung
        ''' vorbereitet ist: ihr Gegenbild rechnet auf dem Prozessor, und darauf warteten sonst
        ''' Renderfaden und Oberflaeche beim ersten Griff. Fehlt sie, wird sie angestossen, und dieser Zug
        ''' laeuft auf dem bisherigen Weg; das ist kein Fehlschlag. Ohne die Anwendung (Pruefstand)
        ''' bereitet der erste Rahmen sie selbst vor.</summary>
        Friend Shared Function IsCheckReady() As Boolean
            If Volatile.Read(_preparedCheck) IsNot Nothing OrElse Not ImageProcessor.GpuChecksInBackground Then Return True
            StartCheckPreparation()
            Return False
        End Function

        ''' <summary>Soll die Selbstpruefung ohne Anlass vorbereitet werden? Nur in der Anwendung, wenn
        ''' die Karte fuer die Bildbearbeitung und diese Anzeige eingeschaltet sind. Ist nur die Anzeige
        ''' an, stoesst sie der erste Zug an (<see cref="IsCheckReady"/>).</summary>
        Private Shared Function WantsPreparation() As Boolean
            Return PlatformSupported AndAlso Not SwitchedOff AndAlso Volatile.Read(_preparedCheck) Is Nothing AndAlso
                   ImageProcessor.GpuChecksInBackground AndAlso GpuImageService.Enabled AndAlso AppSettingsService.Load().GpuDragDisplay
        End Function

        ''' <summary>Das erste Bild steht im Editor: spaetestens jetzt vorbereiten. Kehrt sofort
        ''' zurueck.</summary>
        Friend Shared Sub PrepareCheckForEditor()
            If Volatile.Read(_preparedCheck) Is Nothing AndAlso WantsPreparation() Then StartCheckPreparation()
        End Sub

        ''' <summary>Nach dem Start und nach dem Einschalten: vorbereiten, sobald die Anwendung ruht
        ''' (dieselbe Erkennung wie beim Tempovergleich). Kehrt sofort zurueck.</summary>
        Friend Shared Sub PrepareCheckWhenQuiet()
            If Not WantsPreparation() Then Return
            If Interlocked.CompareExchange(_checkWaiting, 1, 0) <> 0 Then Return
            Dim ignored = Task.Run(
                Async Function() As Task
                    Try
                        Do While WantsPreparation() AndAlso Volatile.Read(_checkPreparing) = 0
                            If Await ImageProcessor.IsApplicationQuietAsync() Then
                                If WantsPreparation() Then StartCheckPreparation()
                                Return
                            End If
                            Await Task.Delay(QuietRetryMs)
                        Loop
                    Catch ex As Exception
                        DiagnosticLogService.LogException("GpuDragDisplay", ex)
                    Finally
                        Volatile.Write(_checkWaiting, 0)
                    End Try
                End Function)
        End Sub

        ''' <summary>Startet den einen Faden der Vorbereitung, wenn keiner laeuft und nichts vorliegt.
        ''' Ein eigener Faden mit niedriger Prioritaet, kein Platz im Fadenvorrat: er rechnet einige
        ''' Zehntelsekunden am Stueck.</summary>
        Private Shared Sub StartCheckPreparation()
            If SwitchedOff OrElse Volatile.Read(_preparedCheck) IsNot Nothing Then Return
            If Interlocked.CompareExchange(_checkPreparing, 1, 0) <> 0 Then Return
            Try
                Dim worker As New Thread(
                    Sub()
                        Try
                            PrepareCheckNow()
                        Finally
                            Volatile.Write(_checkPreparing, 0)
                        End Try
                    End Sub) With {.IsBackground = True, .Name = "Kartenanzeige Vorbereitung", .Priority = ThreadPriority.Lowest}
                worker.Start()
            Catch ex As Exception
                Volatile.Write(_checkPreparing, 0)
                DiagnosticLogService.LogException("GpuDragDisplay", ex)
            End Try
        End Sub

        ''' <summary>Rechnet Pruefrahmen und Gegenbild und legt sie ab, ohne das Schloss des Renderfadens.
        ''' Gelingt es nicht, laesst sich die Karte nicht pruefen, und der Weg
        ''' bleibt fuer die Sitzung aus.</summary>
        Private Shared Sub PrepareCheckNow()
            Dim check As ImageProcessor.DisplayCheck = Nothing
            Try
                If Volatile.Read(_preparedCheck) IsNot Nothing Then Return
                Dim detail As String = Nothing
                check = ImageProcessor.PrepareDisplayCheck(detail)
                If check Is Nothing Then
                    SwitchOff("Selbstpruefung nicht vorbereitet: " & detail)
                    Return
                End If
                Dim times = $"Rahmen {check.FrameMilliseconds:F0} ms, Gegenbild {check.ExpectedMilliseconds:F0} ms"
                SyncLock _stateLock
                    If Not SwitchedOff AndAlso _preparedCheck Is Nothing Then
                        Volatile.Write(_preparedCheck, check)
                        check = Nothing
                    End If
                End SyncLock
                If check Is Nothing Then DiagnosticLogService.LogAlways("GpuDragDisplay", "Selbstpruefung vorbereitet: " & times)
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuDragDisplay", ex)
                SwitchOff("Fehler beim Vorbereiten der Selbstpruefung: " & ex.Message)
            Finally
                check?.Dispose()
            End Try
        End Sub

        ''' <summary>Der Weg ist aus: das Vorbereitete wird nicht mehr gebraucht; prueft der Renderfaden
        ''' gerade damit, geht es danach frei. Wer ihn wieder
        ''' einschaltet, bereitet neu vor.</summary>
        Private Shared Sub ReleasePreparedCheck()
            Dim check As ImageProcessor.DisplayCheck
            SyncLock _stateLock
                check = _preparedCheck
                Volatile.Write(_preparedCheck, Nothing)
            End SyncLock
            check?.Retire()
        End Sub

        ''' <summary>Legt den Rahmen fuer die Anzeige-Bitmap ab; der vorige geht frei, sobald kein
        ''' Render mehr daran rechnet; darauf wartet hier niemand. Nur auf dem Anzeigefaden.</summary>
        Friend Shared Sub Show(target As Bitmap, frame As ImageProcessor.DisplayFrame)
            Dim previous As ImageProcessor.DisplayFrame
            SyncLock _stateLock
                previous = _frame
                _target = target
                _frame = frame
                Interlocked.Exchange(_failurePosted, 0)
            End SyncLock
            If previous IsNot Nothing AndAlso Not Object.ReferenceEquals(previous, frame) Then ImageProcessor.RetireDisplayObject(previous)
        End Sub

        ''' <summary>Die Anzeige zeigt wieder die Bitmap. Nur auf dem Anzeigefaden.</summary>
        Friend Shared Sub Clear()
            Dim previous As ImageProcessor.DisplayFrame
            SyncLock _stateLock
                previous = _frame
                _frame = Nothing
                _target = Nothing
            End SyncLock
            If previous IsNot Nothing Then ImageProcessor.RetireDisplayObject(previous)
        End Sub

        ''' <summary>Liegt ein Rahmen fuer diese Bitmap?</summary>
        Friend Shared Function IsShowing(target As Bitmap) As Boolean
            SyncLock _stateLock
                Return _frame IsNot Nothing AndAlso Object.ReferenceEquals(_target, target)
            End SyncLock
        End Function

        ''' <summary>Fuer <see cref="ColorManagedBitmap"/>: eine Zeichenoperation, wenn fuer diese
        ''' Bitmap ein Rahmen liegt; sonst Nothing.</summary>
        Friend Shared Function TryCreateOperation(bitmap As Bitmap, sourceRect As Rect, destRect As Rect,
                                                  filter As SKColorFilter) As ICustomDrawOperation
            If bitmap Is Nothing OrElse SwitchedOff Then Return Nothing
            If Not IsShowing(bitmap) Then Return Nothing
            Return New FrameOperation(bitmap, sourceRect, destRect, filter)
        End Function

        ''' <param name="drag">Der Zug des Rahmens (<see cref="_dragNumber"/>): ist inzwischen ein anderer
        ''' an der Reihe, erfaehrt der Editor von einem Rueckfall, der nur einen Zug betrifft, nichts mehr.</param>
        Private Shared Sub ReportFailure(reason As String, switchOffForSession As Boolean, Optional drag As Long = -1)
            Volatile.Write(_lastFailure, reason)
            If switchOffForSession Then SwitchOff(reason) Else DiagnosticLogService.LogAlways("GpuDragDisplay", "Rueckfall: " & reason)
            If Interlocked.Exchange(_failurePosted, 1) = 1 Then Return
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    If drag >= 0 AndAlso Not switchOffForSession Then
                        SyncLock _stateLock
                            If drag <> _dragNumber Then Return
                        End SyncLock
                    End If
                    RaiseEvent Failed(Nothing, EventArgs.Empty)
                End Sub)
        End Sub

        ''' <summary>Zeitwache: so viele Rahmen in Folge ueber der Grenze beenden den Zug auf der Karte.</summary>
        Friend Const SlowFrameLimit As Integer = 3
        Friend Const SlowFrameMilliseconds As Double = 25.0
        ''' <summary>So viele Zuege hintereinander, die so endeten, schalten den Weg fuer die Sitzung ab.</summary>
        Friend Const SlowDragLimit As Integer = 3

        ''' <summary>Was die Zeitwache nach einem Rahmen verlangt.</summary>
        Friend Enum SlowFrameVerdict
            Fine
            EndDrag
            EndSession
        End Enum

        ''' <summary>Ein Zug beginnt auf der Karte. Nur auf dem Anzeigefaden.</summary>
        Friend Shared Sub BeginDrag()
            SyncLock _stateLock
                _dragNumber += 1
                _dragRunning = True
                _dragFrames = 0
                _dragEndedSlow = False
                _slowFrames = 0
            End SyncLock
        End Sub

        ''' <summary>Der Zug auf der Karte ist zu Ende, gleich warum. War er lang genug fuer ein Urteil
        ''' und nicht zu langsam, zaehlen die langsamen davor nicht mehr. Nur auf dem Anzeigefaden.</summary>
        Friend Shared Sub EndDrag()
            SyncLock _stateLock
                If Not _dragRunning Then Return
                _dragRunning = False
                If Not _dragEndedSlow AndAlso _dragFrames >= SlowFrameLimit Then _slowDrags = 0
            End SyncLock
        End Sub

        ''' <summary>Die Zeitwache: zaehlt langsame Rahmen in Folge und langsame Zuege hintereinander.
        ''' Ausserhalb eines Zugs (der letzte Rahmen steht noch und wird neu gezeichnet) und nach dem
        ''' Urteil ueber diesen Zug zaehlt nichts mehr.</summary>
        Friend Shared Function NoteFrameTime(milliseconds As Double) As SlowFrameVerdict
            SyncLock _stateLock
                If Not _dragRunning OrElse _dragEndedSlow Then Return SlowFrameVerdict.Fine
                _dragFrames += 1
                _slowFrames = If(milliseconds > SlowFrameMilliseconds, _slowFrames + 1, 0)
                If _slowFrames < SlowFrameLimit Then Return SlowFrameVerdict.Fine
                _dragEndedSlow = True
                _slowFrames = 0
                _slowDrags += 1
                Return If(_slowDrags >= SlowDragLimit, SlowFrameVerdict.EndSession, SlowFrameVerdict.EndDrag)
            End SyncLock
        End Function

        ''' <summary>Ein Rahmen ist gezeichnet. Die Zeit zaehlt nur fuer den Zug, dem er gehoert, und als
        ''' gezeichnet gilt er dem Editor nur, wenn nicht schon ein neuerer abgelegt ist: sonst faende
        ''' dessen Wache (300 ms ungezeichnet) einen Rahmen gezeichnet, den nie jemand sah.</summary>
        Private Shared Function NoteFrameDrawn(frame As ImageProcessor.DisplayFrame, drag As Long, milliseconds As Double) As SlowFrameVerdict
            SyncLock _stateLock
                If Object.ReferenceEquals(frame, _frame) Then Interlocked.Increment(_framesRenderedTotal)
                Return If(drag = _dragNumber, NoteFrameTime(milliseconds), SlowFrameVerdict.Fine)
            End SyncLock
        End Function

        ''' <summary>Nach so vielen Rahmen ohne Absturz geht die Marke weg.</summary>
        Private Const FramesUntilMarkerCleared As Integer = 30

        Private Shared Sub ArmMarker()
            If _markerArmed Then Return
            _markerArmed = True
            If Not _exitHooked Then
                _exitHooked = True
                ' Ein normales Ende ist kein Absturz, auch wenn weniger Bilder gezeichnet wurden als
                ' zum Wegraeumen noetig.
                AddHandler AppDomain.CurrentDomain.ProcessExit, Sub(sender As Object, e As EventArgs)
                                                                    If _markerArmed Then DisarmMarker()
                                                                End Sub
            End If
            Try
                IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(AppFolders.GpuDragDisplayMarkerPath))
                IO.File.WriteAllText(AppFolders.GpuDragDisplayMarkerPath, String.Join(vbLf, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Environment.ProcessId, _failedAttempts + 1, GpuCrashStamp.Current))
            Catch
                ' Ohne Marke fehlt nur der Schutz beim naechsten Start.
            End Try
        End Sub

        Private Shared Sub DisarmMarker()
            Try
                IO.File.Delete(AppFolders.GpuDragDisplayMarkerPath)
                _failedAttempts = 0
            Catch
            End Try
        End Sub

        ''' <summary>Zeichnet den Rahmen auf dem Renderfaden. False, wenn er nicht auf der Karte
        ''' entstand; dann zeichnet der Aufrufer die Bitmap.</summary>
        ''' <param name="bitmapSize">Groesse der Anzeige-Bitmap, vom Anzeigefaden: die Bitmap selbst wird hier
        ''' nur verglichen. Bei einem Wechsel der Groesse kann sie waehrend des Rechnens frei werden.</param>
        Private Shared Function RenderOnGpu(feature As ISkiaSharpApiLeaseFeature, bitmap As Bitmap, bitmapSize As Size, sourceRect As Rect,
                                            destRect As Rect, filter As SKColorFilter) As Boolean
            Dim frame As ImageProcessor.DisplayFrame
            Dim drag As Long
            SyncLock _stateLock
                frame = _frame
                If frame Is Nothing OrElse Not Object.ReferenceEquals(_target, bitmap) OrElse SwitchedOff Then Return False
                If Not frame.TryUseWithBase() Then Return False
                drag = _dragNumber
            End SyncLock
            Try
                Return RenderFrameOnGpu(feature, frame, drag, bitmapSize, sourceRect, destRect, filter)
            Finally
                frame.EndUseWithBase()
            End Try
        End Function

        ''' <summary>Die vorbereitete Selbstpruefung, gesichert fuer den Renderfaden, oder Nothing.</summary>
        Private Shared Function TakePreparedCheck() As ImageProcessor.DisplayCheck
            SyncLock _stateLock
                Return If(_preparedCheck IsNot Nothing AndAlso _preparedCheck.TryUse(), _preparedCheck, Nothing)
            End SyncLock
        End Function

        ''' <summary>Der Teil von <see cref="RenderOnGpu"/>, der rechnet; Rahmen und Ausgangsbild sind
        ''' gesichert.</summary>
        Private Shared Function RenderFrameOnGpu(feature As ISkiaSharpApiLeaseFeature, frame As ImageProcessor.DisplayFrame, drag As Long, bitmapSize As Size,
                                                 sourceRect As Rect, destRect As Rect, filter As SKColorFilter) As Boolean
            SyncLock ImageProcessor.DisplayRenderLock
                Using lease = feature.Lease()
                    Dim gr = lease.GrContext
                    If gr Is Nothing Then
                        ReportFailure("das Fenster zeichnet ohne Grafikkarte", True, drag)
                        Return False
                    End If
                    Dim check As ImageProcessor.DisplayCheck = Nothing
                    Try
                        If Not Object.ReferenceEquals(_checkedContext, gr) Then check = TakePreparedCheck()
                        If Not Object.ReferenceEquals(_checkedContext, gr) AndAlso check Is Nothing Then
                            If ImageProcessor.GpuChecksInBackground Then
                                ' Kein Zug kommt ohne Vorbereitung hierher (IsCheckReady); liegt sie doch
                                ' nicht vor, wird hier nicht auf sie gewartet.
                                StartCheckPreparation()
                                ReportFailure("Selbstpruefung noch nicht vorbereitet", False, drag)
                                Return False
                            End If
                            PrepareCheckNow()
                            check = TakePreparedCheck()
                            If check Is Nothing Then
                                ReportFailure("Selbstpruefung nicht vorbereitet", True, drag)
                                Return False
                            End If
                        End If
                        ArmMarker()
                        _residency.BeginRender(gr)
                        If Not Object.ReferenceEquals(_checkedContext, gr) Then
                            _checkedContext = gr
                            Dim detail As String = Nothing
                            Dim checkClock = Diagnostics.Stopwatch.StartNew()
                            Dim worst = PerformanceTraceService.Measure("Kartenanzeige: Selbstpruefung",
                                                                        Function() ImageProcessor.RunDisplayCheck(gr, check, detail))
                            _checkPassed = worst >= 0 AndAlso worst <= ImageProcessor.DisplaySelfCheckTolerance
                            DiagnosticLogService.LogAlways("GpuDragDisplay",
                                $"Selbstpruefung {If(_checkPassed, "bestanden", "nicht bestanden")}: hoechstens {worst} Tonstufe(n) {detail}; " &
                                $"auf dem Renderfaden {checkClock.Elapsed.TotalMilliseconds:F0} ms, im Hintergrund vorbereitet in " &
                                $"{check.FrameMilliseconds + check.ExpectedMilliseconds:F0} ms")
                            If Not _checkPassed Then
                                ReportFailure($"Selbstpruefung nicht bestanden ({worst} Tonstufen {detail})", True, drag)
                                Return False
                            End If
                        End If
                        Dim clock = Diagnostics.Stopwatch.StartNew()
                        Dim image = ImageProcessor.RenderDisplayFrame(gr, frame, _residency)
                        Dim canvas = lease.SkCanvas
                        ' Die Quelle steht in Punkten der Anzeige-Bitmap; der Rahmen kann kleiner sein
                        ' (verkleinerte Zugquelle), also anteilig umrechnen.
                        Dim scaleX = frame.Width / Math.Max(1.0, bitmapSize.Width)
                        Dim scaleY = frame.Height / Math.Max(1.0, bitmapSize.Height)
                        Dim src = New SKRect(CSng(sourceRect.Left * scaleX), CSng(sourceRect.Top * scaleY),
                                             CSng(sourceRect.Right * scaleX), CSng(sourceRect.Bottom * scaleY))
                        Dim dst = New SKRect(CSng(destRect.Left), CSng(destRect.Top), CSng(destRect.Right), CSng(destRect.Bottom))
                        ' Abtastung wie Avalonia bei HighQuality (ToSKSamplingOptions): beim Vergroessern
                        ' Mitchell, beim Verkleinern linear mit Mip-Stufen. Verglichen wird in
                        ' Geraetepunkten, wie Avalonia es mit seiner Transformation tut.
                        Dim mapped = canvas.TotalMatrix.MapRect(dst)
                        Dim upscaling = mapped.Width > src.Width OrElse mapped.Height > src.Height
                        Dim sampling = If(upscaling, New SKSamplingOptions(SKCubicResampler.Mitchell),
                                          New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                        Dim alpha = CByte(Math.Max(0, Math.Min(255, Math.Round(255.0 * lease.CurrentOpacity))))
                        Using paint = New SKPaint With {.ColorFilter = filter, .IsAntialias = True,
                                                        .Color = New SKColor(255, 255, 255, alpha)}
                            canvas.DrawImage(image, src, dst, sampling, paint)
                        End Using
                        Dim elapsed = clock.Elapsed.TotalMilliseconds
                        PerformanceTraceService.Record("Kartenanzeige: Zeichnen", elapsed)
                        Select Case NoteFrameDrawn(frame, drag, elapsed)
                            Case SlowFrameVerdict.EndDrag
                                ReportFailure($"{SlowFrameLimit} Rahmen in Folge ueber {SlowFrameMilliseconds} ms, nur dieser Zug", False, drag)
                            Case SlowFrameVerdict.EndSession
                                ReportFailure($"{SlowDragLimit} Zuege hintereinander mit {SlowFrameLimit} Rahmen in Folge ueber {SlowFrameMilliseconds} ms", True, drag)
                        End Select
                        _framesDrawn += 1
                        If _framesDrawn = FramesUntilMarkerCleared Then DisarmMarker()
                        Return True
                    Catch ex As Exception
                        DiagnosticLogService.LogException("GpuDragDisplay", ex)
                        ReportFailure("Fehler im Rahmen: " & ex.Message, True, drag)
                        Return False
                    Finally
                        check?.EndUse()
                    End Try
                End Using
            End SyncLock
        End Function

        ''' <summary>Die Zeichenoperation fuer einen Rahmen. Faellt der Rahmen aus, zeichnet sie die
        ''' Bitmap wie <see cref="ColorManagedBitmap"/>.</summary>
        Private NotInheritable Class FrameOperation
            Implements ICustomDrawOperation

            Private ReadOnly _bitmap As Bitmap
            Private ReadOnly _bitmapSize As Size
            Private ReadOnly _sourceRect As Rect
            Private ReadOnly _destRect As Rect
            Private ReadOnly _filter As SKColorFilter

            Public Sub New(bitmap As Bitmap, sourceRect As Rect, destRect As Rect, filter As SKColorFilter)
                _bitmap = bitmap
                _bitmapSize = bitmap.Size
                _sourceRect = sourceRect
                _destRect = destRect
                _filter = filter
            End Sub

            Public ReadOnly Property Bounds As Rect Implements ICustomDrawOperation.Bounds
                Get
                    Return _destRect
                End Get
            End Property

            Public Function HitTest(p As Point) As Boolean Implements ICustomDrawOperation.HitTest
                Return _destRect.Contains(p)
            End Function

            ' Wie in ColorManagedBitmap: VB.NET uebernimmt den vorgegebenen Rumpf nicht.
            Public Function HitTest(geometry As Avalonia.Media.Geometry) As Avalonia.Media.IntersectionResult Implements ICustomDrawOperation.HitTest
                Return Avalonia.Media.IntersectionResult.Empty
            End Function

            ''' <summary>NIE GLEICH: jeder neue Rahmen soll gezeichnet werden.</summary>
            Public Overloads Function Equals(other As ICustomDrawOperation) As Boolean Implements IEquatable(Of ICustomDrawOperation).Equals
                Return False
            End Function

            Public Sub Render(context As ImmediateDrawingContext) Implements ICustomDrawOperation.Render
                Dim feature = TryCast(context.TryGetFeature(GetType(ISkiaSharpApiLeaseFeature)), ISkiaSharpApiLeaseFeature)
                If feature IsNot Nothing AndAlso RenderOnGpu(feature, _bitmap, _bitmapSize, _sourceRect, _destRect, _filter) Then Return
                If feature Is Nothing Then ReportFailure("keine Zeichenflaeche von Skia", True)
                ' Rueckfall: die Bitmap, mit dem Farbfilter wie in ColorManagedBitmap.
                If feature Is Nothing OrElse _filter Is Nothing Then
                    DrawFallback(context)
                    Return
                End If
                Dim saved As Integer
                Using lease = feature.Lease()
                    Using paint = New SKPaint With {.ColorFilter = _filter}
                        saved = lease.SkCanvas.SaveLayer(New SKRect(CSng(_destRect.Left), CSng(_destRect.Top),
                                                                    CSng(_destRect.Right), CSng(_destRect.Bottom)), paint)
                    End Using
                End Using
                Try
                    DrawFallback(context)
                Finally
                    Using lease = feature.Lease()
                        lease.SkCanvas.RestoreToCount(saved)
                    End Using
                End Try
            End Sub

            ''' <summary>Der Anzeigefaden wartet nicht auf einen laufenden Rahmen: hat die Szene inzwischen
            ''' eine andere Groesse, kann die alte Bitmap schon frei sein. Dann bleibt dieses eine Bild
            ''' leer, die neue Bitmap ist bereits unterwegs.</summary>
            Private Sub DrawFallback(context As ImmediateDrawingContext)
                Try
                    context.DrawBitmap(_bitmap, _sourceRect, _destRect)
                Catch ex As ObjectDisposedException
                    DiagnosticLogService.LogAlways("GpuDragDisplay", "Rueckfall ohne Bild: die Anzeige ist schon ersetzt")
                End Try
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
            End Sub
        End Class
    End Class

End Namespace
