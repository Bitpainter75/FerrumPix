Imports System
Imports System.Runtime.CompilerServices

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
        ''' Regler nicht auseinander. Sie liest bis zu 14 Tabellenwerte je Bildpunkt; <see cref="SampleInline"/>
        ''' gibt dieselben Werte wie SampleTable, nur ohne Aufruf.</summary>
        Private Shared Sub ApplySaturationBeforeCurve(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, factor As Single,
                                                      toLinear As Single(), toGamma As Single())
            Dim lr = SampleInline(toLinear, rr), lg = SampleInline(toLinear, gg), lb = SampleInline(toLinear, bb)
            Dim p = RawToProPhoto
            Dim r = AtLeastZero(p(0) * lr + p(1) * lg + p(2) * lb)
            Dim g = AtLeastZero(p(3) * lr + p(4) * lg + p(5) * lb)
            Dim b = AtLeastZero(p(6) * lr + p(7) * lg + p(8) * lb)
            CurveByExtremes(r, g, b, _saturationBeforeCurve, toGamma)
            Dim share = SaturationLuminance
            Dim luminance = share(0) * r + share(1) * g + share(2) * b
            r = MoveFromLuminance(r, luminance, factor, 1.0F - share(0))
            g = MoveFromLuminance(g, luminance, factor, 1.0F - share(1))
            b = MoveFromLuminance(b, luminance, factor, 1.0F - share(2))
            CurveByExtremes(r, g, b, _saturationThroughCurve, toGamma)
            Dim q = RawFromProPhoto
            rr = SampleInline(toGamma, q(0) * r + q(1) * g + q(2) * b)
            gg = SampleInline(toGamma, q(3) * r + q(4) * g + q(5) * b)
            bb = SampleInline(toGamma, q(6) * r + q(7) * g + q(8) * b)
        End Sub

        ''' <summary>Dieselbe Rechnung wie ToneByExtremes, mit <see cref="SampleInline"/>.</summary>
        Private Shared Sub CurveByExtremes(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                           table As Single(), toGamma As Single())
            Dim hi = If(r > g, If(r > b, r, b), If(g > b, g, b))
            Dim lo = If(r < g, If(r < b, r, b), If(g < b, g, b))
            Dim hiOut = SampleInline(table, SampleInline(toGamma, hi))
            If hi - lo < 0.0000001F Then
                r = hiOut : g = hiOut : b = hiOut
                Return
            End If
            Dim loOut = SampleInline(table, SampleInline(toGamma, lo))
            Dim k = (hiOut - loOut) / (hi - lo)
            r = loOut + (r - lo) * k
            g = loOut + (g - lo) * k
            b = loOut + (b - lo) * k
        End Sub

        ''' <summary>Wie SampleTable, in den Aufrufer eingesetzt; klemmt ebenso auf 0 bis 1.</summary>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function SampleInline(table As Single(), v As Single) As Single
            If v <= 0.0F Then Return table(0)
            If v >= 1.0F Then Return table(PointOpTableSize - 1)
            Dim pos = v * (PointOpTableSize - 1)
            Dim i = CInt(Math.Truncate(pos))
            Dim low = table(i)
            Return low + (table(i + 1) - low) * (pos - i)
        End Function

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function AtLeastZero(v As Single) As Single
            Return If(v > 0.0F, v, 0.0F)
        End Function

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function MoveFromLuminance(value As Single, luminance As Single, factor As Single, reach As Single) As Single
            Dim distance = (value - luminance) * factor
            If distance > reach Then distance = reach Else If distance < -reach Then distance = -reach
            Dim moved = luminance + distance
            Return If(moved < 0.0F, 0.0F, If(moved > 1.0F, 1.0F, moved))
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
