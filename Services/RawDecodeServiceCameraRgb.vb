Imports System
Imports System.Linq
Imports System.Runtime.InteropServices

Namespace Services

    ' Eine RAW als lineares Kamera-RGB, so wie eine lineare DNG es traegt (LinearDngWriterService):
    ' demosaikiert, ohne Weissabgleich, 0 ist Schwarz, 1,0 das Weiss des Sensors. Der Baustein fuer
    ' das Zusammenfuegen mehrerer Aufnahmen (Plan ZUSAMMENFUEGEN.md, Form B) und fuer die Pruefung des
    ' Schreibers. Gerufen von der Umwandlung in eine lineare DNG (LinearDngConversionService), vom
    ' Zusammenfuegen zu HDR (HdrMergeServiceFiles) und vom Fokusstapel (FocusStackService); die
    ' Entwicklung zur Anzeige nimmt ihn nicht.
    '
    ' WIE DIE WERTE ENTSTEHEN: LibRaw entwickelt mit dem Weissabgleich der Aufnahme (das Demosaic
    ' rechnet auf abgeglichenen Daten besser), im Kameraraum (output_color 0), linear, ohne
    ' Aufhellung und ohne Klemmen (Lichtermodus 1). Dann teilt LibRaw durch den GROESSTEN
    ' Multiplikator statt durch den kleinsten, und kein Kanal laeuft an die Grenze. Danach wird der
    ' Weissabgleich wieder herausgerechnet: Kanal c durch seinen Anteil m_c / max(m).
    '
    ' DIE FARBMATRIX kommt aus LibRaws rgb_cam und pre_mul. LibRaw bildet aus ColorMatrix (XYZ in den
    ' Kameraraum) cam_rgb = ColorMatrix * xyz_rgb, normiert die Zeilen auf die Summe 1 (pre_mul = 1 /
    ' Zeilensumme) und nimmt die Umkehrung als rgb_cam. Rueckwaerts: ColorMatrix = diag(1 / pre_mul) *
    ' inv(rgb_cam) * inv(xyz_rgb). Eine DNG mit dieser Matrix ergibt in LibRaw wieder dieselben rgb_cam
    ' und pre_mul.
    '
    ' KAMERAS OHNE LIBRAW-MATRIX: rgb_cam und pre_mul kommen aus der eigenen Tabelle
    ' (CameraColorMatrixTable). Die Pixel sind dieselben wie bei jeder anderen Kamera, denn im
    ' Kameraraum wendet LibRaw keine Matrix an. Die DNG traegt die Matrix dann selbst; beim Oeffnen
    ' meldet LibRaw sie, und OwnCameraMatrix greift nicht ein zweites Mal.
    '
    ' FUER EIN ENTRAUSCHEN DANACH (keepForDenoise) geht dasselbe Ergebnis von LibRaw auch in den
    ' 16-Bit-Zwischenspeicher, aus dem ApplyModelDenoiseToCameraRgb rechnet; sonst entwickelte
    ' WarmRawCache dieselbe Datei gleich noch einmal. Nur, wo DecodeCore mit denselben Einstellungen
    ' dieselben Werte ablegte (SharedRawStageFor); jede andere Datei nimmt den Weg ueber WarmRawCache.
    '
    ' NICHT ABGEDECKT (dann Nothing): Kameras, fuer die weder LibRaw noch die eigene Tabelle eine Matrix
    ' hat, Daten mit schon angewandtem Weissabgleich, einkanalige und vierfarbige Sensoren.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>sRGB (D65) nach XYZ, wie LibRaw sie fuehrt (xyz_rgb in dcraw).</summary>
        Private Shared ReadOnly XyzFromSrgb As Double() = {
            0.412453, 0.35758, 0.180423,
            0.212671, 0.71516, 0.072169,
            0.019334, 0.119193, 0.950227}

        ''' <summary>LibRaws Fehlernummer fuer fehlenden Speicher (LIBRAW_UNSUFFICIENT_MEMORY).</summary>
        Private Const LibRawOutOfMemory As Integer = -100007

        ''' <summary>Die RAW als lineares Kamera-RGB mit Matrix, Aufnahmeweiss und Aufnahmedaten fuer
        ''' eine lineare DNG, oder Nothing. Laeuft durch <see cref="DecodeGate"/>.</summary>
        Friend Shared Function TryDecodeCameraRgb(path As String) As LinearDngImage
            Return DecodeCameraRgb(path, throwWithoutMemory:=False)
        End Function

        ''' <summary>Wie <see cref="TryDecodeCameraRgb"/>; mit <paramref name="throwWithoutMemory"/> wird
        ''' fehlender Speicher zur OutOfMemoryException, statt wie eine unlesbare Datei Nothing zu
        ''' ergeben. Mit <paramref name="keepForDenoise"/> liegen die linearen Daten danach moeglichst im
        ''' 16-Bit-Zwischenspeicher, fuer <see cref="ApplyModelDenoiseToCameraRgb"/> gleich darauf; nur dann
        ''' setzen, wenn wirklich entrauscht wird, denn sie verdraengen, was dort liegt.
        ''' <paramref name="sensorLevels"/> (nur HDR) laesst die Abschattungskarte einer DNG aus den Bildpunkten
        ''' und legt sie in <see cref="LinearDngImage.Shading"/>; sonst steckt sie darin wie im Editor.</summary>
        Friend Shared Function DecodeCameraRgb(path As String, throwWithoutMemory As Boolean,
                                               Optional keepForDenoise As Boolean = False,
                                               Optional sensorLevels As Boolean = False) As LinearDngImage
            If String.IsNullOrWhiteSpace(path) OrElse IsLinearLightSource(path) OrElse Not IsAvailable Then Return Nothing
            If _setOutputColor Is Nothing OrElse _setUserMul Is Nothing OrElse _setGamma Is Nothing OrElse
               _setNoAutoBright Is Nothing OrElse _setHighlight Is Nothing OrElse _getRgbCam Is Nothing OrElse
               _getPreMul Is Nothing Then Return Nothing
            Dim keep = keepForDenoise AndAlso DenoiseModelService.SupportsFile(path)
            Dim result = DecodeGate.Run(
                Function()
                    If _reentrant Then Return DecodeCameraRgbCore(path, throwWithoutMemory, keep, sensorLevels)
                    SyncLock _nativeLock
                        Return DecodeCameraRgbCore(path, throwWithoutMemory, keep, sensorLevels)
                    End SyncLock
                End Function)
            If result Is Nothing Then Return Nothing
            ' Aufnahmedaten und eigene Grundhelligkeit ausserhalb der Schleuse: sie lesen nur Metadaten.
            Dim fields = ExifBuilderService.CollectFields(path)
            If fields?.Ifd0 IsNot Nothing Then
                For Each field In fields.Ifd0
                    If field.FieldType <> GeotagService.TiffTypeAscii Then Continue For
                    Dim text = System.Text.Encoding.UTF8.GetString(field.Data).TrimEnd(ChrW(0)).Trim()
                    If field.Tag = &H10F Then result.Make = text
                    If field.Tag = &H110 Then result.Model = text
                Next
            End If
            result.BaselineExposure = BaselineExposureStops(path)
            ' Die Grundbelichtung der Kamera reist IMMER mit, gerechnet wie mit eingeschalteter Tabelle
            ' (LinearDngImage.CameraBaseOffset). Ob sie gilt, entscheidet der Leser nach der Einstellung
            ' beim Oeffnen; fehlte das Feld, bekaeme die DNG nach spaeterem Einschalten den Wert einer
            ' Kamera-DNG ohne Eintrag und kaeme bis 0,26 EV anders heraus als ihre Quelle.
            result.CameraBaseOffset = CameraBaseExposureForDevelopment(path, ImageAdjustments.CurrentChdkDevelopmentVersion, assumeTable:=True) - BaseExposureEv
            ' Der Pegelabgleich einer verkleinerten Canon-RAW steckt nicht in den Bildpunkten; ohne ihn
            ' kaeme die DNG anders hell heraus als ihre Quelle.
            ' Dazu, was der Leser wegen des herausgerechneten Abgleichs anders normiert (DecodeCameraRgbCore).
            result.SourceLevelEv += SourceLevelEvFor(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
            Dim facts = ReadFileMetadata(path)
            If Not String.IsNullOrWhiteSpace(facts?.NormalizedModel) Then
                result.CameraName = facts.NormalizedMake.Trim() & "|" & facts.NormalizedModel.Trim()
            End If
            result.MetadataSourcePath = path
            Return result
        End Function

        ''' <summary>Gibt den Rueckgabewert von LibRaw weiter; fehlender Speicher wird auf Wunsch zur
        ''' Ausnahme.</summary>
        Private Shared Function CheckedForMemory(code As Integer, throwWithoutMemory As Boolean) As Integer
            If throwWithoutMemory AndAlso code = LibRawOutOfMemory Then Throw New OutOfMemoryException("LibRaw")
            Return code
        End Function

        ''' <summary>Was zu den linearen Daten im 16-Bit-Zwischenspeicher gehoert.</summary>
        Private NotInheritable Class SharedRawStage
            Public WriteTime As DateTime
            Public Demosaic As Integer
            Public Normalization As Double
            Public ToneMatrix As Single()
            Public CameraClip As Double()
            Public ProfileNeutral As Single()
        End Class

        ''' <summary>Die Angaben, mit denen <see cref="DecodeCore"/> das Ergebnis dieses LibRaw-Laufs ablegte,
        ''' oder Nothing, wenn er diese Datei anders entwickelt oder die Daten danach noch aendert. Bei einem
        ''' neuen Schritt in DecodeCore vor dem Ablegen gehoert er hier dazu. Nach dem Auspacken zu
        ''' rufen.</summary>
        Private Shared Function SharedRawStageFor(handle As IntPtr, path As String, camMul As Single(), rgbCam As Single(),
                                                  writeTime As DateTime, demosaic As Integer) As SharedRawStage
            ' Messschalter, unter denen die Daten nicht im Kameraraum oder veraendert abgelegt werden.
            If Not WideToneStage OrElse HighlightReconstruction OrElse HighlightPullRule <> 0 Then Return Nothing
            ' Eigener Leser, Umbau der Rohdaten, fertiges Bild, Abschattung vor dem Demosaic.
            If OwnLinearDngInfoOf(path).IsHalfFloat OrElse OwnLinearDngHeadroomStops(path) <> 0 OrElse
               DngJxlRawService.HasJxlRawData(path) OrElse IsFinishedRgb(path, ImageAdjustments.CurrentChdkDevelopmentVersion) OrElse
               DngGainMapService.ReadStage2GainMaps(path) IsNot Nothing Then Return Nothing
            ' Ohne Kopfraum zwischen den Kanaelen entwickelt DecodeCore mit Beschnitt.
            Dim normalization = If(ConfiguredHighlightUnclip(), NormalizationFactor(camMul), 1.0)
            If Not (normalization > 1.0) Then Return Nothing
            Dim sceneMul = SceneMultipliers(camMul, path, ImageAdjustments.CurrentChdkDevelopmentVersion)
            Dim illuminant = If(IlluminantMatricesEnabled, IlluminantSolution(handle, sceneMul), Nothing)
            ' Kennt LibRaw die Kamera nicht, entwickelt DecodeCore nur mit zwei Matrizen im Kameraraum; mit der
            ' eigenen D65-Matrix allein laesst es LibRaw nach sRGB ausgeben.
            If illuminant Is Nothing AndAlso OwnCameraMatrix(handle) IsNot Nothing Then Return Nothing
            Return New SharedRawStage With {
                .WriteTime = writeTime, .Demosaic = demosaic, .Normalization = normalization,
                .ToneMatrix = ToneStageMatrix(If(illuminant?.RgbFromCamera, rgbCam)),
                .CameraClip = CameraClipLevels(camMul), .ProfileNeutral = sceneMul}
        End Function

        ''' <summary>Legt das Ergebnis von LibRaw (<paramref name="samples"/>, 16 Bit, drei Kanaele) in den
        ''' Zwischenspeicher und liefert dessen Feld; Nothing ohne Speicher dafuer, dann laeuft vor dem
        ''' Entrauschen <see cref="WarmRawCache"/>.</summary>
        Private Shared Function KeepSharedRawStage(path As String, stage As SharedRawStage, samples As IntPtr,
                                                   width As Integer, height As Integer) As Byte()
            Dim bytes As Byte()
            Try
                bytes = New Byte(CInt(CLng(width) * height * 6L) - 1) {}
            Catch ex As OutOfMemoryException
                Return Nothing
            End Try
            NoteContrastPivot(path, False, samples, width, height, stage.ToneMatrix, stage.Normalization)
            Marshal.Copy(samples, bytes, 0, bytes.Length)
            StoreRawBits(path, bytes, Nothing, width, height, stage.Normalization, stage.ToneMatrix, stage.WriteTime, stage.Demosaic,
                         False, stage.CameraClip, Nothing, stage.ProfileNeutral)
            Return bytes
        End Function

        ''' <summary>Die Abschattungskarte dieser DNG zum spaeteren Einrechnen, oder Nothing (keine da, oder sie
        ''' laesst sich nur vor dem Demosaic anwenden).</summary>
        Private Shared Function ShadingFor(handle As IntPtr, path As String) As DngShading
            Dim maps = DngGainMapService.ReadStage2GainMaps(path)
            If maps Is Nothing OrElse FindRawImage(handle) = IntPtr.Zero Then Return Nothing
            Dim flip = Marshal.ReadInt32(handle, SizesFlipOffset)
            Dim width = Marshal.ReadInt16(handle, SizesWidthOffset) And &HFFFF, height = Marshal.ReadInt16(handle, SizesHeightOffset) And &HFFFF
            Return DngShading.Create(maps, flip, If((flip And 4) <> 0, height, width), If((flip And 4) <> 0, width, height))
        End Function

        Private Shared Function DecodeCameraRgbCore(path As String, throwWithoutMemory As Boolean, keepForDenoise As Boolean,
                                                    sensorLevels As Boolean) As LinearDngImage
            ' Vor dem Oeffnen gelesen, wie in DecodeCore: aendert sich die Datei waehrenddessen, gelten die
            ' abgelegten Daten danach nicht.
            Dim keep = keepForDenoise AndAlso Not HasRawCacheFor(path)
            Dim writeTime As DateTime
            Dim demosaic = 0
            If keep Then
                Try
                    writeTime = IO.File.GetLastWriteTimeUtc(path)
                    demosaic = ConfiguredDemosaic()
                Catch
                    keep = False
                End Try
            End If
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            Dim image As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                Dim unpackResult As Integer
                Using MergeRunTrace.Section("Datei lesen und auspacken")
                    If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                    ApplyOwnLinearDngCamera(handle, path)
                    unpackResult = UnpackChecked(handle, path)
                End Using
                If CheckedForMemory(unpackResult, throwWithoutMemory) <> 0 Then Return Nothing
                ApplyDngBadPixels(handle, path)
                TryApplyLevelOverride(handle, path)
                If HasBakedWhiteBalance(handle) Then Return Nothing
                ' Kennt LibRaw die Kamera nicht, stehen dort Einheitsmatrix und 1/1/1; dann kommen beide aus
                ' der eigenen Tabelle, wie in ReadColorFactsFromHandle.
                Dim own = OwnCameraMatrix(handle)
                Dim camMul = AsShotMultipliers(handle, path)
                ' Ohne lesbaren Aufnahme-Weissabgleich gilt fuer diese Kameras Tageslicht, wie beim Entwickeln
                ' der RAW; das Aufnahmeweiss der DNG ist dann dasselbe.
                If own IsNot Nothing AndAlso Not AreUsableMultipliers(camMul) Then camMul = own.DaylightMultipliers
                If Not AreUsableMultipliers(camMul) Then Return Nothing
                Dim rgbCam = If(own?.RgbFromCamera, ReadRgbCamMatrix(handle))
                Dim preMul = If(own?.DaylightMultipliers, ReadFourMultipliers(_getPreMul, handle))
                If Not IsUsableCameraMatrix(rgbCam) OrElse Not preMul.Take(3).All(Function(v) v > 0 AndAlso Single.IsFinite(v)) Then Return Nothing
                ' Der Abgleich, den eine umgewandelte lineare DNG schon in den Daten traegt
                ' (RawDecodeServiceConvertedLinearDng.vb), kommt aus den Bildpunkten heraus: das Aufnahmeweiss
                ' der geschriebenen Datei ist dann das der Aufnahme, wie bei ihrer Original-RAW. LibRaws pre_mul
                ' fuer eine DNG enthaelt ihn als Teiler, die eigene Tabelle nicht.
                Dim baked = ConvertedLinearFor(path, ImageAdjustments.CurrentChdkDevelopmentVersion)?.Gains
                Dim sceneMul = SceneMultipliers(camMul, path, ImageAdjustments.CurrentChdkDevelopmentVersion)
                If baked IsNot Nothing AndAlso own Is Nothing Then
                    preMul = Enumerable.Range(0, 4).Select(Function(c) CSng(preMul(c) * baked(If(c = 3, 1, c)))).ToArray()
                End If
                Dim colorMatrix = ColorMatrixFrom(rgbCam, preMul)
                If colorMatrix Is Nothing Then Return Nothing

                _setOutputBps.Invoke(handle, 16)
                _setOutputColor.Invoke(handle, 0) ' Kameraraum
                _setNoAutoBright.Invoke(handle, 1)
                _setGamma.Invoke(handle, 0, 1.0F)
                _setGamma.Invoke(handle, 1, 1.0F)
                _setHighlight.Invoke(handle, 1) ' nicht klemmen, durch den groessten Multiplikator teilen
                If _setAdjustMaximumThr IsNot Nothing Then _setAdjustMaximumThr.Invoke(handle, AdjustMaximumThreshold)
                If _setFbdd IsNot Nothing Then _setFbdd.Invoke(handle, FbddRauschminderung)
                If _setDemosaic IsNot Nothing Then _setDemosaic.Invoke(handle, DemosaicForHandle(handle))
                For i = 0 To 3
                    _setUserMul.Invoke(handle, i, camMul(i))
                Next
                Dim rawStage = If(keep, SharedRawStageFor(handle, path, camMul, rgbCam, writeTime, demosaic), Nothing)
                ' Die Abschattungskarte einer DNG an derselben Stelle wie in DecodeCore. In der geschriebenen Datei
                ' steht keine Karte mehr, beim Oeffnen kommt sie also nicht ein zweites Mal dazu.
                Dim shading = If(sensorLevels, ShadingFor(handle, path), Nothing)
                If shading Is Nothing Then ApplyDngGainMaps(handle, path)
                Dim processResult As Integer
                Using MergeRunTrace.Section("verrauscht entwickeln")
                    processResult = NativeProcess(handle)
                End Using
                If CheckedForMemory(NoteIfCancelled(processResult, path, "Entwickeln"), throwWithoutMemory) <> 0 Then Return Nothing
                Dim errc = 0
                image = NativeMakeMemImage(handle, errc)
                CheckedForMemory(errc, throwWithoutMemory)
                If image = IntPtr.Zero OrElse errc <> 0 Then Return Nothing
                Dim imageType = Marshal.ReadInt32(image, 0)
                Dim height = CInt(CUShort(Marshal.ReadInt16(image, 4)))
                Dim width = CInt(CUShort(Marshal.ReadInt16(image, 6)))
                Dim colors = CInt(CUShort(Marshal.ReadInt16(image, 8)))
                Dim bits = CInt(CUShort(Marshal.ReadInt16(image, 10)))
                If imageType <> 2 OrElse colors <> 3 OrElse bits <> 16 OrElse width <= 0 OrElse height <= 0 Then Return Nothing
                Dim count = CLng(width) * height * 3L
                If count > Integer.MaxValue Then Return Nothing
                If count * 2L > Integer.MaxValue Then rawStage = Nothing

                ' Der Anteil jedes Kanals am Weissabgleich, wie LibRaw ihn mit Lichtermodus 1 nahm:
                ' Multiplikator durch den groessten (das zweite Gruen zaehlt mit, wenn es einen hat).
                Dim greatest = camMul.Take(3).Max()
                If camMul(3) > greatest Then greatest = camMul(3)
                Dim gains(2) As Double
                For c = 0 To 2
                    gains(c) = camMul(c) / greatest * 65535.0
                    If baked IsNot Nothing Then gains(c) *= baked(c)
                Next
                Dim kept = If(rawStage Is Nothing, Nothing, KeepSharedRawStage(path, rawStage, image + 16, width, height))
                Dim pixels As Single()
                If kept IsNot Nothing Then
                    ' Aus dem abgelegten Feld, ohne eine zweite Kopie; LibRaws Bild ist damit verbraucht.
                    _clearMem.Invoke(image)
                    image = IntPtr.Zero
                    pixels = New Single(CInt(count) - 1) {}
                    System.Threading.Tasks.Parallel.For(0, height,
                        Sub(y)
                            Dim first = y * width * 3
                            For i = first To first + width * 3 - 1
                                pixels(i) = CSng((CInt(kept(i * 2)) Or (CInt(kept(i * 2 + 1)) << 8)) / gains(i Mod 3))
                            Next
                        End Sub)
                Else
                    Dim buffer(CInt(count) - 1) As Short
                    Marshal.Copy(image + 16, buffer, 0, buffer.Length)
                    pixels = New Single(CInt(count) - 1) {}
                    System.Threading.Tasks.Parallel.For(0, height,
                        Sub(y)
                            Dim first = y * width * 3
                            For i = first To first + width * 3 - 1
                                pixels(i) = CSng(CUShort(buffer(i) And &HFFFF) / gains(i Mod 3))
                            Next
                        End Sub)
                End If
                ' Aufnahmeweiss im Kameraraum: das Licht, das nach dem Abgleich neutral ist.
                Dim neutral = Enumerable.Range(0, 3).Select(Function(c) CDbl(sceneMul(1)) / sceneMul(c)).ToArray()
                Return New LinearDngImage With {
                    .SourceLevelEv = Math.Log(sceneMul.Take(3).Min() / CDbl(camMul.Take(3).Min()), 2.0),
                    .Width = width, .Height = height, .Pixels = pixels,
                    .ColorMatrix = colorMatrix, .AsShotNeutral = neutral, .Shading = shading}
            Catch ex As OutOfMemoryException When throwWithoutMemory
                Throw
            Catch
                Return Nothing
            Finally
                If image <> IntPtr.Zero Then _clearMem.Invoke(image)
                CloseHandle(handle)
                NativeHeap.TrimSoon()
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>ColorMatrix (XYZ D65 in den Kameraraum) aus rgb_cam und pre_mul, siehe Kopf der
        ''' Datei. Nothing, wenn eine Matrix nicht umkehrbar ist.</summary>
        Friend Shared Function ColorMatrixFrom(rgbCam As Single(), preMul As Single()) As Double()
            Dim rgb = rgbCam.Take(9).Select(Function(v) CDbl(v)).ToArray()
            Dim camFromRgb = Invert3(rgb)
            Dim srgbFromXyz = Invert3(XyzFromSrgb)
            If camFromRgb Is Nothing OrElse srgbFromXyz Is Nothing Then Return Nothing
            Dim result(8) As Double
            For row = 0 To 2
                For column = 0 To 2
                    Dim sum = 0.0
                    For k = 0 To 2
                        sum += camFromRgb(row * 3 + k) * srgbFromXyz(k * 3 + column)
                    Next
                    result(row * 3 + column) = sum / preMul(row)
                Next
            Next
            ' Die Groesse ist frei (LibRaw normiert die Zeilen); die groesste Zeile auf 1 haelt die
            ' Zahlen in einem Bereich, den jeder Leser kennt.
            Dim largest = Enumerable.Range(0, 3).Max(Function(r) result(r * 3) + result(r * 3 + 1) + result(r * 3 + 2))
            If Not (largest > 0) Then Return Nothing
            Return result.Select(Function(v) v / largest).ToArray()
        End Function

        Private Shared Function Invert3(m As Double()) As Double()
            Dim a = m(0), b = m(1), c = m(2), d = m(3), e = m(4), f = m(5), g = m(6), h = m(7), k = m(8)
            Dim det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g)
            If Math.Abs(det) < 0.000000000001 Then Return Nothing
            Return {(e * k - f * h) / det, (c * h - b * k) / det, (b * f - c * e) / det,
                    (f * g - d * k) / det, (a * k - c * g) / det, (c * d - a * f) / det,
                    (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det}
        End Function

        ''' <summary>Die Objektivkorrektur, die fuer diese Datei mit dieser Wahl gilt (Profil oder
        ''' Korrektur der Kamera, samt Verzeichnung), oder Nothing.</summary>
        Friend Shared Function LensCorrectionForCameraRgb(path As String, choice As LensDataService.Wahl) As LensDataService.Korrektur
            Return LensCorrectionForFile(path, choice)
        End Function

        ''' <summary>Entrauscht ein lineares Kamera-RGB dieser Datei mit dem Modell, das die RAW-Stufe
        ''' nimmt, nach dem Auftrag des Stapels (Staerke fest oder je Bild gemessen). Zurueck kommt das
        ''' Verfahren mit der Staerke als Text, leer, wenn nicht entrauscht wurde (kein Modell, die
        ''' Datei passt nicht, die Automatik haelt es fuer unnoetig, der Lauf fiel aus).
        '''
        ''' WIE: das Modell rechnet wie im Editor auf den linearen Daten des Zwischenspeichers
        ''' (RunModelDenoise, Mischung nach der Staerke in BlendDenoised). Diese liegen im
        ''' Kameraraum mit Weissabgleich und LibRaws Skalierung; in das Kamera-RGB geht nur der
        ''' Unterschied entrauscht minus verrauscht, je Kanal mit dem Faktor zwischen beiden
        ''' Datensaetzen, der aus dem Bild selbst bestimmt wird (kleinste Quadrate ueber die Mitten).
        ''' Ohne Daten im Kameraraum (Tonstufe in ProPhoto aus) wird nicht entrauscht.</summary>
        Friend Shared Function ApplyModelDenoiseToCameraRgb(path As String, image As LinearDngImage,
                                                            request As DenoiseModelService.DenoiseRequest,
                                                            cancel As Threading.CancellationToken) As String
            Dim ignored = False
            Return DenoiseCameraRgb(path, image, request, cancel, ignored)
        End Function

        ''' <summary>Der Lauf hinter <see cref="ApplyModelDenoiseToCameraRgb"/>. <paramref name="failed"/>
        ''' steht nach jedem Ausstieg ohne Ergebnis auf True, ausser die Automatik liess das Bild aus oder
        ''' der Nutzer brach ab.</summary>
        Friend Shared Function DenoiseCameraRgb(path As String, image As LinearDngImage,
                                                request As DenoiseModelService.DenoiseRequest,
                                                cancel As Threading.CancellationToken, ByRef failed As Boolean) As String
            Dim result = RunCameraRgbDenoise(path, image, request, cancel, failed)
            If result.Length > 0 OrElse request Is Nothing OrElse cancel.IsCancellationRequested Then failed = False
            Return result
        End Function

        Private Shared Function RunCameraRgbDenoise(path As String, image As LinearDngImage,
                                                    request As DenoiseModelService.DenoiseRequest,
                                                    cancel As Threading.CancellationToken, ByRef failed As Boolean) As String
            failed = True
            If request Is Nothing OrElse image Is Nothing OrElse Not DenoiseModelService.SupportsFile(path) Then Return ""
            Dim name = IO.Path.GetFileName(path)
            Dim method = ImageAdjustments.ModelDenoiseMethodForNewRecipe(path)
            If Not DenoiseModelService.AvailableFor(method) Then Return ""
            Dim strength As Double?
            If request.Automatic Then
                Using developed = TryDecode(path)
                    If developed Is Nothing Then Return ""
                    strength = DenoiseModelService.StrengthForRequest(developed, request, name, rawStage:=True, method:=method)
                End Using
            Else
                ' Eine feste Staerke braucht kein entwickeltes Bild zum Messen (die Arbeitsflaeche zum
                ' Zusammenfuegen gibt jeder Aufnahme die an der Bezugsaufnahme gemessene Staerke).
                strength = DenoiseModelService.StrengthForRequest(Nothing, request, name, rawStage:=True, method:=method)
            End If
            If Not strength.HasValue OrElse strength.Value < 0 Then failed = False
            If Not strength.HasValue OrElse strength.Value < 0 OrElse cancel.IsCancellationRequested Then Return ""
            ' Festgehalten, bevor das Netz laeuft: es rechnet Sekunden ausserhalb der Schleuse, und eine Kachel
            ' oder der Betrachter kann den Zwischenspeicher in der Zeit leeren.
            Dim linear = TakeLinearRawData(path)
            If linear Is Nothing AndAlso WarmRawCache(path) Then linear = TakeLinearRawData(path)
            If linear Is Nothing Then Return ""
            Dim denoised As Byte() = Nothing
            If Not RunModelDenoise(path, cancel, method, linear, denoised) OrElse denoised Is Nothing Then Return ""
            Dim noisy = linear.Bytes
            Dim width = linear.Width, height = linear.Height
            Dim toneMatrix = linear.ToneMatrix
            If toneMatrix Is Nothing OrElse width <> image.Width OrElse height <> image.Height Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{name}: lineare DNG - Daten nicht im Kameraraum oder andere Groesse, ohne Entrauschen")
                Return ""
            End If
            If CLng(denoised.Length) <> CLng(width) * height * 6 Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{name}: Ergebnis passt nicht zu {width}x{height} - ohne Entrauschen")
                Return ""
            End If
            Dim blended = denoised
            If strength.Value < 100.0 Then
                Dim pin = GCHandle.Alloc(noisy, GCHandleType.Pinned)
                Try
                    Using MergeRunTrace.Section("Staerke mischen")
                        blended = BlendDenoised(pin.AddrOfPinnedObject(), denoised, width, height, CSng(strength.Value / 100.0), toneMatrix)
                    End Using
                Finally
                    pin.Free()
                End Try
            End If
            Using MergeRunTrace.Section("ins Kamera-RGB uebertragen")
                ' Im Zwischenspeicher steckt die Abschattungskarte einer DNG, in einer Aufnahme fuer HDR noch nicht.
                Dim options As New Threading.Tasks.ParallelOptions()
                image.Shading?.Apply(image.Pixels, width, height, options)
                Dim transferred = TransferDenoise(image.Pixels, noisy, blended)
                image.Shading?.Apply(image.Pixels, width, height, options, inverse:=True)
                If Not transferred Then Return ""
            End Using
            Return method.KeyText & " " & strength.Value.ToString("0", Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Traegt den Unterschied entrauscht minus verrauscht (16 Bit, drei Kanaele je Punkt)
        ''' in das Kamera-RGB <paramref name="pixels"/> ueber. Der Faktor zwischen den 16-Bit-Daten und
        ''' dem Kamera-RGB wird je Kanal aus den Punkten zwischen 1 und 50 Prozent bestimmt; ohne genug
        ''' solche Punkte False.</summary>
        Private Shared Function TransferDenoise(pixels As Single(), noisy As Byte(), denoised As Byte()) As Boolean
            Dim count = pixels.Length \ 3
            If noisy.Length < count * 6 OrElse denoised.Length < count * 6 Then Return False
            Dim scale(2) As Double
            For c = 0 To 2
                Dim cross = 0.0, square = 0.0
                Dim used = 0L
                For i = 0 To count - 1 Step 7
                    Dim camera = CDbl(pixels(i * 3 + c))
                    If camera < 0.01 OrElse camera > 0.5 Then Continue For
                    Dim value = CInt(noisy(i * 6 + c * 2)) Or (CInt(noisy(i * 6 + c * 2 + 1)) << 8)
                    If value >= 64000 Then Continue For
                    cross += value * camera
                    square += camera * camera
                    used += 1
                Next
                If used < 1000 OrElse square <= 0 Then Return False
                scale(c) = cross / square
                If Not (scale(c) > 0) Then Return False
            Next
            Threading.Tasks.Parallel.For(0, count,
                Sub(i)
                    For c = 0 To 2
                        Dim o = i * 6 + c * 2
                        Dim before = CInt(noisy(o)) Or (CInt(noisy(o + 1)) << 8)
                        Dim after = CInt(denoised(o)) Or (CInt(denoised(o + 1)) << 8)
                        Dim v = pixels(i * 3 + c) + CSng((after - before) / scale(c))
                        pixels(i * 3 + c) = If(v > 0.0F, v, 0.0F)
                    Next
                End Sub)
            Return True
        End Function

    End Class

End Namespace
