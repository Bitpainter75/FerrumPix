Imports System
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports FerrumPix.Services

Namespace Views

    ''' <summary>
    ''' EINE GEHALTENE MARKIERUNGSTASTE GILT EINMAL. Verwerfen, Sterne, Etikett und Favorit nehmen beim
    ''' zweiten Druck zurueck, was der erste gesetzt hat; mit der Wiederholung der Taste hinge das
    ''' Ergebnis davon ab, wie lange sie unten bleibt. Mit dem Weitergehen nach dem Bewerten bekaeme
    ''' ausserdem jedes folgende Bild dieselbe Markierung. Erst ein neuer Druck gilt.
    ''' </summary>
    Partial Public Class MainWindow

        ''' <summary>Folgt ein Druck so schnell auf das Loslassen, ist es die Wiederholung einer
        ''' gehaltenen Taste, siehe DeleteRepeatPairMs.</summary>
        Private Const MarkRepeatPairMs As Long = 50

        ''' Die Taste, die zuletzt markiert hat und noch unten ist, sonst Key.None.
        Private _heldMarkKey As Key = Key.None
        ''' Wann sie losgelassen wurde, 0 solange sie unten ist.
        Private _markReleasedTick As Long

        Private Sub InstallMarkKeyHooks()
            Me.AddHandler(InputElement.KeyUpEvent, AddressOf OnMarkKeyUp, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Das Loslassen in einem anderen Fenster kommt hier nicht an.
            AddHandler Deactivated, Sub(s, e) RememberMarkKey(Key.None)
        End Sub

        Private Sub OnMarkKeyUp(sender As Object, e As KeyEventArgs)
            If _heldMarkKey <> Key.None AndAlso e.Key = _heldMarkKey Then _markReleasedTick = Math.Max(1L, Environment.TickCount64)
        End Sub

        Private Sub RememberMarkKey(pressed As Key)
            _heldMarkKey = pressed
            _markReleasedTick = 0
        End Sub

        ''' <summary>Die Wiederholung einer gehaltenen Markierungstaste. True heisst: verbraucht. Ein
        ''' Textfeld behaelt seine Wiederholungen.</summary>
        Private Function SwallowsHeldMark(e As KeyEventArgs) As Boolean
            If _heldMarkKey = Key.None OrElse e.Key <> _heldMarkKey Then Return False
            If _markReleasedTick <> 0 AndAlso Environment.TickCount64 - _markReleasedTick > MarkRepeatPairMs Then
                RememberMarkKey(Key.None)
                Return False
            End If
            _markReleasedTick = 0
            If PlatformShortcutService.IsTextFieldSource(e.Source) Then Return False
            e.Handled = True
            Return True
        End Function
    End Class
End Namespace
