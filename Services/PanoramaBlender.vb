Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Rechnet die Aufnahmen in voller Aufloesung auf die Leinwand und ueberblendet sie in Baendern (Burt und
    ''' Adelson 1983): feine Zeichnung wechselt an der Naht hart, grobe Helligkeit ueber viele Punkte.
    ''' Gemischt wird in Werten mit Gamma 2,2 wie beim Fokusstapel, sonst faerbten Lichter weit in die Umgebung.
    '''
    ''' SPEICHER: je Aufnahme nur das Rechteck um ihren Teil der Leinwand, und nur eine Aufnahme zugleich. Die
    ''' Summen ueber die ganze Leinwand kosten rund 21 Byte je Punkt; reicht das nicht, laeuft alles in
    ''' senkrechten Streifen, jeder mit so viel Rand, dass kein Punkt den Schnitt spuert. Das Bild ist mit
    ''' jeder Zahl von Streifen und Faeden bitgleich.
    '''
    ''' RAND EINER AUFNAHME: ausserhalb steht ihr naechster Randpunkt, damit die groben Baender dort keinen
    ''' dunklen Saum bekommen. Wo keine Aufnahme hinreicht, zaehlt niemand, und die Summen teilen sich durch ihr
    ''' Gewicht.
    '''
    ''' VOLLER KREIS: links und rechts der Leinwand steht als Rand die andere Seite; Umfang und Stufen gehen auf
    ''' (<see cref="PanoramaProjection.CircleStep"/>), der Schnitt faellt deshalb nicht auf.
    ''' </summary>
    Friend NotInheritable Class PanoramaBlender

        Private Const MaxLevels As Integer = 8
        Private Const MinLevels As Integer = 3
        ''' <summary>So viele groebste Punkte Rand: Reichweite der Gewichte (2) plus die der Baender (4).</summary>
        Private Const PaddingSteps As Integer = 6
        ''' <summary>Diagonale einer Aufnahme auf der Leinwand durch die Zahl der Punkte der groebsten Stufe.</summary>
        Private Const DiagonalShare As Double = 56.0
        Private Const InverseGamma As Double = 1.0 / FocusStackImageInput.EncodingGamma
        ''' <summary>Ab hier laeuft ein Faktor unter 1 auf 1 zu, am Anschlag ganz: ausgefressene Lichter blieben
        ''' sonst grau stehen.</summary>
        Private Const ClipStart As Single = 0.9F
        ''' <summary>Schmaler wird kein Streifen.</summary>
        Private Const SmallestStrip As Integer = 1024
        ''' <summary>Byte je Punkt: Summen aller Stufen (drei Kanaele und Gewicht), Ergebnis, Pyramide einer
        ''' Aufnahme samt Maske und Zwischenzeilen.</summary>
        Friend Const SumBytes As Double = 21.4
        Friend Const ResultBytes As Double = 12.0
        Friend Const RegionBytes As Double = 28.0
        Friend Const MemoryReserve As Double = 1.2

        Private ReadOnly _projection As PanoramaProjection
        Private ReadOnly _periodic As Boolean
        Private ReadOnly _cameras As IReadOnlyList(Of PanoramaCamera)
        Private ReadOnly _lenses As IReadOnlyList(Of PanoramaLens)
        ''' <summary>Je Aufnahme und Kanal der Faktor.</summary>
        Private ReadOnly _gains As Double()()
        Private ReadOnly _map As PanoramaSeamMap
        Private ReadOnly _parallel As ParallelOptions
        Private ReadOnly _width As Integer
        Private ReadOnly _height As Integer
        Private ReadOnly _levels As Integer
        ''' <summary>Leinwandpunkte je Punkt der groebsten Stufe; alle Rechtecke beginnen an Vielfachen davon.</summary>
        Private ReadOnly _step As Integer
        Private ReadOnly _padding As Integer
        ''' <summary>Je Aufnahme das Rechteck ihrer Zellen in Leinwandpunkten, zusammenhaengend ueber den Schnitt
        ''' hinweg; Nothing ohne Zellen.</summary>
        Private ReadOnly _areas As Area()

        Private NotInheritable Class Area
            Public Left As Integer
            Public Top As Integer
            ''' <summary>Hinter dem letzten Punkt.</summary>
            Public Right As Integer
            Public Bottom As Integer
            ''' <summary>Umlauf eines vollen Kreises, zu dem das Rechteck gehoert; 0 sonst.</summary>
            Public Turn As Integer
        End Class

        ''' <summary>1 je Leinwandpunkt, den eine Aufnahme zeigt.</summary>
        Public ReadOnly Property Covered As Byte()

        Public Sub New(projection As PanoramaProjection, cells As PanoramaCells, map As PanoramaSeamMap, periodic As Boolean,
                       cameras As IReadOnlyList(Of PanoramaCamera), lenses As IReadOnlyList(Of PanoramaLens), gains As Double()(),
                       parallel As ParallelOptions)
            _projection = projection
            _periodic = periodic
            _cameras = cameras
            _lenses = lenses
            _gains = gains
            _map = map
            _parallel = parallel
            _width = projection.CanvasWidth
            _height = projection.CanvasHeight
            Dim diagonal = Math.Sqrt(CDbl(cameras(0).Width) * cameras(0).Width + CDbl(cameras(0).Height) * cameras(0).Height) * projection.RelativeScale
            _levels = Math.Max(MinLevels, Math.Min(MaxLevels, CInt(Math.Round(Math.Log2(diagonal / DiagonalShare))) + 1))
            _step = 1 << (_levels - 1)
            _padding = PaddingSteps * _step
            _areas = Enumerable.Range(0, cameras.Count).Select(Function(i) AreaOf(cells, i)).ToArray()
            Covered = New Byte(CInt(CLng(_width) * _height) - 1) {}
        End Sub

        Private Function AreaOf(cells As PanoramaCells, index As Integer) As Area
            Dim layer = cells.Layers(index)
            Dim left = Integer.MaxValue, right = -1, top = Integer.MaxValue, bottom = -1
            For y = 0 To layer.Height - 1
                For x = 0 To layer.Width - 1
                    If _map.Labels((layer.Top + y) * cells.Width + cells.CanvasColumn(layer, x)) <> index Then Continue For
                    left = Math.Min(left, x) : right = Math.Max(right, x)
                    top = Math.Min(top, y) : bottom = Math.Max(bottom, y)
                Next
            Next
            ' Am aeusseren Rand reicht eine Aufnahme weiter als ihre Zellen (Owner), hoechstens bis zu ihrem
            ' eigenen Rechteck.
            Dim box = _projection.FrameBounds(_cameras(index))
            Dim margin = 4 * _map.Cell
            If right < 0 Then Return Nothing
            Return New Area With {
                .Left = Math.Max(CInt(Math.Floor(box.Left)), (layer.Left + left) * _map.Cell - margin),
                .Right = Math.Min(CInt(Math.Ceiling(box.Right)) + 1, (layer.Left + right + 1) * _map.Cell + margin),
                .Top = Math.Max(0, (layer.Top + top) * _map.Cell - margin),
                .Bottom = Math.Min(_height, (layer.Top + bottom + 1) * _map.Cell + margin)}
        End Function

        ''' <summary>Die kleinste Zahl von Streifen, mit der der Lauf in <paramref name="available"/> Byte passt;
        ''' 1, wenn der freie Speicher nicht bekannt ist, 0, wenn es auch schmal nicht reicht.</summary>
        Public Function StripsFor(available As Long) As Integer
            If available <= 0 Then Return 1
            Dim frame = CDbl(_cameras(0).Width) * _cameras(0).Height
            Dim most = Math.Max(1, _width \ SmallestStrip)
            For strips = 1 To most
                Dim tile = Math.Min(If(_periodic, Double.MaxValue, _width), _width / CDbl(strips) + 2.0 * _padding)
                Dim region = 0.0
                For Each area In _areas.Where(Function(a) a IsNot Nothing)
                    region = Math.Max(region, Math.Min(tile, area.Right - area.Left + 2.0 * _padding) * Math.Min(_height, area.Bottom - area.Top + 2.0 * _padding))
                Next
                Dim sums = tile * _height * SumBytes
                Dim reading = Math.Max(PanoramaMemory.ReadBytes * frame, ResultBytes * frame + RegionBytes * region)
                Dim result = ResultBytes * _width * _height
                Dim needed = If(strips = 1, Math.Max(sums + reading, sums + result), sums + reading + result)
                If needed * MemoryReserve <= available Then Return strips
            Next
            Return 0
        End Function

        ''' <summary>Mischt alle Aufnahmen. Nothing, wenn sich eine nicht wie beim ersten Mal lesen laesst; eine
        ''' OutOfMemoryException, wenn der Speicher dazu fehlt.</summary>
        ''' <param name="load">Liest die Aufnahme an einer Stelle der Gruppe voll. Der Mischer behaelt sie nicht.</param>
        ''' <param name="progress">Fertige und alle Aufnahmen, ueber alle Streifen.</param>
        Public Function Run(load As Func(Of Integer, LinearDngImage), strips As Integer, progress As Action(Of Integer, Integer)) As Single()
            Dim total = CInt(CLng(_width) * _height * 3)
            Dim result As Single() = If(strips > 1, New Single(total - 1) {}, Nothing)
            Dim work As New List(Of (Start As Integer, Finish As Integer, Regions As List(Of (Index As Integer, Place As Area))))()
            For strip = 0 To strips - 1
                Dim start = AlignDown(CInt(CLng(_width) * strip \ strips)), finish = If(strip = strips - 1, _width, AlignDown(CInt(CLng(_width) * (strip + 1) \ strips)))
                If finish > start Then work.Add((start, finish, RegionsFor(start, finish)))
            Next
            Dim steps = work.Sum(Function(w) w.Regions.Select(Function(r) r.Index).Distinct().Count())
            Dim done = 0
            For Each part In work
                Dim tileLeft = part.Start - _padding, tileRight = part.Finish + _padding
                If Not _periodic Then
                    tileLeft = Math.Max(0, tileLeft)
                    tileRight = Math.Min(_width, tileRight)
                End If
                Dim tileWidth = tileRight - tileLeft
                Dim owners = OwnersOf(tileLeft, tileWidth)
                Dim sums As New List(Of PyramidLevel)(), weights As New List(Of PyramidLevel)()
                Dim w = tileWidth, h = _height
                For level = 1 To _levels
                    sums.Add(PyramidLevel.Create(w, h, 3))
                    weights.Add(PyramidLevel.Create(w, h, 1))
                    w = (w + 1) \ 2
                    h = (h + 1) \ 2
                Next
                For Each group In part.Regions.GroupBy(Function(r) r.Index)
                    _parallel.CancellationToken.ThrowIfCancellationRequested()
                    PanoramaMemory.RequireForReading(_cameras(group.Key).Width, _cameras(group.Key).Height)
                    Dim image = load(group.Key)
                    If Not Fits(image, _cameras(group.Key)) Then Return Nothing
                    RebuildHighlights(image)
                    For Each region In group
                        Dim warped = Warp(image, group.Key, region.Place)
                        ' Beim letzten Rechteck einer Aufnahme wird sie frei, bevor ihre Pyramide entsteht. Die Felder
                        ' werden hier und in AddRegion ausdruecklich geleert: ein Verweis in einer langen Schleife
                        ' hielte sie sonst bis zur naechsten Aufnahme fest, rund ein Gigabyte.
                        If region.Equals(group.Last()) Then image.Pixels = Nothing
                        AddRegion(sums, weights, warped, MaskOf(owners, tileLeft, tileWidth, group.Key, region.Place), tileLeft, region.Place)
                    Next
                    done += 1
                    progress?.Invoke(done, steps)
                    ' Jede Aufnahme laesst rund ein Gigabyte zurueck, das die Laufzeit sonst erst viel spaeter
                    ' einsammelt; mehrere davon zugleich sprengten den Rahmen.
                    GC.Collect()
                Next
                _parallel.CancellationToken.ThrowIfCancellationRequested()
                NormalizeAndCollapse(sums, weights)
                weights = Nothing
                Dim values = sums(0).Values
                sums = Nothing
                If result Is Nothing AndAlso tileWidth = _width Then
                    result = values
                Else
                    If result Is Nothing Then result = New Single(total - 1) {}
                    Dim target = result, first = part.Start, count = part.Finish - part.Start
                    System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                        Sub(y) Array.Copy(values, (y * tileWidth + first - tileLeft) * 3, target, (y * _width + first) * 3, count * 3))
                End If
                Finish(result, owners, tileLeft, tileWidth, part.Start, part.Finish)
                values = Nothing
                If work.Count > 1 Then GC.Collect()
            Next
            Return result
        End Function

        Private Function AlignDown(value As Integer) As Integer
            Return CInt(Math.Floor(value / CDbl(_step))) * _step
        End Function

        ''' <summary>Ist es die Aufnahme, mit der die Lage gerechnet hat? Eine eigene Funktion, damit kein Zwischenwert
        ''' im langen Lauf die Bildpunkte festhaelt.</summary>
        Private Shared Function Fits(image As LinearDngImage, camera As PanoramaCamera) As Boolean
            Return image IsNot Nothing AndAlso image.Pixels IsNot Nothing AndAlso image.Width = camera.Width AndAlso image.Height = camera.Height
        End Function

        ''' <summary>Hebt die abgeschnittenen Kanaele einer RAW an, wie beim HDR
        ''' (<see cref="HdrMergeService.RebuildClipped"/>). Sie enden vor dem Weissabgleich alle beim selben Wert,
        ''' nach ihm laegen Rot und Blau ueber Gruen: ausgefressener Himmel stand rosa im Bild. Vor Vignette,
        ''' Angleich und Abtasten, denn nur hier ist der Anschlag noch genau 1.</summary>
        Private Sub RebuildHighlights(image As LinearDngImage)
            If image.AsShotNeutral Is Nothing Then Return
            Dim white = HdrMergeService.NormalizedNeutral(image.AsShotNeutral)
            System.Threading.Tasks.Parallel.For(0, image.Height, _parallel,
                Sub(y)
                    Dim pixels = image.Pixels
                    For o = y * image.Width * 3 To (y + 1) * image.Width * 3 - 1 Step 3
                        HdrMergeService.RebuildClipped(pixels(o), pixels(o + 1), pixels(o + 2), white)
                    Next
                End Sub)
        End Sub

        ''' <summary>Die Rechtecke samt Rand, die ein Streifen braucht, in der Reihenfolge der Aufnahmen. Bei einem
        ''' vollen Kreis kann eine Aufnahme links und rechts vorkommen.</summary>
        Private Function RegionsFor(start As Integer, finish As Integer) As List(Of (Index As Integer, Place As Area))
            Dim tileLeft = start - _padding, tileRight = finish + _padding
            If Not _periodic Then
                tileLeft = Math.Max(0, tileLeft)
                tileRight = Math.Min(_width, tileRight)
            End If
            Dim result As New List(Of (Index As Integer, Place As Area))()
            For index = 0 To _areas.Length - 1
                Dim area = _areas(index)
                If area Is Nothing Then Continue For
                For turn = If(_periodic, -2, 0) To If(_periodic, 2, 0)
                    Dim left = Math.Max(tileLeft, AlignDown(area.Left + turn * _width - _padding))
                    Dim right = Math.Min(tileRight, AlignDown(area.Right + turn * _width + _padding + _step - 1))
                    If right <= left Then Continue For
                    result.Add((index, New Area With {.Left = left, .Right = right, .Turn = turn,
                                                      .Top = Math.Max(0, AlignDown(area.Top - _padding)),
                                                      .Bottom = Math.Min(_height, AlignDown(area.Bottom + _padding + _step - 1))}))
                Next
            Next
            Return result
        End Function

        ''' <summary>Je Punkt eines Streifens die Aufnahme, die ihn zeigt: die der naechsten Zellen, wenn der Punkt in
        ''' ihr liegt, sonst eine beliebige, die ihn am weitesten vom Rand zeigt.</summary>
        Private Function OwnersOf(tileLeft As Integer, tileWidth As Integer) As Byte()
            Dim owners(CInt(CLng(tileWidth) * _height) - 1) As Byte
            Dim boxes = _cameras.Select(Function(c) _projection.FrameBounds(c)).ToArray()
            System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                Sub(y)
                    Dim votes(3) As Double, labels(3) As Byte
                    Dim fy = Math.Max(0.0, Math.Min(_map.Height - 1.0, (y + 0.5) / _map.Cell - 0.5))
                    Dim y0 = CInt(Math.Floor(fy)), y1 = Math.Min(_map.Height - 1, y0 + 1)
                    Dim ty = fy - y0
                    For x = 0 To tileWidth - 1
                        Dim u = Wrapped(tileLeft + x)
                        Dim fx = (u + 0.5) / _map.Cell - 0.5
                        Dim x0 = CInt(Math.Floor(fx)), x1 = x0 + 1
                        Dim tx = fx - x0
                        If _periodic Then
                            If x0 < 0 Then x0 += _map.Width
                            If x1 >= _map.Width Then x1 -= _map.Width
                        Else
                            x0 = Math.Max(0, x0)
                            x1 = Math.Min(_map.Width - 1, x1)
                        End If
                        labels(0) = _map.Labels(y0 * _map.Width + x0) : votes(0) = (1 - tx) * (1 - ty)
                        labels(1) = _map.Labels(y0 * _map.Width + x1) : votes(1) = tx * (1 - ty)
                        labels(2) = _map.Labels(y1 * _map.Width + x0) : votes(2) = (1 - tx) * ty
                        labels(3) = _map.Labels(y1 * _map.Width + x1) : votes(3) = tx * ty
                        owners(y * tileWidth + x) = OwnerAt(u, y, labels, votes, boxes)
                    Next
                End Sub)
            Return owners
        End Function

        Private Function OwnerAt(u As Integer, v As Integer, labels As Byte(), votes As Double(),
                                 boxes As (Left As Double, Top As Double, Right As Double, Bottom As Double)()) As Byte
            For i = 1 To 3
                For j = 0 To i - 1
                    If labels(j) = labels(i) AndAlso votes(j) >= 0 Then
                        votes(j) += votes(i)
                        votes(i) = -1.0
                        Exit For
                    End If
                Next
            Next
            For attempt = 0 To 3
                Dim best = -1
                For i = 0 To 3
                    If votes(i) < 0 OrElse labels(i) = PanoramaSeamMap.None Then Continue For
                    If best < 0 OrElse votes(i) > votes(best) OrElse (votes(i) = votes(best) AndAlso labels(i) < labels(best)) Then best = i
                Next
                If best < 0 Then Exit For
                Dim camera = _cameras(labels(best))
                Dim p = _projection.CanvasToFrame(camera, u, v)
                If camera.Contains(p.X, p.Y) Then Return labels(best)
                votes(best) = -1.0
            Next
            Dim owner = PanoramaSeamMap.None
            Dim deepest = -1.0
            For index = 0 To _cameras.Count - 1
                Dim box = boxes(index)
                If _areas(index) Is Nothing OrElse v < box.Top - 1 OrElse v > box.Bottom + 1 Then Continue For
                ' Nur im eigenen Rechteck: dort hat die Mischung Bildpunkte dieser Aufnahme.
                If Not InArea(_areas(index), u, v) Then Continue For
                Dim camera = _cameras(index)
                Dim p = _projection.CanvasToFrame(camera, u, v)
                If Not camera.Contains(p.X, p.Y) Then Continue For
                Dim depth = Math.Min(Math.Min(p.X, camera.Width - 1 - p.X), Math.Min(p.Y, camera.Height - 1 - p.Y))
                If depth > deepest Then
                    deepest = depth
                    owner = CByte(index)
                End If
            Next
            Return owner
        End Function

        Private Function InArea(area As Area, u As Integer, v As Integer) As Boolean
            If v < area.Top OrElse v >= area.Bottom Then Return False
            If u >= area.Left AndAlso u < area.Right Then Return True
            Return _periodic AndAlso ((u + _width >= area.Left AndAlso u + _width < area.Right) OrElse (u - _width >= area.Left AndAlso u - _width < area.Right))
        End Function

        Private Function Wrapped(u As Integer) As Integer
            If Not _periodic Then Return u
            u = u Mod _width
            Return If(u < 0, u + _width, u)
        End Function

        ''' <summary>1, wo der Streifen in diesem Rechteck die Aufnahme zeigt. Bei einem vollen Kreis zaehlt nur der
        ''' Umlauf, zu dem das Rechteck gehoert: sonst kaeme ein Punkt aus zwei Rechtecken doppelt.</summary>
        Private Function MaskOf(owners As Byte(), tileLeft As Integer, tileWidth As Integer, index As Integer, place As Area) As PyramidLevel
            Dim mask = PyramidLevel.Create(place.Right - place.Left, place.Bottom - place.Top, 1)
            Dim area = _areas(index)
            Dim first = area.Left + place.Turn * _width, last = area.Right + place.Turn * _width - 1
            System.Threading.Tasks.Parallel.For(0, mask.Height, _parallel,
                Sub(y)
                    For x = Math.Max(first, place.Left) To Math.Min(last, place.Right - 1)
                        If owners((place.Top + y) * tileWidth + x - tileLeft) = index Then mask.Values(y * mask.Width + x - place.Left) = 1.0F
                    Next
                End Sub)
            Return mask
        End Function

        ''' <summary>Rechnet eine Aufnahme auf ihr Rechteck der Leinwand um, abgeglichen, in Werten mit Gamma.</summary>
        Private Function Warp(image As LinearDngImage, index As Integer, place As Area) As PyramidLevel
            Dim camera = _cameras(index), lens = _lenses(index)
            Dim gain = _gains(index).Select(Function(g) CSng(g)).ToArray()
            Dim lifted = gain.Select(Function(g) Math.Max(1.0F, g)).ToArray()
            Dim result = PyramidLevel.Create(place.Right - place.Left, place.Bottom - place.Top, 3)
            Dim values = result.Values
            Dim fringe = lens.HasFringe, planeGains = lens.HasPlaneGains
            System.Threading.Tasks.Parallel.For(0, result.Height, _parallel,
                Function() New PanoramaSampler(image, _projection.RelativeScale),
                Function(y, state, sampler)
                    Dim r = 0.0F, g = 0.0F, b = 0.0F
                    For x = 0 To result.Width - 1
                        Dim p = _projection.CanvasToFrame(camera, place.Left + x, place.Top + y)
                        ' Hinter der Kamera gibt es keinen naechsten Randpunkt; dort zaehlt sie nie.
                        If Double.IsNaN(p.X) Then p = (0.0, 0.0)
                        Dim px = Math.Max(0.0, Math.Min(camera.Width - 1.0, p.X)), py = Math.Max(0.0, Math.Min(camera.Height - 1.0, p.Y))
                        sampler.Sample(px, py, r, g, b)
                        If fringe Then
                            Dim fr = lens.Fringe(px, py, True), fb = lens.Fringe(px, py, False)
                            r = sampler.SampleChannel(lens.CenterX + (px - lens.CenterX) * fr, lens.CenterY + (py - lens.CenterY) * fr, 0)
                            b = sampler.SampleChannel(lens.CenterX + (px - lens.CenterX) * fb, lens.CenterY + (py - lens.CenterY) * fb, 2)
                        End If
                        Dim t = Math.Max(0.0F, Math.Min(1.0F, (Math.Max(r, Math.Max(g, b)) - ClipStart) / (1.0F - ClipStart)))
                        t = t * t * (3.0F - 2.0F * t)
                        If planeGains Then
                            Dim red = 1.0F, green = 1.0F, blue = 1.0F
                            lens.PlaneGainsAt(px, py, red, green, blue)
                            ' Am Anschlag steigen alle Kanaele gleich, sonst bekaeme das ergaenzte Weiss einen
                            ' Farbstich (wie LinearDngConversionService.ApplyLensCorrection bei HDR).
                            r *= red + t * (green - red) : g *= green : b *= blue + t * (green - blue)
                        End If
                        Dim light = lens.Brightening(px, py)
                        Dim o = (y * result.Width + x) * 3
                        values(o) = CSng(Math.Pow(r * light * (gain(0) + t * (lifted(0) - gain(0))), InverseGamma))
                        values(o + 1) = CSng(Math.Pow(g * light * (gain(1) + t * (lifted(1) - gain(1))), InverseGamma))
                        values(o + 2) = CSng(Math.Pow(b * light * (gain(2) + t * (lifted(2) - gain(2))), InverseGamma))
                    Next
                    Return sampler
                End Function,
                Sub(sampler)
                End Sub)
            Return result
        End Function

        ''' <summary>Zerlegt eine Aufnahme in Baender und zaehlt sie, mit der geglaetteten Maske gewichtet, zu den
        ''' Summen des Streifens. Jede Stufe wird frei, sobald sie gezaehlt ist.</summary>
        Private Sub AddRegion(sums As List(Of PyramidLevel), weights As List(Of PyramidLevel), image As PyramidLevel, mask As PyramidLevel,
                              tileLeft As Integer, place As Area)
            For level = 0 To _levels - 1
                _parallel.CancellationToken.ThrowIfCancellationRequested()
                Dim coarser As PyramidLevel = Nothing
                If level < _levels - 1 Then
                    coarser = ImagePyramid.Reduce(image, _parallel)
                    ImagePyramid.AddExpanded(image, coarser, -1.0F, _parallel)
                End If
                Dim offsetX = (place.Left - tileLeft) >> level, offsetY = place.Top >> level
                Dim band = image, share = mask, sum = sums(level), weight = weights(level)
                System.Threading.Tasks.Parallel.For(0, band.Height, _parallel,
                    Sub(y)
                        For x = 0 To band.Width - 1
                            Dim amount = share.Values(y * band.Width + x)
                            If amount = 0.0F Then Continue For
                            Dim p = y * band.Width + x, q = (y + offsetY) * sum.Width + x + offsetX
                            weight.Values(q) += amount
                            sum.Values(q * 3) += amount * band.Values(p * 3)
                            sum.Values(q * 3 + 1) += amount * band.Values(p * 3 + 1)
                            sum.Values(q * 3 + 2) += amount * band.Values(p * 3 + 2)
                        Next
                    End Sub)
                image.Values = Nothing
                Dim smaller = If(coarser Is Nothing, Nothing, ImagePyramid.Reduce(mask, _parallel))
                mask.Values = Nothing
                If coarser Is Nothing Then Exit For
                image = coarser
                mask = smaller
            Next
        End Sub

        ''' <summary>Teilt die Summen durch ihr Gewicht und setzt sie in der feinsten Stufe zusammen.</summary>
        Private Sub NormalizeAndCollapse(sums As List(Of PyramidLevel), weights As List(Of PyramidLevel))
            ImagePyramid.NormalizeWeighted(sums, weights, _parallel)
            weights.Clear()
            For level = _levels - 2 To 0 Step -1
                ImagePyramid.AddExpanded(sums(level), sums(level + 1), 1.0F, _parallel)
                sums.RemoveAt(level + 1)
            Next
        End Sub

        ''' <summary>Zurueck in lineares Licht; ungedeckte Punkte werden 0.</summary>
        Private Sub Finish(result As Single(), owners As Byte(), tileLeft As Integer, tileWidth As Integer, start As Integer, finish As Integer)
            System.Threading.Tasks.Parallel.For(0, _height, _parallel,
                Sub(y)
                    For x = start To finish - 1
                        Dim o = (y * _width + x) * 3
                        If owners(y * tileWidth + x - tileLeft) = PanoramaSeamMap.None Then
                            result(o) = 0.0F : result(o + 1) = 0.0F : result(o + 2) = 0.0F
                            Continue For
                        End If
                        Covered(y * _width + x) = 1
                        For c = 0 To 2
                            result(o + c) = CSng(Math.Pow(Math.Max(0.0F, result(o + c)), FocusStackImageInput.EncodingGamma))
                        Next
                    Next
                End Sub)
        End Sub
    End Class

End Namespace
