Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ' RAW EINER SCHWARZWEISSKAMERA: ein Sensor ohne Farbfilter, also ein Kanal und kein Muster.
    '
    ' WAS FALSCH LIEF. LibRaw sucht Farbmatrix und Tageslicht ueber den Anfang des Modellnamens. Fuer die
    ' Pentax K-3 Mark III Monochrome findet sie so die Werte der K-3 Mark III und bildet daraus fuer den einen
    ' Kanal pre_mul 2,62/1/1 und eine Matrix mit 1,28 im Rot. Beides gehoert zu keinem Kanal dieser Kamera:
    '   - Durch die Basisstufe galt das Verhaeltnis 2,62 als Kopfraum, der auszugleichen ist
    '     (NormalizationFactor), und hob das Bild um 1,4 Stufen; die Matrix faerbte es rot.
    '   - An der Basisstufe vorbei schnitt LibRaw den Kanal nach dem Malnehmen mit 2,62 ab, die Haelfte des
    '     Bildes stand in Weiss.
    ' Mit 1/1/1 und ohne Matrix trifft die PEF das Referenzprogramm auf 0,03 EV (Diagnostics/LineareDng). Eine
    ' Schwarzweisskamera, zu deren Namen LibRaw nichts findet (Leica M Monochrom), rechnete schon immer so.
    '
    ' EIN KANAL IST SICHER ROH: ein Sensorwert je Bildpunkt, nichts demosaikiert. Eine solche DNG laeuft
    ' deshalb durch die Basisstufe und gilt nicht als fertiges Bild (IsFinishedRgb). Verlangt ist die
    ' Belichtungszeit in den Aufnahmedaten: ein Schwarzweiss-Scan hat denselben Aufbau, ist aber keine
    ' Aufnahme einer Kamera und behaelt seinen Weg.
    '
    ' DIE STUFE DER DATEI. Die DNG aus der Kamera traegt in BaselineExposure den Wert des Modells (-0,5). Er
    ' steckt schon im Eintrag der Kameratabelle und zaehlt dann nicht noch einmal (BaselineExposureStops).
    '
    ' FASSUNG wie bei den umgewandelten linearen DNGs (ImageAdjustments.ChdkDevelopmentVersion): ohne Rezept
    ' und in neuen 1, eine gespeicherte Bearbeitung ohne das Feld entwickelt wie beim Speichern.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Ist diese Datei die RAW einer Schwarzweisskamera (Kopf der Datei)?</summary>
        Public Shared Function IsMonochromeRawFile(path As String) As Boolean
            Return DngOriginOf(path).IsMonochrome
        End Function

        ''' <summary>Entwickelt die RAW einer Schwarzweisskamera in dieser Fassung ohne Farbmatrix und
        ''' Weissabgleich? Bei jeder anderen Datei und in der Fassung 0 nein.</summary>
        Private Shared Function IsMonochromeInVersion(path As String, chdkVersion As Integer) As Boolean
            Return chdkVersion >= ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso IsMonochromeRawFile(path)
        End Function

        ''' <summary>Eine gespeicherte Bearbeitung von vorher an der RAW einer Schwarzweisskamera? Ihre linearen
        ''' Daten tragen eine andere Normierung und Matrix und liegen getrennt im Zwischenspeicher.</summary>
        Private Shared Function IsMonochromeLegacy(path As String, chdkVersion As Integer) As Boolean
            Return chdkVersion < ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso IsMonochromeRawFile(path)
        End Function

        ''' <summary>Die Erkennung aus den Verzeichnissen einer DNG oder PEF: LinearRaw mit EINEM Kanal und
        ''' einer Belichtungszeit. JPEG XL und die eigenen linearen DNGs haben ihren eigenen Weg.</summary>
        Private Shared Function IsMonochromeRaw(path As String, directories As IReadOnlyList(Of MetadataExtractor.Directory)) As Boolean
            Dim raw = LinearRawDirectory(directories)
            Dim samples As Integer
            If raw Is Nothing OrElse Not MetadataExtractor.DirectoryExtensions.TryGetInt32(
                raw, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagSamplesPerPixel, samples) OrElse samples <> 1 Then Return False
            If Not directories.OfType(Of MetadataExtractor.Formats.Exif.ExifSubIfdDirectory)().
                   Any(Function(d) d.ContainsTag(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagExposureTime)) Then Return False
            If Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return True
            Return MainImageInterpretation(directories) = LinearRawInterpretation AndAlso
                   Not LinearDngWriterService.IsOwnLinearDng(directories) AndAlso Not DngJxlRawService.HasJxlRawData(path)
        End Function

        ''' <summary>Hat die Kamera dieser Datei einen eigenen Eintrag der Grundbelichtung, unter LibRaws Namen
        ''' oder dem der Aufnahmedaten (wie in BaseExposureForDevelopment)?</summary>
        Private Shared Function HasBaselineEntry(path As String, ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory) As Boolean
            Dim facts = ReadFileMetadata(path)
            If facts IsNot Nothing AndAlso CameraBaselineTable.HasBaseExposureEntry(facts.NormalizedMake, facts.NormalizedModel) Then Return True
            If ifd0 Is Nothing Then Return False
            Return CameraBaselineTable.HasBaseExposureEntry(
                ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel))
        End Function

    End Class

End Namespace
