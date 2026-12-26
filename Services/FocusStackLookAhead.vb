Imports System
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Bereitet beim Fokusstapel mit Grafikkarte die naechste Aufnahme vor, waehrend die aktuelle ihr
    ''' Verschiebungsfeld bekommt und die vorige auf der Karte gemischt wird: Lesen, Ausrichtungsbild und Paar gegen die
    ''' Nachbarin. Gerechnet wird dasselbe wie nacheinander, nur frueher.
    '''
    ''' <para>IMMER NUR EINE Aufnahme, und immer die, die der Lauf als naechste holt: so bleibt die Lesefolge, und es
    ''' laeuft nie mehr als ein Decode. Der Lauf startet sie erst, wenn feststeht, gegen welche Nachbarin sie
    ''' ausgerichtet wird.</para>
    '''
    ''' <para>NUR BEI REICHLICH SPEICHER, wie <see cref="MergeFrameReadAhead"/>: es stehen bis zu zwei Aufnahmen mehr im
    ''' Speicher. Ein Fehler beim Vorbereiten kommt beim Lauf an, wenn er die Aufnahme holt.</para>
    '''
    ''' <para>MIT ENTRAUSCHEN BEIM LESEN mischt der Prozessor, und die Karte gehoert dem Modell. Dann wird die naechste
    ''' Aufnahme nur gelesen und entrauscht, waehrend der Lauf die aktuelle ausrichtet und mischt; das Ausrichten bleibt
    ''' beim Lauf. Es rechnet nie mehr als ein Modell: der Lauf liest selbst nur, solange hier nichts laeuft.</para>
    '''
    ''' <para>Gehoert genau einem Lauf. <see cref="Dispose"/> wartet die laufende Vorbereitung ab.</para>
    ''' </summary>
    Friend NotInheritable Class FocusStackLookAhead
        Implements IDisposable

        ''' <summary>Zusaetzlicher Bedarf in Byte je Punkt: zwei Aufnahmen zu 12 und ein Ausrichtungsbild mit
        ''' Pyramide.</summary>
        Friend Const ExtraBytesPerPixel As Long = 32

        ''' <summary>Zusaetzlicher Bedarf in Byte je Punkt, wenn das Lesen auch entrauscht. Neben dem Mischen stehen
        ''' die Aufnahme (12), ihre verrauschten und entrauschten 16-Bit-Daten (12) und der Arbeitsspeicher von LibRaw
        ''' und Modell; gemessen 22 mehr Spitze bei 40 MP, hier mit doppelter Reserve.</summary>
        Friend Const ExtraDenoiseBytesPerPixel As Long = 48

        ''' <summary>Eine vorbereitete Aufnahme. <see cref="Pixels"/> ist Nothing, wenn sie nicht lesbar war oder nicht
        ''' passt.</summary>
        Friend NotInheritable Class PreparedFrame
            Public Pixels As Single()
            Public Alignment As AlignmentImage
            Public Pair As AlignmentResult
        End Class

        Private _pending As Task(Of PreparedFrame)
        Private _pendingIndex As Integer = -1

        ''' <summary>Ist eine Aufnahme begonnen und noch nicht geholt?</summary>
        Public ReadOnly Property HasPending As Boolean
            Get
                Return _pending IsNot Nothing
            End Get
        End Property

        ''' <summary>Beginnt die Aufnahme <paramref name="index"/> auf einem eigenen Faden.</summary>
        Public Sub Start(index As Integer, prepare As Func(Of PreparedFrame))
            _pendingIndex = index
            _pending = Task.Factory.StartNew(prepare, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
        End Sub

        ''' <summary>Die vorbereitete Aufnahme <paramref name="index"/>, oder Nothing, wenn sie nicht begonnen wurde.
        ''' Ein Fehler der Vorbereitung kommt hier unveraendert an.</summary>
        Public Function Take(index As Integer) As PreparedFrame
            If _pending Is Nothing OrElse _pendingIndex <> index Then Return Nothing
            Dim current = _pending
            _pending = Nothing
            Return current.GetAwaiter().GetResult()
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            Dim current = _pending
            _pending = Nothing
            If current Is Nothing Then Return
            Try
                current.Wait()
            Catch ex As AggregateException
                ' Der Lauf endet aus einem anderen Grund; dieser Fehler gehoert zu einer Aufnahme, die er nicht mehr holt.
                If TypeOf ex.GetBaseException() IsNot OperationCanceledException Then DiagnosticLogService.LogException("FocusStackLookAhead", ex.GetBaseException())
            End Try
        End Sub

    End Class

End Namespace
