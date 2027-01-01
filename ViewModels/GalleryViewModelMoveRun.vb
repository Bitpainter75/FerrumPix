Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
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
    '
    ' Ein Ordner, der auf ein anderes Laufwerk kopiert wird, bricht in beiden Faellen nach der
    ' laufenden Datei ab: die Kopie faellt weg, der Ordner bleibt, wo er war.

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
            If Not _stopMoves AndAlso Not run.WasCancelled AndAlso Not GpuShutdownService.ClosingToken.IsCancellationRequested Then Return True
            Dim partner = run.LivePartnerOf(source)
            Return partner IsNot Nothing AndAlso run.IsDone(partner)
        End Function

        ''' <summary>Der Umzug eines Ordners, falls er auf ein anderes Laufwerk kopiert werden muss. Zeile
        ''' und Statusleiste erscheinen erst mit dem ersten Stand; ein Umbenennen meldet keinen.</summary>
        Private NotInheritable Class FolderMoveRun
            Private ReadOnly _cancellation As New CancellationTokenSource()
            Public Progress As IProgress(Of FolderMoveProgress)
            Public MoveCatalog As Action
            Public Row As BackgroundRunRow
            Public Ended As Boolean

            Public ReadOnly Property Cancellation As CancellationToken
                Get
                    Return _cancellation.Token
                End Get
            End Property

            Public Sub Cancel()
                _cancellation.Cancel()
            End Sub
        End Class

        ''' <summary>Reicht hoechstens zehn Staende je Sekunde weiter, sonst bekaeme der Anzeigefaden bei
        ''' vielen kleinen Dateien Tausende.</summary>
        Private NotInheritable Class PacedProgress
            Implements IProgress(Of FolderMoveProgress)

            Private ReadOnly _receiver As IProgress(Of FolderMoveProgress)
            Private _next As Long

            Public Sub New(receiver As IProgress(Of FolderMoveProgress))
                _receiver = receiver
            End Sub

            Public Sub Report(value As FolderMoveProgress) Implements IProgress(Of FolderMoveProgress).Report
                Dim now = Environment.TickCount64
                If now < _next Then Return
                _next = now + 100
                _receiver.Report(value)
            End Sub
        End Class

        ' Nur auf dem Anzeigefaden.
        Private ReadOnly _folderMoves As New List(Of FolderMoveRun)()

        Private Function BeginFolderMove(moveCatalog As Action) As FolderMoveRun
            Dim folderMove As New FolderMoveRun With {.MoveCatalog = moveCatalog}
            folderMove.Progress = New PacedProgress(New Progress(Of FolderMoveProgress)(Sub(value) ShowFolderMove(folderMove, value)))
            _folderMoves.Add(folderMove)
            Return folderMove
        End Function

        Private Sub ShowFolderMove(folderMove As FolderMoveRun, value As FolderMoveProgress)
            If folderMove.Ended OrElse folderMove.Cancellation.IsCancellationRequested Then Return
            If folderMove.Row Is Nothing Then
                folderMove.Row = BeginGalleryRun(Sub()
                                                     folderMove.Cancel()
                                                     folderMove.Row.Text = LocalizationService.T("Wird abgebrochen…")
                                                     StatusText = folderMove.Row.Text
                                                 End Sub)
            End If
            folderMove.Row.Text = LocalizationService.T("Verschieben") & ": " & DataFolderMoveViewModel.DescribeProgress(value)
            folderMove.Row.Percent = If(value.BytesTotal > 0, 100.0 * value.BytesDone / value.BytesTotal, 0.0)
            folderMove.Row.HasProgress = value.BytesTotal > 0
            StatusText = folderMove.Row.Text
        End Sub

        ''' <summary>Darf mehrfach kommen, auch mit Nothing.</summary>
        Private Sub EndFolderMove(folderMove As FolderMoveRun)
            If folderMove Is Nothing OrElse folderMove.Ended Then Return
            folderMove.Ended = True
            _folderMoves.Remove(folderMove)
            If folderMove.Row Is Nothing Then Return
            EndGalleryRun(folderMove.Row)
            StatusText = ""
        End Sub

        ''' <summary>Haelt die laufenden Verschiebungen an und kehrt zurueck, wenn die begonnene Datei
        ''' ganz am Ziel ist und ihre Meldungen beantwortet sind. Danach muss das Fenster zugehen: es
        ''' beginnt keine Verschiebung mehr, ausser nach <see cref="AllowMovesAgain"/>.</summary>
        Friend Async Function StopMovesAsync() As Task
            _stopMoves = True
            For Each folderMove In _folderMoves.ToList()
                folderMove.Cancel()
            Next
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
