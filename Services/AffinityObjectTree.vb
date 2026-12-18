Imports System
Imports System.Collections.Generic
Imports System.Text

Namespace Services

    ''' <summary>Ein Objekt im Baum einer Affinity-Datei: die Kette seiner Klassen, die eigene
    ''' zuerst, und seine Felder nach Namen (vier Zeichen). Bei den wenigen Objekten ohne Feldnamen
    ''' ist der Name die laufende Nummer.</summary>
    Friend NotInheritable Class AffinityObject
        Public ReadOnly Property Classes As New List(Of String)()
        Public ReadOnly Property Fields As New Dictionary(Of String, Object)(StringComparer.Ordinal)

        Public ReadOnly Property Kind As String
            Get
                Return If(Classes.Count > 0, Classes(0), "")
            End Get
        End Property

        ''' <summary>Das Feld, wenn es da ist UND diese Art hat, sonst Nothing. Eine andere Art als
        ''' erwartet zaehlt wie ein fehlendes Feld; wer es braucht, prueft darauf.</summary>
        Public Function Value(Of T)(name As String) As T
            Dim raw As Object = Nothing
            If Fields.TryGetValue(name, raw) AndAlso TypeOf raw Is T Then Return DirectCast(raw, T)
            Return Nothing
        End Function

        Public Function Child(name As String) As AffinityObject
            Return Value(Of AffinityObject)(name)
        End Function

        ''' <summary>Eine Liste von Objekten ohne ihre leeren Plaetze; leer, wenn das Feld fehlt.</summary>
        Public Function Children(name As String) As List(Of AffinityObject)
            Dim result As New List(Of AffinityObject)()
            Dim raw = Value(Of List(Of Object))(name)
            If raw Is Nothing Then Return result
            For Each entry In raw
                Dim item = TryCast(entry, AffinityObject)
                If item IsNot Nothing Then result.Add(item)
            Next
            Return result
        End Function

        Public Function Number(name As String, fallback As Double) As Double
            Dim raw As Object = Nothing
            If Not Fields.TryGetValue(name, raw) Then Return fallback
            If TypeOf raw Is Double Then Return CDbl(raw)
            If TypeOf raw Is Long Then Return CDbl(CLng(raw))
            Return fallback
        End Function

        Public Function Flag(name As String, fallback As Boolean) As Boolean
            Dim raw As Object = Nothing
            If Fields.TryGetValue(name, raw) AndAlso TypeOf raw Is Boolean Then Return CBool(raw)
            Return fallback
        End Function

        ''' <summary>Ein Feld aus Zahlen (Rechteck, Abbildung) mit genau so vielen endlichen Werten,
        ''' sonst Nothing.</summary>
        Public Function Vector(name As String, count As Integer) As Double()
            Dim values = Value(Of Double())(name)
            If values Is Nothing OrElse values.Length <> count Then Return Nothing
            For Each component In values
                If Not Double.IsFinite(component) Then Return Nothing
            Next
            Return values
        End Function
    End Class

    ''' <summary>Der Name eines anderen Eintrags im Behaelter (Kachel, Original, eingebettetes
    ''' Dokument).</summary>
    Friend NotInheritable Class AffinityReference
        Public ReadOnly Property Name As String

        Public Sub New(name As String)
            Me.Name = name
        End Sub
    End Class

    ''' <summary>Ein Aufzaehlungswert: die Nummer und die Fassung der Aufzaehlung. Spaeter
    ''' hinzugekommene Werte belegen dieselben Nummern unter hoeherer Fassung noch einmal.</summary>
    Friend Structure AffinityChoice
        Public ReadOnly Number As Integer
        Public ReadOnly Revision As Integer

        Public Sub New(number As Integer, revision As Integer)
            Me.Number = number
            Me.Revision = revision
        End Sub
    End Structure

    ''' <summary>
    ''' Liest den Objektbaum einer Affinity-Datei (Eintrag "doc.dat" und die kleinen Baeume in anderen
    ''' Eintraegen). Jedes Feld nennt seine Art selbst, der Baum laesst sich deshalb ganz lesen, ohne
    ''' die Klassen zu kennen. Geht er nicht ohne Rest auf, gilt er als beschaedigt.
    '''
    ''' Kopf: 00 FF 4B 53, Fassung (2, bis 2 bekannt), Klasse der Wurzel (4), Dokumentfassung (2), ab
    ''' Fassung 2 vier weitere Byte. Dann Felder: Art (1; 0 beendet, 0x80 heisst Liste), Name (4,
    ''' rueckwaerts), Wert. Geteilte Objekte (Art 0x31) stehen einmal ganz und danach als Nummer; der
    ''' Baum kann also Kreise tragen. Wer ihn durchlaeuft, zaehlt die Tiefe mit.
    '''
    ''' Zahlen kommen als Long oder Double heraus, Vektoren als Double(), Listen als List(Of Object),
    ''' Rohdaten als Byte().
    ''' </summary>
    Friend NotInheritable Class AffinityTreeReader

        ''' <summary>Verschachtelung. Gesehen sind unter 30 Ebenen.</summary>
        Private Const MaxDepth As Integer = 200
        ''' <summary>Werte im ganzen Baum, die in Listen eingeschlossen: gut gepackt braucht ein Wert fast
        ''' keinen Platz in der Datei, im Speicher aber bis zu 250 Byte. Der groesste gesehene Baum hat
        ''' unter 200 000.</summary>
        Private Const MaxValues As Integer = 5_000_000

        Private ReadOnly _data As Byte()
        Private _position As Integer
        Private _valueCount As Integer
        Private ReadOnly _parents As New Dictionary(Of String, String())(StringComparer.Ordinal)
        Private ReadOnly _shared As New Dictionary(Of UInteger, AffinityObject)()

        Private Sub New(data As Byte())
            _data = data
        End Sub

        Public Shared Function IsTree(data As Byte()) As Boolean
            Return data IsNot Nothing AndAlso data.Length >= 12 AndAlso data(0) = 0 AndAlso data(1) = &HFF AndAlso data(2) = &H4B AndAlso data(3) = &H53
        End Function

        Public Shared Function Read(data As Byte()) As AffinityObject
            If Not IsTree(data) Then Throw AffinityContainer.Damaged("tree signature")
            Dim reader As New AffinityTreeReader(data) With {._position = 4}
            Dim version = CInt(reader.ReadUnsigned(2))
            If version > 2 Then Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "tree version")
            Dim root As New AffinityObject()
            root.Classes.Add(reader.ReadTag())
            reader.Advance(2)
            If version = 2 Then reader.Advance(4)
            reader.ReadFields(root, True, 0)
            If reader._position <> data.Length Then Throw AffinityContainer.Damaged("tree remainder")
            Return root
        End Function

        Private Sub ReadFields(target As AffinityObject, named As Boolean, depth As Integer)
            If depth > MaxDepth Then Throw AffinityContainer.TooLarge("tree depth")
            Dim index = 0
            Do
                Dim kind = CInt(ReadUnsigned(1))
                If (kind And &H7F) = 0 Then Return
                Dim name = If(named, ReadTag(), index.ToString(Globalization.CultureInfo.InvariantCulture))
                index += 1
                Dim content As Object = If((kind And &H80) <> 0, ReadList(kind And &H7F, depth), ReadValue(kind, depth))
                ' Die eigene Klasse steht vorn; ein gleichnamiges Feld einer Oberklasse ueberschreibt nicht.
                target.Fields.TryAdd(name, content)
            Loop
        End Sub

        Private Function ReadValue(kind As Integer, depth As Integer) As Object
            CountValues(1)
            Select Case kind
                Case &H1 : Return CLng(ReadUnsigned(1))
                Case &H2 : Return CLng(ReadUnsigned(2))
                Case &H3, &H2F, &H34 : Return CLng(ReadUnsigned(4))
                Case &H4, &H8 : Return BitConverter.ToInt64(_data, Advance(8))
                Case &H5
                    Dim small = CInt(ReadUnsigned(1))
                    Return CLng(If(small > 127, small - 256, small))
                Case &H6 : Return CLng(BitConverter.ToInt16(_data, Advance(2)))
                Case &H7 : Return CLng(BitConverter.ToInt32(_data, Advance(4)))
                Case &H9 : Return CDbl(BitConverter.ToSingle(_data, Advance(4)))
                Case &HA : Return BitConverter.ToDouble(_data, Advance(8))
                Case &H15 To &H19 : Return ReadVector(kind - &H13, 0)
                Case &H1F To &H23 : Return ReadVector(kind - &H1D, 1)
                Case &H24 To &H28 : Return ReadVector(kind - &H22, 2)
                Case &H35 To &H74 : Return ReadBytes(kind - &H34)
                Case &H29 : Return ReadUnsigned(1) <> 0UL
                Case &H2A
                    Dim number = CInt(ReadUnsigned(2))
                    Return New AffinityChoice(number, CInt(ReadUnsigned(2)))
                Case &H2B, &H2E : Return ReadText()
                Case &H2C : Return ReadBytes(CInt(ReadUnsigned(2)))
                Case &H2D : Return ReadBytes(ReadCount(1))
                Case &H33
                    Advance(4)
                    Return New AffinityReference(ReadText())
                Case &H75
                    Advance(2)
                    Dim length = CInt(ReadUnsigned(1))
                    Return ReadBytes(length)
                Case &H30
                    Dim plain As New AffinityObject()
                    ReadFields(plain, False, depth + 1)
                    Return plain
                Case &H31 : Return ReadSharedObject(depth + 1)
                Case &H32 : Return ReadOwnObject(Nothing, depth + 1)
                Case Else : Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "field type")
            End Select
        End Function

        ''' <summary>Zaehlt Werte, BEVOR sie angelegt werden.</summary>
        Private Sub CountValues(count As Long)
            If count > MaxValues - _valueCount Then Throw AffinityContainer.TooLarge("tree values")
            _valueCount += CInt(count)
        End Sub

        Private Function ReadList(kind As Integer, depth As Integer) As List(Of Object)
            Dim result As New List(Of Object)()
            Select Case kind
                Case &H29
                    Dim count = CLng(ReadUnsigned(4))
                    CountValues(count)
                    Dim bits = ReadBytes(CheckedLength((count + 7) \ 8))
                    For i = 0 To CInt(count) - 1
                        result.Add(((CInt(bits(i \ 8)) >> (i Mod 8)) And 1) <> 0)
                    Next
                Case &H2A
                    Dim count = CInt(CheckedLength(CLng(ReadUnsigned(4))))
                    Dim revision = CInt(ReadUnsigned(2))
                    CountValues(count)
                    For i = 1 To count
                        result.Add(New AffinityChoice(CInt(ReadUnsigned(2)), revision))
                    Next
                Case &H2B, &H2E
                    Advance(4)
                    Dim count = ReadCount(4)
                    CountValues(count)
                    For i = 1 To count
                        result.Add(ReadText())
                    Next
                Case &H2C
                    Dim count = CLng(ReadUnsigned(4))
                    Dim size = CInt(ReadUnsigned(2))
                    ' Auch Saetze ohne Inhalt zaehlen gegen den Rest der Daten.
                    CheckedLength(count * Math.Max(1, size))
                    CountValues(count)
                    For i = 1 To CInt(count)
                        result.Add(ReadBytes(size))
                    Next
                Case &H32
                    Dim count = CLng(ReadUnsigned(4))
                    Dim className = ReadTag()
                    Advance(2)
                    CheckedLength(count)
                    CountValues(count)
                    For i = 1 To CInt(count)
                        result.Add(ReadOwnObject(className, depth + 1))
                    Next
                Case &H2D, &H33, &H75
                    Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "list type")
                Case Else
                    For i = 1 To ReadCount(1)
                        result.Add(ReadValue(kind, depth))
                    Next
            End Select
            Return result
        End Function

        ''' <summary>Ein Objekt, das nur hier steht. In einer Liste nennt die Liste die Klasse.</summary>
        Private Function ReadOwnObject(className As String, depth As Integer) As AffinityObject
            Dim marker = ReadUnsigned(1)
            If marker = 0UL Then Return Nothing
            If marker <> 1UL Then Throw AffinityContainer.Damaged("object marker")
            If className Is Nothing Then
                className = ReadTag()
                Advance(2)
            End If
            Dim result As New AffinityObject()
            result.Classes.Add(className)
            ReadFields(result, True, depth)
            Return result
        End Function

        ''' <summary>Ein geteiltes Objekt: beim ersten Mal mit Klassenkette und Feldern, danach nur
        ''' noch als Nummer.</summary>
        Private Function ReadSharedObject(depth As Integer) As AffinityObject
            Dim marker = ReadUnsigned(1)
            If marker = 0UL Then Return Nothing
            Dim id = CUInt(ReadUnsigned(4))
            Dim known As AffinityObject = Nothing
            If marker = 2UL Then
                If Not _shared.TryGetValue(id, known) Then Throw AffinityContainer.Damaged("object reference")
                Return known
            End If
            If marker <> 1UL Then Throw AffinityContainer.Damaged("object marker")
            Dim result As New AffinityObject()
            _shared(id) = result
            Do
                Dim classMarker = ReadUnsigned(1)
                If classMarker = 2UL Then Exit Do
                If classMarker > 2UL Then Throw AffinityContainer.Damaged("class chain")
                result.Classes.Add(ReadTag())
                If classMarker = 1UL Then Exit Do
                If result.Classes.Count > MaxDepth Then Throw AffinityContainer.TooLarge("class chain")
                Advance(2)
                ReadFields(result, True, depth)
            Loop
            CompleteClasses(result.Classes)
            ReadFields(result, True, depth)
            Return result
        End Function

        ''' <summary>Die Oberklassen nennt die Datei nur beim ersten Objekt einer Klasse; spaeter steht
        ''' die Klasse allein da und bekommt sie hier zurueck.</summary>
        Private Sub CompleteClasses(classes As List(Of String))
            If classes.Count = 0 Then Return
            Dim known As String() = Nothing
            If _parents.TryGetValue(classes(classes.Count - 1), known) Then classes.AddRange(known)
            ' Je Objekt haengt sich sonst die ganze Kette des vorigen an, und sie waechst ohne Ende.
            If classes.Count > MaxDepth Then Throw AffinityContainer.TooLarge("class chain")
            For i = 0 To classes.Count - 1
                _parents.TryAdd(classes(i), classes.Skip(i + 1).ToArray())
            Next
        End Sub

        ''' <param name="element">0 ganze Zahlen mit 32 Bit, 1 Single, 2 Double.</param>
        Private Function ReadVector(count As Integer, element As Integer) As Double()
            Dim values(count - 1) As Double
            For i = 0 To count - 1
                Select Case element
                    Case 0 : values(i) = BitConverter.ToInt32(_data, Advance(4))
                    Case 1 : values(i) = BitConverter.ToSingle(_data, Advance(4))
                    Case Else : values(i) = BitConverter.ToDouble(_data, Advance(8))
                End Select
            Next
            Return values
        End Function

        Private Function ReadText() As String
            Return Encoding.UTF8.GetString(ReadBytes(ReadCount(1)))
        End Function

        ''' <summary>Vier Zeichen, in der Datei rueckwaerts. Nicht druckbare Bytes stehen als Zahl im
        ''' Namen; es gibt sie bei den verkleinerten Stufen der Bilder.</summary>
        Private Function ReadTag() As String
            Dim start = Advance(4)
            Dim builder As New StringBuilder(4)
            For i = 3 To 0 Step -1
                Dim code = _data(start + i)
                If code >= 32 AndAlso code < 127 Then builder.Append(ChrW(code)) Else builder.Append("\x").Append(code.ToString("x2"))
            Next
            Return builder.ToString()
        End Function

        Private Function ReadBytes(count As Integer) As Byte()
            Dim start = Advance(count)
            Dim result(count - 1) As Byte
            Array.Copy(_data, start, result, 0, count)
            Return result
        End Function

        ''' <summary>Eine Anzahl, gegen den Rest der Daten geprueft: jeder Wert belegt mindestens
        ''' <paramref name="minSize"/> Byte.</summary>
        Private Function ReadCount(minSize As Integer) As Integer
            Dim count = CLng(ReadUnsigned(4))
            CheckedLength(count * minSize)
            Return CInt(count)
        End Function

        Private Function CheckedLength(count As Long) As Integer
            If count < 0 OrElse count > _data.Length - _position Then Throw AffinityContainer.Damaged("length")
            Return CInt(count)
        End Function

        Private Function ReadUnsigned(size As Integer) As ULong
            Dim start = Advance(size)
            Select Case size
                Case 1 : Return _data(start)
                Case 2 : Return BitConverter.ToUInt16(_data, start)
                Case Else : Return BitConverter.ToUInt32(_data, start)
            End Select
        End Function

        ''' <summary>Rueckt vor und gibt die Lage davor zurueck; ueber das Ende hinaus ist ein Fehler.</summary>
        Private Function Advance(count As Integer) As Integer
            If count < 0 OrElse count > _data.Length - _position Then Throw AffinityContainer.Damaged("data ended")
            Dim start = _position
            _position += count
            Return start
        End Function

    End Class

End Namespace
