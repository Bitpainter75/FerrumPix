Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Verfeinert die tragenden Treffer eines Paares auf Bruchteile eines Punkts. Merkmale sitzen auf ganzen
    ''' Punkten der kleinen Fassung; bei 24 MP ist das ein Raster von vier vollen Punkten und allein rund
    ''' 2,3 Punkte Rest.
    '''
    ''' VERFAHREN: Lucas-Kanade mit reiner Verschiebung auf der kleinen Fassung. Das Fenster der ersten
    ''' Aufnahme (15 x 15) wird mit der oertlichen Verzerrung aus den Kameras in die zweite gelegt; der mittlere
    ''' Helligkeitsunterschied faellt heraus (dort ein fester Summand, siehe
    ''' <see cref="ImageAlignmentService"/>). Der Punkt der ersten Aufnahme bleibt, der der zweiten wandert.
    ''' Die Lage selbst geht nicht ein, nur die Verzerrung: der Rest bleibt eine echte Messung.
    '''
    ''' Ein Treffer faellt weg, wenn das Fenster nicht passt, keine Zeichnung in beide Richtungen hat oder
    ''' weiter als <see cref="MaxTravel"/> wandert.
    ''' </summary>
    Friend NotInheritable Class PanoramaPointRefiner

        Private Sub New()
        End Sub

        Private Const Radius As Integer = 7
        Private Const MaxTravel As Double = 2.5
        Private Const MaxIterations As Integer = 25
        Private Const MinCorrelation As Double = 0.8
        ''' <summary>Bleiben weniger, behaelt das Paar seine Treffer auf ganzen Punkten.</summary>
        Private Const MinKept As Integer = 12

        ''' <summary>Verfeinert <see cref="PanoramaPair.Points"/> aller Paare.</summary>
        Public Shared Sub Refine(frames As IReadOnlyList(Of PanoramaFrame), pairs As IReadOnlyList(Of PanoramaPair),
                                 adjusted As PanoramaBundleAdjustment, parallel As ParallelOptions)
            Dim smooth(frames.Count - 1)() As Single
            For Each index In pairs.SelectMany(Function(p) {p.First, p.Second}).Distinct().OrderBy(Function(i) i)
                Dim level = frames(index).Working.Levels(0)
                smooth(index) = Smoothed(level.Values, level.Width, level.Height, parallel)
            Next
            For Each pair In pairs
                Dim first = frames(pair.First), second = frames(pair.Second)
                Dim a = adjusted.UnturnedCamera(pair.First), b = adjusted.UnturnedCamera(pair.Second)
                b.Rotation = PanoramaBundleAdjustment.RelativeRotation(pair, a, b)
                Dim points = pair.Points
                Dim valuesA = smooth(pair.First), valuesB = smooth(pair.Second)
                Dim moved(points.Count - 1) As (Ok As Boolean, U As Double, V As Double)
                System.Threading.Tasks.Parallel.For(0, points.Count, parallel,
                    Sub(index)
                        moved(index) = RefinePoint(first, second, valuesA, valuesB, a, b, points(index))
                    End Sub)
                Dim kept As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
                For index = 0 To points.Count - 1
                    If moved(index).Ok Then kept.Add((points(index).X, points(index).Y, moved(index).U, moved(index).V))
                Next
                If kept.Count < MinKept Then Continue For
                pair.Points = kept
                pair.Refined = True
            Next
        End Sub

        Private Shared Function RefinePoint(first As PanoramaFrame, second As PanoramaFrame, valuesA As Single(), valuesB As Single(),
                                            a As PanoramaCamera, b As PanoramaCamera, point As (X As Double, Y As Double, U As Double, V As Double)) As (Ok As Boolean, U As Double, V As Double)
            Dim f = CDbl(first.Factor), c = (f - 1) / 2.0
            Dim widthA = first.Working.Width, heightA = first.Working.Height
            Dim widthB = second.Working.Width, heightB = second.Working.Height
            Dim ax = CInt(Math.Round((point.X - c) / f)), ay = CInt(Math.Round((point.Y - c) / f))
            If ax < Radius + 1 OrElse ay < Radius + 1 OrElse ax >= widthA - Radius - 1 OrElse ay >= heightA - Radius - 1 Then Return (False, 0.0, 0.0)
            ' Die oertliche Verzerrung aus den Kameras, als Differenzen ueber das Fenster.
            Dim reach = Radius * f
            Dim l = Map(a, b, point.X - reach, point.Y), r = Map(a, b, point.X + reach, point.Y)
            Dim t = Map(a, b, point.X, point.Y - reach), d = Map(a, b, point.X, point.Y + reach)
            Dim m00 = (r.X - l.X) / (2 * reach), m10 = (r.Y - l.Y) / (2 * reach)
            Dim m01 = (d.X - t.X) / (2 * reach), m11 = (d.Y - t.Y) / (2 * reach)
            Dim determinant = m00 * m11 - m01 * m10
            If Not (determinant > 0.05 AndAlso determinant < 20.0) Then Return (False, 0.0, 0.0)

            Const Side As Integer = 2 * Radius + 1
            Const Cells As Integer = Side * Side
            Dim template(Cells - 1) As Double, gx(Cells - 1) As Double, gy(Cells - 1) As Double
            Dim meanT = 0.0, meanX = 0.0, meanY = 0.0
            For dy = -Radius To Radius
                For dx = -Radius To Radius
                    Dim i = (dy + Radius) * Side + dx + Radius
                    Dim p = (ay + dy) * widthA + ax + dx
                    template(i) = valuesA(p)
                    Dim sx = (CDbl(valuesA(p + 1)) - valuesA(p - 1)) / 2, sy = (CDbl(valuesA(p + widthA)) - valuesA(p - widthA)) / 2
                    ' Ableitung nach dem Ort in der zweiten Aufnahme: M^-T mal Ableitung in der ersten.
                    gx(i) = (m11 * sx - m10 * sy) / determinant
                    gy(i) = (-m01 * sx + m00 * sy) / determinant
                    meanT += template(i) : meanX += gx(i) : meanY += gy(i)
                Next
            Next
            ' Ein nicht nutzbarer Punkt (NaN) macht die Summe unbrauchbar.
            If Not Double.IsFinite(meanT + meanX + meanY) Then Return (False, 0.0, 0.0)
            meanT /= Cells : meanX /= Cells : meanY /= Cells
            Dim hxx = 0.0, hxy = 0.0, hyy = 0.0, varianceT = 0.0
            For i = 0 To Cells - 1
                template(i) -= meanT : gx(i) -= meanX : gy(i) -= meanY
                hxx += gx(i) * gx(i) : hxy += gx(i) * gy(i) : hyy += gy(i) * gy(i)
                varianceT += template(i) * template(i)
            Next
            Dim inverse = hxx * hyy - hxy * hxy
            ' Zeichnung nur in einer Richtung (eine Kante) legt die Lage entlang der Kante nicht fest.
            If Not (inverse > 0.01 * (hxx + hyy) * (hxx + hyy)) Then Return (False, 0.0, 0.0)

            Dim startU = (point.U - c) / f, startV = (point.V - c) / f
            Dim u = startU, v = startV
            Dim current(Cells - 1) As Double
            Dim correlation = 0.0
            Dim settled = False
            For iteration = 1 To MaxIterations
                Dim mean = 0.0
                For dy = -Radius To Radius
                    For dx = -Radius To Radius
                        Dim i = (dy + Radius) * Side + dx + Radius
                        current(i) = Cubic(valuesB, widthB, heightB, u + m00 * dx + m01 * dy, v + m10 * dx + m11 * dy)
                        mean += current(i)
                    Next
                Next
                If Not Double.IsFinite(mean) Then Return (False, 0.0, 0.0)
                mean /= Cells
                Dim bx = 0.0, by = 0.0, product = 0.0, variance = 0.0
                For i = 0 To Cells - 1
                    Dim value = current(i) - mean
                    Dim difference = value - template(i)
                    bx += gx(i) * difference : by += gy(i) * difference
                    product += value * template(i) : variance += value * value
                Next
                correlation = product / Math.Sqrt(Math.Max(1.0E-30, variance * varianceT))
                If settled Then Exit For
                Dim stepU = (hyy * bx - hxy * by) / inverse, stepV = (hxx * by - hxy * bx) / inverse
                u -= stepU : v -= stepV
                If Not ((u - startU) * (u - startU) + (v - startV) * (v - startV) <= MaxTravel * MaxTravel) Then Return (False, 0.0, 0.0)
                settled = stepU * stepU + stepV * stepV < 0.0001
            Next
            If Not settled OrElse correlation < MinCorrelation Then Return (False, 0.0, 0.0)
            Return (True, u * f + c, v * f + c)
        End Function

        Private Shared Function Map(a As PanoramaCamera, b As PanoramaCamera, x As Double, y As Double) As (X As Double, Y As Double)
            Dim d = a.Ray(x, y)
            Return b.Project(d.X, d.Y, d.Z)
        End Function

        ''' <summary>Kubisch zwischen den Punkten (Keys 1981, a = -0,5); NaN ausserhalb.</summary>
        Private Shared Function Cubic(values As Single(), width As Integer, height As Integer, x As Double, y As Double) As Double
            If Not (x >= 1 AndAlso y >= 1 AndAlso x < width - 2 AndAlso y < height - 2) Then Return Double.NaN
            Dim x0 = CInt(Math.Floor(x)), y0 = CInt(Math.Floor(y))
            Dim tx = x - x0, ty = y - y0
            Dim result = 0.0
            For j = -1 To 2
                Dim o = (y0 + j) * width + x0
                result += CubicWeight(j - ty) * (CubicWeight(-1 - tx) * values(o - 1) + CubicWeight(-tx) * values(o) +
                                                 CubicWeight(1 - tx) * values(o + 1) + CubicWeight(2 - tx) * values(o + 2))
            Next
            Return result
        End Function

        Private Shared Function CubicWeight(t As Double) As Double
            t = Math.Abs(t)
            If t <= 1.0 Then Return (1.5 * t - 2.5) * t * t + 1.0
            If t < 2.0 Then Return ((-0.5 * t + 2.5) * t - 4.0) * t + 2.0
            Return 0.0
        End Function

        ''' <summary>Leicht geglaettet (1 2 1 in beiden Richtungen), gegen die Treppen der verkleinerten
        ''' Fassung; NaN breitet sich um einen Punkt aus.</summary>
        Private Shared Function Smoothed(values As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim result(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim up = Math.Max(0, y - 1) * width, row = y * width, low = Math.Min(height - 1, y + 1) * width
                    For x = 0 To width - 1
                        Dim before = Math.Max(0, x - 1), after = Math.Min(width - 1, x + 1)
                        result(row + x) = (values(up + before) + 2 * values(up + x) + values(up + after) +
                                           2 * (values(row + before) + 2 * values(row + x) + values(row + after)) +
                                           values(low + before) + 2 * values(low + x) + values(low + after)) / 16.0F
                    Next
                End Sub)
            Return result
        End Function
    End Class

End Namespace
