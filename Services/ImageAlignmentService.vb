Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Numerics
Imports System.Runtime.Intrinsics
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Wie eine Aufnahme auf die Bezugsaufnahme abgebildet wird, vom einfachsten zum
    ''' allgemeinsten Modell. Die Werte stehen im Bericht; nicht umnummerieren.</summary>
    Public Enum AlignmentModel
        ''' <summary>Keine Bewegung.</summary>
        Identity = 0
        ''' <summary>Verschiebung.</summary>
        Translation = 1
        ''' <summary>Verschiebung, Drehung und gleicher Massstab in beiden Richtungen.</summary>
        Similarity = 2
        ''' <summary>Dazu Scherung und verschiedener Massstab.</summary>
        Affine = 3
        ''' <summary>Perspektive (acht Freiheitsgrade).</summary>
        Homography = 4
    End Enum

    ''' <summary>Ein einkanaliges Bild fuer die Ausrichtung: logarithmische Helligkeit, NaN wo nicht
    ''' nutzbar (gesaettigt, zu dunkel, ausserhalb), mit seiner Pyramide.</summary>
    Public NotInheritable Class AlignmentImage
        Public ReadOnly Property Levels As New List(Of (Width As Integer, Height As Integer, Values As Single()))()

        Public ReadOnly Property Width As Integer
            Get
                Return Levels(0).Width
            End Get
        End Property

        Public ReadOnly Property Height As Integer
            Get
                Return Levels(0).Height
            End Get
        End Property

        ''' <summary>Merkmale je Stufe und Verfahren (FeatureAlignment), einmal je Bild gerechnet.</summary>
        Friend ReadOnly Property FeatureCache As New Dictionary(Of Integer, FeatureAlignment.FeatureSet)()
    End Class

    ''' <summary>Das Ergebnis von <see cref="ImageAlignmentService.Align"/>.</summary>
    Public NotInheritable Class AlignmentResult
        ''' <summary>Das gewaehlte Modell.</summary>
        Public Property Model As AlignmentModel
        ''' <summary>3 x 3 zeilenweise, bildet einen Punkt (x, y) der Bezugsaufnahme in vollen Punkten
        ''' auf den Punkt der Aufnahme ab, der dasselbe zeigt.</summary>
        Public Property Transform As Double() = ImageAlignmentService.IdentityTransform()
        ''' <summary>Die Abbildung des allgemeinsten aufgegangenen Modells, wie gerechnet: nicht auf ein
        ''' einfacheres Modell und nicht auf "keine Bewegung" gerundet. Eine Kette von Aufnahmen verknuepft
        ''' diese (<see cref="Transform"/> liesse je Glied bis zu <see cref="ImageAlignmentService.ModelTolerance"/>
        ''' Punkte weg, und die Reste summieren sich).</summary>
        Public Property UnroundedTransform As Double() = ImageAlignmentService.IdentityTransform()
        ''' <summary>Ist die Rechnung aufgegangen? Sonst gilt <see cref="Transform"/> nicht.</summary>
        Public Property Converged As Boolean
        ''' <summary>Je Modell die groesste Verschiebung einer Bildecke gegen das allgemeinste
        ''' aufgegangene Modell, in Punkten; NaN ohne Ergebnis.</summary>
        Public Property CornerDifference As New Dictionary(Of AlignmentModel, Double)()
        ''' <summary>Groesste Verschiebung einer Bildecke durch <see cref="Transform"/>, in Punkten.</summary>
        Public Property CornerShift As Double
        ''' <summary>Robuste Streuung des Rests (logarithmische Helligkeit) am Ende.</summary>
        Public Property ResidualSigma As Double = Double.NaN
        ''' <summary>Kam die Abbildung ueber die Startschaetzung aus den Merkmalen zustande, weil die
        ''' Rechnung ohne sie scheiterte oder den Merkmalen widersprach?</summary>
        Public Property ByFeatures As Boolean
        ''' <summary>Die Merkmalsschaetzung der Gegenprobe (<see cref="ImageAlignmentService.AlignChecked"/>);
        ''' Nothing ohne.</summary>
        Public Property Features As FeatureEstimate
    End Class

    ''' <summary>
    ''' Ausrichtung zweier Aufnahmen derselben Szene (Plan ZUSAMMENFUEGEN.md, Stufe 3), als Baustein fuer
    ''' HDR aus der Hand und spaeter Fokusstapel und Panorama.
    '''
    ''' BELICHTUNGSUNABHAENGIG: gerechnet wird auf der logarithmischen Helligkeit (Gruen). Eine andere
    ''' Belichtung ist dort ein fester Summand, und den schaetzt die Rechnung als eigenen Wert mit.
    ''' Gesaettigte und zu dunkle Punkte sind NaN und zaehlen nicht.
    '''
    ''' VERFAHREN: Lucas-Kanade (Gauss-Newton, vorwaerts additiv) auf einer Pyramide aus 2 x 2
    ''' gemittelten Stufen, von grob nach fein, je Stufe hoechstens 400.000 Stichproben auf festem Raster.
    ''' Gerechnet wird in normierten Koordinaten (Bildmitte 0, halbe laengere Seite 1), damit dieselben
    ''' Werte auf jeder Stufe gelten. Ausreisser (Bewegung, Kanten mit Parallaxe) daempft ein Gewicht
    ''' nach Huber mit der Schwelle 2,5 mal der robusten Streuung des vorigen Durchgangs.
    '''
    ''' MODELLWAHL: Verschiebung, Aehnlichkeit, Affinitaet und Homographie werden je fuer sich gerechnet,
    ''' jedes vom vorigen aus gestartet. Es gilt das einfachste, dessen Bildecken weniger als
    ''' <see cref="ModelTolerance"/> Punkte von denen des allgemeinsten aufgegangenen Modells abweichen;
    ''' bewegt es keine Ecke um mehr als <see cref="IdentityTolerance"/>, gilt keine Bewegung. So bleibt
    ''' eine Reihe vom Stativ, wie sie war.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: jede Summe entsteht je Zeile und wird in Zeilenfolge
    ''' addiert; der Median der Reste kommt aus einer sortierten Liste in Zeilenfolge.
    ''' </summary>
    Public NotInheritable Class ImageAlignmentService

        Private Sub New()
        End Sub

        ''' <summary>So weit duerfen die Bildecken eines einfacheren Modells von denen des allgemeinsten
        ''' abweichen, damit das einfachere gilt (Punkte).</summary>
        Public Const ModelTolerance As Double = 0.5
        ''' <summary>Bewegt ein Modell keine Ecke weiter, gilt keine Bewegung (Punkte).</summary>
        Public Const IdentityTolerance As Double = 0.3
        ''' <summary>Weiter als dieser Anteil der laengeren Seite darf keine Ecke wandern; sonst gilt die
        ''' Rechnung als gescheitert.</summary>
        Public Const MaxCornerTravel As Double = 0.08
        Private Const MaxSamplesPerLevel As Integer = 400000
        Private Const CoarsestSide As Integer = 48
        Private Const MaxIterations As Integer = 12

        Public Shared Function IdentityTransform() As Double()
            Return {1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0}
        End Function

        ''' <summary>Logarithmische Helligkeit des Gruens eines Kamera-RGB (drei Werte je Punkt) mal
        ''' <paramref name="factor"/>, NaN wo ein Kanal <paramref name="saturation"/> erreicht oder das
        ''' Gruen unter <paramref name="floor"/> liegt, samt Pyramide.</summary>
        Public Shared Function BuildImage(pixels As Single(), width As Integer, height As Integer,
                                          Optional factor As Double = 1.0,
                                          Optional saturation As Single = 0.95F,
                                          Optional floor As Single = 0.003F,
                                          Optional parallel As ParallelOptions = Nothing) As AlignmentImage
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim values = GC.AllocateUninitializedArray(Of Single)(CInt(CLng(width) * height))
            Dim logFactor = Math.Log(factor)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim o = p * 3
                        Dim g = pixels(o + 1)
                        If pixels(o) >= saturation OrElse g >= saturation OrElse pixels(o + 2) >= saturation OrElse g < floor Then
                            values(p) = Single.NaN
                        Else
                            values(p) = CSng(Math.Log(g) + logFactor)
                        End If
                    Next
                End Sub)
            Return FromValues(values, width, height, parallel)
        End Function

        ''' <summary>Pyramide ueber fertige Werte (NaN = nicht nutzbar).</summary>
        Public Shared Function FromValues(values As Single(), width As Integer, height As Integer,
                                          Optional parallel As ParallelOptions = Nothing) As AlignmentImage
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim image As New AlignmentImage()
            image.Levels.Add((width, height, values))
            Dim w = width, h = height
            Dim current = values
            While Math.Min(w, h) \ 2 >= CoarsestSide
                Dim nw = w \ 2, nh = h \ 2
                Dim next1 = GC.AllocateUninitializedArray(Of Single)(nw * nh)
                Dim source = current
                Dim sw = w
                System.Threading.Tasks.Parallel.For(0, nh, parallel,
                    Sub(y)
                        For x = 0 To nw - 1
                            Dim sum = 0.0
                            Dim n = 0
                            For dy = 0 To 1
                                For dx = 0 To 1
                                    Dim v = source((y * 2 + dy) * sw + x * 2 + dx)
                                    If Not Single.IsNaN(v) Then sum += v : n += 1
                                Next
                            Next
                            next1(y * nw + x) = If(n >= 3, CSng(sum / n), Single.NaN)
                        Next
                    End Sub)
                image.Levels.Add((nw, nh, next1))
                current = next1
                w = nw : h = nh
            End While
            Return image
        End Function

        ''' <summary>Richtet <paramref name="frame"/> auf <paramref name="reference"/> aus, gestartet
        ''' bei einer Verschiebung in ganzen Punkten (etwa aus einer groben Suche).</summary>
        ''' <param name="mostGeneral">Das allgemeinste Modell, das versucht wird.</param>
        ''' <param name="startTransform">Eine ganze Abbildung als Start (in vollen Punkten, etwa aus den
        ''' Merkmalen); dann ohne grobe Suche, jedes Modell von ihr aus, und die Ecken duerfen sich bis
        ''' <see cref="MaxCornerTravel"/> von ihr entfernen statt vom Bild.</param>
        Public Shared Function Align(reference As AlignmentImage, frame As AlignmentImage,
                                     initialShiftX As Double, initialShiftY As Double,
                                     Optional mostGeneral As AlignmentModel = AlignmentModel.Homography,
                                     Optional parallel As ParallelOptions = Nothing,
                                     Optional coarseSearch As Integer = 0,
                                     Optional startTransform As Double() = Nothing) As AlignmentResult
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim result As New AlignmentResult()
            If reference Is Nothing OrElse frame Is Nothing OrElse reference.Width <> frame.Width OrElse reference.Height <> frame.Height Then Return result
            Dim norm = Math.Max(reference.Width, reference.Height) / 2.0
            ' Ein Startwert ohne Zahl (NaN, unendlich) traegt nichts; dann ab der Mitte.
            If Not Double.IsFinite(initialShiftX) Then initialShiftX = 0.0
            If Not Double.IsFinite(initialShiftY) Then initialShiftY = 0.0
            Dim fits As New Dictionary(Of AlignmentModel, (Parameters As Double(), Sigma As Double))()
            Try
                Dim hasStart = startTransform IsNot Nothing
                ' Groessere Versaetze: erst eine Suche auf der groebsten Stufe um den Startwert.
                If coarseSearch > 0 AndAlso Not hasStart Then
                    Dim found = CoarseShift(reference, frame, initialShiftX, initialShiftY, coarseSearch, parallel)
                    initialShiftX = found.X
                    initialShiftY = found.Y
                End If
                Dim start = IdentityParameters()
                If hasStart Then
                    start = FromPixelTransform(startTransform, reference.Width, reference.Height)
                    If start Is Nothing Then Return result
                Else
                    start(2) = initialShiftX / norm
                    start(5) = initialShiftY / norm
                End If
                Dim travelOrigin = If(hasStart, start, IdentityParameters())
                Dim previous = start
                For Each model In {AlignmentModel.Translation, AlignmentModel.Similarity, AlignmentModel.Affine, AlignmentModel.Homography}
                    If model > mostGeneral Then Exit For
                    ' Mit ganzer Startabbildung beginnt jedes Modell bei ihr; ein einfacheres, das sie nicht
                    ' abbilden kann (etwa die Verschiebung bei einer Drehung), faellt nur aus.
                    Dim fit = FitModel(reference, frame, model, If(hasStart, start, previous), parallel)
                    If fit.Parameters Is Nothing Then
                        If hasStart Then Continue For
                        Exit For
                    End If
                    ' Eine Rechnung, deren Ecken zu weit wandern, ist keine Ausrichtung mehr.
                    If MaxCornerDistance(travelOrigin, fit.Parameters, reference.Width, reference.Height) > MaxCornerTravel * norm * 2 Then
                        If hasStart Then Continue For
                        Exit For
                    End If
                    fits(model) = fit
                    previous = fit.Parameters
                Next
            Catch ex As Exception When IsArithmeticFailure(ex)
                ' Eine Rechnung, die aus dem Zahlenbereich laeuft, ist ein Fehlschlag wie eine, die nicht
                ' aufgeht: nicht ausgerichtet zurueck, der Aufrufer bleibt bei der Verschiebung (HDR)
                ' oder der vorigen Abbildung (Fokusstapel), statt den ganzen Lauf abzubrechen.
                DiagnosticLogService.LogException("ImageAlignment.Align", ex)
                Return result
            End Try
            If fits.Count = 0 Then Return result
            Dim best = fits.Keys.Max()
            Dim chosen = best
            For Each model In fits.Keys.OrderBy(Function(m) m)
                Dim difference = MaxCornerDistance(fits(model).Parameters, fits(best).Parameters, reference.Width, reference.Height)
                result.CornerDifference(model) = difference
            Next
            For Each model In fits.Keys.OrderBy(Function(m) m)
                If result.CornerDifference(model) < ModelTolerance Then
                    chosen = model
                    Exit For
                End If
            Next
            Dim parameters = fits(chosen).Parameters
            result.CornerShift = MaxCornerDistance(IdentityParameters(), parameters, reference.Width, reference.Height)
            result.Converged = True
            result.ResidualSigma = fits(chosen).Sigma
            result.UnroundedTransform = ToPixelTransform(fits(best).Parameters, reference.Width, reference.Height)
            If result.CornerShift < IdentityTolerance Then
                result.Model = AlignmentModel.Identity
                result.Transform = IdentityTransform()
            Else
                result.Model = chosen
                result.Transform = ToPixelTransform(parameters, reference.Width, reference.Height)
            End If
            Return result
        End Function

        ''' <summary><see cref="Align"/> mit Gegenprobe ueber Merkmale (<see cref="FeatureAlignment"/>):
        ''' Erklaert das Ergebnis die tragenden Paare einer sicheren Merkmalsschaetzung, bleibt es
        ''' unveraendert (bitgleich zu <see cref="Align"/>). Scheitert die Rechnung oder widerspricht sie
        ''' den Merkmalen (ein Versatz jenseits der groben Suche laesst sie auf einer falschen Stelle
        ''' aufgehen), wird von der Merkmalsschaetzung aus neu verfeinert. Das gilt, wenn es aufgeht, den
        ''' Merkmalen entspricht und, falls die erste Rechnung aufgegangen war, einen kleineren Rest hat;
        ''' sonst bleibt es bei <see cref="Align"/>, ebenso ohne sichere Schaetzung.</summary>
        Public Shared Function AlignChecked(reference As AlignmentImage, frame As AlignmentImage,
                                            initialShiftX As Double, initialShiftY As Double,
                                            Optional mostGeneral As AlignmentModel = AlignmentModel.Homography,
                                            Optional parallel As ParallelOptions = Nothing,
                                            Optional coarseSearch As Integer = 0) As AlignmentResult
            If reference Is Nothing OrElse frame Is Nothing OrElse reference.Width <> frame.Width OrElse reference.Height <> frame.Height Then
                Return Align(reference, frame, initialShiftX, initialShiftY, mostGeneral, parallel, coarseSearch)
            End If
            ' Die Merkmale haengen nicht an der ersten Rechnung und laufen neben ihr: beide lasten die Kerne allein
            ' nicht aus.
            Dim estimating = Task.Run(Function() FeatureAlignment.Estimate(reference, frame, mostGeneral, parallel))
            Dim aligned As AlignmentResult = Nothing
            Try
                aligned = Align(reference, frame, initialShiftX, initialShiftY, mostGeneral, parallel, coarseSearch)
            Finally
                ' Auch nach Abbruch oder Fehler laeuft nichts weiter.
                Task.WaitAny(estimating)
            End Try
            Dim estimate As FeatureEstimate = Nothing
            Try
                estimate = estimating.GetAwaiter().GetResult()
            Catch ex As Exception When IsArithmeticFailure(ex)
                DiagnosticLogService.LogException("ImageAlignment.Features", ex)
            End Try
            aligned.Features = estimate
            If estimate Is Nothing OrElse Not estimate.Confident Then Return aligned
            If aligned.Converged AndAlso FeatureAlignment.Agrees(estimate, aligned.Transform) Then Return aligned
            Dim refined = Align(reference, frame, 0, 0, mostGeneral, parallel, startTransform:=estimate.Transform)
            refined.Features = estimate
            refined.ByFeatures = True
            If Not refined.Converged OrElse Not FeatureAlignment.Agrees(estimate, refined.Transform) Then Return aligned
            ' War die erste Rechnung aufgegangen, entscheidet der Rest der Bildpunkte: nur ein kleinerer
            ' ersetzt sie (gemessen: eine Belichtungsreihe vom Stativ bekam sonst aus falschen Paaren eine
            ' Homographie mit 188 Punkten Eckenweg).
            If aligned.Converged AndAlso Not (refined.ResidualSigma < aligned.ResidualSigma) Then Return aligned
            Return refined
        End Function

        ''' <summary>So weit muss die Homographie den Rest der Bildpunkte gegen die Aehnlichkeit druecken ...</summary>
        Private Const PerspectiveResidualShare As Double = 0.985
        ''' <summary>... und den mittleren Abstand der tragenden Merkmalspaare, damit sie gilt.</summary>
        Private Const PerspectiveDistanceShare As Double = 0.97
        ''' <summary>Weniger Unterschied an den Ecken (Punkte) lohnt das Wagnis der freieren Rechnung nicht.</summary>
        Private Const PerspectiveMinimumCorner As Double = 3.0

        ''' <summary>Nachbarn eines Fokusstapels: <see cref="AlignChecked"/> mit der Aehnlichkeit, und die
        ''' Homographie nur, wenn sie belegt ist (eine Kamera in der Hand kippt).
        '''
        ''' WARUM NICHT IMMER: die wandernde Schaerfe zieht an den freien Werten der Homographie. An Makroreihen
        ''' vom Stativ weicht sie je Paar um 3 bis 37 Punkte an den Ecken ab, ueber die Kette bis 158, ohne dass
        ''' der Rest kleiner wird. Belegt ist sie, wenn sie den Rest der Bildpunkte senkt UND die Merkmalspaare,
        ''' von denen die Bildrechnung nichts weiss, naeher trifft. Gemessen: an einer Freihandreihe 13 von
        ''' 14 Paaren, an 13 Stativ- und Makroreihen mit 350 Paaren keines. Ohne Beleg bitgleich zu
        ''' <see cref="AlignChecked"/>.</summary>
        Public Shared Function AlignNeighbors(reference As AlignmentImage, frame As AlignmentImage,
                                              Optional parallel As ParallelOptions = Nothing,
                                              Optional coarseSearch As Integer = 0) As AlignmentResult
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim aligned = AlignChecked(reference, frame, 0, 0, AlignmentModel.Similarity, parallel, coarseSearch)
            If Not aligned.Converged OrElse aligned.Features Is Nothing Then Return aligned
            Try
                Dim estimate = FeatureAlignment.Estimate(reference, frame, AlignmentModel.Homography, parallel)
                If estimate Is Nothing OrElse Not estimate.Confident Then Return aligned
                Dim width = reference.Width, height = reference.Height
                Dim start = FromPixelTransform(aligned.UnroundedTransform, width, height)
                If start Is Nothing Then Return aligned
                Dim fit = FitModel(reference, frame, AlignmentModel.Homography, start, parallel)
                If fit.Parameters Is Nothing OrElse Not (fit.Sigma < PerspectiveResidualShare * aligned.ResidualSigma) Then Return aligned
                Dim difference = MaxCornerDistance(start, fit.Parameters, width, height)
                If difference < PerspectiveMinimumCorner OrElse difference > MaxCornerTravel * Math.Max(width, height) Then Return aligned
                Dim transform = ToPixelTransform(fit.Parameters, width, height)
                If Not FeatureAlignment.IsPlausible(transform, width, height) OrElse
                   Not (FeatureAlignment.MedianDistance(estimate, transform) < PerspectiveDistanceShare * FeatureAlignment.MedianDistance(estimate, aligned.UnroundedTransform)) Then Return aligned
                Return New AlignmentResult With {
                    .Model = AlignmentModel.Homography, .Transform = transform, .UnroundedTransform = transform, .Converged = True,
                    .CornerShift = MaxCornerDistance(IdentityParameters(), fit.Parameters, width, height),
                    .ResidualSigma = fit.Sigma, .ByFeatures = aligned.ByFeatures, .Features = estimate}
            Catch ex As Exception When IsArithmeticFailure(ex)
                DiagnosticLogService.LogException("ImageAlignment.Perspective", ex)
                Return aligned
            End Try
        End Function

        ''' <summary>Ist die Ausnahme ein Rechenfehler (Ueberlauf, Division), auch eingewickelt aus
        ''' einem Parallel.For?</summary>
        Private Shared Function IsArithmeticFailure(ex As Exception) As Boolean
            Dim aggregate = TryCast(ex, AggregateException)
            If aggregate IsNot Nothing Then Return aggregate.Flatten().InnerExceptions.All(Function(inner) TypeOf inner Is ArithmeticException)
            Return TypeOf ex Is ArithmeticException
        End Function

        ''' <summary>Sucht auf der groebsten Stufe der Pyramide die Verschiebung mit der kleinsten Streuung
        ''' des Unterschieds (blind fuer den Helligkeitsversatz), in einem Quadrat von
        ''' +-<paramref name="radius"/> Punkten dieser Stufe um den Startwert; zurueck in vollen Punkten.
        ''' Lucas-Kanade allein faengt nur Versaetze von wenigen Punkten der groebsten Stufe; so reicht
        ''' die Ausrichtung bei 5000 Punkten Breite und sechs Stufen +-radius mal 64 Punkte weit.</summary>
        Friend Shared Function CoarseShift(reference As AlignmentImage, frame As AlignmentImage, startX As Double, startY As Double,
                                           radius As Integer, parallel As ParallelOptions) As (X As Double, Y As Double)
            Dim level = reference.Levels.Count - 1
            Dim r = reference.Levels(level), f = frame.Levels(level)
            Dim factor = 1 << level
            Dim cx = CInt(Math.Round(startX / factor)), cy = CInt(Math.Round(startY / factor))
            Dim bestCost = Double.MaxValue
            Dim best = (cx, cy)
            Dim mostOverlap = 0L
            Dim results As New List(Of (Dx As Integer, Dy As Integer, Cost As Double, Count As Long))()
            For dy = cy - radius To cy + radius
                For dx = cx - radius To cx + radius
                    Dim sum = 0.0, square = 0.0
                    Dim n = 0L
                    For y = 0 To r.Height - 1
                        Dim sy = y + dy
                        If sy < 0 OrElse sy >= f.Height Then Continue For
                        For x = 0 To r.Width - 1
                            Dim sx = x + dx
                            If sx < 0 OrElse sx >= f.Width Then Continue For
                            Dim a = r.Values(y * r.Width + x), b = f.Values(sy * f.Width + sx)
                            If Single.IsNaN(a) OrElse Single.IsNaN(b) Then Continue For
                            Dim d = CDbl(b) - a
                            sum += d : square += d * d : n += 1
                        Next
                    Next
                    If n = 0 Then Continue For
                    Dim mean = sum / n
                    results.Add((dx, dy, square / n - mean * mean, n))
                    mostOverlap = Math.Max(mostOverlap, n)
                Next
            Next
            ' Wenig Ueberdeckung zaehlt nicht: unter der Haelfte der groessten.
            For Each candidate In results
                If candidate.Count * 2 < mostOverlap Then Continue For
                If candidate.Cost < bestCost Then
                    bestCost = candidate.Cost
                    best = (candidate.Dx, candidate.Dy)
                End If
            Next
            If bestCost = Double.MaxValue Then Return (startX, startY)
            Return (best.Item1 * CDbl(factor), best.Item2 * CDbl(factor))
        End Function

        ''' <summary>Verknuepft zwei Abbildungen: erst <paramref name="first"/>, dann
        ''' <paramref name="second"/> (beide 3 x 3 in Punkten).</summary>
        Public Shared Function Compose(first As Double(), second As Double()) As Double()
            Return Multiply(second, first)
        End Function

        ''' <summary>Die acht Werte der Homographie in normierten Koordinaten: a, b, c, d, e, f, g, h mit
        ''' x' = ((1+a)u + b v + c) / w, y' = (d u + (1+e) v + f) / w, w = g u + h v + 1.</summary>
        Private Shared Function IdentityParameters() As Double()
            Return New Double(7) {}
        End Function

        ''' <summary>Je Modell die Basis: welche Richtungen der acht Werte es bewegt (Spalten).</summary>
        Private Shared Function ModelBasis(model As AlignmentModel) As Double(,)
            Select Case model
                Case AlignmentModel.Translation
                    Dim m(7, 1) As Double
                    m(2, 0) = 1 : m(5, 1) = 1
                    Return m
                Case AlignmentModel.Similarity
                    ' (1+s)u - r v + c, r u + (1+s) v + f
                    Dim m(7, 3) As Double
                    m(0, 0) = 1 : m(4, 0) = 1
                    m(1, 1) = -1 : m(3, 1) = 1
                    m(2, 2) = 1 : m(5, 3) = 1
                    Return m
                Case AlignmentModel.Affine
                    Dim m(7, 5) As Double
                    For i = 0 To 5
                        m(i, i) = 1
                    Next
                    Return m
                Case Else
                    Dim m(7, 7) As Double
                    For i = 0 To 7
                        m(i, i) = 1
                    Next
                    Return m
            End Select
        End Function

        ''' <summary>Rechnet ein Modell ueber alle Stufen, von grob nach fein. Nothing, wenn es nicht
        ''' aufgeht (zu wenig Punkte, singulaere Gleichung).</summary>
        Private Shared Function FitModel(reference As AlignmentImage, frame As AlignmentImage, model As AlignmentModel,
                                         start As Double(), parallel As ParallelOptions) As (Parameters As Double(), Sigma As Double)
            Dim basis = ModelBasis(model)
            Dim k = basis.GetLength(1)
            ' Startwerte auf das Modell bringen: was es nicht bewegen kann, faellt auf null.
            Dim p = ProjectToModel(start, model)
            Dim offset = 0.0
            Dim fullWidth = reference.Width, fullHeight = reference.Height
            Dim norm = Math.Max(fullWidth, fullHeight) / 2.0
            Dim sigma = Double.NaN
            For level = reference.Levels.Count - 1 To 0 Step -1
                Dim refLevel = reference.Levels(level)
                Dim frameLevel = frame.Levels(level)
                Dim scale = (1 << level) / norm
                Dim offsetX = (0.5 * (1 << level) - 0.5 - (fullWidth - 1) / 2.0) / norm
                Dim offsetY = (0.5 * (1 << level) - 0.5 - (fullHeight - 1) / 2.0) / norm
                Dim stride = CInt(Math.Max(1.0, Math.Ceiling(Math.Sqrt(CDbl(refLevel.Width) * refLevel.Height / MaxSamplesPerLevel))))
                Dim threshold = Double.PositiveInfinity
                ' Ein Feld fuer alle Durchgaenge der Stufe: ein Lauf macht einige Tausend, und jedes Mal neue
                ' Listen kosteten mehr als das Rechnen darauf.
                Dim residuals(((refLevel.Width + stride - 1) \ stride) * ((refLevel.Height + stride - 1) \ stride) - 1) As Single
                For iteration = 1 To MaxIterations
                    Dim pass = Accumulate(refLevel, frameLevel, p, offset, basis, scale, offsetX, offsetY, stride, threshold, residuals, parallel)
                    If pass.Count < 200 Then Return (Nothing, Double.NaN)
                    sigma = pass.Sigma
                    threshold = 2.5 * Math.Max(pass.Sigma, 0.001)
                    Dim delta = Solve(pass.Matrix, pass.Vector, k + 1)
                    If delta Is Nothing Then Return (Nothing, Double.NaN)
                    Dim before = CType(p.Clone(), Double())
                    For i = 0 To 7
                        For j = 0 To k - 1
                            p(i) += basis(i, j) * delta(j)
                        Next
                    Next
                    offset += delta(k)
                    For Each v In p
                        If Double.IsNaN(v) OrElse Double.IsInfinity(v) Then Return (Nothing, Double.NaN)
                    Next
                    ' Fertig, wenn sich keine Ecke mehr um 0,05 Punkte dieser Stufe bewegt.
                    If MaxCornerDistance(before, p, fullWidth, fullHeight) < 0.05 * (1 << level) Then Exit For
                Next
            Next
            Return (p, sigma)
        End Function

        Private Shared Function ProjectToModel(source As Double(), model As AlignmentModel) As Double()
            Dim p = New Double(7) {}
            p(2) = source(2) : p(5) = source(5)
            If model >= AlignmentModel.Similarity Then
                Dim s = (source(0) + source(4)) / 2.0, r = (source(3) - source(1)) / 2.0
                p(0) = s : p(4) = s : p(1) = -r : p(3) = r
            End If
            If model >= AlignmentModel.Affine Then
                p(0) = source(0) : p(1) = source(1) : p(3) = source(3) : p(4) = source(4)
            End If
            If model = AlignmentModel.Homography Then
                p(6) = source(6) : p(7) = source(7)
            End If
            Return p
        End Function

        ''' <summary>Ein Durchgang ueber die Stichproben einer Stufe: Normalgleichung (Matrix und Vektor
        ''' fuer die Werte des Modells und den Helligkeitsversatz) und die robuste Streuung des Rests.
        ''' <paramref name="residuals"/> ist ein Hilfsfeld mit einem Platz je Stichprobe.
        '''
        ''' DIE HOMOGRAPHIE HAT EINEN EIGENEN WEG: ihre Basis ist die Einheitsmatrix, die acht Ableitungen sind also schon
        ''' die Spalten. Je Stichprobe dieselben Rechnungen in derselben Reihenfolge wie auf dem allgemeinen Weg, nur
        ''' vier auf einmal und die Summen in festen Variablen statt in einem Feld; das Ergebnis ist bitgleich, bei gut
        ''' der halben Rechenzeit.</summary>
        Private Shared Function Accumulate(refLevel As (Width As Integer, Height As Integer, Values As Single()),
                                           frameLevel As (Width As Integer, Height As Integer, Values As Single()),
                                           p As Double(), offset As Double, basis As Double(,),
                                           scale As Double, offsetX As Double, offsetY As Double, stride As Integer,
                                           threshold As Double, residuals As Single(), parallel As ParallelOptions) As (Matrix As Double(), Vector As Double(), Count As Long, Sigma As Double)
            Dim k = basis.GetLength(1)
            Dim n = k + 1
            Dim rows = (refLevel.Height + stride - 1) \ stride
            Dim matrices = New Double(rows - 1)() {}
            Dim vectors = New Double(rows - 1)() {}
            Dim counts(rows - 1) As Integer
            Dim w = refLevel.Width, h = refLevel.Height
            Dim columns = (w + stride - 1) \ stride
            Dim fw = frameLevel.Width, fh = frameLevel.Height
            Dim fv = frameLevel.Values, rv = refLevel.Values
            ' Die Zeilen der Matrix auf ganze Vektoren aufgefuellt; je Eintrag dieselbe Rechnung wie einzeln.
            Dim lanes = System.Numerics.Vector(Of Double).Count
            Dim blocks = (n + lanes - 1) \ lanes
            ' Die meisten Eintraege der Basis sind null: je Spalte nur die anderen.
            Dim used = Enumerable.Range(0, k).Select(Function(j) Enumerable.Range(0, 8).Where(Function(i) basis(i, j) <> 0.0).ToArray()).ToArray()
            Dim factors = Enumerable.Range(0, k).Select(Function(j) used(j).Select(Function(i) basis(i, j)).ToArray()).ToArray()
            ' Ohne Perspektive ist der Nenner immer genau 1, und durch ihn zu teilen aendert nichts.
            Dim flat = p(6) = 0.0 AndAlso p(7) = 0.0, needsPerspective = used.Any(Function(places) places.Contains(6) OrElse places.Contains(7))
            Dim isHomography = k = 8
            Dim p0 = p(0), p1 = p(1), p2 = p(2), p3 = p(3), p4 = p(4), p5 = p(5), p6 = p(6), p7 = p(7)
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    Dim y = row * stride
                    Dim a(n * blocks - 1) As System.Numerics.Vector(Of Double)
                    Dim g(n - 1) As Double
                    Dim jh(7) As Double
                    Dim jq(blocks * lanes - 1) As Double
                    Dim jqBlocks(blocks - 1) As System.Numerics.Vector(Of Double)
                    Dim first = row * columns
                    Dim count = 0
                    ' Nur Homographie: je Zeile der Matrix die Spalten 0 bis 3 (Low) und 4 bis 7 (High), dazu die letzte
                    ' Zeile (zugleich die letzte Spalte), die Ecke und der Vektor.
                    Dim m0Low, m0High, m1Low, m1High, m2Low, m2High, m3Low, m3High As Vector256(Of Double)
                    Dim m4Low, m4High, m5Low, m5High, m6Low, m6High, m7Low, m7High As Vector256(Of Double)
                    Dim lastLow, lastHigh, gLow, gHigh As Vector256(Of Double)
                    Dim corner = 0.0, gLast = 0.0
                    For x = 0 To w - 1 Step stride
                        Dim r0 = rv(y * w + x)
                        If Single.IsNaN(r0) Then Continue For
                        Dim u = x * scale + offsetX, v = y * scale + offsetY
                        Dim uu = (1 + p0) * u + p1 * v + p2, vv = p3 * u + (1 + p4) * v + p5
                        Dim den = 1.0
                        If Not flat Then
                            den = p6 * u + p7 * v + 1.0
                            If Math.Abs(den) < 0.000001 Then Continue For
                            uu /= den
                            vv /= den
                        End If
                        Dim fx = (uu - offsetX) / scale, fy = (vv - offsetY) / scale
                        ' Als Bejahung geschrieben, damit NaN herausfaellt: jeder Vergleich mit NaN ist
                        ' falsch, und CInt(NaN) wirft eine OverflowException.
                        If Not (fx >= 1 AndAlso fy >= 1 AndAlso fx < fw - 3 AndAlso fy < fh - 3) Then Continue For
                        ' Die Stelle und ihre vier Nachbarn, bilinear aus zwoelf Punkten. NaN setzt sich durch jede
                        ' Rechnung fort. Eins abzuziehen aendert den Bruchteil nicht, eins dazuzuzaehlen kann
                        ' sein letztes Bit runden; er wird deshalb dort neu gebildet, damit es bei den Werten
                        ' von fuenf einzelnen Abfragen (Bilinear) bleibt.
                        Dim x0 = CInt(Math.Floor(fx)), y0 = CInt(Math.Floor(fy))
                        Dim right = fx + 1.0, below = fy + 1.0
                        Dim f0 As Double, fl As Double, fr As Double, fu As Double, fd As Double
                        If right < x0 + 2 AndAlso below < y0 + 2 Then
                            Dim tx = fx - x0, ty = fy - y0, sx = 1 - tx, sy = 1 - ty
                            Dim o = y0 * fw + x0
                            Dim q = o + fw, above = o - fw, lower = q + fw
                            Dim a0 = fv(o), a1 = fv(o + 1), b0 = fv(q), b1 = fv(q + 1)
                            Dim middleTop = a0 * sx + a1 * tx, middleBottom = b0 * sx + b1 * tx
                            f0 = middleTop * sy + middleBottom * ty
                            fl = (fv(o - 1) * sx + a0 * tx) * sy + (fv(q - 1) * sx + b0 * tx) * ty
                            Dim rx = right - (x0 + 1), ry = below - (y0 + 1)
                            fr = (a1 * (1 - rx) + fv(o + 2) * rx) * sy + (b1 * (1 - rx) + fv(q + 2) * rx) * ty
                            fu = (fv(above) * sx + fv(above + 1) * tx) * sy + middleTop * ty
                            fd = middleBottom * (1 - ry) + (fv(lower) * sx + fv(lower + 1) * tx) * ry
                        Else
                            f0 = Bilinear(fv, fw, fx, fy)
                            fl = Bilinear(fv, fw, fx - 1, fy) : fr = Bilinear(fv, fw, fx + 1, fy)
                            fu = Bilinear(fv, fw, fx, fy - 1) : fd = Bilinear(fv, fw, fx, fy + 1)
                        End If
                        If Double.IsNaN(f0) OrElse Double.IsNaN(fl) OrElse Double.IsNaN(fr) OrElse Double.IsNaN(fu) OrElse Double.IsNaN(fd) Then Continue For
                        ' Gradient in normierten Koordinaten.
                        Dim gx = (fr - fl) / 2.0 / scale, gy = (fd - fu) / 2.0 / scale
                        Dim residual = f0 - r0 - offset
                        residuals(first + count) = CSng(Math.Abs(residual))
                        Dim weight = If(Math.Abs(residual) <= threshold, 1.0, threshold / Math.Abs(residual))
                        If isHomography Then
                            Dim inward = -(gx * uu + gy * vv)
                            Dim low = Vector256.Create(gx * u, gx * v, gx, gy * u)
                            Dim high = Vector256.Create(gy * v, gy, inward * u, inward * v)
                            If Not flat Then
                                Dim divisor = Vector256.Create(den)
                                low /= divisor
                                high /= divisor
                            End If
                            Dim weights = Vector256.Create(weight), rest = Vector256.Create(residual)
                            Dim weightedLow = low * weights, weightedHigh = high * weights
                            Dim w0 = Vector256.Create(Vector256.GetElement(weightedLow, 0))
                            m0Low += w0 * low : m0High += w0 * high
                            Dim w1 = Vector256.Create(Vector256.GetElement(weightedLow, 1))
                            m1Low += w1 * low : m1High += w1 * high
                            Dim w2 = Vector256.Create(Vector256.GetElement(weightedLow, 2))
                            m2Low += w2 * low : m2High += w2 * high
                            Dim w3 = Vector256.Create(Vector256.GetElement(weightedLow, 3))
                            m3Low += w3 * low : m3High += w3 * high
                            Dim w4 = Vector256.Create(Vector256.GetElement(weightedHigh, 0))
                            m4Low += w4 * low : m4High += w4 * high
                            Dim w5 = Vector256.Create(Vector256.GetElement(weightedHigh, 1))
                            m5Low += w5 * low : m5High += w5 * high
                            Dim w6 = Vector256.Create(Vector256.GetElement(weightedHigh, 2))
                            m6Low += w6 * low : m6High += w6 * high
                            Dim w7 = Vector256.Create(Vector256.GetElement(weightedHigh, 3))
                            m7Low += w7 * low : m7High += w7 * high
                            ' Die neunte Spalte ist ueberall -1 (der Helligkeitsversatz).
                            lastLow -= weightedLow : lastHigh -= weightedHigh
                            corner += weight
                            gLow += weightedLow * rest : gHigh += weightedHigh * rest
                            gLast -= weight * residual
                            count += 1
                            Continue For
                        End If
                        jh(0) = gx * u : jh(1) = gx * v : jh(2) = gx
                        jh(3) = gy * u : jh(4) = gy * v : jh(5) = gy
                        If needsPerspective Then
                            jh(6) = -(gx * uu + gy * vv) * u
                            jh(7) = -(gx * uu + gy * vv) * v
                        End If
                        If Not flat Then
                            For i = 0 To 7
                                jh(i) /= den
                            Next
                        End If
                        For j = 0 To k - 1
                            Dim sum = 0.0
                            Dim places = used(j), share = factors(j)
                            For i = 0 To places.Length - 1
                                sum += jh(places(i)) * share(i)
                            Next
                            jq(j) = sum
                        Next
                        jq(k) = -1.0
                        For j = 0 To blocks - 1
                            jqBlocks(j) = New System.Numerics.Vector(Of Double)(jq, j * lanes)
                        Next
                        For i = 0 To n - 1
                            Dim weighted = weight * jq(i)
                            g(i) += weighted * residual
                            For j = 0 To blocks - 1
                                a(i * blocks + j) += weighted * jqBlocks(j)
                            Next
                        Next
                        count += 1
                    Next
                    Dim entries(n * blocks * lanes - 1) As Double
                    For i = 0 To a.Length - 1
                        a(i).CopyTo(entries, i * lanes)
                    Next
                    If isHomography Then
                        Dim width = blocks * lanes
                        m0Low.CopyTo(entries, 0) : m0High.CopyTo(entries, 4)
                        m1Low.CopyTo(entries, width) : m1High.CopyTo(entries, width + 4)
                        m2Low.CopyTo(entries, 2 * width) : m2High.CopyTo(entries, 2 * width + 4)
                        m3Low.CopyTo(entries, 3 * width) : m3High.CopyTo(entries, 3 * width + 4)
                        m4Low.CopyTo(entries, 4 * width) : m4High.CopyTo(entries, 4 * width + 4)
                        m5Low.CopyTo(entries, 5 * width) : m5High.CopyTo(entries, 5 * width + 4)
                        m6Low.CopyTo(entries, 6 * width) : m6High.CopyTo(entries, 6 * width + 4)
                        m7Low.CopyTo(entries, 7 * width) : m7High.CopyTo(entries, 7 * width + 4)
                        lastLow.CopyTo(entries, 8 * width) : lastHigh.CopyTo(entries, 8 * width + 4)
                        For i = 0 To 3
                            entries(i * width + 8) = Vector256.GetElement(lastLow, i)
                            entries((i + 4) * width + 8) = Vector256.GetElement(lastHigh, i)
                        Next
                        entries(8 * width + 8) = corner
                        gLow.CopyTo(g, 0) : gHigh.CopyTo(g, 4)
                        g(8) = gLast
                    End If
                    matrices(row) = entries : vectors(row) = g : counts(row) = count
                End Sub)
            Dim matrix(n * n - 1) As Double
            Dim vector(n - 1) As Double
            Dim total = 0L
            For row = 0 To rows - 1
                For i = 0 To n - 1
                    For j = 0 To n - 1
                        matrix(i * n + j) += matrices(row)(i * blocks * lanes + j)
                    Next
                Next
                For i = 0 To n - 1
                    vector(i) += vectors(row)(i)
                Next
                total += counts(row)
            Next
            Dim sigma = Double.NaN
            If total > 0 Then sigma = 1.4826 * MiddleOfRows(residuals, columns, counts)
            For i = 0 To n - 1
                vector(i) = -vector(i)
            Next
            Return (matrix, vector, total, sigma)
        End Function

        ''' <summary>Dasselbe wie <see cref="MiddleValue"/> ueber alle Zeilen zusammen: von jeder die ersten
        ''' <paramref name="counts"/> Werte ab Zeile mal <paramref name="columns"/>. Bei Werten ab null ordnen die
        ''' Bits wie die Zahl; gezaehlt wird deshalb nach den oberen 13 Bit, und ausgewaehlt nur noch in dem Fach,
        ''' in dem die Mitte liegt.</summary>
        Friend Shared Function MiddleOfRows(values As Single(), columns As Integer, counts As Integer()) As Single
            Const BucketShift As Integer = 18
            Const InfinityBits As Integer = &H7F800000
            Dim buckets(8191) As Integer
            Dim total = 0
            For row = 0 To counts.Length - 1
                For i = row * columns To row * columns + counts(row) - 1
                    Dim bits = BitConverter.SingleToInt32Bits(values(i))
                    ' NaN und negative Werte ordnen die Bits anders ein als das Sortieren.
                    If bits < 0 OrElse bits > InfinityBits Then Return MiddleValue(JoinRows(values, columns, counts))
                    buckets(bits >> BucketShift) += 1
                Next
                total += counts(row)
            Next
            Dim rank = total \ 2, bucket = 0
            While rank >= buckets(bucket)
                rank -= buckets(bucket)
                bucket += 1
            End While
            Dim candidates(buckets(bucket) - 1) As Single
            Dim n = 0
            For row = 0 To counts.Length - 1
                For i = row * columns To row * columns + counts(row) - 1
                    If (BitConverter.SingleToInt32Bits(values(i)) >> BucketShift) <> bucket Then Continue For
                    candidates(n) = values(i)
                    n += 1
                Next
            Next
            Return ValueAtRank(candidates, rank)
        End Function

        Private Shared Function JoinRows(values As Single(), columns As Integer, counts As Integer()) As Single()
            Dim result(counts.Sum() - 1) As Single
            Dim n = 0
            For row = 0 To counts.Length - 1
                Array.Copy(values, row * columns, result, n, counts(row))
                n += counts(row)
            Next
            Return result
        End Function

        ''' <summary>Der Wert, der nach dem Sortieren an der Stelle Length \ 2 stuende, ohne alles zu
        ''' sortieren (Auswahl nach Hoare): das Sortieren war der groesste Teil eines Durchgangs. Ordnet
        ''' das Feld um.</summary>
        Friend Shared Function MiddleValue(values As Single()) As Single
            Return ValueAtRank(values, values.Length \ 2)
        End Function

        ''' <summary>Der Wert an der Stelle <paramref name="target"/> der sortierten Werte.</summary>
        Private Shared Function ValueAtRank(values As Single(), target As Integer) As Single
            ' NaN ordnet nur das Sortieren verlaesslich ein (nach vorn).
            For Each v In values
                If Single.IsNaN(v) Then
                    Array.Sort(values)
                    Return values(target)
                End If
            Next
            Dim low = 0, high = values.Length - 1
            While low < high
                Dim a = values(low), b = values((low + high) >> 1), c = values(high)
                Dim pivot = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c))
                Dim i = low, j = high
                While i <= j
                    While values(i) < pivot
                        i += 1
                    End While
                    While values(j) > pivot
                        j -= 1
                    End While
                    If i <= j Then
                        Dim swap = values(i)
                        values(i) = values(j)
                        values(j) = swap
                        i += 1
                        j -= 1
                    End If
                End While
                If target <= j Then
                    high = j
                ElseIf target >= i Then
                    low = i
                Else
                    Exit While
                End If
            End While
            Return values(target)
        End Function

        Private Shared Function Bilinear(values As Single(), width As Integer, x As Double, y As Double) As Double
            If Not (Double.IsFinite(x) AndAlso Double.IsFinite(y)) Then Return Double.NaN
            Dim x0 = CInt(Math.Floor(x)), y0 = CInt(Math.Floor(y))
            Dim tx = x - x0, ty = y - y0
            Dim o = y0 * width + x0
            Dim a = values(o), b = values(o + 1), c = values(o + width), d = values(o + width + 1)
            If Single.IsNaN(a) OrElse Single.IsNaN(b) OrElse Single.IsNaN(c) OrElse Single.IsNaN(d) Then Return Double.NaN
            Return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty
        End Function

        ''' <summary>Loest das lineare System n x n (Gauss mit Spaltenpivot); Nothing, wenn es singulaer ist.</summary>
        Private Shared Function Solve(matrix As Double(), vector As Double(), n As Integer) As Double()
            Dim a = CType(matrix.Clone(), Double())
            Dim b = CType(vector.Clone(), Double())
            Dim largest = 0.0
            For i = 0 To n - 1
                largest = Math.Max(largest, Math.Abs(a(i * n + i)))
            Next
            If Not (largest > 0) Then Return Nothing
            For col = 0 To n - 1
                Dim pivot = col
                For r = col + 1 To n - 1
                    If Math.Abs(a(r * n + col)) > Math.Abs(a(pivot * n + col)) Then pivot = r
                Next
                If Math.Abs(a(pivot * n + col)) < largest * 0.000000000001 Then Return Nothing
                If pivot <> col Then
                    For c = 0 To n - 1
                        Dim t = a(col * n + c) : a(col * n + c) = a(pivot * n + c) : a(pivot * n + c) = t
                    Next
                    Dim tb = b(col) : b(col) = b(pivot) : b(pivot) = tb
                End If
                For r = col + 1 To n - 1
                    Dim factor = a(r * n + col) / a(col * n + col)
                    If factor = 0 Then Continue For
                    For c = col To n - 1
                        a(r * n + c) -= factor * a(col * n + c)
                    Next
                    b(r) -= factor * b(col)
                Next
            Next
            Dim x(n - 1) As Double
            For r = n - 1 To 0 Step -1
                Dim sum = b(r)
                For c = r + 1 To n - 1
                    sum -= a(r * n + c) * x(c)
                Next
                x(r) = sum / a(r * n + r)
            Next
            Return x
        End Function

        ''' <summary>Groesste Entfernung der vier Bildecken zwischen zwei Abbildungen, in vollen Punkten.</summary>
        Private Shared Function MaxCornerDistance(first As Double(), second As Double(), width As Integer, height As Integer) As Double
            Dim a = ToPixelTransform(first, width, height)
            Dim b = ToPixelTransform(second, width, height)
            Dim largest = 0.0
            For Each corner In {(0.0, 0.0), (width - 1.0, 0.0), (0.0, height - 1.0), (width - 1.0, height - 1.0)}
                Dim pa = MapPoint(a, corner.Item1, corner.Item2)
                Dim pb = MapPoint(b, corner.Item1, corner.Item2)
                Dim d = Math.Sqrt((pa.X - pb.X) ^ 2 + (pa.Y - pb.Y) ^ 2)
                If Double.IsNaN(d) Then Return Double.PositiveInfinity
                largest = Math.Max(largest, d)
            Next
            Return largest
        End Function

        ''' <summary>Groesster Weg einer Bildecke durch <paramref name="transform"/>, in Punkten.</summary>
        Public Shared Function CornerTravel(transform As Double(), width As Integer, height As Integer) As Double
            Dim largest = 0.0
            For Each corner In {(0.0, 0.0), (width - 1.0, 0.0), (0.0, height - 1.0), (width - 1.0, height - 1.0)}
                Dim mapped = MapPoint(transform, corner.Item1, corner.Item2)
                Dim d = Math.Sqrt((mapped.X - corner.Item1) ^ 2 + (mapped.Y - corner.Item2) ^ 2)
                If Double.IsNaN(d) Then Return Double.PositiveInfinity
                largest = Math.Max(largest, d)
            Next
            Return largest
        End Function

        ''' <summary>Die Abbildung in vollen Punkten aus den Werten in normierten Koordinaten:
        ''' T = N^-1 * H * N mit N(x) = (x - Mitte) / halbe laengere Seite.</summary>
        Friend Shared Function ToPixelTransform(p As Double(), width As Integer, height As Integer) As Double()
            Dim s = Math.Max(width, height) / 2.0
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            Dim h = {1 + p(0), p(1), p(2), p(3), 1 + p(4), p(5), p(6), p(7), 1.0}
            Dim n = {1 / s, 0.0, -cx / s, 0.0, 1 / s, -cy / s, 0.0, 0.0, 1.0}
            Dim inverseN = {s, 0.0, cx, 0.0, s, cy, 0.0, 0.0, 1.0}
            Return Multiply(inverseN, Multiply(h, n))
        End Function

        ''' <summary>Umkehrung von <see cref="ToPixelTransform"/>: die acht Werte in normierten
        ''' Koordinaten, H = N * T * N^-1, auf h33 = 1 gebracht; Nothing, wenn das nicht geht.</summary>
        Friend Shared Function FromPixelTransform(t As Double(), width As Integer, height As Integer) As Double()
            Dim s = Math.Max(width, height) / 2.0
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            Dim n = {1 / s, 0.0, -cx / s, 0.0, 1 / s, -cy / s, 0.0, 0.0, 1.0}
            Dim inverseN = {s, 0.0, cx, 0.0, s, cy, 0.0, 0.0, 1.0}
            Dim h = Multiply(n, Multiply(t, inverseN))
            If Math.Abs(h(8)) < 1.0E-12 Then Return Nothing
            Dim p = {h(0) / h(8) - 1, h(1) / h(8), h(2) / h(8), h(3) / h(8), h(4) / h(8) - 1, h(5) / h(8), h(6) / h(8), h(7) / h(8)}
            For Each v In p
                If Not Double.IsFinite(v) Then Return Nothing
            Next
            Return p
        End Function

        Private Shared Function Multiply(a As Double(), b As Double()) As Double()
            Dim r(8) As Double
            For i = 0 To 2
                For j = 0 To 2
                    r(i * 3 + j) = a(i * 3) * b(j) + a(i * 3 + 1) * b(3 + j) + a(i * 3 + 2) * b(6 + j)
                Next
            Next
            Return r
        End Function

        Public Shared Function MapPoint(transform As Double(), x As Double, y As Double) As (X As Double, Y As Double)
            Dim w = transform(6) * x + transform(7) * y + transform(8)
            Return ((transform(0) * x + transform(1) * y + transform(2)) / w, (transform(3) * x + transform(4) * y + transform(5)) / w)
        End Function

        ''' <summary>Rechnet eine Aufnahme (drei Werte je Punkt) auf das Raster der Bezugsaufnahme um:
        ''' je Zielpunkt die Stelle <see cref="MapPoint"/> in der Aufnahme, Lanczos-3 mit wiederholtem
        ''' Rand, nie unter 0. Ein Zielpunkt, dessen Stelle ausserhalb der Aufnahme liegt, bleibt 0 und
        ''' in <paramref name="covered"/> 0.</summary>
        Public Shared Function Warp(pixels As Single(), width As Integer, height As Integer, transform As Double(),
                                    ByRef covered As Byte(), Optional parallel As ParallelOptions = Nothing,
                                    Optional field As AlignmentField = Nothing) As Single()
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim result(pixels.Length - 1) As Single
            Dim mask(CInt(CLng(width) * height) - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim wx(5) As Double, wy(5) As Double
                    Dim dx = 0.0, dy = 0.0
                    For x = 0 To width - 1
                        If field IsNot Nothing Then field.Offset(x, y, dx, dy)
                        Dim px = x + dx, py = y + dy
                        Dim w = transform(6) * px + transform(7) * py + transform(8)
                        Dim sx = (transform(0) * px + transform(1) * py + transform(2)) / w
                        Dim sy = (transform(3) * px + transform(4) * py + transform(5)) / w
                        If Not (sx >= 0 AndAlso sy >= 0 AndAlso sx <= width - 1 AndAlso sy <= height - 1) Then Continue For
                        Dim x0 = CInt(Math.Floor(sx)), y0 = CInt(Math.Floor(sy))
                        Dim sumX = 0.0, sumY = 0.0
                        For i = 0 To 5
                            wx(i) = Lanczos3(sx - (x0 - 2 + i)) : sumX += wx(i)
                            wy(i) = Lanczos3(sy - (y0 - 2 + i)) : sumY += wy(i)
                        Next
                        Dim r = 0.0, g = 0.0, b = 0.0
                        For j = 0 To 5
                            Dim yy = Math.Min(height - 1, Math.Max(0, y0 - 2 + j))
                            Dim rowR = 0.0, rowG = 0.0, rowB = 0.0
                            For i = 0 To 5
                                Dim xx = Math.Min(width - 1, Math.Max(0, x0 - 2 + i))
                                Dim o = (yy * width + xx) * 3
                                rowR += pixels(o) * wx(i) : rowG += pixels(o + 1) * wx(i) : rowB += pixels(o + 2) * wx(i)
                            Next
                            r += rowR * wy(j) : g += rowG * wy(j) : b += rowB * wy(j)
                        Next
                        Dim normal = sumX * sumY
                        If Math.Abs(normal) < 0.000001 Then normal = 1.0
                        Dim t = (y * width + x) * 3
                        result(t) = CSng(Math.Max(0.0, r / normal))
                        result(t + 1) = CSng(Math.Max(0.0, g / normal))
                        result(t + 2) = CSng(Math.Max(0.0, b / normal))
                        mask(y * width + x) = 1
                    Next
                End Sub)
            covered = mask
            Return result
        End Function

        Private Shared Function Lanczos3(t As Double) As Double
            If t = 0.0 Then Return 1.0
            If t <= -3.0 OrElse t >= 3.0 Then Return 0.0
            Dim p = Math.PI * t
            Return 3.0 * Math.Sin(p) * Math.Sin(p / 3.0) / (p * p)
        End Function

    End Class

End Namespace
