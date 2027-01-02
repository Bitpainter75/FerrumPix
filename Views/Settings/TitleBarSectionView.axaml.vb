Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt „Titelleiste" der Einstellungen, siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class TitleBarSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
