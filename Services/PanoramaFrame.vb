Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Numerics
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

    ''' <summary>Die Mittel quadratischer Bloecke einer Aufnahme in linearem Licht, wie die Datei sie liefert:
    ''' ohne Weissabgleich, Vignette oder Helligkeitsangleich. Ein angeschnittener Block am rechten und
    ''' unteren Rand faellt weg.</summary>
    Friend NotInheritable Class PanoramaThumbnail
        ''' <summary>Ab diesem Wert gilt ein Kanal als am Anschlag.</summary>
        Public Const ClippedLevel As Single = 0.95F

        ''' <summary>Seite eines Blocks in vollen Punkten.</summary>
        Public Property Block As Integer
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Drei Werte je Block.</summary>
        Public Property Pixels As Single()
        ''' <summary>1, wenn ein Punkt des Blocks am Anschlag ist.</summary>
        Public Property Clipped As Byte()
        ''' <summary>Kehrwert des Aufnahmeweiss je Kanal; bei fertigen Bildern 1.</summary>
        Public Property WhiteBalance As Double()
        ''' <summary>Kommt die Aufnahme aus einer RAW (Kamera-RGB)?</summary>
        Public Property IsCameraRgb As Boolean

        Public Shared Function FromImage(image As LinearDngImage, block As Integer, parallel As ParallelOptions) As PanoramaThumbnail
            If parallel Is Nothing Then parallel = New ParallelOptions()
            block = Math.Max(1, Math.Min(block, Math.Min(image.Width, image.Height)))
            Dim w = image.Width \ block, h = image.Height \ block, stride = image.Width
            Dim values(w * h * 3 - 1) As Single
            Dim clipped(w * h - 1) As Byte
            Dim source = image.Pixels
            System.Threading.Tasks.Parallel.For(0, h, parallel,
                Sub(y)
                    For x = 0 To w - 1
                        Dim r = 0.0, g = 0.0, b = 0.0
                        Dim highest = 0.0F
                        For dy = 0 To block - 1
                            Dim o = ((y * block + dy) * stride + x * block) * 3
                            For dx = 0 To block - 1
                                Dim vr = source(o), vg = source(o + 1), vb = source(o + 2)
                                r += vr : g += vg : b += vb
                                highest = Math.Max(highest, Math.Max(vr, Math.Max(vg, vb)))
                                o += 3
                            Next
                        Next
                        Dim t = y * w + x, n = CDbl(block) * block
                        values(t * 3) = CSng(r / n) : values(t * 3 + 1) = CSng(g / n) : values(t * 3 + 2) = CSng(b / n)
                        If highest >= ClippedLevel Then clipped(t) = 1
                    Next
                End Sub)
            Dim balance = {1.0, 1.0, 1.0}
            If image.AsShotNeutral IsNot Nothing Then balance = image.AsShotNeutral.Select(Function(v) If(v > 0, 1.0 / v, 1.0)).ToArray()
            Return New PanoramaThumbnail With {.Block = block, .Width = w, .Height = h, .Pixels = values, .Clipped = clipped,
                                               .WhiteBalance = balance, .IsCameraRgb = image.AsShotNeutral IsNot Nothing}
        End Function
    End Class

    ''' <summary>
    ''' Eine Aufnahme, wie die Bestimmung der Lage sie behaelt: die Masse des vollen Bildes und eine
    ''' kleine Fassung der logarithmischen Helligkeit fuer die Merkmale (hoechstens
    ''' <see cref="FeatureAlignment.TargetPixels"/> Punkte), dazu eine noch kleinere in Farbe fuer Helligkeit
    ''' und Naht (<see cref="PanoramaThumbnail"/>). Die Bildpunkte selbst bleiben nicht im
    ''' Speicher: eine Reihe aus vielen Aufnahmen passte sonst nicht hinein.
    ''' </summary>
    Public NotInheritable Class PanoramaFrame
        Public Property Path As String = ""
        ''' <summary>Masse der vollen Aufnahme, aufrecht.</summary>
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Volle Punkte je Punkt der kleinen Fassung (<see cref="ReductionFor"/>).</summary>
        Public Property Factor As Integer = 1
        ''' <summary>Die kleine Fassung mit einer einzigen Stufe.</summary>
        Friend Property Working As AlignmentImage
        Friend Property Thumbnail As PanoramaThumbnail

        ''' <summary>Rechnet die kleine Fassung einer Aufnahme. Danach wird <paramref name="image"/> nicht
        ''' mehr gebraucht. Nothing bei unbrauchbaren Massen.</summary>
        Public Shared Function FromImage(image As LinearDngImage, Optional parallel As ParallelOptions = Nothing) As PanoramaFrame
            If image Is Nothing OrElse image.Pixels Is Nothing OrElse image.Width < 2 OrElse image.Height < 2 OrElse
               image.Pixels.LongLength <> CLng(image.Width) * image.Height * 3 Then Return Nothing
            Dim factor = ReductionFor(image.Width, image.Height)
            Dim small As New AlignmentImage()
            If (factor And (factor - 1)) = 0 Then
                Dim full = ImageAlignmentService.BuildImage(image.Pixels, image.Width, image.Height, parallel:=parallel)
                Dim level = Math.Min(BitOperations.Log2(CUInt(factor)), full.Levels.Count - 1)
                factor = 1 << level
                ' Nur diese eine Stufe weitergeben, damit die feineren frei werden.
                small.Levels.Add(full.Levels(level))
            Else
                ' Die Pyramide kennt nur Halbierungen: ab rund 36 MP bliebe von ihr weniger als die Haelfte der
                ' Punkte, und in verrauschten Aufnahmen faende die Suche Paare nicht mehr, die die Vorschau hat.
                Dim reduced = MergePreviewFrames.Downscale(image, factor)
                small.Levels.Add(ImageAlignmentService.BuildImage(reduced.Pixels, reduced.Width, reduced.Height, parallel:=parallel).Levels(0))
            End If
            Return New PanoramaFrame With {.Path = If(image.MetadataSourcePath, ""), .Width = image.Width, .Height = image.Height,
                                           .Factor = factor, .Working = small,
                                           .Thumbnail = PanoramaThumbnail.FromImage(image, 2 * factor, parallel)}
        End Function

        ''' <summary>Dieselbe kleine Fassung mit den Massen einer Kopie, deren Punkte <paramref name="reduction"/> volle
        ''' breit sind, zum Mischen aus dieser Kopie. Ein Block der Farbfassung ist ein ganzes Vielfaches davon
        ''' (zweimal <see cref="Factor"/>), und beide lassen denselben Rest am Rand weg.</summary>
        Friend Function ForSmallCopy(reduction As Integer) As PanoramaFrame
            Dim colors = Thumbnail
            Return New PanoramaFrame With {
                .Path = Path, .Width = Width \ reduction, .Height = Height \ reduction, .Factor = Math.Max(1, Factor \ reduction), .Working = Working,
                .Thumbnail = New PanoramaThumbnail With {.Block = Math.Max(1, colors.Block \ reduction), .Width = colors.Width, .Height = colors.Height,
                                                         .Pixels = colors.Pixels, .Clipped = colors.Clipped, .WhiteBalance = colors.WhiteBalance,
                                                         .IsCameraRgb = colors.IsCameraRgb}}
        End Function

        ''' <summary>Der kleinste ganze Faktor, mit dem eine Aufnahme dieser Masse hoechstens
        ''' <see cref="FeatureAlignment.TargetPixels"/> Punkte hat. Vorschau und voller Lauf nehmen beide ihn,
        ''' sonst faenden sie verschiedene Paare.</summary>
        Friend Shared Function ReductionFor(width As Integer, height As Integer) As Integer
            Return Math.Max(1, CInt(Math.Ceiling(Math.Sqrt(width / CDbl(FeatureAlignment.TargetPixels) * height))))
        End Function

        ''' <summary>Laedt die Bildpunkte einer Datei, aufrecht: eine RAW als lineares Kamera-RGB, sonst das
        ''' Bild in den Werten seiner Datei. Derselbe Weg wie bei HDR und Fokusstapel. Nothing, wenn sie
        ''' sich nicht lesen laesst; fehlt nur der Speicher, eine OutOfMemoryException.</summary>
        Public Shared Function LoadImage(path As String) As LinearDngImage
            If RawPreviewService.IsCameraRaw(path) Then Return RawDecodeService.DecodeCameraRgb(path, throwWithoutMemory:=True)
            Return FocusStackImageInput.LoadValues(path, throwWithoutMemory:=True)
        End Function
    End Class

End Namespace
