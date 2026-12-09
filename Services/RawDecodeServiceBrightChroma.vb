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

        ''' <summary>MESSSCHALTER, ab Werk 0: ab dieser Stelle der Rampe (Promille, hellster Kanal ohne
        ''' Schulter) nimmt die gemeinsame Schulter weich wieder ab, ganz bei einer halben Einheit
        ''' darueber. Gilt fuer die Schalter oben und fuer die Fassung 1, nur wenn gesetzt.</summary>
        Friend Shared ShoulderChromaFadePermille As Integer = 0

        ''' <summary>MESSSCHALTER, ab Werk -1 (die Fassung entscheidet): Anteil in Prozent, mit dem der
        ''' Kanalzug der Fassung 1 die Helligkeit des Punkts haelt (Y nach sRGB aus der Kameramatrix),
        ''' statt <see cref="HighlightColorVersion1.PullKeepLuminancePercent"/>; 100 macht ihn neutraler,
        ''' aber nicht heller, 0 laesst ihn aufhellen wie der Lichterzug.</summary>
        Friend Shared HighlightColorPullKeepLuminance As Integer = -1

        ''' Der Anteil, mit dem der Kanalzug die Helligkeit haelt: der Messschalter, sonst die Fassung.
        Private Shared Function PullKeepPercent() As Integer
            Return If(HighlightColorPullKeepLuminance >= 0, HighlightColorPullKeepLuminance, HighlightColorVersion1.PullKeepLuminancePercent)
        End Function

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
            Return JointShoulderLow(beyond, hi, lo, tl, ShoulderChromaPercent, ShoulderChromaKneePermille,
                                    ShoulderChromaByLowering <> 0, ShoulderChromaGatePermille)
        End Function

        ''' <summary>Die Rechnung hinter <see cref="SharedShoulderLow"/> und der Fassung 1 der Farbe
        ''' heller Flaechen, mit ausdruecklichen Werten: Anteil in Prozent, Knie in Promille (0 das
        ''' Knie der Stellung), mal der Absenkung der Lichter oder nicht, Grenze in Promille (0 ohne).</summary>
        Private Shared Function JointShoulderLow(ByRef beyond As ToneBeyond, hi As Single, lo As Single, tl As Single,
                                                 percent As Integer, kneePermille As Integer,
                                                 byLowering As Boolean, gatePermille As Integer) As Single
            If beyond.Knee >= 1.0 OrElse beyond.Knee = LinearToneKnee Then Return tl
            Dim vh = (hi - beyond.Black) * beyond.Slope
            If vh <= beyond.Knee Then Return tl
            Dim vl = (lo - beyond.Black) * beyond.Slope
            If vl <= 0.0 Then Return tl
            Dim weight = percent / 100.0
            If byLowering Then
                weight *= Math.Max(0.0, Math.Min(1.0, (HighlightRecoveryKnee - beyond.Knee) / (HighlightRecoveryKnee - HighlightKneeAtFullLowering)))
            End If
            If gatePermille > 0 Then
                Dim t = Math.Max(0.0, Math.Min(1.0, (vh - gatePermille / 1000.0) / Math.Max(0.001, 1.0 - gatePermille / 1000.0)))
                weight *= t * t * (3.0 - 2.0 * t)
            End If
            If ShoulderChromaFadePermille > 0 Then
                ' Messschalter: ueber dieser Stelle der Rampe weich zurueck, ganz bei einer halben Einheit darueber.
                Dim t = Math.Max(0.0, Math.Min(1.0, (vh - ShoulderChromaFadePermille / 1000.0) / 0.5))
                weight *= 1.0 - t * t * (3.0 - 2.0 * t)
            End If
            If weight <= 0.0 Then Return tl
            Dim gain = ShoulderAt(vh, beyond.Knee) / vh
            Dim lowValue As Double
            If kneePermille > 0 AndAlso kneePermille / 1000.0 > beyond.Knee Then
                ' Nur der Anteil der Schulter bis zum Knie ohne abgesenkte Lichter gemeinsam; der
                ' Rest, den das tiefere Knie dazulegt, kanalweise wie ab Werk.
                ' Zerlegt: Schulter(v, Knie) = Schulter(v, k0) mal Rest(v). Der erste Teil gemeinsam
                ' nach dem hellsten Kanal, der Rest am dunkelsten Kanal selbst.
                Dim k0 = kneePermille / 1000.0
                If vh <= k0 Then Return tl
                Dim gain0 = ShoulderAt(vh, k0) / vh
                Dim lowRest = ShoulderAt(vl, beyond.Knee) / Math.Max(1.0E-9, ShoulderAt(vl, k0))
                lowValue = vl * gain0 * lowRest
            Else
                lowValue = vl * gain
            End If
            Dim jointLow = CSng(Math.Max(0.0, Math.Min(1.0, If(beyond.Curve Is Nothing, Acr3CurveAt(lowValue), CurveTableAt(beyond.Curve, lowValue)))))
            If weight >= 1.0 Then Return jointLow
            Return CSng(tl + (jointLow - tl) * weight)
        End Function

        ''' <summary>Die Fassung der Farbe heller Flaechen, die eine Wahl traegt; ohne Wahl die
        ''' aktuelle, wie bei einer Datei ohne Rezept.</summary>
        Friend Shared Function HighlightColorVersionOf(choice As LensDataService.Wahl) As Integer
            Return If(choice Is Nothing, ImageAdjustments.CurrentHighlightColorVersion, choice.HighlightColorVersion)
        End Function

        ''' <summary>Der Auftrag fuer das Umsetzen zu einer Fassung, mit den Klemmgrenzen aus
        ''' <paramref name="clip"/>; Nothing fuer die Fassung 0.</summary>
        Private Shared Function BrightColorFor(version As Integer, clip As Double()) As BrightColorRequest
            If version <= 0 Then Return Nothing
            Return New BrightColorRequest With {.Version = version, .PullClip = clip}
        End Function

        ''' <summary>Was das Umsetzen (<see cref="Convert16Rows"/>) fuer die Fassung der Farbe heller
        ''' Flaechen braucht (ImageAdjustments.HighlightColorVersion): die Fassung und die Klemmgrenze
        ''' je Kanal in 16-Bit-Werten fuer den Kanalzug. Ohne Grenze kein Zug (die Schulter gilt
        ''' trotzdem). Nothing oder Fassung 0: wie bisher.</summary>
        Friend NotInheritable Class BrightColorRequest
            Public Version As Integer
            Public PullClip As Double()
        End Class

        ''' <summary>Der dunkelste Kanal in der Fassung 1 der Farbe heller Flaechen
        ''' (<see cref="HighlightColorVersion1"/>), oder <paramref name="tl"/> ohne sie. Die Messschalter
        ''' der Schulter gehen vor, wenn einer gesetzt ist.</summary>
        Private Shared Function VersionShoulderLow(ByRef beyond As ToneBeyond, hi As Single, lo As Single, tl As Single) As Single
            Return JointShoulderLow(beyond, hi, lo, tl, HighlightColorVersion1.ShoulderPercent,
                                    HighlightColorVersion1.ShoulderKneePermille, HighlightColorVersion1.ShoulderByLowering, 0)
        End Function

        ''' <summary>Die Fassung 1 auf einem fertig getonten Bildpunkt (linear ProPhoto,
        ''' <paramref name="qr"/> bis <paramref name="qb"/>, Fassung 0): der Abstand der Kanaele von
        ''' seiner Helligkeit Y waechst um das Verhaeltnis, das die gemeinsame Schulter dem Abstand von
        ''' hellstem und dunkelstem Kanal gibt ((th - tlJoint) / (th - tlOwn)). Y und der Farbton
        ''' bleiben. Gedeckelt, sobald ein Kanal in sRGB (Matrix <paramref name="sm"/>) 0 oder 1
        ''' erreichte: sonst schnitt die Umrechnung ihn ab, und eine helle, warme Wolke wurde gelb.
        ''' Nie weniger als die Fassung 0.</summary>
        Friend Shared Sub SpreadAroundLuminance(ByRef qr As Single, ByRef qg As Single, ByRef qb As Single,
                                                th As Single, tlOwn As Single, tlJoint As Single, sm As Single())
            Dim spread0 = th - tlOwn
            If spread0 <= 0.0000001F Then Return
            Dim gain = (th - tlJoint) / spread0
            If gain <= 1.0F Then Return
            Dim y = 0.2880402F * qr + 0.7118741F * qg + 0.0000857F * qb
            Dim dr = qr - y, dg = qg - y, db = qb - y
            For c = 0 To 2
                Dim a = y * (sm(3 * c) + sm(3 * c + 1) + sm(3 * c + 2))
                Dim b = sm(3 * c) * dr + sm(3 * c + 1) * dg + sm(3 * c + 2) * db
                If b > 0.0000001F Then
                    gain = Math.Min(gain, (1.0F - a) / b)
                ElseIf b < -0.0000001F Then
                    gain = Math.Min(gain, (0.0F - a) / b)
                End If
            Next
            If gain <= 1.0F Then Return
            qr = y + gain * dr : qg = y + gain * dg : qb = y + gain * db
        End Sub

        ''' <summary>Der Kanalzug der Fassung 1 auf einem Bildpunkt im weissabgeglichenen Kameraraum,
        ''' <paramref name="ir"/> bis <paramref name="ib"/> die Kehrwerte der Klemmgrenzen. Dieselbe
        ''' Regel wie der Messschalter <see cref="HighlightPullRule"/>, mit den Werten der Fassung.</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Private Shared Sub VersionPullPixel(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                            ir As Single, ig As Single, ib As Single,
                                            Optional luminance As Single() = Nothing)
            Dim sr = r * ir, sg = g * ig, sb = b * ib
            Const floor = HighlightColorVersion1.PullFloor
            If sr <= floor AndAlso sg <= floor AndAlso sb <= floor Then Return
            Dim y0 = If(luminance Is Nothing, 0.0F, luminance(0) * r + luminance(1) * g + luminance(2) * b)
            PullHighlightPixelWith(r, g, b, sr, sg, sb, floor, HighlightColorVersion1.PullStrength)
            If luminance IsNot Nothing Then
                ' Ein Teil der Aufhellung durch den Zug wird zurueckgenommen (PullKeepPercent).
                Dim y1 = luminance(0) * r + luminance(1) * g + luminance(2) * b
                If y1 > 0.0F Then
                    Dim f = 1.0F + (y0 / y1 - 1.0F) * (PullKeepPercent() / 100.0F)
                    r *= f : g *= f : b *= f
                End If
            End If
        End Sub

        ''' <summary>Fuer das Halten der Helligkeit beim Kanalzug (<see cref="PullKeepPercent"/>): die Gewichte,
        ''' mit denen die Kamerawerte die Helligkeit (Y in linearem sRGB) ergeben, aus der Matrix
        ''' <paramref name="pm"/> (Kamera nach sRGB); sonst Nothing.</summary>
        Private Shared Function PullLuminanceWeights(pm As Single()) As Single()
            If PullKeepPercent() <= 0 Then Return Nothing
            Return {0.2126F * pm(0) + 0.7152F * pm(3) + 0.0722F * pm(6),
                    0.2126F * pm(1) + 0.7152F * pm(4) + 0.0722F * pm(7),
                    0.2126F * pm(2) + 0.7152F * pm(5) + 0.0722F * pm(8)}
        End Function

        ''' <summary>Die Klemmgrenzen fuer den Kanalzug der Fassung 1: gemessen in den Daten
        ''' (<see cref="MeasureClipLevels"/>), ausgehend von den gerechneten aus den Multiplikatoren,
        ''' wie der Messschalter mit Regel 1. Nothing, wenn keine gerechneten da sind.</summary>
        Private Shared Function VersionPullClip(data As IntPtr, width As Integer, height As Integer, cameraClip As Double()) As Double()
            If cameraClip Is Nothing Then Return Nothing
            Return MeasureClipLevels(data, width, height, cameraClip)
        End Function

    End Class

    ''' <summary>Die Farbe heller Flaechen in der Fassung 1 (ImageAdjustments.HighlightColorVersion).
    ''' ALLE Werte dieser Fassung stehen hier als feste Zahlen; eine neue Eichung heisst eine neue
    ''' Fassung, gespeicherte Bearbeitungen bewegen sich nicht.
    '''
    ''' Zwei Teile, gemessen am 2026-12-04 gegen den DNG-Konverter (Diagnostics/Lichterzug und
    ''' Diagnostics/Hellbunt): der Kanalzug nahe Weiss im weissabgeglichenen Kameraraum (jeder Kanal
    ''' zum Mittel der beiden anderen hinauf, Gewicht ((s - Start) / (1 - Start)) hoch 1,8 seines
    ''' Anteils s an der gemessenen Klemmgrenze, Start 50 %) nimmt das Rosa ausgefressener Flaechen;
    ''' die gemeinsame Schulter unter abgesenkten Lichtern (der dunkelste Kanal bekommt den Teil der
    ''' Schulter bis zum Knie 0,45 als Faktor des hellsten, mal der Absenkung; die Buntheit waechst
    ''' um die Helligkeit, gedeckelt an sRGB)
    ''' nimmt ihnen die Blaesse.</summary>
    Friend NotInheritable Class HighlightColorVersion1

        Private Sub New()
        End Sub

        ''' Startpunkt des Kanalzugs als Anteil der Klemmgrenze.
        Friend Const PullFloor As Single = 0.5F
        ''' Gewicht des Kanalzugs in Prozent.
        Friend Const PullStrength As Integer = 100
        ''' Anteil in Prozent, mit dem der Kanalzug die Helligkeit des Punkts haelt: ganz aufgehellt
        ''' wurden teilweise geklemmte Flaechen oefter reinweiss als bei der Referenz (29 ausgefressene
        ''' Bilder: 25,9 statt 24,3 %), mit 25 % 23,3, mit 12 % 25,1.
        Friend Const PullKeepLuminancePercent As Integer = 25
        ''' Anteil der gemeinsamen Schulter in Prozent.
        Friend Const ShoulderPercent As Integer = 100
        ''' Knie in Promille, bis zu dem die Schulter gemeinsam gilt.
        Friend Const ShoulderKneePermille As Integer = 450
        ''' Nur mit abgesenkten Lichtern, nach ihrer Absenkung.
        Friend Const ShoulderByLowering As Boolean = True
        ''' Die Buntheit waechst um die Helligkeit herum (Y in linearem ProPhoto bleibt), gedeckelt an
        ''' der Grenze von sRGB (<see cref="RawDecodeService.SpreadAroundLuminance"/>).
        Friend Const ShoulderAroundLuminance As Boolean = True

    End Class

End Namespace
