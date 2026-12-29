Imports System
Imports System.ComponentModel
Imports System.Linq
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media
Imports Avalonia.Threading
Imports FerrumPix.Controls
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Die Ansicht zum Zusammenfuegen eines Panoramas (<see cref="PanoramaViewModel"/>).
    '''
    ''' Hier steht, was an Zeiger und Layout haengt: die Automatik der Werkzeugleiste, Zoom und Verschieben, der
    ''' Zug am Zuschnitt und der Umriss der gewaehlten Aufnahme. Die Rechnung dazu teilt sie mit
    ''' <see cref="MergeView"/> (<see cref="MergeStageGeometry"/>).</summary>
    Public Class PanoramaView
        Inherits UserControl
        Implements IModeView

        ''' <summary>Verweilen bzw. Verlassen, bevor die Leiste in der Automatik auf- oder zuklappt.</summary>
        Private Const ToolHoverDelayMs As Integer = 200
        ''' <summary>Ab dieser Breite traegt der Knopf in den Editor seine Beschriftung.</summary>
        Private Const HeaderLabelWidth As Double = 1200.0

        Private ReadOnly _hoverTimer As New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(ToolHoverDelayMs)}
        Private ReadOnly _viewport As Control
        Private _hoverTarget As Boolean
        Private _model As PanoramaViewModel
        Private _syncingZoomBar As Boolean
        Private _isPanning As Boolean
        Private _dragStart As Point
        Private _dragCenterX, _dragCenterY As Double
        Private _cropDragMode As CropDragMode = CropDragMode.None
        Private _cropDragInitial As Rect
        ''' <summary>Der Zeiger des laufenden Zugs, fuer die Freigabe des Fangs beim Abbruch.</summary>
        Private _gesturePointer As IPointer
        ''' <summary>ESC hat eben einen Zug verworfen und ist noch gedrueckt; die Wiederholungen der
        ''' gehaltenen Taste verliessen sonst die Ansicht.</summary>
        Private _escapeCancelledGesture As Boolean

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AddHandler Me.AttachedToVisualTree, Sub(s, e) Dispatcher.UIThread.Post(Sub() Me.Focus())
            AddHandler _hoverTimer.Tick,
                Sub(s, e)
                    _hoverTimer.Stop()
                    _model?.SetToolSidebarHovered(_hoverTarget)
                End Sub
            _viewport = Me.FindControl(Of Control)("PanoramaStageViewport")
            AddHandler _viewport.PointerWheelChanged, AddressOf OnViewportWheel
            AddHandler _viewport.PointerPressed, AddressOf OnViewportPointerPressed
            AddHandler _viewport.PointerMoved, AddressOf OnViewportPointerMoved
            AddHandler _viewport.PointerReleased, AddressOf OnViewportPointerReleased
            AddHandler _viewport.PointerCaptureLost, AddressOf OnViewportPointerCaptureLost
            AddHandler _viewport.DoubleTapped, AddressOf OnViewportDoubleTapped
            AddHandler _viewport.SizeChanged, Sub(s, e) ApplyView()
            AddHandler Me.DataContextChanged, AddressOf OnPanoramaDataContextChanged
            AddHandler Me.SizeChanged, Sub(s, e) UpdateHeaderLabels()
            Dim zoomSlider = Me.FindControl(Of StageZoomBar)("PanoramaZoomBar")?.Slider
            If zoomSlider IsNot Nothing Then
                AddHandler zoomSlider.PropertyChanged,
                    Sub(s, e)
                        If e.Property Is RoundSlider.ValueProperty AndAlso Not _syncingZoomBar Then
                            MergeStageGeometry.SetZoomPercent(_model, StageZoomBar.SliderToZoom(zoomSlider.Value))
                        End If
                    End Sub
            End If
        End Sub

        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            Dispatcher.UIThread.Post(Sub() Me.Focus())
        End Sub

        ''' <summary>Zeilen der Liste entstehen aus einer Vorlage erst nach dem Sprachdurchlauf ueber das
        ''' Fenster; jede uebersetzt ihren Teilbaum selbst.</summary>
        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Visual)
            If itemRoot IsNot Nothing Then LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        Private Sub OnPanoramaDataContextChanged(sender As Object, e As EventArgs)
            If _model IsNot Nothing Then RemoveHandler _model.PropertyChanged, AddressOf OnModelPropertyChanged
            _model = TryCast(DataContext, PanoramaViewModel)
            If _model IsNot Nothing Then AddHandler _model.PropertyChanged, AddressOf OnModelPropertyChanged
            ApplyView()
        End Sub

        Private Sub OnModelPropertyChanged(sender As Object, e As PropertyChangedEventArgs)
            Select Case e.PropertyName
                Case NameOf(PanoramaViewModel.ZoomFactor), NameOf(PanoramaViewModel.ViewCenterX), NameOf(PanoramaViewModel.ViewCenterY),
                     NameOf(PanoramaViewModel.ResultBitmap)
                    Dispatcher.UIThread.Post(AddressOf ApplyView, DispatcherPriority.Render)
                Case NameOf(PanoramaViewModel.CropFrame)
                    PositionCropFrame()
                Case NameOf(PanoramaViewModel.SelectedRow), NameOf(PanoramaViewModel.IsShotShownAlone)
                    PositionOutline()
            End Select
        End Sub

        Private Sub UpdateHeaderLabels()
            Dim label = Me.FindControl(Of Control)("PanoramaOpenInEditorLabel")
            If label IsNot Nothing Then label.IsVisible = Bounds.Width >= HeaderLabelWidth
        End Sub

        ' ── Werkzeugleiste ────────────────────────────────────────────────────

        Private Sub OnToolSidebarPointerEntered(sender As Object, e As PointerEventArgs)
            ScheduleHover(True)
        End Sub

        Private Sub OnToolSidebarPointerExited(sender As Object, e As PointerEventArgs)
            ScheduleHover(False)
        End Sub

        ''' <summary>Kehrt der Zeiger vor Ablauf zurueck, haelt das ein ausstehendes Zuklappen an.</summary>
        Private Sub ScheduleHover(value As Boolean)
            _hoverTimer.Stop()
            _hoverTarget = value
            _hoverTimer.Start()
        End Sub

        ' ── Buehne ────────────────────────────────────────────────────────────

        ''' <summary>Das Panorama, wie es nach Zoom und Verschieben auf dem Bildschirm liegt.</summary>
        Private Function DisplayedRect() As Rect?
            Return MergeStageGeometry.DisplayedRect(_viewport, _model?.ResultBitmap, _model)
        End Function

        Private Sub ApplyView()
            Dim canvas = Me.FindControl(Of Control)("PanoramaStageCanvas")
            If _model Is Nothing OrElse canvas Is Nothing Then Return
            MergeStageGeometry.ApplyTransform(_viewport, canvas, _model.ResultBitmap, _model)
            SyncZoomBar()
            PositionOutline()
            PositionCropFrame()
        End Sub

        Private Sub SyncZoomBar()
            Dim bar = Me.FindControl(Of StageZoomBar)("PanoramaZoomBar")
            If bar Is Nothing Then Return
            Dim percent = MergeStageGeometry.ZoomPercent(_model)
            _syncingZoomBar = True
            If bar.Slider IsNot Nothing Then bar.Slider.Value = StageZoomBar.ZoomToSlider(percent)
            _syncingZoomBar = False
            If bar.PercentText IsNot Nothing Then bar.PercentText.Text = $"{CInt(Math.Round(percent))}%"
        End Sub

        ''' <summary>Zeichnet den Umriss der gewaehlten Aufnahme; steht sie allein, braucht es ihn nicht.</summary>
        Private Sub PositionOutline()
            Dim outline = Me.FindControl(Of Avalonia.Controls.Shapes.Path)("PanoramaShotOutline")
            If outline Is Nothing Then Return
            Dim image = DisplayedRect()
            Dim lines = If(_model Is Nothing OrElse _model.IsShotShownAlone OrElse Not image.HasValue, Nothing, _model.SelectedOutline())
            If lines Is Nothing OrElse lines.Count = 0 Then
                outline.IsVisible = False
                outline.Data = Nothing
                Return
            End If
            Dim r = image.Value
            Dim geometry As New StreamGeometry()
            Using context = geometry.Open()
                For Each line In lines
                    context.BeginFigure(New Point(r.Left + line(0).X * r.Width, r.Top + line(0).Y * r.Height), False)
                    For Each p In line.Skip(1)
                        context.LineTo(New Point(r.Left + p.X * r.Width, r.Top + p.Y * r.Height))
                    Next
                    context.EndFigure(False)
                Next
            End Using
            outline.Data = geometry
            outline.IsVisible = True
        End Sub

        ' ── Zuschnitt ─────────────────────────────────────────────────────────

        Private Function CropScreenRect() As Rect?
            Return MergeStageGeometry.ToScreen(_model?.CropFrame, DisplayedRect())
        End Function

        ''' <summary>Legt Rahmen und abgedunkelte Flaechen ueber das Panorama; die Griffe nur im Werkzeug.</summary>
        Private Sub PositionCropFrame()
            Dim frame = Me.FindControl(Of CropFrame)("PanoramaCropFrame")
            Dim shades = {"PanoramaCropShadeTop", "PanoramaCropShadeBottom", "PanoramaCropShadeLeft", "PanoramaCropShadeRight"}.
                Select(Function(name) Me.FindControl(Of Border)(name)).ToArray()
            If frame Is Nothing Then Return
            Dim pixel = _model?.CropPixelRect()
            MergeStageGeometry.PlaceCrop(frame, shades, CropScreenRect(), DisplayedRect(), _model IsNot Nothing AndAlso _model.IsCropToolActive,
                                         If(pixel.HasValue, $"{pixel.Value.Width} × {pixel.Value.Height} px", ""))
        End Sub

        ''' <summary>Faengt einen Zug am Rahmen an, wenn der Druck Kante, Ecke oder Inneres trifft.</summary>
        Private Function TryStartCropDrag(e As PointerPressedEventArgs) As Boolean
            Dim crop = CropScreenRect()
            If Not _model.IsCropToolActive OrElse Not _model.IsIdle OrElse Not crop.HasValue Then Return False
            Dim p = e.GetPosition(_viewport)
            Dim mode = CropFrameDrag.HitTest(crop.Value, p)
            If mode = CropDragMode.None Then Return False
            _cropDragMode = mode
            _cropDragInitial = crop.Value
            _dragStart = p
            e.Pointer.Capture(_viewport)
            e.Handled = True
            Return True
        End Function

        Private Sub UpdateCropDrag(e As PointerEventArgs)
            Dim image = DisplayedRect()
            If Not image.HasValue OrElse image.Value.Width <= 0 OrElse image.Value.Height <= 0 Then Return
            Dim pixels = _model.FrameAreaSize()
            _model.SetCropFrame(MergeStageGeometry.DraggedFrame(_cropDragMode, _cropDragInitial, e.GetPosition(_viewport) - _dragStart, image.Value,
                                                                pixels.Width, pixels.Height, e.KeyModifiers))
        End Sub

        ' ── Zoom und Verschieben ──────────────────────────────────────────────

        Private Sub OnZoomOutClick(sender As Object, e As RoutedEventArgs)
            MergeStageGeometry.StepZoom(_model, -1)
        End Sub

        Private Sub OnZoomInClick(sender As Object, e As RoutedEventArgs)
            MergeStageGeometry.StepZoom(_model, 1)
        End Sub

        Private Sub OnZoomActualClick(sender As Object, e As RoutedEventArgs)
            MergeStageGeometry.SetZoomPercent(_model, 100.0)
        End Sub

        Private Sub OnZoomFitClick(sender As Object, e As RoutedEventArgs)
            _model?.ResetView()
        End Sub

        ''' <summary>Mausrad zoomt am Zeiger; mit STRG blaettert es durch die Aufnahmen.</summary>
        Private Sub OnViewportWheel(sender As Object, e As PointerWheelEventArgs)
            If _model Is Nothing OrElse e.Delta.Y = 0 Then Return
            If e.KeyModifiers.HasFlag(KeyModifiers.Control) Then
                If _model.IsIdle Then _model.SelectNeighborShot(If(e.Delta.Y < 0, 1, -1))
                e.Handled = True
                Return
            End If
            If MergeStageGeometry.ZoomWithWheel(_viewport, _model.ResultBitmap, _model, e.GetPosition(_viewport), e.Delta.Y) Then e.Handled = True
        End Sub

        Private Sub OnViewportPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If _model Is Nothing Then Return
            Dim properties = e.GetCurrentPoint(_viewport).Properties
            If Not properties.IsLeftButtonPressed AndAlso Not properties.IsMiddleButtonPressed Then Return
            Me.Focus()
            ' Eine zweite Taste waehrend eines Zugs beginnt keinen neuen.
            If IsDragRunning() Then Return
            _gesturePointer = e.Pointer
            _model.BeginGesture()
            If Not properties.IsMiddleButtonPressed AndAlso TryStartCropDrag(e) Then Return
            _isPanning = True
            _dragStart = e.GetPosition(_viewport)
            _dragCenterX = _model.ViewCenterX
            _dragCenterY = _model.ViewCenterY
            e.Pointer.Capture(_viewport)
            e.Handled = True
        End Sub

        Private Sub OnViewportPointerMoved(sender As Object, e As PointerEventArgs)
            If _model Is Nothing Then Return
            If _cropDragMode <> CropDragMode.None Then
                UpdateCropDrag(e)
                Return
            End If
            If _isPanning Then
                Dim fitted = MergeStageGeometry.FittedRect(_viewport, _model.ResultBitmap)
                If Not fitted.HasValue Then Return
                Dim p = e.GetPosition(_viewport)
                Dim zoom = _model.ZoomFactor
                _model.SetView(zoom, _dragCenterX - (p.X - _dragStart.X) / (zoom * fitted.Value.Width),
                               _dragCenterY - (p.Y - _dragStart.Y) / (zoom * fitted.Value.Height))
                Return
            End If
            Dim crop = If(_model.IsCropToolActive, CropScreenRect(), CType(Nothing, Rect?))
            Dim overFrame = crop.HasValue AndAlso CropFrameDrag.HitTest(crop.Value, e.GetPosition(_viewport)) <> CropDragMode.None
            If overFrame Then
                If _viewport.Cursor Is Nothing Then _viewport.Cursor = New Cursor(StandardCursorType.SizeAll)
            ElseIf _viewport.Cursor IsNot Nothing Then
                _viewport.Cursor = Nothing
            End If
        End Sub

        Private Sub OnViewportPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If FinishDrag() Then e.Pointer.Capture(Nothing)
        End Sub

        ''' <summary>Der Zeiger kann ohne Loslassen weggenommen werden, etwa durch einen Dialog; dann endet der Zug
        ''' wie beim Loslassen.</summary>
        Private Sub OnViewportPointerCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            FinishDrag()
        End Sub

        ''' <summary>Beendet den laufenden Zug. True, wenn es einen gab.</summary>
        Private Function FinishDrag() As Boolean
            Dim active = IsDragRunning()
            _isPanning = False
            _cropDragMode = CropDragMode.None
            ' Beim Abbruch kommt der Verlust des Fangs hier an, bevor der Stand davor zurueck ist.
            If active Then _model?.CompleteGesture()
            Return active
        End Function

        Private Function IsDragRunning() As Boolean
            Return _isPanning OrElse _cropDragMode <> CropDragMode.None
        End Function

        ''' <summary>ESC waehrend eines Zugs verwirft genau ihn, wie in <see cref="MergeView"/> und im
        ''' Editor. True: die Taste ist verbraucht.</summary>
        Private Function CancelDragOnEscape() As Boolean
            If _escapeCancelledGesture Then Return True
            If Not IsDragRunning() Then Return False
            Dim panned = _isPanning
            ' Zuerst die Merker, dann der Fang: sein Verlust und das Loslassen finden so keinen Zug mehr.
            _isPanning = False
            _cropDragMode = CropDragMode.None
            Dim pointer = _gesturePointer
            _gesturePointer = Nothing
            pointer?.Capture(Nothing)
            If panned Then _model.SetView(_model.ZoomFactor, _dragCenterX, _dragCenterY)
            _model.CancelGesture()
            _escapeCancelledGesture = True
            Return True
        End Function

        ''' <summary>Doppelklick: vom Einpassen auf 100 % und zurueck, an der Stelle unter dem Zeiger.</summary>
        Private Sub OnViewportDoubleTapped(sender As Object, e As TappedEventArgs)
            If _model Is Nothing Then Return
            MergeStageGeometry.ToggleActualSize(_viewport, _model.ResultBitmap, _model, e.GetPosition(_viewport))
            e.Handled = True
        End Sub

        ' ── Tasten ────────────────────────────────────────────────────────────

        ''' <summary>Dieselben Tasten wie in <see cref="MergeView"/>, soweit es das Werkzeug hier gibt: ESC zurueck
        ''' (waehrend eines Zugs verwirft es nur ihn),
        ''' BILD HOCH und BILD RUNTER die Aufnahme, C Zuschnitt, O Naehte, X gehalten die Aufnahme allein, 0 und F
        ''' einpassen, Z 100 %, STRG+E Editor; dazu H die Hand. In einem Eingabefeld gehoeren die Tasten dem
        ''' Feld, bis auf ESC.</summary>
        Private Sub OnPanoramaKeyDown(sender As Object, e As KeyEventArgs)
            Dim model = _model
            If model Is Nothing Then Return
            If e.Key <> Key.Escape AndAlso PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            Dim isPlain = e.KeyModifiers = KeyModifiers.None
            Select Case e.Key
                Case Key.Escape
                    If Not CancelDragOnEscape() Then model.BackCommand.Execute(Nothing)
                Case Key.PageDown
                    If model.IsIdle Then model.SelectNeighborShot(1)
                Case Key.PageUp
                    If model.IsIdle Then model.SelectNeighborShot(-1)
                Case Key.E
                    If Not PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) Then Return
                    If model.CanOpenInEditor Then model.OpenInEditorCommand.Execute(Nothing)
                Case Key.H
                    If Not isPlain Then Return
                    model.SelectHandCommand.Execute(Nothing)
                Case Key.C
                    If Not isPlain OrElse Not model.HasResult Then Return
                    model.ToggleCropToolCommand.Execute(Nothing)
                Case Key.O
                    If Not isPlain OrElse Not model.HasResult Then Return
                    model.ToggleSeamsCommand.Execute(Nothing)
                Case Key.X
                    If Not isPlain Then Return
                    model.HoldShot = True
                Case Key.D0, Key.NumPad0, Key.F
                    If Not isPlain Then Return
                    model.ResetView()
                Case Key.Z
                    If Not isPlain Then Return
                    If model.IsZoomActualActive Then model.ResetView() Else MergeStageGeometry.SetZoomPercent(model, 100.0)
                Case Else
                    Return
            End Select
            e.Handled = True
        End Sub

        ''' <summary>Loslassen von X (oder Fokus weg) zeigt wieder das Panorama.</summary>
        Private Sub OnPanoramaKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Escape Then _escapeCancelledGesture = False
            If e.Key = Key.X AndAlso _model IsNot Nothing Then _model.HoldShot = False
        End Sub

        Private Sub OnPanoramaLostFocus(sender As Object, e As RoutedEventArgs)
            ' Ohne Fokus kommt das Loslassen von ESC hier nicht mehr an.
            If Not IsKeyboardFocusWithin Then _escapeCancelledGesture = False
            If _model IsNot Nothing AndAlso Not IsKeyboardFocusWithin Then _model.HoldShot = False
        End Sub

    End Class

End Namespace
