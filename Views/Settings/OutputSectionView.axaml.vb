Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt der Kategorie "Import, Speichern und Export": Importziele und
    ''' Dateinamen, Format und Qualität, Speichern und Originale, Ausgabeziele und Dateinamen, Text
    ''' aus Photoshop-Dateien. Siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class OutputSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Private Sub OnBrowseImportTargetClick(sender As Object, e As RoutedEventArgs)
            Owner?.OnBrowseImportTargetClick(sender, e)
        End Sub

        ''' <summary>Dieselbe Mechanik wie beim Import: die Zeilen beider Listen sind
        ''' ImportTargetRow.</summary>
        Private Sub OnBrowseSaveAsFolderClick(sender As Object, e As RoutedEventArgs)
            Owner?.OnBrowseImportTargetClick(sender, e)
        End Sub

        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As Avalonia.VisualTreeAttachmentEventArgs)
            Owner?.OnLocalizedItemAttachedToVisualTree(sender, e)
        End Sub
    End Class

End Namespace
