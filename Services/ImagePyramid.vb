Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Eine Stufe einer Pyramide: Masse, Zahl der Kanaele je Punkt und die Werte zeilenweise.</summary>
    Public NotInheritable Class PyramidLevel
        Public Property Width As Integer
        Public Property Height As Integer
        Public Property Channels As Integer
        Public Property Values As Single()

        Public Shared Function Create(width As Integer, height As Integer, channels As Integer) As PyramidLevel
            Return New PyramidLevel With {.Width = width, .Height = height, .Channels = channels,
                                          .Values = New Single(CInt(CLng(width) * height * channels) - 1) {}}
        End Function
    End Class

    ''' <summary>
    ''' Gauss- und Laplace-Pyramiden nach Burt und Adelson (1983) fuer das Mischen mehrerer Aufnahmen
    ''' (Fokusstapel, spaeter die Ueberblendung im Panorama). Verkleinert wird mit dem Binomialfilter
    ''' 1 4 6 4 1 und jedem zweiten Punkt, vergroessert mit 1 6 1 / 8 an geraden und 1 1 / 2 an ungeraden
    ''' Stellen, je getrennt nach Zeilen und Spalten, am Rand wiederholt. Jeder Punkt wird von genau
    ''' einem Faden gerechnet; die Ergebnisse sind bitgleich ueber die Fadenzahl.
    ''' </summary>
    Public NotInheritable Class ImagePyramid

        Private Sub New()
        End Sub

        ''' <summary>So viele Stufen, dass die kleinste noch mindestens <paramref name="smallest"/> Punkte
        ''' an der kuerzeren Seite hat (mindestens eine).</summary>
        Public Shared Function LevelCount(width As Integer, height As Integer, smallest As Integer) As Integer
            Dim count = 1
            Dim side = Math.Min(width, height)
            While (side + 1) \ 2 >= smallest
                side = (side + 1) \ 2
                count += 1
            End While
            Return count
        End Function

        ''' <summary>Die naechstkleinere Stufe ((w+1)/2 mal (h+1)/2).</summary>
        Public Shared Function Reduce(source As PyramidLevel, parallel As ParallelOptions) As PyramidLevel
            Dim w = source.Width, h = source.Height, c = source.Channels
            Dim nw = (w + 1) \ 2, nh = (h + 1) \ 2
            ' Erst die Zeilen auf halbe Breite, dann die Spalten auf halbe Hoehe.
            Dim rows = PyramidLevel.Create(nw, h, c)
            Dim src = source.Values, half = rows.Values
            System.Threading.Tasks.Parallel.For(0, h, parallel,
                Sub(y)
                    Dim o = y * w
                    For x = 0 To nw - 1
                        Dim cx = 2 * x
                        Dim x0 = Math.Max(0, cx - 2), x1 = Math.Max(0, cx - 1), x3 = Math.Min(w - 1, cx + 1), x4 = Math.Min(w - 1, cx + 2)
                        Dim x2 = Math.Min(w - 1, cx)
                        For k = 0 To c - 1
                            half((y * nw + x) * c + k) = CSng((src((o + x0) * c + k) + 4.0 * src((o + x1) * c + k) + 6.0 * src((o + x2) * c + k) +
                                                              4.0 * src((o + x3) * c + k) + src((o + x4) * c + k)) / 16.0)
                        Next
                    Next
                End Sub)
            Dim result = PyramidLevel.Create(nw, nh, c)
            Dim dst = result.Values
            System.Threading.Tasks.Parallel.For(0, nh, parallel,
                Sub(y)
                    Dim cy = 2 * y
                    Dim y0 = Math.Max(0, cy - 2), y1 = Math.Max(0, cy - 1), y2 = Math.Min(h - 1, cy), y3 = Math.Min(h - 1, cy + 1), y4 = Math.Min(h - 1, cy + 2)
                    For x = 0 To nw - 1
                        For k = 0 To c - 1
                            Dim i = x * c + k
                            dst((y * nw + x) * c + k) = CSng((half(y0 * nw * c + i) + 4.0 * half(y1 * nw * c + i) + 6.0 * half(y2 * nw * c + i) +
                                                              4.0 * half(y3 * nw * c + i) + half(y4 * nw * c + i)) / 16.0)
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Vergroessert eine Stufe auf <paramref name="width"/> mal <paramref name="height"/>.</summary>
        Public Shared Function Expand(source As PyramidLevel, width As Integer, height As Integer, parallel As ParallelOptions) As PyramidLevel
            Dim sw = source.Width, sh = source.Height, c = source.Channels
            Dim rows = PyramidLevel.Create(width, sh, c)
            Dim src = source.Values, half = rows.Values
            System.Threading.Tasks.Parallel.For(0, sh, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim i = x \ 2
                        For k = 0 To c - 1
                            Dim a = src((y * sw + Math.Max(0, i - 1)) * c + k)
                            Dim b = src((y * sw + Math.Min(sw - 1, i)) * c + k)
                            Dim n = src((y * sw + Math.Min(sw - 1, i + 1)) * c + k)
                            half((y * width + x) * c + k) = If(x Mod 2 = 0, CSng((a + 6.0 * b + n) / 8.0), CSng((b + n) / 2.0))
                        Next
                    Next
                End Sub)
            Dim result = PyramidLevel.Create(width, height, c)
            Dim dst = result.Values
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim j = y \ 2
                    Dim ya = Math.Max(0, j - 1), yb = Math.Min(sh - 1, j), yn = Math.Min(sh - 1, j + 1)
                    For x = 0 To width - 1
                        For k = 0 To c - 1
                            Dim i = x * c + k
                            Dim a = half(ya * width * c + i), b = half(yb * width * c + i), n = half(yn * width * c + i)
                            dst((y * width + x) * c + k) = If(y Mod 2 = 0, CSng((a + 6.0 * b + n) / 8.0), CSng((b + n) / 2.0))
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Zaehlt die vergroesserte Stufe mal <paramref name="factor"/> zu <paramref name="target"/>
        ''' hinzu: dasselbe wie <see cref="Expand"/> und danach addieren, aber ohne das vergroesserte Bild je
        ''' ganz im Speicher zu haben.</summary>
        Public Shared Sub AddExpanded(target As PyramidLevel, source As PyramidLevel, factor As Single, parallel As ParallelOptions)
            Const RowsPerPart As Integer = 64
            Dim width = target.Width, height = target.Height, c = target.Channels
            Dim sw = source.Width, sh = source.Height
            Dim src = source.Values, dst = target.Values
            System.Threading.Tasks.Parallel.For(0, (height + RowsPerPart - 1) \ RowsPerPart, parallel,
                Sub(part)
                    ' Drei verbreiterte Zeilen der Quelle, die naechste an der Stelle Zeile Mod 3.
                    Dim rows = {New Single(width * c - 1) {}, New Single(width * c - 1) {}, New Single(width * c - 1) {}}
                    Dim held = {-1, -1, -1}
                    For y = part * RowsPerPart To Math.Min(height, (part + 1) * RowsPerPart) - 1
                        Dim j = y \ 2
                        Dim ya = Math.Max(0, j - 1), yb = Math.Min(sh - 1, j), yn = Math.Min(sh - 1, j + 1)
                        For Each sy In {ya, yb, yn}
                            If held(sy Mod 3) = sy Then Continue For
                            WidenRow(src, sy * sw * c, sw, rows(sy Mod 3), width, c)
                            held(sy Mod 3) = sy
                        Next
                        Dim above = rows(ya Mod 3), own = rows(yb Mod 3), below = rows(yn Mod 3)
                        Dim start = y * width * c
                        If y Mod 2 = 0 Then
                            For i = 0 To width * c - 1
                                dst(start + i) += factor * CSng((above(i) + 6.0 * own(i) + below(i)) / 8.0)
                            Next
                        Else
                            For i = 0 To width * c - 1
                                dst(start + i) += factor * CSng((own(i) + below(i)) / 2.0)
                            Next
                        End If
                    Next
                End Sub)
        End Sub

        ''' <summary>Eine Zeile der Quelle auf <paramref name="width"/> Punkte, wie in <see cref="Expand"/>.</summary>
        Private Shared Sub WidenRow(src As Single(), start As Integer, sw As Integer, row As Single(), width As Integer, c As Integer)
            For x = 0 To width - 1
                Dim i = x \ 2
                Dim left = start + Math.Max(0, i - 1) * c, own = start + Math.Min(sw - 1, i) * c, right = start + Math.Min(sw - 1, i + 1) * c
                For k = 0 To c - 1
                    row(x * c + k) = If(x Mod 2 = 0, CSng((src(left + k) + 6.0 * src(own + k) + src(right + k)) / 8.0), CSng((src(own + k) + src(right + k)) / 2.0))
                Next
            Next
        End Sub

        ''' <summary>Die Gauss-Pyramide mit <paramref name="levels"/> Stufen, die erste ist die Quelle.</summary>
        Public Shared Function Gaussian(source As PyramidLevel, levels As Integer, parallel As ParallelOptions) As List(Of PyramidLevel)
            Dim result As New List(Of PyramidLevel) From {source}
            For i = 1 To levels - 1
                result.Add(Reduce(result(i - 1), parallel))
            Next
            Return result
        End Function

        ''' <summary>Die Laplace-Pyramide: je Stufe der Unterschied zur vergroesserten naechsten, die
        ''' letzte ist die kleinste Gauss-Stufe selbst.</summary>
        Public Shared Function Laplacian(source As PyramidLevel, levels As Integer, parallel As ParallelOptions) As List(Of PyramidLevel)
            Dim gauss = Gaussian(source, levels, parallel)
            Dim result As New List(Of PyramidLevel)()
            For i = 0 To levels - 2
                Dim up = Expand(gauss(i + 1), gauss(i).Width, gauss(i).Height, parallel)
                Dim own = gauss(i).Values, upValues = up.Values
                Dim band = PyramidLevel.Create(gauss(i).Width, gauss(i).Height, gauss(i).Channels)
                Dim bandValues = band.Values
                System.Threading.Tasks.Parallel.For(0, band.Height, parallel,
                    Sub(y)
                        Dim rowLength = band.Width * band.Channels
                        For i2 = y * rowLength To (y + 1) * rowLength - 1
                            bandValues(i2) = own(i2) - upValues(i2)
                        Next
                    End Sub)
                result.Add(band)
            Next
            result.Add(gauss(levels - 1))
            Return result
        End Function

        ''' <summary>Wie <see cref="Laplacian"/>, bitgleich, aber an Ort und Stelle: die Werte von
        ''' <paramref name="source"/> werden zur feinsten Stufe und sind danach verbraucht. Jede Stufe braucht
        ''' nur die naechste noch unveraenderte Gauss-Stufe, also von fein nach grob. Spart gegen
        ''' <see cref="Laplacian"/> das vergroesserte Bild und das eigene Feld je Stufe.</summary>
        Public Shared Function LaplacianInPlace(source As PyramidLevel, levels As Integer, parallel As ParallelOptions) As List(Of PyramidLevel)
            Dim result = Gaussian(source, levels, parallel)
            For i = 0 To levels - 2
                AddExpanded(result(i), result(i + 1), -1.0F, parallel)
            Next
            Return result
        End Function

        ''' <summary>Setzt eine Laplace-Pyramide wieder zu einem Bild zusammen.</summary>
        Public Shared Function Collapse(bands As List(Of PyramidLevel), parallel As ParallelOptions) As PyramidLevel
            Dim current = bands(bands.Count - 1)
            For i = bands.Count - 2 To 0 Step -1
                Dim band = bands(i)
                Dim up = Expand(current, band.Width, band.Height, parallel)
                Dim upValues = up.Values, bandValues = band.Values
                System.Threading.Tasks.Parallel.For(0, band.Height, parallel,
                    Sub(y)
                        Dim rowLength = band.Width * band.Channels
                        For i2 = y * rowLength To (y + 1) * rowLength - 1
                            upValues(i2) += bandValues(i2)
                        Next
                    End Sub)
                current = up
            Next
            Return current
        End Function

        ''' <summary>Mischt eine Aufnahme in die Summen je Stufe: je Punkt das Gewicht der Gauss-Stufe in
        ''' <paramref name="weightSums"/> und Gewicht mal Band (drei Kanaele) in <paramref name="bandSums"/>.
        ''' Fokusstapel und Belichtungsverschmelzung mischen so in einem Durchgang mit festem Speicher.</summary>
        Public Shared Sub AccumulateWeighted(bandSums As List(Of PyramidLevel), weightSums As List(Of PyramidLevel),
                                             bands As List(Of PyramidLevel), weights As List(Of PyramidLevel),
                                             parallel As ParallelOptions)
            For l = 0 To bands.Count - 1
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

        ''' <summary>Teilt die Summen je Stufe durch ihr Gewicht (Punkte ohne Gewicht bleiben 0); danach
        ''' ist <paramref name="bandSums"/> die gemischte Laplace-Pyramide.</summary>
        Public Shared Sub NormalizeWeighted(bandSums As List(Of PyramidLevel), weightSums As List(Of PyramidLevel),
                                            parallel As ParallelOptions)
            For l = 0 To bandSums.Count - 1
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
        End Sub

    End Class

End Namespace
