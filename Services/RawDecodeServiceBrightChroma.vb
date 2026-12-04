Imports System

Namespace Services

    ' Buntheit heller Flaechen in der Tonstufe in ProPhoto: Messschalter, ab Werk ohne Wirkung.
    ' Die Schulter der RAW-Stufe laeuft nach der RGBTone-Regel auf dem hellsten UND dem dunkelsten
    ' Kanal. Sie staucht den hellsten staerker als den dunkelsten und nimmt hellen Flaechen damit
    ' Farbe, zusaetzlich zur ACR3-Kurve. Die Schalter hier messen, wie viel das ausmacht.

    Partial Public Class RawDecodeService

        ''' <summary>MESSSCHALTER, ab Werk 0 (aus): Anteil in Prozent, mit dem der dunkelste Kanal
        ''' die Schulter nicht selbst durchlaeuft, sondern um denselben Faktor gestaucht wird wie der
        ''' hellste (<see cref="SharedShoulderLow"/>). Der hellste Kanal und damit die Helligkeit
        ''' bleiben, nur der Abstand der Kanaele, also die Buntheit, wird groesser. 100 ganz, 0 wie
        ''' ab Werk. Nur der Weg in ProPhoto (WideToneStage). Gesetzt per Reflexion (Reglereichung
        ''' REGLER_SCHALTER, Einzelbild EINZELBILD_SCHALTER).</summary>
        Friend Shared ShoulderChromaPercent As Integer = 0

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="ShoulderChromaPercent"/>: das Knie in
        ''' Promille, bis zu dem der gemeinsame Faktor gilt. 0 (ab Werk) nimmt das Knie der Stellung.
        ''' Mit 450 (dem Knie ohne abgesenkte Lichter) bekommt der dunkelste Kanal den gemeinsamen
        ''' Faktor nur fuer die Stauchung bis zu diesem Knie; was abgesenkte Lichter an Schulter
        ''' dazulegen, laeuft wie ab Werk kanalweise.</summary>
        Friend Shared ShoulderChromaKneePermille As Integer = 0

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="ShoulderChromaPercent"/>, ab Werk 0: 1
        ''' nimmt den Anteil zusaetzlich mal die Absenkung der Lichter, abgelesen am Knie (0 beim Knie
        ''' ohne abgesenkte Lichter, 1 bei Lichter -100). Ohne abgesenkte Lichter wirkt der Schalter
        ''' dann nicht.</summary>
        Friend Shared ShoulderChromaByLowering As Integer = 0

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="ShoulderChromaPercent"/>, ab Werk 0: ab
        ''' dieser Stelle der Rampe (Promille, hellster Kanal ohne Schulter) blendet der Anteil weich
        ''' ein, voll bei 1. 0 ohne diese Grenze.</summary>
        Friend Shared ShoulderChromaGatePermille As Integer = 0

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="ShoulderChromaPercent"/>, ab Werk 0: 1
        ''' haelt die Helligkeit (Y in linearem ProPhoto) des Punkts wie ab Werk; alle drei Kanaele
        ''' werden dafuer mit demselben Faktor skaliert, es aendert sich nur die Buntheit.</summary>
        Friend Shared ShoulderChromaKeepLuminance As Integer = 0

        ''' <summary>Haelt die Helligkeit des Punkts nach <see cref="SharedShoulderLow"/> wie ab Werk
        ''' (<see cref="ShoulderChromaKeepLuminance"/>). <paramref name="tlOwn"/> ist der dunkelste Kanal
        ''' ab Werk, die q-Werte sind die neuen.</summary>
        Private Shared Sub KeepShoulderLuminance(ByRef qr As Single, ByRef qg As Single, ByRef qb As Single,
                                                 pr As Single, pg As Single, pb As Single,
                                                 hi As Single, lo As Single, th As Single, tlOwn As Single)
            Dim k = (th - tlOwn) / (hi - lo)
            Dim y0 = 0.2880402F * (tlOwn + (pr - lo) * k) + 0.7118741F * (tlOwn + (pg - lo) * k) + 0.0000857F * (tlOwn + (pb - lo) * k)
            Dim y1 = 0.2880402F * qr + 0.7118741F * qg + 0.0000857F * qb
            If y1 <= 0.0000001F Then Return
            Dim f = y0 / y1
            qr *= f : qg *= f : qb *= f
        End Sub

        ''' <summary>Der dunkelste Kanal nach Rampe, Schulter und ACR3-Kurve, wenn er um den Faktor des
        ''' hellsten gestaucht wird statt selbst durch die Schulter zu laufen. <paramref name="tl"/>
        ''' ist der Wert ab Werk; unter dem Knie und im Fuss bleibt er.</summary>
        Private Shared Function SharedShoulderLow(ByRef beyond As ToneBeyond, hi As Single, lo As Single, tl As Single) As Single
            If beyond.Knee >= 1.0 OrElse beyond.Knee = LinearToneKnee Then Return tl
            Dim vh = (hi - beyond.Black) * beyond.Slope
            If vh <= beyond.Knee Then Return tl
            Dim vl = (lo - beyond.Black) * beyond.Slope
            If vl <= 0.0 Then Return tl
            Dim weight = ShoulderChromaPercent / 100.0
            If ShoulderChromaByLowering <> 0 Then
                weight *= Math.Max(0.0, Math.Min(1.0, (HighlightRecoveryKnee - beyond.Knee) / (HighlightRecoveryKnee - HighlightKneeAtFullLowering)))
            End If
            If ShoulderChromaGatePermille > 0 Then
                Dim t = Math.Max(0.0, Math.Min(1.0, (vh - ShoulderChromaGatePermille / 1000.0) / Math.Max(0.001, 1.0 - ShoulderChromaGatePermille / 1000.0)))
                weight *= t * t * (3.0 - 2.0 * t)
            End If
            If weight <= 0.0 Then Return tl
            Dim gain = ShoulderAt(vh, beyond.Knee) / vh
            Dim lowValue As Double
            If ShoulderChromaKneePermille > 0 AndAlso ShoulderChromaKneePermille / 1000.0 > beyond.Knee Then
                ' Nur der Anteil der Schulter bis zum Knie ohne abgesenkte Lichter gemeinsam; der
                ' Rest, den das tiefere Knie dazulegt, kanalweise wie ab Werk.
                ' Zerlegt: Schulter(v, Knie) = Schulter(v, k0) mal Rest(v). Der erste Teil gemeinsam
                ' nach dem hellsten Kanal, der Rest am dunkelsten Kanal selbst.
                Dim k0 = ShoulderChromaKneePermille / 1000.0
                If vh <= k0 Then Return tl
                Dim gain0 = ShoulderAt(vh, k0) / vh
                Dim lowRest = ShoulderAt(vl, beyond.Knee) / Math.Max(1.0E-9, ShoulderAt(vl, k0))
                lowValue = vl * gain0 * lowRest
            Else
                lowValue = vl * gain
            End If
            Dim jointLow = CSng(Math.Max(0.0, Math.Min(1.0, Acr3CurveAt(lowValue))))
            If weight >= 1.0 Then Return jointLow
            Return CSng(tl + (jointLow - tl) * weight)
        End Function

    End Class

End Namespace
