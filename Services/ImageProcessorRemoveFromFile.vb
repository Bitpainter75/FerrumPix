Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Xml.Linq
Imports MetadataExtractor.Formats.Exif

' "Metadaten entfernen" mit einzelnen Angaben und "Ort entfernen" IN einer vorhandenen PNG- oder
' WebP-Datei: die Bloecke mit den Angaben werden ersetzt, alle anderen Bytes bleiben liegen.
'
' DER UNTERSCHIED ZU ImageProcessorUnselectedMetadata.vb: dort entsteht eine neue Datei, und ein
' Block, der sich nicht bereinigen laesst, faellt weg. Hier ist es das Original. Laesst sich ein Block
' nicht gezielt bereinigen, WIRFT der Weg, und die Datei bleibt ganz, wie sie ist.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>Entfernt die genannten Angaben aus EXIF, XMP und (im PNG) den Textbloecken und
        ''' "Raw profile"-Bloecken einer PNG- oder WebP-Datei, in EINEM atomaren Schreibvorgang.</summary>
        ''' <param name="editXmp">Entfernt die Angaben aus den Description-Knoten und meldet, ob es
        ''' etwas zu entfernen gab.</param>
        ''' <param name="iptcReplacements">Die IPTC-Datensaetze der Angaben, fuer ein IPTC im "Raw
        ''' profile"; Nothing, wenn IPTC stehen bleibt.</param>
        ''' <returns>True, wenn die Datei neu geschrieben wurde; False, wenn nichts zu entfernen
        ''' war.</returns>
        ''' <exception cref="InvalidDataException">Ein betroffener Block oder der Aufbau der Datei
        ''' laesst sich nicht sicher lesen; die Datei ist unveraendert.</exception>
        Friend Shared Function RemoveFieldsFromBlocks(path As String, removal As MetadataRemovalFields,
                                                      editXmp As Func(Of IEnumerable(Of XElement), Boolean),
                                                      iptcReplacements As Dictionary(Of Integer, List(Of String))) As Boolean
            Return RewriteBlocks(path,
                Function(blockType, data)
                    Select Case blockType
                        Case "EXIF"
                            Return CleanedExifBlock(data, removal)
                        Case "XMP "
                            Return BuildEditedXmpPacket(data, createPacket:=False, edit:=Function(descriptions, target) editXmp(descriptions))
                        Case Else
                            Return CleanedPngBlock(blockType, data, removal, editXmp, iptcReplacements)
                    End Select
                End Function)
        End Function

        ''' <summary>Schreibt eine PNG- oder WebP-Datei mit bereinigten Metadatenbloecken neu, in EINEM
        ''' atomaren Schreibvorgang. True, wenn sich etwas geaendert hat.</summary>
        ''' <param name="clean">Aus Kennung und Inhalt eines Blocks der neue, oder Nothing, wenn er
        ''' bleibt. Im WebP ("EXIF", "XMP ") der neue Inhalt; im PNG der ganze Block mit Laenge und
        ''' Pruefsumme, oder eine leere Folge, wenn er wegfaellt.</param>
        Private Shared Function RewriteBlocks(path As String, clean As Func(Of String, Byte(), Byte())) As Boolean
            SyncLock OwnFileWrites.RewriteLockFor(path)
                Select Case IO.Path.GetExtension(path).ToLowerInvariant()
                    Case ".png"
                        Return RewritePngBlocks(path, clean)
                    Case ".webp"
                        Return RewriteWebpBlocks(path, clean)
                    Case Else
                        Throw New NotSupportedException("Weder PNG noch WebP: " & path)
                End Select
            End SyncLock
        End Function

        Private Shared Function RewritePngBlocks(path As String, clean As Func(Of String, Byte(), Byte())) As Boolean
            Dim bytes = File.ReadAllBytes(path)
            If Not IsPngBytes(bytes) Then Throw New InvalidDataException("kein PNG: " & path)

            ' Je Block sein Platz in der Datei und, wenn er sich aendert, der neue Inhalt. Ein leerer
            ' neuer Inhalt heisst: der Block faellt weg.
            Dim blocks As New List(Of (Offset As Integer, Length As Integer, Replacement As Byte()))()
            Dim changed = False
            Dim pos = 8
            Dim ended = False
            While pos + 12 <= bytes.Length AndAlso Not ended
                Dim dataLength = ReadInt32BE(bytes, pos)
                If dataLength < 0 OrElse pos + 12L + dataLength > bytes.Length Then Throw New InvalidDataException("PNG-Block ueber das Dateiende: " & path)
                Dim chunkType = Text.Encoding.ASCII.GetString(bytes, pos + 4, 4)
                Dim replacement As Byte() = Nothing
                If dataLength > 0 AndAlso IsPngMetadataChunk(chunkType) Then
                    Dim data(dataLength - 1) As Byte
                    Buffer.BlockCopy(bytes, pos + 8, data, 0, dataLength)
                    replacement = clean(chunkType, data)
                    If replacement IsNot Nothing Then changed = True
                End If
                blocks.Add((pos, dataLength + 12, replacement))
                pos += dataLength + 12
                ended = chunkType = "IEND"
            End While
            If Not ended Then Throw New InvalidDataException("PNG ohne IEND: " & path)
            If Not changed Then Return False

            Dim tail = pos
            Return OwnFileWrites.RewriteMetadata(path,
                Sub(destination)
                    destination.Write(bytes, 0, 8)
                    For Each block In blocks
                        If block.Replacement Is Nothing Then
                            destination.Write(bytes, block.Offset, block.Length)
                        Else
                            destination.Write(block.Replacement, 0, block.Replacement.Length)
                        End If
                    Next
                    ' Was hinter dem Ende des Bildes haengt, gehoert auch zum Original.
                    destination.Write(bytes, tail, bytes.Length - tail)
                End Sub)
        End Function

        ''' <summary>Der neue Block (mit Laenge, Kennung und Pruefsumme), eine leere Folge, wenn er
        ''' ganz wegfaellt, oder Nothing, wenn er bleibt, wie er ist.</summary>
        Private Shared Function CleanedPngBlock(chunkType As String, data As Byte(), removal As MetadataRemovalFields,
                                                editXmp As Func(Of IEnumerable(Of XElement), Boolean),
                                                iptcReplacements As Dictionary(Of Integer, List(Of String))) As Byte()
            If chunkType = "eXIf" Then
                Dim exif = CleanedExifBlock(data, removal)
                Return If(exif Is Nothing, Nothing, CreatePngChunk("eXIf", exif))
            End If

            Dim keywordEnd = Array.IndexOf(data, CByte(0))
            If keywordEnd < 0 Then Return Nothing
            Dim keyword = Text.Encoding.Latin1.GetString(data, 0, keywordEnd).Trim()

            If chunkType = "iTXt" AndAlso keyword = PngXmpKeyword Then
                Dim packet = ReadPngXmpPacket(data, 0, data.Length)
                If packet Is Nothing Then Throw New InvalidDataException("XMP-Block nicht lesbar")
                Dim xmp = BuildEditedXmpPacket(packet, createPacket:=False, edit:=Function(descriptions, target) editXmp(descriptions))
                If xmp Is Nothing Then Return Nothing
                ' Schluessel, Null, Kompression aus, Methode 0, leere Sprache, leere Uebersetzung.
                Return CreatePngChunk("iTXt", CombineBytes(Text.Encoding.ASCII.GetBytes(PngXmpKeyword & New String(ChrW(0), 5)), xmp))
            End If

            If keyword.StartsWith("Raw profile type ", StringComparison.OrdinalIgnoreCase) Then
                Dim touchesExif = (removal And (MetadataRemovalFields.Place Or MetadataRemovalFields.Copyright Or MetadataRemovalFields.Keywords)) <> 0
                Dim touchesIptc = iptcReplacements IsNot Nothing AndAlso iptcReplacements.Count > 0
                Dim cleanExif As Func(Of Byte(), Byte()) = Nothing
                Dim cleanIptc As Func(Of Byte(), Byte()) = Nothing
                If touchesExif Then cleanExif = Function(profile) CleanedExifBlock(profile, removal)
                If touchesExif OrElse touchesIptc Then cleanIptc = Function(profile) CleanedIptcProfile(profile, touchesIptc, iptcReplacements)
                Return CleanedRawProfile(chunkType, data, keywordEnd, keyword, cleanExif, cleanIptc, editXmp)
            End If

            ' Ein einfacher Textblock traegt genau eine Angabe und geht deshalb ganz.
            Return If((PngTextField(keyword) And removal) <> 0, Array.Empty(Of Byte)(), Nothing)
        End Function

        ''' <summary>Die Angabe, die ein einfacher PNG-Textblock nach seinem Schluesselwort traegt.
        ''' "exif:..." schreiben aeltere Umwandler neben den eigentlichen EXIF-Block.</summary>
        Private Shared Function PngTextField(keyword As String) As MetadataRemovalFields
            Dim name = keyword.Trim().ToLowerInvariant()
            Select Case name
                Case "copyright", "exif:copyright"
                    Return MetadataRemovalFields.Copyright
                Case "keywords", "exif:winxp-keywords"
                    Return MetadataRemovalFields.Keywords
                Case "title", "author", "description"
                    Return MetadataRemovalFields.Description
                Case Else
                    Return If(name.StartsWith("exif:gps", StringComparison.Ordinal), MetadataRemovalFields.Place, MetadataRemovalFields.None)
            End Select
        End Function

        ''' <summary>Ein "Raw profile": ein ganzes EXIF, IPTC oder XMP als Hexadezimaltext. Es wird
        ''' zerlegt, bereinigt und in derselben Form zurueckgeschrieben. Nothing, wenn die Angabe
        ''' nicht darin steht.</summary>
        ''' <param name="cleanExif">Bereinigt ein EXIF; Nothing, wenn keine Angabe darin stehen kann.</param>
        ''' <param name="cleanIptc">Dasselbe fuer IPTC, nackt oder als Photoshop-Ressourcen.</param>
        Private Shared Function CleanedRawProfile(chunkType As String, data As Byte(), keywordEnd As Integer, keyword As String,
                                                  cleanExif As Func(Of Byte(), Byte()), cleanIptc As Func(Of Byte(), Byte()),
                                                  editXmp As Func(Of IEnumerable(Of XElement), Boolean)) As Byte()
            Dim kind = keyword.Substring("Raw profile type ".Length).Trim().ToLowerInvariant()
            Select Case kind
                Case "exif"
                    If cleanExif Is Nothing Then Return Nothing
                Case "iptc", "8bim"
                    If cleanIptc Is Nothing Then Return Nothing
                Case "app1", "xmp"
                Case Else
                    ' Farbprofil und anderes.
                    Return Nothing
            End Select

            Dim compressed = chunkType = "zTXt"
            If chunkType = "iTXt" Then Throw New InvalidDataException("Raw profile im iTXt-Block")
            Dim bodyStart = keywordEnd + If(compressed, 2, 1)
            If bodyStart > data.Length Then Throw New InvalidDataException("Raw profile abgeschnitten")
            Dim body As Byte() = data.Skip(bodyStart).ToArray()
            If compressed Then body = Inflate(body)

            ' Zeilenumbruch, Name, Laenge in Bytes, dann die Bytes als Hexadezimaltext in Zeilen.
            Dim lines = Text.Encoding.Latin1.GetString(body).Trim().Split({ControlChars.Lf}, 3)
            Dim declared As Integer
            If lines.Length < 3 OrElse Not Integer.TryParse(lines(1).Trim(), declared) Then Throw New InvalidDataException("Raw profile ohne Kopf")
            Dim profile = Convert.FromHexString(String.Concat(lines(2).Where(Function(c) Not Char.IsWhiteSpace(c))))
            If profile.Length <> declared Then Throw New InvalidDataException("Raw profile unvollstaendig")

            Dim cleaned As Byte() = Nothing
            Dim xmpSignature = Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))
            If kind = "iptc" OrElse kind = "8bim" Then
                cleaned = cleanIptc(profile)
            ElseIf kind = "xmp" OrElse StartsWithBytes(profile, 0, xmpSignature) Then
                Dim start = If(StartsWithBytes(profile, 0, xmpSignature), xmpSignature.Length, 0)
                Dim xmp = BuildEditedXmpPacket(profile.Skip(start).ToArray(), createPacket:=False, edit:=Function(descriptions, target) editXmp(descriptions))
                If xmp IsNot Nothing Then cleaned = CombineBytes(profile.Take(start).ToArray(), xmp)
            ElseIf cleanExif IsNot Nothing Then
                cleaned = cleanExif(profile)
            End If
            If cleaned Is Nothing Then Return Nothing

            Dim profileText As New Text.StringBuilder()
            profileText.Append(ControlChars.Lf).Append(lines(0).Trim()).Append(ControlChars.Lf).Append(cleaned.Length.ToString(Globalization.CultureInfo.InvariantCulture).PadLeft(8))
            Dim hex = Convert.ToHexString(cleaned).ToLowerInvariant()
            For i = 0 To hex.Length - 1 Step 72
                profileText.Append(ControlChars.Lf).Append(hex, i, Math.Min(72, hex.Length - i))
            Next
            profileText.Append(ControlChars.Lf)
            Dim newBody = Text.Encoding.ASCII.GetBytes(profileText.ToString())
            If compressed Then newBody = Deflate(newBody)
            Return CreatePngChunk(chunkType, CombineBytes(data.Take(bodyStart).ToArray(), newBody))
        End Function

        ''' <summary>IPTC aus einem "Raw profile": als Photoshop-Ressourcen oder nackt. Nothing, wenn
        ''' nichts zu entfernen war. Traegt der Block daneben ein eigenes EXIF oder XMP, wirft es: das
        ''' wird hier nicht zerlegt und koennte die Angabe enthalten.</summary>
        Private Shared Function CleanedIptcProfile(profile As Byte(), touchesIptc As Boolean,
                                                   replacements As Dictionary(Of Integer, List(Of String))) As Byte()
            If profile.Length = 0 Then Return Nothing
            Dim result As Byte()
            If profile(0) = &H1C Then
                If Not touchesIptc Then Return Nothing
                Dim dataSets As New List(Of IptcDataSet)()
                If Not ParseIptcDataSets(profile, dataSets) Then Throw New InvalidDataException("IPTC-Block nicht zerlegbar")
                If dataSets.RemoveAll(Function(d) d.Record = 2 AndAlso replacements.ContainsKey(d.DataSet)) = 0 Then Return Nothing
                result = SerializeIptcDataSets(dataSets)
            Else
                Dim hasSignature = StartsWithBytes(profile, 0, JpegPhotoshopSignature)
                Dim payload = If(hasSignature, profile, CombineBytes(JpegPhotoshopSignature, profile))
                Dim resources As New List(Of PhotoshopResource)()
                If Not ParsePhotoshopResources(payload, resources) Then Throw New InvalidDataException("Photoshop-Block nicht zerlegbar")
                If resources.Any(Function(r) IsEightBim(r.Signature) AndAlso (r.Id = &H422 OrElse r.Id = &H423 OrElse r.Id = &H424)) Then
                    Throw New InvalidDataException("Photoshop-Block mit eigenem EXIF oder XMP")
                End If
                If Not touchesIptc Then Return Nothing
                result = BuildPhotoshopIptcPayload(payload, replacements)
                If result Is Nothing Then Return Nothing
                If Not hasSignature Then result = result.Skip(JpegPhotoshopSignature.Length).ToArray()
            End If
            Return If(result.SequenceEqual(profile), Nothing, result)
        End Function

        ''' <summary>Der EXIF-Block ohne Koordinate, Copyright und Stichwoerter, soweit sie genannt sind, mit dem
        ''' Vorspann "Exif", falls er einen traegt. Nothing, wenn keine der Angaben darin steht.
        ''' Wirft, wenn sich der Block nicht lesen laesst oder die Angabe danach noch darin steht.</summary>
        Private Shared Function CleanedExifBlock(block As Byte(), removal As MetadataRemovalFields) As Byte()
            Dim removePlace = (removal And MetadataRemovalFields.Place) <> 0
            Dim removeCopyright = (removal And MetadataRemovalFields.Copyright) <> 0
            Dim removeKeywords = (removal And MetadataRemovalFields.Keywords) <> 0
            If Not removePlace AndAlso Not removeCopyright AndAlso Not removeKeywords Then Return Nothing
            Dim tiff = WithoutExifPreamble(block)
            If Not HasReadableIfd0(tiff) Then Throw New InvalidDataException("EXIF-Block nicht lesbar")

            ' Die Entferner melden Nothing fuer "stand nicht drin"; "nicht lesbar" ist schon ausgeschlossen.
            Dim result = tiff
            If removePlace Then result = If(GeotagService.RemoveGpsFromTiff(result), result)
            If removeCopyright Then result = If(CopyrightService.SetCopyrightInTiff(result, ""), result)
            If removeKeywords Then result = If(CopyrightService.RemoveKeywordsFromTiff(result), result)
            Dim directories = New ExifReader().Extract(New MetadataExtractor.IO.ByteArrayReader(result), 0)
            If (removeKeywords AndAlso CopyrightService.HasKeywords(directories)) OrElse
               (removePlace AndAlso directories.OfType(Of GpsDirectory)().Any(Function(d) d.GetGeoLocation() IsNot Nothing)) OrElse
               (removeCopyright AndAlso directories.OfType(Of ExifIfd0Directory)().
                    Any(Function(d) Not String.IsNullOrWhiteSpace(d.GetDescription(ExifDirectoryBase.TagCopyright)))) Then
                Throw New InvalidDataException("Angabe laesst sich nicht aus dem EXIF-Block entfernen")
            End If
            If result Is tiff Then Return Nothing
            Return If(tiff.Length = block.Length, result, CombineBytes(block.Take(block.Length - tiff.Length).ToArray(), result))
        End Function

        ''' <summary>Kopf und erstes Verzeichnis eines TIFF-Blocks liegen ganz im Block und sind so
        ''' gebaut, wie die Entferner es brauchen.</summary>
        Private Shared Function HasReadableIfd0(tiff As Byte()) As Boolean
            If tiff Is Nothing OrElse tiff.Length < 14 Then Return False
            Dim littleEndian = tiff(0) = AscW("I"c) AndAlso tiff(1) = AscW("I"c)
            If Not littleEndian AndAlso Not (tiff(0) = AscW("M"c) AndAlso tiff(1) = AscW("M"c)) Then Return False
            If GeotagService.ReadUInt16(tiff, 2, littleEndian) <> 42 Then Return False
            Dim ifd0 = CLng(GeotagService.ReadUInt32(tiff, 4, littleEndian))
            If ifd0 < 8 OrElse ifd0 + 2 > tiff.Length Then Return False
            Dim entryCount = GeotagService.ReadUInt16(tiff, CInt(ifd0), littleEndian)
            Return entryCount <= GeotagService.MaxIfdEntries AndAlso ifd0 + 2 + entryCount * 12L + 4 <= tiff.Length
        End Function

        Private Shared Function RewriteWebpBlocks(path As String, clean As Func(Of String, Byte(), Byte())) As Boolean
            Dim bytes = File.ReadAllBytes(path)
            Dim chunks = ReadWebpChunks(bytes)
            If chunks.Count = 0 Then Throw New InvalidDataException("WebP-Aufbau nicht lesbar: " & path)
            ' Nur weiter, wenn die Bloecke die ganze Datei abdecken, siehe RewriteWebpXmp.
            If 12L + chunks.Sum(Function(c) 8L + c.Data.Length + (c.Data.Length Mod 2)) <> bytes.Length Then
                Throw New InvalidDataException("WebP-Bloecke decken die Datei nicht ab: " & path)
            End If

            Dim changed = False
            For Each chunk In chunks
                If chunk.Data.Length = 0 OrElse (chunk.Type <> "EXIF" AndAlso chunk.Type <> "XMP ") Then Continue For
                Dim cleaned = clean(chunk.Type, chunk.Data)
                If cleaned Is Nothing Then Continue For
                chunk.Data = cleaned
                changed = True
            Next
            If Not changed Then Return False

            Dim result = BuildWebpFile(chunks)
            Return OwnFileWrites.RewriteMetadata(path, Sub(destination) destination.Write(result, 0, result.Length))
        End Function

    End Class

End Namespace
