Imports System
Imports System.IO

Namespace Services

    ''' <summary>Der Randabfall des Objektivs, wie Canon ihn je Aufnahme in eine CR3 schreibt.
    '''
    ''' WO ER STEHT. In der Metadatenspur (CTMD, <see cref="CanonColorData.ReadMetadataSample"/>)
    ''' liegen Saetze hintereinander: Laenge samt Kopf (32 Bit), Art (16 Bit), sechs weitere Bytes, dann
    ''' der Inhalt. Die Art 14 traegt auf 328 Bytes 164 Worte mit Vorzeichen. Wort 0 ist die Zahl der
    ''' Stuetzstellen, ab Wort 3 steht je Stelle das verbleibende Licht (8191 = kein Abfall), ab Wort 27
    ''' die Lage der Stellen ohne die erste, die in der Bildmitte liegt. Die Lage 4095 ist die Bildecke;
    ''' Stellen dahinter liegen ausserhalb des Bildes.
    '''
    ''' Der Satz enthaelt auch Farbquerfehler und Verzeichnung; sie bleiben ungenutzt. Den Satz tragen
    ''' erst die Kameras ab der EOS R5 Mark II, und nicht jede: fehlt er oder steht dort eine Null, gibt
    ''' es keine Kennlinie.</summary>
    Public NotInheritable Class CanonLensCurve

        Private Sub New()
        End Sub

        Private Const RecordType As Integer = 14
        Private Const RecordHeaderBytes As Integer = 12
        Private Const RecordBytes As Integer = 328
        Private Const LightWord As Integer = 3
        Private Const PositionWord As Integer = 27
        Private Const MaxPoints As Integer = 23
        Private Const FullLight As Integer = 8191
        ' Weiter hinab meldet die Kamera nicht: ein Zehntel des Lichts.
        Private Const LeastLight As Integer = 819
        Private Const CornerPosition As Double = 4095.0
        ' Endet die Kennlinie weit vor der Ecke, ist sie keine.
        Private Const LeastLastPosition As Integer = 3000
        Private Const KnotCount As Integer = 64

        ''' Je Datei gemerkt, mit der Aenderungszeit: gefragt wird bei jedem Decode und fuer Kacheln.
        Private Shared ReadOnly _byPath As New Concurrent.ConcurrentDictionary(Of String, (WriteTime As DateTime, Knots As Double()))(StringComparer.Ordinal)

        ''' <summary>Traegt diese Datei eine brauchbare Kennlinie?</summary>
        Public Shared Function IsPresent(path As String) As Boolean
            Return RemainingLight(path) IsNot Nothing
        End Function

        ''' <summary>Das verbleibende Licht (1 = kein Abfall) an gleichmaessig verteilten Stellen von der
        ''' Mitte bis zur Ecke, oder Nothing. Endet die Kennlinie vor der Ecke, bleibt es dort beim
        ''' letzten Wert.</summary>
        Public Shared Function RemainingLight(path As String) As Double()
            If String.IsNullOrEmpty(path) OrElse Not path.EndsWith(".cr3", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return Nothing
            End Try
            Dim known As (WriteTime As DateTime, Knots As Double()) = Nothing
            If Not _byPath.TryGetValue(path, known) OrElse known.WriteTime <> writeTime Then
                known = (writeTime, FromSample(CanonColorData.ReadMetadataSample(path)))
                _byPath(path) = known
            End If
            ' Eine Kopie: die Korrektur gibt ihre Stuetzwerte weiter.
            Return DirectCast(known.Knots?.Clone(), Double())
        End Function

        ''' <summary>Sucht den Satz in der Metadaten-Probe. Eine andere Laenge heisst anderer Aufbau und
        ''' gilt als keine Kennlinie.</summary>
        Friend Shared Function FromSample(sample As Byte()) As Double()
            If sample Is Nothing Then Return Nothing
            Dim position = 0
            While position + RecordHeaderBytes <= sample.Length
                Dim size = CLng(BitConverter.ToUInt32(sample, position))
                If size < RecordHeaderBytes OrElse position + size > sample.Length Then Return Nothing
                If BitConverter.ToUInt16(sample, position + 4) = RecordType Then
                    If size <> RecordHeaderBytes + RecordBytes Then Return Nothing
                    Dim words(RecordBytes \ 2 - 1) As Short
                    Buffer.BlockCopy(sample, position + RecordHeaderBytes, words, 0, RecordBytes)
                    Return FromWords(words)
                End If
                position += CInt(size)
            End While
            Return Nothing
        End Function

        ''' <summary>Die Kennlinie aus den Worten des Satzes. Unplausibel und damit Nothing: zu wenige oder
        ''' zu viele Stellen, Abfall schon in der Mitte, Licht ausserhalb des Bereichs oder nach aussen
        ''' zunehmend, Lagen nicht aufsteigend oder weit vor der Ecke zu Ende.</summary>
        Friend Shared Function FromWords(words As Short()) As Double()
            If words Is Nothing OrElse words.Length <> RecordBytes \ 2 Then Return Nothing
            Dim count = CInt(words(0))
            If count < 4 OrElse count > MaxPoints OrElse words(LightWord) <> FullLight Then Return Nothing
            Dim positions(count - 1) As Double
            Dim light(count - 1) As Double
            light(0) = 1.0
            For i = 1 To count - 1
                Dim value = CInt(words(LightWord + i))
                Dim place = CInt(words(PositionWord + i - 1))
                If value < LeastLight OrElse value > words(LightWord + i - 1) OrElse place <= positions(i - 1) Then Return Nothing
                positions(i) = place
                light(i) = value / CDbl(FullLight)
            Next
            If positions(count - 1) < LeastLastPosition Then Return Nothing
            Dim knots(KnotCount - 1) As Double
            Dim segment = 1
            For k = 0 To KnotCount - 1
                Dim place = k * CornerPosition / (KnotCount - 1)
                While segment < count - 1 AndAlso positions(segment) < place
                    segment += 1
                End While
                Dim share = Math.Min(1.0, (place - positions(segment - 1)) / (positions(segment) - positions(segment - 1)))
                knots(k) = light(segment - 1) + (light(segment) - light(segment - 1)) * share
            Next
            Return knots
        End Function

    End Class

End Namespace
