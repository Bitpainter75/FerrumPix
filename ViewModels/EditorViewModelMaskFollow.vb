Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp
Imports FerrumPix.Services

Namespace ViewModels
    ' DIE MASKE FOLGT IHREM TRÄGER
    '
    ' Masken liegen im Quellraum des Bildes. Ändert sich die Lage von Objekten, müssen drei Arten
    ' mit: die Ebenenmaske eines Objekts, die Maske einer mitmarkierten Korrekturebene und die Maske
    ' einer Gruppe, deren Objekte alle mitgehen. Alle drei nehmen denselben Weg: jede Lageänderung
    ' ist eine Abbildung im Quellraum, und die Maske geht durch genau diese Abbildung.
    '
    ' Die Abbildung kommt nicht aus den umschließenden Rahmen vorher und nachher. Der Rahmen
    ' gedrehter Mitglieder ändert beim Drehen seine Maße, und bei einem gedrehten, gespiegelten,
    ' begradigten oder zugeschnittenen Bild liegt er in der Anzeige anders als im Quellraum.
    '
    ' Während eines Mauszugs wandern keine Daten. Der Renderer bildet die Deckung live ab
    ' (ImageAnnotation.MaskAnchor, AnnotationGroup.MaskFollow), und beim Loslassen geht die Maske in
    ' EINEM Schritt mit: einmal neu rastern statt bei jeder Mausbewegung.
    Partial Public Class EditorViewModel

        ''' <summary>Was bei einer Lageänderung mitgehen muss, festgehalten VOR der Änderung.</summary>
        Private NotInheritable Class MaskFollowState
            ''' <summary>Objekte mit eigener Maske. Sie folgt der Lage IHRES Objekts.</summary>
            Public ReadOnly ObjectMasks As New List(Of (Target As ImageAnnotation, Mask As ImageMask, Start As AnnotationPlacement))()
            ''' <summary>Masken von Korrekturebenen und Gruppen. Sie folgen der gemeinsamen Bewegung.</summary>
            Public ReadOnly SharedMasks As New List(Of ImageMask)()
            Public ReadOnly Groups As New List(Of AnnotationGroup)()
            ''' <summary>Die Bewegung der Mehrfachauswahl im Quellraum, je Schritt aufgesammelt. In
            ''' doppelter Genauigkeit, weil ein Zug aus hunderten Schritten besteht.</summary>
            Public Total As Avalonia.Matrix = Avalonia.Matrix.Identity
            ''' <summary>Bei nur EINEM markierten Objekt gibt es keine gesammelte Bewegung, seine
            ''' Lage ist die Bewegung.</summary>
            Public SingleObject As ImageAnnotation
            Public SingleStart As AnnotationPlacement

            Public Function SharedMatrix() As SKMatrix
                If SingleObject IsNot Nothing Then Return ImageProcessor.PlacementChangeMatrix(SingleStart, SingleObject)
                Return New SKMatrix(CSng(Total.M11), CSng(Total.M21), CSng(Total.M31),
                                    CSng(Total.M12), CSng(Total.M22), CSng(Total.M32), 0, 0, 1)
            End Function
        End Class

        ' Nur während eines Mauszugs gesetzt.
        Private _dragMaskFollow As MaskFollowState

        ''' <summary>Die Masken der markierten Korrekturebenen, jede genau einmal. Eine GETEILTE Maske
        ''' bleibt aussen vor - sonst zöge eine Transformation die Korrektur einer nicht markierten
        ''' Ebene mit.</summary>
        Private Function MasksOfSelectedCorrections() As List(Of ImageMask)
            Dim layers = SelectedAdjustmentLayers
            Dim result As New List(Of ImageMask)()
            If layers.Count = 0 Then Return result
            Dim erledigt As New HashSet(Of String)(StringComparer.Ordinal)
            For Each layer In layers
                If layer Is Nothing OrElse String.IsNullOrWhiteSpace(layer.MaskId) Then Continue For
                ' Gesperrte Korrektur: ihre Maske bleibt liegen.
                If layer.IsLocked OrElse IsAdjustmentLayerGroupLocked(layer) Then Continue For
                If Not erledigt.Add(layer.MaskId) Then Continue For
                Dim fremdGenutzt = _maskedAdjustmentLayers.Any(Function(l) l IsNot Nothing AndAlso
                                                                l.MaskId = layer.MaskId AndAlso
                                                                Not layers.Contains(l))
                If fremdGenutzt Then Continue For
                Dim mask = _imageMasks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso m.Id = layer.MaskId)
                If mask IsNot Nothing Then result.Add(mask)
            Next
            Return result
        End Function

        ''' <summary>Die Ebenenmaske eines Objekts, sofern sie AUSSCHLIESSLICH ihm gehoert. Eine
        ''' geteilte Maske bleibt liegen - dieselbe Regel wie bei den Korrekturebenen und aus
        ''' demselben Grund: sonst zoege das Verschieben die Maske eines fremden Nutzers mit.</summary>
        Private Function ExclusiveMaskOfObject(a As ImageAnnotation) As ImageMask
            If a Is Nothing OrElse String.IsNullOrWhiteSpace(a.MaskId) Then Return Nothing
            If _maskedAdjustmentLayers.Any(Function(l) l IsNot Nothing AndAlso l.MaskId = a.MaskId) Then Return Nothing
            If _annotations.Any(Function(o) o IsNot Nothing AndAlso Not Object.ReferenceEquals(o, a) AndAlso
                                    String.Equals(o.MaskId, a.MaskId, StringComparison.Ordinal)) Then Return Nothing
            If _annotationGroups.Any(Function(g) g IsNot Nothing AndAlso
                                         String.Equals(g.MaskId, a.MaskId, StringComparison.Ordinal)) Then Return Nothing
            Return _imageMasks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso m.Id = a.MaskId)
        End Function

        ''' <summary>Die Gruppen, die mit <paramref name="moving"/> als Ganzes wandern und eine eigene
        ''' Maske tragen: alle Objekte der Gruppe samt Untergruppen sind dabei und frei. Bewegt sich nur
        ''' ein Teil der Gruppe, auch weil die übrigen gesperrt sind, bleibt ihre Maske liegen: sie gilt
        ''' auch für die, die stehen bleiben. Eine gesperrte Gruppe und eine mit anderen geteilte Maske
        ''' bleiben ebenfalls liegen.</summary>
        Private Function MaskedGroupsMovingWith(moving As ICollection(Of ImageAnnotation)) As List(Of AnnotationGroup)
            Dim result As New List(Of AnnotationGroup)()
            If moving Is Nothing OrElse moving.Count = 0 Then Return result
            For Each grp In _annotationGroups
                If grp Is Nothing OrElse String.IsNullOrEmpty(grp.MaskId) OrElse grp.IsLocked Then Continue For
                Dim maskId = grp.MaskId
                Dim groupId = grp.Id
                If _maskedAdjustmentLayers.Any(Function(l) l IsNot Nothing AndAlso l.MaskId = maskId) OrElse
                   _annotations.Any(Function(a) a IsNot Nothing AndAlso String.Equals(a.MaskId, maskId, StringComparison.Ordinal)) OrElse
                   _annotationGroups.Any(Function(g) g IsNot Nothing AndAlso g.Id <> groupId AndAlso
                                             String.Equals(g.MaskId, maskId, StringComparison.Ordinal)) Then Continue For
                Dim members = _annotations.Where(Function(a) a IsNot Nothing AndAlso Not String.IsNullOrEmpty(a.GroupId) AndAlso
                                                     AnnotationGroupChain(a.GroupId).Any(Function(g) g.Id = groupId)).ToList()
                If members.Count > 0 AndAlso
                   members.All(Function(a) moving.Contains(a) AndAlso ParticipatesInGroupTransform(a)) Then result.Add(grp)
            Next
            Return result
        End Function

        ''' <summary>Hält fest, welche Masken der Auswahl folgen. Nothing, wenn es keine gibt; dann
        ''' kostet die Lageänderung nichts extra.</summary>
        Private Function CaptureMaskFollow() As MaskFollowState
            Dim selected = SelectedAnnotations
            Dim state As New MaskFollowState()
            For Each a In selected
                If Not ParticipatesInGroupTransform(a) Then Continue For
                Dim mask = ExclusiveMaskOfObject(a)
                If mask IsNot Nothing Then state.ObjectMasks.Add((a, mask, AnnotationPlacement.FromAnnotation(a)))
            Next
            state.SharedMasks.AddRange(MasksOfSelectedCorrections())
            For Each grp In MaskedGroupsMovingWith(selected.ToHashSet())
                Dim maskId = grp.MaskId
                Dim mask = _imageMasks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso m.Id = maskId)
                If mask Is Nothing Then Continue For
                state.Groups.Add(grp)
                state.SharedMasks.Add(mask)
            Next
            If state.ObjectMasks.Count = 0 AndAlso state.SharedMasks.Count = 0 Then Return Nothing
            If selected.Count = 1 Then
                state.SingleObject = selected(0)
                state.SingleStart = AnnotationPlacement.FromAnnotation(selected(0))
            End If
            Return state
        End Function

        ''' <summary>Der Stand für eine Lageänderung der Mehrfachauswahl: im Zug der seit dem Anfassen
        ''' gemerkte, sonst ein frischer.</summary>
        Private Function BeginSelectionMaskFollow() As MaskFollowState
            Return If(_annotationPlacementEditActive, _dragMaskFollow, CaptureMaskFollow())
        End Function

        ''' <summary>Nimmt einen Schritt der Mehrfachauswahl auf. <paramref name="displayMotion"/> ist
        ''' die Bewegung in Anzeigepixeln. Außerhalb eines Zuges gehen die Masken sofort mit.</summary>
        Private Sub AddSelectionMaskMotion(state As MaskFollowState, displayMotion As Avalonia.Matrix)
            If state Is Nothing Then Return
            state.Total = state.Total * DisplayMotionToSource(displayMotion)
            If _annotationPlacementEditActive Then
                UpdateLiveGroupMasks()
            Else
                ApplyMaskFollow(state)
            End If
        End Sub

        ''' <summary>Dieselbe Bewegung im Quellraum, über die Abbildung, die auch die Objekte
        ''' nehmen.</summary>
        Private Function DisplayMotionToSource(displayMotion As Avalonia.Matrix) As Avalonia.Matrix
            Dim displaySize = GetAnnotationDisplayPixelSize()
            Dim baseWidth = GetBaseWidth(), baseHeight = GetBaseHeight()
            If displaySize.Width <= 0 OrElse displaySize.Height <= 0 OrElse baseWidth <= 0 OrElse baseHeight <= 0 Then Return displayMotion
            Dim geometry = BuildAppliedGeometryAdjustments()
            geometry.SourceWidthPixels = baseWidth
            geometry.SourceHeightPixels = baseHeight
            Dim mapping As AnnotationMapping = Nothing
            Dim toDisplay As Avalonia.Matrix
            If ImageProcessor.TryAnnotationOutputMapping(geometry, displaySize.Width, displaySize.Height, mapping) Then
                toDisplay = New Avalonia.Matrix(mapping.M11, mapping.M21, mapping.M12, mapping.M22, mapping.TX, mapping.TY)
            Else
                toDisplay = Avalonia.Matrix.CreateScale(displaySize.Width / CDbl(baseWidth), displaySize.Height / CDbl(baseHeight))
            End If
            Return toDisplay * displayMotion * toDisplay.Invert()
        End Function

        ''' <summary>Während des Zuges folgt die Maske der Gruppe nur in der Darstellung.</summary>
        Private Sub UpdateLiveGroupMasks()
            If _dragMaskFollow Is Nothing OrElse _dragMaskFollow.Groups.Count = 0 Then Return
            Dim matrix = _dragMaskFollow.SharedMatrix()
            For Each grp In _dragMaskFollow.Groups
                grp.MaskFollow = matrix
            Next
        End Sub

        ''' <summary>Führt die Maskendaten der erreichten Lage nach.</summary>
        Private Sub ApplyMaskFollow(state As MaskFollowState)
            If state Is Nothing Then Return
            For Each entry In state.ObjectMasks
                If Not entry.Start.Matches(entry.Target) Then
                    ImageProcessor.TransformMaskByMatrix(entry.Mask, ImageProcessor.PlacementChangeMatrix(entry.Start, entry.Target))
                End If
            Next
            If state.SharedMasks.Count = 0 Then Return
            Dim matrix = state.SharedMatrix()
            For Each mask In state.SharedMasks
                ImageProcessor.TransformMaskByMatrix(mask, matrix)
            Next
        End Sub

        ''' <summary>Merkt sich beim Anfassen, was mitgehen muss, und lässt die Objektmasken von hier
        ''' an live folgen.</summary>
        Private Sub BeginDragMaskFollow()
            LogMaskFollowState("dragStart")
            _dragMaskFollow = CaptureMaskFollow()
            If _dragMaskFollow Is Nothing Then Return
            For Each entry In _dragMaskFollow.ObjectMasks
                entry.Target.MaskAnchor = entry.Start.Clone()
            Next
        End Sub

        ''' <summary>Zug zu Ende: die Daten gehen mit, und die Bezugslage muss im selben Schritt weg,
        ''' sonst bildete der Renderer die schon nachgeführte Maske ein zweites Mal ab.</summary>
        Private Sub FinishDragMaskFollow()
            Dim state = _dragMaskFollow
            DropDragMaskFollow()
            If state Is Nothing Then Return
            ApplyMaskFollow(state)
            LogMaskFollowState("dragEnde")
        End Sub

        ''' <summary>Vergisst den Zug, ohne die Masken nachzuführen.</summary>
        Private Sub DropDragMaskFollow()
            _dragMaskFollow = Nothing
            For Each a In _annotations
                If a IsNot Nothing Then a.MaskAnchor = Nothing
            Next
            For Each grp In _annotationGroups
                If grp IsNot Nothing Then grp.MaskFollow = Nothing
            Next
        End Sub

        ''' <summary>Nimmt die Masken EINES Objekts bei einer Änderung über Panel oder Tasten mit: seine
        ''' Ebenenmaske und die Maske der Gruppe, wenn es deren einziges Objekt ist.
        '''
        ''' Bei TEXT bleibt die GRÖSSE außen vor: seine Box folgt laufend dem gemessenen Textkasten,
        ''' und jeder Tastendruck skalierte sonst die Maske mit; der bewusste Zug am Rahmen läuft
        ''' über den Mauszug. Verankerte Wasserzeichen bleiben ganz außen vor: ihre Felder tragen
        ''' den ABSTAND zum Anker, keine Lage.</summary>
        Private Sub FollowObjectWithMasks(a As ImageAnnotation, start As AnnotationPlacement)
            If Not String.IsNullOrEmpty(a.Anchor) Then Return
            If _annotationPlacementEditActive Then
                UpdateLiveGroupMasks()
                Return
            End If
            If IsTextualAnnotationKind(NormalizeAnnotationKind(a.Kind)) Then
                start.WidthPixels = a.WidthPixels
                start.HeightPixels = a.HeightPixels
            End If
            ' Unter diesen Schwellen ist es Rundung beim Umrechnen der Panelwerte, keine Bewegung.
            If Math.Abs(start.XPixels - a.XPixels) < 0.01F AndAlso Math.Abs(start.YPixels - a.YPixels) < 0.01F AndAlso
               Math.Abs(start.WidthPixels - a.WidthPixels) < 0.0001F * Math.Max(1.0F, start.WidthPixels) AndAlso
               Math.Abs(start.HeightPixels - a.HeightPixels) < 0.0001F * Math.Max(1.0F, start.HeightPixels) AndAlso
               Math.Abs(start.RotationDegrees - a.RotationDegrees) < 0.0001F AndAlso
               start.FlipHorizontal = a.FlipHorizontal AndAlso start.FlipVertical = a.FlipVertical Then Return
            Dim masks As New List(Of ImageMask)()
            Dim own = ExclusiveMaskOfObject(a)
            If own IsNot Nothing Then masks.Add(own)
            If SelectedAnnotations.Count <= 1 Then
                For Each grp In MaskedGroupsMovingWith(New HashSet(Of ImageAnnotation) From {a})
                    Dim maskId = grp.MaskId
                    Dim mask = _imageMasks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso m.Id = maskId)
                    If mask IsNot Nothing Then masks.Add(mask)
                Next
            End If
            If masks.Count = 0 Then Return
            Dim matrix = ImageProcessor.PlacementChangeMatrix(start, a)
            For Each mask In masks
                ImageProcessor.TransformMaskByMatrix(mask, matrix)
            Next
        End Sub

        ''' <summary>Der Zustand einer Maske in einer Zeile - fuer die Fehlersuche am Log des
        ''' Nutzers. Raster und Verlaufspunkte stehen nebeneinander, weil die beiden auf
        ''' verschiedenen Wegen mitwandern.</summary>
        Private Shared Function DescribeMask(m As ImageMask) As String
            If m Is Nothing Then Return "(keine)"
            Dim c = m.GetComponents()
            Dim parts = String.Join(" | ", c.Select(Function(k, i) _
                $"[{i}] {If(String.IsNullOrEmpty(k.Kind), "gemalt", k.Kind)} " &
                $"raster={If(k.HasPixelData, "ja", "-")} " &
                $"rect={k.Left},{k.Top},{k.Right},{k.Bottom} " &
                $"verlauf={k.GradientStartXPercent:F2}/{k.GradientStartYPercent:F2}->{k.GradientEndXPercent:F2}/{k.GradientEndYPercent:F2}{If(k.GradientTwoSided, " beidseitig", "")}"))
            Return $"Maske {m.Id.Substring(0, Math.Min(8, m.Id.Length))} {c.Count} Bestandteil(e): {parts}"
        End Function

        ''' <summary>Was im Moment ueber die Maskennachfuehrung entscheidet: markiertes Objekt,
        ''' seine Maskenkennung, ob die Maske ihm ALLEIN gehoert und ob sie damit ueberhaupt in die
        ''' Nachfuehrung kommt. Genau diese Kette entscheidet, ob eine Maske beim Verschieben
        ''' mitwandert.</summary>
        Private Sub LogMaskFollowState(anlass As String)
            Dim selected = SelectedAnnotations
            If selected.Count = 0 Then
                DiagnosticLogService.LogAlways("Editor.MaskFollow", $"{anlass}: nichts markiert")
                Return
            End If
            Dim lines As New List(Of String)()
            For Each a In selected
                If a Is Nothing Then Continue For
                Dim maskId = If(a.MaskId, "")
                If maskId = "" Then
                    lines.Add($"{a.Kind}: ohne Ebenenmaske")
                    Continue For
                End If
                Dim exclusive = ExclusiveMaskOfObject(a)
                ' NICHT "shared" nennen: das ist in VB ein Schluesselwort.
                Dim sharedNote = If(exclusive Is Nothing, " GETEILT-oder-fehlend", "")
                lines.Add($"{a.Kind} maskId={maskId.Substring(0, Math.Min(8, maskId.Length))}{sharedNote} gesperrt={IsAnnotationGeometryLocked(a)} " &
                          If(exclusive Is Nothing, "", DescribeMask(exclusive)))
            Next
            DiagnosticLogService.LogAlways("Editor.MaskFollow",
                $"{anlass}: {selected.Count} markiert, mitwandernde Masken={If(_dragMaskFollow Is Nothing, 0, _dragMaskFollow.ObjectMasks.Count + _dragMaskFollow.SharedMasks.Count)} :: " & String.Join(" ;; ", lines))
        End Sub
    End Class
End Namespace
