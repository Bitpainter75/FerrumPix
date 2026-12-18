Imports System
Imports SkiaSharp

Namespace Services

    ''' <summary>Eine Abbildung aus einer Affinity-Datei, zeilenweise wie dort: x' = A x + B y + X,
    ''' y' = C x + D y + Y. In Double, weil Lagen von mehreren zehntausend Punkten mit Bruchteilen
    ''' vorkommen.</summary>
    Friend Structure AffinityMatrix
        Public A, B, X, C, D, Y As Double

        Public Sub New(a As Double, b As Double, x As Double, c As Double, d As Double, y As Double)
            Me.A = a
            Me.B = b
            Me.X = x
            Me.C = c
            Me.D = d
            Me.Y = y
        End Sub

        Public Shared ReadOnly Property Identity As AffinityMatrix
            Get
                Return New AffinityMatrix(1, 0, 0, 0, 1, 0)
            End Get
        End Property

        ''' <summary>Die Abbildung eines Knotens; fehlt sie, gilt die Einheit.</summary>
        Public Shared Function FromNode(node As AffinityObject, Optional field As String = "Xfrm") As AffinityMatrix
            Dim raw As Object = Nothing
            If Not node.Fields.TryGetValue(field, raw) OrElse raw Is Nothing Then Return Identity
            Dim values = node.Vector(field, 6)
            If values Is Nothing Then Throw AffinityContainer.Damaged("transform")
            Return New AffinityMatrix(values(0), values(1), values(2), values(3), values(4), values(5))
        End Function

        ''' <summary>Erst diese Abbildung, dann die aeussere.</summary>
        Public Function [Then](outer As AffinityMatrix) As AffinityMatrix
            Return New AffinityMatrix(outer.A * A + outer.B * C, outer.A * B + outer.B * D, outer.A * X + outer.B * Y + outer.X,
                                      outer.C * A + outer.D * C, outer.C * B + outer.D * D, outer.C * X + outer.D * Y + outer.Y)
        End Function

        Public Function Map(pointX As Double, pointY As Double) As (X As Double, Y As Double)
            Return (A * pointX + B * pointY + X, C * pointX + D * pointY + Y)
        End Function

        Public ReadOnly Property Determinant As Double
            Get
                Return A * D - B * C
            End Get
        End Property

        Public ReadOnly Property ScaleX As Double
            Get
                Return Math.Sqrt(A * A + C * C)
            End Get
        End Property

        Public ReadOnly Property ScaleY As Double
            Get
                Return Math.Sqrt(B * B + D * D)
            End Get
        End Property

        ''' <summary>Stehen die Achsen senkrecht aufeinander, und hat die Abbildung eine Flaeche?
        ''' Nur dann traegt ein Objekt sie als Groesse, Drehung und Spiegelung.</summary>
        Public ReadOnly Property IsRightAngled As Boolean
            Get
                If Not (ScaleX > 0.000001 AndAlso ScaleY > 0.000001) Then Return False
                Return Math.Abs(A * B + C * D) <= 0.001 * ScaleX * ScaleY
            End Get
        End Property

        Public Function ToSkia() As SKMatrix
            Return New SKMatrix(CSng(A), CSng(B), CSng(X), CSng(C), CSng(D), CSng(Y), 0, 0, 1)
        End Function

        ''' <summary>Das achsparallele Rechteck um das abgebildete Rechteck.</summary>
        Public Function MapBounds(left As Double, top As Double, right As Double, bottom As Double) As (Left As Double, Top As Double, Right As Double, Bottom As Double)
            Dim corners = {Map(left, top), Map(right, top), Map(left, bottom), Map(right, bottom)}
            Return (corners.Min(Function(p) p.X), corners.Min(Function(p) p.Y), corners.Max(Function(p) p.X), corners.Max(Function(p) p.Y))
        End Function

        ''' <summary>Setzt ein Objekt so, dass sein Rechteck dem abgebildeten entspricht: Groesse aus
        ''' der Laenge der Achsen, Drehung um die Mitte, eine Spiegelung waagerecht oder senkrecht, je
        ''' nachdem, welche mit der kleineren Drehung auskommt. Verlangt <see cref="IsRightAngled"/>.</summary>
        Public Sub Place(annotation As ImageAnnotation, left As Double, top As Double, right As Double, bottom As Double)
            Dim center = Map((left + right) / 2.0, (top + bottom) / 2.0)
            Dim width = (right - left) * ScaleX
            Dim height = (bottom - top) * ScaleY
            Dim angle = Math.Atan2(C, A)
            If Determinant < 0 Then
                If Math.Abs(angle) > Math.PI / 2.0 Then
                    annotation.FlipHorizontal = True
                    angle = Math.Atan2(-C, -A)
                Else
                    annotation.FlipVertical = True
                End If
            End If
            Dim degrees = angle * 180.0 / Math.PI
            annotation.XPixels = CSng(center.X - width / 2.0)
            annotation.YPixels = CSng(center.Y - height / 2.0)
            annotation.WidthPixels = CSng(width)
            annotation.HeightPixels = CSng(height)
            annotation.RotationDegrees = If(Math.Abs(degrees) < 0.0001, 0.0F, CSng(degrees))
        End Sub

    End Structure

End Namespace
