Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Text.Json
Imports System.Text.Json.Serialization
Imports System.Text.Json.Nodes

Namespace Services

    ''' <summary>
    ''' Das native FerrumPix-Projektformat <c>.fpx</c>: ein ZIP-Bündel, das die Bearbeitung
    ''' festhält, damit man sie später weiterbearbeiten kann. Regler und Objekt-Ebenen bleiben
    ''' voll editierbar; Retusche/Pinselstriche/gerasterte Ebenen sind seit dem
    ''' ARBEITSBILD-Umbau beim Wiederöffnen ENDGÜLTIG eingebacken.
    '''
    ''' Aufbau des Bündels:
    '''   recipe.json    - Regler-Anpassungen + Objekt-Ebenenstapel (ImageAdjustments; Spot-/
    '''                    Strichlisten alter Dateien werden ignoriert - keine Alt-Kompatibilität).
    '''   base.&lt;ext&gt;      - eine Kopie des Originalbilds (Referenz, „Vorher"-Ansicht).
    '''   assets/aN.&lt;ext&gt;  - binäre Ebeneninhalte (eingefügte Bilder, ausgeschnittene Auswahl-Ebenen).
    '''   composite.png  - das fertig gerenderte Ergebnis, damit Galerie/Betrachter/Vollbild ein Bild
    '''                    anzeigen können, ohne das Rezept neu berechnen zu müssen.
    '''   retouch.png    - optional: das ARBEITSBILD in VOLLER Auflösung (Original + eingebackene
    '''                    Retusche/Striche/gerasterte Ebenen). Ist es vorhanden und maßgleich zur
    '''                    Basis, ist ES der Pipeline-Eingang beim Laden (StageFitsBase); eines,
    '''                    das nicht passt, wird gemeldet und beim Speichern erhalten.
    '''   kept/N.png     - optional: Arbeitsbilder, die nicht zur Basis passten und beim Speichern
    '''                    einem neuen Platz gemacht haben. Gelesen werden sie nur zum Weitertragen.
    '''
    ''' Weil die Pipeline deterministisch ist (siehe Golden-Hash-Prüfung der Diagnose), ergibt das
    ''' wieder angewandte Rezept exakt dasselbe Bild.
    ''' </summary>
    Public Class FpxService

        ''' Feature-Schalter: mit 0.9.4 aktiviert. Während des Rendering-Umbaus war das
        ''' Format ausgeknipst; die Diagnose-Round-Trips (Rezept, Composite, Assets) laufen nur bei
        ''' Enabled=True mit - nach dem Aktivieren also immer.
        Public Shared ReadOnly Enabled As Boolean = True
        Public Const Extension As String = ".fpx"
        Private Const FormatVersion As Integer = 1
        Private Const RecipeEntry As String = "recipe.json"
        Private Const CompositeEntry As String = "composite.png"
        Private Const RetouchEntry As String = "retouch.png"
        Private Const KeptStagesDir As String = "kept/"
        Private Const BasePrefix As String = "base"
        Private Const AssetsDir As String = "assets/"

        Public Shared Function IsFpx(filePath As String) As Boolean
            Return Enabled AndAlso Not String.IsNullOrEmpty(filePath) AndAlso
                   String.Equals(Path.GetExtension(filePath), Extension, StringComparison.OrdinalIgnoreCase)
        End Function

        ' ── Serialisierung ──────────────────────────────────────────────────────

        ''' <summary>Umschlag der Rezeptdatei: Metadaten + die Bearbeitung selbst.</summary>
        Public Class FpxRecipe
            Public Property FormatVersion As Integer
            Public Property BaseFileName As String = ""
            Public Property BaseSha256 As String = ""
            Public Property Adjustments As ImageAdjustments
        End Class

        Private Shared ReadOnly JsonOptions As JsonSerializerOptions = BuildJsonOptions()

        Private Shared Function BuildJsonOptions() As JsonSerializerOptions
            ' VB.NET kann keine eigenen JsonConverter schreiben (Utf8JsonReader ist ein ref struct, den VB
            ' nicht unterstützt). Deshalb konstruktorbasiert serialisieren: StrokePoint/BrushStroke tragen ein
            ' <JsonConstructor>-Attribut, und IncludeFields deckt StrokePoints Nur-Lese-Felder X/Y ab. Berechnete
            ' Nur-Lese-Eigenschaften (LayerLabel, IconSource, EditableName, HasCloneSource) werden zwar mit
            ' geschrieben, beim Laden aber ignoriert (kein Setter) - unkritisch.
            Return New JsonSerializerOptions With {
                .WriteIndented = True,
                .IncludeFields = True,
                .PropertyNameCaseInsensitive = True,
                .DefaultIgnoreCondition = JsonIgnoreCondition.Never
            }
        End Function

        ''' <summary>Eine einzelne Maske des Editors samt Bestandteilen als JSON, mit denselben Regeln
        ''' wie im Rezept (Raster als PNG). Fuer den Arbeitsstand der Arbeitsflaeche in ihrem Ergebnis.</summary>
        Friend Shared Function SerializeMask(mask As ImageMask) As String
            If mask Is Nothing Then Return ""
            Return JsonSerializer.Serialize(mask, JsonOptions)
        End Function

        ''' <summary>Gegenstueck zu <see cref="SerializeMask"/>; Nothing bei leerem Text. Ungueltiges
        ''' JSON wirft eine JsonException, der Aufrufer meldet sie.</summary>
        Friend Shared Function DeserializeMask(json As String) As ImageMask
            If String.IsNullOrWhiteSpace(json) Then Return Nothing
            Return JsonSerializer.Deserialize(Of ImageMask)(json, JsonOptions)
        End Function

        ''' <summary>Rezept-JSON fuer den RAW-Sidecar (RawSidecarService): exakt dieselben
        ''' Serialisierungsregeln wie im .fpx-Buendel, damit beide Formate nie auseinanderdriften.</summary>
        Friend Shared Function SerializeAdjustments(adjustments As ImageAdjustments) As String
            ' Die globalen Regler bleiben absichtlich vollständig serialisiert (die Datei ist
            ' zugleich ein stabiles Rezeptformat). Ein Geometrieschritt benötigt dagegen nur seine
            ' wenigen Eingabefelder. Json.NET kann das pro verschachteltem Typ nicht ohne Converter
            ' ausdrücken; deshalb wird genau dieser Teil nach der normalen Serialisierung verdichtet.
            '
            ' WAS DIE VERDICHTUNG STEHEN LAESST, ausser den Feldern der Art: jedes Feld, das dieser
            ' Stand nicht kennt (die UnknownFields der Schritt-Werte, aus einer neueren Fassung).
            ' Bei einer UNBEKANNTEN Art dazu jedes bekannte Feld, das anders steht als in einem
            ' neuen Rezept: welche Felder sie braucht, weiss dieser Stand nicht, und ihr Schritt
            ' wird beim Lesen vollstaendig abgeschrieben (GeometryOperation.CloneGeometryAdjustmentsForRecipe).
            ' Ohne beides schnitt die Verdichtung genau das weg, was eine neuere Fassung im Schritt
            ' abgelegt hatte. Ohne fremde Felder bleibt die Ausgabe bytegleich.
            Dim root = JsonNode.Parse(JsonSerializer.Serialize(adjustments, JsonOptions))?.AsObject()
            Dim operations = root?("GeometryOperations")?.AsArray()
            If operations IsNot Nothing Then
                For index = 0 To operations.Count - 1
                    Dim operation = TryCast(operations(index), JsonObject)
                    Dim source = TryCast(operation?("Adjustments"), JsonObject)
                    If source Is Nothing Then Continue For
                    Dim kind = operation?("Kind")?.GetValue(Of String)()
                    Dim compact As New JsonObject()
                    ' Erst die Felder der Art in ihrer festen Reihenfolge, wie bisher.
                    For Each name In GeometryJsonFields(kind)
                        Dim value As JsonNode = Nothing
                        If source.TryGetPropertyValue(name, value) Then compact(name) = value?.DeepClone()
                    Next
                    ' Dann, was eine neuere Fassung abgelegt hat, in der Reihenfolge der Datei.
                    Dim stepValues = If(adjustments.GeometryOperations IsNot Nothing AndAlso index < adjustments.GeometryOperations.Count,
                                        adjustments.GeometryOperations(index)?.Adjustments, Nothing)
                    Dim unknownKind = Not GeometryOperation.IsKnownGeometryKind(kind)
                    Dim neutral = If(unknownKind, NeutralRecipeJson.Value, Nothing)
                    For Each pair In source
                        If compact.ContainsKey(pair.Key) Then Continue For
                        Dim foreign = stepValues?.UnknownFields IsNot Nothing AndAlso stepValues.UnknownFields.ContainsKey(pair.Key)
                        If Not foreign Then
                            If Not unknownKind Then Continue For
                            Dim neutralValue As JsonNode = Nothing
                            If neutral.TryGetPropertyValue(pair.Key, neutralValue) AndAlso
                               JsonNode.DeepEquals(pair.Value, neutralValue) Then Continue For
                        End If
                        compact(pair.Key) = pair.Value?.DeepClone()
                    Next
                    operation("Adjustments") = compact
                Next
            End If
            Return If(root Is Nothing, "{}", root.ToJsonString(New JsonSerializerOptions With {.WriteIndented = True}))
        End Function

        ''' <summary>Ein neues Rezept als JSON-Baum, zum Vergleich in <see cref="SerializeAdjustments"/>.</summary>
        Private Shared ReadOnly NeutralRecipeJson As New Lazy(Of JsonObject)(
            Function() If(JsonNode.Parse(JsonSerializer.Serialize(New ImageAdjustments(), JsonOptions))?.AsObject(), New JsonObject()))

        Private Shared Function GeometryJsonFields(kind As String) As String()
            Const crop = "CropLeftPercent|CropTopPercent|CropRightPercent|CropBottomPercent"
            Const transform = "RotationDegrees|StraightenDegrees|StraightenExpandCanvas|StraightenAutoCrop|FlipHorizontal|FlipVertical"
            Const perspective = "PerspectiveHorizontal|PerspectiveVertical|PerspectiveAspect|PerspectiveScale|PerspectiveCorner0X|PerspectiveCorner0Y|PerspectiveCorner1X|PerspectiveCorner1Y|PerspectiveCorner2X|PerspectiveCorner2Y|PerspectiveCorner3X|PerspectiveCorner3Y"
            Const warp = "ImageWarp"
            Const resize = "ResizeWidth|ResizeHeight|ResizeScalePercent|ResizeFitInsideBox|ResizeRotateBox|LockResizeAspect|NoResizeUpscale|ResizeInterpolation"
            Const canvas = "CanvasWidth|CanvasHeight|CanvasAnchor|CanvasBackgroundColor"
            Dim names As String
            Select Case If(kind, "").Trim().ToLowerInvariant()
                Case "crop" : names = crop
                Case "transform" : names = transform
                Case "perspective" : names = perspective
                Case "warp" : names = warp
                Case "resize" : names = resize
                Case "canvas" : names = canvas
                Case Else
                    ' Unbekannte Art: lieber alle Geometriefelder mitschreiben als still welche zu
                    ' verlieren. Ein Sammelschritt "legacy" kommt hier nicht mehr vor, die Zeile ist
                    ' nur noch die Vorsicht gegenueber einer Art, die dieser Stand nicht kennt.
                    names = String.Join("|", {crop, transform, perspective, warp, resize, canvas})
            End Select
            Return names.Split("|"c)
        End Function

        Friend Shared Function DeserializeAdjustments(json As String) As ImageAdjustments
            If String.IsNullOrWhiteSpace(json) Then Return Nothing
            If Not HasOnlyFiniteNumbers(json) Then Return Nothing
            Return NormalizeLoadedAdjustments(JsonSerializer.Deserialize(Of ImageAdjustments)(json, JsonOptions))
        End Function

        ''' <summary>Traegt ein Rezept-JSON nur Zahlen, die sich als Rezept wieder schreiben lassen?
        ''' Nein, sobald eine nicht endlich ist oder ueber den Bereich eines Single hinausgeht.
        '''
        ''' WARUM VOR DEM LESEN: der Leser lehnt "NaN" und "Infinity" als Wort ab (die Datei ist dann
        ''' unlesbar), eine zu grosse Zahl wie 1E+400 (oder 1E+39 in einem Single-Feld) nimmt er aber
        ''' still als unendlich an. Schreiben laesst sich so ein Rezept nicht mehr (ArgumentException
        ''' beim Serialisieren), und jeder Weg, der es vergleicht oder zurueckschreibt, warf dann
        ''' mitten im Lesen oder Speichern. Ein solches Rezept gilt deshalb wie das Wort als
        ''' unlesbar. Die Grenze ist die des Single, weil die meisten Regler Single sind und am JSON
        ''' nicht zu sehen ist, welches Feld eine Zahl trifft; kein Wert eines Rezepts kommt in die
        ''' Naehe. Gefragt wird ohne Ausnahme: eine kaputte Datei ist hier der erwartete Fall.
        ''' Ungueltiges JSON wirft wie beim Lesen selbst eine JsonException.</summary>
        Friend Shared Function HasOnlyFiniteNumbers(json As String) As Boolean
            If String.IsNullOrWhiteSpace(json) Then Return True
            Using doc = JsonDocument.Parse(json)
                Dim pending As New Stack(Of JsonElement)()
                pending.Push(doc.RootElement)
                While pending.Count > 0
                    Dim element = pending.Pop()
                    Select Case element.ValueKind
                        Case JsonValueKind.Object
                            For Each member In element.EnumerateObject()
                                pending.Push(member.Value)
                            Next
                        Case JsonValueKind.Array
                            For Each item In element.EnumerateArray()
                                pending.Push(item)
                            Next
                        Case JsonValueKind.Number
                            Dim value As Double
                            If Not element.TryGetDouble(value) OrElse Not Double.IsFinite(value) OrElse
                               Math.Abs(value) > Single.MaxValue Then Return False
                    End Select
                End While
            End Using
            Return True
        End Function


        ''' <summary>Migration alter Rezepte: Früher bedeutete HasActiveSelection zugleich Render-Skopus.
        ''' Heute ist es reiner UI-Zustand und wird nie aus einem Dokument wiederhergestellt.</summary>
        Private Shared Function NormalizeLoadedAdjustments(adj As ImageAdjustments) As ImageAdjustments
            If adj Is Nothing Then Return Nothing

            ' DIE LICHTERRETTUNG IST IMMER AN (ImageAdjustments.RawHighlightRecovery). Ein Rezept aus
            ' der Zeit des Schalters, gespeichert mit aus, wird beim Laden angehoben; die Lichter
            ' einer solchen Bearbeitung kommen danach aus den Rohdaten zurueck.
            adj.RawHighlightRecovery = True

            ' WEISSABGLEICHSMODELL FESTNAGELN, UND ZWAR ZUERST. Eine Datei ohne dieses Feld stammt
            ' aus der Zeit der alten Rechnung. Trägt sie einen Weißabgleichswert, bedeutet der nur
            ' in jener Rechnung das, was der Nutzer beim Speichern gesehen hat - sie bekommt
            ' deshalb ausdrücklich Modell 1 eingetragen und bleibt bitgleich.
            '
            ' WURDE DER WEISSABGLEICH NIE ANGEFASST, gibt es nichts zu bewahren: das Rezept bleibt
            ' „nicht angegeben" und darf das neue Modell bekommen, sobald es geöffnet wird. Sonst
            ' hinge jede jemals bearbeitete Datei für immer am alten Regler, auch wenn an ihrem
            ' Weißabgleich nie etwas stand.
            '
            ' Vor der Auswahl-Migration unten, damit eine übernommene Maskenebene das Modell
            ' mitnimmt.
            PinLoadedWhiteBalanceModel(adj)
            ' DIE MASKENEBENEN EBENSO. Jede trägt Modell, Anker und Regler des Weißabgleichs selbst
            ' (ImageAdjustments.ExtractPixelAdjustments), und die Kette rechnet eine Ebene mit
            ' Modell 2 mit den Zahlen in der heutigen Rechnung, also auf einen anderen Weißpunkt,
            ' als beim Speichern zu sehen war. Umgeschrieben mit dem Anker der Ebene, den auch die
            ' Kette für sie nimmt.
            If adj.MaskedAdjustmentLayers IsNot Nothing Then
                For Each layer In adj.MaskedAdjustmentLayers
                    If layer?.Adjustments IsNot Nothing Then PinLoadedWhiteBalanceModel(layer.Adjustments)
                Next
            End If

            ' Ein Feld ToneModel aus aelteren Dateien wird beim Lesen uebergangen: es gibt nur noch
            ' eine Rechnung der Tonregler, und jedes Rezept laedt mit ihr.

            Dim hadLegacyScope = adj.SelectionScopeEnabled OrElse adj.HasActiveSelection
            If hadLegacyScope AndAlso (adj.MaskedAdjustmentLayers Is Nothing OrElse adj.MaskedAdjustmentLayers.Count = 0) Then
                ' Alte Ein-Auswahl-Rezepte direkt in das neue Modell überführen. Dabei sind exakt die
                ' damals maskierten Pixelwerte lokal; die globale Ebene wird neutral. Scheitert die
                ' Maskendekodierung, bleibt der alte explizite Skopus als verlustfreier Fallback erhalten.
                Dim mask = ImageProcessor.CreateSourceMaskFromSelection(adj, LocalizationService.T("Migrierte Auswahlmaske"))
                If mask IsNot Nothing Then
                    If adj.Masks Is Nothing Then adj.Masks = New List(Of ImageMask)()
                    If adj.MaskedAdjustmentLayers Is Nothing Then adj.MaskedAdjustmentLayers = New List(Of MaskedAdjustmentLayer)()
                    adj.Masks.Add(mask)
                    adj.MaskedAdjustmentLayers.Add(New MaskedAdjustmentLayer With {
                        .Name = GeneratedLayerNames.MigratedMaskLayer,
                        .MaskId = mask.Id,
                        .Adjustments = adj.ExtractPixelAdjustments()
                    })
                    adj.CopyPixelAdjustmentsFrom(New ImageAdjustments())
                    adj.SelectionScopeEnabled = False
                Else
                    adj.SelectionScopeEnabled = True
                End If
            End If
            StripTransientSelectionState(adj)
            DropRecipeGeometryFields(adj)
            NormalizeColorNames(adj)
            ' Abgeloeste Fassungen, die es als Rechnung nicht mehr gibt, auf die aktuelle. Vor dem
            ' Angleichen der Ebenen, das die Fassung des Bildes weitergibt.
            adj.LiftSupersededVersions()
            ' Die Maskenebenen tragen danach die Fassungen des Bildes, mit denen sie ohnehin rechnen
            ' (ImageAdjustments.AdoptImageRecipeVersions). Nach der Auswahl-Migration oben, damit
            ' eine uebernommene Ebene mitkommt.
            adj.LetLayersFollowRecipeVersions()
            Return adj
        End Function

        ''' <summary>Das Weißabgleichsmodell eines geladenen Rezepts oder einer Maskenebene: ohne
        ''' Modell, aber mit Weißabgleich, Modell 1 (die alte Rechnung, bitgleich); Modell 2 auf
        ''' denselben Weißpunkt in Zahlen des heutigen Modells (ImageProcessor.UpgradeWhiteBalanceModel),
        ''' weil Modell 2 Kelvin und Tönung noch nicht nach der DNG-Spezifikation rechnete. Modell 3,
        ''' das hinter der Tonkurve abglich, hebt danach ImageAdjustments.LiftSupersededVersions.</summary>
        Private Shared Sub PinLoadedWhiteBalanceModel(adj As ImageAdjustments)
            If adj.WhiteBalanceModel <= 0 AndAlso (adj.Temperature <> 0.0F OrElse adj.Tint <> 0.0F) Then
                adj.WhiteBalanceModel = 1
            End If
            ImageProcessor.UpgradeWhiteBalanceModel(adj)
        End Sub

        ''' <summary>Farbnamen alter Rezepte werden beim Laden zu #AARRGGBB.
        '''
        ''' Fruehere Fassungen schrieben die Farbe eines Farbwaehlers ueber Color.ToString(), und das
        ''' liefert fuer jede Farbe, die genau einer benannten entspricht, den Namen ("Red"). Die
        ''' Oberflaeche liest Namen, mehrere Stellen dahinter nur die Hexform (SKColor.TryParse im
        ''' Editor, die Verlaufsstopps): dieselbe Datei zeigte im Waehler Rot und rechnete mit der
        ''' Ersatzfarbe. ImageProcessor.ParseColor versteht Namen inzwischen auch selbst; hier
        ''' bekommen alle uebrigen Leser dieselbe Form. Angefasst werden nur Felder, in denen
        ''' tatsaechlich ein Name steht.</summary>
        Private Shared Sub NormalizeColorNames(adj As ImageAdjustments)
            If adj Is Nothing Then Return
            adj.CanvasBackgroundColor = ImageProcessor.NormalizeColorName(adj.CanvasBackgroundColor)
            adj.GradientMapShadowColor = ImageProcessor.NormalizeColorName(adj.GradientMapShadowColor)
            adj.GradientMapHighlightColor = ImageProcessor.NormalizeColorName(adj.GradientMapHighlightColor)
            If adj.Annotations IsNot Nothing Then
                For Each annotation In adj.Annotations
                    If annotation Is Nothing Then Continue For
                    annotation.FillColor = ImageProcessor.NormalizeColorName(annotation.FillColor)
                    annotation.FillColor2 = ImageProcessor.NormalizeColorName(annotation.FillColor2)
                    annotation.StrokeColor = ImageProcessor.NormalizeColorName(annotation.StrokeColor)
                    annotation.EraserFillColor = ImageProcessor.NormalizeColorName(annotation.EraserFillColor)
                    annotation.ShadowColor = ImageProcessor.NormalizeColorName(annotation.ShadowColor)
                    annotation.GlowColor = ImageProcessor.NormalizeColorName(annotation.GlowColor)
                    NormalizeColorNames(annotation.Adjustments)
                Next
            End If
            If adj.RasterPaintStrokes IsNot Nothing Then
                For Each paintStroke In adj.RasterPaintStrokes
                    If paintStroke Is Nothing Then Continue For
                    paintStroke.StrokeColor = ImageProcessor.NormalizeColorName(paintStroke.StrokeColor)
                    paintStroke.EraserFillColor = ImageProcessor.NormalizeColorName(paintStroke.EraserFillColor)
                    paintStroke.ShadowColor = ImageProcessor.NormalizeColorName(paintStroke.ShadowColor)
                    paintStroke.GlowColor = ImageProcessor.NormalizeColorName(paintStroke.GlowColor)
                Next
            End If
            If adj.MaskedAdjustmentLayers IsNot Nothing Then
                For Each layer In adj.MaskedAdjustmentLayers
                    If layer Is Nothing Then Continue For
                    layer.FillColor = ImageProcessor.NormalizeColorName(layer.FillColor)
                    layer.FillColor2 = ImageProcessor.NormalizeColorName(layer.FillColor2)
                    layer.StrokeColor = ImageProcessor.NormalizeColorName(layer.StrokeColor)
                    layer.ShadowColor = ImageProcessor.NormalizeColorName(layer.ShadowColor)
                    layer.GlowColor = ImageProcessor.NormalizeColorName(layer.GlowColor)
                    NormalizeColorNames(layer.Adjustments)
                Next
            End If
        End Sub

        ''' <summary>Nach dem Laden lebt die Geometrie AUSSCHLIESSLICH in der Schrittliste.
        '''
        ''' Ein Rezept aus der Zeit vor der geordneten Schrittfolge trug sie stattdessen in oberen
        ''' Feldern. Die wurden bisher beim Oeffnen in einen einzigen Schritt der Art "legacy"
        ''' ueberfuehrt - eine ganze Feldgruppe in einem Klumpen, waehrend jeder andere Schritt genau
        ''' eine Sache traegt. Damit gab es zwei Wege durch dieselbe Kette, und zwei Wege laufen
        ''' frueher oder spaeter auseinander.
        '''
        ''' DIE ALTE GEOMETRIE WIRD DESHALB VERWORFEN (Entscheidung vom 2026-09-03). Regler, Objekte,
        ''' Masken, Retusche und Pinselstriche bleiben vollstaendig erhalten; weg sind Beschnitt,
        ''' Drehung, Ausrichten, Spiegelung, Perspektive, Bildverzerrung, Groesse und Leinwand eines
        ''' Dokuments, das noch keine Schrittliste hat.
        '''
        ''' Die Stelle ist mit Absicht die Deserialisierung: hier kommen BEIDE Sorten Dokument
        ''' vorbei, das Buendel und die Beistelldatei neben einer RAW-Datei (RawSidecarService liest
        ''' ueber dieselbe Funktion). Im Editor allein zu verwerfen hiesse, dass der Stapel dasselbe
        ''' Rezept weiterhin mit seiner alten Geometrie rendert.
        '''
        ''' GERAEUMT WIRD IMMER, nicht nur ohne Schrittliste: so gilt die Regel "Geometrie steht in
        ''' Schritten" ohne Ausnahme, und ein stehengebliebenes Feld kann nicht spaeter still
        ''' mitwirken.</summary>
        Private Shared Sub DropRecipeGeometryFields(adj As ImageAdjustments)
            If adj Is Nothing Then Return
            Dim hatte = adj.CropLeftPercent <> 0 OrElse adj.CropTopPercent <> 0 OrElse
                        adj.CropRightPercent <> 0 OrElse adj.CropBottomPercent <> 0 OrElse
                        adj.RotationDegrees <> 0 OrElse adj.StraightenDegrees <> 0 OrElse
                        adj.StraightenExpandCanvas OrElse adj.StraightenAutoCrop OrElse
                        adj.FlipHorizontal OrElse adj.FlipVertical OrElse
                        adj.PerspectiveHorizontal <> 0 OrElse adj.PerspectiveVertical <> 0 OrElse
                        adj.PerspectiveAspect <> 0 OrElse adj.PerspectiveScale <> 0 OrElse
                        adj.PerspectiveCorner0X <> 0 OrElse adj.PerspectiveCorner0Y <> 0 OrElse
                        adj.PerspectiveCorner1X <> 0 OrElse adj.PerspectiveCorner1Y <> 0 OrElse
                        adj.PerspectiveCorner2X <> 0 OrElse adj.PerspectiveCorner2Y <> 0 OrElse
                        adj.PerspectiveCorner3X <> 0 OrElse adj.PerspectiveCorner3Y <> 0 OrElse
                        (adj.ImageWarp IsNot Nothing AndAlso Not adj.ImageWarp.IsEmpty) OrElse
                        adj.ResizeWidth > 0 OrElse adj.ResizeHeight > 0 OrElse adj.ResizeScalePercent > 0 OrElse
                        adj.CanvasWidth > 0 OrElse adj.CanvasHeight > 0

            adj.CropLeftPercent = 0 : adj.CropTopPercent = 0
            adj.CropRightPercent = 0 : adj.CropBottomPercent = 0
            adj.RotationDegrees = 0 : adj.StraightenDegrees = 0
            ' BEIDE Leinwand-Haken, nicht nur die Erweiterung. Ein stehengebliebenes "zuschneiden"
            ' waere still in die naechste Ausrichtung uebergegangen: der Editor las die oberen
            ' Felder beim Laden in seine Regler, und ohne Transform-Schritt im Rezept ueberschrieb
            ' sie danach niemand mehr. Er nimmt dafuer heute den gemerkten Stand des Nutzers
            ' (EditorViewModel.LoadStraightenCanvasPreference) - umso wichtiger, dass hier nichts
            ' liegen bleibt, das ihn ausstechen koennte.
            adj.StraightenExpandCanvas = False : adj.StraightenAutoCrop = False
            adj.FlipHorizontal = False : adj.FlipVertical = False
            adj.PerspectiveHorizontal = 0 : adj.PerspectiveVertical = 0
            adj.PerspectiveAspect = 0 : adj.PerspectiveScale = 0
            adj.PerspectiveCorner0X = 0 : adj.PerspectiveCorner0Y = 0
            adj.PerspectiveCorner1X = 0 : adj.PerspectiveCorner1Y = 0
            adj.PerspectiveCorner2X = 0 : adj.PerspectiveCorner2Y = 0
            adj.PerspectiveCorner3X = 0 : adj.PerspectiveCorner3Y = 0
            adj.ImageWarp = Nothing
            adj.ResizeWidth = 0 : adj.ResizeHeight = 0 : adj.ResizeScalePercent = 0
            adj.CanvasWidth = 0 : adj.CanvasHeight = 0

            If hatte AndAlso (adj.GeometryOperations Is Nothing OrElse adj.GeometryOperations.Count = 0) Then
                DiagnosticLogService.LogAlways("Fpx.LegacyGeometryDropped",
                                               "Ein Rezept ohne Schrittliste trug Geometrie in den alten Feldern - sie wurde beim Laden verworfen.")
            End If
        End Sub

        ''' <summary>Raeumt den TRANSIENTEN Auswahlzustand aus einem Dokumentrezept: ob gerade eine
        ''' Auswahl lief (<c>HasActiveSelection</c>), welcher ART sie war (<c>ActiveSelectionIsMask</c>)
        ''' und ihre Arbeitskopie (<c>SelectionMaskPngBase64</c> samt Rechteck und Form).
        '''
        ''' Bisher stand hier nur die erste Haelfte, und das reichte nicht: die ART und die
        ''' Arbeitskopie kamen weiter mit. Beim Oeffnen setzte das Wiederherstellen die Art auf
        ''' "Maske" und legte die Arbeitskopie zurueck, und weil JEDE Aenderung der Auswahlmaske bei
        ''' einer Masken-Art das rote Overlay veroeffentlicht, lag es sofort ueber dem Bild. Die
        ''' Ansicht zeigt es allein an der Art und am Vorhandensein des Bildes, nicht an
        ''' HasActiveSelection. Sichtbar wurde es als "rotes Overlay einer Maske, obwohl im
        ''' Ebenenpanel nichts markiert ist und das Auswahlwerkzeug steht" (Nutzerbefund) -
        ''' und weil das Wiederherstellen die Bindung an die Ebene loescht, gehoerte das Rot zu gar
        ''' nichts mehr.
        '''
        ''' Die Arbeitskopie bleibt NUR bei gesetztem <c>SelectionScopeEnabled</c> stehen: dort ist
        ''' sie kein UI-Zustand, sondern der Render-Skopus alter Rezepte, deren Auswahl sich nicht in
        ''' eine Maskenebene ueberfuehren liess. Die weiche Kante bleibt immer erhalten, sie gehoert
        ''' zum Rezept.</summary>
        Private Shared Sub StripTransientSelectionState(adj As ImageAdjustments)
            If adj Is Nothing Then Return
            adj.HasActiveSelection = False
            adj.ActiveSelectionIsMask = False
            If adj.SelectionScopeEnabled Then Return
            adj.SelectionMaskPngBase64 = ""
            adj.SelectionMaskLeft = 0
            adj.SelectionMaskTop = 0
            adj.SelectionMaskRight = 0
            adj.SelectionMaskBottom = 0
            adj.SelectionMaskSoftBaked = False
            adj.SelectionXPercent = 0
            adj.SelectionYPercent = 0
            adj.SelectionWidthPercent = 0
            adj.SelectionHeightPercent = 0
            adj.SelectionShapeMode = "Rectangle"
            adj.SelectionShapePointsX = Nothing
            adj.SelectionShapePointsY = Nothing
        End Sub

        ' ── Speichern ───────────────────────────────────────────────────────────

        ''' <summary>Schreibt die Bearbeitung als <c>.fpx</c>-Bündel. <paramref name="compositePng"/> ist das
        ''' fertig gerenderte Ergebnis (für die Anzeige); es wird als composite.png eingebettet.
        ''' <paramref name="retouchStagePng"/> ist optional die fertig retuschierte Stufe (retouch.png),
        ''' die das Laden vom Neu-Abspielen aller Retusche-Spots befreit.</summary>
        ''' <param name="keptStages">Arbeitsbilder des geladenen Buendels, die nicht zur Basis passen
        ''' (<see cref="FpxLoadResult.KeptStages"/>). Sie werden unveraendert weitergetragen: ohne neues
        ''' Arbeitsbild bleibt das bisherige an seinem Platz, sonst liegt es daneben.</param>
        Public Shared Sub Save(fpxPath As String, adjustments As ImageAdjustments, baseImagePath As String, compositePng As Stream,
                               Optional retouchStagePng As Stream = Nothing,
                               Optional keptStages As IReadOnlyList(Of String) = Nothing)
            If String.IsNullOrWhiteSpace(fpxPath) OrElse adjustments Is Nothing Then Throw New ArgumentException("fpxPath/adjustments")
            If String.IsNullOrWhiteSpace(baseImagePath) OrElse Not File.Exists(baseImagePath) Then Throw New FileNotFoundException("Basisbild fehlt", baseImagePath)

            ' Auf einer Kopie arbeiten: die Objekt-Bildpfade werden auf bündel-relative Namen umgeschrieben,
            ' ohne die im Editor lebende Bearbeitung anzufassen.
            Dim recipeAdj = adjustments.Clone()
            recipeAdj.HdrStillVersion = ImageAdjustments.HdrStillVersionForFile(baseImagePath, recipeAdj.HdrStillVersion)
            ' Persistente lokale Korrekturen liegen in Masks + MaskedAdjustmentLayers. Ob daneben gerade
            ' eine Auswahl lief, welcher Art sie war und wie sie aussah, ist nur UI-Zustand und darf beim
            ' Wiederladen weder die Auswahl reaktivieren noch ein rotes Overlay heraufholen noch globale
            ' Regler nachträglich auf diese Auswahl begrenzen (siehe StripTransientSelectionState).
            StripTransientSelectionState(recipeAdj)
            ' Das Gegenstueck zur .fpxmp: dieses Buendel traegt das Arbeitsbild in voller Aufloesung
            ' mit, Entrauschen und Retusche stecken also in seinen Pixeln. Der Vermerk darueber wird
            ' hier trotzdem NICHT auf wahr gezwungen, sondern uebernommen wie er kommt: wer eine
            ' .fpx speichert, ohne einen offenen Vorgang angewandt zu haben, hat ihn auch nicht in
            ' den Pixeln - dann bleibt er offen und wird beim naechsten Oeffnen wieder angeboten.
            ' Ein festes Wahr waere an dieser Stelle eine Behauptung ueber fremde Pixel.
            Dim assetMap As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            If recipeAdj.Annotations IsNot Nothing Then
                For Each ann In recipeAdj.Annotations
                    If ann Is Nothing OrElse String.IsNullOrWhiteSpace(ann.ImagePath) Then Continue For
                    ' Nur echte Dateien einbetten (avares://-Symbole bleiben als Referenz erhalten).
                    If Not File.Exists(ann.ImagePath) Then Continue For
                    ' Anzeigenamen retten, BEVOR ImagePath auf assets/aN.ext umgeschrieben wird: die
                    ' Ebenen-Beschriftung fällt sonst nach dem Wiederöffnen auf „a0.png" zurück. Nur für
                    ' Arten, deren Beschriftung aus dem Dateinamen kommt - bei ausgeschnittenen
                    ' Auswahl-Ebenen ist der Pfad ein bedeutungsloser Temp-Name.
                    Dim labelFromFileName = ann.Kind IsNot Nothing AndAlso
                        (ann.Kind.Equals("Image", StringComparison.OrdinalIgnoreCase) OrElse ann.Kind.Equals("Svg", StringComparison.OrdinalIgnoreCase))
                    If labelFromFileName AndAlso String.IsNullOrWhiteSpace(ann.SourceFileName) Then
                        ann.SourceFileName = Path.GetFileName(ann.ImagePath)
                    End If
                    Dim assetName As String = Nothing
                    If Not assetMap.TryGetValue(ann.ImagePath, assetName) Then
                        assetName = AssetsDir & "a" & assetMap.Count.ToString() & Path.GetExtension(ann.ImagePath)
                        assetMap(ann.ImagePath) = assetName
                    End If
                    ann.ImagePath = assetName
                Next
            End If

            Dim recipe As New FpxRecipe With {
                .FormatVersion = FormatVersion,
                .BaseFileName = Path.GetFileName(baseImagePath),
                .BaseSha256 = "",
                .Adjustments = recipeAdj
            }

            Dim baseExt = Path.GetExtension(baseImagePath)
            If String.IsNullOrEmpty(baseExt) Then baseExt = ".png"

            ' Durch einen symbolischen Verweis hindurch schreiben und die Zugriffsrechte des alten
            ' Buendels behalten, wie jedes atomare Schreiben (ImageProcessor.WriteFileAtomic).
            ' Eine EIGENE Nachbardatei je Auftrag (ImageProcessor.AtomicSiblingPath): ein fester Name
            ' ("buendel.fpx.tmp") teilten sich zwei gleichzeitige Speicherungen desselben Buendels,
            ' auch ueber zwei Verweise darauf, und die eine loeschte oder ueberschriebe die halbe
            ' Datei der anderen. ZipArchiveMode.Create legt sie neu an und ersetzt nie eine vorhandene.
            Dim finalPath = ImageProcessor.ResolveWriteTarget(fpxPath)
            Dim tempPath = ImageProcessor.AtomicSiblingPath(finalPath)
            Dim created = False
            Try
                WriteBundle(tempPath, baseImagePath, baseExt, assetMap, compositePng, retouchStagePng, keptStages, recipe, created)
                ImageProcessor.CarryOverFileMode(finalPath, tempPath)
                File.Move(tempPath, finalPath, overwrite:=True)
            Catch
                Try
                    ' Nur die selbst angelegte Nachbardatei: unter demselben Zufallsnamen koennte
                    ' sonst die halbe Datei eines anderen Auftrags liegen.
                    If created AndAlso File.Exists(tempPath) Then File.Delete(tempPath)
                Catch cleanupEx As Exception
                    DiagnosticLogService.LogException("Fpx.Save.Cleanup", cleanupEx)
                End Try
                Throw
            End Try
        End Sub

        ''' <summary>Schreibt das Buendel in eine neue Datei; sie darf noch nicht bestehen.</summary>
        Private Shared Sub WriteBundle(tempPath As String, baseImagePath As String, baseExt As String,
                                       assetMap As Dictionary(Of String, String), compositePng As Stream,
                                       retouchStagePng As Stream, keptStages As IReadOnlyList(Of String), recipe As FpxRecipe,
                                       ByRef created As Boolean)
            ' ZipArchiveMode.Create oeffnet mit CreateNew: liegt unter dem Zufallsnamen schon eine
            ' Datei (die eines anderen Auftrags), wirft schon das Oeffnen, und created bleibt False.
            Using zip = ZipFile.Open(tempPath, ZipArchiveMode.Create)
                created = True
                ' Bilddaten (Basisbild, Objekt-Assets, Komposit) UNKOMPRIMIERT ablegen: es sind bereits
                ' komprimierte Formate (PNG/JPEG …); ein zusätzlicher ZIP-Deflate kostet beim Speichern und
                ' vor allem beim Extrahieren im Viewer CPU, ohne nennenswert zu schrumpfen. Größe ist zweitrangig,
                ' Anzeigetempo wichtiger -> "Store" macht das Extrahieren des Komposits fast zum reinen Kopieren.
                zip.CreateEntryFromFile(baseImagePath, BasePrefix & baseExt, CompressionLevel.NoCompression)
                For Each kv In assetMap
                    zip.CreateEntryFromFile(kv.Key, kv.Value, CompressionLevel.NoCompression)
                Next
                If compositePng IsNot Nothing Then
                    Dim entry = zip.CreateEntry(CompositeEntry, CompressionLevel.NoCompression)
                    Using es = entry.Open()
                        If compositePng.CanSeek Then compositePng.Position = 0
                        compositePng.CopyTo(es)
                    End Using
                End If
                If retouchStagePng IsNot Nothing Then
                    Dim entry = zip.CreateEntry(RetouchEntry, CompressionLevel.NoCompression)
                    Using es = entry.Open()
                        If retouchStagePng.CanSeek Then retouchStagePng.Position = 0
                        retouchStagePng.CopyTo(es)
                    End Using
                End If
                ' Fehlt hier eine Datei, wirft es, und das alte Buendel bleibt stehen.
                Dim stageWritten = retouchStagePng IsNot Nothing
                Dim keptCount = 0
                For Each kept In If(keptStages, Array.Empty(Of String)())
                    If Not stageWritten AndAlso String.Equals(Path.GetFileName(kept), RetouchEntry, StringComparison.OrdinalIgnoreCase) Then
                        zip.CreateEntryFromFile(kept, RetouchEntry, CompressionLevel.NoCompression)
                        stageWritten = True
                    Else
                        zip.CreateEntryFromFile(kept, KeptStagesDir & keptCount.ToString(Globalization.CultureInfo.InvariantCulture) & ".png", CompressionLevel.NoCompression)
                        keptCount += 1
                    End If
                Next
                ' Das Rezept ist Text und komprimiert gut -> weiter komprimieren.
                Dim recipeZip = zip.CreateEntry(RecipeEntry, CompressionLevel.Optimal)
                Using es = recipeZip.Open()
                    JsonSerializer.Serialize(es, recipe, JsonOptions)
                End Using
            End Using
        End Sub

        ' ── Laden ───────────────────────────────────────────────────────────────

        Public Class FpxLoadResult
            Public Property BaseImagePath As String = ""
            Public Property Adjustments As ImageAdjustments
            Public Property TempDir As String = ""
            ''' <summary>Entpackte retouch.png (fertig retuschierte Stufe) oder "" bei älteren
            ''' Bündeln ohne den Eintrag - dann spielt der erste Render die Spots neu ab. Leer auch,
            ''' wenn die Stufe nicht zur Basis passt; sie steht dann in <see cref="KeptStages"/>.</summary>
            Public Property RetouchStagePath As String = ""
            ''' <summary>Entpackte Arbeitsbilder, die nicht gezeigt werden koennen. Wer das Buendel
            ''' wieder schreibt, gibt sie an <see cref="Save"/> weiter.</summary>
            Public Property KeptStages As New List(Of String)()
        End Class

        Private Shared _unfittingStageListener As Action(Of String)

        ''' <summary>Meldet das Fenster an, das ein nicht passendes Arbeitsbild meldet; ein spaeteres
        ''' ersetzt ein frueheres. Gerufen mit dem Pfad des Projekts, auf jedem Faden.</summary>
        Friend Shared Sub SetUnfittingStageListener(listener As Action(Of String))
            Threading.Volatile.Write(_unfittingStageListener, listener)
        End Sub

        ''' <summary>Ein Arbeitsbild mit eingerechneten Bearbeitungen wird nicht gezeigt: ins Protokoll
        ''' und an das Fenster. Fuer jeden Leser derselbe Weg, denn still darf das nie geschehen.</summary>
        Friend Shared Sub ReportUnfittingStage(fpxPath As String)
            DiagnosticLogService.LogAlways("Fpx.WorkingImage", $"{Path.GetFileName(fpxPath)}: das Arbeitsbild passt nicht zur Basis oder ist nicht lesbar")
            Threading.Volatile.Read(_unfittingStageListener)?.Invoke(fpxPath)
        End Sub

        ''' <summary>Ist die Stufe das voll aufgeloeste Arbeitsbild zu dieser Basis? DIE EINE Frage aller
        ''' Leser (Editor, Export, Druck, Collage, Betrachter), gestellt in <see cref="Load"/>.
        '''
        ''' Verglichen wird mit den Massen der ENTWICKLUNG: bei einer RAW nennt der Dateikopf das ganze
        ''' Sensorbild, die Entwicklung schneidet Sensorrand oder Kameraformat ab. Ebenso passt ein
        ''' Bild in den Massen, die das Rezept als seine Quelle nennt: es ist das Bild, mit dem das
        ''' Rezept gespeichert wurde, auch hochskaliert oder von einer anderen Fassung der Entwicklung.
        ''' Nicht passt nur, was deutlich kleiner als die Entwicklung ist (alte Stufen in Aufloesung
        ''' der Vorschau).</summary>
        Friend Shared Function StageFitsBase(stagePath As String, basePath As String, recipe As ImageAdjustments) As Boolean
            Dim stage = ImageProcessor.GetOrientedImageSize(stagePath)
            If stage.Width <= 0 OrElse stage.Height <= 0 Then Return False
            Dim header = ImageProcessor.GetOrientedImageSize(basePath)
            If header.Width <= 0 OrElse header.Height <= 0 Then Return True
            If stage.Width = header.Width AndAlso stage.Height = header.Height Then Return True
            Dim developed = header
            If RawPreviewService.IsSupportedRaw(basePath) AndAlso RawDecodeService.CanDevelop(basePath) Then
                Dim edge = RawDecodeService.SensorEdgeCropFor(basePath, ImageProcessor.LensChoiceFrom(recipe))
                If edge.HasValue Then
                    developed = (header.Width - edge.Value.Left - edge.Value.Right, header.Height - edge.Value.Top - edge.Value.Bottom)
                End If
            End If
            If stage.Width = developed.Width AndAlso stage.Height = developed.Height Then Return True
            Return recipe IsNot Nothing AndAlso stage.Width = recipe.SourceWidthPixels AndAlso stage.Height = recipe.SourceHeightPixels AndAlso
                   CLng(stage.Width) * stage.Height * 10 >= CLng(developed.Width) * developed.Height * 9
        End Function

        ''' <summary>Der Ordner, unter dem <see cref="Load"/> je Bündel einen eigenen Ordner anlegt.
        ''' Was dort liegt, stammt aus einem Bündel selbst (Basis, Objekt-Assets); RecipeReferences
        ''' laesst es deshalb beim Rechnen fuer die Seite im Browser zu.</summary>
        Friend Shared ReadOnly ExtractionRoot As String = Path.Combine(Path.GetTempPath(), "FerrumPix", "fpx")

        ''' <summary>Liegt das Objektbild im Bündel selbst ("assets/aN.ext")? Dann ist es kein
        ''' Verweis auf eine fremde Datei.</summary>
        Friend Shared Function IsBundleAsset(imagePath As String) As Boolean
            Return Not String.IsNullOrEmpty(imagePath) AndAlso imagePath.StartsWith(AssetsDir, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der Umschlag recipe.json eines Bündels; Nothing, wenn eine Zahl darin nicht
        ''' endlich ist (<see cref="HasOnlyFiniteNumbers"/>), wie bei jedem anderen Rezeptleser.</summary>
        Private Shared Function ReadRecipeJson(stream As Stream) As FpxRecipe
            Dim json As String
            Using reader As New StreamReader(stream)
                json = reader.ReadToEnd()
            End Using
            If Not HasOnlyFiniteNumbers(json) Then Return Nothing
            Return JsonSerializer.Deserialize(Of FpxRecipe)(json, JsonOptions)
        End Function

        ''' <summary>Nur das Rezept eines Bündels, ohne etwas zu entpacken. Nothing, wenn es sich
        ''' nicht lesen laesst. Fuer Fragen an das Rezept (RecipeReferences), nicht zum Rechnen.</summary>
        Friend Shared Function ReadRecipeOnly(fpxPath As String) As ImageAdjustments
            Try
                Using zip = ZipFile.OpenRead(fpxPath)
                    Dim recipeZip = zip.GetEntry(RecipeEntry)
                    If recipeZip Is Nothing Then Return Nothing
                    Using es = recipeZip.Open()
                        Return ReadRecipeJson(es)?.Adjustments
                    End Using
                End Using
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return Nothing
            End Try
        End Function

        ''' <summary>Traegt das Projekt etwas, das erst in die Bildpunkte gerechnet werden muss: ein Entrauschen
        ''' mit Modell oder vermerkte Vorgaenge? Nicht mit eingebackenem Arbeitsbild, darin steckt es schon.
        ''' Entpackt wird nichts. Fuer die Frage vor Druck, Collage und Stapel.</summary>
        Friend Shared Function HasPendingPixelEdits(fpxPath As String) As Boolean
            Try
                Dim adj As ImageAdjustments = Nothing
                Dim rawBase = False
                Using zip = ZipFile.OpenRead(fpxPath)
                    If zip.GetEntry(RetouchEntry) IsNot Nothing Then Return False
                    rawBase = zip.Entries.Any(Function(e) e.FullName.StartsWith(BasePrefix & ".", StringComparison.OrdinalIgnoreCase) AndAlso
                                                          RawPreviewService.IsSupportedRaw(e.FullName))
                    Dim recipeZip = zip.GetEntry(RecipeEntry)
                    If recipeZip Is Nothing Then Return False
                    Using es = recipeZip.Open()
                        adj = ReadRecipeJson(es)?.Adjustments
                    End Using
                End Using
                If adj Is Nothing Then Return False
                If Not adj.BakedOperationsApplied Then adj.MarkBakedOperationsOpen()
                If ImageProcessor.HasPendingBakedOperations(adj) Then Return True
                Return rawBase AndAlso adj.RawModelDenoise AndAlso DenoiseModelService.AvailableFor(adj.ModelDenoiseMethod())
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return False
            End Try
        End Function

        ''' <summary>Entpackt Basisbild und Objekt-Assets in einen Temp-Ordner und liest das Rezept. Die
        ''' Objekt-Bildpfade werden auf die entpackten Temp-Dateien zurückgeschrieben, sodass der Editor die
        ''' Bearbeitung wie eine normale Bild-Bearbeitung fortsetzen kann.</summary>
        Public Shared Function Load(fpxPath As String) As FpxLoadResult
            If Not File.Exists(fpxPath) Then Return Nothing
            Dim tempDir = Path.Combine(ExtractionRoot, Guid.NewGuid().ToString("N"))
            Directory.CreateDirectory(tempDir)
            Dim success = False

            Try
                Using zip = ZipFile.OpenRead(fpxPath)
                    Dim baseEntry = zip.Entries.FirstOrDefault(Function(e) e.FullName.StartsWith(BasePrefix & ".", StringComparison.OrdinalIgnoreCase))
                    If baseEntry Is Nothing Then Return Nothing
                    Dim basePath = SafeExtractPath(tempDir, baseEntry.Name)
                    If String.IsNullOrEmpty(basePath) Then Return Nothing
                    baseEntry.ExtractToFile(basePath, True)

                    For Each e In zip.Entries.Where(Function(x) x.FullName.StartsWith(AssetsDir, StringComparison.OrdinalIgnoreCase) AndAlso Not String.IsNullOrEmpty(x.Name))
                        Dim assetPath = SafeExtractPath(tempDir, e.FullName)
                        If String.IsNullOrEmpty(assetPath) Then Return Nothing
                        Directory.CreateDirectory(Path.GetDirectoryName(assetPath))
                        e.ExtractToFile(assetPath, True)
                    Next

                    ' Retusche-Stufe (optional, erst in neueren Bündeln) mit entpacken.
                    Dim retouchPath = ""
                    Dim retouchZip = zip.GetEntry(RetouchEntry)
                    If retouchZip IsNot Nothing Then
                        retouchPath = If(SafeExtractPath(tempDir, RetouchEntry), "")
                        If Not String.IsNullOrEmpty(retouchPath) Then retouchZip.ExtractToFile(retouchPath, True)
                    End If

                    Dim keptStages As New List(Of String)()
                    For Each e In zip.Entries.Where(Function(x) x.FullName.StartsWith(KeptStagesDir, StringComparison.OrdinalIgnoreCase) AndAlso Not String.IsNullOrEmpty(x.Name))
                        Dim keptPath = SafeExtractPath(tempDir, e.FullName)
                        If String.IsNullOrEmpty(keptPath) Then Return Nothing
                        Directory.CreateDirectory(Path.GetDirectoryName(keptPath))
                        e.ExtractToFile(keptPath, True)
                        keptStages.Add(keptPath)
                    Next

                    Dim recipeZip = zip.GetEntry(RecipeEntry)
                    If recipeZip Is Nothing Then Return Nothing
                    Dim recipe As FpxRecipe
                    Using es = recipeZip.Open()
                        recipe = ReadRecipeJson(es)
                    End Using
                    If recipe?.Adjustments Is Nothing Then Return Nothing
                    recipe.Adjustments = NormalizeLoadedAdjustments(recipe.Adjustments)
                    ' Ohne Arbeitsbild im Buendel steckt auch ein einzeln vermerkter Vorgang in keinem Bild.
                    If retouchPath.Length = 0 AndAlso Not recipe.Adjustments.BakedOperationsApplied Then recipe.Adjustments.MarkBakedOperationsOpen()
                    ' Ein Entrauschen aus der Zeit der 8-Bit-Modelle geht bei einer RAW als Basis in die
                    ' RAW-Stufe, sofern es nicht schon im Arbeitsbild des Buendels steckt.
                    DenoiseModelService.MigrateLegacyRecipe(recipe.Adjustments, basePath)
                    ' Ein Projekt ist immer eine Bearbeitung: entstand es am ganzen Sensor einer ORF mit
                    ' anderem Seitenverhaeltnis, behaelt es diesen Rahmen, wie eine Begleitdatei.
                    RawSidecarService.KeepFullFrameOfEarlierRecipe(basePath, recipe.Adjustments)
                    RawSidecarService.LiftChdkDevelopment(basePath, recipe.Adjustments)
                    ' Ein Projekt ohne die Angabe an einem PQ- oder HLG-Bild ist von vorher und behaelt sein
                    ' Aussehen (ImageAdjustments.HdrStillVersion).
                    If recipe.Adjustments.HdrStillVersion = 0 AndAlso HdrStillToneMapping.IsHdrStill(basePath) Then
                        recipe.Adjustments.HdrStillVersion = ImageAdjustments.SupersededHdrStillVersion
                    End If

                    ' Objekt-Bildpfade von bündel-relativ auf die entpackten Temp-Dateien umschreiben.
                    If recipe.Adjustments.Annotations IsNot Nothing Then
                        For Each ann In recipe.Adjustments.Annotations
                            If ann Is Nothing OrElse String.IsNullOrWhiteSpace(ann.ImagePath) Then Continue For
                            If ann.ImagePath.StartsWith(AssetsDir, StringComparison.OrdinalIgnoreCase) Then
                                ann.ImagePath = SafeExtractPath(tempDir, ann.ImagePath)
                                If String.IsNullOrEmpty(ann.ImagePath) Then Return Nothing
                            End If
                        Next
                    End If

                    ' Nach allem, was die Wahl des Zuschnitts im Rezept noch aendert.
                    If retouchPath.Length > 0 AndAlso Not StageFitsBase(retouchPath, basePath, recipe.Adjustments) Then
                        keptStages.Insert(0, retouchPath)
                        retouchPath = ""
                        If Not recipe.Adjustments.BakedOperationsApplied Then recipe.Adjustments.MarkBakedOperationsOpen()
                        ReportUnfittingStage(fpxPath)
                    End If

                    success = True
                    Return New FpxLoadResult With {.BaseImagePath = basePath, .Adjustments = recipe.Adjustments, .TempDir = tempDir,
                                                   .RetouchStagePath = retouchPath, .KeptStages = keptStages}
                End Using
            Catch
                Return Nothing
            Finally
                ' Bei erfolgreichem Laden übernimmt der Editor den Temp-Ordner. Bei jedem Fehler wird er
                ' sofort entfernt, sonst bleiben halbe FPX-Extraktionen liegen.
                If Not success Then
                    Try : Directory.Delete(tempDir, True) : Catch : End Try
                End If
            End Try
        End Function

        Private Shared Function SafeExtractPath(tempDir As String, entryName As String) As String
            If String.IsNullOrWhiteSpace(entryName) Then Return Nothing
            Dim normalized = entryName.Replace("/"c, Path.DirectorySeparatorChar)
            Dim target = Path.GetFullPath(Path.Combine(tempDir, normalized))
            Dim root = Path.GetFullPath(tempDir)
            If Not root.EndsWith(Path.DirectorySeparatorChar) Then root &= Path.DirectorySeparatorChar
            If Not target.StartsWith(root, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Return target
        End Function

        ''' <summary>Liefert das eingebettete Komposit als dekodierbaren PNG-Stream (Position 0) - wie
        ''' RawPreviewService/SvgPreviewService, sodass Thumbnail- und Betrachterpfade es wie ein normales
        ''' Bild weiterverarbeiten. Nothing bei Fehler oder fehlendem Komposit.</summary>
        Public Shared Function ExtractComposite(fpxPath As String) As MemoryStream
            Try
                Using zip = ZipFile.OpenRead(fpxPath)
                    Dim entry = zip.GetEntry(CompositeEntry)
                    If entry Is Nothing Then Return Nothing
                    Dim ms As New MemoryStream()
                    Using es = entry.Open()
                        es.CopyTo(ms)
                    End Using
                    ms.Position = 0
                    Return ms
                End Using
            Catch
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
