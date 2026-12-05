Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks

Namespace Services

    ' DER DREHPUNKT DES KONTRASTS JE BILD (ImageAdjustments.ContrastPivotVersion 1).
    '
    ' Die Kennlinie des Kontrasts dreht in Fassung 1 nicht mehr fest um die Mitte, sondern um einen
    ' Punkt, der aus der linearen Szene des Bildes kommt: aus der Lage des geometrischen Mittels der
    ' Helligkeit zwischen ihrem kleinsten und groessten Wert. Gemessen in
    ' FerrumBuild/FerrumPix/Diagnostics/Kontrastdrehpunkt (drehpunkt.c, Fassung A) und mit dem
    ' Messschalter REGLER_KONTRAST_DREHPUNKT der Reglereichung; Rechnung und Befund in
    ' RAW_UND_FARBE.md, "Kontrast: Drehpunkt je Bild".
    '
    ' Er haengt nur am Bild, nicht an den Reglern: gerechnet wird er einmal je Decode aus den
    ' linearen 16-Bit-Daten, also VOR Belichtung, Grundbelichtung, Tonkurve, Objektivkorrektur und
    ' Zuschnitt, und hier je Datei abgelegt. Der Abnehmer fragt ihn nach dem Decode ab
    ' (ImageProcessor.ContrastPivotForSource, der Editor fuer sein Arbeitsbild). Nur fuer Dateien,
    ' die LibRaw entwickelt; lineares Licht, eine DNG-Huelle um ein fertiges Bild und alles ohne
    ' RAW-Stufe bekommen keinen und drehen fest.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Kantenlaenge der verkleinerten Kopie, an der die Regel misst (Kastenmittel).</summary>
        Private Const ContrastPivotEdge As Integer = 128

        ''' <summary>Lineares sRGB (D65) nach linearem ProPhoto (D50, Bradford), zeilenweise; wie
        ''' drehpunkt.c. Die Helligkeit der Regel wird auf ProPhoto gewogen.</summary>
        Private Shared ReadOnly ProPhotoFromLinearSrgb As Double() = {
            0.529317, 0.330092, 0.140588,
            0.098368, 0.873465, 0.028169,
            0.016879, 0.117663, 0.865457}

        ''' <summary>Die abgelegten Drehpunkte je Datei (voller Pfad): der Wert als sRGB-Grauwert und
        ''' ob er aus einem halben Decode stammt. Ein voller Decode ersetzt einen halben, nie
        ''' umgekehrt: Editor, Ausgabe und Kachel rechnen dann mit demselben Wert, sobald die Datei
        ''' einmal ganz entwickelt war. Je Eintrag wenige Byte; geleert erst bei sehr vielen Dateien.</summary>
        Private Shared ReadOnly _contrastPivots As New ConcurrentDictionary(Of String, (Pivot As Double, Half As Boolean))(StringComparer.Ordinal)
        Private Const ContrastPivotLimit As Integer = 20000

        ''' <summary>Der Drehpunkt des Kontrasts fuer <paramref name="path"/> als sRGB-Grauwert, oder 0,
        ''' wenn kein Decode dieser Datei ihn abgelegt hat. Nur ein Nachschlagen, kein Decode; darf
        ''' also auf dem Oberflaechenfaden laufen.</summary>
        Friend Shared Function ContrastPivotForFile(path As String) As Double
            Dim key = ContrastPivotKey(path)
            If key Is Nothing Then Return 0.0
            Dim entry As (Pivot As Double, Half As Boolean) = Nothing
            Return If(_contrastPivots.TryGetValue(key, entry), entry.Pivot, 0.0)
        End Function

        ''' <summary>Sorgt dafuer, dass fuer <paramref name="path"/> ein Drehpunkt abgelegt ist, und
        ''' liefert ihn: fehlt er, laeuft ein halber Decode durch das Tor (nie zwei gleichzeitig).
        ''' Fuer Abnehmer, deren Quellbild nicht aus einem Decode dieser Datei kommt (das eingebackene
        ''' Arbeitsbild eines Buendels). Nicht auf dem Oberflaechenfaden aufrufen.</summary>
        Friend Shared Function EnsureContrastPivot(path As String) As Double
            Dim known = ContrastPivotForFile(path)
            If known > 0.0 OrElse String.IsNullOrEmpty(path) OrElse Not File.Exists(path) Then Return known
            If IsLinearLightSource(path) OrElse Not CanDevelop(path) Then Return 0.0
            Try
                Using TryDecodeThumbnail(path)
                End Using
            Catch
                Return 0.0
            End Try
            Return ContrastPivotForFile(path)
        End Function

        Private Shared Function ContrastPivotKey(path As String) As String
            If String.IsNullOrEmpty(path) Then Return Nothing
            Try
                Return IO.Path.GetFullPath(path)
            Catch
                Return path
            End Try
        End Function

        ''' <summary>Ist fuer <paramref name="path"/> schon ein Drehpunkt abgelegt, der fuer einen Decode
        ''' dieser Art reicht (ein halber reicht nur fuer einen halben)?</summary>
        Private Shared Function HasContrastPivot(path As String, half As Boolean) As Boolean
            Dim key = ContrastPivotKey(path)
            Dim entry As (Pivot As Double, Half As Boolean) = Nothing
            Return key IsNot Nothing AndAlso _contrastPivots.TryGetValue(key, entry) AndAlso (half OrElse Not entry.Half)
        End Function

        ''' <summary>Rechnet den Drehpunkt aus den linearen Daten eines Decodes und legt ihn ab. Ein
        ''' voller Decode ersetzt den Wert eines halben, ein halber laesst einen vollen stehen.</summary>
        Private Shared Sub NoteContrastPivot(path As String, half As Boolean, pixels As IntPtr, width As Integer, height As Integer,
                                             toneMatrix As Single(), normalization As Double)
            Dim key = ContrastPivotKey(path)
            If key Is Nothing OrElse IsLinearLightSource(path) Then Return
            Dim existing As (Pivot As Double, Half As Boolean) = Nothing
            If half AndAlso _contrastPivots.TryGetValue(key, existing) AndAlso Not existing.Half Then Return
            Dim pivot As Double
            Try
                pivot = SceneContrastPivot(pixels, width, height, toneMatrix, normalization)
            Catch
                pivot = 0.0
            End Try
            ' Ablegen und Entfernen mit der Regel "voll bleibt vor halb" in EINEM Schritt am
            ' Woerterbuch. In der Anwendung laeuft ohnehin nur ein Decode (DecodeGate); im Messbetrieb
            ' mit mehreren (RawDecodeServiceParallelMeasurement.vb) kaeme sonst ein halber Decode, der
            ' nach dem Nachsehen oben fertig wird, ueber den Wert eines gleichzeitig fertigen vollen.
            If Not (pivot > 0.0 AndAlso pivot < 1.0) Then
                If Not half Then
                    _contrastPivots.TryRemove(key, existing)
                    Return
                End If
                Do While _contrastPivots.TryGetValue(key, existing)
                    If Not existing.Half Then Return
                    If _contrastPivots.TryRemove(New KeyValuePair(Of String, (Pivot As Double, Half As Boolean))(key, existing)) Then Return
                Loop
                Return
            End If
            If _contrastPivots.Count > ContrastPivotLimit Then _contrastPivots.Clear()
            Dim kept = _contrastPivots.AddOrUpdate(key, (pivot, half),
                Function(k, old) If(half AndAlso Not old.Half, old, (pivot, half)))
            If half AndAlso Not kept.Half Then Return
            DiagnosticLogService.LogAlways("RawDecodeService.ContrastPivot",
                $"file={IO.Path.GetFileName(path)}; half={half}; pivot={pivot:F4}")
        End Sub

        ''' <summary>Die Regel des Drehpunkts auf den linearen 16-Bit-Daten eines Decodes (drei Werte
        ''' je Bildpunkt, Zeile an Zeile), als sRGB-Grauwert; 0, wenn das Bild keinen hergibt.
        '''
        ''' Die Daten werden erst auf die Lage gebracht, die die Messung hatte (LibRaws Vorgabe mit
        ''' Beschnitt, Fassung A in drehpunkt.c): mal <paramref name="normalization"/> (das hebt die
        ''' Kopffreiheit des Entklemmens auf) und je Kanal bei 1 geklemmt. Schwarz ist schon
        ''' abgezogen und bei 0 geklemmt; die Messung zeigte, dass die Regel MIT dieser Klemme der
        ''' Referenz enger folgt. Dann ueber <paramref name="toneMatrix"/> (Kameraraum nach linearem
        ''' sRGB; Nothing, wenn die Daten schon dort sind) nach linearem ProPhoto, Y = 0,299 R +
        ''' 0,587 G + 0,114 B, als Kastenmittel auf <see cref="ContrastPivotEdge"/> Punkte lange Kante.
        '''
        ''' Regel: lo = kleinster Kasten ueber 1e-7, hi = groesster, gm = Mittel von log2(max(Y,
        ''' 1e-5)); t = (gm - lo) / (hi - lo) in log2, auf 0 bis 1 begrenzt; Drehpunkt linear
        ''' 0,18 * 2^(4 (t - 0,5)).</summary>
        Friend Shared Function SceneContrastPivot(pixels As IntPtr, width As Integer, height As Integer,
                                                  toneMatrix As Single(), normalization As Double) As Double
            If pixels = IntPtr.Zero OrElse width <= 0 OrElse height <= 0 Then Return 0.0
            ' Die Gewichte von Y auf die Kanaele der Daten: Y-Zeile mal ProPhoto mal Matrix.
            Dim weightPro(2) As Double
            For k = 0 To 2
                weightPro(k) = 0.299 * ProPhotoFromLinearSrgb(k) + 0.587 * ProPhotoFromLinearSrgb(3 + k) +
                               0.114 * ProPhotoFromLinearSrgb(6 + k)
            Next
            Dim weight(2) As Double
            If toneMatrix IsNot Nothing AndAlso toneMatrix.Length >= 9 Then
                For k = 0 To 2
                    weight(k) = weightPro(0) * toneMatrix(k) + weightPro(1) * toneMatrix(3 + k) + weightPro(2) * toneMatrix(6 + k)
                Next
            Else
                weight = weightPro
            End If
            Dim scale = If(normalization > 0.0 AndAlso Double.IsFinite(normalization), normalization, 1.0) / 65535.0

            Dim reduce = Math.Min(1.0, ContrastPivotEdge / CDbl(Math.Max(width, height)))
            Dim w = Math.Max(1, CInt(Math.Round(width * reduce, MidpointRounding.AwayFromZero)))
            Dim h = Math.Max(1, CInt(Math.Round(height * reduce, MidpointRounding.AwayFromZero)))
            Dim boxes = New Double(w * h - 1) {}
            Dim rowValues = width * 3
            Dim rowBytes = width * 6
            Parallel.For(0, h,
                Sub(by As Integer)
                    Dim y0 = CInt(CLng(by) * height \ h)
                    Dim y1 = CInt(CLng(by + 1) * height \ h)
                    If y1 <= y0 Then y1 = y0 + 1
                    Dim sums = New Double(w - 1) {}
                    Dim row(rowValues - 1) As Short
                    Dim w0 = weight(0), w1 = weight(1), w2 = weight(2)
                    For yy = y0 To y1 - 1
                        Marshal.Copy(pixels + yy * rowBytes, row, 0, rowValues)
                        For bx = 0 To w - 1
                            Dim x0 = CInt(CLng(bx) * width \ w)
                            Dim x1 = CInt(CLng(bx + 1) * width \ w)
                            If x1 <= x0 Then x1 = x0 + 1
                            Dim s = 0.0
                            For xx = x0 To x1 - 1
                                Dim o = xx * 3
                                Dim r = Math.Min(1.0, (CInt(row(o)) And &HFFFF) * scale)
                                Dim g = Math.Min(1.0, (CInt(row(o + 1)) And &HFFFF) * scale)
                                Dim b = Math.Min(1.0, (CInt(row(o + 2)) And &HFFFF) * scale)
                                s += w0 * r + w1 * g + w2 * b
                            Next
                            sums(bx) += s
                        Next
                    Next
                    For bx = 0 To w - 1
                        Dim x0 = CInt(CLng(bx) * width \ w)
                        Dim x1 = CInt(CLng(bx + 1) * width \ w)
                        If x1 <= x0 Then x1 = x0 + 1
                        boxes(by * w + bx) = sums(bx) / (CDbl(x1 - x0) * (y1 - y0))
                    Next
                End Sub)
            Return LinearToSrgbGray(ContrastPivotRule(boxes))
        End Function

        ''' <summary>Die Regel auf den Kastenmitteln, linear; 0 ohne verwertbare Helligkeit.</summary>
        Friend Shared Function ContrastPivotRule(boxes As Double()) As Double
            If boxes Is Nothing OrElse boxes.Length = 0 Then Return 0.0
            Dim lo = Double.PositiveInfinity
            Dim hi = Double.NegativeInfinity
            Dim sum = 0.0
            For Each y In boxes
                If y > 0.0000001 AndAlso y < lo Then lo = y
                If y > hi Then hi = y
                sum += Math.Log2(If(y > 0.00001, y, 0.00001))
            Next
            If Double.IsInfinity(lo) OrElse hi <= 0.0000001 Then Return 0.0
            Dim loLog = Math.Log2(lo)
            Dim span = Math.Log2(hi) - loLog
            Dim t = If(span > 0.000001, (sum / boxes.Length - loLog) / span, 0.5)
            t = Math.Max(0.0, Math.Min(1.0, t))
            Return 0.18 * Math.Pow(2.0, 4.0 * (t - 0.5))
        End Function

        Private Shared Function LinearToSrgbGray(v As Double) As Double
            If Not (v > 0.0) Then Return 0.0
            Return If(v <= 0.0031308, 12.92 * v, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055)
        End Function

    End Class

End Namespace
