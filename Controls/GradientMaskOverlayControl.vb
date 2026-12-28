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
    ''' durchgehende Linien quer durchs Bild: seine beiden Grenzen und duenner die Mitte. Der radiale
    ''' hat seine beiden Ellipsen und runde Griffe.</summary>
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
        ''' Übergang in Prozent, 1 = radial, 1 = umgekehrt, beim linearen dazu die drei Linien. Genau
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

        Shared Sub New()
            AffectsRender(Of GradientMaskOverlayControl)(GeometryValuesProperty, StrokeBrushProperty, HoveredHandleProperty)
        End Sub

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
                                   MaskGradientHandles.HitTest(geo, point.X, point.Y, slopPixels, slopPixels),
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
            DrawEllipseOutline(context, schatten, a, laenge, r2, ex, ey)
            DrawEllipseOutline(context, line, a, laenge, r2, ex, ey)
            If inner > 0.02 Then DrawEllipseOutline(context, gentle, a, laenge * inner, r2 * inner, ex, ey)

            DrawHandle(context, a, False)
            DrawHandle(context, b, True)
            ' Dazu ein Griff QUER zur Achse: dort endet die zweite Halbachse, und daran laesst sich die
            ' Stauchung ziehen. Ohne ihn waere sie das einzige Mass der Ellipse, das nur der Regler kann.
            DrawHandle(context, New Point(a.X - ey * r2, a.Y + ex * r2), True)
        End Sub

        ''' <summary>Die drei Linien des linearen Verlaufs, jede ueber die ganze Bildflaeche und mit
        ''' dunklem Saum, damit sie auch auf hellem Himmel zu sehen sind. Die Grenze am Ende ist
        ''' kraeftiger als die am Anfang, die Mitte duenner. Beidseitig sind es fuenf: kraeftig die inneren,
        ''' duenner die aeusseren; ein Paar wandert gemeinsam und wird gemeinsam hervorgehoben.</summary>
        Private Sub DrawLinearLines(context As DrawingContext, g As Double())
            If Not MaskGradientHandles.HasLinearLines(g) Then Return
            DrawFullLine(context, g, MaskGradientHandles.MiddleLineIndex, 1.0, HoveredHandle = MaskGradientHandles.RotateHandle)
            If MaskGradientHandles.IsTwoSided(g) Then
                Dim outer = HoveredHandle = MaskGradientHandles.StartHandle OrElse HoveredHandle = MaskGradientHandles.EndHandle
                Dim inner = HoveredHandle = MaskGradientHandles.InnerStartHandle OrElse HoveredHandle = MaskGradientHandles.InnerEndHandle
                DrawFullLine(context, g, MaskGradientHandles.StartLineIndex, 1.6, outer)
                DrawFullLine(context, g, MaskGradientHandles.EndLineIndex, 1.6, outer)
                DrawFullLine(context, g, MaskGradientHandles.InnerStartLineIndex, 2.8, inner)
                DrawFullLine(context, g, MaskGradientHandles.InnerEndLineIndex, 2.8, inner)
                Return
            End If
            DrawFullLine(context, g, MaskGradientHandles.StartLineIndex, 1.6, HoveredHandle = MaskGradientHandles.StartHandle)
            DrawFullLine(context, g, MaskGradientHandles.EndLineIndex, 2.8, HoveredHandle = MaskGradientHandles.EndHandle)
        End Sub

        Private Sub DrawFullLine(context As DrawingContext, g As Double(), index As Integer, thickness As Double, highlighted As Boolean)
            Dim first, last As Point
            If Not ClipLineToArea(g(index), g(index + 1), g(index + 2), g(index + 3), Bounds.Width, Bounds.Height, first, last) Then Return
            If highlighted Then thickness += 1.6
            context.DrawLine(New Pen(New SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), thickness + 2.0), first, last)
            context.DrawLine(New Pen(StrokeBrush, thickness), first, last)
        End Sub

        ''' <summary>Der Abschnitt der Geraden durch zwei Punkte, der auf die Flaeche faellt. False, wenn
        ''' sie daran vorbeilaeuft.</summary>
        Friend Shared Function ClipLineToArea(x1 As Double, y1 As Double, x2 As Double, y2 As Double,
                                              width As Double, height As Double, ByRef first As Point, ByRef last As Point) As Boolean
            Dim dx = x2 - x1, dy = y2 - y1
            If dx * dx + dy * dy < 0.000000001 Then Return False
            Dim low = Double.NegativeInfinity, high = Double.PositiveInfinity
            For Each side In {(Origin:=x1, Direction:=dx, Limit:=width), (Origin:=y1, Direction:=dy, Limit:=height)}
                If Math.Abs(side.Direction) < 0.000000001 Then
                    If side.Origin < 0.0 OrElse side.Origin > side.Limit Then Return False
                    Continue For
                End If
                Dim t1 = -side.Origin / side.Direction, t2 = (side.Limit - side.Origin) / side.Direction
                low = Math.Max(low, Math.Min(t1, t2))
                high = Math.Min(high, Math.Max(t1, t2))
            Next
            If high <= low Then Return False
            first = New Point(x1 + dx * low, y1 + dy * low)
            last = New Point(x1 + dx * high, y1 + dy * high)
            Return True
        End Function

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
