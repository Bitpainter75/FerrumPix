Imports System
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ' Schliessen, waehrend verschoben wird (Ziehen, Ausschneiden und Einfuegen).
    '
    ' Eine Datei ist erst fertig, wenn auch Rezept, Beistelldateien und Katalogzeilen am neuen Pfad
    ' sind. Endet der Prozess davor, liegt das Bild am Ziel und seine Sterne, Stichwoerter und Personen
    ' haengen am alten Pfad. Deshalb zwei Stufen:
    '
    ' - Der Nutzer schliesst das Fenster: nach der Rueckfrage beginnt keine Datei mehr, und das Fenster
    '   wartet ohne Frist auf den Lauf (StopMovesAsync).
    ' - Das System beendet: der Hintergrundschritt jeder Datei ist bei GpuShutdownService angemeldet,
    '   das Prozessende wartet dessen Frist ab (CopyOrMovePathAsync).

    Partial Public Class GalleryViewModel

        ' Nur auf dem Anzeigefaden.
        ''' <summary>Laeufe, die noch Dateien vor sich haben koennen.</summary>
        Private _moveLoops As Integer
        ''' <summary>Dieselben Laeufe samt Nachziehen der Ansicht und Meldungen.</summary>
        Private _moveRuns As Integer
        Private _stopMoves As Boolean
        Private _movesEnded As TaskCompletionSource

        ''' <summary>Wird gerade verschoben, auch waehrend der Lauf auf eine Antwort wartet
        ''' (Dateikonflikt)?</summary>
        Friend ReadOnly Property IsMoveRunning As Boolean
            Get
                Return _moveLoops > 0
            End Get
        End Property

        Private Sub EndMoveRun()
            _moveRuns -= 1
            If _moveRuns = 0 Then _movesEnded?.TrySetResult()
        End Sub

        ''' <summary>Darf der Lauf mit dieser Quelle noch beginnen? Beim Beenden nicht mehr, ausser sie ist
        ''' die zweite Haelfte eines Live Photos, dessen erste schon am Ziel liegt.</summary>
        Private Function MayStartTransfer(source As String, run As TransferRun) As Boolean
            If Not _stopMoves AndAlso Not GpuShutdownService.ClosingToken.IsCancellationRequested Then Return True
            Dim partner = run.LivePartnerOf(source)
            Return partner IsNot Nothing AndAlso run.IsDone(partner)
        End Function

        ''' <summary>Haelt die laufenden Verschiebungen an und kehrt zurueck, wenn die begonnene Datei
        ''' ganz am Ziel ist und ihre Meldungen beantwortet sind. Danach muss das Fenster zugehen: es
        ''' beginnt keine Verschiebung mehr, ausser nach <see cref="AllowMovesAgain"/>.</summary>
        Friend Async Function StopMovesAsync() As Task
            _stopMoves = True
            If _moveRuns = 0 Then Return
            If _movesEnded Is Nothing Then _movesEnded = New TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            Await _movesEnded.Task
        End Function

        ''' <summary>Nimmt <see cref="StopMovesAsync"/> zurueck, wenn das Fenster doch offen bleibt. Auch das
        ''' gemeldete Ende: sonst wartete das naechste Schliessen nicht auf einen neuen Lauf.</summary>
        Friend Sub AllowMovesAgain()
            _stopMoves = False
            _movesEnded = Nothing
        End Sub

    End Class

End Namespace
