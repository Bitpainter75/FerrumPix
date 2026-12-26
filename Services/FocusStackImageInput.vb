Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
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
        ''' TIFF mit 16 Bit als Rgba16161616, sonst Bgra8888; JPEG und PNG als RgbaF16 oder, wenn nur die
        ''' Stufe zaehlt (<see cref="HasPlainLevels"/>), als Rgba8888. Nothing,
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
                Dim colorType = If(HasPlainLevels(path, codec), SKColorType.Rgba8888, SKColorType.RgbaF16)
                Dim decoded As New SKBitmap(New SKImageInfo(codec.Info.Width, codec.Info.Height, colorType, SKAlphaType.Unpremul, Nothing))
                Dim info As New SKImageInfo(codec.Info.Width, codec.Info.Height, colorType, SKAlphaType.Unpremul, codec.Info.ColorSpace)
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
                    Dim values = ReadValues(bitmap, If(IsTiff(path), TiffLevels.Value, CodecLevels.Value))
                    If values Is Nothing Then Return Nothing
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

        ''' <summary>Der Eingang des Kerns fuer einen Wert der Datei.</summary>
        Private Shared Function ToKernel(value As Single) As Single
            Return CSng(Math.Pow(Math.Max(0.0F, Math.Min(1.0F, value)), EncodingGamma))
        End Function

        ' Je moeglichem Wert eines Kanals der Eingang des Kerns. Es gibt hoechstens 65536 Werte, aber zig
        ' Millionen Punkte; die Tafel liefert dieselben Bits wie die Potenz je Punkt.
        Private Shared ReadOnly HalfTable As New Lazy(Of Single())(
            Function() Enumerable.Range(0, 65536).Select(Function(i) ToKernel(CSng(BitConverter.UInt16BitsToHalf(CUShort(i))))).ToArray())
        Private Shared ReadOnly DeepTable As New Lazy(Of Single())(
            Function() Enumerable.Range(0, 65536).Select(Function(i) ToKernel(i / 65535.0F)).ToArray())
        Private Shared ReadOnly TiffLevels As New Lazy(Of Single())(
            Function() Enumerable.Range(0, 256).Select(Function(i) ToKernel(i / 255.0F)).ToArray())

        ''' <summary>Dasselbe fuer JPEG und PNG mit 8 Bit, Nothing, wenn sie sich nicht bestimmen laesst. NICHT
        ''' i / 255: Skia rechnet auf dem Weg nach RgbaF16 durch die Tonkurve und zurueck, 18 der 256 Stufen
        ''' landen dabei auf dem Nachbarwert. Damit beide Wege dieselben Werte geben, stammt die Tafel aus Skia
        ''' selbst: ein Verlauf ueber alle Stufen, gelesen als RgbaF16.</summary>
        Private Shared ReadOnly CodecLevels As New Lazy(Of Single())(AddressOf BuildCodecLevels)

        Private Shared Function BuildCodecLevels() As Single()
            Try
                Using ramp As New SKBitmap(New SKImageInfo(256, 1, SKColorType.Rgba8888, SKAlphaType.Opaque, Nothing))
                    Dim bytes(1023) As Byte
                    For i = 0 To 255
                        bytes(i * 4) = CByte(i) : bytes(i * 4 + 1) = CByte(i) : bytes(i * 4 + 2) = CByte(i) : bytes(i * 4 + 3) = 255
                    Next
                    Marshal.Copy(bytes, 0, ramp.GetPixels(), bytes.Length)
                    Using encoded = ramp.Encode(SKEncodedImageFormat.Png, 100)
                        Using codec = SKCodec.Create(encoded)
                            If codec Is Nothing OrElse codec.Info.ColorSpace Is Nothing OrElse Not codec.Info.ColorSpace.IsSrgb Then Return Nothing
                            Dim info As New SKImageInfo(256, 1, SKColorType.RgbaF16, SKAlphaType.Unpremul, codec.Info.ColorSpace)
                            Using decoded As New SKBitmap(New SKImageInfo(256, 1, SKColorType.RgbaF16, SKAlphaType.Unpremul, Nothing))
                                If codec.GetPixels(info, decoded.GetPixels()) <> SKCodecResult.Success Then Return Nothing
                                Dim halves(1023) As Short
                                Marshal.Copy(decoded.GetPixels(), halves, 0, halves.Length)
                                Return Enumerable.Range(0, 256).Select(Function(i) HalfTable.Value(CInt(halves(i * 4)) And &HFFFF)).ToArray()
                            End Using
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStackImage.Levels", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Haengt jeder Wert, den Skia als RgbaF16 lieferte, nur an seiner Stufe 0 bis 255, und zwar
        ''' ueber <see cref="CodecLevels"/>? Dann genuegt das Entpacken mit 8 Bit. Bewusst eng: ein JPEG ohne
        ''' Profil oder ein PNG mit 8 Bit RGB ohne eigene Farbangabe. Mit Profil gilt je Datei eine andere Tafel,
        ''' und liegt es nur nahe an sRGB, mischt Skia die Kanaele ein wenig, dann gibt es gar keine. Deckung und
        ''' 16 Bit gehen ebenfalls den Weg ueber RgbaF16.</summary>
        Private Shared Function HasPlainLevels(path As String, codec As SKCodec) As Boolean
            Dim info = codec.Info
            If info.AlphaType <> SKAlphaType.Opaque OrElse info.ColorSpace Is Nothing OrElse Not info.ColorSpace.IsSrgb Then Return False
            If codec.EncodedFormat <> SKEncodedImageFormat.Jpeg AndAlso codec.EncodedFormat <> SKEncodedImageFormat.Png Then Return False
            If CodecLevels.Value Is Nothing Then Return False
            Using stream = File.OpenRead(path)
                Return If(codec.EncodedFormat = SKEncodedImageFormat.Jpeg, IsJpegWithoutProfile(stream), IsPlainPng(stream))
            End Using
        End Function

        ''' <summary>True nur, wenn alle Segmente bis zu den Bilddaten lesbar sind und keines ein Profil traegt.</summary>
        Private Shared Function IsJpegWithoutProfile(stream As Stream) As Boolean
            Dim head(15) As Byte
            If stream.ReadAtLeast(head.AsSpan(0, 2), 2, throwOnEndOfStream:=False) < 2 OrElse head(0) <> &HFF OrElse head(1) <> &HD8 Then Return False
            While True
                If stream.ReadAtLeast(head.AsSpan(0, 4), 4, throwOnEndOfStream:=False) < 4 OrElse head(0) <> &HFF Then Return False
                Dim marker = head(1)
                If marker = &HDA Then Return True
                Dim length = (CInt(head(2)) << 8) Or CInt(head(3))
                ' Fuellbytes und Marken ohne Laenge stehen hier selten; dann lieber der Weg, der immer stimmt.
                If marker < &HC0 OrElse (marker >= &HD0 AndAlso marker <= &HD9) OrElse marker = &HFF OrElse length < 2 Then Return False
                Dim read = 0
                If marker = &HE2 Then
                    read = Math.Min(12, length - 2)
                    If stream.ReadAtLeast(head.AsSpan(0, read), read, throwOnEndOfStream:=False) < read Then Return False
                    If Text.Encoding.ASCII.GetString(head, 0, read).StartsWith("ICC_PROFILE", StringComparison.Ordinal) Then Return False
                End If
                stream.Seek(length - 2 - read, SeekOrigin.Current)
            End While
            Return False
        End Function

        ''' <summary>PNG mit 8 Bit RGB, das keine Farbangabe oder ausdruecklich sRGB traegt. Nur Gamma oder
        ''' Grundfarben (gAMA, cHRM) geben andere Werte; neben sRGB zaehlen sie nicht.</summary>
        Private Shared Function IsPlainPng(stream As Stream) As Boolean
            Dim head(25) As Byte
            If stream.ReadAtLeast(head.AsSpan(), 26, throwOnEndOfStream:=False) < 26 Then Return False
            ' Signatur (8), Laenge und Name von IHDR (8), Breite und Hoehe (8), Bittiefe, Farbart.
            If head(24) <> 8 OrElse head(25) <> 2 Then Return False
            stream.Seek(8 + 8 + 13 + 4, SeekOrigin.Begin)
            Dim isSrgb = False, hasGammaOrPrimaries = False
            While True
                If stream.ReadAtLeast(head.AsSpan(0, 8), 8, throwOnEndOfStream:=False) < 8 OrElse head(0) >= 128 Then Return False
                Dim length = (CLng(head(0)) << 24) Or (CLng(head(1)) << 16) Or (CLng(head(2)) << 8) Or CLng(head(3))
                Select Case Text.Encoding.ASCII.GetString(head, 4, 4)
                    Case "IDAT" : Return isSrgb OrElse Not hasGammaOrPrimaries
                    Case "iCCP", "cICP", "tRNS", "IEND" : Return False
                    Case "sRGB" : isSrgb = True
                    Case "gAMA", "cHRM" : hasGammaOrPrimaries = True
                End Select
                stream.Seek(length + 4, SeekOrigin.Current)
            End While
            Return False
        End Function

        ''' <summary>Der Eingang des Kerns aus einem Bitmap, RGB ohne Alpha.</summary>
        ''' <param name="levels">Die Tafel fuer ein Bitmap mit 8 Bit.</param>
        Private Shared Function ReadValues(bitmap As SKBitmap, levels As Single()) As Single()
            Dim w = bitmap.Width, h = bitmap.Height
            Dim stride = bitmap.RowBytes
            Dim basePtr = bitmap.GetPixels()
            Dim colorType = bitmap.ColorType
            Select Case colorType
                Case SKColorType.Rgba16161616, SKColorType.RgbaF16
                    Dim result(w * h * 3 - 1) As Single
                    Dim table = If(colorType = SKColorType.RgbaF16, HalfTable.Value, DeepTable.Value)
                    Parallel.For(0, h, Function() New Short(w * 4 - 1) {},
                        Function(y, state, row)
                            Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                            Dim o = y * w * 3
                            For i = 0 To w * 4 - 4 Step 4
                                result(o) = table(CInt(row(i)) And &HFFFF)
                                result(o + 1) = table(CInt(row(i + 1)) And &HFFFF)
                                result(o + 2) = table(CInt(row(i + 2)) And &HFFFF)
                                o += 3
                            Next
                            Return row
                        End Function,
                        Sub(row)
                        End Sub)
                    Return result
                Case SKColorType.Bgra8888, SKColorType.Rgba8888
                    If levels Is Nothing Then Return Nothing
                    Dim result(w * h * 3 - 1) As Single
                    Dim red = If(colorType = SKColorType.Bgra8888, 2, 0)
                    Parallel.For(0, h, Function() New Byte(w * 4 - 1) {},
                        Function(y, state, row)
                            Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                            Dim o = y * w * 3
                            For i = 0 To w * 4 - 4 Step 4
                                result(o) = levels(row(i + red))
                                result(o + 1) = levels(row(i + 1))
                                result(o + 2) = levels(row(i + 2 - red))
                                o += 3
                            Next
                            Return row
                        End Function,
                        Sub(row)
                        End Sub)
                    Return result
                Case Else
                    Return Nothing
            End Select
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
        ''' <param name="written">Gerufen, wenn die Datei steht, mit den Werten und dem Profil darin; das Bild
        ''' gilt nur waehrend des Aufrufs.</param>
        Public Shared Function WriteResult(target As String, image As LinearDngImage, referencePath As String,
                                           Optional cancellation As CancellationToken = Nothing,
                                           Optional written As Action(Of SKBitmap, Byte()) = Nothing) As Boolean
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
                If Not TiffWriterService.WriteWithProfile(target, bitmap, metadata, "", icc, cancellation:=cancellation) Then Return False
                written?.Invoke(bitmap, icc)
                Return True
            End Using
        End Function

    End Class

End Namespace
