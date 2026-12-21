Imports System

Namespace Services

    ''' <summary>Die Griffe eines Verlaufs (linear und radial): welcher Griff unter dem Zeiger liegt und
    ''' welche Werte ein Zug an ihm ergibt. Gemeinsam fuer den Editor und die Arbeitsflaeche zum
    ''' Zusammenfuegen (Masken je Aufnahme), damit beide denselben Verlauf auf dieselbe Weise anfassen.
    '''
    ''' Die Geometrie ist das Feld, das <c>EditorViewModel.GradientGeometry</c> liefert, in
    ''' Anzeige-Prozent: Start X/Y, Ende X/Y, Stauchung, Uebergang in Prozent, 1 = radial,
    ''' 1 = umgekehrt. Die Greiftoleranz (je Achse in Prozent) ist zugleich der Massstab der
    ''' Ellipsenrechnung; Treffertest und Ziehen muessen denselben benutzen, sonst springt der Wert
    ''' beim Anfassen.</summary>
    Public NotInheritable Class MaskGradientHandles

        Private Sub New()
        End Sub

        ''' <summary>Kein Griff getroffen.</summary>
        Public Const NoHandle As Integer = -1
        ''' <summary>Startpunkt (beim radialen Verlauf die Mitte).</summary>
        Public Const StartHandle As Integer = 0
        ''' <summary>Endpunkt.</summary>
        Public Const EndHandle As Integer = 1
        ''' <summary>Der ganze Verlauf: Achse oder Innenbereich.</summary>
        Public Const MoveHandle As Integer = 2
        ''' <summary>Uebergang: Strich beim linearen, innere Ellipse beim radialen Verlauf.</summary>
        Public Const TransitionHandle As Integer = 3
        ''' <summary>Stauchung des radialen Verlaufs.</summary>
        Public Const SqueezeHandleIndex As Integer = 4

        ''' <summary>Welcher Griff liegt unter dem Punkt? Die Reihenfolge der Pruefung ist die ganze
        ''' Funktion: Endpunkt vor Startpunkt, Stauchung vor innerer Ellipse, Uebergang vor Achse,
        ''' Innenbereich zuletzt.</summary>
        Public Shared Function HitTest(geo As Double(), xPercent As Double, yPercent As Double,
                                       slopXPercent As Double, slopYPercent As Double) As Integer
            If geo Is Nothing OrElse geo.Length < 7 Then Return NoHandle
            If Math.Abs(xPercent - geo(2)) <= slopXPercent AndAlso Math.Abs(yPercent - geo(3)) <= slopYPercent Then
                Return EndHandle
            ElseIf Math.Abs(xPercent - geo(0)) <= slopXPercent AndAlso Math.Abs(yPercent - geo(1)) <= slopYPercent Then
                ' Der Startpunkt gewinnt NICHT gegen den Endpunkt: bei einem ganz kurzen Verlauf
                ' liegen beide fast aufeinander, und der Endpunkt ist der, den man dann meint.
                Return StartHandle
            ElseIf IsOnSqueezeHandle(geo, xPercent, yPercent, slopXPercent, slopYPercent) Then
                ' VOR der inneren Ellipse pruefen: der Griff liegt auf der aeusseren, und bei
                ' schmalem Uebergang liegen beide dicht beieinander - dann meint man den Griff.
                Return SqueezeHandleIndex
            ElseIf IsOnInnerEllipse(geo, xPercent, yPercent, slopXPercent, slopYPercent) Then
                Return TransitionHandle
            ElseIf IsOnTransitionLine(geo, xPercent, yPercent, slopXPercent, slopYPercent) Then
                ' VOR der Achse pruefen: die Striche liegen auf ihr, sonst gewaenne immer das
                ' Verschieben des ganzen Verlaufs und der Uebergang waere nie greifbar.
                Return TransitionHandle
            ElseIf IsOnGradientAxis(geo, xPercent, yPercent, slopXPercent, slopYPercent) Then
                Return MoveHandle
            ElseIf IsInGradientArea(geo, xPercent, yPercent, slopXPercent, slopYPercent) Then
                ' Innerhalb der Maske ziehen VERSCHIEBT sie. Vorher legte jeder Zug daneben einen
                ' neuen Verlauf an - der bestehende war dann nur noch ueber die Achse zu fassen,
                ' einen Strich von wenigen Pixeln Breite.
                Return MoveHandle
            End If
            Return NoHandle
        End Function

        ''' <summary>Liegt der Punkt INNERHALB der Maske? Beim radialen Verlauf heisst das: in der
        ''' aeusseren Ellipse. Beim linearen gibt es keine geschlossene Flaeche - er reicht ueber
        ''' das ganze Bild -, deshalb gilt dort das BAND zwischen den beiden Uebergangsstrichen:
        ''' das ist der Bereich, den das Overlay als "der Verlauf" zeigt. Wer weiter draussen zieht,
        ''' meint einen neuen Verlauf, nicht diesen.</summary>
        Public Shared Function IsInGradientArea(geo As Double(), xPercent As Double, yPercent As Double,
                                                slopXPercent As Double, slopYPercent As Double) As Boolean
            If geo Is Nothing OrElse geo.Length < 7 Then Return False
            If geo(6) > 0.5 Then
                Dim axisLength As Double
                Dim r = NormalizedEllipseRadius(geo, xPercent, yPercent, slopXPercent, slopYPercent, axisLength)
                Return r >= 0.0 AndAlso r <= 1.0
            End If
            Dim ax = geo(0), ay = geo(1), bx = geo(2), by = geo(3)
            Dim dx = bx - ax, dy = by - ay
            Dim len2 = dx * dx + dy * dy
            If len2 < 0.000001 Then Return False
            Dim mx = (ax + bx) / 2.0, my = (ay + by) / 2.0
            Dim t = ((xPercent - mx) * dx + (yPercent - my) * dy) / len2
            Return Math.Abs(t) <= Math.Max(0.02, Math.Min(100.0, geo(5)) / 200.0)
        End Function

        ''' <summary>Normierter Ellipsenradius des Punktes: 1 = auf der Aussenkante, 0 = im
        ''' Mittelpunkt. Gerechnet wird in SLOP-EINHEITEN (beide Achsen durch ihre eigene Toleranz
        ''' geteilt) - Prozent auf einer 3:2-Kante sind in X und Y verschieden lang, und eine
        ''' Ellipsenrechnung in solchen Koordinaten waere schief. Eine Laengeneinheit entspricht
        ''' danach genau der Greiftoleranz.</summary>
        Public Shared Function NormalizedEllipseRadius(geo As Double(), xPercent As Double, yPercent As Double,
                                                       slopXPercent As Double, slopYPercent As Double,
                                                       ByRef scaledAxisLength As Double) As Double
            scaledAxisLength = 0.0
            If slopXPercent <= 0.0 OrElse slopYPercent <= 0.0 Then Return -1.0
            Dim ax = geo(0) / slopXPercent, ay = geo(1) / slopYPercent
            Dim bx = geo(2) / slopXPercent, by = geo(3) / slopYPercent
            Dim px = xPercent / slopXPercent, py = yPercent / slopYPercent
            Dim dx = bx - ax, dy = by - ay
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.0001 Then Return -1.0
            scaledAxisLength = axisLength
            Dim ex = dx / axisLength, ey = dy / axisLength
            Dim vx = px - ax, vy = py - ay
            Dim u = vx * ex + vy * ey
            Dim v = -vx * ey + vy * ex
            Dim minorHalfAxis = Math.Max(0.05, geo(4)) * axisLength
            Return Math.Sqrt((u / axisLength) * (u / axisLength) + (v / minorHalfAxis) * (v / minorHalfAxis))
        End Function

        ''' <summary>Der Griff fuer die STAUCHUNG: er sitzt auf der Ellipse quer zur Achse, dort wo
        ''' die zweite Halbachse endet. Rueckgabe in Prozentkoordinaten, Nothing wenn es ihn nicht
        ''' gibt (kein radialer Verlauf oder Achse zu kurz).
        '''
        ''' Gerechnet wird im NORMIERTEN Raum: Prozent-x und Prozent-y beziehen sich auf
        ''' verschiedene Pixelmasse, ein "senkrecht" in Prozent waere im Bild schief. Denselben
        ''' Massstab benutzen Trefferpruefung und Zeichnung, sonst springt der Griff beim
        ''' Anfassen.</summary>
        Public Shared Function SqueezeHandle(geo As Double(), slopXPercent As Double, slopYPercent As Double) As Double()
            If geo Is Nothing OrElse geo.Length < 7 OrElse geo(6) <= 0.5 Then Return Nothing
            If slopXPercent <= 0.0 OrElse slopYPercent <= 0.0 Then Return Nothing
            Dim ax = geo(0) / slopXPercent, ay = geo(1) / slopYPercent
            Dim bx = geo(2) / slopXPercent, by = geo(3) / slopYPercent
            Dim dx = bx - ax, dy = by - ay
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.0001 Then Return Nothing
            Dim ex = dx / axisLength, ey = dy / axisLength
            ' Senkrecht zur Achse, Laenge gleich der zweiten Halbachse.
            Dim minorHalfAxis = Math.Max(0.05, geo(4)) * axisLength
            Dim px = ax - ey * minorHalfAxis
            Dim py = ay + ex * minorHalfAxis
            Return New Double() {px * slopXPercent, py * slopYPercent}
        End Function

        Private Shared Function IsOnSqueezeHandle(geo As Double(), xPercent As Double, yPercent As Double,
                                                  slopXPercent As Double, slopYPercent As Double) As Boolean
            Dim g = SqueezeHandle(geo, slopXPercent, slopYPercent)
            If g Is Nothing Then Return False
            Return Math.Abs(xPercent - g(0)) <= slopXPercent AndAlso Math.Abs(yPercent - g(1)) <= slopYPercent
        End Function

        ''' <summary>Die Stauchung, die sich aus einer Zeigerposition ergibt: der Abstand QUER zur
        ''' Achse, gemessen in Vielfachen der Achsenlaenge. Geklemmt auf denselben Bereich wie der
        ''' Regler - sonst liesse sich mit der Maus etwas einstellen, das der Regler nicht anzeigen
        ''' kann. -1 ohne Achse.</summary>
        Public Shared Function SqueezeFromPointer(geo As Double(), xPercent As Double, yPercent As Double,
                                                  slopXPercent As Double, slopYPercent As Double) As Double
            If geo Is Nothing OrElse geo.Length < 7 Then Return -1.0
            If slopXPercent <= 0.0 OrElse slopYPercent <= 0.0 Then Return -1.0
            Dim ax = geo(0) / slopXPercent, ay = geo(1) / slopYPercent
            Dim bx = geo(2) / slopXPercent, by = geo(3) / slopYPercent
            Dim dx = bx - ax, dy = by - ay
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.0001 Then Return -1.0
            Dim ex = dx / axisLength, ey = dy / axisLength
            Dim vx = xPercent / slopXPercent - ax, vy = yPercent / slopYPercent - ay
            Dim across = Math.Abs(-vx * ey + vy * ex)
            Return Math.Max(0.05, Math.Min(4.0, across / axisLength))
        End Function

        ''' <summary>Der Uebergang des RADIALEN Verlaufs aus der Zeigerposition: der normierte Radius
        ''' des Zeigers IST die innere Grenze. Umkehrung der Zeichnung (innen = 1 - Uebergang/100);
        ''' Untergrenze 2. -1 ohne Achse.</summary>
        Public Shared Function RadialTransitionFromPointer(geo As Double(), xPercent As Double, yPercent As Double,
                                                           slopXPercent As Double, slopYPercent As Double) As Double
            If geo Is Nothing OrElse geo.Length < 7 Then Return -1.0
            Dim axisLength As Double
            Dim r = NormalizedEllipseRadius(geo, xPercent, yPercent, slopXPercent, slopYPercent, axisLength)
            If r < 0.0 Then Return -1.0
            Return Math.Max(2.0, Math.Min(100.0, (1.0 - Math.Max(0.02, Math.Min(0.98, r))) * 100.0))
        End Function

        ''' <summary>Der Uebergang des LINEAREN Verlaufs aus der Zeigerposition: der Abstand von der
        ''' Achsenmitte ENTLANG der Achse bestimmt die Breite. Umkehrung der Zeichnung (Strich bei
        ''' Anteil Uebergang/200): Uebergang = Anteil mal 200. Verhaeltnisse entlang einer Geraden
        ''' bleiben bei Drehung und Zuschnitt erhalten, deshalb darf das im ANZEIGERAUM gerechnet
        ''' werden. Untergrenze 2 statt 0: bei 0 faellt die Rampe auf eine harte Kante zusammen,
        ''' und die beiden Striche laegen aufeinander. -1 ohne Achse.</summary>
        Public Shared Function LinearTransitionFromPointer(geo As Double(), xPercent As Double, yPercent As Double) As Double
            If geo Is Nothing OrElse geo.Length < 4 Then Return -1.0
            Dim dx = geo(2) - geo(0), dy = geo(3) - geo(1)
            Dim len2 = dx * dx + dy * dy
            If len2 < 0.000001 Then Return -1.0
            Dim mx = (geo(0) + geo(2)) / 2.0, my = (geo(1) + geo(3)) / 2.0
            Dim t = ((xPercent - mx) * dx + (yPercent - my) * dy) / len2
            Return Math.Max(2.0, Math.Min(100.0, Math.Abs(t) * 200.0))
        End Function

        ''' <summary>Grenzen der Regler eines Verlaufs, wie sie Griffe und Regler gemeinsam einhalten.</summary>
        Public Const MinRadiusRatio As Double = 0.05
        Public Const MaxRadiusRatio As Double = 4.0

        ''' <summary>Winkel der Verlaufsachse in Grad (0 bis unter 360, gerundet), gerechnet in PIXELN
        ''' der Quelle (nicht in Prozent, sonst verzerrt das Seitenverhaeltnis die Anzeige). 0 ohne
        ''' Verlauf.</summary>
        Public Shared Function AxisAngleDegrees(component As MaskComponent, sourceWidth As Integer, sourceHeight As Integer) As Double
            If component Is Nothing OrElse Not component.IsGradient Then Return 0
            Dim dx = (component.GradientEndXPercent - component.GradientStartXPercent) / 100.0 * sourceWidth
            Dim dy = (component.GradientEndYPercent - component.GradientStartYPercent) / 100.0 * sourceHeight
            Dim degrees = Math.Atan2(dy, dx) * 180.0 / Math.PI
            If degrees < 0 Then degrees += 360.0
            Return Math.Round(degrees)
        End Function

        ''' <summary>Dreht die Verlaufsachse um ihren Startpunkt auf den Winkel (Grad, in Pixeln der
        ''' Quelle); die Laenge bleibt. False ohne Verlauf oder Achse.</summary>
        Public Shared Function RotateAxis(component As MaskComponent, degrees As Double, sourceWidth As Integer, sourceHeight As Integer) As Boolean
            If component Is Nothing OrElse Not component.IsGradient Then Return False
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return False
            Dim dx = (component.GradientEndXPercent - component.GradientStartXPercent) / 100.0 * sourceWidth
            Dim dy = (component.GradientEndYPercent - component.GradientStartYPercent) / 100.0 * sourceHeight
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.0001 Then Return False
            Dim radians = degrees * Math.PI / 180.0
            component.GradientEndXPercent = component.GradientStartXPercent + Math.Cos(radians) * axisLength / sourceWidth * 100.0
            component.GradientEndYPercent = component.GradientStartYPercent + Math.Sin(radians) * axisLength / sourceHeight * 100.0
            Return True
        End Function

        ''' <summary>Liegt der Punkt auf der INNEREN Ellipse des radialen Verlaufs - der Grenze, ab
        ''' der die Deckung abfaellt? Sie sitzt beim normierten Radius (1 - Uebergang/100), genau
        ''' dort, wo das Overlay sie zeichnet. Unter 0,02 zeichnet das Overlay sie nicht mehr, dann
        ''' gibt es auch nichts zu greifen.</summary>
        Private Shared Function IsOnInnerEllipse(geo As Double(), xPercent As Double, yPercent As Double,
                                                 slopXPercent As Double, slopYPercent As Double) As Boolean
            If geo Is Nothing OrElse geo.Length < 7 OrElse geo(6) <= 0.5 Then Return False
            Dim inner = 1.0 - Math.Max(0.0, Math.Min(100.0, geo(5))) / 100.0
            If inner <= 0.02 Then Return False
            Dim axisLength As Double
            Dim r = NormalizedEllipseRadius(geo, xPercent, yPercent, slopXPercent, slopYPercent, axisLength)
            If r < 0.0 Then Return False
            Return Math.Abs(r - inner) * axisLength <= 1.0
        End Function

        ''' <summary>Liegt der Punkt auf einem der beiden Uebergangsstriche? Die sitzen auf der Achse
        ''' bei plusminus (Achsenlaenge mal Uebergang/200) um die Mitte - genau dort, wo sie das
        ''' Overlay zeichnet. NUR beim linearen Verlauf: der radiale zeigt statt der Striche eine
        ''' innere Ellipse.</summary>
        Private Shared Function IsOnTransitionLine(geo As Double(), xPercent As Double, yPercent As Double,
                                                   slopXPercent As Double, slopYPercent As Double) As Boolean
            If geo Is Nothing OrElse geo.Length < 7 OrElse geo(6) > 0.5 Then Return False
            Dim ax = geo(0), ay = geo(1), bx = geo(2), by = geo(3)
            Dim dx = bx - ax, dy = by - ay
            If dx * dx + dy * dy < 0.000001 Then Return False
            Dim mx = (ax + bx) / 2.0, my = (ay + by) / 2.0
            Dim share = Math.Max(0.0, Math.Min(1.0, geo(5) / 100.0)) / 2.0
            For Each sign In New Double() {-1.0, 1.0}
                Dim px = mx + dx * share * sign
                Dim py = my + dy * share * sign
                If Math.Abs(xPercent - px) <= slopXPercent AndAlso Math.Abs(yPercent - py) <= slopYPercent Then Return True
            Next
            Return False
        End Function

        ''' <summary>Liegt der Punkt auf der Verbindungslinie der beiden Griffe? Dann fasst man den
        ''' Verlauf als Ganzes an.</summary>
        Private Shared Function IsOnGradientAxis(geo As Double(), xPercent As Double, yPercent As Double,
                                                 slopXPercent As Double, slopYPercent As Double) As Boolean
            Dim ax = geo(0), ay = geo(1), bx = geo(2), by = geo(3)
            Dim dx = bx - ax, dy = by - ay
            Dim len2 = dx * dx + dy * dy
            If len2 < 0.000001 Then Return False
            Dim t = ((xPercent - ax) * dx + (yPercent - ay) * dy) / len2
            If t < 0.0 OrElse t > 1.0 Then Return False
            Dim px = ax + dx * t, py = ay + dy * t
            ' Die Toleranz ist in X und Y verschieden gross (Prozent auf verschiedenen Kanten),
            ' deshalb wird der Abstand vor dem Vergleich auf sie normiert.
            Dim nx = (xPercent - px) / Math.Max(0.0001, slopXPercent)
            Dim ny = (yPercent - py) / Math.Max(0.0001, slopYPercent)
            Return nx * nx + ny * ny <= 1.0
        End Function

    End Class

End Namespace
