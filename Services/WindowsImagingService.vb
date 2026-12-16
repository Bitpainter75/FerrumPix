Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' HEIC und HEIF ueber die Bordmittel von Windows (Windows Imaging Component, WIC). Windows liest
    ''' das Format, sobald zwei Erweiterungen aus dem Microsoft Store installiert sind: die
    ''' HEIF-Bilderweiterungen (der Container) und die HEVC-Videoerweiterungen (der Decoder).
    ''' FerrumPix liefert davon nichts mit.
    '''
    ''' Diese Datei ist die EINZIGE Stelle mit WIC, wie <see cref="MacImageIoService"/> fuer macOS.
    ''' Ausserhalb von Windows wird nichts geladen, <see cref="IsAvailable"/> meldet dort False.
    '''
    ''' OB ES GEHT, ZEIGT EINE PROBE: ein winziges HEIC im Programm, einmal je Programmlauf dekodiert.
    ''' Eine Abfrage der installierten Bausteine reichte nicht, weil der Container ohne den Decoder
    ''' angemeldet sein kann und umgekehrt. Dieselbe Probe klaert die Drehung: sie traegt irot, und
    ''' Windows beschreibt die Lage als Eigenschaft (WICHeifOrientation), sagt aber nicht, ob es sie
    ''' schon angewandt hat. Kommt die Probe quer an, hat es das nicht, und FerrumPix dreht selbst.
    '''
    ''' Bilder mit mehr als 8 Bit kommen mit 8 Bit. Ein Farbprofil (ICC, bei Telefonen Display P3)
    ''' wird gewandelt; eine reine nclx-Angabe ohne Profil gibt WIC nicht heraus, das Bild gilt dann
    ''' als sRGB. Spiegelungen (imir) bleiben aussen vor, siehe HeifExifReader.ReadPrimaryRotation.
    ''' </summary>
    Public NotInheritable Class WindowsImagingService

        Private Sub New()
        End Sub

        ''' <summary>Name fuer die Diagnose und fuer Feldberichte.</summary>
        Public Const DecoderName As String = "Windows Imaging Component"

        Private Enum HeifSupport
            None
            ''' Windows liefert das Bild schon gedreht.
            Upright
            ''' Windows liefert das Bild, wie es gespeichert ist.
            Unrotated
        End Enum

        Private Shared ReadOnly _support As New Lazy(Of HeifSupport)(AddressOf ProbeHeif, LazyThreadSafetyMode.ExecutionAndPublication)

        ''' <summary>True nur unter Windows und nur, wenn es HEIC wirklich dekodiert. Beim ersten
        ''' Aufruf laeuft die Probe, danach steht das Ergebnis bis zum Programmende fest.</summary>
        Public Shared ReadOnly Property IsAvailable As Boolean
            Get
                Return OperatingSystem.IsWindows() AndAlso _support.Value <> HeifSupport.None
            End Get
        End Property

        ''' <summary>Die Hauptaufnahme als Bgra8888 in sRGB, gedreht, Besitz beim Aufrufer, oder
        ''' Nothing.</summary>
        Public Shared Function TryDecode(path As String) As SKBitmap
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return Nothing
            Try
                Dim decoded = DecodeFile(path)
                If decoded Is Nothing OrElse _support.Value = HeifSupport.Upright Then Return decoded
                Dim ccw = HeifExifReader.ReadPrimaryRotation(path).RotationCcw
                If ccw = 0 Then Return decoded
                ' irot zaehlt gegen den Uhrzeigersinn, ApplyQuarterRotation mit ihm.
                Dim rotated = ImageOrientationService.ApplyQuarterRotation(decoded, 360 - ccw)
                If Not Object.ReferenceEquals(rotated, decoded) Then decoded.Dispose()
                Return rotated
            Catch ex As Exception
                DiagnosticLogService.LogException("WindowsImaging.Decode", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Masse, so wie <see cref="TryDecode"/> das Bild liefert, ohne es zu
        ''' dekodieren; (0, 0), wenn Windows die Datei nicht liest.</summary>
        Public Shared Function TryGetSize(path As String) As (Width As Integer, Height As Integer)
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return (0, 0)
            Try
                Dim size = ReadSize(path)
                If size.Width <= 0 OrElse size.Height <= 0 OrElse _support.Value = HeifSupport.Upright Then Return size
                Dim ccw = HeifExifReader.ReadPrimaryRotation(path).RotationCcw
                Return If(ccw = 90 OrElse ccw = 270, (size.Height, size.Width), size)
            Catch ex As Exception
                DiagnosticLogService.LogException("WindowsImaging.GetSize", ex)
                Return (0, 0)
            End Try
        End Function

        Private Shared Function ProbeHeif() As HeifSupport
            If Not OperatingSystem.IsWindows() Then Return HeifSupport.None
            Dim support = HeifSupport.None
            Try
                Dim bytes = Convert.FromBase64String(ProbeImage)
                Dim stream = SHCreateMemStream(bytes, CUInt(bytes.Length))
                If stream <> IntPtr.Zero Then
                    Try
                        Using decoded = DecodeStream(stream)
                            If decoded IsNot Nothing Then
                                If decoded.Width = ProbeShortEdge AndAlso decoded.Height = ProbeLongEdge Then
                                    support = HeifSupport.Upright
                                ElseIf decoded.Width = ProbeLongEdge AndAlso decoded.Height = ProbeShortEdge Then
                                    support = HeifSupport.Unrotated
                                End If
                            End If
                        End Using
                    Finally
                        Marshal.Release(stream)
                    End Try
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("WindowsImaging.Probe", ex)
            End Try
            DiagnosticLogService.LogAlways("HEIF", $"Windows liest HEIC: {support}")
            Return support
        End Function

        ' ── Der Weg durch WIC ────────────────────────────────────────────────────
        '
        ' Die Fabrik entsteht je Aufruf und im selben Faden, in dem sie gebraucht wird: WIC hat keine
        ' Stellvertreter fuer Aufrufe ueber Apartments hinweg, eine in der Oberflaeche erzeugte und im
        ' Hintergrund benutzte Fabrik scheiterte.

        ''' <summary>Dekodiert eine Datei in jedem Format, das WIC kennt, ohne zu drehen.</summary>
        Friend Shared Function DecodeFile(path As String) As SKBitmap
            Return WithFrame(Function(factory) OpenFile(factory, path), AddressOf ReadPixels)
        End Function

        Friend Shared Function DecodeStream(stream As IntPtr) As SKBitmap
            Return WithFrame(Function(factory)
                                 Dim decoder As IWICBitmapDecoder = Nothing
                                 Dim status = factory.CreateDecoderFromStream(stream, IntPtr.Zero, DecodeMetadataCacheOnDemand, decoder)
                                 Return If(status < 0, Nothing, decoder)
                             End Function, AddressOf ReadPixels)
        End Function

        Friend Shared Function ReadSize(path As String) As (Width As Integer, Height As Integer)
            Return WithFrame(Function(factory) OpenFile(factory, path),
                             Function(factory, frame)
                                 Dim width As UInteger, height As UInteger
                                 If frame.GetSize(width, height) < 0 OrElse width > Integer.MaxValue OrElse height > Integer.MaxValue Then Return (0, 0)
                                 Return (CInt(width), CInt(height))
                             End Function)
        End Function

        Private Shared Function OpenFile(factory As IWICImagingFactory, path As String) As IWICBitmapDecoder
            Dim decoder As IWICBitmapDecoder = Nothing
            Dim status = factory.CreateDecoderFromFilename(path, IntPtr.Zero, GenericRead, DecodeMetadataCacheOnDemand, decoder)
            Return If(status < 0, Nothing, decoder)
        End Function

        ''' <summary>Oeffnet das erste Bild und gibt am Ende alles frei, was WIC dafuer angelegt
        ''' hat. Liefert den leeren Wert, wenn WIC die Datei nicht oeffnet.</summary>
        Private Shared Function WithFrame(Of T)(open As Func(Of IWICImagingFactory, IWICBitmapDecoder),
                                                read As Func(Of IWICImagingFactory, IWICBitmapFrameDecode, T)) As T
            Dim factory As IWICImagingFactory = Nothing
            Dim decoder As IWICBitmapDecoder = Nothing
            Dim frame As IWICBitmapFrameDecode = Nothing
            Try
                factory = CreateFactory()
                If factory Is Nothing Then Return Nothing
                decoder = open(factory)
                If decoder Is Nothing OrElse decoder.GetFrame(0UI, frame) < 0 OrElse frame Is Nothing Then Return Nothing
                Return read(factory, frame)
            Finally
                Release(frame)
                Release(decoder)
                Release(factory)
            End Try
        End Function

        Private Shared Function ReadPixels(factory As IWICImagingFactory, frame As IWICBitmapFrameDecode) As SKBitmap
            Dim width As UInteger, height As UInteger
            If frame.GetSize(width, height) < 0 OrElse width = 0 OrElse height = 0 Then Return Nothing
            If CULng(width) * height > CULng(Integer.MaxValue \ 4) Then Return Nothing

            Dim converter As IWICFormatConverter = Nothing
            Dim bitmap As SKBitmap = Nothing
            Try
                If factory.CreateFormatConverter(converter) < 0 OrElse converter Is Nothing Then Return Nothing
                If converter.Initialize(frame, PixelFormat32bppBgra, 0, IntPtr.Zero, 0.0, 0) < 0 Then Return Nothing
                bitmap = New SKBitmap(New SKImageInfo(CInt(width), CInt(height), SKColorType.Bgra8888, SKAlphaType.Unpremul))
                Dim pixels = bitmap.GetPixels()
                ' Erst hier arbeitet der Decoder: fehlt er, scheitert dieser Aufruf und keiner davor.
                If pixels = IntPtr.Zero OrElse
                   converter.CopyPixels(IntPtr.Zero, CUInt(bitmap.RowBytes), CUInt(bitmap.RowBytes) * height, pixels) < 0 Then Return Nothing
                ' Das Profil ist ein natives Skia-Objekt: nach der Wandlung freigeben wie bei HEIF und AVIF.
                Using profile = ReadProfile(factory, frame)
                    Dim managed = ColorManagementService.ToSrgbSoftGamut(bitmap, profile)
                    If Object.ReferenceEquals(managed, bitmap) Then bitmap = Nothing
                    Return managed
                End Using
            Finally
                bitmap?.Dispose()
                Release(converter)
            End Try
        End Function

        ''' <summary>Das eingebettete ICC-Profil, oder Nothing (dann gilt sRGB).</summary>
        Private Shared Function ReadProfile(factory As IWICImagingFactory, frame As IWICBitmapFrameDecode) As SKColorSpace
            Dim count As UInteger
            If frame.GetColorContexts(0UI, Nothing, count) < 0 OrElse count = 0 OrElse count > 16 Then Return Nothing
            Dim contexts(CInt(count) - 1) As IWICColorContext
            Dim pointers(CInt(count) - 1) As IntPtr
            Try
                For i = 0 To contexts.Length - 1
                    If factory.CreateColorContext(contexts(i)) < 0 OrElse contexts(i) Is Nothing Then Return Nothing
                    pointers(i) = Marshal.GetComInterfaceForObject(Of IWICColorContext, IWICColorContext)(contexts(i))
                Next
                If frame.GetColorContexts(count, pointers, count) < 0 Then Return Nothing
                For Each context In contexts
                    Dim kind As Integer
                    If context.GetType(kind) < 0 OrElse kind <> ColorContextProfile Then Continue For
                    Dim size As UInteger
                    If context.GetProfileBytes(0UI, Nothing, size) < 0 OrElse size = 0 OrElse size > MaxProfileBytes Then Continue For
                    Dim bytes(CInt(size) - 1) As Byte
                    If context.GetProfileBytes(size, bytes, size) < 0 Then Continue For
                    Dim profile = SKColorSpace.CreateIcc(bytes)
                    If profile IsNot Nothing Then Return profile
                Next
                Return Nothing
            Finally
                For i = 0 To contexts.Length - 1
                    If pointers(i) <> IntPtr.Zero Then Marshal.Release(pointers(i))
                    Release(contexts(i))
                Next
            End Try
        End Function

        Private Shared Function CreateFactory() As IWICImagingFactory
            Dim type = System.Type.GetTypeFromCLSID(FactoryClass, throwOnError:=False)
            If type Is Nothing Then Return Nothing
            Return TryCast(Activator.CreateInstance(type), IWICImagingFactory)
        End Function

        Private Shared Sub Release(comObject As Object)
            If comObject IsNot Nothing AndAlso OperatingSystem.IsWindows() Then Marshal.ReleaseComObject(comObject)
        End Sub

        ' ── Das Probebild ────────────────────────────────────────────────────────

        ' 128 x 64 Bildpunkte, links rot, rechts blau, mit irot 270 also stehend 64 x 128; selbst
        ' erzeugt.
        Private Const ProbeShortEdge As Integer = 64
        Private Const ProbeLongEdge As Integer = 128
        Private Const ProbeImage As String =
            "AAAAHGZ0eXBoZWljAAAAAG1pZjFoZWljbWlhZgAAAaFtZXRhAAAAAAAAACFoZGxyAAAAAAAAAABwaWN0AAAAAAAAAAAAAAAAAAAA" &
            "AA5waXRtAAAAAAABAAAANGlsb2MAAAAAREAAAgABAAAAAAHFAAEAAAAAAAAAJwACAAAAAAHsAAEAAAAAAAAAHgAAADhpaW5mAAAA" &
            "AAACAAAAFWluZmUCAAAAAAEAAGh2YzEAAAAAFWluZmUCAAABAAIAAEV4aWYAAAAA4GlwcnAAAADAaXBjbwAAAHhodmNDAQNwAAAA" &
            "AAAAAAAAHvAA/P34+AAADwNgAAEAGEABDAH//wNwAAADAJAAAAMAAAMAHroCQGEAAQArQgEBA3AAAAMAkAAAAwAAAwAeoBAgQWW6" &
            "kkprm4CGgwIAAAMAMgAAAwACEGIAAQAHRAHBcrAiQAAAABNjb2xybmNseAABAA0ABoAAAAAUaXNwZQAAAAAAAACAAAAAQAAAABBw" &
            "aXhpAAAAAAMICAgAAAAJaXJvdAMAAAAYaXBtYQAAAAAAAAABAAEFgQIDBIUAAAAaaXJlZgAAAAAAAAAOY2RzYwACAAEAAQAAAE1t" &
            "ZGF0AAAAIygBrxmA93yFN//3Dmf9TYv+FwV4rWu//xx/X3YNf8tYUayYAAAAAE1NACoAAAAIAAEBEgADAAAAAQAGAAAAAAAA"

        ' ── Native Bindung ───────────────────────────────────────────────────────
        '
        ' Die Reihenfolge der Methoden IST die Schnittstelle (wincodec.h). Was FerrumPix nicht braucht,
        ' steht als Platzhalter ohne Argumente an seiner Stelle und wird nie gerufen.

        Private Const GenericRead As UInteger = &H80000000UI
        Private Const DecodeMetadataCacheOnDemand As Integer = 0
        Private Const ColorContextProfile As Integer = 1
        Private Const MaxProfileBytes As UInteger = 16UI * 1024UI * 1024UI

        Private Shared ReadOnly FactoryClass As New Guid("cacaf262-9370-4615-a13b-9f5539da4c0a")
        Private Shared ReadOnly PixelFormat32bppBgra As New Guid("6fddc324-4e03-4bfe-b185-3d77768dc90f")

        <DllImport("shlwapi.dll", ExactSpelling:=True)>
        Private Shared Function SHCreateMemStream(data As Byte(), size As UInteger) As IntPtr
        End Function

        <ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
        Friend Interface IWICImagingFactory
            <PreserveSig> Function CreateDecoderFromFilename(<MarshalAs(UnmanagedType.LPWStr)> fileName As String, vendor As IntPtr, access As UInteger, options As Integer, <Out> ByRef decoder As IWICBitmapDecoder) As Integer
            <PreserveSig> Function CreateDecoderFromStream(stream As IntPtr, vendor As IntPtr, options As Integer, <Out> ByRef decoder As IWICBitmapDecoder) As Integer
            Sub UnusedCreateDecoderFromFileHandle()
            Sub UnusedCreateComponentInfo()
            Sub UnusedCreateDecoder()
            Sub UnusedCreateEncoder()
            Sub UnusedCreatePalette()
            <PreserveSig> Function CreateFormatConverter(<Out> ByRef converter As IWICFormatConverter) As Integer
            Sub UnusedCreateBitmapScaler()
            Sub UnusedCreateBitmapClipper()
            Sub UnusedCreateBitmapFlipRotator()
            Sub UnusedCreateStream()
            <PreserveSig> Function CreateColorContext(<Out> ByRef context As IWICColorContext) As Integer
        End Interface

        <ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
        Friend Interface IWICBitmapDecoder
            Sub UnusedQueryCapability()
            Sub UnusedInitialize()
            Sub UnusedGetContainerFormat()
            Sub UnusedGetDecoderInfo()
            Sub UnusedCopyPalette()
            Sub UnusedGetMetadataQueryReader()
            Sub UnusedGetPreview()
            Sub UnusedGetColorContexts()
            Sub UnusedGetThumbnail()
            Sub UnusedGetFrameCount()
            <PreserveSig> Function GetFrame(index As UInteger, <Out> ByRef frame As IWICBitmapFrameDecode) As Integer
        End Interface

        ' Die ersten fuenf Methoden gehoeren zu IWICBitmapSource.
        <ComImport, Guid("3b16811b-6a43-4ec9-a813-3d930c13b940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
        Friend Interface IWICBitmapFrameDecode
            <PreserveSig> Function GetSize(<Out> ByRef width As UInteger, <Out> ByRef height As UInteger) As Integer
            Sub UnusedGetPixelFormat()
            Sub UnusedGetResolution()
            Sub UnusedCopyPalette()
            Sub UnusedCopyPixels()
            Sub UnusedGetMetadataQueryReader()
            <PreserveSig> Function GetColorContexts(count As UInteger, <[In], MarshalAs(UnmanagedType.LPArray)> contexts As IntPtr(), <Out> ByRef actual As UInteger) As Integer
        End Interface

        <ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
        Friend Interface IWICFormatConverter
            Sub UnusedGetSize()
            Sub UnusedGetPixelFormat()
            Sub UnusedGetResolution()
            Sub UnusedCopyPalette()
            <PreserveSig> Function CopyPixels(rectangle As IntPtr, stride As UInteger, bufferSize As UInteger, buffer As IntPtr) As Integer
            <PreserveSig> Function Initialize(source As IWICBitmapFrameDecode, <[In]> ByRef format As Guid, dither As Integer, palette As IntPtr, alphaThreshold As Double, paletteTranslate As Integer) As Integer
        End Interface

        <ComImport, Guid("3c613a02-34b2-44ea-9a7c-45aea9c6fd6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
        Friend Interface IWICColorContext
            Sub UnusedInitializeFromFilename()
            Sub UnusedInitializeFromMemory()
            Sub UnusedInitializeFromExifColorSpace()
            <PreserveSig> Overloads Function [GetType](<Out> ByRef kind As Integer) As Integer
            <PreserveSig> Function GetProfileBytes(size As UInteger, <Out, MarshalAs(UnmanagedType.LPArray)> bytes As Byte(), <Out> ByRef actual As UInteger) As Integer
        End Interface

    End Class

End Namespace
