Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Die verkleinerten Aufnahmen fuer die schnelle Vorschau der Arbeitsflaeche (Plan
    ''' ZUSAMMENFUEGEN.md, Stufe V3): dasselbe Kamera-RGB, als Mittel ueber Felder von
    ''' <c>factor</c> mal <c>factor</c> Punkten verkleinert, damit der Rechenkern es in einem Bruchteil
    ''' der Zeit mischt. Logik und Reihenfolge der Rechnung bleiben die des vollen Laufs, nur kleiner.
    '''
    ''' Abbildungen aus dem vollen Lauf gelten in Punkten des vollen Bildes; <see cref="ToPreview"/> und
    ''' <see cref="ToFull"/> rechnen sie zwischen beiden Rastern um. Ein Feld i des kleinen Bildes deckt
    ''' die Punkte i*f bis i*f+f-1, seine Mitte liegt bei i*f+(f-1)/2.</summary>
    Public NotInheritable Class MergePreviewFrames

        Private Sub New()
        End Sub

        ''' <summary>Die laengere Seite der verkleinerten Aufnahmen hoechstens.</summary>
        Public Const LongSide As Integer = 1024

        ''' <summary>Der ganzzahlige Verkleinerungsfaktor fuer ein Bild dieser Masse, mindestens 1.</summary>
        Public Shared Function FactorFor(width As Integer, height As Integer) As Integer
            Return Math.Max(1, CInt(Math.Ceiling(Math.Max(width, height) / CDbl(LongSide))))
        End Function

        ''' <summary>Verkleinert das Kamera-RGB um <paramref name="factor"/> (Mittel je Feld; ein Rest am
        ''' Rand unter einem ganzen Feld faellt weg). Aufnahmedaten, Matrix und Weiss bleiben. Bitgleich
        ''' ueber die Fadenzahl, jede Zeile rechnet fuer sich.</summary>
        Public Shared Function Downscale(image As LinearDngImage, factor As Integer) As LinearDngImage
            If image Is Nothing OrElse image.Pixels Is Nothing Then Return Nothing
            Dim f = Math.Max(1, factor)
            Dim w = image.Width \ f, h = image.Height \ f
            If w < 1 OrElse h < 1 Then Return Nothing
            Dim source = image.Pixels
            Dim sourceWidth = image.Width
            Dim result(w * h * 3 - 1) As Single
            Dim area = CSng(f * f)
            Parallel.For(0, h,
                Sub(y)
                    For x = 0 To w - 1
                        Dim r = 0.0, g = 0.0, b = 0.0
                        For dy = 0 To f - 1
                            Dim row = (y * f + dy) * sourceWidth
                            For dx = 0 To f - 1
                                Dim o = (row + x * f + dx) * 3
                                r += source(o) : g += source(o + 1) : b += source(o + 2)
                            Next
                        Next
                        Dim t = (y * w + x) * 3
                        result(t) = CSng(r / area) : result(t + 1) = CSng(g / area) : result(t + 2) = CSng(b / area)
                    Next
                End Sub)
            Return New LinearDngImage With {
                .Width = w, .Height = h, .Pixels = result,
                .ColorMatrix = image.ColorMatrix, .AsShotNeutral = image.AsShotNeutral,
                .Make = image.Make, .Model = image.Model, .BaselineExposure = image.BaselineExposure,
                .CameraBaseOffset = image.CameraBaseOffset, .SourceLevelEv = image.SourceLevelEv,
                .CameraName = image.CameraName, .MetadataSourcePath = image.MetadataSourcePath,
                .Shading = image.Shading?.Reduced(f)}
        End Function

        ''' <summary>Eine eigene Kopie, weil der Rechenkern die Punkte einer Aufnahme verbraucht.</summary>
        Public Shared Function Copy(image As LinearDngImage) As LinearDngImage
            If image Is Nothing Then Return Nothing
            Return New LinearDngImage With {
                .Width = image.Width, .Height = image.Height, .Pixels = CType(image.Pixels?.Clone(), Single()),
                .ColorMatrix = image.ColorMatrix, .AsShotNeutral = image.AsShotNeutral,
                .Make = image.Make, .Model = image.Model, .BaselineExposure = image.BaselineExposure,
                .CameraBaseOffset = image.CameraBaseOffset, .SourceLevelEv = image.SourceLevelEv,
                .CameraName = image.CameraName, .MetadataSourcePath = image.MetadataSourcePath, .Shading = image.Shading}
        End Function

        ''' <summary>Eine Abbildung in Punkten des vollen Bildes in die des kleinen: A^-1 T A mit
        ''' A(x) = f*x + (f-1)/2.</summary>
        Public Shared Function ToPreview(transform As Double(), factor As Integer) As Double()
            If transform Is Nothing Then Return Nothing
            Dim f = CDbl(Math.Max(1, factor))
            Dim c = (f - 1.0) / 2.0
            Dim a = {f, 0.0, c, 0.0, f, c, 0.0, 0.0, 1.0}
            Dim aInverse = {1.0 / f, 0.0, -c / f, 0.0, 1.0 / f, -c / f, 0.0, 0.0, 1.0}
            Return Multiply(aInverse, Multiply(transform, a))
        End Function

        ''' <summary>Umgekehrt: eine Abbildung des kleinen Bildes in Punkten des vollen.</summary>
        Public Shared Function ToFull(transform As Double(), factor As Integer) As Double()
            If transform Is Nothing Then Return Nothing
            Dim f = CDbl(Math.Max(1, factor))
            Dim c = (f - 1.0) / 2.0
            Dim a = {f, 0.0, c, 0.0, f, c, 0.0, 0.0, 1.0}
            Dim aInverse = {1.0 / f, 0.0, -c / f, 0.0, 1.0 / f, -c / f, 0.0, 0.0, 1.0}
            Return Multiply(a, Multiply(transform, aInverse))
        End Function

        Private Shared Function Multiply(m As Double(), n As Double()) As Double()
            Dim r(8) As Double
            For i = 0 To 2
                For j = 0 To 2
                    r(i * 3 + j) = m(i * 3) * n(j) + m(i * 3 + 1) * n(3 + j) + m(i * 3 + 2) * n(6 + j)
                Next
            Next
            Return r
        End Function

        ''' <summary>Eine HDR-Ausrichtung des vollen Laufs fuer die Vorschau: immer als Abbildung
        ''' (auch eine Verschiebung in ganzen Punkten ist im kleinen Raster keine ganze mehr).</summary>
        Public Shared Function HdrToPreview(report As HdrFrameReport, factor As Integer) As HdrFrameReport
            If report Is Nothing Then Return Nothing
            Dim full = If(report.Warped AndAlso report.Transform IsNot Nothing, report.Transform,
                          {1.0, 0.0, CDbl(report.ShiftX), 0.0, 1.0, CDbl(report.ShiftY), 0.0, 0.0, 1.0})
            Dim small = ToPreview(full, factor)
            Dim identity = report.ShiftX = 0 AndAlso report.ShiftY = 0 AndAlso Not report.Warped
            Return New HdrFrameReport With {
                .Path = report.Path, .ShiftTrusted = report.ShiftTrusted, .ResidualX = Double.NaN, .ResidualY = Double.NaN,
                .Model = report.Model, .Transform = If(identity, Nothing, small), .Warped = Not identity,
                .AlignmentFailed = report.AlignmentFailed, .CornerShift = report.CornerShift / Math.Max(1, factor)}
        End Function

    End Class

End Namespace
