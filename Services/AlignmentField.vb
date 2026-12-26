Imports System
Imports System.Collections.Generic
Imports System.Numerics
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Ein grobes, glattes Feld von Verschiebungen, das NACH der globalen Abbildung einer Aufnahme wirkt
    ''' (Plan ZUSAMMENFUEGEN.md, "Freihand im Fokusstapel"): eine Stelle q des Ergebnisses zeigt die
    ''' Aufnahme an T(q + d(q)). Gebraucht wird es, wo die Kamera zwischen den Aufnahmen wandert: Nahes
    ''' verschiebt sich dann gegen Fernes (Parallaxe), und keine Abbildung der ganzen Flaeche passt.
    '''
    ''' Die Werte liegen auf einem Raster von Knoten (<see cref="StepSize"/> Punkte Abstand, erster Knoten
    ''' bei <see cref="OriginX"/>, <see cref="OriginY"/>), dazwischen bilinear, ausserhalb gilt der Rand.
    ''' Gehalten werden sie in Schritten von <see cref="Quantum"/> Punkten: so passt ein Feld klein in den
    ''' Arbeitsstand, und eine Wiederaufnahme rechnet bitgleich.
    ''' </summary>
    Public NotInheritable Class AlignmentField
        ''' <summary>Kleinster Schritt der gehaltenen Verschiebungen, in Punkten des vollen Bildes.</summary>
        Public Const Quantum As Double = 1.0 / 32.0

        Public ReadOnly Columns As Integer
        Public ReadOnly Rows As Integer
        Public ReadOnly OriginX As Double
        Public ReadOnly OriginY As Double
        Public ReadOnly StepSize As Double
        ''' <summary>Ein Wert im Raster mal diesem Faktor ist eine Verschiebung in Punkten.</summary>
        Public ReadOnly Unit As Double
        ''' <summary>Je Knoten zwei Werte (nach rechts, nach unten), Knoten zeilenweise.</summary>
        Public ReadOnly Values As Short()

        Public Sub New(columns As Integer, rows As Integer, originX As Double, originY As Double, stepSize As Double, unit As Double, values As Short())
            Me.Columns = columns
            Me.Rows = rows
            Me.OriginX = originX
            Me.OriginY = originY
            Me.StepSize = stepSize
            Me.Unit = unit
            Me.Values = values
        End Sub

        ''' <summary>Dasselbe Feld fuer eine Aufnahme, die von Hand um (x, y) verschoben wurde: es
        ''' wandert mit ihr.</summary>
        Public Function Shifted(offset As MergeAlignmentOffset) As AlignmentField
            If offset.IsZero Then Return Me
            Return New AlignmentField(Columns, Rows, OriginX + offset.X, OriginY + offset.Y, StepSize, Unit, Values)
        End Function

        ''' <summary>Dasselbe Feld in einem um <paramref name="factor"/> verkleinerten Raster
        ''' (MergePreviewFrames, A(x) = f*x + (f-1)/2).</summary>
        Public Function Scaled(factor As Integer) As AlignmentField
            Dim f = CDbl(Math.Max(1, factor))
            If f = 1.0 Then Return Me
            Dim c = (f - 1.0) / 2.0
            Return New AlignmentField(Columns, Rows, (OriginX - c) / f, (OriginY - c) / f, StepSize / f, Unit / f, Values)
        End Function

        ''' <summary>Die Verschiebung an einer Stelle des Ergebnisses.</summary>
        Public Sub Offset(x As Double, y As Double, ByRef dx As Double, ByRef dy As Double)
            Dim gx = Math.Min(Columns - 1.0, Math.Max(0.0, (x - OriginX) / StepSize))
            Dim gy = Math.Min(Rows - 1.0, Math.Max(0.0, (y - OriginY) / StepSize))
            Dim x0 = Math.Min(Columns - 2, CInt(Math.Floor(gx))), y0 = Math.Min(Rows - 2, CInt(Math.Floor(gy)))
            Dim fx = gx - x0, fy = gy - y0
            Dim a = (y0 * Columns + x0) * 2, b = a + Columns * 2
            Dim w00 = (1.0 - fx) * (1.0 - fy) * Unit, w10 = fx * (1.0 - fy) * Unit
            Dim w01 = (1.0 - fx) * fy * Unit, w11 = fx * fy * Unit
            dx = Values(a) * w00 + Values(a + 2) * w10 + Values(b) * w01 + Values(b + 2) * w11
            dy = Values(a + 1) * w00 + Values(a + 3) * w10 + Values(b + 1) * w01 + Values(b + 3) * w11
        End Sub

        ''' <summary>Kennung des Inhalts fuer Schluessel von Zwischenspeichern.</summary>
        Public Function Signature() As String
            Dim hash As New HashCode()
            hash.Add(OriginX)
            hash.Add(OriginY)
            hash.Add(StepSize)
            hash.Add(Unit)
            hash.AddBytes(Runtime.InteropServices.MemoryMarshal.AsBytes(Values.AsSpan()))
            Return hash.ToHashCode().ToString("x8", Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Groesste Verschiebung eines Knotens in Punkten.</summary>
        Public Function LargestOffset() As Double
            Dim largest = 0.0
            For i = 0 To Values.Length - 2 Step 2
                largest = Math.Max(largest, Math.Sqrt(CDbl(Values(i)) * Values(i) + CDbl(Values(i + 1)) * Values(i + 1)))
            Next
            Return largest * Unit
        End Function
    End Class

    ''' <summary>
    ''' Misst das Verschiebungsfeld einer Aufnahme gegen die Bezugsaufnahme (<see cref="AlignmentField"/>).
    '''
    ''' Gerechnet wird auf dem Gruen im Wurzelbereich, verkleinert auf hoechstens <see cref="WorkingSide"/>
    ''' Punkte Kante und auf zwei weiteren Stufen von je der halben Groesse, jeweils ohne die groben
    ''' Anteile (die Unschaerfe und das Licht aendern sie). Je Knoten wird eine Kachel gesucht: auf der
    ''' groebsten Stufe weit, auf den feineren nur um den gefundenen Ort. Mass ist die normierte
    ''' Korrelation, sie haengt nicht an der Helligkeit.
    '''
    ''' LIEBER NICHTS ALS FALSCH: ein Knoten zaehlt nur, wenn die Kacheln deutlich uebereinstimmen, der
    ''' Gipfel der groben Suche eindeutig ist (wiederkehrende Muster) und die Nachbarknoten dasselbe
    ''' sagen. Gegen die vorige Aufnahme der Kette muss die Verschiebung ebenfalls passen: Unschaerfe
    ''' gegen Schaerfe taeuscht an Kanten eine Verschiebung vor, die es zwischen Nachbarn nicht gibt. Und
    ''' sie darf die globale Abbildung nicht gerade aufheben (Pixelfehler und Staub stehen im Sensor fest).
    ''' Wo kein Knoten zaehlt, laeuft das Feld auf null, dort gilt die globale Abbildung. Zuletzt wird das
    ''' fertige Feld geprueft: Knoten, an denen es schlechter passt als die globale Abbildung, fallen heraus.
    ''' </summary>
    Public NotInheritable Class AlignmentFieldEstimator

        Private Sub New()
        End Sub

        ''' <summary>Laengere Kante des Bildes, auf dem gemessen wird.</summary>
        Private Const WorkingSide As Integer = 3100
        ''' <summary>Abstand der Knoten in Punkten des Arbeitsbildes.</summary>
        Private Const NodeStep As Integer = 24
        ''' <summary>Halbe Kante der Kachel je Stufe (grob, mittel, fein), in Punkten der Stufe.</summary>
        Private Shared ReadOnly HalfTile As Integer() = {32, 20, CoarseHalfTile}
        Friend Const CoarseHalfTile As Integer = 14
        ''' <summary>Suchweite je Stufe um den Startort, in Punkten der Stufe.</summary>
        Private Shared ReadOnly SearchRange As Integer() = {2, 2, 7}
        ''' <summary>So deutlich muessen die Kacheln am Ende uebereinstimmen.</summary>
        Private Const MinimumMatch As Double = 0.5
        ''' <summary>So weit muss der Gipfel der groben Suche ueber jedem anderen Ort liegen.</summary>
        Private Const MinimumLead As Double = 0.08
        ''' <summary>Ist ein Wert der Grafikkarte in einer Kachel unsicherer als dies, rechnet der Prozessor sie
        ''' ganz.</summary>
        Private Const LargestSlack As Double = 0.05
        ''' <summary>Hoechste Abweichung vom Median der Nachbarknoten, in Punkten des Arbeitsbildes.</summary>
        Private Const NeighborTolerance As Double = 2.0
        ''' <summary>So viele Knoten (samt dem eigenen) braucht der Median.</summary>
        Private Const MinimumNeighbors As Integer = 4
        ''' <summary>Ab diesem geglaetteten Anteil zaehlender Knoten gilt die Verschiebung ganz, darunter laeuft
        ''' sie auf null.</summary>
        Private Const FullShare As Double = 0.3

        ''' <summary>Durchgaenge mit kleineren Kacheln ab dem geglaetteten Feld, ihre halbe Kante, ihre
        ''' Suchweite und die Uebereinstimmung, ab der ein bisher unsicherer Knoten dazukommt.</summary>
        Private Const FillPasses As Integer = 4
        Private Const FillHalfTile As Integer = 16
        Private Const FillRange As Integer = 4
        Private Const FillMatch As Double = 0.35

        ''' <summary>Verschiebungen bis zu so vielen Punkten des vollen Bildes bleiben null.</summary>
        Private Const SmallestOffset As Double = 0.5
        ''' <summary>So viele Knoten (und dieser Anteil aller) muessen um einen Punkt oder mehr verschoben sein,
        ''' sonst hat die Aufnahme kein Feld: einzelne sind eher ein Irrtum als Parallaxe.</summary>
        Private Const MinimumNodes As Integer = 9
        Private Const MinimumShare As Double = 0.01

        ''' <summary>So viel besser muss die Verschiebung auch gegen die vorige Aufnahme der Kette passen.</summary>
        Private Const PreviousLead As Double = 0.02

        ''' <summary>Das Gruen einer Aufnahme im Wurzelbereich, verkleinert.</summary>
        Public NotInheritable Class WorkingImage
            Public Width As Integer
            Public Height As Integer
            Public Factor As Integer
            Public Values As Single()
            ''' <summary>Der Bandpass der ersten und, bei der Bezugsaufnahme, der zwei groeberen Stufen, einmal
            ''' gerechnet: jede Aufnahme der Reihe vergleicht gegen dieselben.</summary>
            Friend Planes As Plane()
            ''' <summary>Diese Aufnahme, wie <see cref="Estimate"/> sie ohne Feld gelegt hat, fuer
            ''' <see cref="PlaceFrame"/>.</summary>
            Friend Placed As WorkingImage
            Friend PlacedTransform As Double()
        End Class

        ''' <summary>Verkleinert eine Aufnahme (Kamera-RGB, linear) fuer die Messung.</summary>
        Public Shared Function Prepare(pixels As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As WorkingImage
            Dim factor = Math.Max(1, CInt(Math.Ceiling(Math.Max(width, height) / CDbl(WorkingSide))))
            Dim w = width \ factor, h = height \ factor
            Dim values = GC.AllocateUninitializedArray(Of Single)(w * h)
            Dim share = CSng(1.0 / (factor * factor))
            System.Threading.Tasks.Parallel.For(0, h, parallel,
                Sub(y)
                    For x = 0 To w - 1
                        Dim sum = 0.0F
                        For j = 0 To factor - 1
                            Dim o = ((y * factor + j) * width + x * factor) * 3 + 1
                            For i = 0 To factor - 1
                                sum += pixels(o + i * 3)
                            Next
                        Next
                        values(y * w + x) = CSng(Math.Pow(Math.Max(0.0F, sum * share), 1.0 / 2.2))
                    Next
                End Sub)
            Return New WorkingImage With {.Width = w, .Height = h, .Factor = factor, .Values = values}
        End Function

        ''' <summary>Misst das Feld der Aufnahme nach ihrer globalen Abbildung. Nothing, wenn das Bild zu
        ''' klein ist oder kein Knoten eine Verschiebung belegt.</summary>
        ''' <param name="previous">Die vorige Aufnahme der Kette, gelegt (<see cref="PlaceFrame"/>); Nothing neben der
        ''' Bezugsaufnahme, dann gilt sie.</param>
        Public Shared Function Estimate(reference As WorkingImage, frame As WorkingImage, transform As Double(),
                                        previous As WorkingImage, parallel As ParallelOptions) As AlignmentField
            Return Estimate(reference, frame, transform, previous, parallel, Nothing)
        End Function

        ''' <summary>Dasselbe; mit <paramref name="card"/> rechnet die Grafikkarte die grobe Suche
        ''' (<see cref="CorrelationsOnCard"/>).</summary>
        Friend Shared Function Estimate(reference As WorkingImage, frame As WorkingImage, transform As Double(),
                                        previous As WorkingImage, parallel As ParallelOptions, card As FocusStackGpu) As AlignmentField
            If reference Is Nothing OrElse frame Is Nothing OrElse reference.Width <> frame.Width OrElse reference.Height <> frame.Height Then Return Nothing
            Dim w = reference.Width, h = reference.Height
            Dim columns = (w - 1) \ NodeStep + 1, rows = (h - 1) \ NodeStep + 1
            If columns < 8 OrElse rows < 8 Then Return Nothing
            Dim valid As Byte() = Nothing
            Dim placed = Place(frame, transform, Nothing, valid, parallel)

            If reference.Planes Is Nothing OrElse reference.Planes.Length < 3 Then reference.Planes = BandPasses(reference.Values, w, h, 3, parallel)
            Dim levelsRef = reference.Planes
            Dim levelsFrame = BandPasses(placed, w, h, 3, parallel)
            frame.PlacedTransform = CType(transform.Clone(), Double())
            frame.Placed = New WorkingImage With {.Width = w, .Height = h, .Factor = frame.Factor, .Values = placed, .Planes = {levelsFrame(0)}}

            ' Neben der Bezugsaufnahme ist sie selbst die Nachbarin.
            If previous IsNot Nothing AndAlso previous.Planes Is Nothing Then previous.Planes = BandPasses(previous.Values, w, h, 1, parallel)
            Dim previousPlane = If(previous Is Nothing, levelsRef(0), previous.Planes(0))

            Dim count = columns * rows
            Dim fx(count - 1) As Double, fy(count - 1) As Double
            Dim good(count - 1) As Boolean
            For l = 2 To 0 Step -1
                Dim level = l
                Dim refPlane = levelsRef(l), framePlane = levelsFrame(l)
                Dim startX = CType(fx.Clone(), Double()), startY = CType(fy.Clone(), Double())
                Dim scale = CDbl(1 << l)
                Dim coarse As GridScores = Nothing
                If l = 2 Then
                    coarse = If(card Is Nothing, CorrelationsOfGrid(refPlane, framePlane, columns, rows, NodeStep \ 4, HalfTile(2), SearchRange(2), parallel),
                                CorrelationsOnCard(card, refPlane, framePlane, columns, rows, NodeStep \ 4, HalfTile(2), SearchRange(2), parallel))
                End If
                ' In kleinen Stuecken verteilt, nicht je Zeile: Knoten am Rand kosten auf der groben Stufe ein
                ' Vielfaches, und ganze Zeilen davon hielten einen Faden allein auf.
                System.Threading.Tasks.Parallel.ForEach(Concurrent.Partitioner.Create(0, count, 8), parallel,
                    Sub(part)
                        For n = part.Item1 To part.Item2 - 1
                            If level < 2 AndAlso Not good(n) Then Continue For
                            Dim row = n \ columns, column = n Mod columns
                            Dim cx = CInt(Math.Floor(column * NodeStep / scale)), cy = CInt(Math.Floor(row * NodeStep / scale))
                            Dim dx = 0.0, dy = 0.0, best = 0.0, lead = 0.0
                            good(n) = Search(refPlane, framePlane, cx, cy, HalfTile(level), CInt(Math.Round(startX(n) / scale)),
                                             CInt(Math.Round(startY(n) / scale)), SearchRange(level), level = 2, dx, dy, best, lead, coarse)
                            If good(n) AndAlso level = 2 Then good(n) = lead >= MinimumLead AndAlso best >= MinimumMatch * 0.8
                            If good(n) AndAlso level = 0 Then good(n) = best >= MinimumMatch
                            fx(n) = dx * scale
                            fy(n) = dy * scale
                        Next
                    End Sub)
                KeepAgreeing(fx, fy, good, columns, rows, NeighborTolerance * Math.Max(1.0, scale / 2.0))
            Next
            For n = 0 To count - 1
                If good(n) AndAlso Not IsCovered(valid, w, h, (n Mod columns) * NodeStep, (n \ columns) * NodeStep) Then good(n) = False
            Next

            Dim smoothX As Double() = Nothing, smoothY As Double() = Nothing
            Dim small = MergePreviewFrames.ToPreview(transform, frame.Factor)
            RejectSensorFixed(small, fx, fy, good, columns, rows)
            RejectAgainstPrevious(previousPlane, levelsFrame(0), fx, fy, good, columns, rows, parallel)
            If Not Smooth(fx, fy, good, columns, rows, smoothX, smoothY) Then Return Nothing
            ' Vom geglaetteten Feld aus noch einmal mit kleineren Kacheln: so folgt es einem Gefaelle der
            ' Tiefe, und schwach gezeichnete Knoten zwischen sicheren kommen dazu, wenn sie dort besser
            ' passen als ohne Verschiebung. Zuletzt nur noch pruefen.
            ' Die Suche haengt nur vom gerundeten Startort ab, und der bleibt zwischen den Durchgaengen meist
            ' stehen: dann gilt das Ergebnis des vorigen.
            Dim known(count - 1) As KnownSearch
            For pass = 1 To FillPasses + 1
                Dim fromX = smoothX, fromY = smoothY
                Dim onlyCheck = pass > FillPasses
                System.Threading.Tasks.Parallel.For(0, rows, parallel,
                    Sub(row)
                        For column = 0 To columns - 1
                            Dim n = row * columns + column
                            Dim cx = column * NodeStep, cy = row * NodeStep
                            If onlyCheck Then
                                If Not good(n) Then Continue For
                                Dim stillWide = Correlation(levelsRef(0), levelsFrame(0), cx, cy, HalfTile(0), 0, 0)
                                Dim moved = Correlation(levelsRef(0), levelsFrame(0), cx, cy, HalfTile(0), CInt(Math.Round(fromX(n))), CInt(Math.Round(fromY(n))))
                                If moved < stillWide - 0.02 Then good(n) = False
                                Continue For
                            End If
                            If Not IsCovered(valid, w, h, cx, cy) Then Continue For
                            Dim startX = CInt(Math.Round(fromX(n))), startY = CInt(Math.Round(fromY(n)))
                            Dim state = known(n)
                            If Not state.Searched OrElse state.StartX <> startX OrElse state.StartY <> startY Then
                                Dim lead = 0.0
                                If Not state.Searched Then state.Still = Correlation(levelsRef(0), levelsFrame(0), cx, cy, FillHalfTile, 0, 0)
                                state.Searched = True
                                state.StartX = startX
                                state.StartY = startY
                                state.Found = Search(levelsRef(0), levelsFrame(0), cx, cy, FillHalfTile, startX, startY,
                                                     FillRange, False, state.Dx, state.Dy, state.Best, lead)
                                known(n) = state
                            End If
                            If Not state.Found Then Continue For
                            If Not good(n) AndAlso (state.Best < FillMatch OrElse state.Best < state.Still + 0.05) Then Continue For
                            good(n) = True
                            fx(n) = state.Dx
                            fy(n) = state.Dy
                        Next
                    End Sub)
                If onlyCheck Then
                    RejectAgainstPrevious(previousPlane, levelsFrame(0), fromX, fromY, good, columns, rows, parallel)
                Else
                    RejectSensorFixed(small, fx, fy, good, columns, rows)
                    RejectAgainstPrevious(previousPlane, levelsFrame(0), fx, fy, good, columns, rows, parallel)
                    KeepAgreeing(fx, fy, good, columns, rows, NeighborTolerance)
                End If
                If Not Smooth(fx, fy, good, columns, rows, smoothX, smoothY) Then Return Nothing
            Next

            Dim values(count * 2 - 1) As Short
            Dim proven = 0
            For n = 0 To count - 1
                ' Bruchteile eines Punkts sind Messrauschen: sie bleiben null, damit eine Reihe vom Stativ nicht
                ' umgerechnet wird; bis zum Doppelten der Schwelle kommt die Verschiebung stetig dazu.
                Dim travel = Math.Sqrt(smoothX(n) * smoothX(n) + smoothY(n) * smoothY(n)) * reference.Factor
                Dim gain = Math.Max(0.0, Math.Min(1.0, travel / SmallestOffset - 1.0)) * reference.Factor / AlignmentField.Quantum
                Dim qx = Math.Max(-32000.0, Math.Min(32000.0, Math.Round(smoothX(n) * gain)))
                Dim qy = Math.Max(-32000.0, Math.Min(32000.0, Math.Round(smoothY(n) * gain)))
                values(n * 2) = CShort(qx)
                values(n * 2 + 1) = CShort(qy)
                If travel >= 2.0 * SmallestOffset Then proven += 1
            Next
            If proven < Math.Max(MinimumNodes, count * MinimumShare) Then Return Nothing
            Dim center = (reference.Factor - 1) / 2.0
            Return New AlignmentField(columns, rows, center, center, NodeStep * reference.Factor, AlignmentField.Quantum, values)
        End Function

        ''' <summary>Die Aufnahme so gelegt, wie sie eingemischt wird, als Vergleich fuer die naechste der Kette.
        ''' Wo sie nicht hinreicht, gilt ihr Rand.</summary>
        Public Shared Function PlaceFrame(frame As WorkingImage, transform As Double(), field As AlignmentField, parallel As ParallelOptions) As WorkingImage
            If field Is Nothing AndAlso frame.Placed IsNot Nothing AndAlso frame.PlacedTransform.AsSpan().SequenceEqual(transform) Then Return frame.Placed
            Dim ignored As Byte() = Nothing
            Return New WorkingImage With {.Width = frame.Width, .Height = frame.Height, .Factor = frame.Factor,
                                          .Values = Place(frame, transform, field, ignored, parallel)}
        End Function

        ''' <summary>Eine Suche der letzten Durchgaenge von <see cref="Estimate"/> samt Startort.</summary>
        Private Structure KnownSearch
            Public Searched, Found As Boolean
            Public StartX, StartY As Integer
            Public Dx, Dy, Best, Still As Double
        End Structure

        ''' <summary>Uebereinstimmungen einer Suche fuer ein Rechteck aus Knoten: je Knotenzeile ein Feld, darin je
        ''' Knoten alle Verschiebungen hintereinander.</summary>
        Private NotInheritable Class GridScores
            Public Rows As Double()()
            Public FirstColumn, FirstRow, Across, NodeDistance As Integer

            ''' <summary>Holt die Werte des Knotens bei (cx, cy); False, wenn er fehlt.</summary>
            Public Function TryCopy(cx As Integer, cy As Integer, target As Double()) As Boolean
                Dim column = cx \ NodeDistance - FirstColumn, row = cy \ NodeDistance - FirstRow
                If column < 0 OrElse row < 0 OrElse column >= Across OrElse row >= Rows.Length Then Return False
                Array.Copy(Rows(row), column * target.Length, target, 0, target.Length)
                Return True
            End Function
        End Class

        ''' <summary>Ein Bild einer Stufe.</summary>
        Friend NotInheritable Class Plane
            Public ReadOnly Values As Single()
            Public ReadOnly Width As Integer
            Public ReadOnly Height As Integer
            Private _squares As Double()
            Private _largest As Single

            Public Sub New(values As Single(), width As Integer, height As Integer)
                Me.Values = values
                Me.Width = width
                Me.Height = height
            End Sub

            ''' <summary>Aufsummierte Quadrate, (Width + 1) mal (Height + 1), fuer die Quadratsumme beliebiger
            ''' Rechtecke; beim ersten Fragen gerechnet.</summary>
            Public Function Squares() As Double()
                If _squares IsNot Nothing Then Return _squares
                Dim sums((Width + 1) * (Height + 1) - 1) As Double
                Dim largest = 0.0F
                For y = 0 To Height - 1
                    Dim line = 0.0
                    For x = 0 To Width - 1
                        Dim v = Values(y * Width + x)
                        largest = Math.Max(largest, Math.Abs(v))
                        line += CDbl(v) * v
                        sums((y + 1) * (Width + 1) + x + 1) = sums(y * (Width + 1) + x + 1) + line
                    Next
                Next
                _largest = largest
                _squares = sums
                Return sums
            End Function

            ''' <summary>Der groesste Betrag.</summary>
            Public Function Largest() As Single
                Squares()
                Return _largest
            End Function
        End Class

        ''' <summary>Legt die verkleinerte Aufnahme mit ihrer globalen Abbildung auf die Bezugsaufnahme
        ''' (bilinear, nur fuer die Messung).</summary>
        Private Shared Function Place(frame As WorkingImage, transform As Double(), field As AlignmentField, ByRef valid As Byte(), parallel As ParallelOptions) As Single()
            Dim w = frame.Width, h = frame.Height
            Dim t = MergePreviewFrames.ToPreview(transform, frame.Factor)
            Dim result = GC.AllocateUninitializedArray(Of Single)(w * h)
            Dim mask(w * h - 1) As Byte
            Dim source = frame.Values
            Dim small = field?.Scaled(frame.Factor)
            System.Threading.Tasks.Parallel.For(0, h, parallel,
                Sub(y)
                    Dim dx = 0.0, dy = 0.0
                    For x = 0 To w - 1
                        If small IsNot Nothing Then small.Offset(x, y, dx, dy)
                        Dim px = x + dx, py = y + dy
                        Dim d = t(6) * px + t(7) * py + t(8)
                        Dim sx = (t(0) * px + t(1) * py + t(2)) / d
                        Dim sy = (t(3) * px + t(4) * py + t(5)) / d
                        Dim inside = sx >= 0 AndAlso sy >= 0 AndAlso sx <= w - 1 AndAlso sy <= h - 1
                        sx = Math.Min(w - 1.0, Math.Max(0.0, sx))
                        sy = Math.Min(h - 1.0, Math.Max(0.0, sy))
                        Dim x0 = Math.Min(w - 2, CInt(Math.Floor(sx))), y0 = Math.Min(h - 2, CInt(Math.Floor(sy)))
                        Dim fx = CSng(sx - x0), fy = CSng(sy - y0)
                        Dim o = y0 * w + x0
                        result(y * w + x) = (source(o) * (1.0F - fx) + source(o + 1) * fx) * (1.0F - fy) +
                                            (source(o + w) * (1.0F - fx) + source(o + w + 1) * fx) * fy
                        If inside Then mask(y * w + x) = 1
                    Next
                End Sub)
            valid = mask
            Return result
        End Function

        Private Shared Function IsCovered(valid As Byte(), w As Integer, h As Integer, cx As Integer, cy As Integer) As Boolean
            Dim half = HalfTile(0)
            Dim x0 = Math.Max(0, cx - half), x1 = Math.Min(w - 1, cx + half)
            Dim y0 = Math.Max(0, cy - half), y1 = Math.Min(h - 1, cy + half)
            Return valid(y0 * w + x0) <> 0 AndAlso valid(y0 * w + x1) <> 0 AndAlso valid(y1 * w + x0) <> 0 AndAlso valid(y1 * w + x1) <> 0
        End Function

        Private Shared Function Halve(values As Single(), w As Integer, h As Integer, parallel As ParallelOptions) As Single()
            Dim hw = w \ 2, hh = h \ 2
            Dim result(hw * hh - 1) As Single
            System.Threading.Tasks.Parallel.For(0, hh, parallel,
                Sub(y)
                    For x = 0 To hw - 1
                        Dim o = y * 2 * w + x * 2
                        result(y * hw + x) = (values(o) + values(o + 1) + values(o + w) + values(o + w + 1)) * 0.25F
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Ohne die groben Anteile (Mittel ueber 17 x 17) und ohne das feinste Rauschen (3 x 3).</summary>
        Private Shared Function BandPass(values As Single(), w As Integer, h As Integer, parallel As ParallelOptions) As Single()
            ' Zwei Kaesten mit laufender Summe wie FocusStackService.RunningBoxBlur, in einem Gang: je Punkt
            ' dieselbe Rechnung, aber halb so viele Durchlaeufe durch das Bild.
            Const WideReach As Integer = 8, FineReach As Integer = 1
            Const WideSize As Integer = 2 * WideReach + 1, FineSize As Integer = 2 * FineReach + 1
            Dim wideRows = GC.AllocateUninitializedArray(Of Single)(values.Length), fineRows = GC.AllocateUninitializedArray(Of Single)(values.Length)
            Dim result = GC.AllocateUninitializedArray(Of Single)(values.Length)
            System.Threading.Tasks.Parallel.For(0, h, parallel,
                Sub(y)
                    Dim row = y * w
                    Dim wide = 0.0, fine = 0.0
                    For d = -WideReach To WideReach
                        wide += values(row + Math.Min(w - 1, Math.Max(0, d)))
                    Next
                    For d = -FineReach To FineReach
                        fine += values(row + Math.Min(w - 1, Math.Max(0, d)))
                    Next
                    For x = 0 To w - 1
                        wideRows(row + x) = CSng(wide / WideSize)
                        fineRows(row + x) = CSng(fine / FineSize)
                        wide += CDbl(values(row + Math.Min(w - 1, x + WideReach + 1))) - values(row + Math.Max(0, x - WideReach))
                        fine += CDbl(values(row + Math.Min(w - 1, x + FineReach + 1))) - values(row + Math.Max(0, x - FineReach))
                    Next
                End Sub)
            Dim lanes = Vector(Of Double).Count
            Dim wideSizes As New Vector(Of Double)(WideSize), fineSizes As New Vector(Of Double)(FineSize)
            System.Threading.Tasks.Parallel.For(0, (w + 63) \ 64, parallel,
                Sub(stripe)
                    Dim x0 = stripe * 64, x1 = Math.Min(w, x0 + 64)
                    Dim wide(x1 - x0 - 1) As Double, fine(x1 - x0 - 1) As Double
                    For x = x0 To x1 - 1
                        For d = -WideReach To WideReach
                            wide(x - x0) += wideRows(Math.Min(h - 1, Math.Max(0, d)) * w + x)
                        Next
                        For d = -FineReach To FineReach
                            fine(x - x0) += fineRows(Math.Min(h - 1, Math.Max(0, d)) * w + x)
                        Next
                    Next
                    For y = 0 To h - 1
                        Dim wideAdd = Math.Min(h - 1, y + WideReach + 1) * w, wideDrop = Math.Max(0, y - WideReach) * w
                        Dim fineAdd = Math.Min(h - 1, y + FineReach + 1) * w, fineDrop = Math.Max(0, y - FineReach) * w
                        Dim x = x0
                        While x <= x1 - 2 * lanes
                            Dim i = x - x0
                            Dim difference = StepSums(fine, i, fineSizes, fineRows, fineAdd + x, fineDrop + x, lanes) -
                                             StepSums(wide, i, wideSizes, wideRows, wideAdd + x, wideDrop + x, lanes)
                            difference.CopyTo(result, y * w + x)
                            x += 2 * lanes
                        End While
                        While x < x1
                            Dim i = x - x0
                            result(y * w + x) = CSng(fine(i) / FineSize) - CSng(wide(i) / WideSize)
                            wide(i) += CDbl(wideRows(wideAdd + x)) - wideRows(wideDrop + x)
                            fine(i) += CDbl(fineRows(fineAdd + x)) - fineRows(fineDrop + x)
                            x += 1
                        End While
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Die Mittel der laufenden Summen ab <paramref name="i"/>; danach ruecken die Summen eine Zeile
        ''' weiter.</summary>
        Private Shared Function StepSums(sums As Double(), i As Integer, sizes As Vector(Of Double), rows As Single(), addAt As Integer, dropAt As Integer,
                                         lanes As Integer) As Vector(Of Single)
            Dim low As New Vector(Of Double)(sums, i), high As New Vector(Of Double)(sums, i + lanes)
            Dim addLow As Vector(Of Double), addHigh As Vector(Of Double), dropLow As Vector(Of Double), dropHigh As Vector(Of Double)
            Vector.Widen(New Vector(Of Single)(rows, addAt), addLow, addHigh)
            Vector.Widen(New Vector(Of Single)(rows, dropAt), dropLow, dropHigh)
            Dim nextLow = low + (addLow - dropLow), nextHigh = high + (addHigh - dropHigh)
            nextLow.CopyTo(sums, i)
            nextHigh.CopyTo(sums, i + lanes)
            Return Vector.Narrow(low / sizes, high / sizes)
        End Function

        ''' <summary><see cref="BandPass"/> der ersten <paramref name="levels"/> Stufen, jede halb so gross wie
        ''' die vorige.</summary>
        Private Shared Function BandPasses(values As Single(), w As Integer, h As Integer, levels As Integer, parallel As ParallelOptions) As Plane()
            Dim result(levels - 1) As Plane
            Dim current = values
            For l = 0 To levels - 1
                result(l) = New Plane(BandPass(current, w, h, parallel), w, h)
                If l = levels - 1 Then Exit For
                current = Halve(current, w, h, parallel)
                w \= 2
                h \= 2
            Next
            Return result
        End Function

        ''' <summary>Sucht die Kachel um (cx, cy) der Bezugsaufnahme in der Aufnahme. False, wenn sie nicht
        ''' ganz im Bild liegt, keinen Inhalt hat oder der Gipfel am Rand der Suche liegt.</summary>
        ''' <param name="known">Schon gerechnete Uebereinstimmungen je Knoten (<see cref="CorrelationsOfGrid"/>).</param>
        Private Shared Function Search(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer,
                                       startX As Integer, startY As Integer, range As Integer, wantLead As Boolean,
                                       ByRef dx As Double, ByRef dy As Double, ByRef best As Double, ByRef lead As Double,
                                       Optional known As GridScores = Nothing) As Boolean
            Dim side = 2 * range + 1
            Dim scores(side * side - 1) As Double
            If known Is Nothing OrElse Not known.TryCopy(cx, cy, scores) Then Correlations(reference, frame, cx, cy, half, startX, startY, range, scores)
            Dim top = -2.0, at = 0
            For j = 0 To side - 1
                For i = 0 To side - 1
                    Dim s = scores(j * side + i)
                    If s > top Then
                        top = s
                        at = j * side + i
                    End If
                Next
            Next
            best = top
            If top <= 0.0 Then Return False
            Dim px = at Mod side, py = at \ side
            If px = 0 OrElse py = 0 OrElse px = side - 1 OrElse py = side - 1 Then Return False
            dx = startX + px - range + Peak(scores(at - 1), top, scores(at + 1))
            dy = startY + py - range + Peak(scores(at - side), top, scores(at + side))
            If wantLead Then
                Dim second = -1.0
                For j = 0 To side - 1
                    For i = 0 To side - 1
                        If Math.Abs(i - px) > 2 OrElse Math.Abs(j - py) > 2 Then second = Math.Max(second, scores(j * side + i))
                    Next
                Next
                lead = top - second
            End If
            Return True
        End Function

        Private Shared Function Peak(before As Double, top As Double, after As Double) As Double
            Dim bend = before - 2.0 * top + after
            If bend >= 0.0 Then Return 0.0
            Return Math.Max(-0.5, Math.Min(0.5, 0.5 * (before - after) / bend))
        End Function

        ''' <summary><see cref="Correlations"/> fuer alle Knoten eines Rasters zugleich, gesucht um ihren eigenen
        ''' Ort und bitgleich dazu. Auf der groben Stufe liegen die Kacheln dicht uebereinander: eine Bildzeile
        ''' gehoert zu den Kacheln mehrerer Knotenzeilen und wird je Ort nur einmal gerechnet. Zusammengezaehlt
        ''' wird in derselben Folge wie einzeln, nur fuer viele Spalten auf einmal. Knoten, deren Suche ueber den
        ''' Bildrand reicht, fehlen darin; sie rechnet <see cref="Search"/> selbst.</summary>
        Private Shared Function CorrelationsOfGrid(reference As Plane, frame As Plane, columns As Integer, rows As Integer, nodeDistance As Integer,
                                                   half As Integer, range As Integer, parallel As ParallelOptions) As GridScores
            Dim side = 2 * range + 1, length = 2 * half + 1
            Dim w = reference.Width, h = reference.Height, reach = half + range
            Dim firstColumn = (reach + nodeDistance - 1) \ nodeDistance, lastColumn = Math.Min(columns - 1, (w - 1 - reach) \ nodeDistance)
            Dim firstRow = (reach + nodeDistance - 1) \ nodeDistance, lastRow = Math.Min(rows - 1, (h - 1 - reach) \ nodeDistance)
            Dim across = lastColumn - firstColumn + 1, down = lastRow - firstRow + 1
            If across <= 0 OrElse down <= 0 Then Return Nothing
            Dim tiles = down * across
            Dim rv = reference.Values, fv = frame.Values
            Dim left = firstColumn * nodeDistance - half, top = firstRow * nodeDistance - half
            Dim lineCount = (down - 1) * nodeDistance + length
            Dim parts = length Mod Vector(Of Single).Count + 1
            Dim ownSquares(tiles - 1) As Double
            Dim ownLines(lineCount * parts * across - 1) As Single
            ProductLines(rv, top * w + left, rv, top * w + left, w, lineCount, across, nodeDistance, length, ownLines)
            SumTiles(ownLines, 0, parts, across, down, nodeDistance, length, ownSquares)
            ' Die Quadrate der Aufnahme haengen je Bildzeile nur an der Verschiebung nach rechts, und eine Verschiebung
            ' nach unten um einen Knotenabstand trifft die Kacheln der naechsten Knotenzeile.
            Dim steps = Math.Min(side, nodeDistance)
            Dim frameSquares(side * steps - 1)() As Double
            System.Threading.Tasks.Parallel.For(0, side, parallel,
                Sub(i)
                    Dim o = (top - range) * w + left + i - range
                    Dim lines((lineCount + 2 * range) * parts * across - 1) As Single
                    ProductLines(fv, o, fv, o, w, lineCount + 2 * range, across, nodeDistance, length, lines)
                    For j = 0 To steps - 1
                        Dim allRows = down + (side - 1 - j) \ nodeDistance
                        Dim squares(allRows * across - 1) As Double
                        SumTiles(lines, j, parts, across, allRows, nodeDistance, length, squares)
                        frameSquares(i * steps + j) = squares
                    Next
                End Sub)
            ' Je Verschiebung ein Feld ueber alle Knoten; das Hilfsfeld fuer die Zeilen gehoert dem Faden.
            Dim scores(side * side - 1)() As Double
            System.Threading.Tasks.Parallel.For(0, side * side, parallel,
                Function() New Single(lineCount * parts * across - 1) {},
                Function(shift, state, lines)
                    Dim i = shift Mod side, j = shift \ side
                    ProductLines(rv, top * w + left, fv, (top + j - range) * w + left + i - range, w, lineCount, across, nodeDistance, length, lines)
                    Dim products(tiles - 1) As Double
                    SumTiles(lines, 0, parts, across, down, nodeDistance, length, products)
                    Dim squares = frameSquares(i * steps + j Mod nodeDistance), offset = (j \ nodeDistance) * across
                    For t = 0 To tiles - 1
                        Dim aa = ownSquares(t), bb = squares(offset + t)
                        products(t) = If(aa <= 0.0 OrElse bb <= 0.0, -1.0, products(t) / Math.Sqrt(aa * bb))
                    Next
                    scores(shift) = products
                    Return lines
                End Function, Sub(lines) Return)
            ' Umgelegt von "je Verschiebung alle Knoten" auf "je Knoten alle Verschiebungen".
            Dim rowScores(down - 1)() As Double
            System.Threading.Tasks.Parallel.For(0, down, parallel,
                Sub(row)
                    Dim own(across * side * side - 1) As Double
                    For shift = 0 To side * side - 1
                        Dim source = scores(shift)
                        For column = 0 To across - 1
                            own(column * side * side + shift) = source(row * across + column)
                        Next
                    Next
                    rowScores(row) = own
                End Sub)
            Return New GridScores With {.Rows = rowScores, .FirstColumn = firstColumn, .FirstRow = firstRow, .Across = across, .NodeDistance = nodeDistance}
        End Function

        ''' <summary>Dieselben Uebereinstimmungen wie <see cref="CorrelationsOfGrid"/>, hier fuer alle Knoten auch am
        ''' Rand; die gemischten Produkte rechnet die Grafikkarte, die Quadratsummen kommen aus aufsummierten
        ''' Feldern. Die Karte rechnet auf rund ein Tausendstel genau, und bei zwei fast gleich hohen Gipfeln
        ''' entschiede dieser Rest ueber den Ort. Deshalb rechnet <see cref="MakeExact"/> alles nach, was Gipfel oder
        ''' zweiter Gipfel sein kann: <see cref="Search"/> findet mit diesen Werten genau dasselbe wie mit denen des
        ''' Prozessors. Dabei prueft jeder Knoten die Karte; rechnet sie falsch, beginnt der Lauf auf dem Prozessor
        ''' neu.</summary>
        Private Shared Function CorrelationsOnCard(card As FocusStackGpu, reference As Plane, frame As Plane, columns As Integer, rows As Integer,
                                                   nodeDistance As Integer, half As Integer, range As Integer, parallel As ParallelOptions) As GridScores
            Dim w = reference.Width, h = reference.Height, side = 2 * range + 1, places = side * side
            Dim refSquares = reference.Squares(), frameSquares = frame.Squares()
            ' Darunter ist die Quadratsumme einer Kachel aus den aufsummierten Feldern zu ungenau.
            Dim refLeast = refSquares(refSquares.Length - 1) * 0.000000001, frameLeast = frameSquares(frameSquares.Length - 1) * 0.000000001
            Dim products = card.GridProducts(reference, frame, columns, rows, nodeDistance, half, range)
            Dim productError = FocusStackGpu.GridProductError(reference, frame, half), valueError = (2 * half + 1) * FocusStackGpu.GridValueError
            Dim refError = valueError * reference.Largest(), frameError = valueError * frame.Largest()
            Dim scores(rows - 1)() As Double
            Dim wrong = 0
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    Dim own(columns * places - 1) As Double
                    Dim cy = row * nodeDistance
                    ' Je Knoten, wie weit ein Wert der Karte danebenliegen darf.
                    Dim slack(columns - 1) As Double
                    For shift = 0 To places - 1
                        Dim dx = shift Mod side - range, dy = shift \ side - range
                        Dim y0 = Math.Max(Math.Max(0, cy - half), -dy), y1 = Math.Min(Math.Min(h - 1, cy + half), h - 1 - dy)
                        For column = 0 To columns - 1
                            Dim cx = column * nodeDistance, n = column * places + shift
                            Dim x0 = Math.Max(Math.Max(0, cx - half), -dx), x1 = Math.Min(Math.Min(w - 1, cx + half), w - 1 - dx)
                            own(n) = -1.0
                            If x1 - x0 + 1 <= half OrElse y1 - y0 + 1 <= half Then Continue For
                            Dim aa = SumOf(refSquares, w + 1, x0, y0, x1, y1), bb = SumOf(frameSquares, w + 1, x0 + dx, y0 + dy, x1 + dx, y1 + dy)
                            If aa > refLeast AndAlso bb > frameLeast Then
                                own(n) = products((shift * rows + row) * columns + column) / Math.Sqrt(aa * bb)
                                slack(column) = Math.Max(slack(column), FocusStackGpu.GridRelativeError + productError / Math.Sqrt(aa * bb) +
                                                                        refError / Math.Sqrt(aa) + frameError / Math.Sqrt(bb))
                            Else
                                slack(column) = Double.PositiveInfinity
                            End If
                        Next
                    Next
                    Dim values(places - 1) As Double
                    For column = 0 To columns - 1
                        Array.Copy(own, column * places, values, 0, places)
                        If Not MakeExact(reference, frame, column * nodeDistance, cy, half, range, slack(column), values) Then
                            System.Threading.Interlocked.Exchange(wrong, 1)
                            Return
                        End If
                        Array.Copy(values, 0, own, column * places, places)
                    Next
                    scores(row) = own
                End Sub)
            If wrong <> 0 Then Throw New FocusStackGpu.FailedException("Die Karte liefert falsche Werte beim Ausrichten.")
            Return New GridScores With {.Rows = scores, .Across = columns, .NodeDistance = nodeDistance}
        End Function

        ''' <summary>Ersetzt die Werte der Karte, auf die es <see cref="Search"/> ankommt, durch genau gerechnete: alles,
        ''' was innerhalb der Unsicherheit <paramref name="slack"/> der Gipfel sein kann, seine vier Nachbarn und was
        ''' abseits davon der zweite Gipfel sein kann. False, wenn ein Wert der Karte weiter danebenliegt.</summary>
        Private Shared Function MakeExact(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer, range As Integer,
                                          slack As Double, scores As Double()) As Boolean
            Dim side = 2 * range + 1
            If Not (slack <= LargestSlack) Then
                ' Fast leere Kachel: die Werte der Karte sagen nichts.
                Correlations(reference, frame, cx, cy, half, 0, 0, range, scores)
                Return True
            End If
            Dim exact(scores.Length - 1) As Boolean
            Dim least = Highest(scores, side, -9, -9) - 2.0 * slack
            For n = 0 To scores.Length - 1
                If Not (scores(n) < least) AndAlso Not Correct(reference, frame, cx, cy, half, range, slack, scores, exact, n) Then Return False
            Next
            Dim at = 0
            For n = 1 To scores.Length - 1
                If scores(n) > scores(at) Then at = n
            Next
            Dim px = at Mod side, py = at \ side
            ' Ein Gipfel am Rand der Suche zaehlt nicht, siehe Search.
            If scores(at) <= 0.0 OrElse px = 0 OrElse py = 0 OrElse px = side - 1 OrElse py = side - 1 Then Return True
            For Each n In {at - 1, at + 1, at - side, at + side}
                If Not Correct(reference, frame, cx, cy, half, range, slack, scores, exact, n) Then Return False
            Next
            least = Highest(scores, side, px, py) - 2.0 * slack
            For n = 0 To scores.Length - 1
                If (Math.Abs(n Mod side - px) > 2 OrElse Math.Abs(n \ side - py) > 2) AndAlso Not (scores(n) < least) AndAlso
                   Not Correct(reference, frame, cx, cy, half, range, slack, scores, exact, n) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Der hoechste Wert ausserhalb der 5 mal 5 Orte um (px, py).</summary>
        Private Shared Function Highest(scores As Double(), side As Integer, px As Integer, py As Integer) As Double
            Dim result = -1.0
            For n = 0 To scores.Length - 1
                If scores(n) > result AndAlso (Math.Abs(n Mod side - px) > 2 OrElse Math.Abs(n \ side - py) > 2) Then result = scores(n)
            Next
            Return result
        End Function

        ''' <summary>Rechnet einen Wert der Karte genau nach; False, wenn er weiter als erlaubt danebenliegt.</summary>
        Private Shared Function Correct(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer, range As Integer,
                                        slack As Double, scores As Double(), exact As Boolean(), n As Integer) As Boolean
            If exact(n) Then Return True
            Dim side = 2 * range + 1
            Dim found = scores(n)
            exact(n) = True
            scores(n) = Correlation(reference, frame, cx, cy, half, n Mod side - range, n \ side - range)
            Return Math.Abs(found - scores(n)) <= slack
        End Function

        Private Shared Function SumOf(squares As Double(), stride As Integer, x0 As Integer, y0 As Integer, x1 As Integer, y1 As Integer) As Double
            Dim above = y0 * stride, below = (y1 + 1) * stride
            Return squares(below + x1 + 1) - squares(below + x0) - squares(above + x1 + 1) + squares(above + x0)
        End Function

        ''' <summary>Je Bildzeile und Kachelspalte das Produkt zweier Bilder ueber die Breite einer Kachel: die
        ''' Summe der ganzen Vektoren, dann die einzelnen Produkte des Rests, je Teil alle Spalten
        ''' hintereinander.</summary>
        Private Shared Sub ProductLines(a As Single(), startA As Integer, b As Single(), startB As Integer, width As Integer, lineCount As Integer,
                                        across As Integer, distance As Integer, length As Integer, lines As Single())
            Dim size = Vector(Of Single).Count
            Dim tail = length Mod size, first = length - tail, parts = tail + 1
            Dim one = Vector(Of Single).One
            Dim span = (across - 1) * distance + length
            Dim products(span - 1) As Single
            For y = 0 To lineCount - 1
                Dim o = y * parts * across, p = startA + y * width, q = startB + y * width
                Dim x = 0
                While x <= span - size
                    Dim product = New Vector(Of Single)(a, p + x) * New Vector(Of Single)(b, q + x)
                    product.CopyTo(products, x)
                    x += size
                End While
                While x < span
                    products(x) = a(p + x) * b(q + x)
                    x += 1
                End While
                Dim start = 0
                For column = 0 To across - 1
                    Dim sum = Vector(Of Single).Zero
                    Dim k = start
                    While k < start + first
                        sum += New Vector(Of Single)(products, k)
                        k += size
                    End While
                    lines(o + column) = Vector.Dot(sum, one)
                    start += distance
                Next
                For i = 0 To tail - 1
                    Dim k = first + i, target = o + (i + 1) * across
                    For column = target To target + across - 1
                        lines(column) = products(k)
                        k += distance
                    Next
                Next
            Next
        End Sub

        ''' <summary>Zaehlt die Zeilen aus <see cref="ProductLines"/> ab <paramref name="skip"/> zu Kacheln zusammen,
        ''' je Kachelzeile alle Spalten zugleich.</summary>
        Private Shared Sub SumTiles(lines As Single(), skip As Integer, parts As Integer, across As Integer, down As Integer, distance As Integer,
                                    length As Integer, sums As Double())
            Dim size = Vector(Of Single).Count, halfSize = Vector(Of Double).Count
            Array.Clear(sums)
            For row = 0 To down - 1
                Dim t = row * across
                For part = (skip + row * distance) * parts To (skip + row * distance + length) * parts - 1
                    Dim o = part * across
                    Dim column = 0
                    While column <= across - size
                        Dim low As Vector(Of Double), high As Vector(Of Double)
                        Vector.Widen(New Vector(Of Single)(lines, o + column), low, high)
                        Dim sumLow As New Vector(Of Double)(sums, t + column), sumHigh As New Vector(Of Double)(sums, t + column + halfSize)
                        sumLow += low
                        sumHigh += high
                        sumLow.CopyTo(sums, t + column)
                        sumHigh.CopyTo(sums, t + column + halfSize)
                        column += size
                    End While
                    While column < across
                        sums(t + column) += lines(o + column)
                        column += 1
                    End While
                Next
            Next
        End Sub

        ''' <summary><see cref="Correlation"/> an allen Orten einer Suche, bitgleich zu ihr. Bei gleicher
        ''' Verschiebung nach rechts sind es immer dieselben Bildzeilen, nur anders gepaart: ihre Quadrate
        ''' entstehen einmal je Zeile und werden in derselben Folge zusammengezaehlt, je Ort bleibt das
        ''' gemischte Produkt.</summary>
        Private Shared Sub Correlations(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer,
                                        startX As Integer, startY As Integer, range As Integer, scores As Double())
            Dim w = reference.Width, h = reference.Height, side = 2 * range + 1
            Dim rv = reference.Values, fv = frame.Values
            Dim size = Vector(Of Single).Count
            Dim one = Vector(Of Single).One
            Dim top = Math.Max(0, cy - half), bottom = Math.Min(h - 1, cy + half)
            Dim lineCount = bottom - top + 1
            Dim ownSquares(Math.Max(0, lineCount * size - 1)) As Single, frameSquares(Math.Max(0, (lineCount + 2 * range) * size - 1)) As Single
            For i = 0 To side - 1
                Dim dx = startX + i - range
                Dim x0 = Math.Max(Math.Max(0, cx - half), -dx), x1 = Math.Min(Math.Min(w - 1, cx + half), w - 1 - dx)
                Dim length = x1 - x0 + 1
                If length <= half OrElse lineCount <= half Then
                    For j = 0 To side - 1
                        scores(j * side + i) = -1.0
                    Next
                    Continue For
                End If
                ' Je Zeile die Summe der ganzen Vektoren und die einzelnen Produkte des Rests, wie in Correlation.
                Dim tail = length Mod size, first = length - tail, parts = tail + 1
                For y = 0 To lineCount - 1
                    SquareLine(rv, (top + y) * w + x0, first, tail, ownSquares, y * parts)
                Next
                Dim frameTop = top + startY - range
                For y = Math.Max(0, -frameTop) To Math.Min(lineCount + 2 * range, h - frameTop) - 1
                    SquareLine(fv, (frameTop + y) * w + x0 + dx, first, tail, frameSquares, y * parts)
                Next
                For j = 0 To side - 1
                    Dim dy = startY + j - range
                    Dim y0 = Math.Max(top, -dy), y1 = Math.Min(bottom, h - 1 - dy)
                    Dim lines = y1 - y0 + 1
                    If lines <= half Then
                        scores(j * side + i) = -1.0
                        Continue For
                    End If
                    Dim ab = 0.0, aa = 0.0, bb = 0.0
                    For k = (y0 - top) * parts To (y1 - top + 1) * parts - 1
                        aa += ownSquares(k)
                    Next
                    For k = (y0 + dy - frameTop) * parts To (y1 + dy - frameTop + 1) * parts - 1
                        bb += frameSquares(k)
                    Next
                    For y = y0 To y1
                        Dim p = y * w + x0, q = (y + dy) * w + x0 + dx
                        Dim sum = Vector(Of Single).Zero
                        Dim k = 0
                        While k < first
                            sum += New Vector(Of Single)(rv, p + k) * New Vector(Of Single)(fv, q + k)
                            k += size
                        End While
                        ab += Vector.Dot(sum, one)
                        While k < length
                            ab += rv(p + k) * fv(q + k)
                            k += 1
                        End While
                    Next
                    scores(j * side + i) = If(aa <= 0.0 OrElse bb <= 0.0, -1.0, ab / Math.Sqrt(aa * bb))
                Next
            Next
        End Sub

        Private Shared Sub SquareLine(values As Single(), start As Integer, first As Integer, tail As Integer, target As Single(), at As Integer)
            Dim sum = Vector(Of Single).Zero
            Dim k = 0
            While k < first
                Dim v As New Vector(Of Single)(values, start + k)
                sum += v * v
                k += Vector(Of Single).Count
            End While
            target(at) = Vector.Dot(sum, Vector(Of Single).One)
            For i = 1 To tail
                target(at + i) = values(start + first + i - 1) * values(start + first + i - 1)
            Next
        End Sub

        ''' <summary>Normierte Korrelation zweier Kacheln; am Bildrand nur der gemeinsame Teil, -1 wenn davon
        ''' weniger als die halbe Kachel bleibt. Mittelwerte sind durch den Bandpass schon fast null.</summary>
        Private Shared Function Correlation(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer,
                                            dx As Integer, dy As Integer) As Double
            Dim w = reference.Width, h = reference.Height
            Dim x0 = Math.Max(Math.Max(0, cx - half), -dx), x1 = Math.Min(Math.Min(w - 1, cx + half), w - 1 - dx)
            Dim y0 = Math.Max(Math.Max(0, cy - half), -dy), y1 = Math.Min(Math.Min(h - 1, cy + half), h - 1 - dy)
            Dim length = x1 - x0 + 1, lines = y1 - y0 + 1
            If length <= half OrElse lines <= half Then Return -1.0
            Dim ab = 0.0, aa = 0.0, bb = 0.0
            Dim size = Vector(Of Single).Count
            For y = y0 To y1
                Dim p = y * w + x0, q = (y + dy) * w + x0 + dx
                Dim vab = Vector(Of Single).Zero, vaa = Vector(Of Single).Zero, vbb = Vector(Of Single).Zero
                Dim i = 0
                While i <= length - size
                    Dim va As New Vector(Of Single)(reference.Values, p + i), vb As New Vector(Of Single)(frame.Values, q + i)
                    vab += va * vb
                    vaa += va * va
                    vbb += vb * vb
                    i += size
                End While
                ab += Vector.Dot(vab, Vector(Of Single).One)
                aa += Vector.Dot(vaa, Vector(Of Single).One)
                bb += Vector.Dot(vbb, Vector(Of Single).One)
                While i < length
                    Dim u = reference.Values(p + i), v = frame.Values(q + i)
                    ab += u * v
                    aa += u * u
                    bb += v * v
                    i += 1
                End While
            Next
            If aa <= 0.0 OrElse bb <= 0.0 Then Return -1.0
            Return ab / Math.Sqrt(aa * bb)
        End Function

        ''' <summary>Nimmt Knoten heraus, die die globale Abbildung gerade aufheben: dort steht der Inhalt im
        ''' Sensor fest (Pixelfehler und Muster in schwarzen Flaechen, Staub) und nicht in der Szene.</summary>
        Private Shared Sub RejectSensorFixed(transform As Double(), fx As Double(), fy As Double(), good As Boolean(), columns As Integer, rows As Integer)
            For n = 0 To good.Length - 1
                If Not good(n) OrElse fx(n) * fx(n) + fy(n) * fy(n) < 1.0 Then Continue For
                Dim x = CDbl(n Mod columns) * NodeStep, y = CDbl(n \ columns) * NodeStep
                Dim mapped = ImageAlignmentService.MapPoint(transform, x + fx(n), y + fy(n))
                If (mapped.X - x) * (mapped.X - x) + (mapped.Y - y) * (mapped.Y - y) < 1.0 Then good(n) = False
            Next
        End Sub

        ''' <summary>Nimmt Knoten heraus, an denen die vorige Aufnahme der Kette (so gelegt, wie sie eingemischt
        ''' wurde) ohne Verschiebung besser passt als mit ihr: Nachbarn unterscheiden sich in der Schaerfe am
        ''' wenigsten, eine Verschiebung, die nur gegen die unscharfe Bezugsaufnahme passt, ist keine.</summary>
        Private Shared Sub RejectAgainstPrevious(previous As Plane, frame As Plane, fx As Double(), fy As Double(), good As Boolean(),
                                                 columns As Integer, rows As Integer, parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    For column = 0 To columns - 1
                        Dim n = row * columns + column
                        If Not good(n) Then Continue For
                        Dim dx = CInt(Math.Round(fx(n))), dy = CInt(Math.Round(fy(n)))
                        If dx = 0 AndAlso dy = 0 Then Continue For
                        Dim cx = column * NodeStep, cy = row * NodeStep
                        If Correlation(previous, frame, cx, cy, FillHalfTile, dx, dy) < Correlation(previous, frame, cx, cy, FillHalfTile, 0, 0) + PreviousLead Then good(n) = False
                    Next
                End Sub)
        End Sub

        ''' <summary>Laesst nur Knoten, deren Nachbarn (3 x 3) dasselbe sagen.</summary>
        Private Shared Sub KeepAgreeing(fx As Double(), fy As Double(), good As Boolean(), columns As Integer, rows As Integer, tolerance As Double)
            Dim keep(good.Length - 1) As Boolean
            Dim listX As New List(Of Double)(9), listY As New List(Of Double)(9)
            For row = 0 To rows - 1
                For column = 0 To columns - 1
                    Dim n = row * columns + column
                    If Not good(n) Then Continue For
                    listX.Clear()
                    listY.Clear()
                    For j = Math.Max(0, row - 1) To Math.Min(rows - 1, row + 1)
                        For i = Math.Max(0, column - 1) To Math.Min(columns - 1, column + 1)
                            If good(j * columns + i) Then
                                listX.Add(fx(j * columns + i))
                                listY.Add(fy(j * columns + i))
                            End If
                        Next
                    Next
                    If listX.Count < MinimumNeighbors Then Continue For
                    listX.Sort()
                    listY.Sort()
                    Dim ex = fx(n) - listX(listX.Count \ 2), ey = fy(n) - listY(listY.Count \ 2)
                    keep(n) = ex * ex + ey * ey <= tolerance * tolerance
                Next
            Next
            Array.Copy(keep, good, good.Length)
        End Sub

        ''' <summary>Glaettet die zaehlenden Knoten (zweimal 1-2-1 je Richtung) und zieht das Feld auf null,
        ''' wo keine sind. False, wenn keiner zaehlt.</summary>
        Private Shared Function Smooth(fx As Double(), fy As Double(), good As Boolean(), columns As Integer, rows As Integer,
                                       ByRef smoothX As Double(), ByRef smoothY As Double()) As Boolean
            Dim weight(good.Length - 1) As Double, sx(good.Length - 1) As Double, sy(good.Length - 1) As Double
            Dim any = False
            For n = 0 To good.Length - 1
                If Not good(n) Then Continue For
                weight(n) = 1.0
                sx(n) = fx(n)
                sy(n) = fy(n)
                any = True
            Next
            If Not any Then Return False
            For pass = 1 To 2
                weight = Binomial(weight, columns, rows)
                sx = Binomial(sx, columns, rows)
                sy = Binomial(sy, columns, rows)
            Next
            For n = 0 To good.Length - 1
                If weight(n) <= 0.0 Then Continue For
                Dim share = Math.Min(1.0, weight(n) / FullShare) / weight(n)
                sx(n) *= share
                sy(n) *= share
            Next
            smoothX = sx
            smoothY = sy
            Return True
        End Function

        Private Shared Function Binomial(values As Double(), columns As Integer, rows As Integer) As Double()
            Dim temp(values.Length - 1) As Double, result(values.Length - 1) As Double
            For y = 0 To rows - 1
                For x = 0 To columns - 1
                    Dim o = y * columns
                    temp(o + x) = (values(o + Math.Max(0, x - 1)) + 2.0 * values(o + x) + values(o + Math.Min(columns - 1, x + 1))) / 4.0
                Next
            Next
            For y = 0 To rows - 1
                Dim up = Math.Max(0, y - 1) * columns, down = Math.Min(rows - 1, y + 1) * columns
                For x = 0 To columns - 1
                    result(y * columns + x) = (temp(up + x) + 2.0 * temp(y * columns + x) + temp(down + x)) / 4.0
                Next
            Next
            Return result
        End Function

    End Class

End Namespace
