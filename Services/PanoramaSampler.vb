Imports System

Namespace Services

    ''' <summary>
    ''' Tastet eine volle Aufnahme an beliebigen Stellen ab: Lanczos-3 mit wiederholtem Rand, derselbe Kern wie
    ''' in <see cref="ImageAlignmentService.Warp"/>, die Gewichte aus einer Tabelle. Wird die Leinwand kleiner
    ''' gerechnet als die Aufnahmen, ist der Kern um dasselbe Mass breiter, sonst flimmerten feine Muster.
    ''' Nicht fuer mehrere Faeden: jeder nimmt seinen eigenen.
    ''' </summary>
    Friend NotInheritable Class PanoramaSampler
        Private Const Lobes As Integer = 3
        Private Const TableSteps As Integer = 2048
        Private Shared ReadOnly Table As Single() = BuildTable()

        ''' <summary>Nicht die Punkte selbst: ein alter Abtaster hielte sie sonst fest, wenn der Mischer die Aufnahme
        ''' schon freigegeben hat.</summary>
        Private ReadOnly _image As LinearDngImage
        Private ReadOnly _width As Integer
        Private ReadOnly _height As Integer
        Private ReadOnly _stretch As Double
        Private ReadOnly _taps As Integer
        Private ReadOnly _weightsX As Single()
        Private ReadOnly _weightsY As Single()

        ''' <param name="scale">Leinwandpunkte je Punkt der Aufnahme.</param>
        Public Sub New(image As LinearDngImage, scale As Double)
            _image = image
            _width = image.Width
            _height = image.Height
            _stretch = Math.Max(1.0, 1.0 / scale)
            _taps = 2 * CInt(Math.Ceiling(Lobes * _stretch))
            _weightsX = New Single(_taps - 1) {}
            _weightsY = New Single(_taps - 1) {}
        End Sub

        Private Shared Function BuildTable() As Single()
            Dim result(Lobes * TableSteps + 1) As Single
            For i = 0 To result.Length - 1
                Dim t = i / CDbl(TableSteps)
                If i = 0 Then
                    result(i) = 1.0F
                ElseIf t < Lobes Then
                    Dim p = Math.PI * t
                    result(i) = CSng(Lobes * Math.Sin(p) * Math.Sin(p / Lobes) / (p * p))
                End If
            Next
            Return result
        End Function

        ''' <summary>Setzt die Gewichte einer Achse, Summe 1; die erste Stelle.</summary>
        Private Function Weigh(position As Double, weights As Single()) As Integer
            Dim first = CInt(Math.Floor(position)) - _taps \ 2 + 1
            Dim sum = 0.0F
            For i = 0 To _taps - 1
                Dim distance = Math.Abs(position - (first + i)) / _stretch
                Dim value = If(distance >= Lobes, 0.0F, Table(CInt(distance * TableSteps)))
                weights(i) = value
                sum += value
            Next
            For i = 0 To _taps - 1
                weights(i) /= sum
            Next
            Return first
        End Function

        ''' <summary>Alle drei Kanaele an (x, y), nie unter 0. Die Stelle liegt im Bild.</summary>
        Public Sub Sample(x As Double, y As Double, ByRef r As Single, ByRef g As Single, ByRef b As Single)
            Dim pixels = _image.Pixels
            Dim x0 = Weigh(x, _weightsX), y0 = Weigh(y, _weightsY)
            Dim inside = x0 >= 0 AndAlso x0 + _taps <= _width
            Dim sumR = 0.0F, sumG = 0.0F, sumB = 0.0F
            For j = 0 To _taps - 1
                Dim row = Math.Max(0, Math.Min(_height - 1, y0 + j)) * _width
                Dim rowR = 0.0F, rowG = 0.0F, rowB = 0.0F
                For i = 0 To _taps - 1
                    Dim column = If(inside, x0 + i, Math.Max(0, Math.Min(_width - 1, x0 + i)))
                    Dim o = (row + column) * 3
                    Dim w = _weightsX(i)
                    rowR += pixels(o) * w : rowG += pixels(o + 1) * w : rowB += pixels(o + 2) * w
                Next
                sumR += rowR * _weightsY(j) : sumG += rowG * _weightsY(j) : sumB += rowB * _weightsY(j)
            Next
            r = Math.Max(0.0F, sumR) : g = Math.Max(0.0F, sumG) : b = Math.Max(0.0F, sumB)
        End Sub

        ''' <summary>Ein Kanal an (x, y); eine Stelle ausserhalb nimmt den Rand.</summary>
        Public Function SampleChannel(x As Double, y As Double, channel As Integer) As Single
            Dim pixels = _image.Pixels
            Dim x0 = Weigh(Math.Max(0.0, Math.Min(_width - 1.0, x)), _weightsX), y0 = Weigh(Math.Max(0.0, Math.Min(_height - 1.0, y)), _weightsY)
            Dim sum = 0.0F
            For j = 0 To _taps - 1
                Dim row = Math.Max(0, Math.Min(_height - 1, y0 + j)) * _width
                Dim part = 0.0F
                For i = 0 To _taps - 1
                    part += pixels((row + Math.Max(0, Math.Min(_width - 1, x0 + i))) * 3 + channel) * _weightsX(i)
                Next
                sum += part * _weightsY(j)
            Next
            Return Math.Max(0.0F, sum)
        End Function
    End Class

End Namespace
