Imports System
Imports System.Buffers.Binary
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Text
Imports Microsoft.Win32.SafeHandles

Namespace Services

    ''' <summary>Eine Affinity-Datei ist nicht sicher lesbar. <see cref="Reason"/> sagt, warum; der
    ''' Aufrufer bleibt dann bei der eingebetteten Vorschau. Nie wird halb Gelesenes weitergereicht.</summary>
    Public NotInheritable Class AffinityFormatException
        Inherits Exception

        Public Enum FailureReason
            ''' <summary>Pruefsumme, Laenge oder Aufbau stimmen nicht.</summary>
            Damaged
            ''' <summary>Eine Formatfassung oder ein Aufbau, den der Leser nicht kennt.</summary>
            UnknownVersion
            ''' <summary>Eine der Grenzen fuer Groesse, Anzahl oder Verschachtelung.</summary>
            TooLarge
        End Enum

        Public ReadOnly Property Reason As FailureReason

        Public Sub New(reason As FailureReason, message As String)
            MyBase.New(message)
            Me.Reason = reason
        End Sub
    End Class

    ''' <summary>
    ''' Der Behaelter einer Affinity-Datei: Kopf, Verzeichnisse, gepackte Eintraege. NUR LESEND.
    ''' Kopf und Vorschau beschreibt <see cref="AffinityPreviewService"/>; hier geht es um den Rest.
    '''
    ''' VERZEICHNISSE BILDEN EINE KETTE, eines je Speicherstand, das juengste zuerst. Jedes nennt die
    ''' Lage des vorigen. Je Nummer gilt der juengste Satz; der Name steht nur im Satz, der den
    ''' Eintrag angelegt hat.
    '''
    ''' Ein Verzeichnis: Kennung (4), Lage des vorigen (8), Zeitpunkt (8), 24 Byte, Zahl der Saetze
    ''' (4), 11 Byte, dann die Saetze: Nummer (4), Art (1; 0 neu mit Namen, 1 geaendert, 2 geloescht).
    ''' Art 0 und 1: Lage (8), Laenge entpackt (8), Laenge gepackt (8), CRC32 (4), Packung (1), dann
    ''' je nach Kennung 0, 4, 4 oder 8 Byte, bei Art 0 der Name (Laenge 2, UTF-8).
    '''
    ''' PACKUNG, unteres Bitpaar: 0 roh, 1 zlib, 2 Zstandard. Darueber, was danach zurueckzunehmen
    ''' ist: 0x40 Differenz je Byte, 0x80 je 16-Bit-Wert, 0xA0 je Byte und dann hohe und tiefe Bytes
    ''' getrennt. "#FAT" und "#FT2" zaehlen die Packung noch 0 bis 4.
    '''
    ''' JEDE ZAHL AUS DER DATEI IST UNGEPRUEFT: Lagen und Laengen gehen ohne Vorzeichen gegen die
    ''' Dateilaenge, entpackt wird in ein Feld der genannten Groesse und keinen Schritt weiter, und
    ''' jeder Eintrag muss seine Pruefsumme treffen. Das Lesen ist von mehreren Faeden aus erlaubt.
    ''' </summary>
    Public NotInheritable Class AffinityContainer
        Implements IDisposable

        Private Const FileSignature As UInteger = &H414BFF00UI
        Private Const EntryTag As UInteger = &H6C694623UI
        Private Const MinVersion As Integer = 9
        Private Const MaxVersion As Integer = 12

        ''' <summary>Gesehen sind bis zu 14 Staende in einer Datei.</summary>
        Private Const MaxDirectories As Integer = 4096
        ''' <summary>Gesehen sind bis zu 6000 Eintraege.</summary>
        Private Const MaxEntries As Integer = 4_000_000
        Private Const DirectoryHeadSize As Integer = 59

        ''' <summary>Groesse eines entpackten Eintrags. Kacheln haben 64 KB, der Dokumentbaum der
        ''' groessten gesehenen Datei 0,8 MB, eingesetzte Originale bis rund 20 MB.</summary>
        Friend Const MaxEntryBytes As Integer = 512 * 1024 * 1024

        Private Structure EntryRecord
            Public Offset As ULong
            Public Size As ULong
            Public PackedSize As ULong
            Public Checksum As UInteger
            Public Packing As Byte
        End Structure

        Private ReadOnly _handle As SafeFileHandle
        Private ReadOnly _memory As Byte()
        Private ReadOnly _length As Long
        Private ReadOnly _entries As New Dictionary(Of String, EntryRecord)(StringComparer.Ordinal)
        ''' <summary>Gelesene Saetze ueber alle Verzeichnisse. Sie duerfen sich in der Datei ueberdecken; ohne
        ''' Summe laese eine kleine Datei dieselben Millionen Saetze einige tausend Mal.</summary>
        Private _recordCount As Long

        Public ReadOnly Property Version As Integer

        Public Sub New(filePath As String)
            _handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete,
                                      FileOptions.RandomAccess)
            Try
                _length = RandomAccess.GetLength(_handle)
                Version = ReadHeader()
            Catch
                _handle.Dispose()
                Throw
            End Try
        End Sub

        ''' <summary>Ein Dokument, das in einem anderen eingebettet liegt.</summary>
        Public Sub New(content As Byte())
            _memory = If(content, Array.Empty(Of Byte)())
            _length = _memory.Length
            Version = ReadHeader()
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            _handle?.Dispose()
        End Sub

        Public Function Contains(name As String) As Boolean
            Return Not String.IsNullOrEmpty(name) AndAlso _entries.ContainsKey(name)
        End Function

        Friend Shared Function Damaged(message As String) As AffinityFormatException
            Return New AffinityFormatException(AffinityFormatException.FailureReason.Damaged, message)
        End Function

        Friend Shared Function TooLarge(message As String) As AffinityFormatException
            Return New AffinityFormatException(AffinityFormatException.FailureReason.TooLarge, message)
        End Function

        ''' <summary>Der entpackte Inhalt eines Eintrags.</summary>
        Public Function Read(name As String, Optional maxBytes As Integer = MaxEntryBytes) As Byte()
            Dim entry As EntryRecord = Nothing
            If name Is Nothing OrElse Not _entries.TryGetValue(name, entry) Then Throw Damaged("entry missing")
            If entry.Size > CULng(maxBytes) Then Throw TooLarge("entry size")
            Dim method = entry.Packing And 3
            Dim stored = If(method = 0, entry.Size, entry.PackedSize)
            ' Erst gegen das Dateiende, dann anlegen.
            If stored > CULng(MaxEntryBytes) Then Throw TooLarge("packed entry size")
            Dim tag(3) As Byte
            ReadAt(entry.Offset, tag)
            If BinaryPrimitives.ReadUInt32LittleEndian(tag) <> EntryTag Then Throw Damaged("entry without tag")
            EnsureRange(entry.Offset + 4UL, stored)
            Dim packed(CInt(stored) - 1) As Byte
            ReadAt(entry.Offset + 4UL, packed)

            Dim content As Byte()
            Select Case method
                Case 0
                    content = packed
                Case 1
                    content = InflateExactly(packed, CInt(entry.Size))
                Case 2
                    content = UnpackZstandard(packed, CInt(entry.Size))
                Case Else
                    Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "packing method")
            End Select
            UndoDifferences(content, entry.Packing)
            Dim checksum As New Crc32Accumulator()
            checksum.Append(content, 0, content.Length)
            If checksum.Value <> entry.Checksum Then Throw Damaged("checksum")
            Return content
        End Function

        ''' <summary>DIE EINE STELLE, an der Zstandard entpackt wird. Bringt .NET das Verfahren einmal
        ''' selbst mit, wird nur sie ersetzt, und das Paket faellt weg. Entpackt wird in ein Feld der
        ''' erwarteten Groesse; traegt der Strom mehr oder weniger, ist die Datei beschaedigt.</summary>
        Private Shared Function UnpackZstandard(packed As Byte(), size As Integer) As Byte()
            Dim content(size - 1) As Byte
            Dim written As Integer
            Try
                Using decompressor As New ZstdSharp.Decompressor()
                    written = decompressor.Unwrap(packed, 0, packed.Length, content, 0, content.Length)
                End Using
            Catch ex As ZstdSharp.ZstdException
                Throw Damaged("zstandard")
            End Try
            If written <> size Then Throw Damaged("unpacked size")
            Return content
        End Function

        Private Shared Function InflateExactly(packed As Byte(), size As Integer) As Byte()
            Dim content(size - 1) As Byte
            Try
                Using source As New MemoryStream(packed, writable:=False), inflater As New ZLibStream(source, CompressionMode.Decompress)
                    If inflater.ReadAtLeast(content, size, throwOnEndOfStream:=False) <> size Then Throw Damaged("unpacked size")
                    ' Mehr als genannt: nicht weiterlesen, sondern ablehnen.
                    If inflater.ReadByte() >= 0 Then Throw Damaged("unpacked size")
                End Using
            Catch ex As InvalidDataException
                Throw Damaged("zlib")
            End Try
            Return content
        End Function

        ''' <summary>Nimmt die Differenzen an Ort und Stelle zurueck. Die Summen laufen ueber, das ist
        ''' Absicht; gerechnet wird deshalb in Integer und mit einer Maske zurueckgeschnitten.</summary>
        Private Shared Sub UndoDifferences(data As Byte(), packing As Byte)
            Select Case packing And &HE0
                Case &H0, &H20
                    Return
                Case &H40, &H60
                    AccumulateBytes(data)
                Case &H80
                    Dim sum = 0
                    For i = 0 To data.Length - 2 Step 2
                        sum = (sum + CInt(data(i)) + (CInt(data(i + 1)) << 8)) And &HFFFF
                        data(i) = CByte(sum And &HFF)
                        data(i + 1) = CByte(sum >> 8)
                    Next
                Case &HA0
                    AccumulateBytes(data)
                    ' Die Trennung in hohe und tiefe Bytes ist nur an ganzen Kacheln belegt.
                    If data.Length <> &H10000 Then Return
                    Dim separated = CType(data.Clone(), Byte())
                    For i = 0 To &H7FFF
                        data(i * 2) = separated(&H8000 + i)
                        data(i * 2 + 1) = separated(i)
                    Next
                Case Else
                    Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "packing filter")
            End Select
        End Sub

        Private Shared Sub AccumulateBytes(data As Byte())
            Dim sum = 0
            For i = 0 To data.Length - 1
                sum = (sum + data(i)) And &HFF
                data(i) = CByte(sum)
            Next
        End Sub

        Private Function ReadHeader() As Integer
            Dim head(23) As Byte
            ReadAt(0UL, head)
            If BinaryPrimitives.ReadUInt32LittleEndian(head) <> FileSignature Then Throw Damaged("signature")
            Dim fileVersion = CInt(BitConverter.ToUInt16(head, 4))
            If fileVersion < MinVersion OrElse fileVersion > MaxVersion Then
                Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "file version")
            End If
            ReadDirectories(BitConverter.ToUInt64(head, 16))
            Return fileVersion
        End Function

        ''' <summary>Geht die Kette der Verzeichnisse ab. Was der juengste Stand geloescht hat, bleibt
        ''' geloescht, auch wenn ein aelterer es noch nennt.</summary>
        Private Sub ReadDirectories(firstOffset As ULong)
            Dim records As New Dictionary(Of UInteger, EntryRecord?)()
            Dim names As New Dictionary(Of UInteger, String)()
            Dim seen As New HashSet(Of ULong)()
            Dim offset = firstOffset
            Do
                If Not seen.Add(offset) OrElse seen.Count > MaxDirectories Then Throw Damaged("directory chain")
                offset = ReadDirectory(offset, records, names)
            Loop While offset <> 0UL
            For Each pair In records
                Dim name As String = Nothing
                If pair.Value.HasValue AndAlso names.TryGetValue(pair.Key, name) Then _entries(name) = pair.Value.Value
            Next
        End Sub

        ''' <summary>Ein Verzeichnis; zurueck kommt die Lage des vorigen Stands, 0 am Ende.</summary>
        Private Function ReadDirectory(offset As ULong, records As Dictionary(Of UInteger, EntryRecord?),
                                       names As Dictionary(Of UInteger, String)) As ULong
            Dim head(DirectoryHeadSize - 1) As Byte
            ReadAt(offset, head)
            Dim level As Integer
            Select Case Encoding.ASCII.GetString(head, 0, 4)
                Case "#FAT" : level = 1
                Case "#FT2" : level = 2
                Case "#FT3" : level = 3
                Case "#FT4" : level = 4
                Case Else : Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "directory tag")
            End Select
            Dim previous = BitConverter.ToUInt64(head, 4)
            Dim count = BitConverter.ToUInt32(head, 44)
            _recordCount += count
            If _recordCount > MaxEntries Then Throw TooLarge("entry count")
            Dim position = offset + CULng(DirectoryHeadSize)
            Dim tail = If(level = 1, 0, If(level = 4, 8, 4))

            ' In Stuecken gelesen: wie lang das Verzeichnis ist, steht nirgends.
            Dim reader As New ForwardReader(Me, position)
            For i = 1 To CInt(count)
                Dim id = reader.ReadUInt32()
                Dim kind = reader.ReadByte()
                Dim record As EntryRecord? = Nothing
                Select Case kind
                    Case 0, 1
                        Dim entry As EntryRecord
                        entry.Offset = reader.ReadUInt64()
                        entry.Size = reader.ReadUInt64()
                        entry.PackedSize = reader.ReadUInt64()
                        entry.Checksum = reader.ReadUInt32()
                        entry.Packing = reader.ReadByte()
                        reader.Skip(tail)
                        If level <= 2 Then entry.Packing = OldPacking(entry.Packing)
                        record = entry
                        If kind = 0 Then
                            Dim name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()))
                            If Not names.ContainsKey(id) Then names(id) = name
                        End If
                    Case 2
                    Case Else
                        Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "directory record")
                End Select
                If Not records.ContainsKey(id) Then records(id) = record
                If records.Count > MaxEntries Then Throw TooLarge("entry count")
            Next
            Return previous
        End Function

        Private Shared Function OldPacking(value As Byte) As Byte
            Select Case value
                Case 0 : Return 0
                Case 1 : Return &H1
                Case 2 : Return &H41
                Case 3 : Return &H81
                Case 4 : Return &HC1
                Case Else : Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "packing")
            End Select
        End Function

        Private Sub EnsureRange(offset As ULong, count As ULong)
            Dim length = CULng(_length)
            If offset > length OrElse length - offset < count Then Throw Damaged("range")
        End Sub

        Private Sub ReadAt(offset As ULong, buffer As Byte())
            EnsureRange(offset, CULng(buffer.Length))
            If _memory IsNot Nothing Then
                Array.Copy(_memory, CLng(offset), buffer, 0L, CLng(buffer.Length))
                Return
            End If
            Dim done = 0
            While done < buffer.Length
                Dim read = RandomAccess.Read(_handle, buffer.AsSpan(done), CLng(offset) + done)
                If read <= 0 Then Throw Damaged("file ended")
                done += read
            End While
        End Sub

        ''' <summary>Liest ein Verzeichnis der Reihe nach, in Stuecken zu 64 KB.</summary>
        Private NotInheritable Class ForwardReader
            Private ReadOnly _owner As AffinityContainer
            Private _next As ULong
            Private _buffer As Byte() = Array.Empty(Of Byte)()
            Private _position As Integer

            Public Sub New(owner As AffinityContainer, start As ULong)
                _owner = owner
                _next = start
            End Sub

            Public Function ReadBytes(count As Integer) As Byte()
                Dim result(count - 1) As Byte
                Dim done = 0
                While done < count
                    If _position = _buffer.Length Then Fill()
                    Dim part = Math.Min(count - done, _buffer.Length - _position)
                    Array.Copy(_buffer, _position, result, done, part)
                    _position += part
                    done += part
                End While
                Return result
            End Function

            Private Sub Fill()
                Dim length = CULng(_owner._length)
                If _next >= length Then Throw Damaged("directory ended")
                Dim size = CInt(Math.Min(65536UL, length - _next))
                ReDim _buffer(size - 1)
                _owner.ReadAt(_next, _buffer)
                _next += CULng(size)
                _position = 0
            End Sub

            Public Sub Skip(count As Integer)
                If count > 0 Then ReadBytes(count)
            End Sub

            Public Function ReadByte() As Byte
                Return ReadBytes(1)(0)
            End Function

            Public Function ReadUInt16() As Integer
                Return BitConverter.ToUInt16(ReadBytes(2), 0)
            End Function

            Public Function ReadUInt32() As UInteger
                Return BitConverter.ToUInt32(ReadBytes(4), 0)
            End Function

            Public Function ReadUInt64() As ULong
                Return BitConverter.ToUInt64(ReadBytes(8), 0)
            End Function
        End Class

    End Class

End Namespace
