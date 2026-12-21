Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Verlauf von Massstab und Versatz je Aufnahme fuer die Auswertung der Arbeitsflaeche (Plan
    ''' ZUSAMMENFUEGEN.md, Fahrplan Punkt 11a). Aus der Abbildung jeder Aufnahme (Punkt der
    ''' Bezugsaufnahme auf den Punkt der Aufnahme): Massstab ueber die Diagonalen, Versatz der Bildmitte
    ''' und der Schritt zur vorigen Aufnahme der Liste als groesster Weg einer Ecke. Ein Fokusstapel
    ''' aendert den Massstab gleichmaessig (Fokusatmen); ein Schritt, der weit ueber dem ueblichen der
    ''' Reihe liegt, ist ein Sprung (etwa ein Stoss an der Kamera) und wird markiert.
    ''' </summary>
    Public NotInheritable Class MergeAlignmentTrend

        Private Sub New()
        End Sub

        ''' <summary>Ein Sprung liegt so viel ueber dem Median der Schritte der Reihe.</summary>
        Public Const JumpFactor As Double = 4.0

        ''' <summary>Und mindestens so weit (Punkte an der Ecke): sonst wuerde in einer ruhigen Reihe
        ''' vom Stativ schon ein Zehntelpunkt zum Sprung.</summary>
        Public Const MinimumJump As Double = 2.0

        ''' <summary>Werte einer Aufnahme.</summary>
        Public Structure Entry
            ''' <summary>Massstab gegen die Bezugsaufnahme, 1 ohne Aenderung.</summary>
            Public Scale As Double
            ''' <summary>Versatz der Bildmitte in Punkten des vollen Bildes.</summary>
            Public OffsetX As Double
            Public OffsetY As Double
            ''' <summary>Groesster Weg einer Ecke gegen die vorige Aufnahme; NaN bei der ersten.</summary>
            Public StepToPrevious As Double
            ''' <summary>Der Schritt zur vorigen ist ein Sprung.</summary>
            Public IsJump As Boolean
        End Structure

        ''' <summary>Die Werte je Aufnahme in der Reihenfolge der Abbildungen. Eine fehlende Abbildung
        ''' (Nothing) gilt als unveraendert. Sprungprobe erst ab drei Aufnahmen.</summary>
        Public Shared Function Compute(transforms As IReadOnlyList(Of Double()), width As Integer, height As Integer) As Entry()
            If transforms Is Nothing OrElse transforms.Count = 0 OrElse width <= 0 OrElse height <= 0 Then Return Array.Empty(Of Entry)()
            Dim corners = {(0.0, 0.0), (CDbl(width), 0.0), (0.0, CDbl(height)), (CDbl(width), CDbl(height))}
            Dim cx = width / 2.0, cy = height / 2.0
            Dim mapped = transforms.Select(Function(t) corners.Select(Function(c) Map(t, c.Item1, c.Item2)).ToArray()).ToList()
            Dim result(transforms.Count - 1) As Entry
            Dim diagonal = Math.Sqrt(CDbl(width) * width + CDbl(height) * height)
            For i = 0 To transforms.Count - 1
                Dim m = mapped(i)
                Dim center = Map(transforms(i), cx, cy)
                result(i).Scale = (Distance(m(0), m(3)) + Distance(m(1), m(2))) / (2.0 * diagonal)
                result(i).OffsetX = center.X - cx
                result(i).OffsetY = center.Y - cy
                result(i).StepToPrevious = Double.NaN
                If i > 0 Then
                    Dim travel = 0.0
                    For k = 0 To 3
                        travel = Math.Max(travel, Distance(m(k), mapped(i - 1)(k)))
                    Next
                    result(i).StepToPrevious = travel
                End If
            Next
            If transforms.Count >= 3 Then
                Dim steps = result.Skip(1).Select(Function(e) e.StepToPrevious).OrderBy(Function(v) v).ToList()
                Dim median = If(steps.Count Mod 2 = 1, steps(steps.Count \ 2), (steps(steps.Count \ 2 - 1) + steps(steps.Count \ 2)) / 2.0)
                Dim limit = Math.Max(MinimumJump, JumpFactor * median)
                For i = 1 To result.Length - 1
                    result(i).IsJump = result(i).StepToPrevious > limit
                Next
            End If
            Return result
        End Function

        Private Shared Function Map(transform As Double(), x As Double, y As Double) As (X As Double, Y As Double)
            If transform Is Nothing OrElse transform.Length < 9 Then Return (x, y)
            Return ImageAlignmentService.MapPoint(transform, x, y)
        End Function

        Private Shared Function Distance(a As (X As Double, Y As Double), b As (X As Double, Y As Double)) As Double
            Return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))
        End Function

    End Class

End Namespace
