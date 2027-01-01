Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Xml.Linq
Imports MetadataExtractor
Imports MetadataExtractor.Formats.Exif
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Welche Angaben eine geschriebene PSD traegt: dieselben, die ein JPEG derselben Quelle bekaeme,
    ''' mit denselben Einstellungen und Schaltern.
    '''
    ''' UEBER EIN ZWISCHENBILD. Was mitkommt, steht in Datei, Beistelldatei und Katalog und haengt an
    ''' Einstellungen; diese Regeln gibt es fuer JPEG schon (ReadJpegSourceSegments, ApplyCopyright,
    ''' ApplyCatalogKeywords, CarryShownMetadataIntoSavedFile). Sie laufen deshalb auf einem winzigen
    ''' JPEG im temporaeren Ordner, und die PSD uebernimmt dessen XMP (Ressource 1060) und IPTC (1028).
    ''' Copyright und Koordinate stehen im JPEG im EXIF; sie kommen hier ins XMP, denn einen
    ''' EXIF-Block (Ressource 1058) schreibt der PSD-Export nicht. Kamera, Zeit und Objektiv fehlen der
    ''' PSD also weiterhin, ausser sie stehen im XMP der Quelle.
    ''' </summary>
    Partial Public Class ImageProcessor

        ''' <summary>Ab hier passt ein XMP-Paket samt Nachtraegen nicht mehr sicher in ein JPEG-Segment (64 KB).</summary>
        Private Const MaxCarrierJpegXmp As Integer = 56 * 1024

        Private NotInheritable Class PsdMetadata
            Public Xmp As Byte()
            Public Iptc As Byte()
        End Class

        ''' <summary>Die Schalter "Uebernehmen", oder ohne sie: mit den Aufnahmedaten Stichwoerter und
        ''' Beschreibung, sonst nichts.</summary>
        Private Shared Function EffectiveMetadataParts(metadataParts As SavedMetadataParts?, preserveMetadata As Boolean) As SavedMetadataParts
            Return If(metadataParts, If(preserveMetadata, SavedMetadataParts.Keywords Or SavedMetadataParts.Description,
                                        SavedMetadataParts.None))
        End Function

        ''' <summary>XMP und IPTC fuer die PSD, jeweils Nothing, wenn es nichts gibt. Die Parameter wie
        ''' bei SaveImage.
        '''
        ''' Scheitert das Zwischenbild, bleibt das XMP der Quelle ohne die abgewaehlten Angaben, und das
        ''' Protokoll haelt es fest: der Export selbst scheitert daran nicht.</summary>
        Private Shared Function BuildPsdMetadata(sourcePath As String, preserveMetadata As Boolean,
                                                 metadataParts As SavedMetadataParts?, copyrightText As String,
                                                 placeSource As String) As PsdMetadata
            Dim result As New PsdMetadata()
            Dim parts = EffectiveMetadataParts(metadataParts, preserveMetadata)
            If Not preserveMetadata AndAlso parts = SavedMetadataParts.None AndAlso String.IsNullOrWhiteSpace(copyrightText) Then Return result

            Dim removeUnselected = metadataParts.HasValue AndAlso preserveMetadata
            Dim place = If(preserveMetadata, ExifService.ReadSidecarPlace(If(placeSource, sourcePath)), New SidecarPlace())
            Dim sourceXmp = If(preserveMetadata, ReadSourceXmpForPsd(sourcePath, place), Nothing)
            Dim folder = Path.Combine(Path.GetTempPath(), "FerrumPix", "psd-metadata", Guid.NewGuid().ToString("N"))
            Dim carrier = ""
            Try
                IO.Directory.CreateDirectory(folder)
                carrier = WritePsdMetadataCarrier(folder, sourcePath, sourceXmp, preserveMetadata, place)
                ' Dieselbe Reihenfolge wie nach dem Schreiben in SaveImage.
                ApplyCopyright(carrier, copyrightText)
                If (parts And SavedMetadataParts.Keywords) <> 0 Then
                    KeywordFileWriter.AdoptBeforeSave(sourcePath, carrier)
                    ApplyCatalogKeywords(sourcePath, carrier, noteTarget:=False)
                End If
                CarryShownMetadataIntoSavedFile(sourcePath, carrier, copyrightText, parts, removeUnselected)
                SetDocumentPlace(placeSource, carrier, metadataParts, preserveMetadata)
                CopyExifFactsIntoXmp(carrier)
                result.Xmp = ExtractXmpBytes(carrier, New SidecarPlace())
                result.Iptc = ReadJpegIptc(carrier)
            Catch ex As Exception
                DiagnosticLogService.LogException("PsdExport.Metadata", ex)
                result.Xmp = sourceXmp
                If removeUnselected Then
                    result.Xmp = WithoutXmpFields(sourceXmp, UnselectedFields(parts) Or DeliberatelyRemovedFields(sourcePath, parts))
                    result.Xmp = If(XmpWithoutWords(result.Xmp, RemovedKeywordsOf(sourcePath, parts)), result.Xmp)
                End If
                result.Xmp = WithoutClearedDescription(result.Xmp, sourcePath, parts)
                result.Iptc = Nothing
            Finally
                Try
                    If IO.Directory.Exists(folder) Then IO.Directory.Delete(folder, recursive:=True)
                Catch ex As Exception
                    DiagnosticLogService.LogException("PsdExport.Metadata.Cleanup", ex)
                End Try
                If carrier.Length > 0 Then ExifService.Invalidate(carrier)
            End Try
            Return result
        End Function

        ''' <summary>Das Zwischenbild mit den Aufnahmedaten der Quelle, soweit sie mitgehen. Ein JPEG;
        ''' nur ein XMP, das dort nicht hineinpasst (haeufig bei PSD mit langem Verlauf), kommt in ein PNG.
        ''' Dort bleibt der IPTC-Block der Quelle weg, und Copyright und Ort, die nur neben der Quelle
        ''' stehen, ebenso, wie bei jedem gespeicherten PNG.</summary>
        Private Shared Function WritePsdMetadataCarrier(folder As String, sourcePath As String, sourceXmp As Byte(),
                                                        preserveMetadata As Boolean, place As SidecarPlace) As String
            Dim useJpeg = sourceXmp Is Nothing OrElse sourceXmp.Length <= MaxCarrierJpegXmp
            Dim carrier = Path.Combine(folder, If(useJpeg, "carrier.jpg", "carrier.png"))
            Dim metadata As SourceMetadata = Nothing
            If preserveMetadata AndAlso File.Exists(sourcePath) Then
                If useJpeg Then
                    metadata = New SourceMetadata With {.JpegSegments = ReadJpegSourceSegments(sourcePath, place)}
                    If sourceXmp IsNot Nothing AndAlso PsdPreviewService.IsSupportedPsd(sourcePath) Then
                        metadata.JpegSegments.Add(CreateJpegAppSegment(&HE1, CombineBytes(
                            Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0)), sourceXmp)))
                    End If
                Else
                    metadata = New SourceMetadata With {.PngChunks = New List(Of Byte())()}
                    Dim exif = ExtractExifTiffBytes(sourcePath, place)
                    If exif IsNot Nothing AndAlso exif.Length > 0 Then metadata.PngChunks.Add(CreatePngChunk("eXIf", exif))
                    ' Schluessel, Null, Kompression aus, Methode 0, leere Sprache, leere Uebersetzung.
                    metadata.PngChunks.Add(CreatePngChunk("iTXt", CombineBytes(
                        Text.Encoding.ASCII.GetBytes(PngXmpKeyword & New String(ChrW(0), 5)), sourceXmp)))
                End If
            End If
            Using bitmap As New SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Opaque)
                bitmap.Erase(SKColors.Gray)
                Using data = If(useJpeg, JpegEncoder.Encode(bitmap, 80), PngEncoder.Encode(bitmap, PngPurpose.Export))
                    WriteEncodedImageCore(carrier, data, metadata)
                End Using
            End Using
            Return carrier
        End Function

        ''' <summary>Copyright und Koordinate, wie das Zwischenbild sie zeigt, in sein XMP. Ein anderer
        ''' Hinweis im XMP weicht (der aus dem Dialog steht bis hierher nur im EXIF); eine Koordinate
        ''' kommt dazu, wenn das XMP keine oder eine andere traegt: gezeigt wird die aus dem EXIF.</summary>
        Private Shared Sub CopyExifFactsIntoXmp(carrier As String)
            ExifService.Invalidate(carrier)
            Dim shown = ExifService.ReadExif(carrier)
            If shown Is Nothing Then Return
            Dim copyright = CopyrightService.NormalizeText(shown.Copyright)
            Dim fields = ExifService.ExtractSearchFields(shown, carrier)
            Dim hasPlace = fields.GpsLatitude.HasValue AndAlso fields.GpsLongitude.HasValue
            If copyright.Length = 0 AndAlso Not hasPlace Then Return
            Dim altitude As Double? = If(hasPlace, ReadExifAltitude(carrier), Nothing)
            Dim rights As XName = XName.Get("rights", "http://purl.org/dc/elements/1.1/")
            EditXmpInFile(carrier, createPacket:=True,
                          edit:=Function(descriptions, target)
                                    Dim all = descriptions.ToList()
                                    Dim changed = False
                                    If copyright.Length > 0 AndAlso
                                       Not all.Elements(rights).Any(Function(e) CopyrightService.NormalizeText(e.Value) = copyright) Then
                                        CatalogMetadataService.RemoveEverywhere(all, rights)
                                        ExifService.SetXmpRights(target, copyright)
                                        changed = True
                                    End If
                                    If hasPlace AndAlso ExifService.PlacesInFile(carrier).Any(
                                        Function(p) Math.Max(Math.Abs(p.Latitude - fields.GpsLatitude.Value),
                                                             Math.Abs(p.Longitude - fields.GpsLongitude.Value)) > ExifService.SamePlaceDegrees) Then
                                        CatalogMetadataService.RemoveCoordinatesFromXmp(all)
                                    End If
                                    If hasPlace AndAlso Not ExifService.CarriesXmpCoordinates(all) Then
                                        ExifService.SetXmpCoordinates(target, fields.GpsLatitude.Value, fields.GpsLongitude.Value, altitude)
                                        changed = True
                                    End If
                                    Return changed
                                End Function)
        End Sub

        ''' <summary>Die Hoehe aus dem EXIF in Metern, unter dem Meeresspiegel negativ.</summary>
        Private Shared Function ReadExifAltitude(path As String) As Double?
            For Each gps In ExifService.ReadMetadataDirectories(path).OfType(Of GpsDirectory)()
                Dim value As Rational
                If Not gps.TryGetRational(GpsDirectory.TagAltitude, value) OrElse value.Denominator = 0 Then Continue For
                Dim reference As Integer
                Dim below = gps.TryGetInt32(GpsDirectory.TagAltitudeRef, reference) AndAlso reference = 1
                Return If(below, -value.ToDouble(), value.ToDouble())
            Next
            Return Nothing
        End Function

        ''' <summary>Der IPTC-Block (Photoshop-Ressource 1028) eines JPEG, oder Nothing.</summary>
        Private Shared Function ReadJpegIptc(path As String) As Byte()
            If Not IsJpegPath(path) Then Return Nothing
            For Each segment In ReadJpegMetadataSegments(path)
                If segment(1) <> &HED OrElse Not StartsWithBytes(segment, 4, JpegPhotoshopSignature) Then Continue For
                Dim resources As New List(Of PhotoshopResource)()
                If Not ParsePhotoshopResources(segment.Skip(4).ToArray(), resources) Then Continue For
                Dim iptc = resources.FirstOrDefault(Function(r) r.Id = &H404 AndAlso IsEightBim(r.Signature))
                If iptc IsNot Nothing AndAlso iptc.Data.Length > 0 Then Return iptc.Data
            Next
            Return Nothing
        End Function

        ''' <summary>Das XMP-Paket der Quelle fuer den PSD-Export, oder Nothing. Bei einer PSD aus
        ''' Ressource 1060, sonst ueber denselben Weg wie die anderen Speicherformate. Die
        ''' Farbangaben darin werden entfernt: das Ziel ist sRGB und traegt sein eigenes Profil. Der Ort
        ''' aus <paramref name="place"/> gilt vor dem im Paket.</summary>
        Private Shared Function ReadSourceXmpForPsd(sourcePath As String, place As SidecarPlace) As Byte()
            If String.IsNullOrWhiteSpace(sourcePath) OrElse Not File.Exists(sourcePath) Then Return Nothing
            Dim xmp = If(PsdPreviewService.IsSupportedPsd(sourcePath),
                         XmpWithSidecarPlace(PsdPreviewService.ReadResourceFromFile(sourcePath, 1060), place),
                         ExtractXmpBytes(sourcePath, place))
            If xmp Is Nothing OrElse xmp.Length = 0 Then Return Nothing
            Return If(StripXmpColorFields(xmp), xmp)
        End Function

    End Class

End Namespace
