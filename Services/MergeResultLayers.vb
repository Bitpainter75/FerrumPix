Imports System
Imports System.Collections.Generic
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Ein frueheres Ergebnis der Arbeitsflaeche als Pinselquelle (Plan ZUSAMMENFUEGEN.md,
    ''' Fahrplan Punkt 5): seine Maske, und wie es fuer den Lauf zu lesen ist.</summary>
    Public NotInheritable Class MergeResultLayer
        ''' <summary>Fuer Meldungen, etwa "Zwischenstand 2".</summary>
        Public Property Label As String = ""
        ''' <summary>Die Maske in Anteilen der Flaeche, mit Wirkung und Staerke.</summary>
        Public Property Mask As MergeShotMask
        ''' <summary>Liefert das fruehere Ergebnis in den Einheiten des Laufs und genau in dessen Groesse
        ''' (Breite, Hoehe); Nothing, wenn es nicht passt; wirft, wenn die Datei fehlt oder nicht lesbar ist.
        ''' Gerufen auf dem Faden des Laufs.</summary>
        Public Property Load As Func(Of Integer, Integer, LinearDngImage)
    End Class

    ''' <summary>
    ''' Malt fruehere Ergebnisse in das eben gemischte Bild, bevor es geschrieben wird. Ein frueheres
    ''' Ergebnis passt Punkt fuer Punkt, wenn es mit derselben Bezugsaufnahme entstand: beide Kerne legen
    ''' das Ergebnis auf die unveraenderte Bezugsaufnahme, in deren Helligkeit. Die Arbeitsflaeche bietet
    ''' deshalb nur solche Zwischenstaende an; hier wird noch Groesse und Objektivkorrektur verglichen.
    '''
    ''' Die Wirkungen wie bei den Masken je Aufnahme, nur gegen das neue Ergebnis statt gegen die
    ''' Bezugsaufnahme: bevorzugen mischt die Quelle mit der Maske ueber das Ergebnis; Aufhellen und
    ''' Abdunkeln nur, wo die Quelle heller bzw. dunkler ist (Summe der Kanaele, weich bis
    ''' <see cref="MergeShotMask.LightenRatioFull"/>, also ohne Wechsel des Farbtons); Detail nimmt nur die
    ''' feinen Anteile der Quelle, die groben aus dem Ergebnis (Ziel = Tiefpass(Ergebnis) + Quelle -
    ''' Tiefpass(Quelle), der Tiefpass ist die Gauss-Stufe nach den <see cref="MergeShotMask.DetailLevels"/>
    ''' feinsten Stufen der Pyramide, wieder vergroessert, wie bei den Aufnahmen). Meiden hat bei einem
    ''' frueheren Ergebnis keinen Sinn und wirkt nicht.
    '''
    ''' Gemischt wird linear je Punkt; die Maske ist weich (Haerte und Kante des Pinsels), eine Naht
    ''' entsteht deshalb nur, wo sich die beiden Ergebnisse selbst unterscheiden. Bitgleich ueber die
    ''' Fadenzahl, jeder Punkt rechnet fuer sich.
    ''' </summary>
    Public NotInheritable Class MergeResultLayers

        Private Sub New()
        End Sub

        ''' <summary>Wendet die Quellen der Reihe nach an (eine spaetere ueber einer frueheren) und gibt die
        ''' Namen derer zurueck, die nicht passten und deshalb ausgelassen wurden. Mit
        ''' <paramref name="originMap"/> (gleiche Masse wie das Bild) vermerkt die Karte vor dem Malen, wo
        ''' eine Quelle mindestens zur Haelfte wirkt (<see cref="MergeOriginMap.MarkPainted"/>). Wirft
        ''' <see cref="MergeResultLayer.Load"/>, ist die Quelle nicht lesbar: sie kommt in
        ''' <paramref name="unreadable"/> (ohne diese Liste zu den ausgelassenen) und ins Protokoll.</summary>
        Public Shared Function Apply(image As LinearDngImage, layers As IReadOnlyList(Of MergeResultLayer),
                                     Optional cancellation As CancellationToken = Nothing,
                                     Optional originMap As MergeOriginMap = Nothing,
                                     Optional unreadable As List(Of String) = Nothing) As List(Of String)
            Dim skipped As New List(Of String)()
            If image Is Nothing OrElse image.Pixels Is Nothing OrElse layers Is Nothing Then Return skipped
            Dim parallel As New ParallelOptions With {.CancellationToken = cancellation}
            For Each layer In layers
                cancellation.ThrowIfCancellationRequested()
                Dim mask = layer?.Mask
                If mask Is Nothing OrElse mask.IsEmpty() OrElse mask.Effect = MergeMaskEffect.Avoid Then Continue For
                Dim source As LinearDngImage = Nothing
                Try
                    source = If(layer.Load Is Nothing, Nothing, layer.Load(image.Width, image.Height))
                Catch ex As Exception When Not TypeOf ex Is OperationCanceledException
                    ' Nicht lesbar ist ein Fehler, kein Nichtpassen: eigens gemeldet und protokolliert.
                    DiagnosticLogService.LogAlways("MergeResultLayers", $"{layer.Label}: Pinselquelle nicht lesbar ({ex.GetType().Name}: {ex.Message})")
                    If unreadable IsNot Nothing Then unreadable.Add(layer.Label) Else skipped.Add(layer.Label)
                    Continue For
                End Try
                If source Is Nothing OrElse source.Pixels Is Nothing OrElse source.Width <> image.Width OrElse
                   source.Height <> image.Height OrElse source.LensCorrected <> image.LensCorrected Then
                    skipped.Add(layer.Label)
                    Continue For
                End If
                If originMap IsNot Nothing AndAlso originMap.SourceWidth = image.Width AndAlso originMap.SourceHeight = image.Height Then
                    Dim result = image.Pixels, pixels = source.Pixels, w = image.Width, h = image.Height
                    originMap.MarkPainted(Function(x, y) AmountAt(result, pixels, w, h, x, y, mask))
                End If
                Paint(image.Pixels, source.Pixels, image.Width, image.Height, mask, parallel)
            Next
            Return skipped
        End Function

        ''' <summary>Mischt <paramref name="source"/> nach der Maske in <paramref name="result"/> (beide RGB,
        ''' gleiche Masse, gleiche Einheit).</summary>
        Friend Shared Sub Paint(result As Single(), source As Single(), width As Integer, height As Integer,
                                mask As MergeShotMask, parallel As ParallelOptions)
            Dim target = If(mask.Effect = MergeMaskEffect.Detail, DetailTarget(result, source, width, height, parallel), source)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim amount = AmountAt(result, source, width, height, x, y, mask)
                        If amount <= 0 Then Continue For
                        Dim o = (y * width + x) * 3
                        For c = 0 To 2
                            result(o + c) = CSng(result(o + c) + amount * (target(o + c) - result(o + c)))
                        Next
                    Next
                End Sub)
        End Sub

        ''' <summary>Der Anteil der Quelle am Punkt (x, y): die Maske, bei Aufhellen und Abdunkeln weich nach
        ''' dem Verhaeltnis der Summen der Kanaele von Quelle und Ergebnis (vor dem Malen).</summary>
        Friend Shared Function AmountAt(result As Single(), source As Single(), width As Integer, height As Integer,
                                        x As Integer, y As Integer, mask As MergeShotMask) As Double
            Dim amount = mask.AmountAt((x + 0.5) / width, (y + 0.5) / height)
            If amount <= 0 Then Return 0.0
            Dim lighten = mask.Effect = MergeMaskEffect.Lighten
            If Not lighten AndAlso mask.Effect <> MergeMaskEffect.Darken Then Return amount
            Dim o = (y * width + x) * 3
            Dim own = CDbl(result(o)) + result(o + 1) + result(o + 2)
            Dim other = CDbl(source(o)) + source(o + 1) + source(o + 2)
            Dim ratio = If(lighten, other / Math.Max(own, 0.000000001), own / Math.Max(other, 0.000000001))
            Dim t = Math.Max(0.0, Math.Min(1.0, (ratio - 1.0) / (MergeShotMask.LightenRatioFull - 1.0)))
            Return amount * (t * t * (3.0 - 2.0 * t))
        End Function

        ''' <summary>Tiefpass(Ergebnis) + Quelle - Tiefpass(Quelle): die feinen Anteile der Quelle auf den
        ''' groben des Ergebnisses. Werte unter null werden null (lineares Licht).</summary>
        Private Shared Function DetailTarget(result As Single(), source As Single(), width As Integer, height As Integer,
                                             parallel As ParallelOptions) As Single()
            Dim lowResult = LowPass(result, width, height, parallel)
            Dim lowSource = LowPass(source, width, height, parallel)
            Dim target(result.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim start = y * width * 3
                    For i = start To start + width * 3 - 1
                        target(i) = Math.Max(0.0F, lowResult(i) + source(i) - lowSource(i))
                    Next
                End Sub)
            Return target
        End Function

        ''' <summary>Die Gauss-Stufe nach den feinsten <see cref="MergeShotMask.DetailLevels"/> Stufen, wieder
        ''' auf volle Groesse gebracht (ImagePyramid, wie die Mischung).</summary>
        Friend Shared Function LowPass(values As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            ' Kleinste Stufe mindestens 2 Punkte (mit 1 endet LevelCount nie: (1+1)\2 bleibt 1).
            Dim levels = Math.Min(MergeShotMask.DetailLevels + 1, ImagePyramid.LevelCount(width, height, 2))
            Dim gauss = ImagePyramid.Gaussian(New PyramidLevel With {.Width = width, .Height = height, .Channels = 3, .Values = values},
                                              levels, parallel)
            Dim current = gauss(levels - 1)
            For i = levels - 2 To 0 Step -1
                current = ImagePyramid.Expand(current, gauss(i).Width, gauss(i).Height, parallel)
            Next
            Return current.Values
        End Function

    End Class

End Namespace
