Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors

Namespace Services

    ''' <summary>Modelllaeufe, deren Ergebnis geprueft wird, bevor es jemand benutzt. Manche
    ''' Grafiktreiber beenden einen misslungenen Lauf ohne Fehler und liefern NaN, Unendlich oder lauter
    ''' Nullen. Eine Stelle fuer Entrauschen (TreeNet und fertige Bilder), Hochskalieren, Objekt
    ''' entfernen, Objektauswahl und Tiefenkarte.
    '''
    ''' Zwei Wege: <see cref="RunChecked"/> prueft EINEN Lauf und wirft
    ''' <see cref="UnusableModelResultException"/>; das genuegt innerhalb von
    ''' <see cref="AiModelService.RunWithProcessorFallback"/>. Dienste, die in Kacheln rechnen, nehmen
    ''' eine Instanz fuer den ganzen Auftrag: liefert die Karte Unsinn, rechnet der Prozessor genau diese
    ''' Kachel neu und alle folgenden auch, die fertigen bleiben stehen.
    '''
    ''' Ein brauchbares Ergebnis wird nur gelesen, nie veraendert.</summary>
    Friend NotInheritable Class CheckedModelRun

        ''' <summary>Ab diesem Mittelwert des Eingangs (0 bis 1) kann ein Ergebnis aus lauter Nullen
        ''' nicht stimmen: Entrauschen, Hochskalieren und Fuellen lassen die mittlere Helligkeit ungefaehr
        ''' stehen. Darunter kann ein schwarzes Ergebnis echt sein.</summary>
        Friend Const VisibleMean As Single = 0.01F

        ''' <summary>Fuer den Pruefstand: verfaelscht das Ergebnis eines Laufs, bevor es geprueft
        ''' wird.</summary>
        Friend Shared OutputForTest As Action(Of Memory(Of Single))

        Private ReadOnly _key As String
        Private ReadOnly _cancel As CancellationToken
        Private _handle As AiModelService.SessionHandle

        Public Sub New(key As String, handle As AiModelService.SessionHandle, cancel As CancellationToken)
            _key = key
            _handle = handle
            _cancel = cancel
        End Sub

        ''' <summary>Das Rechenwerk, auf dem der Auftrag JETZT rechnet; leer heisst Prozessor. Der
        ''' Fangblock des Dienstes fragt hiernach und nicht nach der Sitzung vom Anfang: nach dem Wechsel
        ''' finge er sonst einen Fehler des Prozessors als einen der Karte und rechnete alles noch
        ''' einmal.</summary>
        Public ReadOnly Property Accelerator As String
            Get
                Return _handle.Accelerator
            End Get
        End Property

        ''' <summary>Ein Lauf mit Pruefung. Ist das Ergebnis der Karte unbrauchbar, bleibt das Modell bis
        ''' zum Programmende auf dem Prozessor (<see cref="AiModelService.NoteRunFailureForRetry"/>, dort
        ''' auch die Zeile im Protokoll), und derselbe Lauf wird dort wiederholt. Die Sitzung der Karte
        ''' wird hier losgelassen, damit ihr Speicher frei werden kann. Ist auch das Ergebnis des
        ''' Prozessors unbrauchbar oder wurde abgebrochen, fliegt die Ausnahme zum Dienst.</summary>
        Public Function Run(inputs As IReadOnlyCollection(Of NamedOnnxValue), minimumLength As Integer,
                            zerosAreUnusable As Boolean) As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Try
                Return RunChecked(_handle.Session, inputs, minimumLength, zerosAreUnusable)
            Catch ex As UnusableModelResultException
                If Not AiModelService.NoteRunFailureForRetry(_key, Accelerator, ex, _cancel) Then Throw
                Dim onProcessor = AiModelService.SessionAndDeviceFor(_key)
                If onProcessor Is Nothing OrElse onProcessor.Session Is Nothing OrElse onProcessor.OnGpu Then Throw
                _handle = onProcessor
            End Try
            Return RunChecked(_handle.Session, inputs, minimumLength, zerosAreUnusable)
        End Function

        ''' <summary>Das Modell einmal rechnen und den Ausgang <paramref name="outputName"/> (ohne Namen
        ''' den ersten) pruefen. Das Ergebnis gibt der Aufrufer frei; ist es unbrauchbar, ist es schon
        ''' freigegeben.</summary>
        ''' <param name="minimumLength">So viele Werte muss der Ausgang mindestens haben.</param>
        ''' <param name="zerosAreUnusable">Nur True, wo lauter Nullen kein gueltiges Ergebnis sein koennen
        ''' (<see cref="IsVisible"/>). Eine leere Maske oder ein schwarzes Bild kann echt sein.</param>
        Public Shared Function RunChecked(session As InferenceSession, inputs As IReadOnlyCollection(Of NamedOnnxValue),
                                          minimumLength As Integer, zerosAreUnusable As Boolean,
                                          Optional outputName As String = Nothing) As IDisposableReadOnlyCollection(Of DisposableNamedOnnxValue)
            Dim result = GpuModelRunService.Run(session, inputs)
            Dim usable = False
            Try
                Dim value = If(outputName Is Nothing, result.First(), result.First(Function(r) r.Name = outputName))
                Dim output = TryCast(value.Value, DenseTensor(Of Single))
                If output Is Nothing Then Throw New UnusableModelResultException("Ergebnis ohne Gleitkommawerte")
                OutputForTest?.Invoke(output.Buffer)
                Dim problem = ProblemOf(output.Buffer, minimumLength, zerosAreUnusable)
                If problem IsNot Nothing Then Throw New UnusableModelResultException("unbrauchbares Ergebnis: " & problem)
                usable = True
                Return result
            Finally
                If Not usable Then result.Dispose()
            End Try
        End Function

        ''' <summary>Was an diesen Werten unbrauchbar ist, Nothing bei einem brauchbaren Ergebnis.</summary>
        Friend Shared Function ProblemOf(values As Memory(Of Single), minimumLength As Integer,
                                         zerosAreUnusable As Boolean) As String
            If values.Length = 0 OrElse values.Length < minimumLength Then Return $"{values.Length} Werte statt {minimumLength}"
            Dim span = values.Span
            Dim onlyZeros = True
            For i = 0 To values.Length - 1
                Dim v = span(i)
                If Not Single.IsFinite(v) Then Return $"Wert {v}"
                If v <> 0.0F Then onlyZeros = False
            Next
            If onlyZeros AndAlso zerosAreUnusable Then Return "lauter Nullen"
            Return Nothing
        End Function

        ''' <summary>Ist in den ersten <paramref name="count"/> Werten des Eingangs genug zu sehen, dass
        ''' ein Ergebnis aus lauter Nullen falsch sein muss (<see cref="VisibleMean"/>)?</summary>
        Friend Shared Function IsVisible(values As Memory(Of Single), count As Integer) As Boolean
            Dim length = Math.Min(count, values.Length)
            If length <= 0 Then Return False
            Dim span = values.Span
            Dim sum = 0.0
            For i = 0 To length - 1
                sum += span(i)
            Next
            Return sum / length >= VisibleMean
        End Function

    End Class

End Namespace
