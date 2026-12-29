Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports ReactiveUI
Imports FerrumPix.Services

Namespace ViewModels

    ' Ein laufender Zug auf der Buehne laesst sich mit ESC verwerfen: danach steht alles wie vor dem
    ' Druck, samt Verlauf und Wiederholen.
    '
    ' Die Ansicht meldet jeden Druck auf der Buehne (BeginGesture) und jedes Loslassen
    ' (CompleteGesture). Gemerkt wird dabei nur, wie hoch der Rueckgaengig-Stapel liegt, und was nicht
    ' im Rezept steht. Zurueckgenommen wird ueber denselben Weg wie mit STRG+Z: jeder Zug legt den
    ' Stand davor ohnehin ab. So kostet ein Druck nichts, und es gibt keine zweite Wahrheit darueber,
    ' was zum Stand gehoert.
    Partial Public Class EditorViewModel

        Private NotInheritable Class GestureState
            ''' <summary>So viele Schritte lagen beim Druck auf dem Stapel.</summary>
            Public UndoDepth As Integer
            ''' <summary>Das Wiederholen, wie es beim Druck stand, oberster Schritt zuerst. Belegt,
            ''' sobald der Zug einen Schritt abgelegt hat (siehe ClearRedoStack).</summary>
            Public HeldRedo As List(Of UndoEntry)
            Public HasChanges As Boolean
            Public EditingLayerMaskId As String
            Public WorkingMaskId As String
            Public MaskComponentIndex As Integer
            Public SelectionIsMask As Boolean
            Public PromotedLayerId As String
            Public SelectedLayerId As String
            Public SelectedLightId As String
            Public HadCloneOffset As Boolean
            Public ObjectHadCloneOffset As Boolean
            ''' <summary>Der Abbruch wartet noch auf einen Auftrag an den Bildpunkten.</summary>
            Public Cancelling As Boolean
        End Class

        Private _gesture As GestureState = Nothing

        ''' <summary>Nimmt UndoAction gerade einen verworfenen Zug zurueck? Dann bleibt die geoeffnete
        ''' Maske geoeffnet, denn sie war es schon vor dem Zug.</summary>
        Private _undoingGesture As Boolean = False

        ''' <summary>Ein verworfener Zug wartet noch auf einen Auftrag an den Bildpunkten. Solange
        ''' nimmt die Buehne keinen neuen Druck an.</summary>
        Friend ReadOnly Property IsCancellingGesture As Boolean
            Get
                Return _gesture IsNot Nothing AndAlso _gesture.Cancelling
            End Get
        End Property

        ''' <summary>Ein Druck auf der Buehne: merkt den Stand, auf den ESC zurueckfuehrt.</summary>
        Friend Sub BeginGesture()
            If IsCancellingGesture Then Return
            CompleteGesture()
            ' Ein offener Reglerzug gehoert VOR diesen Zug auf den Stapel.
            EndSliderUndoGesture()
            ' Ein Zug faellt nie mit der Aenderung davor zu einem Schritt zusammen, sonst gaebe es
            ' keinen Stand, auf den er sich zuruecknehmen laesst.
            ResetUndoCapture()
            _gesture = New GestureState With {
                .UndoDepth = _undoStack.Count,
                .HasChanges = _hasChanges,
                .EditingLayerMaskId = _editingLayerMaskId,
                .WorkingMaskId = _workingMaskId,
                .MaskComponentIndex = _activeMaskComponentIndex,
                .SelectionIsMask = _activeSelectionIsMask,
                .PromotedLayerId = _selectionPromotedLayerId,
                .SelectedLayerId = _selectedMaskedAdjustmentLayerId,
                .SelectedLightId = _selectedLightId,
                .HadCloneOffset = _hasCloneOffset,
                .ObjectHadCloneOffset = _objectHasCloneOffset}
        End Sub

        ''' <summary>Losgelassen: der Zug gilt, sein Vorstand wird nicht mehr gebraucht.</summary>
        Friend Sub CompleteGesture()
            If _gesture Is Nothing OrElse _gesture.Cancelling Then Return
            ForgetGesture()
        End Sub

        Private Sub ForgetGesture()
            Dim gesture = _gesture
            _gesture = Nothing
            If gesture IsNot Nothing AndAlso gesture.HeldRedo IsNot Nothing Then ReleaseUndoEntries(gesture.HeldRedo)
        End Sub

        ''' <summary>Der erste Schritt eines Zuges leert das Wiederholen; bis zum Loslassen wird es nur
        ''' beiseitegelegt. True: erledigt, nichts mehr freizugeben.</summary>
        Private Function HoldRedoForGesture() As Boolean
            If _gesture Is Nothing OrElse _gesture.HeldRedo IsNot Nothing Then Return False
            _gesture.HeldRedo = _redoStack.ToList()
            _redoStack.Clear()
            Return True
        End Function

        Private Sub ReleaseUndoEntries(entries As IEnumerable(Of UndoEntry))
            For Each entry In entries
                If entry.Patch IsNot Nothing Then _workingImage.DiscardPatch(entry.Patch)
                ' Auch das volle Arbeitsbild eines Groessenschritts - unerreichbar geworden, und es
                ' ist das groesste Einzelstueck, das ein Eintrag halten kann.
                entry.WorkingFull?.Dispose()
                entry.WorkingFull = Nothing
            Next
        End Sub

        ''' <summary>Verwirft den laufenden Zug: alles steht wieder wie vor dem Druck, und es bleibt kein
        ''' Schritt. Die Ansicht hat ihren Teil (Fang, Vorschaulinien) da schon beendet.</summary>
        Friend Sub CancelGesture()
            If IsCancellingGesture Then Return
            Dim reloadObjectPanel = DropGestureStates()
            If _gesture Is Nothing Then Return
            If Not HistoryWaitsForPendingWork() AndAlso _pendingLiftRollbacks = 0 Then
                RevertGesture(reloadObjectPanel)
                Return
            End If
            ' Ein Auftrag an den Bildpunkten laeuft noch (ein Strich davor, das Herausheben des
            ' Auswahlinhalts). Bis er fertig ist, laesst sich kein Schritt zuruecknehmen.
            _gesture.Cancelling = True
            Dim ignored = RevertGestureWhenIdleAsync(_gesture, reloadObjectPanel)
        End Sub

        Private Async Function RevertGestureWhenIdleAsync(gesture As GestureState, reloadObjectPanel As Boolean) As Task
            Dim document = _currentImagePath
            Dim top = If(_undoStack.Count > 0, _undoStack.Peek(), Nothing)
            While Object.ReferenceEquals(_gesture, gesture) AndAlso
                  String.Equals(document, _currentImagePath, StringComparison.Ordinal) AndAlso
                  (HistoryWaitsForPendingWork() OrElse _pendingLiftRollbacks > 0)
                Await Task.Delay(10)
            End While
            If Not Object.ReferenceEquals(_gesture, gesture) Then Return
            ' Liegt inzwischen etwas anderes obenauf, gehoert es nicht zum Zug: dann bleibt alles stehen.
            Dim unchanged = String.Equals(document, _currentImagePath, StringComparison.Ordinal) AndAlso
                            (_undoStack.Count <= gesture.UndoDepth OrElse Object.ReferenceEquals(_undoStack.Peek(), top))
            If Not unchanged Then
                ForgetGesture()
                Return
            End If
            Try
                RevertGesture(reloadObjectPanel)
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.CancelGesture", ex)
                ForgetGesture()
            End Try
        End Function

        ''' <summary>Beendet jeden Zug, ohne ihn zu uebernehmen. True: das Objektpanel hat waehrend des
        ''' Zuges nicht mitgelesen und muss danach neu geladen werden.</summary>
        Private Function DropGestureStates() As Boolean
            Dim reloadObjectPanel = _annotationPanelReloadPending
            If _annotationPlacementEditActive Then
                _annotationPlacementEditActive = False
                DropDragMaskFollow()
                _liftFollowDragStart = Nothing
                Me.RaisePropertyChanged(NameOf(IsLiftedSelectionTransforming))
                _annotationPanelReloadPending = False
                ' Der Zug hatte das Aufzeichnen angehalten.
                _suppressUndoCapture = False
            End If

            CancelSelectionContentMove()
            CancelSelectionMoveTransaction()
            _maskeSchiebt = False

            _gradientDragActive = False
            _gradientDragPending = False
            _gradientDragMaskId = ""
            _gradientDragUndoEntry = Nothing
            _gradientHandle = -1
            _linearGradientDrag = Nothing
            _gradientHandleStepPushed = False

            CancelPerspectiveGuideDrag()
            _perspectiveCornerDrag = -1
            _warpDragIndex = -1
            _envelopeDragIndex = -1
            _linienDragIndex = -1
            _linienDragTeil = -1
            _objectCornerDrag = -1
            If _liquifyStroking Then
                _liquifyStroking = False
                StopLiquifyTimer()
            End If

            _pathShapingIndex = -1
            _pathDragIndex = -1
            _pathDragPart = ""
            _pathDragCapturedUndo = False
            _pathDragWasSmooth = False
            _pathDragStartAnchor = Nothing

            EndLightEdit()
            DropRetouchStroke()
            ResetUndoCapture()
            Return reloadObjectPanel
        End Function

        ''' <summary>Wirft den laufenden Retuschezug weg. Seine Punkte leben nur bis zum Loslassen; im
        ''' Arbeitsbild oder im Bild einer Ebene ist noch nichts angekommen.</summary>
        Private Sub DropRetouchStroke()
            If Not _retouchStrokeActive Then Return
            _retouchStrokeActive = False
            Dim keep = Math.Max(0, Math.Min(_retouchStrokeStartSpotIndex, _retouchSpots.Count))
            If _objectRetouchTarget Is Nothing AndAlso keep < _retouchSpots.Count Then
                _retouchSpots.RemoveRange(keep, _retouchSpots.Count - keep)
            End If
            _retouchStrokeStartSpotIndex = 0
            _objectRetouchSpots.Clear()
            _objectRetouchDisplaySpots.Clear()
            _objectRetouchTarget = Nothing
            _objectRetouchPlacement = Nothing
            _lastRetouchLivePreviewUtc = DateTime.MinValue
            ' Die Live-Puffer tragen den verworfenen Zug schon.
            DisposeRetouchLiveBuffers()
            ClearRetouchLivePatch()
            RaiseSaveAvailabilityChanged()
        End Sub

        Private Sub RevertGesture(reloadObjectPanel As Boolean)
            Dim gesture = _gesture
            Dim reverted = _undoStack.Count > gesture.UndoDepth
            _undoingGesture = True
            Try
                While _undoStack.Count > gesture.UndoDepth
                    Dim before = _undoStack.Count
                    UndoAction()
                    If _undoStack.Count >= before Then Exit While
                End While
            Finally
                _undoingGesture = False
            End Try

            If gesture.HeldRedo IsNot Nothing Then
                ' Was der verworfene Zug hinterliess, ist nicht wiederholbar; das Wiederholen von vor
                ' dem Druck gilt wieder.
                ReleaseUndoEntries(_redoStack)
                _redoStack.Clear()
                For i = gesture.HeldRedo.Count - 1 To 0 Step -1
                    _redoStack.Push(gesture.HeldRedo(i))
                Next
                gesture.HeldRedo = Nothing
            End If
            _gesture = Nothing

            RestoreGestureBindings(gesture)
            If reloadObjectPanel AndAlso HasSelectedAnnotation Then
                _isLoadingAnnotation = True
                Try
                    LoadSelectedAnnotationIntoEditor()
                Finally
                    _isLoadingAnnotation = False
                End Try
            End If
            If reverted Then RebuildHistorySteps()
            SchedulePreviewUpdate(markDirty:=False)
            RestoreOpenWarpPreview()
            _hasChanges = gesture.HasChanges
            RaiseSaveAvailabilityChanged()
            Me.RaisePropertyChanged(NameOf(CanUndo))
            Me.RaisePropertyChanged(NameOf(CanRedo))
        End Sub

        ''' <summary>Eine Verzerrung am Bild, die vor dem Zug schon offen war, zeigt nur ihre Vorschau.
        ''' Erst nach dem Anstossen des Renders, denn der raeumt jede Vorschau ab.</summary>
        Private Sub RestoreOpenWarpPreview()
            If _currentTool <> EditorTool.Warp OrElse WarpsTheObject Then Return
            If IsWarpLiquify AndAlso HasLiquifyChanges Then
                PrepareWarpPreview(LiquifySteps, LiquifySteps, AddressOf GridPointToDisplay)
                RefreshLiquifyPreview()
            ElseIf IsWarpGrid AndAlso HasWarpGridChanges Then
                PrepareGridPreview()
                RefreshGridPreview()
            ElseIf IsWarpEnvelope AndAlso HasEnvelopeChanges Then
                PrepareEnvelopePreview()
                RefreshEnvelopePreview()
            ElseIf IsWarpLines AndAlso HasLineChanges Then
                PrepareLinePreview()
                RefreshLinePreview()
            End If
        End Sub

        ''' <summary>Was nicht im Rezept steht: welche Maske geoeffnet ist, welche Ebene und welches
        ''' Licht markiert sind, der Versatz des Stempels.</summary>
        Private Sub RestoreGestureBindings(gesture As GestureState)
            _editingLayerMaskId = gesture.EditingLayerMaskId
            _workingMaskId = gesture.WorkingMaskId
            _activeMaskComponentIndex = gesture.MaskComponentIndex
            _selectionPromotedLayerId = gesture.PromotedLayerId
            _hasCloneOffset = gesture.HadCloneOffset
            _objectHasCloneOffset = gesture.ObjectHadCloneOffset
            If _activeSelectionIsMask <> gesture.SelectionIsMask Then
                _activeSelectionIsMask = gesture.SelectionIsMask
                Me.RaisePropertyChanged(NameOf(ActiveSelectionIsMask))
                RaiseCurrentTargetChanged()
            End If
            If _selectedMaskedAdjustmentLayerId <> gesture.SelectedLayerId Then
                _selectedMaskedAdjustmentLayerId = gesture.SelectedLayerId
                RebuildLayerRows()
            End If
            If _selectedLightId <> gesture.SelectedLightId Then
                _selectedLightId = gesture.SelectedLightId
                RebuildLightRows()
                RaiseLightProperties()
            End If
            RaiseMaskComponentsChanged()
            RaiseGradientPropertiesChanged()
            RaisePathOverlayChanged()
            PublishMaskBrushOverlay(nurWennSichtbar:=True)
        End Sub

    End Class
End Namespace
