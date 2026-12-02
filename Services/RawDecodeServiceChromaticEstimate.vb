Imports System
Imports SkiaSharp

Namespace Services

    ' Das Bild fuer die Messung der Farbsaeume (ChromaticAberrationEstimator).
    '
    ' Gemessen wird das Bild, wie Convert16 es entwickelt: mit dem Querfehler aus Profil oder
    ' Kameradaten, aber OHNE die Feinkorrektur der beiden Regler, und VOR Sensorrand und Verzeichnung.
    ' Nur dort ist die Mitte des Bildes die Mitte, um die die Regler den Kanal verschieben, und nur
    ' dort misst die Schaetzung den Rest NACH dem Profil, den die Regler aufnehmen sollen. Genau das
    ' Bild haelt der 8-Bit-Zwischenspeicher nach dem Decode einer RAW ohne Feinkorrektur; deshalb
    ' kostet die Messung beim Oeffnen keinen zweiten Decode.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Dieselbe Wahl, ohne die Feinkorrektur des Farbquerfehlers. Nothing bleibt
        ''' Nothing: ohne Wahl gibt es keine Feinkorrektur.</summary>
        Friend Shared Function WithoutFineChromaticAberration(choice As LensDataService.Wahl) As LensDataService.Wahl
            If choice Is Nothing Then Return Nothing
            Dim copy = choice.Copy()
            copy.ChromaticAberrationRed = 0
            copy.ChromaticAberrationBlue = 0
            Return copy
        End Function

        ''' <summary>Der Schluessel einer Messung: alles, was das gemessene Bild aendert, samt der
        ''' Fassung der Schaetzung. Nothing, wenn die Datei nicht zu entwickeln ist.</summary>
        Friend Shared Function ChromaticEstimateKey(path As String, lensChoice As LensDataService.Wahl,
                                                    recoverHighlights As Boolean, knee As Double,
                                                    exposureEv As Double) As String
            If String.IsNullOrWhiteSpace(path) OrElse Not CanDevelop(path) Then Return Nothing
            Try
                Return "v" & ChromaticAberrationEstimator.CurrentVersion.ToString(Globalization.CultureInfo.InvariantCulture) & "|" &
                       DecodeRequestFor(path, WithoutFineChromaticAberration(lensChoice), recoverHighlights, knee, exposureEv).KeyText()
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Die verkleinerte Fassung fuer die Messung, aus dem 8-Bit-Zwischenspeicher. Liegt
        ''' das Bild dort nicht und ist <paramref name="allowDecode"/> gesetzt, wird es einmal
        ''' entwickelt (hinter der Schleuse, nie neben einem anderen Decode); sonst Nothing.</summary>
        Friend Shared Function ReducedImageForChromaticEstimate(path As String, lensChoice As LensDataService.Wahl,
                                                                recoverHighlights As Boolean, knee As Double,
                                                                exposureEv As Double,
                                                                allowDecode As Boolean) As ChromaticAberrationEstimator.ReducedImage
            If String.IsNullOrWhiteSpace(path) OrElse Not CanDevelop(path) Then Return Nothing
            Dim choice = WithoutFineChromaticAberration(lensChoice)
            Return DecodeGate.Run(
                Function() As ChromaticAberrationEstimator.ReducedImage
                    Try
                        Dim request = DecodeRequestFor(path, choice, recoverHighlights, knee, exposureEv)
                        Dim reduced = ReduceCachedForEstimate(request)
                        If reduced IsNot Nothing OrElse Not allowDecode Then Return reduced
                        Dim decoded = DecodeIntern(path, choice, recoverHighlights, knee, exposureEv)
                        If decoded Is Nothing Then Return Nothing
                        decoded.Dispose()
                        Return ReduceCachedForEstimate(request)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("RawDecodeService.ChromaticEstimate", ex)
                        Return Nothing
                    End Try
                End Function)
        End Function

        Private Shared Function ReduceCachedForEstimate(request As DecodeRequest) As ChromaticAberrationEstimator.ReducedImage
            SyncLock _cacheLock
                If Not CacheHoldsLocked(request) Then Return Nothing
                If _cachedBitmap.ColorType <> SKColorType.Bgra8888 Then Return Nothing
                Return ChromaticAberrationEstimator.ReduceBgra(_cachedBitmap.GetPixels(), _cachedBitmap.RowBytes,
                                                               _cachedBitmap.Width, _cachedBitmap.Height)
            End SyncLock
        End Function
    End Class
End Namespace
