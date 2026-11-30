Imports System
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' FARBSAUM ENTFERNEN, FASSUNG 1 (ImageAdjustments.DefringeModel): das Farbtonband. Dieselbe
    ''' Stelle in der Kette wie Fassung 0 (ImageProcessorDefringe.vb, ApplyDefringeStageOwned), aber
    ''' ein anderes Verfahren: nicht die Anpassung von Rot und Blau an Gruen, sondern drei Gewichte
    ''' je Bildpunkt, miteinander multipliziert.
    '''
    ''' KANTENNAEHE. Der Gradient der Helligkeit in Blenden (log2 der Helligkeit, groessere der beiden
    ''' Mittendifferenzen waagerecht und senkrecht), weich von einer halben bis zwei Blenden, dann das
    ''' Maximum ueber ein Quadrat mit Halbweite 6 und ein Kastenmittel mit Halbweite 3. Ein Punkt bis
    ''' rund neun Punkte neben einer harten Kante bekommt so Gewicht, eine Flaeche ohne Kante keins.
    '''
    ''' FARBTONBAND. Der Farbton im HSV des sRGB-Werts, nachdem der Punkt auf seinen groessten Kanal
    ''' normiert ist (die Helligkeit spielt fuer den Farbton keine Rolle). Die Skala 0 bis 100 des
    ''' Bereichs laeuft ueber 220 bis 340 Grad, von Blau ueber Violett bis Magenta, wie der
    ''' Farbtonbereich des Referenzprogramms (crs:DefringePurpleHueLo, -Hi); ab Werk 30 bis 70, also
    ''' 256 bis 304 Grad, mit weichen Raendern von 8 Einheiten.
    '''
    ''' SAETTIGUNG. Weich von 0,05 bis 0,18 im selben HSV: fast graue Punkte bleiben.
    '''
    ''' WIRKUNG. f = Kantennaehe * Band * Saettigung * Staerke / DefringeBandStrengthDivisor, begrenzt
    ''' auf 1. Jeder Kanal wird in Linearlicht um f zur Helligkeit Y (Rec. 709) gezogen,
    ''' c + (Y - c) * f. Weil die Gewichte von Y sich zu 1 summieren, bleibt Y dabei exakt; nur die
    ''' Rundung auf 8 Bit laesst einen Rest. Anders als Fassung 0 aendert sich damit auch Gruen.
    '''
    ''' Was das Band nicht unterscheiden kann: ein violettes Motiv an einer harten Kante. Cyanfarbene
    ''' Saeume, blaue und gruene Kanten liegen ausserhalb des Bands und bleiben.
    '''
    ''' MASSSTAB wie Fassung 0: die beiden Halbweiten beziehen sich auf Punkte der vollen Quelle und
    ''' schrumpfen mit der Vorschau, hoechstens bis 1.
    '''
    ''' Die Rechnung folgt dem Prototyp (packaging/Diagnostics/Farbsaummessung, messung.band_verfahren
    ''' und fassung1.py); der Pruefstand vergleicht beide.
    ''' </summary>
    Partial Public Class ImageProcessor

        ''' <summary>Gradient der log2-Helligkeit, ab dem die Kantennaehe einsetzt, und ab dem sie
        ''' voll ist (Blenden je zwei Punkte).</summary>
        Private Const DefringeBandEdgeStart As Double = 0.5
        Private Const DefringeBandEdgeFull As Double = 2.0
        ''' <summary>Halbweite des Maximums und des Kastenmittels der Kantennaehe, volle Quelle.</summary>
        Private Const DefringeBandMaxRadius As Double = 6.0
        Private Const DefringeBandBoxRadius As Double = 3.0
        ''' <summary>Der Bereich 0 bis 100 beginnt bei diesem Farbton (Grad) und ueberspannt so viele.</summary>
        Private Const DefringeBandHueOrigin As Double = 220.0
        Private Const DefringeBandHueSpan As Double = 120.0
        ''' <summary>Weicher Rand des Bands, in Einheiten des Bereichs.</summary>
        Private Const DefringeBandHueRamp As Double = 8.0
        ''' <summary>Saettigung, ab der das Band wirkt, und ab der voll.</summary>
        Private Const DefringeBandSaturationStart As Double = 0.05
        Private Const DefringeBandSaturationFull As Double = 0.18
        ''' <summary>Staerke durch diesen Teiler ist der Faktor vor dem Produkt der drei Gewichte.
        ''' Gewaehlt, damit Staerke 5 an echten Saeumen etwa die Wirkung des Referenzprogramms bei 5
        ''' trifft (gemessen in Farbsaummessung/fassung1.py, Zahlen in RENDERPIPELINE.md).</summary>
        Friend Const DefringeBandStrengthDivisor As Double = 2.0
        ''' <summary>Boden der Helligkeit vor dem Logarithmus.</summary>
        Private Const DefringeBandLumaFloor As Double = 0.0001

        ''' <summary>Fassung 1 auf einem 8-Bit-Bild (BGRA oder RGBA). Nothing, wenn kein Bildpunkt
        ''' sich aendert oder der Farbtyp nicht passt; sonst ein neues Bild. Bildpunkte ohne Wirkung
        ''' behalten ihre Bytes.</summary>
        ''' <param name="scale">Massstab gegen die volle Quelle, 1 in voller Aufloesung.</param>
        ''' <param name="amount">Staerke 0 bis 20 (crs:DefringePurpleAmount).</param>
        ''' <param name="hueLow">Untere Grenze des Bands, 0 bis 100 (crs:DefringePurpleHueLo).</param>
        ''' <param name="hueHigh">Obere Grenze des Bands, 0 bis 100 (crs:DefringePurpleHueHi).</param>
        Friend Shared Function ApplyBandDefringe(source As SKBitmap, scale As Double, amount As Double,
                                                 hueLow As Double, hueHigh As Double) As SKBitmap
            If source Is Nothing OrElse source.Width < 2 OrElse source.Height < 2 OrElse Not amount > 0.0 Then Return Nothing
            Dim srcBuf As Byte() = Nothing
            Dim dstBuf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return Nothing
                dstBuf = PlanePool(Of Byte).Rent(length)
                Buffer.BlockCopy(srcBuf, 0, dstBuf, 0, length)
                Dim src = srcBuf, dst = dstBuf
                Dim rowStride = stride
                Dim rIndex = ri, gIndex = gi, bIndex = bi, aIndex = ai
                Dim w = source.Width
                Dim toLinear = DefringeByteToLinear.Value
                Dim changedRows = 0

                Dim load As Action(Of Integer, Single(), Single(), Single(), Integer) =
                    Sub(y As Integer, rr As Single(), gg As Single(), bb As Single(), offset As Integer)
                        Dim rowStart = y * rowStride
                        For x = 0 To w - 1
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            ReadUnpremultiplied(src, rowStart + x * 4, rIndex, gIndex, bIndex, aIndex, cr, cg, cb, a)
                            rr(offset + x) = toLinear(cr)
                            gg(offset + x) = toLinear(cg)
                            bb(offset + x) = toLinear(cb)
                        Next
                    End Sub
                Dim store As Action(Of Integer, Single(), Single(), Single(), Boolean()) =
                    Sub(y As Integer, newR As Single(), newG As Single(), newB As Single(), changed As Boolean())
                        Dim rowStart = y * rowStride
                        Dim any = False
                        For x = 0 To w - 1
                            If Not changed(x) Then Continue For
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            Dim o = rowStart + x * 4
                            ReadUnpremultiplied(src, o, rIndex, gIndex, bIndex, aIndex, cr, cg, cb, a)
                            Dim nr = DefringeEncodeByte(newR(x))
                            Dim ng = DefringeEncodeByte(newG(x))
                            Dim nb = DefringeEncodeByte(newB(x))
                            If nr = cr AndAlso ng = cg AndAlso nb = cb Then Continue For
                            WritePremultiplied(dst, o, rIndex, gIndex, bIndex, aIndex, nr, ng, nb, a)
                            any = True
                        Next
                        If any Then Interlocked.Increment(changedRows)
                    End Sub

                DefringeBandRowsRun(w, source.Height, scale, amount, hueLow, hueHigh, load, store)
                If Volatile.Read(changedRows) = 0 Then Return Nothing

                Dim result = New SKBitmap(New SKImageInfo(w, source.Height, source.ColorType, source.AlphaType))
                Marshal.Copy(dstBuf, 0, result.GetPixels(), length)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Fassung 1 auf dem tiefen Bild (16 Bit je Kanal). Liefert immer ein neues tiefes
        ''' Bild, aus demselben Grund wie ApplyPurpleDefringeDeep.</summary>
        Private Shared Function ApplyBandDefringeDeep(deep As SKBitmap, scale As Double, amount As Double,
                                                      hueLow As Double, hueHigh As Double) As SKBitmap
            Dim planes = DeepPlanes.Load(deep)
            If planes Is Nothing OrElse planes.Width < 2 OrElse planes.Height < 2 Then Return Nothing
            Dim w = planes.Width
            Dim toLinear = DefringeDeepToLinear.Value
            Dim inR = planes.R, inG = planes.G, inB = planes.B
            ' Die Ausgabe in eigene Ebenen: die Baender lesen ihre Randzeilen aus den Eingangsebenen.
            Dim outR = CType(inR.Clone(), Single())
            Dim outG = CType(inG.Clone(), Single())
            Dim outB = CType(inB.Clone(), Single())
            Dim linearOf = Function(byteUnits As Single) toLinear(Math.Min(65535, Math.Max(0, CInt(byteUnits * 257.0F + 0.5F))))

            Dim load As Action(Of Integer, Single(), Single(), Single(), Integer) =
                Sub(y As Integer, rr As Single(), gg As Single(), bb As Single(), offset As Integer)
                    Dim at = y * w
                    For x = 0 To w - 1
                        rr(offset + x) = linearOf(inR(at + x))
                        gg(offset + x) = linearOf(inG(at + x))
                        bb(offset + x) = linearOf(inB(at + x))
                    Next
                End Sub
            Dim store As Action(Of Integer, Single(), Single(), Single(), Boolean()) =
                Sub(y As Integer, newR As Single(), newG As Single(), newB As Single(), changed As Boolean())
                    Dim at = y * w
                    For x = 0 To w - 1
                        If Not changed(x) Then Continue For
                        outR(at + x) = CSng(LinearToSrgb(CDbl(newR(x))) * 255.0)
                        outG(at + x) = CSng(LinearToSrgb(CDbl(newG(x))) * 255.0)
                        outB(at + x) = CSng(LinearToSrgb(CDbl(newB(x))) * 255.0)
                    Next
                End Sub

            DefringeBandRowsRun(w, planes.Height, scale, amount, hueLow, hueHigh, load, store)
            planes.R = outR
            planes.G = outG
            planes.B = outB
            Return planes.ToBitmap()
        End Function

        ''' <summary>Halbweite eines Filters der Kantennaehe beim Massstab <paramref name="scale"/>:
        ''' in Punkten der vollen Quelle angegeben, gerundet, mindestens 1.</summary>
        Private Shared Function DefringeBandRadius(fullRadius As Double, scale As Double) As Integer
            Return Math.Max(1, CInt(Math.Round(fullRadius * scale, MidpointRounding.AwayFromZero)))
        End Function

        ''' <summary>Der Kern von Fassung 1, unabhaengig von der Bildform. <paramref name="load"/>
        ''' fuellt fuer eine Zeile y die Ebenen R, G und B in Linearlicht ab einem Versatz;
        ''' <paramref name="store"/> bekommt je Zeile die neuen drei Kanaele in Linearlicht und je
        ''' Bildpunkt, ob er sich aendert.
        '''
        ''' Gerechnet wird in Baendern von DefringeBandRows Zeilen, parallel, jedes mit seinem Rand
        ''' (Gradient 1, Maximum und Kastenmittel je ihre Halbweite). Am Bildrand wird auf jeder Stufe
        ''' die Zeile oder Spalte wiederholt, wie im Prototyp (np.pad mit "edge"); das Ergebnis haengt
        ''' damit nicht an der Bandaufteilung.</summary>
        Private Shared Sub DefringeBandRowsRun(width As Integer, height As Integer, scale As Double, amount As Double,
                                               hueLow As Double, hueHigh As Double,
                                               load As Action(Of Integer, Single(), Single(), Single(), Integer),
                                               store As Action(Of Integer, Single(), Single(), Single(), Boolean()))
            If width < 1 OrElse height < 1 Then Return
            Dim s = If(scale > 0.0 AndAlso Not Double.IsNaN(scale), Math.Min(1.0, scale), 1.0)
            Dim maxRadius = DefringeBandRadius(DefringeBandMaxRadius, s)
            Dim boxRadius = DefringeBandRadius(DefringeBandBoxRadius, s)
            Dim factor = Math.Min(20.0, Math.Max(0.0, amount)) / DefringeBandStrengthDivisor
            Dim low = Math.Min(100.0, Math.Max(0.0, hueLow))
            Dim high = Math.Min(100.0, Math.Max(low, hueHigh))

            Dim margin = 1 + maxRadius + boxRadius
            Dim bandCount = (height + DefringeBandRows - 1) \ DefringeBandRows
            Dim lastRow = height - 1
            Dim lastColumn = width - 1

            Parallel.For(0, bandCount,
                Sub(band)
                    Dim y0 = band * DefringeBandRows
                    Dim y1 = Math.Min(height, y0 + DefringeBandRows)
                    Dim baseRow = Math.Max(0, y0 - margin)
                    Dim topRow = Math.Min(height, y1 + margin)
                    Dim count = (topRow - baseRow) * width
                    Dim r = PlanePool(Of Single).Rent(count)
                    Dim g = PlanePool(Of Single).Rent(count)
                    Dim b = PlanePool(Of Single).Rent(count)
                    Dim luma = PlanePool(Of Single).Rent(count)
                    Dim logLuma = PlanePool(Of Single).Rent(count)
                    Dim near = PlanePool(Of Single).Rent(count)
                    Dim rowMax = PlanePool(Of Single).Rent(count)
                    Dim newR = New Single(width - 1) {}
                    Dim newG = New Single(width - 1) {}
                    Dim newB = New Single(width - 1) {}
                    Dim changed = New Boolean(width - 1) {}
                    Try
                        For yy = baseRow To topRow - 1
                            Dim o = (yy - baseRow) * width
                            load(yy, r, g, b, o)
                            For x = 0 To lastColumn
                                Dim yv = 0.2126 * r(o + x) + 0.7152 * g(o + x) + 0.0722 * b(o + x)
                                luma(o + x) = CSng(yv)
                                logLuma(o + x) = CSng(Math.Log2(Math.Max(yv, DefringeBandLumaFloor)))
                            Next
                        Next

                        ' Kantennaehe je Punkt: die groessere Mittendifferenz der log2-Helligkeit,
                        ' weich zwischen einer halben und zwei Blenden.
                        Dim e0 = Math.Max(0, y0 - maxRadius - boxRadius)
                        Dim e1 = Math.Min(height, y1 + maxRadius + boxRadius)
                        For yy = e0 To e1 - 1
                            Dim o = (yy - baseRow) * width
                            Dim up = (Math.Max(0, yy - 1) - baseRow) * width
                            Dim down = (Math.Min(lastRow, yy + 1) - baseRow) * width
                            For x = 0 To lastColumn
                                Dim across = Math.Abs(logLuma(o + Math.Min(lastColumn, x + 1)) - logLuma(o + Math.Max(0, x - 1)))
                                Dim along = Math.Abs(logLuma(down + x) - logLuma(up + x))
                                near(o + x) = CSng(DefringeSmoothstep(DefringeBandEdgeStart, DefringeBandEdgeFull, Math.Max(across, along)))
                            Next
                        Next

                        ' Maximum ueber das Quadrat: erst waagerecht in rowMax, dann senkrecht zurueck in
                        ' near (nur die Zeilen, die das Kastenmittel noch braucht).
                        For yy = e0 To e1 - 1
                            Dim o = (yy - baseRow) * width
                            For x = 0 To lastColumn
                                Dim m = 0.0F
                                For k = Math.Max(0, x - maxRadius) To Math.Min(lastColumn, x + maxRadius)
                                    If near(o + k) > m Then m = near(o + k)
                                Next
                                rowMax(o + x) = m
                            Next
                        Next
                        Dim m0 = Math.Max(0, y0 - boxRadius)
                        Dim m1 = Math.Min(height, y1 + boxRadius)
                        For yy = m0 To m1 - 1
                            Dim o = (yy - baseRow) * width
                            For x = 0 To lastColumn
                                Dim m = 0.0F
                                For k = Math.Max(0, yy - maxRadius) To Math.Min(lastRow, yy + maxRadius)
                                    Dim v = rowMax((k - baseRow) * width + x)
                                    If v > m Then m = v
                                Next
                                near(o + x) = m
                            Next
                        Next
                        ' Kastenmittel: waagerecht in rowMax, senkrecht je Ausgabezeile. Am Rand wird
                        ' der Randwert wiederholt, das Mittel teilt also immer durch die volle Breite.
                        Dim boxWidth = 2 * boxRadius + 1
                        For yy = m0 To m1 - 1
                            Dim o = (yy - baseRow) * width
                            For x = 0 To lastColumn
                                Dim sum = 0.0
                                For k = x - boxRadius To x + boxRadius
                                    sum += near(o + Math.Min(lastColumn, Math.Max(0, k)))
                                Next
                                rowMax(o + x) = CSng(sum / boxWidth)
                            Next
                        Next

                        For y = y0 To y1 - 1
                            Dim o = (y - baseRow) * width
                            Dim any = False
                            For x = 0 To lastColumn
                                changed(x) = False
                                Dim sum = 0.0
                                For k = y - boxRadius To y + boxRadius
                                    sum += rowMax((Math.Min(lastRow, Math.Max(0, k)) - baseRow) * width + x)
                                Next
                                Dim edge = sum / boxWidth
                                If Not edge > 0.0 Then Continue For

                                Dim rc = CDbl(r(o + x)), gc = CDbl(g(o + x)), bc = CDbl(b(o + x))
                                Dim weight = edge * DefringeBandHueWeight(rc, gc, bc, low, high)
                                Dim f = Math.Min(1.0, weight * factor)
                                If Not f > 0.0 Then Continue For
                                Dim yv = CDbl(luma(o + x))
                                newR(x) = CSng(rc + (yv - rc) * f)
                                newG(x) = CSng(gc + (yv - gc) * f)
                                newB(x) = CSng(bc + (yv - bc) * f)
                                changed(x) = True
                                any = True
                            Next
                            If any Then store(y, newR, newG, newB, changed)
                        Next
                    Finally
                        PlanePool(Of Single).Return(r)
                        PlanePool(Of Single).Return(g)
                        PlanePool(Of Single).Return(b)
                        PlanePool(Of Single).Return(luma)
                        PlanePool(Of Single).Return(logLuma)
                        PlanePool(Of Single).Return(near)
                        PlanePool(Of Single).Return(rowMax)
                    End Try
                End Sub)
        End Sub

        ''' <summary>Band mal Saettigungsgewicht eines Bildpunkts (Linearlicht): der Punkt wird auf
        ''' seinen groessten Kanal normiert und nach sRGB kodiert, davon Farbton und Saettigung im HSV.</summary>
        Private Shared Function DefringeBandHueWeight(red As Double, green As Double, blue As Double,
                                                      low As Double, high As Double) As Double
            Dim peak = Math.Max(Math.Max(Math.Max(red, green), blue), 0.000001)
            Dim sr = LinearToSrgb(Math.Min(1.0, Math.Max(0.0, red / peak)))
            Dim sg = LinearToSrgb(Math.Min(1.0, Math.Max(0.0, green / peak)))
            Dim sb = LinearToSrgb(Math.Min(1.0, Math.Max(0.0, blue / peak)))
            Dim top = Math.Max(Math.Max(sr, sg), sb)
            Dim bottom = Math.Min(Math.Min(sr, sg), sb)
            If Not top > 0.0 Then Return 0.0
            Dim saturation = (top - bottom) / Math.Max(top, 0.000001)
            Dim saturationWeight = DefringeSmoothstep(DefringeBandSaturationStart, DefringeBandSaturationFull, saturation)
            If Not saturationWeight > 0.0 Then Return 0.0
            Dim spread = Math.Max(top - bottom, 0.000001)
            Dim sector As Double
            If top = sr Then
                Dim t = (sg - sb) / spread
                sector = t - 6.0 * Math.Floor(t / 6.0)
            ElseIf top = sg Then
                sector = (sb - sr) / spread + 2.0
            Else
                sector = (sr - sg) / spread + 4.0
            End If
            Dim hue = sector * 60.0
            Dim u = (hue - DefringeBandHueOrigin) / DefringeBandHueSpan * 100.0
            Dim band = DefringeSmoothstep(low - DefringeBandHueRamp, low, u) *
                       (1.0 - DefringeSmoothstep(high, high + DefringeBandHueRamp, u))
            Return band * saturationWeight
        End Function

    End Class

End Namespace
