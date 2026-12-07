Imports System

Namespace Services

    ''' <summary>Schwarz nach unten in der Fassung 1 (ImageAdjustments.BlacksShapeVersion). ALLE Werte
    ''' dieser Fassung stehen hier als feste Zahlen, nicht in der Kurvendatei: eine spaetere Neueichung
    ''' der Datei soll gespeicherte Bearbeitungen nicht still veraendern. Eine neue Eichung heisst eine
    ''' neue Fassung. Schwarz ueber 0 gehoert nicht zur Fassung und rechnet weiter aus der Kurvendatei.
    '''
    ''' Gemessen am 2026-12-07 gegen den DNG-Konverter mit Beistelldatei (Diagnostics/KontrastSchwarz,
    ''' Kandidat S; Befund in Diagnostics/Reglereichung/ansicht-schwarz/BERICHT.md), 62 Eichbilder und 49
    ''' Bestandsbilder, Schwarz -10, -25, -50, -75, -100. Vier Teile (der vierte, <see cref="ChromaRows"/>,
    ''' die Buntheit bei -100, kam nach dem Einbau dazu, an denselben Bildern gemessen):
    '''   1. Freier Fuss der monotonen Tontabelle (<see cref="FootOutput"/>): die Mindeststeigung hob den
    '''      Fuss, den Schwarz unter 0 legt, und schob den Zuwachs nach oben weiter; -100 blieb deshalb bei
    '''      rund 0,72 der Wirkung, gleich wie stark verstaerkt wurde.
    '''   2. Der Betrag nach der gemessenen Kennlinie (<see cref="ValueKnots"/>): die Referenz waechst im
    '''      Betrag ueberproportional, kleine Betraege wirkten linear geteilt zu stark.
    '''   3. Eigene Verstaerkungen bei -50 und -100 (<see cref="Gain50"/>, <see cref="Gain100"/>).
    ''' Die Kurven bei -50 und -100 sind dieselben wie in der Fassung 0 (Eintrag Blacks der Kurvendatei
    ''' am 2026-12-07), der Hub auf dem Gammawert an 65 Stuetzstellen von 0 bis 1.</summary>
    Friend NotInheritable Class BlacksShapeVersion1

        Private Sub New()
        End Sub

        ''' <summary>Ab diesem Ausgang (Grauwert) gilt in der monotonen Tontabelle die volle
        ''' Mindeststeigung; darunter steigt die geforderte Steigung linear von 0 an. Was unter Schwarz
        ''' faellt, ist Schwarz: die Kurve wird vorher bei 0 geklemmt.</summary>
        Friend Const FootOutput As Double = 0.05

        ''' <summary>Verstaerkung der Kurve bei -50 (Fassung 0: 1,3514 aus der Kurvendatei).</summary>
        Friend Const Gain50 As Double = 1.24

        ''' <summary>Verstaerkung der Kurve bei -100 (Fassung 0: 1,4493 aus der Kurvendatei).</summary>
        Friend Const Gain100 As Double = 1.29

        ''' <summary>Die Kennlinie im Betrag: Reglerbetrag und wirksamer Betrag, dazwischen linear
        ''' (50 wird so zu 46).</summary>
        Friend Shared ReadOnly ValueKnots As Double()() = {
            New Double() {0.0, 0.0},
            New Double() {10.0, 7.0},
            New Double() {25.0, 22.0},
            New Double() {75.0, 70.0},
            New Double() {100.0, 100.0}}

        ''' <summary>Die Buntheit von Schwarz in Fassung 1, aufgebaut wie ImageProcessor.BlacksChroma
        ''' (Zeilen -100, -50, +50, +100; Spalten die vier Helligkeiten vor der Tonstufe). Nur die Zeile
        ''' -100 ist neu: mit dem freien Fuss dunkelt -100 die Mitten staerker ab, und die Buntheit von
        ''' Fassung 0 hob dort zu viel Farbe (L 50 bis 100 1,39 bis 1,43 gegen 1,29 bis 1,32 der
        ''' Referenz). Die oberen zwei Werte sind mal 0,93 und 0,95 genommen, gemessen 2026-12-07
        ''' (KontrastSchwarz/ergebnisse/schwarz-buntheit.txt). Die uebrigen Zeilen gleichen Fassung 0;
        ''' Schwarz ueber 0 gehoert nicht zur Fassung.</summary>
        Friend Shared ReadOnly ChromaRows As Double()() = {
            New Double() {0.536, 1.075, 0.941, 0.991},
            New Double() {1.034, 0.998, 0.993, 1.009},
            New Double() {0.944, 1.046, 1.085, 1.059},
            New Double() {1.03, 1.227, 1.221, 1.147}}

        ''' <summary>Der wirksame Betrag fuer den Reglerbetrag <paramref name="magnitude"/> (0 bis 100).</summary>
        Friend Shared Function EffectiveMagnitude(magnitude As Double) As Double
            Dim knots = ValueKnots
            If magnitude <= knots(0)(0) Then Return knots(0)(1)
            For j = 1 To knots.Length - 1
                If magnitude <= knots(j)(0) Then
                    Dim t = (magnitude - knots(j - 1)(0)) / (knots(j)(0) - knots(j - 1)(0))
                    Return knots(j - 1)(1) + (knots(j)(1) - knots(j - 1)(1)) * t
                End If
            Next
            Return knots(knots.Length - 1)(1)
        End Function

        ''' <summary>Der wirksame Wert von Schwarz unter 0 (negativ), fuer den Regler <paramref name="value"/>.</summary>
        Friend Shared Function EffectiveValue(value As Double) As Double
            If value >= 0.0 Then Return value
            Return Math.Max(-100.0, -EffectiveMagnitude(Math.Min(100.0, -value)))
        End Function

        ''' <summary>Hub von Schwarz unter 0 am Gammawert <paramref name="v"/> fuer den Regler
        ''' <paramref name="value"/> (unter 0): im wirksamen Betrag von 0 bis 50 linear auf die Kurve bei
        ''' -50, dann linear zwischen -50 und -100, wie ToneSliderCurves.Lift.</summary>
        Friend Shared Function Lift(value As Double, v As Double) As Double
            If value >= 0.0 Then Return 0.0
            Dim effective = EffectiveValue(value)
            Dim magnitude = Math.Min(100.0, Math.Abs(effective))
            Dim atHalf = Sample(Down50, v) * Gain50
            If magnitude <= 50.0 Then Return atHalf * magnitude / 50.0
            Return atHalf + (Sample(Down100, v) * Gain100 - atHalf) * (magnitude - 50.0) / 50.0
        End Function

        ''' <summary>Linear auf dem Raster, wie ToneSliderCurves.Sample.</summary>
        Private Shared Function Sample(curve As Double(), v As Double) As Double
            If Not (v > 0.0) Then Return curve(0)
            Dim last = curve.Length - 1
            If v >= 1.0 Then Return curve(last)
            Dim pos = v * last
            Dim i = CInt(Math.Floor(pos))
            Dim t = pos - i
            Return curve(i) + (curve(i + 1) - curve(i)) * t
        End Function

        Private Shared ReadOnly Down50 As Double() = {
            0.0, -0.0125, -0.0242, -0.0367, -0.0492, -0.0594, -0.0659, -0.0693, -0.0699, -0.0691, -0.0677, -0.0665, -0.0649,
            -0.063, -0.061, -0.0587, -0.0565, -0.0543, -0.0522, -0.0501, -0.0482, -0.0463, -0.0445, -0.0428, -0.0413, -0.0399,
            -0.0386, -0.0374, -0.0361, -0.0349, -0.0335, -0.0321, -0.0309, -0.0296, -0.0284, -0.0272, -0.0259, -0.0247, -0.0234,
            -0.0222, -0.0209, -0.0198, -0.0186, -0.0174, -0.0163, -0.0151, -0.0139, -0.0127, -0.0116, -0.0106, -0.0096, -0.0086,
            -0.0077, -0.0068, -0.0059, -0.0051, -0.0045, -0.0039, -0.0032, -0.0025, -0.0021, -0.0016, -0.0011, -0.0008, 0.0}

        Private Shared ReadOnly Down100 As Double() = {
            0.0, -0.0125, -0.0242, -0.0367, -0.0492, -0.0617, -0.0742, -0.0867, -0.0992, -0.1117, -0.1242, -0.1367, -0.1492,
            -0.1601, -0.1675, -0.1717, -0.1731, -0.1724, -0.1699, -0.1668, -0.163, -0.1589, -0.1542, -0.1495, -0.1446, -0.1396,
            -0.1348, -0.13, -0.1255, -0.1214, -0.1175, -0.1134, -0.1098, -0.1057, -0.1016, -0.0975, -0.0933, -0.0888, -0.0845,
            -0.0801, -0.0756, -0.0713, -0.0671, -0.0629, -0.0588, -0.0545, -0.0503, -0.0461, -0.0419, -0.0379, -0.0341, -0.0306,
            -0.0272, -0.0241, -0.0211, -0.0182, -0.0157, -0.0132, -0.0109, -0.0086, -0.0067, -0.0051, -0.0034, -0.0022, 0.0}

    End Class

End Namespace
