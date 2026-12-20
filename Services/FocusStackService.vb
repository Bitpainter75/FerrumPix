Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Was der Fokusstapel an einer Aufnahme gefunden hat.</summary>
    Public NotInheritable Class FocusStackFrameReport
        Public Property Path As String = ""
        ''' <summary>Modell der Ausrichtung gegen die Nachbaraufnahme (zur Bezugsaufnahme hin).</summary>
        Public Property Model As AlignmentModel
        ''' <summary>Abbildung Bezug auf Aufnahme in Punkten (3 x 3), verkettet ueber die Nachbarn.</summary>
        Public Property Transform As Double() = ImageAlignmentService.IdentityTransform()
        ''' <summary>Massstab der Abbildung gegen die Bezugsaufnahme (Fokusatmen), 1 ohne.</summary>
        Public Property Scale As Double = 1.0
        ''' <summary>Ist die Ausrichtung gegen den Nachbarn gescheitert? Dann gilt dessen Abbildung.</summary>
        Public Property AlignmentFailed As Boolean
        ''' <summary>Helligkeit gegen die Bezugsaufnahme (Faktor), 1 ohne Messung.</summary>
        Public Property Brightness As Double = 1.0
    End Class

    ''' <summary>Das Ergebnis von <see cref="FocusStackService.Stack"/>.</summary>
    Public NotInheritable Class FocusStackResult
        Public Property Image As LinearDngImage
        Public Property Frames As New List(Of FocusStackFrameReport)()
        ''' <summary>Anteil der Flaeche der Bezugsaufnahme, den jede Aufnahme deckt.</summary>
        Public Property CommonAreaFraction As Double = 1.0
        Public Property FailedAlignments As Integer
    End Class

    ''' <summary>Wie ein Fokusstapel ueber Dateien ausging.</summary>
    Public NotInheritable Class FocusStackOutcome
        Public Property Success As Boolean
        Public Property Cancelled As Boolean
        Public Property TargetPath As String = ""
        Public Property Result As FocusStackResult
    End Class

    ''' <summary>
    ''' Fokusstapel (Plan ZUSAMMENFUEGEN.md, Stufe 4): Aufnahmen mit verschiedener Schaerfeebene zu einem
    ''' Bild, das ueberall die schaerfste Stelle traegt, als lineare DNG in Kamera-RGB.
    '''
    ''' EIN DURCHGANG: jede Aufnahme wird einmal gelesen (durch DecodeGate), ausgerichtet, gewichtet und in
    ''' die Summen einer Laplace-Pyramide gemischt, dann freigegeben. Gehalten werden die Bezugsaufnahme,
    ''' die Summen (Baender und Gewichte) und die Ausrichtungspyramide der vorigen Aufnahme; der Bedarf
    ''' haengt nicht an der Zahl der Aufnahmen (<see cref="BytesPerPixel"/>).
    '''
    ''' AUSRICHTUNG als Kette: ab der Bezugsaufnahme erst nach hinten, dann nach vorn, jede Aufnahme gegen
    ''' ihre Nachbarin zur Bezugsaufnahme hin (die Unschaerfe zweier Nachbarn unterscheidet sich am
    ''' wenigsten), mit einer groben Suche fuer groessere Versaetze und hoechstens dem Modell Aehnlichkeit
    ''' (Verschiebung, Drehung, Massstab gegen das Fokusatmen); die Abbildungen werden verkettet. Umgerechnet
    ''' wird mit Lanczos-3.
    '''
    ''' GEWICHTE: das Schaerfemass E ist die Energie des Laplace-Filters auf dem vorgeglaetteten Gruen
    ''' (Quadrat, geglaettet ueber rund 5 Punkte). Der Rauschboden B kommt aus der Bezugsaufnahme (unteres
    ''' Viertel der Energie) und wird abgezogen; bezogen wird auf das weite Mass W der Bezugsaufnahme
    ''' (unten), damit die Potenz auch bei sehr starker Energie nicht an die Grenze von Single stoesst:
    ''' w = ((max(0, E - B) + B/4) / (max(0, W_Bezug - B_W) + B/4))^8. In schwacher Textur
    ''' sind die Gewichte damit gleich, und das Rauschen mittelt sich, statt dass die rauschigste Aufnahme
    ''' gewinnt. Dazu kommt ein weites Schaerfemass (dasselbe ueber rund 65 Punkte geglaettet, Potenz 2):
    ''' neben einer scharfen Kante vor strukturloser Flaeche haelt es die Aufnahme fest, in der die Kante
    ''' scharf ist, statt dort die Aufnahmen zu mitteln, in denen sie weit verschwimmt (dunkler Saum).
    '''
    ''' MISCHEN nach Burt und Adelson ueber eine Laplace-Pyramide (ImagePyramid) im Bereich der Wurzel
    ''' (Wert hoch 1/2,2), nicht linear: dort sind Saeume an harten Kanten schwaecher. Die Gewichte gehen als
    ''' Gauss-Pyramide ein, so blenden grobe Baender weich und feine hart.
    '''
    ''' DER RAND wie bei HDR: das Ergebnis behaelt die Flaeche der Bezugsaufnahme; wo eine Aufnahme durch
    ''' das Fokusatmen nicht hinreicht, tragen die uebrigen.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: jeder Punkt in einem Faden, Summen ueber Zeilen in Zeilenfolge.
    ''' </summary>
    Public NotInheritable Class FocusStackService

        Private Sub New()
        End Sub

        ''' <summary>Der Zusatz am Dateinamen, in jeder Sprache gleich.</summary>
        Public Const FileSuffix As String = "-stack"
        ''' <summary>Bedarf je Punkt fuer die Vorpruefung (Byte); gemessen als Spitze des Prozesses 235 bis
        ''' 280 Byte (M3: 6 bis 41 Aufnahmen, 2,6 bis 24 MP; je kleiner das Bild, desto mehr zaehlt der
        ''' feste Anteil), unabhaengig von der Zahl der Aufnahmen.</summary>
        Public Const BytesPerPixel As Long = 300
        ''' <summary>Exponent des Wurzelbereichs, in dem gemischt wird.</summary>
        Private Const FusionGamma As Double = 2.2
        ''' <summary>Die kleinste Stufe der Pyramide hat mindestens so viele Punkte an der kuerzeren Seite.</summary>
        Private Const SmallestLevel As Integer = 16
        ''' <summary>Suchweite der groben Suche in Punkten der groebsten Ausrichtungsstufe.</summary>
        Private Const CoarseSearch As Integer = 6
        ''' <summary>Potenz des Schaerfemasses: hoch genug, dass die schaerfste Aufnahme eine Stelle fast
        ''' allein traegt (bei doppelter Energie 256-fach), auch wenn viele unscharfe daneben liegen.</summary>
        Private Const WeightExponent As Double = 8.0
        ''' <summary>Welcher Teil des Rauschbodens als Sockel bleibt, nachdem das Rauschen abgezogen ist.</summary>
        Private Const FloorShare As Double = 0.25
        ''' <summary>Halbe Breite des weiten Schaerfemasses (zweimal ein Kasten, rund 65 Punkte Reichweite).</summary>
        Private Const WideRadius As Integer = 16
        ''' <summary>Potenz des weiten Schaerfemasses.</summary>
        Private Const WideExponent As Double = 2.0
        ''' <summary>Grenze des Gewichts als natuerlicher Logarithmus nach oben und unten (1e32 und 1e-32),
        ''' damit Summen und Gauss-Pyramide in Single bleiben.</summary>
        Private Const MaxLogWeight As Double = 73.68

        ''' <summary>Stapelt die Aufnahmen in der gegebenen Reihenfolge (die der Schaerfeebenen).
        ''' Nothing, wenn eine Aufnahme sich nicht lesen laesst oder andere Masse hat; ein Abbruch wirft.</summary>
        Public Shared Function Stack(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer,
                                     Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                     Optional cancellation As CancellationToken = Nothing) As FocusStackResult
            If frames Is Nothing OrElse frames.Count < 2 OrElse referenceIndex < 0 OrElse referenceIndex >= frames.Count Then Return Nothing
            Dim parallel As New ParallelOptions With {.CancellationToken = cancellation}
            Dim count = frames.Count
            Dim reports = Enumerable.Range(0, count).Select(Function(i) New FocusStackFrameReport With {.Path = If(frames(i).Path, "")}).ToList()

            progress?.Invoke(HdrMergeStage.Reading, 1, count)
            Dim reference = frames(referenceIndex).Load?.Invoke()
            If reference Is Nothing OrElse reference.Pixels Is Nothing Then Return Nothing
            Dim width = reference.Width, height = reference.Height
            Dim pixelCount = CLng(width) * height
            If reference.Pixels.LongLength <> pixelCount * 3 Then Return Nothing
            Dim refPixels = reference.Pixels
            Dim refSaturated = HdrMergeService.SaturationMask(refPixels, width, height, parallel)
            Dim refAlignment = ImageAlignmentService.BuildImage(refPixels, width, height, parallel:=parallel)
            Dim levels = ImagePyramid.LevelCount(width, height, SmallestLevel)

            ' Rauschboden des Schaerfemasses aus der Bezugsaufnahme.
            Dim refFusion = ToFusion(refPixels, 1.0, parallel)
            Dim refEnergy = FocusEnergy(refFusion, width, height, parallel)
            Dim noiseFloor = Math.Max(LowerQuartile(refEnergy), 0.000000000001)
            Dim refWide = WideEnergy(refEnergy, width, height, parallel)
            Dim wideFloor = Math.Max(LowerQuartile(refWide), 0.000000000001)
            refEnergy = Nothing

            ' Summen je Stufe: gewichtete Baender (drei Kanaele) und Gewichte.
            Dim bandSums As List(Of PyramidLevel) = Nothing
            Dim weightSums As List(Of PyramidLevel) = Nothing
            Dim common(CInt(pixelCount) - 1) As Byte
            Array.Fill(common, CByte(1))

            Dim addFrame As Action(Of Single(), Byte()) =
                Sub(fusion, covered)
                    Dim energy = FocusEnergy(fusion, width, height, parallel)
                    ' Wo die Aufnahme nicht hinreicht, die Bezugsaufnahme einsetzen (Gewicht dort 0): eine
                    ' schwarze Flaeche gaebe in den Baendern eine harte Kante, und die groben Stufen der
                    ' Gewichte reichen ueber den Rand hinaus; das ergab helle und dunkle Saeume am Rand.
                    If covered IsNot Nothing Then
                        Dim fill = refFusion
                        System.Threading.Tasks.Parallel.For(0, height, parallel,
                            Sub(y)
                                For x = 0 To width - 1
                                    Dim p = y * width + x
                                    If covered(p) <> 0 Then Continue For
                                    fusion(p * 3) = fill(p * 3) : fusion(p * 3 + 1) = fill(p * 3 + 1) : fusion(p * 3 + 2) = fill(p * 3 + 2)
                                Next
                            End Sub)
                    End If
                    Dim wide = WideEnergy(energy, width, height, parallel)
                    Dim weight = PyramidLevel.Create(width, height, 1)
                    Dim w = weight.Values
                    Dim floorValue = noiseFloor
                    Dim wideFloorValue = wideFloor
                    Dim refWideValues = refWide
                    System.Threading.Tasks.Parallel.For(0, height, parallel,
                        Sub(y)
                            For x = 0 To width - 1
                                Dim p = y * width + x
                                If covered IsNot Nothing AndAlso covered(p) = 0 Then Continue For
                                ' Energie ueber dem Rauschen (im Flachen fast null, dort gleiche Gewichte), bezogen
                                ' auf das weite Mass der Bezugsaufnahme ueber dem Rauschen: so bleiben die Gewichte
                                ' auch bei sehr starker Energie unterscheidbar (ein fester Bezug liefe an der Grenze
                                ' von Single an, dann mischten alle Aufnahmen gleich). Der Bezug ist glatt, im
                                ' Flachen gilt der Rauschboden; das Rauschen einer Aufnahme kommt so nicht hinein.
                                Dim refExcess = Math.Max(0.0, refWideValues(p) - wideFloorValue)
                                Dim ratio = (Math.Max(0.0, energy(p) - floorValue) + FloorShare * floorValue) / (refExcess + FloorShare * floorValue)
                                Dim wideRatio = (Math.Max(0.0, wide(p) - wideFloorValue) + FloorShare * wideFloorValue) / (refExcess + FloorShare * wideFloorValue)
                                Dim logWeight = WeightExponent * Math.Log(ratio) + WideExponent * Math.Log(wideRatio)
                                w(p) = CSng(Math.Exp(Math.Max(-MaxLogWeight, Math.Min(MaxLogWeight, logWeight))))
                            Next
                        End Sub)
                    energy = Nothing
                    wide = Nothing
                    ' Gewichte je Stufe normiert: sonst unterliefe ein sehr kleines Gewicht die Genauigkeit.
                    Dim bands = ImagePyramid.Laplacian(New PyramidLevel With {.Width = width, .Height = height, .Channels = 3, .Values = fusion}, levels, parallel)
                    Dim weights = ImagePyramid.Gaussian(weight, levels, parallel)
                    If bandSums Is Nothing Then
                        bandSums = bands.Select(Function(b) PyramidLevel.Create(b.Width, b.Height, 3)).ToList()
                        weightSums = weights.Select(Function(b) PyramidLevel.Create(b.Width, b.Height, 1)).ToList()
                    End If
                    For l = 0 To levels - 1
                        Dim bandValues = bands(l).Values, weightValues = weights(l).Values
                        Dim sumValues = bandSums(l).Values, sumWeights = weightSums(l).Values
                        Dim lw = bands(l).Width
                        System.Threading.Tasks.Parallel.For(0, bands(l).Height, parallel,
                            Sub(y)
                                For x = 0 To lw - 1
                                    Dim p = y * lw + x
                                    Dim wv = weightValues(p)
                                    sumWeights(p) += wv
                                    sumValues(p * 3) += wv * bandValues(p * 3)
                                    sumValues(p * 3 + 1) += wv * bandValues(p * 3 + 1)
                                    sumValues(p * 3 + 2) += wv * bandValues(p * 3 + 2)
                                Next
                            End Sub)
                    Next
                End Sub

            progress?.Invoke(HdrMergeStage.Merging, 1, count)
            addFrame(refFusion, Nothing)
            GC.Collect()

            ' Ab der Bezugsaufnahme nach hinten, dann nach vorn; je Richtung startet die Kette neu.
            Dim order As New List(Of Integer)()
            For i = referenceIndex + 1 To count - 1
                order.Add(i)
            Next
            For i = referenceIndex - 1 To 0 Step -1
                order.Add(i)
            Next
            Dim stepNumber = 1
            Dim previousAlignment = refAlignment
            Dim previousTransform = ImageAlignmentService.IdentityTransform()
            Dim previousIndex = referenceIndex
            For Each index In order
                stepNumber += 1
                cancellation.ThrowIfCancellationRequested()
                ' Richtungswechsel: die Kette beginnt wieder bei der Bezugsaufnahme.
                If Math.Sign(index - referenceIndex) <> Math.Sign(previousIndex - referenceIndex) Then
                    previousAlignment = refAlignment
                    previousTransform = ImageAlignmentService.IdentityTransform()
                End If
                progress?.Invoke(HdrMergeStage.Reading, stepNumber, count)
                Dim frame = frames(index).Load?.Invoke()
                If frame Is Nothing OrElse frame.Pixels Is Nothing OrElse frame.Width <> width OrElse frame.Height <> height Then Return Nothing
                Dim pixels = frame.Pixels
                frame = Nothing
                Dim report = reports(index)

                progress?.Invoke(HdrMergeStage.Aligning, stepNumber, count)
                Dim frameAlignment = ImageAlignmentService.BuildImage(pixels, width, height, parallel:=parallel)
                Dim aligned = ImageAlignmentService.Align(previousAlignment, frameAlignment, 0, 0, AlignmentModel.Similarity, parallel, CoarseSearch)
                Dim transform = previousTransform
                If aligned.Converged Then
                    report.Model = aligned.Model
                    transform = ImageAlignmentService.Compose(previousTransform, aligned.Transform)
                Else
                    report.AlignmentFailed = True
                End If
                report.Transform = transform
                report.Scale = Math.Sqrt(Math.Abs(transform(0) * transform(4) - transform(1) * transform(3)))
                previousAlignment = frameAlignment
                previousTransform = transform
                previousIndex = index

                Dim covered As Byte() = Nothing
                If Not IsIdentity(transform) Then
                    pixels = ImageAlignmentService.Warp(pixels, width, height, transform, covered, parallel)
                    For i = 0 To covered.Length - 1
                        If covered(i) = 0 Then common(i) = 0
                    Next
                End If
                ' Helligkeit gegen die Bezugsaufnahme (Flackern des Lichts), ueber die gedeckten Punkte.
                Dim saturated = HdrMergeService.SaturationMask(pixels, width, height, parallel)
                If covered IsNot Nothing Then
                    For i = 0 To covered.Length - 1
                        If covered(i) = 0 Then saturated(i) = 1
                    Next
                End If
                Dim measured = HdrMergeService.MeasureFactor(refPixels, refSaturated, pixels, saturated, width, height, 0, 0)
                saturated = Nothing
                If measured.Samples >= HdrMergeService.MinimumFactorSamples AndAlso measured.Factor > 0.5 AndAlso measured.Factor < 2.0 Then
                    report.Brightness = measured.Factor
                End If

                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Merging, stepNumber, count)
                Dim fusion = ToFusion(pixels, report.Brightness, parallel)
                pixels = Nothing
                addFrame(fusion, covered)
                fusion = Nothing
                covered = Nothing
                GC.Collect()
            Next
            previousAlignment = Nothing
            refAlignment = Nothing
            refFusion = Nothing
            refWide = Nothing

            ' Zusammensetzen: Baender durch Gewichte, Pyramide falten, zurueck ins Lineare.
            cancellation.ThrowIfCancellationRequested()
            For l = 0 To levels - 1
                Dim sumValues = bandSums(l).Values, sumWeights = weightSums(l).Values
                Dim lw = bandSums(l).Width
                System.Threading.Tasks.Parallel.For(0, bandSums(l).Height, parallel,
                    Sub(y)
                        For x = 0 To lw - 1
                            Dim p = y * lw + x
                            Dim wv = sumWeights(p)
                            If wv > 0 Then
                                sumValues(p * 3) /= wv : sumValues(p * 3 + 1) /= wv : sumValues(p * 3 + 2) /= wv
                            End If
                        Next
                    End Sub)
            Next
            weightSums = Nothing
            Dim fused = ImagePyramid.Collapse(bandSums, parallel).Values
            bandSums = Nothing
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For i = y * width * 3 To (y + 1) * width * 3 - 1
                        Dim v = fused(i)
                        fused(i) = If(v > 0.0F, CSng(Math.Pow(v, FusionGamma)), 0.0F)
                    Next
                End Sub)

            Dim commonCount = 0L
            For Each c In common
                commonCount += c
            Next
            Dim image As New LinearDngImage With {
                .Width = width, .Height = height, .Pixels = fused,
                .ColorMatrix = reference.ColorMatrix, .AsShotNeutral = reference.AsShotNeutral,
                .Make = reference.Make, .Model = reference.Model,
                .BaselineExposure = reference.BaselineExposure,
                .CameraBaseOffset = reference.CameraBaseOffset,
                .MetadataSourcePath = reference.MetadataSourcePath,
                .Origin = "stack"}
            Dim result As New FocusStackResult With {
                .Image = image, .CommonAreaFraction = commonCount / CDbl(pixelCount),
                .FailedAlignments = reports.Where(Function(r) r.AlignmentFailed).Count()}
            result.Frames.AddRange(reports)
            Return result
        End Function

        Private Shared Function IsIdentity(t As Double()) As Boolean
            Dim id = ImageAlignmentService.IdentityTransform()
            For i = 0 To 8
                If t(i) <> id(i) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Kamera-RGB mal Helligkeit in den Wurzelbereich (Wert hoch 1/<see cref="FusionGamma"/>).</summary>
        Private Shared Function ToFusion(pixels As Single(), brightness As Double, parallel As ParallelOptions) As Single()
            Dim result(pixels.Length - 1) As Single
            Dim inverse = 1.0 / FusionGamma
            Dim rows = pixels.Length \ 3
            Dim chunk = 4096
            System.Threading.Tasks.Parallel.For(0, (rows + chunk - 1) \ chunk, parallel,
                Sub(c)
                    For i = c * chunk * 3 To Math.Min(rows, (c + 1) * chunk) * 3 - 1
                        Dim v = pixels(i) * brightness
                        result(i) = If(v > 0, CSng(Math.Pow(v, inverse)), 0.0F)
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Schaerfemass je Punkt: Quadrat des Laplace-Filters (Kreuz, Abstand 1) auf dem Gruen
        ''' des Wurzelbereichs, dreimal mit einem Kasten von 5 Punkten geglaettet (rund Gauss mit 2,5).</summary>
        Friend Shared Function FocusEnergy(fusion As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            ' Vorher mit 1 2 1 geglaettet (Laplace eines Gauss): der reine Laplace sieht vor allem das
            ' Rauschen, das in jeder Aufnahme gleich ist, und kaum die Unschaerfe.
            Dim green(CInt(CLng(width) * height) - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ya = Math.Max(0, y - 1), yb = Math.Min(height - 1, y + 1)
                    For x = 0 To width - 1
                        Dim xa = Math.Max(0, x - 1), xb = Math.Min(width - 1, x + 1)
                        Dim sum = 4.0 * fusion((y * width + x) * 3 + 1) +
                                  2.0 * (fusion((y * width + xa) * 3 + 1) + fusion((y * width + xb) * 3 + 1) + fusion((ya * width + x) * 3 + 1) + fusion((yb * width + x) * 3 + 1)) +
                                  fusion((ya * width + xa) * 3 + 1) + fusion((ya * width + xb) * 3 + 1) + fusion((yb * width + xa) * 3 + 1) + fusion((yb * width + xb) * 3 + 1)
                        green(y * width + x) = CSng(sum / 16.0)
                    Next
                End Sub)
            Dim energy(CInt(CLng(width) * height) - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ya = Math.Max(0, y - 1), yb = Math.Min(height - 1, y + 1)
                    For x = 0 To width - 1
                        Dim xa = Math.Max(0, x - 1), xb = Math.Min(width - 1, x + 1)
                        Dim c = green(y * width + x)
                        Dim lap = 4.0 * c - green(y * width + xa) - green(y * width + xb) -
                                  green(ya * width + x) - green(yb * width + x)
                        energy(y * width + x) = CSng(lap * lap)
                    Next
                End Sub)
            For pass = 1 To 3
                energy = BoxBlur(energy, width, height, 2, parallel)
            Next
            Return energy
        End Function

        Private Shared Function BoxBlur(values As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions) As Single()
            Dim rows(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += values(y * width + Math.Min(width - 1, Math.Max(0, x + d)))
                        Next
                        rows(y * width + x) = CSng(sum / (2 * radius + 1))
                    Next
                End Sub)
            Dim result(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += rows(Math.Min(height - 1, Math.Max(0, y + d)) * width + x)
                        Next
                        result(y * width + x) = CSng(sum / (2 * radius + 1))
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Das weite Schaerfemass: das Schaerfemass zweimal ueber einen Kasten von
        ''' 2 * <see cref="WideRadius"/> + 1 Punkten geglaettet. Es haelt an einer scharfen Kante vor
        ''' strukturloser Flaeche die Aufnahme fest, in der die Kante scharf ist; dort mischten sonst alle
        ''' Aufnahmen gleich, auch die, in denen die Kante weit verschwimmt (Saum auf der Flaeche).</summary>
        Private Shared Function WideEnergy(energy As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim result = energy
            For pass = 1 To 2
                result = RunningBoxBlur(result, width, height, WideRadius, parallel)
            Next
            Return result
        End Function

        ''' <summary>Kasten mit laufender Summe (je Zeile und je Spalte in fester Folge, also bitgleich);
        ''' am Rand wird der naechste Punkt wiederholt wie in <see cref="BoxBlur"/>.</summary>
        Private Shared Function RunningBoxBlur(values As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions) As Single()
            Dim size = 2 * radius + 1
            Dim rows(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim row = y * width
                    Dim sum = 0.0
                    For d = -radius To radius
                        sum += values(row + Math.Min(width - 1, Math.Max(0, d)))
                    Next
                    For x = 0 To width - 1
                        rows(row + x) = CSng(sum / size)
                        sum += values(row + Math.Min(width - 1, x + radius + 1)) - values(row + Math.Max(0, x - radius))
                    Next
                End Sub)
            Dim result(values.Length - 1) As Single
            ' Spalten in Streifen von 64, damit jeder Faden zusammenhaengend liest.
            Dim stripes = (width + 63) \ 64
            System.Threading.Tasks.Parallel.For(0, stripes, parallel,
                Sub(stripe)
                    Dim x0 = stripe * 64, x1 = Math.Min(width, x0 + 64)
                    Dim sums(x1 - x0 - 1) As Double
                    For x = x0 To x1 - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += rows(Math.Min(height - 1, Math.Max(0, d)) * width + x)
                        Next
                        sums(x - x0) = sum
                    Next
                    For y = 0 To height - 1
                        Dim addRow = Math.Min(height - 1, y + radius + 1) * width
                        Dim dropRow = Math.Max(0, y - radius) * width
                        For x = x0 To x1 - 1
                            result(y * width + x) = CSng(sums(x - x0) / size)
                            sums(x - x0) += rows(addRow + x) - rows(dropRow + x)
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Das untere Viertel (25. Perzentil) der Werte, an jedem 16. Punkt gemessen.</summary>
        Private Shared Function LowerQuartile(values As Single()) As Double
            Dim sample As New List(Of Single)(values.Length \ 16 + 1)
            For i = 0 To values.Length - 1 Step 16
                sample.Add(values(i))
            Next
            sample.Sort()
            Return If(sample.Count = 0, 0.0, CDbl(sample(sample.Count \ 4)))
        End Function

        ''' <summary>Stapelt die Dateien und schreibt das Ergebnis neben die erste Quelle (Zusatz
        ''' <see cref="FileSuffix"/>). Rezept beim Oeffnen: das der Bezugsaufnahme mit Belichtung, ohne
        ''' Entrauschen mit Modell und gebackene Vorgaenge. Ein Abbruch oder Fehler hinterlaesst nichts.</summary>
        Public Shared Function Run(paths As IReadOnlyList(Of String), referencePath As String,
                                   Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                   Optional cancellation As CancellationToken = Nothing,
                                   Optional targetPath As String = Nothing) As FocusStackOutcome
            Dim outcome As New FocusStackOutcome()
            If paths Is Nothing OrElse paths.Count < 2 Then Return outcome
            Dim referenceIndex = -1
            For i = 0 To paths.Count - 1
                If String.Equals(paths(i), referencePath, StringComparison.Ordinal) Then referenceIndex = i
            Next
            If referenceIndex < 0 Then Return outcome
            Dim check = HdrMergeService.CheckSources(paths, keepOrder:=True, pixelBytes:=BytesPerPixel)
            If Not check.CanMerge Then
                DiagnosticLogService.LogAlways("FocusStack", $"Quellen passen nicht: Kamera gleich {check.SameCamera}, Masse gleich {check.SameSize}, nicht lesbar {check.Unsupported.Count}")
                Return outcome
            End If
            Dim frames = paths.Select(Function(p) New HdrMergeFrame With {.Path = p, .Load = Function() RawDecodeService.TryDecodeCameraRgb(p)}).ToList()
            Dim started = Diagnostics.Stopwatch.StartNew()
            Try
                Dim result = Stack(frames, referenceIndex, progress, cancellation)
                If result Is Nothing Then Return outcome
                outcome.Result = result
                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Writing, paths.Count, paths.Count)
                Dim image = result.Image
                Dim recipe = If(RawSidecarService.HasRecipeBeside(referencePath), RawSidecarService.TryRead(referencePath), Nothing)
                If AppSettingsService.Load().LensCorrectionEnabled Then
                    Dim lens = RawDecodeService.LensCorrectionForCameraRgb(referencePath, ImageProcessor.LensChoiceFrom(recipe))
                    If lens IsNot Nothing AndAlso (lens.HasVignetting OrElse lens.HasChromaticAberration OrElse lens.HasDistortion) Then
                        LinearDngConversionService.ApplyLensCorrection(image, lens)
                        image.LensCorrected = True
                        image.LensName = If(lens.LensName, "")
                    End If
                End If
                cancellation.ThrowIfCancellationRequested()
                image.Keywords = HdrMergeService.SourceKeywords(paths)
                image.Recipe = ProvenanceText(paths, referenceIndex, result, image.LensCorrected)
                Dim target = If(String.IsNullOrWhiteSpace(targetPath), HdrMergeService.TargetPathFor(paths(0), FileSuffix), targetPath)
                Dim start = StartRecipeFrom(recipe)
                If Not LinearDngWriterService.WriteWithPreview(target, image, start, cancellation) Then
                    cancellation.ThrowIfCancellationRequested()
                    Return outcome
                End If
                outcome.Success = True
                outcome.TargetPath = target
                HdrMergeService.AdoptSourceData(target, paths, start, image.Width, image.Height)
                DiagnosticLogService.LogAlways("FocusStack",
                    $"{Path.GetFileName(target)}: {paths.Count} Aufnahmen, Bezug {Path.GetFileName(referencePath)}, " &
                    $"gemeinsam {result.CommonAreaFraction * 100:0.0} %, gescheitert {result.FailedAlignments}, {started.Elapsed.TotalSeconds:0.0} s")
                Return outcome
            Catch ex As OperationCanceledException
                outcome.Cancelled = True
                Return outcome
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStack", ex)
                Return outcome
            End Try
        End Function

        ''' <summary>Das Startrezept: das der Bezugsaufnahme MIT Belichtung (jede Aufnahme ist gleich belichtet),
        ''' ohne Entrauschen mit Modell und ohne gebackene Vorgaenge; Nothing ohne Rezept.</summary>
        Friend Shared Function StartRecipeFrom(recipe As ImageAdjustments) As ImageAdjustments
            If recipe Is Nothing Then Return Nothing
            Dim start = recipe.Clone()
            start.RawModelDenoise = False
            start.BakedOperations.Clear()
            start.BakedOperationsApplied = False
            Return start
        End Function

        Private Shared Function ProvenanceText(paths As IReadOnlyList(Of String), referenceIndex As Integer,
                                               result As FocusStackResult, lensCorrected As Boolean) As String
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Using buffer As New MemoryStream()
                Using json As New Text.Json.Utf8JsonWriter(buffer)
                    json.WriteStartObject()
                    json.WriteString("kind", "stack")
                    json.WriteNumber("version", 1)
                    json.WriteNumber("reference", referenceIndex)
                    json.WriteBoolean("lensCorrected", lensCorrected)
                    json.WriteStartArray("sources")
                    For i = 0 To paths.Count - 1
                        Dim report = result.Frames(i)
                        json.WriteStartObject()
                        json.WriteString("name", Path.GetFileName(paths(i)))
                        Dim length = 0L
                        Try
                            length = New FileInfo(paths(i)).Length
                        Catch
                        End Try
                        json.WriteNumber("size", length)
                        json.WriteString("quickSum", HdrMergeService.QuickSum(paths(i)))
                        json.WriteString("transform", String.Join(" ", report.Transform.Select(Function(v) v.ToString("R", inv))))
                        json.WriteNumber("brightness", Math.Round(report.Brightness, 6))
                        json.WriteEndObject()
                    Next
                    json.WriteEndArray()
                    json.WriteEndObject()
                End Using
                Return Text.Encoding.UTF8.GetString(buffer.ToArray())
            End Using
        End Function

    End Class

End Namespace
