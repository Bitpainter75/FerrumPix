Imports System
Imports System.Collections.Concurrent
Imports System.Diagnostics
Imports System.Reflection
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia
Imports Avalonia.OpenGL
Imports Avalonia.Platform
Imports SkiaSharp

Namespace Services

    ''' <summary>Die Grafikkarte fuer die Bildbearbeitung: EIN eigener Faden mit EINEM eigenen
    ''' Grafikkontext (OpenGL unter Linux und Windows, Metal unter macOS) und einem Skia-GRContext
    ''' darauf.
    '''
    ''' WARUM EIN EIGENER KONTEXT: Avalonia gibt seinen Skia-Kontext nur waehrend des Zeichnens im
    ''' Fenster heraus. Export und Stapel laufen aber im Hintergrund. Avalonias Plattformgrafik
    ''' erzeugt auf Zuruf einen eigenen Kontext (<c>IPlatformGraphics.CreateContext</c>, unter X11
    ''' GLX), unabhaengig vom Fenster. Ein OpenGL-Kontext gehoert dem Faden, der ihn aktuell macht -
    ''' darum laeuft alles, was ihn braucht, auf genau diesem einen Faden (<see cref="TryRun"/>).
    ''' Probe 2026-10-22 an einer RTX 5060: Kontext 30 ms, ein Shader ueber 33 MP 1 bis 2 ms.
    '''
    ''' UNTER macOS liefert Avalonia kein OpenGL, sondern ein Metal-Geraet (<c>MetalDevice</c>
    ''' mit <c>Device</c> und <c>CommandQueue</c>). Skia legt darauf denselben GRContext an wie
    ''' Avalonia selbst (<c>GRContext.CreateMetal</c>); die Shader der Stufen sind SkSL und laufen
    ''' auf beiden Wegen unveraendert. Metal gibt seine Objekte ueber Autorelease-Pools frei, und
    ''' einen solchen Pool hat nur der Hauptfaden: ohne eigenen Pool je Auftrag wuchs der Speicher
    ''' dieses Fadens mit jedem Bild (Avalonia legt dafuer ebenso einen um jedes Zeichnen).
    '''
    ''' WANN ER NICHT GEHT, faellt der Aufrufer auf den Prozessor zurueck: keine Plattformgrafik
    ''' (Kopflos, Software), weder OpenGL noch Metal, kein GRContext, ein verlorenes Geraet. Der
    ''' Grund steht in <see cref="FailureReason"/> (deutsch, fuer die Fehlerdatei) und als Art in
    ''' <see cref="Failure"/> (fuer die Oberflaeche, die ihn uebersetzt), und ein Fehlschlag geht
    ''' IMMER in die Fehlerdatei (LogException) - auch ohne eingeschaltete Diagnose, denn genau dann
    ''' sucht jemand, warum sein Schalter nichts tut. Ablauf und Zeiten stehen nur im
    ''' Diagnoseprotokoll (Bereich "GpuImage").</summary>
    Public NotInheritable Class GpuImageService

        ''' <summary>Ein Fehlschlag des GPU-Wegs, mit dem Grund im Text - so steht er in der
        ''' Fehlerdatei, wo jemand ihn sucht.</summary>
        Public NotInheritable Class GpuUnavailableException
            Inherits Exception
            Public Sub New(message As String, Optional inner As Exception = Nothing)
                MyBase.New(message, inner)
            End Sub
        End Class

        Private Shared ReadOnly _gate As New Object()
        Private Shared _thread As Thread
        ''' <summary>Ein Auftrag fuer den GPU-Faden: die Arbeit, und was geschieht, wenn der Faden
        ''' sie nicht mehr ausfuehrt (Karte verloren, Selbstpruefung durchgefallen). Ohne den
        ''' Abbruchweg blieben eingereihte Auftraege beim Abschalten liegen, und ihre Aufrufer
        ''' warteten in TryRun fuer immer.</summary>
        Private NotInheritable Class GpuWork
            Public Run As Action
            Public Cancel As Action
            ''' <summary>0 in der Schlange, 1 vom GPU-Faden begonnen (ab dann laeuft die Frist
            ''' <see cref="JobTimeout"/>, die Zeit in der Schlange zaehlt nicht mit), 2 nie begonnen
            ''' und aufgegeben. Gesetzt nur ueber CompareExchange von 0 aus.</summary>
            Public Started As Integer
            ''' <summary>Die Anmeldung fuer das Prozessende (<see cref="GpuShutdownService"/>).</summary>
            Public Entry As IDisposable
        End Class

        ''' <summary>So lange darf ein begonnener Auftrag dauern. Gemessen braucht die schwerste
        ''' Stufe (Zurueckrechnen am 20-MP-Foto) an einer RTX 5060 rund 0,4 s; ein Treiber, der
        ''' haengt, kommt dagegen nie zurueck. Ohne Frist stuende dann ein Export fuer immer.</summary>
        Friend Shared JobTimeout As TimeSpan = TimeSpan.FromSeconds(60) ' der Pruefstand verkuerzt sie

        ''' <summary>So lange darf das Anlegen des Kontexts dauern (gemessen 30 ms).</summary>
        Private Shared ReadOnly StartTimeout As TimeSpan = TimeSpan.FromSeconds(30)

        ''' <summary>Renderer, die das Bild in Software auf dem Prozessor rasterisieren. Sie rechnen
        ''' richtig, die Selbstpruefung besteht also, aber Shader laufen dort viel langsamer als die
        ''' eigene Prozessorkette. Anderswo gemessen: llvmpipe 6,3 s gegen 2,3 s fuer dasselbe Bild,
        ''' auf vier Kernen Minuten. Typisch in virtuellen Maschinen und ohne Grafiktreiber.</summary>
        Private Shared ReadOnly SoftwareRendererNames As String() = {
            "llvmpipe", "softpipe", "swrast", "lavapipe", "SwiftShader",
            "Microsoft Basic Render", "GDI Generic", "Apple Software Renderer"}

        ''' <summary>Die Marke liegt im Ordner des Startschutzes, solange die Karte arbeitet (Anlegen
        ''' des Kontexts und jeder Auftrag). JEDER PROZESS HAT SEINE EIGENE und loescht nur sie: mit
        ''' einer gemeinsamen raeumte das eine FerrumPix die Marke des anderen weg. Der Ordner traegt in
        ''' einem gewaehlten Datenordner den Rechnernamen, denn die Marke gilt der Karte dieses Rechners.
        ''' Gelesen wird beim Start auch die gemeinsame Marke frueherer Fassungen
        ''' (AppFolders.GpuBusyMarkerPath). Stuerzt der Treiber
        ''' ab, faengt kein Try das: der Prozess endet, und mit eingeschaltetem Schalter stuerzte
        ''' er beim naechsten Bild wieder ab. Findet der naechste Start die Marke noch, zaehlt er sie;
        ''' wiederholt es sich, bleibt die Karte aus (<see cref="StartFromSettings"/>). Ein normales Ende raeumt sie weg
        ''' (<see cref="DisarmMarkerAtExit"/>).</summary>
        Private Shared ReadOnly MarkerPath As String = IO.Path.Combine(AppFolders.StartGuardFolder,
            MarkerFilePrefix & Environment.ProcessId.ToString(Globalization.CultureInfo.InvariantCulture) & AppFolders.GuardMarkerExtension)
        Private Const MarkerFilePrefix As String = "gpu-busy."
        ''' <summary>Gesetzt, wenn die Karte haengt: die Marke bleibt dann auch beim normalen Ende
        ''' liegen, damit die Karte beim naechsten Start aus bleibt.</summary>
        Private Shared _markerSticky As Boolean
        ''' <summary>Hat dieser Prozess die Marke je gesetzt? Nur dann raeumt er sie am Ende weg.</summary>
        Private Shared _markerUsed As Boolean

        ''' <summary>Warum die Karte nicht bereitsteht, als Art. Die Oberflaeche uebersetzt sie;
        ''' <see cref="FailureReason"/> ist der ausfuehrliche Text fuer die Fehlerdatei und bleibt
        ''' deutsch wie jede Protokollzeile.</summary>
        Public Enum GpuFailure
            None
            ''' <summary>Avalonia zeichnet ohne Grafikkarte (Software, kopflos).</summary>
            NoPlatformGraphics
            ''' <summary>Die Plattformgrafik ist weder OpenGL noch Metal, oder gibt keinen Kontext heraus.</summary>
            UnsupportedGraphics
            ''' <summary>Skia legt auf dem Kontext keinen GRContext an.</summary>
            NoSkiaContext
            ''' <summary>Ein Renderer, der in Software auf dem Prozessor rasterisiert.</summary>
            SoftwareRenderer
            ''' <summary>Anlegen oder ein Auftrag kam nicht zurueck.</summary>
            DriverHang
            ''' <summary>Das Geraet ging waehrend der Arbeit verloren.</summary>
            DeviceLost
            ''' <summary>Die Selbstpruefung weicht ab.</summary>
            Unusable
        End Enum

        Private Shared _queue As BlockingCollection(Of GpuWork)
        ''' <summary>Der Kontext der Plattformgrafik, gleich welcher Art.</summary>
        Private Shared _context As IPlatformGraphicsContext
        ''' <summary>Derselbe Kontext als OpenGL-Kontext, oder Nothing unter Metal.</summary>
        Private Shared _glContext As IGlContext
        ''' <summary>Metal (macOS): jeder Auftrag bekommt einen Autorelease-Pool.</summary>
        Private Shared _isMetal As Boolean
        Private Shared _currentScope As IDisposable
        Private Shared _gr As GRContext
        Private Shared _state As Integer ' 0 unbekannt, 1 bereit, 2 gescheitert
        Private Shared _failureReason As String = ""
        Private Shared _failure As GpuFailure = GpuFailure.None
        Private Shared _renderer As String = ""

        Private Shared _enabled As Boolean
        Private Shared _completedJobs As Long

        Private Sub New()
        End Sub

        ''' <summary>Die Einstellung "Grafikkarte fuer die Bildbearbeitung nutzen" (ab Werk aus).
        ''' Gesetzt beim Start und beim Umlegen des Schalters; ohne sie fasst niemand die Karte an,
        ''' auch der Faden startet dann nicht.</summary>
        Public Shared Property Enabled As Boolean
            Get
                Return Volatile.Read(_enabled)
            End Get
            Set(value As Boolean)
                Dim changed = Volatile.Read(_enabled) <> value
                Volatile.Write(_enabled, value)
                If changed Then RaiseAvailabilityChanged()
            End Set
        End Property

        ''' <summary>Steht die Grafikkarte bereit? Startet den Faden beim ersten Aufruf.</summary>
        Public Shared ReadOnly Property IsAvailable As Boolean
            Get
                EnsureStarted()
                Return Volatile.Read(_state) = 1
            End Get
        End Property

        ''' <summary>Steht die Grafikkarte jetzt bereit, OHNE den Faden zu starten? Fuer Fragen vom
        ''' Anzeigefaden, die das Anlegen des Kontexts nicht abwarten duerfen.</summary>
        Public Shared ReadOnly Property IsRunning As Boolean
            Get
                Return Volatile.Read(_state) = 1
            End Get
        End Property

        ''' <summary>Meldet, dass sich Schalter oder Zustand der Karte geaendert haben: der Schalter
        ''' wurde umgelegt, oder der Weg ist fuer diese Sitzung zu (Geraeteverlust, haengender
        ''' Treiber, Selbstpruefung nicht bestanden). Kommt auf einem beliebigen Faden.</summary>
        Public Shared Event AvailabilityChanged As EventHandler

        Private Shared Sub RaiseAvailabilityChanged()
            Try
                RaiseEvent AvailabilityChanged(Nothing, EventArgs.Empty)
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuImage", ex)
            End Try
        End Sub

        ''' <summary>Warum die Grafikkarte nicht bereitsteht; leer, solange nichts schiefging.</summary>
        Public Shared ReadOnly Property FailureReason As String
            Get
                Return _failureReason
            End Get
        End Property

        ''' <summary>Warum die Grafikkarte nicht bereitsteht, als Art; None, solange nichts schiefging.</summary>
        Public Shared ReadOnly Property Failure As GpuFailure
            Get
                Return _failure
            End Get
        End Property

        ''' <summary>Die Karte, die der Kontext meldet (GL_RENDERER, unter Metal der Geraetename).</summary>
        Public Shared ReadOnly Property Renderer As String
            Get
                Return _renderer
            End Get
        End Property

        ''' <summary>True, wenn die Karte aus bleibt, weil Sitzungen wiederholt mitten in ihrer Arbeit
        ''' endeten. Die Einstellungen und das Kartensymbol im Editor sagen das.</summary>
        Public Shared Property SwitchedOffAfterCrash As Boolean

        ''' <summary>So viele Abbrueche mitten in der Arbeit der Karte schalten sie ab. EINER genuegt
        ''' nicht: dieselbe Spur hinterlaesst jedes harte Ende (Abschuss, Speichermangel, Strom).</summary>
        Friend Const CrashLimit As Integer = 2
        ''' <summary>Nach so vielen fehlerfreien Auftraegen einer Sitzung zaehlen fruehere Abbrueche nicht mehr.</summary>
        Private Const JobsUntilCrashCountCleared As Long = 100
        Private Shared _crashCountPending As Integer

        ''' <summary>Die gezaehlten Abbrueche, soweit sie fuer diese Programmfassung und diesen Treiber
        ''' gelten. Ein Zaehler von frueher bleibt stehen, bis der naechste Abbruch ihn ersetzt.</summary>
        Private Shared Function CountedCrashes(settings As AppSettings) As Integer
            If settings.GpuImageCrashCount <= 0 OrElse Not GpuCrashStamp.Matches(settings.GpuImageCrashStamp) Then Return 0
            Return settings.GpuImageCrashCount
        End Function

        ''' <summary>Bleibt die Karte nach Abbruechen aus? Auch fuer die Wahl der Karte vor dem Start der
        ''' Oberflaeche, die vor <see cref="StartFromSettings"/> laeuft.</summary>
        Friend Shared Function IsLockedAfterCrash(settings As AppSettings) As Boolean
            Return CountedCrashes(settings) >= CrashLimit
        End Function

        ''' <summary>Beim Start der Anwendung: liegt die Marke eines beendeten Prozesses noch, endete er
        ''' mitten in der Arbeit der Karte. Gezaehlt wird in den Einstellungen; ab
        ''' <see cref="CrashLimit"/> bleibt die Karte aus, bis der Schalter aus und wieder an geht oder
        ''' eine neue Programmfassung oder ein neuer Treiber kommt (<see cref="GpuCrashStamp"/>). Eine
        ''' haengende Karte zaehlt sofort voll. DER SCHALTER SELBST BLEIBT, WIE DER NUTZER IHN GESTELLT
        ''' HAT.</summary>
        Public Shared Sub StartFromSettings()
            Dim leftover = TakeLeftoverMarker()
            Dim settings = AppSettingsService.Load()
            Dim crashes = CountedCrashes(settings)
            If settings.GpuImageProcessing AndAlso crashes = 0 AndAlso settings.GpuImageCrashCount >= CrashLimit Then
                DiagnosticLogService.LogAlways("GpuImage", "Neue Programmfassung oder neuer Treiber: die Karte bekommt nach frueheren Abbruechen einen neuen Versuch")
            End If
            If leftover IsNot Nothing AndAlso settings.GpuImageProcessing Then
                crashes = If(leftover.Contains(HangMark, StringComparison.Ordinal), CrashLimit, Math.Min(CrashLimit, crashes + 1))
                Dim counted = crashes
                AppSettingsService.Update(Sub(s)
                                              s.GpuImageCrashCount = counted
                                              s.GpuImageCrashStamp = GpuCrashStamp.Current
                                          End Sub)
                DiagnosticLogService.LogException("GpuImage", New GpuUnavailableException(
                    $"Eine Sitzung endete mitten in der Arbeit der Grafikkarte ({leftover.Trim()}), Zaehler {crashes} von {CrashLimit}. " &
                    If(crashes >= CrashLimit, "Die Bildbearbeitung rechnet auf dem Prozessor, bis der Schalter aus und wieder an geht oder eine neue Fassung oder ein neuer Treiber kommt.",
                       "Die Karte bekommt einen weiteren Versuch.")))
            End If
            Volatile.Write(_crashCountPending, crashes)
            SwitchedOffAfterCrash = settings.GpuImageProcessing AndAlso crashes >= CrashLimit
            Enabled = settings.GpuImageProcessing AndAlso Not SwitchedOffAfterCrash
        End Sub

        ''' <summary>Raeumt die Marken beendeter Prozesse weg und gibt den Text einer davon zurueck, eine
        ''' haengende Karte zuerst; Nothing ohne. Mehrere zaehlen als ein Abbruch, denn ein Stromausfall
        ''' beendet alle Prozesse zugleich. Marken einer anderen Programmfassung oder eines anderen
        ''' Treibers werden nur weggeraeumt.</summary>
        Private Shared Function TakeLeftoverMarker() As String
            Dim leftover As String = Nothing
            Try
                Dim markers As New List(Of String)()
                If IO.File.Exists(AppFolders.GpuBusyMarkerPath) Then markers.Add(AppFolders.GpuBusyMarkerPath)
                If IO.Directory.Exists(AppFolders.StartGuardFolder) Then
                    markers.AddRange(IO.Directory.GetFiles(AppFolders.StartGuardFolder, MarkerFilePrefix & "*" & AppFolders.GuardMarkerExtension))
                End If
                For Each marker In markers
                    Try
                        Dim text = IO.File.ReadAllText(marker)
                        ' Ein zweites FerrumPix rechnet gerade: kein Absturz, und die Marke gehoert ihm.
                        If NativeStartGuard.IsOtherRunningInstance(MarkerProcessId(text)) Then Continue For
                        IO.File.Delete(marker)
                        If Not GpuCrashStamp.Matches(MarkerStamp(text)) Then
                            DiagnosticLogService.LogAlways("GpuImage", $"Abbruch unter anderer Programmfassung oder anderem Treiber zaehlt nicht: {text.Trim()}")
                            Continue For
                        End If
                        If leftover Is Nothing OrElse text.Contains(HangMark, StringComparison.Ordinal) Then leftover = text
                    Catch ex As IO.FileNotFoundException
                        ' Der andere Prozess hat seine Marke gerade selbst weggeraeumt.
                    End Try
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuImage", ex)
            End Try
            Return leftover
        End Function

        ''' <summary>Der Nutzer hat den Schalter eingeschaltet: neuer Versuch, der Zaehler faellt.</summary>
        Public Shared Sub ResetAfterSwitch()
            SwitchedOffAfterCrash = False
            ClearCrashCount()
        End Sub

        Private Shared Sub ClearCrashCount()
            If Interlocked.Exchange(_crashCountPending, 0) = 0 AndAlso AppSettingsService.Load().GpuImageCrashCount = 0 Then Return
            AppSettingsService.Update(Sub(s)
                                          s.GpuImageCrashCount = 0
                                          s.GpuImageCrashStamp = ""
                                      End Sub)
        End Sub

        ''' <summary>Woran die Marke einer haengenden Karte zu erkennen ist.</summary>
        Private Const HangMark As String = "haengt"
        Private Const MarkerPidPrefix As String = "pid="
        Private Const MarkerStampPrefix As String = "stamp="

        ''' <summary>Der Stempel, unter dem die Marke entstand; leer in Marken frueherer Fassungen.</summary>
        Private Shared Function MarkerStamp(marker As String) As String
            Dim field = marker.Split(";"c).Select(Function(p) p.Trim()).
                FirstOrDefault(Function(p) p.StartsWith(MarkerStampPrefix, StringComparison.Ordinal))
            Return If(field Is Nothing, "", field.Substring(MarkerStampPrefix.Length))
        End Function

        ''' <summary>Der Prozess, der die Marke geschrieben hat; 0, wenn sie keinen nennt.</summary>
        Private Shared Function MarkerProcessId(marker As String) As Integer
            Dim at = marker.LastIndexOf(MarkerPidPrefix, StringComparison.Ordinal)
            Dim pid = 0
            If at >= 0 Then Integer.TryParse(marker.Substring(at + MarkerPidPrefix.Length).Trim(), pid)
            Return pid
        End Function

        ''' <summary>Was <see cref="ApplyRenderOffloadEnvironment"/> beim Start gesetzt hat, leer, wenn
        ''' nichts. Fuer das Protokoll und die Einstellungen.</summary>
        Public Shared Property RenderOffloadApplied As String = ""

        ''' <summary>UNTER LINUX DIE GEWAEHLTE KARTE AUCH FUER DIE BILDBEARBEITUNG. Muss vor Avalonia
        ''' laufen (Program.Main).
        '''
        ''' Der Kontext dieses Dienstes kommt aus Avalonias Plattformgrafik, also von der Karte, die
        ''' auch das Fenster zeichnet. Auf einem Laptop mit zwei Karten ist das die im Prozessor:
        ''' die Modelle liefen auf der gewaehlten eigenen Karte, die Bildbearbeitung auf der anderen
        ''' (Nutzerbefund, AMD im Prozessor und RTX 3050). OpenGL laesst sich eine Karte nur ueber
        ''' die Umgebung beim Laden der Bibliothek zuweisen, genau wie "mit eigener Grafikkarte
        ''' starten" der Desktops: der NVIDIA-Treiber ueber __NV_PRIME_RENDER_OFFLOAD und
        ''' __GLX_VENDOR_LIBRARY_NAME, Mesa ueber DRI_PRIME mit der PCI-Adresse. Damit zeichnet auch
        ''' das Fenster auf dieser Karte; anders laesst sich der Kontext nicht hinueberholen.
        '''
        ''' Nur mit eingeschaltetem Schalter und nur, wenn die gewaehlte Karte (ohne Wahl: die
        ''' eigene) NICHT die ist, die das Bild ausgibt. Hat der Nutzer eine der Variablen selbst
        ''' gesetzt, bleibt alles, wie er es will. Gesetzt wird NATIV (setenv): .NET fuehrt unter
        ''' Unix eine eigene Kopie der Umgebung, die libGL nie sieht (siehe AiModelService).</summary>
        Public Shared Sub ApplyRenderOffloadEnvironment()
            If Not OperatingSystem.IsLinux() Then Return
            Try
                Dim settings = AppSettingsService.Load()
                If Not settings.GpuImageProcessing OrElse IsLockedAfterCrash(settings) Then Return
                For Each name In {"DRI_PRIME", "__NV_PRIME_RENDER_OFFLOAD", "__GLX_VENDOR_LIBRARY_NAME"}
                    If Not String.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)) Then Return
                Next

                Dim cards = ReadDrmCards()
                If cards.Count < 2 Then Return
                Dim target = PickOffloadCard(cards, If(settings.GpuAccelerationDevice, "").Trim())
                If target Is Nothing OrElse target.BootVga Then Return

                Dim applied As String
                If target.VendorId = &H10DE AndAlso IO.Directory.Exists("/sys/module/nvidia") Then
                    SetNativeEnvironment("__NV_PRIME_RENDER_OFFLOAD", "1")
                    SetNativeEnvironment("__GLX_VENDOR_LIBRARY_NAME", "nvidia")
                    applied = "__NV_PRIME_RENDER_OFFLOAD=1 __GLX_VENDOR_LIBRARY_NAME=nvidia"
                Else
                    ' Mesa nimmt die Adresse mit Unterstrichen statt Doppelpunkt und Punkt.
                    Dim value = "pci-" & target.PciAddress.Replace(":"c, "_"c).Replace("."c, "_"c)
                    SetNativeEnvironment("DRI_PRIME", value)
                    applied = "DRI_PRIME=" & value
                End If
                RenderOffloadApplied = applied
                DiagnosticLogService.LogAlways("GpuImage", $"Bildbearbeitung auf {target.PciAddress} ({target.VendorId:x4}:{target.DeviceId:x4}): {applied}")
            Catch ex As Exception
                ' Ohne die Umgebung zeichnet alles auf der Karte des Fensters, wie vorher.
                DiagnosticLogService.LogException("GpuImage", ex)
            End Try
        End Sub

        Friend NotInheritable Class DrmCard
            Public Property PciAddress As String = ""
            Public Property VendorId As Integer
            Public Property DeviceId As Integer
            Public Property BootVga As Boolean
        End Class

        ''' <summary>Die Karten aus /sys/class/drm, je PCI-Geraet einmal. boot_vga = 1 ist die,
        ''' die das Bild ausgibt.</summary>
        Friend Shared Function ReadDrmCards() As List(Of DrmCard)
            Dim result As New List(Of DrmCard)()
            Const root = "/sys/class/drm"
            If Not IO.Directory.Exists(root) Then Return result
            For Each cardDir In IO.Directory.GetDirectories(root, "card*")
                Dim name = IO.Path.GetFileName(cardDir)
                If name.Contains("-"c) Then Continue For ' Anschluesse wie card1-HDMI-A-1
                Dim device = IO.Path.Combine(cardDir, "device")
                ' Der Verweis zeigt relativ auf das PCI-Geraet ("../../../0000:01:00.0"); sein letztes
                ' Stueck ist die Adresse. Nicht aufloesen: card1 ist selbst schon ein Verweis, und
                ' relativ dazu aufgeloest ergaebe sich ein Pfad, den es nicht gibt.
                Dim link = New IO.DirectoryInfo(device).LinkTarget
                Dim address = If(link Is Nothing, "", IO.Path.GetFileName(link.TrimEnd("/"c)))
                If address.Length = 0 OrElse result.Any(Function(c) c.PciAddress = address) Then Continue For
                Dim card As New DrmCard With {
                    .PciAddress = address,
                    .VendorId = ReadHex(IO.Path.Combine(device, "vendor")),
                    .DeviceId = ReadHex(IO.Path.Combine(device, "device")),
                    .BootVga = ReadText(IO.Path.Combine(device, "boot_vga")) = "1"
                }
                If card.VendorId <> 0 Then result.Add(card)
            Next
            Return result
        End Function

        ''' <summary>Welche Karte die Bildbearbeitung bekommen soll. Die Wahl aus den Einstellungen
        ''' (Schluessel "vvvv:dddd:steckplatz" der Modelle) zuerst ueber den Steckplatz, sonst ueber
        ''' Hersteller und Modell; ohne Wahl oder ohne Treffer die erste Karte, die das Bild NICHT
        ''' ausgibt, wie die Vorauswahl der Modelle, die die eigene Karte bevorzugt.</summary>
        Friend Shared Function PickOffloadCard(cards As IList(Of DrmCard), chosenKey As String) As DrmCard
            If cards Is Nothing OrElse cards.Count = 0 Then Return Nothing
            Dim parts = If(chosenKey, "").Split(":"c, 3)
            If parts.Length >= 2 Then
                Dim vendor, device As Integer
                If Integer.TryParse(parts(0), Globalization.NumberStyles.HexNumber, Nothing, vendor) AndAlso
                   Integer.TryParse(parts(1), Globalization.NumberStyles.HexNumber, Nothing, device) Then
                    Dim slot = If(parts.Length = 3, parts(2), "")
                    Dim bySlot = cards.FirstOrDefault(Function(c) slot.Length > 0 AndAlso
                        (String.Equals(c.PciAddress, slot, StringComparison.OrdinalIgnoreCase) OrElse
                         c.PciAddress.EndsWith(slot, StringComparison.OrdinalIgnoreCase)))
                    If bySlot IsNot Nothing Then Return bySlot
                    Dim byId = cards.FirstOrDefault(Function(c) c.VendorId = vendor AndAlso c.DeviceId = device)
                    If byId IsNot Nothing Then Return byId
                End If
            End If
            Return cards.FirstOrDefault(Function(c) Not c.BootVga)
        End Function

        Private Shared Function ReadText(path As String) As String
            Try
                Return If(IO.File.Exists(path), IO.File.ReadAllText(path).Trim(), "")
            Catch
                Return ""
            End Try
        End Function

        Private Shared Function ReadHex(path As String) As Integer
            Dim text = ReadText(path)
            If text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) Then text = text.Substring(2)
            Dim value As Integer
            Return If(Integer.TryParse(text, Globalization.NumberStyles.HexNumber, Nothing, value), value, 0)
        End Function

        Private Shared Sub SetNativeEnvironment(name As String, value As String)
            Environment.SetEnvironmentVariable(name, value)
            NativeSetEnv(name, value, 1)
        End Sub

        <DllImport("libc", EntryPoint:="setenv")>
        Private Shared Function NativeSetEnv(name As String, value As String, overwrite As Integer) As Integer
        End Function

        ''' <summary>Erkennt einen Software-Renderer an seinem Namen (GL_RENDERER). Nothing, wenn
        ''' es eine echte Karte ist.</summary>
        Friend Shared Function SoftwareRendererName(renderer As String) As String
            If String.IsNullOrEmpty(renderer) Then Return Nothing
            For Each name In SoftwareRendererNames
                If renderer.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 Then Return name
            Next
            Return Nothing
        End Function

        Private Shared Sub ArmMarker(what As String)
            If GpuShutdownService.IsShuttingDown Then Return
            Volatile.Write(_markerUsed, True)
            Try
                IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(MarkerPath))
                IO.File.WriteAllText(MarkerPath, $"{what}; {If(_renderer, "")}; {DateTime.Now:yyyy-MM-dd HH:mm:ss}; {MarkerStampPrefix}{GpuCrashStamp.Current}; {MarkerPidPrefix}{Environment.ProcessId}")
            Catch
                ' Ohne Marke fehlt nur der Schutz beim naechsten Start; die Arbeit selbst geht.
            End Try
        End Sub

        ''' <summary>Die Karte haengt im Treiber: Marke setzen und liegen lassen.</summary>
        Private Shared Sub KeepMarkerForNextStart(what As String)
            ArmMarker(what)
            Volatile.Write(_markerSticky, True)
        End Sub

        Private Shared Sub DisarmMarker()
            If Volatile.Read(_markerSticky) Then Return
            Try
                IO.File.Delete(MarkerPath)
            Catch
            End Try
        End Sub

        ''' <summary>Beim Prozessende, NACH dem Warten auf den laufenden Auftrag: stuerzt der Treiber
        ''' waehrend des Wartens ab, liegt die Marke noch. Rechnet der Auftrag nach der Frist weiter,
        ''' faellt sie trotzdem, denn langsam ist nicht abgestuerzt; nur die Marke einer haengenden
        ''' Karte bleibt.</summary>
        Friend Shared Sub DisarmMarkerAtExit()
            If Volatile.Read(_markerUsed) Then DisarmMarker()
        End Sub

        ''' <summary>Wie viele Auftraege die Karte seit dem Start ohne Fehler erledigt hat. Belegt
        ''' im Pruefstand, dass ein Vergleich wirklich auf der Karte lief: faellt die Arbeit still
        ''' auf den Prozessor zurueck, sind beide Ergebnisse gleich und der Vergleich waere grundlos
        ''' gruen.</summary>
        Public Shared ReadOnly Property CompletedJobs As Long
            Get
                Return Interlocked.Read(_completedJobs)
            End Get
        End Property

        ''' <summary>Fuehrt <paramref name="work"/> auf dem GPU-Faden aus und wartet darauf. False,
        ''' wenn die Grafikkarte nicht bereitsteht oder die Arbeit scheitert - dann rechnet der
        ''' Aufrufer auf dem Prozessor. Ein Fehler in der Arbeit geht in die Fehlerdatei; ist das
        ''' Geraet dabei verloren gegangen, bleibt der Weg fuer diese Sitzung zu.
        '''
        ''' NACH ABLAUF DER FRIST kehrt dieser Aufruf zurueck, waehrend der Auftrag im Treiber
        ''' weiterlaufen kann. Der Aufrufer rechnet dann auf dem Prozessor weiter und gibt seine
        ''' Bilder frei; ein Auftrag darf deshalb keine NATIVEN Objekte des Aufrufers lesen
        ''' (SKBitmap, SKImage), die dieser danach freigibt. Verwaltete Daten haelt der
        ''' Speicherbereiniger am Leben. Was der Auftrag an Nativem braucht, kommt als
        ''' <paramref name="owned"/>: eine eigene Kopie, die dieser Dienst freigibt, sobald der
        ''' Auftrag wirklich endet oder sicher nie mehr beginnt; der Aufrufer fasst sie nicht mehr an.
        '''
        ''' Kommt ein Auftrag erst nach Ablauf der Frist zurueck, nimmt niemand sein Ergebnis mehr
        ''' entgegen. Der Dienst gibt es dann auf dem GPU-Faden frei: mit <paramref name="discard"/>,
        ''' sonst ueber IDisposable, wenn das Ergebnis eines ist. Wer mehrere native Objekte
        ''' zurueckgibt, reicht deshalb <paramref name="discard"/> mit.</summary>
        Public Shared Function TryRun(Of T)(work As Func(Of GRContext, T), ByRef result As T,
                                            Optional owned As IDisposable = Nothing,
                                            Optional discard As Action(Of T) = Nothing) As Boolean
            result = Nothing
            ' Beim Prozessende derselbe Rueckfall wie ohne Karte, ohne Eintrag in die Fehlerdatei.
            If work Is Nothing OrElse GpuShutdownService.IsShuttingDown OrElse Not IsAvailable Then
                owned?.Dispose()
                Return False
            End If
            Dim value As T = Nothing
            Dim failure As Exception = Nothing
            Dim cancelled = False
            ' Wer das Ergebnis hat: 0 offen, 1 der Aufrufer nimmt es, 2 der Aufrufer ist nach Ablauf
            ' der Frist fort. Gesetzt nur ueber CompareExchange von 0 aus, wie Started.
            Dim delivery As Integer = 0
            ' Das Ereignis wird bewusst nicht freigegeben: kehrt dieser Aufruf nach Ablauf der Frist
            ' zurueck, setzt der GPU-Faden es vielleicht noch spaeter, und ein freigegebenes
            ' Ereignis wuerde dort werfen und den Faden beenden.
            Dim done As New ManualResetEventSlim(False)
            Dim item As New GpuWork With {
                .Run = Sub()
                           Try
                               value = work(_gr)
                           Catch ex As Exception
                               failure = ex
                           Finally
                               owned?.Dispose()
                               If Interlocked.CompareExchange(delivery, 1, 0) <> 0 Then DiscardLateResult(value, discard)
                               done.Set()
                           End Try
                       End Sub,
                .Cancel = Sub()
                              cancelled = True
                              owned?.Dispose()
                              done.Set()
                          End Sub}
            Try
                _queue.Add(item)
            Catch ex As InvalidOperationException
                ' Die Schlange ist geschlossen: der Faden ist nach einem Fehler beendet.
                owned?.Dispose()
                Return False
            End Try
            Dim startedAt As Long = 0
            While Not done.Wait(500)
                If Volatile.Read(item.Started) = 0 Then
                    ' Noch in der Schlange. Ist der Weg inzwischen zu, weil ein anderer Auftrag im
                    ' Treiber haengt oder der Prozess endet, erreicht der Faden diesen nicht mehr.
                    ' Aufgegeben wird nur, wenn der Auftrag dabei sicher nicht mehr beginnt: wer
                    ' Started von 0 wegsetzt, gewinnt, der Faden (auf 1, dann rechnet er) oder dieser
                    ' Aufruf (auf 2).
                    If (Volatile.Read(_state) = 2 OrElse GpuShutdownService.IsShuttingDown) AndAlso Interlocked.CompareExchange(item.Started, 2, 0) = 0 Then
                        owned?.Dispose()
                        Return False
                    End If
                    Continue While
                End If
                If startedAt = 0 Then startedAt = Stopwatch.GetTimestamp()
                If Stopwatch.GetElapsedTime(startedAt) > JobTimeout Then
                    If Interlocked.CompareExchange(delivery, 2, 0) = 0 Then
                        KeepMarkerForNextStart("Auftrag haengt")
                        ' Auf eine haengende Karte wartet auch das Beenden nicht mehr.
                        Volatile.Read(item.Entry)?.Dispose()
                        Fail(GpuFailure.DriverHang, $"Ein Auftrag auf der Grafikkarte kam nach {JobTimeout.TotalSeconds:0} Sekunden nicht zurueck; der Treiber haengt.", Nothing)
                        Return False
                    End If
                    ' Der Auftrag ist genau jetzt fertig geworden und hat das Ergebnis schon diesem
                    ' Aufruf zugesprochen: abholen statt verwerfen.
                    done.Wait()
                    Exit While
                End If
            End While
            done.Dispose()
            ' Der Faden hat abgeschaltet, bevor er diesen Auftrag erreichte: ohne Karte weiter, der
            ' Grund steht schon in der Fehlerdatei.
            If cancelled Then Return False
            If failure IsNot Nothing Then
                DiagnosticLogService.LogException("GpuImage", New GpuUnavailableException(
                    "Die Arbeit auf der Grafikkarte ist gescheitert, dieser Durchgang rechnet auf dem Prozessor.", failure))
                If _gr Is Nothing OrElse _gr.IsAbandoned Then
                    Fail(GpuFailure.DeviceLost, "Das Grafikgeraet ist verloren gegangen.", failure)
                End If
                Return False
            End If
            result = value
            If Interlocked.Increment(_completedJobs) >= JobsUntilCrashCountCleared AndAlso Volatile.Read(_crashCountPending) > 0 Then
                Dim ignored = Task.Run(Sub() ClearCrashCount())
            End If
            Return True
        End Function

        ''' <summary>Gibt das Ergebnis eines Auftrags frei, dessen Aufrufer nach Ablauf der Frist
        ''' schon fort ist. Laeuft auf dem GPU-Faden, Flaechen auf der Karte duerfen hier also direkt
        ''' freigegeben werden. Ein Fehler dabei geht in die Fehlerdatei und beendet den Faden nicht.</summary>
        Private Shared Sub DiscardLateResult(Of T)(value As T, discard As Action(Of T))
            Try
                If discard IsNot Nothing Then
                    discard(value)
                Else
                    TryCast(CObj(value), IDisposable)?.Dispose()
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuImage", ex)
            End Try
        End Sub

        ''' <summary>Sperrt den Weg fuer diese Sitzung, weil die Karte zwar laeuft, aber nicht
        ''' brauchbar rechnet (die Selbstpruefung weicht ab). Der Grund geht wie jeder Fehlschlag in
        ''' die Fehlerdatei.</summary>
        Public Shared Sub MarkUnusable(reason As String)
            Fail(GpuFailure.Unusable, reason, Nothing)
        End Sub

        Private Shared Sub EnsureStarted()
            If Volatile.Read(_state) <> 0 OrElse GpuShutdownService.IsShuttingDown Then Return
            Dim started As ManualResetEventSlim = Nothing
            SyncLock _gate
                If Volatile.Read(_state) <> 0 OrElse _thread IsNot Nothing Then
                    ' Ein anderer Aufrufer startet gerade; unten auf sein Ergebnis warten.
                Else
                    _queue = New BlockingCollection(Of GpuWork)()
                    started = New ManualResetEventSlim(False)
                    Dim signal = started
                    _thread = New Thread(Sub() RunWorker(signal)) With {.IsBackground = True, .Name = "FerrumPix GPU"}
                    _thread.Start()
                End If
            End SyncLock
            If started IsNot Nothing Then
                ' Nicht freigeben: kommt das Anlegen erst nach der Frist zurueck, setzt der Faden
                ' das Ereignis noch.
                If Not started.Wait(StartTimeout) Then
                    KeepMarkerForNextStart("Anlegen haengt")
                    Fail(GpuFailure.DriverHang, $"Das Anlegen des Grafikkontexts kam nach {StartTimeout.TotalSeconds:0} Sekunden nicht zurueck; der Treiber haengt.", Nothing)
                End If
            Else
                ' Warten, bis der startende Aufrufer fertig ist (der Zustand verlaesst die 0).
                Dim spin As New SpinWait()
                While Volatile.Read(_state) = 0 AndAlso Not GpuShutdownService.IsShuttingDown
                    spin.SpinOnce()
                End While
            End If
        End Sub

        Private Shared Sub RunWorker(started As ManualResetEventSlim)
            Dim clock = Stopwatch.StartNew()
            Dim entry = GpuShutdownService.TryEnter()
            If entry Is Nothing Then
                started.Set()
                Return
            End If
            ArmMarker("Kontext anlegen")
            Try
                Dim graphics = ResolvePlatformGraphics()
                If graphics Is Nothing Then
                    Fail(GpuFailure.NoPlatformGraphics, "Keine Plattformgrafik: Avalonia zeichnet ohne Grafikkarte (Software oder kopflos).", Nothing)
                    Return
                End If
                Dim created As IPlatformGraphicsContext
                Try
                    created = graphics.CreateContext()
                Catch ex As Exception
                    Fail(GpuFailure.UnsupportedGraphics, $"Die Plattformgrafik ({graphics.GetType().Name}) gibt keinen eigenen Kontext heraus.", ex)
                    Return
                End Try
                _context = created
                _glContext = TryCast(created, IGlContext)
                Dim backend As String
                If _glContext IsNot Nothing Then
                    If Not CreateOnGl() Then Return
                    backend = $"OpenGL {_glContext.Version.Major}.{_glContext.Version.Minor} ({_glContext.Version.Type})"
                Else
                    Dim device, queue As IntPtr
                    If Not TryReadMetalHandles(created, device, queue) Then
                        created?.Dispose()
                        _context = Nothing
                        Fail(GpuFailure.UnsupportedGraphics,
                             $"Weder OpenGL noch Metal: die Plattformgrafik {graphics.GetType().Name} liefert {If(created?.GetType().Name, "nichts")}.", Nothing)
                        Return
                    End If
                    If Not CreateOnMetal(created, device, queue) Then Return
                    backend = "Metal"
                End If
                Dim software = SoftwareRendererName(_renderer)
                If software IsNot Nothing Then
                    Fail(GpuFailure.SoftwareRenderer, $"{_renderer} zeichnet in Software auf dem Prozessor; die eigene Prozessorkette ist dort schneller.", Nothing)
                    Return
                End If
                ' Fail kann waehrend des Anlegens schon gesetzt sein (Frist abgelaufen); dann bleibt es dabei.
                If Interlocked.CompareExchange(_state, 1, 0) <> 0 Then Return
                DiagnosticLogService.LogAlways("GpuImage",
                    $"bereit: {_renderer}; {backend}; Plattformgrafik {graphics.GetType().Name}; {clock.ElapsedMilliseconds} ms")
            Catch ex As Exception
                Fail(GpuFailure.NoSkiaContext, "Der GPU-Faden ist beim Anlegen des Kontexts gescheitert.", ex)
                Return
            Finally
                DisarmMarker()
                entry.Dispose()
                started.Set()
            End Try

            ' Abgeschaltet wird nicht durch Abbrechen der Schleife: Fail schliesst die Schlange
            ' (CompleteAdding), und die Schleife laeuft weiter, bis sie leer ist. Was nach dem
            ' Abschalten noch darin liegt, wird nicht mehr gerechnet, sondern freigegeben, sonst
            ' warteten seine Aufrufer in TryRun fuer immer.
            ' Started entscheidet atomar, wer den Auftrag hat: hat sein Aufrufer schon aufgegeben
            ' (2), ist auch dessen Kopie schon frei, und der Auftrag wird weder gerechnet noch
            ' abgesagt. Beim Prozessende wird ebenso abgesagt (GpuShutdownService).
            For Each item In _queue.GetConsumingEnumerable()
                Dim jobEntry = If(Volatile.Read(_state) = 2, Nothing, GpuShutdownService.TryEnter())
                If jobEntry Is Nothing Then
                    If Interlocked.CompareExchange(item.Started, 2, 0) = 0 Then item.Cancel()
                    Continue For
                End If
                item.Entry = jobEntry
                Try
                    If Interlocked.CompareExchange(item.Started, 1, 0) <> 0 Then Continue For
                    ArmMarker("Auftrag")
                    Dim pool = If(_isMetal, objc_autoreleasePoolPush(), IntPtr.Zero)
                    Try
                        item.Run()
                    Finally
                        If pool <> IntPtr.Zero Then objc_autoreleasePoolPop(pool)
                        DisarmMarker()
                    End Try
                Finally
                    jobEntry.Dispose()
                End Try
            Next
        End Sub

        ''' <summary>Skia auf dem OpenGL-Kontext: Kontext aktuell machen, Funktionen binden,
        ''' GRContext anlegen, den Renderer lesen. False nach einem Fehlschlag (schon gemeldet).</summary>
        Private Shared Function CreateOnGl() As Boolean
            _currentScope = _glContext.MakeCurrent()
            Dim glInterface = GRGlInterface.Create(Function(name) _glContext.GlInterface.GetProcAddress(name))
            If glInterface Is Nothing OrElse Not glInterface.Validate() Then
                Fail(GpuFailure.NoSkiaContext, "Skia kann die OpenGL-Funktionen des Kontexts nicht binden.", Nothing)
                Return False
            End If
            _gr = GRContext.CreateGl(glInterface)
            If _gr Is Nothing Then
                Fail(GpuFailure.NoSkiaContext, "Skia legt auf dem OpenGL-Kontext keinen GRContext an.", Nothing)
                Return False
            End If
            Try
                _renderer = _glContext.GlInterface.GetString(&H1F01)
            Catch
                _renderer = ""
            End Try
            Return True
        End Function

        ''' <summary>Skia auf dem Metal-Geraet, wie Avalonia es fuer das Fenster tut
        ''' (<c>SkiaMetalGpu</c>): GRContext aus Geraet und Befehlsschlange. Der Renderer ist der
        ''' Name des Geraets (<c>MTLDevice.name</c>). False nach einem Fehlschlag (schon gemeldet).</summary>
        Private Shared Function CreateOnMetal(created As IPlatformGraphicsContext, device As IntPtr, queue As IntPtr) As Boolean
            _isMetal = True
            _currentScope = created.EnsureCurrent()
            Dim pool = objc_autoreleasePoolPush()
            Try
                Using backendContext As New GRMtlBackendContext With {.DeviceHandle = device, .QueueHandle = queue}
                    _gr = GRContext.CreateMetal(backendContext)
                End Using
                If _gr Is Nothing Then
                    Fail(GpuFailure.NoSkiaContext, "Skia legt auf dem Metal-Geraet keinen GRContext an.", Nothing)
                    Return False
                End If
                _renderer = MetalDeviceName(device)
                Return True
            Finally
                objc_autoreleasePoolPop(pool)
            End Try
        End Function

        ''' <summary>Geraet und Befehlsschlange eines Metal-Kontexts. UEBER REFLEXION: Avalonia
        ''' fuehrt die Schnittstelle (<c>Avalonia.Metal.IMetalDevice</c>) als PrivateApi; baut
        ''' Avalonia sie um, faellt der Weg hier auf "nicht unterstuetzt" statt nicht zu uebersetzen.</summary>
        Private Shared Function TryReadMetalHandles(created As IPlatformGraphicsContext, ByRef device As IntPtr, ByRef queue As IntPtr) As Boolean
            device = IntPtr.Zero
            queue = IntPtr.Zero
            If created Is Nothing OrElse Not OperatingSystem.IsMacOS() Then Return False
            Dim metal = created.GetType().GetInterfaces().FirstOrDefault(
                Function(i) String.Equals(i.FullName, "Avalonia.Metal.IMetalDevice", StringComparison.Ordinal))
            If metal Is Nothing Then Return False
            Dim deviceValue = metal.GetProperty("Device")?.GetValue(created)
            Dim queueValue = metal.GetProperty("CommandQueue")?.GetValue(created)
            If TypeOf deviceValue Is IntPtr Then device = DirectCast(deviceValue, IntPtr)
            If TypeOf queueValue Is IntPtr Then queue = DirectCast(queueValue, IntPtr)
            Return device <> IntPtr.Zero AndAlso queue <> IntPtr.Zero
        End Function

        ''' <summary><c>[device name]</c> als Zeichenkette, leer, wenn sie sich nicht lesen laesst.</summary>
        Private Shared Function MetalDeviceName(device As IntPtr) As String
            Try
                Dim name = objc_msgSend(device, sel_registerName("name"))
                If name = IntPtr.Zero Then Return ""
                Dim utf8 = objc_msgSend(name, sel_registerName("UTF8String"))
                Return If(Marshal.PtrToStringUTF8(utf8), "")
            Catch
                Return ""
            End Try
        End Function

        Private Const ObjCRuntime As String = "/usr/lib/libobjc.A.dylib"

        ' Nur unter macOS erreicht: TryReadMetalHandles verlangt es, und nur danach wird Metal
        ' angefasst. Auf den anderen Systemen wird keine dieser Deklarationen je geladen.
        <DllImport(ObjCRuntime, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function objc_autoreleasePoolPush() As IntPtr
        End Function

        <DllImport(ObjCRuntime, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Sub objc_autoreleasePoolPop(pool As IntPtr)
        End Sub

        <DllImport(ObjCRuntime, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function sel_registerName(name As String) As IntPtr
        End Function

        <DllImport(ObjCRuntime, CallingConvention:=CallingConvention.Cdecl)>
        Private Shared Function objc_msgSend(receiver As IntPtr, selector As IntPtr) As IntPtr
        End Function

        Private Shared Sub Fail(kind As GpuFailure, reason As String, inner As Exception)
            _failureReason = reason
            _failure = kind
            Volatile.Write(_state, 2)
            DiagnosticLogService.LogException("GpuImage", New GpuUnavailableException(
                reason & " Die Bildbearbeitung rechnet auf dem Prozessor.", inner))
            Try
                _queue?.CompleteAdding()
            Catch
            End Try
            RaiseAvailabilityChanged()
        End Sub

        ''' <summary>Avalonias Plattformgrafik. <c>AvaloniaLocator.Current</c> steht im
        ''' Referenzpaket nicht zur Verfuegung, nur zur Laufzeit - daher per Reflexion.</summary>
        Private Shared Function ResolvePlatformGraphics() As IPlatformGraphics
            Dim currentProperty = GetType(AvaloniaLocator).GetProperty("Current", BindingFlags.Public Or BindingFlags.Static)
            Dim locator = currentProperty?.GetValue(Nothing)
            If locator Is Nothing Then Return Nothing
            Dim getService = locator.GetType().GetMethod("GetService", New Type() {GetType(Type)})
            Return TryCast(getService?.Invoke(locator, New Object() {GetType(IPlatformGraphics)}), IPlatformGraphics)
        End Function

    End Class

End Namespace
