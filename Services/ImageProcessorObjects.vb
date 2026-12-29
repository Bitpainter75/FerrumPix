Imports System
Imports System.Buffers
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports System.Text.RegularExpressions
Imports System.Text.Json.Serialization
Imports System.Runtime.InteropServices
Imports QRCoder

' Das Zeichnen der Objekte auf der Buehne: die eigene Ebene je Objekt, Deckung und Schnittmaske,
' Effekte (Schatten, Schein, Kontur), die Objektverzerrung, alle Formen, SVG, Text und Textpfad.
' Eigener Zustand: der Schriftschnitt- und der Formpfad-Zwischenspeicher.
' Herausgeloest am 2026-08-06 aus ImageProcessor.vb, Zeile fuer Zeile unveraendert.
' Die Pinselstriche liegen daneben in ImageProcessorBrush.vb.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>Trägt das Objekt eigene Pixel-Anpassungen, und sind sie eingeschaltet? Nur dann
        ''' lohnt die eigene Ebene. AUSGESCHALTETE Anpassungen bleiben vollständig erhalten und werden
        ''' nur übersprungen - genau wie das Auge der Bildanpassungen es fürs ganze Bild tut. Die eine
        ''' Stelle dafür: jeder Renderweg fragt hier.</summary>
        Private Shared Function HasObjectAdjustments(annotation As ImageAnnotation) As Boolean
            Return annotation IsNot Nothing AndAlso Not annotation.AdjustmentsHidden AndAlso
                   annotation.Adjustments IsNot Nothing AndAlso annotation.Adjustments.HasPixelAdjustments()
        End Function

        ''' <summary>Zeichnet ein Objekt (samt Drehung, Spiegelung, Schatten/Glühen) auf die übergebene
        ''' Leinwand. Ausgelagert, weil dieselbe Zeichnung entweder direkt aufs Bild geht oder - wenn das
        ''' Objekt eigene Anpassungen trägt - zuerst auf eine eigene transparente Ebene.</summary>
        Private Shared Sub DrawAnnotationOnCanvas(canvas As SKCanvas, kind As String, renderAnnotation As ImageAnnotation,
                                                  rect As SKRect, sourceWidth As Integer, sourceHeight As Integer)
            Dim x = rect.Left
            Dim y = rect.Top
            Dim maxWidth = rect.Width
            Dim fontSize = Math.Max(8.0F, renderAnnotation.FontSizePixels)
            Dim alphaFactor = Clamp(renderAnnotation.Opacity, 0, 100) / 100.0F
            Dim fill = ApplyAlpha(ParseColor(renderAnnotation.FillColor, SKColors.White), alphaFactor)
            Dim stroke = ApplyAlpha(ParseColor(renderAnnotation.StrokeColor, SKColors.Black), alphaFactor)
            ' NULL HEISST KEINE KONTUR. Das Mindestmaß von einem Punkt gilt erst AB einer gewollten
            ' Kontur: es fängt den Fall ab, dass eine sehr dünne Kontur beim Verkleinern ganz
            ' verschwindet. Vorher galt es auch für die Null, und dann zeichnete ein Objekt mit
            ' ausdrücklich abgeschalteter Kontur trotzdem eine Haarlinie - beim freien Pfad, dessen
            ' ganze Erscheinung die Kontur ist, war das besonders sichtbar (Nutzerbefund:
            ' "ich habe die Kontur beim Pfad auf 0, dennoch wird eine Linie gezeichnet").
            Dim strokeWidth = If(renderAnnotation.StrokeWidth <= 0.0F, 0.0F,
                                 Math.Max(1.0F, renderAnnotation.StrokeWidth))

            canvas.Save()
            If Math.Abs(renderAnnotation.RotationDegrees) > 0.01F Then
                canvas.RotateDegrees(renderAnnotation.RotationDegrees, rect.MidX, rect.MidY)
            End If
            ' Spiegeln um die eigene Mitte - NACH der Drehung, damit „gedreht und gespiegelt" das Objekt
            ' nicht zusätzlich verschiebt. Schatten/Glühen und die Füllung folgen mit, weil alles Weitere
            ' auf derselben Leinwand-Transformation zeichnet.
            If renderAnnotation.FlipHorizontal OrElse renderAnnotation.FlipVertical Then
                canvas.Translate(rect.MidX, rect.MidY)
                canvas.Scale(If(renderAnnotation.FlipHorizontal, -1.0F, 1.0F),
                             If(renderAnnotation.FlipVertical, -1.0F, 1.0F))
                canvas.Translate(-rect.MidX, -rect.MidY)
            End If

            If renderAnnotation.HasOuterEffects() Then
                DrawAnnotationEffects(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor, sourceWidth, sourceHeight)
            End If
            DrawAnnotationShape(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
            ' Innenschatten und inneres Gluehen liegen AUF dem Objekt, also danach.
            If renderAnnotation.HasInnerEffects() Then
                DrawAnnotationEffects(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor, sourceWidth, sourceHeight, inner:=True)
            End If
            canvas.Restore()
        End Sub

        ''' <summary>Alles, was <see cref="ApplyAnnotations"/> aus dem Rezept liest und
        ''' <see cref="ComputeBaseKey"/> nicht nennt: die Ebenen samt Reihenfolge und Gruppen, die
        ''' Korrekturen in ihrem Stapel und der ausgeblendete Hintergrund. Beide zusammen bestimmen das
        ''' Bild aus <see cref="RenderDisplayImage"/>; die Masken der Ebenen stehen schon im
        ''' Basisschluessel. Leer ohne Ebenen und mit sichtbarem Hintergrund.
        '''
        ''' <para>Ausgenommen ist nur, was unten auf einen festen Wert gesetzt wird: reine Verwaltung ohne
        ''' Wirkung auf die Bildpunkte. Ein neues Feld steht damit von selbst im Schluessel.</para></summary>
        Friend Shared Function ComputeObjectStackKey(adj As ImageAdjustments) As String
            If adj Is Nothing Then Return ""
            Dim background = If(adj.BackgroundHidden, "hidden", "")
            If adj.Annotations Is Nothing OrElse adj.Annotations.Count = 0 Then Return background

            Dim stack As New ImageAdjustments()
            Dim files As New List(Of String)()
            For Each annotation In adj.Annotations
                If annotation Is Nothing Then Continue For
                Dim entry = annotation.Clone()
                entry.CustomName = ""
                entry.SourceFileName = ""
                entry.WatermarkPresetName = ""
                entry.IsLocked = False
                entry.IsPaintLayer = False
                entry.LockTransparentPixels = False
                stack.Annotations.Add(entry)
                ' Der Inhalt einer Bildebene liegt in ihrer Datei; der Pfad allein nennt ihn nicht.
                If Not String.IsNullOrEmpty(entry.ImagePath) Then files.Add(If(FileStamp.Read(entry.ImagePath)?.ToString(), "?"))
            Next
            For Each group In If(adj.AnnotationGroups, New List(Of AnnotationGroup)())
                If group Is Nothing Then Continue For
                Dim entry = group.Clone()
                entry.Name = ""
                entry.IsLocked = False
                entry.IsCollapsed = False
                stack.AnnotationGroups.Add(entry)
            Next
            For Each layer In If(adj.MaskedAdjustmentLayers, New List(Of MaskedAdjustmentLayer)())
                If layer Is Nothing OrElse String.IsNullOrEmpty(layer.StackAboveAnnotationId) Then Continue For
                Dim entry = layer.Clone()
                entry.Name = ""
                entry.IsLocked = False
                entry.FromPreset = False
                stack.MaskedAdjustmentLayers.Add(entry)
            Next
            Dim material = FpxService.SerializeAdjustments(stack) & "|" & String.Join(";", files)
            Dim hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material))
            Return background & ":" & Convert.ToHexString(hash)
        End Function

        ''' <summary>Messpunkt um das Zeichnen aller Objekte: der Teil der Vorschau nach der
        ''' Pixelkette, der noch ganz auf dem Prozessor rechnet. Ohne ihn war nicht zu sagen, ob
        ''' sich die Grafikkarte auch fuer die Objekte lohnt.</summary>
        Private Shared Function ApplyAnnotations(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            Return PerformanceTraceService.Measure("Objekte: alle zeichnen", Function() ApplyAnnotationsCore(source, adj))
        End Function

        ''' <summary>Dieselben Objekte wie im Bild, ueber ein schon fertig gerechnetes Foto gelegt
        ''' (Ausgabe der Geometriekette, in beliebiger Groesse). Fuer die Werkzeugvorschauen, die auf
        ''' dem Foto ohne Objekte rechnen. Das Ergebnis kann <paramref name="source"/> selbst sein,
        ''' wenn es nichts zu zeichnen gibt.</summary>
        Friend Shared Function ApplyAnnotationsForPreview(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing Then Return source
            Return ApplyAnnotations(source, adj)
        End Function

        Private Shared Function ApplyAnnotationsCore(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            ' ARBEITSBILD-Umbau (Stufe D): Pinsel-/Radiererstriche sind ins Arbeitsbild eingebacken
            ' und laufen nicht mehr hier durch - hier rendern nur noch die Z-Order-Objekte.
            ' Ohne Objekte UND mit sichtbarem Hintergrund gibt es nichts zu tun. Ist der Hintergrund
            ' ausgeblendet, muss aber selbst ohne Objekte ein transparentes Bild herauskommen.
            Dim hasObjects = adj.Annotations IsNot Nothing AndAlso adj.Annotations.Count > 0
            If Not adj.BackgroundHidden AndAlso Not hasObjects Then Return source

            Dim result As SKBitmap
            If adj.BackgroundHidden Then
                ' Hintergrund-Ebene aus: die Objekte schweben auf dem GRUND DES DOKUMENTS - der
                ' Hintergrundfarbe aus der Bildgrößen-Gruppe, ab Werk durchsichtig (im Editor das
                ' Schachbrett, gespeichert ein durchsichtiges PNG). Die teure Basis-Pipeline lief zwar,
                ' wird hier aber verworfen - das ist der Preis fürs saubere Ein-/Ausschalten über einen
                ' einzigen Schalter.
                '
                ' Die Farbe MUSS hier noch einmal aufgelegt werden: sie kommt in der Basis-Kette unter
                ' das Bild (ApplyDocumentBackground, gleich nach der Leinwandgröße), und genau diese
                ' Basis wird hier weggeworfen. Ohne das war der Grund nach dem Ausblenden immer
                ' durchsichtig, auch wenn im Werkzeug eine Farbe stand (Nutzerbefund).
                result = New SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul)
                Using clearCanvas = New SKCanvas(result)
                    clearCanvas.Clear(DocumentBackgroundColor(adj))
                End Using
            Else
                result = CloneBitmapForAnnotationComposite(source)
            End If
            ' Haengt an der Quelle ein tiefes Bild (Ausgabe in 16 Bit, ImageProcessorDeep.vb), bekommt
            ' das Komposit seinen Begleiter in derselben Form: vormultipliziert, mit dem Bild oder
            ' der Hintergrundfarbe als Grund. Alles, was unten auf result gezeichnet wird, wird
            ' danach auch auf ihn gezeichnet (DrawAnnotationsOnDeep).
            AttachDeep(result, DeepForAnnotationComposite(DeepOf(source), adj))

            If Not hasObjects Then Return result

            ' Korrekturebenen, die IN den Objektstapel einsortiert sind, wirken auf alles, was unter
            ' ihnen liegt. Dafür werden die Objekte der Reihe nach gezeichnet und nach jedem Objekt die
            ' dort eingehängten Korrekturen auf das bisherige Komposit angewendet. Ohne solche Ebenen
            ' (Normalfall) bleibt es bei EINEM Aufruf über alle Objekte - kein Mehraufwand.
            Dim stacked = If(adj.MaskedAdjustmentLayers, New System.Collections.Generic.List(Of MaskedAdjustmentLayer)()).
                Where(Function(l) l IsNot Nothing AndAlso Not String.IsNullOrEmpty(l.StackAboveAnnotationId)).ToList()
            Dim hasRenderStepGroup = HasRenderStepGroupMember(adj)
            If stacked.Count = 0 AndAlso Not hasRenderStepGroup Then
                If TryDrawDeepLeading(result, adj, source.Width, source.Height, adj.Annotations) Then Return result
                Using canvas = New SKCanvas(result)
                    NoteRasterTarget(canvas, result)
                    DrawAnnotationsOnCanvas(canvas, adj, source.Width, source.Height, 0, 0, source.Width, source.Height, adj.Annotations)
                End Using
                DrawAnnotationsOnDeep(result, adj, source.Width, source.Height, adj.Annotations)
                Return result
            End If

            ' FARBTYP: das Objekt-Komposit ist Rgba8888, die Masken-Komposition rechnet aber in
            ' Bgra8888 (TryBorrowBgraBuffer) und fiele sonst STILL auf die Baseline zurück - die
            ' Korrektur wäre wirkungslos.
            '
            ' Umgewandelt wird EINMAL für den ganzen Durchlauf statt zweimal je Korrektur: vorher
            ' kostete jede eingehängte Korrektur drei Vollkopien des Bildes (hin, Klon in
            ' ApplyMaskedAdjustmentLayers, zurück) - bei 24 MP rund 300 MB Speicherverkehr pro
            ' Korrektur und Frame. Jetzt bleibt es bei einer Umwandlung am Anfang, einer am Ende und
            ' dem unvermeidbaren Klon je Korrektur.
            Dim targetColorType = result.ColorType
            If targetColorType <> SKColorType.Bgra8888 Then
                Dim converted = ConvertBitmapToColorType(result, SKColorType.Bgra8888)
                MoveDeep(result, converted)
                result = ReplaceBitmap(result, converted)
            End If

            Dim index = 0
            While index < adj.Annotations.Count
                Dim annotation = adj.Annotations(index)
                Dim chain = RenderStepChainFor(adj, annotation)
                If chain.Count = 0 Then
                    Dim oneObject = New System.Collections.Generic.List(Of ImageAnnotation) From {annotation}
                    If Not TryDrawDeepLeading(result, adj, source.Width, source.Height, oneObject) Then
                        Using canvas = New SKCanvas(result)
                            NoteRasterTarget(canvas, result)
                            DrawAnnotationsOnCanvas(canvas, adj, source.Width, source.Height, 0, 0, source.Width, source.Height, oneObject)
                        End Using
                        DrawAnnotationsOnDeep(result, adj, source.Width, source.Height, oneObject)
                    End If
                    If stacked.Any(Function(l) String.Equals(l.StackAboveAnnotationId, annotation.Id, StringComparison.Ordinal)) Then
                        ' KEIN Using um das Ergebnis: es WIRD das neue Komposit (ReplaceBitmap gibt das
                        ' alte frei). Ein Using würde genau das Bitmap freigeben, mit dem weitergezeichnet
                        ' wird.
                        Dim corrected = ApplyMaskedAdjustmentLayers(result, adj, source.Width, source.Height, annotation.Id)
                        If corrected IsNot Nothing Then result = ReplaceBitmap(result, corrected)
                    End If
                    index += 1
                    Continue While
                End If

                ' DIE GRUPPE ALS RENDERSCHRITT, und zwar in beliebiger Verschachtelung: die ÄUSSERSTE
                ' Gruppe der Kette öffnet eine Ebene, jede Untergruppe darin eine weitere. Der Lauf
                ' rechnet sich selbst rekursiv (siehe DrawGroupRun).
                Dim groupX = 0, groupY = 0
                Dim groupLayer = DrawGroupRun(adj, source, stacked, chain(0), index, groupX, groupY)
                If groupLayer IsNot Nothing Then
                    ' Die Gruppe wird als fertige Ebene in das Komposit gemischt, an Ort und Stelle,
                    ' und ebenso in sein tiefes Bild (CompositeGroupLayer).
                    Try
                        ' Das Ziel ist hier das ganze Bild, seine Ecke also 0/0.
                        CompositeGroupLayer(result, 0, 0, groupLayer, groupX, groupY, chain(0), adj,
                                            source.Width, source.Height)
                    Finally
                        groupLayer.Dispose()
                    End Try
                End If
            End While

            If result.ColorType <> targetColorType Then
                Dim converted = ConvertBitmapToColorType(result, targetColorType)
                MoveDeep(result, converted)
                result = ReplaceBitmap(result, converted)
            End If
            Return result
        End Function

        ''' <summary>Die Kette der WIRKSAMEN Gruppen eines Objekts, von außen nach innen. Leer heißt
        ''' Durchgriff: das Objekt wird einzeln gezeichnet, wie eh und je.
        '''
        ''' Gruppen im Durchgriff (volle Deckkraft, Normal, keine Maske) fallen aus der Kette heraus -
        ''' sie öffnen keine Ebene, und eine Untergruppe darin gehört damit unmittelbar in die nächste
        ''' wirksame Gruppe darüber.</summary>
        Friend Shared Function RenderStepChainFor(adj As ImageAdjustments, annotation As ImageAnnotation) As List(Of AnnotationGroup)
            If adj Is Nothing OrElse annotation Is Nothing OrElse String.IsNullOrEmpty(annotation.GroupId) Then
                Return New List(Of AnnotationGroup)()
            End If
            Return adj.GroupChainOf(annotation.GroupId).Where(Function(g) g.IsRenderStep()).ToList()
        End Function

        ''' <summary>Die äußerste wirksame Gruppe eines Objekts - oder Nothing.</summary>
        Friend Shared Function RenderStepGroupFor(adj As ImageAdjustments, annotation As ImageAnnotation) As AnnotationGroup
            Dim chain = RenderStepChainFor(adj, annotation)
            Return If(chain.Count = 0, Nothing, chain(0))
        End Function

        ''' <summary>Zeichnet einen zusammenhängenden Lauf von Objekten, die alle in
        ''' <paramref name="group"/> liegen, auf EINE durchsichtige Ebene und gibt sie zurück.
        ''' <paramref name="index"/> steht danach hinter dem letzten verarbeiteten Objekt.
        '''
        ''' Trifft der Lauf auf ein Objekt, das zusätzlich in einer UNTERgruppe liegt, ruft er sich
        ''' für diese selbst auf und komponiert deren fertige Ebene mit ihrer Deckkraft, Mischmethode
        ''' und Maske ein. So entsteht die Verschachtelung ohne einen zweiten Weg.</summary>
        Private Shared Function DrawGroupRun(adj As ImageAdjustments, source As SKBitmap,
                                             stacked As List(Of MaskedAdjustmentLayer),
                                             group As AnnotationGroup, ByRef index As Integer,
                                             ByRef originX As Integer, ByRef originY As Integer,
                                             Optional subset As ICollection(Of ImageAnnotation) = Nothing) As SKBitmap
            ' WIE GROSS MUSS DIE EBENE SEIN? Ein Vorlauf ohne zu zeichnen beantwortet das: er geht
            ' denselben Weg wie die Schleife darunter und sammelt die Rechtecke ein.
            '
            ' DAS IST KEINE FEINHEIT. Eine Gruppenebene in voller Bildgroesse kostet bei 45
            ' Megapixeln rund 180 MiB, und verschachtelte Gruppen legen je Stufe eine weitere an.
            ' Gezeichnet wird darauf aber nur die Flaeche der Mitglieder.
            Dim bounds = ComputeGroupRunBounds(adj, source, stacked, group, index, subset)
            ' Mit einer TEILMENGE kann ein Lauf ganz ohne Ziel sein: dann nur ueberspringen, statt
            ' eine leere Ebene in voller Bildgroesse anzulegen.
            If subset IsNot Nothing AndAlso bounds.Rect.IsEmpty Then
                While index < adj.Annotations.Count AndAlso
                      RenderStepChainFor(adj, adj.Annotations(index)).Any(Function(g) Object.ReferenceEquals(g, group))
                    index += 1
                End While
                Return Nothing
            End If
            ' MIT EINER EINGEHAENGTEN KORREKTUR BLEIBT ES BEI VOLLER GROESSE: die Korrekturebenen
            ' rechnen in Bildkoordinaten und kennen keinen Versatz - auf einem zugeschnittenen
            ' Traeger saesse ihre Maske falsch. Der Regelfall ohne Korrektur bekommt den Zuschnitt.
            Dim rect = bounds.Rect
            If bounds.HasStackedAdjustment OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then
                rect = New SKRectI(0, 0, source.Width, source.Height)
            End If
            originX = rect.Left
            originY = rect.Top

            Dim layer = New SKBitmap(rect.Width, rect.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Using layerCanvas = New SKCanvas(layer)
                layerCanvas.Clear(SKColors.Transparent)
            End Using

            While index < adj.Annotations.Count
                Dim current = adj.Annotations(index)
                Dim chain = RenderStepChainFor(adj, current)
                Dim position = chain.FindIndex(Function(g) Object.ReferenceEquals(g, group))
                ' Gehört das Objekt gar nicht (mehr) zu dieser Gruppe, ist der Lauf hier zu Ende.
                If position < 0 Then Exit While

                If position = chain.Count - 1 Then
                    ' Unmittelbares Mitglied: auf diese Ebene zeichnen - mit einer Teilmenge nur,
                    ' wenn es dazugehoert.
                    If subset Is Nothing OrElse subset.Contains(current) Then
                        Using layerCanvas = New SKCanvas(layer)
                            NoteRasterTarget(layerCanvas, layer)
                            DrawAnnotationsOnCanvas(layerCanvas, adj, source.Width, source.Height,
                                                    originX, originY, layer.Width, layer.Height,
                                                    New System.Collections.Generic.List(Of ImageAnnotation) From {current})
                        End Using
                    End If
                    ' EINE KORREKTUR IN DER GRUPPE BLEIBT IN DER GRUPPE. Genau das ist der zweite
                    ' Teil des Renderschritts: sie sieht nur, was die Gruppe bisher gezeichnet hat,
                    ' und nicht das Bild darunter.
                    If stacked.Any(Function(l) String.Equals(l.StackAboveAnnotationId, current.Id, StringComparison.Ordinal)) Then
                        Dim corrected = ApplyMaskedAdjustmentLayers(layer, adj, source.Width, source.Height, current.Id)
                        If corrected IsNot Nothing Then layer = ReplaceBitmap(layer, corrected)
                    End If
                    index += 1
                Else
                    ' Es liegt tiefer: die nächste Gruppe der Kette bekommt eine eigene Ebene.
                    Dim child = chain(position + 1)
                    Dim childX = 0, childY = 0
                    Dim childLayer = DrawGroupRun(adj, source, stacked, child, index, childX, childY, subset)
                    If childLayer IsNot Nothing Then
                        Try
                            CompositeGroupLayer(layer, originX, originY, childLayer, childX, childY,
                                                child, adj, source.Width, source.Height)
                        Finally
                            childLayer.Dispose()
                        End Try
                    End If
                End If
            End While
            Return layer
        End Function

        ''' <summary>Der Vorlauf zu <see cref="DrawGroupRun"/>: wie weit reicht der Lauf, welche
        ''' Flaeche nimmt er ein, und haengt an einem seiner Objekte eine Korrektur?
        '''
        ''' Er geht genau denselben Weg wie die Schleife dort (Abbruch, sobald ein Objekt nicht mehr
        ''' zu dieser Gruppe gehoert) und zaehlt die Objekte der UNTERgruppen mit - deren Ebenen
        ''' landen ja in dieser. <paramref name="startIndex"/> wird nicht veraendert.</summary>
        Private Shared Function ComputeGroupRunBounds(adj As ImageAdjustments, source As SKBitmap,
                                                      stacked As List(Of MaskedAdjustmentLayer),
                                                      group As AnnotationGroup, startIndex As Integer,
                                                      Optional subset As ICollection(Of ImageAnnotation) = Nothing) _
                                                      As (Rect As SKRectI, HasStackedAdjustment As Boolean)
            Dim union = SKRectI.Empty
            Dim hasStacked = False
            Dim scan = startIndex
            While scan < adj.Annotations.Count
                Dim current = adj.Annotations(scan)
                If Not RenderStepChainFor(adj, current).Any(Function(g) Object.ReferenceEquals(g, group)) Then Exit While
                ' Nur was wirklich gezeichnet wird, spannt die Ebene auf. Die Sichtbarkeit geht
                ' ueber denselben Chokepoint wie beim Zeichnen, sonst spannte ein ausgeblendetes
                ' Objekt die Ebene weiter auf, als sie sein muss.
                If adj.IsAnnotationRenderVisible(current) AndAlso (subset Is Nothing OrElse subset.Contains(current)) Then
                    Dim rendered = TransformAnnotationForGeometry(current, adj, source.Width, source.Height)
                    If rendered IsNot Nothing Then
                        Dim rect = ComputeAnnotationDirtyRectCore(source.Width, source.Height, rendered)
                        If rect.Width > 0 AndAlso rect.Height > 0 Then
                            union = If(union.IsEmpty, rect, SKRectI.Union(union, rect))
                        End If
                    End If
                End If
                If stacked IsNot Nothing AndAlso
                   stacked.Any(Function(l) String.Equals(l.StackAboveAnnotationId, current.Id, StringComparison.Ordinal)) Then
                    hasStacked = True
                End If
                scan += 1
            End While
            If Not union.IsEmpty Then
                union = SKRectI.Intersect(union, New SKRectI(0, 0, source.Width, source.Height))
            End If
            Return (union, hasStacked)
        End Function

        ''' <summary>Legt die fertige Ebene einer Gruppe ins Ziel: erst ihre MASKE darauf, dann mit
        ''' Deckkraft und Mischmethode der Gruppe hinein.</summary>
        ''' <param name="targetX">Ecke des ZIELS im Bildraum - bei einer Gruppe in einer Gruppe ist
        ''' das Ziel selbst zugeschnitten.</param>
        ''' <param name="layerX">Ecke der Gruppenebene im Bildraum.</param>
        Private Shared Sub CompositeGroupLayer(target As SKBitmap, targetX As Integer, targetY As Integer,
                                               groupLayer As SKBitmap, layerX As Integer, layerY As Integer,
                                               group As AnnotationGroup, adj As ImageAdjustments,
                                               width As Integer, height As Integer)
            If target Is Nothing OrElse groupLayer Is Nothing OrElse group Is Nothing Then Return
            ' DIE MASKE DER GRUPPE liegt auf der fertigen Gruppenebene - sie deckt damit alles ab,
            ' was die Gruppe gezeichnet hat, statt jedes Mitglied einzeln. Genau dafür gibt es die
            ' Ebene; ohne sie liesse sich eine Gruppenmaske nur als Kopie an jedes Mitglied
            ' verteilen, und an den Überlappungen sähe man es.
            If Not String.IsNullOrEmpty(group.MaskId) AndAlso adj.Masks IsNot Nothing Then
                Dim groupMask = adj.Masks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso
                                                            String.Equals(m.Id, group.MaskId, StringComparison.Ordinal))
                ' Waehrend eines Zuges FOLGT die Maske der Gruppe live - siehe AnnotationGroup.MaskFollow.
                Dim follow As SKMatrix
                Dim coverage = If(TryGroupMaskFollowMatrix(group, adj, width, height, follow),
                                  GetFollowedMaskCoverage(groupMask, adj, width, height, follow),
                                  GetAnnotationMaskCoverage(groupMask, adj, width, height))
                ' Die Deckung steht in BILDgroesse, die Ebene kann zugeschnitten sein - deshalb ihre
                ' Ecke mitgeben, sonst laege die Maske um den Zuschnitt verschoben.
                If coverage IsNot Nothing Then ApplyCoverageToLayer(groupLayer, layerX, layerY, coverage, width, height)
            End If
            Dim alpha = CByte(Math.Max(0, Math.Min(255, Math.Round(Clamp(CSng(group.Opacity), 0, 100) / 100.0 * 255.0))))
            Using paint = New SKPaint With {
                .BlendMode = ResolveAnnotationBlendMode(group.BlendMode),
                .IsAntialias = True,
                .Color = New SKColor(255, 255, 255, alpha)}
                ApplyCustomAnnotationBlender(paint, group.BlendMode)
                ' Bei einer Mischmethode mit Sprungstellen kommt die Ebene nur in das tiefe Bild, und
                ' das 8-Bit-Bild folgt ihm. Gelingt das nicht, ist das tiefe Bild beendet.
                If DeepLeadsSteepBlends AndAlso IsSteepBlendMode(group.BlendMode) AndAlso DeepOf(target) IsNot Nothing Then
                    DrawGroupLayerOnDeep(target, groupLayer, layerX - targetX, layerY - targetY, paint)
                    If FollowDeep(target) Then Return
                End If
                Using canvas = New SKCanvas(target)
                    NoteRasterTarget(canvas, target)
                    DrawLayerBitmap(canvas, groupLayer, layerX - targetX, layerY - targetY, paint)
                End Using
                DrawGroupLayerOnDeep(target, groupLayer, layerX - targetX, layerY - targetY, paint)
            End Using
        End Sub

        ''' <summary>Haengt am Ziel ein tiefes Bild (Ausgabe in 16 Bit), kommt dieselbe Ebene mit
        ''' derselben Mischung auch dort hinein. Die Ebene selbst ist so fein wie ihre Objekte, das
        ''' Foto darunter bleibt tief. Scheitert das, endet das tiefe Bild.</summary>
        Private Shared Sub DrawGroupLayerOnDeep(target As SKBitmap, groupLayer As SKBitmap, x As Integer, y As Integer, paint As SKPaint)
            Dim deepTarget = DeepOf(target)
            If deepTarget Is Nothing Then Return
            Try
                Using deepCanvas = New SKCanvas(deepTarget)
                    If DeepBlendOnAllCores Then NoteRasterTarget(deepCanvas, deepTarget)
                    DrawLayerBitmap(deepCanvas, groupLayer, x, y, paint)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.Deep", ex)
                DropDeep(target)
            End Try
        End Sub

        ''' <summary>Zeichnet NUR die Objekte aus <paramref name="subset"/> auf das Ziel, aber mit
        ''' allem, was der volle Renderweg ihnen mitgibt: Gruppen-Deckkraft, Gruppen-Mischmethode und
        ''' Gruppenmaske, auch verschachtelt (<see cref="DrawGroupRun"/>), dazu Schnittmasken gegen
        ''' den GANZEN Stapel von <paramref name="adj"/>. Wer die Objekte nur ueber
        ''' <see cref="DrawAnnotationsOnCanvas"/> zeichnet, verliert die Gruppenwirkung - sie
        ''' entsteht ausschliesslich im Gruppenweg.
        '''
        ''' Eingehaengte Korrekturebenen wirken hier NICHT: sie bleiben Ebenen und werden nicht mit
        ''' eingebacken. Gedacht fuer "Auf Hintergrundebene reduzieren".</summary>
        ''' <param name="target">Bgra8888, Premul; ein Ausschnitt des Bildes ab
        ''' <paramref name="targetX"/>/<paramref name="targetY"/>.</param>
        ''' <param name="sizeSource">Ein Bild in Quellgroesse; gebraucht wird nur seine Groesse.</param>
        Friend Shared Sub DrawAnnotationSubsetWithGroups(target As SKBitmap, targetX As Integer, targetY As Integer,
                                                         adj As ImageAdjustments, sizeSource As SKBitmap,
                                                         subset As ICollection(Of ImageAnnotation))
            If target Is Nothing OrElse adj Is Nothing OrElse adj.Annotations Is Nothing OrElse
               sizeSource Is Nothing OrElse subset Is Nothing OrElse subset.Count = 0 Then Return
            Dim noCorrections As New System.Collections.Generic.List(Of MaskedAdjustmentLayer)()
            Dim index = 0
            While index < adj.Annotations.Count
                Dim annotation = adj.Annotations(index)
                Dim chain = RenderStepChainFor(adj, annotation)
                If chain.Count = 0 Then
                    If subset.Contains(annotation) Then
                        Using canvas = New SKCanvas(target)
                            NoteRasterTarget(canvas, target)
                            DrawAnnotationsOnCanvas(canvas, adj, sizeSource.Width, sizeSource.Height,
                                                    targetX, targetY, target.Width, target.Height,
                                                    New System.Collections.Generic.List(Of ImageAnnotation) From {annotation})
                        End Using
                    End If
                    index += 1
                    Continue While
                End If
                Dim groupX = 0, groupY = 0
                Dim groupLayer = DrawGroupRun(adj, sizeSource, noCorrections, chain(0), index, groupX, groupY, subset)
                If groupLayer IsNot Nothing Then
                    Try
                        CompositeGroupLayer(target, targetX, targetY, groupLayer, groupX, groupY, chain(0), adj,
                                            sizeSource.Width, sizeSource.Height)
                    Finally
                        groupLayer.Dispose()
                    End Try
                End If
            End While
        End Sub

        ''' <summary>Gibt es ueberhaupt ein Objekt in einer wirksamen Gruppe? Die Frage entscheidet,
        ''' ob der teure Weg ueber Einzelzeichnungen noetig ist - ohne sie bleibt es beim EINEN
        ''' Aufruf ueber alle Objekte.</summary>
        Private Shared Function HasRenderStepGroupMember(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.Annotations Is Nothing Then Return False
            For Each a In adj.Annotations
                If RenderStepGroupFor(adj, a) IsNot Nothing Then Return True
            Next
            Return False
        End Function

        ''' <summary>Das Objekt, auf dessen Deckung eine Schnittmaske sich bezieht: das naechste
        ''' SICHTBARE darunter, das nicht selbst beschraenkt ist. Mehrere beschraenkte Objekte
        ''' uebereinander teilen sich damit dieselbe Basis. Nothing = keine Basis vorhanden; der
        ''' Schalter bleibt dann wirkungslos, statt das Objekt verschwinden zu lassen.</summary>
        Private Shared Function FindClipBase(adj As ImageAdjustments, annotations As IReadOnlyList(Of ImageAnnotation),
                                             annotation As ImageAnnotation) As ImageAnnotation
            If annotations Is Nothing Then Return Nothing
            Dim index = -1
            For i = 0 To annotations.Count - 1
                If Object.ReferenceEquals(annotations(i), annotation) Then
                    index = i
                    Exit For
                End If
            Next
            If index <= 0 Then Return Nothing
            For i = index - 1 To 0 Step -1
                Dim candidate = annotations(i)
                If candidate Is Nothing OrElse Not adj.IsAnnotationRenderVisible(candidate) Then Continue For
                If candidate.ClipToLayerBelow Then Continue For
                Return candidate
            Next
            Return Nothing
        End Function

        ''' <summary>Deckung der Basis einer Schnittmaske im Gitter des Aufrufers (layerWidth mal
        ''' layerHeight ab offsetX/offsetY), ein Byte je Pixel.
        '''
        ''' Die Basis wird dafuer ein ZWEITES Mal gezeichnet. Das ist bewusst: ihre eigene Zeichnung
        ''' geht in das Komposit und ist dort nicht mehr von dem zu trennen, was schon darunter lag -
        ''' aus dem fertigen Bild laesst sich ihre Deckung nicht zurueckgewinnen.</summary>
        Private Shared Function BuildClipBaseCoverage(adj As ImageAdjustments, baseAnnotation As ImageAnnotation,
                                                      sourceWidth As Integer, sourceHeight As Integer,
                                                      offsetX As Integer, offsetY As Integer,
                                                      layerWidth As Integer, layerHeight As Integer) As Byte()
            Dim renderAnnotation = TransformAnnotationForGeometry(baseAnnotation, adj, sourceWidth, sourceHeight)
            If renderAnnotation Is Nothing Then Return Nothing
            Dim kind = If(renderAnnotation.Kind, "Text").Trim().ToLowerInvariant()
            ' Pinsel und Radiergummi haben keine freistehende Objektflaeche - ihre Striche liegen im
            ' Bildraum, und als Basis einer Schnittmaske taugen sie deshalb nicht.
            If IsPaintKind(kind) Then Return Nothing
            Dim rect = ComputeAnnotationRect(sourceWidth, sourceHeight, kind, renderAnnotation)
            Dim vx = offsetX, vy = offsetY
            Dim layer = RenderAnnotationToLayer(baseAnnotation, renderAnnotation, kind, rect,
                                                sourceWidth, sourceHeight, layerWidth, layerHeight, vx, vy, adj)
            If layer Is Nothing Then Return Nothing
            Try
                Dim coverage = New Byte(layerWidth * layerHeight - 1) {}
                Dim stride = layer.RowBytes
                Dim raw = New Byte(stride * layer.Height - 1) {}
                Marshal.Copy(layer.GetPixels(), raw, 0, raw.Length)
                Dim shiftX = vx - offsetX, shiftY = vy - offsetY
                For y = 0 To layer.Height - 1
                    Dim ty = shiftY + y
                    If ty < 0 OrElse ty >= layerHeight Then Continue For
                    Dim rowIn = y * stride, rowOut = ty * layerWidth
                    For x = 0 To layer.Width - 1
                        Dim tx = shiftX + x
                        If tx < 0 OrElse tx >= layerWidth Then Continue For
                        coverage(rowOut + tx) = raw(rowIn + x * 4 + 3)
                    Next
                Next
                ' DIE EBENENMASKE DER BASIS GEHÖRT ZU IHRER DECKUNG. Was sie verbirgt, ist nicht
                ' sichtbar, und darauf darf weder ein beschränktes Objekt noch eine beschränkte
                ' Korrektur wirken. Ohne das veränderte eine Korrektur über einer halb maskierten
                ' Ebene das Foto hinter der verborgenen Hälfte.
                Dim mask = LayerMaskCoverage(adj, baseAnnotation, sourceWidth, sourceHeight,
                                             offsetX, offsetY, layerWidth, layerHeight)
                If mask IsNot Nothing Then
                    For i = 0 To coverage.Length - 1
                        coverage(i) = CByte(CInt(coverage(i)) * CInt(mask(i)) \ 255)
                    Next
                End If
                ' IST DIE BASIS SELBST BESCHRÄNKT, gehört auch das dazu: sichtbar ist sie nur, wo IHRE
                ' Basis deckt. Ein beschränktes Objekt kommt hier nie an (FindClipBase überspringt
                ' beschränkte), wohl aber eine Korrektur - sie nimmt ihren Anker direkt. Ohne das
                ' wirkte sie dort, wo der Anker wegen seiner Schnittmaske unsichtbar ist. Die Basis
                ' der Basis ist nach FindClipBase nie beschränkt, tiefer geht es
                ' also nicht. Ohne Basis bleibt die Beschränkung des Ankers wirkungslos, wie im Renderer.
                If baseAnnotation.ClipToLayerBelow Then
                    Dim baseOfBase = FindClipBase(adj, adj.Annotations, baseAnnotation)
                    If baseOfBase IsNot Nothing AndAlso Not baseOfBase.ClipToLayerBelow Then
                        Dim clip = BuildClipBaseCoverage(adj, baseOfBase, sourceWidth, sourceHeight,
                                                         offsetX, offsetY, layerWidth, layerHeight)
                        If clip IsNot Nothing Then
                            For i = 0 To coverage.Length - 1
                                coverage(i) = CByte(CInt(coverage(i)) * CInt(clip(i)) \ 255)
                            Next
                        End If
                    End If
                End If
                Return coverage
            Finally
                layer.Dispose()
            End Try
        End Function

        ''' <summary>Die EBENENMASKE eines Objekts im Gitter des Aufrufers, ein Byte je Pixel, oder
        ''' Nothing, wenn es keine trägt. Im Vollrender kommt das Raster des Maskenspeichers selbst
        ''' zurück: es wird nur GELESEN, wer es verändern will, braucht eine eigene Abschrift.</summary>
        Private Shared Function LayerMaskCoverage(adj As ImageAdjustments, annotation As ImageAnnotation,
                                                  sourceWidth As Integer, sourceHeight As Integer,
                                                  offsetX As Integer, offsetY As Integer,
                                                  layerWidth As Integer, layerHeight As Integer) As Byte()
            If String.IsNullOrEmpty(annotation.MaskId) OrElse adj.Masks Is Nothing Then Return Nothing
            Dim maskData = adj.Masks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso
                                                        String.Equals(m.Id, annotation.MaskId, StringComparison.Ordinal))
            ' Waehrend eines Zuges FOLGT die Maske der Ebene live - siehe MaskAnchor.
            Dim follow As SKMatrix
            Dim full = If(TryMaskFollowMatrix(annotation, adj, sourceWidth, sourceHeight, follow),
                          GetFollowedMaskCoverage(maskData, adj, sourceWidth, sourceHeight, follow),
                          GetAnnotationMaskCoverage(maskData, adj, sourceWidth, sourceHeight))
            If full Is Nothing Then Return Nothing
            ' Vollrender: das Raster passt schon.
            If offsetX = 0 AndAlso offsetY = 0 AndAlso layerWidth = sourceWidth AndAlso layerHeight = sourceHeight Then Return full
            Dim result = New Byte(layerWidth * layerHeight - 1) {}
            For y = 0 To layerHeight - 1
                Dim sy = offsetY + y
                If sy < 0 OrElse sy >= sourceHeight Then Continue For
                Dim copyLeft = Math.Max(0, -offsetX)
                Dim copyCount = Math.Min(layerWidth - copyLeft, sourceWidth - (offsetX + copyLeft))
                If copyCount <= 0 Then Continue For
                Array.Copy(full, sy * sourceWidth + offsetX + copyLeft,
                           result, y * layerWidth + copyLeft, copyCount)
            Next
            Return result
        End Function

        ''' <summary>Die Deckung, mit der ein Objekt gezeichnet wird: seine Ebenenmaske, seine
        ''' Schnittmaske, oder das Produkt aus beidem. Nothing heisst volle Deckung - der Normalfall,
        ''' und dann kostet die Sache keinen einzigen Rechenschritt.</summary>
        Private Shared Function BuildAnnotationCoverage(adj As ImageAdjustments, annotation As ImageAnnotation,
                                                        annotations As IReadOnlyList(Of ImageAnnotation),
                                                        sourceWidth As Integer, sourceHeight As Integer,
                                                        offsetX As Integer, offsetY As Integer,
                                                        layerWidth As Integer, layerHeight As Integer,
                                                        clipCache As Dictionary(Of String, Byte())) As Byte()
            If Not UsesLayerCoverage(annotation) Then Return Nothing

            Dim result = LayerMaskCoverage(adj, annotation, sourceWidth, sourceHeight,
                                           offsetX, offsetY, layerWidth, layerHeight)

            If annotation.ClipToLayerBelow Then
                Dim baseAnnotation = FindClipBase(adj, annotations, annotation)
                If baseAnnotation IsNot Nothing Then
                    Dim baseKey = baseAnnotation.Id
                    Dim clip As Byte() = Nothing
                    If clipCache Is Nothing OrElse Not clipCache.TryGetValue(baseKey, clip) Then
                        clip = BuildClipBaseCoverage(adj, baseAnnotation, sourceWidth, sourceHeight,
                                                     offsetX, offsetY, layerWidth, layerHeight)
                        If clipCache IsNot Nothing Then clipCache(baseKey) = clip
                    End If
                    If clip IsNot Nothing Then
                        If result Is Nothing Then
                            result = clip
                        Else
                            ' Nicht in result hineinschreiben, wenn das noch das GETEILTE Raster des
                            ' Maskenspeichers ist - das gehoert dem Speicher und wird nur gelesen.
                            Dim combined = New Byte(layerWidth * layerHeight - 1) {}
                            For i = 0 To combined.Length - 1
                                combined(i) = CByte(CInt(result(i)) * CInt(clip(i)) \ 255)
                            Next
                            result = combined
                        End If
                    End If
                End If
            End If

            Return result
        End Function

        ''' <summary>Zeichnet die Objekte in Z-Reihenfolge und gibt zurueck, WIE VIELE wirklich
        ''' gezeichnet wurden (sichtbar, mit Geometrie, nicht vom Clip verworfen). Die Zahl ist der
        ''' Messpunkt fuer den Kompositor-Umbau (OFFENE_PUNKTE Abschnitt 2, Stufe 1): sie zeigt je
        ''' Patch, wie viel Objektarbeit der Region-Weg heute leistet. Aufrufer duerfen den
        ''' Rueckgabewert ignorieren.</summary>
        Friend Shared Function DrawAnnotationsOnCanvas(canvas As SKCanvas, adj As ImageAdjustments,
                                                   sourceWidth As Integer, sourceHeight As Integer,
                                                   offsetX As Integer, offsetY As Integer,
                                                   layerWidth As Integer, layerHeight As Integer,
                                                   Optional renderAnnotations As IReadOnlyList(Of ImageAnnotation) = Nothing) As Integer
            If canvas Is Nothing OrElse adj Is Nothing Then Return 0
            Dim annotations = If(renderAnnotations, adj.Annotations)
            If annotations Is Nothing OrElse annotations.Count = 0 Then Return 0
            If sourceWidth <= 0 OrElse sourceHeight <= 0 OrElse layerWidth <= 0 OrElse layerHeight <= 0 Then Return 0

            ' Die Schnittmaske schaut auf das Objekt DARUNTER - und damit auf den ganzen Stapel, nicht
            ' auf die Liste, die dieser Aufruf gerade zeichnet. ApplyAnnotations reicht bei
            ' eingehängten Korrekturen einzelne Objekte herein; mit dieser Liste als Bezug fände ein
            ' beschränktes Objekt nie seine Basis.
            Dim stack As IReadOnlyList(Of ImageAnnotation) = If(adj.Annotations, annotations)
            ' Mehrere Objekte über derselben Basis zeichnen sie sonst jedes für sich noch einmal.
            Dim clipCache As Dictionary(Of String, Byte()) = Nothing

            Dim drawn = 0
            For Each annotation In annotations
                ' Sichtbarkeit IMMER über den Chokepoint: er verundet das eigene IsVisible mit dem
                ' Schalter der Gruppe, zu der das Objekt gehört.
                If Not adj.IsAnnotationRenderVisible(annotation) Then Continue For
                Dim renderAnnotation = TransformAnnotationForGeometry(annotation, adj, sourceWidth, sourceHeight)
                If renderAnnotation Is Nothing Then Continue For
                ' AUSSERHALB DES CLIPS GAR NICHT ERST ZEICHNEN. Ein Region-Patch ist nur wenige hundert
                ' Pixel groß, zeichnete bisher aber JEDES Objekt des Dokuments - bei 36 eingefügten
                ' Bildern hieß das 36 Decodes und Skalierungen für einen 400x400-Fleck (gemessen 550 ms
                ' statt ~20 ms; der Zug wirkte dadurch zäh und die Ghost-Übergabe kam nicht durch).
                ' QuickReject prüft gegen den aktuellen Clip des Canvas und ist
                ' selbst praktisch kostenlos.
                Dim eigenRect = ComputeAnnotationDirtyRectCore(sourceWidth, sourceHeight, renderAnnotation)
                If Not eigenRect.IsEmpty Then
                    Dim clipTest = New SKRect(eigenRect.Left - offsetX, eigenRect.Top - offsetY,
                                              eigenRect.Right - offsetX, eigenRect.Bottom - offsetY)
                    If canvas.QuickReject(clipTest) Then Continue For
                End If
                drawn += 1
                Dim kind = If(renderAnnotation.Kind, "Text").Trim().ToLowerInvariant()

                ' Ebenenmaske und Schnittmaske des Objekts, zusammengerechnet. Nothing = volle
                ' Deckung, und dann bleibt alles Weitere Zeile für Zeile so, wie es war.
                Dim coverage As Byte() = Nothing
                If UsesLayerCoverage(annotation) Then
                    If clipCache Is Nothing Then clipCache = New Dictionary(Of String, Byte())(StringComparer.Ordinal)
                    coverage = BuildAnnotationCoverage(adj, annotation, stack, sourceWidth, sourceHeight,
                                                       offsetX, offsetY, layerWidth, layerHeight, clipCache)
                End If

                If IsPaintKind(kind) Then
                    Dim alphaFactor = Clamp(renderAnnotation.Opacity, 0, 100) / 100.0F
                    Dim stroke = ApplyAlpha(ParseColor(renderAnnotation.StrokeColor, SKColors.Black), alphaFactor)
                    Dim strokeWidth = Math.Max(1.0F, Clamp(renderAnnotation.StrokeWidth, 1, Math.Max(sourceWidth, sourceHeight)))
                    Dim isEraser = kind = "eraser"
                    Dim eraserFill As SKColor? = Nothing
                    If isEraser AndAlso Not String.IsNullOrWhiteSpace(renderAnnotation.EraserFillColor) Then
                        eraserFill = ApplyAlpha(ParseColor(renderAnnotation.EraserFillColor, SKColors.Transparent), alphaFactor)
                    End If
                    ' Mischmodus auch für Pinselstriche (nicht Radiergummi - der entfernt Pixel und ignoriert
                    ' den Modus): erst auf eine eigene transparente Ebene malen, dann mit dem Blend-Modus
                    ' einkomponieren - wie bei Formen/Text. Bei "Normal" direkt zeichnen (kein Extra-Speicher).
                    ' Eine Deckung braucht eine eigene Ebene, auf der sie wirken kann - der Radierer
                    ' bleibt ausgenommen, er entfernt Pixel und liesse sich nicht sinnvoll maskieren.
                    Dim useBrushBlendLayer = (Not isEraser) AndAlso
                        (Not IsNormalAnnotationBlendMode(renderAnnotation.BlendMode) OrElse coverage IsNot Nothing)
                    If useBrushBlendLayer Then
                        Using brushLayer = New SKBitmap(layerWidth, layerHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
                            Using brushLayerCanvas = New SKCanvas(brushLayer)
                                brushLayerCanvas.Clear(SKColors.Transparent)
                                brushLayerCanvas.Translate(-offsetX, -offsetY)
                                If renderAnnotation.ShadowEnabled OrElse renderAnnotation.GlowEnabled Then
                                    DrawBrushStrokeWithEffects(brushLayerCanvas, renderAnnotation, sourceWidth, sourceHeight, stroke, strokeWidth)
                                Else
                                    DrawBrushStroke(brushLayerCanvas, renderAnnotation.Strokes, sourceWidth, sourceHeight, stroke, strokeWidth,
                                                    renderAnnotation.HardnessPercent, renderAnnotation.FlowPercent, renderAnnotation.BrushPreset, False, Nothing)
                                End If
                            End Using
                            ApplyCoverageToLayer(brushLayer, 0, 0, coverage, layerWidth, layerHeight)
                            DrawAnnotationLayer(canvas, brushLayer, renderAnnotation.BlendMode)
                        End Using
                    Else
                        canvas.Save()
                        canvas.Translate(-offsetX, -offsetY)
                        If (Not isEraser) AndAlso (renderAnnotation.ShadowEnabled OrElse renderAnnotation.GlowEnabled) Then
                            DrawBrushStrokeWithEffects(canvas, renderAnnotation, sourceWidth, sourceHeight, stroke, strokeWidth)
                        Else
                            DrawBrushStroke(canvas, renderAnnotation.Strokes, sourceWidth, sourceHeight, stroke, strokeWidth,
                                            renderAnnotation.HardnessPercent, renderAnnotation.FlowPercent, renderAnnotation.BrushPreset, isEraser, eraserFill)
                        End If
                        canvas.Restore()
                    End If
                    Continue For
                End If

                Dim rect = ComputeAnnotationRect(sourceWidth, sourceHeight, kind, renderAnnotation)

                ' Objekt MIT eigenen Anpassungen: erst allein auf eine transparente Ebene zeichnen, dann
                ' die Pixel-Pipeline darauf laufen lassen (Belichtung, Farbe, Filter … treffen so nur das
                ' Objekt), dann an Ort und Stelle in der Z-Reihenfolge einkomponieren. Ohne eigene
                ' Anpassungen wird wie bisher direkt gezeichnet - kein zusätzlicher Speicher, keine Zeit.
                If SplitsStrokeFromBlend(renderAnnotation, kind) Then
                    ' Kontur NICHT mitmischen: die Fuellung geht durch den Mischmodus, die Kontur wird
                    ' anschliessend normal darueber gelegt. Gezeichnet wird dafuer zweimal mit je einer
                    ' durchsichtig gesetzten Farbe - so bleibt jede der Zeichenroutinen unberuehrt.
                    DrawAnnotationViaLayer(canvas, annotation, AnnotationFillOnly(renderAnnotation), kind, rect,
                                           sourceWidth, sourceHeight, layerWidth, layerHeight, offsetX, offsetY,
                                           renderAnnotation.BlendMode, coverage, adj)
                    ' Ein Bild zeichnet sich unabhaengig von der Fuellfarbe: im Kontur-Durchgang wird
                    ' sein Inhalt ausdruecklich weggelassen.
                    ' Text und Symbol legen ihre Kontur UNTER die Fuellung, die deren innere Haelfte
                    ' deckt. Ohne Fuellung im Konturdurchgang stuende die Kontur dort doppelt so breit
                    ' da wie mit Haken (Nutzerbefund: "die Kontur hat auf einmal eine andere Groesse").
                    ' Deshalb bleibt die Fuellung hier erhalten und RADIERT nur, was sie zudecken wuerde.
                    Dim previousStyle = _objectStrokeStyle
                    Dim fillErases = StrokeLiesUnderFill(kind, renderAnnotation)
                    If IsImageContentKind(kind, renderAnnotation) OrElse fillErases Then
                        _objectStrokeStyle = New ObjectStrokeStyle With {.HideContent = IsImageContentKind(kind, renderAnnotation),
                                                                         .FillErasesStroke = fillErases}
                    End If
                    Try
                        DrawAnnotationViaLayer(canvas, annotation, AnnotationStrokeOnly(renderAnnotation, keepFill:=fillErases), kind, rect,
                                               sourceWidth, sourceHeight, layerWidth, layerHeight, offsetX, offsetY,
                                               "Normal", coverage, adj)
                    Finally
                        _objectStrokeStyle = previousStyle
                    End Try
                ElseIf HasObjectAdjustments(annotation) OrElse Not IsNormalAnnotationBlendMode(renderAnnotation.BlendMode) OrElse
                       HasWarp(annotation) OrElse coverage IsNot Nothing Then
                    DrawAnnotationViaLayer(canvas, annotation, renderAnnotation, kind, rect,
                                           sourceWidth, sourceHeight, layerWidth, layerHeight, offsetX, offsetY,
                                           renderAnnotation.BlendMode, coverage, adj)
                Else
                    canvas.Save()
                    canvas.Translate(-offsetX, -offsetY)
                    DrawAnnotationOnCanvas(canvas, kind, renderAnnotation, rect, sourceWidth, sourceHeight)
                    canvas.Restore()
                End If
            Next
            Return drawn
        End Function

        ''' <summary>Zeichnet ein Objekt auf eine eigene transparente Ebene, laesst - falls vorhanden - die
        ''' Pixel-Anpassungen des Objekts darauf laufen und komponiert sie mit dem angegebenen Mischmodus
        ''' ein.</summary>

        ''' <summary>Verzerrt die fertig gezeichnete Ebene eines Objekts, bevor sie ins Bild kommt.
        '''
        ''' Der Weg ist derselbe wie beim Bild: fuer jeden Knoten eines Rasters wird die QUELLposition
        ''' bestimmt und das Ganze als Dreiecksnetz gezeichnet. Neu ist nur, dass das Raster hier ueber
        ''' der EBENE liegt, die Verzerrung aber am BILD eingestellt wurde - jeder Knoten muss also
        ''' erst in Bildkoordinaten gebracht, dort verschoben und wieder zurueckgerechnet werden.
        '''
        ''' Die Ebene WAECHST dabei: eine Verzerrung schiebt Bildpunkte nach aussen, und was ueber den
        ''' bisherigen Rand hinausgeht, waere sonst abgeschnitten. <paramref name="offsetX"/> und
        ''' <paramref name="offsetY"/> werden entsprechend nachgefuehrt.</summary>
        Friend Shared Function WarpObjectLayer(layer As SKBitmap, v As ObjectWarp,
                                                   imageWidth As Integer, imageHeight As Integer,
                                                   ByRef offsetX As Integer, ByRef offsetY As Integer) As SKBitmap
            If layer Is Nothing OrElse v Is Nothing OrElse v.IsEmpty Then Return Nothing
            If imageWidth <= 0 OrElse imageHeight <= 0 Then Return Nothing

            ' Die Anzeige wertet Freiform-Verzerrungen mit 48×48 Stützstellen aus. Der finale
            ' Objekt-Render muss dieselbe Feinheit verwenden, sonst bleiben gekrümmte Kanten beim
            ' Export sichtbar kantiger als in der Vorschau.
            Const Steps As Integer = 48
            Dim node = (Steps + 1) * (Steps + 1)

            ' Wie weit sich ein Punkt der Ebene verschiebt, in BILDkoordinaten. Erst einmal fuer die
            ' Ecken und den Rand, um zu wissen, wie weit die Ebene wachsen muss.
            Dim targetX(node - 1) As Single, targetY(node - 1) As Single
            Dim sourceX(node - 1) As Single, quellY(node - 1) As Single
            Dim minX = Double.MaxValue, minY = Double.MaxValue
            Dim maxX = Double.MinValue, maxY = Double.MinValue

            For rowIdx = 0 To Steps
                For colIdx = 0 To Steps
                    Dim i = rowIdx * (Steps + 1) + colIdx
                    ' Der Knoten in Ebenenkoordinaten, dann in Bildkoordinaten.
                    Dim ex = colIdx / CDbl(Steps) * layer.Width
                    Dim ey = rowIdx / CDbl(Steps) * layer.Height
                    Dim bx = offsetX + ex, by = offsetY + ey
                    Dim z = MovePoint(v, bx, by, imageWidth, imageHeight)
                    targetX(i) = CSng(z.X)
                    targetY(i) = CSng(z.Y)
                    sourceX(i) = CSng(ex)
                    quellY(i) = CSng(ey)
                    If z.X < minX Then minX = z.X
                    If z.X > maxX Then maxX = z.X
                    If z.Y < minY Then minY = z.Y
                    If z.Y > maxY Then maxY = z.Y
                Next
            Next
            If maxX <= minX OrElse maxY <= minY Then Return Nothing

            ' Ein Rand von einem Bildpunkt, damit die aeusserste Reihe nicht auf der Kante liegt.
            Dim neuX = CInt(Math.Floor(minX)) - 1
            Dim neuY = CInt(Math.Floor(minY)) - 1
            Dim neuB = CInt(Math.Ceiling(maxX)) - neuX + 2
            Dim neuH = CInt(Math.Ceiling(maxY)) - neuY + 2
            ' Eine Verzerrung, die eine Ebene um das Zwanzigfache aufblaeht, ist keine Verzerrung
            ' mehr, sondern ein Rechenfehler - dann lieber unveraendert lassen.
            If neuB <= 0 OrElse neuH <= 0 Then Return Nothing
            If neuB > layer.Width * 20 + 64 OrElse neuH > layer.Height * 20 + 64 Then Return Nothing

            For i = 0 To node - 1
                targetX(i) = CSng(targetX(i) - neuX)
                targetY(i) = CSng(targetY(i) - neuY)
            Next

            Dim result = ImageGeometryMapper.WarpOverGridTo(layer, neuB, neuH, Steps, Steps,
                                                                     targetX, targetY, sourceX, quellY)
            If result Is Nothing Then Return Nothing
            offsetX = neuX
            offsetY = neuY
            Return result
        End Function

        ''' <summary>Wohin ein Bildpunkt durch die Verzerrung wandert. Alle drei Arten an einer
        ''' Stelle, damit die Zuordnung Punkt zu Ziel nur einmal existiert.</summary>
        Private Shared Function MovePoint(v As ObjectWarp, bx As Double, by As Double,
                                                imageWidth As Integer, imageHeight As Integer) As SKPoint
            Select Case v.Kind
                Case "Perspektive"
                    ' Bilineare Abbildung des Einheitsquadrats auf das verzerrte Viereck. Genau genug
                    ' fuer ein Objekt und ohne die Sonderfaelle einer projektiven Matrix.
                    Dim u = bx / imageWidth, w = by / imageHeight
                    Dim e = v.Corners
                    Dim top = (e(0) + (e(2) - e(0)) * u, e(1) + (e(3) - e(1)) * u)
                    Dim bottom = (e(6) + (e(4) - e(6)) * u, e(7) + (e(5) - e(7)) * u)
                    Dim px = top.Item1 + (bottom.Item1 - top.Item1) * w
                    Dim py = top.Item2 + (bottom.Item2 - top.Item2) * w
                    Return New SKPoint(CSng(px / 100.0 * imageWidth), CSng(py / 100.0 * imageHeight))

                Case "Gitter"
                    ' Zwischen den vier umgebenden Stuetzpunkten interpolieren - ueber
                    ' ImageGeometryMapper.MeshPoint, also mit DERSELBEN Formel, mit der das Bild
                    ' gezeichnet wird (zwei Dreiecke je Masche). Hier stand sie ein drittes Mal und
                    ' dabei bilinear ueber die ganze Masche: die Ebene wurde damit anders verzogen,
                    ' als das Bild darunter gezeichnet wird, und am staerksten in den Maschenmitten.
                    ' Auffallen konnte das kaum, weil es auf den Knoten selbst uebereinstimmt.
                    '
                    ' Die zweite Eigenschaft, auf die es hier ankommt, bringt MeshPoint mit: es
                    ' KLEMMT NICHT auf 0..1. Der Bezugsrahmen ist bei der objekteigenen Verzerrung
                    ' das OBJEKTRECHTECK, und ein Objekt zeichnet regelmaessig darueber hinaus - ein
                    ' Text auf Pfad legt seine Grundlinie auf einen Kreis, die Zeichen stehen
                    ' senkrecht darauf. Eine Klemmung faltet alles ausserhalb auf die Rechteckkante,
                    ' und genau das war zu sehen: gemessen an einem Kreispfad-Text blieben von der
                    ' Tinte 25 Prozent uebrig, der Rest lag ausserhalb und wurde auf den Rand
                    ' gestaucht - bei einer Verzerrung, die gar nichts verschiebt. Ausserhalb wird
                    ' stattdessen ueber die Randzelle FORTGESETZT.
                    Return ImageGeometryMapper.MeshPoint(v.Nodes, v.Columns, v.Rows,
                                                         bx, by, imageWidth, imageHeight)

                Case "Linien"
                    Dim qp(v.LineSource.Length - 1) As Double
                    Dim zp(v.LineTarget.Length - 1) As Double
                    For i = 0 To qp.Length - 1
                        Dim istX = (i Mod 2) = 0
                        qp(i) = v.LineSource(i) / 100.0 * If(istX, imageWidth, imageHeight)
                        zp(i) = v.LineTarget(i) / 100.0 * If(istX, imageWidth, imageHeight)
                    Next
                    ' Das Feld sagt, WOHER ein Zielpunkt seine Farbe holt. Fuer ein Objekt brauchen
                    ' wir die Gegenrichtung - wohin ein Punkt wandert -, also werden Quelle und Ziel
                    ' vertauscht.
                    Return ImageGeometryMapper.LinePoint(bx, by, zp, qp)
            End Select
            Return New SKPoint(CSng(bx), CSng(by))
        End Function


        ''' <summary>Traegt dieses Objekt eine Verzerrung - eine eigene oder die des Bildes?
        '''
        ''' Entscheidet mit darueber, ob ueber eine eigene Ebene gezeichnet wird. Ohne diese Frage
        ''' nahm der direkte Weg jedes Objekt ohne Anpassungen und ohne Mischmodus - also die
        ''' allermeisten -, und der zeichnet unverzerrt: die Verzerrung stand im Objekt, kam im Bild
        ''' aber nie an.</summary>
        ''' Friend statt Private: der Kompositor-Grenzschnitt (OverlaySceneRenderer) braucht dieselbe
        ''' Frage - ein verzerrtes Objekt bleibt im gebackenen Block, weil der Objekt-Bitmap-Cache
        ''' die Verzerrung nicht zeichnet.
        Friend Shared Function HasWarp(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing Then Return False
            If annotation.OwnWarp IsNot Nothing AndAlso Not annotation.OwnWarp.IsEmpty Then Return True
            Return annotation.Warp IsNot Nothing AndAlso Not annotation.Warp.IsEmpty
        End Function

        ''' <summary>Zeichnet ein Objekt allein auf eine transparente Ebene und verzerrt sie.
        '''
        ''' Rueckgabe ist die fertige Ebene; der Aufrufer gibt sie frei. <paramref name="layerX"/>
        ''' und <paramref name="layerY"/> kommen als Lage der Ebene im Bild herein und gehen als ihre
        ''' NEUE Lage wieder hinaus - eine Verzerrung laesst die Ebene wachsen.
        '''
        ''' Ausgelagert, weil zwei Wege dasselbe brauchen: das Einkomponieren des Objekts und das
        ''' Abnehmen seines Alphas als Basis einer Schnittmaske. Zweimal gezeichnet heisst zweimal
        ''' dieselbe Reihenfolge - die haette sonst nur eine der beiden Stellen.</summary>
        Private Shared Function RenderAnnotationToLayer(annotation As ImageAnnotation,
                                                        renderAnnotation As ImageAnnotation, kind As String, rect As SKRect,
                                                        sourceWidth As Integer, sourceHeight As Integer,
                                                        layerWidth As Integer, layerHeight As Integer,
                                                        ByRef layerX As Integer, ByRef layerY As Integer,
                                                        Optional adj As ImageAdjustments = Nothing) As SKBitmap
            Dim layer = New SKBitmap(layerWidth, layerHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
            Using layerCanvas = New SKCanvas(layer)
                layerCanvas.Clear(SKColors.Transparent)
                layerCanvas.Translate(-layerX, -layerY)
                DrawAnnotationOnCanvas(layerCanvas, kind, renderAnnotation, rect, sourceWidth, sourceHeight)
            End Using

            ' VERZERREN, bevor die Objektanpassungen greifen: die Verzerrung ist Geometrie und
            ' gehoert vor die Farbe, so wie beim Bild auch. Die Ebene kann dabei wachsen, deshalb
            ' wandert der Versatz mit.
            Dim drawn = layer
            Dim vx = layerX, vy = layerY

            ' ERST die eigene Verzerrung des Objekts, DANN die des Bildes. Die eigene beschreibt
            ' seine Form, die des Bildes, wo es im Bild liegt - in dieser Reihenfolge gelesen
            ' ergibt beides zusammen genau das, was man auf dem Schirm erwartet.
            ' Die eigene Verzerrung stammt aus der für Drehung/Flip in den Renderraum überführten
            ' Kopie. Der gespeicherte Datensatz selbst bleibt dabei im Objektkoordinatensystem.
            If renderAnnotation IsNot Nothing AndAlso renderAnnotation.OwnWarp IsNot Nothing AndAlso
               Not renderAnnotation.OwnWarp.IsEmpty Then
                ' Der Bezug ist das OBJEKTRECHTECK, nicht die Ebene: die eigene Verzerrung steht in
                ' Prozent DES OBJEKTS, die Ebene ist aber so gross wie die gerenderte Flaeche. Mit
                ' der Ebene als Bezug las eine kleine Verzerrung sich als eine ueber das ganze
                ' Bild - der Text landete weit neben seinem Rahmen.
                Dim rx = CInt(Math.Floor(rect.Left)), ry = CInt(Math.Floor(rect.Top))
                Dim rw = Math.Max(1, CInt(Math.Round(rect.Width)))
                Dim rh = Math.Max(1, CInt(Math.Round(rect.Height)))
                Dim ox = vx - rx, oy = vy - ry
                Dim warped = WarpObjectLayer(drawn, renderAnnotation.OwnWarp, rw, rh, ox, oy)
                If warped IsNot Nothing Then
                    If Not Object.ReferenceEquals(drawn, layer) Then drawn.Dispose()
                    drawn = warped
                    ' Der zurueckgegebene Versatz liegt im Raum des Rechtecks und muss zurueck in
                    ' Bildkoordinaten.
                    vx = rx + ox
                    vy = ry + oy
                End If
            End If

            If annotation IsNot Nothing AndAlso annotation.Warp IsNot Nothing AndAlso
               Not annotation.Warp.IsEmpty Then
                ' Die Bildverzerrung steht in Prozent des UNBESCHNITTENEN Quellbilds, die Ebene
                ' liegt aber im Ausgaberaum nach der Geometrie. Ohne die Umrechnung liefen Objekte
                ' und Bild bei Beschnitt oder Vierteldrehung sichtbar auseinander.
                Dim effective = MapImageWarpToOutput(annotation.Warp, adj, sourceWidth, sourceHeight)
                Dim warped = WarpObjectLayer(drawn, effective, sourceWidth, sourceHeight, vx, vy)
                If warped IsNot Nothing Then
                    If Not Object.ReferenceEquals(drawn, layer) Then drawn.Dispose()
                    drawn = warped
                End If
            End If

            If Not Object.ReferenceEquals(drawn, layer) Then layer.Dispose()
            layerX = vx
            layerY = vy
            Return drawn
        End Function

        ''' <summary>Bringt die BILD-Verzerrung eines Objekts (Knoten in Prozent des unbeschnittenen
        ''' Quellbilds) in den AUSGABEraum, in dem die Objektebene gerendert wird.
        '''
        ''' Das Bild selbst laeuft ApplyImageWarp als ERSTE Stufe im Quellraum und wird danach
        ''' beschnitten, skaliert und gedreht. Die Objektebenen entstehen dagegen erst NACH der
        ''' Geometrie im Ausgaberaum - dasselbe Knotenraster dort unveraendert anzuwenden hiesse,
        ''' Quell-Prozent als Ausgabe-Prozent zu lesen, und mit Beschnitt oder Vierteldrehung
        ''' liefen Objekte und Bild auseinander. Umgerechnet wird durch ABTASTEN: je Knoten des
        ''' neuen, gleichmaessigen Ausgaberasters wird sein Quellpunkt bestimmt, durch das alte
        ''' Raster geschickt und zurueck in die Ausgabe gelegt. Die Kette ist dieselbe Teilmenge
        ''' der Geometrie, die auch die Objekte selbst durchlaufen (Beschnitt, Skalierung,
        ''' Vierteldrehung, Spiegelung - KEIN Begradigen und keine Perspektive, siehe
        ''' TransformAnnotationForGeometry).</summary>
        Private Shared Function MapImageWarpToOutput(warp As ObjectWarp, adj As ImageAdjustments,
                                                     outputWidth As Integer, outputHeight As Integer) As ObjectWarp
            If warp Is Nothing OrElse warp.IsEmpty Then Return warp
            If Not String.Equals(warp.Kind, "Gitter", StringComparison.Ordinal) Then Return warp
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return warp
            If outputWidth <= 0 OrElse outputHeight <= 0 Then Return warp

            If adj.GeometryOperations IsNot Nothing AndAlso adj.GeometryOperations.Count <> 0 Then
                ' DIESELBE verkuerzte Kette wie fuer das Objektrechteck (GeometryForAnnotations):
                ' das Knotenraster IST die Bildverzerrung. Liefe der Wechsel des Bezugsraums durch
                ' den Verzerren-Schritt, ginge sie zusaetzlich in die Umrechnung ein - einmal beim
                ' Hinweg und einmal beim Rueckweg.
                Dim objectAdj = GeometryForAnnotations(adj)
                Dim piped = New ObjectWarp With {.Kind = "Gitter", .Columns = warp.Columns, .Rows = warp.Rows,
                    .Nodes = New Double((warp.Columns + 1) * (warp.Rows + 1) * 2 - 1) {}}
                For rowIdx = 0 To warp.Rows
                    For colIdx = 0 To warp.Columns
                        Dim i = (rowIdx * (warp.Columns + 1) + colIdx) * 2
                        Dim sourcePoint As SKPoint
                        If Not TryGeometryOutputToSourcePoint(colIdx / CDbl(warp.Columns) * outputWidth,
                                                              rowIdx / CDbl(warp.Rows) * outputHeight,
                                                              adj.SourceWidthPixels, adj.SourceHeightPixels, objectAdj, sourcePoint) Then Continue For
                        Dim moved = ImageGeometryMapper.MeshPoint(warp.Nodes, warp.Columns, warp.Rows, sourcePoint.X, sourcePoint.Y,
                                                                  adj.SourceWidthPixels, adj.SourceHeightPixels)
                        Dim outputPoint As SKPoint
                        If TrySourcePointToGeometryOutput(moved.X, moved.Y, adj.SourceWidthPixels, adj.SourceHeightPixels, objectAdj, outputPoint) Then
                            piped.Nodes(i) = outputPoint.X / outputWidth * 100.0
                            piped.Nodes(i + 1) = outputPoint.Y / outputHeight * 100.0
                        End If
                    Next
                Next
                Return piped
            End If

            Dim rotation = ImageGeometryMapper.NormalizeQuarterTurn(adj.RotationDegrees)
            Dim crop = ComputeGeometryCropRect(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            If crop.Width <= 0 OrElse crop.Height <= 0 Then Return warp
            Dim preWidth = If(rotation = 90 OrElse rotation = 270, outputHeight, outputWidth)
            Dim preHeight = If(rotation = 90 OrElse rotation = 270, outputWidth, outputHeight)
            If preWidth <= 0 OrElse preHeight <= 0 Then Return warp

            ' Ohne wirksame Geometrie ist der Quellraum der Ausgaberaum - nichts umzurechnen.
            If rotation = 0 AndAlso Not adj.FlipHorizontal AndAlso Not adj.FlipVertical AndAlso
               crop.Left = 0 AndAlso crop.Top = 0 AndAlso
               crop.Width = adj.SourceWidthPixels AndAlso crop.Height = adj.SourceHeightPixels AndAlso
               preWidth = crop.Width AndAlso preHeight = crop.Height Then
                Return warp
            End If

            Dim sx = preWidth / CDbl(crop.Width), sy = preHeight / CDbl(crop.Height)
            Dim m = ImageGeometryMapper.SourceToDisplayMatrix(preWidth, preHeight, rotation,
                                                              adj.FlipHorizontal, adj.FlipVertical)
            Dim inverse As SKMatrix
            If Not m.TryInvert(inverse) Then Return warp

            Dim result = New ObjectWarp With {
                .Kind = "Gitter", .Columns = warp.Columns, .Rows = warp.Rows,
                .Nodes = New Double((warp.Columns + 1) * (warp.Rows + 1) * 2 - 1) {}}
            For rowIdx = 0 To warp.Rows
                For colIdx = 0 To warp.Columns
                    Dim i = (rowIdx * (warp.Columns + 1) + colIdx) * 2
                    ' Ausgabeknoten -> Quellpunkt -> durch das Knotenraster -> zurueck in die Ausgabe.
                    Dim pre = inverse.MapPoint(New SKPoint(CSng(colIdx / CDbl(warp.Columns) * outputWidth),
                                                           CSng(rowIdx / CDbl(warp.Rows) * outputHeight)))
                    Dim srcX = pre.X / sx + crop.Left
                    Dim srcY = pre.Y / sy + crop.Top
                    Dim moved = ImageGeometryMapper.MeshPoint(warp.Nodes, warp.Columns, warp.Rows,
                                                              srcX, srcY,
                                                              adj.SourceWidthPixels, adj.SourceHeightPixels)
                    Dim back = m.MapPoint(New SKPoint(CSng((moved.X - crop.Left) * sx),
                                                      CSng((moved.Y - crop.Top) * sy)))
                    result.Nodes(i) = back.X / outputWidth * 100.0
                    result.Nodes(i + 1) = back.Y / outputHeight * 100.0
                Next
            Next
            Return result
        End Function

        ''' <summary>Multipliziert das Alpha einer fertigen Objektebene mit einer Deckung.
        '''
        ''' Die Ebene liegt bei <paramref name="layerX"/>/<paramref name="layerY"/> IM GITTER der
        ''' Deckung (nicht im Bild): eine Verzerrung kann sie ueber den Rand hinaus haben wachsen
        ''' lassen, und was dort liegt, hat keine Deckung mehr und faellt weg.
        '''
        ''' Gerechnet wird auf ALLEN VIER Kanaelen: die Ebene ist vormultipliziert, ein Alpha allein
        ''' zu senken ergaebe ungueltige Pixel und beim Mischen helle Saeume.</summary>
        Private Shared Sub ApplyCoverageToLayer(layer As SKBitmap, layerX As Integer, layerY As Integer,
                                                coverage As Byte(), coverageWidth As Integer, coverageHeight As Integer)
            If layer Is Nothing OrElse coverage Is Nothing Then Return
            If coverageWidth <= 0 OrElse coverageHeight <= 0 Then Return
            Dim stride = layer.RowBytes
            Dim raw = New Byte(stride * layer.Height - 1) {}
            Marshal.Copy(layer.GetPixels(), raw, 0, raw.Length)
            For y = 0 To layer.Height - 1
                Dim cy = layerY + y
                Dim rowIn = y * stride
                If cy < 0 OrElse cy >= coverageHeight Then
                    Array.Clear(raw, rowIn, layer.Width * 4)
                    Continue For
                End If
                Dim rowCoverage = cy * coverageWidth
                For x = 0 To layer.Width - 1
                    Dim cx = layerX + x
                    Dim o = rowIn + x * 4
                    If cx < 0 OrElse cx >= coverageWidth Then
                        raw(o) = 0 : raw(o + 1) = 0 : raw(o + 2) = 0 : raw(o + 3) = 0
                        Continue For
                    End If
                    Dim c = CInt(coverage(rowCoverage + cx))
                    If c = 255 Then Continue For
                    If c = 0 Then
                        raw(o) = 0 : raw(o + 1) = 0 : raw(o + 2) = 0 : raw(o + 3) = 0
                    Else
                        raw(o) = CByte(raw(o) * c \ 255)
                        raw(o + 1) = CByte(raw(o + 1) * c \ 255)
                        raw(o + 2) = CByte(raw(o + 2) * c \ 255)
                        raw(o + 3) = CByte(raw(o + 3) * c \ 255)
                    End If
                Next
            Next
            Marshal.Copy(raw, 0, layer.GetPixels(), raw.Length)
        End Sub

        Private Shared Sub DrawAnnotationViaLayer(canvas As SKCanvas, annotation As ImageAnnotation,
                                                  renderAnnotation As ImageAnnotation, kind As String, rect As SKRect,
                                                  sourceWidth As Integer, sourceHeight As Integer,
                                                  layerWidth As Integer, layerHeight As Integer,
                                                  offsetX As Integer, offsetY As Integer,
                                                  blendModeName As String,
                                                  Optional coverage As Byte() = Nothing,
                                                  Optional adj As ImageAdjustments = Nothing)
            Dim vx = offsetX, vy = offsetY
            Dim drawWidth = layerWidth, drawHeight = layerHeight
            Dim objectAdj As ImageAdjustments = Nothing
            Dim imageOnLayer As Byte() = Nothing
            If HasObjectAdjustments(annotation) Then
                objectAdj = annotation.Adjustments.ExtractPixelAdjustments()
                ' Liest eine Anpassung die Umgebung oder das ganze Objekt, sieht sie auf einer Ebene
                ' von der Groesse des Ausschnitts (Regionen-Patch) nur einen Teil davon, und das
                ' Objekt saehe dort anders aus als im ganzen Bild. Schneidet der Ausschnitt das
                ' Objekt, entsteht die Ebene deshalb wie im Bildrender in voller Bildgroesse;
                ' gezeichnet wird trotzdem nur, was in den Ausschnitt faellt. Eine Gruppenebene
                ' umschliesst ihre Mitglieder ganz und bleibt, wie sie ist.
                Dim whole = LayerOfWholeObject(annotation, renderAnnotation, objectAdj, sourceWidth, sourceHeight,
                                               offsetX, offsetY, layerWidth, layerHeight)
                If Not whole.IsEmpty Then
                    vx = whole.Left : vy = whole.Top
                    drawWidth = whole.Width : drawHeight = whole.Height
                    ' Median und Spitze fuer Lichter, Tiefen und Weiss zaehlen weiter nur, was im Bild liegt.
                    imageOnLayer = ImageOnLayerMask(whole, sourceWidth, sourceHeight)
                ElseIf ObjectAdjustmentsReadSurroundings(objectAdj) AndAlso
                   Not LayerContainsAnnotation(renderAnnotation, annotation, sourceWidth, sourceHeight,
                                               offsetX, offsetY, layerWidth, layerHeight) Then
                    vx = 0 : vy = 0
                    drawWidth = sourceWidth : drawHeight = sourceHeight
                End If
            End If
            Dim drawn = RenderAnnotationToLayer(annotation, renderAnnotation, kind, rect,
                                                sourceWidth, sourceHeight, drawWidth, drawHeight, vx, vy, adj)
            If drawn Is Nothing Then Return
            Try
                ' Die Deckung kommt NACH den Objektanpassungen: eine Weichzeichnung oder ein
                ' Filter soll die vollen Objektpixel sehen und nicht den abgeschnittenen Rest -
                ' sonst zoege die Maskenkante ihre eigene Unschaerfe ins Bild.
                If objectAdj IsNot Nothing Then
                    objectAdj.SourceWidthPixels = drawn.Width
                    objectAdj.SourceHeightPixels = drawn.Height
                    ' Bezug der oertlichen Lichter und Tiefen ist das Objektrechteck, nicht die Ebene:
                    ' der Kompositor rechnet dasselbe Objekt auf einer knappen, ungedrehten Ebene
                    ' (RenderAnnotationOverlaySk) und nimmt dort dasselbe Rechteck.
                    Dim referenceEdge = Math.Max(rect.Width, rect.Height)
                    Using processedLayer = WithLocalToneReference(referenceEdge, Function() WithToneMeasureMask(
                                                imageOnLayer, drawWidth, drawHeight, Function() ProcessBitmapBase(drawn, objectAdj)))
                        ApplyCoverageToLayer(processedLayer, vx - offsetX, vy - offsetY, coverage, layerWidth, layerHeight)
                        DrawAnnotationLayerAt(canvas, processedLayer, blendModeName, vx - offsetX, vy - offsetY)
                    End Using
                Else
                    ApplyCoverageToLayer(drawn, vx - offsetX, vy - offsetY, coverage, layerWidth, layerHeight)
                    DrawAnnotationLayerAt(canvas, drawn, blendModeName, vx - offsetX, vy - offsetY)
                End If
            Finally
                drawn.Dispose()
            End Try
        End Sub

        ''' <summary>Hoechstens so viele Bildflaechen gross wird die Ebene eines Objekts, das ueber das Bild
        ''' hinausreicht; ein groesseres rechnet auf dem Teil im Bild.</summary>
        Private Const WholeObjectLayerLimit As Integer = 4

        ''' <summary>Die Ebene, die ein ueber den Bildrand reichendes Objekt ganz enthaelt, dazu das Bild; leer,
        ''' wenn das Objekt im Bild oder auf der vorhandenen Ebene liegt.
        '''
        ''' In der Fassung 1 der Raender (ImageAdjustments.TransparentEdgeModel) messen Dunst und Klarheit
        ''' das Objekt selbst. Auf einer Ebene in Bildgroesse fehlte der Teil draussen: der Dunst
        ''' aenderte sich beim Schieben ueber den Rand und beim Zuschneiden, und die Anzeige, die das
        ''' ganze Objekt rechnet, zeigte ihn anders als der Export.
        '''
        ''' Nicht mit Reglern, die sich nach der Ebene selbst richten (Vignette, Tilt-Shift, Koernung,
        ''' Rauschen, Farbflecken, Erweiterungen): sie haben ihren Bezug am Bild, und der bliebe
        ''' sonst nicht stehen. Auch nicht mit Verzerrung, deren Ausdehnung erst das Zeichnen
        ''' ergibt.</summary>
        Private Shared Function LayerOfWholeObject(annotation As ImageAnnotation, renderAnnotation As ImageAnnotation,
                                                   objectAdj As ImageAdjustments, sourceWidth As Integer, sourceHeight As Integer,
                                                   offsetX As Integer, offsetY As Integer,
                                                   layerWidth As Integer, layerHeight As Integer) As SKRectI
            If Not objectAdj.UsesTransparentEdgeModel1() OrElse HasWarp(annotation) Then Return SKRectI.Empty
            If objectAdj.Vignette <> 0 OrElse objectAdj.TiltShiftAmount > 0 OrElse objectAdj.Grain > 0 OrElse
               objectAdj.AddNoise <> 0 OrElse objectAdj.ColorNoiseAdd > 0 OrElse
               Not String.IsNullOrEmpty(objectAdj.ExtensionSettings) Then Return SKRectI.Empty
            Dim extent = ComputeAnnotationDirtyRectCore(sourceWidth, sourceHeight, renderAnnotation, insideImage:=False)
            If extent.IsEmpty Then Return SKRectI.Empty
            If extent.Left >= 0 AndAlso extent.Top >= 0 AndAlso extent.Right <= sourceWidth AndAlso extent.Bottom <= sourceHeight Then Return SKRectI.Empty
            If extent.Left >= offsetX AndAlso extent.Top >= offsetY AndAlso
               extent.Right <= offsetX + layerWidth AndAlso extent.Bottom <= offsetY + layerHeight Then Return SKRectI.Empty
            Dim whole = SKRectI.Union(extent, New SKRectI(0, 0, sourceWidth, sourceHeight))
            If CDbl(whole.Width) * whole.Height > CDbl(WholeObjectLayerLimit) * sourceWidth * sourceHeight Then Return SKRectI.Empty
            Return whole
        End Function

        ''' <summary>Messmaske (WithToneMeasureMask) einer Ebene, die ueber das Bild hinausreicht.</summary>
        Private Shared Function ImageOnLayerMask(layer As SKRectI, sourceWidth As Integer, sourceHeight As Integer) As Byte()
            Dim mask = New Byte(layer.Width * layer.Height - 1) {}
            For y = 0 To sourceHeight - 1
                mask.AsSpan((y - layer.Top) * layer.Width - layer.Left, sourceWidth).Fill(255)
            Next
            Return mask
        End Function

        ''' <summary>Haengt das Ergebnis einer Objektanpassung an mehr als dem Bildpunkt selbst, also
        ''' an seiner Umgebung, an der Lage in der Ebene oder an der Statistik des ganzen Objekts?
        ''' Dieselbe Liste wie fuer den Ausschnittweg der Maskenebenen (LayerAdjustmentsAreCropSafe),
        ''' dazu Lichter, Tiefen und Weiss: sie waehlen ihre Kennlinie nach der Statistik der Ebene, und ein Ausschnitt haette andere. Die
        ''' Maskenebene reicht diese Werte ausdruecklich herein, die Objektebene nicht.</summary>
        Private Shared Function ObjectAdjustmentsReadSurroundings(objectAdj As ImageAdjustments) As Boolean
            If objectAdj Is Nothing Then Return False
            If Not LayerAdjustmentsAreCropSafe(objectAdj) Then Return True
            ' Ein Objekt hat fast immer durchsichtige Raender, und das Auffuellen dort liest die ganze Ebene.
            If objectAdj.UsesTransparentEdgeModel1() Then Return True
            Return objectAdj.ReadsImageStatistics()
        End Function

        ''' <summary>Liegt das ganze Objekt samt Effektrand auf der Ebene? Eine Ebene in Bildgroesse
        ''' enthaelt es immer; mit eigener Verzerrung laesst sich die Ausdehnung nicht vorab sagen,
        ''' dann gilt es als angeschnitten.</summary>
        Private Shared Function LayerContainsAnnotation(renderAnnotation As ImageAnnotation, annotation As ImageAnnotation,
                                                        sourceWidth As Integer, sourceHeight As Integer,
                                                        offsetX As Integer, offsetY As Integer,
                                                        layerWidth As Integer, layerHeight As Integer) As Boolean
            If offsetX <= 0 AndAlso offsetY <= 0 AndAlso
               offsetX + layerWidth >= sourceWidth AndAlso offsetY + layerHeight >= sourceHeight Then Return True
            If HasWarp(annotation) Then Return False
            Dim extent = ComputeAnnotationDirtyRectCore(sourceWidth, sourceHeight, renderAnnotation)
            If extent.IsEmpty Then Return False
            Return extent.Left >= offsetX AndAlso extent.Top >= offsetY AndAlso
                   extent.Right <= offsetX + layerWidth AndAlso extent.Bottom <= offsetY + layerHeight
        End Function

        Private Const TransparentColorHex As String = "#00000000"

        ''' <summary>Objekte, bei denen sich Fuellung und Kontur getrennt zeichnen lassen. Ausgenommen sind
        ''' Arten, deren Inhalt nicht die "Fuellung" ist (Bild, QR-Code, SVG, Wasserzeichen mit Bild - die
        ''' kaemen sonst doppelt), reine Kontur-Arten (Linie, Pfeil, Spirale - da bliebe zum Mischen nichts
        ''' uebrig) und Pinselstriche. Ohne sichtbare Kontur ist das Aufteilen ohnehin sinnlos.</summary>
        Private Shared Function SplitsStrokeFromBlend(renderAnnotation As ImageAnnotation, kind As String) As Boolean
            If renderAnnotation Is Nothing OrElse renderAnnotation.BlendIncludesStroke Then Return False
            If IsNormalAnnotationBlendMode(renderAnnotation.BlendMode) Then Return False
            If renderAnnotation.StrokeWidth <= 0 Then Return False
            If ParseColor(renderAnnotation.StrokeColor, SKColors.Black).Alpha = 0 Then Return False
            ' Bild, Auswahlkopie und Wasserzeichen teilen sich jetzt ebenfalls auf: ihr Inhalt laesst
            ' sich im Kontur-Durchgang weglassen (ObjectStrokeStyle.HideContent, Nutzerbefund: der
            ' Haken wirkte am Bildobjekt nicht).
            Select Case kind
                Case "qr", "qrcode", "qr-code", "svg",
                     "line", "arrow", "spiral", "brush", "eraser"
                    Return False
                Case Else
                    Return True
            End Select
        End Function

        ''' <summary>Zeichnet diese Art ein Bild als Inhalt (Bild, Auswahlkopie, Wasserzeichen mit Bild)?</summary>
        Private Shared Function IsImageContentKind(kind As String, annotation As ImageAnnotation) As Boolean
            Select Case kind
                Case "image", "selectionimage" : Return True
                Case "watermark" : Return Not String.IsNullOrWhiteSpace(annotation?.ImagePath)
                Case Else : Return False
            End Select
        End Function

        ''' Fuellung ohne Kontur bzw. Kontur ohne Fuellung: statt jede der Zeichenroutinen um einen Schalter
        ''' zu erweitern, wird mit durchsichtig gesetzter Kontur- bzw. Fuellfarbe gezeichnet.
        Private Shared Function AnnotationFillOnly(source As ImageAnnotation) As ImageAnnotation
            Dim clone = source.Clone()
            clone.StrokeColor = TransparentColorHex
            Return clone
        End Function

        ''' <param name="keepFill">Die Fuellung behalten: im Konturdurchgang von Text und Symbol, wo
        ''' sie als Radierer zeichnet (ObjectStrokeStyle.FillErasesStroke).</param>
        Private Shared Function AnnotationStrokeOnly(source As ImageAnnotation, Optional keepFill As Boolean = False) As ImageAnnotation
            Dim clone = source.Clone()
            ' Schatten und Gluehen gehoeren zur Silhouette und liegen bereits unter der gemischten
            ' Fuellung - ein zweites Mal gezeichnet wuerden sie sich selbst verdoppeln.
            clone.ShadowEnabled = False
            clone.GlowEnabled = False
            If keepFill Then Return clone
            clone.FillColor = TransparentColorHex
            clone.FillColor2 = TransparentColorHex
            ' Ein Verlauf mit Stopps zeichnet unabhaengig von den beiden Farben: ohne diese Zeile
            ' laege die Fuellung im Konturdurchgang ein zweites Mal ungemischt obenauf.
            clone.FillKind = "Solid"
            clone.GradientStops = ""
            Return clone
        End Function

        ''' <summary>Liegt die Kontur dieser Art unter ihrer Fuellung? Bei Text (auch als
        ''' Wasserzeichen) und Symbol, siehe DrawAnnotationText und DrawSingleGlyph.</summary>
        Private Shared Function StrokeLiesUnderFill(kind As String, annotation As ImageAnnotation) As Boolean
            Select Case kind
                Case "symbol" : Return True
                Case "watermark" : Return String.IsNullOrWhiteSpace(annotation?.ImagePath)
                Case "", "text" : Return True
                Case Else : Return False
            End Select
        End Function

        ''' <summary>Wie <see cref="DrawAnnotationLayer"/>, aber mit Versatz - eine verzerrte Ebene
        ''' ist groesser als die urspruengliche und faengt weiter oben links an.</summary>
        Private Shared Sub DrawAnnotationLayerAt(canvas As SKCanvas, layer As SKBitmap,
                                                 blendModeName As String, dx As Integer, dy As Integer)
            If dx = 0 AndAlso dy = 0 Then
                DrawAnnotationLayer(canvas, layer, blendModeName)
                Return
            End If
            Using paint = New SKPaint With {.BlendMode = ResolveAnnotationBlendMode(blendModeName), .IsAntialias = True}
                ApplyCustomAnnotationBlender(paint, blendModeName)
                DrawLayerBitmap(canvas, layer, dx, dy, paint)
            End Using
        End Sub

        Private Shared Sub DrawAnnotationLayer(canvas As SKCanvas, layer As SKBitmap, blendModeName As String)
            Using paint = New SKPaint With {.BlendMode = ResolveAnnotationBlendMode(blendModeName), .IsAntialias = True}
                ApplyCustomAnnotationBlender(paint, blendModeName)
                DrawLayerBitmap(canvas, layer, 0, 0, paint)
            End Using
        End Sub

        ''' <summary>Kantenlaenge der Kacheln, in denen <see cref="DrawLayerBitmap"/> nach Inhalt sucht.</summary>
        Private Const BlenderTileSize As Integer = 32

        ''' <summary>Zeichnet eine Ebene mit ihrem Paint. Traegt das Paint einen eigenen Blender (die
        ''' Mischmethoden aus PsdBlendModes), nur die Kacheln mit Inhalt.
        '''
        ''' Diese Blender sind SkSL, und Skia rechnet sie auf dem Prozessor um ein Vielfaches
        ''' langsamer als die eingebauten Methoden: ein Text in "Weiches Licht" auf 3600x1800 kostete
        ''' 1,9 s, mit "Multiplizieren" 0,12 s. Die Ebene hat die Groesse des Bildes, der Blender lief
        ''' also auch ueber alles, wo sie leer ist. Dort gibt er das Ziel unveraendert zurueck
        ''' (Quelle Alpha 0: Ziel mal 1 plus 0); die leeren Kacheln auszulassen aendert das Bild
        ''' deshalb nicht. Gezeichnet wird in Laeufen benachbarter Kacheln einer Kachelreihe, ohne
        ''' Skalierung, an ganzzahligen Stellen: jeder Punkt der Quelle trifft genau seinen Punkt.
        '''
        ''' EIN BILD FUER ALLE LAEUFE. SKCanvas.DrawBitmap legt je Aufruf ein SKImage aus der Bitmap
        ''' an, und das ist bei einer veraenderlichen Bitmap eine Kopie ALLER ihrer Bildpunkte
        ''' (nachgeschlagen im Paket). Je Lauf gezeichnet, wurde die bildgrosse Ebene also so oft
        ''' kopiert, wie es Laeufe gibt, bei einem grossen Text ueber hundertmal. Das Bild entsteht
        ''' deshalb einmal und teilt sich die Bildpunkte mit der Ebene (FromPixels kopiert nicht);
        ''' die Ebene lebt laenger als dieser Aufruf.
        '''
        ''' DIE EIGENEN METHODEN RECHNET ZUERST <see cref="PsdBlendLoop"/>, Byte fuer Byte gleich und viel
        ''' schneller. Hier weiter geht es mit den eingebauten Methoden und mit allem, was die Schleife
        ''' ablehnt.</summary>
        Private Shared Sub DrawLayerBitmap(canvas As SKCanvas, layer As SKBitmap, dx As Integer, dy As Integer, paint As SKPaint)
            If paint.Blender Is Nothing OrElse
               (layer.ColorType <> SKColorType.Bgra8888 AndAlso layer.ColorType <> SKColorType.Rgba8888) Then
                canvas.DrawBitmap(layer, dx, dy, paint)
                Return
            End If
            If TryDrawLayerWithBlendLoop(canvas, layer, dx, dy, paint) Then Return
            Dim w = layer.Width, h = layer.Height
            Dim tilesX = (w + BlenderTileSize - 1) \ BlenderTileSize
            Dim tilesY = (h + BlenderTileSize - 1) \ BlenderTileSize
            Dim occupied = New Boolean(tilesX * tilesY - 1) {}
            Dim stride = layer.RowBytes
            Dim pixels = layer.GetPixels()
            Parallel.For(0, tilesY,
                Sub(ty)
                    Dim y0 = ty * BlenderTileSize
                    Dim y1 = Math.Min(h, y0 + BlenderTileSize)
                    Dim row = New Byte(w * 4 - 1) {}
                    For y = y0 To y1 - 1
                        Marshal.Copy(pixels + y * stride, row, 0, row.Length)
                        For tx = 0 To tilesX - 1
                            If occupied(ty * tilesX + tx) Then Continue For
                            Dim x1 = Math.Min(w, (tx + 1) * BlenderTileSize)
                            For x = tx * BlenderTileSize To x1 - 1
                                If row(x * 4 + 3) <> 0 Then
                                    occupied(ty * tilesX + tx) = True
                                    Exit For
                                End If
                            Next
                        Next
                    Next
                End Sub)
            If Not occupied.Contains(True) Then Return
            Using pixmap = layer.PeekPixels(),
                  image = If(pixmap Is Nothing, SKImage.FromBitmap(layer), SKImage.FromPixels(pixmap))
                If DrawTileRunsParallel(canvas, image, occupied, tilesX, tilesY, w, h, dx, dy, paint) Then Return
                For ty = 0 To tilesY - 1
                    DrawTileRow(canvas, image, occupied, tilesX, ty, w, h, dx, dy, paint)
                Next
            End Using
        End Sub

        ''' <summary>Mischt eine Ebene mit einer Methode aus PsdBlendModes ueber die schnelle Schleife.
        ''' Liefert False, wenn das hier nicht geht; gezeichnet ist dann noch nichts.</summary>
        Private Shared Function TryDrawLayerWithBlendLoop(canvas As SKCanvas, layer As SKBitmap, dx As Integer, dy As Integer,
                                                          paint As SKPaint) As Boolean
            Dim methodName = PsdBlendModes.NameOfBlender(paint.Blender)
            If methodName Is Nothing Then Return False
            If paint.ColorFilter IsNot Nothing OrElse paint.ImageFilter IsNot Nothing OrElse paint.MaskFilter IsNot Nothing Then Return False
            Dim targetBitmap As SKBitmap = Nothing
            Dim offsetX = 0, offsetY = 0
            If Not TryResolveRasterTarget(canvas, dx, dy, targetBitmap, offsetX, offsetY) Then Return False
            Using target = targetBitmap.PeekPixels(), source = layer.PeekPixels()
                If target Is Nothing OrElse source Is Nothing Then Return False
                ' Was vorher gezeichnet wurde, muss in den Bildpunkten stehen, bevor die Schleife sie liest.
                canvas.Flush()
                Return PsdBlendLoop.TryBlend(target, source, methodName, paint.ColorF.Alpha, offsetX, offsetY, canvas.DeviceClipBounds)
            End Using
        End Function

        ''' <summary>Findet die Bitmap, in die <paramref name="canvas"/> zeichnet, und die Lage der Ebene
        ''' darin. Liefert False, wenn sie nicht gemeldet ist, die Lage keine ganzzahlige Verschiebung
        ''' oder der Ausschnitt kein Rechteck; dann muss die Zeichenflaeche selbst zeichnen.</summary>
        Private Shared Function TryResolveRasterTarget(canvas As SKCanvas, dx As Integer, dy As Integer, ByRef targetBitmap As SKBitmap,
                                                       ByRef offsetX As Integer, ByRef offsetY As Integer) As Boolean
            If Not canvas.IsClipRect Then Return False
            Dim matrix = canvas.TotalMatrix
            If matrix.ScaleX <> 1.0F OrElse matrix.ScaleY <> 1.0F OrElse matrix.SkewX <> 0.0F OrElse matrix.SkewY <> 0.0F OrElse
               matrix.Persp0 <> 0.0F OrElse matrix.Persp1 <> 0.0F OrElse matrix.Persp2 <> 1.0F Then Return False
            If matrix.TransX <> CSng(Math.Round(matrix.TransX)) OrElse matrix.TransY <> CSng(Math.Round(matrix.TransY)) Then Return False
            offsetX = CInt(matrix.TransX) + dx
            offsetY = CInt(matrix.TransY) + dy
            Return RasterTargets.TryGetValue(canvas, targetBitmap) AndAlso targetBitmap IsNot Nothing AndAlso
                   targetBitmap.Handle <> IntPtr.Zero
        End Function

        ''' <summary>Zeichnet die Laeufe belegter Kacheln EINER Kachelreihe.</summary>
        Private Shared Sub DrawTileRow(canvas As SKCanvas, image As SKImage, occupied As Boolean(), tilesX As Integer, ty As Integer,
                                       w As Integer, h As Integer, dx As Integer, dy As Integer, paint As SKPaint)
            Dim tx = 0
            While tx < tilesX
                If Not occupied(ty * tilesX + tx) Then
                    tx += 1
                    Continue While
                End If
                Dim runStart = tx
                While tx < tilesX AndAlso occupied(ty * tilesX + tx)
                    tx += 1
                End While
                Dim left = runStart * BlenderTileSize
                Dim top = ty * BlenderTileSize
                Dim right = Math.Min(w, tx * BlenderTileSize)
                Dim bottom = Math.Min(h, top + BlenderTileSize)
                canvas.DrawImage(image, New SKRect(left, top, right, bottom),
                                 New SKRect(left + dx, top + dy, right + dx, bottom + dy), paint)
            End While
        End Sub

        ''' <summary>Zu welcher Bitmap eine Zeichenflaeche gehoert. An die Bildpunkte einer SKCanvas
        ''' kommt man nicht heran; wer eine Flaeche fuer Objekte anlegt, meldet deshalb ihre Bitmap.
        ''' Der Eintrag haelt nichts am Leben und faellt mit der Flaeche weg.</summary>
        Private Shared ReadOnly RasterTargets As New System.Runtime.CompilerServices.ConditionalWeakTable(Of SKCanvas, SKBitmap)()

        ''' <summary>Meldet, dass <paramref name="canvas"/> unmittelbar in <paramref name="target"/>
        ''' zeichnet. Ohne die Meldung mischt <see cref="DrawLayerBitmap"/> auf einem Faden.</summary>
        Friend Shared Sub NoteRasterTarget(canvas As SKCanvas, target As SKBitmap)
            If canvas Is Nothing OrElse target Is Nothing Then Return
            RasterTargets.AddOrUpdate(canvas, target)
        End Sub

        ''' <summary>Ab so vielen belegten Kacheln lohnt das Verteilen auf die Kerne.</summary>
        Private Const ParallelBlendMinimumTiles As Integer = 64

        ''' <summary>Mischt die Kachelreihen nebeneinander auf allen Kernen. Liefert False, wenn das
        ''' hier nicht geht; dann zeichnet der Aufrufer der Reihe nach.
        '''
        ''' Skia rechnet einen Zeichenaufruf auf EINEM Faden, und ein SkSL-Blender ist dort der
        ''' ganze Preis. Die Kachelreihen treffen aber getrennte Zeilen des Ziels (ohne Skalierung,
        ''' an ganzzahligen Stellen), sie stoeren einander also nicht. Jede Reihe bekommt deshalb
        ''' eine eigene Zeichenflaeche UEBER DENSELBEN BILDPUNKTEN des Ziels, nur ueber ihre Zeilen,
        ''' und dieselbe Zeichenanweisung wie sonst: je Bildpunkt rechnet derselbe Blender dasselbe.
        '''
        ''' NUR, WO DAS ZIEL DAS HERGIBT: seine Bitmap muss gemeldet sein
        ''' (<see cref="NoteRasterTarget"/>), die Lage eine ganzzahlige Verschiebung und der
        ''' Ausschnitt ein Rechteck. Alles andere bleibt beim alten Weg. Innerhalb einer
        ''' Zwischenebene (SaveLayer) darf dieser Weg nicht laufen, sie haette eigene Bildpunkte;
        ''' die Ebenen der Objekte werden nirgends in einer gezeichnet.</summary>
        Private Shared Function DrawTileRunsParallel(canvas As SKCanvas, image As SKImage, occupied As Boolean(),
                                                     tilesX As Integer, tilesY As Integer, w As Integer, h As Integer,
                                                     dx As Integer, dy As Integer, paint As SKPaint) As Boolean
            If Environment.ProcessorCount < 2 Then Return False
            Dim count = 0
            For Each isOccupied In occupied
                If isOccupied Then count += 1
            Next
            If count < ParallelBlendMinimumTiles Then Return False
            Dim targetBitmap As SKBitmap = Nothing
            Dim offsetX = 0, offsetY = 0
            If Not TryResolveRasterTarget(canvas, dx, dy, targetBitmap, offsetX, offsetY) Then Return False
            Dim clip = canvas.DeviceClipBounds
            Using target = targetBitmap.PeekPixels()
                If target Is Nothing OrElse target.GetPixels() = IntPtr.Zero Then Return False
                Dim info = target.Info
                Dim targetPixels = target.GetPixels()
                Dim targetStride = target.RowBytes
                Dim clipLeft = Math.Max(0, clip.Left), clipRight = Math.Min(info.Width, clip.Right)
                Dim clipTop = Math.Max(0, clip.Top), clipBottom = Math.Min(info.Height, clip.Bottom)
                If clipRight <= clipLeft OrElse clipBottom <= clipTop Then Return True
                ' Was vorher gezeichnet wurde, muss in den Bildpunkten stehen, bevor andere Flaechen sie lesen.
                canvas.Flush()
                Parallel.For(0, tilesY,
                    Sub(ty)
                        Dim any = False
                        For tx = 0 To tilesX - 1
                            If occupied(ty * tilesX + tx) Then
                                any = True
                                Exit For
                            End If
                        Next
                        If Not any Then Return
                        Dim rowTop = Math.Max(clipTop, ty * BlenderTileSize + offsetY)
                        Dim rowBottom = Math.Min(clipBottom, Math.Min(h, (ty + 1) * BlenderTileSize) + offsetY)
                        If rowBottom <= rowTop Then Return
                        Dim bandInfo = New SKImageInfo(info.Width, rowBottom - rowTop, info.ColorType, info.AlphaType, info.ColorSpace)
                        Using surface = SKSurface.Create(bandInfo, targetPixels + rowTop * targetStride, targetStride),
                              bandPaint = paint.Clone()
                            If surface Is Nothing Then Throw New InvalidOperationException("Blend band surface could not be created")
                            Dim bandCanvas = surface.Canvas
                            bandCanvas.ClipRect(New SKRect(clipLeft, 0, clipRight, rowBottom - rowTop))
                            bandCanvas.Translate(offsetX - dx, offsetY - dy - rowTop)
                            DrawTileRow(bandCanvas, image, occupied, tilesX, ty, w, h, dx, dy, bandPaint)
                            bandCanvas.Flush()
                        End Using
                    End Sub)
            End Using
            Return True
        End Function

        Private Shared Function IsNormalAnnotationBlendMode(blendModeName As String) As Boolean
            Return Not PsdBlendModes.IsCustom(blendModeName) AndAlso ResolveAnnotationBlendMode(blendModeName) = SKBlendMode.SrcOver
        End Function

        Private Shared Sub ApplyCustomAnnotationBlender(paint As SKPaint, blendModeName As String)
            Dim blender = PsdBlendModes.GetBlender(blendModeName)
            If blender IsNot Nothing Then paint.Blender = blender
        End Sub

        Private Shared Function ResolveAnnotationBlendMode(blendModeName As String) As SKBlendMode
            Select Case If(blendModeName, "Normal").Trim().ToLowerInvariant()
                Case "multiply" : Return SKBlendMode.Multiply
                Case "screen" : Return SKBlendMode.Screen
                Case "overlay" : Return SKBlendMode.Overlay
                Case "darken" : Return SKBlendMode.Darken
                Case "lighten" : Return SKBlendMode.Lighten
                Case "colordodge" : Return SKBlendMode.ColorDodge
                Case "colorburn" : Return SKBlendMode.ColorBurn
                Case "hardlight" : Return SKBlendMode.HardLight
                Case "softlight", "psdsoftlight" : Return SKBlendMode.SoftLight
                Case "difference" : Return SKBlendMode.Difference
                Case "exclusion" : Return SKBlendMode.Exclusion
                Case "plus" : Return SKBlendMode.Plus
                Case "hue" : Return SKBlendMode.Hue
                Case "saturation" : Return SKBlendMode.Saturation
                Case "color" : Return SKBlendMode.Color
                Case "luminosity" : Return SKBlendMode.Luminosity
                Case Else : Return SKBlendMode.SrcOver
            End Select
        End Function

        ' ===================== Lage, Haerte und Ecken der Kontur =====================
        '
        ' Jede Objektart zeichnet ihre Kontur selbst, in rund zwanzig Routinen mit eigenem Stift.
        ' Statt jede um drei Schalter zu erweitern, holen sie ihren Konturstift aus EINER Fabrik
        ' (ObjectStrokePaint), und die liest, was fuer das gerade gezeichnete Objekt gilt: Breite mal
        ' Faktor, Linienverbindung und weiche Raender. Gesetzt wird das von DrawAnnotationShape fuer
        ' die Dauer des Zeichnens, auf dem zeichnenden Faden. Ohne Einstellung (mittig, Haerte 100,
        ' Ecken wie bisher) steht dort nichts, und jede Routine zeichnet genau wie vorher.
        '
        ' Innen und aussen entstehen aus der mittigen Kontur doppelter Breite und der Silhouette des
        ' Objekts: innen bleibt, was in der Silhouette liegt (DstIn), aussen, was ausserhalb liegt
        ' (DstOut). Dasselbe Muster wie beim Aufteilen fuer den Mischmodus (AnnotationFillOnly).

        Private NotInheritable Class ObjectStrokeStyle
            ''' <summary>Breite der Umrisskontur mal diesem Faktor (2 fuer innen und aussen).</summary>
            Public WidthFactor As Single = 1.0F
            ''' <summary>Umrisskontur gar nicht zeichnen (Fuellung und Silhouette).</summary>
            Public SkipOutline As Boolean
            ''' <summary>Linienverbindung statt der eigenen der Objektart; Nothing laesst sie.</summary>
            Public Join As SKStrokeJoin?
            ''' <summary>Weiche Raender: Gauss-Sigma in Bildpunkten, 0 fuer hart.</summary>
            Public BlurSigma As Single
            ''' <summary>Den INHALT eines Bildobjekts weglassen, nur seine Kontur zeichnen: der
            ''' Kontur-Durchgang von "Kontur mitmischen" aus (SplitsStrokeFromBlend). Bei den uebrigen
            ''' Arten genuegt dafuer die durchsichtige Fuellfarbe, ein Bild zeichnet sich aber
            ''' unabhaengig von ihr und stuende sonst doppelt da.</summary>
            Public HideContent As Boolean
            ''' <summary>Die Fuellung zeichnet nicht, sondern radiert (DstOut), was sie von der
            ''' darunterliegenden Kontur zudecken wuerde: der Konturdurchgang von Text und Symbol
            ''' ohne "Kontur mitmischen" (StrokeLiesUnderFill).</summary>
            Public FillErasesStroke As Boolean
        End Class

        ''' <summary>Der Fuellstift wird zum Radierer, siehe ObjectStrokeStyle.FillErasesStroke.</summary>
        Private Shared Sub ApplyFillEraser(paint As SKPaint)
            Dim style = _objectStrokeStyle
            If style Is Nothing OrElse Not style.FillErasesStroke Then Return
            paint.BlendMode = SKBlendMode.DstOut
        End Sub

        <ThreadStatic> Private Shared _objectStrokeStyle As ObjectStrokeStyle

        ''' <summary>Der Konturstift fuer den UMRISS eines Objekts. <paramref name="legacyJoin"/> und
        ''' <paramref name="cap"/> sind das, was die Objektart schon immer nahm.
        ''' <paramref name="outline"/> False fuer Linien IM Objekt (die Mittellinie von Kegel und
        ''' Pyramide): sie folgen weder Lage noch Breite, nur der Haerte.
        ''' <paramref name="localUnitsPerPixel"/>: wird unter einer Skalierung gezeichnet (SVG), rechnet
        ''' Skia auch den weichen Rand mit; er wird deshalb in lokale Einheiten umgerechnet.</summary>
        Private Shared Function ObjectStrokePaint(color As SKColor, width As Single,
                                                  Optional legacyJoin As SKStrokeJoin = SKStrokeJoin.Miter,
                                                  Optional cap As SKStrokeCap = SKStrokeCap.Butt,
                                                  Optional outline As Boolean = True,
                                                  Optional localUnitsPerPixel As Single = 1.0F) As SKPaint
            Dim paint = New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeWidth = width,
                                          .IsAntialias = True, .StrokeJoin = legacyJoin, .StrokeCap = cap}
            Dim style = _objectStrokeStyle
            If style Is Nothing Then Return paint
            If outline Then
                If style.SkipOutline Then paint.Color = SKColors.Transparent
                paint.StrokeWidth = width * style.WidthFactor
                If style.Join.HasValue Then paint.StrokeJoin = style.Join.Value
            End If
            If style.BlurSigma > 0.05F Then paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, style.BlurSigma * localUnitsPerPixel)
            Return paint
        End Function

        ''' <summary>Liegt die Kontur ueber der Fuellung? Bei Text und Symbol lag sie schon immer
        ''' DARUNTER (die Fuellung deckt ihre innere Haelfte). Sobald Lage, Haerte oder Ecken gelten,
        ''' muss sie darueber: sonst deckte die Fuellung die Innenkontur ganz zu. Ein Stil, der nur den
        ''' Inhalt eines Bildes weglaesst (HideContent), zaehlt nicht.</summary>
        Private Shared Function StrokeDrawsOnTop() As Boolean
            Dim style = _objectStrokeStyle
            If style Is Nothing Then Return False
            Return style.SkipOutline OrElse Math.Abs(style.WidthFactor - 1.0F) > 0.001F OrElse
                   style.Join.HasValue OrElse style.BlurSigma > 0.05F
        End Function

        ''' <summary>"Inside", "Center" oder "Outside"; alles andere ist mittig.</summary>
        Friend Shared Function NormalizedStrokePosition(value As String) As String
            Select Case If(value, "").Trim().ToLowerInvariant()
                Case "inside" : Return "Inside"
                Case "outside" : Return "Outside"
                Case Else : Return "Center"
            End Select
        End Function

        ''' <summary>Ob Lage, Haerte und Ecken fuer diese Objektart gelten. Nicht fuer reine Linien
        ''' (Linie, Pfeil, Spirale: dort IST die Kontur das Objekt, innen und aussen gibt es nicht),
        ''' den QR-Code (keine Kontur, die Farbe sind die Module), Pinselstriche und den Rahmen, der
        ''' seine Kontur in einem eigenen Durchgang zeichnet.</summary>
        Private Shared Function StrokeStyleApplies(kind As String) As Boolean
            Select Case kind
                Case "line", "arrow", "spiral", "qr", "qrcode", "qr-code", "brush", "eraser", "frame"
                    Return False
                Case Else
                    Return True
            End Select
        End Function

        ''' <summary>Wie weit die Kontur ueber die Objektkante hinausreicht, in Bildpunkten: mittig die
        ''' halbe Breite, aussen die ganze, innen nichts, dazu der weiche Rand. Fuer den Rand der
        ''' Anzeige-Bitmap (RenderAnnotationOverlaySk).</summary>
        Friend Shared Function ObjectStrokeReach(annotation As ImageAnnotation) As Single
            If annotation Is Nothing OrElse annotation.StrokeWidth <= 0 Then Return 0.0F
            Dim width = annotation.StrokeWidth
            Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
            If Not StrokeStyleApplies(kind) Then Return width / 2.0F
            Dim reach As Single
            Select Case NormalizedStrokePosition(annotation.StrokePosition)
                Case "Outside" : reach = width
                Case "Inside" : reach = 0.0F
                Case Else : reach = width / 2.0F
            End Select
            Return reach + 3.0F * StrokeBlurSigma(annotation.StrokeHardness, width)
        End Function

        ''' <summary>Weiche Raender aus der Haerte: bei 100 hart, bei 0 ein Sigma von einem Viertel
        ''' der Breite, sodass die Kontur zu beiden Raendern sichtbar auslaeuft.</summary>
        Private Shared Function StrokeBlurSigma(hardness As Single, width As Single) As Single
            Dim h = Math.Max(0.0F, Math.Min(100.0F, hardness)) / 100.0F
            Return (1.0F - h) * width / 4.0F
        End Function

        ' Zeichnet ein einzelnes Objekt anhand seiner Art (Kind) - wird sowohl für das normale
        ' Zeichnen als auch (auf einer separaten Offscreen-Maske) für Schatten/Glow in
        ' DrawAnnotationEffects wiederverwendet, damit beide Pfade exakt dieselbe Silhouette ergeben.
        '
        ' Hier sitzen Lage, Haerte und Ecken der Kontur (siehe oben); die Objektart selbst zeichnet
        ' DrawAnnotationShapeCore.
        Private Shared Sub DrawAnnotationShape(canvas As SKCanvas, kind As String, annotation As ImageAnnotation, rect As SKRect, x As Single, y As Single, maxWidth As Single, fontSize As Single, fill As SKColor, stroke As SKColor, strokeWidth As Single, alphaFactor As Single)
            Dim position = NormalizedStrokePosition(annotation.StrokePosition)
            Dim corners = If(annotation.StrokeCorners, "").Trim().ToLowerInvariant()
            Dim sigma = StrokeBlurSigma(annotation.StrokeHardness, Math.Max(1.0F, annotation.StrokeWidth))
            Dim styled = annotation.StrokeWidth > 0 AndAlso stroke.Alpha > 0 AndAlso StrokeStyleApplies(kind) AndAlso
                         (position <> "Center" OrElse sigma > 0.05F OrElse corners = "round" OrElse corners = "square")
            If Not styled Then
                DrawAnnotationShapeCore(canvas, kind, annotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                Return
            End If

            Dim join As SKStrokeJoin? = Nothing
            If corners = "round" Then join = SKStrokeJoin.Round
            If corners = "square" Then join = SKStrokeJoin.Miter
            Dim previous = _objectStrokeStyle
            ' Laeuft gerade der Kontur-Durchgang eines Bildes (HideContent), gilt das fuer jeden
            ' Teil-Durchgang weiter - nur die Silhouette braucht das Bild und setzt es selbst zurueck.
            Dim hideContent = previous IsNot Nothing AndAlso previous.HideContent
            ' Ebenso die radierende Fuellung im Konturdurchgang von Text und Symbol.
            Dim fillErases = previous IsNot Nothing AndAlso previous.FillErasesStroke
            Try
                If position = "Center" Then
                    _objectStrokeStyle = New ObjectStrokeStyle With {.Join = join, .BlurSigma = sigma, .HideContent = hideContent,
                                                                     .FillErasesStroke = fillErases}
                    DrawAnnotationShapeCore(canvas, kind, annotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                    Return
                End If

                If position = "Outside" Then
                    ' Erst Fuellung und innere Linien, ohne Umriss.
                    _objectStrokeStyle = New ObjectStrokeStyle With {.SkipOutline = True, .HideContent = hideContent,
                                                                     .FillErasesStroke = fillErases}
                    DrawAnnotationShapeCore(canvas, kind, annotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                End If

                ' Die Kontur doppelter Breite in eine eigene Ebene, dann mit der Silhouette beschneiden:
                ' innen samt Fuellung (die liegt ohnehin in der Silhouette), aussen nur der Ring.
                ' Die Ebene nur so gross wie Objekt, Kontur und weicher Rand: beim Speichern ist die
                ' Leinwand das ganze Bild. Text ragt ueber seinen Rahmen hinaus (lange Woerter, Pfad)
                ' und bekommt deshalb keine Grenze.
                Dim isText = kind = "text" OrElse kind = "" OrElse (kind = "watermark" AndAlso String.IsNullOrWhiteSpace(annotation.ImagePath))
                If isText Then
                    canvas.SaveLayer()
                Else
                    Dim margin = strokeWidth * 2.0F + 3.0F * sigma + 2.0F
                    canvas.SaveLayer(SKRect.Inflate(rect, margin, margin), Nothing)
                End If
                _objectStrokeStyle = New ObjectStrokeStyle With {.WidthFactor = 2.0F, .Join = join, .BlurSigma = sigma, .HideContent = hideContent,
                                                                 .FillErasesStroke = fillErases}
                If position = "Outside" Then
                    DrawAnnotationShapeCore(canvas, kind, AnnotationStrokeOnly(annotation), rect, x, y, maxWidth, fontSize,
                                            SKColors.Transparent, stroke, strokeWidth, alphaFactor)
                Else
                    DrawAnnotationShapeCore(canvas, kind, annotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                End If
                Using clipPaint = New SKPaint With {.BlendMode = If(position = "Outside", SKBlendMode.DstOut, SKBlendMode.DstIn)}
                    canvas.SaveLayer(clipPaint)
                    DrawAnnotationSilhouette(canvas, kind, annotation, rect, x, y, maxWidth, fontSize, strokeWidth)
                    canvas.Restore()
                End Using
                canvas.Restore()
            Finally
                _objectStrokeStyle = previous
            End Try
        End Sub

        ''' <summary>Die Flaeche des Objekts ohne Umriss, deckend: Fuellung in Weiss, als Vollfarbe,
        ''' bei voller Deckkraft. Ein Bild bringt seine eigene Deckung mit.</summary>
        Private Shared Sub DrawAnnotationSilhouette(canvas As SKCanvas, kind As String, annotation As ImageAnnotation, rect As SKRect,
                                                    x As Single, y As Single, maxWidth As Single, fontSize As Single, strokeWidth As Single)
            Dim solid = annotation.Clone()
            solid.FillKind = "Solid"
            solid.GradientStops = ""
            solid.FillColor = "#FFFFFFFF"
            solid.FillColor2 = "#FFFFFFFF"
            solid.Opacity = 100
            Dim previous = _objectStrokeStyle
            _objectStrokeStyle = New ObjectStrokeStyle With {.SkipOutline = True}
            Try
                DrawAnnotationShapeCore(canvas, kind, solid, rect, x, y, maxWidth, fontSize, SKColors.White, SKColors.Transparent, strokeWidth, 1.0F)
            Finally
                _objectStrokeStyle = previous
            End Try
        End Sub

        Private Shared Sub DrawAnnotationShapeCore(canvas As SKCanvas, kind As String, annotation As ImageAnnotation, rect As SKRect, x As Single, y As Single, maxWidth As Single, fontSize As Single, fill As SKColor, stroke As SKColor, strokeWidth As Single, alphaFactor As Single)
            ' Der Verlauf EINMAL aus dem Objekt, mit seiner Deckkraft in jedem Stopp. Nothing bei
            ' Vollfarbe; dann gilt fill.
            Dim gradient = GradientFillSpec.FromAnnotation(annotation)?.WithAlphaFactor(alphaFactor)
            Select Case kind
                Case "frame"
                    ' Der Rahmen sitzt am Rechteck des Objekts, und das ist beim Rahmen immer das
                    ' ganze Bild (siehe ComputeAnnotationRect) - er bleibt damit an der Bildkante,
                    ' auch wenn spaeter zugeschnitten oder die Leinwand geaendert wird.
                    DrawFrameOnCanvas(canvas, rect, annotation.FrameSizePercent / 100.0F, fill,
                                      annotation.FrameCornerRadiusPercent / 100.0F, annotation.FrameEffect,
                                      gradient, annotation.FrameSymbol, annotation.FrameSymbolSpacingPercent,
                                      annotation.FrameSymbolRotate, stroke, annotation.StrokeWidth,
                                      annotation.FrameMarginPercent / 100.0F,
                                      FrameKeylineColorFor(annotation, fill, alphaFactor),
                                      annotation.FrameKeylineWidthPercent / 100.0F,
                                      annotation.FrameFilmOrientation,
                                      annotation.FrameKeylineInsetPercent / 100.0F)
                Case "rectangle", "rect", "selectionfill"
                    DrawShape(canvas, rect, fill, stroke, strokeWidth, False, gradient)
                Case "roundedrectangle", "rounded-rectangle"
                    DrawRoundedRectangle(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "ellipse", "circle"
                    DrawShape(canvas, rect, fill, stroke, strokeWidth, True, gradient)
                Case "square"
                    DrawSquare(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "triangle"
                    DrawTriangle(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "cone"
                    DrawCone(canvas, rect, fill, stroke, strokeWidth)
                Case "pyramid"
                    DrawPyramid(canvas, rect, fill, stroke, strokeWidth)
                Case "trapezoid"
                    DrawTrapezoid(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "diamond"
                    DrawDiamond(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "polygon"
                    DrawRegularPolygon(canvas, rect, 6, fill, stroke, strokeWidth, gradient)
                Case "star"
                    DrawStar(canvas, rect, 5, 0.45F, fill, stroke, strokeWidth, gradient)
                Case "doublestar", "double-star"
                    DrawStar(canvas, rect, 8, 0.42F, fill, stroke, strokeWidth, gradient)
                Case "spiral"
                    DrawSpiral(canvas, rect, stroke, strokeWidth)
                Case "droplet"
                    DrawDroplet(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "ellipsespeechbubble", "ellipse-speech-bubble"
                    DrawEllipseSpeechBubble(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "rectspeechbubble", "rect-speech-bubble"
                    DrawRectSpeechBubble(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "speechbubble", "speech-bubble", "bubble"
                    DrawSpeechBubble(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "heart"
                    DrawHeart(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "cloud"
                    DrawCloud(canvas, rect, fill, stroke, strokeWidth, gradient)
                Case "path"
                    ' Der freie Pfad geht durch DIESELBE Fuell- und Konturroutine wie jede andere
                    ' Form - Verlauf, Schatten, Leuchten und Mischmethode gelten damit unveraendert.
                    Using freePath = BuildFreePath(rect, annotation.PathPoints, annotation.PathClosed)
                        If freePath IsNot Nothing Then
                            DrawClosedPath(canvas, freePath, fill, stroke, strokeWidth, rect, gradient)
                        End If
                    End Using
                Case "line"
                    DrawLine(canvas, rect, stroke, strokeWidth, False)
                Case "arrow"
                    DrawLine(canvas, rect, stroke, strokeWidth, True)
                Case "symbol"
                    DrawSingleGlyph(canvas, If(String.IsNullOrWhiteSpace(annotation.Text), "★", annotation.Text), rect, fill, stroke, annotation.StrokeWidth, annotation.FontFamily)
                Case "qr", "qrcode", "qr-code"
                    ' Beim QR-Code ist FillColor die Hintergrundfarbe, StrokeColor die Modulfarbe.
                    DrawQrCode(canvas, If(String.IsNullOrWhiteSpace(annotation.Text), "FerrumPix", annotation.Text), rect, stroke, fill)
                Case "image", "selectionimage"
                    ' Ohne Seitenverhaeltnis-Sperre wird das Bild auf die Objekt-Box gestreckt.
                    DrawImageAnnotation(canvas, annotation.ImagePath, rect, annotation.Opacity, stroke, annotation.StrokeWidth, stretchToFill:=(kind = "selectionimage" OrElse Not annotation.LockAspect))
                Case "svg"
                    DrawSvgAnnotation(canvas, annotation.ImagePath, rect, fill, stroke, strokeWidth, gradient)
                Case "watermark"
                    If Not String.IsNullOrWhiteSpace(annotation.ImagePath) Then
                        DrawImageAnnotation(canvas, annotation.ImagePath, rect, annotation.Opacity, stroke, annotation.StrokeWidth, stretchToFill:=Not annotation.LockAspect)
                    Else
                        Dim watermark = If(String.IsNullOrWhiteSpace(annotation.Text), "FerrumPix", annotation.DisplayText())
                        ' Pfad-Parameter durchreichen wie beim normalen Text: der Renderer kann
                        ' das laengst, hier wurden sie nur nicht weitergegeben - das Wasserzeichen
                        ' blieb dadurch immer gerade.
                        ' Ein Text-Wasserzeichen verwendet dieselbe Deckkraft wie jedes andere
                        ' Textobjekt. Die frühere Sonderregel begrenzte eine volle Füllfarbe hier
                        ' auf Alpha 130 (ca. 51 %) – unabhängig von der Deckkraft-Einstellung.
                        DrawAnnotationText(canvas, watermark, x, y, maxWidth, fontSize, fill, stroke, annotation.StrokeWidth, annotation.FontFamily, rect, gradient, annotation.TextPathKind, annotation.TextPathInverted, annotation.TextPathBend, annotation.TextPathStartOffset, annotation.LetterSpacingPercent, annotation.Bold, annotation.Italic, annotation.TextAlignment, annotation.PathPoints, annotation.PathClosed, annotation.LineSpacingPercent)
                    End If
                Case Else
                    If Not String.IsNullOrWhiteSpace(annotation.Text) Then
                        DrawAnnotationText(canvas, annotation.DisplayText(), x, y, maxWidth, fontSize, fill, stroke, annotation.StrokeWidth, annotation.FontFamily, rect, gradient, annotation.TextPathKind, annotation.TextPathInverted, annotation.TextPathBend, annotation.TextPathStartOffset, annotation.LetterSpacingPercent, annotation.Bold, annotation.Italic, annotation.TextAlignment, annotation.PathPoints, annotation.PathClosed, annotation.LineSpacingPercent)
                    End If
            End Select
        End Sub

        ''' <summary>Regler "Weichzeichnen" (0-100) -> Gauss-Sigma, bemessen an der Objektgroesse.
        ''' Der Faktor lag bei 0.6, solange die Weichzeichnung wirkungslos war (MaskFilter bei
        ''' DrawBitmap, siehe unten) - er war nie an einem sichtbaren Ergebnis geeicht. Mit wirksamem
        ''' Blur war damit schon der Standardwert 6 stark verwaschen und die obere Haelfte des Reglers
        ''' loeste den Schatten vollstaendig auf. Erst 0.15, dann 0.075: gemessen wurde nicht die
        ''' Deckung in der Schattenmitte (die bleibt hoch), sondern der SICHTBARE Saum neben dem
        ''' Objekt - und dessen Kontrast steckt fast ganz in der ersten Reglerhaelfte (Deckung 254 bei
        ''' Regler 10, 177 bei 50, danach nur noch 161/153). Groesseres Sigma verteilt den Schatten
        ''' dann bloss breiter, statt ihn sichtbar zu veraendern. Mit 0.075 liegt das alte Verhalten
        ''' bei Regler 50 am Ende des Reglers, und der ganze Weg ist nutzbar
        ''' ("macht nur bis zur Haelfte Sinn, danach ist der Schatten quasi weg").</summary>
        Private Const ShadowBlurSigmaFactor As Single = 0.075F

        ''' <summary>Grenzen, in denen das Glühen gerechnet wird (siehe DrawAnnotationEffects). Die Kosten
        ''' hängen an FLÄCHE × RADIUS, deshalb müssen beide gedeckelt werden: Skias Dilate kostet linear im
        ''' Radius, und der Radius wächst mit der Objektgröße - aber auch ein kleiner Radius auf einer sehr
        ''' großen Maske ist teuer. Was darüber liegt, wird verkleinert gerechnet und wieder hochgezogen.</summary>
        Private Const MaxGlowDilatePx As Single = 12.0F
        Private Const MaxGlowDim As Single = 512.0F

        ''' <summary>Rendert das Objekt einmal auf eine transparente Offscreen-Maske derselben
        ''' Canvas-Größe, färbt diese Silhouette per SKBlendMode.SrcIn auf Schatten-/Glow-Farbe um,
        ''' blurrt sie und komponiert sie (versetzt bzw. additiv) VOR dem eigentlichen Objekt auf den
        ''' Haupt-Canvas.
        '''
        ''' Die Maske wird nur so groß wie nötig (Objekt-Bounds + Blur/Versatz-Rand) statt
        ''' bildschirmfüllend angelegt - bei größeren Fotos und häufigen Live-Neuzeichnungen
        ''' (z.B. während des Verschiebens per Slider) spart das pro Aufruf eine große
        ''' Bitmap-Allokation samt Blur über die gesamte Canvas. Bei rotierten Objekten (der
        ''' Canvas hat zu diesem Zeitpunkt schon die RotateDegrees-Transformation aktiv, siehe
        ''' ApplyAnnotations) ist die tatsächliche Bildschirm-Bounding-Box in unrotierten
        ''' rect-Koordinaten nicht trivial zu bestimmen - dort bleibt es beim sicheren,
        ''' bildschirmfüllenden Fallback.</summary>
        ''' <param name="inner">False: Schatten und Gluehen AUSSEN, vor dem Objekt zu zeichnen. True: die
        ''' INNEREN, nach dem Objekt, auf seine Flaeche beschnitten (DrawInnerSilhouetteEffects). Beide
        ''' Durchgaenge bauen dieselbe Silhouette.</param>
        Private Shared Sub DrawAnnotationEffects(canvas As SKCanvas, kind As String, annotation As ImageAnnotation, rect As SKRect, x As Single, y As Single, maxWidth As Single, fontSize As Single, fill As SKColor, stroke As SKColor, strokeWidth As Single, alphaFactor As Single, canvasWidth As Integer, canvasHeight As Integer,
                                                 Optional inner As Boolean = False)
            ' Bewusst relativ zur Objekt-Bounding-Box (nicht zur ganzen Canvas wie bei RetouchRadius/
            ' BrushSize) skaliert: bei kleinem Text auf einem großen Foto wäre ein an der Canvas-Größe
            ' bemessener Blur-Radius so riesig, dass er sich fast unsichtbar verwaschen würde (genau das
            ' Problem "Glow hat bei Text keine Auswirkung") - Text-/Objektgröße variiert unabhängig von
            ' der Fotoauflösung, der Effekt soll aber immer proportional zum jeweiligen Objekt wirken.
            ' Skalierungsfaktor 0.4 (vormals 0.12): bei 0.12 blieb der Blur-Radius bei üblichen
            ' Slider-Werten (Default Glow damals 10, Shadow 6) so klein (wenige Zehntel-Prozent der
            ' Objektgröße), dass er komplett unter dem später deckend gezeichneten Objekt
            ' verschwand - "Glow wirkungslos"/"Shadow-Stärke ohne Auswirkung".
            Dim objSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
            ' Glühen als echtes AUSSEN-Glühen: die Silhouette wird per Dilate nach außen vergrößert und
            ' erst danach weich gezeichnet. Ein reiner (großer) Gauß-Blur verteilt die Glow-Energie so
            ' dünn, dass außerhalb des Objekts fast nichts sichtbar bleibt ("Glühen bleibt in den
            ' Objektgrenzen") - mit Dilate reicht das Glühen sichtbar und deckend über die Kante hinaus.
            Dim glowReach = objSize * Clamp(annotation.GlowBlur, 0, 100) / 100.0F * 1.5F
            Dim glowDilate = Math.Max(0, CInt(Math.Round(glowReach * 0.5F)))
            Dim glowSigma = Math.Max(0.1F, glowReach * 0.17F)
            Dim glowMaskReach = glowDilate + 3.0F * glowSigma
            Dim shadowBlurPx = objSize * Clamp(annotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor
            Dim offsetX = objSize * annotation.ShadowOffsetXPercent / 100.0F
            Dim offsetY = objSize * annotation.ShadowOffsetYPercent / 100.0F

            Dim maskLeft As Integer = 0
            Dim maskTop As Integer = 0
            Dim maskWidth = canvasWidth
            Dim maskHeight = canvasHeight
            If Math.Abs(annotation.RotationDegrees) <= 0.01F Then
                Dim pad = Math.Max(glowMaskReach, shadowBlurPx * 3.0F) + Math.Max(Math.Abs(offsetX), Math.Abs(offsetY)) + 4.0F
                ' Text an Pfad: die Glyphen ragen bis zu einer Schrifthoehe ueber das
                ' Layout-Rechteck hinaus. Ohne den Zusatzrand beschneidet der Masken-Ausschnitt
                ' die Silhouette - Schatten/Gluehen fehlten an den Enden des gebogenen Textes
                ' bzw. brachen hart ab.
                If Not String.IsNullOrWhiteSpace(annotation.TextPathKind) Then
                    pad += annotation.FontSizePixels * ComputeTextPathFitRatio(annotation) * 1.2F
                End If
                maskLeft = Math.Max(0, CInt(Math.Floor(rect.Left - pad)))
                maskTop = Math.Max(0, CInt(Math.Floor(rect.Top - pad)))
                Dim maskRight = Math.Min(canvasWidth, CInt(Math.Ceiling(rect.Right + pad)))
                Dim maskBottom = Math.Min(canvasHeight, CInt(Math.Ceiling(rect.Bottom + pad)))
                maskWidth = Math.Max(1, maskRight - maskLeft)
                maskHeight = Math.Max(1, maskBottom - maskTop)
            End If

            Using mask = New SKBitmap(maskWidth, maskHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
                Using maskCanvas = New SKCanvas(mask)
                    maskCanvas.Clear(SKColors.Transparent)
                    maskCanvas.Translate(-maskLeft, -maskTop)
                    DrawAnnotationShape(maskCanvas, kind, annotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                End Using
                If inner Then
                    DrawInnerSilhouetteEffects(canvas, mask, maskLeft, maskTop, maskWidth, maskHeight, rect, annotation, alphaFactor)
                Else
                    DrawSilhouetteEffects(canvas, mask, maskLeft, maskTop, maskWidth, maskHeight, rect, annotation, alphaFactor)
                End If
            End Using
        End Sub

        ''' <summary>Innenschatten und inneres Gluehen AUF einer fertigen Silhouette, gezeichnet NACH
        ''' dem Objekt. Masse und Formeln wie aussen (DrawSilhouetteEffects), damit derselbe Regler
        ''' innen und aussen gleich weit reicht.
        '''
        ''' Beide entstehen aus dem GEGENSTUECK der Silhouette, also allem ausserhalb des Objekts:
        ''' - Innenschatten: das Gegenstueck um den Versatz verschoben und weichgezeichnet. Bei Licht
        '''   von oben links (Versatz nach unten rechts) faellt er an die obere linke Innenkante, wie in
        '''   den ueblichen Programmen.
        ''' - Inneres Gluehen: das Gegenstueck nach innen ausgebreitet (Dilate) und weichgezeichnet.
        ''' Danach wird beides auf die Silhouette beschnitten (DstIn): es bleibt auf der Flaeche, und
        ''' eine halb deckende Fuellung traegt es auch nur halb. Groesse und Abrunden gelten nur aussen.
        '''
        ''' Am Rand der Maske endet das Gegenstueck; die Maske hat aber ringsum mindestens so viel Platz,
        ''' wie Versatz und Weichzeichnung reichen (DrawAnnotationEffects), dort liegt nichts vom Objekt.</summary>
        Friend Shared Sub DrawInnerSilhouetteEffects(canvas As SKCanvas, mask As SKBitmap,
                                                     maskLeft As Integer, maskTop As Integer,
                                                     maskWidth As Integer, maskHeight As Integer,
                                                     rect As SKRect, annotation As ImageAnnotation, alphaFactor As Single,
                                                     Optional target As SKBitmap = Nothing)
            Dim innerShadow = annotation.ShadowEnabled AndAlso ImageAnnotation.EffectDrawsInside(annotation.ShadowPlacement)
            Dim innerGlow = annotation.GlowEnabled AndAlso ImageAnnotation.EffectDrawsInside(annotation.GlowPlacement)
            If Not innerShadow AndAlso Not innerGlow Then Return
            ' In Bändern nur, wenn die Maske genau die Bitmap unter der Leinwand deckt und die Leinwand
            ' nichts verschiebt (die Auswahlebene, CompositeLayerEffects); siehe DrawClippedToSilhouette.
            Dim banded = target IsNot Nothing AndAlso Not SerialGeometryForChecks AndAlso
                         maskLeft = 0 AndAlso maskTop = 0 AndAlso canvas.TotalMatrix.IsIdentity AndAlso
                         canvas.DeviceClipBounds = New SKRectI(0, 0, maskWidth, maskHeight) AndAlso
                         target.Width = maskWidth AndAlso target.Height = maskHeight AndAlso
                         CLng(maskWidth) * maskHeight >= BandedEffectsMinPixels
            If Not banded Then target = Nothing

            Dim objSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
            Dim glowReach = objSize * Clamp(annotation.GlowBlur, 0, 100) / 100.0F * 1.5F
            Dim glowDilate = Math.Max(0, CInt(Math.Round(glowReach * 0.5F)))
            Dim glowSigma = Math.Max(0.1F, glowReach * 0.17F)
            Dim shadowBlurPx = objSize * Clamp(annotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor
            Dim offsetX = objSize * annotation.ShadowOffsetXPercent / 100.0F
            Dim offsetY = objSize * annotation.ShadowOffsetYPercent / 100.0F

            ' Das Gegenstueck: ueberall deckend, wo die Silhouette es nicht ist.
            Using inverse = New SKBitmap(maskWidth, maskHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
                If banded Then
                    Using maskImage = ShareBitmapPixels(mask)
                        DrawInRowBands(inverse, BandedEffectsRows,
                                       Sub(inverseCanvas)
                                           inverseCanvas.Clear(SKColors.Black)
                                           Using knockOut = New SKPaint With {.BlendMode = SKBlendMode.DstOut}
                                               inverseCanvas.DrawImage(maskImage, 0, 0, knockOut)
                                           End Using
                                       End Sub)
                    End Using
                Else
                    Using inverseCanvas = New SKCanvas(inverse)
                        inverseCanvas.Clear(SKColors.Black)
                        Using knockOut = New SKPaint With {.BlendMode = SKBlendMode.DstOut}
                            inverseCanvas.DrawBitmap(mask, 0, 0, knockOut)
                        End Using
                    End Using
                End If

                If innerGlow Then
                    Dim glowColor = ApplyAlpha(ParseColor(annotation.GlowColor, SKColors.Yellow), alphaFactor * Clamp(annotation.GlowStrength, 0, 100) / 100.0F)
                    ' Kleiner gerechnet wie aussen: Dilate kostet linear im Radius (siehe dort).
                    Dim glowScale = 1.0F
                    If glowDilate > MaxGlowDilatePx Then glowScale = MaxGlowDilatePx / CSng(glowDilate)
                    Dim longestSide = CSng(Math.Max(maskWidth, maskHeight))
                    If longestSide > MaxGlowDim Then glowScale = Math.Min(glowScale, MaxGlowDim / longestSide)
                    Dim glowW = Math.Max(1, CInt(Math.Round(maskWidth * glowScale)))
                    Dim glowH = Math.Max(1, CInt(Math.Round(maskHeight * glowScale)))
                    Dim scaledDilate = Math.Max(0, CInt(Math.Round(glowDilate * glowScale)))
                    Dim scaledSigma = Math.Max(0.1F, glowSigma * glowScale)
                    ' Erst verkleinern, dann filtern: unter einer skalierten Leinwand rechnete Skia die
                    ' Radien von Dilate und Blur noch einmal mit, sie waeren doppelt verkleinert.
                    Using inverseSmall = New SKBitmap(glowW, glowH, SKColorType.Rgba8888, SKAlphaType.Premul)
                        Using smallCanvas = New SKCanvas(inverseSmall)
                            smallCanvas.Clear(SKColors.Transparent)
                            DrawBitmapSampled(smallCanvas, inverse, New SKRect(0, 0, maskWidth, maskHeight),
                                              New SKRect(0, 0, glowW, glowH), SamplingHigh, Nothing)
                        End Using
                        Using glowSmall = New SKBitmap(glowW, glowH, SKColorType.Rgba8888, SKAlphaType.Premul)
                            Using glowCanvas = New SKCanvas(glowSmall)
                                glowCanvas.Clear(SKColors.Transparent)
                                DrawSpreadGlow(glowCanvas, inverseSmall, glowColor, scaledDilate, scaledSigma, antialias:=True)
                            End Using
                            DrawClippedToSilhouette(canvas, mask, maskLeft, maskTop, maskWidth, maskHeight,
                                                    Sub(layerCanvas)
                                                        DrawBitmapSampled(layerCanvas, glowSmall,
                                                                          New SKRect(0, 0, glowW, glowH),
                                                                          New SKRect(0, 0, maskWidth, maskHeight),
                                                                          SamplingHigh, Nothing)
                                                    End Sub, target, BandedEffectsRows)
                        End Using
                    End Using
                End If

                If innerShadow Then
                    Dim shadowColor = ApplyAlpha(ParseColor(annotation.ShadowColor, New SKColor(0, 0, 0, 128)), alphaFactor * Clamp(annotation.ShadowStrength, 0, 100) / 100.0F)
                    Dim shadowSigma = Math.Max(0.1F, shadowBlurPx)
                    ' Bänder lesen das Gegenstück über seinen Punkten statt je eine Kopie anzulegen.
                    Using inverseImage = If(banded, ShareBitmapPixels(inverse), Nothing)
                        DrawClippedToSilhouette(canvas, mask, maskLeft, maskTop, maskWidth, maskHeight,
                                                Sub(layerCanvas)
                                                    Using shadowColorFilter = SKColorFilter.CreateBlendMode(shadowColor, SKBlendMode.SrcIn)
                                                        Using shadowImageFilter = SKImageFilter.CreateBlur(shadowSigma, shadowSigma)
                                                            Using paint = New SKPaint With {.ColorFilter = shadowColorFilter, .ImageFilter = shadowImageFilter}
                                                                If inverseImage Is Nothing Then
                                                                    layerCanvas.DrawBitmap(inverse, offsetX, offsetY, paint)
                                                                Else
                                                                    layerCanvas.DrawImage(inverseImage, offsetX, offsetY, paint)
                                                                End If
                                                            End Using
                                                        End Using
                                                    End Using
                                                End Sub, target,
                                                Math.Max(BandedEffectsRows, 4 * CInt(Math.Ceiling(3.0F * shadowSigma))))
                    End Using
                End If
            End Using
        End Sub

        ''' <summary>Zeichnet <paramref name="draw"/> in eine eigene Ebene der Maskengroesse, behaelt
        ''' davon nur, was in der Silhouette liegt (DstIn mit ihrer Deckung), und legt das Ergebnis
        ''' an die Stelle der Maske.
        '''
        ''' Mit <paramref name="target"/> (der Bitmap unter <paramref name="canvas"/>, Maske bei 0/0,
        ''' Leinwand ohne Matrix und Ausschnitt, geprüft in DrawInnerSilhouetteEffects) läuft jede
        ''' Stufe Band für Band auf mehreren Kernen (DrawInRowBands): Zeichnung in die Ebene in
        ''' Bändern von <paramref name="rows"/> Zeilen, Beschneiden und Mischen in schmalen Bändern.
        ''' Dieselben Zeichnungen wie am Stück, bytegleich (Prüfung "Effekte: Schatten und Glühen in
        ''' Bändern bytegleich zum Lauf am Stück").</summary>
        Private Shared Sub DrawClippedToSilhouette(canvas As SKCanvas, mask As SKBitmap,
                                                   maskLeft As Integer, maskTop As Integer,
                                                   maskWidth As Integer, maskHeight As Integer,
                                                   draw As Action(Of SKCanvas),
                                                   Optional target As SKBitmap = Nothing, Optional rows As Integer = 0)
            Using layer = New SKBitmap(maskWidth, maskHeight, SKColorType.Rgba8888, SKAlphaType.Premul)
                If target IsNot Nothing Then
                    DrawInRowBands(layer, Math.Max(BandedEffectsRows, rows),
                                   Sub(layerCanvas)
                                       layerCanvas.Clear(SKColors.Transparent)
                                       draw(layerCanvas)
                                   End Sub)
                    Using maskImage = ShareBitmapPixels(mask)
                        DrawInRowBands(layer, BandedEffectsRows,
                                       Sub(layerCanvas)
                                           Using clip = New SKPaint With {.BlendMode = SKBlendMode.DstIn}
                                               layerCanvas.DrawImage(maskImage, 0, 0, clip)
                                           End Using
                                       End Sub)
                    End Using
                    Using layerImage = ShareBitmapPixels(layer)
                        DrawInRowBands(target, BandedEffectsRows,
                                       Sub(targetCanvas)
                                           Using paint = New SKPaint With {.BlendMode = SKBlendMode.SrcOver, .IsAntialias = True}
                                               targetCanvas.DrawImage(layerImage, maskLeft, maskTop, paint)
                                           End Using
                                       End Sub)
                    End Using
                    Return
                End If
                Using layerCanvas = New SKCanvas(layer)
                    layerCanvas.Clear(SKColors.Transparent)
                    draw(layerCanvas)
                    Using clip = New SKPaint With {.BlendMode = SKBlendMode.DstIn}
                        layerCanvas.DrawBitmap(mask, 0, 0, clip)
                    End Using
                End Using
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.SrcOver, .IsAntialias = True}
                    canvas.DrawBitmap(layer, maskLeft, maskTop, paint)
                End Using
            End Using
        End Sub

        ''' <summary>Glühen und Schatten aus einer fertigen Silhouette: <paramref name="mask"/> (RGBA,
        ''' deckend wo das Objekt ist) liegt bei <paramref name="maskLeft"/>/<paramref name="maskTop"/>
        ''' auf der Leinwand. Alle Maße in Prozent der kleineren Kante von <paramref name="rect"/>.
        ''' Gebraucht vom Objekt (DrawAnnotationEffects) und von der Auswahlebene
        ''' (CompositeLayerEffects) - EINE Rechnung für beide, damit Schatten und Glühen überall
        ''' gleich aussehen. Die Werte kommen aus <paramref name="annotation"/>.</summary>
        Friend Shared Sub DrawSilhouetteEffects(canvas As SKCanvas, mask As SKBitmap,
                                                maskLeft As Integer, maskTop As Integer,
                                                maskWidth As Integer, maskHeight As Integer,
                                                rect As SKRect, annotation As ImageAnnotation, alphaFactor As Single)
            Using effects = SilhouetteEffects.Prepare(mask, maskWidth, maskHeight, rect, annotation, alphaFactor)
                effects.DrawGlow(canvas, maskLeft, maskTop)
                effects.DrawShadow(canvas, maskLeft, maskTop, Nothing)
            End Using
        End Sub

        ''' <summary>Glühen und Schatten außen, vorbereitet für eine oder mehrere Zeichnungen: das
        ''' verkleinert gerechnete Glühen und die Quelle des Schattens entstehen EINMAL, gezeichnet
        ''' werden sie danach am Stück (DrawSilhouetteEffects) oder Band für Band auf eine eigene Ebene
        ''' (CompositeLayerEffectsInBands). Jede Zeichnung ist genau die frühere; geteilt ist nur
        ''' die Vorbereitung.</summary>
        Friend NotInheritable Class SilhouetteEffects
            Implements IDisposable

            Private _glowSmall As SKBitmap
            Private _glowWidth As Integer
            Private _glowHeight As Integer
            Private _maskWidth As Integer
            Private _maskHeight As Integer
            Private _shadowSource As SKBitmap
            Private _roundedShadowMask As SKBitmap
            Private _shadowColor As SKColor
            Private _shadowScale As Single = 1.0F
            Private _shadowSigma As Single
            Private _rect As SKRect
            Private _offsetX As Single
            Private _offsetY As Single

            ''' <summary>Wahr, wenn ein Glühen außen gezeichnet wird.</summary>
            Friend ReadOnly Property HasGlow As Boolean
                Get
                    Return _glowSmall IsNot Nothing
                End Get
            End Property

            ''' <summary>Die Quelle des Schattens (Silhouette oder ihre abgerundete Fassung);
            ''' Nothing, wenn kein Schatten außen gezeichnet wird.</summary>
            Friend ReadOnly Property ShadowSource As SKBitmap
                Get
                    Return _shadowSource
                End Get
            End Property

            ''' <summary>Wie weit die Weichzeichnung des Schattens auf der Leinwand reicht (dreimal
            ''' Sigma, aufgerundet); bemisst die Bänder, nicht das Ergebnis.</summary>
            Friend ReadOnly Property ShadowReach As Integer
                Get
                    If _shadowSource Is Nothing Then Return 0
                    Return CInt(Math.Ceiling(3.0F * _shadowSigma * _shadowScale))
                End Get
            End Property

            Friend Shared Function Prepare(mask As SKBitmap, maskWidth As Integer, maskHeight As Integer,
                                           rect As SKRect, annotation As ImageAnnotation, alphaFactor As Single) As SilhouetteEffects
                Dim effects = New SilhouetteEffects()
                Try
                    effects.PrepareCore(mask, maskWidth, maskHeight, rect, annotation, alphaFactor)
                    Return effects
                Catch
                    effects.Dispose()
                    Throw
                End Try
            End Function

            Private Sub PrepareCore(mask As SKBitmap, maskWidth As Integer, maskHeight As Integer,
                                    rect As SKRect, annotation As ImageAnnotation, alphaFactor As Single)
                ' Dieselben Formeln wie in DrawAnnotationEffects, das damit den Rand der Maske bemisst.
                Dim objSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
                Dim glowReach = objSize * Clamp(annotation.GlowBlur, 0, 100) / 100.0F * 1.5F
                Dim glowDilate = Math.Max(0, CInt(Math.Round(glowReach * 0.5F)))
                Dim glowSigma = Math.Max(0.1F, glowReach * 0.17F)
                Dim shadowBlurPx = objSize * Clamp(annotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor
                Dim offsetX = objSize * annotation.ShadowOffsetXPercent / 100.0F
                Dim offsetY = objSize * annotation.ShadowOffsetYPercent / 100.0F
                _maskWidth = maskWidth
                _maskHeight = maskHeight

                If annotation.GlowEnabled AndAlso ImageAnnotation.EffectDrawsOutside(annotation.GlowPlacement) Then
                    Dim glowColor = ApplyAlpha(ParseColor(annotation.GlowColor, SKColors.Yellow), alphaFactor * Clamp(annotation.GlowStrength, 0, 100) / 100.0F)

                    ' Das Glühen wird in KLEINERER Auflösung gerechnet und danach hochskaliert. Grund: Skias
                    ' Dilate kostet linear im Radius, und der Radius hängt an der Objektgröße - ein großer
                    ' Text mit vollem Glühen kam auf Radius 180 und brauchte über zehn Sekunden PRO Render,
                    ' bei jedem Reglertick neu. Das Ergebnis ist ohnehin ein weichgezeichneter Klumpen
                    ' (Dilate + Gauß) und enthält keine hohen Frequenzen, die beim Verkleinern verlorengehen
                    ' könnten: klein gerechnet und wieder hochgezogen sieht es genauso aus - nur schnell.
                    Dim glowScale = 1.0F
                    If glowDilate > MaxGlowDilatePx Then glowScale = MaxGlowDilatePx / CSng(glowDilate)
                    Dim longestSide = CSng(Math.Max(maskWidth, maskHeight))
                    If longestSide > MaxGlowDim Then glowScale = Math.Min(glowScale, MaxGlowDim / longestSide)
                    Dim glowW = Math.Max(1, CInt(Math.Round(maskWidth * glowScale)))
                    Dim glowH = Math.Max(1, CInt(Math.Round(maskHeight * glowScale)))
                    Dim scaledDilate = Math.Max(0, CInt(Math.Round(glowDilate * glowScale)))
                    Dim scaledSigma = Math.Max(0.1F, glowSigma * glowScale)

                    Using smallMask = New SKBitmap(glowW, glowH, SKColorType.Rgba8888, SKAlphaType.Premul)
                        Using smallCanvas = New SKCanvas(smallMask)
                            smallCanvas.Clear(SKColors.Transparent)
                            Using scalePaint = New SKPaint With {.IsAntialias = True}
                                DrawBitmapSampled(smallCanvas, mask,
                                                  New SKRect(0, 0, maskWidth, maskHeight),
                                                  New SKRect(0, 0, glowW, glowH), SamplingHigh, scalePaint)
                            End Using
                        End Using

                        ' Silhouette einfärben, nach außen vergrößern (Dilate) und weichzeichnen, damit
                        ' das Glühen sichtbar über die Objektkante hinausreicht (DrawSpreadGlow).
                        _glowSmall = New SKBitmap(glowW, glowH, SKColorType.Rgba8888, SKAlphaType.Premul)
                        _glowWidth = glowW
                        _glowHeight = glowH
                        Using glowCanvas = New SKCanvas(_glowSmall)
                            glowCanvas.Clear(SKColors.Transparent)
                            DrawSpreadGlow(glowCanvas, smallMask, glowColor, scaledDilate, scaledSigma, antialias:=False)
                        End Using
                    End Using
                End If

                If annotation.ShadowEnabled AndAlso ImageAnnotation.EffectDrawsOutside(annotation.ShadowPlacement) Then
                    _shadowColor = ApplyAlpha(ParseColor(annotation.ShadowColor, New SKColor(0, 0, 0, 128)), alphaFactor * Clamp(annotation.ShadowStrength, 0, 100) / 100.0F)
                    _shadowSource = mask
                    ' Abgerundeter Schatten rundet die ECKEN DER SILHOUETTE ab (siehe
                    ' BuildRoundedSilhouette) - die Objektform bleibt erhalten. Der Glow-Effekt
                    ' bleibt davon unberührt und folgt weiter der ungerundeten Form.
                    If annotation.ShadowRounded Then
                        Dim cornerRadius = Math.Min(rect.Width, rect.Height) / 2.0F * Clamp(annotation.ShadowCornerRadiusPercent, 0, 100) / 100.0F
                        _roundedShadowMask = BuildRoundedSilhouette(mask, cornerRadius)
                        If _roundedShadowMask IsNot Nothing Then _shadowSource = _roundedShadowMask
                    End If

                    ' Schattengröße: um die Objektmitte skalieren, sodass der Schatten über das Objekt
                    ' hinauswachsen (oder schrumpfen) kann. Der Blur-Radius wird durch den Skalierungs-
                    ' faktor geteilt, weil die anschließende Canvas-Skalierung ihn wieder hochmultipliziert -
                    ' so bleibt die Weichzeichnung unabhängig von der gewählten Größe.
                    _shadowScale = Clamp(annotation.ShadowSizePercent, 10, 400) / 100.0F
                    _shadowSigma = Math.Max(0.1F, shadowBlurPx / _shadowScale)
                    _rect = rect
                    _offsetX = offsetX
                    _offsetY = offsetY
                End If
            End Sub

            ''' <summary>Zieht das Glühen auf die Maskenfläche bei
            ''' <paramref name="maskLeft"/>/<paramref name="maskTop"/> hoch.</summary>
            Friend Sub DrawGlow(canvas As SKCanvas, maskLeft As Integer, maskTop As Integer)
                If _glowSmall Is Nothing Then Return
                ' Bewusst SrcOver statt additiv (Plus): Das Overlay zeichnet das Glühen auf
                ' Transparenz (Plus und SrcOver liefern dort dasselbe) und blendet es dann per
                ' SrcOver übers Foto - beim gebackenen Bild würde Plus die Glow-Farbe hingegen
                ' aufs Foto ADDIEREN und dadurch auswaschen. SrcOver macht beide Pfade gleich kräftig.
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.SrcOver, .IsAntialias = True}
                    DrawBitmapSampled(canvas, _glowSmall,
                                      New SKRect(0, 0, _glowWidth, _glowHeight),
                                      New SKRect(maskLeft, maskTop, maskLeft + _maskWidth, maskTop + _maskHeight),
                                      SamplingHigh, paint)
                End Using
            End Sub

            ''' <summary>Zeichnet den Schatten. <paramref name="sharedSource"/> ist ein Bild über den
            ''' Punkten von <see cref="ShadowSource"/> für Bänder, die nicht je eine Kopie anlegen
            ''' sollen; Nothing zeichnet wie bisher die Bitmap selbst.</summary>
            Friend Sub DrawShadow(canvas As SKCanvas, maskLeft As Integer, maskTop As Integer, sharedSource As SKImage)
                If _shadowSource Is Nothing Then Return
                ' Weichzeichnung MUSS hier ein ImageFilter sein, kein MaskFilter: der Schatten
                ' wird per DrawBitmap gezeichnet, und ein MaskFilter wirkt nur auf die Deckung
                ' gezeichneter GEOMETRIE - bei DrawBitmap tut er schlicht nichts (gemessen mit
                ' SkiaSharp 3.119, sigma 4/12/30 alle unveraendert hart). Genau daran lag der
                ' Befund "Schatten hat keine weiche Kante": der Weichzeichnen-Regler war
                ' wirkungslos, der Schatten immer eine harte Silhouette.
                Using shadowColorFilter = SKColorFilter.CreateBlendMode(_shadowColor, SKBlendMode.SrcIn)
                    Using shadowImageFilter = SKImageFilter.CreateBlur(_shadowSigma, _shadowSigma)
                        Using paint = New SKPaint With {
                            .ColorFilter = shadowColorFilter,
                            .ImageFilter = shadowImageFilter
                        }
                            canvas.Save()
                            ' Versatz unskaliert (außerhalb der Skalierung angewandt), Skalierung um die Objektmitte.
                            canvas.Translate(_rect.MidX + _offsetX, _rect.MidY + _offsetY)
                            canvas.Scale(_shadowScale, _shadowScale)
                            canvas.Translate(-_rect.MidX, -_rect.MidY)
                            If sharedSource Is Nothing Then
                                canvas.DrawBitmap(_shadowSource, maskLeft, maskTop, paint)
                            Else
                                canvas.DrawImage(sharedSource, maskLeft, maskTop, paint)
                            End If
                            canvas.Restore()
                        End Using
                    End Using
                End Using
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                _glowSmall?.Dispose()
                _glowSmall = Nothing
                _roundedShadowMask?.Dispose()
                _roundedShadowMask = Nothing
                _shadowSource = Nothing
            End Sub
        End Class

        ''' <summary>Färbt <paramref name="source"/> mit <paramref name="glowColor"/> ein (SrcIn),
        ''' breitet es um <paramref name="dilate"/> Punkte nach außen aus und zeichnet es mit
        ''' <paramref name="sigma"/> weich auf <paramref name="glowCanvas"/>, wie die Filterkette
        ''' Farbe, Dilate, Weichzeichner.
        '''
        ''' Skias Dilate rechnet auf einem Faden und langsam: an 512 x 342 Punkten mit Radius 9 rund
        ''' 330 ms, der größte Posten des Glühens. Ausgebreitet wird deshalb vorab mit
        ''' <see cref="DilateRgba"/> (dasselbe Maximum je Kanal über das Rechteck des Radius), und
        ''' Farbe und Weichzeichner laufen auf dem Ergebnis. Die Reihenfolge darf wechseln: SrcIn mit
        ''' fester Farbe hängt nur an der Deckung und steigt mit ihr, das Maximum der eingefärbten
        ''' Punkte ist also die eingefärbte größte Deckung. Bytegleich, Prüfung "Effekte: Schatten und
        ''' Glühen in Bändern bytegleich zum Lauf am Stück". Der Prüfschalter
        ''' SerialGeometryForChecks führt zur Filterkette zurück.</summary>
        Private Shared Sub DrawSpreadGlow(glowCanvas As SKCanvas, source As SKBitmap, glowColor As SKColor,
                                          dilate As Integer, sigma As Single, antialias As Boolean)
            Using glowColorFilter = SKColorFilter.CreateBlendMode(glowColor, SKBlendMode.SrcIn)
                Using coloredFilter = SKImageFilter.CreateColorFilter(glowColorFilter)
                    If dilate > 0 AndAlso Not SerialGeometryForChecks Then
                        Using spread = DilateRgba(source, dilate)
                            If spread IsNot Nothing Then
                                ' Die Ausbreitung ragt um den Radius über die Quelle hinaus, wie der
                                ' Dilate der Kette; sie liegt deshalb um ihn nach links oben versetzt.
                                Using glowImageFilter = SKImageFilter.CreateBlur(sigma, sigma, coloredFilter)
                                    Using paint = New SKPaint With {.ImageFilter = glowImageFilter, .IsAntialias = antialias}
                                        glowCanvas.DrawBitmap(spread, -dilate, -dilate, paint)
                                    End Using
                                End Using
                                Return
                            End If
                        End Using
                    End If
                    Dim spreadFilter As SKImageFilter = coloredFilter
                    Dim dilatedOwned As SKImageFilter = Nothing
                    Try
                        If dilate > 0 Then
                            dilatedOwned = SKImageFilter.CreateDilate(dilate, dilate, coloredFilter)
                            spreadFilter = dilatedOwned
                        End If
                        Using glowImageFilter = SKImageFilter.CreateBlur(sigma, sigma, spreadFilter)
                            Using paint = New SKPaint With {.ImageFilter = glowImageFilter, .IsAntialias = antialias}
                                glowCanvas.DrawBitmap(source, 0, 0, paint)
                            End Using
                        End Using
                    Finally
                        dilatedOwned?.Dispose()
                    End Try
                End Using
            End Using
        End Sub

        ''' <summary>Breitet ein Rgba8888-Bild mit vormultipliziertem Alpha um <paramref name="radius"/>
        ''' Punkte aus: jeder Kanal wird das Maximum über das Quadrat mit Kantenlänge 2 r + 1 um den
        ''' Punkt, außerhalb der Quelle zählt durchsichtig. Das Ergebnis ist um 2 r breiter und höher,
        ''' sein Punkt (r, r) liegt über dem Punkt (0, 0) der Quelle. Erst waagerecht, dann senkrecht,
        ''' je Zeile auf mehreren Kernen. Nothing, wenn die Quelle nicht passt.</summary>
        Private Shared Function DilateRgba(source As SKBitmap, radius As Integer) As SKBitmap
            If source Is Nothing OrElse radius <= 0 Then Return Nothing
            Dim info = source.Info
            If info.ColorType <> SKColorType.Rgba8888 OrElse info.AlphaType <> SKAlphaType.Premul Then Return Nothing
            Dim pixels = source.GetPixels()
            If pixels = IntPtr.Zero Then Return Nothing
            Dim w = info.Width, h = info.Height
            Dim stride = source.RowBytes
            Dim span = 2 * radius
            Dim wideW = w + span, wideH = h + span
            Dim input(stride * h - 1) As Byte
            Runtime.InteropServices.Marshal.Copy(pixels, input, 0, input.Length)

            ' Waagerecht: Zeile y der Quelle, Spalte X des Ergebnisses deckt die Quellspalten X - 2r bis X.
            Dim wideStride = wideW * 4
            Dim across(wideStride * h - 1) As Byte
            ForEachRow(wideW, h,
                Sub(y As Integer)
                    Dim src = y * stride, dst = y * wideStride
                    For x = 0 To wideW - 1
                        Dim first = Math.Max(0, x - span), last = Math.Min(w - 1, x)
                        If first > last Then Continue For
                        Dim r As Byte = 0, g As Byte = 0, b As Byte = 0, a As Byte = 0
                        For s = first To last
                            Dim o = src + s * 4
                            If input(o) > r Then r = input(o)
                            If input(o + 1) > g Then g = input(o + 1)
                            If input(o + 2) > b Then b = input(o + 2)
                            If input(o + 3) > a Then a = input(o + 3)
                        Next
                        Dim d = dst + x * 4
                        across(d) = r : across(d + 1) = g : across(d + 2) = b : across(d + 3) = a
                    Next
                End Sub)

            Dim result = New SKBitmap(New SKImageInfo(wideW, wideH, SKColorType.Rgba8888, SKAlphaType.Premul))
            Dim outPixels = result.GetPixels()
            If outPixels = IntPtr.Zero Then
                result.Dispose()
                Return Nothing
            End If
            Dim outStride = result.RowBytes
            Dim output(outStride * wideH - 1) As Byte
            ' Senkrecht: Zeile Y des Ergebnisses deckt die Zeilen Y - 2r bis Y der waagerechten Stufe.
            ForEachRow(wideW, wideH,
                Sub(y As Integer)
                    Dim first = Math.Max(0, y - span), last = Math.Min(h - 1, y)
                    If first > last Then Return
                    Dim dst = y * outStride
                    For k = 0 To wideStride - 1
                        Dim m As Byte = 0
                        For s = first To last
                            Dim v = across(s * wideStride + k)
                            If v > m Then m = v
                        Next
                        output(dst + k) = m
                    Next
                End Sub)
            Runtime.InteropServices.Marshal.Copy(output, 0, outPixels, output.Length)
            result.NotifyPixelsChanged()
            Return result
        End Function

        ''' Harte Alpha-Schwelle bei halber Deckung: aus einer weichgezeichneten Maske wird wieder eine
        ''' scharfe Form - nur eben mit runden Ecken. Die Farbkanaele bleiben unveraendert; die
        ''' SkiaSharp-Bindung verlangt trotzdem ALLE VIER Tabellen (Nothing wirft).
        Private Shared ReadOnly IdentityColorTable As Byte() = Enumerable.Range(0, 256).Select(Function(i) CByte(i)).ToArray()
        Private Shared ReadOnly AlphaThresholdTable As Byte() = Enumerable.Range(0, 256).Select(Function(i) CByte(If(i < 128, 0, 255))).ToArray()

        ''' <summary>Rundet die ECKEN einer Silhouette ab, ohne ihre Form zu ersetzen: weichzeichnen und
        ''' anschliessend wieder hart schwellen. Ein Gauss zieht Ecken staerker ein als gerade Kanten,
        ''' die Schwelle macht daraus wieder eine scharfe Kontur - der klassische Weg, weil Skias
        ''' Dilate/Erode ein RECHTECKIGES Strukturelement nutzen und damit eckig blieben.
        ''' Vorher zeichnete der Schalter ein abgerundetes Rechteck der Bounding-Box, warf also die
        ''' Objektform weg - bei Text oder Ellipse wurde der Schatten zum Kasten
        '''. Nothing = kein Rundungsbedarf, der Aufrufer nimmt dann die Originalmaske.</summary>
        Private Shared Function BuildRoundedSilhouette(mask As SKBitmap, cornerRadius As Single) As SKBitmap
            If mask Is Nothing OrElse cornerRadius < 0.5F Then Return Nothing
            ' Der Gauss rundet mit etwa dem doppelten Sigma - so trifft der Regler die gewuenschte Ecke.
            Dim sigma = Math.Max(0.1F, cornerRadius * 0.5F)
            Dim rounded As SKBitmap = Nothing
            Try
                rounded = New SKBitmap(mask.Width, mask.Height, SKColorType.Rgba8888, SKAlphaType.Premul)
                If BuildRoundedSilhouetteInBands(rounded, mask, sigma) Then Return rounded
                Using roundCanvas = New SKCanvas(rounded)
                    roundCanvas.Clear(SKColors.Transparent)
                    Using blur = SKImageFilter.CreateBlur(sigma, sigma)
                        Using threshold = SKColorFilter.CreateTable(AlphaThresholdTable, IdentityColorTable,
                                                                    IdentityColorTable, IdentityColorTable)
                            Using sharpen = SKImageFilter.CreateColorFilter(threshold, blur)
                                Using paint = New SKPaint With {.ImageFilter = sharpen}
                                    roundCanvas.DrawBitmap(mask, 0, 0, paint)
                                End Using
                            End Using
                        End Using
                    End Using
                End Using
                Return rounded
            Catch
                rounded?.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary>Dasselbe wie die Zeichnung am Stück in BuildRoundedSilhouette (weichzeichnen und
        ''' schwellen, auf eine leere Fläche), aber in Bändern über den Zeilen von
        ''' <paramref name="rounded"/> auf mehreren Kernen; Skia zeichnet sie auf einem Faden, an 24 MP
        ''' rund 650 ms. Die Weichzeichnung holt sich ihren Überstand aus der ganzen Maske selbst, ein
        ''' Band ist mindestens viermal so hoch wie ihre Reichweite. Bytegleich, Prüfung "Effekte:
        ''' Schatten und Glühen in Bändern bytegleich zum Lauf am Stück". False, wenn der Weg nicht
        ''' greift (Prüfschalter, kleine Maske, weniger als zwei Bänder, keine Fläche); dann zeichnet
        ''' der Aufrufer am Stück.</summary>
        Private Shared Function BuildRoundedSilhouetteInBands(rounded As SKBitmap, mask As SKBitmap, sigma As Single) As Boolean
            If SerialGeometryForChecks OrElse rounded Is Nothing OrElse mask Is Nothing Then Return False
            Dim info = rounded.Info
            Dim w = info.Width, h = info.Height
            If CLng(w) * h < BandedEffectsMinPixels Then Return False
            Dim rows = Math.Max(BandedEffectsRows, 4 * CInt(Math.Ceiling(3.0F * sigma)))
            Dim count = (h + rows - 1) \ rows
            If count < 2 Then Return False
            Dim pixels = rounded.GetPixels()
            If pixels = IntPtr.Zero Then Return False
            Dim rowBytes = rounded.RowBytes
            Dim failed = 0
            Using maskImage = ShareBitmapPixels(mask)
                Parallel.For(0, count,
                    Sub(band)
                        Using surface = SKSurface.Create(info, pixels, rowBytes)
                            If surface Is Nothing Then
                                Interlocked.Exchange(failed, 1)
                                Return
                            End If
                            Dim top = band * rows
                            surface.Canvas.ClipRect(New SKRect(0, top, w, Math.Min(h, top + rows)))
                            surface.Canvas.Clear(SKColors.Transparent)
                            Using blur = SKImageFilter.CreateBlur(sigma, sigma)
                                Using threshold = SKColorFilter.CreateTable(AlphaThresholdTable, IdentityColorTable,
                                                                            IdentityColorTable, IdentityColorTable)
                                    Using sharpen = SKImageFilter.CreateColorFilter(threshold, blur)
                                        Using paint = New SKPaint With {.ImageFilter = sharpen}
                                            surface.Canvas.DrawImage(maskImage, 0, 0, paint)
                                        End Using
                                    End Using
                                End Using
                            End Using
                        End Using
                    End Sub)
            End Using
            ' Eine Fläche kam nicht zustande: der Aufrufer zeichnet am Stück über alles neu.
            If failed <> 0 Then Return False
            rounded.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Die Farbe der feinen Linie des Rahmens "Keyline": die eigene, sonst im Kontrast
        ''' zur Rahmenfarbe. Die Deckkraft des Objekts gilt wie fuer die Rahmenfarbe.</summary>
        Friend Shared Function FrameKeylineColorFor(annotation As ImageAnnotation, frameFill As SKColor, alphaFactor As Single) As SKColor
            If annotation IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(annotation.FrameKeylineColor) Then
                Return ApplyAlpha(ParseColor(annotation.FrameKeylineColor, SKColors.Black), alphaFactor)
            End If
            Return If(FrameKeylineIsDark(frameFill), SKColors.Black, SKColors.White).WithAlpha(frameFill.Alpha)
        End Function

        ''' <summary>Ist der Rahmen hell genug fuer eine dunkle Linie? Relative Helligkeit nach BT.709.</summary>
        Friend Shared Function FrameKeylineIsDark(frameFill As SKColor) As Boolean
            Return 0.2126 * frameFill.Red + 0.7152 * frameFill.Green + 0.0722 * frameFill.Blue >= 128
        End Function

        Private Shared Function ApplyAlpha(color As SKColor, factor As Single) As SKColor
            Return New SKColor(color.Red, color.Green, color.Blue, CByte(Math.Max(0, Math.Min(255, color.Alpha * Clamp(factor, 0, 1)))))
        End Function

        ' SKTypeface.FromFamilyName ist unter Linux/Fontconfig ein bekannt langsamer Pfad
        ' (Font-Matching-Scan), der ohne Cache bei jedem einzelnen Bake einer Text-/Wasserzeichen-
        ' Annotation erneut ausgeführt wurde. SKTypeface-Instanzen sind immutable und threadsicher
        ' wiederverwendbar, daher genügt ein einfacher Cache über die kleine, begrenzte Menge an
        ' im Editor tatsächlich genutzten Font-Familiennamen. Geleert wird er nur nach dem
        ' Einlesen der eigenen Schriften (ClearTypefaceCaches).
        Private Shared ReadOnly _typefaceCache As New Dictionary(Of String, SKTypeface)()
        Private Shared ReadOnly _typefaceCacheLock As New Object()
        ' Der gewaehlte Font ist eine gestalterische Vorgabe. Fehlt ihm ein Zeichen, darf das
        ' Einbrennen es aber nicht als leeres Kaestchen verlieren: Fontconfig/CoreText/DirectWrite
        ' kennen passende System-Fallbacks. Die von Skia gelieferten Typefaces bleiben wie die
        ' Familien-Typefaces im Prozesscache, damit beim Live-Render nicht pro Bild neu gematcht wird.
        Private Shared ReadOnly _characterFallbackTypefaceCache As New Dictionary(Of String, SKTypeface)()

        ''' <summary>Schriftschnitt aus Familie und Stil. Der Cacheschluessel enthaelt den STIL -
        ''' ohne ihn haette der erste Aufruf (etwa normal) alle spaeteren ueberdeckt und Fett/Kursiv
        ''' waeren wirkungslos geblieben, ohne Fehlermeldung.
        ''' Fehlt der Familie ein echter Fett- oder Kursivschnitt, faellt Skia auf den naechsten
        ''' vorhandenen zurueck; ein synthetisches Schraegstellen macht es NICHT.</summary>
        Private Shared Function GetTypeface(fontFamily As String, Optional bold As Boolean = False,
                                            Optional italic As Boolean = False) As SKTypeface
            ' Erst die eigenen Schriften aus dem Ordner Fonts (FontLibraryService), dann das System.
            ' Das Warten auf das erste Einlesen steht VOR dem Schloss: das Einlesen leert am Ende
            ' genau diese Zwischenspeicher und braucht dafuer das Schloss.
            FontLibraryService.EnsureLoaded()
            Dim key = FontLibraryService.Version.ToString(Globalization.CultureInfo.InvariantCulture) & "|" &
                      If(fontFamily, "") & "|" & If(bold, "b", "") & If(italic, "i", "")
            SyncLock _typefaceCacheLock
                Dim cached As SKTypeface = Nothing
                If _typefaceCache.TryGetValue(key, cached) Then Return cached
                Dim created = FontLibraryService.Match(fontFamily, bold, italic)
                If created Is Nothing Then
                    Dim requestedStyle = New SKFontStyle(If(bold, SKFontStyleWeight.Bold, SKFontStyleWeight.Normal),
                                                         SKFontStyleWidth.Normal,
                                                         If(italic, SKFontStyleSlant.Italic, SKFontStyleSlant.Upright))
                    created = SKTypeface.FromFamilyName(fontFamily, requestedStyle)
                End If
                _typefaceCache(key) = created
                Return created
            End SyncLock
        End Function

        ''' <summary>Leert die Zwischenspeicher der Schriftschnitte, nach jedem Einlesen der eigenen
        ''' Schriften: ein Name, der vorher die Ersatzschrift des Systems bekam, kann jetzt eine
        ''' eigene meinen. Die Schluessel tragen ohnehin den Stand des Einlesens; das Leeren gibt
        ''' nur die alten Eintraege frei.</summary>
        Friend Shared Sub ClearTypefaceCaches()
            SyncLock _typefaceCacheLock
                _typefaceCache.Clear()
                _characterFallbackTypefaceCache.Clear()
            End SyncLock
        End Sub

        ''' <summary>Der Schnitt, mit dem das Zeichnen Text in dieser Schrift setzt, eigene Schriften
        ''' aus dem Ordner Fonts eingeschlossen (<see cref="GetTypeface"/>). Fuer Messungen ausserhalb
        ''' des Prozessors, die sonst am System vorbei an der eigenen Schrift vorbeimessen.
        ''' Nicht freigeben: der Schnitt steckt im Zwischenspeicher.</summary>
        Friend Shared Function ResolveTypeface(fontFamily As String, Optional bold As Boolean = False,
                                               Optional italic As Boolean = False) As SKTypeface
            Return GetTypeface(fontFamily, bold, italic)
        End Function

        ''' <summary>Der Familienname des Schnitts, mit dem das Zeichnen Text in dieser Schrift
        ''' tatsächlich setzt (<see cref="GetTypeface"/>); fehlt die Schrift, der der Ersatzschrift,
        ''' die das System dafür liefert. Für Meldungen, die die Ersatzschrift beim Namen nennen.</summary>
        Friend Shared Function ResolveTextFamilyName(fontFamily As String) As String
            Dim typeface = GetTypeface(fontFamily)
            If typeface Is Nothing OrElse String.IsNullOrEmpty(typeface.FamilyName) Then Return If(fontFamily, "")
            Return typeface.FamilyName
        End Function

        ''' <summary>Erzeugt einen Font und ersetzt ihn bei fehlenden Glyphen durch den passenden
        ''' System-Fallback. Das ist besonders auf Linux wichtig: die TextBox nutzt Fontconfig-
        ''' Fallbacks, das gebackene Skia-Rendering sonst aber nicht.</summary>
        Private Shared Function CreateTextFont(fontFamily As String, fontSize As Single, text As String,
                                               Optional bold As Boolean = False, Optional italic As Boolean = False) As SKFont
            Dim typeface = GetTypeface(fontFamily, bold, italic)
            Dim missingCodePoint = FindMissingCodePoint(typeface, fontSize, text)
            If missingCodePoint >= 0 Then
                Dim fallback = GetCharacterFallbackTypeface(fontFamily, bold, italic, text, missingCodePoint)
                If fallback IsNot Nothing Then typeface = fallback
            End If
            Return New SKFont(typeface, fontSize) With {.LinearMetrics = True}
        End Function

        Private Shared Function FindMissingCodePoint(typeface As SKTypeface, fontSize As Single, text As String) As Integer
            If typeface Is Nothing OrElse String.IsNullOrEmpty(text) Then Return -1
            Using font As New SKFont(typeface, fontSize)
                Dim index = 0
                While index < text.Length
                    Dim codePoint = Char.ConvertToUtf32(text, index)
                    Dim charCount = If(codePoint > &HFFFF, 2, 1)
                    If Not Char.IsWhiteSpace(text, index) AndAlso font.GetGlyph(codePoint) = 0US Then Return codePoint
                    index += charCount
                End While
            End Using
            Return -1
        End Function

        Private Shared Function GetCharacterFallbackTypeface(fontFamily As String, bold As Boolean, italic As Boolean,
                                                              text As String, codePoint As Integer) As SKTypeface
            Dim style = New SKFontStyle(If(bold, SKFontStyleWeight.Bold, SKFontStyleWeight.Normal),
                                        SKFontStyleWidth.Normal,
                                        If(italic, SKFontStyleSlant.Italic, SKFontStyleSlant.Upright))
            Dim language = GetTextLanguageHint(text)
            FontLibraryService.EnsureLoaded()
            Dim key = FontLibraryService.Version.ToString(Globalization.CultureInfo.InvariantCulture) & "|" &
                      If(fontFamily, "") & "|" & style.Weight.ToString() & "|" & style.Slant.ToString() & "|" & language & "|" & codePoint.ToString()
            SyncLock _typefaceCacheLock
                Dim cached As SKTypeface = Nothing
                If _characterFallbackTypefaceCache.TryGetValue(key, cached) Then Return cached
                Dim languages As String() = If(String.IsNullOrEmpty(language), Nothing, New String() {language})
                ' Zuerst ein eigener Schnitt mit dem Zeichen, dann das System.
                Dim matched = FontLibraryService.MatchCharacter(codePoint, bold, italic)
                If matched Is Nothing Then matched = SKFontManager.Default.MatchCharacter(fontFamily, style, languages, codePoint)
                If matched IsNot Nothing Then _characterFallbackTypefaceCache(key) = matched
                Return matched
            End SyncLock
        End Function

        ''' <summary>Bei Han-Zeichen entscheidet die Sprache ueber die Glyphenform. Kana,
        ''' Thai und Devanagari liefern eindeutige Hinweise fuer den System-Fallback.</summary>
        Private Shared Function GetTextLanguageHint(text As String) As String
            If String.IsNullOrEmpty(text) Then Return ""
            Dim index = 0
            While index < text.Length
                Dim codePoint = Char.ConvertToUtf32(text, index)
                If (codePoint >= &H3040 AndAlso codePoint <= &H30FF) OrElse
                   (codePoint >= &H31F0 AndAlso codePoint <= &H31FF) Then Return "ja"
                If codePoint >= &HE00 AndAlso codePoint <= &HE7F Then Return "th"
                If codePoint >= &H900 AndAlso codePoint <= &H97F Then Return "hi"
                index += If(codePoint > &HFFFF, 2, 1)
            End While
            Return ""
        End Function

        Private Shared Sub DrawAnnotationText(canvas As SKCanvas, text As String, x As Single, y As Single, maxWidth As Single, fontSize As Single, fill As SKColor, stroke As SKColor, strokeWidth As Single, fontFamily As String, bounds As SKRect, Optional gradient As GradientFillSpec = Nothing, Optional textPathKind As String = "", Optional textPathInverted As Boolean = False, Optional textPathBend As Single = 0, Optional textPathStartOffset As Single = 0, Optional letterSpacingPercent As Single = 0, Optional bold As Boolean = False, Optional italic As Boolean = False, Optional textAlignment As String = "Left", Optional pathPoints As String = "", Optional pathClosed As Boolean = False, Optional lineSpacingPercent As Single = 0)
            ' Text an Pfad: EIN Zweig fuer Kontur und Fuellung, damit beide exakt dieselben
            ' Glyphenpositionen bekommen (und damit auch die Effekt-Maske, die ueber dieselbe
            ' Routine laeuft - Regel "Objektinhalt nur aus GENAU EINEM Renderpfad").
            ' warpGlyphs:=False ist entscheidend: mit dem Standard (True) VERBIEGT Skia jede
            ' Buchstabenkontur entlang der Kruemmung (innen gestaucht, aussen gedehnt) - bei
            ' grosser Schrift auf enger Kurve wirkte der Text stark verzerrt
            '. False platziert die Glyphen STARR und rotiert sie nur zur Tangente,
            ' wie Illustrator/Photoshop es tun.
            Dim path As SKPath = Nothing
            If Not String.IsNullOrWhiteSpace(textPathKind) Then
                path = BuildTextPath(bounds, textPathKind, textPathInverted, textPathBend, textPathStartOffset, pathPoints, pathClosed)
            End If
            Try
                Using font = CreateTextFont(fontFamily, fontSize, text, bold, italic)
                    ' Abstand in Pixeln aus dem Prozentwert - relativ zur EFFEKTIVEN Schriftgroesse,
                    ' die die Pfad-Einpassung unten noch aendern kann. Wird deshalb nach jeder
                    ' Groessenaenderung neu berechnet.
                    Dim spacing = font.Size * letterSpacingPercent / 100.0F
                    ' Auf dem Pfad gibt es keinen Zeilenumbruch - Absaetze laufen als eine Zeile weiter.
                    Dim pathText = If(path IsNot Nothing,
                                      text.Replace(vbCrLf, " ").Replace(vbCr, " ").Replace(vbLf, " "),
                                      text)
                    If path IsNot Nothing Then
                        ' Text mittig auf den Pfad setzen; der Startversatz verschiebt von dort.
                        ' Der Start wird IN DEN PFAD gebacken (GetSegment) statt als hOffset
                        ' uebergeben: beide DrawTextOnPath-Ueberladungen wenden den Offset in
                        ' SkiaSharp 3.119 DOPPELT an (gemessen: Offset 100 -> Start +200) und
                        ' verschieben auf gekruemmten Pfaden zusaetzlich quer zur Kurve.
                        Using measure = New SKPathMeasure(path, False)
                            Dim pathLength = measure.Length
                            Dim textWidth = MeasureTextSpaced(font, pathText, spacing)
                            ' Schrift an den Pfad anpassen, damit kein Buchstabe wegfaellt: Kreis
                            ' waechst UND schrumpft auf den Umfang (kleine Fuge), Bogen/Welle
                            ' schrumpfen nur bei Ueberlaenge. Gleiche Formel wie
                            ' ComputeTextPathFitRatio - die Rand-Berechnungen rechnen damit.
                            If textWidth > 0 Then
                                Dim fit As Single
                                ' StartsWith, nicht Equals: "CircleInverted" ist derselbe geschlossene
                                ' Kreis. Mit Equals waere der invertierte Modus ohne Groessenanpassung
                                ' geblieben - der Text haette den Kreis ueber- oder unterlaufen.
                                If textPathKind.StartsWith("Circle", StringComparison.OrdinalIgnoreCase) Then
                                    ' Gleiche Deckelung wie in ComputeTextPathFitRatio (halber
                                    ' Radius als Obergrenze der Glyphenhoehe) - beide Formeln muessen
                                    ' synchron bleiben, sonst weichen Raender und Render voneinander ab.
                                    Dim maxGrow = Math.Max(1.0F, Math.Min(bounds.Width, bounds.Height) * 0.25F / Math.Max(1.0F, font.Size))
                                    fit = Math.Max(0.02F, Math.Min(maxGrow, pathLength * 0.97F / textWidth))
                                Else
                                    fit = Math.Max(0.02F, Math.Min(1.0F, pathLength / textWidth))
                                End If
                                If Math.Abs(fit - 1.0F) > 0.005F Then
                                    font.Size = font.Size * fit
                                    ' Abstand haengt an der Schriftgroesse - nach dem Einpassen neu.
                                    spacing = font.Size * letterSpacingPercent / 100.0F
                                    textWidth = MeasureTextSpaced(font, pathText, spacing)
                                End If
                            End If
                            Dim startDistance = Math.Max(0.0F, (pathLength - textWidth) / 2.0F)
                            ' Beim geschlossenen Kreis steckt der Startversatz bereits im Startwinkel.
                            ' Auch hier StartsWith: beim geschlossenen Kreis - egal ob normal oder
                            ' invertiert - steckt der Startversatz bereits im Startwinkel und darf
                            ' nicht ein zweites Mal aufaddiert werden.
                            If Not textPathKind.StartsWith("Circle", StringComparison.OrdinalIgnoreCase) Then
                                startDistance += textPathStartOffset / 100.0F * pathLength
                            End If
                            If startDistance > 0.5F AndAlso startDistance < pathLength - 1.0F Then
                                Dim segment As New SKPath()
                                If measure.GetSegment(startDistance, pathLength, segment, startWithMoveTo:=True) Then
                                    path.Dispose()
                                    path = segment
                                Else
                                    segment.Dispose()
                                End If
                            End If
                        End Using
                    End If

                    ' Ohne eigene Einstellung liegt die Kontur UNTER der Fuellung, wie schon immer. Mit
                    ' Lage, Haerte oder Ecken darueber: die Innenkontur entsteht aus der doppelt breiten
                    ' Kontur, beschnitten auf die Silhouette, und eine Fuellung darueber deckte genau
                    ' diese innere Haelfte zu (Prueferbefund: Innenkontur am Text verschwand).
                    Dim strokeOnTop = StrokeDrawsOnTop()
                    If strokeWidth > 0 AndAlso Not strokeOnTop Then
                        Using strokePaint = ObjectStrokePaint(stroke, Math.Max(1.0F, strokeWidth))
                            If path IsNot Nothing Then
                                DrawTextOnPathSpaced(canvas, pathText, path, font, strokePaint, spacing)
                            Else
                                DrawWrappedText(canvas, text, x, y, maxWidth, fontSize, font, strokePaint, spacing, textAlignment, lineSpacingPercent)
                            End If
                        End Using
                    End If

                    ' Der Schattierer gehoert diesem Aufruf und wird mit dem Stift entsorgt.
                    Using textShader = If(gradient Is Nothing, Nothing, CreateFillGradientShader(bounds, gradient)),
                          fillPaint = New SKPaint With {
                        .Color = fill,
                        .IsAntialias = True,
                        .Style = SKPaintStyle.Fill
                    }
                        If textShader IsNot Nothing Then fillPaint.Shader = textShader
                        ApplyFillEraser(fillPaint)
                        If path IsNot Nothing Then
                            DrawTextOnPathSpaced(canvas, pathText, path, font, fillPaint, spacing)
                        Else
                            DrawWrappedText(canvas, text, x, y, maxWidth, fontSize, font, fillPaint, spacing, textAlignment, lineSpacingPercent)
                        End If
                    End Using

                    If strokeWidth > 0 AndAlso strokeOnTop Then
                        Using strokePaint = ObjectStrokePaint(stroke, Math.Max(1.0F, strokeWidth))
                            If path IsNot Nothing Then
                                DrawTextOnPathSpaced(canvas, pathText, path, font, strokePaint, spacing)
                            Else
                                DrawWrappedText(canvas, text, x, y, maxWidth, fontSize, font, strokePaint, spacing, textAlignment, lineSpacingPercent)
                            End If
                        End Using
                    End If
                End Using
            Finally
                path?.Dispose()
            End Try
        End Sub

        ''' <summary>Faktor, um den die Schrift eines Pfadtextes skaliert wird, damit ALLE Buchstaben
        ''' auf den Pfad passen (beim Kreis fielen ueberzaehlige Buchstaben
        ''' einfach weg). Kreis: Text laeuft immer genau einmal um den Umfang - waechst UND schrumpft
        ''' (kleine Fuge, damit Ende und Anfang nicht kollidieren). Bogen/Welle: nur schrumpfen bei
        ''' Ueberlaenge, sonst bleibt der Groessen-Regler das Mass. Skalenunabhaengig (Pfadlaenge und
        ''' Textbreite wachsen mit demselben Faktor), daher fuer Basis- wie Vorschau-Koordinaten gueltig.
        ''' Wird auch von den Rand-Berechnungen (Dirty-Rect/Overlay/Effekt-Maske) benutzt - die muessen
        ''' mit der EFFEKTIVEN Groesse rechnen, sonst beschneiden sie gewachsene Kreis-Texte.</summary>
        Friend Shared Function ComputeTextPathFitRatio(annotation As ImageAnnotation) As Single
            If annotation Is Nothing OrElse String.IsNullOrWhiteSpace(annotation.TextPathKind) Then Return 1.0F
            Dim text = If(annotation.DisplayText(), "").Replace(vbCrLf, " ").Replace(vbCr, " ").Replace(vbLf, " ")
            ' Ein Wasserzeichen ohne eigenen Text wird als "FerrumPix" gezeichnet - die Einpassung
            ' muss auf DEMSELBEN Text rechnen, sonst passt der Kreis nicht zum sichtbaren Wort.
            If String.IsNullOrWhiteSpace(text) AndAlso
               String.Equals(annotation.Kind, "Watermark", StringComparison.OrdinalIgnoreCase) Then
                text = "FerrumPix"
            End If
            If String.IsNullOrWhiteSpace(text) Then Return 1.0F
            Try
                Dim rect = SKRect.Create(0, 0, Math.Max(1.0F, annotation.WidthPixels), Math.Max(1.0F, annotation.HeightPixels))
                Using path = BuildTextPath(rect, annotation.TextPathKind, annotation.TextPathInverted, annotation.TextPathBend, annotation.TextPathStartOffset, annotation.PathPoints, annotation.PathClosed)
                    Using measure = New SKPathMeasure(path, False)
                        Using font = CreateFont(annotation.FontFamily, Math.Max(1.0F, annotation.FontSizePixels), annotation.Bold, annotation.Italic)
                            ' Abstand einrechnen - sonst weicht die Einpassung vom gezeichneten
                            ' Text ab, und beim Kreis liefe der Text ueber den Umfang hinaus.
                            Dim distance = font.Size * annotation.LetterSpacingPercent / 100.0F
                            Dim textWidth = MeasureTextSpaced(font, text, distance)
                            If textWidth <= 0 Then Return 1.0F
                            ' StartsWith statt Equals: "CircleInverted" ist geometrisch derselbe
                            ' geschlossene Kreis und braucht dieselbe Deckelung. Mit Equals waere
                            ' der neue Modus stillschweigend ohne Groessenanpassung geblieben.
                            If annotation.TextPathKind.StartsWith("Circle", StringComparison.OrdinalIgnoreCase) Then
                                ' Wachstum gedeckelt: Glyphenhoehe hoechstens der HALBE Radius -
                                ' beim vollen Radius sprengten zwei Riesenbuchstaben Box und Kreis
                                ' (visuell verifiziert).
                                Dim maxGrow = Math.Max(1.0F, Math.Min(rect.Width, rect.Height) * 0.25F / Math.Max(1.0F, annotation.FontSizePixels))
                                Return Math.Max(0.02F, Math.Min(maxGrow, measure.Length * 0.97F / textWidth))
                            End If
                            Return Math.Max(0.02F, Math.Min(1.0F, measure.Length / textWidth))
                        End Using
                    End Using
                End Using
            Catch
                Return 1.0F
            End Try
        End Function

        ''' <summary>Ein Stützpunkt eines freien Pfades, alles in Prozent des Objektrechtecks.
        ''' <see cref="HandleIn"/> und <see cref="HandleOut"/> liegen ABSOLUT in demselben Raum, nicht
        ''' als Abstand zum Stützpunkt: so ist jede Rechnung darauf dieselbe wie auf dem Stützpunkt,
        ''' und beim Skalieren gibt es keine zweite Formel.</summary>
        Public Structure PathNode
            Public Anchor As SKPoint
            Public HandleIn As SKPoint
            Public HandleOut As SKPoint

            ''' <summary>Eckpunkt: beide Griffe liegen auf dem Stützpunkt.</summary>
            Public Shared Function Corner(x As Single, y As Single) As PathNode
                Dim p = New SKPoint(x, y)
                Return New PathNode With {.Anchor = p, .HandleIn = p, .HandleOut = p}
            End Function
        End Structure

        Private Shared Function ParsePathNumber(text As String) As Single
            Dim value As Single
            If Single.TryParse(text, Globalization.NumberStyles.Float,
                               Globalization.CultureInfo.InvariantCulture, value) Then Return value
            Return 0.0F
        End Function

        ''' <summary>Liest die Stützpunkte eines freien Pfades. Eine unlesbare oder zu kurze Liste
        ''' ergibt eine LEERE Liste - der Pfad zeichnet dann nichts, statt an einer halben Zahl zu
        ''' scheitern.</summary>
        Public Shared Function ParsePathPoints(text As String) As List(Of PathNode)
            Dim nodes As New List(Of PathNode)()
            If String.IsNullOrWhiteSpace(text) Then Return nodes
            For Each part In text.Split(";"c)
                If String.IsNullOrWhiteSpace(part) Then Continue For
                Dim values = part.Split(","c)
                If values.Length < 2 Then Continue For
                Dim ax = ParsePathNumber(values(0)), ay = ParsePathNumber(values(1))
                Dim node = PathNode.Corner(ax, ay)
                If values.Length >= 6 Then
                    node.HandleIn = New SKPoint(ParsePathNumber(values(2)), ParsePathNumber(values(3)))
                    node.HandleOut = New SKPoint(ParsePathNumber(values(4)), ParsePathNumber(values(5)))
                End If
                nodes.Add(node)
            Next
            Return nodes
        End Function

        Public Shared Function FormatPathPoints(nodes As IEnumerable(Of PathNode)) As String
            If nodes Is Nothing Then Return ""
            Dim culture = Globalization.CultureInfo.InvariantCulture
            Return String.Join(";", nodes.Select(Function(n) String.Join(",",
                n.Anchor.X.ToString("0.####", culture), n.Anchor.Y.ToString("0.####", culture),
                n.HandleIn.X.ToString("0.####", culture), n.HandleIn.Y.ToString("0.####", culture),
                n.HandleOut.X.ToString("0.####", culture), n.HandleOut.Y.ToString("0.####", culture))))
        End Function

        ''' <summary>Baut den freien Pfad im Zielraum des Objektrechtecks. Nothing = zu wenige Punkte.
        '''
        ''' Jeder Abschnitt ist eine Bezierkurve vom ausgehenden Griff des einen zum eingehenden des
        ''' naechsten Punktes. Liegen beide Griffe auf ihren Stuetzpunkten, ist die Kurve eine
        ''' Gerade - ein Eckpunkt braucht deshalb keinen eigenen Zweig.</summary>
        Public Shared Function BuildFreePath(rect As SKRect, pointsText As String, closed As Boolean,
                                             Optional inverted As Boolean = False) As SKPath
            Dim nodes = ParsePathPoints(pointsText)
            If nodes.Count < 2 OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing
            ' Die inverse Textvariante darf die gespeicherte Geometrie nicht veraendern: die
            ' Punkte muessen im Pfad-Werkzeug unveraendert sichtbar und bearbeitbar bleiben. Nur
            ' fuer den Renderpfad drehen wir ihre Reihenfolge und tauschen die Beziergriffe. So
            ' entsteht exakt dieselbe Kurve in Gegenrichtung - wie bei "Kreis invers".
            If inverted Then
                Dim reversed As New List(Of PathNode)(nodes.Count)
                For i = nodes.Count - 1 To 0 Step -1
                    Dim original = nodes(i)
                    reversed.Add(New PathNode With {
                        .Anchor = original.Anchor,
                        .HandleIn = original.HandleOut,
                        .HandleOut = original.HandleIn
                    })
                Next
                nodes = reversed
            End If
            Dim toCanvas = Function(p As SKPoint) New SKPoint(rect.Left + p.X / 100.0F * rect.Width,
                                                              rect.Top + p.Y / 100.0F * rect.Height)
            Dim path = New SKPath()
            Dim start = toCanvas(nodes(0).Anchor)
            path.MoveTo(start)
            For i = 0 To nodes.Count - 2
                Dim c1 = toCanvas(nodes(i).HandleOut)
                Dim c2 = toCanvas(nodes(i + 1).HandleIn)
                Dim target = toCanvas(nodes(i + 1).Anchor)
                path.CubicTo(c1, c2, target)
            Next
            If closed Then
                path.CubicTo(toCanvas(nodes(nodes.Count - 1).HandleOut), toCanvas(nodes(0).HandleIn), start)
                path.Close()
            End If
            Return path
        End Function

        ''' <summary>Pfad fuer "Text an Pfad", aus dem Objektrechteck abgeleitet und als dichte
        ''' Punktfolge aufgebaut (die Glyphen werden per Bogenlaenge platziert, eine Polylinie mit
        ''' 96 Stuetzen ist dafuer unsichtbar glatt und erspart die Winkelmathematik dreier
        ''' Sonderfaelle). Bogen: Kreisbogen ueber die Rechteckbreite, Pfeilhoehe aus der Kruemmung
        ''' (negativ = nach unten). Welle: eine Sinusperiode, Amplitude aus der Kruemmung. Kreis:
        ''' ins Rechteck eingepasst, Start oben plus Startversatz; negative Kruemmung laeuft innen
        ''' (gegen den Uhrzeigersinn).</summary>
        Private Shared Function BuildTextPath(rect As SKRect, kind As String, inverted As Boolean, bend As Single, startOffset As Single,
                                              Optional pathPoints As String = "",
                                              Optional pathClosed As Boolean = False) As SKPath
            ' Freier Pfad: die Grundlinie kommt aus den Stuetzpunkten des Objekts statt aus einer
            ' Formel. Faellt sie aus (zu wenige Punkte), gilt weiter der Bogen darunter - ein Text
            ' ohne Grundlinie waere sonst gar nicht zu sehen.
            If String.Equals(kind, "Free", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(kind, "FreeInverted", StringComparison.OrdinalIgnoreCase) Then
                Dim free = BuildFreePath(rect, pathPoints, pathClosed,
                                         inverted:=inverted Xor String.Equals(kind, "FreeInverted", StringComparison.OrdinalIgnoreCase))
                If free IsNot Nothing Then Return free
            End If
            Return BuildTextPathCore(rect, kind, inverted, bend, startOffset)
        End Function

        Private Shared Function BuildTextPathCore(rect As SKRect, kind As String, inverted As Boolean, bend As Single, startOffset As Single) As SKPath
            Const Steps As Integer = 96
            Dim path = New SKPath()
            Dim normalized = If(kind, "").Trim().ToLowerInvariant()
            Dim amount = Math.Max(-100.0F, Math.Min(100.0F, bend)) / 100.0F

            Select Case normalized
                Case "circle", "circleinverted"
                    ' Radius aus min(Breite, Hoehe): ein Kreis bleibt ein Kreis. Ihn ueber das
                    ' Rechteck zu strecken ergaebe bei breiten Objekten eine flache Ellipse - also
                    ' faktisch einen Bogen (ausprobiert und wieder verworfen).
                    Dim radius = Math.Min(rect.Width, rect.Height) / 2.0F
                    Dim cx = rect.MidX, cy = rect.MidY
                    Dim isInverted = inverted Xor (normalized = "circleinverted")

                    ' Bildschirmkoordinaten (y nach UNTEN): der Punkt zum Winkel a ist
                    ' (cos a, sin a), also a=90 Grad = unten, a=270 Grad = oben.
                    ' Der Text wird auf dem Pfad zentriert; seine Mitte liegt damit eine halbe Runde
                    ' hinter dem Start. Beide Varianten starten deshalb UNTEN, damit der Text OBEN
                    ' sitzt - sie unterscheiden sich NUR in der Laufrichtung.
                    '
                    ' NORMAL (Winkel waechst): oben laeuft die Tangente nach rechts. Die Buchstaben
                    ' stehen mit dem Fuss auf dem Kreis und dem Kopf nach AUSSEN - Abzeichen-Oberseite.
                    '
                    ' INVERTIERT (Winkel faellt): oben laeuft die Tangente nach links, und damit
                    ' kippt die Aufrechte der Buchstaben mit. Sie haengen dann mit dem Kopf nach
                    ' INNEN und dem Fuss nach aussen - der Text liegt gleichsam auf der Innenseite
                    ' des Rings. Es ist derselbe Ort wie bei "Kreis", nur die Schrift ist auf der
                    ' Linie umgeschlagen.
                    Dim baseDirection = If(isInverted, -1.0, 1.0)
                    Dim startAngle = Math.PI / 2.0 + baseDirection * startOffset / 100.0 * 2.0 * Math.PI
                    ' Negative Kruemmung dreht die Laufrichtung wie bisher zusaetzlich um.
                    Dim direction = If(amount < 0, -baseDirection, baseDirection)
                    For i = 0 To Steps
                        Dim a = startAngle + direction * 2.0 * Math.PI * i / Steps
                        Dim px = CSng(cx + radius * Math.Cos(a))
                        Dim py = CSng(cy + radius * Math.Sin(a))
                        If i = 0 Then path.MoveTo(px, py) Else path.LineTo(px, py)
                    Next

                Case "wave"
                    Dim amplitude = amount * rect.Height / 2.0F
                    For i = 0 To Steps
                        Dim t = If(inverted, 1.0F - i / CSng(Steps), i / CSng(Steps))
                        Dim px = rect.Left + t * rect.Width
                        Dim py = CSng(rect.MidY - amplitude * Math.Sin(t * 2.0 * Math.PI))
                        If i = 0 Then path.MoveTo(px, py) Else path.LineTo(px, py)
                    Next

                Case Else ' "arc"
                    ' Kreisbogen durch die beiden Seitenmitten, Pfeilhoehe aus der Kruemmung.
                    ' Praktisch keine Biegung -> gerade Linie (die Sehnenformel wuerde degenerieren).
                    Dim sagitta = amount * rect.Height / 2.0F
                    If Math.Abs(sagitta) < 0.5F Then
                        If inverted Then
                            path.MoveTo(rect.Right, rect.MidY)
                            path.LineTo(rect.Left, rect.MidY)
                        Else
                            path.MoveTo(rect.Left, rect.MidY)
                            path.LineTo(rect.Right, rect.MidY)
                        End If
                    Else
                        Dim half = rect.Width / 2.0F
                        Dim radius = (half * half + sagitta * sagitta) / (2.0F * Math.Abs(sagitta))
                        Dim cy = rect.MidY + Math.Sign(sagitta) * (radius - Math.Abs(sagitta))
                        Dim halfSweep = Math.Asin(Math.Min(1.0, half / radius))
                        For i = 0 To Steps
                            Dim t = If(inverted, 1.0 - i / CDbl(Steps), i / CDbl(Steps))
                            Dim a = -halfSweep + 2.0 * halfSweep * t
                            Dim px = CSng(rect.MidX + radius * Math.Sin(a))
                            Dim py = CSng(cy - Math.Sign(sagitta) * radius * Math.Cos(a))
                            If i = 0 Then path.MoveTo(px, py) Else path.LineTo(px, py)
                        Next
                    End If
            End Select
            Return path
        End Function

        ''' opacity ist auf der 0-100-Skala (wie annotation.Opacity), NICHT der bereits normalisierten
        ''' 0-1 alphaFactor-Skala, die für die übrigen (bereits alpha-vorgemischten) Fill/Stroke-Farben
        ''' verwendet wird - siehe Aufrufstelle im Select Case (Kind "image").
        Private Shared Sub DrawImageAnnotation(canvas As SKCanvas, imagePath As String, rect As SKRect, opacity As Single, stroke As SKColor, strokeWidth As Single, Optional stretchToFill As Boolean = False)
            If String.IsNullOrWhiteSpace(imagePath) OrElse Not File.Exists(imagePath) Then Return
            ' Rechnet die Kette fuer einen Benutzer mit Rechten je Ordner, bleibt ein Bild weg, das er
            ' nicht lesen darf (RecipeReferences).
            If Not RecipeReferences.Allows(imagePath) Then Return

            ' Ein eben gemalter Stand einer Ebene liegt noch im Speicher - dann nicht die Datei
            ' dekodieren, die gerade erst aus genau diesem Raster geschrieben wurde. Alle anderen
            ' Bilder kommen einmal dekodiert aus ObjectImageCache.
            Using painted = ObjectImageMemory.TryGetCopy(imagePath),
                  paintedImage = If(painted Is Nothing, Nothing, SKImage.FromBitmap(painted)),
                  lease = If(painted Is Nothing, ObjectImageCache.Acquire(imagePath), Nothing)
                Dim image = If(paintedImage, lease?.Image)
                If image Is Nothing OrElse image.Width <= 0 OrElse image.Height <= 0 Then Return

                Dim fitRect = If(stretchToFill, rect, FitRectKeepingAspectRatio(rect, image.Width, image.Height))
                ' Im Kontur-Durchgang von "Kontur mitmischen" nur der Rahmen, das Bild selbst kam
                ' schon im gemischten Durchgang (ObjectStrokeStyle.HideContent).
                If _objectStrokeStyle Is Nothing OrElse Not _objectStrokeStyle.HideContent Then
                    Using paint = New SKPaint With {
                        .IsAntialias = True,
                        .Color = New SKColor(255, 255, 255, CByte(Math.Max(0, Math.Min(255, 255 * Clamp(opacity, 0, 100) / 100.0F))))
                    }
                        canvas.DrawImage(image, SKRect.Create(0, 0, image.Width, image.Height), fitRect,
                                         ImageSamplingFor(canvas, fitRect, image.Width, image.Height), paint)
                    End Using
                End If

                If strokeWidth > 0 Then
                    Using strokePaint = ObjectStrokePaint(stroke, strokeWidth)
                        canvas.DrawRect(fitRect, strokePaint)
                    End Using
                End If
            End Using
        End Sub

        ''' <summary>Die Abtastung fuer ein Bildobjekt. Landet jeder Bildpunkt des Objekts genau auf
        ''' einem Bildpunkt der Zeichenflaeche (gleiche Groesse, ganzzahlig verschoben, nicht gedreht),
        ''' wird ohne Filter gezeichnet, sonst mit Mitchell.
        '''
        ''' Mitchell interpoliert nicht: auch bei Massstab 1 mischt er jeden Punkt mit seinen Nachbarn
        ''' (Gewicht der Mitte 8/9). Eine mit STRG+A, STRG+C, STRG+V eingefuegte Kopie lag deshalb
        ''' weicher auf dem Bild als das Foto, aus dem sie stammt, im Export wie im Zoom-Detail
        ''' (gemessen an einer geschaerften RAW: Hochpass-Energie 14,5 statt 18,0). Wo der Filter
        ''' nichts zu tun hat, macht er nur weich.</summary>
        Private Shared Function ImageSamplingFor(canvas As SKCanvas, dest As SKRect, imageWidth As Integer,
                                                 imageHeight As Integer) As SKSamplingOptions
            Const Tolerance = 0.001
            Dim m = canvas.TotalMatrix
            If Math.Abs(m.ScaleX - 1.0F) > Tolerance OrElse Math.Abs(m.ScaleY - 1.0F) > Tolerance OrElse
               Math.Abs(m.SkewX) > Tolerance OrElse Math.Abs(m.SkewY) > Tolerance OrElse
               Math.Abs(m.Persp0) > Tolerance OrElse Math.Abs(m.Persp1) > Tolerance Then Return SamplingHigh
            If Math.Abs(dest.Width - imageWidth) > Tolerance OrElse Math.Abs(dest.Height - imageHeight) > Tolerance Then Return SamplingHigh
            Dim left = dest.Left + m.TransX, top = dest.Top + m.TransY
            If Math.Abs(left - Math.Round(left)) > Tolerance OrElse Math.Abs(top - Math.Round(top)) > Tolerance Then Return SamplingHigh
            Return SKSamplingOptions.Default
        End Function

        ' Zeichnet ein beliebiges SVG-Icon (aus Assets/Icons/**) als Objekt auf dem Foto - die
        ' Pfad-Geometrie kommt aus der SVG-Datei, Füllung/Kontur/Deckkraft aus den Live-Einstellungen
        ' im Anpassungspanel (wie bei den übrigen Formen).
        Private Class ShapePathData
            Public Property Path As SKPath
            Public Property Bounds As SKRect
        End Class

        Private Shared ReadOnly _shapePathCache As New Dictionary(Of String, ShapePathData)()
        Private Shared ReadOnly _shapePathCacheLock As New Object()

        ''' Skaliert wie SvgIcon.vb (uniform/"contain", zentriert anhand der eigenen Bounds) statt
        ''' pro Achse getrennt zu strecken - sonst weicht das gebackene Rendering bei nicht-quadratischen
        ''' Ziel-Rects (jedes nicht-quadratische Foto) sichtbar von der Live-Vorschau ab.
        Private Shared Sub DrawSvgAnnotation(canvas As SKCanvas, iconPath As String, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            If String.IsNullOrWhiteSpace(iconPath) Then Return
            ' Ein Symbol aus einem alten Bild zeigt in den entfernten Ordner; gefragt wird nach dem
            ' Ziel, auf das es heute verweist (RecipeReferences).
            If Not RecipeReferences.Allows(IconAssets.ResolveLegacy(iconPath)) Then Return
            Dim shape = GetShapePath(iconPath)
            If shape Is Nothing OrElse shape.Path.IsEmpty OrElse shape.Bounds.Width <= 0 OrElse shape.Bounds.Height <= 0 Then Return

            Dim scaleX = rect.Width / shape.Bounds.Width
            Dim scaleY = rect.Height / shape.Bounds.Height

            canvas.Save()
            canvas.Translate(rect.Left, rect.Top)
            canvas.Scale(scaleX, scaleY)
            canvas.Translate(-shape.Bounds.Left, -shape.Bounds.Top)

            If fill.Alpha > 0 OrElse (gradient IsNot Nothing AndAlso gradient.HasVisibleColor()) Then
                If gradient IsNot Nothing Then
                    ''' shape.Bounds statt rect: der Canvas ist an dieser Stelle bereits in den lokalen
                    ''' Pfad-Koordinatenraum transformiert (s.o.), der Shader muss im selben Koordinatenraum
                    ''' wie der gezeichnete Pfad definiert werden, sonst landet der Verlauf weit außerhalb
                    ''' des sichtbaren Bereichs und wirkt wie eine einfarbige Füllung.
                    Using shader = CreateFillGradientShader(shape.Bounds, gradient)
                        Using fillPaint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                            canvas.DrawPath(shape.Path, fillPaint)
                        End Using
                    End Using
                Else
                    Using fillPaint = New SKPaint With {.Color = fill, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                        canvas.DrawPath(shape.Path, fillPaint)
                    End Using
                End If
            End If
            If strokeWidth > 0 Then
                Dim adjustedStroke = strokeWidth / Math.Max(0.0001F, Math.Min(scaleX, scaleY))
                Using strokePaint = ObjectStrokePaint(stroke, adjustedStroke, SKStrokeJoin.Round, SKStrokeCap.Round,
                                                      localUnitsPerPixel:=adjustedStroke / strokeWidth)
                    canvas.DrawPath(shape.Path, strokePaint)
                End Using
            End If
            canvas.Restore()
        End Sub

        Private Shared Function GetShapePath(iconPath As String) As ShapePathData
            SyncLock _shapePathCacheLock
                Dim cached As ShapePathData = Nothing
                If _shapePathCache.TryGetValue(iconPath, cached) Then Return cached

                Dim parsed = ParseSvgToPath(iconPath)
                _shapePathCache(iconPath) = parsed
                Return parsed
            End SyncLock
        End Function

        Private Shared Function ParseSvgToPath(iconPath As String) As ShapePathData
            Try
                ' Ein Symbol aus einem alten Bild kann noch in den entfernten Tabler-Ordner zeigen.
                iconPath = IconAssets.ResolveLegacy(iconPath)
                Dim svgText As String
                If iconPath.StartsWith("avares://", StringComparison.OrdinalIgnoreCase) Then
                    Using stream = AssetLoader.Open(New Uri(iconPath))
                        Using reader = New StreamReader(stream)
                            svgText = reader.ReadToEnd()
                        End Using
                    End Using
                Else
                    If Not File.Exists(iconPath) Then Return Nothing
                    svgText = File.ReadAllText(iconPath)
                End If

                Dim combined = New SKPath()
                Dim shapeRegex = New Regex("<(?<tag>path|rect|circle|ellipse|line)\b(?<attrs>[^>]*?)/?>", RegexOptions.Singleline)
                For Each m As Match In shapeRegex.Matches(svgText)
                    Dim d As String = Nothing
                    Dim attrs = m.Groups("attrs").Value
                    Select Case m.Groups("tag").Value
                        Case "path" : d = GetSvgAttr(attrs, "d")
                        Case "rect" : d = SvgRectToPath(attrs)
                        Case "circle" : d = SvgCircleToPath(attrs)
                        Case "ellipse" : d = SvgEllipseToPath(attrs)
                        Case "line" : d = SvgLineToPath(attrs)
                    End Select

                    If Not String.IsNullOrWhiteSpace(d) Then
                        Try
                            Dim subPath = SKPath.ParseSvgPathData(d)
                            If subPath IsNot Nothing Then combined.AddPath(subPath)
                        Catch
                        End Try
                    End If
                Next

                If combined.IsEmpty Then Return Nothing
                Return New ShapePathData With {.Path = combined, .Bounds = combined.Bounds}
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function GetSvgAttr(attrs As String, name As String) As String
            Dim m = Regex.Match(attrs, name & "\s*=\s*""(?<v>[^""]*)""")
            Return If(m.Success, m.Groups("v").Value, Nothing)
        End Function

        Private Shared Function GetSvgAttrNumber(attrs As String, name As String, fallback As Double) As Double
            Dim v = GetSvgAttr(attrs, name)
            If v Is Nothing Then Return fallback
            Return Double.Parse(v, Globalization.CultureInfo.InvariantCulture)
        End Function

        Private Shared Function SvgRectToPath(attrs As String) As String
            Dim x = GetSvgAttrNumber(attrs, "x", 0)
            Dim y = GetSvgAttrNumber(attrs, "y", 0)
            Dim w = GetSvgAttrNumber(attrs, "width", 0)
            Dim h = GetSvgAttrNumber(attrs, "height", 0)
            If w <= 0 OrElse h <= 0 Then Return Nothing

            Dim rx = GetSvgAttrNumber(attrs, "rx", GetSvgAttrNumber(attrs, "ry", 0))
            If rx <= 0 Then
                Return $"M{SvgNum(x)},{SvgNum(y)} H{SvgNum(x + w)} V{SvgNum(y + h)} H{SvgNum(x)} Z"
            End If
            rx = Math.Min(rx, Math.Min(w / 2, h / 2))

            Return $"M{SvgNum(x + rx)},{SvgNum(y)} " &
                   $"H{SvgNum(x + w - rx)} A{SvgNum(rx)},{SvgNum(rx)} 0 0 1 {SvgNum(x + w)},{SvgNum(y + rx)} " &
                   $"V{SvgNum(y + h - rx)} A{SvgNum(rx)},{SvgNum(rx)} 0 0 1 {SvgNum(x + w - rx)},{SvgNum(y + h)} " &
                   $"H{SvgNum(x + rx)} A{SvgNum(rx)},{SvgNum(rx)} 0 0 1 {SvgNum(x)},{SvgNum(y + h - rx)} " &
                   $"V{SvgNum(y + rx)} A{SvgNum(rx)},{SvgNum(rx)} 0 0 1 {SvgNum(x + rx)},{SvgNum(y)} Z"
        End Function

        Private Shared Function SvgCircleToPath(attrs As String) As String
            Dim cx = GetSvgAttrNumber(attrs, "cx", 0)
            Dim cy = GetSvgAttrNumber(attrs, "cy", 0)
            Dim r = GetSvgAttrNumber(attrs, "r", 0)
            If r <= 0 Then Return Nothing
            Return $"M{SvgNum(cx - r)},{SvgNum(cy)} A{SvgNum(r)},{SvgNum(r)} 0 1 0 {SvgNum(cx + r)},{SvgNum(cy)} A{SvgNum(r)},{SvgNum(r)} 0 1 0 {SvgNum(cx - r)},{SvgNum(cy)} Z"
        End Function

        Private Shared Function SvgEllipseToPath(attrs As String) As String
            Dim cx = GetSvgAttrNumber(attrs, "cx", 0)
            Dim cy = GetSvgAttrNumber(attrs, "cy", 0)
            Dim rx = GetSvgAttrNumber(attrs, "rx", 0)
            Dim ry = GetSvgAttrNumber(attrs, "ry", 0)
            If rx <= 0 OrElse ry <= 0 Then Return Nothing
            Return $"M{SvgNum(cx - rx)},{SvgNum(cy)} A{SvgNum(rx)},{SvgNum(ry)} 0 1 0 {SvgNum(cx + rx)},{SvgNum(cy)} A{SvgNum(rx)},{SvgNum(ry)} 0 1 0 {SvgNum(cx - rx)},{SvgNum(cy)} Z"
        End Function

        Private Shared Function SvgLineToPath(attrs As String) As String
            Dim x1 = GetSvgAttrNumber(attrs, "x1", 0)
            Dim y1 = GetSvgAttrNumber(attrs, "y1", 0)
            Dim x2 = GetSvgAttrNumber(attrs, "x2", 0)
            Dim y2 = GetSvgAttrNumber(attrs, "y2", 0)
            Return $"M{SvgNum(x1)},{SvgNum(y1)} L{SvgNum(x2)},{SvgNum(y2)}"
        End Function

        Private Shared Function SvgNum(value As Double) As String
            Return value.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Friend, weil der Editor dieselbe Einpassung braucht, um einen Mauspunkt in den
        ''' BILDPUNKT eines Bild-Objekts zurückzurechnen (Malen auf einem Objekt). Zwei Kopien dieser
        ''' Formel liefen unweigerlich auseinander, und der Strich säße dann neben dem Zeiger.</summary>
        Friend Shared Function FitRectKeepingAspectRatio(target As SKRect, sourceWidth As Integer, sourceHeight As Integer) As SKRect
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return target
            Dim targetWidth = Math.Max(1.0F, target.Width)
            Dim targetHeight = Math.Max(1.0F, target.Height)
            Dim sourceRatio = sourceWidth / CSng(sourceHeight)
            Dim targetRatio = targetWidth / targetHeight
            Dim drawWidth As Single
            Dim drawHeight As Single
            If sourceRatio > targetRatio Then
                drawWidth = targetWidth
                drawHeight = drawWidth / sourceRatio
            Else
                drawHeight = targetHeight
                drawWidth = drawHeight * sourceRatio
            End If
            Dim left = target.Left + (targetWidth - drawWidth) / 2.0F
            Dim top = target.Top + (targetHeight - drawHeight) / 2.0F
            Return New SKRect(left, top, left + drawWidth, top + drawHeight)
        End Function

        Private Shared Sub DrawShape(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, ellipse As Boolean, Optional gradient As GradientFillSpec = Nothing)
            If gradient IsNot Nothing Then
                Using shader = CreateFillGradientShader(rect, gradient)
                    Using fillPaint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                        If ellipse Then canvas.DrawOval(rect, fillPaint) Else canvas.DrawRect(rect, fillPaint)
                    End Using
                End Using
            Else
                Using fillPaint = New SKPaint With {.Color = fill, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                    If fill.Alpha > 0 Then
                        If ellipse Then canvas.DrawOval(rect, fillPaint) Else canvas.DrawRect(rect, fillPaint)
                    End If
                End Using
            End If

            Using strokePaint = ObjectStrokePaint(stroke, strokeWidth)
                If ellipse Then canvas.DrawOval(rect, strokePaint) Else canvas.DrawRect(rect, strokePaint)
            End Using
        End Sub

        ' Verlauf ist bewusst auf das übergebene Rect begrenzt (nicht die ganze Canvas wie beim
        ' bestehenden Vignette-Radialgradient in ApplyVignette) - Zentrum/Winkel beziehen sich auf
        ' die Objekt-Bounds, damit der Verlauf mit dem Objekt mitwandert/rotiert.
        '
        ' Die Formen im Einzelnen, alle auf das Rechteck des Objekts bezogen:
        '   Linear      Gerade Bahnen im eingestellten Winkel. Die Laenge ist die Ausdehnung des
        '               Rechtecks in dieser Richtung, damit erster und letzter Stopp bei JEDEM Winkel
        '               genau an den aeussersten Ecken liegen.
        '   Radial      Eine Ellipse, die das Rechteck innen beruehrt: bei Kreis, Ellipse und Text
        '               erreicht der Verlauf seinen letzten Stopp an der Kante. Frueher reichte er bis
        '               zur Ecke des umschliessenden Rechtecks, ein Kreis zeigte dann nie die letzte
        '               Farbe.
        '   Winkel      Einmal im Kreis herum, der Winkel dreht den Anfang.
        '   Gespiegelt  Linear von der Mitte aus nach beiden Seiten.
        '   Raute       Wie Radial, nur mit Abstand |x| + |y| statt der Ellipse.
        ' Groesse und Mitte verschieben bzw. skalieren das alles, die Wiederholung entscheidet,
        ' was jenseits des letzten Stopps liegt.
        Private Shared Function IsGradientFillKind(fillKind As String) As Boolean
            Return GradientFillSpec.IsGradientKind(fillKind)
        End Function

        Friend Shared Function CreateFillGradientShader(rect As SKRect, spec As GradientFillSpec) As SKShader
            Dim stops = spec.EffectiveStops()
            Dim colors = stops.Select(Function(s) New SKColor(s.R, s.G, s.B, s.A)).ToArray()
            Dim positions = stops.Select(Function(s) CSng(s.Position / 100.0)).ToArray()
            Dim tile = SKShaderTileMode.Clamp
            Select Case spec.Repeat
                Case GradientFillSpec.RepeatRepeat : tile = SKShaderTileMode.Repeat
                Case GradientFillSpec.RepeatMirror : tile = SKShaderTileMode.Mirror
            End Select

            Dim w = Math.Max(1.0F, rect.Width)
            Dim h = Math.Max(1.0F, rect.Height)
            Dim scale = Math.Max(0.1F, spec.ScalePercent / 100.0F)
            Dim center = New SKPoint(rect.MidX + spec.OffsetXPercent / 100.0F * w / 2.0F,
                                     rect.MidY + spec.OffsetYPercent / 100.0F * h / 2.0F)
            Dim angleRad = spec.AngleDegrees * Math.PI / 180.0
            Dim cos = CSng(Math.Cos(angleRad)), sin = CSng(Math.Sin(angleRad))

            Select Case spec.Kind
                Case GradientFillSpec.KindRadial
                    ' Kreis mit dem Radius der halben Breite, in der Hoehe auf die halbe Hoehe gestaucht.
                    Dim rx = w / 2.0F * scale
                    Dim ry = h / 2.0F * scale
                    Dim matrix = SKMatrix.CreateScale(1.0F, ry / rx, center.X, center.Y)
                    Return SKShader.CreateRadialGradient(center, Math.Max(0.5F, rx), colors, positions, tile, matrix)

                Case GradientFillSpec.KindAngle
                    ' Skia beginnt bei 3 Uhr und laeuft im Uhrzeigersinn; der Winkel dreht den Anfang.
                    Dim matrix = SKMatrix.CreateRotationDegrees(spec.AngleDegrees, center.X, center.Y)
                    Return SKShader.CreateSweepGradient(center, colors, positions, SKShaderTileMode.Clamp, 0.0F, 360.0F, matrix)

                Case GradientFillSpec.KindDiamond
                    Dim diamond = CreateDiamondShader(center, w / 2.0F * scale, h / 2.0F * scale, spec.AngleDegrees, colors, positions, tile)
                    If diamond IsNot Nothing Then Return diamond
                    Dim fallback = SKMatrix.CreateScale(1.0F, h / w, center.X, center.Y)
                    Return SKShader.CreateRadialGradient(center, Math.Max(0.5F, w / 2.0F * scale), colors, positions, tile, fallback)
            End Select

            ' Linear und Gespiegelt: halbe Ausdehnung des Rechtecks in Verlaufsrichtung.
            Dim half = (Math.Abs(w * cos) + Math.Abs(h * sin)) / 2.0F * scale
            half = Math.Max(0.5F, half)
            Dim startPoint = New SKPoint(center.X - cos * half, center.Y - sin * half)
            Dim endPoint = New SKPoint(center.X + cos * half, center.Y + sin * half)
            If spec.Kind = GradientFillSpec.KindReflected Then
                ' Erster Stopp in der Mitte, nach beiden Seiten hin zum letzten: die Stopps werden
                ' gespiegelt auf die ganze Strecke gelegt.
                Dim n = colors.Length
                Dim mirroredColors(2 * n - 1) As SKColor
                Dim mirroredPositions(2 * n - 1) As Single
                For i = 0 To n - 1
                    mirroredColors(n - 1 - i) = colors(i)
                    mirroredPositions(n - 1 - i) = 0.5F - positions(i) / 2.0F
                    mirroredColors(n + i) = colors(i)
                    mirroredPositions(n + i) = 0.5F + positions(i) / 2.0F
                Next
                Return SKShader.CreateLinearGradient(startPoint, endPoint, mirroredColors, mirroredPositions, tile)
            End If
            Return SKShader.CreateLinearGradient(startPoint, endPoint, colors, positions, tile)
        End Function

        ' Raute: Skia kennt diese Form nicht. Ein kleiner Laufzeit-Schattierer rechnet je Punkt den
        ' Abstand |x| + |y| im Einheitsquadrat der Raute und liest die Farbe aus einem gewoehnlichen
        ' linearen Verlauf von 0 bis 1 - so gelten Stopps und Wiederholung genau wie bei den
        ' anderen Formen. Lage, Groesse und Drehung stehen in der Matrix. Anfang und Spanne legen
        ' die Rampe auf einen Ring statt auf die ganze Flaeche: das Objekt nimmt 0 und 1, der
        ' Rahmen 1 und die Groesse, weil er nur zwischen Kantenmitte (1) und Ecke (2) liegt.
        Private Const DiamondShaderSource As String =
            "uniform shader ramp;" & vbLf &
            "uniform float rampStart;" & vbLf &
            "uniform float rampSpan;" & vbLf &
            "half4 main(float2 p) {" & vbLf &
            "    float t = (abs(p.x) + abs(p.y) - rampStart) / rampSpan;" & vbLf &
            "    return ramp.eval(float2(t, 0.5));" & vbLf &
            "}"

        Private Shared _diamondEffect As SKRuntimeEffect
        Private Shared _diamondEffectFailed As Boolean
        Private Shared ReadOnly _diamondEffectLock As New Object()

        Private Shared Function CreateDiamondShader(center As SKPoint, rx As Single, ry As Single, angleDegrees As Single,
                                                    colors As SKColor(), positions As Single(), tile As SKShaderTileMode,
                                                    Optional rampStart As Single = 0.0F,
                                                    Optional rampSpan As Single = 1.0F) As SKShader
            Dim effect As SKRuntimeEffect
            SyncLock _diamondEffectLock
                If _diamondEffect Is Nothing AndAlso Not _diamondEffectFailed Then
                    Dim errors As String = Nothing
                    _diamondEffect = SKRuntimeEffect.CreateShader(DiamondShaderSource, errors)
                    If _diamondEffect Is Nothing Then
                        _diamondEffectFailed = True
                        DiagnosticLogService.LogAlways("Fill.Diamond", "Laufzeit-Schattierer nicht uebersetzt: " & errors)
                    End If
                End If
                effect = _diamondEffect
            End SyncLock
            If effect Is Nothing Then Return Nothing

            ' KEIN SKRuntimeShaderBuilder: dessen Dispose entsorgt auch den EFFEKT, und der ist hier
            ' fuer alle Aufrufe zwischengespeichert. Nach dem ersten Rautenverlauf zeigte er auf
            ' freigegebenen Speicher, der zweite stuerzte in SkRuntimeEffect::uniformSize ab
            ' (Nutzerbefund: Absturz beim Fuellen). Uniforms und Children werden entsorgt, der
            ' Effekt bleibt; der fertige Schattierer haelt seinen Verlauf selbst.
            Using ramp = SKShader.CreateLinearGradient(New SKPoint(0, 0), New SKPoint(1, 0), colors, positions, tile)
                Using uniforms = New SKRuntimeEffectUniforms(effect)
                    uniforms.Add("rampStart", rampStart)
                    uniforms.Add("rampSpan", Math.Max(0.001F, rampSpan))
                    Using children = New SKRuntimeEffectChildren(effect)
                        children.Add("ramp", ramp)
                        Dim matrix = SKMatrix.CreateTranslation(center.X, center.Y).
                            PreConcat(SKMatrix.CreateRotationDegrees(angleDegrees)).
                            PreConcat(SKMatrix.CreateScale(Math.Max(0.5F, rx), Math.Max(0.5F, ry)))
                        Return effect.ToShader(uniforms, children, matrix)
                    End Using
                End Using
            End Using
        End Function

        Private Shared Sub DrawRoundedRectangle(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Dim radius = Math.Min(rect.Width, rect.Height) * 0.18F
            If gradient IsNot Nothing Then
                Using shader = CreateFillGradientShader(rect, gradient)
                    Using fillPaint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                        canvas.DrawRoundRect(rect, radius, radius, fillPaint)
                    End Using
                End Using
            ElseIf fill.Alpha > 0 Then
                Using fillPaint = New SKPaint With {.Color = fill, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                    canvas.DrawRoundRect(rect, radius, radius, fillPaint)
                End Using
            End If
            Using strokePaint = ObjectStrokePaint(stroke, strokeWidth)
                canvas.DrawRoundRect(rect, radius, radius, strokePaint)
            End Using
        End Sub

        Private Shared Sub DrawSquare(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Dim side = Math.Min(rect.Width, rect.Height)
            Dim x = rect.MidX - side / 2.0F
            Dim y = rect.MidY - side / 2.0F
            DrawShape(canvas, New SKRect(x, y, x + side, y + side), fill, stroke, strokeWidth, False, gradient)
        End Sub

        Private Shared Sub DrawTriangle(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top)
                path.LineTo(rect.Right, rect.Bottom)
                path.LineTo(rect.Left, rect.Bottom)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawCone(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top + rect.Height * 0.12F)
                path.LineTo(rect.Right * 0.86F, rect.Bottom * 0.74F)
                path.ArcTo(New SKRect(rect.Left + rect.Width * 0.15F, rect.Bottom * 0.60F, rect.Right - rect.Width * 0.15F, rect.Bottom * 0.94F), 0, 180, False)
                path.LineTo(rect.MidX, rect.Top + rect.Height * 0.12F)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth)
            End Using
        End Sub

        Private Shared Sub DrawPyramid(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top)
                path.LineTo(rect.Right, rect.Bottom)
                path.LineTo(rect.Left, rect.Bottom)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth)
            End Using
            Using linePaint = ObjectStrokePaint(stroke, Math.Max(1.0F, strokeWidth * 0.7F), cap:=SKStrokeCap.Round, outline:=False)
                canvas.DrawLine(rect.MidX, rect.Top, rect.MidX, rect.Bottom - rect.Height * 0.18F, linePaint)
            End Using
        End Sub

        Private Shared Sub DrawTrapezoid(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                Dim inset = rect.Width * 0.22F
                path.MoveTo(rect.Left + inset, rect.Top)
                path.LineTo(rect.Right - inset, rect.Top)
                path.LineTo(rect.Right, rect.Bottom)
                path.LineTo(rect.Left, rect.Bottom)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawDiamond(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top)
                path.LineTo(rect.Right, rect.MidY)
                path.LineTo(rect.MidX, rect.Bottom)
                path.LineTo(rect.Left, rect.MidY)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawRegularPolygon(canvas As SKCanvas, rect As SKRect, sides As Integer, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                AddRegularPoints(path, rect, Math.Max(3, sides), 0.45F, -Math.PI / 2)
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawStar(canvas As SKCanvas, rect As SKRect, points As Integer, innerRadiusFactor As Single, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                Dim cx = rect.MidX
                Dim cy = rect.MidY
                Dim outerRadius = Math.Min(rect.Width, rect.Height) * 0.46F
                Dim innerRadius = outerRadius * innerRadiusFactor
                Dim total = Math.Max(3, points) * 2
                For i = 0 To total - 1
                    Dim radius = If(i Mod 2 = 0, outerRadius, innerRadius)
                    Dim angle = -Math.PI / 2 + i * Math.PI / points
                    Dim x = CSng(cx + Math.Cos(angle) * radius)
                    Dim y = CSng(cy + Math.Sin(angle) * radius)
                    If i = 0 Then path.MoveTo(x, y) Else path.LineTo(x, y)
                Next
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawDroplet(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top + rect.Height * 0.04F)
                path.CubicTo(rect.Right - rect.Width * 0.18F, rect.Top + rect.Height * 0.34F,
                             rect.Right - rect.Width * 0.06F, rect.Top + rect.Height * 0.58F,
                             rect.Right - rect.Width * 0.22F, rect.Top + rect.Height * 0.79F)
                path.CubicTo(rect.Right - rect.Width * 0.38F, rect.Bottom - rect.Height * 0.01F,
                             rect.Left + rect.Width * 0.38F, rect.Bottom - rect.Height * 0.01F,
                             rect.Left + rect.Width * 0.22F, rect.Top + rect.Height * 0.79F)
                path.CubicTo(rect.Left + rect.Width * 0.06F, rect.Top + rect.Height * 0.58F,
                             rect.Left + rect.Width * 0.18F, rect.Top + rect.Height * 0.34F,
                             rect.MidX, rect.Top + rect.Height * 0.04F)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawSpeechBubble(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Dim tailHeight = rect.Height * 0.20F
            Dim radius = Math.Min(rect.Width, rect.Height) * 0.12F
            Dim body = New SKRect(rect.Left + rect.Width * 0.04F,
                                  rect.Top + rect.Height * 0.06F,
                                  rect.Right - rect.Width * 0.04F,
                                  rect.Bottom - tailHeight)
            Using path = New SKPath()
                path.MoveTo(body.Left + radius, body.Top)
                path.LineTo(body.Right - radius, body.Top)
                path.QuadTo(body.Right, body.Top, body.Right, body.Top + radius)
                path.LineTo(body.Right, body.Bottom - radius)
                path.QuadTo(body.Right, body.Bottom, body.Right - radius, body.Bottom)
                path.LineTo(rect.Left + rect.Width * 0.46F, body.Bottom)
                path.LineTo(rect.Left + rect.Width * 0.24F, rect.Bottom - rect.Height * 0.04F)
                path.LineTo(rect.Left + rect.Width * 0.27F, body.Bottom)
                path.LineTo(body.Left + radius, body.Bottom)
                path.QuadTo(body.Left, body.Bottom, body.Left, body.Bottom - radius)
                path.LineTo(body.Left, body.Top + radius)
                path.QuadTo(body.Left, body.Top, body.Left + radius, body.Top)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawEllipseSpeechBubble(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Top + rect.Height * 0.07F)
                path.CubicTo(rect.Right - rect.Width * 0.12F, rect.Top + rect.Height * 0.07F,
                             rect.Right - rect.Width * 0.03F, rect.Top + rect.Height * 0.28F,
                             rect.Right - rect.Width * 0.04F, rect.Top + rect.Height * 0.48F)
                path.CubicTo(rect.Right - rect.Width * 0.05F, rect.Top + rect.Height * 0.70F,
                             rect.Right - rect.Width * 0.25F, rect.Top + rect.Height * 0.84F,
                             rect.Right - rect.Width * 0.45F, rect.Top + rect.Height * 0.86F)
                path.LineTo(rect.Left + rect.Width * 0.24F, rect.Bottom - rect.Height * 0.05F)
                path.LineTo(rect.Left + rect.Width * 0.32F, rect.Top + rect.Height * 0.82F)
                path.CubicTo(rect.Left + rect.Width * 0.13F, rect.Top + rect.Height * 0.72F,
                             rect.Left + rect.Width * 0.04F, rect.Top + rect.Height * 0.56F,
                             rect.Left + rect.Width * 0.04F, rect.Top + rect.Height * 0.40F)
                path.CubicTo(rect.Left + rect.Width * 0.04F, rect.Top + rect.Height * 0.20F,
                             rect.Left + rect.Width * 0.18F, rect.Top + rect.Height * 0.07F,
                             rect.MidX, rect.Top + rect.Height * 0.07F)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawRectSpeechBubble(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Dim tailHeight = rect.Height * 0.20F
            Dim body = New SKRect(rect.Left + rect.Width * 0.04F,
                                  rect.Top + rect.Height * 0.05F,
                                  rect.Right - rect.Width * 0.04F,
                                  rect.Bottom - tailHeight)
            Using path = New SKPath()
                path.MoveTo(body.Left, body.Top)
                path.LineTo(body.Right, body.Top)
                path.LineTo(body.Right, body.Bottom)
                path.LineTo(rect.MidX + rect.Width * 0.16F, body.Bottom)
                path.LineTo(rect.MidX + rect.Width * 0.03F, rect.Bottom - rect.Height * 0.04F)
                path.LineTo(rect.MidX - rect.Width * 0.10F, body.Bottom)
                path.LineTo(body.Left, body.Bottom)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawHeart(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.MidX, rect.Bottom - rect.Height * 0.10F)
                path.CubicTo(rect.Left + rect.Width * 0.08F, rect.Top + rect.Height * 0.58F, rect.Left, rect.Top + rect.Height * 0.24F, rect.Left + rect.Width * 0.26F, rect.Top + rect.Height * 0.12F)
                path.CubicTo(rect.Left + rect.Width * 0.40F, rect.Top + rect.Height * 0.05F, rect.MidX, rect.Top + rect.Height * 0.17F, rect.MidX, rect.Top + rect.Height * 0.32F)
                path.CubicTo(rect.MidX, rect.Top + rect.Height * 0.17F, rect.Left + rect.Width * 0.60F, rect.Top + rect.Height * 0.05F, rect.Left + rect.Width * 0.74F, rect.Top + rect.Height * 0.12F)
                path.CubicTo(rect.Right, rect.Top + rect.Height * 0.24F, rect.Right - rect.Width * 0.08F, rect.Top + rect.Height * 0.58F, rect.MidX, rect.Bottom - rect.Height * 0.10F)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub DrawCloud(canvas As SKCanvas, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional gradient As GradientFillSpec = Nothing)
            Using path = New SKPath()
                path.MoveTo(rect.Left + rect.Width * 0.24F, rect.Bottom - rect.Height * 0.22F)
                path.CubicTo(rect.Left + rect.Width * 0.07F, rect.Bottom - rect.Height * 0.22F, rect.Left + rect.Width * 0.04F, rect.Top + rect.Height * 0.47F, rect.Left + rect.Width * 0.18F, rect.Top + rect.Height * 0.39F)
                path.CubicTo(rect.Left + rect.Width * 0.20F, rect.Top + rect.Height * 0.19F, rect.Left + rect.Width * 0.42F, rect.Top + rect.Height * 0.12F, rect.Left + rect.Width * 0.55F, rect.Top + rect.Height * 0.27F)
                path.CubicTo(rect.Left + rect.Width * 0.66F, rect.Top + rect.Height * 0.20F, rect.Left + rect.Width * 0.82F, rect.Top + rect.Height * 0.28F, rect.Left + rect.Width * 0.83F, rect.Top + rect.Height * 0.44F)
                path.CubicTo(rect.Right - rect.Width * 0.02F, rect.Top + rect.Height * 0.49F, rect.Right - rect.Width * 0.06F, rect.Bottom - rect.Height * 0.22F, rect.Right - rect.Width * 0.22F, rect.Bottom - rect.Height * 0.22F)
                path.Close()
                DrawClosedPath(canvas, path, fill, stroke, strokeWidth, rect, gradient)
            End Using
        End Sub

        Private Shared Sub AddRegularPoints(path As SKPath, rect As SKRect, count As Integer, radiusFactor As Single, startAngle As Double)
            Dim radius = Math.Min(rect.Width, rect.Height) * radiusFactor
            For i = 0 To count - 1
                Dim angle = startAngle + i * Math.PI * 2.0 / count
                Dim x = CSng(rect.MidX + Math.Cos(angle) * radius)
                Dim y = CSng(rect.MidY + Math.Sin(angle) * radius)
                If i = 0 Then path.MoveTo(x, y) Else path.LineTo(x, y)
            Next
            path.Close()
        End Sub

        Private Shared Sub DrawSpiral(canvas As SKCanvas, rect As SKRect, stroke As SKColor, strokeWidth As Single)
            Using path = New SKPath()
                Dim cx = rect.MidX
                Dim cy = rect.MidY
                Dim maxRadius = Math.Min(rect.Width, rect.Height) * 0.40F
                Dim minRadius = Math.Max(3.0F, maxRadius * 0.12F)
                Dim turns = 2.6F
                Dim points = 80
                For i = 0 To points
                    Dim t = i / CDbl(points)
                    Dim angle = -Math.PI / 2 + turns * 2 * Math.PI * t
                    Dim radius = maxRadius - (maxRadius - minRadius) * t
                    Dim x = cx + Math.Cos(angle) * radius
                    Dim y = cy + Math.Sin(angle) * radius
                    If i = 0 Then
                        path.MoveTo(CSng(x), CSng(y))
                    Else
                        path.LineTo(CSng(x), CSng(y))
                    End If
                Next
                Using paint = New SKPaint With {.Color = stroke, .Style = SKPaintStyle.Stroke, .StrokeWidth = Math.Max(1.0F, strokeWidth), .IsAntialias = True, .StrokeCap = SKStrokeCap.Round, .StrokeJoin = SKStrokeJoin.Round}
                    canvas.DrawPath(path, paint)
                End Using
            End Using
        End Sub

        Private Shared Sub DrawClosedPath(canvas As SKCanvas, path As SKPath, fill As SKColor, stroke As SKColor, strokeWidth As Single, Optional fillBounds As SKRect = Nothing, Optional gradient As GradientFillSpec = Nothing)
            If gradient IsNot Nothing Then
                Dim bounds = If(fillBounds.IsEmpty, path.Bounds, fillBounds)
                Using shader = CreateFillGradientShader(bounds, gradient)
                    Using fillPaint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                        canvas.DrawPath(path, fillPaint)
                    End Using
                End Using
            ElseIf fill.Alpha > 0 Then
                Using fillPaint = New SKPaint With {.Color = fill, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                    canvas.DrawPath(path, fillPaint)
                End Using
            End If
            ' Ohne Breite keine Kontur: eine Breite von null bedeutet ausdrücklich "keine", und Skia
            ' zeichnet bei null trotzdem eine Haarlinie.
            If strokeWidth <= 0.0F OrElse stroke.Alpha = 0 Then Return
            Using strokePaint = ObjectStrokePaint(stroke, strokeWidth, SKStrokeJoin.Round, SKStrokeCap.Round)
                canvas.DrawPath(path, strokePaint)
            End Using
        End Sub

        Private Shared Sub DrawLine(canvas As SKCanvas, rect As SKRect, stroke As SKColor, strokeWidth As Single, arrow As Boolean)
            Dim effectiveStrokeWidth = If(arrow, strokeWidth, Math.Max(2.0F, strokeWidth))
            Using paint = New SKPaint With {.Color = stroke, .Style = SKPaintStyle.Stroke, .StrokeWidth = effectiveStrokeWidth, .StrokeCap = SKStrokeCap.Round, .IsAntialias = True}
                If arrow Then
                    Dim head = Math.Min(rect.Width * 0.28F, Math.Max(12.0F, strokeWidth * 4.0F))
                    Dim pad = Math.Max(strokeWidth * 0.5F, 1.0F)
                    Dim start = New SKPoint(rect.Left + pad, rect.MidY)
                    Dim tip = New SKPoint(rect.Right - pad, rect.MidY)
                    Dim headBackX = tip.X - head
                    Dim headHalfHeight = Math.Min(rect.Height * 0.36F, head * 0.55F)
                    canvas.DrawLine(start, tip, paint)
                    canvas.DrawLine(tip, New SKPoint(headBackX, tip.Y - headHalfHeight), paint)
                    canvas.DrawLine(tip, New SKPoint(headBackX, tip.Y + headHalfHeight), paint)
                Else
                    canvas.DrawLine(rect.Left, rect.MidY, rect.Right, rect.MidY, paint)
                End If
            End Using
        End Sub

        Private Shared Sub DrawSingleGlyph(canvas As SKCanvas, glyph As String, rect As SKRect, fill As SKColor, stroke As SKColor, strokeWidth As Single, fontFamily As String)
            Dim text = glyph.Trim()
            If text.Length = 0 Then text = "★"
            Dim fontSize = Math.Max(12.0F, Math.Min(rect.Width, rect.Height) * 0.82F)
            Using font = CreateFont(fontFamily, fontSize)
                Using paint = New SKPaint With {.IsAntialias = True}
                    ' Geformt wie jeder Text: ein Symbol aus mehreren Zeichen (Emoji mit
                    ' Verbinder, Zeichen mit Akzent) ist sonst kein Zeichen, sondern mehrere.
                    Dim shaped = TextShaper.Shape(font, text)
                    Dim bounds = TextShaper.MeasureInk(shaped, font)
                    Dim x = rect.MidX - bounds.MidX
                    Dim y = rect.MidY - bounds.MidY
                    ' Ohne eigene Einstellung liegt die Kontur UNTER der Fuellung, wie schon immer -
                    ' die Fuellung deckt ihre innere Haelfte. Mit Lage, Haerte oder Ecken liegt sie
                    ' darueber, sonst bliebe eine Kontur innen unsichtbar.
                    Dim strokeOnTop = StrokeDrawsOnTop()
                    If strokeWidth > 0 AndAlso Not strokeOnTop Then
                        Using strokePaint = ObjectStrokePaint(stroke, strokeWidth)
                            TextShaper.Draw(canvas, shaped, font, x, y, strokePaint)
                        End Using
                    End If
                    paint.Style = SKPaintStyle.Fill
                    paint.Color = fill
                    ApplyFillEraser(paint)
                    TextShaper.Draw(canvas, shaped, font, x, y, paint)
                    paint.BlendMode = SKBlendMode.SrcOver
                    If strokeWidth > 0 AndAlso strokeOnTop Then
                        Using strokePaint = ObjectStrokePaint(stroke, strokeWidth)
                            TextShaper.Draw(canvas, shaped, font, x, y, strokePaint)
                        End Using
                    End If
                End Using
            End Using
        End Sub

        Private Shared Sub DrawQrCode(canvas As SKCanvas, text As String, rect As SKRect, dark As SKColor, light As SKColor)
            Using generator = New QRCodeGenerator()
                Using data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q)
                    Dim modules = data.ModuleMatrix
                    Dim count = modules.Count
                    If count <= 0 Then Return
                    Dim size = Math.Min(rect.Width, rect.Height)
                    Dim left = rect.Left + (rect.Width - size) / 2.0F
                    Dim top = rect.Top + (rect.Height - size) / 2.0F
                    Dim cell = size / count
                    Using bg = New SKPaint With {.Color = If(light.Alpha = 0, SKColors.White, light), .Style = SKPaintStyle.Fill, .IsAntialias = False}
                        canvas.DrawRect(left, top, size, size, bg)
                    End Using
                    Using fg = New SKPaint With {.Color = dark, .Style = SKPaintStyle.Fill, .IsAntialias = False}
                        For row As Integer = 0 To count - 1
                            For col As Integer = 0 To modules(row).Count - 1
                                If modules(row)(col) Then
                                    ' Math.Ceiling liefert Double, DrawRect nimmt Single.
                                    Dim edge = CSng(Math.Ceiling(cell))
                                    canvas.DrawRect(left + col * cell, top + row * cell, edge, edge, fg)
                                End If
                            Next
                        Next
                    End Using
                End Using
            End Using
        End Sub

        Private Shared Function WithAlpha(color As SKColor, alpha As Byte) As SKColor
            Return New SKColor(color.Red, color.Green, color.Blue, alpha)
        End Function

        ''' <summary>Textbreite EINSCHLIESSLICH Zeichenabstand, aus dem geformten Text (siehe
        ''' <see cref="TextShaper"/>). Muss ueberall dort benutzt werden, wo gemessen wird - sonst
        ''' passen Einpassung auf den Pfad, Ausrichtung und Rahmen nicht zum gezeichneten Text.</summary>
        Private Shared Function MeasureTextSpaced(font As SKFont, text As String, spacing As Single) As Single
            If String.IsNullOrEmpty(text) Then Return 0.0F
            Return TextShaper.MeasureWidth(font, text, spacing)
        End Function

        ''' <summary>Zeichnet eine geformte Zeile. Der Zeichenabstand faellt zwischen ZEICHENGRUPPEN,
        ''' nicht zwischen einzelne Zeichen: ein Thai-Tonzeichen bleibt auf seinem Buchstaben, statt
        ''' wie frueher als eigenes Zeichen daneben gesetzt zu werden.</summary>
        Private Shared Sub DrawTextSpaced(canvas As SKCanvas, text As String, x As Single, baseline As Single,
                                          font As SKFont, paint As SKPaint, spacing As Single)
            If String.IsNullOrEmpty(text) Then Return
            TextShaper.DrawText(canvas, text, x, baseline, font, paint, spacing)
        End Sub

        ''' <summary>Text auf einem Pfad: jede Zeichengruppe wird mit ihrer Mitte auf den Pfad gesetzt
        ''' und zur Tangente gedreht, starr und ohne die Glyphe zu verbiegen - dasselbe wie Skias
        ''' DrawTextOnPath mit warpGlyphs:=False, nur geformt und mit eigenem Vorschub. Eine Gruppe
        ''' dreht als Ganzes; ihre Zeichen behalten untereinander die Lage aus der Formung.</summary>
        Private Shared Sub DrawTextOnPathSpaced(canvas As SKCanvas, text As String, path As SKPath,
                                                font As SKFont, paint As SKPaint, spacing As Single)
            If String.IsNullOrEmpty(text) Then Return
            Dim shaped = TextShaper.Shape(font, text, spacing)
            Dim glyphCount = shaped.Glyphs.Length
            Using measure = New SKPathMeasure(path, False)
                Dim pathLength = measure.Length
                Dim first = 0
                While first < glyphCount
                    Dim last = first
                    Dim width = shaped.Advance(first)
                    While last + 1 < glyphCount AndAlso shaped.ClusterIndex(last + 1) = shaped.ClusterIndex(first)
                        last += 1
                        width += shaped.Advance(last)
                    End While
                    Dim clusterStart = shaped.PenX(first)
                    Dim center = clusterStart + width / 2.0F
                    If center > pathLength Then Exit While
                    Dim pos As SKPoint, tangent As SKPoint
                    If measure.GetPositionAndTangent(center, pos, tangent) Then
                        Dim angle = CSng(Math.Atan2(tangent.Y, tangent.X) * 180.0 / Math.PI)
                        Dim state = canvas.Save()
                        canvas.Translate(pos.X, pos.Y)
                        canvas.RotateDegrees(angle)
                        TextShaper.DrawGlyphs(canvas, shaped, font, first, last - first + 1, -center, 0.0F, paint)
                        canvas.RestoreToCount(state)
                    End If
                    first = last + 1
                End While
            End Using
        End Sub

        ''' <summary>WO DER TEXT EINES OBJEKTS LANDET, relativ zur linken oberen Ecke seines
        ''' Rahmens - nach genau der Anordnung von <see cref="DrawWrappedText"/>: erste Grundlinie
        ''' bei Schriftgröße, Zeilen nur an Zeilenenden, kein Umbruch am Rahmen. Ein langes Wort
        ''' ragt deshalb über den Rahmen hinaus, und das darf es auch; der gebackene Weg zeichnet es
        ''' vollständig.
        '''
        ''' Gebraucht vom Zwischenspeicher der Anzeige (RenderAnnotationOverlaySk): dessen Bitmap
        ''' hatte nur die Größe des Rahmens, und was darüber hinausragte, fehlte in der Anzeige. Ein
        ''' Wasserzeichen stand im Editor dadurch sichtbar woanders als im Ergebnis, und beim
        ''' Zusammenlegen schien es zu springen (Nutzerbefund).
        '''
        ''' Großzügig gerechnet: ein halbes Geviert für Überhänge (Kursive, Unterlängen einzelner
        ''' Schnitte) plus die halbe Kontur. Zu viel Rand kostet ein paar leere Bildpunkte, zu wenig
        ''' schneidet wieder ab.</summary>
        Friend Shared Function MeasureAnnotationTextExtent(text As String, fontFamily As String, fontSize As Single,
                                                           letterSpacingPercent As Single, bold As Boolean, italic As Boolean,
                                                           strokeWidth As Single,
                                                           Optional lineSpacingPercent As Single = 0) As SKRect
            If String.IsNullOrEmpty(text) OrElse fontSize <= 0 Then Return SKRect.Empty
            Using font = CreateTextFont(fontFamily, fontSize, text, bold, italic)
                Dim spacing = font.Size * letterSpacingPercent / 100.0F
                Dim metrics = font.Metrics
                Dim lineHeight = GetTextLineHeight(font, lineSpacingPercent)
                Dim lines = text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
                Dim widest = 0.0F
                For Each line In lines
                    widest = Math.Max(widest, MeasureTextSpaced(font, line, spacing))
                Next
                Dim margin = fontSize * 0.5F + Math.Max(0.0F, strokeWidth) / 2.0F
                Dim top = fontSize + metrics.Ascent
                Dim bottom = fontSize + (lines.Length - 1) * lineHeight + metrics.Descent
                Return New SKRect(-margin, top - margin, widest + margin, bottom + margin)
            End Using
        End Function

        ''' <summary>DIE SICHTBAREN GLYPHENKANTEN eines Textobjekts, relativ zur linken oberen Ecke
        ''' seines Rahmens - nach genau der Anordnung von <see cref="DrawWrappedText"/> und
        ''' <see cref="DrawTextSpaced"/>, mit derselben Schrift (Schnitt und Ersatzschrift aus
        ''' CreateTextFont) und der halben Kontur. Anders als MeasureAnnotationTextExtent ohne
        ''' Sicherheitsrand: daraus entsteht der Rahmen selbst (gleiche Ränder gegenüber) und die
        ''' Kanten, an denen ein Text einrastet. Leer, wenn keine Zeile eine sichtbare Glyphe hat.</summary>
        Friend Shared Function MeasureAnnotationTextInk(text As String, fontFamily As String, fontSize As Single,
                                                        letterSpacingPercent As Single, bold As Boolean, italic As Boolean,
                                                        strokeWidth As Single, Optional alignment As String = "Left",
                                                        Optional lineWidth As Single = 0.0F,
                                                        Optional lineSpacingPercent As Single = 0) As SKRect
            If String.IsNullOrEmpty(text) OrElse fontSize <= 0 Then Return SKRect.Empty
            Using font = CreateTextFont(fontFamily, fontSize, text, bold, italic)
                Dim spacing = font.Size * letterSpacingPercent / 100.0F
                Dim lineHeight = GetTextLineHeight(font, lineSpacingPercent)
                Dim ink = SKRect.Empty
                Dim baseline = fontSize
                Dim lines = text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
                Dim widest As Single = 0
                For Each line In lines
                    widest = Math.Max(widest, MeasureTextSpaced(font, line, spacing))
                Next
                ' Ohne vorhandene Box definiert die breiteste Zeile die Satzbreite. Bei einem
                ' gespeicherten Objekt muss die Messung exakt dessen maxWidth verwenden, auch
                ' wenn eine Zeile darüber hinausläuft; der Renderer tut das ebenfalls.
                Dim targetWidth = If(lineWidth > 0.0F, lineWidth, widest)
                Dim normalized = If(alignment, "Left").Trim()
                For lineIndex = 0 To lines.Length - 1
                    Dim line = lines(lineIndex)
                    Dim currentWidth = MeasureTextSpaced(font, line, spacing)
                    Dim lineX As Single = 0
                    If String.Equals(normalized, "Center", StringComparison.OrdinalIgnoreCase) Then
                        lineX = Math.Max(0.0F, (targetWidth - currentWidth) / 2.0F)
                    ElseIf String.Equals(normalized, "Right", StringComparison.OrdinalIgnoreCase) Then
                        lineX = Math.Max(0.0F, targetWidth - currentWidth)
                    End If
                    If line.Length > 0 Then
                        If String.Equals(normalized, "Justify", StringComparison.OrdinalIgnoreCase) AndAlso
                            lineIndex < lines.Length - 1 AndAlso line.Contains(" "c) AndAlso targetWidth > currentWidth Then
                            For Each span In GetJustifiedTextSpans(line, lineX, targetWidth, font, spacing)
                                AddTextSpanInk(ink, span.Text, span.X, baseline, font, spacing)
                            Next
                        Else
                            AddTextSpanInk(ink, line, lineX, baseline, font, spacing)
                        End If
                    End If
                    baseline += lineHeight
                Next
                If Not ink.IsEmpty AndAlso strokeWidth > 0 Then
                    ' Die Kontur zeichnet DrawAnnotationText mit mindestens einem Pixel.
                    Dim half = Math.Max(1.0F, strokeWidth) / 2.0F
                    ink.Inflate(half, half)
                End If
                Return ink
            End Using
        End Function

        ''' <summary>Schreibmarke im selben Zeichnungsraum und mit derselben Formung wie der Bildtext.</summary>
        Friend Shared Function MeasureAnnotationCaret(text As String, index As Integer, fontFamily As String,
                                                       fontSize As Single, spacing As Single, bold As Boolean, italic As Boolean,
                                                       alignment As String, width As Single,
                                                       Optional lineSpacingPercent As Single = 0) As SKPoint
            text = If(text, "")
            index = Math.Max(0, Math.Min(index, text.Length))
            Dim before = text.Substring(0, index)
            Dim lineStart = before.LastIndexOf(ControlChars.Lf) + 1
            Dim lineEnd = text.IndexOf(ControlChars.Lf, lineStart)
            If lineEnd < 0 Then lineEnd = text.Length
            Dim line = text.Substring(lineStart, lineEnd - lineStart).TrimEnd(ControlChars.Cr)
            Dim lineIndex = before.Count(Function(c) c = ControlChars.Lf)
            Dim localIndex = Math.Min(index - lineStart, line.Length)
            Using font = CreateTextFont(fontFamily, fontSize, text, bold, italic)
                Dim shaped = TextShaper.Shape(font, line, spacing)
                Dim x As Single = 0
                If String.Equals(alignment, "Center", StringComparison.OrdinalIgnoreCase) Then
                    x = Math.Max(0.0F, (width - shaped.Width) / 2.0F)
                ElseIf String.Equals(alignment, "Right", StringComparison.OrdinalIgnoreCase) Then
                    x = Math.Max(0.0F, width - shaped.Width)
                End If
                If shaped.Glyphs.Length > 0 Then
                    Dim starts = shaped.TextIndex.Distinct().OrderBy(Function(n) n).ToArray()
                    Dim rtl = shaped.TextIndex(0) > shaped.TextIndex(shaped.TextIndex.Length - 1)
                    Dim clusterStart = starts(0)
                    For Each start In starts
                        If start > localIndex Then Exit For
                        clusterStart = start
                    Next
                    Dim nextStart = line.Length
                    For Each start In starts
                        If start > clusterStart Then
                            nextStart = start
                            Exit For
                        End If
                    Next
                    Dim first = Array.IndexOf(shaped.TextIndex, clusterStart)
                    Dim last = Array.LastIndexOf(shaped.TextIndex, clusterStart)
                    Dim left = shaped.PenX(first)
                    Dim right = shaped.PenX(last) + shaped.Advance(last)
                    Dim fraction = If(nextStart > clusterStart, CSng(localIndex - clusterStart) / (nextStart - clusterStart), 0.0F)
                    x += If(rtl, right + (left - right) * fraction, left + (right - left) * fraction)
                End If
                Return New SKPoint(x, lineIndex * GetTextLineHeight(font, lineSpacingPercent))
            End Using
        End Function

        ''' <summary>Zeichnet Textzeilen eines Text-Objekts. KEIN automatischer Umbruch an der
        ''' Boxbreite mehr: die Auswahlbox wird aus den EXPLIZITEN Zeilen
        ''' gemessen (EstimateTextAnnotationSizePercent) - ein Breiten-Umbruch hier zeichnete dann
        ''' hoeher als die Box, und beim Verschieben blieben Fragmente des alten Stands stehen
        ''' (Geist ausserhalb des uebergebenen Rechtecks). Neue Zeilen entstehen ausschliesslich
        ''' ueber echte Zeilenumbrueche im Text (Strg+Enter in den Eingabefeldern).
        ''' <paramref name="maxWidth"/> bleibt in der Signatur, weil die Aufrufer sie fuer Formen
        ''' weiterreichen - fuer Text ist sie bewusst ohne Wirkung.
        ''' Der Abstand der Zeilen kommt aus <see cref="GetTextLineHeight"/>; die erste Grundlinie
        ''' liegt unabhaengig davon einen Grad unter der Oberkante.</summary>
        Private Shared Sub DrawWrappedText(canvas As SKCanvas, text As String, x As Single, y As Single, maxWidth As Single, fontSize As Single, font As SKFont, paint As SKPaint, Optional spacing As Single = 0, Optional alignment As String = "Left", Optional lineSpacingPercent As Single = 0)
            If String.IsNullOrEmpty(text) Then Return
            Dim lineHeight = GetTextLineHeight(font, lineSpacingPercent)
            Dim baseline = y + fontSize

            Dim lines = text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
            Dim normalized = If(alignment, "Left").Trim()
            For lineIndex = 0 To lines.Length - 1
                Dim line = lines(lineIndex)
                If line.Length > 0 Then
                    Dim lineWidth = MeasureTextSpaced(font, line, spacing)
                    Dim lineX = x
                    If String.Equals(normalized, "Center", StringComparison.OrdinalIgnoreCase) Then
                        lineX += Math.Max(0.0F, (maxWidth - lineWidth) / 2.0F)
                    ElseIf String.Equals(normalized, "Right", StringComparison.OrdinalIgnoreCase) Then
                        lineX += Math.Max(0.0F, maxWidth - lineWidth)
                    End If
                    If String.Equals(normalized, "Justify", StringComparison.OrdinalIgnoreCase) AndAlso
                       lineIndex < lines.Length - 1 AndAlso line.Contains(" "c) AndAlso maxWidth > lineWidth Then
                        DrawJustifiedText(canvas, line, lineX, baseline, maxWidth, font, paint, spacing)
                    Else
                        DrawTextSpaced(canvas, line, lineX, baseline, font, paint, spacing)
                    End If
                End If
                baseline += lineHeight
            Next
        End Sub

        Private Shared Sub DrawJustifiedText(canvas As SKCanvas, line As String, x As Single, baseline As Single,
                                             width As Single, font As SKFont, paint As SKPaint, spacing As Single)
            Dim spans = GetJustifiedTextSpans(line, x, width, font, spacing)
            If spans.Count <= 1 Then
                DrawTextSpaced(canvas, line, x, baseline, font, paint, spacing)
                Return
            End If
            For Each span In spans
                DrawTextSpaced(canvas, span.Text, span.X, baseline, font, paint, spacing)
            Next
        End Sub

        Private Structure JustifiedTextSpan
            Public Text As String
            Public X As Single
        End Structure

        Private Shared Sub AddTextSpanInk(ByRef ink As SKRect, text As String, x As Single, baseline As Single,
                                          font As SKFont, spacing As Single)
            If String.IsNullOrEmpty(text) Then Return
            Dim bounds = TextShaper.MeasureInk(TextShaper.Shape(font, text, spacing), font)
            If bounds.IsEmpty Then Return
            bounds.Offset(x, baseline)
            If ink.IsEmpty Then ink = bounds Else ink.Union(bounds)
        End Sub

        ''' <summary>Erhält alle Leerzeichen der Originalzeile. Der zusätzliche Blocksatzraum wird
        ''' gleichmäßig auf die Wortzwischenräume verteilt; führende und mehrfache Leerzeichen bleiben
        ''' mit ihrer ursprünglichen Breite erhalten.</summary>
        Private Shared Function GetJustifiedTextSpans(line As String, x As Single, width As Single,
                                                       font As SKFont, spacing As Single) As List(Of JustifiedTextSpan)
            Dim spans As New List(Of JustifiedTextSpan)()
            Dim words As New List(Of String)()
            Dim gaps As New List(Of String)()
            Dim cursor As Integer = 0
            While cursor < line.Length
                Dim start = cursor
                While cursor < line.Length AndAlso line(cursor) = " "c
                    cursor += 1
                End While
                If cursor > start Then gaps.Add(line.Substring(start, cursor - start))
                If cursor >= line.Length Then Exit While
                start = cursor
                While cursor < line.Length AndAlso line(cursor) <> " "c
                    cursor += 1
                End While
                words.Add(line.Substring(start, cursor - start))
            End While
            If words.Count = 0 Then Return spans

            Dim leading = If(line.Length > 0 AndAlso line(0) = " "c, gaps(0), "")
            Dim gapIndex = If(leading.Length > 0, 1, 0)
            Dim contentWidth As Single = 0
            For Each word In words
                contentWidth += MeasureTextSpaced(font, word, spacing)
            Next
            Dim stretchableGaps = Math.Max(0, words.Count - 1)
            Dim originalGapWidth As Single = 0
            For i = 0 To stretchableGaps - 1
                If gapIndex + i < gaps.Count Then originalGapWidth += MeasureTextSpaced(font, gaps(gapIndex + i), spacing)
            Next
            Dim leadingWidth = If(leading.Length > 0, MeasureTextSpaced(font, leading, spacing), 0.0F)
            Dim extra = If(stretchableGaps > 0, Math.Max(0.0F, width - leadingWidth - contentWidth - originalGapWidth), 0.0F)
            Dim extraPerGap = If(stretchableGaps > 0, extra / stretchableGaps, 0.0F)
            Dim position = x
            position += leadingWidth
            For wordIndex = 0 To words.Count - 1
                spans.Add(New JustifiedTextSpan With {.Text = words(wordIndex), .X = position})
                position += MeasureTextSpaced(font, words(wordIndex), spacing)
                If wordIndex < words.Count - 1 Then
                    Dim gap = If(gapIndex < gaps.Count, gaps(gapIndex), " ")
                    position += MeasureTextSpaced(font, gap, spacing) + extraPerGap
                    gapIndex += 1
                End If
            Next
            Return spans
        End Function

        Friend Shared Function ParseColor(value As String, fallback As SKColor) As SKColor
            If String.IsNullOrWhiteSpace(value) Then Return fallback
            Dim text = value.Trim().TrimStart("#"c)
            Try
                Dim raw As UInteger
                If UInteger.TryParse(text, Globalization.NumberStyles.HexNumber, Globalization.CultureInfo.InvariantCulture, raw) Then
                    If text.Length <= 6 Then
                        Return New SKColor(CByte((raw >> 16) And &HFFUI), CByte((raw >> 8) And &HFFUI), CByte(raw And &HFFUI), 255)
                    End If
                    Return New SKColor(CByte((raw >> 16) And &HFFUI), CByte((raw >> 8) And &HFFUI), CByte(raw And &HFFUI), CByte((raw >> 24) And &HFFUI))
                End If
            Catch
            End Try
            ' Erst wenn die Hexform nicht passt: ein Farbname aus einer alten Datei.
            Dim named As SKColor
            If TryParseColorName(value, named) Then Return named
            Return fallback
        End Function

        ''' <summary>Liest einen Farbnamen ("Red", "White", "Transparent"). Fruehere Fassungen
        ''' speicherten die Farbe eines Farbwaehlers ueber Color.ToString(), und das liefert fuer
        ''' jede Farbe, die genau einer benannten entspricht, den Namen statt #AARRGGBB. Die
        ''' Oberflaeche zeigte solche Farben richtig an, der Renderer nahm still seine Ersatzfarbe.
        ''' Gedacht als Rueckfall NACH der Hexform: auf dem Renderweg kostet er nur dort etwas, wo
        ''' wirklich ein Name steht. Text mit „#" vorn ist nie ein Name.</summary>
        Friend Shared Function TryParseColorName(value As String, ByRef color As SKColor) As Boolean
            If String.IsNullOrWhiteSpace(value) Then Return False
            Dim text = value.Trim()
            If text.StartsWith("#"c) Then Return False
            Dim parsed As Avalonia.Media.Color
            If Not Avalonia.Media.Color.TryParse(text, parsed) Then Return False
            color = New SKColor(parsed.R, parsed.G, parsed.B, parsed.A)
            Return True
        End Function

        ''' <summary>Macht aus einem Farbnamen die gespeicherte Form #AARRGGBB; alles andere kommt
        ''' unveraendert zurueck. Fuer das Laden alter Rezepte und Einstellungen.</summary>
        Friend Shared Function NormalizeColorName(value As String) As String
            Dim color As SKColor
            If Not TryParseColorName(value, color) Then Return value
            Return $"#{color.Alpha:X2}{color.Red:X2}{color.Green:X2}{color.Blue:X2}"
        End Function

    End Class

End Namespace
