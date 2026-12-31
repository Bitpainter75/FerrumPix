Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Controls.EditorPanels

    Public Class SelectionPanel
        Inherits UserControl

        ''' <summary>Motiv und Hintergrund sind ohne Modell-Laufzeit grau; ihr Hinweis nennt dann den
        ''' Grund statt der Funktion. Mit Laufzeit bleibt der Text aus dem Markup.</summary>
        Protected Overrides Sub OnAttachedToVisualTree(e As Avalonia.VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            If AiModelService.RuntimeAvailable Then Return
            For Each buttonName In {"SelectSubjectButton", "SelectBackgroundButton"}
                ToolTip.SetTip(Me.FindControl(Of Button)(buttonName), EditorViewModel.MissingRuntimeHint)
            Next
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
