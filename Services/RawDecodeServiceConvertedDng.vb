Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ' DIE STUFE DER AUFNAHME IN EINER UMGEWANDELTEN DNG.
    '
    ' Eine RAW bekommt zum Wert ihres Modells (Kameratabelle) die Stufe der einzelnen Aufnahme
    ' (BaselineExposureStops): Fujifilms Versatz der Rohdaten, Canons Tonwertprioritaet und Weisspegel,
    ' Pentax' Lichterkorrektur, Nikon, Sony und Olympus unter der Grund-ISO, die Stufe nach der ISO. Die Rohdaten einer aus ihr
    ' umgewandelten DNG sind dieselben, also braucht sie dieselbe Stufe; ohne sie kam eine Fujifilm mit
    ' DR200 rund anderthalb Stufen zu dunkel heraus.
    '
    ' GERECHNET WIRD AUS DEN HERSTELLERDATEN, die der Umwandler in DNGPrivateData mitnimmt
    ' (DngMakerNoteReader), mit denselben Regeln wie bei der RAW. NICHT aus dem BaselineExposure der DNG:
    ' darin steckt der Wert des Modells, den schon die Kameratabelle setzt, und bei manchen Modellen eine
    ' Stufe nach ISO, die unsere RAW nicht bekommt. Abzueglich eines Modellwerts gerechnet lag es an 40 von 297 Paaren weiter
    ' von der RAW weg als ganz ohne Stufe.
    '
    ' WAS FEHLT, BLEIBT 0: ohne Herstellerdaten (andere Umwandler), bei einer CR3 der Weisspegel (ColorData
    ' steht dort nicht im Herstellerteil und kommt nicht mit) und bei Hasselblad, deren Stufe allein im
    ' BaselineExposure der Original-RAW steht, das der Umwandler durch seinen eigenen Wert ersetzt.
    Partial Public NotInheritable Class RawDecodeService

        ''' DNGPrivateData in IFD0.
        Private Const DngPrivateDataTag As Integer = &HC634
        Private Const CanonCameraSettingsTag As Integer = &H1
        ''' Platz von SRAWQuality in Canons CameraSettings (CanonSRawQualityTag).
        Private Const CanonSRawQualityIndex As Integer = 46
        Private Const CanonColorDataTag As Integer = &H4001
        Private Const OlympusEquipmentTag As Integer = &H2010
        Private Const OlympusImageProcessingTag As Integer = &H2040

        ''' <summary>Die Stufe der Aufnahme einer umgewandelten DNG, 0, wenn sie nichts dazu traegt. Welche Regel
        ''' gilt, sagt wie bei der RAW die Endung, hier die des Originals (OriginalRawFileName).</summary>
        Private Shared Function ConvertedDngStops(path As String,
                                                  directories As IReadOnlyList(Of MetadataExtractor.Directory),
                                                  ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory) As Double
            Dim extension = OriginalRawExtension(ifd0)
            If extension.Length = 0 Then Return 0.0
            Dim privateData = MetadataExtractor.DirectoryExtensions.GetByteArray(ifd0, DngPrivateDataTag)
            If privateData Is Nothing Then Return 0.0
            Dim maker = DngMakerNoteReader.TryRead(privateData)
            Dim model = ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel)
            Select Case extension
                Case ".raf"
                    Dim bias = FujiRawExposureBiasFrom(DngMakerNoteReader.ReadRafHeaderEntry(privateData, RafRawExposureBiasTag))
                    Dim fromBias = FujiRawExposureStops(bias, CameraBaselineTable.FujiRawExposureBaseFor(
                        ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake), model))
                    If fromBias.HasValue Then Return fromBias.Value
                    If maker Is Nothing Then Return 0.0
                    Dim tags As New Dictionary(Of Integer, Integer)
                    For Each id In FujiDynamicRangeTagIds
                        Dim values = maker.Integers(id)
                        If values IsNot Nothing AndAlso values(0) >= 0L AndAlso values(0) <= Integer.MaxValue Then tags(id) = CInt(values(0))
                    Next
                    Dim percent = FujiDynamicRangePercent(model, tags)
                    Return If(percent > 100, Math.Log(percent / 100.0, 2.0), 0.0)
                Case ".cr2", ".cr3"
                    If maker Is Nothing Then Return 0.0
                    Dim priority = CanonHighlightTonePriority(maker.Integers(CanonLightingOptTag), maker.Integers(CanonCustomFunctions2Tag))
                    Dim settings = maker.Integers(CanonCameraSettingsTag)
                    Dim small = settings IsNot Nothing AndAlso settings.Length > CanonSRawQualityIndex AndAlso settings(CanonSRawQualityIndex) <> 0L
                    Return If(priority >= 1, 1.0, 0.0) +
                           If(small, 0.0, CanonWhiteLevelStopsFor(path, ifd0, CanonNormalWhiteLevelFromWords(UShortArray(maker.Integers(CanonColorDataTag))))) +
                           If(small, 0.0, IsoStepStops(path, ifd0, CaptureIso(directories), priority, converted:=True))
                Case ".pef"
                    If maker Is Nothing Then Return 0.0
                    Return If(PentaxHighlightCorrection(maker.Integers(PentaxDynamicRangeExpansionTag)) = 1, 1.0, 0.0) +
                           IsoStepStops(path, ifd0, CaptureIso(directories), converted:=True)
                Case ".nef", ".nrw"
                    If maker Is Nothing Then Return 0.0
                    Return -NikonLowIsoStops(ByteArray(maker.Integers(NikonIsoInfoTag))) + IsoStepStops(path, ifd0, CaptureIso(directories), converted:=True)
                Case ".srw"
                    Return IsoStepStops(path, ifd0, CaptureIso(directories), converted:=True)
                Case ".arw"
                    Return SonyFileStops(model,
                                         ByteArray(maker?.Integers(SonyTag9416)),
                                         ByteArray(maker?.Integers(SonyTag9405)),
                                         ByteArray(maker?.Integers(SonyTag2010)), directories)
                Case ".orf"
                    If maker Is Nothing Then Return 0.0
                    Dim diagonal = maker.SubDirectory(OlympusEquipmentTag)?.Number(OlympusFocalPlaneDiagonalTag)
                    Dim processing = maker.SubDirectory(OlympusImageProcessingTag)
                    Return -OlympusLowIsoStops(diagonal.GetValueOrDefault(),
                                               processing IsNot Nothing AndAlso processing.Contains(OlympusSensorCalibrationTag),
                                               CaptureIso(directories))
                Case Else
                    Return 0.0
            End Select
        End Function

        ''' <summary>Die Endung der Original-RAW in Kleinbuchstaben, leer, wenn der Name keine traegt. Das Feld ist
        ''' Text oder eine Bytefolge in UTF-8, meist mit Nullbyte am Ende.</summary>
        Private Shared Function OriginalRawExtension(ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory) As String
            Dim value = ifd0.GetObject(OriginalRawFileNameTag)
            Dim bytes = TryCast(value, Byte())
            Dim name = If(bytes IsNot Nothing, Text.Encoding.UTF8.GetString(bytes), If(value?.ToString(), ""))
            name = name.TrimEnd(ChrW(0), " "c)
            Dim dot = name.LastIndexOf("."c)
            Return If(dot < 0, "", name.Substring(dot).ToLowerInvariant())
        End Function

        Private Shared Function UShortArray(values As Long()) As UShort()
            If values Is Nothing Then Return Nothing
            Dim result(values.Length - 1) As UShort
            For index = 0 To values.Length - 1
                If values(index) < 0L OrElse values(index) > UShort.MaxValue Then Return Nothing
                result(index) = CUShort(values(index))
            Next
            Return result
        End Function

    End Class

End Namespace
