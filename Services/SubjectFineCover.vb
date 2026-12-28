Imports System
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ''' <summary>Was das Motivmodell im Ausschnitt eines gezogenen Rahmens sieht: eine weiche Deckung, aus der die
    ''' Objektmaske ihre feine Kante nimmt (<see cref="SubjectMaskEdges.ApplyFine"/>). Was zum Objekt gehoert,
    ''' entscheidet weiter allein die Objektauswahl.
    '''
    ''' <para>Ein Lauf kostet Sekunden und rund zwei GB. Das Ergebnis (vier MB) gehoert deshalb gemerkt.</para></summary>
    Public NotInheritable Class SubjectFineCover

        ''' <summary>Umfeld um den Rahmen, als Anteil seiner langen Seite.</summary>
        Private Const Margin As Double = 0.1
        ''' <summary>So viel Deckung traegt das Modell auch weit neben jedem Motiv; das ist keine.</summary>
        Private Const Haze As Single = 0.03F

        Private ReadOnly _values As Single()
        Private ReadOnly _gridW As Integer, _gridH As Integer
        Private ReadOnly _crop As SKRectI, _frame As SKRectI

        Friend Sub New(values As Single(), gridW As Integer, gridH As Integer, crop As SKRectI, frame As SKRectI)
            _values = values
            _gridW = gridW
            _gridH = gridH
            _crop = crop
            _frame = frame
        End Sub

        ''' <summary>Das Modell auf dem Ausschnitt des Rahmens. Nothing, wenn es fehlt, der Speicher nicht reicht oder
        ''' der Auftrag nicht mehr gilt.</summary>
        Public Shared Function FromFrame(embedding As SubjectMaskService.Einbettung, box As SubjectMaskService.Box,
                                         Optional cancelled As Func(Of Boolean) = Nothing) As SubjectFineCover
            If Not SalientSubjectService.CurrentVersionAvailable Then Return Nothing
            Return FromFrameWith(AddressOf SalientSubjectService.CoverGrid, embedding, box, cancelled)
        End Function

        ''' <summary>Der Lauf des Modells: das verkleinerte Bild hinein, Deckung und Groesse ihres Rasters heraus.</summary>
        Friend Delegate Function GridRun(image As SKBitmap, ByRef gridW As Integer, ByRef gridH As Integer) As Single()

        ''' <summary>Wie <see cref="FromFrame"/>, mit dem Modell als Parameter: so laesst sich der Ausschnitt ohne
        ''' Modelldatei pruefen.</summary>
        Friend Shared Function FromFrameWith(run As GridRun, embedding As SubjectMaskService.Einbettung, box As SubjectMaskService.Box,
                                             Optional cancelled As Func(Of Boolean) = Nothing) As SubjectFineCover
            Dim guide = embedding?.Guide
            If guide Is Nothing Then Return Nothing
            Dim frame = Clip(box.LeftPixel, box.TopPixel, box.RightPixel, box.BottomPixel, guide)
            If frame.Width <= 0 OrElse frame.Height <= 0 Then Return Nothing
            Dim air = Margin * Math.Max(box.RightPixel - box.LeftPixel, box.BottomPixel - box.TopPixel)
            Dim crop = Clip(box.LeftPixel - air, box.TopPixel - air, box.RightPixel + air, box.BottomPixel + air, guide)
            Try
                Using small = Shrink(guide, crop)
                    If small Is Nothing OrElse (cancelled IsNot Nothing AndAlso cancelled()) Then Return Nothing
                    Dim gridW = 0, gridH = 0
                    Dim values = run(small, gridW, gridH)
                    If values Is Nothing Then Return Nothing
                    Return New SubjectFineCover(values, gridW, gridH, crop, frame)
                End Using
            Catch ex As OutOfMemoryException
                DiagnosticLogService.LogAlways("MotivMaske", "Feine Kante: " & ex.Message)
                Return Nothing
            End Try
        End Function

        Private Shared Function Clip(left As Double, top As Double, right As Double, bottom As Double, guide As SubjectEdgeGuide) As SKRectI
            Return New SKRectI(CInt(Math.Round(Math.Max(0.0, left))), CInt(Math.Round(Math.Max(0.0, top))),
                               CInt(Math.Round(Math.Min(guide.Width, right))), CInt(Math.Round(Math.Min(guide.Height, bottom))))
        End Function

        ''' <summary>Der Ausschnitt in der Groesse, in der das Modell ihn liest. Die volle Groesse ist wieder frei, bevor
        ''' es laeuft.</summary>
        Private Shared Function Shrink(guide As SubjectEdgeGuide, crop As SKRectI) As SKBitmap
            Dim w = crop.Width, stride = guide.Width
            Using full = New SKBitmap(New SKImageInfo(w, crop.Height, SKColorType.Bgra8888, SKAlphaType.Opaque))
                Dim target = full.GetPixels(), rowBytes = full.RowBytes
                If target = IntPtr.Zero Then Return Nothing
                ImageProcessor.ForEachRow(w, crop.Height,
                    Sub(y)
                        Dim row(w * 4 - 1) As Byte
                        Dim i = ((crop.Top + y) * stride + crop.Left) * 3
                        For x = 0 To w - 1
                            row(x * 4) = guide.Pixels(i)
                            row(x * 4 + 1) = guide.Pixels(i + 1)
                            row(x * 4 + 2) = guide.Pixels(i + 2)
                            row(x * 4 + 3) = 255
                            i += 3
                        Next
                        Marshal.Copy(row, 0, IntPtr.Add(target, y * rowBytes), row.Length)
                    End Sub)
                Const Edge As Integer = SalientSubjectService.ModelEdge
                Dim small = New SKBitmap(New SKImageInfo(Edge, Edge, SKColorType.Bgra8888, SKAlphaType.Opaque))
                If ImageProcessor.ScalePixelsFast(full, small, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) Then Return small
                small.Dispose()
                Return Nothing
            End Using
        End Function

        ''' <summary>Deckung an einer Stelle des Bildes (Mitte eines Bildpunkts ist .5), ausserhalb des Rahmens null.</summary>
        Friend Function At(x As Double, y As Double) As Single
            If x < _frame.Left OrElse y < _frame.Top OrElse x >= _frame.Right OrElse y >= _frame.Bottom Then Return 0.0F
            Dim fx = (x - _crop.Left) * _gridW / _crop.Width - 0.5, fy = (y - _crop.Top) * _gridH / _crop.Height - 0.5
            Dim cx = CInt(Math.Floor(fx)), cy = CInt(Math.Floor(fy))
            Dim tx = CSng(fx - cx), ty = CSng(fy - cy)
            Dim x0 = Math.Max(0, Math.Min(_gridW - 1, cx)), x1 = Math.Max(0, Math.Min(_gridW - 1, cx + 1))
            Dim y0 = Math.Max(0, Math.Min(_gridH - 1, cy)) * _gridW, y1 = Math.Max(0, Math.Min(_gridH - 1, cy + 1)) * _gridW
            Dim top = _values(y0 + x0) + (_values(y0 + x1) - _values(y0 + x0)) * tx
            Dim bottom = _values(y1 + x0) + (_values(y1 + x1) - _values(y1 + x0)) * tx
            Return Math.Max(0.0F, Math.Min(1.0F, (top + (bottom - top) * ty - Haze) / (1.0F - 2.0F * Haze)))
        End Function

    End Class

End Namespace
