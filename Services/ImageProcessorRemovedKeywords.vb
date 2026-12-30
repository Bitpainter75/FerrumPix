Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text

' Stichwoerter, die der Anwender in FerrumPix entfernt hat und die in der Quelldatei noch stehen
' (LibraryService.GetRemovedKeywords): sie gehoeren nicht in eine neue Datei.
'
' DER UNTERSCHIED ZU ImageProcessorUnselectedMetadata.vb: dort sind ALLE Stichwoerter abgewaehlt, und
' ein Block, der sich nicht bereinigen laesst, faellt weg. Hier gehen einzelne Woerter, und alles
' daneben ist gewollt. Laesst sich ein Block nicht lesen, bleibt er deshalb, wie er ist, samt dem Wort,
' und das Protokoll haelt es fest.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>Die entfernten Woerter, die mit den Aufnahmedaten der Quelle in die neue Datei
        ''' gingen. Ausgenommen sind KI-Stichwoerter von uns: ihr Wort in der Datei ist nicht das
        ''' entfernte. Leer, wenn der Schalter fuer Stichwoerter aus ist, dann gehen ohnehin alle.
        ''' Wirft nie.</summary>
        Private Shared Function RemovedKeywordsOf(sourcePath As String, parts As SavedMetadataParts) As List(Of String)
            If (parts And SavedMetadataParts.Keywords) = 0 OrElse LibraryService.IsServerPseudoPath(sourcePath) Then Return New List(Of String)()
            Try
                Dim library = LibraryService.Instance
                Dim words = library.GetRemovedKeywords(sourcePath).Words(KeywordSource.ImageFile)
                If words.Count = 0 Then Return words
                words = LibraryService.WithoutWords(words, library.GetAiFileRecord(sourcePath).Words)
                If KeywordFileWriter.ConfiguredAiFields() <> KeywordFileFields.None Then words = LibraryService.WithoutWords(words, library.GetAiTagXmpWords(sourcePath))
                Return words
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemovedKeywords", ex)
                Return New List(Of String)()
            End Try
        End Function

        ''' <summary>Nimmt die Woerter aus einer eben geschriebenen JPEG-, PNG- oder WebP-Datei: aus dem
        ''' XMP samt den Feldern mit Pfaden, aus IPTC und aus den Stichwoertern von Windows im EXIF. Beim
        ''' JPEG XL geschieht das vor dem Schreiben an den Bloecken, TIFF bekommt keine Stichwoerter.
        ''' Wirft nie.</summary>
        Private Shared Sub RemoveWordsFromSavedFile(path As String, words As List(Of String))
            If words.Count = 0 OrElse Not CanWriteKeywordsInto(path) Then Return
            Dim attempt = Sub(rewrite As Action)
                              Try
                                  rewrite()
                              Catch ex As Exception
                                  DiagnosticLogService.LogException("Save.RemovedKeywords", ex)
                              End Try
                          End Sub
            If GeotagService.IsJpegPath(path) Then
                ' Einzeln: laesst sich einer der Bloecke nicht zerlegen, gehen die Woerter aus den anderen.
                attempt(Sub() RewriteJpegXmpAndIptc(path, Function(xmp) XmpWithoutWords(xmp, words), Nothing))
                attempt(Sub() RewriteJpegXmpAndIptc(path, Function(xmp) Nothing, Function(iptc) IptcWithoutWords(iptc, words)))
                attempt(Sub() CopyrightService.RemoveKeywordsFromJpeg(path, words))
            Else
                attempt(Sub() RewriteBlocks(path, Function(type, data) BlockWithoutWords(type, data, words)))
            End If
            ExifService.Invalidate(path)
        End Sub

        ''' <summary>Ein Block aus PNG oder WebP ohne die Woerter; Nothing, wenn er bleibt, wie er ist.</summary>
        Private Shared Function BlockWithoutWords(blockType As String, data As Byte(), words As List(Of String)) As Byte()
            Try
                Select Case blockType
                    Case "XMP "
                        Return XmpWithoutWords(data, words)
                    Case "EXIF"
                        Return ExifWithoutWords(data, words)
                    Case "eXIf"
                        Dim exif = ExifWithoutWords(data, words)
                        Return If(exif Is Nothing, Nothing, CreatePngChunk("eXIf", exif))
                    Case "iTXt", "tEXt", "zTXt"
                        Return PngTextWithoutWords(blockType, data, words)
                End Select
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemovedKeywords", ex)
            End Try
            Return Nothing
        End Function

        Private Shared Function Inflate(data As Byte()) As Byte()
            Using input As New MemoryStream(data), inflater As New ZLibStream(input, CompressionMode.Decompress), output As New MemoryStream()
                inflater.CopyTo(output)
                Return output.ToArray()
            End Using
        End Function

        Private Shared Function Deflate(data As Byte()) As Byte()
            Using output As New MemoryStream()
                Using deflater As New ZLibStream(output, CompressionLevel.Optimal, leaveOpen:=True)
                    deflater.Write(data, 0, data.Length)
                End Using
                Return output.ToArray()
            End Using
        End Function

        ''' <summary>Ein Textblock im PNG ohne die Woerter: XMP, "Raw profile" oder die einfache Liste
        ''' "Keywords". Eine leere Folge, wenn er ganz wegfaellt.</summary>
        Private Shared Function PngTextWithoutWords(chunkType As String, data As Byte(), words As List(Of String)) As Byte()
            Dim keywordEnd = Array.IndexOf(data, CByte(0))
            If keywordEnd < 0 Then Return Nothing
            Dim keyword = Encoding.Latin1.GetString(data, 0, keywordEnd).Trim()
            If chunkType = "iTXt" AndAlso keyword = PngXmpKeyword Then
                Dim xmp = XmpWithoutWords(ReadPngXmpPacket(data, 0, data.Length), words)
                ' Schluessel, Null, Kompression aus, Methode 0, leere Sprache, leere Uebersetzung.
                Return If(xmp Is Nothing, Nothing, CreatePngChunk("iTXt", CombineBytes(Encoding.ASCII.GetBytes(PngXmpKeyword & New String(ChrW(0), 5)), xmp)))
            End If
            If keyword.StartsWith("Raw profile type ", StringComparison.OrdinalIgnoreCase) Then
                Return CleanedRawProfile(chunkType, data, keywordEnd, keyword,
                                         Function(profile) ExifWithoutWords(profile, words),
                                         Function(profile) IptcWithoutWords(profile, words),
                                         Function(descriptions) KeywordXmpFields.RemoveWords(descriptions, words))
            End If
            ' Die einfache Liste: Woerter durch Komma oder Strichpunkt getrennt.
            If chunkType = "iTXt" OrElse Not keyword.Equals("keywords", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim compressed = chunkType = "zTXt"
            Dim bodyStart = keywordEnd + If(compressed, 2, 1)
            If bodyStart >= data.Length Then Return Nothing
            Dim body = data.Skip(bodyStart).ToArray()
            Dim text = Encoding.Latin1.GetString(If(compressed, Inflate(body), body))
            Dim list = ListWithoutWords(text, words, If(text.Contains(";"c), ";"c, ","c))
            If list Is Nothing Then Return Nothing
            If list.Length = 0 Then Return Array.Empty(Of Byte)()
            body = Encoding.Latin1.GetBytes(list)
            Return CreatePngChunk(chunkType, CombineBytes(data.Take(bodyStart).ToArray(), If(compressed, Deflate(body), body)))
        End Function

        ''' <summary>Eine Liste in einem Text ohne die Woerter, sonst Zeichen fuer Zeichen gleich;
        ''' Nothing, wenn keines darin steht.</summary>
        Friend Shared Function ListWithoutWords(text As String, words As List(Of String), separator As Char) As String
            Dim entries = text.Split(separator)
            Dim kept = entries.Where(Function(entry) Not IsOneOf(entry, words)).ToList()
            If kept.Count = entries.Length Then Return Nothing
            If kept.All(Function(entry) entry.Trim().Length = 0) Then Return ""
            Return String.Join(separator, kept).TrimStart()
        End Function

        Private Shared Function IsOneOf(entry As String, words As List(Of String)) As Boolean
            Dim leaf = LibraryService.NormalizeKeyword(entry)
            Return leaf.Length > 0 AndAlso words.Contains(leaf, StringComparer.OrdinalIgnoreCase)
        End Function

        ''' <summary>Das XMP-Paket ohne die Woerter; Nothing, wenn keines darin steht oder es sich nicht
        ''' lesen laesst.</summary>
        Private Shared Function XmpWithoutWords(xmp As Byte(), words As List(Of String)) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 OrElse words.Count = 0 Then Return Nothing
            Try
                Return BuildEditedXmpPacket(xmp, createPacket:=False, edit:=Function(descriptions, target) KeywordXmpFields.RemoveWords(descriptions, words))
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemovedKeywords.Xmp", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein EXIF-Block, mit oder ohne den Vorspann "Exif", ohne die Woerter im Feld von
        ''' Windows; Nothing, wenn keines darin steht oder er sich nicht lesen laesst.</summary>
        Private Shared Function ExifWithoutWords(block As Byte(), words As List(Of String)) As Byte()
            If block Is Nothing OrElse block.Length = 0 OrElse words.Count = 0 Then Return Nothing
            Try
                Dim tiff = WithoutExifPreamble(block)
                Dim result = CopyrightService.RemoveKeywordsFromTiff(tiff, words)
                If result Is Nothing OrElse tiff.Length = block.Length Then Return result
                Return CombineBytes(block.Take(block.Length - tiff.Length).ToArray(), result)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemovedKeywords.Exif", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>IPTC ohne die Woerter (2:25), nackt oder als Photoshop-Ressourcen mit und ohne
        ''' Kennung. Alle anderen Datensaetze bleiben Byte fuer Byte, auch in einem anderen Zeichensatz.
        ''' Nothing, wenn keines der Woerter darin steht.</summary>
        Private Shared Function IptcWithoutWords(block As Byte(), words As List(Of String)) As Byte()
            If block Is Nothing OrElse block.Length = 0 Then Return Nothing
            If block(0) = &H1C Then Return DataSetsWithoutWords(block, words)

            Dim hasSignature = StartsWithBytes(block, 0, JpegPhotoshopSignature)
            Dim resources As New List(Of PhotoshopResource)()
            If Not ParsePhotoshopResources(If(hasSignature, block, CombineBytes(JpegPhotoshopSignature, block)), resources) Then
                Throw New InvalidDataException("Photoshop-Block nicht zerlegbar")
            End If
            Dim iptc = resources.FirstOrDefault(Function(r) r.Id = &H404 AndAlso IsEightBim(r.Signature))
            Dim cleaned = If(iptc Is Nothing, Nothing, DataSetsWithoutWords(iptc.Data, words))
            If cleaned Is Nothing Then Return Nothing
            iptc.Data = cleaned
            Dim digest = resources.FirstOrDefault(Function(r) r.Id = &H425 AndAlso IsEightBim(r.Signature))
            If digest IsNot Nothing Then digest.Data = MD5.HashData(cleaned)
            Dim result = SerializePhotoshopResources(resources)
            Return If(hasSignature, result, result.Skip(JpegPhotoshopSignature.Length).ToArray())
        End Function

        Private Shared Function DataSetsWithoutWords(iptc As Byte(), words As List(Of String)) As Byte()
            Dim dataSets As New List(Of IptcDataSet)()
            If Not ParseIptcDataSets(iptc, dataSets) Then Throw New InvalidDataException("IPTC-Block nicht zerlegbar")
            Dim removed = dataSets.RemoveAll(Function(d) d.Record = 2 AndAlso d.DataSet = 25 AndAlso IsOneOf(IptcText(d.Value), words))
            Return If(removed = 0, Nothing, SerializeIptcDataSets(dataSets))
        End Function

        ''' <summary>UTF-8, wenn es gueltiges ist, sonst Latin-1; nur zum Vergleichen.</summary>
        Private Shared Function IptcText(value As Byte()) As String
            Try
                Return New UTF8Encoding(False, throwOnInvalidBytes:=True).GetString(value)
            Catch ex As DecoderFallbackException
                Return Encoding.Latin1.GetString(value)
            End Try
        End Function

    End Class

End Namespace
