Imports System.Net
Imports System.Net.Http
Imports System.Net.Sockets
Imports System.Security.Authentication

Namespace Services

    ''' <summary>Der Grund einer gescheiterten Serververbindung als Satz fuer den Anwender, moeglichst mit dem,
    ''' was er tun kann. Gebraucht vom Verbindungstest beider Server (Immich, Nextcloud) und von den
    ''' Statuszeilen (<see cref="ForRunningConnection"/>): die oberste Meldung
    ''' von .NET verweist bei einem Zertifikat nur auf die innere Ausnahme, die sonst allein im Protokoll steht.
    '''
    ''' Die Zuordnung ist an lokalen Testservern unter Linux gemessen. Den Fehler eines Zertifikats nennt .NET
    ''' nur im Text der AuthenticationException, dort aber mit den Namen der Aufzaehlungen
    ''' (RemoteCertificateNameMismatch, NotTimeValid), die nicht uebersetzt werden.</summary>
    Friend NotInheritable Class ConnectionErrorText

        Private Sub New()
        End Sub

        ''' <summary>Die Meldung zu einer Ausnahme; unbekannte behalten ihre eigene.</summary>
        Public Shared Function ForException(ex As Exception) As String
            If ex Is Nothing Then Return ""
            Dim known = KnownReason(ex)
            Return If(known.Length > 0, known, ex.Message)
        End Function

        ''' <summary>Wie <see cref="ForException"/>, fuer Abrufe und Uploads nach dem Einrichten (Statuszeilen).
        ''' Umgedeutet werden nur Fehler der Anfrage selbst: dieselben Fangstellen sehen auch Fehler beim
        ''' Lesen der Antwort und am Dateisystem, und die sagen nichts ueber die Server-URL.</summary>
        Public Shared Function ForRunningConnection(ex As Exception) As String
            If ex Is Nothing Then Return ""
            If IsClosedByServer(ex) Then Return LocalizationService.T("Der Server hat die Verbindung unerwartet beendet.")
            Dim request = TryCast(ex, HttpRequestException)
            If request Is Nothing AndAlso Not TypeOf ex Is OperationCanceledException Then Return ex.Message
            Dim known = KnownReason(ex)
            If known.Length = 0 AndAlso request IsNot Nothing AndAlso request.StatusCode.HasValue Then known = ForGatewayStatus(request.StatusCode.Value)
            Return If(known.Length > 0, known, ex.Message)
        End Function

        ''' <summary>Endete die Verbindung mitten in Anfrage oder Antwort? Beim Lesen der Antwort kommt der
        ''' Fehler auch ohne HttpRequestException an.</summary>
        Private Shared Function IsClosedByServer(ex As Exception) As Boolean
            Dim request = TryCast(ex, HttpRequestException)
            If request IsNot Nothing AndAlso request.HttpRequestError = HttpRequestError.ResponseEnded Then Return True
            Dim body = TryCast(ex, HttpIOException)
            If body IsNot Nothing AndAlso body.HttpRequestError = HttpRequestError.ResponseEnded Then Return True
            If request Is Nothing OrElse request.HttpRequestError = HttpRequestError.SecureConnectionError Then Return False
            Dim socket = FindInner(Of SocketException)(ex)
            Return socket IsNot Nothing AndAlso socket.SocketErrorCode = SocketError.ConnectionReset
        End Function

        ''' <summary>Die Meldung zu einem Statuscode, den ein vorgeschalteter Server statt des Dienstes schickt;
        ''' leer bei jedem anderen.</summary>
        Public Shared Function ForGatewayStatus(status As HttpStatusCode) As String
            If status <> HttpStatusCode.BadGateway AndAlso status <> HttpStatusCode.ServiceUnavailable AndAlso
               status <> HttpStatusCode.GatewayTimeout Then Return ""
            Return String.Format(LocalizationService.T("Der Server ist erreichbar, aber der Dienst dahinter antwortet nicht (HTTP {0})."), CInt(status))
        End Function

        Private Shared Function KnownReason(ex As Exception) As String
            ' Ein Abbruch durch den Aufrufer traegt keine TimeoutException und behaelt seine Meldung.
            If TypeOf ex Is OperationCanceledException Then
                Return If(TypeOf ex.InnerException Is TimeoutException, UnreachableText(), "")
            End If
            ' Ohne http:// oder https:// haelt .NET den Rechnernamen vor dem Port fuer das Protokoll.
            If TypeOf ex Is UriFormatException OrElse TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is NotSupportedException Then
                Return LocalizationService.T("Die Server-URL ist ungültig. Sie muss mit http:// oder https:// beginnen.")
            End If

            Dim request = TryCast(ex, HttpRequestException)
            If request Is Nothing Then Return ""
            Dim socket = FindInner(Of SocketException)(ex)
            Select Case request.HttpRequestError
                Case HttpRequestError.NameResolutionError
                    Return LocalizationService.T("Der Servername wurde nicht gefunden. Bitte die Schreibweise der Server-URL und die Netzwerkverbindung prüfen.")
                Case HttpRequestError.SecureConnectionError
                    Return SecureConnectionReason(FindInner(Of AuthenticationException)(ex))
                Case HttpRequestError.ConnectionError
                    If socket IsNot Nothing AndAlso socket.SocketErrorCode = SocketError.ConnectionRefused Then
                        Return LocalizationService.T("Der Server lehnt die Verbindung ab. Bitte den Port in der Server-URL prüfen und ob der Dienst auf dem Server läuft.")
                    End If
                    Return UnreachableText()
                Case HttpRequestError.ResponseEnded
                    Return ClosedText()
            End Select
            If socket IsNot Nothing AndAlso socket.SocketErrorCode = SocketError.ConnectionReset Then Return ClosedText()
            Return ""
        End Function

        Private Shared Function SecureConnectionReason(failure As AuthenticationException) As String
            Dim detail = If(failure?.Message, "")
            If detail.Contains("RemoteCertificateNameMismatch", StringComparison.Ordinal) Then
                Return LocalizationService.T("Das Zertifikat des Servers gilt für einen anderen Namen. Bitte in der Server-URL den Namen aus dem Zertifikat verwenden.")
            End If
            ' Vor der allgemeinen Kette: ein eigenes Zertifikat, das abgelaufen ist, meldet beides.
            If detail.Contains("NotTimeValid", StringComparison.Ordinal) Then
                Return LocalizationService.T("Das Zertifikat des Servers ist abgelaufen oder noch nicht gültig. Bitte das Zertifikat erneuern und das Datum dieses Rechners prüfen.")
            End If
            If detail.Contains("UntrustedRoot", StringComparison.Ordinal) OrElse detail.Contains("PartialChain", StringComparison.Ordinal) Then
                Return LocalizationService.T("Dieser Rechner vertraut dem Zertifikat des Servers nicht. Bitte das Zertifikat oder seine Zertifizierungsstelle im System als vertrauenswürdig eintragen.")
            End If
            Return LocalizationService.T("Es kam keine sichere Verbindung zustande. Bitte prüfen, ob der Port stimmt und ob der Server https:// oder nur http:// anbietet.")
        End Function

        Private Shared Function UnreachableText() As String
            Return LocalizationService.T("Der Server ist nicht erreichbar. Bitte prüfen, ob er läuft und ob dieser Rechner mit seinem Netzwerk verbunden ist.")
        End Function

        Private Shared Function ClosedText() As String
            Return LocalizationService.T("Der Server hat die Verbindung ohne Antwort beendet. Bitte prüfen, ob die Server-URL mit https:// beginnen muss.")
        End Function

        Private Shared Function FindInner(Of T As Exception)(ex As Exception) As T
            Dim current = ex
            While current IsNot Nothing
                Dim match = TryCast(current, T)
                If match IsNot Nothing Then Return match
                current = current.InnerException
            End While
            Return Nothing
        End Function

    End Class

End Namespace
