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
        Private Shared ReadOnly HalfTile As Integer() = {32, 20, 14}
        ''' <summary>Suchweite je Stufe um den Startort, in Punkten der Stufe.</summary>
        Private Shared ReadOnly SearchRange As Integer() = {2, 2, 7}
        ''' <summary>So deutlich muessen die Kacheln am Ende uebereinstimmen.</summary>
        Private Const MinimumMatch As Double = 0.5
        ''' <summary>So weit muss der Gipfel der groben Suche ueber jedem anderen Ort liegen.</summary>
        Private Const MinimumLead As Double = 0.08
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
        End Class

        ''' <summary>Verkleinert eine Aufnahme (Kamera-RGB, linear) fuer die Messung.</summary>
        Public Shared Function Prepare(pixels As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As WorkingImage
            Dim factor = Math.Max(1, CInt(Math.Ceiling(Math.Max(width, height) / CDbl(WorkingSide))))
            Dim w = width \ factor, h = height \ factor
            Dim values(w * h - 1) As Single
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
            If reference Is Nothing OrElse frame Is Nothing OrElse reference.Width <> frame.Width OrElse reference.Height <> frame.Height Then Return Nothing
            Dim w = reference.Width, h = reference.Height
            Dim columns = (w - 1) \ NodeStep + 1, rows = (h - 1) \ NodeStep + 1
            If columns < 8 OrElse rows < 8 Then Return Nothing
            Dim valid As Byte() = Nothing
            Dim placed = Place(frame, transform, Nothing, valid, parallel)

            Dim levelsRef As New List(Of Plane)(), levelsFrame As New List(Of Plane)()
            Dim a = reference.Values, b = placed
            Dim lw = w, lh = h
            For l = 0 To 2
                levelsRef.Add(New Plane(BandPass(a, lw, lh, parallel), lw, lh))
                levelsFrame.Add(New Plane(BandPass(b, lw, lh, parallel), lw, lh))
                If l < 2 Then
                    a = Halve(a, lw, lh, parallel)
                    b = Halve(b, lw, lh, parallel)
                    lw \= 2
                    lh \= 2
                End If
            Next

            ' Neben der Bezugsaufnahme ist sie selbst die Nachbarin.
            Dim previousPlane = If(previous Is Nothing, levelsRef(0), New Plane(BandPass(previous.Values, w, h, parallel), w, h))

            Dim count = columns * rows
            Dim fx(count - 1) As Double, fy(count - 1) As Double
            Dim good(count - 1) As Boolean
            Dim match(count - 1) As Double
            For l = 2 To 0 Step -1
                Dim level = l
                Dim refPlane = levelsRef(l), framePlane = levelsFrame(l)
                Dim startX = CType(fx.Clone(), Double()), startY = CType(fy.Clone(), Double())
                Dim scale = CDbl(1 << l)
                System.Threading.Tasks.Parallel.For(0, rows, parallel,
                    Sub(row)
                        For column = 0 To columns - 1
                            Dim n = row * columns + column
                            If level < 2 AndAlso Not good(n) Then Continue For
                            Dim cx = CInt(Math.Floor(column * NodeStep / scale)), cy = CInt(Math.Floor(row * NodeStep / scale))
                            Dim dx = 0.0, dy = 0.0, best = 0.0, lead = 0.0
                            good(n) = Search(refPlane, framePlane, cx, cy, HalfTile(level), CInt(Math.Round(startX(n) / scale)),
                                             CInt(Math.Round(startY(n) / scale)), SearchRange(level), level = 2, dx, dy, best, lead)
                            If good(n) AndAlso level = 2 Then good(n) = lead >= MinimumLead AndAlso best >= MinimumMatch * 0.8
                            If good(n) AndAlso level = 0 Then good(n) = best >= MinimumMatch
                            fx(n) = dx * scale
                            fy(n) = dy * scale
                            match(n) = best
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
                            Dim dx = 0.0, dy = 0.0, best = 0.0, lead = 0.0
                            Dim found = Search(levelsRef(0), levelsFrame(0), cx, cy, FillHalfTile, CInt(Math.Round(fromX(n))), CInt(Math.Round(fromY(n))),
                                               FillRange, False, dx, dy, best, lead)
                            If Not found Then Continue For
                            Dim still = Correlation(levelsRef(0), levelsFrame(0), cx, cy, FillHalfTile, 0, 0)
                            If Not good(n) AndAlso (best < FillMatch OrElse best < still + 0.05) Then Continue For
                            good(n) = True
                            fx(n) = dx
                            fy(n) = dy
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
            Dim ignored As Byte() = Nothing
            Return New WorkingImage With {.Width = frame.Width, .Height = frame.Height, .Factor = frame.Factor,
                                          .Values = Place(frame, transform, field, ignored, parallel)}
        End Function

        ''' <summary>Ein Bild einer Stufe.</summary>
        Private NotInheritable Class Plane
            Public ReadOnly Values As Single()
            Public ReadOnly Width As Integer
            Public ReadOnly Height As Integer
            Public Sub New(values As Single(), width As Integer, height As Integer)
                Me.Values = values
                Me.Width = width
                Me.Height = height
            End Sub
        End Class

        ''' <summary>Legt die verkleinerte Aufnahme mit ihrer globalen Abbildung auf die Bezugsaufnahme
        ''' (bilinear, nur fuer die Messung).</summary>
        Private Shared Function Place(frame As WorkingImage, transform As Double(), field As AlignmentField, ByRef valid As Byte(), parallel As ParallelOptions) As Single()
            Dim w = frame.Width, h = frame.Height
            Dim t = MergePreviewFrames.ToPreview(transform, frame.Factor)
            Dim result(w * h - 1) As Single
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
            Dim wide = FocusStackService.RunningBoxBlur(values, w, h, 8, parallel)
            Dim fine = FocusStackService.RunningBoxBlur(values, w, h, 1, parallel)
            For i = 0 To fine.Length - 1
                fine(i) -= wide(i)
            Next
            Return fine
        End Function

        ''' <summary>Sucht die Kachel um (cx, cy) der Bezugsaufnahme in der Aufnahme. False, wenn sie nicht
        ''' ganz im Bild liegt, keinen Inhalt hat oder der Gipfel am Rand der Suche liegt.</summary>
        Private Shared Function Search(reference As Plane, frame As Plane, cx As Integer, cy As Integer, half As Integer,
                                       startX As Integer, startY As Integer, range As Integer, wantLead As Boolean,
                                       ByRef dx As Double, ByRef dy As Double, ByRef best As Double, ByRef lead As Double) As Boolean
            Dim side = 2 * range + 1
            Dim scores(side * side - 1) As Double
            Dim top = -2.0, at = 0
            For j = 0 To side - 1
                For i = 0 To side - 1
                    Dim s = Correlation(reference, frame, cx, cy, half, startX + i - range, startY + j - range)
                    scores(j * side + i) = s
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
