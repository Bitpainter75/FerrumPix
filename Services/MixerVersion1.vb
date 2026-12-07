Imports System

Namespace Services

    ''' <summary>Der Farbmischer (HSL-Baender) in der Fassung 1 (ImageAdjustments.MixerVersion). ALLE
    ''' Werte dieser Fassung stehen hier als feste Zahlen: eine spaetere Neueichung soll gespeicherte
    ''' Bearbeitungen nicht still veraendern. Eine neue Eichung heisst eine neue Fassung.
    '''
    ''' Gemessen am 2026-12-07 gegen den DNG-Konverter mit Beistelldatei, Stellungen +60 und -60 je
    ''' Band und Teil, 57 Eichbilder und 25 Gegenproben (Diagnostics/Farbmischer, Kandidat k4; Befund in
    ''' Diagnostics/Reglereichung/ansicht-farbmischer/BERICHT.md). Drei Teile, alle nur in dieser
    ''' Fassung:
    '''   1. Das Tor der Bandluminanz (<see cref="LuminanceGate"/>): linear in der Buntheit bis
    '''      <see cref="GateChromaFull"/>, mal (L / 0,5) hoch <see cref="GateLumExponent"/>, dieser
    '''      Faktor hoechstens 1. Fassung 0 nimmt unter L 0,5 das S-Tor mal einem dunklen C-Tor und
    '''      darueber das C-Tor, beide als smoothstep bis 0,1; an L 0,5 springt die Wirkung, und fast
    '''      graue Flaechen bekamen schon viel von der Bandluminanz ab.
    '''   2. Die Staerken der Bandluminanz je Band und Richtung (<see cref="LuminanceUp"/>,
    '''      <see cref="LuminanceDown"/>), geeicht nur an Bildpunkten, an denen das Tor voll offen ist.
    '''      Aqua und Magenta nach oben sind von Hand gesetzt (siehe dort).
    '''   3. Der Uebergang Aqua/Blau (<see cref="AquaBlueWeights"/>) fuer Farbton, Saettigung und
    '''      Luminanz: Aqua faellt linear bis zum Anker Blau, Blau steigt als smoothstep zwischen einem
    '''      Viertel und 0,95 des Wegs. Fassung 0 blendet beide als smoothstep von Anker zu Anker.
    ''' Das Tor fuer Farbton und Saettigung, die Bandlage und die Staerken der Saettigung sind in beiden
    ''' Fassungen gleich.</summary>
    Friend NotInheritable Class MixerVersion1

        Private Sub New()
        End Sub

        ''' <summary>Buntheit (Chroma im HSL von sRGB), ab der das Tor der Bandluminanz voll oeffnet;
        ''' darunter linear (Fassung 0: smoothstep bis 0,1).</summary>
        Friend Const GateChromaFull As Double = 0.25

        ''' <summary>Hochzahl der Helligkeit im Tor der Bandluminanz: der Faktor (L / 0,5) hoch diese
        ''' Zahl, hoechstens 1. Ueber L 0,5 also kein Zuschlag und kein Sprung.</summary>
        Friend Const GateLumExponent As Double = 0.75

        ''' <summary>Ende des Aqua-Anteils im Uebergang Aqua/Blau, in Bandschritten ab Aqua (1 ist der
        ''' Anker Blau).</summary>
        Friend Const AquaEnd As Double = 1.0

        ''' <summary>Anfang und Ende des smoothstep, mit dem Blau zwischen Aqua und Blau steigt, in
        ''' Bandschritten ab Aqua.</summary>
        Friend Const BlueRiseFrom As Double = 0.25
        Friend Const BlueRiseTo As Double = 0.95

        ''' <summary>Staerke der Bandluminanz nach OBEN je Band (Rot, Orange, Gelb, Gruen, Aqua, Blau,
        ''' Lila, Magenta), als Faktor auf den Reglerwert. Rot bis Gruen, Blau und Lila geeicht (Blau
        ''' und Lila an der Grenze 1). Aqua 0,55: an den voll offenen Bildpunkten wirkt die Referenz
        ''' dort zu schwach fuer eine Eichung, der Rest des Fehlers ist die Bandlage, nicht die
        ''' Staerke. Magenta 0,57 wie in Fassung 0: in der Auswertung hat es keine Stellung mit genug
        ''' Wirkung der Referenz. Fassung 0: 0,585 0,614 0,509 0,488 0,34 0,698 0,741 0,57.</summary>
        Friend Shared ReadOnly LuminanceUp As Single() = {0.687F, 0.788F, 0.803F, 0.764F, 0.55F, 1.0F, 1.0F, 0.57F}

        ''' <summary>Staerke der Bandluminanz nach UNTEN je Band, wie <see cref="LuminanceUp"/>. Aqua
        ''' 0,334 von Hand aus demselben Grund. Fassung 0: 0,359 0,316 0,289 0,35 0,15 0,369 0,354
        ''' 0,15.</summary>
        Friend Shared ReadOnly LuminanceDown As Single() = {0.378F, 0.41F, 0.44F, 0.491F, 0.334F, 0.487F, 0.431F, 0.3F}

        ''' <summary>Das Gewicht der Bandluminanz an der Fuehrungsfarbe mit HSL-Saettigung
        ''' <paramref name="gateSat"/> und HSL-Helligkeit <paramref name="gateLum"/>: linear in der
        ''' Buntheit bis <see cref="GateChromaFull"/>, mal min(1, (L / 0,5) hoch
        ''' <see cref="GateLumExponent"/>). Stetig auf jeder Helligkeit; der Shader der Punktkette
        ''' rechnet dieselbe Formel.</summary>
        Friend Shared Function LuminanceGate(gateSat As Double, gateLum As Double) As Double
            Dim chromaC = gateSat * (1.0 - Math.Abs(2.0 * gateLum - 1.0))
            Return Math.Min(1.0, chromaC / GateChromaFull) * Math.Min(1.0, Math.Pow(Math.Max(0.0, gateLum) / 0.5, GateLumExponent))
        End Function

        ''' <summary>Gewichte von Aqua und Blau an der Bandlage <paramref name="h"/> (Anker des
        ''' Mischers, Grad: Aqua 180, Blau 225, Lila 270). False ausserhalb von Aqua bis Lila; dort
        ''' gilt die Ueberblendung von Anker zu Anker. t in Bandschritten ab Aqua: Aqua faellt linear
        ''' von 1 auf 0 bei <see cref="AquaEnd"/>, Blau steigt zwischen Aqua und Blau als smoothstep
        ''' von <see cref="BlueRiseFrom"/> bis <see cref="BlueRiseTo"/> und faellt zwischen Blau und
        ''' Lila wie in Fassung 0.</summary>
        Friend Shared Function AquaBlueWeights(h As Double, ByRef aqua As Double, ByRef blue As Double) As Boolean
            If h < 180.0 OrElse h >= 270.0 Then Return False
            Dim t = (h - 180.0) / 45.0
            aqua = Math.Max(0.0, 1.0 - t / AquaEnd)
            If t < 1.0 Then
                Dim x = Math.Min(1.0, Math.Max(0.0, (t - BlueRiseFrom) / Math.Max(0.000001, BlueRiseTo - BlueRiseFrom)))
                blue = x * x * (3.0 - 2.0 * x)
            Else
                Dim s = t - 1.0
                blue = 1.0 - s * s * (3.0 - 2.0 * s)
            End If
            Return True
        End Function

    End Class

End Namespace
