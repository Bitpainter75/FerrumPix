Imports System
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Griffe eines Verlaufs (linear und radial): welcher Griff unter dem Zeiger liegt und
    ''' welche Werte ein Zug an ihm ergibt. Gemeinsam fuer den Editor und die Arbeitsflaeche zum
    ''' Zusammenfuegen (Masken je Aufnahme), damit beide denselben Verlauf auf dieselbe Weise anfassen.
    '''
    ''' Die Geometrie ist das Feld, das <c>EditorViewModel.GradientGeometry</c> liefert, in
    ''' Anzeige-Prozent: Start X/Y, Ende X/Y, Stauchung, Uebergang in Prozent, 1 = radial,
    ''' 1 = umgekehrt. Ein LINEARER Verlauf traegt dahinter seine drei Linien (<see cref="LinearGeometry"/>),
    ''' ein RADIALER in einem ungleichmaessig skalierten Bild seine schiefen Halbachsen
    ''' (<see cref="RadialGeometry"/>).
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
        ''' <summary>Mittellinie und Drehpunkte des linearen Verlaufs: drehen ihn um seine Mitte.</summary>
        Public Const RotateHandle As Integer = 5
        ''' <summary>Die inneren Linien eines beidseitigen Verlaufs.</summary>
        Public Const InnerStartHandle As Integer = 6
        Public Const InnerEndHandle As Integer = 7

        ''' <summary>Ab hier stehen in der Geometrie eines linearen Verlaufs seine drei Linien, je zwei
        ''' Punkte: Grenze am Anfang, Mittellinie, Grenze am Ende. Danach die Mitte.</summary>
        Public Const StartLineIndex As Integer = 8
        Public Const MiddleLineIndex As Integer = 12
        Public Const EndLineIndex As Integer = 16
        Public Const CenterIndex As Integer = 20
        Public Const LinearGeometryLength As Integer = 22
        ''' <summary>Ein BEIDSEITIGER Verlauf traegt dahinter die beiden inneren Linien, an denen das
        ''' Auslaufen beginnt. Die Grenzen am Anfang und am Ende sind dann seine aeusseren Linien.</summary>
        Public Const InnerStartLineIndex As Integer = 22
        Public Const InnerEndLineIndex As Integer = 26
        Public Const TwoSidedGeometryLength As Integer = 30

        ''' <summary>In der Geometrie eines radialen Verlaufs mit schiefen Halbachsen: das Ende der zweiten
        ''' Halbachse, dahinter die vierte Ecke des Rahmens (<see cref="Frame"/>).</summary>
        Public Const SideIndex As Integer = 8
        Public Const CornerIndex As Integer = 10
        Public Const SkewedRadialGeometryLength As Integer = 12

        ''' <summary>Der Rahmen eines Verlaufs in Anzeigeprozent: Startpunkt, Endpunkt, vierte Ecke, Ende der
        ''' zweiten Halbachse. Die zweite Halbachse steht in PUNKTEN DER QUELLE senkrecht auf der Achse,
        ''' beim linearen Verlauf so lang wie sie, beim radialen um die Stauchung kuerzer oder laenger.
        ''' Ein ungleichmaessig skaliertes oder perspektivisch verzogenes Bild macht daraus ein schiefes
        ''' Viereck. Nothing ohne Achse oder Abbildung.</summary>
        Public Shared Function Frame(component As MaskComponent, sourceWidth As Integer, sourceHeight As Integer,
                                     project As Func(Of Double, Double, SKPoint?)) As SKPoint()
            If component Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return Nothing
            Dim ax = component.GradientStartXPercent, ay = component.GradientStartYPercent
            Dim bx = component.GradientEndXPercent, by = component.GradientEndYPercent
            Dim dx = (bx - ax) / 100.0 * sourceWidth, dy = (by - ay) / 100.0 * sourceHeight
            If dx * dx + dy * dy < 0.000001 Then Return Nothing
            Dim ratio = If(component.IsRadialGradient, Math.Max(MinRadiusRatio, component.GradientRadiusRatio), 1.0)
            Dim sideX = -dy * ratio / sourceWidth * 100.0, sideY = dx * ratio / sourceHeight * 100.0
            Dim first = project(ax, ay), last = project(bx, by)
            Dim corner = project(bx + sideX, by + sideY), side = project(ax + sideX, ay + sideY)
            If Not (first.HasValue AndAlso last.HasValue AndAlso corner.HasValue AndAlso side.HasValue) Then Return Nothing
            Return New SKPoint() {first.Value, last.Value, corner.Value, side.Value}
        End Function

        ''' <summary>Steht die zweite Halbachse des Rahmens auch in der Anzeige senkrecht und im richtigen
        ''' Verhaeltnis auf der Achse? Dann genuegen Start- und Endpunkt, um den Verlauf zu zeichnen.
        ''' <paramref name="width"/> und <paramref name="height"/>: Masse der Anzeige in Punkten.</summary>
        Public Shared Function IsFrameUpright(frame As SKPoint(), component As MaskComponent, width As Double, height As Double) As Boolean
            Const tolerance As Double = 0.0005
            Dim ux = (frame(1).X - frame(0).X) * width, uy = (frame(1).Y - frame(0).Y) * height
            Dim vx = (frame(3).X - frame(0).X) * width, vy = (frame(3).Y - frame(0).Y) * height
            Dim cx = (frame(2).X - frame(1).X) * width, cy = (frame(2).Y - frame(1).Y) * height
            Dim ratio = If(component.IsRadialGradient, Math.Max(MinRadiusRatio, component.GradientRadiusRatio), 1.0)
            ' Ein gespiegeltes Bild dreht die Seite um, auf der die zweite Halbachse steht.
            Dim side = If(ux * vy - uy * vx < 0.0, -ratio, ratio)
            Dim allowed = tolerance * Math.Sqrt(ux * ux + uy * uy) * Math.Max(1.0, ratio)
            Return Math.Abs(vx + uy * side) <= allowed AndAlso Math.Abs(vy - ux * side) <= allowed AndAlso
                   Math.Abs(cx - vx) <= allowed AndAlso Math.Abs(cy - vy) <= allowed
        End Function

        ''' <summary>Die Abbildung vom Einheitskreis des Verlaufs (Achse = 1/0, zweite Halbachse = 0/1) auf
        ''' seinen Rahmen, mit <paramref name="scaleX"/> und <paramref name="scaleY"/> skaliert.</summary>
        Public Shared Function FrameMatrix(frame As SKPoint(), scaleX As Double, scaleY As Double) As SKMatrix
            Dim p = frame.Select(Function(f) New SKPoint(CSng(f.X * scaleX), CSng(f.Y * scaleY))).ToArray()
            ' Ein Parallelogramm bis auf Rundung ist eins; sonst entstuende daraus eine kleine Perspektive.
            Dim straight = New SKPoint(p(1).X + p(3).X - p(0).X, p(1).Y + p(3).Y - p(0).Y)
            Dim size = Math.Max(SKPoint.Distance(p(0), p(1)), SKPoint.Distance(p(0), p(3)))
            If SKPoint.Distance(straight, p(2)) <= size * 0.0005 Then
                Return New SKMatrix(p(1).X - p(0).X, p(3).X - p(0).X, p(0).X, p(1).Y - p(0).Y, p(3).Y - p(0).Y, p(0).Y, 0, 0, 1)
            End If
            Return ImageGeometryMapper.EinheitsquadratAufViereck(p(0), p(1), p(2), p(3))
        End Function

        ''' <summary>Ergaenzt die Geometrie eines radialen Verlaufs um seine schiefen Halbachsen, wenn die
        ''' Anzeige die Ellipse schert. Sonst unveraendert.</summary>
        Public Shared Function RadialGeometry(geo As Double(), component As MaskComponent,
                                              sourceWidth As Integer, sourceHeight As Integer,
                                              displayWidth As Integer, displayHeight As Integer,
                                              project As Func(Of Double, Double, SKPoint?)) As Double()
            If geo Is Nothing Then Return geo
            Dim points = Frame(component, sourceWidth, sourceHeight, project)
            If points Is Nothing OrElse IsFrameUpright(points, component, displayWidth, displayHeight) Then Return geo
            Dim result(SkewedRadialGeometryLength - 1) As Double
            Array.Copy(geo, result, Math.Min(geo.Length, SideIndex))
            result(SideIndex) = points(3).X
            result(SideIndex + 1) = points(3).Y
            result(CornerIndex) = points(2).X
            result(CornerIndex + 1) = points(2).Y
            Return result
        End Function

        ''' <summary>Traegt die Geometrie die schiefen Halbachsen eines radialen Verlaufs?</summary>
        Public Shared Function HasSkewedAxes(geo As Double()) As Boolean
            Return geo IsNot Nothing AndAlso geo.Length >= SkewedRadialGeometryLength AndAlso geo(6) > 0.5
        End Function

        ''' <summary>Die Abbildung vom Einheitskreis auf die schiefe Ellipse der Geometrie, in deren Einheiten.</summary>
        Public Shared Function SkewedMatrix(geo As Double()) As SKMatrix
            Return FrameMatrix(New SKPoint() {New SKPoint(CSng(geo(0)), CSng(geo(1))), New SKPoint(CSng(geo(2)), CSng(geo(3))),
                                              New SKPoint(CSng(geo(CornerIndex)), CSng(geo(CornerIndex + 1))),
                                              New SKPoint(CSng(geo(SideIndex)), CSng(geo(SideIndex + 1)))}, 1.0, 1.0)
        End Function

        ''' <summary>Der Punkt in Vielfachen der beiden schiefen Halbachsen. Nothing, wenn die Ellipse
        ''' entartet ist.</summary>
        Private Shared Function ToSkewedAxes(geo As Double(), xPercent As Double, yPercent As Double) As SKPoint?
            Dim inverse As SKMatrix
            If Not SkewedMatrix(geo).TryInvert(inverse) Then Return Nothing
            Return inverse.MapPoint(New SKPoint(CSng(xPercent), CSng(yPercent)))
        End Function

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
            Dim twoSided = component.GradientTwoSided
            Dim result(If(twoSided, TwoSidedGeometryLength, LinearGeometryLength) - 1) As Double
            Array.Copy(geo, result, Math.Min(geo.Length, StartLineIndex))
            ' Anteile der Achse in der Reihenfolge der Geometrie: Anfang, Mitte, Ende, innere Linien.
            Dim inner = 1.0 - half * 2.0
            Dim shares = If(twoSided, New Double() {-1.0, 0.0, 1.0, -inner, inner}, New Double() {0.5 - half, 0.5, 0.5 + half})
            Dim target = StartLineIndex
            For Each share In shares
                If target = CenterIndex Then target = InnerStartLineIndex
                For Each side In New Double() {-1.0, 1.0}
                    Dim p = project((ax + dx * share + px * side) / sourceWidth * 100.0,
                                    (ay + dy * share + py * side) / sourceHeight * 100.0)
                    If Not p.HasValue Then Return geo
                    result(target) = p.Value.X
                    result(target + 1) = p.Value.Y
                    target += 2
                Next
            Next
            Dim middleShare = If(twoSided, 0.0, 0.5)
            Dim middle = project((ax + dx * middleShare) / sourceWidth * 100.0, (ay + dy * middleShare) / sourceHeight * 100.0)
            If Not middle.HasValue Then Return geo
            result(CenterIndex) = middle.Value.X
            result(CenterIndex + 1) = middle.Value.Y
            Return result
        End Function

        ''' <summary>Traegt die Geometrie die drei Linien eines linearen Verlaufs?</summary>
        Public Shared Function HasLinearLines(geo As Double()) As Boolean
            Return geo IsNot Nothing AndAlso geo.Length >= LinearGeometryLength AndAlso geo(6) <= 0.5
        End Function

        ''' <summary>Laeuft der Verlauf dieser Geometrie nach beiden Seiten aus?</summary>
        Public Shared Function IsTwoSided(geo As Double()) As Boolean
            Return HasLinearLines(geo) AndAlso geo.Length >= TwoSidedGeometryLength
        End Function

        ''' <summary>Schaltet einen linearen Verlauf zwischen einseitig und beidseitig um. Auf der Seite,
        ''' auf der er auslaeuft, bleibt dabei alles, wo es ist: Beginn und Ende des Auslaufens liegen
        ''' vorher und nachher an derselben Stelle. Der Startpunkt wird zur Mitte des Streifens, dahinter
        ''' entsteht das Spiegelbild; zurueck geht es genauso, der Startpunkt bleibt. Liegt er neben dem
        ''' Bild, rueckt die Mitte auf den Bildrand, soweit der volle Bereich reicht, damit die
        ''' Mittellinie zu fassen ist.</summary>
        Public Shared Function SetTwoSided(component As MaskComponent, value As Boolean) As Boolean
            If component Is Nothing OrElse Not component.IsLinearGradient OrElse component.GradientTwoSided = value Then Return False
            component.GradientTwoSided = value
            Dim ax = component.GradientStartXPercent, ay = component.GradientStartYPercent
            Dim dx = component.GradientEndXPercent - ax, dy = component.GradientEndYPercent - ay
            Dim share = TransitionShare(component.GradientFeatherPercent)
            ' Beginn und Ende des Auslaufens als Anteile der bisherigen Achse, vom Startpunkt aus.
            Dim first = If(value, (1.0 - share) / 2.0, 1.0 - share), last = If(value, (1.0 + share) / 2.0, 1.0)
            Dim origin = 0.0
            If value Then
                Dim low = 0.0, high = 1.0
                For Each side In {(Start:=ax, Direction:=dx), (Start:=ay, Direction:=dy)}
                    If Math.Abs(side.Direction) < 0.000001 Then Continue For
                    Dim t1 = -side.Start / side.Direction, t2 = (100.0 - side.Start) / side.Direction
                    low = Math.Max(low, Math.Min(t1, t2))
                    high = Math.Min(high, Math.Max(t1, t2))
                Next
                If low <= high Then origin = Math.Min(low, first)
            End If
            first -= origin
            last -= origin
            ' Einseitig liegt das Auslaufen in der Mitte der Achse, beidseitig endet es an ihrem Ende.
            Dim length = If(value, last, first + last)
            component.GradientStartXPercent = ax + dx * origin
            component.GradientStartYPercent = ay + dy * origin
            component.GradientEndXPercent = ax + dx * (origin + length)
            component.GradientEndYPercent = ay + dy * (origin + length)
            component.GradientFeatherPercent = Math.Max(MinTransitionShare, Math.Min(1.0, (last - first) / length)) * 100.0
            Return True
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
        ''' zuletzt. Linear: siehe <see cref="HitTestLinear"/>. <paramref name="visibleArea"/>: der
        ''' sichtbare Teil des Bildes in den Einheiten der Geometrie (links, oben, rechts, unten), nach
        ''' dem sich die Drehpunkte richten; ohne Angabe das ganze Bild in Prozent.</summary>
        Public Shared Function HitTest(geo As Double(), xPercent As Double, yPercent As Double,
                                       slopXPercent As Double, slopYPercent As Double,
                                       Optional visibleArea As Double() = Nothing) As Integer
            If geo Is Nothing OrElse geo.Length < 7 Then Return NoHandle
            If geo(6) <= 0.5 Then Return HitTestLinear(geo, xPercent, yPercent, slopXPercent, slopYPercent, visibleArea)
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

        ''' <summary>Greiftoleranz beider Ansichten in Bildschirmpunkten, zugleich die Einheit der Masse
        ''' unten: sie stehen in Vielfachen davon und sind dadurch vom Zoom unabhaengig.</summary>
        Public Const GripScreenPoints As Double = 18.0

        ' Unter diesem Abstand liegen zwei Linien zu dicht fuer eigene Flaeche dazwischen, und so breit
        ' bleibt beim einseitigen Verlauf dann der Streifen um die Mittellinie.
        Private Const NarrowDistance As Double = 12.0 / GripScreenPoints
        Private Const NarrowReach As Double = NarrowDistance / 3.0

        ' Die Drehpunkte auf der Mittellinie: Abstand von der Mitte, Greifradius, geringster Abstand von
        ' der Mitte (naeher daran spraenge der Winkel bei jedem Punkt Weg) und Abstand vom Rand der
        ' sichtbaren Flaeche. Zwischen den Greifflaechen bleiben 52 Punkte zum Verschieben.
        Private Const PivotDistance As Double = 48.0 / GripScreenPoints
        Private Const PivotGrip As Double = 22.0 / GripScreenPoints
        Private Const PivotNearest As Double = 30.0 / GripScreenPoints
        Private Const PivotMargin As Double = 10.0 / GripScreenPoints

        ''' <summary>Der Abschnitt einer Geraden, der auf ein Rechteck faellt, als Vielfache ihrer
        ''' Richtung. False, wenn sie daran vorbeilaeuft.</summary>
        Public Shared Function ClipLine(x As Double, y As Double, dx As Double, dy As Double,
                                        left As Double, top As Double, right As Double, bottom As Double,
                                        ByRef low As Double, ByRef high As Double) As Boolean
            low = Double.NegativeInfinity
            high = Double.PositiveInfinity
            If dx * dx + dy * dy < 0.000000001 Then Return False
            For Each side In {(Origin:=x, Direction:=dx, First:=left, Last:=right), (Origin:=y, Direction:=dy, First:=top, Last:=bottom)}
                If Math.Abs(side.Direction) < 0.000000001 Then
                    If side.Origin < side.First OrElse side.Origin > side.Last Then Return False
                    Continue For
                End If
                Dim t1 = (side.First - side.Origin) / side.Direction, t2 = (side.Last - side.Origin) / side.Direction
                low = Math.Max(low, Math.Min(t1, t2))
                high = Math.Min(high, Math.Max(t1, t2))
            Next
            Return high > low
        End Function

        ''' <summary>Lage der beiden Drehpunkte auf der Mittellinie, als Abstand von der Mitte in
        ''' Vielfachen der Greiftoleranz. Ueblich ist je einer beiderseits der Mitte. Reicht die sichtbare
        ''' Linie auf einer Seite nicht weit genug, stehen beide auf der anderen, so nah an der Mitte wie
        ''' moeglich; ist auch dort kein Platz fuer zwei, fallen sie zu einem zusammen. False, wenn von
        ''' der Linie nichts zu sehen ist.</summary>
        Private Shared Function PlaceRotationPoints(geo As Double(), slopX As Double, slopY As Double, visibleArea As Double(),
                                                    ByRef first As Double, ByRef second As Double,
                                                    ByRef directionX As Double, ByRef directionY As Double) As Boolean
            Dim dx = (geo(MiddleLineIndex + 2) - geo(MiddleLineIndex)) / slopX
            Dim dy = (geo(MiddleLineIndex + 3) - geo(MiddleLineIndex + 1)) / slopY
            Dim length = Math.Sqrt(dx * dx + dy * dy)
            If length < 0.000001 Then Return False
            directionX = dx / length
            directionY = dy / length
            Dim area = If(visibleArea IsNot Nothing AndAlso visibleArea.Length >= 4, visibleArea, New Double() {0.0, 0.0, 100.0, 100.0})
            Dim low, high As Double
            If Not ClipLine(geo(CenterIndex) / slopX, geo(CenterIndex + 1) / slopY, directionX, directionY,
                            area(0) / slopX + PivotMargin, area(1) / slopY + PivotMargin,
                            area(2) / slopX - PivotMargin, area(3) / slopY - PivotMargin, low, high) Then Return False
            If low <= -PivotNearest AndAlso high >= PivotNearest Then
                first = Math.Max(-PivotDistance, low)
                second = Math.Min(PivotDistance, high)
                Return True
            End If
            ' Alles auf die Seite, auf der mehr von der Linie zu sehen ist.
            Dim side = If(high >= -low, 1.0, -1.0)
            Dim near = If(side > 0.0, low, -high), far = If(side > 0.0, high, -low)
            If far >= PivotNearest Then
                near = Math.Max(Math.Max(near, PivotNearest), Math.Min(Math.Max(near, PivotDistance), far - 2.0 * PivotDistance))
                far = Math.Min(far, near + 2.0 * PivotDistance)
                If far - near < 2.0 * PivotGrip Then
                    near = (near + far) / 2.0
                    far = near
                End If
            End If
            first = near * side
            second = far * side
            Return True
        End Function

        ''' <summary>Die beiden Drehpunkte (X/Y, X/Y) in den Einheiten der Geometrie, fuer die Zeichnung;
        ''' der Treffertest rechnet mit denselben. Nothing, wenn es keine zu sehen gibt.</summary>
        Public Shared Function RotationPoints(geo As Double(), slopX As Double, slopY As Double,
                                              Optional visibleArea As Double() = Nothing) As Double()
            If Not HasLinearLines(geo) OrElse slopX <= 0.0 OrElse slopY <= 0.0 Then Return Nothing
            Dim first, second, directionX, directionY As Double
            If Not PlaceRotationPoints(geo, slopX, slopY, visibleArea, first, second, directionX, directionY) Then Return Nothing
            Return New Double() {geo(CenterIndex) + directionX * first * slopX, geo(CenterIndex + 1) + directionY * first * slopY,
                                 geo(CenterIndex) + directionX * second * slopX, geo(CenterIndex + 1) + directionY * second * slopY}
        End Function

        ''' <summary>Treffertest des linearen Verlaufs ueber die GANZE Laenge seiner Linien, auch in den
        ''' Luecken der Striche.
        '''
        ''' Zuerst die Drehpunkte, sie gehen allen Linien vor. Ausserhalb des Verlaufs zaehlt die naehere
        ''' Grenzlinie mit der vollen Greiftoleranz. Innen bekommt jede Linie hoechstens ein Drittel des
        ''' Abstands zur naechsten, damit dazwischen immer Flaeche zum Verschieben bleibt. Ist der Verlauf
        ''' dafuer zu schmal, gehoert der Streifen um die Mitte der Mittellinie, und die Grenzen fasst man
        ''' von aussen. Die Mittellinie dreht; zwischen den Drehpunkten und bis zur Mitte wird
        ''' verschoben, dort spraenge der Winkel bei jedem Punkt Weg.</summary>
        Private Shared Function HitTestLinear(geo As Double(), xPercent As Double, yPercent As Double,
                                              slopXPercent As Double, slopYPercent As Double, visibleArea As Double()) As Integer
            If Not HasLinearLines(geo) OrElse slopXPercent <= 0.0 OrElse slopYPercent <= 0.0 Then Return NoHandle
            Dim onMiddle = RotateHandle
            Dim first, second, directionX, directionY As Double
            If PlaceRotationPoints(geo, slopXPercent, slopYPercent, visibleArea, first, second, directionX, directionY) Then
                Dim cx = (xPercent - geo(CenterIndex)) / slopXPercent, cy = (yPercent - geo(CenterIndex + 1)) / slopYPercent
                Dim along = cx * directionX + cy * directionY, across = cx * directionY - cy * directionX
                Dim toPoint = Math.Min(Math.Abs(along - first), Math.Abs(along - second))
                If toPoint * toPoint + across * across <= PivotGrip * PivotGrip Then Return RotateHandle
                If along >= Math.Min(0.0, Math.Min(first, second)) AndAlso along <= Math.Max(0.0, Math.Max(first, second)) Then onMiddle = MoveHandle
            End If
            If IsTwoSided(geo) Then Return HitTestTwoSided(geo, xPercent, yPercent, slopXPercent, slopYPercent, onMiddle)
            Dim toStart = SignedLineDistance(geo, StartLineIndex, xPercent, yPercent, slopXPercent, slopYPercent)
            Dim toMiddle = Math.Abs(SignedLineDistance(geo, MiddleLineIndex, xPercent, yPercent, slopXPercent, slopYPercent))
            Dim toEnd = SignedLineDistance(geo, EndLineIndex, xPercent, yPercent, slopXPercent, slopYPercent)
            Dim half = Math.Abs(toStart - toEnd) / 2.0
            Dim inside = Math.Sign(toStart) * Math.Sign(toEnd) <= 0
            toStart = Math.Abs(toStart)
            toEnd = Math.Abs(toEnd)
            If half < NarrowDistance Then
                If inside OrElse toMiddle <= NarrowReach Then Return onMiddle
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

        ''' <summary>Treffertest des beidseitigen Verlaufs nach den Drehpunkten, dieselben Regeln fuer fuenf
        ''' Linien. Der Mittellinie gehoert immer das innere Drittel des Wegs zur inneren Linie. Ruecken
        ''' die inneren Linien an sie heran, wird ihr Streifen also stetig schmaler, den Rest bekommen
        ''' die inneren Linien; fallen sie auf die Mitte (Uebergang 100 Prozent), zieht die ganze Linie
        ''' sie heraus, und gedreht wird an den Drehpunkten.</summary>
        Private Shared Function HitTestTwoSided(geo As Double(), xPercent As Double, yPercent As Double,
                                                slopXPercent As Double, slopYPercent As Double, onMiddle As Integer) As Integer
            Dim position = SignedLineDistance(geo, MiddleLineIndex, xPercent, yPercent, slopXPercent, slopYPercent)
            Dim endSide = SignedLineDistance(geo, MiddleLineIndex, geo(EndLineIndex), geo(EndLineIndex + 1), slopXPercent, slopYPercent)
            Dim towardsEnd = position * endSide >= 0.0
            Dim outerHandle = If(towardsEnd, EndHandle, StartHandle), innerHandle = If(towardsEnd, InnerEndHandle, InnerStartHandle)
            Dim outer = Math.Abs(position - SignedLineDistance(geo, If(towardsEnd, EndLineIndex, StartLineIndex),
                                                               xPercent, yPercent, slopXPercent, slopYPercent))
            Dim inner = Math.Abs(position - SignedLineDistance(geo, If(towardsEnd, InnerEndLineIndex, InnerStartLineIndex),
                                                               xPercent, yPercent, slopXPercent, slopYPercent))
            Dim distance = Math.Abs(position)
            If distance < Math.Min(1.0, inner / 3.0) Then Return onMiddle
            If distance > outer Then Return If(distance - outer <= 1.0, outerHandle, NoHandle)
            If distance < inner Then
                If inner < NarrowDistance Then Return innerHandle
                Return If(inner - distance <= Math.Min(1.0, inner / 3.0), innerHandle, MoveHandle)
            End If
            ' Zwischen innerer und aeusserer Linie.
            Dim space = outer - inner
            If space < NarrowDistance Then Return If(outer - distance <= distance - inner, outerHandle, innerHandle)
            Dim reach = Math.Min(1.0, space / 3.0)
            If distance - inner <= reach Then Return innerHandle
            If outer - distance <= reach Then Return outerHandle
            Return MoveHandle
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
            If HasSkewedAxes(geo) Then
                Dim position = ToSkewedAxes(geo, xPercent, yPercent)
                If Not position.HasValue Then Return -1.0
                Return Math.Sqrt(CDbl(position.Value.X) * position.Value.X + CDbl(position.Value.Y) * position.Value.Y)
            End If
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
            If HasSkewedAxes(geo) Then Return New Double() {geo(SideIndex), geo(SideIndex + 1)}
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
            If HasSkewedAxes(geo) Then
                ' Die zweite Halbachse traegt die Stauchung schon in sich.
                Dim position = ToSkewedAxes(geo, xPercent, yPercent)
                If Not position.HasValue Then Return -1.0
                Return Math.Max(MinRadiusRatio, Math.Min(MaxRadiusRatio, Math.Abs(position.Value.Y) * Math.Max(MinRadiusRatio, geo(4))))
            End If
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

        ''' <summary>Dreht den Verlauf um seine Mitte auf den Winkel (Grad, in Pixeln der Quelle); die
        ''' Laenge bleibt. Die Mitte ist beim einseitigen linearen Verlauf die der Achse, wie an der
        ''' Mittellinie; beim beidseitigen und beim radialen ist es der Startpunkt. False ohne Verlauf
        ''' oder Achse.</summary>
        Public Shared Function RotateAxis(component As MaskComponent, degrees As Double, sourceWidth As Integer, sourceHeight As Integer) As Boolean
            If component Is Nothing OrElse Not component.IsGradient Then Return False
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return False
            Dim dx = (component.GradientEndXPercent - component.GradientStartXPercent) / 100.0 * sourceWidth
            Dim dy = (component.GradientEndYPercent - component.GradientStartYPercent) / 100.0 * sourceHeight
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If axisLength < 0.0001 Then Return False
            Dim radians = degrees * Math.PI / 180.0
            Dim newX = Math.Cos(radians) * axisLength / sourceWidth * 100.0
            Dim newY = Math.Sin(radians) * axisLength / sourceHeight * 100.0
            If component.IsLinearGradient AndAlso Not component.GradientTwoSided Then
                component.GradientStartXPercent = (component.GradientStartXPercent + component.GradientEndXPercent - newX) / 2.0
                component.GradientStartYPercent = (component.GradientStartYPercent + component.GradientEndYPercent - newY) / 2.0
            End If
            component.GradientEndXPercent = component.GradientStartXPercent + newX
            component.GradientEndYPercent = component.GradientStartYPercent + newY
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
            If HasSkewedAxes(geo) Then
                ' Die Halbachsen sind verschieden lang: der Abstand zaehlt in der Richtung des Zeigers.
                Dim position = ToSkewedAxes(geo, xPercent, yPercent)
                If r < 0.0001 OrElse Not position.HasValue Then Return False
                Dim onEllipse = SkewedMatrix(geo).MapPoint(New SKPoint(CSng(position.Value.X * inner / r), CSng(position.Value.Y * inner / r)))
                Dim nx = (xPercent - onEllipse.X) / slopXPercent, ny = (yPercent - onEllipse.Y) / slopYPercent
                Return nx * nx + ny * ny <= 1.0
            End If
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

        ''' <summary>Darunter ist ein Unterschied (Prozent) nur Rundung aus dem Hin- und Herrechnen mit einfacher
        ''' Genauigkeit.</summary>
        Private Const RoundingNoise As Double = 0.0001

        ''' <summary>Steht der Zeiger noch genau dort, wo er gedrueckt wurde?</summary>
        Public Shared Function IsAtGrabPoint(xPercent As Double, yPercent As Double, grabXPercent As Double, grabYPercent As Double) As Boolean
            Return Math.Abs(xPercent - grabXPercent) < RoundingNoise AndAlso Math.Abs(yPercent - grabYPercent) < RoundingNoise
        End Function

        ''' <summary>Hat ein Zug den Verlauf wirklich veraendert (Lage, Uebergang, Stauchung oder die Lage der
        ''' Pinselkorrektur)? Erst dann entsteht ein Schritt; ein blosser Klick hinterlaesst keinen.</summary>
        Public Shared Function IsGeometryChanged(before As MaskComponent, after As MaskComponent) As Boolean
            Dim differs = Function(a As Double, b As Double) Math.Abs(a - b) >= RoundingNoise
            Return differs(before.GradientStartXPercent, after.GradientStartXPercent) OrElse
                   differs(before.GradientStartYPercent, after.GradientStartYPercent) OrElse
                   differs(before.GradientEndXPercent, after.GradientEndXPercent) OrElse
                   differs(before.GradientEndYPercent, after.GradientEndYPercent) OrElse
                   differs(before.GradientFeatherPercent, after.GradientFeatherPercent) OrElse
                   differs(before.GradientRadiusRatio, after.GradientRadiusRatio) OrElse
                   before.BrushLeft <> after.BrushLeft OrElse before.BrushTop <> after.BrushTop OrElse
                   before.BrushRight <> after.BrushRight OrElse before.BrushBottom <> after.BrushBottom
        End Function

    End Class

    ''' <summary>Ein Zug an einem LINEAREN Verlauf: merkt den Stand beim Anfassen und rechnet jede
    ''' Bewegung von dort aus, in Punkten der Quelle. Gemeinsam fuer den Editor und die
    ''' Arbeitsflaeche zum Zusammenfuegen.</summary>
    Public NotInheritable Class LinearGradientDrag

        Private ReadOnly _handle As Integer
        Private ReadOnly _width As Integer, _height As Integer
        Private _startX As Double, _startY As Double, _endX As Double, _endY As Double
        Private _share As Double
        Private ReadOnly _twoSided As Boolean
        Private _grabX As Double, _grabY As Double
        Private _lastX As Double, _lastY As Double
        Private _bothBorders As Boolean
        Private ReadOnly _brushLeft As Integer, _brushTop As Integer, _brushRight As Integer, _brushBottom As Integer

        ''' <summary><paramref name="grabXPercent"/> und <paramref name="grabYPercent"/>: der Druckpunkt
        ''' in Prozent der Quelle.</summary>
        Public Sub New(component As MaskComponent, sourceWidth As Integer, sourceHeight As Integer,
                       handle As Integer, grabXPercent As Double, grabYPercent As Double)
            _handle = handle
            _width = sourceWidth
            _height = sourceHeight
            _twoSided = component.GradientTwoSided
            _lastX = grabXPercent / 100.0 * sourceWidth
            _lastY = grabYPercent / 100.0 * sourceHeight
            StartFrom(component)
            _brushLeft = component.BrushLeft
            _brushTop = component.BrushTop
            _brushRight = component.BrushRight
            _brushBottom = component.BrushBottom
        End Sub

        ''' <summary>Von hier an zaehlt der Zug: der Stand des Verlaufs und die letzte Zeigerstelle.</summary>
        Private Sub StartFrom(component As MaskComponent)
            _startX = component.GradientStartXPercent / 100.0 * _width
            _startY = component.GradientStartYPercent / 100.0 * _height
            _endX = component.GradientEndXPercent / 100.0 * _width
            _endY = component.GradientEndYPercent / 100.0 * _height
            _share = MaskGradientHandles.TransitionShare(component.GradientFeatherPercent)
            _grabX = _lastX
            _grabY = _lastY
        End Sub

        ''' <summary>Setzt den Verlauf auf den Zeiger (Prozent der Quelle). Mit
        ''' <paramref name="bothBorders"/> (ALT) wandern beim einseitigen Verlauf beide Grenzlinien
        ''' gegengleich, die Mitte bleibt. Es darf sich mitten im Zug aendern: der zaehlt dann vom
        ''' erreichten Stand aus weiter, sonst spraenge die andere Linie. False, wenn sich nichts ergibt;
        ''' der Bestandteil bleibt dann unberuehrt.</summary>
        Public Function Apply(component As MaskComponent, xPercent As Double, yPercent As Double, snap As Boolean,
                              Optional bothBorders As Boolean = False) As Boolean
            If component Is Nothing Then Return False
            If bothBorders <> _bothBorders Then
                _bothBorders = bothBorders
                If Not _twoSided AndAlso (_handle = MaskGradientHandles.StartHandle OrElse _handle = MaskGradientHandles.EndHandle) Then StartFrom(component)
            End If
            _lastX = xPercent / 100.0 * _width
            _lastY = yPercent / 100.0 * _height
            Dim dx = _endX - _startX, dy = _endY - _startY
            Dim axisLength = Math.Sqrt(dx * dx + dy * dy)
            If _width <= 0 OrElse _height <= 0 OrElse axisLength < 0.001 Then Return False
            Dim x = _lastX, y = _lastY
            Dim ex = dx / axisLength, ey = dy / axisLength
            Dim mx = If(_twoSided, _startX, (_startX + _endX) / 2.0), my = If(_twoSided, _startY, (_startY + _endY) / 2.0)
            If _twoSided AndAlso _handle <> MaskGradientHandles.RotateHandle AndAlso _handle <> MaskGradientHandles.MoveHandle Then
                Return ApplyTwoSidedLine(component, (x - _grabX) * ex + (y - _grabY) * ey, ex, ey, axisLength)
            End If
            Select Case _handle
                Case MaskGradientHandles.StartHandle, MaskGradientHandles.EndHandle
                    ' Die gefasste Grenze wandert entlang der Achse, die andere bleibt stehen. Solange
                    ' der Uebergang auf die Achse passt, behaelt sie ihre Laenge und der Reglerwert folgt
                    ' der Breite; darueber hinaus waechst sie bei 100 Prozent mit.
                    Dim way = (x - _grabX) * ex + (y - _grabY) * ey
                    Dim near = -axisLength * _share / 2.0, far = axisLength * _share / 2.0
                    Dim minimum = axisLength * MaskGradientHandles.MinTransitionShare
                    If _bothBorders Then
                        far = Math.Max(far + If(_handle = MaskGradientHandles.EndHandle, way, -way), minimum / 2.0)
                        near = -far
                    ElseIf _handle = MaskGradientHandles.StartHandle Then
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

        ''' <summary>Zug an einer Linie des beidseitigen Verlaufs; ihr Gegenstueck wandert gespiegelt mit,
        ''' die Mitte bleibt. Die aeusseren Linien lassen die inneren stehen und schieben sie erst vor
        ''' sich her, wenn sie auf sie treffen.</summary>
        Private Function ApplyTwoSidedLine(component As MaskComponent, way As Double, ex As Double, ey As Double,
                                           axisLength As Double) As Boolean
            Dim outer = axisLength, inner = axisLength * (1.0 - _share)
            Const smallest As Double = MaskGradientHandles.MinTransitionShare
            Select Case _handle
                Case MaskGradientHandles.EndHandle, MaskGradientHandles.StartHandle
                    outer += If(_handle = MaskGradientHandles.EndHandle, way, -way)
                    outer = Math.Max(outer, Math.Max(1.0, axisLength * smallest))
                    inner = Math.Min(inner, outer * (1.0 - smallest))
                Case MaskGradientHandles.InnerEndHandle, MaskGradientHandles.InnerStartHandle
                    ' Liegen beide inneren Linien auf der Mitte, zieht sie jede Richtung heraus.
                    inner += If(_share >= 1.0, Math.Abs(way), If(_handle = MaskGradientHandles.InnerEndHandle, way, -way))
                    inner = Math.Max(0.0, Math.Min(outer * (1.0 - smallest), inner))
                Case Else
                    Return False
            End Select
            SetAxis(component, _startX, _startY, ex, ey, outer)
            component.GradientFeatherPercent = Math.Max(smallest, Math.Min(1.0, (outer - inner) / outer)) * 100.0
            Return True
        End Function

        ''' <summary>Legt die Achse um die Mitte: einseitig nach beiden Seiten halb, beidseitig von der
        ''' Mitte aus ganz.</summary>
        Private Sub SetAxis(component As MaskComponent, centerX As Double, centerY As Double,
                            ex As Double, ey As Double, axisLength As Double)
            Dim before = If(_twoSided, 0.0, axisLength / 2.0), after = axisLength - before
            component.GradientStartXPercent = (centerX - ex * before) / _width * 100.0
            component.GradientStartYPercent = (centerY - ey * before) / _height * 100.0
            component.GradientEndXPercent = (centerX + ex * after) / _width * 100.0
            component.GradientEndYPercent = (centerY + ey * after) / _height * 100.0
        End Sub

    End Class

End Namespace
