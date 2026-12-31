Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports FerrumPix.ViewModels

Namespace Views

    Public Class BatchRenameDialogView
        Inherits UserControl

        ''' Der geöffnete Dialog, in dem der Anwender den Cursor selbst gesetzt hat, sonst Nothing. Ohne
        ''' sein Zutun steht der Cursor am Anfang, und dort will den Platzhalter niemand. Die Ansicht
        ''' wird wiederverwendet, deshalb zählt nur der Dialog, der gerade offen ist.
        Private _caretPlacedIn As Object

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            Dim box = Me.FindControl(Of TextBox)("PatternTextBox")
            If box Is Nothing Then Return
            box.AddHandler(InputElement.PointerPressedEvent, Sub(s, e) _caretPlacedIn = CurrentDialog(), RoutingStrategies.Tunnel, handledEventsToo:=True)
            box.AddHandler(InputElement.TextInputEvent, Sub(s, e) _caretPlacedIn = CurrentDialog(), RoutingStrategies.Tunnel, handledEventsToo:=True)
            box.AddHandler(InputElement.KeyDownEvent, AddressOf OnPatternKeyDown, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' TAB markiert den ganzen Text, und beim Verlassen springt der Cursor damit an den Anfang.
            box.AddHandler(InputElement.GotFocusEvent,
                           Sub(s, e) If e.NavigationMethod = NavigationMethod.Tab Then _caretPlacedIn = Nothing,
                           RoutingStrategies.Bubble, handledEventsToo:=True)
        End Sub

        Private Function CurrentDialog() As Object
            Return TryCast(DataContext, MainWindowViewModel)?.OpenDialogToken
        End Function

        ''' TAB und Zusatztasten allein setzen keinen Cursor.
        Private Sub OnPatternKeyDown(sender As Object, e As KeyEventArgs)
            Select Case e.Key
                Case Key.Tab, Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.RightCtrl,
                     Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin
                Case Else
                    _caretPlacedIn = CurrentDialog()
            End Select
        End Sub

        ''' Fügt den Platzhalter des geklickten Chips an der Cursorposition der Namensvorlage ein
        ''' (Klick-Auswahl statt Hilfetext) und setzt den Cursor dahinter. Hat der Anwender keinen
        ''' Cursor gesetzt, kommt der Platzhalter ans Ende.
        Private Sub OnInsertPlaceholder(sender As Object, e As RoutedEventArgs)
            Dim chip = TryCast(sender, Button)
            Dim box = Me.FindControl(Of TextBox)("PatternTextBox")
            If chip Is Nothing OrElse box Is Nothing Then Return
            Dim placeholder = TryCast(chip.Tag, String)
            If String.IsNullOrEmpty(placeholder) Then Return

            Dim text = If(box.Text, "")
            Dim caretPlaced = _caretPlacedIn IsNot Nothing AndAlso _caretPlacedIn Is CurrentDialog()
            Dim caret = If(caretPlaced, Math.Max(0, Math.Min(box.CaretIndex, text.Length)), text.Length)
            box.Text = text.Substring(0, caret) & placeholder & text.Substring(caret)
            box.CaretIndex = caret + placeholder.Length
            box.Focus()
            _caretPlacedIn = CurrentDialog()
        End Sub
    End Class

End Namespace
