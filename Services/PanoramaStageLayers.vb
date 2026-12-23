Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Was die Ansicht des Panoramas aus der gefundenen Lage zeichnet: die Reihenfolge der Aufnahmen von links nach
    ''' rechts, den Umriss einer Aufnahme, die Naehte und eine Aufnahme allein an ihrem Platz. Rechnet nur
    ''' mit <see cref="PanoramaAlignment"/> und <see cref="PanoramaSeamMap"/>, aendert nichts am Ergebnis.
    ''' </summary>
    Friend NotInheritable Class PanoramaStageLayers

        Private Sub New()
        End Sub

        ''' <summary>Aufnahmen, deren Mitten waagerecht naeher als dieser Anteil ihrer Breite liegen, stehen
        ''' uebereinander: dann zaehlt oben vor unten.</summary>
        Private Const SameColumnShare As Double = 0.25
        ''' <summary>Punkte je Kante des Umrisses; der Zylinder biegt sie.</summary>
        Private Const EdgeSteps As Integer = 24
        ''' <summary>Farbe der Naehte, auf Himmel wie auf dunklem Grund zu sehen.</summary>
        Private Shared ReadOnly SeamColor As New SKColor(255, 176, 32)

        ''' <summary>Die Aufnahmen der Gruppe von links nach rechts, bei mehreren Reihen je Spalte von oben nach
        ''' unten; Stellen der Eingabe.</summary>
        Public Shared Function LeftToRight(alignment As PanoramaAlignment) As List(Of Integer)
            Dim places = alignment.Group.Select(
                Function(index)
                    Dim camera = alignment.Cameras(index)
                    Dim box = alignment.Projection.FrameBounds(camera)
                    Dim center = alignment.Projection.FrameToCanvas(camera, (camera.Width - 1) / 2.0, (camera.Height - 1) / 2.0)
                    Return (Index:=index, U:=center.U, V:=center.V, Width:=box.Right - box.Left)
                End Function).OrderBy(Function(p) p.U).ToList()
            Dim result As New List(Of Integer)()
            Dim start = 0
            While start < places.Count
                Dim finish = start + 1
                While finish < places.Count AndAlso places(finish).U - places(start).U < SameColumnShare * places(start).Width
                    finish += 1
                End While
                result.AddRange(places.Skip(start).Take(finish - start).OrderBy(Function(p) p.V).Select(Function(p) p.Index))
                start = finish
            End While
            Return result
        End Function

        ''' <summary>Der Umriss einer Aufnahme in Anteilen der Leinwand, als Linienzuege; mehrere, wenn sie ueber den
        ''' Schnitt eines vollen Kreises reicht. Leer fuer eine ausgelassene Aufnahme.</summary>
        Public Shared Function Outline(alignment As PanoramaAlignment, index As Integer) As List(Of List(Of (X As Double, Y As Double)))
            Dim result As New List(Of List(Of (X As Double, Y As Double)))()
            If alignment?.Projection Is Nothing OrElse index < 0 OrElse index >= alignment.Cameras.Length OrElse alignment.Cameras(index) Is Nothing Then Return result
            Dim camera = alignment.Cameras(index), projection = alignment.Projection
            Dim right = camera.Width - 1.0, bottom = camera.Height - 1.0
            Dim corners = {(X:=0.0, Y:=0.0), (X:=right, Y:=0.0), (X:=right, Y:=bottom), (X:=0.0, Y:=bottom), (X:=0.0, Y:=0.0)}
            Dim current As New List(Of (X As Double, Y As Double))()
            Dim previousU = Double.NaN
            For edge = 0 To 3
                For stepIndex = If(edge = 0, 0, 1) To EdgeSteps
                    Dim t = stepIndex / CDbl(EdgeSteps)
                    Dim p = projection.FrameToCanvas(camera, corners(edge).X + t * (corners(edge + 1).X - corners(edge).X),
                                                     corners(edge).Y + t * (corners(edge + 1).Y - corners(edge).Y))
                    ' Ein Sprung ueber die halbe Leinwand ist der Schnitt des Kreises.
                    Dim jumps = alignment.IsFullCircle AndAlso Math.Abs(p.U - previousU) > projection.CanvasWidth / 2.0
                    If Double.IsNaN(p.U) OrElse jumps Then
                        If current.Count > 1 Then result.Add(current)
                        current = New List(Of (X As Double, Y As Double))()
                    End If
                    If Not Double.IsNaN(p.U) Then current.Add(((p.U + 0.5) / projection.CanvasWidth, (p.V + 0.5) / projection.CanvasHeight))
                    previousU = p.U
                Next
            Next
            If current.Count > 1 Then result.Add(current)
            Return result
        End Function

        ''' <summary>Die Naehte als durchsichtige Ebene von <paramref name="width"/> mal <paramref name="height"/>
        ''' Punkten: gezeichnet, wo in der Naehe eine andere Aufnahme beginnt. Der Rand des Panoramas ist keine
        ''' Naht.</summary>
        Public Shared Function SeamLayer(map As PanoramaSeamMap, canvasWidth As Integer, canvasHeight As Integer,
                                         width As Integer, height As Integer) As SKBitmap
            If map?.Labels Is Nothing OrElse width < 1 OrElse height < 1 OrElse canvasWidth < 1 OrElse canvasHeight < 1 Then Return Nothing
            Dim columns(width - 1) As Integer
            For x = 0 To width - 1
                columns(x) = Math.Min(map.Width - 1, CInt(Math.Floor((x + 0.5) * canvasWidth / width)) \ map.Cell)
            Next
            Dim rows(height - 1) As Integer
            For y = 0 To height - 1
                rows(y) = Math.Min(map.Height - 1, CInt(Math.Floor((y + 0.5) * canvasHeight / height)) \ map.Cell)
            Next
            Dim reach = Math.Max(1, Math.Max(width, height) \ 1000)
            Dim output(width * height - 1) As SKColor
            Parallel.For(0, height,
                Sub(y)
                    For x = 0 To width - 1
                        Dim own = map.Labels(rows(y) * map.Width + columns(x))
                        If own = PanoramaSeamMap.None Then Continue For
                        Dim across = map.Labels(rows(y) * map.Width + columns(Math.Min(width - 1, x + reach)))
                        Dim down = map.Labels(rows(Math.Min(height - 1, y + reach)) * map.Width + columns(x))
                        If (across <> own AndAlso across <> PanoramaSeamMap.None) OrElse (down <> own AndAlso down <> PanoramaSeamMap.None) Then
                            output(y * width + x) = SeamColor
                        End If
                    Next
                End Sub)
            Return LayerOf(output, width, height)
        End Function

        ''' <summary>Eine entwickelte Aufnahme allein an ihrem Platz im Panorama, sonst durchsichtig.</summary>
        ''' <param name="shot">Die ganze Aufnahme in beliebiger Groesse.</param>
        Public Shared Function ShotLayer(shot As SKBitmap, alignment As PanoramaAlignment, index As Integer,
                                         width As Integer, height As Integer) As SKBitmap
            If shot Is Nothing OrElse alignment?.Projection Is Nothing OrElse index < 0 OrElse index >= alignment.Cameras.Length OrElse
               alignment.Cameras(index) Is Nothing OrElse width < 1 OrElse height < 1 Then Return Nothing
            Dim camera = alignment.Cameras(index), projection = alignment.Projection
            Dim source = shot.Pixels
            Dim shotWidth = shot.Width, shotHeight = shot.Height
            Dim output(width * height - 1) As SKColor
            Parallel.For(0, height,
                Sub(y)
                    Dim v = (y + 0.5) * projection.CanvasHeight / height - 0.5
                    For x = 0 To width - 1
                        Dim p = projection.CanvasToFrame(camera, (x + 0.5) * projection.CanvasWidth / width - 0.5, v)
                        If Not camera.Contains(p.X, p.Y) Then Continue For
                        output(y * width + x) = Sample(source, shotWidth, shotHeight,
                                                       (p.X + 0.5) * shotWidth / camera.Width - 0.5, (p.Y + 0.5) * shotHeight / camera.Height - 0.5)
                    Next
                End Sub)
            Return LayerOf(output, width, height)
        End Function

        ''' <summary>Der Wert zwischen vier Punkten.</summary>
        Private Shared Function Sample(source As SKColor(), width As Integer, height As Integer, x As Double, y As Double) As SKColor
            Dim px = Math.Max(0.0, Math.Min(width - 1.0, x)), py = Math.Max(0.0, Math.Min(height - 1.0, y))
            Dim x0 = CInt(Math.Floor(px)), y0 = CInt(Math.Floor(py))
            Dim x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1)
            Dim fx = px - x0, fy = py - y0
            Dim a = source(y0 * width + x0), b = source(y0 * width + x1), c = source(y1 * width + x0), d = source(y1 * width + x1)
            Dim mix = Function(va As Byte, vb As Byte, vc As Byte, vd As Byte) CByte(Math.Round(
                (va * (1.0 - fx) + vb * fx) * (1.0 - fy) + (vc * (1.0 - fx) + vd * fx) * fy))
            Return New SKColor(mix(a.Red, b.Red, c.Red, d.Red), mix(a.Green, b.Green, c.Green, d.Green), mix(a.Blue, b.Blue, c.Blue, d.Blue))
        End Function

        Private Shared Function LayerOf(pixels As SKColor(), width As Integer, height As Integer) As SKBitmap
            Dim layer As New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))
            layer.Pixels = pixels
            Return layer
        End Function

    End Class

End Namespace
