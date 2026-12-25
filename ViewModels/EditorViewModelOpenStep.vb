Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services

' DER OFFENE SCHRITT: was in Transformieren, Bildgroesse oder Verzerren eingestellt, aber noch nicht
' angewendet ist. Er steht weder im Rezept noch in der Datei. Gefragt wird deshalb auf jedem Weg, auf
' dem er verloren ginge: beim Werkzeugwechsel (SetToolCommand) und vor dem Speichern beim Verlassen
' des Bildes (ConfirmSaveBeforeLeavingAsync). Die Perspektive zaehlt nicht dazu, sie steht in Reglern.
Namespace ViewModels

    Partial Public Class EditorViewModel

        ''' <summary>Die Arten in der Reihenfolge, in der sie nach der sichtbaren angewendet werden.</summary>
        Private Shared ReadOnly WarpKindOrder As String() = {"Gitter", "Linien", "Verformen", "Liquify"}

        ''' <summary>Steht im aktuellen Werkzeug etwas, das noch "Anwenden" braucht?</summary>
        Public ReadOnly Property HasOpenToolStep As Boolean
            Get
                If Not HasDocument Then Return False
                Select Case _currentTool
                    Case EditorTool.Transform : Return CanApplyTransform
                    Case EditorTool.Resize : Return HasImageResizeChanges OrElse HasCanvasSizeChanges
                    Case EditorTool.Warp : Return OpenImageWarpKinds().Count > 0
                    Case Else : Return False
                End Select
            End Get
        End Property

        ''' <summary>Alle offenen Verzerrungen des BILDES, die sichtbare zuerst: so wendet sie auch an,
        ''' wer die Knoepfe im Panel der Reihe nach drueckt. Jede wird ein eigener Schritt der
        ''' Geometriekette (<see cref="ApplyNodeWarp"/>).
        '''
        ''' Ist ein Objekt markiert, gehoeren die Anfasser ihm, und der Stand des Bildes liegt
        ''' beiseite (<see cref="RefreshWarpSpace"/>); gefragt wird dann dieser.</summary>
        Private Function OpenImageWarpKinds() As List(Of String)
            Dim stashed = _warpSpaceObject >= 0
            Return WarpKindOrder.
                Where(Function(k) If(stashed, HasStashedWarp(k), HasLiveWarp(k))).
                OrderBy(Function(k) If(String.Equals(k, _warpMode, StringComparison.Ordinal), 0, 1)).
                ToList()
        End Function

        Private Function HasLiveWarp(kind As String) As Boolean
            Select Case kind
                Case "Gitter" : Return HasWarpGridChanges
                Case "Linien" : Return HasLineChanges
                Case "Verformen" : Return HasEnvelopeChanges
                Case "Liquify" : Return HasLiquifyChanges
                Case Else : Return False
            End Select
        End Function

        Private Function HasStashedWarp(kind As String) As Boolean
            Select Case kind
                Case "Gitter"
                    Return _gridImageColumns >= 2 AndAlso
                           NodesMoved(_gridImageX, _gridImageY, _gridImageColumns, _gridImageRows, 0.01)
                Case "Linien"
                    Return _linienBild.Any(Function(l) l.IsMoved)
                Case "Verformen"
                    If _envelopeImage Is Nothing OrElse _envelopeImage.Length <> 24 Then Return False
                    Dim neutral = NeutralEnvelope(CurrentEnvelopeRect())
                    Return Enumerable.Range(0, 24).Any(Function(i) Math.Abs(_envelopeImage(i) - neutral(i)) > 0.01)
                Case "Liquify"
                    Return NodesMoved(_liquifyImageX, _liquifyImageY, LiquifySteps, LiquifySteps, 0.0005) OrElse
                           CellsMoved(_liquifyImageCells)
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>Weicht ein Knotenraster von der geraden Lage ab?</summary>
        Private Shared Function NodesMoved(xs As Double(), ys As Double(), columns As Integer, rows As Integer,
                                           tolerance As Double) As Boolean
            Dim count = (columns + 1) * (rows + 1)
            If xs Is Nothing OrElse ys Is Nothing OrElse xs.Length <> count OrElse ys.Length <> count Then Return False
            For i = 0 To count - 1
                If Math.Abs(xs(i) - (i Mod (columns + 1)) * 100.0 / columns) > tolerance OrElse
                   Math.Abs(ys(i) - (i \ (columns + 1)) * 100.0 / rows) > tolerance Then Return True
            Next
            Return False
        End Function

        Private Shared Function WarpKindLabel(kind As String) As String
            If kind = "Liquify" Then Return LocalizationService.T("Verflüssigen")
            Return LocalizationService.T(kind)
        End Function

        ''' <summary>Fragt nach dem offenen Schritt des aktuellen Werkzeugs: Anwenden, Verwerfen oder
        ''' Abbrechen. Ohne offenen Schritt kommt keine Frage. Angewendet steht er sofort im Rezept;
        ''' die Frage nach dem Speichern und das automatische Speichern danach sehen ihn also schon.
        '''
        ''' <paramref name="toolSwitch"/>: beim Werkzeugwechsel macht das Zuruecknehmen der Wechsel
        ''' selbst (<see cref="DiscardUncommittedToolEdits"/> und der Setter von CurrentTool) und
        ''' nennt es in der Fusszeile.</summary>
        ''' <returns>False heisst: der Nutzer will bleiben, der Schritt bleibt offen.</returns>
        Private Async Function ConfirmOpenStepAsync(Optional toolSwitch As Boolean = False) As Task(Of Boolean)
            If _mainVm Is Nothing OrElse Not HasOpenToolStep Then Return True
            Select Case _currentTool
                Case EditorTool.Transform : Return Await ConfirmPendingTransformAsync(toolSwitch)
                Case EditorTool.Resize : Return Await ConfirmPendingResizeAsync(toolSwitch)
                Case Else : Return Await ConfirmPendingWarpAsync(toolSwitch)
            End Select
        End Function

        Private Async Function ConfirmPendingTransformAsync(toolSwitch As Boolean) As Task(Of Boolean)
            Dim choice = Await _mainVm.ShowApplyOrDiscardAsync(
                LocalizationService.T("Transformieren anwenden?"),
                LocalizationService.T("Zuschnitt und Lage sind noch nicht übernommen."))
            If choice = SaveChangesDialogResult.Cancelled Then Return False
            If choice = SaveChangesDialogResult.Save Then
                Await ApplyTransformAsync()
            ElseIf Not toolSwitch Then
                DiscardUncommittedToolEdits(EditorTool.Transform)
            End If
            Return True
        End Function

        ''' <summary>Bildgroesse und Leinwand stehen im selben Werkzeug und kommen in EINER Frage.
        ''' Angewendet wird erst die Groesse, dann die Leinwand, wie die Vorschau beide rechnet.</summary>
        Private Async Function ConfirmPendingResizeAsync(toolSwitch As Boolean) As Task(Of Boolean)
            Dim names As New List(Of String)()
            If HasImageResizeChanges Then names.Add(LocalizationService.T("Bildgröße"))
            If HasCanvasSizeChanges Then names.Add(LocalizationService.T("Leinwandgröße"))
            Dim choice = Await _mainVm.ShowApplyOrDiscardAsync(
                LocalizationService.T("Bildgröße"),
                String.Format(LocalizationService.T("Noch offen: {0}"), String.Join(", ", names)))
            If choice = SaveChangesDialogResult.Cancelled Then Return False
            If choice = SaveChangesDialogResult.Save Then
                Await ApplyResizeAsync()
                Await ApplyCanvasAsync()
            ElseIf Not toolSwitch Then
                DiscardUncommittedToolEdits(EditorTool.Resize)
            End If
            Return True
        End Function

        ''' <summary>EINE Frage fuer alle offenen Arten, jede beim Namen genannt: Gitter, Linien,
        ''' Verformen und Verfluessigen bleiben beim Umschalten stehen, und ENTER und ESC bedienen nur
        ''' die sichtbare (<see cref="HasOpenWarpTransaction"/>).</summary>
        Private Async Function ConfirmPendingWarpAsync(toolSwitch As Boolean) As Task(Of Boolean)
            Dim kinds = OpenImageWarpKinds()
            If kinds.Count = 0 Then Return True
            Dim choice = Await _mainVm.ShowApplyOrDiscardAsync(
                LocalizationService.T("Verzerren"),
                String.Format(LocalizationService.T("Noch offen: {0}"), String.Join(", ", kinds.Select(AddressOf WarpKindLabel))) &
                Environment.NewLine & Environment.NewLine &
                LocalizationService.T("Anwenden übernimmt die Verzerrung ins Rezept: Masken und eingefügte Objekte gehen mit, und beim nächsten Öffnen steht sie wieder da."))
            If choice = SaveChangesDialogResult.Cancelled Then Return False
            If choice = SaveChangesDialogResult.Discard AndAlso toolSwitch Then Return True

            ' Mit markiertem Objekt gehoeren die Anfasser ihm: erst zurueck zum Stand des Bildes.
            If _warpSpaceObject >= 0 Then SelectedAnnotationIndex = -1
            For Each kind In kinds
                If choice = SaveChangesDialogResult.Save Then ApplyImageWarp(kind) Else ResetImageWarpKind(kind)
            Next
            If choice = SaveChangesDialogResult.Discard Then StatusText = LocalizationService.T("Verzerrung verworfen")
            Return True
        End Function

        ''' <summary>Eine offene Verzerrung des Bildes ins Rezept uebernehmen.</summary>
        Private Sub ApplyImageWarp(kind As String)
            Select Case kind
                Case "Gitter" : ApplyWarpGrid()
                Case "Linien" : ApplyLineWarp()
                Case "Verformen" : ApplyEnvelopeWarp()
                Case "Liquify" : ApplyLiquifyWarp()
            End Select
        End Sub

        ''' <summary>Eine offene Verzerrung zurueck auf gerade.</summary>
        Private Sub ResetImageWarpKind(kind As String)
            Select Case kind
                Case "Gitter" : ResetWarpGrid()
                Case "Linien" : ResetLines()
                Case "Verformen" : ResetEnvelope()
                Case "Liquify" : ResetLiquify()
            End Select
        End Sub

    End Class

End Namespace
