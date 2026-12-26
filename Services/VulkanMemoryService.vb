Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.InteropServices

Namespace Services

    ''' <summary>Wie viel eigenen Speicher eine Grafikkarte hat - gefragt wird Vulkan selbst.
    '''
    ''' WOFUER. Die Kachelgroesse des Entrauschens entscheidet ueber den Speicherbedarf auf der
    ''' Karte, und der ist gemessen: eine 512er Kachel braucht rund 2,3 GB, eine 256er unter 900 MB.
    ''' Auf einer Karte mit 2 GB scheitert die grosse Kachel deshalb, und je nach Treiber nicht mit
    ''' einer Fehlermeldung, sondern mit einem Abbruch des ganzen Prozesses: die Ausnahme faellt
    ''' unter uns in der nativen Laufzeit und ruft dort terminate. Abfangen laesst sich das nicht,
    ''' nur vermeiden - und dafuer muss die Groesse des Speichers bekannt sein.
    '''
    ''' WARUM VULKAN UND NICHTS ANDERES. Weder .NET noch Avalonia noch Skia nennen die Kapazitaet
    ''' einer Karte: Skia kennt nur seinen EIGENEN Zwischenspeicher (GetResourceCacheLimit), und
    ''' Avalonias IPlatformGraphics hat gar keinen Adapterbegriff. Und selbst wenn - es waere die
    ''' Karte, auf der die OBERFLAECHE zeichnet, und die muss nicht die sein, auf der gerechnet wird
    ''' (siehe die Auswahl in <see cref="GpuAccelerationService"/>). Vulkan ist zugleich die
    ''' Schicht, auf der der Rechenanbieter selbst sitzt, die Antwort passt also zur Sache.
    '''
    ''' NUR WINDOWS UND LINUX. Unter macOS gibt es kein natives Vulkan, dort rechnet der Anbieter
    ''' ueber Metal. Das Gegenstueck waere MTLDevice.recommendedMaxWorkingSetSize; es fehlt hier
    ''' bewusst, weil der Fall dort nicht auftritt: Apple-Silicon teilt sich den Arbeitsspeicher und
    ''' liegt weit ueber dem, was die grosse Kachel braucht.
    '''
    ''' SCHEITERN IST ERLAUBT. Fehlt der Lader, kennt niemand die Karte oder antwortet Vulkan nicht,
    ''' kommt 0 zurueck und der Aufrufer bleibt beim bisherigen Verhalten. Ohne Lader gibt es
    ''' ohnehin keine Beschleunigung, die Frage stellt sich dann gar nicht.</summary>
    Public NotInheritable Class VulkanMemoryService

        Private Sub New()
        End Sub

        Private Const VkStructureTypeInstanceCreateInfo As Integer = 1
        ''' Der Speicherhaufen gehoert der Karte selbst - VK_MEMORY_HEAP_DEVICE_LOCAL_BIT.
        Private Const HeapDeviceLocal As ULong = 1UL

        Private Delegate Function CreateInstanceFn(createInfo As IntPtr, allocator As IntPtr, ByRef instance As IntPtr) As Integer
        Private Delegate Function EnumerateDevicesFn(instance As IntPtr, ByRef count As UInteger, devices As IntPtr()) As Integer
        Private Delegate Sub DevicePropertiesFn(device As IntPtr, properties As Byte())
        Private Delegate Sub MemoryPropertiesFn(device As IntPtr, properties As Byte())
        Private Delegate Sub MemoryProperties2Fn(device As IntPtr, properties As IntPtr)
        Private Delegate Function DeviceExtensionsFn(device As IntPtr, layer As IntPtr, ByRef count As UInteger, properties As Byte()) As Integer
        Private Delegate Sub DestroyInstanceFn(instance As IntPtr, allocator As IntPtr)

        ''' <summary>Was Vulkan ueber eine Karte sagt.</summary>
        Public NotInheritable Class VulkanDevice
            ''' Derselbe Schluessel, den GpuAccelerationService fuehrt: Hersteller und Geraet, hex.
            Public Property Key As String = ""
            Public Property Name As String = ""
            ''' Die GESAMTGROESSE des groessten kartenEIGENEN Speicherhaufens, in Mebibyte. 0 heisst
            ''' unbekannt. Kein freier Speicher und kein Budget: was andere Programme dort belegen,
            ''' steht hier nicht.
            Public Property DeviceLocalMiB As Integer
            ''' Die Treiberfassung, wie Vulkan sie meldet (driverVersion, je Hersteller anders
            ''' gepackt). Nur zum Vergleichen: eine andere Zahl heisst ein anderer Treiber.
            Public Property DriverVersion As UInteger
            ''' Die Art der Karte (VkPhysicalDeviceType): 1 im Prozessor, 2 eigene Karte, 3 virtuell,
            ''' 4 Prozessor. Nur eine eigene Karte hat Speicher, der ihr allein gehoert; bei der Grafik
            ''' im Prozessor ist der "eigene" Haufen ein Teil des Arbeitsspeichers.
            Public Property DeviceType As Integer
        End Class

        ''' <summary>VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU.</summary>
        Public Const DeviceTypeIntegrated As Integer = 1

        ''' <summary>VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU.</summary>
        Public Const DeviceTypeDiscrete As Integer = 2

        Private Shared ReadOnly _lock As New Object()
        Private Shared _checked As Boolean = False
        Private Shared _devices As New List(Of VulkanDevice)()

        ''' <summary>Alle Karten, die Vulkan nennt. Leer, wenn nicht gefragt werden konnte. Die
        ''' Abfrage laeuft EINMAL je Sitzung: sie legt eine Vulkan-Instanz an, und das kostet.</summary>
        Public Shared ReadOnly Property Devices As IReadOnlyList(Of VulkanDevice)
            Get
                SyncLock _lock
                    If Not _checked Then
                        _checked = True
                        _devices = QueryDevices()
                    End If
                    Return _devices
                End SyncLock
            End Get
        End Property

        ''' <summary>Die Treiberfassung der Karte mit diesem Schluessel als Text, oder leer, wenn
        ''' Vulkan sie nicht nennt. Verglichen wird wie beim Speicher nur Hersteller und Geraet.
        ''' Fragt Vulkan beim ersten Aufruf je Sitzung (siehe <see cref="Devices"/>).</summary>
        Public Shared Function DriverVersionFor(key As String) As String
            If String.IsNullOrWhiteSpace(key) Then Return ""
            Dim parts = key.Split(":"c)
            If parts.Length < 2 Then Return ""
            Dim wanted = parts(0) & ":" & parts(1)
            For Each device In Devices
                If String.Equals(device.Key, wanted, StringComparison.OrdinalIgnoreCase) AndAlso device.DriverVersion <> 0UI Then
                    Return "vulkan " & device.DriverVersion.ToString(Globalization.CultureInfo.InvariantCulture)
                End If
            Next
            Return ""
        End Function

        ''' <summary>Die GESAMTGROESSE des eigenen Speichers der Karte mit diesem Schluessel, in
        ''' Mebibyte. 0 heisst unbekannt - dann darf der Aufrufer NICHTS annehmen. Wie viel davon
        ''' gerade frei ist, sagt die Zahl nicht.
        '''
        ''' Der Schluessel von <see cref="GpuAccelerationService"/> traegt hinten den Steckplatz
        ''' ("10de:2d05:0000:02:00.0"), Vulkan kennt ihn nicht. Verglichen werden deshalb nur
        ''' Hersteller und Geraet. Zwei baugleiche Karten sind damit nicht unterscheidbar - sie
        ''' haben aber auch denselben Speicher.</summary>
        Public Shared Function DeviceLocalMiBFor(key As String) As Integer
            If String.IsNullOrWhiteSpace(key) Then Return 0
            Dim parts = key.Split(":"c)
            If parts.Length < 2 Then Return 0
            Dim wanted = parts(0) & ":" & parts(1)
            For Each device In Devices
                If String.Equals(device.Key, wanted, StringComparison.OrdinalIgnoreCase) Then Return device.DeviceLocalMiB
            Next
            Return 0
        End Function

        ''' <summary>Wie viel eigenen Speicher die Karte mit diesem Schluessel JETZT noch hat, ueber alle Programme, in
        ''' Mebibyte. 0 heisst unbekannt, auch bei zwei gleichen Karten: der Schluessel hier kennt den Steckplatz nicht,
        ''' und die Zahl gehoerte dann vielleicht zur anderen. Legt jedes Mal eine Vulkan-Instanz an, gehoert also nicht
        ''' auf den Anzeigefaden.</summary>
        Public Shared Function AvailableMiBFor(key As String) As Integer
            If String.IsNullOrWhiteSpace(key) Then Return 0
            Return MatchKeyMiB(key, QueryDevices(available:=True))
        End Function

        ''' <summary>Die Zuordnung hinter <see cref="AvailableMiBFor"/>, ohne Vulkan zu fragen: nur eine eigene Karte, und nur
        ''' wenn genau eine passt.</summary>
        Friend Shared Function MatchKeyMiB(key As String, devices As IEnumerable(Of VulkanDevice)) As Integer
            If String.IsNullOrWhiteSpace(key) OrElse devices Is Nothing Then Return 0
            Dim parts = key.Split(":"c)
            If parts.Length < 2 Then Return 0
            Dim wanted = parts(0) & ":" & parts(1)
            Dim matching = devices.Where(Function(d) d IsNot Nothing AndAlso String.Equals(d.Key, wanted, StringComparison.OrdinalIgnoreCase)).ToList()
            If matching.Count <> 1 OrElse matching(0).DeviceType <> DeviceTypeDiscrete Then Return 0
            Return matching(0).DeviceLocalMiB
        End Function

        ''' <summary>Der eigene Speicher der Karte, die <paramref name="renderer"/> nennt (GL_RENDERER
        ''' des Kontexts der Bildbearbeitung), in Mebibyte. 0 heisst unbekannt: kein Vulkan, keine
        ''' eindeutige Zuordnung, oder die Karte hat keinen eigenen Speicher (Grafik im Prozessor).
        ''' Fragt Vulkan beim ersten Aufruf je Sitzung (siehe <see cref="Devices"/>).</summary>
        Public Shared Function DedicatedMiBForRenderer(renderer As String) As Integer
            If String.IsNullOrWhiteSpace(renderer) Then Return 0
            Return MatchRendererMiB(renderer, Devices)
        End Function

        ''' <summary>Wie viel eigenen Speicher die Karte, die <paramref name="renderer"/> nennt, JETZT noch hat, ueber
        ''' alle Programme, in Mebibyte. 0 heisst unbekannt: kein Vulkan 1.1, kein VK_EXT_memory_budget, keine
        ''' eindeutige Zuordnung oder eine Karte ohne eigenen Speicher. Legt jedes Mal eine Vulkan-Instanz an, gehoert
        ''' also nicht auf den Anzeigefaden.</summary>
        Public Shared Function AvailableMiBForRenderer(renderer As String) As Integer
            If String.IsNullOrWhiteSpace(renderer) Then Return 0
            ' Dieselbe Zuordnung wie beim ganzen Speicher; QueryDevices traegt hier den freien ein.
            Return MatchRendererMiB(renderer, QueryDevices(available:=True))
        End Function

        ''' <summary>Die Zuordnung hinter <see cref="DedicatedMiBForRenderer"/>, ohne Vulkan zu fragen.
        '''
        ''' Der Name im Kontext und der Name bei Vulkan sind nicht gleich geschrieben: der Treiber haengt
        ''' "/PCIe/SSE2" an, Mesa stellt "Mesa " voran und schreibt in Klammern Treiber und Chip, unter
        ''' Windows steht alles in "ANGLE (...)". Verglichen wird deshalb der Name ohne diese Zusaetze;
        ''' reicht das nicht, gilt die Karte, deren Name am laengsten im Text des Kontexts vorkommt (so
        ''' bleibt "RTX 3060 Ti" von "RTX 3060" getrennt). Nur eigene Karten zaehlen. Tragen mehrere
        ''' Karten denselben Namen mit verschiedenem Speicher, gilt der kleinste.</summary>
        Friend Shared Function MatchRendererMiB(renderer As String, devices As IEnumerable(Of VulkanDevice)) As Integer
            If String.IsNullOrWhiteSpace(renderer) OrElse devices Is Nothing Then Return 0
            Dim discrete = devices.Where(Function(d) d IsNot Nothing AndAlso d.DeviceType = DeviceTypeDiscrete AndAlso
                                                     d.DeviceLocalMiB > 0 AndAlso Not String.IsNullOrWhiteSpace(d.Name)).ToList()
            If discrete.Count = 0 Then Return 0
            Dim wanted = NormalizeCardName(renderer)
            Dim exact = discrete.Where(Function(d) String.Equals(NormalizeCardName(d.Name), wanted, StringComparison.OrdinalIgnoreCase)).ToList()
            If exact.Count > 0 Then Return exact.Min(Function(d) d.DeviceLocalMiB)
            Dim text = " " & renderer.Replace("/"c, " "c).Replace(","c, " "c).Replace("("c, " "c).Replace(")"c, " "c) & " "
            Dim best As List(Of VulkanDevice) = Nothing
            Dim bestLength = 0
            For Each d In discrete
                Dim name = NormalizeCardName(d.Name)
                If name.Length = 0 Then Continue For
                ' Als ganzes Wort: "RTX 3060" passt nicht in "RTX 30600".
                If text.IndexOf(" " & name & " ", StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
                If name.Length > bestLength Then
                    bestLength = name.Length
                    best = New List(Of VulkanDevice) From {d}
                ElseIf name.Length = bestLength Then
                    best.Add(d)
                End If
            Next
            If best Is Nothing Then Return 0
            Return best.Min(Function(d) d.DeviceLocalMiB)
        End Function

        ''' <summary>Der Name einer Karte ohne die Zusaetze von Treiber und Mesa: alles ab "/", ein
        ''' fuehrendes "Mesa " und Klammern am Ende fallen weg. Auch fuer den Anzeigenamen in
        ''' <see cref="GpuAccelerationService"/>: Mesa haengt Treiber und Chip in Klammern an
        ''' ("AMD Radeon Graphics (RADV RENOIR)").</summary>
        Friend Shared Function NormalizeCardName(name As String) As String
            If name Is Nothing Then Return ""
            Dim s = name.Trim()
            Dim slash = s.IndexOf("/"c)
            If slash >= 0 Then s = s.Substring(0, slash).Trim()
            If s.StartsWith("Mesa ", StringComparison.OrdinalIgnoreCase) Then s = s.Substring(5).Trim()
            While s.EndsWith(")", StringComparison.Ordinal)
                Dim open = s.LastIndexOf("("c)
                If open <= 0 Then Exit While
                s = s.Substring(0, open).Trim()
            End While
            Return s
        End Function

        ''' <summary>Der Name der Karte aus GL_RENDERER fuer die Anzeige. Unter Windows steht er im zweiten Feld von
        ''' "ANGLE (Hersteller, Name (0x1234) Direct3D11 vs_5_0 ps_5_0, D3D11)".</summary>
        Friend Shared Function CardNameOf(renderer As String) As String
            Dim s = If(renderer, "").Trim()
            If s.StartsWith("ANGLE (", StringComparison.OrdinalIgnoreCase) Then
                Dim fields = s.Substring(7).Split(","c)
                If fields.Length > 1 Then s = fields(1).Trim()
                For Each marker In {" (0x", " Direct3D"}
                    Dim at = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase)
                    If at > 0 Then s = s.Substring(0, at)
                Next
                Return s.Trim()
            End If
            Return NormalizeCardName(s)
        End Function

        Private Shared Function LibraryCandidates() As String()
            If OperatingSystem.IsWindows() Then Return {"vulkan-1.dll"}
            Return {"libvulkan.so.1", "libvulkan.so"}
        End Function

        ''' <summary>Fragt Vulkan nach den Karten. Mit <paramref name="available"/> steht in
        ''' <see cref="VulkanDevice.DeviceLocalMiB"/> der gerade freie Speicher statt des ganzen, 0 wenn unbekannt.</summary>
        Private Shared Function QueryDevices(Optional available As Boolean = False) As List(Of VulkanDevice)
            Dim result As New List(Of VulkanDevice)()
            ' macOS hat kein natives Vulkan, und das ist dort keine Stoerung, sondern die Bauart:
            ' gerechnet wird ueber Metal. Ohne diesen Ausstieg stuende in jedem Mac-Log eine Zeile
            ' ueber eine fehlende Bibliothek, die dort gar nicht fehlen KANN - eine Meldung, die
            ' beim Suchen in die falsche Richtung zeigt.
            If OperatingSystem.IsMacOS() Then Return result

            Dim library As IntPtr = IntPtr.Zero
            For Each candidate In LibraryCandidates()
                If NativeLibrary.TryLoad(candidate, library) Then Exit For
            Next
            If library = IntPtr.Zero Then
                DiagnosticLogService.LogAlways("Grafik", "Vulkan nicht ladbar - Speichergroesse der Karte unbekannt")
                Return result
            End If

            Dim instance As IntPtr = IntPtr.Zero
            Dim createInfo As IntPtr = IntPtr.Zero
            Dim applicationInfo As IntPtr = IntPtr.Zero
            Dim destroy As DestroyInstanceFn = Nothing
            Try
                Dim create = GetExport(Of CreateInstanceFn)(library, "vkCreateInstance")
                Dim enumerate = GetExport(Of EnumerateDevicesFn)(library, "vkEnumeratePhysicalDevices")
                Dim deviceProps = GetExport(Of DevicePropertiesFn)(library, "vkGetPhysicalDeviceProperties")
                Dim memoryProps = GetExport(Of MemoryPropertiesFn)(library, "vkGetPhysicalDeviceMemoryProperties")
                destroy = GetExport(Of DestroyInstanceFn)(library, "vkDestroyInstance")

                ' VkInstanceCreateInfo: nur der Typ wird gebraucht, alles andere bleibt null. Wir
                ' wollen weder Erweiterungen noch Schichten, nur die Geraeteliste.
                createInfo = Marshal.AllocHGlobal(64)
                For i = 0 To 63
                    Marshal.WriteByte(createInfo, i, 0)
                Next
                Marshal.WriteInt32(createInfo, 0, VkStructureTypeInstanceCreateInfo)
                If available Then
                    ' VkApplicationInfo mit Fassung 1.1 (Versatz 44): ohne sie gibt es die Abfrage des Budgets nicht.
                    applicationInfo = Marshal.AllocHGlobal(48)
                    For i = 0 To 47
                        Marshal.WriteByte(applicationInfo, i, 0)
                    Next
                    Marshal.WriteInt32(applicationInfo, 44, (1 << 22) Or (1 << 12))
                    Marshal.WriteIntPtr(createInfo, 24, applicationInfo)
                End If

                If create(createInfo, IntPtr.Zero, instance) <> 0 OrElse instance = IntPtr.Zero Then
                    DiagnosticLogService.LogAlways("Grafik", "Vulkan-Instanz liess sich nicht anlegen")
                    Return result
                End If

                Dim count As UInteger = 0
                enumerate(instance, count, Nothing)
                If count = 0UI Then Return result
                ' NICHT "handles" nennen: Handles ist ein VB-Schluesselwort, und die Sprache
                ' unterscheidet keine Gross- und Kleinschreibung.
                Dim found(CInt(count) - 1) As IntPtr
                enumerate(instance, count, found)

                For Each handle In found
                    If handle = IntPtr.Zero Then Continue For
                    Dim device = ReadDevice(handle, deviceProps, memoryProps)
                    If available Then device.DeviceLocalMiB = ReadAvailableMiB(library, handle)
                    result.Add(device)
                Next
                If available Then Return result

                DiagnosticLogService.LogAlways("Grafik",
                    "Vulkan meldet " & result.Count.ToString() & " Karte(n): " &
                    String.Join(", ", result.Select(Function(d) $"{d.Name} [{d.Key}] {d.DeviceLocalMiB} MiB")))
            Catch ex As Exception
                ' Eine Karte, deren Speicher unbekannt bleibt, ist kein Fehler - der Aufrufer
                ' rechnet dann wie bisher. Deshalb nur eine Zeile, kein Weiterreichen.
                DiagnosticLogService.LogAlways("Grafik", $"Vulkan-Abfrage gescheitert: {ex.GetType().Name}")
                result.Clear()
            Finally
                Try
                    ' Die Instanz muss weg, BEVOR die Bibliothek entladen wird - danach zeigt der
                    ' Zeiger ins Leere.
                    If instance <> IntPtr.Zero AndAlso destroy IsNot Nothing Then destroy(instance, IntPtr.Zero)
                Catch
                End Try
                If createInfo <> IntPtr.Zero Then Marshal.FreeHGlobal(createInfo)
                If applicationInfo <> IntPtr.Zero Then Marshal.FreeHGlobal(applicationInfo)
                NativeLibrary.Free(library)
            End Try
            Return result
        End Function

        ''' <summary>Die beiden Bloecke werden als rohe Bytes gelesen und von Hand zerlegt. Ein
        ''' Structure mit passendem Aufbau waere schoener, aber VkPhysicalDeviceMemoryProperties
        ''' enthaelt zwei feste Felder mit 32 bzw. 16 Eintraegen - in VB waeren das zwei eigene
        ''' Typen samt Ausrichtungsfragen, und falsch ausgerichtet liest man stillschweigend Unsinn.
        ''' Ueber die Versaetze steht die Rechnung dagegen im Klartext da.</summary>
        Private Shared Function ReadDevice(handle As IntPtr,
                                           deviceProps As DevicePropertiesFn,
                                           memoryProps As MemoryPropertiesFn) As VulkanDevice
            ' VkPhysicalDeviceProperties: apiVersion(4) driverVersion(4) vendorID(4) deviceID(4)
            ' deviceType(4) deviceName(256) ...
            Dim props(1023) As Byte
            deviceProps(handle, props)
            Dim driverVersion = BitConverter.ToUInt32(props, 4)
            Dim vendorId = BitConverter.ToUInt32(props, 8)
            Dim deviceId = BitConverter.ToUInt32(props, 12)
            Dim deviceType = CInt(Math.Min(CUInt(Integer.MaxValue), BitConverter.ToUInt32(props, 16)))
            Dim name = Text.Encoding.ASCII.GetString(props, 20, 256).TrimEnd(ChrW(0)).Trim()

            ' VkPhysicalDeviceMemoryProperties: memoryTypeCount(4) memoryTypes(32 * 8)
            ' memoryHeapCount(4) memoryHeaps(16 * 16). Ein VkMemoryHeap ist size(8) + flags(4),
            ' auf 8 ausgerichtet, also 16 Byte je Eintrag.
            Dim memory(1023) As Byte
            memoryProps(handle, memory)
            Const heapsOffset As Integer = 4 + 32 * 8 + 4
            Dim heapCount = CInt(Math.Min(16UI, BitConverter.ToUInt32(memory, 4 + 32 * 8)))
            Dim largest As ULong = 0UL
            For i = 0 To heapCount - 1
                Dim size = BitConverter.ToUInt64(memory, heapsOffset + i * 16)
                Dim flags = CULng(BitConverter.ToUInt32(memory, heapsOffset + i * 16 + 8))
                If (flags And HeapDeviceLocal) <> 0UL AndAlso size > largest Then largest = size
            Next

            Return New VulkanDevice With {
                .Key = $"{vendorId:x4}:{deviceId:x4}",
                .Name = name,
                .DriverVersion = driverVersion,
                .DeviceType = deviceType,
                .DeviceLocalMiB = CInt(Math.Min(Integer.MaxValue, CLng(largest \ (1024UL * 1024UL))))
            }
        End Function

        ''' <summary>Der freie Speicher des groessten kartenEIGENEN Haufens in Mebibyte, 0 wenn unbekannt: Budget minus
        ''' eigene Belegung (VK_EXT_memory_budget). Das Budget beruecksichtigt, was andere Programme belegen.</summary>
        Private Shared Function ReadAvailableMiB(library As IntPtr, handle As IntPtr) As Integer
            Dim entry As IntPtr
            If Not NativeLibrary.TryGetExport(library, "vkGetPhysicalDeviceMemoryProperties2", entry) Then Return 0
            Dim listExtensions = GetExport(Of DeviceExtensionsFn)(library, "vkEnumerateDeviceExtensionProperties")
            Dim deviceProps = GetExport(Of DevicePropertiesFn)(library, "vkGetPhysicalDeviceProperties")
            Dim props(1023) As Byte
            deviceProps(handle, props)
            If BitConverter.ToUInt32(props, 0) < CUInt((1 << 22) Or (1 << 12)) Then Return 0
            ' VkExtensionProperties: Name (256) und Fassung (4).
            Dim count As UInteger = 0
            If listExtensions(handle, IntPtr.Zero, count, Nothing) <> 0 OrElse count = 0UI Then Return 0
            Dim extensions(CInt(count) * 260 - 1) As Byte
            If listExtensions(handle, IntPtr.Zero, count, extensions) < 0 Then Return 0
            Dim supported = Enumerable.Range(0, CInt(count)).Any(
                Function(i) Text.Encoding.ASCII.GetString(extensions, i * 260, 256).Split(ChrW(0))(0) = "VK_EXT_memory_budget")
            If Not supported Then Return 0

            ' VkPhysicalDeviceMemoryProperties2: sType(4) + 4, pNext(8), dann derselbe Block wie in ReadDevice (520).
            ' VkPhysicalDeviceMemoryBudgetPropertiesEXT: sType(4) + 4, pNext(8), heapBudget(16 * 8), heapUsage(16 * 8).
            Const propertiesSize As Integer = 16 + 520, budgetSize As Integer = 16 + 256
            Dim block = Marshal.AllocHGlobal(propertiesSize + budgetSize)
            Try
                Dim values(propertiesSize + budgetSize - 1) As Byte
                Marshal.Copy(values, 0, block, values.Length)
                Marshal.WriteInt32(block, 0, 1000059006)
                Marshal.WriteIntPtr(block, 8, block + propertiesSize)
                Marshal.WriteInt32(block, propertiesSize, 1000237000)
                Marshal.GetDelegateForFunctionPointer(Of MemoryProperties2Fn)(entry)(handle, block)
                Marshal.Copy(block, values, 0, values.Length)
                Const heapsOffset As Integer = 16 + 4 + 32 * 8 + 4
                Dim heapCount = CInt(Math.Min(16UI, BitConverter.ToUInt32(values, heapsOffset - 4)))
                Dim largest As ULong = 0UL
                Dim free As ULong = 0UL
                For i = 0 To heapCount - 1
                    Dim size = BitConverter.ToUInt64(values, heapsOffset + i * 16)
                    Dim flags = CULng(BitConverter.ToUInt32(values, heapsOffset + i * 16 + 8))
                    If (flags And HeapDeviceLocal) = 0UL OrElse size <= largest Then Continue For
                    largest = size
                    Dim budget = BitConverter.ToUInt64(values, propertiesSize + 16 + i * 8)
                    Dim used = BitConverter.ToUInt64(values, propertiesSize + 16 + 128 + i * 8)
                    free = If(budget > used, budget - used, 0UL)
                Next
                If largest = 0UL Then Return 0
                ' Eine volle Karte ist nicht unbekannt: 0 hiesse das, deshalb mindestens 1.
                Return CInt(Math.Max(1L, Math.Min(Integer.MaxValue, CLng(free \ (1024UL * 1024UL)))))
            Finally
                Marshal.FreeHGlobal(block)
            End Try
        End Function

        Private Shared Function GetExport(Of T)(library As IntPtr, name As String) As T
            Return Marshal.GetDelegateForFunctionPointer(Of T)(NativeLibrary.GetExport(library, name))
        End Function

    End Class

End Namespace
