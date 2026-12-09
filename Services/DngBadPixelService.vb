Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices

Namespace Services

    ''' <summary>Die Liste defekter Bildpunkte, die eine DNG in OpcodeList1 traegt
    ''' (FixBadPixelsConstant, FixBadPixelsList), auf die Sensordaten angewandt, bevor irgendetwas
    ''' die Rohwerte liest.
    '''
    ''' WARUM: CHDK-Kompakte und manche Telefone schreiben die Bildpunkte, die die Kamera als defekt
    ''' kennt, als 0 in die Rohdaten und melden das mit FixBadPixelsConstant (Konstante 0). LibRaw
    ''' liest OpcodeList1 nur ein und wendet sie allein ueber das DNG SDK an, das nicht mitgebaut ist.
    ''' Ohne diesen Schritt kamen die Nullen als dunkle Flecken ins Bild: gemessen am 2026-12-07 in
    ''' 14 von 180 DNGs des Bestands, 96 bis 25405 Punkte je Datei, jeder unter der Haelfte seiner
    ''' gleichfarbigen Nachbarn (Build-Repo Diagnostics/HeissePixel).
    '''
    ''' DIE REGEL kommt aus der DNG-Spezifikation: OpcodeList1 wirkt auf das Bild der Stufe 1, also
    ''' auf die gespeicherten Rohwerte vor Linearisierung und Schwarzabzug, in Koordinaten des ganzen
    ''' gespeicherten Bildes (nicht der ActiveArea). Die Liste ist immer grosse Endianness, gleich wie
    ''' die Datei selbst. FixBadPixelsConstant (Opcode 4): jeder Wert gleich der Konstante ist defekt.
    ''' FixBadPixelsList (Opcode 5): die genannten Punkte (Zeile, Spalte) und Rechtecke (oben, links,
    ''' unten, rechts; unten und rechts ausschliesslich) sind defekt.
    '''
    ''' DER ERSATZ ist das Mittel der gleichfarbigen Nachbarn im Abstand 2 (waagrecht, senkrecht,
    ''' schraeg), die selbst nicht defekt sind; fehlen solche, der naechste Ring im Abstand 4, 6 und so
    ''' fort. Im Abstand 2 liegt in jedem 2x2-Muster dieselbe Farbe, BayerPhase wird dafuer also nicht
    ''' gebraucht. Absichtlich nicht benutzt: in 7 der 33 DNGs des Bestands mit diesen Opcodes (CHDK
    ''' PowerShot A3100, A720, SX130, SX260, alle drei LG) widerspricht BayerPhase dem Farbmuster, das
    ''' CFAPattern nennt und LibRaw liest; die schraegen Gruen-Nachbarn im Abstand 1 nach BayerPhase
    ''' haetten dort Rot und Blau ins Gruen gemischt.
    '''
    ''' WAS HIER NICHT angewandt wird, und dann bleibt die Datei, wie LibRaw sie liest: lineare DNGs
    ''' und alles ohne 2x2-Farbfilter (kommt im Bestand mit diesen Opcodes nicht vor), eine
    ''' Konstante bei einer Datei mit LinearizationTable (LibRaw liefert dann womoeglich schon
    ''' linearisierte Werte, die Konstante gilt aber fuer die gespeicherten), jeder Fehlpixel-Opcode
    ''' HINTER einem anderen Opcode der Liste (der haette die Werte oder die Lage schon veraendert,
    ''' und den wenden wir nicht an), und eine Konstante, die mehr als <see cref="MaximumShare"/> der
    ''' Bildpunkte trifft: das ist dann Bildinhalt (zugelaufene Schatten), keine Liste von
    ''' Defekten.</summary>
    Public NotInheritable Class DngBadPixelService

        Private Sub New()
        End Sub

        ''' <summary>Was OpcodeList1 an defekten Bildpunkten nennt, in Koordinaten der gespeicherten
        ''' Rohdaten.</summary>
        Public NotInheritable Class BadPixelSet
            ''' <summary>Die Konstanten aller FixBadPixelsConstant.</summary>
            Public Constants As New List(Of Integer)()
            ''' <summary>Die Punkte aller FixBadPixelsList, je Eintrag Zeile und Spalte.</summary>
            Public Points As New List(Of (Row As Integer, Col As Integer))()
            ''' <summary>Die Rechtecke aller FixBadPixelsList; unten und rechts ausschliesslich.</summary>
            Public Rects As New List(Of (Top As Integer, Left As Integer, Bottom As Integer, Right As Integer))()
            ''' <summary>Breite und Hoehe der gespeicherten Rohdaten laut Datei.</summary>
            Public Width, Height As Integer

            Public ReadOnly Property HasAnything As Boolean
                Get
                    Return Constants.Count > 0 OrElse Points.Count > 0 OrElse Rects.Count > 0
                End Get
            End Property
        End Class

        ''' <summary>Hoechster Anteil der Bildpunkte, den eine Konstante treffen darf. Gemessen lag der
        ''' hoechste Anteil im Bestand bei 0,25 Prozent (PowerShot SX230 HS).</summary>
        Friend Const MaximumShare As Double = 0.02

        ''' <summary>Obergrenzen einer FixBadPixelsList beim Lesen (siehe Parse).</summary>
        Private Const MaxListPoints As Long = 1000000
        Private Const MaxListRects As Long = 100000

        Private Const TagOpcodeList1 As Integer = 51008
        Private Const TagImageWidth As Integer = 256
        Private Const TagImageLength As Integer = 257
        Private Const TagSamplesPerPixel As Integer = 277
        Private Const TagCfaRepeatPatternDim As Integer = 33421
        Private Const TagLinearizationTable As Integer = 50712
        Private Const OpcodeFixBadPixelsConstant As Integer = 4
        Private Const OpcodeFixBadPixelsList As Integer = 5

        ''' <summary>Die defekten Bildpunkte aus OpcodeList1 der Rohdaten-IFD, oder Nothing, wenn die
        ''' Datei keine nennt oder etwas nicht so ist, wie die Regel oben verlangt.</summary>
        Public Shared Function Read(path As String) As BadPixelSet
            If String.IsNullOrEmpty(path) OrElse Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Try
                Using stream = New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                    Dim reader As New DngGainMapService.TiffReader(stream)
                    If Not reader.ReadHeader() Then Return Nothing
                    ' FindRawIfd verlangt ein Farbfiltermuster: lineare DNGs fallen hier heraus.
                    Dim raw = reader.FindRawIfd()
                    If raw Is Nothing Then Return Nothing
                    Dim listEntry As DngGainMapService.TiffEntry = Nothing
                    If Not raw.TryGetValue(TagOpcodeList1, listEntry) Then Return Nothing

                    Dim entry As DngGainMapService.TiffEntry = Nothing
                    If raw.TryGetValue(TagSamplesPerPixel, entry) AndAlso reader.ReadNumbers(entry)(0) <> 1 Then Return Nothing
                    If Not raw.TryGetValue(TagCfaRepeatPatternDim, entry) Then Return Nothing
                    Dim dims = reader.ReadNumbers(entry)
                    If dims.Length <> 2 OrElse dims(0) <> 2 OrElse dims(1) <> 2 Then Return Nothing

                    Dim result = Parse(reader.ReadBytes(listEntry), Not raw.ContainsKey(TagLinearizationTable))
                    If result Is Nothing OrElse Not result.HasAnything Then Return Nothing
                    result.Width = CInt(reader.ReadNumbers(raw(TagImageWidth))(0))
                    result.Height = CInt(reader.ReadNumbers(raw(TagImageLength))(0))
                    Return result
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("DngBadPixels.Read", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Fehlpixel-Opcodes einer OpcodeList1. Ein Opcode, den diese Klasse nicht
        ''' anwendet (optional oder nicht), wird uebersprungen; alle Fehlpixel-Opcodes HINTER ihm
        ''' fallen dann ebenfalls weg, weil sie auf Werten arbeiten wuerden, die er schon veraendert
        ''' haette. Ein Opcode, dessen Laenge nicht passt, beendet das Lesen.</summary>
        ''' <param name="allowConstant">False bei einer Datei mit LinearizationTable.</param>
        Friend Shared Function Parse(data As Byte(), allowConstant As Boolean) As BadPixelSet
            Dim result As New BadPixelSet()
            If data Is Nothing OrElse data.Length < 4 Then Return result
            Dim count = ReadU32(data, 0)
            Dim position = 4
            For i = 1 To CInt(Math.Min(count, 1000L))
                If position + 16 > data.Length Then Exit For
                Dim id = ReadU32(data, position)
                Dim size = ReadU32(data, position + 12)
                Dim start = position + 16
                If start + size > data.Length Then Exit For
                Select Case id
                    Case OpcodeFixBadPixelsConstant
                        ' Konstante, BayerPhase (siehe oben, wird nicht gebraucht).
                        If size < 8 Then Exit For
                        If allowConstant Then
                            Dim constant = ReadU32(data, start)
                            If constant <= 65535 Then result.Constants.Add(CInt(constant))
                        End If
                    Case OpcodeFixBadPixelsList
                        ' BayerPhase, Zahl der Punkte, Zahl der Rechtecke, dann die Punkte (je 8 Bytes)
                        ' und die Rechtecke (je 16 Bytes).
                        If size < 12 Then Exit For
                        Dim points = ReadU32(data, start + 4)
                        Dim rects = ReadU32(data, start + 8)
                        If 12 + points * 8 + rects * 16 > size Then Exit For
                        ' Echte Listen tragen einige tausend Punkte (die groesste gemessene, eine
                        ' Drohne, 2169). Eine Liste ueber diesen Grenzen ist kaputt oder boeswillig
                        ' und wird verworfen, bevor fuer jeden Eintrag Speicher angelegt wird.
                        If points > MaxListPoints OrElse rects > MaxListRects Then Exit For
                        Dim p = start + 12
                        For k = 0L To points - 1
                            result.Points.Add((ClampToInt(ReadU32(data, p)), ClampToInt(ReadU32(data, p + 4))))
                            p += 8
                        Next
                        For k = 0L To rects - 1
                            result.Rects.Add((ClampToInt(ReadU32(data, p)), ClampToInt(ReadU32(data, p + 4)),
                                              ClampToInt(ReadU32(data, p + 8)), ClampToInt(ReadU32(data, p + 12))))
                            p += 16
                        Next
                    Case Else
                        Return result
                End Select
                position = start + CInt(size)
            Next
            Return result
        End Function

        ''' <summary>Ersetzt die defekten Bildpunkte im Rohpuffer (16 Bit je Sensel, Zeilenabstand
        ''' <paramref name="pitchBytes"/>). Liefert die Zahl der ersetzten Punkte; 0, wenn nichts zu
        ''' tun ist oder die Masse nicht zum Puffer passen; -1, wenn eine Konstante, die Liste oder
        ''' die Rechtecke mehr als <see cref="MaximumShare"/> der Punkte treffen (dann bleibt alles,
        ''' wie es war).</summary>
        Friend Shared Function ApplyToRaw(badPixels As BadPixelSet, rawImage As IntPtr, rawWidth As Integer,
                                          rawHeight As Integer, pitchBytes As Integer) As Integer
            If badPixels Is Nothing OrElse Not badPixels.HasAnything OrElse rawImage = IntPtr.Zero Then Return 0
            If rawWidth <= 0 OrElse rawHeight <= 0 OrElse pitchBytes < rawWidth * 2 Then Return 0
            If badPixels.Width <> rawWidth OrElse badPixels.Height <> rawHeight Then Return 0

            Dim total = CLng(rawWidth) * rawHeight
            Dim mask(CInt((total + 63) \ 64) - 1) As ULong
            Dim bad As New List(Of Long)()
            Dim Mark = Sub(y As Integer, x As Integer)
                           Dim index = CLng(y) * rawWidth + x
                           Dim bit = 1UL << CInt(index And 63)
                           If (mask(CInt(index >> 6)) And bit) <> 0UL Then Return
                           mask(CInt(index >> 6)) = mask(CInt(index >> 6)) Or bit
                           bad.Add(index)
                       End Sub

            If badPixels.Constants.Count > 0 Then
                Dim limit = CLng(total * MaximumShare)
                Dim row(rawWidth - 1) As Short
                For y = 0 To rawHeight - 1
                    Marshal.Copy(IntPtr.Add(rawImage, y * pitchBytes), row, 0, rawWidth)
                    For Each constant In badPixels.Constants
                        Dim value = CShort(If(constant >= 32768, constant - 65536, constant))
                        ' Array.IndexOf laeuft fuer einfache Typen vektorisiert.
                        Dim x = Array.IndexOf(row, value, 0)
                        While x >= 0
                            Mark(y, x)
                            x = If(x + 1 < rawWidth, Array.IndexOf(row, value, x + 1), -1)
                        End While
                    Next
                    If bad.Count > limit Then Return -1
                Next
            End If
            ' Dieselbe Grenze fuer Liste und Rechtecke: eine kaputte oder boeswillige DNG mit einem
            ' riesigen Rechteck legte sonst je Punkt einen Eintrag an, bei 50 Megapixeln Hunderte
            ' Megabyte, bevor ueberhaupt ersetzt wird. Abgebrochen wird vor jeder Aenderung am Puffer.
            ' Mindestens 4096 Punkte: bei einem sehr kleinen Mosaik waeren zwei Prozent nur eine
            ' Handvoll, und eine gewoehnliche Liste wuerde verworfen.
            Dim markLimit = Math.Max(CLng(total * MaximumShare), 4096L)
            For Each point In badPixels.Points
                If point.Row >= 0 AndAlso point.Row < rawHeight AndAlso point.Col >= 0 AndAlso point.Col < rawWidth Then Mark(point.Row, point.Col)
                If bad.Count > markLimit Then Return -1
            Next
            For Each rect In badPixels.Rects
                For y = Math.Max(0, rect.Top) To Math.Min(rawHeight, rect.Bottom) - 1
                    For x = Math.Max(0, rect.Left) To Math.Min(rawWidth, rect.Right) - 1
                        Mark(y, x)
                    Next
                    If bad.Count > markLimit Then Return -1
                Next
            Next
            If bad.Count = 0 Then Return 0

            ' Gute Nachbarn aendern sich nie, defekte zaehlen nie mit: die Reihenfolge ist gleich.
            Dim replaced = 0
            For Each index In bad
                Dim y = CInt(index \ rawWidth), x = CInt(index Mod rawWidth)
                For radius = 2 To 16 Step 2
                    Dim sum = 0L, n = 0
                    ' Der ganze Ring gleichfarbiger Punkte im Abstand radius (Schritt 2 im Mosaik),
                    ' nicht nur die acht Richtungen: bei Radius 2 sind das dieselben acht Punkte wie
                    ' vorher, ab Radius 4 kaemen sonst naehere gute Nachbarn wie (4,2) nicht zum Zug,
                    ' wenn ein ganzer Block defekt ist.
                    For dy = -radius To radius Step 2
                        Dim ny = y + dy
                        If ny < 0 OrElse ny >= rawHeight Then Continue For
                        For dx = -radius To radius Step 2
                            If Math.Max(Math.Abs(dx), Math.Abs(dy)) <> radius Then Continue For
                            Dim nx = x + dx
                            If nx < 0 OrElse nx >= rawWidth Then Continue For
                            Dim neighbour = CLng(ny) * rawWidth + nx
                            If (mask(CInt(neighbour >> 6)) And (1UL << CInt(neighbour And 63))) <> 0UL Then Continue For
                            sum += Marshal.ReadInt16(rawImage, ny * pitchBytes + nx * 2) And &HFFFF
                            n += 1
                        Next
                    Next
                    If n > 0 Then
                        Dim value = CInt((sum + n \ 2) \ n)
                        Marshal.WriteInt16(rawImage, y * pitchBytes + x * 2, CShort(If(value >= 32768, value - 65536, value)))
                        replaced += 1
                        Exit For
                    End If
                Next
            Next
            Return replaced
        End Function

        Private Shared Function ClampToInt(value As Long) As Integer
            Return CInt(Math.Min(value, Integer.MaxValue))
        End Function

        Private Shared Function ReadU32(data As Byte(), offset As Integer) As Long
            Return (CLng(data(offset)) << 24) Or (CLng(data(offset + 1)) << 16) Or (CLng(data(offset + 2)) << 8) Or CLng(data(offset + 3))
        End Function

    End Class

End Namespace
