Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports MetadataExtractor.Formats.Exif

' Was in den Schaltern "Uebernehmen" abgewaehlt ist, aus den eingelesenen Aufnahmedaten der Quelle
' heraus, BEVOR die neue Datei geschrieben wird: PNG, WebP, TIFF und JPEG XL. Beim JPEG geschieht
' dasselbe nach dem Schreiben an der fertigen Datei (CarryShownMetadataIntoSavedFile).
' Gerechnet wird nur im Speicher; die Quelle wird nie angefasst. Kein eigener Zustand.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>Die Angaben, deren Schalter aus ist, als Auftrag zum Entfernen.</summary>
        Private Shared Function UnselectedFields(parts As SavedMetadataParts) As MetadataRemovalFields
            Dim removal = MetadataRemovalFields.None
            If (parts And SavedMetadataParts.Rating) = 0 Then removal = removal Or MetadataRemovalFields.Rating
            If (parts And SavedMetadataParts.ColorLabel) = 0 Then removal = removal Or MetadataRemovalFields.ColorLabel
            If (parts And SavedMetadataParts.PickState) = 0 Then removal = removal Or MetadataRemovalFields.PickState
            If (parts And SavedMetadataParts.Keywords) = 0 Then removal = removal Or MetadataRemovalFields.Keywords
            If (parts And SavedMetadataParts.Description) = 0 Then removal = removal Or MetadataRemovalFields.Description
            If (parts And SavedMetadataParts.Copyright) = 0 Then removal = removal Or MetadataRemovalFields.Copyright
            If (parts And SavedMetadataParts.Place) = 0 Then removal = removal Or MetadataRemovalFields.Place
            Return removal
        End Function

        ''' <summary>Sterne, Etikett und Markierung, die der Anwender in FerrumPix weggenommen hat und
        ''' die in der Quelldatei noch stehen: sie gehoeren so wenig in die neue Datei wie eine
        ''' abgewaehlte Angabe. Was der Katalog nur noch nicht gelesen hat, zaehlt nicht dazu
        ''' (<see cref="LibraryService.GetDeliberatelyRemovedMarks"/>), auch nicht ein Wert, den
        ''' FerrumPix nicht versteht, etwa ein Etikett ohne bekannte Farbe. Wirft nie.</summary>
        Private Shared Function DeliberatelyRemovedFields(sourcePath As String, parts As SavedMetadataParts) As MetadataRemovalFields
            Dim removal = MetadataRemovalFields.None
            If (parts And (SavedMetadataParts.Rating Or SavedMetadataParts.ColorLabel Or SavedMetadataParts.PickState)) = 0 Then Return removal
            Try
                Dim file = ExifService.ReadExif(sourcePath)
                If file Is Nothing Then Return removal
                Dim removed = LibraryService.Instance.GetDeliberatelyRemovedMarks(
                    sourcePath, New FileMarks(file.XmpRating, file.XmpColorLabel, file.XmpPickState))
                If (parts And SavedMetadataParts.Rating) <> 0 AndAlso (removed And CatalogField.Rating) <> 0 Then removal = removal Or MetadataRemovalFields.Rating
                If (parts And SavedMetadataParts.ColorLabel) <> 0 AndAlso (removed And CatalogField.ColorLabel) <> 0 Then removal = removal Or MetadataRemovalFields.ColorLabel
                If (parts And SavedMetadataParts.PickState) <> 0 AndAlso (removed And CatalogField.PickState) <> 0 Then removal = removal Or MetadataRemovalFields.PickState
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemovedMarks", ex)
            End Try
            Return removal
        End Function

        ''' <summary>PNG und WebP: die Bloecke der Quelle ohne die genannten Angaben. Die Segmente
        ''' fuer ein JPEG bleiben unberuehrt, dort raeumt der Schritt nach dem Schreiben auf.</summary>
        Private Shared Sub RemoveFromSourceMetadata(metadata As SourceMetadata, removal As MetadataRemovalFields)
            If metadata Is Nothing OrElse removal = MetadataRemovalFields.None Then Return
            If metadata.PngChunks IsNot Nothing Then
                metadata.PngChunks = metadata.PngChunks.Select(Function(c) WithoutFieldsInPngChunk(c, removal)).
                                                        Where(Function(c) c IsNot Nothing).ToList()
            End If
            If metadata.WebpChunks IsNot Nothing Then
                For Each chunk In metadata.WebpChunks
                    If chunk.Type = "EXIF" Then chunk.Data = WithoutExifFields(chunk.Data, removal)
                    If chunk.Type = "XMP " Then chunk.Data = WithoutXmpFields(chunk.Data, removal)
                Next
                metadata.WebpChunks = metadata.WebpChunks.Where(Function(c) c.Data IsNot Nothing).ToList()
            End If
        End Sub

        ''' <summary>TIFF: die einzeln gelesenen Felder ohne die genannten Angaben. Ein TIFF bekommt
        ''' nur EXIF, also zaehlen hier allein Ort und Copyright.</summary>
        Private Shared Sub RemoveFromExifFields(fields As ExifBuilderService.ExifFieldSet, removal As MetadataRemovalFields)
            If fields Is Nothing Then Return
            If (removal And MetadataRemovalFields.Place) <> 0 Then fields.HasGps = False
            If (removal And MetadataRemovalFields.Copyright) <> 0 AndAlso fields.Ifd0 IsNot Nothing Then
                fields.Ifd0.RemoveAll(Function(f) f.Tag = ExifDirectoryBase.TagCopyright)
            End If
        End Sub

        ''' <summary>Der EXIF-Block (nackte TIFF-Bytes) ohne Koordinate, Copyright und
        ''' Stichwoerter (XPKeywords), soweit sie genannt sind; Kamera, Zeit und alles andere bleiben.
        '''
        ''' LIEBER KEIN BLOCK ALS EINER MIT DER ABGEWAEHLTEN ANGABE: die Entferner melden
        ''' "stand nicht drin" und "Block nicht lesbar" gleich. Deshalb wird das Ergebnis gelesen;
        ''' steht die Angabe noch darin oder laesst es sich nicht lesen, faellt der Block weg
        ''' (Nothing), und das Protokoll haelt es fest.</summary>
        Private Shared Function WithoutExifFields(tiff As Byte(), removal As MetadataRemovalFields) As Byte()
            Dim removePlace = (removal And MetadataRemovalFields.Place) <> 0
            Dim removeCopyright = (removal And MetadataRemovalFields.Copyright) <> 0
            Dim removeKeywords = (removal And MetadataRemovalFields.Keywords) <> 0
            If tiff Is Nothing OrElse tiff.Length = 0 OrElse Not (removePlace OrElse removeCopyright OrElse removeKeywords) Then Return tiff
            Try
                Dim result = tiff
                If removePlace Then result = If(GeotagService.RemoveGpsFromTiff(result), result)
                If removeCopyright Then result = If(CopyrightService.SetCopyrightInTiff(result, ""), result)
                If removeKeywords Then result = If(CopyrightService.RemoveKeywordsFromTiff(result), result)
                Dim directories = New ExifReader().Extract(New MetadataExtractor.IO.ByteArrayReader(result), 0)
                Dim placeLeft = removePlace AndAlso directories.OfType(Of GpsDirectory)().Any(Function(d) d.GetGeoLocation() IsNot Nothing)
                Dim copyrightLeft = removeCopyright AndAlso directories.OfType(Of ExifIfd0Directory)().
                    Any(Function(d) Not String.IsNullOrWhiteSpace(d.GetDescription(ExifDirectoryBase.TagCopyright)))
                Dim keywordsLeft = removeKeywords AndAlso CopyrightService.HasKeywords(directories)
                If Not placeLeft AndAlso Not copyrightLeft AndAlso Not keywordsLeft Then Return result
                DiagnosticLogService.LogAlways("Save.RemoveMetadata", "EXIF-Block weggelassen: abgewaehlte Angabe laesst sich nicht entfernen")
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemoveMetadata.Exif", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Das XMP-Paket ohne die genannten Angaben, mit denselben Feldern wie bei
        ''' "Metadaten entfernen". Ein Paket, das sich nicht zerlegen laesst, faellt weg (Nothing):
        ''' ob die abgewaehlte Angabe darin steht, liesse sich nicht sagen.</summary>
        Private Shared Function WithoutXmpFields(xmp As Byte(), removal As MetadataRemovalFields) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 OrElse removal = MetadataRemovalFields.None Then Return xmp
            Try
                Return If(BuildEditedXmpPacket(xmp, createPacket:=False,
                                               edit:=Function(descriptions, target) CatalogMetadataService.RemoveFromXmp(descriptions, removal)), xmp)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemoveMetadata.Xmp", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Der EXIF-Block mit dem Ort der Beistelldatei: geloescht ohne Koordinate, korrigiert mit
        ''' der neuen, aber nur, wo der Block schon eine trug. Laesst sich die alte nicht entfernen,
        ''' faellt der Block weg (<see cref="WithoutExifFields"/>).</summary>
        Private Shared Function ExifWithSidecarPlace(tiff As Byte(), place As SidecarPlace) As Byte()
            If tiff Is Nothing OrElse tiff.Length = 0 OrElse place.Origin = PlaceOrigin.Image Then Return tiff
            Dim cleaned = WithoutExifFields(tiff, MetadataRemovalFields.Place)
            If cleaned Is Nothing OrElse cleaned Is tiff OrElse place.Origin <> PlaceOrigin.Sidecar Then Return cleaned
            Return If(GeotagService.AppendGpsToTiff(cleaned, place.Latitude, place.Longitude, place.Altitude), cleaned)
        End Function

        ''' <summary>Das XMP-Paket mit dem Ort der Beistelldatei, nach derselben Regel wie
        ''' <see cref="ExifWithSidecarPlace"/>; Ort und Land gehen mit heraus, wenn sie zur alten
        ''' Koordinate gehoeren.</summary>
        Private Shared Function XmpWithSidecarPlace(xmp As Byte(), place As SidecarPlace) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 OrElse place.Origin = PlaceOrigin.Image Then Return xmp
            If place.Origin = PlaceOrigin.Removed Then Return WithoutXmpFields(xmp, MetadataRemovalFields.Place)
            Try
                Return If(BuildEditedXmpPacket(xmp, createPacket:=False,
                                               edit:=Function(descriptions, target)
                                                         Dim all = descriptions.ToList()
                                                         Dim hadPlace = CatalogMetadataService.RemoveCoordinatesFromXmp(all)
                                                         Dim changed = hadPlace
                                                         If place.NamesOutdated Then changed = CatalogMetadataService.RemoveFromXmp(all, MetadataRemovalFields.Place) OrElse changed
                                                         If hadPlace Then ExifService.SetXmpCoordinates(target, place.Latitude, place.Longitude, place.Altitude)
                                                         Return changed
                                                     End Function), xmp)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.SidecarPlace.Xmp", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein Metadatenblock eines PNG mit dem Ort der Beistelldatei, oder Nothing, wenn er wegfaellt.
        ''' Aus den alten Textbloecken geht der Ort nur heraus.</summary>
        Private Shared Function PngChunkWithSidecarPlace(chunk As Byte(), place As SidecarPlace) As Byte()
            If place.Origin = PlaceOrigin.Image OrElse chunk.Length <= 12 Then Return chunk
            Dim chunkType = Text.Encoding.ASCII.GetString(chunk, 4, 4)
            Dim data = chunk.Skip(8).Take(chunk.Length - 12).ToArray()
            If chunkType = "eXIf" Then
                Dim tiff = ExifWithSidecarPlace(data, place)
                Return If(tiff Is Nothing, Nothing, CreatePngChunk("eXIf", tiff))
            End If
            If chunkType = "iTXt" AndAlso StartsWithBytes(data, Text.Encoding.ASCII.GetBytes(PngXmpKeyword & ChrW(0))) Then
                Try
                    Dim xmp = XmpWithSidecarPlace(ReadPngXmpPacket(data, 0, data.Length), place)
                    Return If(xmp Is Nothing, Nothing, CreatePngChunk("iTXt", CombineBytes(Text.Encoding.ASCII.GetBytes(PngXmpKeyword & New String(ChrW(0), 5)), xmp)))
                Catch ex As Exception
                    DiagnosticLogService.LogException("Save.SidecarPlace.Png", ex)
                    Return Nothing
                End Try
            End If
            Return WithoutFieldsInPngChunk(chunk, MetadataRemovalFields.Place)
        End Function

        Private Shared Function WebpChunkWithSidecarPlace(chunk As WebpChunk, place As SidecarPlace) As WebpChunk
            If place.Origin = PlaceOrigin.Image Then Return chunk
            Return New WebpChunk With {.Type = chunk.Type,
                .Data = If(chunk.Type = "EXIF", ExifWithSidecarPlace(WithoutExifPreamble(chunk.Data), place), XmpWithSidecarPlace(chunk.Data, place))}
        End Function

        ''' <summary>Der Ort eines geoeffneten Dokuments (.fpx) in der fertigen Datei. Gespeichert wird aus dem
        ''' ausgepackten Grundbild, und das traegt den alten Ort weiter; die Korrektur oder Loeschung steht
        ''' neben dem Dokument. Ein geloeschter oder abgewaehlter geht hier aus JPEG, PNG und WebP heraus, ein
        ''' korrigierter kommt hier ins JPEG. Alle anderen Formate haben den korrigierten schon vor dem
        ''' Schreiben bekommen (<see cref="ExifWithSidecarPlace"/>, <see cref="XmpWithSidecarPlace"/>).</summary>
        Private Shared Sub SetDocumentPlace(placeSource As String, targetPath As String, metadataParts As SavedMetadataParts?,
                                            preserveMetadata As Boolean)
            If String.IsNullOrEmpty(placeSource) OrElse Not CanWriteKeywordsInto(targetPath) Then Return
            Dim place = ExifService.ReadSidecarPlace(placeSource)
            If place.Origin = PlaceOrigin.Image Then Return
            Dim wanted = If(metadataParts.HasValue, (metadataParts.Value And SavedMetadataParts.Place) <> 0, preserveMetadata)
            Dim setsPlace = place.Origin = PlaceOrigin.Sidecar AndAlso wanted
            If setsPlace AndAlso Not GeotagService.IsJpegPath(targetPath) Then Return
            If Not CatalogMetadataService.RemoveFromFile(targetPath, MetadataRemovalFields.Place) Then
                DiagnosticLogService.LogAlways("Save.DocumentPlace", "nicht vollstaendig entfernt: " & targetPath)
            End If
            If Not setsPlace Then Return
            Dim written = GeotagService.WriteCoordinates(targetPath, place.Latitude, place.Longitude, place.Altitude, createSidecarIfMissing:=False)
            If Not written.Success Then DiagnosticLogService.LogAlways("Save.DocumentPlace", "nicht gesetzt: " & written.FailureReason)
        End Sub

        ''' <summary>Das XMP-Paket ohne Titel, Beschreibung und die uebrigen beschreibenden Felder, die der
        ''' Anwender an der Quelle geleert hat (<see cref="ImageDescription.IsCleared"/>), waehrend sie in
        ''' ihrer Datei noch stehen. Nur wo der Schritt nach dem Schreiben nicht hinkommt
        ''' (<see cref="ImageDescriptionService.CarryDescriptionIntoSavedFile"/>). Laesst sich das Paket nicht
        ''' zerlegen, bleibt es, wie es ist.</summary>
        Private Shared Function WithoutClearedDescription(xmp As Byte(), sourcePath As String, parts As SavedMetadataParts) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 OrElse (parts And SavedMetadataParts.Description) = 0 Then Return xmp
            Try
                Dim shown = ExifService.ReadExif(sourcePath)?.Description
                If shown Is Nothing Then Return xmp
                Dim cleared = ImageDescription.AllFields.Where(Function(f) shown.IsCleared(f)).ToDictionary(Function(f) f, Function(f) "")
                If cleared.Count = 0 Then Return xmp
                Return If(BuildEditedXmpPacket(xmp, createPacket:=False,
                                               edit:=Function(descriptions, target) ImageDescriptionService.ApplyToXmp(descriptions, target, cleared)), xmp)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.ClearedDescription", ex)
                Return xmp
            End Try
        End Function

        ''' <summary>Ein PNG-Block ohne die genannten Angaben, oder Nothing, wenn er ganz wegfaellt.
        ''' EXIF und XMP werden bereinigt. Die einfachen Textbloecke kennen nur ein Schluesselwort und
        ''' einen Wert, sie gehen ganz. Ein "Raw profile" ist ein ganzes EXIF, IPTC oder XMP als
        ''' Hexadezimaltext, wie aeltere Programme es ablegen; es wird nicht zerlegt, sondern
        ''' weggelassen, sobald etwas abgewaehlt ist, das darin stehen kann. Nur fuer die Stichwoerter
        ''' im EXIF wird es bereinigt, sonst ginge ihretwegen die Kamera verloren.</summary>
        Private Shared Function WithoutFieldsInPngChunk(chunk As Byte(), removal As MetadataRemovalFields) As Byte()
            If chunk Is Nothing OrElse chunk.Length < 12 Then Return chunk
            Dim chunkType = Text.Encoding.ASCII.GetString(chunk, 4, 4)
            Dim length = chunk.Length - 12
            If length = 0 Then Return chunk

            If chunkType = "eXIf" Then
                Dim tiff(length - 1) As Byte
                Buffer.BlockCopy(chunk, 8, tiff, 0, length)
                Dim cleaned = WithoutExifFields(tiff, removal)
                If cleaned Is Nothing Then Return Nothing
                Return If(cleaned Is tiff, chunk, CreatePngChunk("eXIf", cleaned))
            End If

            Dim keywordEnd = Array.IndexOf(chunk, CByte(0), 8, length)
            If keywordEnd < 0 Then Return chunk
            Dim keyword = Text.Encoding.Latin1.GetString(chunk, 8, keywordEnd - 8)

            If chunkType = "iTXt" AndAlso keyword = PngXmpKeyword Then
                Dim packet As Byte()
                Try
                    packet = ReadPngXmpPacket(chunk, 8, length)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Save.RemoveMetadata.Png", ex)
                    Return Nothing
                End Try
                Dim cleaned = WithoutXmpFields(packet, removal)
                If cleaned Is Nothing Then Return Nothing
                If cleaned Is packet Then Return chunk
                ' Schluessel, Null, Kompression aus, Methode 0, leere Sprache, leere Uebersetzung.
                Return CreatePngChunk("iTXt", CombineBytes(Text.Encoding.ASCII.GetBytes(PngXmpKeyword & New String(ChrW(0), 5)), cleaned))
            End If

            Dim carries As MetadataRemovalFields
            Select Case keyword.Trim().ToLowerInvariant()
                Case "copyright"
                    carries = MetadataRemovalFields.Copyright
                Case "title", "author", "description"
                    carries = MetadataRemovalFields.Description
                Case "keywords", "exif:winxp-keywords"
                    carries = MetadataRemovalFields.Keywords
                Case "raw profile type exif"
                    If (removal And MetadataRemovalFields.Keywords) <> 0 AndAlso
                       (removal And (MetadataRemovalFields.Place Or MetadataRemovalFields.Copyright)) = 0 Then
                        Return WithoutKeywordsInRawExif(chunk, chunkType, keywordEnd - 8, keyword)
                    End If
                    carries = MetadataRemovalFields.Place Or MetadataRemovalFields.Copyright
                Case "raw profile type app1", "raw profile type xmp", "raw profile type iptc", "raw profile type 8bim"
                    carries = removal
                Case Else
                    carries = MetadataRemovalFields.None
            End Select
            Return If((carries And removal) <> 0, Nothing, chunk)
        End Function

        ''' <summary>Das "Raw profile" mit EXIF ohne die Stichwoerter; Nothing, wenn es sich nicht
        ''' zerlegen laesst.</summary>
        Private Shared Function WithoutKeywordsInRawExif(chunk As Byte(), chunkType As String, keywordEnd As Integer, keyword As String) As Byte()
            Try
                Return If(CleanedRawProfile(chunkType, chunk.Skip(8).Take(chunk.Length - 12).ToArray(), keywordEnd, keyword.Trim(),
                                            Function(profile) CleanedExifBlock(profile, MetadataRemovalFields.Keywords), Nothing,
                                            Function(descriptions) CatalogMetadataService.RemoveFromXmp(descriptions, MetadataRemovalFields.Keywords)), chunk)
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.RemoveMetadata.RawExif", ex)
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
