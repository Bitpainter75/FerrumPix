Imports System
Imports System.Globalization
Imports System.Threading
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace ViewModels

    ' Der Fortschritt in der Statuszeile, waehrend die Begleitdateien vieler Bilder geschrieben werden
    ' (CatalogFileBatch). Er erscheint erst nach einer Viertelsekunde, damit nichts aufblitzt. Was solange
    ' gemeldet wird (jede geschriebene Datei loest einen Ordnerabgleich aus), steht danach da.

    Partial Public Class GalleryViewModel

        Private Const MarkProgressDelayMs As Long = 250
        Private Const MarkProgressStepMs As Long = 100

        ''' <summary>1, solange <see cref="ShowMarkProgress"/> eingereiht ist.</summary>
        Private _markProgressPosted As Integer

        ' Nur auf dem Oberflaechenfaden.
        Private _markProgressStarted As Long
        Private _markProgressShownAt As Long
        Private _markProgressText As String
        Private _statusAfterMarkProgress As String

        Friend Shared Function MarkProgressText(done As Integer, total As Integer) As String
            Return String.Format(CultureInfo.CurrentCulture, LocalizationService.T("Angaben werden geschrieben: {0} von {1}"), done, total)
        End Function

        ''' <summary>Steht der Fortschritt da, kommt eine andere Meldung erst nach ihm.</summary>
        Private Function ParkedDuringMarkProgress(value As String) As Boolean
            If _markProgressText Is Nothing OrElse _searchRunRow IsNot Nothing OrElse
               String.Equals(value, _markProgressText, StringComparison.Ordinal) Then Return False
            _statusAfterMarkProgress = value
            Return True
        End Function

        Private Sub OnMarkFilesProgress(done As Integer, total As Integer)
            If Interlocked.Exchange(_markProgressPosted, 1) <> 0 Then Return
            Dispatcher.UIThread.Post(AddressOf ShowMarkProgress, DispatcherPriority.Background)
        End Sub

        Private Sub ShowMarkProgress()
            Interlocked.Exchange(_markProgressPosted, 0)
            ' Den Stand frisch lesen: die Meldungen kommen von mehreren Faeden, und eine aeltere kann nach der
            ' letzten eintreffen. Sie liesse den Fortschritt sonst stehen.
            Dim progress = CatalogFileBatch.Progress
            If progress.Total = 0 OrElse _searchRunRow IsNot Nothing Then
                Dim wasShown = _markProgressText IsNot Nothing
                _markProgressText = Nothing
                _markProgressStarted = 0
                If wasShown Then StatusText = _statusAfterMarkProgress
                Return
            End If
            Dim now = Environment.TickCount64
            If _markProgressStarted = 0 Then _markProgressStarted = now
            If now - _markProgressStarted < MarkProgressDelayMs Then Return
            If _markProgressText IsNot Nothing AndAlso now - _markProgressShownAt < MarkProgressStepMs Then Return
            If _markProgressText Is Nothing Then _statusAfterMarkProgress = StatusText
            _markProgressText = MarkProgressText(progress.Done, progress.Total)
            _markProgressShownAt = now
            StatusText = _markProgressText
        End Sub

    End Class

End Namespace
