Imports System
Imports System.Collections.Generic
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Liest beim Fokusstapel aus fertigen Bildern und bei HDR die naechste Aufnahme, waehrend der Kern die
    ''' aktuelle rechnet: das Lesen laeuft zum groessten Teil auf einem Faden und stand sonst vor jeder
    ''' Aufnahme allein.
    '''
    ''' <para>EIN DECODE ZUR SELBEN ZEIT: vorausgelesen wird durch <see cref="DecodeGate"/>, hoechstens eine
    ''' Aufnahme, und <see cref="Load"/> wartet sie ab, bevor es selbst liest.</para>
    '''
    ''' <para>NUR BEI REICHLICH SPEICHER (<see cref="HasRoom"/>). Reicht er nicht, oder ist er unbekannt,
    ''' wird wie ohne diese Klasse gelesen, wenn die Aufnahme dran ist; abgewiesen wird deswegen nichts.</para>
    '''
    ''' <para>FEHLER wie ohne Vorauslesen: misslingt es, aus welchem Grund auch immer, zaehlt der Versuch
    ''' nicht, und die Aufnahme wird noch einmal gelesen, wenn der Kern sie holt. Erst dieses Lesen meldet
    ''' die unlesbare Aufnahme oder den fehlenden Speicher, also die richtige Aufnahme zur richtigen Zeit.</para>
    '''
    ''' <para>Gehoert genau einem Lauf. <see cref="Dispose"/> wartet das laufende Lesen ab: nach Abbruch oder
    ''' Fehler laeuft nichts weiter, und keine Datei bleibt offen.</para>
    ''' </summary>
    Friend NotInheritable Class MergeFrameReadAhead
        Implements IDisposable

        ''' <summary>Was eine vorausgelesene Aufnahme hoechstens zusaetzlich belegt, in Byte je Punkt: ihre
        ''' Werte (12) und waehrend des Lesens das Bitmap mit 16 Bit je Kanal, beim Drehen zweimal (16);
        ''' der Rest deckt die Datei und den Decoder.</summary>
        Friend Const ExtraBytesPerPixel As Long = 32

        ''' <summary>Dasselbe fuer eine RAW: ihre Werte (12) und waehrend des Entwickelns die Rohdaten, das
        ''' Arbeitsbild von LibRaw und dessen Ergebnis mit 16 Bit je Kanal; der Rest deckt die Datei.</summary>
        Friend Const ExtraRawBytesPerPixel As Long = 36

        Private ReadOnly _read As Func(Of Integer, LinearDngImage)
        Private ReadOnly _next As New Dictionary(Of Integer, Integer)()
        Private ReadOnly _width As Integer
        Private ReadOnly _height As Integer
        Private ReadOnly _bytesPerPixel As Long
        Private ReadOnly _workingSetAtStart As Long
        Private _pending As Task(Of LinearDngImage)
        Private _pendingIndex As Integer = -1
        Private _pendingState As ReadState

        ''' <summary>Stand des Vorauslesens; gewechselt wird nur ueber <see cref="ReadState.TryLeaveWaiting"/>.</summary>
        Private NotInheritable Class ReadState
            Private _taken As Integer

            ''' <summary>True fuer genau einen: das Lesen, das in der Schleuse steht und beginnt, oder den Lauf,
            ''' der nicht laenger auf die Schleuse wartet.</summary>
            Public Function TryLeaveWaiting() As Boolean
                Return Interlocked.Exchange(_taken, 1) = 0
            End Function
        End Class

        ''' <param name="width">Breite einer vollen Aufnahme laut Vorpruefung. Liefert der Leser andere Masse
        ''' (die kleinen Fassungen eines Vorschaulaufs, eine unpassende Aufnahme), wird nicht vorausgelesen.</param>
        ''' <param name="runBytesPerPixel">Bedarf des Laufs ohne Vorauslesen, wie in der Vorpruefung.</param>
        Public Sub New(paths As IReadOnlyList(Of String), referenceIndex As Integer, width As Integer, height As Integer,
                       runBytesPerPixel As Long, read As Func(Of String, LinearDngImage))
            Me.New(StackOrder(paths.Count, referenceIndex), width, height, runBytesPerPixel + ExtraBytesPerPixel, Function(index) read(paths(index)))
        End Sub

        ''' <param name="order">Die Aufnahmen in der Reihenfolge, in der der Lauf sie holt, jede einmal.</param>
        ''' <param name="bytesPerPixel">Bedarf des Laufs samt der vorausgelesenen Aufnahme.</param>
        Public Sub New(order As IReadOnlyList(Of Integer), width As Integer, height As Integer, bytesPerPixel As Long, read As Func(Of Integer, LinearDngImage))
            _read = read
            _width = width
            _height = height
            _bytesPerPixel = bytesPerPixel
            _workingSetAtStart = Environment.WorkingSet
            For i = 1 To order.Count - 1
                _next(order(i - 1)) = order(i)
            Next
        End Sub

        ''' <summary>Die Lesefolge von FocusStackService.Stack: Bezugsaufnahme, von ihr nach hinten, dann nach vorn.</summary>
        Private Shared Function StackOrder(count As Integer, referenceIndex As Integer) As List(Of Integer)
            Dim order As New List(Of Integer)()
            For i = referenceIndex To count - 1
                order.Add(i)
            Next
            For i = referenceIndex - 1 To 0 Step -1
                order.Add(i)
            Next
            Return order
        End Function

        ''' <summary>Die Aufnahme <paramref name="index"/>, vorausgelesen oder jetzt gelesen; danach beginnt
        ''' das Lesen der folgenden. Nur vom Faden des Laufs gerufen.</summary>
        Public Function Load(index As Integer) As LinearDngImage
            Dim image As LinearDngImage = Nothing
            FinishPending()
            If _pending IsNot Nothing AndAlso _pendingIndex = index Then
                If _pending.IsCompletedSuccessfully Then image = _pending.Result
                If image?.Pixels Is Nothing Then image = Nothing
                _pending = Nothing
            End If
            If image Is Nothing Then image = _read(index)
            StartNext(index, image)
            Return image
        End Function

        Private Sub StartNext(index As Integer, current As LinearDngImage)
            Dim following As Integer
            If _pending IsNot Nothing OrElse Not _next.TryGetValue(index, following) Then Return
            If current?.Pixels Is Nothing OrElse Not IsFullSize(current) Then Return
            ' Haelt der Lauf die Schleuse selbst, kaeme das Vorauslesen nie hinein.
            If DecodeGate.IsHeldByCurrentThread OrElse Not HasRoom() Then Return
            Dim state As New ReadState()
            _pendingIndex = following
            _pendingState = state
            ' Ein eigener Faden: im Fadenvorrat stuende die Aufnahme hinter den parallelen Schleifen des Kerns.
            _pending = Task.Factory.StartNew(Function() DecodeGate.Run(Function() If(state.TryLeaveWaiting(), ReadAhead(following), Nothing)),
                                             CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
        End Sub

        Private Function ReadAhead(index As Integer) As LinearDngImage
            Using MergeRunTrace.Section("Aufnahme voraus lesen")
                Return _read(index)
            End Using
        End Function

        ''' <summary>Hat die Aufnahme die Masse der Vorpruefung? Die nennt bei einer RAW die des Sensors, die
        ''' Aufnahme einer senkrecht gehaltenen Kamera kommt gedreht.</summary>
        Private Function IsFullSize(image As LinearDngImage) As Boolean
            Return (image.Width = _width AndAlso image.Height = _height) OrElse (image.Width = _height AndAlso image.Height = _width)
        End Function

        ''' <summary>Reicht der Speicher fuer den Rest des Laufs UND eine Aufnahme mehr? Was der Prozess seit
        ''' dem Beginn des Laufs dazugenommen hat, ist Teil seines Bedarfs und zaehlt deshalb zum freien
        ''' Speicher; sonst waere der Bedarf mitten im Lauf doppelt gerechnet.</summary>
        Private Function HasRoom() As Boolean
            Return HasRoom(CLng(_width) * _height * _bytesPerPixel, _workingSetAtStart)
        End Function

        ''' <summary>Passen <paramref name="neededBytes"/> fuer einen Lauf, der bei <paramref name="workingSetAtStart"/>
        ''' begann, noch in den Speicher? Mitten im Lauf gefragt, siehe oben; False auch, wenn der freie Speicher
        ''' unbekannt ist.</summary>
        Friend Shared Function HasRoom(neededBytes As Long, workingSetAtStart As Long) As Boolean
            Dim available = AvailableMemoryService.AvailableBytes()
            If available <= 0 Then Return False
            ' Ausser unter Linux und Windows ist der freie Speicher der Stand beim letzten Aufraeumen und passt
            ' nicht zur Belegung von jetzt; dort muss der ganze Bedarf frei sein.
            If Not AvailableMemoryService.AvailableBytesForChecks.Value.HasValue AndAlso
               (OperatingSystem.IsLinux() OrElse OperatingSystem.IsWindows()) Then
                available += Math.Max(0L, Environment.WorkingSet - workingSetAtStart)
            End If
            MergeRunTrace.Count(If(available >= neededBytes, "Speicher reicht zum Vorauslesen", "Speicher zu knapp zum Vorauslesen"))
            Return available >= neededBytes
        End Function

        ''' <summary>Wartet das laufende Lesen ab, ohne seinen Fehler weiterzugeben. Steht es noch vor der
        ''' Schleuse, weil anderswo ein Decode laeuft, faellt es weg statt den Lauf aufzuhalten.</summary>
        Private Sub FinishPending()
            If _pending Is Nothing Then Return
            If _pendingState.TryLeaveWaiting() Then
                _pending = Nothing
                Return
            End If
            Try
                _pending.Wait()
            Catch ex As AggregateException
                DiagnosticLogService.LogException("MergeFrameReadAhead", ex.GetBaseException())
            End Try
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            FinishPending()
            _pending = Nothing
        End Sub

    End Class

End Namespace
