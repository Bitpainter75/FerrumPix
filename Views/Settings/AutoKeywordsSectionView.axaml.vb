Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Automatische KI-Stichwörter" der Einstellungen (Kategorie "KI und
    ''' Ressourcen"), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class AutoKeywordsSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
