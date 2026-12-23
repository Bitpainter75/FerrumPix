Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>
    ''' Die Rechnungen auf 3 x 3 Matrizen und kleinen linearen Systemen, die das Panorama braucht.
    ''' Matrizen stehen zeilenweise in neun Werten, wie bei <see cref="ImageAlignmentService"/>.
    '''
    ''' ACHSEN: Kamera und Welt sind rechtshaendig mit x nach rechts, y nach UNTEN (wie die Zeilen des
    ''' Bildes) und z nach vorn.
    ''' </summary>
    Friend NotInheritable Class PanoramaMath

        Private Sub New()
        End Sub

        Public Shared Function Identity() As Double()
            Return {1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0}
        End Function

        ''' <summary>Das Produkt a * b: erst b, dann a.</summary>
        Public Shared Function Multiply(a As Double(), b As Double()) As Double()
            Dim r(8) As Double
            For i = 0 To 2
                For j = 0 To 2
                    r(i * 3 + j) = a(i * 3) * b(j) + a(i * 3 + 1) * b(3 + j) + a(i * 3 + 2) * b(6 + j)
                Next
            Next
            Return r
        End Function

        Public Shared Function Transpose(m As Double()) As Double()
            Return {m(0), m(3), m(6), m(1), m(4), m(7), m(2), m(5), m(8)}
        End Function

        Public Shared Function Apply(m As Double(), x As Double, y As Double, z As Double) As (X As Double, Y As Double, Z As Double)
            Return (m(0) * x + m(1) * y + m(2) * z, m(3) * x + m(4) * y + m(5) * z, m(6) * x + m(7) * y + m(8) * z)
        End Function

        Public Shared Function Cross(a As (X As Double, Y As Double, Z As Double), b As (X As Double, Y As Double, Z As Double)) As (X As Double, Y As Double, Z As Double)
            Return (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X)
        End Function

        Public Shared Function Dot(a As (X As Double, Y As Double, Z As Double), b As (X As Double, Y As Double, Z As Double)) As Double
            Return a.X * b.X + a.Y * b.Y + a.Z * b.Z
        End Function

        ''' <summary>Der Vektor mit Laenge 1; (0, 0, 0), wenn er praktisch keine Laenge hat.</summary>
        Public Shared Function Normalize(a As (X As Double, Y As Double, Z As Double)) As (X As Double, Y As Double, Z As Double)
            Dim length = Math.Sqrt(Dot(a, a))
            If Not (length > 1.0E-9) Then Return (0.0, 0.0, 0.0)
            Return (a.X / length, a.Y / length, a.Z / length)
        End Function

        ''' <summary>Die Drehung zum Rodrigues-Vektor (Achse mal Winkel in Bogenmass):
        ''' R = I + sin(w)/w [r] + (1 - cos(w))/w^2 [r]^2, wobei [r] v = r x v.</summary>
        Public Shared Function RotationFromVector(rx As Double, ry As Double, rz As Double) As Double()
            Dim squared = rx * rx + ry * ry + rz * rz
            Dim angle = Math.Sqrt(squared)
            Dim a As Double, b As Double
            If angle < 1.0E-5 Then
                a = 1.0 - squared / 6.0
                b = 0.5 - squared / 24.0
            Else
                a = Math.Sin(angle) / angle
                b = (1.0 - Math.Cos(angle)) / squared
            End If
            ' [r]^2 = r r^T - |r|^2 I
            Return {1.0 - b * (ry * ry + rz * rz), b * rx * ry - a * rz, b * rx * rz + a * ry,
                    b * rx * ry + a * rz, 1.0 - b * (rx * rx + rz * rz), b * ry * rz - a * rx,
                    b * rx * rz - a * ry, b * ry * rz + a * rx, 1.0 - b * (rx * rx + ry * ry)}
        End Function

        ''' <summary>Winkel einer Drehung in Grad, auch bei sehr kleinen genau (aus dem schiefen Anteil
        ''' und der Spur statt aus dem Arkuskosinus allein).</summary>
        Public Shared Function RotationAngleDegrees(r As Double()) As Double
            Dim sx = r(7) - r(5), sy = r(2) - r(6), sz = r(3) - r(1)
            Dim sine = Math.Sqrt(sx * sx + sy * sy + sz * sz) / 2.0
            Dim cosine = (r(0) + r(4) + r(8) - 1.0) / 2.0
            Return Math.Atan2(sine, cosine) * 180.0 / Math.PI
        End Function

        ''' <summary>Eigenwerte (aufsteigend) und Eigenvektoren einer symmetrischen Matrix n x n nach
        ''' Jacobi. Der Vektor zu Values(k) steht in Vectors(k).</summary>
        Public Shared Function SymmetricEigen(matrix As Double(), n As Integer) As (Values As Double(), Vectors As Double()())
            Dim a = CType(matrix.Clone(), Double())
            Dim v(n * n - 1) As Double
            For i = 0 To n - 1
                v(i * n + i) = 1.0
            Next
            For sweep = 1 To 60
                Dim off = 0.0, total = 0.0
                For i = 0 To n - 1
                    For j = 0 To n - 1
                        total += a(i * n + j) * a(i * n + j)
                        If i <> j Then off += a(i * n + j) * a(i * n + j)
                    Next
                Next
                If Not (off > 1.0E-30 * total) Then Exit For
                For p = 0 To n - 2
                    For q = p + 1 To n - 1
                        Dim apq = a(p * n + q)
                        If apq = 0.0 Then Continue For
                        Dim theta = (a(q * n + q) - a(p * n + p)) / (2.0 * apq)
                        Dim t = If(theta >= 0, 1.0, -1.0) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0))
                        Dim c = 1.0 / Math.Sqrt(t * t + 1.0), s = t * c
                        For k = 0 To n - 1
                            Dim akp = a(k * n + p), akq = a(k * n + q)
                            a(k * n + p) = c * akp - s * akq
                            a(k * n + q) = s * akp + c * akq
                        Next
                        For k = 0 To n - 1
                            Dim apk = a(p * n + k), aqk = a(q * n + k)
                            a(p * n + k) = c * apk - s * aqk
                            a(q * n + k) = s * apk + c * aqk
                        Next
                        For k = 0 To n - 1
                            Dim vkp = v(k * n + p), vkq = v(k * n + q)
                            v(k * n + p) = c * vkp - s * vkq
                            v(k * n + q) = s * vkp + c * vkq
                        Next
                    Next
                Next
            Next
            Dim order(n - 1) As Integer
            For i = 0 To n - 1
                order(i) = i
            Next
            Array.Sort(order, Function(x, y)
                                  Dim compared = a(x * n + x).CompareTo(a(y * n + y))
                                  Return If(compared <> 0, compared, x.CompareTo(y))
                              End Function)
            Dim values(n - 1) As Double
            Dim vectors(n - 1)() As Double
            For i = 0 To n - 1
                Dim source = order(i)
                values(i) = a(source * n + source)
                Dim vector(n - 1) As Double
                For k = 0 To n - 1
                    vector(k) = v(k * n + source)
                Next
                vectors(i) = vector
            Next
            Return (values, vectors)
        End Function

        ''' <summary>Die Drehung R mit der kleinsten Summe |target - R source|^2 (Horn 1987, ueber das
        ''' Einheitsquaternion). <paramref name="sums"/> sind die neun Summen source_a * target_b,
        ''' zeilenweise nach a.</summary>
        Public Shared Function BestRotation(sums As Double()) As Double()
            Dim xx = sums(0), xy = sums(1), xz = sums(2)
            Dim yx = sums(3), yy = sums(4), yz = sums(5)
            Dim zx = sums(6), zy = sums(7), zz = sums(8)
            Dim n = {xx + yy + zz, yz - zy, zx - xz, xy - yx,
                     yz - zy, xx - yy - zz, xy + yx, zx + xz,
                     zx - xz, xy + yx, -xx + yy - zz, yz + zy,
                     xy - yx, zx + xz, yz + zy, -xx - yy + zz}
            Dim q = SymmetricEigen(n, 4).Vectors(3)
            Dim w = q(0), x = q(1), y = q(2), z = q(3)
            Return {w * w + x * x - y * y - z * z, 2 * (x * y - w * z), 2 * (x * z + w * y),
                    2 * (x * y + w * z), w * w - x * x + y * y - z * z, 2 * (y * z - w * x),
                    2 * (x * z - w * y), 2 * (y * z + w * x), w * w - x * x - y * y + z * z}
        End Function

        ''' <summary>Loest ein symmetrisches, positiv definites System nach Cholesky; Nothing, wenn es das
        ''' nicht ist. Nur das untere Dreieck wird gelesen.</summary>
        Public Shared Function SolveSymmetric(matrix As Double(), vector As Double(), n As Integer) As Double()
            Dim l(n * n - 1) As Double
            For i = 0 To n - 1
                For j = 0 To i
                    Dim sum = matrix(i * n + j)
                    For k = 0 To j - 1
                        sum -= l(i * n + k) * l(j * n + k)
                    Next
                    If i = j Then
                        If Not (sum > 0) OrElse Not Double.IsFinite(sum) Then Return Nothing
                        l(i * n + i) = Math.Sqrt(sum)
                    Else
                        l(i * n + j) = sum / l(j * n + j)
                    End If
                Next
            Next
            Dim x(n - 1) As Double
            For i = 0 To n - 1
                Dim sum = vector(i)
                For k = 0 To i - 1
                    sum -= l(i * n + k) * x(k)
                Next
                x(i) = sum / l(i * n + i)
            Next
            For i = n - 1 To 0 Step -1
                Dim sum = x(i)
                For k = i + 1 To n - 1
                    sum -= l(k * n + i) * x(k)
                Next
                x(i) = sum / l(i * n + i)
            Next
            Return x
        End Function

        ''' <summary>Der mittlere Wert (bei gerader Anzahl der obere der beiden); NaN ohne Werte.</summary>
        Public Shared Function Median(values As List(Of Double)) As Double
            If values.Count = 0 Then Return Double.NaN
            Dim sorted = values.ToArray()
            Array.Sort(sorted)
            Return sorted(sorted.Length \ 2)
        End Function
    End Class

End Namespace
