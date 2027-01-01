Imports System
Imports System.Buffers
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.Globalization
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

' Das Rezept und seine Wertelisten: ImageAdjustments traegt jede Einstellung eines Bildes,
' BakedOperation vermerkt die Vorgaenge, die sich nicht als Regler ausdruecken lassen.
' Beides lag bis 2026-08-06 im Kopf von ImageProcessor.vb und teilt keinen Zustand mit dem
' Prozessor. Wer hier ein Feld ergaenzt, prueft BuildAdjustmentsFromFields und die
' Rezeptpruefungen der Diagnose mit.
' Verwandte Modelle: ImageAnnotationModels.vb (Objekte) und ImageMaskModels.vb (Masken).
Namespace Services

    Public Enum ResizeInterpolationMode
        Nearest
        Bilinear
        Bicubic
    End Enum

    ''' <summary>Womit das Helligkeitsrauschen weggerechnet wird.
    '''
    ''' DIE REIHENFOLGE IST DER GESPEICHERTE WERT: die Zahlen stehen so in jedem Rezept, das je
    ''' geschrieben wurde. Ein neues Verfahren kommt deshalb HINTEN dazu, nie dazwischen - sonst
    ''' rechnete jede alte Datei ab dem naechsten Oeffnen mit einem anderen Filter.</summary>
    Public Enum NoiseReductionMethod
        Gaussian = 0
        Median = 1
        ''' <summary>Fuehrungsfilter: glaettet nur, wo die Umgebung flach ist. Vorgabe seit dem
        ''' 2026-09-10, siehe ImageProcessorFilters.ApplyGuidedNoiseReduction. Die beiden aelteren
        ''' Wege bleiben waehlbar und rechnen unveraendert weiter.</summary>
        Guided = 2
        ''' <summary>Derselbe Fuehrungsfilter, aber die Schwelle richtet sich nach dem Rauschen, das
        ''' im Bild bei der jeweiligen Helligkeit tatsaechlich steht. Siehe
        ''' ImageProcessorFilters.EstimateNoiseProfile.</summary>
        AdaptiveGuided = 3
    End Enum

    ''' <summary>Womit geschaerft wird. DIE REIHENFOLGE IST DER GESPEICHERTE WERT, wie beim
    ''' Entrauschen: Neues kommt hinten dazu.</summary>
    Public Enum SharpenMethod
        ''' <summary>Unschaerfemaske: Bild minus Weichzeichnung, verstaerkt aufaddiert. Die Vorgabe,
        ''' weil jedes Rezept vor dem Feld und jedes XMP-Preset so gerechnet wurde.</summary>
        UnsharpMask = 0
        ''' <summary>Richardson-Lucy auf der Helligkeit: rechnet die Unschaerfe zurueck, statt
        ''' Kanten zu ueberzeichnen. Siehe ImageProcessorFilters.ApplyDeconvolutionSharpening.</summary>
        Deconvolution = 1
        ''' <summary>Hochpass, ueber das Bild gemischt wie mit "Lineares Licht": die Helligkeit minus
        ''' ihre sehr kleine Weichzeichnung, doppelt aufaddiert. Hebt die feinste Zeichnung, ohne
        ''' Formung und ohne Eichung. Siehe ImageProcessor.ApplyHighPassSharpening.</summary>
        HighPass = 2
    End Enum

    ''' <summary>Die Objektabbildung eines Rezepts in ihrer einfachsten Form: Mittelpunkt auf
    ''' Mittelpunkt, Massstab je Achse, ein Drehwinkel und die beiden Spiegelungen. Mehr braucht
    ''' sie nicht, denn alles, was ein Objekt mitmacht - Beschnitt, Vierteldrehung, Spiegelung,
    ''' Ausrichten, Groesse, Leinwand -, ist zusammen genommen eine affine Abbildung.
    '''
    ''' Sie wird am HINWEG abgelesen (ImageProcessor.TryAnnotationOutputMapping) und liefert damit
    ''' den Rueckweg, ohne ihn ein zweites Mal zu schreiben.</summary>
    Public Class AnnotationMapping
        ' Die Abbildung als Matrix: (x, y) wird zu (M11*x + M12*y + TX, M21*x + M22*y + TY).
        ' Bewusst NICHT als Massstab, Winkel und Spiegelungen zerlegt - eine solche Zerlegung
        ' muesste die Reihenfolge der Stufen erraten, und genau daran waere sie falsch geworden.
        Public Property M11 As Double = 1
        Public Property M12 As Double = 0
        Public Property M21 As Double = 0
        Public Property M22 As Double = 1
        Public Property TX As Double
        Public Property TY As Double

        ''' <summary>Die Laenge, auf die eine waagerechte Strecke der Quelle abgebildet wird.</summary>
        Public ReadOnly Property ScaleX As Double
            Get
                Return Math.Sqrt(M11 * M11 + M21 * M21)
            End Get
        End Property

        ''' <summary>Dasselbe fuer eine senkrechte Strecke.</summary>
        Public ReadOnly Property ScaleY As Double
            Get
                Return Math.Sqrt(M12 * M12 + M22 * M22)
            End Get
        End Property

        Public Function SourcePointToOutput(x As Double, y As Double) As (X As Double, Y As Double)
            Return (M11 * x + M12 * y + TX, M21 * x + M22 * y + TY)
        End Function

        Public Function OutputPointToSource(x As Double, y As Double) As (X As Double, Y As Double)
            Dim determinant = M11 * M22 - M12 * M21
            If Math.Abs(determinant) < 0.000000001 Then Return (0, 0)
            Dim dx = x - TX, dy = y - TY
            Return ((M22 * dx - M12 * dy) / determinant, (M11 * dy - M21 * dx) / determinant)
        End Function

        Public ReadOnly Property IsInvertible As Boolean
            Get
                Return Math.Abs(M11 * M22 - M12 * M21) >= 0.000000001
            End Get
        End Property
    End Class

    ''' <summary>Die Felder, die eine NEUERE Fassung in einem verschachtelten Teil des Rezepts
    ''' abgelegt hat (Maske, Bestandteil, Ebene, Objekt, Gruppe, Licht, Verzerrung, Strich, Punkt,
    ''' Geometrieschritt, gebackener Vorgang). Jeder dieser Typen traegt sie wie
    ''' <see cref="ImageAdjustments.UnknownFields"/> als <c>JsonExtensionData</c>: beim Lesen landet
    ''' dort, was dieser Stand nicht kennt, beim Schreiben geht es unveraendert zurueck. Ohne sie
    ''' loeschte schon ein Stern auf diesem Rechner, was die neuere Fassung dort abgelegt hat.
    '''
    ''' Jedes Clone traegt sie mit (<see cref="CopyOf"/>): Rueckgaengig, Wiederholen, die
    ''' Editor-Sitzung und das Speichern laufen alle ueber Clone. Ein leeres Woerterbuch ist
    ''' Nothing; dann schreibt der Serialisierer nichts, und die Datei bleibt bytegleich zu vorher.</summary>
    Friend NotInheritable Class RecipeUnknownFields
        Private Sub New()
        End Sub

        Friend Shared Function CopyOf(source As Dictionary(Of String, System.Text.Json.JsonElement)) As Dictionary(Of String, System.Text.Json.JsonElement)
            If source Is Nothing OrElse source.Count = 0 Then Return Nothing
            Return New Dictionary(Of String, System.Text.Json.JsonElement)(source, StringComparer.Ordinal)
        End Function

        Friend Shared Function HasAny(source As Dictionary(Of String, System.Text.Json.JsonElement)) As Boolean
            Return source IsNot Nothing AndAlso source.Count > 0
        End Function
    End Class

    ''' <summary>Ein bestätigter, nicht-destruktiver Schritt der Bildgeometrie. Anders als die
    ''' früheren globalen Regler behält die Liste ihre zeitliche Reihenfolge bei.</summary>
    Public Class GeometryOperation
        Public Property Kind As String = ""
        Public Property Adjustments As ImageAdjustments = Nothing

        ''' <summary>Der Winkel, mit dem dieser Schritt zu einem Zuschnitt MIT Winkel gehoert
        ''' (XmpPresetService.CropSteps); 0 bei jeder anderen Begradigung. An den uebrigen Werten ist sie
        ''' von einer eigenen auf erweiterter Leinwand nicht zu unterscheiden. Der Vermerk gilt nur,
        ''' solange StraightenDegrees noch dieser Winkel ist: wer ihn aendert, hat seine eigene
        ''' (<see cref="StraightensCrop"/>). Auf das Bild wirkt er nicht.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property CropStraightenDegrees As Single = 0

        ''' <summary>Gehoert die Begradigung dieses Schritts zu einem Zuschnitt und verschwindet mit ihm?</summary>
        Public Function StraightensCrop() As Boolean
            Return CropStraightenDegrees <> 0 AndAlso Adjustments IsNot Nothing AndAlso
                   Math.Abs(Adjustments.StraightenDegrees - CropStraightenDegrees) < 0.0001F
        End Function

        ''' <summary>Derselbe Vermerk fuer eine Begradigung, die "Ausrichten und Perspektive" beim Laden
        ''' einer XMP angelegt hat (XmpPresetService.TransformSteps).</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property LoadedStraightenDegrees As Single = 0

        ''' <summary>Hat das Laden einer XMP diese Perspektive angelegt? Ein Perspektivschritt wird nach
        ''' dem Anlegen nicht mehr geaendert, der Vermerk braucht deshalb keinen Vergleichswert.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property LoadedPerspective As Boolean = False

        ''' <summary>Kam dieser Schritt aus einer XMP, und ist er noch, wie sie ihn angelegt hat?</summary>
        Public Function IsLoadedTransform() As Boolean
            Return LoadedPerspective OrElse
                   (LoadedStraightenDegrees <> 0 AndAlso Adjustments IsNot Nothing AndAlso
                    Math.Abs(Adjustments.StraightenDegrees - LoadedStraightenDegrees) < 0.0001F)
        End Function

        ''' <summary>Hat das Laden einer XMP diesen Zuschnitt angelegt (XmpPresetService.CropSteps)? Vor ihn
        ''' gehoert "Ausrichten und Perspektive" einer Datei, hinter einen eigenen dagegen.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property LoadedCrop As Boolean = False

        ''' <summary>Felder einer neueren Fassung am Schritt selbst, neben Art und Werten (siehe
        ''' <see cref="RecipeUnknownFields"/>). Die unbekannten Felder IN den Werten des Schritts
        ''' traegt <see cref="ImageAdjustments.UnknownFields"/> der Schritt-Werte.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Function Clone() As GeometryOperation
            ' Ein Geometrieschritt braucht nie das gesamte Rezept (Masken, Objekte, Pixelregler
            ' usw.). Das war beim Legacy-Umbau versehentlich anders und vervielfachte sowohl den
            ' Speicher als auch jede Rezeptdatei pro Schritt.
            '
            ' EINE UNBEKANNTE ART IST DIE AUSNAHME: bei ihr wissen wir nicht, welche Felder sie
            ' braucht, also bleiben ALLE erhalten. Sonst kaeme ein Rezept aus einer neueren Fassung
            ' hier durch und verloere die Werte seines Schritts - der Name stuende noch da, die
            ' Zahlen dahinter waeren weg. Das ist die teurere, aber die einzige verlustfreie Wahl,
            ' und sie trifft nur Schritte, die diese Fassung ohnehin nicht ausfuehrt.
            Return New GeometryOperation With {.Kind = Kind, .Adjustments = CloneGeometryAdjustmentsForRecipe(Kind, Adjustments),
                                               .CropStraightenDegrees = CropStraightenDegrees,
                                               .LoadedStraightenDegrees = LoadedStraightenDegrees, .LoadedPerspective = LoadedPerspective,
                                               .LoadedCrop = LoadedCrop,
                                               .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)}
        End Function

        ''' <summary>Die Abschrift fuer das REZEPT: bei bekannter Art die Felder dieser Art, bei
        ''' unbekannter alles. Getrennt von <see cref="CloneGeometryAdjustments"/>, weil deren
        ''' Aufrufer das Gegenteil brauchen - der Objektdurchlauf etwa bildet Objekte durch die
        ''' Geometriefelder ab und darf die Werte einer Art, die er nicht kennt, NICHT anwenden.
        '''
        ''' AUCH BEI BEKANNTER ART GEHEN DIE UNBEKANNTEN FELDER MIT: legt eine neuere Fassung in
        ''' einem Schritt "crop" ein Feld ab, das dieser Stand nicht kennt, steht es in den
        ''' UnknownFields der Schritt-Werte und muss Rueckgaengig, Editor und Speichern ueberleben.
        ''' Bewusst nicht in <see cref="CloneGeometryAdjustments"/>: dort kommen auch ganze Rezepte
        ''' und Vorlagen herein (Bildgroesse aus einer Vorlage), deren unbekannte Felder der
        ''' OBERSTEN Ebene nicht in einen Schritt gehoeren.</summary>
        Public Shared Function CloneGeometryAdjustmentsForRecipe(kind As String, source As ImageAdjustments) As ImageAdjustments
            If source Is Nothing Then Return Nothing
            If Not IsKnownGeometryKind(kind) Then Return source.Clone()
            Dim result = CloneGeometryAdjustments(kind, source)
            result.UnknownFields = RecipeUnknownFields.CopyOf(source.UnknownFields)
            Return result
        End Function

        ''' <summary>Kennt diese Fassung die Schrittart? Wer hier eine neue vergisst, verliert
        ''' nichts: sie wird dann vollstaendig abgeschrieben statt feldweise - groesser, aber nie
        ''' falsch. Die Liste steht bewusst neben dem Select in
        ''' <see cref="CloneGeometryAdjustments"/>; beide zusammen zu lesen ist die Probe.</summary>
        Public Shared Function IsKnownGeometryKind(kind As String) As Boolean
            Select Case If(kind, "").Trim().ToLowerInvariant()
                Case "crop", "transform", "perspective", "warp", "resize", "canvas"
                    Return True
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>Kopiert ausschließlich Felder, die der jeweilige Geometriezweig tatsächlich
        ''' auswertet. Fehlende Werte bleiben beim JSON-Laden bei ihren neutralen Defaults.</summary>
        Public Shared Function CloneGeometryAdjustments(kind As String, source As ImageAdjustments) As ImageAdjustments
            If source Is Nothing Then Return Nothing
            Dim result As New ImageAdjustments()
            Select Case If(kind, "").Trim().ToLowerInvariant()
                Case "crop"
                    result.CropLeftPercent = source.CropLeftPercent : result.CropTopPercent = source.CropTopPercent
                    result.CropRightPercent = source.CropRightPercent : result.CropBottomPercent = source.CropBottomPercent
                Case "transform"
                    result.RotationDegrees = source.RotationDegrees : result.StraightenDegrees = source.StraightenDegrees
                    result.StraightenExpandCanvas = source.StraightenExpandCanvas
                    result.StraightenAutoCrop = source.StraightenAutoCrop
                    result.FlipHorizontal = source.FlipHorizontal : result.FlipVertical = source.FlipVertical
                Case "perspective"
                    CopyPerspective(source, result)
                Case "warp"
                    result.ImageWarp = source.ImageWarp?.Clone()
                Case "resize"
                    result.ResizeWidth = source.ResizeWidth : result.ResizeHeight = source.ResizeHeight
                    result.ResizeScalePercent = source.ResizeScalePercent : result.ResizeFitInsideBox = source.ResizeFitInsideBox
                    result.ResizeRotateBox = source.ResizeRotateBox
                    result.LockResizeAspect = source.LockResizeAspect : result.NoResizeUpscale = source.NoResizeUpscale
                    result.ResizeInterpolation = source.ResizeInterpolation
                Case "canvas"
                    result.CanvasWidth = source.CanvasWidth : result.CanvasHeight = source.CanvasHeight
                    result.CanvasAnchor = source.CanvasAnchor : result.CanvasBackgroundColor = source.CanvasBackgroundColor
                    ' Eine unbekannte Art bekommt kein einziges Feld. Hier stand frueher der
                    ' Sammelfall "legacy", der alle Geometriefelder auf einmal mitnahm; ein Schritt
                    ' traegt heute genau eine Sache.
            End Select
            Return result
        End Function

        Private Shared Sub CopyPerspective(source As ImageAdjustments, target As ImageAdjustments)
            target.PerspectiveHorizontal = source.PerspectiveHorizontal : target.PerspectiveVertical = source.PerspectiveVertical
            target.PerspectiveAspect = source.PerspectiveAspect : target.PerspectiveScale = source.PerspectiveScale
            target.PerspectiveCorner0X = source.PerspectiveCorner0X : target.PerspectiveCorner0Y = source.PerspectiveCorner0Y
            target.PerspectiveCorner1X = source.PerspectiveCorner1X : target.PerspectiveCorner1Y = source.PerspectiveCorner1Y
            target.PerspectiveCorner2X = source.PerspectiveCorner2X : target.PerspectiveCorner2Y = source.PerspectiveCorner2Y
            target.PerspectiveCorner3X = source.PerspectiveCorner3X : target.PerspectiveCorner3Y = source.PerspectiveCorner3Y
        End Sub
    End Class

    ''' <summary>Wie eine dunkelnde Vignette auf die Pixel wirkt (angelehnt an Adobes
    ''' PostCropVignetteStyle). ColorPriority = 0 ist bewusst der erste Wert: es ist das bisherige
    ''' Verhalten (multiplikatives Abdunkeln, Farbton bleibt), damit ein fehlendes Feld in alten
    ''' .fpx-Projekten und der Enum-Standard exakt das ergeben, was vorher gerechnet wurde.</summary>
    Public Enum VignetteStyle
        ColorPriority
        HighlightPriority
        PaintOverlay
    End Enum



    ''' <summary>Ein Vorgang, der in die PIXEL gerechnet wurde und sich nicht als Regler ausdruecken
    ''' laesst: das Objektentfernen und das Hochskalieren. Ein Entrauschen ("denoise") steht hier nur
    ''' noch in Rezepten aus der Zeit der 8-Bit-Modelle; es laeuft nicht mehr und wird bei einer RAW
    ''' beim Lesen zur Einstellung der RAW-Stufe (DenoiseModelService.MigrateLegacyRecipe).
    '''
    ''' WOZU: bei einer .fpx stecken solche Pixel im Buendel und ueberleben. Bei einem RAW oder PSD
    ''' liegt daneben nur das Rezept, und die Pixel entstehen bei jedem Oeffnen neu aus den
    ''' Sensordaten - ohne diesen Vermerk waere der Vorgang beim naechsten Oeffnen spurlos weg, und
    ''' zwar ohne Hinweis. Der Vermerk sagt, WAS getan wurde, damit der Editor es beim Oeffnen
    ''' anbieten kann.
    '''
    ''' DIE FALLE, DIE DEN ENTWURF ENTSCHEIDET: derselbe Vermerk bedeutet zweierlei. Bei einer .fpx
    ''' heisst er "steckt in diesen Pixeln", bei einem frisch entwickelten RAW "waere noch
    ''' anzuwenden". Deshalb steht neben der Liste das Feld
    ''' <see cref="ImageAdjustments.BakedOperationsApplied"/>, und es wird NICHT vom Editor gesetzt,
    ''' sondern von dem, der schreibt: wer Pixel mitschreibt, setzt es wahr, wer nur ein Rezept
    ''' schreibt, setzt es falsch. Sonst behauptet das Rezept frueher oder spaeter etwas, das im
    ''' Bild nicht steht.</summary>
    Public Class BakedOperation
        ''' <summary>"denoise", "objectremoval" oder "upscale". Ein unbekannter Wert wird beim
        ''' Nachziehen uebersprungen - eine aeltere Programmfassung soll an einem neuen Vorgang nicht
        ''' scheitern, sondern ihn liegen lassen.</summary>
        Public Property Kind As String = ""

        ''' <summary>Nur beim Hochskalieren: der Schluessel des Modells (siehe
        ''' UpscaleModelService.KnownModels). Er entscheidet ueber den Massstab UND die Zeichnung,
        ''' gehoert also zum Auftrag. Fehlt das Modell beim Nachziehen, bleibt das Bild in seiner
        ''' Groesse - lieber unveraendert als in einer anderen Groesse als beim ersten Mal.</summary>
        Public Property UpscaleModel As String = ""

        ''' <summary>Nur beim alten Entrauschen: "quality" oder "fast". Wird nur noch gelesen, fuer
        ''' die Umstellung alter Rezepte.</summary>
        Public Property DenoiseModel As String = ""

        ''' <summary>Nur beim alten Entrauschen: die Staerke, 0 bis 100. Sie geht bei der Umstellung
        ''' in ImageAdjustments.RawModelDenoiseStrength ueber.</summary>
        Public Property DenoiseStrength As Single = 100

        ''' <summary>Nur beim Objektentfernen: WAS entfernt wurde. Ohne die Maske ist der Vorgang
        ''' nicht wiederholbar - sie ist der ganze Auftrag. Es ist derselbe Maskentyp wie im
        ''' uebrigen Rezept, wird also mitgeschrieben und gelesen wie jede andere Maske.</summary>
        Public Property Mask As ImageMask = Nothing

        ''' <summary>Nur in der laufenden Sitzung: der Vorgang wurde beim Anwenden des Rezepts
        ''' versucht, fiel aus und steckt NICHT im Arbeitsbild. Der Editor fragt damit vor dem
        ''' Ersetzen des Originals. Am Vorgang selbst, damit Rueckgaengig, Zuruecksetzen und
        ''' Bildwechsel den Vermerk von allein mitnehmen. Steht nie in einer Datei: beim naechsten
        ''' Oeffnen wird der Vorgang neu angeboten.</summary>
        <JsonIgnore>
        Public Property MissingInPixels As Boolean = False

        ''' <summary>Steckt der Vorgang im Arbeitsbild, obwohl daneben noch anderes offen ist
        ''' (BakedOperationsApplied falsch)? Dann ist er nicht offen: er wird weder noch einmal gerechnet
        ''' noch als fehlend gemeldet. Der Editor setzt es an einem Schritt, den der Nutzer selbst
        ''' ausfuehrt, und ein Projekt, das sein Arbeitsbild mittraegt, schreibt es an allem, was gelang.
        ''' Ohne Bildpunkte daneben gilt es nicht (<see cref="ImageAdjustments.MarkBakedOperationsOpen"/>).
        ''' In der Datei steht es nur, wenn es wahr ist.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property InWorkingImage As Boolean = False

        ''' <summary>Felder einer neueren Fassung (siehe <see cref="RecipeUnknownFields"/>).</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Function Clone() As BakedOperation
            Return New BakedOperation With {
                .Kind = Kind, .DenoiseModel = DenoiseModel, .DenoiseStrength = DenoiseStrength,
                .UpscaleModel = UpscaleModel, .MissingInPixels = MissingInPixels, .InWorkingImage = InWorkingImage,
                .Mask = If(Mask Is Nothing, Nothing, Mask.Clone()),
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)
            }
        End Function

        Public Const KindDenoise As String = "denoise"
        Public Const KindObjectRemoval As String = "objectremoval"
        Public Const KindUpscale As String = "upscale"
    End Class

    Public Class ImageAdjustments
        Implements System.Text.Json.Serialization.IJsonOnDeserialized

        ''' <summary>Felder, die eine AELTERE Fassung schrieb und die heute bewusst wegfallen. Sie
        ''' sind keine unbekannten Felder einer neueren Fassung und duerfen deshalb nicht in
        ''' UnknownFields landen, sonst schriebe jedes Speichern sie fuer immer zurueck.
        ''' Jedes Feld, das ImageAdjustments je geschrieben hat und heute nicht mehr traegt, gehoert
        ''' hierher; sonst hebt schon ein altes Rezept die Datei auf die Schwelle
        ''' (RawSidecarService.FloorFormatVersion), und aeltere Fassungen saehen es unbearbeitet.
        ''' ToneModel: es gibt nur noch eine Rechnung der Tonregler (FpxService.NormalizeLoadedAdjustments).
        ''' FarbrauschGrobSkala: heute ColorNoiseCoarseScale. Border*: fruehere Rahmenfelder.
        ''' SplitToning*: heute die Farbgradierung. DefringeModel, DefringePurpleAmount, -HueLo,
        ''' -HueHi: ein Farbtonband als zweite Fassung von Farbsaum entfernen, nur kurz ausgeliefert;
        ''' es gilt wieder allein der Schalter DefringePurple.</summary>
        Friend Shared ReadOnly RetiredFieldNames As String() = {
            "ToneModel", "FarbrauschGrobSkala",
            "BorderSize", "BorderColor", "BorderCornerRadius", "BorderEffect",
            "SplitToningBalance", "SplitToningHighlightHue", "SplitToningHighlightSaturation",
            "SplitToningShadowHue", "SplitToningShadowSaturation",
            "DefringeModel", "DefringePurpleAmount", "DefringePurpleHueLo", "DefringePurpleHueHi"}

        ''' <summary>Nach dem Lesen jeder Instanz, auch der verschachtelten in Maskenebenen und
        ''' Objekten: die Toenung aus ihrer Form in der Datei (<see cref="TintInFile"/>) und
        ''' ausgemusterte Felder aus UnknownFields nehmen. Erst hier, weil das Weissabgleichsmodell
        ''' hinter der Toenung stehen kann.</summary>
        Private Sub OnDeserialized() Implements System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized
            Tint = TintInFileForm(Tint)
            If UnknownFields Is Nothing Then Return
            For Each name In RetiredFieldNames
                UnknownFields.Remove(name)
            Next
            If UnknownFields.Count = 0 Then UnknownFields = Nothing
        End Sub

        ''' <summary>Die eingebauten Filter, in der Reihenfolge, in der sie im Editor stehen. "Keine" ist
        ''' der neutrale Eintrag. Einzige Quelle der Namen: sie sind gleichzeitig die Schlüssel, auf die
        ''' ImageProcessor.ApplyFilterPreset schaltet, und werden im Editor UND in der Stapelverarbeitung
        ''' der Galerie angeboten. Die Mehrregler-Looks werden dort als normale Reglerwerte erzeugt,
        ''' nicht als Farbmatrix.</summary>
        Public Shared ReadOnly FilterPresetNames As String() = {
            "Keine", "Eisglanz", "Bonbon", "Sommerstaub", "Mondsilber", "Kaffeehaus",
            "Cremeweiß", "Jahrmarkt", "Lagune", "Wüstenlicht", "Kornfilm", "Zeitlos",
            "Asphalt", "Laufsteg", "Fernweh", "Jeansblau", "Flüsterkneipe", "Kohle",
            "Herbstlaub", "Kraftvoll", "Kaminfeuer", "Hochsommer", "Tiefsee", "Wetterleuchten",
            "S/W", "Warm", "Kühl", "Sepia", "Matt", "Cross", "Dramatisch",
            "Weich", "Noir", "Duoton", "VHS", "Alt"
        }

        ''' <summary>Die eingebauten Mehrregler-Looks, in der Reihenfolge der Filterliste.</summary>
        Public Shared ReadOnly BuiltInLookNames As String() = {
            "Eisglanz", "Bonbon", "Sommerstaub", "Mondsilber", "Kaffeehaus",
            "Cremeweiß", "Jahrmarkt", "Lagune", "Wüstenlicht", "Kornfilm", "Zeitlos",
            "Asphalt", "Laufsteg", "Fernweh", "Jeansblau", "Flüsterkneipe", "Kohle",
            "Herbstlaub", "Kraftvoll", "Kaminfeuer", "Hochsommer", "Tiefsee", "Wetterleuchten"
        }

        ''' <summary>True für einen der eingebauten Mehrregler-Looks.</summary>
        Public Shared Function IsBuiltInLook(name As String) As Boolean
            Return Array.IndexOf(BuiltInLookNames, If(name, "").Trim()) >= 0
        End Function

        ''' <summary>Die Looks, die das Bild in Graustufen umwandeln. Ihr Name steht im Filterplatz,
        ''' die Punktkette rechnet dafür dieselbe Matrix wie beim Filter S/W, und zwar immer voll:
        ''' die Stärke mischt nur die Regler des Looks. Die Luminanz der Farbbänder ist hier die
        ''' Graumischung, sie läuft vor der Matrix und greift deshalb noch am farbigen Pixel.</summary>
        Public Shared Function IsMonochromeLook(name As String) As Boolean
            Select Case If(name, "").Trim()
                Case "Mondsilber", "Cremeweiß"
                    Return True
            End Select
            Return False
        End Function

        Private Shared Function ScaleLookCurve(points As String, strength As Single) As String
            If String.IsNullOrWhiteSpace(points) Then Return points
            Dim scaled As New List(Of String)()
            For Each point In points.Split(";"c)
                Dim pair = point.Split(","c)
                If pair.Length <> 2 Then Return points
                Dim x As Integer
                Dim y As Integer
                If Not Integer.TryParse(pair(0), NumberStyles.Integer, CultureInfo.InvariantCulture, x) OrElse
                   Not Integer.TryParse(pair(1), NumberStyles.Integer, CultureInfo.InvariantCulture, y) Then Return points
                Dim mixedY = CInt(Math.Round(x + (y - x) * strength, MidpointRounding.AwayFromZero))
                scaled.Add(x.ToString(CultureInfo.InvariantCulture) & "," & mixedY.ToString(CultureInfo.InvariantCulture))
            Next
            Return String.Join(";", scaled)
        End Function

        ''' <summary>Die Reglerstellungen der eingebauten Looks bei voller Stärke. Eigene Stellungen:
        ''' angelehnt an verbreitete Bildstile, aber gerundet, verschoben, mit weniger Farbbändern und
        ''' eigenen, einfacheren Kurven statt übernommener Werte. Wie nah sie ihrem Vorbild kommen,
        ''' misst FerrumBuild/FerrumPix/Diagnostics/Lookmessung.
        ''' Einheiten wie im Rezept: Belichtung in 1/25 Blende, Farbton der Bänder in Grad, Vignette
        ''' positiv = dunklerer Rand, Dunst negativ = mehr Klarheit in der Ferne.</summary>
        Private Shared Function BuiltInLookValues(name As String) As ImageAdjustments
            Select Case If(name, "").Trim()
                Case "Eisglanz"
                    ' Matt und kühl: offene Tiefen, angehobenes Schwarz, Grün und Violett stark zurück.
                    Return New ImageAdjustments With {
                        .Contrast = 8, .Highlights = -32, .ShadowsLevel = 38, .Whites = -12, .Blacks = 22, .Clarity = -6,
                        .CalibrationRedHue = 18, .CalibrationRedSaturation = -12, .CalibrationBlueHue = -12,
                        .CalibrationBlueSaturation = 10, .CalibrationShadowTint = -6,
                        .RedSaturation = -18, .GreenHue = 8, .GreenSaturation = -55, .GreenLuminance = -12,
                        .AquaHue = 14, .AquaSaturation = -32, .AquaLuminance = -38, .BlueLuminance = -32,
                        .PurpleHue = 20, .PurpleSaturation = -55, .PurpleLuminance = 20,
                        .MagentaHue = 12, .MagentaSaturation = -24, .MagentaLuminance = 24,
                        .CurveRgbPoints = "0,16;40,33;96,94;136,130;200,210;255,252",
                        .CurveRedPoints = "0,0;50,34;110,138;210,224;255,255",
                        .CurveGreenPoints = "0,10;78,82;104,122;174,194;255,248",
                        .CurveBluePoints = "0,0;40,34;100,116;150,170;228,218;255,246"}
                Case "Bonbon"
                    ' Bunt und hell: Lichter weit zurück, Tiefen offen, Türkis und Magenta gedämpft.
                    Return New ImageAdjustments With {
                        .Contrast = 26, .Saturation = -4, .Highlights = -88, .ShadowsLevel = 66, .Whites = 32, .Blacks = -18,
                        .Haze = -26, .Vibrance = 36, .Clarity = 12,
                        .RedSaturation = 8, .YellowSaturation = 9, .YellowLuminance = -8, .GreenSaturation = 10,
                        .AquaHue = 26, .AquaSaturation = -52, .AquaLuminance = -13, .BlueSaturation = -20,
                        .PurpleHue = -8, .PurpleSaturation = -14, .PurpleLuminance = 10,
                        .MagentaSaturation = -45, .MagentaLuminance = 5,
                        .CurveRgbPoints = "0,0;32,33;128,138;224,234;255,255"}
                Case "Sommerstaub"
                    ' Staubig warm: Gelb, Grün und Türkis fast grau, warme Tönung über Tiefen und Lichtern.
                    ' Ohne festen Weißabgleich: eine Kelvinzahl im Look zog jedes Bild, das nicht unter
                    ' Kunstlicht entstand, ins Violette.
                    Return New ImageAdjustments With {
                        .Exposure = 7.5F, .Contrast = 15, .Saturation = 6, .Highlights = -56, .ShadowsLevel = -6,
                        .Whites = 5, .Blacks = -14, .Temperature = 4, .Tint = 4, .Haze = -3, .Vibrance = 40,
                        .CalibrationRedHue = 30, .CalibrationRedSaturation = 15, .CalibrationBlueSaturation = -35,
                        .CalibrationShadowTint = 15, .Vignette = 3, .Clarity = 22,
                        .OrangeHue = -5, .OrangeSaturation = -10, .OrangeLuminance = -8,
                        .YellowHue = -5, .YellowSaturation = -66, .YellowLuminance = 17,
                        .GreenHue = -19, .GreenSaturation = -58, .AquaSaturation = -74, .AquaLuminance = -17,
                        .BlueLuminance = -7, .PurpleSaturation = -38, .PurpleLuminance = 22,
                        .ColorGradeShadowHue = 22, .ColorGradeShadowSaturation = 34,
                        .ColorGradeHighlightHue = 43, .ColorGradeHighlightSaturation = 36,
                        .ColorGradeBalance = 35, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,0;32,30;128,136;224,231;255,255"}
                Case "Mondsilber"
                    ' Schwarzweiß, kräftig: Blau und Türkis hell, Tiefen bläulich, Lichter warm.
                    Return New ImageAdjustments With {
                        .Contrast = 44, .Highlights = -50, .ShadowsLevel = 46, .Whites = 3, .Blacks = -28, .Haze = -15,
                        .Vignette = 14, .Clarity = 26,
                        .OrangeLuminance = 5, .GreenLuminance = -8, .AquaLuminance = 28, .BlueLuminance = 34,
                        .PurpleLuminance = 24, .MagentaLuminance = 23,
                        .ColorGradeShadowHue = 228, .ColorGradeShadowSaturation = 38,
                        .ColorGradeHighlightHue = 56, .ColorGradeHighlightSaturation = 24, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,8;32,15;56,46;128,141;200,218;255,255"}
                Case "Kaffeehaus"
                    ' Warm gedämpft: Lichter weit zurück, Violett fast grau, runde Vignette.
                    Return New ImageAdjustments With {
                        .Exposure = 2, .Contrast = 36, .Saturation = -18, .Highlights = -88, .ShadowsLevel = 51,
                        .Whites = 6, .Blacks = -15, .Haze = -6, .Vibrance = 33, .Clarity = 10,
                        .Vignette = 18, .VignetteTransition = 20, .VignetteRoundness = -25, .VignetteFeather = 72,
                        .RedSaturation = 4, .OrangeSaturation = -6, .AquaHue = 37, .AquaSaturation = 9, .BlueHue = 4,
                        .PurpleSaturation = -62, .PurpleLuminance = -7, .MagentaHue = 20, .MagentaSaturation = -15,
                        .ColorGradeShadowHue = 150, .ColorGradeShadowSaturation = 7,
                        .ColorGradeHighlightHue = 38, .ColorGradeHighlightSaturation = 15, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,0;32,22;128,135;224,233;255,255"}
                Case "Cremeweiß"
                    ' Schwarzweiß, hart und warm getönt, mit Korn.
                    Return New ImageAdjustments With {
                        .Contrast = 56, .Highlights = -34, .ShadowsLevel = 29, .Whites = -12, .Blacks = -8, .Haze = -6,
                        .Clarity = 27, .Grain = 29, .GrainSize = 18, .GrainFrequency = 65,
                        .RedLuminance = 5, .OrangeLuminance = -9, .YellowLuminance = -9, .GreenLuminance = -27,
                        .AquaLuminance = -9, .BlueLuminance = -18, .MagentaLuminance = 27,
                        .ColorGradeHighlightHue = 52, .ColorGradeHighlightSaturation = 32, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,0;24,4;64,52;128,136;192,216;224,252;255,255"}
                Case "Jahrmarkt"
                    ' Rot und Orange satter, Tiefen offen, helle Weißtöne, weite Vignette.
                    Return New ImageAdjustments With {
                        .Contrast = 20, .Highlights = -20, .ShadowsLevel = 48, .Whites = 32, .Blacks = 13,
                        .Temperature = -24, .Tint = 9, .Vibrance = 10,
                        .Vignette = 18, .VignetteTransition = 5, .VignetteFeather = 95,
                        .RedSaturation = 20, .OrangeSaturation = 16, .BlueSaturation = -6, .BlueLuminance = -5}
                Case "Lagune"
                    ' Grün zum Türkis gedreht, Weiß weich abgefangen, kräftige Klarheit.
                    Return New ImageAdjustments With {
                        .Contrast = 32, .Saturation = 38, .Highlights = -29, .ShadowsLevel = 62, .Whites = -88, .Blacks = 40,
                        .Temperature = -64, .Tint = 12, .Haze = -4, .Vibrance = -30, .Clarity = 43,
                        .CalibrationGreenHue = 52, .CalibrationBlueSaturation = 6,
                        .RedLuminance = 10, .OrangeSaturation = -21, .GreenHue = -30, .GreenSaturation = -21,
                        .AquaHue = -20, .AquaSaturation = 14, .BlueSaturation = -8, .BlueLuminance = 8,
                        .PurpleHue = -10, .PurpleSaturation = -14, .MagentaSaturation = -10,
                        .ColorGradeHighlightHue = 50, .ColorGradeHighlightSaturation = 33, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,25;32,34;128,130;176,186;224,226;255,255"}
                Case "Wüstenlicht"
                    ' Wie Lagune gebaut, aber Gelb kräftig und Türkis zum Blau gedreht.
                    Return New ImageAdjustments With {
                        .Contrast = 28, .Saturation = 32, .Highlights = -26, .ShadowsLevel = 62, .Whites = -70, .Blacks = 40,
                        .Temperature = -64, .Tint = 12, .Haze = -5, .Vibrance = -28, .Clarity = 45,
                        .CalibrationGreenHue = 52, .CalibrationBlueHue = -58,
                        .RedSaturation = -11, .OrangeHue = 3, .OrangeSaturation = -29, .YellowHue = -14, .YellowSaturation = 88,
                        .GreenHue = -30, .GreenSaturation = -21, .AquaHue = 52, .AquaSaturation = 14,
                        .BlueSaturation = -17, .BlueLuminance = 10, .PurpleHue = -10, .PurpleSaturation = -14,
                        .ColorGradeShadowHue = 145, .ColorGradeShadowSaturation = 8,
                        .ColorGradeHighlightHue = 52, .ColorGradeHighlightSaturation = 30, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,25;32,34;128,131;176,190;224,228;255,255"}
                Case "Kornfilm"
                    ' Flach und verblasst: Schwarz angehoben, Lichter gedeckelt, feines Korn.
                    Return New ImageAdjustments With {
                        .Exposure = 3, .Contrast = -17, .Saturation = 10, .Highlights = -8, .ShadowsLevel = -3,
                        .Whites = -5, .Blacks = -11, .Haze = -4, .Vibrance = -13, .Clarity = 27,
                        .CalibrationRedHue = 4, .CalibrationRedSaturation = 15, .CalibrationGreenHue = 28,
                        .CalibrationGreenSaturation = -17, .CalibrationBlueHue = 20, .CalibrationShadowTint = 20,
                        .Vignette = 2, .Grain = 6, .GrainSize = 19, .GrainFrequency = 75,
                        .OrangeSaturation = -8, .GreenHue = 11, .GreenSaturation = -23, .BlueHue = -6,
                        .BlueSaturation = -10, .MagentaSaturation = -7,
                        .CurveRgbPoints = "0,30;32,42;80,76;128,134;192,192;240,224;255,255"}
                Case "Zeitlos"
                    ' Alter Abzug: Schwarz und Weiß gedeckelt, Grün entsättigt, warme Lichter, Vignette, Korn.
                    Return New ImageAdjustments With {
                        .Exposure = 1, .Contrast = 20, .Saturation = -12, .Highlights = -15, .ShadowsLevel = 8,
                        .Whites = 38, .Blacks = 8, .Haze = -10, .Vibrance = -40, .Vignette = 38, .Clarity = 19,
                        .Grain = 22, .GrainSize = 9, .GrainFrequency = 80,
                        .RedHue = -8, .RedSaturation = 20, .RedLuminance = 5, .OrangeLuminance = 5,
                        .YellowHue = -10, .YellowSaturation = 8, .GreenHue = 20, .GreenSaturation = -33,
                        .GreenLuminance = -5, .AquaSaturation = -13, .BlueSaturation = -9, .BlueLuminance = -9,
                        .PurpleSaturation = -18,
                        .ColorGradeShadowHue = 38, .ColorGradeShadowSaturation = 5,
                        .ColorGradeHighlightHue = 36, .ColorGradeHighlightSaturation = 23,
                        .ColorGradeBalance = -33, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,33;48,55;128,111;192,174;255,240"}
                Case "Asphalt"
                    ' Flach und gedeckt: Lichter weit zurück, Tiefen ganz offen, Schwarz matt, Grün,
                    ' Blau und Violett fast grau, Haut hell.
                    Return New ImageAdjustments With {
                        .Contrast = -60, .Saturation = -12, .Highlights = -95, .ShadowsLevel = 95, .Whites = 45,
                        .Blacks = -60, .Haze = -12, .Vibrance = -25, .Clarity = 4, .Vignette = 16,
                        .CalibrationRedHue = 32, .CalibrationRedSaturation = -8,
                        .RedHue = 10, .OrangeSaturation = -25, .OrangeLuminance = 44, .YellowHue = -28,
                        .YellowSaturation = 14, .YellowLuminance = -6,
                        .GreenHue = -48, .GreenSaturation = -74, .AquaHue = 44, .BlueHue = -12, .BlueSaturation = -76,
                        .BlueLuminance = -20, .PurpleHue = 12, .PurpleSaturation = -90, .PurpleLuminance = -8,
                        .ColorGradeShadowHue = 192, .ColorGradeShadowSaturation = 7,
                        .ColorGradeMidtoneHue = 42, .ColorGradeMidtoneSaturation = 6,
                        .ColorGradeHighlightHue = 57, .ColorGradeHighlightSaturation = 8,
                        .ColorGradeBalance = -9, .ColorGradeBlending = 45,
                        .CurveRgbPoints = "0,30;32,33;64,52;96,79;128,123;160,162;192,196;224,216;255,225",
                        .CurveRedPoints = "0,0;40,17;94,78;128,128;192,204;255,255",
                        .CurveGreenPoints = "0,0;37,23;94,78;128,128;192,204;255,255",
                        .CurveBluePoints = "0,0;37,23;94,78;128,128;192,204;255,255"}
                Case "Laufsteg"
                    ' Verblasst und kühl in den Tiefen: Schwarz angehoben, Gelb fast weg, Grün gedämpft.
                    Return New ImageAdjustments With {
                        .Contrast = 3, .Saturation = -26, .Highlights = -17, .ShadowsLevel = 26, .Whites = -12,
                        .Blacks = 22, .Haze = -3, .Vibrance = 32, .Clarity = -14,
                        .CalibrationRedHue = 6, .CalibrationGreenHue = 30, .CalibrationGreenSaturation = 12,
                        .CalibrationBlueHue = -10, .CalibrationShadowTint = -60,
                        .YellowHue = -16, .YellowSaturation = -60, .GreenHue = 5, .GreenSaturation = -40,
                        .GreenLuminance = 8, .AquaHue = 8, .AquaSaturation = -16, .BlueHue = -6, .BlueSaturation = -12,
                        .BlueLuminance = -22, .PurpleSaturation = -20, .MagentaSaturation = -22,
                        .ColorGradeShadowHue = 288, .ColorGradeShadowSaturation = 5,
                        .ColorGradeMidtoneHue = 35, .ColorGradeMidtoneSaturation = 16,
                        .ColorGradeHighlightHue = 112, .ColorGradeHighlightSaturation = 10,
                        .ColorGradeGlobalHue = 209, .ColorGradeGlobalSaturation = 4,
                        .ColorGradeBalance = -7, .ColorGradeBlending = 62,
                        .CurveRgbPoints = "0,37;32,47;64,62;96,99;128,133;160,168;192,201;224,224;255,243",
                        .CurveRedPoints = "0,0;50,32;128,128;214,228;255,255",
                        .CurveGreenPoints = "0,0;50,32;128,128;214,228;255,255",
                        .CurveBluePoints = "0,0;50,32;128,128;214,228;255,255"}
                Case "Fernweh"
                    ' Warm getönt bei leicht kühlem Weiß, Blau kräftig, Gelb und Grün zurück. Ohne feste
                    ' Kelvinzahl, wie bei Sommerstaub.
                    Return New ImageAdjustments With {
                        .Contrast = -20, .Saturation = -12, .Highlights = -16, .ShadowsLevel = 18, .Blacks = -12,
                        .Temperature = -40, .Tint = -12, .Vibrance = 30, .Clarity = -6,
                        .CalibrationRedHue = 45, .CalibrationRedSaturation = 30, .CalibrationGreenSaturation = -24,
                        .CalibrationBlueHue = -18, .CalibrationBlueSaturation = -50, .CalibrationShadowTint = 32,
                        .YellowSaturation = -45, .YellowLuminance = 24, .GreenHue = 22, .GreenSaturation = -54,
                        .AquaSaturation = -44, .BlueSaturation = 60, .BlueLuminance = 20,
                        .ColorGradeShadowHue = 25, .ColorGradeShadowSaturation = 12,
                        .ColorGradeHighlightHue = 45, .ColorGradeHighlightSaturation = 25,
                        .ColorGradeBalance = 18, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,12;64,60;128,136;192,206;255,242"}
                Case "Jeansblau"
                    ' Verwaschen: Lichter zurück, Schwarz hoch, Grün und Gelb fast grau, Tiefen blau.
                    ' Die Kanalkurven drücken die Tiefen in Rot und Grün und heben sie in Blau, das
                    ' gibt den Jeansstich; die Kalibrierung macht Blau satter.
                    Return New ImageAdjustments With {
                        .Contrast = -40, .Saturation = 25, .Highlights = -50, .ShadowsLevel = 45, .Whites = -28,
                        .Blacks = 32, .Vibrance = -28, .Clarity = -15,
                        .CalibrationRedHue = 22, .CalibrationRedSaturation = -10, .CalibrationGreenHue = -60,
                        .CalibrationGreenSaturation = 8, .CalibrationBlueHue = -10, .CalibrationBlueSaturation = 42,
                        .CalibrationShadowTint = 10,
                        .RedHue = -8, .RedSaturation = -12, .OrangeHue = -6, .OrangeSaturation = -35,
                        .OrangeLuminance = 5, .YellowHue = -6, .YellowSaturation = -65, .GreenHue = 10,
                        .GreenSaturation = -92, .GreenLuminance = 20, .AquaSaturation = -20, .BlueSaturation = -12,
                        .BlueLuminance = -8, .PurpleSaturation = -25, .MagentaSaturation = -20,
                        .ColorGradeShadowHue = 210, .ColorGradeShadowSaturation = 13,
                        .ColorGradeMidtoneHue = 36, .ColorGradeMidtoneSaturation = 9,
                        .ColorGradeHighlightHue = 38, .ColorGradeHighlightSaturation = 16,
                        .ColorGradeBalance = -18, .ColorGradeBlending = 80,
                        .CurveRgbPoints = "0,24;56,48;104,105;152,174;200,223;255,238",
                        .CurveRedPoints = "0,0;50,36;128,128;212,222;255,255",
                        .CurveGreenPoints = "0,0;50,32;128,128;214,228;255,255",
                        .CurveBluePoints = "0,12;56,34;128,128;204,226;255,255"}
                Case "Flüsterkneipe"
                    ' Fast schwarzweiß, nur Haut und Rot behalten etwas Farbe; weich, Tiefen offen.
                    Return New ImageAdjustments With {
                        .Contrast = -32, .Saturation = 10, .Highlights = -28, .ShadowsLevel = 58, .Whites = 12,
                        .Blacks = -16, .Haze = -12, .Vibrance = -30, .Clarity = -14,
                        .CalibrationShadowTint = 14,
                        .RedSaturation = -12, .OrangeSaturation = -30, .YellowSaturation = -70, .GreenSaturation = -85,
                        .AquaSaturation = -78, .BlueSaturation = -74, .PurpleSaturation = -80, .MagentaSaturation = -30,
                        .ColorGradeMidtoneHue = 40, .ColorGradeMidtoneSaturation = 9,
                        .ColorGradeHighlightHue = 45, .ColorGradeHighlightSaturation = 6, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,0;64,46;128,126;192,198;255,236"}
                Case "Kohle"
                    ' Dunkel und hart: Tiefen zu, Schwarz angehoben, alles außer Rot und Haut grau,
                    ' Tiefen blau getönt.
                    Return New ImageAdjustments With {
                        .Exposure = -4, .Contrast = 34, .Saturation = 15, .Highlights = -18, .ShadowsLevel = -42,
                        .Whites = -26, .Blacks = 42, .Temperature = 10, .Vibrance = 18, .Vignette = 20,
                        .RedSaturation = -22, .OrangeSaturation = -28, .YellowSaturation = -88,
                        .GreenSaturation = -90, .GreenLuminance = -20, .AquaSaturation = -90, .BlueSaturation = -90,
                        .PurpleSaturation = -88, .MagentaSaturation = -86,
                        .ColorGradeShadowHue = 228, .ColorGradeShadowSaturation = 15,
                        .ColorGradeHighlightHue = 85, .ColorGradeHighlightSaturation = 8,
                        .ColorGradeBalance = -60, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,0;80,66;160,158;255,255"}
                Case "Herbstlaub"
                    ' Orange und Gelb kräftig und zum Rot gedreht, Blau dunkler, Lichter zurück.
                    Return New ImageAdjustments With {
                        .Contrast = 12, .Highlights = -52, .ShadowsLevel = 18, .Blacks = 25, .Clarity = 6,
                        .CalibrationRedSaturation = -10, .CalibrationGreenHue = -12, .CalibrationBlueHue = -32,
                        .CalibrationBlueSaturation = 40,
                        .OrangeHue = -12, .OrangeSaturation = 20, .OrangeLuminance = 15,
                        .YellowHue = -20, .YellowSaturation = 14, .YellowLuminance = 20,
                        .GreenHue = -26, .GreenSaturation = -14, .AquaSaturation = -18, .BlueLuminance = -28,
                        .CurveRgbPoints = "0,6;48,34;128,130;200,208;255,255"}
                Case "Kraftvoll"
                    ' Viel Kontrast bei weit zurückgenommenen Lichtern, warme Töne heller, Blau gedämpft,
                    ' weiche Vignette.
                    Return New ImageAdjustments With {
                        .Contrast = 52, .Saturation = 18, .Highlights = -78, .ShadowsLevel = 22, .Whites = -28,
                        .Blacks = 10, .Vibrance = 12, .Vignette = 14, .VignetteTransition = 10, .VignetteFeather = 80,
                        .CalibrationGreenHue = -10, .CalibrationBlueHue = -15, .CalibrationBlueSaturation = -12,
                        .RedLuminance = 20, .OrangeSaturation = 10, .OrangeLuminance = 30,
                        .YellowSaturation = 12, .YellowLuminance = 36, .GreenSaturation = 20, .BlueSaturation = -30,
                        .CurveRgbPoints = "0,5;40,30;128,134;210,226;255,255"}
                Case "Kaminfeuer"
                    ' Warm über alles: Gelb und Grün zum Orange, warme Tönung, Lichter zurück.
                    Return New ImageAdjustments With {
                        .Contrast = 8, .Highlights = -50, .ShadowsLevel = 22, .Blacks = 26,
                        .CalibrationRedHue = 12, .CalibrationGreenHue = 15, .CalibrationBlueHue = -12,
                        .CalibrationBlueSaturation = 9,
                        .RedHue = -10, .OrangeHue = -15, .OrangeLuminance = 22, .YellowHue = -25, .YellowLuminance = 28,
                        .GreenHue = -25, .GreenLuminance = 24, .BlueLuminance = -28,
                        .ColorGradeShadowHue = 35, .ColorGradeShadowSaturation = 12,
                        .ColorGradeHighlightHue = 28, .ColorGradeHighlightSaturation = 28, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,6;48,36;128,128;200,210;255,255"}
                Case "Hochsommer"
                    ' Offene Tiefen, Weiß zurück, Grün dunkler und gedämpft, ein Hauch Grün in den Tiefen.
                    Return New ImageAdjustments With {
                        .Saturation = 5, .Highlights = -24, .ShadowsLevel = 35, .Whites = -28, .Blacks = 14, .Vibrance = 5,
                        .Vignette = 8,
                        .CalibrationRedHue = 6, .CalibrationRedSaturation = 6,
                        .CalibrationGreenHue = -12, .CalibrationGreenSaturation = 22, .CalibrationBlueHue = -12,
                        .CalibrationBlueSaturation = 10, .CalibrationShadowTint = 12,
                        .RedLuminance = 16, .OrangeSaturation = 12, .OrangeLuminance = -4, .YellowSaturation = -6,
                        .YellowLuminance = 10, .GreenHue = 12, .GreenSaturation = -38, .GreenLuminance = -34,
                        .ColorGradeShadowHue = 75, .ColorGradeShadowSaturation = 4,
                        .ColorGradeHighlightHue = 115, .ColorGradeHighlightSaturation = 4, .ColorGradeBlending = 100,
                        .CurveRgbPoints = "0,3;29,25;61,59;188,203;255,255",
                        .CurveGreenPoints = "0,12;71,69;139,136;255,255",
                        .CurveBluePoints = "0,0;128,133;255,255"}
                Case "Tiefsee"
                    ' Klar und kühl: viel Kontrast, Sättigung weit zurück bei kräftiger Dynamik, Lichter
                    ' angehoben, Grün zum Gelb gedreht und satter, Blau satter.
                    Return New ImageAdjustments With {
                        .Contrast = 40, .Saturation = -48, .Highlights = 36, .ShadowsLevel = 30, .Whites = 26,
                        .Vibrance = 28, .Clarity = 12,
                        .YellowHue = -20, .YellowLuminance = -20, .GreenHue = -34, .GreenSaturation = 28,
                        .GreenLuminance = -12, .AquaSaturation = -14, .BlueSaturation = 20, .BlueLuminance = -14,
                        .MagentaLuminance = -22,
                        .CurveRgbPoints = "0,10;48,30;96,72;176,184;255,255"}
                Case "Wetterleuchten"
                    ' Dramatischer Himmel: Lichter ganz zurück, Dunst kräftig heraus, Sättigung zurück bei
                    ' starker Dynamik. Die Mitteltöne (in Blenden) fangen auf, was Lichter und Dunst
                    ' abdunkeln. Nur Grundregler, keine Kurve und keine Farbbänder.
                    Return New ImageAdjustments With {
                        .Saturation = -36, .Highlights = -100, .Midtones = 1.9, .Haze = -75, .Vibrance = 60}
            End Select
            Return Nothing
        End Function

        ''' <summary>Erzeugt den editierbaren Mehrregler-Look für Editor, Stapel und Export.
        ''' Die Stärke mischt jede Einstellung gegen ihre neutrale Stellung; Farbtöne von Tönung und
        ''' Graumischung bleiben stehen, es mischt ihre Sättigung.
        '''
        ''' Das Korn traegt die Werte aus <see cref="BuiltInLookGrainFilm"/>.</summary>
        Public Shared Function CreateBuiltInLook(name As String, strengthPercent As Double) As ImageAdjustments
            Dim look = BuiltInLookValues(name)
            If look Is Nothing Then Return Nothing
            Dim film As (Grain As Single, Size As Single, Roughness As Single) = Nothing
            If look.Grain > 0 AndAlso BuiltInLookGrainFilm.TryGetValue(name.Trim(), film) Then
                look.Grain = film.Grain : look.GrainSize = film.Size : look.GrainFrequency = film.Roughness
            End If

            Dim strength = CSng(Math.Max(0, Math.Min(100, strengthPercent)) / 100.0)
            look.Exposure *= strength : look.Temperature *= strength : look.Tint *= strength
            look.Contrast *= strength : look.Highlights *= strength : look.ShadowsLevel *= strength
            look.Whites *= strength : look.Blacks *= strength : look.Clarity *= strength : look.Haze *= strength
            look.Midtones *= strength
            look.Vibrance *= strength : look.Saturation *= strength : look.Grain *= strength : look.Vignette *= strength
            look.CalibrationRedHue *= strength : look.CalibrationRedSaturation *= strength
            look.CalibrationGreenHue *= strength : look.CalibrationGreenSaturation *= strength
            look.CalibrationBlueHue *= strength : look.CalibrationBlueSaturation *= strength
            look.CalibrationShadowTint *= strength
            look.ColorGradeShadowSaturation *= strength : look.ColorGradeHighlightSaturation *= strength
            look.ColorGradeMidtoneSaturation *= strength : look.ColorGradeGlobalSaturation *= strength
            look.ColorGradeBalance *= strength
            look.RedHue *= strength : look.RedSaturation *= strength : look.RedLuminance *= strength
            look.OrangeHue *= strength : look.OrangeSaturation *= strength : look.OrangeLuminance *= strength
            look.YellowHue *= strength : look.YellowSaturation *= strength : look.YellowLuminance *= strength
            look.GreenHue *= strength : look.GreenSaturation *= strength : look.GreenLuminance *= strength
            look.AquaHue *= strength : look.AquaSaturation *= strength : look.AquaLuminance *= strength
            look.BlueHue *= strength : look.BlueSaturation *= strength : look.BlueLuminance *= strength
            look.PurpleHue *= strength : look.PurpleSaturation *= strength : look.PurpleLuminance *= strength
            look.MagentaHue *= strength : look.MagentaSaturation *= strength : look.MagentaLuminance *= strength
            look.CurveRgbPoints = ScaleLookCurve(look.CurveRgbPoints, strength)
            look.CurveRedPoints = ScaleLookCurve(look.CurveRedPoints, strength)
            look.CurveGreenPoints = ScaleLookCurve(look.CurveGreenPoints, strength)
            look.CurveBluePoints = ScaleLookCurve(look.CurveBluePoints, strength)
            ' Ein Look setzt den Dunst neu: hinzugefuegter Dunst bekommt die aktuelle Fassung.
            look.HazeModel = HazeModelAfter(0, 0, look.Haze)
            ' Ebenso das Korn: ein Look mit Koernung bekommt die aktuelle Fassung.
            look.GrainModel = GrainModelAfter(0, 0, look.Grain)
            ' Und die Farbrauschminderung, falls ein Look sie setzt.
            look.ColorNoiseModel = ColorNoiseModelAfter(0, 0, look.ColorNoiseReduction)
            ' Ein Look ist eine neue Einstellung: die aktuelle Tonfassung, gespeichert nur, wo sie wirkt.
            look.ToneRuleVersion = If(look.ToneRuleMatters(), CurrentToneRuleVersion, 0)
            ' Ebenso die Fassung des Kontrasts.
            look.ContrastPivotVersion = If(look.ContrastPivotMatters(), CurrentContrastPivotVersion, 0)
            ' Ebenso die Fassung der Lichter nach den Nachbarn.
            look.HighlightsShapeVersion = If(look.HighlightsShapeMatters(), CurrentHighlightsShapeVersion, 0)
            ' Ebenso die Fassung der Buntheit abgesenkter Lichter.
            look.HighlightsChromaVersion = If(look.HighlightsChromaMatters(), CurrentHighlightsChromaVersion, 0)
            ' Ebenso die Fassung der gehobenen Tiefen.
            look.ShadowsGainVersion = If(look.ShadowsGainMatters(), CurrentShadowsGainVersion, 0)
            ' Ebenso die Fassung der Mitteltoene.
            look.MidtonesVersion = If(look.MidtonesMatters(), CurrentMidtonesVersion, 0)
            ' Ebenso die Fassung der Saettigung.
            look.SaturationVersion = If(look.SaturationMatters(), CurrentSaturationVersion, 0)
            ' Ebenso die Fassung von Weiss.
            look.WhitesShapeVersion = If(look.WhitesShapeMatters(), CurrentWhitesShapeVersion, 0)
            ' Ebenso die Fassung von Schwarz.
            look.BlacksShapeVersion = If(look.BlacksShapeMatters(), CurrentBlacksShapeVersion, 0)
            ' Ebenso die Fassung der Belichtung.
            look.ExposureShapeVersion = If(look.ExposureShapeMatters(), CurrentExposureShapeVersion, 0)
            ' Ebenso die Fassung des Restores der Tonstufe.
            look.ToneRestoreVersion = If(look.ToneRestoreMatters(), CurrentToneRestoreVersion, 0)
            ' Ebenso die Fassung des Farbmischers.
            look.MixerVersion = If(look.MixerMatters(), CurrentMixerVersion, 0)
            ' Ebenso die Fassung der Raender zur Transparenz.
            look.TransparentEdgeModel = If(look.TransparentEdgeMatters(), CurrentTransparentEdgeModel, 0)
            ' Ebenso die Fassung der Struktur.
            look.StructureVersion = If(look.StructureMatters(), CurrentStructureVersion, 0)
            look.FilterPreset = name.Trim()
            look.FilterStrength = CSng(Math.Max(0, Math.Min(100, strengthPercent)))
            Return look
        End Function

        ''' <summary>Staerke (bei Look-Staerke 100), Groesse und Rauheit des Korns der eingebauten Looks.
        ''' Geeicht auf das Korn, das derselbe Look in der abgeloesten Fassung 0 hatte, an einem grauen
        ''' Bild mit kurzer Kante 4000 bei Helligkeit 0,35 (Kornmessung looks, Werte in
        ''' Audit RENDERPIPELINE, "Körnung"): Groesse und Rauheit nach Halbwert und Korrelation, die Staerke so,
        ''' dass die Streuung bei Look-Staerke 100 und 50 zusammen am naechsten liegt (Fassung 0 hat
        ''' einen hoeheren Sockel, beides zugleich geht nicht). Die Werte von Fassung 0 stehen weiter in
        ''' BuiltInLookValues: daran erkennt <see cref="LiftSupersededVersions"/> das Korn eines Looks in
        ''' einer alten Bearbeitung und setzt die Werte von hier ein. Ein Look mit Korn, der hier fehlt,
        ''' behaelt seine Werte aus BuiltInLookValues; die Pruefung "Koernung Fassung 1: eingebaute
        ''' Looks ..." meldet ihn.</summary>
        Public Shared ReadOnly BuiltInLookGrainFilm As New Dictionary(Of String, (Grain As Single, Size As Single, Roughness As Single))(StringComparer.Ordinal) From {
            {"Cremeweiß", (68.0F, 10.0F, 100.0F)},
            {"Kornfilm", (37.0F, 10.0F, 100.0F)},
            {"Zeitlos", (88.0F, 0.0F, 0.0F)}
        }

        ''' <summary>Die Vorgabe, mit der ein frisch gewählter Filter startet, solange keine eigene Stärke
        ''' gemerkt ist (<see cref="FilterStrengthMemory"/>). S/W und Sepia sind Umwandlungen - nur zum
        ''' Teil angewendet ergeben sie ein blasses Bild, sie starten deshalb voll. Alle übrigen sind
        ''' Looks, die bei voller Stärke leicht überzeichnen, und starten bei drei Vierteln.
        '''
        ''' NUR FÜR EINEN NEUEN KLICK: ein Rezept trägt seine Stärke selbst, und eine ohne Angabe
        ''' gespeicherte ist 100 (<see cref="FilterStrength"/>).</summary>
        Public Shared Function DefaultFilterStrength(preset As String) As Single
            Dim isConversion = String.Equals(preset, "S/W", StringComparison.OrdinalIgnoreCase) OrElse
                               String.Equals(preset, "Sepia", StringComparison.OrdinalIgnoreCase)
            Return If(isConversion, 100.0F, 75.0F)
        End Function

        Public Property SourceWidthPixels As Integer = 0
        Public Property SourceHeightPixels As Integer = 0
        ''' <summary>Bestätigte Geometrie in Bearbeitungsreihenfolge. Ist die Liste leer, gilt für
        ''' ältere Rezepte weiterhin die bisherige, feste Geometriekette.</summary>
        Public Property GeometryOperations As List(Of GeometryOperation) = New List(Of GeometryOperation)()
        Public Property RecipeCoordinateVersion As Integer = 2

        ''' <summary>Welches Weißabgleichsmodell für dieses Rezept gilt.
        '''
        ''' 1 = die alte Verstärkung auf Rot und Blau, gerechnet im Gamma-Raum. 2 = chromatische
        ''' Adaption im Linearlicht (<see cref="WhiteBalanceAdaptation"/>) mit Kelvin und Tönung auf
        ''' der früheren eigenen Kurve. 3 = dieselbe Adaption, Kelvin und Tönung nach der
        ''' DNG-Spezifikation. Ein Rezept mit 2 wird beim Laden auf denselben Weißpunkt in Zahlen
        ''' von 3 umgeschrieben (<c>ImageProcessor.UpgradeWhiteBalanceModel</c>); gerechnet wird
        ''' ab 2 immer die heutige Rechnung. 4 = wie 3, bei einer RAW aber auf der Rampe der
        ''' RAW-Stufe VOR der ACR3-Kurve, samt der Matrix der Kamerakalibrierung
        ''' (<c>ImageProcessor.WhiteBalanceOnRamp</c>). 3 ist abgeloest und wird beim Laden auf 4
        ''' gehoben (<see cref="LiftSupersededVersions"/>). 5 = wie 4, bei Daten mit schon eingerechnetem Weißabgleich
        ''' (<see cref="WhiteBalanceBakedGains"/>, Sonys Größen M und S) aber mit der Helligkeit der
        ''' DNG-Spezifikation bei einem eigenen Weißabgleich. Ein Rezept mit 4 bleibt bei 4, solange
        ''' der Weißabgleich verstellt ist; sonst rechnen beide gleich, und der Editor hebt es auf 5.
        '''
        ''' WARUM ÜBERHAUPT ZWEI: die beiden geben demselben Reglerwert eine ANDERE Bedeutung.
        ''' Würde die Kette einfach umschalten, sähe jede bereits gespeicherte Bearbeitung anders
        ''' aus als beim Speichern - ohne dass der Nutzer etwas angefasst hätte. Ein Rezept, das
        ''' aus einer Datei ohne dieses Feld kommt, ist deshalb ausdrücklich Modell 1 und bleibt
        ''' bitgleich; nur neu entstehende Rezepte nehmen das neue Modell.
        '''
        ''' 0 heißt „nicht angegeben" und wird wie 1 gerechnet. Diese Null ist Absicht und kein
        ''' Versehen: nur mit ihr lässt sich eine Datei OHNE das Feld später noch von einer
        ''' unterscheiden, die ausdrücklich das alte Modell trägt. Geladene Rezepte bekommen in
        ''' <c>NormalizeLoadedAdjustments</c> die 1 eingetragen; die Vorgabe hier wird auf 2
        ''' gestellt, sobald Anker und Oberfläche überall verdrahtet sind. Genau diese eine Zahl
        ''' ist der Umschalter, und alte Bearbeitungen bleiben davon unberührt, weil sie ihre 1
        ''' beim Laden mitbekommen haben.</summary>
        Public Property WhiteBalanceModel As Integer = 0

        ''' <summary>Die Auswahl im Weißabgleich-Menü. Sie ist keine Pixeloperation: die
        ''' Temperaturfelder beschreiben das Bild, dieser Wert bewahrt nur die dazugehörige
        ''' Bedienbedeutung (insbesondere „Wie Aufnahme“ gegen „Benutzerdefiniert“) über
        ''' Undo/Redo und einen gespeicherten Rezeptstand hinweg.</summary>
        Public Property WhiteBalanceMode As String = "Wie Aufnahme"

        ''' <summary>Die Belichtung in Blendenstufen, die bei einer RAW-Datei in die Rampe der
        ''' RAW-Stufe gehoert, VOR der Tonkurve wie beim Referenzprogramm: der ganze Regler. Ein
        ''' Filmnegativ behaelt sie in der Kette, denn dort steht die Umkehr VOR der Belichtung. Ob die Datei dann
        ''' wirklich ueber die RAW-Stufe kommt, entscheidet erst der Decode; was er aufgenommen hat,
        ''' steht danach in <see cref="ExposureInSource"/>.</summary>
        Public Function RawExposureEv() As Double
            If Not ExposureBelongsToRawStage() Then Return 0.0
            Return Exposure / ExposurePointsPerStop
        End Function

        ''' <summary>Das Knie der Lichterschulter in der RAW-Stufe: abgesenkte Lichter ziehen es von
        ''' RawDecodeService.HighlightRecoveryKnee linear bis HighlightKneeAtFullLowering, die
        ''' Schulter holt damit mehr der Reserve ueber Weiss ins Bild. Der Regler wirkt danach
        ''' trotzdem voll in der Kette; so ist er gemessen. Angehobene Lichter lassen das Knie
        ''' stehen, ein Filmnegativ ebenso (dort sind die Lichter der Datei die Tiefen des Bildes).
        ''' Ein Filmnegativ bekommt statt eines Knies die Anweisung, linear zu entwickeln
        ''' (<see cref="RawDecodeService.LinearToneKnee"/>, siehe <see cref="NegativeDevelopsLinear"/>);
        ''' sie laeuft ueber dieselben Wege wie das Knie, bis in den Schluessel des Zwischenspeichers
        ''' und den Neuaufbau des Arbeitsbilds im Editor.</summary>
        Public Function RawHighlightKnee() As Double
            If NegativeDevelopsLinear() Then Return RawDecodeService.LinearToneKnee
            If Not RawHighlightRecovery OrElse Not ExposureBelongsToRawStage() Then Return RawDecodeService.HighlightRecoveryKnee
            Dim lowered = Math.Min(1.0, Math.Max(0.0, -Highlights / 100.0))
            Return RawDecodeService.HighlightRecoveryKnee +
                   (RawDecodeService.HighlightKneeAtFullLowering - RawDecodeService.HighlightRecoveryKnee) * lowered
        End Function

        ''' <summary>Fassung der Tonrechnung. 0 ist der Weg von 0.9.78 und gilt fuer jedes Rezept ohne
        ''' das Feld. 1 (<see cref="CurrentToneRuleVersion"/>): abgesenkte Lichter wirken in der Kette
        ''' mit positiver Belichtung in der RAW-Stufe schwaecher (<see cref="ChainHighlights"/>,
        ''' Faktor nach <see cref="HighlightsExposureScale"/>). Die Belichtung schiebt die Lichter in
        ''' die Schulter der RAW-Stufe, und der volle Lichter-Regler danach machte aus der
        ''' ausgefressenen Flaeche ein flaches Grau statt Weiss. Das Knie der Schulter
        ''' (<see cref="RawHighlightKnee"/>) folgt weiter dem ganzen Regler; ohne Belichtung, mit
        ''' angehobenen Lichtern und ohne RAW-Stufe rechnen beide Fassungen gleich.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: die Fassung wirkt nur, wenn Belichtung ueber 0
        ''' UND Lichter unter 0 stehen (<see cref="ToneRuleMatters"/>), und nur dann wird sie
        ''' gespeichert; sonst steht sie als 0 im Rezept. Ein Rezept, in dem sie nichts bewirkt,
        ''' bekommt beim Oeffnen im Editor die aktuelle (<see cref="ToneRuleVersionOnOpen"/>), ein
        ''' XMP-Preset oder eine Beistelldatei beim Einlesen und ein eingebauter Look ebenso. Eine
        ''' geladene Bearbeitung, in der sie wirkt, behaelt ihre fuer die ganze Sitzung, auch wenn
        ''' Belichtung oder Lichter weiter verstellt werden. So wechselt die Fassung nur dort, wo
        ''' sie nichts aendert, und gespeicherte Bearbeitungen sehen bitgleich aus wie zuvor.
        '''
        ''' EIN PIXELREGLER, wandert also mit den Lichtern (Eintrag Lichter, AdjustmentEntries):
        ''' Kopieren und Einfuegen, Vorlagen, Stapel. Allein zaehlt das Feld nie als Bearbeitung
        ''' (HasPixelAdjustments, IsEditedComparedTo, AdjustmentEntries.NonNeutralEntries).</summary>
        Public Property ToneRuleVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ToneRuleVersion"/>).</summary>
        Public Const CurrentToneRuleVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Tonrechnung in diesem Rezept? Nur mit Belichtung ueber 0
        ''' und abgesenkten Lichtern; sonst rechnen alle Fassungen gleich.</summary>
        Public Function ToneRuleMatters() As Boolean
            Return Exposure > 0.0F AndAlso Highlights < 0.0F
        End Function

        ''' <summary>Die Fassung fuer ein Rezept, das der Editor oeffnet: wirkt sie darin, seine;
        ''' sonst die aktuelle. Die eine Regel fuer Editor, XMP-Leser und eingebaute Looks (dort mit
        ''' einem neuen Rezept, also immer die aktuelle).</summary>
        Public Shared Function ToneRuleVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ToneRuleMatters() Then Return loaded.ToneRuleVersion
            Return CurrentToneRuleVersion
        End Function

        ''' <summary>Fassung des Kontrasts. 0 ist der Weg von 0.9.78 und gilt fuer jedes Rezept ohne
        ''' das Feld: die gemessene Kennlinie dreht fest um die Mitte. 1
        ''' (<see cref="CurrentContrastPivotVersion"/>): bei einer RAW dreht sie um einen Punkt je
        ''' Bild (<see cref="ContrastPivotInSource"/>, RawDecodeService.ContrastPivotForFile), aus der
        ''' Lage des geometrischen Mittels der linearen Szenenhelligkeit zwischen ihrem kleinsten und
        ''' groessten Wert. Gemessen an 62 Bildern mit Kontrast-Referenz kam unser Abstand zum
        ''' Referenzprogramm bei +100 von 4,83 auf 3,37, bei -100 von 4,78 auf 3,65
        ''' (RAW_UND_FARBE.md, "Kontrast: Drehpunkt je Bild"). Ein JPEG, eine Datei mit
        ''' linearem Licht, ein Filmnegativ und eine Maskenebene rechnen in beiden Fassungen gleich
        ''' (<see cref="UsesContrastPivot"/>).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="ToneRuleVersion"/>. Die Fassung
        ''' wirkt nur mit Kontrast (<see cref="ContrastPivotMatters"/>) und wird nur dann gespeichert;
        ''' sonst steht sie als 0 im Rezept, und ein unbearbeitetes Bild bleibt unbearbeitet. Ein
        ''' Rezept, in dem sie nichts bewirkt, bekommt beim Oeffnen im Editor die aktuelle
        ''' (<see cref="ContrastPivotVersionOnOpen"/>), ein XMP-Preset, eine Beistelldatei und ein
        ''' eingebauter Look ebenso. Eine geladene Bearbeitung mit Kontrast behaelt ihre fuer die
        ''' ganze Sitzung, auch wenn der Kontrast weiter verstellt wird. So sehen gespeicherte
        ''' Bearbeitungen bitgleich aus wie zuvor.
        '''
        ''' EIN PIXELREGLER, wandert also mit dem Kontrast (Eintrag Kontrast, AdjustmentEntries).
        ''' Allein zaehlt das Feld nie als Bearbeitung (HasPixelAdjustments, IsEditedComparedTo,
        ''' AdjustmentEntries.NonNeutralEntries). In der XMP-Ausgabe steht der Kontrast weiter als
        ''' crs:Contrast2012; die Fassung ist nur Teil des eigenen Rezepts.</summary>
        Public Property ContrastPivotVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ContrastPivotVersion"/>).</summary>
        Public Const CurrentContrastPivotVersion As Integer = 1

        ''' <summary>Wirkt die Fassung des Kontrasts in diesem Rezept? Nur mit Kontrast; ohne ihn
        ''' rechnen alle Fassungen gleich.</summary>
        Public Function ContrastPivotMatters() As Boolean
            Return Contrast <> 0.0F
        End Function

        ''' <summary>Die Fassung des Kontrasts fuer ein Rezept, das der Editor oeffnet: wirkt sie
        ''' darin, seine; sonst die aktuelle. Dieselbe Regel wie <see cref="ToneRuleVersionOnOpen"/>.</summary>
        Public Shared Function ContrastPivotVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ContrastPivotMatters() Then Return loaded.ContrastPivotVersion
            Return CurrentContrastPivotVersion
        End Function

        ''' <summary>Fassung der Lichter nach den naechsten Eichbildern (ToneSliderCurves,
        ''' "HighlightsByNeighbours"). 0 ist der Weg bis 0.9.95 und gilt fuer jedes Rezept ohne das
        ''' Feld: die vier naechsten Eichbilder geben die Kurve, je Stufe der Basis durch die Summe
        ''' ihrer Gewichte geteilt. Das hat zwei harte Stufen: tauschen der vierte und fuenfte Nachbar
        ''' ihren Rang, wechselt eine ganze Kurve, und auf einer duenn besetzten Stufe setzt ein
        ''' einziger Nachbar mit fast keinen Bildpunkten dort die Kurve ganz. Ueber die Monotonie der
        ''' Tonzonen verschob das an manchen Bildern auf eine Belichtungsaenderung von 0,05 Blenden
        ''' das ganze Bild um mehrere L (Diagnostics/Lichterkippe, LIGHTROOM_ANGLEICH.md, "Die
        ''' Kippstelle der Lichter nach den Nachbarn"). 1:
        ''' der fuenfte Nachbar blendet die vier stetig aus, jede Stufe laeuft mit einem Boden im
        ''' Nenner gegen 0, wo die Nachbarn kaum Bildpunkte haben, und die Verstaerkung ist dafuer neu
        ''' geeicht (Werte im Eintrag "continuous" der Kurvendatei). Auch darin springt das obere Ende
        ''' noch, wenn die Nachbarn wechseln: auf den obersten Stufen hat kaum ein Eichbild Punkte.
        ''' 2: mehr Nachbarn mit breiterem Uebergang, und
        ''' jedes Eichbild behaelt ueber seiner letzten gut besetzten Stufe seine Wirkung bis Weiss
        ''' (Eintrag "smooth", ToneSliderCurves.HoldTopLevels).
        ''' 3 (<see cref="CurrentHighlightsShapeVersion"/>): wie 2, nur laeuft diese Wirkung abgesenkter
        ''' Lichter mit angehobener Belichtung am oberen Ende aus (<see cref="HighlightsTopEnd"/>). Die
        ''' Belichtung legt dort Flaechen nach Weiss, die der volle Hub zu einem flachen Grau machte.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="ToneRuleVersion"/>. Die
        ''' Fassung wirkt nur mit Lichtern (<see cref="HighlightsShapeMatters"/>) und wird nur dann
        ''' gespeichert; sonst steht sie als 0 im Rezept, und ein unbearbeitetes Bild bleibt
        ''' unbearbeitet. Ein Rezept, in dem sie nichts bewirkt, bekommt beim Oeffnen im Editor die
        ''' aktuelle (<see cref="HighlightsShapeVersionOnOpen"/>), ein XMP-Preset, eine Beistelldatei
        ''' und ein eingebauter Look ebenso. Eine geladene Bearbeitung mit Lichtern behaelt ihre fuer
        ''' die ganze Sitzung. So sehen gespeicherte Bearbeitungen bitgleich aus wie zuvor.
        '''
        ''' EIN PIXELREGLER, wandert also mit den Lichtern (Eintrag Lichter, AdjustmentEntries).
        ''' Allein zaehlt das Feld nie als Bearbeitung (HasPixelAdjustments, IsEditedComparedTo,
        ''' AdjustmentEntries.NonNeutralEntries). Eigenes Feld statt einer weiteren Tonfassung
        ''' (<see cref="ToneRuleVersion"/>): jene wirkt nur mit Belichtung ueber 0 UND abgesenkten
        ''' Lichtern, diese mit jedem Lichter-Wert; in einem Feld haetten beide Bedingungen die
        ''' Fassung der jeweils anderen festgehalten.</summary>
        Public Property HighlightsShapeVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="HighlightsShapeVersion"/>).</summary>
        Public Const CurrentHighlightsShapeVersion As Integer = 3

        ''' <summary>Oberes Ende der Lichterkurve ab der Fassung 3: der Anteil des Hubs, der bei Weiss
        ''' bleibt, wenn die RAW-Stufe mindestens eine Blende mehr Belichtung traegt als beim Startwert der
        ''' Datei; dazwischen linear. Festgeschrieben: ein anderer Wert ist eine neue Fassung. Gemessen an 22 Bildern mit
        ''' teilweise ausgefressenen Flaechen (Diagnostics/Lichterzeichnung).</summary>
        Private Const HighlightsTopEndAtOneStop As Double = 0.6

        ''' <summary>Auf welchen Anteil seines Hubs ein Eichbild mit abgesenkten Lichtern bis Weiss
        ''' auslaeuft (ToneSliderCurves.ShapeCurves). 1 in den Fassungen vor 3, ohne angehobene
        ''' Belichtung in der RAW-Stufe, mit angehobenen Lichtern und beim Filmnegativ: dessen RAW-Stufe
        ''' traegt keine Belichtung, ein Startwert der Datei gilt dort nicht.</summary>
        Public Function HighlightsTopEnd() As Double
            If HighlightsShapeVersion < 3 OrElse Highlights >= 0.0F OrElse Not ExposureBelongsToRawStage() Then Return 1.0
            Dim stops = (RawStageExposurePoints() - StartExposureInSource) / ExposurePointsPerStop
            Return 1.0 - (1.0 - HighlightsTopEndAtOneStop) * Math.Max(0.0, Math.Min(1.0, stops))
        End Function

        ''' <summary>Die Belichtung, die das Quellbild in der RAW-Stufe traegt oder die die Kette ihr
        ''' vorgreift, in Punkten des Reglers; 0 ohne RAW-Stufe und beim Filmnegativ.</summary>
        Private Function RawStageExposurePoints() As Single
            If Not SourceFromRawStage OrElse Not ExposureBelongsToRawStage() Then Return 0.0F
            Return If(ChainExposureInRawStage(), Exposure, ExposureInSource)
        End Function

        ''' <summary>Wirkt die Fassung der Lichter nach den Nachbarn in diesem Rezept? Nur mit Lichtern.</summary>
        Public Function HighlightsShapeMatters() As Boolean
            Return Highlights <> 0.0F
        End Function

        ''' <summary>Die Fassung der Lichter fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="ToneRuleVersionOnOpen"/>.</summary>
        Public Shared Function HighlightsShapeVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.HighlightsShapeMatters() Then Return loaded.HighlightsShapeVersion
            Return CurrentHighlightsShapeVersion
        End Function

        ''' <summary>Fassung der Buntheit abgesenkter Lichter. 0 gilt fuer jedes Rezept ohne das Feld:
        ''' ein heller Punkt behaelt beim Abdunkeln den Abstand seiner Kanaele oder gewinnt etwas Farbe
        ''' (ImageProcessor.HighlightLiftChromaExcess). Warme helle Toene, die weit abgesenkt werden,
        ''' standen damit zu bunt. 1 (<see cref="CurrentHighlightsChromaVersion"/>): warme Farben gehen
        ''' ab 12 L Abdunkeln weich zu der Buntheit ueber, die eine Verstaerkung im Linearlicht haette,
        ''' voll ab 34 L; ueber L 65 laeuft das bis L 90 aus. Blaue Toene, helles Weiss und geringes
        ''' Abdunkeln rechnen wie in der Fassung 0. Die Werte stehen als Konstanten an der Rechnung.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Lichtern unter 0 (<see cref="HighlightsChromaMatters"/>) und wird nur
        ''' dann gespeichert. Ein eigenes Feld, weil jene die Tonkurve der Lichter betrifft und mit
        ''' jedem Lichter-Wert wirkt; beide aendern sich unabhaengig voneinander. Nicht zu verwechseln
        ''' mit <see cref="HighlightColorVersion"/>, der Farbe heller Flaechen in der Entwicklung.
        '''
        ''' EIN PIXELREGLER, wandert also mit den Lichtern (Eintrag Lichter, AdjustmentEntries), und
        ''' zaehlt allein nie als Bearbeitung.</summary>
        Public Property HighlightsChromaVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="HighlightsChromaVersion"/>).</summary>
        Public Const CurrentHighlightsChromaVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Buntheit abgesenkter Lichter in diesem Rezept? Nur mit
        ''' Lichtern unter 0.</summary>
        Public Function HighlightsChromaMatters() As Boolean
            Return Highlights < 0.0F
        End Function

        ''' <summary>Die Fassung der Buntheit abgesenkter Lichter fuer ein Rezept, das der Editor
        ''' oeffnet: wirkt sie darin, seine; sonst die aktuelle. Dieselbe Regel wie
        ''' <see cref="ToneRuleVersionOnOpen"/>.</summary>
        Public Shared Function HighlightsChromaVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.HighlightsChromaMatters() Then Return loaded.HighlightsChromaVersion
            Return CurrentHighlightsChromaVersion
        End Function

        ''' <summary>Fassung der gehobenen Tiefen in grossen dunklen Flaechen. 0 ist der Weg bis 0.9.96
        ''' und gilt fuer jedes Rezept ohne das Feld: die oertlichen Tiefen verschieben jeden Kanal um
        ''' denselben Betrag im Gammawert; Abstand der Kanaele und Zeichnung bleiben so klein wie im
        ''' Nullbild, und eine fast schwarze Flaeche wird hell, aber grau und flach (Issue 173). 1:
        ''' in Basen bis L* 3 wird der Hub der Kennlinie eine Verstaerkung im Linearlicht, weich zurueck
        ''' zur Verschiebung bis L* 12 (ImageProcessor.BuildShadowsGainTables). 2
        ''' (<see cref="CurrentShadowsGainVersion"/>): wie 1, nur erreicht das feine Band 0,75 statt 0,6
        ''' der Mehrverstaerkung; in Fassung 1 bekam eine feine Kante im gehobenen Dunkel dadurch einen
        ''' duennen dunklen Saum (ImageProcessor.ShadowsGainParameters.Version2).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit gehobenen Tiefen (<see cref="ShadowsGainMatters"/>) und wird nur dann
        ''' gespeichert. EIN PIXELREGLER, wandert also mit den Tiefen (Eintrag Tiefen,
        ''' AdjustmentEntries); allein zaehlt das Feld nie als Bearbeitung. Eigenes Feld, weil es an
        ''' einem anderen Regler haengt als die Fassung der Lichter: in einem Feld haette die eine
        ''' Bedingung die Fassung der anderen festgehalten.</summary>
        Public Property ShadowsGainVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ShadowsGainVersion"/>).</summary>
        Public Const CurrentShadowsGainVersion As Integer = 2

        ''' <summary>Wirkt die Fassung der Tiefen in diesem Rezept? Nur mit gehobenen Tiefen.</summary>
        Public Function ShadowsGainMatters() As Boolean
            Return ShadowsLevel > 0.0F
        End Function

        ''' <summary>Die Fassung der Tiefen fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function ShadowsGainVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ShadowsGainMatters() Then Return loaded.ShadowsGainVersion
            Return CurrentShadowsGainVersion
        End Function

        ''' <summary>Fassung von Weiss. 0 ist der Weg bis 0.9.96 und gilt fuer jedes Rezept ohne das
        ''' Feld: gemessene Kurven bei +-50 und +-100 je Gruppe der Spitze, im Wert dazwischen und
        ''' darunter linear. Gemessen gegen die Referenz wirkt das bei kleinen Werten nach oben 1,5-
        ''' bis 2,8-mal zu stark (die Referenz waechst im Wert konvex: +20 hebt 0,21 der Wirkung von
        ''' +50), nach unten gleichmaessig zu schwach (Faktor 0,7 bis 0,8, die Verstaerkung war an
        ''' einem Mass geeicht, das die Buntheit mitzaehlte), und zwischen 50 und 100 ist die
        ''' Mischung der beiden Kurven nicht die der Referenz (Diagnostics/Reglereichung/
        ''' weiss_kennlinie.sh). 1 (<see cref="CurrentWhitesShapeVersion"/>): der Wert wird nach der
        ''' gemessenen Kennlinie umgerechnet, je Richtung kommt eine gemessene Kurve bei 75 dazu, und
        ''' jede Stellung hat ihre eigene Verstaerkung. Alle Werte der Fassung 1 stehen fest in
        ''' WhitesShapeVersion1, nicht in der Kurvendatei: eine spaetere Neueichung ist eine neue
        ''' Fassung. Die Buntheit von Weiss folgt dem umgerechneten Wert.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Weiss (<see cref="WhitesShapeMatters"/>) und wird nur dann
        ''' gespeichert. EIN PIXELREGLER, wandert also mit Weiss (Eintrag Weiss, AdjustmentEntries);
        ''' allein zaehlt das Feld nie als Bearbeitung. Eigenes Feld, weil es an einem eigenen Regler
        ''' haengt.</summary>
        Public Property WhitesShapeVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="WhitesShapeVersion"/>).</summary>
        Public Const CurrentWhitesShapeVersion As Integer = 1

        ''' <summary>Wirkt die Fassung von Weiss in diesem Rezept? Nur mit Weiss.</summary>
        Public Function WhitesShapeMatters() As Boolean
            Return Whites <> 0.0F
        End Function

        ''' <summary>Die Fassung von Weiss fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function WhitesShapeVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.WhitesShapeMatters() Then Return loaded.WhitesShapeVersion
            Return CurrentWhitesShapeVersion
        End Function

        ''' <summary>Fassung von Schwarz nach unten. 0 ist der Weg bis 0.9.97 und gilt fuer jedes Rezept
        ''' ohne das Feld: die gemessenen Kurven bei -50 und -100 aus der Kurvendatei, im Wert dazwischen
        ''' und darunter linear, und die monotone Tontabelle haelt ueberall die Mindeststeigung. Gegen
        ''' die Referenz saettigt das: die Mindeststeigung hebt den Fuss, den Schwarz unter 0 legt, -100
        ''' bleibt bei rund 0,72 der Wirkung; kleine Betraege wirken dagegen zu stark (-10 1,55- bis
        ''' 1,86-mal), weil die Referenz im Betrag ueberproportional waechst. 1
        ''' (<see cref="CurrentBlacksShapeVersion"/>): bei Schwarz unter 0 hat die monotone Tabelle einen
        ''' freien Fuss (die Mindeststeigung erst ab dem Ausgang 0,05, darunter nur nicht fallend), der
        ''' Betrag wird nach der gemessenen Kennlinie umgerechnet (10 auf 7, 25 auf 22, 50 auf 46, 75 auf
        ''' 70), -50 / -100 haben eigene Verstaerkungen und -100 eine neu geeichte Buntheit (Diagnostics/KontrastSchwarz,
        ''' Reglereichung/ansicht-schwarz/BERICHT.md). Alle Werte der Fassung 1 stehen fest in
        ''' BlacksShapeVersion1, nicht in der Kurvendatei. Schwarz ueber 0 rechnet in beiden Fassungen
        ''' gleich.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Schwarz unter 0 (<see cref="BlacksShapeMatters"/>) und wird nur dann
        ''' gespeichert. EIN PIXELREGLER, wandert also mit Schwarz (Eintrag Schwarz, AdjustmentEntries);
        ''' allein zaehlt das Feld nie als Bearbeitung. Der freie Fuss gilt fuer die ganze Tontabelle,
        ''' also auch fuer Kontrast, Weiss, Lichter und Tiefen im selben Rezept.</summary>
        Public Property BlacksShapeVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="BlacksShapeVersion"/>).</summary>
        Public Const CurrentBlacksShapeVersion As Integer = 1

        ''' <summary>Wirkt die Fassung von Schwarz in diesem Rezept? Nur mit Schwarz unter 0.</summary>
        Public Function BlacksShapeMatters() As Boolean
            Return Blacks < 0.0F
        End Function

        ''' <summary>Die Fassung von Schwarz fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function BlacksShapeVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.BlacksShapeMatters() Then Return loaded.BlacksShapeVersion
            Return CurrentBlacksShapeVersion
        End Function

        ''' <summary>Rechnet Schwarz in diesem Rezept in der Fassung 1 (freier Fuss der Tontabelle,
        ''' umgerechneter Betrag, eigene Verstaerkungen)?</summary>
        Public Function UsesBlacksShapeVersion1() As Boolean
            Return BlacksShapeVersion >= 1 AndAlso BlacksShapeMatters()
        End Function

        ''' <summary>Fassung der Belichtung an fertigen Bildern (JPEG, PNG, TIFF mit ganzen Zahlen,
        ''' HEIC, DNG-Huelle eines JPEG: alles, was nicht durch die RAW-Stufe kommt, siehe
        ''' <see cref="SourceFromRawStage"/>). Dort rechnet die Kette die Belichtung selbst
        ''' (ImageProcessor.BuildPointOpScalarTable). 0 ist der Weg bis 1.0.1 und gilt fuer jedes Rezept
        ''' ohne das Feld: ein Faktor im Linearlicht mit einer weichen Schulter, die Weiss nie erreicht
        ''' und sich bei kleinen Stellungen ueber 0 umkehrt (mehr Belichtung, dunkleres Weiss). 1
        ''' (<see cref="CurrentExposureShapeVersion"/>): die Belichtung als Verschiebung entlang einer
        ''' festen, an der Referenz gemessenen Kurve T, Ausgabe = T(2^Blenden * T^-1(Eingabe))
        ''' (<see cref="ExposureShapeVersion1"/>), farbtonerhaltend nach der RGBTone-Regel (hellster und
        ''' dunkelster Kanal durch die Kurve, der mittlere im Linearlicht anteilig). Monoton in Eingabe
        ''' und Belichtung, Weiss bleibt bei jeder positiven Stellung Weiss. Nur mit Helligkeit 0;
        ''' mit Helligkeit ueber oder unter 0, an RAW und linearem Licht und in Korrekturebenen
        ''' rechnet die Belichtung in beiden Fassungen gleich (nicht gemessen).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Belichtung ungleich 0 (<see cref="ExposureShapeMatters"/>) und wird nur
        ''' dann gespeichert, auch bei einer RAW, wo sie nichts aendert: das Rezept kennt seine Quelle
        ''' nicht. EIN PIXELREGLER, wandert also mit der Belichtung (Eintrag Belichtung,
        ''' AdjustmentEntries); allein zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property ExposureShapeVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ExposureShapeVersion"/>).</summary>
        Public Const CurrentExposureShapeVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Belichtung in diesem Rezept? Nur mit Belichtung ungleich 0.</summary>
        Public Function ExposureShapeMatters() As Boolean
            Return Exposure <> 0.0F
        End Function

        ''' <summary>Die Fassung der Belichtung fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function ExposureShapeVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ExposureShapeMatters() Then Return loaded.ExposureShapeVersion
            Return CurrentExposureShapeVersion
        End Function

        ''' <summary>Rechnet die Kette die Belichtung dieses Rezepts in der Fassung 1, als Verschiebung
        ''' entlang der Kurve (ExposureShapeVersion1)? Nur an einem fertigen Bild (nicht aus der
        ''' RAW-Stufe), mit Belichtung in der Kette und Helligkeit 0. Korrekturebenen setzen die Fassung
        ''' vor dem Rechnen auf 0 (ImageProcessor.PrepareLayerPixelAdjustments).</summary>
        Public Function UsesExposureShapeVersion1() As Boolean
            Return ExposureShapeVersion >= 1 AndAlso ChainExposure() <> 0.0F AndAlso
                   Not ChainExposureInRawStage() AndAlso Not SourceFromRawStage AndAlso Brightness = 0.0F
        End Function

        ''' <summary>Fassung der Raender zur Transparenz, eine fuer alle Stufen, die ihre Nachbarn lesen:
        ''' Klarheit, Struktur, Schaerfe (jedes Verfahren), Rauschminderung (Median und beide
        ''' Fuehrungsfilter), grobe Farbflecken, Dunst, Staub und Kratzer. 0 gilt fuer jedes Rezept ohne das Feld:
        ''' durchsichtige Nachbarn zaehlen als Schwarz, am Rand eines freigestellten Motivs entsteht ein
        ''' Saum. 1 (<see cref="CurrentTransparentEdgeModel"/>): die Stufen rechnen auf einem Bild,
        ''' dessen durchsichtige Stellen mit der Farbe der Umgebung gefuellt sind
        ''' (ImageProcessorTransparentEdge.vb), der Dunst schaetzt nur aus dem, was deckt
        ''' (ImageProcessorTransparentHaze.vb). Dunst und Klarheit messen ihre Reichweite dann an
        ''' der gedeckten Flaeche statt an der Ebene (ImageProcessorTransparentExtent.vb). Ein deckendes Bild rechnet in
        ''' beiden Fassungen gleich.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="MixerVersion"/>. Sie wirkt mit
        ''' jedem dieser Regler (<see cref="TransparentEdgeMatters"/>) und wird nur dann gespeichert; als
        ''' Feld steht sie beim Eintrag Klarheit (AdjustmentEntries) und wandert mit jedem von ihnen.
        ''' Allein zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property TransparentEdgeModel As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="TransparentEdgeModel"/>).</summary>
        Public Const CurrentTransparentEdgeModel As Integer = 1

        ''' <summary>Wirkt die Fassung der Raender zur Transparenz in diesem Rezept?</summary>
        Public Function TransparentEdgeMatters() As Boolean
            Return Clarity <> 0.0F OrElse [Structure] <> 0.0F OrElse Sharpness > 0.0F OrElse FarbrauschGrob > 0.0F OrElse
                   Haze <> 0.0F OrElse DustScratches <> 0.0F OrElse
                   (NoiseReduction > 0.0F AndAlso NoiseReductionMethod <> NoiseReductionMethod.Gaussian)
        End Function

        ''' <summary>Traegt dieses Rezept einen Regler, der sich an einem OBJEKT nach der Ebene statt nach dem
        ''' Objekt richtete (Weichzeichnen, Vignette, Koernung, Tilt-Shift, Rauschen, Farbflecken)? Die
        ''' Fassung wird dann auch am Objekt gespeichert. Am Hauptbild wirkt sie an diesen Reglern nicht und
        ''' haengt dort nicht an ihnen: ein altes Bild mit Vignette bekaeme sonst nie die neuen Raender.</summary>
        Public Function ObjectFrameMatters() As Boolean
            Return Blur > 0.0F OrElse Vignette <> 0.0F OrElse Grain > 0.0F OrElse TiltShiftAmount > 0.0F OrElse
                   AddNoise <> 0.0F OrElse ColorNoiseAdd > 0.0F
        End Function

        ''' <summary>Rechnet ein Objekt mit diesen Anpassungen auf seiner eigenen Ebene und mit seinem
        ''' Rahmen als Bezug (ImageProcessorObjectFrame.vb)?</summary>
        Public Function UsesObjectFrameModel1() As Boolean
            Return TransparentEdgeModel >= 1 AndAlso (TransparentEdgeMatters() OrElse ObjectFrameMatters())
        End Function

        ''' <summary>Die Fassung, die ein geladenes Objekt traegt, oder Nothing, wenn keiner seiner
        ''' Regler daran haengt.</summary>
        Public Shared Function TransparentEdgeModelOfObject(own As ImageAdjustments) As Integer?
            If own Is Nothing OrElse Not (own.TransparentEdgeMatters() OrElse own.ObjectFrameMatters()) Then Return Nothing
            Return own.TransparentEdgeModel
        End Function

        ''' <summary>Die Fassung der Raender fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="MixerVersionOnOpen"/>.</summary>
        Public Shared Function TransparentEdgeModelOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.TransparentEdgeMatters() Then Return loaded.TransparentEdgeModel
            Return CurrentTransparentEdgeModel
        End Function

        ''' <summary>Setzt <paramref name="look"/> einen Regler, an dem die Fassung der Raender haengt,
        ''' anders als <paramref name="neutral"/>?</summary>
        Public Shared Function SetsTransparentEdgeSlider(look As ImageAdjustments, neutral As ImageAdjustments) As Boolean
            If look Is Nothing Then Return False
            If neutral Is Nothing Then Return look.TransparentEdgeMatters()
            Return look.Clarity <> neutral.Clarity OrElse look.[Structure] <> neutral.[Structure] OrElse
                   look.Sharpness <> neutral.Sharpness OrElse look.FarbrauschGrob <> neutral.FarbrauschGrob OrElse
                   look.NoiseReduction <> neutral.NoiseReduction OrElse look.Haze <> neutral.Haze OrElse
                   look.DustScratches <> neutral.DustScratches
        End Function

        ''' <summary>Rechnen die Stufen dieses Rezepts an Raendern zur Transparenz in der Fassung 1?</summary>
        Public Function UsesTransparentEdgeModel1() As Boolean
            Return TransparentEdgeModel >= 1 AndAlso TransparentEdgeMatters()
        End Function

        ''' <summary>Fassung des Farbmischers (HSL-Baender). 0 ist der Weg bis 0.9.97 und gilt fuer jedes
        ''' Rezept ohne das Feld: das Tor der Bandluminanz ist unter L 0,5 das S-Tor mal einem dunklen
        ''' C-Tor und darueber das C-Tor (an L 0,5 springt die Wirkung), die Staerken der Luminanz sind
        ''' die von 2026-10-27, Aqua und Blau blenden von Anker zu Anker. 1
        ''' (<see cref="CurrentMixerVersion"/>): das Tor der Bandluminanz linear in der Buntheit mal
        ''' einem Faktor der Helligkeit ohne Sprung, neu geeichte Staerken der Luminanz und ein eigener
        ''' Uebergang Aqua/Blau fuer alle drei Teile (Diagnostics/Farbmischer, Kandidat k4,
        ''' Reglereichung/ansicht-farbmischer/BERICHT.md). Alle Werte der Fassung 1 stehen fest in
        ''' MixerVersion1. Prozessor und Shader der Punktkette rechnen beide Fassungen.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="ToneRestoreVersion"/>. Die
        ''' Fassung wirkt mit jedem Regler des Farbmischers (<see cref="MixerMatters"/>) und wird nur
        ''' dann gespeichert. Sie haengt nicht an einem einzelnen Band; als Feld steht sie beim Eintrag
        ''' Rot (AdjustmentEntries) und wandert mit jedem Band. Allein zaehlt das Feld nie als
        ''' Bearbeitung. Im XMP bleibt der Farbmischer crs:HueAdjustment*, crs:SaturationAdjustment* und
        ''' crs:LuminanceAdjustment*; die Fassung steht nur im eigenen Rezept.</summary>
        Public Property MixerVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="MixerVersion"/>).</summary>
        Public Const CurrentMixerVersion As Integer = 1

        ''' <summary>Wirkt die Fassung des Farbmischers in diesem Rezept? Mit jedem Band, das einen
        ''' Farbton, eine Saettigung oder eine Luminanz setzt (<see cref="HasHslChanges"/>).</summary>
        Public Function MixerMatters() As Boolean
            Return HasHslChanges()
        End Function

        ''' <summary>Die Fassung des Farbmischers fuer ein Rezept, das der Editor oeffnet: wirkt sie
        ''' darin, seine; sonst die aktuelle. Dieselbe Regel wie <see cref="ToneRestoreVersionOnOpen"/>.</summary>
        Public Shared Function MixerVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.MixerMatters() Then Return loaded.MixerVersion
            Return CurrentMixerVersion
        End Function

        ''' <summary>Setzt <paramref name="look"/> einen Regler des Farbmischers anders als
        ''' <paramref name="neutral"/>?</summary>
        Public Shared Function SetsMixerSlider(look As ImageAdjustments, neutral As ImageAdjustments) As Boolean
            If look Is Nothing Then Return False
            If neutral Is Nothing Then Return look.MixerMatters()
            Return look.RedHue <> neutral.RedHue OrElse look.RedSaturation <> neutral.RedSaturation OrElse look.RedLuminance <> neutral.RedLuminance OrElse
                   look.OrangeHue <> neutral.OrangeHue OrElse look.OrangeSaturation <> neutral.OrangeSaturation OrElse look.OrangeLuminance <> neutral.OrangeLuminance OrElse
                   look.YellowHue <> neutral.YellowHue OrElse look.YellowSaturation <> neutral.YellowSaturation OrElse look.YellowLuminance <> neutral.YellowLuminance OrElse
                   look.GreenHue <> neutral.GreenHue OrElse look.GreenSaturation <> neutral.GreenSaturation OrElse look.GreenLuminance <> neutral.GreenLuminance OrElse
                   look.AquaHue <> neutral.AquaHue OrElse look.AquaSaturation <> neutral.AquaSaturation OrElse look.AquaLuminance <> neutral.AquaLuminance OrElse
                   look.BlueHue <> neutral.BlueHue OrElse look.BlueSaturation <> neutral.BlueSaturation OrElse look.BlueLuminance <> neutral.BlueLuminance OrElse
                   look.PurpleHue <> neutral.PurpleHue OrElse look.PurpleSaturation <> neutral.PurpleSaturation OrElse look.PurpleLuminance <> neutral.PurpleLuminance OrElse
                   look.MagentaHue <> neutral.MagentaHue OrElse look.MagentaSaturation <> neutral.MagentaSaturation OrElse look.MagentaLuminance <> neutral.MagentaLuminance
        End Function

        ''' <summary>Rechnet der Farbmischer in diesem Rezept in der Fassung 1 (Tor ohne Sprung, neue
        ''' Staerken der Luminanz, Uebergang Aqua/Blau)?</summary>
        Public Function UsesMixerVersion1() As Boolean
            Return MixerVersion >= 1 AndAlso MixerMatters()
        End Function

        ''' <summary>Fassung des Saettigungs-Restores der Tonstufe (ImageProcessor, Stufe 3 der
        ''' Punktkette). 0 ist der Weg bis 0.9.96 und gilt fuer jedes Rezept ohne das Feld: ein dunkler
        ''' Bildpunkt bekommt nach der Tonstufe die HSL-Saettigung zurueck, die er davor hatte, bei
        ''' gleicher HSL-Helligkeit. Am einzelnen Bildpunkt hebt das die Farbe des Rauschens mit (buntes
        ''' Farbkorn in gehobenen Schatten), und bei gleicher HSL-Helligkeit wird ein gruener Punkt
        ''' heller als sein Nachbar (Helligkeitsumkehr an Kanten). 1
        ''' (<see cref="CurrentToneRestoreVersion"/>): der Bildpunkt behaelt Helligkeit und Buntheit
        ''' der Tonstufe; dazu kommt, was der Restore der geglaetteten Umgebung an Farbe gibt, im
        ''' Linearlicht bei gehaltener Leuchtdichte, mit einem Chroma-Tor ab 0,014 statt 0,02
        ''' (ImageProcessor.ToneRestoreVersion1).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt mit jedem Regler, der die Tonstufe rechnet (<see cref="ToneRestoreMatters"/>),
        ''' und wird nur dann gespeichert. Sie haengt nicht an einem einzelnen Regler; als Feld steht
        ''' sie beim Eintrag Schwarz (AdjustmentEntries) und wandert mit jedem Tonregler und jeder
        ''' Kurve. Allein zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property ToneRestoreVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ToneRestoreVersion"/>).</summary>
        Public Const CurrentToneRestoreVersion As Integer = 1

        ''' <summary>Wirkt die Fassung des Restores in diesem Rezept? Mit jedem Regler, der die Tonstufe
        ''' immer rechnet: Helligkeit, Kontrast, Lichter, Tiefen, Weiss, Schwarz, Punkt- und
        ''' Kanalkurven. Die Belichtung zaehlt nicht: bei einer RAW rechnet sie in der RAW-Stufe, und
        ''' jede RAW ohne Rezept traegt die Grundbelichtung der Kamera; mit ihr waere schon das blosse
        ''' Oeffnen eine Bearbeitung. Eine Bearbeitung nur mit Belichtung (an einem Bild ohne RAW-Stufe)
        ''' rechnet deshalb in der Fassung 0. Die Mitteltoene zaehlen mit: sie rechnen in der Tonstufe
        ''' (<see cref="Midtones"/>); ein Rezept ohne sie bleibt dabei, wie es war.</summary>
        Public Function ToneRestoreMatters() As Boolean
            Return Brightness <> 0.0F OrElse Contrast <> 0.0F OrElse Highlights <> 0.0F OrElse ShadowsLevel <> 0.0F OrElse
                   Whites <> 0.0F OrElse Blacks <> 0.0F OrElse Midtones <> 0.0 OrElse
                   Not IsIdentityCurve(CurveRgbPoints) OrElse Not IsIdentityCurve(CurveRedPoints) OrElse
                   Not IsIdentityCurve(CurveGreenPoints) OrElse Not IsIdentityCurve(CurveBluePoints)
        End Function

        ''' <summary>Liest der Restore dieses Rezepts die geglaettete Umgebung (Fassung 1 und eine
        ''' Tonstufe)? Dann braucht die Kette eine Basis aus dem ganzen Bild wie die oertlichen Lichter
        ''' und Tiefen (<see cref="UsesLocalToneZones"/>).</summary>
        Public Function ToneRestoreReadsSurround() As Boolean
            Return ToneRestoreVersion >= 1 AndAlso ToneRestoreMatters()
        End Function

        ''' <summary>Die Fassung des Restores fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function ToneRestoreVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ToneRestoreMatters() Then Return loaded.ToneRestoreVersion
            Return CurrentToneRestoreVersion
        End Function

        ''' <summary>Setzt <paramref name="look"/> einen Regler, an dem die Fassung des Restores haengt
        ''' (<see cref="ToneRestoreMatters"/>), gegenueber <paramref name="neutral"/>?</summary>
        Public Shared Function SetsToneRestoreSlider(look As ImageAdjustments, neutral As ImageAdjustments) As Boolean
            If look Is Nothing Then Return False
            Return look.Brightness <> neutral.Brightness OrElse look.Contrast <> neutral.Contrast OrElse
                   look.Highlights <> neutral.Highlights OrElse look.ShadowsLevel <> neutral.ShadowsLevel OrElse
                   look.Whites <> neutral.Whites OrElse look.Blacks <> neutral.Blacks OrElse
                   look.Midtones <> neutral.Midtones OrElse
                   Not String.Equals(look.CurveRgbPoints, neutral.CurveRgbPoints, StringComparison.Ordinal) OrElse
                   Not String.Equals(look.CurveRedPoints, neutral.CurveRedPoints, StringComparison.Ordinal) OrElse
                   Not String.Equals(look.CurveGreenPoints, neutral.CurveGreenPoints, StringComparison.Ordinal) OrElse
                   Not String.Equals(look.CurveBluePoints, neutral.CurveBluePoints, StringComparison.Ordinal)
        End Function

        ''' <summary>Mitteltoene in Blenden, -2 bis +2 (Masken und Korrekturebenen: die Summe mit dem
        ''' Bild ebenso, ImageProcessor.PrepareLayerPixelAdjustments). Hebt oder senkt die mittleren
        ''' Toene einer Region als EINE Verstaerkung im Linearlicht auf alle drei Kanaele, waehrend
        ''' die dunkelsten und hellsten Teile des Bildes stehen bleiben. Abgelesen wird nicht am
        ''' Bildpunkt, sondern an einer groben Fuehrungsebene (Logarithmus der Helligkeit, an sich
        ''' selbst gefiltert); innerhalb einer Region ist der Hub eine Konstante und die Zeichnung
        ''' behaelt ihren Kontrast. Das Gewicht ist eine Glocke ueber der Lage der Region, die Mitte
        ''' nach der Spanne des ganzen Bildes (ImageProcessor.MidtonesParameters). Die Mitteltoene lesen
        ''' die Lage nach den Tiefen, die Lichter danach die Lage nach den Mitteltoenen
        ''' (ImageProcessor, Tonstufe).
        '''
        ''' EIGENES FELD, NICHT XMP-ABBILDBAR: es hat kein crs:-Gegenstueck und steht in einem
        ''' XMP-Preset im eigenen Namensraum (XmpPresetWriter). Bei 0 rechnet die Kette bitgleich
        ''' wie ein Rezept ohne das Feld. EIN PIXELREGLER (Eintrag Mitteltoene unter Licht,
        ''' AdjustmentEntries).</summary>
        Public Property Midtones As Double = 0

        ''' <summary>Die groesste Stellung der Mitteltoene in Blenden, je Richtung.</summary>
        Public Const MidtonesLimitStops As Double = 2.0

        ''' <summary>Fassung der Mitteltoene. Die Werte der Glocke und der Fuehrung stehen fest in
        ''' ImageProcessor.MidtonesParameters.Version1; eine Neueichung ist eine neue Fassung. 0 gilt
        ''' fuer jedes Rezept ohne Mitteltoene; ein Rezept mit Mitteltoenen und ohne Fassung (von Hand
        ''' geschrieben) rechnet in der Fassung 1, die es als erste gab.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Mitteltoenen (<see cref="MidtonesMatters"/>) und wird nur dann
        ''' gespeichert. EIN PIXELREGLER, wandert also mit den Mitteltoenen (Eintrag Mitteltoene,
        ''' AdjustmentEntries); allein zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property MidtonesVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="MidtonesVersion"/>).</summary>
        Public Const CurrentMidtonesVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Mitteltoene in diesem Rezept? Nur mit Mitteltoenen.</summary>
        Public Function MidtonesMatters() As Boolean
            Return Midtones <> 0.0
        End Function

        ''' <summary>Die Fassung der Mitteltoene fuer ein Rezept, das der Editor oeffnet: wirkt sie
        ''' darin, seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function MidtonesVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.MidtonesMatters() Then Return loaded.MidtonesVersion
            Return CurrentMidtonesVersion
        End Function

        ''' <summary>Fassung der Saettigung (<see cref="Saturation"/>). 0 gilt fuer jedes Rezept ohne das
        ''' Feld: eine Farbmatrix auf den Gammawerten des Bildes (ImageProcessor.BuildPointOpColorMatrix).
        ''' 1 (<see cref="CurrentSaturationVersion"/>): in linearem ProPhoto vor der Tonkurve
        ''' (ImageProcessorSaturation.vb). An 57 RAW-Aufnahmen gemessen sinkt der Abstand zur Referenz
        ''' bei +100 von 5,9 auf 2,3, bei +50 von 3,0 auf 1,3, an 23 JPEG von 2,8 auf 0,6 und von 1,7 auf
        ''' 0,6 (Diagnostics/Saettigung).
        '''
        ''' FUER RAWS UND FERTIGE BILDER (JPEG, PNG, TIFF, HEIC): ein fertiges Bild geht auf demselben Weg
        ''' durch die umgekehrte ACR3-Kurve, obwohl es sie nie durchlief; so rechnet auch die Referenz.
        ''' NICHT BEIM FILMNEGATIV (<see cref="UsesSaturationBeforeCurve"/>): die Umkehr entwickelt ohne
        ''' diese Kurve, und eine Referenz dafuer gibt es nicht. Dort rechnet jede Fassung mit der
        ''' Farbmatrix. Die Fassung steht trotzdem im Rezept, damit sie beim Uebertragen mitkommt.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Saettigung (<see cref="SaturationMatters"/>) und wird nur dann
        ''' gespeichert. EIN PIXELREGLER, wandert also mit der Saettigung (Eintrag Saettigung,
        ''' AdjustmentEntries); allein zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property SaturationVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="SaturationVersion"/>).</summary>
        Public Const CurrentSaturationVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Saettigung in diesem Rezept? Nur mit Saettigung.</summary>
        Public Function SaturationMatters() As Boolean
            Return Saturation <> 0.0F
        End Function

        ''' <summary>Rechnet die Kette die Saettigung vor der Tonkurve? In der Fassung 1, gleich woher
        ''' das Bild kommt, nicht beim Filmnegativ. Eine Maskenebene weiss nichts vom Negativ unter ihr;
        ''' sie bekommt dort die Fassung 0 (ImageProcessor.PrepareLayerPixelAdjustments).</summary>
        Public Function UsesSaturationBeforeCurve() As Boolean
            Return SaturationVersion >= 1 AndAlso SaturationMatters() AndAlso Not NegativeEnabled
        End Function

        ''' <summary>Die Fassung der Saettigung fuer ein Rezept, das der Editor oeffnet: wirkt sie
        ''' darin, seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function SaturationVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.SaturationMatters() Then Return loaded.SaturationVersion
            Return CurrentSaturationVersion
        End Function

        ''' <summary>Die Mitteltoene, wie die Kette sie rechnet: auf -2 bis +2 begrenzt, 0 ohne.</summary>
        Public Function MidtonesStops() As Double
            If Double.IsNaN(Midtones) Then Return 0.0
            Return Math.Max(-MidtonesLimitStops, Math.Min(MidtonesLimitStops, Midtones))
        End Function

        ''' <summary>Der Drehpunkt des Kontrasts fuer das QUELLBILD, als sRGB-Grauwert zwischen 0 und
        ''' 1 (RawDecodeService.ContrastPivotForFile); 0 heisst: keiner bekannt, die Kennlinie dreht
        ''' fest. Gesetzt von dem, der das Quellbild liefert, wie <see cref="SourceFromRawStage"/>:
        ''' vom Decode (ImageProcessor.DecodeForRender, DecodeReducedForRender), vom Editor fuer sein
        ''' Arbeitsbild und vom Buendel. Eine Maskenebene bekommt ihn beim Rechnen vom Bild
        ''' (ImageProcessor.ApplyMaskedAdjustmentLayersCore). Eine Eigenschaft des Bildes:
        ''' nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property ContrastPivotInSource As Double = 0.0

        ''' <summary>Der Startwert der Belichtung der Datei, aus der das Quellbild kam, in Punkten des
        ''' Reglers (<see cref="StartExposurePoints"/>). Gelesen vom oberen Ende abgesenkter Lichter
        ''' (<see cref="HighlightsTopEnd"/>): dort zaehlt, was der Nutzer angehoben hat, nicht was die Kamera
        ''' verlangt. Wie <see cref="ContrastPivotInSource"/> eine Eigenschaft des Bildes: nicht
        ''' gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property StartExposureInSource As Single = 0.0F

        ''' <summary>Der Startwert der Belichtung einer RAW ohne Rezept, in Punkten des Reglers.</summary>
        Public Shared Function StartExposurePoints(path As String, chdkVersion As Integer) As Single
            ' In der abgeloesten Fassung 0 einer CHDK-DNG zaehlt die Belichtung von 0 aus.
            If String.IsNullOrWhiteSpace(path) OrElse (chdkVersion = 0 AndAlso RawDecodeService.IsChdkDngFile(path)) Then Return 0.0F
            Return CSng(RawDecodeService.BaselineExposureStops(path, chdkVersion) * ExposurePointsPerStop)
        End Function

        ''' <summary>Dreht der Kontrast dieses Rezepts um den Punkt des Bildes
        ''' (<see cref="ContrastPivotVersion"/> 1)? Nur mit Kontrast, bei einem Quellbild aus der
        ''' RAW-Stufe mit bekanntem Drehpunkt und ohne Filmnegativ; sonst dreht er fest wie in
        ''' Fassung 0.</summary>
        Public Function UsesContrastPivot() As Boolean
            Return ContrastPivotVersion >= 1 AndAlso Contrast <> 0.0F AndAlso SourceFromRawStage AndAlso
                   ExposureBelongsToRawStage() AndAlso ContrastPivotInSource > 0.0 AndAlso ContrastPivotInSource < 1.0
        End Function

        ''' <summary>MESSSCHALTER der Reglereichung: setzt den Faktor von
        ''' <see cref="HighlightsExposureScale"/> fuer jede positive Belichtung fest und gilt dann in
        ''' jeder Fassung. NaN (ab Werk) laesst die Kennlinie gelten. Gesetzt per Reflexion
        ''' (REGLER_LICHTER_BELICHTUNG). Gemessen ist die Kennlinie mit dem Faktor auf jede Stellung
        ''' der Lichter; seit sie gebaut ist, gilt er wie die Kennlinie bei Lichter -100.</summary>
        Friend Shared HighlightsExposureScaleOverride As Double = Double.NaN

        ''' <summary>Stuetzstellen der Kennlinie von <see cref="HighlightsExposureScale"/>: Belichtung
        ''' in der RAW-Stufe in Blendenstufen und der Faktor auf Lichter -100 in der Kette.
        '''
        ''' <para>GEMESSEN (Reglereichung, Messschalter REGLER_LICHTER_BELICHTUNG mit 1, 0,5 und 0,25,
        ''' Wirkung gegen das eigene Nullbild in L 70 bis 85 und 85 bis 95 an die Referenz gelegt): an
        ''' 29 Bildern mit ausgefressenen Lichtern und 57 Eichbildern traf Lichter -100 bei +0,5 mit
        ''' 0,91, bei +1 mit 0,85 bis 0,90, bei +2 mit 0,41 bis 0,55; Lichter -50 traf bei +1 mit 0,93
        ''' und bei +2 mit 0,56 bis 0,94, also etwa mit dem halben Abstand von 1 (deshalb die
        ''' Mischung nach dem Regler in <see cref="ChainHighlights"/>). Ab +3 aendert der Faktor kaum
        ''' noch etwas (unter 1 L, das Bild ist dort weitgehend ausgefressen); die Kennlinie bleibt
        ''' deshalb beim Wert von +2 stehen, statt wieder zu steigen.</para>
        '''
        ''' <para>BIS +1 BLEIBT ES BEI 1: an 25 Bildern aus dem Bestand (Gegenprobe) lag Lichter -100
        ''' bei +1 schon ohne Ruecknahme ueber der Referenz, mit 0,87 noch weiter (L 70 bis 95 um 0,9
        ''' und 0,7 L heller), und ueber alle drei Saetze traf 1 dort besser. Bei +2 trifft 0,48 an
        ''' allen dreien besser als 1 (Gegenprobe L 70 bis 85: 15,0 auf 16,9, Referenz 17,3).</para></summary>
        Private Shared ReadOnly HighlightsExposureScaleEv As Double() = {0.0, 1.0, 2.0}
        Private Shared ReadOnly HighlightsExposureScaleFactor As Double() = {1.0, 1.0, 0.48}

        ''' <summary>Der Faktor auf Lichter -100 in der Kette bei <paramref name="ev"/> Blendenstufen
        ''' Belichtung in der RAW-Stufe (Fassung 1): 1 bei 0 und darunter, dazwischen linear zwischen
        ''' den Stuetzstellen, ueber der letzten deren Wert.</summary>
        Public Shared Function HighlightsExposureScale(ev As Double) As Double
            If ev <= 0.0 Then Return 1.0
            If Not Double.IsNaN(HighlightsExposureScaleOverride) Then Return HighlightsExposureScaleOverride
            Dim last = HighlightsExposureScaleEv.Length - 1
            If ev >= HighlightsExposureScaleEv(last) Then Return HighlightsExposureScaleFactor(last)
            For i = 1 To last
                If ev <= HighlightsExposureScaleEv(i) Then
                    Dim t = (ev - HighlightsExposureScaleEv(i - 1)) / (HighlightsExposureScaleEv(i) - HighlightsExposureScaleEv(i - 1))
                    Return HighlightsExposureScaleFactor(i - 1) + (HighlightsExposureScaleFactor(i) - HighlightsExposureScaleFactor(i - 1)) * t
                End If
            Next
            Return HighlightsExposureScaleFactor(last)
        End Function

        ''' <summary>Der Lichter-Wert, mit dem die Kette rechnet (Kennlinien, Struktur, Buntheit der
        ''' Lichter). Mit angehobenen Lichtern und ohne Belichtung in der RAW-Stufe
        ''' genau <see cref="Highlights"/>; sonst abgesenkte Lichter mal einem Faktor, der von 1 bei
        ''' Lichter 0 linear bis <see cref="HighlightsExposureScale"/> bei Lichter -100 laeuft, nach der
        ''' Belichtung, die das Quellbild in der RAW-Stufe traegt oder die die Kette ihr vorgreift.
        ''' Eine Maskenebene hat keine Belichtung in der RAW-Stufe und rechnet immer mit dem ganzen
        ''' Wert.</summary>
        Public Function ChainHighlights() As Single
            If Highlights >= 0.0F Then Return Highlights
            Dim inRawStage = RawStageExposurePoints()
            If inRawStage <= 0.0F Then Return Highlights
            Dim lowered = Math.Min(1.0, -Highlights / 100.0)
            Dim scale = 1.0 - (1.0 - HighlightsExposureScale(inRawStage / ExposurePointsPerStop)) * lowered
            Return CSng(Highlights * scale)
        End Function

        ''' <summary>Gehoert die Belichtung bei einer RAW-Datei in die RAW-Stufe, unabhaengig davon,
        ''' wo der Regler gerade steht? Die Automatik fragt das, bevor sie einen Wert waehlt.</summary>
        Public Function ExposureBelongsToRawStage() As Boolean
            Return Not NegativeEnabled
        End Function

        ''' <summary>Entwickelt die RAW-Stufe fuer die Umkehr LINEAR, also ohne Grundbelichtung,
        ''' ACR3-Kurve und Lichterschulter? Nur bei eingeschaltetem Negativ. Die Umkehr rechnet dann auf der Durchlaessigkeit des Films
        ''' statt auf einem Bild, dem schon der Look der Kamera aufgepraegt ist.</summary>
        Public Function NegativeDevelopsLinear() As Boolean
            Return NegativeEnabled
        End Function

        ''' <summary>Wie viel Belichtung, in Punkten des Reglers, schon im QUELLBILD steckt. Die
        ''' Reglerkette rechnet nur noch den Rest (<see cref="ChainExposure"/>).
        '''
        ''' Gesetzt von dem, der das Quellbild liefert: vom Decode, wenn er die Belichtung in die
        ''' Rampe der RAW-Stufe gelegt hat (ImageProcessor.DecodeForRender), und vom Editor fuer sein
        ''' Arbeitsbild. Dort bleibt nach dem Einbacken (Retusche, Striche) der Stand des Moments
        ''' stehen; spaetere Aenderungen wirken in der Kette, damit beim ersten Strich nichts springt.
        '''
        ''' Eine Eigenschaft des Bildes, nicht des Looks: nicht gespeichert, nicht auf andere Fotos
        ''' oder Maskenebenen uebertragen (StructuralPropertyNames). 0 rechnet wie bisher.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property ExposureInSource As Single = 0.0F

        ''' <summary>Die Belichtung, die die Reglerkette noch anwenden muss, in Punkten.</summary>
        Public Function ChainExposure() As Single
            Return Exposure - ExposureInSource
        End Function

        ''' <summary>Entsteht das Quellbild mit der Belichtung neu, sobald sie ruht? Gesetzt vom
        ''' Editor fuer sein Arbeitsbild einer entwickelten RAW ohne eingebackenen Inhalt. Dann ist
        ''' <see cref="ChainExposure"/> nur ein Vorgriff auf den Neuaufbau, und die Kette rechnet sie
        ''' wie die RAW-Stufe (Rampe mal Faktor, dann die ACR3-Kurve) statt als Faktor nach allem;
        ''' sonst springt das Bild, wenn das neue Arbeitsbild kommt
        ''' (ImageProcessor.RawStageExposureAt). Wie <see cref="ExposureInSource"/> eine Eigenschaft
        ''' des Bildes: nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property SourceFollowsRawExposure As Boolean = False

        ''' <summary>Der Schwarzabzug der Rampe des Quellbilds als Anteil ihres Weisspunkts bei
        ''' Reglerbelichtung 0 (RawDecodeService.RampBlackShareForFile). Gesetzt vom Editor fuer sein
        ''' Arbeitsbild; gilt nur zusammen mit <see cref="SourceFollowsRawExposure"/>. 0 heisst:
        ''' der Vorgriff rechnet ohne Abzug wie frueher. Wie <see cref="ExposureInSource"/> eine
        ''' Eigenschaft des Bildes: nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property RampBlackShareInSource As Double = 0.0

        ''' <summary>Die Daempfung der Tiefen, mit der die RAW-Stufe das Quellbild entwickelt hat
        ''' (RawDecodeService.ShadowSaturationForFile), oder Nothing. Gesetzt vom Editor wie
        ''' <see cref="RampBlackShareInSource"/>: der Vorgriff auf eine neue Belichtung hebt die
        ''' Daempfung bei der alten Helligkeit auf und daempft bei der neuen, sonst saehe das Bild bis
        ''' zum Neuaufbau anders aus als danach. Nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property ShadowSaturationInSource As Single() = Nothing

        ''' <summary>Zeigt die Schaerfe so, wie das fertige Bild sie in dieser Groesse traegt.
        ''' Gesetzt vom Editor fuer alles, was er nur anzeigt (Szene, Zoom-Detail, Reglerzug), nie
        ''' fuer Export, Kopie oder Speichern. Ist die Quelle kleiner als
        ''' <see cref="SourceWidthPixels"/>, wird die Staerke der Schaerfe nach dem Massstab
        ''' gedaempft (ImageProcessor.SharpnessDisplayFactor); bei voller Groesse aendert sich
        ''' nichts. Eine Eigenschaft der Anzeige, nicht des Looks: nicht gespeichert, nicht
        ''' uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property SharpnessAtOutputScale As Boolean = False

        ''' <summary>Rechnet die Kette ihre Belichtung wie die RAW-Stufe?
        ''' Siehe <see cref="SourceFollowsRawExposure"/>.</summary>
        Public Function ChainExposureInRawStage() As Boolean
            ' Ein linear entwickeltes Quellbild (Filmnegativ, gerade ausgeschaltet) traegt
            ' weder Kurve noch Grundbelichtung; der Vorgriff kann es nicht nachbilden. Bis der
            ' Neuaufbau kommt, rechnet die Kette die Belichtung als Faktor.
            Return SourceFollowsRawExposure AndAlso ExposureBelongsToRawStage() AndAlso
                   KneeInSource <> RawDecodeService.LinearToneKnee
        End Function

        ''' <summary>Mit welchem Knie der Lichterschulter das QUELLBILD entwickelt ist (siehe
        ''' <see cref="RawHighlightKnee"/>). Gesetzt vom Editor fuer sein Arbeitsbild; gilt nur
        ''' zusammen mit <see cref="SourceFollowsRawExposure"/>. Wie <see cref="ExposureInSource"/>
        ''' eine Eigenschaft des Bildes: nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property KneeInSource As Double = RawDecodeService.HighlightRecoveryKnee

        ''' <summary>Kam das Quellbild durch die RAW-Stufe (RawDecodeService.DevelopsThroughRawStage),
        ''' also mit Lichterschulter und dem Knie, das abgesenkte Lichter verschieben? Nur dann gilt
        ''' der Verstaerker der Helligkeitsstruktur ("lumaBoost", ToneSliderCurves.LuminanceDetailGain):
        ''' geeicht ist er an RAW, wo das verschobene Knie sonst Zeichnung nimmt. Ein JPEG, PNG, TIFF
        ''' oder HEIC hat kein solches Knie und bekommt Faktor 1, ebenso ein Filmnegativ
        ''' (<see cref="ExposureBelongsToRawStage"/>). Lineares Licht (OpenEXR, Radiance, TIFF mit
        ''' Gleitkomma) laeuft durch dieselbe Schulter und zaehlt mit.
        '''
        ''' Gesetzt von dem, der das Quellbild liefert: vom Decode (ImageProcessor.DecodeForRender,
        ''' DecodeReducedForRender), vom Editor fuer sein Arbeitsbild und vom Buendel fuer sein
        ''' eingebackenes Arbeitsbild; eine Maskenebene erbt es vom Bild darunter. Vorgabe False: ein
        ''' Bild ohne bekannte Herkunft rechnet wie ein JPEG. Wie <see cref="ExposureInSource"/> eine
        ''' Eigenschaft des Bildes: nicht gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property SourceFromRawStage As Boolean = False

        ''' <summary>Gilt der Verstaerker der Helligkeitsstruktur fuer dieses Rezept? Siehe
        ''' <see cref="SourceFromRawStage"/>.</summary>
        Public Function BoostsLuminanceDetail() As Boolean
            Return SourceFromRawStage AndAlso ExposureBelongsToRawStage()
        End Function

        ''' <summary>Greift die Kette einem Neuaufbau mit anderem Knie vor? Dann rechnet sie die
        ''' Schulter um, bis das neue Arbeitsbild kommt (ImageProcessor.RawStageExposureAt).</summary>
        Public Function ChainFollowsRawKnee() As Boolean
            Return ChainExposureInRawStage() AndAlso KneeInSource <> RawHighlightKnee()
        End Function

        ''' <summary>Wirken Lichter oder Tiefen oertlich? Ihr Hub richtet sich nach der geglaetteten
        ''' Helligkeit der Umgebung statt nach dem Bildpunkt (ImageProcessor.LocalToneBase,
        ''' ToneSliderCurves.DetailGain). Dann haengt ihr Ergebnis an der Umgebung jedes Bildpunkts,
        ''' und ein Ausschnitt rechnet am Rand anders als das ganze Bild. Ebenso die Mitteltoene: sie
        ''' lesen eine grobe Fuehrungsebene aus demselben Raster wie die Basis.</summary>
        Public Function UsesLocalToneZones() As Boolean
            Return Highlights <> 0.0F OrElse ShadowsLevel <> 0.0F OrElse Midtones <> 0.0
        End Function

        ''' <summary>Waehlt ein Tonregler seine Kennlinie nach der Helligkeit des ganzen Bildes? Lichter
        ''' nach dem Median, Tiefen nach dem Anteil heller Bildpunkte, Weiss nach der Spitze
        ''' (ImageProcessor.ToneReference). Dann rechnet ein Ausschnitt mit seiner eigenen Statistik
        ''' anders als das ganze Bild, und wer nur einen Teil rechnet, muss sie hereinreichen. Die
        ''' Mitteltoene haengen ihre Glocke an die Spanne der Fuehrungsebene des ganzen sichtbaren
        ''' Bildes (Median bis 99-%-Wert); ein Ausschnitt haette eine andere. Sie zaehlen deshalb mit,
        ''' und eine Ebene mit ihnen bleibt wie eine mit Lichtern oder Tiefen beim Prozessor.</summary>
        Public Function ReadsImageStatistics() As Boolean
            Return Highlights <> 0.0F OrElse ShadowsLevel <> 0.0F OrElse Whites <> 0.0F OrElse Midtones <> 0.0
        End Function

        ''' <summary>Der Weißpunkt der AUFNAHME als Farbort, für Modell 2. Beide 0 heißt: kein
        ''' Anker bekannt, dann gilt D65 - so wie bei allem, was keine RAW-Datei ist.
        '''
        ''' MITGESPEICHERT, nicht bei jedem Öffnen neu geholt: der gespeicherte Reglerwert ist nur
        ''' zusammen mit seinem Anker deutbar. Käme der Anker jedes Mal frisch aus der Bibliothek,
        ''' würde eine neue libraw-Fassung mit leicht anderen Kameradaten alte Bearbeitungen
        ''' stillschweigend umdeuten.</summary>
        Public Property WhiteBalanceAnchorX As Double = 0
        Public Property WhiteBalanceAnchorY As Double = 0

        ''' <summary>Die Kamera, mit deren zwei Kameramatrizen der Decode das Bild entwickelt und den
        ''' Anker bestimmt hat (Schlüssel von <see cref="CameraIlluminantMatrixTable"/>, etwa
        ''' "Canon|EOS R6"), oder leer. Steht sie da, rechnet der Weißabgleich ab Modell 3 die
        ''' Kameramatrix für das behauptete Licht neu, wie die DNG-Spezifikation
        ''' (<see cref="WhiteBalanceAdaptation.BuildMatrix(WhitePoint, WhitePoint, CameraIlluminantMatrixTable.Entry)"/>).
        ''' Gehört wie der Anker dem Bild.</summary>
        Public Property WhiteBalanceCamera As String = ""

        ''' <summary>Der Weißabgleich, den die Kamera schon in die Daten gerechnet hat, als drei
        ''' Verstärkungen (Rot Grün Blau, Grün = 1, invariant, durch Leerzeichen getrennt), oder
        ''' leer. Nur bei Sonys Größen M und S (Tag 0x7039) und nur zusammen mit
        ''' <see cref="WhiteBalanceCamera"/>. Ab Weißabgleich Modell 5 hebt oder senkt er die
        ''' Helligkeit bei einem eigenen Weißabgleich nach der DNG-Spezifikation
        ''' (<see cref="CameraIlluminantMatrixTable.BakedBalanceGain"/>). Gehört wie der Anker dem
        ''' Bild und wird mit ihm gespeichert.</summary>
        Public Property WhiteBalanceBakedGains As String = ""

        ''' <summary>Die behauptete Farbtemperatur in Kelvin, für Modell 2 an RAW-Dateien. 0 heißt
        ''' „wie aufgenommen", und das ist etwas anderes als 6504: es ist der Anker selbst, also
        ''' garantiert keine Stufe und kein Rundungsrest.
        '''
        ''' Für alles, was keine RAW-Datei ist, bleibt es beim relativen Regler
        ''' (<see cref="Temperature"/>) - dort gibt es keine Aufnahmetemperatur, auf die sich eine
        ''' absolute Zahl beziehen könnte. Dieselbe Aufteilung fährt Adobe mit crs:Temperature
        ''' gegen crs:IncrementalTemperature.</summary>
        Public Property WhiteBalanceKelvin As Double = 0

        ''' <summary>Die Tönung zur absoluten Farbtemperatur, in Punkten wie
        ''' <see cref="Tint"/>. Gilt nur zusammen mit <see cref="WhiteBalanceKelvin"/>.</summary>
        Public Property WhiteBalanceKelvinTint As Double = 0

        Public Property Exposure As Single = 0
        Public Property Brightness As Single = 0
        Public Property Contrast As Single = 0
        Public Property Saturation As Single = 0
        Public Property Highlights As Single = 0
        Public Property ShadowsLevel As Single = 0
        Public Property Whites As Single = 0
        Public Property Blacks As Single = 0
        Public Property Temperature As Single = 0

        ''' <summary>Die relative Tönung: positiv ist Magenta, negativ Grün, in jedem
        ''' Weißabgleichsmodell. In der Datei steht sie in der Form von
        ''' <see cref="TintInFile"/>.</summary>
        <JsonIgnore>
        Public Property Tint As Single = 0

        ''' <summary>Die Tönung, wie sie als "Tint" in jeder Datei steht (.fpx, .fpxmp, Vorlagen,
        ''' Ablage, PSD). Unterhalb von Modell 2 (<see cref="WhiteBalanceModel"/>) ist dort positiv
        ''' GRÜN: so rechneten frühere Fassungen, und die Bedeutung der Zahl in der Datei bleibt, wie
        ''' sie war. Umgeschrieben wird nur beim Lesen und Schreiben, und das Modell daneben sagt, ob:
        ''' eine alte Bearbeitung sieht damit aus wie vorher, doppelt umdrehen kann sich nichts, und
        ''' eine ältere Fassung der Anwendung rechnet eine neue Datei genauso.
        '''
        ''' Privat, damit nur die Serialisierung sie sieht und nicht die Wege, die über die
        ''' öffentlichen Regler laufen.</summary>
        <JsonInclude, JsonPropertyName("Tint")>
        Private Property TintInFile As Single
            Get
                Return TintInFileForm(Tint)
            End Get
            Set(value As Single)
                ' Noch in der Form der Datei; OnDeserialized schreibt sie um.
                Tint = value
            End Set
        End Property

        ''' <summary>Rechnet die Tönung zwischen Regler und Datei um, in beide Richtungen gleich. Von 0
        ''' abgezogen statt negiert, damit aus 0 keine -0 wird.</summary>
        Private Function TintInFileForm(value As Single) As Single
            Return If(WhiteBalanceModel < 2, 0.0F - value, value)
        End Function

        Public Property Sharpness As Single = 0
        ''' <summary>Radius der Unschärfemaske, 0-100. 0 = die bisherige feste 3×3-Maske (Radius ~1);
        ''' höher = größerer Wirkradius, schärft gröbere Strukturen. Bei 0 UND SharpenDetail 0 rechnet
        ''' ApplySharpness bitgenau wie zuvor.</summary>
        Public Property SharpenRadius As Single = 0
        ''' <summary>Detailanhebung der Unschärfemaske, 0-100. 0 = neutral; höher = die feinen
        ''' Hochfrequenzanteile werden stärker herausgearbeitet.</summary>
        Public Property SharpenDetail As Single = 0
        ''' <summary>Kantenmaskierung der Schärfung, 0-100 (Adobes „Maskieren"). 0 = die ganze Fläche wird
        ''' geschärft (bisheriges Verhalten); höher = die Schärfung zieht sich auf die Kanten zurück, glatte
        ''' Flächen wie Himmel und Haut bleiben ruhig. Bei 0 rechnet ApplySharpness bitgenau wie zuvor.</summary>
        Public Property SharpenMasking As Single = 0
        ''' <summary>Das Verfahren der Schaerfung. Radius, Detail und Maskierung gelten fuer beide;
        ''' beim Zurueckrechnen steht Detail fuer die Zahl der Durchlaeufe. Vorgabe bleibt die
        ''' Unschaerfemaske: ein Rezept aus der Zeit vor dem Feld traegt es nicht und muss genauso
        ''' weiterrechnen wie bisher.</summary>
        Public Property SharpenMethod As SharpenMethod = SharpenMethod.UnsharpMask
        ''' <summary>Die Rauschschwelle der Unschaerfemaske als Faktor in Prozent auf die Schwelle,
        ''' die die Stufe aus dem Bild misst (ImageProcessorSharpenThreshold.vb): 0 heisst aus, 75
        ''' ist der Stand fuer eine RAW ohne Rezept (<see cref="UneditedRawSharpenNoiseThreshold"/>).
        ''' Bildpunkte, deren Kontrast unter der Schwelle liegt (das Rauschen glatter Flaechen),
        ''' werden nicht mitgeschaerft; Kanten und Zeichnung darueber voll.
        '''
        ''' VERSIONIERT UEBER DAS FELD: ein Rezept ohne das Feld schaerft wie zuvor, bitgleich, und
        ''' nur <see cref="ForUneditedRaw"/> setzt es. Kein Regler, und keine Entsprechung in crs:
        ''' (das Referenzprogramm hat keine Schwelle): XMP liest und schreibt es nicht. Es wandert
        ''' mit dem Eintrag "Staerke" der Schaerfe (AdjustmentEntries) und zaehlt allein nie als
        ''' Bearbeitung (<see cref="IsEditedComparedTo"/>). Wirkt mit der Unschaerfemaske und mit
        ''' dem Zurueckrechnen in Fassung 1 (<see cref="SharpenDeconvolutionModel"/>, dort mit festem
        ''' Faktor 1, das Feld schaltet nur ein); der Hochpass rechnet ohne.</summary>
        Public Property SharpenNoiseThreshold As Single = 0
        ''' <summary>Der Faktor der Rauschschwelle fuer eine RAW ohne Rezept. Gemessen am Bestand:
        ''' der Rauschzuwachs glatter Flaechen durch die Schaerfung ab Werk faellt damit von 42 auf
        ''' 7 Prozent, die feine Zeichnung bleibt, Kanten gleich schmal.</summary>
        Public Const UneditedRawSharpenNoiseThreshold As Single = 75
        ''' <summary>Fassung der Rauschschwelle (<see cref="SharpenNoiseThreshold"/>): WO Schwelle und
        ''' Maske gemessen werden. 0 ist der Weg am Eingang der Schaerfestufe, hinter Punktkette,
        ''' Klarheit und Rauschminderung, und gilt fuer jedes Rezept ohne das Feld (bitgleich wie vor
        ''' dem Feld). 1 (<see cref="CurrentSharpenNoiseThresholdModel"/>): auf dem Bild vor der
        ''' Punktkette, nach Geometrie und Farbrauschen; Tonregler, Kurven, Klarheit und
        ''' Rauschminderung aendern Schwelle und Maske dann nicht mehr, und findet die Suche keine
        ''' flach genuge Kachel, gilt ihre flachste (ImageProcessorSharpenThreshold.vb). Gemessen am
        ''' 2026-12-06: in Fassung 0 folgt die Schwelle den Tonreglern in beide Richtungen und faellt
        ''' in 8 von 98 Stellungen auf 0.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: mit der Schwelle selbst, also bei jeder RAW ohne
        ''' Rezept (<see cref="ForUneditedRaw"/>) und jedem Rezept, das beim ersten Oeffnen aus einer
        ''' fremden Entwicklung entsteht; wer die Schwelle neu einschaltet, bekommt sie, wer sie hat,
        ''' behaelt seine (<see cref="SharpenNoiseThresholdModelAfter"/>). Gespeichert nur mit
        ''' Schwelle, sonst 0. Es wandert mit dem Eintrag "Staerke" der Schaerfe, zaehlt allein nie als
        ''' Bearbeitung und hat keine Entsprechung in crs:.</summary>
        Public Property SharpenNoiseThresholdModel As Integer = 0
        ''' <summary>Die Fassung, die eine neu eingeschaltete Rauschschwelle bekommt.</summary>
        Public Const CurrentSharpenNoiseThresholdModel As Integer = 1

        ''' <summary>Die Fassung der Rauschschwelle nach einer Aenderung der Schwelle: ohne Schwelle 0;
        ''' hatte das Rezept schon eine, bleibt seine Fassung; sonst die aktuelle.</summary>
        Public Shared Function SharpenNoiseThresholdModelAfter(previousThreshold As Single, previousModel As Integer,
                                                               newThreshold As Single) As Integer
            If newThreshold <= 0 Then Return 0
            If previousThreshold > 0 Then Return previousModel
            Return CurrentSharpenNoiseThresholdModel
        End Function
        ''' <summary>Fassung des Zurueckrechnens (<see cref="SharpenMethod"/> Deconvolution). 0 ist der
        ''' Weg ohne Rauschschwelle und gilt fuer jedes Rezept ohne das Feld, auch wenn es eine
        ''' <see cref="SharpenNoiseThreshold"/> traegt: bis zu dieser Fassung kannte nur die
        ''' Unschaerfemaske die Schwelle, und ein solches Rezept muss bitgleich weiterrechnen. 1
        ''' (<see cref="CurrentSharpenDeconvolutionModel"/>): das Zurueckrechnen bekommt dieselbe
        ''' gemessene Schwelle wie die Unschaerfemaske, aber mit dem festen Faktor 1
        ''' (ImageProcessor.DeconvolutionNoiseThresholdFactor); <see cref="SharpenNoiseThreshold"/>
        ''' schaltet sie dort nur ein (groesser 0) oder aus. Gemessen am Bestand hebt es damit das
        ''' Rauschen glatter Flaechen um 8 statt 65 Prozent, bei voller feiner Zeichnung.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie beim Dunst (<see cref="HazeModel"/>), sobald
        ''' das Zurueckrechnen NEU gewaehlt wird, also das Rezept vorher ein anderes Verfahren hatte
        ''' (<see cref="SharpenDeconvolutionModelAfter"/>). Steht es schon im Rezept, bleibt seine
        ''' Fassung; mit einem anderen Verfahren geht sie auf 0. Es wandert mit dem Eintrag
        ''' "Methode" der Schaerfe (AdjustmentEntries) und zaehlt allein nie als Bearbeitung. Kein
        ''' Regler und keine Entsprechung in crs:.</summary>
        Public Property SharpenDeconvolutionModel As Integer = 0
        ''' <summary>Die Fassung, die ein neu gewaehltes Zurueckrechnen bekommt.</summary>
        Public Const CurrentSharpenDeconvolutionModel As Integer = 1

        ''' <summary>Die Fassung des Zurueckrechnens nach einer neuen Wahl des Verfahrens: ohne
        ''' Zurueckrechnen 0; war es schon gewaehlt, bleibt seine Fassung; sonst die aktuelle.</summary>
        Public Shared Function SharpenDeconvolutionModelAfter(previousMethod As SharpenMethod, previousModel As Integer,
                                                              newMethod As SharpenMethod) As Integer
            If newMethod <> SharpenMethod.Deconvolution Then Return 0
            If previousMethod = SharpenMethod.Deconvolution Then Return previousModel
            Return CurrentSharpenDeconvolutionModel
        End Function
        ''' <summary>Das Glaetten im Panel (frueher dort "Weichzeichnen" genannt): eine
        ''' Rauschminderung, die nach Verfahren entscheidet, was sie anfasst. Entspricht
        ''' crs:LuminanceSmoothing.</summary>
        Public Property NoiseReduction As Single = 0
        ''' <summary>Der Weichzeichner, 0-100: ein Gauss ueber das ganze Bild, dessen Reichweite ein
        ''' ANTEIL der kurzen Bildkante ist und nicht eine Zahl von Bildpunkten. Nur so sieht die
        ''' verkleinerte Vorschau aus wie der Export. Keine Entsprechung in den Presets: Adobe hat
        ''' keinen solchen Regler. Siehe ImageProcessorFilters.ApplyImageBlur.</summary>
        Public Property Blur As Single = 0
        ''' <summary>Kantenerhalt der Rauschreduzierung, 0-100. 0 = die Glaettung gilt ueberall;
        ''' höher = an kontrastreichen Kanten wird das Original zurückgemischt, Details bleiben
        ''' stehen. Wirkt nur bei aktiver NoiseReduction, und in jedem der drei Verfahren gleich.</summary>
        Public Property NoiseReductionDetail As Single = 0
        ''' <summary>VORGABE IST DER ANGEPASSTE FUEHRUNGSFILTER, seit dem 2026-09-16 (davor der feste
        ''' seit dem 2026-09-10). Ein Rezept, das den Wert TRAEGT, behaelt seinen - alle .fpxmp und
        ''' .fpx mit Rauschminderung tun das, sie rechnen also unveraendert weiter. Es aendert sich
        ''' fuer neue Bearbeitungen und fuer Quellen ohne eigene Angabe, etwa ein XMP-Preset: dort
        ''' steht nur die Staerke.</summary>
        Public Property NoiseReductionMethod As NoiseReductionMethod = NoiseReductionMethod.AdaptiveGuided
        ''' Farb-Rauschreduzierung 0-100: glaettet NUR die Farbanteile (Chroma) - Details bleiben
        ''' stehen, Farbflecken verschwinden. Gerade bei der echten RAW-Entwicklung sichtbar, wo die
        ''' Kamera-Vorschau schon entrauscht war. Die Leuchtdichte bleibt erst ab Fassung 1
        ''' (<see cref="ColorNoiseModel"/>) unberuehrt.
        Public Property ColorNoiseReduction As Single = 0

        ''' <summary>Fassung der Farbrauschminderung (<see cref="ColorNoiseReduction"/> ueber 0). 0 ist
        ''' der Weg bis 0.9.95 und gilt fuer jedes Rezept ohne das Feld: festgehalten wird
        ''' (sR + 2 sG + sB) / 4 auf der Wurzel des Linearlichts, nicht die Leuchtdichte, und mit dem
        ''' Farbkorn verschiebt sich die Helligkeit je Bildpunkt (bei ISO 8000 bis 12800 gemessen um
        ''' 0,9 bis 1,3 L*, im Mittel dunkler). 1: nach dem Zusammensetzen bekommt jeder Bildpunkt
        ''' die Leuchtdichte seines Eingangs zurueck, soweit dabei kein Kanal ueber 1 kommt
        ''' (ImageProcessor.ChromaKeepLuminance); in satten blauen Flaechen traegt das Verhaeltnis
        ''' das Rauschen in Gruen auf den Blaukanal (gemessen bis 1,7-fach des Eingangs).
        ''' 2 (<see cref="CurrentColorNoiseModel"/>): wie 1, aber wo der Ausgleich mehr fremdes
        ''' Rauschen auf einen Kanal truege, als die anderen Kanaele selbst tragen (sattes Blau,
        ''' Cyan), kommt er aus der Leuchtdichte im Fenster 5x5; Grau, Rot, Orange, Magenta und
        ''' Gelbgruen rechnen wie 1.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie beim Dunst (<see cref="HazeModel"/>), sobald
        ''' Farbrauschminderung NEU entsteht, das Rezept vorher also keine hatte
        ''' (<see cref="ColorNoiseModelAfter"/>): der Regler im Editor aus null heraus, ein XMP-Preset,
        ''' ein eingebauter Look, die Startwerte einer RAW ohne Rezept (<see cref="ForUneditedRaw"/>)
        ''' und der Start einer fremden Entwicklung (RawSidecarService.ApplyImportedRecipeStart).
        ''' Steht schon Farbrauschminderung im Rezept, bleibt seine Fassung; zurueck auf null geht sie
        ''' auf 0. Gespeicherte Bearbeitungen sehen so bitgleich aus wie zuvor.
        '''
        ''' Allein zaehlt das Feld nie als Bearbeitung (HasPixelAdjustments, IsEditedComparedTo,
        ''' AdjustmentEntries.NonNeutralEntries).</summary>
        Public Property ColorNoiseModel As Integer = 0
        ''' <summary>Die Fassung, die neu hinzugefuegte Farbrauschminderung bekommt (siehe
        ''' <see cref="ColorNoiseModel"/>).</summary>
        Public Const CurrentColorNoiseModel As Integer = 2

        ''' <summary>Die Fassung nach einem neuen Wert der Farbrauschminderung: ohne 0; hatte das
        ''' Rezept schon welche, bleibt seine Fassung; sonst die aktuelle. Die eine Regel fuer Editor,
        ''' XMP-Leser, eingebaute Looks und Startwerte.</summary>
        Public Shared Function ColorNoiseModelAfter(previousAmount As Double, previousModel As Integer, newAmount As Double) As Integer
            If newAmount <= 0 Then Return 0
            If previousAmount > 0 Then Return previousModel
            Return CurrentColorNoiseModel
        End Function

        ''' <summary>Mehrskalige Farbrauschminderung: 0 bis 100. Die dritte Stufe neben Rauschen und
        ''' Farbrauschen - sie holt das GROBFLECKIGE Farbrauschen, an das ein einstufiger Filter nur
        ''' mit einem Radius herankaeme, der alles andere gleich mitfrisst.</summary>
        Public Property FarbrauschGrob As Single = 0

        ''' <summary>Wie grosse Flecken noch erfasst werden: 0 bis 100.</summary>
        Public Property ColorNoiseCoarseScale As Single = 50
        ''' <summary>Farbrauschen HINZUFUEGEN 0-100 - die Plus-Seite desselben Reglers im Panel
        ''' („Farbrauschen" ist bipolar wie „Rauschen": minus entfernt, plus faerbt ein). Getrennt
        ''' gespeichert, damit <see cref="ColorNoiseReduction"/> weiter genau das bleibt, was
        ''' unter crs:ColorNoiseReduction abgelegt wird (0-100 Entfernung) - eine gemeinsame
        ''' Skala mit Vorzeichen haette den Preset-Import zweideutig gemacht.</summary>
        Public Property ColorNoiseAdd As Single = 0
        Public Property DustScratches As Single = 0
        Public Property Haze As Single = 0
        ''' <summary>Fassung des hinzugefuegten Dunstes (<see cref="Haze"/> positiv). Gerechnet wird
        ''' nur noch 1 (<see cref="CurrentHazeModel"/>): der Schleier nimmt die FARBE des gemessenen
        ''' Dunstlichts an, als Median der dunstigsten 0,17 Prozent (ImageProcessor.AddedHazeMap);
        ''' unter warmem Licht wird er warm wie beim Referenzprogramm. 0 (feste, leicht kuehle Toenung)
        ''' ist abgeloest und wird beim Laden gehoben (<see cref="LiftSupersededVersions"/>). Dunst
        ''' entfernen kennt keine Fassung.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: sobald hinzugefuegter Dunst NEU entsteht, also
        ''' das Rezept vorher keinen hatte (<see cref="HazeModelAfter"/>): der Regler im Editor, ein
        ''' XMP-Preset oder eine Beistelldatei beim Einlesen, ein eingebauter Look. Steht schon Dunst
        ''' im Rezept, bleibt seine Fassung, auch wenn der Regler weiter verstellt wird; zurueck auf
        ''' null oder ins Entfernen geht sie auf 0.
        '''
        ''' EIN PIXELREGLER, gehoert also zum Look und wandert mit dem Dunst: Kopieren und Einfuegen,
        ''' Vorlagen (Eintrag Dunst, AdjustmentEntries), Korrekturebenen und Objekte, Stapel. Sonst
        ''' saehe eingefuegter Dunst anders aus als in der Quelle. Allein zaehlt das Feld nie als
        ''' Bearbeitung: ohne hinzugefuegten Dunst ist es bedeutungslos und wird bei jedem Vergleich
        ''' mit dem Neutralwert uebergangen (HasPixelAdjustments, IsEditedComparedTo,
        ''' AdjustmentEntries.NonNeutralEntries).</summary>
        Public Property HazeModel As Integer = 0
        ''' <summary>Die Fassung, die neu hinzugefuegter Dunst bekommt (siehe <see cref="HazeModel"/>).</summary>
        Public Const CurrentHazeModel As Integer = 1

        ''' <summary>Die Fassung nach einer neuen Dunst-Einstellung: ohne hinzugefuegten Dunst 0;
        ''' hatte das Rezept schon welchen, bleibt seine Fassung; sonst die aktuelle. Die eine Regel
        ''' fuer Editor, XMP-Leser und eingebaute Looks.</summary>
        Public Shared Function HazeModelAfter(previousHaze As Double, previousModel As Integer, newHaze As Double) As Integer
            If newHaze <= 0 Then Return 0
            If previousHaze > 0 Then Return previousModel
            Return CurrentHazeModel
        End Function

        Public Property AddNoise As Single = 0
        Public Property [Structure] As Single = 0

        ''' <summary>Fassung der Struktur. 0 gilt fuer jedes Rezept ohne das Feld: eine Unschaerfemaske mit
        ''' kleinem Radius (ImageProcessor.ApplyStructure). 1 (<see cref="CurrentStructureVersion"/>): je
        ''' Kanal ein Fuehrungsfilter als Basis, mit gemessenen Gewichten und einem Radius, der auf einer
        ''' verkleinerten Quelle mitschrumpft (ImageProcessorStructure.vb). Alle Werte der Fassung 1 stehen
        ''' dort fest; eine Neueichung ist eine neue Fassung.
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie bei <see cref="HighlightsShapeVersion"/>. Die
        ''' Fassung wirkt nur mit Struktur (<see cref="StructureMatters"/>) und wird nur dann gespeichert.
        ''' EIN PIXELREGLER, wandert also mit der Struktur (Eintrag Struktur, AdjustmentEntries); eine
        ''' Maskenebene rechnet mit der Fassung des Bildes (<see cref="AdoptImageRecipeVersions"/>). Allein
        ''' zaehlt das Feld nie als Bearbeitung.</summary>
        Public Property StructureVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="StructureVersion"/>).</summary>
        Public Const CurrentStructureVersion As Integer = 1

        ''' <summary>Wirkt die Fassung der Struktur in diesem Rezept? Nur mit Struktur.</summary>
        Public Function StructureMatters() As Boolean
            Return [Structure] <> 0.0F
        End Function

        ''' <summary>Rechnet die Struktur dieses Rezepts mit dem Fuehrungsfilter?</summary>
        Public Function UsesStructureVersion1() As Boolean
            Return StructureVersion >= 1 AndAlso StructureMatters()
        End Function

        ''' <summary>Die Fassung der Struktur fuer ein Rezept, das der Editor oeffnet: wirkt sie darin,
        ''' seine; sonst die aktuelle. Dieselbe Regel wie <see cref="HighlightsShapeVersionOnOpen"/>.</summary>
        Public Shared Function StructureVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.StructureMatters() Then Return loaded.StructureVersion
            Return CurrentStructureVersion
        End Function

        Public Property Glow As Single = 0
        Public Property Vibrance As Single = 0

        ''' KAMERAKALIBRIERUNG (Panel "Kalibrierung", crs:RedHue/RedSaturation/...).
        ''' Dreht und saettigt die drei PRIMAERFARBEN und ist damit das, was vielen Presets ihren
        ''' charakteristischen Farbstich gibt - ohne sie kam ein Preset strukturell unvollstaendig an.
        ''' Alle Werte -100..100. Naeherung: Farbton = Drehung der Primaerfarbe um die Grauachse
        ''' (bis +/-30 Grad), Saettigung = Abstand von der Grauachse. Adobes exakte Rechnung sitzt
        ''' im Kameraprofil und ist nicht oeffentlich; diese Form ist verbreitet und reproduzierbar.
        Public Property CalibrationRedHue As Single = 0
        Public Property CalibrationRedSaturation As Single = 0
        Public Property CalibrationGreenHue As Single = 0
        Public Property CalibrationGreenSaturation As Single = 0
        Public Property CalibrationBlueHue As Single = 0
        Public Property CalibrationBlueSaturation As Single = 0

        ''' Gruen-/Magenta-Verschiebung, die nur die TIEFEN faerbt (crs:ShadowTint).
        Public Property CalibrationShadowTint As Single = 0

        ' ── Weitere Korrekturen (Farbe und Effekte) ─────────────────────────
        '
        ' Kanalmixer und Verlaufsumsetzung (Werkzeug Farbe), Tontrennung und Schwellenwert
        ' (Werkzeug Effekte). Gewoehnliche Pixelregler: sie wirken global UND auf jeder
        ' Korrekturebene mit Maske, ohne eigene Ebenenart. Keiner hat ein crs:-Gegenstueck; ein
        ' XMP-Preset laesst sie deshalb unberuehrt.
        ' Ab Werk neutral: jede Stufe tut erst etwas, wenn ein Wert vom Werkszustand abweicht.
        ' Gerechnet wird in der verschmolzenen Punktkette (ImageProcessorPointOps).

        ''' Kanalmixer: jede Ausgabe ist die Summe der drei Eingaben mal ihrem Anteil in Prozent
        ''' (-200 bis 200) plus eine Konstante (-100 bis 100). Ab Werk 100 auf dem eigenen Kanal.
        Public Property ChannelMixerRedRed As Single = 100
        Public Property ChannelMixerRedGreen As Single = 0
        Public Property ChannelMixerRedBlue As Single = 0
        Public Property ChannelMixerRedConstant As Single = 0
        Public Property ChannelMixerGreenRed As Single = 0
        Public Property ChannelMixerGreenGreen As Single = 100
        Public Property ChannelMixerGreenBlue As Single = 0
        Public Property ChannelMixerGreenConstant As Single = 0
        Public Property ChannelMixerBlueRed As Single = 0
        Public Property ChannelMixerBlueGreen As Single = 0
        Public Property ChannelMixerBlueBlue As Single = 100
        Public Property ChannelMixerBlueConstant As Single = 0
        ''' Monochrom: alle drei Ausgaben sind dieselbe Graumischung aus der Grau-Zeile
        ''' (ab Werk 40/40/20, die uebliche Vorgabe beim Umschalten).
        Public Property ChannelMixerMonochrome As Boolean = False
        Public Property ChannelMixerGrayRed As Single = 40
        Public Property ChannelMixerGrayGreen As Single = 40
        Public Property ChannelMixerGrayBlue As Single = 20
        Public Property ChannelMixerGrayConstant As Single = 0

        ''' Verlaufsumsetzung: die Helligkeit jedes Punktes waehlt eine Farbe auf dem Verlauf von der
        ''' Tiefen- zur Lichterfarbe; STAERKE Prozent davon werden ueberblendet.
        Public Property GradientMapShadowColor As String = "#FF000000"
        Public Property GradientMapHighlightColor As String = "#FFFFFFFF"
        Public Property GradientMapAmount As Single = 0

        ''' Tontrennung: Anzahl der Tonstufen je Kanal, 2 bis 64. 0 = aus.
        Public Property PosterizeLevels As Single = 0

        ''' Schwellenwert: Punkte mit einer Helligkeit ab diesem Wert (1 bis 255) werden weiss, alle
        ''' anderen schwarz. 0 = aus.
        Public Property ThresholdLevel As Single = 0

        ''' <summary>Weicht der Kanalmixer vom Werkszustand ab?</summary>
        Public Function HasChannelMixerChanges() As Boolean
            If ChannelMixerMonochrome Then Return True
            Return ChannelMixerRedRed <> 100 OrElse ChannelMixerRedGreen <> 0 OrElse ChannelMixerRedBlue <> 0 OrElse ChannelMixerRedConstant <> 0 OrElse
                   ChannelMixerGreenRed <> 0 OrElse ChannelMixerGreenGreen <> 100 OrElse ChannelMixerGreenBlue <> 0 OrElse ChannelMixerGreenConstant <> 0 OrElse
                   ChannelMixerBlueRed <> 0 OrElse ChannelMixerBlueGreen <> 0 OrElse ChannelMixerBlueBlue <> 100 OrElse ChannelMixerBlueConstant <> 0
        End Function
        ' ── Objektivkorrektur, uebersteuert je Bild ─────────────────────────
        '
        ' Nothing heisst "wie in den Einstellungen vorgegeben". Bewusst dreiwertig und nicht einfach
        ' Boolean: waere die Vorgabe hier hineinkopiert, wuerde ein spaeter umgestellter Schalter
        ' alle bereits gespeicherten Rezepte nicht mehr erreichen - und man saehe der Datei nicht an,
        ' ob AUS eine Entscheidung war oder nur der damalige Standard.
        Public Property LensDistortion As Boolean? = Nothing
        Public Property LensTca As Boolean? = Nothing
        Public Property LensVignetting As Boolean? = Nothing

        ' Staerke je Korrektur in Prozent, 100 = wie kalibriert. Sie ist noetig, weil die Messwerte
        ' fuer ein OBJEKTIVMODELL gelten, nicht fuer das einzelne Exemplar - und weil sie an einer
        ' anderen Kamera aufgenommen wurden. Am eigenen Referenzfoto lag der Rotkanal bei doppelter
        ' Staerke naeher am Ziel als bei einfacher, der Blaukanal dagegen schlechter; ein fester
        ' Faktor kann das nicht abbilden.
        ''' <summary>Von Hand gewaehltes Objektiv, wenn die Aufnahmedaten KEINES nennen. Dann gibt
        ''' es keinen Objektivnamen, an dem sich eine dauerhafte Zuordnung festmachen liesse - also
        ''' gehoert die Wahl ins Rezept dieses einen Bildes. Nennt das EXIF ein Objektiv, bleibt es
        ''' bei der Zuordnung ueber den Namen, die dann fuer den ganzen Bestand gilt.</summary>
        Public Property LensModel As String = ""

        Public Property LensDistortionAmount As Single = 100
        Public Property LensTcaAmount As Single = 100
        Public Property LensVignettingAmount As Single = 100

        ''' <summary>Feinkorrektur des Farbquerfehlers von Hand, je Kanal -100 bis 100, 0 = nichts.
        ''' Sie wirkt ZUSAETZLICH zum Profil und auch ohne eines: das Profil beschreibt ein
        ''' Objektivmodell, und an einem Exemplar oder einer Brennweite trifft es oft nicht ganz
        ''' (Issue #66: beim RF 24-240 bei 24 mm gibt es im Blau praktisch nichts an, im Bild liegt
        ''' Blau rund einen Pixel zu weit aussen). Positiv heisst, der Kanal liegt zu weit AUSSEN
        ''' und wird nach innen geholt; 100 entspricht einem Faktor von 1,002 (siehe
        ''' LensDataService.FineChromaticAberrationFactor).
        '''
        ''' Spanne und Aufteilung wie Adobes crs:ChromaticAberrationR (Rot/Cyan) und
        ''' crs:ChromaticAberrationB (Blau/Gelb), damit ein Preset sich spaeter abbilden laesst. Die
        ''' Richtung und Skala dort sind nicht nachgemessen; der Import uebernimmt die Zahlen deshalb
        ''' noch nicht.</summary>
        Public Property LensTcaRed As Single = 0
        Public Property LensTcaBlue As Single = 0

        ''' <summary>Woher die Werte von <see cref="LensTcaRed"/> und <see cref="LensTcaBlue"/>
        ''' stammen: die Automatik der Farbsaeume (ChromaticAberrationAutomatic), die sie beim ersten
        ''' Oeffnen einer unbearbeiteten RAW am Bild misst.
        '''
        ''' 0: die Automatik ist nie gelaufen. Das gilt fuer jedes Rezept ohne das Feld; seine Werte
        ''' bleiben, wie sie sind, und es wird nicht nachtraeglich gemessen.
        ''' Groesser null: die Werte hat die Automatik in dieser Fassung gesetzt
        ''' (ChromaticAberrationEstimator.CurrentVersion), auch 0 und 0, wenn sie nichts fand. Sie
        ''' sind keine Bearbeitung, wie die Verzeichnung aus der Objektivkorrektur keine ist
        ''' (<see cref="IsEditedComparedTo"/>), und ein erneutes Oeffnen misst nicht noch einmal.
        ''' <see cref="LensTcaAutoByHand"/>: die Werte gehoeren dem Nutzer, er hat einen der Regler
        ''' bewegt (auch zurueck auf 0, das ist das Abschalten fuer dieses Bild) oder den Knopf
        ''' "Automatisch" gedrueckt. Das ist eine Bearbeitung, und keine Automatik ueberschreibt sie.
        '''
        ''' Gehoert wie die Regler dem BILD (StructuralPropertyNames): es wandert nicht mit
        ''' Anpassungen auf andere Fotos. Stapel und Export messen nie selbst; sie wenden an, was
        ''' im gespeicherten Rezept steht.</summary>
        Public Property LensTcaAuto As Integer = 0
        ''' <summary>Der Wert von <see cref="LensTcaAuto"/>, wenn die beiden Regler dem Nutzer
        ''' gehoeren.</summary>
        Public Const LensTcaAutoByHand As Integer = -1
        ''' <summary>Der Wert von <see cref="LensTcaAuto"/> in einem Rezept, das aus einer fremden
        ''' Entwicklung entstanden ist (XMP-Beistelldatei, Katalog; RawSidecarService.ApplyImportedRecipeStart):
        ''' die Automatik soll beim ersten Oeffnen messen wie bei einer RAW ohne Rezept, obwohl das
        ''' Rezept als Bearbeitung gilt. Beide Regler stehen dabei auf 0; danach steht die Fassung
        ''' der Messung im Feld. Mit abgeschalteter Automatik bleibt der Wert stehen und wirkt nicht.</summary>
        Public Const LensTcaAutoPending As Integer = -2

        ''' <summary>Wie viele Masken der fremden Entwicklung, aus der dieses Rezept entstand, kein
        ''' Gegenstueck haben (XmpMaskService.AddToRecipe). Nur fuer den Hinweis in der Statuszeile des
        ''' Editors; am Bild aendert die Zahl nichts. Der Editor schreibt sie nicht zurueck: mit dem
        ''' ersten eigenen Speichern ist der Hinweis erledigt.</summary>
        Public Property ForeignMasksSkipped As Integer = 0

        ''' <summary>Farbsaum entfernen: der Laengsfehler, die violetten Saeume an harten, hellen
        ''' Kanten (ImageProcessorDefringe.vb). Ab Werk aus, und aus rechnet die Kette bitgleich wie
        ''' ohne die Stufe.
        '''
        ''' Anders als die Objektivkorrektur sitzt die Stufe nicht im Decode, sondern am Anfang der
        ''' Pixelkette, vor der Geometrie. Sie gehoert aber wie jene dem BILD und nicht dem Look:
        ''' sie steht deshalb unter den strukturellen Feldern, wandert nicht auf eine Maskenebene oder
        ''' ein Objekt und wird beim Kopieren von Anpassungen nicht auf andere Fotos uebertragen.
        '''
        ''' Ein Preset mit crs:DefringePurpleAmount ueber 0 schaltet sie beim Import ein, mit 0 aus
        ''' (siehe XmpPresetService.ImportExtras). Eine Staerke gibt es nicht.</summary>
        Public Property DefringePurple As Boolean = False

        ''' <summary>Lichter aus den Rohdaten zurueckholen. Wie die Objektivkorrektur eine Angabe,
        ''' die den DECODE aendert und nicht die Reglerkette: LibRaw entklemmt dann die Lichter,
        ''' die Belichtungsrampe gleicht den Normierungsfaktor aus und rollt oben weich aus.
        '''
        ''' IMMER AN (seit 2026-10-21), ohne Schalter. Gemessen an 29 Bildern mit ausgefressenen
        ''' Lichtern: ohne Rettung waren 41 % der hellen Flaechen reines Weiss, mit ihr 26 % wie beim
        ''' Referenzprogramm. Das Feld bleibt im Rezept, damit aeltere Fassungen es lesen; beim Laden
        ''' wird es auf an gehoben (FpxService.NormalizeLoadedAdjustments). Aus gibt es nur noch fuer
        ''' Messungen, die ausdruecklich ohne Rettung entwickeln (RAW-Anker, Messprogramme).</summary>
        Public Property RawHighlightRecovery As Boolean = True

        ''' <summary>Mit einem gelernten Modell entrauschen, in der RAW-Stufe auf den linearen Daten
        ''' (DenoiseModelService). Wie die Lichterrettung eine Angabe, die den DECODE aendert: die
        ''' Pixel entstehen bei jedem Oeffnen neu aus den Sensordaten, im Rezept steht nur, DASS und
        ''' wie stark entrauscht wird. Nur fuer RAWs mit Bayer-Muster wirksam.
        '''
        ''' Frueher stand ein Entrauschen als gebackener Vorgang in <see cref="BakedOperations"/>;
        ''' ein solches Rezept wird beim Lesen hierher umgestellt
        ''' (DenoiseModelService.MigrateLegacyRecipe).</summary>
        Public Property RawModelDenoise As Boolean = False

        ''' <summary>Die Staerke dazu, 0 bis 100. Sie gilt fuer die HELLIGKEIT, die Farbe wird immer
        ''' voll entrauscht (RawDecodeServiceModelDenoise.vb).</summary>
        Public Property RawModelDenoiseStrength As Single = 70

        ''' <summary>Womit entrauscht wird, zusammen mit <see cref="RawModelDenoiseNetwork"/> (RawDenoiseMethod).
        ''' Leer heisst TreeNet, "mosaic" das eigene Netz auf dem Bayer-Mosaik, "mosaic-xtrans" das auf
        ''' dem X-Trans-Mosaik. Bedeutungslos, solange
        ''' <see cref="RawModelDenoise"/> aus ist.
        '''
        ''' DAS REZEPT GILT, nicht die Einstellung. Ein Rezept ohne das Feld stammt aus der Zeit, als es nur
        ''' TreeNet gab, und behaelt es samt seinem Aussehen; ein Vermerk aus der Zeit der 8-Bit-Modelle
        ''' ebenso. Ein NEU eingeschaltetes Entrauschen bekommt
        ''' <see cref="ModelDenoiseMethodForNewRecipe"/>. Wer ein einzelnes Bild umstellen will,
        ''' entfernt das Entrauschen und schaltet es neu ein. Fehlt das Modell, gilt der Umgang mit fehlenden
        ''' Modellen; auf das andere wird nie still gewechselt.
        '''
        ''' GEHOERT DER DATEI wie das Entrauschen selbst: es wandert nicht mit einem Look
        ''' (StructuralPropertyNames), und allein zaehlt es nie als Bearbeitung (FileOwnedPropertyNames).
        ''' Durch die Decode-Wege reist es an der Wahl (LensDataService.Wahl.ModelDenoiseMethod).</summary>
        Public Property RawModelDenoiseMethod As String = ""
        ''' <summary>Die Fassung des Netzes zu diesem Verfahren; bei TreeNet 0.</summary>
        Public Property RawModelDenoiseNetwork As Integer = 0

        ''' <summary>Das Verfahren dieses Rezepts.</summary>
        Public Function ModelDenoiseMethod() As RawDenoiseMethod
            Return New RawDenoiseMethod(RawModelDenoiseMethod, RawModelDenoiseNetwork)
        End Function

        ''' <summary>Das Entrauschen einschalten, mit Staerke und Verfahren. EINE Stelle, damit keines der
        ''' Felder vergessen wird.</summary>
        Public Sub EnableModelDenoise(strength As Single, method As RawDenoiseMethod)
            RawModelDenoise = True
            RawModelDenoiseStrength = strength
            RawModelDenoiseMethod = method.Name
            RawModelDenoiseNetwork = method.Network
        End Sub

        ''' <summary>Das Verfahren fuer ein NEU eingeschaltetes Entrauschen dieser Datei: das aus den
        ''' Einstellungen (AppSettings.PreferredRawDenoise), wo es rechnen kann. FerrumDenoise heisst dort
        ''' das Netz fuer den Sensor der Datei, Bayer oder X-Trans; ohne einen von beiden bleibt nur
        ''' TreeNet.</summary>
        Public Shared Function ModelDenoiseMethodForNewRecipe(path As String) As RawDenoiseMethod
            Dim preferred = AppSettingsService.NormalizePreferredRawDenoise(AppSettingsService.Load().PreferredRawDenoise)
            If String.Equals(preferred, RawDenoiseMethod.MosaicName, StringComparison.Ordinal) Then
                Return DenoiseModelService.MosaicMethodFor(path)
            End If
            Return RawDenoiseMethod.TreeNet
        End Function

        ''' <summary>Die Staerke fuer den Decode, kleiner null fuer aus.</summary>
        Public Function ModelDenoiseStrengthForDecode() As Double
            If Not RawModelDenoise Then Return -1
            Return Math.Max(0.0, Math.Min(100.0, CDbl(RawModelDenoiseStrength)))
        End Function

        ''' <summary>Den Sensorrand einer RAW abschneiden, so wie Adobe es tut: die aeussersten
        ''' Spalten und Zeilen, die das Demosaic ohne Nachbarn nicht sauber rechnen kann und die
        ''' als farbige Streifen am Rand stehen. Wie breit der Rand ist, steht je Kamera und
        ''' Bildgroesse in Resources/CameraSensorCrops.json; fuer eine Kamera ohne Eintrag tut der
        ''' Schalter nichts.
        '''
        ''' Gehoert in die Objektivkorrektur, weil es wie sie im Decode sitzt und dem BILD gehoert.
        ''' Eine RAW ohne Rezept startet MIT Beschnitt (ForUneditedRaw). Die Vorgabe des Feldes bleibt
        ''' AUS: der Beschnitt verschiebt das Koordinatensystem um den linken und oberen Rand, und
        ''' Zuschnitt, Masken und Objekte eines Rezepts, das ohne ihn entstand, saessen um diese
        ''' Pixel daneben. Ein Rezept aus der Zeit vor dem Feld traegt es nicht und laedt deshalb
        ''' ohne; eines danach traegt es immer ausdruecklich.</summary>
        Public Property RawSensorEdgeCrop As Boolean = False

        ''' <summary>Auf das Seitenverhaeltnis schneiden, das in der Kamera gewaehlt war (3:2, 16:9
        ''' oder 1:1 auf einem 4:3-Sensor und umgekehrt). Die Kamera schreibt den Ausschnitt in die
        ''' RAW, behaelt aber den ganzen Sensor (RawDecodeService.CameraAspectEdgeFor). Aus demselben
        ''' Grund wie beim Sensorrand ist die Vorgabe des Feldes AUS und erst ForUneditedRaw schaltet
        ''' es ein: ein Rezept von vorher wurde am ganzen Sensor bearbeitet, und sein Zuschnitt, seine
        ''' Masken und Objekte saessen sonst daneben.</summary>
        Public Property RawCameraAspectCrop As Boolean = False

        ''' <summary>Fassung der Entwicklung einer DNG, die die Zusatzfirmware CHDK geschrieben hat
        ''' (RawDecodeService.IsChdkDngFile), oder einer Telefon-DNG (RawDecodeService.IsPhoneDngFile:
        ''' Samsung, Apple ProRAW). Fuer jede andere Datei bedeutungslos und dort immer 0
        ''' (RawDecodeService.HasDevelopmentVersion). Der Name steht so in den gespeicherten Rezepten und
        ''' bleibt deshalb, auch seit er beide Arten meint.
        '''
        ''' Eine CHDK-DNG laeuft immer durch die Basisstufe wie jede andere RAW, mit dem
        ''' BaselineExposure der Datei als Startwert der Belichtung und dem festen Versatz fuer CHDK in
        ''' der Grundbelichtung (RawDecodeService.ChdkBaseExposureShiftEv). Ihre Fassung 0 ist
        ''' abgeloest; sie sagt nur noch, dass die Belichtung im Rezept von 0 statt vom Startwert aus
        ''' zaehlt, und wird beim Lesen gehoben (RawSidecarService.LiftChdkDevelopment).
        '''
        ''' Bei einer TELEFON-DNG ist 0 LibRaws eigene 8-Bit-Ausgabe an der Basisstufe vorbei, mit dem
        ''' BaselineExposure der Datei als Startwert (zwei bis drei Stufen bei Samsung), und 1
        ''' (<see cref="CurrentChdkDevelopmentVersion"/>) geht durch die Basisstufe ganz ohne feste
        ''' Grundbelichtung (RawDecodeService.PhoneDngBaseExposureEv).
        '''
        ''' Auch eine VERKLEINERTE CANON-RAW (sRAW, mRAW) traegt sie, wenn die Kameratabelle ihren
        ''' Weisspunkt kennt: 0 entwickelt mit LibRaws festem Hoechstwert, 1 mit dem des Modells
        ''' (RawDecodeServiceCanonSmallRaw.vb).
        '''
        ''' Und die RAW einer SCHWARZWEISSKAMERA: 0 entwickelt mit der Farbmatrix, die LibRaw ihr irrtuemlich
        ''' gibt, 1 ohne sie und immer durch die Basisstufe (RawDecodeServiceMonochrome.vb).
        '''
        ''' WER WELCHE FASSUNG BEKOMMT: eine Datei ohne Rezept entwickelt immer in der aktuellen
        ''' (ForUneditedRaw setzt sie, und ein Decode ohne Wahl nimmt sie), ebenso ein neues Rezept und
        ''' das Zuruecksetzen aller Bearbeitungen im Editor. Ein geladenes Rezept behaelt, was darin
        ''' steht; fehlt das Feld, ist es 0, und die Bearbeitung entwickelt bitgleich wie beim
        ''' Speichern. Ausgenommen ist eine Begleitdatei ohne Bearbeitung (nur Sterne, Etikett,
        ''' Stichwoerter): sie bekommt beim Lesen die aktuelle Fassung, an EINER Stelle
        ''' (RawSidecarService.ApplyChdkVersionOnRead), und in die Datei kommt das erst mit einem
        ''' bewussten Speichern.
        '''
        ''' GEHOERT DER DATEI, nicht dem Look: es wandert nicht mit Kopieren und Einfuegen, Vorlagen
        ''' oder Stapeln auf ein anderes Foto, und allein zaehlt es nie als Bearbeitung
        ''' (StructuralPropertyNames, FileOwnedPropertyNames). Durch die Decode-Wege reist es an der
        ''' Wahl (LensDataService.Wahl.ChdkDevelopmentVersion), wie Sensorrand und Entrauschen.</summary>
        Public Property ChdkDevelopmentVersion As Integer = 0
        ''' <summary>Die Fassung, die eine CHDK-DNG oder Telefon-DNG ohne Rezept und jedes neue Rezept
        ''' einer solchen Datei bekommt (siehe <see cref="ChdkDevelopmentVersion"/>).</summary>
        Public Const CurrentChdkDevelopmentVersion As Integer = 1

        ''' <summary>Die Fassung fuer ein NEUES Rezept dieser Datei: bei einer CHDK-DNG oder
        ''' Telefon-DNG die aktuelle, sonst 0. Eine andere Datei traegt das Feld nie, damit ihre Begleitdatei fuer aeltere
        ''' Fassungen von FerrumPix lesbar bleibt (RawSidecarService.RecipeFieldsSinceFloor).</summary>
        Public Shared Function ChdkDevelopmentVersionForNewRecipe(path As String) As Integer
            If String.IsNullOrWhiteSpace(path) OrElse Not RawDecodeService.HasDevelopmentVersion(path) Then Return 0
            Return CurrentChdkDevelopmentVersion
        End Function

        ''' <summary>Fassung der Farbe heller Flaechen in der RAW-Stufe. Fuer eine Datei, die nicht
        ''' durch die RAW-Stufe laeuft, bedeutungslos.
        '''
        ''' 0 ist der Weg bis 0.9.96 und gilt fuer jedes Rezept ohne das Feld. 1
        ''' (HighlightColorVersion1): der Kanalzug nahe Weiss im Kameraraum nimmt
        ''' ausgefressenen Flaechen das Rosa, und unter abgesenkten Lichtern laeuft die Schulter fuer
        ''' den dunkelsten Kanal gemeinsam mit dem hellsten, helle Flaechen behalten ihre Farbe.
        ''' Gemessen gegen den DNG-Konverter (Diagnostics/Lichterzug, Diagnostics/Hellbunt). Der Zug
        ''' wirkt schon ohne jede Bearbeitung.
        '''
        ''' WER WELCHE FASSUNG BEKOMMT, wie bei <see cref="ChdkDevelopmentVersion"/>: eine Datei ohne
        ''' Rezept entwickelt in der aktuellen (ForUneditedRaw setzt sie, ein Decode ohne Wahl nimmt
        ''' sie), ebenso ein neues Rezept und das Zuruecksetzen aller Bearbeitungen im Editor. Ein
        ''' geladenes Rezept behaelt, was darin steht; fehlt das Feld, ist es 0. Eine Begleitdatei
        ''' ohne Bearbeitung bekommt beim Lesen die aktuelle (RawSidecarService.ApplyChdkVersionOnRead).
        '''
        ''' GEHOERT DER DATEI, nicht dem Look: es wandert nicht mit Kopieren und Einfuegen, Vorlagen
        ''' oder Stapeln, allein zaehlt es nie als Bearbeitung (StructuralPropertyNames,
        ''' FileOwnedPropertyNames), und eine Maskenebene hat keine RAW-Stufe. Durch die Decode-Wege
        ''' reist es an der Wahl (LensDataService.Wahl.HighlightColorVersion). Geschrieben wird es nur,
        ''' wenn es nicht 0 ist (RawSidecarService.RecipeFieldsSinceFloor).</summary>
        Public Property HighlightColorVersion As Integer = 0
        ''' <summary>Die Fassung, die eine RAW ohne Rezept und jedes neue Rezept bekommt (siehe
        ''' <see cref="HighlightColorVersion"/>): 1. Gespeicherte Bearbeitungen ohne das Feld rechnen
        ''' weiter in der Fassung 0.</summary>
        Public Const CurrentHighlightColorVersion As Integer = 1

        ''' <summary>Die Fassung der Farbe heller Flaechen fuer ein NEUES Rezept dieser Datei: bei
        ''' einer RAW die aktuelle, sonst 0 (lineares Licht und gerenderte Bilder haben keine
        ''' Klemmgrenze und keine Schulter der RAW-Stufe).</summary>
        Public Shared Function HighlightColorVersionForNewRecipe(path As String) As Integer
            If String.IsNullOrWhiteSpace(path) OrElse Not RawPreviewService.IsSupportedRaw(path) OrElse
               RawDecodeService.IsLinearLightSource(path) Then Return 0
            Return CurrentHighlightColorVersion
        End Function

        ''' <summary>Fassung der selbsttaetigen Objektivkorrektur an drei Stellen: dem Randabfall aus
        ''' den Kameradaten einer CR3 (CanonLensCurve), dem Abgleich eingebauter Kameras in der DNG
        ''' eines Telefons (LensDataService.BuiltInMatchingDiffers) und dem Objektivprofil an Aufnahmen
        ''' im Crop-Modus (CaptureCropService). Fuer jede andere Datei bedeutungslos und dort immer 0.
        '''
        ''' 0 rechnet ohne all das und gilt fuer jedes Rezept ohne das Feld. 1: kennt das Profil des
        ''' Objektivs keinen Randabfall oder gibt es keines, gilt die Kennlinie der Kamera; und ein
        ''' Telefon bekommt nur das Profil des eigenen Geraets, nicht das eines Wechselobjektivs.
        ''' 2 (<see cref="CropModeLensVersion"/>), nur an Aufnahmen im Crop-Modus: dazu rechnet das Profil
        ''' mit dem Ausschnitt, den die RAW enthaelt, statt mit dem vollen Sensor.
        '''
        ''' Wer welche Fassung bekommt, dass sie der Datei gehoert und wie sie durch die Decode-Wege
        ''' reist: wie bei <see cref="HighlightColorVersion"/>
        ''' (LensDataService.Wahl.CameraVignettingVersion).</summary>
        Public Property CameraVignettingVersion As Integer = 0
        ''' <summary>Die Fassung, die eine betroffene Datei ohne Rezept und jedes neue Rezept einer
        ''' solchen Datei bekommt (siehe <see cref="CameraVignettingVersion"/>).</summary>
        Public Const CurrentCameraVignettingVersion As Integer = 1
        ''' <summary>Dasselbe fuer eine Aufnahme im Crop-Modus, und zugleich die hoechste Fassung. Ein eigener
        ''' Wert, weil Bearbeitungen mit der 1 schon gespeichert sind, auch an solchen Aufnahmen.</summary>
        Public Const CropModeLensVersion As Integer = 2

        ''' <summary>Die Fassung fuer ein NEUES Rezept dieser Datei: im Crop-Modus
        ''' <see cref="CropModeLensVersion"/>, mit Kennlinie in den Kameradaten
        ''' oder bei geaendertem Abgleich der eingebauten Kamera die aktuelle, sonst 0.</summary>
        Public Shared Function CameraVignettingVersionForNewRecipe(path As String) As Integer
            If CaptureCropService.CropFactor(path) > 0.0 Then Return CropModeLensVersion
            Return If(CanonLensCurve.IsPresent(path) OrElse LensDataService.BuiltInMatchingDiffers(path), CurrentCameraVignettingVersion, 0)
        End Function

        ''' <summary>Fassung der Wandlung eines Standbilds mit PQ- oder HLG-Kurve nach SDR (HEIF, AVIF, JPEG XL,
        ''' HdrStillToneMapping). Fuer jede andere Datei bedeutungslos und dort immer 0.
        '''
        ''' 1 (<see cref="CurrentHdrStillVersion"/>) wandelt. -1 (<see cref="SupersededHdrStillVersion"/>) nimmt
        ''' die Zahlen der Datei wie zuvor als sRGB, flach und grau: so bleibt eine Bearbeitung aus der Zeit davor,
        ''' wie sie beim Speichern aussah. 0 heisst NICHT ANGEGEBEN und wandelt ebenfalls. Das ist anders als bei
        ''' <see cref="ChdkDevelopmentVersion"/>, wo 0 der alte Weg ist: viele Wege rechnen ein fertiges Bild mit
        ''' einem leeren Rezept, das seine Datei nicht kennt, und sie sollen das Bild zeigen, wie es ohne Rezept
        ''' aussieht.
        '''
        ''' IN DER DATEI steht nur die 1, und nur an der Bearbeitung eines solchen Bildes
        ''' (<see cref="HdrStillVersionForFile"/>, gesetzt von RawSidecarService und FpxService beim Schreiben). Fehlt
        ''' sie dort, ist die Bearbeitung von vorher, und der Leser setzt -1 (RawSidecarService.MarkHdrStillOnRead).
        ''' Zuruecksetzen aller Bearbeitungen im Editor geht auf die aktuelle.
        '''
        ''' Gehoert der Datei wie die Fassung der CHDK-Entwicklung: es wandert nicht mit Kopieren, Vorlagen oder
        ''' Stapeln und zaehlt allein nie als Bearbeitung. Durch die Decode-Wege reist es an der Wahl
        ''' (LensDataService.Wahl.HdrStillVersion).</summary>
        Public Property HdrStillVersion As Integer = 0
        ''' <summary>Die Fassung eines neuen Rezepts (siehe <see cref="HdrStillVersion"/>).</summary>
        Public Const CurrentHdrStillVersion As Integer = 1
        ''' <summary>Der Weg ohne Wandlung, fuer Bearbeitungen von vorher (siehe <see cref="HdrStillVersion"/>).</summary>
        Public Const SupersededHdrStillVersion As Integer = -1

        ''' <summary>Der Wert, der fuer dieses Rezept in die Datei neben <paramref name="path"/> geht: 1 an der
        ''' Bearbeitung eines Bildes mit PQ oder HLG, sonst 0. Eine Bearbeitung von vorher bleibt ohne Angabe und
        ''' damit fuer aeltere Fassungen von FerrumPix lesbar.</summary>
        Friend Shared Function HdrStillVersionForFile(path As String, version As Integer) As Integer
            If version = SupersededHdrStillVersion OrElse Not HdrStillToneMapping.IsHdrStill(path) Then Return 0
            Return CurrentHdrStillVersion
        End Function

        ''' <summary>Das Kameraprofil (DCP) der RAW-Stufe: Pfad unter dem Profilordner mit "/"
        ''' getrennt (CameraProfileLibrary), leer fuer Standard. Ein Rezept ohne das Feld ist Standard
        ''' und rechnet bitgleich wie vorher.
        '''
        ''' ES IST EINE BEARBEITUNG, aber eine der Datei: es sitzt im Decode wie die Objektivkorrektur
        ''' (StructuralPropertyNames, nie auf eine Maskenebene) und gehoert einer Kamera. Beim
        ''' Einfuegen auf ein anderes Bild, mit einer Vorlage oder im Stapel wird es nach
        ''' <see cref="CameraProfileName"/> auf ein Profil der Zielkamera uebertragen; fehlt dort eines
        ''' gleichen Namens, bleibt das Ziel bei Standard (CameraProfileTransfer). Durch die
        ''' Decode-Wege reist es an der Wahl (LensDataService.Wahl.CameraProfile).</summary>
        Public Property CameraProfile As String
            Get
                Return _cameraProfile
            End Get
            Set(value As String)
                _cameraProfile = If(value, "")
                _cameraProfileKnown = True
            End Set
        End Property
        Private _cameraProfile As String = ""
        ''' Ob dieses Rezept etwas ueber das Kameraprofil sagt: das Feld wurde gesetzt (Editor,
        ''' Leser einer Datei, die es traegt, Uebertragung). Ein Rezept ganz ohne die Felder (alte
        ''' Ablage, alte Vorlage) und ein Auszug ohne den Eintrag Kameraprofil sagen nichts; beim
        ''' Uebertragen bleibt das Ziel dann, wie es ist.
        Private _cameraProfileKnown As Boolean

        ''' <summary>Die Datei, deren Kamera einen Verweis nach Namen (CameraProfileLibrary.NameProfileKey)
        ''' aufloest, fuer Wege ohne eigenen Pfad (Weissabgleich der Punktkette, Pipette). Gesetzt
        ''' von denen, die die Datei kennen (Editor, ImageProcessor.WithExposureInSource); nicht
        ''' gespeichert, nicht uebertragen.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property CameraProfileSourcePath As String = ""

        ''' <summary>Bindet einen Verweis nach Namen an das Profil der Kamera von
        ''' <paramref name="path"/>, wenn er dort eindeutig aufloesbar ist: Pfad und Fingerabdruck
        ''' ins Rezept wie bei einer eigenen Wahl. Danach ist die Bearbeitung an genau dieses Profil
        ''' gebunden; ein spaeter ersetztes gleichnamiges Profil gilt als geaendert. Ein Verweis, der
        ''' sich nicht oder nicht eindeutig aufloesen laesst, bleibt ein Name. True, wenn gebunden.</summary>
        Public Function BindCameraProfileName(path As String) As Boolean
            If Not CameraProfileLibrary.IsNameProfileKey(CameraProfile) OrElse String.IsNullOrWhiteSpace(path) Then Return False
            Dim found = CameraProfileLibrary.ResolveByNameUnique(CameraProfileName, path)
            If found Is Nothing Then Return False
            Dim digest = CameraProfileLibrary.DigestFor(found)
            If digest.Length = 0 Then Return False
            CameraProfile = found.RelativePath
            CameraProfileName = found.ProfileName
            CameraProfileDigest = digest
            Return True
        End Function

        ''' <summary>Traegt dieses Rezept eine Aussage ueber das Kameraprofil (auch "Standard")? Siehe
        ''' <see cref="ApplyTransferredCameraProfileFrom"/>.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Friend ReadOnly Property CameraProfileKnown As Boolean
            Get
                Return _cameraProfileKnown
            End Get
        End Property

        ''' <summary>Vergisst jede Aussage ueber das Kameraprofil: Standard und unbekannt. Fuer einen
        ''' Auszug, der den Eintrag Kameraprofil nicht traegt.</summary>
        Friend Sub ForgetCameraProfile()
            _cameraProfile = ""
            CameraProfileName = ""
            CameraProfileDigest = ""
            CameraProfileToneCurve = False
            CameraProfileXmpDigest = ""
            _cameraProfileKnown = False
        End Sub
        ''' <summary>Der ProfileName aus der Profildatei: Anzeige, Uebertragung auf andere Kameras und
        ''' das Wiederfinden nach einem Umzug.</summary>
        Public Property CameraProfileName As String = ""
        ''' <summary>SHA-256 der Profildatei, klein in Hex. Ein geaendertes Profil unter gleichem Namen
        ''' deutet die Bearbeitung nicht still um: es gilt als fehlend, das Bild entwickelt im Standard
        ''' mit Hinweis. Liegt derselbe Inhalt unter anderem Pfad, wird er dort gefunden.</summary>
        Public Property CameraProfileDigest As String = ""
        ''' <summary>Die Tonkurve des Profils statt der eigenen (Stufe 3 des Plans, ab Werk aus). Wird
        ''' gespeichert, aber noch nicht gerechnet.</summary>
        Public Property CameraProfileToneCurve As Boolean = False
        ''' <summary>Fassung der Reihenfolge von Weissabgleich und Farbtabellen des Kameraprofils
        ''' (HueSatMap, LookTable). 0 gilt fuer jedes Rezept ohne das Feld: die Tabellen wirken mit dem
        ''' Weiss der Aufnahme, ein eigener Weissabgleich verschiebt danach die schon veraenderten
        ''' Farben. 1 (<see cref="CurrentProfileTableOrderVersion"/>): erst der Weissabgleich, dann die
        ''' Tabellen, die HueSatMaps nach dem gewaehlten Weiss gemischt, wie es die DNG-Spezifikation
        ''' beschreibt (ImageProcessorProfileTables.vb). An zehn Kameras gemessen halbiert das bei
        ''' -1500 K den Abstand zur Referenz (Diagnostics/Profilreihenfolge).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wo ein Kameraprofil und ein eigener Weissabgleich
        ''' zusammenkommen (<see cref="ProfileTableOrderMatters"/>), und nur dort wird sie gespeichert.
        ''' Ein Rezept, in dem beides schon zusammenkam, behaelt seine. Ob das Profil Tabellen traegt,
        ''' entscheidet erst die Rechnung: die Datei kann beim Lesen des Rezepts fehlen, und danach
        ''' duerfte sich die Fassung nicht geaendert haben.
        '''
        ''' GEHOERT DEM BILD wie das Profil (StructuralPropertyNames), nicht einer Maskenebene: deren
        ''' eigener Weissabgleich verschiebt das entwickelte Bild. Beim Uebertragen reist sie mit
        ''' (<see cref="SettleProfileTableOrder"/>).</summary>
        Public Property ProfileTableOrderVersion As Integer = 0
        ''' <summary>Die Fassung, die neue Bearbeitungen bekommen (siehe <see cref="ProfileTableOrderVersion"/>).</summary>
        Public Const CurrentProfileTableOrderVersion As Integer = 1

        ''' <summary>Wirkt die Reihenfolge in diesem Rezept? Nur mit Kameraprofil und eigenem
        ''' Weissabgleich.</summary>
        Public Function ProfileTableOrderMatters() As Boolean
            Return Not String.IsNullOrWhiteSpace(_cameraProfile) AndAlso
                   Not CaptureWhiteBalanceService.IsWhiteBalanceUntouched(Me)
        End Function

        ''' <summary>Die Fassung fuer ein Rezept, das der Editor oeffnet: wirkt sie darin, seine; sonst
        ''' die aktuelle.</summary>
        Public Shared Function ProfileTableOrderVersionOnOpen(loaded As ImageAdjustments) As Integer
            If loaded IsNot Nothing AndAlso loaded.ProfileTableOrderMatters() Then Return loaded.ProfileTableOrderVersion
            Return CurrentProfileTableOrderVersion
        End Function

        ''' <summary>Bringt die Fassung nach einer Aenderung von Weissabgleich oder Profil in Ordnung:
        ''' wirkt sie nicht, 0; kam beides mit <paramref name="source"/> und wirkte sie dort, deren; wirkte
        ''' sie im Ziel schon vorher, dessen; sonst die aktuelle.</summary>
        ''' <param name="before">Die Fassung des Ziels vor der Aenderung, Nothing, wenn sie dort nicht
        ''' wirkte (<see cref="EffectiveProfileTableOrder"/>).</param>
        ''' <param name="source">Das Rezept, aus dem der Weissabgleich kam, oder Nothing.</param>
        Public Sub SettleProfileTableOrder(before As Integer?, source As ImageAdjustments)
            If Not ProfileTableOrderMatters() Then
                ProfileTableOrderVersion = 0
            Else
                ProfileTableOrderVersion = If(source?.EffectiveProfileTableOrder(), If(before, CurrentProfileTableOrderVersion))
            End If
        End Sub

        ''' <summary>Setzt <paramref name="look"/> Weissabgleich oder Kameraprofil anders als
        ''' <paramref name="neutral"/>?</summary>
        Public Shared Function SetsProfileTableOrder(look As ImageAdjustments, neutral As ImageAdjustments) As Boolean
            If look Is Nothing Then Return False
            If neutral Is Nothing Then Return look.ProfileTableOrderMatters()
            Return Not look.SameWhiteBalanceSliders(neutral) OrElse
                   Not String.Equals(look.CameraProfile, neutral.CameraProfile, StringComparison.Ordinal) OrElse
                   Not String.Equals(If(look.CameraProfileName, ""), If(neutral.CameraProfileName, ""), StringComparison.Ordinal)
        End Function

        ''' <summary>Die Fassung, wenn sie in diesem Rezept wirkt, sonst Nothing.</summary>
        Public Function EffectiveProfileTableOrder() As Integer?
            If ProfileTableOrderMatters() Then Return ProfileTableOrderVersion
            Return Nothing
        End Function

        ''' <summary>crs:CameraProfileDigest aus einer gelesenen XMP: der Fingerabdruck, den das
        ''' Referenzprogramm nach eigenem Verfahren bildet. Nur mitgelesen und beim Schreiben einer XMP
        ''' unveraendert zurueckgeschrieben, solange das Profil dasselbe ist; jede Wahl eines anderen
        ''' Profils leert es. Gerechnet wird damit nichts.</summary>
        Public Property CameraProfileXmpDigest As String = ""

        Public Property Vignette As Single = 0
        Public Property VignetteTransition As Single = 55
        Public Property VignetteRoundness As Single = 0
        Public Property VignetteFeather As Single = 70
        Public Property VignetteCenterX As Single = 50
        Public Property VignetteCenterY As Single = 50
        ''' <summary>Stil, mit dem eine dunkelnde Vignette wirkt. Standard = ColorPriority = bisheriges
        ''' Verhalten (siehe <see cref="Services.VignetteStyle"/>).</summary>
        Public Property VignetteStyle As VignetteStyle = VignetteStyle.ColorPriority
        ''' <summary>Tilt-Shift: ein scharfes Band durch das Bild, davor und dahinter wachsende
        ''' Unschaerfe, wie bei einer verschwenkten Optik. 0 bis 100, 0 ist aus.</summary>
        Public Property TiltShiftAmount As Single = 0
        ''' <summary>Mitte des scharfen Bandes in Prozent der Bildbreite und -hoehe.</summary>
        Public Property TiltShiftCenterX As Single = 50
        Public Property TiltShiftCenterY As Single = 50
        ''' <summary>Neigung des Bandes in Grad, -90 bis 90. 0 ist waagerecht.</summary>
        Public Property TiltShiftAngle As Single = 0
        ''' <summary>Breite des scharfen Bandes, 0 bis 100 Prozent der Bildausdehnung quer zum Band.</summary>
        Public Property TiltShiftFocus As Single = 20
        ''' <summary>Laenge des Uebergangs von scharf nach voll unscharf, 0 bis 100.</summary>
        Public Property TiltShiftTransition As Single = 40
        Public Property Grain As Single = 0
        ''' <summary>Körnungsgröße, 0-100: ein Anteil der kurzen Kante des Bildes, 0 = feinstes Korn,
        ''' geeicht auf crs:GrainSize.</summary>
        Public Property GrainSize As Single = 0
        ''' <summary>Körnungsfrequenz/Unregelmäßigkeit, 0-100. 0 = gleichmäßiges Korn; höher = eine
        ''' zweite, doppelt so grobe Lage wird eingemischt, geeicht auf crs:GrainFrequency.</summary>
        Public Property GrainFrequency As Single = 0
        ''' <summary>Farbigkeit des Korns, 0-100. 0 = monochromes Korn (derselbe Rauschwert auf R, G
        ''' und B, bisheriges Verhalten und bitgenau unveraendert); hoeher = die drei Kanaele driften
        ''' auseinander, das Korn bekommt farbige Speckles wie ein hoch empfindlicher Farbfilm.
        ''' KEIN Adobe-Gegenstueck: crs:Grain* kennt nur Staerke, Groesse und Frequenz. Der Wert
        ''' steht deshalb nur in .fpxmp und .fpx, ein XMP-Import kann ihn nicht setzen.</summary>
        Public Property GrainColor As Single = 0
        ''' <summary>Fassung der Koernung (<see cref="Grain"/> ueber 0). Gerechnet wird nur noch 1
        ''' (<see cref="CurrentGrainModel"/>): ein weiches Rauschfeld, dessen Korngroesse ein Anteil
        ''' der kurzen Kante des Bildes ist, mit einer zweiten, groeberen Lage fuer die Rauheit, in
        ''' den Mitten am staerksten und zu Schwarz und Weiss hin auslaufend, die Farbe aus drei
        ''' eigenen Feldern (ImageProcessor.ApplyGrainFilm). Vorschau, Export in jeder Groesse und
        ''' Druck zeigen damit dasselbe Korn. 0 (gleichverteilter Streuwert je Zelle von Bildpunkten)
        ''' ist abgeloest und wird beim Laden gehoben (<see cref="LiftSupersededVersions"/>).
        '''
        ''' WANN EIN REZEPT DIE NEUE FASSUNG BEKOMMT: wie beim Dunst (<see cref="HazeModel"/>), sobald
        ''' Korn NEU entsteht, das Rezept vorher also keines hatte (<see cref="GrainModelAfter"/>):
        ''' der Regler im Editor aus null heraus, ein XMP-Preset oder eine Beistelldatei beim
        ''' Einlesen, ein eingebauter Look. Steht schon Korn im Rezept, bleibt seine Fassung, auch
        ''' wenn der Regler weiter verstellt wird; zurueck auf null geht sie auf 0.
        '''
        ''' EIN PIXELREGLER, wandert also mit dem Korn: Kopieren und Einfuegen, Vorlagen (Eintrag
        ''' Staerke der Koernung, AdjustmentEntries), Korrekturebenen und Objekte, Stapel. Allein
        ''' zaehlt das Feld nie als Bearbeitung (HasPixelAdjustments, IsEditedComparedTo,
        ''' AdjustmentEntries.NonNeutralEntries).</summary>
        Public Property GrainModel As Integer = 0
        ''' <summary>Die Fassung, die neu hinzugefuegtes Korn bekommt (siehe <see cref="GrainModel"/>).</summary>
        Public Const CurrentGrainModel As Integer = 1

        ''' <summary>Die Fassung nach einer neuen Staerke der Koernung: ohne Korn 0; hatte das Rezept
        ''' schon welches, bleibt seine Fassung; sonst die aktuelle. Die eine Regel fuer Editor,
        ''' XMP-Leser und eingebaute Looks.</summary>
        Public Shared Function GrainModelAfter(previousGrain As Double, previousModel As Integer, newGrain As Double) As Integer
            If newGrain <= 0 Then Return 0
            If previousGrain > 0 Then Return previousModel
            Return CurrentGrainModel
        End Function

        Public Property Clarity As Single = 0

        ''' <summary>Gescanntes Filmnegativ in ein Positiv umkehren.</summary>
        Public Property NegativeEnabled As Boolean = False
        ''' <summary>Schwarzweiß-Negativ: ein gemeinsamer Basiswert für alle drei Kanäle. Die kanalweise
        ''' Normalisierung würde bei einem Graustufenscan sonst das Kanalrauschen zu einem Farbstich
        ''' aufziehen - es gibt hier keine Maske, die sie herausrechnen müsste.</summary>
        Public Property NegativeMonochrome As Boolean = False
        ''' <summary>Farbe des unbelichteten Filmträgers ("orange Maske") = die hellste Stelle des Scans.
        ''' Leer: wird beim Verarbeiten aus dem Bild geschätzt (siehe AnalyzeFilmNegative).</summary>
        Public Property NegativeBaseColor As String = ""
        ''' <summary>Dichteste (= dunkelste) Stelle des Negativs, entspricht dem hellsten Motivdetail.
        ''' Leer: wird geschätzt.</summary>
        Public Property NegativeDensityColor As String = ""
        ''' <summary>Gradation der Dichtekurve, -100..100 (0 = neutral), wirkt als Gamma 2^(v/100).</summary>
        Public Property NegativeGamma As Single = 0
        ''' <summary>Rechenweg der Umkehr. Gerechnet wird nur noch 2
        ''' (<see cref="CurrentNegativeModel"/>): der Logarithmus laeuft auf linearem Licht in
        ''' Gleitkomma, eine RAW entwickelt die RAW-Stufe dafuer linear
        ''' (<see cref="NegativeDevelopsLinear"/>), danach kommt der Graufarbausgleich aus
        ''' <see cref="NegativeGrayBalance"/>. 0 (Logarithmus auf den kodierten Werten) und 1 (ohne
        ''' Graufarbausgleich) sind abgeloest und werden beim Laden gehoben, mit dem Ausgleich "none":
        ''' so sieht eine Bearbeitung im Modell 1 bitgleich aus wie zuvor
        ''' (<see cref="LiftSupersededVersions"/>). Der Editor setzt es beim Einschalten der Umkehr und
        ''' nimmt es beim Ausschalten auf 0 zurueck.</summary>
        Public Property NegativeModel As Integer = 0
        ''' <summary>Das Modell, das eine neu eingeschaltete Umkehr bekommt (siehe <see cref="NegativeModel"/>).</summary>
        Public Const CurrentNegativeModel As Integer = 2
        ''' <summary>Graufarbausgleich der Umkehr: je eine streng steigende Kurve fuer Rot
        ''' und Blau nach der Umkehr, "r0,...,rK|b0,...,bK" als Stuetzstellen bei k/K; Gruen bleibt.
        ''' Gemessen wie Basis und Dichtepunkt einmal im Editor
        ''' (<see cref="ImageProcessor.MeasureFilmNegativeGrayBalance"/>), damit Vorschau und Export
        ''' gleich rechnen. "none": gemessen, aber das Bild traegt zu wenig Grau, die Umkehr bleibt
        ''' ohne Ausgleich. Leer: wird beim Verarbeiten aus dem Bild gemessen. Im
        ''' Schwarzweiss-Modus ohne Wirkung. Gehoert dem Motiv und wandert beim Uebertragen
        ''' auf ein anderes Bild nicht mit (<see cref="ExtractTransferableAdjustments"/>,
        ''' <see cref="ForgetTransferredNegativeGrayBalance"/>); Clone behaelt ihn.</summary>
        Public Property NegativeGrayBalance As String = ""

        Public Property CurveRgbPoints As String = "0,0;255,255"
        Public Property CurveRedPoints As String = "0,0;255,255"
        Public Property CurveGreenPoints As String = "0,0;255,255"
        Public Property CurveBluePoints As String = "0,0;255,255"
        Public Property CurveLuminancePoints As String = "0,0;255,255"
        Public Property RedHue As Single = 0
        Public Property RedSaturation As Single = 0
        Public Property RedLuminance As Single = 0
        Public Property OrangeHue As Single = 0
        Public Property OrangeSaturation As Single = 0
        Public Property OrangeLuminance As Single = 0
        Public Property YellowHue As Single = 0
        Public Property YellowSaturation As Single = 0
        Public Property YellowLuminance As Single = 0
        Public Property GreenHue As Single = 0
        Public Property GreenSaturation As Single = 0
        Public Property GreenLuminance As Single = 0
        Public Property AquaHue As Single = 0
        Public Property AquaSaturation As Single = 0
        Public Property AquaLuminance As Single = 0
        Public Property BlueHue As Single = 0
        Public Property BlueSaturation As Single = 0
        Public Property BlueLuminance As Single = 0
        Public Property PurpleHue As Single = 0
        Public Property PurpleSaturation As Single = 0
        Public Property PurpleLuminance As Single = 0
        Public Property MagentaHue As Single = 0
        Public Property MagentaSaturation As Single = 0
        Public Property MagentaLuminance As Single = 0
        ''' <summary>Punktfarbe: bis zu acht aufgenommene Farben, jede mit eigener Verschiebung in
        ''' Farbton, Sättigung und Helligkeit (<see cref="PointColorSwatch"/>). Als Text, je Farbfeld
        ''' 20 Zahlen, Felder durch Semikolon getrennt; leer heisst keine Punktfarbe.</summary>
        Public Property PointColors As String = ""
        ''' <summary>Farbgradierung: vier Zonen (Schatten/Mitten/Lichter/Global) mit je Farbton (0-360),
        ''' Sättigung (0-100) und Luminanz (±100). Die Schatten- und Lichter-Felder hießen bis
        ''' SplitToning*: Split-Toning ist die Zweizonen-Variante desselben Werkzeugs, und Adobe hat es
        ''' ab den neueren Prozessversionen genauso in die Farbgradierung überführt (crs:SplitToning* wird beim Import
        ''' weiterhin gelesen, siehe XmpPresetService).</summary>
        Public Property ColorGradeShadowHue As Single = 0
        Public Property ColorGradeShadowSaturation As Single = 0
        Public Property ColorGradeShadowLuminance As Single = 0
        Public Property ColorGradeMidtoneHue As Single = 0
        Public Property ColorGradeMidtoneSaturation As Single = 0
        Public Property ColorGradeMidtoneLuminance As Single = 0
        Public Property ColorGradeHighlightHue As Single = 0
        Public Property ColorGradeHighlightSaturation As Single = 0
        Public Property ColorGradeHighlightLuminance As Single = 0
        Public Property ColorGradeGlobalHue As Single = 0
        Public Property ColorGradeGlobalSaturation As Single = 0
        Public Property ColorGradeGlobalLuminance As Single = 0
        ''' <summary>Verschiebt die Grenze zwischen Schatten- und Lichterzone (±100).</summary>
        Public Property ColorGradeBalance As Single = 0
        ''' <summary>Wie weich die Zonen ineinander übergehen (0-100, 50 = neutral). Wirkt als Exponent
        ''' auf die Zonengewichte: kleiner = die Tönungen bleiben stärker in ihrer Zone, größer = sie
        ''' greifen weiter ineinander. Bei 50 rechnet die Kette exakt wie das frühere Split-Toning.</summary>
        Public Property ColorGradeBlending As Single = 50
        Public Property RotationDegrees As Integer = 0
        ' ── Verzerren (perspektivisch) ──────────────────────────────────────
        '
        ' Alle vier laufen -100..100 und sind bei 0 wirkungslos. Sie gehoeren zur GEOMETRIE, nicht
        ' zu den Reglern: sie veraendern, wo ein Bildpunkt landet, und stehen deshalb unten auch in
        ' der Liste der strukturellen Felder.
        Public Property PerspectiveHorizontal As Single = 0
        Public Property PerspectiveVertical As Single = 0
        Public Property PerspectiveAspect As Single = 0
        Public Property PerspectiveScale As Single = 0

        ' Freie Ecken. Acht Werte in PROZENT der Bildbreite bzw. -hoehe, im Uhrzeigersinn ab links
        ' oben, bei 0 wirkungslos. Sie kommen ZUSAETZLICH zu den vier Reglern: die Regler kippen um
        ' die beiden Achsen (symmetrisch, das braucht man fuer stuerzende Linien), die Ecken
        ' erlauben jede Lage, die eine Homographie hergibt.
        '
        ' Warum beides und nicht nur die Ecken: die vier Regler sind in bestehenden Rezepten
        ' gespeichert und behalten hier ihre Bedeutung unveraendert. Und sie sind der bequemere
        ' Griff fuer den haeufigsten Fall - eine Kante geradeziehen, ohne vier Ecken einzeln zu
        ' treffen. Zwei Wege zur selben Matrix, aber nicht zwei Kopien derselben Formel: die Regler
        ' verschieben die Ecken, danach rechnet EINE Stelle weiter.
        Public Property PerspectiveCorner0X As Single = 0
        Public Property PerspectiveCorner0Y As Single = 0
        Public Property PerspectiveCorner1X As Single = 0
        Public Property PerspectiveCorner1Y As Single = 0
        Public Property PerspectiveCorner2X As Single = 0
        Public Property PerspectiveCorner2Y As Single = 0
        Public Property PerspectiveCorner3X As Single = 0
        Public Property PerspectiveCorner3Y As Single = 0

        ' ── Verzerren (Raster, Linien, Verformen) ───────────────────────────
        '
        ' Was keine Matrix ist, steht als KNOTENRASTER hier: je Rasterpunkt, wohin er wandert, in
        ' Prozent des unbeschnittenen Bildes. Gitter-, Linien- und Hüllenverformung erzeugen alle
        ' dieselbe Form - genau wie bei einem Objekt, und aus demselben Grund: nur ein Raster laesst
        ' sich verketten, ohne fuer jede Paarung von Arten zu ueberlegen, was ihre Verkettung ist.
        '
        ' Frueher wurde stattdessen in die Pixel GEBACKEN. Das kostete die Bearbeitbarkeit (zurueck
        ' ging es nur innerhalb der Sitzung) und war bei RAW und PSD sogar ganz verloren: neben
        ' diesen Dateien liegt nur das Rezept, kein einziges Pixel. Als Rezeptwert laeuft die
        ' Verzerrung jetzt in derselben Geometriestufe wie Beschnitt, Drehung und Perspektive - im
        ' Bildweg UND im Maskenweg, Masken wandern also von selbst mit.
        Public Property ImageWarp As ObjectWarp

        Public Property StraightenDegrees As Single = 0
        Public Property StraightenExpandCanvas As Boolean = False

        ''' <summary>Die Begradigung schneidet die Leinwand auf das groesste Rechteck IM
        ''' SEITENVERHAELTNIS DER VORLAGE, das ganz im gekippten Bild liegt. Damit bleiben keine
        ''' leeren Keile in den Ecken stehen.
        '''
        ''' AB WERK AUS, bewusst so, und das ist zugleich der neutrale
        ''' Wert: ein Rezept aus der Zeit vor diesem Feld kommt damit auf denselben Bildstand wie
        ''' vorher heraus, ohne Umrechnung und ohne Migration.
        '''
        ''' ER GILT NUR OHNE <see cref="StraightenExpandCanvas"/>: die erweiterte Leinwand will die
        ''' Ecken ausdruecklich behalten (und das Zuschneide-Werkzeug stellt jede Begradigung darauf
        ''' um, damit ein Ausschnitt wieder aufziehbar ist). Beide Schalter aus heisst: die Leinwand
        ''' bleibt, wie sie ist, und die gekippten Ecken bleiben leer.
        '''
        ''' Zugeschnitten wird statt hineingezoomt, weil ein Zuschnitt die vorhandenen Pixel
        ''' behaelt; ein Zoom auf dieselbe Bildflaeche muesste sie neu berechnen.</summary>
        Public Property StraightenAutoCrop As Boolean = False
        Public Property FlipHorizontal As Boolean = False
        Public Property FlipVertical As Boolean = False
        Public Property CropLeftPercent As Single = 0
        Public Property CropTopPercent As Single = 0
        Public Property CropRightPercent As Single = 0
        Public Property CropBottomPercent As Single = 0
        Public Property ResizeWidth As Integer = 0
        Public Property ResizeHeight As Integer = 0
        Public Property LockResizeAspect As Boolean = True

        ''' <summary>Zielmasse als KASTEN lesen statt als exakte Groesse (Stapel/Export): das Bild
        ''' wird verhaeltniswahrend eingepasst, ein einzelner Wert begrenzt die laengste Kante.
        ''' Der EDITOR setzt das bewusst NICHT: dort haengen beide Felder am Arbeitsmass VOR dem
        ''' Ausrichten - mit Einpassen kaeme bei erweiterter Leinwand etwas anderes heraus, als
        ''' das Panel anzeigt (4000x3000 + 5 Grad ergab 1908x1500 statt
        ''' 2000x1500). Ausserdem ist "laengste Kante" beim Einzelbild ueberraschend.</summary>
        Public Property ResizeFitInsideBox As Boolean = False

        ''' <summary>Den Kasten aus <see cref="ResizeFitInsideBox"/> nach dem Bild drehen: liegt er quer
        ''' und das Bild steht hoch (oder umgekehrt), werden Breite und Hoehe getauscht. Wirkt nur mit
        ''' zwei Kantenwerten. Aus, wenn das Feld fehlt, und nur geschrieben, wenn es an ist: eine
        ''' gespeicherte Bearbeitung ohne das Feld behaelt so ihre Groesse und ihren Wortlaut.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property ResizeRotateBox As Boolean = False

        ''' <summary>Prozentuale Zielgroesse (&gt;0) statt fester Masse. Wird auf dem TATSAECHLICH
        ''' dekodierten Bild gerechnet - die Masse vorab aus der Datei zu schaetzen ging fuer
        ''' RAW/PSD/.fpx schief (SKCodec kennt sie nicht) und bei EXIF-gedrehten JPEGs lag es um
        ''' die Drehung daneben.</summary>
        Public Property ResizeScalePercent As Double = 0

        ''' <summary>Kein Hochskalieren: ist das Bild bereits kleiner als die Zielmasse, bleibt es
        ''' unveraendert (wie "Don't Enlarge" in Export-Dialogen bzw. das Suffix "&gt;" bei
        ''' ImageMagick). Verhindert vorgetaeuschte Aufloesung in gemischten Stapeln.</summary>
        Public Property NoResizeUpscale As Boolean = False
        Public Property ResizeInterpolation As ResizeInterpolationMode = ResizeInterpolationMode.Bilinear

        ''' <summary>Hochskalieren mit einem gelernten Modell - der Schluessel des Modells, leer heisst
        ''' nichts tun. Siehe <c>UpscaleModelService</c>.
        '''
        ''' Dieses Feld wirkt AUSSCHLIESSLICH im Speicherweg und NICHT in der Vorschaukette. Das ist
        ''' kein Versehen: ein Durchlauf kostet Sekunden bis Minuten, und in der Vorschau liefe er
        ''' bei jeder Reglerbewegung erneut. Es steht hier bei den Groessenfeldern, weil es zur
        ''' Groesse gehoert - angewandt wird es aber wie ein eingebackener Vorgang, VOR der
        ''' Reglerkette. So kann danach noch gewoehnlich auf ein Zielmass verkleinert werden, und
        ''' das ist die richtige Reihenfolge: vom Grossen herunter ist ein Mitteln und verliert
        ''' nichts, umgekehrt wird geraten.</summary>
        Public Property UpscaleModel As String = ""

        Public Property CanvasWidth As Integer = 0
        Public Property CanvasHeight As Integer = 0
        Public Property LockCanvasAspect As Boolean = True
        Public Property CanvasAnchor As String = "Center"
        ''' <summary>Die Hintergrundfarbe des DOKUMENTS, als "#AARRGGBB". Voellig durchsichtig ist
        ''' der Ausgangszustand und aendert nichts.
        '''
        ''' Der Name stammt aus der Zeit, als sie nur die erweiterte Leinwand fuellte. Sie fuellt
        ''' jetzt ALLES, was sonst durchsichtig bliebe: erweiterte Leinwand, leere Ecken von
        ''' Begradigen und Verzerren, weggeradierte Stellen. Deshalb sitzt sie am ENDE der
        ''' Geometriekette - jede Stufe, die Loecher hinterlaesst, waere sonst eine eigene
        ''' Einstellung, und man muesste an jede einzeln denken. Der Feldname bleibt, damit
        ''' gespeicherte Rezepte weiter gelesen werden.</summary>
        Public Property CanvasBackgroundColor As String = "#00000000"
        Public Property FilterPreset As String = "Keine"
        Public Property FilterStrength As Single = 100
        ''' <summary>Die Erweiterungen dieses Rezepts mit ihren Reglerwerten, in der festen Form von
        ''' <see cref="ExtensionRecipe"/>; leer heisst keine. Eine Zeichenkette und keine Liste,
        ''' weil das Rezept ueber seine Eigenschaften kopiert und mit der Vorgabe verglichen wird
        ''' (PixelAdjustmentProperties), siehe dort.</summary>
        Public Property ExtensionSettings As String = ""
        Public Property LutPath As String = ""
        Public Property LutStrength As Single = 100
        Public Property RetouchSpots As New System.Collections.Generic.List(Of RetouchSpot)()
        Public Property Annotations As New System.Collections.Generic.List(Of ImageAnnotation)()
        ''' <summary>Objekt-Gruppen (siehe <see cref="AnnotationGroup"/>). Verwaist eine Gruppe (kein
        ''' Mitglied mehr), wird sie beim nächsten Aufräumen entfernt.</summary>
        Public Property AnnotationGroups As New System.Collections.Generic.List(Of AnnotationGroup)()
        Public Property RasterPaintStrokes As New System.Collections.Generic.List(Of PixelPaintStroke)()
        ''' <summary>Masken werden einmal gespeichert und können von mehreren lokalen Korrekturen benutzt werden.</summary>
        Public Property Masks As New System.Collections.Generic.List(Of ImageMask)()
        Public Property MaskedAdjustmentLayers As New System.Collections.Generic.List(Of MaskedAdjustmentLayer)()
        ''' <summary>Die Lichtquellen des Werkzeugs Beleuchtung (siehe <see cref="LightSource"/>).
        ''' Strukturell wie die Objekte: sie wandern nicht in Korrekturebenen.</summary>
        Public Property LightSources As New System.Collections.Generic.List(Of LightSource)()
        ''' <summary>Die Umgebung des Werkzeugs Beleuchtung in Blendenstufen: hellt oder dunkelt das
        ''' ganze Bild vor den Lichtquellen, wie die Belichtung vor der Tonkurve. Abgedunkelt und
        ''' mit gesetzten Lichtern entsteht eine neu beleuchtete Szene. Strukturell wie die Lichter.</summary>
        Public Property LightAmbient As Double = 0
        ''' <summary>Welche Tiefenkarte zu diesem Rezept gehoert, siehe
        ''' ImageProcessor.SetLightDepthMap. Gesetzt vom Editor, nicht gespeichert: ohne passende
        ''' Karte rechnen tiefenbewusste Lichter wie gewoehnliche.</summary>
        <JsonIgnore>
        Public Property LightDepthToken As String = ""
        ''' <summary>Versionszähler des ARBEITSBILDS: geht in den Base-Cache-Key
        ''' ein und verwirft Pipeline-Caches nach jedem eingebackenen Commit. Kein Bestandteil des
        ''' Rezepts im inhaltlichen Sinn (reiner Cache-Stempel), schadet aber serialisiert nicht.</summary>
        Public Property WorkingImageVersion As Long = 0
        ''' <summary>True, wenn der Radierer (oder transparentes Rastern) Alpha-Löcher ins
        ''' Arbeitsbild gestanzt hat - im .fpx-Rezept persistiert, damit Schachbrett und
        ''' Transparenz-Verhalten das Wiederöffnen überleben.</summary>
        Public Property WorkingImageHasTransparency As Boolean = False
        ''' <summary>Wie viel Belichtung, in Punkten des Reglers, im gespeicherten Arbeitsbild eines
        ''' .fpx-Buendels steckt (retouch.png). Die Belichtung liegt bei RAW in der RAW-Stufe; ein eingebackenes Arbeitsbild traegt deshalb die Belichtung des Moments, und
        ''' die Kette darf beim Wiederoeffnen nur den Rest rechnen (ExposureInSource). Ohne
        ''' Arbeitsbild im Buendel bedeutungslos: dann wird die Basis frisch entwickelt.</summary>
        Public Property WorkingImageExposure As Single = 0.0F

        ''' <summary>Vorgänge, die in die PIXEL gerechnet wurden: Objektentfernen und Hochskalieren
        ''' (siehe <see cref="BakedOperation"/>). In der REIHENFOLGE ihrer Anwendung -
        ''' beim Nachziehen wird sie eingehalten, sonst käme etwas anderes heraus.</summary>
        Public Property BakedOperations As New System.Collections.Generic.List(Of BakedOperation)()

        ''' <summary>Stecken die Vorgänge aus <see cref="BakedOperations"/> bereits in den Pixeln, zu
        ''' denen dieses Rezept gehört?
        '''
        ''' True bei einer .fpx: das Bündel trägt das Arbeitsbild mit allem Eingebackenen.
        ''' False bei einer .fpxmp: daneben liegt nur das Rezept, die Pixel entstehen beim Öffnen neu
        ''' aus den Sensordaten, und die Vorgänge sind noch anzuwenden.
        '''
        ''' Gesetzt wird das NICHT vom Editor, sondern von dem, der schreibt (RawSidecarService bzw.
        ''' FpxService). Der Editor kennt beim Setzen der Vorgänge noch gar nicht, wohin gespeichert
        ''' wird.</summary>
        Public Property BakedOperationsApplied As Boolean = False

        ''' <summary>Fuer jedes Rezept, neben dem kein Arbeitsbild liegt: alle vermerkten Vorgaenge sind
        ''' noch anzuwenden, auch die, die in der Sitzung schon im Arbeitsbild steckten.</summary>
        Friend Sub MarkBakedOperationsOpen()
            BakedOperationsApplied = False
            If BakedOperations Is Nothing Then Return
            For Each operation In BakedOperations
                If operation IsNot Nothing Then operation.InWorkingImage = False
            Next
        End Sub

        ''' <summary>Persistenter Render-Skopus der gespeicherten Auswahlmaske. Im Gegensatz zu
        ''' HasActiveSelection ist dies Bildrezept und kein transient markierter UI-Zustand.</summary>
        Public Property SelectionScopeEnabled As Boolean = False
        ''' <summary>True nur solange die Auswahl im Editor aktiv bearbeitet wird. FPX speichert
        ''' diesen transienten UI-Zustand bewusst als False.</summary>
        Public Property HasActiveSelection As Boolean = False

        ''' <summary>Art der aktiven Auswahl: True = MASKE (rotes Overlay), False = AUSWAHL
        ''' (Laufameisen). Gehoert in den Rueckgaengig-Zustand, weil das Wiederherstellen sie sonst
        ''' raten muesste - und pauschal auf "Auswahl" zurueckfiel. Nach einem Rueckgaengig zeigte
        ''' eine Maske dann Laufameisen statt des roten Overlays.
        '''
        ''' In ein DOKUMENT gehoert sie so wenig wie HasActiveSelection: beim Oeffnen holte sie ein
        ''' rotes Overlay herauf, das zu keiner markierten Ebene mehr gehoerte (siehe
        ''' FpxService.StripTransientSelectionState). Sie ist deshalb auch keine Pixel-Anpassung und
        ''' reist weder mit einer Vorlage noch mit einem Objekt mit.</summary>
        Public Property ActiveSelectionIsMask As Boolean = False
        Public Property SelectionXPercent As Double = 0
        Public Property SelectionYPercent As Double = 0
        Public Property SelectionWidthPercent As Double = 0
        Public Property SelectionHeightPercent As Double = 0
        Public Property SelectionShapeMode As String = "Rectangle"
        Public Property SelectionShapePointsX As Double() = Nothing
        Public Property SelectionShapePointsY As Double() = Nothing
        Public Property SelectionMaskLeft As Integer = 0
        Public Property SelectionMaskTop As Integer = 0
        Public Property SelectionMaskRight As Integer = 0
        Public Property SelectionMaskBottom As Integer = 0
        ' Arbeitsform und Speicherform der Auswahlmaske, dieselbe Regel wie an der Maske: sie steht
        ' EINMAL in AlphaPixels.
        Private ReadOnly _selectionMaskPixels As New AlphaPixels()

        ''' <summary>Die Auswahlmaske als PNG - die SPEICHERFORM. Sie entsteht erst, wenn jemand
        ''' sie liest (Rezept schreiben), und wird beim Laden gesetzt. Wer im Programm mit der
        ''' Auswahl rechnet, nimmt <see cref="SelectionMaskRaster"/>: sonst wuerde bei jedem
        ''' Pinselstrich einmal voll gepackt und beim naechsten Leser wieder entpackt.</summary>
        Public Property SelectionMaskPngBase64 As String
            Get
                Return _selectionMaskPixels.Png
            End Get
            Set(value As String)
                _selectionMaskPixels.Png = value
            End Set
        End Property

        ''' <summary>Die Auswahlmaske im Speicher. Steht in StructuralPropertyNames, gehoert also
        ''' nicht zu den Pixelreglern, und wird nicht mitserialisiert - im Rezept steht das PNG.</summary>
        <JsonIgnore>
        Public Property SelectionMaskRaster As AlphaRaster
            Get
                Return _selectionMaskPixels.Raster
            End Get
            Set(value As AlphaRaster)
                _selectionMaskPixels.Raster = value
            End Set
        End Property

        ''' <summary>Traegt die Auswahl ueberhaupt ein Raster? Antwortet OHNE zu packen.</summary>
        <JsonIgnore>
        Public ReadOnly Property HasSelectionMaskData As Boolean
            Get
                Return _selectionMaskPixels.HasData
            End Get
        End Property

        ''' <summary>Die Auswahlmaske SO WIE SIE LIEGT, ohne eine Umwandlung auszuloesen - das
        ''' Gegenstueck zu <c>ImageMask.StoredRaster</c>/<c>StoredPng</c>. Der Fingerabdruck des
        ''' Renderschluessels liest darueber: er entsteht bei JEDEM Bild, und ueber die
        ''' Eigenschaften gelesen entpackte bzw. packte er die Auswahl dabei jedes Mal neu.</summary>
        Friend ReadOnly Property StoredSelectionMaskRaster As AlphaRaster
            Get
                Return _selectionMaskPixels.StoredRaster
            End Get
        End Property

        Friend ReadOnly Property StoredSelectionMaskPng As String
            Get
                Return _selectionMaskPixels.StoredPng
            End Get
        End Property

        ''' <summary>Uebernimmt die Auswahlmaske eines anderen Rezepts SO WIE SIE VORLIEGT.</summary>
        Friend Sub CopySelectionMaskDataFrom(other As ImageAdjustments)
            If other Is Nothing Then Return
            _selectionMaskPixels.CopyFrom(other._selectionMaskPixels)
        End Sub

        ''' <summary>Weiche Kante der Auswahl in BILDpixeln. Die gespeicherte Maske bleibt hart und
        ''' pixelgenau - weich wird die Kante erst bei der Verwendung (Anpassungs-Skopus, Kopieren, Füllen).
        ''' So lässt sich der Wert jederzeit ändern, ohne die Auswahl neu zu ziehen.</summary>
        Public Property SelectionFeatherPixels As Single = 0

        ''' <summary>True = die Auswahlmaske wurde mit dem Masken-Pinsel gemalt und trägt ihre weiche
        ''' Kante bereits IN den Maskenwerten (weiche Alpha8-Stempel). Dann darf der lazy globale
        ''' Feather (SelectionFeatherPixels) NICHT erneut weichzeichnen, sonst wäre die Kante doppelt
        ''' weich. Für harte geometrische Auswahlen (Rechteck/Ellipse/Lasso/Zauberstab) bleibt es False,
        ''' dort wirkt der globale Feather wie bisher.</summary>
        Public Property SelectionMaskSoftBaked As Boolean = False

        ''' <summary>True = die gemeinsame globale Anpassungsebene (Anpassen, Farbe, Details,
        ''' Effekte und Filter) wird beim Rendern übersprungen. Geometrie, lokale maskierte
        ''' Korrekturen, Retusche und Objekte bleiben davon unberührt.</summary>
        Public Property GlobalAdjustmentsHidden As Boolean = False

        ''' <summary>True = die Hintergrund-Ebene (das Basisbild) wird beim Zusammensetzen ausgeblendet; es
        ''' bleiben nur die Objekt-Ebenen auf transparentem Grund. Strukturell, keine Pixel-Anpassung, und
        ''' gehört NICHT zu den Eigenschaften, die ein einzelnes Objekt mitträgt (siehe StructuralPropertyNames).</summary>
        Public Property BackgroundHidden As Boolean = False

        ''' <summary>Sperren der Hintergrund-Ebene (des Basisbilds), wie sie aus einer PSD kamen:
        ''' Lage und transparente Bildpunkte. Das Basisbild ist kein Objekt und kennt selbst keine
        ''' Sperren - verschieben laesst es sich ohnehin nicht. Gemerkt werden sie nur, damit der
        ''' PSD-Export sie der untersten Ebene zurueckgibt; sonst verloere ein Rundweg sie. Gehoert
        ''' der Datei (FileOwnedPropertyNames), gilt also nicht als Bearbeitung.</summary>
        Public Property BaseLayerLockPosition As Boolean = False
        Public Property BaseLayerLockTransparency As Boolean = False

        ''' <summary>True = die eingebackene Pixel-Ebene wird beim Zusammensetzen uebersprungen, der Render
        ''' laeuft also auf dem UNGEBACKENEN Basisbild. Das ist die Ebene "Retusche und Pinsel" im
        ''' Ebenen-Panel: Retusche, Striche und gerasterte Ebenen liegen alle in EINEM Arbeitsbild
        ''' (siehe WorkingImageService) und lassen sich deshalb nur gemeinsam ausblenden. Strukturell,
        ''' keine Pixel-Anpassung (siehe StructuralPropertyNames).</summary>
        Public Property PixelLayerHidden As Boolean = False

        Public Shared Function IsIdentityCurve(pointsCsv As String) As Boolean
            Return String.IsNullOrWhiteSpace(pointsCsv) OrElse String.Equals(pointsCsv.Trim(), "0,0;255,255", StringComparison.Ordinal)
        End Function

        ''' <summary>Trägt das Rezept ein Farbfeld der Punktfarbe, das etwas ändert?</summary>
        Public Function HasPointColorChanges() As Boolean
            If String.IsNullOrWhiteSpace(PointColors) Then Return False
            Return PointColorSwatch.ParseList(PointColors).Any(Function(s) s.IsActive())
        End Function

        Public Function HasHslChanges() As Boolean
            Return RedHue <> 0 OrElse RedSaturation <> 0 OrElse RedLuminance <> 0 OrElse
                   OrangeHue <> 0 OrElse OrangeSaturation <> 0 OrElse OrangeLuminance <> 0 OrElse
                   YellowHue <> 0 OrElse YellowSaturation <> 0 OrElse YellowLuminance <> 0 OrElse
                   GreenHue <> 0 OrElse GreenSaturation <> 0 OrElse GreenLuminance <> 0 OrElse
                   AquaHue <> 0 OrElse AquaSaturation <> 0 OrElse AquaLuminance <> 0 OrElse
                   BlueHue <> 0 OrElse BlueSaturation <> 0 OrElse BlueLuminance <> 0 OrElse
                   PurpleHue <> 0 OrElse PurpleSaturation <> 0 OrElse PurpleLuminance <> 0 OrElse
                   MagentaHue <> 0 OrElse MagentaSaturation <> 0 OrElse MagentaLuminance <> 0
        End Function

        ''' <summary>Felder, die die STRUKTUR beschreiben: Geometrie, Objekte, Retusche, Auswahl, Quellmaße.
        ''' Alles andere sind Pixel-Anpassungen (Belichtung, Farbe, Details, Effekte, Filter, Kurven, HSL …)
        ''' - und genau die können auch auf ein einzelnes OBJEKT wirken statt aufs Bild (siehe
        ''' <see cref="ImageAnnotation.Adjustments"/>).
        '''
        ''' „Rahmen" steht bewusst hier: er zieht seinen Rand an den BILDkanten. Ein Rahmen um ein Objekt
        ''' wäre etwas anderes und gibt es noch nicht - er bliebe sonst als Rahmen ums ganze Bild stehen,
        ''' während man ein Objekt bearbeitet.</summary>
        ''' <remarks>DER WEISSABGLEICH-ANKER UND SEIN MODELL STEHEN HIER, WEIL SIE DEM BILD GEHÖREN,
        ''' NICHT DEM LOOK. Beim Übertragen von Anpassungen dürfen sie nicht mitwandern: sonst zöge
        ''' ein Look von Foto A das Aufnahmelicht von A auf Foto B, und dieselbe Kelvin-Zahl
        ''' bedeutete dort etwas anderes. Das Zielbild bringt sein Modell selbst mit - eine
        ''' RAW-Datei mit Aufnahme-Weißabgleich das neue, alles andere das alte.
        '''
        ''' UND ES IST DER GRUND, WARUM EIN GEÖFFNETES RAW NICHT ALS BEARBEITET GILT: die Prüfung
        ''' „trägt dieses Rezept überhaupt eine Anpassung" läuft über die Pixel-Eigenschaften. Stünde
        ''' das Modell dort, hätte jede bloß geöffnete RAW-Datei als bearbeitet gezählt, und der
        ''' Sidecar-Import hätte neben jedes Foto eine Rezeptdatei ohne Inhalt gelegt. Die
        ''' Reglerwerte selbst sind Teil des Looks und wandern mit.
        '''
        ''' DIE OBJEKTIVKORREKTUR GEHOERT DEM BILD, wie die Lichterrettung: beide sitzen im Decode.
        ''' Als Pixelregler gezaehlt, wanderte sie beim Umschalten der Regler auf eine Maskenebene
        ''' mit deren Werten ins Bild, und das Bild wurde ohne Korrektur neu entwickelt
        ''' (Nutzerbefund 0.9.53-1). Sie wird damit auch nicht mehr auf andere Fotos uebertragen;
        ''' der Profilname eines Objektivs gehoerte dort ohnehin nicht hin. Clone fuehrt sie deshalb
        ''' ausdruecklich mit.</remarks>
        Private Shared ReadOnly StructuralPropertyNames As New HashSet(Of String)(StringComparer.Ordinal) From {
            "SourceWidthPixels", "SourceHeightPixels", "RecipeCoordinateVersion",
            "WhiteBalanceAnchorX", "WhiteBalanceAnchorY", "WhiteBalanceCamera", "WhiteBalanceBakedGains", "WhiteBalanceModel", "WhiteBalanceMode",
            "RawHighlightRecovery", "RawSensorEdgeCrop", "RawCameraAspectCrop", "ChdkDevelopmentVersion", "HighlightColorVersion", "CameraVignettingVersion", "HdrStillVersion",
            "CameraProfile", "CameraProfileName", "CameraProfileDigest", "CameraProfileToneCurve", "CameraProfileXmpDigest", "CameraProfileSourcePath", "ProfileTableOrderVersion", "ExposureInSource", "SourceFollowsRawExposure", "KneeInSource", "SourceFromRawStage", "ContrastPivotInSource",
            "RampBlackShareInSource", "StartExposureInSource", "ShadowSaturationInSource", "SharpnessAtOutputScale", "RawModelDenoise", "RawModelDenoiseStrength", "RawModelDenoiseMethod", "RawModelDenoiseNetwork",
            "LensDistortion", "LensTca", "LensVignetting", "LensModel",
            "LensDistortionAmount", "LensTcaAmount", "LensVignettingAmount", "LensTcaRed", "LensTcaBlue", "LensTcaAuto",
            "DefringePurple", "ForeignMasksSkipped",
            "UnknownFields", "StartValueFields", "ExposureOnStartValue", "KelvinHasRelativeForm", "SetsWhiteBalance",
            "WorkingImageVersion", "WorkingImageHasTransparency", "WorkingImageExposure",
            "GeometryOperations",
            "BakedOperations", "BakedOperationsApplied",
            "RotationDegrees", "StraightenDegrees", "StraightenExpandCanvas", "StraightenAutoCrop", "FlipHorizontal", "FlipVertical",
            "PerspectiveHorizontal", "PerspectiveVertical", "PerspectiveAspect", "PerspectiveScale",
            "PerspectiveCorner0X", "PerspectiveCorner0Y", "PerspectiveCorner1X", "PerspectiveCorner1Y",
            "PerspectiveCorner2X", "PerspectiveCorner2Y", "PerspectiveCorner3X", "PerspectiveCorner3Y",
            "ImageWarp",
            "CropLeftPercent", "CropTopPercent", "CropRightPercent", "CropBottomPercent",
            "ResizeWidth", "ResizeHeight", "LockResizeAspect", "ResizeFitInsideBox", "ResizeRotateBox", "ResizeScalePercent", "NoResizeUpscale", "ResizeInterpolation",
            "UpscaleModel",
            "CanvasWidth", "CanvasHeight", "LockCanvasAspect", "CanvasAnchor", "CanvasBackgroundColor",
            "RetouchSpots", "Annotations", "AnnotationGroups", "RasterPaintStrokes", "Masks", "MaskedAdjustmentLayers",
            "LightSources", "LightAmbient", "LightDepthToken",
            "SelectionScopeEnabled", "HasActiveSelection", "ActiveSelectionIsMask",
            "SelectionXPercent", "SelectionYPercent", "SelectionWidthPercent",
            "SelectionHeightPercent", "SelectionShapeMode", "SelectionShapePointsX", "SelectionShapePointsY",
            "SelectionMaskLeft", "SelectionMaskTop", "SelectionMaskRight", "SelectionMaskBottom",
            "SelectionMaskPngBase64", "SelectionMaskRaster", "HasSelectionMaskData", "SelectionFeatherPixels", "SelectionMaskSoftBaked", "GlobalAdjustmentsHidden", "BackgroundHidden", "PixelLayerHidden",
            "BaseLayerLockPosition", "BaseLayerLockTransparency"
        }

        ''' <summary>Startwert des Reglers fuer grobe Farbflecken bei einer RAW-Datei ohne Rezept: AUS.
        '''
        ''' Bis 0.9.54 stand hier 30, begruendet am M50-Portraet (30 nahm dort 59 Prozent des
        ''' Farbrauschens). Nachgemessen am 2026-09-29 an sechs RAWs von ISO 125 bis 12800, gegen Adobes
        ''' Vorschau derselben Dateien (Pruefstand "MESSUNG Farbrausch-Startwert gegen Adobe"):
        ''' - bei hoher ISO nahm 30 nur 10 bis 13 Prozent des Farbrauschens (M50 ISO 12800, A7R IV
        '''   ISO 2500), also gerade dort am wenigsten, wofuer die Vorgabe gedacht war;
        ''' - bei niedriger ISO gibt es kaum Farbrauschen (A7 III ISO 125: wie Adobe), aber die Stufe
        '''   nahm drei Viertel der echten Farbzeichnung mit, die Adobe behaelt;
        ''' - und sie kostete bei jedem Bildwechsel 0,5 bis 0,8 s, bei 61 MP ganze Sekunden.
        ''' Die einstufige Farbrauschminderung ist bei hoher ISO wirksamer, aber nicht billiger und hat
        ''' denselben Verlust bei niedriger ISO. Deshalb steht ab Werk keine von beiden; wer Flecken
        ''' sieht, zieht den Regler im Editor fuer dieses Bild hoch.</summary>
        Public Const UneditedRawCoarseColorNoise As Single = 0

        ''' <summary>Punkte des Reglers <see cref="Exposure"/> je Blendenstufe.
        '''
        ''' Die Skala ist Adobes: crs:Exposure2012 steht in Stufen, und der Regler traegt sie mal 25,
        ''' laeuft also von -125 bis +125 fuer plus/minus fuenf Stufen. Dieselbe Zahl steckt in
        ''' <c>XmpPresetService</c> beim Einlesen und in <c>ImageProcessorPointOps</c> beim Anwenden
        ''' (dort als <c>/ 100 * 4</c> geschrieben, was dasselbe ist). Wer sie aendert, aendert sie an
        ''' allen vier Stellen oder gar nicht.</summary>
        Public Const ExposurePointsPerStop As Double = 25.0

        ''' <summary>Die Regler, mit denen eine RAW-Datei OHNE Rezept entwickelt wird. EINE Stelle fuer
        ''' Editor, Betrachter, Stapel und Drehen: stuenden die Werte an jedem Ort einzeln, saehe
        ''' dieselbe Datei im Editor anders aus als im Betrachter.
        '''
        ''' <para><paramref name="path"/> ist die Datei, um die es geht. Sagt sie selbst etwas zu ihrer
        ''' Grundhelligkeit - das DNG-Feld BaselineExposure oder der DR-Modus einer Fujifilm-RAF
        ''' (RawDecodeService.BaselineExposureStops) -, steht das als Startwert im Regler
        ''' Belichtung. NUR HIER, und das ist der Punkt: dieser Weg laeuft ausschliesslich fuer eine
        ''' RAW OHNE Rezept. Liegt eine Beistelldatei mit eigener Belichtung daneben, kommen die
        ''' Aufrufer gar nicht erst hierher, und der gespeicherte Wert bleibt der, der er war.
        ''' Ohne Pfad bleibt es bei den blossen Startwerten.</para>
        '''
        ''' <para><paramref name="forNegative"/>: die Startwerte eines abfotografierten FILMS. Zwei
        ''' Werte beschreiben die Kamera beim Fotografieren einer Szene und fallen dann weg: die
        ''' Belichtung aus der Datei (etwa +1 Stufe bei Canons Tonwertprioritaet) und die
        ''' Farbkalibrierung des Kameramodells. Beim Negativ wirkt die Belichtung erst NACH der
        ''' Umkehr auf das Positiv, eine Stufe mehr machte es blass; die Kalibrierung verschoebe die
        ''' Farben des Films vor der Umkehr und beim Schwarzweissnegativ die Mischung zum Grau.</para>
        '''
        ''' <para><paramref name="chdkVersion"/>: die Fassung der Entwicklung einer CHDK-DNG
        ''' (<see cref="ChdkDevelopmentVersion"/>), deren Startwerte gemeint sind. Kleiner null, die
        ''' Vorgabe, heisst: die eines neuen Rezepts. Der Editor gibt die Fassung des offenen Rezepts
        ''' mit, wenn er einzelne Regler zuruecksetzt: eine Bearbeitung in der alten Fassung startet
        ''' mit Belichtung 0, nicht mit dem BaselineExposure der Datei.</para>
        '''
        ''' <para><paramref name="withCaptureWhiteBalance"/> False laesst Aufnahme-Anker und
        ''' Weissabgleichmodell weg. Nur fuer Aufrufer, die diese Felder nicht lesen, etwa den
        ''' Vergleich mit den Startwerten (sie gehoeren der Datei, FileOwnedPropertyNames): dann
        ''' braucht es keine Farbfakten, und bei den Formaten, die dafuer entpackt werden, wartet
        ''' niemand an der Decode-Schleuse.</para>
        '''
        ''' <para><paramref name="withCameraProfileDefault"/> False laesst das Kameraprofil weg, das
        ''' der Nutzer fuer das Kameramodell als Vorgabe gewaehlt hat (CameraProfileDefaults). Das
        ''' Ergebnis sind dann die Startwerte im Standard, MIT der Kalibrierung je Modell: der
        ''' Startwert der Kalibrierung fuer das Standardprofil (Zuruecksetzen der Kalibrierung,
        ''' Profilwechsel, Einfuegen) und der Vergleich aelterer Beistelldateien ohne Vermerk
        ''' "bearbeitet". True, die Vorgabe, ist der Startzustand des unbearbeiteten Bildes.</para></summary>
        Public Shared Function ForUneditedRaw(Optional path As String = Nothing,
                                              Optional forNegative As Boolean = False,
                                              Optional chdkVersion As Integer = -1,
                                              Optional withCaptureWhiteBalance As Boolean = True,
                                              Optional withCameraProfileDefault As Boolean = True) As ImageAdjustments
            ' Der Startwert der Farbrauschminderung kommt aus den Einstellungen (RAW-Entwicklung), ab
            ' Werk 25, 0 heisst aus; die grobe Stufe steht fest auf 0. Die Farbrauschminderung laeuft
            ' bei jedem Bildwechsel mit; wer auf einem langsamen Rechner arbeitet, kann sie dort
            ' abstellen. Ein gespeichertes Rezept kommt nie hierher und behaelt seinen eigenen Wert.
            Dim settings = AppSettingsService.Load()
            ' Lineares Licht (EXR, Radiance, TIFF mit Gleitkomma) startet neutral: die Startwerte
            ' fuer Rauschen und Schaerfe gelten Sensordaten nach dem Demosaic, Kalibrierung und
            ' Aufnahme-Weissabgleich einer Kamera, und eine solche Datei hat beides nicht. Sensorrand
            ' und Seitenverhaeltnis stehen an wie bei jeder RAW; ohne Sensor beschneiden sie nichts,
            ' und die Zuruecksetzer des Editors kehren zu denselben Werten zurueck.
            If Not String.IsNullOrWhiteSpace(path) AndAlso RawDecodeService.IsLinearLightSource(path) Then
                Return New ImageAdjustments With {.RawSensorEdgeCrop = True, .RawCameraAspectCrop = True}
            End If
            Dim values = New ImageAdjustments With {
                .FarbrauschGrob = UneditedRawCoarseColorNoise,
                .ColorNoiseReduction = Math.Max(0, Math.Min(100, settings.UneditedRawColorNoise)),
                .Sharpness = Math.Max(0, Math.Min(150, settings.UneditedRawSharpness)),
                .NoiseReduction = Math.Max(0, Math.Min(100, settings.UneditedRawNoiseReduction))
            }
            ' Mit Schaerfe startet Detail bei 25, der Mitte des Referenzprogramms; ohne bleibt das
            ' Rezept neutral.
            If values.Sharpness > 0 Then values.SharpenDetail = 25
            ' Die Farbrauschminderung der Startwerte rechnet in der aktuellen Fassung (ColorNoiseModel):
            ' die Leuchtdichte bleibt. Mit 0 in den Einstellungen bleibt auch die Fassung 0; der Regler
            ' im Editor setzt sie dann beim Aufziehen.
            values.ColorNoiseModel = ColorNoiseModelAfter(0, 0, values.ColorNoiseReduction)
            ' Ebenso Schaerfe und Rauschminderung an Raendern zur Transparenz (TransparentEdgeModel).
            values.TransparentEdgeModel = If(values.TransparentEdgeMatters(), CurrentTransparentEdgeModel, 0)
            ' Die Rauschschwelle der Unschaerfemaske steht bei jeder RAW ohne Rezept, auch wenn die
            ' Schaerfe in den Einstellungen auf 0 steht: wer sie im Editor aufzieht, bekommt den
            ' neuen Stand. Ein gespeichertes Rezept ohne das Feld schaerft wie zuvor.
            values.SharpenNoiseThreshold = UneditedRawSharpenNoiseThreshold
            ' Schwelle und Maske vor der Punktkette (SharpenNoiseThresholdModel).
            values.SharpenNoiseThresholdModel = CurrentSharpenNoiseThresholdModel
            ' Der Sensorrand startet bei jeder RAW abgeschnitten, wie beim Referenzprogramm; je Bild
            ' laesst er sich abschalten. Nur hier und nicht als Vorgabe des Feldes: ein Rezept ohne
            ' das Feld stammt aus der Zeit davor und muss ohne Beschnitt weiterrechnen.
            values.RawSensorEdgeCrop = True
            ' Ebenso das in der Kamera gewaehlte Seitenverhaeltnis, wie beim Referenzprogramm.
            values.RawCameraAspectCrop = True
            ' Die Farbe heller Flaechen in der aktuellen Fassung (HighlightColorVersion); ein Rezept
            ' ohne das Feld rechnet in der Fassung 0 weiter.
            values.HighlightColorVersion = CurrentHighlightColorVersion
            ' Randabfall einer CR3 mit Kennlinie, Abgleich der eingebauten Kamera eines Telefons, Crop-Modus (CameraVignettingVersion).
            values.CameraVignettingVersion = CameraVignettingVersionForNewRecipe(path)
            ' Die Fassung einer CHDK-DNG oder Telefon-DNG steht im Rezept, weil sie den Decode aendert; bei jeder
            ' anderen Datei bleibt das Feld 0 und wird nicht geschrieben.
            If Not String.IsNullOrWhiteSpace(path) AndAlso RawDecodeService.HasDevelopmentVersion(path) Then
                values.ChdkDevelopmentVersion = If(chdkVersion < 0, CurrentChdkDevelopmentVersion, chdkVersion)
            End If
            ' In der abgeloesten Fassung 0 einer CHDK-DNG zaehlt die Belichtung von 0 aus.
            Dim fromZero = forNegative OrElse
                           (chdkVersion = 0 AndAlso Not String.IsNullOrWhiteSpace(path) AndAlso RawDecodeService.IsChdkDngFile(path))
            Dim stops = If(fromZero, 0.0, RawDecodeService.BaselineExposureStops(path, values.ChdkDevelopmentVersion))
            If stops <> 0.0 Then values.Exposure = CSng(stops * ExposurePointsPerStop)
            ' In der aktuellen Fassung (ExposureShapeVersion): an der RAW aendert sie nichts, aber die
            ' Belichtung nimmt sie mit, wenn sie auf ein fertiges Bild kopiert wird.
            values.ExposureShapeVersion = If(values.ExposureShapeMatters(), CurrentExposureShapeVersion, 0)
            ' Das Kameraprofil, das der Nutzer fuer dieses Kameramodell als Vorgabe gewaehlt hat
            ' (CameraProfileDefaults). Nur hier, also nur ohne Rezept; ohne Vorgabe bleibt es beim
            ' Standard wie vorher. Beim Negativ nicht: dort wirkt kein Profil (linearer Weg). Fehlt
            ' die Profildatei der Vorgabe, gilt sie nicht, und das Bild startet wie ohne Vorgabe
            ' (CameraProfileDefaults.UsableForFile).
            Dim profileDefault = If(forNegative OrElse Not withCameraProfileDefault, Nothing,
                                    CameraProfileDefaults.UsableForFile(path, settings))
            If profileDefault IsNot Nothing Then CameraProfileDefaults.ApplyTo(values, profileDefault)
            ' Die Kamera-Farbkalibrierung ist dieselbe sichtbare Reglergruppe wie im Editor.
            ' Sie bleibt eine optionale Vorgabe und wird nie in ein vorhandenes Rezept gemischt.
            ' Sie haengt an einer EIGENEN Einstellung, nicht an der Grundhelligkeit: gleich helle
            ' Kameras und eine andere Farbwiedergabe sind zwei verschiedene Wuensche. Mit einem
            ' Kameraprofil gilt sie nicht (EditorViewModel.CalibrationStartValues): sie ist der Ersatz
            ' fuer die Farbe, die das Profil mitbringt.
            If Not forNegative AndAlso Not String.IsNullOrWhiteSpace(path) AndAlso settings.UseCameraColorTable AndAlso
               profileDefault Is Nothing Then
                Try
                    Dim calibration = RawDecodeService.ColorCalibrationForFile(path)
                    If calibration IsNot Nothing Then
                        values.CalibrationRedHue = calibration.RedHue : values.CalibrationRedSaturation = calibration.RedSaturation
                        values.CalibrationGreenHue = calibration.GreenHue : values.CalibrationGreenSaturation = calibration.GreenSaturation
                        values.CalibrationBlueHue = calibration.BlueHue : values.CalibrationBlueSaturation = calibration.BlueSaturation
                        values.CalibrationShadowTint = calibration.ShadowTint
                    End If
                Catch
                End Try
            End If
            ' Aufnahme-Anker und Weissabgleichmodell wie im Editor (EnsureCaptureWhiteBalanceAnchor):
            ' erst mit ihnen rechnet die Kalibrierung aus der Kameratabelle auf der Rampe vor der
            ' Tonkurve (WhiteBalanceOnRamp). Ohne sie rechneten Betrachter, Galerie und Farbsuche
            ' dieselbe Datei hinter der Kurve, der Editor davor. Die Felder gehoeren der Datei und
            ' zaehlen nicht als Bearbeitung (FileOwnedPropertyNames).
            If withCaptureWhiteBalance AndAlso Not String.IsNullOrWhiteSpace(path) Then
                Try
                    Dim capture = CaptureWhiteBalanceService.ForRawFile(path, values.ChdkDevelopmentVersion)
                    If capture IsNot Nothing Then
                        values.WhiteBalanceAnchorX = capture.X
                        values.WhiteBalanceAnchorY = capture.Y
                        values.WhiteBalanceCamera = capture.Camera
                        values.WhiteBalanceBakedGains = capture.BakedGains
                        values.WhiteBalanceModel = ImageProcessor.CurrentWhiteBalanceModel
                        ' Mit Profil das Aufnahmeweiss aus dessen Matrizen, wie bei einer Wahl im
                        ' Editor (UpdateWhiteBalanceAnchorForProfile).
                        If profileDefault IsNot Nothing Then
                            Dim white = RawDecodeService.CameraProfileAnchorFor(path, ImageProcessor.LensChoiceFrom(values))
                            If white IsNot Nothing Then
                                values.WhiteBalanceAnchorX = white(0)
                                values.WhiteBalanceAnchorY = white(1)
                            End If
                        End If
                    End If
                Catch
                End Try
            End If
            Return values
        End Function

        Private Shared _pixelProperties As Reflection.PropertyInfo() = Nothing
        Private Shared ReadOnly _pixelPropertiesLock As New Object()

        ''' <summary>Alle Pixel-Anpassungen, per Reflexion aus der Klasse selbst gewonnen: eine neue
        ''' Einstellung ist damit automatisch dabei und kann nicht vergessen werden.</summary>
        Public Shared Function PixelAdjustmentProperties() As Reflection.PropertyInfo()
            SyncLock _pixelPropertiesLock
                If _pixelProperties Is Nothing Then
                    _pixelProperties = GetType(ImageAdjustments).
                        GetProperties(Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance).
                        Where(Function(p) p.CanRead AndAlso p.CanWrite AndAlso Not StructuralPropertyNames.Contains(p.Name)).
                        ToArray()
                End If
                Return _pixelProperties
            End SyncLock
        End Function

        ''' <summary>Übernimmt alle Pixel-Anpassungen aus <paramref name="other"/>; Struktur bleibt unberührt.</summary>
        Public Sub CopyPixelAdjustmentsFrom(other As ImageAdjustments)
            If other Is Nothing Then Return
            For Each p In PixelAdjustmentProperties()
                p.SetValue(Me, p.GetValue(other))
            Next
        End Sub

        ''' <summary>Legt die Pixel-Anpassungen aus <paramref name="look"/> UEBER die eigenen -
        ''' aber nur die, die vom neutralen Standard abweichen. Alles, was der Look nicht anfasst,
        ''' bleibt so, wie es hier steht.
        '''
        ''' Gebraucht von den Stapelfunktionen: liegt neben einer RAW-Datei ein .fpxmp-Rezept, ist
        ''' DAS die Grundlage, und der Stapelschritt (ein Filter, ein Preset) kommt oben drauf.
        ''' Wuerde stattdessen der ganze Look kopiert, loeschte er mit seinen Nullwerten die
        ''' Bearbeitung des Nutzers - eine entwickelte RAW kaeme flach aus dem Stapel zurueck.
        '''
        ''' Die Kehrseite, bewusst in Kauf genommen: ein Look, der einen Regler ABSICHTLICH auf
        ''' null stellt, setzt sich gegen ein Rezept mit Wert dort nicht durch. Ein Look ist eine
        ''' Zutat, kein Zuruecksetzen - dafuer gibt es den Zuruecksetzen-Pfeil.</summary>
        Public Sub MergeNonDefaultPixelAdjustmentsFrom(look As ImageAdjustments)
            If look Is Nothing Then Return
            Dim neutral = New ImageAdjustments()
            For Each p In PixelAdjustmentProperties()
                ' Die Fassung des Dunstes geht mit dem Dunst, nicht allein (siehe unten).
                If p.Name = NameOf(HazeModel) Then Continue For
                If p.Name = NameOf(GrainModel) Then Continue For
                If p.Name = NameOf(ColorNoiseModel) Then Continue For
                If p.Name = NameOf(ToneRuleVersion) Then Continue For
                If p.Name = NameOf(ContrastPivotVersion) Then Continue For
                If p.Name = NameOf(HighlightsShapeVersion) Then Continue For
                If p.Name = NameOf(HighlightsChromaVersion) Then Continue For
                If p.Name = NameOf(ShadowsGainVersion) Then Continue For
                If p.Name = NameOf(MidtonesVersion) Then Continue For
                If p.Name = NameOf(WhitesShapeVersion) Then Continue For
                If p.Name = NameOf(SaturationVersion) Then Continue For
                If p.Name = NameOf(BlacksShapeVersion) Then Continue For
                If p.Name = NameOf(ExposureShapeVersion) Then Continue For
                If p.Name = NameOf(ToneRestoreVersion) Then Continue For
                If p.Name = NameOf(MixerVersion) Then Continue For
                If p.Name = NameOf(TransparentEdgeModel) Then Continue For
                If p.Name = NameOf(SharpenDeconvolutionModel) Then Continue For
                If p.Name = NameOf(StructureVersion) Then Continue For
                If p.Name = NameOf(SharpenNoiseThresholdModel) Then Continue For
                Dim value = p.GetValue(look)
                Dim standard = p.GetValue(neutral)
                If Not Equals(value, standard) Then p.SetValue(Me, value)
            Next
            ' Setzt der Look Belichtung oder Lichter, bringt er seine Tonfassung mit (wirkt sie in ihm
            ' nicht, die aktuelle).
            If look.Exposure <> neutral.Exposure OrElse look.Highlights <> neutral.Highlights Then
                ToneRuleVersion = ToneRuleVersionOnOpen(look)
            End If
            If Not ToneRuleMatters() Then ToneRuleVersion = 0
            ' Ebenso der Kontrast mit seiner Fassung.
            If look.Contrast <> neutral.Contrast Then ContrastPivotVersion = ContrastPivotVersionOnOpen(look)
            If Not ContrastPivotMatters() Then ContrastPivotVersion = 0
            ' Ebenso die Lichter mit der Fassung ihrer Nachbarn.
            If look.Highlights <> neutral.Highlights Then HighlightsShapeVersion = HighlightsShapeVersionOnOpen(look)
            If Not HighlightsShapeMatters() Then HighlightsShapeVersion = 0
            ' Und mit der Fassung ihrer Buntheit.
            If look.Highlights <> neutral.Highlights Then HighlightsChromaVersion = HighlightsChromaVersionOnOpen(look)
            If Not HighlightsChromaMatters() Then HighlightsChromaVersion = 0
            ' Ebenso die Tiefen mit ihrer Fassung.
            If look.ShadowsLevel <> neutral.ShadowsLevel Then ShadowsGainVersion = ShadowsGainVersionOnOpen(look)
            If Not ShadowsGainMatters() Then ShadowsGainVersion = 0
            ' Ebenso die Mitteltoene mit ihrer Fassung.
            If look.Midtones <> neutral.Midtones Then MidtonesVersion = MidtonesVersionOnOpen(look)
            If Not MidtonesMatters() Then MidtonesVersion = 0
            ' Ebenso die Saettigung mit ihrer Fassung.
            If look.Saturation <> neutral.Saturation Then SaturationVersion = SaturationVersionOnOpen(look)
            If Not SaturationMatters() Then SaturationVersion = 0
            ' Ebenso Weiss mit seiner Fassung.
            If look.Whites <> neutral.Whites Then WhitesShapeVersion = WhitesShapeVersionOnOpen(look)
            If Not WhitesShapeMatters() Then WhitesShapeVersion = 0
            ' Ebenso Schwarz mit seiner Fassung.
            If look.Blacks <> neutral.Blacks Then BlacksShapeVersion = BlacksShapeVersionOnOpen(look)
            If Not BlacksShapeMatters() Then BlacksShapeVersion = 0
            ' Ebenso die Belichtung mit ihrer Fassung.
            If look.Exposure <> neutral.Exposure Then ExposureShapeVersion = ExposureShapeVersionOnOpen(look)
            If Not ExposureShapeMatters() Then ExposureShapeVersion = 0
            ' Ebenso die Fassung des Restores, mit jedem Tonregler und jeder Kurve.
            If SetsToneRestoreSlider(look, neutral) Then ToneRestoreVersion = ToneRestoreVersionOnOpen(look)
            If Not ToneRestoreMatters() Then ToneRestoreVersion = 0
            ' Ebenso die Fassung des Farbmischers, mit jedem Band.
            If SetsMixerSlider(look, neutral) Then MixerVersion = MixerVersionOnOpen(look)
            If Not MixerMatters() Then MixerVersion = 0
            ' Ebenso die Fassung der Raender zur Transparenz, mit jedem Regler, an dem sie haengt.
            If SetsTransparentEdgeSlider(look, neutral) Then TransparentEdgeModel = TransparentEdgeModelOnOpen(look)
            If Not TransparentEdgeMatters() Then TransparentEdgeModel = 0
            ' Ebenso die Struktur mit ihrer Fassung.
            If look.[Structure] <> neutral.[Structure] Then StructureVersion = StructureVersionOnOpen(look)
            If Not StructureMatters() Then StructureVersion = 0
            ' Setzt der Look den Dunst, bringt er seine Fassung mit.
            If look.Haze <> neutral.Haze Then HazeModel = If(look.Haze > 0, look.HazeModel, 0)
            ' Dasselbe fuer das Korn und seine Fassung.
            If look.Grain <> neutral.Grain Then GrainModel = If(look.Grain > 0, look.GrainModel, 0)
            ' Und die Farbrauschminderung mit ihrer Fassung.
            If look.ColorNoiseReduction <> neutral.ColorNoiseReduction Then
                ColorNoiseModel = If(look.ColorNoiseReduction > 0, look.ColorNoiseModel, 0)
            End If
            ' Und das Schaerfverfahren mit der Fassung des Zurueckrechnens.
            If look.SharpenMethod <> neutral.SharpenMethod Then
                SharpenDeconvolutionModel = If(look.SharpenMethod = SharpenMethod.Deconvolution, look.SharpenDeconvolutionModel, 0)
            End If
            ' Und die Rauschschwelle mit ihrer Fassung.
            If look.SharpenNoiseThreshold <> neutral.SharpenNoiseThreshold Then
                SharpenNoiseThresholdModel = If(look.SharpenNoiseThreshold > 0, look.SharpenNoiseThresholdModel, 0)
            End If
        End Sub

        ''' <summary>Übernimmt Modell, Anker, Kamera und eingerechneten Abgleich des Weißabgleichs aus
        ''' einem Rezept DERSELBEN Aufnahme. Ohne sie bedeutet eine übernommene Kelvin-Zahl etwas anderes
        ''' oder gar nichts; <see cref="CopyPixelAdjustmentsFrom"/> lässt sie weg, weil sie dem Bild
        ''' gehören.</summary>
        Public Sub CopyCaptureWhiteBalanceFrom(other As ImageAdjustments)
            If other Is Nothing Then Return
            WhiteBalanceModel = other.WhiteBalanceModel
            WhiteBalanceAnchorX = other.WhiteBalanceAnchorX
            WhiteBalanceAnchorY = other.WhiteBalanceAnchorY
            WhiteBalanceCamera = other.WhiteBalanceCamera
            WhiteBalanceBakedGains = other.WhiteBalanceBakedGains
        End Sub

        ''' <summary>Die Pixel-Anpassungen als eigenes Rezept - für eine Maskenebene oder ein
        ''' Objekt, also für einen TEIL DIESES BILDES.
        '''
        ''' DER WEISSABGLEICH IST DIE AUSNAHME VON DER STRUKTURREGEL. Modell und Anker stehen unter
        ''' den strukturellen Feldern, weil sie dem Bild gehören und nicht dem Look; beim
        ''' Übertragen eines Looks auf ein ANDERES Foto dürfen sie deshalb nicht mitwandern. Hier
        ''' geht es aber nicht auf ein anderes Foto, sondern auf einen Teil desselben - und ohne
        ''' sie stünde in der Ebene eine Kelvin-Zahl mit Modell 0, die die Renderkette sofort
        ''' verwirft. Der Regler bewegte sich dann in der Oberfläche, ohne im Bild etwas zu tun.</summary>
        Public Function ExtractPixelAdjustments() As ImageAdjustments
            Dim result = New ImageAdjustments()
            result.CopyPixelAdjustmentsFrom(Me)
            result.CopyCaptureWhiteBalanceFrom(Me)
            Return result
        End Function

        ''' <summary>MESSSCHALTER: False laesst jede Maskenebene mit den Fassungen rechnen, die sie
        ''' selbst traegt, wie vor der Regel in <see cref="AdoptImageRecipeVersions"/>, und das Laden
        ''' gleicht sie nicht an. Ab Werk True; der Pruefstand setzt ihn per Reflexion, um gespeicherte
        ''' Bearbeitungen vor und nach der Regel zu vergleichen.</summary>
        Friend Shared LayersFollowImageRecipeVersions As Boolean = True

        ''' <summary>EINE MASKENEBENE RECHNET MIT DEN FASSUNGEN DES BILDES. Aufgerufen auf den
        ''' Pixelwerten einer Masken- oder Auswahlebene (<see cref="ExtractPixelAdjustments"/>), mit
        ''' dem ganzen Rezept des Bildes als <paramref name="image"/>: beim Rechnen jeder Ebene
        ''' (ImageProcessor.ApplyMaskedAdjustmentLayersCore) und beim Laden
        ''' (<see cref="LetLayersFollowRecipeVersions"/>). Damit ist gleich, wo die Ebene entstand:
        ''' neu angelegt, aus einem XMP-Preset, geladen, kopiert oder im Stapel.
        '''
        ''' Betroffen sind die Fassungen, die mit einem Regler wandern und in der Kette einer Ebene
        ''' liegen: Tonfassung, Kontrast, Lichter nach den Nachbarn, Buntheit abgesenkter Lichter,
        ''' gehobene Tiefen, Mitteltoene, Saettigung, Weiss, Restore der Tonstufe, Farbrauschminderung,
        ''' Dunst, Korn, Zurueckrechnen, die Raender zur Transparenz, Struktur und die Rauschschwelle der
        ''' Schaerfe. Den Drehpunkt des Kontrasts
        ''' (<see cref="ContrastPivotInSource"/>) reicht der Aufrufer dazu herein; die Tonfassung
        ''' wirkt in einer Ebene nicht, weil sie keine Belichtung in der RAW-Stufe hat, und folgt nur
        ''' mit. Die Fassungen der Entwicklung
        ''' (CHDK, Farbsaeume, Koordinaten, Weissabgleichsmodell) sind strukturell und stehen in
        ''' einer Ebene gar nicht oder kommen mit dem Weissabgleich aus dem Bild
        ''' (<see cref="ExtractPixelAdjustments"/>).
        '''
        ''' DIE FASSUNG DES BILDES ist die des Grundrezepts, wenn der Regler dort wirkt. Wirkt er nur
        ''' in Ebenen, steht sie im Grundrezept nicht (gespeichert wird eine Fassung nur, wo sie
        ''' wirkt); dann traegt die erste Ebene, in der er wirkt, die Fassung des Bildes. Sonst
        ''' bekaeme jede gespeicherte Bearbeitung, deren Ebenen die Lichter senken und deren
        ''' Grundrezept keine Lichter hat, beim naechsten Oeffnen die neue Fassung. Gespeichert wird
        ''' eine Fassung auch hier nur, wo der Regler der Ebene wirkt, sonst 0.
        '''
        ''' Die Rauschschwelle ist keine Fassung, sondern ein Wert ohne Regler, den eine RAW mit dem
        ''' Rezept mitbringt; die Ebene schaerft mit dem des Grundrezepts.</summary>
        Public Sub AdoptImageRecipeVersions(image As ImageAdjustments)
            If image Is Nothing Then Return
            AdoptToneVersions(image)
            ColorNoiseModel = If(ColorNoiseReduction > 0, If(ColorNoiseModelOfImage(image), CurrentColorNoiseModel), 0)
            HazeModel = If(Haze > 0, If(HazeModelOfImage(image), CurrentHazeModel), 0)
            GrainModel = If(Grain > 0, If(GrainModelOfImage(image), CurrentGrainModel), 0)
            SharpenDeconvolutionModel = If(SharpenMethod = SharpenMethod.Deconvolution,
                                           If(SharpenDeconvolutionModelOfImage(image), CurrentSharpenDeconvolutionModel), 0)
            TransparentEdgeModel = If(TransparentEdgeMatters(), If(TransparentEdgeModelOfImage(image), CurrentTransparentEdgeModel), 0)
            StructureVersion = If(StructureMatters(), If(StructureVersionOfImage(image), CurrentStructureVersion), 0)
            SharpenNoiseThreshold = If(Sharpness > 0, image.SharpenNoiseThreshold, 0)
            ' Die Fassung der Schwelle kommt mit ihr aus dem Grundrezept.
            SharpenNoiseThresholdModel = If(SharpenNoiseThreshold > 0, image.SharpenNoiseThresholdModel, 0)
        End Sub

        ''' <summary>Der Teil von <see cref="AdoptImageRecipeVersions"/> fuer Licht, Kurven und
        ''' Farbmischer. Mit dem Stand eines Rezepts VOR einer Aenderung ist es dieselbe Regel, nach der
        ''' der Editor seine Regler fuehrt: was dort oder in einer Maskenebene schon wirkte, behaelt seine
        ''' Fassung, was neu dazukommt, traegt die aktuelle (ImageProcessor.WriteAutoAdjustResult).</summary>
        Public Sub AdoptToneVersions(image As ImageAdjustments)
            If image Is Nothing Then Return
            ToneRuleVersion = If(ToneRuleMatters(), If(ToneRuleVersionOfImage(image), CurrentToneRuleVersion), 0)
            ContrastPivotVersion = If(ContrastPivotMatters(), If(ContrastPivotVersionOfImage(image), CurrentContrastPivotVersion), 0)
            HighlightsShapeVersion = If(HighlightsShapeMatters(), If(HighlightsShapeVersionOfImage(image), CurrentHighlightsShapeVersion), 0)
            HighlightsChromaVersion = If(HighlightsChromaMatters(), If(HighlightsChromaVersionOfImage(image), CurrentHighlightsChromaVersion), 0)
            ShadowsGainVersion = If(ShadowsGainMatters(), If(ShadowsGainVersionOfImage(image), CurrentShadowsGainVersion), 0)
            MidtonesVersion = If(MidtonesMatters(), If(MidtonesVersionOfImage(image), CurrentMidtonesVersion), 0)
            SaturationVersion = If(SaturationMatters(), If(SaturationVersionOfImage(image), CurrentSaturationVersion), 0)
            WhitesShapeVersion = If(WhitesShapeMatters(), If(WhitesShapeVersionOfImage(image), CurrentWhitesShapeVersion), 0)
            BlacksShapeVersion = If(BlacksShapeMatters(), If(BlacksShapeVersionOfImage(image), CurrentBlacksShapeVersion), 0)
            ' Die Fassung der Belichtung folgt dem Bild wie die anderen; gerechnet wird sie in einer
            ' Ebene trotzdem in Fassung 0 (ImageProcessor.PrepareLayerPixelAdjustments).
            ExposureShapeVersion = If(ExposureShapeMatters(), If(ExposureShapeVersionOfImage(image), CurrentExposureShapeVersion), 0)
            ToneRestoreVersion =If(ToneRestoreMatters(), If(ToneRestoreVersionOfImage(image), CurrentToneRestoreVersion), 0)
            MixerVersion = If(MixerMatters(), If(MixerVersionOfImage(image), CurrentMixerVersion), 0)
        End Sub

        ''' <summary>Stellt jede Fassung dieses Rezepts auf die, die eine NEUE Bearbeitung mit denselben
        ''' Reglern bekommt; eine Fassung, die hier nichts bewirkt, bleibt 0. Fuer die Selbstpruefung der
        ''' Grafikkarte (ImageProcessor.GpuCheckRecipes): sie prueft damit immer die Fassungen, mit
        ''' denen gearbeitet wird. Die der Regler kommen aus <see cref="AdoptImageRecipeVersions"/>;
        ''' eine neue Fassung gehoert dorthin und nur, wenn sie der Datei oder der Umkehr gehoert,
        ''' zusaetzlich hierher.</summary>
        Friend Sub AdoptCurrentVersions()
            AdoptImageRecipeVersions(New ImageAdjustments With {
                .SharpenNoiseThreshold = SharpenNoiseThreshold,
                .SharpenNoiseThresholdModel = SharpenNoiseThresholdModelAfter(0, 0, SharpenNoiseThreshold)})
            NegativeModel = If(NegativeEnabled, CurrentNegativeModel, 0)
            HighlightColorVersion = If(SourceFromRawStage, CurrentHighlightColorVersion, 0)
            WhiteBalanceModel = ImageProcessor.CurrentWhiteBalanceModel
            ProfileTableOrderVersion = If(ProfileTableOrderMatters(), CurrentProfileTableOrderVersion, 0)
        End Sub

        ''' <summary>Trug dieses Rezept beim Lesen eine abgeloeste Fassung, die
        ''' <see cref="LiftSupersededVersions"/> gehoben hat? Nicht gespeichert und nicht geklont: der
        ''' Zeitstempel der Begleitdatei aendert sich dabei nicht, und die Kachel braucht einen eigenen
        ''' Namen (ThumbnailCacheService).</summary>
        Friend SupersededVersionLifted As Boolean

        ''' <summary>HEBT ABGELOESTE FASSUNGEN, die nicht mehr gerechnet werden, auf die aktuelle:
        ''' Tonfassung 0, Dunst 0, Koernung 0, Weissabgleich Modell 3, Filmnegativ Modell 0 und 1 und
        ''' Schatten 0 eines Lichts, im Rezept selbst, in seinen Maskenebenen und Objekten. Die alte
        ''' Entwicklung einer CHDK-DNG braucht die Datei und wird daneben gehoben
        ''' (RawSidecarService.LiftChdkDevelopment).
        ''' Nur wo der Regler wirkt; sonst bleibt das Feld 0, und ein unbearbeitetes Rezept gilt nicht
        ''' als bearbeitet. Aufgerufen auf dem einen Leseweg aller Rezepte
        ''' (FpxService.NormalizeLoadedAdjustments). Die Kette fragt nach diesen Fassungen nicht
        ''' mehr; die Felder bleiben, damit ein aelteres Programm eine neue Datei genauso rechnet.
        '''
        ''' Das Korn eines eingebauten Looks steht in Fassung 0 mit eigenen Werten; stehen sie noch
        ''' unveraendert da, kommen die dafuer geeichten (<see cref="BuiltInLookGrainFilm"/>). Jeder
        ''' andere Wert bleibt, wie er ist.</summary>
        Friend Sub LiftSupersededVersions()
            Dim lifted = LiftOwnSupersededVersions()
            If MaskedAdjustmentLayers IsNot Nothing Then
                For Each layer In MaskedAdjustmentLayers
                    If layer?.Adjustments IsNot Nothing Then lifted = layer.Adjustments.LiftOwnSupersededVersions() OrElse lifted
                Next
            End If
            If Annotations IsNot Nothing Then
                For Each annotation In Annotations
                    If annotation?.Adjustments IsNot Nothing Then lifted = annotation.Adjustments.LiftOwnSupersededVersions() OrElse lifted
                Next
            End If
            SupersededVersionLifted = lifted
        End Sub

        Private Function LiftOwnSupersededVersions() As Boolean
            Dim lifted = False
            If ToneRuleMatters() AndAlso ToneRuleVersion < 1 Then
                ToneRuleVersion = 1
                lifted = True
            End If
            If Haze > 0 AndAlso HazeModel < 1 Then
                HazeModel = 1
                lifted = True
            End If
            If Grain > 0 AndAlso GrainModel < 1 Then
                TakeFilmGrainOfLook()
                GrainModel = 1
                lifted = True
            End If
            If WhiteBalanceModel = 3 Then
                WhiteBalanceModel = 4
                lifted = True
            End If
            If NegativeEnabled AndAlso NegativeModel < 2 Then
                NegativeModel = 2
                NegativeGrayBalance = ImageProcessor.FilmNegativeGrayBalanceNone
                lifted = True
            End If
            If LightSources IsNot Nothing Then
                For Each light In LightSources
                    If light IsNot Nothing AndAlso light.CastShadows AndAlso light.ShadowModel < 1 Then
                        light.ShadowModel = 1
                        lifted = True
                    End If
                Next
            End If
            Return lifted
        End Function

        Private Sub TakeFilmGrainOfLook()
            Dim name = If(FilterPreset, "").Trim()
            Dim film As (Grain As Single, Size As Single, Roughness As Single) = Nothing
            If Not BuiltInLookGrainFilm.TryGetValue(name, film) Then Return
            Dim old = BuiltInLookValues(name)
            If old Is Nothing Then Return
            Dim strength = CSng(Math.Max(0.0F, Math.Min(100.0F, FilterStrength)) / 100.0)
            If Math.Abs(Grain - old.Grain * strength) > 0.01F OrElse Math.Abs(GrainSize - old.GrainSize) > 0.01F OrElse
               Math.Abs(GrainFrequency - old.GrainFrequency) > 0.01F Then Return
            Grain = film.Grain * strength
            GrainSize = film.Size
            GrainFrequency = film.Roughness
        End Sub

        ''' <summary>Gleicht nach dem Laden die Fassungen aller Maskenebenen an die des Bildes an
        ''' (<see cref="AdoptImageRecipeVersions"/>). Gerechnet wird ohnehin so; angeglichen wird,
        ''' damit der Editor beim Betreten einer Ebene keine abweichende Fassung in seine Sitzung
        ''' uebernimmt und das naechste Speichern schreibt, was gerechnet wird.</summary>
        Public Sub LetLayersFollowRecipeVersions()
            If Not LayersFollowImageRecipeVersions OrElse MaskedAdjustmentLayers Is Nothing Then Return
            For Each layer In MaskedAdjustmentLayers
                layer?.Adjustments?.AdoptImageRecipeVersions(Me)
            Next
        End Sub

        ''' <summary>Die Fassung eines Reglers fuer Bild und Maskenebenen gemeinsam: die des
        ''' Grundrezepts, wenn er dort wirkt, sonst die der ersten Ebene, in der er wirkt; Nothing,
        ''' wenn er nirgends wirkt. Siehe <see cref="AdoptImageRecipeVersions"/>.</summary>
        Private Shared Function RecipeVersionOfImage(image As ImageAdjustments,
                                                     acts As Func(Of ImageAdjustments, Boolean),
                                                     version As Func(Of ImageAdjustments, Integer)) As Integer?
            If image Is Nothing Then Return Nothing
            If acts(image) Then Return version(image)
            If image.MaskedAdjustmentLayers Is Nothing Then Return Nothing
            For Each layer In image.MaskedAdjustmentLayers
                Dim values = layer?.Adjustments
                If values IsNot Nothing AndAlso acts(values) Then Return version(values)
            Next
            Return Nothing
        End Function

        ''' <summary>Tonfassung von Bild und Maskenebenen (<see cref="RecipeVersionOfImage"/>).</summary>
        Public Shared Function ToneRuleVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ToneRuleMatters(), Function(a) a.ToneRuleVersion)
        End Function

        ''' <summary>Fassung des Kontrasts von Bild und Maskenebenen.</summary>
        Public Shared Function ContrastPivotVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ContrastPivotMatters(), Function(a) a.ContrastPivotVersion)
        End Function

        ''' <summary>Fassung der Lichter nach den Nachbarn von Bild und Maskenebenen.</summary>
        Public Shared Function HighlightsShapeVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.HighlightsShapeMatters(), Function(a) a.HighlightsShapeVersion)
        End Function

        ''' <summary>Fassung der Buntheit abgesenkter Lichter von Bild und Maskenebenen.</summary>
        Public Shared Function HighlightsChromaVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.HighlightsChromaMatters(), Function(a) a.HighlightsChromaVersion)
        End Function

        ''' <summary>Fassung der gehobenen Tiefen von Bild und Maskenebenen.</summary>
        Public Shared Function ShadowsGainVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ShadowsGainMatters(), Function(a) a.ShadowsGainVersion)
        End Function

        ''' <summary>Fassung der Mitteltoene von Bild und Maskenebenen.</summary>
        Public Shared Function MidtonesVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.MidtonesMatters(), Function(a) a.MidtonesVersion)
        End Function

        ''' <summary>Fassung der Saettigung von Bild und Maskenebenen.</summary>
        Public Shared Function SaturationVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.SaturationMatters(), Function(a) a.SaturationVersion)
        End Function

        ''' <summary>Fassung von Weiss von Bild und Maskenebenen.</summary>
        Public Shared Function WhitesShapeVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.WhitesShapeMatters(), Function(a) a.WhitesShapeVersion)
        End Function

        ''' <summary>Fassung von Schwarz von Bild und Maskenebenen.</summary>
        Public Shared Function BlacksShapeVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.BlacksShapeMatters(), Function(a) a.BlacksShapeVersion)
        End Function

        ''' <summary>Fassung der Belichtung von Bild und Maskenebenen.</summary>
        Public Shared Function ExposureShapeVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ExposureShapeMatters(), Function(a) a.ExposureShapeVersion)
        End Function

        ''' <summary>Fassung des Restores der Tonstufe von Bild und Maskenebenen.</summary>
        Public Shared Function ToneRestoreVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ToneRestoreMatters(), Function(a) a.ToneRestoreVersion)
        End Function

        ''' <summary>Fassung des Farbmischers von Bild und Maskenebenen.</summary>
        Public Shared Function MixerVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.MixerMatters(), Function(a) a.MixerVersion)
        End Function

        ''' <summary>Fassung der Raender zur Transparenz von Bild und Maskenebenen.</summary>
        Public Shared Function TransparentEdgeModelOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.TransparentEdgeMatters(), Function(a) a.TransparentEdgeModel)
        End Function

        ''' <summary>Fassung der Struktur von Bild und Maskenebenen.</summary>
        Public Shared Function StructureVersionOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.StructureMatters(), Function(a) a.StructureVersion)
        End Function

        ''' <summary>Fassung der Farbrauschminderung von Bild und Maskenebenen.</summary>
        Public Shared Function ColorNoiseModelOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.ColorNoiseReduction > 0, Function(a) a.ColorNoiseModel)
        End Function

        ''' <summary>Fassung des hinzugefuegten Dunstes von Bild und Maskenebenen.</summary>
        Public Shared Function HazeModelOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.Haze > 0, Function(a) a.HazeModel)
        End Function

        ''' <summary>Fassung des Korns von Bild und Maskenebenen.</summary>
        Public Shared Function GrainModelOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.Grain > 0, Function(a) a.GrainModel)
        End Function

        ''' <summary>Fassung des Zurueckrechnens von Bild und Maskenebenen.</summary>
        Public Shared Function SharpenDeconvolutionModelOfImage(image As ImageAdjustments) As Integer?
            Return RecipeVersionOfImage(image, Function(a) a.SharpenMethod = SharpenMethod.Deconvolution,
                                        Function(a) a.SharpenDeconvolutionModel)
        End Function

        ''' <summary>Ist dieses Objekt der Rahmen? Die eine Stelle für die Frage, die Kopieren,
        ''' Einfügen, Vorlagen und die Begleitdatei stellen.</summary>
        Public Shared Function IsFrameAnnotation(annotation As ImageAnnotation) As Boolean
            Return annotation IsNot Nothing AndAlso
                   String.Equals(If(annotation.Kind, "").Trim(), "Frame", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Was "Anpassungen kopieren" und "Anpassung speichern" ablegen: die
        ''' Bildanpassungen (<see cref="ExtractPixelAdjustments"/>) und dazu der Rahmen dieses
        ''' Bildes.
        '''
        ''' DER RAHMEN WANDERT MIT, alle übrigen Objekte nicht. Er sitzt immer an den Bildkanten
        ''' (ComputeAnnotationRect), und Stärke, Abstand, Rundung, Schatten und Glühen sind
        ''' Anteile des Bildes; er passt damit auf jedes andere Foto. Text, Formen, Bilder und
        ''' Wasserzeichen stehen dagegen an einer Stelle DIESES Bildes.
        '''
        ''' Nur ein sichtbarer Rahmen mit Stärke: wer ihn in der Rahmengruppe abgehakt hat, will ihn
        ''' nicht übertragen. Gruppe, Ebenenmaske und Schnittmaske gehören dem Quellbild und bleiben
        ''' zurück. Ohne Rahmen ist das Ergebnis dasselbe wie <see cref="ExtractPixelAdjustments"/>,
        ''' eine alte Ablage ohne Objekte also gleichwertig.
        '''
        ''' DER GRAUFARBAUSGLEICH DER UMKEHR BLEIBT ZU HAUSE (<see cref="NegativeGrayBalance"/>): er
        ''' ist aus den grauen Stellen DIESES Motivs gemessen und trifft auf einem anderen nicht zu.
        ''' Die Ablage traegt ihn leer, das Ziel misst ihn selbst (siehe
        ''' <see cref="ForgetTransferredNegativeGrayBalance"/>).</summary>
        Public Function ExtractTransferableAdjustments() As ImageAdjustments
            Dim result = ExtractPixelAdjustments()
            result.NegativeGrayBalance = ""
            Dim frame = If(Annotations, New List(Of ImageAnnotation)()).
                FirstOrDefault(Function(a) IsFrameAnnotation(a) AndAlso a.IsVisible AndAlso a.FrameSizePercent > 0)
            If frame IsNot Nothing Then
                Dim copy = frame.Clone()
                copy.GroupId = ""
                copy.MaskId = ""
                copy.MaskAnchor = Nothing
                copy.ClipToLayerBelow = False
                result.Annotations.Add(copy)
            End If
            ' Das Kameraprofil reist mit, uebertragen wird es nach seinem Namen
            ' (ApplyTransferredCameraProfileFrom).
            If CameraProfileKnown Then
                result.CameraProfile = CameraProfile
                result.CameraProfileName = CameraProfileName
                result.CameraProfileDigest = CameraProfileDigest
                result.CameraProfileToneCurve = CameraProfileToneCurve
                result.CameraProfileXmpDigest = CameraProfileXmpDigest
            End If
            ' Mit ihm die Fassung seiner Tabellen, wenn sie hier wirkt (ProfileTableOrderVersion).
            result.ProfileTableOrderVersion = If(result.ProfileTableOrderMatters(), ProfileTableOrderVersion, 0)
            Return result
        End Function

        ''' <summary>Was beim Uebertragen eines Kameraprofils geschah.</summary>
        Public Enum CameraProfileTransfer
            ''' Die Quelle sagt nichts ueber das Profil (altes Rezept, Auszug ohne den Eintrag), oder
            ''' das Ziel durchlaeuft keine RAW-Stufe: nichts geaendert.
            None
            ''' Ein Profil gleichen Namens fuer die Kamera des Ziels gesetzt.
            Transferred
            ''' Fuer die Kamera des Ziels gibt es keines gleichen Namens: das Ziel entwickelt im Standard.
            Missing
            ''' Die Quelle steht auf Standard: das Ziel ebenso.
            Standard
        End Enum

        ''' <summary>Uebertraegt das Kameraprofil aus <paramref name="other"/> (Ablage, Vorlage,
        ''' Stapel) auf das Ziel <paramref name="targetPath"/>:
        ''' <list type="bullet">
        ''' <item>sagt die Quelle nichts ueber das Profil (<see cref="CameraProfileKnown"/>: altes
        ''' Rezept ohne die Felder, Auszug ohne den Eintrag Kameraprofil), bleibt das Ziel;</item>
        ''' <item>steht die Quelle auf Standard, geht das Ziel auf Standard;</item>
        ''' <item>ist es das Profil der Datei einer DNG, gilt das Profil der Ziel-DNG, wenn sie
        ''' eines traegt;</item>
        ''' <item>sonst ein Profil gleichen ProfileNames fuer die Kamera des Ziels; fehlt es,
        ''' Standard, und der Aufrufer gibt den Hinweis.</item>
        ''' </list>
        ''' Mit dem Profil folgen die Startwerte der Kalibrierung (mit Profil 0, sie standen auf denen
        ''' der Kamera) und der Anker des Weissabgleichs (aus den Matrizen, mit denen jetzt entwickelt
        ''' wird). Liest die Kopfdaten der Datei, gehoert also nicht auf den Anzeigefaden.</summary>
        Public Function ApplyTransferredCameraProfileFrom(other As ImageAdjustments, targetPath As String) As CameraProfileTransfer
            If other Is Nothing OrElse Not other.CameraProfileKnown Then Return CameraProfileTransfer.None
            If String.IsNullOrWhiteSpace(targetPath) OrElse Not RawPreviewService.IsSupportedRaw(targetPath) OrElse
               RawDecodeService.IsLinearLightSource(targetPath) Then Return CameraProfileTransfer.None
            Dim before = CameraProfile
            Dim tableOrderBefore = EffectiveProfileTableOrder()
            Dim result As CameraProfileTransfer
            If String.IsNullOrWhiteSpace(other.CameraProfile) Then
                CameraProfile = "" : CameraProfileName = "" : CameraProfileDigest = "" : CameraProfileToneCurve = False
                result = CameraProfileTransfer.Standard
            ElseIf CameraProfileLibrary.IsFileProfileKey(other.CameraProfile) Then
                Dim own = RawDecodeService.FileCameraProfile(targetPath)
                If own Is Nothing Then
                    CameraProfile = "" : CameraProfileName = "" : CameraProfileDigest = "" : CameraProfileToneCurve = False
                    result = CameraProfileTransfer.Missing
                Else
                    CameraProfile = CameraProfileLibrary.FileProfileKey
                    CameraProfileName = own.ProfileName
                    CameraProfileDigest = own.Digest
                    CameraProfileToneCurve = other.CameraProfileToneCurve AndAlso own.HasToneCurve
                    result = CameraProfileTransfer.Transferred
                End If
            Else
                Dim keys = CameraProfileLibrary.CameraKeysForFile(targetPath)
                ' ZUERST DERSELBE INHALT: das Profil mit dem gespeicherten Fingerabdruck, wenn es zur
                ' Kamera des Ziels passt. Erst ohne ein solches nach dem Namen; sonst naehme ein
                ' gleichnamiges, aber anderes Profil den Platz der eigentlichen Wahl ein.
                Dim found As CameraProfileEntry = Nothing
                If Not String.IsNullOrEmpty(other.CameraProfileDigest) AndAlso keys.Count > 0 AndAlso
                   Not CameraProfileLibrary.IsNameProfileKey(other.CameraProfile) Then
                    Dim same = CameraProfileLibrary.Resolve(other.CameraProfile, other.CameraProfileDigest, other.CameraProfileName)
                    If same IsNot Nothing AndAlso keys.Contains(same.CameraKey) Then found = same
                End If
                If found Is Nothing Then found = CameraProfileLibrary.FindByName(If(other.CameraProfileName, ""), keys)
                If found Is Nothing Then
                    CameraProfile = "" : CameraProfileName = "" : CameraProfileDigest = "" : CameraProfileToneCurve = False
                    DiagnosticLogService.LogAlways("ImageAdjustments.CameraProfile",
                        $"kein Profil '{other.CameraProfileName}' fuer {IO.Path.GetFileName(targetPath)}, Standard")
                    ' Ein Name, der fuer den Standard steht, fehlt nicht: dann ohne Hinweis.
                    result = If(CameraProfileLibrary.IsDefaultReferenceName(other.CameraProfileName),
                                CameraProfileTransfer.Standard, CameraProfileTransfer.Missing)
                Else
                    CameraProfile = found.RelativePath
                    CameraProfileName = found.ProfileName
                    CameraProfileDigest = CameraProfileLibrary.DigestFor(found)
                    CameraProfileToneCurve = other.CameraProfileToneCurve AndAlso found.HasToneCurve
                    result = CameraProfileTransfer.Transferred
                End If
            End If
            ' Die Angabe des Referenzprogramms gilt nur fuer ein inhaltsgleiches Profil (gleicher
            ' eigener Fingerabdruck), nicht schon fuer eines gleichen Namens.
            CameraProfileXmpDigest = If(CameraProfile.Length > 0 AndAlso Not String.IsNullOrEmpty(CameraProfileDigest) AndAlso
                                        String.Equals(CameraProfileDigest, other.CameraProfileDigest, StringComparison.OrdinalIgnoreCase),
                                        If(other.CameraProfileXmpDigest, ""), "")
            If String.IsNullOrEmpty(before) <> String.IsNullOrEmpty(CameraProfile) Then FollowCameraProfileStart(targetPath, before)
            If Not String.Equals(before, CameraProfile, StringComparison.Ordinal) AndAlso
               WhiteBalanceAnchorX > 0.0 AndAlso WhiteBalanceAnchorY > 0.0 Then
                Dim white = RawDecodeService.CameraProfileAnchorFor(targetPath, ImageProcessor.LensChoiceFrom(Me))
                If white IsNot Nothing Then
                    WhiteBalanceAnchorX = white(0)
                    WhiteBalanceAnchorY = white(1)
                End If
            End If
            ' Die Fassung der Farbtabellen: aus der Quelle nur, wenn auch deren Weissabgleich ankam.
            SettleProfileTableOrder(tableOrderBefore, If(SameWhiteBalanceSliders(other), other, Nothing))
            Return result
        End Function

        Private Function SameWhiteBalanceSliders(other As ImageAdjustments) As Boolean
            Return WhiteBalanceKelvin = other.WhiteBalanceKelvin AndAlso WhiteBalanceKelvinTint = other.WhiteBalanceKelvinTint AndAlso
                   Temperature = other.Temperature AndAlso Tint = other.Tint
        End Function

        ''' <summary>Die Kalibrierung folgt dem Profil wie im Editor: jeder Regler, der auf dem
        ''' Startwert ohne Profil stand (Kalibrierung je Modell), geht mit Profil auf 0 und umgekehrt.
        ''' Nur mit der Einstellung, die diese Startwerte setzt.</summary>
        Private Sub FollowCameraProfileStart(path As String, before As String)
            If Not AppSettingsService.Load().UseCameraColorTable Then Return
            ' Die Kalibrierung je Modell, also die Startwerte im Standard: eine Profilvorgabe der
            ' Kamera aendert nichts daran, wohin die Regler ohne Profil gehoeren.
            Dim model = ForUneditedRaw(path, withCaptureWhiteBalance:=False, withCameraProfileDefault:=False)
            Dim hadProfile = Not String.IsNullOrEmpty(before)
            Dim Move = Function(current As Single, modelStart As Single) As Single
                           Dim oldStart = If(hadProfile, 0.0F, modelStart)
                           Dim newStart = If(hadProfile, modelStart, 0.0F)
                           Return If(Math.Abs(current - oldStart) < 0.0001F, newStart, current)
                       End Function
            CalibrationRedHue = Move(CalibrationRedHue, model.CalibrationRedHue)
            CalibrationRedSaturation = Move(CalibrationRedSaturation, model.CalibrationRedSaturation)
            CalibrationGreenHue = Move(CalibrationGreenHue, model.CalibrationGreenHue)
            CalibrationGreenSaturation = Move(CalibrationGreenSaturation, model.CalibrationGreenSaturation)
            CalibrationBlueHue = Move(CalibrationBlueHue, model.CalibrationBlueHue)
            CalibrationBlueSaturation = Move(CalibrationBlueSaturation, model.CalibrationBlueSaturation)
            CalibrationShadowTint = Move(CalibrationShadowTint, model.CalibrationShadowTint)
        End Sub

        ''' <summary>Nach dem Uebertragen eines Looks aus <paramref name="look"/> (Einfuegen, Vorlage,
        ''' Stapel): der Graufarbausgleich dieses Rezepts wird geleert und danach am ZIELBILD neu
        ''' gemessen, einmal und gleich ins Rezept (im Editor MeasurePendingFilmNegativeGrayBalance,
        ''' sonst ImageProcessor.MeasureFilmNegativeGrayBalanceFor). Er haengt am Motiv und an Basis
        ''' und Dichtepunkt, die der Look mitbringen kann.
        '''
        ''' Nur wenn der Look eine Umkehr oder einen Ausgleich mitbringt. Eine Ablage oder Vorlage
        ''' von vor dieser Regel traegt noch den Ausgleich ihres Quellbilds; ohne diesen Schritt kaeme
        ''' er beim Mischen der gesetzten Regler (MergeNonDefaultPixelAdjustmentsFrom) doch an. Ein
        ''' Look ohne Umkehr laesst den eigenen Ausgleich des Ziels stehen. Klonen innerhalb desselben
        ''' Bildes (Verlauf, Vorschau, Ebenen) laeuft nicht hierueber und behaelt den Wert.</summary>
        Public Sub ForgetTransferredNegativeGrayBalance(look As ImageAdjustments)
            If look Is Nothing Then Return
            If look.NegativeEnabled OrElse Not String.IsNullOrEmpty(look.NegativeGrayBalance) Then NegativeGrayBalance = ""
        End Sub

        ''' <summary>Setzt den Rahmen aus <paramref name="other"/> (Ablage oder Vorlage) in dieses
        ''' Rezept, als Gegenstück zu <see cref="ExtractTransferableAdjustments"/>. Die
        ''' Bildanpassungen fasst es nicht an; das tun CopyPixelAdjustmentsFrom oder
        ''' MergeNonDefaultPixelAdjustmentsFrom davor.
        '''
        ''' Bringt <paramref name="other"/> keinen Rahmen mit, bleibt alles, wie es ist, auch ein
        ''' vorhandener Rahmen. Sonst ERSETZT der mitgebrachte den vorhandenen, an dessen Platz in
        ''' der Objektliste und mit dessen Kennung, Gruppe, Ebenenmaske und Schnittmaske: was im Ziel
        ''' auf den Rahmen zeigt (eine Korrekturebene über ihm), zeigt danach auf den neuen. Gibt es
        ''' keinen, kommt er mit einer neuen Kennung ganz nach oben, wie beim Anlegen im Editor.
        ''' Weitere Rahmen im Ziel entfallen, es gibt höchstens einen.</summary>
        ''' <returns>True, wenn ein Rahmen gesetzt wurde.</returns>
        Public Function ApplyTransferredFrameFrom(other As ImageAdjustments) As Boolean
            Dim incoming = other?.Annotations?.FirstOrDefault(AddressOf IsFrameAnnotation)
            If incoming Is Nothing Then Return False
            If Annotations Is Nothing Then Annotations = New List(Of ImageAnnotation)()
            Dim frame = incoming.Clone()
            frame.MaskAnchor = Nothing
            Dim existingIndex = Annotations.FindIndex(AddressOf IsFrameAnnotation)
            If existingIndex < 0 Then
                frame.Id = Guid.NewGuid().ToString("N")
                frame.GroupId = ""
                frame.MaskId = ""
                frame.ClipToLayerBelow = False
                Annotations.Add(frame)
                Return True
            End If

            Dim existing = Annotations(existingIndex)
            frame.Id = existing.Id
            frame.GroupId = existing.GroupId
            frame.MaskId = existing.MaskId
            frame.ClipToLayerBelow = existing.ClipToLayerBelow
            Annotations(existingIndex) = frame
            For i = Annotations.Count - 1 To existingIndex + 1 Step -1
                If Not IsFrameAnnotation(Annotations(i)) Then Continue For
                Dim removedId = Annotations(i).Id
                If MaskedAdjustmentLayers IsNot Nothing Then
                    For Each layer In MaskedAdjustmentLayers
                        If layer IsNot Nothing AndAlso String.Equals(layer.StackAboveAnnotationId, removedId, StringComparison.Ordinal) Then
                            layer.StackAboveAnnotationId = frame.Id
                        End If
                    Next
                End If
                Annotations.RemoveAt(i)
            Next
            Return True
        End Function

        ''' <summary>True, sobald mindestens eine Korrekturebene IN den Objektstapel einsortiert ist.
        ''' Solche Ebenen wirken auf das Komposit und lassen sich deshalb nicht aus dem Basis-Cache
        ''' bedienen - der Editor muss dann voll rendern statt nur eine Region zu flicken.</summary>
        Public Function HasStackedCorrectionLayers() As Boolean
            If MaskedAdjustmentLayers Is Nothing Then Return False
            For Each l In MaskedAdjustmentLayers
                If l IsNot Nothing AndAlso Not String.IsNullOrEmpty(l.StackAboveAnnotationId) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Findet die Gruppe eines Objekts (Nothing, wenn es keiner angehört).</summary>
        Public Function FindAnnotationGroup(annotation As ImageAnnotation) As AnnotationGroup
            If annotation Is Nothing OrElse String.IsNullOrEmpty(annotation.GroupId) Then Return Nothing
            If AnnotationGroups Is Nothing Then Return Nothing
            For Each g In AnnotationGroups
                If g IsNot Nothing AndAlso String.Equals(g.Id, annotation.GroupId, StringComparison.Ordinal) Then Return g
            Next
            Return Nothing
        End Function

        ''' <summary>Die Gruppe zu einer Kennung.</summary>
        Public Function FindGroupById(groupId As String) As AnnotationGroup
            If String.IsNullOrEmpty(groupId) OrElse AnnotationGroups Is Nothing Then Return Nothing
            For Each g In AnnotationGroups
                If g IsNot Nothing AndAlso String.Equals(g.Id, groupId, StringComparison.Ordinal) Then Return g
            Next
            Return Nothing
        End Function

        ''' <summary>Die Gruppenkette von AUSSEN nach INNEN: die äußerste Gruppe zuerst, die
        ''' unmittelbare zuletzt. Leer, wenn die Kennung zu keiner Gruppe gehört.
        '''
        ''' DER RING WIRD ABGEFANGEN. Eine Gruppe, die sich mittelbar selbst enthält, gibt es über die
        ''' Oberfläche nicht - aber eine Datei kann alles enthalten, und eine Endlosschleife im
        ''' Renderer wäre ein hängendes Programm statt eines falschen Bildes.</summary>
        Public Function GroupChainOf(groupId As String) As System.Collections.Generic.List(Of AnnotationGroup)
            Dim chain As New System.Collections.Generic.List(Of AnnotationGroup)()
            Dim seen As New System.Collections.Generic.HashSet(Of String)(StringComparer.Ordinal)
            Dim current = FindGroupById(groupId)
            While current IsNot Nothing AndAlso seen.Add(current.Id)
                chain.Insert(0, current)
                current = FindGroupById(current.ParentGroupId)
            End While
            Return chain
        End Function

        ''' <summary>DER Chokepoint für „wird dieses Objekt gezeichnet?": eigenes IsVisible UND die
        ''' Sichtbarkeit seiner Gruppe - und der ihrer Elterngruppen. Jede Renderstelle, die bisher
        ''' `annotation.IsVisible` gelesen hat, muss hierüber gehen - sonst blendet der Gruppenschalter
        ''' im Panel nichts aus.</summary>
        Public Function IsAnnotationRenderVisible(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing OrElse Not annotation.IsVisible Then Return False
            Return IsGroupChainVisible(annotation.GroupId)
        End Function

        ''' <summary>Sind ALLE Gruppen der Kette sichtbar? Eine ausgeblendete Elterngruppe nimmt die
        ''' Untergruppe mit, auch wenn deren eigenes Auge offen ist.</summary>
        Public Function IsGroupChainVisible(groupId As String) As Boolean
            If String.IsNullOrEmpty(groupId) Then Return True
            For Each g In GroupChainOf(groupId)
                If Not g.IsVisible Then Return False
            Next
            Return True
        End Function

        ''' <summary>Ist dieses Objekt geometrisch gesperrt - eigenes Schloss oder das seiner Gruppe?
        ''' Der Renderer fragt das nie; es entscheidet allein, was der Editor zulässt.</summary>
        Public Function IsAnnotationGeometryLocked(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing Then Return False
            If annotation.IsLocked Then Return True
            ' EINE gesperrte Gruppe der Kette genügt: wer die äußere sperrt, meint alles darin.
            For Each g In GroupChainOf(annotation.GroupId)
                If g.IsLocked Then Return True
            Next
            Return False
        End Function

        ''' <summary>Wie IsAnnotationRenderVisible, aber für lokale Korrekturebenen: eigene Sichtbarkeit
        ''' UND die ihrer Gruppe.</summary>
        Public Function IsMaskedLayerRenderVisible(layer As MaskedAdjustmentLayer) As Boolean
            If layer Is Nothing OrElse Not layer.IsVisible Then Return False
            Return IsGroupChainVisible(layer.GroupId)
        End Function

        ''' <summary>True, sobald irgendeine Pixel-Anpassung von der Voreinstellung abweicht. Nur dann muss
        ''' ein Objekt überhaupt über die (teure) eigene Ebene gerendert werden.</summary>
        Public Function HasPixelAdjustments() As Boolean
            Dim neutral = New ImageAdjustments()
            For Each p In PixelAdjustmentProperties()
                ' Die Fassung des Dunstes allein ist keine Anpassung; mit Dunst zaehlt der Dunst.
                If p.Name = NameOf(HazeModel) Then Continue For
                ' Ebenso die Fassung der Koernung und die Tonfassung.
                If p.Name = NameOf(GrainModel) Then Continue For
                If p.Name = NameOf(ToneRuleVersion) Then Continue For
                ' Ebenso die Fassung des Kontrasts; mit ihr zaehlt der Kontrast.
                If p.Name = NameOf(ContrastPivotVersion) Then Continue For
                ' Ebenso die Fassung der Lichter nach den Nachbarn; mit ihr zaehlen die Lichter.
                If p.Name = NameOf(HighlightsShapeVersion) Then Continue For
                ' Ebenso die Fassung ihrer Buntheit.
                If p.Name = NameOf(HighlightsChromaVersion) Then Continue For
                ' Ebenso die Fassung der gehobenen Tiefen; mit ihr zaehlen die Tiefen.
                If p.Name = NameOf(ShadowsGainVersion) Then Continue For
                ' Ebenso die Fassung der Mitteltoene; mit ihr zaehlen die Mitteltoene.
                If p.Name = NameOf(MidtonesVersion) Then Continue For
                ' Ebenso die Fassung der Saettigung; mit ihr zaehlt die Saettigung.
                If p.Name = NameOf(SaturationVersion) Then Continue For
                ' Ebenso die Fassung von Weiss; mit ihr zaehlt Weiss.
                If p.Name = NameOf(WhitesShapeVersion) Then Continue For
                ' Ebenso die Fassung von Schwarz; mit ihr zaehlt Schwarz.
                If p.Name = NameOf(BlacksShapeVersion) Then Continue For
                ' Ebenso die Fassung der Belichtung; mit ihr zaehlt die Belichtung.
                If p.Name = NameOf(ExposureShapeVersion) Then Continue For
                ' Ebenso die Fassung des Restores der Tonstufe; mit ihr zaehlen die Tonregler.
                If p.Name = NameOf(ToneRestoreVersion) Then Continue For
                ' Ebenso die Fassung des Farbmischers; mit ihr zaehlen seine Baender.
                If p.Name = NameOf(MixerVersion) Then Continue For
                ' Ebenso die Fassung der Raender zur Transparenz; mit ihr zaehlen ihre Regler.
                If p.Name = NameOf(TransparentEdgeModel) Then Continue For
                ' Ebenso die Fassung der Struktur; mit ihr zaehlt die Struktur.
                If p.Name = NameOf(StructureVersion) Then Continue For
                ' Ebenso die Fassung der Farbrauschminderung; mit ihr zaehlt ihr Regler.
                If p.Name = NameOf(ColorNoiseModel) Then Continue For
                ' Ebenso die Fassung des Zurueckrechnens; mit ihm zaehlt das Verfahren.
                If p.Name = NameOf(SharpenDeconvolutionModel) Then Continue For
                ' Ebenso die Fassung der Rauschschwelle; mit ihr zaehlt die Schwelle.
                If p.Name = NameOf(SharpenNoiseThresholdModel) Then Continue For
                If Not Object.Equals(p.GetValue(Me), p.GetValue(neutral)) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Was zur DATEI gehoert und nicht zur Bearbeitung: Masse, Koordinatenfassung,
        ''' Aufnahme-Weissabgleich, Arbeitsbild, Auswahl, Ansichtszustand und die Fassung der
        ''' Entwicklung einer CHDK-DNG. Ein Rezept, das sich nur
        ''' darin von den Startwerten unterscheidet, gilt nicht als bearbeitet. Der Sensorrand steht
        ''' NICHT hier: er startet bei jeder RAW an, und wer ihn abschaltet, aendert das Bild
        ''' sichtbar.</summary>
        Private Shared ReadOnly FileOwnedPropertyNames As String() = {
            "SourceWidthPixels", "SourceHeightPixels", "RecipeCoordinateVersion",
            "WhiteBalanceAnchorX", "WhiteBalanceAnchorY", "WhiteBalanceCamera", "WhiteBalanceBakedGains", "WhiteBalanceModel", "WhiteBalanceMode",
            "WorkingImageVersion", "WorkingImageHasTransparency", "WorkingImageExposure", "BakedOperationsApplied",
            "ChdkDevelopmentVersion", "HighlightColorVersion", "CameraVignettingVersion", "HdrStillVersion", "RawModelDenoiseMethod", "RawModelDenoiseNetwork",
            "SelectionScopeEnabled", "HasActiveSelection", "ActiveSelectionIsMask",
            "SelectionXPercent", "SelectionYPercent", "SelectionWidthPercent", "SelectionHeightPercent",
            "SelectionShapeMode", "SelectionShapePointsX", "SelectionShapePointsY",
            "SelectionMaskLeft", "SelectionMaskTop", "SelectionMaskRight", "SelectionMaskBottom",
            "SelectionMaskPngBase64", "SelectionFeatherPixels", "SelectionMaskSoftBaked",
            "GlobalAdjustmentsHidden", "BackgroundHidden", "PixelLayerHidden",
            "BaseLayerLockPosition", "BaseLayerLockTransparency"}

        ''' <summary>Startwerte einer RAW, die mit der Kameratabelle und den Einstellungen wandern
        ''' (ForUneditedRaw): die Farbkalibrierung, die Farbrausch-Vorgaben, Schaerfe und Rauschen
        ''' aus den Einstellungen und der Sensorrand. Fuer die nachsichtige Pruefung zaehlen sie nicht
        ''' als Bearbeitung: eine aeltere Begleitdatei ohne Vermerk, etwa nur mit Sternen, traegt dort
        ''' die Vorgaben von damals (Schaerfe 0, Sensorrand aus).</summary>
        Private Shared ReadOnly MovingStartValueNames As String() = {
            "CalibrationRedHue", "CalibrationRedSaturation", "CalibrationGreenHue", "CalibrationGreenSaturation",
            "CalibrationBlueHue", "CalibrationBlueSaturation", "CalibrationShadowTint",
            "FarbrauschGrob", "ColorNoiseReduction",
            "Sharpness", "SharpenDetail", "NoiseReduction", "RawSensorEdgeCrop", "RawCameraAspectCrop"}

        ''' <summary>Wie weit die Belichtung in der nachsichtigen Pruefung von der Grundbelichtung
        ''' abweichen darf, in Blendenstufen: die Kameratabelle verschiebt sie bei einem neuen Eingang
        ''' um einige Hundertstel.</summary>
        Private Const LenientExposureStops As Double = 0.15

        ''' <summary>Traegt dieses Rezept eine Bearbeitung gegenueber den Startwerten
        ''' <paramref name="start"/> derselben Datei? Verglichen wird ueber die Serialisierung, ein
        ''' neues Feld ist damit von selbst dabei: Regler, Geometrie, Masken, Objekte, Retusche und
        ''' eingebackene Vorgaenge zaehlen, die Felder der Datei (FileOwnedPropertyNames) nicht.
        '''
        ''' <paramref name="lenient"/> fuer ein Rezept, dessen Startwerte nicht bekannt sind (eine
        ''' Begleitdatei ohne Vermerk): dann zaehlen auch die wandernden Startwerte nicht
        ''' (MovingStartValueNames), und die Belichtung erst ab LenientExposureStops Abstand.</summary>
        Public Function IsEditedComparedTo(start As ImageAdjustments, Optional lenient As Boolean = False) As Boolean
            Dim own = FpxService.DeserializeAdjustments(FpxService.SerializeAdjustments(Me))
            Dim reference = FpxService.DeserializeAdjustments(FpxService.SerializeAdjustments(If(start, New ImageAdjustments())))
            If own Is Nothing OrElse reference Is Nothing Then Return True
            Dim names = If(lenient, FileOwnedPropertyNames.Concat(MovingStartValueNames), FileOwnedPropertyNames)
            Dim type = GetType(ImageAdjustments)
            For Each name In names
                Dim p = type.GetProperty(name)
                If p IsNot Nothing AndAlso p.CanRead AndAlso p.CanWrite Then p.SetValue(own, p.GetValue(reference))
            Next
            ' Ohne hinzugefuegten Dunst ist dessen Fassung bedeutungslos (HazeModel).
            If own.Haze <= 0 Then own.HazeModel = 0
            If reference.Haze <= 0 Then reference.HazeModel = 0
            ' Ohne Korn ebenso dessen Fassung (GrainModel).
            If own.Grain <= 0 Then own.GrainModel = 0
            If reference.Grain <= 0 Then reference.GrainModel = 0
            ' Die Tonfassung wirkt nur mit Belichtung ueber 0 und abgesenkten Lichtern.
            If Not own.ToneRuleMatters() Then own.ToneRuleVersion = 0
            If Not reference.ToneRuleMatters() Then reference.ToneRuleVersion = 0
            ' Die Fassung des Kontrasts wirkt nur mit Kontrast.
            If Not own.ContrastPivotMatters() Then own.ContrastPivotVersion = 0
            If Not reference.ContrastPivotMatters() Then reference.ContrastPivotVersion = 0
            ' Die Fassung der Lichter nach den Nachbarn wirkt nur mit Lichtern.
            If Not own.HighlightsShapeMatters() Then own.HighlightsShapeVersion = 0
            If Not reference.HighlightsShapeMatters() Then reference.HighlightsShapeVersion = 0
            ' Die Fassung der Buntheit abgesenkter Lichter wirkt nur mit Lichtern unter 0.
            If Not own.HighlightsChromaMatters() Then own.HighlightsChromaVersion = 0
            If Not reference.HighlightsChromaMatters() Then reference.HighlightsChromaVersion = 0
            ' Die Fassung der gehobenen Tiefen wirkt nur mit gehobenen Tiefen.
            If Not own.ShadowsGainMatters() Then own.ShadowsGainVersion = 0
            If Not reference.ShadowsGainMatters() Then reference.ShadowsGainVersion = 0
            ' Die Fassung der Mitteltoene wirkt nur mit Mitteltoenen.
            If Not own.MidtonesMatters() Then own.MidtonesVersion = 0
            If Not reference.MidtonesMatters() Then reference.MidtonesVersion = 0
            ' Die Fassung der Saettigung wirkt nur mit Saettigung.
            If Not own.SaturationMatters() Then own.SaturationVersion = 0
            If Not reference.SaturationMatters() Then reference.SaturationVersion = 0
            ' Die Fassung von Weiss wirkt nur mit Weiss.
            If Not own.WhitesShapeMatters() Then own.WhitesShapeVersion = 0
            If Not reference.WhitesShapeMatters() Then reference.WhitesShapeVersion = 0
            ' Die Fassung von Schwarz wirkt nur mit Schwarz unter 0.
            If Not own.BlacksShapeMatters() Then own.BlacksShapeVersion = 0
            If Not reference.BlacksShapeMatters() Then reference.BlacksShapeVersion = 0
            ' Die Fassung der Belichtung ist allein nie eine Bearbeitung: eine RAW mit Startbelichtung und
            ' gespeichertem Rezept der Fassung 0 gilt gegen die Startwerte der Fassung 1 als unbearbeitet.
            own.ExposureShapeVersion = reference.ExposureShapeVersion
            ' Die Fassung der Farbtabellen wirkt nur mit Kameraprofil und eigenem Weissabgleich.
            If Not own.ProfileTableOrderMatters() Then own.ProfileTableOrderVersion = 0
            If Not reference.ProfileTableOrderMatters() Then reference.ProfileTableOrderVersion = 0
            ' Die Fassung des Restores der Tonstufe wirkt nur mit einem Tonregler oder einer Kurve.
            If Not own.ToneRestoreMatters() Then own.ToneRestoreVersion = 0
            If Not reference.ToneRestoreMatters() Then reference.ToneRestoreVersion = 0
            ' Die Fassung des Farbmischers wirkt nur mit einem Band des Farbmischers.
            If Not own.MixerMatters() Then own.MixerVersion = 0
            If Not reference.MixerMatters() Then reference.MixerVersion = 0
            ' Die Fassung der Struktur wirkt nur mit Struktur.
            If Not own.StructureMatters() Then own.StructureVersion = 0
            If Not reference.StructureMatters() Then reference.StructureVersion = 0
            ' Die Rauschschwelle der Schaerfe hat keinen Regler; sie ist ein Stand der Startwerte und
            ' allein nie eine Bearbeitung (SharpenNoiseThreshold), weder neu gegen alt noch umgekehrt.
            own.SharpenNoiseThreshold = reference.SharpenNoiseThreshold
            ' Ebenso ihre Fassung (SharpenNoiseThresholdModel).
            own.SharpenNoiseThresholdModel = reference.SharpenNoiseThresholdModel
            ' Die Fassung der Farbrauschminderung ist allein nie eine Bearbeitung (ColorNoiseModel):
            ' eine RAW mit gespeichertem Rezept der Fassung 0 gegen die Startwerte der Fassung 1 so
            ' wenig wie umgekehrt.
            own.ColorNoiseModel = reference.ColorNoiseModel
            ' Ebenso die Fassung der Raender zur Transparenz (TransparentEdgeModel).
            own.TransparentEdgeModel = reference.TransparentEdgeModel
            ' Die Fassung des Zurueckrechnens zaehlt nur mit dem Zurueckrechnen; dort ist sie Teil
            ' der Wahl des Verfahrens (SharpenDeconvolutionModel).
            If own.SharpenMethod <> SharpenMethod.Deconvolution Then own.SharpenDeconvolutionModel = 0
            If reference.SharpenMethod <> SharpenMethod.Deconvolution Then reference.SharpenDeconvolutionModel = 0
            ' Was die Automatik der Farbsaeume gesetzt hat, ist keine Bearbeitung (LensTcaAuto): die
            ' beiden Regler und ihr Vermerk gelten dann als Startwerte. Werte von Hand zaehlen.
            If own.LensTcaAuto > 0 Then
                own.LensTcaRed = reference.LensTcaRed : own.LensTcaBlue = reference.LensTcaBlue : own.LensTcaAuto = reference.LensTcaAuto
            End If
            ' Ohne Korn wirken auch Groesse, Rauheit und Farbe des Korns nicht. Neues Korn setzt Groesse
            ' und Rauheit auf seine Startwerte (EditorViewModel.Grain); zurueck auf null bleiben sie
            ' stehen und sollen das Bild nicht zur Bearbeitung machen.
            If own.Grain <= 0 Then
                own.GrainSize = reference.GrainSize : own.GrainFrequency = reference.GrainFrequency : own.GrainColor = reference.GrainColor
            End If
            ' Nachsichtig gilt auch 0 als Startwert: Rezepte aus der Zeit vor der Kameratabelle tragen
            ' dort 0 statt der heutigen Grundbelichtung.
            If lenient AndAlso (own.Exposure = 0.0F OrElse
                                Math.Abs(own.Exposure - reference.Exposure) <= LenientExposureStops * ExposurePointsPerStop) Then
                own.Exposure = reference.Exposure
            End If
            Return Not String.Equals(FpxService.SerializeAdjustments(own), FpxService.SerializeAdjustments(reference), StringComparison.Ordinal)
        End Function

        ''' <summary>Nur in Ablage und eigener Vorlage: die Regler, die beim Kopieren oder Speichern auf
        ''' dem Startwert des Quellbilds standen (AdjustmentTransfer.StartFields). Beim Uebertragen
        ''' bekommt das Ziel dort seinen eigenen Startwert. Leer heisst: von einem Bild, aber nichts
        ''' davon bekannt (Ablage oder Vorlage aus einer Fassung ohne den Vermerk); ebenso ein XMP-Preset
        ''' (XmpPresetService.LoadBatchLook) und ein eingebauter Look (AdjustmentTransfer.BuiltInLook) im
        ''' Stapel. Nothing heisst: kein uebertragener Look, also das Rezept eines Bildes, ein Filter mit
        ''' eigener Matrix, eine LUT.
        '''
        ''' Geschrieben wird das Feld nur, wenn es etwas traegt; im Rezept eines Bildes steht es nie.
        ''' Eine aeltere Fassung fuehrt es als unbekanntes Feld und uebertraegt wie bisher.
        ''' Strukturell: es wandert mit keinem Look ins Ziel.</summary>
        <System.Text.Json.Serialization.JsonIgnore(Condition:=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)>
        Public Property StartValueFields As List(Of String)

        ''' <summary>Nur im Look eines XMP-Presets (XmpPresetService.LoadBatchLook) und in einem eingebauten
        ''' Look im Stapel (AdjustmentTransfer.BuiltInLook): seine Belichtung kommt auf den Startwert
        ''' des Zielbilds obendrauf, statt ihn zu ersetzen (AdjustmentTransfer). Nie
        ''' gespeichert, nie im Rezept eines Bildes.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property ExposureOnStartValue As Boolean

        ''' <summary>Nur im Look eines XMP-Presets mit Kelvin-Zahl (XmpPresetService.LoadBatchLook): er
        ''' traegt den Weissabgleich in beiden Formen, Kelvin und Toenung fuer eine RAW mit
        ''' Aufnahme-Weisspunkt, Temperatur und Toenung fuer jedes andere Bild. Das Ziel entscheidet
        ''' (AdjustmentTransfer). Nie gespeichert, nie im Rezept eines Bildes.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property KelvinHasRelativeForm As Boolean

        ''' <summary>Nur in einem Look fuer den Stapel (AdjustmentEntries.LoadPresetLook,
        ''' XmpPresetService.LoadBatchLook): er enthaelt den Weissabgleich, auch wenn dessen Felder alle
        ''' null sind. "Wie Aufnahme" ist sonst nicht von "enthaelt keinen" zu unterscheiden
        ''' (AdjustmentTransfer.Overlay). Nie gespeichert, nie im Rezept eines Bildes.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property SetsWhiteBalance As Boolean

        ''' <summary>Die Felder eines Rezepts, die DIESE Fassung nicht kennt, so wie sie in der Datei
        ''' standen. Sie stammen aus einer neueren Fassung (zweiter Rechner, Freigabe, Flathub-Paket
        ''' hinter dem eigenen) und werden beim Schreiben unveraendert zurueckgeschrieben. Ohne sie
        ''' liesse das Lesen sie fallen, und der naechste Stern auf diesem Rechner loeschte die
        ''' Bearbeitung der neueren Fassung still (siehe RawSidecarService.FloorFormatVersion).
        ''' Nothing, solange es keine gibt. Strukturell: wandert weder mit einem Look noch auf eine
        ''' Maskenebene.</summary>
        <System.Text.Json.Serialization.JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Function Clone() As ImageAdjustments
            Dim result = New ImageAdjustments With {
                .UnknownFields = If(UnknownFields Is Nothing, Nothing,
                                    New Dictionary(Of String, System.Text.Json.JsonElement)(UnknownFields, StringComparer.Ordinal)),
                .StartValueFields = If(StartValueFields Is Nothing, Nothing, New List(Of String)(StartValueFields)),
                .ExposureOnStartValue = ExposureOnStartValue,
                .KelvinHasRelativeForm = KelvinHasRelativeForm,
                .SetsWhiteBalance = SetsWhiteBalance,
                .Exposure = Exposure,
                .SourceWidthPixels = SourceWidthPixels,
                .SourceHeightPixels = SourceHeightPixels,
                .RecipeCoordinateVersion = RecipeCoordinateVersion,
                .WhiteBalanceModel = WhiteBalanceModel,
                .WhiteBalanceMode = WhiteBalanceMode,
                .WhiteBalanceAnchorX = WhiteBalanceAnchorX,
                .WhiteBalanceAnchorY = WhiteBalanceAnchorY,
                .WhiteBalanceCamera = WhiteBalanceCamera,
                .WhiteBalanceBakedGains = WhiteBalanceBakedGains,
                .WhiteBalanceKelvin = WhiteBalanceKelvin,
                .WhiteBalanceKelvinTint = WhiteBalanceKelvinTint,
                .RawHighlightRecovery = RawHighlightRecovery,
                .RawSensorEdgeCrop = RawSensorEdgeCrop,
                .RawCameraAspectCrop = RawCameraAspectCrop,
                .ChdkDevelopmentVersion = ChdkDevelopmentVersion,
                .HighlightColorVersion = HighlightColorVersion,
                .CameraVignettingVersion = CameraVignettingVersion,
                .HdrStillVersion = HdrStillVersion,
                .CameraProfile = CameraProfile,
                .CameraProfileName = CameraProfileName,
                .CameraProfileDigest = CameraProfileDigest,
                .CameraProfileToneCurve = CameraProfileToneCurve,
                .CameraProfileXmpDigest = CameraProfileXmpDigest,
                .CameraProfileSourcePath = CameraProfileSourcePath,
                .ProfileTableOrderVersion = ProfileTableOrderVersion,
                .RawModelDenoise = RawModelDenoise,
                .RawModelDenoiseStrength = RawModelDenoiseStrength,
                .RawModelDenoiseMethod = RawModelDenoiseMethod,
                .RawModelDenoiseNetwork = RawModelDenoiseNetwork,
                .LensDistortion = LensDistortion,
                .LensTca = LensTca,
                .LensVignetting = LensVignetting,
                .LensModel = LensModel,
                .LensDistortionAmount = LensDistortionAmount,
                .LensTcaAmount = LensTcaAmount,
                .LensVignettingAmount = LensVignettingAmount,
                .LensTcaRed = LensTcaRed,
                .LensTcaBlue = LensTcaBlue,
                .LensTcaAuto = LensTcaAuto,
                .ForeignMasksSkipped = ForeignMasksSkipped,
                .DefringePurple = DefringePurple,
                .WorkingImageVersion = WorkingImageVersion,
                .WorkingImageHasTransparency = WorkingImageHasTransparency,
                .WorkingImageExposure = WorkingImageExposure,
                .ExposureInSource = ExposureInSource,
                .SourceFollowsRawExposure = SourceFollowsRawExposure,
                .KneeInSource = KneeInSource,
                .SourceFromRawStage = SourceFromRawStage,
                .ContrastPivotInSource = ContrastPivotInSource,
                .StartExposureInSource = StartExposureInSource,
                .RampBlackShareInSource = RampBlackShareInSource,
                .ShadowSaturationInSource = ShadowSaturationInSource,
                .SharpnessAtOutputScale = SharpnessAtOutputScale,
                .BakedOperationsApplied = BakedOperationsApplied,
                .Brightness = Brightness,
                .Contrast = Contrast,
                .Saturation = Saturation,
                .Vibrance = Vibrance,
                .CalibrationRedHue = CalibrationRedHue,
                .CalibrationRedSaturation = CalibrationRedSaturation,
                .CalibrationGreenHue = CalibrationGreenHue,
                .CalibrationGreenSaturation = CalibrationGreenSaturation,
                .CalibrationBlueHue = CalibrationBlueHue,
                .CalibrationBlueSaturation = CalibrationBlueSaturation,
                .CalibrationShadowTint = CalibrationShadowTint,
                .ChannelMixerRedRed = ChannelMixerRedRed, .ChannelMixerRedGreen = ChannelMixerRedGreen,
                .ChannelMixerRedBlue = ChannelMixerRedBlue, .ChannelMixerRedConstant = ChannelMixerRedConstant,
                .ChannelMixerGreenRed = ChannelMixerGreenRed, .ChannelMixerGreenGreen = ChannelMixerGreenGreen,
                .ChannelMixerGreenBlue = ChannelMixerGreenBlue, .ChannelMixerGreenConstant = ChannelMixerGreenConstant,
                .ChannelMixerBlueRed = ChannelMixerBlueRed, .ChannelMixerBlueGreen = ChannelMixerBlueGreen,
                .ChannelMixerBlueBlue = ChannelMixerBlueBlue, .ChannelMixerBlueConstant = ChannelMixerBlueConstant,
                .ChannelMixerMonochrome = ChannelMixerMonochrome,
                .ChannelMixerGrayRed = ChannelMixerGrayRed, .ChannelMixerGrayGreen = ChannelMixerGrayGreen,
                .ChannelMixerGrayBlue = ChannelMixerGrayBlue, .ChannelMixerGrayConstant = ChannelMixerGrayConstant,
                .GradientMapShadowColor = GradientMapShadowColor, .GradientMapHighlightColor = GradientMapHighlightColor,
                .GradientMapAmount = GradientMapAmount,
                .PosterizeLevels = PosterizeLevels, .ThresholdLevel = ThresholdLevel,
                .Highlights = Highlights,
                .ShadowsLevel = ShadowsLevel,
                .Whites = Whites,
                .Blacks = Blacks,
                .Temperature = Temperature,
                .Tint = Tint,
                .Sharpness = Sharpness,
                .NoiseReduction = NoiseReduction,
                .NoiseReductionMethod = NoiseReductionMethod,
                .ColorNoiseReduction = ColorNoiseReduction,
                .FarbrauschGrob = FarbrauschGrob,
                .ColorNoiseCoarseScale = ColorNoiseCoarseScale,
                .ColorNoiseAdd = ColorNoiseAdd,
                .DustScratches = DustScratches,
                .Haze = Haze,
                .HazeModel = HazeModel,
                .ToneRuleVersion = ToneRuleVersion,
                .ContrastPivotVersion = ContrastPivotVersion,
                .HighlightsShapeVersion = HighlightsShapeVersion,
                .HighlightsChromaVersion = HighlightsChromaVersion,
                .ShadowsGainVersion = ShadowsGainVersion,
                .Midtones = Midtones,
                .MidtonesVersion = MidtonesVersion,
                .SaturationVersion = SaturationVersion,
                .WhitesShapeVersion = WhitesShapeVersion,
                .BlacksShapeVersion = BlacksShapeVersion,
                .ExposureShapeVersion = ExposureShapeVersion,
                .ToneRestoreVersion = ToneRestoreVersion,
                .MixerVersion = MixerVersion,
                .TransparentEdgeModel = TransparentEdgeModel,
                .AddNoise = AddNoise,
                .Structure = [Structure],
                .StructureVersion = StructureVersion,
                .Glow = Glow,
                .Vignette = Vignette,
                .VignetteTransition = VignetteTransition,
                .VignetteRoundness = VignetteRoundness,
                .VignetteFeather = VignetteFeather,
                .VignetteCenterX = VignetteCenterX,
                .VignetteCenterY = VignetteCenterY,
                .TiltShiftAmount = TiltShiftAmount,
                .TiltShiftCenterX = TiltShiftCenterX,
                .TiltShiftCenterY = TiltShiftCenterY,
                .TiltShiftAngle = TiltShiftAngle,
                .TiltShiftFocus = TiltShiftFocus,
                .TiltShiftTransition = TiltShiftTransition,
                .Grain = Grain,
                .GrainModel = GrainModel,
                .ColorNoiseModel = ColorNoiseModel,
                .Clarity = Clarity,
                .NegativeEnabled = NegativeEnabled,
                .NegativeMonochrome = NegativeMonochrome,
                .NegativeBaseColor = NegativeBaseColor,
                .NegativeDensityColor = NegativeDensityColor,
                .NegativeGamma = NegativeGamma,
                .NegativeModel = NegativeModel,
                .NegativeGrayBalance = NegativeGrayBalance,
                .CurveRgbPoints = CurveRgbPoints,
                .CurveRedPoints = CurveRedPoints,
                .CurveGreenPoints = CurveGreenPoints,
                .CurveBluePoints = CurveBluePoints,
                .CurveLuminancePoints = CurveLuminancePoints,
                .RedHue = RedHue,
                .RedSaturation = RedSaturation,
                .RedLuminance = RedLuminance,
                .OrangeHue = OrangeHue,
                .OrangeSaturation = OrangeSaturation,
                .OrangeLuminance = OrangeLuminance,
                .YellowHue = YellowHue,
                .YellowSaturation = YellowSaturation,
                .YellowLuminance = YellowLuminance,
                .GreenHue = GreenHue,
                .GreenSaturation = GreenSaturation,
                .GreenLuminance = GreenLuminance,
                .AquaHue = AquaHue,
                .AquaSaturation = AquaSaturation,
                .AquaLuminance = AquaLuminance,
                .BlueHue = BlueHue,
                .BlueSaturation = BlueSaturation,
                .BlueLuminance = BlueLuminance,
                .PurpleHue = PurpleHue,
                .PurpleSaturation = PurpleSaturation,
                .PurpleLuminance = PurpleLuminance,
                .MagentaHue = MagentaHue,
                .MagentaSaturation = MagentaSaturation,
                .MagentaLuminance = MagentaLuminance,
                .ColorGradeShadowHue = ColorGradeShadowHue,
                .ColorGradeShadowSaturation = ColorGradeShadowSaturation,
                .ColorGradeShadowLuminance = ColorGradeShadowLuminance,
                .ColorGradeMidtoneHue = ColorGradeMidtoneHue,
                .ColorGradeMidtoneSaturation = ColorGradeMidtoneSaturation,
                .ColorGradeMidtoneLuminance = ColorGradeMidtoneLuminance,
                .ColorGradeHighlightHue = ColorGradeHighlightHue,
                .ColorGradeHighlightSaturation = ColorGradeHighlightSaturation,
                .ColorGradeHighlightLuminance = ColorGradeHighlightLuminance,
                .ColorGradeGlobalHue = ColorGradeGlobalHue,
                .ColorGradeGlobalSaturation = ColorGradeGlobalSaturation,
                .ColorGradeGlobalLuminance = ColorGradeGlobalLuminance,
                .ColorGradeBalance = ColorGradeBalance,
                .ColorGradeBlending = ColorGradeBlending,
                .RotationDegrees = RotationDegrees,
                .PerspectiveHorizontal = PerspectiveHorizontal,
                .PerspectiveVertical = PerspectiveVertical,
                .PerspectiveAspect = PerspectiveAspect,
                .PerspectiveScale = PerspectiveScale,
                .PerspectiveCorner0X = PerspectiveCorner0X, .PerspectiveCorner0Y = PerspectiveCorner0Y,
                .PerspectiveCorner1X = PerspectiveCorner1X, .PerspectiveCorner1Y = PerspectiveCorner1Y,
                .PerspectiveCorner2X = PerspectiveCorner2X, .PerspectiveCorner2Y = PerspectiveCorner2Y,
                .PerspectiveCorner3X = PerspectiveCorner3X, .PerspectiveCorner3Y = PerspectiveCorner3Y,
                .ImageWarp = ImageWarp?.Clone(),
                .StraightenDegrees = StraightenDegrees,
                .StraightenExpandCanvas = StraightenExpandCanvas,
                .StraightenAutoCrop = StraightenAutoCrop,
                .FlipHorizontal = FlipHorizontal,
                .FlipVertical = FlipVertical,
                .CropLeftPercent = CropLeftPercent,
                .CropTopPercent = CropTopPercent,
                .CropRightPercent = CropRightPercent,
                .CropBottomPercent = CropBottomPercent,
                .ResizeWidth = ResizeWidth,
                .ResizeHeight = ResizeHeight,
                .LockResizeAspect = LockResizeAspect,
                .ResizeFitInsideBox = ResizeFitInsideBox,
                .ResizeRotateBox = ResizeRotateBox,
                .ResizeScalePercent = ResizeScalePercent,
                .NoResizeUpscale = NoResizeUpscale,
                .ResizeInterpolation = ResizeInterpolation,
                .UpscaleModel = UpscaleModel,
                .CanvasWidth = CanvasWidth,
                .CanvasHeight = CanvasHeight,
                .LockCanvasAspect = LockCanvasAspect,
                .CanvasAnchor = CanvasAnchor,
                .CanvasBackgroundColor = CanvasBackgroundColor,
                .FilterPreset = FilterPreset,
                .FilterStrength = FilterStrength,
                .ExtensionSettings = ExtensionSettings,
                .LutPath = LutPath,
                .LutStrength = LutStrength,
                .RetouchSpots = RetouchSpots.Select(Function(s) s.Clone()).ToList(),
                .BakedOperations = BakedOperations.Select(Function(o) o.Clone()).ToList(),
                .Annotations = Annotations.Select(Function(a) a.Clone()).ToList(),
                .AnnotationGroups = If(AnnotationGroups, New System.Collections.Generic.List(Of AnnotationGroup)()).
                    Where(Function(g) g IsNot Nothing).Select(Function(g) g.Clone()).ToList(),
                .RasterPaintStrokes = RasterPaintStrokes.Select(Function(s) s.Clone()).ToList(),
                .Masks = If(Masks, New List(Of ImageMask)()).Where(Function(m) m IsNot Nothing).Select(Function(m) m.Clone()).ToList(),
                .MaskedAdjustmentLayers = If(MaskedAdjustmentLayers, New List(Of MaskedAdjustmentLayer)()).Where(Function(l) l IsNot Nothing).Select(Function(l) l.Clone()).ToList(),
                .LightSources = If(LightSources, New List(Of LightSource)()).Where(Function(l) l IsNot Nothing).Select(Function(l) l.Clone()).ToList(),
                .LightDepthToken = LightDepthToken,
                .LightAmbient = LightAmbient,
                .SelectionScopeEnabled = SelectionScopeEnabled,
                .HasActiveSelection = HasActiveSelection,
                .ActiveSelectionIsMask = ActiveSelectionIsMask,
                .SelectionXPercent = SelectionXPercent,
                .SelectionYPercent = SelectionYPercent,
                .SelectionWidthPercent = SelectionWidthPercent,
                .SelectionHeightPercent = SelectionHeightPercent,
                .SelectionShapeMode = SelectionShapeMode,
                .SelectionShapePointsX = If(SelectionShapePointsX Is Nothing, Nothing, SelectionShapePointsX.ToArray()),
                .SelectionShapePointsY = If(SelectionShapePointsY Is Nothing, Nothing, SelectionShapePointsY.ToArray()),
                .SelectionMaskLeft = SelectionMaskLeft,
                .SelectionMaskTop = SelectionMaskTop,
                .SelectionMaskRight = SelectionMaskRight,
                .SelectionMaskBottom = SelectionMaskBottom,
                .SelectionFeatherPixels = SelectionFeatherPixels,
                .SelectionMaskSoftBaked = SelectionMaskSoftBaked,
                .GlobalAdjustmentsHidden = GlobalAdjustmentsHidden,
                .BackgroundHidden = BackgroundHidden,
                .BaseLayerLockPosition = BaseLayerLockPosition,
                .BaseLayerLockTransparency = BaseLayerLockTransparency,
                .PixelLayerHidden = PixelLayerHidden
            }
            ' Die Auswahlmaske wandert unveraendert mit: als Raster, wenn eines da ist, sonst als
            ' PNG. Ueber die Eigenschaft kopiert wuerde jede Abschrift einmal packen.
            result.CopySelectionMaskDataFrom(Me)
            ' Die explizite Liste oben hält die strukturellen/deep-copy-Felder lesbar. Pixelwerte werden
            ' zusätzlich zentral kopiert, damit ein neu ergänzter Regler nicht in Undo/FPX/Layern fehlt.
            result.CopyPixelAdjustmentsFrom(Me)
            result.GeometryOperations = If(GeometryOperations, New List(Of GeometryOperation)()).
                Where(Function(operation) operation IsNot Nothing).Select(Function(operation) operation.Clone()).ToList()
            ' Ob das Rezept etwas ueber das Kameraprofil sagt, geht mit (das Setzen oben zaehlte als Aussage).
            result._cameraProfileKnown = _cameraProfileKnown
            Return result
        End Function
    End Class

End Namespace
