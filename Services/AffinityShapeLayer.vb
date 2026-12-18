Imports System
Imports System.Buffers.Binary
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Ein Pfad ("PCrv") oder ein Rechteck ("ShpN" mit "ShNR") aus einer Affinity-Datei. Wird ein
    ''' Objekt, wo eines ihn treu traegt, sonst ein Bild.
    '''
    ''' Ein Pfad ist eine Folge von Zuegen; jeder nennt, ob er geschlossen ist, und seine Punkte zu
    ''' 18 Byte: X und Y als Double, 1 oder 2 fuer einen Ankerpunkt, 0 fuer einen Griff. Zwischen zwei
    ''' Ankern stehen keine oder zwei Griffe. Gefuellt wird gerade-ungerade.
    ''' </summary>
    Friend NotInheritable Class AffinityShapeLayer
        Implements IDisposable

        Private Const MaxPoints As Integer = 2_000_000

        Private NotInheritable Class Paint
            Public IsStroke As Boolean
            Public Color As SKColor?
            Public StrokeWidth As Double
            Public Stops As (Position As Double, Midpoint As Double, Color As SKColor)()
            Public GradientSpace As AffinityMatrix
        End Class

        Private ReadOnly _paints As New List(Of Paint)()
        Private ReadOnly _outline As SKPath
        Private ReadOnly _bounds As SKRect
        Private ReadOnly _isPlainRectangle As Boolean
        Private ReadOnly _nodes As List(Of ImageProcessor.PathNode)

        ''' <summary>Weder Fuellung noch Kontur: nichts zu sehen.</summary>
        Public ReadOnly Property IsInvisible As Boolean
            Get
                Return _paints.Count = 0 OrElse _outline.PointCount < 2
            End Get
        End Property

        Public Sub New(node As AffinityObject, readColor As Func(Of AffinityObject, SKColor))
            _outline = New SKPath With {.FillType = SKPathFillType.EvenOdd}
            Try
                If node.Kind = "ShpN" Then
                    _isPlainRectangle = True
                    AddRectangle(node)
                Else
                    _nodes = AddCurves(node)
                End If
                _bounds = _outline.TightBounds
                ReadPaints(node, readColor)
            Catch
                _outline.Dispose()
                Throw
            End Try
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            _outline.Dispose()
        End Sub

        Private Shared Function Missing(message As String) As AffinityUnsupportedException
            Return New AffinityUnsupportedException(AffinityGap.MissingLayer, message)
        End Function

        Private Sub AddRectangle(node As AffinityObject)
            Dim shape = node.Child("Shpe")
            Dim frame = node.Vector("ShpB", 4)
            If shape Is Nothing OrElse shape.Kind <> "ShNR" OrElse frame Is Nothing Then Throw Missing("shape kind")
            ' Die Radien stehen auch dort, wo die Ecken eckig sind; runde Ecken nennt ein eigenes
            ' Feld, das noch niemand gesehen hat.
            If shape.Fields.Keys.Any(Function(k) k <> "AbSz" AndAlso k <> "Lock" AndAlso k <> "ShCR") Then Throw Missing("rectangle corners")
            _outline.AddRect(New SKRect(CSng(frame(0)), CSng(frame(1)), CSng(frame(2)), CSng(frame(3))))
        End Sub

        ''' <summary>Baut den Umriss. Zurueck kommen die Punkte als Stuetzpunkte mit Griffen, wenn es
        ''' genau ein Zug ist, sonst Nothing.</summary>
        Private Function AddCurves(node As AffinityObject) As List(Of ImageProcessor.PathNode)
            Dim curves = node.Child("Crvs")?.Child("Data")
            If curves Is Nothing OrElse curves.Number("0", 0) <> 0 Then Throw Missing("curve data")
            Dim count = curves.Number("1", 0)
            If count < 1 OrElse count > 100_000 Then Throw Missing("curve count")
            Dim total = 0
            Dim nodes As List(Of ImageProcessor.PathNode) = Nothing
            For i = 0 To CInt(count) - 1
                Dim isClosed = curves.Flag((2 + i * 2).ToString(Globalization.CultureInfo.InvariantCulture), False)
                Dim points = curves.Value(Of List(Of Object))((3 + i * 2).ToString(Globalization.CultureInfo.InvariantCulture))
                If points Is Nothing Then Throw Missing("curve points")
                total += points.Count
                If total > MaxPoints Then Throw AffinityContainer.TooLarge("curve points")
                nodes = AddCurve(points, isClosed)
            Next
            Return If(count = 1, nodes, Nothing)
        End Function

        Private Function AddCurve(points As List(Of Object), isClosed As Boolean) As List(Of ImageProcessor.PathNode)
            Dim nodes As New List(Of ImageProcessor.PathNode)()
            Dim controls As New List(Of SKPoint)()
            For Each raw In points
                Dim record = TryCast(raw, Byte())
                If record Is Nothing OrElse record.Length <> 18 Then Throw Missing("curve point")
                Dim x = BinaryPrimitives.ReadDoubleLittleEndian(record), y = BinaryPrimitives.ReadDoubleLittleEndian(record.AsSpan(8))
                If Not (Math.Abs(x) < 10_000_000 AndAlso Math.Abs(y) < 10_000_000) Then Throw Missing("curve point")
                Dim position As New SKPoint(CSng(x), CSng(y))
                If record(16) = 0 Then
                    controls.Add(position)
                    Continue For
                End If
                If record(16) > 2 OrElse (controls.Count <> 0 AndAlso controls.Count <> 2) OrElse (nodes.Count = 0 AndAlso controls.Count > 0) Then Throw Missing("curve point")
                Dim anchor = ImageProcessor.PathNode.Corner(position.X, position.Y)
                If nodes.Count = 0 Then
                    _outline.MoveTo(position)
                ElseIf controls.Count = 2 Then
                    _outline.CubicTo(controls(0), controls(1), position)
                    Dim previous = nodes(nodes.Count - 1)
                    previous.HandleOut = controls(0)
                    nodes(nodes.Count - 1) = previous
                    anchor.HandleIn = controls(1)
                Else
                    _outline.LineTo(position)
                End If
                nodes.Add(anchor)
                controls.Clear()
            Next
            If controls.Count <> 0 Then Throw Missing("curve point")
            If isClosed AndAlso nodes.Count > 1 Then
                _outline.Close()
                ' Der letzte Punkt liegt auf dem ersten: sein eingehender Griff gehoert dorthin.
                Dim first = nodes(0), last = nodes(nodes.Count - 1)
                If nodes.Count > 2 AndAlso SKPoint.Distance(first.Anchor, last.Anchor) < 0.001F Then
                    first.HandleIn = last.HandleIn
                    nodes(0) = first
                    nodes.RemoveAt(nodes.Count - 1)
                End If
            End If
            Return nodes
        End Function

        Private Sub ReadPaints(node As AffinityObject, readColor As Func(Of AffinityObject, SKColor))
            For Each entry In node.Children("BFFl")
                AddPaint(entry, False, 0, readColor)
            Next
            Dim lines = node.Children("LILn"), lineFills = node.Children("LIFl")
            For i = 0 To Math.Min(lines.Count, lineFills.Count) - 1
                Dim style = lines(i).Child("LDeL")
                If Not IsVisibleLine(style) Then Continue For
                Dim weight = style.Number("Wght", 0)
                Dim before = _paints.Count
                AddPaint(lineFills(i), True, weight, readColor)
                If _paints.Count = before Then Continue For
                ' Die eine Linienart, die gesehen ist: durchgezogen, mittig, ohne Pinsel.
                Dim details = style.Value(Of Byte())("Data")
                If details Is Nothing OrElse details.Length <> 12 OrElse details(8) <> 2 OrElse details(9) <> 2 OrElse
                   details(10) <> 1 OrElse details(11) <> 0 OrElse style.Child("Brus") IsNot Nothing OrElse lines(i).Flag("LDSc", False) OrElse
                   lines(i).Flag("LDBe", False) OrElse lines(i).Child("LDeP") IsNot Nothing OrElse lines(i).Number("LDSa", 0) <> 0 Then Throw Missing("stroke style")
            Next
        End Sub

        ''' <summary>Zeichnet diese Linie ("LSty") etwas? Die Art steht im neunten Byte: 0 keine, 2
        ''' durchgezogen. Eine ausgeschaltete Linie behaelt Breite und Farbe.</summary>
        Friend Shared Function IsVisibleLine(style As AffinityObject) As Boolean
            If style Is Nothing OrElse style.Number("Wght", 0) <= 0 Then Return False
            Dim details = style.Value(Of Byte())("Data")
            Return details Is Nothing OrElse details.Length < 9 OrElse details(8) <> 0
        End Function

        Private Sub AddPaint(entry As AffinityObject, isStroke As Boolean, weight As Double, readColor As Func(Of AffinityObject, SKColor))
            Dim fill = entry.Child("FDeF")
            If fill Is Nothing Then Throw Missing("fill")
            Select Case fill.Kind
                Case "FilN"
                    Return
                Case "FilS"
                    _paints.Add(New Paint With {.IsStroke = isStroke, .StrokeWidth = weight, .Color = readColor(fill.Child("Colr"))})
                Case "FilG"
                    Dim kind = fill.Value(Of Object)("Type")
                    Dim gradient = fill.Child("Grad")
                    If TypeOf kind IsNot AffinityChoice OrElse DirectCast(kind, AffinityChoice).Number <> 0 OrElse DirectCast(kind, AffinityChoice).Revision <> 0 OrElse
                       gradient Is Nothing OrElse entry.Vector("FDeX", 6) Is Nothing Then Throw Missing("gradient kind")
                    Dim positions = gradient.Value(Of List(Of Object))("Posn")
                    Dim colors = gradient.Children("Cols")
                    If positions Is Nothing OrElse positions.Count < 2 OrElse positions.Count <> colors.Count OrElse positions.Count > 1000 Then Throw Missing("gradient stops")
                    Dim stops As New List(Of (Position As Double, Midpoint As Double, Color As SKColor))()
                    For i = 0 To positions.Count - 1
                        Dim stopAt = TryCast(positions(i), Double())
                        If stopAt Is Nothing OrElse stopAt.Length <> 2 OrElse Not Double.IsFinite(stopAt(0)) OrElse Not Double.IsFinite(stopAt(1)) Then Throw Missing("gradient stops")
                        stops.Add((Math.Clamp(stopAt(0), 0, 1), Math.Clamp(stopAt(1), 0.01, 0.99), readColor(colors(i))))
                    Next
                    _paints.Add(New Paint With {.IsStroke = isStroke, .StrokeWidth = weight, .Stops = stops.ToArray(), .GradientSpace = AffinityMatrix.FromNode(entry, "FDeX")})
                Case Else
                    Throw Missing("fill kind")
            End Select
        End Sub

        ''' <summary>Der Verlauf laeuft im eigenen Raum von X = 0 bis 1. Ein Mittelpunkt neben der
        ''' Mitte biegt ihn als Potenz; Skia kennt das nicht und bekommt dafuer Zwischenstufen.</summary>
        Private Shared Function BuildShader(paint As Paint, world As AffinityMatrix) As SKShader
            Dim colors As New List(Of SKColor)(), positions As New List(Of Single)()
            For i = 0 To paint.Stops.Length - 1
                colors.Add(paint.Stops(i).Color)
                positions.Add(CSng(paint.Stops(i).Position))
                If i = paint.Stops.Length - 1 OrElse Math.Abs(paint.Stops(i).Midpoint - 0.5) < 0.001 Then Continue For
                Dim from = paint.Stops(i), target = paint.Stops(i + 1)
                Dim exponent = Math.Log(0.5) / Math.Log(from.Midpoint)
                For part = 1 To 15
                    Dim share = Math.Pow(part / 16.0, exponent)
                    Dim blend = Function(a As Byte, b As Byte) CByte(Math.Round(a + (CDbl(b) - a) * share))
                    colors.Add(New SKColor(blend(from.Color.Red, target.Color.Red), blend(from.Color.Green, target.Color.Green),
                                           blend(from.Color.Blue, target.Color.Blue), blend(from.Color.Alpha, target.Color.Alpha)))
                    positions.Add(CSng(from.Position + (target.Position - from.Position) * part / 16.0))
                Next
            Next
            Return SKShader.CreateLinearGradient(New SKPoint(0, 0), New SKPoint(1, 0), colors.ToArray(), positions.ToArray(),
                                                 SKShaderTileMode.Clamp, paint.GradientSpace.Then(world).ToSkia())
        End Function

        ''' <summary>Pfad oder Rechteck als Objekt, oder Nothing: ein einziger Zug, eine einfarbige
        ''' Fuellung, keine Kontur. Ein Pfad, der sich selbst ueberschneidet, bleibt ein Bild: unsere
        ''' Pfade fuellen anders.</summary>
        Public Function ToShapeObject(world As AffinityMatrix) As ImageAnnotation
            If _paints.Count <> 1 OrElse _paints(0).IsStroke OrElse Not _paints(0).Color.HasValue Then Return Nothing
            Dim annotation As New ImageAnnotation With {
                .FillColor = _paints(0).Color.Value.ToString(), .StrokeColor = "#00000000", .StrokeWidth = 0, .LockAspect = False}
            If _isPlainRectangle Then
                If Not world.IsRightAngled OrElse _bounds.Width * world.ScaleX < 1 OrElse _bounds.Height * world.ScaleY < 1 Then Return Nothing
                annotation.Kind = "Rectangle"
                world.Place(annotation, _bounds.Left, _bounds.Top, _bounds.Right, _bounds.Bottom)
                Return annotation
            End If
            If _nodes Is Nothing OrElse _nodes.Count < 3 OrElse _nodes.Count > 2000 Then Return Nothing
            Using winding As New SKPath(_outline) With {.FillType = SKPathFillType.Winding}, difference = winding.Op(_outline, SKPathOp.Xor)
                If difference Is Nothing Then Return Nothing
                Dim rest = difference.TightBounds
                If Math.Min(rest.Width, rest.Height) > 0.001F * Math.Max(_bounds.Width, _bounds.Height) Then Return Nothing
            End Using
            Using placed As New SKPath()
                _outline.Transform(world.ToSkia(), placed)
                Dim frame = placed.TightBounds
                If frame.Width < 1 OrElse frame.Height < 1 Then Return Nothing
                Dim toPercent = Function(p As SKPoint) As SKPoint
                                    Dim mapped = world.Map(p.X, p.Y)
                                    Return New SKPoint(CSng((mapped.X - frame.Left) / frame.Width * 100.0), CSng((mapped.Y - frame.Top) / frame.Height * 100.0))
                                End Function
                annotation.Kind = "Path"
                annotation.PathClosed = True
                annotation.PathPoints = ImageProcessor.FormatPathPoints(_nodes.Select(
                    Function(n) New ImageProcessor.PathNode With {.Anchor = toPercent(n.Anchor), .HandleIn = toPercent(n.HandleIn), .HandleOut = toPercent(n.HandleOut)}))
                annotation.XPixels = frame.Left
                annotation.YPixels = frame.Top
                annotation.WidthPixels = frame.Width
                annotation.HeightPixels = frame.Height
                Return annotation
            End Using
        End Function

        ''' <summary>Zeichnet in Dokumentkoordinaten.</summary>
        Public Sub Draw(canvas As SKCanvas, world As AffinityMatrix)
            Using placed As New SKPath()
                _outline.Transform(world.ToSkia(), placed)
                placed.FillType = SKPathFillType.EvenOdd
                For Each entry In _paints
                    Using shader = If(entry.Stops Is Nothing, Nothing, BuildShader(entry, world)),
                          paint As New SKPaint With {.IsAntialias = True, .Color = If(entry.Color, SKColors.Black)}
                        If shader IsNot Nothing Then paint.Shader = shader
                        If entry.IsStroke Then
                            paint.Style = SKPaintStyle.Stroke
                            paint.StrokeWidth = CSng(entry.StrokeWidth)
                            paint.StrokeCap = SKStrokeCap.Round
                            paint.StrokeJoin = SKStrokeJoin.Round
                        End If
                        canvas.DrawPath(placed, paint)
                    End Using
                Next
            End Using
        End Sub

        ''' <summary>Das Rechteck, in dem sicher alles liegt, in Dokumentkoordinaten.</summary>
        Public Function InkBounds(world As AffinityMatrix) As (Left As Double, Top As Double, Right As Double, Bottom As Double)
            Dim area = world.MapBounds(_bounds.Left, _bounds.Top, _bounds.Right, _bounds.Bottom)
            Dim reach = 2.0 + _paints.Max(Function(p) p.StrokeWidth)
            Return (area.Left - reach, area.Top - reach, area.Right + reach, area.Bottom + reach)
        End Function

    End Class

End Namespace
