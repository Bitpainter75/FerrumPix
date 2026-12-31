Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors

Namespace Services

    ''' <summary>Die gemeinsame Laufzeit fuer alle gelernten Modelle.
    '''
    ''' EINE Stelle, die Modelle findet, laedt und offen haelt. Jedes Modell hier hat dieselbe
    ''' Bauform: eine Datei im Modellordner, ein Name, eine Sitzung. Was ein Modell RECHNET, steht
    ''' nicht hier, sondern beim jeweiligen Dienst - hier steht nur, wie es geladen wird.
    '''
    ''' Zwei Entscheidungen, die den Rest bestimmen:
    '''
    ''' Erstens werden Modelle NICHT mitgeliefert und NICHT von selbst heruntergeladen. Sie sind
    ''' zwischen 10 und mehreren hundert Megabyte gross; sie ins Paket zu legen vervielfachte dessen
    ''' Groesse fuer eine Funktion, die nicht jeder braucht. Und von selbst etwas aus dem Netz zu
    ''' holen, ohne dass jemand danach gefragt hat, ist keine Eigenschaft, die eine Fotoanwendung
    ''' haben sollte. Der Nutzer legt die Datei in den Modellordner; ist sie da, erscheint die
    ''' Funktion, sonst nicht.
    '''
    ''' Zweitens laufen sie ab Werk auf der CPU. Der CPU-Weg laeuft ueberall, und fuer eine Maske
    ''' reicht er: eine Maske braucht keine volle Aufloesung. Wer eine Grafikkarte hat, kann sie in
    ''' den Einstellungen dazunehmen - was das bringt und was es kostet, steht bei
    ''' <see cref="GpuAccelerationService"/>. Ob eine Sitzung auf der Karte oder auf dem Prozessor
    ''' laeuft, entscheidet allein diese Klasse hier; die einzelnen Dienste merken davon nichts.</summary>
    Public NotInheritable Class AiModelService

        Private Sub New()
        End Sub

        ''' <summary>Der Bestand hat sich geaendert - ein Modell ist dazugekommen oder verschwunden.
        '''
        ''' Ohne diese Meldung war das Herunterladen im laufenden Programm folgenlos: der Bestand
        ''' wurde zwar neu erhoben, aber die Oberflaeche fragt eine Verfuegbarkeit nur dann erneut
        ''' ab, wenn ihr jemand sagt, dass sie sich geaendert hat. Die Tiefen-Unschaerfe blieb
        ''' deshalb bis zum naechsten Start grau, obwohl die Datei schon dalag - gemeldet aus dem
        ''' Nutzerkreis. Kommt aus dem HINTERGRUND (der Download laeuft dort); wer die Oberflaeche
        ''' anfasst, muss selbst auf den UI-Faden wechseln.</summary>
        Public Shared Event InventoryChanged As EventHandler

        Private Shared ReadOnly _lock As New Object()
        Private Shared ReadOnly _sessions As New Dictionary(Of String, LoadedSession)(StringComparer.OrdinalIgnoreCase)
        ''' <summary>Ein Schloss JE MODELLDATEI - siehe <see cref="BuildLockFor"/>.</summary>
        Private Shared ReadOnly _buildLocks As New Dictionary(Of String, Object)(StringComparer.OrdinalIgnoreCase)
        Private Shared _runtimeChecked As Boolean = False
        ''' <summary>Das Laden ist durch, mit welchem Ausgang auch immer. Erst dann gilt _runtimeReady.</summary>
        Private Shared _runtimeSettled As Boolean = False
        Private Shared _runtimeReady As Boolean = False
        Private Shared _runtimeError As String = ""
        Private Shared _telemetryOff As Boolean = False
        Private Shared _telemetryEnvSet As Boolean = False

        ''' <summary>Der Ordner des NUTZERS. Was hier liegt, gewinnt: wer ein Modell selbst
        ''' exportiert oder gegen ein neueres tauscht, soll das ohne Schreibrechte im System
        ''' koennen. "Models" im Datenordner (AppFolders.ModelsFolder); bis 0.9.91 hiess er
        ''' "Modelle" und lag bei den Einstellungen.</summary>
        Public Shared ReadOnly Property ModelFolder As String
            Get
                Return AppFolders.ModelsFolder
            End Get
        End Property

        ''' <summary>Alle Orte, an denen ein Modell liegen kann, in der Reihenfolge, in der gesucht
        ''' wird.
        '''
        ''' Diese Reihenfolge ist der Grund, warum es KEINE zweite Uebersetzung des Programms
        ''' braucht, um eine Fassung mit und eine ohne Modelle auszuliefern: der Code ist derselbe,
        ''' und ob eine Funktion erscheint, entscheidet allein, ob die Datei da ist. Ein Paket, das
        ''' die Modelle mitbringt, legt sie neben die Anwendung; ein Paket ohne sie laesst den Platz
        ''' leer. Beide bauen aus demselben Quelltext, und der Pruefstand laeuft nur einmal.</summary>
        Public Shared ReadOnly Iterator Property SearchPaths As IEnumerable(Of String)
            Get
                Yield ModelFolder
                ' Der Ordner bis 0.9.91: was ein abgebrochener Umzug dort gelassen hat, bleibt
                ' benutzbar, bis der naechste Start es nachholt (FolderLayoutMigration).
                Dim legacy = AppFolders.LegacyModelsFolder
                If Not PathIdentity.AreSame(legacy, ModelFolder) AndAlso Directory.Exists(legacy) Then Yield legacy
                ' Neben der Anwendung - so liefert ein Paket sie aus.
                Dim neben = AppContext.BaseDirectory
                If Not String.IsNullOrEmpty(neben) Then Yield Path.Combine(neben, "Modelle")
                ' Und der uebliche Ort fuer unveraenderliche Programmdaten auf Systemen, die
                ' Programm und Daten trennen.
                For Each fest In New String() {"/usr/share/ferrumpix/modelle", "/usr/share/ferrumpix/models"}
                    Yield fest
                Next
            End Get
        End Property

        ''' <summary>Laeuft die Laufzeit auf diesem Rechner, soweit man das OHNE LADEN sagen kann?
        ''' Fuer Knoepfe, Menues und Schalter, die gefragt werden, lange bevor jemand eine
        ''' KI-Funktion benutzt.
        '''
        ''' DIE LAUFZEIT WIRD ERST GELADEN, WENN ES DARAUF ANKOMMT (<see cref="EnsureRuntime"/>): beim
        ''' Rechnen eines Modells, beim Einschalten einer KI-Funktion oder beim Pruefen der
        ''' Grafikkarte. Ab Werk ist keine davon an, beim Start wird also nichts geladen. Frueher lud
        ''' schon diese Frage die Laufzeit, und sie kam aus dem Aufbau des Hauptfensters; unter
        ''' Windows 10 22H2 stuerzte sie dabei ab, und die Anwendung startete gar nicht mehr.
        '''
        ''' Vor dem Laden heisst die Antwort: die Bibliothek liegt da. Danach gilt, was das Laden
        ''' ergab. AUSNAHME: ist die Laufzeit wegen eines frueheren Absturzes gesperrt
        ''' (NativeStartGuard), bleiben die Funktionen angeboten. Wer eine waehlt, bekommt beim Start
        ''' eine Meldung und die Funktion bricht ab (SettingsViewModel.RequestModelsAsync); ein grauer
        ''' Knopf ohne Grund waere schlechter.</summary>
        Public Shared ReadOnly Property RuntimeAvailable As Boolean
            Get
                If Threading.Volatile.Read(_runtimeSettled) Then
                    Return _runtimeReady OrElse NativeStartGuard.IsBlocked(NativeStartGuard.ModelRuntime)
                End If
                Return RuntimeLibraryPresent
            End Get
        End Property

        ''' <summary>Ist die Laufzeit geladen und laeuft? Laedt nichts. Wer eine KI-Funktion starten
        ''' will und hier kein Ja bekommt, geht ueber die Rueckfrage (SettingsViewModel.RequestModelsAsync):
        ''' die laedt, und sie meldet, wenn es nicht geht.</summary>
        Public Shared ReadOnly Property RuntimeReady As Boolean
            Get
                Return Threading.Volatile.Read(_runtimeSettled) AndAlso _runtimeReady
            End Get
        End Property

        ''' <summary>Die Laufzeit laden, falls noch nicht geschehen, und sagen, ob sie laeuft. Nur
        ''' dort rufen, wo der Benutzer eine KI-Funktion will; siehe <see cref="RuntimeAvailable"/>.</summary>
        Public Shared Function EnsureRuntime() As Boolean
            CheckRuntime()
            Return _runtimeReady
        End Function

        ''' <summary>Warum die Laufzeit nicht laeuft, sonst leer. Laedt nichts; vor dem Laden leer.</summary>
        Public Shared ReadOnly Property RuntimeError As String
            Get
                Return _runtimeError
            End Get
        End Property

        Private Shared _libraryPresent As Boolean?

        ''' <summary>Liegt die native Bibliothek der Laufzeit dort, wo .NET sie sucht? Ein reiner
        ''' Dateiblick in die Suchordner des Programms (NATIVE_DLL_SEARCH_DIRECTORIES, dazu der
        ''' Programmordner), einmal erhoben.</summary>
        Private Shared ReadOnly Property RuntimeLibraryPresent As Boolean
            Get
                If _libraryPresent.HasValue Then Return _libraryPresent.Value
                Dim name = If(OperatingSystem.IsWindows(), "onnxruntime.dll",
                              If(OperatingSystem.IsMacOS(), "libonnxruntime.dylib", "libonnxruntime.so"))
                Dim found = False
                Try
                    Dim folders As New List(Of String) From {AppContext.BaseDirectory}
                    Dim searched = TryCast(AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES"), String)
                    If Not String.IsNullOrEmpty(searched) Then
                        folders.AddRange(searched.Split(IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    End If
                    found = folders.Any(Function(f) File.Exists(Path.Combine(f, name)))
                Catch
                    found = False
                End Try
                If Not found Then DiagnosticLogService.LogAlways("KiModell", $"{name} nicht in den Suchordnern des Programms")
                _libraryPresent = found
                Return found
            End Get
        End Property

        ''' <summary>Setzt eine Umgebungsvariable so, dass die NATIVE Bibliothek sie sieht.
        '''
        ''' Noetig, weil .NET unter Unix eine eigene Kopie der Umgebung fuehrt:
        ''' <c>Environment.SetEnvironmentVariable</c> aendert nur diese Kopie, ein <c>getenv</c> aus
        ''' nativem Code sieht davon NICHTS. Nachgemessen, in beide Richtungen - was ueber
        ''' <c>setenv</c> gesetzt wird, sieht umgekehrt .NET nicht.</summary>
        <Runtime.InteropServices.DllImport("libc", EntryPoint:="setenv", SetLastError:=True)>
        Private Shared Function NativeSetEnv(name As String, value As String, overwrite As Integer) As Integer
        End Function

        ''' <summary>Die Telemetrie der Laufzeit vollstaendig unterbinden, BEVOR sie entsteht.
        '''
        ''' Seit ONNX Runtime 1.29 bringen auch die Linux- und macOS-Bibliotheken einen
        ''' Telemetrie-Uploader mit (nachgemessen: in 1.28 kommt die Sammeladresse in
        ''' libonnxruntime.so nicht vor, in 1.29 mehrfach). Er entsteht im Konstruktor der
        ''' ORT-Umgebung, legt eine dauerhafte Geraetekennung unter <c>~/.cache</c> an und
        ''' sammelt Ereignisse in einer eigenen Datenbank.
        '''
        ''' <c>DisableTelemetryEvents</c> allein reicht dagegen NICHT, und zwar bauartbedingt: den
        ''' Aufruf gibt es erst, wenn die Umgebung schon steht, also nach Kennung und Uploader.
        ''' Nachgemessen wurden 231 abgelegte Ereignisse aus Laeufen, die genau so vorgingen.
        ''' Vollstaendig unterbunden wird es allein ueber die Umgebungsvariable, die die Laufzeit
        ''' beim Hochfahren einmal liest und dann festhaelt.
        '''
        ''' Unter Windows laeuft die Telemetrie ueber den Ereignisdienst des Betriebssystems und
        ''' hoert auf diese Variable nicht. Auch der Abschaltaufruf unten kommt dort zu spaet: den
        ''' Ereignisanbieter meldet die Laufzeit schon im Konstruktor der Umgebung an. Der einzige
        ''' Schalter, den die Windows-Bibliothek davor liest, ist <c>ORT_RUNNING_UNIT_TESTS</c>
        ''' (in <c>windows/telemetry.cc</c>: dann wird der Anbieter gar nicht erst angemeldet).
        ''' Nachgesehen in der ausgelieferten <c>onnxruntime.dll</c> 1.31.1: die Zeichenkette
        ''' steht genau einmal darin, neben der Abfrage des Prozessornamens, und gelesen wird ueber
        ''' <c>GetEnvironmentVariableA</c> - die echte Prozessumgebung, die
        ''' <c>Environment.SetEnvironmentVariable</c> unter Windows setzt. Bei jedem Wechsel der
        ''' Laufzeit neu pruefen, das haelt die
        ''' Pruefung "Telemetrie der Modell-Laufzeit" fest.
        ''' Was ein Nutzer mit seinen Fotos tut, geht niemanden ausser ihm etwas an.</summary>
        Public Shared Sub SuppressRuntimeTelemetry()
            If _telemetryEnvSet Then Return
            _telemetryEnvSet = True
            Try
                For Each pair In RuntimeTelemetryOptOut(OperatingSystem.IsWindows())
                    Environment.SetEnvironmentVariable(pair.Key, pair.Value)
                Next
                If Not OperatingSystem.IsWindows() Then NativeSetEnv("ORT_DISABLE_TELEMETRY", "1", 1)
            Catch
                ' Fehlt libc unter diesem Namen, bleibt es beim Aufruf in CheckRuntime. Ein
                ' Fehlschlag hier darf den Start nicht aufhalten.
            End Try
        End Sub

        ''' <summary>Die Umgebungsvariablen, mit denen die Laufzeit ihre Telemetrie unterlaesst, je
        ''' Plattform. Unter Linux und macOS der Riegel fuer den Uploader, unter Windows zusaetzlich
        ''' der Schalter, der die Anmeldung beim Ereignisdienst verhindert.</summary>
        Friend Shared Function RuntimeTelemetryOptOut(windows As Boolean) As IReadOnlyList(Of KeyValuePair(Of String, String))
            Dim pairs As New List(Of KeyValuePair(Of String, String)) From {
                New KeyValuePair(Of String, String)("ORT_DISABLE_TELEMETRY", "1")
            }
            If windows Then pairs.Add(New KeyValuePair(Of String, String)("ORT_RUNNING_UNIT_TESTS", "1"))
            Return pairs
        End Function

        ''' Der Rueckruf fuer das Protokoll der Laufzeit. Als Feld, weil die native Seite ihn bis zum
        ''' Programmende behaelt.
        Private Shared ReadOnly _runtimeLog As DOrtLoggingFunction = AddressOf WriteRuntimeLog

        ''' <summary>Die Umgebung der Laufzeit, mit eigenem Protokoll: nur dort steht sicher, dass der
        ''' Karte der Speicher ausging (<see cref="GpuMemoryBudget.IsMemoryMessage"/>). Besteht schon eine,
        ''' bleibt es bei der; dann gilt ein Speichermangel als gewoehnlicher Fehler.</summary>
        Private Shared Function CreateEnvironment() As OrtEnv
            If OrtEnv.IsCreated Then Return OrtEnv.Instance()
            Dim options As New EnvironmentCreationOptions With {
                .logId = "FerrumPix",
                .logLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING,
                .loggingFunction = _runtimeLog}
            Return OrtEnv.CreateInstanceWithOptions(options)
        End Function

        ''' <summary>Schreibt wie die Laufzeit selbst auf die Fehlerausgabe. Gerufen aus nativem Code, eine
        ''' Ausnahme darf hier nicht hinaus.</summary>
        Private Shared Sub WriteRuntimeLog(param As IntPtr, severity As OrtLoggingLevel, category As String,
                                           logId As String, codeLocation As String, message As String)
            Try
                If GpuMemoryBudget.NoteRuntimeMessage(message) Then Console.Error.WriteLine($"[{category}:{logId}, {codeLocation}] {message}")
            Catch
            End Try
        End Sub

        Private Shared Sub CheckRuntime()
            SyncLock _lock
                If _runtimeChecked Then Return
                ' Beim Prozessende startet sie nicht mehr; das ist kein Fehler der Laufzeit.
                Using work = GpuShutdownService.TryEnter()
                    If work Is Nothing Then Return
                    CheckRuntimeCore()
                End Using
            End SyncLock
        End Sub

        ''' <summary>Unter _lock und beim Prozessende angemeldet, siehe <see cref="CheckRuntime"/>.</summary>
        Private Shared Sub CheckRuntimeCore()
            _runtimeChecked = True
            ' DIE C++-LAUFZEIT ZUERST, nur unter Windows: die mitgelieferte vorladen, bevor
            ' irgendetwas die native Bibliothek anfasst. Steckt schon eine zu alte im Prozess,
            ' stuerzte ONNX Runtime beim Laden ab; dann bleibt sie aus, und die KI-Funktionen
            ' melden sich wie bei jeder anderen fehlenden Laufzeit. Siehe VcRuntimePreloader.
            If Not VcRuntimePreloader.EnsureLoaded() Then
                _runtimeReady = False
                _runtimeError = "outdated Visual C++ runtime: " & VcRuntimePreloader.Outcome
                Threading.Volatile.Write(_runtimeSettled, True)
                Return
            End If
            ' DER STARTSCHUTZ: stirbt der Prozess beim Anlegen der Umgebung (Zugriffsverletzung,
            ' nicht zu fangen; gesehen unter Windows 10 22H2), bleibt die Laufzeit beim naechsten
            ' Start aus, statt die Anwendung erneut mitzureissen. Siehe NativeStartGuard.
            If Not NativeStartGuard.TryEnter(NativeStartGuard.ModelRuntime) Then
                _runtimeReady = False
                _runtimeError = "crashed during the previous start"
                Threading.Volatile.Write(_runtimeSettled, True)
                Return
            End If
            Try
                ' TELEMETRIE AUS, und zwar als ERSTES - bevor irgendetwas anderes die Laufzeit
                ' benutzt. Der Riegel davor (die Umgebungsvariable) gehoert an den Programmstart
                ' und steht in Program.vb; hier steht er ein zweites Mal, weil der Pruefstand
                ' diese Klasse ohne den Programmstart benutzt. Beide Aufrufe sind harmlos, wenn
                ' der andere schon gewirkt hat.
                SuppressRuntimeTelemetry()
                CreateEnvironment().DisableTelemetryEvents()
                _telemetryOff = True

                ' Eine Sitzungsoption zu bauen laedt die native Bibliothek - genau das, woran es
                ' scheitern kann. Ein blosser Typzugriff wuerde noch nichts laden.
                Using o = New SessionOptions()
                    _runtimeReady = True
                End Using
            Catch ex As Exception
                _runtimeReady = False
                _runtimeError = ex.GetType().Name & ": " & ex.Message
            Finally
                NativeStartGuard.Leave(NativeStartGuard.ModelRuntime)
                Threading.Volatile.Write(_runtimeSettled, True)
            End Try
        End Sub

        ''' <summary>Wurde die Telemetrie der Laufzeit wirklich abgeschaltet? Nicht Kosmetik: der
        ''' Aufruf steht in demselben Try wie das Laden, und ein Fehlschlag beim Laden duerfte nicht
        ''' unbemerkt dazu fuehren, dass er uebersprungen wird.</summary>
        Public Shared ReadOnly Property TelemetryDisabled As Boolean
            Get
                CheckRuntime()
                Return _telemetryOff
            End Get
        End Property

        ''' <summary>Was beim Start gefunden wurde: Dateiname auf Fundort. EINMAL erhoben, danach
        ''' nur noch gelesen.
        '''
        ''' Warum gemerkt: an jeder Bindung haengt die Frage "gibt es diese Funktion?", und die wird
        ''' bei jedem Neuzeichnen ausgewertet. Bei jedem Mal in drei Ordnern nach Dateien zu suchen
        ''' waere Plattenzugriff im Zeichenpfad - genau die Sorte Kosten, die man erst bemerkt, wenn
        ''' der Ordner auf einem Netzlaufwerk liegt.</summary>
        Private Shared _inventory As Dictionary(Of String, String) = Nothing

        ''' <summary>Ein bekanntes Modell: woher es kommt, wie es heisst und woran man erkennt, dass
        ''' es unversehrt ist.
        '''
        ''' Die VERSION steckt im Dateinamen, nicht in einer Nebenangabe. Ein Modelltausch ist damit
        ''' ein neuer Name plus neue Pruefsumme: die alte Datei liegt harmlos daneben, statt heimlich
        ''' etwas anderes zu rechnen. Ohne Version im Namen koennte ein Wechsel eine Datei erwischen,
        ''' die andere Ein- und Ausgabeformen hat - und das ist ein Absturz, kein schlechteres
        ''' Ergebnis.
        '''
        ''' Die PRUEFSUMME steht in der Anwendung, nicht neben der Datei. Ein Modell wird einer
        ''' nativen Laufzeit zum Fressen gegeben; wer die Datei unterschiebt, bestimmt, was dort
        ''' laeuft. Eine Pruefsumme, die mit der Datei kommt, wuerde derselbe Angreifer mitliefern.</summary>
        Public NotInheritable Class ModelEntry
            ''' <summary>Der bestaendige Name des Modells, OHNE Version. Danach fragen die Dienste -
            ''' welche Datei das gerade ist, entscheidet dieser Dienst.</summary>
            Public Property Key As String = ""
            ''' <summary>Die AKTUELLE Datei. Ihr Name traegt die Version.</summary>
            Public Property FileName As String = ""
            ''' <summary>Aeltere Dateinamen, mit denen sich weiterarbeiten laesst. Wer nicht aktualisiert
            ''' hat, soll weiterarbeiten koennen - ein Modellwechsel darf niemandem sein Werkzeug
            ''' wegnehmen, nur weil er den Knopf noch nicht gedrueckt hat.
            '''
            ''' NUR, solange der Vertrag derselbe bleibt. Bei "lama" steht hier bewusst nichts: die
            ''' erste Fassung hatte zwei getrennte Eingaenge und gab 0 bis 255 aus, die zweite hat
            ''' einen Eingang mit vier Kanaelen und gibt 0 bis 1. Ein Rueckfall auf die alte Datei
            ''' ergaebe kein aelteres Ergebnis, sondern Unsinn.</summary>
            Public Property Predecessors As String() = New String() {}
            Public Property Purpose As String = ""
            Public Property Bytes As Long = 0
            Public Property Sha256 As String = ""
            ''' <summary>Womit diese Datei im Einstellungsdialog unter EINEM Eintrag steht.
            '''
            ''' Zwei verschiedene Dinge stehen hier zusammen, und der Unterschied ist wichtig:
            '''
            ''' BAUSTEINE einer Funktion (Objektauswahl: Kodierer und Dekodierer, Personen: Finden
            ''' und Vergleichen). Dort gilt "erst wenn alle vorliegen, gibt es die Funktion" - ein
            ''' halbes Modell ist keins.
            '''
            ''' WAHLMOEGLICHKEITEN derselben Funktion (Entrauschen: RAW und fertige Bilder,
            ''' Hochskalieren: fuenf).
            ''' Dort ist jede Datei fuer sich benutzbar, und die Dienste fragen auch einzeln nach
            ''' ihr. Zusammen stehen sie, weil ein Dialog mit fuenf Zeilen fuer eine Funktion den
            ''' Blick auf die anderen verstellt.
            '''
            ''' Der Dialog nennt in beiden Faellen den Teilstand ("3 von 5 vorhanden"), und der
            ''' Knopf holt die ganze Gruppe. Wer nur eines der Wahlmodelle will, legt seine Datei
            ''' selbst in den Modellordner.</summary>
            Public Property Group As String = ""

            ''' <summary>Rechnet diese Datei auf der Laufzeit? Die Ortstabelle ist eine Datenbank und
            ''' arbeitet auch dort, wo es die Laufzeit nicht gibt (macOS auf Intel).</summary>
            Public ReadOnly Property NeedsRuntime As Boolean
                Get
                    Return Group <> "Orte"
                End Get
            End Property

            ''' <summary>Darf dieses Modell auf die Grafikkarte? Eine POSITIVLISTE, und zwar aus
            ''' Absicht: was hier nicht steht, rechnet auf dem Prozessor.
            '''
            ''' Der Grund ist nicht Vorsicht, sondern gemessen (Zahlen im Audit, RENDERPIPELINE):
            '''
            ''' Der MASKENDEKODIERER bringt die Laufzeit auf der Karte zum ABBRUCH - nicht zu einer
            ''' Ausnahme, die sich abfangen liesse, sondern zu einem harten Ende des Prozesses aus
            ''' nativem Code heraus. Ein Klick mit der Objektauswahl haette die Anwendung beendet.
            ''' Ein Fehler dieser Art ist der Grund, warum hier eine Positivliste steht und keine
            ''' Ausschlussliste: ein neues Modell, das noch niemand gemessen hat, darf nicht von
            ''' selbst auf die Karte geraten.
            '''
            ''' GESICHTER FINDEN (YuNet) bleibt draussen, weil die Fahrt zur Karte und zurueck mehr
            ''' kostet als die Rechnung selbst: 2 ms auf dem Prozessor gegen 14 auf der Karte.
            '''
            ''' DIE LISTE HAENGT AN DER LAUFZEIT, nicht nur am Modell. Mit ONNX Runtime 1.29 sind
            ''' DFT und PRelu im WebGPU-Weg dazugekommen, und genau die Modelle, die darauf bauen,
            ''' kippen damit die Seite (Kachelgroessen wie im Betrieb, Median aus drei Laeufen):
            '''
            ''' <list type="bullet">
            ''' <item>OBJEKT ENTFERNEN (Fourier-Faltung, also DFT): auf der Karte 3302 ms unter
            ''' 1.28, 125 ms unter 1.29. Gegen 1655 ms auf dem Prozessor war es vorher ein Verlust
            ''' und ist jetzt ein Gewinn um das Dreizehnfache.</item>
            ''' <item>HOCHSKALIEREN, ZUEGIG (33 PRelu-Knoten): 749 ms unter 1.28, 18 ms unter 1.29,
            ''' gegen 96 ms auf dem Prozessor. Dasselbe gilt fuer die entrauschende Fassung.</item>
            ''' <item>GESICHTER VERGLEICHEN (50 PRelu-Knoten): 97 ms unter 1.28, 15 ms unter 1.29,
            ''' gegen 28 ms auf dem Prozessor. Das Laden kostet auf der Karte rund 170 ms mehr, es
            ''' lohnt also erst ab etwa vierzehn Gesichtern je Sitzung - ein Durchlauf durch eine
            ''' Sammlung liegt weit darueber.</item>
            ''' </list>
            '''
            ''' Wer die Laufzeit wechselt, misst diese Liste also neu. Der Messstand dafuer steht in
            ''' FerrumBuild/FerrumPix/Diagnostics/Modellmessung.</summary>
            Public Property GpuAllowed As Boolean = False

            ''' <summary>Rechnet dieses Modell OHNE Speicherarena und ohne Speichermuster der
            ''' Laufzeit? Fuer Modelle, deren einzelner Lauf sehr viel Arbeitsspeicher braucht.
            '''
            ''' Die Arena behaelt nach einem Lauf, was er belegt hat, und gibt es erst mit der
            ''' Sitzung zurueck; Sitzungen bleiben hier aber offen. Beim Motiv (BiRefNet lite auf
            ''' 1024) sind das ohne Arena gemessen rund 2 GB Spitze je Lauf (v2), danach bleiben gut
            ''' 0,6 GB belegt (Messung in FerrumBuild/FerrumPix/Diagnostics/Motivfassungen). Bei der
            ''' aelteren Fassung v1, die weiter benutzt werden kann, sind es gut 7 GB; mit Arena wuchs
            ''' sie ueber drei Laeufe bis 16 GB (Diagnostics/Motivmessung).</summary>
            Public Property WithoutMemoryArena As Boolean = False

            ''' <summary>Gibt dieses Modell auf dem PROZESSOR den Arbeitsspeicher am Ende jedes Laufs
            ''' zurueck? Gerechnet wird mit Arena wie sonst, sie wird danach nur geleert
            ''' (<see cref="GpuModelRunService.Run"/>). Fuer die Modelle, die sonst hunderte MB bis
            ''' mehrere GB bis zum Beenden behielten.
            '''
            ''' Nicht zusammen mit <see cref="WithoutMemoryArena"/>. Beim Motiv bleibt es bei jenem: mit
            ''' Arena stiege dort die Spitze eines Laufs. Gesichter, Augen und der Maskendekodierer
            ''' belegen zu wenig, als dass es lohnte (Messung in
            ''' FerrumBuild/FerrumPix/Diagnostics/Modellspeicher).</summary>
            Public Property ReturnsMemoryAfterRun As Boolean = False

            ''' <summary>Auf dem PROZESSOR ohne Speichermuster rechnen? Fuer ein Modell, dessen Eingang
            ''' zwischen den Laeufen die Groesse wechselt: mit Muster blieb beim Entfernen von Objekten
            ''' nach dem Wechsel auf eine andere Kachel und zurueck trotz
            ''' <see cref="ReturnsMemoryAfterRun"/> rund ein GB belegt. Zeit und Ergebnis bleiben
            ''' gleich.</summary>
            Public Property WithoutMemoryPattern As Boolean = False

            ''' <summary>Eigene Adresse, falls dieses Modell nicht bei den anderen liegt. Leer heisst:
            ''' <see cref="HerkunftBasis"/> plus Dateiname.
            '''
            ''' VORSICHT, hier steht NICHT die Urquelle, sondern die Abholadresse. Was dort liegt,
            ''' muss BIT FUER BIT unsere Datei sein - Groesse und Pruefsumme werden nach dem Holen
            ''' geprueft, und wo sie nicht passen, bleibt die Funktion aus. Das ist einmal passiert:
            ''' hier stand die Fundstelle des ONNX-Exports, und dort liegt nur der Graph mit den
            ''' Gewichten in einer NEBENdatei (3,8 MB statt 76,9 MB). Der Knopf haette gelaedt und
            ''' waere trotzdem nie fertig geworden. Wer diesen Wert setzt, laedt die Adresse einmal
            ''' selbst herunter und vergleicht die Pruefsumme mit dem Eintrag.</summary>
            Public Property Herkunft As String = ""

            ''' <summary>Traegt diese Datei eine Bedingung, die unsere eigene Lizenz NICHT deckt?
            '''
            ''' Genau ein Modell tut das (ArcFace, Begruendung bei <c>KnownEntries</c>), und die
            ''' Bedingung steht nicht im Weg der Anwendung, sondern im Weg des Anwenders: er laedt
            ''' die Datei herunter und darf sie kommerziell nicht benutzen. Deshalb ist es ein
            ''' Merkmal des Eintrags und keine Abfrage auf den Schluessel irgendwo in der
            ''' Oberflaeche - wer ein zweites solches Modell auftraegt, setzt hier das Merkmal und
            ''' bekommt die Rueckfrage vor dem Herunterladen; ihren TEXT muss er schreiben, denn
            ''' eine Bedingung ohne Namen und Quelle sagt nichts.</summary>
            Public Property NonCommercialOnly As Boolean = False

            ''' <summary>Kam diese Datei einer Gruppe nachtraeglich hinzu, als neue Fassung der
            ''' Funktion? Dann zeigt die Gruppe bei wem, der schon etwas von ihr hat, nicht nur
            ''' "1 von 2 vorhanden", sondern "Eine neuere Fassung liegt bereit" mit Aktualisieren.
            ''' Bei Wahlmoeglichkeiten wie beim Hochskalieren ist ein Teilstand dagegen der
            ''' Normalfall; deshalb ist es ein Merkmal des Eintrags und keine Regel fuer alle.</summary>
            Public Property NewInGroup As Boolean = False

            ''' <summary>Fruehere Dateien, deren Aufgabe diese uebernommen hat, OHNE dass sie
            ''' Vorgaenger waeren (anderer Vertrag, also kein Rueckfall wie bei
            ''' <see cref="Predecessors"/>). Liegt eine davon im Modellordner, hat der Nutzer die
            ''' Funktion schon einmal geholt, und die neue Datei gilt als Aktualisierung.</summary>
            Public Property ReplacesFiles As String() = New String() {}

            ''' <summary>Die Adresse, von der diese Datei geholt wird.</summary>
            Public ReadOnly Property Address As String
                Get
                    If Not String.IsNullOrWhiteSpace(Herkunft) Then Return Herkunft
                    Return HerkunftBasis & FileName
                End Get
            End Property
        End Class

        ''' <summary>Groesse und Pruefsumme von raw-denoise-bayer-v1.onnx, wie sie bei den Modellen zum
        ''' Herunterladen liegt. Ein neu trainiertes Netz bekommt einen neuen Dateinamen und neue Werte.
        '''
        ''' Das Netz ist ein EIGENES, von Grund auf selbst trainiertes, unter der Lizenz der Anwendung
        ''' (GPL-3.0-only). Es hat keine fremde Urquelle.</summary>
        Private Const MosaicModelBytes As Long = 5029102
        Private Const MosaicModelSha256 As String = "e4b8bcfc44083de02a4922a9b56fc0ab192729daa884eac6b62fbc525fea64fa"

        ''' <summary>Groesse und Pruefsumme von raw-denoise-xtrans-v1.onnx, dem eigenen Netz fuer Fujis
        ''' X-Trans-Sensoren. Ebenso selbst trainiert, ohne fremde Urquelle, GPL-3.0-only, und ebenso bei den
        ''' Modellen zum Herunterladen.
        '''
        ''' EINE GRUPPE mit TreeNet und NAFNet: Entrauschen ist fuer den Nutzer eine Wahl, welches Netz
        ''' eine Datei bekommt, entscheidet die Anwendung. Beide Netze sind NewInGroup, wer das
        ''' Entrauschen schon hatte, sieht sie als Aktualisierung statt als Teilstand.</summary>
        Private Const MosaicXTransModelBytes As Long = 5619727
        Private Const MosaicXTransModelSha256 As String = "9303b084cfdea686e50d82ed9d1121f2e492c996d2be7ecdb942764cc2e222a0"

        ''' <summary>Alle Modelle, die die Anwendung kennt. Wer eines hinzufuegt, traegt es hier ein;
        ''' sonst wird es beim Start nicht gesucht und die Funktion bliebe unsichtbar.
        '''
        ''' Die Gruppe "Personen" braucht BEIDE Dateien: die eine findet die Gesichter, die andere
        ''' macht aus einem Gesicht eine vergleichbare Zahlenreihe. Mit nur der ersten wuesste man,
        ''' DASS jemand im Bild ist, aber nie, ob es dieselbe Person ist wie nebenan - deshalb ist
        ''' die Gruppe erst vollstaendig etwas wert (siehe <c>Group</c>: ein halbes Modell ist keins).
        '''
        ''' Die Gruppe "Geschlossene Augen" (EyeStateService) braucht dasselbe Suchmodell. Es steht
        ''' dort ein zweites Mal, mit eigenem Schluessel und derselben Datei: so holt ihr Knopf alles,
        ''' was sie braucht, auch ohne die Gruppe "Personen" und deren Bedingung.
        '''
        ''' Die Gruppe "Orte" ist KEIN gelerntes Modell, sondern eine Nachschlagetabelle: 172384 Orte
        ''' mit Koordinaten, Region und anderen Namen (orte-v2). Sie laeuft trotzdem hier mit, weil sie dieselben Fragen stellt - hole
        ''' sie auf Knopfdruck, pruefe die Pruefsumme, blende die Funktion aus, wenn sie fehlt. Ein
        ''' zweiter Mechanismus daneben haette nichts gekonnt, was dieser nicht kann.
        '''
        ''' WARUM NICHT EINGEBETTET: 33 MB in jeder Auslieferung, auch fuer alle, die keine
        ''' Ortsnamen brauchen - und eine Ortstabelle veraltet, waehrend das Programm gleich bleibt.
        ''' Als eigene Datei laesst sie sich austauschen, ohne eine neue Programmversion zu bauen.
        '''
        ''' KEIN Kommentar INNERHALB der Liste: VB bricht dort die implizite Zeilenfortsetzung nach
        ''' dem Komma ab, und der Initialisierer laesst sich nicht mehr uebersetzen.
        '''
        ''' WOHER EINE DATEI STAMMT, steht NICHT hier. <c>Herkunft</c> ist die Adresse, von der wir
        ''' sie holen, und das ist bei allen bis auf eine unser eigenes Modell-Repo - nicht die
        ''' Urquelle. Die vollstaendige Kette je Datei (Originalprojekt, Gewichte, ONNX-Export,
        ''' Pruefsumme, Modellvertrag) liegt dort in <c>licenses/NOTICE-*.txt</c>. Wer hier nach der
        ''' Urquelle sucht, sucht am falschen Ort - genau das ist einmal passiert.
        '''
        ''' DIE EINE AUSNAHME IST ARCFACE, und zwar aus Lizenzgruenden. Der ONNX Model Zoo stellt
        ''' die Datei unter die Apache-2.0 seines Repos; die Gewichte stammen aber von InsightFace,
        ''' und dort sind die vortrainierten Modelle ausdruecklich auf nicht-kommerzielle Forschung
        ''' beschraenkt. Fuer eine GPL-3-Anwendung, die jedem Empfaenger auch die kommerzielle
        ''' Nutzung zusichert, ist das ein Widerspruch. Sein <c>Herkunft</c> zeigt deshalb auf den
        ''' Herausgeber selbst: der Anwender holt die Datei dort, statt dass WIR sie weitergeben.
        ''' Am 2026-08-08 geprueft, die Datei dort ist mit unserer bit fuer bit gleich. Warum ein
        ''' Modellwechsel das NICHT loest, steht in PERSONEN_UND_ORTE.md, Abschnitt 3a.</summary>
        Public Shared ReadOnly Property KnownEntries As IReadOnlyList(Of ModelEntry) =
            New List(Of ModelEntry) From {
                New ModelEntry With {.Key = "mobilesam-encoder",
                                        .FileName = "mobilesam-encoder-v1.onnx", .Group = "Objektauswahl",
                                        .Purpose = "Bildkodierer", .Bytes = 27982937, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "fec144aeb820a5a2f45ff4d6f3c46362ebd09227fdab1e6e42ae569ffa7cc3d6"},
                New ModelEntry With {.Key = "mobilesam-decoder",
                                        .FileName = "mobilesam-decoder-v1.onnx", .Group = "Objektauswahl",
                                        .Purpose = "Maskendekodierer", .Bytes = 16496934,
                                        .Sha256 = "a21b65b6e1b75e2c6265b36835747a0ab9169ec1ed725139a78ce90297f95126"},
                New ModelEntry With {.Key = "birefnet-lite",
                                        .FileName = "birefnet-lite-v2.onnx", .Predecessors = New String() {"birefnet-lite-v1.onnx"}, .Group = "Motiv",
                                        .Purpose = "Hauptmotiv als weiche Maske", .Bytes = 180839545, .WithoutMemoryArena = True,
                                        .Sha256 = "1e0da42f0fde010e32e938bad388457ecefe35806fde9d923421997861ae9391"},
                New ModelEntry With {.Key = "depth-anything-v2-small",
                                        .FileName = "depth-anything-v2-small-v1.onnx", .Group = "Tiefe",
                                        .Purpose = "Tiefenkarte", .Bytes = 99060839, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .NewInGroup = True, .ReplacesFiles = New String() {"midas-small-v1.onnx"},
                                        .Sha256 = "afb6a5c28f3b6bf1618c6e43f02073ef9dfdc70e937502d51603e57b0a1df10c"},
                New ModelEntry With {.Key = "lama",
                                        .FileName = "lama-v1.onnx", .Group = "Objekt entfernen",
                                        .Purpose = "Lücken füllen", .Bytes = 110513159, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .WithoutMemoryPattern = True,
                                        .Sha256 = "11ba60a0e23344f7d42d2aba31cf9a599e9d1b3bb265b41b68595e2a2d72df16"},
                New ModelEntry With {.Key = "treenet",
                                        .FileName = "treenet-v2.onnx", .Predecessors = New String() {"treenet-v1.onnx"}, .Group = "Entrauschen",
                                        .Purpose = "Rauschen in RAW-Dateien entfernen", .Bytes = 44664674, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .NewInGroup = True, .ReplacesFiles = New String() {"scunet-v1.onnx"},
                                        .Sha256 = "87ea69e71bc71924b7f3ee0aead830c634188e9a69b7be9a7e74f41e8e2e31ba"},
                New ModelEntry With {.Key = "nafnet",
                                        .FileName = "nafnet-v1.onnx", .Group = "Entrauschen",
                                        .Purpose = "Rauschen in fertigen Bildern entfernen", .Bytes = 118995025, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "052c9238b420e8f232c4030e583426a9ce2bff36d2305fb2484509361cbe395d"},
                New ModelEntry With {.Key = "raw-denoise-bayer",
                                        .FileName = "raw-denoise-bayer-v1.onnx", .Group = "Entrauschen",
                                        .Purpose = "Rauschen in RAW-Dateien mit Bayer-Sensor entfernen", .Bytes = MosaicModelBytes, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .NewInGroup = True,
                                        .Sha256 = MosaicModelSha256},
                New ModelEntry With {.Key = "raw-denoise-xtrans",
                                        .FileName = "raw-denoise-xtrans-v1.onnx", .Group = "Entrauschen",
                                        .Purpose = "Rauschen in RAW-Dateien mit X-Trans-Sensor entfernen", .Bytes = MosaicXTransModelBytes, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .NewInGroup = True,
                                        .Sha256 = MosaicXTransModelSha256},
                New ModelEntry With {.Key = "realesrgan-x4",
                                        .FileName = "realesrgan-x4-v1.onnx", .Group = "Hochskalieren",
                                        .Purpose = "Vierfach, gründlich", .Bytes = 67051642, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "4e455536c3e41c8f04a77b455165b01e11ab4217fd86212bdfd69d707023aece"},
                New ModelEntry With {.Key = "realesrgan-x2",
                                        .FileName = "realesrgan-x2-v1.onnx", .Group = "Hochskalieren",
                                        .Purpose = "Zweifach, gründlich", .Bytes = 67075997, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "c37a9de8d7b92e4fb3705b5d305080d10a2ada8fd2dd8ce25e37c26cf9d89042"},
                New ModelEntry With {.Key = "realesrgan-fast-x4",
                                        .FileName = "realesrgan-fast-x4-v1.onnx", .Group = "Hochskalieren",
                                        .Purpose = "Vierfach, zügig", .Bytes = 4866420, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "d92d4628a6f570a8686fa9f8b0180c712fa36b04209ce0752949fac3cd760242"},
                New ModelEntry With {.Key = "realesrgan-fast-wdn-x4",
                                        .FileName = "realesrgan-fast-wdn-x4-v1.onnx", .Group = "Hochskalieren",
                                        .Purpose = "Vierfach, zügig und entrauschend", .Bytes = 4866420, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "abc25fa980e4cc60ddef472f37e61b5e788831f01a8087cc4af596b4c73d5a40"},
                New ModelEntry With {.Key = "realesrgan-anime-x4",
                                        .FileName = "realesrgan-anime-x4-v1.onnx", .Group = "Hochskalieren",
                                        .Purpose = "Vierfach, für Zeichnungen", .Bytes = 17939967, .GpuAllowed = True, .ReturnsMemoryAfterRun = True,
                                        .Sha256 = "9d094b3efa58f18f10e7eec7acd6f9ee534d4ccd50ba265c599cd6e99549bfea"},
                New ModelEntry With {.Key = "yunet",
                                        .FileName = "yunet-v1.onnx", .Group = "Personen",
                                        .Purpose = "Gesichter finden", .Bytes = 232589,
                                        .Sha256 = "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4"},
                New ModelEntry With {.Key = "arcface",
                                        .FileName = "arcface-r100-v1.onnx", .Group = "Personen",
                                        .Purpose = "Gesichter vergleichen", .Bytes = 261036388, .GpuAllowed = True,
                                        .Herkunft = "https://huggingface.co/onnxmodelzoo/arcfaceresnet100-8/resolve/main/arcfaceresnet100-8.onnx",
                                        .NonCommercialOnly = True,
                                        .Sha256 = "f3a6bc281e72f88862f5748b53be3d76b3b48f8f1ab1f4a537941bdc4e1b01da"},
                New ModelEntry With {.Key = "yunet-eyes",
                                        .FileName = "yunet-v1.onnx", .Group = "Geschlossene Augen",
                                        .Purpose = "Gesichter finden", .Bytes = 232589,
                                        .Sha256 = "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4"},
                New ModelEntry With {.Key = "face-landmarks",
                                        .FileName = "face-landmarks-v1.onnx", .Group = "Geschlossene Augen",
                                        .Purpose = "Gesichtspunkte bestimmen", .Bytes = 4921009,
                                        .Sha256 = "df0095e67c1875616c6fa4e531aeb63e49c55fcea8f1b0b2ee350869bb20067b"},
                New ModelEntry With {.Key = "face-blendshapes",
                                        .FileName = "face-blendshapes-v1.onnx", .Group = "Geschlossene Augen",
                                        .Purpose = "Lidschluss beurteilen", .Bytes = 1882082,
                                        .Sha256 = "eb02811de902804369cc37efcc311fdefbcb59bad61a71ac3e7d4ac76cf082c8"},
                New ModelEntry With {.Key = "ram-plus",
                                        .FileName = "ram-plus-int8-v1.onnx", .Group = "Automatische Stichwörter",
                                        .Purpose = "Bildinhalte erkennen (INT8, 833 MB)", .Bytes = 872789856, .ReturnsMemoryAfterRun = True,
                                        .Herkunft = "https://huggingface.co/anakhiu/ram-plus-onnx-int8/resolve/f5226bd4d7667a08fe475b95dcf0be66c86aa4fb/ram_plus_int8.onnx",
                                        .Sha256 = "44836da6724dcbdd7446632599c190426af96bd47d4457d47d876b019e10f8bd"},
                New ModelEntry With {.Key = "ram-plus-tags",
                                        .FileName = "ram-plus-tags-v1.txt", .Group = "Automatische Stichwörter",
                                        .Purpose = "Stichwortvokabular", .Bytes = 41904,
                                        .Herkunft = "https://huggingface.co/anakhiu/ram-plus-onnx-int8/resolve/f5226bd4d7667a08fe475b95dcf0be66c86aa4fb/ram_tag_list.txt",
                                        .Sha256 = "5d96d2f7225527480ad773aaac76b6e5c08a18adf6eae9ca7d2ab923d5e7bd8b"},
                New ModelEntry With {.Key = "ram-plus-thresholds",
                                        .FileName = "ram-plus-thresholds-v1.txt", .Group = "Automatische Stichwörter",
                                        .Purpose = "Modellspezifische Mindestwerte", .Bytes = 22016,
                                        .Herkunft = "https://huggingface.co/anakhiu/ram-plus-onnx-int8/resolve/f5226bd4d7667a08fe475b95dcf0be66c86aa4fb/ram_tag_list_threshold.txt",
                                        .Sha256 = "b6f81d0de1bc7f9c251af512c413eae976c77dbfbadf700d4e3d90510f4c6447"},
                New ModelEntry With {.Key = "orte",
                                        .FileName = "orte-v2.sqlite", .Predecessors = New String() {"orte-v1.sqlite"}, .Group = "Orte",
                                        .Purpose = "Ortsnamen zu Koordinaten", .Bytes = 34312192,
                                        .Sha256 = "a6749624b2546250c5d76f51978c9ef9efd904737559087afd37a355bcb97f83"}}

        ''' <summary>Woher die Dateien kommen: DIREKT von der Ablage, ohne Umweg.
        '''
        ''' Bewusst keine Weiterleitung ueber die Projektseite. Eine Weiterleitung sieht die
        ''' IP-Adresse des Nutzers genauso wie das Ziel - man haette also einen zweiten Mitwisser
        ''' geschaffen, ohne etwas zu gewinnen. Wer ein Modell holt, spricht mit genau einer Stelle.
        '''
        ''' Der Preis: die Adresse steckt in der ausgelieferten Anwendung. Wechselt der Ablageort,
        ''' greifen alte Fassungen ins Leere. Deshalb traegt jeder Eintrag seine eigene Adresse
        ''' tragen KANN - ein neues Modell an einem neuen Ort ist dann ein Registereintrag und keine
        ''' Umstellung.</summary>
        Public Const HerkunftBasis As String =
            "https://github.com/Bitpainter75/FerrumPix-Models/releases/download/modelle-v1/"

        ''' <summary>Der Eintrag zu einem Schluessel, oder Nothing.</summary>
        Public Shared Function EntryFor(key As String) As ModelEntry
            If String.IsNullOrWhiteSpace(key) Then Return Nothing
            Return KnownEntries.FirstOrDefault(
                Function(e) String.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Welche Datei dieses Modells gerade BENUTZT wird: die aktuelle, wenn sie da ist,
        ''' sonst die neueste vorhandene aeltere. Leer, wenn keine da ist.
        '''
        ''' Die Reihenfolge ist der ganze Punkt: wer aktualisiert hat, bekommt die neue; wer nicht,
        ''' arbeitet mit der alten weiter, statt vor einem verschwundenen Werkzeug zu stehen.</summary>
        Public Shared Function BestFile(key As String) As String
            Dim e = EntryFor(key)
            If e Is Nothing Then Return ""
            If ModelPresent(e.FileName) Then Return e.FileName
            If e.Predecessors IsNot Nothing Then
                For Each older In e.Predecessors
                    If ModelPresent(older) Then Return older
                Next
            End If
            Return ""
        End Function

        ''' <summary>Liegt eine AELTERE Fassung vor, waehrend es eine neuere gibt? Dann erscheint der
        ''' Aktualisieren-Knopf - und alles laeuft in der Zwischenzeit weiter.</summary>
        Public Shared Function IsUpdatable(key As String) As Boolean
            Dim e = EntryFor(key)
            If e Is Nothing Then Return False
            If ModelPresent(e.FileName) Then Return False
            Return Not String.IsNullOrEmpty(BestFile(key))
        End Function

        ''' <summary>Die Sitzung zum gerade benutzten Stand eines Modells.</summary>
        Public Shared Function SessionFor(key As String) As InferenceSession
            Dim file = BestFile(key)
            If String.IsNullOrEmpty(file) Then Return Nothing
            Return Session(file)
        End Function

        ''' <summary>Die Pruefsumme einer Datei, oder leer. Kleinbuchstaben, ohne Trenner.</summary>
        Public Shared Function ChecksumOf(path As String) As String
            Try
                Using strom = File.OpenRead(path)
                    Using sha = Security.Cryptography.SHA256.Create()
                        Return BitConverter.ToString(sha.ComputeHash(strom)).Replace("-", "").ToLowerInvariant()
                    End Using
                End Using
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Stimmt die Datei mit dem ueberein, was die Anwendung erwartet?</summary>
        Public Shared Function IsIntact(entry As ModelEntry) As Boolean
            If entry Is Nothing Then Return False
            Dim path = ModelPath(entry.FileName)
            If String.IsNullOrEmpty(path) Then Return False
            Try
                If New IO.FileInfo(path).Length <> entry.Bytes Then Return False
            Catch
                Return False
            End Try
            Return String.Equals(ChecksumOf(path), entry.Sha256, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Alle Dateinamen, nach denen beim Start gesucht wird - die aktuellen UND die
        ''' aelteren. Nur so kann festgestellt werden, dass jemand mit einer alten Fassung arbeitet.</summary>
        Private Shared ReadOnly Property KnownFiles As String()
            Get
                Return KnownEntries.
                    SelectMany(Function(e) New String() {e.FileName}.Concat(If(e.Predecessors, New String() {})).
                                                     Concat(If(e.ReplacesFiles, New String() {}))).
                    Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            End Get
        End Property

        ''' <summary>Einmal beim Start nachsehen, welche Modelle vorliegen. Danach steht fest, welche
        ''' Funktionen es in dieser Sitzung gibt - und die Oberflaeche blendet aus, was fehlt.
        '''
        ''' Bewusst EINMAL und nicht bei jedem Zugriff: eine Funktion, die mitten in der Arbeit
        ''' auftaucht oder verschwindet, weil jemand eine Datei verschoben hat, ist schlimmer als
        ''' eine, die erst nach einem Neustart erscheint. Wer ein Modell nachlegt, kann ueber
        ''' <see cref="CheckAgain"/> auch ohne Neustart nachsehen lassen.</summary>
        Public Shared Sub CheckInventory()
            Dim found = New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            For Each name In KnownFiles
                For Each place In SearchPaths
                    If String.IsNullOrEmpty(place) Then Continue For
                    Dim candidate = Path.Combine(place, name)
                    If File.Exists(candidate) Then
                        found(name) = candidate
                        Exit For
                    End If
                Next
            Next
            Dim changed As Boolean
            SyncLock _lock
                changed = _inventory Is Nothing OrElse Not SameFiles(_inventory, found)
                _inventory = found
            End SyncLock
            DiagnosticLogService.LogAlways("KiModell",
                $"Modelle: {found.Count} von {KnownEntries.Count} gefunden" &
                If(found.Count = 0, "", " (" & String.Join(", ", found.Keys) & ")"))
            ' Erst NACH dem Ablegen melden, damit jeder Zuhoerer den neuen Bestand sieht, und nur bei
            ' echter Aenderung - der Aufruf beim Start soll keine Runde durch die Oberflaeche treten.
            If changed Then RaiseEvent InventoryChanged(Nothing, EventArgs.Empty)
        End Sub

        ''' <summary>Zwei Bestandslisten mit demselben Inhalt? Verglichen werden Name UND Ort: eine
        ''' Datei, die vom Nutzerordner in den Programmordner wandert, ist eine Aenderung.</summary>
        Private Shared Function SameFiles(a As Dictionary(Of String, String),
                                          b As Dictionary(Of String, String)) As Boolean
            If a.Count <> b.Count Then Return False
            For Each pair In a
                Dim other As String = Nothing
                If Not b.TryGetValue(pair.Key, other) Then Return False
                If Not String.Equals(pair.Value, other, StringComparison.Ordinal) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Noch einmal nachsehen - fuer den Fall, dass jemand waehrend der Sitzung ein
        ''' Modell abgelegt hat. Bereits offene Sitzungen bleiben, sie sind ja gueltig.</summary>
        Public Shared Sub CheckAgain()
            CheckInventory()
        End Sub

        ''' <summary>Vollstaendiger Pfad einer Modelldatei, am ersten Ort, an dem sie liegt. Leer,
        ''' wenn sie nirgends liegt.</summary>
        Public Shared Function ModelPath(fileName As String) As String
            If String.IsNullOrWhiteSpace(fileName) Then Return ""
            Dim table As Dictionary(Of String, String)
            SyncLock _lock
                table = _inventory
            End SyncLock
            ' Noch nie geprueft (Pruefstand, frueher Aufruf): dann jetzt, statt Nichts zu melden.
            If table Is Nothing Then
                CheckInventory()
                SyncLock _lock
                    table = _inventory
                End SyncLock
            End If
            Dim p As String = Nothing
            If table IsNot Nothing AndAlso table.TryGetValue(fileName, p) Then Return p
            Return ""
        End Function

        ''' <summary>Liegt dieses Modell irgendwo vor?</summary>
        Public Shared Function ModelPresent(fileName As String) As Boolean
            Return Not String.IsNullOrEmpty(ModelPath(fileName))
        End Function

        ''' <summary>Liegt eine der Dateien, die dieser Eintrag abgeloest hat, noch im Modellordner
        ''' (<see cref="ModelEntry.ReplacesFiles"/>)?</summary>
        Public Shared Function HasReplacedFile(key As String) As Boolean
            Dim e = EntryFor(key)
            If e Is Nothing OrElse e.ReplacesFiles Is Nothing Then Return False
            Return e.ReplacesFiles.Any(Function(f) ModelPresent(f))
        End Function

        ''' <summary>Liegt fuer diesen Baustein wenigstens eine bekannte Fassung im eigenen
        ''' Modellordner? Nur solche Dateien darf die Anwendung aus den Einstellungen entfernen:
        ''' mitgelieferte oder systemweit installierte Modelle bleiben unangetastet.</summary>
        Public Shared Function CanRemoveUserModel(key As String) As Boolean
            Dim entry = EntryFor(key)
            If entry Is Nothing OrElse IsUsedByOtherGroup(entry) Then Return False
            Return KnownFileNames(entry).Any(Function(name) File.Exists(Path.Combine(ModelFolder, name)))
        End Function

        ''' <summary>Gehoert dieselbe Datei auch zu einer anderen Gruppe, von der noch mehr vorliegt
        ''' (YuNet bei Personen und bei geschlossenen Augen)? Dann bleibt sie beim Entfernen
        ''' liegen, sonst naehme das Entfernen der einen Funktion die andere mit.</summary>
        Private Shared Function IsUsedByOtherGroup(entry As ModelEntry) As Boolean
            Return KnownEntries.Any(
                Function(twin) twin IsNot entry AndAlso twin.Group <> entry.Group AndAlso
                               String.Equals(twin.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase) AndAlso
                               KnownEntries.Any(Function(e) e.Group = twin.Group AndAlso
                                                            Not String.Equals(e.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase) AndAlso
                                                            Not String.IsNullOrEmpty(BestFile(e.Key))))
        End Function

        ''' <summary>Entfernt bekannte Fassungen der angegebenen Modelle aus dem EIGENEN
        ''' Modellordner. Weder fremde Dateinamen noch Dateien aus Suchpfaden des Systems werden
        ''' angeruehrt. Offene Sitzungen bleiben bestehen, damit ein laufender Auftrag nicht durch
        ''' das Schliessen nativer Handles abstuerzt; neue Auftraege sehen die Datei nicht mehr.</summary>
        Public Shared Function RemoveUserModels(keys As IEnumerable(Of String)) As Boolean
            If keys Is Nothing Then Return False
            Dim names = keys.Select(Function(key) EntryFor(key)).
                Where(Function(entry) entry IsNot Nothing AndAlso Not IsUsedByOtherGroup(entry)).
                SelectMany(Function(entry) KnownFileNames(entry)).
                Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If names.Count = 0 Then Return False

            Dim removedAny = False
            Try
                For Each name In names
                    Dim modelPath = IO.Path.Combine(ModelFolder, name)
                    If Not File.Exists(modelPath) Then Continue For
                    File.Delete(modelPath)
                    removedAny = True
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("AiModelService.RemoveUserModels", ex)
                Return False
            Finally
                CheckAgain()
            End Try
            Return removedAny
        End Function

        Private Shared Function KnownFileNames(entry As ModelEntry) As IEnumerable(Of String)
            If entry Is Nothing Then Return Enumerable.Empty(Of String)()
            Return New String() {entry.FileName}.Concat(If(entry.Predecessors, Array.Empty(Of String)()))
        End Function

        ''' <summary>Gilt eine Sperre fuer die Karte, an die WIRKLICH angehaengt wurde? Geprueft wurde
        ''' vorher das Ziel; TryApply bestimmt die Karte aber neu, und wurde dazwischen umgewaehlt,
        ''' haengt es an einer anderen. Ist die oder das Modell auf ihr gesperrt, bleibt es beim
        ''' Prozessor (der Zweig darunter).</summary>
        Private Shared Function IsBlockedOn(fileName As String, deviceKey As String) As Boolean
            Return IsGpuFailedModel(fileName, deviceKey) OrElse GpuAccelerationService.IsCardKnownFailed(deviceKey)
        End Function

        ''' <summary>Ist dieses Modell auf dieser Karte gesperrt, nach einem Absturz (auch aus einem
        ''' frueheren Programmlauf) oder nach einem Fehler in diesem? Die Sperren stehen in
        ''' <see cref="GpuModelBlockService"/> (gpu-blocked.json); eine aus einem Absturz verfaellt mit
        ''' neuem Treiber oder neuem Bau der Anwendung, eine aus einem Fehler mit dem Programmende.</summary>
        Private Shared Function IsGpuFailedModel(fileName As String, deviceKey As String) As Boolean
            Return IsGpuFailedForGood(fileName, deviceKey) OrElse GpuMemoryBudget.IsHeldBack(fileName, deviceKey)
        End Function

        ''' <summary>Dasselbe ohne den Speichermangel des Augenblicks: danach fragt, wer gerade neu entscheidet,
        ''' ob der Speicher reicht (<see cref="RunInCardMemory"/>).</summary>
        Private Shared Function IsGpuFailedForGood(fileName As String, deviceKey As String) As Boolean
            Return GpuModelBlockService.IsBlocked(fileName, deviceKey) OrElse IsGpuRunFailed(fileName, deviceKey)
        End Function

        ''' <summary>Modelle, deren LAUF auf einer Karte in diesem Programmlauf gescheitert ist
        ''' (Dateiname und Karte). Nur im Speicher und nur bis zum Programmende, anders als die Sperren in
        ''' <see cref="GpuModelBlockService"/>. Ein sicher erkannter Speichermangel steht nicht hier, sondern
        ''' in <see cref="GpuMemoryBudget"/>, und vergeht, sobald wieder genug frei ist.</summary>
        Private Shared ReadOnly _gpuRunFailed As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Private Shared ReadOnly _gpuRunFailedLock As New Object()

        Private Shared Function IsGpuRunFailed(fileName As String, deviceKey As String) As Boolean
            If String.IsNullOrEmpty(fileName) OrElse String.IsNullOrEmpty(deviceKey) Then Return False
            SyncLock _gpuRunFailedLock
                Return _gpuRunFailed.Contains(fileName & "|" & deviceKey)
            End SyncLock
        End Function

        ''' <summary>Der Lauf dieses Modells ist auf dieser Karte gescheitert: bis zum Programmende
        ''' rechnet es auf dem Prozessor. Die naechste Frage nach der Sitzung baut sie dort neu
        ''' (<see cref="LoadSession"/> vergleicht das Ziel).</summary>
        Friend Shared Sub NoteGpuRunFailed(fileName As String, deviceKey As String)
            If String.IsNullOrEmpty(fileName) OrElse String.IsNullOrEmpty(deviceKey) Then Return
            SyncLock _gpuRunFailedLock
                _gpuRunFailed.Add(fileName & "|" & deviceKey)
            End SyncLock
        End Sub

        ''' <summary>Ein ganzer Auftrag mit dem Modell <paramref name="key"/>, auf der Karte, solange deren freier
        ''' Speicher reicht (<see cref="GpuMemoryBudget"/>): sonst werden erst eigene unbenutzte Sitzungen
        ''' freigegeben, dann gilt die naechste Kachel aus <paramref name="edges"/>, zuletzt rechnet der
        ''' Prozessor. Geht der Speicher erst beim Rechnen aus, faengt derselbe Auftrag nach denselben Regeln von
        ''' vorn an.
        '''
        ''' <paramref name="run"/> bekommt die Sitzung mit ihrer Kachel (<see cref="SessionHandle.TileEdge"/>) und
        ''' laesst <see cref="GpuMemoryShortException"/> durch. Er darf die Sitzung nach dem Ende nicht behalten,
        ''' sonst bleibt der Speicher belegt.</summary>
        ''' <param name="edges">Zu einer Karte die moeglichen Kacheln, die groesste zuerst.</param>
        Friend Shared Function RunInCardMemory(Of T As Class)(key As String, edges As Func(Of String, Integer()),
                                                              run As Func(Of SessionHandle, T)) As T
            Do
                Dim memoryShort = False
                Dim result = RunAttempt(key, edges, run, memoryShort)
                If Not memoryShort Then Return result
                ' Gleich freigeben und nicht erst mit dem naechsten Auftrag: die volle Karte fehlte sonst
                ' solange allen Programmen.
                GpuMemoryBudget.ReleaseIdle()
                ' Endet sicher: nach hoechstens GpuMemoryBudget.FailureLimit Versuchen ist das Modell vermerkt,
                ' und der naechste rechnet auf dem Prozessor.
            Loop
        End Function

        ''' Eigener Rahmen und nie eingebaut: erst wenn er weg ist, zeigt niemand mehr auf die gescheiterte
        ''' Sitzung, und der Speicher der Karte kann frei werden.
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.NoInlining)>
        Private Shared Function RunAttempt(Of T As Class)(key As String, edges As Func(Of String, Integer()),
                                                          run As Func(Of SessionHandle, T), ByRef memoryShort As Boolean) As T
            Dim fileName = BestFile(key)
            If String.IsNullOrEmpty(fileName) OrElse Not EnsureRuntime() Then Return Nothing
            Dim deviceKey = If(GpuAccelerationService.ShouldUse AndAlso IsGpuAllowed(fileName), GpuAccelerationService.ActiveDeviceKey, "")
            If Not String.IsNullOrEmpty(deviceKey) AndAlso IsGpuFailedForGood(fileName, deviceKey) Then deviceKey = ""
            Using job = GpuMemoryBudget.BeginJob(fileName, deviceKey, If(String.IsNullOrEmpty(deviceKey), Nothing, edges(deviceKey)))
                Dim loaded = SessionAndDevice(fileName)
                If loaded Is Nothing OrElse loaded.Session Is Nothing Then Return Nothing
                If loaded.OnGpu AndAlso String.Equals(loaded.Accelerator, deviceKey, StringComparison.Ordinal) Then
                    loaded.TileEdge = job.Edge
                Else
                    ' Die Karte hat das Modell nicht genommen: der Auftrag belegt dort nichts.
                    job.Dispose()
                End If
                Try
                    Return run(loaded)
                Catch ex As GpuMemoryShortException When loaded.OnGpu
                    GpuMemoryBudget.NoteShort(fileName, loaded.Accelerator, Math.Max(GpuMemoryBudget.SingleSize, loaded.TileEdge), job.FreeWhenGrantedMiB)
                    memoryShort = True
                    Return Nothing
                End Try
            End Using
        End Function

        ''' <summary>Rechnet mit dem Modell <paramref name="key"/> und weicht auf den Prozessor aus,
        ''' wenn der Lauf auf der Grafikkarte scheitert.
        '''
        ''' Der Aufbau einer Sitzung faellt schon selbst auf den Prozessor zurueck
        ''' (<see cref="LoadSession"/>). Fuer den LAUF geschieht es hier: das Modell wird fuer diese Karte
        ''' bis zum Programmende vermerkt, die Sitzung auf dem Prozessor neu geholt und EINMAL neu gerechnet.
        ''' Fehlt nur Kartenspeicher, gilt <see cref="RunInCardMemory"/>: kleiner wird hier nicht gerechnet,
        ''' und vermerkt bleibt das Modell nur, bis wieder genug frei ist.
        '''
        ''' Ein Abbruch ist kein Fehler der Karte und geht unveraendert hinaus. Scheitert auch der
        ''' Lauf auf dem Prozessor, fliegt dessen Ausnahme.</summary>
        ''' <returns>Das Ergebnis von <paramref name="run"/>, Nothing ohne Sitzung.</returns>
        Public Shared Function RunWithProcessorFallback(Of T As Class)(key As String, run As Func(Of SessionHandle, T)) As T
            Return RunInCardMemory(key, Function(deviceKey) New Integer() {GpuMemoryBudget.SingleSize},
                                   Function(loaded) RunOnceMoreOnProcessor(key, loaded, run))
        End Function

        Private Shared Function RunOnceMoreOnProcessor(Of T As Class)(key As String, loaded As SessionHandle, run As Func(Of SessionHandle, T)) As T
            If Not loaded.OnGpu Then Return run(loaded)
            Try
                Return run(loaded)
            Catch ex As OperationCanceledException
                Throw
            Catch ex As GpuMemoryShortException
                Throw
            Catch ex As Exception
                If Not NoteRunFailureForRetry(key, loaded.Accelerator, ex, Nothing) Then Throw
            End Try
            Dim onProcessor = SessionAndDeviceFor(key)
            If onProcessor Is Nothing OrElse onProcessor.Session Is Nothing OrElse onProcessor.OnGpu Then Return Nothing
            Return run(onProcessor)
        End Function

        ''' <summary>Fuer Dienste, die ihren Auftrag in Kacheln rechnen und den Fehler selbst fangen
        ''' (Entrauschen, Objekt entfernen, Hochskalieren): ist der Lauf auf einer Grafikkarte
        ''' gescheitert und lohnt ein zweiter Versuch?
        '''
        ''' Wahr heisst: das Modell ist fuer diese Karte bis zum Programmende vermerkt
        ''' (<see cref="NoteGpuRunFailed"/>), und die naechste Sitzung liegt auf dem Prozessor. Der Dienst ruft sich dann selbst noch einmal; weil die Kachelgroesse
        ''' am Rechenwerk haengt, faengt er dabei von vorn an. Falsch bei einem Abbruch, bei einem
        ''' Fehler, der nicht aus der Modelllaufzeit kommt, bei einem
        ''' Lauf, der schon auf dem Prozessor war, und wenn keine andere Sitzung zu haben ist: dann
        ''' bleibt es bei der Meldung des Dienstes.
        '''
        ''' Das faengt nur, was als AUSNAHME ankommt. Beendet der Treiber den Prozess, greift
        ''' stattdessen die Laufmarke (<see cref="GpuModelBlockService"/>) beim naechsten Start.</summary>
        Public Shared Function NoteRunFailureForRetry(key As String, accelerator As String, ex As Exception,
                                                      cancel As Threading.CancellationToken) As Boolean
            If String.IsNullOrEmpty(accelerator) Then Return False
            If TypeOf ex Is OperationCanceledException OrElse cancel.IsCancellationRequested Then Return False
            ' Nur ein Fehler der LAUFZEIT ist einer der Karte. Die Fangbloecke der Dienste umfassen
            ' auch Fortschrittsmeldung, Bitmaps und Nacharbeit; ein Fehler dort naehme das Modell
            ' sonst grundlos von der Karte, und der zweite Lauf scheiterte an derselben Stelle.
            ' Der zweite ist die abgelaufene Frist eines Laufs, der nicht zurueckkam, der dritte ein Lauf,
            ' der ohne Fehler endete und Unsinn lieferte.
            If Not TypeOf ex Is OnnxRuntimeException AndAlso Not TypeOf ex Is GpuRunTimeoutException AndAlso
               Not TypeOf ex Is UnusableModelResultException Then Return False
            Dim fileName = BestFile(key)
            If String.IsNullOrEmpty(fileName) Then Return False
            NoteGpuRunFailed(fileName, accelerator)
            DiagnosticLogService.LogAlways("KiModell",
                $"Lauf auf der Grafikkarte gescheitert, weiter auf dem Prozessor: {fileName} - {ex?.Message}")
            ' Nur weiter, wenn die naechste Sitzung wirklich auf dem PROZESSOR liegt. Wurde gerade auf
            ' eine andere Karte umgewaehlt, liefe der zweite Versuch sonst wieder auf einer Karte, und
            ' scheiterte er dort, der dritte auf der naechsten.
            Dim nextSession = SessionAndDeviceFor(key)
            Return nextSession IsNot Nothing AndAlso nextSession.Session IsNot Nothing AndAlso Not nextSession.OnGpu
        End Function

        ''' <summary>Fuer die Probe: das Modell sperren, AUSSER es laeuft schon auf dieser Karte.
        ''' Pruefen und Sperren unter _lock, demselben Schloss wie Veroeffentlichen und Entsperren
        ''' im Sitzungsaufbau; siehe dort. Kartenname und Treiber werden VOR dem Schloss gelesen:
        ''' der Kartenname nimmt das Schloss der Grafikbeschleunigung, und unter _lock waere das die
        ''' umgekehrte Reihenfolge zur Kartenabfrage (die unter ihrem Schloss die Laufzeit hier laedt).</summary>
        Friend Shared Sub NoteGpuFailedModelUnlessRunning(fileName As String, deviceKey As String)
            If String.IsNullOrEmpty(deviceKey) Then Return
            Dim label = GpuAccelerationService.DeviceLabelFor(deviceKey)
            Dim driver = GpuModelBlockService.CurrentDriver(deviceKey)
            SyncLock _lock
                If _sessions.Any(Function(kv) String.Equals(Path.GetFileName(kv.Key), fileName, StringComparison.OrdinalIgnoreCase) AndAlso
                                              String.Equals(kv.Value.Accelerator, deviceKey, StringComparison.Ordinal)) Then Return
                GpuModelBlockService.Note(fileName, deviceKey, GpuModelBlockService.ReasonError, label, driver)
            End SyncLock
        End Sub

        ''' <summary>Die GPU-Probe hat dieses Modell auf dieser Karte gerade laufen sehen: die Sperre
        ''' aus einem FEHLER gilt nicht mehr, sonst bliebe es trotz bestaetigter Tauglichkeit auf dem
        ''' Prozessor. Eine Sperre aus einem Absturz bleibt (der kann erst im Lauf kommen).</summary>
        Friend Shared Sub ClearGpuFailedModel(fileName As String, deviceKey As String)
            GpuModelBlockService.ClearError(fileName, deviceKey)
        End Sub

        ''' <summary>Auch die GPU-Probe sperrt so ein Modell, das auf der angehaengten Karte an sich
        ''' selbst scheitert (GpuAccelerationService.Probe). Die Sperre steht in der Sperrdatei, gilt
        ''' aber nur bis zum Programmende; frueher hebt sie ein gelungener Aufbau oder der Knopf in den
        ''' Einstellungen auf. Nicht unter _lock rufen (siehe oben).</summary>
        Friend Shared Sub NoteGpuFailedModel(fileName As String, deviceKey As String)
            GpuModelBlockService.Note(fileName, deviceKey, GpuModelBlockService.ReasonError)
        End Sub

        ''' <summary>Darf diese DATEI auf die Grafikkarte? Die Antwort steht am Register-Eintrag,
        ''' gilt aber auch fuer dessen aeltere Fassungen - eine alte Datei rechnet dasselbe.
        '''
        ''' Unbekannte Dateien bekommen ein Nein. Wer eine eigene Datei in den Modellordner legt,
        ''' bekommt den Prozessor, und das ist die richtige Antwort: was sie auf der Karte tut, hat
        ''' niemand gemessen.</summary>
        Public Shared Function IsGpuAllowed(fileName As String) As Boolean
            If String.IsNullOrWhiteSpace(fileName) Then Return False
            For Each entry In KnownEntries
                If String.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase) Then Return entry.GpuAllowed
                If entry.Predecessors IsNot Nothing AndAlso
                   entry.Predecessors.Any(Function(older) String.Equals(older, fileName, StringComparison.OrdinalIgnoreCase)) Then
                    Return entry.GpuAllowed
                End If
            Next
            Return False
        End Function

        ''' <summary>Soll diese DATEI ohne Speicherarena rechnen (<see cref="ModelEntry.WithoutMemoryArena"/>)?
        ''' Wie bei <see cref="IsGpuAllowed"/> gilt der Eintrag auch fuer aeltere Fassungen.</summary>
        Public Shared Function IsWithoutMemoryArena(fileName As String) As Boolean
            If String.IsNullOrWhiteSpace(fileName) Then Return False
            For Each entry In KnownEntries
                If String.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase) Then Return entry.WithoutMemoryArena
                If entry.Predecessors IsNot Nothing AndAlso
                   entry.Predecessors.Any(Function(older) String.Equals(older, fileName, StringComparison.OrdinalIgnoreCase)) Then
                    Return entry.WithoutMemoryArena
                End If
            Next
            Return False
        End Function

        ''' Die Sitzungen auf dem Prozessor, deren Laeufe ihren Arbeitsspeicher zurueckgeben. Schwach
        ''' gehalten, also ohne eine Sitzung am Leben zu lassen.
        Private Shared ReadOnly _memoryReturning As New Runtime.CompilerServices.ConditionalWeakTable(Of InferenceSession, Object)()

        ''' <summary>Soll ein Lauf dieser Sitzung den Arbeitsspeicher am Ende zurueckgeben
        ''' (<see cref="ModelEntry.ReturnsMemoryAfterRun"/>)? Nein fuer jede Sitzung auf der Karte.</summary>
        Friend Shared Function ReturnsMemoryAfterRun(session As InferenceSession) As Boolean
            Dim ignored As Object = Nothing
            Return session IsNot Nothing AndAlso _memoryReturning.TryGetValue(session, ignored)
        End Function

        ''' <summary>Gilt der Vermerk fuer diese DATEI? Wie bei <see cref="IsGpuAllowed"/> auch fuer aeltere
        ''' Fassungen.</summary>
        Friend Shared Function FileReturnsMemoryAfterRun(fileName As String) As Boolean
            Return AnyEntryOfFile(fileName, Function(entry) entry.ReturnsMemoryAfterRun)
        End Function

        Private Shared Function AnyEntryOfFile(fileName As String, condition As Func(Of ModelEntry, Boolean)) As Boolean
            If String.IsNullOrWhiteSpace(fileName) Then Return False
            Return KnownEntries.Any(Function(entry) condition(entry) AndAlso
                (String.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase) OrElse
                 (entry.Predecessors IsNot Nothing AndAlso
                  entry.Predecessors.Any(Function(older) String.Equals(older, fileName, StringComparison.OrdinalIgnoreCase)))))
        End Function

        ''' <summary>Eine Sitzung auf dem Prozessor bauen, die eine Stelle dafuer. Beim Prozessende nicht mehr
        ''' (<see cref="GpuShutdownService"/>): auch nicht als Ersatz fuer eine, die auf der Karte ausfiel.</summary>
        Private Shared Function BuildProcessorSession(filePath As String, fileName As String, threads As Integer) As InferenceSession
            Using work = GpuShutdownService.TryEnter(), options = If(work Is Nothing, Nothing, BuildOptions(threads, fileName))
                If work Is Nothing Then Throw GpuShutdownService.ClosingError()
                If AnyEntryOfFile(fileName, Function(entry) entry.WithoutMemoryPattern) Then options.EnableMemoryPattern = False
                Dim session = New InferenceSession(filePath, options)
                If FileReturnsMemoryAfterRun(fileName) Then _memoryReturning.AddOrUpdate(session, fileName)
                Return session
            End Using
        End Function

        ''' <summary>Eine offene Sitzung und die Frage, auf welchem Rechenwerk sie gebaut wurde:
        ''' leer heisst Prozessor, sonst steht dort der Schluessel der Grafikkarte.
        '''
        ''' Ohne diesen Vermerk waere der Schalter in den Einstellungen eine Luege: die Sitzungen
        ''' bleiben offen, und eine bereits geladene bliebe auf dem Prozessor, obwohl die Karte
        ''' inzwischen eingeschaltet ist. Und weil dort der SCHLUESSEL steht und nicht nur ein Ja,
        ''' faellt auch der Wechsel von einer Karte auf eine andere auf.</summary>
        Private NotInheritable Class LoadedSession
            Public Property Session As InferenceSession
            Public Property Accelerator As String = ""
            ''' Mit wie vielen Faeden des Prozessors sie gebaut wurde. Die Zahl liest die Laufzeit
            ''' nur beim Bauen; eine geaenderte Einstellung braucht deshalb eine neue Sitzung.
            Public Property Threads As Integer
        End Class

        ''' <summary>Die Sitzungsoptionen, mit denen jedes Modell geladen wird.
        '''
        ''' Der Aufrufer gibt sie wieder frei - sie halten ein natives Handle. Das geht, sobald die
        ''' Sitzung steht: die Laufzeit liest die Optionen beim Bauen aus und braucht sie danach
        ''' nicht mehr.</summary>
        Private Shared Function BuildOptions(threads As Integer, fileName As String) As SessionOptions
            Dim options = New SessionOptions()
            If IsWithoutMemoryArena(fileName) Then
                ' Ohne Arena gibt die Laufzeit den Arbeitsspeicher eines Laufs danach wieder her;
                ' mit ihr behielte die offene Sitzung die ganze Spitze fuer den Rest der Sitzung.
                options.EnableCpuMemArena = False
                options.EnableMemoryPattern = False
            End If
            ' Ein Modell laeuft waehrend der Bearbeitung neben der Vorschau. Alle Kerne zu
            ' belegen liesse die Oberflaeche stehen; ab Werk deshalb die Haelfte, einstellbar
            ' unter Leistung (AppSettings.ModelThreadCount).
            options.IntraOpNumThreads = threads
            options.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
            ' Nur noch echte Fehler. Beim Optimieren meldet die Laufzeit sonst jede
            ' ungenutzte Groesse im Modell einzeln auf die Fehlerausgabe - hunderte Zeilen,
            ' die niemanden etwas angehen und echte Meldungen zudecken.
            options.LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
            Return options
        End Function

        ''' <summary>Eine EIGENE Sitzung auf dem Prozessor, neben der in der Liste. Fuer einen Dienst, der
        ''' einzelne Kacheln nachrechnet, die die Karte nicht brauchbar lieferte, waehrend die uebrigen
        ''' dort weiterlaufen (DenoiseModelServiceMosaic.vb). Sie gehoert dem Aufrufer, der gibt sie
        ''' frei.</summary>
        Friend Shared Function NewProcessorSession(fileName As String) As InferenceSession
            Dim threads = AppSettingsService.EffectiveModelThreadCount(AppSettingsService.Load().ModelThreadCount)
            Return BuildProcessorSession(ModelPath(fileName), fileName, threads)
        End Function

        ''' <summary>Das Schloss, unter dem GENAU DIESE Modelldatei gebaut wird.
        '''
        ''' Ein Modell zu laden kostet hunderte Millisekunden bis Sekunden. Laege der Bau unter dem
        ''' allgemeinen Schloss, wartete solange jeder andere Modellzugriff mit - die Gesichtssuche
        ''' im Hintergrund etwa, die ein ganz anderes Modell will und mit diesem hier nichts zu tun
        ''' hat. Je Datei ein eigenes Schloss loest beides: zwei verschiedene Modelle bauen
        ''' nebeneinander, dieselbe Datei baut weiterhin nur einmal.
        '''
        ''' Das allgemeine Schloss schuetzt nur noch die beiden Listen und wird immer nur kurz
        ''' gehalten. Die Reihenfolge ist ueberall dieselbe: erst das Schloss der Datei, darunter
        ''' das allgemeine - nie umgekehrt.</summary>
        Private Shared Function BuildLockFor(filePath As String) As Object
            SyncLock _lock
                Dim gate As Object = Nothing
                If Not _buildLocks.TryGetValue(filePath, gate) Then
                    gate = New Object()
                    _buildLocks(filePath) = gate
                End If
                Return gate
            End SyncLock
        End Function

        ''' <summary>Die Sitzung zu einem Modell, oder Nothing.
        '''
        ''' Sitzungen bleiben offen und werden geteilt: das Laden kostet je nach Modell hunderte
        ''' Millisekunden, und ein Klick-fuer-Klick neu geladenes Modell waere unbenutzbar. Der
        ''' Besitz bleibt HIER - der Aufrufer darf sie nicht schliessen.
        '''
        ''' Wurde der Schalter fuer die Grafikkarte seit dem Laden umgelegt, wird die alte Sitzung
        ''' AUS DER LISTE GENOMMEN, aber NICHT geschlossen: es kann in diesem Augenblick jemand
        ''' damit rechnen, und eine geschlossene Sitzung unter laufender Rechnung ist kein Fehler,
        ''' sondern ein Absturz. Der Speicher wird frei, sobald niemand mehr auf sie zeigt.
        '''
        ''' Der Vermerk ueber das Rechenwerk (<see cref="LoadedSession"/>) bleibt dabei die einzige
        ''' Wahrheit: verglichen wird immer gegen das, was JETZT gewuenscht ist, und zwar noch
        ''' einmal unter dem Bau-Schloss - waehrend des Wartens kann ein anderer Faden dieselbe
        ''' Sitzung schon gebaut haben.</summary>
        Public Shared Function Session(fileName As String) As InferenceSession
            Return SessionAndDevice(fileName)?.Session
        End Function

        ''' <summary>Eine Sitzung SAMT der Auskunft, auf welchem Rechenwerk GENAU SIE gebaut wurde.
        ''' Leerer <c>Accelerator</c> heisst Prozessor, sonst steht dort der Schluessel der Karte.
        '''
        ''' WOFUER: Wer seine Arbeit am Rechenwerk ausrichtet - die Kachelgroesse am
        ''' Kartenspeicher etwa -, darf nicht zweimal fragen. Zwischen "Sitzung holen" und
        ''' "Rechenwerk nachschlagen" kann der Schalter umgelegt werden oder ein anderer Auftrag
        ''' die Sitzung in der Liste ersetzen; die zweite Antwort gehoerte dann zu einer anderen
        ''' Sitzung als der, mit der gerechnet wird. Genau in dieser Richtung ist es teuer: ein
        ''' Auftrag, der auf der Karte laeuft, bekaeme die grosse Kachel, und der Schutz vor dem
        ''' vollen Kartenspeicher waere weg. Deshalb kommt beides aus EINEM Aufruf.</summary>
        Public Shared Function SessionAndDevice(fileName As String) As SessionHandle
            Dim loaded = LoadSession(fileName)
            If loaded Is Nothing Then Return Nothing
            Return New SessionHandle With {.Session = loaded.Session, .Accelerator = loaded.Accelerator}
        End Function

        ''' <summary>Dasselbe fuer den gerade benutzten Stand eines Modells.</summary>
        Public Shared Function SessionAndDeviceFor(key As String) As SessionHandle
            Dim file = BestFile(key)
            If String.IsNullOrEmpty(file) Then Return Nothing
            Return SessionAndDevice(file)
        End Function

        ''' <summary>Eine Sitzung und ihr Rechenwerk, wie der Aufrufer sie bekommt. Eine Kopie des
        ''' Listeneintrags: was danach in der Liste passiert, aendert diese Antwort nicht mehr.</summary>
        Public NotInheritable Class SessionHandle
            Public Property Session As InferenceSession
            ''' Leer heisst Prozessor, sonst der Schluessel der Karte.
            Public Property Accelerator As String = ""
            ''' Die Kante des Eingangs, fuer die der freie Speicher der Karte geprueft ist
            ''' (<see cref="RunInCardMemory"/>); 0 heisst keine Vorgabe, etwa auf dem Prozessor.
            Public Property TileEdge As Integer
            Public ReadOnly Property OnGpu As Boolean
                Get
                    Return Not String.IsNullOrEmpty(Accelerator)
                End Get
            End Property
        End Class

        ''' <summary>Der Listeneintrag zu einer Modelldatei: bauen, falls noetig, sonst den
        ''' vorhandenen zurueckgeben. Der Ablauf steht bei <see cref="Session"/>, das ist die
        ''' oeffentliche Tuer dazu.</summary>
        Private Shared Function LoadSession(fileName As String) As LoadedSession
            ' Hier wird gerechnet, also hier wird die Laufzeit geladen (und nicht schon beim Fragen).
            If Not EnsureRuntime() Then Return Nothing
            Dim filePath = ModelPath(fileName)
            If String.IsNullOrEmpty(filePath) Then Return Nothing
            ' Die Frage nach der Karte steht bewusst VOR jedem Schloss: sie fuehrt in die
            ' Grafikbeschleunigung, und die fragt von dort aus wieder hier herein.
            Dim onGpu = GpuAccelerationService.ShouldUse AndAlso IsGpuAllowed(fileName) AndAlso
                        Not IsGpuFailedModel(fileName, GpuAccelerationService.ActiveDeviceKey)
            ' Leer heisst Prozessor. Steht dort ein Schluessel, ist es DIESE Karte - und eine
            ' andere Karte ist damit genauso ein Wechsel wie das Abschalten.
            Dim target = If(onGpu, GpuAccelerationService.ActiveDeviceKey, "")
            Dim threads = AppSettingsService.EffectiveModelThreadCount(AppSettingsService.Load().ModelThreadCount)

            ' Der haeufige Fall: die Sitzung steht schon und passt. Dafuer reicht ein kurzer Blick
            ' in die Liste, ohne irgendjemanden aufzuhalten.
            SyncLock _lock
                Dim ready As LoadedSession = Nothing
                If _sessions.TryGetValue(filePath, ready) AndAlso ready.Accelerator = target AndAlso ready.Threads = threads Then
                    Return ready
                End If
            End SyncLock

            SyncLock BuildLockFor(filePath)
                ' NACH DEM WARTEN DAS ZIEL VOLLSTAENDIG NEU BESTIMMEN, mit derselben Rechnung wie
                ' oben. Ein zweiter Aufruf, der hier auf denselben Bau gewartet hat, traegt sein Ziel
                ' von vorhin, und das kann in BEIDE Richtungen veraltet sein: ist das Modell
                ' inzwischen auf der Karte gescheitert oder die Karte selbst, verwarf er sonst die
                ' frische Prozessor-Sitzung und versuchte die Karte erneut; war das Modell beim Start
                ' gesperrt und hat ein anderer Aufruf es inzwischen erfolgreich auf der Karte gebaut
                ' und entsperrt, verwarf er sonst DIESE Sitzung und baute eine auf dem Prozessor.
                '
                ' ShouldUse und ActiveDeviceKey nehmen das Schloss der Grafikbeschleunigung. Hier ist
                ' das gefahrlos: gehalten wird nur das Bauschloss DIESER Datei, nicht _lock, und von
                ' der Grafikbeschleunigung fuehrt kein Weg zurueck in ein Bauschloss. Die Verklemmung
                ' aus FALLEN_UND_ENTSCHEIDUNGEN hing an _lock.
                onGpu = GpuAccelerationService.ShouldUse AndAlso IsGpuAllowed(fileName) AndAlso
                        Not IsGpuFailedModel(fileName, GpuAccelerationService.ActiveDeviceKey)
                target = If(onGpu, GpuAccelerationService.ActiveDeviceKey, "")
                threads = AppSettingsService.EffectiveModelThreadCount(AppSettingsService.Load().ModelThreadCount)
                SyncLock _lock
                    Dim existing As LoadedSession = Nothing
                    If _sessions.TryGetValue(filePath, existing) Then
                        If existing.Accelerator = target AndAlso existing.Threads = threads Then Return existing
                        _sessions.Remove(filePath)
                    End If
                End SyncLock

                Dim builtWith = ""
                Dim created As InferenceSession = Nothing
                If onGpu Then
                    ' AUSSERHALB des Try: auch der Fehlerzweig muss wissen, auf welcher Karte es
                    ' scheiterte, sonst landete das Ergebnis bei der inzwischen gewaehlten.
                    Dim appliedTo As String = ""
                    Dim attemptedOn As String = ""
                    ' Haengt das Anlegen auf der Karte, gehoeren die Optionen dem haengenden Faden
                    ' und werden hier nicht freigegeben (GpuAccelerationService.CreateSessionWithin).
                    Dim options As SessionOptions = Nothing
                    Dim abandoned = False
                    Dim memoryErrors = GpuMemoryBudget.MemoryErrors
                    ' Angemeldet ueber Optionen, Anhaengen und Aufbau: alles davon laedt nativ.
                    Dim work = GpuShutdownService.TryEnter()
                    Try
                        If work Is Nothing Then Throw GpuShutdownService.ClosingError()
                        options = BuildOptions(threads, fileName)
                        ' Vermerkt wird die Karte, die WIRKLICH angehaengt wurde, nicht das
                        ' vorhin gelesene Ziel: dazwischen kann eine andere gewaehlt worden
                        ' sein. Stuende hier das alte Ziel, liefe die Sitzung auf Karte B und
                        ' waere als A eingetragen - und wer daran seine Kachelgroesse bemisst,
                        ' bekaeme die grosse Kachel auf der kleinen Karte.
                        If GpuAccelerationService.TryApply(options, appliedTo, attemptedOn) Then
                            If IsBlockedOn(fileName, appliedTo) Then
                                ' Angehaengt, aber an einer (umgewaehlten) Karte, auf der sie
                                ' selbst oder dieses Modell gesperrt ist: Prozessor. Das ist KEIN
                                ' neuer Fehler der Karte und wird nicht gemerkt; sonst sperrte ein
                                ' gesperrtes Modell die ganze Karte.
                                appliedTo = ""
                            Else
                                ' Die Laufmarke um den Aufbau: stirbt der Prozess im Treiber, sperrt
                                ' sie beim naechsten Start dieses Modell auf dieser Karte.
                                Using GpuModelBlockService.EnterRun(fileName, appliedTo)
                                    created = GpuAccelerationService.CreateSessionWithin(filePath, options, appliedTo, abandoned)
                                End Using
                                GpuModelBlockService.RegisterSession(created, fileName, appliedTo)
                                builtWith = appliedTo
                                GpuAccelerationService.NoteSuccess(appliedTo)
                            End If
                        ElseIf attemptedOn.Length > 0 Then
                            ' Das Anhaengen selbst ist gescheitert, etwa nach einem Treiberwechsel.
                            ' Gemerkt, sonst stuende in den Einstellungen weiter "laeuft", und
                            ' jeder folgende Aufbau versuchte die Karte erneut.
                            GpuAccelerationService.NoteFailure(attemptedOn, "")
                        End If
                    Catch ex As Exception When GpuShutdownService.IsShuttingDown
                        ' Der Prozess endet: weder ein Fehler der Karte noch des Modells, und der
                        ' Aufbau auf dem Prozessor darunter lehnt aus demselben Grund ab.
                        created = Nothing
                    Catch ex As TimeoutException When abandoned
                        ' Die Karte kam nicht zurueck. Das ist ein Fehler der KARTE, und den hat
                        ' CreateSessionWithin schon gemerkt; das Modell bleibt ungesperrt. Gleich
                        ' darunter laeuft derselbe Weg ueber den Prozessor.
                        DiagnosticLogService.LogAlways("KiModell",
                            $"nicht auf der Grafikkarte, keine Antwort: {Path.GetFileName(filePath)}")
                        created = Nothing
                    Catch ex As Exception
                        ' Die Karte hat DIESES Modell nicht genommen. Das kostet Zeit, aber keine
                        ' Funktion: gleich darunter laeuft derselbe Weg ueber den Prozessor.
                        '
                        ' Ein Fehler des MODELLS, nicht der Karte: angehaengt war sie (sonst kaeme
                        ' der Zweig oben). Das kann belegter Grafikspeicher sein, waehrend kleinere
                        ' Modelle dort weiter laufen; die Karte zu sperren hiesse, alle Modelle bis
                        ' zur naechsten Probe auf den Prozessor zu schicken. Gesperrt wird deshalb
                        ' nur dieses Modell auf dieser Karte, und nur bis zum Programmende, damit es
                        ' nicht bei jeder Nutzung neu baut und die Karte wieder versucht.
                        ' Fehlte sicher nur Speicher, vergeht der Vermerk, sobald wieder genug frei ist.
                        If appliedTo.Length > 0 Then
                            If GpuMemoryBudget.RanShort(appliedTo, memoryErrors) Then
                                GpuMemoryBudget.NoteShort(fileName, appliedTo, GpuMemoryBudget.SingleSize, 0)
                            Else
                                NoteGpuFailedModel(fileName, appliedTo)
                            End If
                        End If
                        DiagnosticLogService.LogAlways("KiModell",
                            $"nicht auf der Grafikkarte: {Path.GetFileName(filePath)} - {ex.Message}")
                        created = Nothing
                    Finally
                        If Not abandoned Then options?.Dispose()
                        work?.Dispose()
                    End Try
                End If
                Try
                    If created Is Nothing Then
                        created = BuildProcessorSession(filePath, fileName, threads)
                        builtWith = ""
                    End If
                    Dim entry = New LoadedSession With {.Session = created, .Accelerator = builtWith, .Threads = threads}
                    ' Veroeffentlichen und Entsperren in EINEM Schritt unter _lock. Die Probe prueft und
                    ' sperrt unter demselben Schloss (NoteGpuFailedModelUnlessRunning): sie sieht die
                    ' Sitzung also entweder schon und sperrt nicht, oder sie sperrt vorher und die
                    ' Sperre wird hier aufgehoben. Getrennt gab es eine Reihenfolge, in der die Probe
                    ' nach dem Entsperren noch sperrte und die laufende Sitzung danach verworfen wurde.
                    SyncLock _lock
                        _sessions(filePath) = entry
                        If builtWith.Length > 0 Then ClearGpuFailedModel(fileName, builtWith)
                    End SyncLock
                    Return entry
                Catch ex As Exception
                    DiagnosticLogService.LogAlways("KiModell", $"laedt nicht: {Path.GetFileName(filePath)} - {ex.Message}")
                    Return Nothing
                End Try
            End SyncLock
        End Function

        ''' <summary>Auf welchem Rechenwerk die Sitzung dieser Datei GERADE steht, allein zum
        ''' Anzeigen und Pruefen. Leer heisst Prozessor oder nicht geladen.
        '''
        ''' NICHT fuer Entscheidungen innerhalb eines Auftrags benutzen: die Antwort gehoert zum
        ''' Listenstand von JETZT, und der kann sich zwischen zwei Aufrufen aendern. Wer rechnet,
        ''' nimmt <see cref="SessionAndDevice"/> und bekommt beides in einem Stueck.</summary>
        Public Shared Function AcceleratorOf(fileName As String) As String
            Dim filePath = ModelPath(fileName)
            If String.IsNullOrEmpty(filePath) Then Return ""
            SyncLock _lock
                Dim loaded As LoadedSession = Nothing
                If Not _sessions.TryGetValue(filePath, loaded) Then Return ""
                Return loaded.Accelerator
            End SyncLock
        End Function

        ''' <summary>Dasselbe fuer den gerade benutzten Stand eines Modells.</summary>
        Public Shared Function AcceleratorOfFor(key As String) As String
            Dim file = BestFile(key)
            If String.IsNullOrEmpty(file) Then Return ""
            Return AcceleratorOf(file)
        End Function

        ''' <summary>Eine Sitzung aus der Liste nehmen, OHNE sie zu schliessen: ihr Lauf haengt noch im
        ''' Treiber (<see cref="GpuModelRunService"/>), und Schliessen wuerde mit ihm haengen oder
        ''' abstuerzen.</summary>
        Friend Shared Sub ForgetSession(session As InferenceSession)
            If session Is Nothing Then Return
            SyncLock _lock
                For Each filePath In _sessions.Where(Function(kv) kv.Value.Session Is session).Select(Function(kv) kv.Key).ToList()
                    _sessions.Remove(filePath)
                Next
            End SyncLock
        End Sub

        ''' <summary>Alle Sitzungen dieser Karte aus der Liste nehmen, OHNE sie zu schliessen: eine, mit der
        ''' gerade gerechnet wird, bleibt so heil. Frei wird ihr Speicher erst mit der Bereinigung
        ''' (<see cref="GpuMemoryBudget"/>).</summary>
        Friend Shared Sub DropSessionsOn(deviceKey As String)
            SyncLock _lock
                For Each filePath In _sessions.Where(Function(kv) String.Equals(kv.Value.Accelerator, deviceKey, StringComparison.Ordinal)).
                                               Select(Function(kv) kv.Key).ToList()
                    _sessions.Remove(filePath)
                Next
            End SyncLock
        End Sub

        ''' <summary>Alle Sitzungen schliessen. Fuer den Prueftstand und das Beenden.</summary>
        ''' <remarks>Die Bau-Schloesser bleiben ABSICHTLICH stehen. Sie wegzuwerfen, waehrend ein
        ''' anderer Faden eines davon haelt, ergaebe zwei Schloesser fuer dieselbe Datei - und dann
        ''' bauen zwei Faeden dasselbe Modell gleichzeitig. Es sind hoechstens so viele Objekte wie
        ''' Modelldateien.</remarks>
        Public Shared Sub ReleaseAll()
            SyncLock _lock
                For Each s In _sessions.Values
                    Try
                        s.Session.Dispose()
                    Catch
                    End Try
                Next
                _sessions.Clear()
            End SyncLock
        End Sub

        ''' <summary>Ein Bild als Tensor in der Form [1, 3, h, w], Kanaele getrennt, Werte 0..1 und
        ''' danach normiert. So erwarten es die allermeisten Bildmodelle.
        '''
        ''' <paramref name="average"/> und <paramref name="spread"/> je Kanal in RGB-Reihenfolge.
        ''' Ohne Normierung 0 und 1 uebergeben.</summary>
        Public Shared Function AlsTensor(image As SkiaSharp.SKBitmap,
                                         average As Single(), spread As Single()) As DenseTensor(Of Single)
            If image Is Nothing Then Return Nothing
            Dim w = image.Width, h = image.Height
            If w <= 0 OrElse h <= 0 Then Return Nothing
            Dim m = If(average IsNot Nothing AndAlso average.Length = 3, average, New Single() {0.0F, 0.0F, 0.0F})
            Dim s = If(spread IsNot Nothing AndAlso spread.Length = 3, spread, New Single() {1.0F, 1.0F, 1.0F})

            Dim tensor = New DenseTensor(Of Single)(New Integer() {1, 3, h, w})
            Dim target = tensor.Buffer.Span
            Dim layer = w * h
            For y = 0 To h - 1
                For x = 0 To w - 1
                    Dim p = image.GetPixel(x, y)
                    Dim i = y * w + x
                    target(i) = (p.Red / 255.0F - m(0)) / s(0)
                    target(layer + i) = (p.Green / 255.0F - m(1)) / s(1)
                    target(layer * 2 + i) = (p.Blue / 255.0F - m(2)) / s(2)
                Next
            Next
            Return tensor
        End Function

    End Class

End Namespace
