Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Fokusstapel aus fertigen Bildern: TIFF mit 8 oder 16 Bit (Ganzzahl), JPEG und PNG. Alle
    ''' Aufnahmen eines Stapels sind entweder RAW oder solche Bilder (<see cref="HdrMergeService.CheckSources"/>
    ''' mit allowImages).
    '''
    ''' GERECHNET WIRD IM FARBRAUM DER QUELLEN, ohne Umrechnung nach sRGB: die Werte der Datei (0 bis 1)
    ''' gehen mit der Potenz <see cref="EncodingGamma"/> in den Kern, der seinerseits mit der Wurzel
    ''' derselben Potenz mischt (FocusStackService, Wurzelbereich). Ausrichten und Mischen geschehen also
    ''' auf den Werten der Datei, im darstellungsbezogenen Arbeitsraum dieser Bilder; das Ergebnis geht
    ''' mit der Umkehrung zurueck und wird als TIFF mit 16 Bit geschrieben, mit dem eingebetteten Profil
    ''' der Bezugsaufnahme, ohne eines mit sRGB. Die Ausrichtung der Datei (EXIF bzw. TIFF) ist beim
    ''' Lesen angewandt, das Ergebnis steht aufrecht.</summary>
    Public NotInheritable Class FocusStackImageInput

        Private Sub New()
        End Sub

        ''' <summary>Die Potenz zwischen den Werten der Datei und dem Eingang des Kerns. Dieselbe Zahl wie
        ''' die Wurzel, mit der der Kern mischt, damit die Mischung genau auf den Werten der Datei liegt.</summary>
        Public Const EncodingGamma As Double = 2.2

        ''' <summary>Die Endung des Ergebnisses.</summary>
        Public Const ResultExtension As String = ".tif"

        ''' <summary>Ist die Datei ein Bild, das der Fokusstapel als fertiges Bild nimmt?</summary>
        Public Shared Function IsStackImage(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) OrElse Not File.Exists(path) Then Return False
            Select Case IO.Path.GetExtension(path).ToLowerInvariant()
                Case ".jpg", ".jpeg", ".png"
                    Return True
                Case ".tif", ".tiff"
                    ' Gleitkomma traegt lineares Licht und ist kein Bild dieser Art.
                    Return Not RawPreviewService.IsCameraRaw(path) AndAlso Not TiffPreviewService.IsFloatTiff(path)
            End Select
            Return False
        End Function

        Private Shared Function IsTiff(path As String) As Boolean
            Dim ext = IO.Path.GetExtension(path).ToLowerInvariant()
            Return ext = ".tif" OrElse ext = ".tiff"
        End Function

        ''' <summary>Breite und Hoehe nach der Ausrichtung der Datei, (0, 0) wenn unlesbar. Mit
        ''' <paramref name="throwWithoutMemory"/> wird fehlender Speicher zur OutOfMemoryException: ein TIFF
        ''' wird dafuer ganz gelesen.</summary>
        Public Shared Function ReadSize(path As String, Optional throwWithoutMemory As Boolean = False) As (Width As Integer, Height As Integer)
            Try
                If IsTiff(path) Then
                    ' Der Leser legt die Ausrichtung an; die Groesse kommt deshalb aus dem gelesenen Bild,
                    ' nicht aus dem Kopf (sonst stuenden gedrehte Aufnahmen quer).
                    Using bitmap = DecodeValues(path, throwWithoutMemory)
                        Return If(bitmap Is Nothing, (0, 0), (bitmap.Width, bitmap.Height))
                    End Using
                End If
                Using codec = SKCodec.Create(path)
                    If codec Is Nothing Then Return (0, 0)
                    Dim w = codec.Info.Width, h = codec.Info.Height
                    Dim origin = codec.EncodedOrigin
                    Dim swapped = origin = SKEncodedOrigin.LeftTop OrElse origin = SKEncodedOrigin.RightTop OrElse
                                  origin = SKEncodedOrigin.RightBottom OrElse origin = SKEncodedOrigin.LeftBottom
                    Return If(swapped, (h, w), (w, h))
                End Using
            Catch ex As OutOfMemoryException When throwWithoutMemory
                Throw
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStackImage.ReadSize", ex)
                Return (0, 0)
            End Try
        End Function

        ''' <summary>Die Bildpunkte in den Werten der Datei (keine Umrechnung des Profils), aufrecht.
        ''' TIFF mit 16 Bit als Rgba16161616, sonst Bgra8888 bzw. bei JPEG und PNG RgbaF16. Nothing,
        ''' wenn unlesbar; fehlt beim TIFF nur der Speicher, mit <paramref name="throwWithoutMemory"/> eine
        ''' OutOfMemoryException.</summary>
        Private Shared Function DecodeValues(path As String, throwWithoutMemory As Boolean) As SKBitmap
            If IsTiff(path) Then
                If TiffPreviewService.IsDeepTiff(path) Then Return TiffPreviewService.TryDecodeDeepValues(path, keepProfile:=True, throwWithoutMemory:=throwWithoutMemory)
                Return TiffPreviewService.TryDecodeValues(path, keepProfile:=True, throwWithoutMemory:=throwWithoutMemory)
            End If
            Using codec = SKCodec.Create(path)
                If codec Is Nothing Then Return Nothing
                ' Der Farbraum der Datei als Ziel: Skia rechnet nichts um, die Werte bleiben die der Datei.
                ' Ohne Farbraum am Ziel gab Skia bei einem Profil mit Kurventabelle (das verbreitete
                ' sRGB IEC61966-2.1) lauter Nullen und meldete trotzdem Erfolg. Das Bitmap selbst bleibt
                ' ohne Farbraum, damit auch das Drehen nichts umrechnet.
                Dim decoded As New SKBitmap(New SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.RgbaF16, SKAlphaType.Unpremul, Nothing))
                Dim info As New SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.RgbaF16, SKAlphaType.Unpremul, codec.Info.ColorSpace)
                Dim result = codec.GetPixels(info, decoded.GetPixels())
                If result <> SKCodecResult.Success AndAlso result <> SKCodecResult.IncompleteInput Then
                    decoded.Dispose()
                    Return Nothing
                End If
                Dim oriented = ImageOrientationService.ApplyOrientation(decoded, codec.EncodedOrigin)
                If Not Object.ReferenceEquals(oriented, decoded) Then decoded.Dispose()
                Return oriented
            End Using
        End Function

        ''' <summary>Laedt eine Aufnahme fuer den Kern: RGB je Punkt, Wert der Datei hoch
        ''' <see cref="EncodingGamma"/>. Nothing, wenn unlesbar.</summary>
        Public Shared Function Load(path As String) As LinearDngImage
            Return LoadValues(path, throwWithoutMemory:=False)
        End Function

        ''' <summary>Wie <see cref="Load"/>; mit <paramref name="throwWithoutMemory"/> wird fehlender
        ''' Speicher zur OutOfMemoryException, statt wie eine unlesbare Datei Nothing zu ergeben.</summary>
        Friend Shared Function LoadValues(path As String, throwWithoutMemory As Boolean) As LinearDngImage
            Try
                Using bitmap = DecodeValues(path, throwWithoutMemory)
                    If bitmap Is Nothing Then Return Nothing
                    Dim values = ReadValues(bitmap)
                    If values Is Nothing Then Return Nothing
                    Dim lookup = Function(v As Single) CSng(Math.Pow(Math.Max(0.0F, Math.Min(1.0F, v)), EncodingGamma))
                    System.Threading.Tasks.Parallel.For(0, bitmap.Height,
                        Sub(y)
                            Dim start = y * bitmap.Width * 3
                            For i = start To start + bitmap.Width * 3 - 1
                                values(i) = lookup(values(i))
                            Next
                        End Sub)
                    Return New LinearDngImage With {.Width = bitmap.Width, .Height = bitmap.Height, .Pixels = values,
                                                    .MetadataSourcePath = path}
                End Using
            Catch ex As OutOfMemoryException When throwWithoutMemory
                Throw
            Catch ex As Exception When throwWithoutMemory AndAlso PanoramaMemory.IsShortageOrNoBitmap(ex)
                Throw New OutOfMemoryException(ex.Message, ex)
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStackImage.Load", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Werte eines Bitmaps als RGB 0 bis 1 (ohne Alpha).</summary>
        Private Shared Function ReadValues(bitmap As SKBitmap) As Single()
            Dim w = bitmap.Width, h = bitmap.Height
            Dim result(w * h * 3 - 1) As Single
            Dim stride = bitmap.RowBytes
            Dim basePtr = bitmap.GetPixels()
            Select Case bitmap.ColorType
                Case SKColorType.Rgba16161616
                    Dim row(w * 4 - 1) As Short
                    For y = 0 To h - 1
                        Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                        For x = 0 To w - 1
                            For c = 0 To 2
                                result((y * w + x) * 3 + c) = (CInt(row(x * 4 + c)) And &HFFFF) / 65535.0F
                            Next
                        Next
                    Next
                Case SKColorType.RgbaF16
                    Dim row(w * 4 - 1) As Short
                    For y = 0 To h - 1
                        Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                        For x = 0 To w - 1
                            For c = 0 To 2
                                result((y * w + x) * 3 + c) = CSng(BitConverter.Int16BitsToHalf(row(x * 4 + c)))
                            Next
                        Next
                    Next
                Case SKColorType.Bgra8888, SKColorType.Rgba8888
                    Dim bgr = bitmap.ColorType = SKColorType.Bgra8888
                    Dim row(w * 4 - 1) As Byte
                    For y = 0 To h - 1
                        Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                        For x = 0 To w - 1
                            Dim o = (y * w + x) * 3
                            result(o) = row(x * 4 + If(bgr, 2, 0)) / 255.0F
                            result(o + 1) = row(x * 4 + 1) / 255.0F
                            result(o + 2) = row(x * 4 + If(bgr, 0, 2)) / 255.0F
                        Next
                    Next
                Case Else
                    Return Nothing
            End Select
            Return result
        End Function

        ''' <summary>Das eingebettete Farbprofil der Datei als Bytes, Nothing ohne.</summary>
        Public Shared Function ReadIcc(path As String) As Byte()
            Try
                If IsTiff(path) Then Return TiffPreviewService.ReadIccBytes(path)
                Select Case IO.Path.GetExtension(path).ToLowerInvariant()
                    Case ".jpg", ".jpeg"
                        Return JpegIcc(File.ReadAllBytes(path))
                    Case ".png"
                        Return PngIcc(File.ReadAllBytes(path))
                End Select
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStackImage.ReadIcc", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Die Teile eines JPEG-Profils (APP2 "ICC_PROFILE"), nach ihrer Nummer zusammengesetzt.</summary>
        Private Shared Function JpegIcc(bytes As Byte()) As Byte()
            Dim segments = ImageProcessor.ReadJpegIccSegments(bytes)
            If segments.Count = 0 Then Return Nothing
            ' Kopf je Teil: FF E2, Laenge (2), "ICC_PROFILE" mit Null (12), Nummer, Anzahl.
            Const HeaderLength As Integer = 18
            Dim ordered As New List(Of Byte())(segments)
            ordered.Sort(Function(a, b) a(HeaderLength - 2).CompareTo(b(HeaderLength - 2)))
            Using buffer As New MemoryStream()
                For Each segment In ordered
                    If segment.Length > HeaderLength Then buffer.Write(segment, HeaderLength, segment.Length - HeaderLength)
                Next
                Return If(buffer.Length = 0, Nothing, buffer.ToArray())
            End Using
        End Function

        ''' <summary>Das Profil aus dem PNG-Block iCCP (Name, Null, Kompression 0, zlib), Nothing ohne.</summary>
        Private Shared Function PngIcc(bytes As Byte()) As Byte()
            If bytes Is Nothing OrElse bytes.Length < 16 Then Return Nothing
            Dim offset = 8
            While offset + 12 <= bytes.Length
                Dim length = (CInt(bytes(offset)) << 24) Or (CInt(bytes(offset + 1)) << 16) Or (CInt(bytes(offset + 2)) << 8) Or CInt(bytes(offset + 3))
                If length < 0 OrElse offset + 12 + length > bytes.Length Then Return Nothing
                Dim type = Text.Encoding.ASCII.GetString(bytes, offset + 4, 4)
                If type = "iCCP" Then
                    Dim data = offset + 8
                    Dim nameEnd = Array.IndexOf(bytes, CByte(0), data, Math.Min(80, length))
                    If nameEnd < 0 OrElse nameEnd + 2 > data + length Then Return Nothing
                    Using compressed As New MemoryStream(bytes, nameEnd + 2, data + length - (nameEnd + 2))
                        Using inflater As New ZLibStream(compressed, CompressionMode.Decompress)
                            Using output As New MemoryStream()
                                inflater.CopyTo(output)
                                Return If(output.Length = 0, Nothing, output.ToArray())
                            End Using
                        End Using
                    End Using
                End If
                If type = "IDAT" OrElse type = "IEND" Then Return Nothing
                offset += 12 + length
            End While
            Return Nothing
        End Function

        ''' <summary>Schreibt das Ergebnis des Kerns als TIFF mit 16 Bit: Werte zurueck in die der Datei
        ''' (Wurzel von <see cref="EncodingGamma"/>), Profil der Bezugsaufnahme oder sRGB, Aufnahmedaten
        ''' der Bezugsaufnahme. Atomar; False bei Fehler. Ein Abbruch kommt als
        ''' OperationCanceledException heraus, fehlender Speicher als Ausnahme, die
        ''' <see cref="PanoramaMemory.IsShortageOrNoBitmap"/> erkennt; beide hinterlassen keine Datei.</summary>
        Public Shared Function WriteResult(target As String, image As LinearDngImage, referencePath As String,
                                           Optional cancellation As CancellationToken = Nothing) As Boolean
            If image Is Nothing OrElse image.Pixels Is Nothing OrElse image.Width <= 0 OrElse image.Height <= 0 Then Return False
            Dim w = image.Width, h = image.Height
            Using bitmap = ImageProcessor.NewDeepBitmap(w, h, SKAlphaType.Opaque)
                ' Kein Speicher fuer die Bildpunkte: als Mangel melden, nicht als allgemeinen Fehler.
                If bitmap Is Nothing Then Throw New OutOfMemoryException()
                Dim inverse = 1.0 / EncodingGamma
                Dim src = image.Pixels
                Dim basePtr = bitmap.GetPixels()
                Dim stride = bitmap.RowBytes
                System.Threading.Tasks.Parallel.For(0, h, New ParallelOptions With {.CancellationToken = cancellation},
                    Sub(y)
                        Dim row(w * 4 - 1) As Short
                        For x = 0 To w - 1
                            For c = 0 To 2
                                Dim v = src((y * w + x) * 3 + c)
                                Dim encoded = If(v > 0.0F, Math.Pow(Math.Min(1.0, v), inverse), 0.0)
                                Dim value = CInt(Math.Round(encoded * 65535.0))
                                row(x * 4 + c) = CShort(If(value >= 32768, value - 65536, value))
                            Next
                            row(x * 4 + 3) = -1
                        Next
                        Marshal.Copy(row, 0, IntPtr.Add(basePtr, y * stride), w * 4)
                    End Sub)
                ' Ein Profil fuer Graustufen oder CMYK passt nicht zu den drei Kanaelen des Ergebnisses
                ' (Datenfarbraum im Kopf des Profils, Bytes 16 bis 19).
                Dim icc = ReadIcc(referencePath)
                If icc Is Nothing OrElse icc.Length < 128 OrElse
                   Not String.Equals(Text.Encoding.ASCII.GetString(icc, 16, 4), "RGB ", StringComparison.Ordinal) Then icc = SrgbIccProfile.Bytes()
                Dim metadata = ExifBuilderService.CollectFields(referencePath)
                Return TiffWriterService.WriteWithProfile(target, bitmap, metadata, "", icc, cancellation:=cancellation)
            End Using
        End Function

    End Class

End Namespace
