Imports System
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Was eine Maske je Aufnahme bewirkt (Plan ZUSAMMENFUEGEN.md, Stufe V4).</summary>
    Public Enum MergeMaskEffect
        ''' <summary>Die Aufnahme setzt sich in der Maske durch.</summary>
        Prefer = 0
        ''' <summary>Die Aufnahme bleibt in der Maske draussen.</summary>
        Avoid = 1
        ''' <summary>Nur die feinen Anteile der Aufnahme setzen sich durch, die groben kommen aus der
        ''' Mischung (Schaerfe holen ohne Flecken anderer Helligkeit). Nur beim Fokusstapel; bei HDR
        ''' wirkt sie wie <see cref="Prefer"/>.</summary>
        Detail = 2
        ''' <summary>Wie bevorzugen, aber nur, wo die Aufnahme heller ist als die Bezugsaufnahme (Summe
        ''' der Kanaele); gegen dunkle Saeume und Geister, die nur dunkel stoeren.</summary>
        Lighten = 3
        ''' <summary>Wie bevorzugen, aber nur, wo die Aufnahme dunkler ist als die Bezugsaufnahme; gegen
        ''' helle Saeume.</summary>
        Darken = 4
    End Enum

    ''' <summary>Das zweite Mischverfahren des Fokusstapels neben der Pyramide.</summary>
    Public Enum FocusBlendMethod
        ''' <summary>Gewichte je Stufe einer Laplace-Pyramide (ab Werk): weiche Uebergaenge.</summary>
        Pyramid = 0
        ''' <summary>Je Stelle genau eine Aufnahme, die mit dem hoechsten geglaetteten Schaerfegewicht;
        ''' saubere Herkunft, harte Grenzen.</summary>
        OneShotPerArea = 1
    End Enum

    ''' <summary>Eine Maske je Aufnahme: ein Raster mit Werten 0 bis 1, das die Flaeche des Ergebnisses
    ''' (also der Bezugsaufnahme) in Anteilen deckt, dazu Wirkung und Staerke. In Anteilen, damit
    ''' dieselbe Maske fuer den vollen Lauf und die verkleinerte Vorschau gilt.
    '''
    ''' Wirkung im Rechenkern: beim Fokusstapel auf JEDER Stufe der Pyramide (Detail nur auf den
    ''' feinen), als Mischung im Logarithmus des Gewichts zur groessten bzw. kleinsten Stufe hin, damit
    ''' ein weicher Rand weich bleibt; bei HDR als Faktor auf das Gewicht der Aufnahme. Bitgleich ueber
    ''' die Fadenzahl, jede Stelle rechnet fuer sich.</summary>
    Public NotInheritable Class MergeShotMask

        ''' <summary>So viele der feinsten Stufen nimmt die Wirkung Detail.</summary>
        Public Const DetailLevels As Integer = 3

        ''' <summary>Bei HDR: Faktor auf das Gewicht bei voller Maske und Staerke, e hoch diesem Wert.</summary>
        Public Const HdrPreferExponent As Double = 30.0

        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Werte 0 bis 1, Zeile fuer Zeile.</summary>
        Public Property Values As Single()
        Public Property Effect As MergeMaskEffect = MergeMaskEffect.Prefer
        ''' <summary>0 bis 1.</summary>
        Public Property Strength As Double = 1.0

        Public Function IsEmpty() As Boolean
            If Values Is Nothing OrElse Width <= 0 OrElse Height <= 0 OrElse Strength <= 0 Then Return True
            For Each v In Values
                If v > 0 Then Return False
            Next
            Return True
        End Function

        ''' <summary>Der Wert an der Stelle (Anteile 0 bis 1), bilinear zwischen den Rastermitten.</summary>
        Public Function ValueAt(u As Double, v As Double) As Double
            If Values Is Nothing OrElse Width <= 0 OrElse Height <= 0 Then Return 0.0
            Dim fx = Math.Max(0.0, Math.Min(Width - 1.0, u * Width - 0.5))
            Dim fy = Math.Max(0.0, Math.Min(Height - 1.0, v * Height - 0.5))
            Dim x0 = CInt(Math.Floor(fx)), y0 = CInt(Math.Floor(fy))
            Dim x1 = Math.Min(Width - 1, x0 + 1), y1 = Math.Min(Height - 1, y0 + 1)
            Dim tx = fx - x0, ty = fy - y0
            Dim top = Values(y0 * Width + x0) * (1 - tx) + Values(y0 * Width + x1) * tx
            Dim bottom = Values(y1 * Width + x0) * (1 - tx) + Values(y1 * Width + x1) * tx
            Return top * (1 - ty) + bottom * ty
        End Function

        ''' <summary>Die Wirkung an einer Stelle: Maske mal Staerke, 0 bis 1.</summary>
        Public Function AmountAt(u As Double, v As Double) As Double
            Return Math.Max(0.0, Math.Min(1.0, ValueAt(u, v) * Strength))
        End Function

        ''' <summary>Bei HDR der Faktor auf das Gewicht der Aufnahme an Punkt (x, y) eines Bildes von
        ''' <paramref name="width"/> mal <paramref name="height"/>: bevorzugen bis e^30, meiden bis fast
        ''' null (nie ganz, damit eine Stelle, die nur diese Aufnahme deckt, nicht leer bleibt).</summary>
        Public Function HdrGainAt(x As Integer, y As Integer, width As Integer, height As Integer) As Single
            Dim amount = AmountAt((x + 0.5) / width, (y + 0.5) / height)
            If amount <= 0 Then Return 1.0F
            If Effect = MergeMaskEffect.Avoid Then Return CSng(Math.Max(0.000000001, 1.0 - amount))
            Return CSng(Math.Exp(HdrPreferExponent * amount))
        End Function

        ''' <summary>Beim Fokusstapel: rechnet die Gewichte einer Stufe zur Grenze hin, im Logarithmus
        ''' gemischt mit dem Anteil der Maske (bevorzugen zu +<paramref name="maxLog"/>, meiden zu
        ''' -<paramref name="maxLog"/>). Ein Gewicht 0 (die Aufnahme deckt die Stelle nicht) bleibt 0.</summary>
        Public Sub ApplyToLevel(level As Single(), levelWidth As Integer, levelHeight As Integer, maxLog As Double, parallel As ParallelOptions)
            If level Is Nothing OrElse levelWidth <= 0 OrElse levelHeight <= 0 Then Return
            Dim target = If(Effect = MergeMaskEffect.Avoid, -maxLog, maxLog)
            System.Threading.Tasks.Parallel.For(0, levelHeight, parallel,
                Sub(y)
                    For x = 0 To levelWidth - 1
                        Dim p = y * levelWidth + x
                        Dim w = level(p)
                        If Not (w > 0.0F) Then Continue For
                        Dim amount = AmountAt((x + 0.5) / levelWidth, (y + 0.5) / levelHeight)
                        If amount <= 0 Then Continue For
                        Dim logW = Math.Log(w)
                        level(p) = CSng(Math.Exp((1.0 - amount) * logW + amount * target))
                    Next
                End Sub)
        End Sub

        ''' <summary>Ab diesem Verhaeltnis heller bzw. dunkler wirkt Aufhellen bzw. Abdunkeln voll; darunter
        ''' laeuft es weich aus, damit Rauschen an gleich hellen Stellen nicht flackert.</summary>
        Public Const LightenRatioFull As Double = 1.05

        ''' <summary>Die Maske fuer genau diese Aufnahme: bei Aufhellen und Abdunkeln eine Abschrift mit der
        ''' Wirkung bevorzugen, deren Werte nur bleiben, wo die Aufnahme (mal <paramref name="frameScale"/>,
        ''' an der Stelle x+<paramref name="shiftX"/>, y+<paramref name="shiftY"/> abgelesen) heller bzw.
        ''' dunkler ist als die Bezugsaufnahme, gemittelt ueber die Flaeche jeder Zelle; sonst die Maske
        ''' selbst. Beide Bilder als RGB in derselben Einheit.</summary>
        Public Shared Function ForFrame(mask As MergeShotMask, framePixels As Single(), referencePixels As Single(),
                                        width As Integer, height As Integer, frameScale As Double,
                                        Optional shiftX As Integer = 0, Optional shiftY As Integer = 0) As MergeShotMask
            If mask Is Nothing Then Return Nothing
            If mask.Effect <> MergeMaskEffect.Lighten AndAlso mask.Effect <> MergeMaskEffect.Darken Then Return mask
            Dim result = mask.Snapshot()
            result.Effect = MergeMaskEffect.Prefer
            If framePixels Is Nothing OrElse referencePixels Is Nothing Then
                Array.Clear(result.Values, 0, result.Values.Length)
                Return result
            End If
            Dim lighten = mask.Effect = MergeMaskEffect.Lighten
            Dim mw = mask.Width, mh = mask.Height
            System.Threading.Tasks.Parallel.For(0, mh,
                Sub(cy)
                    Dim y0 = CInt(CLng(cy) * height \ mh), y1 = Math.Max(y0 + 1, CInt(CLng(cy + 1) * height \ mh))
                    For cx = 0 To mw - 1
                        Dim c = cy * mw + cx
                        If result.Values(c) <= 0 Then Continue For
                        Dim x0 = CInt(CLng(cx) * width \ mw), x1 = Math.Max(x0 + 1, CInt(CLng(cx + 1) * width \ mw))
                        Dim frameSum = 0.0, refSum = 0.0
                        For y = y0 To Math.Min(height, y1) - 1
                            Dim sy = Math.Max(0, Math.Min(height - 1, y + shiftY))
                            For x = x0 To Math.Min(width, x1) - 1
                                Dim sx = Math.Max(0, Math.Min(width - 1, x + shiftX))
                                Dim fo = (sy * width + sx) * 3, ro = (y * width + x) * 3
                                frameSum += framePixels(fo) + framePixels(fo + 1) + framePixels(fo + 2)
                                refSum += referencePixels(ro) + referencePixels(ro + 1) + referencePixels(ro + 2)
                            Next
                        Next
                        frameSum *= frameScale
                        Dim ratio = If(lighten, frameSum / Math.Max(refSum, 0.000000001), refSum / Math.Max(frameSum, 0.000000001))
                        Dim t = Math.Max(0.0, Math.Min(1.0, (ratio - 1.0) / (LightenRatioFull - 1.0)))
                        result.Values(c) = CSng(result.Values(c) * t * t * (3.0 - 2.0 * t))
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Eine eigene Kopie der Werte (die Ansicht malt weiter, waehrend ein Lauf rechnet).</summary>
        Public Function Snapshot() As MergeShotMask
            Return New MergeShotMask With {.Width = Width, .Height = Height, .Values = CType(Values?.Clone(), Single()),
                                           .Effect = Effect, .Strength = Strength}
        End Function

    End Class

End Namespace
