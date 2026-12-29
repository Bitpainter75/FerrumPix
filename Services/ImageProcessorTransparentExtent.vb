Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ' Der Massstab der Umgebungsstufen an einem Bild mit Transparenz (ImageAdjustments.TransparentEdgeModel,
    ' Fassung 1).
    '
    ' Dunst und Klarheit messen ihre Reichweite als Anteil der Bildkante. Bei einem freigestellten Objekt
    ' ist das Bild aber nur die Ebene, auf der es gerade gezeichnet wird: knapp in der Anzeige, so gross
    ' wie das Bild im Export. Dasselbe Objekt saehe auf beiden verschieden aus. In der Fassung 1 zaehlt
    ' deshalb nur die gedeckte Flaeche:
    '
    ' 1. DER AUSSCHNITT. Die Stufen rechnen im Rechteck um alles, was deckt; der Rest der Ebene kommt
    '    nicht vor, auch nicht seine Lage zu einem Raster.
    ' 2. DIE KANTEN. Das Rechteck selbst taugt nicht als Massstab: ein einzelner Tupfer weit neben dem
    '    Objekt vervielfacht es. Lange und kurze Kante kommen deshalb aus der Flaeche und aus der
    '    mittleren Laenge, in der eine Gerade die Deckung schneidet, nach Deckung gewogen und in der
    '    Richtung, in der sie am groessten ist. Bei einem Rechteck sind das seine Kanten, auch
    '    gedreht; kommt etwas Flaeche dazu, aendern sie sich nur um deren Anteil.
    '
    ' PROZESSOR UND KARTE zaehlen dieselben Stichproben ganzzahlig, die Kanten rechnet immer der Prozessor.

    ''' <summary>Die gedeckte Flaeche eines Bilds mit Transparenz: das Rechteck darum und die Kanten, nach
    ''' denen sich die Reichweite der Stufen richtet. Leer bei einem deckenden Bild.</summary>
    Friend Structure TransparentEdgeArea
        Public ReadOnly Bounds As SKRectI
        Public ReadOnly LongEdge As Double
        Public ReadOnly ShortEdge As Double

        Public Sub New(bounds As SKRectI, longEdge As Double, shortEdge As Double)
            Me.Bounds = bounds
            Me.LongEdge = longEdge
            Me.ShortEdge = shortEdge
        End Sub

        Public ReadOnly Property IsEmpty As Boolean
            Get
                Return Bounds.IsEmpty
            End Get
        End Property

        ''' <summary>Dieselbe Flaeche im Bezug ihres eigenen Ausschnitts.</summary>
        Public Function OnOwnCrop() As TransparentEdgeArea
            Return New TransparentEdgeArea(New SKRectI(0, 0, Bounds.Width, Bounds.Height), LongEdge, ShortEdge)
        End Function
    End Structure

    Partial Public Class ImageProcessor

        ' ── Kanten der gedeckten Flaeche ─────────────────────────────────────────

        ''' <summary>Stichproben entlang der laengeren Seite des Rechtecks, und wie viele davon je Richtung
        ''' in ein Feld gehen.</summary>
        Private Const ExtentSamples As Integer = 512
        Private Const ExtentCellSamples As Integer = 8
        ''' <summary>Richtungen, in denen die mittlere Laenge gemessen wird (alle drei Grad).</summary>
        Private Const ExtentDirections As Integer = 60

        Private Shared Function ExtentSampleStep(bounds As SKRectI) As Integer
            Return Math.Max(1, (Math.Max(bounds.Width, bounds.Height) + ExtentSamples - 1) \ ExtentSamples)
        End Function

        ''' <summary>Misst die Kanten der gedeckten Flaeche in <paramref name="bounds"/>.</summary>
        Private Shared Function MeasureTransparentEdgeArea(bitmap As SKBitmap, bounds As SKRectI) As TransparentEdgeArea
            If bounds.IsEmpty Then Return Nothing
            Dim sampleStep = ExtentSampleStep(bounds)
            Dim cellEdge = sampleStep * ExtentCellSamples
            Dim columns = (bounds.Width + cellEdge - 1) \ cellEdge, rows = (bounds.Height + cellEdge - 1) \ cellEdge
            Dim sums = New Double(columns * rows - 1) {}
            Dim pixels = bitmap.GetPixels(), stride = bitmap.RowBytes
            ForEachRow(columns, rows,
                Sub(row)
                    For column = 0 To columns - 1
                        Dim sum = 0
                        For j = 0 To ExtentCellSamples - 1
                            Dim y = bounds.Top + row * cellEdge + j * sampleStep + sampleStep \ 2
                            If y >= bounds.Bottom Then Exit For
                            For i = 0 To ExtentCellSamples - 1
                                Dim x = bounds.Left + column * cellEdge + i * sampleStep + sampleStep \ 2
                                If x >= bounds.Right Then Exit For
                                sum += Marshal.ReadByte(pixels, y * stride + x * 4 + 3)
                            Next
                        Next
                        sums(row * columns + column) = sum
                    Next
                End Sub)
            Return EdgesOfCoverage(bounds, sums, columns, rows, cellEdge)
        End Function

        ''' <summary>MeasureTransparentEdgeArea auf der Karte: dieselben Stichproben.</summary>
        Private Shared Function MeasureTransparentEdgeAreaOnGpu(gr As GRContext, image As SKImage, bounds As SKRectI) As TransparentEdgeArea
            If bounds.IsEmpty Then Return Nothing
            Dim sampleStep = ExtentSampleStep(bounds)
            Dim cellEdge = sampleStep * ExtentCellSamples
            Dim columns = (bounds.Width + cellEdge - 1) \ cellEdge, rows = (bounds.Height + cellEdge - 1) \ cellEdge
            Dim effect = StageEffect("Deckung in Feldern", CoverageCellShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("bounds") = New Single() {bounds.Left, bounds.Top, bounds.Right, bounds.Bottom}
            u("pitch") = CSng(sampleStep)
            Using cells = DrawStage(gr, columns, rows, effect, u, ("src", image)),
                  small = New SKBitmap(New SKImageInfo(columns, rows, SKColorType.Rgba8888, SKAlphaType.Premul))
                If cells Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                If Not cells.ReadPixels(small.Info, small.GetPixels(), small.RowBytes, 0, 0) Then
                    Throw New InvalidOperationException("Zuruecklesen von der Grafikkarte gescheitert.")
                End If
                Dim bytes = small.Bytes
                Dim sums = New Double(columns * rows - 1) {}
                For i = 0 To sums.Length - 1
                    sums(i) = 256.0 * bytes(i * 4) + bytes(i * 4 + 1)
                Next
                Return EdgesOfCoverage(bounds, sums, columns, rows, cellEdge)
            End Using
        End Function

        ' Die Summe der Deckkraft je Feld, hoeheres und niedrigeres Byte.
        Private Const CoverageCellShader As String = "
uniform shader src;
uniform float4 bounds;
uniform float pitch;
half4 main(float2 p) {
    float2 origin = bounds.xy + floor(p) * pitch * 8.0 + floor(pitch / 2.0);
    float sum = 0.0;
    for (int y = 0; y < 8; y++) {
        for (int x = 0; x < 8; x++) {
            float2 q = origin + float2(float(x), float(y)) * pitch;
            if (q.x < bounds.z && q.y < bounds.w) sum += toBytes(src.eval(q + 0.5)).a;
        }
    }
    float high = floor(sum / 256.0);
    return half4(half(high / 255.0), half((sum - high * 256.0) / 255.0), 0.0, 1.0);
}
"

        ''' <summary>Lange und kurze Kante aus der Deckung je Feld (beliebiger Massstab, das Mittel zaehlt
        ''' als voll). Ganz ohne Treffer der Stichproben die Kanten des Rechtecks.</summary>
        Private Shared Function EdgesOfCoverage(bounds As SKRectI, cells As Double(), columns As Integer, rows As Integer,
                                                cellEdge As Integer) As TransparentEdgeArea
            Dim longest = CDbl(Math.Max(bounds.Width, bounds.Height)), shortest = CDbl(Math.Min(bounds.Width, bounds.Height))
            Dim sum = 0.0, squares = 0.0
            For Each cell In cells
                sum += cell
                squares += cell * cell
            Next
            If sum <= 0 Then Return New TransparentEdgeArea(bounds, longest, shortest)
            Dim full = squares / sum
            Dim length = 0.0
            Dim offset = columns + rows + 2
            Dim bins = New Double(2 * offset + 1) {}
            For direction = 0 To ExtentDirections - 1
                Dim angle = Math.PI * direction / ExtentDirections
                Dim nx = Math.Cos(angle), ny = Math.Sin(angle)
                ' Glatt, damit waagerecht und senkrecht jedes Feld genau in ein Fach faellt.
                If Math.Abs(nx) < 0.000001 Then nx = 0
                If Math.Abs(ny) < 0.000001 Then ny = 0
                Array.Clear(bins, 0, bins.Length)
                For row = 0 To rows - 1
                    For column = 0 To columns - 1
                        Dim cell = cells(row * columns + column)
                        If cell <= 0 Then Continue For
                        Dim at = column * nx + row * ny + offset
                        Dim bin = CInt(Math.Floor(at))
                        Dim share = at - bin
                        bins(bin) += cell * (1.0 - share)
                        bins(bin + 1) += cell * share
                    Next
                Next
                Dim weighted = 0.0
                For Each value In bins
                    weighted += value * value
                Next
                length = Math.Max(length, weighted / sum / full * cellEdge)
            Next
            length = Math.Min(length, Math.Sqrt(longest * longest + shortest * shortest))
            Dim width = sum / full * cellEdge * cellEdge / length
            Return New TransparentEdgeArea(bounds, Math.Max(1.0, Math.Max(length, width)), Math.Max(1.0, Math.Min(length, width)))
        End Function

        ' ── Eine Stufe auf dem Ausschnitt ────────────────────────────────────────

        ''' <summary>Rechnet eine Stufe auf dem Ausschnitt <paramref name="area"/> und legt das Ergebnis an
        ''' seine Stelle in einem sonst leeren Bild; 8 Bit und tiefes Bild. Liefert die Stufe nichts
        ''' oder ihre Eingabe, gilt das auch hier.</summary>
        Private Shared Function ApplyOnCrop(source As SKBitmap, area As SKRectI, stage As Func(Of SKBitmap, SKBitmap)) As SKBitmap
            If CoversWholeImage(area, source.Width, source.Height) Then Return stage(source)
            Using crop = New SKBitmap(New SKImageInfo(area.Width, area.Height, source.ColorType, source.AlphaType))
                CopyBitmapRows(source, area.Left, area.Top, crop, 0, 0, area.Width, area.Height)
                Dim result = stage(crop)
                If result Is Nothing Then Return Nothing
                If Object.ReferenceEquals(result, crop) Then Return source
                Try
                    Dim whole = New SKBitmap(New SKImageInfo(source.Width, source.Height, result.ColorType, result.AlphaType))
                    whole.Erase(SKColors.Transparent)
                    CopyBitmapRows(result, 0, 0, whole, area.Left, area.Top, area.Width, area.Height)
                    Return whole
                Finally
                    result.Dispose()
                End Try
            End Using
        End Function

        Private Shared Function CoversWholeImage(area As SKRectI, width As Integer, height As Integer) As Boolean
            Return area.Left = 0 AndAlso area.Top = 0 AndAlso area.Width = width AndAlso area.Height = height
        End Function

        Private Shared Sub CopyBitmapRows(source As SKBitmap, sourceX As Integer, sourceY As Integer,
                                          target As SKBitmap, targetX As Integer, targetY As Integer, width As Integer, height As Integer)
            Dim bytesPerPixel = source.BytesPerPixel
            Dim from = source.GetPixels(), into = target.GetPixels()
            Dim row = New Byte(width * bytesPerPixel - 1) {}
            For y = 0 To height - 1
                Marshal.Copy(IntPtr.Add(from, (sourceY + y) * source.RowBytes + sourceX * bytesPerPixel), row, 0, row.Length)
                Marshal.Copy(row, 0, IntPtr.Add(into, (targetY + y) * target.RowBytes + targetX * bytesPerPixel), row.Length)
            Next
        End Sub

        ''' <summary>ApplyOnCrop auf der Karte; Nothing bleibt Nothing (die Stufe hat keinen Shader).</summary>
        Private Shared Function OnCropGpu(gpu As Func(Of GRContext, SKImage, SKSurface), area As SKRectI) As Func(Of GRContext, SKImage, SKSurface)
            If gpu Is Nothing Then Return Nothing
            Return Function(gr, image)
                       If CoversWholeImage(area, image.Width, image.Height) Then Return gpu(gr, image)
                       Using cropped = CropOnGpu(gr, image, area)
                           If cropped Is Nothing Then Return Nothing
                           Using staged = gpu(gr, cropped), result = staged?.Snapshot()
                               If result Is Nothing Then Return Nothing
                               Return PlaceOnGpu(gr, result, area.Left, area.Top, image.Width, image.Height)
                           End Using
                       End Using
                   End Function
        End Function

        Private Shared Function CropOnGpu(gr As GRContext, image As SKImage, area As SKRectI) As SKImage
            Using surface = PlaceOnGpu(gr, image, -area.Left, -area.Top, area.Width, area.Height)
                Return surface?.Snapshot()
            End Using
        End Function

        ''' <summary>Legt ein Bild Punkt fuer Punkt an die Stelle (x, y) einer sonst leeren Flaeche.</summary>
        Private Shared Function PlaceOnGpu(gr As GRContext, image As SKImage, x As Integer, y As Integer,
                                           width As Integer, height As Integer) As SKSurface
            Dim surface = NewStageSurface(gr, width, height)
            If surface Is Nothing Then Return Nothing
            surface.Canvas.Clear(SKColors.Transparent)
            Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                surface.Canvas.DrawImage(image, x, y, paint)
            End Using
            Return surface
        End Function

    End Class

End Namespace
