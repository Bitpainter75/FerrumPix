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

        ''' <summary>Eine eigene Kopie der Werte (die Ansicht malt weiter, waehrend ein Lauf rechnet).</summary>
        Public Function Snapshot() As MergeShotMask
            Return New MergeShotMask With {.Width = Width, .Height = Height, .Values = CType(Values?.Clone(), Single()),
                                           .Effect = Effect, .Strength = Strength}
        End Function

    End Class

End Namespace
