Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Net
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json
Imports System.Threading.Tasks
Imports Avalonia.Threading

Namespace Services

    ''' <summary>
    ''' Der Weg zum ersten Kennwort im Browser, solange der Eigentuemer keines hat (erste
    ''' Einrichtung, nach dem Notweg).
    '''
    ''' <para>KEINE OFFENE EINRICHTUNG, SOBALD DIE BRUECKE VON AUSSEN ERREICHBAR IST (TLS-Proxy,
    ''' Heimnetz ohne Verschluesselung). Wer die Seite zuerst erreichte, legte frueher Name und
    ''' Kennwort fest, und die Vorlagen geben den Port frei, bevor jemand die Seite oeffnet. Jetzt
    ''' kommt das erste Kennwort aus der Umgebung (<see cref="InitialUserVariable"/>,
    ''' <see cref="InitialPasswordVariable"/>, in der Compose-Datei): die Anmeldung damit legt
    ''' KEINE Sitzung an, sondern nur einen Ausweis fuer den Wechsel (Cookie
    ''' <see cref="ChangeCookieName"/>), und die Seite verlangt sofort ein eigenes Kennwort. Bis
    ''' dahin ist nichts erreichbar ausser der Seite selbst. Mit dem Wechsel ist das Startkennwort
    ''' verbraucht (AppLockService.SetInitialCredentials). Fehlt die Angabe, zeigt die Seite nur den
    ''' Hinweis, sie zu setzen.</para>
    '''
    ''' <para>AM EIGENEN RECHNER (127.0.0.1, auch im Behaelter mit LOCAL_FORWARD) bleibt ohne Angabe
    ''' die offene Einrichtung wie bisher: dort erreicht die Seite nur, wer auf dem Rechner sitzt.
    ''' Ist die Angabe gesetzt, gilt auch dort der Weg ueber das Startkennwort.</para>
    ''' </summary>
    Partial Public NotInheritable Class BrowserBridge

        ''' <summary>Der Benutzername fuer die Anmeldung mit dem Startkennwort; bei der ersten
        ''' Einrichtung der Name des Eigentuemers. Ohne Angabe gilt der gespeicherte (nach dem
        ''' Notweg).</summary>
        Public Const InitialUserVariable As String = "FERRUMPIX_BROWSER_INITIAL_USER"

        ''' <summary>Das Startkennwort. Gilt nur, solange der Eigentuemer kein Kennwort hat, und
        ''' nur fuer den sofortigen Wechsel zu einem eigenen.</summary>
        Public Const InitialPasswordVariable As String = "FERRUMPIX_BROWSER_INITIAL_PASSWORD"

        ''' <summary>Der Ausweis nach der Anmeldung mit dem Startkennwort: erlaubt nur POST /setup.</summary>
        Friend Const ChangeCookieName As String = "ferrumpix_change"

        ''' <summary>So lange gilt der Ausweis fuer den Wechsel.</summary>
        Friend Shared ReadOnly ChangeTicketLifetime As TimeSpan = TimeSpan.FromMinutes(15)

        ''' <summary>Hoechstens so viele Ausweise zugleich; der aelteste faellt heraus.</summary>
        Private Const MaxChangeTickets As Integer = 16

        ''' <summary>Darf die Einrichtung ohne Nachweis offen stehen? Nur, wenn die Bruecke allein am
        ''' eigenen Rechner erreichbar ist (gesetzt in Start).</summary>
        Private Shared _openSetup As Boolean

        ''' <summary>Die Ausweise nach dem SHA-256 ihres Werts, mit ihrem Ablauf.</summary>
        Private Shared ReadOnly ChangeTickets As New Dictionary(Of String, DateTime)(StringComparer.Ordinal)

        ''' <summary>Was die Seite ohne Kennwort des Eigentuemers anbietet.</summary>
        Friend Enum SetupKind
            ''' <summary>Der Eigentuemer hat ein Kennwort: gewoehnliche Anmeldung.</summary>
            None
            ''' <summary>Offene Einrichtung, nur am eigenen Rechner ohne Startkennwort.</summary>
            Open
            ''' <summary>Anmeldung mit dem Startkennwort, danach sofort der Wechsel.</summary>
            StartPassword
            ''' <summary>Von aussen erreichbar und kein gueltiges Startkennwort: nur der Hinweis.</summary>
            Blocked
        End Enum

        ''' <summary>Ob die Bruecke allein am eigenen Rechner erreichbar ist: an 127.0.0.1 oder im
        ''' Behaelter mit LOCAL_FORWARD, und weder hinter dem Proxy noch im Heimnetz.</summary>
        Friend Shared Function IsLocalOnly(options As BridgeOptions) As Boolean
            Return Not options.TlsProxy AndAlso Not options.AllowHttp AndAlso (options.IsLoopback OrElse options.LocalForward)
        End Function

        ''' <summary>Was gerade gilt, siehe <see cref="SetupKind"/>.</summary>
        Friend Shared Function CurrentSetupKind() As SetupKind
            If AppLockService.HasOwnerPassword Then Return SetupKind.None
            If AppLockService.AcceptsInitialPassword Then Return SetupKind.StartPassword
            If _openSetup Then Return SetupKind.Open
            Return SetupKind.Blocked
        End Function

        ''' <summary>Der Modus der Seite ohne Kennwort des Eigentuemers: "setup" (offen), "initial"
        ''' (Anmeldung mit dem Startkennwort), "change" (Ausweis vorhanden, jetzt das neue Kennwort),
        ''' "blocked" (nur der Hinweis).</summary>
        Private Shared Function SetupPageMode(request As HttpListenerRequest) As String
            Select Case CurrentSetupKind()
                Case SetupKind.StartPassword
                    Return If(HasChangeTicket(request), "change", "initial")
                Case SetupKind.Open
                    Return "setup"
                Case Else
                    Return "blocked"
            End Select
        End Function

        ''' <summary>Ein neuer Ausweis fuer den Wechsel: 32 Zufallsbytes als Hex, gemerkt wird nur
        ''' sein SHA-256.</summary>
        Private Shared Function IssueChangeTicket() As String
            Dim value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
            Dim now = AppLockService.Clock()
            SyncLock ChangeTickets
                For Each expired In ChangeTickets.Where(Function(p) p.Value <= now).Select(Function(p) p.Key).ToList()
                    ChangeTickets.Remove(expired)
                Next
                While ChangeTickets.Count >= MaxChangeTickets
                    ChangeTickets.Remove(ChangeTickets.OrderBy(Function(p) p.Value).First().Key)
                End While
                ChangeTickets(SessionKey(value)) = now + ChangeTicketLifetime
            End SyncLock
            Return value
        End Function

        ''' <summary>Traegt die Anfrage einen gueltigen Ausweis fuer den Wechsel? Nur solange das
        ''' Startkennwort gilt.</summary>
        Private Shared Function HasChangeTicket(request As HttpListenerRequest) As Boolean
            If Not AppLockService.AcceptsInitialPassword Then Return False
            Dim value = ReadHexCookie(request, ChangeCookieName)
            If value Is Nothing Then Return False
            Dim until As DateTime
            SyncLock ChangeTickets
                If Not ChangeTickets.TryGetValue(SessionKey(value), until) Then Return False
            End SyncLock
            Return until > AppLockService.Clock()
        End Function

        ''' <summary>Vergisst alle Ausweise: nach dem Wechsel und beim Anhalten.</summary>
        Private Shared Sub ForgetChangeTickets()
            SyncLock ChangeTickets
                ChangeTickets.Clear()
            End SyncLock
        End Sub

        Private Shared Function ChangeCookie(value As String, maxAgeSeconds As Long, secure As Boolean) As String
            Return $"{ChangeCookieName}={value}; Max-Age={maxAgeSeconds.ToString(CultureInfo.InvariantCulture)}; Path=/; HttpOnly; SameSite=Strict" &
                   If(secure, "; Secure", "")
        End Function

        ''' <summary>POST /login ohne Kennwort des Eigentuemers, waehrend das Startkennwort gilt:
        ''' Name und Startkennwort in fester Zeit (AppLockService.CheckInitialSignIn), dieselbe
        ''' Bremse und dieselbe Meldung wie bei der Anmeldung. Richtig: KEINE Sitzung, nur der
        ''' Ausweis fuer den Wechsel, und die Seite zeigt sofort die Felder fuer das neue Kennwort
        ''' (<c>"change": true</c> samt dem Namen, der festgelegt wird).</summary>
        Private Shared Async Function HandleInitialSignInAsync(context As HttpListenerContext, user As String, password As String) As Task
            Dim request = context.Request
            Dim from = LogAddress(request)
            Dim counters = LoginCounterKeys(request)
            Dim result = Await Task.Run(Function() AppLockService.CheckInitialSignIn(user, password, counters))
            Select Case result.Outcome
                Case PasswordCheckOutcome.Accepted
                    context.Response.Headers.Add("Set-Cookie",
                        ChangeCookie(IssueChangeTicket(), CLng(ChangeTicketLifetime.TotalSeconds), IsSecureRequest(request)))
                    SecurityLog.Write("signin.initial", AppLockService.InitialSignInName, from)
                    ' Der Name, der festgelegt wird: nach dem Notweg der gespeicherte, sonst der
                    ' aus der Angabe (AppLockService.TrySetInitialPassword).
                    Dim name = If(AppLockService.StoredUserName.Length > 0, AppLockService.StoredUserName, AppLockService.InitialSignInName)
                    Dim bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                        New Dictionary(Of String, Object) From {{"ok", True}, {"change", True}, {"user", name}}))
                    context.Response.StatusCode = 200
                    context.Response.ContentType = "application/json; charset=utf-8"
                    context.Response.Headers("Cache-Control") = "no-store"
                    context.Response.ContentLength64 = bytes.Length
                    Await context.Response.OutputStream.WriteAsync(bytes)
                    context.Response.Close()
                Case PasswordCheckOutcome.Throttled
                    Dim seconds = CInt(Math.Ceiling(result.RetryAfter.TotalSeconds))
                    context.Response.Headers("Retry-After") = seconds.ToString(CultureInfo.InvariantCulture)
                    SecurityLog.Throttled("signin", from, result.RetryAfter)
                    Dim text = Await Dispatcher.UIThread.InvokeAsync(Function() ViewModels.LockScreenViewModel.ThrottledText(result.RetryAfter))
                    Await WriteLoginAnswerAsync(context, 429, text, seconds)
                Case PasswordCheckOutcome.Rejected
                    SecurityLog.SignInFailed(from, "initial")
                    Dim text = Await Dispatcher.UIThread.InvokeAsync(
                        Function() If(result.RetryAfter > TimeSpan.Zero,
                                      ViewModels.LockScreenViewModel.ThrottledText(result.RetryAfter),
                                      LocalizationService.T("Benutzername oder Kennwort ist falsch.")))
                    Await WriteLoginAnswerAsync(context, 401, text, 0)
                Case Else
                    ' Inzwischen gilt das Startkennwort nicht mehr: die Seite laedt neu.
                    Await WriteLoginAnswerAsync(context, 409, "", 0, setup:=True)
            End Select
        End Function

        ''' <summary>Der Hinweis der Seite, wenn sie von aussen erreichbar ist und kein gueltiges
        ''' Startkennwort hat.</summary>
        Friend Shared Function BlockedSetupText() As String
            Return LocalizationService.T("Noch kein Kennwort festgelegt, und das Startkennwort fehlt, ist schon verbraucht oder erfüllt die Kennwortregeln nicht. Bitte FERRUMPIX_BROWSER_INITIAL_USER und FERRUMPIX_BROWSER_INITIAL_PASSWORD setzen und FerrumPix neu starten.")
        End Function

        ''' <summary>Die Zeilen fuer Konsole und Protokoll beim Start: was ohne Kennwort des
        ''' Eigentuemers gilt, und ob eine Angabe des Startkennworts stehen geblieben ist.</summary>
        Friend Shared Function SetupNotices() As IReadOnlyList(Of String)
            Dim lines As New List(Of String)()
            Dim state = AppLockService.InitialPasswordState
            Dim reason As String = Nothing
            Select Case state
                Case InitialPasswordProblem.NoUserName
                    reason = $"{InitialUserVariable} is missing or not a valid user name (1 to 64 characters, no control characters)"
                Case InitialPasswordProblem.Example
                    reason = $"{InitialPasswordVariable} still has the example value of the template"
                Case InitialPasswordProblem.Weak
                    reason = $"{InitialPasswordVariable} needs {AppLockService.DescribeForConsole(AppLockService.PasswordProblems(""))}"
                Case InitialPasswordProblem.Used
                    reason = $"{InitialPasswordVariable} was already replaced by a new password and is not accepted again"
            End Select
            If AppLockService.HasOwnerPassword Then
                If state = InitialPasswordProblem.Used Then
                    lines.Add($"{InitialPasswordVariable} is still set but was already replaced by a new password; it is not accepted any more and can be removed.")
                ElseIf state <> InitialPasswordProblem.Missing Then
                    lines.Add($"{InitialPasswordVariable} is set, but a password already exists; it is ignored and can be removed.")
                End If
                Return lines
            End If
            Select Case CurrentSetupKind()
                Case SetupKind.StartPassword
                    lines.Add($"No password set yet. Sign in with {InitialUserVariable} and {InitialPasswordVariable}; the page then asks for a new password at once, and the start password stops working. Until then nothing else is reachable.")
                Case SetupKind.Open
                    If reason IsNot Nothing Then lines.Add("The start password is not used: " & reason & ".")
                    lines.Add("No password set yet, the first browser on this computer that opens the page sets it. Until then only the setup page is reachable.")
                Case Else
                    lines.Add($"No password set yet, and FerrumPix can be reached from other devices: set {InitialUserVariable} and {InitialPasswordVariable} (for example in the Compose file) and restart. Until then the page shows only this hint." &
                              If(reason IsNot Nothing, " Reason: " & reason & ".", ""))
            End Select
            Return lines
        End Function

    End Class

End Namespace
