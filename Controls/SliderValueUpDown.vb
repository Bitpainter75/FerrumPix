Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Styling
Imports Avalonia.VisualTree

Namespace Controls

    Public Class SliderValueUpDown
        Inherits NumericUpDown

        ''' <summary>Übernimmt das Getippte ERST beim Verlassen des Feldes (oder mit der
        ''' Eingabetaste), statt bei jedem Anschlag.
        '''
        ''' Gedacht für gekoppelte Felderpaare wie Breite und Höhe bei „Seitenverhältnis
        ''' beibehalten": ohne das schlägt jeder einzelne Anschlag durch, und wer in ein 4000
        ''' breites Bild eine 1500 tippt, sieht die Höhe erst auf 1, dann auf 11, dann auf 112
        ''' springen - jeder Zwischenstand rundet die gekoppelte Kante neu, und beim Zurücktippen
        ''' bleibt sie verbogen stehen. Die Schrittknöpfe, Pfeiltasten und das Mausrad zählen
        ''' weiterhin sofort: das sind fertige Werte, keine halb getippten.</summary>
        Public Shared ReadOnly DeferTextCommitProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of SliderValueUpDown, Boolean)(NameOf(DeferTextCommit), False)

        Public Property DeferTextCommit As Boolean
            Get
                Return GetValue(DeferTextCommitProperty)
            End Get
            Set(value As Boolean)
                SetValue(DeferTextCommitProperty, value)
            End Set
        End Property

        ''' <summary>Die Schrittweite, solange SHIFT gedrückt ist. 0 heißt: kein grober Schritt,
        ''' SHIFT ändert dann nichts.
        '''
        ''' Gedacht für Felder mit weitem Wertebereich, bei denen beides gebraucht wird: Pixelmaße
        ''' gehen bis 50000, da ist ein Schritt von 1 zum Feinjustieren nötig und zugleich lästig,
        ''' wenn man ein Bild um ein paar hundert Pixel schmaler haben will. Die feine Weite bleibt
        ''' die normale, weil sie die Weite ist, die man ohne Wissen um den Zusatzgriff bekommt.</summary>
        Public Shared ReadOnly CoarseIncrementProperty As StyledProperty(Of Decimal) =
            AvaloniaProperty.Register(Of SliderValueUpDown, Decimal)(NameOf(CoarseIncrement), 0D)

        Public Property CoarseIncrement As Decimal
            Get
                Return GetValue(CoarseIncrementProperty)
            End Get
            Set(value As Decimal)
                SetValue(CoarseIncrementProperty, value)
            End Set
        End Property

        Protected Overrides ReadOnly Property StyleKeyOverride As Type
            Get
                Return GetType(NumericUpDown)
            End Get
        End Property

        Public Sub New()
            Increment = 1D
            FormatString = "F0"
            TextConverter = New DecimalInputConverter(Me)
            AddHandler LostFocus, Sub(s, e) RestoreTextFromValue()
            ' TUNNELND, nicht blasend: die Schrittknöpfe sind Knöpfe im Template und melden ihren
            ' Druck als behandelt, und das Mausrad fängt der ButtonSpinner selbst ab (er sitzt
            ' zwischen uns und dem Textfeld). Auf dem Weg nach unten kommen beide Ereignisse hier
            ' aber vorbei, und nur dort steht noch, ob SHIFT lag: SpinEventArgs trägt die
            ' Zusatztasten nicht, OnSpin allein könnte die Frage also nicht beantworten.
            ' In eckigen Klammern, weil AddHandler in VB ein Schlüsselwort ist und die gleichnamige
            ' Methode sonst verdeckt bleibt.
            Me.[AddHandler](PointerPressedEvent, New EventHandler(Of PointerPressedEventArgs)(AddressOf OnPointerDownForCoarseStep), RoutingStrategies.Tunnel)
            Me.[AddHandler](PointerWheelChangedEvent, New EventHandler(Of PointerWheelEventArgs)(AddressOf OnPointerWheelForCoarseStep), RoutingStrategies.Tunnel)
            ' Einzelvergleich: ebenfalls im Tunnel, weil das innere Textfeld sonst den Rechtsklick
            ' (eigenes Kontextmenü) und die Leertaste (als Zeichen) zuerst bekäme.
            Me.[AddHandler](PointerReleasedEvent, New EventHandler(Of PointerReleasedEventArgs)(AddressOf OnPointerUpForCompare), RoutingStrategies.Tunnel)
            Me.[AddHandler](KeyDownEvent, New EventHandler(Of KeyEventArgs)(AddressOf OnKeyDownForCompare), RoutingStrategies.Tunnel)
            Me.[AddHandler](TextInputEvent, New EventHandler(Of TextInputEventArgs)(AddressOf OnTextInputForCompare), RoutingStrategies.Tunnel)
        End Sub

        ''' <summary>Der Regler derselben Zeile, dem das Feld im Einzelvergleich folgt: der einzige
        ''' RoundSlider im selben Panel, und nur, wenn er den Vergleich eingeschaltet hat. Der Zustand
        ''' liegt beim Regler, das Feld schaltet ihn nur und färbt sich mit.</summary>
        Private _partner As RoundSlider

        Private ReadOnly Property ComparePartner As RoundSlider
            Get
                If _partner Is Nothing OrElse Not _partner.CompareOnRightClick Then Return Nothing
                Return _partner
            End Get
        End Property

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            Dim row = TryCast(Parent, Panel)
            Dim sliders = If(row Is Nothing, New List(Of RoundSlider)(), row.Children.OfType(Of RoundSlider)().ToList())
            _partner = If(sliders.Count = 1, sliders(0), Nothing)
            If _partner IsNot Nothing Then
                AddHandler _partner.PropertyChanged, AddressOf OnPartnerPropertyChanged
                PseudoClasses.Set(":comparing", _partner.IsComparing)
            End If
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            If _partner IsNot Nothing Then RemoveHandler _partner.PropertyChanged, AddressOf OnPartnerPropertyChanged
            _partner = Nothing
            PseudoClasses.Set(":comparing", False)
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Private Sub OnPartnerPropertyChanged(sender As Object, e As AvaloniaPropertyChangedEventArgs)
            If e.Property Is RoundSlider.IsComparingProperty Then PseudoClasses.Set(":comparing", _partner.IsComparing)
        End Sub

        ''' Der Rechtsklick wird beim Drücken geschaltet (wie am Regler) und beim Loslassen nur noch
        ''' geschluckt: ein unbehandeltes Loslassen der rechten Taste öffnet das Kontextmenü.
        Private Sub OnPointerUpForCompare(sender As Object, e As PointerReleasedEventArgs)
            If e.InitialPressMouseButton = MouseButton.Right AndAlso ComparePartner IsNot Nothing Then e.Handled = True
        End Sub

        ''' LEERTASTE schaltet den Einzelvergleich aus der Tastatur. Eine Zahl enthält kein
        ''' Leerzeichen, die Taste wird im Feld also sonst nicht gebraucht, und die Ansicht wertet sie
        ''' bei einem Textfeld im Fokus nicht aus (Schwenken im Editor).
        Private Sub OnKeyDownForCompare(sender As Object, e As KeyEventArgs)
            If e.Key <> Key.Space OrElse e.KeyModifiers <> KeyModifiers.None Then Return
            Dim partner = ComparePartner
            If partner Is Nothing Then Return
            partner.ToggleCompare()
            e.Handled = True
        End Sub

        ''' Das Leerzeichen kommt als eigenes Ereignis nach dem Tastendruck und landete sonst im Feld.
        Private Sub OnTextInputForCompare(sender As Object, e As TextInputEventArgs)
            If e.Text = " " AndAlso ComparePartner IsNot Nothing Then e.Handled = True
        End Sub

        ''' Lag SHIFT auf dem Zeigerereignis, das den laufenden Schritt ausgelöst hat? Beim Halten
        ''' eines Schrittknopfes zählt der Stand vom Drücken: die Wiederholung schickt weitere
        ''' Klicks ohne eigenes Zeigerereignis, und wer mit SHIFT angefangen hat, meint den groben
        ''' Schritt auch für die Wiederholung.
        Private _coarseModifierOnPointer As Boolean
        Private _lastWheelStepAt As DateTime = DateTime.MinValue
        Private Const WheelStepIntervalMs As Double = 50.0

        Private Sub OnPointerDownForCoarseStep(sender As Object, e As PointerPressedEventArgs)
            _coarseModifierOnPointer = (e.KeyModifiers And KeyModifiers.Shift) = KeyModifiers.Shift
            Dim partner = ComparePartner
            If partner IsNot Nothing AndAlso e.GetCurrentPoint(Me).Properties.IsRightButtonPressed Then
                partner.ToggleCompare()
                e.Handled = True
            End If
        End Sub

        Private Sub OnPointerWheelForCoarseStep(sender As Object, e As PointerWheelEventArgs)
            _coarseModifierOnPointer = (e.KeyModifiers And KeyModifiers.Shift) = KeyModifiers.Shift
        End Sub

        ''' <summary>Ein Radschritt wirkt sofort. Sehr dicht eintreffende Impulse werden verworfen
        ''' statt gepuffert, damit ein schnell laufendes Mausrad keinen langen Nachlauf aufbaut.</summary>
        Protected Overrides Sub OnPointerWheelChanged(e As PointerWheelEventArgs)
            ' Rollt gerade die Leiste um das Feld, kommt der Schritt weder hier noch beim Drehknopf
            ' der Vorlage an: siehe WheelScrollLatch.
            If e.Delta.Y <> 0 Then
                Dim now = DateTime.UtcNow
                If (now - _lastWheelStepAt).TotalMilliseconds >= WheelStepIntervalMs Then
                    _lastWheelStepAt = now
                    Dim stepSize = StepIncrement((e.KeyModifiers And KeyModifiers.Shift) = KeyModifiers.Shift)
                    StepValue(If(e.Delta.Y > 0, stepSize, -stepSize))
                End If
                e.Handled = True
                Return
            End If
            MyBase.OnPointerWheelChanged(e)
        End Sub

        ''' <summary>Die Weite für den nächsten Schritt: grob, wenn eine grobe eingestellt ist UND
        ''' SHIFT liegt.</summary>
        Private ReadOnly Property StepIncrement(coarse As Boolean) As Decimal
            Get
                If coarse AndAlso CoarseIncrement > 0D Then Return CoarseIncrement
                Return Increment
            End Get
        End Property

        ''' <summary>Schrittknöpfe und Mausrad. Der eigene Schritt ersetzt den der Basisklasse
        ''' vollständig, weil deren Rechnung fest an <c>Increment</c> hängt.</summary>
        ''' NICHT "increment" nennen: VB unterscheidet keine Groß- und Kleinschreibung, ein solcher
        ''' Name verdeckt die geerbte Eigenschaft Increment, und der Vergleich unten prüfte sich
        ''' dann selbst. Er war damit immer wahr, der grobe Schritt kam auf Knopf und Rad nie an.
        Protected Overrides Sub OnSpin(e As SpinEventArgs)
            Dim stepSize = StepIncrement(_coarseModifierOnPointer)
            If stepSize = Increment Then
                MyBase.OnSpin(e)
                Return
            End If
            StepValue(If(e.Direction = SpinDirection.Increase, stepSize, -stepSize))
        End Sub

        ''' <summary>Ein leeres Feld (Entf/Rücktaste) darf nicht in den Wert durchschlagen. NumericUpDown
        ''' setzt Value sonst auf Nothing, die Zwei-Wege-Bindung versucht damit eine nicht-nullbare
        ''' Zahl-Eigenschaft im ViewModel zu füllen, und der Konvertierungsfehler landet als Text der
        ''' Ausnahme im Feld - sichtbar wird davon im schmalen Kästchen das führende "System...".
        ''' Stattdessen bleibt der bisherige Wert stehen, das Feld darf beim Tippen aber leer aussehen;
        ''' beim Verlassen wird die Zahl wieder hingeschrieben.</summary>
        Protected Overrides Sub OnTextChanged(oldValue As String, newValue As String)
            If String.IsNullOrWhiteSpace(newValue) Then Return
            ' Verzögerte Übernahme: solange die Tastatur in diesem Feld steht, bleibt der Wert, wie
            ' er ist. NumericUpDown holt ihn beim Fokusverlust und bei der Eingabetaste von selbst
            ' aus dem Text (CommitInput) - dann, und nur dann, zieht eine gekoppelte Kante nach.
            If DeferTextCommit AndAlso IsKeyboardFocusWithin AndAlso Not _restoringText Then Return
            MyBase.OnTextChanged(oldValue, newValue)
        End Sub

        Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
            MyBase.OnKeyDown(e)
            If e.Handled Then Return

            Dim stepSize = StepIncrement((e.KeyModifiers And KeyModifiers.Shift) = KeyModifiers.Shift)
            Select Case e.Key
                Case Key.Up, Key.PageUp
                    StepValue(stepSize)
                    e.Handled = True
                Case Key.Down, Key.PageDown
                    StepValue(-stepSize)
                    e.Handled = True
                Case Key.Enter, Key.Return
                    RestoreTextFromValue()
                    ' Die Eingabe ist uebernommen (sonst haette die Basisklasse die Taste als
                    ' behandelt markiert und wir staenden nicht hier): das Feld ist fertig und gibt
                    ' die Tastatur ab, aus demselben Grund wie bei ESC unten.
                    ReleaseKeyboardToView()
                Case Key.Escape
                    ' Bei verzögerter Übernahme steht im Feld etwas, das noch nicht gilt - ESC
                    ' verwirft es und holt den geltenden Wert zurück.
                    RestoreTextFromValue(force:=DeferTextCommit)
                    ' UND VERLAESST DAS FELD. Blieb die Tastatur hier, schluckte jedes weitere ESC
                    ' das Feld, und auch die blanken Kuerzel der Ansicht galten nicht mehr - im
                    ' Editor etwa J und ESC (Nutzerbefund). Das erste ESC gehoert also
                    ' dem Feld, das naechste wieder der Ansicht.
                    ReleaseKeyboardToView()
                    e.Handled = True
            End Select
        End Sub

        ''' Gibt die Tastatur an die naechste Ansicht darueber ab, die sie annimmt (Editor,
        ''' Einstellungen, ein Dialog). Findet sich keine, bleibt sie, wo sie ist: ein Fokus im
        ''' Nichts waere schlechter, dann kaeme die Taste bei gar keiner Ansicht mehr an.
        Private Sub ReleaseKeyboardToView()
            For Each ancestor In Me.GetVisualAncestors()
                Dim view = TryCast(ancestor, UserControl)
                If view IsNot Nothing AndAlso view.Focusable AndAlso view.IsEffectivelyVisible Then
                    view.Focus()
                    Return
                End If
            Next
        End Sub

        ''' Läuft gerade das Zurückholen? Dann muss der geschriebene Text auch bei verzögerter
        ''' Übernahme durchlaufen, sonst bliebe das sichtbare Feld auf dem verworfenen Getippten
        ''' stehen: die Anzeige hängt am inneren Textfeld, und das schreibt erst die Basisklasse.
        Private _restoringText As Boolean

        ''' Holt die Anzeige zurück an den Wert - nach einem leeren oder unvollständigen Feld.
        Private Sub RestoreTextFromValue(Optional force As Boolean = False)
            If Not force AndAlso Not String.IsNullOrWhiteSpace(Text) Then Return
            Dim current = If(Value, 0D)
            _restoringText = True
            Try
                Text = current.ToString(FormatString, System.Globalization.CultureInfo.CurrentCulture)
            Finally
                _restoringText = False
            End Try
        End Sub

        Private Sub StepValue(delta As Decimal)
            Dim current = If(Value, 0D)
            Dim nextValue = current + delta
            If nextValue < Minimum Then nextValue = Minimum
            If nextValue > Maximum Then nextValue = Maximum
            Value = nextValue
        End Sub
    End Class

End Namespace
