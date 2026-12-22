Imports System
Imports System.IO
Imports System.Net.Http
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Fristen fuer Dateiuebertragungen, die am FORTSCHRITT haengen und nicht an der
    ''' Gesamtdauer.
    '''
    ''' Die Frist eines HttpClient endet mit den Kopfzeilen (ResponseHeadersRead): blieb die Leitung
    ''' danach stehen, wartete das Lesen des Rumpfs ohne Ende. Eine Gesamtfrist waere das falsche
    ''' Gegenmittel, sie traefe jede grosse Datei an einer langsamen Leitung.
    '''
    ''' Ein Stillstand kommt als TimeoutException an, nie als Abbruch: den meldet nur der Aufrufer
    ''' selbst.</summary>
    Friend NotInheritable Class TransferWatch

        Private Sub New()
        End Sub

        ''' <summary>So lange darf eine Uebertragung stehen, ohne dass ein weiteres Stueck kommt oder
        ''' geht. Beide Fristen sind nicht ReadOnly, weil der Pruefstand sie verkuerzt.</summary>
        Friend Shared StallTimeout As TimeSpan = TimeSpan.FromMinutes(2)
        ''' <summary>So lange darf der Server bis zu seiner Antwort brauchen, wenn von hier nichts
        ''' mehr zu senden ist: er holt die Datei womoeglich erst selbst aus einem fremden Speicher.</summary>
        Friend Shared AnswerTimeout As TimeSpan = TimeSpan.FromMinutes(10)

        Private Shared Function Stalled(cause As Exception) As TimeoutException
            Return New TimeoutException(LocalizationService.T("Die Übertragung wurde unterbrochen"), cause)
        End Function

        ''' <summary>GET bis zu den Kopfzeilen, fuer einen Client ohne eigene Frist.</summary>
        Friend Shared Async Function GetAsync(client As HttpClient, url As String,
                                              cancellationToken As CancellationToken) As Task(Of HttpResponseMessage)
            Using watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                watch.CancelAfter(AnswerTimeout)
                Try
                    Return Await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, watch.Token).ConfigureAwait(False)
                Catch ex As OperationCanceledException When Not cancellationToken.IsCancellationRequested
                    Throw Stalled(ex)
                End Try
            End Using
        End Function

        ''' <summary>Schickt eine Anfrage mit Dateiinhalt, fuer einen Client ohne eigene Frist.
        ''' <paramref name="buildRequest"/> bekommt die Meldung, die der Strom der Datei bei jedem
        ''' gelesenen Stueck ruft (True: alles gelesen, jetzt gilt die Frist der Antwort).</summary>
        Friend Shared Async Function SendAsync(client As HttpClient, buildRequest As Func(Of Action(Of Boolean), HttpRequestMessage),
                                               cancellationToken As CancellationToken) As Task(Of HttpResponseMessage)
            Using watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                watch.CancelAfter(StallTimeout)
                Try
                    Using request = buildRequest(Sub(finished) watch.CancelAfter(If(finished, AnswerTimeout, StallTimeout)))
                        Return Await client.SendAsync(request, watch.Token).ConfigureAwait(False)
                    End Using
                Catch ex As OperationCanceledException When Not cancellationToken.IsCancellationRequested
                    Throw Stalled(ex)
                End Try
            End Using
        End Function

        ''' <summary>Kopiert den Rumpf einer Antwort. Die Frist laeuft nur, waehrend auf das Netz
        ''' gewartet wird: ein langsames Ziellaufwerk ist kein Stillstand der Leitung.</summary>
        Friend Shared Async Function CopyBodyAsync(content As HttpContent, target As Stream,
                                                   cancellationToken As CancellationToken,
                                                   Optional noteBytes As Action(Of Integer) = Nothing) As Task
            Using watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                Dim buffer(81919) As Byte
                Dim count As Integer
                Using source = Await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(False)
                    Do
                        Try
                            watch.CancelAfter(StallTimeout)
                            count = Await source.ReadAsync(buffer, 0, buffer.Length, watch.Token).ConfigureAwait(False)
                            watch.CancelAfter(Timeout.InfiniteTimeSpan)
                        Catch ex As OperationCanceledException When Not cancellationToken.IsCancellationRequested
                            Throw Stalled(ex)
                        End Try
                        If count <= 0 Then Exit Do
                        Await target.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(False)
                        noteBytes?.Invoke(count)
                    Loop
                End Using
            End Using
        End Function

        ''' <summary>Schreibt den Rumpf einer Antwort nach <paramref name="targetPath"/> und
        ''' ueberschreibt, was dort liegt. Kommt er nicht ganz an, bleibt keine halbe Datei zurueck;
        ''' eine, die gerade ein anderer Abruf schreibt, wird nicht angefasst.</summary>
        Friend Shared Async Function SaveBodyAsync(content As HttpContent, targetPath As String,
                                                   cancellationToken As CancellationToken) As Task
            Dim opened = False
            Dim completed = False
            Try
                Using file = New FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None)
                    opened = True
                    Await CopyBodyAsync(content, file, cancellationToken).ConfigureAwait(False)
                End Using
                completed = True
            Finally
                If opened AndAlso Not completed Then
                    Try : IO.File.Delete(targetPath) : Catch : End Try
                End If
            End Try
        End Function

    End Class

End Namespace
