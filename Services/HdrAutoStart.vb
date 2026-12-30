Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Automatik fuer das Startrezept eines HDR-Ergebnisses (Plan ZUSAMMENFUEGEN.md,
    ''' Fahrplan Punkt 1). Nur dafuer: der Knopf im Editor bleibt die Automatik des Editors, damit kein
    ''' bestehendes Bild anders aussieht.
    '''
    ''' Das Ergebnis soll aussehen wie die Bezugsaufnahme, nur mit den gewonnenen Lichtern und Tiefen. Von
    ''' der Automatik des Editors (ImageProcessor.ApplyAutoAdjustmentsTo) kommen deshalb nur Belichtung und
    ''' Tiefen. Weissabgleich, Kontrast, Weiss, Schwarz und Dynamik bleiben, wie sie sind: gemessen machte
    ''' die Farbton-Stufe der Automatik einen roten Fels roeter als die Bezugsaufnahme und eine graue Kueche violett,
    ''' und Kontrast und Weiss trieben die Lichter wieder ans Ende.
    '''
    ''' Danach, an der gerenderten DNG gemessen:
    ''' <list type="number">
    ''' <item>Die Belichtung ist die der Automatik, mindestens aber der Startwert, mit dem das Rezept
    ''' hereinkommt (<see cref="BaseExposure"/>): sonst oeffnete das HDR dunkler als seine Aufnahmen.</item>
    ''' <item>Ziel ist die DNG nur mit dieser Belichtung: das ist die Bezugsaufnahme in ihr, das
    ''' Zusammenfuegen trifft ihre Mitten.</item>
    ''' <item>Kopfraum sind die Punkte ueber dem Weiss der Bezugsaufnahme (Wert ueber 1 in einem Kanal).
    ''' Ohne Kopfraum bleibt es bei Belichtung und Tiefen.</item>
    ''' <item>Gesucht wird die Stellung von Lichtern und Belichtung mit den kleinsten Kosten: der mittlere
    ''' Abstand je Kanal zum Ziel in den Mitteltoenen (Helligkeit und Farbe in einem) plus
    ''' <see cref="ClippedCost"/> je Prozent des Kopfraums, das beschnitten bleibt. Erst die Lichter in
    ''' <see cref="HighlightSteps"/>, dann von der besten Stellung aus die Belichtung in Schritten von
    ''' <see cref="ExposureStep"/> in die Richtung, die hilft, dabei je die naechst staerkeren und
    ''' schwaecheren Lichter.</item>
    ''' <item>Zeigt das Ergebnis einen dunklen Raum neben hellen Fenstern, hebt <see cref="LiftDarkRoom"/> ihn
    ''' an und haelt die Lichter. Dort ist schon die Bezugsaufnahme zu dunkel, und die helleren
    ''' Aufnahmen der Reihe haben saubere Tiefen.</item>
    ''' </list></summary>
    Public NotInheritable Class HdrAutoStart

        Private Sub New()
        End Sub

        ''' <summary>Kosten je Prozent beschnittenem Kopfraum, in Stufen (8 Bit) mittlerer Abstand der
        ''' Mitteltoene zum Ziel.</summary>
        Public Const ClippedCost As Double = 0.5

        ''' <summary>Schritt der Belichtung (Reglerpunkte) und wie weit sie sich hoechstens von
        ''' <see cref="BaseExposure"/> entfernt.</summary>
        Public Const ExposureStep As Single = 5.0F
        Public Const MaxExposureOffset As Single = 15.0F

        ''' <summary>Die probierten Stellungen der Lichter.</summary>
        Public Shared ReadOnly HighlightSteps As Single() = {0.0F, -25.0F, -50.0F, -75.0F, -100.0F}

        ''' <summary>In den Mitteltoenen zaehlen die Punkte, deren Helligkeit im Ziel mindestens
        ''' <see cref="MidtoneLow"/> und deren hellster Kanal hoechstens <see cref="MidtoneHigh"/> ist.</summary>
        Public Const MidtoneLow As Integer = 20
        Public Const MidtoneHigh As Integer = 200

        ''' <summary>Wann ein dunkler Raum angehoben wird: jeder der drei Werte laeuft von 0 am ersten bis 1 am
        ''' zweiten Ende, die Staerke ist ihr Produkt (<see cref="DarkRoomStrength"/>). Anteil der Punkte unter
        ''' <see cref="DarkLevel"/> im Startbild; Blenden zwischen der dunklen Flaeche und den Lichtern; Blenden
        ''' zwischen dunkelster und hellster Aufnahme.</summary>
        Public Const DarkShareFrom As Double = 0.15
        Public Const DarkShareFull As Double = 0.3
        Public Const DarkContrastFrom As Double = 6.5
        Public Const DarkContrastFull As Double = 7.5
        Public Const SeriesStopsFrom As Double = 2.0
        Public Const SeriesStopsFull As Double = 3.5

        ''' <summary>Unter dieser Helligkeit gilt ein Punkt des Startbilds als dunkel, unter
        ''' <see cref="DarkAreaLevel"/> gehoert er zur dunklen Flaeche.</summary>
        Public Const DarkLevel As Integer = 20
        Public Const DarkAreaLevel As Integer = 40

        ''' <summary>Wie weit das Anheben bei voller Staerke geht: Punkte Belichtung und Anteil des Weges der Tiefen
        ''' bis 100. Weiter gehoben entstehen Saeume an den Fenstern.</summary>
        Public Const DarkRoomExposure As Double = 21.0
        Public Const DarkRoomShadows As Double = 0.7

        ''' <summary>So weit darf die Belichtung dabei ausweichen, wenn Lichter abgeschnitten wuerden.</summary>
        Private Shared ReadOnly DarkRoomDetours As Single() = {0.0F, 4.0F, -4.0F, 8.0F, -8.0F, 12.0F, -12.0F}
        Private Const DetourCost As Double = 0.4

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

        ''' <summary>Das Startrezept: Belichtung (<see cref="BaseExposure"/>) und Tiefen der Automatik des Editors, dann Lichter und
        ''' Belichtung nach dem Kopfraum der DNG (<paramref name="image"/>, die geschriebenen Werte), siehe
        ''' Kopf der Klasse. Alles andere in <paramref name="adj"/> bleibt; eigene Tiefen und staerkere
        ''' eigene Lichter eines Rezepts der Bezugsaufnahme auch, samt ihren Fassungen
        ''' (<see cref="SetLight"/>). Mit <paramref name="region"/> (Anteile 0
        ''' bis 1) misst alles nur in diesem Ausschnitt, dem gemeinsamen Bereich, wenn das Ergebnis darauf
        ''' zugeschnitten oeffnet: der Rand, den nicht alle Aufnahmen decken, gehoert dann nicht zum
        ''' Bild. <paramref name="seriesStops"/> sind die Blenden zwischen der dunkelsten und der hellsten
        ''' Aufnahme; ohne sie wird kein dunkler Raum angehoben.</summary>
        Public Shared Sub ApplyTo(adj As ImageAdjustments, dngPath As String, image As LinearDngImage, Optional region As SKRect? = Nothing,
                                  Optional seriesStops As Double = 0.0)
            If adj Is Nothing OrElse String.IsNullOrWhiteSpace(dngPath) Then Return
            Dim own = adj.Clone()
            Dim editor = adj.Clone()
            ' Gemessen wird die DNG ohne Belichtung und mit dem Knie ab Werk, auch wenn das Rezept schon
            ' Belichtung oder Lichter traegt: beide setzt erst diese Klasse.
            editor.Exposure = 0.0F
            editor.Highlights = 0.0F
            Dim measured = ImageProcessor.ApplyAutoAdjustmentsTo(editor, dngPath, region)
            ' Ohne Messung bleibt die Belichtung des Startrezepts.
            Dim baseLevel = If(measured, BaseExposure(own.Exposure, editor.Exposure), adj.Exposure)
            Dim shadowsLift = If(own.ShadowsLevel = 0.0F, editor.ShadowsLevel, own.ShadowsLevel)
            SetLight(adj, own, baseLevel, own.Highlights, own.ShadowsLevel)
            ' LibRaw laeuft fuer alle Stellungen nur einmal.
            Using halfSizeData = RawDecodeService.KeepHalfSizeData(dngPath), target = Render(adj, dngPath)
                SetLight(adj, own, baseLevel, own.Highlights, shadowsLift)
                If target Is Nothing OrElse image?.Pixels Is Nothing Then Return
                If Double.IsNaN(MeasureRendered(target, image, region).ClippedHeadroomShare) Then
                    LiftDarkRoom(adj, own, dngPath, image, region, seriesStops)
                    Return
                End If

                Dim costs As New Dictionary(Of (Exposure As Single, Highlights As Single), Double)()
                Dim costOf = Function(offset As Single, highlights As Single) As Double
                                 Dim known As Double
                                 If costs.TryGetValue((offset, highlights), known) Then Return known
                                 SetLight(adj, own, baseLevel + offset, highlights, shadowsLift)
                                 Dim cost = Double.MaxValue
                                 Using rendered = Render(adj, dngPath)
                                     If rendered IsNot Nothing Then
                                         cost = MidtoneDistance(rendered, target, region) +
                                                ClippedCost * 100.0 * MeasureRendered(rendered, image, region).ClippedHeadroomShare
                                     End If
                                 End Using
                                 If Double.IsNaN(cost) Then cost = Double.MaxValue
                                 costs((offset, highlights)) = cost
                                 Return cost
                             End Function
                ' Staerkere eigene Lichter bleiben die Untergrenze.
                Dim steps = HighlightSteps.Select(Function(h) Math.Min(h, own.Highlights)).Distinct().ToArray()
                Dim bestStep = 0
                For i = 1 To steps.Length - 1
                    If costOf(0.0F, steps(i)) < costOf(0.0F, steps(bestStep)) Then bestStep = i
                Next
                Dim bestOffset = 0.0F
                Dim best = costOf(0.0F, steps(bestStep))
                For Each direction In {-ExposureStep, ExposureStep}
                    Dim offset = direction
                    Dim improved = False
                    Do While Math.Abs(offset) <= MaxExposureOffset
                        Dim nextStep = -1
                        Dim nextCost = best
                        For i = Math.Max(0, bestStep - 1) To Math.Min(steps.Length - 1, bestStep + 1)
                            Dim cost = costOf(offset, steps(i))
                            If cost < nextCost Then nextCost = cost : nextStep = i
                        Next
                        If nextStep < 0 Then Exit Do
                        best = nextCost : bestStep = nextStep : bestOffset = offset
                        improved = True
                        offset += direction
                    Loop
                    If improved Then Exit For
                Next
                SetLight(adj, own, baseLevel + bestOffset, steps(bestStep), shadowsLift)
                LiftDarkRoom(adj, own, dngPath, image, region, seriesStops)
            End Using
        End Sub

        ''' <summary>Hebt einen dunklen Raum neben hellen Fenstern an: Lichter schon bei kleiner Staerke voll zurueck,
        ''' Belichtung und Tiefen nach der Staerke (<see cref="DarkRoomStrength"/>). Die Belichtung weicht aus, wo
        ''' sonst Lichter abgeschnitten wuerden. Hat das Rezept der Bezugsaufnahme eigene Tiefen, bleibt alles, wie
        ''' es ist: dann ist ueber die dunklen Stellen schon entschieden.</summary>
        Private Shared Sub LiftDarkRoom(adj As ImageAdjustments, own As ImageAdjustments, dngPath As String, image As LinearDngImage,
                                        region As SKRect?, seriesStops As Double)
            If own.ShadowsLevel <> 0.0F OrElse Not (seriesStops > SeriesStopsFrom) Then Return
            Dim strength As Double
            Using current = Render(adj, dngPath)
                If current Is Nothing Then Return
                strength = DarkRoomStrength(current, image, seriesStops, region)
            End Using
            If Not (strength > 0.0) Then Return
            Dim startExposure = adj.Exposure, startHighlights = adj.Highlights, startShadows = adj.ShadowsLevel
            Dim highlights = CSng(Math.Round(startHighlights + (-100.0 - startHighlights) * Math.Min(1.0, 4.0 * strength)))
            Dim shadowsLevel = CSng(Math.Round(startShadows + (100.0 - startShadows) * strength * DarkRoomShadows))
            Dim lift = CSng(Math.Round(DarkRoomExposure * strength))
            Dim bestExposure = startExposure
            Dim best = Double.MaxValue
            For Each detour In DarkRoomDetours
                Dim exposure = startExposure + Math.Max(0.0F, lift + detour)
                SetLight(adj, own, exposure, highlights, shadowsLevel)
                Using rendered = Render(adj, dngPath)
                    If rendered Is Nothing Then Continue For
                    Dim share = MeasureRendered(rendered, image, region).ClippedHeadroomShare
                    Dim cost = DetourCost * Math.Abs(detour) + If(Double.IsNaN(share), 0.0, ClippedCost * 100.0 * share)
                    If cost < best Then best = cost : bestExposure = exposure
                End Using
            Next
            If best = Double.MaxValue Then
                SetLight(adj, own, startExposure, startHighlights, startShadows)
            Else
                SetLight(adj, own, bestExposure, highlights, shadowsLevel)
            End If
        End Sub

        ''' <summary>Wie sehr das Startbild ein dunkler Raum neben hellen Fenstern ist, 0 bis 1. Drei Bedingungen,
        ''' jede mit weichem Anlauf: viel Dunkles in <paramref name="rendered"/>, grosser Abstand der dunklen Flaeche
        ''' zu den Lichtern in <paramref name="image"/> (sonst ist es eine dunkle Szene, die dunkel bleiben soll), und
        ''' eine Reihe, die weit genug reicht (sonst sind die Tiefen nicht sauberer als in einer Aufnahme).</summary>
        Friend Shared Function DarkRoomStrength(rendered As SKBitmap, image As LinearDngImage, seriesStops As Double, Optional region As SKRect? = Nothing) As Double
            If rendered Is Nothing OrElse image?.Pixels Is Nothing Then Return 0.0
            Dim part = MeasuredPart(rendered.Width, rendered.Height, region)
            Dim pixels = rendered.Pixels
            Dim dark = 0L, area = 0L
            For y = part.Top To part.Bottom - 1
                For x = part.Left To part.Right - 1
                    Dim c = pixels(y * rendered.Width + x)
                    Dim luma = 0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue
                    If luma < DarkLevel Then dark += 1
                    If luma < DarkAreaLevel Then area += 1
                Next
            Next
            Dim total = CDbl(part.Width) * part.Height
            Dim strength = Ramp(dark / total, DarkShareFrom, DarkShareFull) * Ramp(seriesStops, SeriesStopsFrom, SeriesStopsFull)
            If strength <= 0.0 Then Return 0.0
            Return strength * Ramp(DarkAreaContrast(image, area / total, region), DarkContrastFrom, DarkContrastFull)
        End Function

        ''' <summary>Blenden zwischen der Mitte der dunklen Flaeche (den dunkelsten <paramref name="areaShare"/> der
        ''' Punkte) und dem Wert, unter dem 99 Prozent liegen, an einer Auswahl der Punkte der DNG.</summary>
        Private Shared Function DarkAreaContrast(image As LinearDngImage, areaShare As Double, region As SKRect?) As Double
            Dim part = MeasuredPart(image.Width, image.Height, region)
            Dim count = CLng(part.Width) * part.Height
            Dim stride = Math.Max(37L, count \ 200000L)
            ' Kein Teiler der Breite, sonst kaemen alle Punkte aus denselben Spalten.
            Do While part.Width Mod stride = 0
                stride += 1
            Loop
            Dim values As New List(Of Single)()
            For n = 0L To count - 1 Step stride
                Dim o = (CLng(part.Top + CInt(n \ part.Width)) * image.Width + part.Left + n Mod part.Width) * 3
                values.Add(0.25F * image.Pixels(CInt(o)) + 0.5F * image.Pixels(CInt(o + 1)) + 0.25F * image.Pixels(CInt(o + 2)))
            Next
            If values.Count < 100 Then Return 0.0
            values.Sort()
            Dim bright = values(CInt(Math.Floor(values.Count * 0.99)))
            Dim darkMedian = values(CInt(Math.Floor(values.Count * areaShare / 2.0)))
            Return Math.Log(Math.Max(0.000001, bright) / Math.Max(0.000001, darkMedian), 2.0)
        End Function

        Private Shared Function Ramp(value As Double, from As Double, full As Double) As Double
            Return Math.Max(0.0, Math.Min(1.0, (value - from) / (full - from)))
        End Function

        ''' <summary>Die Belichtung, von der die Suche ausgeht. <paramref name="fileStart"/> ist der Startwert,
        ''' den der Editor der Datei gibt (ImageAdjustments.ForUneditedRaw, im Startrezept schon enthalten),
        ''' <paramref name="measured"/> der Wert der Automatik, gezaehlt ab Belichtung 0. Hellt die Automatik
        ''' auf, gilt der hoehere von beiden; dunkelt sie ab, dann vom Startwert der Datei aus. Mit einem
        ''' Startwert von 0 oder darunter gilt allein die Automatik.</summary>
        Friend Shared Function BaseExposure(fileStart As Single, measured As Single) As Single
            If fileStart <= 0.0F Then Return measured
            Return If(measured >= 0.0F, Math.Max(measured, fileStart), fileStart + measured)
        End Function

        ''' <summary>Setzt Belichtung, Lichter und Tiefen samt ihren Fassungen nach derselben Regel wie die
        ''' Automatik des Editors (ImageAdjustments.AdoptToneVersions): was in <paramref name="own"/>, dem
        ''' Rezept der Bezugsaufnahme, schon wirkte, behaelt seine Fassung, was neu dazukommt, traegt die
        ''' aktuelle.</summary>
        Private Shared Sub SetLight(adj As ImageAdjustments, own As ImageAdjustments, exposure As Single, highlights As Single, shadowsLevel As Single)
            adj.Exposure = exposure
            adj.Highlights = highlights
            adj.ShadowsLevel = shadowsLevel
            adj.AdoptToneVersions(own)
        End Sub

        Private Shared Function Render(adj As ImageAdjustments, dngPath As String) As SKBitmap
            Return ImageProcessor.RenderPreviewBitmap(dngPath, adj, MeasureLongSide, preferReducedRawDecode:=True)
        End Function

        ''' <summary>Mittlerer Abstand je Kanal (Stufen von 8 Bit) zwischen zwei gleich grossen Bildern ueber
        ''' die Mitteltoene von <paramref name="target"/> (<see cref="MidtoneLow"/> bis
        ''' <see cref="MidtoneHigh"/>); 0 ohne Mitteltoene.</summary>
        Public Shared Function MidtoneDistance(rendered As SKBitmap, target As SKBitmap, Optional region As SKRect? = Nothing) As Double
            If rendered.Width <> target.Width OrElse rendered.Height <> target.Height Then Return Double.NaN
            Dim w = target.Width
            Dim part = MeasuredPart(w, target.Height, region)
            Dim a = rendered.Pixels, b = target.Pixels
            Dim sum = 0L, count = 0L
            For y = part.Top To part.Bottom - 1
                For x = part.Left To part.Right - 1
                    Dim t = b(y * w + x)
                    If Math.Max(t.Red, Math.Max(t.Green, t.Blue)) > MidtoneHigh Then Continue For
                    If 0.2126 * t.Red + 0.7152 * t.Green + 0.0722 * t.Blue < MidtoneLow Then Continue For
                    Dim c = a(y * w + x)
                    sum += Math.Abs(CInt(c.Red) - t.Red) + Math.Abs(CInt(c.Green) - t.Green) + Math.Abs(CInt(c.Blue) - t.Blue)
                    count += 3
                Next
            Next
            Return If(count = 0, 0.0, sum / CDbl(count))
        End Function

        ''' <summary>Der gemessene Ausschnitt in Punkten, ohne oder bei leerem Bereich das ganze Bild.</summary>
        Private Shared Function MeasuredPart(w As Integer, h As Integer, region As SKRect?) As SKRectI
            If Not region.HasValue Then Return New SKRectI(0, 0, w, h)
            Dim x0 = Math.Max(0, CInt(Math.Floor(region.Value.Left * w))), y0 = Math.Max(0, CInt(Math.Floor(region.Value.Top * h)))
            Dim x1 = Math.Min(w, CInt(Math.Ceiling(region.Value.Right * w))), y1 = Math.Min(h, CInt(Math.Ceiling(region.Value.Bottom * h)))
            If x1 - x0 < 1 OrElse y1 - y0 < 1 Then Return New SKRectI(0, 0, w, h)
            Return New SKRectI(x0, y0, x1, y1)
        End Function

        ''' <summary>Rendert die DNG mit der Einstellung klein und misst Beschnitt, Beschnitt im Kopfraum
        ''' und Mitteltoene.</summary>
        Public Shared Function Measure(adj As ImageAdjustments, dngPath As String, image As LinearDngImage, Optional region As SKRect? = Nothing) As Measurement
            Dim result As New Measurement With {.ClippedShare = Double.NaN, .ClippedHeadroomShare = Double.NaN, .Midtone = Double.NaN}
            Using rendered = Render(adj, dngPath)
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
            Dim part = MeasuredPart(w, h, region)
            Dim x0 = part.Left, y0 = part.Top, x1 = part.Right, y1 = part.Bottom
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
