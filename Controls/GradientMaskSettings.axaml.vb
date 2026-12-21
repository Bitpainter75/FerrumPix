Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Controls

    ''' <summary>Die Regler des bedienten Verlaufs einer Maske (Uebergang, Stauchung, Winkel, Umkehren),
    ''' gemeinsam fuer den Editor und die Arbeitsflaeche zum Zusammenfuegen; gebunden an gleichnamige
    ''' Eigenschaften des DataContext.</summary>
    Public Class GradientMaskSettings
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

End Namespace
