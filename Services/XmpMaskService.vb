Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Xml.Linq

Namespace Services

    ''' <summary>Die lokalen Korrekturen (Masken) aus fremden Entwicklungseinstellungen: gelesen fuer
    ''' Presets (XmpPresetService.ParseLocalCorrections) und fuer die eigenen Einstellungen eines
    ''' Fotos, aus der XMP-Beistelldatei wie aus dem Katalog (<see cref="AddToRecipe"/>).
    '''
    ''' <para>DIE LAGE. Bruchteile im UNGEDREHTEN Sensorrahmen des ganzen, unbeschnittenen Bildes,
    ''' gemessen am Referenzprogramm. Fuer ein Foto wird deshalb im Sensorrahmen gerastert und mit der
    ''' Drehung des Decodes (LibRaws flip) ins ausgegebene Bild gelegt, dieselbe Quelle wie in
    ''' XmpRetouchService. Ein PRESET gehoert keinem Sensorrahmen und wird im gedrehten Bild
    ''' gerastert (flip 0), wie bisher.</para>
    '''
    ''' <para>GANZ ODER GAR NICHT. Eine Korrektur mit einem Teil ohne Gegenstueck faellt als Ganzes
    ''' weg und wird gezaehlt: ein Teil davon waere eine andere Auswahl als gemeint.</para>
    '''
    ''' <para>ALLE BEHAELTER ZAEHLEN. Stehen der alte und der neue in einer Datei, wirken im
    ''' Referenzprogramm beide, auch zweimal derselbe Verlauf (gemessen); abgeglichen wird nichts.</para></summary>
    Public NotInheritable Class XmpMaskService

        Private Sub New()
        End Sub

        Private Shared ReadOnly Crs As XNamespace = "http://ns.adobe.com/camera-raw-settings/1.0/"
        Private Shared ReadOnly Rdf As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"

        ''' <summary>Die Listen der lokalen Korrekturen, in XMP und Katalog gleich benannt.</summary>
        Friend Shared ReadOnly Containers As String() = {
            "GradientBasedCorrections", "CircularGradientBasedCorrections", "PaintBasedCorrections", "MaskGroupBasedCorrections"}

        ''' <summary>Das Ergebnis des Lesens: was sich abbilden laesst und wie viele wirksame
        ''' Korrekturen wegfielen.</summary>
        Public NotInheritable Class ParseResult
            Public ReadOnly Corrections As New List(Of XmpPresetService.LocalCorrectionSpec)()
            Public Skipped As Integer
        End Class

        Public Shared Function Parse(xmpText As String) As ParseResult
            Dim result As New ParseResult()
            If String.IsNullOrEmpty(xmpText) Then Return result
            ' Ein Profil kann eigene Masken tragen; die gehoeren ihm und nicht der Bearbeitung.
            If xmpText.Contains("<crs:Look", StringComparison.Ordinal) Then
                xmpText = Regex.Replace(xmpText, "<crs:Look(?:\s[^>]*)?(?<!/)>.*?</crs:Look>", "", RegexOptions.Singleline)
            End If
            For Each container In Containers
                Dim items = XmpRetouchService.ReadBlock(xmpText, container)
                If items Is Nothing Then Continue For
                For Each item In items
                    Dim skipped = False
                    Dim spec = ReadCorrection(XmpRetouchService.Body(item), skipped)
                    If spec IsNot Nothing Then result.Corrections.Add(spec)
                    If skipped Then result.Skipped += 1
                Next
            Next
            Return result
        End Function

        ''' <summary>Regler einer Korrektur, die bei uns kein Gegenstueck haben. Traegt eine Korrektur
        ''' nur solche, faellt sie weg und zaehlt als nicht uebernommen.</summary>
        Private Shared ReadOnly EffectsWithoutCounterpart As String() = {
            "LocalExposure", "LocalContrast", "LocalClarity", "LocalBrightness", "LocalHue", "LocalSharpness",
            "LocalLuminanceNoise", "LocalMoire", "LocalDefringe", "LocalGrain"}

        ''' <summary>Eine Korrektur, oder Nothing. <paramref name="skipped"/> sagt, ob sie wirken
        ''' wuerde und trotzdem wegfaellt; eine ausgeschaltete oder wirkungslose fehlt niemandem.</summary>
        Private Shared Function ReadCorrection(node As XElement, ByRef skipped As Boolean) As XmpPresetService.LocalCorrectionSpec
            Dim own = OwnFields(node)
            If Not XmpPresetService.CorrFlag(own, "CorrectionActive", True) Then Return Nothing
            ' crs:CorrectionAmount ist die Gesamtstaerke (1 = voll, bis 2). Sie multipliziert die
            ' REGLERWERTE vor ihrer Kennlinie, nicht die Maske: Wert 1 bei Staerke 0,5 ist im
            ' Referenzprogramm bildgleich mit Wert 0,5 bei voller. Ueber 2 wirkt sie dort wie 1.
            Dim amount = XmpPresetService.CorrSetting(own, "CorrectionAmount", 1.0)
            If amount <= 0 Then Return Nothing
            If amount > 2 Then amount = 1.0
            Dim adjustments = XmpPresetService.BuildLocalAdjustments(own, amount)
            Dim mapped = XmpPresetService.HasAnyLocalEffect(adjustments)
            If Not mapped AndAlso Not EffectsWithoutCounterpart.Any(Function(name) XmpPresetService.CorrSetting(own, name, 0) <> 0) Then Return Nothing

            Dim parts As List(Of XmpMaskPart) = Nothing
            Dim readable = TryReadParts(node, parts)
            ' Alle Teile ausgeschaltet: die Korrektur deckt nichts.
            If readable AndAlso parts.Count = 0 Then Return Nothing
            If Not readable OrElse Not mapped OrElse RestrictsRange(node) Then
                skipped = True
                Return Nothing
            End If
            Dim spec As New XmpPresetService.LocalCorrectionSpec With {
                .Name = If(Field(node, "CorrectionName"), "").Trim(), .Adjustments = adjustments}
            spec.Parts.AddRange(parts)
            Return spec
        End Function

        ''' <summary>Schraenkt die Bereichsmaske der alten Behaelter (crs:CorrectionRangeMask) die
        ''' Korrektur ein? Gemessen wirkt ohne weitere Daten nur Art 2, die Luminanz, und nur mit
        ''' verkleinertem Bereich; die Farb- und Tiefenmaske brauchen ihre Vorlage, und mit ihr
        ''' waere die Auswahl eine andere als der Verlauf allein.</summary>
        Private Shared Function RestrictsRange(node As XElement) As Boolean
            Dim range = node.Element(Crs + "CorrectionRangeMask")
            If range Is Nothing Then Return False
            Dim fields = OwnFields(XmpRetouchService.Body(range))
            Dim kind = XmpPresetService.CorrAttr(fields, "Type", 0)
            If kind = 0 Then Return False
            Return kind <> 2 OrElse XmpPresetService.CorrAttr(fields, "LumMin", 0) > 0 OrElse XmpPresetService.CorrAttr(fields, "LumMax", 1) < 1
        End Function

        ''' <summary>Die wirksamen Teile der Maske in ihrer Reihenfolge. False, wenn einer davon kein
        ''' Gegenstueck hat.
        '''
        ''' In einer Maskengruppe stehen auch Motiv- und Himmelsmasken (Mask/Image) und
        ''' Bereichsmasken. Ihre Geometrie steht nicht in den Feldern eines Verlaufs: wer sie so
        ''' laese, bekaeme aus den Vorgaben einen Verlauf ueber das GANZE Bild.</summary>
        Private Shared Function TryReadParts(node As XElement, ByRef parts As List(Of XmpMaskPart)) As Boolean
            parts = New List(Of XmpMaskPart)()
            Dim items = ListItems(node.Element(Crs + "CorrectionMasks"))
            If items.Count = 0 Then Return False
            Dim dabs = 0
            For Each item In items
                Dim mask = XmpRetouchService.Body(item)
                Dim fields = OwnFields(mask)
                ' Die Maske selbst kann ausgeschaltet sein, nicht nur die ganze Korrektur.
                If Not XmpPresetService.CorrFlag(fields, "MaskActive", True) Then Continue For
                Dim part As XmpMaskPart = Nothing
                Select Case If(Field(mask, "What"), "")
                    Case "Mask/Gradient"
                        part = ReadLinear(fields)
                    Case "Mask/CircularGradient"
                        part = ReadRadial(fields)
                    Case "Mask/Aggregate"
                        part = ReadBrush(mask, fields)
                    Case "Mask/Paint"
                        ' Ohne Klammer stehen Striche nur in den alten Behaeltern. In der neuen
                        ' Schreibart ist es nur mit voller Dichte gemessen.
                        Dim stroke = ReadStroke(mask, fields)
                        If stroke IsNot Nothing AndAlso (Not HasField(fields, "MaskBlendMode") OrElse stroke.Density = 1.0) Then
                            part = New XmpMaskPart With {.Shape = XmpMaskShape.Brush}
                            ' Die Dichte wirkt hier ueber den Teil, siehe XmpMaskPart.Value.
                            stroke.Density = 1.0
                            part.Strokes.Add(stroke)
                        End If
                End Select
                If part Is Nothing OrElse Not IsPlausible(part) Then Return False
                dabs += part.Strokes.Sum(Function(s) s.Dabs.Count)
                If dabs > MaxDabs Then Return False
                ' 0 nimmt dazu, 1 zieht ab. Geschnitten wird mit dem Abzug der umgekehrten Maske. Wer
                ' MaskBlendMode schreibt, bei dem zaehlt MaskValue nicht mehr.
                part.LegacyStyle = Not HasField(fields, "MaskBlendMode")
                Dim mode = XmpPresetService.CorrAttr(fields, "MaskBlendMode", 0)
                If mode <> 0 AndAlso mode <> 1 Then Return False
                part.Subtracts = mode = 1
                part.Value = If(part.LegacyStyle, Clamp01(XmpPresetService.CorrSetting(fields, "MaskValue", 1.0)), 1.0)
                parts.Add(part)
            Next
            Return True
        End Function

        ''' <summary>Lagen sind Bruchteile des Rahmens und ragen hoechstens um ein paar Breiten hinaus.
        ''' Weit groessere Zahlen liefen beim Rastern ueber (Unendlich minus Unendlich) und braechen
        ''' die ganze Uebernahme ab.</summary>
        Private Const MaxCoordinate As Double = 1000.0

        ''' <summary>Darunter ist ein Tupfer auch im groessten Bild unsichtbar.</summary>
        Private Const MinDabRadius As Double = 0.000001

        Private Shared Function IsPlausible(part As XmpMaskPart) As Boolean
            Dim numbers = {part.ZeroX, part.ZeroY, part.FullX, part.FullY, part.Top, part.Left, part.Bottom, part.Right,
                           part.Angle, part.Feather}
            ' Auch NaN faellt durch: kein Vergleich damit trifft zu.
            Return numbers.All(Function(value) Math.Abs(value) <= MaxCoordinate) AndAlso
                   part.Strokes.All(Function(stroke) stroke.Dabs.All(
                       Function(dab) Math.Abs(dab.X) <= MaxCoordinate AndAlso Math.Abs(dab.Y) <= MaxCoordinate AndAlso
                                     dab.Radius <= MaxCoordinate AndAlso Double.IsFinite(dab.Flow) AndAlso Double.IsFinite(dab.Hardness)))
        End Function

        Private Shared Function ReadLinear(fields As String) As XmpMaskPart
            Return New XmpMaskPart With {
                .Shape = XmpMaskShape.Linear,
                .Inverted = XmpPresetService.CorrFlag(fields, "MaskInverted", False),
                .ZeroX = XmpPresetService.CorrAttr(fields, "ZeroX", 0), .ZeroY = XmpPresetService.CorrAttr(fields, "ZeroY", 0),
                .FullX = XmpPresetService.CorrAttr(fields, "FullX", 1), .FullY = XmpPresetService.CorrAttr(fields, "FullY", 0)}
        End Function

        Private Shared Function ReadRadial(fields As String) As XmpMaskPart
            Dim part As New XmpMaskPart With {
                .Shape = XmpMaskShape.Radial,
                .Top = XmpPresetService.CorrAttr(fields, "Top", 0), .Left = XmpPresetService.CorrAttr(fields, "Left", 0),
                .Bottom = XmpPresetService.CorrAttr(fields, "Bottom", 1), .Right = XmpPresetService.CorrAttr(fields, "Right", 1),
                .Angle = XmpPresetService.CorrAttr(fields, "Angle", 0),
                .Feather = XmpPresetService.CorrAttr(fields, "Feather", 50)}
            ' Ohne Version oder mit Version 1 gilt die halbe weiche Kante.
            If XmpPresetService.CorrAttr(fields, "Version", 1) < 2 Then part.Feather /= 2.0
            ' Ob innen oder aussen, sagt MaskInverted, sobald es dasteht; Flipped gilt nur ohne es.
            part.Inverted = If(HasField(fields, "MaskInverted"),
                               XmpPresetService.CorrFlag(fields, "MaskInverted", False),
                               Not XmpPresetService.CorrFlag(fields, "Flipped", False))
            Return part
        End Function

        ''' <summary>Ein Pinsel: eine Klammer (Mask/Aggregate) um seine Striche. Neuere Fassungen
        ''' lagern die Striche in eine Datei neben dem Foto aus und nennen hier nur ihre Kennung
        ''' (crs:MaskBrushTable); die uebrigen Striche allein waeren eine andere Maske.</summary>
        Private Shared Function ReadBrush(mask As XElement, fields As String) As XmpMaskPart
            If HasField(fields, "MaskBrushTable") Then Return Nothing
            Dim items = ListItems(mask.Element(Crs + "Masks"))
            If items.Count = 0 Then Return Nothing
            Dim part As New XmpMaskPart With {
                .Shape = XmpMaskShape.Brush, .Inverted = XmpPresetService.CorrFlag(fields, "MaskInverted", False)}
            For Each item In items
                Dim paint = XmpRetouchService.Body(item)
                Dim strokeFields = OwnFields(paint)
                ' Ein ausgeschalteter Strich wirkt nicht, wie eine ausgeschaltete Maske (TryReadParts).
                If Not XmpPresetService.CorrFlag(strokeFields, "MaskActive", True) Then Continue For
                If Not String.Equals(Field(paint, "What"), "Mask/Paint", StringComparison.Ordinal) Then Return Nothing
                Dim stroke = ReadStroke(paint, strokeFields)
                If stroke Is Nothing Then Return Nothing
                part.Strokes.Add(stroke)
            Next
            Return If(part.Strokes.Count = 0, Nothing, part)
        End Function

        ''' <summary>Ein Strich: "d x y" (aeltere Kataloge "M x y") setzt einen Tupfer; "r r", "f f" und
        ''' "h h" aendern Radius, Fluss und Haerte fuer die folgenden. Nothing bei allem anderen.</summary>
        Private Shared Function ReadStroke(paint As XElement, fields As String) As XmpMaskStroke
            If Not XmpPresetService.CorrFlag(fields, "MaskActive", True) OrElse XmpPresetService.CorrFlag(fields, "MaskInverted", False) Then Return Nothing
            Dim stroke As New XmpMaskStroke With {.Density = Clamp01(XmpPresetService.CorrSetting(fields, "MaskValue", 1.0))}
            Dim radius = XmpPresetService.CorrAttr(fields, "Radius", 0)
            Dim flow = XmpPresetService.CorrAttr(fields, "Flow", 1)
            Dim hardness = XmpPresetService.CorrAttr(fields, "CenterWeight", 0)
            For Each item In ListItems(paint.Element(Crs + "Dabs"))
                Dim tokens = item.Value.Split({" "c, ChrW(9)}, StringSplitOptions.RemoveEmptyEntries)
                Dim numbers = New Double(1) {}
                If tokens.Length < 2 OrElse tokens.Length > 3 Then Return Nothing
                For i = 1 To tokens.Length - 1
                    If Not XmpRetouchService.Number(tokens(i), numbers(i - 1)) Then Return Nothing
                Next
                Select Case tokens(0)
                    Case "d", "M"
                        If tokens.Length <> 3 Then Return Nothing
                        If radius >= MinDabRadius AndAlso flow > 0 Then
                            stroke.Dabs.Add(New XmpMaskDab With {.X = numbers(0), .Y = numbers(1), .Radius = radius, .Flow = flow, .Hardness = hardness})
                        End If
                    Case "r"
                        radius = numbers(0)
                    Case "f"
                        flow = numbers(0)
                    Case "h"
                        hardness = numbers(0)
                    Case Else
                        Return Nothing
                End Select
                If tokens(0) <> "d" AndAlso tokens(0) <> "M" AndAlso tokens.Length <> 2 Then Return Nothing
            Next
            Return If(stroke.Dabs.Count = 0, Nothing, stroke)
        End Function

        ''' <summary>Hoechstens so viele Tupfer je Korrektur; ein langer Strich hat einige hundert.</summary>
        Private Const MaxDabs As Integer = 65536

        Private Shared Function Clamp01(value As Double) As Double
            Return Math.Max(0.0, Math.Min(1.0, value))
        End Function

        Private Shared Function ListItems(list As XElement) As List(Of XElement)
            Dim seq = If(list?.Element(Rdf + "Seq"), list?.Element(Rdf + "Bag"))
            If seq Is Nothing Then Return New List(Of XElement)()
            Return seq.Elements(Rdf + "li").ToList()
        End Function

        Private Shared Function Field(node As XElement, name As String) As String
            Return XmpRetouchService.Field(node, name)
        End Function

        ''' <summary>Die einfachen Felder eines Knotens, ob als Attribut oder als Element geschrieben,
        ''' in der Attributform, die die Leser von XmpPresetService erwarten. Felder tiefer liegender
        ''' Knoten kommen nicht mit, und die Reihenfolge der Attribute spielt keine Rolle.</summary>
        Private Shared Function OwnFields(node As XElement) As String
            Dim text As New StringBuilder()
            For Each attribute In node.Attributes().Where(Function(a) a.Name.Namespace = Crs)
                text.Append(" crs:").Append(attribute.Name.LocalName).Append("=""").Append(attribute.Value.Replace("""", "'")).Append(""""c)
            Next
            For Each child In node.Elements().Where(Function(e) e.Name.Namespace = Crs AndAlso Not e.HasElements)
                text.Append(" crs:").Append(child.Name.LocalName).Append("=""").Append(child.Value.Trim().Replace("""", "'")).Append(""""c)
            Next
            Return text.ToString()
        End Function

        Private Shared Function HasField(fields As String, name As String) As Boolean
            Return fields.Contains(" crs:" & name & "=""", StringComparison.Ordinal)
        End Function

        ''' <summary>Laengster uebernommener Name einer Korrektur.</summary>
        Private Const MaxNameLength As Integer = 80

        ''' <summary>Legt die Masken aus <paramref name="xmpText"/> als Maskenebenen in ein frisch
        ''' uebernommenes Rezept. Die Bildmasse kommen aus der Datei selbst, ohne Decode; ohne sie
        ''' bleibt das Rezept ohne Masken statt mit falsch liegenden, und alle zaehlen als nicht
        ''' uebernommen. Die Ebenen gehoeren dem Foto (FromPreset falsch): ein spaeter angewandtes
        ''' Preset raeumt sie nicht weg.</summary>
        ''' <returns>Die Zahl der uebernommenen Korrekturen.</returns>
        Public Shared Function AddToRecipe(look As ImageAdjustments, xmpText As String, imagePath As String) As Integer
            If look Is Nothing OrElse String.IsNullOrEmpty(xmpText) Then Return 0
            Dim parsed = Parse(xmpText)
            look.ForeignMasksSkipped = parsed.Skipped
            If parsed.Corrections.Count = 0 AndAlso parsed.Skipped = 0 Then Return 0
            Dim added = 0
            If parsed.Corrections.Count > 0 Then
                Dim frame = XmpRetouchService.FrameOf(imagePath)
                If frame.Width < 2 Then
                    look.ForeignMasksSkipped += parsed.Corrections.Count
                Else
                    If look.SourceWidthPixels < 2 OrElse look.SourceHeightPixels < 2 Then
                        look.SourceWidthPixels = frame.Width
                        look.SourceHeightPixels = frame.Height
                    End If
                    For Each spec In parsed.Corrections
                        Dim name = spec.Name
                        If name.Length = 0 Then name = GeneratedLayerNames.Numbered(GeneratedLayerNames.MaskLayer, look.MaskedAdjustmentLayers.Count + 1)
                        If name.Length > MaxNameLength Then name = name.Substring(0, MaxNameLength)
                        Dim mask = XmpMaskRaster.Build(spec.Parts, look.SourceWidthPixels, look.SourceHeightPixels, frame.Flip, name)
                        ' Deckt im Bild nichts: auch im Referenzprogramm ohne Wirkung.
                        If mask Is Nothing Then Continue For
                        look.Masks.Add(mask)
                        look.MaskedAdjustmentLayers.Add(New MaskedAdjustmentLayer With {
                            .Name = name, .MaskId = mask.Id, .Adjustments = spec.Adjustments, .IsMaskLayer = True})
                        added += 1
                    Next
                End If
            End If
            DiagnosticLogService.LogAlways("XmpMask",
                $"{added} Masken uebernommen, {look.ForeignMasksSkipped} ohne Gegenstueck: {Path.GetFileName(imagePath)}")
            Return added
        End Function

    End Class

    Public Enum XmpMaskShape
        Linear
        Radial
        Brush
    End Enum

    ''' <summary>Ein Pinseltupfer: Lage als Bruchteil des Sensorrahmens, Radius als Bruchteil seiner
    ''' Breite.</summary>
    Public Structure XmpMaskDab
        Public X, Y, Radius, Flow, Hardness As Double
    End Structure

    ''' <summary>Ein Pinselstrich. Seine Tupfer decken zusammen a = 1 - Produkt(1 - Tupfer), und der
    ''' Strich zieht den Pinsel davor um a auf seine Dichte zu: 1 malt, 0 radiert.</summary>
    Public NotInheritable Class XmpMaskStroke
        Public Density As Double = 1.0
        Public ReadOnly Dabs As New List(Of XmpMaskDab)()
    End Class

    ''' <summary>Ein Teil einer fremden Maske, Lage als Bruchteil seines Rahmens.</summary>
    Public NotInheritable Class XmpMaskPart
        Public Shape As XmpMaskShape
        ''' <summary>Umgekehrt. Beim linearen Verlauf tauschen dann Zero und Full die Plaetze, beim
        ''' Kreis wirkt die Maske aussen.</summary>
        Public Inverted As Boolean
        ''' <summary>Zieht ab (crs:MaskBlendMode 1) statt dazuzunehmen.</summary>
        Public Subtracts As Boolean
        ''' <summary>Geschrieben ohne crs:MaskBlendMode: nur dann zaehlt <see cref="Value"/>.</summary>
        Public LegacyStyle As Boolean
        ''' <summary>crs:MaskValue, 0 bis 1. Am ersten Teil ein Faktor; an einem weiteren nimmt 1 ihn
        ''' dazu, und alles darunter daempft auf diesen Anteil, was schon da ist (0 loescht).</summary>
        Public Value As Double = 1.0
        Public ReadOnly Strokes As New List(Of XmpMaskStroke)()
        Public ZeroX, ZeroY, FullX, FullY As Double
        Public Top, Left, Bottom, Right, Angle, Feather As Double
    End Class

    ''' <summary>Rastert fremde Masken in den Pixelraum des Rezepts, alle Teile einer Korrektur in EIN
    ''' Raster. Verrechnet wird wie gemessen: dazu 1 - (1 - a)(1 - b), ab a(1 - b), also weder unser
    ''' Maximum noch unsere Differenz zwischen Maskenbestandteilen; mit denen lagen weiche Raender bis
    ''' 0,2 daneben.</summary>
    Public NotInheritable Class XmpMaskRaster

        Private Sub New()
        End Sub

        ''' <summary>Schreibt die Deckung einer Zeile des Rasters, je Spalte 0 bis 1.</summary>
        Private Delegate Sub RowCoverage(y As Integer, cover As Double())

        ''' <summary>So viele Tupferpunkte darf eine Korrektur kosten. Darueber wird kleiner gerechnet und
        ''' vergroessert: teuer sind nur grosse Tupfer, und die sind weich gegen das grobe Raster.</summary>
        Private Const MaxDabWork As Double = 200000000.0
        Private Const MinRasterEdge As Integer = 256

        ''' <summary>Die Maske im Raum <paramref name="width"/> mal <paramref name="height"/>, oder
        ''' Nothing, wenn sie nichts deckt. <paramref name="flip"/> ist LibRaws Drehung vom
        ''' Sensorrahmen dorthin: Bit 1 spiegelt die Spalten, Bit 2 die Zeilen, Bit 4 tauscht die
        ''' Achsen (dieselbe Lesart wie XmpRetouchService.ToSpots).</summary>
        Public Shared Function Build(parts As IReadOnlyList(Of XmpMaskPart), width As Integer, height As Integer,
                                     flip As Integer, name As String) As ImageMask
            If parts Is Nothing OrElse parts.Count = 0 OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            If flip < 0 OrElse flip > 7 Then flip = 0
            Dim swapped = (flip And 4) <> 0
            Dim frameW = If(swapped, height, width), frameH = If(swapped, width, height)
            Dim scale = RasterScale(parts, frameW, frameH)
            Dim gridW = If(scale < 1.0, Math.Max(1, CInt(Math.Round(frameW * scale))), frameW)
            Dim gridH = If(scale < 1.0, Math.Max(1, CInt(Math.Round(frameH * scale))), frameH)
            Dim rows = parts.Select(Function(p) CoverageOf(p, gridW, gridH)).ToArray()
            If rows.Any(Function(r) r Is Nothing) Then Return Nothing

            Dim grid = If(gridW <> frameW OrElse gridH <> frameH, New Single(gridW * gridH - 1) {}, Nothing)
            Dim full = New Byte(width * height - 1) {}
            Dim store = Sub(y As Integer, cover As Double())
                            Dim v = If((flip And 2) <> 0, frameH - 1 - y, y)
                            For x = 0 To frameW - 1
                                If cover(x) <= 0.0 Then Continue For
                                Dim u = If((flip And 1) <> 0, frameW - 1 - x, x)
                                full(If(swapped, u * width + v, v * width + u)) = CByte(Math.Round(Math.Min(1.0, cover(x)) * 255.0))
                            Next
                        End Sub
            ImageProcessor.ForEachRow(gridW, gridH,
                Sub(y)
                    Dim result = New Double(gridW - 1) {}
                    Dim cover = New Double(gridW - 1) {}
                    For i = 0 To parts.Count - 1
                        rows(i)(y, cover)
                        Combine(result, cover, parts(i), first:=i = 0)
                    Next
                    If grid Is Nothing Then
                        store(y, result)
                    Else
                        For x = 0 To gridW - 1
                            grid(y * gridW + x) = CSng(result(x))
                        Next
                    End If
                End Sub)
            If grid IsNot Nothing Then
                ImageProcessor.ForEachRow(frameW, frameH,
                    Sub(y)
                        Dim cover = New Double(frameW - 1) {}
                        Dim gy = Math.Max(0.0, Math.Min(gridH - 1.0, (y + 0.5) * gridH / frameH - 0.5))
                        Dim top = CInt(Math.Floor(gy)), ty = gy - top
                        Dim upper = top * gridW, lower = Math.Min(gridH - 1, top + 1) * gridW
                        For x = 0 To frameW - 1
                            Dim gx = Math.Max(0.0, Math.Min(gridW - 1.0, (x + 0.5) * gridW / frameW - 0.5))
                            Dim left = CInt(Math.Floor(gx)), tx = gx - left, right = Math.Min(gridW - 1, left + 1)
                            Dim a = grid(upper + left) + tx * (grid(upper + right) - grid(upper + left))
                            Dim b = grid(lower + left) + tx * (grid(lower + right) - grid(lower + left))
                            cover(x) = a + ty * (b - a)
                        Next
                        store(y, cover)
                    End Sub)
            End If
            Return ImageProcessor.EncodeSourceMaskFromAlpha(full, width, height, name)
        End Function

        ''' <summary>Verrechnet einen Teil mit dem Ergebnis der Teile davor. Vor dem ersten ist
        ''' nichts da: zieht er ab, bleibt es dabei.</summary>
        Private Shared Sub Combine(result As Double(), cover As Double(), part As XmpMaskPart, first As Boolean)
            For x = 0 To result.Length - 1
                Dim c = Math.Min(1.0, cover(x))
                If first Then
                    result(x) = If(part.Subtracts, 0.0, c * part.Value)
                ElseIf part.Subtracts OrElse part.Value < 1.0 Then
                    Dim kept = If(part.Subtracts, 0.0, part.Value)
                    result(x) *= 1.0 - (1.0 - kept) * c
                Else
                    result(x) = 1.0 - (1.0 - result(x)) * (1.0 - c)
                End If
            Next
        End Sub

        Private Shared Function RasterScale(parts As IReadOnlyList(Of XmpMaskPart), frameW As Integer, frameH As Integer) As Double
            Dim area = CDbl(frameW) * frameH, work = 0.0
            For Each part In parts
                For Each stroke In part.Strokes
                    For Each dab In stroke.Dabs
                        Dim radius = dab.Radius * frameW
                        work += Math.Min(area, Math.PI * radius * radius)
                    Next
                Next
            Next
            If work <= MaxDabWork Then Return 1.0
            Return Math.Min(1.0, Math.Max(Math.Sqrt(MaxDabWork / work), MinRasterEdge / CDbl(Math.Max(frameW, frameH))))
        End Function

        Private Shared Function CoverageOf(part As XmpMaskPart, gridW As Integer, gridH As Integer) As RowCoverage
            Select Case part.Shape
                Case XmpMaskShape.Linear
                    Return LinearCoverage(part, gridW, gridH)
                Case XmpMaskShape.Radial
                    Return RadialCoverage(part, gridW, gridH)
                Case Else
                    Return BrushCoverage(part, gridW, gridH)
            End Select
        End Function

        ''' <summary>Linearer Verlauf: 0 an der Zero-Linie, voll ab der Full-Linie. Die Linien gleicher
        ''' Wirkung stehen senkrecht auf Zero-Full IN BILDPUNKTEN, nicht in Bruchteilen: sonst kippt
        ''' ein schraeger Verlauf, sobald das Bild nicht quadratisch ist.</summary>
        Private Shared Function LinearCoverage(part As XmpMaskPart, frameW As Integer, frameH As Integer) As RowCoverage
            If Math.Abs(part.FullX - part.ZeroX) < 0.0003 AndAlso Math.Abs(part.FullY - part.ZeroY) < 0.0003 Then Return Nothing
            Dim dirX = (part.FullX - part.ZeroX) * frameW, dirY = (part.FullY - part.ZeroY) * frameH
            Dim len2 = dirX * dirX + dirY * dirY
            Return Sub(y, cover)
                       Dim along = (y + 0.5 - part.ZeroY * frameH) * dirY
                       For x = 0 To frameW - 1
                           ' Umgekehrt heisst Zero und Full vertauscht, nicht das Gegenteil der
                           ' Maske: in der Mitte bleibt es bei 0,44.
                           Dim t = ((x + 0.5 - part.ZeroX * frameW) * dirX + along) / len2
                           cover(x) = PresetMaskProfile.Linear(If(part.Inverted, 1.0 - t, t))
                       Next
                   End Sub
        End Function

        ''' <summary>Kreisverlauf. MIT WINKEL sind (Left, Top) und (Right, Bottom) zwei Ecken des
        ''' MITGEDREHTEN Kastens, gerechnet in Bildpunkten: die Halbachsen sind die halbe Diagonale im
        ''' gedrehten Achsenkreuz, nicht halbe Breite und Hoehe. Die weiche Kante reicht ueber den
        ''' Rahmen hinaus (<see cref="PresetMaskProfile"/>). Roundness und Midpoint wirken auch im
        ''' Referenzprogramm nicht.</summary>
        Private Shared Function RadialCoverage(part As XmpMaskPart, frameW As Integer, frameH As Integer) As RowCoverage
            Dim cx = (part.Left + part.Right) / 2.0 * frameW, cy = (part.Top + part.Bottom) / 2.0 * frameH
            Dim angle = part.Angle * Math.PI / 180.0
            Dim cosA = Math.Cos(angle), sinA = Math.Sin(angle)
            Dim halfX = (part.Right - part.Left) / 2.0 * frameW, halfY = (part.Bottom - part.Top) / 2.0 * frameH
            Dim rx = Math.Max(0.5, Math.Abs(halfX * cosA + halfY * sinA))
            Dim ry = Math.Max(0.5, Math.Abs(halfY * cosA - halfX * sinA))
            Return Sub(y, cover)
                       Dim ddy = y + 0.5 - cy
                       For x = 0 To frameW - 1
                           Dim ddx = x + 0.5 - cx
                           Dim ex = (ddx * cosA + ddy * sinA) / rx
                           Dim ey = (ddy * cosA - ddx * sinA) / ry
                           Dim inside = PresetMaskProfile.Radial(Math.Sqrt(ex * ex + ey * ey), part.Feather)
                           cover(x) = If(part.Inverted, 1.0 - inside, inside)
                       Next
                   End Sub
        End Function

        Private Structure GridDab
            Public X, Y, Radius As Double
            Public Deposit As Single
            Public Falloff As Single()
        End Structure

        ''' <summary>Ein Pinsel. Ein Tupfer ist ein Kreis in Bildpunkten, sein Radius zaehlt in Breiten
        ''' des Rahmens. Zwischen den Tupfern wird nichts ergaenzt: das Referenzprogramm setzt sie
        ''' selbst schon dicht (ein Fuenftel des Radius).</summary>
        Private Shared Function BrushCoverage(part As XmpMaskPart, gridW As Integer, gridH As Integer) As RowCoverage
            Dim tables As New Dictionary(Of Double, Single())()
            Dim strokes = part.Strokes.Select(
                Function(stroke) stroke.Dabs.Select(
                    Function(dab)
                        Dim table As Single() = Nothing
                        If Not tables.TryGetValue(dab.Hardness, table) Then
                            table = PresetMaskProfile.DabFalloff(dab.Hardness)
                            tables(dab.Hardness) = table
                        End If
                        Return New GridDab With {.X = dab.X * gridW, .Y = dab.Y * gridH, .Radius = dab.Radius * gridW,
                                                 .Deposit = CSng(PresetMaskProfile.DabDeposit(dab.Flow)), .Falloff = table}
                    End Function).ToArray()).ToArray()
            Dim tops = strokes.Select(Function(dabs) dabs.Min(Function(d) d.Y - d.Radius)).ToArray()
            Dim bottoms = strokes.Select(Function(dabs) dabs.Max(Function(d) d.Y + d.Radius)).ToArray()
            Return Sub(y, cover)
                       Array.Clear(cover)
                       Dim cy = y + 0.5
                       Dim free As Single() = Nothing
                       For i = 0 To strokes.Length - 1
                           If cy <= tops(i) OrElse cy >= bottoms(i) Then Continue For
                           If free Is Nothing Then free = New Single(gridW - 1) {}
                           Array.Fill(free, 1.0F)
                           For Each dab In strokes(i)
                               StampRow(dab, cy, free)
                           Next
                           Dim density = part.Strokes(i).Density
                           For x = 0 To gridW - 1
                               cover(x) = cover(x) * free(x) + density * (1.0 - free(x))
                           Next
                       Next
                       If part.Inverted Then
                           For x = 0 To gridW - 1
                               cover(x) = 1.0 - cover(x)
                           Next
                       End If
                   End Sub
        End Function

        ''' Nimmt einer Zeile, was ein Tupfer von ihr deckt: free ist das Produkt der Reste.
        Private Shared Sub StampRow(dab As GridDab, cy As Double, free As Single())
            Dim dy = cy - dab.Y
            Dim reach = dab.Radius * dab.Radius - dy * dy
            If reach <= 0 Then Return
            Dim half = Math.Sqrt(reach)
            Dim first = CInt(Math.Max(0.0, Math.Ceiling(Math.Min(free.Length, dab.X - half - 0.5))))
            Dim last = CInt(Math.Min(free.Length - 1.0, Math.Floor(Math.Max(-1.0, dab.X + half - 0.5))))
            Dim toIndex = PresetMaskProfile.DabFalloffSteps / (dab.Radius * dab.Radius)
            For x = first To last
                Dim dx = x + 0.5 - dab.X
                Dim index = CInt(Math.Min(PresetMaskProfile.DabFalloffSteps, (dx * dx + dy * dy) * toIndex))
                free(x) *= 1.0F - dab.Deposit * dab.Falloff(index)
            Next
        End Sub

    End Class

End Namespace
