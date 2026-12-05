Imports System
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ' Lichterzug: jeder Kanal wird im weissabgeglichenen Kameraraum zum Mittel der beiden anderen
    ' HINAUFgezogen, nie hinunter, mit einem Gewicht nach seinem eigenen Anteil an der Klemmgrenze.
    ' Nur ein Messschalter (Diagnostics/Lichterzug); ab Werk aus, dann laeuft hier nichts.

    Partial Public Class RawDecodeService

        ''' <summary>MESSSCHALTER, ab Werk 0 (aus): der Lichterzug im Kameraraum
        ''' (<see cref="ApplyHighlightPull"/>), angewandt in DecodeCore auf die linearen Daten vor dem
        ''' Sichern, nach dem Drehpunkt des Kontrasts. 1 nimmt die in den Daten gemessene Klemmgrenze
        ''' (<see cref="MeasureClipLevels"/>), 2 die gerechnete aus den Multiplikatoren
        ''' (<see cref="CameraClipLevels"/>). Wirkt nur mit Entklemmen und mit Daten im Kameraraum; mit
        ''' Lichterrekonstruktion laeuft er danach, auf den Grenzen, die sie gemessen und fuer den
        ''' Kopfraum halbiert hat (dann gleich fuer 1 und 2). Gesetzt per Reflexion (Reglereichung und Einzelbild, REGLER_SCHALTER
        ''' bzw. EINZELBILD_SCHALTER).</summary>
        Friend Shared HighlightPullRule As Integer = 0

        ''' <summary>MESSSCHALTER, ab Werk AUS, nur zusammen mit <see cref="HighlightPullRule"/>: ein ganz
        ''' ausgebrannter Punkt (alle drei Kanaele an ihrer Grenze) wird nicht ueber die Grenze gehoben.
        ''' Sonst zieht der Zug dort die Kanaele mit der tieferen Grenze auf die hoechste, und eine
        ''' abgesenkte Belichtung holt die Flaeche als Grau zurueck (PowerShot S120). Eingeblendet nach
        ''' dem kleinsten Anteil an der Grenze zwischen 0,9 und 1. 2: schon, wenn zwei Kanaele an ihrer
        ''' Grenze stehen (eingeblendet nach dem mittleren Anteil). 0 aus.</summary>
        Friend Shared HighlightPullCapAtClip As Integer = 0

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="HighlightPullRule"/>: der Startpunkt des
        ''' Zugs in Prozent der Klemmgrenze. 25 (ab Werk) ist <see cref="PullFloor"/>.</summary>
        Friend Shared HighlightPullFloorPercent As Integer = 25

        ''' <summary>MESSSCHALTER, nur zusammen mit <see cref="HighlightPullRule"/>: das Gewicht des
        ''' Zugs in Prozent (das Gewicht nach dem Anteil an der Grenze wird damit malgenommen). 100 (ab
        ''' Werk) laesst es unveraendert.</summary>
        Friend Shared HighlightPullStrengthPercent As Integer = 100

        ''' Unter diesem Anteil der Klemmgrenze wird ein Kanal nicht gezogen.
        Private Const PullFloor As Single = 0.25F
        ''' Exponent des Gewichts zwischen PullFloor und der Klemmgrenze.
        Private Const PullPower As Double = 1.8
        ''' Runden der Fixpunktrechnung; die Gewichte sind hoechstens 1 und die Ziele Mittelwerte, der
        ''' Fehler halbiert sich je Runde mindestens.
        Private Const PullRounds As Integer = 8

        ''' <summary>Der Lichterzug auf einem Bildpunkt: <paramref name="p"/> sind die Werte im
        ''' weissabgeglichenen Kameraraum, <paramref name="s"/> der Anteil jedes Kanals an seiner
        ''' Klemmgrenze. Jeder Kanal geht um sein Gewicht ((s - 0,25) / 0,75) hoch 1,8 auf das Mittel
        ''' der beiden anderen zu, nur nach oben; die drei Zuege sind gemeinsam geloest (das Ziel jedes
        ''' Kanals sind die schon gezogenen Werte der anderen, verankert am gemessenen Wert).</summary>
        Friend Shared Sub PullHighlightPixel(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                             sr As Single, sg As Single, sb As Single)
            PullHighlightPixelWith(r, g, b, sr, sg, sb, PullStart(), HighlightPullStrengthPercent)
        End Sub

        ''' <summary>Wie <see cref="PullHighlightPixel"/>, mit ausdruecklichem Startpunkt (Anteil der
        ''' Grenze) und Gewicht in Prozent, fuer die Fassung der Farbe heller Flaechen
        ''' (HighlightColorVersion1).</summary>
        Friend Shared Sub PullHighlightPixelWith(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                                 sr As Single, sg As Single, sb As Single,
                                                 floor As Single, strengthPercent As Integer)
            Dim wr = PullWeight(sr, floor, strengthPercent), wg = PullWeight(sg, floor, strengthPercent), wb = PullWeight(sb, floor, strengthPercent)
            Dim pr = r, pg = g, pb = b
            Dim xr = r, xg = g, xb = b
            For round = 1 To PullRounds
                xr = pr + wr * Math.Max(0.0F, (xg + xb) * 0.5F - pr)
                xg = pg + wg * Math.Max(0.0F, (xb + xr) * 0.5F - pg)
                xb = pb + wb * Math.Max(0.0F, (xr + xg) * 0.5F - pb)
            Next
            r = xr : g = xg : b = xb
        End Sub

        Private Shared Function PullWeight(s As Single, floor As Single, strengthPercent As Integer) As Single
            Dim t = (s - floor) / (1.0F - floor)
            Dim w As Single
            If t <= 0.0F Then
                w = 0.0F
            ElseIf t >= 1.0F Then
                w = 1.0F
            Else
                w = CSng(Math.Pow(t, PullPower))
            End If
            If strengthPercent <> 100 Then w *= strengthPercent / 100.0F
            Return w
        End Function

        ''' Der Startpunkt des Zugs: PullFloor, ausser der Messschalter HighlightPullFloorPercent sagt anderes.
        Private Shared Function PullStart() As Single
            If HighlightPullFloorPercent = 25 Then Return PullFloor
            Return HighlightPullFloorPercent / 100.0F
        End Function

        ''' <summary>Der Lichterzug auf den linearen 16-Bit-Daten im Kameraraum, an Ort und Stelle.
        ''' <paramref name="clipLevels"/> ist die Klemmgrenze je Kanal in 16-Bit-Werten. Der hellste
        ''' Kanal eines Punkts steigt nie (jedes Ziel ist ein Mittel), es gibt also keinen Ueberlauf.
        ''' Nach der Lichterrekonstruktion sind es die halbierten Daten und Grenzen (Kopfraum).
        ''' Liefert die Zahl geaenderter Bildpunkte.</summary>
        Friend Shared Function ApplyHighlightPull(data As IntPtr, width As Integer, height As Integer,
                                                  clipLevels As Double()) As Long
            Dim rowValues = width * 3
            Dim rowBytes = width * 6
            Dim ir = CSng(1.0 / clipLevels(0)), ig = CSng(1.0 / clipLevels(1)), ib = CSng(1.0 / clipLevels(2))
            Dim changed As Long = 0
            Dim floor = PullStart()
            Parallel.For(0, height,
                Sub(y As Integer)
                    Dim row(rowValues - 1) As Short
                    Dim rowPtr = data + y * rowBytes
                    Marshal.Copy(rowPtr, row, 0, rowValues)
                    Dim local = 0L
                    For i = 0 To rowValues - 1 Step 3
                        Dim r0 = CInt(row(i)) And &HFFFF, g0 = CInt(row(i + 1)) And &HFFFF, b0 = CInt(row(i + 2)) And &HFFFF
                        Dim sr = r0 * ir, sg = g0 * ig, sb = b0 * ib
                        If sr <= floor AndAlso sg <= floor AndAlso sb <= floor Then Continue For
                        Dim r As Single = r0, g As Single = g0, b As Single = b0
                        PullHighlightPixel(r, g, b, sr, sg, sb)
                        If HighlightPullCapAtClip <> 0 Then
                            ' Ganz ausgebrannt: kein Kanal ueber die eigene Grenze (oder seinen
                            ' beobachteten Wert, falls der schon darueber liegt), weich nach dem
                            ' kleinsten (1) bzw. mittleren Anteil (2) zwischen 0,9 und 1.
                            Dim lowest = Math.Min(sr, Math.Min(sg, sb))
                            Dim middle = sr + sg + sb - lowest - Math.Max(sr, Math.Max(sg, sb))
                            Dim t = Math.Min(1.0F, Math.Max(0.0F, ((If(HighlightPullCapAtClip = 2, middle, lowest)) - 0.9F) / 0.1F))
                            If t > 0.0F Then
                                Dim f = t * t * (3.0F - 2.0F * t)
                                Dim lr = Math.Max(CSng(r0), CSng(clipLevels(0)))
                                Dim lg = Math.Max(CSng(g0), CSng(clipLevels(1)))
                                Dim lb = Math.Max(CSng(b0), CSng(clipLevels(2)))
                                If r > lr Then r -= f * (r - lr)
                                If g > lg Then g -= f * (g - lg)
                                If b > lb Then b -= f * (b - lb)
                            End If
                        End If
                        Dim r1 = Math.Min(65535, CInt(Math.Round(r)))
                        Dim g1 = Math.Min(65535, CInt(Math.Round(g)))
                        Dim b1 = Math.Min(65535, CInt(Math.Round(b)))
                        If r1 = r0 AndAlso g1 = g0 AndAlso b1 = b0 Then Continue For
                        row(i) = CShort(If(r1 > 32767, r1 - 65536, r1))
                        row(i + 1) = CShort(If(g1 > 32767, g1 - 65536, g1))
                        row(i + 2) = CShort(If(b1 > 32767, b1 - 65536, b1))
                        local += 1
                    Next
                    Marshal.Copy(row, 0, rowPtr, rowValues)
                    Interlocked.Add(changed, local)
                End Sub)
            Return changed
        End Function

    End Class

End Namespace
