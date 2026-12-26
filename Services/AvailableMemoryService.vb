Imports System
Imports System.IO
Imports System.Linq
Imports System.Runtime.InteropServices

Namespace Services

    ''' <summary>
    ''' Wie viel Arbeitsspeicher das System gerade frei hat, fuer eine Abweisung oder Warnung VOR einem
    ''' grossen Lauf (Zusammenfuegen mehrerer Aufnahmen).
    '''
    ''' JE SYSTEM: unter Linux MemAvailable aus /proc/meminfo (die Schaetzung des Kerns samt
    ''' freigebbarem Seitenspeicher, auch im Flatpak lesbar), begrenzt durch die cgroup des Prozesses
    ''' (<see cref="CgroupAvailableBytes"/>), denn im Behaelter nennt /proc/meminfo den ganzen Rechner;
    ''' unter Windows GlobalMemoryStatusEx.
    ''' Sonst (macOS) der Stand der Laufzeit beim letzten Aufraeumen: Gesamtspeicher minus Last des
    ''' ganzen Systems (GCMemoryInfo.MemoryLoadBytes). Der ist aelter, aber ohne eigene Anbindung zu
    ''' haben.
    ''' </summary>
    Public NotInheritable Class AvailableMemoryService

        Private Sub New()
        End Sub

        ''' <summary>Ersetzt fuer die Pruefung den freien Speicher (Byte), nur in deren Ausfuehrungskontext.</summary>
        Friend Shared ReadOnly AvailableBytesForChecks As New Threading.AsyncLocal(Of Long?)()

        ''' <summary>Freier Speicher in Byte, 0 wenn unbekannt.</summary>
        Public Shared Function AvailableBytes() As Long
            If AvailableBytesForChecks.Value.HasValue Then Return AvailableBytesForChecks.Value.Value
            Try
                If OperatingSystem.IsLinux() Then
                    Dim fromKernel = ReadMemAvailable("/proc/meminfo")
                    ' Im Behaelter (Docker, systemd-Scope mit Grenze) nennt /proc/meminfo den ganzen
                    ' Rechner; die Grenze der cgroup ist dann die engere. Der kleinere Wert gilt.
                    Dim fromCgroup = CgroupAvailableBytes("/proc/self/cgroup", "/sys/fs/cgroup")
                    If fromCgroup > 0 AndAlso (fromKernel <= 0 OrElse fromCgroup < fromKernel) Then Return fromCgroup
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

        ''' <summary>Ab dieser Grenze gilt eine cgroup v1 als unbegrenzt (der Kern schreibt dort fast
        ''' Long.MaxValue, abgerundet auf eine Seite).</summary>
        Private Const UnlimitedCgroupBytes As Long = 1L << 60

        ''' <summary>Was die cgroup dieses Prozesses noch zulaesst, in Byte; 0, wenn es keine Grenze gibt
        ''' oder nichts lesbar ist. Gelesen wird der Eintrag in <paramref name="procCgroupPath"/>
        ''' (Aufbau von /proc/self/cgroup) und die Dateien unter <paramref name="cgroupMount"/> (Aufbau
        ''' von /sys/fs/cgroup):
        ''' v2 (Zeile "0::/pfad"): memory.max und memory.current, fuer die eigene Gruppe und jede
        ''' darueber, denn die Grenze steht oft an einer Elterngruppe; der kleinste Rest gilt.
        ''' v1 (Zeile mit "memory"): memory.limit_in_bytes und memory.usage_in_bytes unter memory/, ebenso
        ''' mit den Gruppen darueber.
        ''' Wie MemAvailable zaehlt freigebbarer Seitenspeicher als frei: inactive_file
        ''' (v1 total_inactive_file) aus memory.stat geht vom Verbrauch ab. Liegt der Pfad aus der
        ''' Zeile nicht unter dem Einhaengepunkt (im Behaelter mit eigenem Namensraum), gilt dessen
        ''' Wurzel.</summary>
        Friend Shared Function CgroupAvailableBytes(procCgroupPath As String, cgroupMount As String) As Long
            Try
                If Not File.Exists(procCgroupPath) OrElse Not Directory.Exists(cgroupMount) Then Return 0
                Dim v2Path As String = Nothing
                Dim v1Path As String = Nothing
                For Each line In File.ReadLines(procCgroupPath)
                    Dim parts = line.Split(":"c, 3)
                    If parts.Length <> 3 Then Continue For
                    If parts(0) = "0" AndAlso parts(1).Length = 0 Then
                        v2Path = parts(2)
                    ElseIf parts(1).Split(","c).Contains("memory") Then
                        v1Path = parts(2)
                    End If
                Next
                If v1Path IsNot Nothing Then
                    Dim available = SmallestCgroupRemaining(Path.Combine(cgroupMount, "memory"), v1Path,
                                                            "memory.limit_in_bytes", "memory.usage_in_bytes", "total_inactive_file")
                    If available > 0 Then Return available
                End If
                If v2Path IsNot Nothing Then
                    Return SmallestCgroupRemaining(cgroupMount, v2Path, "memory.max", "memory.current", "inactive_file")
                End If
            Catch
            End Try
            Return 0
        End Function

        ''' <summary>Der kleinste Rest der eigenen Gruppe und jeder darueber bis zum Einhaengepunkt; 0 ohne
        ''' Grenze.</summary>
        Private Shared Function SmallestCgroupRemaining(mount As String, groupPath As String, limitFile As String,
                                                        usageFile As String, inactiveKey As String) As Long
            Dim directoryPath = ResolveCgroupDirectory(mount, groupPath)
            Dim best = 0L
            Dim rootFull = Path.GetFullPath(mount).TrimEnd(Path.DirectorySeparatorChar)
            While directoryPath IsNot Nothing
                Dim available = CgroupRemaining(directoryPath, limitFile, usageFile, inactiveKey)
                If available > 0 AndAlso (best = 0 OrElse available < best) Then best = available
                Dim full = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar)
                If String.Equals(full, rootFull, StringComparison.Ordinal) Then Exit While
                directoryPath = Path.GetDirectoryName(full)
                If directoryPath Is Nothing OrElse directoryPath.Length < rootFull.Length Then Exit While
            End While
            Return best
        End Function

        ''' <summary>Der Ordner der Gruppe unter dem Einhaengepunkt, sonst der Einhaengepunkt selbst.</summary>
        Private Shared Function ResolveCgroupDirectory(mount As String, groupPath As String) As String
            Dim relative = If(groupPath, "").TrimStart("/"c)
            If relative.Length > 0 Then
                Dim candidate = Path.Combine(mount, relative)
                If Directory.Exists(candidate) Then Return candidate
            End If
            Return mount
        End Function

        ''' <summary>Grenze minus Verbrauch (ohne freigebbaren Seitenspeicher) einer Gruppe; 0 ohne
        ''' Grenze ("max", unbegrenzt) oder ohne lesbare Dateien, mindestens 1 bei erschoepfter Grenze.</summary>
        Private Shared Function CgroupRemaining(directoryPath As String, limitFile As String, usageFile As String, inactiveKey As String) As Long
            Dim limit = ReadCgroupNumber(Path.Combine(directoryPath, limitFile))
            If limit <= 0 OrElse limit >= UnlimitedCgroupBytes Then Return 0
            Dim usage = ReadCgroupNumber(Path.Combine(directoryPath, usageFile))
            If usage < 0 Then Return 0
            Dim inactive = 0L
            Dim statPath = Path.Combine(directoryPath, "memory.stat")
            If File.Exists(statPath) Then
                For Each line In File.ReadLines(statPath)
                    Dim parts = line.Split(" "c, StringSplitOptions.RemoveEmptyEntries)
                    If parts.Length = 2 AndAlso parts(0) = inactiveKey Then
                        Long.TryParse(parts(1), Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture, inactive)
                        Exit For
                    End If
                Next
            End If
            Dim used = Math.Max(0L, usage - Math.Max(0L, inactive))
            Return Math.Max(1L, limit - used)
        End Function

        ''' <summary>Eine Zahl aus einer cgroup-Datei; -1 bei "max", fehlender Datei oder Unlesbarem.</summary>
        Private Shared Function ReadCgroupNumber(filePath As String) As Long
            If Not File.Exists(filePath) Then Return -1
            Dim text = File.ReadAllText(filePath).Trim()
            Dim value As Long
            If Long.TryParse(text, Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture, value) Then Return value
            Return -1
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
