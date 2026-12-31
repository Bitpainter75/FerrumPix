Imports System

Namespace Services

    ' DIE SAETTIGUNG VOR DER TONKURVE (ImageAdjustments.SaturationVersion ab 1).
    '
    ' Eine RAW entwickelt der Decode in linearem ProPhoto und schickt sie dort durch die ACR3-Kurve.
    ' Die Fassung 0 zieht die Farben danach mit einer Matrix auf den Gammawerten auseinander: gesaettigte
    ' Farben kippen im Ton und werden zu hell. Die Fassung 1 geht fuer den Regler vor die Kurve
    ' zurueck, wie es der Weissabgleich tut (ApplyWhiteBalanceStage), und aendert dort nur den Abstand
    ' jedes Kanals von der Leuchtdichte.
    '
    ' ORT: nach Weissabgleich, Farbtabellen des Kameraprofils und Kalibrierung, vor Dynamik, Tonreglern
    ' und Farbmischer, also dort, wo die Fassung 0 ihre Matrix hat. Lichter und Tiefen rechnen auf dem
    ' Bild mit der Saettigung.
    '
    ' DIE LICHTERSCHULTER BLEIBT STEHEN: zurueckgenommen wird nur die Tonkurve. So ist auch gemessen
    ' (Diagnostics/Saettigung), und die Stelle haengt damit an keinem Knie. Bringt ein Kameraprofil seine
    ' eigene Tonkurve mit, dient trotzdem die ACR3-Kurve als Weg, wie beim Weissabgleich.
    '
    ' FERTIGE BILDER (JPEG, TIFF, HEIC) rechnen dasselbe, mit derselben ACR3-Kurve als Weg. An 23 JPEG
    ' traf diese Stelle die Referenz besser als die Rechnung ohne Kurve und als die Stelle vor der Kurve
    ' der Belichtung an fertigen Bildern (ExposureShapeVersion1). Das Filmnegativ bleibt bei der Matrix.
    Partial Public Class ImageProcessor

        ''' <summary>Anteile der drei Kanaele an der Leuchtdichte in linearem ProPhoto (D50): die
        ''' Y-Zeile der Matrix nach XYZ.</summary>
        Private Shared ReadOnly SaturationLuminance As Single() = {0.2880402F, 0.7118741F, 0.0000857F}

        ''' <summary>Vom Gammawert des Bildes zur Stelle vor der ACR3-Kurve und von dort hindurch, beide
        ''' Ergebnisse linear, abgetastet wie jede Tabelle der Kette am Gammawert.</summary>
        Private Shared _saturationBeforeCurve As Single()
        Private Shared _saturationThroughCurve As Single()
        Private Shared ReadOnly _saturationTableLock As New Object()

        Private Shared Sub EnsureSaturationTables()
            If _saturationThroughCurve IsNot Nothing Then Return
            SyncLock _saturationTableLock
                If _saturationThroughCurve IsNot Nothing Then Return
                Dim before = New Single(PointOpTableSize - 1) {}
                Dim through = New Single(PointOpTableSize - 1) {}
                For i = 0 To PointOpTableSize - 1
                    Dim linear = SrgbToLinear(i / CSng(PointOpTableSize - 1))
                    before(i) = CSng(RawDecodeService.Acr3CurveInverse(linear))
                    through(i) = CSng(RawDecodeService.Acr3CurveAt(linear))
                Next
                _saturationBeforeCurve = before
                ' ZULETZT: der Waechter oben prueft dieses Feld.
                _saturationThroughCurve = through
            End SyncLock
        End Sub

        ''' <summary>Der Regler als Faktor: -100 nimmt jeden Abstand, +100 verdoppelt ihn.</summary>
        Private Shared Function SaturationFactorOf(adj As ImageAdjustments) As Single
            Return 1.0F + Math.Max(-100.0F, Math.Min(100.0F, adj.Saturation)) / 100.0F
        End Function

        ''' <summary>Die Stufe auf einem Bildpunkt (Gammawerte). Je Kanal gibt es einen groessten Abstand
        ''' von der Leuchtdichte, den der reinen Grundfarbe bei voller Aussteuerung; weiter zieht der
        ''' Regler nicht auseinander.</summary>
        Private Shared Sub ApplySaturationBeforeCurve(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, factor As Single,
                                                      toLinear As Single(), toGamma As Single())
            Dim lr = SampleTable(toLinear, rr), lg = SampleTable(toLinear, gg), lb = SampleTable(toLinear, bb)
            Dim p = RawToProPhoto
            Dim r = Math.Max(0.0F, p(0) * lr + p(1) * lg + p(2) * lb)
            Dim g = Math.Max(0.0F, p(3) * lr + p(4) * lg + p(5) * lb)
            Dim b = Math.Max(0.0F, p(6) * lr + p(7) * lg + p(8) * lb)
            ToneByExtremes(r, g, b, _saturationBeforeCurve, toGamma)
            Dim share = SaturationLuminance
            Dim luminance = share(0) * r + share(1) * g + share(2) * b
            r = MoveFromLuminance(r, luminance, factor, 1.0F - share(0))
            g = MoveFromLuminance(g, luminance, factor, 1.0F - share(1))
            b = MoveFromLuminance(b, luminance, factor, 1.0F - share(2))
            ToneByExtremes(r, g, b, _saturationThroughCurve, toGamma)
            Dim q = RawFromProPhoto
            rr = SampleTable(toGamma, Clamp(q(0) * r + q(1) * g + q(2) * b, 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(q(3) * r + q(4) * g + q(5) * b, 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(q(6) * r + q(7) * g + q(8) * b, 0.0F, 1.0F))
        End Sub

        Private Shared Function MoveFromLuminance(value As Single, luminance As Single, factor As Single, reach As Single) As Single
            Return Clamp(luminance + Clamp((value - luminance) * factor, -reach, reach), 0.0F, 1.0F)
        End Function

        ''' <summary>Fuer die Pipette im alten Weissabgleichmodell: dieser Bildpunkt (Gammawerte) nach
        ''' der Saettigung, wenn sie im Rezept vor der Tonkurve rechnet. False, wenn nicht; dann bleibt
        ''' er, wie er ist.</summary>
        Friend Shared Function SaturateSampleBeforeCurve(adj As ImageAdjustments, ByRef r As Double, ByRef g As Double, ByRef b As Double) As Boolean
            If adj Is Nothing OrElse Not adj.UsesSaturationBeforeCurve() Then Return False
            EnsureGammaTables()
            EnsureSaturationTables()
            Dim sr = CSng(r), sg = CSng(g), sb = CSng(b)
            ApplySaturationBeforeCurve(sr, sg, sb, SaturationFactorOf(adj), _srgbToLinearTable, _linearToSrgbTable)
            r = sr : g = sg : b = sb
            Return True
        End Function

    End Class

End Namespace
