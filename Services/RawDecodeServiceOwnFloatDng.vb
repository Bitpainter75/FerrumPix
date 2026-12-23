Imports System
Imports System.IO
Imports System.IO.Compression
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks

Namespace Services

    ' Die eigene lineare DNG mit halber Gleitkommazahl (LinearDngSampleFormat.Float16, das Ergebnis
    ' eines HDR aus RAW) im Decode, mit voller Feinheit.
    '
    ' WOZU EIN EIGENER LESER. LibRaw wandelt Gleitkomma beim Auspacken in Ganzzahl und schneidet ab,
    ' auf hoechstens 15 Bit. Ein HDR aus einer sehr dunklen Reihe hat in den Schatten aber nur eine
    ' Handvoll solcher Stufen und kaum noch Rauschen, das sie verwischt: angehoben zerfaellt die
    ' Flaeche in Farbflecken. LibRaw oeffnet die Datei weiter und liefert Weissabgleich und Matrix;
    ' nur Auspacken und Entwickeln entfallen (die Daten sind schon demosaikiert).
    '
    ' WARUM DER ZWISCHENSPEICHER EINEN BRUCHTEIL BEKOMMT. Die Datei allein genuegt nicht: der
    ' Zwischenspeicher haelt lineare Ganzzahlen mit 16 Bit, und Kopfraum, Entklemmen und der Platz der
    ' Lichterrekonstruktion lassen den Schatten dort noch weniger Stufen als einer Datei mit 16 Bit.
    ' Neben den Ganzzahlen liegt deshalb je Wert ein Byte mit dem Rest auf den genauen Wert. Alles, was
    ' misst oder in den Lichtern rekonstruiert, liest weiter die Ganzzahlen; nur das Umsetzen
    ' (Convert16Rows) nimmt den Rest dazu. Jede andere Datei hat keinen Rest und rechnet bitgleich.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Das Vollbild einer eigenen linearen DNG mit halber Gleitkommazahl, die Werte als
        ''' Bitmuster wie in der Datei.</summary>
        Friend NotInheritable Class OwnFloatImage
            Public Width As Integer
            Public Height As Integer
            ''' <summary>Je Bildpunkt Rot, Gruen, Blau, zeilenweise.</summary>
            Public Values As UShort()
        End Class

        ''' <summary>Der Wert zu jedem Bitmuster einer halben Gleitkommazahl, relativ zum Weiss der
        ''' Datei; unter null und keine Zahl wird null.</summary>
        Friend Shared ReadOnly OwnFloatValues As Single() = BuildOwnFloatValues()

        Private Shared Function BuildOwnFloatValues() As Single()
            Dim values(65535) As Single
            For i = 0 To 65535
                Dim v = CSng(BitConverter.UInt16BitsToHalf(CUShort(i)))
                values(i) = If(Single.IsFinite(v) AndAlso v > 0.0F, v / LinearDngWriterService.FloatWhiteLevel, 0.0F)
            Next
            Return values
        End Function

        ''' <summary>Liest das Vollbild, wenn die Datei eine eigene lineare DNG mit halber
        ''' Gleitkommazahl im Aufbau unseres Schreibers ist; sonst Nothing, dann liest LibRaw.</summary>
        Friend Shared Function TryReadOwnFloat(path As String) As OwnFloatImage
            If Not OwnLinearDngInfoOf(path).IsHalfFloat Then Return Nothing
            Dim strips = TiffPreviewService.TryReadHalfFloatStrips(path)
            If strips Is Nothing Then Return Nothing
            Try
                Dim rowValues = strips.Width * 3
                Dim rowBytes = rowValues * 2
                Dim values(CInt(CLng(rowValues) * strips.Height) - 1) As UShort
                Parallel.For(0, strips.Packed.Length,
                    Sub(s)
                        Dim firstRow = s * strips.RowsPerStrip
                        Dim rows = Math.Min(strips.RowsPerStrip, strips.Height - firstRow)
                        Dim planes(rows * rowBytes - 1) As Byte
                        Using packed As New MemoryStream(strips.Packed(s)), zlib As New ZLibStream(packed, CompressionMode.Decompress)
                            zlib.ReadExactly(planes, 0, planes.Length)
                        End Using
                        For r = 0 To rows - 1
                            ' Gleitkomma-Vorhersage zurueck (LinearDngWriterService.EncodeStrip): erst die
                            ' Abstaende je Kanal aufsummieren, dann hohes und niedriges Byte zusammen.
                            Dim start = r * rowBytes
                            For i = start + 3 To start + rowBytes - 1
                                planes(i) = CByte((CInt(planes(i)) + planes(i - 3)) And &HFF)
                            Next
                            Dim target = (firstRow + r) * rowValues
                            For i = 0 To rowValues - 1
                                values(target + i) = CUShort((CInt(planes(start + i)) << 8) Or planes(start + rowValues + i))
                            Next
                        Next
                    End Sub)
                Return New OwnFloatImage With {.Width = strips.Width, .Height = strips.Height, .Values = values}
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.OwnFloat", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Faktor je Kanal, mit dem LibRaw die Werte dieser Datei in 16 Bit legt: der
        ''' Multiplikator geteilt durch den groessten (entklemmt) oder den kleinsten (Beschnitt).
        ''' Nothing bei unbrauchbaren Multiplikatoren.</summary>
        Private Shared Function OwnFloatGains(multipliers As Single(), unclipping As Boolean) As Double()
            If multipliers Is Nothing OrElse multipliers.Length < 3 Then Return Nothing
            Dim fourth = If(multipliers.Length > 3 AndAlso multipliers(3) > 0.0F, multipliers(3), multipliers(1))
            Dim smallest = Math.Min(Math.Min(multipliers(0), multipliers(1)), Math.Min(multipliers(2), fourth))
            Dim largest = Math.Max(Math.Max(multipliers(0), multipliers(1)), Math.Max(multipliers(2), fourth))
            If Not (smallest > 0.0F) OrElse Not Single.IsFinite(largest) Then Return Nothing
            Dim divisor = CDbl(If(unclipping, largest, smallest))
            Return {multipliers(0) / divisor * 65535.0, multipliers(1) / divisor * 65535.0, multipliers(2) / divisor * 65535.0}
        End Function

        ''' <summary>Die Ganzzahlen, wie LibRaw sie lieferte (nur gerundet statt abgeschnitten), in
        ''' einem neuen nativen Puffer; Freigabe mit FreeHGlobal beim Aufrufer.</summary>
        Private Shared Function OwnFloatTo16Bit(image As OwnFloatImage, gains As Double()) As IntPtr
            Dim rowValues = image.Width * 3
            Dim buffer = Marshal.AllocHGlobal(New IntPtr(CLng(rowValues) * image.Height * 2L))
            Try
                Dim values = image.Values
                Parallel.For(0, image.Height,
                    Function() New Short(rowValues - 1) {},
                    Function(y, state, row)
                        Dim start = y * rowValues
                        For i = 0 To rowValues - 1
                            Dim q = CInt(Math.Min(65535.0, OwnFloatValues(values(start + i)) * gains(i Mod 3)))
                            row(i) = CShort(If(q >= 32768, q - 65536, q))
                        Next
                        Marshal.Copy(row, 0, buffer + start * 2, rowValues)
                        Return row
                    End Function,
                    Sub(row)
                    End Sub)
                Return buffer
            Catch
                Marshal.FreeHGlobal(buffer)
                Throw
            End Try
        End Function

        ''' <summary>Je Wert der Rest von der Ganzzahl in <paramref name="data"/> zum genauen Wert der
        ''' Datei (<see cref="FractionValue"/>). <paramref name="scale"/>: was seit
        ''' <see cref="OwnFloatTo16Bit"/> auf die Ganzzahlen gerechnet wurde (Platz der
        ''' Lichterrekonstruktion). Weicht eine Ganzzahl um mehr als die Rundungen ab, hat ein Schritt sie
        ''' geaendert (rekonstruierte Lichter, Klemmung); dann gilt sie ohne Rest.</summary>
        Private Shared Function OwnFloatFraction(image As OwnFloatImage, gains As Double(), scale As Double, data As IntPtr) As Byte()
            Dim rowValues = image.Width * 3
            Dim values = image.Values
            Dim fraction(values.Length - 1) As Byte
            Dim factors = {gains(0) * scale, gains(1) * scale, gains(2) * scale}
            Parallel.For(0, image.Height,
                Function() New Short(rowValues - 1) {},
                Function(y, state, row)
                    Dim start = y * rowValues
                    Marshal.Copy(data + start * 2, row, 0, rowValues)
                    For i = 0 To rowValues - 1
                        Dim rest = OwnFloatValues(values(start + i)) * factors(i Mod 3) - (row(i) And &HFFFF)
                        fraction(start + i) = If(Math.Abs(rest) <= 1.0, CByte(128 + CInt(rest * 127.0)), CByte(128))
                    Next
                    Return row
                End Function,
                Sub(row)
                End Sub)
            Return fraction
        End Function

        ''' <summary>Der Rest zu jedem Byte aus <see cref="OwnFloatFraction"/>, in Stufen der
        ''' 16-Bit-Daten; 128 ist null.</summary>
        Private Shared ReadOnly FractionValue As Single() =
            System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, 256), Function(i) (i - 128) / 127.0F))

    End Class

End Namespace
