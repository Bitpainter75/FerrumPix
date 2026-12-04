Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Presenters
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.VisualTree

Namespace Controls

    ''' <summary>Hat ein Radschritt eine Leiste gerollt, gehoeren die folgenden Radschritte dieser
    ''' Leiste, bis das Rad ruht. Ein Regler, der dabei unter den Zeiger rutscht, behaelt seinen Wert.
    '''
    ''' <para>WOZU. Wer ein langes Panel mit dem Rad herunterrollt, hat nach ein paar Rastungen einen
    ''' Regler, ein Zahlenfeld oder eine Auswahlliste unter dem Zeiger, und der naechste Radschritt
    ''' verstellte bisher dessen Wert statt weiterzurollen (Nutzerbefund). Gilt immer, ohne Schalter.
    ''' Wer gezielt auf einen Regler zeigt und dreht, ohne vorher gerollt zu haben, merkt nichts.</para>
    '''
    ''' <para>WIE. Zentral ueber Klassen-Handler, kein Steuerelement fuehrt eigene Zeitstempel:</para>
    ''' <list type="bullet">
    ''' <item>Am <see cref="ScrollContentPresenter"/> wird der Versatz auf dem Hinweg gemerkt und auf
    ''' dem Rueckweg verglichen. Hat er sich bewegt, hat genau diese Leiste den Schritt verbraucht und
    ''' wird zur gebundenen Leiste. Der Vergleich statt <c>Handled</c>: behandelt ist das Ereignis
    ''' auch dann, wenn ein Regler darunter es genommen hat.</item>
    ''' <item>An den Wertgebern (<see cref="RoundSlider"/>, <see cref="NumericUpDown"/> samt
    ''' <see cref="SliderValueUpDown"/>, <see cref="ComboBox"/>) wird ein Schritt, der in der
    ''' gebundenen Leiste liegt, auf dem Hinweg als behandelt markiert. So nimmt ihn weder der
    ''' Wertgeber noch ein Teil seiner Vorlage (der Drehknopf im Zahlenfeld schaltet bei Fokus selbst).
    ''' Auf dem Rueckweg, am Wertgeber selbst, wird die Markierung zurueckgenommen, und der Schritt
    ''' steigt unbehandelt weiter zur Leiste, die ihn rollt.</item>
    ''' <item>Jeder Radschritt, der hier vorbeikommt, schiebt die Ruhezeit hinaus: auch einer, der
    ''' nichts mehr rollt, einer ueber einem Wertgeber und einer, den das Fenster als unplausibel
    ''' verwirft (die Handler hier sehen auch behandelte Schritte). Liegt der letzte laenger als
    ''' <see cref="RestMilliseconds"/> zurueck, ist keine Leiste mehr gebunden. Gemessen wird der
    ''' Abstand an den Zeitstempeln der Ereignisse, also an der Hand, nicht an der Uhr beim
    ''' Abarbeiten: steht der UI-Faden, kaemen die aufgestauten Schritte danach sonst mit einer
    ''' scheinbar langen Pause an, und der erste davon loeste die Bindung.</item>
    ''' </list>
    '''
    ''' <para>Am Ende der Leiste (sie kann in die Richtung nicht weiter) bleibt die Bindung trotzdem
    ''' bis zur Ruhe, sonst sprang das Rad dort auf den Regler ueber. Ausserhalb der gebundenen Leiste
    ''' aendert sich nichts: Bildflaeche, Filmstreifen, Galerie und Karte haben keinen dieser
    ''' Wertgeber in sich und bekommen ihre Schritte wie bisher.</para>
    '''
    ''' <para>Avalonia (12.2.1, dekompiliert): <c>ScrollContentPresenter.OnPointerWheelChanged</c>
    ''' rollt auf dem Rueckweg und setzt <c>Handled</c> nur, wenn sich der Versatz bewegt hat (bei
    ''' eingeschalteter Verkettung, ab Werk an); die Klassen-Handler eines Ziels laufen vor seinen
    ''' Instanz-Handlern und in der Reihenfolge ihrer Anmeldung, der von <c>InputElement</c> also
    ''' vor den hiesigen. Nach dem letzten Radschritt rollt nichts nach: der Versatz springt im
    ''' Handler selbst, ohne Animation, und Traegheit gibt es nur fuer Wischgesten, nicht fuer das
    ''' Rad. Die Ruhe des Rades ist damit auch die Ruhe der Leiste.</para></summary>
    Public NotInheritable Class WheelScrollLatch

        Private Sub New()
        End Sub

        ''' <summary>So lange muss das Rad ruhen, bis ein Radschritt ueber einem Regler wieder den
        ''' Wert verstellt. Startwert, nicht gemessen. Die frueheren 500 ms hielten am Ende der
        ''' Leiste nicht (Nutzerbefund): wer dort weiterdreht, greift am Rad nach, und schon eine
        ''' Pause ueber der Ruhezeit loest die Bindung. 900 ms lassen dem Nachgreifen gut doppelt so
        ''' viel Raum wie zuvor; wer dagegen bewusst auf einen Regler zeigt, wartet nach dem Rollen
        ''' knapp eine Sekunde, bevor das Rad dort wirkt. Laenger als eine Sekunde wuerde dieses
        ''' Warten spuerbar machen.</summary>
        Public Const RestMilliseconds As Long = 900

        ''' <summary>Die Uhr in Millisekunden, nur fuer den Pruefstand: gesetzt, ersetzt sie die
        ''' Zeitstempel der Ereignisse, damit sich die Ruhezeit ohne Warten durchspielen laesst. Ab
        ''' Werk leer.</summary>
        Public Shared Property Clock As Func(Of Long)

        Private Shared _installed As Boolean
        Private Shared _latched As WeakReference(Of ScrollContentPresenter)
        Private Shared _lastWheelAt As Long
        Private Shared _lastWheelStamp As Long
        Private Shared _hasWheel As Boolean
        Private Shared _currentEvent As WeakReference(Of PointerWheelEventArgs)
        Private Shared ReadOnly OffsetsBefore As New List(Of KeyValuePair(Of ScrollContentPresenter, Vector))
        Private Shared _suppressedAt As Interactive

        ''' <summary>Meldet die Klassen-Handler an. Mehrfacher Aufruf schadet nicht.</summary>
        Public Shared Sub Install()
            If _installed Then Return
            _installed = True
            Dim wheel = InputElement.PointerWheelChangedEvent
            wheel.AddClassHandler(Of ScrollContentPresenter)(AddressOf OnPresenterTunnel, RoutingStrategies.Tunnel, handledEventsToo:=True)
            wheel.AddClassHandler(Of ScrollContentPresenter)(AddressOf OnPresenterBubble, RoutingStrategies.Bubble, handledEventsToo:=True)
            wheel.AddClassHandler(Of RoundSlider)(AddressOf OnValueControlTunnel, RoutingStrategies.Tunnel)
            wheel.AddClassHandler(Of RoundSlider)(AddressOf OnValueControlBubble, RoutingStrategies.Bubble, handledEventsToo:=True)
            wheel.AddClassHandler(Of NumericUpDown)(AddressOf OnValueControlTunnel, RoutingStrategies.Tunnel)
            wheel.AddClassHandler(Of NumericUpDown)(AddressOf OnValueControlBubble, RoutingStrategies.Bubble, handledEventsToo:=True)
            wheel.AddClassHandler(Of ComboBox)(AddressOf OnValueControlTunnel, RoutingStrategies.Tunnel)
            wheel.AddClassHandler(Of ComboBox)(AddressOf OnValueControlBubble, RoutingStrategies.Bubble, handledEventsToo:=True)
        End Sub

        ''' <summary>Vergisst die gebundene Leiste und die Ruhezeit.</summary>
        Public Shared Sub Reset()
            _latched = Nothing
            _hasWheel = False
            _lastWheelStamp = 0
            _currentEvent = Nothing
            OffsetsBefore.Clear()
            _suppressedAt = Nothing
        End Sub

        ''' <summary>Gehoert dieser Radschritt einer gerollten Leiste, in der das Element liegt? Dann
        ''' darf das Element ihn nicht als Wertaenderung nehmen.</summary>
        Public Shared Function PassesThrough(target As Visual, e As PointerWheelEventArgs) As Boolean
            If target Is Nothing OrElse e Is Nothing Then Return False
            BeginIfNew(e)
            Dim presenter = LatchedPresenter()
            Return presenter IsNot Nothing AndAlso presenter.IsVisualAncestorOf(target)
        End Function

        ''' <summary>Die gerade gebundene Leiste, oder Nothing.</summary>
        Public Shared ReadOnly Property LatchedPresenter As ScrollContentPresenter
            Get
                Dim presenter As ScrollContentPresenter = Nothing
                If _latched Is Nothing OrElse Not _latched.TryGetTarget(presenter) Then Return Nothing
                Return presenter
            End Get
        End Property

        ''' <summary>Der erste Handler, der ein Ereignis sieht, prueft die Ruhezeit und schiebt sie
        ''' hinaus. Erkannt wird ein neues Ereignis an seinem Objekt: Tunnel und Blase tragen dasselbe.</summary>
        Private Shared Sub BeginIfNew(e As PointerWheelEventArgs)
            Dim current As PointerWheelEventArgs = Nothing
            If _currentEvent IsNot Nothing AndAlso _currentEvent.TryGetTarget(current) AndAlso current Is e Then Return
            _currentEvent = New WeakReference(Of PointerWheelEventArgs)(e)
            OffsetsBefore.Clear()
            _suppressedAt = Nothing
            Dim now As Long
            Dim stamp As Long = 0
            Dim gap As Long
            If Clock IsNot Nothing Then
                now = Clock.Invoke()
                gap = now - _lastWheelAt
            Else
                now = Environment.TickCount64
                gap = now - _lastWheelAt
                ' Der Zeitstempel des Ereignisses, wenn es einen hat (unter X11 die Serverzeit in
                ' Millisekunden). Nur wenn beide Schritte einen tragen und er nicht zurueckspringt,
                ' gilt sein Abstand; sonst die Uhr beim Abarbeiten.
                If e.Timestamp > 0UL AndAlso e.Timestamp <= CULng(Long.MaxValue) Then stamp = CLng(e.Timestamp)
                If stamp > 0 AndAlso _lastWheelStamp > 0 AndAlso stamp >= _lastWheelStamp Then gap = stamp - _lastWheelStamp
            End If
            If _hasWheel AndAlso gap > RestMilliseconds Then _latched = Nothing
            _lastWheelAt = now
            _lastWheelStamp = stamp
            _hasWheel = True
        End Sub

        Private Shared Sub OnPresenterTunnel(presenter As ScrollContentPresenter, e As PointerWheelEventArgs)
            BeginIfNew(e)
            OffsetsBefore.Add(New KeyValuePair(Of ScrollContentPresenter, Vector)(presenter, presenter.Offset))
        End Sub

        ''' Auf dem Rueckweg kommt die innerste Leiste zuerst; die erste, die sich bewegt hat, wird
        ''' gebunden.
        Private Shared Sub OnPresenterBubble(presenter As ScrollContentPresenter, e As PointerWheelEventArgs)
            BeginIfNew(e)
            For i = 0 To OffsetsBefore.Count - 1
                If OffsetsBefore(i).Key IsNot presenter Then Continue For
                Dim before = OffsetsBefore(i).Value
                OffsetsBefore.RemoveAt(i)
                If presenter.Offset <> before Then
                    _latched = New WeakReference(Of ScrollContentPresenter)(presenter)
                    OffsetsBefore.Clear()
                End If
                Return
            Next
        End Sub

        ''' Der aeusserste Wertgeber in der gebundenen Leiste markiert den Schritt als behandelt; jeder
        ''' tiefere sieht ihn dann schon behandelt und wird nicht gerufen.
        Private Shared Sub OnValueControlTunnel(control As Control, e As PointerWheelEventArgs)
            If Not PassesThrough(control, e) Then Return
            _suppressedAt = control
            e.Handled = True
        End Sub

        Private Shared Sub OnValueControlBubble(control As Control, e As PointerWheelEventArgs)
            If _suppressedAt Is Nothing OrElse _suppressedAt IsNot control Then Return
            Dim current As PointerWheelEventArgs = Nothing
            If _currentEvent Is Nothing OrElse Not _currentEvent.TryGetTarget(current) OrElse current IsNot e Then Return
            _suppressedAt = Nothing
            e.Handled = False
        End Sub

    End Class

End Namespace
