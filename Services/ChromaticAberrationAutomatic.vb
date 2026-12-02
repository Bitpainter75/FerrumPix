Imports System

Namespace Services

    ''' <summary>
    ''' Die Automatik der Farbsaeume: beim ersten Oeffnen einer unbearbeiteten RAW in Editor und
    ''' Betrachter misst sie den Farbquerfehler am Bild (ChromaticAberrationEstimator) und stellt die
    ''' beiden Regler Rot/Cyan und Blau/Gelb (ImageAdjustments.LensTcaRed, LensTcaBlue).
    '''
    ''' WAS SIE ANFASST: nur ein Rezept, das noch nie gemessen wurde und an dessen Reglern niemand
    ''' etwas eingestellt hat (LensTcaAuto 0, beide Werte 0), und nur die Rezepte im SPEICHER. Auf
    ''' die Platte kommt das Ergebnis erst mit einem bewussten Speichern. Was sie setzt, ist keine
    ''' Bearbeitung (ImageAdjustments.IsEditedComparedTo): kein Vermerk "bearbeitet", keine
    ''' ungespeicherte Aenderung, kein Schritt in der Historie.
    '''
    ''' WAS SIE NIE TUT: Werte von Hand ueberschreiben, ein gespeichertes Rezept nachtraeglich
    ''' messen, in Stapel und Export selbst messen (die wenden an, was im Rezept steht), oder den
    ''' Haken "Farbsaum entfernen" setzen.
    '''
    ''' Gemessen wird der Rest NACH dem Profil: die Feinkorrektur wirkt im Decode auf das Profil
    ''' obendrauf (LensDataService.FineChromaticAberrationFactor).
    ''' </summary>
    Public NotInheritable Class ChromaticAberrationAutomatic

        Private Sub New()
        End Sub

        ''' <summary>Gilt die Automatik fuer dieses Rezept dieser Datei? Der Aufrufer sagt mit
        ''' <paramref name="recipeIsUnedited"/>, ob das Rezept die Startwerte einer unbearbeiteten
        ''' Datei sind (keine Begleitdatei, oder eine ohne Bearbeitung wie nur ein Stern). Ein Rezept
        ''' aus einer fremden Entwicklung traegt den Vermerk ImageAdjustments.LensTcaAutoPending und
        ''' gilt auch als Bearbeitung.</summary>
        Public Shared Function AppliesTo(path As String, adjustments As ImageAdjustments, recipeIsUnedited As Boolean) As Boolean
            If adjustments Is Nothing OrElse String.IsNullOrWhiteSpace(path) Then Return False
            If Not recipeIsUnedited AndAlso Not IsPending(adjustments) Then Return False
            If Not IsPending(adjustments) AndAlso adjustments.LensTcaAuto <> 0 Then Return False
            If adjustments.LensTcaRed <> 0 OrElse adjustments.LensTcaBlue <> 0 Then Return False
            If VariantKey.IsVariant(path) Then Return False
            If Not AppSettingsService.Load().AutoChromaticAberrationOnOpen Then Return False
            Try
                If Not RawPreviewService.IsSupportedRaw(path) OrElse RawDecodeService.IsLinearLightSource(path) Then Return False
                If Not RawDecodeService.CanDevelop(path) Then Return False
                ' Gemessen und angewandt wird in der RAW-Stufe (Convert16). Eine Datei, die an ihr
                ' vorbei entwickelt, hat dort keinen Querfehler zu verschieben.
                Return RawDecodeService.DevelopsThroughRawStageFor(path, ImageProcessor.LensChoiceFrom(adjustments))
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Wartet das Rezept auf seine erste Messung (ImageAdjustments.LensTcaAutoPending)?</summary>
        Public Shared Function IsPending(adjustments As ImageAdjustments) As Boolean
            Return adjustments IsNot Nothing AndAlso adjustments.LensTcaAuto = ImageAdjustments.LensTcaAutoPending
        End Function

        ''' <summary>Ist die Datei ohne Bearbeitung? Keine Begleitdatei, oder eine, die nach der Regel
        ''' der Anzeige keine Bearbeitung traegt (RawSidecarService.IsEditedFile).</summary>
        Public Shared Function IsUneditedFile(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Try
                Return Not RawSidecarService.Exists(path) OrElse Not RawSidecarService.IsEditedFile(path)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Die Messung fuer einen Decode mit genau diesen Angaben. Zuerst aus dem
        ''' Zwischenspeicher der Ergebnisse, dann am 8-Bit-Zwischenspeicher des Decodes; mit
        ''' <paramref name="allowDecode"/> auch mit einem eigenen Decode (hinter der Schleuse).
        ''' Nothing, wenn ohne Decode nichts zu haben ist. Laeuft auf dem Faden des Aufrufers und
        ''' gehoert nicht auf den der Oberflaeche.</summary>
        Public Shared Function Measure(path As String, lensChoice As LensDataService.Wahl,
                                       recoverHighlights As Boolean, knee As Double, exposureEv As Double,
                                       allowDecode As Boolean) As ChromaticAberrationEstimator.EstimateResult
            Dim key = RawDecodeService.ChromaticEstimateKey(path, lensChoice, recoverHighlights, knee, exposureEv)
            If key Is Nothing Then Return Nothing
            Dim known = ChromaticAberrationEstimator.TryRecall(key)
            If known IsNot Nothing Then Return known
            Dim clock = System.Diagnostics.Stopwatch.StartNew()
            Dim reduced = RawDecodeService.ReducedImageForChromaticEstimate(path, lensChoice, recoverHighlights, knee, exposureEv, allowDecode)
            If reduced Is Nothing Then Return Nothing
            Dim reduceMs = clock.Elapsed.TotalMilliseconds
            Dim result = ChromaticAberrationEstimator.Estimate(reduced)
            ChromaticAberrationEstimator.Remember(key, result)
            DiagnosticLogService.LogAlways("ChromaticAberration.Estimate", String.Format(Globalization.CultureInfo.InvariantCulture,
                "file={0}; size={1}x{2} from {3}x{4}; prepare={5:F0}; {6}",
                IO.Path.GetFileName(path), reduced.Width, reduced.Height, reduced.FullWidth, reduced.FullHeight,
                reduceMs, result.Describe()))
            Return result
        End Function

        ''' <summary>Schreibt eine Messung in ein Rezept: die beiden Reglerwerte und den Vermerk der
        ''' Fassung, auch wenn nichts gefunden wurde (dann 0 und 0). So misst ein erneutes Oeffnen
        ''' eines gespeicherten Rezepts nicht noch einmal.</summary>
        Public Shared Sub Apply(adjustments As ImageAdjustments, estimate As ChromaticAberrationEstimator.EstimateResult)
            If adjustments Is Nothing OrElse estimate Is Nothing Then Return
            adjustments.LensTcaRed = estimate.SliderRed
            adjustments.LensTcaBlue = estimate.SliderBlue
            adjustments.LensTcaAuto = ChromaticAberrationEstimator.CurrentVersion
        End Sub

        ''' <summary>Fuer den Betrachter: misst, wenn die Automatik fuer dieses Rezept gilt, und
        ''' schreibt das Ergebnis hinein. Ohne <paramref name="allowDecode"/> nur, was ohne eigenen
        ''' Decode zu haben ist. True, wenn das Rezept danach die Messung traegt.</summary>
        Public Shared Function ApplyOnOpen(path As String, adjustments As ImageAdjustments, recipeIsUnedited As Boolean,
                                           allowDecode As Boolean) As Boolean
            If Not AppliesTo(path, adjustments, recipeIsUnedited) Then Return False
            Dim estimate = Measure(path, ImageProcessor.LensChoiceFrom(adjustments), adjustments.RawHighlightRecovery,
                                   adjustments.RawHighlightKnee(), adjustments.RawExposureEv(), allowDecode)
            If estimate Is Nothing Then Return False
            Apply(adjustments, estimate)
            Return True
        End Function
    End Class
End Namespace
