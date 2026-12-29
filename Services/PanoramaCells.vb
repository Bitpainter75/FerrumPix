Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Die kleine Leinwand fuer Helligkeit und Naht: Zellen von <see cref="Cell"/> mal <see cref="Cell"/>
    ''' Leinwandpunkten und je Aufnahme ihre Werte darauf, aus der kleinen Farbfassung. Bei einem vollen Kreis
    ''' ist die letzte Spalte Nachbar der ersten.
    ''' </summary>
    Friend NotInheritable Class PanoramaCells

        ''' <summary>Eine Aufnahme auf der kleinen Leinwand, in ihrem umschliessenden Rechteck. Left darf bei einem
        ''' vollen Kreis ausserhalb der Leinwand liegen.</summary>
        Friend NotInheritable Class Layer
            Public Left As Integer
            Public Top As Integer
            Public Width As Integer
            Public Height As Integer
            ''' <summary>Lineares Licht, drei Werte je Zelle, wie die Datei es liefert; die Karten je Kanal
            ''' (<see cref="PanoramaLens.PlaneGainsAt"/>) sind eingerechnet.</summary>
            Public Values As Single()
            ''' <summary>0 ausserhalb der Aufnahme, 1 darin, 2 darin und am Anschlag.</summary>
            Public State As Byte()
            ''' <summary>Quadrat des Abstands von der Bildmitte, 1 in der Ecke.</summary>
            Public RadiusSquared As Single()
            ''' <summary>Abstand von der Bildmitte im Mass des Rechtecks: 0 Mitte, 1 Rand.</summary>
            Public Reach As Single()
            ''' <summary>Aufhellung aus dem Profil.</summary>
            Public Brightening As Single()
        End Class

        Public Property Cell As Integer
        Public Property Width As Integer
        Public Property Height As Integer
        Public Property Periodic As Boolean
        Public Property Layers As Layer()

        Public Shared Function Create(projection As PanoramaProjection, periodic As Boolean, cameras As IReadOnlyList(Of PanoramaCamera),
                                      thumbnails As IReadOnlyList(Of PanoramaThumbnail), lenses As IReadOnlyList(Of PanoramaLens),
                                      parallel As ParallelOptions) As PanoramaCells
            ' Eine Zelle ist etwa so gross wie ein Block der kleinen Fassung, als naechste Zweierpotenz: damit geht
            ' sie in der Breite eines vollen Kreises auf.
            Dim cell = 1
            While cell * Math.Sqrt(2.0) <= thumbnails(0).Block * projection.RelativeScale AndAlso cell * 2 <= PanoramaProjection.CircleStep
                cell *= 2
            End While
            Dim result As New PanoramaCells With {.Cell = cell, .Periodic = periodic AndAlso projection.CanvasWidth Mod cell = 0,
                                                  .Width = (projection.CanvasWidth + cell - 1) \ cell, .Height = (projection.CanvasHeight + cell - 1) \ cell}
            Dim layers(cameras.Count - 1) As Layer
            For index = 0 To cameras.Count - 1
                parallel.CancellationToken.ThrowIfCancellationRequested()
                layers(index) = result.Place(projection, cameras(index), thumbnails(index), lenses(index), parallel)
            Next
            result.Layers = layers
            Return result
        End Function

        Private Function Place(projection As PanoramaProjection, camera As PanoramaCamera, thumbnail As PanoramaThumbnail, lens As PanoramaLens,
                               parallel As ParallelOptions) As Layer
            Dim box = projection.FrameBounds(camera)
            Dim layer As New Layer With {.Left = CInt(Math.Floor(box.Left / Cell)), .Top = Math.Max(0, CInt(Math.Floor(box.Top / Cell)))}
            Dim right = CInt(Math.Floor(box.Right / Cell)), bottom = Math.Min(Height - 1, CInt(Math.Floor(box.Bottom / Cell)))
            If Not Periodic Then
                layer.Left = Math.Max(0, layer.Left)
                right = Math.Min(Width - 1, right)
            End If
            layer.Width = Math.Max(0, Math.Min(Width, right - layer.Left + 1))
            layer.Height = Math.Max(0, bottom - layer.Top + 1)
            Dim count = layer.Width * layer.Height
            layer.Values = New Single(count * 3 - 1) {}
            layer.State = New Byte(count - 1) {}
            layer.RadiusSquared = New Single(count - 1) {}
            layer.Reach = New Single(count - 1) {}
            layer.Brightening = New Single(count - 1) {}
            Dim block = CDbl(thumbnail.Block), offset = (block - 1) / 2.0
            System.Threading.Tasks.Parallel.For(0, layer.Height, parallel,
                Sub(row)
                    For column = 0 To layer.Width - 1
                        Dim p = projection.CanvasToFrame(camera, (layer.Left + column + 0.5) * Cell - 0.5, (layer.Top + row + 0.5) * Cell - 0.5)
                        ' Ein Block Abstand zum Rand: die Naht soll nicht auf der Kante der Aufnahme laufen.
                        If Not (p.X >= block AndAlso p.Y >= block AndAlso p.X <= camera.Width - 1 - block AndAlso p.Y <= camera.Height - 1 - block) Then Continue For
                        Dim fx = Math.Max(0.0, Math.Min(thumbnail.Width - 1.0, (p.X - offset) / block))
                        Dim fy = Math.Max(0.0, Math.Min(thumbnail.Height - 1.0, (p.Y - offset) / block))
                        Dim x0 = CInt(Math.Floor(fx)), y0 = CInt(Math.Floor(fy))
                        Dim x1 = Math.Min(thumbnail.Width - 1, x0 + 1), y1 = Math.Min(thumbnail.Height - 1, y0 + 1)
                        Dim tx = fx - x0, ty = fy - y0
                        Dim a = y0 * thumbnail.Width + x0, b = y0 * thumbnail.Width + x1
                        Dim c = y1 * thumbnail.Width + x0, d = y1 * thumbnail.Width + x1
                        Dim i = row * layer.Width + column
                        For k = 0 To 2
                            layer.Values(i * 3 + k) = CSng((thumbnail.Pixels(a * 3 + k) * (1 - tx) + thumbnail.Pixels(b * 3 + k) * tx) * (1 - ty) +
                                                           (thumbnail.Pixels(c * 3 + k) * (1 - tx) + thumbnail.Pixels(d * 3 + k) * tx) * ty)
                        Next
                        If lens.HasPlaneGains Then
                            Dim red = 1.0F, green = 1.0F, blue = 1.0F
                            lens.PlaneGainsAt(p.X, p.Y, red, green, blue)
                            layer.Values(i * 3) *= red
                            layer.Values(i * 3 + 1) *= green
                            layer.Values(i * 3 + 2) *= blue
                        End If
                        layer.State(i) = If((thumbnail.Clipped(a) Or thumbnail.Clipped(b) Or thumbnail.Clipped(c) Or thumbnail.Clipped(d)) <> 0, CByte(2), CByte(1))
                        layer.RadiusSquared(i) = CSng(lens.RadiusSquared(p.X, p.Y))
                        layer.Reach(i) = CSng(Math.Max(Math.Abs(2.0 * p.X / (camera.Width - 1) - 1.0), Math.Abs(2.0 * p.Y / (camera.Height - 1) - 1.0)))
                        layer.Brightening(i) = CSng(lens.Brightening(p.X, p.Y))
                    Next
                End Sub)
            Return layer
        End Function

        ''' <summary>Dieselbe Leinwand mit Zellen aus <paramref name="factor"/> mal <paramref name="factor"/> dieser
        ''' Zellen; die Aufnahmen tragen nur Deckung, Anschlag und Abstand. Eine Aufnahme deckt eine Zelle nur ganz
        ''' oder gar nicht.</summary>
        Public Function Coarser(factor As Integer, parallel As ParallelOptions) As PanoramaCells
            Dim result As New PanoramaCells With {.Cell = Cell * factor, .Periodic = Periodic,
                                                  .Width = (Width + factor - 1) \ factor, .Height = (Height + factor - 1) \ factor}
            Dim coarse(Layers.Length - 1) As Layer
            System.Threading.Tasks.Parallel.For(0, Layers.Length, parallel,
                Sub(index)
                    Dim fine = Layers(index)
                    Dim target As New Layer With {.Left = CInt(Math.Floor(fine.Left / CDbl(factor))), .Top = fine.Top \ factor}
                    target.Width = Math.Min(result.Width, CInt(Math.Floor((fine.Left + fine.Width - 1) / CDbl(factor))) - target.Left + 1)
                    target.Height = If(fine.Height = 0, 0, (fine.Top + fine.Height - 1) \ factor - target.Top + 1)
                    target.State = New Byte(target.Width * target.Height - 1) {}
                    target.Reach = New Single(target.State.Length - 1) {}
                    For i = 0 To target.State.Length - 1
                        Dim column = result.CanvasColumn(target, i Mod target.Width) * factor, row = (target.Top + i \ target.Width) * factor
                        Dim seen = 0, clipped = 0, covered = True
                        Dim reach = 0.0F
                        For y = row To Math.Min(Height, row + factor) - 1
                            For x = column To Math.Min(Width, column + factor) - 1
                                Dim at = IndexIn(fine, x, y)
                                If at < 0 Then
                                    covered = False
                                    Exit For
                                End If
                                seen += 1
                                If fine.State(at) = 2 Then clipped += 1
                                reach += fine.Reach(at)
                            Next
                            If Not covered Then Exit For
                        Next
                        If Not covered OrElse seen = 0 Then Continue For
                        target.State(i) = If(clipped * 2 > seen, CByte(2), CByte(1))
                        target.Reach(i) = reach / seen
                    Next
                    coarse(index) = target
                End Sub)
            result.Layers = coarse
            Return result
        End Function

        ''' <summary>Die Stelle einer Leinwandzelle in einer Aufnahme, -1 ausserhalb von ihr.</summary>
        Public Function IndexIn(layer As Layer, column As Integer, row As Integer) As Integer
            Dim x = column - layer.Left, y = row - layer.Top
            If Periodic Then
                If x < 0 Then
                    x += Width
                ElseIf x >= Width Then
                    x -= Width
                End If
            End If
            If x < 0 OrElse x >= layer.Width OrElse y < 0 OrElse y >= layer.Height Then Return -1
            Dim index = y * layer.Width + x
            Return If(layer.State(index) = 0, -1, index)
        End Function

        ''' <summary>Die Leinwandspalte einer Spalte der Aufnahme.</summary>
        Public Function CanvasColumn(layer As Layer, column As Integer) As Integer
            Dim x = layer.Left + column
            If Not Periodic Then Return x
            Return x - Width * CInt(Math.Floor(x / CDbl(Width)))
        End Function
    End Class

End Namespace
