Imports System

Namespace Services

    ''' <summary>Die Belichtung an fertigen Bildern in der Fassung 1 (ImageAdjustments.ExposureShapeVersion).
    ''' ALLE Werte dieser Fassung stehen hier als feste Zahlen: eine Neueichung ist eine neue Fassung.
    '''
    ''' Die Belichtung ist eine Verschiebung entlang einer festen Kurve T: Ausgabe =
    ''' T(2^Blenden * T^-1(Eingabe)). Getragen wird T als u = log2 T^-1 je Tonwertstufe
    ''' (<see cref="LevelU"/>, 256 Werte, Gammawert 0..255): eine Stellung schiebt u um die Blenden, zwei
    ''' Stellungen hintereinander sind ihre Summe. Damit ist sie durch Bau monoton in Eingabe und
    ''' Belichtung, und Weiss bleibt bei jeder positiven Stellung Weiss. Die oberen 25 Stufen tragen rund
    ''' drei Blenden (die Schulter), die Mitten hebt sie staerker als ein Faktor im Linearlicht.
    '''
    ''' Gemessen am 2026-12-21 an 21 fertigen Bildern (JPEG, Vorschauen, zwei TIFF mit 16 Bit) gegen das
    ''' Referenzprogramm an der DNG-Huelle eines JPEG, Stellungen -1 bis +3 (Diagnostics/Schulterreferenz,
    ''' Spalte u_c von tabelle-u.tsv, Vorschlag C). Unter Stufe 8 traegt die Anpassung nicht (keine
    ''' Bildpunkte): dort die sRGB-Linearisierung mit dem Abstand von Stufe 8, Stufe 0 weit unten, damit
    ''' die Tabelle streng steigt.
    '''
    ''' Je Kanal ergibt die Kurve die Tabelle der Tonwertkurve (ImageProcessor.BuildPointOpScalarTable);
    ''' angewandt wird sie farbtonerhaltend nach der RGBTone-Regel (PointOpChain.ToneBeforeByExtremes).</summary>
    Friend NotInheritable Class ExposureShapeVersion1

        Private Sub New()
        End Sub

        ''' <summary>u = log2 T^-1 an den Tonwertstufen 0 bis 255, streng steigend. Linear dazwischen.</summary>
        Friend Shared ReadOnly LevelU As Double() = {
            -30.00000, -10.42547, -9.42547, -8.84051, -8.42547, -8.10354, -7.84051, -7.61812,
            -7.42547, -7.28323, -7.14099, -6.99875, -6.85651, -6.71427, -6.57203, -6.42979,
            -6.28755, -6.20092, -6.11430, -6.02767, -5.94104, -5.85441, -5.76779, -5.68116,
            -5.59453, -5.52890, -5.46327, -5.39763, -5.33200, -5.26637, -5.20074, -5.13510,
            -5.06947, -5.02443, -4.97939, -4.93436, -4.88932, -4.84428, -4.79924, -4.75420,
            -4.70917, -4.66413, -4.61909, -4.57405, -4.52901, -4.48398, -4.43894, -4.39390,
            -4.34886, -4.31476, -4.28066, -4.24656, -4.21246, -4.17836, -4.14426, -4.11016,
            -4.07606, -4.04196, -4.00786, -3.97376, -3.93966, -3.90556, -3.87146, -3.83736,
            -3.80326, -3.77374, -3.74423, -3.71471, -3.68520, -3.65568, -3.62617, -3.59665,
            -3.56714, -3.53763, -3.50811, -3.47860, -3.44908, -3.41957, -3.39005, -3.36054,
            -3.33102, -3.30597, -3.28091, -3.25585, -3.23079, -3.20573, -3.18067, -3.15561,
            -3.13056, -3.10550, -3.08044, -3.05538, -3.03032, -3.00526, -2.98020, -2.95515,
            -2.93009, -2.90846, -2.88684, -2.86521, -2.84359, -2.82196, -2.80034, -2.77871,
            -2.75709, -2.73546, -2.71383, -2.69221, -2.67058, -2.64896, -2.62733, -2.60571,
            -2.58408, -2.56417, -2.54427, -2.52436, -2.50445, -2.48454, -2.46463, -2.44472,
            -2.42481, -2.40490, -2.38499, -2.36508, -2.34518, -2.32527, -2.30536, -2.28545,
            -2.26554, -2.24705, -2.22856, -2.21008, -2.19159, -2.17310, -2.15461, -2.13612,
            -2.11763, -2.09915, -2.08066, -2.06217, -2.04368, -2.02519, -2.00671, -1.98822,
            -1.96973, -1.95121, -1.93269, -1.91418, -1.89566, -1.87714, -1.85862, -1.84011,
            -1.82159, -1.80307, -1.78455, -1.76604, -1.74752, -1.72900, -1.71048, -1.69197,
            -1.67345, -1.65394, -1.63444, -1.61493, -1.59542, -1.57592, -1.55641, -1.53691,
            -1.51740, -1.49789, -1.47839, -1.45888, -1.43937, -1.41987, -1.40036, -1.38086,
            -1.36135, -1.34060, -1.31984, -1.29909, -1.27834, -1.25758, -1.23683, -1.21607,
            -1.19532, -1.17457, -1.15381, -1.13306, -1.11231, -1.09155, -1.07080, -1.05005,
            -1.02929, -1.00595, -0.98260, -0.95925, -0.93591, -0.91256, -0.88922, -0.86587,
            -0.84252, -0.81918, -0.79583, -0.77248, -0.74914, -0.72240, -0.69567, -0.66894,
            -0.64220, -0.61547, -0.58873, -0.56200, -0.53526, -0.50853, -0.48179, -0.45506,
            -0.42833, -0.39715, -0.36597, -0.33480, -0.30362, -0.27244, -0.24126, -0.21009,
            -0.17891, -0.14178, -0.10465, -0.06753, -0.03040, 0.00673, 0.04386, 0.08099,
            0.11812, 0.16488, 0.21164, 0.25841, 0.30517, 0.35193, 0.39869, 0.45775,
            0.51681, 0.57586, 0.63492, 0.69397, 0.77119, 0.84841, 0.89357, 0.98520,
            1.07544, 1.18790, 1.31624, 1.47333, 1.67346, 1.88753, 2.25070, 2.95722
        }

        ''' <summary>Ausgabe zur Eingabe <paramref name="x"/> (Gammawert 0..1) bei
        ''' <paramref name="stops"/> Blenden: die Stelle, deren u um die Blenden hoeher liegt (u
        ''' zwischen den Stufen linear, die Umkehrung ebenso); ueber u(255) Weiss, unter u(0) Schwarz.</summary>
        Friend Shared Function Shift(x As Double, stops As Double) As Double
            Dim u = LevelU
            Dim p = Math.Max(0.0, Math.Min(1.0, x)) * 255.0
            Dim i = Math.Min(254, CInt(Math.Floor(p)))
            Dim target = u(i) + (u(i + 1) - u(i)) * (p - i) + stops
            If target >= u(255) Then Return 1.0
            If target <= u(0) Then Return 0.0
            Dim lo = 0, hi = 255
            While hi - lo > 1
                Dim middle = (lo + hi) \ 2
                If u(middle) <= target Then lo = middle Else hi = middle
            End While
            Return (lo + (target - u(lo)) / (u(hi) - u(lo))) / 255.0
        End Function

        ''' <summary>u = log2 T^-1 zur Eingabe <paramref name="x"/> (Gammawert 0..1), zwischen den Stufen
        ''' linear wie in <see cref="Shift"/>. Der Abstand zweier Werte ist die Zahl der Blenden, die den
        ''' einen auf den anderen schiebt (die Automatik waehlt so ihre Belichtung).</summary>
        Friend Shared Function UAt(x As Double) As Double
            Dim u = LevelU
            Dim p = Math.Max(0.0, Math.Min(1.0, x)) * 255.0
            Dim i = Math.Min(254, CInt(Math.Floor(p)))
            Return u(i) + (u(i + 1) - u(i)) * (p - i)
        End Function
    End Class

End Namespace
