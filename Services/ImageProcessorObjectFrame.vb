Imports System
Imports SkiaSharp

Namespace Services

    ' Die eigenen Anpassungen eines Objekts in der Fassung 1 (ImageAdjustments.TransparentEdgeModel):
    ' sie haengen am Objekt, nicht an der Ebene, auf der es gerade gezeichnet wird.
    '
    ' EINE EBENE FUER BEIDE WEGE. Die Anzeige (OverlaySceneRenderer) rechnet ein Objekt ungedreht auf einer
    ' knappen Ebene, der Bildrender zeichnete es gedreht auf eine Ebene in Bildgroesse und schnitt dabei ab,
    ' was draussen lag. Jede Stufe, die sich nach der Ebene richtet, sah damit zwei verschiedene Bilder. In
    ' der Fassung 1 nimmt der Bildrender dieselbe Ebene (RenderAnnotationOverlaySk) und legt sie mit
    ' derselben Abbildung ab (OverlaySceneRenderer.PlaceObject).
    '
    ' DER RAHMEN DES OBJEKTS (ObjectFrame) sagt den Stufen, worauf sie sich beziehen:
    ' - Vignette und Tilt-Shift: das Objektrechteck. Ihre Mitte steht in Prozent davon.
    ' - Weichzeichnen: die kurze Kante der gedeckten Flaeche, wie Klarheit und Dunst.
    ' - Koernung: das Korn ist so gross wie das des Bildes, und sein Feld beginnt an der Ecke des
    '   Objektrechtecks. Es wandert mit dem Objekt und bleibt stehen, wenn daneben etwas dazukommt.
    ' Das Hauptbild und seine Korrekturebenen haben keinen Rahmen und rechnen wie bisher.
    Partial Public Class ImageProcessor

        ''' <summary>Worauf sich die Stufen eines Objekts beziehen, in Bildpunkten seiner Ebene.</summary>
        Private NotInheritable Class ObjectFrame
            ''' <summary>Das Objektrechteck auf der Ebene.</summary>
            Public Rect As SKRect
            ''' <summary>Kurze Kante des Bildes, in dem das Objekt liegt; danach richtet sich das Korn.</summary>
            Public SceneShortEdge As Integer
            ''' <summary>Groesse der Ebene. Der Rahmen gilt nur fuer Bilder genau dieser Groesse.</summary>
            Public LayerWidth As Integer
            Public LayerHeight As Integer
            ''' <summary>Kurze Kante der gedeckten Flaeche; gesetzt, sobald die Kette sie gemessen hat.</summary>
            Public CoveredShortEdge As Double
        End Class

        ''' <summary>Je Faden wie _localToneReferenceEdge: gelesen auf dem Faden, der die Kette aufruft.</summary>
        <ThreadStatic> Private Shared _objectFrame As ObjectFrame

        ''' <summary>Der Rahmen fuer ein Bild dieser Groesse, oder Nothing.</summary>
        Private Shared Function ObjectFrameFor(width As Integer, height As Integer) As ObjectFrame
            Dim frame = _objectFrame
            If frame Is Nothing OrElse frame.LayerWidth <> width OrElse frame.LayerHeight <> height Then Return Nothing
            Return frame
        End Function

        ''' <summary>Fuehrt <paramref name="work"/> mit einem Rahmen aus, den ein anderer Faden gemerkt hat (der
        ''' Faden der Karte rechnet fuer den der Kette).</summary>
        Private Shared Function WithFrameOnThisThread(Of T)(frame As ObjectFrame, work As Func(Of T)) As T
            Dim previous = _objectFrame
            _objectFrame = frame
            Try
                Return work()
            Finally
                _objectFrame = previous
            End Try
        End Function

        ''' <summary>Das Rechteck, auf das sich Vignette und Tilt-Shift beziehen: das Objekt, sonst das
        ''' ganze Bild.</summary>
        Private Shared Function StageRect(width As Integer, height As Integer) As SKRect
            Dim frame = ObjectFrameFor(width, height)
            Return If(frame Is Nothing, New SKRect(0, 0, width, height), frame.Rect)
        End Function

        ''' <summary>Die Kante, nach der sich der Weichzeichner richtet.</summary>
        Private Shared Function BlurReferenceEdge(width As Integer, height As Integer) As Single
            Dim frame = ObjectFrameFor(width, height)
            If frame Is Nothing Then Return Math.Min(width, height)
            If frame.CoveredShortEdge > 0 Then Return CSng(frame.CoveredShortEdge)
            Return Math.Min(frame.Rect.Width, frame.Rect.Height)
        End Function

        ''' <summary>Wie weit Weichzeichnen und Tilt-Shift hoechstens reichen, wenn die kurze Kante
        ''' <paramref name="shortEdge"/> gross ist: drei Sigma bei voller Staerke. Nicht nach der
        ''' eingestellten Staerke, sonst wuechse die Ebene im Zug, und Rauschen und Staub wuerfelten
        ''' bei jedem Schritt neu.</summary>
        Private Shared Function ObjectBlurReach(adj As ImageAdjustments, shortEdge As Double) As Integer
            If adj Is Nothing Then Return 0
            Dim share = If(adj.Blur > 0, ImageBlurSigmaShare, 0.0F) + If(adj.TiltShiftAmount > 0, TiltShiftSigmaShare, 0.0F)
            Return If(share <= 0, 0, CInt(Math.Ceiling(3.0 * share * Math.Max(1.0, shortEdge))) + 2)
        End Function

        ''' <summary>ObjectBlurReach fuer ein Objekt, nur wenn es in der Fassung 1 rechnet; fuer die
        ''' Rechtecke, in denen ein Objekt aufgefrischt wird.</summary>
        Friend Shared Function AnnotationBlurReach(annotation As ImageAnnotation, shortEdge As Double) As Integer
            If Not HasObjectAdjustments(annotation) OrElse Not annotation.Adjustments.UsesObjectFrameModel1() Then Return 0
            Return ObjectBlurReach(annotation.Adjustments, shortEdge)
        End Function

        ''' <summary>Die gedeckte Flaeche nach dem Weichzeichnen: es traegt Farbe ueber den alten Umriss
        ''' hinaus, und eine Stufe auf dem Ausschnitt schnitte sie dort ab. Die Kanten bleiben.</summary>
        Private Shared Function AreaAfterBlur(area As TransparentEdgeArea, adj As ImageAdjustments,
                                              width As Integer, height As Integer) As TransparentEdgeArea
            If area.IsEmpty OrElse adj.Blur <= 0 Then Return area
            Dim reach = CInt(Math.Ceiling(3.0 * ImageBlurSigmaShare * BlurReferenceEdge(width, height))) + 2
            Dim b = area.Bounds
            Return New TransparentEdgeArea(New SKRectI(Math.Max(0, b.Left - reach), Math.Max(0, b.Top - reach),
                                                       Math.Min(width, b.Right + reach), Math.Min(height, b.Bottom + reach)),
                                           area.LongEdge, area.ShortEdge)
        End Function

        ''' <summary>Rechnet die eigenen Anpassungen eines Objekts auf seiner Ebene.
        ''' <paramref name="objectRect"/>: das Objektrechteck auf der Ebene, zugleich Bezug der oertlichen
        ''' Lichter und Tiefen. <paramref name="sceneShortEdge"/>: kurze Kante des Bildes im Massstab der
        ''' Ebene, 0 wenn unbekannt (dann die des Objekts). <paramref name="sceneScale"/>: siehe
        ''' <see cref="ObjectSceneScale"/>, im Massstab der Ebene.</summary>
        Private Shared Function ProcessObjectLayer(layer As SKBitmap, objectAdj As ImageAdjustments, objectRect As SKRect,
                                                   sceneShortEdge As Double, measureMask As Byte(), sceneScale As Double) As SKBitmap
            objectAdj.SourceWidthPixels = layer.Width
            objectAdj.SourceHeightPixels = layer.Height
            Dim previous = _objectFrame
            Dim previousScale = _objectSourceScale
            _objectFrame = Nothing
            _objectSourceScale = sceneScale
            If objectAdj.UsesObjectFrameModel1() Then
                _objectFrame = New ObjectFrame With {
                    .Rect = objectRect, .LayerWidth = layer.Width, .LayerHeight = layer.Height,
                    .SceneShortEdge = Math.Max(1, CInt(Math.Round(If(sceneShortEdge > 0, sceneShortEdge,
                                                                     Math.Min(objectRect.Width, objectRect.Height)))))}
            End If
            Try
                Return WithLocalToneReference(Math.Max(objectRect.Width, objectRect.Height),
                    Function() WithToneMeasureMask(measureMask, layer.Width, layer.Height, Function() ProcessBitmapBase(layer, objectAdj)))
            Finally
                _objectFrame = previous
                _objectSourceScale = previousScale
            End Try
        End Function

        ''' <summary>Setzt eine Ebene mit einem leeren Rand um; das Ergebnis gehoert dem Aufrufer.</summary>
        Private Shared Function WithEmptyMargin(layer As SKBitmap, margin As Integer) As SKBitmap
            Dim result = New SKBitmap(layer.Width + 2 * margin, layer.Height + 2 * margin, layer.ColorType, layer.AlphaType)
            Using canvas = New SKCanvas(result), paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                canvas.Clear(SKColors.Transparent)
                canvas.DrawBitmap(layer, margin, margin, paint)
            End Using
            Return result
        End Function

        ''' <summary>Hoechstens so viele Bildflaechen gross wird die Ebene eines Objekts im Bildrender; ein
        ''' groesseres rechnet auf dem Teil im Bild.</summary>
        Private Const ObjectLayerLimit As Integer = 4

        ''' <summary>Zeichnet ein Objekt mit eigenen Anpassungen in der Fassung 1 auf derselben Ebene wie die
        ''' Anzeige. False, wenn es den Weg in Bildgroesse braucht: bei einer Bildverzerrung und bei
        ''' einer eigenen Verzerrung mit Drehung (dort zaehlt die Reihenfolge, siehe
        ''' OverlaySceneRenderer.MustBakeForWarp) und bei einem Objekt weit groesser als das Bild.</summary>
        Private Shared Function TryDrawAnnotationOnOwnLayer(canvas As SKCanvas, annotation As ImageAnnotation,
                                                            renderAnnotation As ImageAnnotation, rect As SKRect,
                                                            sourceWidth As Integer, sourceHeight As Integer,
                                                            layerWidth As Integer, layerHeight As Integer,
                                                            offsetX As Integer, offsetY As Integer,
                                                            blendModeName As String, coverage As Byte(),
                                                            sceneScale As Double) As Boolean
            If Not HasObjectAdjustments(annotation) OrElse Not annotation.Adjustments.UsesObjectFrameModel1() Then Return False
            If OverlaySceneRenderer.MustBakeForWarp(annotation) OrElse OverlaySceneRenderer.MustBakeForWarp(renderAnnotation) Then Return False
            If CDbl(rect.Width) * rect.Height > CDbl(ObjectLayerLimit) * sourceWidth * sourceHeight Then Return False
            Dim render = Function(clip As SKPoint(), width As Integer, height As Integer) _
                             RenderAnnotationOverlaySk(renderAnnotation, width, height, Single.PositiveInfinity, clip, applyOwnWarp:=True,
                                                       sceneShortEdge:=Math.Min(sourceWidth, sourceHeight), sceneScale:=sceneScale)
            Dim targetW = Math.Max(1, CInt(Math.Round(rect.Width)))
            Dim targetH = Math.Max(1, CInt(Math.Round(rect.Height)))
            Dim warped = renderAnnotation.OwnWarp IsNot Nothing AndAlso Not renderAnnotation.OwnWarp.IsEmpty
            Dim readsStatistics = OverlaySceneRenderer.ReadsObjectStatistics(renderAnnotation)
            Dim clipPolygon As SKPoint() = Nothing
            If readsStatistics AndAlso Not warped Then
                clipPolygon = OverlaySceneRenderer.ComputeMeasureClip(
                    renderAnnotation, rect, targetW, targetH, sourceWidth, sourceHeight,
                    ComputeOverlayExtent(renderAnnotation, targetW, targetH, Single.PositiveInfinity))
            End If
            Dim own = render(clipPolygon, targetW, targetH)
            If own Is Nothing OrElse own.Bitmap Is Nothing Then Return False
            Try
                If readsStatistics AndAlso warped Then
                    ' Wie weit ein verzerrtes Objekt reicht, sagt erst das Zeichnen.
                    Dim extent = New SKRect(-own.ObjectX, -own.ObjectY, own.Bitmap.Width - own.ObjectX, own.Bitmap.Height - own.ObjectY)
                    clipPolygon = OverlaySceneRenderer.ComputeMeasureClip(renderAnnotation, rect, targetW, targetH, sourceWidth, sourceHeight, extent)
                    If clipPolygon IsNot Nothing Then
                        Dim measured = render(clipPolygon, targetW, targetH)
                        If measured IsNot Nothing AndAlso measured.Bitmap IsNot Nothing Then
                            own.Bitmap.Dispose()
                            own = measured
                        End If
                    End If
                End If
                Using pixels = own.Bitmap.PeekPixels(), image = If(pixels Is Nothing, SKImage.FromBitmap(own.Bitmap), SKImage.FromPixels(pixels))
                    Dim place = Sub(target As SKCanvas)
                                    target.Save()
                                    target.Translate(-offsetX, -offsetY)
                                    OverlaySceneRenderer.PlaceObject(target, image, renderAnnotation, rect,
                                                                     own.ObjectX, own.ObjectY, own.ObjectWidth, own.ObjectHeight)
                                    target.Restore()
                                End Sub
                    If coverage Is Nothing AndAlso IsNormalAnnotationBlendMode(blendModeName) Then
                        place(canvas)
                    Else
                        Using layer = New SKBitmap(layerWidth, layerHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
                            Using layerCanvas = New SKCanvas(layer)
                                layerCanvas.Clear(SKColors.Transparent)
                                place(layerCanvas)
                            End Using
                            ApplyCoverageToLayer(layer, 0, 0, coverage, layerWidth, layerHeight)
                            DrawAnnotationLayer(canvas, layer, blendModeName)
                        End Using
                    End If
                End Using
            Finally
                own.Bitmap.Dispose()
            End Try
            Return True
        End Function
    End Class
End Namespace
