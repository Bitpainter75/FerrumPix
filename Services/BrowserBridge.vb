Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.WebSockets
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.ApplicationLifetimes
Imports Avalonia.Platform
Imports Avalonia.Threading

Namespace Services

    ''' <summary>
    ''' Die Anwendung im Browser, ohne X-Server und ohne fremde Uebertragungsschicht: sie zeichnet
    ''' ohne Bildschirm, und diese Klasse bringt die fertigen Bilder ueber einen WebSocket in ein
    ''' Canvas und die Eingaben von dort zurueck.
    '''
    ''' <para>DREI TEILE, je eine Teildatei: hier der Webserver, die Anmeldung und die Verbindung,
    ''' <c>BrowserBridgeFrames.vb</c> holt die Bilder der Fenster ab, vergleicht sie mit dem zuletzt
    ''' gesendeten Stand und kodiert, was sich geaendert hat, <c>BrowserBridgeInput.vb</c> setzt
    ''' Maus und Tastatur des Browsers in Eingaben der Fenster um.</para>
    '''
    ''' <para>EIN BROWSER ZUR ZEIT. Verbindet sich ein zweiter, loest er den ersten ab: es gibt eine
    ''' Sitzung mit einer Fenstergroesse, und zwei Tabs wuerden sich darum streiten.</para>
    '''
    ''' <para>ZUGANG IN DREI STUFEN. Erstens die Adresse: ab Werk nur der eigene Rechner
    ''' (127.0.0.1). Die Bruecke spricht nur HTTP, unverschluesselt; ueber den eigenen Rechner
    ''' hinaus gibt es sie deshalb nur hinter einem Reverse Proxy, der verschluesselt, oder fuer
    ''' Absender im Heimnetz, beides nur auf ausdrueckliche Zusage
    ''' (<see cref="ReadOptions"/>). Zweitens die Anmeldung, in jeder Betriebsart Pflicht: ein
    ''' Browser ohne Sitzung bekommt nur das Anmeldefenster als eigene Seite und nach der Anmeldung
    ''' ein Sitzungs-Cookie (BrowserBridgeSessions.vb); ist noch kein Kennwort gesetzt, statt
    ''' dessen die Anmeldung mit dem Startkennwort samt sofortigem Wechsel (am eigenen Rechner
    ''' ohne Startkennwort die offene Einrichtung, BrowserBridgeInitialPassword.vb), und sonst nichts. Drittens die Verbindung: jede ausgelieferte
    ''' Seite traegt eine einmalige Kennung, und der WebSocket nimmt nur eine Verbindung an, die
    ''' diese Kennung vorzeigt und deren Herkunft die eigene Seite ist. Ohne die dritte Stufe
    ''' koennte jede fremde Webseite im selben Browser die Anwendung fernbedienen.</para>
    '''
    ''' <para>DAS KENNWORT ist das des Anmeldefensters der Anwendung (AppLockService), gespeichert
    ''' als Hash in den Einstellungen. Mitgeben laesst es sich beim Start nicht (mehr); die
    ''' frueheren Angaben dafuer werden nur noch im Protokoll genannt
    ''' (<see cref="RetiredSettings"/>). Die Texte der Seite setzt der Server beim Ausliefern in
    ''' der Sprache der Anwendung ein.</para>
    ''' </summary>
    Partial Public NotInheritable Class BrowserBridge

        ''' <summary>Startparameter, der die Anwendung ohne Bildschirm startet und die Bruecke
        ''' einschaltet.</summary>
        Public Const StartSwitch As String = "--browser"

        ''' <summary>Startparameter fuer Adresse und Port, etwa <c>--browser-bind=0.0.0.0:14500</c>.</summary>
        Public Const BindSwitch As String = "--browser-bind="

        ''' <summary>Adresse und Port, etwa <c>0.0.0.0:14500</c>.</summary>
        Public Const BindVariable As String = "FERRUMPIX_BROWSER_BIND"

        ''' <summary>Angaben, die frueher Kennwort und Benutzernamen beim Start mitgaben. Sie
        ''' werden nicht mehr gelesen: das Kennwort legt der erste Browser fest und aendert sich nur
        ''' in den Einstellungen, einen Benutzernamen gibt es ohne vorgegebenes Kennwort nicht. Ist
        ''' eine davon noch gesetzt, steht beim Start eine Zeile im Protokoll, und die Anwendung
        ''' startet trotzdem (<see cref="RetiredSettings"/>).</summary>
        Private Shared ReadOnly RetiredVariables As String() =
            {"FERRUMPIX_BROWSER_PASSWORD", "FERRUMPIX_BROWSER_PASSWORD_FILE", "FERRUMPIX_BROWSER_USER"}

        Private Shared ReadOnly RetiredSwitches As String() = {"--browser-password=", "--browser-user="}

        ''' <summary>Auf "1" gesetzt, darf die Bruecke an allen Adressen lauschen, mit oder ohne
        ''' Kennwort. Das ist fuer den Behaelter gedacht: darin muss sie an allen Adressen lauschen,
        ''' damit die Portweiterleitung sie erreicht, und nach aussen gibt erst die Weiterleitung
        ''' den Port frei. Angenommen werden dann nur Anfragen, die der Browser an den eigenen
        ''' Rechner gerichtet hat (127.0.0.1 oder localhost), siehe <see cref="IsLoopbackHost"/>.</summary>
        Public Const LocalForwardVariable As String = "FERRUMPIX_BROWSER_LOCAL_FORWARD"

        ''' <summary>Startparameter: vor der Bruecke steht ein Reverse Proxy, der verschluesselt.
        ''' Ohne diese Zusage (oder <see cref="TlsProxyVariable"/> auf "1") lauscht die Bruecke an
        ''' keiner Adresse ausser der eigenen, siehe <see cref="ReadOptions"/>.</summary>
        Public Const TlsProxySwitch As String = "--browser-tls-proxy"

        Public Const TlsProxyVariable As String = "FERRUMPIX_BROWSER_TLS_PROXY"

        ''' <summary>Startparameter: die Adressen, von denen aus der Proxy die Bruecke anspricht,
        ''' mit Komma getrennt. Noetig, wenn der Proxy auf einem ANDEREN Rechner steht; einer auf
        ''' demselben Rechner kommt ueber 127.0.0.1 und gilt ohne Angabe. Siehe
        ''' <see cref="IsTrustedSender"/>.</summary>
        Public Const ProxyAddressSwitch As String = "--browser-proxy-address="

        Public Const ProxyAddressVariable As String = "FERRUMPIX_BROWSER_PROXY_ADDRESS"

        ''' <summary>Startparameter: unverschluesselt im Heimnetz. Die Bruecke darf dann an einer
        ''' Adresse im Netz lauschen, ohne Proxy, nimmt aber nur Anfragen von PRIVATEN Absendern an
        ''' (<see cref="IsPrivateAddress"/>). Schliesst die beiden anderen
        ''' Zusagen aus, siehe <see cref="ReadOptions"/>.</summary>
        Public Const AllowHttpSwitch As String = "--browser-allow-http"

        Public Const AllowHttpVariable As String = "FERRUMPIX_BROWSER_ALLOW_HTTP"

        Private Const DefaultBind As String = "127.0.0.1:14500"

        ''' <summary>Der Pfad fuer die Gesundheitspruefung des Behaelters. Er antwortet immer nur
        ''' mit "ok", ohne Anmeldung und auf jedem Weg, auch am Proxy vorbei: die Pruefung laeuft im
        ''' Behaelter selbst gegen 127.0.0.1 und schickt keinen Kopf des Proxys mit. Er gibt nichts
        ''' preis, was nicht schon die offene Verbindung verraet, und alle anderen Pfade bleiben
        ''' hinter Weg und Anmeldung.</summary>
        Friend Const HealthRoute As String = "/health"

        Private Const PageAsset As String = "avares://FerrumPix/Assets/BrowserBridge/index.html"

        ''' <summary>Die Stelle in der Seite, an der die Kennung der Verbindung eingesetzt wird.</summary>
        Private Const TokenPlaceholder As String = "__FERRUMPIX_TOKEN__"

        ''' <summary>So viele Kennungen bleiben gueltig. Jedes Laden der Seite erzeugt eine neue;
        ''' die aelteste faellt dann heraus.</summary>
        Private Const MaxTokens As Integer = 16

        ''' <summary>Eine Nachricht des Browsers ist ein kurzer JSON-Text. Was groesser ist, ist
        ''' keine Eingabe.</summary>
        Private Const MaxMessageBytes As Integer = 64 * 1024

        Private Shared _listener As HttpListener
        Private Shared _client As WebSocket
        Private Shared ReadOnly ClientLock As New Object()
        Private Shared ReadOnly SendGate As New SemaphoreSlim(1, 1)
        Private Shared _pageText As String
        Private Shared _loopbackHostOnly As Boolean
        Private Shared _tlsProxy As Boolean
        Private Shared _trustEverySender As Boolean
        Private Shared _proxyAddresses As IReadOnlyList(Of IPAddress) = Array.Empty(Of IPAddress)()
        Private Shared _allowHttp As Boolean
        Private Shared ReadOnly Tokens As New List(Of String)()

        ''' <summary>Abgewiesene Absender, die schon im Protokoll stehen. Jeder nur einmal, damit ein
        ''' Rechner, der es immer wieder versucht, das Protokoll nicht fuellt.</summary>
        Private Shared ReadOnly LoggedRefusals As New HashSet(Of String)(StringComparer.Ordinal)
        Private Const MaxLoggedRefusals As Integer = 64

        ''' <summary>Nur fuer den Pruefstand: ersetzt die Absenderadresse jeder Verbindung. Ein echter
        ''' Absender aus dem Internet oder einem fremden Netz laesst sich dort nicht herstellen, die
        ''' Pruefung spricht die Bruecke immer ueber 127.0.0.1 an. Nothing heisst: die echte Adresse
        ''' gilt.</summary>
        Friend Shared TestSender As IPAddress

        ''' <summary>Woher die Liste der offenen Fenster kommt. Ab Werk aus der Anwendung; der
        ''' Pruefstand setzt ein eigenes Fenster ein, weil er keine Anwendung startet.</summary>
        Friend Shared WindowSource As Func(Of IReadOnlyList(Of Window)) = AddressOf ApplicationWindows

        Private Sub New()
        End Sub

        ''' <summary>Laeuft die Anwendung im Browser? Dann fuellt das Hauptfenster den Tab und
        ''' gehoert dem Browser: Fensterknoepfe, Verschieben, Groesse ziehen und der Doppelklick
        ''' auf die Kopfleiste haben dort nichts zu bedeuten, und Lage und Groesse des Fensters
        ''' werden nicht in die Einstellungen geschrieben, sonst kaeme das Fenster beim naechsten
        ''' gewoehnlichen Start in der Groesse des Tabs wieder.
        '''
        ''' Gesetzt nur beim Start ueber den Schalter, nicht vom Pruefstand, der die Bruecke an
        ''' einem Testfenster betreibt.</summary>
        Public Shared Property IsActive As Boolean

        Public Shared Function IsRequested(args As String()) As Boolean
            Return args IsNot Nothing AndAlso
                   args.Any(Function(a) String.Equals(a, StartSwitch, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Ob ein Startparameter der Bruecke gehoert. Die Anwendung selbst bekommt diese
        ''' nicht zu sehen, sie hielte den ersten sonst fuer eine Datei.</summary>
        Public Shared Function IsOwnArgument(argument As String) As Boolean
            If argument Is Nothing Then Return False
            Return String.Equals(argument, StartSwitch, StringComparison.OrdinalIgnoreCase) OrElse
                   argument.StartsWith(StartSwitch & "-", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Startet Webserver und Bildabholung. Adresse und Zusagen kommen aus den
        ''' Startparametern, ersatzweise aus der Umgebung. Gerufen, sobald das Toolkit steht.</summary>
        Public Shared Sub Start(args As String())
            Dim problem As String = Nothing
            Dim options = ReadOptions(args, problem)
            If options Is Nothing Then Throw New InvalidOperationException(problem)
            IsActive = True
            LimitImageSmoothing()
            For Each retired In RetiredSettings(args)
                Dim line = $"{retired} is no longer read: the first browser that opens the page sets the password, and it changes only in Settings, Access & users."
                Console.Out.WriteLine("FerrumPix in the browser: " & line)
                DiagnosticLogService.LogAlways("BrowserBridge", line)
            Next
            ' Erst die einmalige Uebernahme des alten gemeinsamen Kennworts, dann der Notweg: in
            ' umgekehrter Reihenfolge braechte die Uebernahme das eben geloeschte Kennwort zurueck.
            AppLockService.MigrateOwnerPassword()
            ' Der Notweg fuer das Kennwort des Eigentuemers, vor der Sperre beim Start: danach zeigt
            ' die Seite die Einrichtung fuer den bestehenden Namen (AppLockService.ResetOwnerPassword).
            Dim resetLine = AppLockService.ResetOwnerPassword(IsResetAdminRequested(args))
            If resetLine IsNot Nothing Then
                Console.Out.WriteLine("FerrumPix in the browser: " & resetLine)
                DiagnosticLogService.LogAlways("BrowserBridge", resetLine)
            End If
            ' Das Startkennwort erst nach dem Notweg: der leert den Vermerk, dass es verbraucht ist.
            AppLockService.SetInitialCredentials(Environment.GetEnvironmentVariable(InitialUserVariable),
                                                 Environment.GetEnvironmentVariable(InitialPasswordVariable))
            Start(options)
        End Sub

        ''' <summary>Startparameter fuer den Notweg: loescht beim Start einmal das Kennwort des
        ''' Eigentuemers (Administrator), wenn er es vergessen hat und keine Nachricht ankommt.</summary>
        Public Const ResetAdminSwitch As String = "--browser-reset-admin-password"

        ''' <summary>Dasselbe als Umgebung, auf "1" gesetzt (Behaelter).</summary>
        Public Const ResetAdminVariable As String = "FERRUMPIX_RESET_ADMIN_PASSWORD"

        Friend Shared Function IsResetAdminRequested(args As String()) As Boolean
            Return Environment.GetEnvironmentVariable(ResetAdminVariable) = "1" OrElse
                   (args IsNot Nothing AndAlso args.Any(Function(a) String.Equals(a, ResetAdminSwitch, StringComparison.OrdinalIgnoreCase)))
        End Function

        ''' <summary>Welche der frueheren Angaben fuer Kennwort und Benutzernamen noch gesetzt sind,
        ''' als Startparameter oder in der Umgebung. Sie wirken nicht mehr; die Liste dient nur der
        ''' Zeile im Protokoll.</summary>
        Friend Shared Function RetiredSettings(args As String()) As IReadOnlyList(Of String)
            Dim found As New List(Of String)()
            For Each variable In RetiredVariables
                If Not String.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)) Then found.Add(variable)
            Next
            For Each switch In RetiredSwitches
                If args IsNot Nothing AndAlso args.Any(Function(a) a IsNot Nothing AndAlso a.StartsWith(switch, StringComparison.OrdinalIgnoreCase)) Then
                    found.Add(switch.TrimEnd("="c))
                End If
            Next
            Return found
        End Function

        ''' <summary>Prueft die Angaben fuer die Bruecke, bevor irgendetwas startet. Nothing heisst
        ''' in Ordnung, sonst steht hier der Satz fuer die Konsole. Main ruft das vor dem Aufbau
        ''' des Toolkits: eine falsche Adresse soll mit einer Zeile enden und nicht mit einer
        ''' Aufrufkette mitten im Start.</summary>
        Public Shared Function CheckArguments(args As String()) As String
            Dim problem As String = Nothing
            ReadOptions(args, problem)
            Return problem
        End Function

        Private Shared Function Setting(args As String(), prefix As String, variable As String) As String
            Dim argument = args?.FirstOrDefault(Function(a) a IsNot Nothing AndAlso a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            If argument IsNot Nothing Then Return argument.Substring(prefix.Length)
            Return Environment.GetEnvironmentVariable(variable)
        End Function

        ''' <summary>Was fuer einen Lauf der Bruecke feststeht: wo sie lauscht und unter welcher
        ''' Zusage sie ueber den eigenen Rechner hinaus erreichbar ist. Ein Kennwort gehoert nicht
        ''' dazu: es ist immer Pflicht und steht in den Einstellungen.</summary>
        Friend NotInheritable Class BridgeOptions
            Public Host As String = "127.0.0.1"
            Public Port As Integer = 14500
            Public LocalForward As Boolean
            Public TlsProxy As Boolean
            Public AllowHttp As Boolean
            Public ProxyAddresses As New List(Of IPAddress)()

            Public ReadOnly Property IsLoopback As Boolean
                Get
                    Return Host = "127.0.0.1" OrElse String.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase)
                End Get
            End Property
        End Class

        ''' <summary>Liest Adresse und Zusagen aus Startparametern und Umgebung und prueft sie.
        ''' Liefert Nothing und den Grund in <paramref name="problem"/>, wenn etwas nicht stimmt.
        ''' Ein Kennwort verlangt hier keine Zusage mehr: ohne gespeichertes Kennwort zeigt die
        ''' Bruecke in jeder Betriebsart nur die Einrichtung (BrowserBridgeSessions.vb).
        '''
        ''' <para>DIE VERBINDUNG IST UNVERSCHLUESSELT. Die Bruecke spricht nur HTTP, und die
        ''' Anmeldung schickt das Kennwort dabei lesbar mit, danach jede Anfrage das Cookie.
        ''' Im eigenen Rechner bleibt das unter sich. Ueber ein Netz kann es jeder mitlesen, der an
        ''' der Leitung sitzt, samt allem, was ueber die Verbindung geht. Eine Adresse ausser der
        ''' eigenen gibt es deshalb nur unter einer von zwei Zusagen:</para>
        '''
        ''' <para><see cref="LocalForwardVariable"/>: der Port ist nur am eigenen Rechner
        ''' freigegeben (Behaelter). Angenommen wird dann nur, was der Browser an 127.0.0.1 oder
        ''' localhost gerichtet hat.</para>
        '''
        ''' <para><see cref="TlsProxySwitch"/>: davor steht ein Reverse Proxy, der verschluesselt.
        ''' Angenommen wird dann nur, was VOM PROXY KOMMT (<see cref="IsTrustedSender"/>: vom
        ''' eigenen Rechner oder von einer mit <see cref="ProxyAddressSwitch"/> genannten Adresse)
        ''' und was er als verschluesselt angenommen kennzeichnet (X-Forwarded-Proto: https). Wer
        ''' den Port am Proxy vorbei aufruft, wird abgewiesen, BEVOR er das Anmeldefenster zu sehen
        ''' bekommt. Lauscht die Bruecke dabei an einer Adresse im Netz, muss die Adresse des Proxys
        ''' genannt sein.</para>
        '''
        ''' <para><see cref="AllowHttpSwitch"/>: bewusst unverschluesselt im Heimnetz. Angenommen
        ''' wird dann nur, was von einer privaten Adresse kommt (<see cref="IsPrivateAddress"/>).
        ''' Zusammen mit einer der beiden anderen Zusagen startet die Bruecke nicht.</para></summary>
        Friend Shared Function ReadOptions(args As String(), ByRef problem As String) As BridgeOptions
            problem = Nothing
            Dim options As New BridgeOptions With {
                .LocalForward = Environment.GetEnvironmentVariable(LocalForwardVariable) = "1",
                .TlsProxy = Environment.GetEnvironmentVariable(TlsProxyVariable) = "1" OrElse
                            (args IsNot Nothing AndAlso args.Any(Function(a) String.Equals(a, TlsProxySwitch, StringComparison.OrdinalIgnoreCase))),
                .AllowHttp = Environment.GetEnvironmentVariable(AllowHttpVariable) = "1" OrElse
                             (args IsNot Nothing AndAlso args.Any(Function(a) String.Equals(a, AllowHttpSwitch, StringComparison.OrdinalIgnoreCase)))}

            Dim bind = Setting(args, BindSwitch, BindVariable)
            If String.IsNullOrWhiteSpace(bind) Then bind = DefaultBind
            bind = bind.Trim()
            Dim separator = bind.LastIndexOf(":"c)
            If separator <= 0 OrElse separator = bind.Length - 1 Then
                problem = $"The address ""{bind}"" needs a host and a port, for example 127.0.0.1:14500 ({BindSwitch} or {BindVariable})."
                Return Nothing
            End If
            options.Host = bind.Substring(0, separator)
            Dim portText = bind.Substring(separator + 1)
            If Not Integer.TryParse(portText, Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture, options.Port) OrElse
               options.Port < 1 OrElse options.Port > 65535 Then
                problem = $"""{portText}"" is not a port. It has to be a number from 1 to 65535 ({BindSwitch} or {BindVariable})."
                Return Nothing
            End If

            Dim proxyAddresses = Setting(args, ProxyAddressSwitch, ProxyAddressVariable)
            If Not String.IsNullOrWhiteSpace(proxyAddresses) Then
                For Each part In proxyAddresses.Split(","c, StringSplitOptions.RemoveEmptyEntries Or StringSplitOptions.TrimEntries)
                    Dim address As IPAddress = Nothing
                    If Not IPAddress.TryParse(part, address) Then
                        problem = $"""{part}"" is not an IP address ({ProxyAddressSwitch} or {ProxyAddressVariable})."
                        Return Nothing
                    End If
                    options.ProxyAddresses.Add(address)
                Next
                If Not options.TlsProxy Then
                    problem = $"The address of a proxy only means something together with {TlsProxySwitch}."
                    Return Nothing
                End If
            End If

            ' Unverschluesselt im Heimnetz. Die beiden anderen Zusagen schliessen das aus: hinter dem
            ' Proxy zaehlt nur, was er als verschluesselt kennzeichnet, und ein Kopf
            ' X-Forwarded-Proto vom Heimnetz aus waere dann wieder ein Weg am Proxy vorbei; "nur am
            ' eigenen Rechner freigegeben" sagt das Gegenteil von "erreichbar im Heimnetz". Statt
            ' einer still gewinnenden Angabe gibt es eine Zeile, die den Widerspruch nennt.
            If options.AllowHttp Then
                If options.TlsProxy Then
                    problem = $"{AllowHttpSwitch} and {TlsProxySwitch} exclude each other: behind the proxy only encrypted requests are accepted. " &
                              $"Use the proxy, or {AllowHttpSwitch} without it."
                    Return Nothing
                End If
                If options.LocalForward Then
                    problem = $"{AllowHttpSwitch} opens FerrumPix to the home network, {LocalForwardVariable}=1 promises that the port is only open on this computer. Set only one of them."
                    Return Nothing
                End If
                ' Ein Kennwort verlangt hier keine Zusage mehr: ohne eines zeigt die Bruecke nur die
                ' Einrichtung, und danach haelt die Anmeldung jeden im Heimnetz und eine fremde
                ' Webseite, die ihren Namen auf die Adresse zeigen laesst, draussen.
                Return options
            End If

            ' Hinter einem Proxy ist die Bruecke von aussen erreichbar, gleich an welcher Adresse
            ' sie selbst lauscht: steht der Proxy auf demselben Rechner, ist das 127.0.0.1.
            If options.TlsProxy Then
                ' An einer Adresse im Netz erreicht JEDER den Port, nicht nur der Proxy. Die Bruecke
                ' muss dann wissen, welcher Absender der Proxy ist; ohne das wiese sie alle ab.
                If Not options.IsLoopback AndAlso Not options.LocalForward AndAlso options.ProxyAddresses.Count = 0 Then
                    problem = $"The address {bind} can be reached by every computer in the network, not only by the proxy. " &
                              $"Name the proxy with {ProxyAddressSwitch}, or use 127.0.0.1 when the proxy runs on this computer."
                    Return Nothing
                End If
                Return options
            End If
            If options.LocalForward Then Return options
            If options.IsLoopback Then Return options
            problem = $"The address {bind} can be reached from other computers, and the connection is not encrypted: " &
                      "password and everything shown would be readable on the network. " &
                      $"Put a reverse proxy with TLS in front and start with {TlsProxySwitch}, or stay on 127.0.0.1. " &
                      $"Inside a home network {AllowHttpSwitch} allows it without encryption."
            Return Nothing
        End Function

        ''' <summary>Fuer den Pruefstand: am eigenen Rechner, mit Anmeldung. Name und Kennwort
        ''' gelten nur fuer diesen Lauf (AppLockService.TestPasswordHash, TestUserName) und kommen
        ''' nicht in die Einstellungen; ohne Kennwort bleibt das gespeicherte, ohne eines also die
        ''' Einrichtung.</summary>
        Friend Shared Sub Start(bind As String, user As String, password As String)
            Dim separator = bind.LastIndexOf(":"c)
            If Not String.IsNullOrEmpty(password) Then
                AppLockService.TestUserName = If(user, "")
                AppLockService.TestPasswordHash = AppLockService.HashPassword(password)
            End If
            Start(New BridgeOptions With {
                .Host = bind.Substring(0, separator),
                .Port = Integer.Parse(bind.Substring(separator + 1), Globalization.CultureInfo.InvariantCulture)})
        End Sub

        Private Shared Sub Start(options As BridgeOptions)
            If _listener IsNot Nothing Then Return
            ' Die Sitzung beginnt gesperrt, und jeder Browser braucht eine Anmeldung. Ohne Kennwort
            ' gibt es nichts zu sperren; dann zeigt die Seite die Einrichtung.
            If IsActive Then AppLockService.LockAtStart()
            InstallSessionHooks()
            _tlsProxy = options.TlsProxy
            _loopbackHostOnly = options.LocalForward AndAlso Not options.TlsProxy AndAlso Not options.IsLoopback
            ' Im Behaelter kommt jede Anfrage von der Adresse der Portweiterleitung, gleich wer
            ' sie geschickt hat: der Absender sagt dort nichts. Die Zusage "nur am eigenen Rechner
            ' freigegeben" tritt an seine Stelle.
            _trustEverySender = options.LocalForward
            _proxyAddresses = options.ProxyAddresses.ToArray()
            _allowHttp = options.AllowHttp
            ' Die offene Einrichtung ohne Nachweis nur, wenn allein dieser Rechner die Seite
            ' erreicht (BrowserBridgeInitialPassword.vb).
            _openSetup = IsLocalOnly(options)
            Dim host = options.Host
            Dim port = options.Port
            Dim local = options.IsLoopback

            _pageText = LoadPage()
            Dim listener As New HttpListener()
            If local Then
                ' Beide Schreibweisen: der Listener ordnet eine Anfrage ueber ihren Host-Kopf zu,
                ' und der Browser schickt, was in der Adresszeile steht.
                listener.Prefixes.Add($"http://127.0.0.1:{port}/")
                listener.Prefixes.Add($"http://localhost:{port}/")
            ElseIf host = "0.0.0.0" OrElse host = "*" OrElse host = "+" Then
                listener.Prefixes.Add($"http://+:{port}/")
            Else
                listener.Prefixes.Add($"http://{host}:{port}/")
            End If
            ' DER LISTENER PRUEFT KEINE ANMELDUNG. Mit Basic schickte er dem Browser bei jeder
            ' Anfrage ohne Kopf WWW-Authenticate, und der Browser zeigte seinen eigenen Dialog. Die
            ' Anmeldung liegt jetzt in der Sitzung (BrowserBridgeSessions.vb); ein Werkzeug darf
            ' "Authorization: Basic" weiter selbst mitschicken, gelesen wird der Kopf dann dort.
            listener.AuthenticationSchemes = AuthenticationSchemes.Anonymous
            listener.Start()
            _listener = listener
            ' Die Zwischenablage der Anwendung bekommt den Weg zum Geraet des Browsers
            ' (BrowserBridgeClipboard.vb). Erst jetzt: scheitert der Start (Port belegt, Adresse
            ' fehlt), bleibt die Zwischenablage der Anwendung unberuehrt, statt einen
            ' Stellvertreter ohne Bruecke dahinter zu behalten.
            InstallClipboard()

            ' 0.0.0.0 ist die Adresse, an der gelauscht wird, keine, die ein Browser oeffnen kann.
            ' Die Zeile nennt deshalb, was in die Adresszeile gehoert; im Behaelter kann der Port
            ' draussen ein anderer sein, und hinter einem Proxy gilt dessen Adresse.
            Dim wildcard = Not local AndAlso (host = "0.0.0.0" OrElse host = "*" OrElse host = "+")
            If wildcard AndAlso _tlsProxy Then
                Console.Out.WriteLine($"FerrumPix in the browser: listening on port {port} for the HTTPS proxy; open the address of the proxy")
            ElseIf wildcard Then
                Console.Out.WriteLine($"FerrumPix in the browser: listening on port {port} on every network address; open http://<address of this computer>:{port}")
            Else
                Console.Out.WriteLine($"FerrumPix in the browser: http://{If(local, "127.0.0.1", host)}:{port}")
            End If
            If _allowHttp Then
                ' Im Protokoll des Behaelters (docker logs) steht damit bei jedem Start, dass der
                ' Zugang unverschluesselt ist und fuer wen.
                Const notice As String = "Unencrypted connection in the home network: only private addresses are accepted " &
                                         "(10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16, fc00::/7, fe80::/10, this computer). " &
                                         "Password and pictures are readable on the network; use HTTPS for access from outside."
                Console.Out.WriteLine(notice)
                DiagnosticLogService.LogAlways("BrowserBridge", notice)
            End If
            ' Was ohne Kennwort des Eigentuemers gilt (offene Einrichtung, Startkennwort, nur der
            ' Hinweis) und ob eine Angabe des Startkennworts stehen geblieben ist, deutlich im
            ' Protokoll (im Behaelter docker logs).
            For Each setupNotice In SetupNotices()
                Console.Out.WriteLine("FerrumPix in the browser: " & setupNotice)
                DiagnosticLogService.LogAlways("BrowserBridge", setupNotice)
            Next
            Dim ignored = Task.Run(AddressOf AcceptLoopAsync)
            Dispatcher.UIThread.Post(AddressOf StartFramePump)
        End Sub

        ''' <summary>Haelt Webserver und Bildabholung an. Fuer den Pruefstand, die Anwendung endet
        ''' mit dem Prozess.</summary>
        Friend Shared Sub [Stop]()
            ' Was noch an Stapeln beim Hochladen offen ist, kommt ins Protokoll, solange die
            ' Bruecke noch laeuft (danach schriebe es nur in die Datei).
            SecurityLog.FlushUploads(all:=True)
            StopFramePump()
            Dim listener = _listener
            _listener = Nothing
            Try
                listener?.Close()
            Catch
            End Try
            ReplaceClient(Nothing)
            SyncLock Tokens
                Tokens.Clear()
            End SyncLock
            SyncLock LoggedRefusals
                LoggedRefusals.Clear()
            End SyncLock
            TestSender = Nothing
            _allowHttp = False
            _tlsProxy = False
            _loopbackHostOnly = False
            _trustEverySender = False
            _proxyAddresses = Array.Empty(Of IPAddress)()
            _openSetup = False
            ForgetChangeTickets()
            AppLockService.SetInitialCredentials("", "")
            ResetSessions()
            AppLockService.TestPasswordHash = ""
            AppLockService.TestUserName = ""
            AppLockService.ClearAllFailures()
            ResetFileTransfers()
            RestoreClipboard()
            WindowSource = AddressOf ApplicationWindows
        End Sub

        Private Shared Function LoadPage() As String
            Using stream = AssetLoader.Open(New Uri(PageAsset)), reader As New StreamReader(stream, Encoding.UTF8)
                Return reader.ReadToEnd()
            End Using
        End Function

        Private Shared Function ApplicationWindows() As IReadOnlyList(Of Window)
            Dim desktop = TryCast(Application.Current?.ApplicationLifetime, IClassicDesktopStyleApplicationLifetime)
            If desktop Is Nothing Then Return Array.Empty(Of Window)()
            Return desktop.Windows
        End Function

        Private Shared Async Function AcceptLoopAsync() As Task
            Dim listener = _listener
            While listener IsNot Nothing AndAlso listener.IsListening
                Dim context As HttpListenerContext = Nothing
                Try
                    context = Await listener.GetContextAsync()
                Catch
                    ' Der Listener wurde geschlossen.
                    Return
                End Try
                Dim ignored = HandleContextAsync(context)
            End While
        End Function

        Private Shared Async Function HandleContextAsync(context As HttpListenerContext) As Task
            Try
                Dim path = context.Request.Url.AbsolutePath
                If path = HealthRoute Then
                    Dim healthy = Encoding.ASCII.GetBytes("ok")
                    context.Response.StatusCode = 200
                    context.Response.ContentType = "text/plain; charset=utf-8"
                    context.Response.Headers("Cache-Control") = "no-store"
                    context.Response.ContentLength64 = healthy.Length
                    Await context.Response.OutputStream.WriteAsync(healthy)
                    context.Response.Close()
                    Return
                End If
                If Not IsAcceptedRoute(context.Request) Then
                    LogRefusal(context.Request)
                    Dim hint = Encoding.UTF8.GetBytes(
                        If(_allowHttp, "FerrumPix only answers devices in the home network.",
                        If(_tlsProxy, "FerrumPix is only available through its encrypted address.",
                                      "FerrumPix is only available at 127.0.0.1 or localhost.")))
                    context.Response.StatusCode = 403
                    context.Response.ContentType = "text/plain; charset=utf-8"
                    context.Response.ContentLength64 = hint.Length
                    Await context.Response.OutputStream.WriteAsync(hint)
                    context.Response.Close()
                    Return
                End If
                If context.Request.IsWebSocketRequest AndAlso path = "/ws" Then
                    If Not IsOwnOrigin(context.Request) Then
                        context.Response.StatusCode = 403
                        context.Response.Close()
                        Return
                    End If
                    ' Ohne Sitzung (oder ohne Recht auf die volle Oberflaeche) keine Bilder und
                    ' keine Eingaben. Die Seite bekommt nur die Aufforderung, neu zu laden, und
                    ' damit das Anmeldefenster oder die Einrichtung.
                    Dim sessionKey = ValidSessionKey(context.Request)
                    If sessionKey IsNot Nothing AndAlso Not CanUseDesktop(SessionUser(sessionKey)) Then sessionKey = Nothing
                    Dim socketContext = Await context.AcceptWebSocketAsync(Nothing)
                    If sessionKey Is Nothing Then
                        Await SendRawAsync(socketContext.WebSocket, Encoding.UTF8.GetBytes("{""t"":""reload""}"), WebSocketMessageType.Text)
                        Try
                            socketContext.WebSocket.Abort()
                        Catch
                        End Try
                        Return
                    End If
                    Await RunClientAsync(socketContext.WebSocket, sessionKey)
                    Return
                End If
                ' Das Anmeldefenster: Anmelden, Abmelden und sein eines Bild, alles ohne Sitzung
                ' (BrowserBridgeSessions.vb).
                ' Die Wege der Anmeldung sprechen die Sprache dieses Browsers (zuletzt benutzte oder
                ' Accept-Language), nicht unbedingt die der Anwendung.
                If path = LoginRoute OrElse path = SetupRoute OrElse path = LogoutRoute OrElse path = ForgotRoute OrElse path = ResetRoute Then
                    ApplyRequestLanguage(context.Request, Nothing)
                End If
                If path = LoginRoute Then
                    Await HandleLoginAsync(context)
                    Return
                End If
                If path = SetupRoute Then
                    Await HandleSetupAsync(context)
                    Return
                End If
                If path = LogoutRoute Then
                    Await HandleLogoutAsync(context)
                    Return
                End If
                ' Kennwort vergessen: Anfrage, Seite und neues Kennwort, ohne Sitzung.
                If path = ForgotRoute Then
                    Await HandleForgotAsync(context)
                    Return
                End If
                If path = ResetRoute Then
                    Await HandleResetAsync(context)
                    Return
                End If
                If path = LoginImageRoute Then
                    Await ServeLoginImageAsync(context)
                    Return
                End If
                ' Das Symbol der Anwendung fuer den Tab, ebenfalls ohne Sitzung (BrowserBridgeIcons.vb).
                If IsIconRoute(path) Then
                    Await ServeIconAsync(context, path)
                    Return
                End If
                ' Dateien hinauf und hinunter, siehe BrowserBridgeFiles.vb. Beide pruefen die
                ' Anmeldung selbst, dazu die Kennung der Seite.
                If path = UploadRoute Then
                    Await HandleUploadAsync(context)
                    Return
                End If
                If path = DownloadRoute Then
                    Await HandleDownloadAsync(context)
                    Return
                End If
                ' Die Zwischenablage des Geraets, siehe BrowserBridgeClipboard.vb: Anmeldung und die
                ' Kennung der bedienenden Seite.
                If path = ClipboardRoute Then
                    Await HandleClipboardAsync(context)
                    Return
                End If
                ' Freigaben per Link (BrowserBridgeShares.vb): ohne Anmeldung und unabhaengig von der
                ' Sperre, nur mit dem Token im Pfad und gegebenenfalls dem Kennwort der Freigabe.
                If IsShareRoute(path) Then
                    Await HandleShareRouteAsync(context, path)
                    Return
                End If
                ' Die mobile Seite und ihre Schnittstelle (BrowserBridgeSessions.vb,
                ' HandleMobileRouteAsync): dieselbe Sitzung, dieselbe Pruefung.
                If IsMobileRoute(path) Then
                    Await HandleMobileRouteAsync(context, path)
                    Return
                End If

                If path <> "/" AndAlso path <> "/index.html" Then
                    context.Response.StatusCode = 404
                    context.Response.Close()
                    Return
                End If

                ' Ohne Sitzung nur das Anmeldefenster (ohne Kennwort die Einrichtung), und nie
                ' WWW-Authenticate: der Browser zeigte sonst seinen eigenen Dialog
                ' (BrowserBridgeSessions.vb). Die volle Oberflaeche nur, wem sie zusteht.
                Dim user = SignedInUser(context)
                If user IsNot Nothing AndAlso Not CanUseDesktop(user) Then
                    ' Angemeldet, aber kein Administrator: die volle Oberflaeche gibt es fuer ihn
                    ' nicht, nur die mobile Seite.
                    RedirectMobile(context, MobilePagePrefix)
                    Return
                End If
                If user Is Nothing Then
                    ApplyRequestLanguage(context.Request, Nothing)
                    ' "?view=mobile" waehlt die mobile Seite vor, wie ein Aufruf ueber /m/.
                    Dim mobileWanted = String.Equals(context.Request.QueryString("view"), "mobile", StringComparison.Ordinal)
                    Await ServeLoginPageAsync(context, mobile:=mobileWanted)
                    Return
                End If

                ' Die Texte der Seite entstehen beim Ausliefern, in der Sprache, die die Anwendung
                ' gerade spricht.
                Dim texts = Await Dispatcher.UIThread.InvokeAsync(Function() PageTextsJson())
                Dim page = Encoding.UTF8.GetBytes(_pageText.Replace(TokenPlaceholder, IssueToken(), StringComparison.Ordinal).
                                                            Replace(TextsPlaceholder, texts, StringComparison.Ordinal))
                ' Mit Sitzung zaehlen die 30 Tage des Cookies wieder von hier an.
                RefreshSessionCookie(context)
                ' Fuer Links aus dem Kontextmenue der Galerie: die Adresse dieses Browsers.
                RememberShareLinkBase(context.Request)
                context.Response.ContentType = "text/html; charset=utf-8"
                context.Response.Headers("Cache-Control") = "no-store"
                SetFullPageHeaders(context.Response)
                context.Response.ContentLength64 = page.Length
                Await context.Response.OutputStream.WriteAsync(page)
                context.Response.Close()
            Catch ex As Exception
                DiagnosticLogService.LogException("BrowserBridge.Request", ex)
                ' Ohne Antwort hielte der Browser die Anfrage offen, bis seine eigene Frist
                ' ablaeuft; abgebrochen erfaehrt er sofort, dass sie gescheitert ist.
                Try
                    context.Response.Abort()
                Catch
                End Try
            End Try
        End Function

        ''' <summary>Die Kopfzeilen der vollen Oberflaeche, wie die mobile Seite und das
        ''' Anmeldefenster sie tragen: keine fremde Seite darf sie in einen Rahmen laden
        ''' (frame-ancestors, X-Frame-Options), sonst liesse sie sich unsichtbar ueberlagern, und der
        ''' Angemeldete klickte, was die fremde Seite will. Die Richtlinie nennt bewusst NUR Rahmen,
        ''' Basisadresse und Formulare: Skript und Stil stehen in index.html eingebettet, ein
        ''' default-src legte die Seite still. WebSocket, Hochladen und Herunterladen haengen daran
        ''' nicht.</summary>
        Private Shared Sub SetFullPageHeaders(response As HttpListenerResponse)
            response.Headers("Content-Security-Policy") = "frame-ancestors 'none'; base-uri 'none'; form-action 'self'"
            response.Headers("X-Frame-Options") = "DENY"
            response.Headers("X-Content-Type-Options") = "nosniff"
            response.Headers("Referrer-Policy") = "no-referrer"
        End Sub

        ''' <summary>Eine neue Kennung fuer eine ausgelieferte Seite: 32 zufaellige Bytes.</summary>
        Private Shared Function IssueToken() As String
            Dim token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
            SyncLock Tokens
                Tokens.Add(token)
                If Tokens.Count > MaxTokens Then Tokens.RemoveAt(0)
            End SyncLock
            Return token
        End Function

        Private Shared Function IsKnownToken(token As String) As Boolean
            If String.IsNullOrEmpty(token) Then Return False
            Dim given = Encoding.ASCII.GetBytes(token)
            Dim known = False
            SyncLock Tokens
                For Each candidate In Tokens
                    If CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(candidate)) Then known = True
                Next
            End SyncLock
            Return known
        End Function

        ''' <summary>Die Herkunft der Seite, die den WebSocket oeffnet, muss dieser Server selbst
        ''' sein. Ein Browser schickt den Kopf immer mit und laesst ihn sich von keiner Seite
        ''' faelschen; eine fremde Seite scheitert deshalb hier.
        '''
        ''' <para>Als eigen gilt der Host-Kopf der Anfrage und, wenn eine eingetragen ist, der Name
        ''' der oeffentlichen Adresse (AppSettings.BrowserPublicAddress). NICHT X-Forwarded-Host:
        ''' den reichen nginx und der Proxy von DSM so durch, wie ihn der Absender mitschickt, er
        ''' ist also eine Angabe des Absenders und keine des Proxys. Caddy und DSM lassen den
        ''' Host-Kopf ohnehin stehen; ein Proxy, der ihn auf die innere Adresse umschreibt, braucht
        ''' die eingetragene Adresse.</para></summary>
        Friend Shared Function IsOwnOrigin(request As HttpListenerRequest) As Boolean
            Dim origin = request.Headers("Origin")
            If IsOwnOrigin(origin, request.Headers("Host")) Then Return True
            Dim configured = ConfiguredPublicAddress()
            Return configured IsNot Nothing AndAlso IsOwnOrigin(origin, New Uri(configured, UriKind.Absolute).Authority)
        End Function

        ''' <summary>Kommt die Anfrage ueber den Weg, der zugesagt ist? Am eigenen Rechner immer.
        ''' Mit der Zusage "nur am eigenen Rechner freigegeben" nur, wenn der Browser sie an
        ''' 127.0.0.1 oder localhost gerichtet hat. Hinter einem Proxy nur, wenn der sie als
        ''' verschluesselt angenommen kennzeichnet.</summary>
        Private Shared Function IsAcceptedRoute(request As HttpListenerRequest) As Boolean
            If _allowHttp Then Return IsPrivateAddress(SenderAddress(request))
            If _loopbackHostOnly Then Return IsLoopbackHost(request.Headers("Host"))
            If _tlsProxy Then
                Return IsTrustedSender(SenderAddress(request), _trustEverySender, _proxyAddresses) AndAlso
                       IsForwardedAsHttps(request.Headers("X-Forwarded-Proto"))
            End If
            Return True
        End Function

        ''' <summary>Die Absenderadresse der Verbindung, im Pruefstand ersetzbar
        ''' (<see cref="TestSender"/>).</summary>
        Private Shared Function SenderAddress(request As HttpListenerRequest) As IPAddress
            Dim replaced = TestSender
            If replaced IsNot Nothing Then Return replaced
            Return request.RemoteEndPoint?.Address
        End Function

        ''' <summary>Schreibt einen abgewiesenen Absender einmal ins Protokoll, samt dem, was die
        ''' Bruecke gesehen hat. Steht ein Proxy oder eine Portweiterleitung dazwischen, ist das
        ''' oft nicht die Adresse, die man erwartet (im Behaelter das Gateway des Docker-Netzes),
        ''' und ohne diese Zeile bliebe nur das Raten.</summary>
        Private Shared Sub LogRefusal(request As HttpListenerRequest)
            Dim sender = If(SenderAddress(request)?.ToString(), "unknown")
            SyncLock LoggedRefusals
                If LoggedRefusals.Count >= MaxLoggedRefusals OrElse Not LoggedRefusals.Add(sender) Then Return
            End SyncLock
            ' Als Sicherheitsereignis (SecurityLog), mit der Adresse der Verbindung: einem
            ' weitergereichten Kopf glaubt ein abgewiesener Weg nicht.
            SecurityLog.Refused(sender, request.Headers("Host"), If(request.Headers("X-Forwarded-Proto"), "none"))
        End Sub

        ''' <summary>Ob ein Absender im Heimnetz sitzt: eine private, eine Link-Local- oder die
        ''' eigene Adresse. Der Massstab fuer <see cref="AllowHttpSwitch"/>.
        '''
        ''' <para>IPv4: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 (RFC 1918), 127.0.0.0/8 und
        ''' 169.254.0.0/16. Link-Local gehoert dazu: solche Adressen leitet kein Router weiter, sie
        ''' kommen nur aus dem eigenen Netzabschnitt (etwa ein Rechner direkt am Kabel ohne DHCP).
        ''' NICHT dazu gehoert 100.64.0.0/10 (Carrier-Grade NAT): dahinter sitzen auch fremde
        ''' Kunden desselben Anbieters.</para>
        '''
        ''' <para>IPv6: ::1, fc00::/7 (Unique Local) und fe80::/10 (Link-Local). Eine globale
        ''' IPv6-Adresse ist auch im Heimnetz global und vom Internet nicht zu unterscheiden; ein
        ''' Geraet, das die Bruecke ueber seine globale Adresse anspricht, wird abgewiesen. Eine
        ''' IPv4-Adresse in IPv6-Schreibweise (::ffff:192.168.1.2) zaehlt als IPv4.</para></summary>
        Friend Shared Function IsPrivateAddress(address As IPAddress) As Boolean
            If address Is Nothing Then Return False
            If address.IsIPv4MappedToIPv6 Then address = address.MapToIPv4()
            Dim bytes = address.GetAddressBytes()
            If address.AddressFamily = System.Net.Sockets.AddressFamily.InterNetwork Then
                If bytes(0) = 10 OrElse bytes(0) = 127 Then Return True
                If bytes(0) = 172 AndAlso bytes(1) >= 16 AndAlso bytes(1) <= 31 Then Return True
                If bytes(0) = 192 AndAlso bytes(1) = 168 Then Return True
                Return bytes(0) = 169 AndAlso bytes(1) = 254
            End If
            If address.AddressFamily = System.Net.Sockets.AddressFamily.InterNetworkV6 Then
                If IPAddress.IsLoopback(address) Then Return True
                If (bytes(0) And &HFE) = &HFC Then Return True
                Return bytes(0) = &HFE AndAlso (bytes(1) And &HC0) = &H80
            End If
            Return False
        End Function

        ''' <summary>Kommt die Anfrage vom Proxy? Entschieden wird das an der ABSENDERADRESSE der
        ''' Verbindung, nicht an einem Kopf.
        '''
        ''' <para>X-Forwarded-Proto und X-Forwarded-Host kann jeder setzen, der den Port erreicht.
        ''' Sie sind eine Auskunft des Proxys und kein Nachweis, dass er es war: wer die Bruecke
        ''' direkt anspricht und die Koepfe selbst mitschickt, saehe sonst aus wie der Proxy. Die
        ''' Absenderadresse einer TCP-Verbindung laesst sich so nicht vortaeuschen. Den Koepfen
        ''' wird deshalb nur geglaubt, wenn sie von dort kommen, wo der Proxy steht: vom eigenen
        ''' Rechner, oder von einer der genannten Adressen.</para>
        '''
        ''' <para>Im Behaelter (<paramref name="trustEverySender"/>) traegt jede Verbindung die
        ''' Adresse der Portweiterleitung. Dort schuetzt allein, dass der Port nur am eigenen
        ''' Rechner freigegeben ist.</para></summary>
        Friend Shared Function IsTrustedSender(sender As IPAddress, trustEverySender As Boolean,
                                               proxyAddresses As IReadOnlyList(Of IPAddress)) As Boolean
            If trustEverySender Then Return True
            If sender Is Nothing Then Return False
            ' Eine IPv4-Adresse kann als IPv6-Schreibweise ankommen (::ffff:192.168.1.2).
            Dim address = If(sender.IsIPv4MappedToIPv6, sender.MapToIPv4(), sender)
            If IPAddress.IsLoopback(address) Then Return True
            If proxyAddresses Is Nothing Then Return False
            For Each proxy In proxyAddresses
                Dim known = If(proxy.IsIPv4MappedToIPv6, proxy.MapToIPv4(), proxy)
                If known.Equals(address) Then Return True
            Next
            Return False
        End Function

        Friend Shared Function IsForwardedAsHttps(forwardedProto As String) As Boolean
            If String.IsNullOrEmpty(forwardedProto) Then Return False
            ' Bei mehreren Proxys hintereinander steht je einer in der Liste; der erste Eintrag ist
            ' der Weg des Browsers.
            Dim first = forwardedProto.Split(","c)(0).Trim()
            Return String.Equals(first, "https", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der Name, unter dem der BROWSER die Seite kennt, NUR fuer die Anzeige eines Links
        ''' (Freigaben ohne eingetragene Adresse). Hinter einem Proxy steht er in X-Forwarded-Host,
        ''' wenn der Proxy den Host-Kopf auf die innere Adresse umschreibt. Den Kopf kann aber der
        ''' Absender selbst mitschicken, nginx und DSM reichen ihn durch; fuer keine Entscheidung
        ''' ueber Sicherheit und fuer keinen Link, der an einen anderen geht (die Mail zum
        ''' Zuruecksetzen nimmt nur die eingetragene Adresse, die Herkunft prueft IsOwnOrigin).</summary>
        Private Shared Function PublicHost(request As HttpListenerRequest) As String
            If _tlsProxy Then
                Dim forwarded = request.Headers("X-Forwarded-Host")
                If Not String.IsNullOrEmpty(forwarded) Then Return forwarded.Split(","c)(0).Trim()
            End If
            Return request.Headers("Host")
        End Function

        ''' <summary>Ob der Browser die Anfrage an den eigenen Rechner gerichtet hat. Ohne Kennwort
        ''' ist das ein Teil des Schutzes: eine fremde Seite kann ihren eigenen Namen auf
        ''' 127.0.0.1 zeigen lassen, dann stimmen Herkunft und Host ueberein, aber der Host ist ihr
        ''' Name und nicht der des eigenen Rechners.</summary>
        Friend Shared Function IsLoopbackHost(host As String) As Boolean
            If String.IsNullOrEmpty(host) Then Return False
            Dim name = host
            Dim portSeparator = name.LastIndexOf(":"c)
            If portSeparator > 0 AndAlso Not name.EndsWith("]", StringComparison.Ordinal) Then name = name.Substring(0, portSeparator)
            Return name = "127.0.0.1" OrElse name = "[::1]" OrElse
                   String.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
        End Function

        Friend Shared Function IsOwnOrigin(origin As String, host As String) As Boolean
            If String.IsNullOrEmpty(origin) OrElse String.IsNullOrEmpty(host) Then Return False
            Dim parsed As Uri = Nothing
            If Not Uri.TryCreate(origin, UriKind.Absolute, parsed) Then Return False
            Return String.Equals(parsed.Authority, host, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Verbindung eines Browsers. <paramref name="sessionKey"/> ist seine Sitzung
        ''' (leer ohne Kennwort); endet sie, wird er getrennt.</summary>
        Private Shared Async Function RunClientAsync(socket As WebSocket, sessionKey As String) As Task
            Dim accepted = False
            Try
                While socket.State = WebSocketState.Open
                    Dim text = Await ReceiveTextAsync(socket)
                    If text Is Nothing Then Exit While

                    Dim message As JsonElement
                    Using document = JsonDocument.Parse(text)
                        message = document.RootElement.Clone()
                    End Using

                    If Not accepted Then
                        If ReadString(message, "t") <> "hello" OrElse Not IsKnownToken(ReadString(message, "token")) Then
                            ' Die Seite ist aelter als dieser Lauf der Anwendung oder gar nicht
                            ' von hier. Eine echte Seite laedt sich daraufhin neu und bekommt, nach
                            ' der Anmeldung, eine frische Kennung.
                            Await SendRawAsync(socket, Encoding.UTF8.GetBytes("{""t"":""reload""}"), WebSocketMessageType.Text)
                            Exit While
                        End If
                        ' Zwischen dem Oeffnen und diesem hello kann die Sitzung geendet haben (Sperre,
                        ' Herabstufung, Abmelden) oder das Recht auf die volle Oberflaeche. Geprueft
                        ' wird, BEVOR der verbundene Browser abgeloest wird.
                        If Not CanUseDesktop(SessionUser(sessionKey)) Then
                            Await SendRawAsync(socket, Encoding.UTF8.GetBytes("{""t"":""reload""}"), WebSocketMessageType.Text)
                            Exit While
                        End If
                        accepted = True
                        ReplaceClient(socket)
                        _clientSessionKey = If(sessionKey, "")
                        ' Und noch einmal danach: ein Ende genau dazwischen fand in dieser Verbindung
                        ' noch nicht den Browser der Sitzung und trennte sie nicht.
                        If Not TouchClientSession() Then Exit While
                        ' Nur diese Seite darf an die Zwischenablage (BrowserBridgeClipboard.vb).
                        _clientToken = ReadString(message, "token")
                        ' Was vom abgeloesten Browser noch wartet, gehoert nicht in diese Sitzung.
                        ClearInput()
                        Dispatcher.UIThread.Post(Sub() OnClientConnected(message))
                    Else
                        ' Jede Eingabe zaehlt als Nutzung der Sitzung; ist sie inzwischen
                        ' abgelaufen oder beendet, kommt nichts mehr an.
                        If Not TouchClientSession() Then Exit While
                        EnqueueInput(message)
                    End If
                End While
            Catch ex As Exception When TypeOf ex Is WebSocketException OrElse TypeOf ex Is IOException OrElse
                                       TypeOf ex Is JsonException OrElse TypeOf ex Is OperationCanceledException
                ' Die Verbindung ist weg oder hat Unlesbares geschickt. Beides beendet sie.
            Catch ex As Exception
                DiagnosticLogService.LogException("BrowserBridge.Client", ex)
            Finally
                SyncLock ClientLock
                    If _client Is socket Then _client = Nothing
                End SyncLock
                Try
                    socket.Abort()
                    socket.Dispose()
                Catch
                End Try
            End Try
        End Function

        Private Shared Async Function ReceiveTextAsync(socket As WebSocket) As Task(Of String)
            Dim buffer(8191) As Byte
            Using collected As New MemoryStream()
                Do
                    Dim result = Await socket.ReceiveAsync(New ArraySegment(Of Byte)(buffer), CancellationToken.None)
                    If result.MessageType = WebSocketMessageType.Close Then Return Nothing
                    collected.Write(buffer, 0, result.Count)
                    If collected.Length > MaxMessageBytes Then Return Nothing
                    If result.EndOfMessage Then
                        If result.MessageType <> WebSocketMessageType.Text Then Return Nothing
                        Return Encoding.UTF8.GetString(collected.GetBuffer(), 0, CInt(collected.Length))
                    End If
                Loop
            End Using
        End Function

        Private Shared Sub ReplaceClient(socket As WebSocket)
            Dim previous As WebSocket
            SyncLock ClientLock
                previous = _client
                _client = socket
            End SyncLock
            If previous IsNot Nothing AndAlso previous IsNot socket Then
                Try
                    previous.Abort()
                Catch
                End Try
            End If
        End Sub

        Private Shared ReadOnly Property CurrentClient As WebSocket
            Get
                SyncLock ClientLock
                    Return _client
                End SyncLock
            End Get
        End Property

        ''' <summary>Schickt eine Nachricht an den verbundenen Browser. Ein WebSocket vertraegt nur
        ''' einen Sender zur Zeit, deshalb das Tor.</summary>
        Private Shared Async Function SendAsync(payload As Byte(), kind As WebSocketMessageType) As Task
            Dim socket = CurrentClient
            If socket Is Nothing Then Return
            Await SendRawAsync(socket, payload, kind)
        End Function

        Private Shared Async Function SendRawAsync(socket As WebSocket, payload As Byte(), kind As WebSocketMessageType) As Task
            Await SendGate.WaitAsync()
            Try
                If socket.State = WebSocketState.Open Then
                    Await socket.SendAsync(New ArraySegment(Of Byte)(payload), kind, True, CancellationToken.None)
                End If
            Catch ex As Exception When TypeOf ex Is WebSocketException OrElse TypeOf ex Is IOException OrElse
                                       TypeOf ex Is ObjectDisposedException OrElse TypeOf ex Is InvalidOperationException
                ' Der Browser ist weg; die Empfangsschleife raeumt auf.
            Finally
                SendGate.Release()
            End Try
        End Function

        Private Shared Function SendTextAsync(json As String) As Task
            Return SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text)
        End Function

        Private Shared Function ReadString(message As JsonElement, name As String) As String
            Dim value As JsonElement
            If message.ValueKind = JsonValueKind.Object AndAlso message.TryGetProperty(name, value) AndAlso
               value.ValueKind = JsonValueKind.String Then
                Return value.GetString()
            End If
            Return ""
        End Function

        Private Shared Function ReadNumber(message As JsonElement, name As String, fallback As Double) As Double
            Dim value As JsonElement
            Dim number As Double
            If message.ValueKind = JsonValueKind.Object AndAlso message.TryGetProperty(name, value) AndAlso
               value.ValueKind = JsonValueKind.Number AndAlso value.TryGetDouble(number) AndAlso
               Not Double.IsNaN(number) AndAlso Not Double.IsInfinity(number) Then
                Return number
            End If
            Return fallback
        End Function
    End Class
End Namespace
