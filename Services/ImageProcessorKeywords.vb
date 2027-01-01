Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Xml.Linq

' Stichwoerter in die Bilddatei selbst: XMP dc:subject in JPEG, PNG und WebP, dazu IPTC 2:25 im
' JPEG. Eingang sind die Einstellungen "Stichwoerter in die Bilddatei schreiben" (beim Vergeben,
' siehe KeywordFileWriter) und SaveImage (Speichern unter, Exportieren, Konvertieren). Kein
' eigener Zustand, reine Byte-Arbeit wie in ImageProcessorSave.
Namespace Services

    ''' <summary>Welche Felder der Bilddatei die Stichwoerter bekommen.</summary>
    <Flags>
    Public Enum KeywordFileFields
        None = 0
        Xmp = 1
        Iptc = 2
    End Enum

    Partial Public Class ImageProcessor

        Private Shared ReadOnly KeywordRdfNs As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Shared ReadOnly KeywordDcNs As XNamespace = "http://purl.org/dc/elements/1.1/"

        ''' Kennung des XMP-Segments im JPEG, samt abschliessender Null.
        Private Shared ReadOnly JpegXmpSignature As Byte() = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))
        ''' Kennung des Photoshop-Segments (APP13), in dem der IPTC-Block steckt.
        Private Shared ReadOnly JpegPhotoshopSignature As Byte() = Encoding.ASCII.GetBytes("Photoshop 3.0" & ChrW(0))
        ''' IPTC 1:90 mit dem Wert fuer UTF-8 (ESC % G).
        Private Shared ReadOnly IptcUtf8Marker As Byte() = {&H1B, &H25, &H47}

        ''' <summary>Formate, in die Stichwoerter geschrieben werden koennen. IPTC gibt es davon nur
        ''' im JPEG; PNG und WebP bekommen nur XMP.</summary>
        Public Shared Function CanWriteKeywordsInto(path As String) As Boolean
            Select Case IO.Path.GetExtension(If(path, "")).ToLowerInvariant()
                Case ".jpg", ".jpeg", ".png", ".webp"
                    Return True
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>Die Felder, die das Format aufnimmt.</summary>
        Friend Shared Function KeywordFieldsOf(path As String) As KeywordFileFields
            If Not CanWriteKeywordsInto(path) Then Return KeywordFileFields.None
            Return If(IsJpegPath(path), KeywordFileFields.Xmp Or KeywordFileFields.Iptc, KeywordFileFields.Xmp)
        End Function

        ''' <summary>Schreibt die Stichwoerter in die Datei und ERSETZT dabei die vorhandenen:
        ''' was in der Liste fehlt, verschwindet aus dc:subject und IPTC 2:25. Eine leere Liste
        ''' raeumt beide Felder, legt aber kein neues XMP- oder IPTC-Segment an.
        '''
        ''' Alles uebrige bleibt Byte fuer Byte liegen: EXIF, Farbprofil, fremde XMP-Felder, die
        ''' anderen IPTC-Felder und die Bilddaten. Geschrieben wird atomar ueber eine Nachbardatei.
        ''' Laesst sich ein vorhandener Block nicht sicher zerlegen, bleibt die Datei unangetastet.</summary>
        ''' <param name="ownKeywords">Die eigenen unter den Stichwoertern, wenn KI-Woerter dabei sind; Nothing:
        ''' alle. Nur sie gehen auch in die Stufen (<see cref="KeywordXmpFields.WritePaths"/>).</param>
        ''' <returns>True, wenn die Datei neu geschrieben wurde.</returns>
        Public Shared Function WriteKeywordsIntoFile(path As String, keywords As IEnumerable(Of String),
                                                     fields As KeywordFileFields,
                                                     Optional ownKeywords As IEnumerable(Of String) = Nothing) As Boolean
            If fields = KeywordFileFields.None OrElse String.IsNullOrWhiteSpace(path) OrElse Not File.Exists(path) Then Return False
            Dim change As New KeywordChange With {.Replacement = CleanKeywordList(keywords), .Own = CleanKeywordList(If(ownKeywords, keywords))}
            Try
                Select Case IO.Path.GetExtension(path).ToLowerInvariant()
                    Case ".jpg", ".jpeg"
                        Return WriteJpegKeywords(path, change, fields)
                    Case ".png"
                        If (fields And KeywordFileFields.Xmp) = 0 Then Return False
                        Return WritePngKeywords(path, change)
                    Case ".webp"
                        If (fields And KeywordFileFields.Xmp) = 0 Then Return False
                        Return WriteWebpKeywords(path, change)
                End Select
            Catch ex As Exception
                DiagnosticLogService.LogException("Keywords.WriteIntoFile", ex)
                PendingFileQueue.NoteFailure(ex)
            End Try
            Return False
        End Function

        ''' <summary>Aendert die Stichwoerter in den Feldern, statt sie zu ersetzen: die Woerter in
        ''' <paramref name="remove"/> fallen weg, die in <paramref name="add"/> kommen dazu, alles
        ''' andere bleibt, wie es in SEINEM Feld steht. Was schon da ist, liest erst der Schreiber aus
        ''' dem Block, den er ersetzt; ein nicht sicher lesbarer Block laesst die Datei unangetastet.
        ''' Fuer die KI-Stichwoerter, die neben fremden Stichwoertern stehen.</summary>
        ''' <returns>True, wenn die Datei neu geschrieben wurde.</returns>
        Friend Shared Function MergeKeywordsIntoFile(path As String, remove As IEnumerable(Of String), add As IEnumerable(Of String),
                                                     fields As KeywordFileFields) As Boolean
            fields = fields And KeywordFieldsOf(path)
            If fields = KeywordFileFields.None OrElse Not File.Exists(path) Then Return False
            Dim change As New KeywordChange With {.Remove = CleanKeywordList(remove), .Add = CleanKeywordList(add)}
            Try
                If IsJpegPath(path) Then
                    Return RewriteJpegXmpAndIptc(path,
                        If((fields And KeywordFileFields.Xmp) <> 0, KeywordXmpBuilder(change), Nothing),
                        If((fields And KeywordFileFields.Iptc) <> 0,
                           Function(existing As Byte()) BuildKeywordPhotoshopPayload(existing, change.Apply(ReadIptcKeywords(existing))),
                           CType(Nothing, Func(Of Byte(), Byte()))))
                End If
                If String.Equals(IO.Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase) Then Return RewritePngXmp(path, KeywordXmpBuilder(change))
                Return RewriteWebpXmp(path, KeywordXmpBuilder(change))
            Catch ex As Exception
                DiagnosticLogService.LogException("Keywords.MergeIntoFile", ex)
                PendingFileQueue.NoteFailure(ex)
                Return False
            End Try
        End Function

        ''' <summary>Was mit den Stichwoertern eines Feldes geschieht: ersetzen (Replacement) oder
        ''' einzelne heraus und dazu.</summary>
        Private NotInheritable Class KeywordChange
            Public Property Replacement As List(Of String)
            ''' <summary>Beim Ersetzen die eigenen Stichwoerter, ohne die der Bilderkennung.</summary>
            Public Property Own As New List(Of String)()
            Public Property Remove As New List(Of String)()
            Public Property Add As New List(Of String)()

            Public Function Apply(existing As List(Of String)) As List(Of String)
                If Replacement IsNot Nothing Then Return Replacement
                Dim result = CleanKeywordList(LibraryService.WithoutWords(existing, Remove))
                result.AddRange(LibraryService.WithoutWords(Add, result))
                Return result
            End Function

            ''' <summary>Nimmt weggefallene Woerter auch aus den Feldern anderer Programme: beim
            ''' Ersetzen, was bisher zu lesen war und nicht mehr gewuenscht ist; sonst nur die
            ''' ausdruecklich entfernten.</summary>
            Public Sub ApplyToOtherFields(descriptions As List(Of XElement), wanted As List(Of String))
                If Replacement IsNot Nothing Then
                    KeywordXmpFields.RemoveDropped(descriptions, wanted, KeywordXmpFields.EmbeddedReadFields)
                Else
                    KeywordXmpFields.RemoveWords(descriptions, Remove.Except(wanted, StringComparer.OrdinalIgnoreCase))
                End If
            End Sub
        End Class

        ''' <summary>Die Stichwoerter (2:25), die in einem Photoshop-Block stehen. Wirft, wenn er sich
        ''' nicht zerlegen laesst oder ein anderer Zeichensatz als UTF-8 darin steht: neu geschrieben
        ''' waeren die Woerter sonst verfaelscht.</summary>
        Private Shared Function ReadIptcKeywords(existing As Byte()) As List(Of String)
            Dim result As New List(Of String)()
            If existing Is Nothing Then Return result
            Dim resources As New List(Of PhotoshopResource)()
            If Not ParsePhotoshopResources(existing, resources) Then Throw New InvalidDataException("Photoshop-Block nicht zerlegbar")
            Dim iptcResource = resources.FirstOrDefault(Function(r) r.Id = &H404 AndAlso IsEightBim(r.Signature))
            If iptcResource Is Nothing Then Return result
            Dim dataSets As New List(Of IptcDataSet)()
            If Not ParseIptcDataSets(iptcResource.Data, dataSets) Then Throw New InvalidDataException("IPTC-Block nicht zerlegbar")
            Dim charset = dataSets.FirstOrDefault(Function(d) d.Record = 1 AndAlso d.DataSet = 90)
            Dim isUtf8 = charset IsNot Nothing AndAlso charset.Value.SequenceEqual(IptcUtf8Marker)
            Dim strict As New UTF8Encoding(False, throwOnInvalidBytes:=True)
            For Each item In dataSets.Where(Function(d) d.Record = 2 AndAlso d.DataSet <> 0)
                If item.Value.Any(Function(b) b > 127) Then
                    If charset IsNot Nothing AndAlso Not isUtf8 Then Throw New InvalidDataException("IPTC-Block mit fremdem Zeichensatz")
                    ' Ohne Angabe steht dort oft Latin-1; die Angabe UTF-8 kaeme beim Schreiben dazu
                    ' und machte daraus Unsinn. Gueltiges UTF-8 darf bleiben, sonst wirft das hier.
                    strict.GetString(item.Value)
                End If
                If item.DataSet = 25 Then result.Add(strict.GetString(item.Value))
            Next
            Return result
        End Function

        ''' <summary>Leer, doppelt (ohne Ruecksicht auf Gross- und Kleinschreibung) und Leerraum
        ''' fallen weg; die Reihenfolge bleibt.</summary>
        Private Shared Function CleanKeywordList(keywords As IEnumerable(Of String)) As List(Of String)
            Return If(keywords, Enumerable.Empty(Of String)()).
                Select(Function(k) If(k, "").Trim()).
                Where(Function(k) k.Length > 0).
                Distinct(StringComparer.OrdinalIgnoreCase).
                ToList()
        End Function

        ' ---------------------------------------------------------------- XMP-Paket

        ''' <summary>Das XMP-Paket mit den neuen Stichwoertern. <paramref name="packet"/> Nothing
        ''' heisst: es gibt noch keins; dann entsteht eines, aber nur fuer eine nicht leere Liste.
        '''
        ''' Rueckgabe Nothing: nichts zu schreiben (kein Paket und keine Stichwoerter) ODER das
        ''' vorhandene Paket ist nicht lesbar. In beiden Faellen bleibt die Datei, wie sie ist;
        ''' <paramref name="failed"/> trennt die beiden.
        '''
        ''' Die Stichwortpfade anderer Programme werden mitgezogen (KeywordXmpFields): sonst kaeme ein
        ''' entferntes Stichwort beim naechsten Einlesen ueber die Hierarchie zurueck
        ''' (LibraryService.NormalizeKeyword nimmt von dort das Blatt).</summary>
        Private Shared Function BuildKeywordXmpPacket(packet As Byte(), change As KeywordChange,
                                                      ByRef failed As Boolean) As Byte()
            failed = False
            If packet Is Nothing Then
                Dim keywords = change.Apply(New List(Of String)())
                If keywords.Count = 0 Then Return Nothing
                Return Encoding.UTF8.GetBytes(NewKeywordXmpPacket(keywords, change.Own))
            End If

            Dim doc As XDocument
            Try
                Dim text = Encoding.UTF8.GetString(packet).TrimEnd(ChrW(0), " "c, ControlChars.Cr, ControlChars.Lf, ControlChars.Tab)
                If text.Length > 0 AndAlso text(0) = ChrW(&HFEFF) Then text = text.Substring(1)
                doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace)
            Catch ex As Exception
                DiagnosticLogService.LogException("Keywords.ParseXmp", ex)
                failed = True
                Return Nothing
            End Try

            Dim rdfRoot = doc.Descendants(KeywordRdfNs + "RDF").FirstOrDefault()
            If rdfRoot Is Nothing Then
                failed = True
                Return Nothing
            End If

            Dim descriptions = rdfRoot.Elements(KeywordRdfNs + "Description").ToList()
            Dim present As New List(Of String)()
            For Each description In descriptions
                For Each subject In description.Elements(KeywordDcNs + "subject")
                    Dim items = subject.Descendants(KeywordRdfNs + "li").Select(Function(e) e.Value).ToList()
                    present.AddRange(If(items.Count > 0, items, New List(Of String) From {subject.Value}))
                Next
                Dim attribute = description.Attribute(KeywordDcNs + "subject")
                If attribute IsNot Nothing Then present.Add(attribute.Value)
            Next
            Dim keywordList = change.Apply(present)
            Dim hadPathField = KeywordXmpFields.HasPathField(descriptions)
            Dim withInternal = KeywordXmpFields.WithInternalWords(keywordList, descriptions, KeywordXmpFields.EmbeddedReadFields)
            change.ApplyToOtherFields(descriptions, keywordList)
            keywordList = withInternal
            For Each description In descriptions
                description.Elements(KeywordDcNs + "subject").Remove()
                description.Attribute(KeywordDcNs + "subject")?.Remove()
            Next

            If keywordList.Count > 0 Then
                Dim target = descriptions.FirstOrDefault()
                If target Is Nothing Then
                    target = New XElement(KeywordRdfNs + "Description", New XAttribute(KeywordRdfNs + "about", ""))
                    rdfRoot.Add(target)
                End If
                If target.GetPrefixOfNamespace(KeywordDcNs) Is Nothing Then
                    target.SetAttributeValue(XNamespace.Xmlns + "dc", KeywordDcNs.NamespaceName)
                End If
                target.Add(BuildKeywordSubject(keywordList))
                ' Wechseln nur KI-Woerter, ist Own leer, und die Stufen bleiben, wie sie sind.
                KeywordXmpFields.WritePaths(descriptions, target, change.Own, hadPathField)
            End If

            Return Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting))
        End Function

        Private Shared Function BuildKeywordSubject(keywords As List(Of String)) As XElement
            Dim bag = New XElement(KeywordRdfNs + "Bag")
            For Each keyword In keywords
                bag.Add(New XElement(KeywordRdfNs + "li", keyword))
            Next
            Return New XElement(KeywordDcNs + "subject", bag)
        End Function

        ''' <summary>Ein neues Paket mit nur den Stichwoertern, im ueblichen Rahmen aus
        ''' xpacket-Anweisungen.</summary>
        Private Shared Function NewKeywordXmpPacket(keywords As List(Of String), ownKeywords As List(Of String)) As String
            Dim xNs As XNamespace = "adobe:ns:meta/"
            Dim description = New XElement(KeywordRdfNs + "Description",
                New XAttribute(KeywordRdfNs + "about", ""),
                New XAttribute(XNamespace.Xmlns + "dc", KeywordDcNs.NamespaceName),
                BuildKeywordSubject(keywords))
            KeywordXmpFields.WritePaths({description}, description, ownKeywords, hadField:=False)
            Dim meta = New XElement(xNs + "xmpmeta",
                New XAttribute(XNamespace.Xmlns + "x", xNs.NamespaceName),
                New XElement(KeywordRdfNs + "RDF",
                    New XAttribute(XNamespace.Xmlns + "rdf", KeywordRdfNs.NamespaceName),
                    description))
            Return "<?xpacket begin=""" & ChrW(&HFEFF) & """ id=""W5M0MpCehiHzreSzNTczkc9d""?>" &
                   meta.ToString(SaveOptions.DisableFormatting) &
                   "<?xpacket end=""w""?>"
        End Function

        ' ---------------------------------------------------------------- JPEG

        ''' <summary>Ein Segment aus dem Kopf eines JPEG: Marker, Lage in der Datei und, nur fuer
        ''' APP1 und APP13, der Inhalt.</summary>
        Private NotInheritable Class JpegHeaderSegment
            Public Marker As Byte
            Public Offset As Long
            Public TotalLength As Integer
            Public Payload As Byte()
        End Class

        Private Shared Function WriteJpegKeywords(path As String, change As KeywordChange, fields As KeywordFileFields) As Boolean
            Dim xmpBuilder As Func(Of Byte(), Byte()) = Nothing
            Dim iptcBuilder As Func(Of Byte(), Byte()) = Nothing
            If (fields And KeywordFileFields.Xmp) <> 0 Then xmpBuilder = KeywordXmpBuilder(change)
            If (fields And KeywordFileFields.Iptc) <> 0 Then
                iptcBuilder = Function(existing) BuildKeywordPhotoshopPayload(existing, change.Replacement)
            End If
            Return RewriteJpegXmpAndIptc(path, xmpBuilder, iptcBuilder)
        End Function

        ''' <summary>Der XMP-Bauer der Stichwoerter fuer alle drei Formate. Ein unlesbares Paket
        ''' WIRFT (siehe <see cref="RewriteJpegXmpAndIptc"/>): "nichts zu tun" und "geht nicht" sind
        ''' zwei Antworten, und nur die erste darf den anderen Block allein schreiben lassen.</summary>
        Private Shared Function KeywordXmpBuilder(change As KeywordChange) As Func(Of Byte(), Byte())
            Return Function(existing)
                       Dim failed = False
                       Dim packet = BuildKeywordXmpPacket(existing, change, failed)
                       If failed Then Throw New InvalidDataException("XMP-Paket nicht lesbar")
                       Return packet
                   End Function
        End Function

        ''' <summary>Schreibt XMP-Paket und Photoshop-Block (IPTC) eines JPEG neu, ohne die
        ''' Bilddaten anzufassen. Gemeinsamer Weg fuer Stichwoerter und die beschreibenden Felder
        ''' (ImageProcessorDescription.vb), damit beide dieselben Regeln haben.
        '''
        ''' Jeder Bauer bekommt den vorhandenen Inhalt (XMP ohne Kennung, APP13 samt Kennung) oder
        ''' Nothing und gibt den neuen zurueck; Nothing heisst dort "nichts zu tun". Ein Bauer, der
        ''' Nothing ist, laesst sein Segment unangetastet.
        '''
        ''' ALLES ODER NICHTS: laesst sich ein verlangter Block nicht sicher bauen (unlesbar, fremder
        ''' Zeichensatz, ueber mehrere Segmente verteilt, zu gross fuer ein Segment), WIRFT der Bauer
        ''' bzw. diese Funktion, und zwar bevor ein Byte geschrieben ist. Wuerde nur der andere Block
        ''' neu geschrieben, stuende in der Datei ein neuer Wert neben einem alten, und je nach Leser
        ''' gewaenne der alte. Die Aufrufer fangen die Ausnahme und melden False.</summary>
        ''' <param name="exifRating">Die Bewertung in Sternen, wenn sie mitgeschrieben wird: die
        ''' beiden Felder, in denen Windows sie zusaetzlich in den Aufnahmedaten fuehrt, ziehen
        ''' dann mit (siehe PatchExifRating). Nothing laesst die Aufnahmedaten unangetastet.</param>
        Private Shared Function RewriteJpegXmpAndIptc(path As String,
                                                      xmpBuilder As Func(Of Byte(), Byte()),
                                                      iptcBuilder As Func(Of Byte(), Byte()),
                                                      Optional exifRating As Integer? = Nothing) As Boolean
            SyncLock OwnFileWrites.RewriteLockFor(path)
                Return RewriteJpegXmpAndIptcLocked(path, xmpBuilder, iptcBuilder, exifRating)
            End SyncLock
        End Function

        Private Shared Function RewriteJpegXmpAndIptcLocked(path As String,
                                                            xmpBuilder As Func(Of Byte(), Byte()),
                                                            iptcBuilder As Func(Of Byte(), Byte()),
                                                            exifRating As Integer?) As Boolean
            Dim segments As New List(Of JpegHeaderSegment)()
            Dim headerEnd As Long = 0
            If Not ReadJpegHeaderSegments(path, segments, headerEnd) Then Throw New InvalidDataException("JPEG-Kopf nicht lesbar: " & path)

            Dim xmpIndex = segments.FindIndex(Function(s) IsJpegXmpSegment(s))
            Dim app13Index = segments.FindIndex(Function(s) IsJpegPhotoshopSegment(s))
            If iptcBuilder IsNot Nothing AndAlso segments.Where(Function(s) IsJpegPhotoshopSegment(s)).Skip(1).Any() Then
                ' Ein IPTC-Block ueber mehrere Segmente verteilt: zu selten, um ihn sicher
                ' zusammenzusetzen, und ein halber waere schlimmer als keiner. Nur das XMP zu
                ' schreiben hiesse aber, den alten IPTC-Wert neben dem neuen stehen zu lassen.
                Throw New InvalidDataException("IPTC-Block ueber mehrere Segmente: " & path)
            End If
            If xmpBuilder IsNot Nothing AndAlso
               (segments.Where(Function(s) IsJpegXmpSegment(s)).Skip(1).Any() OrElse segments.Any(Function(s) IsJpegExtendedXmpSegment(s))) Then
                ' Dasselbe fuer das XMP: ein zweites Hauptpaket oder erweitertes XMP. Ersetzt wuerde
                ' nur das erste Paket, ein zweites oder die Erweiterung stuende mit dem alten Wert
                ' daneben, und welcher gilt, haengt am lesenden Programm.
                Throw New InvalidDataException("XMP ueber mehrere Segmente: " & path)
            End If

            Dim newXmp As Byte() = Nothing
            Dim newApp13 As Byte() = Nothing
            If xmpBuilder IsNot Nothing Then
                Dim existing As Byte() = Nothing
                If xmpIndex >= 0 Then
                    Dim payload = segments(xmpIndex).Payload
                    existing = New Byte(payload.Length - JpegXmpSignature.Length - 1) {}
                    Buffer.BlockCopy(payload, JpegXmpSignature.Length, existing, 0, existing.Length)
                End If
                Dim packet = xmpBuilder(existing)
                If packet IsNot Nothing Then
                    newXmp = CombineBytes(JpegXmpSignature, packet)
                    If newXmp.Length > 65533 Then Throw New InvalidDataException("XMP passt nicht mehr in ein Segment: " & path)
                End If
            End If
            If iptcBuilder IsNot Nothing Then
                Dim existing = If(app13Index >= 0, segments(app13Index).Payload, Nothing)
                newApp13 = iptcBuilder(existing)
                If newApp13 IsNot Nothing AndAlso newApp13.Length > 65533 Then
                    Throw New InvalidDataException("IPTC passt nicht mehr in ein Segment: " & path)
                End If
            End If
            Dim exifSignature = Encoding.ASCII.GetBytes("Exif" & ChrW(0) & ChrW(0))
            Dim exifIndex = segments.FindIndex(Function(s) s.Marker = &HE1 AndAlso StartsWithBytes(s.Payload, exifSignature))
            ' Die Bewertung in den Aufnahmedaten: an Ort und Stelle, gleiche Laenge, nur wenn die
            ' Felder schon da sind und etwas anderes sagen.
            Dim newExif As Byte() = Nothing
            If exifRating.HasValue AndAlso exifIndex >= 0 Then
                Dim patched = DirectCast(segments(exifIndex).Payload.Clone(), Byte())
                If PatchExifRating(patched, exifSignature.Length, exifRating.Value) Then newExif = patched
            End If
            If newXmp Is Nothing AndAlso newApp13 Is Nothing AndAlso newExif Is Nothing Then Return False

            ' Der neue Kopf: vorhandene Segmente an ihrem Platz ersetzen, fehlende hinter EXIF
            ' (sonst hinter die fuehrenden APP0) einsetzen. Mit Bytes ist ein Eintrag neu; der Index
            ' nennt das Segment der Quelle, das er ersetzt (-1 beim Einfuegen) oder, ohne Bytes, das
            ' unveraendert kopiert wird.
            Dim output As New List(Of (Bytes As Byte(), SourceIndex As Integer))()
            Dim inserted As New List(Of Byte())()
            If newXmp IsNot Nothing AndAlso xmpIndex < 0 Then inserted.Add(BuildJpegSegment(&HE1, newXmp))
            If newApp13 IsNot Nothing AndAlso app13Index < 0 Then inserted.Add(BuildJpegSegment(&HED, newApp13))
            Dim leadingApp0 = 0
            While leadingApp0 < segments.Count AndAlso segments(leadingApp0).Marker = &HE0
                leadingApp0 += 1
            End While
            Dim insertAfter = If(exifIndex >= 0, exifIndex, leadingApp0 - 1)

            If insertAfter < 0 Then
                For Each item In inserted
                    output.Add((item, -1))
                Next
            End If
            For i = 0 To segments.Count - 1
                If i = xmpIndex AndAlso newXmp IsNot Nothing Then
                    output.Add((BuildJpegSegment(&HE1, newXmp), i))
                ElseIf i = app13Index AndAlso newApp13 IsNot Nothing Then
                    output.Add((BuildJpegSegment(&HED, newApp13), i))
                ElseIf i = exifIndex AndAlso newExif IsNot Nothing Then
                    output.Add((BuildJpegSegment(&HE1, newExif), i))
                Else
                    output.Add((Nothing, i))
                End If
                If i = insertAfter Then
                    For Each item In inserted
                        output.Add((item, -1))
                    Next
                End If
            Next

            Dim insertOffset = If(insertAfter < 0, 2L, segments(insertAfter).Offset + segments(insertAfter).TotalLength)
            Return WriteJpegHeader(path, segments, headerEnd, output, insertOffset)
        End Function

        ''' <summary>Schreibt das JPEG mit einem neuen Kopf; die Bilddaten und alles dahinter kommen
        ''' unveraendert aus der Datei. Nur unter der Sperre der Datei rufen.</summary>
        ''' <param name="output">Der Kopf der Reihe nach. Mit Bytes ist ein Eintrag neu und ersetzt das genannte
        ''' Segment der Quelle (-1: eingefuegt; leer: das Segment faellt weg), ohne Bytes wird es kopiert.</param>
        ''' <param name="insertOffset">Wo in der Quelle die eingefuegten Segmente stehen.</param>
        Private Shared Function WriteJpegHeader(path As String, segments As List(Of JpegHeaderSegment), headerEnd As Long,
                                                output As List(Of (Bytes As Byte(), SourceIndex As Integer)),
                                                insertOffset As Long) As Boolean
            ' Bilder hinter dem Hauptbild (Gain Map, grosse Vorschau) verschieben sich mit; ihr
            ' Verzeichnis bekommt die neuen Zahlen.
            Dim directoryPatch = JpegAttachmentService.PatchDirectory(path,
                output.Where(Function(entry) entry.Bytes IsNot Nothing).
                       Select(Function(entry) New JpegAttachmentService.HeaderChange With {
                           .Offset = If(entry.SourceIndex < 0, insertOffset, segments(entry.SourceIndex).Offset),
                           .OldLength = If(entry.SourceIndex < 0, 0L, segments(entry.SourceIndex).TotalLength),
                           .NewLength = entry.Bytes.Length}).ToList())

            ' Die Bildpunkte kommen unveraendert aus der Datei: ein eigenes Neuschreiben, das der
            ' Editor nicht fuer eine fremde Aenderung halten soll (OwnFileWrites).
            Return OwnFileWrites.RewriteMetadata(path,
                Sub(destination)
                    Using source As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                   64 * 1024, FileOptions.SequentialScan)
                        destination.WriteByte(&HFF)
                        destination.WriteByte(&HD8)
                        Dim buffer(64 * 1024 - 1) As Byte
                        For Each entry In output
                            If entry.Bytes IsNot Nothing Then
                                destination.Write(entry.Bytes, 0, entry.Bytes.Length)
                            Else
                                Dim segment = segments(entry.SourceIndex)
                                source.Seek(segment.Offset, SeekOrigin.Begin)
                                CopyKeywordBytes(source, destination, segment.TotalLength, buffer)
                            End If
                        Next
                        source.Seek(headerEnd, SeekOrigin.Begin)
                        source.CopyTo(destination, 64 * 1024)
                        directoryPatch?.WriteInto(destination)
                    End Using
                End Sub)
        End Function

        ''' <summary>Die Bewertung in Prozent, wie die Bildverwaltung von Windows sie neben den
        ''' Sternen fuehrt: 1, 25, 50, 75 und 99 fuer einen bis fuenf Sterne, 0 fuer keine.</summary>
        Friend Shared Function RatingToPercent(stars As Integer) As Integer
            Select Case stars
                Case Is <= 0 : Return 0
                Case 1 : Return 1
                Case 2 : Return 25
                Case 3 : Return 50
                Case 4 : Return 75
                Case Else : Return 99
            End Select
        End Function

        ''' <summary>Zieht die Bewertung in den Aufnahmedaten nach: Windows fuehrt sie dort in zwei
        ''' eigenen Feldern des ersten Verzeichnisses, 0x4746 in Sternen und 0x4749 in Prozent.
        ''' Blieben sie stehen, waehrend das XMP einen neuen Wert bekommt, truege die Datei zwei
        ''' Bewertungen, und je nach Leser gewaenne die alte.
        '''
        ''' Nur VORHANDENE Felder vom Typ SHORT mit einem Wert: der passt in die vier Byte des
        ''' Eintrags selbst, die Laenge des Blocks aendert sich also nicht. Angelegt wird nichts;
        ''' eine Datei ohne diese Felder traegt die Bewertung allein im XMP, und das lesen alle.</summary>
        ''' <returns>True, wenn sich ein Byte geaendert hat.</returns>
        Private Shared Function PatchExifRating(segment As Byte(), tiffStart As Integer, stars As Integer) As Boolean
            Dim changed = False
            Try
                If segment.Length < tiffStart + 8 Then Return False
                Dim littleEndian = segment(tiffStart) = AscW("I"c) AndAlso segment(tiffStart + 1) = AscW("I"c)
                Dim bigEndian = segment(tiffStart) = AscW("M"c) AndAlso segment(tiffStart + 1) = AscW("M"c)
                If Not littleEndian AndAlso Not bigEndian Then Return False
                Dim ifd0 = CLng(tiffStart) + ReadUInt32Endian(segment, tiffStart + 4, littleEndian)
                If ifd0 < 0 OrElse ifd0 + 2 > segment.Length Then Return False
                Dim count = ReadUInt16Endian(segment, CInt(ifd0), littleEndian)
                Dim wantedStars = Math.Max(0, Math.Min(5, stars))
                For i = 0 To count - 1
                    Dim entry = CInt(ifd0) + 2 + i * 12
                    If entry + 12 > segment.Length Then Exit For
                    Dim tag = ReadUInt16Endian(segment, entry, littleEndian)
                    If tag <> &H4746 AndAlso tag <> &H4749 Then Continue For
                    If ReadUInt16Endian(segment, entry + 2, littleEndian) <> 3 OrElse
                       ReadUInt32Endian(segment, entry + 4, littleEndian) <> 1UI Then Continue For
                    Dim wanted = If(tag = &H4746, wantedStars, RatingToPercent(wantedStars))
                    If ReadUInt16Endian(segment, entry + 8, littleEndian) = wanted Then Continue For
                    WriteUInt16Endian(segment, entry + 8, wanted, littleEndian)
                    changed = True
                Next
            Catch
                Return False
            End Try
            Return changed
        End Function

        Private Shared Sub CopyKeywordBytes(source As Stream, destination As Stream, count As Integer, buffer As Byte())
            Dim remaining = count
            While remaining > 0
                Dim read = source.Read(buffer, 0, Math.Min(buffer.Length, remaining))
                If read <= 0 Then Throw New EndOfStreamException()
                destination.Write(buffer, 0, read)
                remaining -= read
            End While
        End Sub

        Private Shared Function BuildJpegSegment(marker As Byte, payload As Byte()) As Byte()
            Dim length = payload.Length + 2
            Dim segment(payload.Length + 3) As Byte
            segment(0) = &HFF
            segment(1) = marker
            segment(2) = CByte((length >> 8) And &HFF)
            segment(3) = CByte(length And &HFF)
            Buffer.BlockCopy(payload, 0, segment, 4, payload.Length)
            Return segment
        End Function

        Private Shared Function IsJpegXmpSegment(segment As JpegHeaderSegment) As Boolean
            Return segment.Marker = &HE1 AndAlso StartsWithBytes(segment.Payload, JpegXmpSignature)
        End Function

        Private Shared ReadOnly JpegExtendedXmpSignature As Byte() = Encoding.ASCII.GetBytes("http://ns.adobe.com/xmp/extension/" & ChrW(0))

        ''' <summary>Ein Segment mit erweitertem XMP (Fortsetzung eines zu grossen Pakets).</summary>
        Private Shared Function IsJpegExtendedXmpSegment(segment As JpegHeaderSegment) As Boolean
            Return segment.Marker = &HE1 AndAlso StartsWithBytes(segment.Payload, JpegExtendedXmpSignature)
        End Function

        Private Shared Function IsJpegPhotoshopSegment(segment As JpegHeaderSegment) As Boolean
            Return segment.Marker = &HED AndAlso StartsWithBytes(segment.Payload, JpegPhotoshopSignature)
        End Function

        Private Shared Function StartsWithBytes(data As Byte(), prefix As Byte()) As Boolean
            If data Is Nothing OrElse data.Length < prefix.Length Then Return False
            For i = 0 To prefix.Length - 1
                If data(i) <> prefix(i) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Liest die Segmente bis zum Bildstrom (SOS). Der Bildstrom selbst wird nie
        ''' gelesen. False, wenn es kein JPEG ist oder der Kopf vorher abbricht.</summary>
        Private Shared Function ReadJpegHeaderSegments(path As String, segments As List(Of JpegHeaderSegment),
                                                       ByRef headerEnd As Long) As Boolean
            Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan)
                Dim header(3) As Byte
                If stream.Read(header, 0, 2) <> 2 OrElse header(0) <> &HFF OrElse header(1) <> &HD8 Then Return False
                While True
                    Dim offset = stream.Position
                    If stream.Read(header, 0, 2) <> 2 OrElse header(0) <> &HFF Then Return False
                    Dim marker = header(1)
                    If marker = &HDA Then
                        headerEnd = offset
                        Return True
                    End If
                    If marker = &HD9 Then Return False
                    If marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) OrElse marker = &HFF Then Return False
                    If stream.Read(header, 2, 2) <> 2 Then Return False
                    Dim length = (CInt(header(2)) << 8) Or CInt(header(3))
                    If length < 2 Then Return False
                    Dim segment As New JpegHeaderSegment With {.Marker = marker, .Offset = offset, .TotalLength = length + 2}
                    If marker = &HE1 OrElse marker = &HED Then
                        Dim payload(length - 3) As Byte
                        Dim read = 0
                        While read < payload.Length
                            Dim n = stream.Read(payload, read, payload.Length - read)
                            If n <= 0 Then Return False
                            read += n
                        End While
                        segment.Payload = payload
                    Else
                        stream.Seek(length - 2, SeekOrigin.Current)
                    End If
                    If stream.Position > stream.Length Then Return False
                    segments.Add(segment)
                End While
            End Using
            Return False
        End Function

        ' ---------------------------------------------------------------- IPTC

        ''' <summary>Eine Photoshop-Ressource im APP13: Signatur (meist "8BIM"), Kennung, Name in
        ''' der Rohform (Pascal-Zeichenkette samt Fuellbyte) und Inhalt.</summary>
        Private NotInheritable Class PhotoshopResource
            Public Signature As Byte()
            Public Id As Integer
            Public RawName As Byte()
            Public Data As Byte()
        End Class

        ''' <summary>Ein IPTC-Datensatz: Record, Nummer und Wert.</summary>
        Private NotInheritable Class IptcDataSet
            Public Record As Integer
            Public DataSet As Integer
            Public Value As Byte()
        End Class

        ''' <summary>Der neue Inhalt des APP13-Segments mit den Stichwoertern als IPTC 2:25, oder
        ''' Nothing, wenn nichts zu tun ist. Ist der vorhandene Block nicht sicher zerlegbar, wirft
        ''' sie (siehe <see cref="BuildPhotoshopIptcPayload"/>).
        '''
        ''' Drei Regeln: die uebrigen Datensaetze und Ressourcen bleiben, wie sie sind; nicht-ASCII
        ''' wird nur geschrieben, wenn der Block UTF-8 erklaert (1:90) oder noch gar keine
        ''' Zeichensatzangabe traegt, dann wird sie gesetzt; und eine vorhandene Pruefsumme
        ''' (Ressource 0x0425) wird neu gerechnet, sonst haelt ein anderes Programm den IPTC-Block
        ''' fuer veraltet und zieht ihm das XMP vor.
        '''
        ''' Der Standard begrenzt ein Stichwort auf 64 Byte. Laengere werden trotzdem ganz
        ''' geschrieben: gekuerzt kaeme beim naechsten Einlesen ein anderes Wort zurueck, und die
        ''' gaengigen Leser nehmen auch laengere an.</summary>
        Private Shared Function BuildKeywordPhotoshopPayload(existing As Byte(), keywords As List(Of String)) As Byte()
            Return BuildPhotoshopIptcPayload(existing,
                                             New Dictionary(Of Integer, List(Of String)) From {{25, keywords}})
        End Function

        ''' <summary>Der neue Inhalt des APP13-Segments, in dem die genannten Datensaetze von
        ''' Record 2 ERSETZT sind: je Nummer die neue Werteliste, eine leere Liste entfernt die
        ''' Nummer. Gemeinsamer Weg fuer Stichwoerter (2:25) und die beschreibenden Felder; die
        ''' Regeln stehen bei <see cref="BuildKeywordPhotoshopPayload"/>. Nothing, wenn nichts zu
        ''' tun ist; ist der vorhandene Block nicht sicher zerlegbar oder traegt er einen fremden
        ''' Zeichensatz, WIRFT sie (siehe <see cref="RewriteJpegXmpAndIptc"/>, alles oder nichts).</summary>
        Private Shared Function BuildPhotoshopIptcPayload(existing As Byte(),
                                                          replacements As Dictionary(Of Integer, List(Of String))) As Byte()
            Dim hasValues = replacements.Values.Any(Function(v) v IsNot Nothing AndAlso v.Count > 0)
            Dim resources As New List(Of PhotoshopResource)()
            If existing IsNot Nothing Then
                If Not ParsePhotoshopResources(existing, resources) Then Throw New InvalidDataException("Photoshop-Block nicht zerlegbar")
            ElseIf Not hasValues Then
                Return Nothing
            End If

            Dim iptcResource = resources.FirstOrDefault(Function(r) r.Id = &H404 AndAlso IsEightBim(r.Signature))
            Dim dataSets As New List(Of IptcDataSet)()
            If iptcResource IsNot Nothing Then
                If Not ParseIptcDataSets(iptcResource.Data, dataSets) Then Throw New InvalidDataException("IPTC-Block nicht zerlegbar")
            ElseIf Not hasValues Then
                Return Nothing
            End If

            dataSets.RemoveAll(Function(d) d.Record = 2 AndAlso replacements.ContainsKey(d.DataSet))

            Dim needsUtf8 = replacements.Values.Any(Function(list) list IsNot Nothing AndAlso
                                                        list.Any(Function(k) k.Any(Function(c) AscW(c) > 127)))
            Dim charset = dataSets.FirstOrDefault(Function(d) d.Record = 1 AndAlso d.DataSet = 90)
            If needsUtf8 Then
                If charset Is Nothing Then
                    Dim lastRecord1 = dataSets.FindLastIndex(Function(d) d.Record = 1)
                    dataSets.Insert(lastRecord1 + 1, New IptcDataSet With {.Record = 1, .DataSet = 90, .Value = IptcUtf8Marker})
                ElseIf Not charset.Value.SequenceEqual(IptcUtf8Marker) Then
                    Throw New InvalidDataException("IPTC-Block mit fremdem Zeichensatz")
                End If
            End If

            If hasValues AndAlso Not dataSets.Any(Function(d) d.Record = 2 AndAlso d.DataSet = 0) Then
                Dim afterRecord1 = dataSets.FindLastIndex(Function(d) d.Record < 2)
                dataSets.Insert(afterRecord1 + 1, New IptcDataSet With {.Record = 2, .DataSet = 0, .Value = {CByte(0), CByte(4)}})
            End If

            ' In aufsteigender Nummer, wie der Standard es fuer Record 2 erwartet.
            For Each pair In replacements.OrderBy(Function(p) p.Key)
                If pair.Value Is Nothing Then Continue For
                Dim number = pair.Key
                Dim insertAt = dataSets.FindIndex(Function(d) d.Record > 2 OrElse (d.Record = 2 AndAlso d.DataSet > number))
                If insertAt < 0 Then insertAt = dataSets.Count
                For Each entry In pair.Value
                    Dim value = Encoding.UTF8.GetBytes(entry)
                    If value.Length > 32767 Then Continue For
                    dataSets.Insert(insertAt, New IptcDataSet With {.Record = 2, .DataSet = number, .Value = value})
                    insertAt += 1
                Next
            Next

            Dim iptcBytes = SerializeIptcDataSets(dataSets)
            If iptcResource Is Nothing Then
                iptcResource = New PhotoshopResource With {
                    .Signature = Encoding.ASCII.GetBytes("8BIM"), .Id = &H404, .RawName = {CByte(0), CByte(0)}}
                resources.Add(iptcResource)
            End If
            iptcResource.Data = iptcBytes

            Dim digest = resources.FirstOrDefault(Function(r) r.Id = &H425 AndAlso IsEightBim(r.Signature))
            If digest IsNot Nothing Then digest.Data = MD5.HashData(iptcBytes)
            Return SerializePhotoshopResources(resources)
        End Function

        ''' <summary>Das Gegenstueck zu <see cref="ParsePhotoshopResources"/>, mit der Kennung davor.</summary>
        Private Shared Function SerializePhotoshopResources(resources As List(Of PhotoshopResource)) As Byte()
            Using result As New MemoryStream()
                result.Write(JpegPhotoshopSignature, 0, JpegPhotoshopSignature.Length)
                For Each resource In resources
                    result.Write(resource.Signature, 0, 4)
                    result.WriteByte(CByte((resource.Id >> 8) And &HFF))
                    result.WriteByte(CByte(resource.Id And &HFF))
                    result.Write(resource.RawName, 0, resource.RawName.Length)
                    Dim size = resource.Data.Length
                    result.WriteByte(CByte((size >> 24) And &HFF))
                    result.WriteByte(CByte((size >> 16) And &HFF))
                    result.WriteByte(CByte((size >> 8) And &HFF))
                    result.WriteByte(CByte(size And &HFF))
                    result.Write(resource.Data, 0, size)
                    If (size Mod 2) = 1 Then result.WriteByte(0)
                Next
                Return result.ToArray()
            End Using
        End Function

        Private Shared Function IsEightBim(signature As Byte()) As Boolean
            Return signature IsNot Nothing AndAlso signature.Length = 4 AndAlso
                   signature(0) = AscW("8"c) AndAlso signature(1) = AscW("B"c) AndAlso
                   signature(2) = AscW("I"c) AndAlso signature(3) = AscW("M"c)
        End Function

        ''' <summary>Zerlegt den Inhalt eines APP13 hinter der Kennung. False, sobald eine Laenge
        ''' ueber das Ende zeigt oder etwas anderes als eine Ressource folgt.</summary>
        Private Shared Function ParsePhotoshopResources(payload As Byte(), resources As List(Of PhotoshopResource)) As Boolean
            Dim pos = JpegPhotoshopSignature.Length
            While pos < payload.Length
                ' Fuellbytes am Ende kommen vor; sie gehoeren zu keiner Ressource.
                If payload.Skip(pos).All(Function(b) b = 0) Then Exit While
                If pos + 12 > payload.Length Then Return False
                Dim signature(3) As Byte
                Buffer.BlockCopy(payload, pos, signature, 0, 4)
                Dim sigText = Encoding.ASCII.GetString(signature)
                If sigText <> "8BIM" AndAlso sigText <> "8B64" AndAlso sigText <> "PHUT" AndAlso
                   sigText <> "AgHg" AndAlso sigText <> "DCSR" AndAlso sigText <> "MeSa" Then Return False
                Dim id = (CInt(payload(pos + 4)) << 8) Or CInt(payload(pos + 5))
                Dim nameLength = CInt(payload(pos + 6))
                Dim rawNameLength = nameLength + 1
                If (rawNameLength Mod 2) = 1 Then rawNameLength += 1
                Dim sizeAt = pos + 6 + rawNameLength
                If sizeAt + 4 > payload.Length Then Return False
                Dim rawName(rawNameLength - 1) As Byte
                Buffer.BlockCopy(payload, pos + 6, rawName, 0, rawNameLength)
                Dim size = (CLng(payload(sizeAt)) << 24) Or (CLng(payload(sizeAt + 1)) << 16) Or
                           (CLng(payload(sizeAt + 2)) << 8) Or CLng(payload(sizeAt + 3))
                Dim dataAt = sizeAt + 4
                If size < 0 OrElse dataAt + size > payload.Length Then Return False
                Dim data(CInt(size) - 1) As Byte
                Buffer.BlockCopy(payload, dataAt, data, 0, CInt(size))
                resources.Add(New PhotoshopResource With {.Signature = signature, .Id = id, .RawName = rawName, .Data = data})
                pos = dataAt + CInt(size)
                If (size Mod 2) = 1 Then pos += 1
            End While
            Return True
        End Function

        ''' <summary>Zerlegt einen IPTC-IIM-Block in Datensaetze. Erweiterte Laengen (Bit 15
        ''' gesetzt) werden abgelehnt: sie kommen bei Text nicht vor, und ein falsch gelesener
        ''' Block wuerde beim Zurueckschreiben zerstoert.</summary>
        Private Shared Function ParseIptcDataSets(data As Byte(), dataSets As List(Of IptcDataSet)) As Boolean
            Dim pos = 0
            While pos < data.Length
                If data(pos) = 0 AndAlso data.Skip(pos).All(Function(b) b = 0) Then Exit While
                If pos + 5 > data.Length OrElse data(pos) <> &H1C Then Return False
                Dim record = CInt(data(pos + 1))
                Dim number = CInt(data(pos + 2))
                Dim length = (CInt(data(pos + 3)) << 8) Or CInt(data(pos + 4))
                If (length And &H8000) <> 0 Then Return False
                If pos + 5 + length > data.Length Then Return False
                Dim value(length - 1) As Byte
                Buffer.BlockCopy(data, pos + 5, value, 0, length)
                dataSets.Add(New IptcDataSet With {.Record = record, .DataSet = number, .Value = value})
                pos += 5 + length
            End While
            Return True
        End Function

        Private Shared Function SerializeIptcDataSets(dataSets As List(Of IptcDataSet)) As Byte()
            Using result As New MemoryStream()
                For Each item In dataSets
                    result.WriteByte(&H1C)
                    result.WriteByte(CByte(item.Record))
                    result.WriteByte(CByte(item.DataSet))
                    result.WriteByte(CByte((item.Value.Length >> 8) And &HFF))
                    result.WriteByte(CByte(item.Value.Length And &HFF))
                    result.Write(item.Value, 0, item.Value.Length)
                Next
                Return result.ToArray()
            End Using
        End Function

        ' ---------------------------------------------------------------- PNG

        Private Const PngXmpKeyword As String = "XML:com.adobe.xmp"

        ''' <summary>PNG: der iTXt-Block mit dem Schluessel "XML:com.adobe.xmp" wird ersetzt oder
        ''' vor dem ersten IDAT eingesetzt. Geschrieben wird er immer unkomprimiert, wie es die
        ''' XMP-Spezifikation fuer PNG empfiehlt.</summary>
        Private Shared Function WritePngKeywords(path As String, change As KeywordChange) As Boolean
            Return RewritePngXmp(path, KeywordXmpBuilder(change))
        End Function

        ''' <summary>Das XMP eines PNG neu schreiben; der Bauer wie bei
        ''' <see cref="RewriteJpegXmpAndIptc"/>.</summary>
        Private Shared Function RewritePngXmp(path As String, xmpBuilder As Func(Of Byte(), Byte())) As Boolean
            SyncLock OwnFileWrites.RewriteLockFor(path)
                Return RewritePngXmpLocked(path, xmpBuilder)
            End SyncLock
        End Function

        Private Shared Function RewritePngXmpLocked(path As String, xmpBuilder As Func(Of Byte(), Byte())) As Boolean
            ' Ein Aufbau, der sich nicht sicher lesen laesst, WIRFT statt False zu melden: False
            ' heisst bei allen drei Formaten "nichts zu tun", und der Aufrufer muss beides
            ' unterscheiden koennen (ImageDescriptionService.Write).
            Dim bytes = File.ReadAllBytes(path)
            If Not IsPngBytes(bytes) Then Throw New InvalidDataException("kein PNG: " & path)

            Dim chunks As New List(Of (Offset As Integer, Length As Integer, Type As String))()
            Dim pos = 8
            While pos + 12 <= bytes.Length
                Dim dataLength = ReadInt32BE(bytes, pos)
                If dataLength < 0 OrElse pos + 12L + dataLength > bytes.Length Then Throw New InvalidDataException("PNG-Block ueber das Dateiende: " & path)
                Dim chunkType = Encoding.ASCII.GetString(bytes, pos + 4, 4)
                chunks.Add((pos, dataLength + 12, chunkType))
                pos += dataLength + 12
                If chunkType = "IEND" Then Exit While
            End While
            If chunks.Count = 0 OrElse chunks.Last().Type <> "IEND" Then Throw New InvalidDataException("PNG ohne IEND: " & path)
            ' Was hinter IEND haengt (ein angehaengter Film, Daten anderer Programme), gehoert zur
            ' Datei und wird unveraendert mitgeschrieben.
            Dim tail = pos

            Dim xmpIndex = -1
            Dim existing As Byte() = Nothing
            For i = 0 To chunks.Count - 1
                If chunks(i).Type <> "iTXt" Then Continue For
                Dim packet = ReadPngXmpPacket(bytes, chunks(i).Offset + 8, chunks(i).Length - 12)
                If packet Is Nothing Then Continue For
                xmpIndex = i
                existing = packet
                Exit For
            Next

            Dim newPacket = xmpBuilder(existing)
            If newPacket Is Nothing Then Return False

            Dim keywordBytes = Encoding.ASCII.GetBytes(PngXmpKeyword)
            Dim payload(keywordBytes.Length + 5 + newPacket.Length - 1) As Byte
            Buffer.BlockCopy(keywordBytes, 0, payload, 0, keywordBytes.Length)
            ' Null hinter dem Schluessel, Kompression aus, Methode 0, leere Sprache, leere Uebersetzung.
            Buffer.BlockCopy(newPacket, 0, payload, keywordBytes.Length + 5, newPacket.Length)
            Dim newChunk = CreatePngChunk("iTXt", payload)

            Dim insertBefore = If(xmpIndex >= 0, xmpIndex, chunks.FindIndex(Function(c) c.Type = "IDAT"))
            If insertBefore < 0 Then Throw New InvalidDataException("PNG ohne IDAT: " & path)
            Return OwnFileWrites.RewriteMetadata(path,
                Sub(destination)
                    destination.Write(bytes, 0, 8)
                    For i = 0 To chunks.Count - 1
                        If i = insertBefore Then destination.Write(newChunk, 0, newChunk.Length)
                        If i = xmpIndex Then Continue For
                        destination.Write(bytes, chunks(i).Offset, chunks(i).Length)
                    Next
                    destination.Write(bytes, tail, bytes.Length - tail)
                End Sub)
        End Function

        ''' <summary>Das XMP-Paket aus einem iTXt-Block, oder Nothing, wenn der Block etwas anderes
        ''' traegt. Ein komprimierter Block wird entpackt.</summary>
        Private Shared Function ReadPngXmpPacket(bytes As Byte(), dataStart As Integer, dataLength As Integer) As Byte()
            Dim keywordBytes = Encoding.ASCII.GetBytes(PngXmpKeyword)
            If dataLength < keywordBytes.Length + 5 Then Return Nothing
            For i = 0 To keywordBytes.Length - 1
                If bytes(dataStart + i) <> keywordBytes(i) Then Return Nothing
            Next
            Dim pos = dataStart + keywordBytes.Length
            If bytes(pos) <> 0 Then Return Nothing
            Dim compressed = bytes(pos + 1) = 1
            pos += 3
            Dim dataEnd = dataStart + dataLength
            ' Sprache und uebersetzter Schluessel, je mit Null abgeschlossen.
            For field = 1 To 2
                While pos < dataEnd AndAlso bytes(pos) <> 0
                    pos += 1
                End While
                pos += 1
            Next
            If pos > dataEnd Then Return Nothing
            Dim text(dataEnd - pos - 1) As Byte
            Buffer.BlockCopy(bytes, pos, text, 0, text.Length)
            If Not compressed Then Return text
            Using input As New MemoryStream(text), inflater As New ZLibStream(input, CompressionMode.Decompress), output As New MemoryStream()
                inflater.CopyTo(output)
                Return output.ToArray()
            End Using
        End Function

        ' ---------------------------------------------------------------- WebP

        ''' <summary>WebP: der Block "XMP " wird ersetzt oder hinten angehaengt, im VP8X-Kopf wird
        ''' das XMP-Flag gesetzt. Fehlt der VP8X-Kopf (einfaches WebP), entsteht einer aus der
        ''' Bildgroesse. Anders als WithWebpMetadata bleibt das Farbprofil (ICCP) stehen: hier wird
        ''' nicht neu kodiert, die Bildpunkte gehoeren noch zu ihm.</summary>
        Private Shared Function WriteWebpKeywords(path As String, change As KeywordChange) As Boolean
            Return RewriteWebpXmp(path, KeywordXmpBuilder(change))
        End Function

        ''' <summary>Das XMP eines WebP neu schreiben; der Bauer wie bei
        ''' <see cref="RewriteJpegXmpAndIptc"/>.</summary>
        Private Shared Function RewriteWebpXmp(path As String, xmpBuilder As Func(Of Byte(), Byte())) As Boolean
            SyncLock OwnFileWrites.RewriteLockFor(path)
                Return RewriteWebpXmpLocked(path, xmpBuilder)
            End SyncLock
        End Function

        Private Shared Function RewriteWebpXmpLocked(path As String, xmpBuilder As Func(Of Byte(), Byte())) As Boolean
            Dim bytes = File.ReadAllBytes(path)
            ' Wie bei PNG: ein Aufbau, der sich nicht sicher lesen laesst, WIRFT; False heisst
            ' "nichts zu tun".
            Dim chunks = ReadWebpChunks(bytes)
            If chunks.Count = 0 Then Throw New InvalidDataException("WebP-Aufbau nicht lesbar: " & path)
            ' Nur weiter, wenn die Bloecke die ganze Datei abdecken; sonst ginge beim Neuschreiben
            ' etwas verloren, das ReadWebpChunks nicht erkannt hat.
            Dim covered = 12L
            For Each chunk In chunks
                covered += 8 + chunk.Data.Length + (chunk.Data.Length Mod 2)
            Next
            If covered <> bytes.Length Then Throw New InvalidDataException("WebP-Bloecke decken die Datei nicht ab: " & path)

            Dim xmpChunk = chunks.FirstOrDefault(Function(c) c.Type = "XMP ")
            Dim newPacket = xmpBuilder(If(xmpChunk?.Data, Nothing))
            If newPacket Is Nothing Then Return False

            If xmpChunk IsNot Nothing Then
                xmpChunk.Data = newPacket
            Else
                chunks.Add(New WebpChunk With {.Type = "XMP ", .Data = newPacket})
            End If

            Dim vp8x = chunks.FirstOrDefault(Function(c) c.Type = "VP8X")
            If vp8x IsNot Nothing Then
                If vp8x.Data.Length < 10 Then Throw New InvalidDataException("WebP-Kopf VP8X zu kurz: " & path)
                vp8x.Data(0) = CByte(vp8x.Data(0) Or &H4)
            Else
                Dim imageChunk = chunks.FirstOrDefault(Function(c) c.Type = "VP8 " OrElse c.Type = "VP8L")
                If imageChunk Is Nothing Then Throw New InvalidDataException("WebP ohne Bildblock: " & path)
                Dim size = ReadWebpImageSize(imageChunk)
                If size.Width <= 0 OrElse size.Height <= 0 Then Throw New InvalidDataException("WebP-Bildgroesse nicht lesbar: " & path)
                Dim flags As Byte = &H4
                If chunks.Any(Function(c) c.Type = "ALPH") Then flags = CByte(flags Or &H10)
                If imageChunk.Type = "VP8L" AndAlso imageChunk.Data.Length >= 5 AndAlso (imageChunk.Data(4) And &H10) <> 0 Then
                    flags = CByte(flags Or &H10)
                End If
                chunks.Insert(0, CreateWebpVp8xChunk(flags, size.Width, size.Height))
            End If

            Dim result = BuildWebpFile(chunks)
            Return OwnFileWrites.RewriteMetadata(path, Sub(destination) destination.Write(result, 0, result.Length))
        End Function

        ' ---------------------------------------------------------------- Speichern

        ''' <summary>Nach SaveImage: die eigenen und die KI-Stichwoerter der Quelle aus dem Katalog in
        ''' die Zieldatei, je nach Einstellung (<see cref="KeywordFileWriter.ApplyOnSave"/>). Ein
        ''' Fehlschlag laesst das Speichern nicht scheitern, das Bild steht dann schon auf der Platte
        ''' (wie beim Urheberrechtshinweis).</summary>
        ''' <param name="noteTarget">False fuer eine Kopie im temporaeren Ordner.</param>
        Private Shared Sub ApplyCatalogKeywords(sourcePath As String, targetPath As String, Optional noteTarget As Boolean = True)
            Try
                KeywordFileWriter.ApplyOnSave(sourcePath, targetPath, noteTarget)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.Keywords", ex)
            End Try
        End Sub

    End Class

End Namespace
