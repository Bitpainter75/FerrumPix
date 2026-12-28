Imports System
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Griffe eines Verlaufs (linear und radial): welcher Griff unter dem Zeiger liegt und
    ''' welche Werte ein Zug an ihm ergibt. Gemeinsam fuer den Editor und die Arbeitsflaeche zum
    ''' Zusammenfuegen (Masken je Aufnahme), damit beide denselben Verlauf auf dieselbe Weise anfassen.
    '''
    ''' Die Geometrie ist das Feld, das <c>EditorViewModel.GradientGeometry</c> liefert, in
    ''' Anzeige-Prozent: Start X/Y, Ende X/Y, Stauchung, Uebergang in Prozent, 1 = radial,
    ''' 1 = umgekehrt. Ein LINEARER Verlauf traegt dahinter seine drei Linien (<see cref="LinearGeometry"/>).
    ''' Die Greiftoleranz (je Achse in Prozent) ist zugleich der Massstab der
    ''' Ellipsenrechnung; Treffertest und Ziehen muessen denselben benutzen, sonst springt der Wert
    ''' beim Anfassen.</summary>
    Public NotInheritable Class MaskGradientHandles

        Private Sub New()
        End Sub

        ''' <summary>Kein Griff getroffen.</summary>
        Public Const NoHandle As Integer = -1
        ''' <summary>Beim radialen Verlauf die Mitte, beim linearen die Grenzlinie am Anfang.</summary>
        Public Const StartHandle As Integer = 0
        ''' <summary>Beim radialen Verlauf der Endpunkt, beim linearen die Grenzlinie am Ende.</summary>
        Public Const EndHandle As Integer = 1
        ''' <summary>Der ganze Verlauf: Innenbereich, beim linearen die Flaeche zwischen den Grenzlinien.</summary>
        Public Const MoveHandle As Integer = 2
        ''' <summary>Uebergang des radialen Verlaufs: die innere Ellipse.</summary>
        Public Const TransitionHandle As Integer = 3
        ''' <summary>Stauchung des radialen Verlaufs.</summary>
        Public Const SqueezeHandleIndex As Integer = 4
        ''' <summary>Mittellinie des linearen Verlaufs: dreht ihn um seine Mitte.</summary>
        Public Const RotateHandle As Integer = 5

        ''' <summary>Ab hier stehen in der Geometrie eines linearen Verlaufs seine drei Linien, je zwei
        ''' Punkte: Grenze am Anfang, Mittellinie, Grenze am Ende. Danach die Mitte.</summary>
        Public Const StartLineIndex As Integer = 8
        Public Const MiddleLineIndex As Integer = 12
        Public Const EndLineIndex As Integer = 16
        Public Const CenterIndex As Integer = 20
        Public Const LinearGeometryLength As Integer = 22

        ''' <summary>Kleinster Anteil des Uebergangs an der Achse; darunter rechnet auch der Kern nicht.</summary>
        Public Const MinTransitionShare As Double = 0.02

        ''' <summary>Breite des Uebergangs als Anteil der Achse, geklemmt wie im Rechenkern.</summary>
        Public Shared Function TransitionShare(featherPercent As Double) As Double
            Return Math.Max(MinTransitionShare, Math.Min(1.0, featherPercent / 100.0))
        End Function

        ''' <summary>Ergaenzt die Geometrie eines linearen Verlaufs um seine drei Linien. Gerechnet wird in
        ''' PUNKTEN DER QUELLE, wo der Verlauf wirkt, und erst dann abgebildet
        ''' (<paramref name="project"/>: Quellprozent zu Anzeigeprozent, auch neben dem Bild). So liegen
        ''' die Linien auch in einem gedrehten, gespiegelten oder perspektivisch verzogenen Bild genau
        ''' dort, wo die Wirkung beginnt und endet. Je Linie reichen zwei Punkte, gezeichnet und
        ''' gegriffen wird die ganze Gerade. Unveraendert ohne Achse oder Abbildung.</summary>
        Public Shared Function LinearGeometry(geo As Double(), component As MaskComponent,
                                              sourceWidth As Integer, sourceHeight As Integer,
                                              project As Func(Of Double, Double, SKPoint?)) As Double()
            If geo Is Nothing OrElse component Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return geo
            Dim ax = component.GradientStartXPercent / 100.0 * sourceWidth, ay = component.GradientStartYPercent / 100.0 * sourceHeight
            Dim bx = component.GradientEndXPercent / 100.0 * sourceWidth, by = component.GradientEndYPercent / 100.0 * sourceHeight
            Dim dx = bx - ax, dy = by - ay
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.001 Then Return geo
            Dim half = TransitionShare(component.GradientFeatherPercent) / 2.0
            Dim reach = Math.Max(sourceWidth, sourceHeight) * 0.1
            Dim px = -dy / axisLength * reach, py = dx / axisLength * reach
            Dim result(LinearGeometryLength - 1) As Double
            Array.Copy(geo, result, Math.Min(geo.Length, StartLineIndex))
            Dim target = StartLineIndex
            For Each share In New Double() {0.5 - half, 0.5, 0.5 + half}
                For Each side In New Double() {-1.0, 1.0}
                    Dim p = project((ax + dx * share + px * side) / sourceWidth * 100.0,
                                    (ay + dy * share + py * side) / sourceHeight * 100.0)
                    If Not p.HasValue Then Return geo
                    result(target) = p.Value.X
                    result(target + 1) = p.Value.Y
                    target += 2
                Next
            Next
            Dim middle = project((ax + bx) / 2.0 / sourceWidth * 100.0, (ay + by) / 2.0 / sourceHeight * 100.0)
            If Not middle.HasValue Then Return geo
            result(CenterIndex) = middle.Value.X
            result(CenterIndex + 1) = middle.Value.Y
            Return result
        End Function

        ''' <summary>Traegt die Geometrie die drei Linien eines linearen Verlaufs?</summary>
        Public Shared Function HasLinearLines(geo As Double()) As Boolean
            Return geo IsNot Nothing AndAlso geo.Length >= LinearGeometryLength AndAlso geo(6) <= 0.5
        End Function

        ''' <summary>Rechnet die Geometrie von Prozent in Punkte des dargestellten Bildes.</summary>
        Public Shared Function ToPixels(geo As Double(), width As Double, height As Double) As Double()
            If geo Is Nothing Then Return Nothing
            Dim result = CType(geo.Clone(), Double())
            For i = 0 To geo.Length - 1
                If i >= 4 AndAlso i < StartLineIndex Then Continue For
                result(i) = geo(i) / 100.0 * If(i Mod 2 = 0, width, height)
            Next
            Return result
        End Function

        ''' <summary>Welcher Griff liegt unter dem Punkt? Die Reihenfolge der Pruefung ist die ganze
        ''' Funktion. Radial: Endpunkt vor Startpunkt, Stauchung vor innerer Ellipse, Innenbereich
        ''' zuletzt. Linear: siehe <see cref="HitTestLinear"/>.</summary>
        Public Shared Function HitTest(geo As Double(), xPercent As Double, yPercent As Double,
                                       slopXPercent As Double, slopYPercent As Double) As Integer
            If geo Is Nothing OrElse geo.Length < 7 Then Return NoHandle
            If geo(6) <= 0.5 Then Return HitTestLinear(geo, xPercent, yPercent, slopXPercent, slopYPercent)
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

        ''' <summary>Abstand des Punktes von der Geraden durch zwei Punkte der Geometrie, in
        ''' Vielfachen der Greiftoleranz und mit Vorzeichen (auf welcher Seite er liegt).</summary>
        Private Shared Function SignedLineDistance(geo As Double(), index As Integer, xPercent As Double, yPercent As Double,
                                                   slopXPercent As Double, slopYPercent As Double) As Double
            Dim x1 = geo(index) / slopXPercent, y1 = geo(index + 1) / slopYPercent
            Dim dx = geo(index + 2) / slopXPercent - x1, dy = geo(index + 3) / slopYPercent - y1
            Dim length = Math.Sqrt(dx * dx + dy * dy)
            If length < 0.000001 Then Return Double.MaxValue
            Return (dx * (yPercent / slopYPercent - y1) - dy * (xPercent / slopXPercent - x1)) / length
        End Function

        ''' <summary>Treffertest des linearen Verlaufs ueber die GANZE Laenge seiner drei Linien.
        '''
        ''' Ausserhalb des Verlaufs zaehlt die naehere Grenzlinie mit der vollen Greiftoleranz. Innen
        ''' bekommt jede Linie hoechstens ein Drittel des Abstands zur naechsten, damit dazwischen immer
        ''' Flaeche zum Verschieben bleibt. Ist der Verlauf dafuer zu schmal, gehoert der Streifen um die
        ''' Mitte der Mittellinie, und die Grenzen fasst man von aussen. Auf der Mittellinie nahe am
        ''' Drehpunkt wird verschoben: dort spraenge der Winkel bei jedem Punkt Weg.</summary>
        Private Shared Function HitTestLinear(geo As Double(), xPercent As Double, yPercent As Double,
                                              slopXPercent As Double, slopYPercent As Double) As Integer
            If Not HasLinearLines(geo) OrElse slopXPercent <= 0.0 OrElse slopYPercent <= 0.0 Then Return NoHandle
            Const narrowHalf As Double = 2.0 / 3.0
            Const narrowReach As Double = narrowHalf / 3.0
            Const pivotReach As Double = 1.5
            Dim toStart = SignedLineDistance(geo, StartLineIndex, xPercent, yPercent, slopXPercent, slopYPercent)
            Dim toMiddle = Math.Abs(SignedLineDistance(geo, MiddleLineIndex, xPercent, yPercent, slopXPercent, slopYPercent))
            Dim toEnd = SignedLineDistance(geo, EndLineIndex, xPercent, yPercent, slopXPercent, slopYPercent)
            Dim half = Math.Abs(toStart - toEnd) / 2.0
            Dim inside = Math.Sign(toStart) * Math.Sign(toEnd) <= 0
            toStart = Math.Abs(toStart)
            toEnd = Math.Abs(toEnd)
            Dim cx = (xPercent - geo(CenterIndex)) / slopXPercent, cy = (yPercent - geo(CenterIndex + 1)) / slopYPercent
            Dim onMiddle = If(cx * cx + cy * cy <= pivotReach * pivotReach, MoveHandle, RotateHandle)
            If half < narrowHalf Then
                If inside OrElse toMiddle <= narrowReach Then Return onMiddle
            ElseIf inside Then
                Dim reach = Math.Min(1.0, half / 3.0)
                If toEnd <= reach Then Return EndHandle
                If toStart <= reach Then Return StartHandle
                If toMiddle <= reach Then Return onMiddle
                Return MoveHandle
            End If
            If Math.Min(toStart, toEnd) > 1.0 Then Return NoHandle
            Return If(toEnd <= toStart, EndHandle, StartHandle)
        End Function

        ''' <summary>Liegt der Punkt in der aeusseren Ellipse des radialen Verlaufs?</summary>
        Private Shared Function IsInGradientArea(geo As Double(), xPercent As Double, yPercent As Double,
                                                 slopXPercent As Double, slopYPercent As Double) As Boolean
            Dim axisLength As Double
            Dim r = NormalizedEllipseRadius(geo, xPercent, yPercent, slopXPercent, slopYPercent, axisLength)
            Return r >= 0.0 AndAlso r <= 1.0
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

    ''' <summary>Ein Zug an einem LINEAREN Verlauf: merkt den Stand beim Anfassen und rechnet jede
    ''' Bewegung von dort aus, in Punkten der Quelle. Gemeinsam fuer den Editor und die
    ''' Arbeitsflaeche zum Zusammenfuegen.</summary>
    Public NotInheritable Class LinearGradientDrag

        Private ReadOnly _handle As Integer
        Private ReadOnly _width As Integer, _height As Integer
        Private ReadOnly _startX As Double, _startY As Double, _endX As Double, _endY As Double
        Private ReadOnly _share As Double
        Private ReadOnly _grabX As Double, _grabY As Double
        Private ReadOnly _brushLeft As Integer, _brushTop As Integer, _brushRight As Integer, _brushBottom As Integer

        ''' <summary><paramref name="grabXPercent"/> und <paramref name="grabYPercent"/>: der Druckpunkt
        ''' in Prozent der Quelle.</summary>
        Public Sub New(component As MaskComponent, sourceWidth As Integer, sourceHeight As Integer,
                       handle As Integer, grabXPercent As Double, grabYPercent As Double)
            _handle = handle
            _width = sourceWidth
            _height = sourceHeight
            _startX = component.GradientStartXPercent / 100.0 * sourceWidth
            _startY = component.GradientStartYPercent / 100.0 * sourceHeight
            _endX = component.GradientEndXPercent / 100.0 * sourceWidth
            _endY = component.GradientEndYPercent / 100.0 * sourceHeight
            _share = MaskGradientHandles.TransitionShare(component.GradientFeatherPercent)
            _grabX = grabXPercent / 100.0 * sourceWidth
            _grabY = grabYPercent / 100.0 * sourceHeight
            _brushLeft = component.BrushLeft
            _brushTop = component.BrushTop
            _brushRight = component.BrushRight
            _brushBottom = component.BrushBottom
        End Sub

        ''' <summary>Setzt den Verlauf auf den Zeiger (Prozent der Quelle). False, wenn sich daraus nichts
        ''' ergibt; der Bestandteil bleibt dann unberuehrt.</summary>
        Public Function Apply(component As MaskComponent, xPercent As Double, yPercent As Double, snap As Boolean) As Boolean
            Dim dx = _endX - _startX, dy = _endY - _startY
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If component Is Nothing OrElse _width <= 0 OrElse _height <= 0 OrElse axisLength < 0.001 Then Return False
            Dim x = xPercent / 100.0 * _width, y = yPercent / 100.0 * _height
            Dim ex = dx / axisLength, ey = dy / axisLength
            Dim mx = (_startX + _endX) / 2.0, my = (_startY + _endY) / 2.0
            Select Case _handle
                Case MaskGradientHandles.StartHandle, MaskGradientHandles.EndHandle
                    ' Die gefasste Grenze wandert entlang der Achse, die andere bleibt stehen. Solange
                    ' der Uebergang auf die Achse passt, behaelt sie ihre Laenge und der Reglerwert folgt
                    ' der Breite; darueber hinaus waechst sie bei 100 Prozent mit.
                    Dim way = (x - _grabX) * ex + (y - _grabY) * ey
                    Dim near = -axisLength * _share / 2.0, far = axisLength * _share / 2.0
                    Dim minimum = axisLength * MaskGradientHandles.MinTransitionShare
                    If _handle = MaskGradientHandles.StartHandle Then
                        near = Math.Min(near + way, far - minimum)
                    Else
                        far = Math.Max(far + way, near + minimum)
                    End If
                    Dim width = far - near
                    Dim newLength = Math.Max(axisLength, width)
                    Dim center = (near + far) / 2.0
                    SetAxis(component, mx + ex * center, my + ey * center, ex, ey, newLength)
                    component.GradientFeatherPercent = Math.Max(MaskGradientHandles.MinTransitionShare * 100.0,
                                                                Math.Min(100.0, width / newLength * 100.0))
                Case MaskGradientHandles.RotateHandle
                    ' Relativ zum Druckpunkt, sonst spraenge der Verlauf beim Anfassen auf den Zeiger.
                    If (x - mx) * (x - mx) + (y - my) * (y - my) < 1.0 Then Return False
                    Dim angle = Math.Atan2(dy, dx) + Math.Atan2(y - my, x - mx) - Math.Atan2(_grabY - my, _grabX - mx)
                    If snap Then angle = Math.Round(angle / (Math.PI / 12.0)) * (Math.PI / 12.0)
                    SetAxis(component, mx, my, Math.Cos(angle), Math.Sin(angle), axisLength)
                Case MaskGradientHandles.MoveHandle
                    SetAxis(component, mx + x - _grabX, my + y - _grabY, ex, ey, axisLength)
                    ' Die Pinselkorrektur wandert mit, absolut vom gemerkten Rechteck aus.
                    If component.HasBrushCorrection Then
                        Dim shiftX = CInt(Math.Round(x - _grabX)), shiftY = CInt(Math.Round(y - _grabY))
                        component.BrushLeft = _brushLeft + shiftX
                        component.BrushTop = _brushTop + shiftY
                        component.BrushRight = _brushRight + shiftX
                        component.BrushBottom = _brushBottom + shiftY
                    End If
                Case Else
                    Return False
            End Select
            Return True
        End Function

        Private Sub SetAxis(component As MaskComponent, centerX As Double, centerY As Double,
                            ex As Double, ey As Double, axisLength As Double)
            component.GradientStartXPercent = (centerX - ex * axisLength / 2.0) / _width * 100.0
            component.GradientStartYPercent = (centerY - ey * axisLength / 2.0) / _height * 100.0
            component.GradientEndXPercent = (centerX + ex * axisLength / 2.0) / _width * 100.0
            component.GradientEndYPercent = (centerY + ey * axisLength / 2.0) / _height * 100.0
        End Sub

    End Class

End Namespace
