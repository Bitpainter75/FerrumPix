Imports System
Imports System.Numerics
Imports SkiaSharp

Namespace Services

    ' STRUKTUR, FASSUNG 1 (ImageAdjustments.StructureVersion).
    '
    ' Die Fassung 0 (ApplyStructure) ist eine Unschaerfemaske mit Sigma 1,24. Gemessen gegen die
    ' Referenz wirkt sie nur in den feinsten beiden Baendern und dort zu stark: sie hebt Korn, wo die
    ' Referenz Flaechen zeichnet (Audits/RENDERPIPELINE.md, "Struktur
    ' (Fassung 1)").
    '
    ' Die Fassung 1 nimmt je Kanal einen Fuehrungsfilter als Basis: Kastenmittel mit Radius 12 auf einem
    ' um 3 verkleinerten Raster, Schwelle 0,004 auf Werten von 0 bis 1. Der Abstand zur Basis geht mit
    ' einem gemessenen Gewicht dazu. An harten Kanten folgt die Basis dem Bild, dort entstehen kaum
    ' Saeume.
    '
    ' MASSSTAB. Der Radius steht in Punkten des vollen Bildes. Rechnet die Kette auf einer
    ' verkleinerten Quelle, schrumpft er im selben Verhaeltnis (StructureScaleFor); ohne das zeigte
    ' eine Vorschau mit 2 Megapixeln eine deutlich andere Struktur als die Ausgabe.
    '
    ' EIN KANAL NACH DEM ANDEREN, damit nur fuenf Felder in Rastergroesse liegen statt fuenfzehn.
    Partial Public Class ImageProcessor

        ''' <summary>Radius der Kastenmittel in Punkten des vollen Bildes.</summary>
        Private Const StructureRadius As Double = 12.0

        ''' <summary>Schwelle des Fuehrungsfilters, als Varianz auf Werten von 0 bis 1.</summary>
        Private Const StructureEdgeEpsilon As Single = 0.004F

        ''' <summary>Groesster Kastenradius in Rasterpunkten; so weit laufen die Schleifen des Shaders.
        ''' Unter Radius 8 bleibt das Raster ganz, darueber halbiert oder drittelt es sich.</summary>
        Private Const StructureBoxMaxRadius As Integer = 8

        ''' <summary>So viele Zeilen summiert ein Streifen der senkrechten Kastenmittel am Stueck. Fest und
        ''' nicht nach der Zahl der Kerne: sonst haenge die letzte Stelle der Summen vom Rechner ab.</summary>
        Private Const StructureStripRows As Integer = 64

        Private Shared ReadOnly StructureAmountNodes As Single() = {-1.0F, -0.5F, -0.25F, 0.0F, 0.25F, 0.5F, 1.0F}
        Private Shared ReadOnly StructureWeights As Single() = {-0.87F, -0.54F, -0.31F, 0.0F, 0.27F, 0.48F, 0.76F}

        ''' <summary>Das Gewicht des Abstands zur Basis zur Reglerstellung (-1 bis 1), zwischen den
        ''' gemessenen Stellungen linear.</summary>
        Friend Shared Function StructureWeight(amount As Single) As Single
            Return SharpenInterpolate(Clamp(amount, -1, 1), StructureAmountNodes, StructureWeights)
        End Function

        ''' <summary>Raster und Kastenradius zum Massstab <paramref name="scale"/> der Quelle.</summary>
        Private Shared Function StructureGrid(scale As Double) As (Factor As Integer, BoxRadius As Integer)
            Dim radius = StructureRadius * Math.Max(0.0, Math.Min(1.0, scale))
            Dim factor = Math.Max(1, CInt(Math.Floor(radius / 4.0)))
            Return (factor, Math.Max(1, CInt(Math.Round(radius / factor))))
        End Function

        ''' <summary>Verhaeltnis der Quelle, auf der gerechnet wird, zum vollen Bild des Rezepts, nie ueber
        ''' 1. Gemessen an der Quelle VOR der Geometrie: Zuschnitt, Drehung und Bildgroesse wirken auf
        ''' Vorschau und Ausgabe gleich. Ohne Bezugsgroesse im Rezept gilt die der Datei
        ''' (<see cref="_fileLongEdge"/>), ohne auch die 1.</summary>
        Private Shared Function StructureScaleFor(sourceWidth As Integer, sourceHeight As Integer, adj As ImageAdjustments) As Double
            If adj Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return 1.0
            Dim fullEdge = If(adj.SourceWidthPixels > 0 AndAlso adj.SourceHeightPixels > 0,
                              Math.Max(adj.SourceWidthPixels, adj.SourceHeightPixels), _fileLongEdge)
            If fullEdge <= 0 Then Return 1.0
            Return Math.Min(1.0, Math.Max(sourceWidth, sourceHeight) / CDbl(fullEdge))
        End Function

        ''' <summary>Die lange Kante der Datei, waehrend <see cref="RenderPreviewBitmap"/> aus ihr eine kleine
        ''' Fassung rechnet und das Rezept keine Masse nennt (vom Stapel geschrieben); sonst 0. Je Faden wie
        ''' <see cref="_objectSourceScale"/>. Nicht ins Rezept: dort wuerde sie auch Objekte umrechnen.</summary>
        <ThreadStatic> Private Shared _fileLongEdge As Integer

        ''' <summary>Der Wert fuer <see cref="_fileLongEdge"/>; 0, wenn ihn niemand braucht.</summary>
        Private Shared Function FileLongEdgeForStructure(sourcePath As String, adj As ImageAdjustments) As Integer
            If adj Is Nothing OrElse (adj.SourceWidthPixels > 0 AndAlso adj.SourceHeightPixels > 0) Then Return 0
            Dim used = adj.UsesStructureVersion1() OrElse
                       (adj.MaskedAdjustmentLayers IsNot Nothing AndAlso
                        adj.MaskedAdjustmentLayers.Any(Function(l) l?.Adjustments IsNot Nothing AndAlso l.Adjustments.UsesStructureVersion1()))
            If Not used Then Return 0
            Dim size = GetOrientedImageSize(sourcePath)
            Return Math.Max(size.Width, size.Height)
        End Function

        ''' <summary>Der Massstab, mit dem die Struktur eines Objekts rechnet, waehrend seine Ebene durch die
        ''' Kette laeuft; Nothing fuer das Bild. Je Faden wie _objectFrame.</summary>
        <ThreadStatic> Private Shared _objectSourceScale As Double?

        ''' <summary>Verhaeltnis der Szene, in der ein Objekt liegt, zur Ausgabe des Rezepts, nie ueber 1. Ein
        ''' Objekt entsteht nach der Geometrie, sein Bezug ist deshalb die Ausgabegroesse und nicht die
        ''' Quelle (<see cref="StructureScaleFor"/>).</summary>
        Friend Shared Function ObjectSceneScale(sceneWidth As Integer, sceneHeight As Integer, adj As ImageAdjustments) As Double
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return 1.0
            Dim output = ComputeGeometryOutputSize(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            If output.Width <= 0 OrElse output.Height <= 0 Then Return 1.0
            Return Math.Min(1.0, Math.Max(sceneWidth, sceneHeight) / CDbl(Math.Max(output.Width, output.Height)))
        End Function

        ''' <summary>Die Struktur auf dem 8-Bit-Bild in der Fassung des Rezepts.</summary>
        Private Shared Function ApplyStructureStage(source As SKBitmap, adj As ImageAdjustments, scale As Double) As SKBitmap
            Dim amount = adj.[Structure] / 100.0F
            Return If(adj.UsesStructureVersion1(), ApplyGuidedStructure(source, amount, scale), ApplyStructure(source, amount))
        End Function

        ''' <summary>Dasselbe auf dem tiefen Bild.</summary>
        Private Shared Function ApplyStructureStageDeep(deep As SKBitmap, adj As ImageAdjustments, scale As Double) As SKBitmap
            Dim amount = adj.[Structure] / 100.0F
            Return If(adj.UsesStructureVersion1(), ApplyGuidedStructureDeep(deep, amount, scale), ApplyStructureDeep(deep, amount))
        End Function

        ''' <summary>Dasselbe auf der Karte.</summary>
        Private Shared Function StructureStageOnGpu(adj As ImageAdjustments, scale As Double) As Func(Of GRContext, SKImage, SKSurface)
            Dim amount = adj.[Structure] / 100.0F
            Return If(adj.UsesStructureVersion1(), GuidedStructureOnGpu(amount, scale), StructureOnGpu(amount))
        End Function

        ' ── Prozessor ────────────────────────────────────────────────────────────

        ''' <summary>Die Fassung 1 auf dem 8-Bit-Bild. Teiltransparente Punkte rechnen auf ihrer Farbe ohne
        ''' Deckkraft, wie in der Klarheit.</summary>
        Private Shared Function ApplyGuidedStructure(source As SKBitmap, amount As Single, scale As Double) As SKBitmap
            Dim width = source.Width, height = source.Height
            Dim weight = StructureWeight(amount)
            Dim result = New SKBitmap(width, height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(length)
                ' Alpha und eine Zeilenauffuellung kommen mit; die drei Farben schreibt die Schleife.
                Buffer.BlockCopy(srcBuf, 0, dstBuf, 0, length)
                Dim src = srcBuf, dst = dstBuf
                For Each channelIndex In {ri, gi, bi}
                    Dim channel = channelIndex
                    RunGuidedStructureChannel(width, height, scale, weight,
                        Sub(y, values)
                            Dim o = y * stride
                            For x = 0 To width - 1
                                Dim a = CInt(src(o + ai))
                                Dim v = CInt(src(o + channel))
                                If a <> 255 Then v = If(a = 0, 0, Math.Min(255, v * 255 \ a))
                                values(x) = v * (1.0F / 255.0F)
                                o += 4
                            Next
                        End Sub,
                        Sub(y, values)
                            Dim o = y * stride
                            For x = 0 To width - 1
                                Dim v = CInt(Math.Max(0.0F, Math.Min(255.0F, MathF.Floor(values(x) * 255.0F + 0.5F))))
                                Dim a = CInt(src(o + ai))
                                If a <> 255 Then v = Math.Min(a, v * a \ 255)
                                dst(o + channel) = CByte(v)
                                o += 4
                            Next
                        End Sub)
                Next
                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), length)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Die Fassung 1 auf dem tiefen Bild, dieselbe Rechnung ohne die Rundung auf 8 Bit.</summary>
        Private Shared Function ApplyGuidedStructureDeep(deep As SKBitmap, amount As Single, scale As Double) As SKBitmap
            Dim planes = DeepPlanes.Load(deep)
            If planes Is Nothing Then Return Nothing
            Dim width = planes.Width
            For Each channelPlane In {planes.R, planes.G, planes.B}
                Dim plane = channelPlane
                RunGuidedStructureChannel(width, planes.Height, scale, StructureWeight(amount),
                    Sub(y, values)
                        Dim at = y * width
                        For x = 0 To width - 1
                            values(x) = plane(at + x) * (1.0F / 255.0F)
                        Next
                    End Sub,
                    Sub(y, values)
                        Dim at = y * width
                        For x = 0 To width - 1
                            plane(at + x) = values(x) * 255.0F
                        Next
                    End Sub)
            Next
            Return planes.ToBitmap()
        End Function

        ''' <summary>Rechnet einen Kanal: <paramref name="load"/> liefert eine Zeile mit Werten von 0 bis 1,
        ''' <paramref name="store"/> nimmt die fertige Zeile. Geschrieben wird erst, wenn alle Geraden
        ''' stehen; Quelle und Ziel duerfen dasselbe Feld sein.</summary>
        Private Shared Sub RunGuidedStructureChannel(width As Integer, height As Integer, scale As Double, weight As Single,
                                                     load As Action(Of Integer, Single()), store As Action(Of Integer, Single()))
            Dim grid = StructureGrid(scale)
            Dim factor = grid.Factor, radius = grid.BoxRadius
            Dim smallWidth = (width + factor - 1) \ factor, smallHeight = (height + factor - 1) \ factor
            Dim count = smallWidth * smallHeight
            Dim cells = PlanePool(Of Single).Rent(count)
            Dim first = PlanePool(Of Single).Rent(count), second = PlanePool(Of Single).Rent(count)
            Dim slope = PlanePool(Of Single).Rent(count), offset = PlanePool(Of Single).Rent(count)
            Try
                ' Das Raster: je Feld das Mittel, am rechten und unteren Rand ueber die vorhandenen Punkte.
                ' Gleich dahinter die waagerechten Mittel von Wert und Quadrat.
                ForEachRow(width, smallHeight,
                    Sub(sy)
                        Dim values = PlanePool(Of Single).Rent(width)
                        Dim squares = PlanePool(Of Single).Rent(smallWidth)
                        Try
                            Dim row = sy * smallWidth
                            If factor = 1 Then
                                load(sy, values)
                                Array.Copy(values, 0, cells, row, width)
                            Else
                                Array.Clear(cells, row, smallWidth)
                                Dim top = sy * factor, bottom = Math.Min(height, top + factor)
                                For y = top To bottom - 1
                                    load(y, values)
                                    Dim x = 0
                                    For sx = 0 To smallWidth - 1
                                        Dim sum = 0.0F
                                        Dim last = Math.Min(width, x + factor)
                                        While x < last
                                            sum += values(x)
                                            x += 1
                                        End While
                                        cells(row + sx) += sum
                                    Next
                                Next
                                Dim rows = bottom - top
                                For sx = 0 To smallWidth - 1
                                    cells(row + sx) /= rows * (Math.Min(width, (sx + 1) * factor) - sx * factor)
                                Next
                            End If
                            For x = 0 To smallWidth - 1
                                squares(x) = cells(row + x) * cells(row + x)
                            Next
                            StructureRowMean(cells, row, first, row, smallWidth, radius)
                            StructureRowMean(squares, 0, second, row, smallWidth, radius)
                        Finally
                            PlanePool(Of Single).Return(values)
                            PlanePool(Of Single).Return(squares)
                        End Try
                    End Sub)
                ' Senkrecht, dabei gleich die Geraden: a = Varianz / (Varianz + Schwelle), b = Mittel - a Mittel.
                StructureColumnMeans(first, second, slope, offset, smallWidth, smallHeight, radius, toLines:=True)
                ' Beide Koeffizienten noch einmal gemittelt.
                ForEachRow(smallWidth, smallHeight,
                    Sub(sy)
                        StructureRowMean(slope, sy * smallWidth, first, sy * smallWidth, smallWidth, radius)
                        StructureRowMean(offset, sy * smallWidth, second, sy * smallWidth, smallWidth, radius)
                    End Sub)
                StructureColumnMeans(first, second, slope, offset, smallWidth, smallHeight, radius, toLines:=False)

                Dim left(width - 1) As Integer, right(width - 1) As Integer
                Dim share(width - 1) As Single
                For x = 0 To width - 1
                    Dim fx = Math.Max(0.0F, Math.Min(CSng(smallWidth - 1), (x + 0.5F) / factor - 0.5F))
                    left(x) = CInt(Math.Floor(fx))
                    right(x) = Math.Min(smallWidth - 1, left(x) + 1)
                    share(x) = fx - left(x)
                Next
                ForEachRow(width, height,
                    Sub(y)
                        Dim values = PlanePool(Of Single).Rent(width)
                        Dim lineA = PlanePool(Of Single).Rent(smallWidth), lineB = PlanePool(Of Single).Rent(smallWidth)
                        Try
                            load(y, values)
                            Dim fy = Math.Max(0.0F, Math.Min(CSng(smallHeight - 1), (y + 0.5F) / factor - 0.5F))
                            Dim y0 = CInt(Math.Floor(fy))
                            Dim upper = y0 * smallWidth, lower = Math.Min(smallHeight - 1, y0 + 1) * smallWidth
                            Dim ty = fy - y0
                            If factor = 1 Then
                                For x = 0 To width - 1
                                    Dim v = values(x)
                                    values(x) = v + (v - (slope(upper + x) * v + offset(upper + x))) * weight
                                Next
                            Else
                                ' Erst die Zeile der Koeffizienten zwischen den Rasterzeilen, dann nur noch waagerecht.
                                For x = 0 To smallWidth - 1
                                    lineA(x) = slope(upper + x) + (slope(lower + x) - slope(upper + x)) * ty
                                    lineB(x) = offset(upper + x) + (offset(lower + x) - offset(upper + x)) * ty
                                Next
                                For x = 0 To width - 1
                                    Dim x0 = left(x), x1 = right(x), tx = share(x), v = values(x)
                                    Dim a = lineA(x0) + (lineA(x1) - lineA(x0)) * tx
                                    Dim b = lineB(x0) + (lineB(x1) - lineB(x0)) * tx
                                    values(x) = v + (v - (a * v + b)) * weight
                                Next
                            End If
                            store(y, values)
                        Finally
                            PlanePool(Of Single).Return(values)
                            PlanePool(Of Single).Return(lineA)
                            PlanePool(Of Single).Return(lineB)
                        End Try
                    End Sub)
            Finally
                PlanePool(Of Single).Return(cells)
                PlanePool(Of Single).Return(first)
                PlanePool(Of Single).Return(second)
                PlanePool(Of Single).Return(slope)
                PlanePool(Of Single).Return(offset)
            End Try
        End Sub

        ''' <summary>Fenstermittel einer Zeile, am Rand ueber die vorhandenen Punkte (wie BoxMean).</summary>
        Private Shared Sub StructureRowMean(source As Single(), sourceAt As Integer, target As Single(), targetAt As Integer,
                                            width As Integer, radius As Integer)
            Dim sum = 0.0F
            Dim count = 0
            For x = 0 To Math.Min(radius, width - 1)
                sum += source(sourceAt + x) : count += 1
            Next
            For x = 0 To width - 1
                target(targetAt + x) = sum / count
                If x + radius + 1 < width Then sum += source(sourceAt + x + radius + 1) : count += 1
                If x - radius >= 0 Then sum -= source(sourceAt + x - radius) : count -= 1
            Next
        End Sub

        ''' <summary>Senkrechte Fenstermittel zweier Felder in Streifen fester Hoehe, je Streifen mit einer
        ''' laufenden Summenzeile. Mit <paramref name="toLines"/> sind die Felder Mittel und Quadratmittel,
        ''' und heraus kommen die Geraden des Fuehrungsfilters.</summary>
        Private Shared Sub StructureColumnMeans(first As Single(), second As Single(), firstOut As Single(), secondOut As Single(),
                                                width As Integer, height As Integer, radius As Integer, toLines As Boolean)
            Dim strips = (height + StructureStripRows - 1) \ StructureStripRows
            Dim lanes = Vector(Of Single).Count
            Dim runStrip =
                Sub(strip As Integer)
                    Dim top = strip * StructureStripRows, bottom = Math.Min(height, top + StructureStripRows) - 1
                    Dim sums1 = PlanePool(Of Single).Rent(width), sums2 = PlanePool(Of Single).Rent(width)
                    Try
                        Array.Clear(sums1, 0, width)
                        Array.Clear(sums2, 0, width)
                        Dim count = 0
                        For y = Math.Max(0, top - radius) To Math.Min(height - 1, top + radius)
                            StructureAddRow(sums1, first, y * width, width)
                            StructureAddRow(sums2, second, y * width, width)
                            count += 1
                        Next
                        Dim epsilon = New Vector(Of Single)(StructureEdgeEpsilon)
                        For y = top To bottom
                            Dim row = y * width
                            Dim q = 1.0F / count
                            Dim x = 0
                            If toLines Then
                                While x <= width - lanes
                                    Dim m = New Vector(Of Single)(sums1, x) * q
                                    Dim variance = Vector.Max(Vector(Of Single).Zero, New Vector(Of Single)(sums2, x) * q - m * m)
                                    Dim a = variance / (variance + epsilon)
                                    a.CopyTo(firstOut, row + x)
                                    Dim b = m - a * m
                                    b.CopyTo(secondOut, row + x)
                                    x += lanes
                                End While
                                While x < width
                                    Dim m = sums1(x) * q
                                    Dim variance = Math.Max(0.0F, sums2(x) * q - m * m)
                                    Dim a = variance / (variance + StructureEdgeEpsilon)
                                    firstOut(row + x) = a
                                    secondOut(row + x) = m - a * m
                                    x += 1
                                End While
                            Else
                                While x <= width - lanes
                                    Dim v1 = New Vector(Of Single)(sums1, x) * q
                                    v1.CopyTo(firstOut, row + x)
                                    Dim v2 = New Vector(Of Single)(sums2, x) * q
                                    v2.CopyTo(secondOut, row + x)
                                    x += lanes
                                End While
                                While x < width
                                    firstOut(row + x) = sums1(x) * q
                                    secondOut(row + x) = sums2(x) * q
                                    x += 1
                                End While
                            End If
                            If y = bottom Then Exit For
                            Dim entering = If(y + radius + 1 < height, (y + radius + 1) * width, -1)
                            Dim leaving = If(y - radius >= 0, (y - radius) * width, -1)
                            StructureMoveRow(sums1, first, entering, leaving, width)
                            StructureMoveRow(sums2, second, entering, leaving, width)
                            If entering >= 0 Then count += 1
                            If leaving >= 0 Then count -= 1
                        Next
                    Finally
                        PlanePool(Of Single).Return(sums1)
                        PlanePool(Of Single).Return(sums2)
                    End Try
                End Sub
            If CLng(width) * height < ParallelPixelThreshold Then
                For strip = 0 To strips - 1
                    runStrip(strip)
                Next
            Else
                Threading.Tasks.Parallel.For(0, strips, runStrip)
            End If
        End Sub

        ''' <summary>Zaehlt eine Zeile zur Summenzeile.</summary>
        Private Shared Sub StructureAddRow(sums As Single(), values As Single(), at As Integer, width As Integer)
            Dim lanes = Vector(Of Single).Count
            Dim x = 0
            While x <= width - lanes
                Dim s = New Vector(Of Single)(sums, x) + New Vector(Of Single)(values, at + x)
                s.CopyTo(sums, x)
                x += lanes
            End While
            While x < width
                sums(x) += values(at + x)
                x += 1
            End While
        End Sub

        ''' <summary>Schiebt das Fenster um eine Zeile: die eintretende dazu, die austretende weg; -1 heisst,
        ''' dass es dort keine Zeile mehr gibt.</summary>
        Private Shared Sub StructureMoveRow(sums As Single(), values As Single(), entering As Integer, leaving As Integer, width As Integer)
            If entering >= 0 Then StructureAddRow(sums, values, entering, width)
            If leaving < 0 Then Return
            Dim lanes = Vector(Of Single).Count
            Dim x = 0
            While x <= width - lanes
                Dim s = New Vector(Of Single)(sums, x) - New Vector(Of Single)(values, leaving + x)
                s.CopyTo(sums, x)
                x += lanes
            End While
            While x < width
                sums(x) -= values(leaving + x)
                x += 1
            End While
        End Sub

        ' ── Karte ────────────────────────────────────────────────────────────────

        ''' <summary>Die Fassung 1 auf der Karte, ohne etwas zurueckzulesen; Szene und Anzeige im Reglerzug
        ''' nehmen denselben Weg. Je Kanal fuenf Durchgaenge auf dem Raster, zum Schluss einer ueber das
        ''' Bild. Die Kastenmittel summieren direkt statt laufend, das Bild weicht deshalb in Einzelfaellen
        ''' um eine Stufe vom Prozessor ab.</summary>
        Private Shared Function GuidedStructureOnGpu(amount As Single, scale As Double) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageStructure) Then Return Nothing
            Dim grid = StructureGrid(scale)
            If grid.BoxRadius > StructureBoxMaxRadius Then Return Nothing
            Dim weight = StructureWeight(amount)
            Return Function(gr, image)
                       Dim coefficients(2) As SKImage
                       Try
                           For channel = 0 To 2
                               coefficients(channel) = StructureLinesOnGpu(gr, image, channel, grid.Factor, grid.BoxRadius)
                               If coefficients(channel) Is Nothing Then Return Nothing
                           Next
                           Dim effect = StageEffect("Struktur Fuehrung", FloatShaderCommon & GuidedStructureShader)
                           Dim u = New SKRuntimeEffectUniforms(effect)
                           u("factor") = CSng(grid.Factor)
                           u("smallSize") = New Single() {coefficients(0).Width, coefficients(0).Height}
                           u("weight") = weight
                           Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image),
                                            ("linesR", coefficients(0)), ("linesG", coefficients(1)), ("linesB", coefficients(2)))
                       Finally
                           For Each coefficient In coefficients
                               coefficient?.Dispose()
                           Next
                       End Try
                   End Function
        End Function

        ''' <summary>Die gemittelten Geraden eines Kanals auf dem Raster, oder Nothing, wenn eine Flaeche
        ''' nicht anlegbar ist.</summary>
        Private Shared Function StructureLinesOnGpu(gr As GRContext, image As SKImage, channel As Integer,
                                                    factor As Integer, boxRadius As Integer) As SKImage
            Dim smallWidth = (image.Width + factor - 1) \ factor, smallHeight = (image.Height + factor - 1) \ factor
            Dim cells = StageEffect("Struktur Feldmittel", FloatShaderCommon & StructureCellShader)
            Dim box = StageEffect("Struktur Kastenmittel", FloatShaderCommon & StructureBoxShader)
            Dim cu = New SKRuntimeEffectUniforms(cells)
            cu("factor") = CSng(factor)
            cu("size") = New Single() {image.Width, image.Height}
            cu("channel") = New Single() {If(channel = 0, 1, 0), If(channel = 1, 1, 0), If(channel = 2, 1, 0)}
            Dim pass = Function(input As SKImage, horizontal As Boolean, squareIn As Boolean, linesOut As Boolean) As SKImage
                           If input Is Nothing Then Return Nothing
                           Dim u = New SKRuntimeEffectUniforms(box)
                           u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                           u("size") = New Single() {smallWidth, smallHeight}
                           u("radius") = CSng(boxRadius)
                           u("squareIn") = If(squareIn, 1.0F, 0.0F)
                           u("linesOut") = If(linesOut, 1.0F, 0.0F)
                           u("epsilon") = StructureEdgeEpsilon
                           Using surface = DrawInto(NewFloatSurface(gr, smallWidth, smallHeight), smallWidth, smallHeight, box, u, ("data", input))
                               Return surface?.Snapshot()
                           End Using
                       End Function
            Using cellSurface = DrawInto(NewFloatSurface(gr, smallWidth, smallHeight), smallWidth, smallHeight, cells, cu, ("src", image)),
                  cellImage = cellSurface?.Snapshot(),
                  across = pass(cellImage, True, True, False),
                  lines = pass(across, False, False, True),
                  linesAcross = pass(lines, True, False, False)
                Return pass(linesAcross, False, False, False)
            End Using
        End Function

        ' Das Mittel eines Kanals ueber factor x factor Punkte (hoechstens 3), 0 bis 1.
        Private Const StructureCellShader As String = "
uniform shader src;
uniform float factor;
uniform float2 size;
uniform float3 channel;
half4 main(float2 p) {
    float2 origin = floor(p) * factor;
    float sum = 0.0; float count = 0.0;
    for (int y = 0; y < 3; y++) {
        for (int x = 0; x < 3; x++) {
            float2 q = float2(float(x), float(y));
            if (q.x < factor && q.y < factor && origin.x + q.x < size.x && origin.y + q.y < size.y) {
                sum += dot(unpremulBytes(toBytes(src.eval(origin + q + 0.5))), channel);
                count += 1.0;
            }
        }
    }
    float2 v = splitValue(sum / (count * 255.0));
    return half4(half(v.x), half(v.y), 0.0, 1.0);
}
"

        ' Fenstermittel in einer Richtung, am Rand gekuerzt. Je Feld zwei Werte (grob und Rest); mit
        ' squareIn aus dem Feldmittel I die Werte I und I^2, mit linesOut aus deren Mitteln die Geraden.
        Private Const StructureBoxShader As String = "
uniform shader data;
uniform float2 direction;
uniform float2 size;
uniform float radius;
uniform float squareIn;
uniform float linesOut;
uniform float epsilon;
half4 main(float2 p) {
    float first = 0.0; float second = 0.0; float count = 0.0;
    for (int i = -8; i <= 8; i++) {
        float2 q = p + direction * float(i);
        if (abs(float(i)) <= radius && q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) {
            half4 t = data.eval(q);
            float v = joinValue(t.xy);
            first += v;
            second += squareIn > 0.5 ? v * v : joinValue(t.zw);
            count += 1.0;
        }
    }
    first /= count;
    second /= count;
    if (linesOut > 0.5) {
        float variance = max(0.0, second - first * first);
        float slope = variance / (variance + epsilon);
        second = first - slope * first;
        first = slope;
    }
    float2 a = splitValue(first);
    float2 b = splitValue(second);
    return half4(half(a.x), half(a.y), half(b.x), half(b.y));
}
"

        Private Const GuidedStructureShader As String = "
uniform shader src;
uniform shader linesR;
uniform shader linesG;
uniform shader linesB;
uniform float factor;
uniform float2 smallSize;
uniform float weight;
float2 pairOf(half4 t) {
    return float2(joinValue(t.xy), joinValue(t.zw));
}
float enhanced(float value, float2 v00, float2 v01, float2 v10, float2 v11, float2 t) {
    float2 line = mix(mix(v00, v01, t.x), mix(v10, v11, t.x), t.y);
    float v = value / 255.0;
    float o = v + (v - (line.x * v + line.y)) * weight;
    return clamp(floor(o * 255.0 + 0.5), 0.0, 255.0);
}
half4 main(float2 p) {
    float2 f = clamp((floor(p) + 0.5) / factor - 0.5, float2(0.0), smallSize - 1.0);
    float2 c0 = floor(f);
    float2 c1 = min(smallSize - 1.0, c0 + 1.0);
    float2 t = f - c0;
    float2 p00 = c0 + 0.5;
    float2 p01 = float2(c1.x, c0.y) + 0.5;
    float2 p10 = float2(c0.x, c1.y) + 0.5;
    float2 p11 = c1 + 0.5;
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float r = enhanced(c.r, pairOf(linesR.eval(p00)), pairOf(linesR.eval(p01)), pairOf(linesR.eval(p10)), pairOf(linesR.eval(p11)), t);
    float g = enhanced(c.g, pairOf(linesG.eval(p00)), pairOf(linesG.eval(p01)), pairOf(linesG.eval(p10)), pairOf(linesG.eval(p11)), t);
    float l = enhanced(c.b, pairOf(linesB.eval(p00)), pairOf(linesB.eval(p01)), pairOf(linesB.eval(p10)), pairOf(linesB.eval(p11)), t);
    return writePremul(float3(r, g, l), b.a);
}
"
    End Class
End Namespace
