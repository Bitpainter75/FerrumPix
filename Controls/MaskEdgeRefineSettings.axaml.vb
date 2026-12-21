Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Controls

    ''' <summary>Der Regler "Kante verfeinern" einer Maske, gemeinsam fuer den Editor und die
    ''' Arbeitsflaeche zum Zusammenfuegen; gebunden an ShowMaskEdgeRefine und MaskEdgeRefine.</summary>
    Public Class MaskEdgeRefineSettings
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
