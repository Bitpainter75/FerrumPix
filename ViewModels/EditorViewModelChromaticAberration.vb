Imports System
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Die Automatik der Farbsaeume im Editor (ChromaticAberrationAutomatic): die Messung
    ''' beim Oeffnen einer unbearbeiteten RAW, der Knopf "Automatisch" bei den Reglern Rot/Cyan und
    ''' Blau/Gelb und die Startwerte, zu denen das Zuruecksetzen zurueckkehrt.
    '''
    ''' BEIM OEFFNEN laeuft die Messung im selben Hintergrundlauf wie der Decode
    ''' (PreparePreviewSourceAsync): erst das Bild ohne Feinkorrektur, nur bis in den
    ''' 8-Bit-Zwischenspeicher (ohne Sensorrand und Verzeichnung), an ihm dort die Messung, dann, wenn
    ''' sie etwas fand, das Arbeitsbild mit den Werten, sonst das erste Bild fertig. Der zweite Decode
    ''' kommt aus den linearen Daten im Speicher, LibRaw laeuft nur einmal. Kennt der Zwischenspeicher
    ''' der Ergebnisse die Datei schon (Betrachter, erneutes Oeffnen), entsteht das Arbeitsbild gleich
    ''' mit den Werten. Die Oberflaeche sieht nur das fertige Bild.
    '''
    ''' Die Werte landen in den Feldern und im Rezept, OHNE Historie und ohne Aenderungsmarke: sie
    ''' sind keine Bearbeitung (ImageAdjustments.LensTcaAuto). Der Knopf dagegen ist eine; er legt
    ''' einen Schritt an, und die Werte gehoeren danach dem Nutzer.</summary>
    Partial Public Class EditorViewModel

        ''' Die Startwerte der beiden Regler fuer DIESES Bild: was die Automatik beim Oeffnen gemessen
        ''' hat oder ein geladenes Rezept aus ihr mitbrachte, sonst 0. Dorthin kehren das Zuruecksetzen
        ''' aller Bearbeitungen und das der Objektivkorrektur zurueck.
        Private _lensTcaStartRed As Double
        Private _lensTcaStartBlue As Double
        Private _lensTcaStartAuto As Integer
        ''' Die Messung beim Oeffnen, bis das Rezept sie uebernimmt (CarryOpeningEstimateInto).
        Private _openingTcaEstimate As ChromaticAberrationEstimator.EstimateResult
        Private _autoChromaticAberrationCommand As ICommand

        ''' <summary>Gilt die Automatik fuer das Oeffnen dieses Bildes mit diesem Rezept? Nur fuer eine
        ''' RAW, die selbst entwickelt wird (kein Projektbuendel, kein Arbeitsbild aus einer .fpx),
        ''' und nur fuer die Standardvariante.</summary>
        Private Function ChromaticAberrationOnOpen(path As String, adjustments As ImageAdjustments) As Boolean
            _openingTcaEstimate = Nothing
            If adjustments Is Nothing OrElse String.IsNullOrEmpty(path) Then Return False
            If Not String.IsNullOrEmpty(_currentFpxPath) OrElse Not String.IsNullOrEmpty(_workingImageOverridePath) Then Return False
            If Not String.Equals(RenderSourcePath, path, StringComparison.Ordinal) Then Return False
            Dim item = ItemPathFor(path)
            If VariantKey.IsVariant(item) Then Return False
            Return ChromaticAberrationAutomatic.AppliesTo(path, adjustments, ChromaticAberrationAutomatic.IsUneditedFile(item))
        End Function

        ''' <summary>Was der Hintergrundlauf beim Oeffnen liefert: das Arbeitsbild und die Messung,
        ''' nach der es entwickelt ist (Nothing, wenn nicht gemessen werden konnte).</summary>
        Private Structure MeasuredDecode
            Public Decoded As DecodedSource
            Public Estimate As ChromaticAberrationEstimator.EstimateResult
        End Structure

        ''' <summary>Der Decode beim Oeffnen mit der Messung der Farbsaeume, auf dem Hintergrundfaden.
        ''' Der ganze Ablauf haelt die Schleuse (DecodeGate, wiedereintrittsfaehig): kein anderer
        ''' Decode laeuft daneben, und keiner kann zwischen erstem Decode und Messung den
        ''' 8-Bit-Zwischenspeicher mit einer anderen Datei belegen.</summary>
        Private Shared Function DecodeMeasuringChromaticAberration(imagePath As String, overridePath As String,
                                                                   wahl As LensDataService.Wahl,
                                                                   recoverHighlights As Boolean,
                                                                   exposureEv As Double, knee As Double) As MeasuredDecode
            Return DecodeGate.Run(Function() DecodeMeasuringChromaticAberrationLocked(imagePath, overridePath, wahl, recoverHighlights, exposureEv, knee))
        End Function

        Private Shared Function DecodeMeasuringChromaticAberrationLocked(imagePath As String, overridePath As String,
                                                                         wahl As LensDataService.Wahl,
                                                                         recoverHighlights As Boolean,
                                                                         exposureEv As Double, knee As Double) As MeasuredDecode
            Dim clock = System.Diagnostics.Stopwatch.StartNew()
            ' Schon bekannt (Zwischenspeicher der Ergebnisse oder ein passendes Bild im 8-Bit-Speicher):
            ' dann nur EIN Decode, gleich mit den Werten.
            Dim known = ChromaticAberrationAutomatic.Measure(imagePath, wahl, recoverHighlights, knee, exposureEv, allowDecode:=False)
            If known IsNot Nothing Then
                Dim direct = DecodeForPreviewSource(imagePath, overridePath, WithChromaticAberration(wahl, known), recoverHighlights, exposureEv, knee)
                DiagnosticLogService.LogAlways("Editor.ChromaticAberration", String.Format(Globalization.CultureInfo.InvariantCulture,
                    "open file={0}; known={1}/{2}; decode={3:F0}", IO.Path.GetFileName(imagePath), known.SliderRed, known.SliderBlue,
                    clock.Elapsed.TotalMilliseconds))
                Return New MeasuredDecode With {.Decoded = direct, .Estimate = If(direct.Full IsNot Nothing, known, Nothing)}
            End If
            ' Das erste Bild nur bis in den 8-Bit-Speicher: gemessen wird dort, und bei gefundenem
            ' Saum wuerde ein fertiggestelltes erstes Bild (Kopie, Sensorrand, Verzeichnung) gleich
            ' wieder verworfen. Nur auf dem Weg, auf dem DecodeForPreviewSource dieses Bild selbst
            ' ueber die RAW-Stufe holt (kein Buendel-Arbeitsbild; eine Uebergabe vom Betrachter gibt
            ' es fuer RAW nicht).
            If FillsCacheBeforeMeasuring(imagePath, overridePath, wahl) AndAlso
               RawDecodeService.FillDecodeCache(imagePath, wahl, recoverHighlights, knee, exposureEv) Then
                Dim filledMs = clock.Elapsed.TotalMilliseconds
                Dim measured = ChromaticAberrationAutomatic.Measure(imagePath, wahl, recoverHighlights, knee, exposureEv, allowDecode:=False)
                Dim measuredMs = clock.Elapsed.TotalMilliseconds - filledMs
                If measured IsNot Nothing AndAlso measured.Found Then
                    Dim withValues = DecodeForPreviewSource(imagePath, overridePath, WithChromaticAberration(wahl, measured), recoverHighlights, exposureEv, knee)
                    If withValues.Full IsNot Nothing Then
                        DiagnosticLogService.LogAlways("Editor.ChromaticAberration", String.Format(Globalization.CultureInfo.InvariantCulture,
                            "open file={0}; fill={1:F0}; measure={2:F0}; second={3:F0}; values={4}/{5}", IO.Path.GetFileName(imagePath),
                            filledMs, measuredMs, clock.Elapsed.TotalMilliseconds - filledMs - measuredMs, measured.SliderRed, measured.SliderBlue))
                        Return New MeasuredDecode With {.Decoded = withValues, .Estimate = measured}
                    End If
                End If
                ' Nichts gefunden (oder der Aufbau mit den Werten scheiterte): das erste Bild doch
                ' fertigstellen. Liegt der Speicher noch, ist es ein Treffer, sonst ein neuer Decode;
                ' beides ergibt dasselbe Bild wie der Decode vorher.
                Dim plain = DecodeForPreviewSource(imagePath, overridePath, wahl, recoverHighlights, exposureEv, knee)
                Dim plainEstimate = If(measured IsNot Nothing AndAlso Not measured.Found, measured, Nothing)
                If plain.Full Is Nothing OrElse Not plain.RawStage Then plainEstimate = Nothing
                DiagnosticLogService.LogAlways("Editor.ChromaticAberration", String.Format(Globalization.CultureInfo.InvariantCulture,
                    "open file={0}; fill={1:F0}; measure={2:F0}; first={3:F0}; {4}", IO.Path.GetFileName(imagePath), filledMs, measuredMs,
                    clock.Elapsed.TotalMilliseconds - filledMs - measuredMs,
                    If(measured Is Nothing, "keine Messung", If(measured.Found, "Aufbau mit den Werten gescheitert", "nichts gefunden"))))
                Return New MeasuredDecode With {.Decoded = plain, .Estimate = plainEstimate}
            End If
            Dim first = DecodeForPreviewSource(imagePath, overridePath, wahl, recoverHighlights, exposureEv, knee)
            Dim firstMs = clock.Elapsed.TotalMilliseconds
            If first.Full Is Nothing OrElse Not first.RawStage Then Return New MeasuredDecode With {.Decoded = first}
            Dim estimate = ChromaticAberrationAutomatic.Measure(imagePath, wahl, recoverHighlights, knee, exposureEv, allowDecode:=False)
            Dim measureMs = clock.Elapsed.TotalMilliseconds - firstMs
            If estimate Is Nothing OrElse Not estimate.Found Then
                DiagnosticLogService.LogAlways("Editor.ChromaticAberration", String.Format(Globalization.CultureInfo.InvariantCulture,
                    "open file={0}; decode={1:F0}; measure={2:F0}; {3}", IO.Path.GetFileName(imagePath), firstMs, measureMs,
                    If(estimate Is Nothing, "keine Messung", "nichts gefunden")))
                Return New MeasuredDecode With {.Decoded = first, .Estimate = estimate}
            End If
            Dim second = DecodeForPreviewSource(imagePath, overridePath, WithChromaticAberration(wahl, estimate), recoverHighlights, exposureEv, knee)
            If second.Full Is Nothing Then Return New MeasuredDecode With {.Decoded = first}
            first.Full.Dispose()
            DiagnosticLogService.LogAlways("Editor.ChromaticAberration", String.Format(Globalization.CultureInfo.InvariantCulture,
                "open file={0}; decode={1:F0}; measure={2:F0}; second={3:F0}; values={4}/{5}", IO.Path.GetFileName(imagePath),
                firstMs, measureMs, clock.Elapsed.TotalMilliseconds - firstMs - measureMs, estimate.SliderRed, estimate.SliderBlue))
            Return New MeasuredDecode With {.Decoded = second, .Estimate = estimate}
        End Function

        ''' <summary>Holt DecodeForPreviewSource das Bild dieser Datei selbst ueber die RAW-Stufe
        ''' (kein Buendel-Arbeitsbild, Entwicklung durch LibRaw und die RAW-Stufe)? Nur dann liegt
        ''' das erste Bild nach RawDecodeService.FillDecodeCache dort, wo die Messung es sucht, und
        ''' ein spaeterer Decode bekommt es als Treffer. Dieselben Bedingungen wie in
        ''' DecodeForPreviewSource und ImageProcessor.DecodeOrientedWithExposure.</summary>
        Private Shared Function FillsCacheBeforeMeasuring(imagePath As String, overridePath As String,
                                                          wahl As LensDataService.Wahl) As Boolean
            If Not String.IsNullOrEmpty(overridePath) AndAlso IO.File.Exists(overridePath) Then Return False
            Return ImageProcessor.DevelopsWithLibRaw(imagePath, developRaw:=True) AndAlso
                   RawDecodeService.DevelopsThroughRawStageFor(imagePath, wahl)
        End Function

        ''' <summary>Dieselbe Wahl mit den Werten einer Messung in der Feinkorrektur.</summary>
        Private Shared Function WithChromaticAberration(wahl As LensDataService.Wahl,
                                                        estimate As ChromaticAberrationEstimator.EstimateResult) As LensDataService.Wahl
            Dim copy = If(wahl, New LensDataService.Wahl()).Copy()
            copy.ChromaticAberrationRed = estimate.SliderRed
            copy.ChromaticAberrationBlue = estimate.SliderBlue
            Return copy
        End Function

        ''' <summary>Die Messung beim Oeffnen in die Felder, passend zum Arbeitsbild, das gleich
        ''' eingesetzt wird. Ohne Historie und ohne Aenderungsmarke.</summary>
        Private Sub TakeOpeningEstimate(estimate As ChromaticAberrationEstimator.EstimateResult)
            _lensTcaRed = estimate.SliderRed
            _lensTcaBlue = estimate.SliderBlue
            _lensTcaAuto = ChromaticAberrationEstimator.CurrentVersion
            _openingTcaEstimate = estimate
            Me.RaisePropertyChanged(NameOf(LensTcaRed))
            Me.RaisePropertyChanged(NameOf(LensTcaBlue))
        End Sub

        ''' <summary>Gleich nach dem Decode beim Oeffnen: die Messung ins Rezept, das danach angewandt
        ''' wird, und die Startwerte dieses Bildes merken.</summary>
        Private Sub CarryOpeningEstimateInto(adjustments As ImageAdjustments)
            Dim estimate = _openingTcaEstimate
            _openingTcaEstimate = Nothing
            If estimate IsNot Nothing AndAlso adjustments IsNot Nothing AndAlso
               (adjustments.LensTcaAuto = 0 OrElse ChromaticAberrationAutomatic.IsPending(adjustments)) AndAlso
               adjustments.LensTcaRed = 0 AndAlso adjustments.LensTcaBlue = 0 Then
                ChromaticAberrationAutomatic.Apply(adjustments, estimate)
            End If
            RememberChromaticAberrationStart(adjustments)
        End Sub

        Private Sub RememberChromaticAberrationStart(adjustments As ImageAdjustments)
            If adjustments IsNot Nothing AndAlso adjustments.LensTcaAuto > 0 Then
                _lensTcaStartRed = adjustments.LensTcaRed
                _lensTcaStartBlue = adjustments.LensTcaBlue
                _lensTcaStartAuto = adjustments.LensTcaAuto
            Else
                ForgetChromaticAberrationStart()
            End If
        End Sub

        Private Sub ForgetChromaticAberrationStart()
            _lensTcaStartRed = 0
            _lensTcaStartBlue = 0
            _lensTcaStartAuto = 0
        End Sub

        ''' <summary>Stehen die beiden Regler anders als beim Oeffnen (Werte oder Herkunft)?</summary>
        Private Function ChromaticAberrationDiffersFromStart() As Boolean
            Return _lensTcaRed <> _lensTcaStartRed OrElse _lensTcaBlue <> _lensTcaStartBlue OrElse _lensTcaAuto <> _lensTcaStartAuto
        End Function

        ''' <summary>Die beiden Regler zurueck auf die Startwerte dieses Bildes. Der Aufrufer
        ''' entwickelt neu, wenn sich der Decode dadurch aendert.</summary>
        Private Sub ApplyChromaticAberrationStart()
            _lensTcaRed = _lensTcaStartRed
            _lensTcaBlue = _lensTcaStartBlue
            _lensTcaAuto = _lensTcaStartAuto
            Me.RaisePropertyChanged(NameOf(LensTcaRed))
            Me.RaisePropertyChanged(NameOf(LensTcaBlue))
        End Sub

        ''' <summary>Der Knopf "Automatisch" bei Rot/Cyan und Blau/Gelb.</summary>
        Public ReadOnly Property AutoChromaticAberrationCommand As ICommand
            Get
                If _autoChromaticAberrationCommand Is Nothing Then
                    _autoChromaticAberrationCommand = ReactiveCommand.CreateFromTask(AddressOf ApplyAutoChromaticAberrationAsync)
                End If
                Return _autoChromaticAberrationCommand
            End Get
        End Property

        ''' <summary>Misst die Farbsaeume des offenen Bildes neu und stellt beide Regler danach: ein
        ''' Schritt in der Historie, die Werte gehoeren danach dem Nutzer. Gemessen wird wie beim
        ''' Oeffnen ohne die Feinkorrektur, also der Rest nach dem Profil; zweimal gedrueckt ergibt
        ''' dasselbe wie einmal. Findet die Messung nichts, bleiben die Regler, wie sie sind.</summary>
        Public Async Function ApplyAutoChromaticAberrationAsync() As Task
            If Not IsRawDeveloped OrElse Not String.IsNullOrEmpty(_currentFpxPath) Then
                StatusText = LocalizationService.T("Farbsäume lassen sich nur an einem entwickelten RAW messen")
                Return
            End If
            Dim path = RenderSourcePath
            Dim wahl = LensChoiceFromFields()
            Dim recoverHighlights = _rawHighlightRecovery
            Dim exposureEv = WantedRawExposureEv()
            Dim knee = WantedRawHighlightKnee()
            Dim swapId = Threading.Interlocked.Read(_previewSourceSwapId)
            StatusText = LocalizationService.T("Farbsäume werden gemessen")
            Dim estimate = Await Task.Run(Function() ChromaticAberrationAutomatic.Measure(path, wahl, recoverHighlights, knee, exposureEv, allowDecode:=True))
            ' Inzwischen ein anderes Bild: die Messung gehoert dem alten.
            If swapId <> Threading.Interlocked.Read(_previewSourceSwapId) OrElse
               Not String.Equals(path, RenderSourcePath, StringComparison.Ordinal) Then Return
            If estimate Is Nothing OrElse Not estimate.Found Then
                StatusText = LocalizationService.T("Keine Kanten gefunden, an denen sich Farbsäume messen ließen")
                Return
            End If
            Dim message = String.Format(LocalizationService.T("Farbsäume gemessen: Rot/Cyan {0}, Blau/Gelb {1}"),
                                        estimate.SliderRed, estimate.SliderBlue)
            If estimate.SliderRed = _lensTcaRed AndAlso estimate.SliderBlue = _lensTcaBlue Then
                StatusText = message
                Return
            End If
            PushUndo(LocalizationService.T("Farbsäume automatisch gemessen"))
            ' EIN Schritt fuer beide Regler: PushUndo hat den Stand gesichert, die Setter duerfen
            ' nicht jeder noch einen eigenen anlegen. Sie setzen die Herkunft auf "von Hand".
            _suppressUndoCapture = True
            Try
                LensTcaRed = estimate.SliderRed
                LensTcaBlue = estimate.SliderBlue
            Finally
                _suppressUndoCapture = False
            End Try
            StatusText = message
        End Function
    End Class
End Namespace
