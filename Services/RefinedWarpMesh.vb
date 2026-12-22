Imports System
Imports System.Collections.Generic
Imports System.Runtime.CompilerServices
Imports SkiaSharp

Namespace Services

    ''' <summary>Eine Masche des Knotenrasters mit eigenem, feinerem Raster: Teilung <see cref="M"/>
    ''' je Richtung, also (M + 1) zum Quadrat Knoten, zeilenweise. <see cref="DX"/> und
    ''' <see cref="DY"/> sind der Versatz in Bildprozent gegenueber der unverfeinerten Masche an
    ''' derselben Stelle.</summary>
    Public NotInheritable Class RefinedCell
        Public M As Integer
        Public DX As Double()
        Public DY As Double()

        Public Function Clone() As RefinedCell
            Return New RefinedCell With {.M = M, .DX = CType(DX.Clone(), Double()), .DY = CType(DY.Clone(), Double())}
        End Function
    End Class

    ''' <summary>Ein Knotenraster (<see cref="ObjectWarp"/>, Art "Gitter"), in dem einzelne Maschen
    ''' ein feineres Raster tragen. Das Verfluessigen legt es fuer kleine Pinsel an: das Raster von
    ''' 128 Maschen liegt bei 6000 Bildpunkten rund 47 Punkte auseinander, ein Tupfer von 10 Punkten
    ''' fiel dazwischen und wirkte je nach Lage gar nicht. Ein durchgehend feines Raster waere bei
    ''' 24 MP Millionen Knoten im Rezept und in jeder Vorschau; verfeinert wird deshalb nur, wo
    ''' gemalt wurde.
    '''
    ''' RECHENREGEL. Eine Masche ohne Verfeinerung rechnet genau wie bisher ueber ihre zwei Dreiecke
    ''' (Diagonale links oben nach rechts unten, siehe <see cref="ImageGeometryMapper.MeshPoint"/>).
    ''' Eine verfeinerte Masche wertet an ihren feinen Knoten zuerst diese zwei Dreiecke aus und
    ''' legt den gespeicherten Versatz darauf; gezeichnet und ausgewertet wird sie dann ueber die
    ''' zwei Dreiecke JEDER feinen Masche, in derselben Richtung. Ein Rezept ohne Verfeinerung geht
    ''' an dieser Klasse vorbei und rechnet Bit fuer Bit wie in jeder frueheren Fassung.
    '''
    ''' LUECKENLOS. An einer Kante zwischen zwei Maschen muessen beide Seiten dieselbe Linie
    ''' zeichnen, sonst klafft ein Spalt. <see cref="ResolveEdges"/> legt deshalb fest: die Ecken
    ''' tragen keinen Versatz (sie sind die Knoten des groben Rasters), eine Kante zu einer
    ''' unverfeinerten Masche keinen (dort ist die Kante die gerade Linie zwischen zwei Ecken), und
    ''' zwischen zwei verschieden feinen Maschen bestimmt die groebere die Kante, die feinere legt
    ''' ihre Zwischenknoten auf deren Strecken. Die Teilungen sind Zweierpotenzen, die Knoten der
    ''' groeberen sind damit immer auch Knoten der feineren.</summary>
    Public NotInheritable Class RefinedWarpMesh

        ''' <summary>Die Fassung, die diese Klasse schreibt und liest (ObjectWarp.RefinementVersion).</summary>
        Public Const CurrentVersion As Integer = 1

        ''' <summary>Feinste Teilung einer Masche je Richtung.</summary>
        Public Const MaxSubdivision As Integer = 32

        Public ReadOnly Columns As Integer
        Public ReadOnly Rows As Integer
        Private ReadOnly _nodes As Double()

        ''' <summary>Je Masche des groben Rasters der Platz in den Feldern darunter, -1 fuer keine
        ''' Verfeinerung.</summary>
        Private ReadOnly _slotOfCell As Integer()
        Private ReadOnly _slotCell As Integer()
        Private ReadOnly _slotM As Integer()
        ''' <summary>Die feinen Knoten, fertig aufgeloest: Lage in Bildprozent.</summary>
        Private ReadOnly _slotX As Double()()
        Private ReadOnly _slotY As Double()()

        Private Shared ReadOnly Cache As New ConditionalWeakTable(Of ObjectWarp, RefinedWarpMesh)()
        ' Woraus ein zwischengespeichertes Feld gebaut wurde: wer die Felder eines ObjectWarp
        ' ersetzt, bekommt ein neues.
        Private _builtCells As Integer()
        Private _builtSubdivisions As Integer()
        Private _builtValues As Double()

        Private Sub New(columns As Integer, rows As Integer, nodes As Double(), cells As SortedDictionary(Of Integer, RefinedCell))
            Me.Columns = columns
            Me.Rows = rows
            _nodes = nodes
            _slotOfCell = New Integer(columns * rows - 1) {}
            For i = 0 To _slotOfCell.Length - 1
                _slotOfCell(i) = -1
            Next
            Dim count = cells.Count
            _slotCell = New Integer(count - 1) {}
            _slotM = New Integer(count - 1) {}
            _slotX = New Double(count - 1)() {}
            _slotY = New Double(count - 1)() {}
            Dim slot = 0
            For Each pair In cells
                _slotOfCell(pair.Key) = slot
                _slotCell(slot) = pair.Key
                _slotM(slot) = pair.Value.M
                Dim abs = AbsoluteNodes(columns, nodes, pair.Key, pair.Value)
                _slotX(slot) = abs.X
                _slotY(slot) = abs.Y
                slot += 1
            Next
        End Sub

        ' ── Rezeptwert lesen ────────────────────────────────────────────────────

        ''' <summary>Traegt das Raster eine gueltige Verfeinerung dieser Fassung?</summary>
        Public Shared Function HasRefinement(warp As ObjectWarp) As Boolean
            Return TryGet(warp) IsNot Nothing
        End Function

        ''' <summary>Das aufgeloeste Feld zu einem Rezeptwert, oder Nothing, wenn er keine (gueltige)
        ''' Verfeinerung traegt. Eine kaputte oder fremde Verfeinerung faellt auf das grobe Raster
        ''' zurueck: lieber die Verzerrung ohne Feinheiten als gar keine.</summary>
        Public Shared Function TryGet(warp As ObjectWarp) As RefinedWarpMesh
            If warp Is Nothing OrElse warp.RefinementVersion <> CurrentVersion Then Return Nothing
            ' Je Punkt einer Maske oder eines Objekts wird hier gefragt: der Treffer im Zwischenspeicher
            ' legt deshalb nichts an.
            Dim cached As RefinedWarpMesh = Nothing
            If Cache.TryGetValue(warp, cached) AndAlso cached.IsBuiltFrom(warp) Then Return cached
            If Not String.Equals(warp.Kind, "Gitter", StringComparison.Ordinal) OrElse warp.IsEmpty Then Return Nothing
            Dim cells = ReadCells(warp)
            If cells Is Nothing OrElse cells.Count = 0 Then Return Nothing
            ResolveEdges(warp.Columns, warp.Rows, cells, Nothing)
            Dim built = New RefinedWarpMesh(warp.Columns, warp.Rows, warp.Nodes, cells)
            built._builtCells = warp.RefinedCells
            built._builtSubdivisions = warp.RefinedSubdivisions
            built._builtValues = warp.RefinedNodes
            Cache.AddOrUpdate(warp, built)
            Return built
        End Function

        Private Function IsBuiltFrom(warp As ObjectWarp) As Boolean
            Return _nodes Is warp.Nodes AndAlso _builtCells Is warp.RefinedCells AndAlso
                   _builtSubdivisions Is warp.RefinedSubdivisions AndAlso _builtValues Is warp.RefinedNodes AndAlso
                   Columns = warp.Columns AndAlso Rows = warp.Rows
        End Function

        ''' <summary>Die Verfeinerung eines Rezeptwerts als Maschen, oder Nothing, wenn sie nicht
        ''' zusammenpasst. Geprueft wird alles, was beim Lesen fremder Daten schiefgehen kann:
        ''' Laengen, Reihenfolge, Teilungen, endliche Zahlen.</summary>
        Public Shared Function ReadCells(warp As ObjectWarp) As SortedDictionary(Of Integer, RefinedCell)
            Dim cells = warp.RefinedCells, subs = warp.RefinedSubdivisions, values = warp.RefinedNodes
            If cells Is Nothing OrElse subs Is Nothing OrElse values Is Nothing OrElse cells.Length <> subs.Length Then Return Nothing
            Dim result As New SortedDictionary(Of Integer, RefinedCell)()
            Dim total = warp.Columns * warp.Rows
            Dim offset = 0L
            Dim previous = -1
            For k = 0 To cells.Length - 1
                Dim cell = cells(k), m = subs(k)
                If cell <= previous OrElse cell >= total Then Return Nothing
                If m < 2 OrElse m > MaxSubdivision OrElse (m And (m - 1)) <> 0 Then Return Nothing
                Dim n = (m + 1) * (m + 1)
                If offset + n * 2L > values.Length Then Return Nothing
                Dim rc As New RefinedCell With {.M = m, .DX = New Double(n - 1) {}, .DY = New Double(n - 1) {}}
                For i = 0 To n - 1
                    Dim x = values(CInt(offset + i * 2)), y = values(CInt(offset + i * 2 + 1))
                    If Double.IsNaN(x) OrElse Double.IsInfinity(x) OrElse Double.IsNaN(y) OrElse Double.IsInfinity(y) Then Return Nothing
                    rc.DX(i) = x
                    rc.DY(i) = y
                Next
                offset += n * 2L
                result(cell) = rc
                previous = cell
            Next
            If offset <> values.Length Then Return Nothing
            Return result
        End Function

        ''' <summary>Schreibt Maschen in einen Rezeptwert, Versatz gerundet. Maschen, deren Versatz
        ''' nach dem Runden ueberall 0 ist, fallen weg; bleibt keine, traegt der Wert keine
        ''' Verfeinerung.</summary>
        Public Shared Sub WriteCells(warp As ObjectWarp, cells As IDictionary(Of Integer, RefinedCell), decimals As Integer)
            warp.RefinementVersion = 0
            warp.RefinedCells = Nothing
            warp.RefinedSubdivisions = Nothing
            warp.RefinedNodes = Nothing
            If cells Is Nothing OrElse cells.Count = 0 Then Return
            Dim keys As New List(Of Integer)()
            Dim subs As New List(Of Integer)()
            Dim values As New List(Of Double)()
            For Each pair In New SortedDictionary(Of Integer, RefinedCell)(cells)
                Dim rc = pair.Value
                Dim n = (rc.M + 1) * (rc.M + 1)
                Dim start = values.Count
                Dim moved = False
                For i = 0 To n - 1
                    Dim x = If(decimals >= 0, Math.Round(rc.DX(i), decimals), rc.DX(i))
                    Dim y = If(decimals >= 0, Math.Round(rc.DY(i), decimals), rc.DY(i))
                    ' Minus null schreibt das JSON als "-0"; dieselbe Zahl, nur laenger.
                    If x = 0 Then x = 0
                    If y = 0 Then y = 0
                    If x <> 0 OrElse y <> 0 Then moved = True
                    values.Add(x)
                    values.Add(y)
                Next
                If Not moved Then
                    values.RemoveRange(start, values.Count - start)
                    Continue For
                End If
                keys.Add(pair.Key)
                subs.Add(rc.M)
            Next
            If keys.Count = 0 Then Return
            warp.RefinementVersion = CurrentVersion
            warp.RefinedCells = keys.ToArray()
            warp.RefinedSubdivisions = subs.ToArray()
            warp.RefinedNodes = values.ToArray()
        End Sub

        ' ── Regeln, die Editor und Renderer teilen ──────────────────────────────

        ''' <summary>Die unverfeinerte Masche an der Stelle (tu, tv), beide 0 bis 1 in der Masche:
        ''' ihre zwei Dreiecke, dieselbe Formel wie <see cref="ImageGeometryMapper.MeshPoint"/>. Auf
        ''' einer Kante ergibt das die gerade Linie zwischen deren zwei Ecken, und zwar in beiden
        ''' Maschen, die sich die Kante teilen, mit denselben Zahlen.</summary>
        Public Shared Sub InterpolateCell(ax As Double, ay As Double, bx As Double, by As Double,
                                          cx As Double, cy As Double, dx As Double, dy As Double,
                                          tu As Double, tv As Double, ByRef x As Double, ByRef y As Double)
            If tv <= tu Then
                Dim w0 = 1.0 - tu, w1 = tu - tv, w2 = tv
                x = w0 * ax + w1 * bx + w2 * dx
                y = w0 * ay + w1 * by + w2 * dy
            Else
                Dim w0 = 1.0 - tv, w1 = tu, w2 = tv - tu
                x = w0 * ax + w1 * dx + w2 * cx
                y = w0 * ay + w1 * dy + w2 * cy
            End If
        End Sub

        ''' <summary>Die unverfeinerte Lage aller feinen Knoten einer Masche, in Bildprozent.</summary>
        Public Shared Sub BaseNodes(columns As Integer, nodes As Double(), cell As Integer, m As Integer,
                                    baseX As Double(), baseY As Double())
            Dim stride = columns + 1
            Dim col = cell Mod columns, row = cell \ columns
            Dim ia = (row * stride + col) * 2, ib = ia + 2
            Dim ic = ((row + 1) * stride + col) * 2, id = ic + 2
            Dim ax = nodes(ia), ay = nodes(ia + 1), bx = nodes(ib), by = nodes(ib + 1)
            Dim cx = nodes(ic), cy = nodes(ic + 1), dx = nodes(id), dy = nodes(id + 1)
            For j = 0 To m
                Dim tv = j / CDbl(m)
                For i = 0 To m
                    Dim k = j * (m + 1) + i
                    InterpolateCell(ax, ay, bx, by, cx, cy, dx, dy, i / CDbl(m), tv, baseX(k), baseY(k))
                Next
            Next
        End Sub

        Private Shared Function AbsoluteNodes(columns As Integer, nodes As Double(), cell As Integer, rc As RefinedCell) As (X As Double(), Y As Double())
            Dim n = (rc.M + 1) * (rc.M + 1)
            Dim x(n - 1) As Double, y(n - 1) As Double
            BaseNodes(columns, nodes, cell, rc.M, x, y)
            For k = 0 To n - 1
                x(k) += rc.DX(k)
                y(k) += rc.DY(k)
            Next
            Return (x, y)
        End Function

        ''' <summary>Macht die Kanten lueckenlos, siehe Klassenkommentar. <paramref name="only"/>
        ''' begrenzt auf diese Maschen und ihre Nachbarn; Nothing heisst alle. Liefert die Maschen,
        ''' an denen sich etwas geaendert hat, damit der Editor nur diese nachzieht.
        ''' <paramref name="prepareWrite"/> wird vor jedem Schreiben gefragt und darf eine Kopie
        ''' unterlegen (der Editor teilt Maschen mit seinem Rueckgaengig-Stand).</summary>
        Public Shared Function ResolveEdges(columns As Integer, rows As Integer,
                                            cells As IDictionary(Of Integer, RefinedCell),
                                            only As IEnumerable(Of Integer),
                                            Optional prepareWrite As Func(Of Integer, RefinedCell) = Nothing) As HashSet(Of Integer)
            Dim changed As New HashSet(Of Integer)()
            Dim todo As New SortedSet(Of Integer)()
            If only Is Nothing Then
                For Each k In cells.Keys
                    todo.Add(k)
                Next
            Else
                For Each k In only
                    If Not cells.ContainsKey(k) Then Continue For
                    todo.Add(k)
                    Dim col = k Mod columns, row = k \ columns
                    If col > 0 AndAlso cells.ContainsKey(k - 1) Then todo.Add(k - 1)
                    If col < columns - 1 AndAlso cells.ContainsKey(k + 1) Then todo.Add(k + 1)
                    If row > 0 AndAlso cells.ContainsKey(k - columns) Then todo.Add(k - columns)
                    If row < rows - 1 AndAlso cells.ContainsKey(k + columns) Then todo.Add(k + columns)
                Next
            End If
            For Each k In todo
                Dim col = k Mod columns, row = k \ columns
                ' Kante 0 links, 1 rechts, 2 oben, 3 unten; Nachbar -2 heisst Bildrand.
                For edge = 0 To 3
                    Dim neighbor As Integer
                    Select Case edge
                        Case 0 : neighbor = If(col > 0, k - 1, -2)
                        Case 1 : neighbor = If(col < columns - 1, k + 1, -2)
                        Case 2 : neighbor = If(row > 0, k - columns, -2)
                        Case Else : neighbor = If(row < rows - 1, k + columns, -2)
                    End Select
                    If ResolveEdge(cells, k, edge, neighbor, prepareWrite) Then changed.Add(k)
                Next
                ' Die Ecken sind die Knoten des groben Rasters.
                Dim rc = cells(k)
                Dim m = rc.M
                For Each corner In {0, m, m * (m + 1), m * (m + 1) + m}
                    If rc.DX(corner) <> 0 OrElse rc.DY(corner) <> 0 Then
                        rc = Writable(cells, k, prepareWrite)
                        rc.DX(corner) = 0
                        rc.DY(corner) = 0
                        changed.Add(k)
                    End If
                Next
            Next
            Return changed
        End Function

        Private Shared Function Writable(cells As IDictionary(Of Integer, RefinedCell), k As Integer,
                                         prepareWrite As Func(Of Integer, RefinedCell)) As RefinedCell
            If prepareWrite IsNot Nothing Then Return prepareWrite(k)
            Return cells(k)
        End Function

        ''' <summary>Index des feinen Knotens s (0 bis m) auf Kante edge einer Masche mit Teilung m.</summary>
        Private Shared Function EdgeIndex(m As Integer, edge As Integer, s As Integer) As Integer
            Select Case edge
                Case 0 : Return s * (m + 1)
                Case 1 : Return s * (m + 1) + m
                Case 2 : Return s
                Case Else : Return m * (m + 1) + s
            End Select
        End Function

        Private Shared Function ResolveEdge(cells As IDictionary(Of Integer, RefinedCell), k As Integer, edge As Integer,
                                            neighbor As Integer, prepareWrite As Func(Of Integer, RefinedCell)) As Boolean
            If neighbor = -2 Then Return False
            Dim self = cells(k)
            Dim m = self.M
            Dim other As RefinedCell = Nothing
            If Not cells.TryGetValue(neighbor, other) Then
                ' Unverfeinerte Nachbarin: die Kante ist die gerade Linie, ohne Versatz.
                Dim dirty = False
                For s = 0 To m
                    Dim i = EdgeIndex(m, edge, s)
                    If self.DX(i) <> 0 OrElse self.DY(i) <> 0 Then
                        If Not dirty Then self = Writable(cells, k, prepareWrite)
                        dirty = True
                        self.DX(i) = 0
                        self.DY(i) = 0
                    End If
                Next
                Return dirty
            End If
            Dim mo = other.M
            ' Die groebere bestimmt; bei gleicher Teilung die Masche links bzw. oben.
            If mo > m OrElse (mo = m AndAlso neighbor > k) Then Return False
            Dim otherEdge = If(edge = 0, 1, If(edge = 1, 0, If(edge = 2, 3, 2)))
            Dim stepRatio = m \ mo
            Dim changed = False
            For s = 0 To m
                Dim lower = s \ stepRatio, frac = s Mod stepRatio
                Dim vx As Double, vy As Double
                Dim i0 = EdgeIndex(mo, otherEdge, lower)
                If frac = 0 Then
                    vx = other.DX(i0) : vy = other.DY(i0)
                Else
                    Dim i1 = EdgeIndex(mo, otherEdge, lower + 1)
                    Dim t = frac / CDbl(stepRatio)
                    vx = other.DX(i0) + (other.DX(i1) - other.DX(i0)) * t
                    vy = other.DY(i0) + (other.DY(i1) - other.DY(i0)) * t
                End If
                Dim i = EdgeIndex(m, edge, s)
                If self.DX(i) <> vx OrElse self.DY(i) <> vy Then
                    If Not changed Then self = Writable(cells, k, prepareWrite)
                    changed = True
                    self.DX(i) = vx
                    self.DY(i) = vy
                End If
            Next
            Return changed
        End Function

        ' ── Auswerten ───────────────────────────────────────────────────────────

        ''' <summary>Wohin ein Punkt wandert, Ein- und Ausgabe in Bildpunkten. Ausserhalb einer
        ''' verfeinerten Masche genau <see cref="ImageGeometryMapper.MeshPoint"/>.</summary>
        Public Function Forward(px As Double, py As Double, width As Double, height As Double) As SKPoint
            If width <= 0 OrElse height <= 0 Then Return New SKPoint(CSng(px), CSng(py))
            Dim u = px / width * Columns
            Dim v = py / height * Rows
            Dim c0 = Math.Max(0, Math.Min(Columns - 1, CInt(Math.Floor(u))))
            Dim r0 = Math.Max(0, Math.Min(Rows - 1, CInt(Math.Floor(v))))
            Dim slot = _slotOfCell(r0 * Columns + c0)
            If slot < 0 Then Return ImageGeometryMapper.MeshPoint(_nodes, Columns, Rows, px, py, width, height)
            Dim m = _slotM(slot)
            Dim fu = (u - c0) * m, fv = (v - r0) * m
            Dim fi = Math.Max(0, Math.Min(m - 1, CInt(Math.Floor(fu))))
            Dim fj = Math.Max(0, Math.Min(m - 1, CInt(Math.Floor(fv))))
            Dim xs = _slotX(slot), ys = _slotY(slot)
            Dim ia = fj * (m + 1) + fi, ib = ia + 1, ic = ia + m + 1, id = ic + 1
            Dim x As Double, y As Double
            InterpolateCell(xs(ia), ys(ia), xs(ib), ys(ib), xs(ic), ys(ic), xs(id), ys(id), fu - fi, fv - fj, x, y)
            Return New SKPoint(CSng(x / 100.0 * width), CSng(y / 100.0 * height))
        End Function

        ''' <summary>Alle Dreiecke in Zeichenreihenfolge: je Masche des groben Rasters entweder ihre
        ''' zwei oder die ihres feinen Rasters. <paramref name="emit"/> bekommt je Dreieck seine drei
        ''' Ecken, verzerrt (Bildprozent) und in Ruhe (Masche plus Anteil, also Spalte und Zeile des
        ''' groben Rasters als Gleitzahl).</summary>
        Friend Sub ForEachTriangle(emit As TriangleSink)
            Dim stride = Columns + 1
            For row = 0 To Rows - 1
                For col = 0 To Columns - 1
                    Dim slot = _slotOfCell(row * Columns + col)
                    If slot < 0 Then
                        Dim i00 = row * stride + col, i10 = i00 + 1, i01 = i00 + stride, i11 = i01 + 1
                        emit(_nodes(i00 * 2), _nodes(i00 * 2 + 1), col, row,
                             _nodes(i10 * 2), _nodes(i10 * 2 + 1), col + 1, row,
                             _nodes(i11 * 2), _nodes(i11 * 2 + 1), col + 1, row + 1)
                        emit(_nodes(i00 * 2), _nodes(i00 * 2 + 1), col, row,
                             _nodes(i11 * 2), _nodes(i11 * 2 + 1), col + 1, row + 1,
                             _nodes(i01 * 2), _nodes(i01 * 2 + 1), col, row + 1)
                        Continue For
                    End If
                    Dim m = _slotM(slot)
                    Dim xs = _slotX(slot), ys = _slotY(slot)
                    For j = 0 To m - 1
                        Dim v0 = RestOf(row, j, m), v1 = RestOf(row, j + 1, m)
                        For i = 0 To m - 1
                            Dim u0 = RestOf(col, i, m), u1 = RestOf(col, i + 1, m)
                            Dim a = j * (m + 1) + i, b = a + 1, c = a + m + 1, d = c + 1
                            emit(xs(a), ys(a), u0, v0, xs(b), ys(b), u1, v0, xs(d), ys(d), u1, v1)
                            emit(xs(a), ys(a), u0, v0, xs(d), ys(d), u1, v1, xs(c), ys(c), u0, v1)
                        Next
                    Next
                Next
            Next
        End Sub

        ''' <summary>Ruhelage des feinen Knotens s einer Masche in Spalten (bzw. Zeilen) des groben
        ''' Rasters. Am Ende der Masche genau die naechste Spalte, damit die Ecken mit dem groben
        ''' Raster uebereinstimmen.</summary>
        Private Shared Function RestOf(cellIndex As Integer, s As Integer, m As Integer) As Double
            If s = m Then Return cellIndex + 1
            Return cellIndex + s / CDbl(m)
        End Function

        Friend Delegate Sub TriangleSink(x0 As Double, y0 As Double, u0 As Double, v0 As Double,
                                         x1 As Double, y1 As Double, u1 As Double, v1 As Double,
                                         x2 As Double, y2 As Double, u2 As Double, v2 As Double)

        ''' <summary>Wie viele Dreiecke <see cref="ForEachTriangle"/> liefert.</summary>
        Public ReadOnly Property TriangleCount As Integer
            Get
                Dim total = (Columns * Rows - _slotM.Length) * 2
                For Each m In _slotM
                    total += m * m * 2
                Next
                Return total
            End Get
        End Property

        ' ── Rueckweg ────────────────────────────────────────────────────────────

        Private _inverse As InverseIndex

        ''' <summary>Gegenrichtung zu <see cref="Forward"/>: aus welchem Bildpunkt der angegebene
        ''' hervorgegangen ist. False heisst: aus keinem Dreieck, dort liegt nach der Verzerrung kein
        ''' Bildinhalt mehr. Wie <see cref="ImageGeometryMapper.MeshInversePoint"/>, nur ueber alle
        ''' Dreiecke samt den feinen.</summary>
        Public Function TryInverse(px As Double, py As Double, width As Double, height As Double, ByRef source As SKPoint) As Boolean
            source = New SKPoint(CSng(px), CSng(py))
            If width <= 0 OrElse height <= 0 Then Return True
            Dim index = _inverse
            If index Is Nothing OrElse index.Width <> width OrElse index.Height <> height Then
                index = New InverseIndex(Me, width, height)
                _inverse = index
            End If
            Return index.Find(px, py, Columns, Rows, source)
        End Function

        ''' <summary>Alle Dreiecke in Bildpunkten und je Kachel eines Rasters ueber ihre Huelle die
        ''' Dreiecke, die sie schneiden (in Zeichenreihenfolge, als zusammenhaengende Liste). Die
        ''' Kacheln sind so fein, dass auf eine im Mittel zwei Dreiecke kommen; ein verfeinertes
        ''' Gebiet haette in den Kacheln des groben Rasters Hunderte.</summary>
        Private NotInheritable Class InverseIndex
            Public ReadOnly Width As Double
            Public ReadOnly Height As Double
            Private ReadOnly _x As Double()   ' je Dreieck drei Ecken, verzerrt, Bildpunkte
            Private ReadOnly _y As Double()
            Private ReadOnly _u As Double()   ' Ruhelage in Spalten und Zeilen des groben Rasters
            Private ReadOnly _v As Double()
            Private ReadOnly _start As Integer()
            Private ReadOnly _list As Integer()
            Private ReadOnly _minX As Double, _minY As Double, _cellW As Double, _cellH As Double
            Private ReadOnly _gridW As Integer, _gridH As Integer

            Public Sub New(mesh As RefinedWarpMesh, width As Double, height As Double)
                Me.Width = width
                Me.Height = height
                Dim n = mesh.TriangleCount
                _x = New Double(n * 3 - 1) {} : _y = New Double(n * 3 - 1) {}
                _u = New Double(n * 3 - 1) {} : _v = New Double(n * 3 - 1) {}
                Dim t = 0
                Dim lowX = Double.MaxValue, lowY = Double.MaxValue, highX = Double.MinValue, highY = Double.MinValue
                mesh.ForEachTriangle(
                    Sub(x0, y0, u0, v0, x1, y1, u1, v1, x2, y2, u2, v2)
                        Dim b = t * 3
                        _x(b) = x0 / 100.0 * width : _y(b) = y0 / 100.0 * height : _u(b) = u0 : _v(b) = v0
                        _x(b + 1) = x1 / 100.0 * width : _y(b + 1) = y1 / 100.0 * height : _u(b + 1) = u1 : _v(b + 1) = v1
                        _x(b + 2) = x2 / 100.0 * width : _y(b + 2) = y2 / 100.0 * height : _u(b + 2) = u2 : _v(b + 2) = v2
                        For q = b To b + 2
                            If _x(q) < lowX Then lowX = _x(q)
                            If _x(q) > highX Then highX = _x(q)
                            If _y(q) < lowY Then lowY = _y(q)
                            If _y(q) > highY Then highY = _y(q)
                        Next
                        t += 1
                    End Sub)
                lowX -= 1.0 : lowY -= 1.0 : highX += 1.0 : highY += 1.0
                _minX = lowX : _minY = lowY
                Dim area = Math.Max(1.0, (highX - lowX) * (highY - lowY))
                Dim cellSide = Math.Max(0.5, Math.Sqrt(area / Math.Max(1, n \ 2)))
                _gridW = Math.Max(1, Math.Min(8192, CInt(Math.Ceiling((highX - lowX) / cellSide))))
                _gridH = Math.Max(1, Math.Min(8192, CInt(Math.Ceiling((highY - lowY) / cellSide))))
                _cellW = Math.Max((highX - lowX) / _gridW, 0.000001)
                _cellH = Math.Max((highY - lowY) / _gridH, 0.000001)
                ' Zwei Durchgaenge: zaehlen, dann fuellen. Listen je Kachel waeren bei Millionen
                ' Dreiecken Millionen Objekte.
                Dim counts(_gridW * _gridH) As Integer
                For pass = 0 To 1
                    Dim fill As Integer() = Nothing
                    If pass = 1 Then
                        _start = New Integer(_gridW * _gridH) {}
                        For i = 0 To _gridW * _gridH - 1
                            _start(i + 1) = _start(i) + counts(i)
                        Next
                        _list = New Integer(Math.Max(0, _start(_gridW * _gridH) - 1)) {}
                        fill = CType(_start.Clone(), Integer())
                    End If
                    For tri = 0 To n - 1
                        Dim b = tri * 3
                        Dim fromX = CellX(Math.Min(_x(b), Math.Min(_x(b + 1), _x(b + 2))))
                        Dim toX = CellX(Math.Max(_x(b), Math.Max(_x(b + 1), _x(b + 2))))
                        Dim fromY = CellY(Math.Min(_y(b), Math.Min(_y(b + 1), _y(b + 2))))
                        Dim toY = CellY(Math.Max(_y(b), Math.Max(_y(b + 1), _y(b + 2))))
                        For gy = fromY To toY
                            For gx = fromX To toX
                                Dim cell = gy * _gridW + gx
                                If pass = 0 Then
                                    counts(cell) += 1
                                Else
                                    _list(fill(cell)) = tri
                                    fill(cell) += 1
                                End If
                            Next
                        Next
                    Next
                Next
            End Sub

            Private Function CellX(x As Double) As Integer
                Return Math.Max(0, Math.Min(_gridW - 1, CInt(Math.Floor((x - _minX) / _cellW))))
            End Function

            Private Function CellY(y As Double) As Integer
                Return Math.Max(0, Math.Min(_gridH - 1, CInt(Math.Floor((y - _minY) / _cellH))))
            End Function

            Public Function Find(px As Double, py As Double, columns As Integer, rows As Integer, ByRef source As SKPoint) As Boolean
                If px < _minX OrElse py < _minY OrElse px > _minX + _gridW * _cellW OrElse py > _minY + _gridH * _cellH Then Return False
                Dim cell = CellY(py) * _gridW + CellX(px)
                Const tolerance As Double = -0.000001
                For q = _start(cell) To _start(cell + 1) - 1
                    Dim b = _list(q) * 3
                    Dim aX = _x(b), aY = _y(b), bX = _x(b + 1), bY = _y(b + 1), cX = _x(b + 2), cY = _y(b + 2)
                    Dim area = (bX - aX) * (cY - aY) - (cX - aX) * (bY - aY)
                    If Math.Abs(area) < 0.0000001 Then Continue For
                    Dim w0 = ((bX - px) * (cY - py) - (cX - px) * (bY - py)) / area
                    Dim w1 = ((cX - px) * (aY - py) - (aX - px) * (cY - py)) / area
                    Dim w2 = 1.0 - w0 - w1
                    If w0 < tolerance OrElse w1 < tolerance OrElse w2 < tolerance Then Continue For
                    source = New SKPoint(
                        CSng((w0 * _u(b) + w1 * _u(b + 1) + w2 * _u(b + 2)) / CDbl(columns) * Width),
                        CSng((w0 * _v(b) + w1 * _v(b + 1) + w2 * _v(b + 2)) / CDbl(rows) * Height))
                    Return True
                Next
                Return False
            End Function
        End Class

    End Class

End Namespace
