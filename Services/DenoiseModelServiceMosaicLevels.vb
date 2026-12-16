Imports System
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ' Was nach dem Netz auf dem Mosaik (DenoiseModelServiceMosaic.vb) noch fehlt, auf den linearen Daten
    ' der RAW-Stufe hinter LibRaw: der Pegel grober Flaechen und die Farbflecken in den Tiefen.
    '
    ' 1. DIE HELLIGKEIT GROBER FLAECHEN KOMMT VOM SENSOR. Das Netz verschiebt sie je nach Inhalt, vor
    '    allem in den Tiefen kleiner Sensoren. Bezug ist das UNGEKLEMMTE Mittel des Mosaiks je 16er Zelle
    '    (SensorMosaic.CollectCells), nicht das verrauschte Bild wie bei TreeNet (RestoreCoarseLevels):
    '    jenes traegt in tiefen Schatten die Anhebung, die das Klemmen unter Schwarz erzeugt. Auf die
    '    Skala der RAW-Stufe bringt es ein Faktor je Kanal, gemessen an Zellen ohne eine Stelle unter
    '    Schwarz. Nur die Helligkeit und weich ueber viele Zellen: das Mittel einer Zelle ist bei hoher
    '    ISO selbst noch verrauscht.
    '
    ' 2. DIE FARBE IN DEN TIEFEN WIRD WEICH, wo das Bild vor dem Netz kaum Signal gegen sein Rauschen
    '    hatte; die Helligkeit bleibt unangetastet. Sonst stehen in fast schwarzen Flaechen bunte
    '    Flecken. Gemittelt wird nur ueber Nachbarn aehnlicher Helligkeit, damit keine Farbe ueber
    '    eine Kante laeuft.
    '
    ' Zahlen und Auswahl: das Messprogramm fuer Netze auf dem Mosaik im Build-Repo, Fassung "+ct" mit Bereich 0,15
    ' und Rauschabstand 2,5 bis 8.

    Partial Public NotInheritable Class DenoiseModelService

        ''' <summary>Verkleinerung des Gitters, auf dem die Farbe geglaettet wird.</summary>
        Private Const ChromaGridStep As Integer = 4
        ''' <summary>Radius der Glaettung in Gitterpunkten, also 16 Bildpunkte.</summary>
        Private Const ChromaGridRadius As Integer = 4
        ''' <summary>Rauschabstand der Helligkeit, unter dem die Farbe ganz geglaettet wird, und ueber
        ''' dem gar nicht.</summary>
        Private Const ChromaSmoothBelowSnr As Double = 2.5
        Private Const ChromaKeepAboveSnr As Double = 8.0
        ''' <summary>Wie aehnlich hell ein Nachbar sein muss, als Anteil der Helligkeit.</summary>
        Private Const ChromaLuminanceRange As Double = 0.15

        ''' <summary>Beide Schritte auf dem Ergebnis der RAW-Stufe. <paramref name="denoised"/> wird
        ''' dabei veraendert; zurueck kommt der fertige Puffer. <paramref name="noisy"/> sind die
        ''' verrauschten Daten derselben Datei im selben Aufbau.</summary>
        Friend Shared Function FinishMosaicLevels(noisy As Byte(), denoised As Byte(), width As Integer, height As Integer,
                                                  normalization As Double, toneMatrix As Single(),
                                                  cells As MosaicCells, noise As MosaicNoiseModel, processing As MosaicProcessing) As Byte()
            If Not processing.RestoreSensorLevels AndAlso Not processing.SmoothDarkChroma Then Return denoised
            If toneMatrix Is Nothing OrElse cells.Width <> width OrElse cells.Height <> height Then
                ' Der Faktor je Kanal gilt nur im Kameraraum und Punkt auf Punkt. In der Anwendung ist
                ' beides immer gegeben; hier landen nur Messschalter.
                DiagnosticLogService.LogAlways("Entrauschen",
                    $"ohne Abgleich der Tiefen: Mosaik {cells.Width}x{cells.Height}, Bild {width}x{height}, Kameraraum {toneMatrix IsNot Nothing}")
                Return denoised
            End If
            Dim forward = Multiply3(SrgbToRec2020, toneMatrix)
            Dim scale = CSng(Math.Max(1.0, normalization) / 65535.0)
            Dim noisyMeans = CellMeans(noisy, width, height, cells)
            Dim factors = CellFactors(cells, noisyMeans, normalization)
            If factors Is Nothing Then
                DiagnosticLogService.LogAlways("Entrauschen", "ohne Abgleich der Tiefen: keine brauchbaren Zellen")
                Return denoised
            End If
            If processing.RestoreSensorLevels Then ShiftToSensorLevels(noisy, denoised, width, height, normalization, forward, scale, cells, noisyMeans, factors)
            If Not processing.SmoothDarkChroma Then Return denoised
            Return SmoothDarkChroma(denoised, width, height, forward, noise, factors)
        End Function

        Private Shared Function CellMeans(data As Byte(), width As Integer, height As Integer, cells As MosaicCells) As Single()
            Dim gridWidth = cells.GridWidth
            Dim means(gridWidth * cells.GridHeight * 3 - 1) As Single
            Parallel.For(0, cells.GridHeight,
                Sub(by)
                    Dim sums(gridWidth * 3 - 1) As Double
                    Dim counts(gridWidth - 1) As Integer
                    For y = by * MosaicCells.Edge To Math.Min(height, (by + 1) * MosaicCells.Edge) - 1
                        For x = 0 To width - 1
                            Dim p = (y * width + x) * 6
                            Dim cell = x \ MosaicCells.Edge
                            For c = 0 To 2
                                sums(cell * 3 + c) += CInt(data(p + c * 2)) Or (CInt(data(p + c * 2 + 1)) << 8)
                            Next
                            counts(cell) += 1
                        Next
                    Next
                    For i = 0 To gridWidth * 3 - 1
                        means(by * gridWidth * 3 + i) = CSng(sums(i) / Math.Max(1, counts(i \ 3)))
                    Next
                End Sub)
            Return means
        End Function

        ''' <summary>Je Kanal der Faktor vom normierten Mosaik zur RAW-Stufe: Weissabgleich und
        ''' Normierung in einem, gemessen statt gerechnet. Genommen werden volle Zellen ohne eine
        ''' Stelle unter Schwarz und ohne Lichter, davon die dunklere Haelfte. In einer Nachtaufnahme
        ''' gibt es davon zu wenige; dann die mit dem kleinsten Anteil unter Schwarz. Nothing, wenn
        ''' auch das nichts ergibt.</summary>
        Private Shared Function CellFactors(cells As MosaicCells, noisyMeans As Single(), normalization As Double) As Double()
            Dim count = cells.GridWidth * cells.GridHeight
            Dim bright = 0.5 * 65535.0 / Math.Max(1.0, normalization)
            Dim below = Function(i As Integer) cells.BelowBlack(i * 3) + cells.BelowBlack(i * 3 + 1) + cells.BelowBlack(i * 3 + 2)
            Dim usable = Enumerable.Range(0, count).Where(
                Function(i) cells.Count(i * 3) + cells.Count(i * 3 + 1) + cells.Count(i * 3 + 2) = MosaicCells.Edge * MosaicCells.Edge AndAlso
                            Math.Max(noisyMeans(i * 3), Math.Max(noisyMeans(i * 3 + 1), noisyMeans(i * 3 + 2))) < bright).ToArray()
            Dim free = usable.Where(Function(i) below(i) = 0).ToArray()
            If free.Length < 200 Then free = usable.OrderBy(Function(i) below(i)).Take(Math.Max(200, count \ 20)).ToArray()
            If free.Length = 0 Then Return Nothing
            Dim factors(2) As Double
            For c = 0 To 2
                Dim channel = c
                Dim dark = free.OrderBy(Function(i) cells.Mean(i, channel)).Take(Math.Max(200, free.Length \ 2)).ToArray()
                Dim mosaicSum = dark.Sum(Function(i) cells.Mean(i, channel))
                Dim stageSum = dark.Sum(Function(i) CDbl(noisyMeans(i * 3 + channel)))
                If Not mosaicSum > 0.0 OrElse Not stageSum > 0.0 Then Return Nothing
                factors(c) = stageSum / mosaicSum
            Next
            Return factors
        End Function

        ''' <summary>Schritt 1: die Helligkeit der Zellen auf das Mosaikmittel. Zellen mit hellen
        ''' Stellen behalten die verrauschten Daten als Bezug (dort rechnet LibRaws Lichterbehandlung,
        ''' die das Mosaik nicht kennt), und ueber Weiss gilt ohnehin der Eingang
        ''' (<see cref="HighlightWeight"/>).</summary>
        Private Shared Sub ShiftToSensorLevels(noisy As Byte(), denoised As Byte(), width As Integer, height As Integer,
                                               normalization As Double, forward As Single(), scale As Single,
                                               cells As MosaicCells, noisyMeans As Single(), factors As Double())
            Const edge = MosaicCells.Edge
            Dim gridWidth = cells.GridWidth, gridHeight = cells.GridHeight
            Dim brightCell = 0.3 * 65535.0 / normalization
            Dim means = CellMeans(denoised, width, height, cells)
            Dim difference(means.Length - 1) As Single
            For i = 0 To gridWidth * gridHeight - 1
                Dim peak = Math.Max(noisyMeans(i * 3), Math.Max(noisyMeans(i * 3 + 1), noisyMeans(i * 3 + 2)))
                For c = 0 To 2
                    Dim reference = CSng(factors(c) * cells.Mean(i, c))
                    If peak > brightCell OrElse Single.IsNaN(reference) Then reference = noisyMeans(i * 3 + c)
                    difference(i * 3 + c) = reference - means(i * 3 + c)
                Next
            Next
            difference = SmoothCells(SmoothCells(difference, gridWidth, gridHeight), gridWidth, gridHeight)
            Dim shift(gridWidth * gridHeight - 1) As Single
            For i = 0 To shift.Length - 1
                shift(i) = 0.2126F * difference(i * 3) + 0.7152F * difference(i * 3 + 1) + 0.0722F * difference(i * 3 + 2)
            Next
            Parallel.For(0, height,
                Sub(y)
                    Dim fy = (y + 0.5) / edge - 0.5
                    Dim y0 = Math.Clamp(CInt(Math.Floor(fy)), 0, gridHeight - 1)
                    Dim y1 = Math.Min(gridHeight - 1, y0 + 1)
                    Dim ty = CSng(Math.Clamp(fy - y0, 0.0, 1.0))
                    For x = 0 To width - 1
                        Dim weight = HighlightWeight(noisy, CLng(y) * width + x, forward, scale)
                        If weight <= 0.0F Then Continue For
                        Dim fx = (x + 0.5) / edge - 0.5
                        Dim x0 = Math.Clamp(CInt(Math.Floor(fx)), 0, gridWidth - 1)
                        Dim x1 = Math.Min(gridWidth - 1, x0 + 1)
                        Dim tx = CSng(Math.Clamp(fx - x0, 0.0, 1.0))
                        Dim d = ((shift(y0 * gridWidth + x0) * (1.0F - tx) + shift(y0 * gridWidth + x1) * tx) * (1.0F - ty) +
                                 (shift(y1 * gridWidth + x0) * (1.0F - tx) + shift(y1 * gridWidth + x1) * tx) * ty) * weight
                        Dim p = (y * width + x) * 6
                        For q = p To p + 4 Step 2
                            WriteSample(denoised, q, (CInt(denoised(q)) Or (CInt(denoised(q + 1)) << 8)) + d)
                        Next
                    Next
                End Sub)
        End Sub

        ''' <summary>Mittel ueber 9 mal 9 Zellen je Kanal, am Rand ueber weniger.</summary>
        Private Shared Function SmoothCells(values As Single(), gridWidth As Integer, gridHeight As Integer) As Single()
            Const radius = 4
            Dim result(values.Length - 1) As Single
            Parallel.For(0, gridHeight,
                Sub(y)
                    For x = 0 To gridWidth - 1
                        For c = 0 To 2
                            Dim sum = 0.0
                            Dim count = 0
                            For yy = Math.Max(0, y - radius) To Math.Min(gridHeight - 1, y + radius)
                                For xx = Math.Max(0, x - radius) To Math.Min(gridWidth - 1, x + radius)
                                    sum += values((yy * gridWidth + xx) * 3 + c)
                                    count += 1
                                Next
                            Next
                            result((y * gridWidth + x) * 3 + c) = CSng(sum / count)
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Schritt 2: die Farbe der Tiefen. Farbe ist hier Kanal minus Helligkeit, und die
        ''' Gewichte der Helligkeit summieren sich zu eins: jede Glaettung dieser Abstaende laesst die
        ''' Helligkeit deshalb, wie sie ist.
        '''
        ''' Wie stark, sagt der Rauschabstand je Punkt: Helligkeit (Mittel ueber 5 mal 5) gegen die
        ''' Streuung, die das Rauschmodell VOR dem Netz an diesem Pegel vorhersagt. Gerechnet wird in
        ''' Baendern und nicht ueber Gleitkommabilder in voller Groesse: bei 100 Megapixeln waeren das
        ''' mehrere Gigabyte.</summary>
        Private Shared Function SmoothDarkChroma(data As Byte(), width As Integer, height As Integer, forward As Single(),
                                                 noise As MosaicNoiseModel, factors As Double()) As Byte()
            Const gridStep = ChromaGridStep
            Dim luma As New StageLuminance(forward, noise, factors)
            Dim gridWidth = (width + gridStep - 1) \ gridStep, gridHeight = (height + gridStep - 1) \ gridStep
            Dim gridLuma(gridWidth * gridHeight - 1) As Single
            Dim gridChroma(gridWidth * gridHeight * 3 - 1) As Single
            Parallel.For(0, gridHeight,
                Sub(gy)
                    For gx = 0 To gridWidth - 1
                        Dim sumY = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0
                        Dim count = 0
                        For y = gy * gridStep To Math.Min(height, gy * gridStep + gridStep) - 1
                            For x = gx * gridStep To Math.Min(width, gx * gridStep + gridStep) - 1
                                Dim r, g, b As Single
                                ReadStage(data, y * width + x, r, g, b)
                                Dim v = luma.Of(r, g, b)
                                sumY += v
                                sumR += r - v
                                sumG += g - v
                                sumB += b - v
                                count += 1
                            Next
                        Next
                        Dim i = gy * gridWidth + gx
                        gridLuma(i) = CSng(sumY / count)
                        gridChroma(i * 3) = CSng(sumR / count)
                        gridChroma(i * 3 + 1) = CSng(sumG / count)
                        gridChroma(i * 3 + 2) = CSng(sumB / count)
                    Next
                End Sub)

            ' Auf dem Gitter: je Punkt das Mittel der Farbe ueber Nachbarn aehnlicher Helligkeit.
            Dim smooth(gridChroma.Length - 1) As Single
            Parallel.For(0, gridHeight,
                Sub(gy)
                    For gx = 0 To gridWidth - 1
                        Dim i = gy * gridWidth + gx
                        Dim centre = gridLuma(i)
                        Dim range = luma.RangeAt(centre)
                        Dim inverse = 1.0F / (2.0F * range * range)
                        Dim sum = 0.0, s0 = 0.0, s1 = 0.0, s2 = 0.0
                        For yy = Math.Max(0, gy - ChromaGridRadius) To Math.Min(gridHeight - 1, gy + ChromaGridRadius)
                            For xx = Math.Max(0, gx - ChromaGridRadius) To Math.Min(gridWidth - 1, gx + ChromaGridRadius)
                                Dim j = yy * gridWidth + xx
                                Dim d = gridLuma(j) - centre
                                Dim w = MathF.Exp(-d * d * inverse)
                                sum += w
                                s0 += w * gridChroma(j * 3)
                                s1 += w * gridChroma(j * 3 + 1)
                                s2 += w * gridChroma(j * 3 + 2)
                            Next
                        Next
                        smooth(i * 3) = CSng(s0 / sum)
                        smooth(i * 3 + 1) = CSng(s1 / sum)
                        smooth(i * 3 + 2) = CSng(s2 / sum)
                    Next
                End Sub)

            Const bandRows = 64
            Dim result(data.Length - 1) As Byte
            Parallel.For(0, (height + bandRows - 1) \ bandRows,
                Sub(band)
                    Dim first = band * bandRows, last = Math.Min(height, first + bandRows) - 1
                    Dim from = Math.Max(0, first - 2), till = Math.Min(height - 1, last + 2)
                    ' Die Helligkeit der Zeilen des Bandes, waagerecht ueber fuenf Punkte gemittelt.
                    Dim rows((till - from + 1) * width - 1) As Single
                    Dim line(width - 1) As Single
                    For y = from To till
                        For x = 0 To width - 1
                            Dim r, g, b As Single
                            ReadStage(data, y * width + x, r, g, b)
                            line(x) = luma.Of(r, g, b)
                        Next
                        For x = 0 To width - 1
                            Dim sum = 0.0
                            Dim left = Math.Max(0, x - 2), right = Math.Min(width - 1, x + 2)
                            For k = left To right
                                sum += line(k)
                            Next
                            rows((y - from) * width + x) = CSng(sum / (right - left + 1))
                        Next
                    Next
                    For y = first To last
                        Dim upper = Math.Max(0, y - 2), lower = Math.Min(height - 1, y + 2)
                        For x = 0 To width - 1
                            Dim sum = 0.0
                            For k = upper To lower
                                sum += rows((k - from) * width + x)
                            Next
                            Dim weight = luma.SmoothingWeight(CSng(sum / (lower - upper + 1)))
                            Dim p = (y * width + x) * 6
                            If weight <= 0.0F Then
                                For q = p To p + 5
                                    result(q) = data(q)
                                Next
                            Else
                                MixChroma(data, result, p, x, y, weight, luma, gridLuma, smooth, gridWidth, gridHeight)
                            End If
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Ein Bildpunkt: seine Farbe mit <paramref name="weight"/> auf die geglaettete der vier
        ''' Gitterpunkte um ihn, wieder nach aehnlicher Helligkeit gewichtet. Fiele ein Kanal dabei unter
        ''' null, wird die Farbe so weit zurueckgenommen, dass er null erreicht.</summary>
        Private Shared Sub MixChroma(data As Byte(), result As Byte(), p As Integer, x As Integer, y As Integer, weight As Single,
                                     luma As StageLuminance, gridLuma As Single(), smooth As Single(),
                                     gridWidth As Integer, gridHeight As Integer)
            Dim fy = (y + 0.5) / ChromaGridStep - 0.5, fx = (x + 0.5) / ChromaGridStep - 0.5
            Dim y0 = Math.Clamp(CInt(Math.Floor(fy)), 0, gridHeight - 1), x0 = Math.Clamp(CInt(Math.Floor(fx)), 0, gridWidth - 1)
            Dim y1 = Math.Min(gridHeight - 1, y0 + 1), x1 = Math.Min(gridWidth - 1, x0 + 1)
            Dim ty = CSng(Math.Clamp(fy - y0, 0.0, 1.0)), tx = CSng(Math.Clamp(fx - x0, 0.0, 1.0))
            Dim r, g, b As Single
            ReadStage(data, p \ 6, r, g, b)
            Dim v = luma.Of(r, g, b)
            Dim range = luma.RangeAt(v)
            Dim inverse = 1.0F / (2.0F * range * range)
            Dim i00 = y0 * gridWidth + x0, i01 = y0 * gridWidth + x1, i10 = y1 * gridWidth + x0, i11 = y1 * gridWidth + x1
            Dim w00 = (1.0F - tx) * (1.0F - ty) * SimilarLuminance(gridLuma(i00) - v, inverse)
            Dim w01 = tx * (1.0F - ty) * SimilarLuminance(gridLuma(i01) - v, inverse)
            Dim w10 = (1.0F - tx) * ty * SimilarLuminance(gridLuma(i10) - v, inverse)
            Dim w11 = tx * ty * SimilarLuminance(gridLuma(i11) - v, inverse)
            Dim total = w00 + w01 + w10 + w11
            Dim cr = r - v, cg = g - v, cb = b - v
            If total > 0.000001F Then
                cr += weight * ((w00 * smooth(i00 * 3) + w01 * smooth(i01 * 3) + w10 * smooth(i10 * 3) + w11 * smooth(i11 * 3)) / total - cr)
                cg += weight * ((w00 * smooth(i00 * 3 + 1) + w01 * smooth(i01 * 3 + 1) + w10 * smooth(i10 * 3 + 1) + w11 * smooth(i11 * 3 + 1)) / total - cg)
                cb += weight * ((w00 * smooth(i00 * 3 + 2) + w01 * smooth(i01 * 3 + 2) + w10 * smooth(i10 * 3 + 2) + w11 * smooth(i11 * 3 + 2)) / total - cb)
            End If
            Dim keep = 1.0F
            Dim lowest = MathF.Min(cr, MathF.Min(cg, cb))
            If lowest < 0.0F AndAlso v + lowest < 0.0F Then keep = v / -lowest
            WriteSample(result, p, v + keep * cr)
            WriteSample(result, p + 2, v + keep * cg)
            WriteSample(result, p + 4, v + keep * cb)
        End Sub

        Private Shared Function SimilarLuminance(difference As Single, inverse As Single) As Single
            Return MathF.Exp(-difference * difference * inverse)
        End Function

        Private Shared Sub ReadStage(data As Byte(), pixel As Integer, ByRef r As Single, ByRef g As Single, ByRef b As Single)
            Dim p = pixel * 6
            r = CInt(data(p)) Or (CInt(data(p + 1)) << 8)
            g = CInt(data(p + 2)) Or (CInt(data(p + 3)) << 8)
            b = CInt(data(p + 4)) Or (CInt(data(p + 5)) << 8)
        End Sub

        ''' <summary>Helligkeit in den Daten der RAW-Stufe und ihr Rauschen vor dem Netz.</summary>
        Private NotInheritable Class StageLuminance
            Private ReadOnly _r As Single
            Private ReadOnly _g As Single
            Private ReadOnly _b As Single
            ''' Varianz der Helligkeit an einer grauen Stelle: Steigung mal Helligkeit plus Versatz.
            Private ReadOnly _slope As Double
            Private ReadOnly _offset As Double

            Public Sub New(forward As Single(), noise As MosaicNoiseModel, factors As Double())
                Dim w(2) As Single
                For c = 0 To 2
                    w(c) = 0.2627F * forward(c) + 0.678F * forward(3 + c) + 0.0593F * forward(6 + c)
                Next
                Dim sum = w(0) + w(1) + w(2)
                For c = 0 To 2
                    w(c) /= sum
                    ' Kanal = Faktor mal Mosaik, also Varianz = Faktor^2 (a Kanal / Faktor + b).
                    _slope += CDbl(w(c)) * w(c) * factors(c) * noise.A(c)
                    _offset += CDbl(w(c)) * w(c) * factors(c) * factors(c) * noise.B(c)
                Next
                _r = w(0)
                _g = w(1)
                _b = w(2)
            End Sub

            Public Function [Of](r As Single, g As Single, b As Single) As Single
                Return _r * r + _g * g + _b * b
            End Function

            Private Function VarianceAt(value As Double) As Double
                Return _slope * value + _offset
            End Function

            ''' <summary>Wie weit ein Nachbar in der Helligkeit abweichen darf: ein Anteil der
            ''' Helligkeit plus das Rauschen eines Gitterpunkts.</summary>
            Public Function RangeAt(value As Single) As Single
                Dim v = Math.Max(CDbl(value), 0.0)
                Return CSng(ChromaLuminanceRange * v + Math.Sqrt(VarianceAt(v)) / ChromaGridStep) + 0.001F
            End Function

            ''' <summary>1, wo die Farbe ganz geglaettet wird, 0, wo gar nicht.</summary>
            Public Function SmoothingWeight(value As Single) As Single
                Dim v = Math.Max(CDbl(value), 0.0)
                Dim snr = v / Math.Sqrt(Math.Max(VarianceAt(v), 0.000000000001))
                Dim t = Math.Clamp((snr - ChromaSmoothBelowSnr) / (ChromaKeepAboveSnr - ChromaSmoothBelowSnr), 0.0, 1.0)
                Return CSng(1.0 - t * t * (3.0 - 2.0 * t))
            End Function
        End Class

    End Class

End Namespace
