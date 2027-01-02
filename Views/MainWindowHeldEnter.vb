Imports System
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>
    ''' EIN GEHALTENES ENTER GILT NUR DORT, WO ES GEDRUECKT WURDE. Schliesst es einen Dialog und geht
    ''' danach der naechste auf, beantwortet die Wiederholung der Taste ihn nicht: sonst ueberspraenge
    ''' ENTER auf "Ueberspringen" eine Datei und ueberschriebe alle folgenden. Erst ein neuer Druck
    ''' gilt. Dieselbe Regel haelt die Wiederholung aus der Ansicht hinter einem geschlossenen Dialog.
    ''' </summary>
    Partial Public Class MainWindow

        ''' <summary>Folgt ein Druck so schnell auf das Loslassen, ist es die Wiederholung einer
        ''' gehaltenen Taste, siehe DeleteRepeatPairMs.</summary>
        Private Const EnterRepeatPairMs As Long = 50

        Private Shared ReadOnly LockedEnterTarget As New Object()
        Private Shared ReadOnly PrintEnterTarget As New Object()
        Private Shared ReadOnly NewDocumentEnterTarget As New Object()
        Private Shared ReadOnly BusyEnterTarget As New Object()

        Private _enterKeyHeld As Boolean
        ''' Wann ENTER losgelassen wurde, 0 solange es unten ist.
        Private _enterReleasedTick As Long
        ''' Der Dialog, in dem dieser Druck begonnen hat, Nothing ausserhalb jedes Dialogs.
        Private _enterPressTarget As Object

        Private Sub InstallEnterKeyHooks()
            Me.AddHandler(InputElement.KeyUpEvent, AddressOf OnEnterKeyUp, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Das Loslassen in einem anderen Fenster kommt hier nicht an.
            AddHandler Deactivated, Sub(s, e) ReleaseEnterKey()
        End Sub

        Private Sub OnEnterKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Enter AndAlso _enterKeyHeld Then _enterReleasedTick = Math.Max(1L, Environment.TickCount64)
        End Sub

        Private Sub ReleaseEnterKey()
            _enterKeyHeld = False
            _enterReleasedTick = 0
            _enterPressTarget = Nothing
        End Sub

        ''' <summary>Wem ENTER gerade gehoert. Jedes Oeffnen eines Dialogs ist ein eigenes Ziel, auch
        ''' wenn die Art dieselbe bleibt.</summary>
        Private Shared Function CurrentEnterTarget(vm As MainWindowViewModel) As Object
            If vm.IsAppLocked Then Return LockedEnterTarget
            If vm.IsDialogOpen Then Return vm.OpenDialogToken
            If vm.IsPrintDialogOpen Then Return PrintEnterTarget
            If IsBusyOverlayInFront(vm) Then Return BusyEnterTarget
            If vm.CurrentMode = AppMode.Editor AndAlso vm.Editor IsNot Nothing AndAlso
               vm.Editor.IsNewDocumentDialogOpen Then Return NewDocumentEnterTarget
            Return Nothing
        End Function

        ''' <summary>Die Wiederholung eines ENTER, das woanders gedrueckt wurde. True heisst:
        ''' verbraucht. Innerhalb desselben Dialogs und innerhalb der Ansicht bleiben Wiederholungen,
        ''' wie sie sind.</summary>
        Private Function SwallowsHeldEnter(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Enter Then Return False
            Dim target = CurrentEnterTarget(vm)
            Dim repeated = _enterKeyHeld AndAlso
                (_enterReleasedTick = 0 OrElse Environment.TickCount64 - _enterReleasedTick <= EnterRepeatPairMs)
            _enterReleasedTick = 0
            If Not repeated Then
                _enterKeyHeld = True
                _enterPressTarget = target
                Return False
            End If
            If target Is _enterPressTarget Then Return False
            e.Handled = True
            Return True
        End Function
    End Class
End Namespace
