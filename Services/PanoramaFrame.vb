Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports MetadataExtractor.Formats.Exif

Namespace Services

    ''' <summary>Was die Aufnahmedaten ueber die Brennweite sagen. Jede Angabe ist 0, wenn sie fehlt.</summary>
    Public NotInheritable Class PanoramaFrameMetadata
        ''' <summary>Brennweite des Objektivs in Millimetern.</summary>
        Public Property FocalLengthMm As Double
        ''' <summary>Kleinbildangabe in Millimetern, auf die Diagonale bezogen.</summary>
        Public Property FocalLength35mm As Double
        ''' <summary>Diagonale der aufgenommenen Flaeche in Millimetern, aus der Aufloesung der Sensorebene.</summary>
        Public Property SensorDiagonalMm As Double
        ''' <summary>Formatfaktor der Kamera gegen Kleinbild aus der Sammlung der Kameras.</summary>
        Public Property CropFactor As Double

        ''' <summary>Liest die Angaben einer Datei; ohne lesbare Aufnahmedaten bleiben alle 0.</summary>
        Public Shared Function Read(path As String) As PanoramaFrameMetadata
            Dim result As New PanoramaFrameMetadata()
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path)
                Dim shots = directories.OfType(Of ExifSubIfdDirectory)().ToList()
                result.FocalLengthMm = FirstPositive(shots, ExifDirectoryBase.TagFocalLength)
                result.FocalLength35mm = FirstPositive(shots, ExifDirectoryBase.Tag35MMFilmEquivFocalLength)
                result.SensorDiagonalMm = SensorDiagonal(shots)
                If result.FocalLengthMm > 0 Then
                    Dim maker = ExifService.GetTagDescAcross(Of ExifIfd0Directory)(directories, ExifDirectoryBase.TagMake)
                    Dim model = ExifService.GetTagDescAcross(Of ExifIfd0Directory)(directories, ExifDirectoryBase.TagModel)
                    result.CropFactor = LensDataService.CameraCropFactor(maker, model)
                End If
            Catch ex As Exception
                ' Der Metadatenleser wirft bei kaputten Dateien beliebige Ausnahmen; ohne Angaben schaetzt
                ' das Panorama die Brennweite aus den Bildern.
                DiagnosticLogService.LogException("PanoramaFrameMetadata.Read", ex)
            End Try
            Return result
        End Function

        ''' <summary>Der erste endliche Wert ueber 0: Vorschaubilder einer RAW bringen eigene
        ''' Verzeichnisse ohne Aufnahmedaten mit.</summary>
        Private Shared Function FirstPositive(directories As IEnumerable(Of ExifSubIfdDirectory), tag As Integer) As Double
            For Each directory In directories
                Dim value = 0.0
                If MetadataExtractor.DirectoryExtensions.TryGetDouble(directory, tag, value) AndAlso value > 0 AndAlso Double.IsFinite(value) Then Return value
            Next
            Return 0.0
        End Function

        ''' <summary>Diagonale aus Bildmassen und Punkten je Laengeneinheit der Sensorebene (EXIF 0xA20E bis
        ''' 0xA210); 0 ohne vollstaendige Angaben oder ausserhalb von 3 bis 100 mm.</summary>
        Private Shared Function SensorDiagonal(directories As IEnumerable(Of ExifSubIfdDirectory)) As Double
            For Each directory In directories
                Dim width = 0.0, height = 0.0, resolutionX = 0.0, resolutionY = 0.0
                If Not MetadataExtractor.DirectoryExtensions.TryGetDouble(directory, ExifDirectoryBase.TagExifImageWidth, width) OrElse
                   Not MetadataExtractor.DirectoryExtensions.TryGetDouble(directory, ExifDirectoryBase.TagExifImageHeight, height) OrElse
                   Not MetadataExtractor.DirectoryExtensions.TryGetDouble(directory, ExifDirectoryBase.TagFocalPlaneXResolution, resolutionX) OrElse
                   Not MetadataExtractor.DirectoryExtensions.TryGetDouble(directory, ExifDirectoryBase.TagFocalPlaneYResolution, resolutionY) Then Continue For
                If Not (width > 0 AndAlso height > 0 AndAlso resolutionX > 0 AndAlso resolutionY > 0) Then Continue For
                Dim unit = 2
                Dim stored = 0
                If MetadataExtractor.DirectoryExtensions.TryGetInt32(directory, ExifDirectoryBase.TagFocalPlaneResolutionUnit, stored) Then unit = stored
                ' 2 Zoll (Vorgabe), 3 Zentimeter, 4 Millimeter.
                Dim unitMm = If(unit = 3, 10.0, If(unit = 4, 1.0, 25.4))
                Dim diagonal = Math.Sqrt((width / resolutionX) ^ 2 + (height / resolutionY) ^ 2) * unitMm
                If diagonal >= 3.0 AndAlso diagonal <= 100.0 Then Return diagonal
            Next
            Return 0.0
        End Function
    End Class

    ''' <summary>
    ''' Eine Aufnahme, wie die Bestimmung der Lage sie behaelt: die Masse des vollen Bildes und eine
    ''' kleine Fassung der logarithmischen Helligkeit fuer die Merkmale (hoechstens
    ''' <see cref="FeatureAlignment.TargetPixels"/> Punkte). Die Bildpunkte selbst bleiben nicht im
    ''' Speicher: eine Reihe aus vielen Aufnahmen passte sonst nicht hinein.
    ''' </summary>
    Public NotInheritable Class PanoramaFrame
        Public Property Path As String = ""
        ''' <summary>Masse der vollen Aufnahme, aufrecht.</summary>
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Volle Punkte je Punkt der kleinen Fassung (Zweierpotenz).</summary>
        Public Property Factor As Integer = 1
        ''' <summary>Die kleine Fassung mit einer einzigen Stufe.</summary>
        Friend Property Working As AlignmentImage

        ''' <summary>Rechnet die kleine Fassung einer Aufnahme. Danach wird <paramref name="image"/> nicht
        ''' mehr gebraucht. Nothing bei unbrauchbaren Massen.</summary>
        Public Shared Function FromImage(image As LinearDngImage, Optional parallel As ParallelOptions = Nothing) As PanoramaFrame
            If image Is Nothing OrElse image.Pixels Is Nothing OrElse image.Width < 2 OrElse image.Height < 2 OrElse
               image.Pixels.LongLength <> CLng(image.Width) * image.Height * 3 Then Return Nothing
            Dim full = ImageAlignmentService.BuildImage(image.Pixels, image.Width, image.Height, parallel:=parallel)
            Dim level = 0
            While level < full.Levels.Count - 1 AndAlso CLng(full.Levels(level).Width) * full.Levels(level).Height > FeatureAlignment.TargetPixels
                level += 1
            End While
            ' Nur diese eine Stufe weitergeben, damit die feineren frei werden.
            Dim small As New AlignmentImage()
            small.Levels.Add(full.Levels(level))
            Return New PanoramaFrame With {.Path = If(image.MetadataSourcePath, ""), .Width = image.Width, .Height = image.Height,
                                           .Factor = 1 << level, .Working = small}
        End Function

        ''' <summary>Laedt die Bildpunkte einer Datei, aufrecht: eine RAW als lineares Kamera-RGB, sonst das
        ''' Bild in den Werten seiner Datei. Derselbe Weg wie bei HDR und Fokusstapel. Nothing, wenn sie
        ''' sich nicht lesen laesst.</summary>
        Public Shared Function LoadImage(path As String) As LinearDngImage
            If RawPreviewService.IsCameraRaw(path) Then Return RawDecodeService.TryDecodeCameraRgb(path)
            Return FocusStackImageInput.Load(path)
        End Function
    End Class

End Namespace
