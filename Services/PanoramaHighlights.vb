Imports System
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Die Lichter eines Panoramas aus fertigen Bildern. Ein TIFF endet am Weiss; der Angleich verschieden belichteter
    ''' Aufnahmen hebt Zeichnung darueber. Geht dabei nennenswert viel verloren, staucht eine weiche Schulter
    ''' alles ueber dem Knie unter das Weiss, sonst bleibt jeder Wert, wie er ist.
    '''
    ''' ZEICHNUNG ist ein Punkt ueber dem Weiss nur, wenn seine Aufnahme dort nicht am Anschlag war. Eine
    ''' ausgefressene Flaeche, die der Angleich ueber das Weiss hebt, traegt nichts. Gestaucht wuerde aus ihrem Weiss
    ''' ein fleckiges Hellgrau in den Farben des Angleichs; sind es fast nur solche Flaechen, bleibt es deshalb beim
    ''' Abschneiden.
    '''
    ''' DIE SCHULTER rechnet am hoechsten Kanal und multipliziert alle drei mit demselben Faktor, der Farbton bleibt.
    ''' Sie schliesst am Knie mit gleichem Wert und gleicher Steigung an und erreicht das Weiss dort, wo die
    ''' Zeichnung endet.
    ''' </summary>
    Friend NotInheritable Class PanoramaHighlights

        ''' <summary>So viel der gedeckten Leinwand muss als Zeichnung ueber dem Weiss liegen. Gemessen: gleichmaessig
        ''' belichtete Reihen hoechstens 0,0003, eine Reihe mit Belichtungsautomatik gegen Fenster 0,06 bis
        ''' 0,15.</summary>
        Friend Const DetailShareLimit As Double = 0.01

        ''' <summary>So viel von allem ueber dem Weiss muss Zeichnung sein. Gemessen: eine Reihe unter weissem Himmel 0,04,
        ''' die gegen Fenster 0,61 bis 1,00.</summary>
        Friend Const DetailRatioLimit As Double = 0.25

        ''' <summary>Anfang der Schulter in Werten der Datei (Wurzel von
        ''' <see cref="FocusStackImageInput.EncodingGamma"/>).</summary>
        Private Const Knee As Double = 0.8

        ''' <summary>So viel der Zeichnung ueber dem Weiss muss unter das Weiss passen; einzelne Glanzpunkte darueber
        ''' sollen nicht alles andere zusammendruecken.</summary>
        Private Const KeptShare As Double = 0.999

        ' Zaehlung ueber dem Weiss in Vierundsechzigsteln einer Blende.
        Private Const BinsPerStop As Integer = 64
        Private Const Bins As Integer = 16 * BinsPerStop

        ''' <summary>Anteil der gedeckten Leinwand, der als Zeichnung ueber dem Weiss liegt.</summary>
        Public ReadOnly Property DetailShare As Double

        ''' <summary>Anteil der gedeckten Leinwand ueber dem Weiss, ausgefressene Flaechen eingeschlossen.</summary>
        Public ReadOnly Property AboveShare As Double

        ''' <summary>Wert, unter dem <see cref="KeptShare"/> dieser Zeichnung liegt, als Vielfaches des Weiss in linearem
        ''' Licht; 1 ohne.</summary>
        Public ReadOnly Property Highest As Double

        Friend Sub New(detailShare As Double, aboveShare As Double, highest As Double)
            Me.DetailShare = detailShare
            Me.AboveShare = aboveShare
            Me.Highest = highest
        End Sub

        ''' <summary>Lohnt das Stauchen?</summary>
        Public ReadOnly Property NeedsCompression As Boolean
            Get
                Return DetailShare >= DetailShareLimit AndAlso DetailShare >= DetailRatioLimit * AboveShare
            End Get
        End Property

        Public Shared Function Measure(alignment As PanoramaAlignment, image As PanoramaImage, cancellation As CancellationToken) As PanoramaHighlights
            Dim map = image.SeamMap, pixels = image.Image.Pixels
            Dim width = image.Image.Width, height = image.Image.Height
            Dim covered = 0L, above = 0L
            Dim counts(Bins - 1) As Long
            Dim gate As New Object()
            Parallel.For(0, map.Height, New ParallelOptions With {.CancellationToken = cancellation},
                Sub(row)
                    Dim here = 0L, over = 0L
                    Dim own(Bins - 1) As Long
                    For column = 0 To map.Width - 1
                        Dim label = map.Labels(row * map.Width + column)
                        If label = PanoramaSeamMap.None Then Continue For
                        Dim right = Math.Min(width, (column + 1) * map.Cell), bottom = Math.Min(height, (row + 1) * map.Cell)
                        here += CLng(right - column * map.Cell) * (bottom - row * map.Cell)
                        ' Nach der Aufnahme fragt erst der erste Punkt ueber dem Weiss.
                        Dim asked = False, clipped = False
                        For y = row * map.Cell To bottom - 1
                            For x = column * map.Cell To right - 1
                                Dim o = (y * width + x) * 3
                                Dim top = Math.Max(pixels(o), Math.Max(pixels(o + 1), pixels(o + 2)))
                                If Not (top > 1.0F) Then Continue For
                                over += 1
                                If Not asked Then clipped = WasClipped(alignment, alignment.Group(label), map.Cell, column, row)
                                asked = True
                                If Not clipped Then own(CInt(Math.Min(Bins - 1.0, Math.Floor(Math.Log2(top) * BinsPerStop)))) += 1
                            Next
                        Next
                    Next
                    SyncLock gate
                        covered += here
                        above += over
                        For i = 0 To Bins - 1
                            counts(i) += own(i)
                        Next
                    End SyncLock
                End Sub)
            Dim detail = counts.Sum()
            If covered = 0 Then Return New PanoramaHighlights(0, 0, 1)
            If detail = 0 Then Return New PanoramaHighlights(0, above / CDbl(covered), 1)
            Dim seen = 0L, last = 0
            While last < Bins - 1 AndAlso seen + counts(last) < detail * KeptShare
                seen += counts(last)
                last += 1
            End While
            Return New PanoramaHighlights(detail / CDbl(covered), above / CDbl(covered), Math.Pow(2.0, (last + 1) / CDbl(BinsPerStop)))
        End Function

        ''' <summary>War die Aufnahme in dieser Zelle am Anschlag? Gefragt wird die kleine Fassung, die die Lage behalten
        ''' hat, mit einem Block Rand.</summary>
        Private Shared Function WasClipped(alignment As PanoramaAlignment, index As Integer, cell As Integer, column As Integer, row As Integer) As Boolean
            Dim thumbnail = alignment.Frames(index).Thumbnail
            Dim p = alignment.Projection.CanvasToFrame(alignment.Cameras(index), (column + 0.5) * cell - 0.5, (row + 0.5) * cell - 0.5)
            If Double.IsNaN(p.X) OrElse Double.IsNaN(p.Y) Then Return True
            Dim bx = CInt(Math.Floor(Math.Max(-2.0, Math.Min(thumbnail.Width + 1.0, p.X / thumbnail.Block))))
            Dim by = CInt(Math.Floor(Math.Max(-2.0, Math.Min(thumbnail.Height + 1.0, p.Y / thumbnail.Block))))
            For y = Math.Max(0, by - 1) To Math.Min(thumbnail.Height - 1, by + 1)
                For x = Math.Max(0, bx - 1) To Math.Min(thumbnail.Width - 1, bx + 1)
                    If thumbnail.Clipped(y * thumbnail.Width + x) <> 0 Then Return True
                Next
            Next
            Return False
        End Function

        ''' <summary>Staucht die Lichter an Ort und Stelle.</summary>
        Public Sub Compress(image As LinearDngImage, cancellation As CancellationToken)
            Dim pixels = image.Pixels, stride = image.Width * 3
            Dim limit = CSng(Math.Pow(Knee, FocusStackImageInput.EncodingGamma))
            Parallel.For(0, image.Height, New ParallelOptions With {.CancellationToken = cancellation},
                Sub(y)
                    For o = y * stride To (y + 1) * stride - 3 Step 3
                        Dim top = Math.Max(pixels(o), Math.Max(pixels(o + 1), pixels(o + 2)))
                        If Not (top > limit) Then Continue For
                        Dim factor = CSng(Shoulder(top, Highest) / top)
                        For c = 0 To 2
                            pixels(o + c) *= factor
                        Next
                    Next
                End Sub)
        End Sub

        ''' <summary>Die Schulter in linearem Licht: unveraendert bis zum Knie, <paramref name="highest"/> wird 1, darueber
        ''' bleibt es bei 1. In Werten der Datei gerechnet, d ist der Abstand vom Knie:
        ''' d / (1 + c * d), mit c so, dass das Ende das Weiss trifft.</summary>
        Friend Shared Function Shoulder(value As Double, highest As Double) As Double
            Dim encoded = Math.Pow(value, 1.0 / FocusStackImageInput.EncodingGamma)
            If encoded <= Knee Then Return value
            Dim ending = Math.Pow(highest, 1.0 / FocusStackImageInput.EncodingGamma)
            If encoded >= ending Then Return 1.0
            Dim c = 1.0 / (1.0 - Knee) - 1.0 / (ending - Knee), d = encoded - Knee
            Return Math.Pow(Knee + d / (1.0 + c * d), FocusStackImageInput.EncodingGamma)
        End Function

    End Class

End Namespace
