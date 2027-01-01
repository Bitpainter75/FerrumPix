Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Data
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Media
Imports Avalonia.Rendering

Namespace Controls

    Public Class RoundSlider
        Inherits Control
        Implements ICustomHitTest

        Public Shared ReadOnly MinimumProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(Minimum), 0)

        Public Shared ReadOnly MaximumProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(Maximum), 100)

        Public Shared ReadOnly ValueProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(Value), 0, defaultBindingMode:=BindingMode.TwoWay)

        Public Shared ReadOnly DefaultValueProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(DefaultValue), 0)

        Public Shared ReadOnly TrackBrushProperty As StyledProperty(Of IBrush) =
            AvaloniaProperty.Register(Of RoundSlider, IBrush)(NameOf(TrackBrush), New SolidColorBrush(Color.Parse("#26313B")))

        Public Shared ReadOnly FillBrushProperty As StyledProperty(Of IBrush) =
            AvaloniaProperty.Register(Of RoundSlider, IBrush)(NameOf(FillBrush), New SolidColorBrush(Color.Parse("#F08A1A")))

        Public Shared ReadOnly ThumbBorderBrushProperty As StyledProperty(Of IBrush) =
            AvaloniaProperty.Register(Of RoundSlider, IBrush)(NameOf(ThumbBorderBrush), New SolidColorBrush(Color.Parse("#0B0E11")))

        Public Shared ReadOnly WheelIncrementProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(WheelIncrement), 0)

        Public Shared ReadOnly DragIncrementProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of RoundSlider, Double)(NameOf(DragIncrement), 0)

        ''' <summary>Die FARBSPUR eines Reglers mit Farbbedeutung: ein Verlauf, der zeigt, wohin der
        ''' Regler führt (Temperatur blau nach gelb, Tönung grün nach magenta, ein Farbband, die
        ''' Punktfarbe). Gezeichnet wird sie nur, wenn <see cref="ColoredTracks"/> an ist; dann
        ''' ersetzt sie Spur und Füllung, ein wenig dicker. Ohne bleibt es beim Akzent-Regler.</summary>
        Public Shared ReadOnly ColorTrackProperty As StyledProperty(Of IBrush) =
            AvaloniaProperty.Register(Of RoundSlider, IBrush)(NameOf(ColorTrack), Nothing)

        Private Shared _coloredTracks As Boolean
        ''' Alle Regler mit Farbspur, die gerade im Baum hängen: nach dem Umschalten der Einstellung
        ''' zeichnen sie sich neu. Nur auf dem UI-Faden angefasst.
        Private Shared ReadOnly ColorTrackSliders As New List(Of WeakReference(Of RoundSlider))

        ''' <summary>Die Einstellung „Farbige Regler" (AppSettings.ColoredSliders), ab Werk an. App-weit
        ''' statt je Regler gebunden: die Farbspuren stehen in vielen Panels, und eine Bindung je
        ''' Regler an die Einstellungen wäre in jedem davon ein Umweg über das ViewModel.</summary>
        Public Shared Property ColoredTracks As Boolean
            Get
                Return _coloredTracks
            End Get
            Set(value As Boolean)
                If _coloredTracks = value Then Return
                _coloredTracks = value
                ColorTrackSliders.RemoveAll(Function(w)
                                                Dim slider As RoundSlider = Nothing
                                                If Not w.TryGetTarget(slider) Then Return True
                                                slider.InvalidateVisual()
                                                Return False
                                            End Function)
            End Set
        End Property

        ''' <summary>Setzt ein Doppelklick den Regler auf <see cref="DefaultValue"/> zurueck? Ab Werk
        ''' ja, so wie es jeder Regler der Anpassungen erwartet. Aus fuer einen Regler, dessen Wert
        ''' eine STELLE ist und keinen Ausgangswert hat: an der Suchleiste eines Videos sprangen zwei
        ''' schnelle Klicks sonst an den Anfang.</summary>
        Public Shared ReadOnly ResetOnDoubleClickProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of RoundSlider, Boolean)(NameOf(ResetOnDoubleClick), True)

        ''' <summary>Rechtsklick schaltet den EINZELVERGLEICH: der Wert geht auf den Standardwert,
        ''' der eingestellte wird gemerkt, und der nächste Rechtsklick holt ihn zurück. Ab Werk aus;
        ''' das Anpassungspanel des Editors schaltet es per Stil ein (EditorView.axaml). Das
        ''' Zahlenfeld daneben (SliderValueUpDown) folgt seinem Regler.</summary>
        Public Shared ReadOnly CompareOnRightClickProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of RoundSlider, Boolean)(NameOf(CompareOnRightClick), False)

        ''' <summary>Steht der Regler gerade im Einzelvergleich? Setzt zugleich die Pseudoklasse
        ''' :comparing, über die Regler und Zahlenfeld anders eingefärbt werden.</summary>
        Public Shared ReadOnly IsComparingProperty As DirectProperty(Of RoundSlider, Boolean) =
            AvaloniaProperty.RegisterDirect(Of RoundSlider, Boolean)(NameOf(IsComparing), Function(o As RoundSlider) o.IsComparing)

        ''' <summary>Der Einzelvergleich hat den Wert umgeschaltet, an oder aus
        ''' (<see cref="ToggleCompare"/>). Steigt auf; der Editor zeigt daraufhin gleich das fertige
        ''' Bild statt eines Zwischenstands (EditorViewModel.PresentCompareSwitch).</summary>
        Public Shared ReadOnly CompareToggledEvent As RoutedEvent(Of RoutedEventArgs) =
            RoutedEvent.Register(Of RoundSlider, RoutedEventArgs)("CompareToggled", RoutingStrategies.Bubble)

        ''' <summary>Ein Doppelklick hat den Regler auf <see cref="DefaultValue"/> zurueckgesetzt, auch
        ''' wenn er schon dort stand und sich am Wert nichts geaendert hat.</summary>
        Public Event ValueReset As EventHandler

        Private _isDragging As Boolean
        Private _dragStartX As Double
        Private _dragStartValue As Double

        ''' <summary>FEINES ZIEHEN: solange SHIFT liegt, bewegt der Zug den Wert nur um ein Zehntel
        ''' der Strecke. Gezaehlt wird ab einem Anker, der bei jedem Wechsel von SHIFT neu gesetzt
        ''' wird; so springt der Regler weder beim Druecken noch beim Loslassen der Taste. Wer mit
        ''' SHIFT anfaengt, setzt den Wert nicht auf die Klickstelle, sondern verstellt ihn von da aus.
        ''' Einmal fein gezogen, bleibt der Zug relativ bis zum Loslassen, sonst spraenge der Regler
        ''' beim Loslassen von SHIFT zurueck unter den Zeiger.</summary>
        Public Const FineDragFactor As Double = 0.1
        Private _fineAnchorX As Double
        Private _fineAnchorValue As Double
        Private _fineActive As Boolean
        Private _relativeDrag As Boolean

        ''' Alle Regler, die gerade im Einzelvergleich stehen. Nur auf dem UI-Faden angefasst.
        Private Shared ReadOnly ComparingSliders As New List(Of RoundSlider)
        Private _isComparing As Boolean
        ''' Der eingestellte Wert, solange der Regler auf dem Standardwert steht.
        Private _comparedValue As Double
        ''' Der Regler setzt seinen Wert gerade SELBST (Vergleich an oder aus). Was die Bindung dabei
        ''' synchron zurückschreibt, beendet den Vergleich nicht.
        Private _isApplyingCompare As Boolean

        Shared Sub New()
            AffectsRender(Of RoundSlider)(MinimumProperty, MaximumProperty, ValueProperty, TrackBrushProperty, FillBrushProperty, ThumbBorderBrushProperty, ColorTrackProperty)
        End Sub

        Public Sub New()
            Cursor = New Cursor(StandardCursorType.Hand)
            MinHeight = 24
        End Sub

        ''' Garantiert unabhängig vom Theme-Style (FerrumPixTheme.axaml setzt Height=36, könnte aber
        ''' durch spätere Änderungen/spezifischere Selektoren überschrieben werden) eine Mindesthöhe,
        ''' die mindestens dem Thumb-Durchmesser (2*8=16px) entspricht.
        Protected Overrides Function MeasureOverride(availableSize As Size) As Size
            Dim thumbDiameter = 16.0
            Dim desired = MyBase.MeasureOverride(availableSize)
            Return New Size(desired.Width, Math.Max(desired.Height, thumbDiameter))
        End Function

        ''' Explizit statt auf das Standardverhalten zu vertrauen: der GESAMTE Bounds-Bereich (nicht
        ''' nur die 4px dünn gezeichnete Linie) muss als Klickfläche zählen - OnPointerPressed/
        ''' SetValueFromPoint werten ohnehin nur die X-Koordinate aus. ICustomHitTest erzwingt dies
        ''' eindeutig, unabhängig von sonstigem Geometrie-/Clip-bezogenem Hit-Testing-Verhalten.
        Public Function HitTest(point As Point) As Boolean Implements ICustomHitTest.HitTest
            Return New Rect(Bounds.Size).Contains(point)
        End Function

        ' Avalonia gibt seit 12.2 fuer die Pruefung mit einer Flaeche einen vorgegebenen Rumpf mit
        ' Empty vor; VB.NET uebernimmt solche Ruempfe nicht und verlangt die Methode ausdruecklich.
        ' Dieselbe Antwort wie der vorgegebene Rumpf, das Verhalten bleibt also wie vorher.
        Public Function HitTest(geometry As Avalonia.Media.Geometry) As Avalonia.Media.IntersectionResult Implements ICustomHitTest.HitTest
            Return Avalonia.Media.IntersectionResult.Empty
        End Function

        Public Property Minimum As Double
            Get
                Return GetValue(MinimumProperty)
            End Get
            Set(value As Double)
                SetValue(MinimumProperty, value)
            End Set
        End Property

        Public Property Maximum As Double
            Get
                Return GetValue(MaximumProperty)
            End Get
            Set(value As Double)
                SetValue(MaximumProperty, value)
            End Set
        End Property

        Public Property Value As Double
            Get
                Return GetValue(ValueProperty)
            End Get
            Set(value As Double)
                SetValue(ValueProperty, ClampValue(value))
            End Set
        End Property

        Public Property DefaultValue As Double
            Get
                Return GetValue(DefaultValueProperty)
            End Get
            Set(value As Double)
                SetValue(DefaultValueProperty, value)
            End Set
        End Property

        Public Property ResetOnDoubleClick As Boolean
            Get
                Return GetValue(ResetOnDoubleClickProperty)
            End Get
            Set(value As Boolean)
                SetValue(ResetOnDoubleClickProperty, value)
            End Set
        End Property

        Public Property CompareOnRightClick As Boolean
            Get
                Return GetValue(CompareOnRightClickProperty)
            End Get
            Set(value As Boolean)
                SetValue(CompareOnRightClickProperty, value)
            End Set
        End Property

        Public Property IsComparing As Boolean
            Get
                Return _isComparing
            End Get
            Private Set(value As Boolean)
                SetAndRaise(IsComparingProperty, _isComparing, value)
                PseudoClasses.Set(":comparing", value)
            End Set
        End Property

        ''' <summary>Schaltet den Einzelvergleich um: aus dem eingestellten Wert auf den Standardwert
        ''' und zurück. Der Wert läuft dabei ganz normal über die Bindung ins ViewModel, ein Speichern
        ''' im Vergleich schreibt also den Standardwert. Steht der Regler schon auf dem Standardwert,
        ''' gibt es nichts zu vergleichen, und es geschieht nichts.</summary>
        ''' <returns>Ob sich etwas getan hat.</returns>
        Public Function ToggleCompare() As Boolean
            If IsComparing Then
                EndCompare(restore:=True)
                Me.[RaiseEvent](New RoutedEventArgs(CompareToggledEvent, Me))
                Return True
            End If
            Dim target = ClampValue(DefaultValue)
            If IsAtValue(target) Then Return False
            _comparedValue = Value
            ApplyCompareValue(target)
            ' Hat die Bindung den Standardwert nicht angenommen (das ViewModel lehnt ihn ab), gibt
            ' es keinen Vergleich, der angezeigt werden könnte.
            If Not IsAtValue(target) Then Return False
            IsComparing = True
            ComparingSliders.Add(Me)
            Me.[RaiseEvent](New RoutedEventArgs(CompareToggledEvent, Me))
            Return True
        End Function

        ''' <summary>Holt bei allen Reglern im Einzelvergleich den eingestellten Wert zurück. Die
        ''' EditorView ruft das vor jedem Verlassen des Bildes (EditorViewModel.LeavingDocument).</summary>
        Public Shared Sub RestoreAllCompared()
            For Each slider In ComparingSliders.ToArray()
                slider.EndCompare(restore:=True)
            Next
        End Sub

        Private Sub EndCompare(restore As Boolean)
            If Not IsComparing Then Return
            IsComparing = False
            ComparingSliders.Remove(Me)
            If restore Then ApplyCompareValue(_comparedValue)
        End Sub

        Private Shared _isSwitchingCompare As Boolean

        ''' <summary>Schaltet gerade ein Regler seinen Einzelvergleich um? Ein Ziel, das sich die
        ''' Einstellung des Nutzers merkt, erkennt daran, dass dieser Wert keine ist.</summary>
        Public Shared ReadOnly Property IsSwitchingCompare As Boolean
            Get
                Return _isSwitchingCompare
            End Get
        End Property

        ''' <summary>Verwirft den Einzelvergleich samt gemerktem Wert, ohne ihn zurückzuholen: der Regler
        ''' gilt jetzt für etwas anderes, etwa einen anderen Filter.</summary>
        Public Sub DropCompare()
            EndCompare(restore:=False)
        End Sub

        Private Sub ApplyCompareValue(target As Double)
            _isApplyingCompare = True
            _isSwitchingCompare = True
            Try
                Value = target
            Finally
                _isApplyingCompare = False
                _isSwitchingCompare = False
            End Try
        End Sub

        ''' Gleich bis auf Rundung: die Bindung kann den Wert über einen Umrechner zurückgeben.
        Private Function IsAtValue(target As Double) As Boolean
            Return Math.Abs(Value - target) <= Math.Max(0.000000001, (Maximum - Minimum) * 0.000001)
        End Function

        ''' <summary>Ändert sich der Wert im Vergleich von ANDERER Seite weg vom Standardwert (Ziehen,
        ''' Tippen ins Zahlenfeld, Rückgängig, ein Preset), gilt der neue Wert: der Vergleich endet,
        ''' der gemerkte Wert wird verworfen und nicht zurückgeholt.</summary>
        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is ValueProperty AndAlso IsComparing AndAlso Not _isApplyingCompare AndAlso
               Not IsAtValue(ClampValue(DefaultValue)) Then
                EndCompare(restore:=False)
            End If
        End Sub

        ''' <summary>Ein Regler, der aus der Oberfläche genommen wird, gibt seinen Vergleich zurück,
        ''' solange die Bindung den Wert noch ins ViewModel tragen kann.</summary>
        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            EndCompare(restore:=True)
            ColorTrackSliders.RemoveAll(Function(w)
                                            Dim slider As RoundSlider = Nothing
                                            Return Not w.TryGetTarget(slider) OrElse ReferenceEquals(slider, Me)
                                        End Function)
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            ColorTrackSliders.Add(New WeakReference(Of RoundSlider)(Me))
        End Sub

        Public Property ColorTrack As IBrush
            Get
                Return GetValue(ColorTrackProperty)
            End Get
            Set(value As IBrush)
                SetValue(ColorTrackProperty, value)
            End Set
        End Property

        Public Property TrackBrush As IBrush
            Get
                Return GetValue(TrackBrushProperty)
            End Get
            Set(value As IBrush)
                SetValue(TrackBrushProperty, value)
            End Set
        End Property

        Public Property FillBrush As IBrush
            Get
                Return GetValue(FillBrushProperty)
            End Get
            Set(value As IBrush)
                SetValue(FillBrushProperty, value)
            End Set
        End Property

        Public Property ThumbBorderBrush As IBrush
            Get
                Return GetValue(ThumbBorderBrushProperty)
            End Get
            Set(value As IBrush)
                SetValue(ThumbBorderBrushProperty, value)
            End Set
        End Property

        Public Property WheelIncrement As Double
            Get
                Return GetValue(WheelIncrementProperty)
            End Get
            Set(value As Double)
                SetValue(WheelIncrementProperty, Math.Max(0, value))
            End Set
        End Property

        Public Property DragIncrement As Double
            Get
                Return GetValue(DragIncrementProperty)
            End Get
            Set(value As Double)
                SetValue(DragIncrementProperty, Math.Max(0, value))
            End Set
        End Property

        Public Overrides Sub Render(context As DrawingContext)
            MyBase.Render(context)

            Dim width = Bounds.Width
            Dim height = Bounds.Height
            If width <= 0 OrElse height <= 0 Then Return

            Dim thumbRadius = 8.0
            Dim trackStart = thumbRadius
            Dim trackEnd = Math.Max(trackStart, width - thumbRadius)
            Dim trackWidth = trackEnd - trackStart
            Dim centerY = height / 2.0
            Dim ratio = GetRatio()
            Dim thumbX = trackStart + trackWidth * ratio

            Dim colorTrack = If(_coloredTracks, Me.ColorTrack, Nothing)
            If colorTrack IsNot Nothing Then
                ' Nur die Farbspur, als Rechteck statt als Linie: ein Verlauf mit relativen Punkten
                ' braucht eine Fläche, eine Linie hat keine Höhe, über die er sich legen liesse.
                context.FillRectangle(colorTrack, New Rect(trackStart, centerY - 3, trackWidth, 6), 3)
            Else
                Dim trackPen = New Pen(TrackBrush, 4)
                Dim fillPen = New Pen(FillBrush, 4)
                context.DrawLine(trackPen, New Point(trackStart, centerY), New Point(trackEnd, centerY))
                context.DrawLine(fillPen, New Point(trackStart, centerY), New Point(thumbX, centerY))
            End If
            context.DrawEllipse(FillBrush, New Pen(ThumbBorderBrush, 2), New Point(thumbX, centerY), thumbRadius, thumbRadius)
        End Sub

        Protected Overrides Sub OnPointerPressed(e As PointerPressedEventArgs)
            MyBase.OnPointerPressed(e)
            ' Behandelt, damit der Rechtsklick kein Kontextmenü öffnet. Das Loslassen meldet
            ' OnPointerReleased ohnehin immer als behandelt.
            If CompareOnRightClick AndAlso e.GetCurrentPoint(Me).Properties.IsRightButtonPressed Then
                ToggleCompare()
                e.Handled = True
                Return
            End If
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then Return
            If e.ClickCount >= 2 AndAlso ResetOnDoubleClick Then
                Value = ClampValue(DefaultValue)
                RaiseEvent ValueReset(Me, EventArgs.Empty)
                e.Handled = True
                Return
            End If
            _isDragging = True
            _dragStartX = e.GetPosition(Me).X
            _dragStartValue = Value
            _fineActive = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            _fineAnchorX = _dragStartX
            _fineAnchorValue = Value
            _relativeDrag = _fineActive OrElse DragIncrement > 0
            e.Pointer.Capture(Me)
            ' Mit SHIFT kein Sprung an die Klickstelle: fein verstellt wird vom jetzigen Wert aus.
            If Not _fineActive Then SetValueFromPoint(e.GetPosition(Me).X)
            e.Handled = True
        End Sub

        ''' <summary>Wie weit sich der Wert je Bildpunkt Zug bewegt: DragIncrement, sonst so, dass die
        ''' ganze Spur den ganzen Bereich ueberstreicht (wie SetValueFromPoint).</summary>
        Private Function ValuePerPixel() As Double
            If DragIncrement > 0 Then Return DragIncrement
            Dim usableWidth = Math.Max(1, Bounds.Width - 16.0)
            Return (Maximum - Minimum) / usableWidth
        End Function

        ''' <summary>Der Wert eines Zugs an der Stelle <paramref name="x"/>. Wechselt SHIFT, wird der
        ''' Anker an die jetzige Stelle gesetzt, damit der Regler nicht springt.</summary>
        Friend Function DragValueAt(x As Double, fine As Boolean) As Double
            If fine <> _fineActive Then
                _fineActive = fine
                _fineAnchorX = x
                _fineAnchorValue = Value
                If fine Then _relativeDrag = True
            End If
            Dim factor = If(_fineActive, FineDragFactor, 1.0)
            Return ClampValue(_fineAnchorValue + (x - _fineAnchorX) * ValuePerPixel() * factor)
        End Function

        Protected Overrides Sub OnPointerMoved(e As PointerEventArgs)
            MyBase.OnPointerMoved(e)
            If Not _isDragging Then Return

            ' EIN ZUG ENDET NICHT IMMER MIT EINEM LOSLASSEN. Beim Zeichenstift bleibt dieses Ereignis
            ' aus, wenn der Stift vom Tablett abgehoben wird und dessen Naehe verlaesst. Ohne die
            ' Pruefung hier blieb der Regler danach am Zeiger haengen und aenderte seinen Wert schon
            ' beim blossen Darueberfahren. Deshalb wird vor JEDER Wertaenderung geprueft, ob die
            ' Taste ueberhaupt noch gedrueckt ist; ist sie es nicht, endet der Zug hier.
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                EndDrag(e.Pointer)
                Return
            End If

            Dim x = e.GetPosition(Me).X
            Dim fine = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            If _relativeDrag OrElse fine Then
                Value = DragValueAt(x, fine)
            Else
                SetValueFromPoint(x)
            End If
            e.Handled = True
        End Sub

        Protected Overrides Sub OnPointerReleased(e As PointerReleasedEventArgs)
            MyBase.OnPointerReleased(e)
            EndDrag(e.Pointer)
            e.Handled = True
        End Sub

        ''' <summary>Der Fang kann auch ohne Loslassen wegfallen, etwa wenn ein Aufklappfenster
        ''' aufgeht oder ein anderes Geraet dazwischenkommt. Dann endet der Zug ebenfalls.</summary>
        Protected Overrides Sub OnPointerCaptureLost(e As PointerCaptureLostEventArgs)
            MyBase.OnPointerCaptureLost(e)
            EndDrag(e.Pointer)
        End Sub

        ''' <summary>Setzt den Zugzustand zurueck und gibt den Fang frei. Der Fang wird nur dann
        ''' freigegeben, wenn er noch bei diesem Regler liegt: nach einem verlorenen Fang gehoert er
        ''' schon jemand anderem, und ihn dort wegzunehmen wuerde dessen Zug abbrechen.</summary>
        Private Sub EndDrag(pointer As IPointer)
            _isDragging = False
            _dragStartX = 0
            _dragStartValue = 0
            _fineActive = False
            _relativeDrag = False
            If pointer IsNot Nothing AndAlso pointer.Captured Is Me Then pointer.Capture(Nothing)
        End Sub

        Protected Overrides Sub OnPointerWheelChanged(e As PointerWheelEventArgs)
            ' Rollt gerade die Leiste um den Regler, kommt der Schritt hier nicht an: siehe
            ' WheelScrollLatch.
            MyBase.OnPointerWheelChanged(e)
            Dim increment = If(WheelIncrement > 0, WheelIncrement, 1.0)
            Value = ClampValue(Value + e.Delta.Y * increment)
            e.Handled = True
        End Sub

        Private Sub SetValueFromPoint(x As Double)
            Dim thumbRadius = 8.0
            Dim usableWidth = Math.Max(1, Bounds.Width - thumbRadius * 2)
            Dim ratio = Math.Max(0, Math.Min(1, (x - thumbRadius) / usableWidth))
            Value = Minimum + (Maximum - Minimum) * ratio
        End Sub

        Private Function GetRatio() As Double
            If Maximum <= Minimum Then Return 0
            Return Math.Max(0, Math.Min(1, (Value - Minimum) / (Maximum - Minimum)))
        End Function

        Private Function ClampValue(value As Double) As Double
            If Double.IsNaN(value) OrElse Double.IsInfinity(value) Then Return Minimum
            Return Math.Max(Minimum, Math.Min(Maximum, value))
        End Function

    End Class

End Namespace
