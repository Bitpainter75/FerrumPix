Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt "Leistung und Speicher" der Einstellungen, siehe
    ''' <see cref="SettingsSectionView"/>.</summary>
    Public Class PerformanceSectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Private Sub OnChooseDataFolderClick(sender As Object, e As RoutedEventArgs)
            Owner?.OnChooseDataFolderClick(sender, e)
        End Sub
    End Class

End Namespace
