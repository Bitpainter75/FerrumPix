Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Numerics
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Welches Verfahren die Merkmalspunkte gefunden hat.</summary>
    Public Enum FeatureDetector
        ''' <summary>Ecken nach dem Segmenttest: 9 zusammenhaengende von 16 Punkten im Kreis sind alle
        ''' heller oder alle dunkler als die Mitte.</summary>
        Segment = 0
        ''' <summary>Ecken nach dem kleineren Eigenwert des Strukturtensors (Rueckfall).</summary>
        Eigenvalue = 1
    End Enum

    ''' <summary>Die Grenzen, in denen <see cref="FeatureAlignment.Estimate"/> eine Abbildung gelten
    ''' laesst. Die Vorgabe ist die fuer fast deckungsgleiche Aufnahmen (HDR, Fokusstapel); das Panorama
    ''' setzt weitere (PanoramaPairFinder), weil Nachbarn dort oft nur ein Drittel gemeinsam haben.</summary>
    Public NotInheritable Class FeatureLimits
        ''' <summary>Groesste Drehung (Grad).</summary>
        Public Property MaxRotationDegrees As Double = FeatureAlignment.MaxRotationDegrees
        ''' <summary>Groesster Versatz der Mitte als Anteil der Diagonale.</summary>
        Public Property MaxOffsetShare As Double = FeatureAlignment.MaxOffsetShare
        ''' <summary>Massstab zwischen 1/MaxScale und MaxScale.</summary>
        Public Property MaxScale As Double = FeatureAlignment.MaxScale
        ''' <summary>Mindestzahl tragender Paare.</summary>
        Public Property MinInliers As Integer = FeatureAlignment.MinInliers
        ''' <summary>Mindestanteil der tragenden an allen Paaren.</summary>
        Public Property MinInlierShare As Double = FeatureAlignment.MinInlierShare
        ''' <summary>Mindestzahl belegter Felder (Raster 4 x 4 ueber die Bezugsaufnahme).</summary>
        Public Property MinCells As Integer = FeatureAlignment.MinCells
        ''' <summary>Nur die Ueberlappung zaehlt: Drehung, Massstab, Versatz und Konvexitaet werden am
        ''' umschliessenden Rechteck der tragenden Paare geprueft statt am ganzen Bild (dessen ferne Ecken
        ''' duerfen bei grosser Drehung hinter der Kamera liegen), und der Mindestanteil bezieht sich auf
        ''' <see cref="FeatureEstimate.OverlapMatches"/>. Ausserdem duerfen Breite und Hoehe der beiden
        ''' Aufnahmen vertauscht sein.</summary>
        Public Property OverlapOnly As Boolean
    End Class

    ''' <summary>Das Ergebnis von <see cref="FeatureAlignment.Estimate"/>.</summary>
    Public NotInheritable Class FeatureEstimate
        ''' <summary>3 x 3 zeilenweise in vollen Punkten: Punkt der Bezugsaufnahme auf den Punkt der
        ''' Aufnahme, der dasselbe zeigt. Nothing ohne Ergebnis.</summary>
        Public Property Transform As Double()
        ''' <summary>Das Modell der Schaetzung (Aehnlichkeit oder Homographie).</summary>
        Public Property Model As AlignmentModel
        ''' <summary>Gegenseitig naechste Paare von Merkmalen.</summary>
        Public Property Matches As Integer
        ''' <summary>Paare, deren Punkt der Bezugsaufnahme nach der Abbildung in der Aufnahme liegt, also
        ''' die in der Ueberlappung; nur mit <see cref="FeatureLimits.OverlapOnly"/> gezaehlt, sonst 0.</summary>
        Public Property OverlapMatches As Integer
        ''' <summary>Paare, die die Abbildung traegt.</summary>
        Public Property Inliers As Integer
        ''' <summary>Belegte Felder eines Rasters von 4 x 4 ueber die Bezugsaufnahme.</summary>
        Public Property Cells As Integer
        ''' <summary>Liegt die Abbildung in den Grenzen fuer Drehung, Massstab und Versatz?</summary>
        Public Property Plausible As Boolean
        ''' <summary>Genug tragende Paare, ueber das Bild verteilt, und plausibel: nur dann zaehlt die
        ''' Schaetzung.</summary>
        Public Property Confident As Boolean
        ''' <summary>Das Verfahren, das die Punkte fand.</summary>
        Public Property Detector As FeatureDetector
        ''' <summary>Stufe der Pyramide, auf der gerechnet wurde (0 = volle Groesse).</summary>
        Public Property Level As Integer
        ''' <summary>Die tragenden Paare in vollen Punkten: (X, Y) in der Bezugsaufnahme, (U, V) in der
        ''' Aufnahme.</summary>
        Public Property InlierPoints As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
    End Class

    ''' <summary>
    ''' Startschaetzung der Ausrichtung ueber Merkmale (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 8), fuer
    ''' Versaetze, die die grobe Suche von <see cref="ImageAlignmentService"/> nicht erreicht, und als
    ''' Gegenprobe zu deren Ergebnis.
    '''
    ''' GERECHNET wird auf einer Stufe der Ausrichtungspyramide mit hoechstens rund 2 MP, also auf der
    ''' logarithmischen Helligkeit: eine andere Belichtung ist dort ein fester Summand, und weder der
    ''' Segmenttest noch die Bitvergleiche der Beschreibung sehen ihn. NaN (gesaettigt, zu dunkel) traegt
    ''' keine Merkmale.
    '''
    ''' VERFAHREN: Ecken (Segmenttest, Rueckfall Strukturtensor) auf der leicht geglaetteten Stufe,
    ''' Unterdrueckung der Nachbarn, je Feld eines Rasters von 8 x 8 nur die staerksten, damit die Punkte
    ''' ueber das Bild verteilt sind. Je Ecke eine Richtung aus dem Schwerpunkt der Helligkeit und eine
    ''' Beschreibung aus 256 Vergleichen zweier Punkte, mit der Richtung gedreht. Paare sind gegenseitig
    ''' naechste nach Hamming-Abstand. RANSAC mit festem Zufallsstart (Aehnlichkeit aus 2, Homographie aus
    ''' 4 Paaren, Schwelle 3 Punkte der Stufe), danach kleinste Quadrate ueber die tragenden Paare.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: parallel wird nur je Zeile bzw. je Merkmal in eigene Felder
    ''' geschrieben, gesammelt in fester Reihenfolge; RANSAC laeuft in einem Faden.
    ''' </summary>
    Public NotInheritable Class FeatureAlignment

        Private Sub New()
        End Sub

        ''' <summary>Hoechstens so viele Punkte hat die Stufe, auf der gesucht wird.</summary>
        Public Const TargetPixels As Long = 2200000
        ''' <summary>Mindestzahl tragender Paare fuer eine sichere Schaetzung.</summary>
        Public Const MinInliers As Integer = 25
        ''' <summary>Mindestanteil der tragenden an allen Paaren.</summary>
        Public Const MinInlierShare As Double = 0.15
        ''' <summary>Mindestzahl belegter Felder (Raster 4 x 4) fuer eine sichere Schaetzung. Klein, weil
        ''' benachbarte Aufnahmen eines Fokusstapels nur in einem Band gemeinsam scharf sind; die Gegenprobe
        ''' misst ohnehin an den tragenden Paaren selbst, und die Verfeinerung danach ueber das ganze Bild.</summary>
        Public Const MinCells As Integer = 3
        ''' <summary>Schwelle fuer ein tragendes Paar, in Punkten der Stufe.</summary>
        Public Const InlierThreshold As Double = 3.0
        ''' <summary>Groesste Drehung, die als plausibel gilt (Grad).</summary>
        Public Const MaxRotationDegrees As Double = 20.0
        ''' <summary>Groesster Versatz der Bildmitte als Anteil der Diagonale.</summary>
        Public Const MaxOffsetShare As Double = 0.3
        ''' <summary>Massstab zwischen 1/MaxScale und MaxScale.</summary>
        Public Const MaxScale As Double = 2.0

        Private Const Border As Integer = 16
        Private Const PatternRadius As Integer = 13
        Private Const AngleBins As Integer = 30
        Private Const GridCells As Integer = 8
        Private Const PerCell As Integer = 40
        Private Const SegmentThreshold As Single = 0.05F
        Private Const EigenThreshold As Single = 0.002F
        Private Const MaxHamming As Integer = 64
        Private Const SimilarityIterations As Integer = 600
        Private Const HomographyIterations As Integer = 1500
        Private Const RandomSeed As Integer = 4711

        Private Shared ReadOnly CircleX As Integer() = {0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3, -3, -3, -2, -1}
        Private Shared ReadOnly CircleY As Integer() = {-3, -3, -2, -1, 0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3}
        ''' <summary>Je Richtungsstufe 256 Vergleichspaare (x1, y1, x2, y2), aus einem festen Muster gedreht.</summary>
        Private Shared ReadOnly Patterns As Integer()() = BuildPatterns()

        ''' <summary>Die Merkmale einer Stufe: Lage in Punkten der Stufe und vier Bitworte je Merkmal.</summary>
        Friend NotInheritable Class FeatureSet
            Public X As Single() = Array.Empty(Of Single)()
            Public Y As Single() = Array.Empty(Of Single)()
            Public Descriptors As ULong() = Array.Empty(Of ULong)()
            Public ReadOnly Property Count As Integer
                Get
                    Return X.Length
                End Get
            End Property
        End Class

        ''' <summary>Schaetzt die Abbildung der Bezugsaufnahme auf die Aufnahme, auf der Stufe mit rund
        ''' 2 MP erst mit dem Segmenttest, dann mit dem Rueckfall. Zurueck kommt die erste sichere
        ''' Schaetzung, sonst die mit den meisten tragenden Paaren (nicht sicher), oder Nothing.
        ''' Nachsuchen in voller Groesse oder eine Stufe feiner ist gemessen und verworfen: es hob die
        ''' Spitze des Speichers bei Belichtungsreihen mit 24 MP um 1,25 bzw. 0,6 GB (einmal ueber die
        ''' Vorpruefung) und aenderte an keiner Reihe ein Ergebnis.</summary>
        ''' <param name="model">Aehnlichkeit oder Homographie; Allgemeineres als die Aehnlichkeit gilt als
        ''' Homographie.</param>
        ''' <param name="limits">Die Grenzen; ohne Angabe die Vorgabe von <see cref="FeatureLimits"/>.</param>
        Public Shared Function Estimate(reference As AlignmentImage, frame As AlignmentImage, model As AlignmentModel,
                                        Optional parallel As ParallelOptions = Nothing,
                                        Optional limits As FeatureLimits = Nothing) As FeatureEstimate
            If parallel Is Nothing Then parallel = New ParallelOptions()
            If limits Is Nothing Then limits = New FeatureLimits()
            If reference Is Nothing OrElse frame Is Nothing Then Return Nothing
            Dim swapped = limits.OverlapOnly AndAlso reference.Width = frame.Height AndAlso reference.Height = frame.Width
            If Not swapped AndAlso (reference.Width <> frame.Width OrElse reference.Height <> frame.Height) Then Return Nothing
            Dim fitModel = If(model >= AlignmentModel.Affine, AlignmentModel.Homography, AlignmentModel.Similarity)
            Dim level = WorkingLevel(reference)
            Dim attempts As New List(Of (Level As Integer, Detector As FeatureDetector))()
            attempts.Add((level, FeatureDetector.Segment))
            attempts.Add((level, FeatureDetector.Eigenvalue))
            Dim best As FeatureEstimate = Nothing
            For Each attempt In attempts
                Dim found = EstimateAt(reference, frame, fitModel, attempt.Level, attempt.Detector, parallel, limits)
                If found.Confident Then Return found
                If best Is Nothing OrElse found.Inliers > best.Inliers Then best = found
            Next
            Return best
        End Function

        ''' <summary>Erklaert <paramref name="transform"/> die tragenden Paare der Schaetzung? Ja, wenn der
        ''' Median ihres Abstands hoechstens <see cref="InlierThreshold"/> Punkte der Stufe betraegt
        ''' (mindestens 3 volle Punkte).</summary>
        Public Shared Function Agrees(estimate As FeatureEstimate, transform As Double()) As Boolean
            If estimate Is Nothing OrElse transform Is Nothing OrElse estimate.InlierPoints.Count = 0 Then Return True
            Return MedianDistance(estimate, transform) <= Tolerance(estimate)
        End Function

        ''' <summary>Median des Abstands, um den <paramref name="transform"/> die tragenden Paare der
        ''' Schaetzung verfehlt, in vollen Punkten.</summary>
        Friend Shared Function MedianDistance(estimate As FeatureEstimate, transform As Double()) As Double
            Dim distances As New List(Of Double)(estimate.InlierPoints.Count)
            For Each p In estimate.InlierPoints
                Dim m = ImageAlignmentService.MapPoint(transform, p.X, p.Y)
                Dim d = Math.Sqrt((m.X - p.U) * (m.X - p.U) + (m.Y - p.V) * (m.Y - p.V))
                distances.Add(If(Double.IsNaN(d), Double.PositiveInfinity, d))
            Next
            distances.Sort()
            Return distances(distances.Count \ 2)
        End Function

        ''' <summary>Die Toleranz von <see cref="Agrees"/> in vollen Punkten.</summary>
        Public Shared Function Tolerance(estimate As FeatureEstimate) As Double
            Return Math.Max(3.0, InlierThreshold * (1 << estimate.Level))
        End Function

        ''' <summary>Die groesste Stufe mit hoechstens <see cref="TargetPixels"/> Punkten.</summary>
        Private Shared Function WorkingLevel(image As AlignmentImage) As Integer
            For level = 0 To image.Levels.Count - 1
                If CLng(image.Levels(level).Width) * image.Levels(level).Height <= TargetPixels Then Return level
            Next
            Return image.Levels.Count - 1
        End Function

        Private Shared Function EstimateAt(reference As AlignmentImage, frame As AlignmentImage, model As AlignmentModel,
                                           level As Integer, detector As FeatureDetector, parallel As ParallelOptions,
                                           limits As FeatureLimits) As FeatureEstimate
            Dim result As New FeatureEstimate With {.Model = model, .Detector = detector, .Level = level}
            Dim a = FeaturesOf(reference, level, detector, parallel)
            Dim b = FeaturesOf(frame, level, detector, parallel)
            Dim matches = Match(a, b, parallel)
            result.Matches = matches.Count
            Dim needed = If(model = AlignmentModel.Homography, 4, 2)
            If matches.Count < Math.Max(needed, limits.MinInliers) Then Return result
            Dim fit = Ransac(a, b, matches, model, parallel)
            If fit.Transform Is Nothing Then Return result
            ' Zweimal nachschaetzen ueber die tragenden Paare.
            Dim transform = fit.Transform
            Dim inliers = fit.Inliers
            For round = 1 To 2
                Dim refit = FitLeastSquares(a, b, matches, inliers, model)
                If refit Is Nothing Then Exit For
                Dim counted = CountInliers(a, b, matches, refit)
                If counted.Count < inliers.Count Then Exit For
                transform = refit
                inliers = counted
            Next
            ' Von der Stufe auf volle Punkte: x_voll = f x_stufe + (f - 1) / 2.
            Dim f = CDbl(1 << level), c = (f - 1) / 2.0
            Dim toLevel = {1 / f, 0.0, -c / f, 0.0, 1 / f, -c / f, 0.0, 0.0, 1.0}
            Dim fromLevel = {f, 0.0, c, 0.0, f, c, 0.0, 0.0, 1.0}
            Dim full = ImageAlignmentService.Compose(ImageAlignmentService.Compose(toLevel, transform), fromLevel)
            If Math.Abs(full(8)) < 1.0E-12 Then Return result
            For i = 0 To 8
                full(i) /= full(8)
            Next
            result.Transform = full
            result.Inliers = inliers.Count
            Dim width = reference.Width, height = reference.Height
            Dim occupied As New HashSet(Of Integer)()
            For Each m In inliers
                Dim pair = matches(m)
                Dim x = a.X(pair.A) * f + c, y = a.Y(pair.A) * f + c
                Dim u = b.X(pair.B) * f + c, v = b.Y(pair.B) * f + c
                result.InlierPoints.Add((x, y, u, v))
                occupied.Add(Math.Min(3, CInt(Math.Floor(x * 4 / width))) * 4 + Math.Min(3, CInt(Math.Floor(y * 4 / height))))
            Next
            result.Cells = occupied.Count
            Dim countedMatches = result.Matches
            If limits.OverlapOnly Then
                ' Vor der Kamera heisst: auf derselben Seite wie die tragenden Paare. Das Vorzeichen selbst
                ' haengt an der Ecke (0, 0), auf die die Abbildung normiert ist.
                Dim side = If(inliers.Count = 0, 1.0, Denominator(full, result.InlierPoints(0).X, result.InlierPoints(0).Y))
                For Each pair In matches
                    Dim x = a.X(pair.A) * f + c, y = a.Y(pair.A) * f + c
                    If Not (Denominator(full, x, y) * side > 0) Then Continue For
                    Dim mapped = ImageAlignmentService.MapPoint(full, x, y)
                    If mapped.X >= 0 AndAlso mapped.Y >= 0 AndAlso mapped.X <= frame.Width - 1 AndAlso mapped.Y <= frame.Height - 1 Then result.OverlapMatches += 1
                Next
                countedMatches = result.OverlapMatches
                result.Plausible = IsOverlapPlausible(full, width, height, result.InlierPoints, limits)
            Else
                result.Plausible = IsPlausible(full, width, height, limits)
            End If
            result.Confident = result.Plausible AndAlso result.Inliers >= limits.MinInliers AndAlso
                               result.Inliers >= limits.MinInlierShare * countedMatches AndAlso result.Cells >= limits.MinCells
            Return result
        End Function

        Private Shared Function Denominator(transform As Double(), x As Double, y As Double) As Double
            Return transform(6) * x + transform(7) * y + transform(8)
        End Function

        ''' <summary>Zahl der gegenseitig naechsten Paare unter den staerksten
        ''' <paramref name="perCell"/> Merkmalen je Feld: eine billige Vorauswahl, welche Aufnahmen
        ''' ueberhaupt etwas gemeinsam haben, ohne Abbildung.</summary>
        Friend Shared Function QuickMatchCount(reference As AlignmentImage, frame As AlignmentImage, perCell As Integer,
                                               parallel As ParallelOptions) As Integer
            Dim a = StrongestPerCell(reference, WorkingLevel(reference), perCell, parallel)
            Dim b = StrongestPerCell(frame, WorkingLevel(frame), perCell, parallel)
            Return Match(a, b, parallel).Count
        End Function

        ''' <summary>Alle gegenseitig naechsten Paare in Punkten der ersten Stufe, ohne Abbildung und ohne
        ''' Auswahl; dieselben, aus denen <see cref="Estimate"/> mit diesem Verfahren waehlt.</summary>
        Friend Shared Function MatchAll(reference As AlignmentImage, frame As AlignmentImage, detector As FeatureDetector,
                                        parallel As ParallelOptions) As List(Of (X As Double, Y As Double, U As Double, V As Double))
            Dim level = WorkingLevel(reference)
            Dim a = FeaturesOf(reference, level, detector, parallel)
            Dim b = FeaturesOf(frame, level, detector, parallel)
            Dim f = CDbl(1 << level), c = (f - 1) / 2.0
            Dim result As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
            For Each pair In Match(a, b, parallel)
                result.Add((a.X(pair.A) * f + c, a.Y(pair.A) * f + c, b.X(pair.B) * f + c, b.Y(pair.B) * f + c))
            Next
            Return result
        End Function

        ''' <summary>Die ersten Merkmale jedes Feldes: <see cref="Detect"/> legt sie Feld fuer Feld ab,
        ''' darin die staerksten zuerst.</summary>
        Private Shared Function StrongestPerCell(image As AlignmentImage, level As Integer, perCell As Integer,
                                                 parallel As ParallelOptions) As FeatureSet
            Dim all = FeaturesOf(image, level, FeatureDetector.Segment, parallel)
            Dim width = image.Levels(level).Width, height = image.Levels(level).Height
            Dim taken(GridCells * GridCells - 1) As Integer
            Dim keep As New List(Of Integer)()
            For i = 0 To all.Count - 1
                Dim cell = Math.Min(GridCells - 1, CInt(all.Y(i)) * GridCells \ height) * GridCells + Math.Min(GridCells - 1, CInt(all.X(i)) * GridCells \ width)
                If taken(cell) >= perCell Then Continue For
                taken(cell) += 1
                keep.Add(i)
            Next
            Dim result As New FeatureSet With {
                .X = keep.Select(Function(i) all.X(i)).ToArray(),
                .Y = keep.Select(Function(i) all.Y(i)).ToArray(),
                .Descriptors = New ULong(keep.Count * 4 - 1) {}}
            For k = 0 To keep.Count - 1
                Array.Copy(all.Descriptors, keep(k) * 4, result.Descriptors, k * 4, 4)
            Next
            Return result
        End Function

        ''' <summary>Grenzen fuer Drehung, Massstab und Versatz; die Ecken muessen ein konvexes Viereck
        ''' vor der Kamera bilden.</summary>
        Friend Shared Function IsPlausible(transform As Double(), width As Integer, height As Integer,
                                           Optional limits As FeatureLimits = Nothing) As Boolean
            If limits Is Nothing Then limits = New FeatureLimits()
            Dim corners = {(0.0, 0.0), (width - 1.0, 0.0), (width - 1.0, height - 1.0), (0.0, height - 1.0)}
            Dim mapped(3) As (X As Double, Y As Double)
            For i = 0 To 3
                Dim w = transform(6) * corners(i).Item1 + transform(7) * corners(i).Item2 + transform(8)
                If Not (w > 0) Then Return False
                mapped(i) = ImageAlignmentService.MapPoint(transform, corners(i).Item1, corners(i).Item2)
                If Not Double.IsFinite(mapped(i).X) OrElse Not Double.IsFinite(mapped(i).Y) Then Return False
            Next
            ' Konvex und gleich umlaufend wie das Bild.
            Dim area = 0.0
            For i = 0 To 3
                Dim p = mapped(i), q = mapped((i + 1) Mod 4), r = mapped((i + 2) Mod 4)
                Dim cross = (q.X - p.X) * (r.Y - q.Y) - (q.Y - p.Y) * (r.X - q.X)
                If Not (cross > 0) Then Return False
                area += p.X * q.Y - q.X * p.Y
            Next
            area /= 2.0
            Dim scale = Math.Sqrt(area / ((width - 1.0) * (height - 1.0)))
            If Not (scale >= 1 / limits.MaxScale AndAlso scale <= limits.MaxScale) Then Return False
            ' Drehung an der oberen und der linken Kante.
            Dim top = Math.Atan2(mapped(1).Y - mapped(0).Y, mapped(1).X - mapped(0).X)
            Dim left = Math.Atan2(-(mapped(3).X - mapped(0).X), mapped(3).Y - mapped(0).Y)
            Dim limit = limits.MaxRotationDegrees * Math.PI / 180.0
            If Math.Abs(top) > limit OrElse Math.Abs(left) > limit Then Return False
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            Dim center = ImageAlignmentService.MapPoint(transform, cx, cy)
            Dim offset = Math.Sqrt((center.X - cx) * (center.X - cx) + (center.Y - cy) * (center.Y - cy))
            Return offset <= limits.MaxOffsetShare * Math.Sqrt(CDbl(width) * width + CDbl(height) * height)
        End Function

        ''' <summary>Dieselben Grenzen am umschliessenden Rechteck der tragenden Paare
        ''' (<see cref="FeatureLimits.OverlapOnly"/>): dort muss die Abbildung vor der Kamera liegen, den
        ''' Umlauf erhalten und Drehung, Massstab und Versatz einhalten.</summary>
        Private Shared Function IsOverlapPlausible(transform As Double(), width As Integer, height As Integer,
                                                   points As List(Of (X As Double, Y As Double, U As Double, V As Double)),
                                                   limits As FeatureLimits) As Boolean
            If points.Count = 0 Then Return False
            Dim left = points.Min(Function(p) p.X), right = points.Max(Function(p) p.X)
            Dim top = points.Min(Function(p) p.Y), bottom = points.Max(Function(p) p.Y)
            If Not (right - left >= 1 AndAlso bottom - top >= 1) Then Return False
            ' Das Rechteck an den Ursprung geschoben, dann gelten die Pruefungen des ganzen Bildes; der
            ' Versatz wird am Ziel wieder abgezogen.
            Dim shift = {1.0, 0.0, left, 0.0, 1.0, top, 0.0, 0.0, 1.0}
            Dim back = {1.0, 0.0, -left, 0.0, 1.0, -top, 0.0, 0.0, 1.0}
            Dim local = ImageAlignmentService.Compose(ImageAlignmentService.Compose(shift, transform), back)
            If Math.Abs(local(8)) < 1.0E-12 Then Return False
            For i = 0 To 8
                local(i) /= local(8)
            Next
            Dim boxWidth = CInt(Math.Floor(right - left)) + 1, boxHeight = CInt(Math.Floor(bottom - top)) + 1
            If boxWidth < 2 OrElse boxHeight < 2 Then Return False
            ' Der Versatz zaehlt gegen die Diagonale des ganzen Bildes, nicht gegen die des Rechtecks.
            Dim boxDiagonal = Math.Sqrt(CDbl(boxWidth) * boxWidth + CDbl(boxHeight) * boxHeight)
            Dim boxLimits As New FeatureLimits With {
                .MaxRotationDegrees = limits.MaxRotationDegrees, .MaxScale = limits.MaxScale,
                .MaxOffsetShare = limits.MaxOffsetShare * Math.Sqrt(CDbl(width) * width + CDbl(height) * height) / boxDiagonal}
            Return IsPlausible(local, boxWidth, boxHeight, boxLimits)
        End Function

        ''' <summary>Merkmale einer Stufe, einmal je Bild gerechnet und am Bild gemerkt.</summary>
        Private Shared Function FeaturesOf(image As AlignmentImage, level As Integer, detector As FeatureDetector,
                                           parallel As ParallelOptions) As FeatureSet
            Dim key = level * 2 + CInt(detector)
            Dim cached As FeatureSet = Nothing
            SyncLock image.FeatureCache
                If image.FeatureCache.TryGetValue(key, cached) Then Return cached
            End SyncLock
            Dim found = Detect(image.Levels(level).Values, image.Levels(level).Width, image.Levels(level).Height, detector, parallel)
            SyncLock image.FeatureCache
                image.FeatureCache(key) = found
            End SyncLock
            Return found
        End Function

        Private Shared Function Detect(values As Single(), width As Integer, height As Integer, detector As FeatureDetector,
                                       parallel As ParallelOptions) As FeatureSet
            Dim result As New FeatureSet()
            If width < 2 * Border + 8 OrElse height < 2 * Border + 8 Then Return result
            Dim smooth = Binomial(values, width, height, parallel)
            Dim smoother = Binomial(smooth, width, height, parallel)
            Dim score(CInt(CLng(width) * height) - 1) As Single
            If detector = FeatureDetector.Segment Then
                SegmentScores(smooth, width, height, score, parallel)
            Else
                EigenScores(smooth, width, height, score, parallel)
            End If
            ' Unterdrueckung der Nachbarn (3 x 3), je Zeile gesammelt.
            Dim rows(height - 1) As List(Of (X As Integer, Y As Integer, Score As Single))
            System.Threading.Tasks.Parallel.For(Border, height - Border, parallel,
                Sub(y)
                    Dim list As New List(Of (X As Integer, Y As Integer, Score As Single))()
                    For x = Border To width - Border - 1
                        Dim s = score(y * width + x)
                        If Not (s > 0) Then Continue For
                        Dim isMax = True
                        For dy = -1 To 1
                            For dx = -1 To 1
                                If dx = 0 AndAlso dy = 0 Then Continue For
                                Dim n = score((y + dy) * width + x + dx)
                                ' Gleichstand: der erste in Lesefolge gewinnt.
                                If n > s OrElse (n = s AndAlso (dy < 0 OrElse (dy = 0 AndAlso dx < 0))) Then isMax = False
                            Next
                        Next
                        If isMax Then list.Add((x, y, s))
                    Next
                    rows(y) = list
                End Sub)
            ' Je Feld eines Rasters von 8 x 8 die staerksten.
            Dim cells(GridCells * GridCells - 1) As List(Of (X As Integer, Y As Integer, Score As Single))
            For i = 0 To cells.Length - 1
                cells(i) = New List(Of (X As Integer, Y As Integer, Score As Single))()
            Next
            For y = Border To height - Border - 1
                For Each c In rows(y)
                    Dim cell = Math.Min(GridCells - 1, c.Y * GridCells \ height) * GridCells + Math.Min(GridCells - 1, c.X * GridCells \ width)
                    cells(cell).Add(c)
                Next
            Next
            Dim chosen As New List(Of (X As Integer, Y As Integer, Score As Single))()
            For Each cell In cells
                chosen.AddRange(cell.OrderByDescending(Function(c) c.Score).ThenBy(Function(c) c.Y).ThenBy(Function(c) c.X).Take(PerCell))
            Next
            ' Richtung und Beschreibung je Merkmal; NaN im Umkreis verwirft es.
            Dim valid(chosen.Count - 1) As Boolean
            Dim descriptors(chosen.Count * 4 - 1) As ULong
            System.Threading.Tasks.Parallel.For(0, chosen.Count, parallel,
                Sub(i)
                    Dim cx = chosen(i).X, cy = chosen(i).Y
                    Dim m10 = 0.0, m01 = 0.0
                    For dy = -PatternRadius To PatternRadius
                        For dx = -PatternRadius To PatternRadius
                            If dx * dx + dy * dy > PatternRadius * PatternRadius Then Continue For
                            Dim v = smoother((cy + dy) * width + cx + dx)
                            If Single.IsNaN(v) Then Return
                            m10 += dx * CDbl(v)
                            m01 += dy * CDbl(v)
                        Next
                    Next
                    Dim angle = Math.Atan2(m01, m10)
                    Dim bin = CInt(Math.Round(angle / (2 * Math.PI) * AngleBins))
                    bin = ((bin Mod AngleBins) + AngleBins) Mod AngleBins
                    Dim pattern = Patterns(bin)
                    For bit = 0 To 255
                        Dim o = bit * 4
                        Dim v1 = smoother((cy + pattern(o + 1)) * width + cx + pattern(o))
                        Dim v2 = smoother((cy + pattern(o + 3)) * width + cx + pattern(o + 2))
                        If v1 < v2 Then descriptors(i * 4 + (bit >> 6)) = descriptors(i * 4 + (bit >> 6)) Or (1UL << (bit And 63))
                    Next
                    valid(i) = True
                End Sub)
            Dim keep = Enumerable.Range(0, chosen.Count).Where(Function(i) valid(i)).ToList()
            result.X = keep.Select(Function(i) CSng(chosen(i).X)).ToArray()
            result.Y = keep.Select(Function(i) CSng(chosen(i).Y)).ToArray()
            Dim packed(keep.Count * 4 - 1) As ULong
            For k = 0 To keep.Count - 1
                Array.Copy(descriptors, keep(k) * 4, packed, k * 4, 4)
            Next
            result.Descriptors = packed
            Return result
        End Function

        ''' <summary>Binomialfilter 1 4 6 4 1 in beiden Richtungen; NaN bleibt NaN.</summary>
        Private Shared Function Binomial(values As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim temp(values.Length - 1) As Single
            Dim result(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim row = y * width
                    For x = 0 To width - 1
                        Dim x0 = Math.Max(0, x - 2), x1 = Math.Max(0, x - 1), x3 = Math.Min(width - 1, x + 1), x4 = Math.Min(width - 1, x + 2)
                        temp(row + x) = (values(row + x0) + 4 * values(row + x1) + 6 * values(row + x) + 4 * values(row + x3) + values(row + x4)) / 16.0F
                    Next
                End Sub)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim y0 = Math.Max(0, y - 2) * width, y1 = Math.Max(0, y - 1) * width, y3 = Math.Min(height - 1, y + 1) * width, y4 = Math.Min(height - 1, y + 2) * width
                    Dim row = y * width
                    For x = 0 To width - 1
                        result(row + x) = (temp(y0 + x) + 4 * temp(y1 + x) + 6 * temp(row + x) + 4 * temp(y3 + x) + temp(y4 + x)) / 16.0F
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Segmenttest: Wert = Summe, um die die Punkte der laengsten passenden Seite die Schwelle
        ''' ueberschreiten, wenn 9 zusammenhaengende von 16 heller oder dunkler sind; sonst 0.</summary>
        Private Shared Sub SegmentScores(values As Single(), width As Integer, height As Integer, score As Single(), parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(Border, height - Border, parallel,
                Sub(y)
                    Dim ring(15) As Single
                    For x = Border To width - Border - 1
                        Dim c = values(y * width + x)
                        If Single.IsNaN(c) Then Continue For
                        Dim anyNaN = False
                        For i = 0 To 15
                            ring(i) = values((y + CircleY(i)) * width + x + CircleX(i))
                            If Single.IsNaN(ring(i)) Then anyNaN = True
                        Next
                        If anyNaN Then Continue For
                        Dim brightRun = 0, darkRun = 0, brightBest = 0, darkBest = 0
                        For i = 0 To 31
                            Dim v = ring(i And 15)
                            If v > c + SegmentThreshold Then brightRun += 1 Else brightRun = 0
                            If v < c - SegmentThreshold Then darkRun += 1 Else darkRun = 0
                            brightBest = Math.Max(brightBest, brightRun)
                            darkBest = Math.Max(darkBest, darkRun)
                        Next
                        If brightBest < 9 AndAlso darkBest < 9 Then Continue For
                        Dim sum = 0.0F
                        For i = 0 To 15
                            Dim d = If(brightBest >= 9, ring(i) - c, c - ring(i)) - SegmentThreshold
                            If d > 0 Then sum += d
                        Next
                        score(y * width + x) = sum
                    Next
                End Sub)
        End Sub

        ''' <summary>Kleinerer Eigenwert des Strukturtensors ueber 5 x 5 Punkte, ab
        ''' <see cref="EigenThreshold"/>; sonst 0.</summary>
        Private Shared Sub EigenScores(values As Single(), width As Integer, height As Integer, score As Single(), parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(Border, height - Border, parallel,
                Sub(y)
                    For x = Border To width - Border - 1
                        Dim sxx = 0.0, syy = 0.0, sxy = 0.0
                        Dim bad = False
                        For dy = -2 To 2
                            For dx = -2 To 2
                                Dim p = (y + dy) * width + x + dx
                                Dim gx = (CDbl(values(p + 1)) - values(p - 1)) / 2
                                Dim gy = (CDbl(values(p + width)) - values(p - width)) / 2
                                If Double.IsNaN(gx) OrElse Double.IsNaN(gy) Then bad = True
                                sxx += gx * gx : syy += gy * gy : sxy += gx * gy
                            Next
                        Next
                        If bad Then Continue For
                        Dim half = (sxx + syy) / 2
                        Dim lambda = half - Math.Sqrt(((sxx - syy) / 2) ^ 2 + sxy * sxy)
                        If lambda > EigenThreshold Then score(y * width + x) = CSng(lambda)
                    Next
                End Sub)
        End Sub

        ''' <summary>Gegenseitig naechste Paare nach Hamming-Abstand, hoechstens
        ''' <see cref="MaxHamming"/> Bit.</summary>
        Private Shared Function Match(a As FeatureSet, b As FeatureSet, parallel As ParallelOptions) As List(Of (A As Integer, B As Integer))
            Dim matches As New List(Of (A As Integer, B As Integer))()
            If a.Count = 0 OrElse b.Count = 0 Then Return matches
            Dim bestOfA = Nearest(a, b, parallel)
            Dim bestOfB = Nearest(b, a, parallel)
            For i = 0 To a.Count - 1
                Dim j = bestOfA(i)
                If j >= 0 AndAlso bestOfB(j) = i Then matches.Add((i, j))
            Next
            Return matches
        End Function

        Private Shared Function Nearest(from As FeatureSet, into As FeatureSet, parallel As ParallelOptions) As Integer()
            Dim best(from.Count - 1) As Integer
            System.Threading.Tasks.Parallel.For(0, from.Count, parallel,
                Sub(i)
                    Dim d0 = from.Descriptors(i * 4), d1 = from.Descriptors(i * 4 + 1), d2 = from.Descriptors(i * 4 + 2), d3 = from.Descriptors(i * 4 + 3)
                    Dim bestDistance = MaxHamming + 1
                    Dim bestIndex = -1
                    For j = 0 To into.Count - 1
                        Dim o = j * 4
                        Dim d = BitOperations.PopCount(d0 Xor into.Descriptors(o)) + BitOperations.PopCount(d1 Xor into.Descriptors(o + 1)) +
                                BitOperations.PopCount(d2 Xor into.Descriptors(o + 2)) + BitOperations.PopCount(d3 Xor into.Descriptors(o + 3))
                        If d < bestDistance Then
                            bestDistance = d
                            bestIndex = j
                        End If
                    Next
                    best(i) = bestIndex
                End Sub)
            Return best
        End Function

        ''' <summary>RANSAC mit festem Zufallsstart: die Abbildung mit den meisten tragenden Paaren, bei
        ''' Gleichstand die zuerst gezogene. Gezogen wird vorab in einem Faden, gerechnet parallel.</summary>
        Private Shared Function Ransac(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                       model As AlignmentModel, parallel As ParallelOptions) As (Transform As Double(), Inliers As List(Of Integer))
            Dim random As New Random(RandomSeed)
            Dim sampleSize = If(model = AlignmentModel.Homography, 4, 2)
            Dim iterations = If(model = AlignmentModel.Homography, HomographyIterations, SimilarityIterations)
            Dim samples(iterations - 1)() As Integer
            For iteration = 0 To iterations - 1
                Dim sample(sampleSize - 1) As Integer
                For s = 0 To sampleSize - 1
                    Dim pick As Integer
                    Do
                        pick = random.Next(matches.Count)
                    Loop While Array.IndexOf(sample, pick, 0, s) >= 0
                    sample(s) = pick
                Next
                samples(iteration) = sample
            Next
            Dim candidates(iterations - 1)() As Double
            Dim counts(iterations - 1) As Integer
            Const BlockSize As Integer = 50
            System.Threading.Tasks.Parallel.For(0, (iterations + BlockSize - 1) \ BlockSize, parallel,
                Sub(block)
                    For i = block * BlockSize To Math.Min(iterations, (block + 1) * BlockSize) - 1
                        Dim candidate = If(model = AlignmentModel.Homography,
                                           FitHomography(a, b, matches, samples(i)),
                                           FitSimilarity(a, b, matches, samples(i)))
                        If candidate Is Nothing Then Continue For
                        candidates(i) = candidate
                        counts(i) = NumberOfInliers(a, b, matches, candidate)
                    Next
                End Sub)
            Dim best = 0
            For i = 1 To iterations - 1
                If counts(i) > counts(best) Then best = i
            Next
            If counts(best) = 0 Then Return (Nothing, New List(Of Integer)())
            Return (candidates(best), CountInliers(a, b, matches, candidates(best)))
        End Function

        Private Shared Function NumberOfInliers(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                                transform As Double()) As Integer
            Dim number = 0
            Dim limit = InlierThreshold * InlierThreshold
            For m = 0 To matches.Count - 1
                Dim pair = matches(m)
                Dim p = ImageAlignmentService.MapPoint(transform, a.X(pair.A), a.Y(pair.A))
                Dim dx = p.X - b.X(pair.B), dy = p.Y - b.Y(pair.B)
                If dx * dx + dy * dy <= limit Then number += 1
            Next
            Return number
        End Function

        Private Shared Function CountInliers(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                             transform As Double()) As List(Of Integer)
            Dim inliers As New List(Of Integer)()
            Dim limit = InlierThreshold * InlierThreshold
            For m = 0 To matches.Count - 1
                Dim p = ImageAlignmentService.MapPoint(transform, a.X(matches(m).A), a.Y(matches(m).A))
                Dim dx = p.X - b.X(matches(m).B), dy = p.Y - b.Y(matches(m).B)
                If dx * dx + dy * dy <= limit Then inliers.Add(m)
            Next
            Return inliers
        End Function

        Private Shared Function FitLeastSquares(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                                inliers As List(Of Integer), model As AlignmentModel) As Double()
            Dim chosen = inliers.ToArray()
            Return If(model = AlignmentModel.Homography, FitHomography(a, b, matches, chosen), FitSimilarity(a, b, matches, chosen))
        End Function

        ''' <summary>Aehnlichkeit nach kleinsten Quadraten (als komplexe Zahl: w = s z + t).</summary>
        Private Shared Function FitSimilarity(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                              chosen As Integer()) As Double()
            Dim n = chosen.Length
            If n < 2 Then Return Nothing
            Dim zx = 0.0, zy = 0.0, wx = 0.0, wy = 0.0
            For Each m In chosen
                zx += a.X(matches(m).A) : zy += a.Y(matches(m).A)
                wx += b.X(matches(m).B) : wy += b.Y(matches(m).B)
            Next
            zx /= n : zy /= n : wx /= n : wy /= n
            Dim re = 0.0, im = 0.0, norm = 0.0
            For Each m In chosen
                Dim px = a.X(matches(m).A) - zx, py = a.Y(matches(m).A) - zy
                Dim qx = b.X(matches(m).B) - wx, qy = b.Y(matches(m).B) - wy
                ' konj(p) * q
                re += px * qx + py * qy
                im += px * qy - py * qx
                norm += px * px + py * py
            Next
            If norm < 1.0E-9 Then Return Nothing
            Dim sr = re / norm, si = im / norm
            Dim tx = wx - (sr * zx - si * zy), ty = wy - (si * zx + sr * zy)
            Return {sr, -si, tx, si, sr, ty, 0.0, 0.0, 1.0}
        End Function

        ''' <summary>Homographie nach kleinsten Quadraten (h33 = 1), in um den Schwerpunkt verschobenen und
        ''' auf mittleren Abstand 1 gebrachten Koordinaten.</summary>
        Private Shared Function FitHomography(a As FeatureSet, b As FeatureSet, matches As List(Of (A As Integer, B As Integer)),
                                              chosen As Integer()) As Double()
            Dim n = chosen.Length
            If n < 4 Then Return Nothing
            Dim ax = 0.0, ay = 0.0, bx = 0.0, by = 0.0
            For Each m In chosen
                ax += a.X(matches(m).A) : ay += a.Y(matches(m).A)
                bx += b.X(matches(m).B) : by += b.Y(matches(m).B)
            Next
            ax /= n : ay /= n : bx /= n : by /= n
            Dim sa = 0.0, sb = 0.0
            For Each m In chosen
                sa += Math.Sqrt((a.X(matches(m).A) - ax) ^ 2 + (a.Y(matches(m).A) - ay) ^ 2)
                sb += Math.Sqrt((b.X(matches(m).B) - bx) ^ 2 + (b.Y(matches(m).B) - by) ^ 2)
            Next
            If sa < 1.0E-9 OrElse sb < 1.0E-9 Then Return Nothing
            sa = n / sa : sb = n / sb
            Dim ata(63) As Double
            Dim atb(7) As Double
            For Each m In chosen
                Dim x = (a.X(matches(m).A) - ax) * sa, y = (a.Y(matches(m).A) - ay) * sa
                Dim u = (b.X(matches(m).B) - bx) * sb, v = (b.Y(matches(m).B) - by) * sb
                Dim r1 = {x, y, 1.0, 0.0, 0.0, 0.0, -u * x, -u * y}
                Dim r2 = {0.0, 0.0, 0.0, x, y, 1.0, -v * x, -v * y}
                For i = 0 To 7
                    For j = 0 To 7
                        ata(i * 8 + j) += r1(i) * r1(j) + r2(i) * r2(j)
                    Next
                    atb(i) += r1(i) * u + r2(i) * v
                Next
            Next
            Dim h = SolveLinear(ata, atb, 8)
            If h Is Nothing Then Return Nothing
            Dim normalized = {h(0), h(1), h(2), h(3), h(4), h(5), h(6), h(7), 1.0}
            ' Zurueck: T = Nb^-1 * H * Na.
            Dim na = {sa, 0.0, -sa * ax, 0.0, sa, -sa * ay, 0.0, 0.0, 1.0}
            Dim inverseNb = {1 / sb, 0.0, bx, 0.0, 1 / sb, by, 0.0, 0.0, 1.0}
            Dim t = ImageAlignmentService.Compose(ImageAlignmentService.Compose(na, normalized), inverseNb)
            If Math.Abs(t(8)) < 1.0E-12 Then Return Nothing
            For i = 0 To 8
                t(i) /= t(8)
                If Not Double.IsFinite(t(i)) Then Return Nothing
            Next
            Return t
        End Function

        ''' <summary>Gauss mit Spaltenpivot; Nothing bei singulaerer Matrix.</summary>
        Private Shared Function SolveLinear(matrix As Double(), vector As Double(), n As Integer) As Double()
            Dim m = CType(matrix.Clone(), Double())
            Dim v = CType(vector.Clone(), Double())
            For col = 0 To n - 1
                Dim pivot = col
                For row = col + 1 To n - 1
                    If Math.Abs(m(row * n + col)) > Math.Abs(m(pivot * n + col)) Then pivot = row
                Next
                If Math.Abs(m(pivot * n + col)) < 1.0E-12 Then Return Nothing
                If pivot <> col Then
                    For k = 0 To n - 1
                        Dim swap = m(col * n + k) : m(col * n + k) = m(pivot * n + k) : m(pivot * n + k) = swap
                    Next
                    Dim sv = v(col) : v(col) = v(pivot) : v(pivot) = sv
                End If
                For row = col + 1 To n - 1
                    Dim factor = m(row * n + col) / m(col * n + col)
                    For k = col To n - 1
                        m(row * n + k) -= factor * m(col * n + k)
                    Next
                    v(row) -= factor * v(col)
                Next
            Next
            Dim x(n - 1) As Double
            For row = n - 1 To 0 Step -1
                Dim sum = v(row)
                For k = row + 1 To n - 1
                    sum -= m(row * n + k) * x(k)
                Next
                x(row) = sum / m(row * n + row)
            Next
            Return x
        End Function

        ''' <summary>256 Vergleichspaare, normalverteilt um die Mitte (Sigma 31/5, im Radius
        ''' <see cref="PatternRadius"/>), fester Zufallsstart; je Richtungsstufe gedreht und gerundet.</summary>
        Private Shared Function BuildPatterns() As Integer()()
            Dim random As New Random(RandomSeed)
            Dim base(255) As (X1 As Double, Y1 As Double, X2 As Double, Y2 As Double)
            Dim sigma = 31.0 / 5.0
            Dim limit = (PatternRadius - 1.0) * (PatternRadius - 1.0)
            Dim nextPoint = Function() As (X As Double, Y As Double)
                                Do
                                    Dim u1 = 1.0 - random.NextDouble(), u2 = random.NextDouble()
                                    Dim r = Math.Sqrt(-2.0 * Math.Log(u1)) * sigma
                                    Dim px = r * Math.Cos(2 * Math.PI * u2), py = r * Math.Sin(2 * Math.PI * u2)
                                    If px * px + py * py <= limit Then Return (px, py)
                                Loop
                            End Function
            For i = 0 To 255
                Dim p = nextPoint(), q = nextPoint()
                base(i) = (p.X, p.Y, q.X, q.Y)
            Next
            Dim patterns(AngleBins - 1)() As Integer
            For bin = 0 To AngleBins - 1
                Dim angle = bin * 2 * Math.PI / AngleBins
                Dim c = Math.Cos(angle), s = Math.Sin(angle)
                Dim pattern(255 * 4 + 3) As Integer
                For i = 0 To 255
                    pattern(i * 4) = CInt(Math.Round(c * base(i).X1 - s * base(i).Y1))
                    pattern(i * 4 + 1) = CInt(Math.Round(s * base(i).X1 + c * base(i).Y1))
                    pattern(i * 4 + 2) = CInt(Math.Round(c * base(i).X2 - s * base(i).Y2))
                    pattern(i * 4 + 3) = CInt(Math.Round(s * base(i).X2 + c * base(i).Y2))
                Next
                patterns(bin) = pattern
            Next
            Return patterns
        End Function
    End Class

End Namespace
