Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ' DIE FARBTABELLEN DES KAMERAPROFILS NACH DEM WEISSABGLEICH DES NUTZERS
    ' (ImageAdjustments.ProfileTableOrderVersion ab 1).
    '
    ' Der Decode entwickelt mit dem Weiss der Aufnahme und wendet dort HueSatMap und LookTable an
    ' (RawDecodeServiceCameraProfile.vb). Ein eigener Weissabgleich kommt erst in der Punktkette. In der
    ' Fassung 0 verschiebt er also Farben, die schon durch die Tabellen gegangen sind; die Spezifikation
    ' und das Referenzprogramm rechnen erst den Weissabgleich und danach die Tabellen, mit den
    ' HueSatMaps nach dem gewaehlten Weiss gemischt.
    '
    ' DER WEG: das Quellbild bleibt, wie es ist (kein neues Umsetzen je Zug, bitgleich beim Weiss der
    ' Aufnahme). Die Stufe des Weissabgleichs nimmt auf der Rampe die Tabellen der Aufnahme zurueck,
    ' gleicht ab und wendet die Tabellen fuer das gewaehlte Weiss an. Das ist je Bildpunkt zu teuer und
    ' haengt nur an seiner Farbe: es steht deshalb als Wuerfel in der Kette, und zwar als ABSTAND zur
    ' Stufe der Fassung 0. Prozessor und Grafikkarte rechnen die alte Stufe und addieren den Abstand.
    '
    ' WAS SICH NICHT ZURUECKNEHMEN LAESST (am Rand des Farbraums abgeschnittene Farben, eine Tabelle,
    ' die mehrere Farben auf eine legt), bleibt als Rest stehen und laeuft wie in der Fassung 0 nur
    ' durch den Weissabgleich. Am Weiss der Aufnahme ist der Abstand deshalb ueberall null, und der
    ' Regler laeuft stetig vom Anker weg.
    Partial Public Class ImageProcessor

        ''' <summary>Stuetzstellen je Achse des Wuerfels der Fassung 1, festgeschrieben: mit einer anderen
        ''' Zahl rechnete eine gespeicherte Bearbeitung leicht anders. 33 weicht vom genauen Weg im Mittel
        ''' um 0,1 Tonstufen ab (Diagnostics/Profilreihenfolge, wuerfel); 49 kostet beim Ziehen der
        ''' Belichtung das Doppelte.</summary>
        Friend Const ProfileCubeSizeVersion1 As Integer = 33
        ''' <summary>Messschalter: eine andere Zahl; 0 heisst die Fassung, ab Werk 0.</summary>
        Friend Shared ProfileCubeSizeOverride As Integer = 0

        ''' <summary>Die Rampe der RAW-Stufe in Einheiten des Sensorweiss und die beiden Saetze von
        ''' Tabellen (RawDecodeService.ProfileTablesFor).</summary>
        Private NotInheritable Class ProfileCubeSource
            Public Key As String
            ''' Je Stuetzstelle die Farbe auf der Rampe ohne die Tabellen der Aufnahme (drei Werte) und
            ''' der Rest, der sich nicht zuruecknehmen liess (drei Werte).
            Public Colors As Single()
        End Class

        Private Shared ReadOnly _profileCubeLock As New Object()
        Private Shared ReadOnly _profileCubes As New LinkedList(Of KeyValuePair(Of String, Single()))()
        Private Shared _profileCubeSource As ProfileCubeSource

        ''' <summary>Setzt den Wuerfel der Kette (<see cref="PointOpChain.ProfileCube"/>), wenn das Rezept
        ''' ihn braucht. Laeuft nach BuildWhiteBalanceRamp.</summary>
        ''' <param name="white">Die Matrix des Weissabgleichs allein (lineares sRGB).</param>
        ''' <param name="calibration">Die Matrix der Kalibrierung allein, oder Nothing.</param>
        Private Shared Sub AttachProfileCube(chain As PointOpChain, adj As ImageAdjustments, white As Single(), calibration As Single())
            If white Is Nothing OrElse adj.ProfileTableOrderVersion < 1 OrElse Not adj.ProfileTableOrderMatters() Then Return
            If chain.WhiteBalanceRampIn Is Nothing OrElse Not chain.WhiteBalanceRampProPhoto Then Return
            Dim stage = ProfileTableStageOf(adj)
            If stage Is Nothing Then Return

            Dim anchor = WhiteBalanceAnchorOf(adj)
            Dim claimed = ClaimedWhitePointOf(adj)
            Dim ramp = ProfileRampOf(adj, stage)
            Dim size = If(ProfileCubeSizeOverride > 0, ProfileCubeSizeOverride, ProfileCubeSizeVersion1)
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Dim sourceKey = String.Join("|", RawDecodeService.CameraProfileKeyOf(stage), size.ToString(inv),
                                        anchor.X.ToString("R", inv), anchor.Y.ToString("R", inv), ramp.Black.ToString("R", inv),
                                        ramp.White.ToString("R", inv), ramp.Knee.ToString("R", inv), ramp.BaseEv.ToString("R", inv))
            Dim numbers = Function(m As Single()) If(m Is Nothing, "", String.Join(",", Array.ConvertAll(m, Function(v) v.ToString("R", inv))))
            ' Das Knie der alten Stufe steckt in ihren Tabellen; es ist dasselbe wie in der Rampe.
            Dim key = String.Join("|", sourceKey, claimed.X.ToString("R", inv), claimed.Y.ToString("R", inv), numbers(white), numbers(calibration))

            SyncLock _profileCubeLock
                Dim node = _profileCubes.First
                While node IsNot Nothing
                    If String.Equals(node.Value.Key, key, StringComparison.Ordinal) Then
                        _profileCubes.Remove(node)
                        _profileCubes.AddFirst(node)
                        chain.ProfileCube = node.Value.Value
                        chain.ProfileCubeSize = size
                        Return
                    End If
                    node = node.Next
                End While
                Dim tables = New ProfileRampTables(ramp, stage, chain)
                If _profileCubeSource Is Nothing OrElse Not String.Equals(_profileCubeSource.Key, sourceKey, StringComparison.Ordinal) Then
                    _profileCubeSource = New ProfileCubeSource With {
                        .Key = sourceKey,
                        .Colors = BuildProfileCubeSource(size, ramp, tables, RawDecodeService.ProfileTablesFor(stage, anchor.X, anchor.Y, ramp.BaseEv))}
                End If
                Dim cube = BuildProfileCube(size, ramp, tables, _profileCubeSource.Colors, chain,
                                            InProPhoto(white), If(calibration Is Nothing, Nothing, InProPhoto(calibration)),
                                            RawDecodeService.ProfileTablesFor(stage, claimed.X, claimed.Y, ramp.BaseEv))
                _profileCubes.AddFirst(New KeyValuePair(Of String, Single())(key, cube))
                While _profileCubes.Count > 6
                    _profileCubes.RemoveLast()
                End While
                chain.ProfileCube = cube
                chain.ProfileCubeSize = size
            End SyncLock
        End Sub

        ''' <summary>Das Profil, dessen Tabellen im Quellbild stecken, oder Nothing: nur wo der Decode sie
        ''' anwenden konnte (RawDecodeService.ApplyCameraProfile). Lineares Licht hat keinen Kameraraum, und
        ''' ein Weissabgleich, der schon in den Daten der Datei steckt, laesst das Profil nicht loesen.</summary>
        Private Shared Function ProfileTableStageOf(adj As ImageAdjustments) As RawDecodeService.CameraProfileStage
            If Not adj.SourceFromRawStage OrElse Not WhiteBalanceOnRamp(adj) OrElse Not String.IsNullOrEmpty(adj.WhiteBalanceBakedGains) OrElse
               RawDecodeService.IsLinearLightSource(adj.CameraProfileSourcePath) Then Return Nothing
            Dim stage = RawDecodeService.CameraProfileStageOf(LensChoiceFrom(adj), adj.CameraProfileSourcePath)
            Return If(stage Is Nothing OrElse (stage.HueSatDims Is Nothing AndAlso stage.Look Is Nothing), Nothing, stage)
        End Function

        ''' <summary>Fuer die Pipette in der Fassung 1: der Bildpunkt (lineares sRGB) ohne Rampe und ohne
        ''' die Tabellen der Aufnahme, so wie ihn der Weissabgleich dort vorfindet. Nothing, wenn die
        ''' Tabellen nicht mitrechnen. Das Rezept traegt noch keinen Weissabgleich, aber die Fassung, die
        ''' es mit ihm bekommt.</summary>
        Private Shared Function ProfileWhiteBalanceSample(adj As ImageAdjustments, linear As Double()) As Double()
            If adj.ProfileTableOrderVersion < 1 OrElse String.IsNullOrWhiteSpace(adj.CameraProfile) OrElse
               Not RawDecodeService.WideToneStage Then Return Nothing
            Dim stage = ProfileTableStageOf(adj)
            If stage Is Nothing Then Return Nothing
            Dim ramp = ProfileRampOf(adj, stage)
            Dim c = Transform3(PointColorMath.SrgbToProPhoto, linear.Select(Function(v) Math.Max(0.0, v)).ToArray())
            Dim toScene = Function(y As Double) As Double
                              Dim position = Math.Max(0.0, Math.Min(1.0, y))
                              position = If(stage.ToneCurve Is Nothing, RawDecodeService.Acr3CurveInverse(position),
                                                                        RawDecodeService.CurveTableInverse(stage.ToneCurve, position))
                              Return ramp.Black + RawDecodeService.ShoulderInverse(position, ramp.Knee) * (ramp.White - ramp.Black)
                          End Function
            Dim hi = c.Max(), lo = c.Min()
            Dim hiScene = toScene(hi)
            Dim slope = If(hi - lo < 0.0000001, 0.0, (hiScene - toScene(lo)) / (hi - lo))
            Dim r = CSng(hiScene - (hi - c(0)) * slope), g = CSng(hiScene - (hi - c(1)) * slope), b = CSng(hiScene - (hi - c(2)) * slope)
            Dim anchor = WhiteBalanceAnchorOf(adj)
            RawDecodeService.RemoveProfileTables(r, g, b, RawDecodeService.ProfileTablesFor(stage, anchor.X, anchor.Y, ramp.BaseEv))
            Return Transform3(PointColorMath.ProPhotoToSrgb, {r - ramp.Black, g - ramp.Black, b - ramp.Black})
        End Function

        ''' <summary>Die Rampe, mit der das Bild an der Stufe des Weissabgleichs entwickelt ist, in
        ''' Einheiten des Sensorweiss: Stelle = (Wert - Black) / (White - Black).</summary>
        Private Structure ProfileRamp
            Public Black As Double
            Public White As Double
            Public Knee As Double
            ''' Die Grundbelichtung ohne den Regler; an ihr liest die LookTable.
            Public BaseEv As Double
        End Structure

        Private Shared Function ProfileRampOf(adj As ImageAdjustments, stage As RawDecodeService.CameraProfileStage) As ProfileRamp
            Dim baseEv = RawDecodeService.ProfileBaseEv(stage, adj.CameraProfileSourcePath, adj.ChdkDevelopmentVersion)
            ' Die Belichtung der RAW-Stufe, die im Quellbild steckt oder der die Kette davor vorgreift
            ' (wie ImageAdjustments.ChainHighlights).
            Dim sliderEv = If(adj.ChainExposureInRawStage(), adj.Exposure, adj.ExposureInSource) / ImageAdjustments.ExposurePointsPerStop
            Dim ramp = RawDecodeService.ToneRampFor(baseEv + sliderEv, 1.0, sliderEv)
            Return New ProfileRamp With {.Black = ramp.BlackLevel, .White = 1.0 / 2.0 ^ ramp.ExposureEv,
                                         .Knee = WhiteBalanceRampKnee(adj), .BaseEv = baseEv}
        End Function

        ''' <summary>Schulter und Tonkurve der RAW-Stufe hin und zurueck, auf 0 bis
        ''' WhiteBalanceRampHeadroom. Mit der Tonkurve des Profils diese statt der eigenen, denn mit ihr
        ''' hat der Decode entwickelt.</summary>
        Private NotInheritable Class ProfileRampTables
            Public ReadOnly SceneFromImage As Single()
            Public ReadOnly ImageFromScene As Single()

            Public Sub New(ramp As ProfileRamp, stage As RawDecodeService.CameraProfileStage, chain As PointOpChain)
                Dim curve = stage.ToneCurve
                If curve Is Nothing Then
                    ' Dieselbe Rampe wie die Stufe der Fassung 0 (BuildWhiteBalanceRamp).
                    SceneFromImage = chain.WhiteBalanceRampIn
                    ImageFromScene = chain.WhiteBalanceRampOut
                    Return
                End If
                SceneFromImage = New Single(PointOpTableSize - 1) {}
                ImageFromScene = New Single(PointOpTableSize - 1) {}
                For i = 0 To PointOpTableSize - 1
                    Dim linear = SrgbToLinear(i / CSng(PointOpTableSize - 1))
                    Dim position = RawDecodeService.CurveTableInverse(curve, linear)
                    SceneFromImage(i) = CSng(Math.Min(RawDecodeService.ShoulderInverse(position, ramp.Knee), WhiteBalanceRampHeadroom) / WhiteBalanceRampHeadroom)
                    Dim v = RawDecodeService.ShoulderAt(linear * WhiteBalanceRampHeadroom, ramp.Knee)
                    ImageFromScene(i) = CSng(RawDecodeService.CurveTableAt(curve, v))
                Next
            End Sub
        End Class

        ''' <summary>P * M * P^-1: eine Matrix in linearem sRGB, ausgedrueckt in linearem ProPhoto.</summary>
        Private Shared Function InProPhoto(m As Single()) As Single()
            Dim p = RawToProPhoto, q = RawFromProPhoto
            Dim pm(8) As Single, result(8) As Single
            For i = 0 To 2
                For j = 0 To 2
                    pm(i * 3 + j) = p(i * 3) * m(j) + p(i * 3 + 1) * m(3 + j) + p(i * 3 + 2) * m(6 + j)
                Next
            Next
            For i = 0 To 2
                For j = 0 To 2
                    result(i * 3 + j) = pm(i * 3) * q(j) + pm(i * 3 + 1) * q(3 + j) + pm(i * 3 + 2) * q(6 + j)
                Next
            Next
            Return result
        End Function

        ''' <summary>Der erste Teil, der nicht am gewaehlten Weiss haengt: je Stuetzstelle auf die Rampe
        ''' und die Tabellen der Aufnahme zurueck.</summary>
        Private Shared Function BuildProfileCubeSource(size As Integer, ramp As ProfileRamp, tables As ProfileRampTables,
                                                       atCapture As RawDecodeService.ProfileToneRequest) As Single()
            EnsureGammaTables()
            Dim toLinear = _srgbToLinearTable, toGamma = _linearToSrgbTable
            Dim p = RawToProPhoto
            Dim colors(size * size * size * 6 - 1) As Single
            Dim scale = CSng((ramp.White - ramp.Black) * WhiteBalanceRampHeadroom), black = CSng(ramp.Black)
            Parallel.For(0, size * size,
                Sub(line As Integer)
                    Dim o = line * size * 6
                    Dim lg = SampleTable(toLinear, (line Mod size) / CSng(size - 1))
                    Dim lb = SampleTable(toLinear, (line \ size) / CSng(size - 1))
                    For ir = 0 To size - 1
                        Dim lr = SampleTable(toLinear, ir / CSng(size - 1))
                        Dim r = Math.Max(0.0F, p(0) * lr + p(1) * lg + p(2) * lb)
                        Dim g = Math.Max(0.0F, p(3) * lr + p(4) * lg + p(5) * lb)
                        Dim b = Math.Max(0.0F, p(6) * lr + p(7) * lg + p(8) * lb)
                        ToneByExtremes(r, g, b, tables.SceneFromImage, toGamma)
                        ' In Einheiten des Sensorweiss, wo die Wertachsen der Tabellen liegen.
                        r = black + r * scale : g = black + g * scale : b = black + b * scale
                        Dim ur = r, ug = g, ub = b
                        RawDecodeService.RemoveProfileTables(ur, ug, ub, atCapture)
                        Dim cr = ur, cg = ug, cb = ub
                        RawDecodeService.ApplyProfileTables(cr, cg, cb, atCapture)
                        colors(o) = (ur - black) / scale : colors(o + 1) = (ug - black) / scale : colors(o + 2) = (ub - black) / scale
                        colors(o + 3) = (r - cr) / scale : colors(o + 4) = (g - cg) / scale : colors(o + 5) = (b - cb) / scale
                        o += 6
                    Next
                End Sub)
            Return colors
        End Function

        ''' <summary>Der zweite Teil: Weissabgleich, Tabellen fuer das gewaehlte Weiss, Kalibrierung und
        ''' die Rampe zurueck, abzueglich der Stufe der Fassung 0.</summary>
        Private Shared Function BuildProfileCube(size As Integer, ramp As ProfileRamp, tables As ProfileRampTables, colors As Single(),
                                                 chain As PointOpChain, white As Single(), calibration As Single(),
                                                 atClaimed As RawDecodeService.ProfileToneRequest) As Single()
            EnsureGammaTables()
            Dim toLinear = _srgbToLinearTable, toGamma = _linearToSrgbTable
            Dim q = RawFromProPhoto
            Dim cube(size * size * size * 3 - 1) As Single
            Dim scale = CSng((ramp.White - ramp.Black) * WhiteBalanceRampHeadroom), black = CSng(ramp.Black)
            Parallel.For(0, size * size,
                Sub(line As Integer)
                    Dim i = line * size * 6, o = line * size * 3
                    Dim gg = (line Mod size) / CSng(size - 1), bb = (line \ size) / CSng(size - 1)
                    For ir = 0 To size - 1
                        Dim ur = colors(i), ug = colors(i + 1), ub = colors(i + 2)
                        Dim er = colors(i + 3), eg = colors(i + 4), eb = colors(i + 5)
                        ' Der Weissabgleich ueber dem Schwarzpunkt, wie in der Fassung 0: Schwarz bleibt
                        ' ungefaerbt.
                        Dim r = Math.Max(0.0F, black + (white(0) * ur + white(1) * ug + white(2) * ub) * scale)
                        Dim g = Math.Max(0.0F, black + (white(3) * ur + white(4) * ug + white(5) * ub) * scale)
                        Dim b = Math.Max(0.0F, black + (white(6) * ur + white(7) * ug + white(8) * ub) * scale)
                        RawDecodeService.ApplyProfileTables(r, g, b, atClaimed)
                        r = (r - black) / scale + white(0) * er + white(1) * eg + white(2) * eb
                        g = (g - black) / scale + white(3) * er + white(4) * eg + white(5) * eb
                        b = (b - black) / scale + white(6) * er + white(7) * eg + white(8) * eb
                        If calibration IsNot Nothing Then
                            Dim kr = calibration(0) * r + calibration(1) * g + calibration(2) * b
                            Dim kg = calibration(3) * r + calibration(4) * g + calibration(5) * b
                            Dim kb = calibration(6) * r + calibration(7) * g + calibration(8) * b
                            r = kr : g = kg : b = kb
                        End If
                        r = Clamp(r, 0.0F, 1.0F) : g = Clamp(g, 0.0F, 1.0F) : b = Clamp(b, 0.0F, 1.0F)
                        ToneByExtremes(r, g, b, tables.ImageFromScene, toGamma)
                        Dim nr = SampleTable(toGamma, Clamp(q(0) * r + q(1) * g + q(2) * b, 0.0F, 1.0F))
                        Dim ng = SampleTable(toGamma, Clamp(q(3) * r + q(4) * g + q(5) * b, 0.0F, 1.0F))
                        Dim nb = SampleTable(toGamma, Clamp(q(6) * r + q(7) * g + q(8) * b, 0.0F, 1.0F))
                        Dim tr = ir / CSng(size - 1), tg = gg, tb = bb
                        ApplyWhiteBalanceStage(tr, tg, tb, chain.WhiteBalanceMatrix, chain.WhiteBalanceRampIn, chain.WhiteBalanceRampOut,
                                               chain.WhiteBalanceRampProPhoto, toLinear, toGamma)
                        cube(o) = nr - tr : cube(o + 1) = ng - tg : cube(o + 2) = nb - tb
                        i += 6 : o += 3
                    Next
                End Sub)
            Return cube
        End Function

        ''' <summary>Addiert den Abstand aus dem Wuerfel, gelesen an der Farbe VOR der Stufe des
        ''' Weissabgleichs (<paramref name="sr"/>, <paramref name="sg"/>, <paramref name="sb"/>).</summary>
        Private Shared Sub AddProfileCube(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                          sr As Single, sg As Single, sb As Single, cube As Single(), size As Integer)
            Dim last = size - 1
            Dim x = Clamp(sr, 0.0F, 1.0F) * last, y = Clamp(sg, 0.0F, 1.0F) * last, z = Clamp(sb, 0.0F, 1.0F) * last
            Dim x0 = Math.Min(CInt(Math.Floor(x)), last - 1), y0 = Math.Min(CInt(Math.Floor(y)), last - 1), z0 = Math.Min(CInt(Math.Floor(z)), last - 1)
            Dim fx = x - x0, fy = y - y0, fz = z - z0
            Dim row = size * 3, plane = size * row
            Dim a = z0 * plane + y0 * row + x0 * 3
            Dim w000 = (1.0F - fx) * (1.0F - fy) * (1.0F - fz), w100 = fx * (1.0F - fy) * (1.0F - fz)
            Dim w010 = (1.0F - fx) * fy * (1.0F - fz), w110 = fx * fy * (1.0F - fz)
            Dim w001 = (1.0F - fx) * (1.0F - fy) * fz, w101 = fx * (1.0F - fy) * fz
            Dim w011 = (1.0F - fx) * fy * fz, w111 = fx * fy * fz
            Dim b1 = a + row, c1 = a + plane, d1 = c1 + row
            rr = Clamp(rr + w000 * cube(a) + w100 * cube(a + 3) + w010 * cube(b1) + w110 * cube(b1 + 3) +
                       w001 * cube(c1) + w101 * cube(c1 + 3) + w011 * cube(d1) + w111 * cube(d1 + 3), 0.0F, 1.0F)
            gg = Clamp(gg + w000 * cube(a + 1) + w100 * cube(a + 4) + w010 * cube(b1 + 1) + w110 * cube(b1 + 4) +
                       w001 * cube(c1 + 1) + w101 * cube(c1 + 4) + w011 * cube(d1 + 1) + w111 * cube(d1 + 4), 0.0F, 1.0F)
            bb = Clamp(bb + w000 * cube(a + 2) + w100 * cube(a + 5) + w010 * cube(b1 + 2) + w110 * cube(b1 + 5) +
                       w001 * cube(c1 + 2) + w101 * cube(c1 + 5) + w011 * cube(d1 + 2) + w111 * cube(d1 + 5), 0.0F, 1.0F)
        End Sub

    End Class

End Namespace
