Imports System
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Flecken anzeigen: eine graue Ansicht des Bildes, in der gleichmaessige Flaechen
    ''' mittelgrau stehen, Sensorstaub dunkel und helle Flecken hell.
    '''
    ''' <para>WIE: die Helligkeit (Rec. 709 auf den sRGB-Werten) minus ihr weites Mittel. Ein Verlauf
    ''' wie der im Himmel hebt sich dabei weg, uebrig bleibt, was kleiner ist als das Mittel weit. Eine
    ''' schmale Glaettung vorweg nimmt das Rauschen. Beide Weiten sind Anteile der LANGEN KANTE:
    ''' derselbe Fleck sieht in jeder Vorschaugroesse gleich aus und haengt nicht am Zoom.</para>
    '''
    ''' <para>ZWEI SCHRITTE: <see cref="BuildMap"/> rechnet den Unterschied einmal je Bildstand,
    ''' <see cref="Render"/> verstaerkt ihn nach der Empfindlichkeit. Der Regler braucht damit keine
    ''' neue Weichzeichnung.</para></summary>
    Public NotInheritable Class DustViewService
        Private Sub New()
        End Sub

        Public Const DefaultSensitivity As Double = 50

        ''' <summary>Schmale Glaettung gegen das Rauschen, als Anteil der langen Kante.</summary>
        Private Const FineShare As Double = 0.0007

        ''' <summary>Weites Mittel, gegen das verglichen wird, als Anteil der langen Kante.</summary>
        Private Const WideShare As Double = 0.01

        ''' <summary>Verstaerkung bei Empfindlichkeit 0; bis 100 verdoppelt sie sich fuenfmal.</summary>
        Private Const LowestGain As Double = 2.0
        Private Const GainDoublings As Double = 5.0

        ''' <summary>So fein ist eine Tonstufe in der Karte unterteilt.</summary>
        Private Const MapSteps As Integer = 64

        ''' <summary>Breite eines Spaltenstreifens beim senkrechten Glaetten.</summary>
        Private Const StripeWidth As Integer = 32

        ''' <summary>Der Unterschied jedes Bildpunkts zu seiner Umgebung, ohne Verstaerkung.</summary>
        Public NotInheritable Class DustMap
            Public ReadOnly Property Width As Integer
            Public ReadOnly Property Height As Integer
            Friend ReadOnly Property Values As Short()

            ''' <summary>Deckkraft je Punkt, Nothing bei einem ganz deckenden Bild.</summary>
            Friend ReadOnly Property Alpha As Byte()

            Friend Sub New(width As Integer, height As Integer, values As Short(), alpha As Byte())
                Me.Width = width
                Me.Height = height
                Me.Values = values
                Me.Alpha = alpha
            End Sub
        End Class

        ''' <summary>Rechnet die Karte zu <paramref name="source"/> (Bgra8888 oder Rgba8888, Premul oder
        ''' Opaque). Nothing bei leerer Quelle oder anderem Format. Beliebiger Faden; die Quelle wird
        ''' nur gelesen.</summary>
        Public Shared Function BuildMap(source As SKBitmap) As DustMap
            If source Is Nothing OrElse source.Width < 1 OrElse source.Height < 1 Then Return Nothing
            If source.ColorType <> SKColorType.Bgra8888 AndAlso source.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim width = source.Width
            Dim height = source.Height
            Dim count = width * height
            Dim pixels = source.GetPixels()
            If pixels = IntPtr.Zero Then Return Nothing
            Dim rowBytes = source.RowBytes
            Dim redAt = If(source.ColorType = SKColorType.Bgra8888, 2, 0)
            Dim blueAt = 2 - redAt

            Dim fine(count - 1) As Single
            Dim alpha(count - 1) As Byte
            Dim seeThrough = 0
            Parallel.For(0, height,
                Sub(y)
                    Dim row(width * 4 - 1) As Byte
                    Marshal.Copy(IntPtr.Add(pixels, y * rowBytes), row, 0, row.Length)
                    Dim target = y * width
                    Dim open = False
                    For x = 0 To width - 1
                        Dim p = x * 4
                        ' Premultipliziert: ein durchsichtiger Punkt geht mit seinem Gewicht ein.
                        fine(target + x) = 0.2126F * row(p + redAt) + 0.7152F * row(p + 1) + 0.0722F * row(p + blueAt)
                        alpha(target + x) = row(p + 3)
                        If row(p + 3) <> 255 Then open = True
                    Next
                    If open Then Threading.Volatile.Write(seeThrough, 1)
                End Sub)
            Dim opaque = seeThrough = 0 OrElse source.AlphaType = SKAlphaType.Opaque

            Dim longEdge = Math.Max(width, height)
            Dim fineRadius = BoxRadius(longEdge * FineShare)
            Dim wideRadius = Math.Max(1, BoxRadius(longEdge * WideShare))
            Dim wide = DirectCast(fine.Clone(), Single())
            Blur(wide, width, height, wideRadius)
            Blur(fine, width, height, fineRadius)

            ' Durchsichtige Punkte zaehlen nicht mit, sonst zoege ein leerer Rand das Mittel herunter
            ' und die Bildkante stuende als heller Saum da.
            If Not opaque Then
                Dim weight(count - 1) As Single
                For i = 0 To count - 1
                    weight(i) = alpha(i) / 255.0F
                Next
                Dim wideWeight = DirectCast(weight.Clone(), Single())
                Blur(wideWeight, width, height, wideRadius)
                Blur(weight, width, height, fineRadius)
                Parallel.For(0, height,
                    Sub(y)
                        For i = y * width To y * width + width - 1
                            wide(i) = If(wideWeight(i) > 0.001F, wide(i) / wideWeight(i), 0.0F)
                            fine(i) = If(weight(i) > 0.001F, fine(i) / weight(i), wide(i))
                        Next
                    End Sub)
            End If

            Dim values(count - 1) As Short
            Parallel.For(0, height,
                Sub(y)
                    For i = y * width To y * width + width - 1
                        values(i) = CShort(Math.Round((fine(i) - wide(i)) * MapSteps))
                    Next
                End Sub)
            Return New DustMap(width, height, values, If(opaque, Nothing, alpha))
        End Function

        ''' <summary>Die graue Ansicht zu einer Karte. <paramref name="sensitivity"/> geht von 0 bis 100;
        ''' je hoeher, desto schwaechere Flecken werden sichtbar.</summary>
        Public Shared Function Render(map As DustMap, sensitivity As Double) As SKBitmap
            If map Is Nothing Then Return Nothing
            Dim gain = GainFor(sensitivity)
            Dim tones(65535) As Byte
            For i = 0 To 65535
                Dim tone = 128.0 + (i - 32768) / CDbl(MapSteps) * gain
                tones(i) = CByte(Math.Round(Math.Max(0.0, Math.Min(255.0, tone))))
            Next

            Dim width = map.Width
            Dim result = New SKBitmap(New SKImageInfo(width, map.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            Dim pixels = result.GetPixels()
            If pixels = IntPtr.Zero Then
                result.Dispose()
                Return Nothing
            End If
            Dim rowBytes = result.RowBytes
            Parallel.For(0, map.Height,
                Sub(y)
                    Dim row(width * 4 - 1) As Byte
                    Dim start = y * width
                    For x = 0 To width - 1
                        Dim tone = tones(CInt(map.Values(start + x)) + 32768)
                        Dim cover As Byte = 255
                        If map.Alpha IsNot Nothing Then
                            cover = map.Alpha(start + x)
                            tone = CByte((CInt(tone) * CInt(cover) + 127) \ 255)
                        End If
                        Dim p = x * 4
                        row(p) = tone
                        row(p + 1) = tone
                        row(p + 2) = tone
                        row(p + 3) = cover
                    Next
                    Marshal.Copy(row, 0, IntPtr.Add(pixels, y * rowBytes), row.Length)
                End Sub)
            result.NotifyPixelsChanged()
            Return result
        End Function

        ''' <summary>Verstaerkung zu einer Empfindlichkeit.</summary>
        Friend Shared Function GainFor(sensitivity As Double) As Double
            If Double.IsNaN(sensitivity) Then sensitivity = DefaultSensitivity
            Dim share = Math.Max(0.0, Math.Min(100.0, sensitivity)) / 100.0
            Return LowestGain * Math.Pow(2.0, share * GainDoublings)
        End Function

        ''' <summary>Halbe Fensterbreite, mit der drei Kastenmittel hintereinander einem Gauss der
        ''' Breite <paramref name="sigma"/> entsprechen.</summary>
        Private Shared Function BoxRadius(sigma As Double) As Integer
            Return Math.Max(0, CInt(Math.Round((Math.Sqrt(4.0 * sigma * sigma + 1.0) - 1.0) / 2.0)))
        End Function

        ''' <summary>Glaettet an Ort und Stelle mit drei Kastenmitteln je Richtung. Die Laufzeit haengt
        ''' nicht am Radius.</summary>
        Private Shared Sub Blur(data As Single(), width As Integer, height As Integer, radius As Integer)
            If radius < 1 Then Return
            Parallel.For(0, height,
                Sub(y)
                    Dim first(width - 1) As Single
                    Dim second(width - 1) As Single
                    Array.Copy(data, y * width, first, 0, width)
                    BoxThreeTimes(first, second, width, 1, radius)
                    Array.Copy(second, 0, data, y * width, width)
                End Sub)
            ' Senkrecht in schmalen Streifen: Spalte fuer Spalte laege jeder Zugriff in einer anderen
            ' Speicherzeile.
            Dim stripes = (width + StripeWidth - 1) \ StripeWidth
            Parallel.For(0, stripes,
                Sub(stripe)
                    Dim left = stripe * StripeWidth
                    Dim lanes = Math.Min(StripeWidth, width - left)
                    Dim first(height * lanes - 1) As Single
                    Dim second(height * lanes - 1) As Single
                    For y = 0 To height - 1
                        Array.Copy(data, y * width + left, first, y * lanes, lanes)
                    Next
                    BoxThreeTimes(first, second, height, lanes, radius)
                    For y = 0 To height - 1
                        Array.Copy(second, y * lanes, data, y * width + left, lanes)
                    Next
                End Sub)
        End Sub

        ''' <summary>Drei Durchgaenge; das Ergebnis steht in <paramref name="second"/>.</summary>
        Private Shared Sub BoxThreeTimes(first As Single(), second As Single(), count As Integer, lanes As Integer, radius As Integer)
            Dim sums(lanes - 1) As Double
            BoxPass(first, second, count, lanes, radius, sums)
            BoxPass(second, first, count, lanes, radius, sums)
            BoxPass(first, second, count, lanes, radius, sums)
        End Sub

        ''' <summary>Ein Kastenmittel mit laufender Summe ueber <paramref name="lanes"/> verschraenkte
        ''' Reihen. Am Rand mittelt es nur, was da ist.</summary>
        Private Shared Sub BoxPass(source As Single(), target As Single(), count As Integer, lanes As Integer, radius As Integer, sums As Double())
            Array.Clear(sums, 0, lanes)
            Dim filled = Math.Min(radius + 1, count)
            For i = 0 To filled - 1
                For lane = 0 To lanes - 1
                    sums(lane) += source(i * lanes + lane)
                Next
            Next
            For i = 0 To count - 1
                Dim share = 1.0 / filled
                Dim at = i * lanes
                For lane = 0 To lanes - 1
                    target(at + lane) = CSng(sums(lane) * share)
                Next
                Dim entering = i + radius + 1
                If entering < count Then
                    Dim enteringAt = entering * lanes
                    For lane = 0 To lanes - 1
                        sums(lane) += source(enteringAt + lane)
                    Next
                    filled += 1
                End If
                Dim leaving = i - radius
                If leaving >= 0 Then
                    Dim leavingAt = leaving * lanes
                    For lane = 0 To lanes - 1
                        sums(lane) -= source(leavingAt + lane)
                    Next
                    filled -= 1
                End If
            Next
        End Sub

    End Class

End Namespace
