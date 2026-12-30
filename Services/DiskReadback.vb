Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography
Imports System.Threading
Imports Microsoft.Win32.SafeHandles

Namespace Services

    ''' <summary>
    ''' Hilft, eine gerade geschriebene Datei vom Datentraeger zurueckzulesen statt aus dem
    ''' Zwischenspeicher des Systems. Dort liegen nach dem Schreiben noch genau die geschriebenen
    ''' Bytes; ein Vergleich damit faende keinen Schreibfehler des Datentraegers.
    '''
    ''' Der Weg haengt am System:
    ''' <list type="bullet">
    ''' <item>Linux: posix_fadvise mit POSIX_FADV_DONTNEED verwirft die Seiten der Datei. Nur saubere
    ''' Seiten, die Datei muss also vorher auf die Platte gezwungen sein.</item>
    ''' <item>macOS: mmap und msync mit MS_INVALIDATE verwirft die Seiten. F_NOCACHE genuegt nicht:
    ''' ein Lesen damit nimmt zuerst, was schon im Zwischenspeicher liegt. Ausserdem hat fcntl eine
    ''' veraenderliche Parameterliste, die ein direkter Aufruf auf Apple-Prozessoren falsch
    ''' uebergibt.</item>
    ''' <item>Windows: kein Verwerfen, sondern ungepuffertes Lesen (FILE_FLAG_NO_BUFFERING) mit
    ''' ausgerichteten Puffern, Laengen und Stellen.</item>
    ''' </list>
    '''
    ''' Alles hier ist ein Versuch: kann es das System oder das Dateisystem nicht, sagt das Ergebnis
    ''' es, und der Aufrufer liest auf dem normalen Weg. Den eigenen Speicher eines Laufwerks oder
    ''' eines Servers im Netz erreicht keiner der Wege.
    ''' </summary>
    Friend NotInheritable Class DiskReadback

        Private Sub New()
        End Sub

        Private Const PosixFadviseDontNeed As Integer = 4

        ''' <summary>Der Rueckgabewert ist die Fehlernummer selbst, errno bleibt unberuehrt. Laenge 0
        ''' heisst: bis zum Ende.</summary>
        <DllImport("libc", EntryPoint:="posix_fadvise")>
        Private Shared Function LinuxPosixFadvise(descriptor As SafeFileHandle, offset As Long, length As Long, advice As Integer) As Integer
        End Function

        ' Werte aus sys/mman.h von macOS; MS_SYNC heisst unter Linux anders.
        Private Const MacProtRead As Integer = 1
        Private Const MacMapShared As Integer = 1
        Private Const MacMsInvalidate As Integer = 2
        Private Const MacMsSync As Integer = &H10

        <DllImport("libc", EntryPoint:="mmap", SetLastError:=True)>
        Private Shared Function MacMmap(address As IntPtr, length As UIntPtr, protection As Integer, flags As Integer,
                                        descriptor As SafeFileHandle, offset As Long) As IntPtr
        End Function

        <DllImport("libc", EntryPoint:="msync", SetLastError:=True)>
        Private Shared Function MacMsync(address As IntPtr, length As UIntPtr, flags As Integer) As Integer
        End Function

        <DllImport("libc", EntryPoint:="munmap", SetLastError:=True)>
        Private Shared Function MacMunmap(address As IntPtr, length As UIntPtr) As Integer
        End Function

        ''' <summary>FILE_FLAG_NO_BUFFERING. FileOptions nennt den Wert nicht, .NET laesst ihn aber
        ''' ausdruecklich zu und reicht ihn an CreateFile weiter.</summary>
        Private Const NoBuffering As FileOptions = CType(&H20000000, FileOptions)

        ''' <summary>Ausrichtung fuer das ungepufferte Lesen: ein Vielfaches jeder ueblichen
        ''' Sektorgroesse (512 und 4096 Byte).</summary>
        Private Const UnbufferedAlignment As Integer = 64 * 1024
        Private Const UnbufferedChunk As Integer = 1024 * 1024

        ''' <summary>Nur fuer den Pruefstand: ersetzt das Verwerfen.</summary>
        Friend Shared DiscardForTests As Func(Of String, Boolean)

        ''' <summary>Verwirft, was das System von dieser Datei im Zwischenspeicher haelt. False, wenn
        ''' es nicht geht; geworfen wird nie. True heisst nur, dass das System den Auftrag angenommen
        ''' hat: ein Dateisystem im Arbeitsspeicher etwa hat nichts, wovon es neu lesen koennte.</summary>
        Friend Shared Function TryDiscardCache(filePath As String) As Boolean
            Try
                Dim replacement = DiscardForTests
                If replacement IsNot Nothing Then Return replacement(filePath)
                If Not OperatingSystem.IsLinux() AndAlso Not OperatingSystem.IsMacOS() Then Return False
                Using handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                    If OperatingSystem.IsLinux() Then Return LinuxPosixFadvise(handle, 0, 0, PosixFadviseDontNeed) = 0
                    Return MacDiscard(handle)
                End Using
            Catch
                Return False
            End Try
        End Function

        Private Shared Function MacDiscard(handle As SafeFileHandle) As Boolean
            Dim length = RandomAccess.GetLength(handle)
            If length <= 0 Then Return False
            Dim size = New UIntPtr(CULng(length))
            Dim address = MacMmap(IntPtr.Zero, size, MacProtRead, MacMapShared, handle, 0)
            If address = New IntPtr(-1) Then Return False
            Try
                Return MacMsync(address, size, MacMsSync Or MacMsInvalidate) = 0
            Finally
                MacMunmap(address, size)
            End Try
        End Function

        ''' <summary>SHA-256 der Datei, am Zwischenspeicher vorbei gelesen. Nothing, wenn System oder
        ''' Dateisystem das nicht koennen. Ein echter Lesefehler des Datentraegers wird geworfen: ihn
        ''' mit einem Lesen aus dem Zwischenspeicher zu ueberdecken, waere das Gegenteil der
        ''' Pruefung.</summary>
        Friend Shared Function TryHashUnbuffered(filePath As String, token As CancellationToken) As Byte()
            Dim handle As SafeFileHandle
            Try
                handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering)
            Catch
                Return Nothing
            End Try
            Using handle
                Try
                    Using hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                        Dim buffer = GC.AllocateUninitializedArray(Of Byte)(UnbufferedChunk + UnbufferedAlignment, pinned:=True)
                        Dim misalignment = CInt(Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0).ToInt64() Mod UnbufferedAlignment)
                        Dim start = If(misalignment = 0, 0, UnbufferedAlignment - misalignment)
                        Dim length = RandomAccess.GetLength(handle)
                        Dim offset As Long = 0
                        While offset < length
                            token.ThrowIfCancellationRequested()
                            Dim read = RandomAccess.Read(handle, buffer.AsSpan(start, UnbufferedChunk), offset)
                            If read <= 0 Then Return Nothing
                            hasher.AppendData(buffer, start, read)
                            offset += read
                            ' Nur das Ende der Datei darf krumm sein, sonst waere die naechste Stelle
                            ' nicht mehr ausgerichtet.
                            If offset < length AndAlso read Mod UnbufferedAlignment <> 0 Then Return Nothing
                        End While
                        Return hasher.GetHashAndReset()
                    End Using
                Catch ex As NotSupportedException
                    Return Nothing
                Catch ex As IOException When IsUnsupported(ex)
                    Return Nothing
                End Try
            End Using
        End Function

        ''' <summary>ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED und ERROR_INVALID_PARAMETER: so
        ''' antwortet Windows, wenn es das ungepufferte Lesen hier nicht gibt.</summary>
        Private Shared Function IsUnsupported(ex As IOException) As Boolean
            Return ex.HResult = &H80070001 OrElse ex.HResult = &H80070032 OrElse ex.HResult = &H80070057
        End Function

    End Class

End Namespace
