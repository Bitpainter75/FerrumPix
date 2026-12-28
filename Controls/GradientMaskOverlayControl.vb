Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Media
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>Linien und Griffe einer Verlaufsmaske.
    '''
    ''' Die DECKUNG selbst zeigt das rote Masken-Overlay (dasselbe Bild wie beim Masken-Pinsel) -
    ''' dieses Steuerelement zeichnet nur, was man ANFASSEN kann. Der lineare Verlauf hat drei
    ''' Linien quer durchs Bild: gestrichelt seine beiden Grenzen und gepunktet die Mitte, darauf zwei
    ''' Drehpunkte. Der radiale hat seine beiden Ellipsen und runde Griffe.</summary>
    Public Class GradientMaskOverlayControl
        Inherits Control

        Private Const HandleRadius As Double = 7.0

        Private Shared ReadOnly MoveCursor As New Cursor(StandardCursorType.SizeAll)
        Private Shared ReadOnly RotateCursor As New Cursor(StandardCursorType.Hand)
        ''' <summary>Ziehrichtung einer Grenzlinie in Schritten von 45 Grad ab waagerecht.</summary>
        Private Shared ReadOnly ResizeCursors As Cursor() = {
            New Cursor(StandardCursorType.SizeWestEast), New Cursor(StandardCursorType.TopLeftCorner),
            New Cursor(StandardCursorType.SizeNorthSouth), New Cursor(StandardCursorType.TopRightCorner)}

        ''' <summary>Achse in EIGENEN Koordinaten (Pixel): Start X/Y, Ende X/Y, dann Stauchung,
        ''' Übergang in Prozent, 1 = radial, 1 = umgekehrt, beim linearen dazu die drei Linien,
        ''' beim radialen in einem ungleichmaessig skalierten Bild die schiefen Halbachsen. Genau
        ''' der Aufbau, den EditorViewModel.GradientGeometry liefert - nur von Prozent auf Pixel
        ''' gerechnet (MaskGradientHandles.ToPixels).</summary>
        Public Shared ReadOnly GeometryValuesProperty As StyledProperty(Of Double()) =
            AvaloniaProperty.Register(Of GradientMaskOverlayControl, Double())(NameOf(GeometryValues), Nothing)

        Public Shared ReadOnly StrokeBrushProperty As StyledProperty(Of IBrush) =
            AvaloniaProperty.Register(Of GradientMaskOverlayControl, IBrush)(NameOf(StrokeBrush),
                New SolidColorBrush(Color.FromRgb(240, 138, 26)))

        ''' <summary>Der hervorgehobene Griff eines linearen Verlaufs (MaskGradientHandles).</summary>
        Public Shared ReadOnly HoveredHandleProperty As StyledProperty(Of Integer) =
            AvaloniaProperty.Register(Of GradientMaskOverlayControl, Integer)(NameOf(HoveredHandle), MaskGradientHandles.NoHandle)

        Public Shared ReadOnly VisibleAreaProperty As StyledProperty(Of Rect) =
            AvaloniaProperty.Register(Of GradientMaskOverlayControl, Rect)(NameOf(VisibleArea), New Rect())

        Shared Sub New()
            AffectsRender(Of GradientMaskOverlayControl)(GeometryValuesProperty, StrokeBrushProperty, HoveredHandleProperty, VisibleAreaProperty)
        End Sub

        ''' <summary>Der sichtbare Ausschnitt in Pixeln dieses Steuerelements, das so gross ist wie das
        ''' ganze gezoomte Bild. Danach richten sich die Drehpunkte. Leer = alles.</summary>
        Public Property VisibleArea As Rect
            Get
                Return GetValue(VisibleAreaProperty)
            End Get
            Set(value As Rect)
                SetValue(VisibleAreaProperty, value)
            End Set
        End Property

        ''' <summary>Der sichtbare Teil des Bildes (links, oben, rechts, unten) fuer
        ''' <see cref="MaskGradientHandles.HitTest"/>: in Pixeln dieses Steuerelements oder in Prozent
        ''' des Bildes. Anfassen und Zeichnung muessen denselben benutzen.</summary>
        Public Function VisibleImageArea(inPercent As Boolean) As Double()
            If Not (Width > 0 AndAlso Height > 0) Then Return Nothing
            Dim whole = New Rect(0, 0, Width, Height)
            Dim part = If(VisibleArea.Width > 0 AndAlso VisibleArea.Height > 0, whole.Intersect(VisibleArea), whole)
            If Not inPercent Then Return New Double() {part.Left, part.Top, part.Right, part.Bottom}
            Return New Double() {part.Left / Width * 100.0, part.Top / Height * 100.0, part.Right / Width * 100.0, part.Bottom / Height * 100.0}
        End Function

        Public Property HoveredHandle As Integer
            Get
                Return GetValue(HoveredHandleProperty)
            End Get
            Set(value As Integer)
                SetValue(HoveredHandleProperty, value)
            End Set
        End Property

        ''' <summary>Hebt die Linie unter dem Zeiger hervor und liefert den Mauszeiger dazu. Gilt nur
        ''' fuer den linearen Verlauf; sonst Nothing. <paramref name="point"/> in Pixeln dieses
        ''' Steuerelements, <paramref name="slopPixels"/> wie beim Anfassen. Im Zug
        ''' (<paramref name="dragging"/>) bleibt der gefasste Griff hervorgehoben.</summary>
        Public Function UpdateHover(point As Point, slopPixels As Double, dragging As Boolean) As Cursor
            Dim geo = GeometryValues
            If Not IsVisible OrElse Not MaskGradientHandles.HasLinearLines(geo) Then
                HoveredHandle = MaskGradientHandles.NoHandle
                Return Nothing
            End If
            If Not dragging Then
                HoveredHandle = If(New Rect(0, 0, Width, Height).Contains(point),
                                   MaskGradientHandles.HitTest(geo, point.X, point.Y, slopPixels, slopPixels, VisibleImageArea(inPercent:=False)),
                                   MaskGradientHandles.NoHandle)
            End If
            Select Case HoveredHandle
                Case MaskGradientHandles.StartHandle, MaskGradientHandles.EndHandle,
                     MaskGradientHandles.InnerStartHandle, MaskGradientHandles.InnerEndHandle
                    Dim index = LineIndexOf(HoveredHandle)
                    If index + 3 >= geo.Length Then Return Nothing
                    ' Gezogen wird quer zur Linie.
                    Dim across = Math.Atan2(geo(index + 3) - geo(index + 1), geo(index + 2) - geo(index)) + Math.PI / 2.0
                    Dim stepIndex = CInt(Math.Round(across / (Math.PI / 4.0)))
                    Return ResizeCursors(((stepIndex Mod 4) + 4) Mod 4)
                Case MaskGradientHandles.RotateHandle
                    Return RotateCursor
                Case MaskGradientHandles.MoveHandle
                    Return MoveCursor
                Case Else
                    Return Nothing
            End Select
        End Function

        Private Shared Function LineIndexOf(handle As Integer) As Integer
            Select Case handle
                Case MaskGradientHandles.StartHandle : Return MaskGradientHandles.StartLineIndex
                Case MaskGradientHandles.InnerStartHandle : Return MaskGradientHandles.InnerStartLineIndex
                Case MaskGradientHandles.InnerEndHandle : Return MaskGradientHandles.InnerEndLineIndex
                Case Else : Return MaskGradientHandles.EndLineIndex
            End Select
        End Function

        Public Property GeometryValues As Double()
            Get
                Return GetValue(GeometryValuesProperty)
            End Get
            Set(value As Double())
                SetValue(GeometryValuesProperty, value)
            End Set
        End Property

        Public Property StrokeBrush As IBrush
            Get
                Return GetValue(StrokeBrushProperty)
            End Get
            Set(value As IBrush)
                SetValue(StrokeBrushProperty, value)
            End Set
        End Property

        Public Overrides Sub Render(context As DrawingContext)
            Dim g = GeometryValues
            If g Is Nothing OrElse g.Length < 8 Then Return
            Dim a = New Point(g(0), g(1))
            Dim b = New Point(g(2), g(3))
            Dim ratio = g(4)
            Dim uebergang = Math.Max(0.0, Math.Min(100.0, g(5))) / 100.0
            If g(6) <= 0.5 Then
                DrawLinearLines(context, g)
                Return
            End If

            ' Zwei Stifte übereinander: ein dunkler, breiter darunter, damit die Achse auch auf
            ' hellem Himmel sichtbar bleibt (dieselbe Überlegung wie bei den Laufameisen).
            Dim schatten = New Pen(New SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), 3.0)
            Dim line = New Pen(StrokeBrush, 1.4)
            Dim gentle = New Pen(New SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1.0)

            Dim dx = b.X - a.X, dy = b.Y - a.Y
            Dim laenge = Math.Sqrt(dx * dx + dy * dy)
            If laenge < 0.5 Then Return
            Dim ex = dx / laenge, ey = dy / laenge

            ' Aussenkante der Ellipse und die innere Grenze des Übergangs.
            Dim r2 = Math.Max(0.05, ratio) * laenge
            Dim inner = Math.Max(0.0, 1.0 - uebergang)
            If MaskGradientHandles.HasSkewedAxes(g) Then
                Dim axes = MaskGradientHandles.SkewedMatrix(g)
                DrawSkewedEllipse(context, schatten, axes, 1.0)
                DrawSkewedEllipse(context, line, axes, 1.0)
                If inner > 0.02 Then DrawSkewedEllipse(context, gentle, axes, inner)
                DrawHandle(context, a, False)
                DrawHandle(context, b, True)
                DrawHandle(context, New Point(g(MaskGradientHandles.SideIndex), g(MaskGradientHandles.SideIndex + 1)), True)
                Return
            End If
            DrawEllipseOutline(context, schatten, a, laenge, r2, ex, ey)
            DrawEllipseOutline(context, line, a, laenge, r2, ex, ey)
            If inner > 0.02 Then DrawEllipseOutline(context, gentle, a, laenge * inner, r2 * inner, ex, ey)

            DrawHandle(context, a, False)
            DrawHandle(context, b, True)
            ' Dazu ein Griff QUER zur Achse: dort endet die zweite Halbachse, und daran laesst sich die
            ' Stauchung ziehen. Ohne ihn waere sie das einzige Mass der Ellipse, das nur der Regler kann.
            DrawHandle(context, New Point(a.X - ey * r2, a.Y + ex * r2), True)
        End Sub

        ' Das Muster der Linien in Bildschirmpunkten. Die Punkte der Mitte haben den halben Abstand der
        ' Striche: faellt eine innere Linie auf die Mitte, stehen sie in deren Luecken.
        Private Const DashPeriod As Double = 16.0
        Private Const DashLength As Double = 10.0
        Private Const DotPeriod As Double = DashPeriod / 2.0

        ''' <summary>Die Linien des linearen Verlaufs quer ueber die ganze Bildflaeche, mit dunklem Saum,
        ''' damit sie auch auf hellem Himmel zu sehen sind: gestrichelt die beiden Grenzen, die am Ende
        ''' kraeftiger als die am Anfang, gepunktet die Mitte. Beidseitig sind es fuenf: kraeftig die
        ''' inneren, duenner die aeusseren; ein Paar wandert gemeinsam und wird gemeinsam
        ''' hervorgehoben. Zuoberst die beiden Drehpunkte.</summary>
        Private Sub DrawLinearLines(context As DrawingContext, g As Double())
            If Not MaskGradientHandles.HasLinearLines(g) Then Return
            Dim area = VisibleImageArea(inPercent:=False)
            If area Is Nothing Then Return
            Dim rotating = HoveredHandle = MaskGradientHandles.RotateHandle
            DrawPatternLine(context, g, MaskGradientHandles.MiddleLineIndex, area, 2.6, rotating, dotted:=True)
            If MaskGradientHandles.IsTwoSided(g) Then
                Dim outer = HoveredHandle = MaskGradientHandles.StartHandle OrElse HoveredHandle = MaskGradientHandles.EndHandle
                Dim inner = HoveredHandle = MaskGradientHandles.InnerStartHandle OrElse HoveredHandle = MaskGradientHandles.InnerEndHandle
                DrawPatternLine(context, g, MaskGradientHandles.StartLineIndex, area, 1.6, outer)
                DrawPatternLine(context, g, MaskGradientHandles.EndLineIndex, area, 1.6, outer)
                DrawPatternLine(context, g, MaskGradientHandles.InnerStartLineIndex, area, 2.8, inner)
                DrawPatternLine(context, g, MaskGradientHandles.InnerEndLineIndex, area, 2.8, inner)
            Else
                DrawPatternLine(context, g, MaskGradientHandles.StartLineIndex, area, 1.6, HoveredHandle = MaskGradientHandles.StartHandle)
                DrawPatternLine(context, g, MaskGradientHandles.EndLineIndex, area, 2.8, HoveredHandle = MaskGradientHandles.EndHandle)
            End If
            Dim points = MaskGradientHandles.RotationPoints(g, MaskGradientHandles.GripScreenPoints, MaskGradientHandles.GripScreenPoints, area)
            If points Is Nothing Then Return
            DrawRotationPoint(context, New Point(points(0), points(1)), rotating)
            If points(0) <> points(2) OrElse points(1) <> points(3) Then DrawRotationPoint(context, New Point(points(2), points(3)), rotating)
        End Sub

        ''' <summary>Eine Linie als Striche oder Punkte, Saum und Farbe mit demselben Muster. Gezaehlt wird
        ''' von der Stelle aus, an der die Achse sie kreuzt: dort sitzt immer die Mitte eines Strichs, das
        ''' Muster haengt also am Verlauf und laeuft beim Ziehen und Verschieben nicht an ihm
        ''' entlang.</summary>
        Private Sub DrawPatternLine(context As DrawingContext, g As Double(), index As Integer, area As Double(),
                                    thickness As Double, highlighted As Boolean, Optional dotted As Boolean = False)
            Dim dx = g(index + 2) - g(index), dy = g(index + 3) - g(index + 1)
            Dim length = Math.Sqrt(dx * dx + dy * dy)
            If length < 0.0001 Then Return
            dx /= length
            dy /= length
            Dim x = (g(index) + g(index + 2)) / 2.0, y = (g(index + 1) + g(index + 3)) / 2.0
            Dim low, high As Double
            If Not MaskGradientHandles.ClipLine(x, y, dx, dy, area(0), area(1), area(2), area(3), low, high) Then Return
            Dim period = If(dotted, DotPeriod, DashPeriod), halfDash = If(dotted, 0.01, DashLength / 2.0)
            Dim pattern As New StreamGeometry()
            Using ctx = pattern.Open()
                For i = CLng(Math.Ceiling((low - halfDash) / period)) To CLng(Math.Floor((high + halfDash) / period))
                    Dim first = Math.Max(low, i * period - halfDash), last = Math.Min(high, i * period + halfDash)
                    If last <= first Then Continue For
                    ctx.BeginFigure(New Point(x + dx * first, y + dy * first), False)
                    ctx.LineTo(New Point(x + dx * last, y + dy * last))
                    ctx.EndFigure(False)
                Next
            End Using
            If highlighted Then thickness += 1.6
            Dim cap = If(dotted, PenLineCap.Round, PenLineCap.Flat)
            context.DrawGeometry(Nothing, New Pen(New SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), thickness + 2.0, lineCap:=cap), pattern)
            context.DrawGeometry(Nothing, New Pen(StrokeBrush, thickness, lineCap:=cap), pattern)
        End Sub

        ''' <summary>Ein Drehpunkt: Akzentfarbe, heller Rand, dunkler Saum.</summary>
        Private Sub DrawRotationPoint(context As DrawingContext, p As Point, highlighted As Boolean)
            Dim radius = If(highlighted, 7.0, 5.5)
            context.DrawEllipse(New SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Nothing, p, radius + 3.0, radius + 3.0)
            context.DrawEllipse(Brushes.White, Nothing, p, radius + 1.75, radius + 1.75)
            context.DrawEllipse(StrokeBrush, Nothing, p, radius, radius)
        End Sub

        Private Shared Sub DrawEllipseOutline(context As DrawingContext, pen As Pen, center As Point,
                                          r1 As Double, r2 As Double, ex As Double, ey As Double)
            ' Avalonia kennt keine gedrehte Ellipse als Grundform - der Umriss wird deshalb aus
            ' Stützpunkten gezogen. 72 Schritte sind auch bei Vollbild-Ellipsen glatt.
            Dim geo As New StreamGeometry()
            Using ctx = geo.Open()
                For i = 0 To 72
                    Dim w = i / 72.0 * 2.0 * Math.PI
                    Dim lx = Math.Cos(w) * r1, ly = Math.Sin(w) * r2
                    Dim p = New Point(center.X + lx * ex - ly * ey, center.Y + lx * ey + ly * ex)
                    If i = 0 Then ctx.BeginFigure(p, False) Else ctx.LineTo(p)
                Next
                ctx.EndFigure(True)
            End Using
            context.DrawGeometry(Nothing, pen, geo)
        End Sub

        ''' <summary>Der Umriss einer schiefen Ellipse: der Kreis mit <paramref name="radius"/> durch die
        ''' Abbildung der beiden Halbachsen.</summary>
        Private Shared Sub DrawSkewedEllipse(context As DrawingContext, pen As Pen, axes As SkiaSharp.SKMatrix, radius As Double)
            Dim geo As New StreamGeometry()
            Using ctx = geo.Open()
                For i = 0 To 72
                    Dim w = i / 72.0 * 2.0 * Math.PI
                    Dim mapped = axes.MapPoint(New SkiaSharp.SKPoint(CSng(Math.Cos(w) * radius), CSng(Math.Sin(w) * radius)))
                    Dim p = New Point(mapped.X, mapped.Y)
                    If i = 0 Then ctx.BeginFigure(p, False) Else ctx.LineTo(p)
                Next
                ctx.EndFigure(True)
            End Using
            context.DrawGeometry(Nothing, pen, geo)
        End Sub

        ''' <summary>Der Endpunkt ist gefüllt, der Startpunkt hohl - so sieht man auch bei
        ''' gedrehtem Verlauf sofort, welches Ende die volle Wirkung trägt.</summary>
        Private Sub DrawHandle(context As DrawingContext, p As Point, filled As Boolean)
            Dim border = New Pen(New SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 2.5)
            Dim pen = New Pen(StrokeBrush, 1.6)
            context.DrawEllipse(Nothing, border, p, HandleRadius, HandleRadius)
            context.DrawEllipse(If(filled, StrokeBrush, New SolidColorBrush(Color.FromArgb(70, 255, 255, 255))),
                                pen, p, HandleRadius, HandleRadius)
        End Sub

    End Class

End Namespace
