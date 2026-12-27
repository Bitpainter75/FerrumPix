Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Runtime.Versioning

Namespace Services

    ''' <summary>Unter welcher Programmfassung und welchem Grafiktreiber ein Abbruch mitten in der
    ''' Arbeit der Karte entstand. Die Sperren der Bildbearbeitung (<see cref="GpuImageService"/>) und
    ''' der Anzeige im Reglerzug (Controls.GpuDragDisplay) gelten nur, solange beides gleich ist.
    '''
    ''' DER TREIBER WIRD NICHT GELADEN: gelesen werden nur Dateien, Dateinamen und die Registrierung.
    ''' Gefragt wird frueh beim Start (vor Avalonia) und gerade dann, wenn der Treiber zuletzt
    ''' abstuerzte oder haengte; eine Abfrage ueber Vulkan oder OpenGL koennte genau dort wieder
    ''' stehen bleiben, und jeder Start endete darin.
    '''
    ''' ES ENTSTEHT KEINE STARTSCHLEIFE: ein Abbruch unter der neuen Fassung traegt deren Stempel und
    ''' zaehlt wieder gegen dieselbe Grenze.</summary>
    Public NotInheritable Class GpuCrashStamp

        Private Sub New()
        End Sub

        Private Const Separator As String = " / "

        ''' <summary>Der Pruefstand setzt hier einen Treiber ein; Nothing fragt das System.</summary>
        Friend Shared Property DriverOverride As String

        ''' <summary>Einmal je Prozess gelesen: wird die Anwendung oder der Treiber im laufenden Betrieb
        ''' ersetzt, arbeitet dieser Prozess weiter mit dem alten Stand.</summary>
        Private Shared ReadOnly _own As New Lazy(Of String)(Function() Build(NativeStartGuard.CurrentStamp(), ReadDriver()))

        Friend Shared ReadOnly Property Current As String
            Get
                If DriverOverride IsNot Nothing OrElse Not String.IsNullOrEmpty(NativeStartGuard.StampOverride) Then
                    Return Build(NativeStartGuard.CurrentStamp(), If(DriverOverride, ReadDriver()))
                End If
                Return _own.Value
            End Get
        End Property

        ''' <summary>Der Stempel steht in Merkdateien, die nach Zeilen und Strichpunkten getrennt sind.</summary>
        Private Shared Function Build(program As String, driver As String) As String
            Return Clean(program) & Separator & Clean(driver)
        End Function

        Private Shared Function Clean(text As String) As String
            Return If(text, "").Replace(vbCr, " ").Replace(vbLf, " ").Replace(";"c, ","c).Replace(Separator, " ").Trim()
        End Function

        ''' <summary>Gilt dieser Stempel noch? Leer stammt aus einer Fassung, die noch keinen schrieb,
        ''' also aus einer anderen. Ist der Treiber auf einer Seite unbekannt, entscheidet allein die
        ''' Programmfassung.</summary>
        Friend Shared Function Matches(stamp As String) As Boolean
            If String.IsNullOrEmpty(stamp) Then Return False
            Dim now = Split(Current), before = Split(stamp)
            If Not String.Equals(now.Program, before.Program, StringComparison.Ordinal) Then Return False
            Return now.Driver.Length = 0 OrElse before.Driver.Length = 0 OrElse
                   String.Equals(now.Driver, before.Driver, StringComparison.Ordinal)
        End Function

        ''' <summary>Ist der Treiber unbekannt, endet der Stempel mit dem Trenner, und beim Lesen der
        ''' Merkdatei geht dessen letztes Leerzeichen verloren. Hier kommt es wieder hinzu.</summary>
        Private Shared Function Split(stamp As String) As (Program As String, Driver As String)
            stamp = stamp.TrimEnd() & " "
            Dim at = stamp.LastIndexOf(Separator, StringComparison.Ordinal)
            If at < 0 Then Return (stamp.Trim(), "")
            Return (stamp.Substring(0, at).Trim(), stamp.Substring(at + Separator.Length).Trim())
        End Function

        ''' <summary>Die Fassungen aller Grafiktreiber des Rechners, oder leer. Bei zwei Karten verschiedener
        ''' Hersteller genuegt also ein neuer Treiber fuer eine davon.</summary>
        Private Shared Function ReadDriver() As String
            Try
                If OperatingSystem.IsWindows() Then Return ReadWindowsDrivers()
                If OperatingSystem.IsMacOS() Then Return "macos " & Environment.OSVersion.Version.ToString()
                If OperatingSystem.IsLinux() Then Return ReadLinuxDrivers()
            Catch
                ' Unbekannt: dann entscheidet die Programmfassung.
            End Try
            Return ""
        End Function

        ''' <summary>NVIDIA nennt das Kernmodul seine Fassung; Mesa traegt sie im Namen seiner Bibliothek
        ''' (libgallium-26.1.0.so). Der dritte Ordner ist der von Flatpak, der letzte der von NixOS.</summary>
        Private Shared Function ReadLinuxDrivers() As String
            Dim found As New List(Of String)()
            Const NvidiaVersion As String = "/proc/driver/nvidia/version"
            If File.Exists(NvidiaVersion) Then found.Add(If(File.ReadLines(NvidiaVersion).FirstOrDefault(), ""))
            For Each folder In {"/usr/lib64", "/usr/lib", "/usr/lib/x86_64-linux-gnu/GL/default/lib",
                                "/usr/lib/aarch64-linux-gnu/GL/default/lib", "/usr/lib/x86_64-linux-gnu",
                                "/usr/lib/aarch64-linux-gnu", "/run/opengl-driver/lib"}
                If Not Directory.Exists(folder) Then Continue For
                Dim library = Directory.EnumerateFiles(folder, "libgallium-*.so").
                    Select(Function(f) Path.GetFileNameWithoutExtension(f)).OrderBy(Function(n) n, StringComparer.Ordinal).FirstOrDefault()
                If library Is Nothing Then Continue For
                found.Add(library)
                Exit For
            Next
            Return String.Join(", ", found)
        End Function

        ''' <summary>Die Fassung jedes Anzeigetreibers aus der Registrierung (Geraeteklasse Grafikkarten).</summary>
        <SupportedOSPlatform("windows")>
        Private Shared Function ReadWindowsDrivers() As String
            Dim found As New SortedSet(Of String)(StringComparer.Ordinal)
            Using displayClass = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                "SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}")
                If displayClass Is Nothing Then Return ""
                For Each name In displayClass.GetSubKeyNames().Where(Function(n) n.Length = 4 AndAlso n.All(AddressOf Char.IsAsciiDigit))
                    Try
                        Using adapter = displayClass.OpenSubKey(name)
                            Dim version = TryCast(adapter?.GetValue("DriverVersion"), String)
                            If Not String.IsNullOrEmpty(version) Then found.Add(version)
                        End Using
                    Catch
                        ' Ein nicht lesbarer Eintrag zaehlt nicht mit.
                    End Try
                Next
            End Using
            Return String.Join(", ", found)
        End Function

    End Class

End Namespace
