Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Projektion und Leinwand eines Panoramas: Leinwandpunkt nach Aufnahmepunkt und zurueck.
    '''
    ''' LEINWAND: der Punkt (u, v) ist die Mitte eines Bildpunkts, (0, 0) die des ersten. Mit
    ''' x = (u + OriginX) / Scale und y = (v + OriginY) / Scale zeigt er in die Richtung
    '''   planar        (x, y, 1)
    '''   zylindrisch   (sin x, y, cos x)
    ''' im Rahmen der Projektion (<see cref="View"/> dreht die Welt dorthin). Scale sind Punkte je Bogenmass
    ''' bzw. je Einheit Tangens; ist er gleich der Brennweite, hat die Leinwand in ihrer Mitte den Massstab
    ''' der Aufnahmen.
    '''
    ''' DIE EBENE steht senkrecht auf der mittleren Blickrichtung samt ihrer Neigung, nicht im Lot: gerade
    ''' und waagerecht bleibt der Horizont in beiden Faellen, und eine nach oben geschwenkte Reihe wird
    ''' nicht auseinandergezogen. Der Zylinder steht immer im Lot.
    ''' </summary>
    Public NotInheritable Class PanoramaProjection
        ''' <summary>Weiter als 80 Grad neben der Mitte (Ebene) oder ueber dem Horizont (Zylinder) wird nichts
        ''' abgebildet.</summary>
        Private Const MinCosine As Double = 0.17364817766693041
        ''' <summary>Bis zu diesem waagerechten Bildwinkel waehlt die Automatik die Ebene (Grad).</summary>
        Public Const PlanarLimitDegrees As Double = 90.0
        ''' <summary>Laenger wird keine Kante: LibRaw nennt Masse mit 16 Bit, und <see cref="LinearLightImage"/>
        ''' nimmt nicht mehr an.</summary>
        Private Const LongestEdge As Double = 65534.0
        ''' <summary>Abstand der Stuetzpunkte am Rand einer Aufnahme, in Punkten.</summary>
        Private Const BorderStep As Integer = 16
        ''' <summary>Die Breite eines vollen Kreises ist ein Vielfaches davon.</summary>
        Friend Const CircleStep As Integer = 128

        Public ReadOnly Property Kind As PanoramaProjectionKind
        ''' <summary>Welt nach Rahmen der Projektion, 3 x 3 zeilenweise.</summary>
        Public ReadOnly Property View As Double() = PanoramaMath.Identity()
        ''' <summary>Leinwandpunkte je Bogenmass bzw. Einheit Tangens.</summary>
        Public ReadOnly Property Scale As Double
        ''' <summary>Massstab der Leinwandmitte gegen die Aufnahmen; unter 1, wenn die Obergrenze griff.</summary>
        Public ReadOnly Property RelativeScale As Double = 1.0
        Public ReadOnly Property OriginX As Double
        Public ReadOnly Property OriginY As Double
        Public ReadOnly Property CanvasWidth As Integer
        Public ReadOnly Property CanvasHeight As Integer
        ''' <summary>Masse der Leinwand im vollen Massstab der Aufnahmen; groesser als die Leinwand, wenn die
        ''' Obergrenze griff (<see cref="IsReduced"/>).</summary>
        Public ReadOnly Property FullWidth As Long
        Public ReadOnly Property FullHeight As Long
        ''' <summary>Musste die Leinwand kleiner werden, als die Aufnahmen hergeben? Die Grenze ist
        ''' <see cref="PanoramaOptions.MaxCanvasPixels"/> oder die laengste erlaubte Kante.</summary>
        Public ReadOnly Property IsReduced As Boolean

        ''' <summary>Was die Aufnahmen am Himmel einnehmen, in der gerade gestellten Welt.</summary>
        Friend NotInheritable Class Coverage
            ''' <summary>Mitte des gedeckten Bereichs (Bogenmass nach rechts).</summary>
            Public CenterYaw As Double
            ''' <summary>Gedeckter Winkel rundum (Bogenmass).</summary>
            Public HorizontalAngle As Double
            Public VerticalAngle As Double
            Public IsFullCircle As Boolean
        End Class

        ''' <summary>Der von den Aufnahmen gedeckte Bereich; Nothing, wenn eine das Lot oder den Zenit zeigt oder
        ''' hoeher als 80 Grad reicht: um den Pol gibt es keine Breite.</summary>
        Friend Shared Function Measure(cameras As IReadOnlyList(Of PanoramaCamera)) As Coverage
            Dim intervals As New List(Of (Start As Double, Finish As Double))()
            Dim lowest = Double.PositiveInfinity, highest = Double.NegativeInfinity
            For Each camera In cameras
                For Each pole In {-1.0, 1.0}
                    Dim seen = camera.Project(0.0, pole, 0.0)
                    If camera.Contains(seen.X, seen.Y) Then Return Nothing
                Next
                Dim center = CenterYawOf(camera)
                Dim least = 0.0, most = 0.0
                For Each point In Border(camera)
                    Dim d = camera.Ray(point.X, point.Y)
                    If Double.IsNaN(d.X) Then Continue For
                    Dim flat = Math.Sqrt(d.X * d.X + d.Z * d.Z)
                    If Not (flat >= MinCosine) Then Return Nothing
                    Dim turn = WrapAngle(Math.Atan2(d.X, d.Z) - center)
                    least = Math.Min(least, turn) : most = Math.Max(most, turn)
                    ' y zeigt nach unten.
                    Dim elevation = Math.Atan2(-d.Y, flat)
                    lowest = Math.Min(lowest, elevation) : highest = Math.Max(highest, elevation)
                Next
                Dim start = PositiveAngle(center + least)
                intervals.Add((start, start + most - least))
            Next
            If intervals.Count = 0 OrElse Not (highest > lowest) Then Return Nothing
            ' Die groesste Luecke im Kreis; gegenueber liegt die Mitte. Was ueber 2 Pi hinausreicht, deckt den
            ' Anfang mit ab.
            Dim ordered = intervals.OrderBy(Function(i) i.Start).ThenBy(Function(i) i.Finish).ToList()
            Dim covered = ordered.Max(Function(i) i.Finish) - 2.0 * Math.PI
            Dim gap = 0.0, gapMiddle = 0.0
            For Each interval In ordered
                If interval.Start - covered > gap Then
                    gap = interval.Start - covered
                    gapMiddle = (interval.Start + covered) / 2.0
                End If
                covered = Math.Max(covered, interval.Finish)
            Next
            Dim result As New Coverage With {.VerticalAngle = highest - lowest}
            If gap > 0.0 Then
                result.CenterYaw = WrapAngle(gapMiddle + Math.PI)
                result.HorizontalAngle = 2.0 * Math.PI - gap
            Else
                ' Voller Kreis: die mittlere Aufnahme kommt in die Mitte, der Schnitt liegt hinter ihr.
                result.IsFullCircle = True
                result.CenterYaw = CenterYawOf(cameras((cameras.Count - 1) \ 2))
                result.HorizontalAngle = 2.0 * Math.PI
            End If
            Return result
        End Function

        ''' <summary>Projektion und Leinwand fuer Kameras, deren gedeckter Bereich schon nach vorn gedreht ist
        ''' (Mitte bei 0). Nothing, wenn die verlangte Projektion sie nicht abbilden kann.</summary>
        Friend Shared Function Create(cameras As IReadOnlyList(Of PanoramaCamera), coverage As Coverage, choice As PanoramaProjectionChoice,
                                      maxPixels As Long) As PanoramaProjection
            Dim narrow = coverage.HorizontalAngle * 180.0 / Math.PI <= PlanarLimitDegrees
            If choice = PanoramaProjectionChoice.Planar OrElse (choice = PanoramaProjectionChoice.Automatic AndAlso narrow) Then
                Dim planar = Fit(cameras, PanoramaProjectionKind.Planar, PlanarView(cameras), False, maxPixels)
                If planar IsNot Nothing OrElse choice = PanoramaProjectionChoice.Planar Then Return planar
            End If
            Return Fit(cameras, PanoramaProjectionKind.Cylindrical, PanoramaMath.Identity(), coverage.IsFullCircle, maxPixels)
        End Function

        ''' <summary>Der Rahmen der Ebene: um die mittlere Neigung der Kameras gekippt. Mit z = (0, sin e, cos e),
        ''' e nach unten positiv, ist y = z kreuz x = (0, cos e, -sin e).</summary>
        Private Shared Function PlanarView(cameras As IReadOnlyList(Of PanoramaCamera)) As Double()
            Dim sum = 0.0
            For Each camera In cameras
                sum -= camera.PitchDegrees * Math.PI / 180.0
            Next
            Dim tilt = sum / cameras.Count
            Dim c = Math.Cos(tilt), s = Math.Sin(tilt)
            Return {1.0, 0.0, 0.0, 0.0, c, -s, 0.0, s, c}
        End Function

        ''' <summary>Leinwand um alle Aufnahmen, im Massstab ihrer Brennweite, solange die Obergrenze reicht.</summary>
        Private Shared Function Fit(cameras As IReadOnlyList(Of PanoramaCamera), kind As PanoramaProjectionKind, view As Double(),
                                    fullCircle As Boolean, maxPixels As Long) As PanoramaProjection
            Dim unit As New PanoramaProjection(kind, view, 1.0, 1.0, 0.0, 0.0, 0, 0, 0, 0, False)
            Dim left = Double.PositiveInfinity, right = Double.NegativeInfinity
            Dim top = Double.PositiveInfinity, bottom = Double.NegativeInfinity
            For Each camera In cameras
                Dim box = unit.FrameBounds(camera)
                If Double.IsNaN(box.Left) Then Return Nothing
                left = Math.Min(left, box.Left) : right = Math.Max(right, box.Right)
                top = Math.Min(top, box.Top) : bottom = Math.Max(bottom, box.Bottom)
            Next
            If fullCircle Then
                left = -Math.PI
                right = Math.PI
            End If
            If Not (right > left AndAlso bottom > top) Then Return Nothing
            Dim focalLength = cameras(0).FocalLength
            Dim allowed = Math.Max(1L, Math.Min(maxPixels, LinearLightImage.MaxPixels))
            Dim scale = Math.Min(focalLength, Math.Sqrt(allowed / ((right - left) * (bottom - top))))
            scale = Math.Min(scale, LongestEdge / Math.Max(right - left, bottom - top))
            Dim reduced = scale < focalLength
            Dim width As Integer, height As Integer
            Do
                ' Der letzte Bildpunkt liegt noch im gedeckten Bereich; beim vollen Kreis kommt der Punkt bei
                ' 360 Grad nicht noch einmal.
                width = CInt(Math.Floor((right - left) * scale)) + If(fullCircle, 0, 1)
                height = CInt(Math.Floor((bottom - top) * scale)) + 1
                If width < 1 Then Return Nothing
                If fullCircle Then
                    ' Der Umfang geht genau auf, sonst laegen der erste Punkt und der hinter dem letzten nicht
                    ' auf derselben Richtung; ein Vielfaches von CircleStep, damit auch die Stufen der
                    ' Ueberblendung am Schnitt aufeinanderpassen.
                    If width >= CircleStep * 8 Then width -= width Mod CircleStep
                    scale = width / (2.0 * Math.PI)
                    height = CInt(Math.Floor((bottom - top) * scale)) + 1
                End If
                If CLng(width) * height <= allowed Then Exit Do
                If width = 1 AndAlso height = 1 Then Exit Do
                scale *= 0.9998
                reduced = True
            Loop
            Dim fullWidth = CLng(width), fullHeight = CLng(height)
            If reduced Then
                fullWidth = CLng(Math.Floor((right - left) * focalLength)) + If(fullCircle, 0, 1)
                fullHeight = CLng(Math.Floor((bottom - top) * focalLength)) + 1
            End If
            Return New PanoramaProjection(kind, view, scale, scale / focalLength, left * scale, top * scale, width, height, fullWidth, fullHeight, reduced)
        End Function

        Private Sub New(kind As PanoramaProjectionKind, view As Double(), scale As Double, relativeScale As Double,
                        originX As Double, originY As Double, canvasWidth As Integer, canvasHeight As Integer,
                        fullWidth As Long, fullHeight As Long, isReduced As Boolean)
            Me.Kind = kind
            Me.View = view
            Me.Scale = scale
            Me.RelativeScale = relativeScale
            Me.OriginX = originX
            Me.OriginY = originY
            Me.CanvasWidth = canvasWidth
            Me.CanvasHeight = canvasHeight
            Me.FullWidth = fullWidth
            Me.FullHeight = fullHeight
            Me.IsReduced = isReduced
        End Sub

        ''' <summary>Die Richtung der Welt, die ein Leinwandpunkt zeigt (Laenge beliebig).</summary>
        Public Function CanvasToWorld(u As Double, v As Double) As (X As Double, Y As Double, Z As Double)
            Dim x = (u + OriginX) / Scale, y = (v + OriginY) / Scale, z = 1.0
            If Kind = PanoramaProjectionKind.Cylindrical Then
                z = Math.Cos(x)
                x = Math.Sin(x)
            End If
            ' Rahmen nach Welt ist die Transponierte von View.
            Dim m = View
            Return (m(0) * x + m(3) * y + m(6) * z, m(1) * x + m(4) * y + m(7) * z, m(2) * x + m(5) * y + m(8) * z)
        End Function

        ''' <summary>Der Leinwandpunkt zu einer Richtung der Welt; (NaN, NaN), wenn die Projektion sie nicht
        ''' abbildet. Der Zylinder nimmt den Winkel zwischen -180 und 180 Grad.</summary>
        Public Function WorldToCanvas(x As Double, y As Double, z As Double) As (U As Double, V As Double)
            Dim d = PanoramaMath.Apply(View, x, y, z)
            Dim length = Math.Sqrt(PanoramaMath.Dot(d, d))
            If Kind = PanoramaProjectionKind.Planar Then
                If Not (d.Z >= MinCosine * length AndAlso length > 0) Then Return (Double.NaN, Double.NaN)
                Return (Scale * d.X / d.Z - OriginX, Scale * d.Y / d.Z - OriginY)
            End If
            Dim flat = Math.Sqrt(d.X * d.X + d.Z * d.Z)
            If Not (flat >= MinCosine * length AndAlso length > 0) Then Return (Double.NaN, Double.NaN)
            Return (Scale * Math.Atan2(d.X, d.Z) - OriginX, Scale * d.Y / flat - OriginY)
        End Function

        ''' <summary>Der Punkt der Aufnahme, den ein Leinwandpunkt zeigt; NaN, wenn die Kamera nicht hinblickt.
        ''' Ob er im Bild liegt, sagt <see cref="PanoramaCamera.Contains"/>.</summary>
        Public Function CanvasToFrame(camera As PanoramaCamera, u As Double, v As Double) As (X As Double, Y As Double)
            Dim d = CanvasToWorld(u, v)
            Return camera.Project(d.X, d.Y, d.Z)
        End Function

        ''' <summary>Umkehrung von <see cref="CanvasToFrame"/>.</summary>
        Public Function FrameToCanvas(camera As PanoramaCamera, x As Double, y As Double) As (U As Double, V As Double)
            Dim d = camera.Ray(x, y)
            Return WorldToCanvas(d.X, d.Y, d.Z)
        End Function

        ''' <summary>Das umschliessende Rechteck einer Aufnahme auf der Leinwand, aus ihrem Rand: die Extreme
        ''' beider Projektionen liegen dort. Auf dem Zylinder zusammenhaengend um die Mitte der Aufnahme; bei
        ''' einem vollen Kreis kann es deshalb ueber den linken oder rechten Rand der Leinwand ragen und geht
        ''' dann auf der anderen Seite weiter. NaN, wenn die Projektion sie nicht ganz abbildet.</summary>
        Public Function FrameBounds(camera As PanoramaCamera) As (Left As Double, Top As Double, Right As Double, Bottom As Double)
            Dim left = Double.PositiveInfinity, right = Double.NegativeInfinity
            Dim top = Double.PositiveInfinity, bottom = Double.NegativeInfinity
            Dim fullTurn = 2.0 * Math.PI * Scale
            Dim center = CenterYawOf(camera) * Scale - OriginX
            For Each point In Border(camera)
                Dim d = camera.Ray(point.X, point.Y)
                If Double.IsNaN(d.X) Then Continue For
                Dim mapped = WorldToCanvas(d.X, d.Y, d.Z)
                If Double.IsNaN(mapped.U) Then Return (Double.NaN, Double.NaN, Double.NaN, Double.NaN)
                Dim u = mapped.U
                If Kind = PanoramaProjectionKind.Cylindrical Then u -= fullTurn * Math.Round((u - center) / fullTurn)
                left = Math.Min(left, u) : right = Math.Max(right, u)
                top = Math.Min(top, mapped.V) : bottom = Math.Max(bottom, mapped.V)
            Next
            If Not (right >= left) Then Return (Double.NaN, Double.NaN, Double.NaN, Double.NaN)
            Return (left, top, right, bottom)
        End Function

        ''' <summary>Blickrichtung der Bildmitte rundum, Bogenmass nach rechts.</summary>
        Private Shared Function CenterYawOf(camera As PanoramaCamera) As Double
            Return camera.YawDegrees * Math.PI / 180.0
        End Function

        ''' <summary>In den Bereich -Pi bis Pi.</summary>
        Private Shared Function WrapAngle(angle As Double) As Double
            Return angle - 2.0 * Math.PI * Math.Round(angle / (2.0 * Math.PI))
        End Function

        ''' <summary>In den Bereich 0 bis 2 Pi.</summary>
        Private Shared Function PositiveAngle(angle As Double) As Double
            Return angle - 2.0 * Math.PI * Math.Floor(angle / (2.0 * Math.PI))
        End Function

        ''' <summary>Punkte entlang des Bildrands samt der Ecken.</summary>
        Private Shared Iterator Function Border(camera As PanoramaCamera) As IEnumerable(Of (X As Double, Y As Double))
            Dim w = camera.Width - 1.0, h = camera.Height - 1.0
            Dim acrossSteps = Math.Max(1, camera.Width \ BorderStep), downSteps = Math.Max(1, camera.Height \ BorderStep)
            For i = 0 To acrossSteps
                Dim x = w * i / acrossSteps
                Yield (x, 0.0)
                Yield (x, h)
            Next
            For i = 0 To downSteps
                Dim y = h * i / downSteps
                Yield (0.0, y)
                Yield (w, y)
            Next
        End Function
    End Class

End Namespace
