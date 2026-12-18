Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>Der Herstellerteil (MakerNote) der Original-RAW, wie ihn ein DNG-Umwandler im Feld
    ''' DNGPrivateData (0xC634 in IFD0) mitnimmt. MetadataExtractor liefert das Feld nur roh.
    '''
    ''' <para>DER AUFBAU. "Adobe" und ein Nullbyte, dann Abschnitte aus Kennung (vier Zeichen), Laenge (vier
    ''' Bytes, immer big endian) und Inhalt, auf gerade Laenge aufgefuellt. Der Inhalt von "MakN" beginnt
    ''' mit der Byte-Reihenfolge der Original-RAW (II oder MM) und der Stelle, an der der Herstellerteil
    ''' dort stand (vier Bytes, big endian); danach folgt er unveraendert. Seine Verweise zaehlen je Marke
    ''' ab seinem eigenen Anfang oder ab dem Anfang der Original-RAW; im zweiten Fall wird die alte Stelle
    ''' abgezogen. Bei Fujifilm liegt in "RAF " das Verzeichnis des RAF-Kopfes.</para>
    '''
    ''' <para>FREMDE DATEN: jede Laenge und jeder Verweis wird gegen den Block geprueft. Was nicht passt, gilt
    ''' als nicht vorhanden; nach aussen kommt keine Ausnahme. Andere Umwandler schreiben den Block nicht
    ''' oder anders, dann gibt es keinen Leser (Nothing).</para></summary>
    Public NotInheritable Class DngMakerNoteReader

        ''' Mehr Eintraege hat kein Verzeichnis eines Herstellerteils; darueber ist es keines.
        Private Const MaxEntries As Integer = 1024
        ''' So tief reichen die Unterverzeichnisse, die hier gebraucht werden (Olympus: eines).
        Private Const MaxDepth As Integer = 3
        ''' Werte eines Feldes. Die gelesenen haben hoechstens einige tausend; ohne Grenze legte eine kaputte
        ''' Datei je Byte eines beliebig grossen Blocks acht an.
        Private Const MaxFieldValues As Long = 65536
        Private Const ExpectedBlockName As String = "Adobe" & vbNullChar

        Private ReadOnly _data As Byte()
        Private ReadOnly _bigEndian As Boolean
        ''' Worauf die Verweise zaehlen: Stelle im Block = Verweis + _base.
        Private ReadOnly _base As Long
        Private ReadOnly _entries As New Dictionary(Of Integer, (Kind As Integer, Count As Long, Position As Long))()
        Private ReadOnly _depth As Integer

        Private Sub New(data As Byte(), bigEndian As Boolean, base As Long, depth As Integer)
            _data = data
            _bigEndian = bigEndian
            _base = base
            _depth = depth
        End Sub

        ''' <summary>Der Herstellerteil aus dem Inhalt von DNGPrivateData, oder Nothing, wenn keiner darin
        ''' steht oder er nicht zu lesen ist.</summary>
        Public Shared Function TryRead(privateData As Byte()) As DngMakerNoteReader
            Try
                Dim block = FindSection(privateData, "MakN")
                If block Is Nothing OrElse block.Length < 8 Then Return Nothing
                Dim bigEndian As Boolean
                If Not TryReadByteOrder(block, 0, bigEndian) Then Return Nothing
                Dim originalOffset = UInt32At(block, 2, bigEndian:=True)
                Return OpenMakerNote(block, 6, bigEndian, originalOffset)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein Eintrag aus dem Verzeichnis des RAF-Kopfes, das der Umwandler im Abschnitt "RAF "
        ''' mitnimmt, oder Nothing. Der Abschnitt traegt die Byte-Reihenfolge, dann Teile mit je vier Bytes
        ''' Laenge davor; der erste ist der Kopf der Datei, der zweite das Verzeichnis: Anzahl, dann je
        ''' Eintrag Feld, Laenge und Daten.</summary>
        Public Shared Function ReadRafHeaderEntry(privateData As Byte(), wantedTag As Integer) As Byte()
            Try
                Dim block = FindSection(privateData, "RAF ")
                Dim bigEndian As Boolean
                If block Is Nothing OrElse Not TryReadByteOrder(block, 0, bigEndian) Then Return Nothing
                If block.Length < 6 Then Return Nothing
                Dim start = 2L + 4L + UInt32At(block, 2, bigEndian)
                If start + 8L > block.Length Then Return Nothing
                Dim [end] = Math.Min(block.LongLength, start + 4L + UInt32At(block, CInt(start), bigEndian))
                Dim position = start + 4L
                If position + 4L > [end] Then Return Nothing
                ' Das Verzeichnis selbst ist in jeder RAF big endian.
                Dim count = UInt32At(block, CInt(position), bigEndian:=True)
                position += 4L
                For index = 1L To Math.Min(count, 256L)
                    If position + 4L > [end] Then Return Nothing
                    Dim tag = UInt16At(block, CInt(position), bigEndian:=True)
                    Dim size = UInt16At(block, CInt(position) + 2, bigEndian:=True)
                    position += 4L
                    If position + size > [end] Then Return Nothing
                    If tag = wantedTag Then
                        Dim content(size - 1) As Byte
                        Array.Copy(block, position, content, 0L, size)
                        Return content
                    End If
                    position += size
                Next
                Return Nothing
            Catch
                Return Nothing
            End Try
        End Function

        Public Function Contains(tag As Integer) As Boolean
            Return _entries.ContainsKey(tag)
        End Function

        ''' <summary>Die ganzen Zahlen eines Feldes, Nothing, wenn es fehlt, anderes traegt, mehr als
        ''' <see cref="MaxFieldValues"/> nennt oder ueber den Block hinausreicht.</summary>
        Public Function Integers(tag As Integer) As Long()
            Dim entry As (Kind As Integer, Count As Long, Position As Long) = Nothing
            If Not _entries.TryGetValue(tag, entry) Then Return Nothing
            Dim size = UnitSize(entry.Kind)
            Select Case entry.Kind
                Case 1, 3, 4, 6, 7, 8, 9, 13
                Case Else : Return Nothing
            End Select
            If entry.Count <= 0L OrElse entry.Count > MaxFieldValues OrElse entry.Count * size > _data.Length Then Return Nothing
            Dim result(CInt(entry.Count) - 1) As Long
            For index = 0 To result.Length - 1
                Dim position = CInt(entry.Position) + index * size
                Select Case entry.Kind
                    Case 1, 7 : result(index) = _data(position)
                    Case 6 : result(index) = If(_data(position) > 127, CLng(_data(position)) - 256L, _data(position))
                    Case 3 : result(index) = UInt16At(_data, position, _bigEndian)
                    Case 8
                        Dim value = UInt16At(_data, position, _bigEndian)
                        result(index) = If(value > 32767, value - 65536, value)
                    Case 4, 13 : result(index) = UInt32At(_data, position, _bigEndian)
                    Case 9
                        Dim value = UInt32At(_data, position, _bigEndian)
                        result(index) = If(value > Integer.MaxValue, value - 4294967296L, value)
                End Select
            Next
            Return result
        End Function

        ''' <summary>Die erste Zahl eines Feldes, auch eines Bruchs, oder Nothing.</summary>
        Public Function Number(tag As Integer) As Double?
            Dim entry As (Kind As Integer, Count As Long, Position As Long) = Nothing
            If Not _entries.TryGetValue(tag, entry) Then Return Nothing
            If entry.Kind = 5 OrElse entry.Kind = 10 Then
                If entry.Count < 1L Then Return Nothing
                Dim numerator = UInt32At(_data, CInt(entry.Position), _bigEndian)
                Dim denominator = UInt32At(_data, CInt(entry.Position) + 4, _bigEndian)
                If entry.Kind = 10 Then
                    If numerator > Integer.MaxValue Then numerator -= 4294967296L
                    If denominator > Integer.MaxValue Then denominator -= 4294967296L
                End If
                If denominator = 0L Then Return Nothing
                Return numerator / CDbl(denominator)
            End If
            Dim values = Integers(tag)
            If values Is Nothing Then Return Nothing
            Return values(0)
        End Function

        ''' <summary>Das Unterverzeichnis unter einem Feld, oder Nothing. Das Feld traegt entweder den Verweis
        ''' darauf oder, bei aelteren Gehaeusen, das Verzeichnis selbst.</summary>
        Public Function SubDirectory(tag As Integer) As DngMakerNoteReader
            Dim entry As (Kind As Integer, Count As Long, Position As Long) = Nothing
            If _depth >= MaxDepth OrElse Not _entries.TryGetValue(tag, entry) Then Return Nothing
            Dim position = entry.Position
            If (entry.Kind = 4 OrElse entry.Kind = 13) AndAlso entry.Count = 1L Then
                position = UInt32At(_data, CInt(entry.Position), _bigEndian) + _base
            End If
            Dim result As New DngMakerNoteReader(_data, _bigEndian, _base, _depth + 1)
            Return If(result.ReadEntries(position), result, Nothing)
        End Function

        ''' <summary>Der Anfang des Verzeichnisses und der Bezug seiner Verweise, je Kopf des Herstellerteils.
        ''' Ohne bekannten Kopf beginnt das Verzeichnis sofort (Canon, Sony), und die Verweise zaehlen ab dem
        ''' Anfang der Original-RAW.</summary>
        Private Shared Function OpenMakerNote(block As Byte(), start As Integer, bigEndian As Boolean,
                                              originalOffset As Long) As DngMakerNoteReader
            Dim fromOriginal = start - originalOffset
            Dim directory = CLng(start)
            Dim base = fromOriginal
            Dim order = bigEndian
            If StartsWith(block, start, "FUJIFILM") Then
                ' Immer little endian, auch in der big endian geschriebenen RAF.
                order = False
                base = start
                If start + 12 > block.Length Then Return Nothing
                directory = start + UInt32At(block, start + 8, order)
            ElseIf StartsWith(block, start, "Nikon" & vbNullChar & ChrW(2)) Then
                ' Ein eigener TIFF-Kopf hinter zehn Bytes.
                base = start + 10
                If start + 18 > block.Length OrElse Not TryReadByteOrder(block, start + 10, order) Then Return Nothing
                directory = base + UInt32At(block, start + 14, order)
            ElseIf StartsWith(block, start, "OM SYSTEM" & vbNullChar) Then
                base = start
                If Not TryReadByteOrder(block, start + 12, order) Then Return Nothing
                directory = start + 16
            ElseIf StartsWith(block, start, "OLYMPUS" & vbNullChar) Then
                base = start
                If Not TryReadByteOrder(block, start + 8, order) Then Return Nothing
                directory = start + 12
            ElseIf StartsWith(block, start, "OLYMP" & vbNullChar) Then
                directory = start + 8
            ElseIf StartsWith(block, start, "PENTAX " & vbNullChar) Then
                base = start
                If Not TryReadByteOrder(block, start + 8, order) Then Return Nothing
                directory = start + 10
            ElseIf StartsWith(block, start, "AOC" & vbNullChar) Then
                ' Dahinter die Byte-Reihenfolge oder zwei Leerzeichen; dann gilt die der RAW.
                Dim own As Boolean
                If TryReadByteOrder(block, start + 4, own) Then order = own
                directory = start + 6
            ElseIf StartsWith(block, start, "SONY ") Then
                directory = start + 12
            End If
            Dim result As New DngMakerNoteReader(block, order, base, 0)
            Return If(result.ReadEntries(directory), result, Nothing)
        End Function

        ''' <summary>Liest das Verzeichnis. Ein Feld, dessen Daten nicht ganz im Block liegen, fehlt danach; ein
        ''' Verzeichnis, das selbst nicht hineinpasst, ist keines (False).</summary>
        Private Function ReadEntries(directory As Long) As Boolean
            If directory < 0L OrElse directory + 2L > _data.Length Then Return False
            Dim count = UInt16At(_data, CInt(directory), _bigEndian)
            If count = 0 OrElse count > MaxEntries OrElse directory + 2L + count * 12L > _data.Length Then Return False
            For index = 0 To count - 1
                Dim entry = CInt(directory) + 2 + index * 12
                Dim kind = UInt16At(_data, entry + 2, _bigEndian)
                Dim size = UnitSize(kind)
                If size = 0 Then Continue For
                Dim amount = UInt32At(_data, entry + 4, _bigEndian)
                Dim length = amount * size
                Dim position = If(length <= 4L, entry + 8L, UInt32At(_data, entry + 8, _bigEndian) + _base)
                If amount = 0L OrElse position < 0L OrElse position + length > _data.Length Then Continue For
                _entries(UInt16At(_data, entry, _bigEndian)) = (kind, amount, position)
            Next
            Return True
        End Function

        ''' <summary>Der Inhalt eines Abschnitts von DNGPrivateData, oder Nothing.</summary>
        Private Shared Function FindSection(privateData As Byte(), name As String) As Byte()
            If privateData Is Nothing OrElse Not StartsWith(privateData, 0, ExpectedBlockName) Then Return Nothing
            Dim position = CLng(ExpectedBlockName.Length)
            While position + 8L <= privateData.Length
                Dim length = UInt32At(privateData, CInt(position) + 4, bigEndian:=True)
                Dim content = position + 8L
                If content + length > privateData.Length Then Return Nothing
                If StartsWith(privateData, CInt(position), name) Then
                    Dim result(CInt(length) - 1) As Byte
                    Array.Copy(privateData, content, result, 0L, length)
                    Return result
                End If
                position = content + length + (length And 1L)
            End While
            Return Nothing
        End Function

        Private Shared Function UnitSize(kind As Integer) As Integer
            Select Case kind
                Case 1, 2, 6, 7 : Return 1
                Case 3, 8 : Return 2
                Case 4, 9, 11, 13 : Return 4
                Case 5, 10, 12 : Return 8
                Case Else : Return 0
            End Select
        End Function

        Private Shared Function StartsWith(data As Byte(), start As Integer, text As String) As Boolean
            If start + text.Length > data.Length Then Return False
            For index = 0 To text.Length - 1
                If data(start + index) <> AscW(text(index)) Then Return False
            Next
            Return True
        End Function

        Private Shared Function TryReadByteOrder(data As Byte(), position As Integer, ByRef bigEndian As Boolean) As Boolean
            If StartsWith(data, position, "MM") Then
                bigEndian = True
                Return True
            End If
            If Not StartsWith(data, position, "II") Then Return False
            bigEndian = False
            Return True
        End Function

        Private Shared Function UInt16At(data As Byte(), position As Integer, bigEndian As Boolean) As Integer
            Return If(bigEndian, (CInt(data(position)) << 8) Or data(position + 1),
                                 (CInt(data(position + 1)) << 8) Or data(position))
        End Function

        Private Shared Function UInt32At(data As Byte(), position As Integer, bigEndian As Boolean) As Long
            Dim first = CLng(UInt16At(data, position, bigEndian))
            Dim second = CLng(UInt16At(data, position + 2, bigEndian))
            Return If(bigEndian, (first << 16) Or second, (second << 16) Or first)
        End Function

    End Class

End Namespace
