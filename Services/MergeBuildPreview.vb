Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Das Ergebnis im Aufbau fuer die Arbeitsflaeche (Plan ZUSAMMENFUEGEN.md, Fahrplan
    ''' Nr. 12): ein kleines Bild aus dem Stand der Mischung, nachdem eine Aufnahme eingemischt
    ''' ist. Nur lesend: Summen und Pyramide bleiben unberuehrt, das Ergebnis bleibt bitgleich.
    '''
    ''' Das Bild steht im Kamera-RGB in der Helligkeit der Bezugsaufnahme, wie die verkleinerten
    ''' Aufnahmen (<see cref="MergePreviewFrames"/>); ohne die Schritte nach dem Mischen (Mitten,
    ''' Nachstufen, gemalte Quellen). Es zeigt, wie das Ergebnis waechst, nicht das fertige.</summary>
    Public NotInheritable Class MergeBuildPreview

        Private Sub New()
        End Sub

        ''' <summary>HDR im Licht: je Feld von <see cref="MergePreviewFrames.FactorFor"/> Punkten der Punkt
        ''' in der Mitte, Summe durch Gewicht; ohne Gewicht schwarz.</summary>
        Public Shared Function FromSums(sums As Single(), weights As Single(), width As Integer, height As Integer,
                                        neutral As Double()) As LinearDngImage
            If sums Is Nothing OrElse weights Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            Dim factor = MergePreviewFrames.FactorFor(width, height)
            Dim w = Math.Max(1, width \ factor), h = Math.Max(1, height \ factor)
            Dim pixels(w * h * 3 - 1) As Single
            Dim center = (factor - 1) \ 2
            Parallel.For(0, h,
                Sub(y)
                    Dim sy = Math.Min(height - 1, y * factor + center)
                    For x = 0 To w - 1
                        Dim sx = Math.Min(width - 1, x * factor + center)
                        Dim p = CLng(sy) * width + sx
                        Dim weight = weights(CInt(p))
                        If weight <= 0.0F Then Continue For
                        Dim o = (y * w + x) * 3
                        pixels(o) = sums(CInt(p * 3)) / weight
                        pixels(o + 1) = sums(CInt(p * 3 + 1)) / weight
                        pixels(o + 2) = sums(CInt(p * 3 + 2)) / weight
                    Next
                End Sub)
            Return New LinearDngImage With {.Width = w, .Height = h, .Pixels = pixels, .AsShotNeutral = neutral}
        End Function

        ''' <summary>Gemischt ueber eine Laplace-Pyramide (Fokusstapel, Belichtungsverschmelzung): die Stufen
        ''' ab der ersten mit hoechstens <see cref="MergePreviewFrames.LongSide"/> Punkten an der laengeren
        ''' Seite, als Kopien normiert und gefaltet. Das ist das gemischte Bild in dieser Groesse; die
        ''' feineren Stufen saehe man darin ohnehin nicht. Zurueck ins Lineare mit dem Exponenten
        ''' <paramref name="gamma"/>, mit <paramref name="clampToOne"/> vorher auf 0 bis 1 geklemmt.
        ''' <paramref name="adjust"/> bekommt vorher das gemischte Bild und seine Stufe und darf es aendern.</summary>
        Public Shared Function FromPyramid(bandSums As List(Of PyramidLevel), weightSums As List(Of PyramidLevel),
                                           gamma As Double, clampToOne As Boolean, neutral As Double(),
                                           Optional adjust As Action(Of PyramidLevel, Integer) = Nothing) As LinearDngImage
            If bandSums Is Nothing OrElse weightSums Is Nothing OrElse bandSums.Count = 0 OrElse bandSums.Count <> weightSums.Count Then Return Nothing
            Dim first = bandSums.Count - 1
            For l = 0 To bandSums.Count - 1
                If Math.Max(bandSums(l).Width, bandSums(l).Height) <= MergePreviewFrames.LongSide Then
                    first = l
                    Exit For
                End If
            Next
            Dim copies As New List(Of PyramidLevel)()
            For l = first To bandSums.Count - 1
                Dim source = bandSums(l)
                Dim copy = PyramidLevel.Create(source.Width, source.Height, 3)
                Dim values = copy.Values, sumValues = source.Values, sumWeights = weightSums(l).Values
                For p = 0 To source.Width * source.Height - 1
                    Dim wv = sumWeights(p)
                    If wv > 0 Then
                        values(p * 3) = sumValues(p * 3) / wv
                        values(p * 3 + 1) = sumValues(p * 3 + 1) / wv
                        values(p * 3 + 2) = sumValues(p * 3 + 2) / wv
                    End If
                Next
                copies.Add(copy)
            Next
            Dim collapsed = ImagePyramid.Collapse(copies, New ParallelOptions())
            adjust?.Invoke(collapsed, first)
            Dim result = collapsed.Values
            ' Bei nur einer Stufe gibt Collapse die Kopie selbst zurueck; sie gehoert ohnehin uns.
            For i = 0 To result.Length - 1
                Dim v = result(i)
                If clampToOne Then v = Math.Min(1.0F, v)
                result(i) = If(v > 0.0F, CSng(Math.Pow(v, gamma)), 0.0F)
            Next
            Return New LinearDngImage With {.Width = collapsed.Width, .Height = collapsed.Height, .Pixels = result, .AsShotNeutral = neutral}
        End Function

        ''' <summary>Schon fertig gemischte Punkte in der Kodierung der Mischung (Fokusstapel, eine
        ''' Aufnahme je Stelle): je Feld der Punkt in der Mitte, zurueck mit dem Exponenten
        ''' <paramref name="gamma"/>.</summary>
        Public Shared Function FromEncoded(values As Single(), width As Integer, height As Integer, gamma As Double,
                                           neutral As Double()) As LinearDngImage
            If values Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            Dim factor = MergePreviewFrames.FactorFor(width, height)
            Dim w = Math.Max(1, width \ factor), h = Math.Max(1, height \ factor)
            Dim pixels(w * h * 3 - 1) As Single
            Dim center = (factor - 1) \ 2
            Parallel.For(0, h,
                Sub(y)
                    Dim sy = Math.Min(height - 1, y * factor + center)
                    For x = 0 To w - 1
                        Dim sx = Math.Min(width - 1, x * factor + center)
                        Dim so = (CLng(sy) * width + sx) * 3
                        Dim o = (y * w + x) * 3
                        For c = 0 To 2
                            Dim v = values(CInt(so + c))
                            pixels(o + c) = If(v > 0.0F, CSng(Math.Pow(v, gamma)), 0.0F)
                        Next
                    Next
                End Sub)
            Return New LinearDngImage With {.Width = w, .Height = h, .Pixels = pixels, .AsShotNeutral = neutral}
        End Function

    End Class

End Namespace
