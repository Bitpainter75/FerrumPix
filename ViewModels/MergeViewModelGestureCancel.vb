Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports ReactiveUI
Imports FerrumPix.Services

Namespace ViewModels

    ' Ein laufender Zug auf der Buehne von HDR und Fokusstapel laesst sich mit ESC verwerfen, wie im
    ' Editor (EditorViewModelGestureCancel.vb): die Ansicht meldet den Druck, hier steht der Stand
    ' davor. Die Masken gehen ueber denselben Schritt zurueck, den der Zug fuer STRG+Z abgelegt hat.
    Partial Public Class MergeViewModel

        Private NotInheritable Class GestureState
            Public MaskUndo As List(Of (Row As MergeShotRow, Shape As ImageMask, Active As Integer))
            ''' <summary>Die Werte der Maske: ohne Bestandteile sind sie ihr einziger Stand.</summary>
            Public MaskRow As MergeShotRow
            Public MaskValues As Single()
            Public MasksEdited As Boolean
            Public SliderUndoKey As String
            ''' <summary>Stand vor dem Druck schon eine Vorschau an? Dann kommt sie nach dem Abbruch.</summary>
            Public PreviewWanted As Boolean
            Public Checkpoint As MergeCheckpoint
            Public CropRect As Avalonia.Rect?
            Public SavedPath As String
            Public UnsavedResult As Boolean
            Public CheckpointSavedPath As String
            Public AlignmentRegion As MergeAlignmentRegion
            Public ResultOutdated As Boolean
            Public ComparePosition As Double
        End Class

        Private _gesture As GestureState = Nothing

        ''' <summary>Ein Druck auf der Buehne: merkt den Stand, auf den ESC zurueckfuehrt.</summary>
        Friend Sub BeginGesture()
            _gesture = New GestureState With {
                .MaskUndo = _maskUndo.ToList(),
                .MaskRow = _selectedRow,
                .MaskValues = _selectedRow?.Mask?.Values,
                .MasksEdited = _masksEditedSinceCheckpoint,
                .SliderUndoKey = _sliderUndoKey,
                .PreviewWanted = _previewWanted OrElse _previewRefresh IsNot Nothing,
                .Checkpoint = _currentCheckpoint,
                .CropRect = _cropRect,
                .SavedPath = _savedPath,
                .UnsavedResult = _hasUnsavedResult,
                .CheckpointSavedPath = If(_currentCheckpoint?.SavedPath, ""),
                .AlignmentRegion = _alignmentRegion,
                .ResultOutdated = _isResultOutdated,
                .ComparePosition = _comparePosition}
        End Sub

        ''' <summary>Losgelassen: der Zug gilt.</summary>
        Friend Sub CompleteGesture()
            _gesture = Nothing
        End Sub

        ''' <summary>Verwirft den laufenden Zug. Die Ansicht hat ihre Merker da schon geloescht.</summary>
        Friend Sub CancelGesture()
            Dim gesture = _gesture
            _gesture = Nothing
            If gesture Is Nothing Then Return
            ' Ist waehrend des Zugs ein Lauf fertig geworden, gehoeren Rahmen und Ergebnis zu diesem.
            Dim sameResult = Object.ReferenceEquals(gesture.Checkpoint, _currentCheckpoint)

            Dim maskChanged = _strokeRow IsNot Nothing OrElse (_gradientHandle >= 0 AndAlso _gradientStepPushed)
            Dim maskDrag = maskChanged OrElse _shapeStart.HasValue
            DropStroke()
            _shapeStart = Nothing
            _shapeRow = Nothing
            _shapePoints.Clear()
            _gradientHandle = MaskGradientHandles.NoHandle
            _linearGradientDrag = Nothing
            _gradientRow = Nothing
            _gradientStepPushed = False
            Dim frameDrag = _isFrameDragActive
            _isFrameDragActive = False

            If maskChanged Then RestoreMaskBeforeGesture(gesture, sameResult)
            If maskDrag Then
                Me.RaisePropertyChanged(NameOf(LassoPath))
                UpdateMaskOverlay()
            End If
            If frameDrag AndAlso sameResult Then RestoreFramesBeforeGesture(gesture)
            ComparePosition = gesture.ComparePosition

            ' Was der Zug selbst angefordert hat, faellt weg; was vorher anstand oder ein Lauf
            ' waehrenddessen braucht, kommt jetzt.
            If maskDrag OrElse frameDrag Then _previewWanted = gesture.PreviewWanted OrElse (maskChanged AndAlso Not sameResult)
            If _previewWanted Then SchedulePreviewRefresh()
        End Sub

        Private Sub DropStroke()
            _strokeRow = Nothing
            _strokeIndex = -1
            _strokeLast = Nothing
            _strokeRaise = Nothing
            _strokeLower = Nothing
            _strokeStartRaise = Nothing
            _strokeStartLower = Nothing
            _strokePoints.Clear()
        End Sub

        ''' <summary>STRG+Z mitten im Zug, wie im Editor: ein Strich legt seinen Schritt dort erst beim
        ''' Loslassen ab, also geht der Schritt DAVOR zurueck und der Strich laeuft weiter, samt dem, was
        ''' schon gemalt ist. Ein bewegter Griff geht auf seinen Anfang zurueck; bewegt man ihn weiter,
        ''' entsteht wieder ein Schritt. True: erledigt.</summary>
        Private Function UndoMaskDuringGesture() As Boolean
            If _strokeRow IsNot Nothing Then
                UndoBeforeStroke()
                Return True
            End If
            If _gradientHandle < 0 Then Return False
            If _gradientStepPushed Then
                _gradientStepPushed = False
                TakeBackMaskStep()
                If _gesture IsNot Nothing AndAlso Object.ReferenceEquals(_gesture.Checkpoint, _currentCheckpoint) Then
                    _masksEditedSinceCheckpoint = _gesture.MasksEdited
                End If
                Return True
            End If
            ' Noch nicht bewegt: der Schritt davor geht zurueck, und mit ihm vielleicht der Verlauf, an
            ' dem der Griff haengt.
            _gradientHandle = MaskGradientHandles.NoHandle
            _linearGradientDrag = Nothing
            _gradientRow = Nothing
            Return False
        End Function

        Private Sub UndoBeforeStroke()
            If _gesture Is Nothing OrElse _gesture.MaskUndo.Count = 0 Then Return
            ' Aufnahme oder Werkzeug mitten im Strich gewechselt: er liesse sich nicht neu ansetzen.
            Dim erasing = If(_strokeOnGradient, Not _strokeRaiseIsAdd, _strokeRaise Is Nothing)
            If _strokeRow IsNot _selectedRow OrElse
               _stageTool <> If(erasing, MergeStageTool.MaskEraser, MergeStageTool.MaskBrush) Then Return
            Dim w = _strokeRow.Shape.SourceWidthPixels, h = _strokeRow.Shape.SourceHeightPixels
            Dim points = _strokePoints.Select(Function(p) New Avalonia.Point(p.X / CDbl(w), p.Y / CDbl(h))).ToList()
            DropStroke()
            RestoreMaskBeforeGesture(_gesture, Object.ReferenceEquals(_gesture.Checkpoint, _currentCheckpoint))
            TakeBackMaskStep()
            RebaseGestureOnMasks()
            If BeginMaskStroke() Then PaintMaskAlong(points)
        End Sub

        ''' <summary>Ein Schritt ging waehrend des Zugs zurueck: ESC fuehrt danach auf den Stand ohne ihn.
        ''' Die Vorschau dazu steht noch aus.</summary>
        Private Sub RebaseGestureOnMasks()
            If _gesture Is Nothing Then Return
            _gesture.MaskUndo = _maskUndo.ToList()
            _gesture.MaskRow = _selectedRow
            _gesture.MaskValues = _selectedRow?.Mask?.Values
            _gesture.MasksEdited = _masksEditedSinceCheckpoint
            _gesture.SliderUndoKey = _sliderUndoKey
            _gesture.PreviewWanted = True
        End Sub

        Private Sub RestoreMaskBeforeGesture(gesture As GestureState, sameResult As Boolean)
            Dim before = _maskUndo(_maskUndo.Count - 1)
            _maskUndo.Clear()
            _maskUndo.AddRange(gesture.MaskUndo)
            _sliderUndoKey = gesture.SliderUndoKey
            Dim row = before.Row
            row.Shape = before.Shape
            row.ActiveComponentIndex = before.Active
            If before.Shape Is Nothing AndAlso Object.ReferenceEquals(row, gesture.MaskRow) AndAlso
               gesture.MaskValues IsNot Nothing AndAlso row.Mask IsNot Nothing Then
                row.Mask.Values = gesture.MaskValues
                row.RaiseMaskChanged()
            Else
                RebuildMask(row)
            End If
            If sameResult AndAlso Not _isRunning Then _masksEditedSinceCheckpoint = gesture.MasksEdited
            RefreshMaskComponentRows()
            RaiseGradientSettingsChanged()
            RaiseSelectedMaskChanged()
            Me.RaisePropertyChanged(NameOf(HasAnyMask))
        End Sub

        Private Sub RestoreFramesBeforeGesture(gesture As GestureState)
            _cropRect = gesture.CropRect
            If _currentCheckpoint IsNot Nothing Then
                _currentCheckpoint.CropRect = gesture.CropRect
                _currentCheckpoint.SavedPath = gesture.CheckpointSavedPath
            End If
            If _savedPath <> gesture.SavedPath Then SavedPath = gesture.SavedPath
            If _hasUnsavedResult <> gesture.UnsavedResult Then HasUnsavedResult = gesture.UnsavedResult
            _alignmentRegion = gesture.AlignmentRegion
            If _isResultOutdated <> gesture.ResultOutdated Then IsResultOutdated = gesture.ResultOutdated
            RaiseCropChanged()
            RaiseAlignmentRegionChanged()
        End Sub

    End Class
End Namespace
