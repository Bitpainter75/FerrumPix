Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text

Namespace Services

    ''' <summary>
    ''' Was hinter dem Hauptbild eines JPEG haengt: das Verzeichnis der Zusatzbilder (MPF,
    ''' Multi-Picture Format, ein APP2) und die Gain Map, die Telefone darueber ablegen.
    '''
    ''' ZWEI AUFGABEN. Erstens der Schutz: wer ein JPEG neu kodiert, schreibt nur das Hauptbild, die
    ''' Gain Map waere still weg. Die Speicherwege fragen deshalb hier nach
    ''' (<see cref="LosesAttachment"/>), zusammen mit der Frage nach dem Film eines Motion Photos
    ''' (<see cref="MotionPhotoService"/>): die Bearbeitung so einer Datei geht ins Rezept daneben.
    ''' Dieselbe Frage beantwortet, ob ein HEIF, AVIF oder JPEG XL mit PQ oder HLG kommt
    ''' (<see cref="HdrStillToneMapping"/>): geschrieben wird immer SDR, der HDR-Umfang waere ebenso weg.
    ''' Und ob eine dieser Dateien eine eigene Gain Map traegt (<see cref="HeifExifReader.HasGainMap"/>,
    ''' <see cref="JxlDecodeService.HasGainMap"/>).
    ''' Zweitens das Nachfuehren: wer nur die Metadaten im Kopf neu schreibt, verschiebt alles
    ''' dahinter, und das Verzeichnis muss die neuen Zahlen nennen (<see cref="PatchDirectory"/>).
    ''' Ein schon vorher falsches wird dabei berichtigt, aber nie ein Schreiben nur dafuer angestossen.
    '''
    ''' EIN VERZEICHNIS ALLEIN SCHUETZT NICHT. Viele Kameras haengen eine groessere Vorschau an; sie
    ''' laesst sich aus dem Bild neu rechnen. Geschuetzt ist nur, wo ein Zusatzbild selbst sagt, dass
    ''' es eine Gain Map ist: mit der Kennung nach ISO 21496-1 oder dem Namensraum hdr-gain-map im
    ''' XMP. Was das Hauptbild darueber behauptet, zaehlt nicht.
    '''
    ''' Gelesen werden nur die Koepfe der Bilder; allein bei einem falschen Verzeichnis geht es, zum
    ''' Berichtigen und fuer die Suche nach der Gain Map, auch durch die
    ''' Bilddaten. Keine Datei wird dabei veraendert, und eine unlesbare ergibt "kein Verzeichnis",
    ''' nie eine Ausnahme.
    ''' </summary>
    Public NotInheritable Class JpegAttachmentService

        Private Sub New()
        End Sub

        Private Shared ReadOnly DirectorySignature As Byte() = Encoding.ASCII.GetBytes("MPF" & ChrW(0))
        Private Shared ReadOnly XmpSignature As Byte() = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))
        Private Shared ReadOnly IsoGainMapSignature As Byte() = Encoding.ASCII.GetBytes("urn:iso:std:iso:ts:21496:-1" & ChrW(0))
        Private Const GainMapNamespace As String = "http://ns.adobe.com/hdr-gain-map/1.0/"

        ''' <summary>Wo im Segment der TIFF-Kopf beginnt: hinter Marke, Laenge und Kennung. Ab hier
        ''' zaehlen die Versaetze des Verzeichnisses.</summary>
        Private Const TiffStart As Integer = 8

        Private Const EntryLength As Integer = 16

        ''' <summary>Mehr Segmente hat kein Kopf. Die Grenze haelt eine kaputte Datei davon ab, hier
        ''' Arbeit zu machen.</summary>
        Private Const MaximumSegments As Integer = 2000

        ''' <summary>Ein Bild aus dem Verzeichnis. <see cref="EntryStart"/> ist die Lage seines
        ''' Eintrags im Segment, <see cref="Offset"/> steht so in der Datei (0 beim Hauptbild).</summary>
        Private Structure DirectoryImage
            Public EntryStart As Integer
            Public Length As Long
            Public Offset As Long
        End Structure

        Private NotInheritable Class ImageDirectory
            ''' Das ganze Segment, samt Marke und Laenge.
            Public Segment As Byte()
            Public SegmentOffset As Long
            Public LittleEndian As Boolean
            Public Images As New List(Of DirectoryImage)()
            ''' Wo der Bildstrom des Hauptbilds beginnt (SOS).
            Public HeaderEnd As Long

            ''' <summary>Wo ein Zusatzbild in der Datei beginnt.</summary>
            Public Function PositionOf(image As DirectoryImage) As Long
                Return SegmentOffset + TiffStart + image.Offset
            End Function
        End Class

        ' ── Den Kopf durchgehen ───────────────────────────────────────────────────

        ''' <summary>Geht die Segmente eines JPEG ab <paramref name="start"/> durch und ruft
        ''' <paramref name="visit"/> mit Marke, Lage und ganzer Laenge; der Strom steht dabei hinter
        ''' der Laengenangabe. False aus <paramref name="visit"/> beendet den Durchlauf. Liefert die
        ''' Lage des Bildstroms (SOS), sonst -1.</summary>
        Private Shared Function WalkHeader(stream As Stream, start As Long, visit As Func(Of Integer, Long, Integer, Boolean)) As Long
            If start < 0 OrElse start > stream.Length - 4 Then Return -1
            stream.Seek(start, SeekOrigin.Begin)
            If stream.ReadByte() <> &HFF OrElse stream.ReadByte() <> &HD8 Then Return -1
            Dim position = start + 2
            For i = 1 To MaximumSegments
                stream.Seek(position, SeekOrigin.Begin)
                If stream.ReadByte() <> &HFF Then Return -1
                Dim marker = stream.ReadByte()
                If marker = &HDA Then Return position
                If marker < 0 OrElse marker = &HD9 Then Return -1
                If marker = &HFF Then
                    ' Ein Fuellbyte vor der Marke.
                    position += 1
                    Continue For
                End If
                If marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then
                    position += 2
                    Continue For
                End If
                Dim high = stream.ReadByte()
                Dim low = stream.ReadByte()
                If high < 0 OrElse low < 0 Then Return -1
                Dim total = ((high << 8) Or low) + 2
                If total < 4 OrElse position + total > stream.Length Then Return -1
                If Not visit(marker, position, total) Then Return -1
                position += total
            Next
            Return -1
        End Function

        ''' <summary>Der Inhalt eines Segments, wenn er mit der Kennung beginnt, sonst Nothing. Der
        ''' Strom steht hinter der Laengenangabe.</summary>
        Private Shared Function ReadPayload(stream As Stream, segmentLength As Integer, signature As Byte()) As Byte()
            Dim length = segmentLength - 4
            If length < signature.Length Then Return Nothing
            Dim payload(length - 1) As Byte
            stream.ReadExactly(payload, 0, signature.Length)
            For i = 0 To signature.Length - 1
                If payload(i) <> signature(i) Then Return Nothing
            Next
            stream.ReadExactly(payload, signature.Length, length - signature.Length)
            Return payload
        End Function

        ' ── Das Verzeichnis lesen ─────────────────────────────────────────────────

        ''' <summary>Das Verzeichnis der Zusatzbilder, oder Nothing: keines da, nicht lesbar oder
        ''' mehr als eines.</summary>
        Private Shared Function ReadDirectory(stream As Stream) As ImageDirectory
            Dim found As New List(Of ImageDirectory)()
            Dim headerEnd = WalkHeader(stream, 0,
                Function(marker, offset, total)
                    If marker <> &HE2 Then Return True
                    Dim payload = ReadPayload(stream, total, DirectorySignature)
                    If payload Is Nothing Then Return True
                    Dim segment(total - 1) As Byte
                    segment(0) = &HFF
                    segment(1) = &HE2
                    segment(2) = CByte(((total - 2) >> 8) And &HFF)
                    segment(3) = CByte((total - 2) And &HFF)
                    Buffer.BlockCopy(payload, 0, segment, 4, payload.Length)
                    found.Add(New ImageDirectory With {.Segment = segment, .SegmentOffset = offset})
                    Return True
                End Function)
            If headerEnd < 0 OrElse found.Count <> 1 Then Return Nothing
            found(0).HeaderEnd = headerEnd
            Return If(ParseDirectory(found(0)), found(0), Nothing)
        End Function

        ''' <summary>Liest die Eintraege aus dem Segment: ein TIFF-Block, dessen erstes Verzeichnis
        ''' unter 0xB002 je Bild 16 Byte fuehrt (Art, Laenge, Versatz, zwei Verweise).</summary>
        Private Shared Function ParseDirectory(directory As ImageDirectory) As Boolean
            Dim data = directory.Segment
            If data.Length < TiffStart + 10 Then Return False
            directory.LittleEndian = data(TiffStart) = AscW("I"c) AndAlso data(TiffStart + 1) = AscW("I"c)
            If Not directory.LittleEndian AndAlso Not (data(TiffStart) = AscW("M"c) AndAlso data(TiffStart + 1) = AscW("M"c)) Then Return False
            Dim little = directory.LittleEndian
            If ReadUInt16(data, TiffStart + 2, little) <> 42 Then Return False
            Dim ifd = TiffStart + ReadUInt32(data, TiffStart + 4, little)
            If ifd + 2 > data.Length Then Return False
            Dim count = ReadUInt16(data, CInt(ifd), little)
            If ifd + 2 + count * 12L > data.Length Then Return False
            For i = 0 To count - 1
                Dim field = CInt(ifd) + 2 + i * 12
                If ReadUInt16(data, field, little) <> &HB002 Then Continue For
                Dim size = ReadUInt32(data, field + 4, little)
                Dim start = TiffStart + ReadUInt32(data, field + 8, little)
                If ReadUInt16(data, field + 2, little) <> 7 OrElse size < EntryLength OrElse size Mod EntryLength <> 0 OrElse
                   start + size > data.Length Then Return False
                For entry = CInt(start) To CInt(start + size) - EntryLength Step EntryLength
                    directory.Images.Add(New DirectoryImage With {
                        .EntryStart = entry,
                        .Length = ReadUInt32(data, entry + 4, little),
                        .Offset = ReadUInt32(data, entry + 8, little)})
                Next
                Return True
            Next
            Return False
        End Function

        ' ── Der Schutz der Gain Map ───────────────────────────────────────────────

        Private Structure CachedAnswer
            Public Length As Long
            Public WriteTicks As Long
            Public HasGainMap As Boolean
            ''' Das Verzeichnis zeigt ins Leere, und es wurde noch nicht gesucht; bei HEIF, AVIF und
            ''' JPEG XL: die Datei wurde noch nicht gelesen.
            Public NeedsSearch As Boolean
        End Structure

        ' Gemerkt je Pfad mit Laenge und Aenderungszeit, wie bei MotionPhotoService: der Knopf
        ' "Speichern" fragt bei jeder Aenderung.
        Private Shared ReadOnly _answers As New ConcurrentDictionary(Of String, CachedAnswer)(StringComparer.Ordinal)
        Private Const MaximumAnswers As Integer = 4096

        ''' <summary>Ginge beim Neukodieren dieser Datei etwas verloren, das wir nicht schreiben: der Film
        ''' eines Motion Photos, eine Gain Map oder der HDR-Umfang eines Bildes mit PQ oder HLG? Die Frage der Speicherwege. Nach dem Film
        ''' antwortet zuerst der Katalog (<see cref="MotionPhotoService.HasVideo"/>), nach der Gain
        ''' Map immer die Datei; ueber viele Dateien deshalb im Hintergrund fragen.</summary>
        ''' <param name="search">Siehe <see cref="HasGainMap(String, Boolean)"/>.</param>
        Public Shared Function LosesAttachment(path As String, Optional search As Boolean = False) As Boolean
            Return MotionPhotoService.HasVideo(path) OrElse HasGainMap(path, search) OrElse HdrStillToneMapping.IsHdrStill(path, search)
        End Function

        ''' <summary>Dieselbe Frage, auch nach dem Film an der Datei selbst beantwortet, und die Gain
        ''' Map notfalls gesucht. Fuer die letzte Sperre vor dem Ueberschreiben; im Hintergrund rufen.</summary>
        Public Shared Function LosesAttachmentInFile(path As String) As Boolean
            Return MotionPhotoService.HasVideoInFile(path) OrElse HasGainMap(path, search:=True) OrElse HdrStillToneMapping.IsHdrStill(path)
        End Function

        ''' <summary>Haengt an diesem JPEG eine Gain Map, oder traegt dieses HEIF, AVIF oder JPEG XL eine?
        ''' Welcher Leser antwortet, entscheidet die Endung. Wirft nie.</summary>
        ''' <param name="search">Wo das Verzeichnis ins Leere zeigt, das Zusatzbild in der Datei suchen
        ''' (<see cref="CorrectFromFile"/>). Das liest das ganze Bild und gehoert in den Hintergrund;
        ''' ohne Suche gilt so eine Datei als "keine Gain Map", bis jemand gesucht hat
        ''' (<see cref="NeedsSearch"/>). HEIF, AVIF und JPEG XL werden ohne Suche gar nicht gelesen.
        ''' Vor jedem Neukodieren wird gesucht.</param>
        Public Shared Function HasGainMap(path As String, Optional search As Boolean = False) As Boolean
            Return Answer(path, search).HasGainMap
        End Function

        ''' <summary>Steht die Antwort von <see cref="LosesAttachment"/> erst nach einer Suche fest? Bei
        ''' einem JPEG nur, wenn an der im Verzeichnis genannten Stelle kein Bild beginnt, bei HEIF, AVIF
        ''' und JPEG XL, solange Farbangabe und Aufbau der Datei noch nicht gelesen sind.</summary>
        Public Shared Function NeedsSearch(path As String) As Boolean
            Dim known = Answer(path, search:=False)
            If known.HasGainMap Then Return False
            Return known.NeedsSearch OrElse HdrStillToneMapping.NeedsSearch(path)
        End Function

        Private Shared Function Answer(path As String, search As Boolean) As CachedAnswer
            Dim isJxl = JxlDecodeService.IsSupportedJxl(path)
            Dim isContainer = isJxl OrElse HeifDecodeService.IsSupportedHeif(path)
            If Not isContainer AndAlso Not MotionPhotoService.IsJpegPath(path) Then Return Nothing
            Try
                Dim file As New FileInfo(path)
                If Not file.Exists Then Return Nothing
                Dim length = file.Length
                Dim ticks = file.LastWriteTimeUtc.Ticks
                Dim cached As CachedAnswer
                If _answers.TryGetValue(path, cached) AndAlso cached.Length = length AndAlso cached.WriteTicks = ticks AndAlso
                   Not (search AndAlso cached.NeedsSearch) Then
                    Return cached
                End If
                Dim result As New CachedAnswer With {.Length = length, .WriteTicks = ticks}
                If isContainer Then
                    result.NeedsSearch = Not search
                    If Not search Then Return result
                    result.HasGainMap = If(isJxl, JxlDecodeService.HasGainMap(path), HeifExifReader.HasGainMap(path))
                Else
                    Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete, 4096)
                        Dim directory = ReadDirectory(stream)
                        If directory IsNot Nothing Then
                            result.HasGainMap = ListsGainMap(stream, directory)
                            result.NeedsSearch = Not result.HasGainMap AndAlso PointsNowhere(stream, directory)
                            If search AndAlso result.NeedsSearch Then
                                result.HasGainMap = CorrectFromFile(stream, directory) AndAlso ListsGainMap(stream, directory)
                                result.NeedsSearch = False
                            End If
                        End If
                    End Using
                End If
                If _answers.Count >= MaximumAnswers Then _answers.Clear()
                _answers(path) = result
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("JpegAttachment.HasGainMap", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Fuehrt das Verzeichnis ein Zusatzbild, das sich selbst als Gain Map ausweist? Die
        ''' Laenge des Hauptbilds spielt hier keine Rolle: eine veraltete Angabe aendert nichts daran,
        ''' dass die Gain Map da ist.</summary>
        Private Shared Function ListsGainMap(stream As Stream, directory As ImageDirectory) As Boolean
            Return directory.Images.Skip(1).Any(Function(image) image.Offset > 0 AndAlso IsGainMap(stream, directory.PositionOf(image)))
        End Function

        ''' <summary>Nennt das Verzeichnis eine Stelle, an der kein Zusatzbild beginnt? Auch der Kopf des
        ''' Hauptbilds ist keine: dort liegt hoechstens dessen Vorschau.</summary>
        Private Shared Function PointsNowhere(stream As Stream, directory As ImageDirectory) As Boolean
            Return directory.Images.Skip(1).Any(Function(image) image.Offset > 0 AndAlso
                (directory.PositionOf(image) < directory.HeaderEnd OrElse Not HasMarkerAt(stream, directory.PositionOf(image), &HD8)))
        End Function

        ''' <summary>Weist sich das Bild an dieser Stelle in seinem Kopf als Gain Map aus?</summary>
        Private Shared Function IsGainMap(stream As Stream, start As Long) As Boolean
            Dim found = False
            WalkHeader(stream, start,
                Function(marker, offset, total)
                    If marker = &HE2 Then
                        found = ReadPayload(stream, total, IsoGainMapSignature) IsNot Nothing
                    ElseIf marker = &HE1 Then
                        Dim packet = ReadPayload(stream, total, XmpSignature)
                        found = packet IsNot Nothing AndAlso
                                Encoding.Latin1.GetString(packet).Contains(GainMapNamespace, StringComparison.Ordinal)
                    End If
                    Return Not found
                End Function)
            Return found
        End Function

        ' ── Das Verzeichnis nach einem Schreiben im Kopf ──────────────────────────

        ''' <summary>Eine Aenderung im Kopf: ab <see cref="Offset"/> in der alten Datei weichen
        ''' <see cref="OldLength"/> Byte (0 beim Einfuegen) den neuen <see cref="NewLength"/>.</summary>
        Friend Structure HeaderChange
            Public Offset As Long
            Public OldLength As Long
            Public NewLength As Long
        End Structure

        ''' <summary>Das nachgefuehrte Segment und seine Lage in der neuen Datei.</summary>
        Friend NotInheritable Class DirectoryPatch
            Public Offset As Long
            Public Segment As Byte()

            ''' <summary>Schreibt das Segment ueber das unveraendert kopierte. Der Strom steht danach
            ''' wieder am Ende.</summary>
            Public Sub WriteInto(destination As Stream)
                destination.Seek(Offset, SeekOrigin.Begin)
                destination.Write(Segment, 0, Segment.Length)
                destination.Seek(0, SeekOrigin.End)
            End Sub
        End Class

        ''' <summary>Das Verzeichnis der Zusatzbilder fuer die Datei, wie sie nach
        ''' <paramref name="changes"/> aussieht. Zu rufen VOR dem Schreiben, an der alten Datei.
        '''
        ''' Die Laenge des Hauptbilds waechst um alles, was sich im Kopf aendert. Die Versaetze der
        ''' uebrigen Bilder zaehlen ab dem TIFF-Kopf im Verzeichnis selbst: sie wachsen nur um das, was
        ''' sich HINTER dem Verzeichnis aendert. Alle anderen Angaben bleiben, auch die Laengen im
        ''' Verzeichnis des XMP: sie nennen nur die Zusatzteile, und die aendern sich nicht.
        '''
        ''' Passt das Verzeichnis schon vorher nicht zur Datei, wird es dabei berichtigt, wenn die
        ''' Zusatzbilder eindeutig zu finden sind (<see cref="CorrectFromFile"/>).
        '''
        ''' Nothing, wenn nichts zu tun ist: kein Verzeichnis, gleiche Laenge, oder ein unstimmiges
        ''' Verzeichnis, das sich nicht sicher berichtigen laesst. Dann bleibt es, wie es ist;
        ''' geraten wird nicht.</summary>
        Friend Shared Function PatchDirectory(path As String, changes As IEnumerable(Of HeaderChange)) As DirectoryPatch
            Dim total = changes.Sum(Function(change) change.NewLength - change.OldLength)
            Try
                Dim directory As ImageDirectory
                Dim corrected As Boolean
                Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096)
                    directory = ReadDirectory(stream)
                    If directory Is Nothing Then Return Nothing
                    corrected = Not MatchesFile(stream, directory)
                    If corrected AndAlso Not CorrectFromFile(stream, directory) Then
                        DiagnosticLogService.LogAlways("JpegAttachment.PatchDirectory",
                            $"MPF passt nicht zur Datei, bleibt unveraendert file={IO.Path.GetFileName(path)}")
                        Return Nothing
                    End If
                End Using
                Dim before = changes.Where(Function(change) change.Offset <= directory.SegmentOffset).
                                     Sum(Function(change) change.NewLength - change.OldLength)
                Dim after = total - before
                If total = 0 AndAlso after = 0 AndAlso Not corrected Then Return Nothing
                For i = 0 To directory.Images.Count - 1
                    Dim image = directory.Images(i)
                    If i = 0 Then
                        If Not TryWriteUInt32(directory.Segment, image.EntryStart + 4, image.Length + total, directory.LittleEndian) Then Return Nothing
                    ElseIf image.Offset > 0 Then
                        If Not TryWriteUInt32(directory.Segment, image.EntryStart + 8, image.Offset + after, directory.LittleEndian) Then Return Nothing
                    End If
                Next
                Return New DirectoryPatch With {.Offset = directory.SegmentOffset + before, .Segment = directory.Segment}
            Catch ex As Exception
                ' Das Schreiben der Metadaten haengt nicht daran: dann bleibt das Verzeichnis alt.
                DiagnosticLogService.LogException("JpegAttachment.PatchDirectory", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Stimmt das Verzeichnis mit der Datei ueberein? Das Hauptbild beginnt bei 0 und
        ''' endet mit seiner Endmarke oder genau dort, wo ein Zusatzbild beginnt (manche Kameras
        ''' zaehlen Fuellbytes mit); jedes Zusatzbild beginnt dahinter mit einer Anfangsmarke und
        ''' liegt ganz in der Datei. Ein leerer Eintrag (Laenge und Versatz 0) sagt nichts.</summary>
        Private Shared Function MatchesFile(stream As Stream, directory As ImageDirectory) As Boolean
            Dim main = directory.Images(0)
            If main.Offset <> 0 OrElse main.Length <= directory.HeaderEnd OrElse main.Length > stream.Length Then Return False
            Dim endsAtNext = False
            For Each image In directory.Images.Skip(1)
                If image.Offset = 0 AndAlso image.Length = 0 Then Continue For
                Dim position = directory.PositionOf(image)
                If image.Offset = 0 OrElse position < main.Length OrElse position + image.Length > stream.Length OrElse
                   Not HasMarkerAt(stream, position, &HD8) Then Return False
                If position = main.Length Then endsAtNext = True
            Next
            Return endsAtNext OrElse HasMarkerAt(stream, main.Length - 2, &HD9)
        End Function

        ''' <summary>Setzt in einem unstimmigen Verzeichnis die Laenge des Hauptbilds und die Versaetze
        ''' auf das, was wirklich in der Datei steht. False bei jedem Zweifel, dann ist nichts geaendert.
        '''
        ''' GESUCHT WIRD NICHTS. Das Hauptbild wird bis zu seiner Endmarke durchlaufen
        ''' (<see cref="FindImageEnd"/>). Fuer ein Zusatzbild kommen dann nur zwei Stellen in Frage:
        ''' gleich hinter dem vorigen Bild, hoechstens Nullen dazwischen, und die, die das Verzeichnis
        ''' nennt. Die zweite braucht es, weil manche Kameras die Luecke mit beliebigen Bytes fuellen
        ''' und oft nur die Laenge des Hauptbilds falsch ist. An der Stelle muss ein ganzes Bild von
        ''' genau der Laenge im Verzeichnis stehen (<see cref="IsWholeImage"/>); steht an beiden eines,
        ''' ist es nicht eindeutig. Anfangsmarken in einer EXIF-Vorschau oder im Film dahinter kommen
        ''' so nicht in Betracht. Folgt auf das letzte Zusatzbild noch ein Bild, ist unklar, welches
        ''' gemeint war. Die Laengen der Zusatzbilder bleiben in jedem Fall: sie sind der Beleg.</summary>
        Private Shared Function CorrectFromFile(stream As Stream, directory As ImageDirectory) As Boolean
            If directory.Images(0).Offset <> 0 Then Return False
            Dim mainEnd = FindImageEnd(stream, directory.HeaderEnd)
            If mainEnd < 0 Then Return False
            Dim images = directory.Images.ToList()
            images(0) = WithPlace(images(0), length:=mainEnd, offset:=0)
            Dim position = mainEnd
            Dim found = 0
            For i = 1 To images.Count - 1
                Dim image = images(i)
                If image.Offset = 0 AndAlso image.Length = 0 Then Continue For
                If image.Offset = 0 OrElse image.Length = 0 Then Return False
                Dim adjacent = SkipZeros(stream, position, stream.Length)
                Dim stated = directory.PositionOf(image)
                Dim isAdjacent = IsWholeImage(stream, adjacent, image.Length)
                Dim isStated = stated >= position AndAlso stated <> adjacent AndAlso IsWholeImage(stream, stated, image.Length)
                If isAdjacent = isStated Then Return False
                Dim start = If(isAdjacent, adjacent, stated)
                images(i) = WithPlace(image, length:=image.Length, offset:=start - directory.SegmentOffset - TiffStart)
                position = start + image.Length
                found += 1
            Next
            If found = 0 OrElse HasMarkerAt(stream, SkipZeros(stream, position, stream.Length), &HD8) Then Return False
            directory.Images = images
            Return True
        End Function

        ''' <summary>Steht hier ein Bild von genau dieser Laenge: Anfangsmarke, lesbarer Kopf und die
        ''' eigene Endmarke am Schluss, dahinter hoechstens Nullen?</summary>
        Private Shared Function IsWholeImage(stream As Stream, start As Long, length As Long) As Boolean
            Dim imageEnd = start + length
            If imageEnd > stream.Length Then Return False
            Dim ownEnd = FindImageEnd(stream, WalkHeader(stream, start, Function(marker, offset, total) True))
            Return ownEnd >= 0 AndAlso ownEnd <= imageEnd AndAlso SkipZeros(stream, ownEnd, imageEnd) = imageEnd
        End Function

        Private Shared Function WithPlace(image As DirectoryImage, length As Long, offset As Long) As DirectoryImage
            image.Length = length
            image.Offset = offset
            Return image
        End Function

        ''' <summary>Die erste Stelle ab <paramref name="position"/>, an der keine Null steht,
        ''' hoechstens <paramref name="limit"/>.</summary>
        Private Shared Function SkipZeros(stream As Stream, position As Long, limit As Long) As Long
            Dim buffer(4095) As Byte
            While position < limit
                stream.Seek(position, SeekOrigin.Begin)
                Dim count = stream.Read(buffer, 0, CInt(Math.Min(buffer.Length, limit - position)))
                If count <= 0 Then Return position
                For i = 0 To count - 1
                    If buffer(i) <> 0 Then Return position + i
                Next
                position += count
            End While
            Return limit
        End Function

        ''' <summary>Wo ein Bild hinter seiner Endmarke (FF D9) aufhoert, ab der Marke seines ersten
        ''' Bildstroms durchlaufen; -1, wenn der Strom vorher abbricht oder nicht aufgeht. Zwischen den
        ''' Durchgaengen eines progressiven JPEG stehen ganze Segmente, sie werden uebersprungen.</summary>
        Private Shared Function FindImageEnd(stream As Stream, scanStart As Long) As Long
            If scanStart < 0 Then Return -1
            Dim buffer(65535) As Byte
            Dim position = scanStart
            Do
                stream.Seek(position, SeekOrigin.Begin)
                Dim count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream:=False)
                If count < 2 Then Return -1
                ' Ab index ist noch zu lesen; er kann nach einem Segment hinter dem Puffer liegen.
                Dim index = 0
                Do
                    Dim hit = If(index >= count - 1, -1, Array.IndexOf(buffer, CByte(&HFF), index, count - 1 - index))
                    If hit < 0 Then
                        index = Math.Max(index, count - 1)
                        Exit Do
                    End If
                    index = hit
                    Dim marker = CInt(buffer(hit + 1))
                    If marker = &HD9 Then Return position + hit + 2
                    If marker = &HFF Then
                        index += 1
                    ElseIf marker = 0 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then
                        index += 2
                    ElseIf marker < &HC0 OrElse marker = &HD8 Then
                        Return -1
                    ElseIf hit + 3 < count Then
                        Dim length = (CInt(buffer(hit + 2)) << 8) Or CInt(buffer(hit + 3))
                        If length < 2 Then Return -1
                        index += 2 + length
                    ElseIf count < buffer.Length Then
                        ' Die Datei endet mitten im Segment.
                        Return -1
                    Else
                        Exit Do
                    End If
                Loop
                position += index
            Loop
        End Function

        Private Shared Function HasMarkerAt(stream As Stream, position As Long, marker As Integer) As Boolean
            stream.Seek(position, SeekOrigin.Begin)
            Return stream.ReadByte() = &HFF AndAlso stream.ReadByte() = marker
        End Function

        ' ── Zahlen in beiden Byte-Reihenfolgen ────────────────────────────────────

        Private Shared Function ReadUInt16(data As Byte(), offset As Integer, little As Boolean) As Integer
            Return If(little, CInt(data(offset)) Or (CInt(data(offset + 1)) << 8),
                              (CInt(data(offset)) << 8) Or CInt(data(offset + 1)))
        End Function

        Private Shared Function ReadUInt32(data As Byte(), offset As Integer, little As Boolean) As Long
            Dim first = CLng(ReadUInt16(data, offset, little))
            Dim second = CLng(ReadUInt16(data, offset + 2, little))
            Return If(little, first Or (second << 16), (first << 16) Or second)
        End Function

        ''' <summary>False, wenn der Wert nicht in das Feld passt.</summary>
        Private Shared Function TryWriteUInt32(data As Byte(), offset As Integer, value As Long, little As Boolean) As Boolean
            If value < 0 OrElse value > UInteger.MaxValue Then Return False
            For i = 0 To 3
                Dim shift = 8 * If(little, i, 3 - i)
                data(offset + i) = CByte((value >> shift) And &HFF)
            Next
            Return True
        End Function

    End Class

End Namespace
