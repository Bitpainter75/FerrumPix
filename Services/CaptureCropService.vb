Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports MetadataExtractor
Imports MetadataExtractor.Formats.Exif
Imports MetadataExtractor.Formats.Exif.Makernotes

Namespace Services

    ''' <summary>Erkennt eine Aufnahme im Crop-Modus der Kamera: die RAW enthaelt nur die Mitte des
    ''' Sensors, etwa den APS-C-Ausschnitt einer Vollformatkamera. Der Formatfaktor des Modells gilt dann
    ''' nicht; mit ihm lag die Ecke des Ausschnitts fuer das Objektivprofil in der Ecke des vollen Sensors
    ''' (<see cref="LensDataService.FindCorrection"/>).
    '''
    ''' <para>Gilt nur bei eindeutigen Angaben, sonst bleibt es beim Faktor des Modells. Der Reihe nach:</para>
    '''
    ''' <para>1. Nikon: voller Sensor und Ausschnitt in Bildpunkten (Feld 0x001B). Steht das Feld da,
    ''' entscheidet es allein. Nur Ausschnitte mit dem Seitenverhaeltnis des Sensors; 1:1, 16:9 und 5:4 sind
    ''' Formatmodi und bleiben, wie sie sind.</para>
    '''
    ''' <para>2. Canon: das Feld 0x009A meldet den APS-C-Ausschnitt (13), und der belichtete Bereich aus
    ''' 0x00E0 ist genau dieser Ausschnitt. Den Faktor liefert die Diagonale aus der Aufloesung der
    ''' Sensorebene. Allein taugt die nicht: einige Spiegelreflexkameras tragen dort auch beim vollen Bild
    ''' einen Wert, der nach einem Ausschnitt von 1,2 bis 1,56 aussieht. Eine umgewandelte
    ''' Canon-DNG bleibt aussen vor: der Herstellerteil ist dort nicht lesbar, und der
    ''' Konverter rechnet die Aufloesung um, bei manchem vollen Bild auf den Wert eines Ausschnitts.</para>
    '''
    ''' <para>3. Ohne solche Felder (Sony, Pentax, umgewandelte DNG anderer Marken) die Kleinbild-Brennweite einer
    ''' Vollformatkamera, wenn sie im Rahmen ihrer Rundung das 1,5-fache der Brennweite ist. Sie sagt nur,
    ''' DASS es der APS-C-Ausschnitt ist; gerechnet wird mit dessen festem Faktor. Eine Kamera, die die
    ''' Sammlung nicht unter ihrem Namen fuehrt, bleibt aussen vor: sie koennte selbst APS-C sein.</para></summary>
    Public NotInheritable Class CaptureCropService

        Private Sub New()
        End Sub

        Private Const NikonCropAreaTag As Integer = &H1B
        Private Const CanonAspectTag As Integer = &H9A
        Private Const CanonSensorTag As Integer = &HE0
        Private Const CanonApsCrop As Integer = 13
        ''' <summary>Die Diagonale des Kleinbilds in Millimetern.</summary>
        Private Const FilmDiagonalMm As Double = 43.2666
        ''' <summary>Der APS-C-Ausschnitt einer Vollformatkamera ohne eigene Massangabe: an Sony und Pentax
        ''' liegen voller Sensor und Ausschnitt in Bildpunkten bei 1,521 bis 1,530.</summary>
        Private Const ApsCropFactor As Double = 1.523

        ' Je Datei gemerkt, mit der Aenderungszeit: gefragt wird beim Lesen jedes Rezepts und fuer Kacheln.
        Private Shared ReadOnly _byPath As New Concurrent.ConcurrentDictionary(Of String, (WriteTime As DateTime, Crop As Double))(StringComparer.Ordinal)
        ' Die Suche nach der Kamera laeuft ueber die ganze Sammlung; gemerkt je Modell.
        Private Shared ReadOnly _modelCrop As New Concurrent.ConcurrentDictionary(Of String, Double)(StringComparer.Ordinal)

        ''' <summary>Der Formatfaktor dieser Aufnahme gegen Kleinbild, oder 0, wenn sie nicht im Crop-Modus
        ''' entstand.</summary>
        Public Shared Function CropFactor(path As String) As Double
            If String.IsNullOrEmpty(path) OrElse Not RawPreviewService.IsSupportedRaw(path) Then Return 0.0
            Try
                Dim writeTime = IO.File.GetLastWriteTimeUtc(path)
                Dim known As (WriteTime As DateTime, Crop As Double) = Nothing
                If _byPath.TryGetValue(path, known) AndAlso known.WriteTime = writeTime Then Return known.Crop
                Dim crop = CropFactor(ExifService.ReadMetadataDirectories(path))
                _byPath(path) = (writeTime, crop)
                Return crop
            Catch
                ' Der Metadatenleser wirft bei kaputten Dateien beliebige Ausnahmen; ohne Angaben gilt das Modell.
                Return 0.0
            End Try
        End Function

        ''' <summary>Dasselbe aus schon gelesenen Aufnahmedaten.</summary>
        Friend Shared Function CropFactor(directories As IReadOnlyList(Of Directory)) As Double
            Dim nikon = Values(Of NikonType2MakernoteDirectory)(directories, NikonCropAreaTag)
            If nikon IsNot Nothing AndAlso nikon.Length >= 5 Then
                Dim ratio = SameShapeRatio(nikon(1), nikon(2), nikon(3), nikon(4))
                Return If(ratio > 0, ratio * ModelCropFactor(directories), 0.0)
            End If

            Dim aspect = Values(Of CanonMakernoteDirectory)(directories, CanonAspectTag)
            If aspect IsNot Nothing AndAlso aspect.Length >= 3 Then
                If aspect(0) <> CanonApsCrop OrElse Not IsFullFrame(ModelCropFactor(directories)) Then Return 0.0
                Dim sensor = Values(Of CanonMakernoteDirectory)(directories, CanonSensorTag)
                ' Linker und rechter Rand des belichteten Bereichs, beide eingeschlossen. Traegt die Datei
                ' den vollen Sensor und nur einen Vermerk fuer den Ausschnitt, ist er breiter.
                If sensor Is Nothing OrElse sensor.Length < 8 OrElse
                   Math.Abs(sensor(7) - sensor(5) + 1 - aspect(1)) > aspect(1) * 0.02 Then Return 0.0
                Return CanonCropFactor(PanoramaFrameMetadata.SensorDiagonal(directories.OfType(Of ExifSubIfdDirectory)()))
            End If

            Dim shots = directories.OfType(Of ExifSubIfdDirectory)().ToList()
            Dim focal = PanoramaFrameMetadata.FirstPositive(shots, ExifDirectoryBase.TagFocalLength)
            Dim equivalent = PanoramaFrameMetadata.FirstPositive(shots, ExifDirectoryBase.Tag35MMFilmEquivFocalLength)
            If Not MeansApsCrop(focal, equivalent) Then Return 0.0
            ' Ein Digitalzoom hebt die Kleinbild-Brennweite ebenso, die RAW zeigt dabei den ganzen Sensor.
            If PanoramaFrameMetadata.FirstPositive(shots, ExifDirectoryBase.TagDigitalZoomRatio) > 1.05 Then Return 0.0
            Return If(IsFullFrame(ModelCropFactor(directories, exactOnly:=True)), ApsCropFactor, 0.0)
        End Function

        ''' <summary>Ist die Kleinbild-Brennweite das 1,5-fache der Brennweite? Sie ist auf ganze
        ''' Millimeter gerundet, bei kurzen Brennweiten also nur grob: 17 mm stehen fuer 11,6 mm.</summary>
        Friend Shared Function MeansApsCrop(focal As Double, equivalent As Double) As Boolean
            If focal <= 0 OrElse equivalent <= 0 Then Return False
            Dim low = (equivalent - 0.5) / focal, high = (equivalent + 0.5) / focal
            Return low >= 1.35 AndAlso high <= 1.7 AndAlso low <= 1.55 AndAlso high >= 1.47
        End Function

        ''' <summary>Voller Sensor durch Ausschnitt, ueber die Diagonalen; 0 bei vollem Bild oder anderem
        ''' Seitenverhaeltnis.</summary>
        Friend Shared Function SameShapeRatio(fullWidth As Integer, fullHeight As Integer, width As Integer, height As Integer) As Double
            If width < 2 OrElse height < 2 OrElse fullWidth < 2 OrElse fullHeight < 2 Then Return 0.0
            If Math.Abs(CDbl(width) / height / (CDbl(fullWidth) / fullHeight) - 1.0) > 0.03 Then Return 0.0
            Dim ratio = Math.Sqrt(CDbl(fullWidth) * fullWidth + CDbl(fullHeight) * fullHeight) / Math.Sqrt(CDbl(width) * width + CDbl(height) * height)
            Return If(ratio >= 1.1 AndAlso ratio <= 2.2, ratio, 0.0)
        End Function

        ''' <summary>Der Formatfaktor aus der Diagonale, wenn er zum APS-C-Ausschnitt von Canon passt (1,61),
        ''' sonst 0.</summary>
        Private Shared Function CanonCropFactor(diagonalMm As Double) As Double
            Dim crop = If(diagonalMm > 0, FilmDiagonalMm / diagonalMm, 0.0)
            Return If(crop >= 1.58 AndAlso crop <= 1.65, crop, 0.0)
        End Function

        Private Shared Function IsFullFrame(modelCrop As Double) As Boolean
            Return modelCrop >= 0.95 AndAlso modelCrop <= 1.05
        End Function

        Private Shared Function ModelCropFactor(directories As IReadOnlyList(Of Directory), Optional exactOnly As Boolean = False) As Double
            Dim maker = ExifService.GetTagDescAcross(Of ExifIfd0Directory)(directories, ExifDirectoryBase.TagMake)
            Dim model = ExifService.GetTagDescAcross(Of ExifIfd0Directory)(directories, ExifDirectoryBase.TagModel)
            Return _modelCrop.GetOrAdd(If(maker, "") & "|" & If(model, "") & If(exactOnly, "|=", ""),
                                       Function(key) LensDataService.CameraCropFactor(maker, model, exactOnly))
        End Function

        ''' <summary>Die Zahlen eines Feldes im Herstellerteil, oder Nothing.</summary>
        Private Shared Function Values(Of T As Directory)(directories As IReadOnlyList(Of Directory), tag As Integer) As Integer()
            For Each directory In directories.OfType(Of T)()
                Dim found = Numbers(directory.GetObject(tag))
                If found IsNot Nothing Then Return found
            Next
            Return Nothing
        End Function

        Private Shared Function Numbers(value As Object) As Integer()
            Select Case True
                Case TypeOf value Is UShort() : Return DirectCast(value, UShort()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is Short() : Return DirectCast(value, Short()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is UInteger() : Return DirectCast(value, UInteger()).Select(Function(v) CInt(Math.Min(v, CUInt(Integer.MaxValue)))).ToArray()
                Case TypeOf value Is Integer() : Return DirectCast(value, Integer())
                Case Else : Return Nothing
            End Select
        End Function
    End Class
End Namespace
