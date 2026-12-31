Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>
    ''' Eingaben, die eine Angabe setzen oder zuruecknehmen, solange die Begleitdateien der vorigen noch
    ''' geschrieben werden (<see cref="CatalogFileBatch"/>): sie warten und laufen danach in ihrer
    ''' Reihenfolge. Nur auf dem Oberflaechenfaden.
    '''
    ''' WAS WIRKT, HAELT DER RUFER FEST: Auswahl und Bild koennen bis dahin gewechselt haben.
    ''' </summary>
    Friend NotInheritable Class CatalogInputQueue

        Private Shared ReadOnly _waiting As New Queue(Of Func(Of Task))()
        Private Shared _drain As Task
        ''' <summary>Gerade laeuft eine wartende Eingabe an: was sie ruft, wartet nicht noch einmal.</summary>
        Private Shared _isExecuting As Boolean
        ''' <summary>Die zuletzt angelaufene Eingabe und der Kontext, in dem sie nach einem Await weiterlaeuft.</summary>
        Private Shared _running As Task = Task.CompletedTask
        Private Shared ReadOnly _context As New InputContext()
        ''' <summary>So lange wartet ein Beenden ohne Aufschub auf eine Eingabe, die erst nachsieht: haengt ein
        ''' Netzlaufwerk, endet das Programm trotzdem.</summary>
        Private Const FinishTimeoutMs As Integer = 5000

        Private Sub New()
        End Sub

        Friend Shared ReadOnly Property IsBusy As Boolean
            Get
                Return CatalogFileBatch.IsRunning OrElse _drain IsNot Nothing
            End Get
        End Property

        ''' <summary>True, wenn die Eingabe warten muss; dann laeuft <paramref name="action"/> spaeter, und der
        ''' Rufer kehrt um.</summary>
        Friend Shared Function Defer(action As Action) As Boolean
            Return Defer(Function()
                             action()
                             Return Task.CompletedTask
                         End Function)
        End Function

        Friend Shared Function Defer(action As Func(Of Task)) As Boolean
            If _isExecuting OrElse Not IsBusy Then Return False
            _waiting.Enqueue(action)
            If _drain Is Nothing Then
                ' Erst belegen, dann laufen lassen: ein schon fertiger Lauf liefe sonst in dieser Zeile durch.
                Dim started As New TaskCompletionSource(Of Boolean)()
                _drain = DrainAsync(started.Task)
                started.SetResult(True)
            End If
            Return True
        End Function

        ''' <summary>Fuer eine Angabe an einem einzelnen Bild: ihre Datei schliesst der Katalogdienst selbst ab
        ''' (<see cref="CatalogFileBatch.Settle"/>), sie laeuft also gleich. Nur hinter wartenden Eingaben
        ''' stellt sie sich an, sonst ueberschriebe eine aeltere sie wieder.</summary>
        Friend Shared Sub RunBehind(action As Action)
            If _drain Is Nothing OrElse Not Defer(action) Then action()
        End Sub

        Private Shared Async Function DrainAsync(started As Task) As Task
            Await started
            Try
                While _waiting.Count > 0
                    Await CatalogFileBatch.WhenIdle()
                    If _waiting.Count = 0 Then Exit While
                    Await Execute(_waiting.Dequeue())
                End While
            Finally
                _drain = Nothing
            End Try
        End Function

        Private Shared Async Function Execute(action As Func(Of Task)) As Task
            Start(action)
            Await _running
        End Function

        Private Shared Sub Start(action As Func(Of Task))
            _isExecuting = True
            Try
                _context.Run(Sub() _running = LogFailure(action))
            Finally
                _isExecuting = False
            End Try
        End Sub

        Private Shared Async Function LogFailure(action As Func(Of Task)) As Task
            Try
                Await action()
            Catch ex As Exception
                DiagnosticLogService.LogException("Catalog.InputQueue", ex)
            End Try
        End Function

        ''' <summary>Endet, wenn alles geschrieben ist und keine Eingabe mehr wartet.</summary>
        Friend Shared Async Function WhenIdleAsync() As Task
            While IsBusy
                If _drain IsNot Nothing Then Await _drain Else Await CatalogFileBatch.WhenIdle()
            End While
        End Function

        ''' <summary>Dasselbe, ohne den Faden herzugeben: fuer ein Beenden, das sich nicht aufschieben laesst.
        ''' Eine Eingabe, die im Hintergrund nachsieht (Zuruecknehmen an nicht gezeigten Bildern), kehrt
        ''' dorthin nicht mehr ueber den Dispatcher zurueck, deshalb laeuft sie hier zu Ende.</summary>
        Friend Shared Sub FinishNow()
            Do
                Dim deadline = Environment.TickCount64 + FinishTimeoutMs
                While Not _running.IsCompleted
                    If Not _context.RunNext(20) AndAlso Environment.TickCount64 > deadline Then
                        DiagnosticLogService.LogAlways("Catalog.InputQueue", "beim Beenden nicht rechtzeitig fertig")
                        Return
                    End If
                End While
                CatalogFileBatch.WaitIdle()
                If _waiting.Count = 0 Then Return
                Start(_waiting.Dequeue())
            Loop
        End Sub

        ''' <summary>Der Oberflaechenfaden fuer wartende Eingaben: was nach einem Await folgt, laeuft wie sonst
        ''' ueber den Dispatcher, oder <see cref="FinishNow"/> holt es selbst ab.</summary>
        Private NotInheritable Class InputContext
            Inherits SynchronizationContext

            Private ReadOnly _posted As New BlockingCollection(Of Action)()

            Public Overrides Sub Post(d As SendOrPostCallback, state As Object)
                _posted.Add(Sub() d(state))
                Dispatcher.UIThread.Post(Sub() RunNext(0))
            End Sub

            Public Overrides Function CreateCopy() As SynchronizationContext
                Return Me
            End Function

            Friend Function RunNext(timeoutMs As Integer) As Boolean
                Dim continuation As Action = Nothing
                If Not _posted.TryTake(continuation, timeoutMs) Then Return False
                Run(continuation)
                Return True
            End Function

            Friend Sub Run(action As Action)
                Dim outer = Current
                SetSynchronizationContext(Me)
                Try
                    action()
                Finally
                    SetSynchronizationContext(outer)
                End Try
            End Sub
        End Class

    End Class

End Namespace
