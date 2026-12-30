Imports System
Imports System.Net.Http
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Ein Geheimnis (Immich-Schluessel, App-Passwort der Nextcloud) zusammen mit dem Server, fuer den
    ''' es eingetragen wurde. Wird die Server-URL auf einen anderen Server geaendert, bleibt das
    ''' Geheimnis gespeichert, gilt dort aber nicht (<see cref="IsHeldBack"/>): es wird nicht gesendet
    ''' und nicht angezeigt, bis die alte Adresse wieder dasteht oder ein neues eingetragen ist.
    '''
    ''' <para>EIN SERVER IST SCHEMA, RECHNERNAME UND PORT (<see cref="OriginOf"/>). Auch der Wechsel von
    ''' http auf https am selben Rechner ist ein anderer: dort kann ein anderer Dienst antworten, etwa
    ''' ein vorgeschalteter Proxy, und der Standardport wechselt mit. Der Pfad gehoert nicht dazu.</para>
    '''
    ''' Unveraenderlich: jede Aenderung gibt einen neuen Stand zurueck.
    ''' </summary>
    Public NotInheritable Class ServerCredential

        ''' <summary>Das Geheimnis selbst, auch wenn es fuer die jetzige Adresse nicht gilt.</summary>
        Public ReadOnly Property Secret As String
        ''' <summary>Der Server, zu dem es gehoert. Leer, solange noch keine gueltige Adresse eingetragen
        ''' war; dann gilt es fuer die erste gueltige.</summary>
        Public ReadOnly Property Server As String

        Private Sub New(secret As String, server As String)
            Me.Secret = If(secret, "")
            Me.Server = If(server, "")
        End Sub

        ''' <summary>Der Stand aus den Einstellungen. Ohne Vermerk gehoert das Geheimnis zur
        ''' gespeicherten Adresse; so stehen alle Einstellungen da, in denen nichts zurueckgehalten
        ''' wird, auch die aus frueheren Fassungen.</summary>
        Public Shared Function FromSettings(secret As String, storedServer As String, address As String) As ServerCredential
            Return New ServerCredential(secret, If(String.IsNullOrWhiteSpace(storedServer), OriginOf(address), storedServer.Trim()))
        End Function

        ''' <summary>Ein von Hand eingetragenes Geheimnis gilt fuer die Adresse, die dabei dasteht.</summary>
        Public Shared Function Entered(secret As String, address As String) As ServerCredential
            Return New ServerCredential(secret, OriginOf(address))
        End Function

        ''' <summary>Der Stand nach einer geaenderten Adresse: nur ein noch keinem Server zugeordnetes
        ''' Geheimnis bekommt dabei einen.</summary>
        Public Function WithAddress(address As String) As ServerCredential
            If Server.Length > 0 Then Return Me
            Dim origin = OriginOf(address)
            Return If(origin.Length = 0, Me, New ServerCredential(Secret, origin))
        End Function

        ''' <summary>Gibt es ein Geheimnis, das fuer einen anderen Server als diese Adresse eingetragen
        ''' wurde?</summary>
        Public Function IsHeldBack(address As String) As Boolean
            Return Not String.IsNullOrWhiteSpace(Secret) AndAlso Server.Length > 0 AndAlso
                   Not String.Equals(Server, OriginOf(address), StringComparison.Ordinal)
        End Function

        ''' <summary>Das Geheimnis, wenn es fuer diese Adresse gilt, sonst leer.</summary>
        Public Function ValueFor(address As String) As String
            Return If(IsHeldBack(address), "", Secret)
        End Function

        ''' <summary>Der Vermerk fuer die Einstellungen: nur gesetzt, solange das Geheimnis zu einem
        ''' anderen Server gehoert als die gespeicherte Adresse.</summary>
        Public Function StoredServerFor(address As String) As String
            Return If(IsHeldBack(address), Server, "")
        End Function

        ''' <summary>Schema, Rechnername und Port in einheitlicher Schreibweise, ohne Standardport, etwa
        ''' "http://nas:2283". Leer bei allem, was keine Adresse mit http oder https ist.</summary>
        Public Shared Function OriginOf(address As String) As String
            If String.IsNullOrWhiteSpace(address) Then Return ""
            Dim parsed As Uri = Nothing
            If Not Uri.TryCreate(address.Trim(), UriKind.Absolute, parsed) Then Return ""
            Return OriginOf(parsed)
        End Function

        ''' <summary>Dasselbe fuer eine fertige Adresse, etwa die einer Anfrage.</summary>
        Public Shared Function OriginOf(address As Uri) As String
            If address Is Nothing OrElse Not address.IsAbsoluteUri Then Return ""
            If address.Scheme <> Uri.UriSchemeHttp AndAlso address.Scheme <> Uri.UriSchemeHttps Then Return ""
            ' IdnHost laesst bei IPv6 die eckigen Klammern weg, Host nicht.
            Dim host = If(address.HostNameType = UriHostNameType.IPv6, address.Host, address.IdnHost).ToLowerInvariant()
            If host.Length = 0 Then Return ""
            Return address.Scheme & "://" & host &
                   If(address.IsDefaultPort, "", ":" & address.Port.ToString(Globalization.CultureInfo.InvariantCulture))
        End Function
    End Class

    ''' <summary>Laesst nur Anfragen an den Server durch, dessen Zugangsdaten der HttpClient traegt.
    ''' Client und Adresse eines Abrufs entstehen nacheinander aus den Einstellungen; aendert sich die
    ''' Server-URL dazwischen, ginge das alte Geheimnis sonst an den neuen Server. Eine Adresse ohne
    ''' http oder https geht durch: sie scheitert darunter mit der gewohnten Meldung.</summary>
    Friend NotInheritable Class CredentialServerGuardHandler
        Inherits DelegatingHandler

        Private ReadOnly _origin As String

        Public Sub New(address As String, inner As HttpMessageHandler)
            MyBase.New(inner)
            _origin = ServerCredential.OriginOf(address)
        End Sub

        Protected Overrides Function SendAsync(request As HttpRequestMessage, cancellationToken As CancellationToken) As Task(Of HttpResponseMessage)
            Dim target = ServerCredential.OriginOf(request.RequestUri)
            If target.Length > 0 AndAlso Not String.Equals(target, _origin, StringComparison.Ordinal) Then
                Return Task.FromException(Of HttpResponseMessage)(
                    New HttpRequestException(LocalizationService.T("Abruf abgebrochen: Die Zugangsdaten gehören zu einem anderen Server.")))
            End If
            Return MyBase.SendAsync(request, cancellationToken)
        End Function
    End Class

End Namespace
