Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Text.RegularExpressions

Namespace Services

    ''' <summary>Liest ein XMP-Preset (.xmp) und übersetzt es in ein
    ''' <see cref="ImageAdjustments"/>, das nur den LOOK trägt (Licht, Farbe, Details, Effekte, HSL,
    ''' Split-Toning, Tonwertkurven) - keine Geometrie, keine Objekte, keine Auswahl.
    ''' Bewusst ohne ViewModel: den Editor interessiert derselbe Look wie die Stapelverarbeitung der
    ''' Galerie, und zwei Abbildungen derselben XMP-Schlüssel würden garantiert auseinanderlaufen.</summary>
    Public Class XmpPresetService

        ''' <summary>Faktor von HueAdjustment* auf die Grad-Drehung unseres Farbmischers, je Band (Rot
        ''' bis Magenta); Erklaerung beim Einlesen. Ein Feld, damit die Reglereichung ihn per
        ''' Reflexion setzen kann (REGLER_MISCHER_FARBTON_SKALEN).</summary>
        Friend Shared HueImportScales As Double() = {0.3, 0.3, 0.3, 0.5, 0.6, 0.45, 0.4, 0.3}

        ''' <summary>Die nicht-destruktiven Teile eines Lightroom-XMPs, die nicht zum Look
        ''' gehören. Der Editor kann sie einzeln anbieten, statt Geometrie stillschweigend mit
        ''' einem Preset zu übernehmen.</summary>
        Public Class ImportExtras
            Public Property Geometry As New ImageAdjustments()
            Public Property HasTransform As Boolean
            Public Property HasCrop As Boolean
            ''' <summary>WELCHE Kanten das Preset nennt. Ein Preset kann eine einzelne Kante tragen,
            ''' und die uebrigen stehen dann im frisch erzeugten Geometry-Objekt auf 0. Wer alle vier
            ''' uebernimmt, loescht damit den vorhandenen Zuschnitt des Bildes.</summary>
            Public Property HasCropLeft As Boolean
            Public Property HasCropTop As Boolean
            Public Property HasCropRight As Boolean
            Public Property HasCropBottom As Boolean
            ''' <summary>Der Zuschnitt traegt einen Winkel. Dann sind die vier Werte keine Raender,
            ''' sondern zwei Ecken, und die Kanten in <see cref="Geometry"/> gelten NICHT: sie
            ''' haengen vom Seitenverhaeltnis des Bildes ab und entstehen erst beim Uebernehmen
            ''' (<see cref="ResolveRotatedCrop"/>).</summary>
            Public Property HasRotatedCrop As Boolean
            Public Property CropAngleDegrees As Double
            Public Property CropCornerLeft As Double
            Public Property CropCornerTop As Double
            Public Property CropCornerRight As Double
            Public Property CropCornerBottom As Double
            ''' Die Quelle sagt ausdruecklich, dass sie keinen Zuschnitt hat (HasCrop="False"). Zaehlt
            ''' nur fuer die eigenen Einstellungen eines Fotos (<see cref="LoadPhotoCrop"/>).
            Public Property CropSwitchedOff As Boolean
            Public Property HasLensCorrection As Boolean
            Public Property HasChromaticAberration As Boolean
            ''' Das Preset schaltet die Profilkorrektur ausdruecklich ab (LensProfileEnable="0").
            Public Property LensCorrectionOff As Boolean
            ''' Das Preset schaltet die Farbsaumkorrektur ausdruecklich ab (AutoLateralCA="0").
            Public Property ChromaticAberrationOff As Boolean
            ''' Das Preset entfernt violette Saeume (DefringePurpleAmount ueber 0). Die Staerke
            ''' (0 bis 20) wird nicht uebernommen: der eigene Schalter kennt nur an und aus.
            Public Property HasPurpleDefringe As Boolean
            ''' Das Preset schaltet das Entfernen violetter Saeume ausdruecklich ab
            ''' (DefringePurpleAmount="0").
            Public Property PurpleDefringeOff As Boolean
            Public Property ProfileName As String = ""
            Public Property HasEmbeddedProfileReference As Boolean
        End Class

        ''' <summary>Ein gedrehter Zuschnitt, umgerechnet in eine Begradigung mit erweiterter
        ''' Leinwand und vier Kanten auf dieser Leinwand.</summary>
        Public Structure RotatedCrop
            Public Valid As Boolean
            Public StraightenDegrees As Single
            Public LeftPercent As Single
            Public TopPercent As Single
            Public RightPercent As Single
            Public BottomPercent As Single
        End Structure

        ''' <summary>Rechnet die Kanten eines Zuschnitts von der Bezugsflaeche des Referenzprogramms
        ''' auf das Bild um, das der Editor zeigt. <paramref name="frame"/> nennt, wo dieses Bild in
        ''' der Bezugsflaeche liegt (RawDecodeService.ShownFrameInReferenceArea); ohne ihn sind
        ''' beide deckungsgleich, und die Werte bleiben. Die Ergebnisse koennen ausserhalb von 0
        ''' bis 1 liegen, wenn der Zuschnitt ueber unser Bild hinausreicht; begrenzt wird beim
        ''' Uebernehmen.</summary>
        Public Shared Function CropInFrame(left As Double, top As Double, right As Double, bottom As Double,
                                           frame As (Left As Double, Top As Double, Right As Double, Bottom As Double)?) As (Left As Double, Top As Double, Right As Double, Bottom As Double)
            If Not frame.HasValue Then Return (left, top, right, bottom)
            Dim f = frame.Value
            Dim width = f.Right - f.Left
            Dim height = f.Bottom - f.Top
            If width <= 0 OrElse height <= 0 Then Return (left, top, right, bottom)
            Return ((left - f.Left) / width, (top - f.Top) / height, (right - f.Left) / width, (bottom - f.Top) / height)
        End Function

        ''' <summary>Rechnet den gedrehten Zuschnitt einer Beistelldatei in unsere zwei Schritte um.
        '''
        ''' WIE DIE FELDER GEMEINT SIND (gegen das Referenzprogramm gemessen, an zwei Bildern mit
        ''' beiden Vorzeichen): links/oben und rechts/unten sind zwei gegenueberliegende ECKEN des
        ''' Zuschnitts im ungedrehten Bild, als Anteil von Breite und Hoehe. Der Winkel dreht das
        ''' Rechteck um seine erste Ecke; seine Achsen sind u = (cos a, sin a) und
        ''' v = (-sin a, cos a), y nach unten. Breite und Hoehe sind der Vektor von Ecke zu Ecke,
        ''' entlang dieser Achsen gemessen. Vier achsparallele Raender sind es nur ohne Winkel.
        '''
        ''' UNSERE ZWEI SCHRITTE dafuer: das Bild um -a begradigen, auf erweiterter Leinwand (die
        ''' Ecken bleiben erhalten), dann liegt das Rechteck achsparallel und wird zu vier Kanten.
        ''' Die Kanten haengen am Seitenverhaeltnis, deshalb braucht die Rechnung die Bildmasse.
        '''
        ''' Ungueltig ist ein Zuschnitt ohne Flaeche. Ragt er ueber das Bild hinaus, wird er an der
        ''' Leinwand begrenzt; das Referenzprogramm schreibt so einen Zuschnitt nicht.</summary>
        Public Shared Function ResolveRotatedCrop(cornerLeft As Double, cornerTop As Double,
                                                  cornerRight As Double, cornerBottom As Double,
                                                  angleDegrees As Double,
                                                  imageWidth As Integer, imageHeight As Integer) As RotatedCrop
            Dim result As New RotatedCrop()
            If imageWidth <= 0 OrElse imageHeight <= 0 Then Return result
            Dim radians = angleDegrees * Math.PI / 180.0
            Dim cosA = Math.Cos(radians), sinA = Math.Sin(radians)
            Dim dx = (cornerRight - cornerLeft) * imageWidth
            Dim dy = (cornerBottom - cornerTop) * imageHeight
            Dim cropWidth = dx * cosA + dy * sinA
            Dim cropHeight = dy * cosA - dx * sinA
            If cropWidth < 1 OrElse cropHeight < 1 Then Return result

            ' Die Begradigung dreht um die Bildmitte auf die Mitte der Huelle. Mit -a wird aus der
            ' Achse u die Waagerechte: x' = x cos a + y sin a, y' = -x sin a + y cos a.
            Dim straighten = -angleDegrees
            Dim hull = ImageProcessor.StraightenExpandedSize(imageWidth, imageHeight, straighten)
            Dim fromCenterX = cornerLeft * imageWidth - imageWidth / 2.0
            Dim fromCenterY = cornerTop * imageHeight - imageHeight / 2.0
            Dim leftOnHull = fromCenterX * cosA + fromCenterY * sinA + hull.Width / 2.0
            Dim topOnHull = -fromCenterX * sinA + fromCenterY * cosA + hull.Height / 2.0

            result.StraightenDegrees = CSng(straighten)
            result.LeftPercent = CSng(Clamp(leftOnHull / hull.Width * 100, 0, 99))
            result.TopPercent = CSng(Clamp(topOnHull / hull.Height * 100, 0, 99))
            result.RightPercent = CSng(Clamp((1 - (leftOnHull + cropWidth) / hull.Width) * 100, 0, 99))
            result.BottomPercent = CSng(Clamp((1 - (topOnHull + cropHeight) / hull.Height) * 100, 0, 99))
            result.Valid = True
            Return result
        End Function

        ''' <summary>Der Zuschnitt aus <paramref name="extras"/> als Geometrieschritte: ohne Winkel ein
        ''' crop-Schritt, mit Winkel eine Begradigung auf erweiterter Leinwand und ein crop-Schritt
        ''' darauf. EINE Rechnung fuer das Preset im Editor und fuer die Uebernahme der eigenen
        ''' Einstellungen eines Fotos (RawSidecarService). Die Drehung gehoert zum Zuschnitt und nicht
        ''' zum Ausrichten, weil der Ausschnitt ohne sie ein anderer waere.</summary>
        ''' <param name="frame">Wo das Bild in der Bezugsflaeche liegt, siehe <see cref="CropInFrame"/>.</param>
        ''' <param name="imageWidth">Masse des Bildes, auf das die Schritte folgen; nur ein Zuschnitt
        ''' mit Winkel haengt davon ab.</param>
        Public Shared Function CropSteps(extras As ImportExtras,
                                         frame As (Left As Double, Top As Double, Right As Double, Bottom As Double)?,
                                         imageWidth As Integer, imageHeight As Integer) As List(Of GeometryOperation)
            Dim steps As New List(Of GeometryOperation)()
            If extras Is Nothing OrElse Not extras.HasCrop Then Return steps
            ' NUR die Kanten, die die Quelle wirklich nennt. Ein Preset mit einer einzelnen Kante
            ' fuehrt die uebrigen drei als 0 - wer sie mit uebernimmt, loescht damit den Zuschnitt,
            ' den der Nutzer am Bild bereits gesetzt hat.
            Dim crop As New ImageAdjustments()
            Dim rotated As RotatedCrop = Nothing
            If extras.HasRotatedCrop Then
                Dim corners = CropInFrame(extras.CropCornerLeft, extras.CropCornerTop,
                                          extras.CropCornerRight, extras.CropCornerBottom, frame)
                rotated = ResolveRotatedCrop(corners.Left, corners.Top, corners.Right, corners.Bottom,
                                             extras.CropAngleDegrees, imageWidth, imageHeight)
            End If
            If rotated.Valid Then
                steps.Add(New GeometryOperation With {.Kind = "transform", .CropStraightenDegrees = rotated.StraightenDegrees,
                    .Adjustments = New ImageAdjustments With {
                        .StraightenDegrees = rotated.StraightenDegrees, .StraightenExpandCanvas = True}})
                crop.CropLeftPercent = rotated.LeftPercent
                crop.CropTopPercent = rotated.TopPercent
                crop.CropRightPercent = rotated.RightPercent
                crop.CropBottomPercent = rotated.BottomPercent
            ElseIf frame.HasValue Then
                ' Jede Kante einzeln: eine, die die Quelle nicht nennt, bleibt wie sie ist.
                Dim edges = CropInFrame(extras.Geometry.CropLeftPercent / 100.0,
                                        extras.Geometry.CropTopPercent / 100.0,
                                        1 - extras.Geometry.CropRightPercent / 100.0,
                                        1 - extras.Geometry.CropBottomPercent / 100.0, frame)
                If extras.HasCropLeft Then crop.CropLeftPercent = CSng(Math.Clamp(edges.Left * 100, 0, 99))
                If extras.HasCropTop Then crop.CropTopPercent = CSng(Math.Clamp(edges.Top * 100, 0, 99))
                If extras.HasCropRight Then crop.CropRightPercent = CSng(Math.Clamp((1 - edges.Right) * 100, 0, 99))
                If extras.HasCropBottom Then crop.CropBottomPercent = CSng(Math.Clamp((1 - edges.Bottom) * 100, 0, 99))
            Else
                If extras.HasCropLeft Then crop.CropLeftPercent = extras.Geometry.CropLeftPercent
                If extras.HasCropTop Then crop.CropTopPercent = extras.Geometry.CropTopPercent
                If extras.HasCropRight Then crop.CropRightPercent = extras.Geometry.CropRightPercent
                If extras.HasCropBottom Then crop.CropBottomPercent = extras.Geometry.CropBottomPercent
            End If
            steps.Add(New GeometryOperation With {.Kind = "crop", .LoadedCrop = True, .Adjustments = crop})
            Return steps
        End Function

        ''' <summary>"Ausrichten und Perspektive" einer XMP als Schritte, mit dem Vermerk ihrer Herkunft.
        ''' Leer, wenn alle Werte neutral sind.
        '''
        ''' Ausrichten und Perspektive sind verschiedene Geometrieschritte. Sie duerfen nicht gemeinsam
        ''' als "transform" gespeichert werden: dessen kompakter Clone traegt absichtlich nur
        ''' Vierteldrehung/Ausrichten/Spiegeln, waehrend die Perspektivwerte sonst beim Uebernehmen des
        ''' Rezepts verloren gingen.</summary>
        Public Shared Function TransformSteps(extras As ImportExtras) As List(Of GeometryOperation)
            Dim steps As New List(Of GeometryOperation)()
            If extras Is Nothing OrElse Not extras.HasTransform Then Return steps
            Dim g = extras.Geometry
            If Math.Abs(g.StraightenDegrees) >= 0.0001 Then
                steps.Add(New GeometryOperation With {.Kind = "transform", .LoadedStraightenDegrees = g.StraightenDegrees,
                    .Adjustments = New ImageAdjustments With {.StraightenDegrees = g.StraightenDegrees}})
            End If
            If Math.Abs(g.PerspectiveHorizontal) >= 0.0001 OrElse Math.Abs(g.PerspectiveVertical) >= 0.0001 OrElse
               Math.Abs(g.PerspectiveAspect) >= 0.0001 OrElse Math.Abs(g.PerspectiveScale) >= 0.0001 Then
                steps.Add(New GeometryOperation With {.Kind = "perspective", .LoadedPerspective = True,
                    .Adjustments = New ImageAdjustments With {
                        .PerspectiveHorizontal = g.PerspectiveHorizontal, .PerspectiveVertical = g.PerspectiveVertical,
                        .PerspectiveAspect = g.PerspectiveAspect, .PerspectiveScale = g.PerspectiveScale}})
            End If
            Return steps
        End Function

        ''' <summary>Setzt die Geometrie einer XMP in die vorhandenen Schritte ein.
        '''
        ''' Neues kommt an die Stelle dessen, was es ersetzt, damit spaetere Schritte dahinter bleiben und
        ''' dieselbe Datei zweimal geladen dieselben Schritte ergibt. Ersetzt es nichts, kommt es ans
        ''' Ende. "Ausrichten und Perspektive" steht dabei immer vor dem geladenen Zuschnitt, auch wenn
        ''' beides einzeln und in anderer Reihenfolge geladen wird: die Datei kennt nur diese Folge.
        ''' Ein eigener Zuschnitt behaelt seinen Platz davor.</summary>
        ''' <param name="transform">Die Schritte aus <see cref="TransformSteps"/>, Nothing ohne den Haken
        ''' oder die Angabe. Leer nimmt nur weg, was ein frueheres Laden angelegt hat.</param>
        ''' <param name="cropAfter">Was der Zuschnitt der Datei hinter diesen Schritten anlegt, Nothing ohne:
        ''' zuerst, was gilt, danach fruehere Lesarten zum Wiedererkennen.</param>
        ''' <param name="insertsCrop">Der Zuschnitt wird uebernommen; ohne dient <paramref name="cropAfter"/>
        ''' nur dazu, einen frueher geladenen ohne Vermerk zu erkennen.</param>
        ''' <param name="replacesCrop">Der Zuschnitt ersetzt jeden vorhandenen, statt dazuzukommen.</param>
        Public Shared Sub PlaceGeometry(steps As List(Of GeometryOperation), transform As List(Of GeometryOperation),
                                        cropAfter As Func(Of List(Of GeometryOperation), IList(Of List(Of GeometryOperation))),
                                        insertsCrop As Boolean, replacesCrop As Boolean)
            Dim ownTurn = SplitOwnTurn(steps)
            Dim transformPlace = If(transform Is Nothing, -1, RemoveLoadedTransform(steps, transform))
            If transform IsNot Nothing AndAlso Not insertsCrop Then
                Dim loadedCrop = LoadedCropPlace(steps, cropAfter)
                If loadedCrop >= 0 AndAlso (transformPlace < 0 OrElse transformPlace > loadedCrop) Then transformPlace = loadedCrop
            End If
            If transformPlace >= 0 Then steps.InsertRange(transformPlace, transform)
            Dim cropPlace = steps.Count
            If replacesCrop Then cropPlace = RemoveCrops(steps, cropAfter)
            If replacesCrop AndAlso transformPlace >= 0 AndAlso transform.Count > 0 AndAlso cropPlace <= steps.IndexOf(transform(0)) Then
                ' Der alte Zuschnitt stand davor, weil beides einzeln geladen wurde: jetzt gilt die Folge der Datei.
                steps.RemoveRange(steps.IndexOf(transform(0)), transform.Count)
                transformPlace = -1
            ElseIf replacesCrop AndAlso transform Is Nothing Then
                ' Ebenso, wenn die Lage frueher allein geladen wurde: sie rueckt vor den neuen Zuschnitt.
                Dim loaded = steps.Skip(cropPlace).Where(Function(item) item IsNot Nothing AndAlso item.IsLoadedTransform()).ToList()
                steps.RemoveAll(Function(item) loaded.Contains(item))
                steps.InsertRange(cropPlace, loaded)
                cropPlace += loaded.Count
            End If
            If transform IsNot Nothing AndAlso transformPlace < 0 Then
                steps.InsertRange(cropPlace, transform)
                cropPlace += transform.Count
            End If
            If insertsCrop Then steps.InsertRange(cropPlace, cropAfter(steps.Take(cropPlace).ToList())(0))
            If ownTurn IsNot Nothing Then JoinOwnTurn(steps, ownTurn)
        End Sub

        ''' <summary>Wo der zuletzt geladene Zuschnitt beginnt, seine Begradigung eingeschlossen, auch wenn
        ''' ihr Winkel seither geaendert ist. Ohne den Vermerk (Rezepte aus der Zeit davor) zaehlt nur
        ''' einer, der genau das ist, was dieselbe Datei an der Stelle anlegt.</summary>
        ''' <returns>-1, wenn es keinen gibt.</returns>
        Private Shared Function LoadedCropPlace(steps As List(Of GeometryOperation),
                                                cropAfter As Func(Of List(Of GeometryOperation), IList(Of List(Of GeometryOperation)))) As Integer
            For index = steps.Count - 1 To 0 Step -1
                If Not IsStep(steps(index), "crop") Then Continue For
                Dim straightened = index > 0 AndAlso IsStep(steps(index - 1), "transform")
                If steps(index).LoadedCrop Then
                    Return If(straightened AndAlso steps(index - 1).CropStraightenDegrees <> 0, index - 1, index)
                End If
                If cropAfter Is Nothing Then Continue For
                If straightened AndAlso IsUnmarkedCropStraighten(steps, index - 1, cropAfter) Then Return index - 1
                Dim place = index
                If cropAfter(steps.Take(index).ToList()).Any(
                    Function(candidate) candidate.Count = 1 AndAlso SameCrop(candidate(0).Adjustments, steps(place).Adjustments)) Then Return index
            Next
            Return -1
        End Function

        Private Shared Function SameCrop(a As ImageAdjustments, b As ImageAdjustments) As Boolean
            Return Math.Abs(a.CropLeftPercent - b.CropLeftPercent) < 0.01F AndAlso
                   Math.Abs(a.CropTopPercent - b.CropTopPercent) < 0.01F AndAlso
                   Math.Abs(a.CropRightPercent - b.CropRightPercent) < 0.01F AndAlso
                   Math.Abs(a.CropBottomPercent - b.CropBottomPercent) < 0.01F
        End Function

        ''' <summary>Loest eine Vierteldrehung oder Spiegelung aus dem Schritt, den eine XMP angelegt hat.
        ''' Der Editor fuehrt sie dort, sie kam aber erst nach dem Laden dazu und ist vom Nutzer. Danach
        ''' steht sie fuer sich hinter allem, was sich umschreiben laesst; das Bild ist dasselbe.</summary>
        ''' <returns>Der Schritt mit der eigenen Lage, Nothing ohne.</returns>
        Private Shared Function SplitOwnTurn(steps As List(Of GeometryOperation)) As GeometryOperation
            Dim index = steps.FindLastIndex(Function(item) IsStep(item, "transform"))
            If index < 0 OrElse Not (steps(index).StraightensCrop() OrElse steps(index).IsLoadedTransform()) Then Return Nothing
            Dim turn = ImageGeometryMapper.TurnOf(steps(index).Adjustments)
            If turn = 0 Then Return Nothing
            Dim own As New GeometryOperation With {.Kind = "transform", .Adjustments = New ImageAdjustments With {
                .RotationDegrees = steps(index).Adjustments.RotationDegrees,
                .FlipHorizontal = steps(index).Adjustments.FlipHorizontal, .FlipVertical = steps(index).Adjustments.FlipVertical}}
            steps(index) = WithTurn(steps(index), New ImageAdjustments(), ImageGeometryMapper.MirrorsTurn(turn))
            Dim back = ImageGeometryMapper.TurnBetween(turn, 0)
            index += 1
            While index < steps.Count
                Dim before = ImageGeometryMapper.StepBehindTurn(steps(index), back)
                If before Is Nothing Then Exit While
                steps(index) = before
                index += 1
            End While
            steps.Insert(index, own)
            Return own
        End Function

        ''' <summary>Das Gegenstueck zu <see cref="SplitOwnTurn"/>: die eigene Lage zurueck in die letzte
        ''' Begradigung davor, wo der Editor sie bedient. Geht das nicht, bleibt sie ein eigener Schritt.</summary>
        Private Shared Sub JoinOwnTurn(steps As List(Of GeometryOperation), own As GeometryOperation)
            Dim place = steps.IndexOf(own)
            If place < 1 Then Return
            Dim index = steps.FindLastIndex(place - 1, Function(item) IsStep(item, "transform"))
            If index < 0 OrElse ImageGeometryMapper.TurnOf(steps(index).Adjustments) <> 0 Then Return
            Dim turn = ImageGeometryMapper.TurnOf(own.Adjustments)
            Dim turned = steps.Skip(index + 1).Take(place - index - 1).Select(Function(item) ImageGeometryMapper.StepBehindTurn(item, turn)).ToList()
            If turned.Contains(Nothing) Then Return
            steps(index) = WithTurn(steps(index), own.Adjustments, ImageGeometryMapper.MirrorsTurn(turn))
            steps.RemoveRange(index + 1, place - index)
            steps.InsertRange(index + 1, turned)
        End Sub

        ''' <summary>Der Schritt mit einer anderen Lage; bei umgekehrtem Drehsinn mit umgekehrtem Winkel
        ''' samt seinen Vermerken.</summary>
        Private Shared Function WithTurn(item As GeometryOperation, turn As ImageAdjustments, mirrored As Boolean) As GeometryOperation
            Dim result = item.Clone()
            result.Adjustments.RotationDegrees = turn.RotationDegrees
            result.Adjustments.FlipHorizontal = turn.FlipHorizontal
            result.Adjustments.FlipVertical = turn.FlipVertical
            If mirrored Then
                result.Adjustments.StraightenDegrees = -result.Adjustments.StraightenDegrees
                result.CropStraightenDegrees = -result.CropStraightenDegrees
                result.LoadedStraightenDegrees = -result.LoadedStraightenDegrees
            End If
            Return result
        End Function

        ''' <summary>Nimmt weg, was ein frueheres Laden von "Ausrichten und Perspektive" angelegt hat:
        ''' Schritte mit dem Vermerk, und in Rezepten aus der Zeit davor nur, was genau die Schritte
        ''' dieser Datei sind, in mindestens zwei Werten. Alles andere kann von Hand sein und bleibt;
        ''' ein einzelner gleicher Winkel ist noch kein Beleg.</summary>
        ''' <returns>Die Stelle des ersten entfernten Schritts, -1 ohne.</returns>
        Private Shared Function RemoveLoadedTransform(steps As List(Of GeometryOperation), created As List(Of GeometryOperation)) As Integer
            Dim values = created.Sum(Function(item) {item.Adjustments.StraightenDegrees, item.Adjustments.PerspectiveHorizontal,
                item.Adjustments.PerspectiveVertical, item.Adjustments.PerspectiveAspect, item.Adjustments.PerspectiveScale}.Count(Function(value) value <> 0))
            Dim place = -1
            Dim index = 0
            While index < steps.Count
                Dim count = If(steps(index) IsNot Nothing AndAlso steps(index).IsLoadedTransform(), 1,
                               If(values >= 2 AndAlso StartsWithSteps(steps, index, created), created.Count, 0))
                If count = 0 Then
                    index += 1
                Else
                    steps.RemoveRange(index, count)
                    If place < 0 Then place = index
                End If
            End While
            Return place
        End Function

        Private Shared Function StartsWithSteps(steps As List(Of GeometryOperation), index As Integer, created As List(Of GeometryOperation)) As Boolean
            If created.Count = 0 OrElse index + created.Count > steps.Count Then Return False
            For i = 0 To created.Count - 1
                If Not IsStep(steps(index + i), created(i).Kind) OrElse
                   Not String.Equals(ImageProcessor.GeometryOperationsKey({steps(index + i)}.ToList()),
                                     ImageProcessor.GeometryOperationsKey({created(i)}.ToList()), StringComparison.Ordinal) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Nimmt alle Zuschnitte aus <paramref name="steps"/>, dazu jede Begradigung, die zu einem
        ''' gehoert. Alles andere bleibt: eigene Begradigungen, Perspektive, Bildgroesse.
        '''
        ''' Rezepte aus der Zeit vor dem Vermerk (GeometryOperation.CropStraightenDegrees) sagen nicht,
        ''' wessen Begradigung vor dem Zuschnitt steht. Sie faellt dort nur weg, wenn sie mit dem
        ''' Zuschnitt dahinter genau das ist, was die neue Quelle an dieser Stelle selbst anlegt; sonst
        ''' koennte sie von Hand sein und bleibt.</summary>
        ''' <param name="cropAfter">Was die neue Quelle hinter diesen Schritten anlegt, in jeder Lesart,
        ''' die es dafuer gibt oder gab.</param>
        ''' <returns>Die Stelle, an die der neue Zuschnitt gehoert: die des ersten entfernten, damit
        ''' spaetere Schritte hinter ihm bleiben. Ohne einen das Ende.</returns>
        Private Shared Function RemoveCrops(steps As List(Of GeometryOperation),
                                            cropAfter As Func(Of List(Of GeometryOperation), IList(Of List(Of GeometryOperation)))) As Integer
            Dim before = steps.ToList()
            Dim place = -1
            steps.Clear()
            For index = 0 To before.Count - 1
                Dim item = before(index)
                If IsStep(item, "crop") OrElse
                   (IsStep(item, "transform") AndAlso (item.StraightensCrop() OrElse IsUnmarkedCropStraighten(before, index, cropAfter))) Then
                    If place < 0 Then place = steps.Count
                Else
                    steps.Add(item)
                End If
            Next
            Return If(place < 0, steps.Count, place)
        End Function

        Private Shared Function IsUnmarkedCropStraighten(steps As List(Of GeometryOperation), index As Integer,
                                                         cropAfter As Func(Of List(Of GeometryOperation), IList(Of List(Of GeometryOperation)))) As Boolean
            If index + 1 >= steps.Count OrElse Not IsStep(steps(index + 1), "crop") Then Return False
            Dim a = steps(index).Adjustments
            If a.StraightenDegrees = 0 OrElse Not a.StraightenExpandCanvas OrElse
               a.RotationDegrees <> 0 OrElse a.FlipHorizontal OrElse a.FlipVertical Then Return False
            Dim crop = steps(index + 1).Adjustments
            For Each candidate In cropAfter(steps.Take(index).ToList())
                If candidate.Count <> 2 Then Continue For
                If Math.Abs(candidate(0).Adjustments.StraightenDegrees - a.StraightenDegrees) < 0.001F AndAlso
                   SameCrop(candidate(1).Adjustments, crop) Then Return True
            Next
            Return False
        End Function

        Private Shared Function IsStep(item As GeometryOperation, kind As String) As Boolean
            Return item?.Adjustments IsNot Nothing AndAlso String.Equals(If(item.Kind, "").Trim(), kind, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der Zuschnitt aus den EIGENEN Einstellungen eines Fotos, wie er dort steht (im
        ''' ungedrehten Sensorbild, siehe <see cref="OrientCrop"/>), oder Nothing, wenn die Quelle
        ''' keinen hat: ausdruecklich keiner (HasCrop="False"), keine Kante genannt, das volle Bild
        ''' oder Kanten ohne Flaeche dazwischen. Anders als bei einem Preset steht eine nicht
        ''' genannte Kante hier fuer den Bildrand. Liest nur den Text, nie die Bilddatei.</summary>
        Public Shared Function LoadPhotoCrop(xmpText As String) As ImportExtras
            Dim crop = LoadImportExtrasFromText(xmpText)
            If crop Is Nothing OrElse Not crop.HasCrop OrElse crop.CropSwitchedOff Then Return Nothing
            If crop.HasRotatedCrop Then Return crop
            Dim g = crop.Geometry
            Const FullEdge As Single = 0.0001F
            If g.CropLeftPercent <= FullEdge AndAlso g.CropTopPercent <= FullEdge AndAlso
               g.CropRightPercent <= FullEdge AndAlso g.CropBottomPercent <= FullEdge Then Return Nothing
            If g.CropLeftPercent + g.CropRightPercent >= 99 OrElse g.CropTopPercent + g.CropBottomPercent >= 99 Then Return Nothing
            Return crop
        End Function

        ''' <summary>Die ENDGUELTIGE Lage (EXIF, 1 bis 8), die eine Beistelldatei des Referenzprogramms
        ''' ihrem Foto gibt, oder 0. Dass sie die endgueltige ist und nicht die der Kamera, ist gemessen.
        '''
        ''' Das Feld schreiben auch andere Programme, als Abschrift der Kameralage oder mit eigener
        ''' Bedeutung. Es zaehlt deshalb nur, wenn die Datei vom Baukasten des Referenzprogramms
        ''' geschrieben ist (x:xmptk; wer sie mit einem anderen neu schreibt, traegt dort seinen ein) und
        ''' eine Entwicklung mit Fassung und Prozessversion traegt, beides in der Attributform, die auch
        ''' der Reglerleser versteht. Nennt sie zwei verschiedene Lagen, zaehlt keine.</summary>
        Public Shared Function LoadPhotoOrientation(xmpText As String) As Integer
            If String.IsNullOrWhiteSpace(xmpText) Then Return 0
            If Not Regex.IsMatch(xmpText, "<x:xmpmeta\s[^>]*x:xmptk\s*=\s*[""']Adobe XMP Core\b") Then Return 0
            Dim text = StripNestedCrsBlocks(xmpText)
            Dim values = ParseXmpValues(text)
            If GetXmpString(values, "Version").Length = 0 OrElse GetXmpString(values, "ProcessVersion").Length = 0 Then Return 0
            If GetXmpString(values, "HasSettings").Length > 0 AndAlso Not IsXmpTrue(values, "HasSettings") Then Return 0
            ' Die Beschreibung einer Vorlage ist kein Foto.
            If values.ContainsKey("PresetType") Then Return 0
            Dim named = Regex.Matches(text, "\stiff:Orientation\s*=\s*""(?<value>[^""]*)""").
                Select(Function(m) m.Groups("value").Value.Trim()).Distinct().ToList()
            Dim result As Integer
            If named.Count <> 1 OrElse Not Integer.TryParse(named(0), NumberStyles.None, CultureInfo.InvariantCulture, result) Then Return 0
            Return If(result >= 1 AndAlso result <= 8, result, 0)
        End Function

        ''' <summary>Legt den Zuschnitt eines Fotos aus dem UNGEDREHTEN Sensorbild in das Bild, wie es
        ''' der Decode ausgibt. Kanten und Winkel zaehlen im Sensorbild, vor der Drehung, die die
        ''' Kamera vermerkt hat, wie Retusche und Masken (XmpRetouchService). Gegen das
        ''' Referenzprogramm gemessen an allen acht Lagen.
        '''
        ''' Eine Vierteldrehung laesst den Winkel, wie er ist, eine Spiegelung kehrt ihn um. Die erste
        ''' Ecke ist danach eine andere: die, die im gezeigten Bild links oben liegt. Nothing bei einem
        ''' Zuschnitt ohne Flaeche.</summary>
        ''' <param name="flip">LibRaws flip: Bit 1 spiegelt die Spalten, Bit 2 die Zeilen, Bit 4
        ''' tauscht die Achsen.</param>
        ''' <param name="referenceWidth">Masse der Bezugsflaeche in der Lage des gezeigten Bildes; nur
        ''' ihr Verhaeltnis zaehlt, und nur bei einem Winkel.</param>
        Public Shared Function OrientCrop(crop As ImportExtras, flip As Integer,
                                          referenceWidth As Double, referenceHeight As Double) As ImportExtras
            If crop Is Nothing OrElse Not crop.HasCrop OrElse flip < 0 OrElse flip > 7 Then Return Nothing
            Dim mirrorColumns = (flip And 1) <> 0
            Dim mirrorRows = (flip And 2) <> 0
            Dim swapAxes = (flip And 4) <> 0
            Dim result As New ImportExtras With {
                .HasCrop = True, .HasCropLeft = True, .HasCropTop = True, .HasCropRight = True, .HasCropBottom = True}
            If Not crop.HasRotatedCrop Then
                Dim g = crop.Geometry
                ' Welche Kanten die Quelle nennt, wandert mit ihnen.
                Dim namedColumns = If(mirrorColumns, (First:=crop.HasCropRight, Last:=crop.HasCropLeft),
                                                     (First:=crop.HasCropLeft, Last:=crop.HasCropRight))
                Dim namedRows = If(mirrorRows, (First:=crop.HasCropBottom, Last:=crop.HasCropTop),
                                               (First:=crop.HasCropTop, Last:=crop.HasCropBottom))
                result.HasCropLeft = If(swapAxes, namedRows.First, namedColumns.First)
                result.HasCropTop = If(swapAxes, namedColumns.First, namedRows.First)
                result.HasCropRight = If(swapAxes, namedRows.Last, namedColumns.Last)
                result.HasCropBottom = If(swapAxes, namedColumns.Last, namedRows.Last)
                Dim columns = If(mirrorColumns, (First:=g.CropRightPercent, Last:=g.CropLeftPercent),
                                                (First:=g.CropLeftPercent, Last:=g.CropRightPercent))
                Dim rows = If(mirrorRows, (First:=g.CropBottomPercent, Last:=g.CropTopPercent),
                                          (First:=g.CropTopPercent, Last:=g.CropBottomPercent))
                result.Geometry.CropLeftPercent = If(swapAxes, rows.First, columns.First)
                result.Geometry.CropTopPercent = If(swapAxes, columns.First, rows.First)
                result.Geometry.CropRightPercent = If(swapAxes, rows.Last, columns.Last)
                result.Geometry.CropBottomPercent = If(swapAxes, columns.Last, rows.Last)
                Return result
            End If

            If referenceWidth < 1 OrElse referenceHeight < 1 Then Return Nothing
            Dim sensorWidth = If(swapAxes, referenceHeight, referenceWidth)
            Dim sensorHeight = If(swapAxes, referenceWidth, referenceHeight)
            Dim radians = crop.CropAngleDegrees * Math.PI / 180.0
            Dim dx = (crop.CropCornerRight - crop.CropCornerLeft) * sensorWidth
            Dim dy = (crop.CropCornerBottom - crop.CropCornerTop) * sensorHeight
            Dim cropWidth = dx * Math.Cos(radians) + dy * Math.Sin(radians)
            Dim cropHeight = dy * Math.Cos(radians) - dx * Math.Sin(radians)
            If cropWidth < 1 OrElse cropHeight < 1 Then Return Nothing
            ' Die Mitte des Rechtecks wandert mit dem Bild, Breite und Hoehe tauschen mit den Achsen.
            Dim centerX = (crop.CropCornerLeft + crop.CropCornerRight) / 2.0
            Dim centerY = (crop.CropCornerTop + crop.CropCornerBottom) / 2.0
            If mirrorColumns Then centerX = 1 - centerX
            If mirrorRows Then centerY = 1 - centerY
            If swapAxes Then
                Dim oldX = centerX
                centerX = centerY
                centerY = oldX
                Dim oldWidth = cropWidth
                cropWidth = cropHeight
                cropHeight = oldWidth
            End If
            ' Jede der drei Bewegungen ist fuer sich eine Spiegelung; zwei zusammen sind eine Drehung.
            Dim mirrored = mirrorColumns Xor mirrorRows Xor swapAxes
            result.HasRotatedCrop = True
            result.CropAngleDegrees = If(mirrored, -crop.CropAngleDegrees, crop.CropAngleDegrees)
            Dim turned = result.CropAngleDegrees * Math.PI / 180.0
            Dim halfX = (cropWidth * Math.Cos(turned) - cropHeight * Math.Sin(turned)) / 2.0 / referenceWidth
            Dim halfY = (cropWidth * Math.Sin(turned) + cropHeight * Math.Cos(turned)) / 2.0 / referenceHeight
            result.CropCornerLeft = centerX - halfX
            result.CropCornerTop = centerY - halfY
            result.CropCornerRight = centerX + halfX
            result.CropCornerBottom = centerY + halfY
            Return result
        End Function

        ''' <summary>Der Zuschnitt eines Presets fuer eine RAW, die im Editor steht, als Schritte HINTER
        ''' ihren vorhandenen Schritten <paramref name="existing"/>. Die Felder zaehlen auch hier im
        ''' ungedrehten Sensorbild (<see cref="OrientCrop"/>). Gedreht hat es die Kamera und dazu jede
        ''' Vierteldrehung und Spiegelung der vorhandenen Schritte: das Referenzprogramm schneidet
        ''' dasselbe Stueck aus, wie auch immer das Foto danach gedreht ist (gemessen). Steht das Bild
        ''' am Ende ungedreht da, bleibt es bei den Feldern, wie sie sind.
        '''
        ''' Der neue Zuschnitt zaehlt auf dem Bild nach diesen Schritten. Soll er einen vorhandenen
        ''' ersetzen, ist der vorher herausgenommen (<see cref="PlaceGeometry"/>).</summary>
        ''' <param name="flip">LibRaws flip der Datei.</param>
        ''' <param name="frame">Lage in der Bezugsflaeche, wie der Decode das Bild ausgibt.</param>
        ''' <param name="imageWidth">Masse des Bildes nach den vorhandenen Schritten.</param>
        Public Shared Function CropStepsForRaw(extras As ImportExtras, flip As Integer,
                                               frame As (Left As Double, Top As Double, Right As Double, Bottom As Double)?,
                                               existing As IEnumerable(Of GeometryOperation),
                                               imageWidth As Integer, imageHeight As Integer) As List(Of GeometryOperation)
            Dim turn = TurnOfSteps(existing)
            Dim total = ImageGeometryMapper.CombineTurns(If(flip >= 0 AndAlso flip <= 7, flip, 0), turn)
            Dim shown = frame
            If frame.HasValue AndAlso turn <> 0 Then
                Dim f = frame.Value
                If (turn And 1) <> 0 Then f = (1 - f.Right, f.Top, 1 - f.Left, f.Bottom)
                If (turn And 2) <> 0 Then f = (f.Left, 1 - f.Bottom, f.Right, 1 - f.Top)
                If (turn And 4) <> 0 Then f = (f.Top, f.Left, f.Bottom, f.Right)
                shown = f
            End If
            If total = 0 Then Return CropSteps(extras, shown, imageWidth, imageHeight)
            Dim referenceWidth = CDbl(imageWidth), referenceHeight = CDbl(imageHeight)
            If shown.HasValue Then
                referenceWidth /= shown.Value.Right - shown.Value.Left
                referenceHeight /= shown.Value.Bottom - shown.Value.Top
            End If
            Return CropSteps(OrientCrop(extras, total, referenceWidth, referenceHeight), shown, imageWidth, imageHeight)
        End Function

        ''' <summary>Die Vierteldrehungen und Spiegelungen aller Schritte zusammen, in der Zaehlung von
        ''' LibRaws flip (<see cref="OrientCrop"/>).</summary>
        Private Shared Function TurnOfSteps(steps As IEnumerable(Of GeometryOperation)) As Integer
            Dim total = 0
            If steps Is Nothing Then Return total
            For Each item In steps
                If Not IsStep(item, "transform") Then Continue For
                total = ImageGeometryMapper.CombineTurns(total, ImageGeometryMapper.TurnOf(item.Adjustments))
            Next
            Return total
        End Function

        ''' <summary>Liest die importierbaren Zusatzteile. Adobe speichert in XMP normalerweise
        ''' nur eine Profil-REFERENZ; die 3D-Daten bleiben im Camera-Raw-Installationsordner. Daher
        ''' wird der Name bewusst getrennt gemeldet und nicht als vermeintlich exakte LUT behandelt.</summary>
        Public Shared Function LoadImportExtras(xmpPath As String) As ImportExtras
            If String.IsNullOrWhiteSpace(xmpPath) OrElse Not File.Exists(xmpPath) Then Return Nothing
            Return LoadImportExtrasFromText(File.ReadAllText(xmpPath))
        End Function

        ''' <summary>Wie <see cref="LoadImportExtras"/>, aber aus dem Text eines XMP; Nothing ohne
        ''' Text.</summary>
        Friend Shared Function LoadImportExtrasFromText(text As String) As ImportExtras
            If String.IsNullOrWhiteSpace(text) Then Return Nothing
            Dim values = ParseXmpValues(StripNestedCrsBlocks(text))
            Dim result As New ImportExtras()
            Dim cropFlag = GetXmpString(values, "HasCrop")
            result.CropSwitchedOff = cropFlag.Length > 0 AndAlso Not IsXmpTrue(values, "HasCrop")
            Dim profile = ParseLookProfile(text)
            If profile IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(profile.Name) Then
                result.ProfileName = profile.Name
                result.HasEmbeddedProfileReference = True
            End If
            Dim d As Double
            If TryGetXmpDouble(values, "StraightenAngle", d) Then
                result.Geometry.StraightenDegrees = CSng(Clamp(d, -180, 180))
                result.HasTransform = True
            End If
            If TryGetXmpDouble(values, "PerspectiveHorizontal", d) Then result.Geometry.PerspectiveHorizontal = CSng(Clamp100(d)) : result.HasTransform = True
            If TryGetXmpDouble(values, "PerspectiveVertical", d) Then result.Geometry.PerspectiveVertical = CSng(Clamp100(d)) : result.HasTransform = True
            If TryGetXmpDouble(values, "PerspectiveAspect", d) Then result.Geometry.PerspectiveAspect = CSng(Clamp100(d)) : result.HasTransform = True
            ' PerspectiveScale steht im XMP als Prozent von 50 bis 150, neutral bei 100. Unsere Groesse
            ' ist bei 0 neutral und wirkt als Faktor 1 + Wert/200 (WarpMatrix): 150 Prozent sind also
            ' 100, 50 Prozent sind -100. Uebernommen wie gelesen hiess das neutrale 100 Faktor 1,5,
            ' und ein Preset mit Transformation holte das Bild ungewollt heran.
            If TryGetXmpDouble(values, "PerspectiveScale", d) Then result.Geometry.PerspectiveScale = CSng(Clamp100((d - 100.0) * 2.0)) : result.HasTransform = True
            Dim leftValue As Double, topValue As Double, rightValue As Double, bottomValue As Double
            Dim hasLeft = TryGetXmpDouble(values, "CropLeft", leftValue)
            Dim hasTop = TryGetXmpDouble(values, "CropTop", topValue)
            Dim hasRight = TryGetXmpDouble(values, "CropRight", rightValue)
            Dim hasBottom = TryGetXmpDouble(values, "CropBottom", bottomValue)
            If hasLeft OrElse hasTop OrElse hasRight OrElse hasBottom Then
                ' Lightroom speichert Kanten im Bereich 0..1, FerrumPix die wegzunehmenden
                ' Anteile in Prozent. Fehlende Kanten bleiben beim aktuellen Bild unverändert.
                If hasLeft Then result.Geometry.CropLeftPercent = CSng(Clamp(leftValue * 100, 0, 99))
                If hasTop Then result.Geometry.CropTopPercent = CSng(Clamp(topValue * 100, 0, 99))
                If hasRight Then result.Geometry.CropRightPercent = CSng(Clamp((1 - rightValue) * 100, 0, 99))
                If hasBottom Then result.Geometry.CropBottomPercent = CSng(Clamp((1 - bottomValue) * 100, 0, 99))
                result.HasCropLeft = hasLeft
                result.HasCropTop = hasTop
                result.HasCropRight = hasRight
                result.HasCropBottom = hasBottom
                result.HasCrop = True
                ' Ein Winkel am Zuschnitt macht aus den vier Werten etwas anderes als vier Raender
                ' (siehe ResolveRotatedCrop). Er zaehlt nur zusammen mit allen vier Werten: ein
                ' Winkel allein laesst das Bild im Referenzprogramm ungedreht.
                Dim angle As Double
                If hasLeft AndAlso hasTop AndAlso hasRight AndAlso hasBottom AndAlso
                   TryGetXmpDouble(values, "CropAngle", angle) AndAlso Math.Abs(angle) >= 0.005 Then
                    result.HasRotatedCrop = True
                    result.CropAngleDegrees = Clamp(angle, -45, 45)
                    result.CropCornerLeft = leftValue
                    result.CropCornerTop = topValue
                    result.CropCornerRight = rightValue
                    result.CropCornerBottom = bottomValue
                End If
            End If
            ' Die Adobe-Schalter sagen nur, DASS eine Korrektur aktiv war. Die konkreten
            ' Objektivdaten sind nicht portabel; FerrumPix verwendet dafür seine eigene Datenbank.
            result.HasLensCorrection = IsXmpTrue(values, "LensProfileEnable") OrElse
                                       Not String.IsNullOrWhiteSpace(GetXmpString(values, "LensProfileSetup"))
            ' ChromaticAberrationR und -B sind bei Adobe ZAHLEN (-100 bis 100 fuer den Rot/Cyan-
            ' und den Blau/Gelb-Saum), keine Schalter: auf "True" oder "1" geprueft erkennt man sie
            ' nur beim Zufallswert 1, jedes echte Preset ginge durch. RemoveChromaticAberration und
            ' AutoLateralCA sind dagegen wirklich Schalter.
            Dim caValue As Double
            result.HasChromaticAberration =
                (TryGetXmpDouble(values, "ChromaticAberrationB", caValue) AndAlso Math.Abs(caValue) > 0.0001) OrElse
                (TryGetXmpDouble(values, "ChromaticAberrationR", caValue) AndAlso Math.Abs(caValue) > 0.0001) OrElse
                IsXmpTrue(values, "RemoveChromaticAberration") OrElse
                IsXmpTrue(values, "AutoLateralCA")
            ' AUSDRUECKLICH AUS: ein Preset, das LensProfileEnable="0" traegt, rechnet beim
            ' Referenzprogramm ohne Profilkorrektur, auch wenn sie dort sonst an waere. Ebenso der
            ' Farbsaum, wenn AutoLateralCA="0" steht und nichts anderes ihn verlangt.
            Dim lensFlag = GetXmpString(values, "LensProfileEnable")
            result.LensCorrectionOff = Not String.IsNullOrWhiteSpace(lensFlag) AndAlso Not result.HasLensCorrection
            Dim caFlag = GetXmpString(values, "AutoLateralCA")
            result.ChromaticAberrationOff = Not String.IsNullOrWhiteSpace(caFlag) AndAlso Not result.HasChromaticAberration
            ' Der Laengsfehler: nur die violette Seite hat bei uns ein Gegenstueck (Farbsaum
            ' entfernen). DefringeGreenAmount bleibt ohne Wirkung, ebenso die Farbtonbereiche
            ' DefringePurpleHueLo/-Hi.
            Dim purpleAmount As Double
            If TryGetXmpDouble(values, "DefringePurpleAmount", purpleAmount) Then
                result.HasPurpleDefringe = purpleAmount > 0.0001
                result.PurpleDefringeOff = Not result.HasPurpleDefringe
            End If
            Return result
        End Function

        ''' <summary>Nothing, wenn die Datei fehlt oder keine crs:-Werte enthält.
        '''
        ''' Ohne <paramref name="baseLook"/> entsteht wie bisher ein vollständiger Look mit neutralen
        ''' Ausgangswerten - nötig für Sidecars und Stapelverarbeitung. Übergibt der Editor dagegen
        ''' sein aktuelles Rezept, überschreibt der Import ausschließlich die crs:-Schlüssel, die in
        ''' der XMP-Datei tatsächlich stehen. Genau so verhalten sich partielle Lightroom-Presets.
        '''
        ''' <paramref name="imagePath"/> ist das Bild, auf das der Look gehen soll, und wird für
        ''' GENAU EINEN Fall gebraucht: ein RAW-Preset mit absolutem crs:Temperature lässt sich nur
        ''' aufnahmespezifisch in unseren relativen Regler umrechnen, und die Aufnahmetemperatur
        ''' steht in der RAW-Datei. Leer lassen ist zulässig; dann bleibt es bei der bisherigen
        ''' Näherung über D65.</summary>
        Public Shared Function LoadLook(xmpPath As String, Optional baseLook As ImageAdjustments = Nothing,
                                        Optional imagePath As String = "") As ImageAdjustments
            If String.IsNullOrWhiteSpace(xmpPath) OrElse Not File.Exists(xmpPath) Then Return Nothing
            Return LoadLookFromText(File.ReadAllText(xmpPath), baseLook, imagePath)
        End Function

        ''' <summary>Wie <see cref="LoadLook"/>, aber aus dem Text eines XMP statt aus einer Datei.
        ''' Fuer Quellen, die dieselben crs:-Schluessel anders ablegen und vorher in diese Form
        ''' gebracht werden (ForeignCatalogService), damit es bei EINER Abbildung bleibt.</summary>
        Friend Shared Function LoadLookFromText(rawText As String, Optional baseLook As ImageAdjustments = Nothing,
                                                Optional imagePath As String = "") As ImageAdjustments
            If String.IsNullOrWhiteSpace(rawText) Then Return Nothing
            ' Das Profil MUSS aus dem ungekuerzten Text gelesen werden - gleich danach faellt sein Block
            ' weg, damit seine Attribute (crs:Name, crs:Amount, crs:Copyright ...) nicht in die flache
            ' Wertetabelle sickern und dort gleichnamige Regler des Kopf-Blocks ueberschreiben.
            Dim look = ParseLookProfile(rawText)
            Dim xmpText = StripNestedCrsBlocks(rawText)
            Dim values = ParseXmpValues(xmpText)
            If values.Count = 0 Then Return Nothing
            ' DIE PROZESSVERSION ENTSCHEIDET, WELCHE GRUNDREGLER GELTEN. Ein Satz vor 6.7 (aus einer
            ' alten Fassung des Referenzprogramms) wird in die 2012er Regler umgerechnet, einer ab 6.7 liest die alten
            ' Schluessel nicht mehr (siehe NormalizeProcessVersion). Danach gilt die Abbildung unten.
            Dim legacyProcess = NormalizeProcessVersion(values)
            Dim adj As ImageAdjustments = If(baseLook Is Nothing, New ImageAdjustments(), baseLook.Clone())
            ' Der Ausgangslook vor dem Preset, fuer die Fassung des Restores der Tonstufe (unten).
            Dim lookBefore = adj.Clone()
            Dim d As Double
            ' EIN PRESET KOMMT VOLLSTAENDIG AN (seit 2026-10-25). Bis dahin liess ein PV2012-Preset mit
            ' allen drei Kanalkurven und einer Masterkurve (der "Kanalkurven-Look")
            ' Tonregler, Masterkurve, Kalibrierung, Farbmischer, Schaerfe und Rauschminderung weg,
            ' weil die Kombination auf dem alten sRGB-Weg milchig bzw. gruen wurde. Das betraf rund ein
            ' Drittel aller Presets; heute rechnen Kurven im Raum und mit dem Spline der Referenz, und
            ' andere Entwickler, die gegen sie messen, uebernehmen alles.

            ''' Die *2012-Schlüssel stammen aus Prozessversion 2012 und sind bei allem
            ''' üblich, was danach entstand. Ältere Presets (PV2003/PV2010) schreiben dieselben Regler OHNE
            ''' Suffix und teils unter anderen Namen. Ohne Rückfall kommen sie vollständig leer an, ohne dass
            ''' irgendetwas darauf hindeutet - der Nutzer sieht ein Preset, das nichts tut. Deshalb je Regler
            ''' erst der moderne Schlüssel, dann der alte.
            If TryGetXmpDouble(values, "Exposure2012", d) Then
                ' Belichtung deckt den vollen Adobe-Bereich ±5 EV ab.
                adj.Exposure = ClampExposurePoints(d)
            ElseIf TryGetXmpDouble(values, "Exposure", d) Then
                ' Auch die alte Belichtung steht in Blendenstufen, gleiche Skalierung.
                adj.Exposure = ClampExposurePoints(d)
            End If
            ' Das alte crs:Brightness (-150..+150) hat in PV2012 keine Entsprechung mehr; es kommt der
            ' Helligkeit am nächsten und wird auf deren ±100 gestaucht. Erreicht wird das nur noch von
            ' einem Satz ohne Prozessversion, der alte und 2012er Schluessel mischt: einer mit Angabe
            ' ist vorher umgerechnet oder um die alten Schluessel bereinigt (NormalizeProcessVersion).
            If TryGetXmpDouble(values, "Brightness", d) Then adj.Brightness = Clamp100(d / 1.5)
            If TryGetXmpDouble(values, "Contrast2012", d) Then
                adj.Contrast = Clamp100(d)
            ElseIf TryGetXmpDouble(values, "Contrast", d) Then
                adj.Contrast = Clamp100(d)
            End If
            If TryGetXmpDouble(values, "Highlights2012", d) Then adj.Highlights = Clamp100(d)
            If TryGetXmpDouble(values, "Shadows2012", d) Then
                adj.ShadowsLevel = Clamp100(d)
            ElseIf TryGetXmpDouble(values, "FillLight", d) Then
                ' PV2003/2010 hellte Schatten über „Aufhelllicht" auf: 0..100, nur in eine Richtung.
                adj.ShadowsLevel = Clamp(d, 0, 100)
            End If
            If TryGetXmpDouble(values, "Whites2012", d) Then adj.Whites = Clamp100(d)
            If TryGetXmpDouble(values, "Blacks2012", d) Then adj.Blacks = Clamp100(d)
            If TryGetXmpDouble(values, "Clarity2012", d) Then adj.Clarity = Clamp100(d)
            If TryGetXmpDouble(values, "Texture", d) Then adj.[Structure] = Clamp100(d)
            If TryGetXmpDouble(values, "Dehaze", d) Then
                ' Die Fassung nach der einen Regel (ImageAdjustments.HazeModelAfter): ein Preset oder
                ' eine Beistelldatei, die Dunst neu hinzufuegt, bekommt die aktuelle; traegt der
                ' Ausgangslook schon Dunst, bleibt dessen Fassung. Ins crs: gehoert das Feld nicht,
                ' es steht nur in den eigenen Rezepten.
                Dim previousHaze = adj.Haze
                adj.Haze = Clamp100(-d)
                adj.HazeModel = ImageAdjustments.HazeModelAfter(previousHaze, adj.HazeModel, adj.Haze)
            End If
            If TryGetXmpDouble(values, "Vibrance", d) Then adj.Vibrance = Clamp100(d)
            If TryGetXmpDouble(values, "Saturation", d) Then adj.Saturation = Clamp100(d)
            ' Schaerfe und Rauschminderung gelten AUCH im Kanalkurven-Look: sie haben mit dem
            ' milchigen bzw. gruenen Ergebnis, gegen das er gebaut ist, nichts zu tun. Bis zum
            ' 2026-10-25 fielen sie dort mit weg, ein solches Preset kam ohne seine Schaerfe 25 und sein
            ' Farbrauschen 25 an.
            If TryGetXmpDouble(values, "Sharpness", d) Then adj.Sharpness = Clamp(d, 0, 150)   ' Adobe-Bereich 0..150
            ' Schärfen-Feinregler. crs:SharpenRadius ist 0.5..3.0 (Adobe-Standard 1.0 = neutral),
            ' unser Radius 0..100: (r-1)*50, unter 1.0 auf 0 geklemmt. crs:SharpenDetail ist 0..100.
            If TryGetXmpDouble(values, "SharpenRadius", d) Then adj.SharpenRadius = Clamp((d - 1.0) * 50.0, 0, 100)
            If TryGetXmpDouble(values, "SharpenDetail", d) Then adj.SharpenDetail = Clamp(d, 0, 100)
            ' crs:SharpenEdgeMasking ist 0..100 wie unser Regler. Stand in 15 von 25 untersuchten Presets
            ' mit Werten bis 85 und fiel bisher komplett weg: unser Import schärfte damit die ganze Fläche
            ' inklusive Himmel und Haut, wo Adobe nur die Kanten anfasst.
            If TryGetXmpDouble(values, "SharpenEdgeMasking", d) Then adj.SharpenMasking = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "LuminanceSmoothing", d) Then adj.NoiseReduction = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "LuminanceNoiseReductionDetail", d) Then adj.NoiseReductionDetail = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "ColorNoiseReduction", d) Then
                ' Die Fassung nach der einen Regel (ImageAdjustments.ColorNoiseModelAfter), wie beim
                ' Dunst: neu hinzugefuegte Farbrauschminderung bekommt die aktuelle, ein Rezept mit
                ' Farbrauschminderung behaelt seine.
                Dim previousColorNoise = adj.ColorNoiseReduction
                adj.ColorNoiseReduction = Clamp(d, 0, 100)
                adj.ColorNoiseModel = ImageAdjustments.ColorNoiseModelAfter(previousColorNoise, adj.ColorNoiseModel, adj.ColorNoiseReduction)
            End If
            If TryGetXmpDouble(values, "GrainAmount", d) Then
                ' Die Fassung nach der einen Regel (ImageAdjustments.GrainModelAfter), wie beim Dunst:
                ' neu hinzugefuegtes Korn bekommt die aktuelle, ein Look mit Korn behaelt seine.
                Dim previousGrain = adj.Grain
                adj.Grain = Clamp(d, 0, 100)
                adj.GrainModel = ImageAdjustments.GrainModelAfter(previousGrain, adj.GrainModel, adj.Grain)
            End If
            ' crs:GrainSize/GrainFrequency sind 0..100 wie unsere Regler; in der Koernung
            ' sind beide Regler auf diese Werte geeicht (ImageProcessor.GrainFilmPlanFor).
            If TryGetXmpDouble(values, "GrainSize", d) Then adj.GrainSize = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "GrainFrequency", d) Then adj.GrainFrequency = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "PostCropVignetteAmount", d) Then
                adj.Vignette = Clamp(-d, -150, 150)
                ' Mittelpunkt und weiche Kante sind semantisch deckungsgleich mit VignetteTransition/
                ' VignetteFeather (beide 0-100, hoeher = weiter aussen bzw. weicher) - aber nur bei
                ' AKTIVER Vignette uebernehmen, sonst ueberschrieben Preset-Defaults die App-Defaults.
                ' PostCropVignetteRoundness (-100..100) uebernehmen wir jetzt ebenfalls: Adobe steuert
                ' damit die Kreisform, wir die Achsen-Verzerrung des Ovals. Die Skalen sind gleich, die
                ' Wirkung ist eine ANNAEHERUNG - eine runde/eckige Adobe-Vignette wird so als weiter/enger
                ' gestrecktes Oval nachgebildet, statt ganz zu fehlen.
                If d <> 0 Then
                    Dim v As Double
                    If TryGetXmpDouble(values, "PostCropVignetteMidpoint", v) Then adj.VignetteTransition = Clamp(v, 0, 100)
                    If TryGetXmpDouble(values, "PostCropVignetteFeather", v) Then adj.VignetteFeather = Clamp(v, 0, 100)
                    If TryGetXmpDouble(values, "PostCropVignetteRoundness", v) Then adj.VignetteRoundness = Clamp100(v)
                End If
            End If
            ' crs:PostCropVignetteStyle: 1 = Lichterprioritaet, 2 = Farbprioritaet, 3 = Farbueberlagerung.
            ' Die Referenz rendert Stil 0 und einen FEHLENDEN Stil wie 1: gemessen am 2026-11-22 ueber
            ' ihren Konverter an zehn Bildern mit Menge -50, ohne Stil, mit Stil 0 und mit Stil 1
            ' bitgleich, Stil 2 und 3 deutlich verschieden. Unser Standard im Rezept (ColorPriority)
            ' bleibt trotzdem, damit alte Projekte ohne Feld gleich rechnen; hier geht es nur um das
            ' Lesen eines fremden Satzes.
            ' Ein ausdruecklich genannter Stil gilt immer, auch ohne Menge. Ein fehlender Stil schaltet
            ' nur bei Menge ungleich 0, sonst bliebe der Stil des Ausgangsrezepts bei einem Teilsatz
            ' ohne Vignette nicht stehen. Ein unbekannter Wert (4 und mehr, negativ) faellt wie bisher
            ' auf Farbprioritaet; ein nicht lesbarer Wert (NaN, unendlich) laesst den Stil unberuehrt.
            Dim styleVal As Double
            If TryGetXmpDouble(values, "PostCropVignetteStyle", styleVal) Then
                ' Ohne CInt: ein endlicher, aber riesiger Wert liefe dort ueber.
                Select Case Math.Round(styleVal)
                    Case 0.0, 1.0 : adj.VignetteStyle = VignetteStyle.HighlightPriority
                    Case 3.0 : adj.VignetteStyle = VignetteStyle.PaintOverlay
                    Case Else : adj.VignetteStyle = VignetteStyle.ColorPriority
                End Select
            ElseIf Not values.ContainsKey("PostCropVignetteStyle") AndAlso
                   TryGetXmpDouble(values, "PostCropVignetteAmount", d) AndAlso d <> 0 Then
                adj.VignetteStyle = VignetteStyle.HighlightPriority
            End If

            ''' Schwarzweiß. PV2012 schreibt crs:Treatment="Black &amp; White", ältere Fassungen
            ''' crs:ConvertToGrayscale="True" - beide Formen kommen in freier Wildbahn vor. Ohne das kam
            ''' ein S/W-Preset in voller Farbe an, und zwar wortlos: alle anderen Regler stimmten, nur die
            ''' Umwandlung fehlte. Der Filtername ist zugleich der Schaltschlüssel in BuildFilterPresetMatrix.
            ''' DRITTE Quelle: das PROFIL (crs:Look). Presets neuerer Erzeuger setzen keinen der
            ''' beiden Schlüssel, sondern verweisen nur auf ein monochromes Kameraprofil ("Adobe
            ''' Monochrome", Gruppe "B&W") - gemessen an einer echten Sammlung betraf das 3 von 25
            ''' Presets, und alle drei kamen BUNT an. Dieselbe Falle wie oben, nur eine Ebene höher.
            Dim monoFromKeys = IsXmpTrue(values, "ConvertToGrayscale") OrElse
                               GetXmpString(values, "Treatment").StartsWith("Black", StringComparison.OrdinalIgnoreCase)
            Dim monoFromLook = look IsNot Nothing AndAlso look.IsMonochrome()
            If monoFromKeys OrElse monoFromLook Then
                adj.FilterPreset = "S/W"
                adj.FilterStrength = ImageAdjustments.DefaultFilterStrength("S/W")
                ' Kommt das Schwarzweiß NUR aus dem Profil, trägt dessen crs:Amount die Stärke: damit
                ' wird ein Profil gegen die Farbwiedergabe geblendet (1.0 = voll). Ein B/W-Profil bei 0,67
                ' ergibt dort ein teilentsättigtes Bild - genau das macht unsere FilterStrength auch.
                ' Bei crs:SupportsAmount="false" ist der Regler beim Erzeuger gesperrt, dann gilt voll.
                ' Steht crs:Treatment/ConvertToGrayscale in der Datei, ist die Umwandlung ausdrücklich
                ' gewollt und bleibt voll - eine halbe Umwandlung ergäbe nur ein blasses Bild.
                If Not monoFromKeys AndAlso look.HasAmount AndAlso look.SupportsAmount Then
                    adj.FilterStrength = Clamp(look.Amount * 100.0, 0, 100)
                End If
            End If

            ''' WEISSABGLEICH. crs:IncrementalTemperature/-Tint ist die relative ±100-Verschiebung, die
            ''' unserem Temperatur-/Tönungsregler direkt entspricht (Erzeuger schreiben sie für Nicht-RAW-
            ''' Dateien, portable Presets liegen praktisch immer in dieser Form vor) - sie hat deshalb
            ''' IMMER Vorrang. crs:Temperature dagegen ist ein ABSOLUTER Kelvin-Wert (z.B. 5500), wie ihn
            ''' RAW-Presets schreiben. Es gibt keine aufnahmeunabhängig korrekte Umrechnung in unseren
            ''' relativen Regler; gebraucht wird die Temperatur der AUFNAHME als Bezug. Sie kommt aus
            ''' der XMP-Datei (crs:AsShotTemperature), sonst aus der RAW-Datei selbst, sonst gilt D65
            ''' als Annahme (siehe unten und KelvinToRelativeTemperature). Übernommen wird
            ''' crs:Temperature nur als RÜCKFALL, wenn kein Incremental vorliegt. crs:Tint ohne
            ''' Präfix wird weiterhin als relative Tönung akzeptiert.
            ' KAMERAKALIBRIERUNG. Steckte in 3 von 5 untersuchten Presets und war der groesste
            ' verbliebene Import-Ausfall: sie dreht und saettigt die Primaerfarben und macht damit
            ' einen guten Teil des charakteristischen Farbstichs aus. Ohne sie kam ein Preset
            ' strukturell unvollstaendig an, ohne dass etwas darauf hindeutete.
            ' Achtung bei den Namen: crs:RedHue ist die KALIBRIERUNG, crs:HueAdjustmentRed dagegen
            ' das HSL-Farbband - zwei verschiedene Regler mit aehnlichem Namen.
            If TryGetXmpDouble(values, "RedHue", d) Then adj.CalibrationRedHue = Clamp100(d)
            If TryGetXmpDouble(values, "RedSaturation", d) Then adj.CalibrationRedSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "GreenHue", d) Then adj.CalibrationGreenHue = Clamp100(d)
            If TryGetXmpDouble(values, "GreenSaturation", d) Then adj.CalibrationGreenSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "BlueHue", d) Then adj.CalibrationBlueHue = Clamp100(d)
            If TryGetXmpDouble(values, "BlueSaturation", d) Then adj.CalibrationBlueSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "ShadowTint", d) Then adj.CalibrationShadowTint = Clamp100(d)

            ' TORWÄCHTER crs:WhiteBalance. "As Shot" heißt: den Weißabgleich der AUFNAHME
            ' behalten, das Preset fasst ihn nicht an. Ein Preset in diesem Modus schleppt trotzdem oft
            ' crs:Temperature/crs:Tint mit (der Erzeuger schreibt den zuletzt gesehenen Stand einfach mit),
            ' und die Werte gehören dann zu einem fremden Foto. Ohne diesen Wächter zog ein solches
            ' Preset den Weißabgleich des eigenen Bildes auf die Aufnahmebedingungen eines anderen.
            ' NUR bei "As Shot" gesperrt: "Custom", "Auto" und die Vorgaben ("Daylight", "Cloudy" …)
            ' meinen ausdrücklich eine Änderung.
            Dim whiteBalanceMode = GetXmpString(values, "WhiteBalance")
            Dim keepsCaptureWhiteBalance = whiteBalanceMode.Replace(" ", "").Equals("AsShot", StringComparison.OrdinalIgnoreCase)

            ' DER AUFNAHME-WEISSPUNKT DES ZIELBILDES. Er entscheidet, in welcher Form der
            ' Weißabgleich ankommt: mit ihm als absolute Kelvin-Zahl, ohne ihn als relativer
            ' Regler wie bisher. Einmal gelesen, kostet unter einer Millisekunde.
            '
            ' Ein Rezept, das AUSDRÜCKLICH das alte Modell trägt (Modell 1), wird nicht
            ' umgestellt: sein Reglerwert bedeutet nur dort das, was beim Speichern zu sehen war.
            Dim capture = CaptureWhiteBalanceService.ForRawFile(imagePath, adj.ChdkDevelopmentVersion)
            Dim absoluteWhiteBalance = capture IsNot Nothing AndAlso adj.WhiteBalanceModel <> 1
            If absoluteWhiteBalance Then
                ' Ein Rezept mit Modell 2 erst auf die heutige Rechnung umschreiben, damit
                ' stehenbleibende Werte (etwa bei „wie Aufnahme") ihren Weißpunkt behalten.
                ImageProcessor.UpgradeWhiteBalanceModel(adj)
                adj.WhiteBalanceAnchorX = capture.X
                adj.WhiteBalanceAnchorY = capture.Y
                adj.WhiteBalanceCamera = capture.Camera
                adj.WhiteBalanceBakedGains = capture.BakedGains
                adj.WhiteBalanceModel = ImageProcessor.CurrentWhiteBalanceModel
            End If

            If Not keepsCaptureWhiteBalance AndAlso absoluteWhiteBalance Then
                ' ABSOLUT NACH ABSOLUT, ohne Näherung: crs:Temperature ist eine Kelvin-Zahl, und
                ' unser Regler ist jetzt eine Kelvin-Zahl. Damit entfällt die mired-Umrechnung
                ' samt ihrem Anschlag - eine Aufnahme bei 3000 K und ein Preset auf 6500 K sind
                ' kein Sonderfall mehr, sondern einfach 6500.
                Dim kelvin As Double
                Dim tintPoints As Double
                Dim hasKelvin = False
                Dim relativeKelvin = False
                ' Kelvin-Zahl und Tönung der AUFNAHME, aus derselben Umkehrung wie im Editor: nur
                ' so ergeben sie zusammen wieder genau den Anker.
                Dim anchorPoint = New WhitePoint(capture.X, capture.Y)
                Dim anchorKelvin = WhiteBalanceAdaptation.KelvinOf(anchorPoint)
                Dim anchorTint = WhiteBalanceAdaptation.TintPointsOf(anchorPoint, anchorKelvin)
                If TryGetXmpDouble(values, "Temperature", kelvin) AndAlso kelvin >= 1000 Then
                    hasKelvin = True
                ElseIf TryGetXmpDouble(values, "IncrementalTemperature", d) Then
                    ' Ein relatives Preset auf eine RAW-Datei: der Versatz wird über die
                    ' Aufnahmetemperatur in eine absolute Zahl gelegt, damit im Rezept nur EINE
                    ' Form steht. ACHTUNG, offener Punkt: Adobes Incremental-Skala ist nicht als
                    ' mired dokumentiert und gegen nichts geeicht - hier steht sie 1:1 als mired,
                    ' wie im alten Weg auch. Eine Eichung gegen Referenzdateien fehlt.
                    Dim mired = 1000000.0 / anchorKelvin - Clamp100(d)
                    If mired > 1.0 Then
                        kelvin = 1000000.0 / mired
                        hasKelvin = True
                        relativeKelvin = True
                    End If
                End If

                If hasKelvin Then
                    adj.WhiteBalanceKelvin = Math.Max(WhiteBalanceAdaptation.MinKelvin,
                                                      Math.Min(WhiteBalanceAdaptation.MaxKelvin, kelvin))
                    ' EINE KELVIN-ZAHL TRÄGT IHRE TÖNUNG ABSOLUT. Kam die Zahl aus einem relativen
                    ' Versatz, gilt das auch für die Tönung: sie setzt auf die der Aufnahme auf.
                    ' Vorher stand hier der Versatz selbst als absolute Tönung, und ohne
                    ' Tönungsangabe die 0 - beides zog das Bild quer zur Kurve von der Aufnahme weg.
                    If relativeKelvin Then
                        Dim incrementalTint As Double
                        If Not TryGetXmpDouble(values, "IncrementalTint", incrementalTint) Then incrementalTint = 0.0
                        adj.WhiteBalanceKelvinTint = Clamp(anchorTint + incrementalTint, -150, 150)
                    ElseIf TryGetXmpDouble(values, "Tint", tintPoints) OrElse
                           TryGetXmpDouble(values, "IncrementalTint", tintPoints) Then
                        adj.WhiteBalanceKelvinTint = Clamp(tintPoints, -150, 150)
                    End If
                ElseIf TryGetXmpDouble(values, "IncrementalTint", tintPoints) OrElse
                       TryGetXmpDouble(values, "Tint", tintPoints) Then
                    ' Nur eine Tönung ohne Kelvin-Zahl: sie bleibt ein Versatz zur Aufnahme
                    ' (ImageProcessor.ClaimedWhitePointOf, Zweig „nur die Tönung"), wie bisher.
                    adj.WhiteBalanceKelvinTint = Clamp(tintPoints, -150, 150)
                End If
            ElseIf Not keepsCaptureWhiteBalance Then
                If TryGetXmpDouble(values, "IncrementalTemperature", d) Then
                    adj.Temperature = Clamp100(d)
                ElseIf TryGetXmpDouble(values, "Temperature", d) AndAlso d >= 1000 Then
                    ' Absolutes Kelvin (Adobe-Bereich 2000..50000). Der >=1000-Wächter trennt es sicher von
                    ' einem versehentlich relativen Wert; crs:Temperature ist bei Adobe immer Kelvin.
                    ' DIESER ZWEIG IST DER WEG OHNE AUFNAHME-WEISSPUNKT: eine JPEG- oder
                    ' Photoshop-Datei, oder ein Rezept, das ausdrücklich beim alten Modell bleibt.
                    ' Referenz ist dann crs:AsShotTemperature aus der XMP-Datei, wenn sie eine
                    ' trägt, sonst D65 als Annahme - gut für Tageslicht, bei Kunstlicht und Nacht
                    ' bewusst nur annähernd. Der >=1000-Wächter hält kaputte Werte als Referenz
                    ' heraus. (Trägt die Zieldatei einen Aufnahme-Weißpunkt, läuft der Import
                    ' oben ohne jede Näherung.)
                    Dim asShotKelvin As Double
                    If Not (TryGetXmpDouble(values, "AsShotTemperature", asShotKelvin) AndAlso asShotKelvin >= 1000) Then
                        asShotKelvin = If(capture Is Nothing, 0.0, capture.Kelvin)
                    End If
                    If asShotKelvin >= 1000 Then
                        adj.Temperature = KelvinToRelativeTemperature(d, asShotKelvin)
                    Else
                        adj.Temperature = KelvinToRelativeTemperature(d)
                    End If
                End If
                If TryGetXmpDouble(values, "IncrementalTint", d) Then
                    ' Tint deckt den vollen Adobe-Bereich ab: absolutes crs:Tint reicht bis ±150.
                    adj.Tint = Clamp(d, -150, 150)
                ElseIf TryGetXmpDouble(values, "Tint", d) Then
                    adj.Tint = Clamp(d, -150, 150)
                End If
            End If

            ' HUE-Skalierung: HueAdjustment* ±100 verschiebt den Farbton beim Referenzprogramm nur
            ' etwa bis zum NACHBARBAND. Unser Mischer wendet den Bandwert dagegen direkt als Drehung
            ' in Grad an (±100 sind ±100 Grad im HSV von linearem ProPhoto); 1:1 uebernommen drehte
            ' ein importiertes Preset Farbtoene rund dreimal so weit wie im Original. Die Faktoren
            ' je Band sind gegen den DNG-Konverter an 79 Aufnahmen gemessen (Stellungen ±60, Median
            ' der Lab-Drehung je Farbtonfeld): Gruen, Aqua, Blau und Lila liegen im ProPhoto-Kreis
            ' weiter auseinander als im sRGB-Kreis und brauchen deshalb mehr als 0,3. Aqua bleibt
            ' der schwaechste Regler: das Band des Referenzprogramms reicht fuer den Farbton weiter
            ' ins Himmelsblau als unseres, das ist Bandform, nicht Staerke (mit 0,85 drehte der
            ' Kern schon zu weit, der Himmel noch zu wenig). Nur die Hue-Werte skalieren;
            ' Saettigung und Luminanz sind Prozent-Faktoren mit vergleichbarer Semantik. Kein
            ' Rueckweg betroffen: HueAdjustment* wird nirgends exportiert (nur gelesen).
            Dim scales = HueImportScales
            If TryGetXmpDouble(values, "HueAdjustmentRed", d) Then adj.RedHue = Clamp100(d * scales(0))
            If TryGetXmpDouble(values, "SaturationAdjustmentRed", d) Then adj.RedSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentRed", d) Then adj.RedLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentOrange", d) Then adj.OrangeHue = Clamp100(d * scales(1))
            If TryGetXmpDouble(values, "SaturationAdjustmentOrange", d) Then adj.OrangeSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentOrange", d) Then adj.OrangeLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentYellow", d) Then adj.YellowHue = Clamp100(d * scales(2))
            If TryGetXmpDouble(values, "SaturationAdjustmentYellow", d) Then adj.YellowSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentYellow", d) Then adj.YellowLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentGreen", d) Then adj.GreenHue = Clamp100(d * scales(3))
            If TryGetXmpDouble(values, "SaturationAdjustmentGreen", d) Then adj.GreenSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentGreen", d) Then adj.GreenLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentAqua", d) Then adj.AquaHue = Clamp100(d * scales(4))
            If TryGetXmpDouble(values, "SaturationAdjustmentAqua", d) Then adj.AquaSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentAqua", d) Then adj.AquaLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentBlue", d) Then adj.BlueHue = Clamp100(d * scales(5))
            If TryGetXmpDouble(values, "SaturationAdjustmentBlue", d) Then adj.BlueSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentBlue", d) Then adj.BlueLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentPurple", d) Then adj.PurpleHue = Clamp100(d * scales(6))
            If TryGetXmpDouble(values, "SaturationAdjustmentPurple", d) Then adj.PurpleSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentPurple", d) Then adj.PurpleLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "HueAdjustmentMagenta", d) Then adj.MagentaHue = Clamp100(d * scales(7))
            If TryGetXmpDouble(values, "SaturationAdjustmentMagenta", d) Then adj.MagentaSaturation = Clamp100(d)
            If TryGetXmpDouble(values, "LuminanceAdjustmentMagenta", d) Then adj.MagentaLuminance = Clamp100(d)

            ' PUNKTFARBE (crs:PointColors, je Farbfeld 19 Zahlen, dazu crs:ColorVariance). Steht das
            ' Element da, gilt es, auch wenn es nur die leere Auswahl trägt: ein Preset mit der
            ' Gruppe Farbe räumt so die Farbfelder ab. Fehlt es, bleiben die vorhandenen stehen.
            Dim pointColorItems = ParseXmpSeqItems(xmpText, "PointColors")
            If pointColorItems IsNot Nothing Then
                adj.PointColors = PointColorSwatch.FormatList(
                    PointColorSwatch.FromCrs(pointColorItems, ParseXmpSeqItems(xmpText, "ColorVariance")))
            End If

            ''' SCHWARZWEISS-MISCHER (crs:GrayMixer*). Im S/W-Modus ersetzt das Schema das ganze HSL-Panel
            ''' durch diese acht Regler - sie bestimmen, wie hell jeder Farbbereich im Grau landet, und
            ''' sind damit der eigentliche Charakter eines S/W-Presets (gemessen an einer echten Sammlung:
            ''' ein S/W-Preset zieht Aqua +32, Blau +39, Purpur +27, Magenta +26 hoch). Ohne sie kam JEDES
            ''' S/W-Preset als dieselbe flache Entsättigung an.
            ''' Abgebildet auf die vorhandenen HSL-LUMINANZ-Bänder - es sind dieselben acht Farbbereiche,
            ''' und die HSL-Stufe läuft in der Punktoperationskette VOR der S/W-Matrix (siehe
            ''' ImageProcessorPointOps: HSL-Bänder, dann Preset-Farbmatrix). Die Gewichtung greift also
            ''' noch am farbigen Pixel, genau wie bei Adobe.
            ''' ÜBERSCHREIBT LuminanceAdjustment* bewusst: im S/W-Modus wertet das Schema die Farb-HSL-
            ''' Regler nicht mehr aus, ein aus dem Farbteil geerbter Wert wäre ein Rest, kein Look.
            ''' Nur im S/W-Modus - sonst würde ein Farbpreset, das die Werte für einen möglichen
            ''' S/W-Wechsel bloß mitschleppt, seine Farbluminanzen verlieren.
            If String.Equals(adj.FilterPreset, "S/W", StringComparison.Ordinal) Then
                If TryGetXmpDouble(values, "GrayMixerRed", d) Then adj.RedLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerOrange", d) Then adj.OrangeLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerYellow", d) Then adj.YellowLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerGreen", d) Then adj.GreenLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerAqua", d) Then adj.AquaLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerBlue", d) Then adj.BlueLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerPurple", d) Then adj.PurpleLuminance = Clamp100(d)
                If TryGetXmpDouble(values, "GrayMixerMagenta", d) Then adj.MagentaLuminance = Clamp100(d)
            End If

            ''' crs:SplitToning*Hue ist bereits 0..360, *Saturation 0..100 - beides deckungsgleich mit den
            ''' Split-Toning-Reglern dieser App, keine Skalierung nötig. Balance ist bei beiden -100..100.
            If TryGetXmpDouble(values, "SplitToningShadowHue", d) Then adj.ColorGradeShadowHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "SplitToningShadowSaturation", d) Then adj.ColorGradeShadowSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "SplitToningHighlightHue", d) Then adj.ColorGradeHighlightHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "SplitToningHighlightSaturation", d) Then adj.ColorGradeHighlightSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "SplitToningBalance", d) Then adj.ColorGradeBalance = Clamp100(d)

            ''' FARBGRADIERUNG (crs:ColorGrade*, ab den neueren Prozessversionen). Sie hat das Split-Toning oben
            ''' abgelöst: Presets aus dieser Zeit schreiben NUR noch diese Schlüssel, und weil wir bis
            ''' allein die alten lasen, kam ihre Farbstimmung überhaupt nicht an - wortlos,
            ''' denn alle übrigen Regler stimmten. Sie stehen bewusst NACH den alten Schlüsseln: liegen
            ''' beide in derselben Datei (zur Rückwärtskompatibilität steht oft beides in der Datei),
            ''' gewinnt die neuere Angabe. Die Skalen sind deckungsgleich, keine Umrechnung nötig.
            If TryGetXmpDouble(values, "ColorGradeShadowHue", d) Then adj.ColorGradeShadowHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "ColorGradeShadowSat", d) Then adj.ColorGradeShadowSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "ColorGradeShadowLum", d) Then adj.ColorGradeShadowLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "ColorGradeMidtoneHue", d) Then adj.ColorGradeMidtoneHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "ColorGradeMidtoneSat", d) Then adj.ColorGradeMidtoneSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "ColorGradeMidtoneLum", d) Then adj.ColorGradeMidtoneLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "ColorGradeHighlightHue", d) Then adj.ColorGradeHighlightHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "ColorGradeHighlightSat", d) Then adj.ColorGradeHighlightSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "ColorGradeHighlightLum", d) Then adj.ColorGradeHighlightLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "ColorGradeGlobalHue", d) Then adj.ColorGradeGlobalHue = Clamp(d, 0, 360)
            If TryGetXmpDouble(values, "ColorGradeGlobalSat", d) Then adj.ColorGradeGlobalSaturation = Clamp(d, 0, 100)
            If TryGetXmpDouble(values, "ColorGradeGlobalLum", d) Then adj.ColorGradeGlobalLuminance = Clamp100(d)
            If TryGetXmpDouble(values, "ColorGradeBlending", d) Then
                adj.ColorGradeBlending = Clamp(d, 0, 100)
            ElseIf adj.ColorGradeShadowSaturation <> 0 OrElse adj.ColorGradeHighlightSaturation <> 0 OrElse
                   adj.ColorGradeMidtoneSaturation <> 0 OrElse adj.ColorGradeGlobalSaturation <> 0 OrElse
                   adj.ColorGradeShadowLuminance <> 0 OrElse adj.ColorGradeMidtoneLuminance <> 0 OrElse
                   adj.ColorGradeHighlightLuminance <> 0 OrElse adj.ColorGradeGlobalLuminance <> 0 Then
                ' Ohne Angabe rechnet das Original mit Ueberblendung 100, nicht mit der Vorgabe 50 neuer
                ' Bearbeitungen (gemessen: ohne Schluessel bitgleich mit 100). Die Ueberblendung wirkt
                ' gemessen, das wird so uebernommen.
                adj.ColorGradeBlending = 100
            End If

            ''' Tonwertkurven liegen als verschachtelte rdf:Seq/rdf:li-Listen vor, nicht als einfache
            ''' Attribute - der Attribut-Regex oben kann sie nicht erfassen, daher eine eigene, gezielte
            ''' Extraktion je Kurven-Element.
            ''' Neben der Punktkurve führt das Schema eine zweite, PARAMETRISCHE Kurve: vier Zonenregler
            ''' (Schatten/Dunkel/Licht/Lichter), deren Zonengrenzen selbst wieder Parameter sind. Beide
            ''' wirken übereinander. Wird sie ignoriert, fehlt Presets, die ihren Tonwert-Look darüber
            ''' aufbauen, genau dieser Teil. Sie wird deshalb in die Punktkurve eingerechnet - eine
            ''' Annäherung an Adobes Kurvenform, kein exakter Nachbau.
            ' Punktkurve: bevorzugt PV2012; fehlt sie (alte PV2003/2010-Presets), auf die Alt-Kurve
            ' <crs:ToneCurve> zurückfallen (gleiches rdf:Seq-Format). Beide durchlaufen dieselbe Faltung.
            ' VOR 6.7 UMGEKEHRT: das Referenzprogramm legt neben die alte Kurve eine gerade 2012er und zeigt
            ' die alte (an Katalogen belegt). Die Kanalkurven kommen aus derselben Familie.
            Dim curveFamily = If(legacyProcess, "ToneCurve", "ToneCurvePV2012")
            ' AB 2012 GEHT ExtendedToneCurvePV2012 VOR, je Schluessel (ExtendedCurvePoints): steht
            ' sie da und ist lesbar, rendert die Referenz sie statt der gewoehnlichen Kurve.
            Dim extendedMain = If(legacyProcess, Nothing, ExtendedCurvePoints(xmpText, ""))
            Dim mainCurvePoints = If(extendedMain, ParseXmpCurvePoints(xmpText, curveFamily))
            If mainCurvePoints Is Nothing Then mainCurvePoints = ParseXmpCurvePoints(xmpText, If(legacyProcess, "ToneCurvePV2012", "ToneCurve"))
            Dim combinedCurve = ApplyParametricCurve(values, mainCurvePoints)
            If combinedCurve IsNot Nothing Then adj.CurveRgbPoints = combinedCurve
            ' KANALKURVEN NUR MIT GESAMTKURVE: die Referenz wendet ToneCurvePV2012Red/Green/Blue nur an,
            ' wenn auch ToneCurvePV2012 im Preset steht, und sei es die Gerade; ohne sie blieb ihr Bild
            ' bitgleich (gemessen 2026-10-24 an einem Preset nur mit den drei Kanalkurven).
            If extendedMain IsNot Nothing OrElse ParseXmpCurvePoints(xmpText, curveFamily) IsNot Nothing Then
                Dim channel = Function(suffix As String) As String
                                  Dim extended = If(legacyProcess, Nothing, ExtendedCurvePoints(xmpText, suffix))
                                  Return If(extended, ParseXmpCurvePoints(xmpText, curveFamily & suffix))
                              End Function
                Dim redCurve = channel("Red")
                If redCurve IsNot Nothing Then adj.CurveRedPoints = redCurve
                Dim greenCurve = channel("Green")
                If greenCurve IsNot Nothing Then adj.CurveGreenPoints = greenCurve
                Dim blueCurve = channel("Blue")
                If blueCurve IsNot Nothing Then adj.CurveBluePoints = blueCurve
            End If

            ' DER EIGENE NAMENSRAUM (XmpPresetWriter): die Regler ohne crs:-Gegenstueck unter ihrem
            ' Feldnamen. Er gilt zuletzt und damit vor jeder Folgeregel oben (Fassung des Dunstes und
            ' des Korns, Ueberblendung ohne Angabe). In einer fremden Datei steht er nicht.
            ApplyPresetNamespace(xmpText, adj)
            ' Die Tonfassung (ImageAdjustments.ToneRuleVersion) NACH dem eigenen Namensraum: ein
            ' Preset oder eine Beistelldatei ist eine neue Einstellung und rechnet in der aktuellen,
            ' gespeichert nur, wo sie wirkt. Ein mitgeschriebenes fpx:ToneRuleVersion zaehlt nicht;
            ' es steht dort meist als 0, weil die Fassung im Quellrezept nicht wirkte, und machte
            ' sonst auf einem Bild mit Belichtung aus einem neuen Preset die alte Rechnung. Beruehrt
            ' das Preset weder Belichtung noch Lichter, bleibt die Fassung des Ausgangslooks.
            Dim toneValue As Double
            If TryGetXmpDouble(values, "Exposure2012", toneValue) OrElse TryGetXmpDouble(values, "Exposure", toneValue) OrElse
               TryGetXmpDouble(values, "Highlights2012", toneValue) OrElse Not adj.ToneRuleMatters() Then
                adj.ToneRuleVersion = If(adj.ToneRuleMatters(), ImageAdjustments.CurrentToneRuleVersion, 0)
            End If
            ' Ebenso die Fassung des Kontrasts (ImageAdjustments.ContrastPivotVersion): ein Kontrast aus
            ' dem Preset ist neu und dreht um den Punkt des Bildes; ein mitgeschriebenes
            ' fpx:ContrastPivotVersion zaehlt nicht. Beruehrt das Preset den Kontrast nicht, bleibt
            ' die Fassung des Ausgangslooks.
            Dim contrastValue As Double
            If TryGetXmpDouble(values, "Contrast2012", contrastValue) OrElse TryGetXmpDouble(values, "Contrast", contrastValue) OrElse
               Not adj.ContrastPivotMatters() Then
                adj.ContrastPivotVersion = If(adj.ContrastPivotMatters(), ImageAdjustments.CurrentContrastPivotVersion, 0)
            End If
            ' Ebenso die Fassung der Lichter nach den Nachbarn (ImageAdjustments.HighlightsShapeVersion):
            ' Lichter aus dem Preset sind neu; ein mitgeschriebenes fpx:HighlightsShapeVersion zaehlt
            ' nicht. Beruehrt das Preset die Lichter nicht, bleibt die Fassung des Ausgangslooks.
            Dim highlightsValue As Double
            If TryGetXmpDouble(values, "Highlights2012", highlightsValue) OrElse Not adj.HighlightsShapeMatters() Then
                adj.HighlightsShapeVersion = If(adj.HighlightsShapeMatters(), ImageAdjustments.CurrentHighlightsShapeVersion, 0)
            End If
            ' Ebenso die Fassung der Buntheit abgesenkter Lichter (ImageAdjustments.HighlightsChromaVersion).
            If TryGetXmpDouble(values, "Highlights2012", highlightsValue) OrElse Not adj.HighlightsChromaMatters() Then
                adj.HighlightsChromaVersion = If(adj.HighlightsChromaMatters(), ImageAdjustments.CurrentHighlightsChromaVersion, 0)
            End If
            ' Ebenso die Fassung der gehobenen Tiefen (ImageAdjustments.ShadowsGainVersion).
            Dim shadowsValue As Double
            If TryGetXmpDouble(values, "Shadows2012", shadowsValue) OrElse Not adj.ShadowsGainMatters() Then
                adj.ShadowsGainVersion = If(adj.ShadowsGainMatters(), ImageAdjustments.CurrentShadowsGainVersion, 0)
            End If
            ' Ebenso die Fassung der Mitteltoene (ImageAdjustments.MidtonesVersion): sie stehen nur im
            ' eigenen Namensraum. Bringt das Preset sie mit, sind sie neu und rechnen in der aktuellen
            ' Fassung; ein mitgeschriebenes fpx:MidtonesVersion zaehlt nicht. Sonst bleibt die des
            ' Ausgangslooks.
            If PresetNamespaceCarries(xmpText, NameOf(ImageAdjustments.Midtones)) OrElse Not adj.MidtonesMatters() Then
                adj.MidtonesVersion = If(adj.MidtonesMatters(), ImageAdjustments.CurrentMidtonesVersion, 0)
            End If
            ' Ebenso die Fassung der Saettigung (ImageAdjustments.SaturationVersion).
            Dim saturationValue As Double
            If TryGetXmpDouble(values, "Saturation", saturationValue) OrElse Not adj.SaturationMatters() Then
                adj.SaturationVersion = If(adj.SaturationMatters(), ImageAdjustments.CurrentSaturationVersion, 0)
            End If
            ' Ebenso die Fassung von Weiss (ImageAdjustments.WhitesShapeVersion).
            Dim whitesValue As Double
            If TryGetXmpDouble(values, "Whites2012", whitesValue) OrElse Not adj.WhitesShapeMatters() Then
                adj.WhitesShapeVersion = If(adj.WhitesShapeMatters(), ImageAdjustments.CurrentWhitesShapeVersion, 0)
            End If
            ' Ebenso die Fassung von Schwarz (ImageAdjustments.BlacksShapeVersion).
            Dim blacksValue As Double
            If TryGetXmpDouble(values, "Blacks2012", blacksValue) OrElse Not adj.BlacksShapeMatters() Then
                adj.BlacksShapeVersion = If(adj.BlacksShapeMatters(), ImageAdjustments.CurrentBlacksShapeVersion, 0)
            End If
            ' Ebenso die Fassung der Belichtung (ImageAdjustments.ExposureShapeVersion).
            Dim exposureValue As Double
            If TryGetXmpDouble(values, "Exposure2012", exposureValue) OrElse TryGetXmpDouble(values, "Exposure", exposureValue) OrElse
               Not adj.ExposureShapeMatters() Then
                adj.ExposureShapeVersion = If(adj.ExposureShapeMatters(), ImageAdjustments.CurrentExposureShapeVersion, 0)
            End If
            ' Ebenso die Fassung des Restores der Tonstufe (ImageAdjustments.ToneRestoreVersion): sie
            ' haengt an jedem Tonregler und jeder Kurve. Aendert das Preset einen davon, ist das neu
            ' und rechnet in der aktuellen; sonst bleibt die Fassung des Ausgangslooks, auch gegen ein
            ' mitgeschriebenes fpx:ToneRestoreVersion.
            If ImageAdjustments.SetsToneRestoreSlider(adj, lookBefore) Then
                adj.ToneRestoreVersion = ImageAdjustments.CurrentToneRestoreVersion
            Else
                adj.ToneRestoreVersion = lookBefore.ToneRestoreVersion
            End If
            If Not adj.ToneRestoreMatters() Then adj.ToneRestoreVersion = 0
            ' Ebenso die Fassung des Farbmischers (ImageAdjustments.MixerVersion): sie haengt an jedem
            ' Band. Aendert das Preset eines davon, ist das neu und rechnet in der aktuellen; sonst
            ' bleibt die Fassung des Ausgangslooks, auch gegen ein mitgeschriebenes fpx:MixerVersion.
            If ImageAdjustments.SetsMixerSlider(adj, lookBefore) Then
                adj.MixerVersion = ImageAdjustments.CurrentMixerVersion
            Else
                adj.MixerVersion = lookBefore.MixerVersion
            End If
            If Not adj.MixerMatters() Then adj.MixerVersion = 0
            ' Ebenso die Fassung der Raender zur Transparenz (ImageAdjustments.TransparentEdgeModel).
            If ImageAdjustments.SetsTransparentEdgeSlider(adj, lookBefore) Then
                adj.TransparentEdgeModel = ImageAdjustments.CurrentTransparentEdgeModel
            Else
                adj.TransparentEdgeModel = lookBefore.TransparentEdgeModel
            End If
            If Not adj.TransparentEdgeMatters() Then adj.TransparentEdgeModel = 0
            ' Ebenso die Fassung der Struktur (ImageAdjustments.StructureVersion).
            Dim structureValue As Double
            If TryGetXmpDouble(values, "Texture", structureValue) OrElse Not adj.StructureMatters() Then
                adj.StructureVersion = If(adj.StructureMatters(), ImageAdjustments.CurrentStructureVersion, 0)
            End If
            ' Die Fassung der Rauschschwelle (ImageAdjustments.SharpenNoiseThresholdModel) kommt mit
            ' der Schwelle aus dem eigenen Namensraum. Ein aelteres eigenes Preset traegt nur die
            ' Schwelle: schaltet es sie erst ein, bekommt sie die aktuelle Fassung, sonst bleibt die
            ' des Ausgangslooks. Ohne Schwelle keine Fassung.
            If Not PresetNamespaceCarries(xmpText, NameOf(ImageAdjustments.SharpenNoiseThresholdModel)) Then
                adj.SharpenNoiseThresholdModel = ImageAdjustments.SharpenNoiseThresholdModelAfter(
                    lookBefore.SharpenNoiseThreshold, lookBefore.SharpenNoiseThresholdModel, adj.SharpenNoiseThreshold)
            End If
            If adj.SharpenNoiseThreshold <= 0 Then adj.SharpenNoiseThresholdModel = 0

            ' DAS KAMERAPROFIL (crs:CameraProfile): nur der Name, die Tabellen liegen beim Programm.
            ' Er wird als Verweis nach Namen ins Rezept genommen (CameraProfileLibrary.NameProfileKey)
            ' und beim Entwickeln unter den Profilen der Kamera gesucht; fehlt es, entwickelt das Bild
            ' im Standard, mit Hinweis, ausser der Name steht selbst fuer den Standard. Der
            ' Fingerabdruck des Programms wird nur mitgelesen (CameraProfileXmpDigest).
            Dim cameraProfileName = Net.WebUtility.HtmlDecode(GetXmpString(values, "CameraProfile"))
            ' Ein Name, der fuer den Standard steht, ohne Profil dieses Namens fuer die Kamera des Bildes:
            ' nichts uebernehmen, das Rezept bleibt, wie es ohne den Schluessel waere.
            Dim standsForDefault = CameraProfileLibrary.IsDefaultReferenceName(cameraProfileName) AndAlso
                                   Not String.IsNullOrWhiteSpace(imagePath) AndAlso
                                   CameraProfileLibrary.ResolveByName(cameraProfileName, imagePath) Is Nothing
            If Not String.IsNullOrWhiteSpace(cameraProfileName) AndAlso Not standsForDefault Then
                adj.CameraProfile = CameraProfileLibrary.NameProfileKey
                adj.CameraProfileName = cameraProfileName.Trim()
                adj.CameraProfileDigest = ""
                adj.CameraProfileToneCurve = False
                adj.CameraProfileXmpDigest = GetXmpString(values, "CameraProfileDigest")
                ' Der Schalter der Tonkurve nur aus dem eigenen Namensraum (XmpPresetWriter); eine
                ' fremde XMP traegt ihn nicht, dann aus.
                adj.CameraProfileToneCurve = String.Equals(PresetNamespaceValue(rawText, NameOf(ImageAdjustments.CameraProfileToneCurve)),
                                                           "True", StringComparison.OrdinalIgnoreCase)
                ' Auf ein Foto angewandt und fuer seine Kamera eindeutig: Pfad und Fingerabdruck ins
                ' Rezept wie bei einer eigenen Wahl; sonst bleibt der Name.
                If Not String.IsNullOrWhiteSpace(imagePath) AndAlso RawPreviewService.IsSupportedRaw(imagePath) Then
                    adj.BindCameraProfileName(imagePath)
                End If
            End If
            ' Die Fassung der Farbtabellen des Profils (ImageAdjustments.ProfileTableOrderVersion):
            ' bringt das Preset Weissabgleich oder Profil mit, ist das neu und rechnet in der
            ' aktuellen; sonst bleibt die des Ausgangslooks. Ein mitgeschriebenes
            ' fpx:ProfileTableOrderVersion zaehlt nicht.
            If ImageAdjustments.SetsProfileTableOrder(adj, lookBefore) Then
                adj.ProfileTableOrderVersion = ImageAdjustments.CurrentProfileTableOrderVersion
            Else
                adj.ProfileTableOrderVersion = lookBefore.ProfileTableOrderVersion
            End If
            If Not adj.ProfileTableOrderMatters() Then adj.ProfileTableOrderVersion = 0

            Return adj
        End Function

        ''' <summary>Der Wert des Felds <paramref name="fieldName"/> im eigenen Namensraum, oder "".</summary>
        Private Shared Function PresetNamespaceValue(text As String, fieldName As String) As String
            Dim prefix = PresetPrefixIn(text)
            If prefix Is Nothing Then Return ""
            Dim m = Regex.Match(text, "(?<![A-Za-z0-9_:])" & Regex.Escape(prefix) & ":" & Regex.Escape(fieldName) & "\s*=\s*""(?<v>[^""]*)""")
            Return If(m.Success, Net.WebUtility.HtmlDecode(m.Groups("v").Value).Trim(), "")
        End Function

        ''' <summary>Steht das Feld <paramref name="fieldName"/> im eigenen Namensraum des Textes?</summary>
        Private Shared Function PresetNamespaceCarries(text As String, fieldName As String) As Boolean
            Dim prefix = PresetPrefixIn(text)
            If prefix Is Nothing Then Return False
            Return Regex.IsMatch(text, "(?<![A-Za-z0-9_:])" & Regex.Escape(prefix) & ":" & Regex.Escape(fieldName) & "\s*=")
        End Function

        ''' <summary>Legt die Felder des eigenen Namensraums auf das Rezept. Nur Pixelregler
        ''' (ImageAdjustments.PixelAdjustmentProperties), nie Strukturfelder; ein Feld, das diese
        ''' Fassung nicht kennt, und ein Wert, der nicht zur Art passt, fallen weg.</summary>
        Private Shared Sub ApplyPresetNamespace(text As String, adj As ImageAdjustments)
            Dim prefix = PresetPrefixIn(text)
            If prefix Is Nothing Then Return
            Dim pixel = ImageAdjustments.PixelAdjustmentProperties().ToDictionary(Function(p) p.Name, StringComparer.Ordinal)
            Dim pattern = "(?<![A-Za-z0-9_:])" & Regex.Escape(prefix) & ":(?<name>[A-Za-z0-9]+)\s*=\s*""(?<value>[^""]*)"""
            For Each m As Match In Regex.Matches(text, pattern)
                Dim fieldName = m.Groups("name").Value
                If fieldName = XmpPresetWriter.PresetFieldsName Then Continue For
                Dim p As Reflection.PropertyInfo = Nothing
                If Not pixel.TryGetValue(fieldName, p) Then Continue For
                Dim value = XmpPresetWriter.ReadOwnValue(p, Net.WebUtility.HtmlDecode(m.Groups("value").Value))
                If value IsNot Nothing Then p.SetValue(adj, value)
            Next
        End Sub

        ''' <summary>Die Feldliste eines Presets, das FerrumPix geschrieben hat
        ''' (XmpPresetWriter, <c>fpx:PresetFields</c>); Nothing bei jeder anderen .xmp. Mit Liste
        ''' verhaelt sich das Preset beim Anwenden wie eine gespeicherte Anpassung mit dieser Auswahl
        ''' (AdjustmentEntries.ApplyPreset): nur diese Regler, auch mit dem Neutralwert, alles andere
        ''' bleibt. Ohne Liste ersetzt es wie jedes XMP-Preset den ganzen Look.</summary>
        Public Shared Function PresetFieldsFromText(rawText As String) As List(Of String)
            Dim prefix = PresetPrefixIn(rawText)
            If prefix Is Nothing Then Return Nothing
            Dim m = Regex.Match(rawText, "\b" & Regex.Escape(prefix) & ":" & XmpPresetWriter.PresetFieldsName & "\s*=\s*""(?<v>[^""]*)""")
            If Not m.Success Then Return Nothing
            Return m.Groups("v").Value.Split({","c}, StringSplitOptions.RemoveEmptyEntries).
                Select(Function(f) f.Trim()).Where(Function(f) f.Length > 0).ToList()
        End Function

        ''' <summary>Wie <see cref="PresetFieldsFromText"/>, aus einer Datei.</summary>
        Public Shared Function LoadPresetFields(xmpPath As String) As List(Of String)
            If String.IsNullOrWhiteSpace(xmpPath) OrElse Not File.Exists(xmpPath) Then Return Nothing
            Return PresetFieldsFromText(File.ReadAllText(xmpPath))
        End Function

        ''' <summary>Der Look fuer den Stapel der Galerie: bei einem Preset mit Feldliste nur die
        ''' gewaehlten Regler, alles andere neutral (wie eine gespeicherte Anpassung,
        ''' AdjustmentEntries.LoadPresetLook); sonst der ganze Look wie bisher.
        '''
        ''' DER LOOK ENTSTEHT EINMAL FUER DIE GANZE AUSWAHL, ohne die Aufnahme des einzelnen Bildes.
        ''' Was von ihr abhaengt, rechnet erst das Uebertragen je Bild (AdjustmentTransfer.Overlay, im
        ''' Editor FitPresetToImage); die leere Liste der Startwerte gibt den Look dafuer frei:
        ''' - ein relativer Weissabgleich wird an einer RAW Kelvin und Toenung;
        ''' - eine Kelvin-Zahl steht hier in beiden Formen (KelvinHasRelativeForm): die RAW nimmt sie,
        '''   wie sie ist, jedes andere Bild die Naeherung ueber D65;
        ''' - die Belichtung kommt auf den Startwert der Aufnahme (ExposureOnStartValue), ausser bei
        '''   einem Preset mit Feldliste: dort ist sie der Reglerstand der gespeicherten Anpassung.</summary>
        Public Shared Function LoadBatchLook(xmpPath As String) As ImageAdjustments
            Dim look = LoadLook(xmpPath)
            If look Is Nothing Then Return Nothing
            look.StartValueFields = New List(Of String)()
            AddKelvinForm(look, File.ReadAllText(xmpPath))
            Dim fields = LoadPresetFields(xmpPath)
            If fields Is Nothing Then
                look.ExposureOnStartValue = True
                look.SetsWhiteBalance = NamesAsShot(File.ReadAllText(xmpPath))
                Return look
            End If
            ' Mit dem Eintrag Kameraprofil, aber ohne crs:CameraProfile stand die Quelle auf Standard.
            If AdjustmentEntries.IncludesCameraProfile(fields) AndAlso Not look.CameraProfileKnown Then look.CameraProfile = ""
            Dim chosen = AdjustmentEntries.Extract(look, AdjustmentEntries.EntriesForFields(fields))
            chosen.SetsWhiteBalance = AdjustmentEntries.IncludesWhiteBalance(fields)
            Return chosen
        End Function

        ''' <summary>Verlangt das Preset ausdruecklich den Weissabgleich der Aufnahme?</summary>
        Private Shared Function NamesAsShot(rawText As String) As Boolean
            Return GetXmpString(ParseXmpValues(StripNestedCrsBlocks(rawText)), "WhiteBalance").Replace(" ", "").
                Equals("AsShot", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Nennt das Preset eine Kelvin-Zahl (crs:Temperature), kommt sie mit ihrer Toenung
        ''' zusaetzlich zur relativen Form in den Look. Dieselbe Regel wie in
        ''' <see cref="LoadLookFromText"/> fuer ein Bild mit Aufnahme-Weisspunkt: "As Shot" sperrt, und
        ''' die Kelvin-Zahl geht vor einem Versatz.</summary>
        Private Shared Sub AddKelvinForm(look As ImageAdjustments, rawText As String)
            Dim values = ParseXmpValues(StripNestedCrsBlocks(rawText))
            If GetXmpString(values, "WhiteBalance").Replace(" ", "").Equals("AsShot", StringComparison.OrdinalIgnoreCase) Then Return
            Dim kelvin As Double
            If Not TryGetXmpDouble(values, "Temperature", kelvin) OrElse kelvin < 1000 Then Return
            look.WhiteBalanceKelvin = Math.Max(WhiteBalanceAdaptation.MinKelvin, Math.Min(WhiteBalanceAdaptation.MaxKelvin, kelvin))
            Dim tintPoints As Double
            If TryGetXmpDouble(values, "Tint", tintPoints) OrElse TryGetXmpDouble(values, "IncrementalTint", tintPoints) Then
                look.WhiteBalanceKelvinTint = Clamp(tintPoints, -150, 150)
            End If
            look.KelvinHasRelativeForm = True
        End Sub

        ''' <summary>Das Kuerzel, unter dem der Text den eigenen Namensraum der Presets bindet
        ''' (XmpPresetWriter.PresetNamespace); Nothing, wenn er ihn nicht nennt. Gesucht wird die
        ''' Adresse, nicht das Kuerzel: ein fremdes "fpx:" mit anderer Adresse zaehlt nicht.</summary>
        Private Shared Function PresetPrefixIn(text As String) As String
            If String.IsNullOrEmpty(text) Then Return Nothing
            Dim m = Regex.Match(text, "xmlns:(?<p>[A-Za-z_][A-Za-z0-9_.-]*)\s*=\s*""" & Regex.Escape(XmpPresetWriter.PresetNamespace) & """")
            Return If(m.Success, m.Groups("p").Value, Nothing)
        End Function

        ' ── Prozessversion (Plan PROZESSVERSION.md) ───────────────────────────────────────────

        ''' <summary>Die Grundregler vor Prozessversion 2012 (5.0 = PV2003, 5.7 = PV2010) und ihre
        ''' Nachfolger ab 6.7. Gleiche Regler, andere Nullpunkte: Helligkeit 50, Kontrast 25 und das
        ''' alte "Shadows" (der Schwarzpunkt) 5.</summary>
        Private Shared ReadOnly LegacyToneKeys As String() =
            {"Exposure", "Brightness", "Contrast", "FillLight", "HighlightRecovery", "Shadows", "Clarity"}
        Private Shared ReadOnly ProcessToneKeys2012 As String() =
            {"Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012", "Clarity2012"}
        ''' <summary>Der Platzhalter des Referenzprogramms fuer einen Wert, der noch nicht gerechnet ist
        ''' (automatische Tonung). Zaehlt an jedem Regler wie ein fehlender Wert; geklemmt waere er der
        ''' untere Anschlag.</summary>
        Private Const PendingValue As Double = -999999

        ''' <summary>Bringt die Grundregler eines Satzes auf Prozessversion 2012 und sagt, ob er von
        ''' davor stammt.
        '''
        ''' Vor 6.7 werden die alten Regler so umgerechnet, wie das Referenzprogramm beim "Aktualisieren
        ''' auf Prozess 2012" schreibt, und die 2012er Schluessel, die es genullt danebenlegt,
        ''' fallen weg. Ab 6.7 gelten nur die 2012er; die alten Schluessel, die manche Fassung mit
        ''' ihren Vorgabewerten weiterschreibt (Helligkeit +50), werden nicht mehr gelesen. Ohne
        ''' Angabe gilt ein Satz nur mit alten Schluesseln als alt, jeder andere wird gelesen wie
        ''' bisher.
        '''
        ''' Die Formeln sind je Regel an
        ''' mindestens 99 Prozent von 341 umgerechneten Katalogsaetzen belegt; an 27 Fotos mit
        ''' PV2003 fiel der Abstand zur Referenz von 8,11 auf 4,38 dE00. Abweichend von dort wird ein
        ''' 2012er Wert nur gesetzt, wenn einer seiner Quellschluessel im Satz steht: ein Teilsatz
        ''' ueber einem Ausgangslook laesst die uebrigen Regler stehen.</summary>
        Friend Shared Function NormalizeProcessVersion(values As Dictionary(Of String, String)) As Boolean
            If values Is Nothing Then Return False
            Dim version As Double
            Dim raw = GetXmpString(values, "ProcessVersion").Trim().Trim(""""c)
            Dim known = Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, version) AndAlso Double.IsFinite(version)
            Dim legacy As Boolean
            If known Then
                legacy = version < 6.7
            Else
                legacy = LegacyToneKeys.Any(Function(k) values.ContainsKey(k)) AndAlso
                         Not ProcessToneKeys2012.Any(Function(k) values.ContainsKey(k))
            End If
            If Not legacy Then
                If known Then
                    For Each key In LegacyToneKeys
                        values.Remove(key)
                    Next
                End If
                Return False
            End If
            ConvertLegacyTone(values, pv2003:=known AndAlso version < 5.7)
            Return True
        End Function

        Private Shared Sub ConvertLegacyTone(values As Dictionary(Of String, String), pv2003 As Boolean)
            Dim old As New Dictionary(Of String, Double)(StringComparer.OrdinalIgnoreCase)
            For Each key In LegacyToneKeys
                Dim d As Double
                If TryGetXmpDouble(values, key, d) Then old(key) = d
                values.Remove(key)
            Next
            For Each key In ProcessToneKeys2012
                values.Remove(key)
            Next
            Dim valueOr = Function(key As String, fallback As Double) As Double
                              Dim d As Double
                              Return If(old.TryGetValue(key, d), d, fallback)
                          End Function
            Dim put = Sub(key As String, d As Double) values(key) = d.ToString("R", CultureInfo.InvariantCulture)

            Dim fill = valueOr("FillLight", 0)
            If old.ContainsKey("Exposure") OrElse old.ContainsKey("Brightness") OrElse old.ContainsKey("FillLight") Then
                ' Das Aufhelllicht hebt auch die Belichtung: 0,02 EV je Stufe bis 25, 0,01 bis 50,
                ' 0,005 darueber.
                Dim fillEv = 0.02 * Math.Min(fill, 25) + 0.01 * (Clamp(fill, 25, 50) - 25) + 0.005 * (Math.Max(fill, 50) - 50)
                Dim exposure = valueOr("Exposure", 0) + (valueOr("Brightness", 50) - 50) / 50 + fillEv
                put("Exposure2012", Clamp(Math.Round(exposure * 100, MidpointRounding.AwayFromZero) / 100, -5, 5))
            End If
            If old.ContainsKey("Contrast") Then
                put("Contrast2012", Clamp(Math.Round((valueOr("Contrast", 25) - 25) * 4 / 3, MidpointRounding.AwayFromZero), -100, 100))
            End If
            If old.ContainsKey("FillLight") Then
                put("Highlights2012", -Math.Truncate(fill * 0.5))
                put("Shadows2012", Math.Truncate(Clamp(fill * 0.5, 0, 100)))
            End If
            If old.ContainsKey("HighlightRecovery") Then put("Whites2012", -valueOr("HighlightRecovery", 0))
            If old.ContainsKey("Shadows") Then
                Dim black = valueOr("Shadows", 5)
                put("Blacks2012", If(black <= 5, 5 * (5 - black), Math.Round((5 - black) / 4, MidpointRounding.AwayFromZero)))
            End If
            If old.ContainsKey("Clarity") Then
                ' Das Referenzprogramm schreibt die Haelfte einer positiven Klarheit; bei PV2003 kommt ein
                ' Fuenftel dem Bild der Referenz naeher.
                Dim clarity = valueOr("Clarity", 0)
                put("Clarity2012", If(clarity > 0, Math.Truncate(clarity * If(pv2003, 0.2, 0.5)), clarity))
            End If
        End Sub

        ''' <summary>Rückfall-Referenz für die Kelvin-Näherung: D65 = sRGB-Weißpunkt = neutrales
        ''' Tageslicht. Ein Preset mit genau diesem Kelvin-Wert lässt die Temperatur unverändert
        ''' (Regler 0). Greift nur, wenn das XMP keine crs:AsShotTemperature trägt.</summary>
        Private Const WhiteBalanceReferenceKelvin As Double = 6500.0

        ''' <summary>Näherung eines absoluten Kelvin-Weißabgleichs an unseren relativen ±100-Regler.
        ''' Gerechnet wird im mired-Raum (1e6/K), weil eine Kelvin-Differenz dort perzeptuell viel
        ''' gleichmäßiger wirkt als in Kelvin selbst. Adobe-Konvention: höhere Kelvin = wärmeres Bild,
        ''' also positiver Regler - das ergibt sich hier von selbst, weil höhere Kelvin niedrigere mireds
        ''' haben. Skala bewusst 1 mired ≈ 1 Reglerpunkt und hart auf ±100 geclampt.
        '''
        ''' <paramref name="referenceKelvin"/> ist der Aufnahme-Weißabgleich (crs:AsShotTemperature),
        ''' wenn das XMP ihn trägt - Sidecars von RAW-Dateien schreiben ihn, portable Presets meist
        ''' nicht. MIT ihm ist die Umrechnung aufnahmespezifisch exakt (der Regler bildet die Differenz
        ''' Aufnahme→Ziel ab, genau das, was beim Anwenden passieren soll); OHNE ihn bleibt die feste
        ''' D65-Annahme - gut für Tageslicht, für Kunstlicht/Nacht bewusst nur annähernd (siehe
        ''' Kommentar am Aufrufer).</summary>
        Private Shared Function KelvinToRelativeTemperature(kelvin As Double, Optional referenceKelvin As Double = WhiteBalanceReferenceKelvin) As Single
            If kelvin <= 0 Then Return 0
            If referenceKelvin <= 0 Then referenceKelvin = WhiteBalanceReferenceKelvin
            Dim miredRef = 1000000.0 / referenceKelvin
            Dim miredTarget = 1000000.0 / kelvin
            Return Clamp100(miredRef - miredTarget)
        End Function

        Private Shared Function Clamp(value As Double, min As Double, max As Double) As Single
            Return CSng(Math.Max(min, Math.Min(max, value)))
        End Function

        Private Shared Function Clamp100(value As Double) As Single
            Return Clamp(value, -100, 100)
        End Function

        ''' <summary>Wandelt einen globalen oder lokalen XMP-Belichtungswert in die interne
        ''' Punkteskala um. Ein EV entspricht ExposurePointsPerStop Punkten; der Bereich umfasst
        ''' fünf Blendenstufen in beide Richtungen.</summary>
        Private Shared Function ClampExposurePoints(ev As Double) As Single
            Dim points = ImageAdjustments.ExposurePointsPerStop
            Dim limit = points * 5.0
            Return Clamp(ev * points, -limit, limit)
        End Function

        Private Shared Function ApplyParametricCurve(values As Dictionary(Of String, String), pointCurve As String) As String
            ' "Shadows" ist in VB der Shadowing-Modifier und als Variablenname nicht zulässig - daher
            ' die -Amount-Endungen.
            ' Auf die Bereiche der Regler geklemmt (Zonen -100 bis 100, Teilungen 0 bis 100): ein
            ' riesiger Wert aus einer kaputten Datei rechnete sich sonst bis ins Unendliche hoch.
            ' Werte eines gueltigen Presets liegen darin und bleiben unveraendert.
            Dim shadowsAmount = Math.Max(-100.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricShadows", 0)))
            Dim darksAmount = Math.Max(-100.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricDarks", 0)))
            Dim lightsAmount = Math.Max(-100.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricLights", 0)))
            Dim highlightsAmount = Math.Max(-100.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricHighlights", 0)))
            If shadowsAmount = 0 AndAlso darksAmount = 0 AndAlso lightsAmount = 0 AndAlso highlightsAmount = 0 Then Return pointCurve

            Dim shadowSplit = Math.Max(0.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricShadowSplit", 25))) * 2.55
            Dim midtoneSplit = Math.Max(0.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricMidtoneSplit", 50))) * 2.55
            Dim highlightSplit = Math.Max(0.0, Math.Min(100.0, GetXmpDoubleOrDefault(values, "ParametricHighlightSplit", 75))) * 2.55

            ' GEMESSENE ZONEN, wo vorhanden: die vier Zonen als Kennlinie einer verbreiteten
            ' RAW-Entwicklung (ToneSliderCurves, gemessen bei +-50 mit den Standardteilungen 25/50/75).
            ' Die Knoten unten trafen gemessen nur die Haelfte von Dunkel und Hell und setzten die
            ' Zonen zu weit in die Mitte (Dunkel +50 hob die Tiefen um 2,3 statt 6,9 L). Andere
            ' Teilungen verschieben die Kurve stueckweise linear auf die Standardteilung.
            ' Die Parametrik wirkt VOR der Punktkurve, die Punktkurve liest also ihr Ergebnis. Gemessen
            ' an 79 Aufnahmen mit einem Kanalkurven-Preset (Punktkurve und Parametrik): Treffer 58 auf 62 Prozent,
            ' die Tiefen +2,7 statt +1,0 L gegen +2,5 der Referenz; beide addiert lagen die Tiefen zu
            ' dunkel, Punktkurve zuerst traf 61 Prozent.
            If ToneSliderCurves.Has("ParametricShadows") Then
                Dim measuredBase = ImageProcessor.ParseCurvePoints(pointCurve)
                Dim fromX = {0.0, shadowSplit, midtoneSplit, highlightSplit, 255.0}
                Dim toX = {0.0, 63.75, 127.5, 191.25, 255.0}
                Dim measured As New List(Of String)()
                Dim mx = 0
                Do
                    Dim u = InterpolateLinear(fromX, toX, mx) / 255.0
                    Dim lifted = mx + 255.0 * (
                        ToneSliderCurves.Lift("ParametricShadows", shadowsAmount, u) +
                        ToneSliderCurves.Lift("ParametricDarks", darksAmount, u) +
                        ToneSliderCurves.Lift("ParametricLights", lightsAmount, u) +
                        ToneSliderCurves.Lift("ParametricHighlights", highlightsAmount, u))
                    Dim y = ImageProcessor.EvaluateCurveSpline(measuredBase, Math.Max(0.0, Math.Min(255.0, lifted)))
                    measured.Add($"{mx},{CurveLevel(y)}")
                    If mx = 255 Then Exit Do
                    mx = Math.Min(255, mx + 8)
                Loop
                Return String.Join(";", measured)
            End If

            ' Vollausschlag eines Zonenreglers verschiebt seine Zone um diesen Betrag (von 255).
            ' Am 28.07.2026 gegen die Referenzbasis abgetastet (50 bis 130): der Wert bringt die
            ' Bandform zwar naeher heran, die Gesamtabweichung steigt an einem der beiden Motive
            ' aber deutlich. Also nicht die gesuchte Kennlinie, siehe RAW_UND_FARBE.md.
            Const MaxParametricShift As Double = 50.0

            Dim nodesX = {0.0, shadowSplit / 2.0, (shadowSplit + midtoneSplit) / 2.0,
                          (midtoneSplit + highlightSplit) / 2.0, (highlightSplit + 255.0) / 2.0, 255.0}
            Dim nodesY = {0.0, shadowsAmount / 100.0 * MaxParametricShift, darksAmount / 100.0 * MaxParametricShift,
                          lightsAmount / 100.0 * MaxParametricShift, highlightsAmount / 100.0 * MaxParametricShift, 0.0}

            ' Adobe fuehrt Parametrik UND Punktkurve als EINE Tonwertkurve - wir falten sie ebenfalls
            ' zusammen, jetzt aber verlustarm: (1) die Punktkurve mit dem ECHTEN Engine-Spline auswerten
            ' statt linear (Kruemmung bleibt erhalten), (2) die Parametrik GLATT statt kantig (siehe
            ' InterpolateNodes), (3) DICHT abtasten (alle 8 Stufen statt 9 Punkte), damit beim erneuten
            ' Splinen der Engine praktisch nichts liegen bleibt - faktisch wie eine eigene Parametrik-
            ' Stufe, aber ohne neue Adjustments-Felder/Serialisierung, und die kombinierte Kurve bleibt
            ' im Kurven-Editor sichtbar (genau wie Adobes Tonwertkurve).
            Dim basePoints = ImageProcessor.ParseCurvePoints(pointCurve)
            Dim result As New List(Of String)()
            Dim x = 0
            Do
                Dim y = ImageProcessor.EvaluateCurveSpline(basePoints, x) + InterpolateNodes(nodesX, nodesY, x)
                result.Add($"{x},{CurveLevel(y)}")
                If x = 255 Then Exit Do
                x = Math.Min(255, x + 8)
            Loop
            Return String.Join(";", result)
        End Function

        ''' <summary>Ein Kurvenwert als Stufe 0 bis 255. Fuer endliche Werte wie bisher gerundet und
        ''' geklemmt; NaN, das CInt mit einem Ueberlauf quittierte, wird 0.</summary>
        Private Shared Function CurveLevel(y As Double) As Integer
            If Double.IsNaN(y) Then Return 0
            Return CInt(Math.Max(0, Math.Min(255, Math.Round(y))))
        End Function

        Private Shared Function GetXmpDoubleOrDefault(values As Dictionary(Of String, String), name As String, fallback As Double) As Double
            Dim d As Double
            If TryGetXmpDouble(values, name, d) Then Return d
            Return fallback
        End Function

        ''' <summary>Stueckweise lineare Abbildung von <paramref name="fromX"/> auf
        ''' <paramref name="toX"/> (beide steigend, gleich lang).</summary>
        Private Shared Function InterpolateLinear(fromX As Double(), toX As Double(), x As Double) As Double
            For i = 1 To fromX.Length - 1
                If x <= fromX(i) Then
                    Dim span = fromX(i) - fromX(i - 1)
                    If span <= 0 Then Return toX(i)
                    Return toX(i - 1) + (toX(i) - toX(i - 1)) * (x - fromX(i - 1)) / span
                End If
            Next
            Return toX(toX.Length - 1)
        End Function

        ''' <summary>Parametrik-Zonenkurve: glatte (smoothstep) Interpolation zwischen den fuenf
        ''' Zonenknoten. Frueher linear - das setzte an jeden Knoten einen Knick und ergab eine
        ''' kantige Tonwertkurve. Smoothstep hat an den Knoten Ableitung null, die Zonen gehen also
        ''' weich ineinander ueber (naeher an Adobes parametrischer Kurve).</summary>
        Private Shared Function InterpolateNodes(nodesX As Double(), nodesY As Double(), x As Double) As Double
            For i = 1 To nodesX.Length - 1
                If x <= nodesX(i) Then
                    Dim span = nodesX(i) - nodesX(i - 1)
                    If span <= 0 Then Return nodesY(i)
                    Dim t = (x - nodesX(i - 1)) / span
                    Dim w = t * t * (3.0 - 2.0 * t)
                    Return nodesY(i - 1) + (nodesY(i) - nodesY(i - 1)) * w
                End If
            Next
            Return nodesY(nodesY.Length - 1)
        End Function

        ''' <summary>Das PROFIL eines Presets (crs:Look), soweit es aus der .xmp ablesbar ist. Die
        ''' eigentlichen Profildaten (eine 3D-Farbtabelle) stecken NICHT in der Datei - der Erzeuger holt sie
        ''' über die UUID aus seiner Profilbibliothek und schreibt deshalb crs:Stubbed="true". Ein Profil
        ''' exakt nachzubilden ist damit unmöglich; ablesbar bleiben Name, Gruppe und Stärke. Genau daran
        ''' hängt aber die Entscheidung "ist dieses Preset schwarzweiß?" - siehe LoadLook.</summary>
        Private Class LookProfile
            Public Name As String = ""
            Public Group As String = ""
            Public Amount As Double = 1.0
            Public HasAmount As Boolean = False
            ''' Manche Erzeuger sperren den Stärkeregler bei manchen Profilen (crs:SupportsAmount="false").
            Public SupportsAmount As Boolean = True

            ''' <summary>Erkennt ein monochromes Profil an Name ODER Gruppe. Adobe benennt sie
            ''' "Adobe Monochrome" bzw. gruppiert sie unter "B&amp;W" (Namen wie "B&amp;W 11"); Fremd-
            ''' profile halten sich in der Praxis daran. Bewusst eine NAMENSPRÜFUNG: die Profildaten
            ''' fehlen in der Datei, es gibt nichts Messbares.</summary>
            Public Function IsMonochrome() As Boolean
                Dim probe = ((Name & " " & Group)).ToLowerInvariant()
                Return probe.Contains("monochrome") OrElse probe.Contains("b&w") OrElse
                       probe.Contains("black & white") OrElse probe.Contains("schwarzweiß")
            End Function
        End Class

        ''' <summary>Liest den Profilblock eines Presets; Nothing, wenn das Preset kein Profil nennt.
        '''
        ''' ZWEI SCHREIBWEISEN DESSELBEN RDF. Meist stehen die Felder als Attribute einer inneren
        ''' Beschreibung (<c>&lt;crs:Look&gt;&lt;rdf:Description crs:Name="…" crs:Amount="…"&gt;</c>).
        ''' Ebenso gueltig ist die Elementform (<c>&lt;crs:Look rdf:parseType="Resource"&gt;
        ''' &lt;crs:Amount&gt;0.5&lt;/crs:Amount&gt;</c>). Gelesen wurde nur die erste, und der
        ''' Block selbst nur ohne Attribut: in der Elementform ging der ganze Look verloren, und
        ''' ein Profil kam mit voller Staerke an.</summary>
        Private Shared Function ParseLookProfile(xmpText As String) As LookProfile
            ' Mit Attributen am Block, aber nicht das leere <crs:Look crs:Name=""/>.
            Dim block = Regex.Match(xmpText, "<crs:Look(?:\s[^>]*)?(?<!/)>(?<b>.*?)</crs:Look>", RegexOptions.Singleline)
            If Not block.Success Then Return Nothing
            Dim body = block.Groups("b").Value

            Dim result As New LookProfile()
            Dim name = ReadLookField(body, "Name")
            If name IsNot Nothing Then result.Name = DecodeXmlEntities(name)
            ' Gruppe: <crs:Group><rdf:Alt><rdf:li xml:lang="x-default">B&amp;W</rdf:li>…
            Dim groupMatch = Regex.Match(body, "<crs:Group>.*?<rdf:li[^>]*>(?<v>[^<]*)</rdf:li>", RegexOptions.Singleline)
            If groupMatch.Success Then result.Group = DecodeXmlEntities(groupMatch.Groups("v").Value)

            Dim amount = ReadLookField(body, "Amount")
            If amount IsNot Nothing Then
                Dim parsed As Double
                If Double.TryParse(amount.Replace("+", ""), NumberStyles.Float,
                                   CultureInfo.InvariantCulture, parsed) AndAlso Double.IsFinite(parsed) AndAlso parsed <> PendingValue Then
                    result.Amount = parsed
                    result.HasAmount = True
                End If
            End If
            Dim supports = ReadLookField(body, "SupportsAmount")
            If supports IsNot Nothing Then
                result.SupportsAmount = Not String.Equals(supports, "false", StringComparison.OrdinalIgnoreCase)
            End If
            Return result
        End Function

        ''' <summary>Ein einfaches Feld des Profilblocks, als Attribut <c>crs:Feld="…"</c> oder als
        ''' Element <c>&lt;crs:Feld&gt;…&lt;/crs:Feld&gt;</c>; Nothing, wenn es fehlt.</summary>
        Private Shared Function ReadLookField(body As String, field As String) As String
            Dim attribute = Regex.Match(body, "crs:" & field & "\s*=\s*""(?<v>[^""]*)""")
            If attribute.Success Then Return attribute.Groups("v").Value
            Dim element = Regex.Match(body, "<crs:" & field & ">\s*(?<v>[^<]*?)\s*</crs:" & field & ">")
            If element.Success Then Return element.Groups("v").Value
            Return Nothing
        End Function

        ''' Profilnamen wie "B&amp;W 11" kommen XML-kodiert an; ohne Auflösung greift keine Namensprüfung.
        Private Shared Function DecodeXmlEntities(value As String) As String
            If String.IsNullOrEmpty(value) Then Return ""
            Return value.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", """").
                         Replace("&apos;", "'").Replace("&amp;", "&").Trim()
        End Function

        ''' <summary>Entfernt die VERSCHACHTELTEN crs-Blöcke (Profil, lokale Korrekturen, Retusche) aus dem
        ''' Text. ParseXmpValues sammelt crs:-Attribute flach über die ganze Datei ein und kennt
        ''' die Verschachtelung nicht - ein crs:Amount aus dem Profil oder ein crs:Feather aus einer Maske
        ''' landet dort unter demselben Schlüssel wie ein Regler des Kopf-Blocks und würde ihn stumm
        ''' überschreiben. Solange LoadLook nur lange, eindeutige Namen las, ging das gut; mit dem Profil
        ''' kommen kurze Namen ins Spiel, und dann ist die Trennung Pflicht. Betrifft nur die flache
        ''' Wertetabelle - ParseLocalCorrections und ParseLookProfile bekommen weiter den ganzen Text.</summary>
        Private Shared Function StripNestedCrsBlocks(text As String) As String
            If String.IsNullOrEmpty(text) Then Return ""
            For Each name In {"Look", "GradientBasedCorrections", "CircularGradientBasedCorrections",
                              "PaintBasedCorrections", "MaskGroupBasedCorrections", "RetouchAreas"}
                ' Auch mit Attributen am Block (rdf:parseType="Resource" in der Elementform), aber
                ' nicht die leere Form mit "/>", die keinen Endtag hat.
                text = Regex.Replace(text, "<crs:" & name & "(?:\s[^>]*)?(?<!/)>.*?</crs:" & name & ">", "", RegexOptions.Singleline)
            Next
            Return text
        End Function

        Private Shared Function ParseXmpValues(text As String) As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            If String.IsNullOrWhiteSpace(text) Then Return result
            ''' Nur "crs:"-Attribute (die Entwicklungseinstellungen) - ohne den Namespace-Zwang würde jedes andere
            ''' XMP-Attribut mit gleichem lokalen Namen (z.B. xmp:CreatorTool, photoshop:...) denselben
            ''' Dictionary-Key überschreiben und crs:-Werte stillschweigend verfälschen.
            For Each m As Match In Regex.Matches(text, "crs:(?<name>[A-Za-z0-9]+)\s*=\s*""(?<value>[^""]*)""")
                result(m.Groups("name").Value) = m.Groups("value").Value
            Next
            Return result
        End Function

        ''' Leer, wenn der Schlüssel fehlt - Aufrufer können damit ohne Fallunterscheidung vergleichen.
        Private Shared Function GetXmpString(values As Dictionary(Of String, String), name As String) As String
            Dim raw As String = Nothing
            If Not values.TryGetValue(name, raw) Then Return ""
            Return If(raw, "").Trim()
        End Function

        ''' XMP kennt für Wahrheitswerte "True"/"False"; manche Erzeuger schreiben "1"/"0".
        Private Shared Function IsXmpTrue(values As Dictionary(Of String, String), name As String) As Boolean
            Dim raw = GetXmpString(values, name)
            Return String.Equals(raw, "True", StringComparison.OrdinalIgnoreCase) OrElse raw = "1"
        End Function

        Private Shared Function TryGetXmpDouble(values As Dictionary(Of String, String), name As String, ByRef result As Double) As Boolean
            Dim raw As String = Nothing
            If Not values.TryGetValue(name, raw) Then Return False
            raw = raw.Replace("+", "")
            ' Nur eine endliche Zahl zaehlt: "NaN" und "1E+400" (unendlich) liess Double.TryParse
            ' durch, und das erste CInt danach warf einen Ueberlauf, der das ganze Preset scheitern
            ' liess. So faellt nur dieser eine Regler weg.
            If Not Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, result) Then Return False
            If Double.IsFinite(result) AndAlso result <> PendingValue Then Return True
            result = 0
            Return False
        End Function

        ''' <summary>Die Einträge einer crs:-Liste (rdf:Seq aus rdf:li), roh als Text. Nothing, wenn
        ''' das Element fehlt; eine leere Liste, wenn es leer ist.</summary>
        Private Shared Function ParseXmpSeqItems(text As String, elementName As String) As List(Of String)
            Dim blockMatch = Regex.Match(text, $"<crs:{elementName}>(?<body>.*?)</crs:{elementName}>", RegexOptions.Singleline)
            If Not blockMatch.Success Then Return Nothing
            Return Regex.Matches(blockMatch.Groups("body").Value, "<rdf:li>(?<item>[^<]*)</rdf:li>").
                Cast(Of Match)().Select(Function(m) m.Groups("item").Value).ToList()
        End Function

        ''' <summary>crs:ExtendedToneCurvePV2012[Red|Green|Blue], wenn die Referenz sie statt der
        ''' gewoehnlichen Kurve rendert. Fremd gemessen gegen eine aktuelle Fassung der Referenz, 0
        ''' Bildpunkte Unterschied (Quelle in den Audits, XMP_PRESETS.md): liegen alle Punkte in 0 bis 255, wirkt sie wie die gewoehnliche Punktkurve und geht ihr
        ''' vor; eine gerade Kurve mit Punkten ueber 255 ist neutral. Eine gekruemmte mit Punkten
        ''' ueber 255 hat eine Bedeutung, die nicht belegt ist - dann Nothing, und es bleibt bei der
        ''' gewoehnlichen Kurve. Nothing auch, wenn der Schluessel fehlt.</summary>
        Friend Shared Function ExtendedCurvePoints(text As String, channelSuffix As String) As String
            Dim raw = ParseXmpCurvePoints(text, "ExtendedToneCurvePV2012" & channelSuffix)
            If raw Is Nothing Then Return Nothing
            Dim points = raw.Split(";"c).Select(Function(p)
                                                     Dim xy = p.Split(","c)
                                                     Return (X:=Double.Parse(xy(0), CultureInfo.InvariantCulture),
                                                             Y:=Double.Parse(xy(1), CultureInfo.InvariantCulture))
                                                 End Function).ToList()
            If points.All(Function(p) p.X >= 0 AndAlso p.X <= 255 AndAlso p.Y >= 0 AndAlso p.Y <= 255) Then Return raw
            ' Gerade heisst: jeder Punkt liegt auf der Diagonalen. Dann neutral, als Gerade.
            If points.All(Function(p) Math.Abs(p.X - p.Y) < 0.000001) Then Return "0,0;255,255"
            Return Nothing
        End Function

        ''' <summary>Extrahiert eine crs:ToneCurvePV2012[Red|Green|Blue]-Punktliste (rdf:Seq aus
        ''' rdf:li-Einträgen "x, y") und liefert sie im gleichen "x,y;x,y;..."-Format wie
        ''' ImageAdjustments.Curve*Points. Nothing wenn das Element fehlt oder keine gültigen Punkte
        ''' enthält.</summary>
        Private Shared Function ParseXmpCurvePoints(text As String, elementName As String) As String
            Dim blockMatch = Regex.Match(text, $"<crs:{elementName}>(?<body>.*?)</crs:{elementName}>", RegexOptions.Singleline)
            If Not blockMatch.Success Then Return Nothing

            Dim points As New List(Of String)()
            For Each liMatch As Match In Regex.Matches(blockMatch.Groups("body").Value, "<rdf:li>(?<point>[^<]*)</rdf:li>")
                Dim parts = liMatch.Groups("point").Value.Split(","c)
                If parts.Length <> 2 Then Continue For
                Dim px As Double
                Dim py As Double
                ' Ein Punkt mit "NaN" oder unendlichem Wert faellt weg; das Klemmen der Bildkette
                ' (ParseCurvePoints) faengt nur endliche Werte ein.
                If Double.TryParse(parts(0).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, px) AndAlso
                   Double.TryParse(parts(1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, py) AndAlso
                   Double.IsFinite(px) AndAlso Double.IsFinite(py) Then
                    points.Add(px.ToString(CultureInfo.InvariantCulture) & "," & py.ToString(CultureInfo.InvariantCulture))
                End If
            Next
            If points.Count < 2 Then Return Nothing
            Return String.Join(";", points)
        End Function

        ''' <summary>Eine lokale Korrektur aus fremden Einstellungen: die Teile ihrer Maske (roh, sie
        ''' werden erst mit den Bildmaßen gerastert) plus die auf unsere Regler abgebildeten
        ''' Local*-Werte.</summary>
        Public Class LocalCorrectionSpec
            ''' <summary>crs:CorrectionName, leer ohne.</summary>
            Public Name As String = ""
            Public ReadOnly Parts As New List(Of XmpMaskPart)()
            Public Adjustments As ImageAdjustments
        End Class

        ''' <summary>Eine Zahl einer Korrektur, wie sie dasteht, auch der Platzhalter: eine Lage, die ihn
        ''' traegt, ist unbekannt, und die Maske faellt weg (XmpMaskService.IsPlausible). Regler und
        ''' Staerken liest <see cref="CorrSetting"/>.</summary>
        Friend Shared Function CorrAttr(chunk As String, name As String, fallback As Double) As Double
            Dim m = Regex.Match(chunk, "crs:" & name & "=""(?<v>[^""]*)""")
            If Not m.Success Then Return fallback
            Dim raw = m.Groups("v").Value.Replace("+", "")
            Dim d As Double
            If Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, d) AndAlso Double.IsFinite(d) Then Return d
            Return fallback
        End Function

        ''' <summary>Regler oder Staerke einer Korrektur: der Platzhalter zaehlt wie ein fehlender Wert.</summary>
        Friend Shared Function CorrSetting(chunk As String, name As String, fallback As Double) As Double
            Dim value = CorrAttr(chunk, name, fallback)
            Return If(value = PendingValue, fallback, value)
        End Function

        ''' Wahrheitswert einer Korrektur-Eigenschaft; fehlt sie, gilt der Rückfall.
        Friend Shared Function CorrFlag(chunk As String, name As String, fallback As Boolean) As Boolean
            Dim m = Regex.Match(chunk, "crs:" & name & "=""(?<v>[^""]*)""")
            If Not m.Success Then Return fallback
            Dim raw = m.Groups("v").Value.Trim()
            If String.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) OrElse raw = "1" Then Return True
            If String.Equals(raw, "false", StringComparison.OrdinalIgnoreCase) OrElse raw = "0" Then Return False
            Return fallback
        End Function

        ''' <summary>Lichter, Tiefen und gehobene Klarheit einer Maske gehen im Referenzprogramm durch eine
        ''' eigene Kennlinie: 0,5 wirkt wie der globale Regler auf 59, 1 wie 100.</summary>
        Private Shared Function LocalSliderCurve(value As Double) As Double
            Return 100.0 * value * (1.0 + 0.35 * (1.0 - Math.Min(1.0, Math.Abs(value))))
        End Function

        ''' <summary>Bildet die Local*-Werte einer Correction auf ImageAdjustments ab. Alle Werte sind
        ''' BRÜCHE von -1 bis 1, nur der Farbton der Färbung steht in Grad. Was 1 bedeutet, ist je Regler
        ''' verschieden und am Referenzprogramm gemessen (Diagnostics/Maskenmessung): welcher GLOBALE
        ''' Regler dort dasselbe Bild gibt. Toning (Hue/Sat) wird die globale Farbgradierung der Ebene.
        '''
        ''' KONTRAST, WEISS UND SCHWARZ gehen eins zu eins hinüber, obwohl es nicht genau stimmt: die
        ''' Maske rechnet dort anders als der globale Regler, und kein fester Faktor passt zu mehr als
        ''' einem Foto.
        '''
        ''' <paramref name="amount"/> (crs:CorrectionAmount) multipliziert den Wert VOR der Kennlinie.</summary>
        Friend Shared Function BuildLocalAdjustments(chunk As String, amount As Double) As ImageAdjustments
            Dim a As New ImageAdjustments()
            Dim read = Function(name As String) As Double
                           Return CorrSetting(chunk, name, 0) * amount
                       End Function
            ' 1 sind vier Blenden.
            a.Exposure = ClampExposurePoints(read("LocalExposure2012") * 4.0)
            a.Contrast = Clamp100(read("LocalContrast2012") * 100.0)
            a.Highlights = Clamp100(LocalSliderCurve(read("LocalHighlights2012")))
            ' Eine neue Ebene: gesenkte Lichter bekommen die aktuelle Fassung ihrer Buntheit; senkt das
            ' Bild sie auch, gilt beim Rechnen dessen Fassung (ImageAdjustments.AdoptImageRecipeVersions).
            a.HighlightsChromaVersion = If(a.HighlightsChromaMatters(), ImageAdjustments.CurrentHighlightsChromaVersion, 0)
            a.ShadowsLevel = Clamp100(LocalSliderCurve(read("LocalShadows2012")))
            a.Whites = Clamp100(read("LocalWhites2012") * 100.0)
            a.Blacks = Clamp100(read("LocalBlacks2012") * 100.0)
            ' Gesenkte Klarheit ist in der Maske schwächer als global: -1 wirkt wie -67.
            Dim clarity = read("LocalClarity2012")
            a.Clarity = Clamp100(If(clarity < 0, clarity * (80.0 + 13.0 * clarity), LocalSliderCurve(clarity)))
            a.[Structure] = Clamp100(read("LocalTexture") * 100.0)
            a.Haze = Clamp100(-read("LocalDehaze") * 127.0)
            ' Eine neue Ebene: hinzugefuegter Dunst bekommt die aktuelle Fassung.
            a.HazeModel = ImageAdjustments.HazeModelAfter(0, 0, a.Haze)
            ' Ebenso Klarheit und Struktur an Raendern zur Transparenz.
            a.TransparentEdgeModel = If(a.TransparentEdgeMatters(), ImageAdjustments.CurrentTransparentEdgeModel, 0)
            ' Und die Struktur ihre aktuelle Fassung.
            a.StructureVersion = If(a.StructureMatters(), ImageAdjustments.CurrentStructureVersion, 0)
            ' Gehobene Sättigung setzt sanft ein: 0,25 wirkt wie 9, 0,5 wie 20, 1 wie 57.
            Dim saturation = read("LocalSaturation")
            a.Saturation = Clamp100(If(saturation > 0, 57.0 * Math.Pow(saturation, 1.4), saturation * 100.0))
            ' Eine neue Ebene: ihre Saettigung bekommt die aktuelle Fassung; hat das Bild selbst welche,
            ' gilt beim Rechnen dessen Fassung.
            a.SaturationVersion = If(a.SaturationMatters(), ImageAdjustments.CurrentSaturationVersion, 0)
            ' In mired, wie unser relativer Temperaturregler; der endet bei 100.
            Dim temperature = read("LocalTemperature")
            a.Temperature = Clamp100(temperature * If(temperature < 0, 150.0, 157.0 - 43.0 * temperature))
            Dim tint = read("LocalTint")
            a.Tint = Clamp100(tint * If(tint < 0, 62.0, 50.0))
            Dim tSat = read("LocalToningSaturation")
            If tSat > 0 Then
                a.ColorGradeGlobalHue = Clamp(CorrSetting(chunk, "LocalToningHue", 0), 0, 360)
                a.ColorGradeGlobalSaturation = Clamp(tSat * 100.0, 0, 100)
            End If
            Return a
        End Function

        Friend Shared Function HasAnyLocalEffect(a As ImageAdjustments) As Boolean
            Return a IsNot Nothing AndAlso (a.Exposure <> 0 OrElse a.Contrast <> 0 OrElse a.Highlights <> 0 OrElse
                a.ShadowsLevel <> 0 OrElse a.Whites <> 0 OrElse a.Blacks <> 0 OrElse a.Clarity <> 0 OrElse
                a.Haze <> 0 OrElse a.Saturation <> 0 OrElse a.Temperature <> 0 OrElse a.Tint <> 0 OrElse
                a.[Structure] <> 0 OrElse a.ColorGradeGlobalSaturation <> 0)
        End Function

        ''' <summary>Die lokalen Korrekturen (Masken) eines XMP-Textes, die sich abbilden lassen.
        ''' Gelesen werden die alten Behälter und die Maskengruppe neuerer Erzeuger; eine Korrektur
        ''' mit einem Teil ohne Gegenstück fällt als Ganzes weg (XmpMaskService).</summary>
        Public Shared Function ParseLocalCorrections(xmpText As String) As List(Of LocalCorrectionSpec)
            Return XmpMaskService.Parse(xmpText).Corrections
        End Function

    End Class

End Namespace
