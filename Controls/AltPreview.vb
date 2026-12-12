Imports System
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Controls

    ''' <summary>ALT ueber einem Regler zeigt statt des Fotos, wo er wirkt. Im XAML
    ''' <c>icons:AltPreview.Target="Exposure"</c> auf den Regler setzen; was der Name zeigt, steht in
    ''' <see cref="EditorViewModel.BeginAltPreview"/>. EINE Geste fuer alle Regler, vom Maskieren der
    ''' Schaerfe bis zur Farbgradierung.
    '''
    ''' BEDINGUNG IST DER ZEIGER AUF DEM REGLER, nicht der Zug. Auf vielen Schreibtischen von Linux
    ''' ist ALT plus Ziehen die Geste des FENSTERVERWALTERS zum Verschieben von Fenstern: er faengt sie
    ''' ab, und in der Anwendung kommt kein Zeigerereignis mehr an (Nutzerbefund, "klappt nicht").
    ''' Eine gedrueckte Taste allein nimmt kein Fensterverwalter weg.
    '''
    ''' ZWEI GESTEN AUF DERSELBEN TASTE, und die Anwendung merkt selbst, welche gemeint war:
    ''' GEHALTEN (gezogen, oder laenger als <see cref="TapLimitMs"/> unten) endet die Ansicht mit dem
    ''' Loslassen, wie im Referenzprogramm. ANGETIPPT bleibt sie stehen, damit der Regler auch dort
    ''' unter ihr zu ziehen ist, wo ALT plus Ziehen dem Fensterverwalter gehoert; ein zweites Tippen
    ''' oder das Verlassen des Reglers nimmt sie weg.
    '''
    ''' Ohne Zeiger auf einem solchen Regler haengt nichts am Fenster: die Tasten werden erst beim
    ''' Betreten angemeldet und beim Verlassen abgemeldet.</summary>
    Public NotInheritable Class AltPreview

        ''' <summary>Kuerzer gehalten gilt ALT als angetippt.</summary>
        Friend Const TapLimitMs As Long = 400

        Public Shared ReadOnly TargetProperty As AttachedProperty(Of String) =
            AvaloniaProperty.RegisterAttached(Of AltPreview, Control, String)("Target")

        Private Shared ReadOnly GestureProperty As AttachedProperty(Of AltPreview) =
            AvaloniaProperty.RegisterAttached(Of AltPreview, Control, AltPreview)("Gesture")

        Public Shared Function GetTarget(control As Control) As String
            Return control.GetValue(TargetProperty)
        End Function

        Public Shared Sub SetTarget(control As Control, value As String)
            control.SetValue(TargetProperty, value)
        End Sub

        Shared Sub New()
            TargetProperty.Changed.AddClassHandler(Of Control)(
                Sub(control, e)
                    If control.GetValue(GestureProperty) Is Nothing Then control.SetValue(GestureProperty, New AltPreview(control))
                End Sub)
        End Sub

        Private ReadOnly _control As Control
        Private _hovered As Boolean
        Private _dragging As Boolean
        ''' <summary>Liegt ALT gerade unten? Gegen die Tastenwiederholung, und als Bezug fuer
        ''' <see cref="_draggedWhileAlt"/>.</summary>
        Private _altHeld As Boolean
        Private _altPressedAt As Long
        ''' <summary>Meldet die gehaltene Taste sich auch in den Zeigerereignissen? ALT GR tut das je
        ''' nach Belegung nicht; nur wenn ja, sagt ihr Fehlen dort, dass sie oben ist.</summary>
        Private _altInPointerEvents As Boolean
        ''' <summary>Wurde waehrend dieser gedrueckten Taste am Regler gezogen?</summary>
        Private _draggedWhileAlt As Boolean
        Private _keyHost As TopLevel

        Private Sub New(control As Control)
            _control = control
            ' HANDLEDEVENTSTOO ist Pflicht: der RoundSlider setzt Handled auf jedem Zeigerereignis.
            ' ALLE DREI STRATEGIEN, denn ein Handler greift nur, wenn seine Strategie zu der des
            ' Ereignisses passt: PointerEntered und PointerExited sind in Avalonia DIRECT registriert,
            ' die uebrigen Tunnel|Bubble.
            Const everyRoute As RoutingStrategies =
                RoutingStrategies.Direct Or RoutingStrategies.Tunnel Or RoutingStrategies.Bubble
            control.AddHandler(InputElement.PointerEnteredEvent, AddressOf OnPointerEntered, everyRoute, handledEventsToo:=True)
            control.AddHandler(InputElement.PointerExitedEvent, AddressOf OnPointerExited, everyRoute, handledEventsToo:=True)
            control.AddHandler(InputElement.PointerPressedEvent, AddressOf OnPointerPressed, everyRoute, handledEventsToo:=True)
            control.AddHandler(InputElement.PointerMovedEvent, AddressOf OnPointerMoved, everyRoute, handledEventsToo:=True)
            control.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnPointerReleased, everyRoute, handledEventsToo:=True)
            control.AddHandler(InputElement.PointerCaptureLostEvent, AddressOf OnCaptureLost, everyRoute, handledEventsToo:=True)
            AddHandler control.DetachedFromVisualTree, Sub(sender, e) Leave()
        End Sub

        Private ReadOnly Property Editor As EditorViewModel
            Get
                Return TryCast(_control.DataContext, EditorViewModel)
            End Get
        End Property

        Private Sub Begin()
            Dim vm = Editor
            If vm Is Nothing Then
                ' Ohne Editor haengt die Geste an nichts, und das sieht von aussen aus wie eine Taste,
                ' die nicht ankommt.
                DiagnosticLogService.LogAlways("Editor.AltVorschau", "Geste ohne Editor am DataContext: " & TypeName(_control.DataContext))
                Return
            End If
            vm.BeginAltPreview(GetTarget(_control))
        End Sub

        Private Sub Finish()
            ' Nur die eigene Ansicht: ein Regler, der nie eine gezeigt hat, beendet keine fremde.
            Dim vm = Editor
            If vm IsNot Nothing AndAlso vm.IsAltPreviewWanted(GetTarget(_control)) Then vm.EndAltPreview()
        End Sub

        ' ── Tasten: nur solange der Zeiger auf dem Regler steht oder daran zieht ──

        Private Sub WatchKeys()
            If _keyHost IsNot Nothing Then Return
            _keyHost = TopLevel.GetTopLevel(_control)
            If _keyHost Is Nothing Then Return
            ' Im TUNNEL, weil ALT unterwegs als Menue-Zugriffstaste verbraucht werden kann.
            _keyHost.AddHandler(InputElement.KeyDownEvent, AddressOf OnAnyKeyDown, RoutingStrategies.Tunnel, handledEventsToo:=True)
            _keyHost.AddHandler(InputElement.KeyUpEvent, AddressOf OnAnyKeyUp, RoutingStrategies.Tunnel, handledEventsToo:=True)
            Dim window = TryCast(_keyHost, WindowBase)
            If window IsNot Nothing Then AddHandler window.Deactivated, AddressOf OnWindowDeactivated
        End Sub

        Private Sub UnwatchKeys()
            If _keyHost Is Nothing Then Return
            _keyHost.RemoveHandler(InputElement.KeyDownEvent, AddressOf OnAnyKeyDown)
            _keyHost.RemoveHandler(InputElement.KeyUpEvent, AddressOf OnAnyKeyUp)
            Dim window = TryCast(_keyHost, WindowBase)
            If window IsNot Nothing Then RemoveHandler window.Deactivated, AddressOf OnWindowDeactivated
            _keyHost = Nothing
            _altHeld = False
        End Sub

        Private Sub Leave()
            _hovered = False
            _dragging = False
            UnwatchKeys()
            Finish()
        End Sub

        Private Shared Function IsAltKey(key As Key) As Boolean
            Return key = Key.LeftAlt OrElse key = Key.RightAlt
        End Function

        Private Sub NoteAltDown(pressedAt As Long, seenInPointerEvents As Boolean)
            _altHeld = True
            _altPressedAt = pressedAt
            _altInPointerEvents = seenInPointerEvents
            _draggedWhileAlt = False
        End Sub

        Private Sub OnAnyKeyDown(sender As Object, e As KeyEventArgs)
            ' Eine gehaltene Taste wiederholt ihr KeyDown; ohne die Sperre schaltete die Ansicht im Takt
            ' der Wiederholung an und aus.
            If Not IsAltKey(e.Key) OrElse _altHeld Then Return
            NoteAltDown(Environment.TickCount64, seenInPointerEvents:=e.Key = Key.LeftAlt)
            Dim vm = Editor
            If vm IsNot Nothing AndAlso vm.IsAltPreviewWanted(GetTarget(_control)) Then vm.EndAltPreview() Else Begin()
        End Sub

        Private Sub OnAnyKeyUp(sender As Object, e As KeyEventArgs)
            If IsAltKey(e.Key) Then ReleaseAlt()
        End Sub

        Private Sub ReleaseAlt()
            If Not _altHeld Then Return
            _altHeld = False
            If _draggedWhileAlt OrElse Environment.TickCount64 - _altPressedAt >= TapLimitMs Then Finish()
        End Sub

        ''' <summary>Das Fenster verliert den Fokus, etwa bei ALT+TAB: das Loslassen kommt dann woanders
        ''' an, und die Ansicht bliebe stehen.</summary>
        Private Sub OnWindowDeactivated(sender As Object, e As EventArgs)
            _altHeld = False
            Finish()
        End Sub

        ''' <summary>Gleicht die Taste mit dem ab, was das Zeigerereignis ueber sie sagt: ein Loslassen,
        ''' das nie ankam (Reiter im Browser gewechselt), gilt spaetestens hier.</summary>
        Private Sub SyncAlt(e As PointerEventArgs)
            If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                ' Schon vor dem Betreten gedrueckt: das ist gehalten, nicht angetippt.
                If Not _altHeld Then NoteAltDown(0, seenInPointerEvents:=True)
                _altInPointerEvents = True
            ElseIf _altHeld AndAlso _altInPointerEvents Then
                ReleaseAlt()
            End If
        End Sub

        ' ── Zeiger ──

        Private Sub OnPointerEntered(sender As Object, e As PointerEventArgs)
            _hovered = True
            WatchKeys()
            SyncAlt(e)
            If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then Begin()
        End Sub

        Private Sub OnPointerExited(sender As Object, e As PointerEventArgs)
            _hovered = False
            ' Waehrend eines Zuges bleibt die Ansicht stehen: der Zeiger verlaesst den Regler dabei
            ' regelmaessig, und sie ist genau dann gefragt.
            If Not _dragging Then Leave()
        End Sub

        Private Sub OnPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(_control).Properties.IsLeftButtonPressed Then Return
            _dragging = True
            WatchKeys()
            SyncAlt(e)
            If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                _draggedWhileAlt = True
                Begin()
            End If
        End Sub

        Private Sub OnPointerMoved(sender As Object, e As PointerEventArgs)
            If Not (_hovered OrElse _dragging) Then Return
            ' Die Bewegung schaltet nur ein, wenn der Tastendruck selbst nicht ankam (er ging an ein
            ' anderes Fenster). Sonst holte sie die Ansicht gleich wieder, die ein zweites Tippen
            ' gerade wegnimmt, waehrend ALT dabei noch unten liegt.
            Dim wasHeld = _altHeld
            SyncAlt(e)
            If _altHeld AndAlso Not wasHeld Then Begin()
            If _dragging AndAlso _altHeld Then _draggedWhileAlt = True
        End Sub

        Private Sub OnPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            EndDrag()
        End Sub

        Private Sub OnCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            EndDrag()
        End Sub

        ''' <summary>Der Zug ist vorbei. Auf dem Regler bleibt die Ansicht stehen (man will sehen, was
        ''' der neue Wert bedeutet), daneben endet sie.</summary>
        Private Sub EndDrag()
            If Not _dragging Then Return
            _dragging = False
            If Not _hovered Then Leave()
        End Sub

    End Class

End Namespace
