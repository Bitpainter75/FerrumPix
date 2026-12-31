Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks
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
            Try
                Dim running As Task
                _isExecuting = True
                Try
                    running = action()
                Finally
                    _isExecuting = False
                End Try
                Await running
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

        ''' <summary>Dasselbe, ohne den Faden herzugeben: fuer ein Beenden, das sich nicht aufschieben laesst.</summary>
        Friend Shared Sub FinishNow()
            Do
                CatalogFileBatch.WaitIdle()
                If _waiting.Count = 0 Then Return
                Dim ignored = Execute(_waiting.Dequeue())
            Loop
        End Sub

    End Class

End Namespace
