Imports System
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ''' <summary>Die EINE Stelle, an der die Maskenwerkzeuge des Editors auf das Maskenraster der
    ''' Arbeitsflaeche treffen (Plan ZUSAMMENFUEGEN.md, Stufe V4, Entscheidung 2026-12-21: binden statt
    ''' nachbauen). Gerechnet wird ausschliesslich mit den Bausteinen des Editors:
    ''' <list type="bullet">
    ''' <item>Verlauf und Radialverlauf: eine <see cref="ImageMask"/> mit Art und Verlaufsfeldern wie im
    ''' Editor, gerastert ueber <c>ImageProcessor.BuildCombinedMaskRaster</c>.</item>
    ''' <item>Lasso und Rechteck: <c>ImageProcessor.BuildPolygonMask</c>.</item>
    ''' <item>Bereich nach Helligkeit und nach Farbe: <c>BuildLuminanceRangeMask</c>,
    ''' <c>BuildColorRangeMask</c> am gezeigten Bild.</item>
    ''' <item>Motiv und Hintergrund: <see cref="SalientSubjectService.SubjectMask"/>.</item>
    ''' <item>Tiefe: <see cref="DepthMapService.Compute"/> und <see cref="DepthMapService.MaskFromDepth"/>.</item>
    ''' <item>Verrechnen (hinzufuegen, abziehen, schneiden): <c>ImageProcessor.CombineMaskInto</c>.</item>
    ''' </list>
    ''' Hier steht nur die Umsetzung: Anteile des Bildes in Punkte des Rasters, Alpha8 in die Werte 0
    ''' bis 1 und zurueck, Groesse angleichen. Die Gesten (Ziehen, Klicken) erfasst die Ansicht.</summary>
    Public NotInheritable Class MergeMaskSources

        Private Sub New()
        End Sub

        ''' <summary>Die weiche Kante eines Verlaufs ab Werk, wie im Editor (MaskComponent).</summary>
        Public Const DefaultGradientFeatherPercent As Double = 50.0

        ''' <summary>Linearer Verlauf von Anfang zu Ende (Anteile 0 bis 1), gerastert wie im Editor.</summary>
        Public Shared Function Linear(startX As Double, startY As Double, endX As Double, endY As Double,
                                      width As Integer, height As Integer,
                                      Optional featherPercent As Double = DefaultGradientFeatherPercent,
                                      Optional twoSided As Boolean = False) As Single()
            Return Gradient("Linear", startX, startY, endX, endY, 1.0, featherPercent, width, height, twoSided)
        End Function

        ''' <summary>Radialer Verlauf: Mitte am Anfang, Rand am Ende, gerastert wie im Editor.</summary>
        Public Shared Function Radial(centerX As Double, centerY As Double, edgeX As Double, edgeY As Double,
                                      width As Integer, height As Integer,
                                      Optional featherPercent As Double = DefaultGradientFeatherPercent) As Single()
            Return Gradient("Radial", centerX, centerY, edgeX, edgeY, 1.0, featherPercent, width, height)
        End Function

        Private Shared Function Gradient(kind As String, startX As Double, startY As Double, endX As Double, endY As Double,
                                         radiusRatio As Double, featherPercent As Double, width As Integer, height As Integer,
                                         Optional twoSided As Boolean = False) As Single()
            Dim mask As New ImageMask With {.SourceWidthPixels = width, .SourceHeightPixels = height}
            mask.AddComponent(GradientComponent(kind, startX, startY, endX, endY, "Add", radiusRatio, featherPercent, twoSided))
            Using raster = ImageProcessor.BuildCombinedMaskRaster(mask, width, height)
                Return ToValues(raster, width, height)
            End Using
        End Function

        ''' <summary>Ein Verlauf als Bestandteil einer Maske des Editors ("Linear" oder "Radial", Punkte in
        ''' Anteilen des Bildes): er bleibt Geometrie und laesst sich ueber seine Griffe nachstellen.</summary>
        Public Shared Function GradientComponent(kind As String, startX As Double, startY As Double, endX As Double, endY As Double,
                                                 mode As String,
                                                 Optional radiusRatio As Double = 1.0,
                                                 Optional featherPercent As Double = DefaultGradientFeatherPercent,
                                                 Optional twoSided As Boolean = False) As MaskComponent
            Return New MaskComponent With {
                .Kind = kind, .Mode = If(mode, "Add"),
                .GradientStartXPercent = startX * 100.0, .GradientStartYPercent = startY * 100.0,
                .GradientEndXPercent = endX * 100.0, .GradientEndYPercent = endY * 100.0,
                .GradientRadiusRatio = radiusRatio, .GradientFeatherPercent = featherPercent, .GradientTwoSided = twoSided}
        End Function

        ''' <summary>Gefuelltes Vieleck (Lasso) aus Punkten in Anteilen des Bildes.</summary>
        Public Shared Function Polygon(points As IList(Of (X As Double, Y As Double)), width As Integer, height As Integer) As Single()
            If points Is Nothing OrElse points.Count < 3 Then Return Nothing
            Dim xs(points.Count - 1) As Single, ys(points.Count - 1) As Single
            For i = 0 To points.Count - 1
                xs(i) = CSng(points(i).X * width)
                ys(i) = CSng(points(i).Y * height)
            Next
            Using raster = ImageProcessor.BuildPolygonMask(xs, ys, width, height)
                Return ToValues(raster, width, height)
            End Using
        End Function

        ''' <summary>Rechteck zwischen zwei Ecken (Anteile), als Vieleck wie im Editor.</summary>
        Public Shared Function Rectangle(x0 As Double, y0 As Double, x1 As Double, y1 As Double, width As Integer, height As Integer) As Single()
            Return Polygon({(x0, y0), (x1, y0), (x1, y1), (x0, y1)}, width, height)
        End Function

        ''' <summary>Alles zwischen zwei Helligkeiten (0 bis 100) am gezeigten Bild.</summary>
        Public Shared Function LuminanceRange(image As SKBitmap, fromPercent As Double, toPercent As Double, featherPercent As Double,
                                              width As Integer, height As Integer) As Single()
            If image Is Nothing Then Return Nothing
            Dim bounds As SKRectI
            Using raster = ImageProcessor.BuildLuminanceRangeMask(image, fromPercent, toPercent, featherPercent, bounds)
                Return PlacedValues(raster, bounds, image.Width, image.Height, width, height)
            End Using
        End Function

        ''' <summary>Alles in der Farbe der Stelle (Anteile) am gezeigten Bild.</summary>
        Public Shared Function ColorRange(image As SKBitmap, seedX As Double, seedY As Double, tolerancePercent As Double, featherPercent As Double,
                                          width As Integer, height As Integer) As Single()
            If image Is Nothing Then Return Nothing
            Dim bounds As SKRectI
            Dim px = Math.Max(0, Math.Min(image.Width - 1, CInt(Math.Floor(seedX * image.Width))))
            Dim py = Math.Max(0, Math.Min(image.Height - 1, CInt(Math.Floor(seedY * image.Height))))
            Using raster = ImageProcessor.BuildColorRangeMask(image, px, py, tolerancePercent, featherPercent, bounds)
                Return PlacedValues(raster, bounds, image.Width, image.Height, width, height)
            End Using
        End Function

        ''' <summary>Das Motiv (oder umgekehrt der Hintergrund) am gezeigten Bild; Nothing ohne Modell.</summary>
        Public Shared Function Subject(image As SKBitmap, background As Boolean, width As Integer, height As Integer) As Single()
            If image Is Nothing Then Return Nothing
            Using matte = SalientSubjectService.SubjectMask(image)
                Dim values = Scaled(matte, width, height)
                If values IsNot Nothing AndAlso background Then
                    For i = 0 To values.Length - 1
                        values(i) = 1.0F - values(i)
                    Next
                End If
                Return values
            End Using
        End Function

        ''' <summary>Das gezeigte Bild einmal durch den Kodierer der Objektauswahl des Editors
        ''' (<see cref="SubjectMaskService.Kodiere"/>); Nothing ohne Modell. Teuer, gehoert gemerkt.</summary>
        Public Shared Function EncodeForObjects(image As SKBitmap) As SubjectMaskService.Einbettung
            If image Is Nothing OrElse Not SubjectMaskService.Available Then Return Nothing
            Return SubjectMaskService.Kodiere(image)
        End Function

        ''' <summary>Das Objekt unter einer Stelle (Anteile des Bildes), wie ein Klick der Objektauswahl
        ''' im Editor: ein Punkt, der dazugehoert, Kante, Umfang und Koernung wie dort ab Werk
        ''' (<see cref="SubjectMaskService.MaskFor"/>). Nothing ohne Modell oder ohne Objekt.</summary>
        Public Shared Function ObjectAt(embedding As SubjectMaskService.Einbettung, u As Double, v As Double,
                                        width As Integer, height As Integer) As Single()
            If embedding Is Nothing OrElse embedding.SourceWidth <= 0 OrElse embedding.SourceHeight <= 0 Then Return Nothing
            Dim points As New List(Of SubjectMaskService.Point) From {
                New SubjectMaskService.Point(u * embedding.SourceWidth, v * embedding.SourceHeight, True)}
            Using mask = SubjectMaskService.MaskFor(embedding, points)
                If mask Is Nothing Then Return Nothing
                Return Scaled(mask, width, height)
            End Using
        End Function

        ''' <summary>Alles zwischen zwei Tiefen (0 fern bis 100 nah) am gezeigten Bild; Nothing ohne Modell.</summary>
        Public Shared Function DepthRange(image As SKBitmap, fromPercent As Double, toPercent As Double, featherPercent As Double,
                                          width As Integer, height As Integer) As Single()
            If image Is Nothing Then Return Nothing
            Using depth = DepthMapService.Compute(image)
                If depth Is Nothing Then Return Nothing
                Using raster = DepthMapService.MaskFromDepth(depth, fromPercent, toPercent, featherPercent)
                    Return Scaled(raster, width, height)
                End Using
            End Using
        End Function

        ''' <summary>Verrechnet einen neuen Bestandteil mit der bisherigen Maske wie der Editor: "Add"
        ''' (Maximum), "Subtract" (Differenz), "Intersect" (Minimum). Ohne bisherige Maske gilt der
        ''' Bestandteil selbst (der erste setzt das Ergebnis).</summary>
        Public Shared Function Combine(current As Single(), part As Single(), mode As String, width As Integer, height As Integer) As Single()
            If part Is Nothing Then Return current
            If current Is Nothing Then Return CType(part.Clone(), Single())
            Using target = FromValues(current, width, height), source = FromValues(part, width, height)
                ImageProcessor.CombineMaskInto(target, source, mode)
                Return ToValues(target, width, height)
            End Using
        End Function

        ' ── Umsetzung Alpha8 und Werte ────────────────────────────────────────

        ''' <summary>Ein Alpha8-Raster der Groesse des Maskenrasters als Werte 0 bis 1.</summary>
        Public Shared Function ToValues(raster As SKBitmap, width As Integer, height As Integer) As Single()
            If raster Is Nothing Then Return Nothing
            If raster.Width <> width OrElse raster.Height <> height Then Return Scaled(raster, width, height)
            Dim stride = raster.RowBytes
            Dim bytes(stride * height - 1) As Byte
            Marshal.Copy(raster.GetPixels(), bytes, 0, bytes.Length)
            Dim values(width * height - 1) As Single
            For y = 0 To height - 1
                For x = 0 To width - 1
                    values(y * width + x) = bytes(y * stride + x) / 255.0F
                Next
            Next
            Return values
        End Function

        Public Shared Function FromValues(values As Single(), width As Integer, height As Integer) As SKBitmap
            Dim raster As New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
            Dim stride = raster.RowBytes
            Dim bytes(stride * height - 1) As Byte
            For y = 0 To height - 1
                For x = 0 To width - 1
                    bytes(y * stride + x) = CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, values(y * width + x))) * 255.0F))
                Next
            Next
            Marshal.Copy(bytes, 0, raster.GetPixels(), bytes.Length)
            Return raster
        End Function

        ''' <summary>Ein Alpha8-Raster beliebiger Groesse auf das Maskenraster gebracht.</summary>
        Private Shared Function Scaled(raster As SKBitmap, width As Integer, height As Integer) As Single()
            If raster Is Nothing OrElse raster.Width <= 0 OrElse raster.Height <= 0 Then Return Nothing
            Using alpha = If(raster.ColorType = SKColorType.Alpha8, Nothing, ToAlpha8(raster))
                Dim source = If(alpha, raster)
                Using resized As New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
                    source.ScalePixels(resized, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    Return ToValues(resized, width, height)
                End Using
            End Using
        End Function

        Private Shared Function ToAlpha8(raster As SKBitmap) As SKBitmap
            Dim result As New SKBitmap(New SKImageInfo(raster.Width, raster.Height, SKColorType.Alpha8, SKAlphaType.Premul))
            Dim stride = result.RowBytes
            Dim bytes(stride * raster.Height - 1) As Byte
            For y = 0 To raster.Height - 1
                For x = 0 To raster.Width - 1
                    Dim c = raster.GetPixel(x, y)
                    ' Graustufen-Masken tragen ihren Wert im Rot, Alpha-Masken im Alpha.
                    bytes(y * stride + x) = If(c.Alpha < 255, c.Alpha, c.Red)
                Next
            Next
            Marshal.Copy(bytes, 0, result.GetPixels(), bytes.Length)
            Return result
        End Function

        ''' <summary>Ein Bereichsraster, das nur sein belegtes Rechteck traegt, ins volle Bild gelegt und
        ''' auf das Maskenraster gebracht.</summary>
        Private Shared Function PlacedValues(raster As SKBitmap, bounds As SKRectI, imageWidth As Integer, imageHeight As Integer,
                                             width As Integer, height As Integer) As Single()
            If raster Is Nothing Then Return New Single(width * height - 1) {}
            ' Die Bausteine geben das Raster meist in voller Bildgroesse zurueck, die Grenzen sind dann nur
            ' die Huelle des Belegten; nur ein kleineres Raster liegt an der Stelle der Grenzen.
            If raster.Width = imageWidth AndAlso raster.Height = imageHeight Then
                Return Scaled(raster, width, height)
            End If
            Using full As New SKBitmap(New SKImageInfo(imageWidth, imageHeight, SKColorType.Alpha8, SKAlphaType.Premul))
                full.Erase(SKColors.Transparent)
                Using canvas As New SKCanvas(full)
                    canvas.DrawBitmap(raster, bounds.Left, bounds.Top)
                End Using
                Return Scaled(full, width, height)
            End Using
        End Function

    End Class

End Namespace
