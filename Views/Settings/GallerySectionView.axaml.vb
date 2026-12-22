Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Galerie" der Einstellungen (Ordner und Inhalte, Anordnung und
    ''' Beschriftung), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class GallerySectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
