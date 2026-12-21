Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Markup.Xaml
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Die Arbeitsflaeche zum Zusammenfuegen (<see cref="MergeViewModel"/>). Behalten wie
    ''' jede Modusansicht; der Fokus kommt beim Betreten, damit ESC und die Pfeiltasten wirken.</summary>
    Public Class MergeView
        Inherits UserControl
        Implements IModeView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AddHandler Me.AttachedToVisualTree, Sub(s, e) Avalonia.Threading.Dispatcher.UIThread.Post(Sub() Me.Focus())
        End Sub

        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            Avalonia.Threading.Dispatcher.UIThread.Post(Sub() Me.Focus())
        End Sub

        Private ReadOnly Property Vm As MergeViewModel
            Get
                Return TryCast(DataContext, MergeViewModel)
            End Get
        End Property

        ''' <summary>ESC fuehrt zurueck (mit Rueckfrage bei laufendem Auftrag oder ungespeichertem
        ''' Ergebnis); BILD HOCH und BILD RUNTER waehlen die vorige oder naechste Aufnahme.</summary>
        Private Sub OnMergeKeyDown(sender As Object, e As KeyEventArgs)
            Dim model = Vm
            If model Is Nothing Then Return
            Select Case e.Key
                Case Key.Escape
                    model.BackCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.PageDown
                    If model.IsIdle Then model.SelectNeighborShot(1)
                    e.Handled = True
                Case Key.PageUp
                    If model.IsIdle Then model.SelectNeighborShot(-1)
                    e.Handled = True
                Case Key.O
                    ' O schaltet die Karte, SHIFT+O die zweite Ebene (Schaerfe bzw. Geistermaske).
                    If e.KeyModifiers = KeyModifiers.Shift Then
                        model.ToggleSecondOverlayCommand.Execute(Nothing)
                        e.Handled = True
                    ElseIf e.KeyModifiers = KeyModifiers.None Then
                        model.ToggleOriginOverlayCommand.Execute(Nothing)
                        e.Handled = True
                    End If
            End Select
        End Sub

        ''' <summary>STRG und Mausrad ueber der Buehne blaettern durch die Aufnahmen, ohne die Hand vom
        ''' Bild zu nehmen. Ohne STRG bleibt das Rad frei fuer einen spaeteren Zoom.</summary>
        Private Sub OnStageWheel(sender As Object, e As PointerWheelEventArgs)
            Dim model = Vm
            If model Is Nothing OrElse Not model.IsIdle Then Return
            If Not e.KeyModifiers.HasFlag(KeyModifiers.Control) Then Return
            If e.Delta.Y = 0 Then Return
            model.SelectNeighborShot(If(e.Delta.Y < 0, 1, -1))
            e.Handled = True
        End Sub

    End Class

End Namespace
