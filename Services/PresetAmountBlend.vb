Imports System

Namespace Services

    ''' <summary>Die Werte, die sich bei der Preset-Staerke nicht einzeln geradlinig mischen lassen,
    ''' weil ihre 0 "unberuehrt" heisst und keine Zahl auf der Skala ist: der absolute Weissabgleich
    ''' und der Farbton der Farbabstufung. Aufgerufen von EditorViewModel.BlendPresetAmount, je mit der
    ''' Staerke k (0 = vorher, 1 = Preset, 2 = doppelt). Bei 0 und 1 kommt genau der jeweilige Stand
    ''' zurueck.</summary>
    Friend NotInheritable Class PresetAmountBlend

        ''' <summary>Grenze des Toenungsreglers, in Punkten.</summary>
        Private Const TintLimit As Double = 150.0

        Private Sub New()
        End Sub

        ''' <summary>Setzt Kelvin-Zahl und Toenung von <paramref name="result"/>. Traegt ein Stand keine
        ''' Kelvin-Zahl, zaehlt er mit dem Weisspunkt, den er heute behauptet: dem der Aufnahme samt
        ''' Toenungsversatz (ImageProcessor.ClaimedWhitePointOf; ohne Anker D65). Die Temperatur geht in
        ''' mired, wie am Regler. Ohne Kelvin-Zahl auf beiden Seiten ist die Toenung auf beiden ein
        ''' Versatz und geht geradlinig.</summary>
        Friend Shared Sub WhiteBalance(before As ImageAdjustments, after As ImageAdjustments, k As Double, result As ImageAdjustments)
            Dim a = (Kelvin:=before.WhiteBalanceKelvin, Tint:=before.WhiteBalanceKelvinTint)
            Dim b = (Kelvin:=after.WhiteBalanceKelvin, Tint:=after.WhiteBalanceKelvinTint)
            If k = 0.0 OrElse k = 1.0 OrElse (a.Kelvin = b.Kelvin AndAlso a.Tint = b.Tint) Then
                Dim source = If(k = 0.0, a, b)
                result.WhiteBalanceKelvin = source.Kelvin
                result.WhiteBalanceKelvinTint = source.Tint
                Return
            End If
            If Not HasKelvin(before) AndAlso Not HasKelvin(after) Then
                result.WhiteBalanceKelvin = 0.0
                result.WhiteBalanceKelvinTint = ClampTint(a.Tint + (b.Tint - a.Tint) * k)
                Return
            End If
            a = ClaimedPair(before)
            b = ClaimedPair(after)
            Dim miredA = 1000000.0 / a.Kelvin, miredB = 1000000.0 / b.Kelvin
            Dim mired = miredA + (miredB - miredA) * k
            mired = Math.Max(1000000.0 / WhiteBalanceAdaptation.MaxKelvin,
                             Math.Min(1000000.0 / WhiteBalanceAdaptation.MinKelvin, mired))
            result.WhiteBalanceKelvin = 1000000.0 / mired
            result.WhiteBalanceKelvinTint = ClampTint(a.Tint + (b.Tint - a.Tint) * k)
        End Sub

        ''' <summary>Der Farbton einer Zone der Farbabstufung. Ohne Saettigung sagt er nichts, dann gilt
        ''' der des anderen Stands; sonst der kuerzere Weg im Farbkreis. Ueber 1 bleibt der Farbton des
        ''' Presets, dort waechst nur die Saettigung.</summary>
        Friend Shared Function GradeHue(hueBefore As Single, saturationBefore As Single,
                                        hueAfter As Single, saturationAfter As Single, k As Double) As Single
            If k = 0.0 Then Return hueBefore
            If k = 1.0 OrElse hueBefore = hueAfter Then Return hueAfter
            If saturationAfter <= 0.0F AndAlso saturationBefore > 0.0F Then Return hueBefore
            If saturationBefore <= 0.0F OrElse k > 1.0 Then Return hueAfter
            Dim turn = (CDbl(hueAfter) - hueBefore) Mod 360.0
            If turn > 180.0 Then turn -= 360.0
            If turn < -180.0 Then turn += 360.0
            Dim hue = (hueBefore + turn * k) Mod 360.0
            Return CSng(If(hue < 0.0, hue + 360.0, hue))
        End Function

        ''' <summary>Dieselbe Schwelle wie ImageProcessor.ClaimedWhitePointOf.</summary>
        Private Shared Function HasKelvin(adj As ImageAdjustments) As Boolean
            Return adj.WhiteBalanceKelvin >= 1000.0
        End Function

        Private Shared Function ClaimedPair(adj As ImageAdjustments) As (Kelvin As Double, Tint As Double)
            If HasKelvin(adj) Then Return (adj.WhiteBalanceKelvin, adj.WhiteBalanceKelvinTint)
            Dim point = ImageProcessor.ClaimedWhitePointOf(adj)
            Dim kelvin = WhiteBalanceAdaptation.KelvinOf(point)
            Return (kelvin, WhiteBalanceAdaptation.TintPointsOf(point, kelvin))
        End Function

        Private Shared Function ClampTint(tint As Double) As Double
            Return Math.Max(-TintLimit, Math.Min(TintLimit, tint))
        End Function
    End Class
End Namespace
