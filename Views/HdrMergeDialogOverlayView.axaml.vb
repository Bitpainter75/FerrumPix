Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Der Dialog "Zu HDR zusammenfügen" der Galerie (GalleryViewModelHdrMerge.vb). Er
    ''' entsteht erst beim ersten Öffnen, wie die Collage.</summary>
    Public Class HdrMergeDialogOverlayView
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Private Sub OnMergeClick(sender As Object, e As RoutedEventArgs)
            TryCast(DataContext, GalleryViewModel)?.StartHdrMerge()
            e.Handled = True
        End Sub

        Private Sub OnCancelClick(sender As Object, e As RoutedEventArgs)
            TryCast(DataContext, GalleryViewModel)?.CloseHdrMergeDialog()
            e.Handled = True
        End Sub

    End Class

End Namespace
