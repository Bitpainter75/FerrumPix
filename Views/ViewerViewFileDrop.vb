Imports System
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Eine Datei aus dem Dateimanager auf die Bildflaeche ziehen: der Betrachter oeffnet sie
    ''' und wechselt in ihren Ordner (MainWindowViewModel.OpenFileFromOutsideAsync). Es wird nichts
    ''' kopiert; bei mehreren Dateien zaehlt die erste, die er zeigen kann.</summary>
    Partial Public Class ViewerView

        ''' <summary>Die drei Flaechen, auf denen das Bild steht: Fenster, Film und Vollbild. Sie liegen
        ''' nebeneinander im Baum, deshalb hat jede ihre Handler; AllowDrop vererbt sich an ihren Inhalt.</summary>
        Private Shared ReadOnly FileDropAreas As String() = {"ViewerImageArea", "VideoOverlay", "FullscreenViewport"}

        ''' <summary>Was der laufende Zug traegt, damit nicht jeder Zeigerbericht das Fenstersystem und
        ''' die Platte neu fragt. Gilt nur fuer genau diese Ziehlast.</summary>
        Private _readDragData As IDataTransfer
        Private _readDragFile As String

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

        ''' <summary>Die Datei, die der Zug oeffnen wuerde, oder Nothing. <paramref name="isUnread"/>:
        ''' die Last liest sich noch leer, X11 gibt sie oft erst beim Ablegen heraus.</summary>
        Private Function ReadDraggedFile(e As DragEventArgs, ByRef isUnread As Boolean) As String
            isUnread = False
            If ReferenceEquals(_readDragData, e.DataTransfer) Then Return _readDragFile
            Try
                Dim files = DragTrace.Measure("Dateiliste (Betrachter)", Function() e.DataTransfer.TryGetFiles(),
                                              Function(list) If(list Is Nothing, 0, list.Length))
                If files Is Nothing OrElse files.Length = 0 Then
                    isUnread = True
                    Return Nothing
                End If
                _readDragFile = MainWindowViewModel.FirstOpenableFile(ClipboardPathService.ToLocalPaths(files))
                _readDragData = e.DataTransfer
                Return _readDragFile
            Catch ex As Exception
                isUnread = True
                Return Nothing
            End Try
        End Function

        Private Sub ForgetDraggedFile()
            _readDragData = Nothing
            _readDragFile = Nothing
        End Sub

        Private Sub OnFileDragOver(sender As Object, e As DragEventArgs)
            Dim isUnread = False
            Dim accepted = IsFileDragPossible(e) AndAlso
                           (ReadDraggedFile(e, isUnread) IsNot Nothing OrElse isUnread) AndAlso
                           GetMainVm()?.AcceptsFileFromOutside()
            e.DragEffects = If(accepted, DragDropEffects.Copy, DragDropEffects.None)
            e.Handled = True
        End Sub

        Private Sub OnFileDragLeave(sender As Object, e As DragEventArgs)
            ForgetDraggedFile()
        End Sub

        Private Sub OnFileDrop(sender As Object, e As DragEventArgs)
            Dim isUnread = False
            Dim filePath = If(IsFileDragPossible(e), ReadDraggedFile(e, isUnread), Nothing)
            ForgetDraggedFile()
            e.DragEffects = DragDropEffects.None
            e.Handled = True
            Dim mainVm = GetMainVm()
            If filePath Is Nothing OrElse mainVm Is Nothing OrElse Not mainVm.AcceptsFileFromOutside() Then Return
            ' Kopieren heisst fuer die Quelle: ihre Datei bleibt, wo sie ist.
            e.DragEffects = DragDropEffects.Copy
            ' Erst nach dem Ablegen: der Dateimanager wartet bis dahin auf die Antwort.
            Dispatcher.UIThread.Post(
                Sub()
                    Dim ignored = mainVm.OpenFileFromOutsideAsync(filePath)
                End Sub)
        End Sub

    End Class

End Namespace
