Imports System
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ' DIE RAUSCHSCHWELLE DER SCHAERFE AUF DER KARTE (Plan GRAFIKKARTE_UND_PROZESSOR.md, Schritt 2).
    '
    ' Vorher holte die Messung (ImageProcessorSharpenThreshold.vb) das Bild mitten in der Kette von der
    ' Karte und lud es danach fuer die Schaerfe wieder hoch: an jeder RAW ohne Rezept einmal hin und
    ' her. Jetzt rechnet die Karte die Statistik der Kacheln, zurueck kommt nur ein kleines Feld.
    '
    ' WAS DIE KARTE RECHNET, und was der Prozessor: L* je Bildpunkt und die Summen je Kachel sind
    ' Gleitkomma auf der Karte. Sie weichen in den letzten Stellen von der Rechnung des Prozessors ab
    ' (Kubikwurzel, Reihenfolge der Summen). Sie dienen nur der WAHL der flachsten Kachel; bei einem
    ' fast gleichen Paar kann die Karte die andere waehlen. Die Schwelle selbst rechnet der Prozessor
    ' mit genau seinem Code (NoiseTileThreshold) auf den zurueckgelesenen Bildpunkten der gewaehlten
    ' Kachel, die feine Nachsuche ebenso. Bei gleicher Kachel ist die Schwelle also dieselbe Zahl.
    '
    ' DIE VARIANZ JE KACHEL entsteht aus Bloecken von der Hoehe eines Rasterschritts: je Block Mittel
    ' und zentrierte Quadratsumme, die Kachel daraus mit der Zerlegung
    ' Summe (L - m)^2 = Summe Block (QS_b + n_b (m_b - m)^2). Rechnerisch genau dasselbe wie die zwei
    ' Durchgaenge des Prozessors, nur ohne dass eine Zeile in mehreren Kacheln je eigen gerechnet
    ' werden muss (die feinen Kacheln ueberlappen sich viermal).
    '
    ' DIE QUADRATSUMMEN STEHEN ALS MITTEL IN DEN FLAECHEN, nicht als Summe. Die Zwischenflaechen sind
    ' halbe Gleitkomma (NewFloatSurface), deren groesster Wert 65504 ist; die Quadratsumme einer
    ' Zeile von 80 Punkten erreicht an einer kontrastreichen Kachel 800000, die eines Blocks das
    ' Achtzigfache. Die Karte (RTX 5060) setzt solche Werte beim Schreiben auf 65504, Skia auf dem
    ' Prozessor (Pruefmodus) rechnet sie ohne Begrenzung in die 16 Bit um, ab 131072 kommt
    ' Unsinn heraus (gemessen: 131072 wird 0, eine Million wird -0,0002). Daher die rund
    ' 3000fach zu kleine Varianz im Pruefmodus; auf der Karte kamen unruhige Kacheln zu flach
    ' heraus (an den gemessenen Bildern nie als flachste, die Schwelle stimmte dort also). Jetzt schreibt die Zeile das Vierfache des Mittels von
    ' (L - m)^2, der Block das Mittel seiner Zeilen; L* und m liegen zwischen 0 und 100, also
    ' bleibt jeder Wert unter 40000. Der Faktor 4 haelt kleine Varianzen ueber dem Bereich der
    ' subnormalen Zahlen, die Skia auf dem Prozessor beim Schreiben auf 0 setzt.
    Partial Public Class ImageProcessor

        ''' <summary>Wie oft die Schwelle auf der Karte gemessen wurde; fuer den Pruefstand.</summary>
        Friend Shared SharpenNoiseMeasuredOnGpu As Integer

        ''' <summary>Laengste Kachelkante, die die Shader-Schleifen koennen.</summary>
        Private Const NoiseTileGpuMaxSize As Integer = 80

        ''' <summary>Faktor auf dem Mittel von (L - m)^2 in den Zwischenflaechen (Uniform
        ''' squareScale von NoiseCenteredRowsShader).</summary>
        Private Const NoiseSquareMeanScale As Double = 4.0

        ''' <summary>Misst die Schwelle auf der Karte (oder im Pruefmodus ueber Skia auf dem Prozessor,
        ''' <paramref name="gr"/> Nothing). Nothing, wenn eine Flaeche nicht anlegbar ist oder das
        ''' Zuruecklesen scheitert; dann misst der Aufrufer auf dem Prozessor.</summary>
        Friend Shared Function MeasureSharpenNoiseOnGpu(gr As GRContext, image As SKImage) As SharpenNoiseMeasurement?
            Return MeasureSharpenNoiseOnGpuCore(gr, image, allowNextBest:=False)
        End Function

        ''' <summary>Die Messung der Fassung 1 auf der Karte, mit derselben Ersatzregel wie
        ''' MeasureSharpenNoiseBeforeChain: die Wahl der Kachel trifft die Karte, die Schwelle rechnet
        ''' der Prozessor.</summary>
        Friend Shared Function MeasureSharpenNoiseBeforeChainOnGpu(gr As GRContext, image As SKImage) As SharpenNoiseMeasurement?
            Return MeasureSharpenNoiseOnGpuCore(gr, image, allowNextBest:=True)
        End Function

        Private Shared Function MeasureSharpenNoiseOnGpuCore(gr As GRContext, image As SKImage, allowNextBest As Boolean) As SharpenNoiseMeasurement?
            Dim result As New SharpenNoiseMeasurement()
            If image Is Nothing Then Return Nothing
            Dim w = image.Width, h = image.Height
            If w < 5 OrElse h < 5 Then Return result
            Using linear = EpsilonTableImage(NoiseLinearTable)
                ' Grob: Kacheln von 80 im 80er Raster.
                Dim coarse = NoiseTileGrid(w, h, NoiseTileCoarse, NoiseTileCoarse, 0)
                Dim coarseIndex = Single.NaN
                Dim coarseBest = -1
                If coarse.Count > 0 Then
                    Dim indices = NoiseTileIndicesOnGpu(gr, image, linear, coarse, NoiseTileCoarse, NoiseTileCoarse)
                    If indices Is Nothing Then Return Nothing
                    coarseBest = FlattestOf(indices, coarseIndex)
                End If
                If coarseBest >= 0 AndAlso coarseIndex <= NoiseTileFlatEnough Then
                    Dim tile = coarse(coarseBest)
                    Dim region = ReadNoiseRegion(gr, image, tile.X, tile.Y, NoiseTileCoarse, NoiseTileCoarse)
                    If region Is Nothing Then Return Nothing
                    Try
                        result.TileX = tile.X : result.TileY = tile.Y
                        result.TileSize = NoiseTileCoarse : result.Index = coarseIndex
                        result.Limit = NoiseTileThreshold(region, NoiseTileCoarse, 0, 0, NoiseTileCoarse)
                    Finally
                        PlanePool(Of Single).Return(region)
                    End Try
                    Threading.Interlocked.Increment(SharpenNoiseMeasuredOnGpu)
                    Return result
                End If

                ' Fein: Kacheln von 40 im 10er Raster, dann die Nachsuche um die beste.
                Dim fine = NoiseTileGrid(w, h, NoiseTileFine, NoiseTileFineStep, 3)
                If fine.Count = 0 Then
                    Threading.Interlocked.Increment(SharpenNoiseMeasuredOnGpu)
                    Return result
                End If
                Dim fineIndices = NoiseTileIndicesOnGpu(gr, image, linear, fine, NoiseTileFine, NoiseTileFineStep)
                If fineIndices Is Nothing Then Return Nothing
                Dim fineIndex As Single
                Dim fineBest = FlattestOf(fineIndices, fineIndex)
                If fineBest < 0 Then
                    Threading.Interlocked.Increment(SharpenNoiseMeasuredOnGpu)
                    Return result
                End If
                Dim bx = fine(fineBest).X, by = fine(fineBest).Y
                Dim x0 = Math.Max(bx - NoiseTileFineStep, 0), y0 = Math.Max(by - NoiseTileFineStep, 0)
                Dim x1 = Math.Min(bx + NoiseTileFineStep, Math.Max(w - NoiseTileFine, 0))
                Dim y1 = Math.Min(by + NoiseTileFineStep, Math.Max(h - NoiseTileFine, 0))
                Dim rw = x1 - x0 + NoiseTileFine, rh = y1 - y0 + NoiseTileFine
                Dim plane = ReadNoiseRegion(gr, image, x0, y0, rw, rh)
                If plane Is Nothing Then Return Nothing
                Try
                    ' Die Nachsuche wie in FindNoiseLimit, auf dem Ausschnitt (L* je Bildpunkt haengt
                    ' nur am Bildpunkt, die Werte sind also dieselben wie im ganzen Bild).
                    Dim around As New List(Of (X As Integer, Y As Integer))()
                    For y = 0 To y1 - y0
                        For x = 0 To x1 - x0
                            around.Add((x, y))
                        Next
                    Next
                    Dim aroundIndex As Single
                    Dim aroundBest = FlattestNoiseTile(plane, rw, NoiseTileFine, around, aroundIndex)
                    If aroundBest >= 0 AndAlso (aroundIndex <= NoiseTileFlatEnoughFine OrElse allowNextBest) Then
                        result.TileX = around(aroundBest).X + x0 : result.TileY = around(aroundBest).Y + y0
                        result.TileSize = NoiseTileFine : result.Index = aroundIndex
                        result.NextBest = aroundIndex > NoiseTileFlatEnoughFine
                        result.Limit = NoiseTileThreshold(plane, rw, around(aroundBest).X, around(aroundBest).Y, NoiseTileFine)
                    End If
                Finally
                    PlanePool(Of Single).Return(plane)
                End Try
            End Using
            Threading.Interlocked.Increment(SharpenNoiseMeasuredOnGpu)
            Return result
        End Function

        ''' <summary>Die flachste Kachel einer Liste von Flachheiten, wie FlattestNoiseTile: nur
        ''' endliche zaehlen, bei Gleichstand die erste; -1 ohne.</summary>
        Private Shared Function FlattestOf(values As Single(), ByRef index As Single) As Integer
            Dim best = -1
            For i = 0 To values.Length - 1
                If Single.IsFinite(values(i)) AndAlso (best < 0 OrElse values(i) < values(best)) Then best = i
            Next
            index = If(best < 0, Single.NaN, values(best))
            Return best
        End Function

        ''' <summary>Die Flachheit jeder Kachel der Liste (Reihenfolge wie die Liste), mit denselben
        ''' Grenzen wie NoiseTileIndex. Die Kacheln liegen im Raster <paramref name="stepSize"/> ab
        ''' 0, 0. Nothing, wenn die Karte scheitert.</summary>
        Private Shared Function NoiseTileIndicesOnGpu(gr As GRContext, image As SKImage, linear As SKImage,
                                                      tiles As List(Of (X As Integer, Y As Integer)),
                                                      size As Integer, stepSize As Integer) As Single()
            If size > NoiseTileGpuMaxSize OrElse size Mod stepSize <> 0 Then Return Nothing
            Dim w = image.Width, h = image.Height
            Dim columns = 0, blocks = h \ stepSize
            For Each t In tiles
                columns = Math.Max(columns, t.X \ stepSize + 1)
            Next
            If columns <= 0 OrElse blocks <= 0 Then Return Nothing
            Dim blocksPerTile = size \ stepSize

            Dim rowsEffect = StageEffect("Rauschschwelle Zeilen", FloatShaderCommon & NoiseLightnessCommon & NoiseRowsShader)
            Dim blockEffect = StageEffect("Rauschschwelle Bloecke", FloatShaderCommon & NoiseBlockMeanShader)
            Dim centeredEffect = StageEffect("Rauschschwelle zentriert", FloatShaderCommon & NoiseLightnessCommon & NoiseCenteredRowsShader)
            Dim squaresEffect = StageEffect("Rauschschwelle Quadratsummen", FloatShaderCommon & NoiseBlockSquaresShader)

            Dim ru = New SKRuntimeEffectUniforms(rowsEffect)
            ru("stepPx") = CSng(stepSize)
            ru("sizePx") = CSng(size)
            Dim bu = New SKRuntimeEffectUniforms(blockEffect)
            bu("stepPx") = CSng(stepSize)
            bu("sizePx") = CSng(size)
            Dim cu = New SKRuntimeEffectUniforms(centeredEffect)
            cu("stepPx") = CSng(stepSize)
            cu("sizePx") = CSng(size)
            cu("squareScale") = CSng(NoiseSquareMeanScale)
            Dim qu = New SKRuntimeEffectUniforms(squaresEffect)
            qu("stepPx") = CSng(stepSize)

            Dim meanValues = New Single(columns * blocks * 4 - 1) {}
            Dim squareValues = New Single(columns * blocks * 4 - 1) {}
            Using rows = DrawInto(NewFloatSurface(gr, columns, h), columns, h, rowsEffect, ru, ("src", image), ("linear", linear)),
                  rowImage = rows?.Snapshot(),
                  means = If(rowImage Is Nothing, Nothing,
                             DrawInto(NewFloatSurface(gr, columns, blocks), columns, blocks, blockEffect, bu, ("rows", rowImage))),
                  meanImage = means?.Snapshot(),
                  centered = If(meanImage Is Nothing, Nothing,
                                DrawInto(NewFloatSurface(gr, columns, h), columns, h, centeredEffect, cu,
                                         ("src", image), ("linear", linear), ("means", meanImage))),
                  centeredImage = centered?.Snapshot(),
                  squares = If(centeredImage Is Nothing, Nothing,
                               DrawInto(NewFloatSurface(gr, columns, blocks), columns, blocks, squaresEffect, qu, ("rows", centeredImage)))
                If squares Is Nothing Then Return Nothing
                For Each pair In {(means, meanValues), (squares, squareValues)}
                    Dim handle = GCHandle.Alloc(pair.Item2, GCHandleType.Pinned)
                    Try
                        If Not pair.Item1.ReadPixels(New SKImageInfo(columns, blocks, SKColorType.RgbaF32, SKAlphaType.Premul),
                                                     handle.AddrOfPinnedObject(), columns * 16, 0, 0) Then Return Nothing
                    Finally
                        handle.Free()
                    End Try
                Next
            End Using

            ' Je Kachel aus ihren Bloecken: Mittel und Quadratsumme um das Mittel der Kachel.
            Dim n As Single = size * size
            Dim blockCount As Double = size * stepSize
            ' Die Flaeche traegt das Vierfache des Mittels je Punkt (NoiseBlockSquaresShader).
            Dim squareScale As Double = blockCount / NoiseSquareMeanScale
            Dim result = New Single(tiles.Count - 1) {}
            For k = 0 To tiles.Count - 1
                Dim column = tiles(k).X \ stepSize
                Dim first = tiles(k).Y \ stepSize
                Dim meanSum = 0.0
                For b = first To first + blocksPerTile - 1
                    Dim o = (b * columns + column) * 4
                    meanSum += CDbl(meanValues(o)) + meanValues(o + 1)
                Next
                Dim avg = meanSum / blocksPerTile
                Dim squareSum = 0.0
                For b = first To first + blocksPerTile - 1
                    Dim o = (b * columns + column) * 4
                    Dim m = CDbl(meanValues(o)) + meanValues(o + 1)
                    squareSum += (CDbl(squareValues(o)) + squareValues(o + 1)) * squareScale + blockCount * (m - avg) * (m - avg)
                Next
                Dim avgSingle = CSng(avg)
                If Not (avgSingle >= NoiseTileMinLightness AndAlso avgSingle <= NoiseTileMaxLightness) Then
                    result(k) = Single.PositiveInfinity
                    Continue For
                End If
                Dim index = CSng(squareSum / (n * avg))
                result(k) = If(index < NoiseTileMinIndex, Single.PositiveInfinity, index)
            Next
            Return result
        End Function

        ''' <summary>L* eines Ausschnitts, auf dem Prozessor aus den zurueckgelesenen Bildpunkten,
        ''' mit derselben Rechnung wie LightnessPlane. Gemietet (PlanePool); Nothing, wenn das
        ''' Zuruecklesen scheitert.</summary>
        Private Shared Function ReadNoiseRegion(gr As GRContext, image As SKImage, x0 As Integer, y0 As Integer,
                                                width As Integer, height As Integer) As Single()
            Dim info = New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
            Using surface = If(gr Is Nothing, SKSurface.Create(info), SKSurface.Create(gr, False, info))
                If surface Is Nothing Then Return Nothing
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    surface.Canvas.DrawImage(image, New SKRect(x0, y0, x0 + width, y0 + height), New SKRect(0, 0, width, height),
                                             New SKSamplingOptions(SKFilterMode.Nearest), paint)
                End Using
                Using bitmap = New SKBitmap(info)
                    If Not surface.ReadPixels(info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0) Then Return Nothing
                    Dim buf As Byte() = Nothing
                    Dim length, stride, ri, gi, bi, ai As Integer
                    Try
                        If Not TryRentRgbaLikeBuffer(bitmap, buf, length, stride, ri, gi, bi, ai) Then Return Nothing
                        Return LightnessPlane(buf, stride, ri, gi, bi, ai, width, height)
                    Finally
                        ReturnPooledBuffer(buf)
                    End Try
                End Using
            End Using
        End Function

        ' L* eines Bildpunkts wie LightnessPlane: ReadUnpremultiplied, lineares Licht aus der Tabelle
        ' (grob und Rest), Rec.-709-Gewichte, L* aus Y.
        Private Const NoiseLightnessCommon As String = "
uniform shader src;
uniform shader linear;
float linOf(float v) {
    half4 t = linear.eval(float2(v + 0.5, 0.5));
    return joinValue(t.xy);
}
float lightnessAt(float2 q) {
    half4 s = src.eval(q);
    float3 c = unpremulBytes(toBytes(s));
    float lr = linOf(c.r);
    float lg = linOf(c.g);
    float lb = linOf(c.b);
    float y = 0.2126 * lr + 0.7152 * lg + 0.0722 * lb;
    float f = y > 0.008856 ? pow(max(y, 0.0), 1.0 / 3.0) : 7.787 * y + 16.0 / 116.0;
    return 116.0 * f - 16.0;
}
"

        ' Je Zeile und Kachelspalte die Summe von L* ueber die Breite der Kachel.
        Private Const NoiseRowsShader As String = "
uniform float stepPx;
uniform float sizePx;
half4 main(float2 p) {
    float x0 = floor(p.x) * stepPx;
    float y = floor(p.y) + 0.5;
    float sum = 0.0;
    for (int i = 0; i < 80; i++) {
        if (float(i) >= sizePx) break;
        sum += lightnessAt(float2(x0 + float(i) + 0.5, y));
    }
    float2 s = splitValue(sum);
    return half4(half(s.x), half(s.y), 0.0, 1.0);
}
"

        ' Je Block (Hoehe ein Rasterschritt) und Kachelspalte das Mittel von L*.
        Private Const NoiseBlockMeanShader As String = "
uniform shader rows;
uniform float stepPx;
uniform float sizePx;
half4 main(float2 p) {
    float y0 = floor(p.y) * stepPx;
    float sum = 0.0;
    for (int i = 0; i < 80; i++) {
        if (float(i) >= stepPx) break;
        sum += joinValue(rows.eval(float2(p.x, y0 + float(i) + 0.5)).xy);
    }
    float2 s = splitValue(sum / (sizePx * stepPx));
    return half4(half(s.x), half(s.y), 0.0, 1.0);
}
"

        ' Je Zeile und Kachelspalte das Mittel von (L - m)^2 um das Mittel ihres Blocks, mal
        ' squareScale (siehe Kopf: als Summe liefe es ueber den Bereich der halben Gleitkomma).
        Private Const NoiseCenteredRowsShader As String = "
uniform shader means;
uniform float stepPx;
uniform float sizePx;
uniform float squareScale;
half4 main(float2 p) {
    float x0 = floor(p.x) * stepPx;
    float block = floor(floor(p.y) / stepPx);
    float m = joinValue(means.eval(float2(p.x, block + 0.5)).xy);
    float y = floor(p.y) + 0.5;
    float sum = 0.0;
    for (int i = 0; i < 80; i++) {
        if (float(i) >= sizePx) break;
        float d = lightnessAt(float2(x0 + float(i) + 0.5, y)) - m;
        sum += d * d;
    }
    float2 s = splitValue(sum * squareScale / sizePx);
    return half4(half(s.x), half(s.y), 0.0, 1.0);
}
"

        ' Je Block das Mittel seiner Zeilen aus NoiseCenteredRowsShader (grob, Rest), also
        ' squareScale mal das Mittel von (L - m)^2 je Punkt. Die Mittel liest der Aufrufer aus
        ' ihrer eigenen Flaeche.
        Private Const NoiseBlockSquaresShader As String = "
uniform shader rows;
uniform float stepPx;
half4 main(float2 p) {
    float y0 = floor(p.y) * stepPx;
    float sum = 0.0;
    for (int i = 0; i < 80; i++) {
        if (float(i) >= stepPx) break;
        sum += joinValue(rows.eval(float2(p.x, y0 + float(i) + 0.5)).xy);
    }
    float2 s = splitValue(sum / stepPx);
    return half4(half(s.x), half(s.y), 0.0, 1.0);
}
"

    End Class

End Namespace
