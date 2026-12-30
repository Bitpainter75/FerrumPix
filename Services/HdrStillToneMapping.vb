Imports System
Imports System.Collections.Concurrent
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ''' <summary>Bringt ein Standbild mit PQ- oder HLG-Kurve (H.273 Kennzahl 16 und 18, BT.2100) nach sRGB:
    ''' HEIF, AVIF und JPEG XL. Skia kennt diese Kurven nicht als Farbraum einer Bitmap; ohne die Wandlung
    ''' kamen die Zahlen der Datei als sRGB an, und das Bild sah flach und grau aus.
    '''
    ''' Gerechnet wird in Licht: Kurve der Datei, Bezugsweiss 203 cd/m2 (BT.2408) auf 1, Primaerfarben nach
    ''' linearem sRGB, Lichter ueber den Bogen aus BT.2390 nach 1, Farben ausserhalb von sRGB wie in
    ''' ColorManagementService.ToSrgbSoftGamut. Der Bogen wirkt auf den hellsten Kanal, die anderen gehen im
    ''' selben Verhaeltnis mit, damit der Farbton steht; stark gestauchte Lichter laufen nach Weiss aus.
    ''' Die Spitze der Quelle ist fest (1000 cd/m2) und nicht der hellste Punkt des Bildes: so haengt kein
    ''' Bildpunkt an einem anderen, und Kachel, Ausschnitt und ganzes Bild kommen gleich heraus.
    '''
    ''' Ob gewandelt wird, sagt allein die Kennzahl im Behaelter (<see cref="IsHdrStill"/>) zusammen mit der
    ''' Fassung im Rezept (ImageAdjustments.HdrStillVersion).</summary>
    Public NotInheritable Class HdrStillToneMapping

        Private Sub New()
        End Sub

        Public Const TransferPq As Integer = 16
        Public Const TransferHlg As Integer = 18

        ''' <summary>Licht des diffusen Weiss in cd/m2 (BT.2408).</summary>
        Public Const ReferenceWhite As Double = 203.0
        ''' <summary>Spitze des HLG-Bezugsschirms in cd/m2 (BT.2100, Systemgamma 1,2) und die Spitze, von der
        ''' der Bogen aus BT.2390 ausgeht. Was heller ist, wird Weiss.</summary>
        Public Const SourcePeak As Double = 1000.0

        Private Const HighlightFade As Double = 0.3
        Private Const BandRows As Integer = 64

        Public Shared Function Applies(transferCharacteristics As Integer) As Boolean
            Return transferCharacteristics = TransferPq OrElse transferCharacteristics = TransferHlg
        End Function

        ' ── Welche Datei ─────────────────────────────────────────────────────────

        Private Shared ReadOnly _hdrByPath As New ConcurrentDictionary(Of String, (WriteTime As DateTime, Length As Long, IsHdr As Boolean))(StringComparer.Ordinal)

        ''' <summary>Traegt diese HEIF-, AVIF- oder JPEG-XL-Datei die PQ- oder HLG-Kurve? Aus den Kopfdaten,
        ''' ohne Bilddekodierung und ohne das Schloss eines laufenden Decodes, je Datei gemerkt: die Galerie
        ''' fragt fuer jeden Kachelnamen. DIE EINE ANTWORT fuer Leser, Rezept und Kachelname; fragte jeder
        ''' selbst, koennte ein Bild gewandelt sein und sein Rezept nichts davon wissen.</summary>
        ''' <param name="search">False liest die Datei nicht: es gilt die gemerkte Antwort, und ohne eine
        ''' "nein" (<see cref="NeedsSearch"/>). Fuer Getter auf dem Anzeigefaden.</param>
        Public Shared Function IsHdrStill(path As String, Optional search As Boolean = True) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Dim isJxl = JxlDecodeService.IsSupportedJxl(path)
            If Not isJxl AndAlso Not HeifDecodeService.IsSupportedHeif(path) Then Return False
            Dim info As IO.FileInfo
            Try
                info = New IO.FileInfo(path)
                If Not info.Exists Then Return False
                Dim known As (WriteTime As DateTime, Length As Long, IsHdr As Boolean) = Nothing
                If _hdrByPath.TryGetValue(path, known) AndAlso known.WriteTime = info.LastWriteTimeUtc AndAlso known.Length = info.Length Then Return known.IsHdr
                If Not search Then Return False
                Dim transfer = If(isJxl, JxlDecodeService.ReadTransfer(path), HeifExifReader.ReadPrimaryTransfer(path))
                ' Nicht lesbar (Netzlaufwerk weg) wird nicht gemerkt.
                If transfer < 0 Then Return False
                _hdrByPath(path) = (info.LastWriteTimeUtc, info.Length, Applies(transfer))
                Return Applies(transfer)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Muesste <see cref="IsHdrStill"/> fuer die Antwort erst die Datei lesen? Meist sind das nur
        ''' die Kopfdaten, bei einem JPEG XL mit grossem EXIF davor aber die ganze Datei.</summary>
        Public Shared Function NeedsSearch(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            If Not JxlDecodeService.IsSupportedJxl(path) AndAlso Not HeifDecodeService.IsSupportedHeif(path) Then Return False
            Try
                Dim info As New IO.FileInfo(path)
                If Not info.Exists Then Return False
                Dim known As (WriteTime As DateTime, Length As Long, IsHdr As Boolean) = Nothing
                Return Not (_hdrByPath.TryGetValue(path, known) AndAlso known.WriteTime = info.LastWriteTimeUtc AndAlso known.Length = info.Length)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Wird diese Datei in dieser Fassung (ImageAdjustments.HdrStillVersion) gewandelt?</summary>
        Friend Shared Function ConvertsFile(path As String, hdrStillVersion As Integer) As Boolean
            Return hdrStillVersion <> ImageAdjustments.SupersededHdrStillVersion AndAlso IsHdrStill(path)
        End Function

        ' ── Die Kurven ───────────────────────────────────────────────────────────

        ''' <summary>PQ (ST 2084): Signal 0 bis 1 nach cd/m2.</summary>
        Public Shared Function PqToNits(signal As Double) As Double
            Const m1 As Double = 2610.0 / 16384.0, m2 As Double = 2523.0 / 4096.0 * 128.0
            Const c1 As Double = 3424.0 / 4096.0, c2 As Double = 2413.0 / 4096.0 * 32.0, c3 As Double = 2392.0 / 4096.0 * 32.0
            Dim p = Math.Pow(Math.Max(0.0, signal), 1.0 / m2)
            Return 10000.0 * Math.Pow(Math.Max(p - c1, 0.0) / (c2 - c3 * p), 1.0 / m1)
        End Function

        ''' <summary>Die Umkehrung von <see cref="PqToNits"/>.</summary>
        Public Shared Function NitsToPq(nits As Double) As Double
            Const m1 As Double = 2610.0 / 16384.0, m2 As Double = 2523.0 / 4096.0 * 128.0
            Const c1 As Double = 3424.0 / 4096.0, c2 As Double = 2413.0 / 4096.0 * 32.0, c3 As Double = 2392.0 / 4096.0 * 32.0
            Dim p = Math.Pow(Math.Max(0.0, nits) / 10000.0, m1)
            Return Math.Pow((c1 + c2 * p) / (1.0 + c3 * p), m2)
        End Function

        ''' <summary>HLG: Signal 0 bis 1 nach Szenenlicht 0 bis 1.</summary>
        Public Shared Function HlgToScene(signal As Double) As Double
            Const a As Double = 0.17883277, b As Double = 0.28466892, c As Double = 0.55991073
            If signal <= 0.5 Then Return signal * signal / 3.0
            Return (Math.Exp((signal - c) / a) + b) / 12.0
        End Function

        ''' <summary>Der Bogen aus BT.2390 auf dem hellsten Kanal, 1 ist das Bezugsweiss: Knie und
        ''' Hermite-Bogen im PQ-Raum, Ziel ist das Bezugsweiss. Unter dem Knie bleibt der Wert stehen.</summary>
        Public Shared Function MapLight(value As Double) As Double
            If value <= 0 Then Return value
            Dim sourceTop = NitsToPq(SourcePeak)
            Dim target = NitsToPq(ReferenceWhite) / sourceTop
            Dim signal = Math.Min(1.0, NitsToPq(value * ReferenceWhite) / sourceTop)
            Dim knee = 1.5 * target - 0.5
            If signal <= knee Then Return value
            Dim t = (signal - knee) / (1.0 - knee)
            Dim t2 = t * t, t3 = t2 * t
            signal = (2 * t3 - 3 * t2 + 1) * knee + (t3 - 2 * t2 + t) * (1.0 - knee) + (3 * t2 - 2 * t3) * target
            Return Math.Min(1.0, PqToNits(signal * sourceTop) / ReferenceWhite)
        End Function

        ' MapLight kostet drei Potenzen je Bildpunkt. Der Faktor auf den hellsten Kanal steht deshalb in einer
        ' Tabelle ueber der vierten Wurzel des Lichts (dort ist er glatt), dazwischen linear.
        Private Const FactorSteps As Integer = 16384
        ''' Vierte Wurzel des hellsten Lichts, das vorkommt: 10000 cd/m2, um das Bezugsweiss geteilt und um den
        ''' groessten Beiwert der Matrizen groesser.
        Private Const FactorRange As Double = 3.1
        Private Shared ReadOnly _factors As New Lazy(Of (Light As Double(), Keep As Double()))(
            Function()
                Dim light(FactorSteps + 1) As Double, keep(FactorSteps + 1) As Double
                For i = 0 To FactorSteps + 1
                    Dim root = i * FactorRange / FactorSteps
                    Dim value = root * root * root * root
                    light(i) = If(value <= 0, 1.0, MapLight(value) / value)
                    keep(i) = Math.Pow(light(i), HighlightFade)
                Next
                Return (light, keep)
            End Function)

        ''' <summary>Lineares Licht der Quelle nach linearem sRGB, beide mit Weiss D65.</summary>
        Private Shared Function MatrixFor(colorPrimaries As Integer) As Double()
            Select Case colorPrimaries
                Case 1 : Return {1, 0, 0, 0, 1, 0, 0, 0, 1}
                Case 12 : Return {1.2249401763, -0.2249401763, 0, -0.0420569547, 1.0420569547, 0, -0.0196375546, -0.0786360456, 1.0982736001}
                ' Ohne Angabe gilt BT.2020: BT.2100 kennt keine anderen Primaerfarben.
                Case Else : Return {1.6604910021, -0.5876411388, -0.0728498633, -0.1245504745, 1.1328998971, -0.0083494226, -0.0181507634, -0.1005788980, 1.1187296614}
            End Select
        End Function

        Private Shared Function PrimariesFor(colorPrimaries As Integer) As SKColorSpaceXyz
            If colorPrimaries = 1 Then Return SKColorSpaceXyz.Srgb
            If colorPrimaries = 12 Then Return SKColorSpaceXyz.DisplayP3
            Return SKColorSpaceXyz.Rec2020
        End Function

        ' ── Das Bild ─────────────────────────────────────────────────────────────

        ''' <summary>Neues Bitmap im Bildaufbau der Quelle, in sRGB und ohne Farbraum (Besitz beim Aufrufer);
        ''' Nothing bei einem Fehler. Die Quelle bleibt beim Aufrufer.</summary>
        Public Shared Function ToSdr(source As SKBitmap, colorPrimaries As Integer, transferCharacteristics As Integer, logTag As String) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim width = source.Width, height = source.Height
            Dim isHlg = transferCharacteristics = TransferHlg
            Dim light(65535) As Single
            For i = 0 To 65535
                light(i) = CSng(If(isHlg, HlgToScene(i / 65535.0), PqToNits(i / 65535.0) / ReferenceWhite))
            Next
            Dim m = MatrixFor(colorPrimaries)
            Dim factors = _factors.Value
            Dim result As SKBitmap = Nothing
            Try
                Using linearSource = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Linear, PrimariesFor(colorPrimaries)),
                      linearSrgb = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Linear, SKColorSpaceXyz.Srgb),
                      srgb = SKColorSpace.CreateSrgb()
                    Dim scales = ColorManagementService.GamutCompressionScales(linearSource)
                    If scales Is Nothing Then Return Nothing
                    Dim plain = source.Info.WithColorSpace(Nothing)
                    Dim alpha = If(plain.AlphaType = SKAlphaType.Opaque, SKAlphaType.Opaque, SKAlphaType.Unpremul)
                    Dim made = New SKBitmap(New SKImageInfo(width, height, plain.ColorType, plain.AlphaType))
                    result = made
                    Dim sourceStart = source.GetPixels().ToInt64(), resultStart = made.GetPixels().ToInt64()
                    If sourceStart = 0 OrElse resultStart = 0 Then Throw New OutOfMemoryException()
                    Dim sourceStride = source.RowBytes, resultStride = made.RowBytes
                    Dim bands = (height + BandRows - 1) \ BandRows
                    Dim failed = 0
                    Threading.Tasks.Parallel.For(0, bands,
                        Sub(band)
                            Dim y0 = band * BandRows
                            Dim rows = Math.Min(BandRows, height - y0)
                            Dim values(width * rows * 4 - 1) As Single
                            Dim pin = GCHandle.Alloc(values, GCHandleType.Pinned)
                            Try
                                Dim info = New SKImageInfo(width, rows, SKColorType.RgbaF32, alpha)
                                Using pixels = New SKPixmap(New SKImageInfo(width, rows, plain.ColorType, plain.AlphaType), New IntPtr(sourceStart + CLng(y0) * sourceStride), sourceStride)
                                    If Not pixels.ReadPixels(info, pin.AddrOfPinnedObject(), info.RowBytes) Then
                                        Threading.Volatile.Write(failed, 1)
                                        Return
                                    End If
                                End Using
                                For i = 0 To values.Length - 4 Step 4
                                    Dim r As Double = light(ToIndex(values(i)))
                                    Dim g As Double = light(ToIndex(values(i + 1)))
                                    Dim b As Double = light(ToIndex(values(i + 2)))
                                    If isHlg Then
                                        ' OOTF des Bezugsschirms: Leuchtdichte hoch 0,2 auf alle drei Kanaele.
                                        Dim y = 0.2627 * r + 0.678 * g + 0.0593 * b
                                        Dim gain = If(y <= 0, 0.0, Math.Pow(y, 0.2)) * SourcePeak / ReferenceWhite
                                        r *= gain : g *= gain : b *= gain
                                    End If
                                    Dim lr = m(0) * r + m(1) * g + m(2) * b
                                    Dim lg = m(3) * r + m(4) * g + m(5) * b
                                    Dim lb = m(6) * r + m(7) * g + m(8) * b
                                    Dim brightest = Math.Max(lr, Math.Max(lg, lb))
                                    If brightest > 0 Then
                                        Dim position = Math.Min(CDbl(FactorSteps), Math.Sqrt(Math.Sqrt(brightest)) * (FactorSteps / FactorRange))
                                        Dim index = CInt(Math.Floor(position))
                                        Dim part = position - index
                                        Dim factor = factors.Light(index) + (factors.Light(index + 1) - factors.Light(index)) * part
                                        If factor < 1.0 Then
                                            Dim mapped = brightest * factor
                                            lr *= factor : lg *= factor : lb *= factor
                                            ' Je staerker ein Licht gestaucht ist, desto mehr laeuft es nach Weiss aus.
                                            Dim keep = factors.Keep(index) + (factors.Keep(index + 1) - factors.Keep(index)) * part
                                            lr = mapped + (lr - mapped) * keep
                                            lg = mapped + (lg - mapped) * keep
                                            lb = mapped + (lb - mapped) * keep
                                        End If
                                    End If
                                    values(i) = CSng(lr)
                                    values(i + 1) = CSng(lg)
                                    values(i + 2) = CSng(lb)
                                Next
                                ColorManagementService.CompressGamut(values, scales)
                                Using linear = New SKPixmap(info.WithColorSpace(linearSrgb), pin.AddrOfPinnedObject(), info.RowBytes)
                                    If Not linear.ReadPixels(New SKImageInfo(width, rows, plain.ColorType, plain.AlphaType, srgb),
                                                             New IntPtr(resultStart + CLng(y0) * resultStride), resultStride) Then Threading.Volatile.Write(failed, 1)
                                End Using
                            Finally
                                pin.Free()
                            End Try
                        End Sub)
                    If failed <> 0 Then
                        made.Dispose()
                        Return Nothing
                    End If
                    DiagnosticLogService.LogAlways(logTag, $"HDR nach SDR: Primaerfarben {colorPrimaries}, Kurve {transferCharacteristics}")
                    Return made
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Color.HdrToSdr", ex)
                result?.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary><see cref="ToSdr"/> fuer die Leser: das gewandelte Bild und die Quelle freigegeben, oder
        ''' Nothing (keine solche Kurve oder gescheitert) und die Quelle unberuehrt.</summary>
        Friend Shared Function ConsumeToSdr(source As SKBitmap, colorPrimaries As Integer, transferCharacteristics As Integer, logTag As String) As SKBitmap
            If source Is Nothing OrElse Not Applies(transferCharacteristics) Then Return Nothing
            Dim converted = ToSdr(source, colorPrimaries, transferCharacteristics, logTag)
            If converted IsNot Nothing Then source.Dispose()
            Return converted
        End Function

        Private Shared Function ToIndex(value As Single) As Integer
            If Not value > 0.0F Then Return 0
            If value >= 1.0F Then Return 65535
            Return CInt(value * 65535.0F)
        End Function

    End Class

End Namespace
