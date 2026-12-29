Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ' UMGEWANDELTE LINEARE DNGs: was ein Umwandler aus einer RAW ohne einfaches Sensormuster macht.
    '
    ' WELCHE DAS SIND. Canons sRAW und mRAW, Sonys verlustfreie ARW in den Groessen M und S, Nikons sRAW,
    ' Pentax Pixel Shift und X3F. Das Vollbild ist LinearRaw mit drei Kanaelen, IFD0 nennt die Original-RAW
    ' (OriginalRawFileName). Es ist lineares Kameralicht und kein fertiges Bild: als fertiges behandelt
    ' (IsFinishedRgb) kamen die 44 des Bestands 0,6 bis 3,1 EV unter dem Referenzprogramm heraus. Durch die
    ' Basisstufe treffen sie es wie ihre Original-RAW (Diagnostics/LineareDng).
    '
    ' NUR DIESE ORIGINALE, an denen gemessen ist (SourceExtensions). Eine aus einer anderen DNG umgewandelte
    ' sagt ihre Grundbelichtung nicht (IsPhoneDng), eine lineare ohne den Namen des Originals kann ein schon
    ' tonwertkorrigiertes Bild sein, und eine mit einem Kanal kommt aus einer Schwarzweisskamera
    ' (RawDecodeServiceMonochrome.vb).
    '
    ' DER EINGERECHNETE ABGLEICH. Bei Canon, Sony und Nikon stecken die Multiplikatoren der Kamera schon in
    ' den Daten; die DNG nennt sie in AnalogBalance, und AsShotNeutral steht auf fast 1/1/1. Die Kameraantwort
    ' auf das Aufnahmelicht ist also cam_mul mal AnalogBalance. Ohne diesen Faktor suchte die Mischung der zwei
    ' Kameramatrizen ein Licht, das es nicht gab, und das Bild bekam einen Farbstich (dE 13 statt 2 an der 1D X
    ' Mark II). Die Daten selbst entwickelt LibRaw weiter mit cam_mul.
    '
    ' DER PEGEL. Canons Weisspunkt fuer verkleinerte RAW haengt am Modell (canonSmallRawWhites); die DNG bringt
    ' den des Umwandlers mit. Das Verhaeltnis der beiden bringt sie auf die Helligkeit ihrer CR2. Die
    ' Pegelvorgaben der Kamera (TryApplyLevelOverride) gelten nur fuer deren Rohwerte.
    '
    ' DIE STUFE DER AUFNAHME kommt wie bei jeder umgewandelten DNG aus den Herstellerdaten (ConvertedDngStops).
    ' Nur bei X3F gilt das BaselineExposure der DNG: der Umwandler entwickelt die drei Schichten selbst zu
    ' Kamerafarben, die Helligkeit der Original-RAW sagt darueber nichts.
    '
    ' FASSUNG wie bei CHDK- und Telefon-DNGs (ImageAdjustments.ChdkDevelopmentVersion): ohne Rezept und in
    ' neuen 1, eine gespeicherte Bearbeitung ohne das Feld bleibt auf dem alten Weg, auch mit dem
    ' Aufnahmeweiss, das ihre Kelvin-Zahl meinte (ReadCameraColorFacts).
    Partial Public NotInheritable Class RawDecodeService

        ''' DNG-Feld AnalogBalance: je Kanal der Faktor, der schon in den Daten steckt.
        Private Const AnalogBalanceTag As Integer = &HC627
        ''' DNG-Feld WhiteLevel, im Verzeichnis der Rohdaten.
        Private Const DngWhiteLevelTag As Integer = &HC61D
        ''' Die Originale, deren lineare DNGs durch die Basisstufe laufen.
        Private Shared ReadOnly ConvertedLinearSources As String() = {".cr2", ".pef", ".nef", ".arw", ".x3f"}

        ''' <summary>Was eine umgewandelte lineare DNG zur Entwicklung mitbringt.</summary>
        Private NotInheritable Class ConvertedLinearDng
            ''' <summary>AnalogBalance (Rot, Gruen, Blau); 1/1/1, wenn nichts eingerechnet ist.</summary>
            Public Gains As Double() = {1.0, 1.0, 1.0}
            ''' <summary>Pegelabgleich einer verkleinerten Canon-RAW in Stufen, sonst 0.</summary>
            Public LevelEv As Double
            ''' <summary>Endung der Original-RAW in Kleinbuchstaben.</summary>
            Public SourceExtension As String = ""

            Public ReadOnly Property HasBakedBalance As Boolean
                Get
                    Return Gains.Any(Function(g) Math.Abs(g - 1.0) > 0.0001)
                End Get
            End Property
        End Class

        ''' <summary>Ist diese Datei eine umgewandelte lineare DNG, die durch die Basisstufe gehoert (Kopf der
        ''' Datei)?</summary>
        Public Shared Function IsConvertedLinearDngFile(path As String) As Boolean
            Return DngOriginOf(path).Converted IsNot Nothing
        End Function

        ''' <summary>Die Angaben der umgewandelten linearen DNG fuer die Entwicklung in der Fassung
        ''' <paramref name="chdkVersion"/>; Nothing bei jeder anderen Datei und in der Fassung 0.</summary>
        Private Shared Function ConvertedLinearFor(path As String, chdkVersion As Integer) As ConvertedLinearDng
            If chdkVersion < ImageAdjustments.CurrentChdkDevelopmentVersion Then Return Nothing
            Return DngOriginOf(path).Converted
        End Function

        ''' <summary>Liest die Angaben aus den Verzeichnissen der DNG; Nothing, wenn sie keine solche
        ''' ist.</summary>
        Private Shared Function ReadConvertedLinearDng(path As String, directories As IReadOnlyList(Of MetadataExtractor.Directory)) As ConvertedLinearDng
            Dim ifd0 = directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
            If ifd0 Is Nothing OrElse Not ifd0.ContainsTag(OriginalRawFileNameTag) Then Return Nothing
            If MainImageInterpretation(directories) <> LinearRawInterpretation Then Return Nothing
            Dim extension = OriginalRawExtension(ifd0)
            If Not ConvertedLinearSources.Contains(extension) Then Return Nothing
            Dim raw = LinearRawDirectory(directories)
            Dim samples As Integer
            If raw Is Nothing OrElse Not MetadataExtractor.DirectoryExtensions.TryGetInt32(
                raw, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagSamplesPerPixel, samples) OrElse samples <> 3 Then Return Nothing
            ' Rohdaten in JPEG XL laufen schon in jeder Fassung durch die Basisstufe.
            If DngJxlRawService.HasJxlRawData(path) Then Return Nothing

            Dim result As New ConvertedLinearDng With {.SourceExtension = extension}
            Dim balance = DngNumbers(ifd0.GetObject(AnalogBalanceTag))
            If balance IsNot Nothing AndAlso balance.Length = 3 AndAlso balance.All(Function(v) v > 0.0 AndAlso Double.IsFinite(v)) Then
                result.Gains = balance
            End If
            If extension = ".cr2" AndAlso result.HasBakedBalance Then
                Dim modelWhite = CameraBaselineTable.CanonSmallRawWhiteFor(
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel))
                Dim white = DngNumbers(raw.GetObject(DngWhiteLevelTag))
                If modelWhite > 0 AndAlso white IsNot Nothing AndAlso white.Length > 0 AndAlso white(0) > 0.0 Then
                    Dim level = Math.Log(white(0) / modelWhite, 2.0)
                    ' Dieselbe Grenze wie bei der CR2: mehr als drei Stufen ist kein Pegel.
                    If Math.Abs(level) <= 3.0 Then result.LevelEv = level
                End If
            End If
            Return result
        End Function

        ''' <summary>Das groesste Verzeichnis mit LinearRaw, also das der Rohdaten.</summary>
        Private Shared Function LinearRawDirectory(directories As IEnumerable(Of MetadataExtractor.Directory)) As MetadataExtractor.Directory
            Dim best As MetadataExtractor.Directory = Nothing
            Dim bestWidth = -1
            For Each d In directories.OfType(Of MetadataExtractor.Formats.Exif.ExifDirectoryBase)()
                Dim interpretation, width As Integer
                If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(
                    d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagPhotometricInterpretation, interpretation) OrElse
                   interpretation <> LinearRawInterpretation Then Continue For
                If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(
                    d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagImageWidth, width) Then width = 0
                If width > bestWidth Then best = d : bestWidth = width
            Next
            Return best
        End Function

        ''' <summary>Der Wert eines DNG-Felds als Zahlen, gleich ob ganze Zahlen oder Brueche; Nothing,
        ''' wenn es fehlt oder etwas anderes traegt.</summary>
        Private Shared Function DngNumbers(value As Object) As Double()
            If value Is Nothing OrElse TypeOf value Is String Then Return Nothing
            Dim items = If(TryCast(value, Array)?.Cast(Of Object)(), {value})
            Try
                Return items.Select(Function(v) If(TypeOf v Is MetadataExtractor.Rational,
                                                   DirectCast(v, MetadataExtractor.Rational).ToDouble(),
                                                   Convert.ToDouble(v, Globalization.CultureInfo.InvariantCulture))).ToArray()
            Catch ex As Exception When TypeOf ex Is InvalidCastException OrElse TypeOf ex Is FormatException
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Multiplikatoren, die die Kameraantwort auf das Aufnahmelicht neutral machen:
        ''' <paramref name="camMul"/>, bei einer umgewandelten linearen DNG mal dem Abgleich, der schon in
        ''' ihren Daten steckt. Fuer Matrix, Aufnahmeweiss und Kameraprofil; LibRaw bekommt
        ''' <paramref name="camMul"/> selbst.</summary>
        Private Shared Function SceneMultipliers(camMul As Single(), path As String, chdkVersion As Integer) As Single()
            Dim converted = ConvertedLinearFor(path, chdkVersion)
            If camMul Is Nothing OrElse converted Is Nothing OrElse Not converted.HasBakedBalance Then Return camMul
            Dim result = CType(camMul.Clone(), Single())
            For c = 0 To Math.Min(2, result.Length - 1)
                result(c) = CSng(result(c) * converted.Gains(c))
            Next
            If result.Length > 3 Then result(3) = CSng(result(3) * converted.Gains(1))
            Return result
        End Function

        ''' <summary>Der eingerechnete Abgleich fuer die Helligkeit bei eigenem Weissabgleich
        ''' (<see cref="CameraIlluminantMatrixTable.BakedBalanceGain"/>). Nur aus einer ARW, wie bei der ARW
        ''' selbst (<see cref="SonyBakedWhiteBalanceGains"/>): Canons und Nikons verkleinerte RAW bekommen
        ''' ihn auch als Original nicht.</summary>
        Private Shared Function ConvertedBakedGains(path As String, chdkVersion As Integer) As Double()
            Dim converted = ConvertedLinearFor(path, chdkVersion)
            If converted Is Nothing OrElse converted.SourceExtension <> ".arw" OrElse Not converted.HasBakedBalance Then Return Nothing
            Return converted.Gains
        End Function

    End Class

End Namespace
