Imports System
Imports System.Buffers.Binary
Imports System.IO
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Liest aus Dateien von Affinity (.afphoto, .afdesign, .afpub und das gemeinsame .af) das
    ''' eingebettete Vorschaubild. NUR LESEND: die Dateien werden nie geschrieben.
    '''
    ''' DIE VORSCHAU IST NICHT DAS DOKUMENT. Das Programm legt sie mit einer festen langen Kante ab
    ''' (meist 512, gesehen auch 1024 Bildpunkte), gleich wie gross das Dokument ist: ein Dokument
    ''' mit 64 x 64 traegt ebenso 512 x 512 wie eines mit 5000 x 2500. Daraus folgt:
    ''' - Kachel, Betrachter und Schnellvorschau zeigen sie, der Betrachter nennt sie beim Namen.
    ''' - Die Datei steht NICHT in <see cref="ForeignImageDecoder"/>, und ImageProcessor bekommt
    '''   aus ihr kein Bild: Druck, Collage, Export und Stapel gaeben sonst unbemerkt die kleine
    '''   Vorschau als volles Bild aus. Dieselbe Regel gilt bei .kra und .ora ohne Gesamtbild.
    ''' - Der Editor oeffnet das Dokument mit seinen Ebenen (<see cref="AffinityImportService"/>). Nur
    '''   wo das nicht sicher geht, der Anwender es so waehlt oder beim Blaettern arbeitet er auf
    '''   einer herausgelegten Kopie der Vorschau (<see cref="TryExtractToTempFile"/>). Ein
    '''   gespeichertes .fpx traegt dann dieses Bild als Grundbild und nicht die Affinity-Datei.
    ''' - Masse nennt der Leser keine (<see cref="TryGetPreviewSize"/> ist nur fuer die Anzeige):
    '''   die des Dokuments stehen im gepackten Dokumentbaum, und den liest nur der Import.
    '''
    ''' Der Aufbau, belegt an 66 Dateien (Fassungen 9 bis 12), alles little endian:
    '''   0   4  Kennung 00 FF 4B 41
    '''   4   2  Formatfassung; 6 2 Schalter
    '''   8   4  Art, "nsrP" fuer ein Dokument
    '''  12   4  "#Inf"
    '''  16   8  Lage des juengsten Verzeichnisses; 24 8 Lage der Vorschau; 32 16 anderes
    '''  48   8  Zeitpunkt des Speicherns
    ''' Das Verzeichnis beginnt mit "#FAT", "#FT2", "#FT3" oder "#FT4" (4), der Lage des vorigen (8),
    ''' dem Zeitpunkt (8) und der Lage der Vorschau (8). Die Vorschau ist FF FF FF FF "Thmb" (8),
    ''' Fassung 1 (4), Laenge des Rests (4), 29 (8), Laenge des PNG (4), 1 (1), dann das PNG.
    '''
    ''' ZEITPUNKT UND LAGE STEHEN ZWEIMAL, im Kopf und im Verzeichnis. Nur wenn beides
    ''' uebereinstimmt, gehoert die Vorschau zum gespeicherten Stand; sonst gibt es keine. Gesucht
    ''' wird nie nach einem Bild irgendwo in der Datei: dort liegen auch eingesetzte Fotos und
    ''' aeltere Staende. Ohne die Vorschau (sie laesst sich im Programm abschalten) zeigt die Lage
    ''' auf das Dateiende. Eine Formatfassung, die hier niemand geprueft hat, gilt als nicht lesbar.
    ''' </summary>
    Public NotInheritable Class AffinityPreviewService

        Private Sub New()
        End Sub

        Public Shared ReadOnly Extensions As String() = {".afphoto", ".af", ".afdesign", ".afpub"}

        Private Const HeaderSize As Integer = 56
        Private Const DirectoryHeadSize As Integer = 28
        Private Const PreviewHeadSize As Integer = 29
        Private Const FileSignature As UInteger = &H414BFF00UI
        Private Const DocumentKind As UInteger = &H5072736EUI
        Private Const InfoTag As UInteger = &H666E4923UI
        Private Const PreviewTag As UInteger = &H626D6854UI
        ''' <summary>"#FAT", "#FT2", "#FT3", "#FT4".</summary>
        Private Shared ReadOnly DirectoryTags As UInteger() = {&H54414623UI, &H32544623UI, &H33544623UI, &H34544623UI}
        Private Const MinVersion As Integer = 9
        Private Const MaxVersion As Integer = 12

        ''' <summary>Gesehen sind hoechstens 0,5 MB. Mehr ist keine Vorschau.</summary>
        Friend Const MaxPreviewBytes As Integer = 64 * 1024 * 1024
        ''' <summary>Lange Kante, geprueft am Kopf des PNG vor dem Decode.</summary>
        Friend Const MaxPreviewEdge As Integer = 8192

        Public Shared Function IsSupportedAffinity(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim ext = Path.GetExtension(filePath)
            Return Extensions.Any(Function(e) String.Equals(e, ext, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Die Vorschau als Bitmap (Besitz beim Aufrufer) oder Nothing.</summary>
        Public Shared Function TryDecode(filePath As String) As SKBitmap
            Try
                Return LayeredArchivePreviewService.DecodeWholePng(ReadPreviewPng(filePath), CLng(MaxPreviewEdge) * MaxPreviewEdge)
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Vorschau als PNG-Strom (Position 0) oder Nothing. Nur das PNG aus der Datei,
        ''' nicht neu gepackt.</summary>
        Public Shared Function ExtractPreview(filePath As String) As MemoryStream
            Try
                Dim png = ReadPreviewPng(filePath)
                Return If(png Is Nothing, Nothing, New MemoryStream(png, writable:=False))
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return Nothing
            End Try
        End Function

        ''' <summary>Breite und Hoehe der VORSCHAU, nie des Dokuments, oder (0,0).</summary>
        Public Shared Function TryGetPreviewSize(filePath As String) As (Width As Integer, Height As Integer)
            Try
                Return LayeredArchivePreviewService.PngHeaderSize(ReadPreviewPng(filePath))
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                Return (0, 0)
            End Try
        End Function

        ''' <summary>Legt die Vorschau als PNG in einen eigenen neuen Temp-Ordner: das Grundbild, auf
        ''' dem der Editor arbeitet, wie bei einer Photoshop-Datei mit Ebenen. Der Ordner gehoert dem
        ''' Aufrufer. Leere Angaben, wenn es keine lesbare Vorschau gibt.</summary>
        Public Shared Function TryExtractToTempFile(filePath As String) As (BaseImagePath As String, TempDir As String, Width As Integer, Height As Integer)
            Dim tempDir = ""
            Try
                ' Ganz dekodieren und nicht nur den Kopf lesen: ein abgeschnittenes PNG soll hier
                ' auffallen und nicht erst als halbes Bild auf der Buehne.
                Dim png = ReadPreviewPng(filePath)
                Using decoded = LayeredArchivePreviewService.DecodeWholePng(png, CLng(MaxPreviewEdge) * MaxPreviewEdge)
                    If decoded Is Nothing Then Return ("", "", 0, 0)
                    tempDir = Path.Combine(Path.GetTempPath(), "FerrumPix", "affinity", Guid.NewGuid().ToString("N"))
                    Directory.CreateDirectory(tempDir)
                    Dim target = Path.Combine(tempDir, "preview.png")
                    File.WriteAllBytes(target, png)
                    Return (target, tempDir, decoded.Width, decoded.Height)
                End Using
            Catch ex As Exception When TypeOf ex IsNot OutOfMemoryException
                DiagnosticLogService.LogException("Affinity.ExtractPreview", ex)
                If tempDir.Length > 0 Then
                    Try
                        Directory.Delete(tempDir, True)
                    Catch
                    End Try
                End If
                Return ("", "", 0, 0)
            End Try
        End Function

        ''' <summary>Die Bytes des PNG oder Nothing. Jede Lage und Laenge wird gegen die Datei
        ''' geprueft, bevor gelesen wird; verglichen wird ohne Vorzeichen, denn eine beschaedigte
        ''' Datei nennt Lagen ueber 2^63.</summary>
        Private Shared Function ReadPreviewPng(filePath As String) As Byte()
            If Not IsSupportedAffinity(filePath) OrElse Not File.Exists(filePath) Then Return Nothing
            Using stream As New FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete)
                Dim length = CULng(stream.Length)
                Dim header(HeaderSize - 1) As Byte
                If Not ReadAt(stream, 0UL, length, header) Then Return Nothing
                If BinaryPrimitives.ReadUInt32LittleEndian(header) <> FileSignature Then Return Nothing
                Dim version = BitConverter.ToUInt16(header, 4)
                If version < MinVersion OrElse version > MaxVersion Then Return Nothing
                If ReadUInt32(header, 8) <> DocumentKind OrElse ReadUInt32(header, 12) <> InfoTag Then Return Nothing
                Dim directoryOffset = ReadUInt64(header, 16)
                Dim previewOffset = ReadUInt64(header, 24)
                Dim savedAt = ReadUInt64(header, 48)

                Dim directoryHead(DirectoryHeadSize - 1) As Byte
                If Not ReadAt(stream, directoryOffset, length, directoryHead) Then Return Nothing
                If Not DirectoryTags.Contains(ReadUInt32(directoryHead, 0)) Then Return Nothing
                If ReadUInt64(directoryHead, 12) <> savedAt OrElse ReadUInt64(directoryHead, 20) <> previewOffset Then Return Nothing

                Dim previewHead(PreviewHeadSize - 1) As Byte
                If Not ReadAt(stream, previewOffset, length, previewHead) Then Return Nothing
                If ReadUInt32(previewHead, 0) <> UInteger.MaxValue OrElse ReadUInt32(previewHead, 4) <> PreviewTag Then Return Nothing
                Dim remaining = ReadUInt32(previewHead, 12)
                Dim size = ReadUInt32(previewHead, 24)
                If ReadUInt32(previewHead, 8) <> 1UI OrElse ReadUInt64(previewHead, 16) <> 29UL OrElse previewHead(28) <> 1 Then Return Nothing
                If size = 0UI OrElse size > CUInt(MaxPreviewBytes) OrElse remaining <> size + 13UI Then Return Nothing
                ' Erst gegen das Dateiende, dann anlegen: eine kleine Datei darf keine 64 MB kosten.
                Dim start = previewOffset + CULng(PreviewHeadSize)
                If length - start < size Then Return Nothing
                Dim png(CInt(size) - 1) As Byte
                Return If(ReadAt(stream, start, length, png), png, Nothing)
            End Using
        End Function

        ''' <summary>Fuellt den Puffer ab dieser Lage; False, wenn er nicht ganz in die Datei passt.</summary>
        Private Shared Function ReadAt(stream As Stream, offset As ULong, length As ULong, buffer As Byte()) As Boolean
            If offset > length OrElse length - offset < CULng(buffer.Length) Then Return False
            stream.Position = CLng(offset)
            Return stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream:=False) = buffer.Length
        End Function

        Private Shared Function ReadUInt32(data As Byte(), offset As Integer) As UInteger
            Return BitConverter.ToUInt32(data, offset)
        End Function

        Private Shared Function ReadUInt64(data As Byte(), offset As Integer) As ULong
            Return BitConverter.ToUInt64(data, offset)
        End Function

    End Class

End Namespace
