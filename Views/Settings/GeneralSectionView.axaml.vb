Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Allgemein" der Einstellungen (Start, Sprache und Datum, Löschen und
    ''' Dateizugriff), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class GeneralSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Private Sub OnBrowseGalleryStartupFolderClick(sender As Object, e As RoutedEventArgs)
            Owner?.OnBrowseGalleryStartupFolderClick(sender, e)
        End Sub
    End Class

End Namespace
