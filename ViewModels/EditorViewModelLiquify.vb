Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports Avalonia.Threading
Imports SkiaSharp
Imports ReactiveUI
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Verfluessigen: die fuenfte Art im Verzerren. Ein Pinsel schiebt, blaeht, zieht
    ''' zusammen, verdreht, glaettet oder holt zurueck, und zwar die KNOTEN eines feinen Rasters im
    ''' Verzerrraum. Uebernommen wird es wie Gitter, Linien und Verformen als Knotenfeld ins Rezept;
    ''' Masken und Objekte gehen damit von selbst mit, und beim naechsten Oeffnen steht es wieder da.
    '''
    ''' Eigene Scheibe, weil es eigenen Zustand hat (Knotenfeld, Pinsel, Zug), der sonst nirgends
    ''' gelesen wird. Was es mit den anderen Arten teilt (Vorschaukanal, Verzerrraum, Uebernahme),
    ''' bleibt in <c>EditorViewModelWarp.vb</c>.
    '''
    ''' DAS FELD IST VORWAERTS GEFUEHRT: Knoten i ruht bei (Spalte, Zeile) und steht bei
    ''' (_liquifyX(i), _liquifyY(i)), genau die Form des Gitterwerkzeugs. Ein Tupfer wiegt jeden
    ''' Knoten nach seiner JETZIGEN Lage, also nach dem, was man sieht. Zwei Zuege ueber dieselbe
    ''' Stelle verketten sich damit von selbst; ein Feld aus addierten Versaetzen am Ruheort taete
    ''' das nicht, und starke Schuebe verwischten die Form.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Feinheit des Knotenfelds, je Richtung. 48 wie bei den anderen Arten waeren bei
        ''' 6000 Bildpunkten Maschen von 125 Punkten, fuer eine Nase oder einen Mundwinkel zu grob.
        ''' Feiner kostet jede Ruecksuche und die Groesse des Rezepts: 129 mal 129 Knoten, auf vier
        ''' Nachkommastellen gerundet, sind rund 250 KB im Rezept.</summary>
        Friend Const LiquifySteps As Integer = 128

        ''' <summary>Gerundet wird beim Uebernehmen auf so viele Nachkommastellen (Prozent). Bei 6000
        ''' Bildpunkten ist das ein Hundertstel Punkt, sichtbar ist es nicht, halbiert aber das
        ''' Rezept.</summary>
        Private Const LiquifyDecimals As Integer = 4

        ''' <summary>OERTLICH FEINER. Das Raster von 128 Maschen liegt bei 6000 Bildpunkten rund 47
        ''' Punkte auseinander; ein Tupfer, kleiner als eine Masche, fiel zwischen die Knoten und
        ''' wirkte je nach Lage voll, schwach oder gar nicht (gemessen: Pinsel von 10 Punkten an 14 von
        ''' 16 Stellen ohne Wirkung). Unter einem Tupfer, dem das Raster zu grob ist, bekommen die
        ''' Maschen deshalb ein eigenes feines Raster (<see cref="RefinedWarpMesh"/>), so fein, dass
        ''' der Abstand der Knoten hoechstens ein Drittel des Radius ist: soviel braucht die Glocke
        ''' (Sigma ein Drittel des Radius), um als Glocke anzukommen. Am Bild, nicht am Objekt: dessen
        ''' Verzerrung kennt keine Verfeinerung.</summary>
        Private Const LiquifyFineSpacingPerRadius As Double = 1.0 / 3.0

        ''' <summary>Feiner als ein Bildpunkt wird nicht geteilt.</summary>
        Private Const LiquifyMinFineSpacing As Double = 1.0

        ''' <summary>Hoechstens so viele feine Knoten: je 16 Byte im Editor, im Rezept je Knoten zwei
        ''' Zahlen, bewegte mit vier Nachkommastellen. Eine Million sind bei 6000 Bildpunkten rund 900
        ''' Maschen in der feinsten Teilung, gut ein Zwanzigstel des Bildes. Danach wird nicht weiter
        ''' verfeinert, der Pinsel wirkt dann auf dem, was da ist.</summary>
        Private Const LiquifyFineNodeBudget As Integer = 1000000

        Private _liquifyX As Double() = Nothing
        Private _liquifyY As Double() = Nothing
        ''' Der beiseitegelegte BILD-Stand, solange ein Objekt markiert ist (siehe RefreshWarpSpace).
        Private _liquifyImageX As Double() = Nothing
        Private _liquifyImageY As Double() = Nothing
        Private _liquifyImageCells As Dictionary(Of Integer, RefinedCell) = Nothing

        ''' <summary>Die verfeinerten Maschen (Schluessel Zeile mal 128 plus Spalte), Versatz gegenueber
        ''' der unverfeinerten Masche in Verzerrraum-Prozent.</summary>
        Private _liquifyCells As New Dictionary(Of Integer, RefinedCell)()
        ''' <summary>Maschen, die ein Rueckgaengig-Stand mitbenutzt: vor dem Schreiben kopieren.</summary>
        Private ReadOnly _liquifySharedCells As New HashSet(Of Integer)()
        ''' <summary>Je verfeinerte Masche die Huelle ihrer jetzigen Knoten in Verzerrraum-Prozent
        ''' (links, oben, rechts, unten): so findet ein Tupfer die Maschen, die er trifft.</summary>
        Private ReadOnly _liquifyCellBounds As New Dictionary(Of Integer, Double())()
        Private _liquifyFineNodes As Integer

        Private _liquifyBrush As String = "Push"
        Private _liquifySize As Double = 150
        Private _liquifyStrength As Double = 50

        Private _liquifyStroking As Boolean
        Private _liquifyLastX As Double
        Private _liquifyLastY As Double
        Private _liquifyTimer As DispatcherTimer

        Public ReadOnly Property IsWarpLiquify As Boolean
            Get
                Return String.Equals(_warpMode, "Liquify", StringComparison.Ordinal)
            End Get
        End Property

        ' ── Pinsel ──────────────────────────────────────────────────────────────

        ''' <summary>"Push", "Bloat", "Pucker", "TwirlRight", "TwirlLeft", "Smooth" oder
        ''' "Reconstruct".</summary>
        Public Property LiquifyBrush As String
            Get
                Return _liquifyBrush
            End Get
            Set(value As String)
                Dim v = If(value, "").Trim()
                Select Case v
                    Case "Push", "Bloat", "Pucker", "TwirlRight", "TwirlLeft", "Smooth", "Reconstruct"
                    Case Else
                        v = "Push"
                End Select
                If String.Equals(_liquifyBrush, v, StringComparison.Ordinal) Then Return
                _liquifyBrush = v
                For Each n In {NameOf(LiquifyBrush), NameOf(IsLiquifyPush), NameOf(IsLiquifyBloat),
                               NameOf(IsLiquifyPucker), NameOf(IsLiquifyTwirlRight), NameOf(IsLiquifyTwirlLeft),
                               NameOf(IsLiquifySmooth), NameOf(IsLiquifyReconstruct)}
                    Me.RaisePropertyChanged(n)
                Next
            End Set
        End Property

        Public ReadOnly Property IsLiquifyPush As Boolean
            Get
                Return _liquifyBrush = "Push"
            End Get
        End Property

        Public ReadOnly Property IsLiquifyBloat As Boolean
            Get
                Return _liquifyBrush = "Bloat"
            End Get
        End Property

        Public ReadOnly Property IsLiquifyPucker As Boolean
            Get
                Return _liquifyBrush = "Pucker"
            End Get
        End Property

        Public ReadOnly Property IsLiquifyTwirlRight As Boolean
            Get
                Return _liquifyBrush = "TwirlRight"
            End Get
        End Property

        Public ReadOnly Property IsLiquifyTwirlLeft As Boolean
            Get
                Return _liquifyBrush = "TwirlLeft"
            End Get
        End Property

        Public ReadOnly Property IsLiquifySmooth As Boolean
            Get
                Return _liquifyBrush = "Smooth"
            End Get
        End Property

        Public ReadOnly Property IsLiquifyReconstruct As Boolean
            Get
                Return _liquifyBrush = "Reconstruct"
            End Get
        End Property

        ''' <summary>Durchmesser des Pinsels in Punkten des Anzeigebildes, wie BrushSize.</summary>
        Public Property LiquifySize As Double
            Get
                Return _liquifySize
            End Get
            Set(value As Double)
                Dim v = Math.Max(10.0, Math.Min(1000.0, value))
                If Math.Abs(_liquifySize - v) < 0.001 Then Return
                _liquifySize = v
                Me.RaisePropertyChanged(NameOf(LiquifySize))
            End Set
        End Property

        ''' <summary>Staerke 1 bis 100. Beim Schieben ist 100 "der Inhalt unter der Pinselmitte folgt
        ''' dem Zeiger ganz", bei den uebrigen Pinseln die Geschwindigkeit, mit der sie wirken,
        ''' solange die Taste gehalten wird.</summary>
        Public Property LiquifyStrength As Double
            Get
                Return _liquifyStrength
            End Get
            Set(value As Double)
                Dim v = Math.Max(1.0, Math.Min(100.0, value))
                If Math.Abs(_liquifyStrength - v) < 0.001 Then Return
                _liquifyStrength = v
                Me.RaisePropertyChanged(NameOf(LiquifyStrength))
            End Set
        End Property

        ' ── Das Knotenfeld ──────────────────────────────────────────────────────

        Private Sub PrepareLiquify()
            Dim count = (LiquifySteps + 1) * (LiquifySteps + 1)
            If _liquifyX IsNot Nothing AndAlso _liquifyX.Length = count AndAlso
               _liquifyY IsNot Nothing AndAlso _liquifyY.Length = count Then Return
            ResetLiquifyNodes()
        End Sub

        Private Sub ResetLiquifyNodes()
            Dim count = (LiquifySteps + 1) * (LiquifySteps + 1)
            ReDim _liquifyX(count - 1)
            ReDim _liquifyY(count - 1)
            For rowIdx = 0 To LiquifySteps
                For colIdx = 0 To LiquifySteps
                    Dim i = rowIdx * (LiquifySteps + 1) + colIdx
                    _liquifyX(i) = colIdx * 100.0 / LiquifySteps
                    _liquifyY(i) = rowIdx * 100.0 / LiquifySteps
                Next
            Next
            SetLiquifyCells(Nothing)
        End Sub

        ''' <summary>Die verfeinerten Maschen ersetzen (Nothing: keine). Die uebergebenen werden
        ''' mitbenutzt, nicht kopiert; geschrieben wird erst nach einer Kopie.</summary>
        Private Sub SetLiquifyCells(cells As IDictionary(Of Integer, RefinedCell))
            _liquifyCells = If(cells Is Nothing, New Dictionary(Of Integer, RefinedCell)(), New Dictionary(Of Integer, RefinedCell)(cells))
            _liquifySharedCells.Clear()
            _liquifyCellBounds.Clear()
            _liquifyFineNodes = 0
            If _liquifyCells.Count = 0 Then Return
            Dim nodes = LiquifyNodesInterleaved()
            For Each pair In _liquifyCells
                _liquifySharedCells.Add(pair.Key)
                _liquifyFineNodes += (pair.Value.M + 1) * (pair.Value.M + 1)
                UpdateLiquifyCellBounds(pair.Key, nodes)
            Next
        End Sub

        ''' <summary>Die verfeinerten Maschen fuer einen Rueckgaengig-Stand oder das Beiseitelegen:
        ''' dieselben Objekte, ab jetzt von beiden Seiten nur noch gelesen.</summary>
        Private Function ShareLiquifyCells() As Dictionary(Of Integer, RefinedCell)
            For Each key In _liquifyCells.Keys
                _liquifySharedCells.Add(key)
            Next
            Return New Dictionary(Of Integer, RefinedCell)(_liquifyCells)
        End Function

        ''' <summary>Eine Masche zum Schreiben holen; teilt sie ein Rueckgaengig-Stand, erst kopieren.</summary>
        Private Function WritableLiquifyCell(key As Integer) As RefinedCell
            Dim cell = _liquifyCells(key)
            If _liquifySharedCells.Remove(key) Then
                cell = cell.Clone()
                _liquifyCells(key) = cell
            End If
            Return cell
        End Function

        ''' <summary>Traegt eine verfeinerte Masche einen sichtbaren Versatz?</summary>
        Private Function LiquifyCellsMoved() As Boolean
            Return CellsMoved(_liquifyCells)
        End Function

        Private Shared Function CellsMoved(cells As IDictionary(Of Integer, RefinedCell)) As Boolean
            If cells Is Nothing Then Return False
            For Each cell In cells.Values
                For i = 0 To cell.DX.Length - 1
                    If Math.Abs(cell.DX(i)) > 0.0005 OrElse Math.Abs(cell.DY(i)) > 0.0005 Then Return True
                Next
            Next
            Return False
        End Function

        Public ReadOnly Property HasLiquifyChanges As Boolean
            Get
                If _liquifyX Is Nothing OrElse _liquifyY Is Nothing Then Return False
                For rowIdx = 0 To LiquifySteps
                    For colIdx = 0 To LiquifySteps
                        Dim i = rowIdx * (LiquifySteps + 1) + colIdx
                        If i >= _liquifyX.Length Then Return False
                        If Math.Abs(_liquifyX(i) - colIdx * 100.0 / LiquifySteps) > 0.0005 OrElse
                           Math.Abs(_liquifyY(i) - rowIdx * 100.0 / LiquifySteps) > 0.0005 Then Return True
                    Next
                Next
                Return LiquifyCellsMoved()
            End Get
        End Property

        ''' <summary>Das offene Feld als Rezeptwert: das Raster von 128 Maschen samt verfeinerten
        ''' Maschen, in Verzerrraum-Prozent. Die Vorschau zeichnet daraus, "Anwenden" legt es ab.
        ''' <paramref name="decimals"/> rundet wie im Rezept, -1 gar nicht.</summary>
        Friend Function LiquifyFieldAsWarp(Optional decimals As Integer = -1) As ObjectWarp
            PrepareLiquify()
            Dim nodes(_liquifyX.Length * 2 - 1) As Double
            For i = 0 To _liquifyX.Length - 1
                nodes(i * 2) = If(decimals >= 0, Math.Round(_liquifyX(i), decimals), _liquifyX(i))
                nodes(i * 2 + 1) = If(decimals >= 0, Math.Round(_liquifyY(i), decimals), _liquifyY(i))
            Next
            Dim warp = New ObjectWarp With {.Kind = "Gitter", .Columns = LiquifySteps, .Rows = LiquifySteps, .Nodes = nodes}
            RefinedWarpMesh.WriteCells(warp, _liquifyCells, decimals)
            Return warp
        End Function

        ''' <summary>Die Knoten in ANZEIGE-Prozent, in der Form von WarpGridValues: Spalten,
        ''' Zeilen, dann je Knoten x und y. Die Vorschau zeichnet daraus.</summary>
        Private Function LiquifyDisplayValues() As Double()
            PrepareLiquify()
            Dim arr(1 + _liquifyX.Length * 2) As Double
            arr(0) = LiquifySteps
            arr(1) = LiquifySteps
            For i = 0 To _liquifyX.Length - 1
                Dim anzeige = WarpSpaceToDisplay(_liquifyX(i), _liquifyY(i))
                If anzeige.HasValue Then
                    arr(2 + i * 2) = anzeige.Value.X
                    arr(3 + i * 2) = anzeige.Value.Y
                Else
                    arr(2 + i * 2) = Double.NaN
                    arr(3 + i * 2) = Double.NaN
                End If
            Next
            Return arr
        End Function

        ''' <summary>Wie viele Punkte des Anzeigebildes ein Prozent des Verzerrraums ist, je Achse.
        ''' Der Pinsel ist rund auf dem Schirm, der Verzerrraum ist es nicht: ein Prozent der Breite
        ''' ist bei einem Querformat mehr als ein Prozent der Hoehe.</summary>
        Private Function LiquifyPixelsPerPercent() As (X As Double, Y As Double)
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return (0, 0)
            If WarpsTheObject Then
                Dim r = GetSelectedAnnotationDisplayRectPercent()
                If r.Width <= 0 OrElse r.Height <= 0 Then Return (0, 0)
                Return (r.Width / 100.0 * size.Width / 100.0, r.Height / 100.0 * size.Height / 100.0)
            End If
            Return (size.Width / 100.0, size.Height / 100.0)
        End Function

        ' ── Der Tupfer ──────────────────────────────────────────────────────────

        ''' <summary>Ein Tupfer an der Stelle (cx, cy) im Verzerrraum. dx und dy ist die Bewegung
        ''' seit dem letzten Tupfer, ebenfalls im Verzerrraum; nur Schieben braucht sie.
        '''
        ''' Gerechnet wird in Punkten des Anzeigebildes, damit der Pinsel rund ist. Die Profile:
        ''' Schieben, Strudel, Glaetten und Zurueckholen mit einer Glocke (Sigma ein Drittel des
        ''' Radius); Aufblaehen und Zusammenziehen mit t(1 - t)^2, in der Mitte und am Rand null,
        ''' am staerksten bei einem Drittel. Mit einer Glocke bekaeme die Mitte beim Aufblaehen die
        ''' groesste Verschiebung, holte sich nach einigen Tupfern Inhalt vom aeusseren Ring und
        ''' wuerde hohl.</summary>
        Friend Sub ApplyLiquifyDab(cx As Double, cy As Double, dx As Double, dy As Double)
            PrepareLiquify()
            Dim scale = LiquifyPixelsPerPercent()
            If scale.X <= 0 OrElse scale.Y <= 0 Then Return
            Dim radius = _liquifySize / 2.0
            If radius <= 0 Then Return
            Dim k = _liquifyStrength / 100.0
            Dim centerX = cx * scale.X, centerY = cy * scale.Y
            Dim radiusSquared = radius * radius
            Dim twoSigmaSquared = 2.0 * (radius / 3.0) * (radius / 3.0)
            Dim n = LiquifySteps + 1

            ' Ist das Raster fuer diesen Pinsel zu grob, bekommen die Maschen unter ihm ein feines.
            ' Ihre neue Lage wird VOR dem groben Raster gerechnet: Glaetten liest das Feld vor dem
            ' Tupfer, und der Versatz gegenueber der Masche ergibt sich erst, wenn deren Ecken stehen.
            If Not WarpsTheObject Then RefineLiquifyUnder(centerX, centerY, radius, scale)
            Dim fine = DabLiquifyCells(centerX, centerY, dx, dy, radius, k, scale)

            ' Glaetten braucht die Nachbarn VOR dem Tupfer, sonst haengt das Ergebnis an der
            ' Reihenfolge, in der die Knoten durchlaufen werden.
            Dim oldX As Double() = Nothing, oldY As Double() = Nothing
            If _liquifyBrush = "Smooth" Then
                oldX = CType(_liquifyX.Clone(), Double())
                oldY = CType(_liquifyY.Clone(), Double())
            End If

            For rowIdx = 0 To LiquifySteps
                For colIdx = 0 To LiquifySteps
                    Dim i = rowIdx * n + colIdx
                    Dim px = _liquifyX(i) * scale.X, py = _liquifyY(i) * scale.Y
                    Dim ox = px - centerX, oy = py - centerY
                    Dim distanceSquared = ox * ox + oy * oy
                    If distanceSquared >= radiusSquared Then Continue For
                    Dim bell = Math.Exp(-distanceSquared / twoSigmaSquared)
                    Dim nx = px, ny = py
                    Select Case _liquifyBrush
                        Case "Push"
                            Dim w = k * bell
                            nx += dx * scale.X * w
                            ny += dy * scale.Y * w
                        Case "Bloat", "Pucker"
                            Dim distance = Math.Sqrt(distanceSquared)
                            If distance < 0.000001 Then Continue For
                            Dim t = distance / radius
                            ' Auf 1 bei t = 1/3 normiert: (1/3)(2/3)^2 = 4/27.
                            Dim profile = t * (1.0 - t) * (1.0 - t) * 27.0 / 4.0
                            Dim amount = radius * 0.03 * k * profile
                            If _liquifyBrush = "Pucker" Then amount = -amount
                            nx += ox / distance * amount
                            ny += oy / distance * amount
                        Case "TwirlRight", "TwirlLeft"
                            ' Im Bildraum zeigt y nach unten: ein positiver Winkel dreht im
                            ' Uhrzeigersinn.
                            Dim angle = 0.06 * k * bell
                            If _liquifyBrush = "TwirlLeft" Then angle = -angle
                            Dim c = Math.Cos(angle), s = Math.Sin(angle)
                            nx = centerX + ox * c - oy * s
                            ny = centerY + ox * s + oy * c
                        Case "Reconstruct"
                            Dim restX = colIdx * 100.0 / LiquifySteps * scale.X
                            Dim restY = rowIdx * 100.0 / LiquifySteps * scale.Y
                            Dim w = Math.Min(1.0, 0.15 * k * bell)
                            nx += (restX - px) * w
                            ny += (restY - py) * w
                        Case "Smooth"
                            ' Der Versatz des Knotens geht auf den Mittelwert der Versaetze seiner
                            ' vier Nachbarn zu. Am Rand zaehlen nur die vorhandenen.
                            Dim sumX = 0.0, sumY = 0.0, count = 0
                            For Each nb In {(colIdx - 1, rowIdx), (colIdx + 1, rowIdx), (colIdx, rowIdx - 1), (colIdx, rowIdx + 1)}
                                If nb.Item1 < 0 OrElse nb.Item1 > LiquifySteps OrElse nb.Item2 < 0 OrElse nb.Item2 > LiquifySteps Then Continue For
                                Dim j = nb.Item2 * n + nb.Item1
                                sumX += oldX(j) - nb.Item1 * 100.0 / LiquifySteps
                                sumY += oldY(j) - nb.Item2 * 100.0 / LiquifySteps
                                count += 1
                            Next
                            If count = 0 Then Continue For
                            Dim ownX = oldX(i) - colIdx * 100.0 / LiquifySteps
                            Dim ownY = oldY(i) - rowIdx * 100.0 / LiquifySteps
                            Dim w = Math.Min(1.0, 0.3 * k * bell)
                            nx += (sumX / count - ownX) * w * scale.X
                            ny += (sumY / count - ownY) * w * scale.Y
                    End Select
                    _liquifyX(i) = nx / scale.X
                    _liquifyY(i) = ny / scale.Y
                Next
            Next
            PinLiquifyEdges()
            CommitLiquifyCells(fine)
        End Sub

        ' ── Die verfeinerten Maschen ────────────────────────────────────────────

        ''' <summary>Gibt den Maschen unter einem Tupfer ein feines Raster, wenn das grobe fuer
        ''' diesen Radius zu grob ist (siehe <see cref="LiquifyFineSpacingPerRadius"/>). Getroffen
        ''' ist jede Masche, deren jetzige Lage die Scheibe samt einem feinen Schritt beruehrt; so
        ''' liegt jeder Knoten, den der Tupfer bewegt, in einer Masche, die fein genug ist, und keine
        ''' Kante zu einer groeberen Nachbarin schneidet ihm die Wirkung ab. Eine schon verfeinerte
        ''' Masche wird nur feiner, nie groeber; die Teilung verdoppelt sich und bildet das Feld dabei
        ''' exakt ab (die neuen Dreiecke liegen in den alten).</summary>
        Private Sub RefineLiquifyUnder(centerX As Double, centerY As Double, radius As Double,
                                       scale As (X As Double, Y As Double))
            Dim spacing = Math.Max(LiquifyMinFineSpacing, radius * LiquifyFineSpacingPerRadius)
            Dim cellWidth = scale.X * 100.0 / LiquifySteps, cellHeight = scale.Y * 100.0 / LiquifySteps
            Dim m = 1
            Do While m < RefinedWarpMesh.MaxSubdivision AndAlso Math.Max(cellWidth, cellHeight) / m > spacing
                m *= 2
            Loop
            If m < 2 Then Return
            Dim reach = radius + spacing
            Dim n = LiquifySteps + 1
            Dim created As New List(Of Integer)()
            For rowIdx = 0 To LiquifySteps - 1
                For colIdx = 0 To LiquifySteps - 1
                    Dim key = rowIdx * LiquifySteps + colIdx
                    Dim existing As RefinedCell = Nothing
                    Dim refined = _liquifyCells.TryGetValue(key, existing)
                    If refined AndAlso existing.M >= m Then Continue For
                    Dim left, top, right, bottom As Double
                    If refined Then
                        Dim b = _liquifyCellBounds(key)
                        left = b(0) : top = b(1) : right = b(2) : bottom = b(3)
                    Else
                        Dim i00 = rowIdx * n + colIdx, i11 = i00 + n + 1
                        left = Math.Min(Math.Min(_liquifyX(i00), _liquifyX(i00 + 1)), Math.Min(_liquifyX(i11 - 1), _liquifyX(i11)))
                        right = Math.Max(Math.Max(_liquifyX(i00), _liquifyX(i00 + 1)), Math.Max(_liquifyX(i11 - 1), _liquifyX(i11)))
                        top = Math.Min(Math.Min(_liquifyY(i00), _liquifyY(i00 + 1)), Math.Min(_liquifyY(i11 - 1), _liquifyY(i11)))
                        bottom = Math.Max(Math.Max(_liquifyY(i00), _liquifyY(i00 + 1)), Math.Max(_liquifyY(i11 - 1), _liquifyY(i11)))
                    End If
                    Dim gapX = Math.Max(0.0, Math.Max(left * scale.X - centerX, centerX - right * scale.X))
                    Dim gapY = Math.Max(0.0, Math.Max(top * scale.Y - centerY, centerY - bottom * scale.Y))
                    If gapX * gapX + gapY * gapY > reach * reach Then Continue For
                    Dim added = (m + 1) * (m + 1) - If(refined, (existing.M + 1) * (existing.M + 1), 0)
                    If _liquifyFineNodes + added > LiquifyFineNodeBudget Then Continue For
                    Dim count = (m + 1) * (m + 1)
                    Dim cell = If(refined, UpsampleLiquifyCell(existing, m),
                                  New RefinedCell With {.M = m, .DX = New Double(count - 1) {}, .DY = New Double(count - 1) {}})
                    _liquifyCells(key) = cell
                    _liquifySharedCells.Remove(key)
                    _liquifyFineNodes += added
                    created.Add(key)
                Next
            Next
            If created.Count = 0 Then Return
            Dim nodes = LiquifyNodesInterleaved()
            Dim changed = RefinedWarpMesh.ResolveEdges(LiquifySteps, LiquifySteps, _liquifyCells, created, AddressOf WritableLiquifyCell)
            For Each key In created
                UpdateLiquifyCellBounds(key, nodes)
            Next
            For Each key In changed
                UpdateLiquifyCellBounds(key, nodes)
            Next
        End Sub

        ''' <summary>Dieselbe Masche mit der Teilung <paramref name="m"/> (ein Vielfaches der alten,
        ''' beides Zweierpotenzen): der Versatz an den neuen Knoten ueber die Dreiecke des alten feinen
        ''' Rasters. Die neuen Dreiecke liegen ganz in den alten, das Feld bleibt also, wie es war.</summary>
        Private Shared Function UpsampleLiquifyCell(cell As RefinedCell, m As Integer) As RefinedCell
            Dim count = (m + 1) * (m + 1)
            Dim result As New RefinedCell With {.M = m, .DX = New Double(count - 1) {}, .DY = New Double(count - 1) {}}
            Dim old = cell.M
            Dim ratio = m \ old
            For j = 0 To m
                Dim fj = Math.Min(old - 1, j \ ratio)
                Dim tv = (j - fj * ratio) / CDbl(ratio)
                For i = 0 To m
                    Dim fi = Math.Min(old - 1, i \ ratio)
                    Dim tu = (i - fi * ratio) / CDbl(ratio)
                    Dim a = fj * (old + 1) + fi, b = a + 1, c = a + old + 1, d = c + 1
                    Dim k = j * (m + 1) + i
                    RefinedWarpMesh.InterpolateCell(cell.DX(a), cell.DY(a), cell.DX(b), cell.DY(b),
                                                    cell.DX(c), cell.DY(c), cell.DX(d), cell.DY(d),
                                                    tu, tv, result.DX(k), result.DY(k))
                Next
            Next
            Return result
        End Function

        ''' <summary>Die jetzige Lage der feinen Knoten einer Masche, in Verzerrraum-Prozent.</summary>
        Private Function LiquifyCellPositions(key As Integer, cell As RefinedCell, nodes As Double()) As (X As Double(), Y As Double())
            Dim count = (cell.M + 1) * (cell.M + 1)
            Dim x(count - 1) As Double, y(count - 1) As Double
            RefinedWarpMesh.BaseNodes(LiquifySteps, nodes, key, cell.M, x, y)
            For i = 0 To count - 1
                x(i) += cell.DX(i)
                y(i) += cell.DY(i)
            Next
            Return (x, y)
        End Function

        ''' <summary>Die Knoten des groben Rasters in der Form des Rezepts (je Knoten x, y). Nur fuer
        ''' die Rechnung an einzelnen Maschen; die Haelfte reichte, aber eine zweite Formel fuer die
        ''' Masche waere eine zweite Gelegenheit, dass Editor und Renderer auseinanderlaufen.</summary>
        Private Function LiquifyNodesInterleaved() As Double()
            If _liquifyInterleaved Is Nothing OrElse _liquifyInterleaved.Length <> _liquifyX.Length * 2 Then
                ReDim _liquifyInterleaved(_liquifyX.Length * 2 - 1)
            End If
            For i = 0 To _liquifyX.Length - 1
                _liquifyInterleaved(i * 2) = _liquifyX(i)
                _liquifyInterleaved(i * 2 + 1) = _liquifyY(i)
            Next
            Return _liquifyInterleaved
        End Function

        Private _liquifyInterleaved As Double()

        Private Sub UpdateLiquifyCellBounds(key As Integer, nodes As Double())
            Dim cell As RefinedCell = Nothing
            If Not _liquifyCells.TryGetValue(key, cell) Then
                _liquifyCellBounds.Remove(key)
                Return
            End If
            Dim p = LiquifyCellPositions(key, cell, nodes)
            _liquifyCellBounds(key) = {p.X.Min(), p.Y.Min(), p.X.Max(), p.Y.Max()}
        End Sub

        ''' <summary>Was ein Tupfer an den feinen Knoten bewegt: je getroffene Masche die neue Lage
        ''' aller ihrer Knoten in Verzerrraum-Prozent. Dieselben Profile wie am groben Raster (siehe
        ''' <see cref="ApplyLiquifyDab"/>); Glaetten mittelt ueber die vier Nachbarn im Abstand der
        ''' feinen Knoten und liest sie aus dem Feld vor dem Tupfer, auch ueber die Masche hinaus.</summary>
        Private Function DabLiquifyCells(centerX As Double, centerY As Double, dx As Double, dy As Double,
                                         radius As Double, k As Double,
                                         scale As (X As Double, Y As Double)) As List(Of (Key As Integer, X As Double(), Y As Double()))
            Dim result As New List(Of (Key As Integer, X As Double(), Y As Double()))()
            If _liquifyCells.Count = 0 Then Return result
            Dim radiusSquared = radius * radius
            Dim twoSigmaSquared = 2.0 * (radius / 3.0) * (radius / 3.0)
            Dim fieldBefore As RefinedWarpMesh = Nothing
            Dim nodes = LiquifyNodesInterleaved()
            For Each pair In _liquifyCells
                Dim b = _liquifyCellBounds(pair.Key)
                Dim gapX = Math.Max(0.0, Math.Max(b(0) * scale.X - centerX, centerX - b(2) * scale.X))
                Dim gapY = Math.Max(0.0, Math.Max(b(1) * scale.Y - centerY, centerY - b(3) * scale.Y))
                If gapX * gapX + gapY * gapY >= radiusSquared Then Continue For
                Dim cell = pair.Value
                Dim m = cell.M
                Dim p = LiquifyCellPositions(pair.Key, cell, nodes)
                Dim col = pair.Key Mod LiquifySteps, row = pair.Key \ LiquifySteps
                Dim fineStep = 100.0 / (LiquifySteps * m)
                Dim newX = CType(p.X.Clone(), Double()), newY = CType(p.Y.Clone(), Double())
                For j = 0 To m
                    For i = 0 To m
                        Dim idx = j * (m + 1) + i
                        Dim px = p.X(idx) * scale.X, py = p.Y(idx) * scale.Y
                        Dim ox = px - centerX, oy = py - centerY
                        Dim distanceSquared = ox * ox + oy * oy
                        If distanceSquared >= radiusSquared Then Continue For
                        Dim bell = Math.Exp(-distanceSquared / twoSigmaSquared)
                        Dim restX = (col * m + i) * 100.0 / (LiquifySteps * m)
                        Dim restY = (row * m + j) * 100.0 / (LiquifySteps * m)
                        Dim nx = px, ny = py
                        Select Case _liquifyBrush
                            Case "Push"
                                Dim w = k * bell
                                nx += dx * scale.X * w
                                ny += dy * scale.Y * w
                            Case "Bloat", "Pucker"
                                Dim distance = Math.Sqrt(distanceSquared)
                                If distance < 0.000001 Then Continue For
                                Dim t = distance / radius
                                Dim profile = t * (1.0 - t) * (1.0 - t) * 27.0 / 4.0
                                Dim amount = radius * 0.03 * k * profile
                                If _liquifyBrush = "Pucker" Then amount = -amount
                                nx += ox / distance * amount
                                ny += oy / distance * amount
                            Case "TwirlRight", "TwirlLeft"
                                Dim angle = 0.06 * k * bell
                                If _liquifyBrush = "TwirlLeft" Then angle = -angle
                                Dim c = Math.Cos(angle), s = Math.Sin(angle)
                                nx = centerX + ox * c - oy * s
                                ny = centerY + ox * s + oy * c
                            Case "Reconstruct"
                                Dim w = Math.Min(1.0, 0.15 * k * bell)
                                nx += (restX * scale.X - px) * w
                                ny += (restY * scale.Y - py) * w
                            Case "Smooth"
                                If fieldBefore Is Nothing Then fieldBefore = RefinedWarpMesh.TryGet(LiquifyFieldAsWarp())
                                Dim sumX = 0.0, sumY = 0.0, count = 0
                                For Each nb In {(restX - fineStep, restY), (restX + fineStep, restY), (restX, restY - fineStep), (restX, restY + fineStep)}
                                    If nb.Item1 < -0.000001 OrElse nb.Item1 > 100.000001 OrElse nb.Item2 < -0.000001 OrElse nb.Item2 > 100.000001 Then Continue For
                                    Dim at = If(fieldBefore Is Nothing,
                                                ImageGeometryMapper.MeshPoint(nodes, LiquifySteps, LiquifySteps, nb.Item1, nb.Item2, 100.0, 100.0),
                                                fieldBefore.Forward(nb.Item1, nb.Item2, 100.0, 100.0))
                                    sumX += at.X - nb.Item1
                                    sumY += at.Y - nb.Item2
                                    count += 1
                                Next
                                If count = 0 Then Continue For
                                Dim w = Math.Min(1.0, 0.3 * k * bell)
                                nx += (sumX / count - (p.X(idx) - restX)) * w * scale.X
                                ny += (sumY / count - (p.Y(idx) - restY)) * w * scale.Y
                        End Select
                        newX(idx) = nx / scale.X
                        newY(idx) = ny / scale.Y
                    Next
                Next
                result.Add((pair.Key, newX, newY))
            Next
            Return result
        End Function

        ''' <summary>Uebernimmt, was <see cref="DabLiquifyCells"/> gerechnet hat, nachdem das grobe
        ''' Raster steht: der Versatz ist die neue Lage minus die Masche mit ihren NEUEN Ecken. Danach
        ''' bleiben die Knoten am Bildrand auf ihrer Kante, und die Kanten werden lueckenlos.</summary>
        Private Sub CommitLiquifyCells(fine As List(Of (Key As Integer, X As Double(), Y As Double())))
            If fine Is Nothing OrElse fine.Count = 0 Then Return
            Dim nodes = LiquifyNodesInterleaved()
            Dim keys As New List(Of Integer)()
            For Each entry In fine
                Dim cell = WritableLiquifyCell(entry.Key)
                Dim m = cell.M
                Dim count = (m + 1) * (m + 1)
                Dim baseX(count - 1) As Double, baseY(count - 1) As Double
                RefinedWarpMesh.BaseNodes(LiquifySteps, nodes, entry.Key, m, baseX, baseY)
                Dim col = entry.Key Mod LiquifySteps, row = entry.Key \ LiquifySteps
                For j = 0 To m
                    For i = 0 To m
                        Dim idx = j * (m + 1) + i
                        Dim x = entry.X(idx), y = entry.Y(idx)
                        ' Wie PinLiquifyEdges: am Bildrand bleibt der Knoten auf seiner Kante.
                        If (row = 0 AndAlso j = 0) OrElse (row = LiquifySteps - 1 AndAlso j = m) Then
                            y = baseY(idx)
                            x = Math.Max(0.0, Math.Min(100.0, x))
                        End If
                        If (col = 0 AndAlso i = 0) OrElse (col = LiquifySteps - 1 AndAlso i = m) Then
                            x = baseX(idx)
                            y = Math.Max(0.0, Math.Min(100.0, y))
                        End If
                        cell.DX(idx) = x - baseX(idx)
                        cell.DY(idx) = y - baseY(idx)
                    Next
                Next
                keys.Add(entry.Key)
            Next
            Dim changed = RefinedWarpMesh.ResolveEdges(LiquifySteps, LiquifySteps, _liquifyCells, keys, AddressOf WritableLiquifyCell)
            For Each key In keys
                UpdateLiquifyCellBounds(key, nodes)
            Next
            For Each key In changed
                UpdateLiquifyCellBounds(key, nodes)
            Next
        End Sub

        ''' <summary>Randknoten bleiben auf ihrer Kante und laufen nur an ihr entlang. Sonst zoege
        ''' ein Zug nahe dem Rand das Bild von der Kante weg, und dort waere es danach durchsichtig.</summary>
        Private Sub PinLiquifyEdges()
            Dim n = LiquifySteps + 1
            For k = 0 To LiquifySteps
                _liquifyX(k) = Math.Max(0.0, Math.Min(100.0, _liquifyX(k)))
                _liquifyY(k) = 0
                Dim bottom = LiquifySteps * n + k
                _liquifyX(bottom) = Math.Max(0.0, Math.Min(100.0, _liquifyX(bottom)))
                _liquifyY(bottom) = 100
                Dim left = k * n
                _liquifyX(left) = 0
                _liquifyY(left) = Math.Max(0.0, Math.Min(100.0, _liquifyY(left)))
                Dim right = k * n + LiquifySteps
                _liquifyX(right) = 100
                _liquifyY(right) = Math.Max(0.0, Math.Min(100.0, _liquifyY(right)))
            Next
        End Sub

        ' ── Der Zug ─────────────────────────────────────────────────────────────

        ''' <summary>Ein Zug beginnt. Die Lage kommt in ANZEIGE-Prozent, wie bei den anderen Arten.
        ''' Schieben wirkt erst mit der Bewegung, die anderen Pinsel sofort und weiter, solange die
        ''' Taste gehalten wird.</summary>
        Public Function BeginLiquifyStroke(xPercent As Double, yPercent As Double) As Boolean
            If Not IsWarpLiquify OrElse Not HasDocument Then Return False
            Dim p = DisplayToWarpSpace(xPercent, yPercent)
            If Not p.HasValue Then Return False
            PrepareLiquify()
            PushUndo(CombineHistoryLabel("Verzerren", "Verflüssigen"))
            _liquifyStroking = True
            _liquifyLastX = p.Value.X
            _liquifyLastY = p.Value.Y
            If Not WarpsTheObject AndAlso _gridPreviewBase Is Nothing Then
                PrepareWarpPreview(LiquifySteps, LiquifySteps, AddressOf GridPointToDisplay)
            End If
            If _liquifyBrush <> "Push" Then
                ApplyLiquifyDab(_liquifyLastX, _liquifyLastY, 0, 0)
                AfterLiquifyChange()
                StartLiquifyTimer()
            End If
            Return True
        End Function

        ''' <summary>Der Zeiger bewegt sich. Weite Spruenge werden in Schritte von hoechstens einem
        ''' Viertel des Radius geteilt: ein schneller Zug soll dieselbe Spur hinterlassen wie ein
        ''' langsamer, und ein einzelner grosser Schub faltete das Raster.</summary>
        Public Sub UpdateLiquifyStroke(xPercent As Double, yPercent As Double)
            If Not _liquifyStroking Then Return
            Dim p = DisplayToWarpSpace(xPercent, yPercent)
            If Not p.HasValue Then Return
            Dim scale = LiquifyPixelsPerPercent()
            If scale.X <= 0 OrElse scale.Y <= 0 Then Return
            Dim tx = CDbl(p.Value.X), ty = CDbl(p.Value.Y)
            Dim moveX = (tx - _liquifyLastX) * scale.X, moveY = (ty - _liquifyLastY) * scale.Y
            Dim distance = Math.Sqrt(moveX * moveX + moveY * moveY)
            If distance < 0.5 Then Return
            Dim stepLength = Math.Max(1.0, _liquifySize / 8.0)
            Dim steps = Math.Max(1, CInt(Math.Ceiling(distance / stepLength)))
            Dim stepX = (tx - _liquifyLastX) / steps, stepY = (ty - _liquifyLastY) / steps
            For s = 1 To steps
                Dim fromX = _liquifyLastX + stepX * (s - 1), fromY = _liquifyLastY + stepY * (s - 1)
                If _liquifyBrush = "Push" Then
                    ApplyLiquifyDab(fromX, fromY, stepX, stepY)
                Else
                    ApplyLiquifyDab(fromX + stepX, fromY + stepY, 0, 0)
                End If
            Next
            _liquifyLastX = tx
            _liquifyLastY = ty
            AfterLiquifyChange()
        End Sub

        ''' <summary>Dieselbe Bewegung mit allen Zeigerpunkten eines Ereignisses. Die Tupfer verteilen
        ''' sich gleichmaessig auf den ganzen Weg; je Punkt einen zu setzen liesse Strudel und
        ''' Aufblaehen mit einer schnelleren Maus staerker wirken.</summary>
        Public Sub UpdateLiquifyStroke(points As IReadOnlyList(Of Avalonia.Point))
            If Not _liquifyStroking OrElse points Is Nothing OrElse points.Count = 0 Then Return
            If points.Count = 1 Then
                UpdateLiquifyStroke(points(0).X, points(0).Y)
                Return
            End If
            Dim path As New List(Of Avalonia.Point)(points.Count)
            For Each point In points
                Dim p = DisplayToWarpSpace(point.X, point.Y)
                If p.HasValue Then path.Add(New Avalonia.Point(p.Value.X, p.Value.Y))
            Next
            If path.Count = 0 Then Return
            Dim scale = LiquifyPixelsPerPercent()
            If scale.X <= 0 OrElse scale.Y <= 0 Then Return
            Dim previous = New Avalonia.Point(_liquifyLastX, _liquifyLastY)
            Dim distance = StrokeSampling.PathLength(previous, path, scale.X, scale.Y)
            If distance < 0.5 Then Return
            Dim stepLength = Math.Max(1.0, _liquifySize / 8.0)
            Dim steps = Math.Max(1, CInt(Math.Ceiling(distance / stepLength)))
            For Each target In StrokeSampling.Resample(previous, path, scale.X, scale.Y, steps)
                If _liquifyBrush = "Push" Then
                    ApplyLiquifyDab(previous.X, previous.Y, target.X - previous.X, target.Y - previous.Y)
                Else
                    ApplyLiquifyDab(target.X, target.Y, 0, 0)
                End If
                previous = target
            Next
            _liquifyLastX = previous.X
            _liquifyLastY = previous.Y
            AfterLiquifyChange()
        End Sub

        Public Sub EndLiquifyStroke()
            If Not _liquifyStroking Then Return
            _liquifyStroking = False
            StopLiquifyTimer()
            If WarpsTheObject Then
                WriteObjectLiquify()
                RefreshPreviewImmediately()
            End If
            ' Am Bild BLEIBT die Vorschau stehen, wie beim Gitter: sie zeigt, was "Anwenden"
            ' uebernaehme.
        End Sub

        Private Sub StartLiquifyTimer()
            If _liquifyTimer Is Nothing Then
                _liquifyTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(40)}
                AddHandler _liquifyTimer.Tick, Sub(s, e)
                                                   If Not _liquifyStroking OrElse _liquifyBrush = "Push" Then
                                                       StopLiquifyTimer()
                                                       Return
                                                   End If
                                                   ApplyLiquifyDab(_liquifyLastX, _liquifyLastY, 0, 0)
                                                   AfterLiquifyChange()
                                               End Sub
            End If
            _liquifyTimer.Start()
        End Sub

        Private Sub StopLiquifyTimer()
            _liquifyTimer?.Stop()
        End Sub

        Private Sub AfterLiquifyChange()
            Me.RaisePropertyChanged(NameOf(HasLiquifyChanges))
            If WarpsTheObject Then
                WriteObjectLiquify()
                SchedulePreviewUpdate()
            Else
                QueueWarpPreview(Sub()
                                     If EnsureWarpPreviewBase("Liquify") Then PrepareWarpPreview(LiquifySteps, LiquifySteps, AddressOf GridPointToDisplay)
                                     RefreshLiquifyPreview()
                                 End Sub)
            End If
        End Sub

        ''' <summary>Die Vorschau am Bild. Mit verfeinerten Maschen zeichnet sie dasselbe Netz, das
        ''' "Anwenden" ins Rezept legt; ohne sie wie Gitter und Verformen.</summary>
        Private Sub RefreshLiquifyPreview()
            Dim refined As RefinedWarpMesh = Nothing
            If _liquifyCells.Count > 0 AndAlso Not WarpsTheObject Then refined = RefinedWarpMesh.TryGet(LiquifyFieldAsWarp())
            RefreshWarpPreview(LiquifySteps, LiquifySteps, LiquifyDisplayValues(), "Liquify", refined)
        End Sub

        ' ── Zuruecksetzen und Uebernehmen ───────────────────────────────────────

        Public Sub ResetLiquify()
            If Not HasLiquifyChanges Then Return
            CaptureUndoState("Verzerren")
            StopLiquifyTimer()
            _liquifyStroking = False
            DisposeGridPreview()
            ResetLiquifyNodes()
            Me.RaisePropertyChanged(NameOf(HasLiquifyChanges))
            If WarpsTheObject Then
                WriteObjectLiquify()
                RefreshPreviewImmediately()
            End If
        End Sub

        ''' <summary>Ins Rezept uebernehmen: derselbe Weg wie Gitter und Verformen, nur mit dem
        ''' feineren Raster dieser Art. Am Objekt gibt es nichts zu uebernehmen, dort steht die
        ''' Verzerrung schon laufend.</summary>
        Public Sub ApplyLiquifyWarp()
            If WarpsTheObject Then Return
            If Not HasLiquifyChanges Then Return
            ' Mit verfeinerten Maschen kommen sie an den Rezeptschritt; ohne bleibt es der Weg, den
            ' jedes Verfluessigen vor ihnen nahm.
            Dim refinedWarp As ObjectWarp = Nothing
            If _liquifyCells.Count > 0 Then
                refinedWarp = LiquifyFieldAsWarp(LiquifyDecimals)
                If RefinedWarpMesh.TryGet(refinedWarp) Is Nothing Then refinedWarp = Nothing
            End If
            ApplyNodeWarp(LiquifySteps, LiquifySteps,
                          CType(_liquifyX.Clone(), Double()), CType(_liquifyY.Clone(), Double()),
                          afterApply:=Sub()
                              DisposeGridPreview()
                              ResetLiquifyNodes()
                              Me.RaisePropertyChanged(NameOf(HasLiquifyChanges))
                          End Sub,
                          meshSteps:=LiquifySteps, decimals:=LiquifyDecimals,
                          refinedWarp:=refinedWarp)
        End Sub

        ' ── Am markierten Objekt ────────────────────────────────────────────────

        ''' <summary>Das Feld als eigene Verzerrung des Objekts, wie beim Gitter: im Verzerrraum
        ''' des Objekts sind die Zahlen schon Objektprozent.</summary>
        Private Sub WriteObjectLiquify()
            Dim a = CurrentObject()
            If a Is Nothing Then Return
            PrepareLiquify()
            If Not HasLiquifyChanges Then
                a.OwnWarp = Nothing
            Else
                Dim node(_liquifyX.Length * 2 - 1) As Double
                For i = 0 To _liquifyX.Length - 1
                    node(i * 2) = Math.Round(_liquifyX(i), LiquifyDecimals)
                    node(i * 2 + 1) = Math.Round(_liquifyY(i), LiquifyDecimals)
                Next
                a.OwnWarp = New ObjectWarp With {
                    .Kind = "Gitter", .Columns = LiquifySteps, .Rows = LiquifySteps, .Nodes = node}
            End If
            RaiseObjectWarpChanged()
        End Sub

        ''' <summary>Beim Wechsel ins Objekt: das Feld aus dessen eigener Verzerrung holen. Traegt
        ''' es schon eine andere (Gitter, Linien, Verformen), wird sie auf das feine Raster
        ''' ausgewertet, und der erste Zug setzt darauf auf, statt sie zu ersetzen.</summary>
        Private Sub LoadLiquifyFromObject()
            ResetLiquifyNodes()
            Dim v = CurrentObject()?.OwnWarp
            If v Is Nothing OrElse v.IsEmpty Then Return
            Dim mapping As Func(Of Double, Double, (X As Double, Y As Double))
            Select Case v.Kind
                Case "Gitter"
                    mapping = Function(px, py) ExistingWarp(v, px, py)
                Case "Linien"
                    mapping = Function(px, py)
                                  Dim p = ImageGeometryMapper.LinePoint(px, py, v.LineTarget, v.LineSource)
                                  Return (CDbl(p.X), CDbl(p.Y))
                              End Function
                Case Else
                    ' Die Perspektive bleibt, wie sie ist: das Feld beginnt gerade und ersetzt sie
                    ' beim ersten Zug, wie es Gitter und Linien auch tun.
                    Return
            End Select
            For i = 0 To _liquifyX.Length - 1
                Dim m = mapping(_liquifyX(i), _liquifyY(i))
                _liquifyX(i) = m.X
                _liquifyY(i) = m.Y
            Next
        End Sub

        ''' <summary>Den Bildstand beiseite legen, bevor der Raum zu einem Objekt wechselt.</summary>
        Private Sub StashImageLiquify()
            PrepareLiquify()
            _liquifyImageX = CType(_liquifyX.Clone(), Double())
            _liquifyImageY = CType(_liquifyY.Clone(), Double())
            _liquifyImageCells = ShareLiquifyCells()
        End Sub

        ''' <summary>Den Bildstand zurueckholen, sobald wieder das Bild gemeint ist.</summary>
        Private Sub RestoreImageLiquify()
            Dim count = (LiquifySteps + 1) * (LiquifySteps + 1)
            If _liquifyImageX IsNot Nothing AndAlso _liquifyImageX.Length = count Then
                _liquifyX = CType(_liquifyImageX.Clone(), Double())
                _liquifyY = CType(_liquifyImageY.Clone(), Double())
                SetLiquifyCells(_liquifyImageCells)
            Else
                ResetLiquifyNodes()
            End If
        End Sub

    End Class

End Namespace
