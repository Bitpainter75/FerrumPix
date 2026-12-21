Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Das Dateiformat der Ebenenausgabe der Arbeitsflaeche.</summary>
    Public Enum MergeLayerFormat
        ''' <summary>Photoshop-Datei mit 16 Bit (PsdWriterService).</summary>
        Psd = 0
        ''' <summary>TIFF mit 16 Bit, sichtbar das Ergebnis, die Ebenen im Tag 37724.</summary>
        Tiff = 1
    End Enum

    ''' <summary>Eine Aufnahme fuer die Ebenenausgabe.</summary>
    Public NotInheritable Class MergeLayerShot
        Public Property Path As String = ""
        ''' <summary>Abbildung Bezug auf Aufnahme in Punkten des Ergebnisses (wie im Rechenkern, samt
        ''' Verschiebung von Hand); Nothing, wenn die Aufnahme nicht bewegt ist.</summary>
        Public Property Transform As Double()
        ''' <summary>Bei HDR aus RAW: so viele Blenden heller entwickelt, dass die Aufnahme so hell wie die
        ''' Bezugsaufnahme erscheint (wie links in der Arbeitsflaeche).</summary>
        Public Property ExposureOffset As Double
        ''' <summary>Die Maske der Aufnahme oder Nothing.</summary>
        Public Property Mask As MergeShotMask
    End Class

    ''' <summary>
    ''' Gibt die ausgerichteten Aufnahmen einer Reihe als Ebenen aus (Plan ZUSAMMENFUEGEN.md, Fahrplan
    ''' Punkt 11), zum Nacharbeiten in einem anderen Bildprogramm.
    '''
    ''' JE EBENE eine Aufnahme, mit dem Dateinamen als Namen, so gelegt wie im Rechenkern
    ''' (<see cref="ImageAlignmentService.Warp"/> mit derselben Abbildung): fertige Bilder mit ihren Werten
    ''' aus der Datei, RAW mit den Startwerten einer RAW entwickelt (ohne Sensorrand, Seitenverhaeltnis und
    ''' Objektivkorrektur, damit das Bild die Flaeche traegt, in der die Abbildung gilt). Wo eine Aufnahme
    ''' nach dem Legen nicht deckt, ist die Ebene durchsichtig. Wahlweise das Ergebnis als oberste Ebene;
    ''' das sichtbare Bild der Datei ist immer das Ergebnis. Masken der Wirkung Bevorzugen gehen als
    ''' Ebenenmaske mit, Meiden umgekehrt; Detail, Aufhellen und Abdunkeln lassen sich als Ebenenmaske
    ''' nicht ausdruecken und bleiben weg. Ein Zuschnitt schneidet Ebenen und Ergebnis gleich zu.
    '''
    ''' Reihenfolge im Ebenenstapel von oben: das Ergebnis, dann die Aufnahmen in der Reihenfolge der Liste.
    ''' Alles mit 16 Bit; die PSD traegt dabei wie jede PSD dieses Schreibers das sRGB-Profil.
    '''
    ''' SPEICHER: jede Ebene steht bis zum Schreiben mit 8 Byte je Punkt im Speicher, dazu gepackt.
    ''' </summary>
    Public NotInheritable Class MergeLayerExport

        Private Sub New()
        End Sub

        ''' <summary>Schreibt die Ebenen atomar nach <paramref name="target"/>. RAW werden nacheinander
        ''' entwickelt (je ein Decode durch die Schleuse). False bei Fehler, Abbruch oder wenn eine Aufnahme
        ''' nicht die Masse des Ergebnisses hat.</summary>
        ''' <param name="resultPath">Das gerechnete Ergebnis (TIFF bei fertigen Bildern, sonst DNG).</param>
        ''' <param name="resultRecipe">Bei RAW die Startwerte des Ergebnisses; Nothing: die einer RAW.</param>
        ''' <param name="crop">Zuschnitt in Punkten des Ergebnisses, Nothing: ganz.</param>
        ''' <param name="resultName">Name der Ebene mit dem Ergebnis (mit <paramref name="includeResult"/>).</param>
        Public Shared Function Export(target As String, format As MergeLayerFormat, shots As IReadOnlyList(Of MergeLayerShot),
                                      resultPath As String, resultRecipe As ImageAdjustments, imageSeries As Boolean,
                                      width As Integer, height As Integer, crop As SKRectI?, includeResult As Boolean,
                                      resultName As String, cancel As CancellationToken) As Boolean
            If String.IsNullOrEmpty(target) OrElse shots Is Nothing OrElse shots.Count = 0 OrElse width <= 0 OrElse height <= 0 Then Return False
            Dim area = If(crop, New SKRectI(0, 0, width, height))
            area.Intersect(New SKRectI(0, 0, width, height))
            If area.Width <= 0 OrElse area.Height <= 0 Then Return False
            Dim parallel As New ParallelOptions With {.CancellationToken = cancel}
            Dim layers As New List(Of PsdWriterService.PsdLayerInput)()
            Dim composite As SKBitmap = Nothing
            Try
                Dim icc As Byte() = Nothing
                Dim result = LoadKernel(resultPath, If(imageSeries, Nothing, RecipeForResult(resultRecipe)), width, height, icc)
                If result Is Nothing Then Return False
                composite = ToDeepBitmap(result, Nothing, width, area, opaque:=True)
                If includeResult Then
                    layers.Add(New PsdWriterService.PsdLayerInput With {
                        .Name = resultName, .Pixels = composite, .DeepPixels = composite,
                        .Left = 0, .Top = 0})
                End If
                result = Nothing
                For Each shot In shots
                    cancel.ThrowIfCancellationRequested()
                    Dim ignored As Byte() = Nothing
                    Dim pixels = LoadKernel(shot.Path, If(imageSeries, Nothing, ShotRecipe(shot)), width, height, ignored)
                    If pixels Is Nothing Then Return False
                    Dim covered As Byte() = Nothing
                    If shot.Transform IsNot Nothing Then pixels = ImageAlignmentService.Warp(pixels, width, height, shot.Transform, covered, parallel)
                    Dim bitmap = ToDeepBitmap(pixels, covered, width, area, opaque:=False)
                    pixels = Nothing
                    Dim layer As New PsdWriterService.PsdLayerInput With {
                        .Name = IO.Path.GetFileName(shot.Path), .Pixels = bitmap, .DeepPixels = bitmap, .Left = 0, .Top = 0}
                    layer.MaskPixels = LayerMask(shot.Mask, width, height, area)
                    layers.Add(layer)
                Next
                cancel.ThrowIfCancellationRequested()
                ' Die Datei nennt ihre Ebenen von unten nach oben.
                layers.Reverse()
                If format = MergeLayerFormat.Psd Then
                    Return PsdWriterService.Save(target, composite, layers, deepComposite:=composite)
                End If
                Dim block = PsdWriterService.BuildTiffImageSourceData(layers, deep:=True)
                Return block IsNot Nothing AndAlso
                       TiffWriterService.WriteWithProfile(target, composite, Nothing, "", If(icc, SrgbIccProfile.Bytes()), block)
            Catch ex As OperationCanceledException
                Return False
            Finally
                For Each layer In layers
                    If Not ReferenceEquals(layer.Pixels, composite) Then layer.Pixels?.Dispose()
                    layer.MaskPixels?.Dispose()
                Next
                composite?.Dispose()
            End Try
        End Function

        ''' <summary>Die Startwerte einer RAW-Aufnahme fuer ihre Ebene: wie links in der Arbeitsflaeche, ohne
        ''' Objektivkorrektur (der Rechenkern legt die Aufnahmen ohne sie).</summary>
        Friend Shared Function ShotRecipe(shot As MergeLayerShot) As ImageAdjustments
            Dim adjustments = ImageAdjustments.ForUneditedRaw(shot.Path)
            adjustments.Exposure = CSng(Math.Max(-5.0, Math.Min(5.0, adjustments.Exposure + shot.ExposureOffset)))
            adjustments.RawSensorEdgeCrop = False
            adjustments.RawCameraAspectCrop = False
            adjustments.LensDistortion = False
            adjustments.LensTca = False
            adjustments.LensVignetting = False
            Return adjustments
        End Function

        Private Shared Function RecipeForResult(start As ImageAdjustments) As ImageAdjustments
            Dim adjustments = If(start?.Clone(), New ImageAdjustments())
            adjustments.RawSensorEdgeCrop = False
            adjustments.RawCameraAspectCrop = False
            Return adjustments
        End Function

        ''' <summary>Die Werte einer Datei im Kern (Wert der Datei hoch <see cref="FocusStackImageInput.EncodingGamma"/>).
        ''' Mit <paramref name="develop"/> wird eine RAW erst mit diesen Werten als TIFF mit 16 Bit entwickelt
        ''' (der Weg des Exports) und dann gelesen. Nothing, wenn die Masse nicht stimmen.</summary>
        Private Shared Function LoadKernel(path As String, develop As ImageAdjustments, width As Integer, height As Integer,
                                           ByRef icc As Byte()) As Single()
            Dim readPath = path
            Dim temporary = ""
            Try
                If develop IsNot Nothing Then
                    temporary = IO.Path.Combine(IO.Path.GetTempPath(), "ferrumpix-layer-" & Guid.NewGuid().ToString("N") & ".tif")
                    If Not ImageProcessor.SaveImage(path, temporary, develop, 100, preserveMetadata:=False, bitDepth:=16) Then Return Nothing
                    readPath = temporary
                End If
                Dim image = FocusStackImageInput.Load(readPath)
                If image Is Nothing OrElse image.Width <> width OrElse image.Height <> height Then
                    DiagnosticLogService.LogAlways("MergeLayerExport",
                        $"Masse passen nicht: {IO.Path.GetFileName(path)} {If(image?.Width, 0)} x {If(image?.Height, 0)} gegen {width} x {height}")
                    Return Nothing
                End If
                icc = FocusStackImageInput.ReadIcc(readPath)
                Return image.Pixels
            Finally
                If temporary.Length > 0 Then
                    Try
                        File.Delete(temporary)
                    Catch
                    End Try
                End If
            End Try
        End Function

        ''' <summary>Kernwerte zurueck in die Werte der Datei, als Bild mit 16 Bit im Ausschnitt
        ''' <paramref name="area"/>; durchsichtig, wo <paramref name="covered"/> 0 ist.</summary>
        Friend Shared Function ToDeepBitmap(kernel As Single(), covered As Byte(), width As Integer, area As SKRectI, opaque As Boolean) As SKBitmap
            Dim bitmap = ImageProcessor.NewDeepBitmap(area.Width, area.Height, If(opaque, SKAlphaType.Opaque, SKAlphaType.Unpremul))
            If bitmap Is Nothing Then Throw New OutOfMemoryException("Ebene mit 16 Bit")
            Dim inverse = 1.0 / FocusStackImageInput.EncodingGamma
            Dim basePtr = bitmap.GetPixels()
            Dim stride = bitmap.RowBytes
            Dim w = area.Width
            System.Threading.Tasks.Parallel.For(0, area.Height,
                Sub(row)
                    Dim line(w * 4 - 1) As Short
                    Dim y = area.Top + row
                    For i = 0 To w - 1
                        Dim p = y * width + area.Left + i
                        For c = 0 To 2
                            Dim v = kernel(p * 3 + c)
                            Dim encoded = If(v > 0.0F, Math.Pow(Math.Min(1.0, v), inverse), 0.0)
                            line(i * 4 + c) = ImageProcessor.ToDeepShort(CInt(Math.Round(encoded * 65535.0)))
                        Next
                        line(i * 4 + 3) = If(opaque OrElse covered Is Nothing OrElse covered(p) <> 0, -1S, 0S)
                    Next
                    Marshal.Copy(line, 0, IntPtr.Add(basePtr, row * stride), w * 4)
                End Sub)
            Return bitmap
        End Function

        ''' <summary>Die Maske als Ebenenmaske (Alpha8, 255 zeigt die Ebene) im Ausschnitt, oder Nothing:
        ''' Bevorzugen wie gemalt, Meiden umgekehrt, die uebrigen Wirkungen nicht.</summary>
        Friend Shared Function LayerMask(mask As MergeShotMask, width As Integer, height As Integer, area As SKRectI) As SKBitmap
            If mask Is Nothing OrElse mask.IsEmpty() Then Return Nothing
            If mask.Effect <> MergeMaskEffect.Prefer AndAlso mask.Effect <> MergeMaskEffect.Avoid Then Return Nothing
            Dim invert = mask.Effect = MergeMaskEffect.Avoid
            Dim bitmap As New SKBitmap(New SKImageInfo(area.Width, area.Height, SKColorType.Alpha8, SKAlphaType.Unpremul))
            Dim values(area.Width * area.Height - 1) As Byte
            Dim w = area.Width
            System.Threading.Tasks.Parallel.For(0, area.Height,
                Sub(row)
                    Dim v = (area.Top + row + 0.5) / height
                    For i = 0 To w - 1
                        Dim amount = mask.AmountAt((area.Left + i + 0.5) / width, v)
                        If invert Then amount = 1.0 - amount
                        values(row * w + i) = CByte(Math.Round(amount * 255.0))
                    Next
                End Sub)
            Dim stride = bitmap.RowBytes
            For row = 0 To area.Height - 1
                Marshal.Copy(values, row * w, IntPtr.Add(bitmap.GetPixels(), row * stride), w)
            Next
            Return bitmap
        End Function

    End Class

End Namespace
