Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports FerrumPix.Services
Imports ReactiveUI

' Die automatische Bildverbesserung und der Eintrag "Automatisch" der Weissabgleich-Liste an markierten
' Objekten. Der Weg ins Rezept ist derselbe wie beim Einfuegen von Anpassungen (ApplyLookToMarkedObjects).
Namespace ViewModels

    Partial Public Class EditorViewModel

        ''' <summary>"Auto" an den markierten Objekten: jedes Bildobjekt an seinem eigenen Inhalt gemessen,
        ''' gesetzt werden nur die neun Regler der Automatik, die uebrigen Anpassungen bleiben.</summary>
        Private Sub ApplyAutoToMarkedObjects(objectIds As List(Of String))
            Dim measured = MeasureMarkedObjects(objectIds)
            If measured.Count = 0 Then
                StatusText = LocalizationService.T("Das Bild konnte nicht analysiert werden")
                Return
            End If
            PushUndo(LocalizationService.T("Automatisch angepasst"))
            WriteMeasuredToObjects(measured,
                Sub(values, item)
                    Dim before = AutoAdjustValuesOf(values)
                    ImageProcessor.WriteAutoAdjustResult(values, measured(item.Id))
                    NoteAutoAdjust(item.Id, before, AutoAdjustValuesOf(values))
                End Sub)
            Me.RaisePropertyChanged(NameOf(IsAutoAdjustApplied))
            ShowAutoAdjustNotice(measured.Values.All(Function(r) r.IsNeutral()))
        End Sub

        ''' <summary>"Automatisch" in der Weissabgleich-Liste an den markierten Objekten: dieselbe Messung,
        ''' gesetzt wird nur der Weissabgleich.</summary>
        ''' <param name="previousName">Was die Liste vor der Wahl nannte, fuer den Verlaufsschritt.</param>
        Private Sub ApplyAutoWhiteBalanceToMarkedObjects(previousName As String)
            Dim measured = MeasureMarkedObjects(LookTargetObjectIds())
            _whiteBalance = previousName
            If measured.Count = 0 Then
                Me.RaisePropertyChanged(NameOf(WhiteBalance))
                StatusText = LocalizationService.T("Das Bild konnte nicht analysiert werden")
                Return
            End If
            PushUndo(CombineHistoryLabel("Weißabgleich", "Automatisch"))
            WriteMeasuredToObjects(measured, Sub(values, item) ImageProcessor.WriteAutoWhiteBalance(values, measured(item.Id)))
            _autoWhiteBalancePath = _currentImagePath
            _autoWhiteBalanceValues = CurrentWhiteBalanceValues()
            _whiteBalance = "Automatisch"
            _whiteBalance = WhiteBalanceNameForValues()
            Me.RaisePropertyChanged(NameOf(WhiteBalance))
            If measured.Values.All(Function(r) r.Temperature = 0 AndAlso r.Tint = 0) Then ShowAutoAdjustNotice(neutral:=True)
        End Sub

        ''' <summary>Die Messung je Objekt; was nicht messbar ist (ganz durchsichtig, ausserhalb des Bildes,
        ''' Datei fehlt), steht nicht darin. Text, Formen und Striche haben keinen Bildinhalt und bekommen die
        ''' Messung des Bildes.</summary>
        Private Function MeasureMarkedObjects(objectIds As List(Of String)) As Dictionary(Of String, ImageProcessor.AutoAdjustResult)
            Dim measured As New Dictionary(Of String, ImageProcessor.AutoAdjustResult)(StringComparer.Ordinal)
            Dim ofImage As New Dictionary(Of Integer, ImageProcessor.AutoAdjustResult)()
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return measured
            ' Im Massstab der Vorschau, wie die Messung des Bildes.
            Dim scale = Math.Min(1.0, AutoMeasureEdge(size.Width, size.Height) / CDbl(Math.Max(size.Width, size.Height)))
            Dim width = Math.Max(1, CInt(Math.Round(size.Width * scale)))
            Dim height = Math.Max(1, CInt(Math.Round(size.Height * scale)))
            For Each id In objectIds
                ' Eine eigene Abschrift je Messung: sie aendert das Objekt darin.
                Dim context = GetCurrentAdjustments(forPreview:=True, includeEditorOverlayAnnotations:=True)
                Dim item = context.Annotations.FirstOrDefault(Function(a) a IsNot Nothing AndAlso a.Id = id)
                If item Is Nothing Then Continue For
                Dim result As ImageProcessor.AutoAdjustResult = Nothing
                If ImageProcessor.IsImageContentKind(If(item.Kind, "").Trim().ToLowerInvariant(), item) Then
                    result = ImageProcessor.AnalyzeObjectAdjustments(item, context, width, height)
                Else
                    ' Mit der Fassung, in der das Objekt die Belichtung danach rechnet.
                    Dim version = ImageProcessor.AutoExposureShapeVersionFor(item.Adjustments)
                    If Not ofImage.TryGetValue(version, result) Then
                        result = MeasureAutoAdjustments(GetPreviewSource(), GetCurrentAdjustments(), _currentImagePath, version)
                        ofImage(version) = result
                    End If
                End If
                If result IsNot Nothing AndAlso result.HasMeasurement Then measured(id) = result
            Next
            Return measured
        End Function

        ''' <summary>Setzt Werte in die Anpassungen der gemessenen Objekte. Der Aufrufer hat den
        ''' Verlaufsschritt angelegt. Der Weissabgleich rechnet mit dem Weisspunkt des Bildes, wie bei
        ''' <see cref="ApplyLookToObjects"/>.</summary>
        Private Sub WriteMeasuredToObjects(measured As Dictionary(Of String, ImageProcessor.AutoAdjustResult),
                                           write As Action(Of ImageAdjustments, ImageAnnotation))
            DropAdjustmentPresetHover()
            HideMaskOverlayAfterChange()
            Dim recipe = GetCurrentAdjustments()
            For Each item In recipe.Annotations.Where(Function(a) a IsNot Nothing AndAlso measured.ContainsKey(a.Id))
                Dim values As New ImageAdjustments()
                values.CopyPixelAdjustmentsFrom(item.Adjustments)
                values.CopyCaptureWhiteBalanceFrom(recipe)
                write(values, item)
                values = values.ExtractPixelAdjustments()
                item.Adjustments = WithForeignFieldsOf(If(values.HasPixelAdjustments(), values, Nothing), item.Adjustments)
            Next
            ApplyAdjustmentsKeepingSelection(recipe, _selectedAnnotationIndex)
            _hasChanges = True
            Me.RaisePropertyChanged(NameOf(HasUnsavedChanges))
            RebuildLayerRows()
            RaiseResetButtonStateChanged()
            SchedulePreviewUpdate()
        End Sub

        ''' <summary>Dieselben Werte wie <see cref="CurrentAutoAdjustValues"/>, aus einem Rezept.</summary>
        Private Shared Function AutoAdjustValuesOf(adj As ImageAdjustments) As Double()
            Return New Double() {adj.Exposure, adj.Contrast, adj.Highlights, adj.ShadowsLevel, adj.Whites, adj.Blacks,
                                 adj.Vibrance, adj.Temperature, adj.Tint,
                                 adj.WhiteBalanceKelvin, adj.WhiteBalanceKelvinTint}
        End Function

        ''' <summary>Was die Automatik ergab, in der Statuszeile. Als Hinweis, der einige Sekunden steht: die
        ''' Vorschau danach ueberschriebe ihn sonst sofort.</summary>
        Private Sub ShowAutoAdjustNotice(neutral As Boolean)
            ShowStandingNotice(If(neutral,
                                  LocalizationService.T("Das Bild steht bereits gut - nichts zu verbessern"),
                                  LocalizationService.T("Automatisch verbessert")))
        End Sub

    End Class

End Namespace
