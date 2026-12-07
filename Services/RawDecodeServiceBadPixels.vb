Imports System
Imports System.Runtime.InteropServices

Namespace Services

    ' Die Liste defekter Bildpunkte einer DNG (OpcodeList1) auf LibRaws Rohpuffer, siehe
    ' DngBadPixelService. Gerufen in DecodeCore gleich nach dem Auspacken: vor der Messung des
    ' Sockels, vor den Pegeln, vor der Abschattung aus OpcodeList2 und vor LibRaws Entwicklung, also
    ' vor allem, was die Rohwerte weiterverwendet.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Datei und Zahl der ersetzten Punkte des letzten Laufs, der etwas zu ersetzen
        ''' hatte; fuer den Pruefstand.</summary>
        Private Shared _lastBadPixels As (File As String, Replaced As Integer)

        ''' <summary>Ersetzt die defekten Bildpunkte, die die DNG nennt. Nur fuer Rohdaten mit
        ''' Farbfilter (FindRawImage verlangt das); sonst, ohne Liste oder wenn die Masse nicht zur
        ''' Datei passen, bleibt alles, wie LibRaw es gelesen hat.</summary>
        Private Shared Sub ApplyDngBadPixels(handle As IntPtr, path As String)
            Try
                Dim badPixels = DngBadPixelService.Read(path)
                If badPixels Is Nothing OrElse _getRawWidth Is Nothing OrElse _getRawHeight Is Nothing Then Return
                Dim rawWidth = _getRawWidth(handle)
                Dim rawHeight = _getRawHeight(handle)
                If rawWidth <= 0 OrElse rawHeight <= 0 Then Return
                If (Marshal.ReadInt16(handle, SizesRawWidthOffset) And &HFFFF) <> rawWidth OrElse
                   (Marshal.ReadInt16(handle, SizesRawHeightOffset) And &HFFFF) <> rawHeight Then Return
                Dim pitch = Marshal.ReadInt32(handle, SizesRawPitchOffset)
                Dim rawImage = FindRawImage(handle)
                If rawImage = IntPtr.Zero Then Return
                Dim clock = Diagnostics.Stopwatch.StartNew()
                Dim replaced = DngBadPixelService.ApplyToRaw(badPixels, rawImage, rawWidth, rawHeight, pitch)
                _lastBadPixels = (IO.Path.GetFileName(path), replaced)
                DiagnosticLogService.LogAlways("RawDecodeService.BadPixels",
                    $"file={IO.Path.GetFileName(path)}; constants={badPixels.Constants.Count}; points={badPixels.Points.Count}; " &
                    $"rects={badPixels.Rects.Count}; replaced={replaced}{If(replaced < 0, " (zu viele, nichts ersetzt)", "")}; " &
                    $"raw={rawWidth}x{rawHeight}, file={badPixels.Width}x{badPixels.Height}; {clock.ElapsedMilliseconds} ms")
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.BadPixels", ex)
            End Try
        End Sub

    End Class

End Namespace
