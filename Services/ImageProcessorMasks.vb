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

' Die Masken: aufbauen, vereinigen, in den Ein- und Ausgaberaum bringen, aus einer Auswahl
' einfrieren, als Verlauf oder weiche Kante rechnen, den Wirkbereich einer Auswahl begrenzen,
' und die Rasterarbeit daran (Zauberstab, Ausschneiden, Fuellen, Verschieben, Drehen, Spiegeln).
' Eigener Zustand: der Deckungs-Zwischenspeicher der Objektmasken.
' Herausgeloest am 2026-08-06 aus ImageProcessor.vb, Zeile fuer Zeile unveraendert.
' Die Regeln dahinter stehen in MASKEN_EBENEN_AUSWAHL.md.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>Die Wirkmasken aller Geschwister mit derselben Anpassung zu EINER vereinigen
        ''' (je Pixel das Maximum). Liefert Nothing, wenn es nichts zu vereinigen gibt - dann bleibt
        ''' die Maske der ersten Ebene unveraendert in Gebrauch.
        '''
        ''' Maximum, nicht Addition: die Deckung eines Pixels soll die STAERKSTE der beteiligten
        ''' Masken sein. Zwei Masken mit je 60 % ergeben 60 %, nicht 120 % - sonst waere die
        ''' Ueberschneidung wieder ein Sonderfall, nur ein leiserer.</summary>
        Private Shared Function MergeEffectMasks(geschwister As List(Of MaskedAdjustmentLayer),
                                                    ersteEbene As MaskedAdjustmentLayer,
                                                    ersteMaske As SKBitmap,
                                                    adj As ImageAdjustments,
                                                    masksById As Dictionary(Of String, ImageMask),
                                                    pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                    zielBreite As Integer, zielHoehe As Integer,
                                                    onlyStackedAboveId As String,
                                                    Optional guide As SKBitmap = Nothing) As SKBitmap
            Dim result As SKBitmap = Nothing
            For Each g In geschwister
                If g Is Nothing OrElse ReferenceEquals(g, ersteEbene) Then Continue For
                If Not adj.IsMaskedLayerRenderVisible(g) Then Continue For
                ' Dieselbe Skopus-Weiche wie in der Hauptschleife: eine Ebene aus dem Objektstapel
                ' darf den Basisdurchlauf nicht mitfaerben und umgekehrt.
                Dim stacked = If(g.StackAboveAnnotationId, "")
                If onlyStackedAboveId Is Nothing Then
                    If stacked.Length > 0 Then Continue For
                ElseIf Not String.Equals(stacked, onlyStackedAboveId, StringComparison.Ordinal) Then
                    Continue For
                End If
                Dim md As ImageMask = Nothing
                If Not masksById.TryGetValue(If(g.MaskId, ""), md) Then Continue For
                Dim modFill = g.HasFill() AndAlso (g.IsMaskLayer OrElse
                                                   (g.Adjustments IsNot Nothing AndAlso g.Adjustments.HasPixelAdjustments()))
                ' Dieselbe Maske wie in der Hauptschleife, also mit verfeinerter Kante, wenn das
                ' Geschwister sie verlangt; das Bild darunter ist dasselbe wie bei der ersten Ebene.
                Using m = BuildLayerMaskForOutput(md, adj, pipelineInputWidth, pipelineInputHeight,
                                                  zielBreite, zielHoehe, g.Opacity, If(modFill, g, Nothing), guide)
                    If m Is Nothing Then Continue For
                    ' DIE SCHNITTMASKE DES GESCHWISTERS GILT AUCH HIER. Sie steckt NICHT in der
                    ' Maske, sondern wird beim Anwenden aufmultipliziert - die Hauptschleife tut das
                    ' fuer die erste Ebene, und ohne dieselben Zeilen hier ging die Beschraenkung
                    ' jedes weiteren Geschwisters beim Vereinigen verloren: seine Korrektur wirkte
                    ' dann ausserhalb der Ebene, auf die sie beschraenkt war (Nutzerbefund).
                    ' Dieselbe Quelle wie dort, damit die zwei Wege nicht auseinander laufen.
                    If g.ClipToLayerBelow AndAlso stacked.Length > 0 Then
                        Dim clipBase = FindAnnotationById(adj, stacked)
                        If clipBase IsNot Nothing AndAlso adj.IsAnnotationRenderVisible(clipBase) Then
                            Dim clip = BuildClipBaseCoverage(adj, clipBase, pipelineInputWidth, pipelineInputHeight,
                                                             0, 0, zielBreite, zielHoehe)
                            If clip IsNot Nothing Then MultiplyMaskByCoverage(m, clip)
                        End If
                    End If
                    If m.Width <> ersteMaske.Width OrElse m.Height <> ersteMaske.Height Then Continue For
                    If result Is Nothing Then result = CloneBitmap(ersteMaske)
                    MaskMaximum(result, m)
                End Using
            Next
            Return result
        End Function

        ''' <summary>Verrechnet einen weiteren Maskenbestandteil in das bisherige Ergebnis.
        '''
        ''' HINZUFÜGEN nimmt je Pixel das MAXIMUM und nicht die Summe: zweimal über dieselbe Stelle
        ''' soll dasselbe ergeben wie einmal, sonst gäbe es an Überlappungen Stufen. Dieselbe
        ''' Entscheidung wie beim Zusammenführen der Pinselkorrektur eines Verlaufs.</summary>
        Friend Shared Sub CombineMaskInto(target As SKBitmap, source As SKBitmap, mode As String)
            If target Is Nothing OrElse source Is Nothing Then Return
            If target.Width <> source.Width OrElse target.Height <> source.Height Then Return
            If target.GetPixels() = IntPtr.Zero OrElse source.GetPixels() = IntPtr.Zero Then Return
            Dim tStride As Integer, sStride As Integer
            Dim tb = ReadMaskBytes(target, tStride)
            Dim sb = ReadMaskBytes(source, sStride)
            ' Die BILDBREITE begrenzt die Zeile, nicht der Stride: der Stride ist die Zeilenlaenge in
            ' BYTES und darf gepolstert sein. Bei Alpha8 sind beide heute gleich, gaebe Skia je
            ' gepolsterte Zeilen zurueck, wuerden sonst Polsterbytes mitverrechnet.
            Dim width = target.Width
            ' DIE ART EINMAL ENTSCHEIDEN, nicht je Bildpunkt. Hier stand der Vergleich der
            ' Zeichenkette in der INNEREN Schleife: bei 24 Megapixeln 24 Millionen
            ' Zeichenkettenvergleiche fuer eine Entscheidung, die sich nie aendert. Gemessen kostete
            ' die Routine damit 95 ms, fuer eine reine Byteverknuepfung viel zu viel.
            Dim art = 0   ' 0 = Maximum (Vereinigung), 1 = Abziehen, 2 = Schnitt
            Select Case If(mode, "").Trim().ToLowerInvariant()
                Case "subtract" : art = 1
                Case "intersect" : art = 2
            End Select
            ' Jede Zeile fasst nur ihren eigenen Abschnitt an, deshalb ohne Sperre - und ueber
            ' ForEachRow, damit kleine Masken seriell bleiben.
            ForEachRow(width, target.Height,
                Sub(y As Integer)
                    Dim tOffset = y * tStride, sOffset = y * sStride
                    For x = 0 To width - 1
                        Dim a = CInt(tb(tOffset + x)), b = CInt(sb(sOffset + x))
                        Dim v As Integer
                        Select Case art
                            Case 1 : v = a - b
                            Case 2 : v = Math.Min(a, b)
                            Case Else : v = Math.Max(a, b)
                        End Select
                        If v < 0 Then v = 0
                        If v > 255 Then v = 255
                        tb(tOffset + x) = CByte(v)
                    Next
                End Sub)
            Marshal.Copy(tb, 0, target.GetPixels(), tb.Length)
        End Sub

        ''' <summary>Kehrt eine Alpha8-Maske an Ort und Stelle um (255 minus Deckung). Die EINE
        ''' Umsetzung von <see cref="ImageMask.InvertResult"/>; beide Stellen, die Bestandteile
        ''' zusammensetzen, rufen sie am Ende.</summary>
        Private Shared Sub InvertAlphaMaskInPlace(mask As SKBitmap)
            If mask Is Nothing OrElse mask.GetPixels() = IntPtr.Zero Then Return
            Dim stride As Integer
            Dim buffer = ReadMaskBytes(mask, stride)
            ' Bildbreite statt Stride, aus demselben Grund wie in CombineMaskInto.
            Dim width = mask.Width
            For y = 0 To mask.Height - 1
                Dim offset = y * stride
                For x = 0 To width - 1
                    buffer(offset + x) = CByte(255 - CInt(buffer(offset + x)))
                Next
            Next
            Marshal.Copy(buffer, 0, mask.GetPixels(), buffer.Length)
        End Sub

        ''' <summary>Je Pixel das Maximum aus zwei gleich grossen Alpha8-Masken, in die erste.</summary>
        Private Shared Sub MaskMaximum(target As SKBitmap, source As SKBitmap)
            If target Is Nothing OrElse source Is Nothing Then Return
            If target.Width <> source.Width OrElse target.Height <> source.Height Then Return
            If target.GetPixels() = IntPtr.Zero OrElse source.GetPixels() = IntPtr.Zero Then Return
            Dim zStride As Integer, qStride As Integer
            Dim zb = ReadMaskBytes(target, zStride)
            Dim qb = ReadMaskBytes(source, qStride)
            ' Bildbreite statt Stride, aus demselben Grund wie in CombineMaskInto.
            Dim width = target.Width
            For y = 0 To target.Height - 1
                Dim zo = y * zStride, qo = y * qStride
                For x = 0 To width - 1
                    If qb(qo + x) > zb(zo + x) Then zb(zo + x) = qb(qo + x)
                Next
            Next
            Marshal.Copy(zb, 0, target.GetPixels(), zb.Length)
        End Sub

        ''' <summary>EIN Bestandteil einer Maske, gerastert in der EINGANGSgröße der Geometriekette.
        ''' Nothing heißt: dieser Bestandteil trägt nichts bei (fehlend, leer oder beschädigt) - er
        ''' wird dann übersprungen, statt die ganze Maske zu verwerfen.
        '''
        ''' <paramref name="sourceWidth"/>/<paramref name="sourceHeight"/> sind die QUELLMASSE DER
        ''' MASKE; alle Bestandteile teilen sie sich, ihre Rechtecke und Verlaufspunkte beziehen sich
        ''' darauf.</summary>
        Private Shared Function BuildComponentMaskForInput(maskData As MaskComponent,
                                                           sourceWidth As Integer, sourceHeight As Integer,
                                                           pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                           fillLayer As MaskedAdjustmentLayer) As SKBitmap
            If maskData Is Nothing OrElse pipelineInputWidth <= 0 OrElse pipelineInputHeight <= 0 OrElse
               sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return Nothing
            ' Ein VERLAUF traegt weder PNG noch Bounding-Box - er wird gleich gerechnet.
            If Not maskData.IsGradient AndAlso
               (maskData.Right <= maskData.Left OrElse maskData.Bottom <= maskData.Top OrElse
                Not maskData.HasPixelData) Then Return Nothing
            Try
                ' Beim Verlauf gibt es gar kein Raster; die Deckung entsteht pro Pixel aus der
                ' Projektion auf die Verlaufsachse (siehe unten). Das spart bei 45 MP rund 45 MB
                ' Zwischenpuffer und haelt den Verlauf ausserdem verlustfrei aenderbar.
                ' Pinselkorrektur eines Verlaufs: die beiden Raster einmal auspacken, danach kostet
                ' der Zugriff je Pixel nur noch einen Indexzugriff.
                Dim korrHinzu As Byte() = Nothing, korrWeg As Byte() = Nothing
                Dim corrWidth = 0, korrHoehe = 0
                If maskData.IsGradient AndAlso maskData.HasBrushCorrection Then
                    corrWidth = maskData.BrushRight - maskData.BrushLeft
                    korrHoehe = maskData.BrushBottom - maskData.BrushTop
                    korrHinzu = PixelsOfSize(maskData.BrushAddRaster, corrWidth, korrHoehe)
                    korrWeg = PixelsOfSize(maskData.BrushSubtractRaster, corrWidth, korrHoehe)
                    If korrHinzu Is Nothing AndAlso korrWeg Is Nothing Then corrWidth = 0
                End If
                ' DAS RASTER DER MASKE, nicht ihr PNG: es liegt bereits im Speicher, und wo nur
                ' die Speicherform da ist, entpackt die Maske sie EINMAL und behaelt sie.
                Dim maskRaster As AlphaRaster = If(maskData.IsGradient, Nothing, maskData.Raster)
                If Not maskData.IsGradient AndAlso maskRaster Is Nothing Then Return Nothing
                Dim dWidth = If(maskRaster Is Nothing, 0, maskRaster.Width)
                Dim dHeight = If(maskRaster Is Nothing, 0, maskRaster.Height)
                Dim dStride = dWidth
                ' Der Puffer GEHOERT DER MASKE und ist unveraenderlich. Wer hineinschreiben will
                ' (nur die Fuellung tut das), legt sich vorher eine eigene Abschrift an.
                Dim dBuf As Byte() = If(maskRaster Is Nothing, Nothing, maskRaster.Pixels)

                ' Verlaufsachse EINMAL vorbereiten: Start- und Endpunkt in Quellpixeln, dazu
                ' der Kehrwert des Achsenquadrats fuer die Projektion je Pixel.
                Dim gx0, gy0, gAchseX, gAchseY, gInvLen2 As Double
                Dim gRadius, gEx, gEy, gRatio, gInner As Double
                Dim gTwoSided = maskData.IsLinearGradient AndAlso maskData.GradientTwoSided
                If maskData.IsGradient Then
                    gx0 = maskData.GradientStartXPercent / 100.0 * sourceWidth
                    gy0 = maskData.GradientStartYPercent / 100.0 * sourceHeight
                    gAchseX = maskData.GradientEndXPercent / 100.0 * sourceWidth - gx0
                    gAchseY = maskData.GradientEndYPercent / 100.0 * sourceHeight - gy0
                    Dim len2 = gAchseX * gAchseX + gAchseY * gAchseY
                    ' Beide Punkte aufeinander = keine Achse bzw. kein Radius: dann waere die
                    ' Maske ueberall halb gedeckt statt eines Verlaufs. Lieber gar keine Maske.
                    If len2 < 0.000001 Then Return Nothing
                    gInvLen2 = 1.0 / len2
                    If maskData.IsLinearGradient Then
                        ' Der Regler "Weiche Kante" bekommt beim linearen Verlauf eine
                        ' Bedeutung, statt wirkungslos zu bleiben: er staucht den Uebergang um
                        ' die MITTE der Achse zusammen. 100 % = voller Weg zwischen den beiden
                        ' Punkten (Standard), 0 % = harte Kante genau in der Mitte. Ein Weichzeichner
                        ' waere hier der falsche Weg - die Rampe ist schon glatt, und Blur kostet
                        ' bei 45 MP echte Zeit, ohne etwas zu aendern.
                        gInner = Math.Max(0.02, Math.Min(1.0, maskData.GradientFeatherPercent / 100.0))
                    End If
                    If maskData.IsRadialGradient Then
                        ' Radial: die Achse ist die erste Halbachse. Ihre Richtung ist zugleich
                        ' die Drehung der Ellipse, deshalb wird jeder Punkt in dieses gedrehte
                        ' System gerechnet und die zweite Achse ueber das Verhaeltnis skaliert.
                        gRadius = Math.Sqrt(len2)
                        gEx = gAchseX / gRadius
                        gEy = gAchseY / gRadius
                        gRatio = Math.Max(0.05, maskData.GradientRadiusRatio)
                        ' Innerer Anteil mit voller Deckung; der Rest ist der weiche Uebergang.
                        gInner = Math.Max(0.0, Math.Min(1.0, 1.0 - maskData.GradientFeatherPercent / 100.0))
                    End If
                End If

                ' MASKEN-Ebene mit deklarativer Füllung: die LUMINANZ der Füllung stuft die Maskenform ab
                ' (Schwarz→0, Weiß→voll, Verlauf→Rampe), bevor sie durch die Geometrie läuft. So bestimmt
                ' die Füllung, WIE STARK die Anpassung je Bereich wirkt - ohne die Maskenform zu verlieren.
                ' Bei einem Verlauf gibt es kein Raster - eine Fuellung hat dort nichts zu
                ' stufen, die Rampe IST schon die Abstufung.
                If dBuf IsNot Nothing AndAlso fillLayer IsNot Nothing AndAlso fillLayer.HasFill() Then
                    Dim lum = ComputeFillLuminance(dWidth, dHeight, fillLayer.FillColor, GradientFillSpec.FromLayer(fillLayer))
                    If lum IsNot Nothing Then
                        ' EIGENE ABSCHRIFT: der Puffer darueber gehoert der Maske und wird von
                        ' anderen Wegen gleichzeitig gelesen.
                        dBuf = CType(dBuf.Clone(), Byte())
                        For y = 0 To dHeight - 1
                            Dim dRow = y * dStride, lRow = y * dWidth
                            For x = 0 To dWidth - 1
                                dBuf(dRow + x) = CByte(CInt(dBuf(dRow + x)) * CInt(lum(lRow + x)) \ 255)
                            Next
                        Next
                    End If
                End If

                ' Zunächst in die tatsächliche Pipeline-Eingangsgröße (Vollbild oder Preview)
                ' rasterisieren. Dadurch benutzt die anschließende Geometrie exakt dieselben
                ' Pixelrundungen wie das Bild und braucht keine zweite, leicht abweichende Matrix.
                Dim inputMask = New SKBitmap(pipelineInputWidth, pipelineInputHeight, SKColorType.Alpha8, SKAlphaType.Premul)
                Dim iStride = inputMask.RowBytes
                Dim iBuf = New Byte(iStride * pipelineInputHeight - 1) {}

                ' NUR IM MASKENRECHTECK RASTERN. Der Puffer ist ueberall 0, und ausserhalb des
                ' Rechtecks kann auch nichts anderes herauskommen: die Abtastung faellt dort ins
                ' Leere. ZWEI Ausnahmen, und nur die beiden - ein VERLAUF gilt fuer das ganze Bild
                ' (er wird geklemmt, nicht begrenzt), und eine UMKEHRUNG macht aus der 0 eine 255.
                ' Eine Pinselkorrektur bringt ihr eigenes Rechteck mit; es geht in die Vereinigung.
                '
                ' WARUM: die Schleife lief ueber das ganze Bild, je Ebene und je Render. Gemessen
                ' kostete eine Maskenebene damit bei 24 MP rund 340 ms - unabhaengig davon, ob ihre
                ' Maske 240x240 gross war oder bildfuellend.
                Dim yFrom = 0, yTo = pipelineInputHeight - 1
                Dim xFrom = 0, xTo = pipelineInputWidth - 1
                If Not maskData.IsGradient AndAlso Not maskData.Inverted Then
                    Dim scopeLeft = maskData.Left, scopeTop = maskData.Top
                    Dim scopeRight = maskData.Right, scopeBottom = maskData.Bottom
                    If corrWidth > 0 Then
                        scopeLeft = Math.Min(scopeLeft, maskData.BrushLeft)
                        scopeTop = Math.Min(scopeTop, maskData.BrushTop)
                        scopeRight = Math.Max(scopeRight, maskData.BrushRight)
                        scopeBottom = Math.Max(scopeBottom, maskData.BrushBottom)
                    End If
                    ' Zwei Bildpunkte Zugabe an jeder Kante: die Abtastung rundet, und ein zu enger
                    ' Rand waere an der Kante sichtbar. Zwei kosten nichts und decken jede Rundung.
                    xFrom = Math.Max(0, CInt(Math.Floor(scopeLeft * pipelineInputWidth / CDbl(sourceWidth))) - 2)
                    xTo = Math.Min(pipelineInputWidth - 1, CInt(Math.Ceiling(scopeRight * pipelineInputWidth / CDbl(sourceWidth))) + 2)
                    yFrom = Math.Max(0, CInt(Math.Floor(scopeTop * pipelineInputHeight / CDbl(sourceHeight))) - 2)
                    yTo = Math.Min(pipelineInputHeight - 1, CInt(Math.Ceiling(scopeBottom * pipelineInputHeight / CDbl(sourceHeight))) + 2)
                End If

                ' ZEILENWEISE PARALLEL. Die Schleife liest ausschliesslich unveraenderliche Puffer
                ' (Maskenraster, Pinselkorrektur) und schreibt je Zeile nur in ihren eigenen
                ' Abschnitt von iBuf - keine Sperre noetig.
                '
                ' WARUM HIER: gemessen wurde am Overlay-Weg der Maskenbedienung. Von 326 ms je
                ' Projektion entfielen laut eingebautem Maskenprofil 319 ms auf das ZUSAMMENSETZEN
                ' der Bestandteile und nur 4 ms auf die Rueckprojektion daneben, die laengst
                ' parallel lief. Das Zusammensetzen landet je Bestandteil genau hier.
                '
                ' Die Begrenzung auf das Maskenrechteck darueber bleibt der erste Hebel und ist
                ' der wirksamere, solange die Maske klein ist. Sie greift nur nicht, wenn eine
                ' Pinselkorrektur ueber das ganze Bild reicht - und genau dann zahlt sich das
                ' Aufteilen aus.
                ForEachRow(xTo - xFrom + 1, yTo - yFrom + 1,
                    Sub(rowIndex As Integer)
                    Dim y = yFrom + rowIndex
                    Dim sySource = CInt(Math.Floor((y + 0.5) * sourceHeight / pipelineInputHeight))
                    Dim sy = sySource - maskData.Top
                    Dim iRow = y * iStride
                    For x = xFrom To xTo
                        Dim sx = CInt(Math.Floor((x + 0.5) * sourceWidth / pipelineInputWidth)) - maskData.Left
                        Dim alpha = 0
                        If maskData.IsRadialGradient Then
                            ' Abstand im gedrehten Ellipsensystem: 0 = Mittelpunkt, 1 = Rand.
                            Dim dx = sx + maskData.Left - gx0
                            Dim dy = sySource - gy0
                            Dim laengs = (dx * gEx + dy * gEy) / gRadius
                            Dim quer = (-dx * gEy + dy * gEx) / (gRadius * gRatio)
                            Dim d = Math.Sqrt(laengs * laengs + quer * quer)
                            If d <= gInner Then
                                alpha = 255
                            ElseIf d >= 1.0 Then
                                alpha = 0
                            Else
                                Dim t2 = (d - gInner) / Math.Max(0.000001, 1.0 - gInner)
                                Dim s2 = t2 * t2 * (3.0 - 2.0 * t2)
                                alpha = CInt(Math.Round((1.0 - s2) * 255.0))
                            End If
                        ElseIf maskData.IsGradient Then
                            ' Projektion des Pixels auf die Verlaufsachse: t = 0 am Startpunkt
                            ' (volle Deckung), t = 1 am Endpunkt (keine). Ausserhalb wird
                            ' geklemmt, der Verlauf gilt also fuer das GANZE Bild.
                            Dim t = ((sx + maskData.Left - gx0) * gAchseX + (sySource - gy0) * gAchseY) * gInvLen2
                            ' Weichheit um die Mitte: t=0,5 bleibt der Wendepunkt, gInnen ist die
                            ' Breite des Uebergangs (siehe oben).
                            If gTwoSided Then
                                ' Beidseitig: der Startpunkt ist die Mitte des Streifens, t der Abstand
                                ' davon. Das Auslaufen endet auf beiden Seiten bei 1 und beginnt um
                                ' die Breite des Uebergangs weiter innen.
                                t = 1.0 + (Math.Abs(t) - 1.0) / gInner
                            Else
                                t = 0.5 + (t - 0.5) / gInner
                            End If
                            If t <= 0.0 Then
                                alpha = 255
                            ElseIf t >= 1.0 Then
                                alpha = 0
                            Else
                                ' Smoothstep statt linear: eine lineare Rampe zeigt an ihren
                                ' beiden Enden eine sichtbare Kante (Mach-Band), gerade in
                                ' Himmelsflaechen. Der weiche Ein- und Ausstieg ist das, was
                                ' einen Verlaufsfilter unauffaellig macht.
                                Dim s = t * t * (3.0 - 2.0 * t)
                                alpha = CInt(Math.Round((1.0 - s) * 255.0))
                            End If
                        ElseIf sx >= 0 AndAlso sy >= 0 AndAlso sx < dWidth AndAlso sy < dHeight Then
                            alpha = dBuf(sy * dStride + sx)
                        End If
                        ' Pinselkorrektur NACH dem Verlauf und VOR dem Umkehren: "Umkehren"
                        ' soll das fertige Ergebnis spiegeln, nicht nur den Verlaufsanteil -
                        ' sonst kaeme ein weggepinselter Bereich beim Umkehren zurueck.
                        If corrWidth > 0 Then
                            Dim kx = sx + maskData.Left - maskData.BrushLeft
                            Dim ky = sySource - maskData.BrushTop
                            If kx >= 0 AndAlso ky >= 0 AndAlso kx < corrWidth AndAlso ky < korrHoehe Then
                                Dim ki = ky * corrWidth + kx
                                If korrHinzu IsNot Nothing Then alpha += korrHinzu(ki)
                                If korrWeg IsNot Nothing Then alpha -= korrWeg(ki)
                                If alpha < 0 Then
                                    alpha = 0
                                ElseIf alpha > 255 Then
                                    alpha = 255
                                End If
                            End If
                        End If
                        If maskData.Inverted Then alpha = 255 - alpha
                        iBuf(iRow + x) = CByte(alpha)
                    Next
                    End Sub)
                Marshal.Copy(iBuf, 0, inputMask.GetPixels(), iBuf.Length)

                ' Verlaeufe sind bereits glatt - ihr Weichheits-Regler sitzt in der Geometrie
                ' (GradientFeatherPercent), nicht in einem nachgeschalteten Weichzeichner.
                If maskData.FeatherPixels > 0.05F AndAlso Not maskData.IsGradient Then
                    Dim initialScale = (pipelineInputWidth / CSng(sourceWidth) +
                                        pipelineInputHeight / CSng(sourceHeight)) / 2.0F
                    Dim blurred = BlurAlphaMask(inputMask, maskData.FeatherPixels * initialScale)
                    If blurred IsNot Nothing Then inputMask = ReplaceBitmap(inputMask, blurred)
                End If
                Return inputMask
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Die fertige Maske in AUSGABEgröße: alle Bestandteile der Reihe nach gerastert,
        ''' miteinander verrechnet und danach durch dieselbe Geometriekette geschickt wie das Bild.
        '''
        ''' Der ERSTE Bestandteil setzt das Ergebnis, unabhängig von seinem Modus - vor ihm gibt es
        ''' nichts, worauf man rechnen könnte. Jeder weitere kommt mit seinem Modus hinzu:
        ''' Hinzufügen nimmt je Pixel das MAXIMUM (nicht die Summe: zweimal dieselbe Stelle soll
        ''' dasselbe ergeben wie einmal), Abziehen die Differenz, Schneiden das Minimum.
        '''
        ''' Ein Bestandteil, der nichts liefert, wird ÜBERSPRUNGEN und verwirft nicht die ganze
        ''' Maske - dieselbe Regel wie bisher für eine beschädigte Maske, nur eine Ebene tiefer.</summary>
        Private Shared Function BuildPersistentMaskForOutput(maskData As ImageMask, geometry As ImageAdjustments,
                                                              pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                              targetW As Integer, targetH As Integer,
                                                              layerOpacity As Single,
                                                              Optional fillLayer As MaskedAdjustmentLayer = Nothing,
                                                              Optional ignoreDensity As Boolean = False) As SKBitmap
            If maskData Is Nothing OrElse pipelineInputWidth <= 0 OrElse pipelineInputHeight <= 0 OrElse
               targetW <= 0 OrElse targetH <= 0 OrElse
               maskData.SourceWidthPixels <= 0 OrElse maskData.SourceHeightPixels <= 0 Then Return Nothing

            ' MASKE AUS: sie begrenzt nichts mehr, also volle Deckung ueberall. Das ist bewusst
            ' etwas anderes als eine FEHLENDE Maske - die wirkt gar nicht (Nothing weiter unten),
            ' waehrend diese hier die Anpassung ueberall wirken laesst. Genau dafuer schaltet man
            ' sie ab: um zu sehen, was ohne sie geschaehe. Die Dichte gehoert der Maske und ist
            ' damit ebenfalls aus; die Deckkraft der EBENE bleibt.
            If maskData.IsDisabled Then
                Dim opaque = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
                Dim value = CByte(Math.Round(255.0 * Clamp(layerOpacity, 0, 1)))
                Dim oStride = opaque.RowBytes
                Dim oBuf = New Byte(oStride * targetH - 1) {}
                For i = 0 To oBuf.Length - 1
                    oBuf(i) = value
                Next
                Marshal.Copy(oBuf, 0, opaque.GetPixels(), oBuf.Length)
                Return opaque
            End If

            ' GEMERKT: dieselbe Maske in denselben Massen. Der Aufbau haengt an Maskeninhalt,
            ' Geometrie, Massen und Deckkraft - NICHT an den Farbreglern. Beim Ziehen eines
            ' Belichtungsreglers an einer Korrekturebene entsteht also bei jedem Vorschaubild
            ' dieselbe Maske neu; gemessen sind das 248 ms je Ebene bei 45 MP.
            ' Der Fuellungs-Fall bleibt aussen vor: dort geht der Inhalt der EBENE mit ein.
            Dim cacheKey As String = Nothing
            If fillLayer Is Nothing Then
                cacheKey = String.Join("|", MaskFingerprint(maskData),
                                       MaskGeometryKey(BuildMaskGeometry(geometry)),
                                       pipelineInputWidth, pipelineInputHeight, targetW, targetH,
                                       KeyPart(layerOpacity)) & If(ignoreDensity, "|nd", "")
                Dim cached = TryTakeMaskRaster(cacheKey, targetW, targetH)
                If cached IsNot Nothing Then Return cached
            End If

            If maskData.GetComponents().Count = 0 Then Return Nothing
            Try
                Dim inputMask = BuildMaskInInputSpace(maskData, pipelineInputWidth, pipelineInputHeight, fillLayer)
                If inputMask Is Nothing Then Return Nothing

                Using inputMask
                    ' Ebenen-Deckkraft UND Maskendichte, beide an derselben Stelle: die eine gehoert
                    ' der Ebene, die andere der Maske. Ein Objekt mit Ebenenmaske kommt hier mit
                    ' layerOpacity = 1 herein und bekommt seine Abstufung damit ueber die Dichte.
                    ' Ohne Dichte nur fuer die Verfeinerung der Kante (BuildLayerMaskForOutput): sie
                    ' filtert die reine Form und rechnet Dichte und Deckkraft erst danach ein.
                    Dim opacity = Clamp(layerOpacity, 0, 1) *
                                  If(ignoreDensity, 1.0F, Clamp(CSng(maskData.Density / 100.0), 0, 1))
                    Dim maskGeometry = BuildMaskGeometry(geometry)

                    ' ABKUERZUNG bei neutraler Geometrie und unveraenderten Massen: dann sind die
                    ' sieben Stufen unten die Identitaet, und das Aufblasen der Alpha8-Maske auf vier
                    ' Kanaele waere Arbeit fuer nichts (bei 45 MP 181 MB statt 45 MB durch sieben
                    ' Stufen, gemessen 166 ms). Die Neutralitaet wird NICHT ueber eine eigene
                    ' Feldliste bestimmt, sondern ueber denselben Schluessel, den auch der
                    ' Deckungs-Speicher benutzt - eine dritte Liste liefe irgendwann auseinander.
                    If pipelineInputWidth = targetW AndAlso pipelineInputHeight = targetH AndAlso
                       String.Equals(MaskGeometryKey(maskGeometry), NeutralMaskGeometryKey(maskGeometry), StringComparison.Ordinal) Then
                        Return StoreMaskRaster(cacheKey, BuildAlpha8FromAlphaMask(inputMask, targetW, targetH, opacity))
                    End If

                    Dim maskPixels = New SKBitmap(pipelineInputWidth, pipelineInputHeight, SKColorType.Bgra8888, SKAlphaType.Premul)
                    Dim pStride = maskPixels.RowBytes
                    Dim pBuf = New Byte(pStride * pipelineInputHeight - 1) {}
                    Dim alphaBuf = New Byte(inputMask.RowBytes * inputMask.Height - 1) {}
                    Marshal.Copy(inputMask.GetPixels(), alphaBuf, 0, alphaBuf.Length)
                    Dim inputStride = inputMask.RowBytes
                    ForEachRow(pipelineInputWidth, pipelineInputHeight,
                        Sub(y As Integer)
                            Dim aRow = y * inputStride, pRow = y * pStride
                            For x = 0 To pipelineInputWidth - 1
                                Dim a = alphaBuf(aRow + x), o = pRow + x * 4
                                pBuf(o) = a : pBuf(o + 1) = a : pBuf(o + 2) = a : pBuf(o + 3) = a
                            Next
                        End Sub)
                    Marshal.Copy(pBuf, 0, maskPixels.GetPixels(), pBuf.Length)

                    ' NUR DAS BELEGTE RECHTECK wird durch die Kette gezeichnet: ausserhalb ist die
                    ' Maske null und bliebe es nach jeder Stufe. Bitgleich, siehe ApplyGeometryPipeline.
                    maskPixels = ApplyGeometryPipeline(maskPixels, maskGeometry,
                                                       NonZeroBounds(alphaBuf, inputStride, pipelineInputWidth, pipelineInputHeight))

                    ' Derselbe Pfad sollte dieselbe Größe liefern. Der Fallback schützt dennoch vor
                    ' alten/inkonsistenten Rezeptmaßen, ohne die Korrektur global werden zu lassen.
                    If maskPixels.Width <> targetW OrElse maskPixels.Height <> targetH Then
                        Dim scaled = New SKBitmap(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul)
                        Using canvas = New SKCanvas(scaled)
                            canvas.Clear(SKColors.Transparent)
                            Using paint = New SKPaint With {.IsAntialias = True}
                                DrawBitmapSampled(canvas, maskPixels, New SKRect(0, 0, maskPixels.Width, maskPixels.Height),
                                                  New SKRect(0, 0, targetW, targetH),
                                                  New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint)
                            End Using
                        End Using
                        maskPixels = ReplaceBitmap(maskPixels, scaled)
                    End If

                    Dim transformed As Byte() = Nothing, transformedStride As Integer = 0
                    If Not TryBorrowBgraBuffer(maskPixels, transformed, transformedStride) Then
                        maskPixels.Dispose()
                        Return Nothing
                    End If
                    ' Deckkraft und Dichte stehen schon oben, vor der Abkuerzung.
                    Dim result = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
                    Dim rStride = result.RowBytes
                    Dim rBuf = New Byte(rStride * targetH - 1) {}
                    ForEachRow(targetW, targetH,
                        Sub(y As Integer)
                            Dim pRow = y * transformedStride, rRow = y * rStride
                            For x = 0 To targetW - 1
                                rBuf(rRow + x) = CByte(Math.Round(transformed(pRow + x * 4 + 3) * opacity))
                            Next
                        End Sub)
                    Marshal.Copy(rBuf, 0, result.GetPixels(), rBuf.Length)
                    maskPixels.Dispose()
                    Return StoreMaskRaster(cacheKey, result)
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Maske im Raum der Pipeline-Eingabe, VOR der Geometrie: alle sichtbaren
        ''' Bestandteile verrechnet, danach umgekehrt, wenn die Maske es verlangt. Alpha8, gehoert
        ''' dem Aufrufer; Nothing, wenn kein Bestandteil etwas beitraegt. Geteilt vom Weg auf dem
        ''' Prozessor (BuildPersistentMaskForOutput) und dem auf der Karte (ImageProcessorGpuGeometry.vb).</summary>
        Private Shared Function BuildMaskInInputSpace(maskData As ImageMask, pipelineInputWidth As Integer,
                                                      pipelineInputHeight As Integer,
                                                      fillLayer As MaskedAdjustmentLayer) As SKBitmap
            Dim inputMask As SKBitmap = Nothing
            For Each component In maskData.GetComponents()
                ' Ein ausgeschalteter Bestandteil faellt hier weg, an derselben Stelle wie ein
                ' leerer. Damit gilt "der ERSTE setzt das Ergebnis" fuer den ersten SICHTBAREN.
                If Not component.IsVisible Then Continue For
                Dim part = BuildComponentMaskForInput(component, maskData.SourceWidthPixels, maskData.SourceHeightPixels,
                                                      pipelineInputWidth, pipelineInputHeight, fillLayer)
                If part Is Nothing Then Continue For
                If inputMask Is Nothing Then
                    inputMask = part
                Else
                    CombineMaskInto(inputMask, part, component.Mode)
                    part.Dispose()
                End If
            Next
            If inputMask Is Nothing Then Return Nothing
            ' Umkehrung des FERTIGEN Ergebnisses, nach allen Bestandteilen und vor der Geometrie.
            ' Traegt kein Bestandteil etwas bei, bleibt es bei Nothing: eine leere Maske wirkt
            ' gar nicht, und daran aendert auch das Umkehren nichts.
            If maskData.InvertResult Then InvertAlphaMaskInPlace(inputMask)
            Return inputMask
        End Function

        ''' <summary>Rand um das Maskenrechteck, in Bildpunkten. GEMESSEN, nicht geschätzt
        ''' (<c>Diagnostics/Kettenmessung</c>, Befehl <c>raender</c>): die Reichweiten der
        ''' Nachbarschaftsstufen sind absolut und wachsen NICHT mit der Bildgröße - Glühen 4,
        ''' Rauschminderung 3, Struktur 2, Weichzeichner 2. Acht deckt alle ab. Die Klarheit gehört
        ''' nicht mehr dazu: sie wächst mit dem Bild und läuft deshalb nie im Ausschnitt.</summary>
        Private Const MaskScopeMargin As Integer = 8

        ''' <summary>Das Rechteck wird auf Vielfache dieser Zahl ausgerichtet, und das ist keine
        ''' Kosmetik: der Dither der Quantisierung ist ein geordnetes 8x8-Muster aus den
        ''' BILDKOORDINATEN (siehe <c>ImageProcessorPointOps</c>). Auf einem nicht ausgerichteten
        ''' Ausschnitt sitzt es verschoben, und das Ergebnis weicht an Zehntausenden Stellen um je
        ''' eine Stufe ab - unsichtbar, aber nicht mehr bitgleich nachweisbar. Ausgerichtet steht
        ''' es an derselben Stelle wie im Vollbild.</summary>
        Private Const MaskScopeAlignment As Integer = 8

        ''' <summary>Unterhalb dieses Anteils der Bildfläche lohnt der Ausschnitt. Darüber kostet
        ''' das Ausschneiden und Zurückschreiben mehr, als die kleinere Kette einspart.</summary>
        Private Const MaskScopeMaxAreaShare As Double = 0.7

        ''' <summary>NUR FÜR DEN PRÜFSTAND: erzwingt den Vollbildweg, damit sich beide Wege
        ''' gegeneinander halten lassen (dasselbe Rezept einmal so, einmal so, und die Ergebnisse
        ''' müssen bitgleich sein).
        '''
        ''' Ohne diesen Schalter prüft sich der Ausschnittweg nur selbst: man kann seine Bausteine
        ''' einzeln messen, aber nicht den ECHTEN Weg durch <c>ApplyMaskedAdjustmentLayersCore</c>
        ''' samt Besitzprüfung, Rechteckwahl und Rückschreiben. Genau dort sitzen die Fehler, die
        ''' eine Bausteinprüfung nicht sieht.
        '''
        ''' Im Betrieb wird das Feld nie geschrieben.</summary>
        Private Shared _maskScopeEnabled As Boolean = True

        ''' <summary>Wie oft der Ausschnittweg tatsächlich gelaufen ist. NUR damit eine Prüfung
        ''' feststellen kann, dass sie ihn überhaupt getroffen hat.
        '''
        ''' Der Grund steht in der Geschichte dieser Zeile: die erste Fassung der Whitelist-Prüfung
        ''' war grün, obwohl sie den Weg nie erreichte - ihr Testrezept trug keine globalen Regler,
        ''' also blieb das Bild fremder Besitz, und der Ausschnittweg lehnte ab. Eine Prüfung, die
        ''' ihr Messobjekt nicht trifft, prüft nur, dass nichts da ist.</summary>
        Private Shared _maskScopeUseCount As Integer = 0

        ''' <summary>Darf die Kette dieser Ebene über einem AUSSCHNITT laufen?
        '''
        ''' Die Liste ist gemessen und nicht hergeleitet (<c>Diagnostics/Kettenmessung raender</c>).
        ''' Ausgeschlossen sind zwei Sorten: Stufen, die an der POSITION im Bild hängen (Vignette
        ''' weicht um bis zu 92 Stufen ab, Körnung 56, Staub und Kratzer 76; Tilt-Shift legt sein
        ''' Band nach der Bildmitte und ist ungemessen gleich mit draussen), und Stufen, die auch
        ''' ausgerichtet nur dither-gleich bleiben (Farbrauschen 2, grobes Farbrauschen 1).
        '''
        ''' Die SCHÄRFE ist bewusst ganz draußen, obwohl sie bei halbem Radius bitgleich war: bei
        ''' vollem Radius ist sie es nicht mehr, und wo genau die Grenze liegt, ist nicht gemessen.
        ''' Eine ungemessene Grenze im Quelltext wäre schlimmer als der entgangene Gewinn.
        '''
        ''' Die KLARHEIT ist ebenfalls draußen: ihre Reichweite ist ein Anteil der Bildgröße (siehe
        ''' ApplyClarity), auf einem Ausschnitt also eine andere, und bei großen Bildern mehrere
        ''' Dutzend Bildpunkte - weit über dem Rand von <c>MaskScopeMargin</c>. Aus demselben Grund
        ''' bleibt der WEICHZEICHNER draußen (ApplyImageBlur), dessen Reichweite noch größer ist.
        '''
        ''' Der DUNST ist in beiden Richtungen draußen: Entfernen wie Hinzufügen schätzen Dunstlicht
        ''' und Durchlässigkeit aus Zellmitteln des ganzen Bildes (ApplyDehaze, ApplyAddedHaze), über
        ''' einem Ausschnitt käme ein anderes Dunstlicht und eine andere Karte heraus (gemessen bis
        ''' 6 Stufen in 93 000 Punkten).
        '''
        ''' <para>ZWEITE AUSSCHLUSSKLASSE, und sie ist die tückischere: Stufen, die das GANZE BILD
        ''' ANALYSIEREN und aus dem Ergebnis ihre Parameter ableiten. Sie fallen bei einem Vergleich
        ''' Vollbild gegen Ausschnitt nur dann auf, wenn der Ausschnitt zufällig eine andere
        ''' Statistik trägt - eine Messung allein findet sie also nicht verlässlich, man muss sie
        ''' im Quelltext suchen. Bei uns ist das genau eine: das FILMNEGATIV. Fehlen Basis- und
        ''' Dichtefarbe im Rezept, schätzt <c>ResolveFilmNegativeStats</c> beide aus dem Bild, das
        ''' gerade vorliegt (Stapelverarbeitung, wiederhergestellte Anpassungen). Über einem
        ''' Ausschnitt käme eine andere Schätzung heraus, und dieselbe lokale Korrektur sähe anders
        ''' aus als auf dem Vollbild. Der Regler bleibt deshalb GANZ draußen, auch wenn beide Farben
        ''' gesetzt sind - eine Bedingung, die von zwei Zeichenketten im Rezept abhängt, ist zu
        ''' zerbrechlich für diese Stelle.</para>
        '''
        ''' Abgesichert durch die Prüfung „Ebenen-Ausschnitt: die erlaubten Regler sind bitgleich",
        ''' die jeden hier erlaubten Regler einzeln gegen den Vollbildweg hält.</summary>
        Private Shared Function LayerAdjustmentsAreCropSafe(a As ImageAdjustments) As Boolean
            If a Is Nothing Then Return False
            ' Ohne gespeicherte Basis-/Dichtefarbe misst Filmnegativ aus dem Bild. Ein
            ' lokaler Ausschnitt hätte andere Werte; auch mit gesetzten Farben bleibt es
            ' bewusst außerhalb der Whitelist (siehe Erläuterung oben).
            ' Eine Erweiterung ist eine fremde Rechnung; ob sie ueber einem Ausschnitt dasselbe
            ' ergibt, laesst sich hier nicht pruefen, also bleibt sie draussen.
            Return String.IsNullOrEmpty(a.ExtensionSettings) AndAlso
                   a.Vignette = 0 AndAlso
                   a.TiltShiftAmount = 0 AndAlso
                   a.Grain = 0 AndAlso
                   a.DustScratches = 0 AndAlso
                   a.AddNoise = 0 AndAlso
                   a.ColorNoiseReduction = 0 AndAlso
                   a.FarbrauschGrob = 0 AndAlso
                   a.ColorNoiseAdd = 0 AndAlso
                   a.Sharpness = 0 AndAlso
                   a.Clarity = 0 AndAlso
                   Not a.UsesStructureVersion1() AndAlso
                   a.Blur = 0 AndAlso
                   a.Haze = 0 AndAlso
                   IsNoiseReductionCropSafe(a) AndAlso
                   Not a.NegativeEnabled AndAlso
                   Not a.UsesLocalToneZones() AndAlso
                   Not a.ToneRestoreReadsSurround()
        End Function

        ''' <summary>Vertraegt die Rauschminderung dieser Ebene einen Ausschnitt?
        '''
        ''' DER FUEHRUNGSFILTER NICHT, und das ist gemessen: er liest je Bildpunkt die Statistik
        ''' seiner Umgebung und mittelt danach ein zweites Mal darueber. Am Rand eines Ausschnitts
        ''' fehlt ihm diese Umgebung, und das Ergebnis weicht dort um zwei Stufen ab - genau der
        ''' Fall, den die Whitelist fernhalten soll. Der Gauss daneben bleibt drin: sein Sigma
        ''' erreicht 2,45, das haelt die Toleranz.
        '''
        ''' Der Preis ist derselbe wie bei der Schaerfe: eine Korrekturebene mit dem neuen Verfahren
        ''' rechnet wieder ueber das ganze Bild. Ihn zu vermeiden hiesse, den Ausschnittweg mit einem
        ''' RAND rechnen zu lassen - das waere die bessere Loesung und ein eigener Umbau, denn der
        ''' Rand muesste durch die ganze Kette wandern.</summary>
        Private Shared Function IsNoiseReductionCropSafe(a As ImageAdjustments) As Boolean
            If a.NoiseReduction = 0 Then Return True
            ' Das angepasste Verfahren erst recht: es schaetzt das Rauschen am GANZEN Bild, das es
            ' bekommt, und ein Ausschnitt ergaebe eine andere Schaetzung.
            Return a.NoiseReductionMethod <> NoiseReductionMethod.Guided AndAlso
                   a.NoiseReductionMethod <> NoiseReductionMethod.AdaptiveGuided
        End Function

        ''' <summary>Der Anzeigebereich, in dem <see cref="BuildSelectionMaskFromLayerMask"/> Punkte
        ''' zurueckrechnen muss: das Bild des belegten Maskenrechtecks auf dem HINWEG, mit Rand.
        '''
        ''' Warum das reicht: trifft ein Anzeigepunkt auf dem Rueckweg einen belegten Maskenpunkt,
        ''' liegt sein Quellpunkt im belegten Rechteck, und der Hinweg bildet ihn wieder auf den
        ''' Anzeigepunkt ab. Hin- und Rueckweg sind Umkehrungen bis auf das Klemmen an Stufenkanten
        ''' (bis 0,5 px je Klemmung, danach mit dem Massstab der folgenden Stufen vergroessert);
        ''' der Rand deckt das grosszuegig ab.
        '''
        ''' Das Bild eines Rechtecks ist nur bei Zuschnitt, Drehung, Spiegeln, Begradigen,
        ''' Bildgroesse und Leinwand sicher das Rechteck um seine vier abgebildeten Ecken. Mit
        ''' Perspektive oder Rasterverzerrung wird deshalb die ganze Anzeige abgesucht, ebenso wenn
        ''' eine Ecke nicht abbildbar ist.</summary>
        Private Shared Function ProjectionScanRect(mask As Byte(), stride As Integer, maskWidth As Integer, maskHeight As Integer,
                                                   sourceW As Integer, sourceH As Integer, adj As ImageAdjustments,
                                                   displayW As Integer, displayH As Integer) As SKRectI
            Dim whole = New SKRectI(0, 0, displayW, displayH)
            Dim steps = GeometrySteps(adj)
            For Each stepItem In steps
                If stepItem?.Adjustments Is Nothing Then Continue For
                Dim kind = If(stepItem.Kind, "").Trim().ToLowerInvariant()
                If kind <> "crop" AndAlso kind <> "transform" AndAlso kind <> "resize" AndAlso kind <> "canvas" Then Return whole
            Next
            Dim occupied = NonZeroBounds(mask, stride, maskWidth, maskHeight)
            If occupied.Width <= 0 OrElse occupied.Height <= 0 Then Return SKRectI.Empty

            Dim minX = Double.MaxValue, minY = Double.MaxValue
            Dim maxX = Double.MinValue, maxY = Double.MinValue
            For Each corner In {New SKPoint(occupied.Left, occupied.Top), New SKPoint(occupied.Right, occupied.Top),
                                New SKPoint(occupied.Left, occupied.Bottom), New SKPoint(occupied.Right, occupied.Bottom)}
                Dim mapped As SKPoint
                If Not TrySourcePointToGeometryOutputUnclipped(corner.X, corner.Y, sourceW, sourceH, adj, mapped) Then Return whole
                If Single.IsNaN(mapped.X) OrElse Single.IsNaN(mapped.Y) OrElse
                   Single.IsInfinity(mapped.X) OrElse Single.IsInfinity(mapped.Y) Then Return whole
                minX = Math.Min(minX, mapped.X) : maxX = Math.Max(maxX, mapped.X)
                minY = Math.Min(minY, mapped.Y) : maxY = Math.Max(maxY, mapped.Y)
            Next
            ' Der Massstab, mit dem ein halber Punkt Klemmung spaeter hoechstens waechst: das
            ' Verhaeltnis der groessten Anzeige- zur kleinsten Quellkante, mindestens eins.
            Dim growth = Math.Max(1.0, Math.Max(displayW, displayH) / CDbl(Math.Max(1, Math.Min(sourceW, sourceH))))
            Dim pad = CInt(Math.Ceiling(4 + 2 * steps.Count * growth))
            Dim left = CInt(Math.Max(0.0, Math.Floor(minX) - pad))
            Dim top = CInt(Math.Max(0.0, Math.Floor(minY) - pad))
            Dim right = CInt(Math.Min(CDbl(displayW), Math.Ceiling(maxX) + pad))
            Dim bottom = CInt(Math.Min(CDbl(displayH), Math.Ceiling(maxY) + pad))
            If right <= left OrElse bottom <= top Then Return SKRectI.Empty
            Return New SKRectI(left, top, right, bottom)
        End Function

        ''' <summary>Die Bildpunkte eines Alpha8-Rasters als Byte-Feld, oder Nothing bei einem anderen
        ''' Farbtyp. Fuer Schleifen, die sonst je Punkt <c>GetPixel(x, y).Alpha</c> fragten: das ist
        ''' ein Aufruf in die native Bibliothek samt Farbumrechnung, und bei Alpha8 liefert er genau
        ''' das gespeicherte Byte. Ein Aufrufer mit Nothing bleibt bei GetPixel.</summary>
        Friend Shared Function TryReadAlpha8(bitmap As SKBitmap, ByRef stride As Integer) As Byte()
            stride = 0
            If bitmap Is Nothing OrElse bitmap.ColorType <> SKColorType.Alpha8 Then Return Nothing
            Dim pixels = bitmap.GetPixels()
            If pixels = IntPtr.Zero Then Return Nothing
            stride = bitmap.RowBytes
            Dim buffer = New Byte(stride * bitmap.Height - 1) {}
            Marshal.Copy(pixels, buffer, 0, buffer.Length)
            Return buffer
        End Function

        ''' <summary>Das kleinste Rechteck um alle Punkte ungleich null einer Alpha8-Maske. Eine
        ''' Maske ohne einen solchen Punkt liefert ein leeres Rechteck: dann ist nichts belegt.</summary>
        Private Shared Function NonZeroBounds(alpha As Byte(), stride As Integer, width As Integer, height As Integer) As SKRectI
            Dim top = -1, bottom = -1
            Dim left = width, right = -1
            For y = 0 To height - 1
                Dim row = y * stride
                Dim first = -1
                For x = 0 To width - 1
                    If alpha(row + x) <> 0 Then
                        first = x
                        Exit For
                    End If
                Next
                If first < 0 Then Continue For
                Dim last = first
                For x = width - 1 To first Step -1
                    If alpha(row + x) <> 0 Then
                        last = x
                        Exit For
                    End If
                Next
                If top < 0 Then top = y
                bottom = y
                If first < left Then left = first
                If last > right Then right = last
            Next
            If top < 0 Then Return SKRectI.Empty
            Return New SKRectI(left, top, right + 1, bottom + 1)
        End Function

        ''' <summary>Das ausgerichtete Rechteck, in dem diese Maske überhaupt deckt, oder Nothing,
        ''' wenn sich der Ausschnitt nicht lohnt (zu groß, oder die Maske deckt nirgends).</summary>
        Private Shared Function TryGetMaskScopeRect(mask As SKBitmap, imageWidth As Integer, imageHeight As Integer) As SKRectI?
            If Not _maskScopeEnabled Then Return Nothing
            If mask Is Nothing OrElse imageWidth <= 0 OrElse imageHeight <= 0 Then Return Nothing
            If mask.ColorType <> SKColorType.Alpha8 Then Return Nothing

            Dim stride = mask.RowBytes
            Dim buffer = New Byte(stride * mask.Height - 1) {}
            Marshal.Copy(mask.GetPixels(), buffer, 0, buffer.Length)

            Dim left = Integer.MaxValue, top = Integer.MaxValue
            Dim right = Integer.MinValue, bottom = Integer.MinValue
            ' Nur der Teil, den Maske UND Bild gemeinsam haben - eine Maske darf groesser sein.
            Dim scanWidth = Math.Min(mask.Width, imageWidth)
            Dim scanHeight = Math.Min(mask.Height, imageHeight)
            For y = 0 To scanHeight - 1
                Dim row = y * stride
                For x = 0 To scanWidth - 1
                    If buffer(row + x) = 0 Then Continue For
                    If x < left Then left = x
                    If x > right Then right = x
                    If y < top Then top = y
                    If y > bottom Then bottom = y
                Next
            Next
            If right < left OrElse bottom < top Then Return Nothing   ' die Maske deckt nirgends

            ' Rand dazu, dann nach aussen auf die Ausrichtung runden, dann aufs Bild klemmen.
            left = Math.Max(0, left - MaskScopeMargin)
            top = Math.Max(0, top - MaskScopeMargin)
            right = Math.Min(imageWidth - 1, right + MaskScopeMargin)
            bottom = Math.Min(imageHeight - 1, bottom + MaskScopeMargin)
            left -= (left Mod MaskScopeAlignment)
            top -= (top Mod MaskScopeAlignment)
            ' Ab hier die AUSSCHLIESSENDEN Kanten des Rechtecks; oben waren es die letzten Punkte,
            ' die die Maske noch deckt.
            Dim rightEdge = Math.Min(imageWidth, right + 1)
            Dim bottomEdge = Math.Min(imageHeight, bottom + 1)

            Dim area = CDbl(rightEdge - left) * CDbl(bottomEdge - top)
            If area <= 0 Then Return Nothing
            If area > CDbl(imageWidth) * CDbl(imageHeight) * MaskScopeMaxAreaShare Then Return Nothing

            Return New SKRectI(left, top, rightEdge, bottomEdge)
        End Function

        ''' <summary>Kette und Zusammensetzen NUR im Rechteck, direkt in <paramref name="target"/>.
        ''' Der Aufrufer muss Besitzer des Bildes sein - ausserhalb des Rechtecks bleibt es
        ''' unverändert, und genau das ist richtig: dort deckt die Maske nicht.</summary>
        Private Shared Function ApplyLayerAdjustmentsInRect(target As SKBitmap, effectMask As SKBitmap,
                                                            layerAdjustments As ImageAdjustments,
                                                            rect As SKRectI) As Boolean
            If target Is Nothing OrElse effectMask Is Nothing OrElse layerAdjustments Is Nothing Then Return False
            Dim width = rect.Width, height = rect.Height
            If width <= 0 OrElse height <= 0 Then Return False
            ' Lichter, Tiefen und Weiss richten sich nach der Helligkeit des GANZEN Bildes, nicht nach
            ' der des Rechtecks; sonst wirkte dieselbe Ebene im Ausschnitt anders als ueber das ganze
            ' Bild.
            Dim toneReference As ToneReference = Nothing
            If layerAdjustments.ReadsImageStatistics() Then
                toneReference = PerformanceTraceService.Measure("Layers: tone reference of the whole image",
                                                                Function() MeasureToneReference(target))
            End If

            Using crop = CopyBgraRegion(target, rect)
                If crop Is Nothing Then Return False
                Threading.Interlocked.Increment(_maskScopeUseCount)
                Using maskCrop = CopyAlphaRegion(effectMask, rect)
                    If maskCrop Is Nothing Then Return False
                    Using adjusted = PerformanceTraceService.Measure("Layers: chain of the layer",
                                                                     Function() ApplyPixelAdjustmentStages(crop, layerAdjustments, toneReference))
                        Using composited = PerformanceTraceService.Measure("Layers: blend through the mask",
                                                                           Function() CompositeSelectionScoped(crop, adjusted, maskCrop))
                            If composited Is Nothing Then Return False
                            Return WriteBgraRegion(composited, target, rect)
                        End Using
                    End Using
                End Using
            End Using
        End Function

        ' ZEILENWEISE zwischen Bitmap und Puffer, nie ueber das ganze Bild. Der erste Anlauf las in
        ' allen drei Funktionen das VOLLE Bild in ein Byte-Feld, aenderte darin das Rechteck und
        ' schrieb alles zurueck: bei 45 MP sind das 90 MB Kopie je Ebene, und genau die Ersparnis,
        ' um die es hier geht, war damit wieder weg (gemessen 18 statt der moeglichen Prozente).
        Private Shared Function CopyBgraRegion(source As SKBitmap, rect As SKRectI) As SKBitmap
            If source.ColorType <> SKColorType.Bgra8888 AndAlso source.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim sourceStride = source.RowBytes
            Dim sourcePixels = source.GetPixels()

            Dim result = New SKBitmap(rect.Width, rect.Height, source.ColorType, source.AlphaType)
            Dim resultStride = result.RowBytes
            Dim rowBytes = rect.Width * 4
            Dim row = New Byte(rowBytes - 1) {}
            For y = 0 To rect.Height - 1
                Marshal.Copy(IntPtr.Add(sourcePixels, (y + rect.Top) * sourceStride + rect.Left * 4), row, 0, rowBytes)
                Marshal.Copy(row, 0, IntPtr.Add(result.GetPixels(), y * resultStride), rowBytes)
            Next
            Return result
        End Function

        Private Shared Function CopyAlphaRegion(source As SKBitmap, rect As SKRectI) As SKBitmap
            Dim sourceStride = source.RowBytes
            Dim sourcePixels = source.GetPixels()

            Dim result = New SKBitmap(rect.Width, rect.Height, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim resultStride = result.RowBytes
            Dim rowBytes = Math.Min(rect.Width, Math.Max(0, source.Width - rect.Left))
            If rowBytes <= 0 Then Return result
            Dim row = New Byte(rowBytes - 1) {}
            For y = 0 To rect.Height - 1
                Dim sourceRow = y + rect.Top
                If sourceRow >= source.Height Then Exit For
                Marshal.Copy(IntPtr.Add(sourcePixels, sourceRow * sourceStride + rect.Left), row, 0, rowBytes)
                Marshal.Copy(row, 0, IntPtr.Add(result.GetPixels(), y * resultStride), rowBytes)
            Next
            Return result
        End Function

        Private Shared Function WriteBgraRegion(source As SKBitmap, target As SKBitmap, rect As SKRectI) As Boolean
            If source.ColorType <> target.ColorType Then Return False
            Dim sourceStride = source.RowBytes
            Dim targetStride = target.RowBytes
            Dim sourcePixels = source.GetPixels()
            Dim targetPixels = target.GetPixels()

            Dim rowBytes = rect.Width * 4
            Dim row = New Byte(rowBytes - 1) {}
            For y = 0 To rect.Height - 1
                Marshal.Copy(IntPtr.Add(sourcePixels, y * sourceStride), row, 0, rowBytes)
                Marshal.Copy(row, 0, IntPtr.Add(targetPixels, (y + rect.Top) * targetStride + rect.Left * 4), rowBytes)
            Next
            Return True
        End Function

        Private NotInheritable Class MaskRasterEntry
            Public Property Key As String
            ''' <summary>Dicht gepackt, ein Byte je Bildpunkt, Zeilenlaenge = Breite. Absichtlich
            ''' NICHT der Zeilenabstand der Bitmap: der haengt an Skias Ausrichtung und muss beim
            ''' Herausgeben ohnehin neu gesetzt werden.</summary>
            Public Property Raster As Byte()
            Public Property Width As Integer
            Public Property Height As Integer
            Public Property LastUse As Long
        End Class

        ' Gemerkte FERTIGE Masken der Korrekturebenen, in Ausgabegroesse. Anders als der
        ' Deckungs-Speicher darueber, der Objekt-Ebenenmasken haelt: dieser hier bedient den
        ' Renderweg der Korrekturebenen, der bisher gar nichts merkte.
        Private Shared ReadOnly _maskRasterCache As New List(Of MaskRasterEntry)()
        Private Shared ReadOnly _maskRasterLock As New Object()
        Private Shared _maskRasterClock As Long = 0
        ' Reicht fuer mehrere Ebenen in Vorschaugroesse (3072x2048 sind rund 6 MB je Ebene). In
        ' voller Aufloesung passt nur eine Handvoll, und dort laeuft jede Ebene ohnehin einmal. Zeigt
        ' die Karte die Vorschau in voller Groesse, waechst der Rahmen mit ihr (PreviewScaledBudget).
        Private Const MaskRasterBudgetBytes As Long = 96L * 1024L * 1024L

        ''' <summary>Wirft die gemerkten Masken weg. Gerufen aus <see cref="ClearBaseCache"/>, also
        ''' beim Bildwechsel und beim Verlassen des Editors.
        '''
        ''' Das Budget allein reicht als Aufraeumen NICHT: es begrenzt, wie viel liegen bleibt,
        ''' nicht wie lange. Ohne diese Zeile behielte ein statisches Feld bis zum Programmende bis
        ''' zu 96 MB Masken eines Bildes, das niemand mehr offen hat.</summary>
        Friend Shared Sub ClearMaskRasterCache()
            SyncLock _maskRasterLock
                _maskRasterCache.Clear()
            End SyncLock
        End Sub

        ''' <summary>Fertige Maske aus dem Speicher, als EIGENE Bitmap. Der Aufrufer entsorgt sie
        ''' (er hat sie in einem Using), der Speicher behaelt sein Byte-Feld.</summary>
        Private Shared Function TryTakeMaskRaster(key As String, targetW As Integer, targetH As Integer) As SKBitmap
            If String.IsNullOrEmpty(key) Then Return Nothing
            Dim raster As Byte() = Nothing
            SyncLock _maskRasterLock
                For Each entry In _maskRasterCache
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) AndAlso
                       entry.Width = targetW AndAlso entry.Height = targetH Then
                        _maskRasterClock += 1
                        entry.LastUse = _maskRasterClock
                        raster = entry.Raster
                        Exit For
                    End If
                Next
            End SyncLock
            If raster Is Nothing Then Return Nothing

            Dim result = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim rStride = result.RowBytes
            Dim rBuf = New Byte(rStride * targetH - 1) {}
            For y = 0 To targetH - 1
                Array.Copy(raster, y * targetW, rBuf, y * rStride, targetW)
            Next
            Marshal.Copy(rBuf, 0, result.GetPixels(), rBuf.Length)
            Return result
        End Function

        ''' <summary>Legt die fertige Maske ab und reicht sie unveraendert durch. Ohne Schluessel
        ''' (Fuellungs-Fall) passiert nichts.</summary>
        Private Shared Function StoreMaskRaster(key As String, mask As SKBitmap) As SKBitmap
            If String.IsNullOrEmpty(key) OrElse mask Is Nothing Then Return mask
            Dim width = mask.Width, height = mask.Height
            If width <= 0 OrElse height <= 0 Then Return mask

            Dim stride = mask.RowBytes
            Dim source = New Byte(stride * height - 1) {}
            Marshal.Copy(mask.GetPixels(), source, 0, source.Length)
            Dim raster = New Byte(width * height - 1) {}
            For y = 0 To height - 1
                Array.Copy(source, y * stride, raster, y * width, width)
            Next

            SyncLock _maskRasterLock
                _maskRasterClock += 1
                For Each entry In _maskRasterCache
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) Then
                        entry.Raster = raster
                        entry.Width = width
                        entry.Height = height
                        entry.LastUse = _maskRasterClock
                        Return mask
                    End If
                Next
                _maskRasterCache.Add(New MaskRasterEntry With {
                    .Key = key, .Raster = raster, .Width = width, .Height = height,
                    .LastUse = _maskRasterClock})
                Dim total As Long = 0
                For Each entry In _maskRasterCache
                    total += entry.Raster.LongLength
                Next
                While _maskRasterCache.Count > 1 AndAlso total > PreviewScaledBudget(MaskRasterBudgetBytes)
                    Dim victim = _maskRasterCache(0)
                    For Each entry In _maskRasterCache
                        If entry.LastUse < victim.LastUse Then victim = entry
                    Next
                    total -= victim.Raster.LongLength
                    _maskRasterCache.Remove(victim)
                End While
            End SyncLock
            Return mask
        End Function

        ''' <summary>Der Schluessel einer Geometrie, die nichts tut. Gegen ihn wird verglichen, um die
        ''' sieben Stufen im Maskenbau zu ueberspringen.
        '''
        ''' Absichtlich aus <see cref="MaskGeometryKey"/> und einem frischen Rezept gebildet statt aus
        ''' einer Aufzaehlung neutraler Werte: so kann er gar nicht von dem abweichen, was die Kette
        ''' tatsaechlich liest. Kommt ein Feld hinzu, wandert es ueber MaskGeometryKey automatisch
        ''' auch hierher.
        '''
        ''' MIT DERSELBEN BEZUGSGROESSE wie die verglichene Geometrie. Sie steht im Schluessel, weil
        ''' an ihr haengt, wie weit Bildgroesse und Leinwand auf einer verkleinerten Quelle
        ''' mitschrumpfen; ohne Schritte bewirkt sie aber nichts. Ein fester Schluessel mit
        ''' Bezugsgroesse 0 hiesse deshalb: keine Geometrie ist je wieder neutral.</summary>
        Private Shared Function NeutralMaskGeometryKey(geometry As ImageAdjustments) As String
            Return MaskGeometryKey(BuildMaskGeometry(New ImageAdjustments With {
                .SourceWidthPixels = geometry.SourceWidthPixels, .SourceHeightPixels = geometry.SourceHeightPixels}))
        End Function

        ''' <summary>Fertige Alpha8-Maske direkt aus dem Alpha8-Raster, mit Deckkraft.
        '''
        ''' Bitgleich zum langen Weg: dort bekommen beim Aufblasen alle vier Kanaele denselben Wert,
        ''' gelesen wird am Ende nur der Alphakanal, und die Geometriestufen dazwischen sind in
        ''' diesem Fall die Identitaet. Es bleibt also genau dieselbe Rechnung auf demselben Byte.</summary>
        Private Shared Function BuildAlpha8FromAlphaMask(inputMask As SKBitmap, targetW As Integer, targetH As Integer,
                                                         opacity As Single) As SKBitmap
            Dim sourceStride = inputMask.RowBytes
            Dim sourceBuf = New Byte(sourceStride * inputMask.Height - 1) {}
            Marshal.Copy(inputMask.GetPixels(), sourceBuf, 0, sourceBuf.Length)

            Dim result = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim rStride = result.RowBytes
            Dim rBuf = New Byte(rStride * targetH - 1) {}
            ForEachRow(targetW, targetH,
                Sub(y As Integer)
                    Dim sRow = y * sourceStride, rRow = y * rStride
                    For x = 0 To targetW - 1
                        rBuf(rRow + x) = CByte(Math.Round(sourceBuf(sRow + x) * opacity))
                    Next
                End Sub)
            Marshal.Copy(rBuf, 0, result.GetPixels(), rBuf.Length)
            Return result
        End Function

        ''' <summary>Genau der Teil des Rezepts, den eine Maske auf ihrem Weg vom Quellraum in die
        ''' Ausgabe durchläuft. Ausgelagert, weil zwei Stellen ihn brauchen: das Rastern selbst und
        ''' der Schlüssel des Deckungs-Speichers (<see cref="GetAnnotationMaskCoverage"/>). Zwei
        ''' getrennte Feldlisten würden auseinanderlaufen, und der Speicher gäbe dann nach einem
        ''' Zuschnitt die alte Maske zurück.</summary>
        ' ImageWarp gehoert MIT hinein: ohne sie bliebe die Maske ungebogen liegen, waehrend das
        ' Bild sich verzieht - derselbe Weg wie bei der Perspektive.
        Private Shared Function BuildMaskGeometry(geometry As ImageAdjustments) As ImageAdjustments
            ' Die Bezugsgroesse gehoert dazu: an ihr misst die Kette, wie weit Bildgroesse und
            ' Leinwand auf einer verkleinerten Quelle mitschrumpfen (ImageProcessor.GeometrySteps).
            ' Ohne sie liefe die Maske mit den vollen Pixelzahlen und laege neben dem Bild.
            Return New ImageAdjustments With {
                .SourceWidthPixels = geometry.SourceWidthPixels, .SourceHeightPixels = geometry.SourceHeightPixels,
                .CropLeftPercent = geometry.CropLeftPercent, .CropTopPercent = geometry.CropTopPercent,
                .CropRightPercent = geometry.CropRightPercent, .CropBottomPercent = geometry.CropBottomPercent,
                .RotationDegrees = geometry.RotationDegrees,
                .FlipHorizontal = geometry.FlipHorizontal, .FlipVertical = geometry.FlipVertical,
                .StraightenDegrees = geometry.StraightenDegrees,
                .StraightenExpandCanvas = geometry.StraightenExpandCanvas,
                .StraightenAutoCrop = geometry.StraightenAutoCrop,
                .PerspectiveHorizontal = geometry.PerspectiveHorizontal,
                .PerspectiveVertical = geometry.PerspectiveVertical,
                .PerspectiveAspect = geometry.PerspectiveAspect,
                .PerspectiveScale = geometry.PerspectiveScale,
                .PerspectiveCorner0X = geometry.PerspectiveCorner0X, .PerspectiveCorner0Y = geometry.PerspectiveCorner0Y,
                .PerspectiveCorner1X = geometry.PerspectiveCorner1X, .PerspectiveCorner1Y = geometry.PerspectiveCorner1Y,
                .PerspectiveCorner2X = geometry.PerspectiveCorner2X, .PerspectiveCorner2Y = geometry.PerspectiveCorner2Y,
                .PerspectiveCorner3X = geometry.PerspectiveCorner3X, .PerspectiveCorner3Y = geometry.PerspectiveCorner3Y,
                .GeometryOperations = If(geometry.GeometryOperations, New List(Of GeometryOperation)()).
                    Where(Function(operation) operation IsNot Nothing).Select(Function(operation) operation.Clone()).ToList(),
                .ImageWarp = geometry.ImageWarp,
                .ResizeWidth = geometry.ResizeWidth, .ResizeHeight = geometry.ResizeHeight,
                .ResizeInterpolation = geometry.ResizeInterpolation,
                .CanvasWidth = geometry.CanvasWidth, .CanvasHeight = geometry.CanvasHeight,
                .CanvasAnchor = geometry.CanvasAnchor,
                .CanvasBackgroundColor = "#00000000"
            }
        End Function

        ''' <summary>Derselbe Ausschnitt des Rezepts als kurzer Schluessel - fuer den Deckungs-Speicher
        ''' in <see cref="GetAnnotationMaskCoverage"/>.
        '''
        ''' WER HIER ETWAS AENDERT, AENDERT ES AUCH IN <see cref="BuildMaskGeometry"/> - und
        ''' umgekehrt. Die Reihenfolge ist absichtlich dieselbe, damit sich beide Zeile fuer Zeile
        ''' vergleichen lassen. Ein zu schmaler Schluessel gibt nach einer Aenderung der Geometrie
        ''' die ALTE Deckung zurueck, und die Maske sitzt sichtbar neben dem Objekt.
        '''
        ''' Vorher stand hier JsonSerializer.Serialize(BuildMaskGeometry(...)): das baute bei JEDEM
        ''' Aufruf ein volles ImageAdjustments auf und schrieb dessen mehrere hundert Eigenschaften
        ''' in eine Zeichenkette - auch bei einem Treffer im Speicher, und beim Ziehen eines Objekts
        ''' mit Ebenenmaske je Region-Patch und Bild.
        '''
        ''' CanvasBackgroundColor steht nicht drin: BuildMaskGeometry setzt sie fest auf
        ''' durchsichtig, sie kann sich also gar nicht unterscheiden.</summary>
        ''' (FRIEND, weil der Editor denselben Schluessel fuer seinen "unveraendert"-Merker
        ''' braucht - siehe SelectionMaskStamp. EINE Feldliste fuer beide: eine zweite waere die
        ''' Liste, die beim naechsten neuen Geometriefeld vergessen wird.)
        Friend Shared Function MaskGeometryKey(geometry As ImageAdjustments) As String
            If geometry Is Nothing Then Return ""
            Return String.Join(":",
                KeyPart(geometry.CropLeftPercent), KeyPart(geometry.CropTopPercent),
                KeyPart(geometry.CropRightPercent), KeyPart(geometry.CropBottomPercent),
                KeyPart(geometry.RotationDegrees),
                KeyPart(geometry.FlipHorizontal), KeyPart(geometry.FlipVertical),
                KeyPart(geometry.StraightenDegrees),
                KeyPart(geometry.StraightenExpandCanvas),
                KeyPart(geometry.StraightenAutoCrop),
                KeyPart(geometry.PerspectiveHorizontal),
                KeyPart(geometry.PerspectiveVertical),
                KeyPart(geometry.PerspectiveAspect),
                KeyPart(geometry.PerspectiveScale),
                KeyPart(geometry.PerspectiveCorner0X), KeyPart(geometry.PerspectiveCorner0Y),
                KeyPart(geometry.PerspectiveCorner1X), KeyPart(geometry.PerspectiveCorner1Y),
                KeyPart(geometry.PerspectiveCorner2X), KeyPart(geometry.PerspectiveCorner2Y),
                KeyPart(geometry.PerspectiveCorner3X), KeyPart(geometry.PerspectiveCorner3Y),
                GeometryOperationsSignature(geometry.GeometryOperations),
                ImageWarpSignature(geometry.ImageWarp),
                KeyPart(geometry.ResizeWidth), KeyPart(geometry.ResizeHeight),
                KeyPart(geometry.ResizeInterpolation),
                KeyPart(geometry.CanvasWidth), KeyPart(geometry.CanvasHeight),
                KeyPart(geometry.CanvasAnchor),
                KeyPart(geometry.SourceWidthPixels), KeyPart(geometry.SourceHeightPixels))
        End Function

        ''' <summary>Die Schritte gehen ueber DENSELBEN Fingerabdruck in den Maskenschluessel wie in
        ''' den Bildschluessel. Eine zweite Feldliste hier war eine Feldliste zu viel: sie fuehrte die
        ''' drei Schalter der Groessenaenderung nicht mit, waehrend die Maske durch dieselbe
        ''' Geometriekette laeuft wie das Bild.</summary>
        Private Shared Function GeometryOperationsSignature(operations As List(Of GeometryOperation)) As String
            Return GeometryOperationsKey(operations)
        End Function

        ''' <summary>Trägt dieses Objekt eine eigene Deckung, muss also über eine Ebene gezeichnet
        ''' werden? Ebenenmaske oder Schnittmaske. Auch der Kompositor fragt hier: beides entsteht
        ''' beim KOMPONIEREN und steckt nicht in der Objekt-Bitmap.</summary>
        Friend Shared Function UsesLayerCoverage(annotation As ImageAnnotation) As Boolean
            Return annotation IsNot Nothing AndAlso
                   (Not String.IsNullOrEmpty(annotation.MaskId) OrElse annotation.ClipToLayerBelow)
        End Function

        ' Die Maske folgt ihrer Ebene WAEHREND EINES ZUGES
        '
        ' Eine Ebenenmaske liegt im Quellraum des Bildes. Ihre Daten wandern erst beim Loslassen mit
        ' (FinishDragMaskFollow im Editor). Bis dahin merkt sich die Ebene ihre Lage vom
        ' Zugbeginn (ImageAnnotation.MaskAnchor), und der Renderer bildet die Deckung von dort auf die
        ' aktuelle Lage ab: verschoben, skaliert, gedreht und gespiegelt wie die Ebene selbst.

        ''' <summary>Die Abbildung des Einheitsquadrats auf die gezeichnete Ebene, in derselben
        ''' Reihenfolge wie <c>DrawAnnotationOnCanvas</c>: ins Rechteck, dann um die Mitte
        ''' spiegeln, dann um die Mitte drehen.</summary>
        Private Shared Function AnnotationPlacementMatrix(rect As SKRect, rotationDegrees As Single,
                                                          flipHorizontal As Boolean, flipVertical As Boolean) As SKMatrix
            Dim toRect = SKMatrix.CreateTranslation(rect.Left, rect.Top).PreConcat(SKMatrix.CreateScale(rect.Width, rect.Height))
            Dim flip = SKMatrix.CreateScale(If(flipHorizontal, -1.0F, 1.0F), If(flipVertical, -1.0F, 1.0F), rect.MidX, rect.MidY)
            Dim rotation = SKMatrix.CreateRotationDegrees(rotationDegrees, rect.MidX, rect.MidY)
            Return rotation.PreConcat(flip).PreConcat(toRect)
        End Function

        ''' <summary>Die Bewegung eines Objekts von <paramref name="start"/> zu seiner jetzigen Lage im
        ''' QUELLRAUM: verschoben, skaliert, gedreht und gespiegelt in einem.</summary>
        Friend Shared Function PlacementChangeMatrix(start As AnnotationPlacement, current As ImageAnnotation) As SKMatrix
            If start Is Nothing OrElse current Is Nothing Then Return SKMatrix.Identity
            Dim before = AnnotationPlacementMatrix(SKRect.Create(start.XPixels, start.YPixels, start.WidthPixels, start.HeightPixels),
                                                   start.RotationDegrees, start.FlipHorizontal, start.FlipVertical)
            Dim after = AnnotationPlacementMatrix(SKRect.Create(current.XPixels, current.YPixels, current.WidthPixels, current.HeightPixels),
                                                  current.RotationDegrees, current.FlipHorizontal, current.FlipVertical)
            Dim inverse As SKMatrix
            If Not before.TryInvert(inverse) Then Return SKMatrix.Identity
            Return after.PreConcat(inverse)
        End Function

        ''' <summary>Die Abbildung "Maske von der Bezugslage auf die aktuelle Lage" für zwei schon
        ''' in den Zielraum gebrachte Fassungen derselben Ebene. False: nichts zu tun.</summary>
        Private Shared Function TryPlacementFollowMatrix(anchored As ImageAnnotation, current As ImageAnnotation,
                                                         width As Integer, height As Integer,
                                                         ByRef matrix As SKMatrix) As Boolean
            matrix = SKMatrix.Identity
            If anchored Is Nothing OrElse current Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return False
            Dim kind = If(current.Kind, "Text").Trim().ToLowerInvariant()
            Dim anchorRect = ComputeAnnotationRect(width, height, kind, anchored)
            Dim currentRect = ComputeAnnotationRect(width, height, kind, current)
            If anchorRect.Width <= 0 OrElse anchorRect.Height <= 0 Then Return False
            Dim anchorMatrix = AnnotationPlacementMatrix(anchorRect, anchored.RotationDegrees, anchored.FlipHorizontal, anchored.FlipVertical)
            Dim currentMatrix = AnnotationPlacementMatrix(currentRect, current.RotationDegrees, current.FlipHorizontal, current.FlipVertical)
            Dim inverse As SKMatrix
            If Not anchorMatrix.TryInvert(inverse) Then Return False
            matrix = currentMatrix.PreConcat(inverse)
            Return Not matrix.IsIdentity
        End Function

        ''' <summary>Die Abbildung im AUSGABERAUM des Renderers, also nach der Geometrie. Beide
        ''' Lagen gehen durch <see cref="TransformAnnotationForGeometry"/>, denselben Weg wie das
        ''' gezeichnete Objekt.</summary>
        Friend Shared Function TryMaskFollowMatrix(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                   outputWidth As Integer, outputHeight As Integer,
                                                   ByRef matrix As SKMatrix) As Boolean
            matrix = SKMatrix.Identity
            If annotation Is Nothing OrElse annotation.MaskAnchor Is Nothing OrElse annotation.MaskAnchor.Matches(annotation) Then Return False
            Dim anchored = annotation.Clone()
            annotation.MaskAnchor.ApplyTo(anchored)
            Dim current = TransformAnnotationForGeometry(annotation, adj, outputWidth, outputHeight)
            Dim anchoredOut = TransformAnnotationForGeometry(anchored, adj, outputWidth, outputHeight)
            Return TryPlacementFollowMatrix(anchoredOut, current, outputWidth, outputHeight, matrix)
        End Function

        ''' <summary>Dasselbe für die Maske einer GRUPPE: ihre Bewegung im Quellraum, umgerechnet in den
        ''' Ausgaberaum über dieselbe Abbildung, die ihre Objekte nehmen.</summary>
        Friend Shared Function TryGroupMaskFollowMatrix(group As AnnotationGroup, adj As ImageAdjustments,
                                                        outputWidth As Integer, outputHeight As Integer,
                                                        ByRef matrix As SKMatrix) As Boolean
            matrix = SKMatrix.Identity
            If group Is Nothing OrElse Not group.MaskFollow.HasValue OrElse group.MaskFollow.Value.IsIdentity Then Return False
            matrix = group.MaskFollow.Value
            Dim mapping As AnnotationMapping = Nothing
            If TryAnnotationOutputMapping(adj, outputWidth, outputHeight, mapping) Then
                Dim toOutput = New SKMatrix(CSng(mapping.M11), CSng(mapping.M12), CSng(mapping.TX),
                                            CSng(mapping.M21), CSng(mapping.M22), CSng(mapping.TY), 0, 0, 1)
                Dim toSource As SKMatrix
                If Not toOutput.TryInvert(toSource) Then Return False
                matrix = toOutput.PreConcat(matrix).PreConcat(toSource)
            End If
            Return True
        End Function

        ''' <summary>Eine Deckung (ein Byte je Bildpunkt) durch die Abbildung schicken. Am Rand wird
        ''' der Randwert fortgesetzt: was vom Objekt vorher außerhalb des Bildes lag, hatte keine
        ''' gespeicherte Deckung, und der nächste bekannte Wert ist die ehrlichste Schätzung - bei
        ''' einer umgekehrten Maske die volle Deckung statt eines Lochs.</summary>
        Private Shared Function TransformCoverage(coverage As Byte(), width As Integer, height As Integer, matrix As SKMatrix) As Byte()
            Using source = New SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul)
                Dim sourceStride = source.RowBytes
                For y = 0 To height - 1
                    Marshal.Copy(coverage, y * width, IntPtr.Add(source.GetPixels(), y * sourceStride), width)
                Next
                Using image = SKImage.FromBitmap(source)
                    Using target = New SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul)
                        Using canvas = New SKCanvas(target)
                            canvas.Clear(SKColors.Transparent)
                            Using shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                                                          New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), matrix)
                                Using paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                    canvas.DrawRect(0, 0, width, height, paint)
                                End Using
                            End Using
                        End Using
                        Dim result = New Byte(width * height - 1) {}
                        Dim targetStride = target.RowBytes
                        For y = 0 To height - 1
                            Marshal.Copy(IntPtr.Add(target.GetPixels(), y * targetStride), result, y * width, width)
                        Next
                        Return result
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Die Deckung einer Objektmaske, übertragen auf die aktuelle Lage der Ebene. Im
        ''' selben Zwischenspeicher wie die feste Deckung, mit der Abbildung im Schlüssel: beim Ziehen
        ''' rechnet jeder Region-Patch dieselbe Lage an, und die Übertragung kostet bei großen
        ''' Bildern mehrere Millisekunden.</summary>
        Private Shared Function GetFollowedMaskCoverage(maskData As ImageMask, geometry As ImageAdjustments,
                                                        targetW As Integer, targetH As Integer, matrix As SKMatrix) As Byte()
            Dim full = GetAnnotationMaskCoverage(maskData, geometry, targetW, targetH)
            If full Is Nothing Then Return Nothing
            Dim values = matrix.Values
            Dim key = String.Join("|", "follow", MaskFingerprint(maskData), MaskGeometryKey(geometry), targetW, targetH,
                                  String.Join(",", values.Select(Function(v) v.ToString("R", Globalization.CultureInfo.InvariantCulture))))
            SyncLock _maskCoverageLock
                For Each entry In _maskCoverageCache
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) Then
                        _maskCoverageClock += 1
                        entry.LastUse = _maskCoverageClock
                        Return entry.Coverage
                    End If
                Next
            End SyncLock

            Dim followed = TransformCoverage(full, targetW, targetH, matrix)

            SyncLock _maskCoverageLock
                _maskCoverageClock += 1
                _maskCoverageCache.Add(New MaskCoverageEntry With {.Key = key, .Coverage = followed, .LastUse = _maskCoverageClock})
                Dim total As Long = 0
                For Each entry In _maskCoverageCache
                    total += entry.Coverage.LongLength
                Next
                While _maskCoverageCache.Count > 1 AndAlso total > PreviewScaledBudget(MaskCoverageBudgetBytes)
                    Dim victim = _maskCoverageCache(0)
                    For Each entry In _maskCoverageCache
                        If entry.LastUse < victim.LastUse Then victim = entry
                    Next
                    total -= victim.Coverage.LongLength
                    _maskCoverageCache.Remove(victim)
                End While
            End SyncLock
            Return followed
        End Function


        ''' <summary>Pipeline-Eingangsmaße, mit denen das Rastern einer Maske genau in der
        ''' angeforderten Ausgabegröße landet.
        '''
        ''' <see cref="BuildPersistentMaskForOutput"/> rastert die Maske zuerst in der EINGANGSgröße
        ''' der Geometriekette und schickt sie danach durch dieselbe Kette wie das Bild. Den
        ''' Korrekturebenen reicht die echte Eingangsgröße durch; beim Zeichnen der Objekte ist sie
        ''' nicht zur Hand, wohl aber die Ausgabegröße. Also wird zurückgerechnet: die Kette auf die
        ''' vollen Quellmaße der Maske angewendet ergibt die volle Ausgabe, deren Verhältnis zur
        ''' angeforderten Ausgabe ist der gesuchte Maßstab. Einen Rest fängt die Nachskalierung am
        ''' Ende von BuildPersistentMaskForOutput auf.</summary>
        Private Shared Function MaskPipelineInputSize(maskData As ImageMask, geometry As ImageAdjustments,
                                                      targetW As Integer, targetH As Integer) As SKSizeI
            Dim sw = maskData.SourceWidthPixels, sh = maskData.SourceHeightPixels
            If sw <= 0 OrElse sh <= 0 Then Return New SKSizeI(0, 0)
            Dim full = ComputeGeometryOutputSize(sw, sh, geometry)
            If full.Width <= 0 OrElse full.Height <= 0 Then Return New SKSizeI(sw, sh)
            Dim scale = Math.Min(targetW / CDbl(full.Width), targetH / CDbl(full.Height))
            If Double.IsNaN(scale) OrElse scale <= 0.0 OrElse scale >= 1.0 Then Return New SKSizeI(sw, sh)
            Return New SKSizeI(Math.Max(1, CInt(Math.Round(sw * scale))),
                               Math.Max(1, CInt(Math.Round(sh * scale))))
        End Function

        Private Class MaskCoverageEntry
            Public Property Key As String
            Public Property Coverage As Byte()
            Public Property LastUse As Long
        End Class

        ' Gemerkte Deckungsraster von OBJEKT-Ebenenmasken, in Ausgabegröße. Ohne das Merken baute der
        ' Region-Patch-Weg beim Ziehen für JEDEN Patch eine Maske über das ganze Bild auf - der Patch
        ' ist ein paar hundert Pixel groß, die Maske wäre das Vielfache davon. Der Schlüssel trägt
        ' Maskeninhalt, Geometrie und Zielmaße; ändert sich eines, entsteht ein neuer Eintrag.
        Private Shared ReadOnly _maskCoverageCache As New List(Of MaskCoverageEntry)()
        Private Shared ReadOnly _maskCoverageLock As New Object()
        Private Shared _maskCoverageClock As Long = 0
        Private Const MaskCoverageBudgetBytes As Long = 48L * 1024L * 1024L

        ''' <summary>Die Deckung der Ebenenmaske eines Objekts im Raster <paramref name="targetW"/>
        ''' mal <paramref name="targetH"/>, DIESELBE, mit der der Renderer das Objekt zeichnet: ein
        ''' Byte je Pixel, Zeilenlänge = <paramref name="targetW"/>. Für die Auswahlgrenze im
        ''' Editor: was die Ebenenmaske verbirgt, gehört nicht zur Ebene.
        ''' Das Feld gehört dem Zwischenspeicher und wird geteilt: NUR LESEN.</summary>
        Public Shared Function AnnotationLayerMaskCoverage(maskData As ImageMask, geometry As ImageAdjustments,
                                                           targetW As Integer, targetH As Integer) As Byte()
            Return GetAnnotationMaskCoverage(maskData, geometry, targetW, targetH)
        End Function

        Private Shared Function GetAnnotationMaskCoverage(maskData As ImageMask, geometry As ImageAdjustments,
                                                          targetW As Integer, targetH As Integer) As Byte()
            If maskData Is Nothing OrElse geometry Is Nothing OrElse targetW <= 0 OrElse targetH <= 0 Then Return Nothing
            Dim key = String.Join("|", MaskFingerprint(maskData),
                                  MaskGeometryKey(geometry),
                                  targetW, targetH)
            SyncLock _maskCoverageLock
                For Each entry In _maskCoverageCache
                    If String.Equals(entry.Key, key, StringComparison.Ordinal) Then
                        _maskCoverageClock += 1
                        entry.LastUse = _maskCoverageClock
                        ' Ein LEERES Feld ist der gemerkte Fall "diese Maske liefert nichts" - siehe
                        ' unten. Eine echte Deckung hat immer targetW mal targetH Bytes.
                        Return If(entry.Coverage.Length = 0, Nothing, entry.Coverage)
                    End If
                Next
            End SyncLock

            Dim input = MaskPipelineInputSize(maskData, geometry, targetW, targetH)
            If input.Width <= 0 OrElse input.Height <= 0 Then Return Nothing
            Dim coverage As Byte() = Nothing
            Using mask = BuildPersistentMaskForOutput(maskData, geometry, input.Width, input.Height,
                                                      targetW, targetH, 1.0F)
                ' Eine fehlende oder beschädigte Maske wirkt NICHT - und darf niemals dazu führen,
                ' dass das Objekt ganz verschwindet. Nothing heißt hier "volle Deckung".
                If mask IsNot Nothing Then
                    coverage = New Byte(targetW * targetH - 1) {}
                    Dim stride = mask.RowBytes
                    Dim raw = New Byte(stride * targetH - 1) {}
                    Marshal.Copy(mask.GetPixels(), raw, 0, raw.Length)
                    For y = 0 To targetH - 1
                        Array.Copy(raw, y * stride, coverage, y * targetW, targetW)
                    Next
                End If
            End Using

            SyncLock _maskCoverageLock
                _maskCoverageClock += 1
                ' AUCH DAS NICHTS WIRD GEMERKT. Ohne diesen Eintrag baute eine dauerhaft defekte
                ' Objektmaske beim Ziehen für JEDEN Region-Patch die volle Maske neu auf - der
                ' teuerste Weg für das Ergebnis "wirkt gar nicht".
                _maskCoverageCache.Add(New MaskCoverageEntry With {
                    .Key = key, .Coverage = If(coverage, Array.Empty(Of Byte)()), .LastUse = _maskCoverageClock})
                Dim total As Long = 0
                For Each entry In _maskCoverageCache
                    total += entry.Coverage.LongLength
                Next
                While _maskCoverageCache.Count > 1 AndAlso total > PreviewScaledBudget(MaskCoverageBudgetBytes)
                    Dim victim = _maskCoverageCache(0)
                    For Each entry In _maskCoverageCache
                        If entry.LastUse < victim.LastUse Then victim = entry
                    Next
                    total -= victim.Coverage.LongLength
                    _maskCoverageCache.Remove(victim)
                End While
            End SyncLock
            Return coverage
        End Function

        ''' <summary>Die Bildpunkte eines Rasters, aber nur wenn es die erwarteten Masse hat.
        ''' Sonst Nothing - der Aufrufer behandelt das wie ein fehlendes Raster.</summary>
        Private Shared Function PixelsOfSize(raster As AlphaRaster, width As Integer, height As Integer) As Byte()
            If raster Is Nothing OrElse raster.Width <> width OrElse raster.Height <> height Then Return Nothing
            Return raster.Pixels
        End Function

        ''' <summary>EINE Stelle, an der ein Maskenpinsel-Strich sein Ziel kennt. Die drei Fälle -
        ''' gemalte Maske, Verlauf mit Pinselkorrektur, kein Ziel - standen vorher als If-Zweige im
        ''' EditorViewModel verstreut, und genau dort ist derselbe Fehler dreimal passiert (Commit,
        ''' Abbruch und Live-Vorschau riefen den Auswahl-Weg, obwohl das Ziel ein Verlauf war).
        '''
        ''' Hier unten statt im ViewModel, weil das ViewModel headless nicht instanziierbar ist (sein
        ''' einziger Konstruktor verlangt das MainWindowViewModel) - alle Prüfungen dort können nur
        ''' Quelltext abgleichen. In der Engine sind es echte Verhaltensprüfungen.
        '''
        ''' <paramref name="strich"/> ist der Strich als Quellraum-Maske, wie ihn
        ''' CreateSourceMaskFromSelection liefert.
        '''
        ''' <paramref name="mode"/> ist der Verknuepfungsmodus der Modusreihe des Masken-Panels
        ''' ("Add", "Subtract", "Intersect"). Leer heisst: aus <paramref name="subtract"/> ableiten -
        ''' so bleiben die vorhandenen Aufrufe mit dem blossen Schalter unveraendert richtig.
        '''
        ''' STAND: die Anwendung ruft das bisher NUR fuer Verlaufsmasken. Striche auf eine gemalte
        ''' Ebenen-Maske laufen weiterhin ueber die Auswahl (ApplySelectionCandidate ->
        ''' WriteSelectionMaskBackToLayer), weil deren Raster zugleich die Quelle des roten Overlays
        ''' ist. MergePaintedMaskStroke ist der vorbereitete Weg dorthin und wird heute nur von der
        ''' Diagnose gefahren - siehe OFFENE_PUNKTE.md.</summary>
        Public Shared Function ApplyMaskBrushStroke(target As ImageMask, stroke As ImageMask,
                                                    subtract As Boolean,
                                                    Optional mode As String = "") As Boolean
            If target Is Nothing OrElse stroke Is Nothing Then Return False
            Dim effective = NormalizeMaskStrokeMode(mode, subtract)
            If target.IsGradient Then
                ' Ein Schnittpinsel wird nicht in die beiden Korrekturraster des Verlaufs gelegt:
                ' diese können nur lokal hinzufuegen oder wegnehmen. Als eigener Bestandteil nach
                ' dem Verlauf bedeutet er dagegen exakt Minimum(Verlauf, Strich), ohne den Verlauf
                ' zu backen. Das ViewModel macht den neuen Bestandteil zum bedienten; weitere
                ' Striche laufen dann ueber ApplyMaskBrushStrokeToComponent in dieses Raster
                ' (Schneiden mit Minimum, Hinzufuegen mit Maximum, Abziehen zieht ab) und nicht
                ' hierher.
                If String.Equals(effective, "Intersect", StringComparison.Ordinal) Then
                    Dim intersection = stroke.PrimaryAsComponent()
                    If intersection Is Nothing OrElse Not intersection.HasPixelData Then Return False
                    intersection.Mode = "Intersect"
                    target.AddComponent(intersection)
                    Return True
                End If
                Return MergeGradientBrushCorrection(target, stroke, String.Equals(effective, "Subtract", StringComparison.Ordinal))
            End If
            Return MergePaintedMaskStroke(target, stroke, String.Equals(effective, "Subtract", StringComparison.Ordinal), effective)
        End Function

        ''' <summary>Ein Pinselstrich in GENAU EINEN Bestandteil.
        '''
        ''' Der Bestandteil wird dafuer kurz als eigenstaendige Maske verpackt und danach
        ''' zurueckgelesen - dieselbe Rechnung wie am ersten Bestandteil, nur mit den Feldern des
        ''' angefassten. Ohne das landete jeder Strich in Bestandteil eins: bei einer Maske aus
        ''' Verlauf plus Pinsel also in der Pinselkorrektur des Verlaufs, und ein Strich in einem
        ''' Bereich, den ein SPAETERER Bestandteil deckt, aenderte die Summe dort gar nicht - er
        ''' wurde von diesem ueberschrieben.
        '''
        ''' Die Quellmasse gehoeren der MASKE, nicht dem Bestandteil: alle teilen denselben
        ''' Quellraum. Der MODUS des Bestandteils (hinzufuegen, abziehen, schneiden) gehoert
        ''' ebenfalls ihm und darf vom Strich nicht ueberschrieben werden - der Strich sagt nur,
        ''' wie er MIT DIESEM Bestandteil verrechnet wird.
        '''
        ''' Die Zuordnung Stelle zu Feldern ist dieselbe wie beim Zurueckschreiben eines Bestandteils
        ''' im ViewModel: Stelle 0 sind die Maskenfelder, alles weitere steht in
        ''' <see cref="ImageMask.ExtraComponents"/>.</summary>
        Public Shared Function ApplyMaskBrushStrokeToComponent(mask As ImageMask, componentIndex As Integer,
                                                              stroke As ImageMask, subtract As Boolean,
                                                              Optional mode As String = "") As Boolean
            If mask Is Nothing OrElse stroke Is Nothing Then Return False
            Dim components = mask.GetComponents()
            If componentIndex < 0 OrElse componentIndex >= components.Count Then Return False
            ' Der erste Bestandteil LIEGT in den Maskenfeldern - dort braucht es keinen Umweg.
            If componentIndex = 0 Then Return ApplyMaskBrushStroke(mask, stroke, subtract, mode)
            If mask.ExtraComponents Is Nothing OrElse componentIndex - 1 >= mask.ExtraComponents.Count Then Return False

            Dim wrapper As New ImageMask With {
                .SourceWidthPixels = mask.SourceWidthPixels,
                .SourceHeightPixels = mask.SourceHeightPixels
            }
            wrapper.SetPrimaryFromComponent(components(componentIndex))
            If Not ApplyMaskBrushStroke(wrapper, stroke, subtract, mode) Then Return False
            Dim updated = wrapper.PrimaryAsComponent()
            updated.Mode = components(componentIndex).Mode
            mask.ExtraComponents(componentIndex - 1) = updated
            Return True
        End Function

        ''' <summary>Der wirksame Verknuepfungsmodus eines Pinselstrichs. Ein leerer oder
        ''' unbekannter Modus faellt auf den Schalter zurueck; "New" ist hier kein eigener Fall,
        ''' der erste Strich auf eine leere Maske setzt sie ohnehin.</summary>
        Private Shared Function NormalizeMaskStrokeMode(mode As String, subtract As Boolean) As String
            If String.Equals(mode, "Intersect", StringComparison.OrdinalIgnoreCase) Then Return "Intersect"
            If String.Equals(mode, "Subtract", StringComparison.OrdinalIgnoreCase) Then Return "Subtract"
            If String.Equals(mode, "Add", StringComparison.OrdinalIgnoreCase) Then Return "Add"
            Return If(subtract, "Subtract", "Add")
        End Function

        ''' <summary>Strich in eine GEMALTE Maske einrechnen: hinzufügen nimmt das Maximum, abziehen
        ''' zieht ab, schneiden nimmt das Minimum. Das Rechteck wächst beim Hinzufügen mit; beim
        ''' Abziehen bleibt es stehen, statt es teuer neu zu vermessen - ein zu großes Rechteck mit
        ''' Nullen kostet nur etwas Speicher, ein zu kleines würde Maskenteile abschneiden. Beim
        ''' SCHNEIDEN schrumpft es auf die Ueberschneidung: alles ausserhalb ist danach leer.
        '''
        ''' <paramref name="mode"/> ist der Verknuepfungsmodus; leer heisst "aus subtract ableiten".</summary>
        Public Shared Function MergePaintedMaskStroke(mask As ImageMask, stroke As ImageMask,
                                                      subtract As Boolean,
                                                      Optional mode As String = "") As Boolean
            If mask Is Nothing OrElse stroke Is Nothing OrElse mask.IsGradient Then Return False
            If stroke.Right <= stroke.Left OrElse stroke.Bottom <= stroke.Top Then Return False
            Dim effective = NormalizeMaskStrokeMode(mode, subtract)
            Dim isIntersect = String.Equals(effective, "Intersect", StringComparison.Ordinal)
            subtract = String.Equals(effective, "Subtract", StringComparison.Ordinal)
            Dim sWidth = stroke.Right - stroke.Left, sHeight = stroke.Bottom - stroke.Top
            ' BEIDE Seiten kommen als Raster herein und gehen als Raster hinaus. Frueher wurde je
            ' Strich die ganze Maske entpackt, verrechnet und wieder gepackt - bei einer bildgrossen
            ' Maske ein halbe Sekunde, fuer einen Strich von wenigen Bildpunkten.
            Dim strokeRaster = stroke.Raster
            If strokeRaster Is Nothing OrElse strokeRaster.Width <> sWidth OrElse strokeRaster.Height <> sHeight Then Return False
            Dim strokeBuffer = strokeRaster.Pixels

            Dim oldWidth = mask.Right - mask.Left, oldHeight = mask.Bottom - mask.Top
            Dim oldBuffer As Byte() = Nothing
            If oldWidth > 0 AndAlso oldHeight > 0 Then
                Dim oldRaster = mask.Raster
                If oldRaster IsNot Nothing AndAlso oldRaster.Width = oldWidth AndAlso oldRaster.Height = oldHeight Then
                    oldBuffer = oldRaster.Pixels
                End If
            End If

            ' Ohne bisherige Maske ist ein ABZIEHEN gegenstandslos - sonst entstünde aus dem ersten
            ' Radiergummi-Strich eine leere Maske, die als "es gibt eine Maske" gilt. Fuer das
            ' SCHNEIDEN gilt dasselbe: der Schnitt mit nichts ist nichts.
            If oldBuffer Is Nothing Then
                If subtract OrElse isIntersect Then Return False
                mask.SourceWidthPixels = stroke.SourceWidthPixels
                mask.SourceHeightPixels = stroke.SourceHeightPixels
                mask.Left = stroke.Left : mask.Top = stroke.Top
                mask.Right = stroke.Right : mask.Bottom = stroke.Bottom
                mask.CopyPixelDataFrom(stroke)
                Return True
            End If

            ' SCHNEIDEN steht fuer sich: das Ergebnis ist die Ueberschneidung beider Rechtecke, und
            ' je Pixel das MINIMUM. Ueber den gemeinsamen Weg unten ginge es nicht - der kopiert die
            ' alte Maske mit einem nicht-negativen Versatz in den neuen Puffer, und beim Schneiden
            ' liegt das neue Rechteck INNERHALB des alten.
            If isIntersect Then
                Dim clipLeft = Math.Max(mask.Left, stroke.Left)
                Dim clipTop = Math.Max(mask.Top, stroke.Top)
                Dim clipRight = Math.Min(mask.Right, stroke.Right)
                Dim clipBottom = Math.Min(mask.Bottom, stroke.Bottom)
                Dim clipWidth = clipRight - clipLeft, clipHeight = clipBottom - clipTop
                If clipWidth > 0 AndAlso clipHeight > 0 Then
                    Dim clipped = New Byte(clipWidth * clipHeight - 1) {}
                    For y = 0 To clipHeight - 1
                        Dim maskRow = (y + clipTop - mask.Top) * oldWidth + (clipLeft - mask.Left)
                        Dim strokeRow = (y + clipTop - stroke.Top) * sWidth + (clipLeft - stroke.Left)
                        Dim targetRow = y * clipWidth
                        For x = 0 To clipWidth - 1
                            clipped(targetRow + x) = Math.Min(oldBuffer(maskRow + x), strokeBuffer(strokeRow + x))
                        Next
                    Next
                    Dim clippedRaster = New AlphaRaster(clipWidth, clipHeight, clipped)
                    If clippedRaster.HasCoverage() Then
                        mask.Left = clipLeft : mask.Top = clipTop
                        mask.Right = clipRight : mask.Bottom = clipBottom
                        mask.Raster = clippedRaster
                        Return True
                    End If
                End If
                ' Keine Ueberschneidung oder nichts uebrig: die Maske ist leer, nicht unveraendert.
                mask.PngBase64 = ""
                mask.Left = 0 : mask.Top = 0 : mask.Right = 0 : mask.Bottom = 0
                Return True
            End If

            Dim left = If(subtract, mask.Left, Math.Min(mask.Left, stroke.Left))
            Dim top = If(subtract, mask.Top, Math.Min(mask.Top, stroke.Top))
            Dim right = If(subtract, mask.Right, Math.Max(mask.Right, stroke.Right))
            Dim bottom = If(subtract, mask.Bottom, Math.Max(mask.Bottom, stroke.Bottom))
            Dim width = right - left, height = bottom - top
            If width <= 0 OrElse height <= 0 Then Return False

            Dim target = New Byte(width * height - 1) {}
            Dim dx0 = mask.Left - left, dy0 = mask.Top - top
            For y = 0 To oldHeight - 1
                Buffer.BlockCopy(oldBuffer, y * oldWidth, target, (y + dy0) * width + dx0, oldWidth)
            Next

            Dim sx0 = stroke.Left - left, sy0 = stroke.Top - top
            For y = 0 To sHeight - 1
                Dim zy = y + sy0
                If zy < 0 OrElse zy >= height Then Continue For
                Dim sRow = y * sWidth, zRow = zy * width
                For x = 0 To sWidth - 1
                    Dim zx = x + sx0
                    If zx < 0 OrElse zx >= width Then Continue For
                    Dim v = strokeBuffer(sRow + x)
                    If v = 0 Then Continue For
                    Dim i = zRow + zx
                    If subtract Then
                        target(i) = CByte(Math.Max(0, CInt(target(i)) - CInt(v)))
                    ElseIf v > target(i) Then
                        target(i) = v
                    End If
                Next
            Next

            Dim merged = New AlphaRaster(width, height, target)
            If Not merged.HasCoverage() Then
                ' Alles weggeradiert: die Maske ist leer, nicht "unverändert".
                mask.PngBase64 = ""
                mask.Left = 0 : mask.Top = 0 : mask.Right = 0 : mask.Bottom = 0
                Return True
            End If
            mask.Left = left : mask.Top = top : mask.Right = right : mask.Bottom = bottom
            mask.Raster = merged
            Return True
        End Function

        ''' <summary>Verrechnet einen Pinselstrich (als Quellraum-Maske, wie ihn
        ''' CreateSourceMaskFromSelection liefert) in die Pinselkorrektur eines VERLAUFS.
        '''
        ''' <paramref name="abziehen"/> steuert, in welches der beiden Raster der Strich geht. Beide
        ''' werden mit MAXIMUM verrechnet, nicht addiert: zweimal ueber dieselbe Stelle zu streichen
        ''' soll sie nicht "doppelt" wegnehmen (das gaebe sichtbare Stufen an Ueberlappungen), sondern
        ''' dasselbe Ergebnis liefern wie einmal. Ein Strich in die eine Richtung LOESCHT ausserdem
        ''' die Gegenrichtung an denselben Stellen - sonst liesse sich ein versehentliches Abziehen
        ''' nie wieder zurueckholen, weil beide Raster gegeneinander stehen blieben.
        '''
        ''' Gerechnet wird nur auf der VEREINIGUNG der bemalten Rechtecke, nicht auf dem ganzen Bild:
        ''' bei 50 MP waeren das sonst zwei Puffer von je 50 MB pro Strich.</summary>
        Public Shared Function MergeGradientBrushCorrection(mask As ImageMask, stroke As ImageMask,
                                                            subtract As Boolean) As Boolean
            If mask Is Nothing OrElse stroke Is Nothing OrElse Not mask.IsGradient Then Return False
            If stroke.Right <= stroke.Left OrElse stroke.Bottom <= stroke.Top Then Return False
            Dim sWidth = stroke.Right - stroke.Left, sHeight = stroke.Bottom - stroke.Top
            Dim strokeBuffer = PixelsOfSize(stroke.Raster, sWidth, sHeight)
            If strokeBuffer Is Nothing Then Return False

            Dim oldWidth = mask.BrushRight - mask.BrushLeft, oldHeight = mask.BrushBottom - mask.BrushTop
            Dim altHinzu As Byte() = Nothing, altWeg As Byte() = Nothing
            If mask.HasBrushCorrection Then
                altHinzu = PixelsOfSize(mask.BrushAddRaster, oldWidth, oldHeight)
                altWeg = PixelsOfSize(mask.BrushSubtractRaster, oldWidth, oldHeight)
            End If
            Dim hasOld = altHinzu IsNot Nothing OrElse altWeg IsNot Nothing

            Dim left = If(hasOld, Math.Min(mask.BrushLeft, stroke.Left), stroke.Left)
            Dim top = If(hasOld, Math.Min(mask.BrushTop, stroke.Top), stroke.Top)
            Dim right = If(hasOld, Math.Max(mask.BrushRight, stroke.Right), stroke.Right)
            Dim bottom = If(hasOld, Math.Max(mask.BrushBottom, stroke.Bottom), stroke.Bottom)
            Dim width = right - left, height = bottom - top
            If width <= 0 OrElse height <= 0 Then Return False

            Dim hinzu = New Byte(width * height - 1) {}
            Dim weg = New Byte(width * height - 1) {}
            If hasOld Then
                Dim dx = mask.BrushLeft - left, dy = mask.BrushTop - top
                For y = 0 To oldHeight - 1
                    If altHinzu IsNot Nothing Then Buffer.BlockCopy(altHinzu, y * oldWidth, hinzu, (y + dy) * width + dx, oldWidth)
                    If altWeg IsNot Nothing Then Buffer.BlockCopy(altWeg, y * oldWidth, weg, (y + dy) * width + dx, oldWidth)
                Next
            End If

            Dim targetTo = If(subtract, weg, hinzu)
            Dim gegen = If(subtract, hinzu, weg)
            Dim sx0 = stroke.Left - left, sy0 = stroke.Top - top
            For y = 0 To sHeight - 1
                Dim sRow = y * sWidth, zRow = (y + sy0) * width + sx0
                For x = 0 To sWidth - 1
                    Dim v = strokeBuffer(sRow + x)
                    If v = 0 Then Continue For
                    Dim i = zRow + x
                    If v > targetTo(i) Then targetTo(i) = v
                    ' Gegenrichtung an dieser Stelle zuruecknehmen (siehe Zusammenfassung).
                    Dim remainder = CInt(gegen(i)) - CInt(v)
                    gegen(i) = CByte(Math.Max(0, remainder))
                Next
            Next

            mask.BrushLeft = left
            mask.BrushTop = top
            mask.BrushRight = right
            mask.BrushBottom = bottom
            ' Ein Raster ohne jede Deckung ist KEINE Korrektur - sonst zaehlte ein leeres Paar
            ' weiter als "diese Maske traegt eine Pinselkorrektur".
            Dim addRaster = New AlphaRaster(width, height, hinzu)
            Dim subtractRaster = New AlphaRaster(width, height, weg)
            mask.BrushAddRaster = If(addRaster.HasCoverage(), addRaster, Nothing)
            mask.BrushSubtractRaster = If(subtractRaster.HasCoverage(), subtractRaster, Nothing)
            If Not mask.HasBrushCorrectionData Then
                mask.BrushLeft = 0 : mask.BrushTop = 0 : mask.BrushRight = 0 : mask.BrushBottom = 0
            End If
            Return True
        End Function

        ''' <summary>Friert die momentan aktive Auswahl (Anzeigeraum) als persistente Maske im
        ''' Quellraum ein.</summary>
        ''' <paramref name="displayBounds"/>: wenn gesetzt, wird NUR der Quellbereich abgetastet, der
        ''' auf dieses Anzeige-Rechteck abbilden kann - fuer einen Pinselstempel ist das ein Fleck
        ''' statt des ganzen Bildes. Gemessen kostete der volle Durchlauf bei 20 MP 2,3 Sekunden JE
        ''' STRICH; mit Grenze ist er vernachlaessigbar. Ohne den Parameter bleibt alles wie bisher.
        Public Shared Function CreateSourceMaskFromSelection(adj As ImageAdjustments,
                                                             Optional name As String = "Auswahlmaske",
                                                             Optional displayBounds As SKRectI? = Nothing,
                                                             Optional progress As IProgress(Of Double) = Nothing) As ImageMask
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return Nothing
            Dim displaySize = ComputeGeometryOutputSize(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            Dim sourceW = adj.SourceWidthPixels, sourceH = adj.SourceHeightPixels
            ' Der haeufigste Editorfall: die Auswahl stammt schon aus genau diesem Bildraum. Ihr
            ' Raster IST dann bereits das dauerhafte Maskenformat und braucht die Rueckprojektion
            ' ueber jeden Bildpunkt nicht. Gespart wird dabei vor allem das NEU SCHREIBEN des PNG -
            ' der teure Teil; gelesen wird es weiterhin, denn nur so bleiben leere Auswahl und
            ' enges Rechteck genauso behandelt wie auf dem langen Weg.
            Dim reuseHandled = False
            Dim reused = TryReuseSelectionMaskAsSourceMask(adj, name, reuseHandled)
            If reuseHandled Then Return reused
            Try
                ' Ohne Raster ist die Auswahl eine reine Geometrie (Rechteck) - dann sagen die
                ' Prozentfelder weiter unten, was drin liegt.
                Dim selectionRaster = If(adj.HasSelectionMaskData, adj.SelectionMaskRaster, Nothing)
                If adj.HasSelectionMaskData AndAlso selectionRaster Is Nothing Then Return Nothing
                Dim dStride = If(selectionRaster Is Nothing, 0, selectionRaster.Width)
                Dim dBuf As Byte() = If(selectionRaster Is Nothing, Nothing, selectionRaster.Pixels)
                Dim full = New Byte(sourceW * sourceH - 1) {}
                Dim left = sourceW, top = sourceH, right = 0, bottom = 0
                ' Abtastgrenzen: den RAND des Anzeige-Rechtecks in Schritten in den Quellraum
                ' zuruecklegen und die Huelle der Treffer nehmen. Frueher reichten die vier Ecken,
                ' kommentiert mit "die Abbildung ist affin" - das Knotenraster ist aber keine:
                ' das Urbild eines Rechtecks kann ausserhalb der Eckenhuelle liegen, und eine
                ' gewoelbte Auswahl wurde beim Einfrieren an den gewoelbten Stellen abgeschnitten.
                ' Ohne Verzerrung liegen die Extreme weiter auf den Ecken, dann aendert die
                ' Randabtastung nichts. Ein paar Pixel Rand fangen Rundung ab.
                Dim vonY = 0, bisY = sourceH - 1, vonX = 0, bisX = sourceW - 1
                If displayBounds.HasValue Then
                    Dim db = displayBounds.Value
                    Dim minSx = Double.MaxValue, minSy = Double.MaxValue
                    Dim maxSx = Double.MinValue, maxSy = Double.MinValue
                    Dim randpunkte As New List(Of (X As Double, Y As Double))()
                    Dim schritt = Math.Max(4, Math.Min(db.Width, db.Height) \ 32)
                    For x = db.Left To db.Right Step schritt
                        randpunkte.Add((CDbl(x), CDbl(db.Top)))
                        randpunkte.Add((CDbl(x), CDbl(db.Bottom)))
                    Next
                    For y = db.Top To db.Bottom Step schritt
                        randpunkte.Add((CDbl(db.Left), CDbl(y)))
                        randpunkte.Add((CDbl(db.Right), CDbl(y)))
                    Next
                    ' Die Ecke rechts unten, falls der Schritt sie verfehlt.
                    randpunkte.Add((CDbl(db.Right), CDbl(db.Bottom)))
                    Dim alleGetroffen = True
                    For Each randpunkt In randpunkte
                        Dim sp As SKPoint
                        If Not TryGeometryOutputToSourcePoint(randpunkt.X, randpunkt.Y, sourceW, sourceH, adj, sp) Then
                            alleGetroffen = False
                            Exit For
                        End If
                        minSx = Math.Min(minSx, sp.X) : maxSx = Math.Max(maxSx, sp.X)
                        minSy = Math.Min(minSy, sp.Y) : maxSy = Math.Max(maxSy, sp.Y)
                    Next
                    ' Faellt ein Randpunkt aus dem Bild, wird nicht begrenzt - lieber langsam als
                    ' abgeschnitten.
                    If alleGetroffen Then
                        vonX = Math.Max(0, CInt(Math.Floor(minSx)) - 2)
                        vonY = Math.Max(0, CInt(Math.Floor(minSy)) - 2)
                        bisX = Math.Min(sourceW - 1, CInt(Math.Ceiling(maxSx)) + 2)
                        bisY = Math.Min(sourceH - 1, CInt(Math.Ceiling(maxSy)) + 2)
                    End If
                End If
                Dim totalRows = Math.Max(1, bisY - vonY + 1)

                ' ZEILENWEISE PARALLEL, wie die Verzeichnungskorrektur und aus demselben Grund:
                ' jede Zeile rechnet je Bildpunkt die ganze Geometriekette rueckwaerts, und bei
                ' knapp drei Megapixeln dauerte das auf EINEM Kern Sekunden. Gemessen an einem
                ' Foto mit Begradigung, Vierteldrehung und Zuschnitt kostete allein diese Schleife
                ' rund sechs Sekunden - und sie laeuft bei jedem Wechsel der Maskenebene im
                ' Anpassungswerkzeug (Nutzerbefund).
                '
                ' OHNE SPERRE: jede Zeile schreibt ausschliesslich in ihren eigenen Abschnitt von
                ' "full" (Index sy * sourceW + sx) und liest nur aus unveraenderlichen Puffern. Die
                ' Huelle der gedeckten Bildpunkte sammelt jede Zeile fuer sich in ihren vier
                ' Eintraegen; zusammengefasst wird sie danach der Reihe nach. Ein gemeinsames
                ' Minimum waere der einzige Punkt, an dem sich die Faeden treffen koennten.
                Dim rowLeft(totalRows - 1) As Integer
                Dim rowTop(totalRows - 1) As Integer
                Dim rowRight(totalRows - 1) As Integer
                Dim rowBottom(totalRows - 1) As Integer
                Dim doneRows As Integer = 0
                Dim lastReportedPercent As Integer = -1
                Dim reportLock As New Object()

                ' Ueber ForEachRow und nicht ueber ein eigenes Parallel.For: unterhalb von
                ' ParallelPixelThreshold bleibt es seriell, und der Faden-Aufwand lohnt bei einer
                ' winzigen Maske nicht. Dieselbe Entscheidung wie ueberall sonst in der Kette.
                ForEachRow(bisX - vonX + 1, totalRows,
                    Sub(idx As Integer)
                        Dim sy = vonY + idx
                        Dim zLeft = sourceW, zTop = sourceH, zRight = 0, zBottom = 0
                        For sx = vonX To bisX
                            Dim dp As SKPoint
                            If Not TrySourcePointToGeometryOutput(sx + 0.5, sy + 0.5, sourceW, sourceH, adj, dp) Then Continue For
                            Dim dx = CInt(Math.Floor(dp.X)), dy = CInt(Math.Floor(dp.Y))
                            If dx < 0 OrElse dy < 0 OrElse dx >= displaySize.Width OrElse dy >= displaySize.Height Then Continue For
                            Dim alpha As Byte
                            If selectionRaster IsNot Nothing Then
                                Dim lx = dx - adj.SelectionMaskLeft, ly = dy - adj.SelectionMaskTop
                                If lx < 0 OrElse ly < 0 OrElse lx >= selectionRaster.Width OrElse ly >= selectionRaster.Height Then Continue For
                                alpha = dBuf(ly * dStride + lx)
                            Else
                                Dim inside = dx >= displaySize.Width * adj.SelectionXPercent / 100.0 AndAlso
                                             dy >= displaySize.Height * adj.SelectionYPercent / 100.0 AndAlso
                                             dx < displaySize.Width * (adj.SelectionXPercent + adj.SelectionWidthPercent) / 100.0 AndAlso
                                             dy < displaySize.Height * (adj.SelectionYPercent + adj.SelectionHeightPercent) / 100.0
                                If Not inside Then Continue For
                                alpha = 255
                            End If
                            full(sy * sourceW + sx) = alpha
                            If alpha > 0 Then
                                zLeft = Math.Min(zLeft, sx) : zTop = Math.Min(zTop, sy)
                                zRight = Math.Max(zRight, sx + 1) : zBottom = Math.Max(zBottom, sy + 1)
                            End If
                        Next
                        rowLeft(idx) = zLeft : rowTop(idx) = zTop
                        rowRight(idx) = zRight : rowBottom(idx) = zBottom

                        ' Diese Umrechnung kann bei einer bildgrossen Tiefenmaske mehrere Sekunden
                        ' dauern. Nicht jede Zeile melden: der UI-Faden soll Fortschritt zeigen,
                        ' nicht von zehntausenden Dispatcher-Auftraegen beschaeftigt sein. Der
                        ' Fortschritt ist jetzt die ZAHL der fertigen Zeilen, nicht die laufende -
                        ' parallel kommen sie nicht der Reihe nach.
                        If progress IsNot Nothing Then
                            Dim fertig = Interlocked.Increment(doneRows)
                            Dim percent = CInt((CLng(fertig) * 100L) \ totalRows)
                            SyncLock reportLock
                                If percent > lastReportedPercent Then
                                    lastReportedPercent = percent
                                    progress.Report(percent / 100.0)
                                End If
                            End SyncLock
                        End If
                    End Sub)

                For idx = 0 To totalRows - 1
                    If rowRight(idx) <= rowLeft(idx) Then Continue For
                    left = Math.Min(left, rowLeft(idx)) : top = Math.Min(top, rowTop(idx))
                    right = Math.Max(right, rowRight(idx)) : bottom = Math.Max(bottom, rowBottom(idx))
                Next
                If right <= left OrElse bottom <= top Then Return Nothing

                ' Das Ergebnis bleibt ein RASTER. Gepackt wird es erst, wenn das Rezept in die
                ' Datei geht - siehe ImageMask.PngBase64.
                Dim fullRaster = New AlphaRaster(sourceW, sourceH, full)
                Return New ImageMask With {
                    .Name = If(String.IsNullOrWhiteSpace(name), LocalizationService.T("Auswahlmaske"), name),
                    .SourceWidthPixels = sourceW, .SourceHeightPixels = sourceH,
                    .Left = left, .Top = top, .Right = right, .Bottom = bottom,
                    .Raster = fullRaster.Crop(New SKRectI(left, top, right, bottom)),
                    .FeatherPixels = adj.SelectionFeatherPixels
                }
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Kurzweg von <see cref="CreateSourceMaskFromSelection"/>: liegt die Auswahl
        ''' bereits im Quellraum, entsteht die Maske direkt aus ihrem Raster statt aus der
        ''' Rueckprojektion. <paramref name="handled"/> sagt, ob dieser Weg zustaendig war - NUR
        ''' dann ist sein Ergebnis verbindlich, ein Nothing also die Antwort "diese Auswahl deckt
        ''' nichts" und nicht "bitte den langen Weg nehmen".
        '''
        ''' Die Grenzen werden dabei genau wie auf dem langen Weg auf die tatsaechlich gedeckten
        ''' Bildpunkte gezogen. Ohne das truege die Maske das (moeglicherweise viel weitere)
        ''' Auswahlrechteck, und der Abgleich gegen vorhandene Masken - er vergleicht Rechteck UND
        ''' Inhalt - fande dieselbe Form nicht wieder.</summary>
        Private Shared Function TryReuseSelectionMaskAsSourceMask(adj As ImageAdjustments, name As String,
                                                                   ByRef handled As Boolean) As ImageMask
            handled = False
            Dim sourceW = adj.SourceWidthPixels, sourceH = adj.SourceHeightPixels
            If Not adj.HasSelectionMaskData OrElse
               adj.SelectionMaskLeft < 0 OrElse adj.SelectionMaskTop < 0 OrElse
               adj.SelectionMaskRight <= adj.SelectionMaskLeft OrElse
               adj.SelectionMaskBottom <= adj.SelectionMaskTop OrElse
               adj.SelectionMaskRight > sourceW OrElse adj.SelectionMaskBottom > sourceH Then Return Nothing
            If Not HasIdentityMaskGeometry(adj) Then Return Nothing

            Dim width = adj.SelectionMaskRight - adj.SelectionMaskLeft
            Dim height = adj.SelectionMaskBottom - adj.SelectionMaskTop
            Dim raster = adj.SelectionMaskRaster
            If raster Is Nothing OrElse raster.Width <> width OrElse raster.Height <> height Then Return Nothing

            ' AB HIER ist der Kurzweg zustaendig: das Raster liegt vor und passt zum Rechteck.
            handled = True
            Dim bounds = raster.CoverageBounds()
            If bounds.Width <= 0 OrElse bounds.Height <= 0 Then Return Nothing
            Dim cut = raster.Crop(bounds)
            If cut Is Nothing Then
                handled = False
                Return Nothing
            End If
            Return New ImageMask With {
                .Name = If(String.IsNullOrWhiteSpace(name), LocalizationService.T("Auswahlmaske"), name),
                .SourceWidthPixels = sourceW, .SourceHeightPixels = sourceH,
                .Left = adj.SelectionMaskLeft + bounds.Left, .Top = adj.SelectionMaskTop + bounds.Top,
                .Right = adj.SelectionMaskLeft + bounds.Right, .Bottom = adj.SelectionMaskTop + bounds.Bottom,
                .Raster = cut,
                .FeatherPixels = adj.SelectionFeatherPixels
            }
        End Function

        ''' <summary>Eine Maske, die ueberall voll deckt. Ausgangspunkt fuer "Ebenenmaske hinzufuegen"
        ''' ohne aktive Auswahl: erst deckt sie alles, dann nimmt der Masken-Pinsel weg.
        '''
        ''' Sie liegt in denselben Quellmassen wie jede andere Maske. Ein winziges Raster waere
        ''' billiger und beim RENDERN auch richtig - <see cref="BuildSelectionMaskFromLayerMask"/>
        ''' rechnet aber mit Maskenkoordinaten IM QUELLRAUM DES BILDES, und ein Massstab dazwischen
        ''' liesse die Maske beim Bearbeiten daneben liegen.</summary>
        Public Shared Function CreateFullCoverageMask(adj As ImageAdjustments, name As String) As ImageMask
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return Nothing
            Dim w = adj.SourceWidthPixels, h = adj.SourceHeightPixels
            Try
                Dim pixels = New Byte(w * h - 1) {}
                Array.Fill(pixels, CByte(255))
                Return New ImageMask With {
                    .Name = If(String.IsNullOrWhiteSpace(name), LocalizationService.T("Ebenenmaske"), name),
                    .SourceWidthPixels = w, .SourceHeightPixels = h,
                    .Left = 0, .Top = 0, .Right = w, .Bottom = h,
                    .Raster = New AlphaRaster(w, h, pixels)
                }
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Miniatur einer MASKE fuer das Ebenenpanel: hell, wo sie deckt, dunkel, wo nicht -
        ''' im Seitenverhaeltnis des BILDES, damit man sieht, wo im Bild sie liegt.
        '''
        ''' Gerechnet wird auf dem zusammengesetzten Quellraster, also ueber ALLE Bestandteile.
        ''' Ohne Bild-Seitenverhaeltnis waere die Miniatur zwar groesser, aber ohne Aussage: bei
        ''' mehreren Korrekturebenen ist genau die Frage, WELCHE Maske WO liegt.</summary>
        Public Shared Function BuildMaskThumbnail(mask As ImageMask, boxSize As Integer) As SKBitmap
            If mask Is Nothing OrElse boxSize <= 0 Then Return Nothing
            If mask.SourceWidthPixels <= 0 OrElse mask.SourceHeightPixels <= 0 Then Return Nothing
            Dim raster As SKBitmap = Nothing
            Try
                ' KLEIN rastern, nicht in Quellgroesse und dann verkleinern: die Maske eines
                ' 45-Megapixel-Fotos ergaebe ein 45-MB-Raster - je Maske, bei jedem Aufbau des
                ' Panels. Der Rasterisierer nimmt die Zielgroesse ohnehin als Parameter.
                Dim size = FitIntoBox(mask.SourceWidthPixels, mask.SourceHeightPixels, boxSize)
                raster = BuildCombinedMaskRaster(mask, size.Width, size.Height)
                If raster Is Nothing Then Return Nothing
                Dim thumb = New SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(thumb)
                    ' Der Grund ist dunkel, die Deckung hell - dieselbe Lesart wie eine Maske im
                    ' Graustufenblick. Ein transparenter Grund liesse die Zeile durchscheinen und
                    ' machte "deckt nicht" von "keine Maske" ununterscheidbar.
                    canvas.Clear(New SKColor(32, 32, 32, 255))
                    Dim dst = New SKRect(0, 0, size.Width, size.Height)
                    Using paint = New SKPaint With {.Color = SKColors.White}
                        ' Alpha8 zeichnet als DECKUNG der Farbe - genau das, was die Maske meint.
                        DrawBitmapSampled(canvas, raster, New SKRect(0, 0, raster.Width, raster.Height),
                                          dst, SamplingHigh, paint)
                    End Using
                End Using
                Return thumb
            Catch
                Return Nothing
            Finally
                raster?.Dispose()
            End Try
        End Function

        ''' <summary>So viele Zeichen zeigt die Miniatur eines Textobjekts.</summary>
        Public Const ThumbnailTextLength As Integer = 5

        ''' <summary>Miniatur eines OBJEKTS: sein Inhalt, gezeichnet mit demselben Weg wie im Bild
        ''' (<see cref="DrawAnnotationOnCanvas"/>), nur in einen kleinen Kasten eingepasst. Bezug ist
        ''' das Rechteck des Objekts, nicht das Bild - sonst waere ein kleines Objekt in der Miniatur
        ''' ein Punkt.</summary>
        Public Shared Function BuildAnnotationThumbnail(annotation As ImageAnnotation,
                                                        sourceWidth As Integer, sourceHeight As Integer,
                                                        boxSize As Integer) As SKBitmap
            If annotation Is Nothing OrElse boxSize <= 0 Then Return Nothing
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return Nothing
            Try
                Dim kind = If(annotation.Kind, "Text").Trim().ToLowerInvariant()
                ' TEXT: nur die ersten Zeichen. Ein ganzer Satz auf dreissig Punkte gequetscht ist
                ' ein grauer Strich - fuenf Zeichen sagen, WAS auf der Ebene steht. Die Breite geht
                ' anteilig mit, sonst stuende der gekuerzte Text winzig links in einem Kasten, der
                ' noch fuer den vollen Text bemessen ist.
                If (kind = "text" OrElse kind = "watermark") AndAlso
                   Not String.IsNullOrEmpty(annotation.Text) AndAlso
                   annotation.Text.Length > ThumbnailTextLength Then
                    Dim shortened = annotation.Clone()
                    Dim keptShare = ThumbnailTextLength / CSng(annotation.Text.Length)
                    shortened.Text = annotation.Text.Substring(0, ThumbnailTextLength)
                    shortened.WidthPixels = Math.Max(1.0F, annotation.WidthPixels * keptShare)
                    annotation = shortened
                End If
                Dim rect = ComputeAnnotationRect(sourceWidth, sourceHeight, kind, annotation)
                Dim rectWidth = Math.Max(1.0F, rect.Width), rectHeight = Math.Max(1.0F, rect.Height)
                ' BILD-Objekte bekommen einen eigenen, schlanken Weg: der gewoehnliche Zeichenweg
                ' dekodiert die Datei in VOLLER Aufloesung, um sie auf dreissig Punkte zu malen -
                ' gemessen 97 ms je Ebene, und bei mehreren Bildebenen ist das die Pause, die man
                ' beim Ebenenwechsel spuert. Hier wird gleich verkleinert dekodiert.
                If (kind = "image" OrElse kind = "selectionimage") AndAlso
                   Not String.IsNullOrWhiteSpace(annotation.ImagePath) AndAlso File.Exists(annotation.ImagePath) AndAlso
                   RecipeReferences.Allows(annotation.ImagePath) Then
                    Dim fromImageFile = BuildImageThumbnailFromFile(annotation.ImagePath, boxSize)
                    If fromImageFile IsNot Nothing Then Return fromImageFile
                End If
                Dim size = FitIntoBox(CInt(Math.Ceiling(rectWidth)), CInt(Math.Ceiling(rectHeight)), boxSize)
                Dim thumb = New SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(thumb)
                    canvas.Clear(SKColors.Transparent)
                    ' Auf den Kasten skalieren und das Objektrechteck in den Ursprung legen. Gezeichnet
                    ' wird danach unveraendert - Schrift, Form, Bild und Strich kommen alle aus
                    ' derselben Routine wie im Foto.
                    canvas.Scale(size.Width / rectWidth, size.Height / rectHeight)
                    canvas.Translate(-rect.Left, -rect.Top)
                    DrawAnnotationOnCanvas(canvas, kind, annotation, rect, sourceWidth, sourceHeight)
                End Using
                Return thumb
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Miniatur direkt aus einer Bilddatei - VERKLEINERT dekodiert.
        '''
        ''' Der Kodierer liefert die Datei auf Wunsch schon kleiner (`GetScaledDimensions`), und
        ''' genau darum geht es: fuer einen Kasten von dreissig Punkten ein 24-Megapixel-Foto voll
        ''' zu dekodieren kostet rund hundert Millisekunden - je Ebene, bei jedem Aufbau des
        ''' Panels.</summary>
        Private Shared Function BuildImageThumbnailFromFile(path As String, boxSize As Integer) As SKBitmap
            Try
                Using stream = File.OpenRead(path)
                    Using codec = SKCodec.Create(stream)
                        If codec Is Nothing Then Return Nothing
                        Dim info = codec.Info
                        If info.Width <= 0 OrElse info.Height <= 0 Then Return Nothing
                        Dim size = FitIntoBox(info.Width, info.Height, boxSize)
                        Dim wantedScale = Math.Max(size.Width, size.Height) / CSng(Math.Max(info.Width, info.Height))
                        Dim codecSize = codec.GetScaledDimensions(wantedScale)
                        Dim decodeInfo = New SKImageInfo(Math.Max(1, codecSize.Width), Math.Max(1, codecSize.Height),
                                                         SKColorType.Bgra8888, SKAlphaType.Premul)
                        Using decoded = New SKBitmap(decodeInfo)
                            Dim decodeResult = codec.GetPixels(decodeInfo, decoded.GetPixels())
                            If decodeResult <> SKCodecResult.Success AndAlso decodeResult <> SKCodecResult.IncompleteInput Then Return Nothing
                            ' Der Kodierer trifft die gewuenschte Groesse nur in seinen eigenen
                            ' Stufen (haelftig bei JPEG) - der Rest ist eine gewoehnliche Skalierung
                            ' auf einem bereits kleinen Bild und kostet nichts mehr.
                            Dim thumb = New SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                            Using canvas = New SKCanvas(thumb)
                                canvas.Clear(SKColors.Transparent)
                                DrawBitmapSampled(canvas, decoded, New SKRect(0, 0, decoded.Width, decoded.Height),
                                                  New SKRect(0, 0, size.Width, size.Height), SamplingHigh, Nothing)
                            End Using
                            ' Dieselben Farben wie auf der Buehne (ObjectImageCache.DecodeFile).
                            Dim managed = ColorManagementService.EmbeddedToSrgb(thumb, info.ColorSpace, path)
                            If Not Object.ReferenceEquals(managed, thumb) Then thumb.Dispose()
                            Return managed
                        End Using
                    End Using
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Groesse, die ein Bild mit diesem Seitenverhaeltnis in einem quadratischen Kasten
        ''' bekommt - mindestens ein Bildpunkt je Seite.</summary>
        Private Shared Function FitIntoBox(width As Integer, height As Integer, boxSize As Integer) As (Width As Integer, Height As Integer)
            If width <= 0 OrElse height <= 0 Then Return (boxSize, boxSize)
            Dim scale = Math.Min(boxSize / CDbl(width), boxSize / CDbl(height))
            Return (Math.Max(1, CInt(Math.Round(width * scale))),
                    Math.Max(1, CInt(Math.Round(height * scale))))
        End Function

        ''' <summary>Alle Bestandteile einer Maske zu EINEM Alpha8-Raster in QUELLGROESSE
        ''' zusammensetzen - dieselbe Rechnung wie im Renderweg, nur ohne die Geometriestufen
        ''' danach. Nothing, wenn kein Bestandteil etwas liefert.</summary>
        Private Shared Function BuildCombinedMaskRaster(mask As ImageMask) As SKBitmap
            If mask Is Nothing Then Return Nothing
            Return BuildCombinedMaskRaster(mask, mask.SourceWidthPixels, mask.SourceHeightPixels)
        End Function

        ''' <summary>Dasselbe in einer beliebigen ZIELGROESSE - der Rasterisierer nimmt sie ohnehin
        ''' entgegen. Fuer eine Miniatur ist das der Unterschied zwischen einem Raster von dreissig
        ''' Punkten und einem von fuenfundvierzig Megapixeln.</summary>
        Friend Shared Function BuildCombinedMaskRaster(mask As ImageMask,
                                                        targetWidth As Integer, targetHeight As Integer) As SKBitmap
            If mask Is Nothing OrElse mask.SourceWidthPixels <= 0 OrElse mask.SourceHeightPixels <= 0 Then Return Nothing
            If targetWidth <= 0 OrElse targetHeight <= 0 Then Return Nothing
            Dim components = mask.GetComponents()
            If components.Count = 0 Then Return Nothing
            Dim combined As SKBitmap = Nothing
            For Each component In components
                ' Wie im Renderweg: ausgeschaltet heisst uebersprungen. Sonst zeigte die Miniatur
                ' eine andere Form als das Bild.
                If Not component.IsVisible Then Continue For
                Dim part = BuildComponentMaskForInput(component, mask.SourceWidthPixels, mask.SourceHeightPixels,
                                                      targetWidth, targetHeight, Nothing)
                If part Is Nothing Then Continue For
                If combined Is Nothing Then
                    combined = part
                Else
                    CombineMaskInto(combined, part, component.Mode)
                    part.Dispose()
                End If
            Next
            ' Dieselbe Umkehrung wie im Renderweg - sonst zeigten Miniatur und Arbeitskopie eine
            ' andere Form als das Bild. Die DICHTE bleibt hier bewusst draussen (sie wuerde beim
            ' Zurueckschreiben ein zweites Mal wirken), die Umkehrung gehoert dagegen zur Form.
            If mask.InvertResult Then InvertAlphaMaskInPlace(combined)
            Return combined
        End Function

        ''' <summary>Inverse zu CreateSourceMaskFromSelection: projiziert eine Ebenen-Maske (ImageMask,
        ''' Quellraum) in den ANZEIGE-Bildraum und liefert eine Alpha8-Maske + Rechteck für die editierbare
        ''' Auswahlmaske (_selectionMask). Damit lässt sich eine Ebenen-Maske im Masken-Pinsel wieder als
        ''' rotes Overlay anzeigen und per +/- ändern. Inverted wird beim Sampeln aufgelöst (die editierbare
        ''' Kopie ist danach nicht invertiert); die weiche Kante (FeatherPixels) bleibt Sache der Ebene und
        ''' wird hier NICHT eingerechnet - der Pinsel bearbeitet die harte Form, der Feather wirkt beim
        ''' Rendern (BuildPersistentMaskForOutput).
        '''
        ''' Gelesen wird die SUMME ALLER BESTANDTEILE, nicht nur der erste. Vorher stand hier
        ''' `mask.PngBase64`, also allein der erste: ein per Plus angehaengter Verlauf wirkte im Bild
        ''' weiter, war beim Bearbeiten aber unsichtbar - es sah aus, als waeren frühere
        ''' Bearbeitungen verloren (Nutzerbefund). Zusammengesetzt wird mit DENSELBEN
        ''' Bausteinen wie beim Rendern (BuildComponentMaskForInput plus CombineMaskInto), damit
        ''' Anzeige und Ergebnis nicht auseinanderlaufen koennen.</summary>
        Public Shared Function BuildSelectionMaskFromLayerMask(mask As ImageMask, adj As ImageAdjustments,
                                                               ByRef rectPx As SKRectI) As SKBitmap
            rectPx = SKRectI.Empty
            If mask Is Nothing OrElse adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return Nothing
            Dim profile = Diagnostics.Stopwatch.StartNew()

            ' Der bei weitem haeufigste Fall: eine einzige, gemalte Pinselmaske auf einem Bild ohne
            ' Geometrieaenderung. Das PNG liegt bereits exakt im Anzeige- (= Quell-)raum und ist
            ' auf seine belegte Flaeche beschnitten. Es erst auf ein 20/45-MP-Vollbild aufzublasen,
            ' dann jeden Bildpunkt rueckzuprojezieren und danach wieder auf denselben kleinen
            ' Ausschnitt zu schneiden, machte das erneute Anklicken selbst einer 300x300-Maske
            ' sekundenlang. Die Anzahl der Striche ist fuer die fertige Alpha-Maske unerheblich;
            ' entscheidend ist, dass wir ihren kompakten Raster direkt weiterreichen.
            Dim direct = TryDecodeDirectSelectionMask(mask, adj, rectPx)
            If direct IsNot Nothing Then
                Dim directRect = rectPx
                TraceMaskProfile(Function() $"Raster direkt id={ShortMaskId(mask.Id)} " &
                                            $"{directRect.Width}x{directRect.Height} in {profile.ElapsedMilliseconds}ms")
                Return direct
            End If

            Dim displaySize = ComputeGeometryOutputSize(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            If displaySize.Width <= 0 OrElse displaySize.Height <= 0 Then Return Nothing

            Dim decoded As SKBitmap = Nothing
            Try
                Dim phase = Diagnostics.Stopwatch.StartNew()
                decoded = BuildCombinedMaskRaster(mask)
                If decoded Is Nothing Then Return Nothing
                Dim combineMs = phase.ElapsedMilliseconds
                Dim mStride = decoded.RowBytes
                Dim mBuf = New Byte(mStride * decoded.Height - 1) {}
                Marshal.Copy(decoded.GetPixels(), mBuf, 0, mBuf.Length)

                Dim dw = displaySize.Width, dh = displaySize.Height
                Dim sourceW = adj.SourceWidthPixels, sourceH = adj.SourceHeightPixels
                Dim full = New Byte(dw * dh - 1) {}
                ' NUR DORT ZURUECKRECHNEN, WO DIE MASKE LANDEN KANN, und die Zeilen nebeneinander.
                ' Jeder Punkt fuer sich rechnet genau wie zuvor; der Suchbereich ist nur so gewaehlt,
                ' dass kein Punkt ausserhalb auf die Maske treffen kann (ProjectionScanRect). Ein
                ' Klick auf eine Maskenebene eines begradigten Bildes rechnete sonst jeden
                ' Anzeigepunkt zurueck - Befund: 1,1 s je Klick im Release-Build bei 3 MP, auch fuer
                ' eine Maske, die ein Zwanzigstel des Bildes deckt.
                Dim scan = ProjectionScanRect(mBuf, mStride, decoded.Width, decoded.Height, sourceW, sourceH, adj, dw, dh)
                Dim inverse = PrepareGeometryInverse(sourceW, sourceH, adj)
                ' VOR der Schleife: Width und Height eines SKBitmap sind Aufrufe in die native
                ' Bibliothek. Je Punkt zweimal gefragt, trugen sie ein Viertel der Zeit (Profil).
                Dim maskW = decoded.Width, maskH = decoded.Height
                Dim rowLeft = New Integer(dh - 1) {}
                Dim rowRight = New Integer(dh - 1) {}
                ForEachRow(scan.Width, scan.Height,
                    Sub(rowIndex As Integer)
                        Dim dy = scan.Top + rowIndex
                        Dim firstX = dw, lastX = 0
                        For dx = scan.Left To scan.Right - 1
                            Dim sp As SKPoint
                            If Not TryGeometryOutputToSourcePoint(dx + 0.5, dy + 0.5, inverse, sp) Then Continue For
                            ' Das zusammengesetzte Raster hat QUELLGROESSE und liegt bei 0,0 - der
                            ' Versatz der einzelnen Bestandteile steckt schon darin. Inverted ebenso:
                            ' jeder Bestandteil bringt seine eigene Umkehrung mit.
                            Dim mx = CInt(Math.Floor(sp.X))
                            Dim my = CInt(Math.Floor(sp.Y))
                            Dim alpha As Byte = 0
                            If mx >= 0 AndAlso my >= 0 AndAlso mx < maskW AndAlso my < maskH Then
                                alpha = mBuf(my * mStride + mx)
                            End If
                            If alpha = 0 Then Continue For
                            full(dy * dw + dx) = alpha
                            If dx < firstX Then firstX = dx
                            lastX = dx + 1
                        Next
                        rowLeft(dy) = firstX
                        rowRight(dy) = lastX
                    End Sub)
                Dim left = dw, top = dh, right = 0, bottom = 0
                For dy = scan.Top To scan.Bottom - 1
                    If rowRight(dy) <= rowLeft(dy) Then Continue For
                    left = Math.Min(left, rowLeft(dy)) : right = Math.Max(right, rowRight(dy))
                    top = Math.Min(top, dy) : bottom = Math.Max(bottom, dy + 1)
                Next
                Dim projectMs = phase.ElapsedMilliseconds - combineMs
                If right <= left OrElse bottom <= top Then Return Nothing

                Dim result = New SKBitmap(right - left, bottom - top, SKColorType.Alpha8, SKAlphaType.Premul)
                Dim cStride = result.RowBytes
                Dim cBuf = New Byte(cStride * result.Height - 1) {}
                For y = 0 To result.Height - 1
                    Buffer.BlockCopy(full, (top + y) * dw + left, cBuf, y * cStride, result.Width)
                Next
                Marshal.Copy(cBuf, 0, result.GetPixels(), cBuf.Length)
                rectPx = New SKRectI(left, top, right, bottom)
                Dim resultRect = rectPx
                Dim sourceRaster = $"{decoded.Width}x{decoded.Height}"
                TraceMaskProfile(Function() $"Raster projiziert id={ShortMaskId(mask.Id)} " &
                                            $"quelle={sourceRaster} anzeige={dw}x{dh} " &
                                            $"ergebnis={resultRect.Width}x{resultRect.Height} kombiniert={combineMs}ms " &
                                            $"projektion={projectMs}ms gesamt={profile.ElapsedMilliseconds}ms")
                Return result
            Catch
                Return Nothing
            Finally
                decoded?.Dispose()
            End Try
        End Function

        ''' <summary>Liefert das kompakte Raster einer einfachen gemalten Maske direkt. Jede
        ''' Geometrie, Umkehrung oder mehrere Bestandteile fallen bewusst auf den allgemeinen Weg
        ''' zurueck, weil nur der garantiert dieselbe zusammengesetzte Form erzeugen kann.</summary>
        Private Shared Function TryDecodeDirectSelectionMask(mask As ImageMask, adj As ImageAdjustments,
                                                              ByRef rectPx As SKRectI) As SKBitmap
            If mask Is Nothing OrElse adj Is Nothing Then Return Nothing
            If mask.IsDisabled OrElse mask.Inverted OrElse mask.InvertResult OrElse Not mask.PrimaryVisible Then
                TraceMaskProfile(Function() $"Direktpfad aus: zustand disabled={mask.IsDisabled} inverted={mask.Inverted} resultInvert={mask.InvertResult} sichtbar={mask.PrimaryVisible}")
                Return Nothing
            End If
            ' Nur ein echter VERLAUF braucht den allgemeinen Rasterisierer - er hat kein Raster,
            ' sondern wird gerechnet. Alles andere ist ein fertiges Alpha-Raster, auch eine
            ' Bereichs- oder Tiefenmaske: deren Herkunft steht in RangeKind, nicht in Kind. Die
            ' fruehere Pruefung auf jedes nichtleere Kind war der Grund, warum eine 5.784x8.660
            ' grosse Tiefenmaske trotz identischem Bildraum 91 Sekunden rueckprojiziert wurde.
            If mask.IsGradient OrElse mask.HasBrushCorrection Then
                TraceMaskProfile(Function() $"Direktpfad aus: gradient={mask.IsGradient} pinselkorrektur={mask.HasBrushCorrection}")
                Return Nothing
            End If
            If mask.ExtraComponents IsNot Nothing AndAlso mask.ExtraComponents.Count <> 0 Then
                TraceMaskProfile(Function() $"Direktpfad aus: zusatzbestandteile={mask.ExtraComponents.Count}")
                Return Nothing
            End If
            If Not mask.HasPixelData OrElse mask.Right <= mask.Left OrElse mask.Bottom <= mask.Top Then
                TraceMaskProfile(Function() "Direktpfad aus: kein gueltiges Rasterrechteck")
                Return Nothing
            End If
            If mask.SourceWidthPixels <> adj.SourceWidthPixels OrElse mask.SourceHeightPixels <> adj.SourceHeightPixels Then
                TraceMaskProfile(Function() $"Direktpfad aus: mask={mask.SourceWidthPixels}x{mask.SourceHeightPixels} rezept={adj.SourceWidthPixels}x{adj.SourceHeightPixels}")
                Return Nothing
            End If
            If Not HasIdentityMaskGeometry(adj) Then
                TraceMaskProfile(Function() "Direktpfad aus: Bildgeometrie nicht identisch")
                Return Nothing
            End If

            Try
                Dim raster = mask.Raster
                If raster Is Nothing Then
                    TraceMaskProfile(Function() "Direktpfad aus: das Raster liess sich nicht lesen")
                    Return Nothing
                End If
                If raster.Width <> mask.Right - mask.Left OrElse raster.Height <> mask.Bottom - mask.Top Then
                    TraceMaskProfile(Function() $"Direktpfad aus: Raster={raster.Width}x{raster.Height}, " &
                                                $"erwartet={mask.Right - mask.Left}x{mask.Bottom - mask.Top}")
                    Return Nothing
                End If
                rectPx = New SKRectI(mask.Left, mask.Top, mask.Right, mask.Bottom)
                Return raster.ToBitmap()
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Eine Zeile des Maskenprofils. Die Zeichenkette entsteht NUR bei
        ''' eingeschalteter Diagnose - diese Wege laufen je Render und je Maske, und ein
        ''' zusammengebauter Text waere dort auch dann bezahlt, wenn niemand mitschreibt.</summary>
        Private Shared Sub TraceMaskProfile(text As Func(Of String))
            If Not DiagnosticLogService.IsVerboseEnabled Then Return
            DiagnosticLogService.LogAlways("Maskenprofil", text())
        End Sub

        ''' <summary>Der Anfang einer Kennung fuer das Protokoll - auch wenn sie fehlt oder kuerzer
        ''' ist als die acht Zeichen.</summary>
        Private Shared Function ShortMaskId(id As String) As String
            Dim value = If(id, "")
            Return If(value.Length <= 8, value, value.Substring(0, 8))
        End Function

        ''' <summary>Bei identischer Geometrie sind Quell- und Anzeige-Pixel gleich. Diese enge
        ''' Pruefung ist absichtlich konservativ: im Zweifel nutzt der Aufrufer die vollstaendige
        ''' Projektion, nie eine falsch platzierte Maske.</summary>
        Private Shared Function HasIdentityMaskGeometry(adj As ImageAdjustments) As Boolean
            If adj Is Nothing Then Return False
            ' Ein Hochskalier-Modell aendert die Bildmasse - beim Speichern, nicht in der Vorschau.
            ' Der Riegel bleibt trotzdem stehen: er kostet nichts, und eine Maske, die im
            ' hochskalierten Raum daneben liegt, waere teuer.
            If Not String.IsNullOrEmpty(adj.UpscaleModel) Then Return False
            ' Eine nichtleere Schrittfolge ist nicht automatisch eine Transformation. Nach
            ' "Zuruecksetzen" bleiben beispielsweise leere Crop-/Transform-Schritte im Rezept,
            ' deren Ausfuehrung pixelgenau die Identitaet ist. Sie bisher pauschal abzulehnen
            ' zwang eine 50-MP-Maske trotzdem durch die Rueckprojektion.
            Dim quarterTurns = 0
            For Each operation In GeometrySteps(adj)
                If IsIdentityMaskGeometryOperation(operation) Then Continue For

                ' Vierteldrehungen sind verlustlose Pixelumordnungen. Zwei gespeicherte Schritte
                ' 90° + 270° (so liegt dieses Bild in der fpxmp vor) heben sich exakt auf, auch bei
                ' nicht quadratischen Bildern. Die allgemeine Projektion behandelte sie bisher als
                ' zwei Transformationen und lief dadurch ueber jeden einzelnen Bildpunkt.
                Dim a = operation?.Adjustments
                If String.Equals(If(operation?.Kind, "").Trim(), "transform", StringComparison.OrdinalIgnoreCase) AndAlso
                   a IsNot Nothing AndAlso a.StraightenDegrees = 0 AndAlso
                   Not a.FlipHorizontal AndAlso Not a.FlipVertical Then
                    Dim quarter = CInt(Math.Round(a.RotationDegrees / 90.0))
                    If Math.Abs(a.RotationDegrees - quarter * 90.0) < 0.0001 Then
                        quarterTurns = (quarterTurns + quarter) Mod 4
                        Continue For
                    End If
                End If
                Return False
            Next
            Return quarterTurns = 0
        End Function

        ''' <summary>Prueft exakt die Felder, welche die jeweilige Pipeline-Stufe liest. Unbekannte
        ''' Schrittarten sind ebenfalls neutral: die Ausfuehrungspipeline ignoriert sie.</summary>
        Private Shared Function IsIdentityMaskGeometryOperation(operation As GeometryOperation) As Boolean
            If operation?.Adjustments Is Nothing Then Return True
            Dim a = operation.Adjustments
            Select Case If(operation.Kind, "").Trim().ToLowerInvariant()
                Case "crop"
                    Return a.CropLeftPercent = 0 AndAlso a.CropTopPercent = 0 AndAlso
                           a.CropRightPercent = 0 AndAlso a.CropBottomPercent = 0
                Case "transform"
                    Return a.RotationDegrees = 0 AndAlso a.StraightenDegrees = 0 AndAlso
                           Not a.FlipHorizontal AndAlso Not a.FlipVertical
                Case "perspective"
                    Return a.PerspectiveHorizontal = 0 AndAlso a.PerspectiveVertical = 0 AndAlso
                           a.PerspectiveAspect = 0 AndAlso a.PerspectiveScale = 0 AndAlso
                           a.PerspectiveCorner0X = 0 AndAlso a.PerspectiveCorner0Y = 0 AndAlso
                           a.PerspectiveCorner1X = 0 AndAlso a.PerspectiveCorner1Y = 0 AndAlso
                           a.PerspectiveCorner2X = 0 AndAlso a.PerspectiveCorner2Y = 0 AndAlso
                           a.PerspectiveCorner3X = 0 AndAlso a.PerspectiveCorner3Y = 0
                Case "warp"
                    Return a.ImageWarp Is Nothing OrElse a.ImageWarp.IsEmpty
                Case "resize"
                    Return a.ResizeWidth <= 0 AndAlso a.ResizeHeight <= 0 AndAlso a.ResizeScalePercent <= 0
                Case "canvas"
                    Return a.CanvasWidth <= 0 AndAlso a.CanvasHeight <= 0
                Case Else
                    Return True
            End Select
        End Function

        ''' <summary>Baut eine ImageMask (Quellraum) aus einem vollbildgroßen Alpha-Puffer: schneidet auf
        ''' die Bounding-Box der gesetzten Pixel zu und kodiert Alpha8-PNG. Nothing, wenn leer.</summary>
        Friend Shared Function EncodeSourceMaskFromAlpha(full As Byte(), sourceW As Integer, sourceH As Integer, name As String) As ImageMask
            Dim left = sourceW, top = sourceH, right = 0, bottom = 0
            For sy = 0 To sourceH - 1
                Dim row = sy * sourceW
                For sx = 0 To sourceW - 1
                    If full(row + sx) > 0 Then
                        If sx < left Then left = sx
                        If sy < top Then top = sy
                        If sx + 1 > right Then right = sx + 1
                        If sy + 1 > bottom Then bottom = sy + 1
                    End If
                Next
            Next
            If right <= left OrElse bottom <= top Then Return Nothing
            Dim fullRaster = New AlphaRaster(sourceW, sourceH, full)
            Return New ImageMask With {
                .Name = If(String.IsNullOrWhiteSpace(name), LocalizationService.T("Auswahlmaske"), name),
                .SourceWidthPixels = sourceW, .SourceHeightPixels = sourceH,
                .Left = left, .Top = top, .Right = right, .Bottom = bottom,
                .Raster = fullRaster.Crop(New SKRectI(left, top, right, bottom)),
                .FeatherPixels = 0
            }
        End Function

        ''' <summary>Eine Maske, die dort deckt, wo beide decken: ihre Deckungen MITEINANDER MALGENOMMEN, so wie
        ''' sie wirken, wenn die eine auf einer Ebene liegt und die andere auf deren Gruppe. Der Modus
        ''' "Intersect" eines Bestandteils nimmt dagegen das Minimum und ist an weichen Kanten zu stark;
        ''' auch gelten Dichte, Umkehrung und Ausschalter jeweils fuer eine ganze Maske. Deshalb wird in
        ''' der Groesse des Quellbilds gerastert: alle Bestandteile, weiche Kanten, Umkehrung und Dichte
        ''' sind im Ergebnis enthalten, und es ist eine gemalte Maske. Die Vorlagen bleiben, wie sie sind.
        ''' Nothing, wenn sich eine von beiden nicht rastern laesst.</summary>
        Friend Shared Function MultiplyMasks(first As ImageMask, second As ImageMask, name As String) As ImageMask
            If first Is Nothing OrElse second Is Nothing Then Return Nothing
            Dim width = Math.Max(first.SourceWidthPixels, second.SourceWidthPixels)
            Dim height = Math.Max(first.SourceHeightPixels, second.SourceHeightPixels)
            If width <= 0 OrElse height <= 0 Then Return Nothing
            Dim neutral As New ImageAdjustments()
            Using a = BuildPersistentMaskForOutput(first, neutral, width, height, width, height, 1.0F),
                  b = BuildPersistentMaskForOutput(second, neutral, width, height, width, height, 1.0F)
                Dim rasterA = AlphaRaster.FromBitmap(a), rasterB = AlphaRaster.FromBitmap(b)
                If rasterA Is Nothing OrElse rasterB Is Nothing Then Return Nothing
                Dim pa = rasterA.Pixels, pb = rasterB.Pixels
                Dim product = New Byte(width * height - 1) {}
                ForEachRow(width, height,
                    Sub(y As Integer)
                        For i = y * width To (y + 1) * width - 1
                            product(i) = CByte((CInt(pa(i)) * pb(i) + 127) \ 255)
                        Next
                    End Sub)
                Dim result = EncodeSourceMaskFromAlpha(product, width, height, name)
                If result IsNot Nothing Then Return result
                ' Die beiden decken nirgends gemeinsam. Eine Maske OHNE Daten wirkte gar nicht, die Ebene
                ' waere also ganz zu sehen: ein leerer Bildpunkt haelt fest, dass sie nichts zeigt.
                Return New ImageMask With {.Name = name, .SourceWidthPixels = width, .SourceHeightPixels = height,
                                           .Right = 1, .Bottom = 1, .Raster = New AlphaRaster(1, 1, New Byte(0) {})}
            End Using
        End Function

        ''' <summary>Rastert eine LINEARE Verlaufsmaske (crs "Mask/Gradient") in den Quellraum.
        ''' Zero/Full sind Bruchkoordinaten des Bildes (0..1, dürfen außerhalb liegen). Die Maske ist 0 an
        ''' der Zero-Linie und steigt bis zur Full-Linie auf maskValue (danach konstant), mit dem Verlauf
        ''' des Referenzprogramms (<see cref="PresetMaskProfile"/>).
        '''
        ''' Die Linien gleicher Wirkung stehen senkrecht auf Zero-Full IN BILDPUNKTEN, nicht in
        ''' Bruchkoordinaten: sonst kippt ein schräger Verlauf, sobald das Bild nicht quadratisch ist.
        ''' <paramref name="inverted"/>: crs:MaskInverted.</summary>
        Public Shared Function BuildLinearGradientMask(sourceW As Integer, sourceH As Integer,
                                                       zeroX As Double, zeroY As Double, fullX As Double, fullY As Double,
                                                       maskValue As Double, name As String,
                                                       Optional inverted As Boolean = False) As ImageMask
            Return XmpMaskRaster.Build({New XmpMaskPart With {
                .Shape = XmpMaskShape.Linear, .Inverted = inverted, .Value = Math.Max(0.0, Math.Min(1.0, maskValue)),
                .ZeroX = zeroX, .ZeroY = zeroY, .FullX = fullX, .FullY = fullY}}, sourceW, sourceH, 0, name)
        End Function

        ''' <summary>Rastert eine RADIALE Verlaufsmaske (crs "Mask/CircularGradient") in den
        ''' Quellraum. Top/Left/Bottom/Right in Bruchkoordinaten; angleDeg Grad, positiv im Uhrzeigersinn;
        ''' feather 0..100; Flipped=True: Wirkung INNEN, sonst AUSSEN.
        '''
        ''' MIT WINKEL sind (Left, Top) und (Right, Bottom) zwei Ecken des MITGEDREHTEN Kastens, gerechnet
        ''' in Bildpunkten: die Halbachsen sind die halbe Diagonale im gedrehten Achsenkreuz, nicht halbe
        ''' Breite und Höhe. Die weiche Kante reicht über den Rahmen hinaus
        ''' (<see cref="PresetMaskProfile"/>). Roundness und Midpoint wirken auch im Referenzprogramm
        ''' nicht.</summary>
        Public Shared Function BuildRadialGradientMask(sourceW As Integer, sourceH As Integer,
                                                       top As Double, left As Double, bottom As Double, right As Double,
                                                       angleDeg As Double, feather As Double, flipped As Boolean,
                                                       maskValue As Double, name As String) As ImageMask
            Return XmpMaskRaster.Build({New XmpMaskPart With {
                .Shape = XmpMaskShape.Radial, .Inverted = Not flipped, .Value = Math.Max(0.0, Math.Min(1.0, maskValue)),
                .Top = top, .Left = left, .Bottom = bottom, .Right = right, .Angle = angleDeg, .Feather = feather}},
                sourceW, sourceH, 0, name)
        End Function

        ''' <summary>Weiche Kante: zeichnet die Alpha8-Maske mit Weichzeichner in eine neue Maske gleicher
        ''' Größe. Skias Sigma entspricht etwa dem halben Radius. Nothing, wenn nichts zu tun ist.</summary>
        Private Shared Function BlurAlphaMask(mask As SKBitmap, radiusPixels As Single) As SKBitmap
            If mask Is Nothing OrElse radiusPixels <= 0.05F Then Return Nothing
            Dim sigma = Math.Max(0.1F, radiusPixels * 0.5F)
            Dim result = New SKBitmap(mask.Width, mask.Height, SKColorType.Alpha8, SKAlphaType.Premul)
            BlurInto(result, mask, sigma, clampEdges:=False, asMask:=True)
            Return result
        End Function

        ''' <summary>Liefert eine weichgezeichnete Kopie der Maske - um den Radius nach AUSSEN erweitert,
        ''' damit die Kante symmetrisch ausläuft und nicht am Maskenrand abgeschnitten wird (ein Lasso berührt
        ''' seinen Rahmen per Definition). <paramref name="expandedRect"/> ist das dazugehörige, ebenfalls
        ''' erweiterte Bildrechteck. Nothing, wenn keine weiche Kante gewünscht ist.</summary>
        Public Shared Function BuildFeatheredMask(mask As SKBitmap, rect As SKRectI, radiusPixels As Single,
                                                  ByRef expandedRect As SKRectI) As SKBitmap
            expandedRect = rect
            If mask Is Nothing OrElse radiusPixels <= 0.05F Then Return Nothing

            Dim pad = Math.Max(1, CInt(Math.Ceiling(radiusPixels * 2.0F)))
            Dim padded = New SKBitmap(mask.Width + 2 * pad, mask.Height + 2 * pad, SKColorType.Alpha8, SKAlphaType.Premul)
            Using canvas = New SKCanvas(padded)
                canvas.Clear(SKColors.Transparent)
                DrawBitmapShared(canvas, mask, pad, pad)
            End Using

            Dim blurred = BlurAlphaMask(padded, radiusPixels)
            padded.Dispose()
            If blurred Is Nothing Then Return Nothing

            expandedRect = New SKRectI(rect.Left - pad, rect.Top - pad, rect.Right + pad, rect.Bottom + pad)
            Return blurred
        End Function

        ''' <summary>Die Skopus-Maske in Zielgröße, mit weicher Kante falls eingestellt. Hier darf die Kante
        ''' frei nach außen auslaufen: die Maske hat bereits die volle Bildgröße, es wird nichts abgeschnitten.
        ''' Der Radius wird auf die Zielgröße mitskaliert - sonst wäre die Kante in der (kleineren) Vorschau
        ''' breiter als im gespeicherten Bild.</summary>
        Private Shared Function BuildSelectionScopeMask(adj As ImageAdjustments, targetW As Integer, targetH As Integer) As SKBitmap
            Dim mask = BuildSelectionScopeMaskCore(adj, targetW, targetH)
            ' Masken-Pinsel trägt seine weiche Kante bereits in den Alpha-Werten (siehe
            ' SelectionMaskSoftBaked) - dann NICHT erneut weichzeichnen, sonst doppelt weiche Kante.
            If mask Is Nothing OrElse adj.SelectionMaskSoftBaked OrElse adj.SelectionFeatherPixels <= 0.05F Then Return mask

            Dim referenceSize = ComputeGeometryOutputSize(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            Dim scaleX = If(referenceSize.Width > 0, targetW / CSng(referenceSize.Width), 1.0F)
            Dim scaleY = If(referenceSize.Height > 0, targetH / CSng(referenceSize.Height), 1.0F)
            Dim scale = (scaleX + scaleY) / 2.0F
            Dim blurred = BlurAlphaMask(mask, adj.SelectionFeatherPixels * scale)
            If blurred Is Nothing Then Return mask
            mask.Dispose()
            Return blurred
        End Function

        ''' <summary>Baut aus der aktiven Auswahl eine Alpha8-Maske in der Größe des verarbeiteten Bildes
        ''' (<paramref name="targetW"/>×<paramref name="targetH"/>). Unregelmäßige Auswahlen kommen aus der
        ''' gespeicherten Alpha8-Maske (Display-Pixel, per Nearest-Sampling auf die Zielgröße gebracht),
        ''' Rechtecke direkt aus den Prozentwerten. Liefert Nothing, wenn keine nutzbare Auswahl vorliegt.</summary>
        Private Shared Function BuildSelectionScopeMaskCore(adj As ImageAdjustments, targetW As Integer, targetH As Integer) As SKBitmap
            If targetW <= 0 OrElse targetH <= 0 Then Return Nothing
            ' Maskenpixel und Masken-Rechteck werden vom Editor im sichtbaren Display-Raum gespeichert.
            ' Bei 90/270 Grad ist dessen Breite die Source-Hoehe; eine Skalierung ueber SourceWidth
            ' verschob bzw. leerte Lasso-/Zauberstabmasken in der Vorschau.
            Dim referenceSize = ComputeGeometryOutputSize(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            Dim scaleX = If(referenceSize.Width > 0, targetW / CDbl(referenceSize.Width), 1.0)
            Dim scaleY = If(referenceSize.Height > 0, targetH / CDbl(referenceSize.Height), 1.0)

            If adj.HasSelectionMaskData Then
                Dim boundsW = adj.SelectionMaskRight - adj.SelectionMaskLeft
                Dim boundsH = adj.SelectionMaskBottom - adj.SelectionMaskTop
                If boundsW <= 0 OrElse boundsH <= 0 Then Return Nothing
                Try
                    Dim selectionRaster = adj.SelectionMaskRaster
                    If selectionRaster Is Nothing Then Return Nothing
                    Dim dStride = selectionRaster.Width
                    Dim dBuf = selectionRaster.Pixels
                    Dim dW = selectionRaster.Width, dH = selectionRaster.Height

                    Dim mask = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
                    Dim mStride = mask.RowBytes
                    Dim mBuf = New Byte(mStride * targetH - 1) {}
                    For ty = 0 To targetH - 1
                        Dim baseY = If(scaleY > 0, CInt(ty / scaleY), ty)
                        Dim ly = baseY - adj.SelectionMaskTop
                        If ly < 0 OrElse ly >= dH Then Continue For
                        Dim mRow = ty * mStride, dRow = ly * dStride
                        For tx = 0 To targetW - 1
                            Dim baseX = If(scaleX > 0, CInt(tx / scaleX), tx)
                            Dim lx = baseX - adj.SelectionMaskLeft
                            If lx < 0 OrElse lx >= dW Then Continue For
                            mBuf(mRow + tx) = dBuf(dRow + lx)
                        Next
                    Next
                    Marshal.Copy(mBuf, 0, mask.GetPixels(), mBuf.Length)
                    Return mask
                Catch
                    Return Nothing
                End Try
            End If

            ' Rechteckdaten können entweder für den expliziten Legacy-Skopus ODER zum Einfrieren der
            ' momentan aktiven UI-Auswahl angefordert werden.
            If SelectionScopeIsEnabled(adj) OrElse adj.HasActiveSelection Then
                Dim left = Clamp3(CInt(Math.Round(targetW * adj.SelectionXPercent / 100.0)), 0, targetW)
                Dim top = Clamp3(CInt(Math.Round(targetH * adj.SelectionYPercent / 100.0)), 0, targetH)
                Dim right = Clamp3(CInt(Math.Round(targetW * (adj.SelectionXPercent + adj.SelectionWidthPercent) / 100.0)), 0, targetW)
                Dim bottom = Clamp3(CInt(Math.Round(targetH * (adj.SelectionYPercent + adj.SelectionHeightPercent) / 100.0)), 0, targetH)
                If right <= left OrElse bottom <= top Then Return Nothing
                Dim mask = New SKBitmap(targetW, targetH, SKColorType.Alpha8, SKAlphaType.Premul)
                Dim mStride = mask.RowBytes
                Dim mBuf = New Byte(mStride * targetH - 1) {}
                For y = top To bottom - 1
                    Dim mRow = y * mStride
                    For x = left To right - 1
                        mBuf(mRow + x) = 255
                    Next
                Next
                Marshal.Copy(mBuf, 0, mask.GetPixels(), mBuf.Length)
                Return mask
            End If

            Return Nothing
        End Function

        ''' <summary>Nur der explizite Rezeptzustand begrenzt globale Anpassungen. HasActiveSelection
        ''' steuert ausschließlich die Editor-Überlagerung und darf das Rendering nie verändern.</summary>
        Private Shared Function SelectionScopeIsEnabled(adj As ImageAdjustments) As Boolean
            Return adj IsNot Nothing AndAlso adj.SelectionScopeEnabled
        End Function

        Private Shared Function Clamp3(value As Integer, lo As Integer, hi As Integer) As Integer
            Return Math.Max(lo, Math.Min(hi, value))
        End Function

        ''' <summary>Mischt <paramref name="adjusted"/> (angepasst) über <paramref name="baseline"/> (unverändert)
        ''' anhand der Alpha8-<paramref name="mask"/>: out = baseline·(255−m) + adjusted·m. Alle drei müssen
        ''' dieselben Maße haben. Fällt bei ungeeignetem Farbformat auf eine Kopie der BASELINE zurück.</summary>
        Private Shared Function CompositeSelectionScoped(baseline As SKBitmap, adjusted As SKBitmap, mask As SKBitmap) As SKBitmap
            Dim w = adjusted.Width, h = adjusted.Height
            Dim fast = CompositeSelectionScopedByRows(baseline, adjusted, mask)
            If fast IsNot Nothing Then Return fast
            Dim aStride As Integer, bStride As Integer
            Dim aBuf As Byte() = Nothing, bBuf As Byte() = Nothing
            If Not TryBorrowBgraBuffer(adjusted, aBuf, aStride) OrElse Not TryBorrowBgraBuffer(baseline, bBuf, bStride) Then
                ' Fallback-Richtung BASELINE, nicht adjusted: eine Kopie von
                ' adjusted machte die auswahl-skopierte Anpassung still GLOBAL - exakt der Bruch
                ' der Garantie aus ProcessBitmapBase ("darf niemals still auf eine globale
                ' Anpassung zurueckfallen"; der Masken-Decode-Fehlerfall dort nimmt ebenfalls die
                ' Baseline). Loggen statt schweigen - stiller Farbtyp-Rueckfall ist eine bekannte
                ' Fallenklasse dieses Projekts.
                DiagnosticLogService.LogAlways("ImageProcessor.SelectionScope",
                    $"composite skipped: non-BGRA pipeline bitmap adjusted={adjusted.ColorType} baseline={baseline.ColorType} - returning baseline")
                Return CloneBitmap(baseline)
            End If
            Dim mStride = mask.RowBytes
            Dim mBuf = New Byte(mStride * mask.Height - 1) {}
            Marshal.Copy(mask.GetPixels(), mBuf, 0, mBuf.Length)

            Dim outBuf = New Byte(aBuf.Length - 1) {}
            Dim maskW = mask.Width, maskH = mask.Height
            ForEachRow(w, h, Sub(y)
                                 Dim aRow = y * aStride, bRow = y * bStride, mRow = y * mStride
                                 For x = 0 To w - 1
                                     Dim ao = aRow + x * 4, bo = bRow + x * 4
                                     Dim m = If(x < maskW AndAlso y < maskH, CInt(mBuf(mRow + x)), 0)
                                     If m = 0 Then
                                         outBuf(ao) = bBuf(bo) : outBuf(ao + 1) = bBuf(bo + 1) : outBuf(ao + 2) = bBuf(bo + 2) : outBuf(ao + 3) = bBuf(bo + 3)
                                     ElseIf m >= 255 Then
                                         outBuf(ao) = aBuf(ao) : outBuf(ao + 1) = aBuf(ao + 1) : outBuf(ao + 2) = aBuf(ao + 2) : outBuf(ao + 3) = aBuf(ao + 3)
                                     Else
                                         Dim inv = 255 - m
                                         outBuf(ao) = CByte((CInt(aBuf(ao)) * m + CInt(bBuf(bo)) * inv) \ 255)
                                         outBuf(ao + 1) = CByte((CInt(aBuf(ao + 1)) * m + CInt(bBuf(bo + 1)) * inv) \ 255)
                                         outBuf(ao + 2) = CByte((CInt(aBuf(ao + 2)) * m + CInt(bBuf(bo + 2)) * inv) \ 255)
                                         outBuf(ao + 3) = CByte((CInt(aBuf(ao + 3)) * m + CInt(bBuf(bo + 3)) * inv) \ 255)
                                     End If
                                 Next
                             End Sub)

            Dim result = New SKBitmap(w, h, adjusted.ColorType, adjusted.AlphaType)
            CommitBgraBuffer(result, outBuf)
            Return result
        End Function

        ''' <summary>Dasselbe Mischen wie <see cref="CompositeSelectionScoped"/>, Zeile fuer Zeile direkt
        ''' zwischen den Bitmaps statt ueber Felder in Bildgroesse. Der alte Weg kopierte beide Bilder
        ''' und die Maske je einmal ganz in neue Felder auf dem Large Object Heap, legte ein viertes
        ''' fuer das Ergebnis an und kopierte es zurueck, alles seriell; nur die Rechnung lief parallel.
        ''' Hier holt jede Zeile ihre drei Ausschnitte in kleine Felder aus dem Pool, rechnet in das
        ''' Feld des angepassten Bildes hinein (jeder Wert haengt nur an derselben Stelle) und schreibt
        ''' die Zeile ins Ergebnis, parallel ueber alle Zeilen. Die Rechnung je Byte ist dieselbe,
        ''' das Ergebnis bytegleich (Pruefung "Maskenmischen zeilenweise ist bytegleich zum alten
        ''' Weg"). Nothing, wenn die Formate nicht passen; dann rechnet der alte Weg.</summary>
        Private Shared Function CompositeSelectionScopedByRows(baseline As SKBitmap, adjusted As SKBitmap, mask As SKBitmap) As SKBitmap
            If baseline Is Nothing OrElse adjusted Is Nothing OrElse mask Is Nothing Then Return Nothing
            If adjusted.ColorType <> SKColorType.Bgra8888 OrElse baseline.ColorType <> SKColorType.Bgra8888 Then Return Nothing
            If mask.ColorType <> SKColorType.Alpha8 Then Return Nothing
            Dim w = adjusted.Width, h = adjusted.Height
            If w <= 0 OrElse h <= 0 OrElse baseline.Width < w OrElse baseline.Height < h Then Return Nothing

            Dim result = New SKBitmap(w, h, adjusted.ColorType, adjusted.AlphaType)
            Dim adjustedPixels = adjusted.GetPixels(), baselinePixels = baseline.GetPixels()
            Dim maskPixels = mask.GetPixels(), resultPixels = result.GetPixels()
            Dim adjustedStride = adjusted.RowBytes, baselineStride = baseline.RowBytes
            Dim maskStride = mask.RowBytes, resultStride = result.RowBytes
            Dim maskW = mask.Width, maskH = mask.Height
            Dim rowBytes = w * 4
            Dim maskBytes = Math.Min(w, maskW)
            ForEachRow(w, h,
                Sub(y)
                    Dim aRow = PlanePool(Of Byte).Rent(rowBytes)
                    Dim bRow = PlanePool(Of Byte).Rent(rowBytes)
                    Dim mRow = PlanePool(Of Byte).Rent(Math.Max(1, w))
                    Try
                        Marshal.Copy(IntPtr.Add(adjustedPixels, y * adjustedStride), aRow, 0, rowBytes)
                        Marshal.Copy(IntPtr.Add(baselinePixels, y * baselineStride), bRow, 0, rowBytes)
                        ' Ausserhalb der Maske gilt 0, wie im alten Weg.
                        Dim covered = If(y < maskH, maskBytes, 0)
                        If covered > 0 Then Marshal.Copy(IntPtr.Add(maskPixels, y * maskStride), mRow, 0, covered)
                        For x = 0 To w - 1
                            Dim o = x * 4
                            Dim m = If(x < covered, CInt(mRow(x)), 0)
                            If m = 0 Then
                                aRow(o) = bRow(o) : aRow(o + 1) = bRow(o + 1) : aRow(o + 2) = bRow(o + 2) : aRow(o + 3) = bRow(o + 3)
                            ElseIf m < 255 Then
                                Dim inv = 255 - m
                                aRow(o) = CByte((CInt(aRow(o)) * m + CInt(bRow(o)) * inv) \ 255)
                                aRow(o + 1) = CByte((CInt(aRow(o + 1)) * m + CInt(bRow(o + 1)) * inv) \ 255)
                                aRow(o + 2) = CByte((CInt(aRow(o + 2)) * m + CInt(bRow(o + 2)) * inv) \ 255)
                                aRow(o + 3) = CByte((CInt(aRow(o + 3)) * m + CInt(bRow(o + 3)) * inv) \ 255)
                            End If
                            ' m >= 255: der angepasste Wert steht schon im Feld.
                        Next
                        Marshal.Copy(aRow, 0, IntPtr.Add(resultPixels, y * resultStride), rowBytes)
                    Finally
                        PlanePool(Of Byte).Return(aRow)
                        PlanePool(Of Byte).Return(bRow)
                        PlanePool(Of Byte).Return(mRow)
                    End Try
                End Sub)
            result.NotifyPixelsChanged()
            Return result
        End Function

        ''' <summary>Kopiert eine Region eines Bitmaps in ein eigenes Bitmap gleicher Art. Der
        ''' VORHER-Ausschnitt für <see cref="RestoreOutsideCoverage"/>: dort wird er wieder
        ''' eingeblendet, wo eine Auswahl den Strich nicht durchlässt.</summary>
        Friend Shared Function CopyRegion(source As SKBitmap, rect As SKRectI) As SKBitmap
            If source Is Nothing OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing
            Dim copy = New SKBitmap(rect.Width, rect.Height, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(copy)
                ' Src statt SrcOver: der Ausschnitt wird exakt uebernommen, Alpha eingeschlossen.
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    DrawBitmapShared(canvas, source,
                                      New SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                      New SKRect(0, 0, rect.Width, rect.Height), paint)
                End Using
            End Using
            Return copy
        End Function

        ''' <summary>Blendet den VORHER-Stand dort zurück, wo die Deckung nicht reicht:
        ''' out = vorher·(255−Deckung) + jetzt·Deckung, über die Region <paramref name="rect"/> von
        ''' <paramref name="target"/>. So bleibt ein gemalter oder radierter Strich auf eine Auswahl
        ''' begrenzt, OHNE dass die Zeichenroutine davon wissen muss - sie malt wie immer, und was
        ''' außerhalb liegt, wird danach zurückgenommen. Weiche Auswahlkanten laufen dadurch von
        ''' selbst mit.
        '''
        ''' <paramref name="before"/> und <paramref name="coverage"/> haben die Maße von
        ''' <paramref name="rect"/>. False, wenn das Farbformat nicht passt - der Aufrufer muss den
        ''' Zug dann verwerfen, denn der Strich stünde sonst ungebremst über der ganzen Fläche.</summary>
        Friend Shared Function RestoreOutsideCoverage(target As SKBitmap, before As SKBitmap,
                                                      coverage As SKBitmap, rect As SKRectI) As Boolean
            If target Is Nothing OrElse before Is Nothing OrElse coverage Is Nothing Then Return False
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            If before.Width <> rect.Width OrElse before.Height <> rect.Height Then Return False
            If coverage.Width <> rect.Width OrElse coverage.Height <> rect.Height Then Return False
            If coverage.ColorType <> SKColorType.Alpha8 Then Return False

            Dim bBuf As Byte() = Nothing, bStride As Integer
            If target.ColorType <> SKColorType.Bgra8888 OrElse Not TryBorrowBgraBuffer(before, bBuf, bStride) Then
                DiagnosticLogService.LogAlways("ImageProcessor.StrokeCoverage",
                    $"skipped: non-BGRA bitmap target={target.ColorType} before={before.ColorType}")
                Return False
            End If

            Dim cStride = coverage.RowBytes
            Dim cBuf = New Byte(cStride * coverage.Height - 1) {}
            Marshal.Copy(coverage.GetPixels(), cBuf, 0, cBuf.Length)

            ' NUR die Region anfassen: das Ziel ist das Arbeitsbild in voller Auflösung, ein
            ' Puffer darüber wären bei 45 Megapixeln 180 MB je Strich. Gelesen und geschrieben
            ' wird deshalb zeilenweise direkt im Bitmapspeicher.
            Dim targetPtr = target.GetPixels()
            Dim tStride = target.RowBytes
            Dim rowBytes = rect.Width * 4
            Dim left = rect.Left, top = rect.Top
            ForEachRow(rect.Width, rect.Height,
                       Sub(y)
                           Dim rowPtr = IntPtr.Add(targetPtr, (top + y) * tStride + left * 4)
                           Dim tBuf = New Byte(rowBytes - 1) {}
                           Marshal.Copy(rowPtr, tBuf, 0, rowBytes)
                           Dim bRow = y * bStride
                           Dim cRow = y * cStride
                           Dim changed = False
                           For x = 0 To rect.Width - 1
                               Dim m = CInt(cBuf(cRow + x))
                               If m >= 255 Then Continue For
                               changed = True
                               Dim toff = x * 4, boff = bRow + x * 4
                               If m = 0 Then
                                   tBuf(toff) = bBuf(boff) : tBuf(toff + 1) = bBuf(boff + 1)
                                   tBuf(toff + 2) = bBuf(boff + 2) : tBuf(toff + 3) = bBuf(boff + 3)
                               Else
                                   Dim inv = 255 - m
                                   tBuf(toff) = CByte((CInt(tBuf(toff)) * m + CInt(bBuf(boff)) * inv) \ 255)
                                   tBuf(toff + 1) = CByte((CInt(tBuf(toff + 1)) * m + CInt(bBuf(boff + 1)) * inv) \ 255)
                                   tBuf(toff + 2) = CByte((CInt(tBuf(toff + 2)) * m + CInt(bBuf(boff + 2)) * inv) \ 255)
                                   tBuf(toff + 3) = CByte((CInt(tBuf(toff + 3)) * m + CInt(bBuf(boff + 3)) * inv) \ 255)
                               End If
                           Next
                           If changed Then Marshal.Copy(tBuf, 0, rowPtr, rowBytes)
                       End Sub)
            Return True
        End Function

        ''' Für das Auswahlwerkzeug "Kopieren": rendert dieselbe voll bearbeitete Pipeline wie
        ''' SaveImage (Original decodiert + alle Anpassungen/Objekte gebacken), schneidet daraus
        ''' aber nur pixelRect aus und speichert das Ergebnis als eigenständige PNG-Datei -
        ''' Grundlage für ein neues, frei verschiebbares Bild-Objekt (AddImageAnnotationAt).
        ''' <paramref name="workingFull"/>: Arbeitsbild statt Datei-Decode (siehe SaveImage; Besitz wechselt hierher).
        Public Shared Function ExtractRegionToFile(sourcePath As String, adj As ImageAdjustments, pixelRect As SKRectI, targetPngPath As String,
                                                   Optional workingFull As SKBitmap = Nothing) As Boolean
            Try
                Dim renderAdj = adj
                Using original = If(workingFull, DecodeForRender(sourcePath, adj, renderAdj))
                    If original Is Nothing Then Return False
                    Using processed = ProcessBitmap(original, renderAdj)
                        Dim left = Math.Max(0, pixelRect.Left)
                        Dim top = Math.Max(0, pixelRect.Top)
                        Dim right = Math.Min(processed.Width, pixelRect.Right)
                        Dim bottom = Math.Min(processed.Height, pixelRect.Bottom)
                        Dim width = right - left
                        Dim height = bottom - top
                        If width <= 0 OrElse height <= 0 Then Return False

                        Using cropped = New SKBitmap(width, height, processed.ColorType, processed.AlphaType)
                            Using canvas = New SKCanvas(cropped)
                                DrawBitmapShared(canvas, processed, New SKRect(left, top, right, bottom), New SKRect(0, 0, width, height))
                            End Using
                            If Not SaveBitmapPng(cropped, targetPngPath) Then Return False
                        End Using
                    End Using
                End Using
                Return True
            Catch ex As Exception
                Return False
            End Try
        End Function

        ' ── Freie Selektion (Kern) ────────────────────────────────────────────────
        ' Grundbausteine für Lasso-/Zauberstab-Auswahl. Eine Maske ist ein Alpha8-Bitmap in der Größe
        ' des umschließenden Rechtecks: 255 = innerhalb der Auswahl, 0 = außerhalb. Alle Funktionen sind
        ' rein (Bitmap rein, Bitmap raus) und damit ohne laufenden Editor prüfbar.

        ''' <summary>Zauberstab: wählt ab dem Klickpunkt die zusammenhängende Fläche ähnlicher Farbe (4er-
        ''' Nachbarschaft, Toleranz 0..1 als maximaler Kanalabstand). Liefert eine Alpha8-Maske in der Größe
        ''' des umschließenden Rechtecks, oder Nothing. <paramref name="bounds"/> erhält dieses Rechteck in
        ''' Bildpixeln.
        '''
        ''' Verglichen wird die gerade Farbe wie beim magischen Radierer
        ''' (<see cref="BuildMagicEraseWeights"/>): ein ganz durchsichtiger Punkt hat keine Farbe und
        ''' gleicht nur anderen durchsichtigen. Sonst gaelte die leere Flaeche als Schwarz. Ein Klick
        ''' in die leere Flaeche waehlt deshalb nur diese.
        '''
        ''' <paramref name="confineRect"/> und <paramref name="confine"/> BEGRENZEN den Lauf auf eine
        ''' markierte Ebene: außerhalb des Rechtecks, und innerhalb dort, wo die Alpha8-Deckung nichts
        ''' hergibt, gilt jedes Pixel als abgelehnt. Gelesen wird weiterhin die fertige SZENE - das ist
        ''' die Farbe, die der Nutzer anklickt; ohne die Grenze lief die Füllung über die Ebenenkante
        ''' hinaus ins Foto weiter. Ein leeres Rechteck heißt „nicht begrenzen"; ein Rechteck ohne
        ''' Deckung begrenzt allein auf das Rechteck.</summary>
        Public Shared Function BuildMagicWandMask(image As SKBitmap, seedX As Integer, seedY As Integer,
                                                  tolerance As Single, ByRef bounds As SKRectI,
                                                  Optional confineRect As SKRectI = Nothing,
                                                  Optional confine As SKBitmap = Nothing) As SKBitmap
            bounds = SKRectI.Empty
            If image Is Nothing Then Return Nothing
            Dim w = image.Width, h = image.Height
            If seedX < 0 OrElse seedY < 0 OrElse seedX >= w OrElse seedY >= h Then Return Nothing

            ' Die Deckung EINMAL in ein verwaltetes Feld holen: die Schleife unten fragt sie je Pixel,
            ' und SkiaSharps GetPixel geht dabei jedes Mal durch P/Invoke.
            Dim confineActive = confineRect.Width > 0 AndAlso confineRect.Height > 0
            Dim confineBuf As Byte() = Nothing
            Dim confineStride = 0
            If confineActive AndAlso confine IsNot Nothing Then
                If confine.ColorType <> SKColorType.Alpha8 Then Return Nothing
                confineStride = confine.RowBytes
                Dim confineLength = confineStride * confine.Height
                If confineLength <= 0 OrElse confine.GetPixels() = IntPtr.Zero Then Return Nothing
                confineBuf = New Byte(confineLength - 1) {}
                Marshal.Copy(confine.GetPixels(), confineBuf, 0, confineLength)
            End If
            Dim confineWidth = If(confine Is Nothing, 0, confine.Width)
            Dim confineHeight = If(confine Is Nothing, 0, confine.Height)
            ' Der Klick selbst muss auf der Ebene liegen. Von einem Punkt daneben aus liefe die
            ' Füllung sofort gegen die Grenze und ergäbe eine Auswahl aus einem einzigen Pixel -
            ' „nichts gefunden" ist die ehrlichere Antwort.
            If confineActive Then
                If Not PointIsInsideConfine(seedX, seedY, confineRect, confineBuf, confineStride,
                                            confineWidth, confineHeight) Then Return Nothing
            End If

            ' ProcessBitmap bleibt ohne Objekt-Overlays meist Bgra8888, ApplyAnnotations liefert
            ' dagegen bewusst Rgba8888. Der Zauberstab muss beide Szenenformate lesen können; die
            ' frühere Bindung an TryBorrowBgraBuffer ließ ihn bei Bildern mit Objekten still mit
            ' Nothing aussteigen.
            Dim rIdx, gIdx, bIdx As Integer
            Select Case image.ColorType
                Case SKColorType.Bgra8888
                    bIdx = 0 : gIdx = 1 : rIdx = 2
                Case SKColorType.Rgba8888
                    rIdx = 0 : gIdx = 1 : bIdx = 2
                Case Else
                    Return Nothing
            End Select
            Dim stride = image.RowBytes
            Dim length = stride * h
            If length <= 0 OrElse image.GetPixels() = IntPtr.Zero Then Return Nothing
            Dim buf(length - 1) As Byte
            Marshal.Copy(image.GetPixels(), buf, 0, length)

            Dim tol = CInt(Math.Round(Clamp(tolerance, 0, 1) * 255))
            Dim seedO = seedY * stride + seedX * 4
            Dim sr = CInt(buf(seedO + rIdx)), sg = CInt(buf(seedO + gIdx)), sb = CInt(buf(seedO + bIdx))
            Dim hasAlpha = image.AlphaType <> SKAlphaType.Opaque
            Dim premul = image.AlphaType = SKAlphaType.Premul
            Dim redFirst = rIdx = 0
            Dim seedIsEmpty = hasAlpha AndAlso Not StraightColorAt(buf, seedO, redFirst, premul, sr, sg, sb)

            ' 0 = unbekannt, 1 = bereits eingereiht, 2 = verworfen, 3 = ausgewählt. Die frühere
            ' Boolean-Maske markierte nur Treffer; dasselbe noch ungeprüfte oder abgelehnte Pixel
            ' konnte deshalb von mehreren Nachbarn immer wieder auf den Stack gelangen.
            Dim state = New Byte(w * h - 1) {}
            Dim stack As New Stack(Of Integer)()
            Dim seedIndex = seedY * w + seedX
            stack.Push(seedIndex)
            state(seedIndex) = 1
            Dim minX = w, minY = h, maxX = -1, maxY = -1

            While stack.Count > 0
                Dim idx = stack.Pop()
                Dim x = idx Mod w, y = idx \ w
                If confineActive AndAlso Not PointIsInsideConfine(x, y, confineRect, confineBuf, confineStride,
                                                                  confineWidth, confineHeight) Then
                    state(idx) = 2
                    Continue While
                End If
                Dim o = y * stride + x * 4
                Dim pr = CInt(buf(o + rIdx)), pg = CInt(buf(o + gIdx)), pb = CInt(buf(o + bIdx))
                Dim isEmpty = hasAlpha AndAlso buf(o + 3) < 255 AndAlso
                              Not StraightColorAt(buf, o, redFirst, premul, pr, pg, pb)
                If isEmpty <> seedIsEmpty OrElse
                   (Not isEmpty AndAlso (Math.Abs(pr - sr) > tol OrElse
                                         Math.Abs(pg - sg) > tol OrElse
                                         Math.Abs(pb - sb) > tol)) Then
                    state(idx) = 2
                    Continue While
                End If
                state(idx) = 3
                If x < minX Then minX = x
                If x > maxX Then maxX = x
                If y < minY Then minY = y
                If y > maxY Then maxY = y
                If x > 0 AndAlso state(idx - 1) = 0 Then
                    state(idx - 1) = 1
                    stack.Push(idx - 1)
                End If
                If x < w - 1 AndAlso state(idx + 1) = 0 Then
                    state(idx + 1) = 1
                    stack.Push(idx + 1)
                End If
                If y > 0 AndAlso state(idx - w) = 0 Then
                    state(idx - w) = 1
                    stack.Push(idx - w)
                End If
                If y < h - 1 AndAlso state(idx + w) = 0 Then
                    state(idx + w) = 1
                    stack.Push(idx + w)
                End If
            End While

            If maxX < minX Then Return Nothing
            Dim bw = maxX - minX + 1, bh = maxY - minY + 1
            bounds = New SKRectI(minX, minY, maxX + 1, maxY + 1)

            Dim mask = New SKBitmap(bw, bh, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim mstride = mask.RowBytes
            Dim mbuf = New Byte(mstride * bh - 1) {}
            For y = 0 To bh - 1
                For x = 0 To bw - 1
                    If state((minY + y) * w + (minX + x)) = 3 Then mbuf(y * mstride + x) = 255
                Next
            Next
            Marshal.Copy(mbuf, 0, mask.GetPixels(), mbuf.Length)
            Return mask
        End Function

        ''' <summary>Erstellt eine weiche, NICHT zusammenhängende Farbbereichsmaske. Anders als der
        ''' Zauberstab trifft sie jede passende Farbe im Bild - genau das braucht man etwa für einen
        ''' blauen Himmel, der durch einen Baum unterbrochen ist. Durchsichtige Punkte entscheidet sie
        ''' wie der Zauberstab: verglichen wird die gerade Farbe, und ein ganz durchsichtiger Punkt
        ''' gleicht nur anderen durchsichtigen.</summary>
        ''' <param name="contiguous">Nur die zusammenhaengende Flaeche am Klickpunkt. Gerechnet wird
        ''' mit DERSELBEN Aehnlichkeit wie sonst, begrenzt wird erst danach - der Regler bedeutet in
        ''' beiden Faellen dasselbe, und der Uebergang wirkt auch hier.</param>
        ''' <param name="confineRect">Huelle der markierten Ebene; leer heisst unbegrenzt. Wie beim
        ''' Zauberstab: der Klick muss auf der Ebene liegen, und nur was auf ihr liegt, zaehlt.</param>
        Public Shared Function BuildColorRangeMask(image As SKBitmap, seedX As Integer, seedY As Integer,
                                                   tolerancePct As Double, featherPct As Double,
                                                   ByRef bounds As SKRectI,
                                                   Optional contiguous As Boolean = False,
                                                   Optional confineRect As SKRectI = Nothing,
                                                   Optional confine As SKBitmap = Nothing) As SKBitmap
            bounds = SKRectI.Empty
            If image Is Nothing OrElse seedX < 0 OrElse seedY < 0 OrElse seedX >= image.Width OrElse seedY >= image.Height Then Return Nothing
            Dim rIdx, gIdx, bIdx As Integer
            If image.ColorType = SKColorType.Bgra8888 Then
                bIdx = 0 : gIdx = 1 : rIdx = 2
            ElseIf image.ColorType = SKColorType.Rgba8888 Then
                rIdx = 0 : gIdx = 1 : bIdx = 2
            Else
                Return Nothing
            End If
            Dim stride = image.RowBytes, raw(stride * image.Height - 1) As Byte
            Marshal.Copy(image.GetPixels(), raw, 0, raw.Length)
            Dim seed = seedY * stride + seedX * 4
            Dim hasAlpha = image.AlphaType <> SKAlphaType.Opaque
            Dim premul = image.AlphaType = SKAlphaType.Premul
            Dim redFirst = rIdx = 0
            Dim seedRed = CInt(raw(seed + rIdx)), seedGreen = CInt(raw(seed + gIdx)), seedBlue = CInt(raw(seed + bIdx))
            Dim seedIsEmpty = hasAlpha AndAlso Not StraightColorAt(raw, seed, redFirst, premul, seedRed, seedGreen, seedBlue)
            Dim sr = CDbl(seedRed), sg = CDbl(seedGreen), sb = CDbl(seedBlue)
            ' RGB-Abstand ist für eine Auswahl bewusst auf 0..100 normiert. Die weiche Zone sitzt
            ' ausserhalb der harten Toleranz, damit 0 wirklich nur die angeklickte Farbe trifft.
            '
            ' DER REGLER GEHT QUADRATISCH IN DEN ABSTAND, nicht linear. An vier Fotos gemessen lag
            ' linear der ganze nutzbare Bereich zwischen 5 und 25: dort sprang die gefasste Flaeche
            ' von wenigen Prozent auf ueber 80, und die oberen zwei Drittel des Reglers taten nichts
            ' mehr (Nutzerbefund). Quadratisch liegt derselbe Uebergang etwa in der Mitte
            ' des Wegs und ist ueber rund 30 Reglerpunkte gestreckt. Der Wert selbst bleibt, was er
            ' war - die Kennlinie sitzt hier an EINER Stelle und nicht in den Aufrufern.
            Dim norm = Math.Max(0.0, Math.Min(100.0, tolerancePct)) / 100.0
            Dim hard = norm * norm * 441.6729559
            Dim soft = Math.Max(1.0, Math.Min(100.0, featherPct)) / 100.0 * 220.8364779
            Dim output = New SKBitmap(image.Width, image.Height, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim outStride = output.RowBytes, data(outStride * image.Height - 1) As Byte
            ' ZEILENWEISE PARALLEL, wie die Helligkeitsauswahl daneben: je Bildpunkt ein
            ' Farbabstand mit Wurzel und eine weiche Kennlinie - bei 24 Megapixeln gemessen 134 ms
            ' auf einem Kern, waehrend man die Toleranz zieht. Jede Zeile schreibt nur in ihren
            ' eigenen Abschnitt und sammelt ihre eigene Huelle.
            Dim rowMinX(image.Height - 1) As Integer
            Dim rowMaxX(image.Height - 1) As Integer
            ForEachRow(image.Width, image.Height,
                Sub(y As Integer)
                    Dim row = y * stride, outRow = y * outStride
                    Dim zMin = image.Width, zMax = -1
                    For x = 0 To image.Width - 1
                        Dim p = row + x * 4
                        Dim pr = CInt(raw(p + rIdx)), pg = CInt(raw(p + gIdx)), pb = CInt(raw(p + bIdx))
                        Dim isEmpty = hasAlpha AndAlso raw(p + 3) < 255 AndAlso
                                      Not StraightColorAt(raw, p, redFirst, premul, pr, pg, pb)
                        Dim dr = pr - sr, dg = pg - sg, db = pb - sb
                        Dim distance = Math.Sqrt(dr * dr + dg * dg + db * db)
                        Dim a As Double
                        If isEmpty OrElse seedIsEmpty Then
                            a = If(isEmpty AndAlso seedIsEmpty, 255.0, 0.0)
                        ElseIf distance <= hard Then
                            a = 255
                        ElseIf distance >= hard + soft Then
                            a = 0
                        Else
                            Dim t = (distance - hard) / soft
                            a = (1.0 - t * t * (3.0 - 2.0 * t)) * 255.0
                        End If
                        If a >= 1 Then
                            data(outRow + x) = CByte(Math.Round(a))
                            If x < zMin Then zMin = x
                            If x > zMax Then zMax = x
                        End If
                    Next
                    rowMinX(y) = zMin : rowMaxX(y) = zMax
                End Sub)
            Dim minX = image.Width, minY = image.Height, maxX = -1, maxY = -1
            For y = 0 To image.Height - 1
                If rowMaxX(y) < rowMinX(y) Then Continue For
                If rowMinX(y) < minX Then minX = rowMinX(y)
                If rowMaxX(y) > maxX Then maxX = rowMaxX(y)
                If y < minY Then minY = y
                If y > maxY Then maxY = y
            Next
            If maxX < minX Then output.Dispose() : Return Nothing

            If confineRect.Width > 0 AndAlso confineRect.Height > 0 Then
                ' Der Klickpunkt hat immer volle Deckung (Abstand null). Ist er nach dem Begrenzen
                ' weg, lag er neben der Ebene - dann findet der Klick nichts, wie beim Zauberstab.
                Dim confined As SKRectI
                If Not ConfineMaskBytes(data, outStride, image.Width, image.Height, confineRect, confine, confined) OrElse
                   data(seedY * outStride + seedX) = 0 Then
                    output.Dispose()
                    Return Nothing
                End If
                minX = confined.Left : minY = confined.Top : maxX = confined.Right - 1 : maxY = confined.Bottom - 1
            End If

            If contiguous Then
                ' Flutfuellung ueber alles, was ueberhaupt Deckung hat - vom Klickpunkt aus, vier
                ' Nachbarn. Was von dort nicht erreichbar ist, faellt weg; die weiche Zone am Rand
                ' bleibt erhalten, weil sie mitgeflutet wird.
                Dim seedIndex = seedY * outStride + seedX
                If data(seedIndex) = 0 Then output.Dispose() : Return Nothing
                Dim reached(data.Length - 1) As Byte
                Dim stack As New Stack(Of Integer)()
                stack.Push(seedIndex)
                reached(seedIndex) = 1
                Dim cMinX = image.Width, cMinY = image.Height, cMaxX = -1, cMaxY = -1
                While stack.Count > 0
                    Dim idx = stack.Pop()
                    Dim py = idx \ outStride
                    Dim px = idx - py * outStride
                    If px < cMinX Then cMinX = px
                    If px > cMaxX Then cMaxX = px
                    If py < cMinY Then cMinY = py
                    If py > cMaxY Then cMaxY = py
                    If px > 0 AndAlso reached(idx - 1) = 0 AndAlso data(idx - 1) > 0 Then
                        reached(idx - 1) = 1 : stack.Push(idx - 1)
                    End If
                    If px < image.Width - 1 AndAlso reached(idx + 1) = 0 AndAlso data(idx + 1) > 0 Then
                        reached(idx + 1) = 1 : stack.Push(idx + 1)
                    End If
                    If py > 0 AndAlso reached(idx - outStride) = 0 AndAlso data(idx - outStride) > 0 Then
                        reached(idx - outStride) = 1 : stack.Push(idx - outStride)
                    End If
                    If py < image.Height - 1 AndAlso reached(idx + outStride) = 0 AndAlso data(idx + outStride) > 0 Then
                        reached(idx + outStride) = 1 : stack.Push(idx + outStride)
                    End If
                End While
                For i = 0 To data.Length - 1
                    If reached(i) = 0 Then data(i) = 0
                Next
                If cMaxX < cMinX Then output.Dispose() : Return Nothing
                minX = cMinX : minY = cMinY : maxX = cMaxX : maxY = cMaxY
            End If

            Marshal.Copy(data, 0, output.GetPixels(), data.Length)
            bounds = New SKRectI(minX, minY, maxX + 1, maxY + 1)
            Return output
        End Function

        ''' <summary>Erstellt eine Luminanzbereichsmaske mit zwei weichen Grenzen. 0 ist schwarz,
        ''' 100 weiß; die Maske berücksichtigt alle Bildbereiche, nicht nur eine zusammenhängende Fläche.
        ''' Beurteilt wird die gerade Farbe wie beim Zauberstab. Ein ganz durchsichtiger Punkt hat keine
        ''' Helligkeit und gehört nie zum Bereich, auch nicht ab 0: sonst gaelte die leere Flaeche als
        ''' Schwarz.</summary>
        Public Shared Function BuildLuminanceRangeMask(image As SKBitmap, fromPct As Double, toPct As Double,
                                                       featherPct As Double, ByRef bounds As SKRectI) As SKBitmap
            bounds = SKRectI.Empty
            If image Is Nothing Then Return Nothing
            Dim rIdx, gIdx, bIdx As Integer
            If image.ColorType = SKColorType.Bgra8888 Then
                bIdx = 0 : gIdx = 1 : rIdx = 2
            ElseIf image.ColorType = SKColorType.Rgba8888 Then
                rIdx = 0 : gIdx = 1 : bIdx = 2
            Else
                Return Nothing
            End If
            Dim low = Math.Max(0.0, Math.Min(100.0, Math.Min(fromPct, toPct))) / 100.0
            Dim high = Math.Max(0.0, Math.Min(100.0, Math.Max(fromPct, toPct))) / 100.0
            Dim feather = Math.Max(0.0, Math.Min(50.0, featherPct)) / 100.0
            Dim stride = image.RowBytes, raw(stride * image.Height - 1) As Byte
            Marshal.Copy(image.GetPixels(), raw, 0, raw.Length)
            Dim output = New SKBitmap(image.Width, image.Height, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim outStride = output.RowBytes, data(outStride * image.Height - 1) As Byte
            ' ZEILENWEISE PARALLEL: je Bildpunkt eine Helligkeit aus drei Kanaelen und eine
            ' Kennlinie - bei 24 Megapixeln gemessen 223 ms auf einem Kern, und das waehrend man
            ' den Regler zieht. Jede Zeile schreibt nur in ihren eigenen Abschnitt von "data" und
            ' merkt sich ihre eigene Huelle; zusammengefasst wird danach der Reihe nach.
            Dim rowMinX(image.Height - 1) As Integer
            Dim rowMaxX(image.Height - 1) As Integer
            Dim hasAlpha = image.AlphaType <> SKAlphaType.Opaque
            Dim premul = image.AlphaType = SKAlphaType.Premul
            Dim redFirst = rIdx = 0
            ForEachRow(image.Width, image.Height,
                Sub(y As Integer)
                    Dim row = y * stride, outRow = y * outStride
                    Dim zMin = image.Width, zMax = -1
                    For x = 0 To image.Width - 1
                        Dim p = row + x * 4
                        Dim pr = CInt(raw(p + rIdx)), pg = CInt(raw(p + gIdx)), pb = CInt(raw(p + bIdx))
                        If hasAlpha AndAlso raw(p + 3) < 255 AndAlso
                           Not StraightColorAt(raw, p, redFirst, premul, pr, pg, pb) Then Continue For
                        Dim l = (0.2126 * pr + 0.7152 * pg + 0.0722 * pb) / 255.0
                        Dim a As Double
                        If l < low Then
                            a = If(feather = 0, 0, Math.Max(0, 1 - (low - l) / feather))
                        ElseIf l > high Then
                            a = If(feather = 0, 0, Math.Max(0, 1 - (l - high) / feather))
                        Else
                            a = 1
                        End If
                        If a > 0 Then
                            data(outRow + x) = CByte(Math.Round(a * 255))
                            If x < zMin Then zMin = x
                            If x > zMax Then zMax = x
                        End If
                    Next
                    rowMinX(y) = zMin : rowMaxX(y) = zMax
                End Sub)
            Dim minX = image.Width, minY = image.Height, maxX = -1, maxY = -1
            For y = 0 To image.Height - 1
                If rowMaxX(y) < rowMinX(y) Then Continue For
                If rowMinX(y) < minX Then minX = rowMinX(y)
                If rowMaxX(y) > maxX Then maxX = rowMaxX(y)
                If y < minY Then minY = y
                If y > maxY Then maxY = y
            Next
            If maxX < minX Then output.Dispose() : Return Nothing
            Marshal.Copy(data, 0, output.GetPixels(), data.Length)
            bounds = New SKRectI(minX, minY, maxX + 1, maxY + 1)
            Return output
        End Function

        ''' <summary>Begrenzt eine bildgroße Alpha8-Maske auf die markierte Ebene: was nicht auf ihr
        ''' liegt, wird null, und <paramref name="bounds"/> ist danach die Hülle des Rests. False
        ''' heißt: auf der Ebene bleibt nichts übrig.
        '''
        ''' Für die Auswahlwege, die das ganze Bild auf einmal bewerten (Farbbereich, Helligkeit,
        ''' Tiefe, Objektauswahl). Der Zauberstab begrenzt schon beim Fluten und braucht das nicht.
        ''' Dieselbe Regel wie dort: ein halb durchsichtiger Rand der Ebene zählt dazu.</summary>
        Public Shared Function ConfineMaskToCoverage(mask As SKBitmap, confineRect As SKRectI, confine As SKBitmap,
                                                     ByRef bounds As SKRectI) As Boolean
            bounds = SKRectI.Empty
            If mask Is Nothing OrElse mask.ColorType <> SKColorType.Alpha8 Then Return False
            Dim stride As Integer
            Dim data = ReadMaskBytes(mask, stride)
            If Not ConfineMaskBytes(data, stride, mask.Width, mask.Height, confineRect, confine, bounds) Then Return False
            Marshal.Copy(data, 0, mask.GetPixels(), data.Length)
            Return True
        End Function

        ''' <summary>Der Kern von <see cref="ConfineMaskToCoverage"/> auf dem verwalteten Feld, damit
        ''' der Farbbereich VOR seiner Flutfüllung begrenzen kann: sonst liefe die zusammenhängende
        ''' Fläche außen um die Ebene herum und käme an anderer Stelle wieder auf sie zurück.</summary>
        Private Shared Function ConfineMaskBytes(data As Byte(), stride As Integer, width As Integer, height As Integer,
                                                 confineRect As SKRectI, confine As SKBitmap,
                                                 ByRef bounds As SKRectI) As Boolean
            bounds = SKRectI.Empty
            If confineRect.Width <= 0 OrElse confineRect.Height <= 0 Then Return False
            Dim confineBuf As Byte() = Nothing
            Dim confineStride = 0
            If confine IsNot Nothing Then
                If confine.ColorType <> SKColorType.Alpha8 OrElse confine.GetPixels() = IntPtr.Zero Then Return False
                confineBuf = ReadMaskBytes(confine, confineStride)
            End If
            Dim confineWidth = If(confine Is Nothing, 0, confine.Width)
            Dim confineHeight = If(confine Is Nothing, 0, confine.Height)
            Dim left = Math.Max(0, Math.Min(width, confineRect.Left))
            Dim right = Math.Max(left, Math.Min(width, confineRect.Right))
            Dim minX = width, minY = height, maxX = -1, maxY = -1
            For y = 0 To height - 1
                Dim row = y * stride
                If y < confineRect.Top OrElse y >= confineRect.Bottom Then
                    Array.Clear(data, row, width)
                    Continue For
                End If
                ' Links und rechts der Hülle liegt sicher nichts von der Ebene; nur dazwischen muss
                ' die Deckung gefragt werden.
                Array.Clear(data, row, left)
                Array.Clear(data, row + right, width - right)
                For x = left To right - 1
                    If data(row + x) = 0 Then Continue For
                    If Not PointIsInsideConfine(x, y, confineRect, confineBuf, confineStride,
                                                confineWidth, confineHeight) Then
                        data(row + x) = 0
                        Continue For
                    End If
                    If x < minX Then minX = x
                    If x > maxX Then maxX = x
                    If y < minY Then minY = y
                    If y > maxY Then maxY = y
                Next
            Next
            If maxX < minX Then Return False
            bounds = New SKRectI(minX, minY, maxX + 1, maxY + 1)
            Return True
        End Function

        ''' <summary>Liegt dieser Bildpunkt auf der Ebene, auf die begrenzt wird? Ohne Deckung
        ''' entscheidet allein das Rechteck; mit Deckung zusätzlich, ob dort überhaupt etwas von der
        ''' Ebene liegt. Ein halb durchsichtiger Rand zählt dazu - abgeschnitten wird erst bei
        ''' vollständiger Durchsichtigkeit, sonst franste die Auswahl an weichen Kanten aus.</summary>
        Private Shared Function PointIsInsideConfine(x As Integer, y As Integer, confineRect As SKRectI,
                                                     confineBuf As Byte(), confineStride As Integer,
                                                     confineWidth As Integer, confineHeight As Integer) As Boolean
            If x < confineRect.Left OrElse y < confineRect.Top OrElse
               x >= confineRect.Right OrElse y >= confineRect.Bottom Then Return False
            If confineBuf Is Nothing Then Return True
            Dim lx = x - confineRect.Left, ly = y - confineRect.Top
            If lx < 0 OrElse ly < 0 OrElse lx >= confineWidth OrElse ly >= confineHeight Then Return False
            Return confineBuf(ly * confineStride + lx) > 0
        End Function

        Private Shared Function ReadMaskBytes(mask As SKBitmap, ByRef stride As Integer) As Byte()
            stride = mask.RowBytes
            Dim mbuf = New Byte(stride * mask.Height - 1) {}
            Marshal.Copy(mask.GetPixels(), mbuf, 0, mbuf.Length)
            Return mbuf
        End Function

        ''' <summary>Schneidet <paramref name="source"/> mit der Maske aus: RGB bleibt, Alpha wird mit dem
        ''' Masken-Alpha multipliziert (außerhalb der Maske also transparent). Gleiche Größe vorausgesetzt.
        ''' Ergebnis ist Unpremul - passend für die PNG-Ausgabe.</summary>
        Public Shared Function ApplyMaskCutout(source As SKBitmap, mask As SKBitmap) As SKBitmap
            Return ApplyMaskCutoutCore(source, mask, inverted:=False)
        End Function

        ''' <summary>Umkehrung von <see cref="ApplyMaskCutout"/> für "Löschen/Freistellen": innerhalb der
        ''' Maske wird das Bild transparent, außerhalb bleibt es erhalten.</summary>
        Public Shared Function ApplyMaskErase(source As SKBitmap, mask As SKBitmap) As SKBitmap
            Return ApplyMaskCutoutCore(source, mask, inverted:=True)
        End Function

        ''' <summary>Der gemeinsame Kern beider Maskenschnitte. <paramref name="inverted"/> dreht nur um,
        ''' welche Seite der Maske durchlässt.
        '''
        ''' Das RGB bleibt unangetastet, nur das Alpha wird mit dem Masken-Alpha multipliziert. Das Ziel
        ''' ist UNPREMUL (so will es die PNG-Ausgabe) - dorthin schreibt SetPixel die Farbe unverändert,
        ''' es wird hier also NICHT premultipliziert. Die Quelle ist dagegen meist premultipliziert und
        ''' muss beim Lesen zurückgerechnet werden, genau wie GetPixel es täte.</summary>
        Private Shared Function ApplyMaskCutoutCore(source As SKBitmap, mask As SKBitmap,
                                                    inverted As Boolean) As SKBitmap
            Dim w = source.Width, h = source.Height
            Dim result = New SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul)
            Dim mstride As Integer
            Dim mbuf = ReadMaskBytes(mask, mstride)
            Dim maskW = mask.Width, maskH = mask.Height

            Dim srcBuf As Byte() = Nothing
            Dim sStride, ri, gi, bi, ai As Integer
            If TryBorrowRgbaLikeBuffer(source, srcBuf, sStride, ri, gi, bi, ai) Then
                Dim premultiplied = (source.AlphaType = SKAlphaType.Premul)
                Dim dStride = result.RowBytes
                Dim dstBuf = New Byte(dStride * h - 1) {}
                ForEachRow(w, h,
                    Sub(y)
                        Dim so = y * sStride
                        Dim dof = y * dStride
                        Dim mo = y * mstride
                        For x = 0 To w - 1
                            Dim o = so + x * 4
                            Dim a = srcBuf(o + ai)
                            Dim cr = srcBuf(o + ri), cg = srcBuf(o + gi), cb = srcBuf(o + bi)
                            If premultiplied Then
                                cr = UnpremultiplyByte(cr, a)
                                cg = UnpremultiplyByte(cg, a)
                                cb = UnpremultiplyByte(cb, a)
                            End If
                            Dim m = If(x < maskW AndAlso y < maskH, CInt(mbuf(mo + x)), 0)
                            If inverted Then m = 255 - m
                            Dim outAlpha = CByte(CInt(a) * m \ 255)
                            Dim d = dof + x * 4
                            ' Ziel ist Bgra8888, deshalb hier fest B, G, R, A.
                            If outAlpha = 0 Then
                                ' SetPixel NULLT bei Alpha 0 auch die Farbkanaele - gemessen an allen
                                ' 65536 Kombinationen. Ohne diesen Zweig bliebe hinter vollstaendig
                                ' ausmaskierten Stellen die alte Farbe stehen; sichtbar wird das erst,
                                ' wenn jemand das PNG spaeter weiterverarbeitet.
                                dstBuf(d) = 0
                                dstBuf(d + 1) = 0
                                dstBuf(d + 2) = 0
                                dstBuf(d + 3) = 0
                            Else
                                dstBuf(d) = cb
                                dstBuf(d + 1) = cg
                                dstBuf(d + 2) = cr
                                dstBuf(d + 3) = outAlpha
                            End If
                        Next
                    End Sub)
                Marshal.Copy(dstBuf, 0, result.GetPixels(), dstBuf.Length)
                Return result
            End If

            ' Rückfall für Farbtypen, die der Puffer nicht abdeckt.
            For y = 0 To h - 1
                For x = 0 To w - 1
                    Dim c = source.GetPixel(x, y)
                    Dim m = If(x < maskW AndAlso y < maskH, CInt(mbuf(y * mstride + x)), 0)
                    If inverted Then m = 255 - m
                    result.SetPixel(x, y, New SKColor(c.Red, c.Green, c.Blue, CByte(CInt(c.Alpha) * m \ 255)))
                Next
            Next
            Return result
        End Function

        ''' <summary>Füllt die Maske mit einer einzelnen Farbe (Alpha = Farb-Alpha × Masken-Alpha). Grundlage
        ''' für "Auswahl mit Farbe füllen".</summary>
        Public Shared Function RenderMaskedFill(mask As SKBitmap, colorHex As String) As SKBitmap
            Return RenderMaskedFill(mask, colorHex, "Solid", "", 0, False)
        End Function

        ''' <summary>Füllt die Maske mit Vollfarbe oder Verlauf (Alpha = Füll-Alpha × Masken-Alpha).
        ''' Grundlage für "Auswahl füllen", inklusive weicher Rechteckkante.</summary>
        Public Shared Function RenderMaskedFill(mask As SKBitmap, colorHex As String, fillKind As String,
                                                color2Hex As String, gradientAngleDegrees As Single,
                                                gradientInverted As Boolean) As SKBitmap
            Return RenderMaskedFill(mask, colorHex, GradientFillSpec.Create(fillKind, colorHex, color2Hex, "", gradientAngleDegrees,
                                                                            gradientInverted, 100, 0, 0, ""))
        End Function

        ''' <summary>Wie oben, mit dem vollstaendigen Verlauf (Nothing = Vollfarbe aus colorHex).</summary>
        Public Shared Function RenderMaskedFill(mask As SKBitmap, colorHex As String, gradient As GradientFillSpec) As SKBitmap
            Dim col = ParseColor(colorHex, SKColors.White)
            Dim w = mask.Width, h = mask.Height
            Dim fill = New SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul)
            Using canvas = New SKCanvas(fill)
                canvas.Clear(SKColors.Transparent)
                Dim rect = New SKRect(0, 0, w, h)
                If gradient IsNot Nothing Then
                    Using shader = CreateFillGradientShader(rect, gradient)
                        Using paint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                            canvas.DrawRect(rect, paint)
                        End Using
                    End Using
                Else
                    Using paint = New SKPaint With {.Color = col, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                        canvas.DrawRect(rect, paint)
                    End Using
                End If
            End Using

            Try
                Return ApplyMaskCutout(fill, mask)
            Finally
                fill.Dispose()
            End Try
        End Function

        ''' <summary>Rendert die LUMINANZ einer Füllung (Vollfarbe/Verlauf/radial) als dichten w×h-Byte-Puffer
        ''' (0..255): Schwarz → 0, Weiß → 255, Verlauf → Rampe. Kern für die deklarative Masken-Abstufung -
        ''' die Luminanz stuft, WIE STARK die Anpassung einer Masken-Ebene je Bereich wirkt.</summary>
        Friend Shared Function ComputeFillLuminance(w As Integer, h As Integer, fillKind As String, colorHex As String,
                                                    color2Hex As String, gradientAngleDegrees As Single,
                                                    gradientInverted As Boolean) As Byte()
            Return ComputeFillLuminance(w, h, colorHex, GradientFillSpec.Create(fillKind, colorHex, color2Hex, "", gradientAngleDegrees,
                                                                                gradientInverted, 100, 0, 0, ""))
        End Function

        ''' <summary>Wie oben, mit dem vollstaendigen Verlauf (Nothing = Vollfarbe aus colorHex).</summary>
        Friend Shared Function ComputeFillLuminance(w As Integer, h As Integer, colorHex As String, gradient As GradientFillSpec) As Byte()
            If w <= 0 OrElse h <= 0 Then Return Nothing
            Dim col = ParseColor(colorHex, SKColors.White)
            Using fill = New SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul)
                Using canvas = New SKCanvas(fill)
                    canvas.Clear(SKColors.Transparent)
                    Dim rect = New SKRect(0, 0, w, h)
                    If gradient IsNot Nothing Then
                        Using shader = CreateFillGradientShader(rect, gradient)
                            Using paint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                                canvas.DrawRect(rect, paint)
                            End Using
                        End Using
                    Else
                        Using paint = New SKPaint With {.Color = col, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                            canvas.DrawRect(rect, paint)
                        End Using
                    End If
                End Using
                Dim fillStride = fill.RowBytes
                Dim fillBuf = New Byte(fillStride * h - 1) {}
                Marshal.Copy(fill.GetPixels(), fillBuf, 0, fillBuf.Length)
                Dim lum = New Byte(w * h - 1) {}
                For y = 0 To h - 1
                    Dim fRow = y * fillStride, lRow = y * w
                    For x = 0 To w - 1
                        Dim o = fRow + x * 4
                        ' Bgra8888 (Unpremul): 0=B, 1=G, 2=R, 3=A. Deckung = Luminanz (Rec.601) × EIGEN-ALPHA.
                        ' Der Alpha-Anteil MUSS mitzählen: die Standard-Füllfarbe ist "#00FFFFFF" (transparentes
                        ' WEISS). Ohne Alpha ergäbe sie Luminanz 255 = überall volle Deckung, ein Verlauf von
                        ' "transparent" nach Weiß wäre also flach und stufte gar nichts ab
                        ' ("auf der Maske wirkt die Füllung nicht als Deckungsverlauf").
                        Dim l = fillBuf(o + 2) * 0.299 + fillBuf(o + 1) * 0.587 + fillBuf(o) * 0.114
                        lum(lRow + x) = CByte(Math.Round(l * fillBuf(o + 3) / 255.0))
                    Next
                Next
                Return lum
            End Using
        End Function

        ''' <summary>Multipliziert die LUMINANZ einer Füllung in eine vorhandene Alpha8-Maske. Weiterhin genutzt
        ''' für die headless-Diagnose; der interaktive Weg speichert die Füllung deklarativ auf der Ebene.</summary>
        Public Shared Function RenderMaskFilledWithGradient(mask As SKBitmap, colorHex As String, fillKind As String,
                                                            color2Hex As String, gradientAngleDegrees As Single,
                                                            gradientInverted As Boolean) As SKBitmap
            Return RenderMaskFilledWithGradient(mask, colorHex, GradientFillSpec.Create(fillKind, colorHex, color2Hex, "",
                                                                                         gradientAngleDegrees, gradientInverted, 100, 0, 0, ""))
        End Function

        ''' <summary>Die Abstufung durch die Fuellung einer Ebene, mit allen Verlaufseinstellungen.</summary>
        Public Shared Function RenderMaskFilledWithGradient(mask As SKBitmap, layer As MaskedAdjustmentLayer) As SKBitmap
            If layer Is Nothing Then Return Nothing
            Return RenderMaskFilledWithGradient(mask, layer.FillColor, GradientFillSpec.FromLayer(layer))
        End Function

        Private Shared Function RenderMaskFilledWithGradient(mask As SKBitmap, colorHex As String, gradient As GradientFillSpec) As SKBitmap
            If mask Is Nothing OrElse mask.Width <= 0 OrElse mask.Height <= 0 Then Return Nothing
            Dim w = mask.Width, h = mask.Height
            Dim lum = ComputeFillLuminance(w, h, colorHex, gradient)
            If lum Is Nothing Then Return Nothing
            Dim mStride = mask.RowBytes
            Dim mBuf = New Byte(mStride * h - 1) {}
            Marshal.Copy(mask.GetPixels(), mBuf, 0, mBuf.Length)
            Dim result = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim rStride = result.RowBytes
            Dim rBuf = New Byte(rStride * h - 1) {}
            For y = 0 To h - 1
                Dim mRow = y * mStride, rRow = y * rStride, lRow = y * w
                For x = 0 To w - 1
                    rBuf(rRow + x) = CByte(CInt(mBuf(mRow + x)) * CInt(lum(lRow + x)) \ 255)
                Next
            Next
            Marshal.Copy(rBuf, 0, result.GetPixels(), rBuf.Length)
            Return result
        End Function

        Public Shared Function RenderMaskedFillToFile(mask As SKBitmap, colorHex As String, fillKind As String,
                                                      color2Hex As String, gradientAngleDegrees As Single,
                                                      gradientInverted As Boolean, targetPngPath As String) As Boolean
            Try
                If mask Is Nothing Then Return False
                Using filled = RenderMaskedFill(mask, colorHex, fillKind, color2Hex, gradientAngleDegrees, gradientInverted)
                    Return SaveBitmapPng(filled, targetPngPath)
                End Using
            Catch ex As Exception
                Return False
            End Try
        End Function

        Public Shared Function RenderMaskedFillToFile(mask As SKBitmap, colorHex As String, targetPngPath As String) As Boolean
            Try
                If mask Is Nothing Then Return False
                Using filled = RenderMaskedFill(mask, colorHex)
                    Return SaveBitmapPng(filled, targetPngPath)
                End Using
            Catch ex As Exception
                Return False
            End Try
        End Function

        ''' Die Datei einer Ebene: sie bleibt liegen und wandert beim Speichern ins Buendel.
        Private Shared Function SaveBitmapPng(bmp As SKBitmap, targetPngPath As String) As Boolean
            Using data = PngEncoder.Encode(bmp, PngPurpose.Stored)
                If data Is Nothing Then Return False
                WriteFileAtomic(targetPngPath, Sub(fs) data.SaveTo(fs))
            End Using
            Return True
        End Function

        ''' <summary>Der gerechnete Ausschnitt als BITMAP statt als Datei: dieselbe Kette wie
        ''' <see cref="ExtractRegionToFile"/> und <see cref="ExtractRegionToFileMasked"/>, mit Maske
        ''' freigestellt, ohne sie leer gelassen.
        '''
        ''' Für das Kopieren im Editor. Dort ging der Ausschnitt bisher als PNG auf die Platte und
        ''' wurde danach zweimal wieder dekodiert, einmal für die Zwischenablage, einmal für die
        ''' Ebene. Wer das Bitmap hat, kann es gleich in den Ebenenspeicher legen und die Datei
        ''' schnell schreiben (EditorViewModel.WriteObjectPaintFile).
        '''
        ''' Das Ergebnis ist IMMER Bgra8888 vormultipliziert, das Format, in dem ein PNG wieder
        ''' dekodiert wird. Speicher und Datei müssen dasselbe Bild sein (ObjectImageMemory).
        ''' Läuft auf jedem Faden: es liest nur, was ihm übergeben wird.</summary>
        ''' <param name="mask">Alpha8 in der Größe des geklemmten Rechtecks, oder Nothing für ein
        ''' Rechteck. Bleibt beim Aufrufer.</param>
        ''' <param name="workingFull">Arbeitsbild statt Datei-Decode; Besitz wechselt hierher.</param>
        Public Shared Function ExtractRegionBitmap(sourcePath As String, adj As ImageAdjustments,
                                                   pixelRect As SKRectI, mask As SKBitmap,
                                                   Optional workingFull As SKBitmap = Nothing) As SKBitmap
            Try
                Dim renderAdj = adj
                Using original = If(workingFull, DecodeForRender(sourcePath, adj, renderAdj))
                    If original Is Nothing Then Return Nothing
                    Using processed = ProcessBitmap(original, renderAdj)
                        Dim left = Math.Max(0, pixelRect.Left)
                        Dim top = Math.Max(0, pixelRect.Top)
                        Dim right = Math.Min(processed.Width, pixelRect.Right)
                        Dim bottom = Math.Min(processed.Height, pixelRect.Bottom)
                        Dim width = right - left, height = bottom - top
                        If width <= 0 OrElse height <= 0 Then Return Nothing

                        Dim cropped = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
                        Using canvas = New SKCanvas(cropped)
                            DrawBitmapShared(canvas, processed, New SKRect(left, top, right, bottom), New SKRect(0, 0, width, height))
                        End Using
                        If mask Is Nothing Then Return cropped
                        Try
                            ' Der Maskenschnitt liefert NICHT vormultipliziert; zurueck ins Format
                            ' oben, sonst unterschieden sich Speicher und dekodierte Datei.
                            Using cutout = ApplyMaskCutout(cropped, mask)
                                Dim premul = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
                                Using canvas = New SKCanvas(premul)
                                    canvas.Clear(SKColors.Transparent)
                                    DrawBitmapShared(canvas, cutout, 0, 0)
                                End Using
                                Return premul
                            End Using
                        Finally
                            cropped.Dispose()
                        End Try
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.ExtractRegionBitmap", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Wie <see cref="ExtractRegionToFile"/>, aber schneidet den Ausschnitt zusätzlich mit einer
        ''' Maske frei (unregelmäßige Auswahl). Die Maske muss die Größe des (geklemmten) Rechtecks haben.</summary>
        ''' <paramref name="workingFull"/>: Arbeitsbild statt Datei-Decode (siehe SaveImage; Besitz wechselt hierher).
        Public Shared Function ExtractRegionToFileMasked(sourcePath As String, adj As ImageAdjustments,
                                                         pixelRect As SKRectI, mask As SKBitmap, targetPngPath As String,
                                                         Optional workingFull As SKBitmap = Nothing) As Boolean
            Try
                If mask Is Nothing Then
                    workingFull?.Dispose()
                    Return False
                End If
                Dim renderAdj = adj
                Using original = If(workingFull, DecodeForRender(sourcePath, adj, renderAdj))
                    If original Is Nothing Then Return False
                    Using processed = ProcessBitmap(original, renderAdj)
                        Dim left = Math.Max(0, pixelRect.Left)
                        Dim top = Math.Max(0, pixelRect.Top)
                        Dim right = Math.Min(processed.Width, pixelRect.Right)
                        Dim bottom = Math.Min(processed.Height, pixelRect.Bottom)
                        Dim width = right - left, height = bottom - top
                        If width <= 0 OrElse height <= 0 Then Return False

                        Using cropped = New SKBitmap(width, height, processed.ColorType, processed.AlphaType)
                            Using canvas = New SKCanvas(cropped)
                                DrawBitmapShared(canvas, processed, New SKRect(left, top, right, bottom), New SKRect(0, 0, width, height))
                            End Using
                            Using cutout = ApplyMaskCutout(cropped, mask)
                                Return SaveBitmapPng(cutout, targetPngPath)
                            End Using
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                Return False
            End Try
        End Function

        ''' <summary>Speichert eine mit <paramref name="colorHex"/> gefüllte Maske als PNG - Grundlage für ein
        ''' Füll-Objekt in exakter Auswahlgröße.</summary>
        ' Baut aus dem Alpha-Kanal eines gezeichneten RGBA-Bitmaps die Alpha8-Maske (weiche Kanten bleiben
        ' als Teil-Alpha erhalten - dadurch werden Ellipse/Lasso-Auswahlen antialiased ausgeschnitten).
        Private Shared Function AlphaMaskFrom(rgba As SKBitmap) As SKBitmap
            Dim w = rgba.Width, h = rgba.Height
            Dim mask = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim mstride = mask.RowBytes
            Dim mbuf = New Byte(mstride * h - 1) {}
            Dim src As Byte() = Nothing, stride As Integer = 0
            If TryBorrowBgraBuffer(rgba, src, stride) Then
                For y = 0 To h - 1
                    For x = 0 To w - 1
                        mbuf(y * mstride + x) = src(y * stride + x * 4 + 3)
                    Next
                Next
            End If
            Marshal.Copy(mbuf, 0, mask.GetPixels(), mbuf.Length)
            Return mask
        End Function

        ''' <summary>Alpha8-Maske einer in das Rechteck (0,0,width,height) eingepassten Ellipse - für das
        ''' Kreis-/Ellipse-Auswahlwerkzeug.</summary>
        Public Shared Function BuildEllipseMask(width As Integer, height As Integer) As SKBitmap
            Return BuildEllipseMask(width, height, New SKRect(0, 0, width, height))
        End Function

        Public Shared Function BuildEllipseMask(width As Integer, height As Integer, ovalRect As SKRect) As SKBitmap
            If width <= 0 OrElse height <= 0 Then Return Nothing
            Using rgba = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul)
                Using canvas = New SKCanvas(rgba)
                    canvas.Clear(SKColors.Transparent)
                    Using paint = New SKPaint With {.Color = SKColors.White, .IsAntialias = True, .Style = SKPaintStyle.Fill}
                        canvas.DrawOval(ovalRect, paint)
                    End Using
                End Using
                Return AlphaMaskFrom(rgba)
            End Using
        End Function

        ''' <summary>Alpha8-Maske eines gefüllten Polygons (Lasso). Punkte in lokalen Koordinaten des
        ''' Rechtecks (0..width / 0..height); der Pfad wird automatisch geschlossen.</summary>
        Public Shared Function BuildPolygonMask(pointsX As Single(), pointsY As Single(), width As Integer, height As Integer) As SKBitmap
            If width <= 0 OrElse height <= 0 OrElse pointsX Is Nothing OrElse pointsY Is Nothing Then Return Nothing
            If pointsX.Length < 3 OrElse pointsX.Length <> pointsY.Length Then Return Nothing
            Using rgba = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul)
                Using canvas = New SKCanvas(rgba)
                    canvas.Clear(SKColors.Transparent)
                    Using path = New SKPath()
                        path.MoveTo(pointsX(0), pointsY(0))
                        For i = 1 To pointsX.Length - 1
                            path.LineTo(pointsX(i), pointsY(i))
                        Next
                        path.Close()
                        Using paint = New SKPaint With {.Color = SKColors.White, .IsAntialias = True, .Style = SKPaintStyle.Fill}
                            canvas.DrawPath(path, paint)
                        End Using
                    End Using
                End Using
                Return AlphaMaskFrom(rgba)
            End Using
        End Function

        ''' <summary>Zeichnet einen weichen runden Pinselstrich (Masken-Pinsel). <paramref name="pts"/>
        ''' sind die Strich-Stützpunkte im Zielraum des Canvas; <paramref name="radius"/> der Pinselradius,
        ''' <paramref name="softnessPx"/> die Randweichheit in Pixeln (Gauß-Sigma = softness/2), gemeinsam
        ''' genutzt für den weißen Masken-Stempel UND die rote Live-Vorschau (Farbe frei). Ein einzelner
        ''' Punkt (Klick) wird als gefüllte Scheibe gezeichnet. <paramref name="erase"/> = True stanzt statt
        ''' zu malen (DstOut) - für Subtrahieren in der Live-Vorschau. MaskFilter wirkt hier (DrawPath/
        ''' DrawCircle, NICHT DrawBitmap - dort wäre er wirkungslos).</summary>
        Public Shared Sub DrawSoftMaskStroke(canvas As SKCanvas, pts As IReadOnlyList(Of SKPoint),
                                             radius As Single, softnessPx As Single, color As SKColor,
                                             Optional eraseMode As Boolean = False,
                                             Optional pressures As IReadOnlyList(Of Single) = Nothing)
            If canvas Is Nothing OrElse pts Is Nothing OrElse pts.Count = 0 OrElse radius <= 0 Then Return
            Dim blend = If(eraseMode, SKBlendMode.DstOut, SKBlendMode.SrcOver)
            Dim sigma = If(softnessPx > 0.05F, softnessPx * 0.5F, 0.0F)
            ' STIFTDRUCK: derselbe Umriss wie beim Pinsel (BuildVariableWidthStrokePath), damit
            ' Maske, Vorschau und gemalter Strich unter demselben Druck gleich breit werden.
            If pressures IsNot Nothing AndAlso pressures.Count = pts.Count AndAlso
               pressures.Any(Function(p) p < 0.999F) Then
                Dim radii(pts.Count - 1) As Single
                For i = 0 To pts.Count - 1
                    radii(i) = radius * PressureWidthFactor(pressures(i))
                Next
                Using paint = New SKPaint With {.Color = color, .Style = SKPaintStyle.Fill, .IsAntialias = True, .BlendMode = blend}
                    If sigma > 0.0F Then paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma)
                    Using outline = BuildVariableWidthStrokePath(pts, radii)
                        canvas.DrawPath(outline, paint)
                    End Using
                End Using
                Return
            End If
            If pts.Count = 1 Then
                Using paint = New SKPaint With {.Color = color, .Style = SKPaintStyle.Fill, .IsAntialias = True, .BlendMode = blend}
                    If sigma > 0.0F Then paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma)
                    canvas.DrawCircle(pts(0).X, pts(0).Y, radius, paint)
                End Using
                Return
            End If
            Using paint = New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeCap = SKStrokeCap.Round,
                                            .StrokeJoin = SKStrokeJoin.Round, .StrokeWidth = radius * 2.0F, .IsAntialias = True, .BlendMode = blend}
                If sigma > 0.0F Then paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma)
                Using path = New SKPath()
                    path.MoveTo(pts(0).X, pts(0).Y)
                    For i = 1 To pts.Count - 1
                        path.LineTo(pts(i).X, pts(i).Y)
                    Next
                    canvas.DrawPath(path, paint)
                End Using
            End Using
        End Sub

        ''' <summary>Eine Punktabbildung im QUELLRAUM, in Bildpunkten. Die drei Transformationen
        ''' unten geben sie an die GERECHNETEN Bestandteile weiter - Verläufe haben keine Bildpunkte,
        ''' die man verschieben könnte, sondern zwei Punkte und ein Verhältnis.</summary>
        Private Delegate Function MaskPointMap(x As Double, y As Double) As (X As Double, Y As Double)

        ''' <summary>Trägt die Maske einen gerechneten Verlauf? Nur dann lohnt die Live-Nachführung
        ''' während eines Zuges.</summary>
        Friend Shared Function HasGradientComponent(mask As ImageMask) As Boolean
            If mask Is Nothing Then Return False
            If IsGradientMaskKind(mask.Kind) Then Return True
            If mask.ExtraComponents Is Nothing Then Return False
            For Each c In mask.ExtraComponents
                If c IsNot Nothing AndAlso IsGradientMaskKind(c.Kind) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Nimmt die GERECHNETEN Anteile einer Maske mit: die Verlaufspunkte jedes
        ''' Bestandteils. Sie stehen in Prozent des Quellraums, die Abbildung rechnet in Bildpunkten -
        ''' also hin und zurück.
        '''
        ''' Ohne das bleibt eine Verlaufsmaske liegen, während ihr Objekt wandert. Sichtbar wurde es
        ''' an einer Ebenenmaske, deren gemalter Bestandteil gelöscht war: dann gibt es gar kein
        ''' Raster mehr, die drei Funktionen stiegen ganz oben aus, und die Maske klebte am Bild
        ''' statt an der Ebene (Nutzerbefund).</summary>
        Private Shared Sub MapGradientComponents(mask As ImageMask, map As MaskPointMap)
            If mask Is Nothing OrElse map Is Nothing Then Return
            Dim sw = CDbl(Math.Max(1, mask.SourceWidthPixels))
            Dim sh = CDbl(Math.Max(1, mask.SourceHeightPixels))

            If IsGradientMaskKind(mask.Kind) Then
                Dim mapped = MapGradientAxis(map, mask.IsRadialGradient, mask.GradientTwoSided, mask.GradientRadiusRatio,
                                             mask.GradientStartXPercent / 100.0 * sw, mask.GradientStartYPercent / 100.0 * sh,
                                             mask.GradientEndXPercent / 100.0 * sw, mask.GradientEndYPercent / 100.0 * sh)
                mask.GradientStartXPercent = mapped.StartX / sw * 100.0 : mask.GradientStartYPercent = mapped.StartY / sh * 100.0
                mask.GradientEndXPercent = mapped.EndX / sw * 100.0 : mask.GradientEndYPercent = mapped.EndY / sh * 100.0
                mask.GradientRadiusRatio = mapped.Ratio
            End If

            If mask.ExtraComponents Is Nothing Then Return
            For Each c In mask.ExtraComponents
                If c Is Nothing OrElse Not IsGradientMaskKind(c.Kind) Then Continue For
                Dim mapped = MapGradientAxis(map, c.IsRadialGradient, c.GradientTwoSided, c.GradientRadiusRatio,
                                             c.GradientStartXPercent / 100.0 * sw, c.GradientStartYPercent / 100.0 * sh,
                                             c.GradientEndXPercent / 100.0 * sw, c.GradientEndYPercent / 100.0 * sh)
                c.GradientStartXPercent = mapped.StartX / sw * 100.0 : c.GradientStartYPercent = mapped.StartY / sh * 100.0
                c.GradientEndXPercent = mapped.EndX / sw * 100.0 : c.GradientEndYPercent = mapped.EndY / sh * 100.0
                c.GradientRadiusRatio = mapped.Ratio
            Next
        End Sub

        ''' <summary>Achse und Halbachsenverhältnis eines Verlaufs nach einer affinen Abbildung, in
        ''' Bildpunkten des Quellraums. Die Deckung danach ist die abgebildete Deckung von vorher, so wie
        ''' sie der Renderer während des Zuges zeigt.
        '''
        ''' Verschieben, Drehen, Spiegeln und gleichmäßiges Skalieren bilden einfach die beiden Punkte ab.
        ''' Ungleichmäßig skaliert genügt das nicht: eine Linie quer zur Achse steht danach nicht mehr
        ''' quer zur abgebildeten Achse, und die Halbachsen einer Ellipse stehen nicht mehr senkrecht
        ''' aufeinander.
        '''
        ''' LINEAR: die neue Achse steht senkrecht auf den abgebildeten Grenzlinien und ist so lang wie
        ''' ihr Abstand. Fest bleibt die Mitte, beim beidseitigen Verlauf also der Startpunkt. Der
        ''' Übergang in Prozent gilt unverändert, weil die Abbildung Abstände entlang der Achse alle im
        ''' selben Verhältnis ändert.
        '''
        ''' RADIAL: Halbachsen und Richtung der abgebildeten Ellipse. Erste Halbachse ist die, die der
        ''' abgebildeten alten am nächsten liegt, damit der Griff am Endpunkt nicht springt.</summary>
        Private Shared Function MapGradientAxis(map As MaskPointMap, radial As Boolean, twoSided As Boolean, ratio As Double,
                                                startX As Double, startY As Double, endX As Double, endY As Double) _
                                                As (StartX As Double, StartY As Double, EndX As Double, EndY As Double, Ratio As Double)
            Dim s = map(startX, startY), e = map(endX, endY)
            Dim plain = (s.X, s.Y, e.X, e.Y, ratio)

            ' Der lineare Teil der Abbildung.
            Dim o = map(0, 0), px = map(1, 0), py = map(0, 1)
            Dim a = px.X - o.X, b = py.X - o.X, c = px.Y - o.Y, d = py.Y - o.Y
            Dim det = a * d - b * c
            Dim size = Math.Max(Math.Max(Math.Abs(a), Math.Abs(b)), Math.Max(Math.Abs(c), Math.Abs(d)))
            Dim tolerance = 0.0001 * size
            Dim similar = (Math.Abs(a - d) <= tolerance AndAlso Math.Abs(b + c) <= tolerance) OrElse
                          (Math.Abs(a + d) <= tolerance AndAlso Math.Abs(b - c) <= tolerance)
            Dim axisX = endX - startX, axisY = endY - startY
            Dim length2 = axisX * axisX + axisY * axisY
            If similar OrElse Math.Abs(det) < 0.000000000001 OrElse length2 < 0.000001 Then Return plain

            If Not radial Then
                ' Normale der abgebildeten Grenzlinien: die inverse transponierte Abbildung mal der Achse.
                Dim nx = (d * axisX - c * axisY) / det / length2
                Dim ny = (a * axisY - b * axisX) / det / length2
                Dim n2 = nx * nx + ny * ny
                Dim newX = nx / n2, newY = ny / n2
                If twoSided Then Return (s.X, s.Y, s.X + newX, s.Y + newY, ratio)
                Dim midX = (s.X + e.X) / 2.0, midY = (s.Y + e.Y) / 2.0
                Return (midX - newX / 2.0, midY - newY / 2.0, midX + newX / 2.0, midY + newY / 2.0, ratio)
            End If

            ' Die beiden abgebildeten Halbachsen spannen die Ellipse auf; ihre eigenen Halbachsen liegen
            ' in den Eigenrichtungen von u*uT + v*vT.
            Dim squeeze = Math.Max(MaskGradientHandles.MinRadiusRatio, ratio)
            Dim ux = e.X - s.X, uy = e.Y - s.Y
            Dim wx = -axisY * squeeze, wy = axisX * squeeze
            Dim vx = a * wx + b * wy, vy = c * wx + d * wy
            Dim angle = 0.5 * Math.Atan2(2.0 * (ux * uy + vx * vy), (ux * ux + vx * vx) - (uy * uy + vy * vy))
            Dim cosA = Math.Cos(angle), sinA = Math.Sin(angle)
            Dim along = Math.Sqrt((ux * cosA + uy * sinA) ^ 2 + (vx * cosA + vy * sinA) ^ 2)
            Dim across = Math.Sqrt((uy * cosA - ux * sinA) ^ 2 + (vy * cosA - vx * sinA) ^ 2)
            Dim useAlong = Math.Abs(ux * cosA + uy * sinA) >= Math.Abs(uy * cosA - ux * sinA)
            ' Die andere Halbachse, wenn das Verhältnis sonst aus den Grenzen fiele. Unter der unteren
            ' Grenze rechnet der Renderer nicht, ein großes Verhältnis zeichnet er unverändert.
            Dim wanted = If(useAlong, across / along, along / across)
            If wanted < MaskGradientHandles.MinRadiusRatio OrElse
               (wanted > MaskGradientHandles.MaxRadiusRatio AndAlso 1.0 / wanted >= MaskGradientHandles.MinRadiusRatio) Then
                useAlong = Not useAlong
                wanted = 1.0 / wanted
            End If
            Dim radius = If(useAlong, along, across)
            Dim dirX = If(useAlong, cosA, -sinA), dirY = If(useAlong, sinA, cosA)
            If dirX * ux + dirY * uy < 0 Then
                dirX = -dirX
                dirY = -dirY
            End If
            Return (s.X, s.Y, s.X + dirX * radius, s.Y + dirY * radius, wanted)
        End Function

        ''' <summary>Schiebt die Pinselkorrektur eines Verlaufs mit. Sie liegt als eigenes Raster mit
        ''' eigenem Rechteck neben dem gerechneten Verlauf; bei einer reinen VERSCHIEBUNG genügt es,
        ''' das Rechteck zu versetzen - die Bildpunkte bleiben dieselben. Skalieren, Drehen und
        ''' Spiegeln rastern neu
        ''' (<see cref="TransformBrushCorrections"/>).</summary>
        Private Shared Sub ShiftBrushCorrections(mask As ImageMask, offsetX As Integer, offsetY As Integer)
            If mask Is Nothing OrElse (offsetX = 0 AndAlso offsetY = 0) Then Return
            ' HasBrushCorrectionData und NICHT die Speicherform: hier wird NUR das Rechteck
            ' versetzt, die Bildpunkte bleiben unangetastet. Ein Blick auf das PNG packte die
            ' Korrektur beim blossen Verschieben - fuer nichts.
            Dim shift = Sub(c As MaskComponent)
                            If c Is Nothing OrElse Not c.HasBrushCorrectionData Then Return
                            c.BrushLeft += offsetX : c.BrushRight += offsetX
                            c.BrushTop += offsetY : c.BrushBottom += offsetY
                        End Sub
            If mask.HasBrushCorrectionData Then
                mask.BrushLeft += offsetX : mask.BrushRight += offsetX
                mask.BrushTop += offsetY : mask.BrushBottom += offsetY
            End If
            If mask.ExtraComponents Is Nothing Then Return
            For Each c In mask.ExtraComponents
                shift(c)
            Next
        End Sub

        ''' <summary>Trägt dieser Bestandteil ein GEMALTES Raster? Ein Verlauf wird gerechnet und
        ''' hat keines; ein leeres oder entartetes Rechteck zählt nicht.</summary>
        Private Shared Function HasPaintedRaster(c As MaskComponent) As Boolean
            Return c IsNot Nothing AndAlso Not c.IsGradient AndAlso
                   c.HasPixelData AndAlso
                   c.Right > c.Left AndAlso c.Bottom > c.Top
        End Function

        ''' <summary>Führt eine Arbeit auf JEDEM gemalten Raster einer Maske aus - dem in den Feldern
        ''' der Maske selbst und dem jedes Bestandteils in ExtraComponents. Dasselbe Muster wie
        ''' <see cref="ForEachBrushCarrier"/>, und aus demselben Grund: die drei Region-Funktionen
        ''' fassten nur das PRIMÄRE Raster an. Ein gemalter Bestandteil, der einem Verlauf
        ''' hinzugefügt wurde, blieb beim Verschieben, Skalieren, Drehen und Spiegeln des Objekts am
        ''' Bild kleben, während Verlauf und Pinselkorrektur mitgingen.</summary>
        Private Shared Function ForEachRasterCarrier(mask As ImageMask, op As Func(Of MaskComponent, Boolean)) As Boolean
            If mask Is Nothing OrElse op Is Nothing Then Return True
            Dim primary = mask.PrimaryAsComponent()
            If HasPaintedRaster(primary) Then
                If Not op(primary) Then Return False
                mask.SetPrimaryFromComponent(primary)
            End If
            If mask.ExtraComponents IsNot Nothing Then
                For Each c In mask.ExtraComponents
                    If c IsNot Nothing AndAlso HasPaintedRaster(c) AndAlso Not op(c) Then Return False
                Next
            End If
            Return True
        End Function

        ''' <summary>Spiegelt EIN gemaltes Raster pixelgenau an einer Achse. Die Auflösung bleibt
        ''' erhalten, nur die Lage wechselt die Seite.</summary>
        Private Shared Function FlipComponentRaster(c As MaskComponent, horizontal As Boolean, axis As Double) As Boolean
            Dim decoded As SKBitmap = Nothing
            Try
                decoded = If(c.Raster Is Nothing, Nothing, c.Raster.ToBitmap())
                If decoded Is Nothing Then Return False
                Dim w = decoded.Width, h = decoded.Height
                Dim l = c.Left, t = c.Top
                If horizontal Then
                    l = CInt(Math.Round(2 * axis - c.Right))
                Else
                    t = CInt(Math.Round(2 * axis - c.Bottom))
                End If

                Using mirrored = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
                    Using canvas = New SKCanvas(mirrored)
                        canvas.Clear(SKColors.Transparent)
                        If horizontal Then
                            canvas.Scale(-1.0F, 1.0F, w / 2.0F, 0.0F)
                        Else
                            canvas.Scale(1.0F, -1.0F, 0.0F, h / 2.0F)
                        End If
                        DrawBitmapShared(canvas, decoded, 0.0F, 0.0F)
                    End Using
                    ' Das Ergebnis bleibt ein Raster; gepackt wird erst beim Schreiben.
                    Dim transformed = AlphaRaster.FromBitmap(mirrored)
                    If transformed Is Nothing Then Return False
                    c.Raster = transformed
                End Using
                c.Left = l : c.Top = t : c.Right = l + w : c.Bottom = t + h
                Return True
            Catch
                Return False
            Finally
                decoded?.Dispose()
            End Try
        End Function

        ''' <summary>Verschiebt oder skaliert EIN gemaltes Raster. Eine reine Verschiebung behält die
        ''' Bildpunkte und versetzt nur das Rechteck - kein erneutes Abtasten, keine weicher werdende
        ''' Kante nach dem dritten Zug.</summary>
        Private Shared Function TransformComponentRaster(c As MaskComponent,
                                                         scaleX As Double, scaleY As Double,
                                                         pivotX As Double, pivotY As Double,
                                                         offsetX As Double, offsetY As Double) As Boolean
            Dim newLeft = pivotX + (c.Left - pivotX) * scaleX + offsetX
            Dim newTop = pivotY + (c.Top - pivotY) * scaleY + offsetY
            Dim newRight = pivotX + (c.Right - pivotX) * scaleX + offsetX
            Dim newBottom = pivotY + (c.Bottom - pivotY) * scaleY + offsetY

            Dim l = CInt(Math.Round(newLeft)), t = CInt(Math.Round(newTop))
            Dim r = CInt(Math.Round(newRight)), b = CInt(Math.Round(newBottom))
            Dim w = Math.Max(1, r - l), h = Math.Max(1, b - t)

            Dim decoded As SKBitmap = Nothing
            Try
                decoded = If(c.Raster Is Nothing, Nothing, c.Raster.ToBitmap())
                If decoded Is Nothing Then Return False
                If w = decoded.Width AndAlso h = decoded.Height Then
                    ' Reine Verschiebung: die Pixel bleiben, nur das Rechteck wandert.
                    c.Left = l : c.Top = t : c.Right = l + decoded.Width : c.Bottom = t + decoded.Height
                    Return True
                End If
                Using scaled = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
                    Using canvas = New SKCanvas(scaled)
                        canvas.Clear(SKColors.Transparent)
                        Using paint = New SKPaint With {.IsAntialias = True}
                            Using image = SKImage.FromBitmap(decoded)
                                canvas.DrawImage(image, New SKRect(0, 0, w, h),
                                                 New SKSamplingOptions(SKCubicResampler.Mitchell), paint)
                            End Using
                        End Using
                    End Using
                    ' Das Ergebnis bleibt ein Raster; gepackt wird erst beim Schreiben.
                    Dim transformed = AlphaRaster.FromBitmap(scaled)
                    If transformed Is Nothing Then Return False
                    c.Raster = transformed
                End Using
                c.Left = l : c.Top = t : c.Right = l + w : c.Bottom = t + h
                Return True
            Catch
                Return False
            Finally
                decoded?.Dispose()
            End Try
        End Function

        ''' <summary>Führt eine Arbeit auf JEDEM Träger einer Pinselkorrektur aus: den Feldern der
        ''' Maske selbst und jedem Bestandteil in ExtraComponents. Die Maskenfelder laufen über die
        ''' Abschrift PrimaryAsComponent/SetPrimaryFromComponent, damit die Arbeit nur eine Form
        ''' kennen muss. Zurückgeschrieben wird je Träger erst nach Erfolg - ein Fehlschlag lässt
        ''' den betroffenen Träger unangetastet.</summary>
        Private Shared Function ForEachBrushCarrier(mask As ImageMask, op As Func(Of MaskComponent, Boolean)) As Boolean
            If mask Is Nothing OrElse op Is Nothing Then Return True
            Dim primary = mask.PrimaryAsComponent()
            If primary.HasBrushCorrection Then
                If Not op(primary) Then Return False
                mask.SetPrimaryFromComponent(primary)
            End If
            If mask.ExtraComponents IsNot Nothing Then
                For Each c In mask.ExtraComponents
                    If c IsNot Nothing AndAlso c.HasBrushCorrection AndAlso Not op(c) Then Return False
                Next
            End If
            Return True
        End Function

        ''' <summary>Rastert die Pinselkorrektur aller Träger einer Maske für eine Transformation
        ''' neu - das Gegenstück zu ShiftBrushCorrections für alles, was KEINE reine Verschiebung
        ''' ist. <paramref name="map"/> ist dieselbe Punktabbildung wie beim Verlauf (sie liefert
        ''' das neue Rechteck als Hülle der vier abgebildeten Ecken), <paramref name="canvasSetup"/>
        ''' dieselbe Transformation als Canvas-Matrix (sie zeichnet die alten Bildpunkte an die
        ''' neue Stelle). Beide Raster eines Trägers teilen sich ein Rechteck, es wird deshalb
        ''' EINMAL gerechnet und beide werden hineingezeichnet.</summary>
        Private Shared Function TransformBrushCorrections(mask As ImageMask, map As MaskPointMap,
                                                          canvasSetup As Action(Of SKCanvas),
                                                          sampling As SKSamplingOptions) As Boolean
            Return ForEachBrushCarrier(mask,
                Function(c)
                    Dim corners = {(CDbl(c.BrushLeft), CDbl(c.BrushTop)), (CDbl(c.BrushRight), CDbl(c.BrushTop)),
                                   (CDbl(c.BrushRight), CDbl(c.BrushBottom)), (CDbl(c.BrushLeft), CDbl(c.BrushBottom))}
                    Dim minX = Double.MaxValue, minY = Double.MaxValue
                    Dim maxX = Double.MinValue, maxY = Double.MinValue
                    For Each e In corners
                        Dim p = map(e.Item1, e.Item2)
                        minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                        minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
                    Next
                    Dim l = CInt(Math.Floor(minX)), t = CInt(Math.Floor(minY))
                    Dim w = Math.Max(1, CInt(Math.Ceiling(maxX)) - l)
                    Dim h = Math.Max(1, CInt(Math.Ceiling(maxY)) - t)

                    Dim oldRect = New SKRect(c.BrushLeft, c.BrushTop, c.BrushRight, c.BrushBottom)
                    Dim newAdd As AlphaRaster = Nothing
                    Dim newSubtract As AlphaRaster = Nothing
                    If Not RerasterBrushAlpha(c.BrushAddRaster, oldRect, l, t, w, h, canvasSetup, sampling, newAdd) Then Return False
                    If Not RerasterBrushAlpha(c.BrushSubtractRaster, oldRect, l, t, w, h, canvasSetup, sampling, newSubtract) Then Return False
                    c.BrushAddRaster = newAdd
                    c.BrushSubtractRaster = newSubtract
                    c.BrushLeft = l : c.BrushTop = t : c.BrushRight = l + w : c.BrushBottom = t + h
                    Return True
                End Function)
        End Function

        ''' <summary>Ein einzelnes Alpha8-Korrekturraster an seine neue Stelle zeichnen. Leerer
        ''' Eingang bleibt leer (einseitige Korrekturen sind normal); ein nicht lesbares Raster
        ''' heißt False, und der Träger bleibt dann unangetastet.</summary>
        Private Shared Function RerasterBrushAlpha(source As AlphaRaster, oldRect As SKRect,
                                                   l As Integer, t As Integer, w As Integer, h As Integer,
                                                   canvasSetup As Action(Of SKCanvas),
                                                   sampling As SKSamplingOptions,
                                                   ByRef result As AlphaRaster) As Boolean
            result = Nothing
            If source Is Nothing Then Return True
            Dim decoded As SKBitmap = Nothing
            Try
                decoded = source.ToBitmap()
                If decoded Is Nothing Then Return False
                Using neu = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
                    Using canvas = New SKCanvas(neu)
                        canvas.Clear(SKColors.Transparent)
                        ' Im QUELLRAUM zeichnen, wie beim Hauptraster: erst den Ursprung des neuen
                        ' Rechtecks wegschieben, dann die Transformation, dann das alte Raster an
                        ' seiner alten Stelle absetzen.
                        canvas.Translate(CSng(-l), CSng(-t))
                        canvasSetup(canvas)
                        Using paint = New SKPaint With {.IsAntialias = True}
                            Using image = SKImage.FromBitmap(decoded)
                                canvas.DrawImage(image, oldRect, sampling, paint)
                            End Using
                        End Using
                    End Using
                    result = AlphaRaster.FromBitmap(neu)
                    If result Is Nothing Then Return False
                End Using
                Return True
            Catch
                Return False
            Finally
                decoded?.Dispose()
            End Try
        End Function

        ''' <summary>Spiegelt die Pinselkorrektur aller Träger - pixelgenau wie das Hauptraster in
        ''' FlipMaskRegion: das Raster wird in sich gespiegelt, das Rechteck wechselt die Seite.
        ''' Kein Resampling, damit nichts weicher wird.</summary>
        Private Shared Function FlipBrushCorrections(mask As ImageMask, horizontal As Boolean, axis As Double) As Boolean
            Return ForEachBrushCarrier(mask,
                Function(c)
                    ' Leer bleibt leer: eine einseitige Korrektur ist der Normalfall. Ein
                    ' Fehlschlag meldet sich ueber das Kennzeichen, nicht ueber Nothing.
                    Dim addOk = True, subtractOk = True
                    Dim newAdd = MirrorAlphaRaster(c.BrushAddRaster, horizontal, addOk)
                    Dim newSubtract = MirrorAlphaRaster(c.BrushSubtractRaster, horizontal, subtractOk)
                    If Not addOk OrElse Not subtractOk Then Return False
                    c.BrushAddRaster = newAdd
                    c.BrushSubtractRaster = newSubtract
                    Dim width = c.BrushRight - c.BrushLeft
                    Dim height = c.BrushBottom - c.BrushTop
                    If horizontal Then
                        c.BrushLeft = CInt(Math.Round(2 * axis - c.BrushRight))
                        c.BrushRight = c.BrushLeft + width
                    Else
                        c.BrushTop = CInt(Math.Round(2 * axis - c.BrushBottom))
                        c.BrushBottom = c.BrushTop + height
                    End If
                    Return True
                End Function)
        End Function

        ''' <summary>Ein Alpha8-Raster in sich spiegeln. Leer bleibt leer; Nothing heißt Fehler.</summary>
        Private Shared Function MirrorAlphaRaster(source As AlphaRaster, horizontal As Boolean,
                                                   ByRef succeeded As Boolean) As AlphaRaster
            succeeded = True
            If source Is Nothing Then Return Nothing
            Dim decoded As SKBitmap = Nothing
            Try
                decoded = source.ToBitmap()
                If decoded Is Nothing Then
                    succeeded = False
                    Return Nothing
                End If
                Using gespiegelt = New SKBitmap(decoded.Width, decoded.Height, SKColorType.Alpha8, SKAlphaType.Premul)
                    Using canvas = New SKCanvas(gespiegelt)
                        canvas.Clear(SKColors.Transparent)
                        If horizontal Then
                            canvas.Scale(-1.0F, 1.0F, decoded.Width / 2.0F, 0.0F)
                        Else
                            canvas.Scale(1.0F, -1.0F, 0.0F, decoded.Height / 2.0F)
                        End If
                        DrawBitmapShared(canvas, decoded, 0.0F, 0.0F)
                    End Using
                    Dim mirrored = AlphaRaster.FromBitmap(gespiegelt)
                    If mirrored Is Nothing Then succeeded = False
                    Return mirrored
                End Using
            Catch
                succeeded = False
                Return Nothing
            Finally
                decoded?.Dispose()
            End Try
        End Function

        Private Shared Function IsGradientMaskKind(kind As String) As Boolean
            Return String.Equals(kind, "Linear", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(kind, "Radial", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Trägt die Maske überhaupt etwas, das sich mitnehmen lässt? Ein gerechneter
        ''' Verlauf hat kein Raster - die Prüfung auf ein leeres PngBase64 allein hätte ihn
        ''' abgewiesen.</summary>
        Private Shared Function HasMovableMaskContent(mask As ImageMask) As Boolean
            If mask Is Nothing Then Return False
            If mask.HasPixelData Then Return True
            If IsGradientMaskKind(mask.Kind) Then Return True
            If mask.ExtraComponents IsNot Nothing Then
                For Each c In mask.ExtraComponents
                    If c Is Nothing Then Continue For
                    ' Ein GEMALTER Zusatzbestandteil zaehlt genauso: eine Maske mit leerem ersten und
                    ' nur gemaltem zweiten Bestandteil galt vorher als unbeweglich und blieb liegen.
                    If IsGradientMaskKind(c.Kind) OrElse c.HasPixelData Then Return True
                Next
            End If
            Return False
        End Function

        ''' <summary>Schickt eine Maske durch eine beliebige affine Abbildung im Quellraum - der Weg, auf
        ''' dem sie ihrem Objekt, ihrer Gruppe oder der Auswahl folgt.
        '''
        ''' Verschieben und Spiegeln behalten die Bildpunkte. Skalieren und Drehen rastern neu, aber
        ''' auch zusammen nur EINMAL.</summary>
        Friend Shared Function TransformMaskByMatrix(mask As ImageMask, matrix As SKMatrix) As Boolean
            If Not HasMovableMaskContent(mask) Then Return False
            Const straight As Single = 0.00001F
            Dim scaleX = SnapToUnit(matrix.ScaleX), scaleY = SnapToUnit(matrix.ScaleY)
            If Math.Abs(matrix.SkewX) < straight AndAlso Math.Abs(matrix.SkewY) < straight Then
                If scaleX = 1.0 AndAlso scaleY = 1.0 AndAlso
                   Math.Abs(matrix.TransX) < 0.01F AndAlso Math.Abs(matrix.TransY) < 0.01F Then Return True
                If scaleX > 0 AndAlso scaleY > 0 Then
                    Return TransformMaskRegion(mask, scaleX, scaleY, 0, 0, matrix.TransX, matrix.TransY)
                End If
                If Math.Abs(scaleX) = 1.0 AndAlso Math.Abs(scaleY) = 1.0 Then
                    ' x' = t - x ist die Spiegelung an der Achse t/2.
                    If scaleX < 0 AndAlso Not FlipMaskRegion(mask, True, matrix.TransX / 2.0) Then Return False
                    If scaleY < 0 AndAlso Not FlipMaskRegion(mask, False, matrix.TransY / 2.0) Then Return False
                    Dim restX = If(scaleX < 0, 0.0, CDbl(matrix.TransX)), restY = If(scaleY < 0, 0.0, CDbl(matrix.TransY))
                    If Math.Abs(restX) < 0.01 AndAlso Math.Abs(restY) < 0.01 Then Return True
                    Return TransformMaskRegion(mask, 1.0, 1.0, 0, 0, restX, restY)
                End If
            End If

            Dim map As MaskPointMap = Function(x, y) (matrix.ScaleX * x + matrix.SkewX * y + matrix.TransX,
                                                      matrix.SkewY * x + matrix.ScaleY * y + matrix.TransY)
            MapGradientComponents(mask, map)
            ' Die Pinselkorrektur ist ein eigenes Raster neben dem Verlauf und muss ebenso mit.
            If Not TransformBrushCorrections(mask, map, Sub(cv) cv.Concat(matrix),
                                             New SKSamplingOptions(SKCubicResampler.Mitchell)) Then Return False
            Return ForEachRasterCarrier(mask, Function(c) TransformComponentRasterByMatrix(c, matrix, map))
        End Function

        ''' <summary>Rundungsreste eines Massstabs von 1 wegnehmen: sonst rasterte ein blosses
        ''' Verschieben die Maske bei jedem Zug neu und machte ihre Kante weicher.</summary>
        Private Shared Function SnapToUnit(scale As Single) As Double
            If Math.Abs(Math.Abs(scale) - 1.0F) < 0.0001F Then Return Math.Sign(scale)
            Return scale
        End Function

        ''' <summary>Rastert EIN gemaltes Raster durch eine affine Abbildung neu. Das neue Rechteck ist
        ''' die Hülle der vier abgebildeten Ecken; gezeichnet wird im Quellraum.</summary>
        Private Shared Function TransformComponentRasterByMatrix(c As MaskComponent, matrix As SKMatrix, map As MaskPointMap) As Boolean
            Dim minX = Double.MaxValue, minY = Double.MaxValue, maxX = Double.MinValue, maxY = Double.MinValue
            For Each corner In {(c.Left, c.Top), (c.Right, c.Top), (c.Right, c.Bottom), (c.Left, c.Bottom)}
                Dim p = map(corner.Item1, corner.Item2)
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
            Next
            ' Ein Tausendstel Spiel: eine Vierteldrehung trifft das Raster genau und soll nicht an
            ' einem Rundungsrest um eine leere Zeile wachsen.
            Dim l = CInt(Math.Floor(minX + 0.001)), t = CInt(Math.Floor(minY + 0.001))
            Dim w = Math.Max(1, CInt(Math.Ceiling(maxX - 0.001)) - l), h = Math.Max(1, CInt(Math.Ceiling(maxY - 0.001)) - t)
            Dim moved As AlphaRaster = Nothing
            If c.Raster Is Nothing OrElse
               Not RerasterBrushAlpha(c.Raster, New SKRect(c.Left, c.Top, c.Right, c.Bottom), l, t, w, h,
                                      Sub(cv) cv.Concat(matrix), New SKSamplingOptions(SKCubicResampler.Mitchell), moved) Then Return False
            c.Raster = moved
            c.Left = l : c.Top = t : c.Right = l + w : c.Bottom = t + h
            Return True
        End Function

        ''' <summary>Dreht die Maskenregion um einen Punkt - das Gegenstück zu
        ''' <see cref="TransformMaskRegion"/> für Gruppen-Drehungen. Ohne das blieb die Korrektur einer
        ''' mitgedrehten Gruppe an Ort und Lage liegen, während ihre Objekte wanderten.
        '''
        ''' Die Raster werden dabei NEU GERASTERT (Alpha8 kennt keine Drehung im Rechteck), verlieren
        ''' also bei jeder Drehung ein wenig Kantenschärfe - dieselbe bewusst in Kauf genommene Einbuße
        ''' wie beim Skalieren. Gerechnet wird im Quellraum, in dem die Maske gespeichert ist.</summary>
        Public Shared Function RotateMaskRegion(mask As ImageMask, degrees As Double,
                                                pivotX As Double, pivotY As Double) As Boolean
            If Math.Abs(degrees) < 0.0001 Then Return HasMovableMaskContent(mask)
            Return TransformMaskByMatrix(mask, SKMatrix.CreateRotationDegrees(CSng(degrees), CSng(pivotX), CSng(pivotY)))
        End Function

        ''' <summary>Spiegelt die Maskenregion an einer Achse (Gruppen-Spiegelung). Hier bleibt die
        ''' Auflösung erhalten - gespiegelt wird pixelgenau, nur die Lage wechselt die Seite.</summary>
        Public Shared Function FlipMaskRegion(mask As ImageMask, horizontal As Boolean, axis As Double) As Boolean
            If Not HasMovableMaskContent(mask) Then Return False

            MapGradientComponents(mask, Function(x, y)
                                            If horizontal Then Return (2.0 * axis - x, y)
                                            Return (x, 2.0 * axis - y)
                                        End Function)
            ' Die Pinselkorrektur spiegelt pixelgenau mit - vor dem fruehen Ausstieg, damit auch
            ' ein reiner Verlauf (ohne Hauptraster) seine Korrektur behaelt.
            If Not FlipBrushCorrections(mask, horizontal, axis) Then Return False
            ' JEDES gemalte Raster, aus demselben Grund wie beim Drehen.
            Return ForEachRasterCarrier(mask, Function(c) FlipComponentRaster(c, horizontal, axis))
        End Function

        ''' <summary>Bildet eine gespeicherte Maske im QUELLRAUM auf ein neues Rechteck ab - dieselbe
        ''' Abbildung, die eine Gruppen-Transformation auf ihre Objekte anwendet. Ohne das bliebe die
        ''' Korrektur einer mitbewegten Ebene an Ort und Größe stehen.
        '''
        ''' Beim echten Skalieren werden die Raster neu gerastert - das kostet etwas Kantenschärfe,
        ''' ist aber die einzige Möglichkeit, solange die Ursprungsform nicht als Geometrie
        ''' aufbewahrt wird. Eine reine Verschiebung behält die Bildpunkte.</summary>
        Public Shared Function TransformMaskRegion(mask As ImageMask,
                                                   scaleX As Double, scaleY As Double,
                                                   pivotX As Double, pivotY As Double,
                                                   offsetX As Double, offsetY As Double) As Boolean
            If Not HasMovableMaskContent(mask) Then Return False
            If scaleX <= 0 OrElse scaleY <= 0 Then Return False

            MapGradientComponents(mask, Function(x, y) (pivotX + (x - pivotX) * scaleX + offsetX,
                                                        pivotY + (y - pivotY) * scaleY + offsetY))
            ' Reine Verschiebung: die Pinselkorrektur eines Verlaufs wandert exakt mit, nur ihr
            ' Rechteck versetzt sich. Beim Skalieren wird sie wie das Hauptraster neu gerastert.
            If Math.Abs(scaleX - 1.0) < 0.0001 AndAlso Math.Abs(scaleY - 1.0) < 0.0001 Then
                ShiftBrushCorrections(mask, CInt(Math.Round(offsetX)), CInt(Math.Round(offsetY)))
            Else
                If Not TransformBrushCorrections(mask,
                        Function(x, y) (pivotX + (x - pivotX) * scaleX + offsetX,
                                        pivotY + (y - pivotY) * scaleY + offsetY),
                        Sub(cv)
                            cv.Translate(CSng(pivotX + offsetX), CSng(pivotY + offsetY))
                            cv.Scale(CSng(scaleX), CSng(scaleY))
                            cv.Translate(CSng(-pivotX), CSng(-pivotY))
                        End Sub,
                        New SKSamplingOptions(SKCubicResampler.Mitchell)) Then Return False
            End If
            ' JEDES gemalte Raster, aus demselben Grund wie beim Drehen.
            Return ForEachRasterCarrier(mask,
                Function(c) TransformComponentRaster(c, scaleX, scaleY, pivotX, pivotY, offsetX, offsetY))
        End Function

        ''' <summary>Wie weit eine Auswahl höchstens vergrößert, verkleinert, geglättet oder gerandet
        ''' wird, in Bildpunkten. Die Grenze kommt aus dem Speicher: die Abstände liegen als 16-Bit-
        ''' Quadrate vor, und (200 + 2)² passt dort noch hinein.</summary>
        Public Const SelectionModifyMaxPixels As Integer = 200

        ''' <summary>AUSWAHL VERÄNDERN: vergrößern ("Expand"), verkleinern ("Contract"), glätten
        ''' ("Smooth") oder zum Rand machen ("Border"), um <paramref name="amount"/> Bildpunkte.
        '''
        ''' Vergrößern und Verkleinern laufen über den EUKLIDISCHEN Abstand (Felzenszwalb, in zwei
        ''' Durchgängen), nicht über ein Quadrat als Filterkern: ein Quadrat machte aus jeder runden
        ''' Kante beim Vergrößern eine eckige, und aus einem Kreis ein abgerundetes Viereck. Die Kante
        ''' bekommt dabei einen Bildpunkt Übergang, wie eine gewöhnliche Auswahl mit Kantenglättung.
        '''
        ''' Verkleinert wird nur gegen das, was im BILD außerhalb liegt. Eine Auswahl, die an den
        ''' Bildrand stößt, weicht von ihm nicht zurück - dort ist nichts, von dem sie Abstand halten
        ''' müsste, und ein schmaler leerer Streifen am Rand wäre nur eine Falle beim Füllen.
        '''
        ''' Rückgabe Nothing, wenn danach nichts mehr ausgewählt ist.</summary>
        Public Shared Function ModifySelectionMask(mask As SKBitmap, rect As SKRectI,
                                                   imageWidth As Integer, imageHeight As Integer,
                                                   kind As String, amount As Integer) As (Mask As SKBitmap, Rect As SKRectI)?
            If mask Is Nothing OrElse rect.Width <= 0 OrElse rect.Height <= 0 OrElse imageWidth <= 0 OrElse imageHeight <= 0 Then Return Nothing
            amount = Math.Max(1, Math.Min(SelectionModifyMaxPixels, amount))
            Dim pad = amount + 2
            Dim area = New SKRectI(Math.Max(0, rect.Left - pad), Math.Max(0, rect.Top - pad),
                                   Math.Min(imageWidth, rect.Right + pad), Math.Min(imageHeight, rect.Bottom + pad))
            Dim w = area.Width, h = area.Height
            If w <= 0 OrElse h <= 0 Then Return Nothing

            Dim source = ReadMaskIntoArea(mask, rect, area)

            Dim result(w * h - 1) As Byte
            Dim touches = (area.Left = 0, area.Top = 0, area.Right = imageWidth, area.Bottom = imageHeight)
            Select Case kind
                Case "Expand"
                    Dim d = SquaredDistanceToFeature(source, w, h, amount + 2, featureInside:=True)
                    RampFromOutsideDistance(d, result, amount)
                Case "Contract"
                    Dim d = SquaredDistanceToFeature(source, w, h, amount + 2, featureInside:=False,
                                                     areaTouchesImage:=touches)
                    RampFromInsideDistance(d, result, amount)
                Case "Border"
                    ' Ein Band der Breite AMOUNT, das zur Hälfte außen und zur Hälfte innen liegt.
                    Dim outer(w * h - 1) As Byte, inner(w * h - 1) As Byte
                    Dim outerAmount = (amount + 1) \ 2, innerAmount = Math.Max(1, amount \ 2)
                    RampFromOutsideDistance(SquaredDistanceToFeature(source, w, h, outerAmount + 2, True), outer, outerAmount)
                    RampFromInsideDistance(SquaredDistanceToFeature(source, w, h, innerAmount + 2, False, touches), inner, innerAmount)
                    For i As Integer = 0 To result.Length - 1
                        result(i) = CByte(outer(i) * (255 - inner(i)) \ 255)
                    Next
                Case "Smooth"
                    ' Weichzeichnen und wieder auf eine Kante bringen: kleine Zacken und Löcher unter
                    ' der Größe des Radius verschwinden, Ecken werden rund. Die Schwelle bei der Hälfte
                    ' hält die Fläche im Mittel an ihrem Platz.
                    Using blurSource = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
                        Using blurred = New SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul)
                            CopyBytesToAlpha8(source, blurSource)
                            Using canvas = New SKCanvas(blurred)
                                canvas.Clear(SKColors.Transparent)
                                Using paint = New SKPaint With {.ImageFilter = SKImageFilter.CreateBlur(amount / 2.0F, amount / 2.0F)}
                                    DrawBitmapShared(canvas, blurSource, 0, 0, paint)
                                End Using
                            End Using
                            Dim soft = CopyAlpha8ToBytes(blurred)
                            For i As Integer = 0 To result.Length - 1
                                result(i) = CByte(Math.Max(0, Math.Min(255, (CInt(soft(i)) - 128) * 4 + 128)))
                            Next
                        End Using
                    End Using
                Case Else
                    Return Nothing
            End Select

            Return CropAreaToOccupied(result, area)
        End Function

        ''' <summary>Die Maske als Bytes im Rechteck <paramref name="area"/>; außerhalb der Auswahl 0.</summary>
        Private Shared Function ReadMaskIntoArea(mask As SKBitmap, rect As SKRectI, area As SKRectI) As Byte()
            Dim w = area.Width, h = area.Height
            Dim source(w * h - 1) As Byte
            Dim rowBuffer(mask.RowBytes - 1) As Byte
            Dim pixels = mask.GetPixels()
            For y As Integer = 0 To mask.Height - 1
                Dim ay = rect.Top + y - area.Top
                If ay < 0 OrElse ay >= h Then Continue For
                Marshal.Copy(IntPtr.Add(pixels, y * mask.RowBytes), rowBuffer, 0, mask.RowBytes)
                Dim ax0 = rect.Left - area.Left
                For x As Integer = 0 To Math.Min(mask.Width, rect.Width) - 1
                    Dim ax = ax0 + x
                    If ax >= 0 AndAlso ax < w Then source(ay * w + ax) = rowBuffer(x)
                Next
            Next
            Return source
        End Function

        ''' <summary>Ein Ergebnis im Rechteck <paramref name="area"/> auf das belegte Rechteck
        ''' zuschneiden; nichts belegt heißt keine Auswahl mehr (Nothing).</summary>
        Private Shared Function CropAreaToOccupied(result As Byte(), area As SKRectI) As (Mask As SKBitmap, Rect As SKRectI)?
            Dim w = area.Width, h = area.Height
            Dim minX = w, minY = h, maxX = -1, maxY = -1
            For y As Integer = 0 To h - 1
                Dim row = y * w
                For x As Integer = 0 To w - 1
                    If result(row + x) = 0 Then Continue For
                    If x < minX Then minX = x
                    If x > maxX Then maxX = x
                    If y < minY Then minY = y
                    If y > maxY Then maxY = y
                Next
            Next
            If maxX < 0 Then Return Nothing
            Dim outW = maxX - minX + 1, outH = maxY - minY + 1
            Dim outMask = New SKBitmap(outW, outH, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim outRow(outMask.RowBytes - 1) As Byte
            Dim outPixels = outMask.GetPixels()
            For y As Integer = 0 To outH - 1
                Array.Clear(outRow, 0, outRow.Length)
                Array.Copy(result, (minY + y) * w + minX, outRow, 0, outW)
                Marshal.Copy(outRow, 0, IntPtr.Add(outPixels, y * outMask.RowBytes), outMask.RowBytes)
            Next
            Return (outMask, New SKRectI(area.Left + minX, area.Top + minY, area.Left + maxX + 1, area.Top + maxY + 1))
        End Function

        ''' <summary>Breite des Saums, in dem eine Modellmaske an das Bild angelegt wird, in
        ''' Bildpunkten. Ein Modell antwortet auf einem groben Raster (<paramref name="gridEdge"/>
        ''' Felder an der langen Seite); seine Grenze kann um gut ein Feld daneben liegen. Der Saum
        ''' ist anderthalb Felder breit, mindestens vier Punkte (darunter sieht das Fenster des
        ''' Filters zu wenig Bild) und hoechstens 32 (darueber wird die Kante auf gleichfarbigem
        ''' Grund nur breit und grau, ohne dass das Bild mehr verraet).</summary>
        Public Shared Function ModelMaskEdgeBand(width As Integer, height As Integer, gridEdge As Integer) As Integer
            If width <= 0 OrElse height <= 0 OrElse gridEdge <= 0 Then Return 4
            Dim cell = Math.Max(width, height) / CDbl(gridEdge)
            Return Math.Max(4, Math.Min(32, CInt(Math.Ceiling(cell * 1.5))))
        End Function

        ''' <summary>Eine Maske aus einem Modell an die Kanten des Bildes anlegen: KANTE VERFEINERN
        ''' (<see cref="RefineSelectionEdge"/>) mit einem Saum nach der Rastergroesse des Modells.
        ''' Die Anwendung ruft das NICHT mehr von selbst auf: nach Objektauswahl und Motiv lief es
        ''' eine Fassung lang automatisch und verschlechterte die Maske (Messung in
        ''' Plaene/KI_MASKEN_HIMMEL_MOTIV_HAAR.md). Es bleibt als Vergleichsstand fuer die
        ''' Messwerkzeuge (Diagnostics/Motivmessung, Diagnostics/Kantenmessung), bis der Umbau zum
        ''' Regler je Maske es ersetzt. <paramref name="mask"/> hat die Groesse von
        ''' <paramref name="rect"/>, wie im Auswahl-Werkzeug ueblich.</summary>
        Public Shared Function RefineModelMaskEdge(mask As SKBitmap, rect As SKRectI, guide As SKBitmap,
                                                   gridEdge As Integer) As (Mask As SKBitmap, Rect As SKRectI)?
            If guide Is Nothing Then Return Nothing
            Return RefineSelectionEdge(mask, rect, guide, ModelMaskEdgeBand(guide.Width, guide.Height, gridEdge))
        End Function

        ''' <summary>Wie <see cref="RefineModelMaskEdge"/>, aber fuer eine Maske in voller Bildgroesse,
        ''' und das Ergebnis wieder in voller Bildgroesse (Alpha8). Nothing, wenn danach nichts mehr
        ''' gedeckt ist.</summary>
        Public Shared Function RefineModelMaskEdgeFull(mask As SKBitmap, guide As SKBitmap, gridEdge As Integer) As SKBitmap
            If mask Is Nothing OrElse guide Is Nothing Then Return Nothing
            If mask.Width <> guide.Width OrElse mask.Height <> guide.Height Then Return Nothing
            Dim refined = RefineModelMaskEdge(mask, New SKRectI(0, 0, mask.Width, mask.Height), guide, gridEdge)
            If Not refined.HasValue OrElse refined.Value.Mask Is Nothing Then Return Nothing
            Using region = refined.Value.Mask
                Return PlaceMaskRegion(region, refined.Value.Rect, mask.Width, mask.Height)
            End Using
        End Function

        ' ── Kante verfeinern als Einstellung der Maske ───────────────────────────────────────
        '
        ' Der Regler "Kante verfeinern" einer Korrekturebene (ImageMask.EdgeRefineRadius). Anders als
        ' der einmalige Befehl im Auswahl-Werkzeug (RefineSelectionEdge, nur im Saum, ins Raster
        ' gebacken) laeuft er ueber die GANZE fertige Maske und bleibt nachstellbar. Gemessen am
        ' 2026-11-28 (Diagnostics/Kantenmessung, Plan KI_MASKEN_HIMMEL_MOTIV_HAAR.md): der Saum holte
        ' an Haaren und Zweigen nichts, die ganze Maske ab Radius 32 schon, mit Regularisierung 1e-3
        ' weniger Koernung als mit 1e-4; Oklab und Helligkeit als Fuehrung holten weniger.

        ''' <summary>Groesster Radius des Reglers in Bildpunkten der Quelle.</summary>
        Public Const MaskEdgeRefineMaxPixels As Integer = 128

        ''' <summary>Regularisierung, bezogen auf Farbkanaele von 0 bis 1.</summary>
        Private Const MaskEdgeRefineEpsilon As Double = 0.001

        ''' <summary>Kantenlaenge der Kacheln; dazu kommt je Seite ein Rand von zweimal dem Radius.</summary>
        Private Const MaskEdgeRefineTile As Integer = 512

        ''' <summary>Der Radius in Punkten der Ausgabe: der Regler meint Punkte der QUELLE, die
        ''' Vorschau rechnet kleiner. Dieselbe Umrechnung wie bei der weichen Kante.</summary>
        Friend Shared Function MaskEdgeRefineRadiusFor(maskData As ImageMask, pipelineInputWidth As Integer,
                                                       pipelineInputHeight As Integer) As Integer
            If maskData Is Nothing OrElse maskData.EdgeRefineRadius <= 0 Then Return 0
            If maskData.SourceWidthPixels <= 0 OrElse maskData.SourceHeightPixels <= 0 Then Return 0
            Dim scale = (pipelineInputWidth / CDbl(maskData.SourceWidthPixels) +
                         pipelineInputHeight / CDbl(maskData.SourceHeightPixels)) / 2.0
            Dim radius = Math.Min(MaskEdgeRefineMaxPixels, maskData.EdgeRefineRadius) * scale
            Return Math.Max(1, CInt(Math.Round(radius)))
        End Function

        ''' <summary>Die Maske einer Korrekturebene in Ausgabegroesse, mit verfeinerter Kante, wenn
        ''' die Maske das verlangt. Ohne Verfeinerung (Regler 0, keine Fuehrung, Fuellung, Maske aus)
        ''' ist es genau <see cref="BuildPersistentMaskForOutput"/>, bitgleich.
        '''
        ''' <paramref name="guide"/> ist das Bild UNTER der Ebene in Ausgabegroesse, also der Stand der
        ''' Pixelkette an dieser Stelle. Die eigene Korrektur der Ebene steckt nicht darin und
        ''' verschiebt die Kante deshalb nicht; die Ebenen darunter schon, wie bei jedem Bild.
        '''
        ''' Gefiltert wird die reine Form ohne Dichte und Deckkraft, beide kommen danach dazu: sonst
        ''' laege die Grenze, an der das Innere geschuetzt wird, bei halber Dichte woanders.
        '''
        ''' Eine Ebene mit Fuellung als Abstufung bleibt unverfeinert: dort steckt die Fuellung in der
        ''' Maske, und die Kante der Fuellung ist keine Kante des Bildes.</summary>
        Friend Shared Function BuildLayerMaskForOutput(maskData As ImageMask, geometry As ImageAdjustments,
                                                       pipelineInputWidth As Integer, pipelineInputHeight As Integer,
                                                       targetW As Integer, targetH As Integer,
                                                       layerOpacity As Single, fillLayer As MaskedAdjustmentLayer,
                                                       guide As SKBitmap) As SKBitmap
            Dim radius = MaskEdgeRefineRadiusFor(maskData, pipelineInputWidth, pipelineInputHeight)
            If radius <= 0 OrElse guide Is Nothing OrElse fillLayer IsNot Nothing OrElse maskData.IsDisabled OrElse
               guide.Width <> targetW OrElse guide.Height <> targetH Then
                Return BuildPersistentMaskForOutput(maskData, geometry, pipelineInputWidth, pipelineInputHeight,
                                                    targetW, targetH, layerOpacity, fillLayer)
            End If

            Dim opacity = Clamp(layerOpacity, 0, 1) * Clamp(CSng(maskData.Density / 100.0), 0, 1)
            ' Das Fuehrungsbild geht ueber eine Stichprobe in den Schluessel: so trifft der Speicher,
            ' solange nur die EIGENE Korrektur der Ebene gezogen wird (das Bild darunter bleibt), und
            ' rechnet neu, sobald sich darunter etwas aendert.
            Dim key = String.Join("|", "refined", MaskFingerprint(maskData),
                                  MaskGeometryKey(BuildMaskGeometry(geometry)),
                                  pipelineInputWidth, pipelineInputHeight, targetW, targetH, radius,
                                  GuideSampleFingerprint(guide), KeyPart(opacity))
            Dim cached = TryTakeMaskRaster(key, targetW, targetH)
            If cached IsNot Nothing Then Return cached

            Using pure = BuildPersistentMaskForOutput(maskData, geometry, pipelineInputWidth, pipelineInputHeight,
                                                      targetW, targetH, 1.0F, Nothing, ignoreDensity:=True)
                If pure Is Nothing Then Return Nothing
                Dim refined = PerformanceTraceService.Measure("Layers: refine the mask edge",
                                                              Function() RefineMaskWithGuide(pure, guide, radius, protectInterior:=True))
                If refined Is Nothing Then Return Nothing
                If opacity < 0.99999F Then ScaleAlpha8InPlace(refined, opacity)
                Return StoreMaskRaster(key, refined)
            End Using
        End Function

        ''' <summary>Eine Stichprobe des Fuehrungsbilds als Schluessel: 128 mal 128 Punkte im Raster
        ''' ueber das ganze Bild, dazu Groesse und Farbtyp. Kostet Mikrosekunden statt eines Durchgangs
        ''' ueber alle Punkte. Eine Aenderung, die zwischen die Stichproben faellt (ein einzelner
        ''' Retuschetupfer), laesst die alte Verfeinerung stehen, bis sich sonst etwas aendert - ein
        ''' Bild mit leicht veralteter Kante, nie ein falsches.</summary>
        Private Shared Function GuideSampleFingerprint(guide As SKBitmap) As String
            Dim w = guide.Width, h = guide.Height
            Dim bpp = Math.Max(1, guide.BytesPerPixel)
            Dim stride = guide.RowBytes
            Dim basePtr = guide.GetPixels()
            Const Samples As Integer = 128
            Dim take = Math.Min(bpp, 4)
            ' Die Stichproben gesammelt und gehasht. Kein eigener Rollhash: VB prueft Ganzzahlen auf
            ' Ueberlauf, eine Multiplikation im ULong wuerfe.
            Dim material(Samples * Samples * take - 1) As Byte
            Dim row(stride - 1) As Byte
            Dim k = 0
            For sy = 0 To Samples - 1
                Dim y = CInt(Math.Min(h - 1, (CLng(sy) * 2 + 1) * h \ (2 * Samples)))
                Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, stride)
                For sx = 0 To Samples - 1
                    Dim x = CInt(Math.Min(w - 1, (CLng(sx) * 2 + 1) * w \ (2 * Samples)))
                    Array.Copy(row, x * bpp, material, k, take)
                    k += take
                Next
            Next
            Dim hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(material))
            Return String.Join(":", w, h, CInt(guide.ColorType), hash)
        End Function

        ''' <summary>Jeden Punkt einer Alpha8-Maske mit <paramref name="factor"/> malnehmen.</summary>
        Private Shared Sub ScaleAlpha8InPlace(mask As SKBitmap, factor As Single)
            Dim stride = mask.RowBytes
            Dim buffer(stride * mask.Height - 1) As Byte
            Marshal.Copy(mask.GetPixels(), buffer, 0, buffer.Length)
            Dim f = Clamp(factor, 0, 1)
            For i = 0 To buffer.Length - 1
                buffer(i) = CByte(Math.Round(buffer(i) * f))
            Next
            Marshal.Copy(buffer, 0, mask.GetPixels(), buffer.Length)
        End Sub

        ''' <summary>KANTE VERFEINERN UEBER DIE GANZE MASKE: der Fuehrungsfilter (He, Sun und Tang,
        ''' Farbform mit 3x3-Inverse) mit dem Farbbild als Fuehrung, Fenster mit Radius
        ''' <paramref name="radius"/>, Regularisierung 1e-3. In jedem Fenster wird die Maske als lineare
        ''' Funktion der drei Farbkanaele angesetzt: wo sich ein Haar vom Grund abhebt, bekommt es
        ''' seine eigene Deckung, auch wenn die Maske es nicht enthielt.
        '''
        ''' Gerechnet in Kacheln von 512 Punkten mit einem Rand von zweimal dem Radius; innerhalb der
        ''' Kachel ist das Ergebnis genau das des Filters ueber das ganze Bild (a und b haengen am
        ''' Fenster r, das Ergebnis an a und b im Fenster r). Hoechstens vier Kacheln zugleich, weil
        ''' jede ihre Felder samt Rand selbst anlegt (bei Radius 128 rund 100 MB).
        '''
        ''' <paramref name="protectInterior"/>: das tiefe Innere bleibt, was die Maske war. Ein Punkt,
        ''' der weiter als der Radius innerhalb der Grenze (Deckung ab der Haelfte) liegt, behaelt
        ''' seinen Wert; zwischen halbem und ganzem Radius wird uebergeblendet, damit keine Naht
        ''' entsteht. Ohne das riss der Filter bei grossen Radien auf Kanten mit wenig Kontrast das
        ''' Innere auf (Haar und Hemd vor dunkler Buehne wurden fleckig). Nach aussen braucht es keinen
        ''' Schutz: weiter als zweimal der Radius von jeder Deckung liefert der Filter genau 0.
        '''
        ''' <paramref name="mask"/> ist Alpha8, <paramref name="guide"/> gleich gross in beliebigem
        ''' Farbtyp. Rueckgabe eine neue Alpha8-Maske derselben Groesse.</summary>
        Public Shared Function RefineMaskWithGuide(mask As SKBitmap, guide As SKBitmap, radius As Integer,
                                                   Optional protectInterior As Boolean = True) As SKBitmap
            If mask Is Nothing OrElse guide Is Nothing OrElse radius <= 0 Then Return Nothing
            Dim w = mask.Width, h = mask.Height
            If w <= 0 OrElse h <= 0 OrElse guide.Width <> w OrElse guide.Height <> h Then Return Nothing
            radius = Math.Min(radius, Math.Max(1, Math.Max(w, h)))

            ' Maske als Bytes ohne Zeilenpolster.
            Dim raw(w * h - 1) As Byte
            Using alpha = If(mask.ColorType = SKColorType.Alpha8, Nothing, CopyBitmap(mask, SKColorType.Alpha8))
                Dim src = If(alpha, mask)
                Dim stride = src.RowBytes
                Dim buffer(stride * h - 1) As Byte
                Marshal.Copy(src.GetPixels(), buffer, 0, buffer.Length)
                For y = 0 To h - 1
                    Array.Copy(buffer, y * stride, raw, y * w, w)
                Next
            End Using

            ' Fuehrung als drei Kanaele von 0 bis 1.
            Dim red(w * h - 1) As Single, green(w * h - 1) As Single, blue(w * h - 1) As Single
            Using bgra = If(guide.ColorType = SKColorType.Bgra8888, Nothing, CopyBitmap(guide, SKColorType.Bgra8888))
                Dim src = If(bgra, guide)
                Dim stride = src.RowBytes
                Dim basePtr = src.GetPixels()
                ForEachRow(w, h,
                    Sub(y)
                    Dim row(w * 4 - 1) As Byte
                    Marshal.Copy(IntPtr.Add(basePtr, y * stride), row, 0, w * 4)
                    Dim o = y * w
                    For x = 0 To w - 1
                        blue(o + x) = row(x * 4) / 255.0F
                        green(o + x) = row(x * 4 + 1) / 255.0F
                        red(o + x) = row(x * 4 + 2) / 255.0F
                    Next
                    End Sub)
            End Using

            Dim result(w * h - 1) As Byte
            Dim tilesX = (w + MaskEdgeRefineTile - 1) \ MaskEdgeRefineTile
            Dim tilesY = (h + MaskEdgeRefineTile - 1) \ MaskEdgeRefineTile
            Dim guideChannels = New Single()() {red, green, blue}
            Parallel.For(0, tilesX * tilesY, New ParallelOptions With {.MaxDegreeOfParallelism = 4},
                Sub(t)
                    Dim tx = t Mod tilesX, ty = t \ tilesX
                    Dim tile = New SKRectI(tx * MaskEdgeRefineTile, ty * MaskEdgeRefineTile,
                                           Math.Min(w, (tx + 1) * MaskEdgeRefineTile), Math.Min(h, (ty + 1) * MaskEdgeRefineTile))
                    WholeMaskGuidedTile(guideChannels, raw, result, w, h, tile, radius)
                End Sub)

            If protectInterior Then
                ' Abstand jedes Punkts zum naechsten Punkt AUSSERHALB der Maske; der Bildrand zaehlt
                ' nicht als aussen (eine Maske, die an den Rand stoesst, ist dort nicht zu Ende).
                Dim cap = Math.Min(250, radius + 2)
                Dim depth = SquaredDistanceToFeature(raw, w, h, cap, featureInside:=False,
                                                     areaTouchesImage:=(True, True, True, True))
                Dim near = radius / 2.0
                Dim span = Math.Max(1.0, radius - near)
                ForEachRow(w, h,
                    Sub(y)
                    Dim o = y * w
                    For x = 0 To w - 1
                        Dim i = o + x
                        If raw(i) < 128 Then Continue For
                        Dim d = Math.Sqrt(depth(i))
                        If d <= near Then Continue For
                        Dim keep = Math.Min(1.0, (d - near) / span)
                        result(i) = CByte(Math.Round(result(i) * (1.0 - keep) + raw(i) * keep))
                    Next
                    End Sub)
            End If

            Dim refined = New SKBitmap(New SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul))
            Dim outStride = refined.RowBytes
            If outStride = w Then
                Marshal.Copy(result, 0, refined.GetPixels(), result.Length)
            Else
                Dim padded(outStride * h - 1) As Byte
                For y = 0 To h - 1
                    Array.Copy(result, y * w, padded, y * outStride, w)
                Next
                Marshal.Copy(padded, 0, refined.GetPixels(), padded.Length)
            End If
            Return refined
        End Function

        ''' <summary>Der Fuehrungsfilter fuer EINE Kachel der ganzen Maske. Mittel ueber Kastenfenster
        ''' mit laufenden Summen, am Rand des Rechenrechtecks auf dessen Flaeche gekuerzt.</summary>
        Private Shared Sub WholeMaskGuidedTile(guide As Single()(), raw As Byte(), result As Byte(),
                                               w As Integer, h As Integer, tile As SKRectI, r As Integer)
            Dim margin = 2 * r + 1
            Dim ex0 = Math.Max(0, tile.Left - margin), ey0 = Math.Max(0, tile.Top - margin)
            Dim ex1 = Math.Min(w, tile.Right + margin), ey1 = Math.Min(h, tile.Bottom + margin)
            Dim ew = ex1 - ex0, eh = ey1 - ey0, en = ew * eh
            Dim tmp(en - 1) As Single

            Dim ic(2)() As Single
            For c = 0 To 2
                ic(c) = New Single(en - 1) {}
                For y = 0 To eh - 1
                    Array.Copy(guide(c), (ey0 + y) * w + ex0, ic(c), y * ew, ew)
                Next
            Next
            Dim p(en - 1) As Single
            For y = 0 To eh - 1
                Dim srcRow = (ey0 + y) * w + ex0
                For x = 0 To ew - 1
                    p(y * ew + x) = raw(srcRow + x) / 255.0F
                Next
            Next

            Dim meanP = BoxMean(p, ew, eh, r, tmp)
            Dim meanI(2)() As Single, meanIP(2)() As Single
            Dim product(en - 1) As Single
            For c = 0 To 2
                meanI(c) = BoxMean(ic(c), ew, eh, r, tmp)
                Dim channel = ic(c)
                For i = 0 To en - 1
                    product(i) = channel(i) * p(i)
                Next
                meanIP(c) = BoxMean(product, ew, eh, r, tmp)
            Next
            ' Die sechs Momente der Farbe, symmetrisch: rr, rg, rb, gg, gb, bb.
            Dim pairs = New(Integer, Integer)() {(0, 0), (0, 1), (0, 2), (1, 1), (1, 2), (2, 2)}
            Dim meanII(5)() As Single
            For k = 0 To 5
                Dim a = ic(pairs(k).Item1), b = ic(pairs(k).Item2)
                For i = 0 To en - 1
                    product(i) = a(i) * b(i)
                Next
                meanII(k) = BoxMean(product, ew, eh, r, tmp)
            Next

            Dim a0(en - 1) As Single, a1(en - 1) As Single, a2(en - 1) As Single, bb(en - 1) As Single
            Dim eps = MaskEdgeRefineEpsilon
            For i = 0 To en - 1
                Dim m0 As Double = meanI(0)(i), m1 As Double = meanI(1)(i), m2 As Double = meanI(2)(i)
                Dim mp As Double = meanP(i)
                Dim s00 = meanII(0)(i) - m0 * m0 + eps
                Dim s01 = meanII(1)(i) - m0 * m1
                Dim s02 = meanII(2)(i) - m0 * m2
                Dim s11 = meanII(3)(i) - m1 * m1 + eps
                Dim s12 = meanII(4)(i) - m1 * m2
                Dim s22 = meanII(5)(i) - m2 * m2 + eps
                Dim c0 = meanIP(0)(i) - m0 * mp
                Dim c1 = meanIP(1)(i) - m1 * mp
                Dim c2 = meanIP(2)(i) - m2 * mp
                ' Inverse der symmetrischen 3x3-Matrix ueber die Adjunkte.
                Dim i00 = s11 * s22 - s12 * s12, i01 = s02 * s12 - s01 * s22, i02 = s01 * s12 - s02 * s11
                Dim i11 = s00 * s22 - s02 * s02, i12 = s01 * s02 - s00 * s12, i22 = s00 * s11 - s01 * s01
                Dim det = s00 * i00 + s01 * i01 + s02 * i02
                Dim x0 = 0.0, x1 = 0.0, x2 = 0.0
                If Math.Abs(det) > 1.0E-18 Then
                    x0 = (i00 * c0 + i01 * c1 + i02 * c2) / det
                    x1 = (i01 * c0 + i11 * c1 + i12 * c2) / det
                    x2 = (i02 * c0 + i12 * c1 + i22 * c2) / det
                End If
                a0(i) = CSng(x0) : a1(i) = CSng(x1) : a2(i) = CSng(x2)
                bb(i) = CSng(mp - x0 * m0 - x1 * m1 - x2 * m2)
            Next

            Dim ma0 = BoxMean(a0, ew, eh, r, tmp)
            Dim ma1 = BoxMean(a1, ew, eh, r, tmp)
            Dim ma2 = BoxMean(a2, ew, eh, r, tmp)
            Dim mb = BoxMean(bb, ew, eh, r, tmp)
            For y = tile.Top To tile.Bottom - 1
                For x = tile.Left To tile.Right - 1
                    Dim i = (y - ey0) * ew + (x - ex0)
                    Dim q = mb(i) + ma0(i) * ic(0)(i) + ma1(i) * ic(1)(i) + ma2(i) * ic(2)(i)
                    result(y * w + x) = CByte(Math.Max(0.0F, Math.Min(255.0F, CSng(Math.Round(q * 255.0F)))))
                Next
            Next
        End Sub

        ''' <summary>Mittel ueber das Fenster (2r+1) zum Quadrat, am Rand auf das Rechteck gekuerzt:
        ''' erst waagerecht, dann senkrecht, je ueber eine laufende Summe. Gekuerzt ist das Fenster
        ''' ein Rechteck, das Mittel aus beiden Durchgaengen also genau.</summary>
        Private Shared Function BoxMean(src As Single(), w As Integer, h As Integer, r As Integer, tmp As Single()) As Single()
            Dim dst(w * h - 1) As Single
            For y = 0 To h - 1
                Dim row = y * w
                Dim sum = 0.0
                Dim lo = 0, hi = -1
                For x = 0 To w - 1
                    Dim nlo = Math.Max(0, x - r), nhi = Math.Min(w - 1, x + r)
                    While hi < nhi
                        hi += 1
                        sum += src(row + hi)
                    End While
                    While lo < nlo
                        sum -= src(row + lo)
                        lo += 1
                    End While
                    tmp(row + x) = CSng(sum / (hi - lo + 1))
                Next
            Next
            Dim colSum(w - 1) As Double
            Dim clo = 0, chi = -1
            For y = 0 To h - 1
                Dim nlo = Math.Max(0, y - r), nhi = Math.Min(h - 1, y + r)
                While chi < nhi
                    chi += 1
                    Dim row = chi * w
                    For x = 0 To w - 1
                        colSum(x) += tmp(row + x)
                    Next
                End While
                While clo < nlo
                    Dim row = clo * w
                    For x = 0 To w - 1
                        colSum(x) -= tmp(row + x)
                    Next
                    clo += 1
                End While
                Dim count = chi - clo + 1
                Dim outRow = y * w
                For x = 0 To w - 1
                    dst(outRow + x) = CSng(colSum(x) / count)
                Next
            Next
            Return dst
        End Function

        ''' <summary>Ein Raster in der Groesse seines Rechtecks in ein leeres Alpha8 der Groesse
        ''' <paramref name="width"/> mal <paramref name="height"/> setzen.</summary>
        Public Shared Function PlaceMaskRegion(region As SKBitmap, rect As SKRectI, width As Integer, height As Integer) As SKBitmap
            Dim full = New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
            Dim fullRow = full.RowBytes
            Dim buffer(fullRow * height - 1) As Byte
            If region IsNot Nothing AndAlso rect.Width > 0 AndAlso rect.Height > 0 Then
                Using alpha = If(region.ColorType = SKColorType.Alpha8, Nothing, CopyBitmap(region, SKColorType.Alpha8))
                    Dim source = If(alpha, region)
                    Dim srcRow = source.RowBytes
                    Dim row(srcRow - 1) As Byte
                    Dim basePtr = source.GetPixels()
                    For y As Integer = 0 To Math.Min(rect.Height, source.Height) - 1
                        Dim ty = rect.Top + y
                        If ty < 0 OrElse ty >= height Then Continue For
                        Marshal.Copy(IntPtr.Add(basePtr, y * srcRow), row, 0, srcRow)
                        For x As Integer = 0 To Math.Min(rect.Width, source.Width) - 1
                            Dim tx = rect.Left + x
                            If tx < 0 OrElse tx >= width Then Continue For
                            buffer(ty * fullRow + tx) = row(x)
                        Next
                    Next
                End Using
            End If
            Marshal.Copy(buffer, 0, full.GetPixels(), buffer.Length)
            Return full
        End Function

        ''' <summary>Kantenlänge der Kacheln, in denen der Führungsfilter rechnet. Begrenzt den
        ''' Speicher: dreizehn Summenfelder in Double je Kachel samt Rand, statt je Bild.</summary>
        Private Const RefineTileSize As Integer = 256

        ''' <summary>KANTE VERFEINERN: die Grenze der Auswahl in einem Saum der Breite
        ''' <paramref name="amount"/> am Bild entlangführen, ohne Modell. Für Haare, Fell und dünne
        ''' Zweige, an denen eine Auswahl aus Objekterkennung, Zauberstab oder Pinsel hart und zu grob
        ''' liegt.
        '''
        ''' Das Verfahren ist der Führungsfilter (He, Sun und Tang, „Guided Image Filtering", 2010),
        ''' mit dem FARBBILD als Führung: in jedem Fenster wird die Maske als lineare Funktion der
        ''' drei Farbkanäle angesetzt, und wo sich die Farbe ändert, darf sich die Maske mitändern.
        ''' Ein Haar, das sich vom Hintergrund abhebt, bekommt so seine eigene Deckung, auch wenn die
        ''' Auswahl es gar nicht enthielt; die Fläche dazwischen bleibt, was sie war.
        '''
        ''' Gerechnet wird NUR im Saum um die Grenze (Abstand bis <paramref name="amount"/> nach
        ''' innen und außen). Innen bleibt volle Deckung, außen keine; der Filter zöge sonst auf
        ''' großen gleichförmigen Flächen die Maske ins Grau. Ein Bildrand, an den die Auswahl stößt,
        ''' ist keine Grenze (wie beim Verkleinern).
        '''
        ''' <paramref name="guide"/> ist das Bild in DERSELBEN Größe wie das Koordinatensystem der
        ''' Auswahl (Anzeigeraum), wie beim Zauberstab. Rückgabe Nothing, wenn danach nichts mehr
        ''' ausgewählt ist.</summary>
        Public Shared Function RefineSelectionEdge(mask As SKBitmap, rect As SKRectI, guide As SKBitmap,
                                                   amount As Integer) As (Mask As SKBitmap, Rect As SKRectI)?
            If mask Is Nothing OrElse guide Is Nothing OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing
            Dim imageWidth = guide.Width, imageHeight = guide.Height
            If imageWidth <= 0 OrElse imageHeight <= 0 Then Return Nothing
            amount = Math.Max(1, Math.Min(SelectionModifyMaxPixels, amount))
            Dim pad = amount + 2
            Dim area = New SKRectI(Math.Max(0, rect.Left - pad), Math.Max(0, rect.Top - pad),
                                   Math.Min(imageWidth, rect.Right + pad), Math.Min(imageHeight, rect.Bottom + pad))
            Dim w = area.Width, h = area.Height
            If w <= 0 OrElse h <= 0 Then Return Nothing
            Dim source = ReadMaskIntoArea(mask, rect, area)

            ' Der Saum: höchstens AMOUNT von der Grenze entfernt, innen wie außen.
            Dim touches = (area.Left = 0, area.Top = 0, area.Right = imageWidth, area.Bottom = imageHeight)
            Dim toInside = SquaredDistanceToFeature(source, w, h, amount + 2, featureInside:=True)
            Dim toOutside = SquaredDistanceToFeature(source, w, h, amount + 2, featureInside:=False,
                                                     areaTouchesImage:=touches)
            Dim limit = amount * amount
            Dim band(w * h - 1) As Boolean
            Dim anyBand = False
            For i As Integer = 0 To band.Length - 1
                If toInside(i) <= limit AndAlso toOutside(i) <= limit Then
                    band(i) = True
                    anyBand = True
                End If
            Next
            If Not anyBand Then Return CropAreaToOccupied(source, area)

            ' Das Führungsbild im Rechteck der Rechnung, Kanäle 0 bis 1.
            Dim guideBgra As SKBitmap = If(guide.ColorType = SKColorType.Bgra8888, guide, CopyBitmap(guide, SKColorType.Bgra8888))
            Dim red(w * h - 1) As Single, green(w * h - 1) As Single, blue(w * h - 1) As Single
            Try
                Dim rowBytes = guideBgra.RowBytes
                Dim row(w * 4 - 1) As Byte
                Dim basePtr = guideBgra.GetPixels()
                For y As Integer = 0 To h - 1
                    Marshal.Copy(IntPtr.Add(basePtr, (area.Top + y) * rowBytes + area.Left * 4), row, 0, w * 4)
                    For x As Integer = 0 To w - 1
                        Dim i = y * w + x
                        blue(i) = row(x * 4) / 255.0F
                        green(i) = row(x * 4 + 1) / 255.0F
                        red(i) = row(x * 4 + 2) / 255.0F
                    Next
                Next
            Finally
                If Not Object.ReferenceEquals(guideBgra, guide) Then guideBgra.Dispose()
            End Try

            ' Das Fenster ist so breit wie der Saum. Ein Punkt erfährt nur aus seinem Fenster, was
            ' ausgewählt ist: mit halb so breitem Fenster bekam ein Haar am äußeren Rand des Saums
            ' keinen ausgewählten Punkt mehr zu sehen und blieb leer (gemessen: 111 statt über 128).
            Dim radius = Math.Max(2, amount)
            Dim result = CType(source.Clone(), Byte())
            Dim tiles As New List(Of SKRectI)()
            For tileTop As Integer = 0 To h - 1 Step RefineTileSize
                For tileLeft As Integer = 0 To w - 1 Step RefineTileSize
                    Dim tile = New SKRectI(tileLeft, tileTop, Math.Min(w, tileLeft + RefineTileSize), Math.Min(h, tileTop + RefineTileSize))
                    Dim hasBand = False
                    For y As Integer = tile.Top To tile.Bottom - 1
                        For x As Integer = tile.Left To tile.Right - 1
                            If band(y * w + x) Then hasBand = True : Exit For
                        Next
                        If hasBand Then Exit For
                    Next
                    If hasBand Then tiles.Add(tile)
                Next
            Next
            ' Die Kacheln sind unabhängig: jede liest nur und schreibt nur in ihr eigenes Rechteck.
            ' Auf vier Fäden begrenzt, weil jede Kachel ihre Summenfelder samt Rand selbst anlegt
            ' (bei Betrag 50 rund 20 MB).
            Parallel.For(0, tiles.Count, New ParallelOptions With {.MaxDegreeOfParallelism = 4},
                         Sub(t) GuidedFilterTile(red, green, blue, source, band, result, w, h, tiles(t), radius))
            Return CropAreaToOccupied(result, area)
        End Function

        ''' <summary>Regularisierung des Führungsfilters, bezogen auf Kanäle von 0 bis 1. Klein, damit
        ''' die Maske Farbkanten folgt; eine Fläche mit Rauschen (Varianz um 1e-4) wird dadurch noch
        ''' nicht zur Kante.</summary>
        Private Const RefineEpsilon As Double = 0.0001

        ''' <summary>Der Führungsfilter für EINE Kachel. Gerechnet wird auf der Kachel samt zweimal dem
        ''' Fensterradius als Rand: einmal für die Koeffizienten a und b, einmal für deren Mittel.
        ''' Fenster am Rand des Rechenrechtecks werden auf dessen Fläche gekürzt und durch ihre echte
        ''' Größe geteilt.</summary>
        Private Shared Sub GuidedFilterTile(red As Single(), green As Single(), blue As Single(), source As Byte(),
                                            band As Boolean(), result As Byte(), w As Integer, h As Integer,
                                            tile As SKRectI, radius As Integer)
            Dim outer = New SKRectI(Math.Max(0, tile.Left - 2 * radius), Math.Max(0, tile.Top - 2 * radius),
                                    Math.Min(w, tile.Right + 2 * radius), Math.Min(h, tile.Bottom + 2 * radius))
            Dim ow = outer.Width, oh = outer.Height
            ' Dreizehn Summenfelder: I (3), p, I*I (6), I*p (3).
            Const Channels As Integer = 13
            Dim sums(Channels - 1)() As Double
            For c As Integer = 0 To Channels - 1
                sums(c) = New Double((ow + 1) * (oh + 1) - 1) {}
            Next
            Dim v(Channels - 1) As Double
            For y As Integer = 0 To oh - 1
                Dim rowSum(Channels - 1) As Double
                For x As Integer = 0 To ow - 1
                    Dim i = (outer.Top + y) * w + outer.Left + x
                    Dim r As Double = red(i), g As Double = green(i), b As Double = blue(i)
                    Dim p = source(i) / 255.0
                    v(0) = r : v(1) = g : v(2) = b : v(3) = p
                    v(4) = r * r : v(5) = r * g : v(6) = r * b : v(7) = g * g : v(8) = g * b : v(9) = b * b
                    v(10) = r * p : v(11) = g * p : v(12) = b * p
                    Dim o = (y + 1) * (ow + 1) + x + 1
                    Dim above = y * (ow + 1) + x + 1
                    For c As Integer = 0 To Channels - 1
                        rowSum(c) += v(c)
                        sums(c)(o) = sums(c)(above) + rowSum(c)
                    Next
                Next
            Next

            ' Koeffizienten auf der Kachel samt einem Radius Rand.
            Dim mid = New SKRectI(Math.Max(outer.Left, tile.Left - radius), Math.Max(outer.Top, tile.Top - radius),
                                  Math.Min(outer.Right, tile.Right + radius), Math.Min(outer.Bottom, tile.Bottom + radius))
            Dim mw = mid.Width, mh = mid.Height
            Dim coef(3)() As Double
            For c As Integer = 0 To 3
                coef(c) = New Double(mw * mh - 1) {}
            Next
            Dim m(Channels - 1) As Double
            For y As Integer = 0 To mh - 1
                For x As Integer = 0 To mw - 1
                    Dim cx = mid.Left + x - outer.Left, cy = mid.Top + y - outer.Top
                    Dim x0 = Math.Max(0, cx - radius), x1 = Math.Min(ow, cx + radius + 1)
                    Dim y0 = Math.Max(0, cy - radius), y1 = Math.Min(oh, cy + radius + 1)
                    Dim n = CDbl((x1 - x0) * (y1 - y0))
                    For c As Integer = 0 To Channels - 1
                        Dim s = sums(c)
                        m(c) = (s(y1 * (ow + 1) + x1) - s(y0 * (ow + 1) + x1) - s(y1 * (ow + 1) + x0) + s(y0 * (ow + 1) + x0)) / n
                    Next
                    ' Kovarianz der Farbe (symmetrisch) plus Regularisierung, und Kovarianz Farbe zu Maske.
                    Dim srr = m(4) - m(0) * m(0) + RefineEpsilon, srg = m(5) - m(0) * m(1), srb = m(6) - m(0) * m(2)
                    Dim sgg = m(7) - m(1) * m(1) + RefineEpsilon, sgb = m(8) - m(1) * m(2)
                    Dim sbb = m(9) - m(2) * m(2) + RefineEpsilon
                    Dim cr = m(10) - m(0) * m(3), cg = m(11) - m(1) * m(3), cb = m(12) - m(2) * m(3)
                    ' 3x3 symmetrisch invertieren (Adjunkte).
                    Dim i00 = sgg * sbb - sgb * sgb, i01 = srb * sgb - srg * sbb, i02 = srg * sgb - srb * sgg
                    Dim i11 = srr * sbb - srb * srb, i12 = srb * srg - srr * sgb, i22 = srr * sgg - srg * srg
                    Dim det = srr * i00 + srg * i01 + srb * i02
                    Dim ar = 0.0, ag = 0.0, ab = 0.0
                    If Math.Abs(det) > 1.0E-18 Then
                        ar = (i00 * cr + i01 * cg + i02 * cb) / det
                        ag = (i01 * cr + i11 * cg + i12 * cb) / det
                        ab = (i02 * cr + i12 * cg + i22 * cb) / det
                    End If
                    Dim k = y * mw + x
                    coef(0)(k) = ar : coef(1)(k) = ag : coef(2)(k) = ab
                    coef(3)(k) = m(3) - ar * m(0) - ag * m(1) - ab * m(2)
                Next
            Next

            ' Die Koeffizienten mitteln und auf die Kachel anwenden, nur im Saum.
            Dim coefSums(3)() As Double
            For c As Integer = 0 To 3
                Dim s = New Double((mw + 1) * (mh + 1) - 1) {}
                Dim src = coef(c)
                For y As Integer = 0 To mh - 1
                    Dim rowSum = 0.0
                    For x As Integer = 0 To mw - 1
                        rowSum += src(y * mw + x)
                        s((y + 1) * (mw + 1) + x + 1) = s(y * (mw + 1) + x + 1) + rowSum
                    Next
                Next
                coefSums(c) = s
            Next
            For y As Integer = tile.Top To tile.Bottom - 1
                For x As Integer = tile.Left To tile.Right - 1
                    Dim i = y * w + x
                    If Not band(i) Then Continue For
                    Dim cx = x - mid.Left, cy = y - mid.Top
                    Dim x0 = Math.Max(0, cx - radius), x1 = Math.Min(mw, cx + radius + 1)
                    Dim y0 = Math.Max(0, cy - radius), y1 = Math.Min(mh, cy + radius + 1)
                    Dim n = CDbl((x1 - x0) * (y1 - y0))
                    Dim mc(3) As Double
                    For c As Integer = 0 To 3
                        Dim s = coefSums(c)
                        mc(c) = (s(y1 * (mw + 1) + x1) - s(y0 * (mw + 1) + x1) - s(y1 * (mw + 1) + x0) + s(y0 * (mw + 1) + x0)) / n
                    Next
                    Dim q = mc(0) * red(i) + mc(1) * green(i) + mc(2) * blue(i) + mc(3)
                    result(i) = CByte(Math.Max(0.0, Math.Min(255.0, Math.Round(q * 255.0))))
                Next
            Next
        End Sub

        ''' <summary>Spalten je Block im senkrechten Durchgang von SquaredDistanceToFeature: genug,
        ''' dass ein Block die Zeilen des Speichers in ganzen Stuecken liest, und genug Bloecke fuer
        ''' alle Kerne.</summary>
        Private Const DistanceColumnBlock As Integer = 32

        ''' <summary>Zeilen je Block im waagerechten Durchgang von SquaredDistanceToFeature.</summary>
        Private Const DistanceRowBlock As Integer = 16

        ''' <summary>Quadrierter euklidischer Abstand jedes Punktes zum nächsten MERKMALSPUNKT,
        ''' gedeckelt bei <paramref name="cap"/>² (darüber interessiert der Wert nicht, und so passt er
        ''' in 16 Bit). Merkmal ist mit <paramref name="featureInside"/> ein Punkt der Auswahl (Alpha ab
        ''' der Hälfte), sonst einer außerhalb. Zwei Durchgänge nach Felzenszwalb und Huttenlocher:
        ''' erst senkrecht je Spalte, dann die untere Hülle der Parabeln je Zeile.
        '''
        ''' <paramref name="areaTouchesImage"/> sagt, an welchen Seiten das Rechteck am Bildrand liegt.
        ''' Wird nach Punkten AUSSERHALB gesucht, gilt eine Seite, die NICHT am Bildrand liegt, als
        ''' außen: dort geht das Bild weiter, und es ist nicht ausgewählt.</summary>
        Private Shared Function SquaredDistanceToFeature(source As Byte(), w As Integer, h As Integer, cap As Integer,
                                                         featureInside As Boolean,
                                                         Optional areaTouchesImage As (Left As Boolean, Top As Boolean, Right As Boolean, Bottom As Boolean) = Nothing) As UShort()
            Dim capSq = CInt(Math.Min(65535, cap * cap))
            Dim g(w * h - 1) As UShort
            ' Beide Durchgaenge rechnen jede Spalte bzw. Zeile fuer sich, lesen nur die Eingabe des
            ' Durchgangs und schreiben nur in ihre eigene Spalte bzw. Zeile. In Bloecken auf mehrere
            ' Kerne verteilt ist das Ergebnis deshalb Punkt fuer Punkt dasselbe; je Block liegen die
            ' Hilfsfelder einmal an (Pruefung "Auswahl: Abstandskarten auf mehreren Kernen bytegleich").
            Dim spread = Not SerialGeometryForChecks AndAlso CLng(w) * h >= ParallelPixelThreshold
            ' Senkrecht: Abstand zum nächsten Merkmal in derselben Spalte.
            Dim columnBlock = If(spread, DistanceColumnBlock, Math.Max(1, w))
            Dim columnBlocks = (w + columnBlock - 1) \ columnBlock
            Dim columnPass =
                Sub(blockIndex As Integer)
                    Dim column(h - 1) As Integer
                    For x As Integer = blockIndex * columnBlock To Math.Min(w, (blockIndex + 1) * columnBlock) - 1
                        Dim last = Integer.MinValue \ 2
                        If Not featureInside AndAlso Not areaTouchesImage.Top Then last = -1
                        For y As Integer = 0 To h - 1
                            Dim isFeature = (source(y * w + x) >= 128) = featureInside
                            If isFeature Then last = y
                            column(y) = If(last = Integer.MinValue \ 2, Integer.MaxValue, y - last)
                        Next
                        last = Integer.MaxValue \ 2
                        If Not featureInside AndAlso Not areaTouchesImage.Bottom Then last = h
                        For y As Integer = h - 1 To 0 Step -1
                            Dim isFeature = (source(y * w + x) >= 128) = featureInside
                            If isFeature Then last = y
                            If last <> Integer.MaxValue \ 2 Then column(y) = Math.Min(column(y), last - y)
                        Next
                        For y As Integer = 0 To h - 1
                            Dim d = column(y)
                            g(y * w + x) = CUShort(If(d >= cap, capSq, Math.Min(capSq, d * d)))
                        Next
                    Next
                End Sub
            ' Waagerecht: untere Hülle der Parabeln f(q) + (x - q)² je Zeile.
            Dim result(w * h - 1) As UShort
            Dim offLeft = Not featureInside AndAlso Not areaTouchesImage.Left
            Dim offRight = Not featureInside AndAlso Not areaTouchesImage.Right
            Dim rowBlock = If(spread, DistanceRowBlock, Math.Max(1, h))
            Dim rowBlocks = (h + rowBlock - 1) \ rowBlock
            Dim rowPass =
                Sub(blockIndex As Integer)
                    Dim f(w + 1) As Double
                    Dim v(w + 1) As Integer
                    Dim z(w + 2) As Double
                    Dim positions(w + 1) As Integer
                    For y As Integer = blockIndex * rowBlock To Math.Min(h, (blockIndex + 1) * rowBlock) - 1
                        ' Liegt die Seite nicht am Bildrand, steht dort ein gedachter Punkt außerhalb, eine
                        ' Spalte vor bzw. hinter dem Rechteck. Er wird als eigene Parabel mitgeführt.
                        Dim n = 0
                        If offLeft Then f(n) = 0 : positions(n) = -1 : n += 1
                        For x As Integer = 0 To w - 1
                            f(n) = g(y * w + x) : positions(n) = x : n += 1
                        Next
                        If offRight Then f(n) = 0 : positions(n) = w : n += 1
                        Dim k = 0
                        v(0) = 0 : z(0) = Double.NegativeInfinity : z(1) = Double.PositiveInfinity
                        For q As Integer = 1 To n - 1
                            Dim s As Double
                            Do
                                Dim pq = positions(q), pv = positions(v(k))
                                s = ((f(q) + CDbl(pq) * pq) - (f(v(k)) + CDbl(pv) * pv)) / (2.0 * (pq - pv))
                                If s <= z(k) AndAlso k > 0 Then k -= 1 Else Exit Do
                            Loop
                            If s <= z(k) Then
                                ' k = 0 und die neue Parabel liegt überall darunter: sie ersetzt die erste.
                                v(0) = q : z(0) = Double.NegativeInfinity : z(1) = Double.PositiveInfinity
                                Continue For
                            End If
                            k += 1
                            v(k) = q : z(k) = s : z(k + 1) = Double.PositiveInfinity
                        Next
                        k = 0
                        For x As Integer = 0 To w - 1
                            While z(k + 1) < x
                                k += 1
                            End While
                            Dim dx = x - positions(v(k))
                            Dim value = f(v(k)) + CDbl(dx) * dx
                            result(y * w + x) = CUShort(Math.Min(capSq, value))
                        Next
                    Next
                End Sub
            If spread Then
                Parallel.For(0, columnBlocks, columnPass)
                Parallel.For(0, rowBlocks, rowPass)
            Else
                columnPass(0)
                rowPass(0)
            End If
            Return result
        End Function

        ''' <summary>Vergrößern: ausgewählt bleibt, was drin war; außen kommt dazu, was höchstens
        ''' AMOUNT entfernt liegt, mit einem Bildpunkt Übergang.</summary>
        Private Shared Sub RampFromOutsideDistance(squared As UShort(), result As Byte(), amount As Integer)
            For i As Integer = 0 To result.Length - 1
                Dim d = Math.Sqrt(squared(i))
                result(i) = CByte(Math.Max(0, Math.Min(255, Math.Round((amount + 1.0 - d) * 255.0))))
            Next
        End Sub

        ''' <summary>Verkleinern: ausgewählt bleibt, was mehr als AMOUNT vom nächsten Punkt außerhalb
        ''' entfernt liegt, mit einem Bildpunkt Übergang.</summary>
        Private Shared Sub RampFromInsideDistance(squared As UShort(), result As Byte(), amount As Integer)
            For i As Integer = 0 To result.Length - 1
                Dim d = Math.Sqrt(squared(i))
                result(i) = CByte(Math.Max(0, Math.Min(255, Math.Round((d - amount) * 255.0))))
            Next
        End Sub

        Private Shared Sub CopyBytesToAlpha8(source As Byte(), target As SKBitmap)
            Dim w = target.Width
            Dim row(target.RowBytes - 1) As Byte
            Dim pixels = target.GetPixels()
            For y As Integer = 0 To target.Height - 1
                Array.Clear(row, 0, row.Length)
                Array.Copy(source, y * w, row, 0, w)
                Marshal.Copy(row, 0, IntPtr.Add(pixels, y * target.RowBytes), target.RowBytes)
            Next
        End Sub

        Private Shared Function CopyAlpha8ToBytes(source As SKBitmap) As Byte()
            Dim w = source.Width
            Dim result(w * source.Height - 1) As Byte
            Dim row(source.RowBytes - 1) As Byte
            Dim pixels = source.GetPixels()
            For y As Integer = 0 To source.Height - 1
                Marshal.Copy(IntPtr.Add(pixels, y * source.RowBytes), row, 0, source.RowBytes)
                Array.Copy(row, 0, result, y * w, w)
            Next
            Return result
        End Function

        ''' <summary>Weicher Pinselstrich als Alpha8-Maske in der Größe von <paramref name="rect"/>
        ''' (Display-Bildraum). Die Strichpunkte liegen im Display-Bildraum; sie werden um rect.Left/Top
        ''' in die Stempel-lokalen Koordinaten verschoben. Für den Commit eines Strichs, danach über
        ''' ApplySelectionCandidate mit dem aktuellen Kombiniermodus verrechnet.
        '''
        ''' <paramref name="alpha"/> ist die Deckkraft des Strichs: 255 deckt voll, ein kleinerer Wert
        ''' gibt einen schwächeren Strich. Er begrenzt den HÖCHSTWERT des Stempels, er dämpft ihn nicht
        ''' nachträglich - der ganze Strich wird EINMAL als ein Pfad gezeichnet, also wird eine Stelle,
        ''' an der der Strich sich selbst überkreuzt, nicht dunkler als der Rest.</summary>
        Public Shared Function BuildSoftBrushStampMask(pts As IReadOnlyList(Of SKPoint), radius As Single,
                                                       softnessPx As Single, rect As SKRectI,
                                                       Optional alpha As Byte = 255,
                                                       Optional pressures As IReadOnlyList(Of Single) = Nothing) As SKBitmap
            If pts Is Nothing OrElse pts.Count = 0 OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing
            Dim local As New List(Of SKPoint)(pts.Count)
            For Each p In pts
                local.Add(New SKPoint(p.X - rect.Left, p.Y - rect.Top))
            Next
            Using rgba = New SKBitmap(rect.Width, rect.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul)
                Using canvas = New SKCanvas(rgba)
                    canvas.Clear(SKColors.Transparent)
                    DrawSoftMaskStroke(canvas, local, radius, softnessPx, New SKColor(255, 255, 255, alpha),
                                       pressures:=pressures)
                End Using
                Return AlphaMaskFrom(rgba)
            End Using
        End Function

        ''' <summary>Anteil der Toleranz, ueber den ein Punkt knapp jenseits der Grenze noch
        ''' teilweise zaehlt. Ein gerader Abfall, keine Kurve.</summary>
        Private Const ContentMatchFringe As Double = 0.25

        ''' <summary>
        ''' Der Farbvergleich eines Pinsels, der sich am Bildinhalt orientiert: je Bildpunkt in
        ''' <paramref name="rect"/> ein Gewicht 0..255, wie weit er zu dem gehoert, worueber der
        ''' Strich gefuehrt wurde. Zurueck kommt ein Feld in der Groesse des Rechtecks, zeilenweise.
        '''
        ''' Der Strich wird in TUPFER zerlegt, einen halben Radius auseinander, der erste am
        ''' Ansatz. Jeder Tupfer nimmt EINE Farbe, die unter seiner Mitte (Mittel aus drei mal
        ''' drei Punkten, damit Rauschen sie nicht verzieht), und vergleicht jeden Punkt in seinem
        ''' Kreis damit: groesster Kanalabstand, dieselbe Metrik wie der Zauberstab. Bis zur
        ''' Toleranz zaehlt ein Punkt voll, ein Viertel der Toleranz weiter faellt er gerade auf
        ''' null. Mit <paramref name="contiguous"/> zaehlt nur, was im Kreis mit der Mitte
        ''' zusammenhaengt (vierfach): der Strich laeuft dann nicht ueber eine Kante hinweg auf
        ''' eine gleichfarbige Flaeche dahinter. Punkte im Saum bekommen ihr Gewicht, tragen die
        ''' Flaeche aber nicht weiter.
        '''
        ''' Ueberlappende Tupfer addieren sich nicht: je Punkt gilt das groesste Gewicht, das
        ''' irgendein Tupfer ihm gab. Ein Tupfer, dessen Mitte ausserhalb des Bildes oder auf
        ''' einem durchsichtigen Punkt liegt, traegt nichts bei.
        '''
        ''' <paramref name="guide"/> ist das Bild, an dem verglichen wird, in den Koordinaten von
        ''' <paramref name="rect"/> und der Strichpunkte (Bgra8888 oder Rgba8888). Bei einem
        ''' vormultiplizierten Bild wird an den geraden Farben verglichen; ein durchsichtiger
        ''' Punkt gehoert nie dazu. Mit <paramref name="fixedSample"/> gilt diese eine Farbe fuer
        ''' alle Tupfer statt der unter der jeweiligen Mitte.
        '''
        ''' BEWUSST SO SCHLICHT: eine abgetastete Farbe je Tupfer und eine feste Grenze. Kein
        ''' Farbmodell aus mehreren Proben, keine Statistik, keine Korrektur der Farbe an der
        ''' Kante - das ist die lange veroeffentlichte Form dieses Pinsels, und hier bleibt es
        ''' dabei. Der Auswahl- und Maskenpinsel im Editor geht einen eigenen Weg mit gemerkter
        ''' Farbe, siehe <see cref="BuildStrokeContentWeights"/>.
        ''' </summary>
        Friend Shared Function BuildContentMatchWeights(guide As SKBitmap, rect As SKRectI,
                                                        pts As IReadOnlyList(Of SKPoint), radius As Single,
                                                        tolerance As Single, contiguous As Boolean,
                                                        Optional fixedSample As SKColor? = Nothing) As Byte()
            If guide Is Nothing OrElse pts Is Nothing OrElse pts.Count = 0 OrElse radius <= 0 Then Return Nothing
            If guide.ColorType <> SKColorType.Bgra8888 AndAlso guide.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim area = SKRectI.Intersect(rect, New SKRectI(0, 0, guide.Width, guide.Height))
            If rect.Width <= 0 OrElse rect.Height <= 0 OrElse area.Width <= 0 OrElse area.Height <= 0 Then Return Nothing
            Dim w = rect.Width, h = rect.Height
            Dim px = ReadStraightColors(guide, rect, area)
            If px Is Nothing Then Return Nothing

            Dim tol = Math.Max(0.0, Math.Min(1.0, tolerance)) * 255.0
            Dim fringe = tol * ContentMatchFringe
            Dim limit = tol + fringe

            Dim centers = StrokeDabCenters(pts, radius)
            Dim weights(w * h - 1) As Byte
            Dim seen As Integer() = If(contiguous, New Integer(w * h - 1) {}, Nothing)
            Dim stack As Integer() = If(contiguous, New Integer(1023) {}, Nothing)
            Dim r2 = CDbl(radius) * radius
            Dim reach = CInt(Math.Ceiling(radius))

            For dab = 0 To centers.Count - 1
                Dim cx = centers(dab).X - rect.Left, cy = centers(dab).Y - rect.Top
                Dim cxi = CInt(Math.Floor(cx)), cyi = CInt(Math.Floor(cy))
                If cxi < 0 OrElse cyi < 0 OrElse cxi >= w OrElse cyi >= h Then Continue For

                Dim sr, sg, sb As Integer
                If fixedSample.HasValue Then
                    sr = fixedSample.Value.Red : sg = fixedSample.Value.Green : sb = fixedSample.Value.Blue
                Else
                    If px((cyi * w + cxi) * 4 + 3) = 0 Then Continue For
                    Dim sumR = 0, sumG = 0, sumB = 0, count = 0
                    For yy = Math.Max(0, cyi - 1) To Math.Min(h - 1, cyi + 1)
                        For xx = Math.Max(0, cxi - 1) To Math.Min(w - 1, cxi + 1)
                            Dim o = (yy * w + xx) * 4
                            If px(o + 3) = 0 Then Continue For
                            sumR += px(o) : sumG += px(o + 1) : sumB += px(o + 2) : count += 1
                        Next
                    Next
                    If count = 0 Then Continue For
                    sr = (sumR + count \ 2) \ count : sg = (sumG + count \ 2) \ count : sb = (sumB + count \ 2) \ count
                End If

                Dim x0 = Math.Max(0, cxi - reach), x1 = Math.Min(w - 1, cxi + reach)
                Dim y0 = Math.Max(0, cyi - reach), y1 = Math.Min(h - 1, cyi + reach)

                If Not contiguous Then
                    For yy = y0 To y1
                        Dim ddy = yy + 0.5 - cy
                        For xx = x0 To x1
                            Dim ddx = xx + 0.5 - cx
                            If ddx * ddx + ddy * ddy > r2 Then Continue For
                            Dim idx = yy * w + xx
                            Dim weight = ContentMatchWeight(px, idx * 4, sr, sg, sb, tol, fringe, limit)
                            If weight > weights(idx) Then weights(idx) = weight
                        Next
                    Next
                    Continue For
                End If

                ' Zusammenhaengend: von der Mitte aus fluten. Bei der Probe unter der Mitte zaehlt die
                ' Mitte selbst immer, auch wenn das Mittel der Probe sie knapp verfehlt - sonst
                ' entstuende dort gar nichts.
                Dim mark = dab + 1
                Dim top = 0
                Dim startIdx = cyi * w + cxi
                stack(top) = startIdx : top += 1
                seen(startIdx) = mark
                Dim first = True
                While top > 0
                    top -= 1
                    Dim idx = stack(top)
                    Dim xx = idx Mod w, yy = idx \ w
                    Dim weight = ContentMatchWeight(px, idx * 4, sr, sg, sb, tol, fringe, limit)
                    If first Then
                        ' Nur bei der Probe unter der Mitte: dort ist die Mitte die Probe. Mit einer
                        ' festen Farbe zaehlt die Mitte wie jeder Punkt, und passt sie nicht, traegt
                        ' dieser Tupfer nichts bei.
                        If Not fixedSample.HasValue AndAlso px(idx * 4 + 3) <> 0 Then weight = 255
                        first = False
                    End If
                    If weight = 0 Then Continue While
                    If weight > weights(idx) Then weights(idx) = weight
                    ' Der Saum traegt die Flaeche nicht weiter.
                    If weight < 255 Then Continue While
                    If top + 4 > stack.Length Then Array.Resize(stack, stack.Length * 2)
                    If xx > x0 AndAlso seen(idx - 1) <> mark AndAlso InsideDab(xx - 1, yy, cx, cy, r2) Then
                        seen(idx - 1) = mark : stack(top) = idx - 1 : top += 1
                    End If
                    If xx < x1 AndAlso seen(idx + 1) <> mark AndAlso InsideDab(xx + 1, yy, cx, cy, r2) Then
                        seen(idx + 1) = mark : stack(top) = idx + 1 : top += 1
                    End If
                    If yy > y0 AndAlso seen(idx - w) <> mark AndAlso InsideDab(xx, yy - 1, cx, cy, r2) Then
                        seen(idx - w) = mark : stack(top) = idx - w : top += 1
                    End If
                    If yy < y1 AndAlso seen(idx + w) <> mark AndAlso InsideDab(xx, yy + 1, cx, cy, r2) Then
                        seen(idx + w) = mark : stack(top) = idx + w : top += 1
                    End If
                End While
            Next
            Return weights
        End Function

        ''' <summary>Die Mitten der Tupfer entlang eines Strichs, einen halben Radius auseinander.</summary>
        Private Shared Function StrokeDabCenters(pts As IReadOnlyList(Of SKPoint), radius As Single) As List(Of SKPoint)
            Dim spacing = Math.Max(1.0, radius * 0.5)
            Dim centers As New List(Of SKPoint) From {pts(0)}
            Dim carried = 0.0
            For i = 1 To pts.Count - 1
                Dim ax = CDbl(pts(i - 1).X), ay = CDbl(pts(i - 1).Y)
                Dim dx = pts(i).X - ax, dy = pts(i).Y - ay
                Dim length = Math.Sqrt(dx * dx + dy * dy)
                If length <= 0 Then Continue For
                Dim at = spacing - carried
                While at <= length
                    centers.Add(New SKPoint(CSng(ax + dx * at / length), CSng(ay + dy * at / length)))
                    at += spacing
                End While
                carried = length - (at - spacing)
            Next
            ' Das Ende des Strichs bekommt seinen eigenen Tupfer, sonst bleibt dort bis zu ein
            ' halber Radius ohne Vergleich und damit ohne Deckung.
            If pts.Count > 1 Then centers.Add(pts(pts.Count - 1))
            Return centers
        End Function

        ''' <summary>Holt <paramref name="rect"/> EINMAL in geraden Farben aus dem Vergleichsbild: die
        ''' Tupfer lesen jeden Punkt mehrfach. Vier Bytes je Punkt in fester Folge R, G, B, A; ausserhalb
        ''' von <paramref name="area"/>, dem Teil im Bild, bleibt A null.</summary>
        Private Shared Function ReadStraightColors(guide As SKBitmap, rect As SKRectI, area As SKRectI) As Byte()
            Dim basePtr = guide.GetPixels()
            If basePtr = IntPtr.Zero Then Return Nothing
            Dim w = rect.Width
            Dim redFirst = guide.ColorType = SKColorType.Rgba8888
            Dim premul = guide.AlphaType = SKAlphaType.Premul
            Dim rowBytes = guide.RowBytes
            Dim px(w * rect.Height * 4 - 1) As Byte
            Dim row(area.Width * 4 - 1) As Byte
            For y = area.Top To area.Bottom - 1
                Marshal.Copy(IntPtr.Add(basePtr, y * rowBytes + area.Left * 4), row, 0, row.Length)
                Dim target = ((y - rect.Top) * w + (area.Left - rect.Left)) * 4
                For x = 0 To area.Width - 1
                    Dim o = x * 4
                    Dim a = CInt(row(o + 3))
                    If a = 0 Then Continue For
                    Dim r = CInt(row(If(redFirst, o, o + 2))), g = CInt(row(o + 1)), b = CInt(row(If(redFirst, o + 2, o)))
                    If premul AndAlso a < 255 Then
                        r = Math.Min(255, (r * 255 + a \ 2) \ a)
                        g = Math.Min(255, (g * 255 + a \ 2) \ a)
                        b = Math.Min(255, (b * 255 + a \ 2) \ a)
                    End If
                    Dim t = target + o
                    px(t) = CByte(r) : px(t + 1) = CByte(g) : px(t + 2) = CByte(b) : px(t + 3) = CByte(a)
                Next
            Next
            Return px
        End Function

        ' ── Der Strich des Auswahl- und Maskenpinsels, der an Kanten haelt ──────────
        '
        ' Ein Weg neben BuildContentMatchWeights: Hintergrund-Radierer und Zusammenfuegen bleiben
        ' beim Vergleich je Tupfer. Drei Dinge sind anders, alle an echten Motiven gemessen:
        '
        ' 1. Verglichen wird an einem geglaetteten Bild, sonst bleiben Fell, Laub und Rauschen loechrig.
        ' 2. Die Toleranz gilt strenger als angezeigt, sonst liefe das geglaettete Bild weiter ueber.
        ' 3. Der Strich merkt sich seine Farbe: unter dem Ansatz genommen, danach nur von Tupfern
        '    nachgezogen, deren Mitte selbst noch dazu passt. Geraet die Mitte ueber die Kante, bleibt
        '    die Farbe, und der Tupfer waechst aus dem weiter, was der Strich schon deckt.
        '
        ' Aendert sich die Farbe des Motivs sprunghaft (Glanzlicht auf Haut), setzt der Strich dort aus;
        ' ein neuer Strich nimmt eine neue Farbe.

        ''' <summary>Die angezeigte Toleranz mal diesem Wert gilt im Strich.</summary>
        Private Const StrokeContentToleranceFactor As Double = 0.9
        ''' <summary>Staerkste Glaettung des Vergleichsbilds in Bildpunkten.</summary>
        Private Const StrokeContentMaxSigma As Double = 6.0
        ''' <summary>Radius geteilt durch diesen Wert ist die Glaettung. Eine feste Staerke wischte bei
        ''' kleinen Pinseln und in kleinen Bildern die Kante weg, an der gehalten werden soll.</summary>
        Private Const StrokeContentSigmaDivisor As Double = 20.0
        ''' <summary>So weit rueckt eine passende Probe die gemerkte Farbe des Strichs zu sich.</summary>
        Private Const StrokeContentFollow As Double = 0.25

        ''' <summary>
        ''' Wie <see cref="BuildContentMatchWeights"/>, aber fuer EINEN Strich mit gemerkter Farbe: je
        ''' Punkt in <paramref name="rect"/> ein Gewicht 0..255. <paramref name="tolerance"/> ist der
        ''' angezeigte Wert (0..1). Es zaehlt immer nur, was zusammenhaengt, und kleine Loecher, die der
        ''' Strich ringsum einschliesst, werden geschlossen. Die gemerkte Farbe lebt nur in diesem
        ''' Aufruf, jeder Strich beginnt neu.
        ''' </summary>
        Friend Shared Function BuildStrokeContentWeights(guide As SKBitmap, rect As SKRectI,
                                                         pts As IReadOnlyList(Of SKPoint), radius As Single,
                                                         tolerance As Single) As Byte()
            If guide Is Nothing OrElse pts Is Nothing OrElse pts.Count = 0 OrElse radius <= 0 Then Return Nothing
            If guide.ColorType <> SKColorType.Bgra8888 AndAlso guide.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim area = SKRectI.Intersect(rect, New SKRectI(0, 0, guide.Width, guide.Height))
            If rect.Width <= 0 OrElse rect.Height <= 0 OrElse area.Width <= 0 OrElse area.Height <= 0 Then Return Nothing

            Dim px = ReadSmoothedColors(guide, rect, area, Math.Min(StrokeContentMaxSigma, radius / StrokeContentSigmaDivisor))
            If px Is Nothing Then Return Nothing
            Dim w = rect.Width, h = rect.Height
            Dim tol = Math.Max(0.0, Math.Min(1.0, tolerance)) * StrokeContentToleranceFactor * 255.0
            Dim fringe = tol * ContentMatchFringe

            Dim weights(w * h - 1) As Byte
            Dim seen(w * h - 1) As Integer
            Dim stack(1023) As Integer
            Dim r2 = CDbl(radius) * radius
            Dim reach = CInt(Math.Ceiling(radius))
            Dim hasColor = False
            Dim refR = 0.0, refG = 0.0, refB = 0.0
            Dim mark = 0

            For Each center In StrokeDabCenters(pts, radius)
                Dim cx = center.X - rect.Left, cy = center.Y - rect.Top
                Dim cxi = CInt(Math.Floor(cx)), cyi = CInt(Math.Floor(cy))
                If cxi < 0 OrElse cyi < 0 OrElse cxi >= w OrElse cyi >= h Then Continue For
                Dim startIdx = cyi * w + cxi
                Dim isFirst = False

                ' Liegt die Mitte auf einem durchsichtigen Punkt, gibt es dort keine Probe; die gemerkte
                ' Farbe gilt weiter.
                If px(startIdx * 4 + 3) <> 0 Then
                    Dim sumR = 0, sumG = 0, sumB = 0, count = 0
                    For yy = Math.Max(0, cyi - 1) To Math.Min(h - 1, cyi + 1)
                        For xx = Math.Max(0, cxi - 1) To Math.Min(w - 1, cxi + 1)
                            Dim o = (yy * w + xx) * 4
                            If px(o + 3) = 0 Then Continue For
                            sumR += px(o) : sumG += px(o + 1) : sumB += px(o + 2) : count += 1
                        Next
                    Next
                    Dim sr = (sumR + count \ 2) \ count, sg = (sumG + count \ 2) \ count, sb = (sumB + count \ 2) \ count
                    If Not hasColor Then
                        refR = sr : refG = sg : refB = sb
                        hasColor = True
                        isFirst = True
                    ElseIf Math.Max(Math.Abs(sr - refR), Math.Max(Math.Abs(sg - refG), Math.Abs(sb - refB))) <= tol Then
                        refR += (sr - refR) * StrokeContentFollow
                        refG += (sg - refG) * StrokeContentFollow
                        refB += (sb - refB) * StrokeContentFollow
                    End If
                End If
                If Not hasColor Then Continue For

                Dim x0 = Math.Max(0, cxi - reach), x1 = Math.Min(w - 1, cxi + reach)
                Dim y0 = Math.Max(0, cyi - reach), y1 = Math.Min(h - 1, cyi + reach)
                mark += 1
                Dim top = 0
                stack(top) = startIdx : top += 1
                seen(startIdx) = mark
                ' Neben der Mitte zaehlt als Ansatz, was der Strich in diesem Kreis schon voll deckt.
                For yy = y0 To y1 Step 2
                    For xx = x0 To x1 Step 2
                        Dim idx = yy * w + xx
                        If weights(idx) <> 255 OrElse seen(idx) = mark OrElse Not InsideDab(xx, yy, cx, cy, r2) Then Continue For
                        seen(idx) = mark
                        If top >= stack.Length Then Array.Resize(stack, stack.Length * 2)
                        stack(top) = idx : top += 1
                    Next
                Next
                While top > 0
                    top -= 1
                    Dim idx = stack(top)
                    Dim xx = idx Mod w, yy = idx \ w
                    ' Der Ansatz des Strichs zaehlt immer, sonst entstuende bei Rauschen gar nichts.
                    Dim weight = If(isFirst AndAlso idx = startIdx, CByte(255),
                                    StrokeContentWeight(px, idx * 4, refR, refG, refB, tol, fringe))
                    If weight = 0 Then Continue While
                    If weight > weights(idx) Then weights(idx) = weight
                    ' Der Saum traegt die Flaeche nicht weiter.
                    If weight < 255 Then Continue While
                    If top + 4 > stack.Length Then Array.Resize(stack, stack.Length * 2)
                    If xx > x0 AndAlso seen(idx - 1) <> mark AndAlso InsideDab(xx - 1, yy, cx, cy, r2) Then
                        seen(idx - 1) = mark : stack(top) = idx - 1 : top += 1
                    End If
                    If xx < x1 AndAlso seen(idx + 1) <> mark AndAlso InsideDab(xx + 1, yy, cx, cy, r2) Then
                        seen(idx + 1) = mark : stack(top) = idx + 1 : top += 1
                    End If
                    If yy > y0 AndAlso seen(idx - w) <> mark AndAlso InsideDab(xx, yy - 1, cx, cy, r2) Then
                        seen(idx - w) = mark : stack(top) = idx - w : top += 1
                    End If
                    If yy < y1 AndAlso seen(idx + w) <> mark AndAlso InsideDab(xx, yy + 1, cx, cy, r2) Then
                        seen(idx + w) = mark : stack(top) = idx + w : top += 1
                    End If
                End While
            Next
            FillSmallStrokeHoles(weights, px, w, h, CInt(Math.Floor(r2 / 25.0)))
            Return weights
        End Function

        ''' <summary>Gewicht eines Punktes gegen die gemerkte Farbe des Strichs, Form wie
        ''' <see cref="ContentMatchWeight"/>.</summary>
        Private Shared Function StrokeContentWeight(px As Byte(), offset As Integer, refR As Double, refG As Double,
                                                    refB As Double, tol As Double, fringe As Double) As Byte
            If px(offset + 3) = 0 Then Return 0
            Dim distance = Math.Max(Math.Abs(px(offset) - refR),
                                    Math.Max(Math.Abs(px(offset + 1) - refG), Math.Abs(px(offset + 2) - refB)))
            If distance <= tol Then Return 255
            If fringe <= 0 OrElse distance >= tol + fringe Then Return 0
            Return CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(255.0 * (tol + fringe - distance) / fringe)))))
        End Function

        ''' <summary>Der Ausschnitt in geraden Farben (<see cref="ReadStraightColors"/>), vorher weich
        ''' gezeichnet. Ein durchsichtiger Punkt bleibt durchsichtig, auch wenn beim Glaetten Deckung
        ''' vom Nachbarn hineinlaeuft.</summary>
        Private Shared Function ReadSmoothedColors(guide As SKBitmap, rect As SKRectI, area As SKRectI, sigma As Double) As Byte()
            ' Nur der Ausschnitt samt Reichweite der Glaettung; das Bild selbst wird nicht kopiert.
            Dim margin = CInt(Math.Ceiling(sigma * 3.0)) + 1
            Dim source = SKRectI.Intersect(New SKRectI(area.Left - margin, area.Top - margin, area.Right + margin, area.Bottom + margin),
                                           New SKRectI(0, 0, guide.Width, guide.Height))
            Dim basePtr = guide.GetPixels()
            If basePtr = IntPtr.Zero Then Return Nothing
            Dim opaque = guide.AlphaType = SKAlphaType.Opaque
            Dim px As Byte()
            Using smoothed As New SKBitmap(New SKImageInfo(area.Width, area.Height, guide.ColorType,
                                                           If(opaque, SKAlphaType.Opaque, SKAlphaType.Premul)))
                Dim sourceInfo As New SKImageInfo(source.Width, source.Height, guide.ColorType, guide.AlphaType)
                Using image = SKImage.FromPixels(sourceInfo, IntPtr.Add(basePtr, source.Top * guide.RowBytes + source.Left * 4), guide.RowBytes)
                    If image Is Nothing Then Return Nothing
                    Using canvas As New SKCanvas(smoothed), blur = SKImageFilter.CreateBlur(CSng(sigma), CSng(sigma), SKShaderTileMode.Clamp),
                          paint As New SKPaint With {.ImageFilter = blur, .BlendMode = SKBlendMode.Src}
                        canvas.Clear(SKColors.Transparent)
                        canvas.DrawImage(image, source.Left - area.Left, source.Top - area.Top, paint)
                    End Using
                End Using
                px = ReadStraightColors(smoothed, New SKRectI(rect.Left - area.Left, rect.Top - area.Top,
                                                              rect.Right - area.Left, rect.Bottom - area.Top),
                                        New SKRectI(0, 0, area.Width, area.Height))
            End Using
            If px Is Nothing OrElse opaque Then Return px
            Dim row(area.Width * 4 - 1) As Byte
            For y = area.Top To area.Bottom - 1
                Marshal.Copy(IntPtr.Add(basePtr, y * guide.RowBytes + area.Left * 4), row, 0, row.Length)
                Dim target = ((y - rect.Top) * rect.Width + (area.Left - rect.Left)) * 4
                For o = 3 To row.Length - 1 Step 4
                    If row(o) = 0 Then px(target + o) = 0
                Next
            Next
            Return px
        End Function

        ''' <summary>Schliesst Loecher bis <paramref name="maxArea"/> Punkte, die der Strich ringsum
        ''' einschliesst. Was groesser ist oder bis an den Rand des Ausschnitts reicht, bleibt offen, ein
        ''' durchsichtiger Punkt ebenso.</summary>
        Private Shared Sub FillSmallStrokeHoles(weights As Byte(), px As Byte(), w As Integer, h As Integer, maxArea As Integer)
            If maxArea < 1 Then Return
            Dim label(weights.Length - 1) As Integer
            Dim current = 0
            Dim hole As New List(Of Integer)()
            For start = w + 1 To weights.Length - 1
                ' Der oberste linke Punkt eines Lochs hat ueber sich Deckung.
                If weights(start) >= 128 OrElse label(start) <> 0 OrElse weights(start - w) < 128 Then Continue For
                hole.Clear()
                hole.Add(start)
                current += 1
                label(start) = current
                Dim open = False
                Dim at = 0
                While at < hole.Count AndAlso Not open
                    Dim idx = hole(at)
                    at += 1
                    Dim x = idx Mod w, y = idx \ w
                    If x = 0 OrElse y = 0 OrElse x = w - 1 OrElse y = h - 1 Then
                        open = True
                        Exit While
                    End If
                    For side = 0 To 3
                        Dim n = If(side = 0, idx - 1, If(side = 1, idx + 1, If(side = 2, idx - w, idx + w)))
                        If weights(n) >= 128 Then Continue For
                        If label(n) <> 0 Then
                            ' Eine fremde Nummer gehoert zu einer Flaeche, die schon als offen erkannt ist.
                            If label(n) <> current Then open = True
                            Continue For
                        End If
                        label(n) = current
                        hole.Add(n)
                    Next
                    If hole.Count > maxArea Then open = True
                End While
                If open Then Continue For
                For Each idx In hole
                    If px(idx * 4 + 3) <> 0 Then weights(idx) = 255
                Next
            Next
        End Sub

        Private Shared Function InsideDab(x As Integer, y As Integer, cx As Single, cy As Single, r2 As Double) As Boolean
            Dim dx = x + 0.5 - cx, dy = y + 0.5 - cy
            Return dx * dx + dy * dy <= r2
        End Function

        ''' <summary>Gewicht eines Punktes gegen die Probe: voll bis zur Toleranz, danach gerade auf
        ''' null bis zum Ende des Saums. <paramref name="px"/> traegt R, G, B, A ab
        ''' <paramref name="offset"/>.</summary>
        Private Shared Function ContentMatchWeight(px As Byte(), offset As Integer, sr As Integer, sg As Integer,
                                                   sb As Integer, tol As Double, fringe As Double, limit As Double) As Byte
            If px(offset + 3) = 0 Then Return 0
            Dim distance = Math.Max(Math.Abs(CInt(px(offset)) - sr),
                                    Math.Max(Math.Abs(CInt(px(offset + 1)) - sg), Math.Abs(CInt(px(offset + 2)) - sb)))
            If distance <= tol Then Return 255
            If fringe <= 0 OrElse distance >= limit Then Return 0
            Return CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(255.0 * (limit - distance) / fringe)))))
        End Function

        ''' <summary>Daempft einen Alpha8-Stempel je Punkt mit dem Gewicht aus
        ''' <see cref="BuildContentMatchWeights"/> (gleiche Groesse, zeilenweise). Der Stempel traegt
        ''' Form, weiche Kante und Deckkraft des Strichs, das Gewicht sagt, wo der Inhalt dazugehoert.</summary>
        Friend Shared Function ApplyContentWeightsToStamp(stamp As SKBitmap, weights As Byte()) As Boolean
            If stamp Is Nothing OrElse weights Is Nothing OrElse stamp.ColorType <> SKColorType.Alpha8 Then Return False
            Dim w = stamp.Width, h = stamp.Height
            If weights.Length < w * h Then Return False
            Dim pixels = stamp.GetPixels()
            If pixels = IntPtr.Zero Then Return False
            Dim row(w - 1) As Byte
            For y = 0 To h - 1
                Dim rowPtr = IntPtr.Add(pixels, y * stamp.RowBytes)
                Marshal.Copy(rowPtr, row, 0, w)
                Dim o = y * w
                For x = 0 To w - 1
                    If row(x) = 0 Then Continue For
                    Dim weight = CInt(weights(o + x))
                    If weight = 255 Then Continue For
                    row(x) = CByte((row(x) * weight + 127) \ 255)
                Next
                Marshal.Copy(row, 0, rowPtr, w)
            Next
            stamp.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Wo die Kontur zur Auswahlkante liegt.</summary>
        Public Enum SelectionStrokePosition
            Inside
            Center
            Outside
        End Enum

        ''' <summary>
        ''' Die Kontur einer Auswahl als eigenes Bild: eine Linie in <paramref name="width"/> Punkten
        ''' entlang der Auswahlkante, innen, mittig oder aussen. Zurueck kommt ein BGRA-Bild,
        ''' vormultipliziert, so gross wie die Linie selbst, und in <paramref name="placement"/> das
        ''' Rechteck, an dem es im Dokument sitzt. Nothing, wenn keine Linie entsteht.
        '''
        ''' Gerechnet ueber einen Abstand MIT VORZEICHEN zur Auswahlkante: positiv innen, negativ
        ''' aussen, in Bildpunkten bis zur Mitte des Punkts. Die Linie ist ein Band darin, innen
        ''' [0, Breite], mittig [-Breite/2, Breite/2], aussen [-Breite, 0]; ein Punkt deckt so weit,
        ''' wie er im Band liegt. Der Abstand kommt aus zwei Karten, innen zum naechsten Punkt aussen
        ''' und umgekehrt. Fuer die Punkte unmittelbar an der Kante geht die Deckung der Maske als
        ''' Bruchteil eines Punkts mit ein: eine weiche oder geglaettete Auswahlkante bleibt so weich,
        ''' und innen plus aussen ergibt an der Kante genau eine volle Linie ohne Spalt.
        '''
        ''' <paramref name="hardness"/> (0 bis 1) bestimmt die weichen Raender der Linie: bei 1 ein
        ''' Punkt Uebergang, darunter laufen beide Raender auf (1 - Haerte) mal halber Breite aus, bei 0
        ''' bis zur Mitte.
        '''
        ''' <paramref name="squareCorners"/> waehlt den Abstand: rund ist der euklidische (dieselbe
        ''' Karte wie Erweitern und Reduzieren, SquaredDistanceToFeature, daher hoechstens 250 Punkte
        ''' breit), die Linie laeuft aussen um eine Ecke im Bogen. Eckig ist der Schachbrettabstand,
        ''' die Ecke bleibt eine Ecke. Innen, also an einer einspringenden Ecke der Linie, sind beide
        ''' spitz.
        '''
        ''' Ausserhalb der Maske gilt alles als "aussen", auch jenseits des Bildrands: eine Auswahl
        ''' ueber das ganze Bild bekommt innen ihre Linie am Rand. Was aussen ueber das Bild hinaus
        ''' liefe, faellt weg.
        ''' </summary>
        ''' <param name="mask">Alpha8 in der Groesse von <paramref name="maskRect"/>.</param>
        ''' <param name="edgeVersion"><see cref="MaskedAdjustmentLayer.StrokeEdgeVersion"/>: ab 1 kommt der
        ''' Abstand aus der Kante zwischen den Punkten (<see cref="SignedEdgeDistance"/>) statt aus den
        ''' beiden Karten.</param>
        Friend Shared Function BuildSelectionStroke(mask As SKBitmap, maskRect As SKRectI,
                                                    documentWidth As Integer, documentHeight As Integer,
                                                    width As Single, position As SelectionStrokePosition,
                                                    hardness As Single, squareCorners As Boolean,
                                                    color As SKColor, ByRef placement As SKRectI,
                                                    Optional edgeVersion As Integer = 0) As SKBitmap
            placement = SKRectI.Empty
            If mask Is Nothing OrElse mask.ColorType <> SKColorType.Alpha8 OrElse width <= 0.0F Then Return Nothing
            If documentWidth <= 0 OrElse documentHeight <= 0 Then Return Nothing
            hardness = Clamp01(hardness)

            Dim innerWidth = If(position = SelectionStrokePosition.Center, width / 2.0F,
                                If(position = SelectionStrokePosition.Inside, width, 0.0F))
            Dim outerWidth = If(position = SelectionStrokePosition.Center, width / 2.0F,
                                If(position = SelectionStrokePosition.Outside, width, 0.0F))

            ' Das Raster: die Maske plus Platz fuer die aeussere Linie und einen Punkt "aussen"
            ' rundum, damit auch eine Maske bis an den Bildrand dort eine Kante hat.
            Dim margin = CInt(Math.Ceiling(outerWidth)) + 2
            Dim gridLeft = maskRect.Left - margin
            Dim gridTop = maskRect.Top - margin
            Dim gw = maskRect.Width + margin * 2
            Dim gh = maskRect.Height + margin * 2
            If gw <= 0 OrElse gh <= 0 Then Return Nothing

            Dim coverage(gw * gh - 1) As Byte
            Dim maskRow(mask.Width - 1) As Byte
            Dim maskPixels = mask.GetPixels()
            For y = 0 To Math.Min(mask.Height, maskRect.Height) - 1
                Runtime.InteropServices.Marshal.Copy(maskPixels + y * mask.RowBytes, maskRow, 0, mask.Width)
                Array.Copy(maskRow, 0, coverage, (y + margin) * gw + margin, Math.Min(mask.Width, maskRect.Width))
            Next

            ' Innen zum naechsten Punkt aussen, aussen zum naechsten Punkt innen. Beide Karten auch
            ' bei einer Linie nur auf einer Seite: der Abstand mit Vorzeichen braucht sie fuer die
            ' Punkte an der Kante. Gedeckelt knapp ueber der Breite, darueber interessiert der Wert
            ' nicht. Das Raster hat rundum Rand, keine Seite liegt am Bildrand.
            Dim cap = CInt(Math.Ceiling(Math.Max(innerWidth, outerWidth))) + 2
            Dim exactEdge = edgeVersion >= MaskedAdjustmentLayer.ExactStrokeEdge
            Dim edgeDistance = If(exactEdge, SignedEdgeDistance(coverage, gw, gh, cap, squareCorners), Nothing)
            Dim toOutside = If(exactEdge, Nothing, DistanceToFeature(coverage, gw, gh, cap, featureInside:=False, squareCorners))
            Dim toInside = If(exactEdge, Nothing, DistanceToFeature(coverage, gw, gh, cap, featureInside:=True, squareCorners))
            Dim bandLow = -outerWidth, bandHigh = innerWidth
            Dim ramp = Math.Max(1.0F, (1.0F - hardness) * width / 2.0F)

            ' Nur der Teil im Dokument zaehlt.
            Dim left = Math.Max(0, gridLeft), top = Math.Max(0, gridTop)
            Dim right = Math.Min(documentWidth, gridLeft + gw), bottom = Math.Min(documentHeight, gridTop + gh)
            If right <= left OrElse bottom <= top Then Return Nothing

            Dim alpha((right - left) * (bottom - top) - 1) As Single
            Dim minX = Integer.MaxValue, minY = Integer.MaxValue, maxX = -1, maxY = -1
            For y = top To bottom - 1
                Dim gy = y - gridTop
                For x = left To right - 1
                    Dim gi = gy * gw + (x - gridLeft)
                    Dim m = coverage(gi) / 255.0F
                    ' Ein Punkt an der Kante mit Deckung m liegt um m - 0,5 innen; tiefer drinnen
                    ' (m = 1) ist es der Abstand nach aussen minus einen halben Punkt, und
                    ' entsprechend aussen.
                    Dim signed = If(exactEdge, edgeDistance(gi),
                                    If(coverage(gi) >= 128, toOutside(gi) - 1.5F + m, -toInside(gi) + 0.5F + m))
                    Dim depth = Math.Min(signed - bandLow, bandHigh - signed)
                    Dim a = Clamp01((depth + 0.5F) / ramp)
                    ' Eine Linie schmaler als ein Punkt, etwa in der verkleinerten Vorschau, deckt ihn
                    ' hoechstens mit ihrer Breite.
                    If exactEdge AndAlso width < 1.0F Then a = Math.Max(0.0F, Clamp01(signed - bandLow + 0.5F) - Clamp01(signed - bandHigh + 0.5F))
                    If a <= 0.0F Then Continue For
                    alpha((y - top) * (right - left) + (x - left)) = a
                    If x < minX Then minX = x
                    If x > maxX Then maxX = x
                    If y < minY Then minY = y
                    If y > maxY Then maxY = y
                Next
            Next
            If maxX < 0 Then Return Nothing

            placement = New SKRectI(minX, minY, maxX + 1, maxY + 1)
            Dim result = New SKBitmap(placement.Width, placement.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Dim rowBytes = result.RowBytes
            Dim row(placement.Width * 4 - 1) As Byte
            Dim colorAlpha = color.Alpha / 255.0F
            For y = 0 To placement.Height - 1
                Array.Clear(row, 0, row.Length)
                Dim source = (placement.Top + y - top) * (right - left) + (placement.Left - left)
                For x = 0 To placement.Width - 1
                    Dim a = alpha(source + x) * colorAlpha
                    If a <= 0.0F Then Continue For
                    Dim o = x * 4
                    row(o) = CByte(Math.Round(color.Blue * a))
                    row(o + 1) = CByte(Math.Round(color.Green * a))
                    row(o + 2) = CByte(Math.Round(color.Red * a))
                    row(o + 3) = CByte(Math.Round(255.0F * a))
                Next
                Runtime.InteropServices.Marshal.Copy(row, 0, result.GetPixels() + y * rowBytes, row.Length)
            Next
            result.NotifyPixelsChanged()
            Return result
        End Function

        Private Shared Function Clamp01(value As Single) As Single
            If value <= 0.0F Then Return 0.0F
            If value >= 1.0F Then Return 1.0F
            Return value
        End Function

        ''' <summary>Abstand jedes Punkts zum naechsten Merkmalspunkt in Bildpunkten, gedeckelt bei
        ''' <paramref name="cap"/>. Rund: euklidisch ueber SquaredDistanceToFeature. Eckig: der
        ''' Schachbrettabstand max(|dx|, |dy|), exakt in zwei Durchgaengen mit den acht Nachbarn.</summary>
        Private Shared Function DistanceToFeature(source As Byte(), w As Integer, h As Integer, cap As Integer,
                                                  featureInside As Boolean, squareCorners As Boolean) As Single()
            Dim result(w * h - 1) As Single
            If Not squareCorners Then
                Dim squared = SquaredDistanceToFeature(source, w, h, cap, featureInside)
                For i = 0 To result.Length - 1
                    result(i) = CSng(Math.Sqrt(squared(i)))
                Next
                Return result
            End If

            Dim d(w * h - 1) As Integer
            For i = 0 To d.Length - 1
                d(i) = If((source(i) >= 128) = featureInside, 0, cap)
            Next
            ' Vorwaerts: links, links oben, oben, rechts oben.
            For y = 0 To h - 1
                For x = 0 To w - 1
                    Dim i = y * w + x
                    Dim v = d(i)
                    If v = 0 Then Continue For
                    If x > 0 Then v = Math.Min(v, d(i - 1) + 1)
                    If y > 0 Then
                        v = Math.Min(v, d(i - w) + 1)
                        If x > 0 Then v = Math.Min(v, d(i - w - 1) + 1)
                        If x < w - 1 Then v = Math.Min(v, d(i - w + 1) + 1)
                    End If
                    d(i) = v
                Next
            Next
            ' Rueckwaerts: rechts, rechts unten, unten, links unten.
            For y = h - 1 To 0 Step -1
                For x = w - 1 To 0 Step -1
                    Dim i = y * w + x
                    Dim v = d(i)
                    If v = 0 Then Continue For
                    If x < w - 1 Then v = Math.Min(v, d(i + 1) + 1)
                    If y < h - 1 Then
                        v = Math.Min(v, d(i + w) + 1)
                        If x < w - 1 Then v = Math.Min(v, d(i + w + 1) + 1)
                        If x > 0 Then v = Math.Min(v, d(i + w - 1) + 1)
                    End If
                    d(i) = v
                Next
            Next
            For i = 0 To result.Length - 1
                result(i) = Math.Min(d(i), cap)
            Next
            Return result
        End Function

    End Class

End Namespace
