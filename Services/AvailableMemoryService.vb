Imports System
Imports System.IO
Imports System.Runtime.InteropServices

Namespace Services

    ''' <summary>
    ''' Wie viel Arbeitsspeicher das System gerade frei hat, fuer eine Abweisung oder Warnung VOR einem
    ''' grossen Lauf (Zusammenfuegen mehrerer Aufnahmen).
    '''
    ''' JE SYSTEM: unter Linux MemAvailable aus /proc/meminfo (die Schaetzung des Kerns samt
    ''' freigebbarem Seitenspeicher, auch im Flatpak lesbar), unter Windows GlobalMemoryStatusEx.
    ''' Sonst (macOS) der Stand der Laufzeit beim letzten Aufraeumen: Gesamtspeicher minus Last des
    ''' ganzen Systems (GCMemoryInfo.MemoryLoadBytes). Der ist aelter, aber ohne eigene Anbindung zu
    ''' haben.
    ''' </summary>
    Public NotInheritable Class AvailableMemoryService

        Private Sub New()
        End Sub

        ''' <summary>Freier Speicher in Byte, 0 wenn unbekannt.</summary>
        Public Shared Function AvailableBytes() As Long
            Try
                If OperatingSystem.IsLinux() Then
                    Dim fromKernel = ReadMemAvailable("/proc/meminfo")
                    If fromKernel > 0 Then Return fromKernel
                ElseIf OperatingSystem.IsWindows() Then
                    Dim status As New MemoryStatusEx With {.Length = CUInt(Marshal.SizeOf(Of MemoryStatusEx)())}
                    If GlobalMemoryStatusEx(status) Then Return CLng(Math.Min(CULng(Long.MaxValue), status.AvailPhys))
                End If
                Dim info = GC.GetGCMemoryInfo()
                If info.TotalAvailableMemoryBytes <= 0 Then Return 0
                Return Math.Max(0L, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes)
            Catch
                Return 0
            End Try
        End Function

        ''' <summary>Gesamtspeicher des Systems in Byte, wie ihn die Laufzeit sieht; 0 wenn unbekannt.</summary>
        Public Shared Function TotalBytes() As Long
            Try
                Return Math.Max(0L, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
            Catch
                Return 0
            End Try
        End Function

        ''' <summary>MemAvailable in Byte aus einer Datei im Aufbau von /proc/meminfo, 0 ohne die Zeile.</summary>
        Friend Shared Function ReadMemAvailable(path As String) As Long
            If Not File.Exists(path) Then Return 0
            For Each line In File.ReadLines(path)
                If Not line.StartsWith("MemAvailable:", StringComparison.Ordinal) Then Continue For
                Dim parts = line.Substring("MemAvailable:".Length).Trim().Split(" "c, StringSplitOptions.RemoveEmptyEntries)
                Dim kib As Long
                If parts.Length > 0 AndAlso Long.TryParse(parts(0), Globalization.NumberStyles.Integer,
                                                         Globalization.CultureInfo.InvariantCulture, kib) AndAlso kib > 0 Then
                    Return kib * 1024L
                End If
                Return 0
            Next
            Return 0
        End Function

        <StructLayout(LayoutKind.Sequential)>
        Private Structure MemoryStatusEx
            Public Length As UInteger
            Public MemoryLoad As UInteger
            Public TotalPhys As ULong
            Public AvailPhys As ULong
            Public TotalPageFile As ULong
            Public AvailPageFile As ULong
            Public TotalVirtual As ULong
            Public AvailVirtual As ULong
            Public AvailExtendedVirtual As ULong
        End Structure

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function GlobalMemoryStatusEx(ByRef buffer As MemoryStatusEx) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

    End Class

End Namespace
