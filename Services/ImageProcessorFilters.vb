Imports System
Imports System.Buffers
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports System.Text.RegularExpressions
Imports System.Text.Json.Serialization
Imports System.Runtime.InteropServices
Imports QRCoder
Imports SingleVector = System.Numerics.Vector(Of Single)

' Die Filterstufen der Pixelkette, die nicht Punktoperation sind: Rauschminderung in Farbe und
' Helligkeit, Median, lokaler Kontrast, Klarheit, Struktur, Dunst, Leuchten, Staub und Kratzer,
' Filmnegativ, Tonwertkurve, HSL-Baender, Filtervorgaben, Weichzeichner, LUT, Vignette und Korn.
' Eigener Zustand: der LUT-Zwischenspeicher und die Mitten der HSL-Baender.
' Herausgeloest am 2026-08-06 aus ImageProcessor.vb, Zeile fuer Zeile unveraendert.
Namespace Services

    Partial Public Class ImageProcessor

        ' ── Farbrauschen (crs:ColorNoiseReduction) ─────────────────────────────────────────
        '
        ' Die Farbanteile, Rot und Blau gegen Gruen aus den WURZELN des Linearlichts (dort ist
        ' Schrotrauschen in jeder Helligkeit etwa gleich stark), werden in eine Laplace-Pyramide
        ' zerlegt. Je Ebene wird das Farbrauschen AM BILD gemessen: Effektivwert der Ebene in den
        ' glattesten zehn Prozent der 8x8-Bloecke, denn echte Farbe kann einen Block nur unruhiger
        ' machen. Was in einer Ebene nicht deutlich ueber einem Vielfachen davon liegt, faellt weg,
        ' starke Farbkanten bleiben stehen.
        '
        ' DIE HELLIGKEIT: zusammengesetzt wird so, dass (sR + 2 sG + sB) / 4 auf der Wurzel stehen
        ' bleibt. Das ist nicht die Leuchtdichte: nimmt die Stufe einem Bildpunkt sein Farbkorn,
        ' verschiebt sich sein L* (gemessen bei ISO 8000 bis 12800 um 0,9 bis 1,3 je Bildpunkt, im
        ' Mittel dunkler). Ab Fassung 1 des Rezepts (ImageAdjustments.ColorNoiseModel) bekommt jeder
        ' Bildpunkt danach die Leuchtdichte seines Eingangs zurueck, soweit kein Kanal ueber 1 kommt
        ' (ChromaKeepLuminance); Fassung 0 rechnet bitgleich wie zuvor. Ab Fassung 2 kommt dieser
        ' Ausgleich in satten blauen Flaechen aus der Leuchtdichte im Fenster 5x5 statt aus der des
        ' Bildpunkts (ChromaForeignShare); Fassung 1 rechnet bitgleich wie zuvor.
        '
        ' Die Vorgaengerin zeichnete die Farbe weich und schonte gesaettigte Bildpunkte. Gegen die
        ' Referenz gemessen (Konzert-RAW, ISO 200, Wert 25) liess sie auf 2 bis 8 Bildpunkten nur
        ' ein Viertel der Farbschwankung stehen, die Referenz zwei Drittel: sie nahm echte Farbe mit,
        ' und ein satter Farbsaum blieb gerade wegen des Schutzes stehen.
        '
        ' Die Zahlen unten sind an Renderings der Referenz geeicht (Diagnostics/Detailmessung):
        ' je Ebene der Anteil der Farbschwankung, der bei 10, 25, 50, 75 und 100 stehen bleibt, an
        ' einem sauberen und einem stark verrauschten Konzertbild.

        Private Const ChromaLevels As Integer = 4
        ''' <summary>Schwelle je Ebene (feinste zuerst) bei Wert 25, als Vielfaches des gemessenen
        ''' Rauschens der Ebene.</summary>
        Private Shared ReadOnly ChromaThreshold As Double() = {2.988, 2.869, 1.108, 1.55, 3.24}
        ''' <summary>Wie die Schwelle mit dem Regler waechst: (Wert / 25) hoch diesem Exponenten.</summary>
        Private Shared ReadOnly ChromaThresholdRise As Double() = {0.093, 0.233, 0.933, 0.648, 0.56}
        ''' <summary>Wie die Schwelle mit dem Rauschen der feinsten Ebene waechst (bezogen auf 0,01):
        ''' ein sauberes Bild behaelt mehr von seiner groben Farbe als ein verrauschtes.</summary>
        Private Shared ReadOnly ChromaNoiseRise As Double() = {0.35, 0.35, 0.25, 0.25, 0.25}
        ''' <summary>Steilheit der weichen Schwelle.</summary>
        Private Const ChromaSteepness As Double = 3.0
        ''' <summary>Laesst sich eine Ebene nicht messen (zu klein, zu viel ausgebrannt), gilt das
        ''' Rauschen der feineren mal diesem Faktor: entmosaiktes Rauschen nimmt nach grob hin ab.</summary>
        Private Const ChromaCoarserNoise As Single = 0.6F
        Private Shared ReadOnly ChromaTaps As Single() = {1.0F / 16, 4.0F / 16, 6.0F / 16, 4.0F / 16, 1.0F / 16}

        ''' <summary>MESSSCHALTER, ab Werk 0 (aus): die Schwelle der beiden feinsten Ebenen waechst
        ''' dort, wo die Tiefen das Bild heben, mit (Hub hoch diesem Wert). Hub ist die Leuchtdichte
        ''' der Punktkette mit durch ohne Tiefen an der Stelle (BuildShadowLiftMap), nie unter 1.
        '''
        ''' WARUM: die Stufe laeuft vor der Punktkette und misst das Rauschen am ungehobenen Bild.
        ''' Was sie in den feinsten Ebenen stehen laesst, heben die Tiefen danach mit; an einer
        ''' Aufnahme mit Tiefen +100 (Laub, Hub 3 bis 4) war das Farbrauschen dort das 1,6-fache eines
        ''' entrauschten Vergleichsbilds. Mit 0,5 lag es gleichauf, mit 0,33 beim 1,1-fachen. Der Preis:
        ''' feine Farbe bekannter Staerke in einem kuenstlichen Bild verliert bei Hub 4 mit 0,5 ein
        ''' Drittel bis zwei Fuenftel ihres Kontrasts, etwa so viel wie das Rauschen. Ungehobene Bilder
        ''' und Stellen ohne Hub bleiben bitgleich. Messung im Build-Repo (Issue 173, Farbrauschen im
        ''' Laub, 2026-12-04).</summary>
        Friend Shared ColorNoiseShadowLiftExponent As Double = 0.0
        ''' <summary>Nur auf den Ebenen darunter waechst die Schwelle mit dem Hub: das Farbkorn, das
        ''' im gehobenen Laub stehen bleibt, liegt in den beiden feinsten; die groeberen tragen die
        ''' echte Farbe der Flaeche.</summary>
        Private Const ColorNoiseShadowLiftLevels As Integer = 2
        ''' <summary>Der Hub fuer den laufenden Aufruf der Stufe auf diesem Faden, gesetzt nur von
        ''' ApplyColorNoiseStageCore und danach wieder Nothing. Kein Parameter der Stufe, weil der
        ''' Pruefstand sie mit fester Zahl von Argumenten aufruft. Gelesen wird er nur beim Zerlegen
        ''' (ChromaPrepareLevel, auf dem aufrufenden Faden); die Zeilen danach tragen ihn in
        ''' ChromaLevel.Lift.</summary>
        <ThreadStatic> Private Shared _colorNoiseShadowLift As ShadowLiftMap

        ''' <summary>Der Hub der Tiefen je Stelle auf einem verkleinerten Raster (MESSSCHALTER
        ''' ColorNoiseShadowLiftExponent). <see cref="At"/> liest den naechsten Rasterpunkt fuer einen
        ''' Bildpunkt einer Ebene beliebiger Groesse.</summary>
        Friend NotInheritable Class ShadowLiftMap
            Public Gain As Single()
            Public Width As Integer
            Public Height As Integer
            Public Function At(x As Integer, y As Integer, planeWidth As Integer, planeHeight As Integer) As Single
                Dim gx = Math.Min(Width - 1, CInt(Math.Floor((x + 0.5) * Width / planeWidth)))
                Dim gy = Math.Min(Height - 1, CInt(Math.Floor((y + 0.5) * Height / planeHeight)))
                Return Gain(gy * Width + gx)
            End Function
        End Class

        ''' <summary>Die beiden Farbanteile einer Pyramidenebene. Die Felder sind aus dem ArrayPool
        ''' gemietet und meist laenger als Width * Height; Dispose gibt sie zurueck. Vorher legte
        ''' jede Ebene neue Felder an, zusammen rund 70 Byte je Bildpunkt und Aufruf, alles im Large
        ''' Object Heap.</summary>
        Private NotInheritable Class ChromaPlane
            Implements IDisposable
            Public ReadOnly Width As Integer
            Public ReadOnly Height As Integer
            Public Red As Single()
            Public Blue As Single()
            Public Sub New(planeWidth As Integer, planeHeight As Integer)
                Width = planeWidth
                Height = planeHeight
                Red = PlanePool(Of Single).Rent(planeWidth * planeHeight)
                Blue = PlanePool(Of Single).Rent(planeWidth * planeHeight)
            End Sub
            Public Sub Dispose() Implements IDisposable.Dispose
                If Red IsNot Nothing Then PlanePool(Of Single).Return(Red)
                If Blue IsNot Nothing Then PlanePool(Of Single).Return(Blue)
                Red = Nothing
                Blue = Nothing
            End Sub
        End Class

        ''' <summary>Wo das Rauschen einer Ebene gemessen werden darf: kein Kanal nahe am
        ''' Ausbrennen, und der Anteil schwarzer Bildpunkte. Gemietet wie <see cref="ChromaPlane"/>.</summary>
        Private NotInheritable Class ChromaMeasureMask
            Implements IDisposable
            Public ReadOnly Width As Integer
            Public ReadOnly Height As Integer
            Public Unclipped As Boolean()
            Public Black As Single()
            Public Sub New(maskWidth As Integer, maskHeight As Integer)
                Width = maskWidth
                Height = maskHeight
                Unclipped = PlanePool(Of Boolean).Rent(maskWidth * maskHeight)
                Black = PlanePool(Of Single).Rent(maskWidth * maskHeight)
            End Sub
            Public Sub Dispose() Implements IDisposable.Dispose
                If Unclipped IsNot Nothing Then PlanePool(Of Boolean).Return(Unclipped)
                If Black IsNot Nothing Then PlanePool(Of Single).Return(Black)
                Unclipped = Nothing
                Black = Nothing
            End Sub
        End Class

        ''' <summary>Was der letzte Durchgang einer Ebene braucht: die waagerecht aufgeweitete
        ''' groebere Ebene vor und nach ihrer Filterung (je so breit wie die Ebene, aber nur so hoch
        ''' wie die groebere) und die Schwelle. Senkrecht aufgeweitet wird erst zeilenweise im
        ''' letzten Durchgang (<see cref="ChromaUpRow"/>); die beiden vollen Ebenen, die das vorher
        ''' als ganzes Bild anlegte, entfallen.</summary>
        Private NotInheritable Class ChromaLevel
            Implements IDisposable
            Public UpperWide As ChromaPlane
            Public CoarseUpWide As ChromaPlane
            Public ThresholdPow As Double
            ''' <summary>Hub der Tiefen je Stelle, wenn die Schwelle dieser Ebene mit ihm waechst
            ''' (MESSSCHALTER ColorNoiseShadowLiftExponent); sonst Nothing.</summary>
            Public Lift As ShadowLiftMap
            Public Sub Dispose() Implements IDisposable.Dispose
                UpperWide?.Dispose()
                CoarseUpWide?.Dispose()
                UpperWide = Nothing
                CoarseUpWide = Nothing
            End Sub
        End Class

        Private Shared Function MirrorIndex(v As Integer, n As Integer) As Integer
            v = Math.Abs(v)
            If v >= n Then v = 2 * n - 2 - v
            Return Math.Max(0, Math.Min(n - 1, v))
        End Function

        ' JE BILDPUNKT BILLIGER, BYTEGLEICH. Die Abgriffe im Innenbereich lesen ohne MirrorIndex,
        ' nur die wenigen Randpunkte gehen ueber die alte Schleife; die senkrechten Durchgaenge
        ' rechnen mit Vector(Of Single) ueber zusammenhaengende Spalten. Jede Summe hat dabei
        ' dieselben Glieder in derselben Reihenfolge wie vorher (beginnend bei 0, Gewicht mal Wert),
        ' und weder die Laufzeit noch die Vektorbefehle fassen Multiplikation und Addition
        ' zusammen: die Werte sind Bit fuer Bit dieselben.

        ''' <summary>Weichgezeichnet (Binomial 1-4-6-4-1) und halbiert.</summary>
        Private Shared Function ChromaDown(p As ChromaPlane) As ChromaPlane
            Dim w = (p.Width + 1) \ 2
            Dim h = (p.Height + 1) \ 2
            Dim pw = p.Width
            ' Innen liegt x, wenn alle fuenf Abgriffe 2x - 2 bis 2x + 2 im Bild liegen.
            Dim innerStart = Math.Min(1, w)
            Dim innerEnd = Math.Max(innerStart, Math.Min((pw - 3) \ 2 + 1, w))
            Dim t0 = ChromaTaps(0), t1 = ChromaTaps(1), t2 = ChromaTaps(2), t3 = ChromaTaps(3), t4 = ChromaTaps(4)
            Using wide = New ChromaPlane(w, p.Height)
                ForEachRow(w, p.Height,
                    Sub(y)
                        Dim row = y * pw
                        Dim o = y * w
                        Dim pr = p.Red, pb = p.Blue
                        For x = 0 To innerStart - 1
                            ChromaDownEdge(p, row, x, wide.Red, wide.Blue, o + x)
                        Next
                        For x = innerStart To innerEnd - 1
                            Dim i = row + 2 * x - 2
                            Dim sr = 0.0F, sb = 0.0F
                            sr += t0 * pr(i) : sb += t0 * pb(i)
                            sr += t1 * pr(i + 1) : sb += t1 * pb(i + 1)
                            sr += t2 * pr(i + 2) : sb += t2 * pb(i + 2)
                            sr += t3 * pr(i + 3) : sb += t3 * pb(i + 3)
                            sr += t4 * pr(i + 4) : sb += t4 * pb(i + 4)
                            wide.Red(o + x) = sr
                            wide.Blue(o + x) = sb
                        Next
                        For x = innerEnd To w - 1
                            ChromaDownEdge(p, row, x, wide.Red, wide.Blue, o + x)
                        Next
                    End Sub)
                Dim result = New ChromaPlane(w, h)
                ForEachRow(w, h,
                    Sub(y)
                        Dim r0 = MirrorIndex(2 * y - 2, p.Height) * w, r1 = MirrorIndex(2 * y - 1, p.Height) * w
                        Dim r2 = MirrorIndex(2 * y, p.Height) * w, r3 = MirrorIndex(2 * y + 1, p.Height) * w
                        Dim r4 = MirrorIndex(2 * y + 2, p.Height) * w
                        WeightedRows5(wide.Red, r0, r1, r2, r3, r4, result.Red, y * w, w)
                        WeightedRows5(wide.Blue, r0, r1, r2, r3, r4, result.Blue, y * w, w)
                    End Sub)
                Return result
            End Using
        End Function

        ''' <summary>Ein Randpunkt des waagerechten Durchgangs von <see cref="ChromaDown"/>, gespiegelt.</summary>
        Private Shared Sub ChromaDownEdge(p As ChromaPlane, row As Integer, x As Integer,
                                          red As Single(), blue As Single(), o As Integer)
            Dim sr = 0.0F, sb = 0.0F
            For k = 0 To 4
                Dim i = row + MirrorIndex(2 * x + k - 2, p.Width)
                sr += ChromaTaps(k) * p.Red(i)
                sb += ChromaTaps(k) * p.Blue(i)
            Next
            red(o) = sr
            blue(o) = sb
        End Sub

        ''' <summary>Fuenf Zeilen mit den Gewichten aus ChromaTaps: dst(o + x) = Summe ueber k von
        ''' ChromaTaps(k) * src(rk + x), fuer x von 0 bis count - 1.</summary>
        Private Shared Sub WeightedRows5(src As Single(), r0 As Integer, r1 As Integer, r2 As Integer, r3 As Integer, r4 As Integer,
                                         dst As Single(), o As Integer, count As Integer)
            Dim t0 = ChromaTaps(0), t1 = ChromaTaps(1), t2 = ChromaTaps(2), t3 = ChromaTaps(3), t4 = ChromaTaps(4)
            Dim x = 0
            If Numerics.Vector.IsHardwareAccelerated Then
                Dim n = SingleVector.Count
                Dim v0 = New SingleVector(t0), v1 = New SingleVector(t1), v2 = New SingleVector(t2)
                Dim v3 = New SingleVector(t3), v4 = New SingleVector(t4)
                Do While x <= count - n
                    Dim s = SingleVector.Zero
                    s += v0 * New SingleVector(src, r0 + x)
                    s += v1 * New SingleVector(src, r1 + x)
                    s += v2 * New SingleVector(src, r2 + x)
                    s += v3 * New SingleVector(src, r3 + x)
                    s += v4 * New SingleVector(src, r4 + x)
                    s.CopyTo(dst, o + x)
                    x += n
                Loop
            End If
            Do While x < count
                Dim s = 0.0F
                s += t0 * src(r0 + x)
                s += t1 * src(r1 + x)
                s += t2 * src(r2 + x)
                s += t3 * src(r3 + x)
                s += t4 * src(r4 + x)
                dst(o + x) = s
                x += 1
            Loop
        End Sub

        ''' <summary>Der waagerechte Teil des Aufweitens einer Laplace-Pyramide: <paramref name="p"/>
        ''' auf <paramref name="width"/> verdoppelt und weichgezeichnet, die Hoehe bleibt. Den
        ''' senkrechten Teil rechnet <see cref="ChromaUpRow"/> je Zeile.</summary>
        Private Shared Function ChromaUpWide(p As ChromaPlane, width As Integer) As ChromaPlane
            Dim pw = p.Width
            ' Innen liegt x, wenn c - 1 (gerade) und c + 1 im Bild liegen, mit c = x \ 2.
            Dim innerStart = Math.Min(2, width)
            Dim innerEnd = Math.Max(innerStart, Math.Min(2 * pw - 2, width))
            Dim wide = New ChromaPlane(width, p.Height)
            ForEachRow(width, p.Height,
                Sub(y)
                    Dim row = y * pw
                    Dim o = y * width
                    Dim pr = p.Red, pb = p.Blue
                    Dim wr = wide.Red, wb = wide.Blue
                    For x = 0 To innerStart - 1
                        ChromaUpEdge(p, row, x, wr, wb, o + x)
                    Next
                    For x = innerStart To innerEnd - 1
                        Dim i = row + x \ 2
                        If x Mod 2 = 0 Then
                            wr(o + x) = 0.125F * pr(i - 1) + 0.75F * pr(i) + 0.125F * pr(i + 1)
                            wb(o + x) = 0.125F * pb(i - 1) + 0.75F * pb(i) + 0.125F * pb(i + 1)
                        Else
                            wr(o + x) = 0.5F * (pr(i) + pr(i + 1))
                            wb(o + x) = 0.5F * (pb(i) + pb(i + 1))
                        End If
                    Next
                    For x = innerEnd To width - 1
                        ChromaUpEdge(p, row, x, wr, wb, o + x)
                    Next
                End Sub)
            Return wide
        End Function

        ''' <summary>Ein Randpunkt von <see cref="ChromaUpWide"/>, gespiegelt.</summary>
        Private Shared Sub ChromaUpEdge(p As ChromaPlane, row As Integer, x As Integer,
                                        red As Single(), blue As Single(), o As Integer)
            Dim c = x \ 2
            If x Mod 2 = 0 Then
                Dim i0 = row + MirrorIndex(c - 1, p.Width), i1 = row + MirrorIndex(c, p.Width), i2 = row + MirrorIndex(c + 1, p.Width)
                red(o) = 0.125F * p.Red(i0) + 0.75F * p.Red(i1) + 0.125F * p.Red(i2)
                blue(o) = 0.125F * p.Blue(i0) + 0.75F * p.Blue(i1) + 0.125F * p.Blue(i2)
            Else
                Dim i0 = row + MirrorIndex(c, p.Width), i1 = row + MirrorIndex(c + 1, p.Width)
                red(o) = 0.5F * (p.Red(i0) + p.Red(i1))
                blue(o) = 0.5F * (p.Blue(i0) + p.Blue(i1))
            End If
        End Sub

        ''' <summary>Zeile <paramref name="y"/> der aufgeweiteten Ebene: der senkrechte Teil zu
        ''' <see cref="ChromaUpWide"/>, geschrieben nach red(redOffset + x) und blue(blueOffset + x).</summary>
        Private Shared Sub ChromaUpRow(wide As ChromaPlane, y As Integer,
                                       red As Single(), redOffset As Integer, blue As Single(), blueOffset As Integer)
            Dim c = y \ 2
            Dim w = wide.Width
            Dim wr = wide.Red, wb = wide.Blue
            If y Mod 2 = 0 Then
                Dim r0 = MirrorIndex(c - 1, wide.Height) * w, r1 = MirrorIndex(c, wide.Height) * w, r2 = MirrorIndex(c + 1, wide.Height) * w
                Dim x = 0
                If Numerics.Vector.IsHardwareAccelerated Then
                    Dim n = SingleVector.Count
                    Dim outer = New SingleVector(0.125F), center = New SingleVector(0.75F)
                    Do While x <= w - n
                        Dim vr = outer * New SingleVector(wr, r0 + x) + center * New SingleVector(wr, r1 + x) + outer * New SingleVector(wr, r2 + x)
                        Dim vb = outer * New SingleVector(wb, r0 + x) + center * New SingleVector(wb, r1 + x) + outer * New SingleVector(wb, r2 + x)
                        vr.CopyTo(red, redOffset + x)
                        vb.CopyTo(blue, blueOffset + x)
                        x += n
                    Loop
                End If
                Do While x < w
                    red(redOffset + x) = 0.125F * wr(r0 + x) + 0.75F * wr(r1 + x) + 0.125F * wr(r2 + x)
                    blue(blueOffset + x) = 0.125F * wb(r0 + x) + 0.75F * wb(r1 + x) + 0.125F * wb(r2 + x)
                    x += 1
                Loop
            Else
                Dim r0 = MirrorIndex(c, wide.Height) * w, r1 = MirrorIndex(c + 1, wide.Height) * w
                Dim x = 0
                If Numerics.Vector.IsHardwareAccelerated Then
                    Dim n = SingleVector.Count
                    Dim half = New SingleVector(0.5F)
                    Do While x <= w - n
                        Dim vr = half * (New SingleVector(wr, r0 + x) + New SingleVector(wr, r1 + x))
                        Dim vb = half * (New SingleVector(wb, r0 + x) + New SingleVector(wb, r1 + x))
                        vr.CopyTo(red, redOffset + x)
                        vb.CopyTo(blue, blueOffset + x)
                        x += n
                    Loop
                End If
                Do While x < w
                    red(redOffset + x) = 0.5F * (wr(r0 + x) + wr(r1 + x))
                    blue(blueOffset + x) = 0.5F * (wb(r0 + x) + wb(r1 + x))
                    x += 1
                Loop
            End If
        End Sub

        ''' <summary>Halbiert wie <see cref="ChromaDown"/>: messbar, wo jeder gelesene Bildpunkt es
        ''' ist, mit dem mittleren Anteil an Schwarz.</summary>
        Private Shared Function ChromaMaskDown(m As ChromaMeasureMask) As ChromaMeasureMask
            Dim w = (m.Width + 1) \ 2
            Dim h = (m.Height + 1) \ 2
            Dim mw = m.Width
            Dim innerStart = Math.Min(1, w)
            Dim innerEnd = Math.Max(innerStart, Math.Min((mw - 3) \ 2 + 1, w))
            Dim result = New ChromaMeasureMask(w, h)
            ForEachRow(w, h,
                Sub(y)
                    ' Die fuenf Zeilen einmal je Zeile gespiegelt, im Innenbereich die Spalten ohne.
                    Dim rows = New Integer(4) {}
                    For dy = -2 To 2
                        rows(dy + 2) = MirrorIndex(2 * y + dy, m.Height) * mw
                    Next
                    Dim unclipped = m.Unclipped, blackIn = m.Black
                    For x = 0 To w - 1
                        Dim ok = True
                        Dim black = 0.0F
                        If x >= innerStart AndAlso x < innerEnd Then
                            For dy = 0 To 4
                                Dim i = rows(dy) + 2 * x - 2
                                For dx = 0 To 4
                                    ok = ok AndAlso unclipped(i + dx)
                                    black += blackIn(i + dx) / 25.0F
                                Next
                            Next
                        Else
                            For dy = 0 To 4
                                For dx = -2 To 2
                                    Dim i = rows(dy) + MirrorIndex(2 * x + dx, mw)
                                    ok = ok AndAlso unclipped(i)
                                    black += blackIn(i) / 25.0F
                                Next
                            Next
                        End If
                        result.Unclipped(y * w + x) = ok
                        result.Black(y * w + x) = black
                    Next
                End Sub)
            Return result
        End Function

        Private Const ChromaBlock As Integer = 8

        ''' <summary>Das Farbrauschen einer Ebene (<paramref name="p"/> minus der aufgeweiteten
        ''' groeberen, deren waagerechter Teil <paramref name="upperWide"/> ist): Effektivwert in den
        ''' glattesten zehn Prozent der messbaren 8x8-Bloecke, bevorzugt ohne Schwarz. -1, wenn es
        ''' weniger als 16 solcher Bloecke gibt.</summary>
        Private Shared Function ChromaLevelNoise(p As ChromaPlane, upperWide As ChromaPlane, mask As ChromaMeasureMask) As Double
            Const block = ChromaBlock
            Dim bw = p.Width \ block
            Dim bh = p.Height \ block
            If bw <= 0 OrElse bh <= 0 Then Return -1
            Dim energy = New Double(bw * bh - 1) {}
            Dim black = New Double(bw * bh - 1) {}
            Dim w = p.Width
            ForEachRow(bw, bh,
                Sub(by)
                    ' Die acht Zeilen der aufgeweiteten Ebene fuer diese Blockzeile, je Zeile
                    ' Rot ab 0 und Blau ab w. Summiert wird wie vorher Block fuer Block, Zeile fuer
                    ' Zeile, also in derselben Reihenfolge.
                    Dim rows = PlanePool(Of Single).Rent(block * 2 * w)
                    Try
                        For dy = 0 To block - 1
                            ChromaUpRow(upperWide, by * block + dy, rows, dy * 2 * w, rows, dy * 2 * w + w)
                        Next
                        For bx = 0 To bw - 1
                            Dim sum = 0.0, dark = 0.0
                            Dim valid = True
                            For y = by * block To by * block + block - 1
                                Dim u = (y - by * block) * 2 * w
                                For x = bx * block To bx * block + block - 1
                                    Dim i = y * w + x
                                    If Not mask.Unclipped(i) Then valid = False : Exit For
                                    dark += mask.Black(i)
                                    Dim dr = p.Red(i) - rows(u + x)
                                    Dim db = p.Blue(i) - rows(u + w + x)
                                    sum += dr * dr + db * db
                                Next
                                If Not valid Then Exit For
                            Next
                            energy(by * bw + bx) = If(valid, sum / (block * block), -1.0)
                            black(by * bw + bx) = dark / (block * block)
                        Next
                    Finally
                        PlanePool(Of Single).Return(rows)
                    End Try
                End Sub)
            Return ChromaNoiseFromBlocks(energy, black)
        End Function

        ''' <summary>Die Auswertung der Bloecke, fuer Prozessor und Grafikkarte dieselbe:
        ''' <paramref name="energy"/> ist das mittlere Quadrat je Block (negativ: nicht messbar),
        ''' <paramref name="black"/> sein Anteil an Schwarz.</summary>
        Private Shared Function ChromaNoiseFromBlocks(energy As Double(), black As Double()) As Double
            ' Im dunklen, verrauschten Bild erreicht das Rauschen in vielen Bildpunkten Schwarz und
            ' ist trotzdem Rauschen; nur wenn es ohne solche Bloecke zu wenige sind, zaehlen sie mit.
            Dim values = New Double(energy.Length - 1) {}
            Dim pick = Function(mostBlack As Double) As Integer
                           Dim n = 0
                           For i = 0 To energy.Length - 1
                               If energy(i) >= 0 AndAlso black(i) <= mostBlack Then values(n) = energy(i) : n += 1
                           Next
                           Return n
                       End Function
            Dim count = pick(0.0)
            If count < 16 Then count = pick(0.9)
            If count < 16 Then Return -1
            ' Gebraucht wird nur der Wert an der Stelle des Zehntels; eine Auswahl findet ihn ohne
            ' das Ganze zu sortieren, und es ist derselbe Wert wie nach Sort.
            Return Math.Sqrt(NthSmallest(values, count, CInt(Math.Floor(count * 0.1))))
        End Function

        ''' <summary>Der k-kleinste der ersten <paramref name="count"/> Werte (k ab 0), wie nach
        ''' einem Sortieren an der Stelle k. Ordnet das Feld dabei um. Kein NaN in den Werten.</summary>
        Private Shared Function NthSmallest(values As Double(), count As Integer, k As Integer) As Double
            Dim lo = 0, hi = count - 1
            Do While lo < hi
                Dim pivot = values(lo + (hi - lo) \ 2)
                Dim i = lo, j = hi
                Do While i <= j
                    Do While values(i) < pivot
                        i += 1
                    Loop
                    Do While values(j) > pivot
                        j -= 1
                    Loop
                    If i <= j Then
                        Dim swap = values(i)
                        values(i) = values(j)
                        values(j) = swap
                        i += 1
                        j -= 1
                    End If
                Loop
                ' Links von i steht nichts Groesseres als der Teiler, rechts von j nichts Kleineres;
                ' dazwischen nur er selbst.
                If k <= j Then
                    hi = j
                ElseIf k >= i Then
                    lo = i
                Else
                    Return values(k)
                End If
            Loop
            Return values(k)
        End Function

        ''' <summary>Zerlegt eine Ebene, misst ihr Rauschen und filtert die groeberen rekursiv.
        ''' Nothing, wenn die Ebene unveraendert bleibt (zu tief oder zu klein).
        ''' <paramref name="lift"/>: Hub der Tiefen (MESSSCHALTER ColorNoiseShadowLiftExponent), ab Werk Nothing.</summary>
        Private Shared Function ChromaPrepareLevel(p As ChromaPlane, mask As ChromaMeasureMask, finerNoise As Double,
                                                   finestNoise As Double, level As Integer, amount As Single,
                                                   Optional lift As ShadowLiftMap = Nothing) As ChromaLevel
            If level > ChromaLevels OrElse p.Width < 4 OrElse p.Height < 4 Then Return Nothing
            Dim result = New ChromaLevel()
            Try
                Dim noise As Double
                Using coarse = ChromaDown(p)
                    result.UpperWide = ChromaUpWide(coarse, p.Width)
                    noise = ChromaNoiseOfLevel(ChromaLevelNoise(p, result.UpperWide, mask), finerNoise, level)
                    If level = 0 Then finestNoise = noise
                    ' Die Maske der groeberen Ebene nur, wenn dort noch gefiltert wird.
                    Dim filtered = coarse
                    If level + 1 <= ChromaLevels AndAlso coarse.Width >= 4 AndAlso coarse.Height >= 4 Then
                        Using coarseMask = ChromaMaskDown(mask)
                            filtered = ChromaFilter(coarse, coarseMask, noise, finestNoise, level + 1, amount, lift)
                        End Using
                    End If
                    Try
                        result.CoarseUpWide = ChromaUpWide(filtered, p.Width)
                    Finally
                        If filtered IsNot coarse Then filtered.Dispose()
                    End Try
                End Using
                result.ThresholdPow = ChromaThresholdPow(level, amount, noise, finestNoise)
                If lift IsNot Nothing AndAlso level < ColorNoiseShadowLiftLevels Then result.Lift = lift
                Return result
            Catch
                result.Dispose()
                Throw
            End Try
        End Function

        ''' <summary>Das Rauschen, mit dem eine Ebene rechnet, aus ihrer Messung (-1: nicht messbar)
        ''' und dem der feineren. Fuer Prozessor und Grafikkarte dieselbe Rechnung.</summary>
        Private Shared Function ChromaNoiseOfLevel(measured As Double, finerNoise As Double, level As Integer) As Double
            If measured < 0 Then Return finerNoise * ChromaCoarserNoise
            If level = 0 Then Return measured
            ' Entmosaiktes Rauschen ist nach grob hin nie staerker; mehr als in der feineren
            ' Ebene ist echte Farbe.
            Return Math.Min(measured, finerNoise)
        End Function

        ''' <summary>Die Schwelle einer Ebene hoch ChromaSteepness, wie sie die weiche Schwelle braucht.</summary>
        Private Shared Function ChromaThresholdPow(level As Integer, amount As Single, noise As Double, finestNoise As Double) As Double
            Dim threshold = ChromaThreshold(level) * Math.Pow(amount / 0.25, ChromaThresholdRise(level)) *
                            noise * Math.Pow(Math.Max(finestNoise, 0.000001) / 0.01, ChromaNoiseRise(level))
            Return Math.Pow(threshold, ChromaSteepness)
        End Function

        ''' <summary>Eine Ebene gefiltert: eine NEUE Ebene, oder <paramref name="p"/> selbst, wenn
        ''' sie unveraendert bleibt.</summary>
        Private Shared Function ChromaFilter(p As ChromaPlane, mask As ChromaMeasureMask, finerNoise As Double,
                                             finestNoise As Double, level As Integer, amount As Single,
                                             Optional lift As ShadowLiftMap = Nothing) As ChromaPlane
            Using prepared = ChromaPrepareLevel(p, mask, finerNoise, finestNoise, level, amount, lift)
                If prepared Is Nothing Then Return p
                Dim result = New ChromaPlane(p.Width, p.Height)
                ForEachRow(p.Width, p.Height,
                    Sub(y) ChromaCombineRow(p, prepared, y, result.Red, y * p.Width, result.Blue, y * p.Width))
                Return result
            End Using
        End Function

        ''' <summary>Der letzte Durchgang einer Ebene fuer Zeile <paramref name="y"/>: die groebere,
        ''' gefilterte Ebene plus der Anteil des Unterschieds, der die Schwelle uebersteht.</summary>
        Private Shared Sub ChromaCombineRow(p As ChromaPlane, prepared As ChromaLevel, y As Integer,
                                            red As Single(), redOffset As Integer, blue As Single(), blueOffset As Integer)
            Dim w = p.Width
            ' Je Zeile vier Zwischenzeilen: Rot und Blau der aufgeweiteten Ebene vor und nach dem Filtern.
            Dim rows = PlanePool(Of Single).Rent(4 * w)
            Try
                ChromaUpRow(prepared.UpperWide, y, rows, 0, rows, w)
                ChromaUpRow(prepared.CoarseUpWide, y, rows, 2 * w, rows, 3 * w)
                Dim tPow = prepared.ThresholdPow
                Dim row = y * w
                For x = 0 To w - 1
                    Dim i = row + x
                    Dim dr = p.Red(i) - rows(x)
                    Dim db = p.Blue(i) - rows(w + x)
                    Dim sizePow = Math.Pow(Math.Sqrt(dr * dr + db * db), ChromaSteepness)
                    ' MESSSCHALTER ColorNoiseShadowLiftExponent: die Schwelle waechst mit dem Hub der Tiefen
                    ' an der Stelle; ab Werk ohne Hub, tPow bleibt die der Ebene.
                    If prepared.Lift IsNot Nothing Then
                        tPow = prepared.ThresholdPow *
                               Math.Pow(prepared.Lift.At(x, y, w, p.Height), ColorNoiseShadowLiftExponent * ChromaSteepness)
                    End If
                    Dim keep = If(sizePow + tPow > 0, sizePow / (sizePow + tPow), 1.0)
                    red(redOffset + x) = CSng(rows(2 * w + x) + dr * keep)
                    blue(blueOffset + x) = CSng(rows(3 * w + x) + db * keep)
                Next
            Finally
                PlanePool(Of Single).Return(rows)
            End Try
        End Sub

        Private Const ChromaBackSize As Integer = 4096

        ''' <summary>Gewichte der Leuchtdichte Y auf dem Linearlicht von sRGB (Rec. 709).</summary>
        Private Const ChromaLumaRed As Single = 0.2126F
        Private Const ChromaLumaGreen As Single = 0.7152F
        Private Const ChromaLumaBlue As Single = 0.0722F
        ''' <summary>Darunter gilt ein zusammengesetzter Bildpunkt als schwarz; er bekommt die
        ''' Leuchtdichte seines Eingangs als Grau.</summary>
        Private Const ChromaLuminanceFloor As Single = 0.000000001F
        ''' <summary>Fassung 2: bis zu diesem Fremdanteil (ChromaForeignShare) gleicht der Bildpunkt
        ''' wie in Fassung 1 nach seiner eigenen Leuchtdichte aus. Grau liegt hoechstens bei 0,93,
        ''' sattes Rot, Orange, Magenta und Gelbgruen darunter.</summary>
        Private Const ChromaForeignShareFull As Single = 1.0F
        ''' <summary>Fassung 2: ab diesem Fremdanteil ganz nach der geglaetteten Leuchtdichte;
        ''' dazwischen linear gemischt. Sattes Blau liegt bei 1,3 bis 2.</summary>
        Private Const ChromaForeignShareNone As Single = 1.3F
        ''' <summary>Fassung 2: Radius des Fensters (5x5), ueber das Eingang und Ergebnis ihre
        ''' Leuchtdichte summieren.</summary>
        Friend Const ChromaSmoothRadius As Integer = 2

        ''' <summary>Wie stark der Ausgleich der Leuchtdichte das Rauschen der anderen Kanaele auf einen
        ''' Kanal k traegt (Fassung 2), der groesste Wert ueber die drei Kanaele. Die Wurzel von k
        ''' aendert sich mit dem Faktor um s_k * dY / (2 Y), und dY = 2 * Summe(w_j s_j n_j); der
        ''' Anteil der anderen Kanaele ist also s_k * Summe(w_j s_j, j ungleich k) / Y. Ueber 1
        ''' bekaeme k mehr fremdes Rauschen, als die anderen Kanaele selbst tragen. Der groesste
        ''' Wert gehoert fast immer zum staerksten Kanal; als Hoechstwert ueber alle drei springt er
        ''' nicht, wo zwei Kanaele gleich stark sind (Cyan, Violett). Wurzeln des Linearlichts,
        ''' <paramref name="luminance"/> ist ihre Leuchtdichte (ueber ChromaLuminanceFloor).</summary>
        Private Shared Function ChromaForeignShare(red As Single, green As Single, blue As Single, luminance As Single) As Single
            Dim weighted = ChromaLumaRed * red + ChromaLumaGreen * green + ChromaLumaBlue * blue
            Dim share = red * (weighted - ChromaLumaRed * red)
            share = Math.Max(share, green * (weighted - ChromaLumaGreen * green))
            share = Math.Max(share, blue * (weighted - ChromaLumaBlue * blue))
            Return share / luminance
        End Function

        ''' <summary>Fassung 2: die Summe ueber das Fenster (2r+1)^2 je Bildpunkt, am Rand ueber die
        ''' vorhandenen Punkte. Nur das Verhaeltnis zweier solcher Summen wird gebraucht, deshalb
        ''' keine Teilung durch die Anzahl. Erst waagerecht nach <paramref name="scratch"/>, dann
        ''' senkrecht zurueck in <paramref name="values"/>; jede Summe direkt, ohne wanderndes
        ''' Fenster, damit kein Rundungsfehler von Zeile zu Zeile waechst.</summary>
        Friend Shared Sub ChromaWindowSum(values As Single(), scratch As Single(), width As Integer, height As Integer, radius As Integer)
            ForEachRow(width, height,
                Sub(y)
                    Dim row = y * width
                    For x = 0 To width - 1
                        Dim sum = 0.0F
                        For k = Math.Max(0, x - radius) To Math.Min(width - 1, x + radius)
                            sum += values(row + k)
                        Next
                        scratch(row + x) = sum
                    Next
                End Sub)
            ForEachRow(width, height,
                Sub(y)
                    Dim row = y * width
                    Dim y0 = Math.Max(0, y - radius), y1 = Math.Min(height - 1, y + radius)
                    For x = 0 To width - 1
                        Dim sum = 0.0F
                        For k = y0 To y1
                            sum += scratch(k * width + x)
                        Next
                        values(row + x) = sum
                    Next
                End Sub)
        End Sub

        ''' <summary>Fassung 2: Eingangs- und Ergebnisleuchtdichte eines Bildpunkts, dieselbe Rechnung
        ''' wie am Anfang von ChromaKeepLuminance (Wurzeln des Linearlichts, Ergebnis nicht negativ).</summary>
        Friend Shared Sub ChromaLuminancePair(sourceRed As Single, sourceGreen As Single, sourceBlue As Single,
                                              red As Single, green As Single, blue As Single,
                                              ByRef target As Single, ByRef current As Single)
            target = ChromaLumaRed * sourceRed * sourceRed + ChromaLumaGreen * sourceGreen * sourceGreen +
                     ChromaLumaBlue * sourceBlue * sourceBlue
            current = ChromaLumaRed * red * red + ChromaLumaGreen * green * green + ChromaLumaBlue * blue * blue
        End Sub

        ''' <summary>Fassung 2: der geglaettete Faktor aus den Fenstersummen; ohne Leuchtdichte im
        ''' Fenster 1.</summary>
        Friend Shared Function ChromaSmoothedFactor(sumIn As Single, sumOut As Single) As Single
            Return If(sumOut > ChromaLuminanceFloor, sumIn / sumOut, 1.0F)
        End Function

        ''' <summary>Fassung 1 der Farbrauschminderung (ImageAdjustments.ColorNoiseModel): gibt dem
        ''' zusammengesetzten Bildpunkt (<paramref name="red"/>, <paramref name="green"/>,
        ''' <paramref name="blue"/>, Wurzeln des Linearlichts, nicht negativ) die Leuchtdichte des
        ''' Eingangs (<paramref name="sourceRed"/> usw., ebenso Wurzeln) zurueck. Alle drei Kanaele
        ''' des Linearlichts werden mit Y_ein / Y_aus multipliziert: Farbton und Saettigung im Sinne
        ''' der Verhaeltnisse bleiben, wie die Stufe sie gefiltert hat.
        '''
        ''' UEBER 1: schiebt der Faktor einen Kanal ueber 1, wird er so weit zurueckgenommen, dass der
        ''' hoechste Kanal genau 1 erreicht (alle drei durch denselben Wert geteilt). Farbton und
        ''' Buntheit bleiben, wie die Stufe sie gefiltert hat; nur diese Bildpunkte werden etwas
        ''' dunkler als ihr Eingang. Entschieden am 2026-12-02 nach der Messung an einer
        ''' Aufnahme unter rotem Buehnenlicht: zum Grau gleicher Leuchtdichte zu mischen hielt die
        ''' Helligkeit genau, brachte aber Farbkorn zurueck, weil wie weit gemischt wird, am
        ''' verrauschten Eingang haengt; je Kanal abzuschneiden verschoebe den Farbton (Messung zur
        ''' Helligkeit der Farbrauschminderung vom 2026-12-02 im Build-Repo).
        '''
        ''' Hat das Zusammensetzen einen Bildpunkt ganz auf Schwarz gebracht (alle drei Kanaele unten
        ''' abgeschnitten), traegt er keine Farbe mehr: er wird Grau mit der Leuchtdichte des
        ''' Eingangs.
        '''
        ''' SATTE FARBEN (Fassung 2, <paramref name="smoothedFactor"/> ab 0): in einem satten Blau
        ''' traegt der Blaukanal wenig zur Leuchtdichte bei, ihr Schwanken kommt vor allem aus dem
        ''' Rauschen in Gruen (dort in der Wurzel am staerksten). Der Faktor als Verhaeltnis legte
        ''' dieses Rauschen auf den Blaukanal, der dadurch rauschiger wurde als im Eingang (gemessen
        ''' an echten RAWs bis 1,7-fach). Je nach Fremdanteil (ChromaForeignShare) gilt deshalb statt
        ''' des Faktors des Bildpunkts der geglaettete <paramref name="smoothedFactor"/>: Summe der
        ''' Eingangsleuchtdichte durch Summe der Ergebnisleuchtdichte im Fenster 5x5. Er haelt die
        ''' mittlere Helligkeit der Flaeche wie Fassung 1, traegt aber kein Rauschen hinein. Grau,
        ''' Rot, Orange, Magenta und Gelbgruen liegen unter ChromaForeignShareFull und rechnen wie
        ''' Fassung 1.</summary>
        Friend Shared Sub ChromaKeepLuminance(sourceRed As Single, sourceGreen As Single, sourceBlue As Single,
                                              ByRef red As Single, ByRef green As Single, ByRef blue As Single,
                                              Optional smoothedFactor As Single = -1.0F)
            Dim target = ChromaLumaRed * sourceRed * sourceRed + ChromaLumaGreen * sourceGreen * sourceGreen +
                         ChromaLumaBlue * sourceBlue * sourceBlue
            Dim linearRed = red * red, linearGreen = green * green, linearBlue = blue * blue
            Dim current = ChromaLumaRed * linearRed + ChromaLumaGreen * linearGreen + ChromaLumaBlue * linearBlue
            If current > ChromaLuminanceFloor Then
                Dim factor = target / current
                If smoothedFactor >= 0.0F Then
                    Dim share = ChromaForeignShare(red, green, blue, current)
                    If share > ChromaForeignShareFull Then
                        Dim own = Math.Max(0.0F, (ChromaForeignShareNone - share) / (ChromaForeignShareNone - ChromaForeignShareFull))
                        factor = own * factor + (1.0F - own) * smoothedFactor
                    End If
                End If
                linearRed *= factor : linearGreen *= factor : linearBlue *= factor
            Else
                linearRed = target : linearGreen = target : linearBlue = target
            End If
            Dim highest = Math.Max(linearRed, Math.Max(linearGreen, linearBlue))
            If highest > 1.0F Then
                linearRed /= highest : linearGreen /= highest : linearBlue /= highest
            End If
            red = CSng(Math.Sqrt(Math.Max(0.0F, linearRed)))
            green = CSng(Math.Sqrt(Math.Max(0.0F, linearGreen)))
            blue = CSng(Math.Sqrt(Math.Max(0.0F, linearBlue)))
        End Sub

        ''' <summary>Byte -> Wurzel des Linearlichts.</summary>
        Private Shared ReadOnly ChromaToRoot As New Lazy(Of Single())(
            Function()
                Dim table = New Single(255) {}
                For v = 0 To 255
                    table(v) = CSng(Math.Sqrt(SrgbToLinear(v / 255.0F)))
                Next
                Return table
            End Function)

        ''' <summary>Und zurueck ueber eine feine Tabelle der Wurzel (ChromaBackSize + 1 Werte).</summary>
        Private Shared ReadOnly ChromaToByte As New Lazy(Of Byte())(
            Function()
                Dim table = New Byte(ChromaBackSize) {}
                For j = 0 To ChromaBackSize
                    Dim root = j / CSng(ChromaBackSize)
                    table(j) = ClampToByte(LinearToSrgb(root * root) * 255.0F)
                Next
                Return table
            End Function)

        Private Shared Function ApplyColorNoiseReduction(source As SKBitmap, amount As Single,
                                                         Optional keepLuminance As Boolean = False,
                                                         Optional smoothSaturated As Boolean = False) As SKBitmap
            amount = Clamp(amount, 0, 1)
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing
            Dim dstBuf As Byte() = Nothing
            Dim lumaIn As Single() = Nothing, lumaOut As Single() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Dim plane As ChromaPlane = Nothing
            Dim prepared As ChromaLevel = Nothing
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                Dim w = source.Width, h = source.Height
                Dim toRoot = ChromaToRoot.Value
                Const backSize = ChromaBackSize
                Dim toByte = ChromaToByte.Value

                ' Helligkeit und Deckung stehen in keinem eigenen Feld mehr: der letzte Durchgang
                ' liest sie mit derselben Rechnung noch einmal aus der Quelle.
                plane = New ChromaPlane(w, h)
                Using mask = New ChromaMeasureMask(w, h)
                    ForEachRow(w, h,
                        Sub(y)
                            For x = 0 To w - 1
                                Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                                ReadUnpremultiplied(srcBuf, y * stride + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                Dim i = y * w + x
                                Dim sr = toRoot(cr), sg = toRoot(cg), sb = toRoot(cb)
                                plane.Red(i) = sr - sg
                                plane.Blue(i) = sb - sg
                                ' Nahe am Ausbrennen hat ein Bildpunkt kein Rauschen zu messen (Linearlicht
                                ' 0,95 entspricht 249 in sRGB).
                                mask.Unclipped(i) = cr < 249 AndAlso cg < 249 AndAlso cb < 249
                                mask.Black(i) = If(cr = 0 OrElse cg = 0 OrElse cb = 0, 1.0F, 0.0F)
                            Next
                        End Sub)
                    prepared = ChromaPrepareLevel(plane, mask, 0, 0, 0, amount, _colorNoiseShadowLift)
                End Using

                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If stride <> w * 4 Then Array.Clear(dstBuf, 0, sLen)
                ' Die feinste Ebene entsteht nicht als ganzes Feld: jede Zeile wird gefiltert und
                ' gleich geschrieben.
                Dim finest = plane
                Dim level0 = prepared
                ' Fassung 2 braucht die Leuchtdichte der Nachbarn: ein Durchgang vorweg filtert die
                ' feinste Ebene an Ort und Stelle (jede Zeile liest dabei nur sich selbst) und merkt
                ' Eingangs- und Ergebnisleuchtdichte, die dann im Fenster summiert werden.
                If keepLuminance AndAlso smoothSaturated Then
                    lumaIn = PlanePool(Of Single).Rent(w * h)
                    lumaOut = PlanePool(Of Single).Rent(w * h)
                    Dim targets = lumaIn, currents = lumaOut
                    ForEachRow(w, h,
                        Sub(y)
                            Dim row = y * w
                            If level0 IsNot Nothing Then
                                Dim filtered = PlanePool(Of Single).Rent(2 * w)
                                Try
                                    ChromaCombineRow(finest, level0, y, filtered, 0, filtered, w)
                                    Array.Copy(filtered, 0, finest.Red, row, w)
                                    Array.Copy(filtered, w, finest.Blue, row, w)
                                Finally
                                    PlanePool(Of Single).Return(filtered)
                                End Try
                            End If
                            For x = 0 To w - 1
                                Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                                ReadUnpremultiplied(srcBuf, y * stride + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                Dim sourceRed = toRoot(cr), sourceGreen = toRoot(cg), sourceBlue = toRoot(cb)
                                Dim luma = (sourceRed + 2.0F * sourceGreen + sourceBlue) * 0.25F
                                Dim fr = finest.Red(row + x), fb = finest.Blue(row + x)
                                Dim g = luma - (fr + fb) * 0.25F
                                Dim r = Math.Max(0.0F, g + fr)
                                Dim b = Math.Max(0.0F, g + fb)
                                g = Math.Max(0.0F, g)
                                ChromaLuminancePair(sourceRed, sourceGreen, sourceBlue, r, g, b, targets(row + x), currents(row + x))
                            Next
                        End Sub)
                    level0 = Nothing
                    Dim scratch = PlanePool(Of Single).Rent(w * h)
                    Try
                        ChromaWindowSum(lumaIn, scratch, w, h, ChromaSmoothRadius)
                        ChromaWindowSum(lumaOut, scratch, w, h, ChromaSmoothRadius)
                    Finally
                        PlanePool(Of Single).Return(scratch)
                    End Try
                End If
                Dim sumIn = lumaIn, sumOut = lumaOut
                ForEachRow(w, h,
                    Sub(y)
                        Dim filtered = PlanePool(Of Single).Rent(2 * w)
                        Try
                            If level0 IsNot Nothing Then
                                ChromaCombineRow(finest, level0, y, filtered, 0, filtered, w)
                            Else
                                Array.Copy(finest.Red, y * w, filtered, 0, w)
                                Array.Copy(finest.Blue, y * w, filtered, w, w)
                            End If
                            For x = 0 To w - 1
                                Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                                ReadUnpremultiplied(srcBuf, y * stride + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                Dim sourceRed = toRoot(cr), sourceGreen = toRoot(cg), sourceBlue = toRoot(cb)
                                Dim luma = (sourceRed + 2.0F * sourceGreen + sourceBlue) * 0.25F
                                Dim fr = filtered(x), fb = filtered(w + x)
                                Dim g = luma - (fr + fb) * 0.25F
                                Dim r = Math.Max(0.0F, g + fr)
                                Dim b = Math.Max(0.0F, g + fb)
                                g = Math.Max(0.0F, g)
                                If sumIn IsNot Nothing Then
                                    Dim i = y * w + x
                                    ChromaKeepLuminance(sourceRed, sourceGreen, sourceBlue, r, g, b, ChromaSmoothedFactor(sumIn(i), sumOut(i)))
                                ElseIf keepLuminance Then
                                    ChromaKeepLuminance(sourceRed, sourceGreen, sourceBlue, r, g, b)
                                End If
                                WritePremultiplied(dstBuf, y * stride + x * 4, ri, gi, bi, ai,
                                                   toByte(Math.Min(backSize, CInt(r * backSize))),
                                                   toByte(Math.Min(backSize, CInt(g * backSize))),
                                                   toByte(Math.Min(backSize, CInt(b * backSize))), a)
                            Next
                        Finally
                            PlanePool(Of Single).Return(filtered)
                        End Try
                    End Sub)
                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                prepared?.Dispose()
                plane?.Dispose()
                If lumaIn IsNot Nothing Then PlanePool(Of Single).Return(lumaIn)
                If lumaOut IsNot Nothing Then PlanePool(Of Single).Return(lumaOut)
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Ruft <paramref name="rowBody"/> fuer jede Zeile mit ihrem Abschnitt eines
        ''' System.Random-Stroms: je Bildpunkt <paramref name="perPixel"/> Zuege von NextDouble, in
        ''' genau der Reihenfolge, in der eine Schleife Zeile fuer Zeile und Punkt fuer Punkt sie
        ''' zoege. Der Wert zu Punkt x, Zug d steht in <c>values(start + x * perPixel + d)</c>.
        '''
        ''' WARUM SO. Der Strom laesst sich nicht vorspulen, gezogen wird also weiter der Reihe
        ''' nach. Das Ziehen ist aber der kleinere Teil; die Arbeit je Bildpunkt (lesen, rechnen,
        ''' schreiben) haengt nicht an der Reihenfolge. Ein Faden zieht deshalb den Strom in Baendern
        ''' von einigen Zeilen, und die Baender werden nebeneinander verrechnet, waehrend er schon
        ''' das naechste zieht. Das Ergebnis ist Bit fuer Bit das der einen Schleife.
        '''
        ''' Der Speicher bleibt klein: je Band ein geliehenes Feld, und hoechstens so viele Baender
        ''' unterwegs, wie der Rechner Kerne hat. Den ganzen Strom auf einmal zu halten kostete bei
        ''' 24 Megapixeln und zwei Zuegen je Punkt fast 400 MB.</summary>
        Friend Shared Sub ForEachRowWithRandomStream(seed As Integer, width As Integer, height As Integer, perPixel As Integer,
                                                     rowBody As Action(Of Integer, Double(), Integer))
            If width <= 0 OrElse height <= 0 OrElse perPixel <= 0 Then Return
            Dim random = New Random(seed)
            Dim perRow = width * perPixel
            ' Rund eine Viertelmillion Bildpunkte je Band: gross genug, dass die Uebergabe nicht
            ' zaehlt, klein genug fuer den Zwischenspeicher des Prozessors.
            Dim bandRows = Math.Max(1, Math.Min(height, RandomStreamBandPixels \ width))
            Dim maxBands = Math.Max(1, Environment.ProcessorCount)
            Using gate As New Threading.SemaphoreSlim(maxBands)
                Dim bands As New List(Of Threading.Tasks.Task)()
                Dim bandStart = 0
                While bandStart < height
                    Dim firstRow = bandStart
                    Dim rows = Math.Min(bandRows, height - firstRow)
                    gate.Wait()
                    Dim values = ArrayPool(Of Double).Shared.Rent(rows * perRow)
                    For i = 0 To rows * perRow - 1
                        values(i) = random.NextDouble()
                    Next
                    bands.Add(Threading.Tasks.Task.Run(
                        Sub()
                            Try
                                For row = 0 To rows - 1
                                    rowBody(firstRow + row, values, row * perRow)
                                Next
                            Finally
                                ArrayPool(Of Double).Shared.Return(values)
                                gate.Release()
                            End Try
                        End Sub))
                    bandStart += rows
                End While
                Threading.Tasks.Task.WaitAll(bands.ToArray())
            End Using
        End Sub

        ''' <summary>Bildpunkte je Band in <see cref="ForEachRowWithRandomStream"/>.</summary>
        Private Const RandomStreamBandPixels As Integer = 262144

        ''' <summary>Die PLUS-Seite des Farbrauschen-Reglers: faerbt das Bild ein, ohne es heller oder
        ''' dunkler zu machen. Pro Pixel wandern Rot und Blau gegenlaeufig, Gruen gleicht die Helligkeit
        ''' aus - das ist genau die Gegenrichtung zur Reduzierung (die Chroma glaettet und die Luma
        ''' stehen laesst). Vom monochromen „Koernung" (ApplyGrainFilm) unterscheidet es sich dadurch, dass
        ''' die Helligkeit unangetastet bleibt und nur die Farbe zappelt.
        ''' Der Zufall haengt allein an der Bildgroesse (wie ApplyAddNoise): derselbe Regler ergibt
        ''' zweimal dasselbe Bild, und die Vorschau flackert beim Ziehen nicht.</summary>
        Private Shared Function ApplyColorNoiseAdd(source As SKBitmap, amount As Single) As SKBitmap
            Dim strength = Clamp(amount, 0, 1)
            If strength <= 0 Then Return source
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Dim dstBuf As Byte() = Nothing
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
            dstBuf = PlanePool(Of Byte).Rent(sLen)
            If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)

            Dim amplitude = strength * 48.0
            Dim w = source.Width
            Dim sourceBytes = srcBuf, targetBytes = dstBuf

            ' Der Strom wird der Reihe nach gezogen, die Zeilen nebeneinander verrechnet
            ' (ForEachRowWithRandomStream): dasselbe Bild wie die eine Schleife, in einem Bruchteil
            ' der Zeit.
            ForEachRowWithRandomStream(source.Width * 733 Xor source.Height * 397, w, source.Height, 2,
                Sub(y, values, start)
                    Dim rowOffset = y * stride
                    For x As Integer = 0 To w - 1
                        Dim o = rowOffset + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(sourceBytes, o, ri, gi, bi, ai, cr, cg, cb, a)
                        Dim dr = (values(start + x * 2) * 2.0 - 1.0) * amplitude
                        Dim db = (values(start + x * 2 + 1) * 2.0 - 1.0) * amplitude
                        ' Rec.601: Gruen traegt 0,587 der Helligkeit - genau so viel gegensteuern, wie
                        ' Rot (0,299) und Blau (0,114) zusammen einbringen, dann bleibt die Luma gleich.
                        Dim dg = -(0.299 * dr + 0.114 * db) / 0.587
                        WritePremultiplied(targetBytes, o, ri, gi, bi, ai,
                                           ClampToByte(cr + dr), ClampToByte(cg + dg), ClampToByte(cb + db), a)
                    Next
                End Sub)

            Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Kantenlaenge der Kacheln, in denen der detailerhaltende Filter rechnet, und der
        ''' Rand, den jede Kachel dafuer ueber ihre Grenze hinaus mitliest.
        '''
        ''' KACHELWEISE, WEIL DER SPEICHER SONST NICHT REICHT: der Filter braucht zehn
        ''' Gleitkomma-Zwischenbilder. Auf einem 24-Megapixel-Foto waere das fast ein Gigabyte an
        ''' einem einzigen Regler. Je Kachel sind es rund drei Megabyte, und sie sind geliehen -
        ''' wie viele davon gleichzeitig entstehen duerfen, steht an GuidedMaxParallelTiles.
        '''
        ''' Der Rand ist der doppelte Radius plus eins: der Filter mittelt zweimal ueber den Radius
        ''' (einmal die Momente, einmal die Koeffizienten). Waere er knapper, saehe man die
        ''' Kachelgrenzen als Raster im Bild.</summary>
        Private Const GuidedTileEdge As Integer = 256
        Private Const GuidedRadius As Integer = 4
        Private Const GuidedMargin As Integer = 2 * GuidedRadius + 1

        ''' <summary>Wie viele Kacheln hoechstens gleichzeitig gerechnet werden.
        '''
        ''' DIE ZAHL IST EINE SPEICHERRECHNUNG, keine Vorsicht: eine Kachel samt Rand misst
        ''' 274 mal 274, und zehn geliehene Gleitkomma-Zwischenbilder davon sind rund drei Megabyte.
        ''' Zwoelf davon nebeneinander belegen also gut sechsunddreissig - auf einem Rechner mit
        ''' vierundzwanzig Kernen waeren es sonst zweiundsiebzig, und mit der urspruenglichen
        ''' Kachelkante von 512 waren es einmal fast fuenfhundert.
        '''
        ''' Mehr Faeden brauchte es ohnehin nicht: der Filter liest und schreibt mehr, als er
        ''' rechnet, und haengt damit eher am Speicher als an den Kernen.</summary>
        Private Const GuidedMaxParallelTiles As Integer = 12

        ''' <summary>Was der Regler bedeutet: bis zu welcher Streuung eine Flaeche als RAUSCHEN gilt,
        ''' in Grauwerten. Der Filter laesst alles stehen, was darueber liegt - das ist die Kante.
        '''
        ''' DIE KENNLINIE FAENGT BEI EINEM GRAUWERT AN und nicht bei null: darunter passiert auch
        ''' beim staerksten Filter nichts Sichtbares, und ein Regler, der auf dem ersten Fuenftel
        ''' seines Weges nichts tut, gilt als kaputt. Genau das war der Fall beim Gauss-Weg daneben,
        ''' gemessen am 2026-09-10: bei Reglerwert 10 stand dort Sigma 0,47 und das Ergebnis war
        ''' bitgleich mit dem Original.
        '''
        ''' Zwoelf Grauwerte am Anschlag decken auch stark verrauschte Aufnahmen ab; die Streuung im
        ''' Flachen lag beim Messbild bei 5,2. Quadriert, weil der Filter mit Varianzen rechnet.</summary>
        Friend Shared Function GuidedNoiseEpsilon(amount As Single) As Single
            Dim a = Clamp(amount, 0, 1)
            Dim sigma = 1.0F + a * 11.0F
            Return sigma * sigma
        End Function

        ''' <summary>Kantenlaenge der Bloecke, an denen das Rauschen geschaetzt wird.</summary>
        Private Const NoiseProfileBlock As Integer = 8

        ''' <summary>In so viele gleich breite Helligkeitsstufen wird die Schaetzung geteilt.</summary>
        Private Const NoiseProfileBins As Integer = 16

        ''' <summary>So viele Bloecke braucht eine Stufe mindestens. Darunter ist ihr Wert Zufall, und
        ''' sie wird aus den Nachbarstufen ergaenzt.</summary>
        Private Const NoiseProfileMinBlocks As Integer = 24

        ''' <summary>Hoechstens so viele Bloecke werden ausgewertet; auf groesseren Bildern jeder
        ''' zweite, dritte, ... in beiden Richtungen. Die Schaetzung wird davon nicht besser, nur
        ''' langsamer.</summary>
        Private Const NoiseProfileMaxBlocks As Integer = 65536

        ''' <summary>Welcher Anteil der Bloecke einer Stufe als flach gilt: der Wert an dieser Stelle
        ''' der sortierten Streuungen ist das Rauschen. Nicht der Median - in einem Bild mit viel
        ''' Zeichnung liegt der schon auf Struktur. Und nicht das Minimum - das ist der Block, der
        ''' zufaellig am glattesten ausfiel.</summary>
        Private Const NoiseProfilePercentile As Double = 0.2

        ''' <summary>Faecher je Grauwert im Histogramm der Blockstreuungen, und wie weit es reicht.</summary>
        Private Const NoiseHistogramScale As Integer = 8
        Private Const NoiseHistogramBuckets As Integer = 64 * NoiseHistogramScale

        ''' <summary>Gleicht aus, dass das untere Fuenftel der Blockstreuungen unter der wahren
        ''' Streuung liegt. Geeicht an reinem Normalrauschen mit Streuung 2, 4 und 8: ohne den Faktor
        ''' kam die Schaetzung jedes Mal auf das 0,86-Fache.</summary>
        Private Const NoiseProfileCalibration As Single = 1.11F

        ''' <summary>Obergrenze des Rauschprofils als Anteil seines Medians. Ohne Grenze folgt die
        ''' Schwelle dem Rauschen beliebig weit in die Tiefen, wo Rauschen und Zeichnung gleich stark
        ''' sind; am M50-Portraet, Staerke 100, stand die Kantensteilheit dann bei 40 Prozent, mit
        ''' 1,0 bei 48, mit 0,6 bei 65.
        '''
        ''' 1,0 UND NICHT 0,6, weil die Staerke gegen den DNG-Konverter geeicht ist: mit 0,6 blieb
        ''' an den zwoelf verrauschten Messaufnahmen bei Luminanz 50 im Flachen 47 statt 27 Prozent
        ''' des feinen Rauschens stehen, der Regler glaettete also nur halb so stark wie dort. Dunkle
        ''' Zeichnung wird bei hoher Staerke damit weicher, wie in der Referenz auch.</summary>
        Private Const NoiseProfileCapOfMedian As Single = 1.0F

        ''' <summary>Wie stark das Bild bei jedem Helligkeitswert rauscht, als Standardabweichung in
        ''' Grauwerten (256 Eintraege), oder Nothing, wenn das Bild zu klein fuer eine Schaetzung ist.
        '''
        ''' WARUM UEBERHAUPT: das Rauschen ist nicht ueberall gleich. Der Sensor rauscht mit dem
        ''' Signal, und die Tonkurve hebt die Tiefen danach noch an - am Ende stehen die Schatten
        ''' deutlich verrauschter da als die Lichter. Eine feste Schwelle glaettet deshalb die Lichter
        ''' zu stark und die Schatten zu schwach.
        '''
        ''' WIE: je 8x8-Block die Streuung der Helligkeit, nachdem eine schiefe Ebene abgezogen ist -
        ''' ein gleichmaessiger Verlauf ist kein Rauschen. Die Bloecke werden nach ihrer Helligkeit
        ''' sortiert, und je Stufe gilt das untere Fuenftel als flach.
        '''
        ''' GEMESSEN WIRD DIESELBE GROESSE, MIT DER DER FILTER VERGLEICHT: die Streuung in einem
        ''' Fenster von rund acht Bildpunkten. Ein Laplace-Kern stand hier zuerst und sah nur das
        ''' feinste Korn. Nach dem Demosaic ist Kamerarauschen aber grob und fleckig, und an einer
        ''' hellen Jacke (M50-Portraet) meldete er ein Viertel der Streuung, die dort tatsaechlich
        ''' stand - die Lichter blieben damit fast ungeglaettet.
        '''
        ''' Geschaetzt wird am GANZEN Bild, das gerade gerechnet wird, und vor dem Kacheln: jede
        ''' Kachel muss dieselbe Tabelle sehen, sonst stuenden die Kachelgrenzen im Bild. Die Vorschau
        ''' schaetzt an ihrer eigenen, kleineren Fassung - und dort IST weniger Rauschen, weil das
        ''' Verkleinern mittelt.</summary>
        Friend Shared Function EstimateNoiseProfile(buf As Byte(), stride As Integer,
                                                    ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                                    width As Integer, height As Integer,
                                                    Optional coverage As Byte() = Nothing,
                                                    Optional coverageStride As Integer = 0) As Single()
            ' <coverage>: ein Bild derselben Groesse, dessen vierter Kanal sagt, wo gemessen wird; ein
            ' Block zaehlt dann nur, wenn er dort ganz deckt (ImageProcessorTransparentEdge.vb).
            Dim blocksX = width \ NoiseProfileBlock
            Dim blocksY = height \ NoiseProfileBlock
            If blocksX < 1 OrElse blocksY < 1 Then Return Nothing
            Dim stepSize = Math.Max(1, CInt(Math.Ceiling(Math.Sqrt(CDbl(blocksX) * blocksY / NoiseProfileMaxBlocks))))
            Dim usedX = (blocksX + stepSize - 1) \ stepSize
            Dim usedY = (blocksY + stepSize - 1) \ stepSize
            Dim sigmas = New Single(usedX * usedY - 1) {}
            Dim levels = New Byte(usedX * usedY - 1) {}
            Dim count = NoiseProfileBlock * NoiseProfileBlock
            ' Summe von (x - Mitte)^2 ueber den Block, fuer die Neigung der Ebene in beiden Richtungen
            ' gleich: acht Zeilen mal die Summe ueber eine Zeile.
            Dim center = (NoiseProfileBlock - 1) / 2.0
            Dim axisSquares = 0.0
            For x = 0 To NoiseProfileBlock - 1
                axisSquares += (x - center) * (x - center)
            Next
            axisSquares *= NoiseProfileBlock

            ' Je Blockzeile ein Faden. Jeder schreibt nur in seine eigenen Felder, das Ergebnis haengt
            ' also nicht an der Aufteilung. Die Breite zaehlt nur fuer die Frage, ob sich Faeden lohnen.
            ForEachRow(usedX * count, usedY,
                Sub(row)
                    For column = 0 To usedX - 1
                        Dim left = column * stepSize * NoiseProfileBlock
                        Dim top = row * stepSize * NoiseProfileBlock
                        If coverage IsNot Nothing AndAlso Not BlockIsCovered(coverage, coverageStride, left, top) Then
                            sigmas(row * usedX + column) = NoiseBlockSkipped
                            Continue For
                        End If
                        Dim sum = 0.0, sumSquares = 0.0, sumX = 0.0, sumY = 0.0
                        For y = 0 To NoiseProfileBlock - 1
                            Dim o = (top + y) * stride + left * 4
                            For x = 0 To NoiseProfileBlock - 1
                                Dim cr As Integer, cg As Integer, cb As Integer, al As Integer
                                ReadUnpremultiplied(buf, o + x * 4, ri, gi, bi, ai, cr, cg, cb, al)
                                ' Rec.601, dieselbe Helligkeit, auf der der Filter glaettet.
                                Dim v = 0.299 * cr + 0.587 * cg + 0.114 * cb
                                sum += v
                                sumSquares += v * v
                                sumX += (x - center) * v
                                sumY += (y - center) * v
                            Next
                        Next
                        Dim mean = sum / count
                        ' Streuung um den Mittelwert, abzueglich dessen, was die Ebene erklaert.
                        Dim variance = (sumSquares - sum * mean - (sumX * sumX + sumY * sumY) / axisSquares) / count
                        Dim index = row * usedX + column
                        sigmas(index) = CSng(Math.Sqrt(Math.Max(0.0, variance)))
                        levels(index) = CByte(Math.Min(255, Math.Max(0, CInt(Math.Floor(mean)))))
                    Next
                End Sub)
            Return NoiseProfileFromBlocks(sigmas, levels)
        End Function

        ''' <summary>Streuung eines Blocks, der im Rauschprofil nicht zaehlt.</summary>
        Private Const NoiseBlockSkipped As Single = -1.0F

        Private Shared Function BlockIsCovered(coverage As Byte(), stride As Integer, left As Integer, top As Integer) As Boolean
            For y = top To top + NoiseProfileBlock - 1
                For x = left To left + NoiseProfileBlock - 1
                    If coverage(y * stride + x * 4 + 3) <> 255 Then Return False
                Next
            Next
            Return True
        End Function

        ''' <summary>Die Auswertung der Bloecke zu einem Rauschprofil, getrennt von ihrer Messung:
        ''' auf der Grafikkarte entstehen Streuung und Helligkeit je Block dort (ImageProcessorGpuStages),
        ''' ausgewertet wird hier wie fuer den Prozessor.</summary>
        Friend Shared Function NoiseProfileFromBlocks(sigmas As Single(), levels As Byte()) As Single()
            ' Je Helligkeitsstufe ein Histogramm der Blockstreuungen; das Perzentil daraus ist exakt
            ' genug (ein Achtel Grauwert) und braucht kein Sortieren.
            Dim histogram = New Integer(NoiseProfileBins * NoiseHistogramBuckets - 1) {}
            Dim counts = New Integer(NoiseProfileBins - 1) {}
            For i = 0 To sigmas.Length - 1
                If sigmas(i) < 0 Then Continue For
                Dim bin = (CInt(levels(i)) * NoiseProfileBins) \ 256
                Dim bucket = Math.Min(NoiseHistogramBuckets - 1, CInt(Math.Floor(sigmas(i) * NoiseHistogramScale)))
                histogram(bin * NoiseHistogramBuckets + bucket) += 1
                counts(bin) += 1
            Next

            Dim binSigma = New Single(NoiseProfileBins - 1) {}
            Dim valid = New Boolean(NoiseProfileBins - 1) {}
            Dim anyValid = False
            For bin = 0 To NoiseProfileBins - 1
                If counts(bin) < NoiseProfileMinBlocks Then Continue For
                Dim target = Math.Max(1, CInt(Math.Ceiling(counts(bin) * NoiseProfilePercentile)))
                Dim cumulative = 0
                For bucket = 0 To NoiseHistogramBuckets - 1
                    cumulative += histogram(bin * NoiseHistogramBuckets + bucket)
                    If cumulative >= target Then
                        binSigma(bin) = (bucket + 0.5F) / NoiseHistogramScale * NoiseProfileCalibration
                        Exit For
                    End If
                Next
                valid(bin) = True
                anyValid = True
            Next
            If Not anyValid Then Return Nothing

            ' Luecken zwischen belegten Stufen gerade verbinden, an den Enden die letzte belegte
            ' Stufe fortsetzen.
            Dim filled = New Single(NoiseProfileBins - 1) {}
            For bin = 0 To NoiseProfileBins - 1
                If valid(bin) Then filled(bin) = binSigma(bin) : Continue For
                Dim below = -1, above = -1
                For j = bin - 1 To 0 Step -1
                    If valid(j) Then below = j : Exit For
                Next
                For j = bin + 1 To NoiseProfileBins - 1
                    If valid(j) Then above = j : Exit For
                Next
                If below >= 0 AndAlso above >= 0 Then
                    Dim t = CSng(bin - below) / (above - below)
                    filled(bin) = binSigma(below) + (binSigma(above) - binSigma(below)) * t
                ElseIf below >= 0 Then
                    filled(bin) = binSigma(below)
                Else
                    filled(bin) = binSigma(above)
                End If
            Next

            ' Einmal 1-2-1 glaetten: benachbarte Stufen rauschen physikalisch fast gleich, ein
            ' Sprung zwischen ihnen waere Messstreuung und stuende als Helligkeitsgrenze im Bild.
            Dim smooth = New Single(NoiseProfileBins - 1) {}
            For bin = 0 To NoiseProfileBins - 1
                Dim lower = filled(Math.Max(0, bin - 1))
                Dim upper = filled(Math.Min(NoiseProfileBins - 1, bin + 1))
                smooth(bin) = (lower + 2.0F * filled(bin) + upper) / 4.0F
            Next

            ' Auf die 256 Helligkeitswerte, linear zwischen den Stufenmitten.
            Dim table = New Single(255) {}
            Dim binWidth = 256.0F / NoiseProfileBins
            For level = 0 To 255
                Dim position = (level + 0.5F) / binWidth - 0.5F
                Dim lowerBin = CInt(Math.Floor(position))
                Dim t = position - lowerBin
                Dim a = smooth(Math.Min(NoiseProfileBins - 1, Math.Max(0, lowerBin)))
                Dim b = smooth(Math.Min(NoiseProfileBins - 1, Math.Max(0, lowerBin + 1)))
                table(level) = a + (b - a) * t
            Next
            Return table
        End Function

        ''' <summary>Varianzanteil, den Kamerarauschen beim Mitteln ueber 2x2 Bildpunkte BEHAELT.
        ''' Nach dem Demosaic ist das Rauschen grob und fleckig und mittelt sich deshalb kaum weg:
        ''' gemessen an Aufnahmen mit ISO 800 bis 25600 lag die halbe Groesse beim 0,77- bis
        ''' 0,97-Fachen der Streuung, also bei 0,6 bis 0,94 der Varianz. Weisses Rauschen behielte
        ''' nur ein Viertel.</summary>
        Private Const NoiseVarianceKeptAtHalfScale As Double = 0.8

        ''' <summary>Um so viel waechst die Varianz von STRUKTUR, wenn derselbe Block ueber die
        ''' doppelte Kantenlaenge reicht. Gemessen an Aufnahmen mit Laub, Gras und Fassaden bei ISO
        ''' 80 bis 200: das 2,0- bis 3,0-Fache. Genommen ist das untere Ende: ein kleinerer Wert
        ''' schreibt mehr der Struktur zu, und ein Irrtum soll in Richtung "weniger entrauschen"
        ''' gehen.</summary>
        Private Const TextureVarianceGainAtHalfScale As Double = 2.0

        ''' <summary>Ab diesem Anteil der Helligkeit am Anschlag, in Tausendsteln, traegt ein Block
        ''' keine Aussage ueber das Rauschen und zaehlt in <see cref="EstimateBlockNoiseLevel"/> nicht
        ''' mit. Gewogen wird jeder Kanal, der auf 255 (ausgefressen) bzw. auf 0 (abgesoffen) steht,
        ''' mit seinem Rec.601-Gewicht (Rot 299, Gruen 587, Blau 114), gemittelt ueber die Quellpunkte
        ''' des Blocks; beide Seiten werden getrennt gezaehlt.
        '''
        ''' DIE HAELFTE: steht Gruen allein am Anschlag, ist schon mehr als die Haelfte der Helligkeit
        ''' ohne Rauschen, und die Streuung im Block kommt nur noch aus dem Rest. Ein gesaettigtes Rot
        ''' auf 255 (ein Drittel) bleibt dagegen drin, Gruen und Blau rauschen dort weiter.
        '''
        ''' GENAU 255 UND 0, ohne Abstand. Gemessen an 39 entwickelten RAWs mit Bildteilen am Anschlag
        ''' (Entrauschmessung, Aufruf "anschlag"): wo flache Bloecke ein halbes Prozent des Bildes
        ''' und mehr ausmachen, fing die Grenze 78 bis 100 Prozent der flachen hellen und 95 bis 100
        ''' der flachen dunklen. Ein Abstand von fuenf Grauwerten fing mehr davon, warf aber Bloecke
        ''' mit Rauschen mit heraus: auf der hellen Seite bis 5 statt hoechstens 0,9 Prozent aller
        ''' Bloecke, auf der dunklen bei einem Bild mit ISO 6400 40 statt 13 Prozent.</summary>
        Private Const NoiseClippedBlockShare As Integer = 500

        ''' <summary>Wie stark das GANZE Bild rauscht, als eine Zahl: Standardabweichung der
        ''' Helligkeit in Grauwerten, oder NaN, wenn sich nichts schaetzen laesst (zu klein, kein
        ''' Bildpunkt voll deckend, unbekannter Farbtyp). Grundlage der automatischen Staerke beim
        ''' Entrauschen mit Modell.
        '''
        ''' STRUKTUR IST HERAUSGERECHNET. Die Schaetzung darunter nimmt die glattesten Bloecke als
        ''' Rauschen. In einem Bild voller Laub gibt es aber keine glatten Bloecke, und gemessen wird
        ''' dann die Struktur: an Testbildern mit ISO 100 bis 200 bis zu 8 Grauwerte, so viel wie bei
        ''' ISO 12800. Die beiden unterscheiden sich darin, wie sie sich ueber die Groesse verhalten:
        ''' misst man dieselbe Stelle mit Bloecken doppelter Kantenlaenge, bleibt das Rauschen fast
        ''' gleich, die Struktur waechst. Aus beiden Messungen zusammen ergibt sich der Anteil des
        ''' Rauschens:
        '''
        '''   voll^2 = Rauschen^2 + Struktur^2
        '''   halb^2 = Behalten * Rauschen^2 + Zuwachs * Struktur^2
        '''
        ''' aufgeloest nach dem Rauschen. Mehr als die volle Messung kann es nicht sein; dort wird
        ''' begrenzt, weil das Behalten je Kamera etwas anders ausfaellt.</summary>
        Friend Shared Function EstimateNoiseLevel(bitmap As SKBitmap) As Single
            Dim full = EstimateBlockNoiseLevel(bitmap, halfScale:=False)
            If Single.IsNaN(full) Then Return Single.NaN
            Dim half = EstimateBlockNoiseLevel(bitmap, halfScale:=True)
            ' Zu klein fuer die halbe Groesse: dann bleibt es bei der einfachen Messung.
            If Single.IsNaN(half) Then Return full
            Dim fullVariance = CDbl(full) * full
            Dim noiseVariance = (TextureVarianceGainAtHalfScale * fullVariance - CDbl(half) * half) /
                                (TextureVarianceGainAtHalfScale - NoiseVarianceKeptAtHalfScale)
            Return CSng(Math.Sqrt(Math.Max(0.0, Math.Min(fullVariance, noiseVariance))))
        End Function

        ''' <summary>Die Schaetzung aus <see cref="EstimateNoiseProfile"/> als eine Zahl, auf der
        ''' vollen oder der halben Groesse; NaN, wenn nichts zu schaetzen ist. Die beiden
        ''' Bestandteile von <see cref="EstimateNoiseLevel"/>.
        '''
        ''' VERDICHTET: je Block gilt der Wert des Profils bei seiner Helligkeit, und gemittelt wird
        ''' ueber alle Bloecke. Eine Helligkeit zaehlt also so viel, wie sie Flaeche im Bild hat -
        ''' ein verrauschter Himmel wiegt mehr als ein verrauschter Schattenzipfel.
        '''
        ''' KEINE KOPIE DES BILDES. Gebraucht wird es fuer das Entrauschen mit Modell, und das faengt
        ''' bei Arbeitsbildern von 45 Megapixeln an. Die Schaetzung wertet aber ohnehin nur hoechstens
        ''' <see cref="NoiseProfileMaxBlocks"/> Bloecke aus; genau die werden hier nebeneinander in
        ''' ein schmales Band gelegt, und das Profil laeuft auf dem Band. Weil jeder Block nur aus
        ''' sich selbst gerechnet wird, ist das Ergebnis dasselbe wie auf dem ganzen Bild. Die halbe
        ''' Groesse entsteht dabei gleich mit: je vier Bildpunkte werden beim Kopieren gemittelt.
        '''
        ''' NUR VOLL DECKENDE BLOECKE. Ein Arbeitsbild kann durchsichtige Stellen haben (entferntes
        ''' Objekt, erweiterte Leinwand); dort steht Schwarz ohne Streuung, und das wuerde die
        ''' dunkelste Stufe als rauschfrei eintragen.
        '''
        ''' UND NUR BLOECKE, DIE NICHT AM ANSCHLAG STEHEN (siehe <see cref="NoiseClippedBlockShare"/>).
        ''' Ein ausgefressener Himmel hat kein Rauschen mehr, und nach Flaeche gemittelt zog er die
        ''' Zahl gegen null: ein verrauschter Turmfalke im Gegenlicht davor galt als sauber. Gezaehlt
        ''' wird, was uebrig bleibt; bleibt nichts, ist es wie bei einem ganz durchsichtigen Bild
        ''' keine Messung. Ein Bild ohne solche Bloecke rechnet genau wie vorher.</summary>
        Friend Shared Function EstimateBlockNoiseLevel(bitmap As SKBitmap, halfScale As Boolean) As Single
            If bitmap Is Nothing Then Return Single.NaN
            Dim ri, gi, bi, ai As Integer
            Select Case bitmap.ColorType
                Case SKColorType.Bgra8888
                    ri = 2 : gi = 1 : bi = 0 : ai = 3
                Case SKColorType.Rgba8888
                    ri = 0 : gi = 1 : bi = 2 : ai = 3
                Case Else
                    Return Single.NaN
            End Select
            ' Ein Block der halben Groesse deckt doppelt so viele Bildpunkte je Kante.
            Dim scale = If(halfScale, 2, 1)
            Dim sourceBlock = NoiseProfileBlock * scale
            Dim blocksX = bitmap.Width \ sourceBlock
            Dim blocksY = bitmap.Height \ sourceBlock
            If blocksX < 1 OrElse blocksY < 1 Then Return Single.NaN
            Dim stepSize = Math.Max(1, CInt(Math.Ceiling(Math.Sqrt(CDbl(blocksX) * blocksY / NoiseProfileMaxBlocks))))
            Dim usedX = (blocksX + stepSize - 1) \ stepSize
            Dim usedY = (blocksY + stepSize - 1) \ stepSize

            ' Das Band: EINE Blockzeile hoch, so viele Bloecke breit, wie es gibt. Freie Plaetze am
            ' Ende bleiben ungenutzt - die Breite wird erst gesetzt, wenn feststeht, wie viele
            ' Bloecke deckend waren.
            Dim blockBytes = NoiseProfileBlock * 4
            Dim bandStride = usedX * usedY * blockBytes
            Dim band = New Byte(bandStride * NoiseProfileBlock - 1) {}
            Dim means = New List(Of Integer)(usedX * usedY)
            Dim sourceStride = bitmap.RowBytes
            Dim pixels = bitmap.GetPixels()
            Dim rows = New Byte(sourceBlock * sourceStride - 1) {}
            Dim block = New Byte(NoiseProfileBlock * blockBytes - 1) {}
            Dim samples = scale * scale
            Dim used = 0
            For blockRow = 0 To usedY - 1
                Dim top = blockRow * stepSize * sourceBlock
                ' Die Bildzeilen dieser Blockreihe am Stueck. Der Versatz in 64 Bit, wie bei
                ' DenoiseModelService.RowStart: Zeile mal Zeilenlaenge laeuft bei sehr grossen Bildern
                ' ueber 32 Bit, und VB wirft dann, statt umzulaufen.
                Marshal.Copy(New IntPtr(pixels.ToInt64() + CLng(top) * CLng(sourceStride)), rows, 0, rows.Length)
                For column = 0 To usedX - 1
                    Dim left = column * stepSize * sourceBlock * 4
                    Dim opaque = True
                    Dim sum = 0.0
                    ' Helligkeitsanteil der Kanaele, die auf 255 bzw. 0 stehen, in Tausendsteln je
                    ' Quellpunkt; gezaehlt an den Quellpunkten, vor dem Mitteln der halben Groesse.
                    Dim clippedHigh = 0, clippedLow = 0
                    For y = 0 To NoiseProfileBlock - 1
                        For x = 0 To NoiseProfileBlock - 1
                            ' Je Bildpunkt des Blocks der Mittelwert ueber scale mal scale Quellpunkte;
                            ' auf der vollen Groesse ist das der Quellpunkt selbst.
                            Dim r = 0, g = 0, b = 0
                            For dy = 0 To scale - 1
                                Dim o = (y * scale + dy) * sourceStride + left + x * scale * 4
                                For dx = 0 To scale - 1
                                    Dim p = o + dx * 4
                                    If rows(p + ai) <> 255 Then opaque = False : Exit For
                                    Dim cr As Integer = rows(p + ri), cg As Integer = rows(p + gi), cb As Integer = rows(p + bi)
                                    r += cr : g += cg : b += cb
                                    If cr = 255 Then clippedHigh += 299 Else If cr = 0 Then clippedLow += 299
                                    If cg = 255 Then clippedHigh += 587 Else If cg = 0 Then clippedLow += 587
                                    If cb = 255 Then clippedHigh += 114 Else If cb = 0 Then clippedLow += 114
                                Next
                                If Not opaque Then Exit For
                            Next
                            If Not opaque Then Exit For
                            Dim q = (y * NoiseProfileBlock + x) * 4
                            block(q + ri) = CByte((r + samples \ 2) \ samples)
                            block(q + gi) = CByte((g + samples \ 2) \ samples)
                            block(q + bi) = CByte((b + samples \ 2) \ samples)
                            block(q + ai) = 255
                            sum += 0.299 * block(q + ri) + 0.587 * block(q + gi) + 0.114 * block(q + bi)
                        Next
                        If Not opaque Then Exit For
                    Next
                    If Not opaque Then Continue For
                    Dim clippedLimit = NoiseClippedBlockShare * NoiseProfileBlock * NoiseProfileBlock * samples
                    If clippedHigh >= clippedLimit OrElse clippedLow >= clippedLimit Then Continue For
                    For y = 0 To NoiseProfileBlock - 1
                        Buffer.BlockCopy(block, y * blockBytes, band, y * bandStride + used * blockBytes, blockBytes)
                    Next
                    means.Add(Math.Min(255, CInt(Math.Floor(sum / (NoiseProfileBlock * NoiseProfileBlock)))))
                    used += 1
                Next
            Next
            If used = 0 Then Return Single.NaN

            Dim profile = EstimateNoiseProfile(band, bandStride, ri, gi, bi, ai, used * NoiseProfileBlock, NoiseProfileBlock)
            If profile Is Nothing Then Return Single.NaN
            Dim total = 0.0
            For Each level In means
                total += profile(level)
            Next
            Return CSng(total / used)
        End Function

        ''' <summary>Die Schwelle je Helligkeitswert fuer das angepasste Verfahren, als Varianz.
        '''
        ''' Der Regler ist hier ein VIELFACHES DES RAUSCHENS und kein fester Grauwert: als glatt gilt,
        ''' was bis zum <see cref="AdaptiveNoiseStrengthScale"/>-Fachen der geschaetzten Streuung mal
        ''' Regler hoch <see cref="AdaptiveNoiseStrengthPower"/> schwankt (bei 100 das 2,08-Fache, bei
        ''' 50 das 1,42-Fache). Geeicht gegen den DNG-Konverter an zwoelf Aufnahmen mit ISO 3200 bis
        ''' 25600 (Reglereichung/rauschdetail.py): bei gleichem Zahlenwert bleibt im Flachen gleich
        ''' viel feines Rauschen stehen, bei 25 rund die Haelfte, bei 50 ein gutes Viertel, bei 80 ein
        ''' Zehntel. Die Wurzelform laesst den Regler gleich am Anfang greifen.
        '''
        ''' NACH OBEN IST DAS PROFIL BEGRENZT, auf <see cref="NoiseProfileCapOfMedian"/> seines
        ''' Medians. In dunklen Bildteilen sind Rauschen und Zeichnung gleich stark (Bart, Fell, dunkler
        ''' Stoff), und die Schaetzung kann beides nicht trennen: ohne Grenze folgte die Schwelle dem
        ''' Rauschen beliebig weit in die Tiefen, und am M50-Portraet wurde der Bart zu Brei.</summary>
        Friend Shared Function AdaptiveNoiseEpsilonTable(profile As Single(), amount As Single) As Single()
            Dim a = Clamp(amount, 0, 1)
            Dim factor = AdaptiveNoiseStrengthScale * CSng(Math.Pow(a, AdaptiveNoiseStrengthPower))
            Dim table = New Single(255) {}
            Dim sorted = profile.ToArray()
            Array.Sort(sorted)
            Dim cap = sorted(sorted.Length \ 2) * NoiseProfileCapOfMedian
            For level = 0 To 255
                Dim threshold = factor * Math.Max(0.25F, Math.Min(cap, profile(level)))
                table(level) = threshold * threshold
            Next
            Return table
        End Function

        ''' <summary>Detailerhaltendes Entrauschen: glaettet flache Flaechen und laesst Kanten stehen.
        '''
        ''' DER UNTERSCHIED ZUM GAUSS-WEG DANEBEN ist nicht die Staerke, sondern die Bauart. Ein Gauss
        ''' kann Rauschen nur wegwischen und nimmt die Zeichnung mit; gemessen kam er ueber 62 Prozent
        ''' Rauschabbau nicht hinaus, und was darunter blieb, war weich. Dieser Filter entscheidet je
        ''' Umgebung: wo die Streuung unter der Reglerschwelle liegt, wird gemittelt, wo sie darueber
        ''' liegt, bleibt das Bild stehen.
        '''
        ''' <para>Er rechnet als FUEHRUNGSFILTER auf der Helligkeit und legt die Differenz auf alle
        ''' drei Kanaele. Die Farbe fasst er nicht an - dafuer gibt es den Farbrausch-Regler, und
        ''' zweimal an derselben Sache zu drehen ergaebe zwei Regler, die sich gegenseitig
        ''' aufheben.</para>
        '''
        ''' <para>Der Detail-Regler senkt die Schwelle dort, wo die Umgebung deutlich mehr streut als
        ''' das Rauschen (siehe <see cref="GuidedDetailTexture"/>): Zeichnung bleibt stehen, flache
        ''' Flaechen werden kaum weniger geglaettet.</para></summary>
        Private Shared Function ApplyGuidedNoiseReduction(source As SKBitmap, amount As Single,
                                                          Optional detail As Single = 0,
                                                          Optional adaptive As Boolean = False,
                                                          Optional coverage As SKBitmap = Nothing) As SKBitmap
            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing, coverBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                Array.Copy(srcBuf, dstBuf, sLen)

                Dim w = source.Width, h = source.Height
                ' Die Schwelle je Helligkeitswert. Beim festen Verfahren steht ueberall dieselbe Zahl,
                ' und die Rechnung bleibt bitgleich mit der Zeit vor der Tabelle.
                Dim epsTable As Single() = Nothing
                If adaptive Then
                    Dim coverStride = 0
                    If coverage IsNot Nothing Then
                        Dim coverLength, cr, cg, cb, ca As Integer
                        TryRentRgbaLikeBuffer(coverage, coverBuf, coverLength, coverStride, cr, cg, cb, ca)
                    End If
                    Dim profile = EstimateNoiseProfile(srcBuf, stride, ri, gi, bi, ai, w, h, coverBuf, coverStride)
                    If profile IsNot Nothing Then epsTable = AdaptiveNoiseEpsilonTable(profile, amount)
                End If
                If epsTable Is Nothing Then
                    epsTable = New Single(255) {}
                    Array.Fill(epsTable, GuidedNoiseEpsilon(amount))
                End If
                Dim texture = GuidedDetailTexture(amount, detail)

                ' Die Kacheln laufen NEBENEINANDER, aber jede fuer sich: sie lesen aus derselben
                ' Quelle und schreiben in getrennte Bereiche des Ziels.
                '
                ' ALLE KACHELN ALS EINE LISTE und nicht Reihe fuer Reihe: ein Vorschaubild von
                ' 2300 Punkten Kante hat neun Kachelreihen, und ueber Reihen verteilt liefen dann
                ' neun Faeden auf vierundzwanzig Kernen. Flach sind es einundachtzig Einheiten.
                Dim tilesX = (w + GuidedTileEdge - 1) \ GuidedTileEdge
                Dim tilesY = (h + GuidedTileEdge - 1) \ GuidedTileEdge
                Dim tiles = tilesX * tilesY
                Dim options = New ParallelOptions With {
                    .MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, GuidedMaxParallelTiles))
                }
                ' EIGENE SCHLEIFE statt ForEachRow: nur hier gilt die Obergrenze fuer die Zahl der
                ' gleichzeitigen Kacheln, und die ist eine Speicherrechnung (siehe dort).
                Parallel.For(0, tiles, options,
                    Sub(index)
                        GuidedTile(srcBuf, dstBuf, stride, ri, gi, bi, ai, w, h,
                                   (index Mod tilesX) * GuidedTileEdge,
                                   (index \ tilesX) * GuidedTileEdge, epsTable, texture)
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
                ReturnPooledBuffer(coverBuf)
            End Try
        End Function

        ''' <summary>Wie viele verkleinerte Stufen das angepasste Verfahren zusaetzlich rechnet, und ab
        ''' welcher kuerzesten Kante sich eine weitere nicht mehr lohnt.</summary>
        Private Const MultiScaleGuidedLevels As Integer = 2
        Private Const MultiScaleGuidedMinEdge As Integer = 64

        ''' <summary>Mit welchem Anteil der Reglerstaerke die VERKLEINERTEN Stufen glaetten; die volle
        ''' Groesse bekommt die ganze.
        '''
        ''' Gegen den DNG-Konverter gemessen bleibt dort im groben Band (Wolken von einigen Punkten)
        ''' mehr stehen als im feinen. Mit voller Staerke auf allen Stufen nahm unser Filter die
        ''' Wolken fast ganz weg (bei 25 blieb ein Fuenftel statt drei Fuenftel), und das Bild
        ''' wirkte wachsig. Auch mit einem Viertel liegt das grobe Band noch etwas unter dem der
        ''' Referenz; weniger aendert daran kaum etwas, weil die volle Groesse es mitglaettet.</summary>
        Private Const MultiScaleCoarseWeight As Single = 0.25F

        ''' <summary>Die Kennlinie des Reglers im angepassten Verfahren: Schwelle = Faktor mal
        ''' Rauschen, Faktor = Scale mal Regler hoch Power (siehe AdaptiveNoiseEpsilonTable).</summary>
        Private Const AdaptiveNoiseStrengthScale As Single = 2.08F
        Private Const AdaptiveNoiseStrengthPower As Double = 0.55

        ''' <summary>Wie weit der Detail-Regler die Schwelle in Zeichnung senkt.
        '''
        ''' WIE: die Schwelle eines Bildpunkts wird durch 1 + t * (Streuung / Schwelle)^2 geteilt. In
        ''' flachen Flaechen liegt die Streuung beim Rauschen und damit unter der Schwelle, das Quadrat
        ''' haelt t dort klein; wo die Umgebung deutlich mehr streut, faellt die Schwelle, und der
        ''' Filter laesst stehen. t waechst mit Detail hoch drei und Staerke zum Quadrat.
        '''
        ''' WARUM SO: gemessen am DNG-Konverter tut Detail von 0 bis 50 fast nichts und von 50 bis
        ''' 100 vor allem an Zeichnung (bei Luminanz 50 dort von 37 auf 47 Prozent des feinen
        ''' Rauschens, im Flachen nur von 27 auf 31). Bis zum 2026-10-27 mischte der Regler nach dem
        ''' Glaetten das Original zurueck, mit fester Schwelle von 16 Grauwerten; feine Struktur
        ''' verschiebt die Glaettung aber nur um wenige, und er war kaum zu sehen. Die Staerke steht
        ''' dabei, weil die Schwelle bei schwacher Glaettung klein ist und dieselbe Streuung dort als
        ''' viel mehr Zeichnung zaehlte: ohne sie holte Detail 100 bei Luminanz 25 auch im Flachen
        ''' ein Drittel des Rauschens zurueck.</summary>
        Private Const GuidedDetailReach As Single = 2.0F

        Private Shared Function GuidedDetailTexture(amount As Single, detail As Single) As Single
            Dim d = Clamp(detail, 0, 1)
            Dim a = Clamp(amount, 0, 1)
            Return GuidedDetailReach * d * d * d * a * a
        End Function

        ''' <summary>Der angepasste Fuehrungsfilter ueber mehrere Groessen.
        '''
        ''' WARUM: der Filter mittelt in einem Fenster von neun Punkten. Nach dem Demosaic ist
        ''' Kamerarauschen aber grob und wolkig, und diese Wolken sind groesser als das Fenster - sie
        ''' bleiben stehen, oder man macht das Fenster so gross, dass die Zeichnung mitgeht. Im
        ''' Vergleich mit einem freien RAW-Entwickler mit Wavelet-Entrauschen blieb bei uns genau
        ''' das uebrig (FALLEN_UND_ENTSCHEIDUNGEN.md).
        '''
        ''' WIE: das Bild wird zweimal auf die halbe Kante verkleinert. Auf der kleinsten Stufe ist
        ''' eine Wolke ein feines Korn, und derselbe Filter erreicht sie. Von grob nach fein wird dann
        ''' jeweils nur die KORREKTUR der groeberen Stufe (entrauscht minus vorher) vergroessert und
        ''' auf die feinere gelegt, bevor diese selbst geglaettet wird. Jede Stufe schaetzt ihr
        ''' Rauschprofil an sich selbst: nach dem Verkleinern IST dort weniger feines Rauschen, und
        ''' eine von der vollen Groesse uebernommene Schwelle glaettete zu stark.
        '''
        ''' Anders als die Schrumpfung ueber mehrere Groessen, die fuer die Helligkeit verworfen ist,
        ''' bleibt der Filter auf jeder Stufe kantenerhaltend: wo die Umgebung eine Kante traegt,
        ''' aendert er nichts, und die Korrektur ist dort null.</summary>
        Private Shared Function ApplyMultiScaleGuidedNoiseReduction(source As SKBitmap, amount As Single,
                                                                    detail As Single,
                                                                    Optional coverage As SKBitmap = Nothing) As SKBitmap
            Dim pyramid = New List(Of SKBitmap) From {source}
            ' Die Deckkraft des Originals je Stufe, wenn <source> aufgefuellt ist (ApplyOnFilled).
            Dim covers = New List(Of SKBitmap) From {coverage}
            Try
                For level = 1 To MultiScaleGuidedLevels
                    Dim previous = pyramid(level - 1)
                    If Math.Min(previous.Width, previous.Height) < 2 * MultiScaleGuidedMinEdge Then Exit For
                    Dim half = DownsampleHalf(previous)
                    If half Is Nothing Then Exit For
                    pyramid.Add(half)
                    covers.Add(If(coverage Is Nothing, Nothing, DownsampleHalf(covers(level - 1))))
                Next

                Dim denoised As SKBitmap = Nothing
                For level = pyramid.Count - 1 To 0 Step -1
                    Dim input = pyramid(level)
                    Dim corrected As SKBitmap = Nothing
                    If denoised IsNot Nothing Then
                        corrected = AddCoarseCorrection(input, denoised, pyramid(level + 1))
                        denoised.Dispose()
                        denoised = Nothing
                        input = corrected
                    End If
                    Try
                        ' Der Detail-Regler gilt auf jeder Stufe: auch eine grobe Wolke ist auf der
                        ' kleinsten Stufe Zeichnung, wenn ihre Umgebung mehr streut als das Rauschen.
                        denoised = ApplyGuidedNoiseReduction(input, If(level = 0, amount, amount * MultiScaleCoarseWeight),
                                                             detail, adaptive:=True, coverage:=covers(level))
                    Finally
                        corrected?.Dispose()
                    End Try
                Next
                Return denoised
            Finally
                For i = 1 To pyramid.Count - 1
                    pyramid(i).Dispose()
                    If i < covers.Count Then covers(i)?.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Halbe Kantenlaenge, je vier Bildpunkte gemittelt. Bei ungerader Kante zaehlt die
        ''' letzte Zeile oder Spalte allein.</summary>
        Private Shared Function DownsampleHalf(source As SKBitmap) As SKBitmap
            Dim srcBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return Nothing
                Dim w = source.Width, h = source.Height
                Dim hw = (w + 1) \ 2, hh = (h + 1) \ 2
                Dim result = New SKBitmap(hw, hh, source.ColorType, source.AlphaType)
                Dim dStride = result.RowBytes
                Dim dstBuf = New Byte(dStride * hh - 1) {}
                ForEachRow(hw, hh,
                    Sub(y)
                        For x = 0 To hw - 1
                            Dim sr = 0, sg = 0, sb = 0, sa = 0, n = 0
                            For dy = 0 To 1
                                Dim yy = 2 * y + dy
                                If yy >= h Then Continue For
                                For dx = 0 To 1
                                    Dim xx = 2 * x + dx
                                    If xx >= w Then Continue For
                                    Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                                    ReadUnpremultiplied(srcBuf, yy * stride + xx * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                    sr += cr : sg += cg : sb += cb : sa += a : n += 1
                                Next
                            Next
                            WritePremultiplied(dstBuf, y * dStride + x * 4, ri, gi, bi, ai,
                                               CByte((sr + n \ 2) \ n), CByte((sg + n \ 2) \ n), CByte((sb + n \ 2) \ n),
                                               (sa + n \ 2) \ n)
                        Next
                    End Sub)
                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), dstBuf.Length)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
            End Try
        End Function

        ''' <summary>Legt die Korrektur einer halb so grossen Stufe auf die feinere: (entrauscht minus
        ''' vorher), zweifach vergroessert mit bilinearer Abtastung. Alpha bleibt das der feinen Stufe.</summary>
        Private Shared Function AddCoarseCorrection(fine As SKBitmap, coarseDenoised As SKBitmap,
                                                    coarseOriginal As SKBitmap) As SKBitmap
            Dim fineBuf As Byte() = Nothing, denBuf As Byte() = Nothing, origBuf As Byte() = Nothing
            Dim fStride, ri, gi, bi, ai As Integer
            Dim dStride, dri, dgi, dbi, dai As Integer
            Dim oStride, ori, ogi, obi, oai As Integer
            Dim fLen = 0, dLen = 0, oLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(fine, fineBuf, fLen, fStride, ri, gi, bi, ai) OrElse
                   Not TryRentRgbaLikeBuffer(coarseDenoised, denBuf, dLen, dStride, dri, dgi, dbi, dai) OrElse
                   Not TryRentRgbaLikeBuffer(coarseOriginal, origBuf, oLen, oStride, ori, ogi, obi, oai) Then
                    Return CloneBitmap(fine)
                End If
                Dim cw = coarseOriginal.Width, ch = coarseOriginal.Height
                Dim diffR = New Single(cw * ch - 1) {}
                Dim diffG = New Single(cw * ch - 1) {}
                Dim diffB = New Single(cw * ch - 1) {}
                For y = 0 To ch - 1
                    For x = 0 To cw - 1
                        Dim dr As Integer, dg As Integer, db As Integer, da As Integer
                        Dim orr As Integer, og As Integer, ob As Integer, oa As Integer
                        ReadUnpremultiplied(denBuf, y * dStride + x * 4, dri, dgi, dbi, dai, dr, dg, db, da)
                        ReadUnpremultiplied(origBuf, y * oStride + x * 4, ori, ogi, obi, oai, orr, og, ob, oa)
                        Dim i = y * cw + x
                        diffR(i) = dr - orr
                        diffG(i) = dg - og
                        diffB(i) = db - ob
                    Next
                Next

                Dim w = fine.Width, h = fine.Height
                Dim result = New SKBitmap(w, h, fine.ColorType, fine.AlphaType)
                Dim dstBuf = New Byte(fLen - 1) {}
                ForEachRow(w, h,
                    Sub(y)
                        ' Mitte eines feinen Bildpunkts in Koordinaten der groben Stufe.
                        Dim v = (y + 0.5F) / 2.0F - 0.5F
                        Dim y0 = CInt(Math.Floor(v))
                        Dim ty = v - y0
                        Dim yA = Math.Min(ch - 1, Math.Max(0, y0))
                        Dim yB = Math.Min(ch - 1, Math.Max(0, y0 + 1))
                        For x = 0 To w - 1
                            Dim u = (x + 0.5F) / 2.0F - 0.5F
                            Dim x0 = CInt(Math.Floor(u))
                            Dim tx = u - x0
                            Dim xA = Math.Min(cw - 1, Math.Max(0, x0))
                            Dim xB = Math.Min(cw - 1, Math.Max(0, x0 + 1))
                            Dim i00 = yA * cw + xA, i01 = yA * cw + xB, i10 = yB * cw + xA, i11 = yB * cw + xB
                            Dim w00 = (1.0F - tx) * (1.0F - ty), w01 = tx * (1.0F - ty), w10 = (1.0F - tx) * ty, w11 = tx * ty
                            Dim addR = diffR(i00) * w00 + diffR(i01) * w01 + diffR(i10) * w10 + diffR(i11) * w11
                            Dim addG = diffG(i00) * w00 + diffG(i01) * w01 + diffG(i10) * w10 + diffG(i11) * w11
                            Dim addB = diffB(i00) * w00 + diffB(i01) * w01 + diffB(i10) * w10 + diffB(i11) * w11
                            Dim o = y * fStride + x * 4
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            ReadUnpremultiplied(fineBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                            WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                                               ClampToByte(cr + addR), ClampToByte(cg + addG), ClampToByte(cb + addB), a)
                        Next
                    End Sub)
                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), fLen)
                Return result
            Finally
                ReturnPooledBuffer(fineBuf)
                ReturnPooledBuffer(denBuf)
                ReturnPooledBuffer(origBuf)
            End Try
        End Function

        ''' <summary>Eine Kachel des detailerhaltenden Filters, samt ihrem Rand.
        '''
        ''' Der Ablauf ist der Fuehrungsfilter in seiner einfachen Form: aus Mittelwert und Varianz
        ''' der Umgebung entsteht je Bildpunkt eine Gerade (a, b), die das Bild auf sich selbst
        ''' abbildet. Wo die Varianz gross gegen die Schwelle ist, geht a gegen eins und das Bild
        ''' bleibt; wo sie klein ist, geht a gegen null und es bleibt der Mittelwert. Die Geraden
        ''' selbst werden noch einmal gemittelt, sonst stuenden ihre Spruenge als Kanten im
        ''' Ergebnis.</summary>
        Private Shared Sub GuidedTile(srcBuf As Byte(), dstBuf As Byte(), stride As Integer,
                                      ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                      imageWidth As Integer, imageHeight As Integer,
                                      tileLeft As Integer, tileTop As Integer,
                                      epsTable As Single(), texture As Single)
            Dim innerRight = Math.Min(tileLeft + GuidedTileEdge, imageWidth)
            Dim innerBottom = Math.Min(tileTop + GuidedTileEdge, imageHeight)
            Dim left = Math.Max(0, tileLeft - GuidedMargin)
            Dim top = Math.Max(0, tileTop - GuidedMargin)
            Dim right = Math.Min(imageWidth, innerRight + GuidedMargin)
            Dim bottom = Math.Min(imageHeight, innerBottom + GuidedMargin)
            Dim w = right - left, h = bottom - top
            If w <= 0 OrElse h <= 0 Then Return

            ' ALLE ZWISCHENBILDER SIND GELIEHEN, und das ist kein Feinschliff. Eine Kachel mit Rand
            ' misst 274 mal 274, ein Gleitkomma-Zwischenbild davon 300 KB. Neu angelegt entstuenden
            ' je Kachel zehn davon als Muell, und weil bis zu zwoelf Kacheln nebeneinander laufen,
            ' an jedem Reglerschritt zig Megabyte - der Aufraeumer haette dann mehr zu tun als der
            ' Filter.
            '
            ' WER LEIHT, BEKOMMT MEHR ALS BESTELLT: die Laenge des geliehenen Feldes ist groesser
            ' oder gleich der angeforderten. Keine Schleife hier darf deshalb ueber .Length laufen,
            ' sondern nur ueber n - genau daran ist schon ein Puffer im Bestand haengengeblieben.
            Dim n = w * h
            Dim luma = PlanePool(Of Single).Rent(n)
            ' Die beiden FARBABSTAENDE zur Helligkeit. Sie werden mitgeglaettet, und zwar mit
            ' derselben Gerade: der Gauss-Weg daneben nahm beim Ziehen des Helligkeitsreglers das
            ' Farbrauschen mit (gemessen 64 Prozent am Anschlag), weil er alle Kanaele gleich
            ' weichzeichnet. Ohne diesen Schritt blieben die bunten Sprenkel stehen, und der Regler
            ' taete ploetzlich weniger als vorher. Fuer starkes Farbrauschen bleibt der eigene Regler
            ' zustaendig - der greift tiefer.
            Dim chromaR = PlanePool(Of Single).Rent(n)
            Dim chromaB = PlanePool(Of Single).Rent(n)
            Dim meanI = PlanePool(Of Single).Rent(n)
            Dim meanSquares = PlanePool(Of Single).Rent(n)
            Dim aCoef = PlanePool(Of Single).Rent(n)
            Dim bCoef = PlanePool(Of Single).Rent(n)
            Dim meanChromaR = PlanePool(Of Single).Rent(n)
            Dim meanChromaB = PlanePool(Of Single).Rent(n)
            ' Der waagerechte Zwischenschritt der Fenstermittel. EINER fuer alle sechs Durchlaeufe:
            ' er ist nach jedem verbraucht.
            Dim scratch = PlanePool(Of Single).Rent(n)
            Try
            For y = 0 To h - 1
                Dim row = (top + y) * stride
                Dim at = y * w
                For x = 0 To w - 1
                    Dim o = row + (left + x) * 4
                    Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                    ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                    ' Rec.601, dieselbe Gewichtung wie im Farbrausch-Weg daneben.
                    Dim y601 = CSng(0.299 * cr + 0.587 * cg + 0.114 * cb)
                    luma(at + x) = y601
                    chromaR(at + x) = cr - y601
                    chromaB(at + x) = cb - y601
                Next
            Next

            ' Die QUADRATE brauchen kein eigenes Bild: sie werden in ihr Ziel geschrieben und dort
            ' gleich gemittelt. Ein Puffer weniger, und einer ist hier 300 KB.
            For i = 0 To n - 1
                meanSquares(i) = luma(i) * luma(i)
            Next
            BoxMean(meanSquares, meanSquares, scratch, w, h, GuidedRadius)
            BoxMean(luma, meanI, scratch, w, h, GuidedRadius)

            For i = 0 To n - 1
                Dim variance = meanSquares(i) - meanI(i) * meanI(i)
                If variance < 0.0F Then variance = 0.0F
                ' Die Schwelle der HELLIGKEIT DER UMGEBUNG, nicht des einzelnen Bildpunkts: der
                ' traegt das Rauschen selbst und spraenge sonst zwischen zwei Tabellenfeldern hin und her.
                Dim eps = epsTable(Math.Min(255, Math.Max(0, CInt(meanI(i)))))
                ' Der Detail-Regler: wo die Umgebung mehr streut als die Schwelle, sinkt sie (siehe
                ' GuidedDetailReach).
                If texture > 0.0F AndAlso eps > 0.0F Then
                    Dim ratio = variance / eps
                    eps /= 1.0F + texture * ratio * ratio
                End If
                Dim a = variance / (variance + eps)
                aCoef(i) = a
                bCoef(i) = (1.0F - a) * meanI(i)
            Next
            ' Die Mittel der Geraden ueberschreiben die Bilder, aus denen sie entstanden sind:
            ' meanI und meanSquares werden ab hier nicht mehr gelesen. Zwei Puffer weniger.
            Dim meanA = meanI
            Dim meanB = meanSquares
            BoxMean(aCoef, meanA, scratch, w, h, GuidedRadius)
            BoxMean(bCoef, meanB, scratch, w, h, GuidedRadius)
            BoxMean(chromaR, meanChromaR, scratch, w, h, GuidedRadius)
            BoxMean(chromaB, meanChromaB, scratch, w, h, GuidedRadius)

            For y = tileTop To innerBottom - 1
                Dim row = y * stride
                Dim at = (y - top) * w - left
                For x = tileLeft To innerRight - 1
                    Dim i = at + x
                    Dim before = luma(i)
                    Dim a = meanA(i)
                    Dim after = a * before + meanB(i)
                    Dim shift = after - before
                    Dim o = row + x * 4
                    Dim cr As Integer, cg As Integer, cb As Integer, al As Integer
                    ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, al)

                    ' Die Farbe folgt derselben Gerade: wo geglaettet wird, wandert auch der
                    ' Farbabstand auf seinen Umgebungsmittelwert zu.
                    Dim mix = 1.0F - a
                    Dim newChromaR = chromaR(i) + (meanChromaR(i) - chromaR(i)) * mix
                    Dim newChromaB = chromaB(i) + (meanChromaB(i) - chromaB(i)) * mix
                    Dim newLuma = before + shift
                    Dim newR = newLuma + newChromaR
                    Dim newB = newLuma + newChromaB
                    ' Gruen bleibt nicht uebrig, es FOLGT: aus der Helligkeitsgleichung, sonst
                    ' verschoebe sich die Helligkeit gegenueber dem, was gerade gerechnet wurde.
                    Dim newG = (newLuma - 0.299F * newR - 0.114F * newB) / 0.587F

                    WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                                       ClampToByte(newR), ClampToByte(newG), ClampToByte(newB), al)
                Next
            Next
            Finally
                PlanePool(Of Single).Return(luma)
                PlanePool(Of Single).Return(chromaR)
                PlanePool(Of Single).Return(chromaB)
                PlanePool(Of Single).Return(meanI)
                PlanePool(Of Single).Return(meanSquares)
                PlanePool(Of Single).Return(aCoef)
                PlanePool(Of Single).Return(bCoef)
                PlanePool(Of Single).Return(meanChromaR)
                PlanePool(Of Single).Return(meanChromaB)
                PlanePool(Of Single).Return(scratch)
            End Try
        End Sub

        ''' <summary>Mittelwert ueber ein quadratisches Fenster, in zwei Durchlaeufen: erst waagerecht,
        ''' dann senkrecht. Das Fenster WANDERT (ein Wert kommt hinzu, einer faellt weg), die Kosten
        ''' haengen deshalb nicht am Radius. Am Rand zaehlt nur, was da ist - ein gespiegelter Rand
        ''' waere hier falsch, denn die Kachel liest ihren echten Rand ohnehin mit.
        '''
        ''' ZIEL UND ZWISCHENSPEICHER KOMMEN VON AUSSEN, statt hier zu entstehen: der Aufrufer leiht
        ''' sie einmal und benutzt sie sechsmal. <paramref name="target"/> darf dieselbe Flaeche sein
        ''' wie <paramref name="values"/> - der waagerechte Durchlauf liest die Quelle fertig, bevor
        ''' der senkrechte ins Ziel schreibt. <paramref name="scratch"/> darf es NICHT.
        '''
        ''' Alle drei duerfen laenger sein als width*height (geliehene Felder sind das oft); gerechnet
        ''' wird nur ueber die angegebenen Masse.</summary>
        Private Shared Sub BoxMean(values As Single(), target As Single(), scratch As Single(),
                                   width As Integer, height As Integer, radius As Integer)
            Dim horizontal = scratch
            For y = 0 To height - 1
                Dim row = y * width
                Dim sum = 0.0F
                Dim count = 0
                For x = 0 To Math.Min(radius, width - 1)
                    sum += values(row + x) : count += 1
                Next
                For x = 0 To width - 1
                    horizontal(row + x) = sum / count
                    Dim add = x + radius + 1
                    If add < width Then sum += values(row + add) : count += 1
                    Dim drop = x - radius
                    If drop >= 0 Then sum -= values(row + drop) : count -= 1
                Next
            Next

            Dim result = target
            For x = 0 To width - 1
                Dim sum = 0.0F
                Dim count = 0
                For y = 0 To Math.Min(radius, height - 1)
                    sum += horizontal(y * width + x) : count += 1
                Next
                For y = 0 To height - 1
                    result(y * width + x) = sum / count
                    Dim add = y + radius + 1
                    If add < height Then sum += horizontal(add * width + x) : count += 1
                    Dim drop = y - radius
                    If drop >= 0 Then sum -= horizontal(drop * width + x) : count -= 1
                Next
            Next
        End Sub

        Private Shared Function ApplyNoiseReduction(source As SKBitmap, amount As Single, Optional detail As Single = 0) As SKBitmap
            Dim sigma = 0.25F + Clamp(amount, 0, 1) * 2.2F
            ' Rand fortgesetzt (GaussianClamped), auf ein geleertes Ziel. Mit durchsichtigem Rand
            ' wurde der Bildrand durchscheinend (in der Ecke Alpha 101) und bei einem als deckend
            ' markierten Foto dunkel; das traf auch Struktur, Gluehen und den Filter "weich", die
            ' hierueber weichzeichnen.
            Dim blurred = GaussianClamped(source, sigma)

            ' Detail 0 = reines Weichzeichnen wie bisher (bitgenau der frühere Rückgabewert).
            Dim d = Clamp(detail, 0, 1)
            If d <= 0 Then Return blurred

            ' Kantenerhalt: wo Original und Weichzeichnung stark abweichen (= eine Kante), das Original
            ' anteilig zurückmischen. Flache, verrauschte Flächen bleiben geglättet.
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing, blurBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim bStride, bri, bgi, bbi, bai As Integer
            Dim sLen = 0, bLen = 0
            Dim dstBuf As Byte() = Nothing
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) OrElse
               Not TryRentRgbaLikeBuffer(blurred, blurBuf, bLen, bStride, bri, bgi, bbi, bai) Then
                blurred.Dispose()
                Return result
            End If
            dstBuf = PlanePool(Of Byte).Rent(sLen)
            If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
            Dim w = source.Width, h = source.Height

            ForEachRow(w, h,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim bRow = y * bStride
                    For x = 0 To w - 1
                        Dim o = rowOffset + x * 4
                        Dim bo = bRow + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                        Dim lr As Integer, lg As Integer, lb As Integer, la As Integer
                        ReadUnpremultiplied(blurBuf, bo, bri, bgi, bbi, bai, lr, lg, lb, la)
                        Dim diff = Math.Abs(cr - lr) + Math.Abs(cg - lg) + Math.Abs(cb - lb)
                        Dim mask = Clamp(diff / 48.0F, 0, 1) * d
                        WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                            ClampToByte(lr + (cr - lr) * mask),
                            ClampToByte(lg + (cg - lg) * mask),
                            ClampToByte(lb + (cb - lb) * mask), a)
                    Next
                End Sub)

            Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
            blurred.Dispose()
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(blurBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Der Wert an Position <paramref name="mid"/> der sortierten Fensterwerte, gelesen aus dem
        ''' Histogramm: der kleinste Tonwert, bis zu dem mehr als <paramref name="mid"/> Werte liegen. Das ist
        ''' exakt das, was `sortierteListe(mid)` liefert - nur ohne die Liste und ohne das Sortieren.</summary>
        Private Shared Function HistogramMedian(histogram As Integer(), mid As Integer) As Byte
            Dim running As Integer = 0
            For v As Integer = 0 To 255
                running += histogram(v)
                If running > mid Then Return CByte(v)
            Next
            Return 255
        End Function

        ''' <summary>Der Median auf einer vormultiplizierten Rgba8888-Ebene (so liegen Objekte vor),
        ''' zeilenweise auf allen Kernen. Anders als der Weg fuer Bgra8888 rechnet er auf den
        ''' ENTmultiplizierten Werten, mit genau der Umrechnung von GetPixel und SetPixel
        ''' (UnpremultiplyByte, PremultiplyByte), damit halb durchsichtige Punkte gespeicherter
        ''' Bearbeitungen Bit fuer Bit gleich bleiben. False bei jedem anderen Format.
        '''
        ''' Ein Punkt mit Deckkraft 0 wird immer zu vier Nullen, gleich was der Median seiner Nachbarn
        ''' ergibt: die Deckkraft bleibt, und sie multipliziert jede Farbe weg. Sein Median wird deshalb
        ''' nicht gesucht, und links und rechts vom Gedeckten rechnet die Zeile gar nicht. Als NACHBAR
        ''' zaehlt er dagegen mit, mit der Farbe, die GetPixel dort liest (Schwarz).
        '''
        ''' Je Zeile liegen nur die Zeilen des Fensters und die Ausgabezeile im Speicher, kein Feld in
        ''' Bildgroesse.</summary>
        Private Shared Function TryMedianOnObjectLayer(source As SKBitmap, result As SKBitmap, radius As Integer) As Boolean
            If source.ColorType <> SKColorType.Rgba8888 OrElse source.AlphaType <> SKAlphaType.Premul Then Return False
            Dim sourcePixels = source.GetPixels()
            Dim resultPixels = result.GetPixels()
            If sourcePixels = IntPtr.Zero OrElse resultPixels = IntPtr.Zero Then Return False
            Dim w = source.Width
            Dim h = source.Height
            Dim sourceStride = source.RowBytes
            Dim resultStride = result.RowBytes
            Dim used = w * 4
            Dim unpremultiply = _unpremultiplyTable.Value

            ForEachRow(w, h,
                Sub(y)
                    Dim output = Buffers.ArrayPool(Of Byte).Shared.Rent(used)
                    Dim window = Buffers.ArrayPool(Of Byte).Shared.Rent(used * (2 * radius + 1))
                    Try
                        Dim target = IntPtr.Add(resultPixels, y * resultStride)
                        Array.Clear(output, 0, used)
                        Marshal.Copy(IntPtr.Add(sourcePixels, y * sourceStride), window, 0, used)
                        Dim first = 0
                        While first < w AndAlso window(first * 4 + 3) = 0
                            first += 1
                        End While
                        If first = w Then
                            Marshal.Copy(output, 0, target, used)
                            Return
                        End If
                        Dim last = w - 1
                        While window(last * 4 + 3) = 0
                            last -= 1
                        End While

                        ' Die Zeilen des Fensters, entmultipliziert, soweit das Fenster reicht. Das
                        ' vierte Byte bleibt die Deckkraft.
                        Dim yFrom = Math.Max(0, y - radius)
                        Dim rows = Math.Min(h - 1, y + radius) - yFrom + 1
                        Dim xFrom = Math.Max(0, first - radius)
                        Dim xTo = Math.Min(w - 1, last + radius)
                        For k As Integer = 0 To rows - 1
                            Dim start = k * used + xFrom * 4
                            Marshal.Copy(IntPtr.Add(sourcePixels, (yFrom + k) * sourceStride + xFrom * 4), window, start, (xTo - xFrom + 1) * 4)
                            For o As Integer = start To k * used + xTo * 4 Step 4
                                Dim level = CInt(window(o + 3)) * 256
                                window(o) = unpremultiply(level + window(o))
                                window(o + 1) = unpremultiply(level + window(o + 1))
                                window(o + 2) = unpremultiply(level + window(o + 2))
                            Next
                        Next

                        Dim histR = New Integer(255) {}
                        Dim histG = New Integer(255) {}
                        Dim histB = New Integer(255) {}
                        Dim count As Integer = 0
                        Dim centerRow = (y - yFrom) * used
                        ' Startfenster ohne seine letzte Spalte; die kommt beim ersten Punkt dazu.
                        For xx As Integer = xFrom To Math.Min(w - 1, first + radius - 1)
                            For k As Integer = 0 To rows - 1
                                Dim o = k * used + xx * 4
                                histR(window(o)) += 1
                                histG(window(o + 1)) += 1
                                histB(window(o + 2)) += 1
                            Next
                            count += rows
                        Next
                        For x As Integer = first To last
                            Dim leaving = x - radius - 1
                            If x > first AndAlso leaving >= 0 Then
                                For k As Integer = 0 To rows - 1
                                    Dim o = k * used + leaving * 4
                                    histR(window(o)) -= 1
                                    histG(window(o + 1)) -= 1
                                    histB(window(o + 2)) -= 1
                                Next
                                count -= rows
                            End If
                            Dim entering = x + radius
                            If entering <= w - 1 Then
                                For k As Integer = 0 To rows - 1
                                    Dim o = k * used + entering * 4
                                    histR(window(o)) += 1
                                    histG(window(o + 1)) += 1
                                    histB(window(o + 2)) += 1
                                Next
                                count += rows
                            End If

                            Dim c = x * 4
                            Dim a = window(centerRow + c + 3)
                            If a = 0 Then Continue For
                            Dim mid = count \ 2
                            output(c) = PremultiplyByte(HistogramMedian(histR, mid), a)
                            output(c + 1) = PremultiplyByte(HistogramMedian(histG, mid), a)
                            output(c + 2) = PremultiplyByte(HistogramMedian(histB, mid), a)
                            output(c + 3) = a
                        Next
                        Marshal.Copy(output, 0, target, used)
                    Finally
                        Buffers.ArrayPool(Of Byte).Shared.Return(window)
                        Buffers.ArrayPool(Of Byte).Shared.Return(output)
                    End Try
                End Sub)
            result.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Kantenerhaltender Medianfilter - echte Rauschunterdrückung statt gleichmäßigem
        ''' Weichzeichnen.
        ''' Das Fenster wandert als HISTOGRAMM mit: beim Schritt nach rechts wird nur die austretende Spalte
        ''' ab- und die eintretende zugezählt, statt für jedes Pixel alle (2r+1)² Werte neu einzusammeln und
        ''' zu sortieren. Die vorherige Fassung baute pro Pixel drei Listen auf und rief `List.Sort` -
        ''' bei Radius 3 also 49 Elemente, sortiert, 2,56 Millionen Mal. Das war die Zähigkeit, die man an
        ''' den Reglern für Rauschreduzierung und Staub/Kratzer gespürt hat.
        ''' Der Median ist exakt, das Ergebnis daher BITGLEICH zur alten Fassung - kein Kompromiss auf
        ''' Kosten der Bildqualität.</summary>
        Private Shared Function ApplyMedianBlur(source As SKBitmap, amount As Single) As SKBitmap
            Dim clamped = Clamp(amount, 0, 1)
            Dim radius = Math.Max(1, CInt(Math.Round(1 + clamped * 2)))
            Dim w = source.Width
            Dim h = source.Height
            Dim result = New SKBitmap(w, h, source.ColorType, source.AlphaType)
            Dim rWindow As New List(Of Byte)()
            Dim gWindow As New List(Of Byte)()
            Dim bWindow As New List(Of Byte)()

            Dim srcBuf As Byte() = Nothing
            Dim stride As Integer = 0
            If TryBorrowBgraBuffer(source, srcBuf, stride) Then
                Dim dstBuf = New Byte(srcBuf.Length - 1) {}
                ' Jede Zeile bekommt eigene Histogramme - parallel dürfen sie nicht geteilt werden.
                ForEachRow(w, h, Sub(y)
                                     Dim histB = New Integer(255) {}
                                     Dim histG = New Integer(255) {}
                                     Dim histR = New Integer(255) {}
                                     Dim count As Integer = 0
                                     Dim rowOffset = y * stride
                                     Dim yFrom = Math.Max(0, y - radius)
                                     Dim yTo = Math.Min(h - 1, y + radius)

                                     ' Startfenster für x = 0 aufbauen; danach nur noch verschieben.
                                     For xx As Integer = 0 To Math.Min(w - 1, radius)
                                         For yy As Integer = yFrom To yTo
                                             Dim oo = yy * stride + xx * 4
                                             histB(srcBuf(oo)) += 1
                                             histG(srcBuf(oo + 1)) += 1
                                             histR(srcBuf(oo + 2)) += 1
                                             count += 1
                                         Next
                                     Next

                                     For x As Integer = 0 To w - 1
                                         If x > 0 Then
                                             Dim leaving = x - radius - 1
                                             If leaving >= 0 Then
                                                 For yy As Integer = yFrom To yTo
                                                     Dim oo = yy * stride + leaving * 4
                                                     histB(srcBuf(oo)) -= 1
                                                     histG(srcBuf(oo + 1)) -= 1
                                                     histR(srcBuf(oo + 2)) -= 1
                                                     count -= 1
                                                 Next
                                             End If
                                             Dim entering = x + radius
                                             If entering <= w - 1 Then
                                                 For yy As Integer = yFrom To yTo
                                                     Dim oo = yy * stride + entering * 4
                                                     histB(srcBuf(oo)) += 1
                                                     histG(srcBuf(oo + 1)) += 1
                                                     histR(srcBuf(oo + 2)) += 1
                                                     count += 1
                                                 Next
                                             End If
                                         End If

                                         Dim centerO = rowOffset + x * 4
                                         Dim mid = count \ 2
                                         dstBuf(centerO) = HistogramMedian(histB, mid)
                                         dstBuf(centerO + 1) = HistogramMedian(histG, mid)
                                         dstBuf(centerO + 2) = HistogramMedian(histR, mid)
                                         dstBuf(centerO + 3) = srcBuf(centerO + 3)
                                     Next
                                 End Sub)
                CommitBgraBuffer(result, dstBuf)
                Return result
            End If

            If TryMedianOnObjectLayer(source, result, radius) Then Return result

            For y As Integer = 0 To h - 1
                For x As Integer = 0 To w - 1
                    rWindow.Clear() : gWindow.Clear() : bWindow.Clear()
                    Dim alpha = source.GetPixel(x, y).Alpha
                    For yy As Integer = Math.Max(0, y - radius) To Math.Min(h - 1, y + radius)
                        For xx As Integer = Math.Max(0, x - radius) To Math.Min(w - 1, x + radius)
                            Dim c = source.GetPixel(xx, yy)
                            rWindow.Add(c.Red)
                            gWindow.Add(c.Green)
                            bWindow.Add(c.Blue)
                        Next
                    Next
                    rWindow.Sort() : gWindow.Sort() : bWindow.Sort()
                    Dim mid = rWindow.Count \ 2
                    result.SetPixel(x, y, New SKColor(rWindow(mid), gWindow(mid), bWindow(mid), alpha))
                Next
            Next

            Return result
        End Function

        ''' <summary>Lokaler Kontrast (Unschaerfemaske) - Grundlage der Struktur. Die Klarheit lief
        ''' frueher auch hier durch und hat seit ihrem Umbau einen eigenen Weg, siehe ApplyClarity.
        '''
        ''' Lief bis ueber GetPixel/SetPixel, also mit einem P/Invoke JE PIXEL. Gemessen
        ''' kostete Klarheit dadurch 4,3 s bei 6,3 MP - waehrend die gesamte verschmolzene Farbkette
        ''' 17 ms braucht. Jetzt ueber geliehene Puffer und ForEachRow, wie der Rest der Pipeline.
        '''
        ''' WICHTIG fuer die Bitgleichheit: GetPixel ENTpremultipliziert und SetPixel premultipliziert
        ''' wieder (gemessen: gespeichert (100,50,25,128) liefert GetPixel (199,100,50,128)).
        ''' Ein naiver Umbau auf Rohbytes wuerde deshalb bei teiltransparenten Pixeln ANDERE Ergebnisse
        ''' liefern. Das Verhalten ist unten exakt nachgebildet.</summary>
        ''' <remarks>ZWEI MESSPUNKTE, weil die Stufe zwei ganz verschiedene Dinge tut: eine
        ''' Weichzeichnung des ganzen Bildes (Skia, separierbar, Sigma hoechstens 2,45) und danach
        ''' das Verrechnen beider Bilder ueber alle Bildpunkte. Klarheit und Struktur waren mit
        ''' zusammen 325 ms der groesste Posten der Kette, nachdem die Koernung erledigt war
        ''' (gemessen) - und ohne diese Teilung ist nicht zu sagen, welche Haelfte das ist. Beide Aufrufer teilen sich die Namen; die Summe steht im Protokoll.</remarks>
        Private Shared Function ApplyLocalContrast(source As SKBitmap, blurSigma As Single, amount As Single, strengthMultiplier As Single) As SKBitmap
            Using blurred = PerformanceTraceService.Measure(
                "Pixel: Lokalkontrast Unschaerfe", Function() ApplyNoiseReduction(source, blurSigma / 8.0F))
                Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)

                ' GELIEHEN STATT NEU: drei Felder in Bildgroesse je Aufruf, und die Stufe laeuft
                ' zweimal je Render. Frisch angelegt sind das bei 9,85 Megapixeln rund 156 MB auf
                ' dem Large Object Heap - siehe TryRentRgbaLikeBuffer. Das Ergebnis bleibt bitgleich.
                Dim srcBuf As Byte() = Nothing, blurBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
                Dim sStride, bStride, ri, gi, bi, ai As Integer
                Dim bri, bgi, bbi, bai As Integer
                Dim sLen = 0, bLen = 0
                Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, sStride, ri, gi, bi, ai) OrElse
                   Not TryRentRgbaLikeBuffer(blurred, blurBuf, bLen, bStride, bri, bgi, bbi, bai) Then
                    Return result
                End If

                dstBuf = PlanePool(Of Byte).Rent(sLen)
                ' Ein geliehenes Feld ist nicht genullt. Die Schleife unten beschreibt je Bildpunkt
                ' alle vier Bytes, also bleibt hoechstens die ZEILENAUFFUELLUNG stehen - die gibt es
                ' bei Bgra8888/Rgba8888 normalerweise nicht, und wenn doch, wird sie hier geraeumt.
                If sStride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
                Dim factor = amount * strengthMultiplier
                Dim width = source.Width

                ' Der Messpunkt umschliesst die Schleife UND die Kopie zurueck ins Bitmap. Vorher lag
                ' er nur um die Schleife, und dadurch fehlten in der Rechnung "Unschaerfe plus
                ' Verrechnen gegen die ganze Stufe" rund 60 ms - genau die Belegungen und die
                ' Kopiererei, um die es hier geht.
                PerformanceTraceService.Measure("Pixel: Lokalkontrast Verrechnen",
                    Sub()
                ForEachRow(width, source.Height,
                    Sub(y)
                        Dim so = y * sStride
                        Dim bo = y * bStride
                        For x = 0 To width - 1
                            Dim o = so + x * 4
                            Dim p = bo + x * 4
                            Dim a = srcBuf(o + ai)
                            If a = 0 Then
                                dstBuf(o) = 0 : dstBuf(o + 1) = 0 : dstBuf(o + 2) = 0 : dstBuf(o + 3) = 0
                                Continue For
                            End If

                            ' Entpremultiplizieren wie GetPixel es tut - sonst weicht das Ergebnis
                            ' bei teiltransparenten Pixeln vom bisherigen Verhalten ab.
                            Dim cr As Integer, cg As Integer, cb As Integer
                            Dim br As Integer, bg As Integer, bb As Integer
                            If a = 255 Then
                                cr = srcBuf(o + ri) : cg = srcBuf(o + gi) : cb = srcBuf(o + bi)
                                br = blurBuf(p + bri) : bg = blurBuf(p + bgi) : bb = blurBuf(p + bbi)
                            Else
                                cr = Math.Min(255, srcBuf(o + ri) * 255 \ a)
                                cg = Math.Min(255, srcBuf(o + gi) * 255 \ a)
                                cb = Math.Min(255, srcBuf(o + bi) * 255 \ a)
                                Dim ba = blurBuf(p + bai)
                                If ba = 0 Then
                                    br = 0 : bg = 0 : bb = 0
                                Else
                                    br = Math.Min(255, blurBuf(p + bri) * 255 \ ba)
                                    bg = Math.Min(255, blurBuf(p + bgi) * 255 \ ba)
                                    bb = Math.Min(255, blurBuf(p + bbi) * 255 \ ba)
                                End If
                            End If

                            Dim nr = ClampToByte(cr + (cr - br) * factor)
                            Dim ng = ClampToByte(cg + (cg - bg) * factor)
                            Dim nb = ClampToByte(cb + (cb - bb) * factor)

                            If a <> 255 Then
                                ' Zurueck nach premultipliziert, wie SetPixel es tut.
                                nr = CByte(Math.Min(CInt(a), CInt(nr) * a \ 255))
                                ng = CByte(Math.Min(CInt(a), CInt(ng) * a \ 255))
                                nb = CByte(Math.Min(CInt(a), CInt(nb) * a \ 255))
                            End If

                            dstBuf(o + ri) = nr
                            dstBuf(o + gi) = ng
                            dstBuf(o + bi) = nb
                            dstBuf(o + ai) = a
                        Next
                    End Sub)
                        ' sLen, NICHT dstBuf.Length: das geliehene Feld ist meist groesser als
                        ' angefordert, und eine Kopie ueber seine volle Laenge schriebe ueber das
                        ' Bitmap hinaus.
                        Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                    End Sub)

                Return result
                Finally
                    ReturnPooledBuffer(srcBuf)
                    ReturnPooledBuffer(blurBuf)
                    ReturnPooledBuffer(dstBuf)
                End Try
            End Using
        End Function

        ''' <summary>Reichweite der Klarheit als Anteil der KURZEN Bildseite. An der Bildgroesse und
        ''' nicht in Bildpunkten, damit Vorschau und Export dieselbe Wirkung zeigen.</summary>
        Private Const ClarityRadiusShare As Double = 0.015

        Private Shared Function ClarityRadius(width As Integer, height As Integer, shortEdge As Double) As Double
            Return Math.Max(1.0, If(shortEdge > 0, shortEdge, Math.Min(width, height)) * ClarityRadiusShare)
        End Function

        ''' <summary>Der Radius der Fenstermittel in Feldern. Bei einem Bild mit Transparenz nicht gerundet:
        ''' jeder Strich aendert dort die gedeckte Flaeche ein wenig, und die Klarheit spraenge mit dem
        ''' naechsten ganzen Radius im ganzen Bild.</summary>
        Private Shared Function ClarityBoxRadius(radius As Double, factor As Integer, shortEdge As Double) As Double
            Return Math.Max(1.0, If(shortEdge > 0, radius / factor, Math.Round(radius / factor)))
        End Function

        ''' <summary>Schwelle des Fuehrungsfilters, als Varianz auf der Skala 0 bis 1. Kleiner schont
        ''' harte Kanten staerker, hebt aber auch weniger an. Gemessen bei Klarheit +50 an einer Kante
        ''' 50 gegen 190: 0,01 ergab einen Lichthof von 4 Tonwerten, 0,02 von 6,7, 0,05 von 13.</summary>
        Private Const ClarityEdgeEpsilon As Single = 0.02F

        ''' <summary>Verstaerkung der Plus-Seite. Der Fuehrungsfilter laesst harte Kanten aus und wirkt
        ''' deshalb bei gleicher Zahl zurueckhaltender als ein Gauss. Die Minus-Seite bleibt bei 1:
        ''' darueber kehrte sich die Mitteltonstruktur bei starken Werten um.</summary>
        Private Const ClarityPositiveGain As Single = 1.5F

        ''' <summary>Klarheit: Kontrast der Mitteltoene in einer BREITEN Umgebung, ohne Saeume an
        ''' harten Kanten.
        '''
        ''' FRUEHER eine Unschaerfemaske mit Sigma 1,6 bis 2,45 Bildpunkten, also im Radius eines
        ''' Schaerfefilters. Gemessen (Klarheit +50, Rauschen 16, Entrauschen 100) hob sie den
        ''' Rauschfehler von 16,3 auf 27,7 Tonwerte, zog an einer harten Kante einen Hof von 62
        ''' Tonwerten und war von der Struktur kaum zu unterscheiden. Ein breiter Gauss behob das
        ''' Rauschen (19,7), zog aber einen sichtbaren dunklen Hof von 29 Bildpunkten um helle Motive.
        '''
        ''' JETZT ein Fuehrungsfilter auf der Helligkeit als Basis: er folgt harten Kanten und
        ''' glaettet nur, was darunter liegt. Die Differenz Helligkeit minus Basis wird, auf die
        ''' Mitteltoene gewichtet, auf alle drei Kanaele addiert. Gerechnet wird die Basis auf einer
        ''' verkleinerten Fassung und bilinear hochgezogen - bei dieser Reichweite geht dabei nichts
        ''' verloren, und die Kosten haengen nicht am Radius.
        '''
        ''' Die Reichweite von mehreren Dutzend Bildpunkten passt nicht in den Rand des
        ''' Ausschnittwegs der Maskenebenen; LayerAdjustmentsAreCropSafe nimmt die Klarheit deshalb
        ''' aus.
        '''
        ''' <paramref name="shortEdge"/>: die kurze Kante der gedeckten Flaeche bei einem Bild mit
        ''' Transparenz (ImageProcessorTransparentExtent.vb), 0 nimmt die des Bilds.</summary>
        Private Shared Function ApplyClarity(source As SKBitmap, amount As Single, Optional shortEdge As Double = 0) As SKBitmap
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return source
            Dim gain = If(strength > 0, strength * ClarityPositiveGain, strength)
            Dim width = source.Width, height = source.Height
            Dim result = New SKBitmap(width, height, source.ColorType, source.AlphaType)

            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If stride <> width * 4 Then Array.Clear(dstBuf, 0, sLen)

                ' Verkleinern: je Feld der Mittelwert der Helligkeit (0 bis 1). Der Faktor haelt
                ' rund vier Felder im Radius, das reicht fuer eine glatte Basis.
                Dim radius = ClarityRadius(width, height, shortEdge)
                Dim factor = Math.Max(1, CInt(Math.Floor(radius / 4.0)))
                Dim smallWidth = (width + factor - 1) \ factor
                Dim smallHeight = (height + factor - 1) \ factor
                Dim small(smallWidth * smallHeight - 1) As Single
                ForEachRow(smallWidth, smallHeight,
                    Sub(sy)
                        Dim yEnd = Math.Min(height, (sy + 1) * factor)
                        For sx = 0 To smallWidth - 1
                            Dim xEnd = Math.Min(width, (sx + 1) * factor)
                            Dim sum = 0.0
                            Dim count = 0
                            For y = sy * factor To yEnd - 1
                                Dim row = y * stride
                                For x = sx * factor To xEnd - 1
                                    Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                                    ReadUnpremultiplied(srcBuf, row + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                    sum += 0.299 * cr + 0.587 * cg + 0.114 * cb
                                    count += 1
                                Next
                            Next
                            small(sy * smallWidth + sx) = CSng(sum / (count * 255.0))
                        Next
                    End Sub)

                Dim coefA As Single() = Nothing, coefB As Single() = Nothing
                ClarityCoefficients(small, smallWidth, smallHeight, ClarityBoxRadius(radius, factor, shortEdge), coefA, coefB)

                ForEachRow(width, height,
                    Sub(y)
                        Dim fy = Math.Max(0.0, Math.Min(smallHeight - 1, (y + 0.5) / factor - 0.5))
                        Dim y0 = CInt(Math.Floor(fy))
                        Dim y1 = Math.Min(smallHeight - 1, y0 + 1)
                        Dim ty = CSng(fy - y0)
                        Dim row = y * stride
                        For x = 0 To width - 1
                            Dim fx = Math.Max(0.0, Math.Min(smallWidth - 1, (x + 0.5) / factor - 0.5))
                            Dim x0 = CInt(Math.Floor(fx))
                            Dim x1 = Math.Min(smallWidth - 1, x0 + 1)
                            Dim tx = CSng(fx - x0)
                            Dim i00 = y0 * smallWidth + x0, i01 = y0 * smallWidth + x1
                            Dim i10 = y1 * smallWidth + x0, i11 = y1 * smallWidth + x1
                            Dim baseA = (coefA(i00) * (1 - tx) + coefA(i01) * tx) * (1 - ty) +
                                        (coefA(i10) * (1 - tx) + coefA(i11) * tx) * ty
                            Dim baseB = (coefB(i00) * (1 - tx) + coefB(i01) * tx) * (1 - ty) +
                                        (coefB(i10) * (1 - tx) + coefB(i11) * tx) * ty

                            Dim o = row + x * 4
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                            Dim luma = CSng((0.299 * cr + 0.587 * cg + 0.114 * cb) / 255.0)
                            Dim baseLuma = baseA * luma + baseB
                            ' Mitteltoene voll, Tiefen und Lichter auslaufend.
                            Dim t = 2.0F * baseLuma - 1.0F
                            Dim weight = Math.Max(0.0F, 1.0F - t * t)
                            Dim delta = (luma - baseLuma) * gain * weight * 255.0F
                            WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                                               ClampToByte(cr + delta), ClampToByte(cg + delta), ClampToByte(cb + delta), a)
                        Next
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Die Geraden der Klarheit auf dem verkleinerten Raster: Fuehrungsfilter mit sich
        ''' selbst als Fuehrung, a = Varianz / (Varianz + eps), beide Koeffizienten noch einmal
        ''' gemittelt. Eigene Funktion, weil der Weg ueber die Grafikkarte das Raster dort mittelt und
        ''' hier weiterrechnet.</summary>
        Friend Shared Sub ClarityCoefficients(small As Single(), smallWidth As Integer, smallHeight As Integer,
                                              boxRadius As Double, ByRef coefA As Single(), ByRef coefB As Single())
                ' Fuehrungsfilter mit sich selbst als Fuehrung: a = Varianz / (Varianz + eps).
                Dim cellCount = small.Length
                Dim scratch(cellCount - 1) As Single
                Dim meanI(cellCount - 1) As Single
                Dim corrI(cellCount - 1) As Single
                Dim mean = Sub(values As Single(), target As Single())
                               If boxRadius = Math.Floor(boxRadius) Then
                                   BoxMean(values, target, scratch, smallWidth, smallHeight, CInt(boxRadius))
                               Else
                                   FractionalBoxMean(values, smallWidth, smallHeight, boxRadius).CopyTo(target, 0)
                               End If
                           End Sub
                mean(small, meanI)
                For k = 0 To cellCount - 1
                    corrI(k) = small(k) * small(k)
                Next
                mean(corrI, corrI)
                coefA = New Single(cellCount - 1) {}
                coefB = New Single(cellCount - 1) {}
                For k = 0 To cellCount - 1
                    Dim variance = Math.Max(0.0F, corrI(k) - meanI(k) * meanI(k))
                    coefA(k) = variance / (variance + ClarityEdgeEpsilon)
                    coefB(k) = meanI(k) - coefA(k) * meanI(k)
                Next
                mean(coefA, coefA)
                mean(coefB, coefB)
        End Sub

        ''' Anders als Clarity (breiter, kantenerhaltender Mitteltonkontrast): Structure
        ''' arbeitet auf einem festen, kleinen Blur-Radius (feine Textur/Detailkontrast) - vorher rief
        ''' diese Funktion nur ApplyClarity mit abgeschwächter Stärke auf und war dadurch visuell nicht
        ''' von Clarity unterscheidbar, nur schwächer.
        Private Shared Function ApplyStructure(source As SKBitmap, amount As Single) As SKBitmap
            Dim clamped = Clamp(amount, -1, 1)
            ' blurSigma muss über ApplyNoiseReduction einen effektiven Gauß-Sigma > ~1.0 ergeben, sonst
            ' ist SkiaSharps CreateBlur praktisch ein No-Op und Structure wirkungslos (Original minus
            ' unveränderte "Weichzeichnung" = 0). 1.2 lag darunter und machte den Regler tot; 3.6 ergibt
            ' effektiv ~1.24 - klar wirksam, aber weiter kleinerer Radius als Clarity (feinere Textur).
            Return ApplyLocalContrast(source, 3.6F, clamped, 2.4F)
        End Function

        ''' <summary>Dunst: positiv fuegt Dunst hinzu (<see cref="ApplyAddedHaze"/>), negativ entfernt
        ''' ihn (<see cref="ApplyDehaze"/>). Beide wirken oertlich.
        ''' <paramref name="inputKey"/> nennt das Eingangsbild (HazeInputKey, ImageProcessorHazeState.vb),
        ''' Nothing rechnet alles neu. <paramref name="area"/>: nicht leer, wenn das Bild Transparenz hat;
        ''' dann zaehlt nur, was deckt (ImageProcessorTransparentHaze.vb).</summary>
        Private Shared Function ApplyHaze(source As SKBitmap, amount As Single,
                                          Optional inputKey As String = Nothing,
                                          Optional area As TransparentEdgeArea = Nothing) As SKBitmap
            Dim strength = Clamp(amount, -1, 1)
            ' Mit Transparenz auf dem Ausschnitt um das, was deckt; die Kanten bleiben die der Flaeche.
            If Not area.IsEmpty AndAlso Not CoversWholeImage(area.Bounds, source.Width, source.Height) Then
                Return ApplyOnCrop(source, area.Bounds, Function(crop) ApplyHaze(crop, amount, inputKey, area.OnOwnCrop()))
            End If
            If Math.Abs(strength) <= 0.001F Then Return source
            If strength < 0 Then Return ApplyDehaze(source, -strength, inputKey, area)
            Return ApplyAddedHaze(source, strength, inputKey, area)
        End Function

        ' ── Dunst hinzufuegen ──────────────────────────────────────────────────────────────────
        '
        ' BIS HIERHER ein gleichmaessiges Anheben zum Weiss hin (Faktor 0,45 bei vollem Regler):
        ' gegen den DNG-Konverter gemessen an 95 Bildern doppelt so stark wie das Referenzprogramm
        ' und in den Tiefen dreimal so stark (bei Dunst entfernen -25 hob es die dunkelsten 2 % um
        ' 14,3 Oklab-Stufen, die Referenz um 3,7). Die Referenz legt den Schleier dorthin, wo schon
        ' Dunst ist: in die Ferne und auf helle, wenig bunte Flaechen.
        '
        ' Das Verfahren ist das Dunstmodell vorwaerts gerechnet: je Zelle das Mittel des kleinsten
        ' Kanals der Bildpunkte, relativ zum Dunstlicht, im Minimum ueber 5 mal 5 Zellen (sonst
        ' laesen die Luecken in Gras oder Laub als klar) und weichgezeichnet ueber ein Zehntel der
        ' kurzen Kante, ergibt die Karte des hinzugefuegten Dunstes. Danach geht jeder Bildpunkt
        ' ein Stueck zum Schleier, der die Helligkeit des Dunstlichts hat. Seine Farbe ist
        ' die des Dunstlichts als Median der dunstigsten 0,17 Prozent; die Referenz
        ' folgt mit ihrem Schleier dem Dunstlicht (Reglereichung/ergebnisse/dunstfarbe.txt: dE00
        ' der Wirkung bei -100 im Median von 8,52 auf 7,45, an farbigem Dunstlicht von 9,98 auf 8,01).
        '
        ' GEMISCHT wird auf den Gammawerten hoch AddedHazePower: darin liegen dunkle Werte naeher am
        ' Schleier, und die Tiefen heben sich so wenig mehr als die Mitten, wie bei der Referenz
        ' (gemischt auf den Gammawerten selbst hob es die Tiefen doppelt so weit wie die Mitten).
        ' Ein Grundanteil wirkt ueberall, die Karte legt den Rest dazu. Die Werte sind gegen den
        ' DNG-Konverter gesucht (Diagnostics/Reglereichung/dunst_modell.py): Abstand der Wirkung
        ' bei -100, -50, -25 von 15,9, 9,6, 5,5 auf rund 10,5, 5,1, 2,7.
        Private Const AddedHazeFloor As Double = 0.5
        ''' Die Skala der Karte, gehoert zum Aussehen des Dunstes und ist deshalb eine Konstante; die
        ''' Reglereichung verstellt sie nur ausdruecklich ueber <see cref="AddedHazeScaleOverride"/>
        ''' (Messschalter REGLER_DUNST_SKALA, ab Werk NaN).
        Private Const AddedHazeScaleValue As Double = 4.0
        Private Shared AddedHazeScaleOverride As Double = Double.NaN
        Private Shared ReadOnly Property AddedHazeScale As Double
            Get
                Return If(Double.IsNaN(AddedHazeScaleOverride), AddedHazeScaleValue, AddedHazeScaleOverride)
            End Get
        End Property
        Private Const AddedHazeExponent As Double = 1.3
        Private Const AddedHazeLight As Double = 0.7
        Private Const AddedHazeCeiling As Double = 0.97
        Private Const AddedHazeGreying As Double = 0.25
        Private Const AddedHazePower As Double = 0.3
        Private Const AddedHazePatch As Integer = 2
        Private Const AddedHazeBlurFraction As Double = 0.1
        Private Const AddedHazeGuideEpsilon As Double = 0.01
        ' Die Farbe des Schleiers: 1 die Farbe des gemessenen Dunstlichts als Mittel der dunstigsten
        ' 0,1 Prozent (DehazeAtmosphere), nur fuer die Reglereichung; 2 dieselbe als Median der
        ' dunstigsten 0,17 Prozent (AddedHazeMedianAtmosphere), so rechnet die Anwendung. Das Mittel bleibt als Messvariante: eine kleine
        ' helle farbige Flaeche zieht es (Lichterkette, Bluete), den Median nicht.
        Private Const AddedHazeVeilMean As Integer = 1
        Private Const AddedHazeVeilMedian As Integer = 2
        ''' Nur fuer die Reglereichung (Messschalter REGLER_DUNST_FARBE), in der Anwendung immer -1:
        ''' 1 nimmt das Mittel statt des Medians, damit sich beide an denselben Stellungen messen lassen.
        Private Shared AddedHazeVeilOverride As Integer = -1
        ' Nur fuer den Median: Anteil der dunstigsten Zellen und Umgebung des dunkelsten
        ' Kanals als Anteil der langen Kante.
        Private Const AddedHazeMedianFraction As Double = 0.0017
        Private Const AddedHazeMedianPatchFraction As Double = 0.005

        Private Shared Function ApplyAddedHaze(source As SKBitmap, amount As Single,
                                               inputKey As String, area As TransparentEdgeArea) As SKBitmap
            Dim strength = Math.Max(0.0, Math.Min(1.0, CDbl(amount)))
            If strength <= 0.001 Then Return source
            Dim width = source.Width, height = source.Height
            Dim result = New SKBitmap(width, height, source.ColorType, source.AlphaType)
            If width <= 0 OrElse height <= 0 Then Return result

            Dim srcBuf As Byte() = Nothing
            Dim dstBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If stride <> width * 4 Then Array.Clear(dstBuf, 0, sLen)

                ' Alles bis zur Karte haengt nicht an der Staerke und bleibt fuer dasselbe Eingangsbild liegen.
                Dim stateKey = HazeStateKey(inputKey, "+", onGpu:=False)
                Dim state = TakeHazeState(Of AddedHazeState)(stateKey)
                If state Is Nothing Then
                    Dim cellsWide, cellsHigh As Integer
                    Dim lowR As Double() = Nothing, lowG As Double() = Nothing, lowB As Double() = Nothing
                    Dim lowOwn As Double() = Nothing
                    Dim coverage As HazeCoverage = Nothing
                    If Not area.IsEmpty Then
                        CoveredHazeCellMeans(srcBuf, stride, ri, gi, bi, ai, width, height, area, cellsWide, cellsHigh, lowR, lowG, lowB, lowOwn, coverage)
                    Else
                        HazeCellMeans(srcBuf, stride, ri, gi, bi, ai, width, height, cellsWide, cellsHigh, lowR, lowG, lowB, lowOwn)
                    End If
                    state = BuildAddedHazeState(lowR, lowG, lowB, lowOwn, cellsWide, cellsHigh, coverage)
                    RememberHazeState(stateKey, state)
                End If
                Dim lw = state.Width, lh = state.Height
                Dim veil = state.Veil
                Dim lightFactor = state.LightFactor
                Dim map = state.Map

                Dim powLut(255) As Double
                For v = 0 To 255
                    powLut(v) = Math.Pow(v / 255.0, AddedHazePower)
                Next
                Dim amountPow = Math.Pow(strength, AddedHazeExponent)
                Dim localBuf = srcBuf, localDst = dstBuf, localStride = stride
                ForEachRow(width, height,
                    Sub(y)
                        Dim fy = Math.Max(0.0, Math.Min(lh - 1.0, (y + 0.5) * lh / height - 0.5))
                        Dim y0 = CInt(Math.Floor(fy)), y1 = Math.Min(lh - 1, y0 + 1)
                        Dim wy = fy - y0
                        Dim rowOffset = y * localStride
                        For x = 0 To width - 1
                            Dim fx = Math.Max(0.0, Math.Min(lw - 1.0, (x + 0.5) * lw / width - 0.5))
                            Dim x0 = CInt(Math.Floor(fx)), x1 = Math.Min(lw - 1, x0 + 1)
                            Dim wx = fx - x0
                            Dim haze = (map(y0 * lw + x0) * (1 - wx) + map(y0 * lw + x1) * wx) * (1 - wy) +
                                       (map(y1 * lw + x0) * (1 - wx) + map(y1 * lw + x1) * wx) * wy
                            haze = Math.Max(0.0, haze) * lightFactor
                            Dim added = Math.Min(1.0 - Math.Exp(-amountPow * (AddedHazeFloor + AddedHazeScale * haze)), AddedHazeCeiling)
                            Dim keep = 1.0 - AddedHazeGreying * added * strength
                            Dim o = rowOffset + x * 4
                            Dim cr, cg, cb, a As Integer
                            ReadUnpremultiplied(localBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                            Dim ur = powLut(cr) * (1 - added) + veil(0) * added
                            Dim ug = powLut(cg) * (1 - added) + veil(1) * added
                            Dim ub = powLut(cb) * (1 - added) + veil(2) * added
                            Dim mean = 0.25 * ur + 0.5 * ug + 0.25 * ub
                            WritePremultiplied(localDst, o, ri, gi, bi, ai,
                                               AddedHazeChannel(mean + (ur - mean) * keep),
                                               AddedHazeChannel(mean + (ug - mean) * keep),
                                               AddedHazeChannel(mean + (ub - mean) * keep), a)
                        Next
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Ein Kanal aus dem Mischraum (Gammawert hoch AddedHazePower) zurueck in ein Byte.</summary>
        Private Shared Function AddedHazeChannel(u As Double) As Byte
            Return ClampToByte(Math.Pow(Math.Max(0.0, Math.Min(1.0, u)), 1.0 / AddedHazePower) * 255.0)
        End Function

        ''' <summary>Die Karte des hinzugefuegten Dunstes auf der verkleinerten Kopie, dazu der Schleier
        ''' im Mischraum (je Kanal) und der Faktor aus der Helligkeit des Dunstlichts, mit dem die
        ''' Karte je Bildpunkt malgenommen wird. Eigene Funktion, weil der Weg ueber die Grafikkarte
        ''' die Zellmittel dort bildet und hier weiterrechnet.
        ''' <paramref name="coverage"/>: die Deckung je Zelle bei einem Bild mit Transparenz, sonst
        ''' Nothing (ImageProcessorTransparentHaze.vb).</summary>
        Private Shared Function AddedHazeMap(lowR As Double(), lowG As Double(), lowB As Double(), lowOwn As Double(),
                                            lw As Integer, lh As Integer, ByRef veil As Double(),
                                            ByRef lightFactor As Double, Optional coverage As HazeCoverage = Nothing) As Double()
            Dim count = lw * lh
            Dim weight = HazeCellWeights(coverage)
            Dim shortCells = If(coverage Is Nothing, Math.Min(lw, lh), coverage.ShortCells)
            Dim atmR, atmG, atmB As Double
            DehazeAtmosphere(lowR, lowG, lowB, lw, lh, atmR, atmG, atmB, weight, shortCells)
            Dim linR = SrgbToLinear(atmR), linG = SrgbToLinear(atmG), linB = SrgbToLinear(atmB)
            ' Der kleinste Kanal je Zelle relativ zum Dunstlicht, im Licht gerechnet.
            Dim darkest = Math.Max(0.0001, Math.Min(linR, Math.Min(linG, linB)))
            Dim relative(count - 1) As Double
            ForEachRow(lw, lh,
                Sub(y)
                    For i = y * lw To (y + 1) * lw - 1
                        relative(i) = Math.Max(0.0, Math.Min(1.0, SrgbToLinear(lowOwn(i)) / darkest))
                    Next
                End Sub)
            ExcludeFromMinimum(relative, weight)
            Dim map = MinFilter(relative, lw, lh, AddedHazePatch)
            Dim sigma = AddedHazeBlurFraction * shortCells
            If sigma >= 0.5 Then
                Dim blurRadius = HazeRadius(sigma, weight)
                Dim weightMean = If(weight Is Nothing, Nothing, BoxMean(weight, lw, lh, blurRadius))
                For pass = 1 To 3
                    map = WeightedBoxMean(map, weight, weightMean, lw, lh, blurRadius)
                Next
            End If
            Dim guide(count - 1) As Double
            For i = 0 To count - 1
                guide(i) = (lowR(i) + lowG(i) + lowB(i)) / 3.0
            Next
            map = GuidedFilter(guide, map, lw, lh, 2, AddedHazeGuideEpsilon, weight)
            ExtendIntoEmptyCells(map, weight, lw, lh)

            Dim brightness = Math.Max(0.0001, (linR + linG + linB) / 3.0)
            ' Der Schleier in der Farbe des gemessenen Dunstlichts, auf die Helligkeit des
            ' Dunstlichts (Mittel der dunstigsten 0,1 Prozent) gebracht.
            Dim tone = If(AddedHazeVeilOverride = AddedHazeVeilMean, New Double() {linR, linG, linB},
                          AddedHazeMedianAtmosphere(lowR, lowG, lowB, lw, lh, weight,
                                                    If(coverage Is Nothing, Math.Max(lw, lh), coverage.LongCells)))
            Dim toneScale = brightness / Math.Max(0.0001, (tone(0) + tone(1) + tone(2)) / 3.0)
            Dim linearVeil(2) As Double
            For c = 0 To 2
                linearVeil(c) = Math.Max(0.0001, tone(c)) * toneScale
            Next
            lightFactor = Math.Pow((linearVeil(0) + linearVeil(1) + linearVeil(2)) / 3.0, AddedHazeLight)
            veil = New Double(2) {}
            For c = 0 To 2
                veil(c) = Math.Pow(LinearToSrgb(Math.Min(1.0, linearVeil(c))), AddedHazePower)
            Next
            Return map
        End Function

        ''' <summary>Fuer den Schleier (AddedHazeVeilMedian): das Dunstlicht im Licht als
        ''' Median je Kanal der dunstigsten Zellen (hoechster dunkelster Kanal, erodiert ueber
        ''' AddedHazeMedianPatchFraction der langen Kante, Anteil AddedHazeMedianFraction).</summary>
        Private Shared Function AddedHazeMedianAtmosphere(lowR As Double(), lowG As Double(), lowB As Double(),
                                                          lw As Integer, lh As Integer, weight As Double(),
                                                          longCells As Double) As Double()
            Dim count = lw * lh
            Dim linear(2)() As Double
            For c = 0 To 2
                linear(c) = New Double(count - 1) {}
            Next
            Dim minChannel(count - 1) As Double
            ForEachRow(lw, lh,
                Sub(y)
                    For i = y * lw To (y + 1) * lw - 1
                        linear(0)(i) = SrgbToLinear(lowR(i))
                        linear(1)(i) = SrgbToLinear(lowG(i))
                        linear(2)(i) = SrgbToLinear(lowB(i))
                        minChannel(i) = Math.Min(linear(0)(i), Math.Min(linear(1)(i), linear(2)(i)))
                    Next
                End Sub)
            ExcludeFromMinimum(minChannel, weight)
            Dim patch = HazeRadius(longCells * AddedHazeMedianPatchFraction, weight)
            Dim dark = MinFilter(minChannel, lw, lh, patch)
            Dim taken = Math.Max(1, CInt(Math.Ceiling(CountedHazeCells(count, weight) * AddedHazeMedianFraction)))
            Dim order = HaziestCells(dark, taken, weight)
            Dim result(2) As Double
            For c = 0 To 2
                Dim channel = linear(c)
                Dim values = order.Select(Function(i) channel(i)).OrderBy(Function(v) v).ToArray()
                Dim middle = values.Length \ 2
                result(c) = If(values.Length Mod 2 = 1, values(middle), (values(middle - 1) + values(middle)) / 2.0)
            Next
            Return result
        End Function

        Private Shared Function SrgbToLinear(v As Double) As Double
            Return If(v <= 0.04045, v / 12.92, Math.Pow((v + 0.055) / 1.055, 2.4))
        End Function

        Private Shared Function LinearToSrgb(v As Double) As Double
            v = Math.Max(0.0, Math.Min(1.0, v))
            Return If(v <= 0.0031308, 12.92 * v, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055)
        End Function

        ''' <summary>Schritt 1 von ApplyDehaze und ApplyAddedHaze: die verkleinerte Kopie als
        ''' Flaechenmittel (Werte 0 bis 1), hoechstens DehazeWorkMaxDimension Punkte Kante. In
        ''' <paramref name="lowOwn"/> je Zelle das Mittel des kleinsten Kanals der Bildpunkte.</summary>
        Private Shared Sub HazeCellMeans(buf As Byte(), stride As Integer, ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                         width As Integer, height As Integer, ByRef lw As Integer, ByRef lh As Integer,
                                         ByRef lowR As Double(), ByRef lowG As Double(), ByRef lowB As Double(),
                                         ByRef lowOwn As Double())
            Dim scale = Math.Min(1.0, DehazeWorkMaxDimension / CDbl(Math.Max(width, height)))
            Dim cw = Math.Max(1, CInt(Math.Round(width * scale)))
            Dim ch = Math.Max(1, CInt(Math.Round(height * scale)))
            Dim count = cw * ch
            Dim r(count - 1) As Double, g(count - 1) As Double, b(count - 1) As Double, own(count - 1) As Double
            ForEachRow(cw, ch,
                Sub(ly)
                    Dim y0 = CInt(CLng(ly) * height \ ch)
                    Dim y1 = Math.Max(y0 + 1, CInt(CLng(ly + 1) * height \ ch))
                    For lx = 0 To cw - 1
                        Dim x0 = CInt(CLng(lx) * width \ cw)
                        Dim x1 = Math.Max(x0 + 1, CInt(CLng(lx + 1) * width \ cw))
                        Dim sr = 0L, sg = 0L, sb = 0L, so = 0L, n = 0L
                        For y = y0 To y1 - 1
                            Dim rowOffset = y * stride
                            For x = x0 To x1 - 1
                                Dim cr, cg, cb, a As Integer
                                ReadUnpremultiplied(buf, rowOffset + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                                sr += cr : sg += cg : sb += cb : so += Math.Min(cr, Math.Min(cg, cb)) : n += 1
                            Next
                        Next
                        Dim i = ly * cw + lx
                        r(i) = sr / (255.0 * n) : g(i) = sg / (255.0 * n) : b(i) = sb / (255.0 * n) : own(i) = so / (255.0 * n)
                    Next
                End Sub)
            lw = cw : lh = ch
            lowR = r : lowG = g : lowB = b : lowOwn = own
        End Sub

        ' ── Dunst entfernen ────────────────────────────────────────────────────────────────────
        '
        ' BIS 0.9.49 war das eine GLOBALE Kontrastspreizung um Mittelgrau mit festem Abzug: bei
        ' vollem Regler landete alles unter rund 47 von 255 auf Schwarz, die Tiefen soffen ab, ob im
        ' Bild Dunst lag oder nicht (Nutzerbefund). Dunst ist aber OERTLICH: ein Schleier aus dem
        ' Licht der Atmosphaere, der mit der Entfernung zunimmt. Ein klarer, dunkler Vordergrund
        ' traegt keinen und darf nichts abbekommen.
        '
        ' Das Verfahren: in jedem Bereich zeigt der dunkelste Wert (ueber die drei Kanaele und eine
        ' kleine Umgebung), wie viel Schleier darauf liegt - ohne Dunst hat fast jede Umgebung
        ' irgendwo einen sehr dunklen Kanal. Daraus die Durchlaessigkeit t je Bereich, dazu das
        ' Licht des Dunstes A aus den dunstigsten Stellen, und zurueckgerechnet wird
        ' J = (I - A) / t + A. Wo kein Dunst ist, ist t = 1 und J = I.
        '
        ' GESCHAETZT wird auf einer Kopie mit hoechstens DehazeWorkMaxDimension Punkten Kante,
        ' angewandt auf voller Aufloesung. Die Reichweite ist ein ANTEIL der Bildkante, damit die
        ' verkleinerte Vorschau beim Ziehen dasselbe zeigt wie der Export. Die Durchlaessigkeit wird
        ' mit einem kantenerhaltenden Filter geglaettet (am Grauwert des Bildes gefuehrt), sonst
        ' saesse an jeder Horizontlinie ein Saum.
        '
        ' Die TIEFEN laufen weich aus statt hart auf Schwarz: was die Rechnung unter DehazeToe
        ' draengt, wird exponentiell gegen null gefuehrt. Und t hat eine Untergrenze - bei dichtem
        ' Dunst wuerde das 8-Bit-Bild sonst bis zur Stufenbildung gespreizt.
        Private Const DehazeWorkMaxDimension As Integer = 512
        Private Const DehazePatchFraction As Double = 0.015
        Private Const DehazeGuideFraction As Double = 0.04
        Private Const DehazeGuideEpsilon As Double = 0.001
        Private Const DehazeMaxOmega As Double = 0.95
        Private Const DehazeMinTransmission As Double = 0.2
        Private Const DehazeToe As Double = 0.04
        Private Const DehazeBrightestFraction As Double = 0.001
        ' Unterhalb dieser Helligkeit (Anteil 0 bis 1) laeuft die Wirkung weich aus, siehe ApplyDehaze.
        ' Bis 0.9.72 0,4: gegen den DNG-Konverter dunkelte die Referenz bei +100 die dunkelsten 2 %
        ' um 5,1 Oklab-Stufen ab, wir um 0,9. Mit 0,25 und dem Schwarzpunkt unten 3,8, das Mittel
        ' des Bildes -7,0 gegen -7,2 der Referenz (vorher -5,4).
        Private Const DehazeShadowProtection As Double = 0.25
        ' Schwarzpunkt bei vollem Regler (Anteil 0 bis 1), nach der oertlichen Rechnung fuer das ganze
        ' Bild. Klare dunkle Flaechen haben eine Durchlaessigkeit nahe 1 und blieben sonst stehen; die
        ' Referenz dunkelt auch sie ab, am staerksten in den Tiefen (Diagnostics/Reglereichung/
        ' dunst_modell.py). Zusammen mit dem Schutz von 0,25 dunkelt das einen klaren dunklen
        ' Vordergrund bei vollem Regler um gut die Haelfte ab, aber kein Punkt saeuft ab; das war der
        ' Kern des Nutzerbefunds, der zum oertlichen Verfahren gefuehrt hat. Bewusst naeher an der
        ' Referenz als am alten Waechter (Abstand an 57 Bildern 11,4 gegen 12,2 mit Schutz 0,4 ohne
        ' Schwarzpunkt). 0,04 lag im Abstand gleichauf und wuerde die Tiefen noch weiter druecken.
        Private Const DehazeBlackPoint As Double = 0.02
        ' Kein Punkt wird dunkler als dieser Anteil seines Ausgangswerts, bei vollem Regler; bei
        ' halbem Regler entsprechend die Haelfte des Abstands zu 1. Eine gleichmaessig graue Flaeche
        ' ohne wirklich dunkle Stelle sieht fuer die Schaetzung wie Dunst aus - das ist die bekannte
        ' Schwaeche des Verfahrens, und ohne diese Grenze fiele genau sie in die Tiefen.
        Private Const DehazeDarkeningFloor As Double = 0.6

        Private Shared Function ApplyDehaze(source As SKBitmap, amount As Single, inputKey As String, area As TransparentEdgeArea) As SKBitmap
            Dim strength = Math.Max(0.0, Math.Min(1.0, CDbl(amount)))
            If strength <= 0.001 Then Return source
            Dim width = source.Width, height = source.Height
            Dim result = New SKBitmap(width, height, source.ColorType, source.AlphaType)
            If width <= 0 OrElse height <= 0 Then Return result

            Dim srcBuf As Byte() = Nothing
            Dim dstBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If stride <> width * 4 Then Array.Clear(dstBuf, 0, sLen)

                ' 1. Verkleinerte Kopie als Flaechenmittel, Werte 0 bis 1.
                '    Sie und alles, was nicht an der Staerke haengt, bleibt fuer dasselbe Eingangsbild liegen.
                Dim stateKey = HazeStateKey(inputKey, "-", onGpu:=False)
                Dim state = TakeHazeState(Of DehazeState)(stateKey)
                If state Is Nothing Then
                    Dim cellsWide, cellsHigh As Integer
                    Dim lowR As Double() = Nothing, lowG As Double() = Nothing, lowB As Double() = Nothing
                    Dim lowOwn As Double() = Nothing
                    Dim coverage As HazeCoverage = Nothing
                    If Not area.IsEmpty Then
                        CoveredHazeCellMeans(srcBuf, stride, ri, gi, bi, ai, width, height, area, cellsWide, cellsHigh, lowR, lowG, lowB, lowOwn, coverage)
                    Else
                        HazeCellMeans(srcBuf, stride, ri, gi, bi, ai, width, height, cellsWide, cellsHigh, lowR, lowG, lowB, lowOwn)
                    End If
                    state = BuildDehazeState(lowR, lowG, lowB, cellsWide, cellsHigh, coverage)
                    RememberHazeState(stateKey, state)
                End If
                Dim lw = state.Width, lh = state.Height
                Dim localBuf = srcBuf, localStride = stride

                Dim atmR = state.AtmR, atmG = state.AtmG, atmB = state.AtmB
                Dim transmission = DehazeTransmission(state, strength)

                ' 6. Auf voller Aufloesung zurueckrechnen, t bilinear aus der Kopie.
                Dim localDst = dstBuf
                Dim floor = 1.0 - (1.0 - DehazeDarkeningFloor) * strength
                Dim blackPoint = DehazeBlackPoint * strength
                ForEachRow(width, height,
                    Sub(y)
                        Dim fy = Math.Max(0.0, Math.Min(lh - 1.0, (y + 0.5) * lh / height - 0.5))
                        Dim y0 = CInt(Math.Floor(fy)), y1 = Math.Min(lh - 1, y0 + 1)
                        Dim wy = fy - y0
                        Dim rowOffset = y * localStride
                        For x = 0 To width - 1
                            Dim fx = Math.Max(0.0, Math.Min(lw - 1.0, (x + 0.5) * lw / width - 0.5))
                            Dim x0 = CInt(Math.Floor(fx)), x1 = Math.Min(lw - 1, x0 + 1)
                            Dim wx = fx - x0
                            Dim t = (transmission(y0 * lw + x0) * (1 - wx) + transmission(y0 * lw + x1) * wx) * (1 - wy) +
                                    (transmission(y1 * lw + x0) * (1 - wx) + transmission(y1 * lw + x1) * wx) * wy
                            t = Math.Max(DehazeMinTransmission, Math.Min(1.0, t))
                            Dim o = rowOffset + x * 4
                            Dim cr, cg, cb, a As Integer
                            ReadUnpremultiplied(localBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                            ' TIEFENSCHUTZ: Dunst hellt auf, ein sehr dunkler Punkt traegt praktisch
                            ' keinen. Die Rechnung zieht ihn trotzdem vom hellen Dunstlicht weg - aus 20
                            ' wurde schon bei wenig Schleier 7. Die Wirkung laeuft deshalb unterhalb
                            ' von DehazeShadowProtection weich aus, gewichtet nach der eigenen Helligkeit.
                            Dim luminance = (0.2126 * cr + 0.7152 * cg + 0.0722 * cb) / 255.0
                            Dim u = Math.Min(1.0, luminance / DehazeShadowProtection)
                            Dim weight = u * u * (3.0 - 2.0 * u)
                            WritePremultiplied(localDst, o, ri, gi, bi, ai,
                                               DehazeChannel(cr, atmR, t, weight, floor, blackPoint),
                                               DehazeChannel(cg, atmG, t, weight, floor, blackPoint),
                                               DehazeChannel(cb, atmB, t, weight, floor, blackPoint), a)
                        Next
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Schritte 2 bis 5 von ApplyDehaze auf der verkleinerten Kopie: dunkelster Kanal,
        ''' Dunstlicht, Durchlaessigkeit, kantenerhaltend geglaettet. In zwei Haelften: alles, was nicht
        ''' an der Staerke haengt (<see cref="BuildDehazeState"/>), und die Durchlaessigkeit daraus.</summary>
        Private Shared Function DehazeTransmission(lowR As Double(), lowG As Double(), lowB As Double(), lw As Integer, lh As Integer,
                                                  strength As Double, ByRef atmR As Double, ByRef atmG As Double,
                                                  ByRef atmB As Double, Optional coverage As HazeCoverage = Nothing) As Double()
            Dim state = BuildDehazeState(lowR, lowG, lowB, lw, lh, coverage)
            atmR = state.AtmR : atmG = state.AtmG : atmB = state.AtmB
            Return DehazeTransmission(state, strength)
        End Function

        ''' <summary>Dunstlicht, dunkelster Kanal relativ dazu und die Haelfte des kantenerhaltenden
        ''' Filters, die nur am Bild haengt. Der Weg ueber die Grafikkarte mittelt die Zellen dort und
        ''' rechnet hier weiter. <paramref name="coverage"/> wie bei <see cref="AddedHazeMap"/>.</summary>
        Private Shared Function BuildDehazeState(lowR As Double(), lowG As Double(), lowB As Double(),
                                                 lw As Integer, lh As Integer, Optional coverage As HazeCoverage = Nothing) As DehazeState
            Dim count = lw * lh
            Dim state As New DehazeState With {.Width = lw, .Height = lh}
            Dim weight = HazeCellWeights(coverage)
            Dim shortCells = If(coverage Is Nothing, Math.Min(lw, lh), coverage.ShortCells)
            Dim atmR, atmG, atmB As Double
            Dim patch = DehazeAtmosphere(lowR, lowG, lowB, lw, lh, atmR, atmG, atmB, weight, shortCells)
            state.AtmR = atmR : state.AtmG = atmG : state.AtmB = atmB

            ' 4. Durchlaessigkeit aus dem dunkelsten Kanal relativ zum Dunstlicht.
            Dim normalized(count - 1) As Double
            For i = 0 To count - 1
                normalized(i) = Math.Min(lowR(i) / atmR, Math.Min(lowG(i) / atmG, lowB(i) / atmB))
            Next
            ExcludeFromMinimum(normalized, weight)
            state.DarkNormalized = MinFilter(normalized, lw, lh, patch)
            Dim guide(count - 1) As Double
            For i = 0 To count - 1
                guide(i) = (lowR(i) + lowG(i) + lowB(i)) / 3.0
            Next
            state.Radius = HazeRadius(shortCells * DehazeGuideFraction, weight)
            state.Guide = New GuidedFilterGuide(guide, lw, lh, state.Radius, weight)
            Return state
        End Function

        ''' <summary>Die Durchlaessigkeit fuer eine Staerke; <paramref name="state"/> bleibt unveraendert.</summary>
        Private Shared Function DehazeTransmission(state As DehazeState, strength As Double) As Double()
            Dim omega = DehazeMaxOmega * strength
            Dim raw(state.DarkNormalized.Length - 1) As Double
            For i = 0 To raw.Length - 1
                raw(i) = 1.0 - omega * Math.Min(1.0, state.DarkNormalized(i))
            Next
            ' 5. Kantenerhaltend glaetten, am Grauwert gefuehrt.
            Dim transmission = GuidedFilter(state.Guide, raw, state.Width, state.Height, state.Radius, DehazeGuideEpsilon)
            ExtendIntoEmptyCells(transmission, state.Guide.Weight, state.Width, state.Height)
            Return transmission
        End Function

        ''' <summary>Schritte 2 und 3 von ApplyDehaze, auch fuer ApplyAddedHaze: der dunkelste Kanal,
        ''' in einer Umgebung erodiert, und daraus das Licht des Dunstes als Mittel der Farben an den
        ''' dunstigsten Stellen. Gibt den Radius der Umgebung zurueck.</summary>
        Private Shared Function DehazeAtmosphere(lowR As Double(), lowG As Double(), lowB As Double(), lw As Integer, lh As Integer,
                                                 ByRef atmR As Double, ByRef atmG As Double, ByRef atmB As Double,
                                                 weight As Double(), shortCells As Double) As Double
            Dim count = lw * lh
            Dim patch = HazeRadius(shortCells * DehazePatchFraction, weight)
            Dim minChannel(count - 1) As Double
            For i = 0 To count - 1
                minChannel(i) = Math.Min(lowR(i), Math.Min(lowG(i), lowB(i)))
            Next
            ExcludeFromMinimum(minChannel, weight)
            Dim dark = MinFilter(minChannel, lw, lh, patch)
            Dim brightest = Math.Max(1, CInt(Math.Ceiling(CountedHazeCells(count, weight) * DehazeBrightestFraction)))
            Dim order = HaziestCells(dark, brightest, weight)
            atmR = Math.Max(0.05, order.Average(Function(i) lowR(i)))
            atmG = Math.Max(0.05, order.Average(Function(i) lowG(i)))
            atmB = Math.Max(0.05, order.Average(Function(i) lowB(i)))
            Return patch
        End Function

        ''' <summary>Ein Kanal zurueckgerechnet, mit weichem Auslauf unter <see cref="DehazeToe"/>
        ''' statt eines harten Schnitts bei null, danach der Schwarzpunkt
        ''' (<paramref name="blackPoint"/>, siehe <see cref="DehazeBlackPoint"/>).</summary>
        Private Shared Function DehazeChannel(value As Integer, atmosphere As Double, t As Double, weight As Double,
                                              floor As Double, blackPoint As Double) As Byte
            Dim c = value / 255.0
            Dim j = (c - atmosphere) / t + atmosphere
            If j < DehazeToe Then j = DehazeToe * Math.Exp((j - DehazeToe) / DehazeToe)
            j = c + (j - c) * weight
            ' Die Untergrenze gilt nur, soweit der Tiefenschutz greift: ueber seiner Schwelle ist
            ' weight = 1, und ein dunkler Streifen im Dunst DARF deutlich dunkler werden.
            j = Math.Max(j, c * floor * (1.0 - weight))
            If blackPoint > 0 Then
                Dim k = (j - blackPoint) / (1.0 - blackPoint)
                ' Unter dem Fuss weich gegen null, nie heller als vorher.
                j = If(k < DehazeToe, DehazeToe * Math.Exp((k - DehazeToe) / DehazeToe) * Math.Min(1.0, j / DehazeToe), k)
            End If
            Return ClampToByte(j * 255.0)
        End Function

        ''' <summary>Minimum in einem Quadrat mit Radius <paramref name="radius"/>, getrennt nach
        ''' Zeilen und Spalten. Am Rand schrumpft das Fenster.</summary>
        Private Shared Function MinFilter(values As Double(), width As Integer, height As Integer, radius As Double) As Double()
            Dim whole = CInt(Math.Floor(radius))
            Dim smaller = MinFilterWhole(values, width, height, whole)
            If whole = radius Then Return smaller
            ' Zwischen zwei ganzen Radien gemischt (HazeRadius); das groessere Fenster ist nie heller.
            ' Es ist das Minimum der Nachbarfenster und kommt deshalb aus dem schon gerechneten.
            Dim larger = MinFilterWhole(smaller, width, height, 1)
            Dim share = radius - whole
            For i = 0 To smaller.Length - 1
                If larger(i) < smaller(i) AndAlso smaller(i) < Double.MaxValue Then smaller(i) += (larger(i) - smaller(i)) * share
            Next
            Return smaller
        End Function

        Private Shared Function MinFilterWhole(values As Double(), width As Integer, height As Integer, radius As Integer) As Double()
            Dim horizontal(values.Length - 1) As Double
            ForEachRow(width, height,
                Sub(y)
                    Dim row = y * width
                    For x = 0 To width - 1
                        Dim m = Double.MaxValue
                        For k = Math.Max(0, x - radius) To Math.Min(width - 1, x + radius)
                            If values(row + k) < m Then m = values(row + k)
                        Next
                        horizontal(row + x) = m
                    Next
                End Sub)
            Dim result(values.Length - 1) As Double
            ForEachRow(width, height,
                Sub(y)
                    For x = 0 To width - 1
                        Dim m = Double.MaxValue
                        For k = Math.Max(0, y - radius) To Math.Min(height - 1, y + radius)
                            Dim v = horizontal(k * width + x)
                            If v < m Then m = v
                        Next
                        result(y * width + x) = m
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Das Mittel der Werte a bis b aus ihren laufenden Summen, dazu je Seite der naechste Wert
        ''' mit dem Gewicht <paramref name="edge"/>, soweit es ihn gibt.</summary>
        Private Shared Function MeanWithEdges(prefix As Double(), a As Integer, b As Integer, length As Integer, edge As Double) As Double
            Dim sum = prefix(b + 1) - prefix(a)
            Dim count = CDbl(b - a + 1)
            If a > 0 Then sum += (prefix(a) - prefix(a - 1)) * edge : count += edge
            If b < length - 1 Then sum += (prefix(b + 2) - prefix(b + 1)) * edge : count += edge
            Return sum / count
        End Function

        ''' <summary>Mittel in einem Quadrat mit Radius <paramref name="exactRadius"/>, getrennt nach
        ''' Zeilen und Spalten ueber laufende Summen. Am Rand schrumpft das Fenster.</summary>
        Private Shared Function BoxMean(values As Double(), width As Integer, height As Integer, exactRadius As Double) As Double()
            Dim radius = CInt(Math.Floor(exactRadius))
            ' Ein Bruchteil zaehlt die beiden Randzellen des Fensters anteilig (HazeRadius).
            Dim edge = exactRadius - radius
            Dim horizontal(values.Length - 1) As Double
            ForEachRow(width, height,
                Sub(y)
                    Dim row = y * width
                    Dim prefix(width) As Double
                    For x = 0 To width - 1
                        prefix(x + 1) = prefix(x) + values(row + x)
                    Next
                    For x = 0 To width - 1
                        Dim a = Math.Max(0, x - radius), b = Math.Min(width - 1, x + radius)
                        horizontal(row + x) = If(edge = 0, (prefix(b + 1) - prefix(a)) / (b - a + 1),
                                                 MeanWithEdges(prefix, a, b, width, edge))
                    Next
                End Sub)
            Dim result(values.Length - 1) As Double
            ' Je Spalte eine eigene laufende Summe, die Spalten nebeneinander.
            ForEachRow(height, width,
                Sub(x)
                    Dim column(height) As Double
                    For y = 0 To height - 1
                        column(y + 1) = column(y) + horizontal(y * width + x)
                    Next
                    For y = 0 To height - 1
                        Dim a = Math.Max(0, y - radius), b = Math.Min(height - 1, y + radius)
                        result(y * width + x) = If(edge = 0, (column(b + 1) - column(a)) / (b - a + 1),
                                                   MeanWithEdges(column, a, b, height, edge))
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Kantenerhaltendes Glaetten von <paramref name="input"/>, gefuehrt von
        ''' <paramref name="guide"/>: innerhalb einer Flaeche wird geglaettet, an einer Kante des
        ''' Fuehrungsbildes folgt das Ergebnis der Kante. Mit <paramref name="weight"/> zaehlen Zellen
        ''' nach ihrem Gewicht; der Wert einer Zelle ohne Gewicht ist dann nicht brauchbar.</summary>
        Private Shared Function GuidedFilter(guide As Double(), input As Double(), width As Integer, height As Integer,
                                             radius As Double, epsilon As Double, Optional weight As Double() = Nothing) As Double()
            Return GuidedFilter(New GuidedFilterGuide(guide, width, height, radius, weight), input, width, height, radius, epsilon)
        End Function

        ''' <summary>Dasselbe mit einer fertig gemittelten Fuehrung.</summary>
        Private Shared Function GuidedFilter(prepared As GuidedFilterGuide, input As Double(), width As Integer, height As Integer,
                                             radius As Double, epsilon As Double) As Double()
            Dim guide = prepared.Values
            Dim n = guide.Length
            Dim guideInput(n - 1) As Double
            For i = 0 To n - 1
                guideInput(i) = guide(i) * input(i)
            Next
            Dim meanGuide = prepared.Mean
            Dim meanGuideSquared = prepared.MeanSquared
            Dim meanInput = prepared.MeanOf(input, width, height, radius)
            Dim meanGuideInput = prepared.MeanOf(guideInput, width, height, radius)
            Dim slope(n - 1) As Double, offset(n - 1) As Double
            For i = 0 To n - 1
                Dim variance = meanGuideSquared(i) - meanGuide(i) * meanGuide(i)
                Dim covariance = meanGuideInput(i) - meanGuide(i) * meanInput(i)
                slope(i) = covariance / (variance + epsilon)
                offset(i) = meanInput(i) - slope(i) * meanGuide(i)
            Next
            Dim meanSlope = prepared.MeanOf(slope, width, height, radius)
            Dim meanOffset = prepared.MeanOf(offset, width, height, radius)
            Dim result(n - 1) As Double
            For i = 0 To n - 1
                result(i) = meanSlope(i) * guide(i) + meanOffset(i)
            Next
            Return result
        End Function

        ''' <summary>Leuchten. Wie ApplyHaze von GetPixel/SetPixel auf Puffer umgestellt
        ''' (gemessen 4,5 s bei 6,3 MP).</summary>
        Private Shared Function ApplyImageGlow(source As SKBitmap, amount As Single) As SKBitmap
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return source
            Using blurred = ApplyNoiseReduction(source, 0.8F)
                Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)

                Dim srcBuf As Byte() = Nothing, blurBuf As Byte() = Nothing
                Dim sStride, bStride, ri, gi, bi, ai As Integer
                Dim bri, bgi, bbi, bai As Integer
                Dim sLen = 0, bLen = 0
                Dim dstBuf As Byte() = Nothing
                Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, sStride, ri, gi, bi, ai) OrElse
                   Not TryRentRgbaLikeBuffer(blurred, blurBuf, bLen, bStride, bri, bgi, bbi, bai) Then
                    Return result
                End If
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If sStride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
                Dim width = source.Width
                Dim positiv = strength > 0
                Dim sv = If(positiv, strength * 0.55F, -strength * 0.55F)

                ForEachRow(width, source.Height,
                    Sub(y)
                        Dim so = y * sStride
                        Dim bo = y * bStride
                        For x = 0 To width - 1
                            Dim o = so + x * 4
                            Dim p = bo + x * 4
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            Dim br As Integer, bg As Integer, bb As Integer, ba As Integer
                            ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                            ReadUnpremultiplied(blurBuf, p, bri, bgi, bbi, bai, br, bg, bb, ba)
                            Dim nr As Byte, ng As Byte, nb As Byte
                            If positiv Then
                                nr = ClampToByte(cr + br * sv) : ng = ClampToByte(cg + bg * sv) : nb = ClampToByte(cb + bb * sv)
                            Else
                                nr = ClampToByte(cr - br * sv) : ng = ClampToByte(cg - bg * sv) : nb = ClampToByte(cb - bb * sv)
                            End If
                            WritePremultiplied(dstBuf, o, ri, gi, bi, ai, nr, ng, nb, a)
                        Next
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
                Finally
                    ReturnPooledBuffer(srcBuf)
                    ReturnPooledBuffer(blurBuf)
                    ReturnPooledBuffer(dstBuf)
                End Try
            End Using
        End Function

        ''' <summary>Staub/Kratzer, Richtung wie bei den Nachbarn im Panel (positiv = den benannten
        ''' Effekt HINZUFUEGEN): positiv streut Staubkoerner und wenige fast senkrechte Kratzer wie
        ''' auf gescanntem Film, negativ ENTFERNT Stoerungen per Medianfilter (vorher war es genau
        ''' umgekehrt und die zufaelligen Querstriche sahen nach nichts aus -). Der Regler im Editor
        ''' kennt seit 0.9.71 nur noch die positive Seite: der Median hatte keine Schwelle und
        ''' hoechstens drei Punkte Radius, war also ein flaechiges Weichzeichnen und kein Entfernen
        ''' von Staub. Die negative Seite bleibt fuer alte Rezepte.</summary>
        Private Shared Function ApplyDustScratches(source As SKBitmap, amount As Single) As SKBitmap
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return source

            If strength < 0 Then
                ' ENTFERNEN. Der Median-Radius ist zwangslaeufig ganzzahlig - er laeuft ueber den
                ' vollen Reglerbereich, die Zwischenstufen kommen aus der Deckkraft, mit der das
                ' Medianbild ueber das Original gelegt wird (siehe Regler-Bereichs-Diagnose).
                Dim removeStrength = -strength
                Using median = ApplyMedianBlur(source, removeStrength)
                    Dim blended = CloneBitmap(source)
                    Using canvas = New SKCanvas(blended)
                        Using paint = New SKPaint With {.Color = New SKColor(255, 255, 255, ClampToByte(255.0F * removeStrength))}
                            DrawBitmapShared(canvas, median, 0, 0, paint)
                        End Using
                    End Using
                    Return blended
                End Using
            End If

            ' HINZUFUEGEN: ueberwiegend helle Staubkoerner (Film: Staub streut Licht) plus wenige
            ' lange, fast senkrechte, leicht gewellte Kratzer - senkrecht, weil echte Kratzer vom
            ' Filmtransport in Laufrichtung entstehen. Fester Seed: gleiches Bild -> gleiches Muster.
            Dim result = CloneBitmap(source)
            Using canvas = New SKCanvas(result)
                DrawDustAndScratches(canvas, source.Width, source.Height, strength)
            End Using
            Return result
        End Function

        ''' <summary>Die Staubkoerner und Kratzer von ApplyDustScratches, gezeichnet auf eine
        ''' Zeichenflaeche. Eigene Methode, weil der Weg ueber die Grafikkarte dieselben Zuege aus
        ''' demselben Zufallsstrom auf seine Flaeche zeichnet.</summary>
        Private Shared Sub DrawDustAndScratches(canvas As SKCanvas, width As Integer, height As Integer, strength As Single)
            Dim random = New Random(width * 997 Xor height * 331)
                ' Anzahl, Groesse und Deckung wachsen gleichmaessig mit dem Regler; am Anschlag sind
                ' es rund ein Korn je 3000 Punkte und vierzehn Kratzer.
                Dim speckCount = CInt(Math.Round(width * height / 3000.0 * strength))
                For i = 0 To speckCount - 1
                    Dim bright = random.NextDouble() < 0.72
                    Dim tone = If(bright, CByte(210 + random.Next(0, 46)), CByte(random.Next(0, 40)))
                    Dim alpha = CByte(60 + random.Next(0, CInt(70 + 120 * strength)))
                    Using paint = New SKPaint With {.Color = New SKColor(tone, tone, tone, alpha), .IsAntialias = True}
                        canvas.DrawCircle(random.Next(0, width), random.Next(0, height),
                                          0.5F + CSng(random.NextDouble()) * (1.1F + 0.6F * strength), paint)
                    End Using
                Next

                Dim scratchCount = Math.Max(1, CInt(Math.Round(14.0 * strength)))
                For i = 0 To scratchCount - 1
                    Dim x = CSng(random.NextDouble() * width)
                    Dim y = CSng(random.NextDouble() * height * 0.6)
                    Dim length = CSng(height * (0.15 + random.NextDouble() * 0.35))
                    Dim bright = random.NextDouble() < 0.65
                    Dim tone = If(bright, CByte(225), CByte(25))
                    Dim alpha = CByte(35 + random.Next(0, CInt(30 + 90 * strength)))
                    Using path = New SKPath()
                        path.MoveTo(x, y)
                        Dim segments = Math.Max(3, CInt(length / 14.0F))
                        For seg = 1 To segments
                            ' Leichte seitliche Wanderung - ein schnurgerader Strich wirkt kuenstlich.
                            x += CSng((random.NextDouble() - 0.5) * 2.4)
                            path.LineTo(x, y + length * seg / segments)
                        Next
                        Using paint = New SKPaint With {.Color = New SKColor(tone, tone, tone, alpha),
                                                        .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F, .IsAntialias = True}
                            canvas.DrawPath(path, paint)
                        End Using
                    End Using
                Next
        End Sub



        Private Shared Function ResolveFilmNegativeStats(source As SKBitmap, adj As ImageAdjustments) As (BaseColor As SKColor, DensityColor As SKColor)
            Dim hasBase = Not String.IsNullOrWhiteSpace(adj.NegativeBaseColor)
            Dim hasDensity = Not String.IsNullOrWhiteSpace(adj.NegativeDensityColor)
            If hasBase AndAlso hasDensity Then
                Return (ParseColor(adj.NegativeBaseColor, SKColors.White), ParseColor(adj.NegativeDensityColor, SKColors.Black))
            End If

            ' Normalerweise misst der Editor einmal beim Einschalten und legt die Werte in den
            ' Anpassungen ab - dann sind Vorschau und Export garantiert identisch. Kommen hier trotzdem
            ' leere Werte an (Stapelverarbeitung, wiederhergestellte Anpassungen), wird eben aus dem
            ' Bild geschätzt, das gerade vorliegt.
            Dim measured = AnalyzeFilmNegativeCore(source)
            Return (If(hasBase, ParseColor(adj.NegativeBaseColor, measured.BaseColor), measured.BaseColor),
                    If(hasDensity, ParseColor(adj.NegativeDensityColor, measured.DensityColor), measured.DensityColor))
        End Function

        ''' <summary>Schätzt Filmbasis und dichtesten Punkt eines Negativscans, für die Messung im
        ''' Editor, die beide Werte ins Rezept legt.
        '''
        ''' Der DICHTEPUNKT kommt vom BESCHNITTENEN Bild, weil der Beschnitt in der Pipeline vor der
        ''' Umkehr liegt: ein weggeschnittener schwarzer Scannerrand darf ihn nicht mehr bestimmen.
        '''
        ''' Die BASIS ist eine Eigenschaft des Films, nicht des Ausschnitts. Sie wird am ganzen Scan
        ''' gesucht, bevorzugt neben dem Zuschnitt (<see cref="FindFilmBaseOnScan"/>). BEFUND
        ''' (Farbnegativ vom LS-5000): Traeger im Rand 234/146/111, am Ausschnitt ohne Rand gemessen
        ''' 183/101/63, also die duennste Stelle des Motivs, je Kanal eine andere; eine graue Flaeche
        ''' kippte damit im Rundweg nach Blauviolett. Findet die Suche nichts Verlaessliches, gilt
        ''' wie zuvor das 99,5-Perzentil am beschnittenen Bild.
        '''
        ''' Die Kette schaetzt bei leerem Rezept weiter mit <see cref="AnalyzeFilmNegativeCore"/>
        ''' (ResolveFilmNegativeStats): gespeicherte Bearbeitungen rechnen so wie bisher, nur neue
        ''' Messungen im Editor finden die Basis auf dem neuen Weg.</summary>
        Public Shared Function AnalyzeFilmNegative(source As SKBitmap, adj As ImageAdjustments) As (BaseColor As SKColor, DensityColor As SKColor)
            If source Is Nothing Then Return (SKColors.White, SKColors.Black)
            Dim recipe = If(adj, New ImageAdjustments())
            ' DIE QUELLE GEHOERT DEM AUFRUFER. Die Geometriekette entsorgt jede Zwischenstufe, die
            ' sie ersetzt - beim ersten wirksamen Schritt waere das die uebergebene Vorschau-Bitmap
            ' des Editors gewesen, die danach weiterverwendet wird. Die Owned-Fassung gibt erst ab
            ' der ersten selbst erzeugten Stufe frei.
            Dim owned = False
            Dim cropped = ApplyGeometryPipelineOwned(source, recipe, owned)
            Try
                Dim measured = AnalyzeFilmNegativeCore(cropped)
                Dim base = FindFilmBaseOnScan(source, recipe)
                Return (If(base.HasValue, base.Value, measured.BaseColor), measured.DensityColor)
            Finally
                If owned Then cropped?.Dispose()
            End Try
        End Function

        ''' <summary>Rand um das Motiv, der beim Bezug "duennste Bildstelle" je Seite wegfaellt:
        ''' mit Zuschnitt ein Anteil des Ausschnitts ...</summary>
        Private Const FilmBaseCropInsetFraction As Double = 0.03
        ''' <summary>... ohne Zuschnitt ein Anteil des ganzen Scans (dort liegen Traeger und Halter).</summary>
        Private Const FilmBaseCenterInsetFraction As Double = 0.12
        ''' <summary>Ohne Zuschnitt suchen wir die Basis in einem Randstreifen dieser Breite je Seite.</summary>
        Private Const FilmBaseEdgeStripFraction As Double = 0.06
        ''' <summary>Ein Kandidat ist je Kanal mindestens so hell wie dieser Anteil der duennsten
        ''' Bildstelle: die Basis ist duenner als jede belichtete Stelle.</summary>
        Private Const FilmBaseMinShareOfThinnest As Double = 0.9
        ''' <summary>Und in keinem Kanal mehr Dichte (log10) als diese unter der duennsten
        ''' Bildstelle, also nicht in ALLEN Kanaelen heller. Was in allen Kanaelen weit heller ist,
        ''' ist kein Film mehr, sondern Licht daneben (Perforation, Leuchttisch). Nur EIN Kanal
        ''' reicht nicht: die orange Maske macht den Traeger im Blau weit heller als das Motiv
        ''' (Farbnegativ vom LS-5000: Blau rund 0,5, Rot rund 0,3 Dichte ueber der duennsten
        ''' Bildstelle), je Kanal geprueft fiele der Traeger selbst heraus.</summary>
        Private Const FilmBaseMaxDensityAboveThinnest As Double = 0.4
        ''' <summary>Ab diesem Abstand (Dichte) zerfallen die Kandidaten in zwei Gruppen.</summary>
        Private Const FilmBaseGroupGap As Double = 0.1
        ''' <summary>Ein Schritt zwischen zwei Gruppen eines Farbnegativs gilt als Schritt im Film,
        ''' wenn der kleinste Kanal mindestens diesen Anteil des groessten mitgeht. Gemessen: vom
        ''' Randmotiv zum Traeger am LS-5000-Scan 0,47, vom orangen Traeger zum neutralen Licht
        ''' im nachgestellten Scan 0,04 bis 0,06.</summary>
        Private Const FilmBaseFilmStepMinRatio As Double = 0.35
        ''' <summary>So weit (Dichte, je Kanal) darf ein Kandidat von seinen Nachbarbloecken abweichen.
        ''' Ohne diese Bedingung bildete die unscharfe Kante zwischen Traeger und Motiv oder Halter
        ''' einen duennen Schwanz unter dem Traeger, und Otsu trennte ihn als dunklere Gruppe ab
        ''' (nachgestellter Scan mit Rand: Basis 207/148/112 statt 237/173/129).</summary>
        Private Const FilmBaseFlatTolerance As Double = 0.05
        ''' <summary>Weniger Kandidaten (Bloecke) tragen keine Basis; dann gilt das alte Perzentil.</summary>
        Private Const FilmBaseMinCandidates As Integer = 64
        ''' <summary>Ab diesem Wert in allen drei Kanaelen gilt ein Bildpunkt als ausgefressen.</summary>
        Private Const FilmBaseClipLevel As Byte = 250

        ''' <summary>Sucht die Filmbasis am GANZEN Scan: die Geometrie bis vor den ersten Zuschnitt
        ''' wird angewandt (gedreht, entzerrt, verkleinert), der Zuschnitt selbst nur als Rechteck
        ''' gemerkt. Nothing, wenn sich das nicht sauber trennen laesst oder die Suche nichts findet;
        ''' der Aufrufer nimmt dann das alte Perzentil am beschnittenen Bild.</summary>
        Private Shared Function FindFilmBaseOnScan(source As SKBitmap, recipe As ImageAdjustments) As SKColor?
            Dim steps = GeometrySteps(recipe)
            Dim firstCrop = -1
            For i = 0 To steps.Count - 1
                Dim kind = If(steps(i).Kind, "").ToLowerInvariant()
                If kind = "crop" Then
                    If firstCrop < 0 Then firstCrop = i
                ElseIf firstCrop >= 0 OrElse kind = "canvas" Then
                    ' Nach dem Zuschnitt noch gedreht oder entzerrt: der Ausschnitt ist im Scan kein
                    ' Rechteck mehr. Eine Leinwand legte ihre Randfarbe in den Suchstreifen.
                    Return Nothing
                End If
            Next

            Dim prefix = New ImageAdjustments With {
                .SourceWidthPixels = recipe.SourceWidthPixels,
                .SourceHeightPixels = recipe.SourceHeightPixels,
                .GeometryOperations = New List(Of GeometryOperation)()
            }
            For i = 0 To If(firstCrop < 0, steps.Count, firstCrop) - 1
                prefix.GeometryOperations.Add(steps(i))
            Next
            Dim owned = False
            Dim scan = ApplyGeometryPipelineOwned(source, prefix, owned)
            Try
                If scan Is Nothing Then Return Nothing
                Dim crop As SKRectI? = Nothing
                If firstCrop >= 0 Then
                    ' Die Zuschnitte stehen in Prozent ihres Vorgaengers und folgen aufeinander.
                    Dim left = 0, top = 0, width = scan.Width, height = scan.Height
                    For i = firstCrop To steps.Count - 1
                        Dim bounds = CropBounds(width, height, steps(i).Adjustments)
                        If Not bounds.HasValue Then Continue For
                        left += bounds.Value.Left
                        top += bounds.Value.Top
                        width = bounds.Value.Width
                        height = bounds.Value.Height
                    Next
                    If width < scan.Width OrElse height < scan.Height Then crop = New SKRectI(left, top, left + width, top + height)
                End If
                Return FindFilmBaseCore(scan, crop, recipe.NegativeMonochrome)
            Finally
                If owned Then scan?.Dispose()
            End Try
        End Function

        ''' <summary>Die Basissuche selbst, auf denselben Bloecken wie <see cref="AnalyzeFilmNegativeCore"/>
        ''' (Mittel im Linearlicht).
        '''
        ''' 1. Bezug ist die duennste Bildstelle: je Kanal das 99,9-Perzentil im Motiv, also im
        '''    Ausschnitt um 3 Prozent je Seite eingerueckt, ohne Zuschnitt in der Mitte ohne 12
        '''    Prozent je Seite.
        ''' 2. Kandidaten liegen AUSSERHALB des Ausschnitts, ohne Zuschnitt in einem Randstreifen von
        '''    6 Prozent je Seite. Je Kanal mindestens 0,9 mal so hell wie der Bezug (die Basis ist
        '''    duenner als das Motiv; der schwarze Halter faellt so heraus) und nicht in allen
        '''    Kanaelen mehr als 0,4 Dichte heller (das ist Licht neben dem Film, durch Perforation
        '''    oder vom Leuchttisch).
        ''' 3. Beim Farbnegativ zaehlt nicht, was ausgefressen ist (alle drei Kanaele nahe 255): der
        '''    orange Traeger ist das nie, das Licht neben dem Film oft. Beim Schwarzweissfilm kann
        '''    der Traeger selbst ausfressen, dort bleibt es drin.
        ''' 4. Zerfallen die Kandidaten in zwei Gruppen mehr als 0,1 Dichte auseinander (Otsu auf der
        '''    mittleren log-Helligkeit), gilt die dunklere, ausser sie liegt unter der duennsten
        '''    Bildstelle. Basis ist der Median je Kanal.
        ''' Unter 64 Kandidaten in der gewaehlten Gruppe, oder liegt sie unter der duennsten
        ''' Bildstelle: Nothing.</summary>
        Private Shared Function FindFilmBaseCore(bmp As SKBitmap, crop As SKRectI?, monochrome As Boolean) As SKColor?
            Dim buffer As Byte() = Nothing
            Dim stride As Integer = 0
            If bmp Is Nothing OrElse Not TryBorrowBgraBuffer(bmp, buffer, stride) Then Return Nothing
            Dim width = bmp.Width, height = bmp.Height
            Dim stepPx = Math.Max(1, CInt(Math.Sqrt(width * CDbl(height) / 250000.0)))

            Dim motif As SKRectI
            If crop.HasValue Then
                Dim c = crop.Value
                Dim insetX = CInt(c.Width * FilmBaseCropInsetFraction), insetY = CInt(c.Height * FilmBaseCropInsetFraction)
                motif = New SKRectI(c.Left + insetX, c.Top + insetY, c.Right - insetX, c.Bottom - insetY)
            Else
                Dim insetX = CInt(width * FilmBaseCenterInsetFraction), insetY = CInt(height * FilmBaseCenterInsetFraction)
                motif = New SKRectI(insetX, insetY, width - insetX, height - insetY)
            End If
            Dim stripX = CInt(width * FilmBaseEdgeStripFraction), stripY = CInt(height * FilmBaseEdgeStripFraction)

            Dim toLinear = New Double(255) {}
            For i = 0 To 255
                toLinear(i) = SrgbToLinear(i / 255.0)
            Next
            ' Jeder Block einmal: Mittel je Kanal im Linearlicht, dazu als Dichte (log10) fuer den
            ' Vergleich mit den Nachbarn. NaN steht fuer einen durchsichtigen Block.
            Dim cols = (width + stepPx - 1) \ stepPx, rows = (height + stepPx - 1) \ stepPx
            Dim linear = New Double(cols * rows * 3 - 1) {}
            Dim logs = New Double(cols * rows * 3 - 1) {}
            Dim clippedBlock = New Boolean(cols * rows - 1) {}
            Dim floorOf = 1.0 / 4096.0
            For r As Integer = 0 To rows - 1
                Dim y = r * stepPx, yEnd = Math.Min(height, y + stepPx)
                For c As Integer = 0 To cols - 1
                    Dim x = c * stepPx, xEnd = Math.Min(width, x + stepPx)
                    Dim sumB = 0.0, sumG = 0.0, sumR = 0.0
                    Dim count = 0, clipped = 0
                    For by As Integer = y To yEnd - 1
                        Dim row = by * stride
                        For bx As Integer = x To xEnd - 1
                            Dim o = row + bx * 4
                            If buffer(o + 3) < 8 Then Continue For
                            sumB += toLinear(buffer(o))
                            sumG += toLinear(buffer(o + 1))
                            sumR += toLinear(buffer(o + 2))
                            If buffer(o) >= FilmBaseClipLevel AndAlso buffer(o + 1) >= FilmBaseClipLevel AndAlso
                               buffer(o + 2) >= FilmBaseClipLevel Then clipped += 1
                            count += 1
                        Next
                    Next
                    Dim k = (r * cols + c) * 3
                    If count = 0 Then
                        logs(k) = Double.NaN : logs(k + 1) = Double.NaN : logs(k + 2) = Double.NaN
                        Continue For
                    End If
                    linear(k) = sumR / count : linear(k + 1) = sumG / count : linear(k + 2) = sumB / count
                    For ch = 0 To 2
                        logs(k + ch) = Math.Log10(Math.Max(floorOf, linear(k + ch)))
                    Next
                    clippedBlock(r * cols + c) = clipped * 2 > count
                Next
            Next

            ' Eine Flaeche ist gleichmaessig, wenn kein Nachbarblock in einem Kanal weiter als die
            ' Toleranz abweicht. Traeger, Loecher und Leuchttisch sind das; die unscharfe Kante
            ' zwischen Traeger und Motiv oder Halter nicht.
            Dim isFlat = Function(c As Integer, r As Integer) As Boolean
                             Dim k = (r * cols + c) * 3
                             For Each nb In {(c - 1, r), (c + 1, r), (c, r - 1), (c, r + 1)}
                                 If nb.Item1 < 0 OrElse nb.Item1 >= cols OrElse nb.Item2 < 0 OrElse nb.Item2 >= rows Then Continue For
                                 Dim j = (nb.Item2 * cols + nb.Item1) * 3
                                 If Double.IsNaN(logs(j)) Then Continue For
                                 For ch = 0 To 2
                                     If Math.Abs(logs(k + ch) - logs(j + ch)) > FilmBaseFlatTolerance Then Return False
                                 Next
                             Next
                             Return True
                         End Function

            Dim motifR = New List(Of Double)(), motifG = New List(Of Double)(), motifB = New List(Of Double)()
            Dim blocks = New List(Of (Col As Integer, Row As Integer))()
            For r As Integer = 0 To rows - 1
                Dim y = r * stepPx, yEnd = Math.Min(height, y + stepPx)
                For c As Integer = 0 To cols - 1
                    Dim k = (r * cols + c) * 3
                    If Double.IsNaN(logs(k)) Then Continue For
                    Dim x = c * stepPx, xEnd = Math.Min(width, x + stepPx)
                    Dim centerX = (x + xEnd) \ 2, centerY = (y + yEnd) \ 2
                    If motif.Contains(centerX, centerY) Then
                        motifR.Add(linear(k))
                        motifG.Add(linear(k + 1))
                        motifB.Add(linear(k + 2))
                    End If
                    Dim isCandidate As Boolean
                    If crop.HasValue Then
                        ' Ganz ausserhalb des Ausschnitts, kein Block, der ins Motiv reicht.
                        Dim cr = crop.Value
                        isCandidate = xEnd <= cr.Left OrElse x >= cr.Right OrElse yEnd <= cr.Top OrElse y >= cr.Bottom
                    Else
                        isCandidate = centerX < stripX OrElse centerX >= width - stripX OrElse
                                      centerY < stripY OrElse centerY >= height - stripY
                    End If
                    If isCandidate AndAlso (monochrome OrElse Not clippedBlock(r * cols + c)) Then blocks.Add((c, r))
                Next
            Next
            If motifR.Count = 0 OrElse blocks.Count < FilmBaseMinCandidates Then Return Nothing

            Dim thinnest = {Math.Max(floorOf, ListPercentile(motifR, 0.999)),
                            Math.Max(floorOf, ListPercentile(motifG, 0.999)),
                            Math.Max(floorOf, ListPercentile(motifB, 0.999))}
            Dim thinnestLogMean = (Math.Log10(thinnest(0)) + Math.Log10(thinnest(1)) + Math.Log10(thinnest(2))) / 3.0
            Dim ceilingFactor = Math.Pow(10.0, FilmBaseMaxDensityAboveThinnest)
            Dim candidates = New List(Of (R As Double, G As Double, B As Double, LogMean As Double))()
            For Each b In blocks
                Dim k = (b.Row * cols + b.Col) * 3
                Dim fits = True
                Dim brighterEverywhere = True
                For ch = 0 To 2
                    If linear(k + ch) < FilmBaseMinShareOfThinnest * thinnest(ch) Then fits = False
                    If linear(k + ch) <= ceilingFactor * thinnest(ch) Then brighterEverywhere = False
                Next
                If Not fits OrElse brighterEverywhere OrElse Not isFlat(b.Col, b.Row) Then Continue For
                candidates.Add((linear(k), linear(k + 1), linear(k + 2), (logs(k) + logs(k + 1) + logs(k + 2)) / 3.0))
            Next
            If candidates.Count < FilmBaseMinCandidates Then Return Nothing

            ' Otsu auf der sortierten log-Helligkeit: die Teilung mit der groessten Varianz zwischen
            ' den beiden Gruppen.
            candidates.Sort(Function(p, q) p.LogMean.CompareTo(q.LogMean))
            Dim n = candidates.Count
            Dim total = 0.0
            For Each c In candidates
                total += c.LogMean
            Next
            Dim bestSplit = 0, bestScore = -1.0, running = 0.0
            For k = 1 To n - 1
                running += candidates(k - 1).LogMean
                Dim meanLow = running / k, meanHigh = (total - running) / (n - k)
                Dim score = k * CDbl(n - k) * (meanHigh - meanLow) * (meanHigh - meanLow)
                If score > bestScore Then
                    bestScore = score
                    bestSplit = k
                End If
            Next
            ' Zwei Gruppen: gilt die dunklere, die hellere ist Licht neben dem Film. AUSSER die
            ' dunklere ist erkennbar Motiv, dann ist die hellere der Traeger:
            ' - sie liegt unter der duennsten Bildstelle (Motiv, das bis in den Streifen reicht,
            '   oder die unscharfe Kante des Halters), oder
            ' - beim Farbnegativ ist der Schritt zur helleren Gruppe einer im Film: in allen
            '   Kanaelen aehnlich viel Dichte, wie es die Gradationen der Schichten vorgeben. Vom
            '   orangen Traeger zum Licht daneben steigt dagegen Blau weit, Rot kaum. BEFUND
            '   (Farbnegativ vom LS-5000 ohne Zuschnitt): die Bildraender sind duenner als die Mitte,
            '   lagen damit ueber der duennsten Bildstelle der Mitte, und die Wahl fiel auf das Motiv
            '   im Randstreifen (187/106/73) statt auf den Traeger daneben.
            Dim medianLogMean = Function(fromIndex As Integer, toIndex As Integer) As Double
                                    Return candidates((fromIndex + toIndex - 1) \ 2).LogMean
                                End Function
            Dim medianLog = Function(fromIndex As Integer, toIndex As Integer) As Double()
                                Dim channelR = New List(Of Double)(), channelG = New List(Of Double)(), channelB = New List(Of Double)()
                                For k = fromIndex To toIndex - 1
                                    channelR.Add(candidates(k).R)
                                    channelG.Add(candidates(k).G)
                                    channelB.Add(candidates(k).B)
                                Next
                                Return {Math.Log10(Math.Max(floorOf, ListPercentile(channelR, 0.5))),
                                        Math.Log10(Math.Max(floorOf, ListPercentile(channelG, 0.5))),
                                        Math.Log10(Math.Max(floorOf, ListPercentile(channelB, 0.5)))}
                            End Function
            Dim chosenFrom = 0, chosenTo = n
            If bestSplit > 0 Then
                Dim lowSum = 0.0
                For k = 0 To bestSplit - 1
                    lowSum += candidates(k).LogMean
                Next
                Dim gap = (total - lowSum) / (n - bestSplit) - lowSum / bestSplit
                If gap > FilmBaseGroupGap Then
                    Dim darkerIsMotif = medianLogMean(0, bestSplit) < thinnestLogMean
                    If Not darkerIsMotif Then
                        Dim darker = medianLog(0, bestSplit)
                        Dim brighter = medianLog(bestSplit, n)
                        Dim orange = darker(0) - darker(1) >= OrangeBaseRedOverGreen AndAlso
                                     darker(0) - darker(2) >= OrangeBaseRedOverBlue
                        Dim stepMin = Math.Min(brighter(0) - darker(0), Math.Min(brighter(1) - darker(1), brighter(2) - darker(2)))
                        Dim stepMax = Math.Max(brighter(0) - darker(0), Math.Max(brighter(1) - darker(1), brighter(2) - darker(2)))
                        darkerIsMotif = orange AndAlso stepMax > 0 AndAlso stepMin >= FilmBaseFilmStepMinRatio * stepMax
                    End If
                    If darkerIsMotif Then
                        chosenFrom = bestSplit
                    Else
                        chosenTo = bestSplit
                    End If
                End If
            End If
            If chosenTo - chosenFrom < FilmBaseMinCandidates Then Return Nothing
            ' Die Basis ist duenner als jede belichtete Stelle. Liegt die gewaehlte Gruppe darunter,
            ' war im Streifen kein Traeger (ein randlos gescanntes Bild) - dann gilt das alte Mass.
            If medianLogMean(chosenFrom, chosenTo) < thinnestLogMean Then Return Nothing

            Dim chosenR = New List(Of Double)(), chosenG = New List(Of Double)(), chosenB = New List(Of Double)()
            For k = chosenFrom To chosenTo - 1
                chosenR.Add(candidates(k).R)
                chosenG.Add(candidates(k).G)
                chosenB.Add(candidates(k).B)
            Next
            Dim toByte = Function(value As Double) As Byte
                             Return CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(LinearToSrgb(value) * 255.0)))))
                         End Function
            Return New SKColor(toByte(ListPercentile(chosenR, 0.5)), toByte(ListPercentile(chosenG, 0.5)),
                               toByte(ListPercentile(chosenB, 0.5)), 255)
        End Function

        ''' <summary>Der Wert, unter dem der Anteil <paramref name="fraction"/> der Liste liegt
        ''' (sortiert die Liste dabei).</summary>
        Private Shared Function ListPercentile(values As List(Of Double), fraction As Double) As Double
            If values.Count = 0 Then Return 0.0
            values.Sort()
            Dim index = Math.Max(0, Math.Min(values.Count - 1, CInt(Math.Floor(values.Count * fraction))))
            Return values(index)
        End Function

        ''' <summary>Filmbasis = das hellste Tonwertniveau je Kanal (unbelichteter Träger), dichtester Punkt
        ''' = das dunkelste. Beides als Perzentil statt als Min/Max: ein einzelnes Staubkorn oder ein Kratzer
        ''' würde sonst die gesamte Umrechnung des Bildes festlegen.
        '''
        ''' Eine Stichprobe ist das MITTEL eines Blocks, nicht ein einzelner Bildpunkt. BEFUND
        ''' (Farbnegativ vom LS-5000): der Blaukanal eines Farbnegativs ist dunkel und verrauscht,
        ''' sein 0,5-Perzentil fiel auf die dunkelsten Koernchen statt aufs Motiv. Am Scan lag der
        ''' Dichtepunkt Blau bei 5 statt 11, das Positiv bekam einen Gelbgruenstich (Blau im Mittel
        ''' 117 statt 159). Weil die Vorschau der Monitorkante folgt, hing der Stich zudem an der
        ''' Bildschirmgroesse (Vorschau 2560: Dichte 8, 3840: Dichte 6). Ein Block deckt immer
        ''' denselben Anteil des Bildes ab, die Messung ist damit von der Aufloesung unabhaengig.
        ''' Gemittelt wird im Linearlicht, wie sich Licht durch den Film tatsaechlich mischt.</summary>
        Private Shared Function AnalyzeFilmNegativeCore(bmp As SKBitmap) As (BaseColor As SKColor, DensityColor As SKColor)
            Dim histR = New Integer(255) {}
            Dim histG = New Integer(255) {}
            Dim histB = New Integer(255) {}
            Dim total As Integer = 0

            Dim buffer As Byte() = Nothing
            Dim stride As Integer = 0
            If bmp IsNot Nothing AndAlso TryBorrowBgraBuffer(bmp, buffer, stride) Then
                ' Perzentile sind ab gut hunderttausend Stichproben stabil - mehr Bloecke machten
                ' die Messung nicht genauer, nur die Bloecke kleiner und das Korn wieder sichtbar.
                Dim stepPx = Math.Max(1, CInt(Math.Sqrt(bmp.Width * CDbl(bmp.Height) / 250000.0)))
                Dim area = FindFilmHolderArea(buffer, stride, bmp.Width, bmp.Height, stepPx)
                Dim toLinear = New Double(255) {}
                For i = 0 To 255
                    toLinear(i) = SrgbToLinear(i / 255.0F)
                Next
                Dim toByte = Function(linear As Double) As Integer
                                 Return Math.Max(0, Math.Min(255, CInt(Math.Round(LinearToSrgb(CSng(linear)) * 255.0))))
                             End Function
                For y As Integer = area.Top To area.Bottom - 1 Step stepPx
                    Dim yEnd = Math.Min(area.Bottom, y + stepPx)
                    For x As Integer = area.Left To area.Right - 1 Step stepPx
                        Dim xEnd = Math.Min(area.Right, x + stepPx)
                        Dim sumB = 0.0, sumG = 0.0, sumR = 0.0
                        Dim count = 0
                        For by As Integer = y To yEnd - 1
                            Dim row = by * stride
                            For bx As Integer = x To xEnd - 1
                                Dim o = row + bx * 4
                                If buffer(o + 3) < 8 Then Continue For
                                sumB += toLinear(buffer(o))
                                sumG += toLinear(buffer(o + 1))
                                sumR += toLinear(buffer(o + 2))
                                count += 1
                            Next
                        Next
                        If count = 0 Then Continue For
                        histB(toByte(sumB / count)) += 1
                        histG(toByte(sumG / count)) += 1
                        histR(toByte(sumR / count)) += 1
                        total += 1
                    Next
                Next
            End If

            If total = 0 Then Return (SKColors.White, SKColors.Black)
            Dim baseColor = New SKColor(HistogramPercentile(histR, total, 0.995), HistogramPercentile(histG, total, 0.995), HistogramPercentile(histB, total, 0.995), 255)
            Dim densityColor = New SKColor(HistogramPercentile(histR, total, 0.005), HistogramPercentile(histG, total, 0.005), HistogramPercentile(histB, total, 0.005), 255)
            Return (baseColor, densityColor)
        End Function

        ''' <summary>Wie weit ein Halterstreifen hoechstens ins Bild reicht, je Seite als Anteil.</summary>
        Private Const FilmHolderMaxEdgeFraction As Double = 0.15

        ''' <summary>Die Flaeche, auf der die Negativmessung zaehlt: das ganze Bild ohne den Halter
        ''' des Scanners, falls einer am Rand steht.
        '''
        ''' Ein Filmscan zeigt oft den Halter als schwarzen Streifen. Er ist undurchsichtig, also
        ''' dunkler als jede belichtete Stelle des Films, und schon ein halbes Prozent der Flaeche
        ''' macht ihn zum dichtesten Punkt: das Positiv saeuft ab (Schwarzweiss-Scan vom LS-5000,
        ''' ganz umgekehrt Mittel 30 und 13 Prozent Schwarz, beschnitten 75 und 3). Erkannt wird er
        ''' daran, dass ganze Randzeilen oder -spalten deutlich dunkler sind als der dichteste
        ''' Punkt im INNEREN des Bildes. Ein dunkles Motiv am Rand setzt sich nach innen fort und
        ''' bleibt deshalb stehen; der helle Filmrand zwischen zwei Bildern ist unbelichteter
        ''' Traeger, also gerade die Basis, und wird nie herausgenommen.
        '''
        ''' Nur die MESSUNG laesst den Streifen aus, das Bild bleibt wie es ist.</summary>
        Private Shared Function FindFilmHolderArea(buffer As Byte(), stride As Integer, width As Integer, height As Integer,
                                                   stepPx As Integer) As SKRectI
            Dim full = New SKRectI(0, 0, width, height)
            Dim cols = (width + stepPx - 1) \ stepPx
            Dim rows = (height + stepPx - 1) \ stepPx
            If cols < 20 OrElse rows < 20 Then Return full

            ' Helligkeit je Stichprobe, -1 fuer durchsichtige Stellen.
            Dim luma = New Integer(cols * rows - 1) {}
            For r As Integer = 0 To rows - 1
                Dim row = r * stepPx * stride
                For c As Integer = 0 To cols - 1
                    Dim o = row + c * stepPx * 4
                    luma(r * cols + c) = If(buffer(o + 3) < 8, -1,
                        (114 * buffer(o) + 587 * buffer(o + 1) + 299 * buffer(o + 2)) \ 1000)
                Next
            Next

            ' Der dichteste Punkt des Inneren ist der Massstab.
            Dim maxRows = CInt(rows * FilmHolderMaxEdgeFraction)
            Dim maxCols = CInt(cols * FilmHolderMaxEdgeFraction)
            Dim hist = New Integer(255) {}
            Dim total = 0
            For r As Integer = maxRows To rows - 1 - maxRows
                For c As Integer = maxCols To cols - 1 - maxCols
                    Dim v = luma(r * cols + c)
                    If v < 0 Then Continue For
                    hist(v) += 1
                    total += 1
                Next
            Next
            If total = 0 Then Return full
            Dim innerDensity = CInt(HistogramPercentile(hist, total, 0.005))
            Dim limit = innerDensity - Math.Max(8, innerDensity \ 4)
            ' Ist das Innere selbst schon fast schwarz, ist ein Halter davon nicht zu unterscheiden.
            If limit <= 0 Then Return full

            Dim lineMean = Function(isRow As Boolean, index As Integer, fromIdx As Integer, toIdx As Integer) As Double
                               Dim sum = 0L
                               Dim n = 0
                               For k As Integer = fromIdx To toIdx - 1
                                   Dim v = If(isRow, luma(index * cols + k), luma(k * cols + index))
                                   If v < 0 Then Continue For
                                   sum += v
                                   n += 1
                               Next
                               Return If(n = 0, Double.MaxValue, sum / CDbl(n))
                           End Function

            Dim top = 0
            While top < maxRows AndAlso lineMean(True, top, 0, cols) < limit
                top += 1
            End While
            Dim bottom = 0
            While bottom < maxRows AndAlso lineMean(True, rows - 1 - bottom, 0, cols) < limit
                bottom += 1
            End While
            ' Spalten nur ueber die Zeilen, die stehen bleiben: ein Halter oben und unten zoege
            ' sonst jede Spalte nach unten.
            Dim left = 0
            While left < maxCols AndAlso lineMean(False, left, top, rows - bottom) < limit
                left += 1
            End While
            Dim right = 0
            While right < maxCols AndAlso lineMean(False, cols - 1 - right, top, rows - bottom) < limit
                right += 1
            End While

            ' Die Kante des Halters ist im Scan unscharf. Die Zeilen des Uebergangs liegen schon
            ' ueber der Grenze, tragen aber noch genug Halter, um das Perzentil zu ziehen; ein
            ' schmaler Saum geht deshalb mit.
            Dim rowSeam = Math.Max(1, rows \ 50)
            Dim colSeam = Math.Max(1, cols \ 50)
            If top > 0 Then top = Math.Min(maxRows, top + rowSeam)
            If bottom > 0 Then bottom = Math.Min(maxRows, bottom + rowSeam)
            If left > 0 Then left = Math.Min(maxCols, left + colSeam)
            If right > 0 Then right = Math.Min(maxCols, right + colSeam)
            If top + bottom + left + right = 0 Then Return full

            Return New SKRectI(left * stepPx, top * stepPx,
                               Math.Min(width, (cols - right) * stepPx), Math.Min(height, (rows - bottom) * stepPx))
        End Function

        ''' <summary>Kleinster Tonwert, unterhalb dessen <paramref name="fraction"/> aller gezählten Pixel liegen.</summary>
        Private Shared Function HistogramPercentile(histogram As Integer(), total As Integer, fraction As Double) As Byte
            Dim target = Math.Max(1L, Math.Min(CLng(total), CLng(Math.Round(total * fraction))))
            Dim running As Long = 0
            For i As Integer = 0 To 255
                running += histogram(i)
                If running >= target Then Return CByte(i)
            Next
            Return 255
        End Function


        ' Parst "x1,y1;x2,y2;..." zu sortierten, X-eindeutigen Stützpunkten (0..255) für die Tonwertkurve.
        ' Friend, damit die Preset-Faltung (XmpPresetService.ApplyParametricCurve) die Punktkurve
        ' mit demselben Spline auswertet wie die Engine - frueher lief die Faltung ueber eine eigene
        ' LINEARE Naeherung, die die Kurvenkruemmung verwarf.
        Friend Shared Function ParseCurvePoints(pointsCsv As String) As List(Of (X As Double, Y As Double))
            Dim result As New List(Of (X As Double, Y As Double))()
            If Not String.IsNullOrWhiteSpace(pointsCsv) Then
                For Each pair In pointsCsv.Split(";"c)
                    Dim parts = pair.Split(","c)
                    If parts.Length = 2 Then
                        Dim x As Double
                        Dim y As Double
                        If Double.TryParse(parts(0), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, x) AndAlso
                           Double.TryParse(parts(1), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, y) Then
                            result.Add((Math.Max(0.0, Math.Min(255.0, x)), Math.Max(0.0, Math.Min(255.0, y))))
                        End If
                    End If
                Next
            End If
            result = result.GroupBy(Function(p) p.X).Select(Function(g) g.First()).OrderBy(Function(p) p.X).ToList()
            If result.Count = 0 Then
                result.Add((0, 0))
                result.Add((255, 255))
            ElseIf result.Count = 1 Then
                If result(0).X > 0.0001 Then
                    result.Insert(0, (0, 0))
                Else
                    result.Add((255, 255))
                End If
            End If
            ' Liegt ein Endpunkt innen (Schwarz- oder Weisspunkt gesetzt), wird KEIN Punkt bei 0 bzw.
            ' 255 ergaenzt. Das stand hier frueher: der ergaenzte Punkt machte den Endpunkt fuer PCHIP
            ' zu einem inneren Punkt mit flacher Seite, also Steigung null, und die Bildkette bog die
            ' Kurve dort ab, waehrend der Editor eine Gerade zeichnete. Vor dem ersten und hinter dem
            ' letzten Punkt haelt EvaluateCurveSpline den Wert ohnehin selbst.
            Return result
        End Function


        ''' <summary>Monotonieerhaltende kubische Hermite-Kurve (PCHIP, Fritsch-Carlson) durch die
        ''' Kurvenpunkte. Eine bewusste Entscheidung fuer den Editor, keine Zusage eines pixelgenauen
        ''' Lightroom-Abgleichs.
        '''
        ''' ZWISCHEN ZWEI PUNKTEN BLEIBT DIE KURVE ZWISCHEN DEREN WERTEN. Sie schwingt nicht ueber,
        ''' und steigende Punkte ergeben eine steigende Kurve. Die Hermite-Kurve mit Sehnensteigungen
        ''' davor lief an engen steilen Punkten roh von -22 bis 265, der Editor zeigte dann Flaechen in
        ''' Schwarz und Weiss, die niemand gezogen hat; Adobes Spline aus dem DNG SDK tut das noch viel
        ''' staerker (-251 bis 615). Liegen Punkte auf einer Linie, ist die Kurve dort genau diese
        ''' Linie - auch ungleich verteilt, woran das gleichfoermige Catmull-Rom davor scheiterte.
        '''
        ''' Der Preis: setzt man EINEN Punkt in die Tiefen, biegen die Mitten spuerbar mit ab, ganz
        ''' aehnlich wie bei Adobe. Ein eigener Weg nur fuer importierte Presets waere ein zweites
        ''' Kurvenmodell. Zahlen in LIGHTROOM_ANGLEICH.md.</summary>
        Friend Shared Function EvaluateCurveSpline(points As List(Of (X As Double, Y As Double)), x As Double) As Double
            Dim n = points.Count
            If n = 0 Then Return x
            If x <= points(0).X Then Return points(0).Y
            If x >= points(n - 1).X Then Return points(n - 1).Y

            Dim segIndex = 0
            For i As Integer = 0 To n - 2
                If x >= points(i).X AndAlso x <= points(i + 1).X Then
                    segIndex = i
                    Exit For
                End If
            Next

            Dim p1 = points(segIndex)
            Dim p2 = points(segIndex + 1)
            Dim span = p2.X - p1.X
            If span <= 0.0001 Then Return p1.Y
            Dim t = (x - p1.X) / span
            Dim t2 = t * t
            Dim t3 = t2 * t

            Dim tangentAtP1 = PchipSlope(points, segIndex) * span
            Dim tangentAtP2 = PchipSlope(points, segIndex + 1) * span

            Return (2 * t3 - 3 * t2 + 1) * p1.Y +
                   (t3 - 2 * t2 + t) * tangentAtP1 +
                   (-2 * t3 + 3 * t2) * p2.Y +
                   (t3 - t2) * tangentAtP2
        End Function

        ''' <summary>Die Kurvenform der Referenz fuer Punkt- und Kanalkurven: natuerlicher kubischer Spline
        ''' durch die Punkte (zweite Ableitung an den Enden null), auf 0 bis 255 geklemmt.
        '''
        ''' Gemessen an einem Kanalkurven-Preset (Diagnostics/Reglereichung): dieselben drei Kanalkurven im Raum der
        ''' Referenz trafen deren Bild mit diesem Spline auf dE 3,2, mit PCHIP auf 6,9. PCHIP hob die
        ''' Gruenkurve (0,11 79,82 ...) in den Tiefen staerker an (bei 10 auf 19,5 statt 15,9), und im
        ''' ProPhoto-Raum wurde daraus ein Gruenstich in dunklen Haaren und Vorhaengen. Der Preis ist
        ''' das Ueberschwingen bei engen steilen Punkten, das die Klemmung abfaengt. Die Luminanzkurve
        ''' bleibt bei PCHIP (EvaluateCurveSpline).</summary>
        Friend Shared Function EvaluateCurveSplineReference(points As List(Of (X As Double, Y As Double)), x As Double) As Double
            Dim n = points.Count
            If n = 0 Then Return x
            If x <= points(0).X Then Return points(0).Y
            If x >= points(n - 1).X Then Return points(n - 1).Y
            If n = 2 Then
                Dim run = points(1).X - points(0).X
                If run <= 0.0001 Then Return points(0).Y
                Return points(0).Y + (points(1).Y - points(0).Y) * (x - points(0).X) / run
            End If
            ' Zweite Ableitungen ueber das tridiagonale System (Thomas-Verfahren).
            Dim m = New Double(n - 1) {}
            Dim c = New Double(n - 1) {}
            Dim d = New Double(n - 1) {}
            For i = 1 To n - 2
                Dim h0 = Math.Max(points(i).X - points(i - 1).X, 0.0001)
                Dim h1 = Math.Max(points(i + 1).X - points(i).X, 0.0001)
                Dim a = h0
                Dim b = 2.0 * (h0 + h1)
                Dim cc = h1
                Dim r = 6.0 * ((points(i + 1).Y - points(i).Y) / h1 - (points(i).Y - points(i - 1).Y) / h0)
                Dim denom = b - a * c(i - 1)
                c(i) = cc / denom
                d(i) = (r - a * d(i - 1)) / denom
            Next
            For i = n - 2 To 1 Step -1
                m(i) = d(i) - c(i) * m(i + 1)
            Next
            Dim seg = 0
            For i = 0 To n - 2
                If x <= points(i + 1).X Then seg = i : Exit For
            Next
            Dim p1 = points(seg)
            Dim p2 = points(seg + 1)
            Dim h = Math.Max(p2.X - p1.X, 0.0001)
            Dim t1 = (p2.X - x) / h
            Dim t2 = (x - p1.X) / h
            Dim y = m(seg) * t1 * t1 * t1 * h * h / 6.0 + m(seg + 1) * t2 * t2 * t2 * h * h / 6.0 +
                    (p1.Y - m(seg) * h * h / 6.0) * t1 + (p2.Y - m(seg + 1) * h * h / 6.0) * t2
            Return Math.Max(0.0, Math.Min(255.0, y))
        End Function

        ''' <summary>Die Kurvenform je Kanal: der Spline der Referenz fuer Punkt- und Kanalkurven,
        ''' PCHIP fuer die Luminanzkurve.</summary>
        Friend Shared Function EvaluateCurveFor(points As List(Of (X As Double, Y As Double)), x As Double,
                                                referenceSpline As Boolean) As Double
            Return If(referenceSpline, EvaluateCurveSplineReference(points, x), EvaluateCurveSpline(points, x))
        End Function

        ''' <summary>Die Steigung der Kurve im Punkt <paramref name="index"/> nach Fritsch-Carlson.
        '''
        ''' AN DEN ENDEN die Sehne des Randabschnitts - dasselbe wie ein geradlinig fortgesetzter
        ''' Nachbar. Ein verdoppelter Endpunkt halbierte dort frueher die Steigung, und schon die
        ''' unveraenderte Kurve aus zwei Punkten wurde zur S-Kurve.
        '''
        ''' INNEN: kehrt die Richtung um oder bleibt eine Seite flach, ist die Steigung null - sonst
        ''' schwaenge die Kurve ueber den Punkt hinaus. Andernfalls das nach den Abschnittsbreiten
        ''' gewichtete harmonische Mittel der beiden Sehnen. Sind beide Sehnen gleich (Punkte auf einer
        ''' Linie), ist das genau diese Steigung.</summary>
        Private Shared Function PchipSlope(points As List(Of (X As Double, Y As Double)), index As Integer) As Double
            Dim n = points.Count
            If index <= 0 Then Return HermiteSlope(points(0), points(1))
            If index >= n - 1 Then Return HermiteSlope(points(n - 2), points(n - 1))
            Dim left = HermiteSlope(points(index - 1), points(index))
            Dim right = HermiteSlope(points(index), points(index + 1))
            If left * right <= 0 Then Return 0
            Dim widthLeft = points(index).X - points(index - 1).X
            Dim widthRight = points(index + 1).X - points(index).X
            Dim weightLeft = 2 * widthRight + widthLeft
            Dim weightRight = widthRight + 2 * widthLeft
            Return (weightLeft + weightRight) / (weightLeft / left + weightRight / right)
        End Function

        ''' <summary>Steigung der Sehne zwischen zwei Punkten. Fallen beide auf dasselbe X, gibt es
        ''' keine Richtung; dann flach statt einer Division durch null.</summary>
        Private Shared Function HermiteSlope(a As (X As Double, Y As Double), b As (X As Double, Y As Double)) As Double
            Dim run = b.X - a.X
            If run <= 0.0001 Then Return 0
            Return (b.Y - a.Y) / run
        End Function

        ' Rohe Histogramm-Zähldaten je Kanal (R/G/B/Luminanz) für den Kurven-Editor.
        ''' <param name="minAlpha">Ab welcher Deckung ein Punkt zählt. Ab Werk alles, was überhaupt
        ''' sichtbar ist: ganz durchsichtige Stellen (freigestelltes PNG, Ecken nach dem Begradigen)
        ''' gehören nicht zum Foto. Sonst zählte jeder leere Punkt als Schwarz, und ein Berg ganz
        ''' links drückte die eigentliche Verteilung flach. Für eine einzelne Ebene 128.</param>
        Public Shared Function BuildChannelHistogramCounts(source As SKBitmap, Optional minAlpha As Integer = 1) As (R As Integer(), G As Integer(), B As Integer(), L As Integer())
            Dim r = New Integer(255) {}
            Dim g = New Integer(255) {}
            Dim b = New Integer(255) {}
            Dim l = New Integer(255) {}
            If source Is Nothing Then Return (r, g, b, l)

            Dim hasAlpha = source.AlphaType <> SKAlphaType.Opaque
            Dim stepX = Math.Max(1, source.Width \ 400)
            Dim stepY = Math.Max(1, source.Height \ 400)
            For y As Integer = 0 To source.Height - 1 Step stepY
                For x As Integer = 0 To source.Width - 1 Step stepX
                    Dim c = source.GetPixel(x, y)
                    If hasAlpha AndAlso c.Alpha < minAlpha Then Continue For
                    r(c.Red) += 1
                    g(c.Green) += 1
                    b(c.Blue) += 1
                    Dim lum = CInt(Math.Max(0, Math.Min(255, c.Red * 0.299 + c.Green * 0.587 + c.Blue * 0.114)))
                    l(lum) += 1
                Next
            Next
            Return (r, g, b, l)
        End Function

        Public Shared Function BuildChannelHistogramCounts(sourcePath As String) As (R As Integer(), G As Integer(), B As Integer(), L As Integer())
            Try
                Using original = DecodeHistogramSource(sourcePath)
                    Return BuildChannelHistogramCounts(original)
                End Using
            Catch
                Return (New Integer(255) {}, New Integer(255) {}, New Integer(255) {}, New Integer(255) {})
            End Try
        End Function



        ''' <summary>ANKER-Farbtöne der acht HSL-Bänder (Grad), Reihenfolge Rot..Magenta. Adobes
        ''' HSL-Modell interpoliert die Regler GLATT zwischen diesen Ankern: ein Pixel genau auf einem
        ''' Anker bekommt den vollen Bandwert, dazwischen eine weiche Mischung der beiden Nachbaranker.
        ''' Frueher lagen hier Band-GRENZEN mit flachem Kern + 10 Grad Rand-Blending - das ueberdehnte
        ''' jedes Band (voller Wert ueber den ganzen Kern), waehrend Adobe schon ab dem Anker abfaellt.
        ''' Rot ueberlaeuft den Nullpunkt: nach Magenta (315) folgt Rot (0 bzw. 360).</summary>
        Private Shared ReadOnly HslBandCenters As Double() = {0.0, 30.0, 60.0, 120.0, 180.0, 225.0, 270.0, 315.0}

        Private Shared Sub GetHslBandValues(index As Integer, adj As ImageAdjustments,
                                            ByRef hueShift As Single, ByRef satShift As Single, ByRef lumShift As Single)
            Select Case index
                Case 0 : hueShift = adj.RedHue : satShift = adj.RedSaturation : lumShift = adj.RedLuminance
                Case 1 : hueShift = adj.OrangeHue : satShift = adj.OrangeSaturation : lumShift = adj.OrangeLuminance
                Case 2 : hueShift = adj.YellowHue : satShift = adj.YellowSaturation : lumShift = adj.YellowLuminance
                Case 3 : hueShift = adj.GreenHue : satShift = adj.GreenSaturation : lumShift = adj.GreenLuminance
                Case 4 : hueShift = adj.AquaHue : satShift = adj.AquaSaturation : lumShift = adj.AquaLuminance
                Case 5 : hueShift = adj.BlueHue : satShift = adj.BlueSaturation : lumShift = adj.BlueLuminance
                Case 6 : hueShift = adj.PurpleHue : satShift = adj.PurpleSaturation : lumShift = adj.PurpleLuminance
                Case Else : hueShift = adj.MagentaHue : satShift = adj.MagentaSaturation : lumShift = adj.MagentaLuminance
            End Select
        End Sub

        ''' <summary>Die Regler des Farbbands, in dem der Farbton liegt - an den Bandgrenzen WEICH in
        ''' das Nachbarband übergeblendet.
        '''
        ''' Vorher wählte diese Funktion hart per Select Case. Das machte das Ergebnis genau auf einer
        ''' Grenze unstetig: gemessen ergaben (255,191,0) und (255,192,0) - ein Tonwert
        ''' Unterschied im Grünkanal, Farbton 44,94 gegen 45,18 - einen Sprung von 153 Tonwerten,
        ''' sobald die Nachbarbänder verschieden eingestellt waren. Im Bild war das eine sichtbare
        ''' harte Kante quer durch jeden weichen Farbverlauf, der eine Bandgrenze kreuzt (Himmel,
        ''' Hauttöne). Aufgefallen ist es, weil derselbe Farbton in Single und Double auf verschiedene
        ''' Seiten der Grenze fiel - das war aber nur der Bote, nicht die Ursache.
        '''
        ''' Auf der Grenze selbst mischen beide Bänder je zur Hälfte, der Verlauf dorthin ist
        ''' smoothstep-geglättet (Ableitung an beiden Enden null, sonst wäre die Kante nur verschoben
        ''' statt beseitigt).</summary>
        Private Shared Sub GetHslBandAdjustments(hue As Double, adj As ImageAdjustments, ByRef hueShift As Single, ByRef satShift As Single, ByRef lumShift As Single)
            Dim h = ((hue Mod 360.0) + 360.0) Mod 360.0

            ' Anker-Paar finden, zwischen dem der Farbton liegt (Kreis: nach Magenta 315 folgt Rot 360).
            Dim lo = 7
            For k = 0 To 7
                If h < HslBandCenters(k) Then
                    lo = (k + 7) Mod 8          ' voriger Anker
                    Exit For
                End If
            Next
            Dim hi = (lo + 1) Mod 8

            ' Kreis-Distanz vom unteren Anker und Spannweite zum oberen (beide ueber 360 gewickelt).
            Dim span = HslBandCenters(hi) - HslBandCenters(lo)
            If span <= 0.0 Then span += 360.0
            Dim pos = h - HslBandCenters(lo)
            If pos < 0.0 Then pos += 360.0

            ' VON ANKER ZU ANKER GLATT UEBERBLENDEN (smoothstep ueber den ganzen Abstand, die
            ' Ableitung an beiden Ankern null): keine Kante quer durch einen Verlauf, der eine
            ' Bandgrenze kreuzt.
            '
            ' KEIN KERN MIT VOLLER WIRKUNG MEHR. Ein Kern von 0,30 (jedes Band voll auf seinem
            ' inneren Bereich, Ueberblendung nur in den mittleren 40 Prozent) war gegen echte
            ' Bildfarben gewaehlt, ohne Referenz. Gegen den DNG-Konverter gemessen (2026-10-25, 62
            ' Bilder, alle 40 Stellungen hsl-*+-60) trifft die glatte Ueberblendung besser: im
            ' Mittel 39,6 statt 37,3 Prozent, 28 Stellungen besser, 11 schlechter (Aqua, Magenta
            ' Saettigung -60, Blau Farbton). Und der steile Uebergang verstaerkte Rauschen: liegen
            ' zwei Nachbarbaender weit auseinander (ein Kanalkurven-Preset: Blau -7, Lila +60 Farbton, Saettigung
            ' 0 gegen -63), sprangen einzelne Bildpunkte, deren Farbton um die Grenze schwankt;
            ' eine halbe 8-Bit-Stufe am Eingang aenderte bei 0,118 Prozent der Bildpunkte die Farbe
            ' um mehr als 3 dE, glatt bei 0,036 Prozent (TEL_0674, Schriftzug im Hintergrund).
            Dim t = If(span > 0.0, pos / span, 0.0)
            If t < 0.0 Then t = 0.0 Else If t > 1.0 Then t = 1.0
            Dim w = CSng(t * t * (3.0 - 2.0 * t))

            Dim h0, s0, l0, h1, s1, l1 As Single
            GetHslBandValues(lo, adj, h0, s0, l0)
            GetHslBandValues(hi, adj, h1, s1, l1)
            hueShift = h0 + (h1 - h0) * w
            satShift = s0 + (s1 - s0) * w
            lumShift = l0 + (l1 - l0) * w

            ' Fassung 1 des Farbmischers (ImageAdjustments.MixerVersion): zwischen Aqua und Lila
            ' tragen Aqua und Blau ihre Gewichte aus MixerVersion1.AquaBlueWeights statt aus der
            ' Ueberblendung oben, fuer alle drei Teile. Gerechnet als Korrektur auf das Ergebnis oben,
            ' genau wie in der gemessenen Kopie; zwischen Blau und Lila hebt sie sich bis auf die
            ' Rundung auf. Hier kommt die Kopie aus ReferenceHslLuminance an, die die Fassung nur traegt,
            ' wo sie wirkt; deshalb genuegt der Blick auf die Zahl (je Bildpunkt gefragt).
            Dim wAqua As Double, wBlue As Double
            If adj.MixerVersion >= 1 AndAlso MixerVersion1.AquaBlueWeights(h, wAqua, wBlue) Then
                Dim stdAqua = If(lo = 4, 1.0 - w, If(hi = 4, CDbl(w), 0.0))
                Dim stdBlue = If(lo = 5, 1.0 - w, If(hi = 5, CDbl(w), 0.0))
                Dim ah, asat, al, bh, bs, bl As Single
                GetHslBandValues(4, adj, ah, asat, al)
                GetHslBandValues(5, adj, bh, bs, bl)
                hueShift = CSng(hueShift + ah * (wAqua - stdAqua) + bh * (wBlue - stdBlue))
                satShift = CSng(satShift + asat * (wAqua - stdAqua) + bs * (wBlue - stdBlue))
                lumShift = CSng(lumShift + al * (wAqua - stdAqua) + bl * (wBlue - stdBlue))
            End If
        End Sub




        ''' <summary>Die Farbmatrix eines Presets - einzige Quelle für ApplyFilterPreset UND die
        ''' verschmolzene Punktoperationskette. Nothing heißt "keine Matrix": unbekanntes Preset oder
        ''' "weich" (das ist ein Weichzeichner, kein Farbfilter).
        ''' Skia liest die 5. Matrixspalte (Offset) in der Skala 0..1, NICHT 0..255 - gemessen:
        ''' Offset 0.1 auf Grau 100 ergibt 126, also +25.5 Tonwerte. Die Offsets unten
        ''' sind aber als TONWERTE gemeint. Ohne die Division waren mehrere Presets unbrauchbar:
        ''' "Vintage" lieferte reines Weiss, "Warm"/"Kuehl" knallorange bzw. knallblau. Die Zahlen
        ''' bleiben in Tonwerten lesbar, geteilt wird hier.
        ''' </summary>
        Friend Shared Function BuildFilterPresetMatrix(preset As String) As Single()
            Dim matrix As Single() = Nothing
            Select Case preset.Trim().ToLowerInvariant()
                Case "s/w", "schwarzweiss", "schwarzweiß"
                    matrix = New Single() {
                        0.299F, 0.587F, 0.114F, 0, 0,
                        0.299F, 0.587F, 0.114F, 0, 0,
                        0.299F, 0.587F, 0.114F, 0, 0,
                        0, 0, 0, 1, 0
                    }
                Case "warm"
                    ' Werte angezogen: bei 50 % Standardstaerke war der Look zuvor
                    ' praktisch unsichtbar (Kanalshift 12) - siehe Kommentar an DefaultFilterStrength.
                    matrix = New Single() {
                        1.12F, 0.02F, 0, 0, 8.0F / 255.0F,
                        0, 1.03F, 0, 0, 2.0F / 255.0F,
                        0, 0, 0.88F, 0, -10.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "kühl", "kuehl"
                    matrix = New Single() {
                        0.92F, 0, 0, 0, -4.0F / 255.0F,
                        0, 1.01F, 0, 0, 0,
                        0, 0, 1.1F, 0, 8.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "sepia"
                    matrix = New Single() {
                        0.393F, 0.769F, 0.189F, 0, 0,
                        0.349F, 0.686F, 0.168F, 0, 0,
                        0.272F, 0.534F, 0.131F, 0, 0,
                        0, 0, 0, 1, 0
                    }
                Case "matt"
                    ' Werte angezogen (vorher Kanalshift 15). Matt = flacher Kontrast mit
                    ' leicht warmem Grundton.
                    matrix = New Single() {
                        0.84F, 0.06F, 0.04F, 0, 26.0F / 255.0F,
                        0.04F, 0.84F, 0.04F, 0, 24.0F / 255.0F,
                        0.04F, 0.06F, 0.80F, 0, 20.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "cross"
                    ' Werte angezogen (vorher Kanalshift 15). Kreuzentwicklung lebt von
                    ' GEGENLAEUFIGEN Kanaelen: Lichter ins Gruengelbe, Schatten ins Blaue.
                    matrix = New Single() {
                        1.22F, 0, 0, 0, -16.0F / 255.0F,
                        0, 1.06F, 0, 0, 6.0F / 255.0F,
                        0, 0, 0.82F, 0, 26.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "dramatisch"
                    ' Kräftiger Kontrast (Faktor 1,4), ein Viertel zur Luminanz entsättigt, damit die
                    ' Spreizung die Farben nicht aufbläht, und das Mittelgrau leicht abgedunkelt
                    ' (128 auf 120).
                    matrix = New Single() {
                        1.155F, 0.206F, 0.04F, 0, -58.0F / 255.0F,
                        0.105F, 1.256F, 0.04F, 0, -59.0F / 255.0F,
                        0.105F, 0.206F, 1.09F, 0, -60.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "weich"
                    ' Echte räumliche Unschärfe statt nur einer Farbmatrix - eine Farbmatrix wirkt pro
                    ' Pixel und kann strukturell nicht weichzeichnen. Steht nur im selben Select Case,
                    ' ist aber KEIN Farbfilter: der Aufrufer fängt es vor der Matrix ab.
                    Return Nothing
                Case "noir"
                    matrix = New Single() {
                        0.404F, 0.792F, 0.154F, 0, -38.0F / 255.0F,
                        0.404F, 0.792F, 0.154F, 0, -38.0F / 255.0F,
                        0.404F, 0.792F, 0.154F, 0, -38.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "duoton", "duotone"
                    ' Echter Zweifarb-Verlauf über die Luminanz: dunkles Indigo (Schatten) zu sattem Orange (Lichter).
                    ' Jeder Pixel landet exakt auf der Verlaufslinie zwischen den beiden Zielfarben - unabhängig
                    ' vom Ausgangston. Endpunkte sind bewusst kräftig/gesättigt, nicht Richtung Weiß.
                    matrix = New Single() {
                        0.2815F, 0.5525F, 0.1073F, 0, 15.0F / 255.0F,
                        0.1759F, 0.3453F, 0.0671F, 0, 15.0F / 255.0F,
                        -0.0235F, -0.0460F, -0.0089F, 0, 60.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "vhs"
                    ' Deutlich kühlerer Cyan-/Blaustich mit sichtbarem Kanal-Bluten, typisch für Analogvideo.
                    matrix = New Single() {
                        0.70F, 0.15F, 0.15F, 0, 0,
                        0.10F, 0.85F, 0.15F, 0, 4.0F / 255.0F,
                        0.05F, 0.20F, 0.85F, 0, 10.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case "bild auf alt", "alt", "antik", "vintage"
                    ' Ein vergilbter Abzug: zu zwei Dritteln entsättigt (Rec.601), gelbbraun getönt,
                    ' Schwarz angehoben (30/24/14) und Weiß abgesenkt (249/223/167). Lag vorher als
                    ' blosser Warmton gemessen dicht bei "Warm".
                    matrix = New Single() {
                        0.468F, 0.329F, 0.064F, 0, 30.0F / 255.0F,
                        0.151F, 0.571F, 0.058F, 0, 24.0F / 255.0F,
                        0.116F, 0.229F, 0.254F, 0, 14.0F / 255.0F,
                        0, 0, 0, 1, 0
                    }
                Case Else
                    Return Nothing
            End Select
            Return matrix
        End Function

        ''' Blendet eine leicht gaußgeweichzeichnete Kopie über das scharfe Original - der Radius
        ''' bleibt bewusst klein/fest ("leicht"), die Stärke steuert nur die Überblend-Deckkraft.
        Private Shared Function ApplySoftFocusBlur(source As SKBitmap, strength As Single) As SKBitmap
            strength = Clamp(strength, 0, 1)
            If strength <= 0 Then Return source
            Using blurred = ApplyNoiseReduction(source, 0.3F)
                ' Eine Kopie der Quelle als Grund, kein frisch angelegtes Bitmap: dessen Inhalt ist
                ' unbestimmt, und ueber ihm entschied der Speicher mit, was am Rand stand.
                Dim result = CloneBitmap(source)
                Using canvas = New SKCanvas(result)
                    Using paint = New SKPaint With {.Color = New SKColor(255, 255, 255, ClampToByte(255 * strength))}
                        DrawBitmapShared(canvas, blurred, 0, 0, paint)
                    End Using
                End Using
                Return result
            End Using
        End Function

        ''' <summary>Sigma des Weichzeichners bei voller Staerke, als Anteil der kurzen Bildkante.
        ''' Bei einem Bild mit 4000 Punkten kurzer Kante sind das 100 Punkte: das Motiv ist dann
        ''' nur noch als Farbflaeche zu erkennen, und mehr braucht ein Weichzeichner nicht.</summary>
        Private Const ImageBlurSigmaShare As Single = 0.025F

        ''' <summary>Der Weichzeichner des Panels: ein Gauss ueber das ganze Bild.
        '''
        ''' DIE REICHWEITE IST EIN ANTEIL DER BILDGROESSE, wie bei der Klarheit. In Bildpunkten
        ''' gezaehlt waere derselbe Wert in der verkleinerten Vorschau ein Vielfaches staerker als im
        ''' Export. Deshalb steht der Regler auch nicht in HasScaleSensitiveStages.
        '''
        ''' DIE KENNLINIE IST QUADRATISCH: die ersten Prozente sollen ein leichtes Weichzeichnen
        ''' geben und nicht schon einen Radius von zehn Punkten. Bei 10 liegt das Sigma bei einem
        ''' Hundertstel des Hoechstwerts, bei 50 bei einem Viertel.
        '''
        ''' DER RAND WIRD GEKLEMMT. Skia mittelt ohne Angabe gegen Durchsichtig, und bei diesen
        ''' Radien liefe dann ein dunkler, halb durchsichtiger Saum um das ganze Bild.</summary>
        ''' <param name="amount">0 bis 1.</param>
        Private Shared Function ApplyImageBlur(source As SKBitmap, amount As Single) As SKBitmap
            Dim a = Clamp(amount, 0, 1)
            If a <= 0 Then Return source
            Dim sigma = BlurReferenceEdge(source.Width, source.Height) * ImageBlurSigmaShare * a * a
            ' Unter einem halben Punkt rechnet Skia nichts Sichtbares, das Bild bliebe gleich.
            If sigma < 0.5F Then Return source
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            BlurInto(result, source, sigma, clampEdges:=True, asMask:=False)
            Return result
        End Function

        ''' <summary>Sigma der vollen Tilt-Shift-Unschaerfe bei Staerke 100, als Anteil der kurzen
        ''' Bildkante. Wie beim Weichzeichner ein Anteil, damit Vorschau und Export gleich aussehen.</summary>
        Private Const TiltShiftSigmaShare As Single = 0.02F

        ''' <summary>Anteil des vollen Sigmas fuer die mittlere Stufe des Verlaufs.</summary>
        Private Const TiltShiftMidShare As Single = 0.35F

        ''' <summary>Tilt-Shift: ein scharfes Band durch die Mitte, quer dazu wachsende Unschaerfe.
        '''
        ''' ZWEI UNSCHAERFESTUFEN STATT EINER. Eine echte verschwenkte Optik wird mit dem Abstand zur
        ''' Schaerfeebene immer unschaerfer. Mit nur einem Gauss, der nach aussen deckender
        ''' ueberblendet wird, laege im Uebergang ein scharfes Bild unter einem unscharfen, und das
        ''' sieht nach Nebel aus statt nach Unschaerfe. Mit einer mittleren Stufe dazwischen ist der
        ''' Verlauf nah genug an einem wachsenden Radius, und es bleibt bei zwei Weichzeichnern.
        '''
        ''' DER ABSTAND IST AUF DIE BILDAUSDEHNUNG QUER ZUM BAND BEZOGEN. Bei 0 Grad ist das die
        ''' Bildhoehe, bei 90 Grad die Breite, dazwischen die Projektion beider. So bedeutet dieselbe
        ''' Bandbreite bei jeder Neigung denselben Anteil des Bildes.
        '''
        ''' Gemischt werden alle vier Bytes gleich, die Reihenfolge der Kanaele spielt also keine Rolle,
        ''' und auf vormultiplizierten Werten bleibt eine Mischung gueltig.</summary>
        ''' <param name="amount">0 bis 1.</param>
        ''' <param name="angleDegrees">Neigung des Bandes, positiv gegen den Uhrzeigersinn.</param>
        Private Shared Function ApplyTiltShift(source As SKBitmap, amount As Single, centerXPercent As Single, centerYPercent As Single,
                                               angleDegrees As Single, focus As Single, transition As Single) As SKBitmap
            Dim a = Clamp(amount, 0, 1)
            If a <= 0 Then Return source
            Dim w = source.Width, h = source.Height
            Dim area = StageRect(w, h)
            Dim sigma = Math.Min(area.Width, area.Height) * TiltShiftSigmaShare * a
            If sigma < 0.5F Then Return source

            Dim theta = Clamp(angleDegrees, -90, 90) * CSng(Math.PI) / 180.0F
            Dim nx = CSng(Math.Sin(theta)), ny = CSng(Math.Cos(theta))
            Dim extent = Math.Max(1.0F, Math.Abs(area.Width * nx) + Math.Abs(area.Height * ny))
            Dim cx = area.Left + area.Width * Clamp(centerXPercent, 0, 100) / 100.0F
            Dim cy = area.Top + area.Height * Clamp(centerYPercent, 0, 100) / 100.0F
            Dim half = Clamp(focus, 0, 100) / 100.0F * 0.5F
            Dim ramp = Math.Max(0.01F, Clamp(transition, 0, 100) / 100.0F * 0.5F)

            Dim full = GaussianClamped(source, sigma)
            Dim midSigma = sigma * TiltShiftMidShare
            Dim mid = If(midSigma >= 0.5F, GaussianClamped(source, midSigma), Nothing)
            Try
                Dim srcBuf As Byte() = Nothing, midBuf As Byte() = Nothing, fullBuf As Byte() = Nothing
                Dim length, stride, ri, gi, bi, ai As Integer
                Dim midLength, fullLength, midStride, fullStride As Integer
                If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return source
                Try
                    If Not TryRentRgbaLikeBuffer(full, fullBuf, fullLength, fullStride, ri, gi, bi, ai) Then Return source
                    If mid IsNot Nothing AndAlso Not TryRentRgbaLikeBuffer(mid, midBuf, midLength, midStride, ri, gi, bi, ai) Then Return source
                    Dim lowBuf = If(midBuf, srcBuf)
                    Dim result = New SKBitmap(w, h, source.ColorType, source.AlphaType)
                    Dim dst = New Byte(length - 1) {}
                    ForEachRow(w, h, Sub(y)
                                         Dim row = y * stride
                                         Dim dy = (y + 0.5F - cy) * ny
                                         For x = 0 To w - 1
                                             Dim u = Math.Abs((x + 0.5F - cx) * nx + dy) / extent
                                             Dim t = Clamp((u - half) / ramp, 0, 1)
                                             Dim o = row + x * 4
                                             If t <= 0 Then
                                                 dst(o) = srcBuf(o) : dst(o + 1) = srcBuf(o + 1)
                                                 dst(o + 2) = srcBuf(o + 2) : dst(o + 3) = srcBuf(o + 3)
                                                 Continue For
                                             End If
                                             t = t * t * (3.0F - 2.0F * t)
                                             ' Erste Haelfte scharf nach mittel, zweite mittel nach voll.
                                             Dim fromBuf As Byte(), toBuf As Byte(), k As Single
                                             If t < 0.5F Then
                                                 fromBuf = srcBuf : toBuf = lowBuf : k = t * 2.0F
                                             Else
                                                 fromBuf = lowBuf : toBuf = fullBuf : k = (t - 0.5F) * 2.0F
                                             End If
                                             For c = 0 To 3
                                                 Dim f = CSng(fromBuf(o + c))
                                                 dst(o + c) = ClampToByte(f + (toBuf(o + c) - f) * k)
                                             Next
                                         Next
                                     End Sub)
                    CommitBgraBuffer(result, dst)
                    Return result
                Finally
                    ReturnPooledBuffer(srcBuf)
                    ReturnPooledBuffer(midBuf)
                    ReturnPooledBuffer(fullBuf)
                End Try
            Finally
                full.Dispose()
                mid?.Dispose()
            End Try
        End Function

        ''' <summary>Ab so vielen Bildpunkten lohnt das Weichzeichnen in Baendern.</summary>
        Private Const BlurBandMinimumPixels As Long = 500000

        ''' <summary>Zeichnet <paramref name="source"/> mit Skias Weichzeichner nach
        ''' <paramref name="result"/> (gleiche Groesse), in Baendern auf allen Kernen, wo das geht.
        '''
        ''' Skia rechnet den Weichzeichner auf EINEM Faden, an 24 Megapixeln rund 180 ms. Ein
        ''' Bildpunkt haengt aber nur von seiner Umgebung ab. Jedes Band bekommt deshalb seine
        ''' Zeilen der Quelle plus einen Ueberstand, der weiter reicht als der Kern (dreimal ein
        ''' Kasten von rund 1,9 Sigma, also knapp 3 Sigma; genommen werden 4 Sigma plus 8 Zeilen),
        ''' und eine Zeichenflaeche ueber seinen Zeilen des Ziels. Das Ergebnis ist bytegleich mit
        ''' dem Lauf am Stueck. Je groesser der Radius, desto hoeher die Baender und desto weniger
        ''' davon; passen keine zwei, laeuft es wie bisher am Stueck (<paramref name="drawWhole"/>).
        ''' </summary>
        ''' <param name="source">Die Bildpunkte der Quelle; Nothing, wenn sie nicht erreichbar sind.</param>
        ''' <param name="clampEdges">Der Rand wird geklemmt statt gegen Durchsichtig gemittelt.</param>
        ''' <param name="asMask">Zeichnen einer Maske (weiss, ueberblendet) statt Ersetzen.</param>
        ''' <param name="drawWhole">Zeichnet die ganze Quelle mit dem uebergebenen Stift.</param>
        Friend Shared Sub BlurInto(result As SKBitmap, source As SKPixmap, sigma As Single, clampEdges As Boolean,
                                   asMask As Boolean, drawWhole As Action(Of SKCanvas, SKPaint))
            Dim makePaint = Function() As SKPaint
                                Dim paint = New SKPaint()
                                paint.ImageFilter = If(clampEdges, SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp),
                                                       SKImageFilter.CreateBlur(sigma, sigma))
                                If asMask Then paint.Color = SKColors.White Else paint.BlendMode = SKBlendMode.Src
                                Return paint
                            End Function
            Dim w = result.Width, h = result.Height
            Dim cores = Environment.ProcessorCount
            Dim halo = CInt(Math.Ceiling(sigma * 4.0F)) + 8
            Dim bandHeight = Math.Max(Math.Max(64, (h + cores - 1) \ cores), 4 * halo)
            Dim bands = (h + bandHeight - 1) \ bandHeight
            Dim sourcePixels = If(source Is Nothing, IntPtr.Zero, source.GetPixels())
            Dim resultPixels = result.GetPixels()
            If cores < 2 OrElse bands < 2 OrElse CLng(w) * h < BlurBandMinimumPixels OrElse sourcePixels = IntPtr.Zero OrElse
               resultPixels = IntPtr.Zero OrElse source.Width <> w OrElse source.Height <> h Then
                Using canvas = New SKCanvas(result), paint = makePaint()
                    Try
                        canvas.Clear(SKColors.Transparent)
                        drawWhole(canvas, paint)
                    Finally
                        paint.ImageFilter?.Dispose()
                    End Try
                End Using
                Return
            End If
            Dim sourceInfo = source.Info, resultInfo = result.Info
            Dim sourceStride = source.RowBytes, resultStride = result.RowBytes
            Parallel.For(0, bands,
                Sub(n)
                    Dim y0 = n * bandHeight
                    Dim y1 = Math.Min(h, y0 + bandHeight)
                    Dim q0 = Math.Max(0, y0 - halo)
                    Dim q1 = Math.Min(h, y1 + halo)
                    Dim partInfo = New SKImageInfo(w, q1 - q0, sourceInfo.ColorType, sourceInfo.AlphaType, sourceInfo.ColorSpace)
                    Dim bandInfo = New SKImageInfo(w, y1 - y0, resultInfo.ColorType, resultInfo.AlphaType, resultInfo.ColorSpace)
                    Using part = SKImage.FromPixels(partInfo, sourcePixels + q0 * sourceStride, sourceStride),
                          surface = SKSurface.Create(bandInfo, resultPixels + y0 * resultStride, resultStride),
                          paint = makePaint()
                        Try
                            If part Is Nothing OrElse surface Is Nothing Then Throw New InvalidOperationException("Blur band could not be created")
                            Dim canvas = surface.Canvas
                            canvas.Clear(SKColors.Transparent)
                            canvas.DrawImage(part, 0, q0 - y0, paint)
                            canvas.Flush()
                        Finally
                            paint.ImageFilter?.Dispose()
                        End Try
                    End Using
                End Sub)
        End Sub

        ''' <summary>Dasselbe aus einer Bitmap.</summary>
        Friend Shared Sub BlurInto(result As SKBitmap, source As SKBitmap, sigma As Single, clampEdges As Boolean, asMask As Boolean)
            Using pixmap = source.PeekPixels()
                BlurInto(result, pixmap, sigma, clampEdges, asMask,
                         Sub(canvas, paint) DrawBitmapShared(canvas, source, 0, 0, paint))
            End Using
        End Sub

        ''' <summary>Ein Gauss ueber das ganze Bild mit geklemmtem Rand, wie in ApplyImageBlur.</summary>
        Private Shared Function GaussianClamped(source As SKBitmap, sigma As Single) As SKBitmap
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            BlurInto(result, source, sigma, clampEdges:=True, asMask:=False)
            Return result
        End Function

        Private Class Lut3DData
            Public Property Size As Integer
            ''' Flach abgelegt, R am schnellsten laufend (Standard-.cube-Reihenfolge): Index = (b*Size*Size + g*Size + r)*3 + Kanal.
            Public Property Table As Single()
        End Class

        Private Shared ReadOnly _cubeLutCache As New Dictionary(Of String, Lut3DData)(StringComparer.OrdinalIgnoreCase)
        Private Shared ReadOnly _cubeLutCacheLock As New Object()
        ''' Zaehlt jedes Vergessen (ForgetCubeLut). Steht im Schluessel von Basis- und Tonspeicher
        ''' (CubeLutKeyPart), damit ein darin gemerktes Bild mit dem alten Inhalt nicht mehr passt,
        ''' und schuetzt das Eintragen in LoadCubeLut vor einem Parsen, das noch die alte Datei las.
        Private Shared _cubeLutGeneration As Integer = 0

        ''' <summary>Groesste .cube-Datei, die gelesen wird. Die groesste zulaessige Tabelle
        ''' (MaxCube3DSize hoch drei Zeilen mit je drei Zahlen) braucht als Text rund 450 MB; die
        ''' Grenze laesst dafuer Platz und haelt alles darueber vom Lesen fern.</summary>
        Private Const MaxCubeFileBytes As Long = 768L * 1024L * 1024L

        ''' <summary>Darf diese Datei als LUT gelesen werden? Der Pfad kommt aus dem Rezept, und ein
        ''' Rezept kann aus fremder Hand stammen (Projektbuendel, Beistelldatei, Vorlage). Deshalb:
        '''
        ''' <para>NETZPFADE (\\server\freigabe, //server, \\?\, \\.\) nur, wenn genau diese Datei in der
        ''' eigenen LUT-Liste steht (AppSettings.LutPresets). Unter Windows meldet schon die Frage, ob
        ''' die Datei existiert, den Nutzer am fremden Server an; ein Rezept duerfte das sonst
        ''' ausloesen. Die eigene Sammlung auf einer Freigabe bleibt so nutzbar.</para>
        '''
        ''' <para>NUR DATEIEN MIT INHALT bis <see cref="MaxCubeFileBytes"/>. Geraete, FIFOs und
        ''' Pseudodateien melden die Groesse 0: /dev/zero liess das Lesen auf ueber 2 GB anwachsen,
        ''' eine FIFO hielt den Renderfaden fuer immer an. Eine leere Datei ist ohnehin keine LUT.
        ''' Hinter einem symbolischen Verweis zaehlt das Endziel.</para></summary>
        Friend Shared Function IsLoadableLutPath(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Dim trimmed = path.Trim()
            If trimmed.StartsWith("\\", StringComparison.Ordinal) OrElse trimmed.StartsWith("//", StringComparison.Ordinal) Then
                Dim own = AppSettingsService.Load()?.LutPresets
                If own Is Nothing OrElse Not own.Any(Function(p) p IsNot Nothing AndAlso PathIdentity.AreSame(p.Path, trimmed)) Then Return False
            End If
            Try
                Dim info As New FileInfo(trimmed)
                If Not info.Exists Then Return False
                ' FileInfo nennt bei einem symbolischen Verweis die Groesse des VERWEISES; ein
                ' Verweis auf /dev/zero kam so durch (gemessen 8,6 GB). Deshalb das Endziel pruefen.
                If info.LinkTarget IsNot Nothing Then
                    Dim target = TryCast(info.ResolveLinkTarget(returnFinalTarget:=True), FileInfo)
                    If target Is Nothing OrElse Not target.Exists Then Return False
                    info = target
                End If
                Dim length = info.Length
                Return length > 0 AndAlso length <= MaxCubeFileBytes
            Catch
                Return False
            End Try
        End Function

        ''' Lädt und parst eine .cube-Datei (3D, 1D oder 3D mit vorgeschalteter 1D-Kurve, siehe
        ''' ParseCubeLut). Ergebnis wird pro Dateipfad gecacht, da eine LUT beim
        ''' Ziehen an einem Stärke-Regler sonst bei jedem Preview-Frame neu von der Platte geparst würde.
        ''' Speicher- (SaveImage) und Vorschau-Rendering (ApplyAdjustments) können diese Methode
        ''' gleichzeitig von verschiedenen Threads aufrufen, daher SyncLock um das Dictionary.
        '''
        ''' GESPERRT WIRD NUR DAS NACHSCHLAGEN UND DAS EINTRAGEN, nicht das Parsen. Vorher lag die
        ''' Datei-Arbeit innerhalb der Sperre: der erste Zugriff auf eine LUT hielt damit JEDEN
        ''' anderen Renderfaden an, solange die Datei gelesen und zerlegt wurde - bei einer
        ''' 64er-LUT sind das über 780 000 Zahlen. Draussen geparst kann es passieren, dass zwei
        ''' Faeden dieselbe Datei gleichzeitig lesen; das kostet einmal doppelte Arbeit und ist
        ''' ungefaehrlich, weil beide dasselbe Ergebnis haben und der Erste im Cache gewinnt.
        Private Shared Function LoadCubeLut(path As String) As Lut3DData
            If Not IsLoadableLutPath(path) Then Return Nothing

            Dim generation As Integer
            SyncLock _cubeLutCacheLock
                Dim cached As Lut3DData = Nothing
                If _cubeLutCache.TryGetValue(path, cached) Then Return cached
                generation = _cubeLutGeneration
            End SyncLock

            ' Ausserhalb der Sperre: hier liegt die ganze Datei-Arbeit. Eine Ausnahme aus dem Parsen
            ' zaehlt wie eine unbrauchbare Datei und wird ebenso negativ gemerkt: sie kaeme sonst aus
            ' dem Aufbau der Pixelkette heraus, und zwar bei jedem Rechnen neu.
            Dim parsed As Lut3DData
            Try
                parsed = ParseCubeLut(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.ParseCubeLut", ex)
                parsed = Nothing
            End Try

            SyncLock _cubeLutCacheLock
                ' Zweite Frage unter der Sperre: war ein anderer Faden schneller, gewinnt sein
                ' Eintrag. Sonst stuenden zwei gleichwertige Tabellen im Speicher, und welche ein
                ' Aufrufer bekommt, haenge am Zufall.
                Dim winner As Lut3DData = Nothing
                If _cubeLutCache.TryGetValue(path, winner) Then Return winner
                ' Wurde inzwischen vergessen, hat dieses Parsen womoeglich noch die alte Datei
                ' gelesen: das Ergebnis gilt nur fuer diesen Aufruf, dessen Schluessel ohnehin
                ' die alte Zaehlung traegt. Der naechste liest neu.
                If generation <> _cubeLutGeneration Then Return parsed
                _cubeLutCache(path) = parsed
                Return parsed
            End SyncLock
        End Function

        ''' <summary>Der Teil des Cache-Schluessels fuer die LUT eines Rezepts: der Pfad und, wenn
        ''' einer gesetzt ist, die Zaehlung des Vergessens. Schreibt FerrumPix eine LUT unter einem
        ''' Pfad neu, der im offenen Rezept steht, passt ein gemerktes Basisbild damit nicht mehr.</summary>
        Friend Shared Function CubeLutKeyPart(path As String) As String
            If String.IsNullOrWhiteSpace(path) Then Return If(path, "")
            ' Unter einer Leseregel, die die LUT nicht freigibt, rechnet die Kette ohne sie
            ' (RecipeReferences); ein gemerktes Basisbild mit LUT passt dann nicht.
            If Not RecipeReferences.Allows(path) Then Return "#blocked"
            Return path & "#" & Volatile.Read(_cubeLutGeneration).ToString(System.Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Vergisst den gemerkten Inhalt einer .cube-Datei, nachdem FerrumPix sie selbst
        ''' (neu) geschrieben hat (CubeLutWriter). Steht dieselbe Datei als LUT in einem Rezept,
        ''' rechnet die Kette danach mit dem neuen Inhalt statt mit dem alten.</summary>
        Friend Shared Sub ForgetCubeLut(path As String)
            If String.IsNullOrWhiteSpace(path) Then Return
            SyncLock _cubeLutCacheLock
                _cubeLutCache.Remove(path)
                _cubeLutCache.Remove(path.Trim())
                Volatile.Write(_cubeLutGeneration, _cubeLutGeneration + 1)
            End SyncLock
        End Sub

        ''' <summary>Kantenlaenge der Tabelle, in die eine 1D-LUT, eine Vorstufe oder ein anderer
        ''' Eingangsbereich eingerechnet wird. 64 ist die groesste uebliche Kante; an einer
        ''' Vorstufe vor einer 33er Tabelle liegt die Naeherung damit bei wenigen Stufen von 255.</summary>
        Private Const CubeBakeSize As Integer = 64

        ''' <summary>Groesste Kante einer 3D-Tabelle und groesste Laenge einer 1D-Tabelle, wie sie die
        ''' Spezifikation des .cube-Formats (Version 1.0) zulaesst. Uebliche LUTs haben 17, 33, 65
        ''' oder 129 Teilungen; eine 256er ist als Text schon mehrere hundert MB gross. Alles darueber ist
        ''' eine kaputte Datei.</summary>
        Private Const MaxCube3DSize As Integer = 256
        Private Const MaxCube1DSize As Integer = 65536

        ''' <summary>Die reine Datei-Arbeit, OHNE Cache und ohne Sperre - genau deshalb darf sie
        ''' ausserhalb des SyncLock laufen. Nothing heisst "nicht brauchbar" (fehlende Groesse,
        ''' falsche Anzahl Werte, unlesbare Datei); was damit geschieht, entscheidet der
        ''' Aufrufer.
        '''
        ''' DREI FORMEN EINER .cube-DATEI. Eine reine 3D-Tabelle (LUT_3D_SIZE) mit Eingang 0 bis 1
        ''' geht unveraendert durch. Eine reine 1D-Tabelle (LUT_1D_SIZE) und eine 3D-Tabelle mit
        ''' VORGESCHALTETER 1D-Kurve (beide Groessen, erst die 1D-Werte, dann die 3D-Werte; so
        ''' schreiben viele Look-Pakete) werden einmal in eine 3D-Tabelle mit CubeBakeSize Teilungen
        ''' eingerechnet. Ebenso eine Tabelle, deren Eingang nicht 0 bis 1 ist (DOMAIN_MIN/MAX je
        ''' Kanal, LUT_1D_INPUT_RANGE und LUT_3D_INPUT_RANGE fuer beide Stufen getrennt).
        ''' Vorschau, Export und GPU sehen danach nur noch eine gewoehnliche 3D-Tabelle.
        '''
        ''' BEFUND: Vorher zaehlte die Datei mit Vorstufe deren Zeilen als 3D-Werte mit, die Anzahl
        ''' stimmte nicht, und die LUT wirkte STILL gar nicht. Ein anderer Eingangsbereich wurde als
        ''' 0 bis 1 gelesen und damit falsch abgetastet.</summary>
        Private Shared Function ParseCubeLut(path As String) As Lut3DData
            Dim size3d As Integer = 0
            Dim size1d As Integer = 0
            Dim domainMin = New Single() {0, 0, 0}
            Dim domainMax = New Single() {1, 1, 1}
            Dim range1dMin = Single.NaN, range1dMax = Single.NaN
            Dim range3dMin = Single.NaN, range3dMax = Single.NaN
            Dim values As New List(Of Single)()
            Dim culture = Globalization.CultureInfo.InvariantCulture
            Try
                For Each rawLine In File.ReadLines(path)
                    Dim line = rawLine.Trim()
                    If line.Length = 0 OrElse line.StartsWith("#") Then Continue For
                    Dim parts = line.Split({" "c, ControlChars.Tab}, StringSplitOptions.RemoveEmptyEntries)
                    Dim keyword = parts(0).ToUpperInvariant()
                    Select Case keyword
                        Case "LUT_3D_SIZE"
                            If parts.Length >= 2 Then Integer.TryParse(parts(1), Globalization.NumberStyles.Integer, culture, size3d)
                            Continue For
                        Case "LUT_1D_SIZE"
                            If parts.Length >= 2 Then Integer.TryParse(parts(1), Globalization.NumberStyles.Integer, culture, size1d)
                            Continue For
                        Case "DOMAIN_MIN", "DOMAIN_MAX"
                            Dim target = If(keyword = "DOMAIN_MIN", domainMin, domainMax)
                            For c = 0 To Math.Min(2, parts.Length - 2)
                                Single.TryParse(parts(c + 1), Globalization.NumberStyles.Float, culture, target(c))
                            Next
                            Continue For
                        Case "LUT_1D_INPUT_RANGE", "LUT_3D_INPUT_RANGE"
                            Dim low, high As Single
                            If parts.Length >= 3 AndAlso
                               Single.TryParse(parts(1), Globalization.NumberStyles.Float, culture, low) AndAlso
                               Single.TryParse(parts(2), Globalization.NumberStyles.Float, culture, high) Then
                                If keyword = "LUT_1D_INPUT_RANGE" Then
                                    range1dMin = low : range1dMax = high
                                Else
                                    range3dMin = low : range3dMax = high
                                End If
                            End If
                            Continue For
                    End Select
                    If Not Char.IsDigit(line(0)) AndAlso line(0) <> "-"c AndAlso line(0) <> "+"c AndAlso line(0) <> "."c Then Continue For

                    If parts.Length < 3 Then Continue For
                    Dim r, g, b As Single
                    If Single.TryParse(parts(0), Globalization.NumberStyles.Float, culture, r) AndAlso
                       Single.TryParse(parts(1), Globalization.NumberStyles.Float, culture, g) AndAlso
                       Single.TryParse(parts(2), Globalization.NumberStyles.Float, culture, b) Then
                        values.Add(r)
                        values.Add(g)
                        values.Add(b)
                    End If
                Next
            Catch
                ' Unlesbare Datei: wie ein Parse-Fehler behandeln (negativ cachen, s.u.).
                size3d = 0
                size1d = 0
            End Try

            ' Nothing heisst "unbrauchbar", und der Aufrufer legt genau das in den Cache. Das
            ' NEGATIVE Merken ist wichtig: ohne Eintrag wurde eine defekte .cube-Datei beim Ziehen
            ' am LUT-Staerke-Regler mit JEDEM Vorschau-Frame neu geparst. Es gilt (wie der
            ' Positiv-Cache) bis zum Programmende - eine extern reparierte Datei braucht einen
            ' Neustart bzw. eine Neu-Auswahl.
            ' Groessen ausserhalb der Spezifikation des Formats (3D 2 bis 256, 1D 2 bis 65536) sind
            ' kaputt: eine groessere Kante kennt kein Programm, und das Produkt lief vorher ab 1291 in
            ' Integer ueber, und die Ausnahme kam aus der Pixelkette. Gerechnet wird in Long.
            If size3d > MaxCube3DSize OrElse size1d > MaxCube1DSize OrElse size3d < 0 OrElse size1d < 0 Then Return Nothing
            Dim longCount1d = If(size1d >= 2, CLng(size1d) * 3, 0L)
            Dim longCount3d = If(size3d >= 2, CLng(size3d) * size3d * size3d * 3, 0L)
            If longCount1d + longCount3d = 0 OrElse values.Count <> longCount1d + longCount3d Then Return Nothing
            ' Innerhalb der Grenzen passt beides in Integer (256^3 * 3 = 50 331 648).
            Dim count1d = CInt(longCount1d)
            Dim count3d = CInt(longCount3d)
            ' Ein Wert, der keine endliche Zahl ist ("nan", "inf"), und ebenso ein solcher
            ' Eingangsbereich: die Tabelle ist dann nicht brauchbar.
            For Each v In values
                If Not Single.IsFinite(v) Then Return Nothing
            Next
            For c = 0 To 2
                If Not Single.IsFinite(domainMin(c)) OrElse Not Single.IsFinite(domainMax(c)) Then Return Nothing
            Next
            If Not Single.IsNaN(range1dMin) AndAlso (Not Single.IsFinite(range1dMin) OrElse Not Single.IsFinite(range1dMax)) Then Return Nothing
            If Not Single.IsNaN(range3dMin) AndAlso (Not Single.IsFinite(range3dMin) OrElse Not Single.IsFinite(range3dMax)) Then Return Nothing
            Dim all = values.ToArray()

            ' Die Eingangsbereiche. Ohne eigene Angabe gilt fuer die Stufe, die allein steht, DOMAIN;
            ' bei Vorstufe und Tabelle beschreibt DOMAIN den Eingang der Vorstufe.
            Dim in1dMin = If(Single.IsNaN(range1dMin), domainMin, New Single() {range1dMin, range1dMin, range1dMin})
            Dim in1dMax = If(Single.IsNaN(range1dMax), domainMax, New Single() {range1dMax, range1dMax, range1dMax})
            Dim in3dMin As Single(), in3dMax As Single()
            If Not Single.IsNaN(range3dMin) Then
                in3dMin = {range3dMin, range3dMin, range3dMin}
                in3dMax = {range3dMax, range3dMax, range3dMax}
            ElseIf count1d > 0 Then
                in3dMin = {0, 0, 0}
                in3dMax = {1, 1, 1}
            Else
                in3dMin = domainMin
                in3dMax = domainMax
            End If

            Dim isUnitRange = Function(low As Single(), high As Single()) As Boolean
                                  Return low.All(Function(v) v = 0) AndAlso high.All(Function(v) v = 1)
                              End Function
            ' Der haeufigste Fall bleibt bitgleich: eine reine 3D-Tabelle mit Eingang 0 bis 1.
            If count1d = 0 AndAlso isUnitRange(in3dMin, in3dMax) Then
                Return New Lut3DData With {.Size = size3d, .Table = all}
            End If
            For c = 0 To 2
                If Not (in1dMax(c) > in1dMin(c)) OrElse Not (in3dMax(c) > in3dMin(c)) Then Return Nothing
            Next

            Dim shaper As Single() = Nothing
            Dim cube As Single() = Nothing
            If count1d > 0 Then shaper = all.Take(count1d).ToArray()
            If count3d > 0 Then cube = all.Skip(count1d).ToArray()

            Dim n = CubeBakeSize
            Dim baked = New Single(n * n * n * 3 - 1) {}
            Dim input = New Single(2) {}
            For bi = 0 To n - 1
                For gi = 0 To n - 1
                    For ri = 0 To n - 1
                        input(0) = ri / CSng(n - 1)
                        input(1) = gi / CSng(n - 1)
                        input(2) = bi / CSng(n - 1)
                        Dim o = (bi * n * n + gi * n + ri) * 3
                        If shaper IsNot Nothing Then
                            For c = 0 To 2
                                input(c) = SampleCube1D(shaper, size1d, c, (input(c) - in1dMin(c)) / (in1dMax(c) - in1dMin(c)))
                            Next
                        End If
                        If cube Is Nothing Then
                            baked(o) = input(0) : baked(o + 1) = input(1) : baked(o + 2) = input(2)
                        Else
                            Dim coord = New Single(2) {}
                            For c = 0 To 2
                                coord(c) = Clamp((input(c) - in3dMin(c)) / (in3dMax(c) - in3dMin(c)), 0, 1) * (size3d - 1)
                            Next
                            Dim r0 = CInt(Math.Floor(coord(0))), g0 = CInt(Math.Floor(coord(1))), b0 = CInt(Math.Floor(coord(2)))
                            Dim r1 = Math.Min(size3d - 1, r0 + 1), g1 = Math.Min(size3d - 1, g0 + 1), b1 = Math.Min(size3d - 1, b0 + 1)
                            Dim rt = coord(0) - r0, gt = coord(1) - g0, bt = coord(2) - b0
                            For c = 0 To 2
                                baked(o + c) = TrilinearChannel(cube, size3d, r0, r1, g0, g1, b0, b1, rt, gt, bt, c)
                            Next
                        End If
                    Next
                Next
            Next
            Return New Lut3DData With {.Size = n, .Table = baked}
        End Function

        ''' <summary>Ein Kanal einer 1D-Tabelle an der Stelle t (0 bis 1, darueber geklemmt),
        ''' linear zwischen den Stuetzstellen.</summary>
        Private Shared Function SampleCube1D(table As Single(), size As Integer, channel As Integer, t As Single) As Single
            Dim position = Clamp(t, 0, 1) * (size - 1)
            Dim i0 = CInt(Math.Floor(position))
            Dim i1 = Math.Min(size - 1, i0 + 1)
            Dim f = position - i0
            Return table(i0 * 3 + channel) + (table(i1 * 3 + channel) - table(i0 * 3 + channel)) * f
        End Function

        Private Shared Function LutChannel(table As Single(), size As Integer, r As Integer, g As Integer, b As Integer, channel As Integer) As Single
            Return table((b * size * size + g * size + r) * 3 + channel)
        End Function

        Private Shared Function TrilinearChannel(table As Single(), size As Integer, r0 As Integer, r1 As Integer, g0 As Integer, g1 As Integer, b0 As Integer, b1 As Integer, rt As Single, gt As Single, bt As Single, channel As Integer) As Single
            Dim c000 = LutChannel(table, size, r0, g0, b0, channel)
            Dim c100 = LutChannel(table, size, r1, g0, b0, channel)
            Dim c010 = LutChannel(table, size, r0, g1, b0, channel)
            Dim c110 = LutChannel(table, size, r1, g1, b0, channel)
            Dim c001 = LutChannel(table, size, r0, g0, b1, channel)
            Dim c101 = LutChannel(table, size, r1, g0, b1, channel)
            Dim c011 = LutChannel(table, size, r0, g1, b1, channel)
            Dim c111 = LutChannel(table, size, r1, g1, b1, channel)

            Dim c00 = c000 + (c100 - c000) * rt
            Dim c10 = c010 + (c110 - c010) * rt
            Dim c01 = c001 + (c101 - c001) * rt
            Dim c11 = c011 + (c111 - c011) * rt
            Dim c0 = c00 + (c10 - c00) * gt
            Dim c1 = c01 + (c11 - c01) * gt
            Return c0 + (c1 - c0) * bt
        End Function



        ''' <summary>Wendet den gewählten Vignetten-Stil auf ein abzudunkelndes Pixel an. ColorPriority
        ''' ist bitgenau das frühere multiplikative Abdunkeln (Farbton bleibt). HighlightPriority schont
        ''' helle Bereiche (Lichter bleiben stehen), PaintOverlay dunkelt ab UND entsättigt zu einem
        ''' flachen, grauen Verlauf. mix ist 0..~1 (Stärke am Pixel).</summary>
        Private Shared Sub VignetteDarken(rr As Single, gg As Single, bb As Single, mix As Single, style As VignetteStyle,
                                          ByRef outR As Byte, ByRef outG As Byte, ByRef outB As Byte)
            Select Case style
                Case VignetteStyle.HighlightPriority
                    ' Helle Pixel weniger abdunkeln: der Schutz wächst mit dem Quadrat der Luminanz.
                    Dim luma = (0.299F * rr + 0.587F * gg + 0.114F * bb) / 255.0F
                    Dim factor = 1.0F - mix * (1.0F - luma * luma * 0.7F)
                    outR = ClampToByte(rr * factor)
                    outG = ClampToByte(gg * factor)
                    outB = ClampToByte(bb * factor)
                Case VignetteStyle.PaintOverlay
                    ' Erst zur Luminanz hin entsättigen, dann flach abdunkeln - grauer Wasch-Look.
                    Dim luma = 0.299F * rr + 0.587F * gg + 0.114F * bb
                    Dim desat = mix * 0.5F
                    Dim dark = 1.0F - mix
                    outR = ClampToByte((rr + (luma - rr) * desat) * dark)
                    outG = ClampToByte((gg + (luma - gg) * desat) * dark)
                    outB = ClampToByte((bb + (luma - bb) * desat) * dark)
                Case Else ' ColorPriority: bisheriges Verhalten
                    outR = ClampToByte(rr * (1 - mix))
                    outG = ClampToByte(gg * (1 - mix))
                    outB = ClampToByte(bb * (1 - mix))
            End Select
        End Sub

        Private Shared Function ApplyVignette(source As SKBitmap, amount As Single, transition As Single, roundness As Single, feather As Single, centerXPercent As Single, centerYPercent As Single, style As VignetteStyle) As SKBitmap
            ''' Obergrenze 1.5 statt 1 - der Stärke-Regler in EffectsPanel.axaml geht bis ±150, was hier
            ''' zu amount=±1.5 wird (amount/100 im Aufrufer). Bei Clamp(...,0,1) hatte das letzte Drittel
            ''' des Reglerwegs (100..150) keinerlei sichtbaren Effekt mehr (toter Reglerbereich).
            Dim strength = Clamp(Math.Abs(amount), 0, 1.5)
            If strength <= 0 Then Return source

            Dim result = CloneBitmap(source)

            Dim area = StageRect(source.Width, source.Height)
            Dim cx = area.Left + area.Width * Clamp(centerXPercent, 0, 100) / 100.0F
            Dim cy = area.Top + area.Height * Clamp(centerYPercent, 0, 100) / 100.0F
            Dim roundedness = Clamp(roundness, -100, 100) / 100.0F
            Dim radiusX = area.Width * (0.52F - Math.Min(0, roundedness) * 0.18F)
            Dim radiusY = area.Height * (0.52F + Math.Max(0, roundedness) * 0.18F)
            Dim inner = 0.2F + Clamp(transition, 0, 100) / 100.0F * 0.55F
            Dim softness = 0.04F + Clamp(feather, 0, 100) / 100.0F * 0.42F
            Dim edgeAlpha = If(amount > 0, 255.0F, 220.0F) * strength
            Dim darken = amount > 0

            Dim srcBuf As Byte() = Nothing
            Dim stride As Integer = 0
            If TryBorrowBgraBuffer(result, srcBuf, stride) Then
                Dim dstBuf = CType(srcBuf.Clone(), Byte())
                ForEachRow(result.Width, result.Height, Sub(y)
                                                            Dim rowOffset = y * stride
                                                            For x = 0 To result.Width - 1
                                                                Dim dx = (x - cx) / Math.Max(1.0F, radiusX)
                                                                Dim dy = (y - cy) / Math.Max(1.0F, radiusY)
                                                                Dim distance = CSng(Math.Sqrt(dx * dx + dy * dy))
                                                                Dim t = Clamp((distance - inner) / softness, 0, 1)
                                                                If t <= 0 Then Continue For
                                                                t = t * t * (3.0F - 2.0F * t)

                                                                Dim o = rowOffset + x * 4
                                                                Dim bB = srcBuf(o)
                                                                Dim gG = srcBuf(o + 1)
                                                                Dim rR = srcBuf(o + 2)
                                                                Dim mix = t * edgeAlpha / 255.0F
                                                                If darken Then
                                                                    VignetteDarken(rR, gG, bB, mix, style, dstBuf(o + 2), dstBuf(o + 1), dstBuf(o))
                                                                Else
                                                                    ' Aufhellen "v + (255-v)*mix" gilt fuer STRAIGHT-Werte. Auf den
                                                                    ' PREMUL-Bytes gerechnet entstand bei Teiltransparenz (Radierer-
                                                                    ' Loecher) Farbe > Alpha - ungueltiges Premul, zu starke
                                                                    ' Aufhellung, und der GetPixel-Fallback unten rechnete anders
                                                                    '. Der Zielweiss-Wert im Premul-Raum ist
                                                                    ' schlicht das Alpha selbst: v + (a-v)*mix. Bei a=255 bitgleich
                                                                    ' zur alten Formel; Abdunkeln (Multiplikation) ist premul-korrekt.
                                                                    Dim aA = CSng(srcBuf(o + 3))
                                                                    dstBuf(o) = ClampToByte(bB + (aA - bB) * mix)
                                                                    dstBuf(o + 1) = ClampToByte(gG + (aA - gG) * mix)
                                                                    dstBuf(o + 2) = ClampToByte(rR + (aA - rR) * mix)
                                                                End If
                                                            Next
                                                        End Sub)
                CommitBgraBuffer(result, dstBuf)
                Return result
            End If

            ' Rgba8888, vormultipliziert: so liegen die Ebenen der Objekte vor. Anders als der Weg
            ' darueber rechnet dieser auf den ENTmultiplizierten Werten, mit genau der Umrechnung von
            ' GetPixel und SetPixel (UnpremultiplyByte, PremultiplyByte), damit halb durchsichtige
            ' Punkte gespeicherter Bearbeitungen Bit fuer Bit gleich bleiben. Gerechnet wird Zeile fuer
            ' Zeile im Bild selbst, ohne zweites Feld in Bildgroesse. Ein Punkt aus vier Nullen bleibt
            ' bei jeder Einstellung leer (Deckkraft 0 multipliziert jede Farbe weg) und wird
            ' uebersprungen, bevor sein Abstand gerechnet wird. Andere Farbtypen gehen unten weiter.
            Dim pixels = result.GetPixels()
            If result.ColorType = SKColorType.Rgba8888 AndAlso result.AlphaType = SKAlphaType.Premul AndAlso pixels <> IntPtr.Zero Then
                Dim width = result.Width
                Dim rowBytes = result.RowBytes
                Dim used = width * 4
                Dim unpremultiply = _unpremultiplyTable.Value
                ForEachRow(width, result.Height,
                    Sub(y)
                        Dim row = Buffers.ArrayPool(Of Byte).Shared.Rent(used)
                        Try
                            Dim rowStart = IntPtr.Add(pixels, y * rowBytes)
                            Marshal.Copy(rowStart, row, 0, used)
                            Dim changed = False
                            For x = 0 To width - 1
                                Dim o = x * 4
                                Dim a = row(o + 3)
                                If a = 0 AndAlso row(o) = 0 AndAlso row(o + 1) = 0 AndAlso row(o + 2) = 0 Then Continue For

                                Dim dx = (x - cx) / Math.Max(1.0F, radiusX)
                                Dim dy = (y - cy) / Math.Max(1.0F, radiusY)
                                Dim distance = CSng(Math.Sqrt(dx * dx + dy * dy))
                                Dim t = Clamp((distance - inner) / softness, 0, 1)
                                If t <= 0 Then Continue For
                                t = t * t * (3.0F - 2.0F * t)

                                Dim level = CInt(a) * 256
                                Dim r = unpremultiply(level + row(o))
                                Dim g = unpremultiply(level + row(o + 1))
                                Dim b = unpremultiply(level + row(o + 2))
                                Dim mix = t * edgeAlpha / 255.0F
                                Dim vr As Byte, vg As Byte, vb As Byte
                                If darken Then
                                    VignetteDarken(r, g, b, mix, style, vr, vg, vb)
                                Else
                                    vr = ClampToByte(r + (255 - r) * mix)
                                    vg = ClampToByte(g + (255 - g) * mix)
                                    vb = ClampToByte(b + (255 - b) * mix)
                                End If
                                row(o) = PremultiplyByte(vr, a)
                                row(o + 1) = PremultiplyByte(vg, a)
                                row(o + 2) = PremultiplyByte(vb, a)
                                changed = True
                            Next
                            If changed Then Marshal.Copy(row, 0, rowStart, used)
                        Finally
                            Buffers.ArrayPool(Of Byte).Shared.Return(row)
                        End Try
                    End Sub)
                result.NotifyPixelsChanged()
                Return result
            End If

            For y = 0 To result.Height - 1
                For x = 0 To result.Width - 1
                    Dim dx = (x - cx) / Math.Max(1.0F, radiusX)
                    Dim dy = (y - cy) / Math.Max(1.0F, radiusY)
                    Dim distance = CSng(Math.Sqrt(dx * dx + dy * dy))
                    Dim t = Clamp((distance - inner) / softness, 0, 1)
                    If t <= 0 Then Continue For
                    t = t * t * (3.0F - 2.0F * t)

                    Dim c = result.GetPixel(x, y)
                    Dim mix = t * edgeAlpha / 255.0F
                    If darken Then
                        Dim vr As Byte, vg As Byte, vb As Byte
                        VignetteDarken(c.Red, c.Green, c.Blue, mix, style, vr, vg, vb)
                        result.SetPixel(x, y, New SKColor(vr, vg, vb, c.Alpha))
                    Else
                        result.SetPixel(x, y, New SKColor(ClampToByte(c.Red + (255 - c.Red) * mix),
                                                          ClampToByte(c.Green + (255 - c.Green) * mix),
                                                          ClampToByte(c.Blue + (255 - c.Blue) * mix),
                                                          c.Alpha))
                    End If
                Next
            Next
            Return result
        End Function

        ' ── Koernung ─────────────────────
        '
        ' EIN WEICHES RAUSCHFELD AM BILD statt harter Zellen in Bildpunkten. Je Feld ein Gitter von
        ' Zufallswerten (Summe dreier gleichverteilter Werte aus einem Ortshash, also fast eine
        ' Glocke), dazwischen kubisch geglaettet (B-Spline). Der Gitterabstand ist ein Anteil der
        ' kurzen Kante des Bildes, das die Stufe sieht: die Vorschau, der Export in jeder Groesse und
        ' das Zoom-Detail tasten dasselbe Feld nur feiner oder groeber ab.
        '
        ' UNTER EINEM BILDPUNKT JE KORN mittelt sich das Feld weg, wie beim flaechentreuen
        ' Verkleinern des fertigen Bildes. Die Staerke sinkt dann um GrainFilmPixelAverage (gemessen:
        ' L / Wurzel(L^2 + 0,25) fuer das hier gebaute Feld, L in Bildpunkten), und das Gitter
        ' wird auf einen Punkt je Bildpunkt gelegt, gemischt mit dem ungeglaetteten Wert. Das Muster
        ' ist dort nicht mehr dasselbe, wohl aber seine Staerke.
        '
        ' DIE STAERKE NACH DER HELLIGKEIT (GrainFilmBell): in den Mitten am staerksten, zu Schwarz und
        ' Weiss hin auslaufend, nie ganz null. Nahe 0 und 255 wird das Korn weich und symmetrisch
        ' auf den Abstand zur Grenze gestaucht (GrainFilmChannel, tanh): nichts wird einseitig
        ' abgeschnitten, und der Mittelwert bleibt, wo er war. Die Rauheit mischt eine zweite
        ' Lage mit doppeltem Abstand ein, die Farbe drei eigene Felder je Kanal. Groesse, Rauheit und
        ' Staerke sind auf die Werte von crs:GrainSize, crs:GrainFrequency und crs:GrainAmount
        ' geeicht (Messung im Audit RENDERPIPELINE, "Körnung").
        '
        ' Ein Weg fuer alle drei: der 8-Bit-Weg hier, der tiefe Weg (ApplyGrainFilmDeep) und die
        ' Karte (GrainFilmOnGpu) rechnen dasselbe Feld aus denselben Gitterwerten.

        ''' <summary>Gitterabstand der ersten Lage als Anteil der kurzen Kante, bei Groesse 0 und
        ''' Zuwachs bis Groesse 100.</summary>
        Private Const GrainFilmSpacingBase As Double = 0.0001
        Private Const GrainFilmSpacingSlope As Double = 0.0000068
        ''' <summary>Gewicht der zweiten, doppelt so groben Lage bei Rauheit 100.</summary>
        Private Const GrainFilmRoughnessMix As Double = 0.5
        ''' <summary>Streuung in 8-Bit-Stufen in den Mitten bei Staerke 0 und Zuwachs bis 100.</summary>
        Private Const GrainFilmAmplitudeBase As Double = 1.6
        Private Const GrainFilmAmplitudeSlope As Double = 0.185
        ''' <summary>Form der Glocke ueber der Helligkeit Y (0 bis 1): (4 Yg (1 - Yg)) hoch
        ''' GrainFilmBellPower mit Yg = Y hoch GrainFilmBellGamma; der Gipfel liegt bei Y 0,35.</summary>
        Private Const GrainFilmBellGamma As Double = 0.66
        Private Const GrainFilmBellPower As Double = 0.25
        ''' <summary>Startwerte der Felder: erste Lage, zweite Lage, Rot, Gruen, Blau.</summary>
        Private Shared ReadOnly GrainFilmSeeds As UInteger() = {&H3C6EF372UI, &HA54FF53AUI, &H510E527FUI, &H9B05688CUI, &H1F83D9ABUI}

        ''' <summary>Was die Stufe aus den vier Reglern und der Bildgroesse macht.</summary>
        Friend NotInheritable Class GrainFilmPlan
            ''' <summary>Gitterabstand der ersten Lage in Punkten der Stufe (die zweite hat den doppelten).</summary>
            Public Spacing As Double
            ''' <summary>Streuung in den Mitten, in 8-Bit-Stufen, fuer ein grobes Feld; die Mittelung im
            ''' Bildpunkt steckt in den Gewichten der Lagen.</summary>
            Public Amplitude As Double
            ''' <summary>Gewichte der beiden Lagen, zusammen auf eine Streuung von 1 gebracht, je mit
            ''' der Mittelung ihrer Lage.</summary>
            Public FirstWeight As Double
            Public SecondWeight As Double
            ''' <summary>Anteil der Farbfelder und der Ausgleich auf gleiche Gesamtstaerke.</summary>
            Public ColorMix As Double
            Public ColorNorm As Double
            ''' <summary>Wo das Feld beginnt, in Bildpunkten: die Ecke des Objekts, sonst die des Bildes.</summary>
            Public OriginX As Integer
            Public OriginY As Integer
            ''' <summary>Gewicht der Farbfelder (Mittelung der ersten Lage).</summary>
            Public ColorWeight As Double
            ''' <summary>Die Felder in dieser Reihenfolge: erste Lage, zweite Lage (bei Rauheit), dann
            ''' Rot, Gruen, Blau (bei Farbe).</summary>
            Public Fields As New List(Of (Spacing As Double, Seed As UInteger))()
            Public ReadOnly Property HasSecond As Boolean
                Get
                    Return SecondWeight <> 0
                End Get
            End Property
            Public ReadOnly Property HasColor As Boolean
                Get
                    Return ColorMix > 0
                End Get
            End Property
        End Class

        ''' <summary>Wie stark ein Feld mit Gitterabstand <paramref name="spacing"/> (in Bildpunkten)
        ''' nach dem Mitteln ueber einen Bildpunkt noch streut, bezogen auf das ungemittelte Feld.
        ''' Gemessen an diesem Feld bei achtfacher Abtastung: Kehrwert 0,5 trifft L 0,25 bis 4 auf
        ''' 0,02 genau.</summary>
        Friend Shared Function GrainFilmPixelAverage(spacing As Double) As Double
            Return spacing / Math.Sqrt(spacing * spacing + 0.25)
        End Function

        Friend Shared Function GrainFilmPlanFor(width As Integer, height As Integer, amount As Single, sizeAmount As Single,
                                                freqAmount As Single, colorAmount As Single) As GrainFilmPlan
            Dim strength = CDbl(Clamp(amount, 0, 1))
            Dim size = CDbl(Clamp(sizeAmount, 0, 1)) * 100.0
            Dim roughness = CDbl(Clamp(freqAmount, 0, 1))
            Dim plan = New GrainFilmPlan()
            Dim shortEdge = Math.Max(1, Math.Min(width, height))
            plan.Spacing = (GrainFilmSpacingBase + GrainFilmSpacingSlope * size) * shortEdge
            Dim first = GrainFilmPixelAverage(plan.Spacing)
            Dim second = GrainFilmPixelAverage(plan.Spacing * 2.0)
            Dim mix = roughness * GrainFilmRoughnessMix
            Dim norm = 1.0 / Math.Sqrt((1.0 - mix) * (1.0 - mix) + mix * mix)
            plan.FirstWeight = (1.0 - mix) * norm * first
            plan.SecondWeight = mix * norm * second
            plan.Amplitude = (GrainFilmAmplitudeBase + GrainFilmAmplitudeSlope * strength * 100.0)
            plan.ColorMix = CDbl(Clamp(colorAmount, 0, 1))
            plan.ColorNorm = If(plan.ColorMix <= 0, 1.0,
                                1.0 / Math.Sqrt((1.0 - plan.ColorMix) * (1.0 - plan.ColorMix) + plan.ColorMix * plan.ColorMix))
            plan.ColorWeight = first
            plan.Fields.Add((plan.Spacing, GrainFilmSeeds(0)))
            If plan.HasSecond Then plan.Fields.Add((plan.Spacing * 2.0, GrainFilmSeeds(1)))
            If plan.HasColor Then
                For c = 2 To 4
                    plan.Fields.Add((plan.Spacing, GrainFilmSeeds(c)))
                Next
            End If
            Return plan
        End Function

        ''' <summary>Der Plan fuer ein Bild dieser Groesse; an einem Objekt nach dem Bild, in dem es liegt,
        ''' und an der Ecke des Objekts verankert (ObjectFrame).</summary>
        Private Shared Function GrainFilmPlanOfStage(width As Integer, height As Integer, amount As Single, sizeAmount As Single,
                                                     freqAmount As Single, colorAmount As Single) As GrainFilmPlan
            Dim frame = ObjectFrameFor(width, height)
            If frame Is Nothing Then Return GrainFilmPlanFor(width, height, amount, sizeAmount, freqAmount, colorAmount)
            Dim plan = GrainFilmPlanFor(frame.SceneShortEdge, frame.SceneShortEdge, amount, sizeAmount, freqAmount, colorAmount)
            plan.OriginX = CInt(Math.Round(frame.Rect.Left))
            plan.OriginY = CInt(Math.Round(frame.Rect.Top))
            Return plan
        End Function

        ''' <summary>Ein Gitterwert: drei gleichverteilte Zehn-Bit-Werte aus einem Ortshash, summiert und
        ''' auf eine Streuung von 1 gebracht (Bereich -3 bis 3). Indizes auch unter 0 (Rand links und ueber
        ''' einem Objekt). Gerechnet in ULong und
        ''' nach jedem Schritt auf 32 Bit maskiert: VB prueft Ueberlaeufe.</summary>
        Friend Shared Function GrainFilmNode(i As Integer, j As Integer, seed As UInteger) As Single
            Dim h As ULong = (CULng(CLng(i) And &HFFFFFFFFL) * 2654435761UL) And &HFFFFFFFFUL
            h = h Xor ((CULng(CLng(j) And &HFFFFFFFFL) * 2246822519UL) And &HFFFFFFFFUL) Xor CULng(seed)
            h = ((h Xor (h >> 16)) * 2246822519UL) And &HFFFFFFFFUL
            h = ((h Xor (h >> 13)) * 3266489917UL) And &HFFFFFFFFUL
            h = h Xor (h >> 16)
            Dim sum = CInt(h And 1023UL) + CInt((h >> 10) And 1023UL) + CInt((h >> 20) And 1023UL)
            Return CSng((sum - 1534.5) / 512.0)
        End Function

        ''' <summary>Die Abtastung eines Feldes entlang einer Achse: je Stelle der erste der vier
        ''' Gitterpunkte (Index ab <paramref name="first"/>) und vier Gewichte, schon auf eine Streuung von 1 gebracht.
        ''' Ab einem Gitterabstand von einem Punkt liegt Gitterpunkt i bei i mal Abstand (Mitte des
        ''' Bildpunkts x bei x + 0,5); darunter liegt je Bildpunkt ein Gitterpunkt, und die Gewichte
        ''' mischen den ungeglaetteten Wert mit dem Anteil 1 - Abstand dazu.</summary>
        Friend Shared Sub GrainFilmAxis(count As Integer, spacing As Double, ByRef starts As Integer(),
                                        ByRef weights As Single(), ByRef nodes As Integer,
                                        origin As Integer, ByRef first As Integer)
            starts = New Integer(count - 1) {}
            weights = New Single(count * 4 - 1) {}
            Dim fine = spacing < 1.0
            Dim beta = If(fine, 1.0 - spacing, 0.0)
            For x = 0 To count - 1
                Dim u = If(fine, CDbl(x - origin), (x - origin + 0.5) / spacing)
                Dim i0 = CInt(Math.Floor(u))
                If x = 0 Then first = i0
                Dim t = u - i0
                Dim t2 = t * t, t3 = t2 * t
                Dim w0 = (1.0 - t) * (1.0 - t) * (1.0 - t) / 6.0
                Dim w1 = (3.0 * t3 - 6.0 * t2 + 4.0) / 6.0
                Dim w2 = (-3.0 * t3 + 3.0 * t2 + 3.0 * t + 1.0) / 6.0
                Dim w3 = t3 / 6.0
                w0 *= 1.0 - beta : w1 = w1 * (1.0 - beta) + beta : w2 *= 1.0 - beta : w3 *= 1.0 - beta
                Dim norm = 1.0 / Math.Sqrt(w0 * w0 + w1 * w1 + w2 * w2 + w3 * w3)
                starts(x) = i0 - first
                weights(x * 4) = CSng(w0 * norm) : weights(x * 4 + 1) = CSng(w1 * norm)
                weights(x * 4 + 2) = CSng(w2 * norm) : weights(x * 4 + 3) = CSng(w3 * norm)
            Next
            nodes = If(count > 0, starts(count - 1) + 4, 0)
        End Sub

        ''' <summary>Rechnet die Felder eines Plans zeilenweise und gibt je Zeile ein Feld je
        ''' Eintrag von <see cref="GrainFilmPlan.Fields"/> an <paramref name="body"/> (Laenge
        ''' <paramref name="width"/>). In Baendern von 16 Zeilen nebeneinander; jedes Band zieht
        ''' die Gitterzeilen, die es braucht, einmal. Das Ergebnis haengt nicht an der Aufteilung.</summary>
        Friend Shared Sub ForEachGrainFilmRow(width As Integer, height As Integer, plan As GrainFilmPlan,
                                              body As Action(Of Integer, Single()()))
            If width <= 0 OrElse height <= 0 Then Return
            Const BandRows As Integer = 16
            Dim fieldCount = plan.Fields.Count
            Dim xStarts = New Integer(fieldCount - 1)() {}, xWeights = New Single(fieldCount - 1)() {}
            Dim yStarts = New Integer(fieldCount - 1)() {}, yWeights = New Single(fieldCount - 1)() {}
            Dim columns = New Integer(fieldCount - 1) {}
            Dim firstColumns = New Integer(fieldCount - 1) {}, firstRows = New Integer(fieldCount - 1) {}
            For f = 0 To fieldCount - 1
                Dim rowsUnused As Integer
                GrainFilmAxis(width, plan.Fields(f).Spacing, xStarts(f), xWeights(f), columns(f), plan.OriginX, firstColumns(f))
                GrainFilmAxis(height, plan.Fields(f).Spacing, yStarts(f), yWeights(f), rowsUnused, plan.OriginY, firstRows(f))
            Next
            Dim bandCount = (height + BandRows - 1) \ BandRows
            Dim band = Sub(b As Integer)
                           Dim y0 = b * BandRows
                           Dim y1 = Math.Min(height, y0 + BandRows)
                           Dim rows = New Single(fieldCount - 1)() {}
                           Dim lattices = New Single(fieldCount - 1)() {}
                           Dim firstRow = New Integer(fieldCount - 1) {}
                           Dim columnSums = New Single(fieldCount - 1)() {}
                           ' Aus dem Pool: je Band einige Megabyte, bei 45 Megapixeln rund 300 Baender.
                           For f = 0 To fieldCount - 1
                               rows(f) = ArrayPool(Of Single).Shared.Rent(width)
                               Dim nx = columns(f)
                               Dim jLo = yStarts(f)(y0)
                               Dim jHi = yStarts(f)(y1 - 1) + 3
                               firstRow(f) = jLo
                               Dim lattice = ArrayPool(Of Single).Shared.Rent((jHi - jLo + 1) * nx)
                               Dim seed = plan.Fields(f).Seed
                               For j = jLo To jHi
                                   Dim offset = (j - jLo) * nx
                                   For i = 0 To nx - 1
                                       lattice(offset + i) = GrainFilmNode(firstColumns(f) + i, firstRows(f) + j, seed)
                                   Next
                               Next
                               lattices(f) = lattice
                               columnSums(f) = ArrayPool(Of Single).Shared.Rent(nx)
                           Next
                           For y = y0 To y1 - 1
                               For f = 0 To fieldCount - 1
                                   Dim nx = columns(f)
                                   Dim lattice = lattices(f)
                                   Dim col = columnSums(f)
                                   Dim yw = yWeights(f)
                                   Dim baseRow = (yStarts(f)(y) - firstRow(f)) * nx
                                   Dim a0 = yw(y * 4), a1 = yw(y * 4 + 1), a2 = yw(y * 4 + 2), a3 = yw(y * 4 + 3)
                                   For i = 0 To nx - 1
                                       Dim k = baseRow + i
                                       col(i) = a0 * lattice(k) + a1 * lattice(k + nx) + a2 * lattice(k + 2 * nx) + a3 * lattice(k + 3 * nx)
                                   Next
                                   Dim xs = xStarts(f), xw = xWeights(f), row = rows(f)
                                   For x = 0 To width - 1
                                       Dim s = xs(x)
                                       Dim o = x * 4
                                       row(x) = xw(o) * col(s) + xw(o + 1) * col(s + 1) + xw(o + 2) * col(s + 2) + xw(o + 3) * col(s + 3)
                                   Next
                               Next
                               body(y, rows)
                           Next
                           For f = 0 To fieldCount - 1
                               ArrayPool(Of Single).Shared.Return(rows(f))
                               ArrayPool(Of Single).Shared.Return(lattices(f))
                               ArrayPool(Of Single).Shared.Return(columnSums(f))
                           Next
                       End Sub
            If CLng(width) * height < ParallelPixelThreshold Then
                For b = 0 To bandCount - 1
                    band(b)
                Next
            Else
                Parallel.For(0, bandCount, band)
            End If
        End Sub

        ''' <summary>Gewicht der Staerke ueber der Helligkeit Y (0 bis 1), als Tabelle mit 4096
        ''' Stufen, linear dazwischen. Die Karte rechnet dieselbe Formel ohne Tabelle.</summary>
        Private Shared ReadOnly GrainFilmBellTable As Single() = BuildGrainFilmBellTable()

        Private Shared Function BuildGrainFilmBellTable() As Single()
            Dim table = New Single(4096) {}
            For i = 0 To 4096
                table(i) = CSng(GrainFilmBellExact(i / 4096.0))
            Next
            Return table
        End Function

        Friend Shared Function GrainFilmBellExact(y As Double) As Double
            Dim yg = Math.Pow(Math.Max(0.0, Math.Min(1.0, y)), GrainFilmBellGamma)
            Return Math.Pow(Math.Max(0.0, 4.0 * yg * (1.0 - yg)), GrainFilmBellPower)
        End Function

        Friend Shared Function GrainFilmBell(y As Single) As Single
            Dim p = Math.Max(0.0F, Math.Min(1.0F, y)) * 4096.0F
            Dim i = Math.Min(4095, CInt(Math.Floor(p)))
            Dim t = p - i
            Return GrainFilmBellTable(i) + (GrainFilmBellTable(i + 1) - GrainFilmBellTable(i)) * t
        End Function

        ''' <summary>Das Korn eines Bildpunkts je Kanal aus den Feldzeilen, in Einheiten der Streuung
        ''' (vor Staerke und Glocke).</summary>
        Friend Shared Sub GrainFilmNoise(plan As GrainFilmPlan, rows As Single()(), x As Integer,
                                         ByRef nr As Single, ByRef ng As Single, ByRef nb As Single)
            Dim mono = plan.FirstWeight * rows(0)(x)
            If plan.HasSecond Then mono += plan.SecondWeight * rows(1)(x)
            If Not plan.HasColor Then
                nr = CSng(mono) : ng = nr : nb = nr
                Return
            End If
            Dim c0 = If(plan.HasSecond, 2, 1)
            Dim keep = (1.0 - plan.ColorMix) * mono
            Dim colorScale = plan.ColorMix * plan.ColorWeight
            nr = CSng((keep + colorScale * rows(c0)(x)) * plan.ColorNorm)
            ng = CSng((keep + colorScale * rows(c0 + 1)(x)) * plan.ColorNorm)
            nb = CSng((keep + colorScale * rows(c0 + 2)(x)) * plan.ColorNorm)
        End Sub

        ''' <summary>Ein Kanal mit Korn: der Ausschlag weich auf den Abstand zu 0 und 255
        ''' gestaucht (room mal tanh von Ausschlag durch room). Ungerade, also bleibt der Mittelwert;
        ''' kleine Ausschlaege gehen fast unveraendert durch, keiner reicht ueber die Grenze. Auf
        ''' der Karte dieselbe Formel mit tanh aus exp.</summary>
        Friend Shared Function GrainFilmChannel(value As Single, noise As Single, amplitude As Single) As Single
            Dim room = Math.Max(0.0, Math.Min(CDbl(value), 255.0 - value))
            If room < 0.001 Then Return value
            Dim x = noise * amplitude / room
            ' Fern der Grenzen ist der Ausschlag klein gegen room: die Reihe bis x^5 liegt dort
            ' unter 2e-5 relativ neben tanh und spart die teure Funktion fast ueberall.
            If Math.Abs(x) < 0.3 Then
                Dim x2 = x * x
                Return CSng(value + room * x * (1.0 - x2 / 3.0 + x2 * x2 * 2.0 / 15.0))
            End If
            Return CSng(value + room * Math.Tanh(x))
        End Function

        ''' <summary>Koernung auf dem 8-Bit-Bild, siehe oben.</summary>
        Private Shared Function ApplyGrainFilm(source As SKBitmap, amount As Single, sizeAmount As Single,
                                               freqAmount As Single, colorAmount As Single) As SKBitmap
            If Clamp(amount, 0, 1) <= 0 Then Return source
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
            dstBuf = PlanePool(Of Byte).Rent(sLen)
            If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
            Dim w = source.Width, h = source.Height
            Dim plan = GrainFilmPlanOfStage(w, h, amount, sizeAmount, freqAmount, colorAmount)
            Dim amplitude = CSng(plan.Amplitude)
            Dim sourceBytes = srcBuf, targetBytes = dstBuf
            ForEachGrainFilmRow(w, h, plan,
                Sub(y, rows)
                    Dim rowOffset = y * stride
                    For x As Integer = 0 To w - 1
                        Dim o = rowOffset + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(sourceBytes, o, ri, gi, bi, ai, cr, cg, cb, a)
                        Dim nr As Single, ng As Single, nb As Single
                        GrainFilmNoise(plan, rows, x, nr, ng, nb)
                        Dim amp = amplitude * GrainFilmBell((0.299F * cr + 0.587F * cg + 0.114F * cb) / 255.0F)
                        WritePremultiplied(targetBytes, o, ri, gi, bi, ai,
                                           ClampToByte(GrainFilmChannel(cr, nr, amp)),
                                           ClampToByte(GrainFilmChannel(cg, ng, amp)),
                                           ClampToByte(GrainFilmChannel(cb, nb, amp)), a)
                    Next
                End Sub)
            Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Rauschen hinzufuegen. Von GetPixel/SetPixel auf Puffer umgestellt.
        ''' Seriell: der Zufallsstrom haengt an der Reihenfolge.</summary>
        Private Shared Function ApplyAddNoise(source As SKBitmap, amount As Single) As SKBitmap
            Dim strength = Clamp(amount, 0, 1)
            If strength <= 0 Then Return source
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim srcBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Dim dstBuf As Byte() = Nothing
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
            dstBuf = PlanePool(Of Byte).Rent(sLen)
            If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)

            Dim amplitude = strength * 72.0
            Dim w = source.Width
            Dim sourceBytes = srcBuf, targetBytes = dstBuf

            ' Strom der Reihe nach, Zeilen nebeneinander: siehe ForEachRowWithRandomStream.
            ForEachRowWithRandomStream(source.Width * 541 Xor source.Height * 877, w, source.Height, 3,
                Sub(y, values, start)
                    Dim rowOffset = y * stride
                    For x As Integer = 0 To w - 1
                        Dim o = rowOffset + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(sourceBytes, o, ri, gi, bi, ai, cr, cg, cb, a)
                        ' Digitales Rauschen ist chromatisch: pro Kanal ein eigener Zufallswert, damit
                        ' farbige Sensor-Speckles entstehen. Das unterscheidet "Rauschen" klar von der
                        ' monochromen "Koernung" (ApplyGrainFilm), die denselben Wert auf alle Kanaele legt.
                        Dim noiseR = (values(start + x * 3) * 2.0 - 1.0) * amplitude
                        Dim noiseG = (values(start + x * 3 + 1) * 2.0 - 1.0) * amplitude
                        Dim noiseB = (values(start + x * 3 + 2) * 2.0 - 1.0) * amplitude
                        WritePremultiplied(targetBytes, o, ri, gi, bi, ai,
                                           ClampToByte(cr + noiseR), ClampToByte(cg + noiseG), ClampToByte(cb + noiseB), a)
                    Next
                End Sub)

            Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ''' <summary>Kachelkante des Zurueckrechnens, und wie weit jede Kachel ueber ihre Grenze
        ''' hinaus mitliest. Kachelweise aus demselben Grund wie der Fuehrungsfilter: fuenf
        ''' Gleitkomma-Zwischenbilder eines 24-Megapixel-Fotos waeren fast ein halbes Gigabyte.
        '''
        ''' Der Rand ist KEIN exakter Einflussbereich: jeder Durchlauf faltet zweimal, der Einfluss
        ''' eines Bildpunkts reicht also rechnerisch weiter. Er klingt aber schnell ab, und die
        ''' Diagnose haelt die Kachelgrenze im Blick.</summary>
        Private Const DeconvolutionTileEdge As Integer = 256
        Private Const DeconvolutionMargin As Integer = 32
        Private Const DeconvolutionMaxParallelTiles As Integer = 12

        ''' <summary>Durchlaeufe bei Detail 0 und bei Detail 100.
        '''
        ''' Richardson-Lucy naehert sich langsam an: mit 3 bis 12 Durchlaeufen und Sigma ab 0,6 tat die
        ''' Staerke allein (Radius und Detail auf 0) fast nichts - an einer Kante mit Unschaerfe 1,5
        ''' blieb sie bei 150 auf 3,6 statt 4,0 px, die Maske kam auf 2,4. Gemessen mit
        ''' `Entrauschmessung schaerfe`, Werte dort und in FALLEN_UND_ENTSCHEIDUNGEN.md.</summary>
        Private Const DeconvolutionMinIterations As Integer = 10
        Private Const DeconvolutionMaxIterations As Integer = 30

        ''' <summary>Angenommene Unschaerfe bei Radius 0 und ihr Zuwachs bis Radius 100. Nicht breiter:
        ''' ist die angenommene Glocke groesser als die echte Unschaerfe, schwingt das Verfahren ueber
        ''' (Unschaerfe 1,0, Sigma 1,4: Ueberschwinger 24 bei Staerke 100).</summary>
        Private Const DeconvolutionSigmaBase As Single = 0.9F
        Private Const DeconvolutionSigmaRange As Single = 1.1F

        ''' <summary>Verstaerkung der Staerke. Das zurueckgerechnete Bild allein ist zurueckhaltender
        ''' als die Unschaerfemaske bei gleicher Zahl; mit dem Faktor schaerft 100 etwa so steil wie die
        ''' Maske bei 100 (Unschaerfe 1,0: 1,7 gegen 1,5 px), bei einem Bruchteil des Rauschens (4,2
        ''' gegen 10,9) und des Ueberschwingers (11 gegen 12).</summary>
        Private Const DeconvolutionGainScale As Single = 1.5F

        ''' <summary>Um hoechstens diesen Faktor darf ein Durchlauf einen Bildpunkt aendern. Ohne die
        ''' Grenze zieht das Verfahren Rauschen und einzelne Ausreisser mit jedem Durchlauf weiter
        ''' hoch; mit ihr bleibt es bei der Kante, die es zurueckrechnen soll.</summary>
        Private Const DeconvolutionStepLimit As Single = 1.25F
        ''' <summary>Schaerfen durch Zurueckrechnen der Unschaerfe (Richardson-Lucy), auf der
        ''' Helligkeit.
        '''
        ''' DER UNTERSCHIED ZUR UNSCHAERFEMASKE: die Maske verstaerkt, was sich vom weichgezeichneten
        ''' Bild unterscheidet, und legt dabei an jeder Kante einen hellen und einen dunklen Saum an.
        ''' Dieses Verfahren nimmt an, das Bild sei durch eine Gaussglocke unscharf geworden, und sucht
        ''' das Bild, das nach dieser Unschaerfe genau das vorliegende ergaebe. Feine Zeichnung wie
        ''' Fell oder Federn wird dadurch wieder steil, ohne dass Saeume entstehen.
        '''
        ''' Radius ist die Breite der angenommenen Unschaerfe (Sigma 0,9 bis 2,0), Detail die Zahl der
        ''' Durchlaeufe (10 bis 30), Maskierung dieselbe Kantengewichtung wie bei der Maske. Die Staerke
        ''' mischt das Ergebnis zum Original, verstaerkt um <see cref="DeconvolutionGainScale"/>.
        '''
        ''' Die Farbe folgt der Helligkeit: auf alle drei Kanaele kommt derselbe Betrag, sonst entstuenden
        ''' an Kanten farbige Saeume.
        '''
        ''' <paramref name="noiseLimit"/> groesser 0: die Rauschschwelle in L* (schon mit dem Faktor
        ''' des Rezepts, ImageProcessorSharpenThreshold.vb); ihre Maske geht als Faktor je Bildpunkt
        ''' auf das Gewicht der Mischung, nach der Maskierung. 0 rechnet bitgleich wie ohne.
        ''' <paramref name="presetMask"/>: siehe ApplySharpness.</summary>
        Private Shared Function ApplyDeconvolutionSharpening(source As SKBitmap, amount As Single, radiusAmount As Single,
                                                             detailAmount As Single, maskingAmount As Single,
                                                             Optional noiseLimit As Single = 0,
                                                             Optional presetMask As Single() = Nothing) As SKBitmap
            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim noiseMask As Single() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                Array.Copy(srcBuf, dstBuf, sLen)

                Dim w = source.Width, h = source.Height
                Dim gain = Math.Max(0.0F, amount) * DeconvolutionGainScale
                If gain > 0.0F AndAlso noiseLimit > 0 Then noiseMask = If(presetMask, BuildSharpenNoiseMask(srcBuf, stride, ri, gi, bi, ai, w, h, noiseLimit))
                If gain > 0.0F Then
                    Dim sigma = DeconvolutionSigmaBase + Clamp(radiusAmount, 0, 1) * DeconvolutionSigmaRange
                    Dim iterations = DeconvolutionMinIterations +
                                     CInt(Math.Round(Clamp(detailAmount, 0, 1) * (DeconvolutionMaxIterations - DeconvolutionMinIterations)))
                    Dim masking = Clamp(maskingAmount, 0, 1)
                    Dim kernel = GaussianKernel(sigma)

                    Dim tilesX = (w + DeconvolutionTileEdge - 1) \ DeconvolutionTileEdge
                    Dim tilesY = (h + DeconvolutionTileEdge - 1) \ DeconvolutionTileEdge
                    Dim options = New ParallelOptions With {
                        .MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, DeconvolutionMaxParallelTiles))
                    }
                    Parallel.For(0, tilesX * tilesY, options,
                        Sub(index)
                            DeconvolutionTile(srcBuf, dstBuf, stride, ri, gi, bi, ai, w, h,
                                              (index Mod tilesX) * DeconvolutionTileEdge,
                                              (index \ tilesX) * DeconvolutionTileEdge,
                                              kernel, iterations, gain, masking, noiseMask)
                        End Sub)
                End If

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
                If noiseMask IsNot Nothing AndAlso noiseMask IsNot presetMask Then PlanePool(Of Single).Return(noiseMask)
            End Try
        End Function

        ''' <summary>Normierte Gaussglocke, Radius dreimal Sigma.</summary>
        Private Shared Function GaussianKernel(sigma As Single) As Single()
            Dim radius = Math.Max(1, CInt(Math.Ceiling(3.0F * sigma)))
            Dim kernel = New Single(2 * radius) {}
            Dim sum = 0.0F
            For k = -radius To radius
                Dim weight = CSng(Math.Exp(-(k * k) / (2.0 * sigma * sigma)))
                kernel(k + radius) = weight
                sum += weight
            Next
            For k = 0 To kernel.Length - 1
                kernel(k) /= sum
            Next
            Return kernel
        End Function

        ''' <summary>Eine Kachel des Zurueckrechnens, samt Rand. <paramref name="noiseMask"/>: die
        ''' Maske der Rauschschwelle ueber das ganze Bild, zeilenweise, oder Nothing.</summary>
        Private Shared Sub DeconvolutionTile(srcBuf As Byte(), dstBuf As Byte(), stride As Integer,
                                             ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                             imageWidth As Integer, imageHeight As Integer,
                                             tileLeft As Integer, tileTop As Integer,
                                             kernel As Single(), iterations As Integer,
                                             gain As Single, masking As Single,
                                             noiseMask As Single())
            Dim innerRight = Math.Min(tileLeft + DeconvolutionTileEdge, imageWidth)
            Dim innerBottom = Math.Min(tileTop + DeconvolutionTileEdge, imageHeight)
            Dim left = Math.Max(0, tileLeft - DeconvolutionMargin)
            Dim top = Math.Max(0, tileTop - DeconvolutionMargin)
            Dim right = Math.Min(imageWidth, innerRight + DeconvolutionMargin)
            Dim bottom = Math.Min(imageHeight, innerBottom + DeconvolutionMargin)
            Dim w = right - left, h = bottom - top
            If w <= 0 OrElse h <= 0 Then Return

            ' Geliehen, und nur ueber n gerechnet: ein geliehenes Feld ist oft laenger als bestellt.
            Dim n = w * h
            Dim observed = PlanePool(Of Single).Rent(n)
            Dim estimate = PlanePool(Of Single).Rent(n)
            Dim blurred = PlanePool(Of Single).Rent(n)
            Dim ratio = PlanePool(Of Single).Rent(n)
            Dim scratch = PlanePool(Of Single).Rent(n)
            Try
                For y = 0 To h - 1
                    Dim row = (top + y) * stride
                    Dim at = y * w
                    For x = 0 To w - 1
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(srcBuf, row + (left + x) * 4, ri, gi, bi, ai, cr, cg, cb, a)
                        Dim luma = CSng(0.299 * cr + 0.587 * cg + 0.114 * cb)
                        observed(at + x) = luma
                        estimate(at + x) = luma
                    Next
                Next

                ' Richardson-Lucy: Schaetzung falten, mit dem Beobachteten vergleichen, das Verhaeltnis
                ' zurueckfalten und die Schaetzung damit malnehmen. Die Glocke ist symmetrisch, ihre
                ' Spiegelung also sie selbst.
                For iteration = 1 To iterations
                    SeparableConvolve(estimate, blurred, scratch, w, h, kernel)
                    For i = 0 To n - 1
                        ' Ein halber Grauwert als Untergrenze: im Schwarz waere das Verhaeltnis sonst
                        ' eine Division durch fast null.
                        ratio(i) = observed(i) / Math.Max(0.5F, blurred(i))
                    Next
                    SeparableConvolve(ratio, ratio, scratch, w, h, kernel)
                    For i = 0 To n - 1
                        Dim factor = Math.Min(DeconvolutionStepLimit, Math.Max(1.0F / DeconvolutionStepLimit, ratio(i)))
                        estimate(i) = Math.Min(255.0F, estimate(i) * factor)
                    Next
                Next

                For y = tileTop To innerBottom - 1
                    Dim row = y * stride
                    Dim upRow = If(y > 0, (y - 1) * stride, row)
                    Dim downRow = If(y < imageHeight - 1, (y + 1) * stride, row)
                    Dim at = (y - top) * w - left
                    For x = tileLeft To innerRight - 1
                        Dim i = at + x
                        Dim weight = gain
                        If masking > 0.0F Then
                            ' Dieselbe Gewichtung wie bei der Maske, damit die Vorschau bei gedrueckter
                            ' ALT-Taste fuer beide Verfahren die Wahrheit zeigt.
                            Dim edge = SharpenEdgeFactor(srcBuf, row, upRow, downRow, x, imageWidth, ri, gi, bi, ai)
                            weight = gain * ((1.0F - masking) + masking * edge)
                        End If
                        If noiseMask IsNot Nothing Then weight *= noiseMask(y * imageWidth + x)
                        Dim shift = (estimate(i) - observed(i)) * weight
                        Dim o = row + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, al As Integer
                        ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, al)
                        WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                                           ClampToByte(cr + shift), ClampToByte(cg + shift), ClampToByte(cb + shift), al)
                    Next
                Next
            Finally
                PlanePool(Of Single).Return(observed)
                PlanePool(Of Single).Return(estimate)
                PlanePool(Of Single).Return(blurred)
                PlanePool(Of Single).Return(ratio)
                PlanePool(Of Single).Return(scratch)
            End Try
        End Sub

        ''' <summary>Faltung mit einer symmetrischen Glocke, erst waagerecht in den Zwischenspeicher,
        ''' dann senkrecht ins Ziel. Am Rand wird auf den letzten Bildpunkt geklemmt.
        ''' <paramref name="target"/> darf <paramref name="values"/> sein, <paramref name="scratch"/>
        ''' nicht.</summary>
        Private Shared Sub SeparableConvolve(values As Single(), target As Single(), scratch As Single(),
                                             width As Integer, height As Integer, kernel As Single())
            Dim radius = kernel.Length \ 2
            For y = 0 To height - 1
                Dim row = y * width
                For x = 0 To width - 1
                    Dim sum = 0.0F
                    For k = -radius To radius
                        Dim sx = Math.Min(width - 1, Math.Max(0, x + k))
                        sum += kernel(k + radius) * values(row + sx)
                    Next
                    scratch(row + x) = sum
                Next
            Next
            For x = 0 To width - 1
                For y = 0 To height - 1
                    Dim sum = 0.0F
                    For k = -radius To radius
                        Dim sy = Math.Min(height - 1, Math.Max(0, y + k))
                        sum += kernel(k + radius) * scratch(sy * width + x)
                    Next
                    target(y * width + x) = sum
                Next
            Next
        End Sub

    End Class

End Namespace
