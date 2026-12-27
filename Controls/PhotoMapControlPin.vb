Imports System.Windows.Input
Imports Avalonia
Imports Avalonia.Input
Imports Avalonia.Media
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>Die Stecknadel der Karte, fuer den Dialog "Aufnahmeort setzen". Ohne
    ''' <see cref="PinEnabled"/> ist nichts davon wirksam; die Karte der Galerie laesst es aus.
    '''
    ''' <para>ZWEI RICHTUNGEN, KEIN KREIS. Kommt eine Stelle von aussen (<see cref="Pin"/>, aus dem
    ''' Feld des Dialogs), stellt sich die Karte darauf ein. Setzt der Nutzer die Nadel auf der
    ''' Karte, geht die Stelle ueber <see cref="PinCommand"/> hinaus und kommt als
    ''' <see cref="Pin"/> zurueck; an <see cref="_publishedPin"/> erkennt die Karte sie wieder und
    ''' bleibt stehen, statt unter dem Zeiger wegzuspringen.</para></summary>
    Partial Public Class PhotoMapControl

        ''' <summary>So nah geht die Karte an eine Stelle heran, die von aussen kommt: ein Ort mit
        ''' seinen Strassen. Wer schon naeher dran ist, behaelt seine Stufe.</summary>
        Public Const PinZoom As Integer = 13
        ''' <summary>Weiter weg als bei einer Nadel: hier war man zuletzt, der genaue Ort fehlt noch.</summary>
        Public Const StartPlaceZoom As Integer = 11
        Private Const PinHeadRadius As Double = 11
        Private Const PinHeadOffset As Double = 25

        Public Shared ReadOnly PinEnabledProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of PhotoMapControl, Boolean)(NameOf(PinEnabled), False)
        Public Shared ReadOnly PinProperty As StyledProperty(Of MapCoordinate) =
            AvaloniaProperty.Register(Of PhotoMapControl, MapCoordinate)(NameOf(Pin))
        Public Shared ReadOnly StartPlaceProperty As StyledProperty(Of MapCoordinate) =
            AvaloniaProperty.Register(Of PhotoMapControl, MapCoordinate)(NameOf(StartPlace))
        Public Shared ReadOnly PinCommandProperty As StyledProperty(Of ICommand) =
            AvaloniaProperty.Register(Of PhotoMapControl, ICommand)(NameOf(PinCommand))

        ''' <summary>Ob ein Klick die Nadel setzt.</summary>
        Public Property PinEnabled As Boolean
            Get
                Return GetValue(PinEnabledProperty)
            End Get
            Set(value As Boolean)
                SetValue(PinEnabledProperty, value)
            End Set
        End Property

        ''' <summary>Wo die Nadel steckt, Nothing ohne Nadel.</summary>
        Public Property Pin As MapCoordinate
            Get
                Return GetValue(PinProperty)
            End Get
            Set(value As MapCoordinate)
                SetValue(PinProperty, value)
            End Set
        End Property

        ''' <summary>Wo die Karte beim Oeffnen steht, solange es keine Nadel gibt. Nothing zeigt die
        ''' Uebersicht.</summary>
        Public Property StartPlace As MapCoordinate
            Get
                Return GetValue(StartPlaceProperty)
            End Get
            Set(value As MapCoordinate)
                SetValue(StartPlaceProperty, value)
            End Set
        End Property

        ''' <summary>Wird mit der neuen Stelle (MapCoordinate) gerufen, wenn der Nutzer die Nadel
        ''' gesetzt oder losgelassen hat.</summary>
        Public Property PinCommand As ICommand
            Get
                Return GetValue(PinCommandProperty)
            End Get
            Set(value As ICommand)
                SetValue(PinCommandProperty, value)
            End Set
        End Property

        ''' <summary>Wie lange die Karte wartet, bevor sie einer Stelle von aussen folgt. Beim Tippen
        ''' ist jede Zwischenstufe schon eine gueltige Koordinate; ohne die Pause holte die Karte
        ''' Kacheln fuer lauter Orte, die niemand meint.</summary>
        Public Property PinFollowDelay As TimeSpan = TimeSpan.FromMilliseconds(350)

        Private _publishedPin As MapCoordinate
        Private _draggedPin As MapCoordinate
        Private _pinGrabbed As Boolean
        Private _pinGrabOffset As Vector
        Private _pressClickCount As Integer
        Private _pinFollowTimer As DispatcherTimer
        Private ReadOnly _pinTips As New List(Of Point)()
        Private Shared ReadOnly PinShape As Geometry = BuildPinShape()

        Private Shared Function BuildPinShape() As Geometry
            Dim shape = New StreamGeometry()
            Using path = shape.Open()
                path.BeginFigure(New Point(0, 0), True)
                path.CubicBezierTo(New Point(-2, -8), New Point(-PinHeadRadius, -15), New Point(-PinHeadRadius, -PinHeadOffset))
                path.ArcTo(New Point(PinHeadRadius, -PinHeadOffset), New Size(PinHeadRadius, PinHeadRadius), 0, False, SweepDirection.Clockwise)
                path.CubicBezierTo(New Point(PinHeadRadius, -15), New Point(2, -8), New Point(0, 0))
                path.EndFigure(True)
            End Using
            Return shape
        End Function

        Private Sub OnPinPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            If change.Property Is PinProperty Then
                Dim arrived = TryCast(change.NewValue, MapCoordinate)
                If arrived Is Nothing OrElse Not arrived.Matches(_publishedPin) Then
                    _publishedPin = Nothing
                    _pinFollowTimer?.Stop()
                    ' Vor dem ersten Zeichnen richtet sich die Karte ohnehin an der Nadel aus.
                    If arrived IsNot Nothing AndAlso Not _needsFit Then StartPinFollow()
                End If
                InvalidateVisual()
            ElseIf change.Property Is IsFocusedProperty Then
                If PinEnabled Then InvalidateVisual()
            ElseIf change.Property Is BoundsProperty Then
                If PinEnabled Then KeepCenter(change)
            End If
        End Sub

        ''' <summary>Aendert die Karte ihre Groesse, weil darueber Treffer erscheinen oder
        ''' verschwinden, bleibt ihre Mitte stehen.</summary>
        Private Sub KeepCenter(change As AvaloniaPropertyChangedEventArgs)
            Dim oldSize = DirectCast(change.OldValue, Rect).Size
            Dim newSize = DirectCast(change.NewValue, Rect).Size
            If _needsFit OrElse oldSize = newSize OrElse oldSize.Width <= 0 OrElse oldSize.Height <= 0 Then Return
            _originX += (oldSize.Width - newSize.Width) / 2
            _originY += (oldSize.Height - newSize.Height) / 2
            ClampOrigin(newSize)
            InvalidateVisual()
        End Sub

        Private Sub StartPinFollow()
            If _pinFollowTimer Is Nothing Then
                _pinFollowTimer = New DispatcherTimer()
                AddHandler _pinFollowTimer.Tick,
                    Sub(sender As Object, e As EventArgs)
                        _pinFollowTimer.Stop()
                        FollowPin()
                    End Sub
            End If
            _pinFollowTimer.Interval = PinFollowDelay
            _pinFollowTimer.Start()
        End Sub

        Private Sub FollowPin()
            If Pin Is Nothing Then Return
            Dim size = Bounds.Size
            If size.Width <= 0 OrElse size.Height <= 0 Then
                _needsFit = True
                InvalidateVisual()
                Return
            End If
            If _zoom < PinZoom Then
                _zoom = PinZoom
                ResetLoadsForZoomChange()
                PublishZoom()
            End If
            CenterOn(Pin.Latitude, Pin.Longitude, size)
            InvalidateVisual()
        End Sub

        ''' <summary>Der Anfang und die Taste F: die Nadel, sonst der Startort, sonst die Uebersicht.
        ''' False heisst Uebersicht.</summary>
        Private Function FitToPin(size As Size) As Boolean
            Dim target = If(Pin, StartPlace)
            If target Is Nothing Then Return False
            _zoom = If(Pin Is Nothing, StartPlaceZoom, PinZoom)
            CenterOn(target.Latitude, target.Longitude, size)
            Return True
        End Function

        ''' <summary>Welche Stelle unter diesem Punkt liegt, auf sechs Nachkommastellen wie im Feld.
        ''' Oestlich der Datumsgrenze geht es bei -180 weiter, ueber den Rand der Karte hinaus gilt
        ''' die letzte Breite, die sie zeigt.</summary>
        Private Function CoordinateAt(position As Point) As MapCoordinate
            Dim world = WorldSize(_zoom)
            Dim worldX = (_originX + position.X) Mod world
            If worldX < 0 Then worldX += world
            Dim worldY = Math.Max(0, Math.Min(world, _originY + position.Y))
            Dim longitude = Math.Round(WorldXToLongitude(worldX, _zoom), 6)
            If longitude >= 180 Then longitude -= 360
            ' Die Null dazu macht aus einem "-0", das im Feld als -0.000000 stuende, eine 0.
            Return New MapCoordinate(Math.Round(WorldYToLatitude(worldY, _zoom), 6) + 0.0, longitude + 0.0)
        End Function

        Private Function HitPin(position As Point) As Point?
            For Each tip In _pinTips
                If Math.Abs(position.X - tip.X) <= PinHeadRadius + 4 AndAlso
                   position.Y <= tip.Y + 4 AndAlso position.Y >= tip.Y - PinHeadOffset - PinHeadRadius - 4 Then Return tip
            Next
            Return Nothing
        End Function

        ''' <summary>Beginnt eine Geste. Auf der Nadel wird sie verschoben, daneben die Karte.</summary>
        Private Sub BeginPinPress(e As PointerPressedEventArgs)
            _pinFollowTimer?.Stop()
            _pressClickCount = e.ClickCount
            _draggedPin = Nothing
            Dim tip = If(_attributionRect.Contains(_dragStart), Nothing, HitPin(_dragStart))
            _pinGrabbed = tip.HasValue
            If tip.HasValue Then _pinGrabOffset = _dragStart - tip.Value
        End Sub

        Private Sub DragPin(position As Point)
            ' Im Fenster halten: eine Nadel ausserhalb sieht niemand, und dort liesse man sie los.
            Dim tip = position - _pinGrabOffset
            tip = New Point(Math.Max(0, Math.Min(Bounds.Width, tip.X)), Math.Max(0, Math.Min(Bounds.Height, tip.Y)))
            _draggedPin = CoordinateAt(tip)
            InvalidateVisual()
        End Sub

        Private Sub PublishPin(coordinate As MapCoordinate)
            _publishedPin = coordinate
            SetCurrentValue(PinProperty, coordinate)
            Dim command = PinCommand
            If command IsNot Nothing AndAlso command.CanExecute(coordinate) Then command.Execute(coordinate)
            InvalidateVisual()
        End Sub

        ''' <summary>Ein Klick ohne Ziehen. Auf der Nadel aendert er nichts, und der zweite Klick
        ''' eines Doppelklicks zoomt nur: die Nadel hat schon der erste gesetzt.</summary>
        Private Sub ClickForPin(position As Point)
            If _pinGrabbed OrElse _pressClickCount > 1 Then Return
            PublishPin(CoordinateAt(position))
        End Sub

        ''' <summary>Der Doppelklick zoomt an der Nadel statt am Zeiger. Der erste Klick kann Treffer
        ''' ueber der Karte weggeraeumt haben, dann liegt unter dem Zeiger schon eine andere Stelle.</summary>
        Private Function DoubleClickAnchor(position As Point) As Point
            If Not PinEnabled OrElse Pin Is Nothing OrElse _pinTips.Count = 0 Then Return position
            Dim world = WorldSize(_zoom)
            Dim x = LongitudeToWorldX(Pin.Longitude, _zoom) - _originX
            x += Math.Round((position.X - x) / world) * world
            Dim anchor = New Point(x, LatitudeToWorldY(Pin.Latitude, _zoom) - _originY)
            Return If(New Rect(Bounds.Size).Contains(anchor), anchor, position)
        End Function

        Private Sub DrawPin(context As DrawingContext, size As Size)
            _pinTips.Clear()
            Dim shown = If(_draggedPin, Pin)
            If shown IsNot Nothing Then
                Dim world = WorldSize(_zoom)
                Dim screenY = LatitudeToWorldY(shown.Latitude, _zoom) - _originY
                Dim baseX = LongitudeToWorldX(shown.Longitude, _zoom) - _originX
                Dim shadow = New Pen(New SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 4)
                Dim outline = New Pen(Brushes.White, 2)
                If screenY >= -4 AndAlso screenY <= size.Height + PinHeadOffset + PinHeadRadius Then
                    ' Auf kleinen Stufen liegt dieselbe Stelle mehrfach im Fenster, wie die Haeufchen.
                    Dim firstCopy = CLng(Math.Ceiling((-PinHeadRadius - baseX) / world))
                    Dim lastCopy = CLng(Math.Floor((size.Width + PinHeadRadius - baseX) / world))
                    For copy = firstCopy To lastCopy
                        Dim tip = New Point(baseX + copy * world, screenY)
                        Using context.PushTransform(Matrix.CreateTranslation(tip.X, tip.Y))
                            context.DrawGeometry(Nothing, shadow, PinShape)
                            context.DrawGeometry(AccentBrush, outline, PinShape)
                            context.DrawEllipse(Brushes.White, Nothing, New Point(0, -PinHeadOffset), 4, 4)
                        End Using
                        _pinTips.Add(tip)
                    Next
                End If
            End If
        End Sub

        ''' <summary>Im Dialog wandert der Fokus mit TAB; ohne Rahmen saehe man nicht, dass die
        ''' Pfeiltasten gerade der Karte gelten.</summary>
        Private Sub DrawFocusFrame(context As DrawingContext, size As Size)
            If Not IsFocused Then Return
            context.DrawRectangle(Nothing, New Pen(AccentBrush, 2), New Rect(size).Deflate(1), 6, 6)
        End Sub

    End Class

End Namespace
