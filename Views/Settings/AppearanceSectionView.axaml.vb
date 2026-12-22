Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Darstellung" der Einstellungen (Design und Farben, Schrift und
    ''' Skalierung), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class AppearanceSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
