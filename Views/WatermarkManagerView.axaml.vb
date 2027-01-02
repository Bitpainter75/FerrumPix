Imports System.Linq
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Shapes
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media
Imports Avalonia.Threading
Imports Avalonia.VisualTree
Imports FerrumPix.Controls.EditorPanels
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports DragMode = FerrumPix.Views.EditorView.TextDragMode

Namespace Views

    ''' <summary>Das Fenster "Wasserzeichen verwalten" (WatermarkManagerViewModel). Der Ansicht gehoert,
    ''' was ein Fenster braucht: die Hoehe, der Fokus im Namensfeld, die Dateiauswahl und der Rahmen auf
    ''' der Vorschau. Die Tasten reicht das Hauptfenster ans ViewModel (MainWindow.OnWindowKeyDown).
    '''
    ''' DER RAHMEN ist der des Editors: Treffer, Griffe, Groessenaenderung und die Lage des Textrahmens
    ''' rechnen die Funktionen von <see cref="EditorView"/>. Nicht dabei sind Einrasten und Hilfslinien,
    ''' sie haengen dort an der Buehne.</summary>
    Public Class WatermarkManagerView
        Inherits UserControl

        ''' Was die Karte des Dialogs ausser dieser Ansicht braucht: Rand zum Fenster, Polsterung,
        ''' Ueberschrift, Text und Knopfzeile.
        Private Const DialogChromeHeight As Double = 216
        ''' Darunter rollt der Rumpf des Dialogs, statt die Vorschau ganz zu verlieren.
        Private Const MinimumHeight As Double = 340

        Private _manager As WatermarkManagerViewModel
        Private _overlay As Control

        Private _imageRect As Rect
        Private _frameRect As Rect
        Private _dragMode As DragMode = DragMode.None
        ''' <summary>Der Zeiger des laufenden Zugs, fuer die Freigabe des Fangs beim Abbruch.</summary>
        Private _dragPointer As IPointer
        Private _dragStart As Point
        Private _dragInitialRect As Rect
        Private _dragInitialFontSize As Double
        Private _rotateCenter As Point
        Private _rotateStartAngle As Double
        Private _rotateStartRotation As Double

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AddHandler DataContextChanged, AddressOf OnManagerChanged
            AddHandler StageCanvas().SizeChanged, Sub(s, e) ArrangeStage()
            ' Ein Klick irgendwo nimmt ein "Löschen?" zurueck, ausser auf dem Knopf selbst.
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf OnAnyPointerPressed, RoutingStrategies.Tunnel, True)
        End Sub

        Private Function Manager() As WatermarkManagerViewModel
            Return TryCast(DataContext, WatermarkManagerViewModel)
        End Function

        Private Function StageCanvas() As Canvas
            Return Me.FindControl(Of Canvas)("Stage")
        End Function

        Private Sub OnManagerChanged(sender As Object, e As EventArgs)
            If _manager IsNot Nothing Then
                RemoveHandler _manager.FrameChanged, AddressOf OnFrameChanged
                RemoveHandler _manager.RenameStarted, AddressOf OnRenameStarted
                RemoveHandler _manager.DragCancelled, AddressOf OnDragCancelled
            End If
            _dragMode = DragMode.None
            _manager = Manager()
            If _manager Is Nothing Then Return
            AddHandler _manager.FrameChanged, AddressOf OnFrameChanged
            AddHandler _manager.RenameStarted, AddressOf OnRenameStarted
            AddHandler _manager.DragCancelled, AddressOf OnDragCancelled
            ArrangeStage()
        End Sub

        ' ── Hoehe ───────────────────────────────────────────────────────────────────────────

        ''' <summary>Der Rumpf des Dialogs liegt in einem Rollbereich und gibt keine Hoehe vor. Die
        ''' Vorschau soll aber das Fenster fuellen, also kommt die Hoehe von dessen Flaeche.</summary>
        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            _overlay = Me.FindAncestorOfType(Of DialogOverlayView)()
            If _overlay Is Nothing Then Return
            AddHandler _overlay.SizeChanged, AddressOf OnOverlaySizeChanged
            FitToWindow()
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            If _overlay IsNot Nothing Then RemoveHandler _overlay.SizeChanged, AddressOf OnOverlaySizeChanged
            _overlay = Nothing
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Private Sub OnOverlaySizeChanged(sender As Object, e As SizeChangedEventArgs)
            FitToWindow()
        End Sub

        Private Sub FitToWindow()
            If _overlay Is Nothing Then Return
            Dim isNarrow = _overlay.Bounds.Width < 1000
            Classes.Set("narrow", isNarrow)
            Me.FindControl(Of Grid)("EditArea").ColumnDefinitions(1).Width = New GridLength(If(isNarrow, 312, 340))
            Height = Math.Min(900, Math.Max(MinimumHeight, _overlay.Bounds.Height - DialogChromeHeight))
        End Sub

        ' ── Vorlagen ────────────────────────────────────────────────────────────────────────

        Private Sub OnAnyPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim deleteButton = Me.FindControl(Of Button)("DeleteButton")
            Dim source = TryCast(e.Source, Visual)
            If source IsNot Nothing AndAlso (source Is deleteButton OrElse deleteButton.IsVisualAncestorOf(source)) Then Return
            Manager()?.CancelDelete()
        End Sub

        Private Sub OnNewTextClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Manager()?.AddTextPreset()
        End Sub

        ' Async Sub: eine Ausnahme dahinter finge niemand und beendete die Anwendung.
        Private Async Sub OnNewImageClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Try
                Dim target = Manager()
                Dim path = Await AnnotationPropertiesPanel.PickSingleImagePathAsync(Me, "Wasserzeichen-Bild auswählen")
                If Not String.IsNullOrWhiteSpace(path) AndAlso target Is Manager() Then target?.AddImagePreset(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("WatermarkManagerView.OnNewImageClick", ex)
            End Try
        End Sub

        Private Sub OnRenameClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Manager()?.BeginRename()
        End Sub

        Private Sub OnDuplicateClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Manager()?.DuplicateSelected()
        End Sub

        Private Sub OnDeleteClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Manager()?.DeleteSelected()
        End Sub

        Private Sub OnTileDoubleTapped(sender As Object, e As TappedEventArgs)
            If TypeOf TryCast(e.Source, Control)?.DataContext Is WatermarkPresetItem Then Manager()?.BeginRename()
        End Sub

        ''' <summary>Der Fokus geht ins Namensfeld, der Name ist markiert. Nachgestellt, weil die Kachel
        ''' einer neuen Vorlage erst mit dem naechsten Layout entsteht.</summary>
        Private Sub OnRenameStarted(sender As Object, e As EventArgs)
            Dispatcher.UIThread.Post(
                Sub()
                    Dim item = Manager()?.SelectedItem
                    Dim tiles = Me.FindControl(Of ListBox)("Tiles")
                    If item Is Nothing OrElse Not item.IsRenaming Then Return
                    tiles.ScrollIntoView(item)
                    Dim box = tiles.ContainerFromItem(item)?.GetVisualDescendants().OfType(Of TextBox)().FirstOrDefault()
                    If box Is Nothing Then Return
                    box.Focus()
                    box.SelectAll()
                End Sub, DispatcherPriority.Background)
        End Sub

        Private Sub OnNameFieldLostFocus(sender As Object, e As RoutedEventArgs)
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, WatermarkPresetItem)
            If item IsNot Nothing AndAlso item.IsRenaming Then Manager()?.CloseNameEdit()
        End Sub

        ' ── Vorschau ────────────────────────────────────────────────────────────────────────

        Private Sub OnFrameChanged(sender As Object, e As EventArgs)
            ' Waehrend eines Zugs fuehrt ihn die Hand, wie im Editor.
            If _dragMode = DragMode.None OrElse _dragMode = DragMode.Rotate Then ArrangeStage()
        End Sub

        ''' <summary>Legt Bild und Rahmen auf die Buehne.</summary>
        Private Sub ArrangeStage()
            Dim stage = StageCanvas()
            Dim current = Manager()
            Dim size = current?.SelectedPreviewSize?.Size
            If Not size.HasValue OrElse stage.Bounds.Width <= 0 OrElse stage.Bounds.Height <= 0 Then Return
            Dim scale = Math.Min(stage.Bounds.Width / size.Value.Width, stage.Bounds.Height / size.Value.Height)
            Dim width = size.Value.Width * scale
            Dim height = size.Value.Height * scale
            _imageRect = New Rect((stage.Bounds.Width - width) / 2.0, (stage.Bounds.Height - height) / 2.0, width, height)
            Dim image = Me.FindControl(Of Image)("StageImage")
            Canvas.SetLeft(image, _imageRect.Left)
            Canvas.SetTop(image, _imageRect.Top)
            image.Width = width
            image.Height = height

            Dim bench = current.Bench
            Dim hasContent = current.HasSelection AndAlso
                             GalleryViewModel.CreateWatermarkAnnotation(bench.CaptureWatermarkPreset()) IsNot Nothing
            Me.FindControl(Of Grid)("Frame").IsVisible = hasContent
            If Not hasContent Then
                _frameRect = Nothing
                Return
            End If
            Dim box = PercentToStage(bench.GetWatermarkBenchRectPercent())
            Dim ink = bench.GetWatermarkBenchInkPercent()
            If ink.HasValue Then
                Dim inkPixels = EditorView.InkPercentToPixels(ink.Value, width, height)
                Dim offset = EditorView.TextFrameOffset(box.Width, box.Height, inkPixels, bench.AnnotationRotation)
                box = New Rect(box.Left + offset.X, box.Top + offset.Y, inkPixels.Width, inkPixels.Height)
            End If
            PlaceFrame(box)
        End Sub

        Private Function PercentToStage(rect As Rect) As Rect
            Return New Rect(_imageRect.Left + _imageRect.Width * rect.X / 100.0, _imageRect.Top + _imageRect.Height * rect.Y / 100.0,
                            _imageRect.Width * rect.Width / 100.0, _imageRect.Height * rect.Height / 100.0)
        End Function

        Private Sub PlaceFrame(rect As Rect)
            _frameRect = rect
            Dim frame = Me.FindControl(Of Grid)("Frame")
            Canvas.SetLeft(frame, rect.Left)
            Canvas.SetTop(frame, rect.Top)
            frame.Width = rect.Width
            frame.Height = rect.Height
            frame.RenderTransformOrigin = New RelativePoint(0.5, 0.5, RelativeUnit.Relative)
            frame.RenderTransform = New RotateTransform(Manager().Bench.AnnotationRotation)
            Dim handleFrame = EditorView.ObjectHandleFrame(New Rect(0, 0, rect.Width, rect.Height))
            Me.FindControl(Of Panel)("FrameHandles").Margin = New Thickness(handleFrame.Left, handleFrame.Top, handleFrame.Left, handleFrame.Top)
            Dim accent As Object = Nothing
            Me.TryFindResource("FP.Accent", ActualThemeVariant, accent)
            Dim accentColor = If(TryCast(accent, ISolidColorBrush)?.Color, Colors.White)
            Me.FindControl(Of Rectangle)("FrameCounter").Stroke = New SolidColorBrush(EditorView.ContrastPartner(accentColor))
        End Sub

        Private Sub OnStagePointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim stage = StageCanvas()
            Dim bench = Manager()?.Bench
            If bench Is Nothing OrElse Not e.GetCurrentPoint(stage).Properties.IsLeftButtonPressed Then Return
            Dim point = e.GetPosition(stage)
            Dim mode = EditorView.HitObjectFrame(point, _frameRect, bench.AnnotationRotation)
            If mode = DragMode.None Then Return
            e.Handled = True
            ' Ein Zahlenfeld mit getipptem Wert uebernimmt ihn, bevor die Maus ihn aendert.
            Focus()
            If mode = DragMode.Rotate AndAlso e.ClickCount = 2 Then
                bench.AnnotationRotation = 0
                Return
            End If
            Manager().BeginDrag()
            _dragMode = mode
            _dragPointer = e.Pointer
            _dragStart = point
            _dragInitialRect = _frameRect
            _dragInitialFontSize = bench.AnnotationFontSizePixels
            If mode = DragMode.Rotate Then
                ' Gedreht wird um die Mitte des Kastens, nicht um die des Textrahmens.
                _rotateCenter = PercentToStage(bench.GetWatermarkBenchRectPercent()).Center
                _rotateStartAngle = Math.Atan2(point.Y - _rotateCenter.Y, point.X - _rotateCenter.X) * 180.0 / Math.PI
                _rotateStartRotation = bench.AnnotationRotation
            End If
            e.Pointer.Capture(stage)
        End Sub

        Private Sub OnStagePointerMoved(sender As Object, e As PointerEventArgs)
            Dim stage = StageCanvas()
            Dim bench = Manager()?.Bench
            If bench Is Nothing Then Return
            Dim point = e.GetPosition(stage)
            If _dragMode = DragMode.None Then
                stage.Cursor = EditorView.GetCursorForTextDragMode(
                    EditorView.HitObjectFrame(point, _frameRect, bench.AnnotationRotation), isTextLayer:=False)
                Return
            End If
            e.Handled = True
            Dim shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            If _dragMode = DragMode.Rotate Then
                Dim angle = Math.Atan2(point.Y - _rotateCenter.Y, point.X - _rotateCenter.X) * 180.0 / Math.PI
                Dim rotation = _rotateStartRotation + (angle - _rotateStartAngle)
                rotation = ((rotation + 180.0) Mod 360.0 + 360.0) Mod 360.0 - 180.0
                If shift Then rotation = Math.Round(rotation / 15.0) * 15.0
                bench.AnnotationRotation = rotation
                ArrangeStage()
                Return
            End If
            Dim delta = point - _dragStart
            Dim target As Rect
            If _dragMode = DragMode.Move Then
                target = _dragInitialRect.Translate(New Vector(delta.X, delta.Y))
            Else
                target = ResizedFrame(bench, delta, shift)
            End If
            target = EditorView.ClampOverlayRectToReachable(target, _imageRect)
            WriteFrame(bench, target)
            PlaceFrame(target)
        End Sub

        Private Function ResizedFrame(bench As EditorViewModel, delta As Point, shift As Boolean) As Rect
            Dim size = Manager().SelectedPreviewSize.Size
            Dim minWidth = _imageRect.Width / size.Width
            Dim minHeight = _imageRect.Height / size.Height
            Dim rotation = bench.AnnotationRotation
            Dim localDelta = EditorView.RotatePoint(delta, New Point(0, 0), -rotation)
            Dim frame = EditorView.ResizeFrameAtHandle(_dragMode, _dragInitialRect, localDelta, minWidth, minHeight)
            Dim isCorner = _dragMode = DragMode.TopLeft OrElse _dragMode = DragMode.TopRight OrElse
                           _dragMode = DragMode.BottomLeft OrElse _dragMode = DragMode.BottomRight
            Dim locked = bench.IsWatermarkImageSource AndAlso bench.AnnotationLockAspect
            If _dragInitialRect.Height > 0 AndAlso (locked OrElse (isCorner AndAlso shift)) Then
                frame = EditorView.FrameWithAspect(_dragMode, frame, _dragInitialRect.Width / _dragInitialRect.Height, minWidth, minHeight)
            End If
            Return EditorView.KeepOppositeEdgeInPlace(_dragInitialRect, frame, rotation)
        End Function

        ''' <summary>Schreibt den gezogenen Rahmen in die Bedienelemente, mit denselben Regeln wie
        ''' EditorView.UpdateTextPixels: ein Text bekommt einen Schriftgrad und seinen gemessenen Kasten,
        ''' ein Bild die Masse des Rahmens, und Verschieben aendert keine Groesse.</summary>
        Private Sub WriteFrame(bench As EditorViewModel, frame As Rect)
            Dim left = frame.Left
            Dim top = frame.Top
            Dim widthPercent = bench.AnnotationWidthPercent
            Dim heightPercent = bench.AnnotationHeightPercent
            If bench.GetWatermarkBenchInkPercent().HasValue Then
                Dim scale = EditorView.TextScaleFromDrag(_dragMode, _dragInitialRect, frame)
                If scale > 0 AndAlso _dragInitialFontSize > 0 Then
                    bench.AnnotationFontSizePixels = CInt(Math.Round(Math.Max(8.0, _dragInitialFontSize * scale)))
                End If
                widthPercent = bench.AnnotationWidthPercent
                heightPercent = bench.AnnotationHeightPercent
                Dim ink = bench.GetWatermarkBenchInkPercent()
                If ink.HasValue Then
                    Dim offset = EditorView.TextFrameOffset(_imageRect.Width * widthPercent / 100.0, _imageRect.Height * heightPercent / 100.0,
                                                            EditorView.InkPercentToPixels(ink.Value, _imageRect.Width, _imageRect.Height),
                                                            bench.AnnotationRotation)
                    left -= offset.X
                    top -= offset.Y
                End If
            ElseIf _dragMode <> DragMode.Move Then
                widthPercent = frame.Width / _imageRect.Width * 100.0
                heightPercent = frame.Height / _imageRect.Height * 100.0
            End If
            bench.SetSelectedAnnotationRect((left - _imageRect.Left) / _imageRect.Width * 100.0,
                                            (top - _imageRect.Top) / _imageRect.Height * 100.0, widthPercent, heightPercent)
        End Sub

        Private Sub OnStagePointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If _dragMode = DragMode.None Then Return
            e.Pointer.Capture(Nothing)
            EndDrag()
            e.Handled = True
        End Sub

        Private Sub OnStageCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            EndDrag()
        End Sub

        Private Sub EndDrag()
            If _dragMode = DragMode.None Then Return
            _dragMode = DragMode.None
            _dragPointer = Nothing
            Manager()?.CompleteDrag()
            ArrangeStage()
        End Sub

        ''' <summary>ESC hat den Zug verworfen: das Loslassen tut danach nichts mehr.</summary>
        Private Sub OnDragCancelled(sender As Object, e As EventArgs)
            ' Zuerst der Merker, dann der Fang: sein Verlust findet so keinen Zug mehr.
            _dragMode = DragMode.None
            Dim pointer = _dragPointer
            _dragPointer = Nothing
            pointer?.Capture(Nothing)
        End Sub

    End Class

End Namespace
