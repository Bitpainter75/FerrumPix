Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Stellt ein Panorama gerade (Brown und Lowe 2007, "automatic straightening"): wer eine Reihe
    ''' aufnimmt, verdreht die Kamera kaum gegen den Horizont, also liegen die Querachsen aller Aufnahmen in
    ''' einer Ebene, der waagerechten. Ihre Senkrechte ist das Lot.
    '''
    ''' HOCHFORMAT braucht keinen eigenen Weg: die Aufnahmen stehen aufrecht, ihre Querachse ist auch dort
    ''' die waagerechte.
    '''
    ''' OHNE SCHWENK ZUR SEITE (eine Reihe von unten nach oben, oder fast gleiche Blickrichtungen) zeigen
    ''' alle Querachsen in dieselbe Richtung und legen keine Ebene fest. Dann gilt das Mittel der
    ''' Hochachsen, senkrecht zur mittleren Querachse.
    ''' </summary>
    Friend NotInheritable Class PanoramaHorizon

        Private Sub New()
        End Sub

        ''' <summary>So viel ihres Quadrats muessen die Querachsen im Mittel quer zur Hauptrichtung haben, damit
        ''' sie eine Ebene festlegen (0,002 ist ein Schwenk von rund 9 Grad) ...</summary>
        Private Const MinPlaneSpread As Double = 0.002
        ''' <summary>... und so viel mehr als senkrecht zur Ebene.</summary>
        Private Const MinPlaneRatio As Double = 4.0
        ''' <summary>Weiter als 45 Grad darf das Lot nicht vom Mittel der Kameras abweichen.</summary>
        Private Const MinUpAgreement As Double = 0.70710678118654757

        ''' <summary>Die Drehung von der bisherigen in die gerade gestellte Welt (y nach unten im Lot, z in die mittlere
        ''' Blickrichtung), und ob das Lot aus der Ebene der Querachsen kommt.</summary>
        Public Shared Function Straighten(rotations As IReadOnlyList(Of Double())) As (World As Double(), FromAxes As Boolean)
            ' Die Zeilen von R sind die Achsen der Kamera in der Welt.
            Dim across = Sum(rotations, 0), down = Sum(rotations, 3), forward = Sum(rotations, 6)
            Dim scatter(8) As Double
            For Each r In rotations
                For i = 0 To 2
                    For j = 0 To 2
                        scatter(i * 3 + j) += r(i) * r(j)
                    Next
                Next
            Next
            Dim eigen = PanoramaMath.SymmetricEigen(scatter, 3)
            Dim meanDown = PanoramaMath.Normalize(down)
            Dim plumb = (X:=eigen.Vectors(0)(0), Y:=eigen.Vectors(0)(1), Z:=eigen.Vectors(0)(2))
            Dim agreement = PanoramaMath.Dot(plumb, meanDown)
            If agreement < 0 Then plumb = (-plumb.X, -plumb.Y, -plumb.Z)
            Dim fromAxes = eigen.Values(1) >= MinPlaneSpread * rotations.Count AndAlso
                           eigen.Values(1) >= MinPlaneRatio * eigen.Values(0) AndAlso Math.Abs(agreement) >= MinUpAgreement
            If Not fromAxes Then
                Dim meanAcross = PanoramaMath.Normalize(across)
                Dim along = PanoramaMath.Dot(meanDown, meanAcross)
                plumb = PanoramaMath.Normalize((meanDown.X - along * meanAcross.X, meanDown.Y - along * meanAcross.Y, meanDown.Z - along * meanAcross.Z))
                If PanoramaMath.Dot(plumb, plumb) = 0.0 Then plumb = AxisOf(rotations(0), 3)
            End If
            ' Nach vorn: die mittlere Blickrichtung ohne ihren Anteil im Lot. Hebt sie sich auf (Vollkreis),
            ' die erste Aufnahme, die nicht im Lot blickt.
            Dim ahead = Flatten(forward, plumb)
            If PanoramaMath.Dot(ahead, ahead) = 0.0 Then
                For Each r In rotations
                    ahead = Flatten(AxisOf(r, 6), plumb)
                    If PanoramaMath.Dot(ahead, ahead) > 0.0 Then Exit For
                Next
            End If
            If PanoramaMath.Dot(ahead, ahead) = 0.0 Then ahead = PanoramaMath.Normalize(PanoramaMath.Cross(AxisOf(rotations(0), 0), plumb))
            ' Rechtshaendig: x = y kreuz z.
            Dim right = PanoramaMath.Cross(plumb, ahead)
            Return ({right.X, right.Y, right.Z, plumb.X, plumb.Y, plumb.Z, ahead.X, ahead.Y, ahead.Z}, fromAxes)
        End Function

        ''' <summary>Die Drehung einer Kamera gegen die neue Welt: d = R X und X' = W X ergeben R' = R W^T.</summary>
        Public Shared Function Rebase(rotation As Double(), world As Double()) As Double()
            Return PanoramaMath.Multiply(rotation, PanoramaMath.Transpose(world))
        End Function

        ''' <summary>Die Welt um das Lot gedreht, so dass die Richtung <paramref name="yaw"/> (Bogenmass, nach
        ''' rechts) vorn liegt.</summary>
        Public Shared Function TurnedBy(yaw As Double) As Double()
            Dim c = Math.Cos(yaw), s = Math.Sin(yaw)
            Return {c, 0.0, -s, 0.0, 1.0, 0.0, s, 0.0, c}
        End Function

        Private Shared Function AxisOf(rotation As Double(), offset As Integer) As (X As Double, Y As Double, Z As Double)
            Return (rotation(offset), rotation(offset + 1), rotation(offset + 2))
        End Function

        Private Shared Function Sum(rotations As IReadOnlyList(Of Double()), offset As Integer) As (X As Double, Y As Double, Z As Double)
            Dim x = 0.0, y = 0.0, z = 0.0
            For Each r In rotations
                x += r(offset) : y += r(offset + 1) : z += r(offset + 2)
            Next
            Return (x, y, z)
        End Function

        ''' <summary>Der zu <paramref name="normal"/> senkrechte Anteil mit Laenge 1; (0, 0, 0), wenn fast keiner
        ''' uebrig bleibt.</summary>
        Private Shared Function Flatten(v As (X As Double, Y As Double, Z As Double), normal As (X As Double, Y As Double, Z As Double)) As (X As Double, Y As Double, Z As Double)
            Dim along = PanoramaMath.Dot(v, normal)
            Dim rest = (X:=v.X - along * normal.X, Y:=v.Y - along * normal.Y, Z:=v.Z - along * normal.Z)
            If PanoramaMath.Dot(rest, rest) < 0.000001 Then Return (0.0, 0.0, 0.0)
            Return PanoramaMath.Normalize(rest)
        End Function
    End Class

End Namespace
