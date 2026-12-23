Imports System

Namespace Services

    ''' <summary>
    ''' Eine Aufnahme eines Panoramas als Kamera: nur gedreht, nicht verschoben.
    '''
    ''' ABBILDUNG: ein Weltpunkt X liegt in der Kamera bei d = Rotation * X (x rechts, y unten, z vorn).
    ''' Mit u = (d.x / d.z, d.y / d.z) und r^2 = |u|^2 ist der Bildpunkt
    ''' p = Mitte + FocalLength * u * (1 + K1 * r^2), das radiale Glied nach Brown (1971). Punkte zaehlen
    ''' wie ueberall ab der Mitte des ersten Bildpunkts, die Bildmitte ist also ((Breite - 1) / 2,
    ''' (Hoehe - 1) / 2), dazu kommt der Versatz der optischen Mitte (ShiftX, ShiftY).
    '''
    ''' Die Aufnahme steht aufrecht (Drehung aus den Aufnahmedaten ist beim Lesen angewandt).
    ''' </summary>
    Public NotInheritable Class PanoramaCamera
        ''' <summary>Welt nach Kamera, 3 x 3 zeilenweise.</summary>
        Public Property Rotation As Double() = PanoramaMath.Identity()
        ''' <summary>Brennweite in Punkten der vollen Aufnahme.</summary>
        Public Property FocalLength As Double
        ''' <summary>Radiale Verzeichnung, 0 ohne.</summary>
        Public Property K1 As Double
        ''' <summary>Versatz der optischen Mitte gegen die Bildmitte, in Punkten.</summary>
        Public Property ShiftX As Double
        Public Property ShiftY As Double
        Public Property Width As Integer
        Public Property Height As Integer

        Public ReadOnly Property CenterX As Double
            Get
                Return (Width - 1) / 2.0 + ShiftX
            End Get
        End Property

        Public ReadOnly Property CenterY As Double
            Get
                Return (Height - 1) / 2.0 + ShiftY
            End Get
        End Property

        ''' <summary>Blickrichtung nach rechts gedreht, in Grad gegen die Welt.</summary>
        Public ReadOnly Property YawDegrees As Double
            Get
                Return Math.Atan2(Rotation(6), Rotation(8)) * 180.0 / Math.PI
            End Get
        End Property

        ''' <summary>Blickrichtung ueber dem Horizont, in Grad.</summary>
        Public ReadOnly Property PitchDegrees As Double
            Get
                Return Math.Atan2(-Rotation(7), Math.Sqrt(Rotation(6) * Rotation(6) + Rotation(8) * Rotation(8))) * 180.0 / Math.PI
            End Get
        End Property

        ''' <summary>Drehung um die Blickachse in Grad; positiv, wenn das Lot der Welt im Bild nach rechts
        ''' unten zeigt.</summary>
        Public ReadOnly Property RollDegrees As Double
            Get
                Return Math.Atan2(Rotation(1), Rotation(4)) * 180.0 / Math.PI
            End Get
        End Property

        ''' <summary>Radius ohne Verzeichnung zum Radius mit Verzeichnung (beide in Brennweiten):
        ''' Umkehrung von r * (1 + k1 * r^2) nach Newton. NaN jenseits des Umkehrpunkts, an dem die
        ''' Abbildung mit negativem k1 zuruecklaeuft.</summary>
        Friend Shared Function UndistortRadius(distorted As Double, k1 As Double) As Double
            If k1 = 0.0 OrElse distorted = 0.0 Then Return distorted
            If k1 < 0.0 Then
                Dim turning = 1.0 / Math.Sqrt(-3.0 * k1)
                If Not (distorted < turning * 2.0 / 3.0) Then Return Double.NaN
            End If
            ' Von distorted aus naehert sich Newton der Loesung nur von einer Seite: fuer k1 < 0 ist die
            ' Kurve konkav und der Start zu klein, fuer k1 > 0 konvex und der Start zu gross.
            Dim r = distorted
            For iteration = 1 To 50
                Dim delta = (r * (1.0 + k1 * r * r) - distorted) / (1.0 + 3.0 * k1 * r * r)
                r -= delta
                If Not (Math.Abs(delta) > 1.0E-14 * r) Then Exit For
            Next
            Return r
        End Function

        ''' <summary>Der Bildpunkt zu einer Richtung der Welt (Laenge beliebig); (NaN, NaN) hinter der
        ''' Kamera oder jenseits des Umkehrpunkts der Verzeichnung. Ob er im Bild liegt, sagt
        ''' <see cref="Contains"/>.</summary>
        Public Function Project(x As Double, y As Double, z As Double) As (X As Double, Y As Double)
            Dim r = Rotation
            Dim dz = r(6) * x + r(7) * y + r(8) * z
            If Not (dz > 0) Then Return (Double.NaN, Double.NaN)
            Dim ux = (r(0) * x + r(1) * y + r(2) * z) / dz
            Dim uy = (r(3) * x + r(4) * y + r(5) * z) / dz
            Dim squared = ux * ux + uy * uy
            If Not (1.0 + 3.0 * K1 * squared > 0) Then Return (Double.NaN, Double.NaN)
            Dim factor = FocalLength * (1.0 + K1 * squared)
            Return (CenterX + factor * ux, CenterY + factor * uy)
        End Function

        ''' <summary>Die Richtung in der Welt (Laenge 1), die ein Bildpunkt zeigt; NaN, wenn die
        ''' Verzeichnung dort nicht umkehrbar ist.</summary>
        Public Function Ray(px As Double, py As Double) As (X As Double, Y As Double, Z As Double)
            Dim ax = (px - CenterX) / FocalLength, ay = (py - CenterY) / FocalLength
            Dim distorted = Math.Sqrt(ax * ax + ay * ay)
            Dim factor = If(distorted > 0.0, UndistortRadius(distorted, K1) / distorted, 1.0)
            Dim ux = ax * factor, uy = ay * factor
            Dim length = Math.Sqrt(ux * ux + uy * uy + 1.0)
            ux /= length : uy /= length
            Dim uz = 1.0 / length
            ' Kamera nach Welt ist die Transponierte.
            Dim r = Rotation
            Return (r(0) * ux + r(3) * uy + r(6) * uz, r(1) * ux + r(4) * uy + r(7) * uz, r(2) * ux + r(5) * uy + r(8) * uz)
        End Function

        ''' <summary>Liegt der Punkt zwischen den Mitten der Randpunkte? NaN ergibt False.</summary>
        Public Function Contains(px As Double, py As Double) As Boolean
            Return px >= 0 AndAlso py >= 0 AndAlso px <= Width - 1 AndAlso py <= Height - 1
        End Function

        Friend Function WithRotation(rotation As Double()) As PanoramaCamera
            Return New PanoramaCamera With {.Rotation = rotation, .FocalLength = FocalLength, .K1 = K1, .ShiftX = ShiftX, .ShiftY = ShiftY, .Width = Width, .Height = Height}
        End Function
    End Class

End Namespace
