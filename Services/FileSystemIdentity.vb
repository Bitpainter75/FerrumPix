Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports Microsoft.Win32.SafeHandles

Namespace Services

    ''' <summary>
    ''' Die Kennung einer Datei oder eines Ordners im Dateisystem: Geraet und Inode unter Linux und
    ''' macOS, Seriennummer des Laufwerks und Datei-ID unter Windows. Zwei Pfade mit derselben
    ''' Kennung meinen denselben Eintrag, gleich ueber welchen Verweis, Bind-Pfad, harten Link oder
    ''' welche Schreibweise sie ihn erreichen. .NET bietet dafuer keine Schnittstelle, deshalb der
    ''' direkte Aufruf des Systems.
    '''
    ''' Gefolgt wird Verweisen (wie beim Oeffnen einer Datei): ein Verweis auf eine Datei hat die
    ''' Kennung seines Ziels. Laesst sich die Kennung nicht lesen (fehlender Pfad, keine Rechte,
    ''' Aufruf auf dieser Plattform nicht vorhanden), ist das Ergebnis leer; der Aufrufer entscheidet
    ''' dann ueber den Pfad (PathIdentity.IsSameFileOnDisk).
    '''
    ''' Unter Linux ueber statx: dessen Aufbau ist fuer alle Prozessorarten gleich, anders als der von
    ''' stat. Unter macOS ueber stat mit 64-Bit-Inode (auf Intel heisst der Einsprung
    ''' "stat$INODE64"); dort liegen Geraet (32 Bit) am Anfang und Inode (64 Bit) bei Byte 8.
    ''' </summary>
    Friend NotInheritable Class FileSystemIdentity

        Private Sub New()
        End Sub

        Private Const AtFdCwd As Integer = -100
        Private Const StatxIno As UInteger = &H100UI
        ''' <summary>Groesse von struct statx; stx_ino bei 32, stx_dev_major bei 136, stx_dev_minor
        ''' bei 140, stx_mask am Anfang.</summary>
        Private Const StatxSize As Integer = 256

        <DllImport("libc", EntryPoint:="statx", SetLastError:=True)>
        Private Shared Function LinuxStatx(dirFd As Integer, <MarshalAs(UnmanagedType.LPUTF8Str)> path As String,
                                           flags As Integer, mask As UInteger, buffer As Byte()) As Integer
        End Function

        <DllImport("libc", EntryPoint:="stat", SetLastError:=True)>
        Private Shared Function MacStatArm(<MarshalAs(UnmanagedType.LPUTF8Str)> path As String, buffer As Byte()) As Integer
        End Function

        <DllImport("libc", EntryPoint:="stat$INODE64", SetLastError:=True)>
        Private Shared Function MacStatIntel(<MarshalAs(UnmanagedType.LPUTF8Str)> path As String, buffer As Byte()) As Integer
        End Function

        Private Const FileFlagBackupSemantics As UInteger = &H2000000UI
        Private Const OpenExisting As UInteger = 3UI
        ''' <summary>FILE_SHARE_READ, FILE_SHARE_WRITE und FILE_SHARE_DELETE: nur nachsehen, nichts
        ''' sperren.</summary>
        Private Const ShareAll As UInteger = 7UI

        <DllImport("kernel32.dll", EntryPoint:="CreateFileW", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Shared Function WindowsCreateFile(fileName As String, desiredAccess As UInteger, shareMode As UInteger,
                                                 securityAttributes As IntPtr, creationDisposition As UInteger,
                                                 flagsAndAttributes As UInteger, templateFile As IntPtr) As SafeFileHandle
        End Function

        ''' <summary>BY_HANDLE_FILE_INFORMATION, 52 Byte: Seriennummer des Laufwerks bei 28, Datei-ID
        ''' oben bei 44 und unten bei 48.</summary>
        <DllImport("kernel32.dll", EntryPoint:="GetFileInformationByHandle", SetLastError:=True)>
        Private Shared Function WindowsGetFileInformation(handle As SafeFileHandle, buffer As Byte()) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        ''' <summary>Die Kennung von <paramref name="path"/>, oder Nothing, wenn sie sich nicht lesen
        ''' laesst.</summary>
        Public Shared Function TryGet(path As String) As (Device As ULong, Item As ULong)?
            If String.IsNullOrEmpty(path) Then Return Nothing
            Try
                If OperatingSystem.IsLinux() Then Return LinuxIdentity(path)
                If OperatingSystem.IsMacOS() Then Return MacIdentity(path)
                If OperatingSystem.IsWindows() Then Return WindowsIdentity(path)
            Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is EntryPointNotFoundException
                ' Ohne den Aufruf (etwa eine C-Bibliothek ohne statx) entscheidet der Pfad.
            End Try
            Return Nothing
        End Function

        Private Shared Function LinuxIdentity(path As String) As (Device As ULong, Item As ULong)?
            Dim buffer(StatxSize - 1) As Byte
            If LinuxStatx(AtFdCwd, path, 0, StatxIno, buffer) <> 0 Then Return Nothing
            ' Liefert das Dateisystem keinen Inode, gibt es keine Kennung.
            If (BitConverter.ToUInt32(buffer, 0) And StatxIno) = 0UI Then Return Nothing
            Dim device = (CULng(BitConverter.ToUInt32(buffer, 136)) << 32) Or CULng(BitConverter.ToUInt32(buffer, 140))
            Return (device, BitConverter.ToUInt64(buffer, 32))
        End Function

        Private Shared Function MacIdentity(path As String) As (Device As ULong, Item As ULong)?
            Dim buffer(255) As Byte
            Dim result = If(RuntimeInformation.ProcessArchitecture = Architecture.Arm64,
                            MacStatArm(path, buffer), MacStatIntel(path, buffer))
            If result <> 0 Then Return Nothing
            Return (CULng(BitConverter.ToUInt32(buffer, 0)), BitConverter.ToUInt64(buffer, 8))
        End Function

        Private Shared Function WindowsIdentity(path As String) As (Device As ULong, Item As ULong)?
            ' Ohne Zugriffsrecht geoeffnet (nur die Kennung), mit BACKUP_SEMANTICS auch ein Ordner.
            Using handle = WindowsCreateFile(path, 0UI, ShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero)
                If handle Is Nothing OrElse handle.IsInvalid Then Return Nothing
                Dim buffer(51) As Byte
                If Not WindowsGetFileInformation(handle, buffer) Then Return Nothing
                Dim item = (CULng(BitConverter.ToUInt32(buffer, 44)) << 32) Or CULng(BitConverter.ToUInt32(buffer, 48))
                Return (CULng(BitConverter.ToUInt32(buffer, 28)), item)
            End Using
        End Function

    End Class

End Namespace
