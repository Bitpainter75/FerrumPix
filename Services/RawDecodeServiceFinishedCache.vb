Imports System
Imports System.Globalization
Imports SkiaSharp

Namespace Services

    ' Das fertige Arbeitsbild hinter Sensorrand und Verzeichnung.
    '
    ' Der 8-Bit-Zwischenspeicher haelt das Bild VOR beiden Stufen, und das mit Absicht: das Ein- und
    ' Ausschalten der Verzeichnung soll LibRaw nicht erneut laufen lassen, und die Messung der
    ' Farbsaeume (RawDecodeServiceChromaticEstimate.vb) braucht genau dieses Bild. Jeder Treffer
    ' rechnete aber die Verzeichnung neu (Bestandsaufnahme 2026-12-05, Prozessor 150 bis 490 ms, Karte
    ' 60 bis 260 ms bei 20 bis 61 MP), etwa beim Speichern des gerade bearbeiteten Bildes oder beim
    ' erneuten Oeffnen. Daneben liegt deshalb das fertige Bild, solange der 8-Bit-Speicher dieselbe
    ' Entwicklung haelt; ein Treffer ist dann eine Kopie.
    '
    ' DER SCHLUESSEL: alles, was ueber den 8-Bit-Speicher entscheidet (DecodeRequest.KeyText), dazu
    ' was nur die beiden Stufen danach lesen: die Schalter fuer Sensorrand und Kamera-Format, jedes
    ' Feld der Verzeichnung und ob die Karte sie rechnen darf (sie weicht vom Prozessor in Bruchteilen
    ' ab, ImageProcessor.TryRemoveDistortionOnGpu). Er gilt nur zusammen mit dem 8-Bit-Speicher: wird
    ' der ersetzt oder geleert, faellt das fertige Bild mit.
    '
    ' DER PREIS: ein zweites Bild in voller Groesse (4 Byte je Bildpunkt, 80 MB bei 20 MP, 233 MB bei
    ' 61 MP), nur wenn eine der beiden Stufen etwas tut; sonst ist der Treffer im 8-Bit-Speicher schon
    ' eine Kopie. Und eine Kopie mehr beim ersten Decode.
    '
    ' Bild und Schluessel stehen im Satz Zwischenspeicher (Cache.FinishedBitmap, Cache.FinishedKey;
    ' RawDecodeServiceParallelMeasurement.vb), neben dem 8-Bit-Speicher, zu dem sie gehoeren.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Der Schluessel des fertigen Bildes zu dieser Anfrage, oder Nothing, wenn weder
        ''' Sensorrand noch Verzeichnung etwas tun koennen.</summary>
        Private Shared Function FinishedKeyFor(request As DecodeRequest, lensChoice As LensDataService.Wahl,
                                               lens As LensDataService.Korrektur) As String
            Dim cropEdge = lensChoice IsNot Nothing AndAlso lensChoice.CropSensorEdge
            Dim cropAspect = lensChoice IsNot Nothing AndAlso lensChoice.CropCameraAspect
            Dim distortion = lens IsNot Nothing AndAlso lens.HasDistortion
            If Not cropEdge AndAlso Not cropAspect AndAlso Not distortion Then Return Nothing
            Return String.Join("#", request.KeyText(),
                               String.Format(CultureInfo.InvariantCulture, "rand={0}|format={1}", cropEdge, cropAspect),
                               DistortionKey(lens),
                               String.Format(CultureInfo.InvariantCulture, "karte={0}|{1}",
                                             GpuImageService.Enabled, ImageProcessor.GpuMinimumPixels))
        End Function

        ''' <summary>Jedes Feld, das die Verzeichnung liest (RemoveDistortionFromPixels,
        ''' LensDataService.DistortionRadius und NormScaleFor), als Zeichenkette.</summary>
        Private Shared Function DistortionKey(k As LensDataService.Korrektur) As String
            If k Is Nothing OrElse Not k.HasDistortion Then Return "keine"
            Return String.Format(CultureInfo.InvariantCulture,
                "{0}|{1:R}|{2:R}|{3:R}|{4}|{5:R}|{6:R}|{7:R}|{8:R}|{9:R}",
                k.DistortionModel, k.Va, k.Vb, k.Vc, KnotsKey(k.DistortionKnots), k.CornerScale,
                k.DistortionStrength, k.NormScale, k.CropRatio, k.CalibrationAspectRatio)
        End Function

        ''' <summary>Eine Kopie des fertigen Bildes zu diesem Schluessel, oder Nothing. Nur unter
        ''' _cacheLock und nur, wenn der 8-Bit-Speicher dieselbe Entwicklung haelt
        ''' (CacheHoldsLocked).</summary>
        Private Shared Function TakeFinishedLocked(key As String) As SKBitmap
            If key Is Nothing OrElse Cache.FinishedBitmap Is Nothing OrElse
               Not String.Equals(Cache.FinishedKey, key, StringComparison.Ordinal) Then Return Nothing
            Return ImageProcessor.CopyBitmap(Cache.FinishedBitmap)
        End Function

        ''' <summary>Merkt eine Kopie von <paramref name="result"/> als fertiges Bild, wenn der
        ''' 8-Bit-Speicher noch die Entwicklung dieser Anfrage haelt. Gibt
        ''' <paramref name="result"/> unveraendert zurueck.</summary>
        Private Shared Function RememberFinished(request As DecodeRequest, key As String, result As SKBitmap) As SKBitmap
            If key Is Nothing OrElse result Is Nothing Then Return result
            Dim copy = ImageProcessor.CopyBitmap(result)
            If copy Is Nothing Then Return result
            SyncLock _cacheLock
                If CacheHoldsLocked(request) Then
                    DropFinishedLocked()
                    Cache.FinishedBitmap = copy
                    Cache.FinishedKey = key
                    copy = Nothing
                End If
            End SyncLock
            copy?.Dispose()
            Return result
        End Function

        ''' <summary>Gibt das fertige Bild frei. Nur unter _cacheLock.</summary>
        Private Shared Sub DropFinishedLocked()
            Cache.FinishedBitmap?.Dispose()
            Cache.FinishedBitmap = Nothing
            Cache.FinishedKey = Nothing
        End Sub

        ''' <summary>Ein Treffer im fertigen Bild, mit derselben Zeile "RawDecodeService.Zeiten" wie
        ''' FinishDecode (der Treffer steht als "fertig-Treffer", Rand und Verzeichnung bei 0).</summary>
        Private Shared Function LogFinishedHit(result As SKBitmap, path As String, gateWaitMs As Double, hitMs As Double) As SKBitmap
            DiagnosticLogService.LogAlways("RawDecodeService.Zeiten", String.Format(CultureInfo.InvariantCulture,
                "file={0}; size={1}x{2}; warten={3:F0}; fertig-Treffer={4:F0}; kopie=0; rand=0; verzeichnung=0",
                IO.Path.GetFileName(path), result.Width, result.Height, gateWaitMs, hitMs))
            Return result
        End Function

    End Class

End Namespace
