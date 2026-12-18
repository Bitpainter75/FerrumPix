Imports System
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Text
Imports System.Xml
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Zeigt Bilder aus Malprogrammen, die ihre Ebenen in einem ZIP-Behaelter ablegen: .ora
    ''' (OpenRaster) und .kra. NUR LESEND: die Anwendung zeigt sie in Galerie, Betrachter und
    ''' Infopanel, oeffnet sie aber nicht im Editor und schreibt sie nie.
    '''
    ''' Gelesen wird das fertig zusammengesetzte Gesamtbild "mergedimage.png", das beide Formate
    ''' in voller Groesse neben den Ebenen ablegen; Ebenen und Mischmodi werden nicht nachgebaut.
    ''' Die Regeln:
    ''' - Erkannt wird nach der Endung; gelesen wird nur, wenn der Eintrag "mimetype" einen der
    '''   beiden Typen nennt ("image/openraster" oder "application/x-krita").
    ''' - Fehlt das Gesamtbild (bei .kra etwa in Dateien aus der automatischen Sicherung), zeigt
    '''   der Betrachter nichts: die kleine Vorschau ("Thumbnails/thumbnail.png" bzw.
    '''   "preview.png", hoechstens 256 Punkte) darf nicht als volles Bild gelten. Nur die Kachel
    '''   nimmt dann die Vorschau, denn sie ist selbst ein verkleinertes Bild.
    ''' - Die Masse kommen aus dem Kopf des Gesamtbilds; fehlt es, aus "stack.xml" (Wurzel
    '''   "image" mit "w" und "h") bzw. "maindoc.xml" (Element "IMAGE" mit "width" und "height").
    ''' - Grenzen gegen praeparierte Archive: Zahl der Eintraege aus dem Zentralverzeichnis VOR dem
    '''   Oeffnen, entpackte Groesse je gelesenem Eintrag (die angegebene Laenge und die wirklich
    '''   gelieferte Menge muessen uebereinstimmen) und Bildflaeche vor dem Decode.
    ''' - Nichts wird entpackt: jeder Eintrag geht in den Speicher, Namen aus dem Archiv werden nie
    '''   zu Pfaden.
    ''' </summary>
    Public NotInheritable Class LayeredArchivePreviewService

        Private Sub New()
        End Sub

        Public Shared ReadOnly Extensions As String() = {".kra", ".ora"}

        Private Const MimeTypeEntry As String = "mimetype"
        Private Const MergedImageEntry As String = "mergedimage.png"
        Private Const StackEntry As String = "stack.xml"
        Private Const MainDocumentEntry As String = "maindoc.xml"

        ''' <summary>Die kleinen Vorschaubilder: zuerst der Ort nach OpenRaster, dann der des
        ''' .kra-Formats.</summary>
        Private Shared ReadOnly PreviewEntries As String() = {"Thumbnails/thumbnail.png", "preview.png"}

        Private Shared ReadOnly AcceptedMimeTypes As String() = {"image/openraster", "application/x-krita"}

        ''' <summary>Mehr Eintraege hat kein Bild mit vielen Ebenen; ein Verzeichnis mit Millionen
        ''' Eintraegen belegte schon beim Oeffnen Gigabyte.</summary>
        Friend Const MaxEntries As Long = 100_000L
        ''' <summary>Entpackte Groesse des Gesamtbilds.</summary>
        Friend Const MaxImageEntryBytes As Long = 1024L * 1024L * 1024L
        ''' <summary>Entpackte Groesse von Vorschau, mimetype und den XML-Beschreibungen.</summary>
        Friend Const MaxSmallEntryBytes As Long = 16L * 1024L * 1024L
        ''' <summary>Bildflaeche vor dem Decode, wie beim JPEG-2000-Leser.</summary>
        Friend Const MaxPixels As Long = 200L * 1000L * 1000L

        Private Shared ReadOnly PngSignature As Byte() = {&H89, &H50, &H4E, &H47, &HD, &HA, &H1A, &HA}

        Public Shared Function IsSupportedLayeredArchive(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim ext = Path.GetExtension(filePath)
            Return Extensions.Any(Function(e) String.Equals(e, ext, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Das Gesamtbild in voller Groesse (Besitz beim Aufrufer) oder Nothing, auch wenn
        ''' die Datei nur eine kleine Vorschau traegt.</summary>
        Public Shared Function TryDecode(filePath As String) As SKBitmap
            Try
                Using zip = OpenArchive(filePath)
                    If zip Is Nothing Then Return Nothing
                    Return DecodePngEntry(zip.GetEntry(MergedImageEntry), MaxImageEntryBytes)
                End Using
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return Nothing
            End Try
        End Function

        ''' <summary>Das Bild fuer die Kachel: das Gesamtbild, und nur wenn die Datei keines traegt,
        ''' die kleine Vorschau. Ein beschaedigtes Gesamtbild faellt NICHT auf die Vorschau
        ''' zurueck; die Kachel bleibt dann leer wie der Betrachter.</summary>
        Public Shared Function TryDecodeForTile(filePath As String) As SKBitmap
            Try
                Using zip = OpenArchive(filePath)
                    If zip Is Nothing Then Return Nothing
                    Dim merged = zip.GetEntry(MergedImageEntry)
                    If merged IsNot Nothing Then Return DecodePngEntry(merged, MaxImageEntryBytes)
                    For Each name In PreviewEntries
                        Dim preview = DecodePngEntry(zip.GetEntry(name), MaxSmallEntryBytes)
                        If preview IsNot Nothing Then Return preview
                    Next
                    Return Nothing
                End Using
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return Nothing
            End Try
        End Function

        ''' <summary>Das Gesamtbild als PNG-Strom (Position 0) oder Nothing; mit
        ''' <paramref name="forTile"/> wie <see cref="TryDecodeForTile"/>.</summary>
        Public Shared Function ExtractPreview(filePath As String, Optional forTile As Boolean = False) As MemoryStream
            Using bitmap = If(forTile, TryDecodeForTile(filePath), TryDecode(filePath))
                If bitmap Is Nothing Then Return Nothing
                Return PngEncoder.EncodeToStream(bitmap, PngPurpose.Transient)
            End Using
        End Function

        ''' <summary>Breite und Hoehe des Bildes, ohne es zu dekodieren, oder (0,0). Aus dem Kopf
        ''' des Gesamtbilds, sonst aus der Beschreibung des Dokuments.</summary>
        Public Shared Function TryGetSize(filePath As String) As (Width As Integer, Height As Integer)
            Try
                Using zip = OpenArchive(filePath)
                    If zip Is Nothing Then Return (0, 0)
                    Dim merged = zip.GetEntry(MergedImageEntry)
                    If merged IsNot Nothing Then
                        Return ReadPngSize(merged)
                    End If
                    Dim stack = ReadDocumentSize(zip.GetEntry(StackEntry), "image", "w", "h")
                    If stack.Width > 0 AndAlso stack.Height > 0 Then Return stack
                    Return ReadDocumentSize(zip.GetEntry(MainDocumentEntry), "IMAGE", "width", "height")
                End Using
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return (0, 0)
            End Try
        End Function

        ''' <summary>Oeffnet das Archiv nur zum Lesen, wenn das Zentralverzeichnis nicht zu viele
        ''' Eintraege nennt und der Eintrag "mimetype" einen der beiden Typen traegt; sonst
        ''' Nothing.</summary>
        Private Shared Function OpenArchive(filePath As String) As ZipArchive
            If Not IsSupportedLayeredArchive(filePath) OrElse Not File.Exists(filePath) Then Return Nothing
            Dim stream As FileStream = File.OpenRead(filePath)
            Dim zip As ZipArchive = Nothing
            Try
                Dim entries = CountDirectoryEntries(stream)
                If entries <= 0 OrElse entries > MaxEntries Then Return Nothing
                stream.Position = 0
                zip = New ZipArchive(stream, ZipArchiveMode.Read, leaveOpen:=False)
                Dim mime = ReadEntryBounded(zip.GetEntry(MimeTypeEntry), 256)
                If mime Is Nothing Then Return Nothing
                Dim text = Encoding.ASCII.GetString(mime).Trim()
                If Not AcceptedMimeTypes.Contains(text, StringComparer.Ordinal) Then Return Nothing
                Dim accepted = zip
                zip = Nothing
                stream = Nothing
                Return accepted
            Finally
                zip?.Dispose()
                stream?.Dispose()
            End Try
        End Function

        ''' <summary>Die Zahl der Eintraege laut Ende des Zentralverzeichnisses (auch ZIP64), oder
        ''' -1, wenn es sich nicht finden laesst. Gelesen werden nur die letzten 64 KB der Datei.</summary>
        Friend Shared Function CountDirectoryEntries(stream As Stream) As Long
            Const EndRecordSize As Integer = 22
            Const MaxCommentBytes As Integer = 65535
            Dim length = stream.Length
            If length < EndRecordSize Then Return -1
            Dim tailLength = CInt(Math.Min(length, CLng(EndRecordSize + MaxCommentBytes)))
            Dim tail(tailLength - 1) As Byte
            stream.Position = length - tailLength
            If Not ReadFully(stream, tail, tailLength) Then Return -1
            For i = tailLength - EndRecordSize To 0 Step -1
                If tail(i) <> &H50 OrElse tail(i + 1) <> &H4B OrElse tail(i + 2) <> 5 OrElse tail(i + 3) <> 6 Then Continue For
                Dim total As Long = BitConverter.ToUInt16(tail, i + 10)
                If total <> &HFFFF Then Return total
                ' ZIP64: der Verweis steht 20 Byte vor dem Ende-Satz und nennt die Lage des
                ' ZIP64-Ende-Satzes, dort die Gesamtzahl ab Byte 32.
                Dim locator = i - 20
                If locator < 0 OrElse BitConverter.ToUInt32(tail, locator) <> &H7064B50UI Then Return -1
                Dim recordOffset = BitConverter.ToUInt64(tail, locator + 8)
                If length < 56 OrElse recordOffset > CULng(length - 56) Then Return -1
                Dim record(55) As Byte
                stream.Position = CLng(recordOffset)
                If Not ReadFully(stream, record, record.Length) Then Return -1
                If BitConverter.ToUInt32(record, 0) <> &H6064B50UI Then Return -1
                Dim total64 = BitConverter.ToUInt64(record, 32)
                Return If(total64 > CULng(Long.MaxValue), Long.MaxValue, CLng(total64))
            Next
            Return -1
        End Function

        Private Shared Function ReadFully(stream As Stream, buffer As Byte(), count As Integer) As Boolean
            Dim offset = 0
            While offset < count
                Dim n = stream.Read(buffer, offset, count - offset)
                If n <= 0 Then Return False
                offset += n
            End While
            Return True
        End Function

        ''' <summary>Der entpackte Inhalt eines Eintrags oder Nothing: wenn er fehlt, groesser als
        ''' <paramref name="limit"/> angegeben ist oder beim Entpacken eine andere Menge liefert
        ''' als angegeben. Mehr als die Angabe wird nie gelesen.</summary>
        Friend Shared Function ReadEntryBounded(entry As ZipArchiveEntry, limit As Long) As Byte()
            If entry Is Nothing Then Return Nothing
            Dim declared = entry.Length
            If declared <= 0 OrElse declared > limit OrElse declared > Integer.MaxValue Then Return Nothing
            Dim data(CInt(declared) - 1) As Byte
            Using source = entry.Open()
                If Not ReadFully(source, data, data.Length) Then Return Nothing
                Dim probe(0) As Byte
                If source.Read(probe, 0, 1) > 0 Then Return Nothing
            End Using
            Return data
        End Function

        ''' <summary>Breite und Hoehe aus dem IHDR eines PNG-Eintrags, ohne ihn ganz zu entpacken.</summary>
        Private Shared Function ReadPngSize(entry As ZipArchiveEntry) As (Width As Integer, Height As Integer)
            If entry Is Nothing OrElse entry.Length < 24 Then Return (0, 0)
            Dim head(23) As Byte
            Using source = entry.Open()
                If Not ReadFully(source, head, head.Length) Then Return (0, 0)
            End Using
            Return PngHeaderSize(head)
        End Function

        ''' <summary>Breite und Hoehe aus Signatur und IHDR, oder (0,0).</summary>
        Friend Shared Function PngHeaderSize(data As Byte()) As (Width As Integer, Height As Integer)
            If data Is Nothing OrElse data.Length < 24 Then Return (0, 0)
            For i = 0 To PngSignature.Length - 1
                If data(i) <> PngSignature(i) Then Return (0, 0)
            Next
            If data(12) <> &H49 OrElse data(13) <> &H48 OrElse data(14) <> &H44 OrElse data(15) <> &H52 Then Return (0, 0)
            Dim width = (CLng(data(16)) << 24) Or (CLng(data(17)) << 16) Or (CLng(data(18)) << 8) Or CLng(data(19))
            Dim height = (CLng(data(20)) << 24) Or (CLng(data(21)) << 16) Or (CLng(data(22)) << 8) Or CLng(data(23))
            If width <= 0 OrElse height <= 0 OrElse width > Integer.MaxValue OrElse height > Integer.MaxValue Then Return (0, 0)
            Return (CInt(width), CInt(height))
        End Function

        ''' <summary>Ein PNG-Eintrag als Bgra8888 mit geradlinigem Alpha (deckend bleibt deckend)
        ''' nach sRGB, wie die anderen eigenen Leser es an ForeignImageDecoder geben; oder Nothing.
        ''' Die Flaeche wird am Kopf geprueft, bevor dekodiert wird.</summary>
        Private Shared Function DecodePngEntry(entry As ZipArchiveEntry, limit As Long) As SKBitmap
            Return DecodeWholePng(ReadEntryBounded(entry, limit), MaxPixels)
        End Function

        ''' <summary>Die Bytes eines PNG als Bitmap in derselben Form, oder Nothing: auch, wenn es
        ''' mehr Bildpunkte nennt als <paramref name="maxPixelCount"/> oder abgeschnitten ist. Auch
        ''' fuer <see cref="AffinityPreviewService"/>.</summary>
        Friend Shared Function DecodeWholePng(bytes As Byte(), maxPixelCount As Long) As SKBitmap
            If bytes Is Nothing Then Return Nothing
            Dim size = PngHeaderSize(bytes)
            If size.Width <= 0 OrElse size.Height <= 0 OrElse CLng(size.Width) * size.Height > maxPixelCount Then Return Nothing
            Using data = SKData.CreateCopy(bytes)
                Using codec = SKCodec.Create(data)
                    If codec Is Nothing OrElse codec.EncodedFormat <> SKEncodedImageFormat.Png Then Return Nothing
                    If codec.Info.Width <> size.Width OrElse codec.Info.Height <> size.Height Then Return Nothing
                    Dim alpha = If(codec.Info.AlphaType = SKAlphaType.Opaque, SKAlphaType.Opaque, SKAlphaType.Unpremul)
                    Dim info = New SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, alpha, codec.Info.ColorSpace)
                    Dim decoded = New SKBitmap(info)
                    ' Nur ein vollstaendiger Decode: ein abgeschnittenes Bild waere sonst unten leer
                    ' und stuende trotzdem als das ganze da.
                    If codec.GetPixels(info, decoded.GetPixels()) <> SKCodecResult.Success Then
                        decoded.Dispose()
                        Return Nothing
                    End If
                    ' Ein eingebettetes Profil nach sRGB, wie bei einem gewoehnlichen PNG.
                    Dim managed = ColorManagementService.ToSrgb(decoded)
                    If Not Object.ReferenceEquals(managed, decoded) Then decoded.Dispose()
                    Return managed
                End Using
            End Using
        End Function

        ''' <summary>Breite und Hoehe aus dem ersten Element <paramref name="elementName"/> einer
        ''' XML-Beschreibung im Archiv, oder (0,0). "maindoc.xml" beginnt mit einer DOCTYPE-Zeile
        ''' samt Adresse der DTD; sie wird uebergangen, nie geladen (Ignore statt Prohibit, das an
        ''' dieser Zeile abbraeche).</summary>
        Private Shared Function ReadDocumentSize(entry As ZipArchiveEntry, elementName As String,
                                                 widthAttribute As String, heightAttribute As String) As (Width As Integer, Height As Integer)
            Dim bytes = ReadEntryBounded(entry, MaxSmallEntryBytes)
            If bytes Is Nothing Then Return (0, 0)
            Dim settings As New XmlReaderSettings With {
                .DtdProcessing = DtdProcessing.Ignore,
                .XmlResolver = Nothing,
                .MaxCharactersInDocument = MaxSmallEntryBytes,
                .IgnoreComments = True
            }
            Using reader = XmlReader.Create(New MemoryStream(bytes, writable:=False), settings)
                While reader.Read()
                    If reader.NodeType <> XmlNodeType.Element OrElse Not String.Equals(reader.LocalName, elementName, StringComparison.Ordinal) Then Continue While
                    Dim width As Integer
                    Dim height As Integer
                    If Integer.TryParse(reader.GetAttribute(widthAttribute), Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture, width) AndAlso
                       Integer.TryParse(reader.GetAttribute(heightAttribute), Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture, height) AndAlso
                       width > 0 AndAlso height > 0 Then
                        Return (width, height)
                    End If
                    Return (0, 0)
                End While
            End Using
            Return (0, 0)
        End Function

    End Class

End Namespace
