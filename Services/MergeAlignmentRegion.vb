Imports System
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Wahlweiser Bereich fuer die Ausrichtung (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 8, Teilschritt
    ''' 3b): ein Rechteck in Anteilen der Bezugsaufnahme (0 bis 1). Nur die Punkte darin tragen zur
    ''' Ausrichtung bei, in der Verfeinerung (ImageAlignmentService), der groben Suche, den Merkmalen
    ''' (FeatureAlignment) und bei HDR in der Suche der Verschiebung (HdrMergeService.EstimateShift).
    ''' So laesst sich etwa ein bewegter Vordergrund ausnehmen, damit der ruhige Teil die Lage bestimmt.
    '''
    ''' Gemischt wird weiter das ganze Bild. Weil der Bereich in Anteilen steht, gilt er in jedem Raster
    ''' (voller Lauf und Vorschau) ohne Umrechnen. Der Wert ohne Angaben (und ein Bereich, der das ganze
    ''' Bild deckt) heisst kein Bereich: dann bleibt jeder Weg bitgleich zu dem ohne.
    ''' </summary>
    Public Structure MergeAlignmentRegion
        ''' <summary>Linke Kante, Anteil der Breite.</summary>
        Public ReadOnly Left As Double
        ''' <summary>Obere Kante, Anteil der Hoehe.</summary>
        Public ReadOnly Top As Double
        ''' <summary>Rechte Kante, Anteil der Breite.</summary>
        Public ReadOnly Right As Double
        ''' <summary>Untere Kante, Anteil der Hoehe.</summary>
        Public ReadOnly Bottom As Double

        ''' <summary>Kanten in Anteilen, auf 0 bis 1 begrenzt.</summary>
        Public Sub New(left As Double, top As Double, right As Double, bottom As Double)
            Me.Left = Clamp(left)
            Me.Top = Clamp(top)
            Me.Right = Math.Max(Me.Left, Clamp(right))
            Me.Bottom = Math.Max(Me.Top, Clamp(bottom))
        End Sub

        Private Shared Function Clamp(value As Double) As Double
            If Not Double.IsFinite(value) Then Return 0.0
            Return Math.Max(0.0, Math.Min(1.0, value))
        End Function

        ''' <summary>Kein Bereich: leer (der Wert ohne Angaben) oder das ganze Bild.</summary>
        Public ReadOnly Property IsWhole As Boolean
            Get
                If Right - Left <= 0 OrElse Bottom - Top <= 0 Then Return True
                Return Left <= 0.0001 AndAlso Top <= 0.0001 AndAlso Right >= 0.9999 AndAlso Bottom >= 0.9999
            End Get
        End Property

        ''' <summary>Gilt fuer eine Ausrichtung dasselbe? Zwei Bereiche ohne Rechteck sind gleich; sonst
        ''' muessen die Kanten auf ein Millionstel uebereinstimmen.</summary>
        Public Function SameAs(other As MergeAlignmentRegion) As Boolean
            If IsWhole OrElse other.IsWhole Then Return IsWhole AndAlso other.IsWhole
            Return Math.Abs(Left - other.Left) < 0.000001 AndAlso Math.Abs(Top - other.Top) < 0.000001 AndAlso
                   Math.Abs(Right - other.Right) < 0.000001 AndAlso Math.Abs(Bottom - other.Bottom) < 0.000001
        End Function

        ''' <summary>Das Rechteck in Punkten eines Rasters (rechts und unten ausschliesslich), mindestens
        ''' ein Punkt.</summary>
        Public Function PixelRect(width As Integer, height As Integer) As (X0 As Integer, Y0 As Integer, X1 As Integer, Y1 As Integer)
            Dim x0 = Math.Max(0, Math.Min(width - 1, CInt(Math.Floor(Left * width))))
            Dim y0 = Math.Max(0, Math.Min(height - 1, CInt(Math.Floor(Top * height))))
            Dim x1 = Math.Max(x0 + 1, Math.Min(width, CInt(Math.Ceiling(Right * width))))
            Dim y1 = Math.Max(y0 + 1, Math.Min(height, CInt(Math.Ceiling(Bottom * height))))
            Return (x0, y0, x1, y1)
        End Function

        ''' <summary>Das Ausrichtungsbild mit NaN ausserhalb des Bereichs, samt neuer Pyramide; ohne
        ''' Bereich das Bild selbst. Mit <paramref name="toImage"/> (Abbildung der Bezugsaufnahme auf das
        ''' Bild, 3 x 3 in Punkten) liegt der Bereich dort, wohin diese Abbildung ihn bringt, als
        ''' umschliessendes Rechteck der vier Ecken: so gilt er auch fuer die Nachbarin in der Kette des
        ''' Fokusstapels.</summary>
        Public Function MaskAlignment(image As AlignmentImage, Optional toImage As Double() = Nothing,
                                      Optional parallel As ParallelOptions = Nothing) As AlignmentImage
            If IsWhole OrElse image Is Nothing Then Return image
            If parallel Is Nothing Then parallel = New ParallelOptions()
            Dim width = image.Width, height = image.Height
            Dim rect = PixelRect(width, height)
            Dim x0 As Double = rect.X0, y0 As Double = rect.Y0, x1 As Double = rect.X1, y1 As Double = rect.Y1
            If toImage IsNot Nothing Then
                Dim minX = Double.MaxValue, minY = Double.MaxValue, maxX = Double.MinValue, maxY = Double.MinValue
                For Each corner In {(x0, y0), (x1, y0), (x0, y1), (x1, y1)}
                    Dim mapped = ImageAlignmentService.MapPoint(toImage, corner.Item1, corner.Item2)
                    If Not Double.IsFinite(mapped.X) OrElse Not Double.IsFinite(mapped.Y) Then Continue For
                    minX = Math.Min(minX, mapped.X) : maxX = Math.Max(maxX, mapped.X)
                    minY = Math.Min(minY, mapped.Y) : maxY = Math.Max(maxY, mapped.Y)
                Next
                If minX <= maxX AndAlso minY <= maxY Then
                    x0 = minX : y0 = minY : x1 = maxX : y1 = maxY
                End If
            End If
            Dim source = image.Levels(0).Values
            Dim values(source.Length - 1) As Single
            Dim left = x0, top = y0, right = x1, bottom = y1
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim insideRow = y >= top AndAlso y < bottom
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        values(p) = If(insideRow AndAlso x >= left AndAlso x < right, source(p), Single.NaN)
                    Next
                End Sub)
            Return ImageAlignmentService.FromValues(values, width, height, parallel)
        End Function

        ''' <summary>Setzt in Blockwerten (je Block <paramref name="size"/> mal <paramref name="size"/>
        ''' Punkte eines Bildes von <paramref name="width"/> mal <paramref name="height"/>) NaN, wo die
        ''' Mitte des Blocks ausserhalb des Bereichs liegt; ohne Bereich unveraendert.</summary>
        Public Sub MaskBlocks(values As Single(), blockWidth As Integer, blockHeight As Integer, size As Integer,
                              width As Integer, height As Integer)
            If IsWhole OrElse values Is Nothing Then Return
            Dim rect = PixelRect(width, height)
            Dim half = (size - 1) / 2.0
            For by = 0 To blockHeight - 1
                Dim cy = by * size + half
                Dim insideRow = cy >= rect.Y0 AndAlso cy < rect.Y1
                For bx = 0 To blockWidth - 1
                    Dim cx = bx * size + half
                    If Not (insideRow AndAlso cx >= rect.X0 AndAlso cx < rect.X1) Then values(by * blockWidth + bx) = Single.NaN
                Next
            Next
        End Sub
    End Structure

End Namespace
