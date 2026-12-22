Imports System
Imports System.IO

Namespace Services

    ''' <summary>Verlustfreies JPEG (ITU T.81, SOF3) mit drei Werten zu 16 Bit je Punkt, wie es DNG als
    ''' Compression 7 fuer Rohdaten vorsieht. Nur schreibend; gelesen werden die Dateien von LibRaw.
    '''
    ''' VORHERSAGE 1 (der Wert links daneben), obwohl die Vorhersage 7 an entwickelten Aufnahmen rund ein
    ''' Prozent spart: manche Leser verstehen nur sie.
    '''
    ''' DIE TABELLEN: je Kanal eine eigene Huffman-Tabelle aus den Haeufigkeiten der Kachel, hoechstens
    ''' 16 Bit lang, nach dem Verfahren aus Anhang K.2 der Norm.</summary>
    Friend NotInheritable Class LosslessJpegEncoder

        Private Sub New()
        End Sub

        Private Const Components As Integer = 3
        ''' <summary>Die Klassen der Unterschiede: 0 bis 16 Bit.</summary>
        Private Const Categories As Integer = 17
        Private Const MaxCodeLength As Integer = 16

        ''' <summary>Packt <paramref name="samples"/> (Rot, Gruen, Blau je Punkt, zeilenweise).</summary>
        Public Shared Function Encode(samples As UShort(), width As Integer, height As Integer) As Byte()
            Dim rowValues = width * Components
            If samples Is Nothing OrElse width <= 0 OrElse height <= 0 OrElse width > 65535 OrElse height > 65535 OrElse
               samples.Length <> rowValues * height Then Throw New ArgumentException("Masse und Werte passen nicht zusammen")

            ' Die Unterschiede zuerst: ihre Haeufigkeit bestimmt die Tabellen.
            Dim differences(samples.Length - 1) As Integer
            Dim frequencies(Components - 1)() As Long
            For c = 0 To Components - 1
                frequencies(c) = New Long(Categories - 1) {}
            Next
            Dim position = 0
            For y = 0 To height - 1
                For x = 0 To width - 1
                    For c = 0 To Components - 1
                        Dim predicted As Integer
                        If x > 0 Then
                            predicted = samples(position - Components)
                        ElseIf y > 0 Then
                            predicted = samples(position - rowValues)
                        Else
                            predicted = 32768
                        End If
                        ' Modulo 65536 in den Bereich -32767 bis 32768.
                        Dim difference = CInt(samples(position)) - predicted
                        If difference > 32768 Then
                            difference -= 65536
                        ElseIf difference < -32767 Then
                            difference += 65536
                        End If
                        differences(position) = difference
                        frequencies(c)(CategoryOf(difference)) += 1
                        position += 1
                    Next
                Next
            Next

            Using output As New MemoryStream(samples.Length + 1024)
                WriteMarker(output, &HD8)
                Dim codes(Components - 1)() As Integer
                Dim lengths(Components - 1)() As Integer
                For c = 0 To Components - 1
                    lengths(c) = CodeLengths(frequencies(c))
                    codes(c) = WriteTable(output, c, frequencies(c), lengths(c))
                Next
                ' SOF3: 16 Bit, Hoehe, Breite, drei Kanaele ohne Unterabtastung.
                WriteMarker(output, &HC3)
                WriteWord(output, 8 + Components * 3)
                output.WriteByte(16)
                WriteWord(output, height)
                WriteWord(output, width)
                output.WriteByte(Components)
                For c = 0 To Components - 1
                    output.WriteByte(CByte(c))
                    output.WriteByte(&H11)
                    output.WriteByte(0)
                Next
                ' SOS: je Kanal seine Tabelle, Vorhersage 1, keine Verschiebung.
                WriteMarker(output, &HDA)
                WriteWord(output, 6 + Components * 2)
                output.WriteByte(Components)
                For c = 0 To Components - 1
                    output.WriteByte(CByte(c))
                    output.WriteByte(CByte(c << 4))
                Next
                output.WriteByte(1)
                output.WriteByte(0)
                output.WriteByte(0)

                Dim pending As ULong = 0UL
                Dim pendingBits = 0
                Dim component = 0
                For Each difference In differences
                    Dim category = CategoryOf(difference)
                    pending = (pending << lengths(component)(category)) Or CULng(codes(component)(category))
                    pendingBits += lengths(component)(category)
                    ' Die Klasse 16 steht fuer genau einen Unterschied (32768) und traegt keine Bits.
                    If category > 0 AndAlso category < 16 Then
                        Dim extra = If(difference > 0, difference, difference + (1 << category) - 1)
                        pending = (pending << category) Or CULng(extra)
                        pendingBits += category
                    End If
                    While pendingBits >= 8
                        pendingBits -= 8
                        WriteStuffed(output, CByte((pending >> pendingBits) And &HFFUL))
                    End While
                    pending = pending And ((1UL << pendingBits) - 1UL)
                    component += 1
                    If component = Components Then component = 0
                Next
                ' Das letzte Byte wird mit Einsen aufgefuellt.
                If pendingBits > 0 Then
                    Dim fill = 8 - pendingBits
                    WriteStuffed(output, CByte(((pending << fill) Or ((1UL << fill) - 1UL)) And &HFFUL))
                End If
                WriteMarker(output, &HD9)
                Return output.ToArray()
            End Using
        End Function

        ''' <summary>Wie viele Bits der Betrag des Unterschieds braucht.</summary>
        Private Shared Function CategoryOf(difference As Integer) As Integer
            Return 32 - Numerics.BitOperations.LeadingZeroCount(CUInt(Math.Abs(difference)))
        End Function

        ''' <summary>Die Laenge des Codes je Klasse, 0 fuer eine, die nicht vorkommt. Eine gedachte
        ''' Klasse mit der Haeufigkeit 1 haelt den Code aus lauter Einsen frei, den die Norm verbietet.</summary>
        Private Shared Function CodeLengths(frequencies As Long()) As Integer()
            Dim weight(Categories) As Long
            Array.Copy(frequencies, weight, Categories)
            weight(Categories) = 1
            Dim size(Categories) As Integer
            Dim following(Categories) As Integer
            Array.Fill(following, -1)
            Do
                Dim first = -1, second = -1
                For i = 0 To Categories
                    If weight(i) = 0 Then Continue For
                    If first < 0 OrElse weight(i) <= weight(first) Then
                        second = first
                        first = i
                    ElseIf second < 0 OrElse weight(i) <= weight(second) Then
                        second = i
                    End If
                Next
                If second < 0 Then Exit Do
                weight(second) += weight(first)
                weight(first) = 0
                Dim member = second
                size(member) += 1
                While following(member) >= 0
                    member = following(member)
                    size(member) += 1
                End While
                following(member) = first
                member = first
                size(member) += 1
                While following(member) >= 0
                    member = following(member)
                    size(member) += 1
                End While
            Loop
            ' Zu lange Codes kuerzen (Anhang K.2, Adjust_BITS), dann den freigehaltenen wegnehmen.
            Dim counts(Categories + 1) As Integer
            For i = 0 To Categories
                If size(i) > 0 Then counts(size(i)) += 1
            Next
            For length = Categories + 1 To MaxCodeLength + 1 Step -1
                While counts(length) > 0
                    Dim shorter = length - 2
                    While counts(shorter) = 0
                        shorter -= 1
                    End While
                    counts(length) -= 2
                    counts(length - 1) += 1
                    counts(shorter + 1) += 2
                    counts(shorter) -= 1
                End While
            Next
            Dim longest = MaxCodeLength
            While counts(longest) = 0
                longest -= 1
            End While
            counts(longest) -= 1
            ' Die Laengen in der Reihenfolge der Haeufigkeit vergeben: die haeufigste Klasse bekommt die kuerzeste.
            Dim result(Categories - 1) As Integer
            Dim nextLength = 1
            For Each symbol In ByFrequency(frequencies)
                While counts(nextLength) = 0
                    nextLength += 1
                End While
                result(symbol) = nextLength
                counts(nextLength) -= 1
            Next
            Return result
        End Function

        ''' <summary>Die vorkommenden Klassen, die haeufigste zuerst.</summary>
        Private Shared Function ByFrequency(frequencies As Long()) As Integer()
            Return Enumerable.Range(0, Categories).Where(Function(i) frequencies(i) > 0).
                              OrderByDescending(Function(i) frequencies(i)).ThenBy(Function(i) i).ToArray()
        End Function

        ''' <summary>Schreibt die Tabelle (DHT) und gibt den Code je Klasse zurueck.</summary>
        Private Shared Function WriteTable(output As Stream, id As Integer, frequencies As Long(), lengths As Integer()) As Integer()
            Dim symbols = ByFrequency(frequencies)
            WriteMarker(output, &HC4)
            WriteWord(output, 3 + 16 + symbols.Length)
            output.WriteByte(CByte(id))
            For length = 1 To MaxCodeLength
                Dim wanted = length
                output.WriteByte(CByte(symbols.Count(Function(s) lengths(s) = wanted)))
            Next
            For Each symbol In symbols
                output.WriteByte(CByte(symbol))
            Next
            Dim codes(Categories - 1) As Integer
            Dim code = 0
            Dim previous = 0
            For Each symbol In symbols
                If previous > 0 Then code += 1
                code <<= lengths(symbol) - previous
                previous = lengths(symbol)
                codes(symbol) = code
            Next
            Return codes
        End Function

        Private Shared Sub WriteMarker(output As Stream, marker As Byte)
            output.WriteByte(&HFF)
            output.WriteByte(marker)
        End Sub

        Private Shared Sub WriteWord(output As Stream, value As Integer)
            output.WriteByte(CByte(value >> 8))
            output.WriteByte(CByte(value And &HFF))
        End Sub

        ''' <summary>Ein Byte der Bilddaten; hinter FF steht eine Null, damit es keine Marke ist.</summary>
        Private Shared Sub WriteStuffed(output As Stream, value As Byte)
            output.WriteByte(value)
            If value = &HFF Then output.WriteByte(0)
        End Sub

    End Class

End Namespace
