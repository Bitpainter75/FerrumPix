Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Der Zuschnitt auf den gemeinsamen Bereich eines Zusammenfuegens (Plan ZUSAMMENFUEGEN.md, Fahrplan
    ''' Punkt 3): das groesste achsenparallele Rechteck, in dem jede Aufnahme Bildpunkte hat, und sein
    ''' Weg ins Startrezept als Zuschnitt. Nicht zerstoerend: die Ergebnisdatei behaelt die volle Flaeche
    ''' der Bezugsaufnahme, der Zuschnitt steht nur im Rezept und laesst sich im Editor aufziehen.
    '''
    ''' WARUM AUS DER MASKE STATT AUS DEN ABBILDUNGEN: die Kerne fuehren ohnehin je Punkt, ob ihn alle
    ''' Aufnahmen decken (HDR mit Verschiebung, Abbildung und Rand, Fokusstapel mit Maszstab). Das
    ''' Rechteck aus dieser Maske ist damit genau das, was gemischt wurde, ohne eine zweite Geometrie,
    ''' die von der Mischung abweichen koennte. Gesucht wird exakt, je Zeile ueber die Hoehe der
    ''' gedeckten Saeulen (groesstes Rechteck unter einem Balkendiagramm), also in einem Durchgang.
    ''' </summary>
    Public NotInheritable Class MergeCommonCrop

        Private Sub New()
        End Sub

        ''' <summary>Das groesste Rechteck aus lauter Punkten ungleich 0 in <paramref name="common"/>
        ''' (Zeilen hintereinander, <paramref name="width"/> je Zeile); Nothing, wenn kein Punkt gedeckt
        ''' ist. Bei gleicher Flaeche gewinnt das zuerst gefundene (oben, dann links).</summary>
        Public Shared Function LargestRectangle(common As Byte(), width As Integer, height As Integer) As SKRectI?
            If common Is Nothing OrElse width <= 0 OrElse height <= 0 OrElse common.Length < CLng(width) * height Then Return Nothing
            Dim heights(width - 1) As Integer
            Dim stack(width) As Integer
            Dim bestArea = 0L
            Dim best As New SKRectI()
            For y = 0 To height - 1
                Dim row = y * width
                For x = 0 To width - 1
                    heights(x) = If(common(row + x) <> 0, heights(x) + 1, 0)
                Next
                ' Stapel aufsteigender Saeulen; beim Abbau steht je Saeule fest, wie weit sie reicht.
                Dim top = 0
                For x = 0 To width
                    Dim h = If(x < width, heights(x), 0)
                    While top > 0 AndAlso heights(stack(top - 1)) >= h
                        Dim column = stack(top - 1)
                        top -= 1
                        Dim columnHeight = heights(column)
                        If columnHeight = 0 Then Continue While
                        Dim left = If(top = 0, 0, stack(top - 1) + 1)
                        Dim area = CLng(columnHeight) * (x - left)
                        If area > bestArea Then
                            bestArea = area
                            best = New SKRectI(left, y - columnHeight + 1, x, y + 1)
                        End If
                    End While
                    If x < width Then
                        stack(top) = x
                        top += 1
                    End If
                Next
            Next
            If bestArea = 0 Then Return Nothing
            Return best
        End Function

        ''' <summary>Das Rechteck in Anteilen 0 bis 1 der Flaeche fuer Messungen nur darin; Nothing, wenn es
        ''' fehlt oder die ganze Flaeche deckt (dann misst alles wie ohne Zuschnitt).</summary>
        Public Shared Function RegionOf(rect As SKRectI?, width As Integer, height As Integer) As SKRect?
            If Not rect.HasValue OrElse width <= 0 OrElse height <= 0 OrElse IsFull(rect.Value, width, height) Then Return Nothing
            Dim r = rect.Value
            Return New SKRect(r.Left / CSng(width), r.Top / CSng(height), r.Right / CSng(width), r.Bottom / CSng(height))
        End Function

        ''' <summary>Deckt das Rechteck die ganze Flaeche (dann gibt es nichts zuzuschneiden)?</summary>
        Public Shared Function IsFull(rect As SKRectI, width As Integer, height As Integer) As Boolean
            Return rect.Left <= 0 AndAlso rect.Top <= 0 AndAlso rect.Right >= width AndAlso rect.Bottom >= height
        End Function

        ''' <summary>Das Startrezept mit dem Zuschnitt auf <paramref name="rect"/> (Punkte des Ergebnisses
        ''' von <paramref name="width"/> mal <paramref name="height"/>), als ERSTER Schritt der Geometrie:
        ''' er liegt damit im Raum der Datei, und eine Drehung aus dem Rezept der Bezugsaufnahme dahinter
        ''' bleibt, wie sie war. Ein Zuschnitt aus diesem Rezept, hinter dem keine andere Geometrie steht,
        ''' wird mit ihm zu EINEM Zuschnitt geschnitten (er meint dieselben Punkte); steht andere Geometrie
        ''' dazwischen, bleibt er als eigener Schritt dahinter.
        '''
        ''' <paramref name="sensorEdge"/> ist der Rand, den die Entwicklung vor jeder Geometrie abschneidet
        ''' (Sensorrand oder Format der Kamera, RawDecodeService.SensorEdgeCropFor); die Prozente beziehen
        ''' sich auf das Bild danach. Gibt eine Kopie zurueck, das Original bleibt unberuehrt; ohne
        ''' Rezept eines mit den Startwerten einer RAW bzw. neutral (<paramref name="base"/>).</summary>
        Public Shared Function WithCrop(start As ImageAdjustments, base As Func(Of ImageAdjustments), rect As SKRectI,
                                        width As Integer, height As Integer,
                                        Optional sensorEdge As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)? = Nothing) As ImageAdjustments
            Dim recipe = If(start?.Clone(), base())
            If recipe Is Nothing Then Return Nothing
            Dim edgeLeft = 0, edgeTop = 0, edgeRight = 0, edgeBottom = 0
            If sensorEdge.HasValue Then
                edgeLeft = sensorEdge.Value.Left : edgeTop = sensorEdge.Value.Top
                edgeRight = sensorEdge.Value.Right : edgeBottom = sensorEdge.Value.Bottom
            End If
            Dim innerWidth = width - edgeLeft - edgeRight
            Dim innerHeight = height - edgeTop - edgeBottom
            If innerWidth < 16 OrElse innerHeight < 16 Then
                edgeLeft = 0 : edgeTop = 0 : edgeRight = 0 : edgeBottom = 0
                innerWidth = width : innerHeight = height
            End If
            Dim left = Math.Max(0, rect.Left - edgeLeft)
            Dim top = Math.Max(0, rect.Top - edgeTop)
            Dim right = Math.Min(innerWidth, rect.Right - edgeLeft)
            Dim bottom = Math.Min(innerHeight, rect.Bottom - edgeTop)
            If right - left < 1 OrElse bottom - top < 1 Then Return recipe
            Dim percent As New ImageAdjustments With {
                .CropLeftPercent = CSng(100.0 * left / innerWidth),
                .CropTopPercent = CSng(100.0 * top / innerHeight),
                .CropRightPercent = CSng(100.0 * (innerWidth - right) / innerWidth),
                .CropBottomPercent = CSng(100.0 * (innerHeight - bottom) / innerHeight)}
            Dim steps = If(recipe.GeometryOperations, New List(Of GeometryOperation)())
            ' Nur Zuschnitte im Rezept: alle meinen Punkte derselben Flaeche, nacheinander angewandt.
            ' Zusammen mit unserem ergeben sie einen einzigen Zuschnitt.
            If steps.Count > 0 AndAlso steps.All(Function(s) s IsNot Nothing AndAlso s.Adjustments IsNot Nothing AndAlso
                                                       String.Equals(s.Kind, "crop", StringComparison.OrdinalIgnoreCase)) Then
                Dim l = CDbl(left), t = CDbl(top), r = CDbl(right), b = CDbl(bottom)
                Dim fullL = 0.0, fullT = 0.0, fullR = CDbl(innerWidth), fullB = CDbl(innerHeight)
                For Each stepItem In steps
                    Dim a = stepItem.Adjustments
                    Dim w = fullR - fullL, h = fullB - fullT
                    Dim nl = fullL + w * Clamp01(a.CropLeftPercent / 100.0)
                    Dim nt = fullT + h * Clamp01(a.CropTopPercent / 100.0)
                    Dim nr = fullR - w * Clamp01(a.CropRightPercent / 100.0)
                    Dim nb = fullB - h * Clamp01(a.CropBottomPercent / 100.0)
                    fullL = nl : fullT = nt : fullR = Math.Max(nl + 1, nr) : fullB = Math.Max(nt + 1, nb)
                Next
                l = Math.Max(l, fullL) : t = Math.Max(t, fullT) : r = Math.Min(r, fullR) : b = Math.Min(b, fullB)
                If r - l >= 1 AndAlso b - t >= 1 Then
                    percent.CropLeftPercent = CSng(100.0 * l / innerWidth)
                    percent.CropTopPercent = CSng(100.0 * t / innerHeight)
                    percent.CropRightPercent = CSng(100.0 * (innerWidth - r) / innerWidth)
                    percent.CropBottomPercent = CSng(100.0 * (innerHeight - b) / innerHeight)
                End If
                steps.Clear()
            End If
            steps.Insert(0, New GeometryOperation With {.Kind = "crop", .Adjustments = percent})
            recipe.GeometryOperations = steps
            Return recipe
        End Function

        ''' <summary>Der Vermerk fuer <see cref="RawSidecarService.TryWrite"/>: mit einem Zuschnitt im Startrezept entwickelt die
        ''' Galerie die Kachel des Ergebnisses. Die eingebettete Vorschau zeigt die volle Flaeche und muss das
        ''' auch, weil die Kaesten der Gesichter in ihren Bildpunkten liegen. Nothing ohne Zuschnitt.</summary>
        Public Shared Function TileFlagFor(recipe As ImageAdjustments) As Boolean?
            Dim cropped = recipe?.GeometryOperations IsNot Nothing AndAlso recipe.GeometryOperations.Any(
                Function(s) s IsNot Nothing AndAlso String.Equals(s.Kind, "crop", StringComparison.OrdinalIgnoreCase))
            Return If(cropped, True, CType(Nothing, Boolean?))
        End Function

        ''' <summary>Das Rezept ohne Zuschnitte (Gegenstueck zu <see cref="WithCrop"/>): beim Wiederoeffnen
        ''' eines gespeicherten Ergebnisses steht der Zuschnitt schon im Rezept der Datei, die Arbeitsflaeche
        ''' zeigt die volle Flaeche und legt ihren Rahmen selbst darueber. Nothing bleibt Nothing.</summary>
        Public Shared Function WithoutCrop(recipe As ImageAdjustments) As ImageAdjustments
            If recipe Is Nothing Then Return Nothing
            Dim copy = recipe.Clone()
            If copy.GeometryOperations IsNot Nothing Then
                copy.GeometryOperations = copy.GeometryOperations.Where(
                    Function(s) s Is Nothing OrElse Not String.Equals(s.Kind, "crop", StringComparison.OrdinalIgnoreCase)).ToList()
            End If
            Return copy
        End Function

        Private Shared Function Clamp01(value As Double) As Double
            Return Math.Max(0.0, Math.Min(1.0, value))
        End Function

    End Class

End Namespace
