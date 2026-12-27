Imports System
Imports System.Collections.Generic
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Bereitet beim Fokusstapel die naechste Aufnahme vor, waehrend die aktuelle ihr
    ''' Verschiebungsfeld bekommt und, mit Grafikkarte, die vorige dort gemischt wird: Lesen, Ausrichtungsbild und Paar gegen die
    ''' Nachbarin. Gerechnet wird dasselbe wie nacheinander, nur frueher.
    '''
    ''' <para>HOECHSTENS ZWEI Aufnahmen, immer die, die der Lauf als naechste holt, in seiner Lesefolge. Es laeuft nie
    ''' mehr als ein Decode. Ohne Entrauschen wird streng nacheinander gelesen, nur die Paare zweier Aufnahmen rechnen zugleich. Die
    ''' zweite Aufnahme setzt darauf, dass das Paar der ersten aufgeht und diese ihre Nachbarin wird
    ''' (<see cref="PreparedFrame.NeighborIndex"/>). Scheitert es, verwirft der Lauf ihr Paar und rechnet es selbst gegen
    ''' die richtige Nachbarin. Das Ergebnis ist deshalb immer das des Laufs ohne diese Klasse.</para>
    '''
    ''' <para>NUR BEI REICHLICH SPEICHER, wie <see cref="MergeFrameReadAhead"/>: es stehen bis zu drei Aufnahmen mehr im
    ''' Speicher. Ein Fehler beim Vorbereiten kommt beim Lauf an, wenn er die Aufnahme holt.</para>
    '''
    ''' <para>MIT ENTRAUSCHEN BEIM LESEN wird versetzt gelesen: sobald das Modell an einer Aufnahme rechnet, liest der
    ''' Decoder schon die naechste. Decoder und Modell nehmen jeder nur eine Aufnahme zur selben Zeit, in der Lesefolge
    ''' (<see cref="ModelTurn"/>).</para>
    '''
    ''' <para>MISCHT DER PROZESSOR, wird nur gelesen (und entrauscht), das Ausrichten bleibt beim Lauf; ohne Entrauschen
    ''' ist hoechstens eine RAW voraus.</para>
    '''
    ''' <para>Gehoert genau einem Lauf. <see cref="Dispose"/> wartet die laufende Vorbereitung ab.</para>
    ''' </summary>
    Friend NotInheritable Class FocusStackLookAhead
        Implements IDisposable

        ''' <summary>Zusaetzlicher Bedarf in Byte je Punkt: zwei Aufnahmen zu 12 und ein Ausrichtungsbild mit
        ''' Pyramide.</summary>
        Friend Const ExtraBytesPerPixel As Long = 32

        ''' <summary>Was die zweite Aufnahme im Voraus dazu braucht, in Byte je Punkt: ihre Werte (12) und ihr
        ''' Ausrichtungsbild mit Pyramide (5,4).</summary>
        Friend Const SecondFrameBytesPerPixel As Long = 20

        ''' <summary>Zusaetzlicher Bedarf in Byte je Punkt, wenn das Lesen auch entrauscht. Neben dem Mischen stehen
        ''' die Aufnahme (12), ihre verrauschten und entrauschten 16-Bit-Daten (12) und der Arbeitsspeicher von LibRaw
        ''' und Modell; gemessen 22 mehr Spitze bei 40 MP, hier mit doppelter Reserve.</summary>
        Friend Const ExtraDenoiseBytesPerPixel As Long = 48

        ''' <summary>Dasselbe fuer die zweite Aufnahme, die versetzt dazu gelesen wird: gemessen 22 bis 35 mehr Spitze
        ''' bei 40 MP.</summary>
        Friend Const SecondDenoiseBytesPerPixel As Long = 48

        ''' <summary>So viele Aufnahmen sind hoechstens begonnen und noch nicht geholt.</summary>
        Friend Const MaximumPending As Integer = 2

        ''' <summary>Eine vorbereitete Aufnahme. <see cref="Pixels"/> ist Nothing, wenn sie nicht lesbar war oder nicht
        ''' passt.</summary>
        Friend NotInheritable Class PreparedFrame
            Public Pixels As Single()
            Public Width As Integer
            Public Height As Integer
            Public Alignment As AlignmentImage
            Public Pair As AlignmentResult
            ''' <summary>Die Aufnahme, gegen die <see cref="Pair"/> gerechnet ist.</summary>
            Public NeighborIndex As Integer = -1
        End Class

        Private NotInheritable Class Entry
            Public Index As Integer
            ''' <summary>Der Platz am Modell; nur, wenn das Lesen entrauscht.</summary>
            Public Turn As ModelTurn
            ''' <summary>Gelesen und brauchbar. Eigens gemerkt, weil <see cref="Take"/> die Werte herausgibt.</summary>
            Public Readable As Boolean
            ''' <summary>Gelesen, samt Ausrichtungsbild.</summary>
            Public Read As Task(Of PreparedFrame)
            ''' <summary>Dazu das Paar.</summary>
            Public Whole As Task(Of PreparedFrame)
        End Class

        Private ReadOnly _pending As New Queue(Of Entry)()
        Private _last As Entry
        Private _stopped As Boolean
        ''' <summary>Das Modell nimmt eine Aufnahme zur selben Zeit; Nothing, wenn das Lesen nicht entrauscht.</summary>
        Private ReadOnly _model As SemaphoreSlim

        ''' <param name="denoises">Das Lesen entrauscht mit einem Modell: dann wird versetzt gelesen.</param>
        Public Sub New(denoises As Boolean)
            If denoises Then _model = New SemaphoreSlim(1, 1)
        End Sub

        ''' <summary>Wie viele Aufnahmen begonnen und noch nicht geholt sind.</summary>
        Public ReadOnly Property PendingCount As Integer
            Get
                Return _pending.Count
            End Get
        End Property

        ''' <summary>Beginnt die Aufnahme <paramref name="index"/>. Ist noch eine andere begonnen, liest diese erst nach
        ''' ihr, beim Entrauschen schon, sobald das Modell an ihr rechnet. <paramref name="read"/> liest, <paramref name="align"/> traegt danach das Paar ein und bekommt dazu die
        ''' Aufnahme, die davor begonnen wurde und noch nicht geholt ist (sonst Nothing).</summary>
        Public Sub Start(index As Integer, read As Func(Of PreparedFrame), Optional align As Action(Of PreparedFrame, PreparedFrame) = Nothing)
            Dim earlier = If(_pending.Count = 0, Nothing, _last)
            Dim before = earlier?.Read
            Dim beforeInModel = earlier?.Turn?.Entered
            Dim entry As New Entry With {.Index = index, .Turn = If(_model Is Nothing, Nothing, New ModelTurn(_model))}
            entry.Read = Begin(
                Function()
                    If before IsNot Nothing Then
                        ' War die davor nicht zu lesen, endet der Lauf bei ihr; diese wird nicht mehr gebraucht.
                        If beforeInModel Is Nothing Then Task.WaitAny(before) Else Task.WaitAny(before, beforeInModel)
                        If before.IsCompleted AndAlso (Not before.IsCompletedSuccessfully OrElse Not Volatile.Read(earlier.Readable)) Then Return New PreparedFrame()
                    End If
                    If Volatile.Read(_stopped) Then Return New PreparedFrame()
                    Dim frame = If(entry.Turn Is Nothing, read(), entry.Turn.Run(read))
                    Volatile.Write(entry.Readable, frame.Pixels IsNot Nothing)
                    Return frame
                End Function)
            entry.Whole = If(align Is Nothing, entry.Read, Begin(
                Function()
                    Dim frame = entry.Read.GetAwaiter().GetResult()
                    If frame.Pixels Is Nothing OrElse Volatile.Read(_stopped) Then Return frame
                    ' Versetzt gelesen kann die davor noch laufen oder gescheitert sein; dann bleibt das Paar offen.
                    If before IsNot Nothing Then
                        Task.WaitAny(before)
                        If Not before.IsCompletedSuccessfully Then Return frame
                    End If
                    align(before?.Result, frame)
                    Return frame
                End Function))
            MergeRunTrace.Count("vorausgelesen")
            _pending.Enqueue(entry)
            _last = entry
        End Sub

        ''' <summary>Liest auf dem Faden des Laufs. Wartet vorher, bis die begonnenen Aufnahmen gelesen sind: der
        ''' Zwischenspeicher der RAWs hat nur einen Platz, und beide naehmen einander die Daten weg. Ein Fehler der
        ''' begonnenen kommt erst bei <see cref="Take"/> an. Ein Abbruch beendet das Warten.</summary>
        Public Function ReadBeside(Of T)(read As Func(Of T), cancellation As CancellationToken) As T
            For Each entry In _pending
                ' WaitAny wirft den Fehler der Aufnahme nicht, nur den Abbruch.
                Task.WaitAny(New Task() {entry.Read}, cancellation)
            Next
            Return If(_model Is Nothing, read(), New ModelTurn(_model).Run(read))
        End Function

        Private Shared Function Begin(work As Func(Of PreparedFrame)) As Task(Of PreparedFrame)
            Return Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
        End Function

        ''' <summary>Die vorbereitete Aufnahme <paramref name="index"/>, oder Nothing, wenn sie nicht begonnen wurde.
        ''' Ein Fehler der Vorbereitung kommt hier unveraendert an.</summary>
        Public Function Take(index As Integer) As PreparedFrame
            If _pending.Count = 0 OrElse _pending.Peek().Index <> index Then Return Nothing
            Dim entry = _pending.Dequeue()
            ' Sonst hielte sie die Werte der geholten Aufnahme bis zur naechsten fest.
            If _pending.Count = 0 Then _last = Nothing
            Dim frame = entry.Whole.GetAwaiter().GetResult()
            ' Die naechste haelt diese Aufnahme fest, solange sie selbst laeuft; die Werte gehoeren ab hier nur dem Lauf.
            Dim given As New PreparedFrame With {.Pixels = frame.Pixels, .Width = frame.Width, .Height = frame.Height,
                                                 .Alignment = frame.Alignment, .Pair = frame.Pair, .NeighborIndex = frame.NeighborIndex}
            frame.Pixels = Nothing
            Return given
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            Volatile.Write(_stopped, True)
            While _pending.Count > 0
                Try
                    _pending.Dequeue().Whole.Wait()
                Catch ex As AggregateException
                    ' Der Lauf endet aus einem anderen Grund; dieser Fehler gehoert zu einer Aufnahme, die er nicht mehr holt.
                    If TypeOf ex.GetBaseException() IsNot OperationCanceledException Then DiagnosticLogService.LogException("FocusStackLookAhead", ex.GetBaseException())
                End Try
            End While
            _last = Nothing
        End Sub

    End Class

End Namespace
