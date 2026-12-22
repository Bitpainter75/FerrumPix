Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Schriften und gespeicherte Anpassungen" der Einstellungen (Kategorie
    ''' "KI und Ressourcen"), siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class ResourcesSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
