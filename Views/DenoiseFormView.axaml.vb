Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Das Entrauschen-Formular der Stapeldialoge, siehe DenoiseFormView.axaml.</summary>
    Public Class DenoiseFormView
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Private _isCompact As Boolean

        ''' <summary>Kurze Fassung fuer ein schmales Panel, das Ueberschrift und Schalter selbst traegt: ohne
        ''' die Beschriftung der Art und ohne die beiden erklaerenden Absaetze.</summary>
        Public Property IsCompact As Boolean
            Get
                Return _isCompact
            End Get
            Set(value As Boolean)
                _isCompact = value
                If Not value Then Return
                For Each partName In {"ModeLabel", "PathHint", "DurationHint"}
                    Dim part = Me.FindControl(Of Control)(partName)
                    If part IsNot Nothing Then part.Opacity = 0 : part.MaxHeight = 0 : part.MaxWidth = 0
                Next
                Dim form = Me.FindControl(Of Grid)("FormGrid")
                If form IsNot Nothing Then form.RowSpacing = 4
            End Set
        End Property

        Private Sub OnDenoiseModeClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            ' Die Stapeldialoge und die Arbeitsflaeche zum Zusammenfuegen tragen dasselbe Formular.
            Dim vm = TryCast(DataContext, IDenoiseFormHost)
            If button Is Nothing OrElse vm Is Nothing Then Return
            vm.SetDialogBatchDenoiseMode(TryCast(button.Tag, String))
            e.Handled = True
        End Sub

    End Class

End Namespace
