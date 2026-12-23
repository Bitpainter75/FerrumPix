Imports System
Imports System.Collections.Generic
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Media
Imports Avalonia.Media.Imaging
Imports FerrumPix.Controls
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>Die Buehne der Ansichten zum Zusammenfuegen (MergeView, PanoramaView): wo das Bild nach Zoom
    ''' und Verschieben liegt, welche Bildstelle unter dem Zeiger steht, die Zoom-Gruppe und der Rahmen des
    ''' Zuschnitts. Der Zustand liegt im Modell (<see cref="MergeStageViewModel"/>), in Anteilen des Bildes;
    ''' hier steht nur die Umrechnung auf die Flaeche.</summary>
    Friend NotInheritable Class MergeStageGeometry

        Private Sub New()
        End Sub

        ''' <summary>Das eingepasste Bild einer Flaeche: Groesse und linke obere Ecke in der Flaeche, bei
        ''' Zoom 1. Nothing ohne Bild oder Flaeche.</summary>
        Public Shared Function FittedRect(viewport As Control, bitmap As Bitmap) As Rect?
            If viewport Is Nothing OrElse bitmap Is Nothing Then Return Nothing
            Dim pw = viewport.Bounds.Width, ph = viewport.Bounds.Height
            Dim bw = CDbl(bitmap.PixelSize.Width), bh = CDbl(bitmap.PixelSize.Height)
            If pw <= 0 OrElse ph <= 0 OrElse bw <= 0 OrElse bh <= 0 Then Return Nothing
            Dim scale = Math.Min(pw / bw, ph / bh)
            Dim dw = bw * scale, dh = bh * scale
            Return New Rect((pw - dw) / 2, (ph - dh) / 2, dw, dh)
        End Function

        ''' <summary>Das Bild einer Flaeche, wie es nach Zoom und Verschieben auf dem Bildschirm liegt.</summary>
        Public Shared Function DisplayedRect(viewport As Control, bitmap As Bitmap, model As MergeStageViewModel) As Rect?
            Dim fitted = FittedRect(viewport, bitmap)
            If Not fitted.HasValue OrElse model Is Nothing Then Return Nothing
            Dim r = fitted.Value
            Dim z = model.ZoomFactor
            Dim cx = viewport.Bounds.Width / 2, cy = viewport.Bounds.Height / 2
            Dim tx = -z * (model.ViewCenterX - 0.5) * r.Width
            Dim ty = -z * (model.ViewCenterY - 0.5) * r.Height
            Return New Rect(cx + z * (r.Left - cx) + tx, cy + z * (r.Top - cy) + ty, z * r.Width, z * r.Height)
        End Function

        ''' <summary>Die Bildstelle unter einem Punkt der Flaeche, in Anteilen 0 bis 1; Nothing ohne Bild.</summary>
        Public Shared Function ImagePointAt(viewport As Control, bitmap As Bitmap, model As MergeStageViewModel, position As Point) As Point?
            Dim fitted = FittedRect(viewport, bitmap)
            If Not fitted.HasValue OrElse model Is Nothing Then Return Nothing
            Dim r = fitted.Value
            Dim z = model.ZoomFactor
            Dim pw = viewport.Bounds.Width, ph = viewport.Bounds.Height
            Dim x = model.ViewCenterX + (position.X - pw / 2) / (z * r.Width)
            Dim y = model.ViewCenterY + (position.Y - ph / 2) / (z * r.Height)
            Return New Point(x, y)
        End Function

        ''' <summary>Setzt Verschiebung und Vergroesserung der Flaeche aus dem Modell (die Bildstelle ViewCenterX,
        ''' ViewCenterY liegt in ihrer Mitte) und meldet dem Modell, welche Vergroesserung 100 % ist.</summary>
        Public Shared Sub ApplyTransform(viewport As Control, canvas As Control, bitmap As Bitmap, model As MergeStageViewModel)
            Dim fitted = FittedRect(viewport, bitmap)
            Dim z = model.ZoomFactor
            Dim tx = 0.0, ty = 0.0
            If fitted.HasValue Then
                tx = -z * (model.ViewCenterX - 0.5) * fitted.Value.Width
                ty = -z * (model.ViewCenterY - 0.5) * fitted.Value.Height
            End If
            canvas.RenderTransformOrigin = RelativePoint.Center
            canvas.RenderTransform = New MatrixTransform(Matrix.CreateScale(z, z) * Matrix.CreateTranslation(tx, ty))
            ' 100 % heisst ein Punkt der Vorschau je Punkt des Bildschirms, wie im Editor.
            If fitted.HasValue AndAlso fitted.Value.Width > 0 Then model.ActualZoomFactor = bitmap.PixelSize.Width / fitted.Value.Width
        End Sub

        ''' <summary>Der Zoom in Prozent der Vorschau (100 = ein Punkt je Punkt).</summary>
        Public Shared Function ZoomPercent(model As MergeStageViewModel) As Double
            If model Is Nothing OrElse model.ActualZoomFactor <= 0 Then Return 100.0
            Return model.ZoomFactor / model.ActualZoomFactor * 100.0
        End Function

        Public Shared Sub SetZoomPercent(model As MergeStageViewModel, percent As Double)
            If model Is Nothing Then Return
            model.SetView(percent / 100.0 * model.ActualZoomFactor, model.ViewCenterX, model.ViewCenterY)
        End Sub

        ''' <summary>Ein Schritt der Knoepfe Plus (1) und Minus (-1) der Zoom-Gruppe.</summary>
        Public Shared Sub StepZoom(model As MergeStageViewModel, direction As Integer)
            SetZoomPercent(model, StageZoomBar.SliderToZoom(StageZoomBar.ZoomToSlider(ZoomPercent(model)) + direction * StageZoomBar.ButtonStep))
        End Sub

        ''' <summary>Ein Schritt des Mausrads am Zeiger. False ohne Bild.</summary>
        Public Shared Function ZoomWithWheel(viewport As Control, bitmap As Bitmap, model As MergeStageViewModel, position As Point, deltaY As Double) As Boolean
            Dim fitted = FittedRect(viewport, bitmap)
            Dim imagePoint = ImagePointAt(viewport, bitmap, model, position)
            If Not fitted.HasValue OrElse Not imagePoint.HasValue Then Return False
            ' Delta kann unter X riesig sein (OBERFLAECHE_UND_AVALONIA.md, Mausrad): nur die Richtung zaehlt.
            ' Ein Schritt des Rads wie im Editor (StageZoomBar.WheelStep Reglerpunkte).
            Dim current = ZoomPercent(model)
            Dim factor = StageZoomBar.SliderToZoom(StageZoomBar.ZoomToSlider(current) + If(deltaY > 0, StageZoomBar.WheelStep, -StageZoomBar.WheelStep)) / current
            Dim offsetX = (position.X - viewport.Bounds.Width / 2) / fitted.Value.Width
            Dim offsetY = (position.Y - viewport.Bounds.Height / 2) / fitted.Value.Height
            model.ZoomAt(factor, imagePoint.Value.X, imagePoint.Value.Y, offsetX, offsetY)
            Return True
        End Function

        ''' <summary>Doppelklick: vom Einpassen auf 100 % der Vorschau und zurueck, an der Stelle unter dem
        ''' Zeiger.</summary>
        Public Shared Sub ToggleActualSize(viewport As Control, bitmap As Bitmap, model As MergeStageViewModel, position As Point)
            If model.ZoomFactor > 1.0 Then
                model.ResetView()
                Return
            End If
            Dim imagePoint = ImagePointAt(viewport, bitmap, model, position)
            If imagePoint.HasValue Then model.SetView(model.ActualZoomFactor, imagePoint.Value.X, imagePoint.Value.Y)
        End Sub

        ''' <summary>Ein Rahmen in Anteilen des Bildes auf dem Bildschirm; Nothing ohne Rahmen oder Bild.</summary>
        Public Shared Function ToScreen(share As Rect?, image As Rect?) As Rect?
            If Not share.HasValue OrElse Not image.HasValue OrElse image.Value.Width <= 0 OrElse image.Value.Height <= 0 Then Return Nothing
            Dim r = image.Value, f = share.Value
            Return New Rect(r.Left + f.X * r.Width, r.Top + f.Y * r.Height, f.Width * r.Width, f.Height * r.Height)
        End Function

        ''' <summary>Umkehrung von <see cref="ToScreen"/>.</summary>
        Public Shared Function ToShare(screen As Rect, image As Rect) As Rect
            Return New Rect((screen.Left - image.Left) / image.Width, (screen.Top - image.Top) / image.Height,
                            screen.Width / image.Width, screen.Height / image.Height)
        End Function

        ''' <summary>Legt den Rahmen des Zuschnitts und die vier abgedunkelten Flaechen darum ueber das Bild.
        ''' Ausserhalb des Werkzeugs bleibt nur das Abdunkeln: Linien und Drittelraster stoeren beim
        ''' Beurteilen.</summary>
        Public Shared Sub PlaceCrop(frame As CropFrame, shades As IReadOnlyList(Of Border), crop As Rect?, image As Rect?, isToolActive As Boolean, badge As String)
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
            frame.ShowsHandles = isToolActive
            frame.BadgeText = If(isToolActive, badge, "")
            frame.IsVisible = isToolActive
            Dim rectangles = CropFrameDrag.ShadeRects(image.Value, c)
            For index = 0 To shades.Count - 1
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

        ''' <summary>Der Rahmen (Anteile des Bildes) nach einem Zug um <paramref name="offset"/>. SHIFT oder STRG
        ''' halten das Seitenverhaeltnis; ein Griff laesst mindestens einen Bildpunkt stehen, wie im Editor.</summary>
        Public Shared Function DraggedFrame(mode As CropDragMode, initial As Rect, offset As Point, image As Rect,
                                            pixelWidth As Integer, pixelHeight As Integer, modifiers As Avalonia.Input.KeyModifiers) As Rect
            Dim keep = modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) OrElse modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)
            Dim onePixel = CropFrameDrag.OnePixelOnScreen(image, pixelWidth, pixelHeight)
            Return ToShare(CropFrameDrag.DragRect(mode, initial, offset.X, offset.Y, image, onePixel, keep), image)
        End Function

    End Class

End Namespace
