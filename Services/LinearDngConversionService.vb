Imports System
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' "Konvertieren" nach "DNG linear": eine RAW als lineare DNG in Kamera-RGB
    ''' (<see cref="LinearDngWriterService"/>), ohne fremdes Programm. Auf Wunsch mit eingerechnetem
    ''' Entrauschen mit Modell und eingerechneter Objektivkorrektur; beides vermerkt die Datei, damit
    ''' es beim Oeffnen nicht ein zweites Mal greift. Bearbeitungen aus dem Rezept gehen wie beim DNG
    ''' ueber dnglab nicht mit: es bleibt eine RAW, die danach entwickelt wird.
    '''
    ''' DIE REIHENFOLGE folgt der RAW-Stufe: erst das Entrauschen (auf den Daten des Sensors), dann
    ''' Vignettierung und Farbquerfehler, dann die Verzeichnung. Ab Werk 16 Bit Ganzzahl mit dem Kopfraum
    ''' aus den Daten (<see cref="LinearDngWriterService.WriteWithPreview"/>):
    ''' ohne Objektivkorrektur meist 0, mit ihr so viel, wie die aufgehellten Ecken brauchen.
    '''
    ''' DER FARBQUERFEHLER verschiebt hier Rot und Blau des KAMERARAUMS. Die RAW-Stufe verschiebt Rot
    ''' und Blau nach der Kameramatrix (sRGB), daran sind Profile und Feinkorrektur geeicht; im
    ''' Kameraraum ist das eine Naeherung, die eine DNG nicht anders tragen kann.
    ''' </summary>
    Public NotInheritable Class LinearDngConversionService

        Private Sub New()
        End Sub

        ''' <summary>Was der Dialog fuer einen Lauf gewaehlt hat.</summary>
        Public NotInheritable Class Options
            ''' <summary>Objektivkorrektur einrechnen.</summary>
            Public Property LensCorrection As Boolean
            ''' <summary>Die Wahl aus dem Rezept der Quelle (welche Teile, Staerken, Objektiv), oder
            ''' Nothing fuer die Einstellungen.</summary>
            Public Property LensChoice As LensDataService.Wahl
            ''' <summary>Entrauschen mit Modell, oder Nothing.</summary>
            Public Property Denoise As DenoiseModelService.DenoiseRequest
            ''' <summary>Nimmt auf, wenn das Umwandeln scheitert (die Art des Fehlers) oder das Entrauschen
            ''' ausfaellt (die Datei entsteht ohne es), oder Nothing.</summary>
            Public Property Outcome As ImageProcessor.SaveOutcome
        End Class

        ''' <summary>Kann diese Datei nach "DNG linear"? Eine RAW, die keine DNG ist (eine DNG bleibt
        ''' wie beim DNG ueber dnglab aussen vor).</summary>
        Public Shared Function CanConvert(path As String) As Boolean
            Return Not String.IsNullOrWhiteSpace(path) AndAlso RawPreviewService.IsCameraRaw(path) AndAlso
                   Not String.Equals(IO.Path.GetExtension(path), ".dng", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Konvertiert <paramref name="source"/> nach <paramref name="target"/>. False, wenn
        ''' die Datei nicht passt, die Kamera nicht unterstuetzt ist (siehe
        ''' RawDecodeService.TryDecodeCameraRgb), bei Fehler oder Abbruch; dann bleibt am Ziel nichts
        ''' Halbes liegen.</summary>
        Public Shared Function Convert(source As String, target As String, options As Options,
                                       Optional cancellation As CancellationToken = Nothing) As Boolean
            If Not CanConvert(source) OrElse String.IsNullOrWhiteSpace(target) Then Return False
            If cancellation.IsCancellationRequested Then Return False
            Dim name = IO.Path.GetFileName(source)
            Try
                Dim image = RawDecodeService.DecodeCameraRgb(source, throwWithoutMemory:=False, keepForDenoise:=WillDenoise(source, options?.Denoise))
                If image Is Nothing Then
                    DiagnosticLogService.LogAlways("LinearDng", $"{name}: kein Kamera-RGB (Kamera nicht unterstuetzt), uebersprungen")
                    options?.Outcome?.NoteRefusal($"{name}: kein Kamera-RGB (Kamera nicht unterstuetzt)")
                    Return False
                End If
                If cancellation.IsCancellationRequested Then Return False
                image.Origin = "convert"
                image.Recipe = "RAW " & name
                If options?.Denoise IsNot Nothing Then
                    Dim denoiseFailed = False
                    image.Denoise = RawDecodeService.DenoiseCameraRgb(source, image, options.Denoise, cancellation, denoiseFailed)
                    If cancellation.IsCancellationRequested Then Return False
                    If denoiseFailed AndAlso options.Outcome IsNot Nothing Then options.Outcome.DenoiseFailed = True
                End If
                If options IsNot Nothing AndAlso options.LensCorrection Then
                    Dim lens = RawDecodeService.LensCorrectionForCameraRgb(source, options.LensChoice)
                    If lens IsNot Nothing AndAlso (lens.HasVignetting OrElse lens.HasChromaticAberration OrElse lens.HasDistortion) Then
                        ApplyLensCorrection(image, lens)
                        image.LensCorrected = True
                        image.LensName = If(lens.LensName, "")
                    End If
                End If
                If cancellation.IsCancellationRequested Then Return False
                ClampToWhite(image)
                ' Die Vorschau mit den Startwerten einer RAW: die Bearbeitung der Quelle geht nicht mit.
                Dim written As Boolean
                Using GpuShutdownService.BeginFile()
                    If Not GpuShutdownService.TryCommitFile() Then Return False
                    written = LinearDngWriterService.WriteWithPreview(target, image, Nothing, cancellation, LinearDngSampleFormat.UInt16Lossless,
                                                                      outcome:=options?.Outcome)
                End Using
                DiagnosticLogService.LogAlways("LinearDng",
                    $"{name}: {If(written, "geschrieben", "nicht geschrieben")}; Objektiv {image.LensCorrected}; Entrauschen '{image.Denoise}'")
                Return written
            Catch ex As OperationCanceledException
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException("LinearDng", ex)
                options?.Outcome?.NoteFailure(ex, source)
                Return False
            End Try
        End Function

        ''' <summary>Braucht dieser Auftrag die linearen Daten zum Entrauschen? Bei der Automatik auch, wenn
        ''' sie danach auslaesst: sie misst am entwickelten Bild, und das entsteht aus denselben Daten.</summary>
        Private Shared Function WillDenoise(source As String, request As DenoiseModelService.DenoiseRequest) As Boolean
            Return request IsNot Nothing AndAlso DenoiseModelService.SupportsFile(source) AndAlso
                   DenoiseModelService.AvailableFor(ImageAdjustments.ModelDenoiseMethodForNewRecipe(source))
        End Function

        ''' <summary>Begrenzt die Werte auf das Weiss des Sensors, damit die Datei ohne Kopfraum auskommt.
        ''' Eine einzelne Aufnahme hat ueber ihrem Weiss kein Licht; was darueber liegt, kommt aus Rundung,
        ''' dem Entrauschen, dem Demosaic an heissen Punkten oder dem Aufhellen der Ecken. Schon ein
        ''' solcher Punkt kostete sonst eine Blende Kopfraum, und Programme, die BaselineExposure nicht
        ''' auswerten, zeigten das Bild um sie dunkler und gesaettigte Lichter farbig statt weiss.</summary>
        Friend Shared Sub ClampToWhite(image As LinearDngImage)
            Dim pixels = image.Pixels
            Parallel.For(0, image.Height,
                Sub(y)
                    Dim first = y * image.Width * 3
                    For i = first To first + image.Width * 3 - 1
                        If pixels(i) > 1.0F Then pixels(i) = 1.0F
                    Next
                End Sub)
        End Sub

        ''' <summary>Vignettierung, Farbquerfehler und Verzeichnung auf das Kamera-RGB, mit denselben
        ''' Kennlinien und Konventionen wie die RAW-Stufe (RawDecodeService.Convert16Rows und
        ''' RemoveDistortion): Mitte des Bildes, Radius ueber LensDataService.NormScaleFor, die
        ''' Vignettierung durch Teilen (hoechstens drei Blenden), der Farbquerfehler durch Abtasten an
        ''' der Stelle Radius mal Faktor, die Verzeichnung rueckwaerts vom Ziel mit der Vergroesserung,
        ''' die jede Abtastung ins Bild legt (RawDecodeService.DistortionFillScale), Lanczos-3.
        ''' Die Verstaerkungskarten einer DNG (OpcodeList3) gehoeren zur Vignettierung und wirken je
        ''' Kanal. Wo <see cref="LinearDngImage.Drawn"/> 0 ist, steigen alle Kanaele gleich, wie bei
        ''' <see cref="DngShading"/>.</summary>
        Friend Shared Sub ApplyLensCorrection(image As LinearDngImage, lens As LensDataService.Korrektur)
            Dim width = image.Width, height = image.Height
            Dim source = image.Pixels
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            Dim norm = LensDataService.NormScaleFor(lens, width, height)
            If Not (norm > 0.0) Then Return
            Dim cornerScale = lens.CornerScale
            Dim vignette = lens.HasVignetting
            Dim fringe = lens.HasChromaticAberration
            Dim planeGains = If(vignette AndAlso lens.GainMaps IsNot Nothing,
                                lens.GainMaps.SamplerFor(width, height, lens.VignettingStrength), Nothing)
            Dim drawn = image.Drawn
            If vignette OrElse fringe Then
                Dim result(source.Length - 1) As Single
                Parallel.For(0, height,
                    Sub(y)
                        Dim dy = y - cy
                        For x = 0 To width - 1
                            Dim dx = x - cx
                            Dim rPix = Math.Sqrt(dx * dx + dy * dy)
                            Dim rNorm = rPix * norm
                            Dim o = (y * width + x) * 3
                            Dim r = source(o), g = source(o + 1), b = source(o + 2)
                            If fringe AndAlso rPix > 0.0 Then
                                Dim fr = LensDataService.ChromaticAberrationFactor(lens, rNorm, True)
                                Dim fb = LensDataService.ChromaticAberrationFactor(lens, rNorm, False)
                                r = SampleBilinear(source, width, height, cx + dx * fr, cy + dy * fr, 0)
                                b = SampleBilinear(source, width, height, cx + dx * fb, cy + dy * fb, 2)
                            End If
                            If vignette Then
                                Dim falloff = LensDataService.VignettingFactor(lens, rNorm * cornerScale)
                                If falloff < 0.125 Then falloff = 0.125
                                Dim gain = CSng(1.0 / falloff)
                                r *= gain : g *= gain : b *= gain
                                If planeGains IsNot Nothing Then
                                    Dim gainR = 1.0F, gainG = 1.0F, gainB = 1.0F
                                    planeGains.GainsAt(x, y, gainR, gainG, gainB)
                                    If drawn IsNot Nothing AndAlso drawn(y * width + x) = 0 Then
                                        gainR = gainG
                                        gainB = gainG
                                    End If
                                    r *= gainR : g *= gainG : b *= gainB
                                End If
                            End If
                            result(o) = r : result(o + 1) = g : result(o + 2) = b
                        Next
                    End Sub)
                source = result
            End If
            If lens.HasDistortion Then
                Dim zoom = RawDecodeService.DistortionFillScale(lens, width, height, norm)
                Dim result(source.Length - 1) As Single
                Dim input = source
                Parallel.For(0, height,
                    Sub(y)
                        Dim dy = (y - cy) / zoom
                        For x = 0 To width - 1
                            Dim dx = (x - cx) / zoom
                            Dim rPix = Math.Sqrt(dx * dx + dy * dy)
                            Dim sx = cx, sy = cy
                            If rPix > 0.0 Then
                                Dim rNorm = rPix * norm
                                Dim factor = LensDataService.DistortionRadius(lens, rNorm) / rNorm
                                sx = cx + dx * factor
                                sy = cy + dy * factor
                            End If
                            SampleLanczos3(input, width, height, sx, sy, result, (y * width + x) * 3)
                        Next
                    End Sub)
                source = result
            End If
            image.Pixels = source
        End Sub

        Private Shared Function SampleBilinear(pixels As Single(), width As Integer, height As Integer,
                                               x As Double, y As Double, channel As Integer) As Single
            x = Math.Max(0.0, Math.Min(width - 1.0, x))
            y = Math.Max(0.0, Math.Min(height - 1.0, y))
            Dim x0 = CInt(Math.Floor(x)), y0 = CInt(Math.Floor(y))
            Dim x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1)
            Dim tx = x - x0, ty = y - y0
            Dim a = pixels((y0 * width + x0) * 3 + channel), b = pixels((y0 * width + x1) * 3 + channel)
            Dim c = pixels((y1 * width + x0) * 3 + channel), d = pixels((y1 * width + x1) * 3 + channel)
            Return CSng((a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty)
        End Function

        ''' <summary>Lanczos-3 an (x, y) fuer alle drei Kanaele, Rand wiederholt, nie unter 0 (die
        ''' negativen Ausschlaege des Filters sollen kein negatives Licht ergeben).</summary>
        Private Shared Sub SampleLanczos3(pixels As Single(), width As Integer, height As Integer,
                                          x As Double, y As Double, output As Single(), offset As Integer)
            Dim x0 = CInt(Math.Floor(x)), y0 = CInt(Math.Floor(y))
            Dim wx(5) As Double, wy(5) As Double
            Dim sumX = 0.0, sumY = 0.0
            For i = 0 To 5
                wx(i) = Lanczos3(x - (x0 - 2 + i)) : sumX += wx(i)
                wy(i) = Lanczos3(y - (y0 - 2 + i)) : sumY += wy(i)
            Next
            Dim r = 0.0, g = 0.0, b = 0.0
            For j = 0 To 5
                Dim yy = Math.Min(height - 1, Math.Max(0, y0 - 2 + j))
                Dim rowR = 0.0, rowG = 0.0, rowB = 0.0
                For i = 0 To 5
                    Dim xx = Math.Min(width - 1, Math.Max(0, x0 - 2 + i))
                    Dim o = (yy * width + xx) * 3
                    rowR += pixels(o) * wx(i) : rowG += pixels(o + 1) * wx(i) : rowB += pixels(o + 2) * wx(i)
                Next
                r += rowR * wy(j) : g += rowG * wy(j) : b += rowB * wy(j)
            Next
            Dim norm = sumX * sumY
            If Math.Abs(norm) < 0.000001 Then norm = 1.0
            output(offset) = CSng(Math.Max(0.0, r / norm))
            output(offset + 1) = CSng(Math.Max(0.0, g / norm))
            output(offset + 2) = CSng(Math.Max(0.0, b / norm))
        End Sub

        Private Shared Function Lanczos3(t As Double) As Double
            If t = 0.0 Then Return 1.0
            If t <= -3.0 OrElse t >= 3.0 Then Return 0.0
            Dim p = Math.PI * t
            Return 3.0 * Math.Sin(p) * Math.Sin(p / 3.0) / (p * p)
        End Function

    End Class

End Namespace
