Imports System
Imports System.Collections.Generic
Imports SkiaSharp

Namespace Services

    ' ── Geometrie auf der Grafikkarte ────────────────────────────────────────────
    '
    ' Plan GRAFIKKARTE_UND_PROZESSOR.md, Schritt 3 (fehlende Shader). Die Geometrie (Beschnitt,
    ' Vierteldrehung und Spiegeln, Geradestellen, Perspektive) zeichnet auf dem Prozessor mit Skia:
    ' eine Matrix und kubische Abtastung (SamplingHigh), mit Kantenglaettung der Bildkante. Auf der
    ' Karte rechnet dieselbe Matrix ein eigener Shader mit derselben kubischen Abtastung
    ' (DrawGeometryCubic; ueber Skias DrawImage lagen auf der Karte 2,3 Prozent der Werte eine Stufe
    ' darunter). Gemessen weicht danach ein Punkt im Inneren in rund 0,1 Prozent der Werte um eine
    ' Stufe ab, in beide Richtungen (Rundung der Stelle im Bild in einfacher Genauigkeit). An der
    ' Bildkante rechnet die Karte die Kantenglaettung anders (gemessen bis 30
    ' Stufen); deshalb geht ein Schritt nur auf die Karte, wenn die Bildkante nicht ins Ziel faellt
    ' (GeometryCoversTarget): Geradestellen mit automatischem Zuschnitt, eine Perspektive, deren
    ' Groesse die Ecken zudeckt. Groesse, Leinwand und Rasterverzerrung bleiben beim Prozessor.
    '
    ' Zwei Abnehmer:
    ' - DAS BILD: die Geometrie laeuft in der Sitzung des Farbrauschens vor dessen Shadern
    '   (TryColorNoiseReductionOnGpu), also ohne eigenes Hoch und Zurueck. Nur wenn das Farbrauschen
    '   danach auf der Karte rechnet; sonst bliebe ein Zuruecklesen mehr, und die Geometrie rechnet
    '   wie bisher der Prozessor.
    ' - DIE MASKEN DER KORREKTUREBENEN: der Prozessor baut die Maske im Raum der Eingabe (der
    '   billige Teil), die Karte bildet sie durch die Geometrie ab (auf dem Prozessor der teure
    '   Teil: Aufblasen auf vier Kanaele, Zeichnen, Herauslesen; gemessen rund 100 ms je Maske an
    '   der Vorschau 3840). Die fertige Maske bleibt als Textur liegen (_gpuLayerMasks) und geht
    '   direkt in die Ebene auf der Karte (TryLayerWithGpuMask).
    '
    ' Der Prozessorweg bleibt unberuehrt; seine Stufen und Zwischenspeicher rechnen wie bisher.
    Partial Public Class ImageProcessor

        ''' <summary>So weit darf die Zielflaeche ueber das abgebildete Bild hinausragen, in Punkten,
        ''' und gilt noch als ganz gedeckt. Der automatische Zuschnitt beruehrt die Bildkante genau;
        ''' die Rundung der Massen bleibt darunter.</summary>
        Private Const GeometryCoverTolerance As Double = 0.01

        ''' <summary>Pruefschalter: die Geometrie bleibt auf dem Prozessor (fuer den Vergleich im
        ''' Pruefstand und die Messung vorher und nachher).</summary>
        Friend Shared GeometryOnGpuDisabledForCheck As Boolean = False

        ''' <summary>Wie oft die Geometrie des Bilds auf der Karte (oder im Pruefmodus) rechnete; fuer
        ''' den Pruefstand.</summary>
        Friend Shared GpuGeometryRuns As Integer

        ''' <summary>Geht die ganze Geometrie dieses Rezepts auf einem Bild dieser Groesse auf der
        ''' Karte? <paramref name="outWidth"/> und <paramref name="outHeight"/> sind die Masse danach.
        ''' False auch, wenn kein Schritt etwas tut (dann gibt es nichts zu rechnen).</summary>
        Private Shared Function GeometryFitsGpu(adj As ImageAdjustments, width As Integer, height As Integer,
                                                ByRef outWidth As Integer, ByRef outHeight As Integer) As Boolean
            outWidth = width
            outHeight = height
            If GeometryOnGpuDisabledForCheck OrElse adj Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return False
            Dim steps = GeometrySteps(adj, width, height)
            If steps.Count = 0 Then Return False
            Dim w = width, h = height
            Dim any = False
            For Each stepItem In steps
                Dim stepAdj = stepItem?.Adjustments
                If stepAdj Is Nothing Then Continue For
                Select Case If(stepItem.Kind, "").ToLowerInvariant()
                    Case "crop"
                        Dim bounds = CropBounds(w, h, stepAdj)
                        If bounds.HasValue Then
                            w = bounds.Value.Width
                            h = bounds.Value.Height
                            any = True
                        End If
                    Case "transform"
                        If stepAdj.RotationDegrees <> 0 OrElse stepAdj.FlipHorizontal OrElse stepAdj.FlipVertical Then
                            Dim normalized = ((stepAdj.RotationDegrees Mod 360) + 360) Mod 360
                            If normalized Mod 90 <> 0 Then Return False
                            If normalized = 90 OrElse normalized = 270 Then
                                Dim swap = w
                                w = h
                                h = swap
                            End If
                            any = True
                        End If
                        If Math.Abs(stepAdj.StraightenDegrees) >= 0.01F Then
                            Dim stage = StraightenStageSize(w, h, stepAdj.StraightenDegrees,
                                                            stepAdj.StraightenExpandCanvas, stepAdj.StraightenAutoCrop)
                            Dim tw = Math.Max(1, CInt(stage.Width))
                            Dim th = Math.Max(1, CInt(stage.Height))
                            If Not GeometryCoversTarget(StraightenMatrix(w, h, tw, th, stage.Scale, stepAdj.StraightenDegrees),
                                                        w, h, tw, th) Then Return False
                            w = tw
                            h = th
                            any = True
                        End If
                    Case "perspective"
                        Dim m = PerspectiveStepMatrix(w, h, stepAdj)
                        If Not m.IsIdentity Then
                            If Not GeometryCoversTarget(m, w, h, w, h) Then Return False
                            any = True
                        End If
                    Case "warp", "resize", "canvas"
                        Return False
                End Select
            Next
            outWidth = w
            outHeight = h
            Return any
        End Function

        ''' <summary>Rechnet die Geometrie dieses Durchlaufs in der Sitzung des Farbrauschens auf der
        ''' Karte? Nur wenn das Farbrauschen dort rechnen wird (Einstellung, Selbstpruefung, Format,
        ''' Groesse, kein Hub der Tiefen), ohne tiefes Bild und Auswahl-Skopus (dessen Vergleichsstand
        ''' braucht das Bild nach der Geometrie auf dem Prozessor), und wenn jeder Schritt auf die
        ''' Karte geht. Scheitert die Karte spaeter doch, rechnet der Prozessor die Geometrie nach.</summary>
        Private Shared Function GeometryJoinsColorNoiseOnGpu(processed As SKBitmap, adj As ImageAdjustments) As Boolean
            If Not ColorNoiseRunsOnGpu(processed, adj) Then Return False
            Dim outW As Integer, outH As Integer
            Return GeometryFitsGpu(adj, processed.Width, processed.Height, outW, outH) AndAlso outW >= 4 AndAlso outH >= 4
        End Function

        ''' <summary>Rechnet das Farbrauschen dieses Durchlaufs auf der Karte? Siehe
        ''' GeometryJoinsColorNoiseOnGpu.</summary>
        Private Shared Function ColorNoiseRunsOnGpu(processed As SKBitmap, adj As ImageAdjustments) As Boolean
            If processed Is Nothing OrElse adj Is Nothing OrElse adj.GlobalAdjustmentsHidden Then Return False
            If adj.ColorNoiseReduction <= 0 Then Return False
            If ColorNoiseShadowLiftExponent > 0 AndAlso adj.ShadowsLevel > 0 Then Return False
            If DeepOf(processed) IsNot Nothing OrElse SelectionScopeIsEnabled(adj) Then Return False
            If processed.Width < 4 OrElse processed.Height < 4 Then Return False
            If processed.ColorType <> SKColorType.Bgra8888 AndAlso processed.ColorType <> SKColorType.Rgba8888 Then Return False
            If processed.AlphaType = SKAlphaType.Unpremul Then Return False
            If Not DetailStageShadersOnRaster Then
                If Not GpuImageService.Enabled OrElse _gpuForcedOffOnThisThread OrElse Not WorthGpu(processed) Then Return False
                If LastGpuCheck.State <> GpuCheckState.Works OrElse Not GpuImageService.IsAvailable Then Return False
            End If
            Return True
        End Function

        ''' <summary>Die Matrix, mit der ApplyStraighten die Vorlage zeichnet: dieselben Schritte in
        ''' derselben Reihenfolge und mit denselben Zahlen.</summary>
        Private Shared Function StraightenMatrix(sourceWidth As Integer, sourceHeight As Integer,
                                                 targetWidth As Integer, targetHeight As Integer,
                                                 scale As Double, degrees As Single) As SKMatrix
            Dim m = SKMatrix.CreateTranslation(targetWidth / 2.0F, targetHeight / 2.0F)
            m = m.PreConcat(SKMatrix.CreateScale(CSng(scale), CSng(scale)))
            m = m.PreConcat(SKMatrix.CreateRotationDegrees(degrees))
            Return m.PreConcat(SKMatrix.CreateTranslation(-sourceWidth / 2.0F, -sourceHeight / 2.0F))
        End Function

        ''' <summary>Die Matrix der Perspektive wie in ApplyPerspective.</summary>
        Private Shared Function PerspectiveStepMatrix(width As Integer, height As Integer, stepAdj As ImageAdjustments) As SKMatrix
            Return ImageGeometryMapper.WarpMatrix(width, height,
                                                  stepAdj.PerspectiveHorizontal, stepAdj.PerspectiveVertical,
                                                  stepAdj.PerspectiveAspect, stepAdj.PerspectiveScale,
                                                  ImageGeometryMapper.CornerOffset(stepAdj))
        End Function

        ''' <summary>Deckt das mit <paramref name="m"/> abgebildete Bild die ganze Zielflaeche? Dann
        ''' faellt keine Bildkante ins Ziel, und jeder Punkt ist voll gedeckt. False auch, wenn eine
        ''' Ecke hinter dem Horizont einer Perspektive liegt.</summary>
        Private Shared Function GeometryCoversTarget(m As SKMatrix, sourceWidth As Integer, sourceHeight As Integer,
                                                     targetWidth As Integer, targetHeight As Integer) As Boolean
            Dim corners = {New SKPoint(0, 0), New SKPoint(sourceWidth, 0),
                           New SKPoint(sourceWidth, sourceHeight), New SKPoint(0, sourceHeight)}
            Dim quad(3) As SKPoint
            For i = 0 To 3
                Dim p = corners(i)
                Dim wq = m.Persp0 * p.X + m.Persp1 * p.Y + m.Persp2
                If Not (wq > 0.000001F) Then Return False
                quad(i) = m.MapPoint(p)
                If Single.IsNaN(quad(i).X) OrElse Single.IsNaN(quad(i).Y) OrElse
                   Single.IsInfinity(quad(i).X) OrElse Single.IsInfinity(quad(i).Y) Then Return False
            Next
            ' Umlaufsinn des Vierecks: die Flaeche mit Vorzeichen.
            Dim area = 0.0
            For i = 0 To 3
                Dim a = quad(i), b = quad((i + 1) Mod 4)
                area += CDbl(a.X) * b.Y - CDbl(b.X) * a.Y
            Next
            If Math.Abs(area) < 1.0 Then Return False
            Dim sign = Math.Sign(area)
            Dim targets = {New SKPoint(0, 0), New SKPoint(targetWidth, 0),
                           New SKPoint(targetWidth, targetHeight), New SKPoint(0, targetHeight)}
            For i = 0 To 3
                Dim a = quad(i), b = quad((i + 1) Mod 4)
                Dim ex = CDbl(b.X) - a.X, ey = CDbl(b.Y) - a.Y
                Dim length = Math.Sqrt(ex * ex + ey * ey)
                If length <= 0 Then Return False
                For Each t In targets
                    ' Abstand mit Vorzeichen zur Kante, innen positiv.
                    Dim d = sign * (ex * (CDbl(t.Y) - a.Y) - ey * (CDbl(t.X) - a.X)) / length
                    If d < -GeometryCoverTolerance Then Return False
                Next
            Next
            Return True
        End Function

        ''' <summary>Die Geometrie als Stufe auf der Karte (oder im Pruefmodus ueber Skia auf dem
        ''' Prozessor). Nur rufen, wenn GeometryFitsGpu fuer dieses Bild True gab. Mit
        ''' <paramref name="withBackground"/> danach der Hintergrund des Dokuments wie
        ''' ApplyDocumentBackground (nur fuer das Bild, nicht fuer Masken).</summary>
        Private Shared Function GeometryOnGpu(adj As ImageAdjustments, withBackground As Boolean) As Func(Of GRContext, SKImage, SKSurface)
            Return Function(gr, image) RunGeometryOnGpu(gr, image, adj, withBackground, alphaOnly:=False)
        End Function

        ''' <summary>Rechnet die Schritte nacheinander, jeder auf eine eigene Flaeche. Das Eingangsbild
        ''' gehoert dem Aufrufer; zurueck kommt immer eine neue Flaeche.</summary>
        Private Shared Function RunGeometryOnGpu(gr As GRContext, image As SKImage, adj As ImageAdjustments,
                                                 withBackground As Boolean, alphaOnly As Boolean) As SKSurface
            If Not alphaOnly Then Threading.Interlocked.Increment(GpuGeometryRuns)
            Dim steps = GeometrySteps(adj, image.Width, image.Height)
            Dim current As SKSurface = Nothing
            Try
                For Each stepItem In steps
                    Dim stepAdj = stepItem?.Adjustments
                    If stepAdj Is Nothing Then Continue For
                    Dim kind = If(stepItem.Kind, "").ToLowerInvariant()
                    Select Case kind
                        Case "crop"
                            current = NextGeometrySurface(gr, image, current, alphaOnly, Function(g, input) CropOnGpu(g, input, stepAdj, alphaOnly))
                        Case "transform"
                            current = NextGeometrySurface(gr, image, current, alphaOnly, Function(g, input) QuarterTurnOnGpu(g, input, stepAdj, alphaOnly))
                            current = NextGeometrySurface(gr, image, current, alphaOnly, Function(g, input) StraightenOnGpu(g, input, stepAdj, alphaOnly))
                        Case "perspective"
                            current = NextGeometrySurface(gr, image, current, alphaOnly, Function(g, input) PerspectiveOnGpu(g, input, stepAdj, alphaOnly))
                        Case "warp", "resize", "canvas"
                            Throw New InvalidOperationException("Geometrieschritt ohne Shader: " & kind)
                    End Select
                Next
                If withBackground Then
                    Dim color = DocumentBackgroundColor(adj)
                    If color.Alpha <> 0 Then
                        current = NextGeometrySurface(gr, image, current, alphaOnly,
                            Function(g, input)
                                Dim surface = NewGeometrySurface(g, input.Width, input.Height, alphaOnly)
                                surface.Canvas.Clear(color)
                                surface.Canvas.DrawImage(input, 0, 0)
                                Return surface
                            End Function)
                    End If
                End If
                If current Is Nothing Then current = CopyStageOnGpu(gr, image)
                Dim result = current
                current = Nothing
                Return result
            Finally
                current?.Dispose()
            End Try
        End Function

        ''' <summary>Ein Schritt: rechnet auf der bisherigen Flaeche (oder dem Eingangsbild) und gibt
        ''' die neue zurueck; tut der Schritt nichts (Nothing), bleibt die bisherige.</summary>
        Private Shared Function NextGeometrySurface(gr As GRContext, image As SKImage, current As SKSurface, alphaOnly As Boolean,
                                                    stepOnGpu As Func(Of GRContext, SKImage, SKSurface)) As SKSurface
            Dim produced As SKSurface
            If current Is Nothing Then
                produced = stepOnGpu(gr, image)
            Else
                Using snapshot = current.Snapshot()
                    produced = stepOnGpu(gr, snapshot)
                End Using
            End If
            If produced Is Nothing Then Return current
            current?.Dispose()
            Return produced
        End Function

        ''' <summary>Eine geleerte Zielflaeche: 8 Bit vormultipliziert wie das Zwischenbild, fuer eine
        ''' Maske nur Deckung (Alpha8, wo die Karte das kann).</summary>
        Private Shared Function NewGeometrySurface(gr As GRContext, width As Integer, height As Integer, alphaOnly As Boolean) As SKSurface
            Dim surface As SKSurface = Nothing
            If alphaOnly Then
                Dim info = New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul)
                surface = If(gr Is Nothing, SKSurface.Create(info), SKSurface.Create(gr, False, info))
            End If
            If surface Is Nothing Then surface = NewStageSurface(gr, width, height)
            If surface Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
            surface.Canvas.Clear(SKColors.Transparent)
            Return surface
        End Function

        ''' <summary>ApplyCrop: ein Umkopieren ohne Abtastung.</summary>
        Private Shared Function CropOnGpu(gr As GRContext, image As SKImage, stepAdj As ImageAdjustments, alphaOnly As Boolean) As SKSurface
            Dim bounds = CropBounds(image.Width, image.Height, stepAdj)
            If Not bounds.HasValue Then Return Nothing
            Dim b = bounds.Value
            Dim surface = NewGeometrySurface(gr, b.Width, b.Height, alphaOnly)
            Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                surface.Canvas.DrawImage(image, New SKRect(b.Left, b.Top, b.Right, b.Bottom), New SKRect(0, 0, b.Width, b.Height), paint)
            End Using
            Return surface
        End Function

        ''' <summary>ApplyGeometryTransforms mit Vierteldrehung und Spiegeln: Umkopieren an ganzen
        ''' Punkten, ohne Abtastung.</summary>
        Private Shared Function QuarterTurnOnGpu(gr As GRContext, image As SKImage, stepAdj As ImageAdjustments, alphaOnly As Boolean) As SKSurface
            If stepAdj.RotationDegrees = 0 AndAlso Not stepAdj.FlipHorizontal AndAlso Not stepAdj.FlipVertical Then Return Nothing
            Dim normalized = ((stepAdj.RotationDegrees Mod 360) + 360) Mod 360
            If normalized Mod 90 <> 0 Then Throw New InvalidOperationException("Drehung ohne Shader")
            Dim sw = image.Width, sh = image.Height
            Dim rw = If(normalized = 90 OrElse normalized = 270, sh, sw)
            Dim rh = If(normalized = 90 OrElse normalized = 270, sw, sh)
            Dim surface = NewGeometrySurface(gr, rw, rh, alphaOnly)
            Dim canvas = surface.Canvas
            Select Case normalized
                Case 90
                    canvas.Translate(rw, 0)
                    canvas.RotateDegrees(90)
                Case 180
                    canvas.Translate(rw, rh)
                    canvas.RotateDegrees(180)
                Case 270
                    canvas.Translate(0, rh)
                    canvas.RotateDegrees(270)
            End Select
            ' Die Spiegelung nach der Drehung, um die Mitte des gedrehten Bilds (wie die zweite
            ' Zeichnung auf dem Prozessor).
            Dim flip = SKMatrix.Identity
            If stepAdj.FlipHorizontal Then flip = flip.PostConcat(SKMatrix.CreateScale(-1, 1, rw / 2.0F, rh / 2.0F))
            If stepAdj.FlipVertical Then flip = flip.PostConcat(SKMatrix.CreateScale(1, -1, rw / 2.0F, rh / 2.0F))
            canvas.SetMatrix(flip.PreConcat(canvas.TotalMatrix))
            Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                canvas.DrawImage(image, 0, 0, paint)
            End Using
            canvas.ResetMatrix()
            Return surface
        End Function

        ''' <summary>ApplyStraighten mit denselben Zeichenschritten.</summary>
        Private Shared Function StraightenOnGpu(gr As GRContext, image As SKImage, stepAdj As ImageAdjustments, alphaOnly As Boolean) As SKSurface
            Dim degrees = stepAdj.StraightenDegrees
            If Math.Abs(degrees) < 0.01F Then Return Nothing
            Dim stage = StraightenStageSize(image.Width, image.Height, degrees, stepAdj.StraightenExpandCanvas, stepAdj.StraightenAutoCrop)
            Dim targetWidth = Math.Max(1, CInt(stage.Width))
            Dim targetHeight = Math.Max(1, CInt(stage.Height))
            ' Die Gesamtmatrix so, wie der Prozessor sie auf der Zeichenflaeche bildet
            ' (Verschieben, Skalieren, Drehen, dann das Bild an seiner Mitte).
            Dim total As SKMatrix
            Using scratchBitmap = New SKBitmap(1, 1), scratch = New SKCanvas(scratchBitmap)
                scratch.Translate(targetWidth / 2.0F, targetHeight / 2.0F)
                scratch.Scale(CSng(stage.Scale))
                scratch.RotateDegrees(degrees)
                total = scratch.TotalMatrix.PreConcat(SKMatrix.CreateTranslation(-image.Width / 2.0F, -image.Height / 2.0F))
            End Using
            Return DrawGeometryCubic(gr, image, total, targetWidth, targetHeight, alphaOnly)
        End Function

        ''' <summary>ApplyPerspective mit derselben Matrix.</summary>
        Private Shared Function PerspectiveOnGpu(gr As GRContext, image As SKImage, stepAdj As ImageAdjustments, alphaOnly As Boolean) As SKSurface
            Dim m = PerspectiveStepMatrix(image.Width, image.Height, stepAdj)
            If m.IsIdentity Then Return Nothing
            Return DrawGeometryCubic(gr, image, m, image.Width, image.Height, alphaOnly)
        End Function

        ''' <summary>Die kubische Abtastung (SamplingHigh, Mitchell) eines abgebildeten Bilds als
        ''' eigener Shader statt ueber DrawImage. Skia zeichnete auf der Karte mit derselben Matrix,
        ''' las die Bildpunkte dort aber knapp zu klein: gemessen an Foto, linear wie kubisch, lagen
        ''' 2,3 Prozent der Werte eine Stufe UNTER dem Prozessor, nie darueber, an einer einfarbigen
        ''' Flaeche keiner. Vermutet, nicht belegt: die Karte liefert die 8-Bit-Texel beim Abtasten
        ''' knapp zu klein; zum ganzen Byte gerundet faellt das weg, eine gewichtete Summe aber
        ''' kippt an der Rundungsgrenze nach unten. Farbrauschen,
        ''' Tiefen und Schaerfe danach machten daraus an der ganzen Kette bis 7 Stufen. Hier liest
        ''' der Shader jeden der 16 Bildpunkte als ganzes Byte (toBytes) und rechnet die Gewichte,
        ''' die Summe, das Klemmen auf die Deckung und das Runden wie die kubische Abtastung von Skia
        ''' auf dem Prozessor. Kantenglaettung braucht es nicht: auf die Karte geht nur, was die
        ''' Zielflaeche ganz deckt (GeometryCoversTarget).</summary>
        Private Shared Function DrawGeometryCubic(gr As GRContext, image As SKImage, m As SKMatrix,
                                                  targetWidth As Integer, targetHeight As Integer, alphaOnly As Boolean) As SKSurface
            Dim inverse As SKMatrix
            If Not m.TryInvert(inverse) Then Throw New InvalidOperationException("Matrix der Geometrie nicht umkehrbar.")
            Dim effect = StageEffect("Geometrie kubisch", GeometryCubicShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("row0") = New Single() {inverse.ScaleX, inverse.SkewX, inverse.TransX}
            u("row1") = New Single() {inverse.SkewY, inverse.ScaleY, inverse.TransY}
            u("row2") = New Single() {inverse.Persp0, inverse.Persp1, inverse.Persp2}
            u("perspective") = If(m.Persp0 <> 0 OrElse m.Persp1 <> 0 OrElse m.Persp2 <> 1, 1.0F, 0.0F)
            u("size") = New Single() {image.Width, image.Height}
            ' Die Gewichte wie SkImageShader::CubicResamplerMatrix(B, C) in einfacher Genauigkeit,
            ' je Zeile ein Bildpunkt (-1, 0, +1, +2), je Spalte die Potenz von t.
            Dim b = SamplingHigh.Cubic.B, c = SamplingHigh.Cubic.C
            u("w0") = New Single() {(1 / 6.0F) * b, -(3 / 6.0F) * b - c, (3 / 6.0F) * b + 2 * c, -(1 / 6.0F) * b - c}
            u("w1") = New Single() {1 - (2 / 6.0F) * b, 0, -3 + (12 / 6.0F) * b + c, 2 - (9 / 6.0F) * b - c}
            u("w2") = New Single() {(1 / 6.0F) * b, (3 / 6.0F) * b + c, 3 - (15 / 6.0F) * b - 2 * c, -2 + (9 / 6.0F) * b + c}
            u("w3") = New Single() {0, 0, -c, (1 / 6.0F) * b + c}
            Dim surface = NewGeometrySurface(gr, targetWidth, targetHeight, alphaOnly)
            Return DrawInto(surface, targetWidth, targetHeight, effect, u, ("src", image))
        End Function

        ' Kubische Abtastung wie Skia auf dem Prozessor: Stelle im Bild aus der Mitte des Zielpunkts
        ' ueber die umgekehrte Matrix, 4 x 4 Bildpunkte am Rand geklemmt, Gewichte nach Horner,
        ' Summe zeilenweise, Farbe auf die Deckung geklemmt, auf ganze Bytes gerundet.
        Private Const GeometryCubicShader As String = "
uniform shader src;
uniform float3 row0;
uniform float3 row1;
uniform float3 row2;
uniform float perspective;
uniform float2 size;
uniform float4 w0;
uniform float4 w1;
uniform float4 w2;
uniform float4 w3;
float horner(float t, float4 k) {
    return ((k.w * t + k.z) * t + k.y) * t + k.x;
}
float4 weightsAt(float t) {
    return float4(horner(t, w0), horner(t, w1), horner(t, w2), horner(t, w3));
}
half4 main(float2 p) {
    float x = row0.x * p.x + (row0.y * p.y + row0.z);
    float y = row1.x * p.x + (row1.y * p.y + row1.z);
    if (perspective > 0.5) {
        float z = 1.0 / (row2.x * p.x + (row2.y * p.y + row2.z));
        x *= z;
        y *= z;
    }
    float4 wx = weightsAt(fract(x + 0.5));
    float4 wy = weightsAt(fract(y + 0.5));
    float4 sum = float4(0.0);
    float sy = y - 1.5;
    for (int j = 0; j < 4; j++) {
        float iy = floor(clamp(sy, 0.0, size.y - 1.0));
        float sx = x - 1.5;
        for (int i = 0; i < 4; i++) {
            float ix = floor(clamp(sx, 0.0, size.x - 1.0));
            float4 t = toBytes(src.eval(float2(ix + 0.5, iy + 0.5))) * (1.0 / 255.0);
            sum += (wx[i] * wy[j]) * t;
            sx += 1.0;
        }
        sy += 1.0;
    }
    float a = clamp(sum.a, 0.0, 1.0);
    float3 rgb = min(max(sum.rgb, float3(0.0)), float3(a));
    float4 q = floor(float4(rgb, a) * 255.0 + 0.5);
    return half4(q / 255.0);
}
"

        ' ── Masken der Korrekturebenen auf der Karte ─────────────────────────────

        ''' <summary>Eine fertige Maske auf der Karte, unter dem Namen ihres Aufbaus.</summary>
        Private NotInheritable Class GpuLayerMask
            Public Key As String
            Public Texture As SKImage
            Public Context As GRContext
            Public Bytes As Long
        End Class

        ''' <summary>Hoechstens so viel Speicher der Karte fuer gemerkte Masken: zwei Masken an der
        ''' Vorschau 3840 belegen als Alpha8 rund 20 MB, als RGBA rund 80 MB. Mit der Vorschau in voller
        ''' Groesse waechst der Rahmen mit ihr (PreviewScaledBudget).</summary>
        Private Const GpuLayerMaskBudgetBytes As Long = 128L * 1024 * 1024
        Private Shared ReadOnly _gpuLayerMasks As New List(Of GpuLayerMask)()
        Private Shared ReadOnly _gpuLayerMasksLock As New Object()

        ''' <summary>Wie oft eine Maske auf der Karte gebaut wurde; fuer den Pruefstand.</summary>
        Friend Shared GpuLayerMasksBuilt As Integer

        ''' <summary>Liegt eine Maske unter diesem Namen? Nur ein Hinweis fuer den Prozessor, ob er die
        ''' Maske im Raum der Eingabe bauen muss; die Stufe fragt auf dem GPU-Faden noch einmal.</summary>
        Private Shared Function GpuLayerMaskKnown(key As String) As Boolean
            SyncLock _gpuLayerMasksLock
                For Each entry In _gpuLayerMasks
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) Then Return True
                Next
            End SyncLock
            Return False
        End Function

        ''' <summary>Die gemerkte Maske zu Name und Kontext, sonst Nothing. Nur auf dem GPU-Faden.</summary>
        Private Shared Function TakeGpuLayerMask(gr As GRContext, key As String) As SKImage
            SyncLock _gpuLayerMasksLock
                For i = 0 To _gpuLayerMasks.Count - 1
                    Dim entry = _gpuLayerMasks(i)
                    If Not String.Equals(entry.Key, key, StringComparison.Ordinal) Then Continue For
                    If Not Object.ReferenceEquals(entry.Context, gr) Then Return Nothing
                    _gpuLayerMasks.RemoveAt(i)
                    _gpuLayerMasks.Insert(0, entry)
                    Return entry.Texture
                Next
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt eine Maske; was ueber den Rahmen geht, faellt ab der am laengsten nicht
        ''' benutzten weg. Nur auf dem GPU-Faden (die Texturen werden hier freigegeben).</summary>
        Private Shared Sub StoreGpuLayerMask(gr As GRContext, key As String, texture As SKImage, bytes As Long)
            Dim dropped As New List(Of SKImage)()
            SyncLock _gpuLayerMasksLock
                For i = _gpuLayerMasks.Count - 1 To 0 Step -1
                    Dim entry = _gpuLayerMasks(i)
                    ' Derselbe Name oder ein anderer Kontext: weg damit (ein fremder Kontext laesst
                    ' sich hier nicht freigeben, seine Textur gilt als verloren).
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) OrElse Not Object.ReferenceEquals(entry.Context, gr) Then
                        If Object.ReferenceEquals(entry.Context, gr) Then dropped.Add(entry.Texture)
                        _gpuLayerMasks.RemoveAt(i)
                    End If
                Next
                _gpuLayerMasks.Insert(0, New GpuLayerMask With {.Key = key, .Texture = texture, .Context = gr, .Bytes = bytes})
                Dim total = 0L
                For i = 0 To _gpuLayerMasks.Count - 1
                    total += _gpuLayerMasks(i).Bytes
                    If i > 0 AndAlso total > PreviewScaledBudget(GpuLayerMaskBudgetBytes) Then
                        For j = _gpuLayerMasks.Count - 1 To i Step -1
                            dropped.Add(_gpuLayerMasks(j).Texture)
                            _gpuLayerMasks.RemoveAt(j)
                        Next
                        Exit For
                    End If
                Next
            End SyncLock
            For Each texture2 In dropped
                texture2.Dispose()
            Next
        End Sub

        ''' <summary>Der Name einer Maske auf der Karte: dieselben Teile wie der Speicher der Masken
        ''' auf dem Prozessor (BuildPersistentMaskForOutput).</summary>
        Private Shared Function GpuLayerMaskKey(maskData As ImageMask, geometry As ImageAdjustments,
                                                pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                targetW As Integer, targetH As Integer, opacity As Single) As String
            Return String.Join("|", "gpu", MaskFingerprint(maskData), MaskGeometryKey(BuildMaskGeometry(geometry)),
                               pipelineInputWidth, pipelineInputHeight, targetW, targetH, KeyPart(opacity))
        End Function

        ''' <summary>Laesst sich diese Maske auf der Karte durch die Geometrie bilden? Nur ohne
        ''' Fuellung und verfeinerte Kante, eingeschaltet, mit einer Geometrie, die etwas tut und ganz
        ''' auf die Karte geht, und mit Massen, die genau aufs Bild passen. Sonst baut der Prozessor
        ''' sie wie bisher (bei neutraler Geometrie ist sein Weg ohnehin kurz).</summary>
        Private Shared Function LayerMaskFitsGpu(maskData As ImageMask, geometry As ImageAdjustments,
                                                 pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                 targetW As Integer, targetH As Integer) As Boolean
            If maskData Is Nothing OrElse maskData.IsDisabled OrElse maskData.SourceWidthPixels <= 0 OrElse
               maskData.SourceHeightPixels <= 0 OrElse pipelineInputWidth <= 0 OrElse pipelineInputHeight <= 0 Then Return False
            If MaskEdgeRefineRadiusFor(maskData, pipelineInputWidth, pipelineInputHeight) > 0 Then Return False
            If maskData.GetComponents().Count = 0 Then Return False
            Dim outW As Integer, outH As Integer
            If Not GeometryFitsGpu(BuildMaskGeometry(geometry), pipelineInputWidth, pipelineInputHeight, outW, outH) Then Return False
            Return outW = targetW AndAlso outH = targetH
        End Function

        ''' <summary>Baut die Maske auf der Karte aus der Maske im Raum der Eingabe: hinauf, durch die
        ''' Geometrie, Deckkraft und Dichte wie auf dem Prozessor (Math.Round je Punkt). Nur auf dem
        ''' GPU-Faden (oder im Pruefmodus mit gr Nothing).</summary>
        Private Shared Function BuildLayerMaskOnGpu(gr As GRContext, inputMask As SKBitmap, maskGeometry As ImageAdjustments,
                                                    opacity As Single) As SKSurface
            Using raster = SKImage.FromPixelCopy(inputMask.Info, inputMask.GetPixels(), inputMask.RowBytes)
                Dim texture = If(gr Is Nothing, raster, raster.ToTextureImage(gr))
                If texture Is Nothing Then Throw New InvalidOperationException("Maske auf der Grafikkarte nicht anlegbar.")
                Try
                    Dim mapped = RunGeometryOnGpu(gr, texture, maskGeometry, withBackground:=False, alphaOnly:=True)
                    If opacity >= 1.0F Then Return mapped
                    Try
                        Using snapshot = mapped.Snapshot()
                            Dim effect = StageEffect("LayerMaskOpacity", LayerMaskOpacityShader)
                            Dim uniforms = New SKRuntimeEffectUniforms(effect)
                            uniforms("opacity") = opacity
                            Dim surface = NewGeometrySurface(gr, snapshot.Width, snapshot.Height, alphaOnly:=True)
                            Dim children = New SKRuntimeEffectChildren(effect)
                            Using part = snapshot.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest))
                                children("mask") = part
                                Using shader = effect.ToShader(uniforms, children),
                                      paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                    surface.Canvas.DrawRect(0, 0, snapshot.Width, snapshot.Height, paint)
                                End Using
                            End Using
                            Return surface
                        End Using
                    Finally
                        mapped.Dispose()
                    End Try
                Finally
                    If texture IsNot raster Then texture.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Deckkraft und Dichte auf die Maske: CByte(Math.Round(a * opacity)) wie auf dem
        ''' Prozessor; das Produkt rechnet in einfacher Genauigkeit wie dort.</summary>
        Private Const LayerMaskOpacityShader As String = "
uniform shader mask;
uniform float opacity;
half4 main(float2 p) {
    float a = floor(float(mask.eval(p).a) * 255.0 + 0.5);
    float v = clampByte(a * opacity);
    return half4(half(v / 255.0));
}
"

        ''' <summary>Rechnet eine Korrekturebene auf der Karte mit einer Maske, die die Karte durch die
        ''' Geometrie abbildet (oder schon gemerkt hat). True, wenn die Ebene in der Sitzung liegt; ihr
        ''' Prozessor-Gegenstueck steht dann in PendingOnGpu und baut die Maske erst, wenn das
        ''' Zurueckholen scheitert. False, wenn etwas nicht passt: dann rechnet der Aufrufer die Ebene
        ''' wie bisher (die Sitzung bleibt ihm).</summary>
        Private Shared Function TryLayerWithGpuMask(layer As MaskedAdjustmentLayer, maskData As ImageMask, adj As ImageAdjustments,
                                                    pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                    processed As SKBitmap, ByRef session As GpuDetailSession,
                                                    ByRef sessionTried As Boolean, opacityMemo As LayerOpacityMemo) As Boolean
            If processed Is Nothing OrElse DeepOf(processed) IsNot Nothing Then Return False
            Dim targetW = processed.Width, targetH = processed.Height
            If Not LayerMaskFitsGpu(maskData, adj, pipelineInputWidth, pipelineInputHeight, targetW, targetH) Then Return False
            If Not sessionTried Then
                Dim sessionSource = processed
                session = PerformanceTraceService.Measure("Layers: start the GPU session",
                                                          Function() GpuDetailSession.TryCreate(sessionSource, forLayers:=True))
                sessionTried = True
            End If
            If session Is Nothing Then Return False
            Dim layerPixelAdjustments = PrepareLayerPixelAdjustments(layer, adj)
            ' Lichter, Tiefen und Weiss messen das Bild; das bleibt beim bisherigen Weg.
            If layerPixelAdjustments.ReadsImageStatistics() Then Return False
            Dim measuredImage = processed
            Dim chain = PerformanceTraceService.Measure("Pixel: build the point chain",
                                                        Function() BuildPointOpChain(layerPixelAdjustments, measuredImage, Nothing))
            ' Eine oertliche Basis (Restore der Tonstufe in Fassung 1) baut die Karte aus dem Bild unter
            ' der Ebene; ein ausstehendes Bild ohne Bildpunkte bleibt dafuer beim bisherigen Weg.
            Dim localPlan As LayerLocalBasePlan = Nothing
            If ChainNeedsLocalBase(chain) AndAlso Not IsGpuPending(processed) Then
                localPlan = PlanLayerLocalBase(chain, targetW, targetH, _localToneReferenceEdge, opacityMemo.IsOpaque(processed))
            End If
            If Not LayerRunsAsGpuStage(layerPixelAdjustments, chain, processed, localPlan) Then Return False

            Dim opacity = Clamp(layer.Opacity, 0, 1) * Clamp(CSng(maskData.Density / 100.0), 0, 1)
            Dim key = GpuLayerMaskKey(maskData, adj, pipelineInputWidth, pipelineInputHeight, targetW, targetH, opacity)
            Dim inputMask As SKBitmap = Nothing
            If Not GpuLayerMaskKnown(key) Then
                inputMask = PerformanceTraceService.Measure("Layers: build mask before the geometry",
                    Function() BuildMaskInInputSpace(maskData, pipelineInputWidth, pipelineInputHeight, Nothing))
                ' Eine leere Maske wirkt gar nicht; das entscheidet der bisherige Weg wie immer.
                If inputMask Is Nothing Then Return False
            End If
            Dim maskGeometry = BuildMaskGeometry(adj)
            Dim current = processed
            Dim layerSession = session
            ' Die Maske im Raum der Eingabe gehoert ab hier der Stufe; sie gibt sie nach dem Bau frei.
            Dim ran = PerformanceTraceService.Measure("Layers: layer on the GPU",
                Function() layerSession.TryApply(current, LayerWithGpuMaskOnGpu(chain, key, inputMask, maskGeometry, opacity, localPlan)))
            If Not ran Then
                NoteGpuFallback("Korrekturebene mit Maske auf der Grafikkarte gescheitert, rechnet wie bisher")
                Return False
            End If
            Dim cpuAdjustments = layerPixelAdjustments
            Dim layerOpacity = layer.Opacity
            session.PendingOnGpu.Add(("Layers: layer",
                Function(input As SKBitmap) As SKBitmap
                    Using mask = BuildLayerMaskForOutput(maskData, adj, pipelineInputWidth, pipelineInputHeight,
                                                         input.Width, input.Height, layerOpacity, Nothing, input)
                        If mask Is Nothing Then Return Nothing
                        Using adjustedOnCpu = ApplyPixelAdjustmentStages(input, cpuAdjustments)
                            Return CompositeSelectionScoped(input, adjustedOnCpu, mask)
                        End Using
                    End Using
                End Function))
            Return True
        End Function

        ' ── Der Stand vor den Masken als Ausgangsbild der Korrekturebenen ─────────
        '
        ' Die Detailstufen lesen ihr Ergebnis zurueck (Basis vor den Masken, Szene und Export sind
        ' Prozessorbilder), die Sitzung der Korrekturebenen lud dasselbe Bild danach wieder hoch. Jetzt
        ' bleibt das Ergebnis unter dem Namen des Stands vor den Masken auf der Karte liegen
        ' (_residentLayerSource), und die Sitzung der Ebenen beginnt darauf, kalt wie beim Zug an
        ' einer Ebene, solange der Stand derselbe ist. Ein eigener Platz neben dem der Detailstufen
        ' (Tonspeicher auf der Karte), damit beide liegen bleiben.

        ''' <summary>Der Name des Stands vor den Masken fuer diesen Durchlauf von
        ''' GetOrComputeBaseLocked (Quelle, Stempel, Schluessel vor den Masken), sonst Nothing.</summary>
        <ThreadStatic> Private Shared _layerSourceKey As String
        ''' <summary>Derselbe Name, nur waehrend der Detailstufen der Szene: dann behalten sie ihr
        ''' Ergebnis auf der Karte.</summary>
        <ThreadStatic> Private Shared _layerSourceKeyAfterDetail As String

        Private Shared _residentLayerSource As SKImage
        Private Shared _residentLayerKey As String
        Private Shared _residentLayerContext As GRContext
        Private Shared ReadOnly _residentLayerLock As New Object()

        ''' <summary>Der volle Name mit den Massen des Bilds, oder Nothing ohne Namen.</summary>
        Private Shared Function LayerSourceName(baseName As String, bitmap As SKBitmap) As String
            If baseName Is Nothing OrElse bitmap Is Nothing Then Return Nothing
            Return $"{baseName}|{bitmap.Width}x{bitmap.Height}"
        End Function

        Private Shared Function ResidentLayerSourceMatches(key As String) As Boolean
            If key Is Nothing Then Return False
            SyncLock _residentLayerLock
                Return _residentLayerSource IsNot Nothing AndAlso String.Equals(_residentLayerKey, key, StringComparison.Ordinal)
            End SyncLock
        End Function

        Private Shared Function TakeResidentLayerSource(gr As GRContext, key As String) As SKImage
            SyncLock _residentLayerLock
                If _residentLayerSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentLayerContext, gr) AndAlso
                   String.Equals(_residentLayerKey, key, StringComparison.Ordinal) Then Return _residentLayerSource
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt die Textur; die vorige geht weg, wenn sie im selben Kontext entstand. Nur auf
        ''' dem GPU-Faden.</summary>
        Private Shared Sub StoreResidentLayerSource(gr As GRContext, key As String, texture As SKImage)
            If texture Is Nothing Then Return
            Dim previous As SKImage = Nothing
            SyncLock _residentLayerLock
                If _residentLayerSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentLayerContext, gr) Then previous = _residentLayerSource
                _residentLayerSource = texture
                _residentLayerKey = key
                _residentLayerContext = gr
            End SyncLock
            If previous IsNot Nothing AndAlso Not Object.ReferenceEquals(previous, texture) Then previous.Dispose()
        End Sub

        ''' <summary>Legt das von den Detailstufen behaltene Bild unter dem Namen ab (eigener Auftrag
        ''' auf dem GPU-Faden); ohne Namen oder Bild geht es frei.</summary>
        Private Shared Sub KeepLayerSource(kept As SKImage, name As String)
            If kept Is Nothing Then Return
            If name Is Nothing Then
                DisposeImageOnGpu(kept)
                Return
            End If
            ' Kein Freigeben bei Fehlschlag: kehrt TryRun nach Ablauf der Frist zurueck, laeuft der
            ' Auftrag vielleicht noch und legt das Bild ab.
            Dim stored = False
            GpuImageService.TryRun(Function(gr)
                                       StoreResidentLayerSource(gr, name, kept)
                                       Return True
                                   End Function, stored)
        End Sub

        ''' <summary>Die Ebene auf der Karte mit einer Maske, die dort liegt oder dort entsteht. Die
        ''' Maske im Raum der Eingabe (<paramref name="inputMask"/>) ist Nothing, wenn sie beim
        ''' Aufbau schon gemerkt war; fehlt sie dann doch, scheitert die Stufe, und der Aufrufer rechnet
        ''' die Ebene wie bisher. <paramref name="localPlan"/>: die oertliche Basis der Ebene (LayerOnGpu).</summary>
        Private Shared Function LayerWithGpuMaskOnGpu(chain As PointOpChain, key As String, inputMask As SKBitmap,
                                                      maskGeometry As ImageAdjustments, opacity As Single,
                                                      localPlan As LayerLocalBasePlan) As Func(Of GRContext, SKImage, SKSurface)
            Return Function(gr, image)
                       Dim mask = TakeGpuLayerMask(gr, key)
                       If mask Is Nothing Then
                           If inputMask Is Nothing Then Throw New InvalidOperationException("Maske auf der Grafikkarte nicht mehr vorhanden.")
                           Try
                               Using built = BuildLayerMaskOnGpu(gr, inputMask, maskGeometry, opacity)
                                   mask = built.Snapshot()
                               End Using
                           Finally
                               inputMask.Dispose()
                           End Try
                           Threading.Interlocked.Increment(GpuLayerMasksBuilt)
                           If gr Is Nothing Then
                               ' Pruefmodus: nichts merken, die Maske geht mit der Stufe frei.
                               Return LayerStageOnGpu(gr, image, chain, Nothing, Nothing, Nothing, mask, ownsMask:=True, localPlan:=localPlan)
                           End If
                           StoreGpuLayerMask(gr, key, mask, CLng(mask.Width) * mask.Height * Math.Max(1, mask.Info.BytesPerPixel))
                       End If
                       Return LayerStageOnGpu(gr, image, chain, Nothing, Nothing, Nothing, mask, ownsMask:=False, localPlan:=localPlan)
                   End Function
        End Function

    End Class

End Namespace
