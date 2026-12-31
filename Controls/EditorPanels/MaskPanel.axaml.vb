Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Controls.EditorPanels

    ''' <summary>Werkzeugpanel „Maske": Pinsel und die beiden gerechneten Verläufe. Reine
    ''' Bindungs-View - die Geometrie der Verläufe liegt im EditorViewModel.</summary>
    Public Class MaskPanel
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

        ''' <summary>Inhalte aus einem DataTemplate entstehen oft erst NACH dem Sprachdurchlauf
        ''' ueber das Fenster. Jedes neu materialisierte Element uebersetzt deshalb seinen eigenen
        ''' Teilbaum - ueber BEIDE Baeume, siehe
        ''' <see cref="LocalizationService.ApplyToMaterialized"/>.</summary>
        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As Avalonia.VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Avalonia.Visual)
            If itemRoot IsNot Nothing Then FerrumPix.Services.LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
