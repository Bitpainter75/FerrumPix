Imports System
Imports System.Collections.Generic

Namespace Services

    ' DAS KAMERAPROFIL (DCP) IN DER RAW-STUFE (FerrumBuild/FerrumPix/Plaene/DCP_PROFILE.md).
    '
    ' Ein gewaehltes Profil wirkt nur beim Umsetzen der linearen Daten (Convert16Rows), auf dem Weg
    ' in ProPhoto (WideToneStage): die Daten im 16-Bit-Zwischenspeicher liegen im Kameraraum und
    ' sind fuer jedes Profil dieselben. Der Wechsel des Profils kostet also ein Umsetzen, keinen
    ' LibRaw-Lauf.
    '
    ' WAS DAS PROFIL AENDERT:
    ' 1. Die Kameramatrix: dieselbe Rechnung wie mit der eigenen Tabelle
    '    (CameraIlluminantMatrixTable.Solve), mit den Matrizen des Profils und, wenn es welche
    '    traegt, seinen ForwardMatrizen ueber D50.
    ' 2. Die HueSatMap in HSV des linearen ProPhoto direkt nach der Matrix, die beiden Tabellen mit
    '    demselben Gewicht gemischt wie die Matrizen. Wertachse relativ zum Weiss des Sensors.
    ' 3. Die LookTable gleich danach ueber dieselbe Stufe, gelesen an der Stelle, an der die Rampe
    '    den Wert bei Grundbelichtung plus BaselineExposureOffset abbildet, OHNE den
    '    Belichtungsregler: ein Belichtungszug verschiebt das Bild, nicht die Farbe der Tabelle.
    ' Die HueSatMap klemmt Saettigung und Wert nicht (szenenbezogene Kette), die LookTable begrenzt
    ' nur das Anheben der Saettigung auf 1 (ApplyProfileTable); unter null wird auf null gesetzt.
    ' Der Versatz BaselineExposureOffset verschiebt nur die Lesestelle, er hellt das Bild nicht auf.
    ' Danach laeuft die Tonstufe wie ohne Profil.
    '
    ' WIRKT NUR AUF WAHL: eine DNG behaelt ihre eigenen Matrizen, solange niemand ein Profil waehlt;
    ' es gibt keine Zuordnung, die ein Profil von selbst setzt.
    '
    ' BELEG: Reihenfolge der Tabellen, Lage der Achsen und die Rechnung mit ForwardMatrix stammen aus
    ' den Beschreibungen der Zeugen (Plan, "Wie die Zeugen es machen"); der Text der
    ' DNG-Spezifikation lag beim Bau nicht vor. Geprueft an eingebetteten Profilen echter DNGs und
    ' mit eigenem Schreiber im Pruefstand.
    '
    ' OHNE PROFIL ist alles wie vorher: kein Profil, kein Zweig, bitgleich. Eine Tabelle, die nichts
    ' tut (Verschiebung 0, Faktoren 1), wird beim Vorbereiten weggelassen; ein Profil mit der
    ' Matrix der eigenen Tabelle und ohne wirksame Tabellen rechnet deshalb bitgleich wie ohne.
    '
    ' NUR AUF DEM PROZESSOR: die Umsetzung der RAW-Stufe hat keinen Weg auf der Grafikkarte.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Ein vorbereitetes Profil fuer die RAW-Stufe: Matrixeintrag und Tabellen, nach
        ''' Fingerabdruck gemerkt.</summary>
        Friend NotInheritable Class CameraProfileStage
            Public Profile As DcpProfile
            Public Entry As CameraIlluminantMatrixTable.Entry
            Public Digest As String = ""
            ''' Die HueSatMap je Lichtart der Quelle (Nothing, wenn sie nichts tut oder fehlt).
            Public HueSat1 As Single()
            Public HueSat2 As Single()
            Public HueSatDims As Integer()
            Public HueSatSrgb As Boolean
            Public Look As Single()
            Public LookDims As Integer()
            Public LookSrgb As Boolean
            Public BaselineExposureOffset As Double
            ''' Mit der Tonkurve des Profils statt der eigenen (ImageAdjustments.CameraProfileToneCurve);
            ''' dann ihre Tabelle (ProfileToneCurveTable), sonst Nothing.
            Public UseToneCurve As Boolean
            Public ToneCurve As Double()
        End Class

        ''' <summary>Eine Tabelle, wie Convert16Rows sie liest.</summary>
        Friend NotInheritable Class ProfileTable
            Public Data As Single()
            Public HueDivisions As Integer
            Public SatDivisions As Integer
            Public ValDivisions As Integer
            ''' Wertachse in sRGB-Gamma statt linear.
            Public SrgbValue As Boolean
        End Class

        ''' <summary>Was Convert16Rows fuer die Tabellen eines Profils braucht. Nothing, wenn das
        ''' Profil keine wirksame Tabelle traegt.</summary>
        Friend NotInheritable Class ProfileToneRequest
            Public HueSat As ProfileTable
            ''' Faktor vom Wert der Daten zur Wertachse der HueSatMap (Weiss des Sensors = 1).
            Public HueSatValueScale As Single = 1.0F
            Public Look As ProfileTable
            ''' Die Rampe der Lesestelle der LookTable: (Wert - Schwarz) mal Steigung.
            Public LookBlack As Single
            Public LookSlope As Single = 1.0F
            ''' Die Tonkurve des Profils als Tabelle (ProfileToneCurveTable) und ihr Teil des
            ''' Schluessels der Tontabellen; Nothing ohne Tonkurve.
            Public ToneCurve As Double()
            Public ToneCurveKey As String = ""
        End Class

        Private Shared ReadOnly _profileStages As New Dictionary(Of String, CameraProfileStage)(StringComparer.Ordinal)
        Private Shared ReadOnly _profileStagesLock As New Object()

        ''' <summary>Das Profil an der Wahl, aufgeloest und vorbereitet, oder Nothing (keines gewaehlt,
        ''' fehlt, geaendert, unlesbar). Gerufen auf dem Faden des Decodes.</summary>
        Friend Shared Function CameraProfileStageOf(choice As LensDataService.Wahl, path As String) As CameraProfileStage
            If choice Is Nothing OrElse String.IsNullOrWhiteSpace(choice.CameraProfile) Then Return Nothing
            Try
                ' Das Profil, das eine DNG selbst traegt: aus der Datei, und nur, solange sein Inhalt
                ' der gespeicherte ist.
                If CameraProfileLibrary.IsFileProfileKey(choice.CameraProfile) Then
                    ' Ohne Pfad (Weg ohne Datei): das schon vorbereitete Profil zu diesem Fingerabdruck.
                    If String.IsNullOrEmpty(path) Then Return CameraProfileStageByDigest(choice.CameraProfileDigest)
                    Dim own = FileCameraProfile(path)
                    If own Is Nothing OrElse (Not String.IsNullOrEmpty(choice.CameraProfileDigest) AndAlso
                                              Not String.Equals(own.Digest, choice.CameraProfileDigest, StringComparison.OrdinalIgnoreCase)) Then
                        DiagnosticLogService.LogAlways("RawDecodeService.CameraProfile", "Profil der Datei fehlt oder ist geaendert, Standard")
                        Return Nothing
                    End If
                    Return StageFor(own, choice.CameraProfileToneCurve)
                End If
                ' Nur mit Namen bekannt (aus einer XMP): das Profil dieses Namens fuer die Kamera.
                Dim entry = If(CameraProfileLibrary.IsNameProfileKey(choice.CameraProfile),
                               CameraProfileLibrary.ResolveByName(choice.CameraProfileName, path),
                               CameraProfileLibrary.Resolve(choice.CameraProfile, choice.CameraProfileDigest, choice.CameraProfileName))
                If entry Is Nothing Then
                    DiagnosticLogService.LogAlways("RawDecodeService.CameraProfile",
                        $"Profil fehlt oder ist geaendert, Standard: {choice.CameraProfile}")
                    Return Nothing
                End If
                Dim profile = CameraProfileLibrary.LoadFull(entry)
                If profile Is Nothing Then Return Nothing
                Return StageFor(profile, choice.CameraProfileToneCurve)
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.CameraProfile", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Das vorbereitete Profil zu einem gelesenen, gemerkt nach Fingerabdruck. Friend
        ''' fuer den Pruefstand, der eigene Profile ohne Ordner rechnet.</summary>
        Friend Shared Function StageFor(profile As DcpProfile, Optional useToneCurve As Boolean = False) As CameraProfileStage
            If profile Is Nothing Then Return Nothing
            ' Die Tonkurve zaehlt nur, wenn das Profil eine traegt; sonst ist der Schalter ohne Wirkung.
            Dim withCurve = useToneCurve AndAlso profile.ToneCurve IsNot Nothing
            Dim key = If(String.IsNullOrEmpty(profile.Digest), "", profile.Digest & If(withCurve, "|tc", ""))
            If Not String.IsNullOrEmpty(key) Then
                SyncLock _profileStagesLock
                    Dim known As CameraProfileStage = Nothing
                    If _profileStages.TryGetValue(key, known) Then Return known
                End SyncLock
            End If
            Dim entry = CameraIlluminantMatrixTable.FromProfile(profile)
            If entry Is Nothing Then Return Nothing
            Dim stage As New CameraProfileStage With {
                .Profile = profile,
                .Entry = entry,
                .Digest = If(profile.Digest, ""),
                .BaselineExposureOffset = profile.BaselineExposureOffset,
                .UseToneCurve = withCurve,
                .ToneCurve = If(withCurve, ProfileToneCurveTable(profile.ToneCurve), Nothing)}
            If profile.HueSatMapData1 IsNot Nothing AndAlso profile.HueSatMapDims IsNot Nothing Then
                Dim t1 = If(IsIdentityTable(profile.HueSatMapData1), Nothing, profile.HueSatMapData1)
                Dim t2 = If(profile.HueSatMapData2 Is Nothing OrElse IsIdentityTable(profile.HueSatMapData2), Nothing, profile.HueSatMapData2)
                ' Tut nur eine der beiden nichts, bleibt sie als Einheit stehen: gemischt wird trotzdem.
                If t1 IsNot Nothing OrElse t2 IsNot Nothing Then
                    stage.HueSat1 = profile.HueSatMapData1
                    stage.HueSat2 = profile.HueSatMapData2
                    stage.HueSatDims = profile.HueSatMapDims
                    stage.HueSatSrgb = profile.HueSatMapEncoding = 1
                End If
            End If
            If profile.LookTableData IsNot Nothing AndAlso profile.LookTableDims IsNot Nothing AndAlso Not IsIdentityTable(profile.LookTableData) Then
                stage.Look = profile.LookTableData
                stage.LookDims = profile.LookTableDims
                stage.LookSrgb = profile.LookTableEncoding = 1
            End If
            If Not String.IsNullOrEmpty(key) Then
                SyncLock _profileStagesLock
                    If _profileStages.Count > 32 Then _profileStages.Clear()
                    _profileStages(key) = stage
                End SyncLock
            End If
            Return stage
        End Function

        ''' <summary>Der Teil des Schluessels eines Decodes fuer das Profil: sein Fingerabdruck,
        ''' leer ohne Profil.</summary>
        Friend Shared Function CameraProfileKeyOf(stage As CameraProfileStage) As String
            If stage Is Nothing Then Return ""
            ' Mit Tonkurve auch ihr Versatz: ein Messlauf, der ihn verstellt, bekaeme sonst das Bild
            ' des vorigen Werts aus dem Zwischenspeicher.
            Return stage.Digest & If(stage.UseToneCurve, "|tc" & ProfileToneCurveExposureEv.ToString("R", Globalization.CultureInfo.InvariantCulture), "")
        End Function

        ''' <summary>Ein schon vorbereitetes Profil zu einem Fingerabdruck (ohne Tonkurve), oder
        ''' Nothing. Fuer Wege ohne Pfad (Weissabgleich der Punktkette), die das Profil der Datei einer
        ''' DNG nicht selbst lesen koennen.</summary>
        Friend Shared Function CameraProfileStageByDigest(digest As String) As CameraProfileStage
            If String.IsNullOrEmpty(digest) Then Return Nothing
            SyncLock _profileStagesLock
                Dim known As CameraProfileStage = Nothing
                For Each pair In _profileStages
                    If pair.Key.StartsWith(digest, StringComparison.OrdinalIgnoreCase) Then Return pair.Value
                Next
            End SyncLock
            Return Nothing
        End Function

        Private Shared ReadOnly _fileProfiles As New Dictionary(Of String, (Time As DateTime, Length As Long, Profile As DcpProfile))(StringComparer.Ordinal)
        Private Shared ReadOnly _fileProfilesLock As New Object()

        ''' <summary>Das Kameraprofil, das eine DNG im ersten Verzeichnis traegt, oder Nothing (keine
        ''' DNG, keine ColorMatrix, ein abgelehntes Feld). Gemerkt nach Pfad, Laenge und Schreibzeit
        ''' (ForgetCameraProfileMemos verwirft es bei "Neu einlesen"). Das
        ''' Entwickeln derselben Datei mit ihrem Profil ist nach ProfileEmbedPolicy immer erlaubt;
        ''' herausgeloest wird nichts.</summary>
        Public Shared Function FileCameraProfile(path As String) As DcpProfile
            If String.IsNullOrWhiteSpace(path) OrElse Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim time As DateTime
            Dim length As Long
            Try
                Dim info As New IO.FileInfo(path)
                If Not info.Exists Then Return Nothing
                time = info.LastWriteTimeUtc
                length = info.Length
            Catch
                Return Nothing
            End Try
            SyncLock _fileProfilesLock
                Dim known As (Time As DateTime, Length As Long, Profile As DcpProfile) = Nothing
                If _fileProfiles.TryGetValue(path, known) AndAlso known.Time = time AndAlso known.Length = length Then Return known.Profile
            End SyncLock
            Dim profile As DcpProfile = Nothing
            Try
                profile = DcpProfileReader.ReadDngIfd0(path)
            Catch ex As DcpProfileException
                DiagnosticLogService.LogAlways("RawDecodeService.CameraProfile", ex.Message)
            End Try
            SyncLock _fileProfilesLock
                If _fileProfiles.Count > 64 Then _fileProfiles.Clear()
                _fileProfiles(path) = (time, length, profile)
            End SyncLock
            Return profile
        End Function

        ''' <summary>Verwirft die gemerkten Profile der DNGs und die vorbereiteten Profile. Fuer das
        ''' ausdrueckliche "Neu einlesen" (CameraProfileLibrary.ReloadAsync): eine Datei, die durch
        ''' eine gleich grosse mit gleicher Schreibzeit ersetzt wurde, wird danach neu gelesen.</summary>
        Friend Shared Sub ForgetCameraProfileMemos()
            SyncLock _fileProfilesLock
                _fileProfiles.Clear()
            End SyncLock
            SyncLock _profileStagesLock
                _profileStages.Clear()
            End SyncLock
        End Sub

        ''' <summary>Das Aufnahmeweiss (x, y), das die Matrizen liefern, mit denen diese Datei mit der
        ''' Wahl entwickelt wird: mit Profil aus dessen ColorMatrizen, sonst aus der eigenen Tabelle
        ''' (CaptureWhiteBalanceService). Nothing, wenn es sich nicht bestimmen laesst. Liest die
        ''' Datei, gehoert nicht auf den Anzeigefaden einer grossen Datei.</summary>
        Public Shared Function CameraProfileAnchorFor(path As String, choice As LensDataService.Wahl) As Double()
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim stage = CameraProfileStageOf(choice, path)
            If stage Is Nothing Then
                Dim capture = CaptureWhiteBalanceService.ForRawFile(path, ChdkVersionOf(choice))
                Return If(capture Is Nothing, Nothing, New Double() {capture.X, capture.Y})
            End If
            Dim facts = ReadCameraColorFacts(path, chdkVersion:=ChdkVersionOf(choice))
            If facts Is Nothing OrElse Not AreUsableMultipliers(facts.SceneMul) Then Return Nothing
            Dim solution = CameraIlluminantMatrixTable.Solve(stage.Entry, facts.SceneMul)
            Return If(solution Is Nothing, Nothing, New Double() {solution.WhiteX, solution.WhiteY})
        End Function

        ''' <summary>Tut die Tabelle nichts (jede Verschiebung 0, jeder Faktor 1)?</summary>
        Friend Shared Function IsIdentityTable(data As Single()) As Boolean
            If data Is Nothing Then Return True
            For i = 0 To data.Length - 1 Step 3
                If data(i) <> 0.0F OrElse data(i + 1) <> 1.0F OrElse data(i + 2) <> 1.0F Then Return False
            Next
            Return True
        End Function

        ''' <summary>Die Matrix der Tonstufe und die Tabellen eines Profils fuer diese Daten. Nothing
        ''' als Matrix, wenn sich das Profil fuer die Multiplikatoren nicht loesen laesst; dann bleibt
        ''' es bei der Matrix ohne Profil.</summary>
        ''' <param name="neutral">Die Multiplikatoren, mit denen die Daten weissabgeglichen sind
        ''' (cam_mul, die ersten drei).</param>
        ''' <param name="exposureEv">Die Belichtung der Rampe samt Normierung und Regler
        ''' (ToneRamp.ExposureEv).</param>
        ''' <param name="sliderEv">Der Anteil des Reglers darin.</param>
        Friend Shared Function PrepareProfile(stage As CameraProfileStage, neutral As Single(),
                                              exposureEv As Double, blackLevel As Double, sliderEv As Double,
                                              normalization As Double,
                                              Optional lookOffset As Double = Double.NaN) As (Matrix As Single(), Request As ProfileToneRequest)
            If stage Is Nothing OrElse neutral Is Nothing Then Return (Nothing, Nothing)
            Dim solution = CameraIlluminantMatrixTable.Solve(stage.Entry, neutral)
            If solution Is Nothing Then
                DiagnosticLogService.LogAlways("RawDecodeService.CameraProfile", "Profil laesst sich fuer diesen Weissabgleich nicht loesen, Standard")
                Return (Nothing, Nothing)
            End If
            Dim request As ProfileToneRequest = Nothing
            If stage.HueSatDims IsNot Nothing OrElse stage.Look IsNot Nothing OrElse stage.ToneCurve IsNot Nothing Then
                request = New ProfileToneRequest()
                If stage.ToneCurve IsNot Nothing Then
                    request.ToneCurve = stage.ToneCurve
                    request.ToneCurveKey = stage.Digest
                End If
                If stage.HueSatDims IsNot Nothing Then
                    ' Gewicht der ersten Lichtart der Quelle: die Matrizen sind nach Temperatur
                    ' sortiert, die Tabellen nicht.
                    Dim w1 = If(stage.Entry.Swapped, 1.0 - solution.Weight, solution.Weight)
                    If stage.Entry.Matrix2 Is Nothing Then w1 = 1.0
                    request.HueSat = New ProfileTable With {
                        .Data = MixTables(stage.HueSat1, stage.HueSat2, w1),
                        .HueDivisions = stage.HueSatDims(0), .SatDivisions = stage.HueSatDims(1), .ValDivisions = stage.HueSatDims(2),
                        .SrgbValue = stage.HueSatSrgb}
                    request.HueSatValueScale = CSng(If(Double.IsFinite(normalization) AndAlso normalization > 1.0, normalization, 1.0))
                End If
                If stage.Look IsNot Nothing Then
                    request.Look = New ProfileTable With {
                        .Data = stage.Look,
                        .HueDivisions = stage.LookDims(0), .SatDivisions = stage.LookDims(1), .ValDivisions = stage.LookDims(2),
                        .SrgbValue = stage.LookSrgb}
                    ' Ohne Angabe wie Stufe 2: Grundbelichtung plus BaselineExposureOffset.
                    Dim lookEv = exposureEv - sliderEv + If(Double.IsNaN(lookOffset), stage.BaselineExposureOffset, lookOffset)
                    ' Der Schwarzabzug ohne den Anteil des Reglers (ToneRampFor teilt ihn bei
                    ' positivem Regler).
                    Dim black = If(sliderEv > 0.0, blackLevel * 2.0 ^ sliderEv, blackLevel)
                    Dim white = 1.0 / 2.0 ^ lookEv
                    Dim span = white - black
                    request.LookBlack = CSng(black)
                    request.LookSlope = CSng(If(span > 0.0000001, 1.0 / span, 1.0))
                End If
            End If
            Return (solution.RgbFromCamera, request)
        End Function

        ''' <summary>Fuer BuildFrom16Bit und BuildDeepFrom16Bit: setzt mit Profil die Matrix der
        ''' Tonstufe und die Tabellen und gibt den Fingerabdruck fuer den Schluessel des tiefen Bilds
        ''' zurueck. Ohne Profil, auf dem linearen Weg (Filmnegativ), ohne Kameradaten oder ohne
        ''' Loesung bleibt alles, wie es ist, und das Ergebnis ist "".</summary>
        Private Shared Function ApplyCameraProfile(stage As CameraProfileStage, neutral As Single(), linear As Boolean,
                                                   ByRef toneMatrix As Single(), ByRef ramp As ToneRamp, sliderEv As Double,
                                                   normalization As Double, ByRef request As ProfileToneRequest) As String
            request = Nothing
            If stage Is Nothing Then Return ""
            If linear OrElse neutral Is Nothing OrElse toneMatrix Is Nothing Then
                DiagnosticLogService.LogAlways("RawDecodeService.CameraProfile", "Profil auf diesem Weg nicht anwendbar, Standard")
                Return ""
            End If
            ' Mit der Tonkurve des Profils die Grundbelichtung des Profils: die eigene plus der
            ' gemessene Versatz (ProfileToneCurveExposureEv) plus sein BaselineExposureOffset. Die
            ' LookTable liest dann an dieser Rampe.
            Dim effectiveRamp = If(stage.UseToneCurve,
                                   New ToneRamp(ramp.ExposureEv + ProfileToneCurveExposureEv + stage.BaselineExposureOffset, ramp.BlackLevel),
                                   ramp)
            Dim prepared = PrepareProfile(stage, neutral, effectiveRamp.ExposureEv, effectiveRamp.BlackLevel, sliderEv, normalization,
                                          lookOffset:=If(stage.UseToneCurve, 0.0, stage.BaselineExposureOffset))
            If prepared.Matrix Is Nothing Then Return ""
            toneMatrix = prepared.Matrix
            request = prepared.Request
            ramp = effectiveRamp
            Return CameraProfileKeyOf(stage)
        End Function

        ''' <summary>Der Versatz der Grundbelichtung unter der Tonkurve eines Profils, in
        ''' Blendenstufen, zur eigenen Grundbelichtung. Gemessen an den DNGs mit ProfileToneCurve gegen
        ''' die Vorschauen des Konverters (Diagnostics/DcpProfile, Audit RAW_UND_FARBE.md,
        ''' "Kameraprofile (DCP) des Nutzers"). Ein Feld, damit die Messung ihn setzen kann; die
        ''' Anwendung aendert ihn nie.</summary>
        Friend Shared ProfileToneCurveExposureEv As Double = 0.0

        ''' <summary>Die Tonkurve eines Profils als Tabelle mit 4097 Stellen auf 0 bis 1: ein
        ''' natuerlicher kubischer Spline durch die Punkte (zweite Ableitung 0 an den Enden), auf 0
        ''' bis 1 begrenzt; vor dem ersten und hinter dem letzten Punkt gilt dessen Wert. Mit nur zwei
        ''' Punkten die Gerade. Lehrbuchmathematik (tridiagonales System nach Thomas).</summary>
        Friend Shared Function ProfileToneCurveTable(points As Single()) As Double()
            If points Is Nothing OrElse points.Length < 4 Then Return Nothing
            Dim n = points.Length \ 2
            Dim xs(n - 1) As Double, ys(n - 1) As Double
            For i = 0 To n - 1
                xs(i) = points(2 * i) : ys(i) = points(2 * i + 1)
            Next
            Dim m = NaturalSplineSecondDerivatives(xs, ys)
            Const Steps As Integer = 4096
            Dim table(Steps) As Double
            For k = 0 To Steps
                table(k) = Math.Max(0.0, Math.Min(1.0, SplineAt(xs, ys, m, k / CDbl(Steps))))
            Next
            Return table
        End Function

        ''' <summary>Die zweiten Ableitungen eines natuerlichen kubischen Splines an den Stuetzstellen.</summary>
        Friend Shared Function NaturalSplineSecondDerivatives(xs As Double(), ys As Double()) As Double()
            Dim n = xs.Length
            Dim m(n - 1) As Double
            If n < 3 Then Return m
            ' Fuer die inneren Punkte: h(i-1) m(i-1) + 2 (h(i-1) + h(i)) m(i) + h(i) m(i+1) = 6 (d(i) - d(i-1)).
            Dim c(n - 1) As Double, d(n - 1) As Double
            For i = 1 To n - 2
                Dim h0 = xs(i) - xs(i - 1), h1 = xs(i + 1) - xs(i)
                Dim a = h0, b = 2.0 * (h0 + h1), cc = h1
                Dim r = 6.0 * ((ys(i + 1) - ys(i)) / h1 - (ys(i) - ys(i - 1)) / h0)
                If i = 1 Then
                    c(i) = cc / b
                    d(i) = r / b
                Else
                    Dim denom = b - a * c(i - 1)
                    c(i) = cc / denom
                    d(i) = (r - a * d(i - 1)) / denom
                End If
            Next
            For i = n - 2 To 1 Step -1
                m(i) = d(i) - c(i) * If(i + 1 <= n - 2, m(i + 1), 0.0)
            Next
            Return m
        End Function

        ''' <summary>Der Spline an der Stelle x; ausserhalb der Punkte deren Randwert.</summary>
        Friend Shared Function SplineAt(xs As Double(), ys As Double(), m As Double(), x As Double) As Double
            Dim n = xs.Length
            If x <= xs(0) Then Return ys(0)
            If x >= xs(n - 1) Then Return ys(n - 1)
            Dim lo = 0, hi = n - 1
            While hi - lo > 1
                Dim mid = (lo + hi) \ 2
                If xs(mid) <= x Then lo = mid Else hi = mid
            End While
            Dim h = xs(hi) - xs(lo)
            Dim t = (x - xs(lo)) / h
            Dim u = 1.0 - t
            Return u * ys(lo) + t * ys(hi) + ((u * u * u - u) * m(lo) + (t * t * t - t) * m(hi)) * h * h / 6.0
        End Function

        ''' <summary>Eine Kurventabelle (ProfileToneCurveTable) an der Stelle v, linear zwischen den Stellen.</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Friend Shared Function CurveTableAt(table As Double(), v As Double) As Double
            Dim last = table.Length - 1
            Dim pos = Math.Max(0.0, Math.Min(1.0, v)) * last
            Dim i = Math.Min(last - 1, CInt(Math.Floor(pos)))
            Dim f = pos - i
            Return table(i) + (table(i + 1) - table(i)) * f
        End Function

        ''' <summary>Zwei Tabellen derselben Teilung mit dem Gewicht der ersten gemischt; ohne zweite
        ''' die erste.</summary>
        Private Shared Function MixTables(first As Single(), second As Single(), weightFirst As Double) As Single()
            If second Is Nothing OrElse weightFirst >= 1.0 Then Return first
            If weightFirst <= 0.0 Then Return second
            Dim result(first.Length - 1) As Single
            Dim w = CSng(weightFirst), v = CSng(1.0 - weightFirst)
            For i = 0 To first.Length - 1
                result(i) = w * first(i) + v * second(i)
            Next
            Return result
        End Function

        ''' <summary>Beide Tabellen eines Profils auf einen Bildpunkt in linearem ProPhoto (Werte
        ''' relativ zu 65535 der Daten). Erst die HueSatMap, dann die LookTable.</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Friend Shared Sub ApplyProfileTables(ByRef r As Single, ByRef g As Single, ByRef b As Single, request As ProfileToneRequest)
            If request.HueSat IsNot Nothing Then ApplyProfileTable(r, g, b, request.HueSat, request.HueSatValueScale, 0.0F)
            If request.Look IsNot Nothing Then ApplyProfileTable(r, g, b, request.Look, request.LookSlope, request.LookBlack, limitSaturationRaise:=True)
        End Sub

        ''' <summary>Die Grundbelichtung ohne Regler, mit der ein Profil diese Datei entwickelt (siehe
        ''' ApplyCameraProfile: mit der Tonkurve des Profils samt dessen Versaetzen).</summary>
        Friend Shared Function ProfileBaseEv(stage As CameraProfileStage, path As String, chdkVersion As Integer) As Double
            ' Ueber den Schwarzanteil der Rampe, weil der je Datei gemerkt ist.
            Dim baseEv = Math.Log(RampBlackShareForDevelopment(path, chdkVersion) / BlackSubtraction, 2.0)
            Return If(stage.UseToneCurve, baseEv + ProfileToneCurveExposureEv + stage.BaselineExposureOffset, baseEv)
        End Function

        ''' <summary>Die Tabellen eines Profils fuer ein Weiss (x, y), auf Werte in Einheiten des
        ''' Sensorweiss: dieselbe Mischung und dieselben Lesestellen wie <see cref="PrepareProfile"/>,
        ''' ohne Normierung der Daten. Fuer den Weissabgleich der Punktkette
        ''' (ImageAdjustments.ProfileTableOrderVersion). Ohne die Tonkurve des Profils.</summary>
        ''' <param name="baseEv">Die Grundbelichtung ohne Regler (<see cref="ProfileBaseEv"/>).</param>
        Friend Shared Function ProfileTablesFor(stage As CameraProfileStage, whiteX As Double, whiteY As Double,
                                                baseEv As Double) As ProfileToneRequest
            Dim request As New ProfileToneRequest()
            If stage.HueSatDims IsNot Nothing Then
                Dim weight = CameraIlluminantMatrixTable.MixWeight(stage.Entry, whiteX, whiteY)
                Dim first = If(stage.Entry.Matrix2 Is Nothing, 1.0, If(stage.Entry.Swapped, 1.0 - weight, weight))
                request.HueSat = New ProfileTable With {
                    .Data = MixTables(stage.HueSat1, stage.HueSat2, first),
                    .HueDivisions = stage.HueSatDims(0), .SatDivisions = stage.HueSatDims(1), .ValDivisions = stage.HueSatDims(2),
                    .SrgbValue = stage.HueSatSrgb}
            End If
            If stage.Look IsNot Nothing Then
                request.Look = New ProfileTable With {
                    .Data = stage.Look,
                    .HueDivisions = stage.LookDims(0), .SatDivisions = stage.LookDims(1), .ValDivisions = stage.LookDims(2),
                    .SrgbValue = stage.LookSrgb}
                Dim span = 1.0 / 2.0 ^ (baseEv + If(stage.UseToneCurve, 0.0, stage.BaselineExposureOffset)) - BlackSubtraction
                request.LookBlack = CSng(BlackSubtraction)
                request.LookSlope = CSng(If(span > 0.0000001, 1.0 / span, 1.0))
            End If
            Return request
        End Function

        ''' <summary>Nimmt <see cref="ApplyProfileTables"/> zurueck: die Farbe, die durch die Tabellen auf
        ''' (<paramref name="r"/>, <paramref name="g"/>, <paramref name="b"/>) kommt, durch wiederholtes
        ''' Nachstellen von Farbton, Saettigung und Wert. Gibt es keine (am Rand des Farbraums), die
        ''' naechste gefundene.</summary>
        Friend Shared Sub RemoveProfileTables(ByRef r As Single, ByRef g As Single, ByRef b As Single, request As ProfileToneRequest)
            Dim tr = r, tg = g, tb = b
            Dim target = HsvOf(tr, tg, tb)
            If Not (target.V > 0.0F) Then Return
            Dim h = target.H, s = target.S, v = target.V
            Dim best = Single.MaxValue
            Dim stalled = 0
            For pass = 1 To 16
                Dim cr As Single, cg As Single, cb As Single
                RgbFromHsv(h, s, v, cr, cg, cb)
                Dim ar = cr, ag = cg, ab = cb
                ApplyProfileTables(ar, ag, ab, request)
                Dim off = Math.Max(Math.Abs(ar - tr), Math.Max(Math.Abs(ag - tg), Math.Abs(ab - tb))) / target.V
                ' Kommt es nicht mehr naeher, gibt es keine Farbe dazu.
                stalled = If(off > best * 0.8F, stalled + 1, 0)
                If off < best Then
                    best = off
                    r = cr : g = cg : b = cb
                    If off < 0.0001F Then Return
                End If
                If stalled >= 3 Then Return
                Dim there = HsvOf(ar, ag, ab)
                If Not (there.V > 0.0F) Then Return
                ' Der Farbton zyklisch auf dem kurzen Weg (0 bis 6); ein Grau hat keinen.
                If there.S > 0.00001F AndAlso target.S > 0.00001F Then
                    h += WrapDegrees((target.H - there.H) * 60.0F) / 60.0F
                    h -= 6.0F * CSng(Math.Floor(h / 6.0F))
                    s = Math.Min(1.0F, s * target.S / there.S)
                End If
                v *= target.V / there.V
            Next
        End Sub

        Private Shared Function HsvOf(r As Single, g As Single, b As Single) As (H As Single, S As Single, V As Single)
            Dim v = Math.Max(r, Math.Max(g, b))
            Dim delta = v - Math.Min(r, Math.Min(g, b))
            If Not (v > 0.0F) OrElse delta <= 0.0F Then Return (0.0F, 0.0F, v)
            Dim h = If(r = v, (g - b) / delta, If(g = v, 2.0F + (b - r) / delta, 4.0F + (r - g) / delta))
            Return (If(h < 0.0F, h + 6.0F, h), delta / v, v)
        End Function

        Private Shared Sub RgbFromHsv(h As Single, s As Single, v As Single, ByRef r As Single, ByRef g As Single, ByRef b As Single)
            Dim sector = Math.Max(0, Math.Min(5, CInt(Math.Floor(h))))
            Dim f = h - sector
            Dim p = v * (1.0F - s)
            Dim q = v * (1.0F - s * f)
            Dim u = v * (1.0F - s * (1.0F - f))
            Select Case sector
                Case 0 : r = v : g = u : b = p
                Case 1 : r = q : g = v : b = p
                Case 2 : r = p : g = v : b = u
                Case 3 : r = p : g = q : b = v
                Case 4 : r = u : g = p : b = v
                Case Else : r = v : g = p : b = q
            End Select
        End Sub

        ''' <summary>Umkehrung von <see cref="CurveTableAt"/> fuer eine steigende Kurve, durch
        ''' Halbierung wie <see cref="Acr3CurveInverse"/>.</summary>
        Friend Shared Function CurveTableInverse(table As Double(), y As Double) As Double
            If y <= table(0) Then Return 0.0
            If y >= table(table.Length - 1) Then Return 1.0
            Dim low = 0.0, high = 1.0
            For i = 1 To 40
                Dim mid = (low + high) / 2.0
                If CurveTableAt(table, mid) < y Then low = mid Else high = mid
            Next
            Return (low + high) / 2.0
        End Function

        ''' <summary>Eine Tabelle in HSV auf einen Bildpunkt: Farbton zyklisch, Saettigung und Wert
        ''' trilinear; Farbtonverschiebung in Grad, Saettigung und Wert als Faktoren. Die Wertachse
        ''' liest (max - <paramref name="black"/>) mal <paramref name="scale"/>, auf 0 bis 1
        ''' begrenzt und bei sRGB-Kodierung gamma-kodiert.</summary>
        Friend Shared Sub ApplyProfileTable(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                            t As ProfileTable, scale As Single, black As Single,
                                            Optional limitSaturationRaise As Boolean = False)
            Dim v = Math.Max(r, Math.Max(g, b))
            If Not (v > 0.0F) Then Return
            Dim mn = Math.Min(r, Math.Min(g, b))
            Dim delta = v - mn
            Dim s = delta / v
            Dim h As Single
            If delta <= 0.0F Then
                h = 0.0F : s = 0.0F
            ElseIf r = v Then
                h = (g - b) / delta
                If h < 0.0F Then h += 6.0F
            ElseIf g = v Then
                h = 2.0F + (b - r) / delta
            Else
                h = 4.0F + (r - g) / delta
            End If

            Dim valueCoord = Math.Max(0.0F, Math.Min(1.0F, (v - black) * scale))
            If t.SrgbValue Then
                valueCoord = CSng(If(valueCoord <= 0.0031308F, valueCoord * 12.92, 1.055 * Math.Pow(valueCoord, 1.0 / 2.4) - 0.055))
            End If

            ' Farbton: HueDivisions Knoten ueber 0 bis 6, zyklisch.
            Dim hueDiv = t.HueDivisions, satDiv = t.SatDivisions, valDiv = t.ValDivisions
            Dim hs = h * hueDiv / 6.0F
            Dim h0 = CInt(Math.Floor(hs))
            Dim fh = hs - h0
            h0 = ((h0 Mod hueDiv) + hueDiv) Mod hueDiv
            Dim h1 = (h0 + 1) Mod hueDiv
            Dim ss = Math.Max(0.0F, Math.Min(1.0F, s)) * (satDiv - 1)
            Dim s0 = Math.Min(CInt(Math.Floor(ss)), satDiv - 2)
            Dim fs = ss - s0
            Dim v0 = 0, fv = 0.0F
            If valDiv > 1 Then
                Dim vs = valueCoord * (valDiv - 1)
                v0 = Math.Min(CInt(Math.Floor(vs)), valDiv - 2)
                fv = vs - v0
            End If
            Dim data = t.Data
            Dim plane = hueDiv * satDiv * 3
            Dim a00 = (v0 * hueDiv + h0) * satDiv * 3 + s0 * 3
            Dim a10 = (v0 * hueDiv + h1) * satDiv * 3 + s0 * 3
            Dim hueShift = Bilinear(data, a00, a10, fh, fs, 0)
            Dim satScale = Bilinear(data, a00, a10, fh, fs, 1)
            Dim valScale = Bilinear(data, a00, a10, fh, fs, 2)
            If valDiv > 1 AndAlso fv > 0.0F Then
                Dim b00 = a00 + plane, b10 = a10 + plane
                hueShift += WrapDegrees(Bilinear(data, b00, b10, fh, fs, 0) - hueShift) * fv
                satScale += (Bilinear(data, b00, b10, fh, fs, 1) - satScale) * fv
                valScale += (Bilinear(data, b00, b10, fh, fs, 2) - valScale) * fv
            End If

            h += hueShift * (6.0F / 360.0F)
            h -= 6.0F * CSng(Math.Floor(h / 6.0F))
            If h >= 6.0F Then h = 0.0F
            If limitSaturationRaise AndAlso satScale > 1.0F Then
                ' LOOKTABLE: das Anheben der Saettigung endet an 1. Darueber faellt der kleinste
                ' Kanal unter null und wird abgeschnitten; am Rand des Farbraums kippte der Farbton
                ' dann und es entstuenden harte Kanten. Ein Absenken bleibt frei, und die HueSatMap
                ' bleibt ganz ungeklemmt (szenenbezogen, vor der Rampe; so rechnet auch der Zeuge,
                ' dem dieser Weg folgt).
                s = Math.Min(s * satScale, Math.Max(s, 1.0F))
            Else
                s = Math.Max(0.0F, s * satScale)
            End If
            v *= valScale

            Dim sector = Math.Min(5, CInt(Math.Floor(h)))
            Dim f = h - sector
            Dim p = v * (1.0F - s)
            Dim q = v * (1.0F - s * f)
            Dim u = v * (1.0F - s * (1.0F - f))
            Select Case sector
                Case 0 : r = v : g = u : b = p
                Case 1 : r = q : g = v : b = p
                Case 2 : r = p : g = v : b = u
                Case 3 : r = p : g = q : b = v
                Case 4 : r = u : g = p : b = v
                Case Else : r = v : g = p : b = q
            End Select
            If r < 0.0F Then r = 0.0F
            If g < 0.0F Then g = 0.0F
            If b < 0.0F Then b = 0.0F
        End Sub

        ''' <summary>Bilinear zwischen zwei Farbtonknoten (a0, a1) und je zwei Saettigungsknoten
        ''' (+0 und +3), Glied <paramref name="component"/> (0 Verschiebung, 1 Saettigung, 2 Wert).</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Private Shared Function Bilinear(data As Single(), a0 As Integer, a1 As Integer, fh As Single, fs As Single, component As Integer) As Single
            Dim lo0 = data(a0 + component), hi0 = data(a0 + 3 + component)
            Dim lo1 = data(a1 + component), hi1 = data(a1 + 3 + component)
            If component = 0 Then
                ' FARBTONVERSCHIEBUNG ZYKLISCH: +170 und -170 Grad liegen 20 Grad auseinander, nicht
                ' 340. Linear gemischt kaeme dazwischen 0 heraus statt 180 (Falle eines Zeugen: ueber
                ' 180 Grad 64,4 statt 5 Grad). Jeder Nachbar wird vor dem Mischen auf hoechstens 180
                ' Grad Abstand zum ersten gebracht.
                hi0 = lo0 + WrapDegrees(hi0 - lo0)
                lo1 = lo0 + WrapDegrees(lo1 - lo0)
                hi1 = lo0 + WrapDegrees(hi1 - lo0)
            End If
            Dim x0 = lo0 + (hi0 - lo0) * fs
            Dim x1 = lo1 + (hi1 - lo1) * fs
            Return x0 + (x1 - x0) * fh
        End Function

        ''' <summary>Ein Winkelunterschied in Grad auf -180 bis 180 gebracht.</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Friend Shared Function WrapDegrees(d As Single) As Single
            Return d - 360.0F * CSng(Math.Round(d / 360.0F, MidpointRounding.AwayFromZero))
        End Function

    End Class

End Namespace
