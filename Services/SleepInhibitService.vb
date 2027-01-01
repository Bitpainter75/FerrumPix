Imports System
Imports System.IO
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Threading
Imports Microsoft.Win32.SafeHandles

Namespace Services

    ''' <summary>Haelt den Rechner wach, solange ein langer Lauf arbeitet (Export, Katalogindex,
    ''' Gesichtssuche, Kartenimport, Zusammenfuegen). Verhindert wird nur der automatische Ruhezustand: der Bildschirm darf
    ''' ausgehen (ausser unter COSMIC, siehe AcquireLinux), und wer den Rechner selbst schlafen legt, soll das weiter koennen.
    '''
    ''' Jeder Lauf holt sich mit <see cref="Acquire"/> eine Anmeldung und gibt sie am Ende frei. Die
    ''' Sperre im System gibt es hoechstens einmal, vom ersten bis zum letzten Lauf. Gesetzt und
    ''' geloest wird sie auf einem eigenen Faden, damit ein traeger Dienst im System keinen Lauf
    ''' aufhaelt. Gelingt es nicht (Container, kein Bus), steht das im Diagnoseprotokoll, mehr nicht.
    '''
    ''' Am Prozessende ist nichts zu tun: die Sperre haengt auf allen Systemen am Prozess (Handle,
    ''' Busverbindung, Deskriptor) und faellt mit ihm, auch bei einem Absturz.</summary>
    Public NotInheritable Class SleepInhibitService

        Private Shared ReadOnly _gate As New Object()
        Private Shared _count As Integer
        Private Shared _reason As String = ""
        ''' <summary>Die Sperre im System, Nothing ohne.</summary>
        Private Shared _held As IDisposable
        ''' <summary>Fuer diese Laeufe hat es nicht geklappt. Versucht wird es erst wieder, wenn alle
        ''' geendet haben und ein neuer beginnt.</summary>
        Private Shared _failed As Boolean
        ''' <summary>Steigt, wenn nach einer Pause wieder ein Lauf beginnt.</summary>
        Private Shared _generation As Integer
        Private Shared _workerRunning As Boolean

        ''' <summary>Fuer den Pruefstand: setzt die Sperre anstelle des Systems.</summary>
        Friend Shared SystemLockOverride As Func(Of String, IDisposable)

        Private Sub New()
        End Sub

        ''' <summary>Ein Lauf beginnt. Kehrt sofort zurueck und wirft nicht. Dispose beendet ihn und
        ''' darf mehrfach kommen.</summary>
        ''' <param name="reason">Uebersetzter Text; manche Arbeitsumgebungen zeigen ihn an.</param>
        Public Shared Function Acquire(reason As String) As IDisposable
            SyncLock _gate
                _count += 1
                If _count = 1 Then
                    _reason = If(reason, "")
                    _failed = False
                    _generation += 1
                End If
                StartWorkerIfNeeded()
            End SyncLock
            Return New Registration()
        End Function

        Private Shared Sub Release()
            SyncLock _gate
                _count -= 1
                StartWorkerIfNeeded()
            End SyncLock
        End Sub

        ''' <summary>Nur unter <see cref="_gate"/>.</summary>
        Private Shared Function NothingToDo() As Boolean
            Dim wanted = _count > 0
            Return wanted = (_held IsNot Nothing) OrElse (wanted AndAlso _failed)
        End Function

        ''' <summary>Nur unter <see cref="_gate"/>.</summary>
        Private Shared Sub StartWorkerIfNeeded()
            If _workerRunning OrElse NothingToDo() Then Return
            Try
                _workerRunning = True
                Dim worker As New Thread(AddressOf RunWorker) With {.IsBackground = True, .Name = "SleepInhibit"}
                worker.Start()
            Catch ex As Exception
                _workerRunning = False
                LogFailure(ex)
            End Try
        End Sub

        ''' <summary>Gleicht die Sperre an den Zaehler an, bis beides passt. Es laeuft immer nur
        ''' einer, deshalb kann ein schnelles Ende keine Sperre zuruecklassen.</summary>
        Private Shared Sub RunWorker()
            Do
                Dim toRelease As IDisposable
                Dim reason As String
                Dim generation As Integer
                SyncLock _gate
                    If NothingToDo() Then
                        _workerRunning = False
                        Return
                    End If
                    toRelease = _held
                    reason = _reason
                    generation = _generation
                End SyncLock

                Dim acquired As IDisposable = Nothing
                Try
                    If toRelease IsNot Nothing Then
                        toRelease.Dispose()
                    Else
                        Dim setLock = If(SystemLockOverride, AddressOf AcquireSystemLock)
                        acquired = setLock(reason)
                    End If
                Catch ex As Exception
                    LogFailure(ex)
                End Try

                SyncLock _gate
                    _held = acquired
                    ' Der Fehlschlag gilt nur den Laeufen, fuer die versucht wurde; ein seither begonnener versucht es selbst.
                    If toRelease Is Nothing AndAlso acquired Is Nothing AndAlso generation = _generation Then _failed = True
                End SyncLock
            Loop
        End Sub

        Private Shared Sub LogFailure(ex As Exception)
            DiagnosticLogService.LogAlways("SleepInhibit", $"Ruhezustand nicht steuerbar: {ex.GetType().Name}: {ex.Message}")
        End Sub

        Private NotInheritable Class Registration
            Implements IDisposable

            Private _released As Integer

            Public Sub Dispose() Implements IDisposable.Dispose
                If Interlocked.Exchange(_released, 1) = 0 Then Release()
            End Sub
        End Class

        ''' <summary>Eine gesetzte Sperre samt dem Weg, sie zu loesen.</summary>
        Private NotInheritable Class SystemLock
            Implements IDisposable

            ''' <summary>Der genommene Weg, fuer Protokoll und Pruefstand.</summary>
            Public ReadOnly Way As String
            Private ReadOnly _release As Action

            Public Sub New(way As String, release As Action)
                Me.Way = way
                _release = release
                DiagnosticLogService.LogAlways("SleepInhibit", "Ruhezustand verhindert ueber " & way)
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                _release()
                DiagnosticLogService.LogAlways("SleepInhibit", "Ruhezustand wieder freigegeben")
            End Sub
        End Class

        Private Shared Function AcquireSystemLock(reason As String) As IDisposable
            If OperatingSystem.IsWindows() Then Return AcquireWindows(reason)
            If OperatingSystem.IsMacOS() Then Return AcquireMac(reason)
            If OperatingSystem.IsLinux() Then Return AcquireLinux(reason)
            Return Nothing
        End Function

#Region "Windows"

        Private Const PowerRequestContextVersion As UInteger = 0UI
        Private Const PowerRequestContextSimpleString As UInteger = 1UI
        Private Const PowerRequestSystemRequired As Integer = 1

        ''' <summary>REASON_CONTEXT. Die letzten Felder belegen nur den Platz der zweiten Form.</summary>
        <StructLayout(LayoutKind.Sequential)>
        Private Structure ReasonContext
            Public Version As UInteger
            Public Flags As UInteger
            Public SimpleReason As IntPtr
            Public Unused1 As IntPtr
            Public Unused2 As IntPtr
        End Structure

        Private Shared Function AcquireWindows(reason As String) As IDisposable
            Dim text = Marshal.StringToHGlobalUni(reason)
            Try
                Dim context As New ReasonContext With {
                    .Version = PowerRequestContextVersion,
                    .Flags = PowerRequestContextSimpleString,
                    .SimpleReason = text}
                Dim request = PowerCreateRequest(context)
                If request = IntPtr.Zero OrElse request = New IntPtr(-1) Then
                    Throw New IOException("PowerCreateRequest " & Marshal.GetLastWin32Error())
                End If
                If Not PowerSetRequest(request, PowerRequestSystemRequired) Then
                    Dim code = Marshal.GetLastWin32Error()
                    CloseHandle(request)
                    Throw New IOException("PowerSetRequest " & code)
                End If
                Return New SystemLock("PowerSetRequest",
                                      Sub()
                                          PowerClearRequest(request, PowerRequestSystemRequired)
                                          CloseHandle(request)
                                      End Sub)
            Finally
                Marshal.FreeHGlobal(text)
            End Try
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function PowerCreateRequest(ByRef context As ReasonContext) As IntPtr
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function PowerSetRequest(request As IntPtr, requestType As Integer) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function PowerClearRequest(request As IntPtr, requestType As Integer) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function CloseHandle(handle As IntPtr) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

#End Region

#Region "macOS"

        Private Const IoKitFramework As String = "/System/Library/Frameworks/IOKit.framework/IOKit"
        Private Const CoreFoundationFramework As String = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation"
        Private Const CfStringEncodingUtf8 As UInteger = &H8000100UI
        Private Const AssertionLevelOn As UInteger = 255UI

        Private Shared Function AcquireMac(reason As String) As IDisposable
            Dim assertionType = NewCfString("PreventUserIdleSystemSleep")
            Dim name = NewCfString("FerrumPix: " & reason)
            Try
                If assertionType = IntPtr.Zero OrElse name = IntPtr.Zero Then Throw New IOException("CFStringCreateWithCString")
                Dim assertionId As UInteger
                Dim code = IOPMAssertionCreateWithName(assertionType, AssertionLevelOn, name, assertionId)
                If code <> 0 Then Throw New IOException("IOPMAssertionCreateWithName " & code)
                Return New SystemLock("IOPMAssertion", Sub() IOPMAssertionRelease(assertionId))
            Finally
                If assertionType <> IntPtr.Zero Then CFRelease(assertionType)
                If name <> IntPtr.Zero Then CFRelease(name)
            End Try
        End Function

        Private Shared Function NewCfString(value As String) As IntPtr
            Return CFStringCreateWithCString(IntPtr.Zero, Encoding.UTF8.GetBytes(value & vbNullChar), CfStringEncodingUtf8)
        End Function

        <DllImport(IoKitFramework, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function IOPMAssertionCreateWithName(assertionType As IntPtr, level As UInteger, name As IntPtr,
                                                            ByRef assertionId As UInteger) As Integer
        End Function

        <DllImport(IoKitFramework, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function IOPMAssertionRelease(assertionId As UInteger) As Integer
        End Function

        <DllImport(CoreFoundationFramework, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function CFStringCreateWithCString(allocator As IntPtr, value As Byte(), encoding As UInteger) As IntPtr
        End Function

        <DllImport(CoreFoundationFramework, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Sub CFRelease(value As IntPtr)
        End Sub

#End Region

#Region "Linux"

        Private Const PowerManagementName As String = "org.freedesktop.PowerManagement"
        Private Const PowerManagementPath As String = "/org/freedesktop/PowerManagement/Inhibit"
        Private Const PowerManagementInterface As String = "org.freedesktop.PowerManagement.Inhibit"
        Private Const ScreenSaverName As String = "org.freedesktop.ScreenSaver"
        Private Const ScreenSaverPath As String = "/org/freedesktop/ScreenSaver"
        Private Const PortalName As String = "org.freedesktop.portal.Desktop"
        Private Const PortalPath As String = "/org/freedesktop/portal/desktop"
        Private Const PortalInterface As String = "org.freedesktop.portal.Inhibit"
        Private Const PortalRequestInterface As String = "org.freedesktop.portal.Request"
        Private Const PortalFlagSuspend As UInteger = 4UI
        Private Const LoginName As String = "org.freedesktop.login1"
        Private Const LoginPath As String = "/org/freedesktop/login1"
        Private Const LoginInterface As String = "org.freedesktop.login1.Manager"

        ''' <summary>Vier Wege, immer nur einer:
        ''' im Flatpak das Portal, der Systembus ist dort nicht erreichbar;
        ''' unter COSMIC die Sperre des Bildschirmschoners: der Leerlaufdienst dort beachtet nur sie,
        ''' der Bildschirm bleibt dafuer an;
        ''' sonst die Energieverwaltung der Arbeitsumgebung, wenn es sie am Sitzungsbus gibt, denn
        ''' sie kennt genau diesen Fall;
        ''' sonst der Anmeldedienst mit "idle". Nicht "sleep": das wiese auch den Ruhezustand ab,
        ''' den der Nutzer selbst verlangt. Neben der Energieverwaltung auch nicht zusaetzlich, weil
        ''' manche Arbeitsumgebung bei "idle" den Bildschirm anlaesst.</summary>
        Private Shared Function AcquireLinux(reason As String) As IDisposable
            If FlatpakSandbox.AppId <> "" Then Return AcquirePortal(reason)

            Dim session As BusConnection = Nothing
            Try
                session = New BusConnection(BusTypeSession)
                If IsCosmic(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")) AndAlso session.HasOwner(ScreenSaverName) Then
                    Dim owned = session
                    session = Nothing
                    Return AcquireByCookie(owned, ScreenSaverName, ScreenSaverPath, ScreenSaverName, "den Bildschirmschoner", reason)
                End If
                If session.HasOwner(PowerManagementName) Then
                    Dim owned = session
                    session = Nothing
                    Return AcquireByCookie(owned, PowerManagementName, PowerManagementPath, PowerManagementInterface,
                                           "die Energieverwaltung der Arbeitsumgebung", reason)
                End If
            Catch ex As IOException
                ' Kein Sitzungsbus (Browser-Betrieb, SSH): der Systembus kann trotzdem da sein.
            Finally
                session?.Dispose()
            End Try
            Return AcquireLogin(reason)
        End Function

        ''' <summary>XDG_CURRENT_DESKTOP ist eine Liste, mit Doppelpunkten getrennt.</summary>
        Friend Shared Function IsCosmic(currentDesktop As String) As Boolean
            Return If(currentDesktop, "").Split(":"c).Any(Function(name) String.Equals(name.Trim(), "COSMIC", StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Energieverwaltung und Bildschirmschoner haben dieselben Aufrufe: Inhibit gibt eine
        ''' Nummer, UnInhibit nimmt sie zurueck. Uebernimmt die Verbindung: sie bleibt offen, solange die
        ''' Sperre gilt.</summary>
        Private Shared Function AcquireByCookie(bus As BusConnection, busName As String, path As String, iface As String,
                                                way As String, reason As String) As IDisposable
            Try
                Dim cookie As UInteger
                Dim reply = bus.CallMethod(busName, path, iface, "Inhibit",
                                           Sub(iter)
                                               AppendString(iter, "FerrumPix")
                                               AppendString(iter, reason)
                                           End Sub)
                Try
                    cookie = CUInt(ReadFirst(reply, TypeUInt32) And &HFFFFFFFFL)
                Finally
                    dbus_message_unref(reply)
                End Try
                Return New SystemLock(way, Sub() bus.CallAndClose(busName, path, iface, "UnInhibit",
                                                                  Sub(iter) AppendUInt32(iter, cookie)))
            Catch
                bus.Dispose()
                Throw
            End Try
        End Function

        Private Shared Function AcquirePortal(reason As String) As IDisposable
            Dim bus As New BusConnection(BusTypeSession)
            Try
                Dim requestPath As String
                Dim reply = bus.CallMethod(PortalName, PortalPath, PortalInterface, "Inhibit",
                                           Sub(iter)
                                               AppendString(iter, "")
                                               AppendUInt32(iter, PortalFlagSuspend)
                                               AppendReasonOption(iter, reason)
                                           End Sub)
                Try
                    requestPath = Marshal.PtrToStringUTF8(New IntPtr(ReadFirst(reply, TypeObjectPath)))
                Finally
                    dbus_message_unref(reply)
                End Try
                Return New SystemLock("das Portal",
                                      Sub() bus.CallAndClose(PortalName, requestPath, PortalRequestInterface, "Close", Nothing))
            Catch
                bus.Dispose()
                Throw
            End Try
        End Function

        ''' <summary>Die Sperre ist ein Dateideskriptor: ist er zu, ist sie weg.</summary>
        Private Shared Function AcquireLogin(reason As String) As IDisposable
            Using bus As New BusConnection(BusTypeSystem)
                Dim reply = bus.CallMethod(LoginName, LoginPath, LoginInterface, "Inhibit",
                                           Sub(iter)
                                               AppendString(iter, "idle")
                                               AppendString(iter, "FerrumPix")
                                               AppendString(iter, reason)
                                               AppendString(iter, "block")
                                           End Sub)
                Try
                    Dim descriptor = CInt(ReadFirst(reply, TypeUnixFd) And &H7FFFFFFFL)
                    Dim handle As New SafeFileHandle(New IntPtr(descriptor), ownsHandle:=True)
                    Return New SystemLock("den Anmeldedienst", Sub() handle.Dispose())
                Finally
                    dbus_message_unref(reply)
                End Try
            End Using
        End Function

        ''' <summary>Eine eigene Verbindung zum Bus ueber libdbus (warum so, steht in MtpSession).
        ''' Fehlt die Bibliothek, wirft schon der erste Aufruf, und es bleibt beim Protokolleintrag.</summary>
        Private NotInheritable Class BusConnection
            Implements IDisposable

            Private Const CallTimeoutMs As Integer = 2000
            Private _connection As IntPtr

            Public Sub New(busType As Integer)
                Using busError As New BusError()
                    _connection = dbus_bus_get_private(busType, busError.Handle)
                    busError.ThrowIfSet()
                End Using
                If _connection = IntPtr.Zero Then Throw New IOException("kein Bus")
                dbus_connection_set_exit_on_disconnect(_connection, 0)
            End Sub

            Public Function HasOwner(name As String) As Boolean
                Using busError As New BusError()
                    Dim owned = dbus_bus_name_has_owner(_connection, name, busError.Handle)
                    busError.ThrowIfSet()
                    Return owned <> 0
                End Using
            End Function

            ''' <summary>Die Antwort gehoert dem Aufrufer (dbus_message_unref).</summary>
            Public Function CallMethod(destination As String, path As String, iface As String, method As String,
                                       appendArguments As Action(Of IntPtr)) As IntPtr
                Dim message = dbus_message_new_method_call(destination, path, iface, method)
                If message = IntPtr.Zero Then Throw New OutOfMemoryException()
                Try
                    If appendArguments IsNot Nothing Then
                        Dim iter = Marshal.AllocHGlobal(IterSize)
                        Try
                            dbus_message_iter_init_append(message, iter)
                            appendArguments(iter)
                        Finally
                            Marshal.FreeHGlobal(iter)
                        End Try
                    End If
                    Using busError As New BusError()
                        Dim reply = dbus_connection_send_with_reply_and_block(_connection, message, CallTimeoutMs, busError.Handle)
                        busError.ThrowIfSet()
                        If reply = IntPtr.Zero Then Throw New IOException("keine Antwort auf " & method)
                        Return reply
                    End Using
                Finally
                    dbus_message_unref(message)
                End Try
            End Function

            ''' <summary>Loest die Sperre und schliesst die Verbindung, auch wenn das Loesen
            ''' misslingt: spaetestens mit der Verbindung faellt sie.</summary>
            Public Sub CallAndClose(destination As String, path As String, iface As String, method As String,
                                    appendArguments As Action(Of IntPtr))
                Try
                    dbus_message_unref(CallMethod(destination, path, iface, method, appendArguments))
                Finally
                    Dispose()
                End Try
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                If _connection = IntPtr.Zero Then Return
                dbus_connection_close(_connection)
                dbus_connection_unref(_connection)
                _connection = IntPtr.Zero
            End Sub
        End Class

        ''' <summary>Ein DBusError (Name und Text vorn, 32 Byte auf 64 Bit).</summary>
        Private NotInheritable Class BusError
            Implements IDisposable
            Public ReadOnly Handle As IntPtr = Marshal.AllocHGlobal(64)

            Public Sub New()
                dbus_error_init(Handle)
            End Sub

            Public Sub ThrowIfSet()
                If dbus_error_is_set(Handle) = 0 Then Return
                Throw New IOException(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(Handle)) & ": " &
                                      Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(Handle, IntPtr.Size)))
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                dbus_error_free(Handle)
                Marshal.FreeHGlobal(Handle)
            End Sub
        End Class

        ''' <summary>Der erste Wert der Antwort, roh in 64 Bit. Bei Texten und Pfaden ein Zeiger in
        ''' die Nachricht, gueltig bis zu ihrer Freigabe.</summary>
        Private Shared Function ReadFirst(message As IntPtr, expectedType As Integer) As Long
            Dim iter = Marshal.AllocHGlobal(IterSize)
            Dim box = Marshal.AllocHGlobal(8)
            Try
                If dbus_message_iter_init(message, iter) = 0 OrElse dbus_message_iter_get_arg_type(iter) <> expectedType Then
                    Throw New IOException("unerwartete Antwort")
                End If
                Marshal.WriteInt64(box, 0)
                dbus_message_iter_get_basic(iter, box)
                Return Marshal.ReadInt64(box)
            Finally
                Marshal.FreeHGlobal(box)
                Marshal.FreeHGlobal(iter)
            End Try
        End Function

        Private Shared Sub AppendString(iter As IntPtr, value As String)
            Dim text = Marshal.StringToCoTaskMemUTF8(value)
            Try
                AppendBasic(iter, TypeString, text.ToInt64())
            Finally
                Marshal.FreeCoTaskMem(text)
            End Try
        End Sub

        Private Shared Sub AppendUInt32(iter As IntPtr, value As UInteger)
            AppendBasic(iter, TypeUInt32, CLng(value))
        End Sub

        Private Shared Sub AppendBasic(iter As IntPtr, type As Integer, value As Long)
            Dim box = Marshal.AllocHGlobal(8)
            Try
                Marshal.WriteInt64(box, value)
                If dbus_message_iter_append_basic(iter, type, box) = 0 Then Throw New OutOfMemoryException()
            Finally
                Marshal.FreeHGlobal(box)
            End Try
        End Sub

        ''' <summary>Die Angaben des Portals (a{sv}) mit dem einen Eintrag "reason".</summary>
        Private Shared Sub AppendReasonOption(iter As IntPtr, reason As String)
            AppendContainer(iter, TypeArray, "{sv}",
                Sub(entries) AppendContainer(entries, TypeDictEntry, Nothing,
                    Sub(entry)
                        AppendString(entry, "reason")
                        AppendContainer(entry, TypeVariant, "s", Sub(value) AppendString(value, reason))
                    End Sub))
        End Sub

        Private Shared Sub AppendContainer(iter As IntPtr, type As Integer, signature As String, fill As Action(Of IntPtr))
            Dim inner = Marshal.AllocHGlobal(IterSize)
            Try
                If dbus_message_iter_open_container(iter, type, signature, inner) = 0 Then Throw New OutOfMemoryException()
                fill(inner)
                If dbus_message_iter_close_container(iter, inner) = 0 Then Throw New OutOfMemoryException()
            Finally
                Marshal.FreeHGlobal(inner)
            End Try
        End Sub

        ''' <summary>Platz fuer einen DBusMessageIter, reichlich (72 Byte auf 64 Bit).</summary>
        Private Const IterSize As Integer = 256
        Private Const BusTypeSession As Integer = 0
        Private Const BusTypeSystem As Integer = 1
        Private Shared ReadOnly TypeUInt32 As Integer = AscW("u"c)
        Private Shared ReadOnly TypeString As Integer = AscW("s"c)
        Private Shared ReadOnly TypeObjectPath As Integer = AscW("o"c)
        Private Shared ReadOnly TypeUnixFd As Integer = AscW("h"c)
        Private Shared ReadOnly TypeArray As Integer = AscW("a"c)
        Private Shared ReadOnly TypeVariant As Integer = AscW("v"c)
        Private Shared ReadOnly TypeDictEntry As Integer = AscW("e"c)

        Private Const DBusLibrary As String = "libdbus-1.so.3"

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_error_init(err As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_error_is_set(err As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_error_free(err As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_bus_get_private(busType As Integer, err As IntPtr) As IntPtr
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_bus_name_has_owner(connection As IntPtr, <MarshalAs(UnmanagedType.LPUTF8Str)> name As String, err As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_connection_set_exit_on_disconnect(connection As IntPtr, exitOnDisconnect As Integer)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_connection_close(connection As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_connection_unref(connection As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_connection_send_with_reply_and_block(connection As IntPtr, message As IntPtr, timeoutMs As Integer, err As IntPtr) As IntPtr
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_new_method_call(<MarshalAs(UnmanagedType.LPUTF8Str)> destination As String,
                                                             <MarshalAs(UnmanagedType.LPUTF8Str)> path As String,
                                                             <MarshalAs(UnmanagedType.LPUTF8Str)> iface As String,
                                                             <MarshalAs(UnmanagedType.LPUTF8Str)> method As String) As IntPtr
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_message_unref(message As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_message_iter_init_append(message As IntPtr, iter As IntPtr)
        End Sub

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_iter_append_basic(iter As IntPtr, type As Integer, value As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_iter_open_container(iter As IntPtr, type As Integer,
                                                                 <MarshalAs(UnmanagedType.LPUTF8Str)> signature As String,
                                                                 inner As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_iter_close_container(iter As IntPtr, inner As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_iter_init(message As IntPtr, iter As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Function dbus_message_iter_get_arg_type(iter As IntPtr) As Integer
        End Function

        <DllImport(DBusLibrary)>
        Private Shared Sub dbus_message_iter_get_basic(iter As IntPtr, value As IntPtr)
        End Sub

#End Region

    End Class

End Namespace
