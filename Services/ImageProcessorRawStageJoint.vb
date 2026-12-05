Imports System

Namespace Services

    ' Der Vorgriff auf den Neuaufbau aus der RAW-Stufe in der Fassung 1 der Farbe heller Flaechen
    ' (ImageAdjustments.HighlightColorVersion, RawDecodeService.HighlightColorVersion1). Unter
    ' abgesenkten Lichtern laeuft die Schulter dort fuer den dunkelsten Kanal gemeinsam mit dem
    ' hellsten: der dunkelste Kanal ist Kurve(v_tief * Rest(v_tief) * Faktor(v_hoch)), mit
    ' Faktor(v) = Schulter(v, 0,45) / v und Rest(v) = Schulter(v, Knie) / Schulter(v, 0,45). Beide
    ' Teile haengen je an EINEM Kanal und gehen deshalb in eine Tabelle ueber dem Gammawert, wie die
    ' Tabelle des Vorgriffs selbst; die Kurve ist eine dritte. Der Shader rechnet dasselbe aus
    ' denselben Tabellen (rawTonePro).
    '
    ' Der Vorgriff kehrt den dunkelsten Kanal des Quellbilds kanalweise um; das ist genau (bis auf
    ' die Tabellen), solange das Quellbild ohne abgesenkte Lichter entstand, dem ueblichen Fall beim
    ' Ziehen des Reglers. Entstand es schon mit abgesenkten Lichtern, bleibt der Vorgriff bis zum
    ' Neuaufbau bei der Fassung 0 (BuildRawStageJoint).

    Partial Public Class ImageProcessor

        ''' <summary>Die drei Tabellen des Vorgriffs in der Fassung 1 und der Anteil (Absenkung der
        ''' Lichter am Ziel).</summary>
        Friend NotInheritable Class RawStageJoint
            ''' Ueber dem Gammawert eines Kanals: v_tief * Rest(v_tief) an der Rampe des Ziels.
            Public Low As Single()
            ''' Ueber dem Gammawert eines Kanals: Faktor(v_hoch), 1 unter dem Knie 0,45.
            Public Gain As Single()
            ''' Ueber der Stelle der Rampe (0 bis 1): die ACR3-Kurve, linear.
            Public Tone As Single()
            Public Weight As Single
        End Class

        ''' <summary>Die Tabellen fuer den Vorgriff dieses Rezepts, oder Nothing, wenn die Fassung 0
        ''' gilt, die RAW-Stufe nicht in ProPhoto rechnet oder die Lichter am Ziel nicht abgesenkt
        ''' sind. Dieselben Groessen wie <see cref="BuildRawStageToneTable"/>.</summary>
        Private Shared Function BuildRawStageJoint(adj As ImageAdjustments) As RawStageJoint
            If adj Is Nothing OrElse adj.HighlightColorVersion < 1 OrElse Not RawDecodeService.WideToneStage Then Return Nothing
            Dim kneeTo = adj.RawHighlightKnee()
            If kneeTo = RawDecodeService.LinearToneKnee Then Return Nothing
            Dim k0 = HighlightColorVersion1.ShoulderKneePermille / 1000.0
            Dim weight = HighlightColorVersion1.ShoulderPercent / 100.0
            If HighlightColorVersion1.ShoulderByLowering Then
                weight *= Math.Max(0.0, Math.Min(1.0, (RawDecodeService.HighlightRecoveryKnee - kneeTo) /
                                                      (RawDecodeService.HighlightRecoveryKnee - RawDecodeService.HighlightKneeAtFullLowering)))
            End If
            If weight <= 0.0 OrElse kneeTo >= k0 Then Return Nothing
            Dim gain = CSng(Math.Pow(2.0, adj.ChainExposure() / 100.0 * 4.0))
            Dim blackFrom = 0.0, blackTo = 0.0
            Dim share = adj.RampBlackShareInSource
            If share > 0.0 Then
                Dim evFrom = adj.ExposureInSource / ImageAdjustments.ExposurePointsPerStop
                Dim evTo = adj.Exposure / ImageAdjustments.ExposurePointsPerStop
                blackFrom = share * 2.0 ^ (evFrom - Math.Max(evFrom, 0.0))
                blackTo = share * 2.0 ^ (evFrom - Math.Max(evTo, 0.0))
            End If
            Dim kneeFrom = adj.KneeInSource
            ' Entstand das Quellbild schon mit abgesenkten Lichtern, traegt sein dunkelster Kanal die
            ' gemeinsame Schulter bereits; ihn kanalweise umzukehren und noch einmal zu stauchen, saehe
            ' bis zum Neuaufbau zu bunt aus. Dort bleibt der Vorgriff bei der Fassung 0.
            If kneeFrom < k0 Then Return Nothing
            Dim joint = New RawStageJoint With {
                .Low = New Single(PointOpTableSize - 1) {},
                .Gain = New Single(PointOpTableSize - 1) {},
                .Tone = New Single(PointOpTableSize - 1) {},
                .Weight = CSng(weight)}
            For i = 0 To PointOpTableSize - 1
                Dim x = i / CSng(PointOpTableSize - 1)
                joint.Tone(i) = CSng(Math.Max(0.0, Math.Min(1.0, RawDecodeService.Acr3CurveAt(x))))
                Dim v = 0.0
                If x > 0.0F Then
                    Dim ramp = RawDecodeService.Acr3CurveInverse(SrgbToLinear(x))
                    v = MoveRamp(RawDecodeService.ShoulderInverse(ramp, kneeFrom), gain, blackFrom, blackTo)
                End If
                If v <= 0.0 Then
                    joint.Low(i) = 0.0F
                    joint.Gain(i) = 1.0F
                Else
                    joint.Low(i) = CSng(v * RawDecodeService.ShoulderAt(v, kneeTo) / Math.Max(0.000000001, RawDecodeService.ShoulderAt(v, k0)))
                    joint.Gain(i) = If(v > k0, CSng(RawDecodeService.ShoulderAt(v, k0) / v), 1.0F)
                End If
            Next
            Return joint
        End Function

        ''' <summary>Der dunkelste Kanal (linear) mit der gemeinsamen Schulter, aus dem der Fassung 0
        ''' (<paramref name="loOut"/>) und den Gammawerten von hellstem und dunkelstem Kanal des
        ''' Quellbilds in linearem ProPhoto.</summary>
        Private Shared Function RawStageJointLow(joint As RawStageJoint, hiGamma As Single, loGamma As Single, loOut As Single) As Single
            Dim lowValue = SampleTable(joint.Low, loGamma) * SampleTable(joint.Gain, hiGamma)
            Dim jointLow = SampleTable(joint.Tone, Clamp(lowValue, 0.0F, 1.0F))
            Return loOut + (jointLow - loOut) * joint.Weight
        End Function

    End Class

End Namespace
