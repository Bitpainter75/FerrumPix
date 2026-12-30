Imports System
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Eine Datei oder einen Ordner aus dem Dateimanager auf die Bildflaeche ziehen: der
    ''' Betrachter oeffnet die Datei und wechselt in ihren Ordner, ein Ordner geht in der Galerie auf
    ''' (MainWindowViewModel.OpenPathFromOutsideAsync). Es wird nichts kopiert; bei mehreren Eintraegen
    ''' zaehlt der erste, der sich oeffnen laesst.</summary>
    Partial Public Class ViewerView

        ''' <summary>Die drei Flaechen, auf denen das Bild steht: Fenster, Film und Vollbild. Sie liegen
        ''' nebeneinander im Baum, deshalb hat jede ihre Handler; AllowDrop vererbt sich an ihren Inhalt.</summary>
        Private Shared ReadOnly FileDropAreas As String() = {"ViewerImageArea", "VideoOverlay", "FullscreenViewport"}

        ''' <summary>Was der laufende Zug traegt, damit nicht jeder Zeigerbericht das Fenstersystem und
        ''' die Platte neu fragt. Gilt nur fuer genau diese Ziehlast.</summary>
        Private _readDragData As IDataTransfer
        Private _readDragPath As String

        Private Sub EnableFileDrop()
            For Each areaName In FileDropAreas
                Dim area = Me.FindControl(Of Grid)(areaName)
                If area Is Nothing Then Continue For
                DragDrop.SetAllowDrop(area, True)
                ' Auch das Betreten: ohne Antwort darauf gaelte dort, was die Quelle anbietet.
                area.AddHandler(DragDrop.DragEnterEvent, AddressOf OnFileDragOver)
                area.AddHandler(DragDrop.DragOverEvent, AddressOf OnFileDragOver)
                area.AddHandler(DragDrop.DragLeaveEvent, AddressOf OnFileDragLeave)
                area.AddHandler(DragDrop.DropEvent, AddressOf OnFileDrop)
            Next
        End Sub

        Private Function GetMainVm() As MainWindowViewModel
            Return TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
        End Function

        ''' <summary>Kommt der Zug ueberhaupt in Frage? Nicht der eigene (DragPayloadCache) und
        ''' nicht im Vergleich: dort setzt ein Bildwechsel das Bild in ein Feld, statt den Vergleich zu
        ''' verlassen.</summary>
        Private Function IsFileDragPossible(e As DragEventArgs) As Boolean
            Dim vm = GetVm()
            Return vm IsNot Nothing AndAlso Not vm.IsCompareMode AndAlso
                   Not DragPayloadCache.IsDragging AndAlso
                   e.DataTransfer IsNot Nothing AndAlso e.DataTransfer.Contains(DataFormat.File)
        End Function

        ''' <summary>Die Datei oder der Ordner, den der Zug oeffnen wuerde, oder Nothing. <paramref name="isUnread"/>:
        ''' die Last liest sich noch leer, X11 gibt sie oft erst beim Ablegen heraus.</summary>
        Private Function ReadDraggedPath(e As DragEventArgs, ByRef isUnread As Boolean) As String
            isUnread = False
            If ReferenceEquals(_readDragData, e.DataTransfer) Then Return _readDragPath
            Try
                Dim files = DragTrace.Measure("Dateiliste (Betrachter)", Function() e.DataTransfer.TryGetFiles(),
                                              Function(list) If(list Is Nothing, 0, list.Length))
                If files Is Nothing OrElse files.Length = 0 Then
                    isUnread = True
                    Return Nothing
                End If
                _readDragPath = MainWindowViewModel.FirstOpenablePath(ClipboardPathService.ToLocalPaths(files))
                _readDragData = e.DataTransfer
                Return _readDragPath
            Catch ex As Exception
                isUnread = True
                Return Nothing
            End Try
        End Function

        Private Sub ForgetDraggedPath()
            _readDragData = Nothing
            _readDragPath = Nothing
        End Sub

        Private Sub OnFileDragOver(sender As Object, e As DragEventArgs)
            Dim isUnread = False
            Dim accepted = IsFileDragPossible(e) AndAlso
                           (ReadDraggedPath(e, isUnread) IsNot Nothing OrElse isUnread) AndAlso
                           GetMainVm()?.AcceptsPathFromOutside()
            e.DragEffects = If(accepted, DragDropEffects.Copy, DragDropEffects.None)
            e.Handled = True
        End Sub

        Private Sub OnFileDragLeave(sender As Object, e As DragEventArgs)
            ForgetDraggedPath()
        End Sub

        Private Sub OnFileDrop(sender As Object, e As DragEventArgs)
            Dim isUnread = False
            Dim droppedPath = If(IsFileDragPossible(e), ReadDraggedPath(e, isUnread), Nothing)
            ForgetDraggedPath()
            e.DragEffects = DragDropEffects.None
            e.Handled = True
            Dim mainVm = GetMainVm()
            If droppedPath Is Nothing OrElse mainVm Is Nothing OrElse Not mainVm.AcceptsPathFromOutside() Then Return
            ' Kopieren heisst fuer die Quelle: was sie zieht, bleibt, wo es ist.
            e.DragEffects = DragDropEffects.Copy
            ' Erst nach dem Ablegen: der Dateimanager wartet bis dahin auf die Antwort.
            Dispatcher.UIThread.Post(
                Sub()
                    Dim ignored = mainVm.OpenPathFromOutsideAsync(droppedPath)
                End Sub)
        End Sub

    End Class

End Namespace
