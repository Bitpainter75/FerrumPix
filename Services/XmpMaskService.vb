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
            Dim amount = XmpPresetService.CorrAttr(own, "CorrectionAmount", 1.0)
            If amount <= 0 Then Return Nothing
            If amount > 2 Then amount = 1.0
            Dim adjustments = XmpPresetService.BuildLocalAdjustments(own, amount)
            Dim mapped = XmpPresetService.HasAnyLocalEffect(adjustments)
            If Not mapped AndAlso Not EffectsWithoutCounterpart.Any(Function(name) XmpPresetService.CorrAttr(own, name, 0) <> 0) Then Return Nothing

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

        ''' <summary>Die wirksamen Teile der Maske. False, wenn einer davon kein Gegenstueck hat.
        '''
        ''' In einer Maskengruppe stehen auch Motiv- und Himmelsmasken (Mask/Image), Pinsel und
        ''' Bereichsmasken. Ihre Geometrie steht nicht in den Feldern eines Verlaufs: wer sie so
        ''' laese, bekaeme aus den Vorgaben einen Verlauf ueber das GANZE Bild.</summary>
        Private Shared Function TryReadParts(node As XElement, ByRef parts As List(Of XmpMaskPart)) As Boolean
            parts = New List(Of XmpMaskPart)()
            Dim items = ListItems(node.Element(Crs + "CorrectionMasks"))
            If items.Count <> 1 Then Return False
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
                End Select
                If part Is Nothing Then Return False
                ' Wer MaskBlendMode schreibt, bei dem zaehlt MaskValue nicht mehr.
                part.LegacyStyle = Not HasField(fields, "MaskBlendMode")
                part.Value = If(part.LegacyStyle, Math.Max(0.0, Math.Min(1.0, XmpPresetService.CorrAttr(fields, "MaskValue", 1.0))), 1.0)
                parts.Add(part)
            Next
            Return True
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
    End Enum

    ''' <summary>Ein Teil einer fremden Maske, Lage als Bruchteil seines Rahmens.</summary>
    Public NotInheritable Class XmpMaskPart
        Public Shape As XmpMaskShape
        ''' <summary>Umgekehrt. Beim linearen Verlauf tauschen dann Zero und Full die Plaetze, beim
        ''' Kreis wirkt die Maske aussen.</summary>
        Public Inverted As Boolean
        ''' <summary>Geschrieben ohne crs:MaskBlendMode: nur dann zaehlt <see cref="Value"/>.</summary>
        Public LegacyStyle As Boolean
        ''' <summary>crs:MaskValue, 0 bis 1.</summary>
        Public Value As Double = 1.0
        Public ZeroX, ZeroY, FullX, FullY As Double
        Public Top, Left, Bottom, Right, Angle, Feather As Double
    End Class

    ''' <summary>Rastert fremde Masken in den Pixelraum des Rezepts.</summary>
    Public NotInheritable Class XmpMaskRaster

        Private Sub New()
        End Sub

        ''' <summary>Schreibt die Deckung einer Zeile des Sensorrahmens, je Spalte 0 bis 1.</summary>
        Private Delegate Sub RowCoverage(y As Integer, cover As Double())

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
            Dim rows = parts.Select(Function(p) CoverageOf(p, frameW, frameH)).ToArray()
            If rows.Any(Function(r) r Is Nothing) Then Return Nothing
            Dim full = New Byte(width * height - 1) {}
            ImageProcessor.ForEachRow(frameW, frameH,
                Sub(y)
                    Dim cover = New Double(frameW - 1) {}
                    rows(0)(y, cover)
                    Dim value = parts(0).Value
                    Dim v = If((flip And 2) <> 0, frameH - 1 - y, y)
                    For x = 0 To frameW - 1
                        If cover(x) <= 0.0 Then Continue For
                        Dim u = If((flip And 1) <> 0, frameW - 1 - x, x)
                        full(If(swapped, u * width + v, v * width + u)) = CByte(Math.Round(Math.Min(1.0, cover(x)) * value * 255.0))
                    Next
                End Sub)
            Return ImageProcessor.EncodeSourceMaskFromAlpha(full, width, height, name)
        End Function

        Private Shared Function CoverageOf(part As XmpMaskPart, frameW As Integer, frameH As Integer) As RowCoverage
            Return If(part.Shape = XmpMaskShape.Linear, LinearCoverage(part, frameW, frameH), RadialCoverage(part, frameW, frameH))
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

    End Class

End Namespace
