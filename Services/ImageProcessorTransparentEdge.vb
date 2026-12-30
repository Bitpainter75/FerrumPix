Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ' Raender zur Transparenz in den Stufen, die ihre Nachbarn lesen (ImageAdjustments.TransparentEdgeModel).
    '
    ' Klarheit, Struktur, Schaerfe und die Rauschminderungen mit Fenster lesen durchsichtige Nachbarn
    ' als Schwarz: am Rand eines freigestellten Motivs entsteht ein heller oder dunkler Saum. In der
    ' Fassung 1 rechnen sie auf einem DECKEND AUFGEFUELLTEN Bild, die Stufe selbst bleibt dieselbe:
    '
    ' 1. Auffuellen: jeder nicht deckende Bildpunkt bekommt die Farbe seiner Umgebung, nach Deckkraft
    '    gewichtet. Das Bild wird dafuer von Stufe zu Stufe halbiert (Farbe mal Deckkraft, bis 1 x 1)
    '    und von grob nach fein in die Luecken gelesen. Gerechnet wird im Rechteck um alles, was
    '    ueberhaupt deckt; ausserhalb gilt der naechste Punkt seines Rands. So haengt das Ergebnis
    '    nicht daran, wo ein Objekt auf seiner Ebene liegt und wie gross sie ist (Anzeige und Export).
    ' 2. Die Stufe rechnet auf dem deckenden Bild.
    ' 3. Zusammensetzen: deckende Bildpunkte tragen das Ergebnis der Stufe unveraendert; halb
    '    durchsichtige ihre eigene Farbe plus das, was die Stufe an der aufgefuellten geaendert hat;
    '    durchsichtige bleiben leer. Die Deckkraft aendert sich nicht.
    '
    ' PROZESSOR UND KARTE RECHNEN GANZZAHLIG DASSELBE; wer eine Formel aendert, aendert die andere mit.
    ' Das tiefe Bild rechnet dieselben Formeln in Gleitkomma. Ein deckendes Bild laeuft nie hier durch.
    '
    ' Gerechnet wird auf dem Ausschnitt um das, was deckt, und Stufen mit einer Reichweite nach der
    ' Bildkante messen sie an der gedeckten Flaeche (ImageProcessorTransparentExtent.vb).
    '
    ' DER DUNST geht nicht diesen Weg, er schaetzt aus den gedeckten Zellen
    ' (ImageProcessorTransparentHaze.vb).
    Partial Public Class ImageProcessor

        ''' <summary>Was eine Stufe auf der Karte vom aufgefuellten Bild und vom Original (fuer dessen
        ''' Deckkraft) bekommt.</summary>
        Private Delegate Function CoveredGpuStage(gr As GRContext, filled As SKImage, original As SKImage) As SKSurface

        ''' <summary>Wie RunDetailStage, auf dem aufgefuellten Bild, wenn <paramref name="fillArea"/>
        ''' nicht leer ist (NeedsTransparentEdgeFill). <paramref name="onCrop"/>: auf dem Ausschnitt um
        ''' das, was deckt; nur ohne ihn sieht die Stufe das Bild in seiner Groesse (Schaerfe: ihre
        ''' Rauschmaske hat sie auch).</summary>
        Private Shared Function RunSurroundStage(session As GpuDetailSession, processed As SKBitmap, ByRef owned As Boolean,
                                                 fillArea As TransparentEdgeArea, measureName As String,
                                                 gpu As Func(Of GRContext, SKImage, SKSurface),
                                                 cpu As Func(Of SKBitmap, SKBitmap),
                                                 deepStage As Func(Of SKBitmap, SKBitmap),
                                                 Optional onCrop As Boolean = True) As SKBitmap
            If fillArea.IsEmpty Then Return RunDetailStage(session, processed, owned, measureName, gpu, cpu, deepStage)
            Dim bounds = fillArea.Bounds
            If Not onCrop Then
                Return RunDetailStage(session, processed, owned, measureName, OnFilledGpu(gpu, bounds),
                                      Function(s) ApplyOnFilled(s, bounds, Function(filled, original) cpu(filled)),
                                      Function(d) ApplyOnFilledDeep(d, bounds, Function(filled, original) deepStage(filled)))
            End If
            Dim whole = fillArea.OnOwnCrop().Bounds
            Return RunDetailStage(session, processed, owned, measureName, OnCropGpu(OnFilledGpu(gpu, whole), bounds),
                                  Function(s) ApplyOnCrop(s, bounds, Function(c) ApplyOnFilled(c, whole, Function(filled, original) cpu(filled))),
                                  Function(d) ApplyOnCrop(d, bounds, Function(c) ApplyOnFilledDeep(c, whole, Function(filled, original) deepStage(filled))))
        End Function

        ' ── Hat das Bild Transparenz? ────────────────────────────────────────────

        ''' <summary>Der Name des Bilds vor der Punktkette fuer die Frage nach der Transparenz: Quelle,
        ''' Groesse, Stempel und Rezept bis zum Farbrauschen. Die Stufen danach aendern die Frage
        ''' nicht. Gesetzt wie _detailSourceKey.</summary>
        <ThreadStatic> Private Shared _transparencyKey As String

        Private Const TransparencyAnswersKept As Integer = 6
        Private Shared ReadOnly _transparencyAnswers As New List(Of KeyValuePair(Of String, TransparentEdgeArea))()

        ''' <summary>Die gedeckte Flaeche, auf der die Stufen dieses Laufs rechnen (TransparentEdgeFillArea),
        ''' oder leer, wenn sie es nicht muessen: Fassung 0 oder keine Transparenz im Bild. Unter
        ''' _transparencyKey gemerkt; ein ausstehendes Bild misst die Karte, es bleibt dort.</summary>
        Private Shared Function NeedsTransparentEdgeFill(session As GpuDetailSession, ByRef processed As SKBitmap,
                                                         ByRef owned As Boolean, adj As ImageAdjustments) As TransparentEdgeArea
            If processed Is Nothing Then Return Nothing
            ' Der Weichzeichner eines Objekts richtet sich ebenfalls nach der gedeckten Flaeche (ObjectFrame).
            If Not adj.UsesTransparentEdgeModel1() AndAlso
               Not (adj.Blur > 0 AndAlso ObjectFrameFor(processed.Width, processed.Height) IsNot Nothing) Then Return Nothing
            If processed.ColorType <> SKColorType.Rgba8888 AndAlso processed.ColorType <> SKColorType.Bgra8888 Then Return Nothing
            If processed.AlphaType = SKAlphaType.Opaque Then Return Nothing
            Dim key = _transparencyKey
            If key IsNot Nothing Then
                SyncLock _transparencyAnswers
                    For Each answer In _transparencyAnswers
                        If String.Equals(answer.Key, key, StringComparison.Ordinal) Then Return answer.Value
                    Next
                End SyncLock
            End If
            Dim area As TransparentEdgeArea = Nothing
            If Not (IsGpuPending(processed) AndAlso session IsNot Nothing AndAlso
                    session.TryMeasure(processed, Function(gr, image) MeasureTransparentEdgeAreaOnGpu(gr, image, TransparentEdgeFillAreaOnGpu(gr, image)), area)) Then
                processed = BringDetailSessionHome(session, processed, owned)
                area = MeasureTransparentEdgeArea(processed, TransparentEdgeFillArea(processed))
            End If
            If key IsNot Nothing Then
                SyncLock _transparencyAnswers
                    _transparencyAnswers.Add(New KeyValuePair(Of String, TransparentEdgeArea)(key, area))
                    If _transparencyAnswers.Count > TransparencyAnswersKept Then _transparencyAnswers.RemoveAt(0)
                End SyncLock
            End If
            Return area
        End Function

        ''' <summary>Das kleinste Rechteck um alle Bildpunkte, die nicht ganz durchsichtig sind; leer,
        ''' wenn das Bild deckt oder ganz leer ist.</summary>
        Friend Shared Function TransparentEdgeFillArea(bitmap As SKBitmap) As SKRectI
            If bitmap Is Nothing OrElse IsFullyOpaque(bitmap) Then Return SKRectI.Empty
            If bitmap.ColorType <> SKColorType.Rgba8888 AndAlso bitmap.ColorType <> SKColorType.Bgra8888 Then Return SKRectI.Empty
            Dim pixels = bitmap.GetPixels()
            If pixels = IntPtr.Zero Then Return SKRectI.Empty
            Dim width = bitmap.Width, height = bitmap.Height, stride = bitmap.RowBytes
            Dim firstOfRow = New Integer(height - 1) {}, lastOfRow = New Integer(height - 1) {}
            Parallel.For(0, height,
                Function() New Byte(width * 4 - 1) {},
                Function(y, state, row)
                    Runtime.InteropServices.Marshal.Copy(IntPtr.Add(pixels, y * stride), row, 0, row.Length)
                    Dim first = 0, last = width - 1
                    While first < width AndAlso row(first * 4 + 3) = 0
                        first += 1
                    End While
                    While last > first AndAlso row(last * 4 + 3) = 0
                        last -= 1
                    End While
                    firstOfRow(y) = first
                    lastOfRow(y) = last
                    Return row
                End Function,
                Sub(row)
                End Sub)
            Dim left = width, right = -1, top = -1, bottom = -1
            For y = 0 To height - 1
                If firstOfRow(y) >= width Then Continue For
                If top < 0 Then top = y
                bottom = y
                left = Math.Min(left, firstOfRow(y))
                right = Math.Max(right, lastOfRow(y))
            Next
            Return If(top < 0, SKRectI.Empty, New SKRectI(left, top, right + 1, bottom + 1))
        End Function

        ''' <summary>TransparentEdgeFillArea auf der Karte: erst die Frage nach der Transparenz, dann je
        ''' Spalte und je Zeile, ob dort etwas deckt.</summary>
        Private Shared Function TransparentEdgeFillAreaOnGpu(gr As GRContext, image As SKImage) As SKRectI
            If Not ReduceAlphaOnGpu(gr, image, 8, 8, 32, 32, searchTransparent:=True).Contains(True) Then Return SKRectI.Empty
            Dim columns = ReduceAlphaOnGpu(gr, image, 1, 8, image.Width, 1, searchTransparent:=False)
            Dim left = Array.IndexOf(columns, True)
            If left < 0 Then Return SKRectI.Empty
            Dim rows = ReduceAlphaOnGpu(gr, image, 8, 1, 1, image.Height, searchTransparent:=False)
            Return New SKRectI(left, Array.IndexOf(rows, True), Array.LastIndexOf(columns, True) + 1, Array.LastIndexOf(rows, True) + 1)
        End Function

        ''' <summary>Fasst je <paramref name="stepX"/> x <paramref name="stepY"/> Punkte zusammen, bis das
        ''' Feld hoechstens <paramref name="maxWidth"/> x <paramref name="maxHeight"/> gross ist, und liest
        ''' es zurueck: ist darunter ein Punkt, der nicht deckt (<paramref name="searchTransparent"/>)
        ''' oder der nicht leer ist?</summary>
        Private Shared Function ReduceAlphaOnGpu(gr As GRContext, image As SKImage, stepX As Integer, stepY As Integer,
                                                 maxWidth As Integer, maxHeight As Integer, searchTransparent As Boolean) As Boolean()
            Dim effect = StageEffect("Transparenz suchen", AlphaSearchShader)
            Dim current As SKSurface = Nothing
            Try
                Dim width = image.Width, height = image.Height
                Do
                    Dim nextWidth = (width + stepX - 1) \ stepX, nextHeight = (height + stepY - 1) \ stepY
                    Dim u = New SKRuntimeEffectUniforms(effect)
                    u("mode") = If(current IsNot Nothing, 2.0F, If(searchTransparent, 0.0F, 1.0F))
                    u("block") = New Single() {stepX, stepY}
                    u("size") = New Single() {width, height}
                    Dim reduced As SKSurface
                    If current Is Nothing Then
                        reduced = DrawStage(gr, nextWidth, nextHeight, effect, u, ("src", image))
                    Else
                        Using input = current.Snapshot()
                            reduced = DrawStage(gr, nextWidth, nextHeight, effect, u, ("src", input))
                        End Using
                    End If
                    If reduced Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                    current?.Dispose()
                    current = reduced
                    width = nextWidth : height = nextHeight
                Loop While width > maxWidth OrElse height > maxHeight
                Using small = New SKBitmap(New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                    If Not current.ReadPixels(small.Info, small.GetPixels(), small.RowBytes, 0, 0) Then
                        Throw New InvalidOperationException("Zuruecklesen von der Grafikkarte gescheitert.")
                    End If
                    Dim bytes = small.Bytes
                    Dim found = New Boolean(width * height - 1) {}
                    For i = 0 To found.Length - 1
                        found(i) = bytes(i * 4) <> 0
                    Next
                    Return found
                End Using
            Finally
                current?.Dispose()
            End Try
        End Function

        ' mode 0: nicht deckend, 1: nicht leer, 2: in einem schon zusammengefassten Feld gefunden.
        Private Const AlphaSearchShader As String = "
uniform shader src;
uniform float mode;
uniform float2 block;
uniform float2 size;
half4 main(float2 p) {
    float2 origin = floor(p) * block;
    float found = 0.0;
    for (int y = 0; y < 8; y++) {
        for (int x = 0; x < 8; x++) {
            float2 q = float2(float(x), float(y));
            if (q.x < block.x && q.y < block.y && origin.x + q.x < size.x && origin.y + q.y < size.y) {
                float4 b = toBytes(src.eval(origin + q + 0.5));
                if (mode < 0.5 ? b.a < 255.0 : (mode < 1.5 ? b.a > 0.0 : b.r > 0.0)) found = 1.0;
            }
        }
    }
    return half4(half(found), 0.0, 0.0, 1.0);
}
"

        ' ── Prozessor, 8 Bit ─────────────────────────────────────────────────────

        ''' <summary>Eine Verkleinerung beim Auffuellen: je Punkt drei Farbbytes in der Reihenfolge des
        ''' Bilds und an vierter Stelle das Gewicht.</summary>
        Private NotInheritable Class EdgeFillLevel
            Public Width As Integer
            Public Height As Integer
            Public Data As Byte()
        End Class

        ''' <summary>Rechnet eine Stufe auf dem aufgefuellten Bild und setzt das Ergebnis mit der
        ''' Deckkraft des Originals zusammen. <paramref name="stage"/> bekommt das aufgefuellte Bild und
        ''' das Original.</summary>
        Private Shared Function ApplyOnFilled(source As SKBitmap, area As SKRectI, stage As Func(Of SKBitmap, SKBitmap, SKBitmap)) As SKBitmap
            Using filled = PerformanceTraceService.Measure("Pixel: Rand zur Transparenz auffuellen", Function() FillTransparentEdges(source, area))
                If filled Is Nothing Then Return stage(source, source)
                Dim result = stage(filled, source)
                If result Is Nothing Then Return Nothing
                Try
                    Return PerformanceTraceService.Measure("Pixel: Rand zur Transparenz zusammensetzen",
                                                           Function() ComposeFilledStage(source, filled, result))
                Finally
                    If Not Object.ReferenceEquals(result, filled) Then result.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Das Bild deckend: wo es nicht deckt, steht die Farbe der Umgebung, ausserhalb von
        ''' <paramref name="area"/> die des naechsten Punkts darin. Nothing bei einem Format, das die
        ''' Stufen nicht als Bytes lesen.</summary>
        Private Shared Function FillTransparentEdges(source As SKBitmap, area As SKRectI) As SKBitmap
            Dim buffer As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            Try
                If Not TryRentRgbaLikeBuffer(source, buffer, length, stride, ri, gi, bi, ai) Then Return Nothing
                Dim w = source.Width, h = source.Height
                Dim premul = source.AlphaType <> SKAlphaType.Unpremul
                Dim levels As New List(Of EdgeFillLevel)()
                levels.Add(HalveForEdgeFill(buffer, area.Top * stride + area.Left * 4, stride, area.Width, area.Height, first:=premul))
                While levels(levels.Count - 1).Width > 1 OrElse levels(levels.Count - 1).Height > 1
                    Dim finer = levels(levels.Count - 1)
                    levels.Add(HalveForEdgeFill(finer.Data, 0, finer.Width * 4, finer.Width, finer.Height, first:=False))
                End While
                For i = levels.Count - 2 To 0 Step -1
                    Dim coarse = levels(i + 1), fine = levels(i)
                    ForEachRow(fine.Width, fine.Height,
                        Sub(y)
                            For x = 0 To fine.Width - 1
                                Dim o = (y * fine.Width + x) * 4
                                Dim weight = CInt(fine.Data(o + 3))
                                If weight = 255 Then Continue For
                                For c = 0 To 2
                                    Dim up = ReadFillAbove(coarse, x, y, c)
                                    fine.Data(o + c) = CByte((2 * (weight * CInt(fine.Data(o + c)) + (255 - weight) * up) + 255) \ 510)
                                Next
                            Next
                        End Sub)
                Next

                Dim nearest = levels(0)
                Dim bytes = buffer
                ForEachRow(area.Width, area.Height,
                    Sub(y)
                        For x = 0 To area.Width - 1
                            Dim o = (area.Top + y) * stride + (area.Left + x) * 4
                            Dim a = CInt(bytes(o + 3))
                            If a = 255 Then Continue For
                            For c = 0 To 2
                                Dim own = CInt(bytes(o + c))
                                If Not premul Then own = (2 * own * a + 255) \ 510
                                Dim rest = (2 * (255 - a) * ReadFillAbove(nearest, x, y, c) + 255) \ 510
                                bytes(o + c) = CByte(Math.Min(255, own + rest))
                            Next
                            bytes(o + 3) = 255
                        Next
                        Dim row = (area.Top + y) * stride
                        For x = 0 To area.Left - 1
                            System.Buffer.BlockCopy(bytes, row + area.Left * 4, bytes, row + x * 4, 4)
                        Next
                        For x = area.Right To w - 1
                            System.Buffer.BlockCopy(bytes, row + (area.Right - 1) * 4, bytes, row + x * 4, 4)
                        Next
                    End Sub)
                For y = 0 To h - 1
                    If y >= area.Top AndAlso y < area.Bottom Then Continue For
                    System.Buffer.BlockCopy(bytes, If(y < area.Top, area.Top, area.Bottom - 1) * stride, bytes, y * stride, w * 4)
                Next
                Dim result = New SKBitmap(w, h, source.ColorType, SKAlphaType.Premul)
                CopyRowsToBitmap(bytes, stride, result)
                Return result
            Finally
                ReturnPooledBuffer(buffer)
            End Try
        End Function

        ''' <summary>Halbe Kantenlaenge: je vier Punkte das nach Gewicht gewogene Mittel ihrer Farben,
        ''' als Gewicht deren Summe, hoechstens voll. <paramref name="start"/>: Lage des ersten
        ''' Punkts in den Daten. <paramref name="first"/>: die Eingabe ist
        ''' vormultipliziert, traegt also Farbe mal Deckkraft schon in sich.</summary>
        Private Shared Function HalveForEdgeFill(data As Byte(), start As Integer, stride As Integer, width As Integer, height As Integer,
                                                 first As Boolean) As EdgeFillLevel
            Dim halfWidth = (width + 1) \ 2, halfHeight = (height + 1) \ 2
            Dim target = New Byte(halfWidth * halfHeight * 4 - 1) {}
            ForEachRow(halfWidth, halfHeight,
                Sub(y)
                    For x = 0 To halfWidth - 1
                        Dim s0 = 0, s1 = 0, s2 = 0, sum = 0
                        For yy = 2 * y To Math.Min(height - 1, 2 * y + 1)
                            For xx = 2 * x To Math.Min(width - 1, 2 * x + 1)
                                Dim o = start + yy * stride + xx * 4
                                Dim weight = CInt(data(o + 3))
                                If weight = 0 Then Continue For
                                Dim factor = If(first, 255, weight)
                                s0 += factor * CInt(data(o)) : s1 += factor * CInt(data(o + 1)) : s2 += factor * CInt(data(o + 2))
                                sum += weight
                            Next
                        Next
                        If sum = 0 Then Continue For
                        Dim t = (y * halfWidth + x) * 4
                        target(t) = CByte(Math.Min(255, (2 * s0 + sum) \ (2 * sum)))
                        target(t + 1) = CByte(Math.Min(255, (2 * s1 + sum) \ (2 * sum)))
                        target(t + 2) = CByte(Math.Min(255, (2 * s2 + sum) \ (2 * sum)))
                        target(t + 3) = CByte(Math.Min(255, sum))
                    Next
                End Sub)
            Return New EdgeFillLevel With {.Width = halfWidth, .Height = halfHeight, .Data = target}
        End Function

        ''' <summary>Der Wert der naechstgroeberen Stufe an Punkt (x, y) der feineren, bilinear mit den
        ''' Gewichten 9, 3, 3 und 1; am Rand zaehlt der Randpunkt.</summary>
        Private Shared Function ReadFillAbove(coarse As EdgeFillLevel, x As Integer, y As Integer, channel As Integer) As Integer
            Dim px = x >> 1, py = y >> 1
            Dim nx = Math.Min(coarse.Width - 1, Math.Max(0, px + If((x And 1) = 0, -1, 1)))
            Dim ny = Math.Min(coarse.Height - 1, Math.Max(0, py + If((y And 1) = 0, -1, 1)))
            Dim data = coarse.Data, w = coarse.Width
            Return (9 * CInt(data((py * w + px) * 4 + channel)) + 3 * CInt(data((py * w + nx) * 4 + channel)) +
                    3 * CInt(data((ny * w + px) * 4 + channel)) + CInt(data((ny * w + nx) * 4 + channel)) + 8) >> 4
        End Function

        ''' <summary>Deckende Punkte aus <paramref name="result"/>, halb durchsichtige als eigene Farbe
        ''' plus (Ergebnis minus aufgefuellt), durchsichtige leer.</summary>
        Private Shared Function ComposeFilledStage(source As SKBitmap, filled As SKBitmap, result As SKBitmap) As SKBitmap
            Dim ownBytes As Byte() = Nothing, filledBytes As Byte() = Nothing, resultBytes As Byte() = Nothing
            Dim length, stride, filledStride, resultStride, ri, gi, bi, ai As Integer
            Try
                If Not TryRentRgbaLikeBuffer(source, ownBytes, length, stride, ri, gi, bi, ai) OrElse
                   Not TryRentRgbaLikeBuffer(filled, filledBytes, length, filledStride, ri, gi, bi, ai) OrElse
                   Not TryRentRgbaLikeBuffer(result, resultBytes, length, resultStride, ri, gi, bi, ai) Then Return CloneBitmap(source)
                Dim w = source.Width, h = source.Height
                Dim premul = source.AlphaType <> SKAlphaType.Unpremul
                Dim own = ownBytes, before = filledBytes, after = resultBytes
                ForEachRow(w, h,
                    Sub(y)
                        For x = 0 To w - 1
                            Dim s = y * stride + x * 4
                            Dim a = CInt(own(s + 3))
                            If a = 255 Then Continue For
                            Dim f = y * filledStride + x * 4
                            Dim r = y * resultStride + x * 4
                            For c = 0 To 2
                                Dim value = 0
                                If a > 0 Then
                                    ' Gerundet wird nur die Aenderung, an der vormultiplizierten Farbe: der
                                    ' Umweg ueber die Farbe ohne Deckkraft rundete in jeder Stufe ab, und
                                    ' mehrere Regler zusammen dunkelten den Rand ab. Plus 255 haelt die
                                    ' ganzzahlige Teilung im Positiven.
                                    Dim change = CInt(after(r + c)) - CInt(before(f + c))
                                    If premul Then change = (2 * (change + 255) * a + 255) \ 510 - a
                                    value = Math.Min(If(premul, a, 255), Math.Max(0, CInt(own(s + c)) + change))
                                End If
                                after(r + c) = CByte(value)
                            Next
                            after(r + 3) = CByte(a)
                        Next
                    End Sub)
                Dim composed = New SKBitmap(w, h, source.ColorType, source.AlphaType)
                CopyRowsToBitmap(after, resultStride, composed)
                Return composed
            Finally
                ReturnPooledBuffer(ownBytes)
                ReturnPooledBuffer(filledBytes)
                ReturnPooledBuffer(resultBytes)
            End Try
        End Function

        Private Shared Sub CopyRowsToBitmap(bytes As Byte(), stride As Integer, target As SKBitmap)
            Dim pixels = target.GetPixels()
            For y = 0 To target.Height - 1
                Runtime.InteropServices.Marshal.Copy(bytes, y * stride, IntPtr.Add(pixels, y * target.RowBytes), target.Width * 4)
            Next
        End Sub

        ' ── Tiefes Bild ──────────────────────────────────────────────────────────

        ''' <summary>ApplyOnFilled fuer das tiefe Bild. Ohne Transparenz darin rechnet die Stufe auf dem
        ''' Bild selbst.</summary>
        Private Shared Function ApplyOnFilledDeep(deep As SKBitmap, area As SKRectI, stage As Func(Of SKBitmap, SKBitmap, SKBitmap)) As SKBitmap
            Dim own = DeepPlanes.Load(deep)
            If own Is Nothing Then Return Nothing
            If own.A Is Nothing Then Return stage(deep, deep)
            Dim filled = FillTransparentEdgePlanes(own, area)
            Dim changed As DeepPlanes
            Using filledBitmap = filled.ToBitmap()
                If filledBitmap Is Nothing Then Return Nothing
                Dim result = stage(filledBitmap, deep)
                If result Is Nothing Then Return Nothing
                Try
                    changed = DeepPlanes.Load(result)
                Finally
                    If Not Object.ReferenceEquals(result, filledBitmap) Then result.Dispose()
                End Try
            End Using
            If changed Is Nothing Then Return Nothing
            Dim w = own.Width
            Parallel.For(0, own.Height,
                Sub(y)
                    For i = y * w To y * w + w - 1
                        Dim cover = own.A(i)
                        If cover >= 255.0F Then Continue For
                        changed.R(i) = If(cover <= 0, 0.0F, Clamp(own.R(i) + changed.R(i) - filled.R(i), 0.0F, 255.0F))
                        changed.G(i) = If(cover <= 0, 0.0F, Clamp(own.G(i) + changed.G(i) - filled.G(i), 0.0F, 255.0F))
                        changed.B(i) = If(cover <= 0, 0.0F, Clamp(own.B(i) + changed.B(i) - filled.B(i), 0.0F, 255.0F))
                    Next
                End Sub)
            changed.A = own.A
            changed.AlphaType = own.AlphaType
            Return changed.ToBitmap()
        End Function

        ''' <summary>FillTransparentEdges in Gleitkomma; das Ergebnis hat keine Deckung.</summary>
        Private Shared Function FillTransparentEdgePlanes(source As DeepPlanes, area As SKRectI) As DeepPlanes
            If area.Width = source.Width AndAlso area.Height = source.Height Then Return FillWholePlanes(source)
            Dim inner = FillWholePlanes(CutPlanes(source, area, area.Width, area.Height, withCover:=True))
            ' Zurueck in die ganze Groesse; ausserhalb gilt der naechste Punkt des Rands.
            Return CutPlanes(inner, New SKRectI(-area.Left, -area.Top, 0, 0), source.Width, source.Height, withCover:=False)
        End Function

        ''' <summary>Ein Bild der angegebenen Groesse, dessen erster Punkt in <paramref name="source"/> an
        ''' der Ecke von <paramref name="area"/> liegt; ausserhalb der Quelle zaehlt ihr Randpunkt.</summary>
        Private Shared Function CutPlanes(source As DeepPlanes, area As SKRectI, width As Integer, height As Integer,
                                          withCover As Boolean) As DeepPlanes
            Dim result = New DeepPlanes With {.Width = width, .Height = height, .AlphaType = source.AlphaType,
                                              .R = New Single(width * height - 1) {}, .G = New Single(width * height - 1) {},
                                              .B = New Single(width * height - 1) {},
                                              .A = If(withCover, New Single(width * height - 1) {}, Nothing)}
            Parallel.For(0, height,
                Sub(y)
                    Dim row = Math.Min(source.Height - 1, Math.Max(0, area.Top + y)) * source.Width
                    For x = 0 To width - 1
                        Dim from = row + Math.Min(source.Width - 1, Math.Max(0, area.Left + x)), target = y * width + x
                        result.R(target) = source.R(from) : result.G(target) = source.G(from) : result.B(target) = source.B(from)
                        If withCover Then result.A(target) = source.A(from)
                    Next
                End Sub)
            Return result
        End Function

        Private Shared Function FillWholePlanes(source As DeepPlanes) As DeepPlanes
            Dim levels As New List(Of DeepPlanes) From {source}
            While levels(levels.Count - 1).Width > 1 OrElse levels(levels.Count - 1).Height > 1
                levels.Add(HalvePlanesForEdgeFill(levels(levels.Count - 1)))
            End While
            For i = levels.Count - 2 To 0 Step -1
                Dim coarse = levels(i + 1), fine = levels(i)
                Dim w = fine.Width
                ' Die feinste Stufe ist die Quelle selbst und bleibt unberuehrt.
                Dim target = If(i > 0, fine, New DeepPlanes With {
                    .Width = w, .Height = fine.Height, .AlphaType = SKAlphaType.Premul,
                    .R = CType(fine.R.Clone(), Single()), .G = CType(fine.G.Clone(), Single()), .B = CType(fine.B.Clone(), Single())})
                Parallel.For(0, fine.Height,
                    Sub(y)
                        For x = 0 To w - 1
                            Dim at = y * w + x
                            Dim share = fine.A(at) / 255.0F
                            If share >= 1.0F Then Continue For
                            target.R(at) = share * fine.R(at) + (1.0F - share) * ReadPlaneAbove(coarse.R, coarse.Width, coarse.Height, x, y)
                            target.G(at) = share * fine.G(at) + (1.0F - share) * ReadPlaneAbove(coarse.G, coarse.Width, coarse.Height, x, y)
                            target.B(at) = share * fine.B(at) + (1.0F - share) * ReadPlaneAbove(coarse.B, coarse.Width, coarse.Height, x, y)
                        Next
                    End Sub)
                levels(i) = target
            Next
            Return levels(0)
        End Function

        Private Shared Function HalvePlanesForEdgeFill(source As DeepPlanes) As DeepPlanes
            Dim w = source.Width, h = source.Height
            Dim hw = (w + 1) \ 2, hh = (h + 1) \ 2
            Dim result = New DeepPlanes With {.Width = hw, .Height = hh, .AlphaType = source.AlphaType,
                                              .R = New Single(hw * hh - 1) {}, .G = New Single(hw * hh - 1) {},
                                              .B = New Single(hw * hh - 1) {}, .A = New Single(hw * hh - 1) {}}
            Parallel.For(0, hh,
                Sub(y)
                    For x = 0 To hw - 1
                        Dim sr = 0.0F, sg = 0.0F, sb = 0.0F, sum = 0.0F
                        For yy = 2 * y To Math.Min(h - 1, 2 * y + 1)
                            For xx = 2 * x To Math.Min(w - 1, 2 * x + 1)
                                Dim i = yy * w + xx
                                Dim weight = source.A(i)
                                sr += weight * source.R(i) : sg += weight * source.G(i) : sb += weight * source.B(i)
                                sum += weight
                            Next
                        Next
                        If sum <= 0 Then Continue For
                        Dim o = y * hw + x
                        result.R(o) = sr / sum : result.G(o) = sg / sum : result.B(o) = sb / sum
                        result.A(o) = Math.Min(255.0F, sum)
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>ReadFillAbove fuer eine Ebene in Gleitkomma.</summary>
        Private Shared Function ReadPlaneAbove(plane As Single(), width As Integer, height As Integer, x As Integer, y As Integer) As Single
            Dim px = x >> 1, py = y >> 1
            Dim nx = Math.Min(width - 1, Math.Max(0, px + If((x And 1) = 0, -1, 1)))
            Dim ny = Math.Min(height - 1, Math.Max(0, py + If((y And 1) = 0, -1, 1)))
            Return (9.0F * plane(py * width + px) + 3.0F * plane(py * width + nx) +
                    3.0F * plane(ny * width + px) + plane(ny * width + nx)) / 16.0F
        End Function

        ' ── Karte ────────────────────────────────────────────────────────────────

        ''' <summary>ApplyOnFilled auf der Karte; Nothing bleibt Nothing (die Stufe hat keinen Shader).</summary>
        Private Shared Function OnFilledGpu(gpu As Func(Of GRContext, SKImage, SKSurface), area As SKRectI) As Func(Of GRContext, SKImage, SKSurface)
            If gpu Is Nothing Then Return Nothing
            Return OnFilledGpuCovered(Function(gr, filled, original) gpu(gr, filled), area)
        End Function

        ''' <summary>Dasselbe fuer eine Stufe, die auch die Deckkraft des Originals liest.</summary>
        Private Shared Function OnFilledGpuCovered(gpu As CoveredGpuStage, area As SKRectI) As Func(Of GRContext, SKImage, SKSurface)
            Return Function(gr, image)
                       Using filledSurface = FillTransparentEdgesOnGpu(gr, image, area)
                           If filledSurface Is Nothing Then Return Nothing
                           Using filled = filledSurface.Snapshot()
                               Using staged = gpu(gr, filled, image)
                                   If staged Is Nothing Then Return Nothing
                                   Using result = staged.Snapshot()
                                       Dim effect = StageEffect("Rand zur Transparenz zusammensetzen", ComposeFilledShader)
                                       Return DrawStage(gr, image.Width, image.Height, effect, New SKRuntimeEffectUniforms(effect),
                                                        ("src", image), ("filled", filled), ("staged", result))
                                   End Using
                               End Using
                           End Using
                       End Using
                   End Function
        End Function

        ''' <summary>FillTransparentEdges auf der Karte. Farbe und Gewicht jeder Stufe liegen in zwei
        ''' Flaechen: eine vormultiplizierte Flaeche traegt keine Farbe ueber ihrer Deckkraft.</summary>
        Private Shared Function FillTransparentEdgesOnGpu(gr As GRContext, image As SKImage, area As SKRectI) As SKSurface
            Dim halve = StageEffect("Auffuellen, halbieren", FillHalveShader)
            Dim raise = StageEffect("Auffuellen, Stufe", FillReadShader & FillRaiseShader)
            Dim finish = StageEffect("Auffuellen, Bild", FillReadShader & FillFinishShader)
            Dim colors As New List(Of SKImage)()
            Dim weights As New List(Of SKImage)()
            Dim above As SKImage = Nothing
            Try
                Dim width = area.Width, height = area.Height
                Do
                    Dim first = colors.Count = 0
                    Dim colorInput = If(first, image, colors(colors.Count - 1))
                    Dim weightInput = If(first, image, weights(weights.Count - 1))
                    Dim halfWidth = (width + 1) \ 2, halfHeight = (height + 1) \ 2
                    For part = 0 To 1
                        Dim u = New SKRuntimeEffectUniforms(halve)
                        u("size") = New Single() {width, height}
                        u("start") = If(first, New Single() {area.Left, area.Top}, New Single() {0, 0})
                        u("first") = If(first, 1.0F, 0.0F)
                        u("part") = CSng(part)
                        Using s = DrawStage(gr, halfWidth, halfHeight, halve, u, ("color", colorInput), ("weight", weightInput))
                            If s Is Nothing Then Return Nothing
                            If part = 0 Then colors.Add(s.Snapshot()) Else weights.Add(s.Snapshot())
                        End Using
                    Next
                    width = halfWidth : height = halfHeight
                Loop While width > 1 OrElse height > 1

                above = colors(colors.Count - 1)
                colors.RemoveAt(colors.Count - 1)
                For i = colors.Count - 1 To 0 Step -1
                    Dim u = New SKRuntimeEffectUniforms(raise)
                    u("aboveSize") = New Single() {above.Width, above.Height}
                    Using s = DrawStage(gr, colors(i).Width, colors(i).Height, raise, u,
                                        ("above", above), ("color", colors(i)), ("weight", weights(i)))
                        If s Is Nothing Then Return Nothing
                        Dim raised = s.Snapshot()
                        above.Dispose()
                        above = raised
                    End Using
                Next
                Dim f = New SKRuntimeEffectUniforms(finish)
                f("aboveSize") = New Single() {above.Width, above.Height}
                f("area") = New Single() {area.Left, area.Top, area.Right, area.Bottom}
                Return DrawStage(gr, image.Width, image.Height, finish, f, ("above", above), ("src", image))
            Finally
                above?.Dispose()
                For Each part In colors.Concat(weights)
                    part.Dispose()
                Next
            End Try
        End Function

        ' HalveForEdgeFill. Der Zuschlag faengt die Gleitkomma-Ungenauigkeit der Teilung ab: der
        ' wahre Quotient liegt in Schritten von mindestens 1/2040.
        Private Const FillHalveShader As String = "
uniform shader color;
uniform shader weight;
uniform float2 size;
uniform float2 start;
uniform float first;
uniform float part;
half4 main(float2 p) {
    float2 origin = floor(p) * 2.0;
    float3 sums = float3(0.0); float sum = 0.0;
    for (int y = 0; y < 2; y++) {
        for (int x = 0; x < 2; x++) {
            float2 q = origin + float2(float(x) + 0.5, float(y) + 0.5);
            if (q.x < size.x && q.y < size.y) {
                float4 c = toBytes(color.eval(q + start));
                float w = first > 0.5 ? c.a : toBytes(weight.eval(q + start)).r;
                sums += c.rgb * (first > 0.5 ? 255.0 : w);
                sum += w;
            }
        }
    }
    if (part > 0.5) return half4(half(min(255.0, sum) / 255.0), 0.0, 0.0, 1.0);
    if (sum <= 0.0) return half4(0.0, 0.0, 0.0, 1.0);
    float3 mean = min(float3(255.0), floor((2.0 * sums + sum) / (2.0 * sum) + 0.0002));
    return half4(half3(mean / 255.0), 1.0);
}
"

        ' ReadFillAbove.
        Private Const FillReadShader As String = "
uniform shader above;
uniform float2 aboveSize;
float3 readAbove(float2 p) {
    float2 fine = floor(p);
    float2 parent = floor(fine / 2.0);
    float2 side = fine - parent * 2.0;
    float2 neighbour = clamp(parent + side * 2.0 - 1.0, float2(0.0), aboveSize - 1.0);
    float3 near = toBytes(above.eval(parent + 0.5)).rgb;
    float3 acrossX = toBytes(above.eval(float2(neighbour.x, parent.y) + 0.5)).rgb;
    float3 acrossY = toBytes(above.eval(float2(parent.x, neighbour.y) + 0.5)).rgb;
    float3 far = toBytes(above.eval(neighbour + 0.5)).rgb;
    return floor((9.0 * near + 3.0 * acrossX + 3.0 * acrossY + far + 8.0) / 16.0);
}
"

        Private Const FillRaiseShader As String = "
uniform shader color;
uniform shader weight;
half4 main(float2 p) {
    float3 c = toBytes(color.eval(p)).rgb;
    float w = toBytes(weight.eval(p)).r;
    float3 value = floor((2.0 * (w * c + (255.0 - w) * readAbove(p)) + 255.0) / 510.0 + 0.0002);
    return half4(half3(value / 255.0), 1.0);
}
"

        Private Const FillFinishShader As String = "
uniform shader src;
uniform float4 area;
half4 main(float2 p) {
    float2 q = clamp(floor(p), area.xy, area.zw - 1.0);
    float4 b = toBytes(src.eval(q + 0.5));
    if (b.a >= 255.0) return half4(half3(b.rgb / 255.0), 1.0);
    float3 rest = floor((2.0 * (255.0 - b.a) * readAbove(q - area.xy) + 255.0) / 510.0 + 0.0002);
    return half4(half3(min(float3(255.0), b.rgb + rest) / 255.0), 1.0);
}
"

        ' ComposeFilledStage.
        Private Const ComposeFilledShader As String = "
uniform shader src;
uniform shader filled;
uniform shader staged;
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 after = toBytes(staged.eval(p)).rgb;
    if (b.a >= 255.0) return half4(half3(after / 255.0), 1.0);
    if (b.a <= 0.0) return half4(0.0);
    float3 change = floor((2.0 * (after - toBytes(filled.eval(p)).rgb + 255.0) * b.a + 255.0) / 510.0 + 0.0002) - b.a;
    return half4(half3(clamp(b.rgb + change, float3(0.0), float3(b.a)) / 255.0), half(b.a / 255.0));
}
"

    End Class

End Namespace
