Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Teilt die kleine Leinwand unter den Aufnahmen auf, so dass die Naehte dort laufen, wo sie gleich
    ''' aussehen, also um verschobene nahe Gegenstaende herum.
    '''
    ''' VERFAHREN: Graphschnitt mit einer Aufnahme nach der anderen (Kwatra u. a. 2003, als "alpha expansion"
    ''' nach Boykov, Veksler und Zabih 2001): jede Zelle behaelt ihre Aufnahme oder wechselt zu der, die gerade
    ''' dran ist, das Ganze so guenstig wie moeglich. Ein guenstigster Weg durch die Ueberlappung (dynamische
    ''' Programmierung) reicht nicht: er braucht einen Streifen mit Anfang und Ende, den es bei zwei Zeilen
    ''' und an der letzten Aufnahme eines Kreises nicht gibt.
    '''
    ''' KOSTEN einer Naht zwischen zwei Nachbarzellen: der Unterschied beider Aufnahmen an beiden Zellen, als
    ''' Laenge des Unterschieds aus Farbe (Gamma 2,2, abgeglichen) und Gradient, dazu ein kleiner fester
    ''' Betrag je Schritt. Als Laenge eines Vektors erfuellt er die Dreiecksungleichung, die das Verfahren
    ''' braucht.
    ''' </summary>
    Friend NotInheritable Class PanoramaSeamFinder

        Private Const MaxSweeps As Integer = 3
        Private Const Precision As Double = 10000.0
        ''' <summary>Fester Betrag je Schritt der Naht: ohne ihn irrt sie durch gleichmaessige Flaechen.</summary>
        Private Const StepCost As Double = 0.004
        ''' <summary>Der Unterschied, wo sich zwei Aufnahmen nicht vergleichen lassen.</summary>
        Private Const UnknownDifference As Double = 0.5
        Private Const GradientWeight As Single = 1.0F
        ''' <summary>Eine Zelle am Anschlag kostet: eine andere Aufnahme zeigt dort vielleicht Zeichnung.</summary>
        Private Const ClippedCost As Double = 0.003
        ''' <summary>Leichter Vorzug der Bildmitte; entscheidet nur zwischen sonst gleichen Aufteilungen.</summary>
        Private Const ReachCost As Double = 0.0005
        ''' <summary>Farbe (3) und Gradient der Helligkeit (2).</summary>
        Private Const Features As Integer = 5

        ''' <summary>So viele Zellen in jeder Richtung fasst die grobe Stufe zusammen.</summary>
        Private Const CoarseFactor As Integer = 4
        ''' <summary>So viele Zellen neben der groben Naht darf die feine wandern.</summary>
        Private Const Band As Integer = 6
        ''' <summary>So viele Knoten des Graphen traegt ein Faden am Stueck ein.</summary>
        Private Const NodesPerBlock As Integer = 2048

        Private ReadOnly _cells As PanoramaCells
        Private ReadOnly _features As Single()()
        Private ReadOnly _labels As Byte()
        ''' <summary>Die feine Stufe und wie viele ihrer Zellen eine dieser Stufe breit ist; Nothing und 1 auf der
        ''' feinen selbst.</summary>
        Private ReadOnly _fine As PanoramaSeamFinder
        Private ReadOnly _factor As Integer = 1
        ''' <summary>Je Paar der Unterschied an den Zellen der ersten Aufnahme, nur auf der groben Stufe. Waehrend
        ''' mehrere Faeden den Graphen aufbauen, wird nur gelesen (<see cref="PrepareDifferences"/>).</summary>
        Private ReadOnly _differences As New Dictionary(Of (First As Byte, Second As Byte), Single())()
        ''' <summary>Zellen, die noch wechseln duerfen; Nothing: alle.</summary>
        Private _open As Boolean()
        Private ReadOnly _parallel As ParallelOptions

        Private Sub New(cells As PanoramaCells, gains As Double()(), balance As IReadOnlyList(Of Double()), shading As (Quadratic As Double, Quartic As Double),
                        parallel As ParallelOptions)
            _cells = cells
            _parallel = parallel
            _features = New Single(cells.Layers.Length - 1)() {}
            System.Threading.Tasks.Parallel.For(0, cells.Layers.Length, parallel,
                Sub(index)
                    _features(index) = FeaturesOf(cells.Layers(index), gains(index), balance(index), shading)
                End Sub)
            _labels = Nearest(cells, parallel)
        End Sub

        ''' <summary>Die grobe Stufe ueber einer feinen.</summary>
        Private Sub New(fine As PanoramaSeamFinder, factor As Integer)
            _fine = fine
            _factor = factor
            _parallel = fine._parallel
            _cells = fine._cells.Coarser(factor, _parallel)
            _labels = Nearest(_cells, _parallel)
        End Sub

        ''' <summary>Je Zelle die Stelle der Aufnahme oder <see cref="PanoramaSeamMap.None"/>. Die Naht entsteht grob
        ''' und wandert dann fein in einem Band darum: auf der feinen Stufe allein dauert der Schnitt durch grosse
        ''' gleichmaessige Flaechen Minuten.</summary>
        ''' <param name="gains">Logarithmus der Faktoren je Aufnahme und Kanal.</param>
        Public Shared Function Find(cells As PanoramaCells, gains As Double()(), balance As IReadOnlyList(Of Double()),
                                    shading As (Quadratic As Double, Quartic As Double), parallel As ParallelOptions) As PanoramaSeamFinder
            Dim finder As New PanoramaSeamFinder(cells, gains, balance, shading, parallel)
            Dim factor = CoarseFactor
            While cells.Periodic AndAlso cells.Width Mod factor <> 0
                factor \= 2
            End While
            If factor > 1 Then
                Dim coarse As New PanoramaSeamFinder(finder, factor)
                coarse.Sweep()
                finder.TakeOver(coarse)
            End If
            finder.Sweep()
            Return finder
        End Function

        Private Sub Sweep()
            For round = 1 To MaxSweeps
                Dim changed = 0
                For index = 0 To _cells.Layers.Length - 1
                    _parallel.CancellationToken.ThrowIfCancellationRequested()
                    changed += Expand(CByte(index))
                Next
                If changed = 0 Then Exit For
            Next
        End Sub

        ''' <summary>Uebernimmt die grobe Aufteilung und oeffnet das Band um ihre Naehte. Wo die grobe Stufe nichts
        ''' weiss, am Rand der Aufnahmen, bleibt die naechste Aufnahme und die Zelle offen.</summary>
        Private Sub TakeOver(coarse As PanoramaSeamFinder)
            Dim seam(_labels.Length - 1) As Boolean
            For cell = 0 To _labels.Length - 1
                Dim x = cell Mod _cells.Width, y = cell \ _cells.Width
                Dim label = coarse._labels((y \ coarse._factor) * coarse._cells.Width + x \ coarse._factor)
                If label = PanoramaSeamMap.None Then
                    seam(cell) = True
                Else
                    _labels(cell) = label
                End If
            Next
            For cell = 0 To _labels.Length - 1
                For Each direction In {0, 2}
                    Dim other = Neighbor(cell Mod _cells.Width, cell \ _cells.Width, direction)
                    If other < 0 OrElse _labels(cell) = _labels(other) Then Continue For
                    seam(cell) = True
                    seam(other) = True
                Next
            Next
            _open = Widened(Widened(seam, True), False)
        End Sub

        ''' <summary>Verbreitert die gesetzten Zellen um <see cref="Band"/>, waagerecht oder senkrecht.</summary>
        Private Function Widened(marks As Boolean(), horizontal As Boolean) As Boolean()
            Dim result(marks.Length - 1) As Boolean
            For cell = 0 To marks.Length - 1
                If Not marks(cell) Then Continue For
                Dim x = cell Mod _cells.Width, y = cell \ _cells.Width
                For offset = -Band To Band
                    Dim column = x + If(horizontal, offset, 0), row = y + If(horizontal, 0, offset)
                    If _cells.Periodic Then column = (column + _cells.Width) Mod _cells.Width
                    If column >= 0 AndAlso column < _cells.Width AndAlso row >= 0 AndAlso row < _cells.Height Then result(row * _cells.Width + column) = True
                Next
            Next
            Return result
        End Function

        Public ReadOnly Property Labels As Byte()
            Get
                Return _labels
            End Get
        End Property

        Private Shared Function FeaturesOf(layer As PanoramaCells.Layer, gain As Double(), balance As Double(), shading As (Quadratic As Double, Quartic As Double)) As Single()
            Dim result(layer.State.Length * Features - 1) As Single
            Dim luminance(layer.State.Length - 1) As Single
            For i = 0 To layer.State.Length - 1
                If layer.State(i) = 0 Then Continue For
                Dim s = CDbl(layer.RadiusSquared(i))
                Dim light = layer.Brightening(i) * Math.Exp(s * (shading.Quadratic + s * shading.Quartic))
                For c = 0 To 2
                    ' Ueber dem Anschlag sieht alles weiss aus.
                    Dim value = CSng(Math.Pow(Math.Max(0.0, Math.Min(1.0, layer.Values(i * 3 + c) * light * Math.Exp(gain(c)) * balance(c))), 1.0 / FocusStackImageInput.EncodingGamma))
                    result(i * Features + c) = value
                    luminance(i) += value
                Next
            Next
            For y = 0 To layer.Height - 1
                For x = 0 To layer.Width - 1
                    Dim i = y * layer.Width + x
                    If layer.State(i) = 0 Then Continue For
                    If x > 0 AndAlso x < layer.Width - 1 AndAlso layer.State(i - 1) <> 0 AndAlso layer.State(i + 1) <> 0 Then
                        result(i * Features + 3) = GradientWeight * (luminance(i + 1) - luminance(i - 1)) / 2.0F
                    End If
                    If y > 0 AndAlso y < layer.Height - 1 AndAlso layer.State(i - layer.Width) <> 0 AndAlso layer.State(i + layer.Width) <> 0 Then
                        result(i * Features + 4) = GradientWeight * (luminance(i + layer.Width) - luminance(i - layer.Width)) / 2.0F
                    End If
                Next
            Next
            Return result
        End Function

        ''' <summary>Der Anfang: je Zelle die Aufnahme, deren Mitte am naechsten liegt.</summary>
        Private Shared Function Nearest(cells As PanoramaCells, parallel As ParallelOptions) As Byte()
            Dim labels(cells.Width * cells.Height - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, cells.Height, parallel,
                Sub(y)
                    For x = 0 To cells.Width - 1
                        Dim best = Single.PositiveInfinity
                        Dim label = PanoramaSeamMap.None
                        For index = 0 To cells.Layers.Length - 1
                            Dim i = cells.IndexIn(cells.Layers(index), x, y)
                            If i < 0 OrElse Not (cells.Layers(index).Reach(i) < best) Then Continue For
                            best = cells.Layers(index).Reach(i)
                            label = CByte(index)
                        Next
                        labels(y * cells.Width + x) = label
                    Next
                End Sub)
            Return labels
        End Function

        ''' <summary>Die Zelle nebenan, -1 ausserhalb. Richtungen: 0 rechts, 1 links, 2 unten, 3 oben.</summary>
        Private Function Neighbor(x As Integer, y As Integer, direction As Integer) As Integer
            Select Case direction
                Case 0
                    If x + 1 < _cells.Width Then Return y * _cells.Width + x + 1
                    Return If(_cells.Periodic, y * _cells.Width, -1)
                Case 1
                    If x > 0 Then Return y * _cells.Width + x - 1
                    Return If(_cells.Periodic, y * _cells.Width + _cells.Width - 1, -1)
                Case 2
                    Return If(y + 1 < _cells.Height, (y + 1) * _cells.Width + x, -1)
                Case Else
                    Return If(y > 0, (y - 1) * _cells.Width + x, -1)
            End Select
        End Function

        ''' <summary>Unterschied zweier Aufnahmen an einer Zelle, NaN, wenn eine sie nicht zeigt.</summary>
        Friend Function DifferenceAt(first As Byte, second As Byte, cell As Integer) As Double
            Dim x = cell Mod _cells.Width, y = cell \ _cells.Width
            Dim i = _cells.IndexIn(_cells.Layers(first), x, y), j = _cells.IndexIn(_cells.Layers(second), x, y)
            If i < 0 OrElse j < 0 Then Return Double.NaN
            If _fine IsNot Nothing Then Return If(first < second, DifferencesOf(first, second)(i), DifferencesOf(second, first)(j))
            Dim a = _features(first), b = _features(second)
            Dim sum = 0.0
            For k = 0 To Features - 1
                Dim d = CDbl(a(i * Features + k)) - b(j * Features + k)
                sum += d * d
            Next
            Return Math.Sqrt(sum)
        End Function

        ''' <summary>Der mittlere Unterschied der feinen Zellen an jeder Zelle der ersten Aufnahme.</summary>
        Private Function DifferencesOf(first As Byte, second As Byte) As Single()
            Dim result As Single() = Nothing
            If _differences.TryGetValue((first, second), result) Then Return result
            Dim layer = _cells.Layers(first), other = _cells.Layers(second)
            Dim values(layer.State.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, layer.Height, _parallel,
                Sub(line)
                    For i = line * layer.Width To (line + 1) * layer.Width - 1
                        Dim column = _cells.CanvasColumn(layer, i Mod layer.Width), row = layer.Top + line
                        If layer.State(i) = 0 OrElse _cells.IndexIn(other, column, row) < 0 Then Continue For
                        Dim sum = 0.0
                        Dim count = 0
                        For y = row * _factor To Math.Min(_fine._cells.Height, (row + 1) * _factor) - 1
                            For x = column * _factor To Math.Min(_fine._cells.Width, (column + 1) * _factor) - 1
                                sum += _fine.DifferenceAt(first, second, y * _fine._cells.Width + x)
                                count += 1
                            Next
                        Next
                        values(i) = CSng(sum / count)
                    Next
                End Sub)
            _differences((first, second)) = values
            Return values
        End Function

        ''' <summary>Was eine Naht zwischen zwei Nachbarzellen kostet, von denen die erste
        ''' <paramref name="first"/> und die zweite <paramref name="second"/> zeigt.</summary>
        Private Function SeamCost(first As Byte, second As Byte, cell As Integer, other As Integer) As Integer
            If first = second Then Return 0
            Dim a = DifferenceAt(first, second, cell), b = DifferenceAt(first, second, other)
            If Double.IsNaN(a) Then a = If(Double.IsNaN(b), UnknownDifference, b)
            If Double.IsNaN(b) Then b = a
            ' Ein Schritt der groben Stufe ist mehrere feine lang.
            Return CInt((a + b + StepCost) * _factor * Precision)
        End Function

        Private Function CellCost(label As Byte, cell As Integer) As Integer
            Dim layer = _cells.Layers(label)
            Dim i = _cells.IndexIn(layer, cell Mod _cells.Width, cell \ _cells.Width)
            Return CInt((If(layer.State(i) = 2, ClippedCost, 0.0) + ReachCost * layer.Reach(i)) * _factor * _factor * Precision)
        End Function

        ''' <summary>Beschreibt die Naht jedes Paares benachbarter Aufnahmen, nach (First, Second) geordnet.</summary>
        Public Function Describe(group As IReadOnlyList(Of Integer), gains As Double()(), balance As IReadOnlyList(Of Double()),
                                 shading As (Quadratic As Double, Quartic As Double)) As List(Of PanoramaSeam)
            Dim found As New SortedDictionary(Of (First As Byte, Second As Byte), (Before As List(Of Double), After As List(Of Double), Differences As List(Of Double), Length As Integer()))()
            For cell = 0 To _labels.Length - 1
                For Each direction In {0, 2}
                    Dim other = Neighbor(cell Mod _cells.Width, cell \ _cells.Width, direction)
                    If other < 0 OrElse _labels(cell) = _labels(other) OrElse _labels(cell) = PanoramaSeamMap.None OrElse _labels(other) = PanoramaSeamMap.None Then Continue For
                    Dim first = Math.Min(_labels(cell), _labels(other)), second = Math.Max(_labels(cell), _labels(other))
                    If Not found.ContainsKey((first, second)) Then found((first, second)) = (New List(Of Double)(), New List(Of Double)(), New List(Of Double)(), {0})
                    Dim seam = found((first, second))
                    seam.Length(0) += _cells.Cell
                    Dim difference = DifferenceAt(first, second, cell)
                    If Not Double.IsNaN(difference) Then seam.Differences.Add(difference)
                    Dim i = _cells.IndexIn(_cells.Layers(first), cell Mod _cells.Width, cell \ _cells.Width)
                    Dim j = _cells.IndexIn(_cells.Layers(second), cell Mod _cells.Width, cell \ _cells.Width)
                    If i < 0 OrElse j < 0 OrElse _cells.Layers(first).State(i) <> 1 OrElse _cells.Layers(second).State(j) <> 1 Then Continue For
                    Dim a = LightOf(first, i, gains, balance, shading), b = LightOf(second, j, gains, balance, shading)
                    If Not (a.Before > 0 AndAlso b.Before > 0) Then Continue For
                    seam.Before.Add(Math.Log2(a.Before / b.Before))
                    seam.After.Add(Math.Log2(a.After / b.After))
                Next
            Next
            Return found.Select(Function(entry) New PanoramaSeam With {
                .First = group(entry.Key.First), .Second = group(entry.Key.Second), .Length = entry.Value.Length(0),
                .StepBefore = PanoramaMath.Median(entry.Value.Before), .StepAfter = PanoramaMath.Median(entry.Value.After),
                .Difference = If(entry.Value.Differences.Count = 0, Double.NaN, entry.Value.Differences.Average())}).ToList()
        End Function

        ''' <summary>Die Helligkeit einer Zelle, wie die Datei sie liefert und nach Vignette und Angleich.</summary>
        Private Function LightOf(label As Byte, index As Integer, gains As Double()(), balance As IReadOnlyList(Of Double()),
                                 shading As (Quadratic As Double, Quartic As Double)) As (Before As Double, After As Double)
            Dim layer = _cells.Layers(label)
            Dim s = CDbl(layer.RadiusSquared(index))
            Dim light = layer.Brightening(index) * Math.Exp(s * (shading.Quadratic + s * shading.Quartic))
            Dim before = 0.0, after = 0.0
            For c = 0 To 2
                Dim value = layer.Values(index * 3 + c) * balance(label)(c)
                before += value
                after += value * light * Math.Exp(gains(label)(c))
            Next
            Return (before, after)
        End Function

        ''' <summary>Ruft <paramref name="body"/> fuer alle Knoten, blockweise auf mehreren Faeden.</summary>
        Private Sub ForNodes(count As Integer, body As Action(Of Integer))
            System.Threading.Tasks.Parallel.For(0, (count + NodesPerBlock - 1) \ NodesPerBlock, _parallel,
                Sub(block)
                    For node = block * NodesPerBlock To Math.Min(count, (block + 1) * NodesPerBlock) - 1
                        body(node)
                    Next
                End Sub)
        End Sub

        ''' <summary>Rechnet auf der groben Stufe die Unterschiede aller Paare, nach denen <see cref="AddNode"/> fragen
        ''' wird, bevor es auf mehreren Faeden laeuft.</summary>
        Private Sub PrepareDifferences(alpha As Byte, nodes As Integer())
            If _fine Is Nothing Then Return
            Dim count = _cells.Layers.Length
            Dim wanted(count * count - 1) As Boolean
            Dim want = Sub(first As Byte, second As Byte, cell As Integer)
                           If first = second Then Return
                           Dim x = cell Mod _cells.Width, y = cell \ _cells.Width
                           If _cells.IndexIn(_cells.Layers(first), x, y) < 0 OrElse _cells.IndexIn(_cells.Layers(second), x, y) < 0 Then Return
                           wanted(Math.Min(first, second) * count + Math.Max(first, second)) = True
                       End Sub
            ForNodes(nodes.Length,
                Sub(node)
                    Dim cell = nodes(node)
                    Dim own = _labels(cell)
                    For direction = 0 To PanoramaMinCut.Directions - 1
                        Dim other = Neighbor(cell Mod _cells.Width, cell \ _cells.Width, direction)
                        If other < 0 OrElse _labels(other) = PanoramaSeamMap.None Then Continue For
                        For Each place In {cell, other}
                            want(own, _labels(other), place)
                            want(alpha, _labels(other), place)
                            want(own, alpha, place)
                        Next
                    Next
                End Sub)
            For pair = 0 To wanted.Length - 1
                If wanted(pair) Then DifferencesOf(CByte(pair \ count), CByte(pair Mod count))
            Next
        End Sub

        ''' <summary>Laesst eine Aufnahme sich ausbreiten. Die Zahl der Zellen, die gewechselt haben.</summary>
        Private Function Expand(alpha As Byte) As Integer
            Dim layer = _cells.Layers(alpha)
            Dim nodeList As New List(Of Integer)()
            Dim places(_labels.Length - 1) As Integer
            Array.Fill(places, -1)
            For y = 0 To layer.Height - 1
                For x = 0 To layer.Width - 1
                    If layer.State(y * layer.Width + x) = 0 Then Continue For
                    Dim cell = (layer.Top + y) * _cells.Width + _cells.CanvasColumn(layer, x)
                    If _labels(cell) = alpha OrElse (_open IsNot Nothing AndAlso Not _open(cell)) Then Continue For
                    places(cell) = nodeList.Count
                    nodeList.Add(cell)
                Next
            Next
            If nodeList.Count = 0 Then Return 0
            Dim nodes = nodeList.ToArray()
            PrepareDifferences(alpha, nodes)
            ' Quelle: die Zelle behaelt ihre Aufnahme; Senke: sie wechselt zu alpha. Die Knoten zaehlen in der
            ' Reihenfolge der Zellen, davon haengt ab, welcher von zwei gleich guten Schnitten herauskommt.
            Dim cut As New PanoramaMinCut(nodes.Length)
            ForNodes(nodes.Length, Sub(node) AddNode(cut, alpha, node, nodes(node), places))
            cut.Solve()
            Dim changed = 0
            For node = 0 To nodes.Length - 1
                If Not cut.IsSink(node) Then Continue For
                _labels(nodes(node)) = alpha
                changed += 1
            Next
            Return changed
        End Function

        ''' <summary>Traegt die Kosten eines Knotens und seiner Kanten ein. Laeuft fuer viele Knoten zugleich und liest
        ''' sonst nur.</summary>
        ''' <param name="places">Je Zelle ihr Knoten, -1 ohne.</param>
        Private Sub AddNode(cut As PanoramaMinCut, alpha As Byte, node As Integer, cell As Integer, places As Integer())
            Dim own = _labels(cell)
            cut.AddCost(node, CellCost(own, cell), CellCost(alpha, cell))
            For direction = 0 To PanoramaMinCut.Directions - 1
                Dim other = Neighbor(cell Mod _cells.Width, cell \ _cells.Width, direction)
                If other < 0 OrElse _labels(other) = PanoramaSeamMap.None Then Continue For
                Dim theirs = _labels(other)
                Dim target = places(other)
                If target < 0 Then
                    cut.AddCost(node, SeamCost(own, theirs, cell, other), SeamCost(alpha, theirs, cell, other))
                    Continue For
                End If
                cut.Neighbors(node * PanoramaMinCut.Directions + direction) = target
                ' Jedes Paar einmal, nach rechts und nach unten.
                If (direction And 1) = 1 Then Continue For
                ' Zerlegung nach Kolmogorov und Zabih (2004): A beide bleiben, B nur der Nachbar wechselt,
                ' C nur diese wechselt, beide wechseln kostet nichts.
                Dim a = SeamCost(own, theirs, cell, other), b = SeamCost(own, alpha, cell, other), c = SeamCost(alpha, theirs, cell, other)
                cut.AddCost(node, a, c)
                cut.AddCost(target, c, 0)
                ' Unter 0 nur durch Rundung und an Raendern ohne Vergleich.
                cut.AddEdge(node, direction, Math.Max(0, b + c - a))
            Next
        End Sub
    End Class

End Namespace
