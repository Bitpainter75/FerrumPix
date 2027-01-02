Imports System
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>
    ''' EIN GEHALTENES ESC BEANTWORTET KEINEN ANDEREN DIALOG. Ruft ESC eine Rueckfrage auf, bliebe sie
    ''' sonst nicht stehen: die Wiederholung der Taste braeche sie gleich ab. Ebenso verbraucht ist ein
    ''' ESC, das im Dialog nur einen Zug oder ein Namensfeld geschlossen hat. Erst ein neuer Druck gilt.
    ''' Ausserhalb der Dialoge bleiben Wiederholungen, wie sie sind.
    ''' </summary>
    Partial Public Class MainWindow

        ''' <summary>Folgt ein Druck so schnell auf das Loslassen, ist es die Wiederholung einer
        ''' gehaltenen Taste, siehe DeleteRepeatPairMs.</summary>
        Private Const EscapeRepeatPairMs As Long = 50

        Private _escapeKeyHeld As Boolean
        ''' Wann ESC losgelassen wurde, 0 solange es unten ist.
        Private _escapeReleasedTick As Long
        ''' Der Dialog, in dem dieser Druck begonnen hat, Nothing ausserhalb jedes Dialogs.
        Private _escapePressDialog As Object
        ''' Dieser Druck hat im Dialog schon etwas geschlossen.
        Private _escapePressUsed As Boolean

        Private Sub InstallEscapeKeyHooks()
            Me.AddHandler(InputElement.KeyUpEvent, AddressOf OnEscapeKeyUp, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Das Loslassen in einem anderen Fenster kommt hier nicht an.
            AddHandler Deactivated, Sub(s, e) ReleaseEscapeKey()
        End Sub

        Private Sub OnEscapeKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Escape AndAlso _escapeKeyHeld Then _escapeReleasedTick = Math.Max(1L, Environment.TickCount64)
        End Sub

        Private Sub ReleaseEscapeKey()
            _escapeKeyHeld = False
            _escapeReleasedTick = 0
            _escapePressDialog = Nothing
            _escapePressUsed = False
        End Sub

        ''' <summary>ESC in einem Textfeld des Betrachters verlaesst nur das Feld, wie in den Zahlenfeldern
        ''' und im Suchfeld der Galerie; erst der naechste Druck gilt dem Betrachter. Eine offene
        ''' Vorschlagsliste schliesst vorher. True heisst: hier ist Schluss.</summary>
        Private Function LeavesViewerTextField(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Escape OrElse vm.CurrentMode <> AppMode.Viewer OrElse vm.Viewer Is Nothing OrElse
               Not PlatformShortcutService.IsTextFieldSource(e.Source) Then Return False
            _escapePressUsed = True
            If IsInOpenDropDown(e.Source) Then Return True
            Dim view As Control = Nothing
            If _modeViews.TryGetValue(vm.Viewer, view) Then
                view.Focus()
                InfoSidebarView.DiscardPersonName(e.Source)
            End If
            e.Handled = True
            Return True
        End Function

        ''' <summary>ESC beim Markieren eines Gesichts im Betrachter beendet nur das Markieren, im Fenster
        ''' und im Vollbild; erst der naechste Druck gilt dem Betrachter. True heisst: hier ist Schluss.</summary>
        Private Function EndsFaceMarking(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Escape OrElse vm.CurrentMode <> AppMode.Viewer OrElse vm.Viewer Is Nothing Then Return False
            Dim view As Control = Nothing
            If Not _modeViews.TryGetValue(vm.Viewer, view) Then Return False
            If Not If(TryCast(view, ViewerView)?.CancelFaceMark(), False) Then Return False
            _escapePressUsed = True
            e.Handled = True
            Return True
        End Function

        ''' <summary>Die Wiederholung eines ESC, das einem anderen Dialog galt oder schon verbraucht ist.
        ''' True heisst: verbraucht.</summary>
        Private Function SwallowsHeldEscape(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Escape Then Return False
            Dim dialog = If(vm.IsAppLocked, Nothing, vm.OpenDialogToken)
            Dim repeated = _escapeKeyHeld AndAlso
                (_escapeReleasedTick = 0 OrElse Environment.TickCount64 - _escapeReleasedTick <= EscapeRepeatPairMs)
            _escapeReleasedTick = 0
            If Not repeated Then
                _escapeKeyHeld = True
                _escapePressDialog = dialog
                _escapePressUsed = False
                Return False
            End If
            If Not _escapePressUsed AndAlso (dialog Is Nothing OrElse dialog Is _escapePressDialog) Then Return False
            e.Handled = True
            Return True
        End Function
    End Class
End Namespace
