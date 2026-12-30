Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors

Namespace Services

    ''' <summary>Der Lauf eines Modells kam auf der Grafikkarte nicht innerhalb der Frist zurueck.
    ''' Ein eigener Typ, damit <see cref="AiModelService.NoteRunFailureForRetry"/> ihn als Fehler der
    ''' Karte erkennt und nicht mit einer Zeitueberschreitung aus anderer Quelle verwechselt.</summary>
    Public NotInheritable Class GpuRunTimeoutException
        Inherits TimeoutException

        Public Sub New(message As String)
            MyBase.New(message)
        End Sub
    End Class

    ''' <summary>Der Lauf endete ohne Fehler, sein Ergebnis ist aber unbrauchbar (NaN, Unendlich, lauter
    ''' Nullen). Manche Grafiktreiber melden einen misslungenen Lauf nicht. Ein eigener Typ, damit
    ''' <see cref="AiModelService.NoteRunFailureForRetry"/> ihn wie einen Fehler der Karte behandelt.</summary>
    Public NotInheritable Class UnusableModelResultException
        Inherits Exception

        Public Sub New(message As String)
            MyBase.New(message)
        End Sub
    End Class

    ''' <summary>DIE Stelle, an der ein Modell rechnet. Auf dem Prozessor ist das der gewoehnliche
    ''' Aufruf der Laufzeit, auf der Karte kommen Laufmarke (<see cref="GpuModelBlockService"/>) und
    ''' Frist dazu.
    '''
    ''' WARUM EINE FRIST: kommt ein Grafiktreiber aus einer Kachel nicht zurueck, gibt es keinen
    ''' Fehler, den man fangen koennte. Der Aufruf haengt im nativen Teil, Abbrechen wirkt erst
    ''' zwischen zwei Kacheln, und das Bild blieb bis zum Beenden gesperrt. Das Anlegen der Sitzung
    ''' hat seine Frist schon (<see cref="GpuAccelerationService.CreateSessionWithin"/>); hier gilt
    ''' dasselbe Verfahren fuer den Lauf.
    '''
    ''' WAS NACH DER FRIST GILT: die KARTE ist gescheitert und wird so gemerkt, bis eine neue Probe
    ''' sie freigibt, denn alle Modelle teilen sich dort dasselbe Geraet. Die Sitzungen dieser Karte
    ''' werden aus der Liste genommen und nie geschlossen; die haengende gehoert wie die Eingaben dem haengenden Faden. Der
    ''' Aufrufer bekommt eine <see cref="GpuRunTimeoutException"/> und rechnet auf dem Prozessor
    ''' weiter. Die Laufmarke haelt der haengende Faden: stuerzt die Anwendung ab, waehrend er noch
    ''' haengt, sperrt sie beim naechsten Start dieses Modell auf dieser Karte. Das Beenden raeumt sie weg.
    '''
    ''' BEIM PROZESSENDE beginnt kein Lauf mehr (<see cref="GpuShutdownService"/>). Der Aufrufer
    ''' bekommt dieselbe Ausnahme und denselben Rueckfall, die Karte gilt aber nicht als gescheitert.</summary>
    Public NotInheritable Class GpuModelRunService

        Private Sub New()
        End Sub

        ''' <summary>Wie lange EIN Lauf (eine Kachel) auf der Karte dauern darf. Grosszuegig: der erste
        ''' uebersetzt noch die Rechenprogramme, und eine eingebaute Grafik rechnet um ein Vielfaches
        ''' langsamer als eine eigene Karte. Eine zu kurze Frist naehme einer gesunden Karte alle
        ''' Modelle, eine zu lange kostet nur im seltenen Haenger etwas Geduld.</summary>
        Friend Shared ReadOnly RunTimeout As TimeSpan = TimeSpan.FromMinutes(3)

        ''' <summary>Fuer den Pruefstand: eine kuerzere Frist.</summary>
        Friend Shared RunTimeoutOverride As TimeSpan? = Nothing

        ''' Aufgegebene Sitzungen: nach einer abgelaufenen Frist ALLE, die auf dieser Karte standen. Wer
        ''' noch eine in der Hand hat (die naechste Kachel, das naechste Gesicht, ein anderes Modell
        ''' nebenher), wartet nicht selbst noch einmal die ganze Frist ab. Je Sitzung und nicht je
        ''' Karte: gibt eine neue Probe die Karte frei, gelten die danach gebauten Sitzungen wieder.
        Private Shared ReadOnly _abandoned As New ConditionalWeakTable(Of InferenceSession, Object)()

        ''' Kam ein Aufbau oder ein Lauf nicht zurueck? Dann haengt im Treiber noch ein Faden von uns.
        Private Shared _driverHung As Boolean

        ''' <summary>Ein Aufbau oder Lauf auf der Karte ist aufgegeben, sein Faden steckt noch im Treiber.</summary>
        Friend Shared Sub NoteDriverHung()
            Volatile.Write(_driverHung, True)
        End Sub

        ''' <summary>Beim Prozessende, nachdem <see cref="GpuShutdownService.StopAndWait"/> alles zurueckbekommen hat: die
        ''' Sitzungen auf der Karte schliessen, auch losgelassene. Das beendet das Uebersetzen, das der Treiber nach
        ''' dem Laden eines Modells im Hintergrund fortsetzt; ohne das stuerzt er im Abbau des Prozesses ab.
        '''
        ''' NIE UNTER EINER RECHNUNG: jeder Lauf ist beim Beenden angemeldet, bis der Aufrufer sein Ergebnis
        ''' freigibt (<see cref="RunResult"/>), und ein neuer wird abgelehnt, bevor er die Sitzung anfasst. Haengt
        ''' noch ein aufgegebener Faden im Treiber, bleibt alles offen.</summary>
        ''' <returns>True, wenn alle innerhalb der Frist zu sind. Wirft nicht.</returns>
        Friend Shared Function CloseSessionsAtExit(timeoutMs As Integer) As Boolean
            Try
                If Not GpuShutdownService.IsShuttingDown OrElse Volatile.Read(_driverHung) Then Return False
                Dim sessions = GpuModelBlockService.AllSessions()
                If sessions.Count = 0 Then Return True
                Dim clock = Stopwatch.StartNew()
                Dim closer As New Thread(
                    Sub()
                        For Each session In sessions
                            Try
                                session.Dispose()
                            Catch
                            End Try
                        Next
                    End Sub) With {.IsBackground = True, .Name = "FerrumPix GPU close"}
                closer.Start()
                Dim closed = closer.Join(timeoutMs)
                DiagnosticLogService.LogAlways("GpuShutdown",
                    $"{sessions.Count} Sitzung(en) auf der Karte {If(closed, "geschlossen", "noch nicht geschlossen")} nach {clock.ElapsedMilliseconds} ms")
                Return closed
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Das Ergebnis eines Laufs auf der Karte. Es liegt im Speicher der Sitzung; bis es freigegeben ist,
        ''' gilt der Lauf beim Beenden als unfertig.</summary>
        Private NotInheritable Class RunResult
            Implements IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)

            Private ReadOnly _values As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Private ReadOnly _work As IDisposable

            Public Sub New(values As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue), work As IDisposable)
                _values = values
                _work = work
            End Sub

            Public ReadOnly Property Count As Integer Implements IReadOnlyCollection(Of DisposableNamedOnnxValue).Count
                Get
                    Return _values.Count
                End Get
            End Property

            Default Public ReadOnly Property Item(index As Integer) As DisposableNamedOnnxValue Implements IReadOnlyList(Of DisposableNamedOnnxValue).Item
                Get
                    Return _values(index)
                End Get
            End Property

            Public Function GetEnumerator() As IEnumerator(Of DisposableNamedOnnxValue) Implements IEnumerable(Of DisposableNamedOnnxValue).GetEnumerator
                Return _values.GetEnumerator()
            End Function

            Private Function GetPlainEnumerator() As Collections.IEnumerator Implements Collections.IEnumerable.GetEnumerator
                Return _values.GetEnumerator()
            End Function

            Public Sub Dispose() Implements IDisposable.Dispose
                Try
                    _values.Dispose()
                Finally
                    _work.Dispose()
                End Try
            End Sub
        End Class

        ''' <summary>Das Modell einmal rechnen. Das Ergebnis gibt der Aufrufer frei, mit Using: bis dahin wartet
        ''' das Beenden.</summary>
        Public Shared Function Run(session As InferenceSession, inputs As IReadOnlyCollection(Of NamedOnnxValue)) _
                As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Dim fileName As String = Nothing, deviceKey As String = Nothing
            If Not GpuModelBlockService.TryGetSessionPair(session, fileName, deviceKey) Then Return RunOnProcessor(session, inputs)
            Dim ignored As Object = Nothing
            If _abandoned.TryGetValue(session, ignored) Then
                Throw New GpuRunTimeoutException("the graphics card did not answer an earlier run of this session")
            End If
            ' Vom Lauf bis zur Freigabe des Ergebnisses, siehe RunResult. RunWithin meldet den Lauf selbst noch
            ' einmal an, denn ein aufgegebener meldet sich dort ab.
            Dim entry = GpuShutdownService.TryEnter()
            If entry Is Nothing Then Throw New GpuRunTimeoutException("the application is closing")
            Try
                Dim result As New RunResult(RunOnCard(session, inputs, fileName, deviceKey), entry)
                entry = Nothing
                Return result
            Finally
                entry?.Dispose()
            End Try
        End Function

        Private Shared Function RunOnCard(session As InferenceSession, inputs As IReadOnlyCollection(Of NamedOnnxValue),
                                          fileName As String, deviceKey As String) As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Dim memoryErrors = GpuMemoryBudget.MemoryErrors
            Dim result As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Try
                result = RunWithin(fileName, deviceKey, Function() session.Run(inputs))
            Catch ex As GpuRunTimeoutException When Not GpuShutdownService.IsShuttingDown
                AbandonDevice(deviceKey)
                Throw
            Catch ex As OnnxRuntimeException
                If GpuMemoryBudget.RanShort(deviceKey, memoryErrors) Then
                    Throw New GpuMemoryShortException("the graphics card ran out of memory: " & ex.Message, ex)
                End If
                Throw
            End Try
            ' Meldet die Karte unterwegs fehlenden Speicher und der Lauf endet trotzdem ohne Fehler, ist seinem
            ' Ergebnis nicht zu trauen.
            If GpuMemoryBudget.RanShort(deviceKey, memoryErrors) Then
                result.Dispose()
                Throw New GpuMemoryShortException("the graphics card ran out of memory")
            End If
            GpuMemoryBudget.NoteRunDone(fileName, deviceKey, InputArea(inputs))
            Return result
        End Function

        ''' Die Anweisung an die Laufzeit, am Ende eines Laufs den Arbeitsspeicher des Prozessors zurueckzugeben.
        Private Const ShrinkMemoryKey As String = "memory.enable_memory_arena_shrinkage"
        Private Const ShrinkProcessorMemory As String = "cpu:0"

        ''' Kennt die Laufzeit dieses Systems keine Arena, lehnt sie die Anweisung ab. Dann gibt es auch
        ''' nichts zurueckzugeben, und es wird bis zum Programmende ohne sie gerechnet.
        Private Shared _shrinkRefused As Boolean = False

        ''' <summary>Ein Lauf auf dem Prozessor. Grosse Modelle geben ihren Arbeitsspeicher danach zurueck
        ''' (<see cref="AiModelService.ModelEntry.ReturnsMemoryAfterRun"/>), statt ihn bis zum Beenden zu
        ''' behalten. Am Ergebnis aendert das nichts.</summary>
        Private Shared Function RunOnProcessor(session As InferenceSession, inputs As IReadOnlyCollection(Of NamedOnnxValue)) _
                As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            If Volatile.Read(_shrinkRefused) OrElse Not AiModelService.ReturnsMemoryAfterRun(session) Then Return session.Run(inputs)
            Using options = New RunOptions()
                options.AddRunConfigEntry(ShrinkMemoryKey, ShrinkProcessorMemory)
                Try
                    Return session.Run(inputs, session.OutputNames, options)
                Catch ex As OnnxRuntimeException When IsShrinkRefusal(ex)
                    Volatile.Write(_shrinkRefused, True)
                    DiagnosticLogService.LogAlways("KiModell", "Arbeitsspeicher bleibt nach dem Lauf belegt: " & ex.Message)
                End Try
            End Using
            Return session.Run(inputs)
        End Function

        ''' <summary>Lehnt die Laufzeit die Rueckgabe des Speichers ab? Das steht vor dem Rechnen fest; jeder
        ''' andere Fehler gehoert dem Aufrufer.</summary>
        Friend Shared Function IsShrinkRefusal(ex As OnnxRuntimeException) As Boolean
            Return ex.Message.Contains("arena shrink", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Flaeche des groessten Eingangs (die beiden letzten Achsen).</summary>
        Private Shared Function InputArea(inputs As IReadOnlyCollection(Of NamedOnnxValue)) As Long
            Dim largest = 0L
            For Each entry In inputs
                Dim tensor = TryCast(entry.Value, DenseTensor(Of Single))
                If tensor Is Nothing OrElse tensor.Rank < 2 Then Continue For
                Dim sides = tensor.Dimensions.ToArray()
                largest = Math.Max(largest, CLng(sides(sides.Length - 1)) * sides(sides.Length - 2))
            Next
            Return largest
        End Function

        ''' <summary>Alle Sitzungen dieser Karte aufgeben und aus der Liste nehmen.</summary>
        Friend Shared Sub AbandonDevice(deviceKey As String)
            For Each other In GpuModelBlockService.SessionsOn(deviceKey)
                _abandoned.AddOrUpdate(other, New Object())
                AiModelService.ForgetSession(other)
            Next
        End Sub

        ''' <summary>Fuehrt <paramref name="work"/> auf einem eigenen Faden aus und wartet hoechstens die
        ''' Frist. Ein Fehler kommt unveraendert beim Aufrufer an. Nach der Frist gilt die Karte als
        ''' gescheitert; kommt der Faden doch noch zurueck, gibt er sein Ergebnis selbst frei.</summary>
        Friend Shared Function RunWithin(Of T As {Class, IDisposable})(fileName As String, deviceKey As String,
                                                                       work As Func(Of T)) As T
            Dim timeout = If(RunTimeoutOverride, RunTimeout)
            Dim gate As New Object()
            Dim finished = False
            Dim givenUp = False
            Dim result As T = Nothing
            Dim failure As Exception = Nothing
            Dim entry As IDisposable = Nothing

            Dim worker As New Thread(
                Sub()
                    Dim own As T = Nothing
                    Dim err As Exception = Nothing
                    Try
                        ' Die Marke im Faden, nicht beim Aufrufer: sie soll liegen, solange der
                        ' Treiber den Aufruf haelt.
                        entry = GpuShutdownService.TryEnter()
                        If entry Is Nothing Then Throw New GpuRunTimeoutException("the application is closing")
                        Using GpuModelBlockService.EnterRun(fileName, deviceKey)
                            own = work()
                        End Using
                    Catch ex As Exception
                        err = ex
                    Finally
                        entry?.Dispose()
                    End Try
                    Dim late As Boolean
                    SyncLock gate
                        finished = True
                        late = givenUp
                        If Not late Then
                            result = own
                            failure = err
                        End If
                        Monitor.PulseAll(gate)
                    End SyncLock
                    If late Then
                        DiagnosticLogService.LogAlways("Grafik",
                            $"Modelllauf kam nach Ablauf der Frist doch noch zurueck: {Path.GetFileName(fileName)}")
                        Try
                            own?.Dispose()
                        Catch
                        End Try
                    End If
                End Sub)
            worker.IsBackground = True
            worker.Name = "FerrumPix GPU run"
            worker.Start()

            SyncLock gate
                ' Gezaehlt wird die gewartete Zeit in kleinen Schritten, jeder hoechstens mit einer
                ' Sekunde. Schlaeft der Rechner mitten im Lauf, vergehen Stunden auf der Uhr, aber
                ' die Karte hat in dieser Zeit nicht geschwiegen.
                Dim waited = TimeSpan.Zero
                While Not finished AndAlso waited < timeout
                    Dim remaining = timeout - waited
                    Dim slice = If(remaining < TimeSpan.FromMilliseconds(500), remaining, TimeSpan.FromMilliseconds(500))
                    If slice < TimeSpan.FromMilliseconds(1) Then slice = TimeSpan.FromMilliseconds(1)
                    Dim clock = Stopwatch.StartNew()
                    Monitor.Wait(gate, slice)
                    Dim passed = clock.Elapsed
                    waited += If(passed > TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), passed)
                End While
                If Not finished Then givenUp = True
            End SyncLock
            If givenUp Then
                ' Auf eine haengende Karte wartet auch das Beenden nicht mehr. Erst der Vermerk, dann abmelden.
                NoteDriverHung()
                entry?.Dispose()
                Dim seconds = CInt(Math.Round(timeout.TotalSeconds))
                DiagnosticLogService.LogAlways("Grafik",
                    $"Modelllauf auf der Karte nach {seconds} s aufgegeben, Karte gilt als gescheitert: {Path.GetFileName(fileName)}")
                GpuAccelerationService.NoteFailure(deviceKey, String.Format(
                    LocalizationService.T("die Karte hat innerhalb von {0} Sekunden nicht geantwortet"), seconds))
                Throw New GpuRunTimeoutException($"no answer from the graphics card within {seconds} seconds")
            End If
            If failure IsNot Nothing Then Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw()
            Return result
        End Function

    End Class

End Namespace
