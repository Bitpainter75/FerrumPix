Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Zwei Nachstufen des Fokusstapels (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 4), beide in der
    ''' Kodierung der Mischung (Wurzelbereich) und beide nur fuer die Mischung ueber die Pyramide; "eine
    ''' Aufnahme je Flaeche" kopiert Punkte und kann weder Ringe noch Rauschflecken erzeugen.
    '''
    ''' SCHUTZ VOR HALOS (Bereichsprojektion): die Pyramide schwingt an harten Kanten vor sehr hellem
    ''' oder dunklem Grund ueber; es entstehen dunkle Ringe oder helle Saeume, also Helligkeiten, die
    ''' keine der Aufnahmen an dieser Stelle hat. Mitgefuehrt wird je Punkt die kleinste und groesste
    ''' Helligkeit (Rec. 601) der Aufnahmen, die ihn decken. Wo das Ergebnis darueber oder darunter
    ''' liegt, gilt der Punkt als verletzt; die Maske wird mit einem Quadrat vom Radius
    ''' <see cref="HaloRadius"/> geoeffnet (vereinzelte Punkte bleiben, das ist Rauschen oder feine
    ''' Struktur), drei mal drei weich gemacht, und dort wird die Helligkeit in die Spanne
    ''' zurueckgeholt, kleine Verletzungen anteilig, ab <see cref="FullViolation"/> ganz. Zurueckgeholt
    ''' wird mit einem Faktor auf alle drei Kanaele, der Farbton bleibt also.
    '''
    ''' STRUKTURLOSE FLAECHEN GLAETTEN: wo die schaerfste Aufnahme kaum schaerfer ist als der Durchschnitt
    ''' (das groesste Schaerfemass hoechstens (1 + t) mal dem mittleren), traegt keine Aufnahme mehr
    ''' Zeichnung als die anderen; dort nimmt die feinste Stufe der Pyramide den Mittelwert aller
    ''' Aufnahmen statt der Wahl nach Schaerfe, das Rauschen mittelt sich. Bis (1 + 2t) laeuft der
    ''' Uebergang linear aus. Das Verhaeltnis allein genuegt nicht: sind mehrere Aufnahmen gleich scharf
    ''' (viele aus der Hand), saehen auch Fell und Geflecht so aus, und mit wenigen Aufnahmen ist es ohnehin
    ''' klein. Gemittelt wird deshalb nur, wo das mittlere Schaerfemass auf der Hoehe des Rauschens liegt
    ''' (<see cref="NoiseCurve"/>). Ausgenommen sind Aufnahmen, die an der Stelle das Gewicht null haben
    ''' (Maske fuer Bewegung, Meiden).
    ''' </summary>
    Public NotInheritable Class FocusStackFinish

        ''' <summary>Radius des Oeffnens der Halo-Maske in Punkten; 0 schaltet den Schutz ab.</summary>
        Public Property HaloRadius As Integer

        ''' <summary>t fuer "strukturlose Flaechen glaetten"; 0 schaltet es ab.</summary>
        Public Property SmoothFeatureless As Double

        ''' <summary>Ab dieser Ueberschreitung (Wurzelbereich, 0 bis 1) gilt ein Punkt als verletzt:
        ''' rund eine Stufe von 255.</summary>
        Public Const Tolerance As Single = 0.004F

        ''' <summary>Ab dieser Ueberschreitung wird ganz zurueckgeholt, darunter anteilig.</summary>
        Public Const FullViolation As Single = 0.02F

        ''' <summary>Bis zu diesem Vielfachen der Rauschhoehe (<see cref="NoiseCurve"/>) gilt das mittlere
        ''' Schaerfemass als strukturlos ...</summary>
        Private Const FlatEnergy As Double = 1.5
        ''' <summary>... ab diesem sicher als Struktur, dazwischen anteilig.</summary>
        Private Const TexturedEnergy As Double = 2.5

        ''' <summary>Stufen der Helligkeit in <see cref="NoiseCurve"/> und die Zahl der Felder, ab der eine zaehlt.</summary>
        Private Const CurveSteps As Integer = 20
        Private Const MinimumCurveBlocks As Integer = 20

        ''' <summary>Hoechstes Verhaeltnis, um das ein Punkt aufgehellt wird.</summary>
        Private Const MaxRatio As Single = 4.0F

        Public ReadOnly Property UsesRange As Boolean
            Get
                Return HaloRadius > 0
            End Get
        End Property

        Public ReadOnly Property UsesSmoothing As Boolean
            Get
                Return SmoothFeatureless > 0
            End Get
        End Property

        Friend Shared Function Luma(values As Single(), p As Integer) As Single
            Return 0.299F * values(p * 3) + 0.587F * values(p * 3 + 1) + 0.114F * values(p * 3 + 2)
        End Function

        ''' <summary>Fuehrt kleinste und groesste Helligkeit nach (nur gedeckte Punkte).</summary>
        Friend Shared Sub ObserveRange(fusion As Single(), covered As Byte(), width As Integer, height As Integer,
                                       rangeMin As Single(), rangeMax As Single(), parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        If covered IsNot Nothing AndAlso covered(p) = 0 Then Continue For
                        Dim l = Luma(fusion, p)
                        If l < rangeMin(p) Then rangeMin(p) = l
                        If l > rangeMax(p) Then rangeMax(p) = l
                    Next
                End Sub)
        End Sub

        ''' <summary>Fuehrt fuer das Glaetten Summe und Groesstes des Schaerfemasses, die Zahl der
        ''' beitragenden Aufnahmen und die ungewichtete Summe der feinsten Stufe nach. Es zaehlt nur, wo
        ''' die Aufnahme deckt und ihr Gewicht auf der feinsten Stufe nicht null ist.</summary>
        Friend Shared Sub ObserveFlat(energy As Single(), finestBand As Single(), finestWeight As Single(), covered As Byte(),
                                      width As Integer, height As Integer, energySum As Single(), energyMax As Single(),
                                      contributors As Single(), plainSum As Single(), parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        If covered IsNot Nothing AndAlso covered(p) = 0 Then Continue For
                        If finestWeight(p) <= 0 Then Continue For
                        Dim e = energy(p)
                        energySum(p) += e
                        If e > energyMax(p) Then energyMax(p) = e
                        contributors(p) += 1.0F
                        plainSum(p * 3) += finestBand(p * 3)
                        plainSum(p * 3 + 1) += finestBand(p * 3 + 1)
                        plainSum(p * 3 + 2) += finestBand(p * 3 + 2)
                    Next
                End Sub)
        End Sub

        ''' <summary>Die Hoehe des Schaerfemasses, die reines Rauschen gibt, je Stufe der Helligkeit (Gruen im
        ''' Wurzelbereich, <see cref="CurveSteps"/> Stufen). Ein Wert fuer das ganze Bild taugt dafuer nicht:
        ''' das Rauschen ist in den Tiefen bis viermal so stark wie in den Lichtern, und in einem Bild voller
        ''' Struktur ist auch dessen Median Struktur. Je Stufe gilt das untere Zehntel der Felder von
        ''' 32 x 32 Punkten ohne gesaettigte Stelle; eine Stufe mit zu wenigen Feldern nimmt die naechste mit
        ''' genug, ohne eine einzige gilt <paramref name="fallback"/>.</summary>
        Friend Shared Function NoiseCurve(refFusion As Single(), laplaceSquared As Single(), saturated As Byte(),
                                          width As Integer, height As Integer, fallback As Double, parallel As ParallelOptions) As Double()
            Const size As Integer = 32
            Dim columns = width \ size, rows = height \ size
            Dim energies(Math.Max(0, columns * rows - 1)) As Double
            Dim steps(energies.Length - 1) As Integer
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    For column = 0 To columns - 1
                        Dim e = 0.0, g = 0.0
                        Dim usable = True
                        For y = row * size To (row + 1) * size - 1
                            For p = y * width + column * size To y * width + (column + 1) * size - 1
                                If saturated(p) <> 0 Then usable = False
                                e += laplaceSquared(p)
                                g += refFusion(p * 3 + 1)
                            Next
                        Next
                        energies(row * columns + column) = e / (size * size)
                        steps(row * columns + column) = If(usable, CurveIndex(CSng(g / (size * size))), -1)
                    Next
                End Sub)
            Dim curve(CurveSteps - 1) As Double
            Dim known As New List(Of Integer)()
            For i = 0 To CurveSteps - 1
                Dim wanted = i
                Dim values = Enumerable.Range(0, columns * rows).Where(Function(b) steps(b) = wanted).Select(Function(b) energies(b)).OrderBy(Function(v) v).ToArray()
                If values.Length < MinimumCurveBlocks Then Continue For
                curve(i) = values(values.Length \ 10)
                known.Add(i)
            Next
            For i = 0 To CurveSteps - 1
                Dim wanted = i
                If known.Count = 0 Then
                    curve(i) = fallback
                ElseIf Not known.Contains(i) Then
                    curve(i) = curve(known.OrderBy(Function(k) Math.Abs(k - wanted)).First())
                End If
            Next
            Return curve
        End Function

        Friend Shared Function CurveIndex(green As Single) As Integer
            Return Math.Max(0, Math.Min(CurveSteps - 1, CInt(Math.Floor(green * CurveSteps))))
        End Function

        ''' <summary>Mischt die (schon durch die Gewichte geteilte) feinste Stufe zum Mittelwert, wo keine
        ''' Aufnahme hervorsticht und die Stelle nur Rauschen zeigt. Gibt den Anteil der Punkte zurueck, die ganz gemittelt wurden.</summary>
        Friend Shared Function SmoothFinestLevel(finest As Single(), width As Integer, height As Integer, t As Double,
                                                 energySum As Single(), energyMax As Single(), contributors As Single(),
                                                 plainSum As Single(), refPixels As Single(), noiseCurve As Double(),
                                                 parallel As ParallelOptions) As Double
            Dim full = 0L
            Dim gate As New Object()
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim local = 0L
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim n = contributors(p)
                        If n < 2 Then Continue For
                        Dim mean = energySum(p) / n
                        Dim ratio = If(mean > 0, energyMax(p) / mean, 1.0)
                        Dim a = If(ratio <= 1 + t, 1.0, Math.Max(0.0, 1.0 - (ratio - 1 - t) / t))
                        If a <= 0 Then Continue For
                        ' Nur, was auf der Hoehe des Rauschens liegt: gleich scharfe Struktur in mehreren
                        ' Aufnahmen saehe sonst ebenso strukturlos aus.
                        Dim noise = noiseCurve(CurveIndex(FocusStackService.FusionValue(refPixels(p * 3 + 1))))
                        If mean > FlatEnergy * noise Then a *= Math.Max(0.0, 1.0 - (mean / Math.Max(noise, 1.0E-30) - FlatEnergy) / (TexturedEnergy - FlatEnergy))
                        If a <= 0 Then Continue For
                        If a >= 1 Then local += 1
                        Dim k = CSng(a)
                        For c = 0 To 2
                            finest(p * 3 + c) = (1 - k) * finest(p * 3 + c) + k * plainSum(p * 3 + c) / n
                        Next
                    Next
                    SyncLock gate
                        full += local
                    End SyncLock
                End Sub)
            Return full / CDbl(Math.Max(1L, CLng(width) * height))
        End Function

        ''' <summary>Holt die Helligkeit des Ergebnisses (Wurzelbereich) in die Spanne der Aufnahmen
        ''' zurueck, wo die Verletzung eine geoeffnete Flaeche bildet. Gibt den Anteil verletzter Punkte
        ''' vorher und nachher zurueck (Toleranz <see cref="Tolerance"/>).</summary>
        Friend Shared Function ProjectRange(fused As Single(), width As Integer, height As Integer, radius As Integer,
                                            rangeMin As Single(), rangeMax As Single(),
                                            parallel As ParallelOptions) As (Before As Double, After As Double)
            Dim count = width * height
            Dim violation(count - 1) As Single
            Dim marked(count - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim l = Luma(fused, p)
                        Dim v = Math.Max(rangeMin(p) - l, l - rangeMax(p))
                        If v > 0 Then violation(p) = v
                        If v > Tolerance Then marked(p) = 1
                    Next
                End Sub)
            Dim before = CountMarked(marked) / CDbl(count)
            ' Oeffnen: erst schrumpfen (ein Punkt bleibt, wenn sein ganzes Quadrat verletzt ist; ausserhalb
            ' des Bildes zaehlt als verletzt, damit der Rand nicht abbroeckelt), dann wachsen.
            Dim unmarked(count - 1) As Byte
            For i = 0 To count - 1
                unmarked(i) = CByte(1 - marked(i))
            Next
            Dim holes = WindowCount(unmarked, width, height, radius, parallel)
            Dim eroded(count - 1) As Byte
            For i = 0 To count - 1
                If marked(i) <> 0 AndAlso holes(i) = 0 Then eroded(i) = 1
            Next
            Dim reach = WindowCount(eroded, width, height, radius, parallel)
            Dim opened(count - 1) As Single
            For i = 0 To count - 1
                If reach(i) > 0 Then opened(i) = 1.0F
            Next
            Dim soft = BoxMean3(opened, width, height, parallel)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim a = soft(p)
                        Dim v = violation(p)
                        If a <= 0 OrElse v <= 0 Then Continue For
                        Dim l = Luma(fused, p)
                        Dim target = Math.Min(rangeMax(p), Math.Max(rangeMin(p), l))
                        Dim k = a * Math.Min(1.0F, v / FullViolation)
                        ' Alle drei Kanaele im selben Verhaeltnis: die Kanaele sind Kamera-RGB ohne
                        ' Weissabgleich, eine gleiche Verschiebung faerbte (gemessen: dunkler Grund wurde
                        ' violett). Bei fast schwarzem Punkt ist das Verhaeltnis begrenzt.
                        Dim ratio = If(l > 0.0001F, Math.Min(MaxRatio, target / l), MaxRatio)
                        Dim scale = 1.0F + k * (ratio - 1.0F)
                        fused(p * 3) *= scale : fused(p * 3 + 1) *= scale : fused(p * 3 + 2) *= scale
                    Next
                End Sub)
            Dim after = 0L
            For p = 0 To count - 1
                Dim l = Luma(fused, p)
                If Math.Max(rangeMin(p) - l, l - rangeMax(p)) > Tolerance Then after += 1
            Next
            Return (before, after / CDbl(count))
        End Function

        Private Shared Function CountMarked(mask As Byte()) As Long
            Dim n = 0L
            For Each m In mask
                n += m
            Next
            Return n
        End Function

        ''' <summary>Zahl der Punkte ungleich 0 im Quadrat vom Radius <paramref name="radius"/> um jeden Punkt
        ''' (nur im Bild), getrennt in Zeilen und Spalten mit laufender Summe.</summary>
        Private Shared Function WindowCount(mask As Byte(), width As Integer, height As Integer, radius As Integer,
                                            parallel As ParallelOptions) As Integer()
            Dim rows(mask.Length - 1) As Integer
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim row = y * width
                    Dim sum = 0
                    For x = 0 To Math.Min(radius, width - 1)
                        sum += mask(row + x)
                    Next
                    For x = 0 To width - 1
                        rows(row + x) = sum
                        Dim add = x + radius + 1, remove = x - radius
                        If add < width Then sum += mask(row + add)
                        If remove >= 0 Then sum -= mask(row + remove)
                    Next
                End Sub)
            Dim result(mask.Length - 1) As Integer
            System.Threading.Tasks.Parallel.For(0, width, parallel,
                Sub(x)
                    Dim sum = 0
                    For y = 0 To Math.Min(radius, height - 1)
                        sum += rows(y * width + x)
                    Next
                    For y = 0 To height - 1
                        result(y * width + x) = sum
                        Dim add = y + radius + 1, remove = y - radius
                        If add < height Then sum += rows(add * width + x)
                        If remove >= 0 Then sum -= rows(remove * width + x)
                    Next
                End Sub)
            Return result
        End Function

        Private Shared Function BoxMean3(values As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim result(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim sum = 0.0F, n = 0
                        For dy = -1 To 1
                            Dim yy = y + dy
                            If yy < 0 OrElse yy >= height Then Continue For
                            For dx = -1 To 1
                                Dim xx = x + dx
                                If xx < 0 OrElse xx >= width Then Continue For
                                sum += values(yy * width + xx) : n += 1
                            Next
                        Next
                        result(y * width + x) = sum / n
                    Next
                End Sub)
            Return result
        End Function

    End Class

End Namespace
