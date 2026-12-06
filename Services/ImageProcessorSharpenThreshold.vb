Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ' DIE RAUSCHSCHWELLE DER SCHAERFE (ImageAdjustments.SharpenNoiseThreshold).
    '
    ' Ohne Schwelle hebt die Schaerfe das Pixelrauschen glatter Flaechen genauso an wie die
    ' Zeichnung. Mit ihr wird je Bildpunkt gewichtet: was im Kontrast nicht ueber dem Rauschen des
    ' Bildes liegt, bleibt ungeschaerft, Kanten und Zeichnung darueber bekommen die volle Wirkung.
    ' Die Unschaerfemaske nimmt den Faktor auf ihre Verstaerkung, das Zurueckrechnen (ab seiner
    ' Fassung 1, ImageAdjustments.SharpenDeconvolutionModel) auf das Gewicht, mit dem das
    ' zurueckgerechnete Bild zum Original gemischt wird. Messung und Maske sind fuer beide
    ' dieselben; der Faktor auf die Schwelle ist bei der Unschaerfemaske der des Rezepts, beim
    ' Zurueckrechnen fest 1 (SharpenNoiseThresholdFactor).
    '
    ' DAS VERFAHREN folgt einem verbreiteten freien Verfahren der Aufnahmeschaerfung. Uebernommen sind
    ' Ablauf und Zahlen, der Code ist eigen:
    '   - EINE Schwelle fuer das ganze Bild, gemessen an seiner flachsten Stelle: Kacheln von 80
    '     Punkten im 80er Raster, ist keine flach genug, Kacheln von 40 im 10er Raster mit Nachsuche
    '     um die beste. Mass der Flachheit ist die Varianz durch den Mittelwert der Helligkeit L*,
    '     gezaehlt werden nur Kacheln mit L* 6,1 bis 61.
    '   - Die Schwelle ist die kleinste in Hundertsteln, bei der in dieser Kachel hoechstens ein
    '     Prozent der Punkte geschaerft wuerde.
    '   - Kontrast eines Punktes: Wurzel der Quadratsumme der Differenzen von L* im Abstand 1 und 2
    '     (waagerecht und senkrecht), durch 16.
    '   - Faktor: ein Sigmoid, halb bei der Schwelle, fast voll beim Doppelten; die Maske danach mit
    '     Sigma 2 weichgezeichnet (gestutzte Gaussglocke, drei Sigma, Rand fortgesetzt).
    ' Abweichend vom Vorbild: L* aus dem fertigen sRGB-Bild am Eingang der Stufe (nicht aus dem
    ' linearen Arbeitsbild), keine eigene Maske um ausgefressene Lichter.
    '
    ' GEMESSEN WIRD AUF DEM EINGANG DER STUFE, bei jeder Rechnung (ApplyDetailAdjustmentStagesCore).
    ' Szene, Zoom-Detail und Ausgabe rechnen dort immer das ganze Bild; der Ausschnitt der Ansicht
    ' aendert also nichts. Die verkleinerte Szene misst auf ihrem eigenen Bild: die Regel "hoechstens
    ' ein Prozent der flachsten Kachel" gilt dort genauso. Die Kartenanzeige im Reglerzug misst nicht
    ' (sie liest nichts zurueck), sie nimmt die Zahl der letzten Szene (SceneNoiseLimitFor). Liegt
    ' das Bild in der Kette auf der Karte, misst die Karte (ImageProcessorSharpenThresholdGpu.vb):
    ' die Statistik der Kacheln dort, die Schwelle der gewaehlten Kachel mit dem Code hier.
    '
    ' Der Faktor des Rezepts multipliziert die Schwelle: 100 ist die Stellung des Vorbilds, 75 der
    ' Stand ab Werk (gemessen an neun Aufnahmen, ISO 150 bis 12800: Rauschzuwachs glatter Flaechen
    ' 42 auf 7 Prozent, feine Zeichnung gehalten, Kanten gleich schmal).
    Partial Public Class ImageProcessor

        ''' <summary>Grenzen der Kachelsuche, in L* (die Zahlen des Vorbilds stehen in 16-Bit-L*,
        ''' daher die Teilung durch 327,68).</summary>
        Private Const NoiseTileMinLightness As Single = 2000.0F / 327.68F
        Private Const NoiseTileMaxLightness As Single = 20000.0F / 327.68F
        Private Const NoiseTileMinIndex As Single = 0.5F / 327.68F
        Private Const NoiseTileFlatEnough As Single = 1.0F / 327.68F
        Private Const NoiseTileFlatEnoughFine As Single = 8.0F / 327.68F
        Private Const NoiseTileCoarse As Integer = 80
        Private Const NoiseTileFine As Integer = 40
        Private Const NoiseTileFineStep As Integer = NoiseTileFine \ 4
        ''' <summary>Sigma der Weichzeichnung der Maske und ihre Reichweite (drei Sigma).</summary>
        Friend Const SharpenNoiseMaskSigma As Single = 2.0F
        Friend Const SharpenNoiseMaskReach As Integer = 6

        ''' <summary>Wo die Schwelle gemessen wurde: Kachel und Flachheit, fuer Protokoll und
        ''' Pruefstand. <see cref="Limit"/> 0 heisst: keine Kachel flach genug, dann ohne Schwelle.
        ''' <see cref="NextBest"/>: die Schwelle kommt aus der flachsten Kachel der feinen Nachsuche,
        ''' obwohl sie nicht flach genug war (nur Fassung 1, MeasureSharpenNoiseBeforeChain);
        ''' <see cref="TileSize"/> 0: keine gueltige Kachel im Bild.</summary>
        Friend Structure SharpenNoiseMeasurement
            Public Limit As Single
            Public TileX As Integer
            Public TileY As Integer
            Public TileSize As Integer
            Public Index As Single
            Public NextBest As Boolean
        End Structure

        ''' <summary>Rechnet die Schaerfe dieses Rezepts mit Rauschschwelle? Die Unschaerfemaske
        ''' immer, das Zurueckrechnen ab seiner Fassung 1 (ImageAdjustments.SharpenDeconvolutionModel;
        ''' ein Rezept mit Fassung 0 rechnet bitgleich wie zuvor ohne), der Hochpass nie.</summary>
        Friend Shared Function SharpenNoiseThresholdApplies(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.Sharpness <= 0 OrElse adj.SharpenNoiseThreshold <= 0 Then Return False
            Select Case adj.SharpenMethod
                Case SharpenMethod.UnsharpMask : Return True
                Case SharpenMethod.Deconvolution : Return adj.SharpenDeconvolutionModel >= 1
                Case Else : Return False
            End Select
        End Function

        ''' <summary>Der feste Faktor der Schwelle fuer das Zurueckrechnen: die Stellung des
        ''' Vorbilds. Gemessen am Bestand (Farbrauschen 25) steigt das Rauschen glatter Flaechen damit
        ''' um 8 Prozent statt 18 mit dem Faktor 0,75 der Unschaerfemaske, bei gleicher feiner
        ''' Zeichnung.</summary>
        Friend Const DeconvolutionNoiseThresholdFactor As Single = 1.0F

        ''' <summary>Der Faktor auf die gemessene Schwelle: fuer die Unschaerfemaske der des Rezepts
        ''' (SharpenNoiseThreshold in Prozent), fuer das Zurueckrechnen fest
        ''' <see cref="DeconvolutionNoiseThresholdFactor"/>; dort schaltet das Feld des Rezepts die
        ''' Schwelle nur ein (groesser 0) oder aus.</summary>
        Friend Shared Function SharpenNoiseThresholdFactor(adj As ImageAdjustments) As Single
            If adj.SharpenMethod = SharpenMethod.Deconvolution Then Return DeconvolutionNoiseThresholdFactor
            Return adj.SharpenNoiseThreshold / 100.0F
        End Function

        ''' <summary>Die Schwelle in L* fuer dieses Bild (ohne den Faktor des Rezepts), 0 wenn keine
        ''' Stelle flach genug ist oder das Bild kein 8-Bit-RGBA ist.</summary>
        Friend Shared Function MeasureSharpenNoiseLimit(bitmap As SKBitmap) As Single
            Return MeasureSharpenNoise(bitmap).Limit
        End Function

        ''' <summary><see cref="MeasureSharpenNoiseLimit"/> samt der Kachel, an der gemessen wurde.</summary>
        Friend Shared Function MeasureSharpenNoise(bitmap As SKBitmap) As SharpenNoiseMeasurement
            Return MeasureSharpenNoiseCore(bitmap, allowNextBest:=False)
        End Function

        ''' <summary>Die Messung der Fassung 1 (ImageAdjustments.SharpenNoiseThresholdModel) auf dem
        ''' Bild vor der Punktkette: dieselbe Suche, aber findet die feine Nachsuche keine Kachel
        ''' unter der Flachheitsgrenze, gilt ihre flachste (<see cref="SharpenNoiseMeasurement.NextBest"/>).
        ''' Wo die Suche eine flach genuge Kachel findet, ist das Ergebnis dasselbe wie
        ''' <see cref="MeasureSharpenNoise"/>.</summary>
        Friend Shared Function MeasureSharpenNoiseBeforeChain(bitmap As SKBitmap) As SharpenNoiseMeasurement
            Return MeasureSharpenNoiseCore(bitmap, allowNextBest:=True)
        End Function

        Private Shared Function MeasureSharpenNoiseCore(bitmap As SKBitmap, allowNextBest As Boolean) As SharpenNoiseMeasurement
            Dim result As New SharpenNoiseMeasurement()
            If bitmap Is Nothing OrElse bitmap.Width < 5 OrElse bitmap.Height < 5 Then Return result
            Dim buf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            Dim lightness As Single() = Nothing
            Try
                If Not TryRentRgbaLikeBuffer(bitmap, buf, length, stride, ri, gi, bi, ai) Then Return result
                lightness = LightnessPlane(buf, stride, ri, gi, bi, ai, bitmap.Width, bitmap.Height)
                Return FindNoiseLimit(lightness, bitmap.Width, bitmap.Height, allowNextBest)
            Finally
                ReturnPooledBuffer(buf)
                If lightness IsNot Nothing Then PlanePool(Of Single).Return(lightness)
            End Try
        End Function

        ''' <summary>Die Maske zur Schwelle <paramref name="limit"/> (schon mit dem Faktor des
        ''' Rezepts) fuer ein 8-Bit-Bild: ein Faktor 0 bis 1 je Bildpunkt, zeilenweise. Gehoert dem
        ''' Aufrufer und geht ueber PlanePool(Of Single).Return zurueck; Nothing ohne Schwelle.</summary>
        Friend Shared Function SharpenNoiseMaskOf(bitmap As SKBitmap, limit As Single) As Single()
            If bitmap Is Nothing OrElse limit <= 0 Then Return Nothing
            Dim buf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            Try
                If Not TryRentRgbaLikeBuffer(bitmap, buf, length, stride, ri, gi, bi, ai) Then Return Nothing
                Return BuildSharpenNoiseMask(buf, stride, ri, gi, bi, ai, bitmap.Width, bitmap.Height, limit)
            Finally
                ReturnPooledBuffer(buf)
            End Try
        End Function

        ''' <summary>Die Maske aus einem gemieteten Puffer (siehe <see cref="SharpenNoiseMaskOf"/>).</summary>
        Private Shared Function BuildSharpenNoiseMask(buf As Byte(), stride As Integer, ri As Integer, gi As Integer,
                                                      bi As Integer, ai As Integer, w As Integer, h As Integer,
                                                      limit As Single) As Single()
            If limit <= 0 OrElse w < 5 OrElse h < 5 Then Return Nothing
            Dim lightness = LightnessPlane(buf, stride, ri, gi, bi, ai, w, h)
            Dim raw = PlanePool(Of Single).Rent(w * h)
            Try
                ForEachRow(w, h,
                    Sub(y)
                        Dim yy = Math.Clamp(y, 2, h - 3)
                        Dim at = y * w
                        For x = 0 To w - 1
                            ' Punkte naeher als zwei am Rand lesen den Kontrast des naechsten inneren.
                            Dim xx = Math.Clamp(x, 2, w - 3)
                            raw(at + x) = NoiseBlendFactor(PointContrast(lightness, w, xx, yy), limit)
                        Next
                    End Sub)
                Return BlurNoiseMask(raw, w, h)
            Finally
                PlanePool(Of Single).Return(lightness)
                PlanePool(Of Single).Return(raw)
            End Try
        End Function

        ' ── Bausteine ────────────────────────────────────────────────────────────

        ''' <summary>sRGB-Byte nach linearem Licht, einmal als Tabelle.</summary>
        Private Shared ReadOnly NoiseLinearTable As Single() = BuildNoiseLinearTable()

        Private Shared Function BuildNoiseLinearTable() As Single()
            Dim table = New Single(255) {}
            For i = 0 To 255
                Dim c = i / 255.0F
                table(i) = If(c <= 0.04045F, c / 12.92F, MathF.Pow((c + 0.055F) / 1.055F, 2.4F))
            Next
            Return table
        End Function

        ''' <summary>L* aus der relativen Helligkeit Y (0 bis 1).</summary>
        Friend Shared Function LightnessFromLuminance(luminance As Single) As Single
            Dim f = If(luminance > 0.008856F, MathF.Cbrt(Math.Max(luminance, 0.0F)), 7.787F * luminance + 16.0F / 116.0F)
            Return 116.0F * f - 16.0F
        End Function

        ''' <summary>L* je Bildpunkt (Rec.-709-Gewichte auf linearem Licht). Gemietet.</summary>
        Private Shared Function LightnessPlane(buf As Byte(), stride As Integer, ri As Integer, gi As Integer,
                                               bi As Integer, ai As Integer, w As Integer, h As Integer) As Single()
            Dim plane = PlanePool(Of Single).Rent(w * h)
            Dim lin = NoiseLinearTable
            ForEachRow(w, h,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim at = y * w
                    For x = 0 To w - 1
                        Dim r As Integer, g As Integer, b As Integer, a As Integer
                        ReadUnpremultiplied(buf, rowOffset + x * 4, ri, gi, bi, ai, r, g, b, a)
                        plane(at + x) = LightnessFromLuminance(0.2126F * lin(r) + 0.7152F * lin(g) + 0.0722F * lin(b))
                    Next
                End Sub)
            Return plane
        End Function

        ''' <summary>Der Sigmoid: halb bei der Schwelle, fast voll beim Doppelten.</summary>
        Friend Shared Function NoiseBlendFactor(contrast As Single, threshold As Single) As Single
            Dim x = -16.0F + (16.0F / threshold) * contrast
            Return 0.5F * (1.0F + x / MathF.Sqrt(1.0F + x * x))
        End Function

        ''' <summary>Kontrast an (x, y): Differenzen im Abstand 1 und 2, durch 16. Der Punkt muss
        ''' mindestens zwei vom Rand entfernt liegen.</summary>
        Private Shared Function PointContrast(l As Single(), w As Integer, x As Integer, y As Integer) As Single
            Dim dx1 = l(y * w + x + 1) - l(y * w + x - 1)
            Dim dy1 = l((y + 1) * w + x) - l((y - 1) * w + x)
            Dim dx2 = l(y * w + x + 2) - l(y * w + x - 2)
            Dim dy2 = l((y + 2) * w + x) - l((y - 2) * w + x)
            Return MathF.Sqrt(dx1 * dx1 + dy1 * dy1 + dx2 * dx2 + dy2 * dy2) * 0.0625F
        End Function

        ''' <summary>Weichzeichnet die Maske: gestutzte Gaussglocke, erst je Zeile, dann je Spalte,
        ''' Rand fortgesetzt. Die Karte rechnet dieselben Gewichte (SharpenNoiseMaskWeights).</summary>
        Private Shared Function BlurNoiseMask(plane As Single(), w As Integer, h As Integer) As Single()
            Dim k = SharpenNoiseMaskWeights()
            Dim r = SharpenNoiseMaskReach
            Dim rows = PlanePool(Of Single).Rent(w * h)
            Dim result = PlanePool(Of Single).Rent(w * h)
            Try
                ForEachRow(w, h,
                    Sub(y)
                        Dim at = y * w
                        For x = 0 To w - 1
                            Dim sum = 0.0F
                            For i = -r To r
                                sum += k(i + r) * plane(at + Math.Clamp(x + i, 0, w - 1))
                            Next
                            rows(at + x) = sum
                        Next
                    End Sub)
                ForEachRow(w, h,
                    Sub(y)
                        Dim at = y * w
                        For x = 0 To w - 1
                            Dim sum = 0.0F
                            For i = -r To r
                                sum += k(i + r) * rows(Math.Clamp(y + i, 0, h - 1) * w + x)
                            Next
                            result(at + x) = sum
                        Next
                    End Sub)
                Return result
            Finally
                PlanePool(Of Single).Return(rows)
            End Try
        End Function

        ''' <summary>Die 13 Gewichte der Weichzeichnung der Maske, Summe 1.</summary>
        Friend Shared Function SharpenNoiseMaskWeights() As Single()
            Dim r = SharpenNoiseMaskReach
            Dim sigma = SharpenNoiseMaskSigma
            Dim k = New Single(2 * r) {}
            Dim sum = 0.0F
            For i = -r To r
                k(i + r) = MathF.Exp(-i * i / (2 * sigma * sigma))
                sum += k(i + r)
            Next
            For i = 0 To k.Length - 1
                k(i) /= sum
            Next
            Return k
        End Function

        ' ── Die Suche nach der flachsten Stelle ─────────────────────────────────

        ''' <summary>Flachheit einer Kachel: Varianz durch Mittelwert von L*. Unendlich ausserhalb der
        ''' Helligkeitsgrenzen oder unter der Mindestvarianz (eine leere oder abgeschnittene Flaeche
        ''' ist nicht flach, sondern ohne Rauschen).</summary>
        Private Shared Function NoiseTileIndex(l As Single(), w As Integer, x0 As Integer, y0 As Integer, size As Integer) As Single
            Dim n As Single = size * size
            Dim sum = 0.0F
            For y = y0 To y0 + size - 1
                Dim rowSum = 0.0F
                For x = x0 To x0 + size - 1
                    rowSum += l(y * w + x)
                Next
                sum += rowSum
            Next
            Dim avg = sum / n
            If Not (avg >= NoiseTileMinLightness AndAlso avg <= NoiseTileMaxLightness) Then Return Single.PositiveInfinity
            Dim variance = 0.0F
            For y = y0 To y0 + size - 1
                Dim rowSum = 0.0F
                For x = x0 To x0 + size - 1
                    Dim d = l(y * w + x) - avg
                    rowSum += d * d
                Next
                variance += rowSum
            Next
            Dim index = variance / (n * avg)
            Return If(index < NoiseTileMinIndex, Single.PositiveInfinity, index)
        End Function

        ''' <summary>Die flachste der Kacheln an <paramref name="origins"/>; -1, wenn keine zaehlt.
        ''' Bei Gleichstand gewinnt die erste.</summary>
        Private Shared Function FlattestNoiseTile(l As Single(), w As Integer, size As Integer,
                                                  origins As List(Of (X As Integer, Y As Integer)),
                                                  ByRef index As Single) As Integer
            Dim values = New Single(origins.Count - 1) {}
            Parallel.For(0, origins.Count, Sub(i) values(i) = NoiseTileIndex(l, w, origins(i).X, origins(i).Y, size))
            Dim best = -1
            For i = 0 To values.Length - 1
                If Single.IsFinite(values(i)) AndAlso (best < 0 OrElse values(i) < values(best)) Then best = i
            Next
            index = If(best < 0, Single.NaN, values(best))
            Return best
        End Function

        ''' <summary>Die kleinste Schwelle in Hundertsteln, bei der in der Kachel hoechstens ein
        ''' Prozent der Punkte (ohne den Rand von zwei) geschaerft wuerde.</summary>
        Private Shared Function NoiseTileThreshold(l As Single(), w As Integer, x0 As Integer, y0 As Integer, size As Integer) As Single
            Dim inner = size - 4
            Dim contrasts As New List(Of Single)(inner * inner)
            For y = y0 + 2 To y0 + size - 3
                For x = x0 + 2 To x0 + size - 3
                    contrasts.Add(PointContrast(l, w, x, y))
                Next
            Next
            Dim limit As Single = inner * inner / 100.0F
            Dim t = 1
            While t < 100
                Dim threshold = t / 100.0F
                Dim sum = 0.0F
                For Each value In contrasts
                    sum += NoiseBlendFactor(value, threshold)
                Next
                If sum <= limit Then Exit While
                t += 1
            End While
            Return t / 100.0F
        End Function

        Private Shared Function NoiseTileGrid(w As Integer, h As Integer, size As Integer, stepSize As Integer,
                                              trim As Integer) As List(Of (X As Integer, Y As Integer))
            Dim countX = Math.Max(w \ stepSize - trim, 0), countY = Math.Max(h \ stepSize - trim, 0)
            Dim grid As New List(Of (X As Integer, Y As Integer))()
            For j = 0 To countY - 1
                For i = 0 To countX - 1
                    If i * stepSize + size <= w AndAlso j * stepSize + size <= h Then grid.Add((i * stepSize, j * stepSize))
                Next
            Next
            Return grid
        End Function

        ''' <summary>Die Schwelle aus der flachsten Kachel: erst grob, dann fein mit Nachsuche.
        ''' <paramref name="allowNextBest"/> (Fassung 1): ist die beste Kachel der Nachsuche nicht flach
        ''' genug, gilt sie trotzdem. Gemessen am 2026-12-06 scheiterten alle leeren Suchen an dieser
        ''' Grenze (beste Kachel 8,2 bis 18,5 gegen 8), nie am Helligkeitsfenster.</summary>
        Private Shared Function FindNoiseLimit(l As Single(), w As Integer, h As Integer,
                                               Optional allowNextBest As Boolean = False) As SharpenNoiseMeasurement
            Dim result As New SharpenNoiseMeasurement()
            Dim coarse = NoiseTileGrid(w, h, NoiseTileCoarse, NoiseTileCoarse, 0)
            Dim coarseIndex As Single
            Dim coarseBest = FlattestNoiseTile(l, w, NoiseTileCoarse, coarse, coarseIndex)
            If coarseBest >= 0 AndAlso coarseIndex <= NoiseTileFlatEnough Then
                result.TileX = coarse(coarseBest).X : result.TileY = coarse(coarseBest).Y
                result.TileSize = NoiseTileCoarse : result.Index = coarseIndex
                result.Limit = NoiseTileThreshold(l, w, result.TileX, result.TileY, NoiseTileCoarse)
                Return result
            End If
            Dim fine = NoiseTileGrid(w, h, NoiseTileFine, NoiseTileFineStep, 3)
            Dim fineIndex As Single
            Dim fineBest = FlattestNoiseTile(l, w, NoiseTileFine, fine, fineIndex)
            If fineBest < 0 Then Return result
            Dim bx = fine(fineBest).X, by = fine(fineBest).Y
            Dim x0 = Math.Max(bx - NoiseTileFineStep, 0), y0 = Math.Max(by - NoiseTileFineStep, 0)
            Dim x1 = Math.Min(bx + NoiseTileFineStep, Math.Max(w - NoiseTileFine, 0))
            Dim y1 = Math.Min(by + NoiseTileFineStep, Math.Max(h - NoiseTileFine, 0))
            Dim around As New List(Of (X As Integer, Y As Integer))()
            For y = y0 To y1
                For x = x0 To x1
                    around.Add((x, y))
                Next
            Next
            Dim aroundIndex As Single
            Dim aroundBest = FlattestNoiseTile(l, w, NoiseTileFine, around, aroundIndex)
            If aroundBest >= 0 AndAlso (aroundIndex <= NoiseTileFlatEnoughFine OrElse allowNextBest) Then
                result.TileX = around(aroundBest).X : result.TileY = around(aroundBest).Y
                result.TileSize = NoiseTileFine : result.Index = aroundIndex
                result.NextBest = aroundIndex > NoiseTileFlatEnoughFine
                result.Limit = NoiseTileThreshold(l, w, result.TileX, result.TileY, NoiseTileFine)
            End If
            Return result
        End Function

        ' ── Die Zahl der letzten Szene fuer die Kartenanzeige ─────────────────────

        Private Shared ReadOnly _sceneNoiseLimits As New Dictionary(Of String, Single)(StringComparer.Ordinal)
        Private Const SceneNoiseLimitsKept As Integer = 8

        ''' <summary>Merkt die gemessene Schwelle einer Szene oder eines Zoom-Details (nur dort ist
        ''' _detailSourceKey gesetzt), unter Quelle, Groesse und Stempel des Eingangs.</summary>
        Private Shared Sub RememberSceneNoiseLimit(limit As Single, stageInput As SKBitmap)
            Dim key = _detailSourceKey
            If key Is Nothing OrElse stageInput Is Nothing Then Return
            Dim parts = key.Split("|"c)
            If parts.Length < 3 Then Return
            Dim name = $"{parts(0)}|{parts(1)}|{parts(2)}"
            SyncLock _sceneNoiseLimits
                If _sceneNoiseLimits.Count >= SceneNoiseLimitsKept AndAlso Not _sceneNoiseLimits.ContainsKey(name) Then _sceneNoiseLimits.Clear()
                _sceneNoiseLimits(name) = limit
            End SyncLock
        End Sub

        ''' <summary>Die Schwelle, die die Szene zuletzt auf diesem Ausgangsbild gemessen hat (ohne den
        ''' Faktor des Rezepts); Nothing, wenn sie noch nie gemessen hat. Im Zug aendert sich das Bild
        ''' vor der Schaerfe, die Zahl bleibt die der letzten Szene; nach dem Loslassen misst die
        ''' Szene neu.</summary>
        Friend Shared Function SceneNoiseLimitFor(sourceIdentityValue As Long, width As Integer, height As Integer,
                                                  sourceStamp As Long) As Single?
            Dim name = $"{sourceIdentityValue}|{width}x{height}|{sourceStamp}"
            SyncLock _sceneNoiseLimits
                Dim value As Single
                If _sceneNoiseLimits.TryGetValue(name, value) Then Return value
            End SyncLock
            Return Nothing
        End Function

        ' ── Die gemessene Schwelle zum Eingang der Schaerfe ─────────────────────────
        '
        ' Bei jedem Schritt an Schaerfe, Koernung, Vignette oder Tilt-Shift lag vor der Schaerfe
        ' dasselbe Bild, und die Messung lief trotzdem neu (Bestandsaufnahme 2026-12-05: 17 bis 21 ms
        ' an der Vorschau, auf beiden Wegen). Der Eingang ist bestimmt durch das Bild vor den
        ' Detailstufen (_detailSourceKey: Quelle, Stempel, Rezept bis zur Punktkette), die Stufen davor
        ' und den Weg, auf dem sie rechneten (die Karte weicht in Bruchteilen ab). Der Schluessel ist
        ' das ganze Rezept vor den Masken, darin nur die Stufen ab der Schaerfe neutralisiert: wie beim
        ' Tonspeicher kostet ein vergessenes Feld nur einen Treffer, nie ein falsches Bild. Ohne
        ' _detailSourceKey (Export, Stapel, Ebenen) wird gemessen wie bisher.

        Private Shared ReadOnly _sharpenInputLimits As New Dictionary(Of String, Single)(StringComparer.Ordinal)
        Private Const SharpenInputLimitsKept As Integer = 8

        ''' <summary>Die Schwelle des Eingangs der Schaerfe: gemerkt, wenn derselbe Eingang schon
        ''' gemessen wurde, sonst gemessen (<see cref="MeasureSharpenNoiseLimit"/>).</summary>
        Private Shared Function MeasureSharpenNoiseLimitCached(stageInput As SKBitmap, adj As ImageAdjustments) As Single
            Dim key = SharpenInputKey(stageInput, adj)
            If key IsNot Nothing Then
                SyncLock _sharpenInputLimits
                    Dim known As Single
                    If _sharpenInputLimits.TryGetValue(key, known) Then Return known
                End SyncLock
            End If
            Dim limit = MeasureSharpenNoiseLimit(stageInput)
            If key IsNot Nothing Then
                SyncLock _sharpenInputLimits
                    If _sharpenInputLimits.Count >= SharpenInputLimitsKept AndAlso Not _sharpenInputLimits.ContainsKey(key) Then _sharpenInputLimits.Clear()
                    _sharpenInputLimits(key) = limit
                End SyncLock
            End If
            Return limit
        End Function

        ''' <summary>Dasselbe auf der Karte, solange das Bild dort liegt (Plan
        ''' GRAFIKKARTE_UND_PROZESSOR.md, Schritt 2): gemessen mit MeasureSharpenNoiseOnGpu in der
        ''' Sitzung der Detailstufen, ohne das Bild heimzuholen. Der Schluessel traegt den Weg der
        ''' Messung mit, weil die Karte bei fast gleich flachen Kacheln eine andere waehlen kann.
        ''' Nothing, wenn die Karte nicht messen kann; dann misst der Aufrufer auf dem Prozessor.</summary>
        Private Shared Function MeasureSharpenNoiseLimitCachedOnGpu(session As GpuDetailSession, stageInput As SKBitmap,
                                                                    adj As ImageAdjustments) As Single?
            Dim key = SharpenInputKey(stageInput, adj)
            Dim gpuKey = If(key Is Nothing, Nothing, key & "#Karte")
            If gpuKey IsNot Nothing Then
                SyncLock _sharpenInputLimits
                    Dim known As Single
                    If _sharpenInputLimits.TryGetValue(gpuKey, known) Then Return known
                End SyncLock
            End If
            Dim measured As SharpenNoiseMeasurement? = Nothing
            If Not session.TryMeasure(Of SharpenNoiseMeasurement?)(stageInput, AddressOf MeasureSharpenNoiseOnGpu, measured) OrElse
               Not measured.HasValue Then
                NoteGpuFallback("Rauschschwelle der Schaerfe: Messung auf der Grafikkarte gescheitert, misst auf dem Prozessor")
                Return Nothing
            End If
            Dim limit = measured.Value.Limit
            If gpuKey IsNot Nothing Then
                SyncLock _sharpenInputLimits
                    If _sharpenInputLimits.Count >= SharpenInputLimitsKept AndAlso Not _sharpenInputLimits.ContainsKey(gpuKey) Then _sharpenInputLimits.Clear()
                    _sharpenInputLimits(gpuKey) = limit
                End SyncLock
            End If
            Return limit
        End Function

        ''' <summary>Der Schluessel des Eingangs der Schaerfe, oder Nothing ohne benannten Eingang der
        ''' Detailstufen.</summary>
        Private Shared Function SharpenInputKey(stageInput As SKBitmap, adj As ImageAdjustments) As String
            Dim detailKey = _detailSourceKey
            If detailKey Is Nothing OrElse stageInput Is Nothing OrElse adj Is Nothing Then Return Nothing
            Dim state = adj.Clone()
            Dim neutral = New ImageAdjustments()
            ' Nur was HINTER der Messung rechnet (ApplyDetailAdjustmentStagesCore).
            state.Sharpness = neutral.Sharpness : state.SharpenRadius = neutral.SharpenRadius
            state.SharpenDetail = neutral.SharpenDetail : state.SharpenMasking = neutral.SharpenMasking
            state.SharpenMethod = neutral.SharpenMethod : state.SharpnessAtOutputScale = neutral.SharpnessAtOutputScale
            state.SharpenNoiseThreshold = neutral.SharpenNoiseThreshold
            state.SharpenNoiseThresholdModel = neutral.SharpenNoiseThresholdModel
            state.SharpenDeconvolutionModel = neutral.SharpenDeconvolutionModel
            state.TiltShiftAmount = neutral.TiltShiftAmount : state.TiltShiftAngle = neutral.TiltShiftAngle
            state.TiltShiftCenterX = neutral.TiltShiftCenterX : state.TiltShiftCenterY = neutral.TiltShiftCenterY
            state.TiltShiftFocus = neutral.TiltShiftFocus : state.TiltShiftTransition = neutral.TiltShiftTransition
            state.Vignette = neutral.Vignette : state.VignetteTransition = neutral.VignetteTransition
            state.VignetteRoundness = neutral.VignetteRoundness : state.VignetteFeather = neutral.VignetteFeather
            state.VignetteCenterX = neutral.VignetteCenterX : state.VignetteCenterY = neutral.VignetteCenterY
            state.VignetteStyle = neutral.VignetteStyle
            state.Grain = neutral.Grain : state.GrainSize = neutral.GrainSize
            state.GrainFrequency = neutral.GrainFrequency : state.GrainColor = neutral.GrainColor
            state.GrainModel = neutral.GrainModel
            state.AddNoise = neutral.AddNoise
            Return String.Join("#", detailKey, $"{stageInput.Width}x{stageInput.Height}",
                               $"karte={GpuImageService.Enabled}|{GpuMinimumPixels}", ComputeBaseKeyBeforeMasks(state))
        End Function

    End Class

End Namespace
