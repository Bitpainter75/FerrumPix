Imports Avalonia
Imports System.Collections.Generic
Imports System.Linq
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.VisualTree
Imports FerrumPix.Controls
Imports FerrumPix.ViewModels

Namespace Views

    ' ESC verwirft den laufenden Zug auf der Buehne, gleich mit welchem Werkzeug. Alles steht danach
    ' wie vor dem Druck, und das Loslassen tut nichts mehr. Erst ohne laufenden Zug hat ESC seine
    ' uebrigen Bedeutungen (Abwaehlen, Verzerrung schliessen, Editor verlassen).
    '
    ' Den Stand der Bearbeitung nimmt das ViewModel zurueck (EditorViewModelGestureCancel.vb). Hier
    ' steht, was nur die Ansicht weiss: Fang, Vorschaulinien, Ausschnitt, Hilfslinien.
    Partial Public Class EditorView

        ''' <summary>Der Zeiger des laufenden Zuges, fuer die Freigabe des Fangs beim Abbruch.</summary>
        Private _gesturePointer As IPointer = Nothing
        ''' <summary>ESC hat eben einen Zug verworfen und ist noch gedrueckt. Die Wiederholungen der
        ''' gehaltenen Taste waehlten sonst ab und verliessen den Editor.</summary>
        Private _escapeCancelledGesture As Boolean = False
        Private _gestureGuidesX As List(Of Double) = Nothing
        Private _gestureGuidesY As List(Of Double) = Nothing
        Private _gestureSliderPosition As Double

        ''' <summary>Im Tunnel, also vor jedem Zweig, der den Druck annimmt: so gilt der gemerkte
        ''' Stand fuer jeden Zug, auch fuer den Objektrahmen, die Lineale und die Lichtquellen.</summary>
        Private Sub OnStageGesturePressed(sender As Object, e As PointerPressedEventArgs)
            If Not IsOnStage(TryCast(e.Source, Visual)) Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            If vm.IsCancellingGesture Then
                e.Handled = True
                Return
            End If
            ' Eine zweite Taste waehrend eines Zuges beginnt keinen neuen.
            If e.GetCurrentPoint(Nothing).Properties.PointerUpdateKind <> PointerUpdateKind.LeftButtonPressed Then
                If Not IsStageGestureRunning() Then _gesturePointer = e.Pointer
                Return
            End If
            _gesturePointer = e.Pointer
            _gestureGuidesX = _guidesX.ToList()
            _gestureGuidesY = _guidesY.ToList()
            _gestureSliderPosition = _sliderPosition
            vm.BeginGesture()
        End Sub

        Private Sub OnStageGestureReleased(sender As Object, e As PointerReleasedEventArgs)
            If e.InitialPressMouseButton <> MouseButton.Left Then Return
            TryCast(DataContext, EditorViewModel)?.CompleteGesture()
        End Sub

        Private Function IsOnStage(source As Visual) As Boolean
            ' Der gemeinsame Rahmen von Buehne und Linealen.
            Dim stage = Me.FindControl(Of Canvas)("PreviewCanvas")?.GetVisualParent()
            Return stage IsNot Nothing AndAlso source IsNot Nothing AndAlso
                   (Object.ReferenceEquals(stage, source) OrElse stage.IsVisualAncestorOf(source))
        End Function

        Private Function IsStageGestureRunning() As Boolean
            Return HasActivePointerGesture() OrElse _isTextDragging OrElse _isSubjectDragging OrElse
                   _isStraightenLineDragging OrElse _trackpadPendingPress IsNot Nothing OrElse
                   If(Me.FindControl(Of LightSourceOverlay)("LightOverlay")?.IsDragging, False)
        End Function

        ''' <summary>ESC im Tunnel. True: die Taste ist verbraucht.</summary>
        Private Function CancelGestureOnEscape(vm As EditorViewModel) As Boolean
            If _escapeCancelledGesture Then Return True
            If vm Is Nothing Then Return False
            ' Waehrend ein Abbruch noch auf einen Auftrag wartet, gibt es nichts abzuwaehlen.
            If vm.IsCancellingGesture Then Return True
            ' Ein Pfadentwurf entsteht ueber viele Klicks; ESC verwirft ihn als Ganzes.
            If vm.HasPathDraft OrElse Not IsStageGestureRunning() Then Return False
            CancelActiveGesture(vm)
            _escapeCancelledGesture = True
            Return True
        End Function

        Private Sub CancelActiveGesture(vm As EditorViewModel)
            Dim wasPanning = _isPanDragging
            Dim wasComparing = _isDraggingSlider
            Dim wasGuideDragging = _isGuideDragging
            Dim wasMaskBrush = _isMaskBrushDrawing
            Dim restoreCrop = _isCropDragging AndAlso _cropDragPushedLive AndAlso _cropDragStartMargins.HasValue
            Dim cropMargins = _cropDragStartMargins

            ' Zuerst die Merker, dann der Fang: sein Verlust und das Loslassen finden so keinen Zug
            ' mehr vor, den sie uebernehmen koennten.
            ClearGestureFlags()
            Me.FindControl(Of LightSourceOverlay)("LightOverlay")?.DropDrag()
            Dim pointer = _gesturePointer
            _gesturePointer = Nothing
            pointer?.Capture(Nothing)

            If wasPanning Then
                _panX = _panStartOffsetX
                _panY = _panStartOffsetY
            End If
            If wasComparing Then _sliderPosition = _gestureSliderPosition
            If wasGuideDragging Then RestoreGestureGuides()
            If restoreCrop Then
                Dim m = cropMargins.Value
                vm.RestorePendingCropDisplayMargins(m.Left, m.Top, m.Right, m.Bottom)
            End If

            vm.CancelGesture()

            _lassoPoints.Clear()
            _brushPoints.Clear()
            _brushPressures.Clear()
            _maskBrushPoints.Clear()
            _maskBrushPressures.Clear()
            _smoothedBrushPosition = Nothing
            ResetBrushLineConstraint()
            If Not _hideBrushPreviewAfterBake Then ShowBrushPreviewLine(False)
            If wasMaskBrush Then vm.CancelMaskBrushStroke()

            Dim marquee = Me.FindControl(Of Border)("ObjectMarquee")
            If marquee IsNot Nothing Then marquee.IsVisible = False
            HideStraightenLine()
            HideTextSizeBadge()
            HideTextSnapGuides()
            HideSelectionDragOverlay()
            UpdateSelectionOverlayVisibility()
            UpdateGuideLines()
            UpdateSliderLayout()
        End Sub

        Private Sub ClearGestureFlags()
            _maskOutsideClickStart = Nothing
            _trackpadPendingPress = Nothing
            _trackpadPendingSender = Nothing
            _isPanDragging = False
            _isDraggingSlider = False
            _objectMarqueeActive = False
            _isGuideDragging = False
            _guideDragIndex = -1
            _isStraightenLineDragging = False

            _isTextDragging = False
            _textDragMode = TextDragMode.None
            _textDragPlacementStarted = False

            _isCropDragging = False
            _cropDragMode = CropDragMode.None
            _cropDragPushedLive = False
            _cropDragStartMargins = Nothing

            _isSelectionDragging = False
            _isSubjectDragging = False
            _isLassoDrawing = False
            _isSelectionMoveDragging = False
            _selectionMoveCarriesContent = False
            _selectionContentMoveOwned = False
            _selectionDragReplacesExisting = False
            _selectionClickOutsideActiveSelection = False
            _selectionGestureMoved = False

            _isMaskBrushDrawing = False
            _isMaskMoveDragging = False
            _isGradientDragging = False
            _isBrushDrawing = False
            _isRetouching = False

            _isPerspectiveDragging = False
            _isPerspectiveGuideDragging = False
            _isWarpDragging = False
            _isEnvelopeDragging = False
            _isLiquifyStroking = False
            _isLineDragging = False
            _isObjectCornerDragging = False
            _isPathPointerActive = False
        End Sub

        Private Sub RestoreGestureGuides()
            If _gestureGuidesX Is Nothing OrElse _gestureGuidesY Is Nothing Then Return
            _guidesX.Clear()
            _guidesX.AddRange(_gestureGuidesX)
            _guidesY.Clear()
            _guidesY.AddRange(_gestureGuidesY)
        End Sub

    End Class
End Namespace
