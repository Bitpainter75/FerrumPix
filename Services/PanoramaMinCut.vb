Imports System
Imports System.Collections.Generic
Imports System.Threading

Namespace Services

    ''' <summary>
    ''' Kleinster Schnitt in einem Graphen, in dem jeder Knoten hoechstens vier Nachbarn hat (Zellen eines
    ''' Rasters), nach Boykov und Kolmogorov (2004): je ein Suchbaum von der Quelle und von der Senke, die nach
    ''' jedem gefundenen Weg weiterleben. Gerechnet wird auf einem Faden und in ganzen Zahlen, also immer mit
    ''' demselben Ergebnis. Eintragen duerfen mehrere Faeden zugleich, jeder die Kanten seiner eigenen Knoten.
    ''' </summary>
    Friend NotInheritable Class PanoramaMinCut
        Public Const Directions As Integer = 4

        Private Const Free As Byte = 0
        Private Const SourceTree As Byte = 1
        Private Const SinkTree As Byte = 2
        ''' <summary>Vorgaenger ist die Quelle bzw. die Senke selbst.</summary>
        Private Const Terminal As SByte = 4
        Private Const Orphan As SByte = 5
        Private Const NoParent As SByte = -1

        ''' <summary>Je Knoten und Richtung der Nachbar, -1 ohne. Richtung d und d Xor 1 sind entgegengesetzt.</summary>
        Public ReadOnly Neighbors As Integer()
        ''' <summary>Je Knoten und Richtung, was noch hinfliessen darf.</summary>
        Private ReadOnly _capacity As Integer()
        ''' <summary>Ueber 0: Rest von der Quelle, unter 0: Rest zur Senke.</summary>
        Private ReadOnly _terminal As Integer()
        Private ReadOnly _tree As Byte()
        Private ReadOnly _parent As SByte()
        ''' <summary>Abstand zum Ende des Baums und wann er zuletzt stimmte.</summary>
        Private ReadOnly _distance As Integer()
        Private ReadOnly _stamp As Integer()
        Private _time As Integer
        Private ReadOnly _active As New Queue(Of Integer)()
        Private ReadOnly _isActive As Boolean()
        Private ReadOnly _orphans As New Queue(Of Integer)()

        Public Sub New(nodes As Integer)
            Neighbors = New Integer(nodes * Directions - 1) {}
            Array.Fill(Neighbors, -1)
            _capacity = New Integer(nodes * Directions - 1) {}
            _terminal = New Integer(nodes - 1) {}
            _tree = New Byte(nodes - 1) {}
            _parent = New SByte(nodes - 1) {}
            _distance = New Integer(nodes - 1) {}
            _stamp = New Integer(nodes - 1) {}
            _isActive = New Boolean(nodes - 1) {}
        End Sub

        ''' <summary>Kosten eines Knotens: <paramref name="whenSource"/>, wenn er auf der Seite der Quelle bleibt,
        ''' <paramref name="whenSink"/> auf der anderen. Auch aus mehreren Faeden fuer denselben Knoten; die Summe
        ''' haengt nicht von der Reihenfolge ab.</summary>
        Public Sub AddCost(node As Integer, whenSource As Integer, whenSink As Integer)
            Interlocked.Add(_terminal(node), whenSink - whenSource)
        End Sub

        ''' <summary>Kosten, wenn der Knoten bei der Quelle und sein Nachbar bei der Senke liegt.</summary>
        Public Sub AddEdge(node As Integer, direction As Integer, cost As Integer)
            _capacity(node * Directions + direction) += cost
        End Sub

        ''' <summary>Liegt der Knoten nach <see cref="Solve"/> bei der Senke?</summary>
        Public Function IsSink(node As Integer) As Boolean
            Return _tree(node) = SinkTree
        End Function

        Public Sub Solve()
            For node = 0 To _terminal.Length - 1
                _parent(node) = NoParent
                If _terminal(node) = 0 Then Continue For
                _tree(node) = If(_terminal(node) > 0, SourceTree, SinkTree)
                _parent(node) = Terminal
                _distance(node) = 1
                Activate(node)
            Next
            While _active.Count > 0
                Dim node = _active.Peek()
                If _tree(node) <> Free Then
                    Dim direction = Grow(node)
                    If direction >= 0 Then
                        _time += 1
                        Dim other = Neighbors(node * Directions + direction)
                        If _tree(node) = SourceTree Then
                            Augment(node, direction)
                        Else
                            Augment(other, direction Xor 1)
                        End If
                        While _orphans.Count > 0
                            Adopt(_orphans.Dequeue())
                        End While
                        ' Derselbe Knoten bleibt vorn: an ihm haengen meist weitere Wege.
                        Continue While
                    End If
                End If
                _active.Dequeue()
                _isActive(node) = False
            End While
        End Sub

        Private Sub Activate(node As Integer)
            If _isActive(node) Then Return
            _isActive(node) = True
            _active.Enqueue(node)
        End Sub

        ''' <summary>Was entlang des Baums von <paramref name="node"/> zum Nachbarn fliessen kann: im Baum der
        ''' Quelle hin, im Baum der Senke her.</summary>
        Private Function CanGrow(node As Integer, direction As Integer, other As Integer) As Boolean
            If _tree(node) = SourceTree Then Return _capacity(node * Directions + direction) > 0
            Return _capacity(other * Directions + (direction Xor 1)) > 0
        End Function

        ''' <summary>Laesst den Baum am Knoten wachsen. Die Richtung, in der er auf den anderen Baum trifft, sonst -1.</summary>
        Private Function Grow(node As Integer) As Integer
            For direction = 0 To Directions - 1
                Dim other = Neighbors(node * Directions + direction)
                If other < 0 OrElse Not CanGrow(node, direction, other) Then Continue For
                If _tree(other) = Free Then
                    _tree(other) = _tree(node)
                    _parent(other) = CSByte(direction Xor 1)
                    _distance(other) = _distance(node) + 1
                    _stamp(other) = _stamp(node)
                    Activate(other)
                ElseIf _tree(other) <> _tree(node) Then
                    Return direction
                ElseIf _stamp(other) <= _stamp(node) AndAlso _distance(other) > _distance(node) AndAlso _parent(other) <> Terminal Then
                    ' Kuerzerer Weg zum Ende des Baums.
                    _parent(other) = CSByte(direction Xor 1)
                    _distance(other) = _distance(node) + 1
                    _stamp(other) = _stamp(node)
                End If
            Next
            Return -1
        End Function

        ''' <summary>Schickt so viel wie moeglich von der Quelle ueber <paramref name="node"/> und seinen Nachbarn zur
        ''' Senke.</summary>
        Private Sub Augment(node As Integer, direction As Integer)
            Dim other = Neighbors(node * Directions + direction)
            Dim flow = _capacity(node * Directions + direction)
            Dim current = node
            While _parent(current) <> Terminal
                Dim up = _parent(current)
                Dim above = Neighbors(current * Directions + up)
                flow = Math.Min(flow, _capacity(above * Directions + (up Xor 1)))
                current = above
            End While
            flow = Math.Min(flow, _terminal(current))
            current = other
            While _parent(current) <> Terminal
                Dim up = _parent(current)
                flow = Math.Min(flow, _capacity(current * Directions + up))
                current = Neighbors(current * Directions + up)
            End While
            flow = Math.Min(flow, -_terminal(current))

            _capacity(node * Directions + direction) -= flow
            _capacity(other * Directions + (direction Xor 1)) += flow
            current = node
            While _parent(current) <> Terminal
                Dim up = _parent(current)
                Dim above = Neighbors(current * Directions + up)
                _capacity(current * Directions + up) += flow
                _capacity(above * Directions + (up Xor 1)) -= flow
                If _capacity(above * Directions + (up Xor 1)) = 0 Then MakeOrphan(current)
                current = above
            End While
            _terminal(current) -= flow
            If _terminal(current) = 0 Then MakeOrphan(current)
            current = other
            While _parent(current) <> Terminal
                Dim up = _parent(current)
                Dim above = Neighbors(current * Directions + up)
                _capacity(current * Directions + up) -= flow
                _capacity(above * Directions + (up Xor 1)) += flow
                If _capacity(current * Directions + up) = 0 Then MakeOrphan(current)
                current = above
            End While
            _terminal(current) += flow
            If _terminal(current) = 0 Then MakeOrphan(current)
        End Sub

        Private Sub MakeOrphan(node As Integer)
            _parent(node) = Orphan
            _orphans.Enqueue(node)
        End Sub

        ''' <summary>Sucht einem abgeschnittenen Knoten einen neuen Vorgaenger im selben Baum, sonst wird er frei und
        ''' schneidet seine Kinder ab.</summary>
        Private Sub Adopt(node As Integer)
            Dim best = NoParent
            Dim bestDistance = Integer.MaxValue
            For direction = 0 To Directions - 1
                Dim other = Neighbors(node * Directions + direction)
                If other < 0 OrElse _tree(other) <> _tree(node) OrElse Not CanGrow(other, direction Xor 1, node) Then Continue For
                Dim distance = DistanceToEnd(other)
                If distance < bestDistance Then
                    bestDistance = distance
                    best = CSByte(direction)
                End If
            Next
            If best <> NoParent Then
                _parent(node) = best
                _stamp(node) = _time
                _distance(node) = bestDistance + 1
                Return
            End If
            For direction = 0 To Directions - 1
                Dim other = Neighbors(node * Directions + direction)
                If other < 0 OrElse _tree(other) <> _tree(node) Then Continue For
                If CanGrow(other, direction Xor 1, node) Then Activate(other)
                Dim up = _parent(other)
                If up >= 0 AndAlso up < Directions AndAlso up = (direction Xor 1) Then MakeOrphan(other)
            Next
            _tree(node) = Free
            _parent(node) = NoParent
        End Sub

        ''' <summary>Schritte bis zum Ende des Baums, Integer.MaxValue, wenn der Weg an einem abgeschnittenen Knoten
        ''' endet. Merkt sich die Abstaende des ganzen Wegs.</summary>
        Private Function DistanceToEnd(start As Integer) As Integer
            Dim steps = 0
            Dim current = start
            Do
                If _stamp(current) = _time Then
                    steps += _distance(current)
                    Exit Do
                End If
                Dim up = _parent(current)
                If up = Terminal Then
                    steps += 1
                    _stamp(current) = _time
                    _distance(current) = 1
                    Exit Do
                End If
                If up = Orphan OrElse up = NoParent Then Return Integer.MaxValue
                steps += 1
                current = Neighbors(current * Directions + up)
            Loop
            Dim remaining = steps
            current = start
            While _stamp(current) <> _time
                _stamp(current) = _time
                _distance(current) = remaining
                remaining -= 1
                current = Neighbors(current * Directions + _parent(current))
            End While
            Return steps
        End Function
    End Class

End Namespace
