Imports System
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Laesst mehrere Aufnahmen EINES Laufs versetzt entrauschen: waehrend das Modell noch an der einen rechnet, liest
    ''' der Decoder schon die naechste (<see cref="FocusStackLookAhead"/>). Das Modell selbst nimmt immer nur eine
    ''' Aufnahme zur selben Zeit, in der Reihenfolge, in der sie begonnen wurden.
    '''
    ''' <para>Der Platz reist als <see cref="AsyncLocal(Of T)"/> mit dem Lesen der Aufnahme mit. Wer ohne einen
    ''' entrauscht (Editor, Umwandlung, HDR, Panorama), merkt von dieser Klasse nichts.</para>
    ''' </summary>
    Friend NotInheritable Class ModelTurn

        Private Shared ReadOnly _current As New AsyncLocal(Of ModelTurn)()

        Private ReadOnly _gate As SemaphoreSlim
        Private ReadOnly _entered As New TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)

        ''' <param name="gate">Die Schleuse des Laufs, mit einem Platz.</param>
        Public Sub New(gate As SemaphoreSlim)
            _gate = gate
        End Sub

        ''' <summary>Fertig, sobald das Modell an dieser Aufnahme rechnet. Entrauscht sie gar nicht, wird er es nie.</summary>
        Public ReadOnly Property Entered As Task
            Get
                Return _entered.Task
            End Get
        End Property

        ''' <summary>Fuehrt <paramref name="work"/> so aus, dass ein Entrauschen darin diesen Platz nimmt.</summary>
        Public Function Run(Of T)(work As Func(Of T)) As T
            Dim before = _current.Value
            _current.Value = Me
            Try
                Return work()
            Finally
                _current.Value = before
            End Try
        End Function

        ''' <summary>Wartet, bis das Modell frei ist, und haelt es bis zum Freigeben des Ergebnisses. Nothing ohne Platz
        ''' und nach einem Abbruch; <paramref name="cancel"/> prueft der Aufrufer danach selbst.</summary>
        Public Shared Function Enter(cancel As CancellationToken) As IDisposable
            Dim turn = _current.Value
            If turn Is Nothing Then Return Nothing
            Dim since = Diagnostics.Stopwatch.GetTimestamp()
            Try
                turn._gate.Wait(cancel)
            Catch ex As OperationCanceledException
                Return Nothing
            End Try
            MergeRunTrace.Record("Warten auf das Modell", Diagnostics.Stopwatch.GetElapsedTime(since).TotalMilliseconds)
            turn._entered.TrySetResult()
            Return New Holder With {.Gate = turn._gate}
        End Function

        Private NotInheritable Class Holder
            Implements IDisposable
            Public Gate As SemaphoreSlim

            Public Sub Dispose() Implements IDisposable.Dispose
                Interlocked.Exchange(Gate, Nothing)?.Release()
            End Sub
        End Class

    End Class

End Namespace
