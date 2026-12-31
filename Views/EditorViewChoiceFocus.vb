Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Threading
Imports Avalonia.VisualTree
Imports FerrumPix.ViewModels

Namespace Views

    ' Nach einer Wahl in einer Auswahlliste der Bearbeitungsspalte oder des Ebenenpanels geht die Tastatur zurueck an die
    ' Leinwand, oder an den Text, der gerade bearbeitet wird. Blieb sie in der Liste, stellte der
    ' naechste Buchstabe einen anderen Eintrag ein, und die LEERTASTE klappte sie wieder auf.
    '
    ' Die Stelle haengt an diesen beiden Bereichen und gilt damit fuer jede ComboBox darin: auch was in
    ' der aufgeklappten Liste geschieht, laeuft ueber sie. Nur eine Wahl gibt die Tastatur ab. ESC, TAB,
    ' ein Klick daneben, Blaettern in der geschlossenen Liste und Werte aus dem ViewModel tun es nicht.
    Partial Public Class EditorView

        ''' <summary>Der Text auf der Buehne hatte die Tastatur zuletzt, und seither war sie nur in der
        ''' Bearbeitungsspalte oder in einer Auswahlliste des Ebenenpanels. Dann gehoert sie nach der Wahl wieder ihm.</summary>
        Private _isTextEditingPaused As Boolean
        ''' <summary>Die offene Liste, in der gerade eine Taste oder ein Loslassen ankommt.</summary>
        Private _choiceInProgress As ComboBox

        Private Sub InstallChoiceFocusReturn()
            Me.AddHandler(InputElement.GotFocusEvent, AddressOf OnGotFocusTrackTextEditing,
                          RoutingStrategies.Bubble, handledEventsToo:=True)
            WatchChoicesIn(Me.FindControl(Of Border)("AdjustmentsPanelBorder"))
            WatchChoicesIn(Me.FindControl(Of LayersPanelView)("LayersPanel"))
        End Sub

        Private Sub WatchChoicesIn(panel As Control)
            If panel Is Nothing Then Return
            ' Im Tunnel ist die Liste noch offen, beim Aufsteigen hat die Wahl sie geschlossen.
            panel.AddHandler(InputElement.KeyDownEvent, AddressOf OnChoiceKeyTunnel, RoutingStrategies.Tunnel, handledEventsToo:=True)
            panel.AddHandler(InputElement.KeyDownEvent, AddressOf OnChoiceInputDone, RoutingStrategies.Bubble, handledEventsToo:=True)
            panel.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnChoicePointerTunnel, RoutingStrategies.Tunnel, handledEventsToo:=True)
            panel.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnChoiceInputDone, RoutingStrategies.Bubble, handledEventsToo:=True)
        End Sub

        Private Sub OnGotFocusTrackTextEditing(sender As Object, e As FocusChangedEventArgs)
            Dim focused = TryCast(e.Source, Control)
            If focused Is Nothing Then Return
            If focused Is Me.FindControl(Of TextBox)("TextOverlayEditor") Then
                _isTextEditingPaused = True
            ElseIf Not IsLogicallyWithin(focused, Me.FindControl(Of Border)("AdjustmentsPanelBorder")) AndAlso
                   Not IsListOfLayersPanel(focused) Then
                _isTextEditingPaused = False
            End If
        End Sub

        ''' <summary>Eine Auswahlliste des Ebenenpanels oder ihr Eintrag. Alles andere dort, etwa die
        ''' Ebenenliste, beendet das Schreiben auf der Buehne.</summary>
        Private Function IsListOfLayersPanel(focused As Control) As Boolean
            Dim list = If(TryCast(focused, ComboBox), TryCast(focused.Parent, ComboBox))
            Return list IsNot Nothing AndAlso IsLogicallyWithin(list, Me.FindControl(Of LayersPanelView)("LayersPanel"))
        End Function

        Private Sub OnChoiceKeyTunnel(sender As Object, e As KeyEventArgs)
            _choiceInProgress = If(e.Key = Key.Enter OrElse e.Key = Key.Space, OpenListOfItem(e.Source), Nothing)
        End Sub

        Private Sub OnChoicePointerTunnel(sender As Object, e As PointerReleasedEventArgs)
            _choiceInProgress = OpenListOfItem(e.Source)
        End Sub

        Private Sub OnChoiceInputDone(sender As Object, e As RoutedEventArgs)
            Dim list = _choiceInProgress
            _choiceInProgress = Nothing
            If list Is Nothing OrElse list.IsDropDownOpen OrElse Not e.Handled Then Return
            ' Erst nach dem Ereignis: das zugehende Popup reicht den Fokus selbst noch weiter, und bei
            ' Stift und Beruehrung setzt Avalonia ihn erst mit dem Abheben.
            Dispatcher.UIThread.Post(Sub() ReturnKeyboardAfterChoice(list))
        End Sub

        Private Sub ReturnKeyboardAfterChoice(list As ComboBox)
            If list.IsDropDownOpen OrElse Not Me.IsEffectivelyVisible Then Return
            Dim top = TopLevel.GetTopLevel(Me)
            If top Is Nothing Then Return
            ' Hat die Wahl einen Dialog geoeffnet oder den Fokus selbst weitergegeben, bleibt es dabei.
            Dim host = TryCast(top.DataContext, MainWindowViewModel)
            If host IsNot Nothing AndAlso host.IsDialogOpen Then Return
            Dim focused = TryCast(top.FocusManager?.GetFocusedElement(), Control)
            If focused IsNot Nothing AndAlso Not IsLogicallyWithin(focused, list) Then Return

            Dim textEditor = Me.FindControl(Of TextBox)("TextOverlayEditor")
            If _isTextEditingPaused AndAlso textEditor IsNot Nothing AndAlso textEditor.IsEffectivelyVisible Then
                textEditor.Focus()
            Else
                Me.Focus()
            End If
        End Sub

        ''' <summary>Die offene Auswahlliste, zu deren Eintrag das Ereignis gehoert, sonst Nothing.</summary>
        Private Shared Function OpenListOfItem(source As Object) As ComboBox
            Dim item = TryCast(source, Visual)?.FindAncestorOfType(Of ComboBoxItem)(includeSelf:=True)
            Dim list = TryCast(item?.Parent, ComboBox)
            Return If(list IsNot Nothing AndAlso list.IsDropDownOpen, list, Nothing)
        End Function

        ''' <summary>Ueber die logischen Eltern: der sichtbare Baum einer aufgeklappten Liste endet an
        ''' ihrem eigenen Fenster.</summary>
        Private Shared Function IsLogicallyWithin(element As Control, container As Control) As Boolean
            Dim current As StyledElement = element
            While current IsNot Nothing
                If current Is container Then Return True
                current = current.Parent
            End While
            Return False
        End Function

    End Class

End Namespace
