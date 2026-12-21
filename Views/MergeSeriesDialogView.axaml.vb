Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Views

    Public Class MergeSeriesDialogView
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        ''' <summary>Die Zeilen der Vorschau entstehen spaet; ihr Haken "Neue Reihe" wird beim Einhaengen uebersetzt.</summary>
        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As Avalonia.VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Avalonia.Visual)
            If itemRoot IsNot Nothing Then FerrumPix.Services.LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

    End Class

End Namespace
