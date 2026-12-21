Imports System
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Automatik fuer das Startrezept eines HDR-Ergebnisses (Plan ZUSAMMENFUEGEN.md,
    ''' Fahrplan Punkt 1, Entscheidung Koordinator 2026-12-21). Nur dafuer: der Knopf im Editor bleibt
    ''' die Automatik des Editors, damit kein bestehendes Bild anders aussieht.
    '''
    ''' Ausgangspunkt ist die Automatik des Editors (ImageProcessor.ApplyAutoAdjustmentsTo). Sie kennt den
    ''' Kopfraum der HDR-DNG nicht: gemessen zog sie die Lichter nie herunter und hob Weiss an. Deshalb
    ''' danach, an der gerenderten DNG gemessen:
    ''' <list type="number">
    ''' <item>Kopfraum sind die Punkte ueber dem Weiss der Bezugsaufnahme (Wert ueber 1 in einem Kanal),
    ''' also die Stellen, die dort ausgefressen waren. Ohne Kopfraum oder wenn die Automatik des Editors
    ''' ihn schon zeigt, bleibt es bei ihr.</item>
    ''' <item>Sonst werden wenige feste Stellungen durchprobiert: Belichtung in Zehnerschritten um die der
    ''' Automatik (die naechsten zuerst), je mit Lichtern -50, Lichtern -100 und Lichtern -100 samt Weiss
    ''' -100, Weiss sonst 0. Der Renderer antwortet darauf nicht stetig (gemessen: an einer Reihe
    ''' beschnitt Belichtung +10 mit Lichtern -100 mehr als Belichtung 0 oder +20), deshalb Probieren
    ''' statt Nachregeln.</item>
    ''' <item>Gewaehlt wird unter den Stellungen, die hoechstens <see cref="MaxClippedHeadroomShare"/> des
    ''' Kopfraums beschneiden, die mit den Mitteltoenen (Median der Helligkeit) am naechsten an der
    ''' Automatik des Editors; liegt eine innerhalb von <see cref="MidtoneTolerance"/>, endet die Suche
    ''' dort. Erreicht keine die Grenze, die mit dem kleinsten Beschnitt im Kopfraum.</item>
    ''' </list></summary>
    Public NotInheritable Class HdrAutoStart

        Private Sub New()
        End Sub

        ''' <summary>So viel des Kopfraums darf im Startrezept noch beschnitten sein.</summary>
        Public Const MaxClippedHeadroomShare As Double = 0.01

        ''' <summary>Liegen die Mitteltoene (Median, 0 bis 255) so nah an der Automatik des Editors, endet
        ''' die Suche.</summary>
        Public Const MidtoneTolerance As Double = 4.0

        ''' <summary>Belichtung gegenueber der Automatik des Editors, in der Reihenfolge des Probierens.</summary>
        Public Shared ReadOnly ExposureOffsets As Single() = {0.0F, 10.0F, -10.0F, 20.0F, -20.0F, 30.0F, -30.0F}

        ''' <summary>Lichter und Weiss je Belichtung, in der Reihenfolge des Probierens.</summary>
        Public Shared ReadOnly ToneSteps As (Highlights As Single, Whites As Single)() =
            {(-50.0F, 0.0F), (-100.0F, 0.0F), (-100.0F, -100.0F)}

        ''' <summary>Laengere Seite der Messbilder.</summary>
        Public Const MeasureLongSide As Integer = 1024

        ''' <summary>Was eine Einstellung an der DNG ergibt.</summary>
        Public Structure Measurement
            ''' <summary>Anteil aller Punkte mit einem Kanal bei 254 oder mehr.</summary>
            Public ClippedShare As Double
            ''' <summary>Anteil der Kopfraum-Punkte, die beschnitten sind; NaN ohne Kopfraum.</summary>
            Public ClippedHeadroomShare As Double
            ''' <summary>Median der Helligkeit, 0 bis 255.</summary>
            Public Midtone As Double
        End Structure

        ''' <summary>Das Startrezept: die Automatik des Editors, dann Belichtung, Lichter und Weiss nach dem
        ''' Kopfraum der DNG (<paramref name="image"/>, die geschriebenen Werte). Mit
        ''' <paramref name="region"/> (Anteile 0 bis 1) misst alles nur in diesem Ausschnitt, dem
        ''' gemeinsamen Bereich, wenn das Ergebnis darauf zugeschnitten oeffnet: der Rand, den nicht
        ''' alle Aufnahmen decken, gehoert dann nicht zum Bild.</summary>
        Public Shared Sub ApplyTo(adj As ImageAdjustments, dngPath As String, image As LinearDngImage, Optional region As SKRect? = Nothing)
            If adj Is Nothing OrElse String.IsNullOrWhiteSpace(dngPath) Then Return
            ImageProcessor.ApplyAutoAdjustmentsTo(adj, dngPath, region)
            If image?.Pixels Is Nothing Then Return
            Dim baseline = Measure(adj, dngPath, image, region)
            If Double.IsNaN(baseline.ClippedHeadroomShare) OrElse baseline.ClippedHeadroomShare <= MaxClippedHeadroomShare Then Return
            Dim autoExposure = adj.Exposure
            Dim found = False
            Dim bestDeviation = Double.MaxValue
            Dim bestClipped = baseline.ClippedHeadroomShare
            Dim bestExposure = adj.Exposure, bestHighlights = adj.Highlights, bestWhites = adj.Whites
            For Each offset In ExposureOffsets
                For Each tone In ToneSteps
                    adj.Exposure = autoExposure + offset
                    adj.Highlights = tone.Highlights
                    adj.Whites = tone.Whites
                    Dim m = Measure(adj, dngPath, image, region)
                    If Double.IsNaN(m.ClippedHeadroomShare) Then Continue For
                    If m.ClippedHeadroomShare <= MaxClippedHeadroomShare Then
                        Dim deviation = Math.Abs(m.Midtone - baseline.Midtone)
                        If Not found OrElse deviation < bestDeviation Then
                            found = True
                            bestDeviation = deviation
                            bestExposure = adj.Exposure : bestHighlights = adj.Highlights : bestWhites = adj.Whites
                        End If
                        ' Staerkere Lichter und Weiss senken die Mitteltoene: liegen sie schon darunter,
                        ' fuehrt das nur weiter weg; liegen sie darueber, kann der naechste Schritt naeher sein.
                        If m.Midtone <= baseline.Midtone Then Exit For
                    ElseIf Not found AndAlso m.ClippedHeadroomShare < bestClipped Then
                        bestClipped = m.ClippedHeadroomShare
                        bestExposure = adj.Exposure : bestHighlights = adj.Highlights : bestWhites = adj.Whites
                    End If
                Next
                If found AndAlso bestDeviation <= MidtoneTolerance Then Exit For
            Next
            adj.Exposure = bestExposure
            adj.Highlights = bestHighlights
            adj.Whites = bestWhites
        End Sub

        ''' <summary>Rendert die DNG mit der Einstellung klein und misst Beschnitt, Beschnitt im Kopfraum
        ''' und Mitteltoene.</summary>
        Public Shared Function Measure(adj As ImageAdjustments, dngPath As String, image As LinearDngImage, Optional region As SKRect? = Nothing) As Measurement
            Dim result As New Measurement With {.ClippedShare = Double.NaN, .ClippedHeadroomShare = Double.NaN, .Midtone = Double.NaN}
            Using rendered = ImageProcessor.RenderPreviewBitmap(dngPath, adj, MeasureLongSide, preferReducedRawDecode:=True)
                If rendered Is Nothing Then Return result
                Return MeasureRendered(rendered, image, region)
            End Using
        End Function

        ''' <summary>Dieselbe Messung an einem gerenderten Bild; der Kopfraum aus <paramref name="image"/>
        ''' (Nothing: ohne Kopfraum), auf die Groesse des Bildes umgerechnet.</summary>
        Public Shared Function MeasureRendered(rendered As SKBitmap, image As LinearDngImage, Optional region As SKRect? = Nothing) As Measurement
            Dim result As New Measurement With {.ClippedShare = Double.NaN, .ClippedHeadroomShare = Double.NaN, .Midtone = Double.NaN}
            Dim w = rendered.Width, h = rendered.Height
            If w <= 0 OrElse h <= 0 Then Return result
            Dim pixels = rendered.Pixels
            Dim histogram(255) As Long
            Dim clipped = 0L, headroom = 0L, headroomClipped = 0L
            ' Ohne Ausschnitt das ganze Bild, genau wie vorher.
            Dim x0 = 0, y0 = 0, x1 = w, y1 = h
            If region.HasValue Then
                x0 = Math.Max(0, CInt(Math.Floor(region.Value.Left * w))) : y0 = Math.Max(0, CInt(Math.Floor(region.Value.Top * h)))
                x1 = Math.Min(w, CInt(Math.Ceiling(region.Value.Right * w))) : y1 = Math.Min(h, CInt(Math.Ceiling(region.Value.Bottom * h)))
                If x1 - x0 < 1 OrElse y1 - y0 < 1 Then x0 = 0 : y0 = 0 : x1 = w : y1 = h
            End If
            For y = y0 To y1 - 1
                For x = x0 To x1 - 1
                    Dim c = pixels(y * w + x)
                    Dim top = Math.Max(c.Red, Math.Max(c.Green, c.Blue))
                    Dim isClipped = top >= 254
                    If isClipped Then clipped += 1
                    Dim luma = CInt(Math.Round(0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue))
                    histogram(Math.Max(0, Math.Min(255, luma))) += 1
                    If image IsNot Nothing AndAlso IsHeadroom(image, x, y, w, h) Then
                        headroom += 1
                        If isClipped Then headroomClipped += 1
                    End If
                Next
            Next
            Dim total = CLng(x1 - x0) * (y1 - y0)
            result.ClippedShare = clipped / CDbl(total)
            result.ClippedHeadroomShare = If(headroom = 0, Double.NaN, headroomClipped / CDbl(headroom))
            Dim half = total \ 2, seen = 0L
            For v = 0 To 255
                seen += histogram(v)
                If seen >= half Then
                    result.Midtone = v
                    Exit For
                End If
            Next
            Return result
        End Function

        ''' <summary>Liegt der Punkt des gerenderten Bildes im Kopfraum (ein Kanal ueber 1 an der
        ''' entsprechenden Stelle der DNG)?</summary>
        Private Shared Function IsHeadroom(image As LinearDngImage, x As Integer, y As Integer, w As Integer, h As Integer) As Boolean
            Dim sx = Math.Min(image.Width - 1, CInt((x + 0.5) * image.Width / w))
            Dim sy = Math.Min(image.Height - 1, CInt((y + 0.5) * image.Height / h))
            Dim o = (sy * image.Width + sx) * 3
            Return image.Pixels(o) > 1.0F OrElse image.Pixels(o + 1) > 1.0F OrElse image.Pixels(o + 2) > 1.0F
        End Function

    End Class

End Namespace
