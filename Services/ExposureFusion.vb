Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Belichtungsverschmelzung nach Mertens, Kautz und Van Reeth (2007) fuer HDR aus fertigen Bildern
    ''' (TIFF, JPEG, PNG; Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 9). Aus einer Belichtungsreihe ohne
    ''' lineare RAW entsteht direkt ein fertiges Bild, kein Licht ueber Weiss: jede Aufnahme traegt dort,
    ''' wo sie gut belichtet, kraeftig und reich an Kanten ist.
    '''
    ''' GEMISCHT WIRD IN DEN WERTEN DER DATEI (darstellungsbezogen, 0 bis 1), nicht im Licht: der Kern
    ''' liefert die Aufnahmen als Wert hoch <see cref="FocusStackImageInput.EncodingGamma"/>
    ''' (FocusStackImageInput.Load), <see cref="Encode"/> nimmt die Potenz zurueck. Ausrichtung, Faktor
    ''' und Geistermaske rechnen davor wie bei HDR aus RAW auf diesen linearisierten Werten
    ''' (HdrMergeService.Merge).
    '''
    ''' GEWICHT je Punkt: Kontrast (Betrag des Laplace der Helligkeit, vier Nachbarn) hoch
    ''' <see cref="ContrastExponent"/>, Saettigung (Streuung von R, G, B um ihr Mittel, mindestens
    ''' <see cref="SaturationFloor"/>) hoch
    ''' <see cref="SaturationExponent"/>, Belichtung (Produkt ueber die Kanaele von
    ''' exp(-(v - 0,5)^2 / (2 * 0,2^2))) hoch <see cref="ExposureExponent"/>, dazu
    ''' <see cref="MinimumWeight"/>, damit keine Stelle ohne Gewicht bleibt.
    '''
    ''' MISCHEN ueber unsere Pyramide (ImagePyramid): Laplace-Baender der Aufnahme mal Gauss-Stufen ihrer
    ''' Gewichte, je Stufe aufsummiert samt der Summe der Gewichte und am Ende je Stufe geteilt. So wird
    ''' jede Aufnahme einmal gelesen, und der Speicher haengt nicht an der Zahl der Aufnahmen. Gemessen
    ''' gegen das Normieren je Punkt vor der Pyramide (das jede Aufnahme zweimal liest): mit den
    ''' Exponenten ab Werk weniger Werte ausserhalb der Spanne an vier von fuenf Reihen, im Mittel 1,5
    ''' bis 3,4 Stufen von 255 Unterschied (Plan, Punkt 9).
    '''
    ''' UEBER WEISS: die groben Stufen heben helle Stellen in dunkler Umgebung mit an, oft weit ueber Weiss.
    ''' <see cref="FusionLiftLimit"/> nimmt die Anhebung dort zurueck, mit dem Mittel je Punkt
    ''' (<see cref="Add"/> summiert es mit) als Bezug. Danach wird auf 0 bis 1 geklemmt.
    ''' </summary>
    Public NotInheritable Class ExposureFusion

        ''' <summary>Exponent des Kontrasts ab Werk: 0, das Mass faellt weg. Gemessen (Plan, Punkt 9) an
        ''' fuenf Reihen aus JPEG und TIFF gegen alle Exponenten 1: Kanten und Saettigung des Ergebnisses
        ''' gleich, aber Werte ausserhalb der Spanne der Quellen (Halos) 0,45 bis 3,3 statt 5,8 bis 16,8
        ''' Prozent; das Kontrastmass ist verrauscht und hellt Tiefen flau auf.</summary>
        Public Const ContrastExponent As Double = 0.0
        ''' <summary>Exponent der Saettigung ab Werk (gemessen, siehe oben).</summary>
        Public Const SaturationExponent As Double = 0.2
        ''' <summary>So gross ist die Saettigung im Gewicht mindestens: eine Stufe von 8 Bit, darunter ist
        ''' sie Rundung. Ohne die Untergrenze wog ein grauer Punkt in jeder Aufnahme null, und eine
        ''' Graustufenreihe wurde zum flachen Mittel; mit ihr entscheidet dort die Belichtung.</summary>
        Public Const SaturationFloor As Double = 1.0 / 255.0
        ''' <summary>Exponent der guten Belichtung ab Werk.</summary>
        Public Const ExposureExponent As Double = 1.0
        ''' <summary>Mitte und Breite der guten Belichtung (Werte der Datei).</summary>
        Public Const ExposureOptimum As Double = 0.5
        Public Const ExposureWidth As Double = 0.2
        ''' <summary>Kleinstes Gewicht jeder Aufnahme an jeder Stelle, die sie deckt.</summary>
        Public Const MinimumWeight As Single = 0.000001F
        ''' <summary>Die kleinste Stufe der Pyramide hat mindestens so viele Punkte an der kuerzeren Seite.</summary>
        Public Const SmallestLevel As Integer = 16
        ''' <summary>Bedarf an Arbeitsspeicher je Bildpunkt (Byte) fuer die Vorpruefung: Pyramiden der Summen,
        ''' Baender und Gewichte der laufenden Aufnahme neben der Bezugsaufnahme, der Ausrichtung und dem Mittel
        ''' je Punkt (12 Byte). Gemessen als Spitze des ganzen Prozesses 206 bis 215 Byte (24 MP, sieben
        ''' JPEG).</summary>
        Public Const BytesPerPixel As Long = 232

        Private ReadOnly _width As Integer
        Private ReadOnly _height As Integer
        Private ReadOnly _levels As Integer
        Private ReadOnly _parallel As ParallelOptions
        Private _bandSums As List(Of PyramidLevel)
        Private _weightSums As List(Of PyramidLevel)
        ''' <summary>Gewicht mal Wert je Punkt ohne Pyramide; das Gewicht dazu ist die feinste Stufe von
        ''' <see cref="_weightSums"/>.</summary>
        Private _pointSums As Single()

        Public Sub New(width As Integer, height As Integer, parallel As ParallelOptions)
            _width = width
            _height = height
            _levels = ImagePyramid.LevelCount(Math.Max(2, width), Math.Max(2, height), SmallestLevel)
            _parallel = If(parallel, New ParallelOptions())
        End Sub

        ''' <summary>Die Aufnahme in den Werten der Datei auf dem Raster der Bezugsaufnahme: Punkt (x, y)
        ''' nimmt (x + <paramref name="shiftX"/>, y + <paramref name="shiftY"/>) der Aufnahme. Wo sie nicht
        ''' hinreicht (ausserhalb oder <paramref name="covered"/> 0), steht der Wert der Bezugsaufnahme
        ''' <paramref name="filler"/>; ihr Gewicht ist dort ohnehin null, so stoert der Rand die groben
        ''' Stufen der Pyramide nicht. Beide Eingaben in den Einheiten des Kerns.</summary>
        Public Shared Function Encode(pixels As Single(), width As Integer, height As Integer,
                                      shiftX As Integer, shiftY As Integer, covered As Byte(), filler As Single(),
                                      parallel As ParallelOptions) As Single()
            Dim result(CInt(CLng(width) * height * 3) - 1) As Single
            Dim inverse = 1.0 / FocusStackImageInput.EncodingGamma
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim sy = y + shiftY
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim sx = x + shiftX
                        Dim source = pixels
                        Dim sp = sy * width + sx
                        If sy < 0 OrElse sy >= height OrElse sx < 0 OrElse sx >= width OrElse
                           (covered IsNot Nothing AndAlso covered(p) = 0) Then
                            source = filler
                            sp = p
                        End If
                        For c = 0 To 2
                            Dim v = source(sp * 3 + c)
                            result(p * 3 + c) = If(v > 0.0F, CSng(Math.Pow(Math.Min(1.0F, v), inverse)), 0.0F)
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Das Gewicht je Punkt einer Aufnahme in den Werten der Datei (siehe Kopf der Klasse).
        ''' Ein Exponent 0 laesst sein Mass weg.</summary>
        Public Shared Function Weights(encoded As Single(), width As Integer, height As Integer,
                                       contrastExponent As Double, saturationExponent As Double, exposureExponent As Double,
                                       parallel As ParallelOptions) As Single()
            Dim count = CInt(CLng(width) * height)
            Dim luma As Single() = Nothing
            If contrastExponent <> 0.0 Then
                luma = New Single(count - 1) {}
                Dim l = luma
                System.Threading.Tasks.Parallel.For(0, height, parallel,
                    Sub(y)
                        For x = 0 To width - 1
                            Dim o = (y * width + x) * 3
                            l(y * width + x) = 0.2126F * encoded(o) + 0.7152F * encoded(o + 1) + 0.0722F * encoded(o + 2)
                        Next
                    End Sub)
            End If
            Dim result(count - 1) As Single
            Dim twoSigma2 = 2.0 * ExposureWidth * ExposureWidth
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim up = Math.Max(0, y - 1), down = Math.Min(height - 1, y + 1)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim o = p * 3
                        Dim r = CDbl(encoded(o)), g = CDbl(encoded(o + 1)), b = CDbl(encoded(o + 2))
                        Dim w = 1.0
                        If luma IsNot Nothing Then
                            Dim left = Math.Max(0, x - 1), right = Math.Min(width - 1, x + 1)
                            Dim laplace = CDbl(luma(y * width + left)) + luma(y * width + right) + luma(up * width + x) + luma(down * width + x) - 4.0 * luma(p)
                            w *= Math.Pow(Math.Abs(laplace), contrastExponent)
                        End If
                        If saturationExponent <> 0.0 Then
                            Dim mean = (r + g + b) / 3.0
                            Dim spread = Math.Sqrt(((r - mean) * (r - mean) + (g - mean) * (g - mean) + (b - mean) * (b - mean)) / 3.0)
                            w *= Math.Pow(Math.Max(SaturationFloor, spread), saturationExponent)
                        End If
                        If exposureExponent <> 0.0 Then
                            Dim well = Math.Exp(-((r - ExposureOptimum) * (r - ExposureOptimum) +
                                                  (g - ExposureOptimum) * (g - ExposureOptimum) +
                                                  (b - ExposureOptimum) * (b - ExposureOptimum)) / twoSigma2)
                            w *= Math.Pow(well, exposureExponent)
                        End If
                        result(p) = CSng(w) + MinimumWeight
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Mischt eine Aufnahme (Werte der Datei, Raster der Bezugsaufnahme) mit ihren Gewichten
        ''' in die Summen je Stufe.</summary>
        Public Sub Add(encoded As Single(), weights As Single())
            Dim bands = ImagePyramid.Laplacian(New PyramidLevel With {.Width = _width, .Height = _height, .Channels = 3, .Values = encoded}, _levels, _parallel)
            Dim gauss = ImagePyramid.Gaussian(New PyramidLevel With {.Width = _width, .Height = _height, .Channels = 1, .Values = weights}, _levels, _parallel)
            If _bandSums Is Nothing Then
                _bandSums = bands.ConvertAll(Function(b) PyramidLevel.Create(b.Width, b.Height, 3))
                _weightSums = gauss.ConvertAll(Function(b) PyramidLevel.Create(b.Width, b.Height, 1))
                _pointSums = New Single(encoded.Length - 1) {}
            End If
            ImagePyramid.AccumulateWeighted(_bandSums, _weightSums, bands, gauss, _parallel)
            Dim sums = _pointSums
            Dim w = _width
            System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                Sub(y)
                    For p = y * w To (y + 1) * w - 1
                        Dim wv = weights(p)
                        sums(p * 3) += wv * encoded(p * 3)
                        sums(p * 3 + 1) += wv * encoded(p * 3 + 1)
                        sums(p * 3 + 2) += wv * encoded(p * 3 + 2)
                    Next
                End Sub)
        End Sub

        ''' <summary>Das Ergebnis im Aufbau in kleiner Groesse (MergeBuildPreview), ohne die Summen
        ''' anzufassen; Nothing vor der ersten Aufnahme. Helle Stellen begrenzt wie in <see cref="Result"/>.</summary>
        Public Function Preview(neutral As Double()) As LinearDngImage
            Return MergeBuildPreview.FromPyramid(_bandSums, _weightSums, FocusStackImageInput.EncodingGamma, True, neutral, AddressOf LimitPreview)
        End Function

        ''' <summary>Die Begrenzung auf der kleinen Stufe <paramref name="level"/> der Pyramide: das Mittel je Punkt
        ''' dort ist der Durchschnitt der Punkte, fuer die ein kleiner steht.</summary>
        Private Sub LimitPreview(small As PyramidLevel, level As Integer)
            If Not Array.Exists(small.Values, Function(v) v > 1.0F) Then Return
            Dim point(small.Values.Length - 1) As Single
            Dim sums = _pointSums, weights = _weightSums(0).Values, fused = small.Values
            Dim stepSize = 1 << level, half = stepSize \ 2
            Dim w = _width, h = _height, smallWidth = small.Width
            System.Threading.Tasks.Parallel.For(0, small.Height, _parallel,
                Sub(y)
                    For x = 0 To smallWidth - 1
                        Dim r = 0.0F, g = 0.0F, b = 0.0F
                        Dim count = 0
                        For sy = Math.Max(0, y * stepSize - half) To Math.Min(h - 1, y * stepSize + half)
                            For sx = Math.Max(0, x * stepSize - half) To Math.Min(w - 1, x * stepSize + half)
                                Dim p = sy * w + sx
                                Dim wv = weights(p)
                                If wv <= 0.0F Then Continue For
                                r += sums(p * 3) / wv : g += sums(p * 3 + 1) / wv : b += sums(p * 3 + 2) / wv
                                count += 1
                            Next
                        Next
                        Dim o = (y * smallWidth + x) * 3
                        If count > 0 Then
                            point(o) = r / count : point(o + 1) = g / count : point(o + 2) = b / count
                        Else
                            point(o) = fused(o) : point(o + 1) = fused(o + 1) : point(o + 2) = fused(o + 2)
                        End If
                    Next
                End Sub)
            FusionLiftLimit.Apply(fused, point, smallWidth, small.Height, _parallel)
        End Sub

        ''' <summary>Das Ergebnis in den Einheiten des Kerns (Wert der Datei hoch
        ''' <see cref="FocusStackImageInput.EncodingGamma"/>), vorher helle Stellen begrenzt
        ''' (<see cref="FusionLiftLimit"/>) und auf 0 bis 1 geklemmt. Danach sind die Summen verbraucht. Zaehlt
        ''' die Werte, die nach dem Mischen ausserhalb von 0 bis 1 lagen.</summary>
        Public Function Result(ByRef clampedSamples As Long) As Single()
            If _bandSums Is Nothing Then Return Nothing
            ImagePyramid.NormalizeWeighted(_bandSums, _weightSums, _parallel)
            Dim w = _width
            Dim point = _pointSums, weights = _weightSums(0).Values
            _pointSums = Nothing
            _weightSums = Nothing
            Dim values = ImagePyramid.Collapse(_bandSums, _parallel).Values
            _bandSums = Nothing
            Dim gamma = FocusStackImageInput.EncodingGamma
            Dim clamped(_height - 1) As Long
            System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                Sub(y)
                    Dim rowClamped = 0L
                    For p = y * w To (y + 1) * w - 1
                        Dim wv = weights(p)
                        For i = p * 3 To p * 3 + 2
                            Dim v = values(i)
                            If v < 0.0F OrElse v > 1.0F Then rowClamped += 1
                            ' Ohne Gewicht gibt es kein Mittel: dort bleibt die Verschmelzung.
                            point(i) = If(wv > 0.0F, point(i) / wv, v)
                        Next
                    Next
                    clamped(y) = rowClamped
                End Sub)
            FusionLiftLimit.Apply(values, point, w, _height, _parallel)
            System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                Sub(y)
                    For i = y * w * 3 To (y + 1) * w * 3 - 1
                        values(i) = CSng(Math.Pow(Math.Max(0.0F, Math.Min(1.0F, values(i))), gamma))
                    Next
                End Sub)
            Dim total = 0L
            For Each c In clamped
                total += c
            Next
            clampedSamples = total
            Return values
        End Function

    End Class

End Namespace
