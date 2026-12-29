Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ' Der Abstand zur Auswahlkante fuer die Kontur ab MaskedAdjustmentLayer.StrokeEdgeVersion 1.
    '
    ' Eine Karte zum naechsten PUNKT (SquaredDistanceToFeature) kennt nur ganze Punkte: an Kreisen und
    ' schraegen Kanten springt der Abstand, und eine schmale Linie wird abwechselnd duenner und dicker.
    ' Hier liegt die Kante als Linienzug zwischen den Punkten, dort wo die Deckung der Maske die Haelfte
    ' erreicht, und gemessen wird zu diesem Linienzug.
    Partial Public Class ImageProcessor

        ''' <summary>Die Schwelle, die <c>Deckung &gt;= 128</c> entspricht.</summary>
        Private Const EdgeThreshold As Single = 127.5F
        ''' <summary>Zeilen je Block. Fest, damit das Ergebnis nicht von der Zahl der Kerne abhaengt.</summary>
        Private Const EdgeRowBlock As Integer = 128
        ''' <summary>Ab diesem Kosinus zwischen den Richtungen davor und danach gilt eine Ecke als rund.</summary>
        Private Const EdgeCornerCosine As Single = 0.5F

        ''' <summary>Ein Stueck der Auswahlkante, in Punkten des Rasters (Mitte eines Punkts = ganze Zahl).</summary>
        Private Structure EdgeSegment
            Public X0, Y0, X1, Y1 As Single
            ''' <summary>Die Masche, aus der es stammt.</summary>
            Public CellX, CellY As Integer
        End Structure

        ''' <summary>Abstand jedes Punkts zur Auswahlkante in Bildpunkten, innen positiv, aussen negativ,
        ''' gedeckelt bei <paramref name="reach"/>. Rund: euklidisch. Eckig: der Schachbrettabstand
        ''' max(|dx|, |dy|), wie <see cref="DistanceToFeature"/>.</summary>
        Private Shared Function SignedEdgeDistance(coverage As Byte(), w As Integer, h As Integer, reach As Single,
                                                   squareCorners As Boolean) As Single()
            Dim segments = SelectionEdgeSegments(coverage, w, h)
            Dim result(w * h - 1) As Single
            ' Erstes Stueck je Maschenzeile: die Bloecke nehmen sich nur, was sie erreichen koennen.
            Dim firstOfRow(h) As Integer
            For Each s In segments
                firstOfRow(s.CellY + 1) += 1
            Next
            For y = 1 To h
                firstOfRow(y) += firstOfRow(y - 1)
            Next
            Dim margin = CInt(Math.Ceiling(reach)) + 2
            Dim fill =
                Sub(blockIndex As Integer)
                    Dim top = blockIndex * EdgeRowBlock, bottom = Math.Min(h, top + EdgeRowBlock)
                    FillEdgeDistance(coverage, w, h, segments, firstOfRow, top, bottom, margin, reach, squareCorners, result)
                End Sub
            Dim blocks = (h + EdgeRowBlock - 1) \ EdgeRowBlock
            If SerialGeometryForChecks OrElse CLng(w) * h < ParallelPixelThreshold Then
                For i = 0 To blocks - 1
                    fill(i)
                Next
            Else
                Parallel.For(0, blocks, fill)
            End If
            Return result
        End Function

        ''' <summary>Ein Block Zeilen: jeder Punkt an der Kante kennt sein Stueck, und von dort reichen es
        ''' die Nachbarn in vier Durchgaengen weiter, bis zum Deckel. Der Block rechnet rundum so viele
        ''' Zeilen mit, wie der Deckel reicht, und stimmt deshalb mit dem Nachbarblock ueberein.</summary>
        Private Shared Sub FillEdgeDistance(coverage As Byte(), w As Integer, h As Integer, segments As EdgeSegment(), firstOfRow As Integer(),
                                            top As Integer, bottom As Integer, margin As Integer, reach As Single,
                                            squareCorners As Boolean, result As Single())
            Dim y0 = Math.Max(0, top - margin), y1 = Math.Min(h, bottom + margin)
            Dim first = firstOfRow(y0), last = firstOfRow(Math.Max(y0, Math.Min(h, y1 - 1)))
            If last > first Then
                Dim rows = y1 - y0
                Dim best(rows * w - 1) As Single
                Dim owner(rows * w - 1) As Integer
                Array.Fill(best, Single.MaxValue)
                Array.Fill(owner, -1)
                For s = first To last - 1
                    Dim cx = segments(s).CellX, cy = segments(s).CellY - y0
                    For dy = 0 To 1
                        For dx = 0 To 1
                            OfferSegment(segments, s, cx + dx, cy + dy, y0, w, best, owner, Single.MaxValue, squareCorners)
                        Next
                    Next
                Next
                Dim limit = reach + 1.0F
                For y = 1 To rows - 1
                    Dim o = y * w
                    For x = 0 To w - 1
                        If x > 0 Then TakeFrom(o + x - w - 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        TakeFrom(o + x - w, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        If x < w - 1 Then TakeFrom(o + x - w + 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        If x > 0 Then TakeFrom(o + x - 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                    Next
                    For x = w - 2 To 0 Step -1
                        TakeFrom(o + x + 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                    Next
                Next
                For y = rows - 2 To 0 Step -1
                    Dim o = y * w
                    For x = 0 To w - 1
                        If x > 0 Then TakeFrom(o + x + w - 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        TakeFrom(o + x + w, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        If x < w - 1 Then TakeFrom(o + x + w + 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                        If x > 0 Then TakeFrom(o + x - 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                    Next
                    For x = w - 2 To 0 Step -1
                        TakeFrom(o + x + 1, segments, x, y, y0, w, best, owner, limit, squareCorners)
                    Next
                Next
                For y = top To bottom - 1
                    For x = 0 To w - 1
                        Dim d = Math.Min(best((y - y0) * w + x), reach)
                        result(y * w + x) = If(coverage(y * w + x) >= 128, d, -d)
                    Next
                Next
            Else
                For i = top * w To bottom * w - 1
                    result(i) = If(coverage(i) >= 128, reach, -reach)
                Next
            End If
        End Sub

        <System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Private Shared Sub TakeFrom(neighbor As Integer, segments As EdgeSegment(), x As Integer, y As Integer, y0 As Integer, w As Integer,
                                    best As Single(), owner As Integer(), limit As Single, squareCorners As Boolean)
            Dim s = owner(neighbor)
            If s < 0 OrElse s = owner(y * w + x) Then Return
            OfferSegment(segments, s, x, y, y0, w, best, owner, limit, squareCorners)
        End Sub

        Private Shared Sub OfferSegment(segments As EdgeSegment(), s As Integer, x As Integer, y As Integer, y0 As Integer, w As Integer,
                                        best As Single(), owner As Integer(), limit As Single, squareCorners As Boolean)
            Dim i = y * w + x
            Dim d = If(squareCorners, ChessboardDistance(segments(s), x, y + y0), EuclideanDistance(segments(s), x, y + y0))
            If d >= best(i) OrElse d > limit Then Return
            best(i) = d
            owner(i) = s
        End Sub

        Private Shared Function EuclideanDistance(ByRef s As EdgeSegment, x As Single, y As Single) As Single
            Dim ax = s.X1 - s.X0, ay = s.Y1 - s.Y0
            Dim px = x - s.X0, py = y - s.Y0
            Dim length = ax * ax + ay * ay
            Dim t = If(length <= 0.0F, 0.0F, Clamp01((px * ax + py * ay) / length))
            px -= t * ax
            py -= t * ay
            Return CSng(Math.Sqrt(px * px + py * py))
        End Function

        ''' <summary>max(|dx|, |dy|) ist entlang des Stuecks stueckweise linear: das kleinste liegt an einem
        ''' Ende oder dort, wo dx oder dy null wird oder beide gleich gross sind.</summary>
        Private Shared Function ChessboardDistance(ByRef s As EdgeSegment, x As Single, y As Single) As Single
            Dim ax = s.X1 - s.X0, ay = s.Y1 - s.Y0
            Dim px = x - s.X0, py = y - s.Y0
            Dim best = Math.Min(Math.Max(Math.Abs(px), Math.Abs(py)), Math.Max(Math.Abs(px - ax), Math.Abs(py - ay)))
            best = Math.Min(best, ChessboardAt(px, py, ax, ay, px, ax))
            best = Math.Min(best, ChessboardAt(px, py, ax, ay, py, ay))
            best = Math.Min(best, ChessboardAt(px, py, ax, ay, px - py, ax - ay))
            Return Math.Min(best, ChessboardAt(px, py, ax, ay, px + py, ax + ay))
        End Function

        Private Shared Function ChessboardAt(px As Single, py As Single, ax As Single, ay As Single, numerator As Single, denominator As Single) As Single
            If denominator = 0.0F Then Return Single.MaxValue
            Dim t = numerator / denominator
            If t <= 0.0F OrElse t >= 1.0F Then Return Single.MaxValue
            Return Math.Max(Math.Abs(px - t * ax), Math.Abs(py - t * ay))
        End Function

        ' ── Der Linienzug ─────────────────────────────────────────────────────

        ''' <summary>Die Auswahlkante als Stuecke, je Masche zwischen vier Punktmitten hoechstens zwei
        ''' (Ecken: drei), nach Maschenzeilen geordnet. Wo die Kante eine Ecke hat, etwa am Rechteck,
        ''' schnitte die Masche sie schraeg ab; dort laufen beide Seiten bis zu ihrem Schnittpunkt.</summary>
        Private Shared Function SelectionEdgeSegments(coverage As Byte(), w As Integer, h As Integer) As EdgeSegment()
            Dim blocks = (Math.Max(0, h - 1) + EdgeRowBlock - 1) \ EdgeRowBlock
            Dim parts(Math.Max(0, blocks - 1)) As List(Of EdgeSegment)
            Dim collect =
                Sub(blockIndex As Integer)
                    Dim list As New List(Of EdgeSegment)()
                    For y = blockIndex * EdgeRowBlock To Math.Min(h - 1, (blockIndex + 1) * EdgeRowBlock) - 1
                        Dim o = y * w
                        For x = 0 To w - 2
                            Dim inside = If(coverage(o + x) >= 128, 1, 0) + If(coverage(o + x + 1) >= 128, 1, 0) +
                                         If(coverage(o + x + w) >= 128, 1, 0) + If(coverage(o + x + w + 1) >= 128, 1, 0)
                            If inside = 0 OrElse inside = 4 Then Continue For
                            Dim pairs = CellEdges(coverage, w, x, y)
                            AddSegments(list, coverage, w, h, x, y, pairs.From1, pairs.To1)
                            If pairs.From2 >= 0 Then AddSegments(list, coverage, w, h, x, y, pairs.From2, pairs.To2)
                        Next
                    Next
                    parts(blockIndex) = list
                End Sub
            If SerialGeometryForChecks OrElse CLng(w) * h < ParallelPixelThreshold Then
                For i = 0 To blocks - 1
                    collect(i)
                Next
            Else
                Parallel.For(0, blocks, collect)
            End If
            Dim all As New List(Of EdgeSegment)()
            For Each part In parts
                If part IsNot Nothing Then all.AddRange(part)
            Next
            Return all.ToArray()
        End Function

        Private Shared Sub AddSegments(list As List(Of EdgeSegment), coverage As Byte(), w As Integer, h As Integer, x As Integer, y As Integer,
                                       fromEdge As Integer, toEdge As Integer)
            Dim a = EdgePoint(coverage, w, x, y, fromEdge), b = EdgePoint(coverage, w, x, y, toEdge)
            Dim corner As (X As Single, Y As Single) = Nothing
            ' Nur Stuecke ueber Eck koennen eine Ecke abschneiden.
            If ((fromEdge Xor toEdge) And 1) = 1 AndAlso TryFindCorner(coverage, w, h, x, y, fromEdge, toEdge, a, b, corner) Then
                list.Add(New EdgeSegment With {.X0 = a.X, .Y0 = a.Y, .X1 = corner.X, .Y1 = corner.Y, .CellX = x, .CellY = y})
                list.Add(New EdgeSegment With {.X0 = corner.X, .Y0 = corner.Y, .X1 = b.X, .Y1 = b.Y, .CellX = x, .CellY = y})
            Else
                list.Add(New EdgeSegment With {.X0 = a.X, .Y0 = a.Y, .X1 = b.X, .Y1 = b.Y, .CellX = x, .CellY = y})
            End If
        End Sub

        ''' <summary>Die Seiten der Masche (0 oben, 1 rechts, 2 unten, 3 links), zwischen denen die Kante
        ''' laeuft. Liegen sich zwei Punkte schraeg gegenueber, entscheidet die mittlere Deckung, ob sie
        ''' zusammenhaengen. From2 ist -1, wenn es nur ein Stueck gibt.</summary>
        Private Shared Function CellEdges(coverage As Byte(), w As Integer, x As Integer, y As Integer) As (From1 As Integer, To1 As Integer, From2 As Integer, To2 As Integer)
            Dim o = y * w + x
            Dim a = CInt(coverage(o)), b = CInt(coverage(o + 1)), c = CInt(coverage(o + w + 1)), d = CInt(coverage(o + w))
            Dim code = If(a >= 128, 1, 0) + If(b >= 128, 2, 0) + If(c >= 128, 4, 0) + If(d >= 128, 8, 0)
            Dim joined = a + b + c + d >= 510
            Select Case code
                Case 1, 14 : Return (3, 0, -1, -1)
                Case 2, 13 : Return (0, 1, -1, -1)
                Case 4, 11 : Return (1, 2, -1, -1)
                Case 8, 7 : Return (2, 3, -1, -1)
                Case 3, 12 : Return (3, 1, -1, -1)
                Case 6, 9 : Return (0, 2, -1, -1)
                Case 5 : If joined Then Return (0, 1, 2, 3) Else Return (3, 0, 1, 2)
                Case 10 : If joined Then Return (3, 0, 1, 2) Else Return (0, 1, 2, 3)
                Case Else : Return (-1, -1, -1, -1)
            End Select
        End Function

        ''' <summary>Wo die Kante eine Seite der Masche schneidet, zwischen den beiden Punktmitten.</summary>
        Private Shared Function EdgePoint(coverage As Byte(), w As Integer, x As Integer, y As Integer, edge As Integer) As (X As Single, Y As Single)
            Dim o = y * w + x
            Select Case edge
                Case 0 : Return (x + EdgeShare(coverage(o), coverage(o + 1)), y)
                Case 1 : Return (x + 1, y + EdgeShare(coverage(o + 1), coverage(o + w + 1)))
                Case 2 : Return (x + EdgeShare(coverage(o + w), coverage(o + w + 1)), y + 1)
                Case Else : Return (x, y + EdgeShare(coverage(o), coverage(o + w)))
            End Select
        End Function

        Private Shared Function EdgeShare(first As Byte, second As Byte) As Single
            Return (EdgeThreshold - first) / (CSng(second) - first)
        End Function

        ''' <summary>Die Ecke einer Auswahl in dieser Masche: die Stuecke davor und danach, geradeaus
        ''' verlaengert, treffen sich in ihr und stehen deutlich quer zueinander.</summary>
        Private Shared Function TryFindCorner(coverage As Byte(), w As Integer, h As Integer, x As Integer, y As Integer,
                                              fromEdge As Integer, toEdge As Integer,
                                              a As (X As Single, Y As Single), b As (X As Single, Y As Single),
                                              ByRef corner As (X As Single, Y As Single)) As Boolean
            Dim before As (X As Single, Y As Single) = Nothing, after As (X As Single, Y As Single) = Nothing
            If Not TryFollow(coverage, w, h, x, y, fromEdge, before) OrElse Not TryFollow(coverage, w, h, x, y, toEdge, after) Then Return False
            Dim ux = a.X - before.X, uy = a.Y - before.Y, vx = b.X - after.X, vy = b.Y - after.Y
            Dim ul = CSng(Math.Sqrt(ux * ux + uy * uy)), vl = CSng(Math.Sqrt(vx * vx + vy * vy))
            If ul < 0.0001F OrElse vl < 0.0001F Then Return False
            ' Beide Richtungen zeigen auf die Ecke zu; geradeaus stehen sie einander entgegen.
            If -(ux * vx + uy * vy) / (ul * vl) > EdgeCornerCosine Then Return False
            Dim cross = ux * vy - uy * vx
            If Math.Abs(cross) < 0.0001F Then Return False
            Dim t = ((b.X - a.X) * vy - (b.Y - a.Y) * vx) / cross
            Dim s = ((b.X - a.X) * uy - (b.Y - a.Y) * ux) / cross
            If t <= 0.0F OrElse s <= 0.0F Then Return False
            corner = (a.X + t * ux, a.Y + t * uy)
            Return corner.X >= x AndAlso corner.X <= x + 1 AndAlso corner.Y >= y AndAlso corner.Y <= y + 1
        End Function

        ''' <summary>Das andere Ende des Stuecks, das sich in der Nachbarmasche an diese Seite anschliesst.</summary>
        Private Shared Function TryFollow(coverage As Byte(), w As Integer, h As Integer, x As Integer, y As Integer, edge As Integer,
                                          ByRef point As (X As Single, Y As Single)) As Boolean
            Select Case edge
                Case 0 : y -= 1
                Case 1 : x += 1
                Case 2 : y += 1
                Case Else : x -= 1
            End Select
            If x < 0 OrElse y < 0 OrElse x >= w - 1 OrElse y >= h - 1 Then Return False
            Dim entry = (edge + 2) Mod 4
            Dim pairs = CellEdges(coverage, w, x, y)
            Dim other = If(pairs.From1 = entry, pairs.To1, If(pairs.To1 = entry, pairs.From1,
                        If(pairs.From2 = entry, pairs.To2, If(pairs.To2 = entry, pairs.From2, -1))))
            If other < 0 Then Return False
            point = EdgePoint(coverage, w, x, y, other)
            Return True
        End Function

    End Class

End Namespace
