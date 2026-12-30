Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Liest AVIF ueber libavif mit dav1d als AV1-Decoder. Beide stehen unter der BSD-Lizenz, AV1
    ''' ist durch die gebuehrenfreie Patentlizenz der Alliance for Open Media abgedeckt; deshalb
    ''' liefert FerrumPix libavif mit, waehrend libheif (HEVC) keinem Paket beiliegt
    ''' (FALLEN_UND_ENTSCHEIDUNGEN.md). Mitgeliefert unter FerrumBuild/FerrumPix/libavif,
    ''' im Flatpak aus der Laufzeit (libavif.so.16 mit dav1d).
    '''
    ''' DIE WEICHE liegt in HeifDecodeService: .avif fragt unter macOS zuerst ImageIO, dann diesen
    ''' Dienst, zuletzt eine libheif des Systems, falls die AV1 kann. HEIC und HEIF gehen nie
    ''' hierher. Alle Aufrufer der Anwendung fragen weiter HeifDecodeService; dieser Dienst kennt
    ''' nur die Bibliothek und das Bild.
    '''
    ''' DIE C-SCHNITTSTELLE (libavif 1.x, Soname 16). libavif reicht Strukturen heraus statt
    ''' Abfragen; gelesen wird an festen Versaetzen. Gemessen mit offsetof gegen avif.h 1.0.0 und
    ''' 1.4.2 (x64, Linux; Zeiger und size_t sind auf allen 64-Bit-Zielen acht Byte, long kommt
    ''' nicht vor): der Anfang von avifImage, avifRGBImage und avifDecoder ist in beiden gleich,
    ''' neue Felder haengt libavif nur hinten an.
    '''
    ''' Was ankommt wie bisher ueber libheif:
    ''' - Farbprofil: ein eingebettetes ICC zuerst, sonst die CICP-Angabe (Primaerfarben und
    '''   Kurve, HeifDecodeService.ColorSpaceFromCicp); gewandelt sanft an den Raendern von sRGB.
    ''' - Alpha unvormultipliziert, ein Raster (grid) setzt libavif selbst zusammen.
    ''' - 10 und 12 Bit ueber ein tiefes Bild mit 16 Bit (TryDecodeDeep), das 8-Bit-Bild ist
    '''   genau dieses, gerundet.
    ''' - Lage: libavif wendet clap, irot und imir NICHT an, sondern meldet sie nur. Angewandt
    '''   werden sie hier, in der Reihenfolge von MIAF (erst Beschnitt, dann Drehung, dann
    '''   Spiegelung).
    ''' - Exif und XMP liest die Anwendung wie bei HEIF aus dem Behaelter selbst (ExifService,
    '''   HeifExifReader); dieser Dienst braucht sie nicht.
    '''
    ''' Gelesen wird aus dem Speicher (avifDecoderSetIOMemory) statt ueber den Dateinamen: libavif
    ''' oeffnet Dateien mit fopen, und unter Windows kaeme ein Pfad mit Umlauten dort nicht an.
    ''' Strenge Pruefungen (strictFlags) sind aus, wie libheif es haelt: eine Datei, der etwa die
    ''' Box pixi fehlt, soll aufgehen statt zu fehlen.
    ''' </summary>
    Public NotInheritable Class AvifDecodeService

        Private Sub New()
        End Sub

        Private Const MaxFileBytes As Long = 1024L * 1024L * 1024L

        ' avifDecoder (libavif 1.x, 64 Bit).
        Private Const DecoderMaxThreads As Integer = 4
        Private Const DecoderStrictFlags As Integer = 40
        Private Const DecoderImage As Integer = 48
        Private Const DecoderAlphaPresent As Integer = 140

        ' avifImage.
        Private Const ImageWidth As Integer = 0
        Private Const ImageHeight As Integer = 4
        Private Const ImageDepth As Integer = 8
        Private Const ImageIccData As Integer = 88
        Private Const ImageIccSize As Integer = 96
        Private Const ImageColorPrimaries As Integer = 104
        Private Const ImageTransferCharacteristics As Integer = 106
        Private Const ImageTransformFlags As Integer = 116
        Private Const ImageClap As Integer = 128
        Private Const ImageIrot As Integer = 160
        Private Const ImageImir As Integer = 161

        ' avifRGBImage. Angelegt wird mehr Platz als die 64 Byte von 1.0 bis 1.4, falls eine
        ' spaetere Fassung hinten etwas anhaengt.
        Private Const RgbStructBytes As Integer = 256
        Private Const RgbWidth As Integer = 0
        Private Const RgbHeight As Integer = 4
        Private Const RgbDepth As Integer = 8
        Private Const RgbFormat As Integer = 12
        Private Const RgbMaxThreads As Integer = 40
        Private Const RgbPixels As Integer = 48
        Private Const RgbRowBytes As Integer = 56

        Private Const RgbFormatRgba As Integer = 1
        Private Const RgbFormatBgra As Integer = 4
        Private Const TransformClap As Integer = 1 << 1
        Private Const TransformIrot As Integer = 1 << 2
        Private Const TransformImir As Integer = 1 << 3

        Private Delegate Function DecoderCreateFn() As IntPtr
        Private Delegate Sub DecoderDestroyFn(decoder As IntPtr)
        Private Delegate Function DecoderSetIOMemoryFn(decoder As IntPtr, data As IntPtr, size As UIntPtr) As Integer
        Private Delegate Function DecoderParseFn(decoder As IntPtr) As Integer
        Private Delegate Function DecoderNextImageFn(decoder As IntPtr) As Integer
        Private Delegate Sub RgbSetDefaultsFn(rgb As IntPtr, image As IntPtr)
        Private Delegate Function RgbAllocateFn(rgb As IntPtr) As Integer
        Private Delegate Sub RgbFreeFn(rgb As IntPtr)
        Private Delegate Function YuvToRgbFn(image As IntPtr, rgb As IntPtr) As Integer
        Private Delegate Function VersionFn() As IntPtr
        Private Delegate Function CodecNameFn(choice As Integer, flags As Integer) As IntPtr

        Private NotInheritable Class AvifApi
            Public DecoderCreate As DecoderCreateFn
            Public DecoderDestroy As DecoderDestroyFn
            Public DecoderSetIOMemory As DecoderSetIOMemoryFn
            Public DecoderParse As DecoderParseFn
            Public DecoderNextImage As DecoderNextImageFn
            Public RgbSetDefaults As RgbSetDefaultsFn
            Public RgbAllocate As RgbAllocateFn
            Public RgbFree As RgbFreeFn
            Public YuvToRgb As YuvToRgbFn
            Public Version As VersionFn
            Public CodecName As CodecNameFn
        End Class

        Private Shared ReadOnly _initLock As New Object()
        ''' Die nativen Aufrufe unter einem eigenen Schloss; die Schleuse der ganzen Anwendung
        ''' (<see cref="DecodeGate"/>) liegt darueber, in derselben Reihenfolge wie bei HEIF.
        Private Shared ReadOnly _nativeLock As New Object()
        Private Shared _initialized As Boolean
        Private Shared _api As AvifApi
        Private Shared _loadedLibrary As String = ""
        Private Shared _version As String = ""
        Private Shared _hasAv1Decoder As Boolean

        Public Shared Function IsSupportedAvif(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Return String.Equals(IO.Path.GetExtension(path), ".avif", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Ist libavif geladen und kennt sie einen AV1-Decoder?</summary>
        Public Shared ReadOnly Property IsAvailable As Boolean
            Get
                EnsureLoaded()
                Return _api IsNot Nothing AndAlso _hasAv1Decoder
            End Get
        End Property

        Public Shared ReadOnly Property LoadedLibrary As String
            Get
                EnsureLoaded()
                Return _loadedLibrary
            End Get
        End Property

        ''' <summary>Fassung der geladenen Bibliothek ("1.4.2"), leer ohne.</summary>
        Public Shared ReadOnly Property Version As String
            Get
                EnsureLoaded()
                Return _version
            End Get
        End Property

        ' --- Bibliothek --------------------------------------------------------------------

        ''' <summary>Die Namen der Datei je Plattform. Die mitgelieferte und die des Systems tragen
        ''' unter Linux denselben Soname; im Flatpak liegt sie aus der Laufzeit im Suchpfad.</summary>
        Public Shared Function CandidateNames() As String()
            If OperatingSystem.IsWindows() Then Return {"avif.dll", "libavif.dll", "libavif-16.dll"}
            If OperatingSystem.IsMacOS() Then Return {"libavif.dylib", "libavif.16.dylib"}
            Return {"libavif.so.16"}
        End Function

        ''' <summary>Der blosse Name, unter macOS die beiden Homebrew-Verzeichnisse, dann neben der
        ''' Anwendung und unter runtimes/&lt;rid&gt;/native. Die Reihenfolge stellt
        ''' <see cref="BundledLibraryOrder"/> her: die mitgelieferte zuerst.</summary>
        Friend Shared Iterator Function BundledCandidates(names As String()) As IEnumerable(Of String)
            Dim baseDir = AppContext.BaseDirectory
            Dim archSuffix = If(RuntimeInformation.ProcessArchitecture = Architecture.Arm64, "arm64", "x64")
            Dim rid As String = ""
            If OperatingSystem.IsWindows() Then
                rid = $"win-{archSuffix}"
            ElseIf OperatingSystem.IsLinux() Then
                rid = $"linux-{archSuffix}"
            ElseIf OperatingSystem.IsMacOS() Then
                rid = $"osx-{archSuffix}"
            End If
            For Each name In names
                Yield name
                If OperatingSystem.IsMacOS() Then
                    Yield IO.Path.Combine("/opt/homebrew/lib", name)
                    Yield IO.Path.Combine("/usr/local/lib", name)
                End If
                Yield IO.Path.Combine(baseDir, name)
                If rid.Length > 0 Then Yield IO.Path.Combine(baseDir, "runtimes", rid, "native", name)
            Next
        End Function

        Private Shared Sub EnsureLoaded()
            SyncLock _initLock
                If _initialized Then Return
                _initialized = True
                For Each candidate In BundledLibraryOrder.Arrange(BundledCandidates(CandidateNames()))
                    Dim handle As IntPtr
                    If Not NativeLibrary.TryLoad(candidate, handle) Then Continue For
                    Dim api = Bind(handle)
                    If api Is Nothing Then
                        NativeLibrary.Free(handle)
                        Continue For
                    End If
                    _api = api
                    _loadedLibrary = IO.Path.GetFileName(candidate)
                    Try
                        _version = If(Marshal.PtrToStringAnsi(api.Version()), "")
                    Catch
                    End Try
                    ' Welcher AV1-Decoder steckt darin? avifCodecName(AUTO, CAN_DECODE) nennt ihn,
                    ' ohne einen liefert es NULL, und libavif liest dann nichts.
                    Dim codec = ""
                    Try
                        codec = If(Marshal.PtrToStringAnsi(api.CodecName(0, 1)), "")
                    Catch
                    End Try
                    _hasAv1Decoder = codec.Length > 0
                    DiagnosticLogService.LogAlways("AVIF", $"{_loadedLibrary} {_version} geladen, AV1-Decoder: {If(codec.Length > 0, codec, "keiner")}")
                    Return
                Next
                DiagnosticLogService.LogAlways("AVIF", "libavif nicht geladen - AVIF bleibt zu, ausser ein Leser des Systems kann es. Versucht: " & String.Join(", ", CandidateNames()))
            End SyncLock
        End Sub

        Private Shared Function Bind(handle As IntPtr) As AvifApi
            Try
                Return New AvifApi With {
                    .DecoderCreate = GetExport(Of DecoderCreateFn)(handle, "avifDecoderCreate"),
                    .DecoderDestroy = GetExport(Of DecoderDestroyFn)(handle, "avifDecoderDestroy"),
                    .DecoderSetIOMemory = GetExport(Of DecoderSetIOMemoryFn)(handle, "avifDecoderSetIOMemory"),
                    .DecoderParse = GetExport(Of DecoderParseFn)(handle, "avifDecoderParse"),
                    .DecoderNextImage = GetExport(Of DecoderNextImageFn)(handle, "avifDecoderNextImage"),
                    .RgbSetDefaults = GetExport(Of RgbSetDefaultsFn)(handle, "avifRGBImageSetDefaults"),
                    .RgbAllocate = GetExport(Of RgbAllocateFn)(handle, "avifRGBImageAllocatePixels"),
                    .RgbFree = GetExport(Of RgbFreeFn)(handle, "avifRGBImageFreePixels"),
                    .YuvToRgb = GetExport(Of YuvToRgbFn)(handle, "avifImageYUVToRGB"),
                    .Version = GetExport(Of VersionFn)(handle, "avifVersion"),
                    .CodecName = GetExport(Of CodecNameFn)(handle, "avifCodecName")
                }
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function GetExport(Of T)(handle As IntPtr, name As String) As T
            Return Marshal.GetDelegateForFunctionPointer(Of T)(NativeLibrary.GetExport(handle, name))
        End Function

        ' --- Decode ------------------------------------------------------------------------

        ''' <summary>Das Bild als Bgra8888, unvormultipliziert, in sRGB, gedreht wie die Datei es
        ''' sagt; Besitz beim Aufrufer. Nothing, wenn die Datei nicht lesbar ist.</summary>
        ''' <param name="toneMap">Ein Bild mit PQ- oder HLG-Kurve nach SDR wandeln (HdrStillToneMapping).</param>
        Public Shared Function TryDecode(path As String, toneMap As Boolean) As SKBitmap
            If Not IsSupportedAvif(path) OrElse Not IsAvailable Then Return Nothing
            Return DecodeGate.Run(Of SKBitmap)(
                Function()
                    SyncLock _nativeLock
                        Return DecodeCore(path, deepOnly:=False, toneMap:=toneMap)
                    End SyncLock
                End Function)
        End Function

        ''' <summary>Das tiefe Bild (Rgba16161616, deckend, in sRGB), Nothing ohne mehr als 8 Bit
        ''' oder mit Alpha. Das 8-Bit-Bild aus <see cref="TryDecode"/> ist genau dieses, gerundet.</summary>
        Friend Shared Function TryDecodeDeep(path As String, toneMap As Boolean) As SKBitmap
            If Not IsSupportedAvif(path) OrElse Not IsAvailable Then Return Nothing
            Return DecodeGate.Run(Of SKBitmap)(
                Function()
                    SyncLock _nativeLock
                        Return DecodeCore(path, deepOnly:=True, toneMap:=toneMap)
                    End SyncLock
                End Function)
        End Function

        ''' <summary>Traegt diese Datei mehr als 8 Bit ohne Alpha? Nur der Kopf (avifDecoderParse),
        ''' kein Bild; nicht durch die Schleuse, wie die Kopfabfragen bei HEIF.</summary>
        Public Shared Function IsDeepAvif(path As String) As Boolean
            If Not IsSupportedAvif(path) OrElse Not IsAvailable Then Return False
            SyncLock _nativeLock
                Dim result = False
                WithDecoder(path, parseOnly:=True,
                    Sub(decoder, image)
                        result = Marshal.ReadInt32(image, ImageDepth) > 8 AndAlso
                                 Marshal.ReadInt32(decoder, DecoderAlphaPresent) = 0
                    End Sub)
                Return result
            End SyncLock
        End Function

        ''' <summary>Legt einen Decoder an, liest die Datei aus dem Speicher, parst sie und
        ''' dekodiert, wenn verlangt, das erste Bild. <paramref name="use"/> bekommt Decoder und
        ''' Bild; danach ist alles wieder freigegeben. False, wenn es vorher scheitert.</summary>
        Private Shared Function WithDecoder(path As String, parseOnly As Boolean, use As Action(Of IntPtr, IntPtr)) As Boolean
            Dim api = _api
            If api Is Nothing Then Return False
            Dim info = New FileInfo(path)
            If Not info.Exists OrElse info.Length <= 0 OrElse info.Length > MaxFileBytes Then Return False
            Dim buffer As IntPtr = IntPtr.Zero
            Dim decoder As IntPtr = IntPtr.Zero
            Try
                ' Lesen und Reservieren im Try: verschwindet die Datei nach der Pruefung oben oder
                ' ist sie gesperrt, liefert der Decoder False wie bei jedem anderen Fehler, statt
                ' die Ausnahme an den Aufrufer durchzureichen.
                Dim bytes = File.ReadAllBytes(path)
                buffer = Marshal.AllocHGlobal(bytes.Length)
                Marshal.Copy(bytes, 0, buffer, bytes.Length)
                decoder = api.DecoderCreate()
                If decoder = IntPtr.Zero Then Return False
                ' Ein Decode, so viele Faeden wie Kerne; die Regel "nur ein Decode gleichzeitig"
                ' haelt DecodeGate. Keine strengen Pruefungen, wie bei libheif.
                Marshal.WriteInt32(decoder, DecoderMaxThreads, Math.Max(1, Environment.ProcessorCount))
                Marshal.WriteInt32(decoder, DecoderStrictFlags, 0)
                If api.DecoderSetIOMemory(decoder, buffer, New UIntPtr(CULng(bytes.Length))) <> 0 Then Return Fail(path, "IO")
                If api.DecoderParse(decoder) <> 0 Then Return Fail(path, "Parse")
                If Not parseOnly AndAlso api.DecoderNextImage(decoder) <> 0 Then Return Fail(path, "Decode")
                Dim image = Marshal.ReadIntPtr(decoder, DecoderImage)
                If image = IntPtr.Zero Then Return False
                use(decoder, image)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("AVIF.Decode", ex)
                Return False
            Finally
                If decoder <> IntPtr.Zero Then api.DecoderDestroy(decoder)
                If buffer <> IntPtr.Zero Then Marshal.FreeHGlobal(buffer)
            End Try
        End Function

        Private Shared Function Fail(path As String, stage As String) As Boolean
            DiagnosticLogService.LogAlways("AVIF", $"{stage} gescheitert: {IO.Path.GetFileName(path)}")
            Return False
        End Function

        Private Shared Function DecodeCore(path As String, deepOnly As Boolean, toneMap As Boolean) As SKBitmap
            Dim result As SKBitmap = Nothing
            WithDecoder(path, parseOnly:=False,
                Sub(decoder, image)
                    Dim deep = Marshal.ReadInt32(image, ImageDepth) > 8
                    Dim hasAlpha = Marshal.ReadInt32(decoder, DecoderAlphaPresent) <> 0
                    If deepOnly AndAlso (Not deep OrElse hasAlpha) Then Return
                    Dim bitmap As SKBitmap
                    If deep Then
                        Dim deepBitmap = ConvertDeep(image, opaque:=Not hasAlpha, toneMap:=toneMap)
                        If deepBitmap Is Nothing Then Return
                        If deepOnly Then
                            bitmap = deepBitmap
                        Else
                            Using deepBitmap
                                bitmap = RoundDeepToBgra(deepBitmap)
                            End Using
                        End If
                    Else
                        bitmap = Convert8(image, toneMap)
                    End If
                    If bitmap Is Nothing Then Return
                    ' Scheitern Beschnitt oder Drehung, wird das fertige Bild freigegeben, bevor
                    ' WithDecoder die Ausnahme abfaengt.
                    Try
                        result = ApplyTransforms(image, bitmap)
                    Catch
                        bitmap.Dispose()
                        Throw
                    End Try
                End Sub)
            Return result
        End Function

        ''' <summary>Ein avifRGBImage im eigenen Speicher, von libavif vorbelegt und gefuellt.</summary>
        Private Shared Function ConvertToRgb(image As IntPtr, depth As Integer, format As Integer, consume As Action(Of IntPtr, Integer, Integer, Integer)) As Boolean
            Dim api = _api
            Dim rgb = Marshal.AllocHGlobal(RgbStructBytes)
            Dim allocated = False
            Try
                For i = 0 To RgbStructBytes - 1 Step 8
                    Marshal.WriteInt64(rgb, i, 0L)
                Next
                api.RgbSetDefaults(rgb, image)
                Marshal.WriteInt32(rgb, RgbDepth, depth)
                Marshal.WriteInt32(rgb, RgbFormat, format)
                Marshal.WriteInt32(rgb, RgbMaxThreads, Math.Max(1, Environment.ProcessorCount))
                If api.RgbAllocate(rgb) <> 0 Then Return False
                allocated = True
                If api.YuvToRgb(image, rgb) <> 0 Then Return False
                Dim width = Marshal.ReadInt32(rgb, RgbWidth)
                Dim height = Marshal.ReadInt32(rgb, RgbHeight)
                If width <= 0 OrElse height <= 0 Then Return False
                consume(Marshal.ReadIntPtr(rgb, RgbPixels), Marshal.ReadInt32(rgb, RgbRowBytes), width, height)
                Return True
            Finally
                If allocated Then api.RgbFree(rgb)
                Marshal.FreeHGlobal(rgb)
            End Try
        End Function

        ''' <summary>8 Bit: libavif schreibt BGRA direkt in der Anordnung von Skia.</summary>
        Private Shared Function Convert8(image As IntPtr, toneMap As Boolean) As SKBitmap
            Dim bitmap As SKBitmap = Nothing
            ConvertToRgb(image, 8, RgbFormatBgra,
                Sub(pixels, rowBytes, width, height)
                    If CLng(width) * CLng(height) > Integer.MaxValue \ 4 Then Return
                    Dim made = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul))
                    ' Scheitert das Kopieren (Speicher), wird das schon angelegte Bild freigegeben,
                    ' bevor WithDecoder die Ausnahme abfaengt; sonst bliebe es liegen.
                    Try
                        Dim target = made.GetPixels()
                        Dim targetStride = made.RowBytes
                        Dim row(width * 4 - 1) As Byte
                        For y = 0 To height - 1
                            Marshal.Copy(New IntPtr(pixels.ToInt64() + CLng(y) * rowBytes), row, 0, width * 4)
                            Marshal.Copy(row, 0, New IntPtr(target.ToInt64() + CLng(y) * targetStride), width * 4)
                        Next
                    Catch
                        made.Dispose()
                        Throw
                    End Try
                    bitmap = made
                End Sub)
            Return ManageColor(image, bitmap, toneMap)
        End Function

        ''' <summary>10 und 12 Bit: libavif rechnet beim Wandeln nach RGB mit Tiefe 16 auf den vollen
        ''' Bereich hoch; die Werte gehen so in das tiefe Bild der Anwendung.</summary>
        Private Shared Function ConvertDeep(image As IntPtr, opaque As Boolean, toneMap As Boolean) As SKBitmap
            Dim bitmap As SKBitmap = Nothing
            ConvertToRgb(image, 16, RgbFormatRgba,
                Sub(pixels, rowBytes, width, height)
                    If CLng(width) * CLng(height) > Integer.MaxValue \ 8 Then Return
                    Dim made = ImageProcessor.NewDeepBitmap(width, height, If(opaque, SKAlphaType.Opaque, SKAlphaType.Unpremul))
                    If made Is Nothing Then Return
                    ' Wie in Convert8: bei einem Fehler im Kopieren das angelegte Bild freigeben.
                    Try
                        Dim target = made.GetPixels()
                        Dim targetStride = made.RowBytes
                        Threading.Tasks.Parallel.For(0, height,
                            Sub(y)
                                Dim row(width * 4 - 1) As Short
                                Marshal.Copy(New IntPtr(pixels.ToInt64() + CLng(y) * rowBytes), row, 0, width * 4)
                                If opaque Then
                                    For x = 3 To row.Length - 1 Step 4
                                        row(x) = -1S
                                    Next
                                End If
                                Marshal.Copy(row, 0, New IntPtr(target.ToInt64() + CLng(y) * targetStride), width * 4)
                            End Sub)
                    Catch
                        made.Dispose()
                        Throw
                    End Try
                    bitmap = made
                End Sub)
            Return ManageColor(image, bitmap, toneMap)
        End Function

        ''' <summary>Nach sRGB, sanft an den Raendern wie bei HEIF. ICC vor CICP, nur PQ und HLG
        ''' vor dem ICC.</summary>
        Private Shared Function ManageColor(image As IntPtr, bitmap As SKBitmap, toneMap As Boolean) As SKBitmap
            If bitmap Is Nothing Then Return Nothing
            Try
                If toneMap Then
                    Dim sdr = HdrStillToneMapping.ConsumeToSdr(bitmap, CInt(Marshal.ReadInt16(image, ImageColorPrimaries)) And &HFFFF,
                                                               CInt(Marshal.ReadInt16(image, ImageTransferCharacteristics)) And &HFFFF, "AVIF")
                    If sdr IsNot Nothing Then Return sdr
                End If
                Using profile = ReadColorSpace(image)
                    Dim managed = ColorManagementService.ToSrgbSoftGamut(bitmap, profile)
                    If Not Object.ReferenceEquals(managed, bitmap) Then bitmap.Dispose()
                    Return managed
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("AVIF.Color", ex)
                bitmap.Dispose()
                Return Nothing
            End Try
        End Function

        Private Shared Function ReadColorSpace(image As IntPtr) As SKColorSpace
            Dim iccData = Marshal.ReadIntPtr(image, ImageIccData)
            Dim iccSize = Marshal.ReadInt64(image, ImageIccSize)
            If iccData <> IntPtr.Zero AndAlso iccSize > 0 AndAlso iccSize <= 16L * 1024 * 1024 Then
                Dim bytes(CInt(iccSize) - 1) As Byte
                Marshal.Copy(iccData, bytes, 0, bytes.Length)
                Dim icc = SKColorSpace.CreateIcc(bytes)
                If icc IsNot Nothing Then
                    DiagnosticLogService.LogAlways("AVIF", $"ICC-Profil gelesen: {ColorManagementService.DescribeProfile(icc)}")
                    Return icc
                End If
            End If
            Dim primaries = CInt(CUShort(Marshal.ReadInt16(image, ImageColorPrimaries) And &HFFFF))
            Dim transfer = CInt(CUShort(Marshal.ReadInt16(image, ImageTransferCharacteristics) And &HFFFF))
            Return HeifDecodeService.ColorSpaceFromCicp(primaries, transfer, "AVIF")
        End Function

        ''' <summary>Beschnitt (clap), Drehung (irot, gegen den Uhrzeigersinn) und Spiegelung (imir),
        ''' wie libheif sie beim Dekodieren anwendet. Das uebergebene Bild wird verbraucht.</summary>
        Private Shared Function ApplyTransforms(image As IntPtr, bitmap As SKBitmap) As SKBitmap
            Dim flags = Marshal.ReadInt32(image, ImageTransformFlags)
            Dim current = bitmap
            If (flags And TransformClap) <> 0 Then
                Dim crop = CleanApertureRect(image, current.Width, current.Height)
                If crop.HasValue Then
                    Dim cropped = New SKBitmap()
                    If current.ExtractSubset(cropped, crop.Value) Then
                        Dim copy = cropped.Copy()
                        cropped.Dispose()
                        If copy IsNot Nothing Then
                            current.Dispose()
                            current = copy
                        End If
                    Else
                        cropped.Dispose()
                    End If
                End If
            End If
            If (flags And TransformIrot) <> 0 Then
                Dim ccw = (Marshal.ReadByte(image, ImageIrot) And 3) * 90
                If ccw <> 0 Then
                    ' irot zaehlt gegen den Uhrzeigersinn, ApplyQuarterRotation mit ihm.
                    Dim rotated = ImageOrientationService.ApplyQuarterRotation(current, 360 - ccw)
                    If Not Object.ReferenceEquals(rotated, current) Then current.Dispose() : current = rotated
                End If
            End If
            If (flags And TransformImir) <> 0 Then
                ' 0 tauscht oben und unten, 1 links und rechts (avif.h, ISO/IEC 23008-12:2022).
                Dim axis = Marshal.ReadByte(image, ImageImir)
                Dim mirrored = ImageOrientationService.ApplyOrientation(current,
                    If(axis = 1, SKEncodedOrigin.TopRight, SKEncodedOrigin.BottomLeft))
                If Not Object.ReferenceEquals(mirrored, current) Then current.Dispose() : current = mirrored
            End If
            Return current
        End Function

        ''' <summary>Das Rechteck aus clap: Breite und Hoehe als Bruch, die Mitte um einen Bruch
        ''' gegen die Bildmitte versetzt (ISO/IEC 14496-12). Nothing, wenn es nicht ins Bild passt.</summary>
        Private Shared Function CleanApertureRect(image As IntPtr, width As Integer, height As Integer) As SKRectI?
            Dim v = Function(i As Integer) Marshal.ReadInt32(image, ImageClap + i * 4)
            Dim wN = CUInt(v(0) And &HFFFFFFFFL), wD = CUInt(v(1) And &HFFFFFFFFL)
            Dim hN = CUInt(v(2) And &HFFFFFFFFL), hD = CUInt(v(3) And &HFFFFFFFFL)
            Dim xN = v(4), xD = CUInt(v(5) And &HFFFFFFFFL)
            Dim yN = v(6), yD = CUInt(v(7) And &HFFFFFFFFL)
            If wD = 0 OrElse hD = 0 OrElse xD = 0 OrElse yD = 0 Then Return Nothing
            Dim cw = wN / CDbl(wD), ch = hN / CDbl(hD)
            Dim left = (width - cw) / 2.0 + xN / CDbl(xD)
            Dim top = (height - ch) / 2.0 + yN / CDbl(yD)
            ' Erst als Gleitkomma gegen das Bild pruefen: ein unsinniger clap-Wert liess CInt
            ' ueberlaufen, und die Ausnahme verlor das schon fertige Bild samt Speicher.
            If cw <= 0 OrElse ch <= 0 OrElse cw > width OrElse ch > height OrElse
               left < -0.5 OrElse top < -0.5 OrElse left > width OrElse top > height Then Return Nothing
            Dim l = CInt(Math.Round(left)), t = CInt(Math.Round(top))
            Dim w = CInt(Math.Round(cw)), h = CInt(Math.Round(ch))
            If w <= 0 OrElse h <= 0 OrElse l < 0 OrElse t < 0 OrElse l + w > width OrElse t + h > height Then Return Nothing
            If l = 0 AndAlso t = 0 AndAlso w = width AndAlso h = height Then Return Nothing
            Return New SKRectI(l, t, l + w, t + h)
        End Function

        ''' <summary>Das 8-Bit-Bild aus dem tiefen, je Kanal gerundet wie bei TIFF und HEIF.</summary>
        Private Shared Function RoundDeepToBgra(deep As SKBitmap) As SKBitmap
            Dim width = deep.Width
            Dim height = deep.Height
            Dim alphaType = If(deep.AlphaType = SKAlphaType.Opaque, SKAlphaType.Opaque, SKAlphaType.Unpremul)
            Dim bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, alphaType))
            Try
                Dim source = deep.GetPixels()
                Dim target = bitmap.GetPixels()
                If source = IntPtr.Zero OrElse target = IntPtr.Zero Then
                    bitmap.Dispose()
                    Return Nothing
                End If
                Dim sourceStride = deep.RowBytes
                Dim targetStride = bitmap.RowBytes
                Threading.Tasks.Parallel.For(0, height,
                    Sub(y)
                        Dim deepRow(width * 4 - 1) As Short
                        Dim row(width * 4 - 1) As Byte
                        Marshal.Copy(New IntPtr(source.ToInt64() + CLng(y) * sourceStride), deepRow, 0, width * 4)
                        For x = 0 To width - 1
                            Dim o = x * 4
                            row(o) = CByte(((deepRow(o + 2) And &HFFFF) + 128) \ 257)
                            row(o + 1) = CByte(((deepRow(o + 1) And &HFFFF) + 128) \ 257)
                            row(o + 2) = CByte(((deepRow(o) And &HFFFF) + 128) \ 257)
                            row(o + 3) = CByte(((deepRow(o + 3) And &HFFFF) + 128) \ 257)
                        Next
                        Marshal.Copy(row, 0, New IntPtr(target.ToInt64() + CLng(y) * targetStride), width * 4)
                    End Sub)
                Return bitmap
            Catch
                bitmap.Dispose()
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
