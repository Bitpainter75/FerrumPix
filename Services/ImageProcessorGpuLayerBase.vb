Imports System
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ' ── Die oertliche Basis einer Korrekturebene auf der Karte ─────────────────────
    '
    ' Eine Ebene mit oertlichen Lichtern und Tiefen und der Restore der Tonstufe in Fassung 1
    ' (ImageAdjustments.ToneRestoreVersion) lesen eine Basis aus dem GANZEN Bild unter der Ebene: das
    ' Raster der Farbmittel je Feld, durch die Stufen vor der Tonstufe, geglaettet (BuildLocalToneGrid,
    ' SmoothLocalToneBase). Auf dem Prozessor baut die Kette der Ebene diese Basis selbst. Auf der Karte
    ' liegt das Bild unter der Ebene oft nur dort (eine Ebene davor lief in derselben Sitzung, und in
    ' der Anzeige im Reglerzug ist es ein Zwischenbild der Karte); deshalb mittelt hier ein Shader die
    ' Felder auf der Karte, schickt jedes Feld durch dieselben Stufen wie der Prozessor (der Text der
    ' Punktkette mit eigenem main) und glaettet mit denselben Kastenmitteln wie die Basis des Bildes
    ' (SmoothLocalBaseImages). Nichts geht dafuer hinauf oder zurueck.
    '
    ' Nur fuer ein deckendes Bild: dann ist das sichtbare Rechteck das ganze Bild und jedes Feld voll
    ' gedeckt, wie es das Glaetten auf der Karte verlangt (LocalBaseFitsGpu). Die Deckung bestimmt der
    ' Aufrufer am Bild auf dem Prozessor (IsFullyOpaque); die Stufen der Karte aendern Alpha nicht.
    Partial Public Class ImageProcessor

        ''' <summary>Wie die Basis einer Ebene auf der Karte entsteht: Lage und Groesse des Rasters wie
        ''' BuildLocalToneGrid an einem deckenden Bild, und welche Felder die Kette liest.</summary>
        Friend NotInheritable Class LayerLocalBasePlan
            Public Width As Integer
            Public Height As Integer
            Public StepSize As Integer
            Public ImageWidth As Integer
            Public ImageHeight As Integer
            Public Radius As Double
            Public SmoothRadius As Double
            ''' <summary>Das Grau und die Bloecke A, B und geglaettetes Grau: nur mit oertlichen Tonzonen.</summary>
            Public WithGray As Boolean
            ''' <summary>Die Farbe der Umgebung der gehobenen Tiefen (ShadowsLiftGainSurround).</summary>
            Public WithColor As Boolean
            ''' <summary>Die Farbe des Restores der Tonstufe in Fassung 1 (PointOpChain.ToneRestoreFromSurround).</summary>
            Public WithRestore As Boolean
            ''' <summary>Teilt die Farbe des Restores die Felder der gehobenen Tiefen (ohne Tonwertkurve
            ''' davor, wie NewRestoreColorArrays)?</summary>
            Public RestoreSharesColor As Boolean
        End Class

        ''' <summary>Laengste Seite eines Rasterfelds, die der Shader der Felder mittelt (Schleifengrenze);
        ''' das reicht fuer Bilder bis 16384 Punkte an der langen Kante.</summary>
        Private Const LayerGridMaxStep As Integer = 16

        ''' <summary>Der Plan fuer die Basis der Kette <paramref name="chain"/> ueber einem Bild
        ''' <paramref name="width"/> x <paramref name="height"/>; Nothing, wenn die Kette keine Basis
        ''' braucht oder die Karte sie nicht bauen kann (Bild nicht deckend, Feld oder Radien zu gross).
        ''' <paramref name="referenceEdge"/> ist der Bezug der Radien wie _localToneReferenceEdge.</summary>
        Friend Shared Function PlanLayerLocalBase(chain As PointOpChain, width As Integer, height As Integer,
                                                  referenceEdge As Double, opaque As Boolean) As LayerLocalBasePlan
            If Not ChainNeedsLocalBase(chain) OrElse Not opaque OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            ' Mitteltoene lesen die Spanne ihrer Fuehrungsebene (Median und 99-%-Wert), die sich auf
            ' der Karte nicht ohne Zuruecklesen bestimmen laesst. Eine Ebene mit ihnen misst das Bild
            ' (ImageAdjustments.ReadsImageStatistics) und bleibt wie eine mit Lichtern oder Tiefen beim
            ' Prozessor; hier kommt sie deshalb nie an, die Zeile sichert das nur ab.
            If chain.MidtonesStops <> 0.0 Then Return Nothing
            Dim visibleEdge = Math.Max(width, height)
            Dim stepSize = LocalToneGridStep(visibleEdge)
            If stepSize > LayerGridMaxStep Then Return Nothing
            Dim radii = LocalToneGridRadii(stepSize, visibleEdge, referenceEdge)
            If Math.Floor(radii.Radius) > LocalBaseGpuMaxRadius OrElse Math.Floor(radii.SmoothRadius) > LocalBaseGpuMaxRadius Then Return Nothing
            Dim withColor = chain.LocalShadowGain IsNot Nothing AndAlso chain.LocalShadowGainParameters.Surround > 0.0
            Return New LayerLocalBasePlan With {
                .Width = (width + stepSize - 1) \ stepSize, .Height = (height + stepSize - 1) \ stepSize,
                .StepSize = stepSize, .ImageWidth = width, .ImageHeight = height,
                .Radius = radii.Radius, .SmoothRadius = radii.SmoothRadius,
                .WithGray = chain.LocalToneZones IsNot Nothing, .WithColor = withColor,
                .WithRestore = chain.ToneRestoreFromSurround,
                .RestoreSharesColor = chain.ToneRestoreFromSurround AndAlso withColor AndAlso chain.ToneBefore Is Nothing}
        End Function

        ''' <summary>Merkt fuer eine Bitmap, ob sie deckend ist (IsFullyOpaque), solange dieselbe kommt.
        ''' Fuer die Ebenen eines Durchlaufs: weder die Ebenen auf der Karte noch der Weg im Rechteck
        ''' auf dem Prozessor aendern Alpha.</summary>
        Private NotInheritable Class LayerOpacityMemo
            Private _bitmap As SKBitmap
            Private _opaque As Boolean

            Public Function IsOpaque(bitmap As SKBitmap) As Boolean
                If Not Object.ReferenceEquals(bitmap, _bitmap) Then
                    _bitmap = bitmap
                    _opaque = IsFullyOpaque(bitmap)
                End If
                Return _opaque
            End Function
        End Class

        ''' <summary>Der Plan der Basis einer Ebene in der Sitzung der Szene. Ein ausstehendes Bild
        ''' (Ergebnis der Punktkette, das nur auf der Karte liegt) hat keine Bildpunkte, an denen sich
        ''' die Deckung pruefen liesse: es wird zuerst geholt, wie der Prozessor es fuer diese Ebene
        ''' auch muesste. Sonst gibt das Bild auf dem Prozessor die Deckung an; sein Stand kann hinter
        ''' der Sitzung liegen, Alpha nicht.</summary>
        Private Shared Function PlanLayerLocalBaseFor(chain As PointOpChain, ByRef processed As SKBitmap,
                                                      session As GpuDetailSession, ByRef owned As Boolean,
                                                      opacity As LayerOpacityMemo) As LayerLocalBasePlan
            If processed Is Nothing OrElse DeepOf(processed) IsNot Nothing Then Return Nothing
            If IsGpuPending(processed) Then processed = BringDetailSessionHome(session, processed, owned)
            If processed Is Nothing Then Return Nothing
            Return PlanLayerLocalBase(chain, processed.Width, processed.Height, _localToneReferenceEdge, opacity.IsOpaque(processed))
        End Function

        ''' <summary>Ist jeder Bildpunkt deckend? Nur fuer 8-Bit-Bilder mit vier Kanaelen (Alpha an
        ''' vierter Stelle); sonst False.</summary>
        Friend Shared Function IsFullyOpaque(bitmap As SKBitmap) As Boolean
            If bitmap Is Nothing Then Return False
            If bitmap.ColorType <> SKColorType.Rgba8888 AndAlso bitmap.ColorType <> SKColorType.Bgra8888 Then Return False
            If bitmap.AlphaType = SKAlphaType.Opaque Then Return True
            Dim pixels = bitmap.GetPixels()
            If pixels = IntPtr.Zero Then Return False
            Dim width = bitmap.Width, height = bitmap.Height, stride = bitmap.RowBytes
            Dim transparent = 0
            PerformanceTraceService.Measure("Layers: is the image opaque",
                Sub()
                    Parallel.For(0, height,
                        Function() New Byte(width * 4 - 1) {},
                        Function(y, state, row)
                            If Threading.Volatile.Read(transparent) <> 0 Then
                                state.Stop()
                                Return row
                            End If
                            Marshal.Copy(IntPtr.Add(pixels, y * stride), row, 0, row.Length)
                            For i = 3 To row.Length - 1 Step 4
                                If row(i) <> 255 Then
                                    Threading.Interlocked.Exchange(transparent, 1)
                                    state.Stop()
                                    Exit For
                                End If
                            Next
                            Return row
                        End Function,
                        Sub(row)
                        End Sub)
                End Sub)
            Return transparent = 0
        End Function

        ''' <summary>Die Felder eines Rasters: je Ausgabepunkt das Mittel der Bildpunkte seines Felds
        ''' (wie BuildLocalToneGrid an einem deckenden Bild, Zeile fuer Zeile in derselben Reihenfolge
        ''' summiert), durch die Stufen vor der Tonstufe (preTone, PreMixerStages.ApplyBeforeTone).
        ''' gridPart waehlt den Wert: 0 das Grau nach der Tonwertkurve davor (LocalToneGray), 1 bis 3
        ''' die Farbe davor (Restore der Tonstufe), 4 bis 6 die Farbe danach (gehobene Tiefen). Jeder
        ''' Wert als grob plus Rest wie EncodeHalfPairs; jeder Tabellenzugriff fuer sich.</summary>
        Private Const LayerGridMainShader As String = "
uniform float gridStep;
uniform float2 gridImage;
uniform float gridPart;
half4 main(float2 p) {
    float2 start = floor(p) * gridStep;
    float2 stop = min(start + gridStep, gridImage);
    float3 sum = float3(0.0);
    for (int j = 0; j < 16; j++) {
        float y = start.y + float(j);
        if (y >= stop.y) break;
        for (int i = 0; i < 16; i++) {
            float x = start.x + float(i);
            if (x >= stop.x) break;
            half4 pix = src.eval(float2(x + 0.5, y + 0.5));
            sum += floor(float3(pix.rgb) * 255.0 + 0.5) / 255.0;
        }
    }
    float3 c = sum / ((stop.x - start.x) * (stop.y - start.y));
    float3 pre = preTone(c);
    if (gridPart > 0.5 && gridPart < 3.5) {
        return encodeValue(gridPart < 1.5 ? pre.r : (gridPart < 2.5 ? pre.g : pre.b));
    }
    float3 t = pre;
    if (toneBeforeExtremes > 0.5) {
        t = extremesTone(pre, 8.0);
    } else if (useToneBefore > 0.5) {
        float tr = tab(8.0, pre.r);
        float tg = tab(8.0, pre.g);
        float tb = tab(8.0, pre.b);
        t = float3(tr, tg, tb);
    }
    if (gridPart > 3.5) {
        return encodeValue(gridPart < 4.5 ? t.r : (gridPart < 5.5 ? t.g : t.b));
    }
    float lr = tab(0.0, t.r);
    float lg = tab(0.0, t.g);
    float lb = tab(0.0, t.b);
    float yl = clamp(0.2126 * lr + 0.7152 * lg + 0.0722 * lb, 0.0, 1.0);
    return encodeValue(tab(1.0, yl));
}
"

        Private Shared _layerGridEffect As SKRuntimeEffect
        Private Shared ReadOnly _layerGridEffectLock As New Object()

        ''' <summary>Der Shader der Felder: der Text der Punktkette (ihre Stufen und Werte) mit eigenem
        ''' main statt dem der Kette.</summary>
        Private Shared Function LayerGridEffect() As SKRuntimeEffect
            SyncLock _layerGridEffectLock
                If _layerGridEffect Is Nothing Then
                    Dim body = PointOpShaderSource.Substring(0, PointOpShaderSource.LastIndexOf("half4 main(float2 p) {", StringComparison.Ordinal))
                    Dim errors As String = Nothing
                    _layerGridEffect = SKRuntimeEffect.CreateShader(body & LocalBaseShaderCommon & LayerGridMainShader, errors)
                    If _layerGridEffect Is Nothing Then
                        Throw New InvalidOperationException("Shader der Felder einer Ebene uebersetzt nicht: " & errors)
                    End If
                End If
                Return _layerGridEffect
            End SyncLock
        End Function

        ''' <summary>Der Platzhalter der Basis zu diesem Plan: Lage, Groesse und welche Bloecke das
        ''' Rasterbild traegt; die Werte liegen nur auf der Karte.</summary>
        Private Shared Function LayerLocalBaseStubFor(plan As LayerLocalBasePlan) As LocalToneBase
            Return New LocalToneBase With {
                .Width = plan.Width, .Height = plan.Height, .StepSize = plan.StepSize, .OriginX = 0, .OriginY = 0,
                .SurroundOnGpu = plan.WithColor, .RestoreOnGpu = plan.WithRestore,
                .RestoreBlock = If(plan.WithRestore, LocalToneBase.RestoreBlockFor(plan.WithColor, plan.RestoreSharesColor), -1)}
        End Function

        ''' <summary>Wie oft die Basis einer Ebene auf der Karte entstand; fuer den Pruefstand.</summary>
        Friend Shared GpuLayerBasesBuilt As Integer

        ''' <summary>Baut die Basis der Ebene aus dem Bild unter ihr (<paramref name="image"/>, auf der
        ''' Karte oder im Pruefmodus im Speicher) und liefert das Rasterbild fuer den Shader der Kette
        ''' samt dem Platzhalter der Basis (Lage, Groesse, welche Bloecke). Die Tabellen und Kinder sind
        ''' die der Kette der Ebene; sie bleiben dem Aufrufer. Wirft, wenn eine Flaeche fehlt.</summary>
        Private Shared Function BuildLayerLocalBaseOnGpu(gr As GRContext, image As SKImage, chain As PointOpChain,
                                                         plan As LayerLocalBasePlan, table As SKImage, dither As SKImage,
                                                         placeholderBase As SKImage, cubeA As SKImage, cubeB As SKImage,
                                                         guide As SKImage) As (Image As SKImage, Base As LocalToneBase)
            Dim effect = LayerGridEffect()
            Dim made As New List(Of IDisposable)()
            Try
                Dim part = Function(which As Integer) As SKImage
                               Dim surface = NewHalfFloatSurface(gr, plan.Width, plan.Height)
                               If surface Is Nothing Then Throw New InvalidOperationException("Flaeche fuer das Raster einer Ebene nicht anlegbar.")
                               made.Add(surface)
                               Using shader = PointOpShader(effect, chain, image, table, dither, placeholderBase, cubeA, cubeB, guide, Nothing, True,
                                                            Sub(u)
                                                                u("gridStep") = CSng(plan.StepSize)
                                                                u("gridImage") = New Single() {plan.ImageWidth, plan.ImageHeight}
                                                                u("gridPart") = CSng(which)
                                                            End Sub),
                                     paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                   surface.Canvas.DrawRect(0, 0, plan.Width, plan.Height, paint)
                               End Using
                               Dim snapshot = surface.Snapshot()
                               made.Add(snapshot)
                               Return snapshot
                           End Function
                Dim gray = If(plan.WithGray, part(0), Nothing)
                ' Die Farben in der Reihenfolge ihrer Bloecke, wie SmoothLocalToneBaseOnGpu.
                Dim channels As New List(Of SKImage)()
                If plan.WithColor Then channels.AddRange({part(4), part(5), part(6)})
                If plan.WithRestore AndAlso Not plan.RestoreSharesColor Then channels.AddRange({part(1), part(2), part(3)})
                Dim smoothed = SmoothLocalBaseImages(gr, plan.Width, plan.Height, plan.Radius, plan.SmoothRadius, gray, channels)
                If smoothed Is Nothing Then Throw New InvalidOperationException("Basis einer Ebene auf der Karte nicht glaettbar.")
                Threading.Interlocked.Increment(GpuLayerBasesBuilt)
                Return (smoothed, LayerLocalBaseStubFor(plan))
            Finally
                For Each item In made
                    item.Dispose()
                Next
            End Try
        End Function

    End Class

End Namespace
