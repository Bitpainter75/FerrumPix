Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Xml.Linq
Imports MetadataExtractor.Formats.Exif

' Der Aufnahmeort IN einer vorhandenen JPEG-, PNG- oder WebP-Datei: setzen oder entfernen, an allen Stellen
' zugleich und in EINEM atomaren Schreibvorgang. Ein Ort kann mehrfach in der Datei stehen: im EXIF, im
' XMP-Paket, im erweiterten XMP, als Name im IPTC und im PNG in den alten Textbloecken. Bliebe er an einer
' Stelle stehen, zeigte ein anderes Programm ihn weiter an, und ein Export naehme ihn mit.
'
' Laesst sich ein betroffener Block nicht sicher lesen, WIRFT der Weg, und die Datei bleibt ganz, wie sie ist.
Namespace Services

    ''' <summary>Was am Aufnahmeort einer Datei zu aendern ist.</summary>
    Friend NotInheritable Class PlaceChange
        ''' Die neue Koordinate; ohne sie wird nur entfernt.
        Public Property Latitude As Double?
        Public Property Longitude As Double?
        Public Property Altitude As Double?
        ''' Auch Ort, Land und die uebrigen Ortsnamen gehen heraus.
        Public Property RemoveNames As Boolean

        Public ReadOnly Property Sets As Boolean
            Get
                Return Latitude.HasValue AndAlso Longitude.HasValue
            End Get
        End Property
    End Class

    Partial Public Class ImageProcessor

        Private Shared ReadOnly XmpNoteNs As XNamespace = "http://ns.adobe.com/xmp/note/"

        ''' <summary>Hoechstens so viel erweitertes XMP traegt ein Segment neben Kennung, Pruefsumme, Laenge und
        ''' Versatz.</summary>
        Private Const MaxExtendedXmpPart As Integer = 65400

        ''' <summary>Aendert den Ort in der Datei. Im JPEG kommt eine neue Koordinate immer ins EXIF; in PNG und
        ''' WebP ersetzt sie nur, was schon dasteht.</summary>
        ''' <returns>True, wenn die Datei neu geschrieben wurde.</returns>
        ''' <exception cref="InvalidDataException">Ein betroffener Block laesst sich nicht sicher lesen oder passt
        ''' nicht mehr; die Datei ist unveraendert.</exception>
        ''' <exception cref="UnauthorizedAccessException">Die Datei ist schreibgeschuetzt.</exception>
        Friend Shared Function ChangePlaceInFile(path As String, change As PlaceChange) As Boolean
            If Not IsJpegPath(path) Then Return ChangePlaceInBlocks(path, change)
            SyncLock OwnFileWrites.RewriteLockFor(path)
                Return ChangePlaceInJpeg(path, change)
            End SyncLock
        End Function

        ''' <summary>Das atomare Ersetzen braucht nur das Recht am Ordner und ginge ueber den Schutz der Datei
        ''' hinweg. Erst pruefen, wenn wirklich etwas zu aendern ist.</summary>
        Private Shared Sub RequireWritable(path As String)
            If New FileInfo(ResolveWriteTarget(path)).IsReadOnly Then Throw New UnauthorizedAccessException("Datei ist schreibgeschuetzt: " & path)
        End Sub

        ''' <summary>Der Ort in einem XMP-Paket. Die neue Koordinate kommt nur hinein, wo schon eine stand: sonst
        ''' traegt sie das EXIF oder die Beistelldatei.</summary>
        Friend Shared Function ChangePlaceInXmp(descriptions As IEnumerable(Of XElement), target As XElement, change As PlaceChange) As Boolean
            Dim all = descriptions.ToList()
            Dim hadCoordinates = ExifService.CarriesXmpCoordinates(all)
            Dim changed = CatalogMetadataService.RemoveCoordinatesFromXmp(all)
            If change.RemoveNames Then changed = CatalogMetadataService.RemoveFromXmp(all, MetadataRemovalFields.Place) OrElse changed
            If change.Sets AndAlso hadCoordinates AndAlso target IsNot Nothing Then
                ExifService.SetXmpCoordinates(target, change.Latitude.Value, change.Longitude.Value, change.Altitude)
            End If
            Return changed
        End Function

        ' ---------------------------------------------------------------- PNG und WebP

        Private Shared Function ChangePlaceInBlocks(path As String, change As PlaceChange) As Boolean
            Dim editXmp As Func(Of IEnumerable(Of XElement), Boolean) =
                Function(descriptions) ChangePlaceInXmp(descriptions, descriptions.FirstOrDefault(), change)
            Dim iptcReplacements = If(change.RemoveNames, CatalogMetadataService.IptcDataSetsFor(MetadataRemovalFields.Place), Nothing)
            Dim changedBlock As Func(Of String, Byte(), Byte()) =
                Function(blockType, data)
                    Select Case blockType
                        Case "EXIF"
                            Return ChangedPlaceInExifBlock(data, change)
                        Case "eXIf"
                            Dim exif = ChangedPlaceInExifBlock(data, change)
                            Return If(exif Is Nothing, Nothing, CreatePngChunk("eXIf", exif))
                        Case "XMP "
                            Return BuildEditedXmpPacket(data, createPacket:=False, edit:=Function(descriptions, target) editXmp(descriptions))
                        Case Else
                            Return CleanedPngBlock(blockType, data, MetadataRemovalFields.Place, editXmp, iptcReplacements)
                    End Select
                End Function
            Return RewriteBlocks(path,
                Function(blockType, data)
                    Dim block = changedBlock(blockType, data)
                    If block IsNot Nothing Then RequireWritable(path)
                    Return block
                End Function)
        End Function

        Private Shared Function ChangedPlaceInExifBlock(block As Byte(), change As PlaceChange) As Byte()
            Dim cleaned = CleanedExifBlock(block, MetadataRemovalFields.Place)
            If cleaned Is Nothing OrElse Not change.Sets Then Return cleaned
            Dim tiff = WithoutExifPreamble(cleaned)
            Dim result = GeotagService.AppendGpsToTiff(tiff, change.Latitude.Value, change.Longitude.Value, change.Altitude)
            If result Is Nothing Then Throw New InvalidDataException("EXIF-Block nicht erweiterbar")
            Return If(tiff.Length = cleaned.Length, result, CombineBytes(cleaned.Take(cleaned.Length - tiff.Length).ToArray(), result))
        End Function

        ' ---------------------------------------------------------------- JPEG

        Private Shared Function ChangePlaceInJpeg(path As String, change As PlaceChange) As Boolean
            Dim segments As New List(Of JpegHeaderSegment)()
            Dim headerEnd As Long = 0
            If Not ReadJpegHeaderSegments(path, segments, headerEnd) Then Throw New InvalidDataException("JPEG-Kopf nicht lesbar: " & path)

            ' Je Segment der Quelle sein Ersatz (auch mehrere Segmente am Stueck oder gar keins).
            Dim replacements As New Dictionary(Of Integer, Byte())()
            Dim newExif = ChangePlaceInJpegExif(segments, change, replacements)
            ChangePlaceInJpegXmp(segments, change, replacements)
            If change.RemoveNames Then RemovePlaceNamesFromJpegIptc(segments, replacements)
            If replacements.Count = 0 AndAlso newExif Is Nothing Then Return False
            RequireWritable(path)

            ' Ein neues EXIF hinter die fuehrenden APP0 und APP14.
            Dim leading = 0
            While leading < segments.Count AndAlso (segments(leading).Marker = &HE0 OrElse segments(leading).Marker = &HEE)
                leading += 1
            End While
            Dim output As New List(Of (Bytes As Byte(), SourceIndex As Integer))()
            For i = 0 To segments.Count
                If i = leading AndAlso newExif IsNot Nothing Then output.Add((newExif, -1))
                If i = segments.Count Then Exit For
                Dim replacement As Byte() = Nothing
                replacements.TryGetValue(i, replacement)
                output.Add((replacement, i))
            Next
            Dim insertOffset = If(leading = 0, 2L, segments(leading - 1).Offset + segments(leading - 1).TotalLength)
            Return WriteJpegHeader(path, segments, headerEnd, output, insertOffset)
        End Function

        ''' <summary>Der Ort in den EXIF-Segmenten. Gibt ein neues Segment zurueck, wenn die Datei noch keins
        ''' traegt und eine Koordinate zu setzen ist.</summary>
        Private Shared Function ChangePlaceInJpegExif(segments As List(Of JpegHeaderSegment), change As PlaceChange,
                                                      replacements As Dictionary(Of Integer, Byte())) As Byte()
            Dim signature = Encoding.ASCII.GetBytes("Exif" & ChrW(0) & ChrW(0))
            Dim written = False
            For i = 0 To segments.Count - 1
                If segments(i).Marker <> &HE1 OrElse Not StartsWithBytes(segments(i).Payload, signature) Then Continue For
                Dim tiff = segments(i).Payload.Skip(signature.Length).ToArray()
                ' Erst der alte Ort samt seinen Bytes, dann der neue: das Anhaengen allein liesse den alten
                ' Block lesbar liegen (siehe GeotagService.RemoveCoordinates).
                Dim result = GeotagService.RemoveGpsFromTiff(tiff)
                If CarriesCoordinates(If(result, tiff)) Then Throw New InvalidDataException("Koordinate laesst sich nicht aus dem EXIF-Block entfernen")
                If change.Sets AndAlso Not written Then
                    result = GeotagService.AppendGpsToTiff(If(result, tiff), change.Latitude.Value, change.Longitude.Value, change.Altitude)
                    If result Is Nothing Then Throw New InvalidDataException("EXIF-Block nicht lesbar")
                    written = True
                End If
                If result Is Nothing Then Continue For
                If result.Length > GeotagService.MaxTiffBlockInJpeg Then Throw New InvalidDataException("EXIF-Block passt nicht mehr in ein JPEG-Segment")
                replacements(i) = GeotagService.BuildExifSegment(result)
            Next
            If written OrElse Not change.Sets Then Return Nothing
            Return GeotagService.BuildExifSegment(GeotagService.CreateTiffWithGps(change.Latitude.Value, change.Longitude.Value, change.Altitude))
        End Function

        Private Shared Function CarriesCoordinates(tiff As Byte()) As Boolean
            Try
                Return New ExifReader().Extract(New MetadataExtractor.IO.ByteArrayReader(tiff), 0).
                    OfType(Of GpsDirectory)().Any(Function(d) d.GetGeoLocation() IsNot Nothing)
            Catch ex As Exception
                ' Was kein Leser versteht, zeigt auch niemandem einen Ort.
                Return False
            End Try
        End Function

        ''' <summary>Der Ort in allen XMP-Paketen und im erweiterten XMP. Das erweiterte kommt zuerst: seine
        ''' Pruefsumme ist zugleich sein Name, und den nennt das Hauptpaket.</summary>
        Private Shared Sub ChangePlaceInJpegXmp(segments As List(Of JpegHeaderSegment), change As PlaceChange,
                                                replacements As Dictionary(Of Integer, Byte()))
            Dim renamed = ChangePlaceInExtendedXmp(segments, change, replacements)
            For i = 0 To segments.Count - 1
                If Not IsJpegXmpSegment(segments(i)) Then Continue For
                Dim packet = BuildEditedXmpPacket(segments(i).Payload.Skip(JpegXmpSignature.Length).ToArray(), createPacket:=False,
                    edit:=Function(descriptions, target)
                              Dim changed = ChangePlaceInXmp(descriptions, target, change)
                              For Each description In descriptions
                                  Dim attribute = description.Attribute(XmpNoteNs + "HasExtendedXMP")
                                  Dim element = description.Element(XmpNoteNs + "HasExtendedXMP")
                                  Dim newName As String = Nothing
                                  If Not renamed.TryGetValue(If(attribute?.Value, If(element?.Value, "")).Trim(), newName) Then Continue For
                                  If attribute IsNot Nothing Then attribute.Value = newName Else element.Value = newName
                                  changed = True
                              Next
                              Return changed
                          End Function)
                If packet Is Nothing Then Continue For
                Dim payload = CombineBytes(JpegXmpSignature, packet)
                If payload.Length > 65533 Then Throw New InvalidDataException("XMP passt nicht mehr in ein Segment")
                replacements(i) = BuildJpegSegment(&HE1, payload)
            Next
        End Sub

        ''' <summary>Das erweiterte XMP: hinter der Kennung je Teil 32 Zeichen MD5 des ganzen Pakets, dessen Laenge
        ''' und der Versatz des Teils. Ein Paket ohne Ort (meist nur eine Tiefenkarte) bleibt Byte fuer Byte.</summary>
        ''' <returns>Die alte Pruefsumme je geaendertem Paket und ihre neue.</returns>
        Private Shared Function ChangePlaceInExtendedXmp(segments As List(Of JpegHeaderSegment), change As PlaceChange,
                                                         replacements As Dictionary(Of Integer, Byte())) As Dictionary(Of String, String)
            Dim renamed As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Dim start = JpegExtendedXmpSignature.Length
            Dim parts = Enumerable.Range(0, segments.Count).
                Where(Function(i) IsJpegExtendedXmpSegment(segments(i)) AndAlso segments(i).Payload.Length > start + 40).
                GroupBy(Function(i) Encoding.ASCII.GetString(segments(i).Payload, start, 32)).ToList()
            For Each group In parts
                Dim ordered = group.OrderBy(Function(i) CUInt(ReadInt32BE(segments(i).Payload, start + 36) And &H7FFFFFFF)).ToList()
                Dim packet = ordered.SelectMany(Function(i) segments(i).Payload.Skip(start + 40)).ToArray()
                If Not MayNamePlace(packet) Then Continue For
                If packet.Length <> ReadInt32BE(segments(ordered(0)).Payload, start + 32) Then Throw New InvalidDataException("Erweitertes XMP unvollstaendig")
                Dim edited = BuildEditedXmpPacket(packet, createPacket:=False,
                                                  edit:=Function(descriptions, target) ChangePlaceInXmp(descriptions, Nothing, change))
                If edited Is Nothing Then Continue For

                Dim name = Convert.ToHexString(MD5.HashData(edited))
                renamed(group.Key) = name
                Using rebuilt As New MemoryStream()
                    For offset = 0 To edited.Length - 1 Step MaxExtendedXmpPart
                        Dim length = Math.Min(MaxExtendedXmpPart, edited.Length - offset)
                        Dim payload(start + 40 + length - 1) As Byte
                        Buffer.BlockCopy(JpegExtendedXmpSignature, 0, payload, 0, start)
                        Encoding.ASCII.GetBytes(name, 0, 32, payload, start)
                        WriteInt32BE(payload, start + 32, edited.Length)
                        WriteInt32BE(payload, start + 36, offset)
                        Buffer.BlockCopy(edited, offset, payload, start + 40, length)
                        Dim segment = BuildJpegSegment(&HE1, payload)
                        rebuilt.Write(segment, 0, segment.Length)
                    Next
                    replacements(ordered(0)) = rebuilt.ToArray()
                End Using
                For Each i In ordered.Skip(1)
                    replacements(i) = Array.Empty(Of Byte)()
                Next
            Next
            Return renamed
        End Function

        ''' <summary>Kommt im Paket ein Wort vor, das ein Ortsfeld tragen kann? Erspart das Zerlegen einer
        ''' Tiefenkarte von mehreren Megabyte.</summary>
        Private Shared Function MayNamePlace(packet As Byte()) As Boolean
            Dim text = Encoding.Latin1.GetString(packet)
            Return {"GPS", "Gps", "AbsoluteAltitude", ":City", ":State", ":Country", ":Location"}.
                Any(Function(word) text.Contains(word, StringComparison.Ordinal))
        End Function

        Private Shared Sub RemovePlaceNamesFromJpegIptc(segments As List(Of JpegHeaderSegment), replacements As Dictionary(Of Integer, Byte()))
            Dim blocks = Enumerable.Range(0, segments.Count).Where(Function(i) IsJpegPhotoshopSegment(segments(i))).ToList()
            If blocks.Count = 0 Then Return
            Dim names = CatalogMetadataService.IptcDataSetsFor(MetadataRemovalFields.Place)
            ' Ueber mehrere Segmente verteilt haengen die Ressourcen aneinander.
            Dim payload = blocks.Skip(1).Aggregate(segments(blocks(0)).Payload,
                Function(joined, i) CombineBytes(joined, segments(i).Payload.Skip(JpegPhotoshopSignature.Length).ToArray()))
            ' Ohne einen solchen Datensatz bleibt der Block liegen, auch wenn er sich nicht zerlegen laesst.
            If Not Enumerable.Range(0, payload.Length - 2).Any(
                Function(i) payload(i) = &H1C AndAlso payload(i + 1) = 2 AndAlso names.ContainsKey(payload(i + 2))) Then Return
            Dim cleaned = CleanedIptcProfile(payload, touchesIptc:=True, replacements:=names)
            If cleaned Is Nothing Then Return
            If blocks.Count > 1 Then Throw New InvalidDataException("IPTC-Block ueber mehrere Segmente")
            replacements(blocks(0)) = BuildJpegSegment(&HED, cleaned)
        End Sub

    End Class

End Namespace
