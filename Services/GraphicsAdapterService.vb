Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Runtime.Versioning
Imports System.Text
Imports Avalonia
Imports Avalonia.Platform

Namespace Services

    ''' <summary>Welche Grafikkarten im Rechner stecken, vom System gefragt statt von der Laufzeit der Modelle
    ''' (<see cref="GpuAccelerationService"/>), und unter Windows die Wahl der Karte fuer Fenster, Bildbearbeitung
    ''' und Fokusstapel.
    '''
    ''' WINDOWS: Avalonia legt sein Direct3D-Geraet auf der ersten Karte an, die DXGI nennt. Auf einem Laptop
    ''' mit zwei Karten ist das oft die im Prozessor, und <see cref="GpuImageService"/> bekommt seinen Kontext von
    ''' dort. Avalonia fragt dafuer <c>GraphicsAdapterSelectionCallback</c>; hier steht die Antwort. Das Gegenstueck
    ''' unter Linux ist <see cref="GpuImageService.ApplyRenderOffloadEnvironment"/>. Unter macOS laesst sich die
    ''' Karte nicht vorgeben.</summary>
    Public NotInheritable Class GraphicsAdapterService

        Private Sub New()
        End Sub

        ''' <summary>Eine Karte, wie DXGI sie nennt, in der Reihenfolge von DXGI.</summary>
        Friend NotInheritable Class DxgiAdapter
            Public Property Name As String = ""
            Public Property VendorId As UInteger
            Public Property DeviceId As UInteger
            ''' <summary>Die Kennung der Karte in dieser Sitzung, Byte fuer Byte wie in DXGI_ADAPTER_DESC1.</summary>
            Public Property Luid As Byte() = Array.Empty(Of Byte)()
            Public Property DedicatedBytes As ULong
            Public Property IsSoftware As Boolean
            ''' <summary>Der Platz in der Reihenfolge nach Leistung, 0 die staerkste; -1 unbekannt.</summary>
            Public Property PerformanceRank As Integer = -1
        End Class

        Private Shared ReadOnly _lock As New Object()
        Private Shared _cards As IReadOnlyList(Of GpuAccelerationService.GpuDeviceInfo)

        ''' <summary>Die Karten des Systems ohne Software-Renderer, einmal je Sitzung gefragt. Leer unter macOS und
        ''' wenn die Abfrage scheitert. Laedt weder die Laufzeit der Modelle noch Vulkan.</summary>
        Public Shared Function SystemCards() As IReadOnlyList(Of GpuAccelerationService.GpuDeviceInfo)
            SyncLock _lock
                If _cards Is Nothing Then
                    Try
                        _cards = ReadSystemCards()
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Grafik", ex)
                        _cards = Array.Empty(Of GpuAccelerationService.GpuDeviceInfo)()
                    End Try
                End If
                Return _cards
            End SyncLock
        End Function

        Private Shared Function ReadSystemCards() As IReadOnlyList(Of GpuAccelerationService.GpuDeviceInfo)
            Dim result As New List(Of GpuAccelerationService.GpuDeviceInfo)()
            If OperatingSystem.IsWindows() Then
                For Each adapter In ReadDxgiAdapters()
                    If adapter.IsSoftware Then Continue For
                    result.Add(GpuAccelerationService.SystemCardInfo(adapter.VendorId, adapter.DeviceId, adapter.Name, ""))
                Next
            ElseIf OperatingSystem.IsLinux() Then
                For Each card In GpuImageService.ReadDrmCards()
                    result.Add(GpuAccelerationService.SystemCardInfo(CUInt(card.VendorId), CUInt(card.DeviceId), "", card.PciAddress))
                Next
            End If
            GpuAccelerationService.CompleteFacts(result, Nothing)
            Return result
        End Function

        ''' <summary>Der Eintrag, den ein gespeicherter Schluessel meint: erst genau, sonst derselbe Hersteller und
        ''' dasselbe Geraet, denn der Steckplatz am Ende heisst je nach Quelle anders oder fehlt. -1 ohne Treffer.</summary>
        Friend Shared Function IndexOfKey(keys As IReadOnlyList(Of String), wanted As String) As Integer
            If keys Is Nothing OrElse String.IsNullOrWhiteSpace(wanted) Then Return -1
            For i = 0 To keys.Count - 1
                If String.Equals(keys(i), wanted, StringComparison.OrdinalIgnoreCase) Then Return i
            Next
            Dim card = CardPart(wanted)
            If card.Length = 0 Then Return -1
            For i = 0 To keys.Count - 1
                If String.Equals(CardPart(keys(i)), card, StringComparison.OrdinalIgnoreCase) Then Return i
            Next
            Return -1
        End Function

        Private Shared Function CardPart(key As String) As String
            Dim parts = If(key, "").Split(":"c)
            Return If(parts.Length < 2, "", parts(0) & ":" & parts(1))
        End Function

        ''' <summary>Der Platz der Karte, auf der Windows zeichnen und rechnen soll, in <paramref name="adapters"/>; -1,
        ''' wenn alles bleiben soll, wie Windows es vorgibt. Die Wahl aus den Einstellungen zuerst; ohne Wahl oder
        ''' ohne Treffer die leistungsstaerkste, ausser der Nutzer hat FerrumPix in den Grafikeinstellungen von
        ''' Windows selbst eine Karte zugewiesen (<paramref name="windowsDecides"/>) oder das Geraet laeuft im
        ''' Akkubetrieb / Energiesparmodus (<paramref name="preferPowerSaving"/>).</summary>
        Friend Shared Function PickWindowsAdapter(adapters As IReadOnlyList(Of DxgiAdapter), chosenKey As String, windowsDecides As Boolean, Optional preferPowerSaving As Boolean = False) As Integer
            If adapters Is Nothing Then Return -1
            Dim real = Enumerable.Range(0, adapters.Count).Where(Function(i) Not adapters(i).IsSoftware).ToList()
            If real.Count < 2 Then Return -1
            Dim chosen = IndexOfKey(real.Select(Function(i) $"{adapters(i).VendorId:x4}:{adapters(i).DeviceId:x4}:").ToList(), chosenKey)
            If chosen >= 0 Then Return real(chosen)
            If windowsDecides OrElse preferPowerSaving Then Return -1
            Dim ranked = real.Where(Function(i) adapters(i).PerformanceRank >= 0).OrderBy(Function(i) adapters(i).PerformanceRank).ToList()
            If ranked.Count > 0 Then Return ranked(0)
            ' Ohne die Reihenfolge (Windows vor 1803): die Karte mit dem meisten eigenen Speicher.
            Return real.OrderByDescending(Function(i) adapters(i).DedicatedBytes).First()
        End Function

        ''' <summary>Gibt Avalonia unter Windows die Karte vor. Nur mit eingeschalteter Bildbearbeitung auf der Karte
        ''' und mindestens zwei Karten; sonst bleibt der Rueckruf weg. Auf ARM64 immer: dort waehlt Avalonia ohne
        ''' Rueckruf selbst um eine unvertraegliche Karte herum.</summary>
        Public Shared Function ApplyTo(builder As AppBuilder) As AppBuilder
            If Not OperatingSystem.IsWindows() OrElse RuntimeInformation.ProcessArchitecture = Architecture.Arm64 Then Return builder
            Try
                Dim settings = AppSettingsService.Load()
                If Not settings.GpuImageProcessing OrElse GpuImageService.IsLockedAfterCrash(settings) Then Return builder
                If NativeStartGuard.HasCrashMarker(NativeStartGuard.WindowCard) Then Return builder
                Dim adapters = ReadDxgiAdapters()
                Dim picked = PickWindowsAdapter(adapters, If(settings.GpuAccelerationDevice, "").Trim(), HasWindowsPreference(), WindowsPowerService.IsOnBatteryOrSaver())
                If picked < 0 Then Return builder
                Dim target = adapters(picked)
                DiagnosticLogService.LogAlways("GpuImage",
                    $"Fenster und Bildbearbeitung auf {target.Name} ({target.VendorId:x4}:{target.DeviceId:x4}); Karten: {String.Join(", ", adapters.Select(Function(a) a.Name))}")
                ' Stirbt der Treiber beim Anlegen des Geraets, nimmt der naechste Start wieder die Karte von Windows.
                NativeStartGuard.TryEnter(NativeStartGuard.WindowCard)
                ' Ein ordentliches Ende vor dem ersten Bild ist kein Absturz.
                AddHandler AppDomain.CurrentDomain.ProcessExit, Sub(sender As Object, e As EventArgs) ConfirmStarted()
                Return builder.With(New Win32PlatformOptions With {
                    .GraphicsAdapterSelectionCallback = Function(offered) IndexOfLuid(offered, target.Luid)})
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuImage", ex)
                Return builder
            End Try
        End Function

        ''' <summary>Das Hauptfenster ist offen und hat gezeichnet: das Geraet traegt.</summary>
        Public Shared Sub ConfirmStarted()
            If OperatingSystem.IsWindows() Then NativeStartGuard.Leave(NativeStartGuard.WindowCard)
        End Sub

        ''' <summary>Der Platz der Karte in Avalonias Liste; 0, die Vorgabe, wenn sie dort fehlt.</summary>
        Friend Shared Function IndexOfLuid(offered As IReadOnlyList(Of PlatformGraphicsDeviceAdapterDescription), luid As Byte()) As Integer
            If offered Is Nothing OrElse luid Is Nothing Then Return 0
            For i = 0 To offered.Count - 1
                If offered(i).DeviceLuid IsNot Nothing AndAlso offered(i).DeviceLuid.SequenceEqual(luid) Then Return i
            Next
            Return 0
        End Function

        ''' <summary>Hat der Nutzer FerrumPix in den Grafikeinstellungen von Windows eine Karte zugewiesen? Windows
        ''' ordnet sie dann selbst nach vorn. 0 heisst "Windows entscheiden lassen".</summary>
        <SupportedOSPlatform("windows")>
        Private Shared Function HasWindowsPreference() As Boolean
            Try
                Using key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\Microsoft\DirectX\UserGpuPreferences")
                    Return StatesPreference(TryCast(key?.GetValue(If(Environment.ProcessPath, "")), String))
                End Using
            Catch
                Return False
            End Try
        End Function

        Friend Shared Function StatesPreference(value As String) As Boolean
            For Each part In If(value, "").Split(";"c)
                Dim pair = part.Split("="c)
                If pair.Length <> 2 Then Continue For
                Dim name = pair(0).Trim()
                If String.Equals(name, "SpecificAdapter", StringComparison.OrdinalIgnoreCase) Then Return True
                If String.Equals(name, "GpuPreference", StringComparison.OrdinalIgnoreCase) AndAlso pair(1).Trim() <> "0" Then Return True
            Next
            Return False
        End Function

        ' DXGI ueber die Funktionstafeln. IDXGIFactory1: Release 2, EnumAdapters1 12; IDXGIFactory6:
        ' EnumAdapterByGpuPreference 29; IDXGIAdapter1: GetDesc1 10.
        Private Delegate Function QueryInterfaceFn(self As IntPtr, ByRef iid As Guid, ByRef result As IntPtr) As Integer
        Private Delegate Function ReleaseFn(self As IntPtr) As UInteger
        Private Delegate Function EnumAdapters1Fn(self As IntPtr, index As UInteger, ByRef adapter As IntPtr) As Integer
        Private Delegate Function EnumByPreferenceFn(self As IntPtr, index As UInteger, preference As Integer, ByRef iid As Guid, ByRef adapter As IntPtr) As Integer
        Private Delegate Function GetDesc1Fn(self As IntPtr, description As Byte()) As Integer

        <DllImport("dxgi.dll", ExactSpelling:=True)>
        Private Shared Function CreateDXGIFactory1(ByRef iid As Guid, ByRef factory As IntPtr) As Integer
        End Function

        Private Shared ReadOnly FactoryId As New Guid("770aae78-f26f-4dba-a829-253c83d1b387")
        Private Shared ReadOnly Factory6Id As New Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17")
        Private Shared ReadOnly AdapterId As New Guid("29038f61-3839-4626-91fd-086879011a05")
        Private Const HighPerformance As Integer = 2
        Private Const MaximumAdapters As UInteger = 32UI

        Private Shared Function Method(Of T As Class)(instance As IntPtr, slot As Integer) As T
            Dim table = Marshal.ReadIntPtr(instance)
            Return TryCast(CObj(Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), GetType(T))), T)
        End Function

        Private Shared Sub ReleaseObject(instance As IntPtr)
            If instance <> IntPtr.Zero Then Method(Of ReleaseFn)(instance, 2)(instance)
        End Sub

        ''' <summary>Alle Karten in der Reihenfolge von EnumAdapters1, derselben, in der Avalonia sie anbietet.</summary>
        <SupportedOSPlatform("windows")>
        Friend Shared Function ReadDxgiAdapters() As IReadOnlyList(Of DxgiAdapter)
            Dim result As New List(Of DxgiAdapter)()
            Dim factory = IntPtr.Zero, factory6 = IntPtr.Zero
            Dim iid = FactoryId
            If CreateDXGIFactory1(iid, factory) < 0 OrElse factory = IntPtr.Zero Then Return result
            Try
                Dim enumerate = Method(Of EnumAdapters1Fn)(factory, 12)
                For i = 0UI To MaximumAdapters - 1UI
                    Dim adapter = IntPtr.Zero
                    If enumerate(factory, i, adapter) < 0 OrElse adapter = IntPtr.Zero Then Exit For
                    Try
                        Dim read = ReadAdapter(adapter)
                        If read IsNot Nothing Then result.Add(read)
                    Finally
                        ReleaseObject(adapter)
                    End Try
                Next
                iid = Factory6Id
                If result.Count < 2 OrElse Method(Of QueryInterfaceFn)(factory, 0)(factory, iid, factory6) < 0 OrElse factory6 = IntPtr.Zero Then Return result
                Dim byPreference = Method(Of EnumByPreferenceFn)(factory6, 29)
                For i = 0UI To MaximumAdapters - 1UI
                    Dim adapter = IntPtr.Zero
                    iid = AdapterId
                    If byPreference(factory6, i, HighPerformance, iid, adapter) < 0 OrElse adapter = IntPtr.Zero Then Exit For
                    Try
                        Dim read = ReadAdapter(adapter)
                        Dim known = If(read Is Nothing, Nothing, result.FirstOrDefault(Function(a) a.Luid.SequenceEqual(read.Luid)))
                        If known IsNot Nothing AndAlso known.PerformanceRank < 0 Then known.PerformanceRank = CInt(i)
                    Finally
                        ReleaseObject(adapter)
                    End Try
                Next
            Finally
                ReleaseObject(factory6)
                ReleaseObject(factory)
            End Try
            Return result
        End Function

        ''' <summary>DXGI_ADAPTER_DESC1 mit 64 Bit: Name (128 Zeichen UTF-16), VendorId 256, DeviceId 260,
        ''' DedicatedVideoMemory 272, AdapterLuid 296, Flags 304 (2 = Software).</summary>
        Private Shared Function ReadAdapter(adapter As IntPtr) As DxgiAdapter
            Dim description(311) As Byte
            If Method(Of GetDesc1Fn)(adapter, 10)(adapter, description) < 0 Then Return Nothing
            Dim name = Encoding.Unicode.GetString(description, 0, 256)
            Dim terminator = name.IndexOf(ChrW(0))
            If terminator >= 0 Then name = name.Substring(0, terminator)
            Dim result As New DxgiAdapter With {
                .Name = name.Trim(),
                .VendorId = BitConverter.ToUInt32(description, 256),
                .DeviceId = BitConverter.ToUInt32(description, 260),
                .DedicatedBytes = BitConverter.ToUInt64(description, 272),
                .Luid = description.AsSpan(296, 8).ToArray()}
            result.IsSoftware = (BitConverter.ToUInt32(description, 304) And 2UI) <> 0UI OrElse result.VendorId = &H1414UI
            Return result
        End Function
    End Class
End Namespace
