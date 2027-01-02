Imports FerrumPix.ViewModels
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Bilder in "Wasserzeichen verwalten": das Vorschaumotiv und die Wasserzeichen darauf.
    '''
    ''' <para>Gezeichnet wird auf demselben Weg wie im Editor und beim Anwenden: das Objekt baut
    ''' <see cref="GalleryViewModel.CreateWatermarkAnnotation"/>, aufs Bild bringt es
    ''' <see cref="ImageProcessor.ApplyAnnotationsForPreview"/>. Hier entsteht nur der Grund.</para>
    '''
    ''' <para>Das Motiv ist gerechnet und gehoert zu keinem Foto: heller Himmel, dunkle Huegel, dazwischen
    ''' Mitteltoene, unten Wasser mit hellem Widerschein. Damit liegt in jeder Ecke und in der Mitte
    ''' etwas Helles neben etwas Dunklem, und Deckkraft, Kontur und Schatten lassen sich beurteilen.
    ''' Es hat kaum Farbe, damit es der Farbe des Wasserzeichens nichts hinzutut.</para></summary>
    Friend NotInheritable Class WatermarkPreviewRenderer

        Private Sub New()
        End Sub

        Friend Const SceneWidth As Integer = 1500
        Friend Const SceneHeight As Integer = 1000
        Friend Const TileWidth As Integer = 312
        Friend Const TileHeight As Integer = 176

        ''' <summary>So viel Platz laesst die Kachel um das Wasserzeichen, als Teil ihrer Kante.</summary>
        Private Const TileMargin As Double = 0.1

        Private Shared ReadOnly _sceneLock As New Object()
        Private Shared _scene As SKBitmap
        Private Shared _tileScene As SKBitmap

        ''' <summary>Das Vorschaumotiv mit dem Wasserzeichen, als laege es auf einem Bild von
        ''' <paramref name="imageSize"/>. Ohne Vorlage oder ohne Inhalt das blosse Motiv. Das Ergebnis
        ''' gehoert dem Aufrufer.</summary>
        Friend Shared Function RenderScene(preset As WatermarkPresetSettings, imageSize As Avalonia.PixelSize) As SKBitmap
            Return Render(Scene(), GalleryViewModel.CreateWatermarkAnnotation(preset), imageSize)
        End Function

        ''' <summary>Dasselbe fuer die Kachel: das Wasserzeichen fuellt sie, gleich wie klein es auf dem
        ''' Bild steht. Dafuer wird das Bild so klein angenommen, dass es gerade hineinpasst; Anker und
        ''' Abstand spielen keine Rolle.</summary>
        Friend Shared Function RenderTile(preset As WatermarkPresetSettings) As SKBitmap
            Dim annotation = GalleryViewModel.CreateWatermarkAnnotation(preset)
            If annotation Is Nothing Then Return Render(TileScene(), Nothing, New Avalonia.PixelSize(TileWidth, TileHeight))
            annotation.Anchor = "Center"
            annotation.XPixels = 0
            annotation.YPixels = 0
            ' Was es mit Drehung, Kontur, Schatten und Gluehen wirklich bemalt, auf einer Flaeche, auf
            ' der nichts am Rand abgeschnitten wird.
            Dim reach = Math.Max(annotation.WidthPixels, annotation.HeightPixels)
            Dim canvasSide = CInt(Math.Min(400000.0, Math.Max(64.0, reach * 6.0)))
            Dim painted = ImageProcessor.ComputeAnnotationDirtyRect(canvasSide, canvasSide, annotation)
            Dim halfWidth = reach / 2.0
            Dim halfHeight = reach / 2.0
            If painted.Width > 0 AndAlso painted.Height > 0 Then
                Dim middle = canvasSide / 2.0
                halfWidth = Math.Max(1.0, Math.Max(middle - painted.Left, painted.Right - middle))
                halfHeight = Math.Max(1.0, Math.Max(middle - painted.Top, painted.Bottom - middle))
            End If
            Dim room = 1.0 - 2.0 * TileMargin
            Dim width = Math.Max(2.0 * halfWidth / room, 2.0 * halfHeight / room * TileWidth / TileHeight)
            Dim tileImage = New Avalonia.PixelSize(Math.Max(1, CInt(Math.Ceiling(width))),
                                                   Math.Max(1, CInt(Math.Ceiling(width * TileHeight / TileWidth))))
            Return Render(TileScene(), annotation, tileImage)
        End Function

        Private Shared Function Render(ground As SKBitmap, annotation As ImageAnnotation, imageSize As Avalonia.PixelSize) As SKBitmap
            If annotation Is Nothing Then Return ground.Copy()
            Dim adjustments As New ImageAdjustments() With {
                .SourceWidthPixels = imageSize.Width,
                .SourceHeightPixels = imageSize.Height
            }
            adjustments.Annotations.Add(annotation)
            Dim result = ImageProcessor.ApplyAnnotationsForPreview(ground, adjustments)
            ' Das gemeinsame Motiv nie aus der Hand geben, der Aufrufer raeumt sein Bild weg.
            Return If(ReferenceEquals(result, ground), ground.Copy(), result)
        End Function

        Private Shared Function Scene() As SKBitmap
            SyncLock _sceneLock
                If _scene Is Nothing Then _scene = PaintScene(SceneWidth, SceneHeight)
                Return _scene
            End SyncLock
        End Function

        ''' <summary>Der Grund der Kacheln: ein Ausschnitt des Motivs mit Hell und Dunkel.</summary>
        Private Shared Function TileScene() As SKBitmap
            Dim full = Scene()
            SyncLock _sceneLock
                If _tileScene Is Nothing Then
                    Dim tile As New SKBitmap(New SKImageInfo(TileWidth, TileHeight, SKColorType.Bgra8888, SKAlphaType.Premul))
                    Using canvas As New SKCanvas(tile), image = SKImage.FromBitmap(full)
                        Dim cutHeight = CSng(SceneWidth * 0.8 * TileHeight / TileWidth)
                        Dim cut = SKRect.Create(SceneWidth * 0.1F, SceneHeight * 0.24F, SceneWidth * 0.8F, cutHeight)
                        canvas.DrawImage(image, cut, New SKRect(0, 0, TileWidth, TileHeight), New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), Nothing)
                    End Using
                    _tileScene = tile
                End If
                Return _tileScene
            End SyncLock
        End Function

        Private Shared Function PaintScene(width As Integer, height As Integer) As SKBitmap
            Dim bitmap As New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))
            Using canvas As New SKCanvas(bitmap)
                Dim horizon = height * 0.66F
                FillVertical(canvas, New SKRect(0, 0, width, horizon), {New SKColor(112, 124, 138), New SKColor(176, 184, 192), New SKColor(236, 234, 228)})
                ' Der Schein der tiefen Sonne, links der Mitte.
                Using glow As New SKPaint With {.IsAntialias = True}
                    glow.Shader = SKShader.CreateRadialGradient(New SKPoint(width * 0.34F, horizon * 0.72F), width * 0.42F,
                                                                {New SKColor(255, 252, 244, 235), New SKColor(255, 252, 244, 0)}, SKShaderTileMode.Clamp)
                    canvas.DrawRect(0, 0, width, horizon, glow)
                End Using
                ' Huegel von hinten nach vorn, nach vorn dunkler.
                PaintRidge(canvas, width, height, horizon, 0.44F, 0.085F, 0.4F, New SKColor(168, 174, 182), New SKColor(190, 194, 198))
                PaintRidge(canvas, width, height, horizon, 0.51F, 0.075F, 2.1F, New SKColor(118, 126, 136), New SKColor(146, 152, 160))
                PaintRidge(canvas, width, height, horizon, 0.585F, 0.06F, 4.4F, New SKColor(64, 71, 80), New SKColor(92, 99, 108))
                ' Wasser: zum Betrachter hin dunkler, links der helle Widerschein.
                FillVertical(canvas, New SKRect(0, horizon, width, height), {New SKColor(198, 200, 200), New SKColor(120, 127, 134), New SKColor(50, 56, 64)})
                Using shine As New SKPaint With {.IsAntialias = True}
                    shine.Shader = SKShader.CreateLinearGradient(New SKPoint(width * 0.14F, 0), New SKPoint(width * 0.56F, 0),
                                                                 {New SKColor(255, 252, 244, 0), New SKColor(255, 252, 244, 190), New SKColor(255, 252, 244, 0)},
                                                                 {0.0F, 0.48F, 1.0F}, SKShaderTileMode.Clamp)
                    canvas.DrawRect(0, horizon, width, height - horizon, shine)
                    ' Kleine Wellen, nach vorn groesser: abwechselnd helle und dunkle Striche.
                    shine.Shader = Nothing
                    Dim random As New Random(17)
                    For i = 0 To 519
                        Dim depth = CSng(Math.Pow(random.NextDouble(), 1.4))
                        Dim y = horizon + depth * (height - horizon)
                        Dim length = width * (0.012F + depth * 0.07F) * (0.5F + CSng(random.NextDouble()))
                        Dim x = CSng(random.NextDouble()) * (width + length) - length
                        shine.Color = If(i Mod 2 = 0, New SKColor(255, 255, 255, 46), New SKColor(20, 26, 34, 52))
                        canvas.DrawOval(x + length / 2.0F, y, length / 2.0F, 0.8F + depth * 3.4F, shine)
                    Next
                End Using
            End Using
            Return bitmap
        End Function

        Private Shared Sub FillVertical(canvas As SKCanvas, area As SKRect, colors As SKColor())
            Using paint As New SKPaint()
                paint.Shader = SKShader.CreateLinearGradient(New SKPoint(0, area.Top), New SKPoint(0, area.Bottom), colors, SKShaderTileMode.Clamp)
                canvas.DrawRect(area, paint)
            End Using
        End Sub

        Private Shared Sub PaintRidge(canvas As SKCanvas, width As Integer, height As Integer, horizon As Single,
                                      level As Single, swing As Single, phase As Single, top As SKColor, foot As SKColor)
            Using outline As New SKPath(), paint As New SKPaint With {.IsAntialias = True}
                outline.MoveTo(0, horizon)
                For x = 0 To width Step 4
                    Dim t = x / CDbl(width) * Math.PI * 2.0
                    Dim wave = Math.Sin(t * 1.3 + phase) * 0.55 + Math.Sin(t * 2.9 + phase * 1.7) * 0.28 +
                               Math.Sin(t * 7.1 + phase * 2.3) * 0.11 + Math.Sin(t * 17.0 + phase) * 0.06
                    outline.LineTo(x, CSng(height * (level - swing * wave)))
                Next
                outline.LineTo(width, horizon)
                outline.Close()
                paint.Shader = SKShader.CreateLinearGradient(New SKPoint(0, height * (level - swing)), New SKPoint(0, horizon), {top, foot}, SKShaderTileMode.Clamp)
                canvas.DrawPath(outline, paint)
            End Using
        End Sub

    End Class

End Namespace
