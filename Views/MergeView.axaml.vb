Imports System
Imports System.ComponentModel
Imports System.Linq
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media
Imports Avalonia.Threading
Imports FerrumPix.Controls
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Die Arbeitsflaeche zum Zusammenfuegen (<see cref="MergeViewModel"/>). Behalten wie
    ''' jede Modusansicht; der Fokus kommt beim Betreten, damit ESC und die Tasten wirken.
    '''
    ''' Hier steht, was an Zeiger und Layout haengt: die Automatik der Werkzeugleiste, Zoom und
    ''' Verschieben beider Flaechen (der Zustand liegt im Modell, in Anteilen des Bildes), Wahl per ALT,
    ''' ALT und Klick, und der Zeiger in der Farbe der Aufnahme.</summary>
    Public Class MergeView
        Inherits UserControl
        Implements IModeView

        ''' <summary>Verweilen bzw. Verlassen, bevor die Leiste in der Automatik auf- oder zuklappt, wie
        ''' im Editor.</summary>
        Private Const ToolHoverDelayMs As Integer = 200


        Private ReadOnly _hoverTimer As New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(ToolHoverDelayMs)}
        Private _hoverTarget As Boolean
        Private _model As MergeViewModel
        Private _dragViewport As Control
        Private _dragStart As Point
        Private _dragCenterX, _dragCenterY As Double
        Private _dragMoved As Boolean
        ''' <summary>Die Flaeche, auf der gerade ein Strich in die Maske laeuft, Nothing ohne.</summary>
        Private _paintViewport As Control
        ''' <summary>Die Flaeche, auf der gerade eine Form (Verlauf, Rechteck, Lasso) gezogen wird.</summary>
        Private _shapeViewport As Control
        ''' <summary>Die Flaeche, auf der gerade ein Griff eines Verlaufs gezogen wird.</summary>
        Private _handleViewport As Control

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AddHandler Me.AttachedToVisualTree, Sub(s, e) Dispatcher.UIThread.Post(Sub() Me.Focus())
            AddHandler _hoverTimer.Tick,
                Sub(s, e)
                    _hoverTimer.Stop()
                    _model?.SetToolSidebarHovered(_hoverTarget)
                End Sub
            For Each viewportName In {"MergeStageViewport"}
                Dim viewport = Me.FindControl(Of Control)(viewportName)
                If viewport Is Nothing Then Continue For
                AddHandler viewport.PointerWheelChanged, AddressOf OnViewportWheel
                AddHandler viewport.PointerPressed, AddressOf OnViewportPointerPressed
                AddHandler viewport.PointerMoved, AddressOf OnViewportPointerMoved
                AddHandler viewport.PointerReleased, AddressOf OnViewportPointerReleased
                AddHandler viewport.PointerCaptureLost, AddressOf OnViewportPointerCaptureLost
                AddHandler viewport.PointerExited, Sub(s, e) HideCursorMark()
                AddHandler viewport.DoubleTapped, AddressOf OnViewportDoubleTapped
                AddHandler viewport.SizeChanged, Sub(s, e) ApplyView()
            Next
            AddHandler Me.DataContextChanged, AddressOf OnMergeDataContextChanged
            AddHandler Me.SizeChanged, Sub(s, e) UpdateHeaderLabels()
            ApplySplitterLabels()
            ' Staerke der Maske: neu gerechnet wird erst beim Loslassen des Reglers.
            Dim strength = Me.FindControl(Of Control)("MergeMaskStrength")
            If strength IsNot Nothing Then AddHandler strength.PointerCaptureLost, Sub(s, e) _model?.CommitMaskStrength()
            ' Der Regler der Zoom-Gruppe (Controls/StageZoomBar) wie im Editor.
            Dim zoomSlider = Me.FindControl(Of StageZoomBar)("MergeZoomBar")?.Slider
            If zoomSlider IsNot Nothing Then
                AddHandler zoomSlider.PropertyChanged,
                    Sub(s, e)
                        If e.Property Is RoundSlider.ValueProperty AndAlso Not _syncingZoomBar Then SetZoomPercent(StageZoomBar.SliderToZoom(zoomSlider.Value))
                    End Sub
            End If
        End Sub

        ''' <summary>Zeilen der Liste entstehen aus einer Vorlage erst nach dem Sprachdurchlauf ueber das
        ''' Fenster; jede uebersetzt ihren Teilbaum selbst (der Hinweis am Haken), wie in der
        ''' Personenverwaltung.</summary>
        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Visual)
            If itemRoot IsNot Nothing Then FerrumPix.Services.LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        Private Sub OnLocalizedFlyoutOpened(sender As Object, e As EventArgs)
            LocalizeFlyoutContent(sender)
        End Sub

        ''' <summary>Ein Eintrag im Flyout der Ebenenausgabe schliesst es (der Befehl laeuft ueber die Bindung).</summary>
        Private Sub OnExportLayersClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            CloseContainingFlyout(sender)
        End Sub

        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            Dispatcher.UIThread.Post(Sub() Me.Focus())
            ApplySplitterLabels()
        End Sub

        ''' <summary>Die Schilder am Teiler heissen hier "Aufnahme" und "Ergebnis" (im Editor "Vorher"
        ''' und "Nachher"). "Aufnahme" allein ist schon als Aufnahmedatum uebersetzt ("Taken"), deshalb
        ''' ein eigener Text, der im Deutschen ebenfalls "Aufnahme" lautet.</summary>
        Private Sub ApplySplitterLabels()
            Me.FindControl(Of CompareSplitter)("MergeCompareSplitter")?.SetLabels(
                LocalizationService.T("Aufnahme am Teiler"), LocalizationService.T("Ergebnis"))
        End Sub

        Private Sub OnMergeDataContextChanged(sender As Object, e As EventArgs)
            If _model IsNot Nothing Then RemoveHandler _model.PropertyChanged, AddressOf OnModelPropertyChanged
            _model = TryCast(DataContext, MergeViewModel)
            If _model IsNot Nothing Then AddHandler _model.PropertyChanged, AddressOf OnModelPropertyChanged
            ApplyView()
        End Sub

        Private Sub OnModelPropertyChanged(sender As Object, e As PropertyChangedEventArgs)
            Select Case e.PropertyName
                Case NameOf(MergeViewModel.ZoomFactor), NameOf(MergeViewModel.ViewCenterX), NameOf(MergeViewModel.ViewCenterY),
                     NameOf(MergeViewModel.ShotBitmap), NameOf(MergeViewModel.ResultBitmap),
                     NameOf(MergeViewModel.ShowCompare), NameOf(MergeViewModel.ComparePosition), NameOf(MergeViewModel.HoldShot)
                    Dispatcher.UIThread.Post(AddressOf ApplyView, DispatcherPriority.Render)
                Case NameOf(MergeViewModel.GradientGeometry)
                    PositionGradientOverlays()
                Case NameOf(MergeViewModel.LassoPath)
                    PositionLassoOverlay()
                Case NameOf(MergeViewModel.CropFrame)
                    PositionCropFrame()
                Case NameOf(MergeViewModel.AlignmentRegionFrame)
                    PositionRegionFrame()
                Case NameOf(MergeViewModel.Title)
                    ' Neue Sprache: die Schilder am Teiler neu setzen.
                    ApplySplitterLabels()
            End Select
        End Sub

        ''' <summary>Greifradius der Verlaufs-Griffe in Bildschirmpunkten, wie im Editor.</summary>
        Private Const GradientSlopPixels As Double = 18.0

        ''' <summary>Das Bild einer Flaeche, wie es nach Zoom und Verschieben auf dem Bildschirm liegt.</summary>
        Private Function DisplayedRect(viewport As Control) As Rect?
            Dim fitted = FittedRect(viewport, BitmapOf(viewport))
            If Not fitted.HasValue OrElse _model Is Nothing Then Return Nothing
            Dim r = fitted.Value
            Dim z = _model.ZoomFactor
            Dim cx = viewport.Bounds.Width / 2, cy = viewport.Bounds.Height / 2
            Dim tx = -z * (_model.ViewCenterX - 0.5) * r.Width
            Dim ty = -z * (_model.ViewCenterY - 0.5) * r.Height
            Return New Rect(cx + z * (r.Left - cx) + tx, cy + z * (r.Top - cy) + ty, z * r.Width, z * r.Height)
        End Function

        ''' <summary>Legt Achse und Griffe des bedienten Verlaufs ueber beide Flaechen (die Geometrie in
        ''' Prozent des Bildes kommt aus dem Modell), wie PositionGradientOverlay im Editor.</summary>
        Private Sub PositionGradientOverlays()
            For Each pair In {("MergeStageViewport", "MergeGradientOverlay")}
                Dim viewport = Me.FindControl(Of Control)(pair.Item1)
                Dim overlay = Me.FindControl(Of GradientMaskOverlayControl)(pair.Item2)
                If viewport Is Nothing OrElse overlay Is Nothing Then Continue For
                Dim geo = _model?.GradientGeometry
                Dim rect = DisplayedRect(viewport)
                If geo Is Nothing OrElse Not rect.HasValue OrElse rect.Value.Width <= 0 OrElse rect.Value.Height <= 0 Then
                    overlay.IsVisible = False
                    overlay.GeometryValues = Nothing
                    Continue For
                End If
                Dim r = rect.Value
                overlay.GeometryValues = New Double() {geo(0) / 100.0 * r.Width, geo(1) / 100.0 * r.Height,
                                                       geo(2) / 100.0 * r.Width, geo(3) / 100.0 * r.Height,
                                                       geo(4), geo(5), geo(6), geo(7)}
                Canvas.SetLeft(overlay, r.Left)
                Canvas.SetTop(overlay, r.Top)
                overlay.Width = r.Width
                overlay.Height = r.Height
                overlay.IsVisible = True
                overlay.InvalidateVisual()
            Next
        End Sub

        ''' <summary>Legt die Laufameisen auf den Weg des Lassos, in der Farbe der Verknuepfung wie im
        ''' Editor. Erst ab drei Punkten: darunter zeichnete das Overlay sein Rechteck.</summary>
        Private Sub PositionLassoOverlay()
            Dim viewport = Me.FindControl(Of Control)("MergeStageViewport")
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("MergeLassoOverlay")
            If viewport Is Nothing OrElse overlay Is Nothing Then Return
            Dim path = _model?.LassoPath
            Dim rect = DisplayedRect(viewport)
            If path Is Nothing OrElse path.Count < 3 OrElse Not rect.HasValue OrElse rect.Value.Width <= 0 OrElse rect.Value.Height <= 0 Then
                overlay.IsVisible = False
                overlay.Points = Nothing
                Return
            End If
            Dim r = rect.Value
            overlay.CombineMode = _model.MaskCombineMode
            overlay.Points = path.Select(Function(p) New Point(p.X * r.Width, p.Y * r.Height)).ToList()
            Canvas.SetLeft(overlay, r.Left)
            Canvas.SetTop(overlay, r.Top)
            overlay.Width = r.Width
            overlay.Height = r.Height
            overlay.IsVisible = True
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

        ' ── Zoom und Verschieben ──────────────────────────────────────────────

        ''' <summary>Das eingepasste Bild einer Flaeche: Groesse und linke obere Ecke in der Flaeche, bei
        ''' Zoom 1. Nothing ohne Bild oder Flaeche.</summary>
        Private Shared Function FittedRect(viewport As Control, bitmap As Avalonia.Media.Imaging.Bitmap) As Rect?
            If viewport Is Nothing OrElse bitmap Is Nothing Then Return Nothing
            Dim pw = viewport.Bounds.Width, ph = viewport.Bounds.Height
            Dim bw = CDbl(bitmap.PixelSize.Width), bh = CDbl(bitmap.PixelSize.Height)
            If pw <= 0 OrElse ph <= 0 OrElse bw <= 0 OrElse bh <= 0 Then Return Nothing
            Dim scale = Math.Min(pw / bw, ph / bh)
            Dim dw = bw * scale, dh = bh * scale
            Return New Rect((pw - dw) / 2, (ph - dh) / 2, dw, dh)
        End Function

        Private Function BitmapOf(viewport As Control) As Avalonia.Media.Imaging.Bitmap
            If _model Is Nothing Then Return Nothing
            ' Eine Buehne: das Ergebnis, ohne Ergebnis die Aufnahme. Beide zeigen dieselben Bildstellen.
            Return If(_model.ResultBitmap, _model.ShotBitmap)
        End Function

        ''' <summary>Setzt die Verschiebung und Vergroesserung beider Flaechen aus dem Modell: die
        ''' Bildstelle (ViewCenterX, ViewCenterY) liegt in der Mitte der Flaeche.</summary>
        Private Sub ApplyView()
            If _model Is Nothing Then Return
            For Each pair In {("MergeStageViewport", "MergeStageCanvas")}
                Dim viewport = Me.FindControl(Of Control)(pair.Item1)
                Dim canvas = Me.FindControl(Of Control)(pair.Item2)
                If viewport Is Nothing OrElse canvas Is Nothing Then Continue For
                Dim fitted = FittedRect(viewport, BitmapOf(viewport))
                Dim z = _model.ZoomFactor
                Dim tx = 0.0, ty = 0.0
                If fitted.HasValue Then
                    tx = -z * (_model.ViewCenterX - 0.5) * fitted.Value.Width
                    ty = -z * (_model.ViewCenterY - 0.5) * fitted.Value.Height
                End If
                canvas.RenderTransformOrigin = RelativePoint.Center
                canvas.RenderTransform = New MatrixTransform(Matrix.CreateScale(z, z) * Matrix.CreateTranslation(tx, ty))
                ' 100 % heisst ein Punkt der Vorschau je Punkt des Bildschirms, wie im Editor.
                Dim bitmap = BitmapOf(viewport)
                If fitted.HasValue AndAlso bitmap IsNot Nothing AndAlso fitted.Value.Width > 0 Then
                    _model.ActualZoomFactor = bitmap.PixelSize.Width / fitted.Value.Width
                End If
                PlaceComparison(viewport, fitted)
            Next
            SyncZoomBar()
            PositionGradientOverlays()
            PositionLassoOverlay()
            PositionCropFrame()
            PositionRegionFrame()
        End Sub

        ' ── Zuschnitt (Controls/CropFrame und CropFrameDrag, wie im Editor) ───

        Private _cropViewport As Control
        Private _cropDragMode As CropDragMode = CropDragMode.None
        Private _cropDragInitial As Rect
        Private _cropDragPointerStart As Point

        ''' <summary>Der Rahmen auf dem Bildschirm, Nothing ohne Zuschnitt.</summary>
        Private Function CropScreenRect(viewport As Control) As Rect?
            Dim frame = _model?.CropFrame
            Dim rect = DisplayedRect(viewport)
            If Not frame.HasValue OrElse Not rect.HasValue OrElse rect.Value.Width <= 0 OrElse rect.Value.Height <= 0 Then Return Nothing
            Dim r = rect.Value, f = frame.Value
            Return New Rect(r.Left + f.X * r.Width, r.Top + f.Y * r.Height, f.Width * r.Width, f.Height * r.Height)
        End Function

        ''' <summary>Legt Rahmen und abgedunkelte Flaechen ueber das Ergebnis; der Rahmen nur im Werkzeug.</summary>
        Private Sub PositionCropFrame()
            Dim viewport = Me.FindControl(Of Control)("MergeStageViewport")
            Dim frame = Me.FindControl(Of CropFrame)("MergeCropFrame")
            Dim shades = {"MergeCropShadeTop", "MergeCropShadeBottom", "MergeCropShadeLeft", "MergeCropShadeRight"}.
                Select(Function(name) Me.FindControl(Of Border)(name)).ToArray()
            If viewport Is Nothing OrElse frame Is Nothing Then Return
            Dim crop = CropScreenRect(viewport)
            Dim image = DisplayedRect(viewport)
            If Not crop.HasValue OrElse Not image.HasValue Then
                frame.IsVisible = False
                For Each shade In shades
                    If shade IsNot Nothing Then shade.IsVisible = False
                Next
                Return
            End If
            Dim c = crop.Value
            Canvas.SetLeft(frame, c.Left)
            Canvas.SetTop(frame, c.Top)
            frame.Width = Math.Max(1, c.Width)
            frame.Height = Math.Max(1, c.Height)
            frame.ShowsHandles = _model.IsCropToolActive
            Dim pixel = _model.CropPixelRect()
            frame.BadgeText = If(_model.IsCropToolActive AndAlso pixel.HasValue, $"{pixel.Value.Width} × {pixel.Value.Height} px", "")
            ' Ausserhalb des Werkzeugs bleibt nur das Abdunkeln: Linien und Drittelraster stoeren beim Beurteilen.
            frame.IsVisible = _model.IsCropToolActive
            Dim rectangles = CropFrameDrag.ShadeRects(image.Value, c)
            For index = 0 To shades.Length - 1
                Dim shade = shades(index)
                If shade Is Nothing Then Continue For
                Dim rectangle = rectangles(index)
                shade.IsVisible = rectangle.Width > 0.5 AndAlso rectangle.Height > 0.5
                Canvas.SetLeft(shade, rectangle.Left)
                Canvas.SetTop(shade, rectangle.Top)
                shade.Width = rectangle.Width
                shade.Height = rectangle.Height
            Next
        End Sub

        ''' <summary>Der Bereich fuer die Ausrichtung auf dem Bildschirm, Nothing ohne Bereich und ausserhalb
        ''' des Werkzeugs.</summary>
        Private Function RegionScreenRect(viewport As Control) As Rect?
            Dim frame = _model?.AlignmentRegionFrame
            Dim rect = DisplayedRect(viewport)
            If Not frame.HasValue OrElse Not rect.HasValue OrElse rect.Value.Width <= 0 OrElse rect.Value.Height <= 0 Then Return Nothing
            Dim r = rect.Value, f = frame.Value
            Return New Rect(r.Left + f.X * r.Width, r.Top + f.Y * r.Height, f.Width * r.Width, f.Height * r.Height)
        End Function

        ''' <summary>Legt den Rahmen des Bereichs fuer die Ausrichtung ueber die Buehne (Fahrplan Punkt 8):
        ''' derselbe Rahmen wie der Zuschnitt, ohne Abdunkeln (gemischt wird das ganze Bild); Griffe und
        ''' Plakette nur im Werkzeug.</summary>
        Private Sub PositionRegionFrame()
            Dim viewport = Me.FindControl(Of Control)("MergeStageViewport")
            Dim frame = Me.FindControl(Of CropFrame)("MergeRegionFrame")
            If viewport Is Nothing OrElse frame Is Nothing Then Return
            Dim region = RegionScreenRect(viewport)
            If Not region.HasValue Then
                frame.IsVisible = False
                Return
            End If
            Dim c = region.Value
            Canvas.SetLeft(frame, c.Left)
            Canvas.SetTop(frame, c.Top)
            frame.Width = Math.Max(1, c.Width)
            frame.Height = Math.Max(1, c.Height)
            frame.ShowsHandles = _model.IsAlignmentRegionToolActive
            Dim pixel = _model.AlignmentRegionPixels()
            frame.BadgeText = If(_model.IsAlignmentRegionToolActive,
                                 If(pixel.HasValue, String.Format(LocalizationService.T("Ausrichtungsbereich {0} x {1} px"), pixel.Value.Width, pixel.Value.Height),
                                    LocalizationService.T("Ausrichtungsbereich: ganzes Bild")), "")
            frame.IsVisible = True
        End Sub

        ''' <summary>Der Rahmen des offenen Werkzeugs (Zuschnitt oder Bereich fuer die Ausrichtung) auf dem
        ''' Bildschirm; Nothing ohne.</summary>
        Private Function ActiveFrameScreenRect(viewport As Control) As Rect?
            If _model.IsCropToolActive Then Return CropScreenRect(viewport)
            If _model.IsAlignmentRegionToolActive Then Return RegionScreenRect(viewport)
            Return Nothing
        End Function

        ''' <summary>Faengt einen Zug am Rahmen an, wenn das Werkzeug (Zuschnitt oder Bereich fuer die
        ''' Ausrichtung) offen ist und der Druck Kante, Ecke oder Inneres trifft.</summary>
        Private Function TryStartCropDrag(viewport As Control, e As PointerPressedEventArgs) As Boolean
            Dim crop = ActiveFrameScreenRect(viewport)
            If Not crop.HasValue Then Return False
            Dim p = e.GetPosition(viewport)
            Dim mode = CropFrameDrag.HitTest(crop.Value, p)
            If mode = CropDragMode.None Then Return False
            _cropViewport = viewport
            _cropDragMode = mode
            _model.IsFrameDragActive = True
            _cropDragInitial = crop.Value
            _cropDragPointerStart = p
            e.Pointer.Capture(viewport)
            e.Handled = True
            Return True
        End Function

        Private Sub UpdateCropDrag(viewport As Control, e As PointerEventArgs)
            Dim image = DisplayedRect(viewport)
            If Not image.HasValue OrElse image.Value.Width <= 0 OrElse image.Value.Height <= 0 Then Return
            Dim p = e.GetPosition(viewport)
            ' SHIFT oder STRG halten das Seitenverhaeltnis, wie im Editor.
            Dim keep = e.KeyModifiers.HasFlag(KeyModifiers.Shift) OrElse e.KeyModifiers.HasFlag(KeyModifiers.Control)
            ' Ein Griff laesst mindestens einen Bildpunkt stehen, wie im Editor.
            Dim pixels = _model.ActiveFramePixelSize()
            Dim onePixel = CropFrameDrag.OnePixelOnScreen(image.Value, pixels.Width, pixels.Height)
            Dim dragged = CropFrameDrag.DragRect(_cropDragMode, _cropDragInitial, p.X - _cropDragPointerStart.X, p.Y - _cropDragPointerStart.Y,
                                                 image.Value, onePixel, keep)
            Dim r = image.Value
            Dim share As New Rect((dragged.Left - r.Left) / r.Width, (dragged.Top - r.Top) / r.Height,
                                  dragged.Width / r.Width, dragged.Height / r.Height)
            If _model.IsAlignmentRegionToolActive Then
                _model.SetAlignmentRegion(share)
            Else
                _model.SetCropFrame(share)
            End If
        End Sub

        ' ── Vergleich (Controls/CompareSplitter, wie im Editor) ──────────────

        ''' <summary>Beschneidet die Aufnahme (Vorher) links des Teilers und setzt den Teiler; ohne
        ''' Vergleich steht die Aufnahme allein (kein Ergebnis) oder gar nicht (Vergleich aus).</summary>
        Private Sub PlaceComparison(viewport As Control, fitted As Rect?)
            Dim before = Me.FindControl(Of Control)("MergeBeforeLayer")
            Dim splitter = Me.FindControl(Of CompareSplitter)("MergeCompareSplitter")
            Dim rect = DisplayedRect(viewport)
            Dim comparing = _model.IsComparing AndAlso fitted.HasValue AndAlso rect.HasValue
            If comparing Then
                Dim position = CompareSplitter.ClampPosition(_model.ComparePosition, viewport.Bounds.Width, rect.Value.Left, rect.Value.Width)
                If Math.Abs(position - _model.ComparePosition) > 0.000001 Then _model.ComparePosition = position
                ' Der Ausschnitt in den Punkten der Ebene (vor Zoom und Verschiebung); die Ebene liegt
                ' deckungsgleich mit dem Ergebnis.
                If before IsNot Nothing Then before.Clip = New RectangleGeometry(New Rect(fitted.Value.Left, fitted.Value.Top, fitted.Value.Width * position, fitted.Value.Height))
                splitter?.Place(rect.Value.Left, rect.Value.Top, rect.Value.Width, rect.Value.Height, viewport.Bounds.Height, position, True)
            Else
                If before IsNot Nothing Then before.Clip = Nothing
                splitter?.Place(0, 0, 0, 0, viewport.Bounds.Height, 0.5, False)
            End If
        End Sub

        ''' <summary>Die Flaeche, auf der gerade der Teiler gezogen wird.</summary>
        Private _splitterViewport As Control

        Private Sub MoveSplitter(viewport As Control, pointX As Double)
            Dim rect = DisplayedRect(viewport)
            If Not rect.HasValue OrElse rect.Value.Width <= 0 Then Return
            _model.ComparePosition = CompareSplitter.ClampPosition((pointX - rect.Value.Left) / rect.Value.Width,
                                                                   viewport.Bounds.Width, rect.Value.Left, rect.Value.Width)
        End Sub

        ''' <summary>MITTLERE MAUSTASTE auf den Knopf Vergleich: der Teiler in die Mitte des sichtbaren
        ''' Ausschnitts, wie im Editor.</summary>
        Private Sub OnCompareButtonPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(Nothing).Properties.IsMiddleButtonPressed OrElse _model Is Nothing OrElse Not _model.IsComparing Then Return
            Dim viewport = Me.FindControl(Of Control)("MergeStageViewport")
            If viewport Is Nothing Then Return
            Dim rect = DisplayedRect(viewport)
            If rect.HasValue Then
                Dim visibleLeft = Math.Max(rect.Value.Left, 0.0)
                Dim visibleRight = Math.Min(rect.Value.Right, viewport.Bounds.Width)
                If visibleRight > visibleLeft Then MoveSplitter(viewport, (visibleLeft + visibleRight) / 2.0)
            End If
            e.Handled = True
        End Sub

        ' ── Zoom-Gruppe (Controls/StageZoomBar, wie im Editor) ────────────────

        Private _syncingZoomBar As Boolean

        ''' <summary>Der Zoom in Prozent der Vorschau (100 = ein Punkt je Punkt).</summary>
        Private Function ZoomPercent() As Double
            If _model Is Nothing OrElse _model.ActualZoomFactor <= 0 Then Return 100.0
            Return _model.ZoomFactor / _model.ActualZoomFactor * 100.0
        End Function

        Private Sub SetZoomPercent(percent As Double)
            If _model Is Nothing Then Return
            _model.SetView(percent / 100.0 * _model.ActualZoomFactor, _model.ViewCenterX, _model.ViewCenterY)
        End Sub

        Private Sub SyncZoomBar()
            Dim bar = Me.FindControl(Of StageZoomBar)("MergeZoomBar")
            If bar Is Nothing OrElse _model Is Nothing Then Return
            Dim percent = ZoomPercent()
            _syncingZoomBar = True
            If bar.Slider IsNot Nothing Then bar.Slider.Value = StageZoomBar.ZoomToSlider(percent)
            _syncingZoomBar = False
            If bar.PercentText IsNot Nothing Then bar.PercentText.Text = $"{CInt(Math.Round(percent))}%"
        End Sub

        Private Sub OnZoomOutClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            SetZoomPercent(StageZoomBar.SliderToZoom(StageZoomBar.ZoomToSlider(ZoomPercent()) - StageZoomBar.ButtonStep))
        End Sub

        Private Sub OnZoomInClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            SetZoomPercent(StageZoomBar.SliderToZoom(StageZoomBar.ZoomToSlider(ZoomPercent()) + StageZoomBar.ButtonStep))
        End Sub

        Private Sub OnZoomActualClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            SetZoomPercent(100.0)
        End Sub

        Private Sub OnZoomFitClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            _model?.ResetView()
        End Sub

        ''' <summary>Die Bildstelle unter einem Punkt der Flaeche, in Anteilen 0 bis 1; Nothing ohne Bild.</summary>
        Private Function ImagePointAt(viewport As Control, position As Point) As Point?
            Dim fitted = FittedRect(viewport, BitmapOf(viewport))
            If Not fitted.HasValue OrElse _model Is Nothing Then Return Nothing
            Dim r = fitted.Value
            Dim z = _model.ZoomFactor
            Dim pw = viewport.Bounds.Width, ph = viewport.Bounds.Height
            Dim x = _model.ViewCenterX + (position.X - pw / 2) / (z * r.Width)
            Dim y = _model.ViewCenterY + (position.Y - ph / 2) / (z * r.Height)
            Return New Point(x, y)
        End Function

        ''' <summary>Mausrad zoomt am Zeiger; mit STRG blaettert es durch die Aufnahmen.</summary>
        Private Sub OnViewportWheel(sender As Object, e As PointerWheelEventArgs)
            Dim viewport = TryCast(sender, Control)
            If _model Is Nothing OrElse viewport Is Nothing OrElse e.Delta.Y = 0 Then Return
            If e.KeyModifiers.HasFlag(KeyModifiers.Control) Then
                If _model.IsIdle Then _model.SelectNeighborShot(If(e.Delta.Y < 0, 1, -1))
                e.Handled = True
                Return
            End If
            Dim position = e.GetPosition(viewport)
            Dim fitted = FittedRect(viewport, BitmapOf(viewport))
            Dim imagePoint = ImagePointAt(viewport, position)
            If Not fitted.HasValue OrElse Not imagePoint.HasValue Then Return
            ' Delta kann unter X riesig sein (OBERFLAECHE_UND_AVALONIA.md, Mausrad): nur die Richtung zaehlt.
            ' Ein Schritt des Rads wie im Editor (StageZoomBar.WheelStep Reglerpunkte).
            Dim current = ZoomPercent()
            Dim factor = StageZoomBar.SliderToZoom(StageZoomBar.ZoomToSlider(current) + If(e.Delta.Y > 0, StageZoomBar.WheelStep, -StageZoomBar.WheelStep)) / current
            Dim offsetX = (position.X - viewport.Bounds.Width / 2) / fitted.Value.Width
            Dim offsetY = (position.Y - viewport.Bounds.Height / 2) / fitted.Value.Height
            _model.ZoomAt(factor, imagePoint.Value.X, imagePoint.Value.Y, offsetX, offsetY)
            e.Handled = True
        End Sub

        Private Sub OnViewportPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim viewport = TryCast(sender, Control)
            If _model Is Nothing OrElse viewport Is Nothing Then Return
            Dim pressedProps = e.GetCurrentPoint(viewport).Properties
            If Not pressedProps.IsLeftButtonPressed AndAlso Not pressedProps.IsMiddleButtonPressed Then Return
            Me.Focus()
            If pressedProps.IsMiddleButtonPressed Then
                StartPan(viewport, e)
                Return
            End If
            ' Im Werkzeug Zuschnitt gehen Kanten, Ecken und Inneres des Rahmens vor; daneben verschiebt
            ' Ziehen das Bild.
            If pressedProps.IsLeftButtonPressed AndAlso TryStartCropDrag(viewport, e) Then Return
            ' Der Teiler des Vergleichs geht allem anderen vor, wie im Editor.
            If _model.IsComparing AndAlso pressedProps.IsLeftButtonPressed Then
                Dim rect = DisplayedRect(viewport)
                Dim p = e.GetPosition(viewport)
                If CompareSplitter.IsWithin(e.Source) OrElse
                   (rect.HasValue AndAlso CompareSplitter.Hits(p.X, p.Y, rect.Value.Left, rect.Value.Top, rect.Value.Width, rect.Value.Height,
                                                               viewport.Bounds.Height, _model.ComparePosition)) Then
                    _splitterViewport = viewport
                    MoveSplitter(viewport, p.X)
                    e.Pointer.Capture(viewport)
                    e.Handled = True
                    Return
                End If
            End If
            ' Maskenwerkzeug: Ziehen malt in die Maske der gewaehlten Aufnahme (Vorher und Nachher zeigen
            ' dieselben Bildstellen). Verschieben dann mit der mittleren Taste.
            Dim pointProps = e.GetCurrentPoint(viewport).Properties
            ' Erst die Griffe des bedienten Verlaufs (Treffertest wie im Editor), dann eine neue Form.
            If _model.GradientGeometry IsNot Nothing AndAlso pointProps.IsLeftButtonPressed AndAlso Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                Dim rect = DisplayedRect(viewport)
                If rect.HasValue AndAlso rect.Value.Width > 0 AndAlso rect.Value.Height > 0 Then
                    Dim p = e.GetPosition(viewport)
                    Dim xPercent = (p.X - rect.Value.Left) / rect.Value.Width * 100.0
                    Dim yPercent = (p.Y - rect.Value.Top) / rect.Value.Height * 100.0
                    If _model.TryBeginGradientHandleDrag(xPercent, yPercent, GradientSlopPixels / rect.Value.Width * 100.0,
                                                         GradientSlopPixels / rect.Value.Height * 100.0) Then
                        _handleViewport = viewport
                        e.Pointer.Capture(viewport)
                        e.Handled = True
                        Return
                    End If
                End If
            End If
            If _model.IsMaskShapeActive AndAlso pointProps.IsLeftButtonPressed AndAlso Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                Dim origin = ImagePointAt(viewport, e.GetPosition(viewport))
                If origin.HasValue AndAlso _model.BeginMaskShape(origin.Value.X, origin.Value.Y) Then
                    _shapeViewport = viewport
                    e.Pointer.Capture(viewport)
                End If
                e.Handled = True
                Return
            End If
            If _model.IsMaskObjectActive AndAlso pointProps.IsLeftButtonPressed Then
                ' Wie im Editor: Klick nimmt das Objekt dazu, ALT und Klick nimmt es weg.
                Dim seed = ImagePointAt(viewport, e.GetPosition(viewport))
                If seed.HasValue Then _model.StartObjectAt(seed.Value.X, seed.Value.Y, e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                e.Handled = True
                Return
            End If
            If _model.IsMaskColorActive AndAlso pointProps.IsLeftButtonPressed Then
                Dim seed = ImagePointAt(viewport, e.GetPosition(viewport))
                If seed.HasValue Then _model.ApplyColorAt(seed.Value.X, seed.Value.Y)
                e.Handled = True
                Return
            End If
            If _model.IsMaskPaintActive AndAlso pointProps.IsLeftButtonPressed AndAlso Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                Dim start = ImagePointAt(viewport, e.GetPosition(viewport))
                If start.HasValue AndAlso _model.BeginMaskStroke() Then
                    _paintViewport = viewport
                    _model.PaintMaskAt(start.Value.X, start.Value.Y)
                    e.Pointer.Capture(viewport)
                End If
                e.Handled = True
                Return
            End If
            ' ALT und Klick auf das Ergebnis waehlt die Aufnahme unter dem Zeiger.
            If _model.HasResult AndAlso e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                Dim imagePoint = ImagePointAt(viewport, e.GetPosition(viewport))
                If imagePoint.HasValue Then _model.PickShotAt(imagePoint.Value.X, imagePoint.Value.Y)
                e.Handled = True
                Return
            End If
            StartPan(viewport, e)
        End Sub

        Private Sub StartPan(viewport As Control, e As PointerPressedEventArgs)
            _dragViewport = viewport
            _dragStart = e.GetPosition(viewport)
            _dragCenterX = _model.ViewCenterX
            _dragCenterY = _model.ViewCenterY
            _dragMoved = False
            e.Pointer.Capture(viewport)
            e.Handled = True
        End Sub

        Private Sub OnViewportPointerMoved(sender As Object, e As PointerEventArgs)
            Dim viewport = TryCast(sender, Control)
            If _model Is Nothing OrElse viewport Is Nothing Then Return
            If _splitterViewport Is viewport Then
                MoveSplitter(viewport, e.GetPosition(viewport).X)
                Return
            End If
            If _cropViewport Is viewport Then
                UpdateCropDrag(viewport, e)
                Return
            End If
            If _model.IsCropToolActive OrElse _model.IsAlignmentRegionToolActive Then
                Dim crop = ActiveFrameScreenRect(viewport)
                Dim mode = If(crop.HasValue, CropFrameDrag.HitTest(crop.Value, e.GetPosition(viewport)), CropDragMode.None)
                viewport.Cursor = If(mode = CropDragMode.None, Nothing, New Cursor(StandardCursorType.SizeAll))
            ElseIf viewport.Cursor IsNot Nothing Then
                viewport.Cursor = Nothing
            End If
            If _paintViewport Is viewport Then
                Dim point = ImagePointAt(viewport, e.GetPosition(viewport))
                If point.HasValue Then _model.PaintMaskAt(point.Value.X, point.Value.Y)
            End If
            If _shapeViewport Is viewport Then
                Dim point = ImagePointAt(viewport, e.GetPosition(viewport))
                If point.HasValue Then _model.UpdateMaskShape(point.Value.X, point.Value.Y)
            End If
            If _handleViewport Is viewport Then
                Dim point = ImagePointAt(viewport, e.GetPosition(viewport))
                If point.HasValue Then _model.UpdateGradientHandleDrag(point.Value.X * 100.0, point.Value.Y * 100.0)
            End If
            UpdateBrushMark(viewport, e)
            If _dragViewport Is viewport Then
                Dim fitted = FittedRect(viewport, BitmapOf(viewport))
                If fitted.HasValue Then
                    Dim p = e.GetPosition(viewport)
                    Dim z = _model.ZoomFactor
                    _dragMoved = _dragMoved OrElse Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) > 2
                    _model.SetView(z, _dragCenterX - (p.X - _dragStart.X) / (z * fitted.Value.Width),
                                   _dragCenterY - (p.Y - _dragStart.Y) / (z * fitted.Value.Height))
                End If
            End If
            UpdateCursorMark(viewport, e)
        End Sub

        Private Sub OnViewportPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If FinishDrag() Then e.Pointer.Capture(Nothing)
        End Sub

        ''' <summary>Der Zeiger kann ohne Loslassen weggenommen werden: ein modaler Dialog sperrt das
        ''' Fenster, das System bricht den Fang ab, die Ansicht verschwindet. Dann endet der Zug wie beim
        ''' Loslassen, sonst malte die naechste Bewegung ohne gedrueckte Taste weiter und keine Vorschau
        ''' begaenne mehr.</summary>
        Private Sub OnViewportPointerCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            FinishDrag()
        End Sub

        ''' <summary>Schliesst den laufenden Zug ab (Teiler, Rahmen, Strich, Form, Griff, Verschieben).
        ''' True, wenn es einen gab. Die Merker fallen zuerst: das Freigeben des Zeigers meldet sich
        ''' selbst noch einmal hier.</summary>
        Private Function FinishDrag() As Boolean
            Dim painted = _paintViewport IsNot Nothing
            Dim shaped = _shapeViewport IsNot Nothing
            Dim handled = _handleViewport IsNot Nothing
            Dim active = painted OrElse shaped OrElse handled OrElse _splitterViewport IsNot Nothing OrElse
                         _cropViewport IsNot Nothing OrElse _dragViewport IsNot Nothing
            _splitterViewport = Nothing
            _cropViewport = Nothing
            _cropDragMode = CropDragMode.None
            If _model IsNot Nothing Then _model.IsFrameDragActive = False
            _paintViewport = Nothing
            _shapeViewport = Nothing
            _handleViewport = Nothing
            _dragViewport = Nothing
            If painted Then _model?.EndMaskStroke()
            If shaped Then _model?.EndMaskShape()
            If handled Then _model?.EndGradientHandleDrag()
            Return active
        End Function

        ''' <summary>Doppelklick: vom Einpassen auf 100 % der Vorschau und zurueck, an der Stelle unter
        ''' dem Zeiger.</summary>
        Private Sub OnViewportDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim viewport = TryCast(sender, Control)
            If _model Is Nothing OrElse viewport Is Nothing Then Return
            If _model.ZoomFactor > 1.0 Then
                _model.ResetView()
            Else
                Dim bitmap = BitmapOf(viewport)
                Dim fitted = FittedRect(viewport, bitmap)
                Dim imagePoint = ImagePointAt(viewport, e.GetPosition(viewport))
                If fitted.HasValue AndAlso imagePoint.HasValue Then
                    _model.SetView(_model.ActualZoomFactor, imagePoint.Value.X, imagePoint.Value.Y)
                End If
            End If
            e.Handled = True
        End Sub

        ''' <summary>Der Ring am Zeiger in der Farbe der Aufnahme unter ihm, solange die Karte an
        ''' ist; sonst verborgen.</summary>
        Private Sub UpdateCursorMark(viewport As Control, e As PointerEventArgs)
            Dim mark = Me.FindControl(Of Avalonia.Controls.Shapes.Ellipse)("MergeCursorMark")
            If mark Is Nothing OrElse _model Is Nothing Then Return
            Dim p = e.GetPosition(viewport)
            Dim imagePoint = ImagePointAt(viewport, p)
            ' Der Name der Aufnahme unter dem Zeiger steht immer ueber der Buehne, der Ring nur mit Karte.
            If imagePoint.HasValue Then _model.UpdateHoverShot(imagePoint.Value.X, imagePoint.Value.Y) Else _model.UpdateHoverShot(Double.NaN, Double.NaN)
            If Not _model.HasResult OrElse Not _model.IsOriginOverlayVisible Then
                mark.IsVisible = False
                Return
            End If
            Dim row = If(imagePoint.HasValue, _model.ShotAt(imagePoint.Value.X, imagePoint.Value.Y), Nothing)
            If row Is Nothing Then
                mark.IsVisible = False
                Return
            End If
            mark.Fill = row.MarkBrush
            Canvas.SetLeft(mark, p.X + 12)
            Canvas.SetTop(mark, p.Y + 12)
            mark.IsVisible = True
        End Sub

        Private Sub HideCursorMark()
            For Each markName In {"MergeCursorMark", "MergeBrushMark"}
                Dim mark = Me.FindControl(Of Avalonia.Controls.Shapes.Ellipse)(markName)
                If mark IsNot Nothing Then mark.IsVisible = False
            Next
            Dim preview = Me.FindControl(Of Image)("MergePaintPreviewImage")
            If preview IsNot Nothing Then preview.IsVisible = False
            Dim effectMark = Me.FindControl(Of Border)("MergeBrushEffectMark")
            If effectMark IsNot Nothing Then effectMark.IsVisible = False
            _model?.UpdateHoverShot(Double.NaN, Double.NaN)
        End Sub

        ''' <summary>Der Ring in der Groesse des Pinsels am Zeiger, solange ein Maskenwerkzeug aktiv ist;
        ''' mit Pinselvorschau (P) beim Pinsel dazu die Quelle im Kreis ueber dem Ergebnis.</summary>
        Private Sub UpdateBrushMark(viewport As Control, e As PointerEventArgs)
            Dim mark = Me.FindControl(Of Avalonia.Controls.Shapes.Ellipse)("MergeBrushMark")
            Dim preview = Me.FindControl(Of Image)("MergePaintPreviewImage")
            Dim effectMark = Me.FindControl(Of Border)("MergeBrushEffectMark")
            If mark Is Nothing OrElse _model Is Nothing Then Return
            Dim fitted = FittedRect(viewport, BitmapOf(viewport))
            If Not _model.IsMaskPaintActive OrElse Not fitted.HasValue Then
                mark.IsVisible = False
                If preview IsNot Nothing Then preview.IsVisible = False
                If effectMark IsNot Nothing Then effectMark.IsVisible = False
                Return
            End If
            Dim imageDiameter = _model.BrushSize * Math.Max(fitted.Value.Width, fitted.Value.Height)
            Dim diameter = imageDiameter * _model.ZoomFactor
            Dim p = e.GetPosition(viewport)
            mark.Width = diameter
            mark.Height = diameter
            Canvas.SetLeft(mark, p.X - diameter / 2)
            Canvas.SetTop(mark, p.Y - diameter / 2)
            mark.IsVisible = True
            ' Der Buchstabe der Wirkung unten rechts am Ring (beim Radierer nicht: er nimmt nur weg),
            ' bei kleinem Pinsel mit Abstand zum Zeiger.
            If effectMark IsNot Nothing Then
                Dim letter = If(_model.IsMaskBrushActive, _model.BrushEffectLetter, "")
                Dim letterBlock = Me.FindControl(Of TextBlock)("MergeBrushEffectLetter")
                If letter.Length > 0 AndAlso letterBlock IsNot Nothing Then
                    letterBlock.Text = letter
                    effectMark.BorderBrush = _model.SelectedRow?.MarkBrush
                    Dim offset = Math.Max(10.0, diameter / 2 * 0.7071)
                    Canvas.SetLeft(effectMark, p.X + offset)
                    Canvas.SetTop(effectMark, p.Y + offset)
                    effectMark.IsVisible = True
                Else
                    effectMark.IsVisible = False
                End If
            End If
            ' Die Vorschau liegt in der gezoomten Ebene; der Kreis also in deren Punkten.
            Dim stageCanvas = Me.FindControl(Of Control)("MergeStageCanvas")
            Dim showPreview = preview IsNot Nothing AndAlso stageCanvas IsNot Nothing AndAlso _model.IsPaintPreviewOn AndAlso
                              _model.IsMaskBrushActive AndAlso _model.ResultBitmap IsNot Nothing AndAlso _model.ShotBitmap IsNot Nothing
            If showPreview Then
                Dim local = e.GetPosition(stageCanvas)
                Dim radius = imageDiameter / 2
                preview.Clip = New EllipseGeometry(New Rect(local.X - radius, local.Y - radius, 2 * radius, 2 * radius))
            End If
            If preview IsNot Nothing Then preview.IsVisible = showPreview
        End Sub

        ''' <summary>Ab dieser Breite traegt der Knopf in den Editor seine Beschriftung; darunter fehlte der
        ''' Kopfleiste der Platz fuer den Titel.</summary>
        Private Const HeaderLabelWidth As Double = 1200.0

        Private Sub UpdateHeaderLabels()
            Dim label = Me.FindControl(Of Control)("MergeOpenInEditorLabel")
            If label IsNot Nothing Then label.IsVisible = Bounds.Width >= HeaderLabelWidth
        End Sub

        ' ── Tasten ────────────────────────────────────────────────────────────

        ''' <summary>ESC fuehrt zurueck (mit Rueckfrage bei laufendem Auftrag oder ungespeichertem
        ''' Ergebnis); BILD HOCH und BILD RUNTER waehlen die vorige oder naechste Aufnahme; O schaltet die
        ''' Karte, SHIFT+O die Schaerfe (Fokusstapel) bzw. die Geistermaske (HDR); P die Pinselvorschau; D die
        ''' Differenz; C den Zuschnitt; A den Bereich fuer die Ausrichtung; X gehalten zeigt die Aufnahme statt des Ergebnisses; die Pfeiltasten verschieben die gewaehlte Aufnahme von Hand; 0 passt ein.
        '''
        ''' In einem Zahlenfeld oder einer Auswahlliste gehoeren die Tasten dem Element, bis auf ESC: eine
        ''' hier verbrauchte Taste kommt dort nicht mehr als Zeichen an. Der RoundSlider
        ''' der Anwendung zaehlt nicht dazu, an ihm bleiben die Buchstaben Kuerzel wie im Editor.</summary>
        Private Sub OnMergeKeyDown(sender As Object, e As KeyEventArgs)
            Dim model = _model
            If model Is Nothing Then Return
            If e.Key <> Key.Escape AndAlso PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            Select Case e.Key
                Case Key.Escape
                    model.BackCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.PageDown
                    If model.IsIdle Then model.SelectNeighborShot(1)
                    e.Handled = True
                Case Key.PageUp
                    If model.IsIdle Then model.SelectNeighborShot(-1)
                    e.Handled = True
                Case Key.O
                    If e.KeyModifiers = KeyModifiers.Shift Then
                        If model.IsFocusStack Then
                            model.ToggleSecondOverlayCommand.Execute(Nothing)
                        Else
                            model.ToggleGhostOverlayCommand.Execute(Nothing)
                        End If
                        e.Handled = True
                    ElseIf e.KeyModifiers = KeyModifiers.None Then
                        model.ToggleOriginOverlayCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.B
                    If e.KeyModifiers = KeyModifiers.None AndAlso model.IsIdle Then
                        model.SetMaskBrushCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.P
                    ' P schaltet die Pinselvorschau (die Taste ist hier sonst frei).
                    If e.KeyModifiers = KeyModifiers.None Then
                        model.TogglePaintPreviewCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.E
                    If PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) Then
                        ' STRG+E wie in Galerie und Betrachter: in den Editor.
                        If model.CanOpenInEditor Then model.OpenInEditorCommand.Execute(Nothing)
                        e.Handled = True
                    ElseIf e.KeyModifiers = KeyModifiers.None AndAlso model.IsIdle Then
                        model.SetMaskEraserCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.C
                    ' C schaltet das Werkzeug Zuschnitt (die Taste ist hier sonst frei).
                    If e.KeyModifiers = KeyModifiers.None AndAlso model.HasResult AndAlso model.IsIdle Then
                        model.ToggleCropToolCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.A
                    ' A schaltet das Werkzeug Ausrichtungsbereich (die Taste ist hier sonst frei).
                    If e.KeyModifiers = KeyModifiers.None AndAlso model.IsIdle Then
                        model.ToggleAlignmentRegionToolCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.OemOpenBrackets
                    model.BrushSize /= 1.25
                    e.Handled = True
                Case Key.OemCloseBrackets
                    model.BrushSize *= 1.25
                    e.Handled = True
                Case Key.D
                    ' D schaltet die Differenz zur Bezugsaufnahme (die Taste ist hier sonst frei).
                    If e.KeyModifiers = KeyModifiers.None AndAlso model.IsIdle Then
                        model.ToggleDifferenceCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.Left, Key.Right, Key.Up, Key.Down
                    ' Pfeiltasten verschieben die gewaehlte Aufnahme von Hand (Fahrplan Punkt 8), mit SHIFT
                    ' um ein Zehntel. Hat die Liste oder ein Regler den Fokus, nehmen sie die Taste vorher.
                    If model.CanNudgeSelectedShot AndAlso (e.KeyModifiers = KeyModifiers.None OrElse e.KeyModifiers = KeyModifiers.Shift) Then
                        Dim stepSize = If(e.KeyModifiers = KeyModifiers.Shift, 0.1, 1.0)
                        Dim dx = If(e.Key = Key.Left, -stepSize, If(e.Key = Key.Right, stepSize, 0.0))
                        Dim dy = If(e.Key = Key.Up, -stepSize, If(e.Key = Key.Down, stepSize, 0.0))
                        model.NudgeSelectedShot(dx, dy)
                        e.Handled = True
                    End If
                Case Key.X
                    ' X gehalten zeigt die Aufnahme statt des Ergebnisses (Fahrplan Punkt 11a).
                    If e.KeyModifiers = KeyModifiers.None Then
                        model.HoldShot = True
                        e.Handled = True
                    End If
                Case Key.D0, Key.NumPad0, Key.F
                    ' F wie im Editor: einpassen.
                    If e.KeyModifiers = KeyModifiers.None Then
                        model.ResetView()
                        e.Handled = True
                    End If
                Case Key.Z
                    If PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) Then
                        model.UndoMask()
                        e.Handled = True
                    ElseIf e.KeyModifiers = KeyModifiers.None Then
                        ' Z wie im Editor: zwischen 100 % und Einpassen.
                        If model.IsZoomActualActive Then model.ResetView() Else SetZoomPercent(100.0)
                        e.Handled = True
                    End If
            End Select
        End Sub

        ''' <summary>Loslassen von X (oder Fokus weg) zeigt wieder das Ergebnis.</summary>
        Private Sub OnMergeKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.X AndAlso _model IsNot Nothing Then _model.HoldShot = False
        End Sub

        Private Sub OnMergeLostFocus(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            If _model IsNot Nothing AndAlso Not IsKeyboardFocusWithin Then _model.HoldShot = False
        End Sub

    End Class

End Namespace
