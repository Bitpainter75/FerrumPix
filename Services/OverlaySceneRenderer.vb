Imports SkiaSharp

Namespace Services

    Public NotInheritable Class OverlaySceneRenderer
        Private Sub New()
        End Sub

        Public Shared Function IsOverlayAnnotation(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing OrElse Not annotation.IsVisible Then Return False
            Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
            Return kind <> "brush" AndAlso kind <> "eraser"
        End Function

        Public Shared Function IsNonNormalBlend(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing Then Return False
            Return Not String.Equals(If(annotation.BlendMode, "Normal").Trim(), "Normal", StringComparison.OrdinalIgnoreCase)
        End Function

        Public Shared Function Intersects(a As SKRectI, b As SKRectI) As Boolean
            If a.IsEmpty OrElse b.IsEmpty Then Return False
            Return a.Left < b.Right AndAlso a.Right > b.Left AndAlso a.Top < b.Bottom AndAlso a.Bottom > b.Top
        End Function

        ''' <remarks>sourceWidth/Height ist der ZIEL-Raum (z.B. gedeckelte Preview); baseWidth/Height der
        ''' Basis-Bildpixelraum, in dem die Annotationen gespeichert sind (0 = gleich, keine Skalierung).
        ''' seedRect muss bereits im Zielraum vorliegen.</remarks>
        Public Shared Function ComputeBlendCompositeRect(annotations As IReadOnlyList(Of ImageAnnotation),
                                                         changedIndex As Integer,
                                                         sourceWidth As Integer,
                                                         sourceHeight As Integer,
                                                         seedRect As SKRectI,
                                                         Optional baseWidth As Integer = 0,
                                                         Optional baseHeight As Integer = 0) As (RequiresComposite As Boolean, Rect As SKRectI)
            If annotations Is Nothing OrElse changedIndex < 0 OrElse changedIndex >= annotations.Count Then
                Return (False, SKRectI.Empty)
            End If
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return (False, SKRectI.Empty)

            Dim rect = seedRect
            If rect.IsEmpty Then
                rect = ImageProcessor.ComputeAnnotationDirtyRect(sourceWidth, sourceHeight, annotations(changedIndex), baseWidth, baseHeight)
            End If
            If rect.IsEmpty Then Return (False, SKRectI.Empty)

            Dim requiresComposite = IsNonNormalBlend(annotations(changedIndex))
            Dim changed = True
            While changed
                changed = False
                For i = Math.Max(0, changedIndex) To annotations.Count - 1
                    Dim annotation = annotations(i)
                    If Not IsOverlayAnnotation(annotation) Then Continue For

                    Dim layerRect = ImageProcessor.ComputeAnnotationDirtyRect(sourceWidth, sourceHeight, annotation, baseWidth, baseHeight)
                    If Not Intersects(rect, layerRect) Then Continue For

                    If IsNonNormalBlend(annotation) Then requiresComposite = True
                    Dim union = ImageProcessor.UnionRects(rect, layerRect)
                    If union.Left <> rect.Left OrElse union.Top <> rect.Top OrElse
                       union.Right <> rect.Right OrElse union.Bottom <> rect.Bottom Then
                        rect = union
                        changed = True
                    End If
                Next
            End While

            Return (requiresComposite, rect)
        End Function

        ''' <summary>
        ''' Composite-Rechteck für die GANZE Szene: die Vereinigung der Composite-Bereiche JEDES
        ''' Nicht-Normal-Blend-Overlay-Objekts (jeweils inkl. der per Z-Order darüberliegenden
        ''' Schnittmengen) - unabhängig davon, welches Objekt gerade selektiert/geändert ist.
        '''
        ''' Nötig, weil das Selektieren eines Normal-Blend-Objekts sonst den Composite-Patch eines
        ''' anderen (z.B. darunterliegenden) Blend-Objekts verwirft: die indexbezogene
        ''' <see cref="ComputeBlendCompositeRect"/> schaut nur vom geänderten Objekt aufwärts und
        ''' meldet dann fälschlich "kein Composite nötig", worauf der Aufrufer den Patch löscht und
        ''' der Mischmodus des anderen Objekts verschwindet.
        ''' </summary>
        Public Shared Function ComputeSceneBlendCompositeRect(annotations As IReadOnlyList(Of ImageAnnotation),
                                                              sourceWidth As Integer,
                                                              sourceHeight As Integer,
                                                              Optional baseWidth As Integer = 0,
                                                              Optional baseHeight As Integer = 0) As (RequiresComposite As Boolean, Rect As SKRectI)
            If annotations Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return (False, SKRectI.Empty)

            Dim requiresComposite = False
            Dim rect = SKRectI.Empty
            For i = 0 To annotations.Count - 1
                Dim annotation = annotations(i)
                If Not IsOverlayAnnotation(annotation) OrElse Not IsNonNormalBlend(annotation) Then Continue For

                Dim dependency = ComputeBlendCompositeRect(annotations, i, sourceWidth, sourceHeight, SKRectI.Empty, baseWidth, baseHeight)
                If dependency.RequiresComposite AndAlso Not dependency.Rect.IsEmpty Then
                    requiresComposite = True
                    rect = ImageProcessor.UnionRects(rect, dependency.Rect)
                End If
            Next

            ' HINWEIS: Ein frueheres transitives Wachsen des Patch (damit jedes beruehrte
            ' Objekt VOLL enthalten ist und kein Kanten-Versatz entsteht) liess den Patch bei sich
            ' kettenden Objekten riesig werden (gemessen 5021x3495 ~17,5 MP, ~2 s/Render, staendig) und
            ' machte den Blend praktisch unbrauchbar. Der Patch bleibt deshalb auf die Blend-Abhaengigkeits-
            ' bereiche begrenzt. Die Versatz-Frage wird spaeter BEGRENZT/gezielt geloest.
            Return (requiresComposite, rect)
        End Function

        ' ===================== Kompositor (OFFENE_PUNKTE Abschnitt 2, Stufe 3) =====================

        ''' <summary>Die EINE Stelle, die den gebackenen Block vom Kompositor trennt (Vorgriff auf
        ''' Stufe 5 des Umbaus): Objekte AB diesem Stapel-Index zeichnet der Kompositor aus dem
        ''' Objekt-Bitmap-Cache ueber die Szene, alles darunter bleibt in der Szene gebacken.
        '''
        ''' Gebacken bleiben MUSS, was das Komposit unter sich braucht oder was der Cache nicht
        ''' zeichnet - und wegen der Z-REIHENFOLGE zwingend auch ALLES DARUNTER, als
        ''' zusammenhaengender Block am unteren Stapelende. Sonst zeichnete der Kompositor ein
        ''' tiefer liegendes Objekt OBEN auf ein gebacken gemischtes:
        ''' - Mischmodus (braucht das fertige Komposit unter sich),
        ''' - Pinsel-/Radierer-Ebenen (Striche im Bildraum, keine freistehende Objektflaeche),
        ''' - verzerrte Objekte, aber nur noch teilweise (siehe <see cref="MustBakeForWarp"/>),
        ''' - Objekte mit Ebenen- oder Schnittmaske (die Deckung entsteht beim KOMPONIEREN, sie steckt
        '''   nicht in der Objekt-Bitmap; die Schnittmaske braucht ausserdem die Basis unter sich),
        ''' - Objekte, ueber denen eine eingehaengte Korrektur liegt (sie wirkt auf das Komposit),
        ''' - Mitglieder einer WIRKSAMEN Gruppe (Deckkraft unter 100 oder eigene Mischmethode): der
        '''   Kompositor zeichnet jedes Objekt fuer sich und kennt keine Gruppenebene; einzeln
        '''   eingeblendet saehen die Ueberlappungen anders aus als im fertigen Bild.</summary>
        Public Shared Function ComputeCompositorStartIndex(adj As ImageAdjustments) As Integer
            If adj Is Nothing Then Return 0
            Return ComputeCompositorStartIndex(adj.Annotations, adj.MaskedAdjustmentLayers,
                                               Function(a) adj.IsAnnotationRenderVisible(a),
                                               Function(a) ImageProcessor.RenderStepGroupFor(adj, a) IsNot Nothing)
        End Function

        ''' <summary>Muss dieses Objekt wegen einer Verzerrung im gebackenen Block bleiben?
        '''
        ''' Frueher hiess die Antwort schlicht "jedes verzerrte Objekt", weil der Objekt-Cache die
        ''' Verzerrung nicht zeichnete. Seit dem 2026-08-03 rechnet er die EIGENE Verzerrung des
        ''' Objekts in seine Bitmap, und damit bleiben nur noch zwei Faelle uebrig:
        '''
        ''' BILDverzerrung: sie gehoert nicht dem Objekt, sondern der Geometriekette, und die laeuft
        ''' vor dem Kompositor. Ein Objekt, das von ihr erfasst wird, muss also mit ihr gebacken
        ''' werden.
        '''
        ''' Verzerrt UND gedreht: hier entscheidet die REIHENFOLGE, und die beiden Wege haben sie
        ''' verschieden. Der Kompositor dreht die fertige - also bereits verzerrte - Bitmap; der
        ''' gebackene Weg verzerrt, was schon gedreht gezeichnet wurde. Erst drehen und dann
        ''' verzerren ist etwas anderes als erst verzerren und dann drehen, und der Unterschied ist
        ''' bei schraegen Winkeln deutlich sichtbar. Solange das nicht aufgeloest ist, bleibt dieser
        ''' Fall gebacken - lieber langsam richtig als schnell daneben.</summary>
        Friend Shared Function MustBakeForWarp(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing Then Return False
            If annotation.Warp IsNot Nothing AndAlso Not annotation.Warp.IsEmpty Then Return True
            If annotation.OwnWarp Is Nothing OrElse annotation.OwnWarp.IsEmpty Then Return False
            Return Math.Abs(annotation.RotationDegrees) > 0.01F
        End Function

        ''' <summary>Dieselbe Grenze auf den LEBENDEN Listen des Editors - die Sichtbarkeitsfrage
        ''' kommt als Funktion herein, weil die Gruppensichtbarkeit beim Rezept-Klon in
        ''' ImageAdjustments steckt, im Editor aber in dessen eigener Gruppenliste.</summary>
        Public Shared Function ComputeCompositorStartIndex(annotations As IReadOnlyList(Of ImageAnnotation),
                                                           maskedLayers As IEnumerable(Of MaskedAdjustmentLayer),
                                                           isRenderVisible As Func(Of ImageAnnotation, Boolean),
                                                           Optional isInRenderStepGroup As Func(Of ImageAnnotation, Boolean) = Nothing) As Integer
            If annotations Is Nothing OrElse annotations.Count = 0 Then Return 0
            Dim stackedAboveIds As New HashSet(Of String)(StringComparer.Ordinal)
            If maskedLayers IsNot Nothing Then
                For Each layer In maskedLayers
                    If layer IsNot Nothing AndAlso Not String.IsNullOrEmpty(layer.StackAboveAnnotationId) Then
                        stackedAboveIds.Add(layer.StackAboveAnnotationId)
                    End If
                Next
            End If

            Dim startIndex = 0
            For i = 0 To annotations.Count - 1
                Dim annotation = annotations(i)
                If annotation Is Nothing Then Continue For
                ' UNSICHTBARE Objekte erzwingen nichts: sie werden weder gebacken noch komponiert.
                If isRenderVisible IsNot Nothing AndAlso Not isRenderVisible(annotation) Then Continue For
                Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
                Dim mustBake = kind = "brush" OrElse kind = "eraser" OrElse
                               IsNonNormalBlend(annotation) OrElse
                               MustBakeForWarp(annotation) OrElse
                               ImageProcessor.UsesLayerCoverage(annotation) OrElse
                               stackedAboveIds.Contains(If(annotation.Id, "")) OrElse
                               (isInRenderStepGroup IsNot Nothing AndAlso isInRenderStepGroup(annotation))
                If mustBake Then startIndex = i + 1
            Next
            Return startIndex
        End Function

        ''' <summary>Was der Kompositor WIRKLICH zeichnet - das Gegenstueck zu "Editor.ObjektLage".
        ''' Beide Zeilen zusammen sagen, ob eine Abweichung am Zeichnen oder an der Ansicht liegt:
        ''' Rechteck und Drehung stammen hier aus derselben Objektabbildung, die auch der
        ''' Auswahlrahmen benutzt.
        '''
        ''' NUR BEI AENDERUNG. Diese Schleife laeuft bei jeder Mausbewegung; eine Zeile je Zug waere
        ''' eine Flut, in der nichts mehr zu finden ist.</summary>
        Private Shared ReadOnly _lastDrawnLayout As New Dictionary(Of String, String)()

        Private Shared Sub LogDrawnAnnotationLayout(annotation As ImageAnnotation, rect As SKRect,
                                                    sceneWidth As Integer, sceneHeight As Integer)
            Try
                If annotation Is Nothing Then Return
                Dim line = $"art={If(annotation.Kind, "")} " &
                           $"rechteck={rect.Left / sceneWidth * 100.0:F1}%,{rect.Top / sceneHeight * 100.0:F1}% " &
                           $"{rect.Width / sceneWidth * 100.0:F1}x{rect.Height / sceneHeight * 100.0:F1}% " &
                           $"dreh={annotation.RotationDegrees:F1} " &
                           $"spiegel={If(annotation.FlipHorizontal, "H", "-")}{If(annotation.FlipVertical, "V", "-")} " &
                           $"szene={sceneWidth}x{sceneHeight}"
                Dim key = If(annotation.Id, "")
                SyncLock _lastDrawnLayout
                    Dim previous As String = Nothing
                    If _lastDrawnLayout.TryGetValue(key, previous) AndAlso String.Equals(previous, line, StringComparison.Ordinal) Then Return
                    ' Der Merker haelt nur den letzten Stand je Objekt; bei sehr vielen Objekten
                    ' faengt er von vorn an, statt unbegrenzt zu wachsen.
                    If _lastDrawnLayout.Count > 64 Then _lastDrawnLayout.Clear()
                    _lastDrawnLayout(key) = line
                End SyncLock
                DiagnosticLogService.LogAlways("Editor.ObjektGezeichnet", line)
            Catch
                ' Eine Diagnosezeile darf das Zeichnen nie stoeren.
            End Try
        End Sub

        ''' <summary>Zeichnet die Kompositor-Objekte (ab <see cref="ComputeCompositorStartIndex"/>)
        ''' aus dem Objekt-Bitmap-Cache ueber die Szene. Die PLATZIERUNG ist dieselbe wie beim
        ''' Backen: TransformAnnotationForGeometry liefert das Objekt im Szenenraum (Schriftgrad und
        ''' Konturbreite bereits skaliert), ComputeAnnotationRect loest den Anker auf, die Drehung
        ''' liegt als Matrix um die Rechteckmitte (die Spiegelung steckt in der Cache-Bitmap, wie
        ''' beim Ghost). Rueckgabe: wie viele Objekte gezeichnet wurden (Messpunkt).
        '''
        ''' NUR auf dem UI-Thread aufrufen - der Cache entsorgt Bitmaps bei Invalidierung sofort,
        ''' und genau dieser Thread ist der einzige, der invalidiert (Vertrag des Caches).</summary>
        Public Shared Function DrawCachedAnnotations(canvas As SKCanvas, adj As ImageAdjustments,
                                                     sceneWidth As Integer, sceneHeight As Integer,
                                                     cache As AnnotationBitmapCache,
                                                     Optional clipRect As SKRectI = Nothing) As Integer
            If canvas Is Nothing OrElse adj Is Nothing OrElse cache Is Nothing Then Return 0
            If adj.Annotations Is Nothing OrElse adj.Annotations.Count = 0 Then Return 0
            If sceneWidth <= 0 OrElse sceneHeight <= 0 Then Return 0

            Dim drawn = 0
            Dim sceneShortEdge = Math.Min(sceneWidth, sceneHeight)
            Dim sceneScale = ImageProcessor.ObjectSceneScale(sceneWidth, sceneHeight, adj)
            Dim startIndex = ComputeCompositorStartIndex(adj)
            For i = startIndex To adj.Annotations.Count - 1
                Dim annotation = adj.Annotations(i)
                If annotation Is Nothing OrElse Not IsOverlayAnnotation(annotation) Then Continue For
                If Not adj.IsAnnotationRenderVisible(annotation) Then Continue For

                ' Der Blit ist bereits auf ein kleines Sichtfenster geclippt. Vorher wurde dennoch
                ' JEDE Annotation erst geklont und durch Crop/Skalierung/Drehung geschoben, bevor
                ' Skia sie wegclippen konnte. Die Vorprüfung rechnet nur ihr konservatives Rechteck
                ' und spart so TransformAnnotationForGeometry sowie Cache-Zugriff für Objekte, die
                ' sicher außerhalb liegen. Pfade bleiben bewusst "möglicherweise sichtbar": ihre
                ' Stützpunkte dürfen über das Objektrechteck hinausreichen.
                If Not CanAnnotationIntersectClip(annotation, adj, sceneWidth, sceneHeight, clipRect) Then Continue For

                Dim renderAnnotation = ImageProcessor.TransformAnnotationForGeometry(annotation, adj, sceneWidth, sceneHeight)
                If renderAnnotation Is Nothing Then Continue For
                Dim kind = If(renderAnnotation.Kind, "Text").Trim().ToLowerInvariant()
                ' Modul-Funktion (gleiches Namespace): loest auch den Anker eines Wasserzeichens auf.
                Dim rect = ComputeAnnotationRect(sceneWidth, sceneHeight, kind, renderAnnotation)
                If rect.Width <= 0 OrElse rect.Height <= 0 Then Continue For
                LogDrawnAnnotationLayout(renderAnnotation, rect, sceneWidth, sceneHeight)

                Dim targetW = Math.Max(1, CInt(Math.Round(rect.Width)))
                Dim targetH = Math.Max(1, CInt(Math.Round(rect.Height)))
                Dim measureClip As SKPoint() = Nothing
                Dim readsStatistics = ReadsObjectStatistics(renderAnnotation)
                Dim warped = renderAnnotation.OwnWarp IsNot Nothing AndAlso Not renderAnnotation.OwnWarp.IsEmpty
                If readsStatistics Then
                    ' Ein verzerrtes Objekt waechst um seine Verzerrung, und wie weit, sagt erst das
                    ' Rendern; die Ausdehnung kommt dann aus dem letzten Eintrag.
                    Dim extent = If(warped, cache.PeekExtent(renderAnnotation, targetW, targetH, sceneShortEdge, sceneScale),
                                    ImageProcessor.ComputeOverlayExtent(renderAnnotation, targetW, targetH, Single.PositiveInfinity))
                    measureClip = ComputeMeasureClip(renderAnnotation, rect, targetW, targetH, sceneWidth, sceneHeight, extent)
                End If
                Dim entry = cache.GetOrRender(renderAnnotation, targetW, targetH, measureClip, sceneShortEdge, sceneScale)
                If readsStatistics AndAlso warped AndAlso measureClip Is Nothing AndAlso entry IsNot Nothing Then
                    ' Beim ersten Rendern war die Ausdehnung unbekannt. Ragt das verzerrte Bitmap
                    ' ueber den Bildrand, einmal mit Maske nachrechnen; danach kennt PeekExtent sie.
                    measureClip = ComputeMeasureClip(renderAnnotation, rect, targetW, targetH, sceneWidth, sceneHeight, entry.Extent)
                    If measureClip IsNot Nothing Then entry = cache.GetOrRender(renderAnnotation, targetW, targetH, measureClip, sceneShortEdge, sceneScale)
                End If
                If entry Is Nothing OrElse entry.Image Is Nothing Then Continue For
                If entry.ObjectWidth <= 0 OrElse entry.ObjectHeight <= 0 Then Continue For

                canvas.Save()
                If kind = "frame" AndAlso Math.Abs(renderAnnotation.RotationDegrees) <= 0.01F Then
                    ' DIE LEERE MITTE DES RAHMENS NICHT ZEICHNEN. Er deckt das ganze Bild, und jeder
                    ' Blit zeichnete seine durchsichtige Mitte mit (Diagnoseprotokoll: Blit 80 ms
                    ' bei 3840x2560 je Rahmenaenderung). Ausgespart wird nur, was im Bitmap
                    ' nachweislich durchsichtig ist (Entry.ClearInterior), das Ergebnis ist also gleich.
                    Dim hole = entry.ClearInterior()
                    If Not hole.IsEmpty Then
                        Dim dest = ObjectDestination(rect, entry.Image, entry.ObjectX, entry.ObjectY, entry.ObjectWidth, entry.ObjectHeight)
                        Dim sx = dest.Width / entry.Image.Width
                        Dim sy = dest.Height / entry.Image.Height
                        canvas.ClipRect(New SKRect(dest.Left + (hole.Left + 1) * sx, dest.Top + (hole.Top + 1) * sy,
                                                   dest.Left + (hole.Right - 1) * sx, dest.Top + (hole.Bottom - 1) * sy),
                                        SKClipOperation.Difference)
                    End If
                End If
                PlaceObject(canvas, entry.Image, renderAnnotation, rect, entry.ObjectX, entry.ObjectY, entry.ObjectWidth, entry.ObjectHeight)
                canvas.Restore()
                drawn += 1
            Next
            Return drawn
        End Function

        ''' <summary>Wohin die Bitmap eines Objekts kommt: ihre OBJEKTflaeche landet exakt auf dem
        ''' Rechteck, die Effektraender (Schatten/Gluehen) liegen aussen herum und ragen entsprechend
        ''' darueber hinaus.</summary>
        Private Shared Function ObjectDestination(rect As SKRect, image As SKImage, objectX As Integer, objectY As Integer,
                                                  objectWidth As Integer, objectHeight As Integer) As SKRect
            Dim scaleX = rect.Width / CSng(objectWidth)
            Dim scaleY = rect.Height / CSng(objectHeight)
            Return New SKRect(rect.Left - objectX * scaleX,
                              rect.Top - objectY * scaleY,
                              rect.Left - objectX * scaleX + image.Width * scaleX,
                              rect.Top - objectY * scaleY + image.Height * scaleY)
        End Function

        ''' <summary>Legt die ungedrehte Bitmap eines Objekts auf sein Rechteck und dreht sie um dessen
        ''' Mitte. Fuer die Anzeige und fuer den Bildrender (ImageProcessor.TryDrawAnnotationOnOwnLayer).
        '''
        ''' LINEAR abtasten: ohne Sampling zeichnet Skia das gedrehte Bild mit
        ''' Naechster-Nachbar-Abtastung, und jede Kante wird zur Treppe; unverdreht auf ganzen
        ''' Bildpunkten ist die Abbildung ohnehin 1:1.</summary>
        Friend Shared Sub PlaceObject(canvas As SKCanvas, image As SKImage, annotation As ImageAnnotation, rect As SKRect,
                                      objectX As Integer, objectY As Integer, objectWidth As Integer, objectHeight As Integer)
            Dim dest = ObjectDestination(rect, image, objectX, objectY, objectWidth, objectHeight)
            canvas.Save()
            If Math.Abs(annotation.RotationDegrees) > 0.01F Then canvas.RotateDegrees(annotation.RotationDegrees, rect.MidX, rect.MidY)
            Using paint As New SKPaint With {.IsAntialias = True}
                canvas.DrawImage(image, dest, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint)
            End Using
            canvas.Restore()
        End Sub

        ''' <summary>Der Teil des Objekts, der im Bild liegt, als Vieleck im Bezug des Objekt-Bitmaps
        ''' (ImageProcessor.ComputeOverlayExtent), oder Nothing, wenn es keinen braucht.
        '''
        ''' Lichter, Tiefen und Weiss eines Objekts waehlen ihre Kennlinie nach Median und Spitze des
        ''' Objekts. Der Bildrender rechnet es auf einer Ebene in Bildgroesse und sieht dabei nur den
        ''' Teil im Bild; dieser Weg hier sah das ganze Objekt. Lag der helle Teil eines Verlaufs
        ''' ausserhalb, wirkten die Regler in Vorschau und Ergebnis verschieden. Das Ergebnis gilt,
        ''' deshalb misst die Vorschau jetzt wie dort.
        '''
        ''' Nothing, wenn das Bitmap samt Effektrand (<paramref name="extent"/>, im Bezug des
        ''' Objektrechtecks) ganz im Bild liegt oder unbekannt ist: dann bleibt der Schluessel des
        ''' Zwischenspeichers ohne Lage, und Ziehen kostet nichts.
        '''
        ''' Die Ecken werden auf halbe Bildpunkte gerundet, und genau diese Punkte gehen in Schluessel
        ''' UND Maske. So gehoert zu einem Schluessel immer dieselbe Maske, auch an einer schraegen
        ''' Kante, und ein Ziehen um Bruchteile eines Bildpunkts rechnet nicht neu.</summary>
        Friend Shared Function ComputeMeasureClip(annotation As ImageAnnotation, rect As SKRect,
                                                   targetW As Integer, targetH As Integer,
                                                   sceneWidth As Integer, sceneHeight As Integer,
                                                   extent As SKRect) As SKPoint()
            If annotation Is Nothing OrElse extent.IsEmpty Then Return Nothing

            ' Dieselbe Abbildung, mit der DrawCachedAnnotations zeichnet: Objektrechteck auf rect,
            ' dann um dessen Mitte gedreht.
            Dim toScene = SKMatrix.CreateScaleTranslation(rect.Width / CSng(targetW), rect.Height / CSng(targetH), rect.Left, rect.Top)
            If Math.Abs(annotation.RotationDegrees) > 0.01F Then
                toScene = toScene.PostConcat(SKMatrix.CreateRotationDegrees(annotation.RotationDegrees, rect.MidX, rect.MidY))
            End If
            Dim corners = toScene.MapPoints({New SKPoint(extent.Left, extent.Top), New SKPoint(extent.Right, extent.Top),
                                             New SKPoint(extent.Right, extent.Bottom), New SKPoint(extent.Left, extent.Bottom)})
            Const Tolerance As Single = 0.5F
            If corners.All(Function(p) p.X >= -Tolerance AndAlso p.Y >= -Tolerance AndAlso
                                       p.X <= sceneWidth + Tolerance AndAlso p.Y <= sceneHeight + Tolerance) Then Return Nothing

            Dim toObject As SKMatrix
            If Not toScene.TryInvert(toObject) Then Return Nothing
            Return toObject.MapPoints({New SKPoint(0, 0), New SKPoint(sceneWidth, 0),
                                       New SKPoint(sceneWidth, sceneHeight), New SKPoint(0, sceneHeight)}).
                Select(Function(p) New SKPoint(CSng(Math.Round(p.X * 2.0F) / 2.0F), CSng(Math.Round(p.Y * 2.0F) / 2.0F))).
                ToArray()
        End Function

        ''' <summary>Waehlen die eigenen Anpassungen des Objekts ihre Kennlinie nach der Statistik
        ''' des Objekts (Lichter, Tiefen, Weiss)? Nur dann haengt sein
        ''' Aussehen daran, welcher Teil im Bild liegt.</summary>
        Friend Shared Function ReadsObjectStatistics(annotation As ImageAnnotation) As Boolean
            Return annotation IsNot Nothing AndAlso Not annotation.AdjustmentsHidden AndAlso
                   annotation.Adjustments IsNot Nothing AndAlso annotation.Adjustments.HasPixelAdjustments() AndAlso
                   annotation.Adjustments.ReadsImageStatistics()
        End Function

        ''' <summary>Konservative, klonfreie Sichtfenster-Prüfung für den Kompositor. Sie bildet
        ''' das Objekt-Rechteck mit genau derselben Crop-/Skalierungs-/Vierteldrehungs-Kette ab wie
        ''' TransformAnnotationForGeometry, verzichtet aber auf das Klonen von Annotation und
        ''' Pinsel-/Pfadlisten. Ein Quadrat über der halben Diagonale deckt jede lokale Drehung ab;
        ''' Effekt-Ränder werden großzügig dazugegeben. Im Zweifel True zurückgeben - fehlende
        ''' Optimierung ist harmlos, ein falsch übersprungenes Objekt wäre sichtbar kaputt.</summary>
        Private Shared Function CanAnnotationIntersectClip(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                            sceneWidth As Integer, sceneHeight As Integer,
                                                            clipRect As SKRectI) As Boolean
            If clipRect.IsEmpty OrElse annotation Is Nothing OrElse adj Is Nothing Then Return True
            If sceneWidth <= 0 OrElse sceneHeight <= 0 OrElse
               adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return True
            ' Die knappe Abkuerzung ueber Zuschnitt und Vierteldrehung weiter unten kennt keine
            ' geordnete Schrittfolge. Ein moeglicherweise sichtbares Objekt darf sie deshalb nicht
            ' wegwerfen; massgeblich ist der Renderer selbst mit
            ' ImageProcessor.TransformAnnotationForGeometry.
            If adj.GeometryOperations IsNot Nothing AndAlso adj.GeometryOperations.Count <> 0 Then Return True

            Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
            ' Im Kompositor liegen Pinsel zwar ohnehin nicht, Pfade und verankerte Wasserzeichen
            ' können aber außerhalb des Grundrechtecks zeichnen. Diese seltenen Fälle sicher ganz
            ' durchlassen statt eine zweite, fehleranfällige Pfadgeometrie einzuführen.
            If kind = "brush" OrElse kind = "eraser" OrElse
               Not String.IsNullOrWhiteSpace(annotation.PathPoints) OrElse
               Not String.IsNullOrWhiteSpace(annotation.TextPathKind) OrElse
               (kind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(annotation.Anchor)) Then Return True

            Dim crop = ImageProcessor.ComputeGeometryCropRect(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            If crop.Width <= 0 OrElse crop.Height <= 0 Then Return True
            If annotation.WidthPixels <= 0 OrElse annotation.HeightPixels <= 0 Then Return True

            Dim sourceRect = New SKRect(annotation.XPixels - crop.Left, annotation.YPixels - crop.Top,
                                        annotation.XPixels + annotation.WidthPixels - crop.Left,
                                        annotation.YPixels + annotation.HeightPixels - crop.Top)
            Dim mapped = ImageGeometryMapper.SourceObjectToDisplay(sourceRect, crop.Width, crop.Height,
                                                                     sceneWidth, sceneHeight,
                                                                     adj.RotationDegrees, adj.FlipHorizontal,
                                                                     adj.FlipVertical, annotation.RotationDegrees)
            Dim rect = mapped.Rect
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return True

            ' Lokale Rotation: Quadrat über der halben Diagonale enthält das gedrehte Rechteck für
            ' jeden Winkel (konservativer als die exakte, aber wesentlich teurere Bounds-Rechnung).
            Dim halfDiagonal = CSng(Math.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) * 0.5)
            rect = SKRect.Create(rect.MidX - halfDiagonal, rect.MidY - halfDiagonal,
                                 halfDiagonal * 2.0F, halfDiagonal * 2.0F)

            Dim objectSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
            Dim effectPad = Math.Max(8.0F, annotation.StrokeWidth * 3.0F)
            If annotation.ShadowEnabled Then
                Dim blur = objectSize * Math.Max(0.0F, Math.Min(100.0F, annotation.ShadowBlur)) / 100.0F * 0.075F
                Dim offset = Math.Max(Math.Abs(objectSize * annotation.ShadowOffsetXPercent / 100.0F),
                                      Math.Abs(objectSize * annotation.ShadowOffsetYPercent / 100.0F))
                Dim grow = Math.Max(0.0F, Math.Max(10.0F, Math.Min(400.0F, annotation.ShadowSizePercent)) / 100.0F - 1.0F) * objectSize * 0.5F
                effectPad = Math.Max(effectPad, blur * 3.0F + offset + grow + 8.0F)
            End If
            If annotation.GlowEnabled Then
                effectPad = Math.Max(effectPad, objectSize * Math.Max(0.0F, Math.Min(100.0F, annotation.GlowBlur)) / 100.0F * 1.8F + 8.0F)
            End If
            effectPad = Math.Max(effectPad, 24.0F) ' Objektanpassungen/Antialiasing: lieber etwas zu groß.
            effectPad += ImageProcessor.AnnotationBlurReach(annotation, objectSize + 2.0F * effectPad)
            rect = New SKRect(rect.Left - effectPad, rect.Top - effectPad, rect.Right + effectPad, rect.Bottom + effectPad)
            Return rect.Left < clipRect.Right AndAlso rect.Right > clipRect.Left AndAlso
                   rect.Top < clipRect.Bottom AndAlso rect.Bottom > clipRect.Top
        End Function
    End Class
End Namespace
