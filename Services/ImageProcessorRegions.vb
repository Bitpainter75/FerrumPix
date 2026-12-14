Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Xml.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Gesichtsrahmen und andere Bereiche im XMP der Quelle beim Speichern auf das geschriebene Bild
    ''' umrechnen.
    '''
    ''' WARUM: das XMP der Quelle geht als Ganzes mit in die neue Datei. Seine Bereiche
    ''' (<c>mwg-rs:RegionList</c> der meisten Bildverwaltungen, <c>MPRI:Regions</c> der Windows
    ''' Fotogalerie) beschreiben aber das ALTE Bild. Nach einem Zuschnitt, einer Drehung oder dem
    ''' Geraderuecken der EXIF-Ausrichtung saessen die Rahmen neben den Gesichtern, und ein
    ''' herausgeschnittener Mensch staende weiter mit Namen in der Datei.
    '''
    ''' WEGWERFEN waere einfacher, ginge aber beim Speichern ueber das Original auf Kosten der Namen,
    ''' die jemand in einem anderen Programm vergeben hat. Umgerechnet wird ueber dieselbe Abbildung,
    ''' mit der Objekte dem Bild folgen (<see cref="TryAnnotationOutputMapping"/>). Perspektive und
    ''' Bildverzerrung sind darin nicht enthalten; mit ihnen entfallen die Bereiche, denn ein falscher
    ''' Rahmen ist schlechter als keiner.
    ''' </summary>
    Partial Public Class ImageProcessor

        Private Shared ReadOnly RegionRdf As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Shared ReadOnly RegionMwg As XNamespace = "http://www.metadataworkinggroup.com/schemas/regions/"
        Private Shared ReadOnly RegionArea As XNamespace = "http://ns.adobe.com/xmp/sType/Area#"
        Private Shared ReadOnly RegionDim As XNamespace = "http://ns.adobe.com/xap/1.0/sType/Dimensions#"
        Private Shared ReadOnly RegionMicrosoft As XNamespace = "http://ns.microsoft.com/photo/1.2/t/Region#"
        Private Shared ReadOnly RegionMicrosoftPhoto As XNamespace = "http://ns.microsoft.com/photo/1.2/"

        ''' <summary>Was ein Speichervorgang mit den Bereichen der Quelle macht. Alle Punkte sind
        ''' Anteile des Bildes (0 bis 1).</summary>
        Private NotInheritable Class RegionCarrier
            ''' Die Ausrichtung der Quelldatei; die geschriebenen Bildpunkte sind schon aufrecht.
            Public Origin As SKEncodedOrigin = SKEncodedOrigin.TopLeft
            ''' Masse des aufrechten Quellbilds und des geschriebenen Bilds.
            Public SourceWidth As Integer
            Public SourceHeight As Integer
            Public TargetWidth As Integer
            Public TargetHeight As Integer
            ''' Aufrechtes Quellbild auf Ausgabe, in Bildpunkten; Nothing ohne Geometrie.
            Public Mapping As AnnotationMapping
            Public MappedWidth As Integer
            Public MappedHeight As Integer
            ''' Perspektive oder Verzerrung: nicht umzurechnen, die Bereiche entfallen.
            Public DropAll As Boolean

            Public ReadOnly Property SwapsAxes As Boolean
                Get
                    Return Origin = SKEncodedOrigin.LeftTop OrElse Origin = SKEncodedOrigin.RightTop OrElse
                           Origin = SKEncodedOrigin.RightBottom OrElse Origin = SKEncodedOrigin.LeftBottom
                End Get
            End Property

            Public ReadOnly Property ChangesNothing As Boolean
                Get
                    Return Not DropAll AndAlso Mapping Is Nothing AndAlso Origin = SKEncodedOrigin.TopLeft
                End Get
            End Property

            ''' <summary>Rechnet ein Rechteck um. Nothing, wenn seine Mitte nicht mehr im Bild liegt.
            ''' <paramref name="stored"/>: der Bereich bezieht sich auf die Bildpunkte der Datei, vor
            ''' der EXIF-Ausrichtung.</summary>
            Public Function Map(left As Double, top As Double, right As Double, bottom As Double, stored As Boolean) As (Left As Double, Top As Double, Right As Double, Bottom As Double)?
                If DropAll Then Return Nothing
                Dim center = MapPoint((left + right) / 2, (top + bottom) / 2, stored)
                If center.X < 0 OrElse center.X > 1 OrElse center.Y < 0 OrElse center.Y > 1 Then Return Nothing
                Dim corners = {MapPoint(left, top, stored), MapPoint(right, top, stored),
                               MapPoint(left, bottom, stored), MapPoint(right, bottom, stored)}
                Dim l = Math.Max(0.0, corners.Min(Function(p) p.X)), r = Math.Min(1.0, corners.Max(Function(p) p.X))
                Dim t = Math.Max(0.0, corners.Min(Function(p) p.Y)), b = Math.Min(1.0, corners.Max(Function(p) p.Y))
                If r - l <= 0 OrElse b - t <= 0 Then Return Nothing
                Return (l, t, r, b)
            End Function

            Private Function MapPoint(x As Double, y As Double, stored As Boolean) As (X As Double, Y As Double)
                If stored Then
                    Dim sx = x, sy = y
                    Select Case Origin
                        Case SKEncodedOrigin.TopRight : x = 1 - sx
                        Case SKEncodedOrigin.BottomRight : x = 1 - sx : y = 1 - sy
                        Case SKEncodedOrigin.BottomLeft : y = 1 - sy
                        Case SKEncodedOrigin.LeftTop : x = sy : y = sx
                        Case SKEncodedOrigin.RightTop : x = 1 - sy : y = sx
                        Case SKEncodedOrigin.RightBottom : x = 1 - sy : y = 1 - sx
                        Case SKEncodedOrigin.LeftBottom : x = sy : y = 1 - sx
                    End Select
                End If
                If Mapping Is Nothing Then Return (x, y)
                Dim p = Mapping.SourcePointToOutput(x * SourceWidth, y * SourceHeight)
                Return (p.X / MappedWidth, p.Y / MappedHeight)
            End Function
        End Class

        ''' <summary>Stellt zusammen, was mit den Bereichen der Quelle geschieht.
        ''' <paramref name="sourceWidth"/> und <paramref name="sourceHeight"/> sind die Masse des
        ''' AUFRECHTEN Bildes, mit dem die Kette rechnet; die Ausgabe darf davon unabhaengig noch
        ''' vergroessert sein, denn Bereiche sind Anteile.</summary>
        Private Shared Function BuildRegionCarrier(adj As ImageAdjustments, origin As SKEncodedOrigin,
                                                   sourceWidth As Integer, sourceHeight As Integer,
                                                   targetWidth As Integer, targetHeight As Integer) As RegionCarrier
            Dim carrier As New RegionCarrier With {
                .Origin = If(origin = 0, SKEncodedOrigin.TopLeft, origin),
                .SourceWidth = sourceWidth, .SourceHeight = sourceHeight,
                .TargetWidth = targetWidth, .TargetHeight = targetHeight}
            Dim steps = GeometrySteps(adj, sourceWidth, sourceHeight)
            If steps.Count = 0 Then Return carrier
            For Each stepItem In steps
                Select Case If(stepItem.Kind, "").Trim().ToLowerInvariant()
                    Case "crop", "transform", "resize", "canvas"
                    Case Else
                        carrier.DropAll = True
                        Return carrier
                End Select
            Next
            ' Nur die Geometrie, in den Massen dieser Quelle; alles andere am Rezept ist hier gleich.
            Dim geometry As New ImageAdjustments With {.SourceWidthPixels = sourceWidth, .SourceHeightPixels = sourceHeight,
                                                       .GeometryOperations = steps}
            Dim size = ComputeGeometryOutputSize(sourceWidth, sourceHeight, geometry)
            Dim mapping As AnnotationMapping = Nothing
            If size.Width <= 0 OrElse size.Height <= 0 OrElse
               Not TryAnnotationOutputMapping(geometry, size.Width, size.Height, mapping) Then
                carrier.DropAll = True
                Return carrier
            End If
            carrier.Mapping = mapping
            carrier.MappedWidth = size.Width
            carrier.MappedHeight = size.Height
            Return carrier
        End Function

        ''' <summary>Das XMP mit umgerechneten Bereichen, oder Nothing, wenn nichts zu aendern ist.
        ''' Laesst sich das Paket nicht zerlegen, bleibt es, wie es ist, und das Protokoll haelt es
        ''' fest. Bereiche in einem erweiterten XMP-Teil (ueber 64 KB) kommen hier nicht vorbei.</summary>
        Private Shared Function WithCarriedRegions(xmp As Byte(), carrier As RegionCarrier) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 OrElse carrier Is Nothing OrElse carrier.ChangesNothing Then Return Nothing
            Try
                Dim xmpText = Text.Encoding.UTF8.GetString(xmp).Trim(ChrW(&HFEFF), ChrW(0))
                If xmpText.IndexOf("RegionList", StringComparison.Ordinal) < 0 AndAlso
                   xmpText.IndexOf("MPReg", StringComparison.Ordinal) < 0 AndAlso
                   xmpText.IndexOf(RegionMicrosoft.NamespaceName, StringComparison.Ordinal) < 0 Then Return Nothing
                Dim doc = XDocument.Parse(xmpText, LoadOptions.PreserveWhitespace)
                ' Vor dem Umrechnen gefragt: danach stehen dort die neuen Bildmasse. Die Rahmen der
                ' Fotogalerie nennen keine, sie stammen aber vom selben Schreiber.
                Dim stored = RegionsAreStored(doc.Descendants(RegionMwg + "AppliedToDimensions").FirstOrDefault(), carrier)
                Dim changed = CarryMwgRegions(doc, carrier, stored)
                If CarryMicrosoftRegions(doc, carrier, stored) Then changed = True
                If Not changed Then Return Nothing
                Return Text.Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting))
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.Regionen", ex)
                Return Nothing
            End Try
        End Function

        Private Shared Function CarryMwgRegions(doc As XDocument, carrier As RegionCarrier, stored As Boolean) As Boolean
            Dim changed = False
            For Each list In doc.Descendants(RegionMwg + "RegionList").ToList()
                Dim holder = list.Parent
                Dim dimensions = holder?.Elements(RegionMwg + "AppliedToDimensions").FirstOrDefault()
                Dim container = list.Elements().FirstOrDefault(Function(e) e.Name = RegionRdf + "Bag" OrElse e.Name = RegionRdf + "Seq")
                If container Is Nothing Then Continue For
                For Each entry In container.Elements(RegionRdf + "li").ToList()
                    Dim area = entry.Descendants(RegionMwg + "Area").FirstOrDefault()
                    If area Is Nothing Then Continue For
                    changed = True
                    Dim x, y, w, h As Double
                    Dim unit = AreaField(area, RegionArea + "unit")
                    If (unit.Length > 0 AndAlso Not unit.Equals("normalized", StringComparison.OrdinalIgnoreCase)) OrElse
                       Not TryAreaNumber(area, "x", x) OrElse Not TryAreaNumber(area, "y", y) OrElse
                       Not TryAreaNumber(area, "w", w) OrElse Not TryAreaNumber(area, "h", h) Then
                        ' Ein Kreis, ein Punkt oder Bildpunkte: nicht umzurechnen.
                        RemoveRegionEntry(entry)
                        Continue For
                    End If
                    Dim mapped = carrier.Map(x - w / 2, y - h / 2, x + w / 2, y + h / 2, stored)
                    If Not mapped.HasValue Then
                        RemoveRegionEntry(entry)
                        Continue For
                    End If
                    Dim m = mapped.Value
                    SetAreaField(area, RegionArea + "x", RegionNumber((m.Left + m.Right) / 2))
                    SetAreaField(area, RegionArea + "y", RegionNumber((m.Top + m.Bottom) / 2))
                    SetAreaField(area, RegionArea + "w", RegionNumber(m.Right - m.Left))
                    SetAreaField(area, RegionArea + "h", RegionNumber(m.Bottom - m.Top))
                Next
                If Not container.Elements(RegionRdf + "li").Any() Then
                    ' Keiner mehr im Bild: der ganze Block geht, auch seine Bildmasse.
                    Dim block = list.AncestorsAndSelf(RegionMwg + "Regions").FirstOrDefault()
                    If block Is Nothing Then list.Remove() Else block.Remove()
                    changed = True
                ElseIf dimensions IsNot Nothing Then
                    SetAreaField(dimensions, RegionDim + "w", carrier.TargetWidth.ToString(CultureInfo.InvariantCulture))
                    SetAreaField(dimensions, RegionDim + "h", carrier.TargetHeight.ToString(CultureInfo.InvariantCulture))
                    changed = True
                End If
            Next
            Return changed
        End Function

        ''' <summary>Die Bereiche der Windows Fotogalerie: "links, oben, breite, hoehe" als ein Text.
        ''' digiKam schreibt sie neben den anderen.</summary>
        Private Shared Function CarryMicrosoftRegions(doc As XDocument, carrier As RegionCarrier, stored As Boolean) As Boolean
            Dim changed = False
            Dim rectangleName = RegionMicrosoft + "Rectangle"
            For Each holder In doc.Descendants().Where(Function(e) e.Attribute(rectangleName) IsNot Nothing OrElse
                                                                   e.Element(rectangleName) IsNot Nothing).ToList()
                Dim raw = AreaField(holder, rectangleName)
                Dim numbers = raw.Split(","c).Select(
                    Function(part)
                        Dim number As Double
                        Return If(Double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, number), number, Double.NaN)
                    End Function).ToArray()
                changed = True
                Dim entry = holder.AncestorsAndSelf(RegionRdf + "li").FirstOrDefault()
                Dim mapped As (Left As Double, Top As Double, Right As Double, Bottom As Double)? = Nothing
                If numbers.Length = 4 AndAlso Not numbers.Any(Function(n) Double.IsNaN(n) OrElse Double.IsInfinity(n)) Then
                    mapped = carrier.Map(numbers(0), numbers(1), numbers(0) + numbers(2), numbers(1) + numbers(3), stored)
                End If
                If mapped.HasValue Then
                    Dim m = mapped.Value
                    SetAreaField(holder, rectangleName, String.Join(", ", {RegionNumber(m.Left), RegionNumber(m.Top),
                                                                         RegionNumber(m.Right - m.Left), RegionNumber(m.Bottom - m.Top)}))
                ElseIf entry IsNot Nothing Then
                    RemoveRegionEntry(entry)
                End If
            Next
            If Not changed Then Return False
            For Each info In doc.Descendants(RegionMicrosoftPhoto + "RegionInfo").ToList()
                If Not info.Descendants(RegionRdf + "li").Any() Then info.Remove()
            Next
            Return True
        End Function

        ''' <summary>Beziehen sich die Bereiche auf die Bildpunkte der Datei vor der EXIF-Ausrichtung?
        ''' So will es der Standard. Nennt der Block aber die Masse des aufrechten Bildes (so schreibt
        ''' FerrumPix selbst), sind sie es schon.</summary>
        Private Shared Function RegionsAreStored(dimensions As XElement, carrier As RegionCarrier) As Boolean
            Dim w = 0.0, h = 0.0
            If dimensions IsNot Nothing AndAlso
               (Not Double.TryParse(AreaField(dimensions, RegionDim + "w"), NumberStyles.Float, CultureInfo.InvariantCulture, w) OrElse
                Not Double.TryParse(AreaField(dimensions, RegionDim + "h"), NumberStyles.Float, CultureInfo.InvariantCulture, h)) Then
                w = 0 : h = 0
            End If
            Return RegionsAreStored(w, h, carrier)
        End Function

        ''' <summary>Dieselbe Frage mit den schon gelesenen Massen des Blocks; 0, wenn er keine nennt.</summary>
        Private Shared Function RegionsAreStored(w As Double, h As Double, carrier As RegionCarrier) As Boolean
            If carrier.Origin = SKEncodedOrigin.TopLeft Then Return False
            If Not carrier.SwapsAxes OrElse carrier.SourceWidth = carrier.SourceHeight Then Return True
            If w <= 0 OrElse h <= 0 OrElse w = h Then Return True
            Return (w > h) <> (carrier.SourceWidth > carrier.SourceHeight)
        End Function

        ''' <summary>Eine gelesene Region auf das AUFRECHTE Bild bezogen, dieselbe Regel wie beim
        ''' Speichern. Was FerrumPix selbst geschrieben hat, ist es schon, bei jeder Ausrichtung.
        ''' Dieselbe Instanz, wenn nichts umzurechnen ist; Nothing, wenn die Mitte ausserhalb liegt.</summary>
        ''' <param name="origin">Die Ausrichtung, die aus den gespeicherten Bildpunkten das aufrechte
        ''' Bild macht (FaceScanRunner.ReadStoredOrigin).</param>
        ''' <param name="uprightWidth">Breite des aufrechten Bildes, entsprechend die Hoehe.</param>
        Friend Shared Function RegionOnUprightImage(region As FaceRegion, origin As SKEncodedOrigin,
                                                    uprightWidth As Integer, uprightHeight As Integer) As FaceRegion
            If region Is Nothing OrElse region.WrittenByUs Then Return region
            Dim carrier As New RegionCarrier With {
                .Origin = If(origin = 0, SKEncodedOrigin.TopLeft, origin),
                .SourceWidth = uprightWidth, .SourceHeight = uprightHeight}
            If Not RegionsAreStored(region.AppliedToWidth, region.AppliedToHeight, carrier) Then Return region
            Dim mapped = carrier.Map(region.CenterX - region.Width / 2, region.CenterY - region.Height / 2,
                                     region.CenterX + region.Width / 2, region.CenterY + region.Height / 2, stored:=True)
            If Not mapped.HasValue Then Return Nothing
            Dim m = mapped.Value
            Return New FaceRegion With {
                .Name = region.Name, .WrittenByUs = region.WrittenByUs,
                .CenterX = (m.Left + m.Right) / 2, .CenterY = (m.Top + m.Bottom) / 2,
                .Width = m.Right - m.Left, .Height = m.Bottom - m.Top}
        End Function

        ''' <summary>Ein Feld, das RDF als Attribut oder als eigenes Element schreiben darf.</summary>
        Private Shared Function AreaField(holder As XElement, name As XName) As String
            Dim attribute = holder.Attribute(name)
            If attribute IsNot Nothing Then Return attribute.Value.Trim()
            Dim element = holder.Element(name)
            If element Is Nothing Then element = holder.Elements(RegionRdf + "Description").Elements(name).FirstOrDefault()
            If element IsNot Nothing Then Return element.Value.Trim()
            Dim nested = holder.Elements(RegionRdf + "Description").Attributes(name).FirstOrDefault()
            Return If(nested Is Nothing, "", nested.Value.Trim())
        End Function

        Private Shared Sub SetAreaField(holder As XElement, name As XName, value As String)
            Dim attribute = If(holder.Attribute(name), holder.Elements(RegionRdf + "Description").Attributes(name).FirstOrDefault())
            If attribute IsNot Nothing Then
                attribute.Value = value
                Return
            End If
            Dim element = If(holder.Element(name), holder.Elements(RegionRdf + "Description").Elements(name).FirstOrDefault())
            If element IsNot Nothing Then element.Value = value
        End Sub

        Private Shared Function TryAreaNumber(area As XElement, localName As String, ByRef value As Double) As Boolean
            Return Double.TryParse(AreaField(area, RegionArea + localName), NumberStyles.Float, CultureInfo.InvariantCulture, value) AndAlso
                   Not Double.IsNaN(value) AndAlso Not Double.IsInfinity(value)
        End Function

        Private Shared Function RegionNumber(value As Double) As String
            Return Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture)
        End Function

        ''' Samt dem Leerraum davor, sonst bleiben leere Zeilen stehen.
        Private Shared Sub RemoveRegionEntry(entry As XElement)
            Dim before = TryCast(entry.PreviousNode, XText)
            If before IsNot Nothing AndAlso String.IsNullOrWhiteSpace(before.Value) Then before.Remove()
            entry.Remove()
        End Sub

        ''' <summary>Rechnet die Bereiche in den eingelesenen Aufnahmedaten um, je Format an seinem
        ''' Block. Erst nach der Reglerkette zu rufen: vorher stehen die Ausgabemasse nicht fest.</summary>
        Private Shared Sub CarryRegions(metadata As SourceMetadata, carrier As RegionCarrier)
            If metadata Is Nothing OrElse carrier Is Nothing OrElse carrier.ChangesNothing Then Return
            Dim edit As Func(Of Byte(), Byte()) = Function(xmp) WithCarriedRegions(xmp, carrier)
            If metadata.JpegSegments IsNot Nothing Then
                For i = 0 To metadata.JpegSegments.Count - 1
                    metadata.JpegSegments(i) = WithEditedJpegXmp(metadata.JpegSegments(i), edit)
                Next
            End If
            If metadata.PngChunks IsNot Nothing Then
                For i = 0 To metadata.PngChunks.Count - 1
                    Dim chunk = metadata.PngChunks(i)
                    If chunk Is Nothing OrElse chunk.Length < 12 OrElse
                       Text.Encoding.ASCII.GetString(chunk, 4, 4) <> "iTXt" Then Continue For
                    metadata.PngChunks(i) = WithEditedPngXmp(chunk, ReadInt32BE(chunk, 0), edit)
                Next
            End If
            If metadata.WebpChunks IsNot Nothing Then
                For Each chunk In metadata.WebpChunks.Where(Function(c) c.Type = "XMP ")
                    Dim edited = edit(chunk.Data)
                    If edited IsNot Nothing Then chunk.Data = edited
                Next
            End If
        End Sub

    End Class

End Namespace
