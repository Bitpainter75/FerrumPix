Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Maus, Trackpad und Stift" der Einstellungen (Kategorie "Darstellung und
    ''' Arbeitsbereich"), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class InputSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
