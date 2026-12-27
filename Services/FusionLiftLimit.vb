Imports System
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Begrenzt die Anhebung der Belichtungsverschmelzung (<see cref="ExposureFusion"/>), statt sie bei Weiss
    ''' abzuschneiden. Die groben Stufen der Pyramide heben die Umgebung mit an: ein helles Fenster in einem
    ''' dunklen Raum kommt so ueber Weiss, obwohl eine Aufnahme dort Zeichnung hat, und beim Abschneiden ginge
    ''' sie verloren.
    '''
    ''' Bezug ist das Mittel derselben Aufnahmen mit denselben Gewichten je Punkt, ohne Pyramide: es liegt
    ''' immer zwischen den Quellen, also nie ueber Weiss. Das Ergebnis ist dieses Mittel plus ein Anteil des
    ''' Unterschieds zur Verschmelzung, EIN Anteil fuer alle drei Kanaele. Der Anteil steht auf Feldern von
    ''' <see cref="Block"/> Punkten und wird kantentreu geglaettet (geleiteter Filter, Leitbild ist das Mittel),
    ''' damit die Zeichnung im Fenster bleibt und an seiner Kante kein Saum entsteht. Was danach noch ueber
    ''' <see cref="Knee"/> liegt, laeuft weich gegen Weiss aus.
    '''
    ''' Gerechnet wird nur in der Umgebung von Stellen ueber Weiss, mit weichem Uebergang. Ueberall sonst, und
    ''' im ganzen Bild, wenn nichts ueber Weiss liegt, bleiben die Werte der Verschmelzung unveraendert.
    ''' </summary>
    Friend NotInheritable Class FusionLiftLimit

        ''' <summary>Kantenlaenge der Felder fuer den Anteil.</summary>
        Friend Const Block As Integer = 4
        ''' <summary>Dorthin zielt die Begrenzung (Werte der Datei). Tiefer laesst mehr Raum fuer die Zeichnung,
        ''' fasst aber mehr vom Bild an. Gemessen gegen 0,90 und 0,94.</summary>
        Friend Const Aim As Single = 0.85F
        ''' <summary>Ab hier laeuft der Rest weich gegen Weiss aus.</summary>
        Friend Const Knee As Single = 0.94F
        ''' <summary>Glaettung des geleiteten Filters: kleiner haelt sich enger an die Kanten, groesser laesst
        ''' mehr Zeichnung. Gemessen gegen 0,002 und 0,05.</summary>
        Private Const Smoothing As Single = 0.01F
        ''' <summary>So weit ueber Weiss gilt die Begrenzung ganz, darunter anteilig.</summary>
        Private Const FadeIn As Single = 0.02F

        Private Sub New()
        End Sub

        ''' <summary>Begrenzt <paramref name="fused"/> an Ort und Stelle; <paramref name="point"/> ist das Mittel je
        ''' Punkt, beide drei Kanaele in den Werten der Datei. Danach liegt in der Umgebung heller Stellen
        ''' nichts mehr ueber Weiss; Werte unter 0 bleiben Sache des Aufrufers.</summary>
        Friend Shared Sub Apply(fused As Single(), point As Single(), width As Integer, height As Integer, parallel As ParallelOptions)
            Dim columns = (width + Block - 1) \ Block, rows = (height + Block - 1) \ Block
            Dim radius = Math.Max(4, Math.Max(width, height) \ 100 \ Block)
            Dim share(columns * rows - 1) As Single, guide(columns * rows - 1) As Single, over(columns * rows - 1) As Single
            Dim rowOver(rows - 1) As Boolean
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(by)
                    For bx = 0 To columns - 1
                        Dim sum = 0.0F, light = 0.0F, most = 0.0F
                        Dim count = 0
                        For y = by * Block To Math.Min(height, (by + 1) * Block) - 1
                            For x = bx * Block To Math.Min(width, (bx + 1) * Block) - 1
                                Dim o = (y * width + x) * 3
                                Dim high = Highest(fused, o), low = Highest(point, o)
                                Dim part = 1.0F
                                If high - low > 0.0001F Then
                                    part = Math.Clamp((Math.Min(high, Math.Max(low, Aim)) - low) / (high - low), 0.0F, 1.0F)
                                End If
                                sum += part
                                light += low
                                most = Math.Max(most, high)
                                count += 1
                            Next
                        Next
                        Dim b = by * columns + bx
                        share(b) = sum / count
                        guide(b) = light / count
                        over(b) = Math.Clamp((most - 1.0F) / FadeIn, 0.0F, 1.0F)
                        If over(b) > 0.0F Then rowOver(by) = True
                    Next
                End Sub)
            If Array.IndexOf(rowOver, True) < 0 Then Return

            Dim near = Surroundings(over, columns, rows, radius, parallel)
            Dim slope As Single() = Nothing, offset As Single() = Nothing
            GuidedShare(share, guide, columns, rows, radius, slope, offset, parallel)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim fy = Math.Clamp((y + 0.5F) / Block - 0.5F, 0.0F, rows - 1.0F)
                    Dim y0 = CInt(Math.Floor(fy))
                    Dim y1 = Math.Min(rows - 1, y0 + 1)
                    fy -= y0
                    For x = 0 To width - 1
                        Dim fx = Math.Clamp((x + 0.5F) / Block - 0.5F, 0.0F, columns - 1.0F)
                        Dim x0 = CInt(Math.Floor(fx))
                        Dim x1 = Math.Min(columns - 1, x0 + 1)
                        fx -= x0
                        Dim a = y0 * columns + x0, b = y0 * columns + x1, c = y1 * columns + x0, d = y1 * columns + x1
                        Dim strength = Between(near, a, b, c, d, fx, fy)
                        If strength <= 0.0F Then Continue For
                        Dim o = (y * width + x) * 3
                        Dim low = Highest(point, o), high = Highest(fused, o)
                        Dim part = Math.Clamp(Between(slope, a, b, c, d, fx, fy) * low + Between(offset, a, b, c, d, fx, fy), 0.0F, 1.0F)
                        If high > low Then
                            Dim now = low + (high - low) * part
                            If now > Knee Then part = Math.Clamp((RunOut(low, now) - low) / (high - low), 0.0F, 1.0F)
                        End If
                        part = 1.0F - strength * (1.0F - part)
                        For k = o To o + 2
                            fused(k) = point(k) + (fused(k) - point(k)) * part
                        Next
                    Next
                End Sub)
        End Sub

        Private Shared Function Highest(values As Single(), offset As Integer) As Single
            Return Math.Max(values(offset), Math.Max(values(offset + 1), values(offset + 2)))
        End Function

        Private Shared Function Between(grid As Single(), a As Integer, b As Integer, c As Integer, d As Integer, fx As Single, fy As Single) As Single
            Return (grid(a) * (1.0F - fx) + grid(b) * fx) * (1.0F - fy) + (grid(c) * (1.0F - fx) + grid(d) * fx) * fy
        End Function

        ''' <summary>Der Wert <paramref name="high"/> laeuft ab <see cref="Knee"/> (oder ab dem Mittel
        ''' <paramref name="low"/>, wenn es heller ist) weich gegen Weiss aus.</summary>
        Private Shared Function RunOut(low As Single, high As Single) As Single
            If high <= low Then Return high
            Dim start = Math.Max(low, Knee)
            Dim room = Math.Max(0.001, 1.0 - start)
            Return CSng(start + room * (1.0 - Math.Exp(-(high - start) / room)))
        End Function

        ''' <summary>Die Umgebung der Felder ueber Weiss: groesster Wert im doppelten Umkreis, dann geglaettet;
        ''' ausserhalb bleibt genau 0.</summary>
        Private Shared Function Surroundings(over As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions) As Single()
            Dim reach = radius * 2
            Dim lines(over.Length - 1) As Single, spread(over.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim most = 0.0F
                        For q = Math.Max(0, x - reach) To Math.Min(width - 1, x + reach)
                            most = Math.Max(most, over(y * width + q))
                        Next
                        lines(y * width + x) = most
                    Next
                End Sub)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For q = Math.Max(0, y - reach) To Math.Min(height - 1, y + reach)
                        For x = 0 To width - 1
                            spread(y * width + x) = Math.Max(spread(y * width + x), lines(q * width + x))
                        Next
                    Next
                End Sub)
            Dim result = Box(spread, width, height, radius, parallel)
            For i = 0 To result.Length - 1
                If result(i) < 0.0001F Then result(i) = 0.0F
            Next
            Return result
        End Function

        ''' <summary>Geleiteter Filter: der geglaettete Anteil ist <paramref name="slope"/> mal Leitbild plus
        ''' <paramref name="offset"/>.</summary>
        Private Shared Sub GuidedShare(share As Single(), guide As Single(), width As Integer, height As Integer, radius As Integer,
                                  ByRef slope As Single(), ByRef offset As Single(), parallel As ParallelOptions)
            Dim squares(share.Length - 1) As Single, products(share.Length - 1) As Single
            For i = 0 To share.Length - 1
                squares(i) = guide(i) * guide(i)
                products(i) = guide(i) * share(i)
            Next
            Dim meanGuide = Box(guide, width, height, radius, parallel), meanShare = Box(share, width, height, radius, parallel)
            squares = Box(squares, width, height, radius, parallel)
            products = Box(products, width, height, radius, parallel)
            For i = 0 To share.Length - 1
                Dim a = (products(i) - meanGuide(i) * meanShare(i)) / (squares(i) - meanGuide(i) * meanGuide(i) + Smoothing)
                products(i) = a
                squares(i) = meanShare(i) - a * meanGuide(i)
            Next
            slope = Box(products, width, height, radius, parallel)
            offset = Box(squares, width, height, radius, parallel)
        End Sub

        ''' <summary>Mittel im Quadrat mit <paramref name="radius"/>, am Rand ueber die vorhandenen Felder.</summary>
        Private Shared Function Box(values As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions) As Single()
            Dim lines(values.Length - 1) As Single, result(values.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel, Sub(y) BoxLine(values, lines, y * width, 1, width, radius))
            System.Threading.Tasks.Parallel.For(0, width, parallel, Sub(x) BoxLine(lines, result, x, width, height, radius))
            Return result
        End Function

        Private Shared Sub BoxLine(source As Single(), target As Single(), first As Integer, stepSize As Integer, length As Integer, radius As Integer)
            Dim sum = 0.0
            Dim count = 0
            For i = 0 To Math.Min(radius, length) - 1
                sum += source(first + i * stepSize)
                count += 1
            Next
            For i = 0 To length - 1
                If i + radius < length Then
                    sum += source(first + (i + radius) * stepSize)
                    count += 1
                End If
                If i - radius - 1 >= 0 Then
                    sum -= source(first + (i - radius - 1) * stepSize)
                    count -= 1
                End If
                target(first + i * stepSize) = CSng(sum / count)
            Next
        End Sub

    End Class

End Namespace
