Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Wie die Werte einer linearen DNG in der Datei stehen (<see cref="LinearDngWriterService"/>).</summary>
    Public Enum LinearDngSampleFormat
        ''' <summary>16 Bit Ganzzahl, unkomprimiert. LibRaw liest sie ohne Umrechnung mit vollen 16 Bit;
        ''' gepackt liest LibRaw nur Gleitkomma (deflate_dng_load_raw), deshalb ohne Deflate.</summary>
        UInt16 = 0
        ''' <summary>Halbe Gleitkommazahl mit Deflate und Gleitkomma-Vorhersage (DNG 1.4).</summary>
        Float16 = 1
        ''' <summary>Gleitkommazahl mit 32 Bit, Deflate und Gleitkomma-Vorhersage (DNG 1.4).</summary>
        Float32 = 2
        ''' <summary>16 Bit Ganzzahl, verlustfrei als JPEG in Kacheln gepackt
        ''' (<see cref="LosslessJpegEncoder"/>). Dieselben Werte wie <see cref="UInt16"/>, rund ein
        ''' Drittel bis die Haelfte kleiner. LibRaw liest sie, LibTiff.NET nicht.</summary>
        UInt16Lossless = 3
    End Enum

    ''' <summary>Ein lineares Bild in Kamera-RGB mit allem, was eine lineare DNG zu seiner Entwicklung
    ''' braucht. Die Werte sind schon demosaikiert, ohne Weissabgleich, mit 0 als Schwarz und 1,0 als
    ''' Weiss (Saettigung) der Bezugsaufnahme; Werte darueber sind Licht ueber deren Weiss und finden im
    ''' Kopfraum der Datei Platz (<see cref="LinearDngWriterService.Write"/>).</summary>
    Public NotInheritable Class LinearDngImage
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Je Bildpunkt Rot, Gruen, Blau im Kameraraum, zeilenweise.</summary>
        Public Property Pixels As Single()
        ''' <summary>Die Matrix von XYZ (D65) in den Kameraraum, 3x3 zeilenweise, wie ColorMatrix1
        ''' einer DNG mit CalibrationIlluminant1 D65.</summary>
        Public Property ColorMatrix As Double()
        ''' <summary>Das Weiss der Aufnahme im Kameraraum (AsShotNeutral), drei Werte.</summary>
        Public Property AsShotNeutral As Double()
        Public Property Make As String = ""
        Public Property Model As String = ""
        ''' <summary>Die Grundhelligkeit, die die Bezugsaufnahme selbst nennt, in Blendenstufen
        ''' (RawDecodeService.BaselineExposureStops). Kopfraum und Anteil der Kamera
        ''' (<see cref="BaselineCameraBase"/>) kommen beim Schreiben dazu.</summary>
        Public Property BaselineExposure As Double
        ''' <summary>Die Datei, aus der Aufnahmedaten und Ort uebernommen werden, oder leer.</summary>
        Public Property MetadataSourcePath As String = ""
        ''' <summary>Wie das Bild entstand (etwa "hdr", "pano", "stack"), fuer das Herkunftsfeld.</summary>
        Public Property Origin As String = ""
        ''' <summary>Was noetig ist, um das Bild aus seinen Quellen neu zu rechnen, als Text; der
        ''' Schreiber legt es nur ab.</summary>
        Public Property Recipe As String = ""
        ''' <summary>Steckt die Objektivkorrektur schon in den Bildpunkten? Dann vermerkt das
        ''' Herkunftsfeld es, die Angaben zum Objektiv bleiben aus den Aufnahmedaten draussen, und
        ''' beim Oeffnen greift kein Profil ein zweites Mal.</summary>
        Public Property LensCorrected As Boolean
        ''' <summary>Das Objektiv, dessen Korrektur eingerechnet ist, fuer das Herkunftsfeld.</summary>
        Public Property LensName As String = ""
        ''' <summary>Das eingerechnete Entrauschen mit Modell (Verfahren und Staerke) als Text, leer
        ''' ohne. Mit Inhalt bietet die Anwendung das Entrauschen fuer die Datei nicht noch einmal an.</summary>
        Public Property Denoise As String = ""
        ''' <summary>Um wie viel die Grundbelichtung der Bezugsaufnahme nach der Kameratabelle vom
        ''' festen Wert abweicht, in Blendenstufen, gerechnet wie mit eingeschalteter Tabelle gleich wie
        ''' die Einstellung beim Schreiben stand; NaN, wenn unbekannt. Ob er gilt, entscheidet der Leser
        ''' nach der Einstellung beim Oeffnen. Die DNG bekaeme sonst den Wert einer Kamera-DNG ohne
        ''' Eintrag und kaeme anders hell heraus als ihre Quelle
        ''' (RawDecodeService.CameraBaseExposureForDevelopment).</summary>
        Public Property CameraBaseOffset As Double = Double.NaN
        ''' <summary>Der Pegelabgleich der Bezugsaufnahme in Blendenstufen, den ihre Entwicklung zur
        ''' Grundbelichtung rechnet und der nicht in den Bildpunkten steckt (verkleinerte Canon-RAW,
        ''' RawDecodeService.CanonSmallRawLevelEv); 0 bei jeder anderen. Getrennt von
        ''' <see cref="CameraBaseOffset"/>, weil er auch bei ausgeschalteter Kameratabelle gilt.</summary>
        Public Property SourceLevelEv As Double
        ''' <summary>Die Kamera der Bezugsaufnahme als "Marke|Modell", wie LibRaw sie vereinheitlicht;
        ''' leer, wenn unbekannt. Unter diesem Namen stehen die Tabellen fuer Farbe und Tiefen. Aus
        ''' <see cref="Model"/> allein findet LibRaw ihn in einer DNG nicht immer: manche Kamera nennt sich in
        ''' der Datei anders ("EOS R6m2" fuer die EOS R6 Mark II), und die Kennung aus den
        ''' Herstellerdaten traegt die DNG nicht.</summary>
        Public Property CameraName As String = ""
        ''' <summary>Stichwoerter fuer dc:subject im XMP der Datei; leer ohne.</summary>
        Public Property Keywords As New List(Of String)()

        ''' <summary>Die Grundbelichtung der Bezugsaufnahme, die BaselineExposure in der Datei mitfuehrt,
        ''' damit andere Programme die DNG so hell zeigen wie ihre Quelle: wie mit eingeschalteter
        ''' Kameratabelle, samt Pegelabgleich, auf die sechs Stellen der Datei gerundet. 0 ohne Angabe
        ''' zur Kamera. Der eigene Leser zieht sie wieder ab (LinearDngWriterService.BaselineCameraBaseOf),
        ''' er rechnet sie selbst.</summary>
        Friend ReadOnly Property BaselineCameraBase As Double
            Get
                If Not Double.IsFinite(CameraBaseOffset) OrElse Not Double.IsFinite(SourceLevelEv) Then Return 0.0
                Return Math.Round(RawDecodeService.BaseExposureEv + CameraBaseOffset + SourceLevelEv, 6)
            End Get
        End Property

        ''' <summary>Die Abschattungskarte der DNG, die noch NICHT in den Bildpunkten steckt; Nothing, wenn keine
        ''' aussteht. Nur bei Aufnahmen fuer HDR (RawDecodeService.DecodeCameraRgb mit sensorLevels), der
        ''' Rechenkern rechnet sie aufs Ergebnis. Der Schreiber kennt sie nicht.</summary>
        Friend Property Shading As DngShading

        ''' <summary>Je Bildpunkt 0, wo keine Aufnahme gezeichnet hat; Nothing, wenn unbekannt. Steht nur
        ''' zwischen dem Mischen zu HDR und der Objektivkorrektur.</summary>
        Friend Property Drawn As Byte()

        ''' <summary>Alle Angaben ohne die Bildpunkte, damit diese frei werden koennen.</summary>
        Friend Function WithoutPixels() As LinearDngImage
            Dim copy = CType(MemberwiseClone(), LinearDngImage)
            copy.Pixels = Nothing
            copy.Drawn = Nothing
            copy.Keywords = New List(Of String)(Keywords)
            Return copy
        End Function
    End Class

    ''' <summary>Die eingebettete Vorschau einer linearen DNG: ein JPEG in sRGB und seine Masse, dazu
    ''' dasselbe Bild klein und ungepackt fuer Leser, die nur das erste Verzeichnis kennen.</summary>
    Public NotInheritable Class LinearDngPreview
        Public Property Jpeg As Byte()
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Das kleine Bild: je Punkt Rot, Gruen, Blau zu 8 Bit in sRGB, zeilenweise.</summary>
        Public Property Thumbnail As Byte()
        Public Property ThumbnailWidth As Integer
        Public Property ThumbnailHeight As Integer
    End Class

    ''' <summary>
    ''' Schreibt ein lineares Bild als DNG mit PhotometricInterpretation LinearRaw (34892): Kamera-RGB,
    ''' schon demosaikiert, mit ColorMatrix1, AsShotNeutral und BaselineExposure, so dass jede
    ''' DNG-Entwicklung Weissabgleich und Farbe wie bei der Bezugsaufnahme anwendet. Gedacht fuer das
    ''' Ergebnis eines Zusammenfuegens (Plan ZUSAMMENFUEGEN.md, Form B).
    '''
    ''' DER KOPFRAUM: Licht ueber dem Weiss der Bezugsaufnahme braucht Platz in der Datei. Mit
    ''' <c>headroomStops</c> = H steht das Weiss der Bezugsaufnahme bei WhiteLevel / 2^H, und
    ''' BaselineExposure traegt H zusaetzlich, damit die Mitteltoene wie bei der Bezugsaufnahme
    ''' herauskommen. Werte ueber 2^H werden abgeschnitten.
    '''
    ''' DIE GRUNDBELICHTUNG DER KAMERA steckt ebenfalls in BaselineExposure
    ''' (<see cref="LinearDngImage.BaselineCameraBase"/>), damit andere Programme die Datei so hell zeigen
    ''' wie ihre Quelle. Das Herkunftsfeld nennt den Anteil, und der eigene Leser zieht ihn ab, weil er die
    ''' Grundbelichtung selbst rechnet; ohne die Angabe zieht er nichts ab.
    '''
    ''' DIE WERTE IN DER DATEI, gemessen an LibRaws Lesern (M0 im Plan): 16 Bit Ganzzahl bleibt
    ''' unveraendert; Gleitkomma wandelt LibRaw beim Lesen in Ganzzahl (convertFloatToInt) und schneidet
    ''' dabei ab. Liegt das Weiss zwischen 4096 und 32767, bleibt der Faktor 1, sonst wird auf 16383
    ''' skaliert; Gleitkomma steht deshalb mit dem Weiss 32767 in der Datei, das ist ein Bit mehr als
    ''' 16383.
    '''
    ''' EIN HDR AUS RAW steht als halbe Gleitkommazahl in der Datei (<see cref="HdrSampleFormat"/>), und
    ''' unser eigener Leser nimmt sie mit voller Feinheit (RawDecodeServiceOwnFloatDng.vb). Das Mischen
    ''' nimmt den Schatten das Rauschen, das die Stufen einer Ganzzahl sonst verwischt; stark angehoben
    ''' zeigten sie Farbflecken.
    '''
    ''' SONST AB WERK 16 Bit Ganzzahl (<see cref="DefaultSampleFormat"/>), ueber LibRaw gelesen am
    ''' genauesten (M0), mit dem Kopfraum aus den Daten (<see cref="HeadroomStopsFor"/>): so wenig wie moeglich,
    ''' weil jede Blende Kopfraum ein Bit im Bereich der Bezugsaufnahme kostet, und genug, dass nichts
    ''' abgeschnitten wird. Gemessen statt fest 4 Blenden: Tiefen der RAW-Wandlung genauer, nichts
    ''' abgeschnitten (Plan ZUSAMMENFUEGEN.md). Gleitkomma und ein fester Kopfraum bleiben waehlbar.
    '''
    ''' DER AUFBAU ist eine TIFF-Datei, wie die DNG-Wandler sie schreiben: IFD0 traegt ein kleines
    ''' ungepacktes RGB-Bild (<see cref="ThumbnailLongSide"/>, NewSubFileType 1) und die Angaben der
    ''' ganzen Datei; als Unterverzeichnisse stehen dahinter zuerst das Vollbild (NewSubFileType 0), dann
    ''' die eingebettete Vorschau (JPEG in sRGB, NewSubFileType 1, <see cref="WriteWithPreview"/>). Das
    ''' ungepackte Bild vorn, weil einfache Bildbetrachter nur IFD0 lesen und ein JPEG in YCbCr dort
    ''' ablehnen. Das Vollbild bleibt das erste Unterverzeichnis: danach suchen
    ''' <see cref="TiffPreviewService"/> und fremde Leser. Ohne Vorschau ist das Vollbild IFD0. Dazu das
    ''' Aufnahmeverzeichnis und der Ort. Gebaut wird sie hier selbst mit
    ''' <see cref="GeotagService.BuildIfd"/>, nicht ueber LibTiff.NET: dessen DNG-Felder muessten ueber
    ''' einen Tag-Erweiterer angemeldet werden, und der gilt fuer den ganzen Prozess, also auch fuer
    ''' jeden TIFF-Leser der Anwendung. Geschrieben wird atomar (<see cref="ImageProcessor.WriteFileAtomic"/>);
    ''' ein Abbruch oder Fehler hinterlaesst keine Datei.
    '''
    ''' DAS KENNZEICHEN: ein eigenes XMP-Feld (<see cref="OwnNamespace"/>) mit Fassung, Art, Kopfraum
    ''' und Rezept. Daran erkennt die Anwendung ihre eigenen Dateien (<see cref="IsOwnLinearDng"/>);
    ''' fremde LinearRaw-DNGs tragen es nicht.
    ''' </summary>
    Public NotInheritable Class LinearDngWriterService

        Private Sub New()
        End Sub

        ''' <summary>Der Namensraum des Herkunftsfelds. Eine Adresse unter dem Projekt, damit sie
        ''' sicher niemand anderem gehoert; aufgerufen wird sie nie.</summary>
        Public Const OwnNamespace As String = "https://github.com/Bitpainter75/FerrumPix/ns/lineardng/1.0/"

        ''' <summary>Die Fassung des Aufbaus, wie sie im Herkunftsfeld steht.</summary>
        Public Const FormatVersion As Integer = 1

        ''' <summary>Der groesste Kopfraum in Blendenstufen. Der Regler Belichtung reicht fuenf Stufen
        ''' weit (RawDecodeService.BaselineExposureLimit), und BaselineExposure traegt den Kopfraum.</summary>
        Public Const MaxHeadroomStops As Integer = 5

        ''' <summary>Das Weiss der Gleitkommawerte, siehe Kopf der Klasse.</summary>
        Public Const FloatWhiteLevel As Integer = 32767

        ''' <summary>Die Form ab Werk: 16 Bit Ganzzahl, unkomprimiert.</summary>
        Public Const DefaultSampleFormat As LinearDngSampleFormat = LinearDngSampleFormat.UInt16

        ''' <summary>Die Form eines HDR aus RAW: halbe Gleitkommazahl, elf Bit Genauigkeit in jeder
        ''' Blendenstufe, auch tief in den Schatten.</summary>
        Public Const HdrSampleFormat As LinearDngSampleFormat = LinearDngSampleFormat.Float16

        ''' <summary>Der kleinste ganze Kopfraum in Blendenstufen, der den hellsten Wert des Bildes
        ''' fasst, also nichts abschneidet: 0 fuer Werte bis 1,0 (Weiss der Bezugsaufnahme), sonst
        ''' aufgerundet log2 des groessten Werts, hoechstens <see cref="MaxHeadroomStops"/>.</summary>
        Public Shared Function HeadroomStopsFor(image As LinearDngImage) As Integer
            If image?.Pixels Is Nothing Then Return 0
            Dim largest = image.Pixels.AsParallel().Aggregate(0.0F, AddressOf LargerFinite, AddressOf Math.Max, Function(value) value)
            If largest <= 1.0F Then Return 0
            Return Math.Min(MaxHeadroomStops, CInt(Math.Ceiling(Math.Log(largest, 2.0) - 0.000001)))
        End Function

        Private Shared Function LargerFinite(largest As Single, value As Single) As Single
            Return If(value > largest AndAlso Single.IsFinite(value), value, largest)
        End Function

        Private Const TagNewSubFileType As Integer = 254
        Private Const TagImageWidth As Integer = 256
        Private Const TagImageLength As Integer = 257
        Private Const TagBitsPerSample As Integer = 258
        Private Const TagCompression As Integer = 259
        Private Const TagPhotometric As Integer = 262
        Private Const TagMake As Integer = 271
        Private Const TagModel As Integer = 272
        Private Const TagStripOffsets As Integer = 273
        Private Const TagOrientation As Integer = 274
        Private Const TagSamplesPerPixel As Integer = 277
        Private Const TagRowsPerStrip As Integer = 278
        Private Const TagStripByteCounts As Integer = 279
        Private Const TagPlanarConfig As Integer = 284
        Private Const TagSoftware As Integer = 305
        Private Const TagPredictor As Integer = 317
        Private Const TagTileWidth As Integer = 322
        Private Const TagTileLength As Integer = 323
        Private Const TagTileOffsets As Integer = 324
        Private Const TagTileByteCounts As Integer = 325
        Private Const TagSampleFormat As Integer = 339
        Private Const TagXmp As Integer = 700
        Private Const TagExifIfd As Integer = 34665
        Private Const TagGpsIfd As Integer = 34853
        Private Const TagDngVersion As Integer = 50706
        Private Const TagDngBackwardVersion As Integer = 50707
        Private Const TagUniqueCameraModel As Integer = 50708
        Private Const TagWhiteLevel As Integer = 50717
        Private Const TagColorMatrix1 As Integer = 50721
        Private Const TagAsShotNeutral As Integer = 50728
        Private Const TagBaselineExposure As Integer = 50730
        Private Const TagCalibrationIlluminant1 As Integer = 50778

        ''' <summary>Die Angaben zum Objektiv im Aufnahmeverzeichnis: LensSpecification, LensMake,
        ''' LensModel, LensSerialNumber.</summary>
        Private Shared ReadOnly LensExifTags As New HashSet(Of Integer) From {&HA432, &HA433, &HA434, &HA435}

        ''' <summary>PhotometricInterpretation LinearRaw.</summary>
        Friend Const LinearRawInterpretation As Integer = 34892
        ''' <summary>CalibrationIlluminant D65 nach der EXIF-Lichtquelle.</summary>
        Private Const IlluminantD65 As Integer = 21
        ''' <summary>TIFF-Vorhersage fuer Gleitkomma (Technical Note 3).</summary>
        Private Const FloatingPointPredictor As Integer = 3
        Private Const TiffTypeFloat As Integer = 3

        ''' <summary>Ungefaehre Rohgroesse eines Streifens: gross genug fuer eine kurze Tabelle, klein
        ''' genug, dass ein Leser nicht das ganze Bild auf einmal entpackt.</summary>
        Private Const StripBytesTarget As Integer = 1 << 20

        ''' <summary>Kantenlaenge der Kacheln bei <see cref="LinearDngSampleFormat.UInt16Lossless"/>.
        ''' Kacheln statt Streifen: LibRaw liest verlustfreies JPEG nur aus einem einzigen Streifen oder
        ''' aus Kacheln. TIFF verlangt ein Vielfaches von 16.</summary>
        Private Const TileSize As Integer = 512

        ''' <summary>Laengere Seite der eingebetteten Vorschau. 1024 wie die mittlere Vorschau, die die
        ''' DNG-Wandler ueblicherweise schreiben: genug fuer die Kachel (entwickelte Kacheln sind 960
        ''' breit), die Gesichtssuche (rechnet auf 640) und die Schwelle, ab der FerrumPix eine
        ''' eingebettete Vorschau als anzeigetauglich findet (RawPreviewService.MinDisplayEdge); der
        ''' Betrachter und der Editor entwickeln die linearen Daten ohnehin selbst. Kostet als JPEG
        ''' rund 0,1 bis 0,4 MB neben 70 bis 150 MB Bilddaten.</summary>
        Public Const PreviewLongSide As Integer = 1024

        Private Const PreviewJpegQuality As Integer = 90

        ''' <summary>Laengere Seite des ungepackten Bildes in IFD0, das Mass der DNG-Wandler. Kostet
        ''' hoechstens 192 KB.</summary>
        Public Const ThumbnailLongSide As Integer = 256

        ''' <summary>Schreibt <paramref name="image"/> wie <see cref="Write(String, LinearDngImage, CancellationToken, LinearDngPreview)"/>
        ''' mit einer eingebetteten Vorschau, die so aussieht, wie FerrumPix die Datei beim Oeffnen
        ''' entwickelt: mit <paramref name="startRecipe"/>, ohne eines mit den Startwerten einer RAW.
        '''
        ''' WIE: die DNG wird zuerst ohne Vorschau in den Zwischenordner geschrieben und von dort ueber
        ''' denselben Weg wie die Kachel einer entwickelten RAW gerechnet (ImageProcessor.RenderPreviewBitmap
        ''' mit halbem Decode, durch DecodeGate); erst dann entsteht das Ziel mit Vorschau. So gibt es
        ''' keinen zweiten Entwicklungsweg, der von dem des Editors abweichen koennte. Gelingt die Vorschau
        ''' nicht, entsteht die Datei ohne sie, wie bisher.</summary>
        ''' <param name="throwWithoutMemory">Fehlt der Speicher fuer die Datei selbst, kommt die Ausnahme beim
        ''' Aufrufer an, statt dass es bei False bleibt. Fuer die Vorschau gilt das nicht.</param>
        ''' <param name="prepareRecipe">Bekommt den Pfad der DNG im Zwischenordner und liefert das Rezept der
        ''' Vorschau statt <paramref name="startRecipe"/>, wenn es sich erst am Ergebnis messen laesst. Nicht
        ''' gerufen, wenn schon diese DNG nicht entstand. Seine Ausnahmen gehen an den Aufrufer.</param>
        ''' <param name="outcome">Nimmt die Art des Fehlers auf, wenn das Schreiben ans Ziel scheitert.</param>
        Public Shared Function WriteWithPreview(targetPath As String, image As LinearDngImage, startRecipe As ImageAdjustments,
                                                Optional cancellation As CancellationToken = Nothing,
                                                Optional sampleFormat As LinearDngSampleFormat = DefaultSampleFormat,
                                                Optional throwWithoutMemory As Boolean = False,
                                                Optional prepareRecipe As Func(Of String, ImageAdjustments) = Nothing,
                                                Optional outcome As ImageProcessor.SaveOutcome = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(targetPath) OrElse Not IsValid(image) Then Return False
            Dim preview As LinearDngPreview = Nothing
            Dim headroomStops = HeadroomStopsFor(image)
            Dim probe = Path.Combine(Path.GetTempPath(), "ferrumpix-lineardng-" & Guid.NewGuid().ToString("N") & ".dng")
            Try
                ' Gleitkomma auch in der Probe: sie soll aussehen wie das Ziel.
                Dim probeFormat = If(sampleFormat = LinearDngSampleFormat.Float16, sampleFormat, DefaultSampleFormat)
                If Write(probe, image, probeFormat, headroomStops, cancellation) Then
                    If prepareRecipe IsNot Nothing Then startRecipe = prepareRecipe(probe)
                    Try
                        preview = RenderPreview(probe, startRecipe)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("LinearDngWriter.Preview", ex)
                    End Try
                End If
            Finally
                Try
                    If File.Exists(probe) Then File.Delete(probe)
                Catch
                End Try
            End Try
            If cancellation.IsCancellationRequested Then Return False
            If preview Is Nothing Then DiagnosticLogService.LogAlways("LinearDngWriter", "Vorschau nicht gerechnet, DNG ohne Vorschau: " & Path.GetFileName(targetPath))
            Return Write(targetPath, image, sampleFormat, headroomStops, cancellation, preview, throwWithoutMemory, outcome)
        End Function

        ''' <summary>Die Vorschau einer schon geschriebenen linearen DNG, gerechnet wie ihre Kachel.</summary>
        Friend Shared Function RenderPreview(dngPath As String, startRecipe As ImageAdjustments) As LinearDngPreview
            Dim adjustments = If(startRecipe?.Clone(), ImageAdjustments.ForUneditedRaw(dngPath))
            Using bitmap = ImageProcessor.RenderPreviewBitmap(dngPath, adjustments, PreviewLongSide, preferReducedRawDecode:=True)
                If bitmap Is Nothing OrElse bitmap.Width <= 0 OrElse bitmap.Height <= 0 Then Return Nothing
                Using data = JpegEncoder.Encode(bitmap, PreviewJpegQuality)
                    If data Is Nothing Then Return Nothing
                    Dim result As New LinearDngPreview With {.Jpeg = data.ToArray(), .Width = bitmap.Width, .Height = bitmap.Height}
                    Return If(AddThumbnail(result, bitmap), result, Nothing)
                End Using
            End Using
        End Function

        ''' <summary>Legt das kleine ungepackte Bild (<see cref="ThumbnailLongSide"/>) zur Vorschau.</summary>
        Private Shared Function AddThumbnail(preview As LinearDngPreview, bitmap As SKBitmap) As Boolean
            Dim scale = Math.Min(1.0, ThumbnailLongSide / CDbl(Math.Max(bitmap.Width, bitmap.Height)))
            Dim width = Math.Max(1, CInt(Math.Round(bitmap.Width * scale)))
            Dim height = Math.Max(1, CInt(Math.Round(bitmap.Height * scale)))
            Using small = ImageProcessor.ResizeFast(bitmap, New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque),
                                                    New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                If small Is Nothing Then Return False
                Dim colors = small.Pixels
                Dim rgb(width * height * 3 - 1) As Byte
                For i = 0 To colors.Length - 1
                    rgb(i * 3) = colors(i).Red
                    rgb(i * 3 + 1) = colors(i).Green
                    rgb(i * 3 + 2) = colors(i).Blue
                Next
                preview.Thumbnail = rgb
                preview.ThumbnailWidth = width
                preview.ThumbnailHeight = height
                Return True
            End Using
        End Function

        ''' <summary>Schreibt <paramref name="image"/> in der Form und mit dem Kopfraum ab Werk
        ''' (<see cref="DefaultSampleFormat"/>, Kopfraum aus den Daten nach <see cref="HeadroomStopsFor"/>).</summary>
        Public Shared Function Write(targetPath As String, image As LinearDngImage,
                                     Optional cancellation As CancellationToken = Nothing,
                                     Optional preview As LinearDngPreview = Nothing) As Boolean
            Return Write(targetPath, image, DefaultSampleFormat, HeadroomStopsFor(image), cancellation, preview)
        End Function

        ''' <summary>Schreibt <paramref name="image"/> als lineare DNG nach <paramref name="targetPath"/>.
        ''' False bei ungueltigem Bild, Fehler oder Abbruch; dann liegt am Ziel, was vorher dort lag, und
        ''' keine halbe Datei. Mit <paramref name="preview"/> traegt IFD0 deren kleines Bild, Vollbild und
        ''' Vorschau sind Unterverzeichnisse (siehe <see cref="WriteWithPreview"/>); ohne steht das Vollbild in IFD0.
        ''' Mit <paramref name="throwWithoutMemory"/> kommt fehlender Speicher als Ausnahme heraus;
        ''' <paramref name="outcome"/> nimmt sonst die Art des Fehlers auf.</summary>
        Public Shared Function Write(targetPath As String, image As LinearDngImage, sampleFormat As LinearDngSampleFormat,
                                     headroomStops As Integer,
                                     Optional cancellation As CancellationToken = Nothing,
                                     Optional preview As LinearDngPreview = Nothing,
                                     Optional throwWithoutMemory As Boolean = False,
                                     Optional outcome As ImageProcessor.SaveOutcome = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(targetPath) OrElse Not IsValid(image) Then Return False
            If headroomStops < 0 OrElse headroomStops > MaxHeadroomStops Then Return False
            Try
                Return ImageProcessor.WriteFileAtomic(targetPath,
                    Sub(stream) WriteTo(stream, image, sampleFormat, headroomStops, cancellation, preview))
            Catch ex As OperationCanceledException
                Return False
            Catch ex As Exception When throwWithoutMemory AndAlso PanoramaMemory.IsShortage(ex)
                Throw
            Catch ex As Exception
                DiagnosticLogService.LogException("LinearDngWriter", ex)
                outcome?.NoteFailure(ex)
                Return False
            End Try
        End Function

        ''' <summary>Traegt das Bild alles, was die Datei braucht?</summary>
        Private Shared Function IsValid(image As LinearDngImage) As Boolean
            If image Is Nothing OrElse image.Width <= 0 OrElse image.Height <= 0 Then Return False
            Dim samples = CLng(image.Width) * image.Height * 3L
            If image.Pixels Is Nothing OrElse image.Pixels.LongLength <> samples Then Return False
            If image.ColorMatrix Is Nothing OrElse image.ColorMatrix.Length <> 9 OrElse
               image.ColorMatrix.Any(Function(v) Double.IsNaN(v) OrElse Double.IsInfinity(v)) Then Return False
            If image.AsShotNeutral Is Nothing OrElse image.AsShotNeutral.Length <> 3 OrElse
               image.AsShotNeutral.Any(Function(v) Not (v > 0 AndAlso v < 1000)) Then Return False
            Return Not (Double.IsNaN(image.BaselineExposure) OrElse Double.IsInfinity(image.BaselineExposure))
        End Function

        ''' <summary>Die ganze Datei in <paramref name="stream"/>: Kopf, Vorschau, Streifen, dann die
        ''' Verzeichnisse, zuletzt der Verweis im Kopf. Die Vorschau steht vorn, damit auch ein Leser,
        ''' der nur den Anfang der Datei nach einem JPEG absucht, sie findet.</summary>
        Private Shared Sub WriteTo(stream As Stream, image As LinearDngImage, sampleFormat As LinearDngSampleFormat,
                                   headroomStops As Integer, cancellation As CancellationToken,
                                   preview As LinearDngPreview)
            Const littleEndian As Boolean = True
            Dim width = image.Width
            Dim height = image.Height
            Dim bytesPerSample = If(sampleFormat = LinearDngSampleFormat.Float32, 4, 2)
            Dim rowBytes = CLng(width) * 3L * bytesPerSample
            Dim rowsPerStrip = CInt(Math.Max(1L, Math.Min(height, StripBytesTarget \ rowBytes)))
            Dim tiled = sampleFormat = LinearDngSampleFormat.UInt16Lossless
            Dim tilesAcross = (width + TileSize - 1) \ TileSize
            Dim stripCount = If(tiled, tilesAcross * ((height + TileSize - 1) \ TileSize),
                                (height + rowsPerStrip - 1) \ rowsPerStrip)

            ' Kopf "II", 42, Verweis auf IFD0 (wird am Ende eingetragen).
            stream.Write(New Byte() {&H49, &H49, 42, 0, 0, 0, 0, 0}, 0, 8)
            Dim hasPreview = preview IsNot Nothing AndAlso preview.Jpeg IsNot Nothing AndAlso preview.Jpeg.Length > 0 AndAlso
                             preview.Width > 0 AndAlso preview.Height > 0 AndAlso
                             preview.ThumbnailWidth > 0 AndAlso preview.ThumbnailHeight > 0 AndAlso preview.Thumbnail IsNot Nothing AndAlso
                             preview.Thumbnail.Length = preview.ThumbnailWidth * preview.ThumbnailHeight * 3
            Dim previewOffset = 0L
            Dim thumbnailOffset = 0L
            If hasPreview Then
                previewOffset = stream.Position
                stream.Write(preview.Jpeg, 0, preview.Jpeg.Length)
                If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
                thumbnailOffset = stream.Position
                stream.Write(preview.Thumbnail, 0, preview.Thumbnail.Length)
                If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
            End If

            ' DIE STREIFEN, mehrere gleichzeitig gerechnet und in Reihenfolge geschrieben. In Gruppen
            ' so gross wie die Zahl der Kerne, damit nicht das ganze gepackte Bild im Speicher steht.
            Dim scale = Math.Pow(2.0, -headroomStops)
            Dim offsets(stripCount - 1) As Long
            Dim counts(stripCount - 1) As Long
            Dim batch = Math.Max(1, Environment.ProcessorCount)
            For first = 0 To stripCount - 1 Step batch
                cancellation.ThrowIfCancellationRequested()
                Dim size = Math.Min(batch, stripCount - first)
                Dim packed = New Byte(size - 1)() {}
                Dim start = first
                Parallel.For(0, size, New ParallelOptions With {.CancellationToken = cancellation},
                    Sub(i)
                        Dim strip = start + i
                        If tiled Then
                            packed(i) = EncodeTile(image.Pixels, width, height, (strip Mod tilesAcross) * TileSize,
                                                   (strip \ tilesAcross) * TileSize, scale)
                            Return
                        End If
                        Dim firstRow = strip * rowsPerStrip
                        Dim rows = Math.Min(rowsPerStrip, height - firstRow)
                        packed(i) = EncodeStrip(image.Pixels, width, firstRow, rows, sampleFormat, scale)
                    End Sub)
                For i = 0 To size - 1
                    offsets(first + i) = stream.Position
                    counts(first + i) = packed(i).Length
                    stream.Write(packed(i), 0, packed(i).Length)
                    If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
                Next
            Next
            cancellation.ThrowIfCancellationRequested()
            ' Klassisches TIFF adressiert mit 32 Bit; die Verzeichnisse rechnen ihre Lage mit Integer.
            If stream.Position > Integer.MaxValue - 16L * 1024 * 1024 Then
                Throw New IOException("Lineare DNG groesser als 2 GB")
            End If

            Dim metadata = If(String.IsNullOrWhiteSpace(image.MetadataSourcePath), Nothing,
                              ExifBuilderService.CollectFields(image.MetadataSourcePath))
            ' Mit eingerechneter Objektivkorrektur ohne die Angaben zum Objektiv: sonst faende jede
            ' Entwicklung (auch eine fremde) ein Profil und korrigierte ein zweites Mal.
            Dim exifFields = If(metadata?.Exif, New List(Of GeotagService.TiffField)()).
                             Where(Function(f) Not image.LensCorrected OrElse Not LensExifTags.Contains(f.Tag)).
                             OrderBy(Function(f) f.Tag).ToList()
            Dim hasGps = metadata IsNot Nothing AndAlso metadata.HasGps

            ' IFD0 zweimal bauen: erst mit Platzhaltern fuer die Verweise auf Aufnahme- und
            ' Ortsverzeichnis, um ihre Lage zu kennen; die Laenge haengt an den Verweisen nicht.
            ' MIT VORSCHAU: IFD0 ist das kleine ungepackte Bild und traegt alles, was fuer die ganze
            ' Datei gilt (Kamera, Farbe, XMP, Aufnahmedaten); Vollbild und Vorschau stehen als
            ' Unterverzeichnisse (SubIFDs) mit nur ihren eigenen Feldern dahinter.
            Dim ifd0Offset = stream.Position
            Dim placeholder = BuildMainFields(image, sampleFormat, headroomStops, rowsPerStrip, offsets, counts,
                                              metadata, exifFields.Count > 0, hasGps, 0, 0, littleEndian)
            If hasPreview Then placeholder = SplitForPreview(placeholder, preview, thumbnailOffset, 0, 0, littleEndian).Root
            Dim ifd0Length = GeotagService.BuildIfd(placeholder, CInt(ifd0Offset), littleEndian).Length
            Dim position = Even(ifd0Offset + ifd0Length)
            Dim exifBlock As Byte() = Nothing
            Dim exifOffset = 0L
            If exifFields.Count > 0 Then
                exifOffset = position
                exifBlock = GeotagService.BuildIfd(exifFields, CInt(exifOffset), littleEndian)
                position = Even(exifOffset + exifBlock.Length)
            End If
            Dim gpsBlock As Byte() = Nothing
            Dim gpsOffset = 0L
            If hasGps Then
                gpsOffset = position
                Dim gpsFields = GeotagService.BuildGpsFields(metadata.Latitude, metadata.Longitude, metadata.Altitude, littleEndian)
                gpsBlock = GeotagService.BuildIfd(gpsFields, CInt(gpsOffset), littleEndian)
                position = Even(gpsOffset + gpsBlock.Length)
            End If
            Dim mainFields = BuildMainFields(image, sampleFormat, headroomStops, rowsPerStrip, offsets, counts,
                                             metadata, exifBlock IsNot Nothing, gpsBlock IsNot Nothing,
                                             exifOffset, gpsOffset, littleEndian)
            Dim previewBlock As Byte() = Nothing
            Dim rawBlock As Byte() = Nothing
            If hasPreview Then
                Dim previewIfdOffset = position
                previewBlock = GeotagService.BuildIfd(PreviewFields(preview, previewOffset, littleEndian), CInt(previewIfdOffset), littleEndian)
                Dim rawOffset = Even(previewIfdOffset + previewBlock.Length)
                Dim split = SplitForPreview(mainFields, preview, thumbnailOffset, rawOffset, previewIfdOffset, littleEndian)
                mainFields = split.Root
                rawBlock = GeotagService.BuildIfd(split.Raw, CInt(rawOffset), littleEndian)
            End If
            Dim ifd0 = GeotagService.BuildIfd(mainFields, CInt(ifd0Offset), littleEndian)
            stream.Write(ifd0, 0, ifd0.Length)
            If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
            If exifBlock IsNot Nothing Then
                stream.Write(exifBlock, 0, exifBlock.Length)
                If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
            End If
            If gpsBlock IsNot Nothing Then
                stream.Write(gpsBlock, 0, gpsBlock.Length)
                If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
            End If
            If previewBlock IsNot Nothing Then
                stream.Write(previewBlock, 0, previewBlock.Length)
                If stream.Position Mod 2 <> 0 Then stream.WriteByte(0)
            End If
            If rawBlock IsNot Nothing Then stream.Write(rawBlock, 0, rawBlock.Length)

            Dim header(3) As Byte
            GeotagService.WriteUInt32(header, 0, CUInt(ifd0Offset), littleEndian)
            stream.Position = 4
            stream.Write(header, 0, 4)
            stream.Position = stream.Length
        End Sub

        Private Shared Function Even(value As Long) As Long
            Return If(value Mod 2 = 0, value, value + 1)
        End Function

        ''' <summary>Die Felder, die nur das Vollbild beschreiben; mit Vorschau stehen sie in seinem
        ''' Unterverzeichnis, alles andere in IFD0.</summary>
        Private Shared ReadOnly RawImageTags As New HashSet(Of Integer) From {
            TagNewSubFileType, TagImageWidth, TagImageLength, TagBitsPerSample, TagCompression, TagPhotometric,
            TagStripOffsets, TagSamplesPerPixel, TagRowsPerStrip, TagStripByteCounts, TagPlanarConfig,
            TagSampleFormat, TagPredictor, TagWhiteLevel, TagTileWidth, TagTileLength, TagTileOffsets, TagTileByteCounts}

        Private Const TagSubIfds As Integer = 330
        Private Const TagPreviewColorSpace As Integer = 50970
        ''' <summary>Compression 7 (JPEG) und PhotometricInterpretation 6 (YCbCr) der Vorschau.</summary>
        Private Const JpegCompression As Integer = 7
        Private Const YCbCrInterpretation As Integer = 6
        ''' <summary>PreviewColorSpace sRGB.</summary>
        Private Const PreviewColorSpaceSrgb As Integer = 2
        ''' <summary>PhotometricInterpretation 2 (RGB), ungepackt: das kleine Bild in IFD0.</summary>
        Private Const RgbInterpretation As Integer = 2
        Private Const NoCompression As Integer = 1
        Private Const TagYCbCrSubSampling As Integer = 530

        ''' <summary>Die Felder der Vorschau als eigenes Unterverzeichnis. Die Ausrichtung steht nur in
        ''' IFD0, sie gilt fuer die ganze Datei. Die Farbaufloesung ist die von <see cref="JpegEncoder"/>
        ''' (4:4:4); ohne das Feld gilt nach TIFF 4:2:0.</summary>
        Private Shared Function PreviewFields(preview As LinearDngPreview, previewOffset As Long,
                                              littleEndian As Boolean) As List(Of GeotagService.TiffField)
            Return New List(Of GeotagService.TiffField) From {
                LongField(TagNewSubFileType, {1L}, littleEndian),
                LongField(TagImageWidth, {CLng(preview.Width)}, littleEndian),
                LongField(TagImageLength, {CLng(preview.Height)}, littleEndian),
                ShortField(TagBitsPerSample, {8, 8, 8}, littleEndian),
                ShortField(TagCompression, {JpegCompression}, littleEndian),
                ShortField(TagPhotometric, {YCbCrInterpretation}, littleEndian),
                LongField(TagStripOffsets, {previewOffset}, littleEndian),
                ShortField(TagSamplesPerPixel, {3}, littleEndian),
                LongField(TagRowsPerStrip, {CLng(preview.Height)}, littleEndian),
                LongField(TagStripByteCounts, {CLng(preview.Jpeg.Length)}, littleEndian),
                ShortField(TagPlanarConfig, {1}, littleEndian),
                ShortField(TagYCbCrSubSampling, {1, 1}, littleEndian),
                LongField(TagPreviewColorSpace, {CLng(PreviewColorSpaceSrgb)}, littleEndian)}
        End Function

        ''' <summary>Teilt die Felder der Datei: IFD0 bekommt alles ausser den Feldern des Vollbilds und
        ''' dazu die des kleinen Bildes samt den Verweisen auf die Unterverzeichnisse, das Vollbild zuerst;
        ''' dessen Unterverzeichnis bekommt die Felder des Vollbilds. Beide nach Nummer aufsteigend.</summary>
        Private Shared Function SplitForPreview(fields As List(Of GeotagService.TiffField), preview As LinearDngPreview,
                                                thumbnailOffset As Long, rawIfdOffset As Long, previewIfdOffset As Long,
                                                littleEndian As Boolean) As (Root As List(Of GeotagService.TiffField), Raw As List(Of GeotagService.TiffField))
            Dim raw = fields.Where(Function(f) RawImageTags.Contains(f.Tag)).OrderBy(Function(f) f.Tag).ToList()
            Dim root = fields.Where(Function(f) Not RawImageTags.Contains(f.Tag)).ToList()
            root.AddRange({
                LongField(TagNewSubFileType, {1L}, littleEndian),
                LongField(TagImageWidth, {CLng(preview.ThumbnailWidth)}, littleEndian),
                LongField(TagImageLength, {CLng(preview.ThumbnailHeight)}, littleEndian),
                ShortField(TagBitsPerSample, {8, 8, 8}, littleEndian),
                ShortField(TagCompression, {NoCompression}, littleEndian),
                ShortField(TagPhotometric, {RgbInterpretation}, littleEndian),
                LongField(TagStripOffsets, {thumbnailOffset}, littleEndian),
                ShortField(TagSamplesPerPixel, {3}, littleEndian),
                LongField(TagRowsPerStrip, {CLng(preview.ThumbnailHeight)}, littleEndian),
                LongField(TagStripByteCounts, {CLng(preview.Thumbnail.Length)}, littleEndian),
                ShortField(TagPlanarConfig, {1}, littleEndian),
                LongField(TagSubIfds, {rawIfdOffset, previewIfdOffset}, littleEndian),
                LongField(TagPreviewColorSpace, {CLng(PreviewColorSpaceSrgb)}, littleEndian)})
            Return (root.OrderBy(Function(f) f.Tag).ToList(), raw)
        End Function

        ''' <summary>Die Felder des Vollbilds, nach Nummer aufsteigend (manche Leser hoeren nach dem
        ''' ersten Rueckschritt auf).</summary>
        Private Shared Function BuildMainFields(image As LinearDngImage, sampleFormat As LinearDngSampleFormat,
                                                headroomStops As Integer, rowsPerStrip As Integer,
                                                offsets As Long(), counts As Long(),
                                                metadata As ExifBuilderService.ExifFieldSet,
                                                withExif As Boolean, withGps As Boolean,
                                                exifOffset As Long, gpsOffset As Long,
                                                littleEndian As Boolean) As List(Of GeotagService.TiffField)
            Dim isFloat = sampleFormat = LinearDngSampleFormat.Float16 OrElse sampleFormat = LinearDngSampleFormat.Float32
            Dim tiled = sampleFormat = LinearDngSampleFormat.UInt16Lossless
            Dim bits = If(sampleFormat = LinearDngSampleFormat.Float32, 32, 16)
            Dim make = If(image.Make, "").Trim()
            Dim model = If(image.Model, "").Trim()
            ' Ein Wert je Kanal: mit nur einem verwerfen manche Programme das Feld und nehmen die Vorgabe,
            ' bei Gleitkomma 1, und das Bild ist ganz ausgefressen.
            Dim white = If(isFloat, CLng(FloatWhiteLevel), 65535L)
            Dim fields As New List(Of GeotagService.TiffField) From {
                LongField(TagNewSubFileType, {0L}, littleEndian),
                LongField(TagImageWidth, {CLng(image.Width)}, littleEndian),
                LongField(TagImageLength, {CLng(image.Height)}, littleEndian),
                ShortField(TagBitsPerSample, {bits, bits, bits}, littleEndian),
                ShortField(TagCompression, {If(isFloat, 8, If(tiled, JpegCompression, 1))}, littleEndian),
                ShortField(TagPhotometric, {LinearRawInterpretation}, littleEndian),
                ShortField(TagOrientation, {1}, littleEndian),
                ShortField(TagSamplesPerPixel, {3}, littleEndian),
                ShortField(TagPlanarConfig, {1}, littleEndian),
                AsciiField(TagSoftware, "FerrumPix"),
                ShortField(TagSampleFormat, If(isFloat, {TiffTypeFloat, TiffTypeFloat, TiffTypeFloat}, {1, 1, 1}), littleEndian),
                ByteField(TagXmp, System.Text.Encoding.UTF8.GetBytes(BuildXmp(image, sampleFormat, headroomStops))),
                ByteField(TagDngVersion, {1, 4, 0, 0}),
                ByteField(TagDngBackwardVersion, If(isFloat, New Byte() {1, 4, 0, 0}, New Byte() {1, 1, 0, 0})),
                AsciiField(TagUniqueCameraModel, DngCameraModelName.For(image.CameraName, make, model)),
                LongField(TagWhiteLevel, {white, white, white}, littleEndian),
                SignedRationalField(TagColorMatrix1, image.ColorMatrix, littleEndian),
                RationalField(TagAsShotNeutral, image.AsShotNeutral, littleEndian),
                SignedRationalField(TagBaselineExposure, {image.BaselineExposure + headroomStops + image.BaselineCameraBase}, littleEndian),
                ShortField(TagCalibrationIlluminant1, {IlluminantD65}, littleEndian)
            }
            If tiled Then
                fields.Add(LongField(TagTileWidth, {CLng(TileSize)}, littleEndian))
                fields.Add(LongField(TagTileLength, {CLng(TileSize)}, littleEndian))
                fields.Add(LongField(TagTileOffsets, offsets, littleEndian))
                fields.Add(LongField(TagTileByteCounts, counts, littleEndian))
            Else
                fields.Add(LongField(TagStripOffsets, offsets, littleEndian))
                fields.Add(LongField(TagRowsPerStrip, {CLng(rowsPerStrip)}, littleEndian))
                fields.Add(LongField(TagStripByteCounts, counts, littleEndian))
            End If
            If isFloat Then fields.Add(ShortField(TagPredictor, {FloatingPointPredictor}, littleEndian))
            If make.Length > 0 Then fields.Add(AsciiField(TagMake, make))
            If model.Length > 0 Then fields.Add(AsciiField(TagModel, model))
            ' Die uebrigen Textfelder der Bezugsaufnahme (Zeit, Urheber, Rechte); Kamera und Programm
            ' stehen schon oben.
            If metadata?.Ifd0 IsNot Nothing Then
                For Each field In metadata.Ifd0
                    If field.FieldType <> GeotagService.TiffTypeAscii Then Continue For
                    If fields.Any(Function(f) f.Tag = field.Tag) Then Continue For
                    fields.Add(field)
                Next
            End If
            If withExif Then fields.Add(LongField(TagExifIfd, {exifOffset}, littleEndian))
            If withGps Then fields.Add(LongField(TagGpsIfd, {gpsOffset}, littleEndian))
            Return fields.OrderBy(Function(f) f.Tag).ToList()
        End Function

        ''' <summary>Das Herkunftsfeld als XMP-Paket, mit Stichwoertern in dc:subject und, sobald eines
        ''' unter einem anderen haengt, mit den Stufen (<see cref="KeywordXmpFields.NewPathTexts"/>).</summary>
        Private Shared Function BuildXmp(image As LinearDngImage, sampleFormat As LinearDngSampleFormat,
                                         headroomStops As Integer) As String
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Dim keywords = If(image.Keywords, New List(Of String)()).
                           Where(Function(k) Not String.IsNullOrWhiteSpace(k)).Select(Function(k) k.Trim()).ToList()
            Dim text As New System.Text.StringBuilder()
            text.Append("<?xpacket begin=""").Append(ChrW(&HFEFF)).Append(""" id=""W5M0MpCehiHzreSzNTczkc9d""?>")
            text.Append("<x:xmpmeta xmlns:x=""adobe:ns:meta/""><rdf:RDF xmlns:rdf=""http://www.w3.org/1999/02/22-rdf-syntax-ns#"">")
            text.Append("<rdf:Description rdf:about="""" xmlns:fplin=""").Append(OwnNamespace).Append("""")
            Dim keywordPaths = KeywordXmpFields.NewPathTexts(keywords)
            If keywordPaths.Count > 0 Then text.Append(" xmlns:lr=""http://ns.adobe.com/lightroom/1.0/""")
            If keywords.Count > 0 Then text.Append(" xmlns:dc=""http://purl.org/dc/elements/1.1/""")
            text.Append(" fplin:Version=""").Append(FormatVersion.ToString(inv)).Append("""")
            text.Append(" fplin:Origin=""").Append(Escape(image.Origin)).Append("""")
            text.Append(" fplin:HeadroomStops=""").Append(headroomStops.ToString(inv)).Append("""")
            text.Append(" fplin:SampleFormat=""").Append(sampleFormat.ToString()).Append("""")
            text.Append(" fplin:LensCorrected=""").Append(If(image.LensCorrected, "True", "False")).Append("""")
            If image.LensCorrected Then text.Append(" fplin:LensName=""").Append(Escape(image.LensName)).Append("""")
            If Not String.IsNullOrEmpty(image.Denoise) Then text.Append(" fplin:Denoise=""").Append(Escape(image.Denoise)).Append("""")
            If Double.IsFinite(image.CameraBaseOffset) Then
                text.Append(" fplin:CameraBaseOffset=""").Append(image.CameraBaseOffset.ToString("R", inv)).Append("""")
            End If
            If Double.IsFinite(image.SourceLevelEv) AndAlso image.SourceLevelEv <> 0.0 Then
                text.Append(" fplin:SourceLevelEv=""").Append(image.SourceLevelEv.ToString("R", inv)).Append("""")
            End If
            If image.BaselineCameraBase <> 0.0 Then
                text.Append(" fplin:BaselineCameraBase=""").Append(image.BaselineCameraBase.ToString("R", inv)).Append("""")
            End If
            If Not String.IsNullOrEmpty(image.CameraName) Then text.Append(" fplin:CameraName=""").Append(Escape(image.CameraName)).Append("""")
            text.Append(" fplin:Recipe=""").Append(Escape(image.Recipe)).Append("""")
            If keywords.Count = 0 Then
                text.Append("/>")
            Else
                text.Append("><dc:subject><rdf:Bag>")
                For Each keyword In keywords
                    text.Append("<rdf:li>").Append(Escape(keyword)).Append("</rdf:li>")
                Next
                text.Append("</rdf:Bag></dc:subject>")
                If keywordPaths.Count > 0 Then
                    text.Append("<lr:hierarchicalSubject><rdf:Bag>")
                    For Each keywordPath In keywordPaths
                        text.Append("<rdf:li>").Append(Escape(keywordPath)).Append("</rdf:li>")
                    Next
                    text.Append("</rdf:Bag></lr:hierarchicalSubject>")
                End If
                text.Append("</rdf:Description>")
            End If
            text.Append("</rdf:RDF></x:xmpmeta><?xpacket end=""w""?>")
            Return text.ToString()
        End Function

        Private Shared Function Escape(value As String) As String
            Return If(Security.SecurityElement.Escape(If(value, "")), "")
        End Function

        ''' <summary>Liest das Vollbild einer eigenen linearen DNG in 16 Bit Ganzzahl oder halber
        ''' Gleitkommazahl (<see cref="DefaultSampleFormat"/>, <see cref="HdrSampleFormat"/>) in die Einheiten zurueck, in denen es geschrieben wurde: das Weiss der Bezugsaufnahme ist 1,
        ''' der Kopfraum liegt darueber. Bis auf die Stufung der Form genau das Bild vor dem Schreiben.
        ''' Dazu, ob die Objektivkorrektur eingerechnet ist. Gebraucht fuer ein frueheres Ergebnis als
        ''' Pinselquelle (MergeResultLayers). Nothing bei fremden Dateien und bei jeder anderen Form.</summary>
        Public Shared Function ReadOwn(path As String) As LinearDngImage
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)
                If Not IsOwnLinearDng(directories) Then Return Nothing
                Dim half = RawDecodeService.TryReadOwnFloat(path)
                If half IsNot Nothing Then
                    Dim whiteScale = CSng(Math.Pow(2.0, HeadroomStopsOf(directories)))
                    Dim values(half.Values.Length - 1) As Single
                    Parallel.For(0, half.Height,
                        Sub(y)
                            Dim start = y * half.Width * 3
                            For i = start To start + half.Width * 3 - 1
                                values(i) = RawDecodeService.OwnFloatValues(half.Values(i)) * whiteScale
                            Next
                        End Sub)
                    Return New LinearDngImage With {.Width = half.Width, .Height = half.Height, .Pixels = values,
                                                    .LensCorrected = BakedStepsOf(directories).LensCorrected}
                End If
                Dim width, height As Integer
                Dim stored = TiffPreviewService.TryReadRgb16(path, width, height)
                If stored Is Nothing Then Return Nothing
                Dim scale = CSng(Math.Pow(2.0, HeadroomStopsOf(directories)) / 65535.0)
                Dim pixels(stored.Length - 1) As Single
                Parallel.For(0, height,
                    Sub(y)
                        Dim start = y * width * 3
                        For i = start To start + width * 3 - 1
                            pixels(i) = stored(i) * scale
                        Next
                    End Sub)
                Return New LinearDngImage With {.Width = width, .Height = height, .Pixels = pixels,
                                                .LensCorrected = BakedStepsOf(directories).LensCorrected}
            Catch ex As Exception
                DiagnosticLogService.LogException("LinearDng.ReadOwn", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Ist diese Datei eine lineare DNG aus diesem Schreiber? Gefragt wird nur das
        ''' Herkunftsfeld; fremde LinearRaw-DNGs tragen es nicht.</summary>
        Friend Shared Function IsOwnLinearDng(directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            If directories Is Nothing Then Return False
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim version = xmp.XmpMeta?.GetProperty(OwnNamespace, "Version")?.Value
                    If Not String.IsNullOrEmpty(version) Then Return True
                Next
            Catch
                Return False
            End Try
            Return False
        End Function

        ''' <summary>Nennt das Herkunftsfeld halbe Gleitkommazahlen (<see cref="LinearDngSampleFormat.Float16"/>)?</summary>
        Friend Shared Function IsHalfFloat(directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            If directories Is Nothing Then Return False
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Return String.Equals(meta.GetProperty(OwnNamespace, "SampleFormat")?.Value, NameOf(LinearDngSampleFormat.Float16), StringComparison.Ordinal)
                Next
            Catch
                Return False
            End Try
            Return False
        End Function

        Private Shared ReadOnly MergedOrigins As New HashSet(Of String)({"hdr", "pano", "stack"}, StringComparer.OrdinalIgnoreCase)

        ''' <summary>Ist diese Datei eine eigene lineare DNG aus einem Zusammenfuegen mehrerer Aufnahmen
        ''' (Art im Herkunftsfeld "hdr", "pano" oder "stack")? Ebenso jedes gespeicherte Ergebnis der
        ''' Arbeitsflaeche mit Arbeitsstand (<see cref="MergeSessionFile"/>), also auch das TIFF aus
        ''' fertigen Bildern.</summary>
        Friend Shared Function IsMergedResult(directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            If directories Is Nothing Then Return False
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If MergeSessionFile.HasMarker(meta) Then Return True
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Dim origin = If(meta.GetProperty(OwnNamespace, "Origin")?.Value, "")
                    Return MergedOrigins.Contains(origin)
                Next
            Catch
                Return False
            End Try
            Return False
        End Function

        ''' <summary>Was das Herkunftsfeld einer eigenen linearen DNG ueber die Bildpunkte sagt:
        ''' Objektivkorrektur und Entrauschen schon eingerechnet? Bei jeder anderen Datei beides False.</summary>
        Friend Shared Function BakedStepsOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As (LensCorrected As Boolean, Denoised As Boolean)
            If directories Is Nothing Then Return (False, False)
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Dim lens = String.Equals(meta.GetProperty(OwnNamespace, "LensCorrected")?.Value, "True", StringComparison.OrdinalIgnoreCase)
                    Dim denoised = Not String.IsNullOrEmpty(meta.GetProperty(OwnNamespace, "Denoise")?.Value)
                    Return (lens, denoised)
                Next
            Catch
                Return (False, False)
            End Try
            Return (False, False)
        End Function

        ''' <summary>Die Abweichung der Grundbelichtung der Bezugsaufnahme vom festen Wert, wie das
        ''' Herkunftsfeld sie nennt (<see cref="LinearDngImage.CameraBaseOffset"/>); NaN ohne.</summary>
        Friend Shared Function CameraBaseOffsetOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As Double
            If directories Is Nothing Then Return Double.NaN
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Dim value As Double
                    If Double.TryParse(meta.GetProperty(OwnNamespace, "CameraBaseOffset")?.Value, Globalization.NumberStyles.Float,
                                       Globalization.CultureInfo.InvariantCulture, value) AndAlso Math.Abs(value) <= 5.0 Then Return value
                    Return Double.NaN
                Next
            Catch
                Return Double.NaN
            End Try
            Return Double.NaN
        End Function

        ''' <summary>Der Pegelabgleich der Bezugsaufnahme in Stufen, wie das Herkunftsfeld ihn nennt
        ''' (<see cref="LinearDngImage.SourceLevelEv"/>); 0 ohne.</summary>
        Friend Shared Function SourceLevelEvOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As Double
            Return OwnStopsOf(directories, "SourceLevelEv")
        End Function

        ''' <summary>Der Anteil der Kamera, der in BaselineExposure steckt, wie das Herkunftsfeld ihn nennt
        ''' (<see cref="LinearDngImage.BaselineCameraBase"/>); 0 ohne, dann fuehrt das Feld nur die Stufe
        ''' der Aufnahme und den Kopfraum.</summary>
        Friend Shared Function BaselineCameraBaseOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As Double
            Return OwnStopsOf(directories, "BaselineCameraBase")
        End Function

        ''' <summary>Eine Angabe des Herkunftsfelds in Blendenstufen; 0 bei jeder anderen Datei, ohne sie
        ''' und bei einem Wert ausserhalb des Moeglichen.</summary>
        Private Shared Function OwnStopsOf(directories As IEnumerable(Of MetadataExtractor.Directory), name As String) As Double
            If directories Is Nothing Then Return 0.0
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Dim value As Double
                    If Double.TryParse(meta.GetProperty(OwnNamespace, name)?.Value, Globalization.NumberStyles.Float,
                                       Globalization.CultureInfo.InvariantCulture, value) AndAlso Math.Abs(value) <= 10.0 Then Return value
                    Return 0.0
                Next
            Catch
                Return 0.0
            End Try
            Return 0.0
        End Function

        ''' <summary>Die Kamera der Bezugsaufnahme als "Marke|Modell", wie das Herkunftsfeld sie nennt
        ''' (<see cref="LinearDngImage.CameraName"/>); leer ohne.</summary>
        Friend Shared Function CameraNameOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As String
            If directories Is Nothing Then Return ""
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Return If(meta.GetProperty(OwnNamespace, "CameraName")?.Value, "").Trim()
                Next
            Catch
                Return ""
            End Try
            Return ""
        End Function

        ''' <summary>Der Kopfraum in Blendenstufen, den eine eigene lineare DNG im Herkunftsfeld nennt;
        ''' 0 bei jeder anderen Datei und bei einem Wert ausserhalb des Erlaubten.</summary>
        Friend Shared Function HeadroomStopsOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer
            If directories Is Nothing Then Return 0
            Try
                For Each xmp In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim meta = xmp.XmpMeta
                    If String.IsNullOrEmpty(meta?.GetProperty(OwnNamespace, "Version")?.Value) Then Continue For
                    Dim stops As Integer
                    If Integer.TryParse(meta.GetProperty(OwnNamespace, "HeadroomStops")?.Value, Globalization.NumberStyles.Integer,
                                        Globalization.CultureInfo.InvariantCulture, stops) AndAlso
                       stops >= 0 AndAlso stops <= MaxHeadroomStops Then Return stops
                    Return 0
                Next
            Catch
                Return 0
            End Try
            Return 0
        End Function

        ''' <summary>Ein Wert als 16 Bit Ganzzahl, wie ihn beide Ganzzahlformen ablegen.</summary>
        Private Shared Function StoredValue(pixel As Single, scale As Double) As Integer
            Dim v = CDbl(pixel) * scale
            Return If(Double.IsNaN(v) OrElse v <= 0, 0, If(v >= 1.0, 65535, CInt(Math.Round(v * 65535.0))))
        End Function

        ''' <summary>Eine Kachel als verlustfreies JPEG. Ueber den Bildrand hinaus wiederholt sie die
        ''' letzte Spalte und Zeile; das packt sich am kleinsten, und der Leser schneidet es ab.</summary>
        Private Shared Function EncodeTile(pixels As Single(), width As Integer, height As Integer,
                                           left As Integer, top As Integer, scale As Double) As Byte()
            Dim samples(TileSize * TileSize * 3 - 1) As UShort
            Dim target = 0
            For y = top To top + TileSize - 1
                Dim rowStart = Math.Min(y, height - 1) * width
                For x = left To left + TileSize - 1
                    Dim source = (rowStart + Math.Min(x, width - 1)) * 3
                    samples(target) = CUShort(StoredValue(pixels(source), scale))
                    samples(target + 1) = CUShort(StoredValue(pixels(source + 1), scale))
                    samples(target + 2) = CUShort(StoredValue(pixels(source + 2), scale))
                    target += 3
                Next
            Next
            Return LosslessJpegEncoder.Encode(samples, TileSize, TileSize)
        End Function

        ''' <summary>Ein Streifen als Bytes, wie er in der Datei steht.</summary>
        Private Shared Function EncodeStrip(pixels As Single(), width As Integer, firstRow As Integer, rows As Integer,
                                           sampleFormat As LinearDngSampleFormat, scale As Double) As Byte()
            Dim values = width * 3
            Select Case sampleFormat
                Case LinearDngSampleFormat.UInt16
                    Dim raw(rows * values * 2 - 1) As Byte
                    Dim target = 0
                    For row = firstRow To firstRow + rows - 1
                        Dim source = CLng(row) * values
                        For i = 0 To values - 1
                            Dim stored = StoredValue(pixels(CInt(source + i)), scale)
                            raw(target) = CByte(stored And &HFF)
                            raw(target + 1) = CByte(stored >> 8)
                            target += 2
                        Next
                    Next
                    Return raw
                Case Else
                    Dim bytesPerSample = If(sampleFormat = LinearDngSampleFormat.Float32, 4, 2)
                    Dim rowBytes = values * bytesPerSample
                    Dim planes(rows * rowBytes - 1) As Byte
                    Dim rowBuffer(rowBytes - 1) As Byte
                    For r = 0 To rows - 1
                        Dim source = CLng(firstRow + r) * values
                        ' Gleitkomma-Vorhersage (TIFF Technical Note 3): die Bytes jedes Werts nach
                        ' Wertigkeit in Ebenen, die hoechste zuerst, dann jedes Byte als Abstand zum Byte
                        ' desselben Kanals davor (Abstand drei Bytes bei drei Werten je Punkt).
                        For i = 0 To values - 1
                            Dim v = CDbl(pixels(CInt(source + i))) * scale
                            Dim clamped = If(Double.IsNaN(v) OrElse v <= 0, 0.0, Math.Min(1.0, v)) * FloatWhiteLevel
                            If bytesPerSample = 4 Then
                                Dim bitsValue = BitConverter.SingleToUInt32Bits(CSng(clamped))
                                rowBuffer(i) = CByte(bitsValue >> 24)
                                rowBuffer(values + i) = CByte((bitsValue >> 16) And &HFFUI)
                                rowBuffer(2 * values + i) = CByte((bitsValue >> 8) And &HFFUI)
                                rowBuffer(3 * values + i) = CByte(bitsValue And &HFFUI)
                            Else
                                Dim bitsValue = BitConverter.HalfToUInt16Bits(CType(CSng(clamped), Half))
                                rowBuffer(i) = CByte(bitsValue >> 8)
                                rowBuffer(values + i) = CByte(bitsValue And &HFFUS)
                            End If
                        Next
                        For i = rowBytes - 1 To 3 Step -1
                            rowBuffer(i) = CByte((CInt(rowBuffer(i)) - CInt(rowBuffer(i - 3))) And &HFF)
                        Next
                        Buffer.BlockCopy(rowBuffer, 0, planes, r * rowBytes, rowBytes)
                    Next
                    Using packed As New MemoryStream()
                        Using zlib As New System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest,
                                                                           leaveOpen:=True)
                            zlib.Write(planes, 0, planes.Length)
                        End Using
                        Return packed.ToArray()
                    End Using
            End Select
        End Function

        Private Shared Function ByteField(tag As Integer, data As Byte()) As GeotagService.TiffField
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeByte, .Count = data.Length, .Data = data}
        End Function

        Private Shared Function AsciiField(tag As Integer, text As String) As GeotagService.TiffField
            Dim data = GeotagService.ExifTextBytes(text).Concat({CByte(0)}).ToArray()
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeAscii, .Count = data.Length, .Data = data}
        End Function

        Private Shared Function ShortField(tag As Integer, values As Integer(), littleEndian As Boolean) As GeotagService.TiffField
            Dim data(values.Length * 2 - 1) As Byte
            For i = 0 To values.Length - 1
                GeotagService.WriteUInt16(data, i * 2, values(i), littleEndian)
            Next
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeShort, .Count = values.Length, .Data = data}
        End Function

        Private Shared Function LongField(tag As Integer, values As Long(), littleEndian As Boolean) As GeotagService.TiffField
            Dim data(values.Length * 4 - 1) As Byte
            For i = 0 To values.Length - 1
                GeotagService.WriteUInt32(data, i * 4, CUInt(values(i)), littleEndian)
            Next
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeLong, .Count = values.Length, .Data = data}
        End Function

        ''' <summary>Brueche mit festem Nenner 1.000.000; genug fuer Matrix und Weiss, ohne dass ein
        ''' Zaehler aus 32 Bit faellt.</summary>
        Private Shared Function SignedRationalField(tag As Integer, values As Double(), littleEndian As Boolean) As GeotagService.TiffField
            Const denominator As Integer = 1000000
            Dim data(values.Length * 8 - 1) As Byte
            For i = 0 To values.Length - 1
                Dim numerator = CInt(Math.Max(Integer.MinValue, Math.Min(Integer.MaxValue, Math.Round(values(i) * denominator))))
                GeotagService.WriteUInt32(data, i * 8, CUInt(CLng(numerator) And &HFFFFFFFFL), littleEndian)
                GeotagService.WriteUInt32(data, i * 8 + 4, CUInt(denominator), littleEndian)
            Next
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeSignedRational, .Count = values.Length, .Data = data}
        End Function

        Private Shared Function RationalField(tag As Integer, values As Double(), littleEndian As Boolean) As GeotagService.TiffField
            Const denominator As UInteger = 1000000UI
            Dim data(values.Length * 8 - 1) As Byte
            For i = 0 To values.Length - 1
                Dim numerator = CUInt(Math.Max(0.0, Math.Min(UInteger.MaxValue, Math.Round(values(i) * denominator))))
                GeotagService.WriteUInt32(data, i * 8, numerator, littleEndian)
                GeotagService.WriteUInt32(data, i * 8 + 4, denominator, littleEndian)
            Next
            Return New GeotagService.TiffField With {.Tag = tag, .FieldType = GeotagService.TiffTypeRational, .Count = values.Length, .Data = data}
        End Function

    End Class

End Namespace
