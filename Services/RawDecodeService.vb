Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Echte RAW-Entwicklung über libraw (Demosaicing der Sensordaten), statt nur die eingebettete
    ''' JPEG-Vorschau zu lesen. Bewusst dynamisch geladen statt über NuGet gebunden - die Bindings
    ''' liefern keine Binaries für macOS/ARM64 und die Linux-Binary ist an Ubuntus glibc gebunden.
    '''
    ''' Reihenfolge: ERST die mitgelieferte neben der Anwendung (jedes Paket ausser dem Flatpak
    ''' bringt denselben Snapshot mit), DANN die des Systems als Rueckfall. Der Flatpak baut den
    ''' Snapshot als eigenes Modul und findet ihn ueber den Suchpfad (BundledLibraryOrder).
    '''
    ''' Fehlt beides, meldet IsAvailable False und ALLES läuft wie bisher über RawPreviewService
    ''' (eingebettete Vorschau) - kein Absturz, keine Verhaltensänderung.
    '''
    ''' Geladen wird über NativeLibrary.Load + Delegates statt DllImport: der DllImport-Resolver
    ''' der Assembly ist bereits durch MpvInterop belegt (nur EINER erlaubt), und so bleibt die
    ''' Verfügbarkeit sauber prüfbar.
    '''
    ''' ENTWICKELT WIRD IN 16 BIT LINEAR (DecodeOutputBits), mit Kamera-Weißabgleich (cam_mul als
    ''' user_mul - libraw hat keinen C-API-Setter für use_camera_wb), sRGB-Primärfarben, ohne
    ''' LibRaws automatische Aufhellung und mit neutraler Gammakurve. Die Tonabbildung macht
    ''' Convert16 selbst: Belichtungsrampe, ACR3-Tonkurve und die Quantisierung auf 8 Bit mit
    ''' geordnetem Dither. LibRaws Auto-Aufhellung ist ein Histogramm-Stretch und fällt gemessen
    ''' motivabhängig in BEIDE Richtungen falsch aus, deshalb ersetzt eine feste Wiedergabe sie.
    ''' Objektiv-Messwerte (Farbquerfehler, Vignettierung) rechnet Convert16 mit, solange die
    ''' Werte noch linear sind; die Verzeichnung ist eine eigene Stufe dahinter.
    '''
    ''' Auf 8 Bit fällt der Decode nur in zwei Fällen zurück: eine exotische libraw ohne die
    ''' Schalter für Gamma und Auto-Aufhellung (dann kämen gamma-kodierte Daten, zu denen die
    ''' Tabellen nicht passen), und eine DNG-Hülle um ein bereits fertig gerendertes RGB-Bild
    ''' (siehe IsFinishedRgb - dort läge sonst eine zweite Tonkurve über der ersten).
    '''
    ''' MRU-1-Cache: der Editor ruft DecodeOriented beim Öffnen mehrfach (Arbeitsbild,
    ''' Vergleichsquelle, Export), das Demosaic eines 45-MP-RAW kostet aber Sekunden. Der letzte
    ''' dekodierte Stand (Pfad + Änderungszeit) bleibt deshalb im Speicher (~180 MB) und wird als
    ''' Kopie herausgegeben; beim nächsten anderen Pfad wird er ersetzt.
    ''' </summary>
    Partial Public NotInheritable Class RawDecodeService

        Private Sub New()
        End Sub

        ' ── Native Bindung ───────────────────────────────────────────────────────

        Private Delegate Function InitFn(flags As UInteger) As IntPtr
        Private Delegate Function OpenFileFn(handle As IntPtr, path As IntPtr) As Integer
        Private Delegate Function OpenBufferFn(handle As IntPtr, buffer As IntPtr, size As UIntPtr) As Integer
        Private Delegate Function IntFn(handle As IntPtr) As Integer
        Private Delegate Function IndexedIntFn(handle As IntPtr, index As Integer) As Integer
        Private Delegate Sub SetIntFn(handle As IntPtr, value As Integer)
        Private Delegate Function GetCamMulFn(handle As IntPtr, index As Integer) As Single
        ''' <summary>libraw_get_rgb_cam: Zeile und Spalte der Matrix Kameraraum -> Ausgabefarbraum.
        ''' Eigener Delegat, weil er ZWEI Indizes nimmt; pre_mul hat dieselbe Signatur wie cam_mul
        ''' und benutzt deshalb <see cref="GetCamMulFn"/> mit.</summary>
        Private Delegate Function GetRgbCamFn(handle As IntPtr, row As Integer, column As Integer) As Single
        ''' <summary>libraw_get_iparams/libraw_get_imgother: Zeiger auf eine Struktur INNERHALB des
        ''' libraw-Handles. Sie gehoert der Bibliothek, wird nicht freigegeben und ist nur so lange
        ''' gueltig, wie das Handle offen ist.</summary>
        Private Delegate Function GetStructFn(handle As IntPtr) As IntPtr
        Private Delegate Sub SetUserMulFn(handle As IntPtr, index As Integer, value As Single)
        Private Delegate Sub SetGammaFn(handle As IntPtr, index As Integer, value As Single)   ' libraw_set_gamma nimmt FLOAT, nicht double
        ''' <summary>libraw_set_adjust_maximum_thr. Nimmt wie set_gamma ein FLOAT - als Double
        ''' deklariert kaeme Unsinn an, und zwar lautlos.</summary>
        Private Delegate Sub SetFloatFn(handle As IntPtr, value As Single)
        Private Delegate Function MakeMemImageFn(handle As IntPtr, ByRef errc As Integer) As IntPtr
        Private Delegate Sub PtrFn(handle As IntPtr)
        ''' <summary>libraw_cameraList und libraw_cameraCount: die Liste der Modelle, die DIESE
        ''' Fassung der Bibliothek kennt. Beide OHNE Handle - die Liste haengt an der Bibliothek,
        ''' nicht an einer Datei. cameraList gibt einen Zeiger auf ein Feld von Zeigern auf
        ''' nullterminierte Namen zurueck; es gehoert der Bibliothek und wird nicht freigegeben.</summary>
        Private Delegate Function CameraListFn() As IntPtr
        Private Delegate Function CameraCountFn() As Integer

        Private Shared ReadOnly _initLock As New Object()

        ''' <summary>Serialisiert die nativen Aufrufe, wenn nur die NICHT-reentrante libraw da ist.
        ''' Mit der _r-Variante bleibt der Sperrbereich ungenutzt und die Threads laufen parallel.</summary>
        Private Shared ReadOnly _nativeLock As New Object()
        Private Shared _loadedLibrary As String

        ''' <summary>Welche libraw-Variante geladen wurde - für die Diagnose und für Feldberichte,
        ''' damit ein gemeldeter Absturz der Variante zugeordnet werden kann.</summary>
        Friend Shared ReadOnly Property LoadedLibraryName As String
            Get
                EnsureLoaded()
                Return If(_loadedLibrary, "")
            End Get
        End Property

        Friend Shared ReadOnly Property IsReentrant As Boolean
            Get
                EnsureLoaded()
                Return _reentrant
            End Get
        End Property
        Private Shared _initialized As Boolean
        Private Shared _library As IntPtr

        ' Die Einstiege der C-API (_init, _openFile, _unpack ...) sind Eigenschaften, die die
        ' Bindung der geladenen Bibliothek liefern: siehe RawDecodeServiceBinding.vb.

        ' ── Datenfehler beim Entpacken ───────────────────────────────────────────
        ' LibRaw meldet beschaedigte Rohdaten nicht ueber den Rueckgabewert von unpack, sondern ueber
        ' einen Rueckruf ("data corrupted at ..." auf stderr ist nur dessen Vorgabe). Ohne eigenen
        ' Rueckruf kam ein solches Bild als entwickelt heraus: bei den kleinen NEF im Format High
        ' Efficiency der Z50II und Z5II, die LibRaw 0.22 nicht kennt und trotzdem dekodiert, oben
        ' Farbrauschen und darunter Gruen.
        '
        ' DER RUECKRUF ALLEIN REICHT NICHT. Gemessen ueber den ganzen Bestand (1673 RAW-Dateien):
        ' er kam bei zehn Dateien, und nur die vier NEF waren Salat. Zwei Panasonic FZ35 (Fehler am
        ' Dateiende) und vier Samsung-DNG (Fehler in einer Kachel) entwickeln einwandfrei. Was sie
        ' trennt, ist der Dekoder: nikon_load_raw ist ein Huffman-Dekoder, der nach einem Fehler nie
        ' wieder Tritt fasst, alles danach ist Salat. Als gescheitert gilt deshalb nur "Datenfehler
        ' UND nikon_load_raw"; bei jedem anderen Dekoder bleibt das entwickelte Bild, und der Fehler
        ' steht im Protokoll. Gepruefte Bildmerkmale (gleiche oder flache Zeilen) trennten nicht:
        ' zwei der vier NEF haben unten Rauschen statt einer Flaeche, eine gesunde Samsung viele
        ' flache Zeilen.

        ' Der Versatz ist INT64 (libraw_types.h: "data_callback(void *data, const char *file,
        ' const INT64 offset)"), nachgesehen in den Kopfdateien von 0.22.2; die geladenen Fassungen
        ' ab Soname 22 haben dieselbe Signatur. Nur Fassungen vor 0.20 hatten hier int; auf 64-Bit-
        ' Plattformen liegt das Argument ohnehin in einem vollen Register.
        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Sub DataErrorCallback(data As IntPtr, file As IntPtr, offset As Long)
        Private Delegate Sub SetDataErrorHandlerFn(handle As IntPtr, callback As IntPtr, data As IntPtr)

        ''' <summary>libraw_decoder_info_t: Name des Dekoders (gehoert der Bibliothek) und Merkmale.</summary>
        <StructLayout(LayoutKind.Sequential)>
        Private Structure DecoderInfo
            Public Name As IntPtr
            Public Flags As UInteger
        End Structure
        Private Delegate Function GetDecoderInfoFn(handle As IntPtr, ByRef info As DecoderInfo) As Integer

        ''' Die Dekoder, bei denen ein gemeldeter Datenfehler das ganze Bild unbrauchbar macht. Nur
        ''' aufgenommen, was gemessen ist; siehe den Block oben.
        Private Shared ReadOnly DecodersFatalOnDataError As String() = {"nikon_load_raw"}

        ''' Der Delegat MUSS in einem statischen Feld leben: nur ein Funktionszeiger geht an LibRaw,
        ''' und raeumte die Speicherbereinigung den Delegaten weg, spraenge der naechste Aufruf ins Leere.
        Private Shared ReadOnly _dataErrorCallback As DataErrorCallback = AddressOf OnLibRawDataError
        Private Shared _dataErrorCallbackPointer As IntPtr
        ''' Die Handles, fuer die LibRaw waehrend des laufenden unpack einen Datenfehler gemeldet hat.
        ''' Als data-Zeiger geht das Handle selbst an LibRaw; so braucht es keine eigene Zuordnung, und
        ''' parallel laufende Decodes mit der reentranten Bibliothek bleiben getrennt.
        Private Shared ReadOnly _handlesWithDataError As New Concurrent.ConcurrentDictionary(Of IntPtr, Byte)()

        ''' <summary>Laeuft IM nativen unpack. Darf nichts werfen.</summary>
        Private Shared Sub OnLibRawDataError(data As IntPtr, file As IntPtr, offset As Long)
            Try
                _handlesWithDataError(data) = 0
            Catch
            End Try
        End Sub

        ' ── Abbruch mitten im Lauf ──────────────────────────────────────────────
        '
        ' LibRaw ruft zwischen seinen Stufen einen Fortschrittsrueckruf (libraw_types.h:
        ' "int (*progress_callback)(void *data, enum LibRaw_progress stage, int iteration,
        ' int expected)"); eine Rueckgabe ungleich null bricht ab, und die laufende Funktion meldet
        ' LIBRAW_CANCELLED_BY_CALLBACK. Gemessen mit libraw_r 0.22 an einer 50-MP-ARW: Rueckrufe
        ' beim Lesen der Rohdaten (Anfang und Ende), bei Farbskalierung, Vorinterpolation,
        ' Interpolation und Umrechnung nach RGB; die laengste Strecke ohne Rueckruf ist die
        ' Interpolation mit rund 170 ms. Ein Abbruch nach 200 ms kam 20 ms spaeter zurueck, statt den
        ' Lauf bis 560 ms zu Ende zu rechnen.
        '
        ' WER abbrechen darf, sagt der Aufrufer ueber RunWhileWanted fuer seinen Faden. Ohne diese
        ' Klammer bricht ein Lauf nur beim Prozessende ab (RawDecodeServiceShutdown.vb): Editor,
        ' Kacheln und Export rechnen sonst immer zu Ende. Gesetzt ist der Rueckruf an jedem Handle
        ' (InitHandle), ohne Abbruchwunsch liefert er 0.

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Function ProgressCallback(data As IntPtr, stage As Integer, iteration As Integer, expected As Integer) As Integer
        Private Delegate Sub SetProgressHandlerFn(handle As IntPtr, callback As IntPtr, data As IntPtr)

        ''' <summary>LIBRAW_CANCELLED_BY_CALLBACK aus libraw_const.h.</summary>
        Private Const LibRawCancelledByCallback As Integer = -100010

        ''' Wie beim Datenfehler: der Delegat lebt in einem statischen Feld, sonst raeumte ihn die
        ''' Speicherbereinigung weg, waehrend LibRaw noch seinen Zeiger haelt.
        Private Shared ReadOnly _progressCallback As ProgressCallback = AddressOf OnLibRawProgress
        Private Shared _progressCallbackPointer As IntPtr
        ''' Je laufendem Handle die Frage, ob sein Ergebnis noch gebraucht wird, samt dem Faden, der
        ''' sie stellt (RawDecodeServiceComputeThread.vb). Das Handle geht als data-Zeiger an LibRaw,
        ''' wie beim Datenfehler.
        Private Shared ReadOnly _abortStateByHandle As New Concurrent.ConcurrentDictionary(Of IntPtr, AbortState)()

        <ThreadStatic> Private Shared _stillWanted As Func(Of Boolean)

        ''' <summary>Fuehrt <paramref name="work"/> aus und bricht jeden LibRaw-Lauf darin ab,
        ''' sobald <paramref name="stillWanted"/> False liefert. Das Ergebnis ist dann Nothing wie
        ''' bei einem gescheiterten Decode; der Aufrufer verwirft es ohnehin, weil er die Frage
        ''' selbst stellt. Gilt fuer den aufrufenden Faden, der Decode laeuft unter DecodeGate
        ''' auf demselben.</summary>
        Public Shared Function RunWhileWanted(Of T)(stillWanted As Func(Of Boolean), work As Func(Of T)) As T
            Dim previous = _stillWanted
            _stillWanted = stillWanted
            Try
                Return work()
            Finally
                _stillWanted = previous
            End Try
        End Function

        ''' <summary>True, wenn der laufende Faden in einer <see cref="RunWhileWanted"/>-Klammer
        ''' steht, deren Ergebnis niemand mehr braucht. Damit ueberspringen die Rueckfaelle hinter
        ''' einem abgebrochenen Decode (die eingebettete Vorschau) ihre Arbeit.</summary>
        Friend Shared Function IsAbandoned() As Boolean
            Dim check = _stillWanted
            If check Is Nothing Then Return False
            Try
                Return Not check()
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Dieselbe Frage fuer die Rechenfaeden einer Schleife: die Klammer gehoert dem
        ''' aufrufenden Faden, er holt die Frage (<see cref="_stillWanted"/>) vor der Schleife. Ohne
        ''' Klammer (Nothing) wird immer zu Ende gerechnet.</summary>
        Private Shared Function StillNeeded(check As Func(Of Boolean)) As Boolean
            If check Is Nothing Then Return True
            Try
                Return check()
            Catch
                Return True
            End Try
        End Function

        ''' <summary>Laeuft IM nativen Aufruf, meist auf dem festen Rechenfaden
        ''' (RawDecodeServiceComputeThread.vb). Darf nichts werfen; im Zweifel weiterrechnen.</summary>
        Private Shared Function OnLibRawProgress(data As IntPtr, stage As Integer, iteration As Integer, expected As Integer) As Integer
            Try
                ' Beim Prozessende bricht jeder Lauf ab (RawDecodeServiceShutdown.vb).
                If Threading.Volatile.Read(_shuttingDown) Then Return 1
                Dim state As AbortState = Nothing
                If _abortStateByHandle.TryGetValue(data, state) Then
                    ' Die Frage stellt nur ihr eigener Faden. Laeuft der Aufruf auf dem festen
                    ' Rechenfaden, hat der wartende Aufrufer die Antwort schon am Handle vermerkt;
                    ' laeuft er auf dem Aufrufer selbst, fragt der hier wie bisher.
                    If state.IsAbandoned Then Return 1
                    If state.Owner Is Threading.Thread.CurrentThread AndAlso Not state.Ask() Then Return 1
                End If
            Catch
            End Try
            Return 0
        End Function

        ''' <summary>Setzt den Rueckruf fuer <paramref name="handle"/>, wenn der Faden in einer
        ''' <see cref="RunWhileWanted"/>-Klammer steht. True, wenn er gesetzt ist; dann gehoert ein
        ''' <see cref="EndAbortable"/> in den Finally-Block.</summary>
        Private Shared Function BeginAbortable(handle As IntPtr) As Boolean
            Dim check = _stillWanted
            If check Is Nothing OrElse _setProgressHandler Is Nothing OrElse _progressCallbackPointer = IntPtr.Zero Then Return False
            _abortStateByHandle(handle) = New AbortState(check, Threading.Thread.CurrentThread)
            _setProgressHandler.Invoke(handle, _progressCallbackPointer, handle)
            Return True
        End Function

        Private Shared Sub EndAbortable(handle As IntPtr)
            Dim ignored As AbortState = Nothing
            _abortStateByHandle.TryRemove(handle, ignored)
        End Sub

        ''' <summary>Schreibt einen Abbruch ins Protokoll und reicht die Rueckgabe durch.</summary>
        Private Shared Function NoteIfCancelled(result As Integer, path As String, stage As String) As Integer
            If result = LibRawCancelledByCallback Then
                DiagnosticLogService.LogAlways("RawDecodeService.Cancelled",
                    $"abgebrochen beim {stage}, Ergebnis nicht mehr gebraucht: {IO.Path.GetFileName(path)}")
            End If
            Return result
        End Function

        ''' <summary>unpack mit Datenfehler-Pruefung. Liefert LibRaws Rueckgabe, oder -100
        ''' (LIBRAW_DATA_ERROR), wenn LibRaw zwar 0 meldet, waehrend des Entpackens aber beschaedigte
        ''' Daten gefunden hat UND der Dekoder einer ist, bei dem das das ganze Bild zerstoert. Ohne
        ''' die beiden Exporte (aeltere Bibliothek) wie bisher nur unpack.</summary>
        Private Shared Function UnpackChecked(handle As IntPtr, path As String) As Integer
            If _setDataErrorHandler Is Nothing OrElse _getDecoderInfo Is Nothing OrElse
               _dataErrorCallbackPointer = IntPtr.Zero Then Return NativeUnpack(handle)
            Dim ignored As Byte
            _handlesWithDataError.TryRemove(handle, ignored)
            _setDataErrorHandler.Invoke(handle, _dataErrorCallbackPointer, handle)
            Dim result = NativeUnpack(handle)
            If Not _handlesWithDataError.TryRemove(handle, ignored) Then Return result

            Dim decoder = ""
            Try
                Dim info As DecoderInfo
                If _getDecoderInfo(handle, info) = 0 AndAlso info.Name <> IntPtr.Zero Then
                    decoder = If(Marshal.PtrToStringAnsi(info.Name), "")
                End If
            Catch
            End Try
            Dim fatal = DecodersFatalOnDataError.Any(Function(d) decoder.StartsWith(d, StringComparison.Ordinal))
            DiagnosticLogService.LogAlways("RawDecodeService.DataError",
                $"LibRaw meldet beschaedigte Rohdaten (Dekoder {decoder}): {IO.Path.GetFileName(path)}; " &
                If(fatal, "es gilt die eingebettete Vorschau", "das entwickelte Bild bleibt"))
            If fatal Then Return If(result = 0, -100, result)
            Return result
        End Function

        ''' <summary>True, wenn das System-libraw geladen werden konnte (Ergebnis wird gecacht).
        ''' Allgemein gemeint (Seite Technik, Hinweise auf eine fehlende LibRaw). Wo es um eine
        ''' bestimmte Datei geht, fragt der Aufrufer <see cref="CanDevelop"/>: lineares Licht braucht
        ''' LibRaw nicht.</summary>
        Public Shared ReadOnly Property IsAvailable As Boolean
            Get
                EnsureLoaded()
                Return _library <> IntPtr.Zero AndAlso Not LibRawHiddenForTest
            End Get
        End Property

        ''' <summary>Nur fuer den Pruefstand: LibRaw gilt als nicht geladen, und jeder Einstieg der
        ''' C-API liefert Nothing (<see cref="ActiveBinding"/>). Ein Aufruf in LibRaw wuerfe dann,
        ''' statt still zu gelingen; so belegt eine Pruefung, dass ein Weg ohne LibRaw auskommt.</summary>
        Friend Shared LibRawHiddenForTest As Boolean = False

        ''' <summary>Wie sich eine fehlende LibRaw auf DIESEM System nachruesten laesst, als fertiger
        ''' Satz fuer die Oberflaeche.
        '''
        ''' Der Text steht hier und nicht in der Oberflaeche, weil direkt darunter festgelegt ist, WO
        ''' gesucht wird. Liefe beides auseinander, naennte der Hinweis einen Ort, an dem gar nicht
        ''' nachgesehen wird - und der Nutzer legt die Datei genau dorthin.
        '''
        ''' Anlass ist ein Feldbericht von einem Mac: die macOS-Pakete bringen keine LibRaw mit, die
        ''' Anwendung fiel wortlos auf die eingebettete Vorschau zurueck, und der Nutzer sah im Editor
        ''' ein winziges Bild, ohne dass ihm irgendetwas sagte, woran es liegt.</summary>
        Public Shared Function MissingLibraryHint() As String
            ' Der erste Ladeversuch wird absichtlich fuer die ganze Sitzung gecacht. Nach einer
            ' Installation kann FerrumPix die neue Bibliothek deshalb erst nach einem Neustart
            ' verwenden; der Hinweis muss das unmittelbar sagen, statt einen wirkungslosen
            ' erneuten Bildwechsel nahezulegen.
            Dim restartHint = " " & LocalizationService.T("Wirkt nach einem Neustart.")
            If OperatingSystem.IsMacOS() Then
                ' Homebrew ist auf dem Mac der uebliche Weg, und EnsureLoaded sucht genau in dessen
                ' beiden Verzeichnissen zusaetzlich mit vollem Pfad nach.
                Return LocalizationService.T("Einmalig installieren mit: brew install libraw") & restartHint
            End If
            If OperatingSystem.IsWindows() Then
                ' Windows-Pakete liefern die Datei mit. Fehlt sie, ist das Paket unvollstaendig oder
                ' es wurde nur die Programmdatei herauskopiert.
                Return LocalizationService.T("Die mitgelieferte Datei libraw.dll fehlt neben der Anwendung.") & restartHint
            End If
            Return LocalizationService.T("Das Paket libraw der Distribution installieren.") & restartHint
        End Function

        ''' <summary>Dieselben Namen in den beiden Homebrew-Verzeichnissen, mit vollem Pfad.
        ''' Ausserhalb von macOS leer - dort gibt es Homebrew nicht, und der Suchpfad des Systems
        ''' findet die Bibliothek ohnehin.</summary>
        Private Shared Iterator Function HomebrewCandidates(namen As String()) As IEnumerable(Of String)
            If Not OperatingSystem.IsMacOS() Then Return
            For Each prefix In {"/opt/homebrew/lib", "/usr/local/lib"}
                For Each name In namen
                    Yield Path.Combine(prefix, name)
                Next
            Next
        End Function

        ''' <summary>Die Pfade, unter denen eine mitgelieferte LibRaw liegen kann: direkt neben der
        ''' Anwendung oder unter runtimes/&lt;rid&gt;/native, wohin FerrumBuild/FerrumPix/package.sh sie kopiert.</summary>
        Private Shared Iterator Function BundledCandidates(namen As String()) As IEnumerable(Of String)
            Dim baseDir = AppContext.BaseDirectory

            Dim archSuffix = If(RuntimeInformation.ProcessArchitecture = Architecture.Arm64, "arm64", "x64")
            Dim rid As String = ""
            If OperatingSystem.IsWindows() Then
                rid = $"win-{archSuffix}"
            ElseIf OperatingSystem.IsLinux() Then
                rid = $"linux-{archSuffix}"
            ElseIf OperatingSystem.IsMacOS() Then
                rid = $"osx-{archSuffix}"
            End If

            For Each name In namen
                Yield Path.Combine(baseDir, name)
                If rid.Length > 0 Then Yield Path.Combine(baseDir, "runtimes", rid, "native", name)
            Next
        End Function

        Private Shared Sub EnsureLoaded()
            SyncLock _initLock
                If _initialized Then Return
                _initialized = True

                Dim candidates As String()
                If OperatingSystem.IsWindows() Then
                    candidates = {"libraw.dll", "raw.dll", "libraw-23.dll"}
                ElseIf OperatingSystem.IsMacOS() Then
                    ' Sonamen wie unter Linux (27 = Snapshot 202611, 25 = LibRaw 0.22, 23 = 0.21); der
                    ' nackte Name existiert nur mit Entwicklungspaket. Die 25 fehlte hier, waehrend
                    ' die Linux-Liste sie laengst fuehrt.
                    candidates = {"libraw.dylib", "libraw.27.dylib", "libraw.26.dylib", "libraw.25.dylib", "libraw.24.dylib",
                                  "libraw.23.dylib", "libraw.22.dylib"}
                Else
                    ' Sonamen der verbreiteten Versionen (27 = Snapshot 202611, wie ihn das Flatpak
                    ' mitbringt, 25 = LibRaw 0.22, 23 = 0.21); das nackte libraw.so existiert nur
                    ' mit Dev-Paket. Die neueste zuerst: eine Distribution mit beiden haelt die
                    ' neuere fuer die richtige.
                    ' Die _r-Varianten stehen ZUERST: das ist die reentrant gebaute Bibliothek, und
                    ' die Thumbnail-Erzeugung ruft hier aus ProcessorCount\2 Threads gleichzeitig
                    ' hinein (GalleryViewModel, Parallel.For). Vorher stand libraw.so vorn und wurde
                    ' auf einem Standard-Arch-System auch tatsächlich geladen - parallele native
                    ' Aufrufe in die nicht-reentrante Variante sind eine Absturzquelle.
                    candidates = {"libraw_r.so.27", "libraw_r.so.26", "libraw_r.so.25", "libraw_r.so.24", "libraw_r.so.23", "libraw_r.so.22", "libraw_r.so",
                                  "libraw.so.27", "libraw.so.26", "libraw.so.25", "libraw.so.24", "libraw.so.23", "libraw.so.22", "libraw.so"}
                End If

                Dim handle As IntPtr
                Dim loadedName As String = Nothing

                ' Die Reihenfolge der Wege (BundledLibraryOrder):
                '
                ' ERST die mitgelieferte, auf jeder Plattform: ein Snapshot von LibRaw, mit dem jeder
                ' Rechner dasselbe Bild entwickelt und der Kameras kennt, die das letzte Release der
                ' Distribution noch nicht kennt. Sie liegt neben der Anwendung bzw. unter
                ' runtimes/<rid>/native - ein nackter Name findet sie dort NICHT, es braucht den
                ' vollen Pfad.
                '
                ' DANN als Rueckfall das System ueber die nackten Namen und den Suchpfad des
                ' Betriebssystems; hier landet der Flatpak, der LibRaw als eigenes Modul baut.
                '
                ' DANN, unter macOS, dieselben Namen mit vollem Pfad in den Homebrew-Verzeichnissen.
                ' Eine aus dem Finder gestartete .app erbt weder die Shell-Umgebung noch einen
                ' Homebrew-Pfad, und dyld sucht einen Namen ohne Schrägstrich nur in $HOME/lib,
                ' /usr/local/lib und /usr/lib; auf Apple Silicon liegt Homebrew unter /opt/homebrew/lib.
                '
                ' Die Liste unten reiht System, Homebrew, mitgeliefert; Arrange zieht die
                ' mitgelieferten nach vorn.
                Dim attempts As New List(Of String)(candidates)
                attempts.AddRange(HomebrewCandidates(candidates))
                attempts.AddRange(BundledCandidates(candidates))
                '
                ' Geladen wird auf einem EIGENEN Faden, der bis zum Ende des Prozesses bestehen
                ' bleibt. Die mitgelieferte Bibliothek traegt ihre OpenMP-Laufzeit statisch in sich
                ' und meldet beim Laden den ladenden Faden dort an. Endet dieser Faden, baut sich
                ' die Laufzeit ab und gibt ihre Schloesser frei; der Code der Bibliothek haelt den
                ' Zeiger auf das Schloss seiner Speicherverwaltung aber weiter fest. Der naechste
                ' Aufruf greift dann in freigegebenen Speicher, und sobald dort ein Bildpuffer
                ' liegt, endet der Prozess mit einem Speicherzugriffsfehler. Der erste Aufruf kommt
                ' aus dem Fadenvorrat, dessen Faeden nach kurzer Ruhe abgebaut werden.
                ' Nach dem Laden ist dieser Faden der feste Rechenfaden fuer unpack, process und
                ' make_mem_image (RawDecodeServiceComputeThread.vb); auch dafuer darf er nie enden.
                Dim loadedHandle As IntPtr = IntPtr.Zero
                Dim loadDone As New Threading.ManualResetEventSlim(False)
                Dim loader As New Threading.Thread(
                    Sub()
                        Try
                            For Each candidate In BundledLibraryOrder.Arrange(attempts)
                                Dim candidateHandle As IntPtr
                                If NativeLibrary.TryLoad(candidate, candidateHandle) Then
                                    loadedHandle = candidateHandle
                                    loadedName = If(BundledLibraryOrder.IsBundledPath(candidate, AppContext.BaseDirectory),
                                                 Path.GetFileName(candidate), candidate)
                                    Exit For
                                End If
                            Next
                        Finally
                            loadDone.Set()
                        End Try
                        If loadedHandle <> IntPtr.Zero Then RunComputeLoop()
                    End Sub, ComputeThreadStackBytes)
                loader.IsBackground = True
                loader.Name = "LibRaw compute"
                loader.Start()
                loadDone.Wait()
                handle = loadedHandle

                If handle = IntPtr.Zero Then Return

                ' Ist es die reentrante Variante? Wenn nicht, werden die nativen Aufrufe serialisiert -
                ' lieber langsamere Thumbnails als sporadische Abstürze.
                _loadedLibrary = loadedName
                Dim reentrant = loadedName IsNot Nothing AndAlso
                                (loadedName.Contains("_r.") OrElse OperatingSystem.IsWindows() OrElse OperatingSystem.IsMacOS())

                ' Die Einstiege binden (BindExports, RawDecodeServiceBinding.vb). Fehlt ein
                ' Pflichteinstieg, ist die Bibliothek unbrauchbar und alles bleibt auf Anfang.
                Dim bound = BindExports(handle, reentrant)
                If bound Is Nothing Then
                    NativeLibrary.Free(handle)
                    _library = IntPtr.Zero
                    Return
                End If
                _primaryBinding = bound
                _library = handle
                ' Der Ladefaden nimmt jetzt Auftraege an (RunComputeLoop, siehe oben).
                Threading.Volatile.Write(_computeThreadCount, 1)
                HookShutdownAbort()
            End SyncLock
        End Sub

        Private Shared Function GetExport(Of T)(handle As IntPtr, name As String) As T
            Return Marshal.GetDelegateForFunctionPointer(Of T)(NativeLibrary.GetExport(handle, name))
        End Function

        ' ── Eingebettetes Vorschaubild (Thumbnails) ──────────────────────────────

        ''' <summary>Liest das in der RAW-Datei eingebettete Vorschaubild ueber LibRaws eigene
        ''' Thumbnail-API. KEIN Demosaic - das ist ein reiner Extraktionsschritt und damit fast so
        ''' schnell wie unser eigener JPEG-Scanner, aber formatkundig statt geraten: LibRaw weiss,
        ''' WO die Vorschau liegt, waehrend der Scanner die Datei nach JPEG-Signaturen durchsucht.
        ''' Deshalb steht dieser Weg in der Thumbnail-Erzeugung an erster Stelle
        ''' (ThumbnailCacheService), der Scanner nur noch als Rueckfall.
        ''' Liefert einen dekodierbaren Strom (JPEG oder PNG) oder Nothing.</summary>
        Public Shared Function TryExtractThumbnail(path As String) As MemoryStream
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return Nothing
            ' Lineares Licht traegt keine Vorschau; die Kachel entwickelt (TryRenderPreviewBitmap).
            If IsLinearLightSource(path) Then Return Nothing
            If Not _reentrant Then
                SyncLock _nativeLock
                    Return ExtractThumbnailCore(path)
                End SyncLock
            End If
            Return ExtractThumbnailCore(path)
        End Function

        Private Shared Function ExtractThumbnailCore(path As String) As MemoryStream
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            Dim thumb As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                If _unpackThumb(handle) <> 0 Then Return Nothing
                Dim errc = 0
                thumb = _makeMemThumb(handle, errc)
                If thumb = IntPtr.Zero OrElse errc <> 0 Then Return Nothing

                ' libraw_processed_image_t: type(4) height(2) width(2) colors(2) bits(2) data_size(4) data.
                Dim imageType = Marshal.ReadInt32(thumb, 0)
                Dim height = CInt(CUShort(Marshal.ReadInt16(thumb, 4)))
                Dim width = CInt(CUShort(Marshal.ReadInt16(thumb, 6)))
                Dim colors = CInt(CUShort(Marshal.ReadInt16(thumb, 8)))
                Dim bits = CInt(CUShort(Marshal.ReadInt16(thumb, 10)))
                Dim dataSize = Marshal.ReadInt32(thumb, 12)
                If dataSize <= 0 Then Return Nothing

                Dim payload(dataSize - 1) As Byte
                Marshal.Copy(thumb + 16, payload, 0, dataSize)

                Select Case imageType
                    Case 1 ' LIBRAW_IMAGE_JPEG: die Nutzlast IST eine JPEG-Datei
                        Return New MemoryStream(payload)
                    Case 2 ' LIBRAW_IMAGE_BITMAP: rohe RGB-Pixel -> als PNG herausgeben
                        ' Auch EIN Kanal (Graustufen-Vorschau eines Schwarzweiss-Scans, VueScan).
                        If (colors <> 3 AndAlso colors <> 1) OrElse bits <> 8 Then Return Nothing
                        Dim pixelCount = CheckedPixelCount(width, height)
                        If pixelCount <= 0 OrElse dataSize < pixelCount * colors Then Return Nothing
                        If colors = 1 Then
                            Dim rgb(CInt(pixelCount * 3L - 1)) As Byte
                            For i = 0 To CInt(pixelCount - 1)
                                rgb(i * 3) = payload(i) : rgb(i * 3 + 1) = payload(i) : rgb(i * 3 + 2) = payload(i)
                            Next
                            payload = rgb
                        End If
                        Return EncodeRgbToPng(payload, width, height)
                    Case Else
                        ' JPEG-XL/H265-Vorschauen (neuere Canon) kann SkiaSharp nicht dekodieren -
                        ' dafuer greift der Rueckfall auf den eigenen Scanner.
                        Return Nothing
                End Select
            Catch
                Return Nothing
            Finally
                If thumb <> IntPtr.Zero Then _clearMem.Invoke(thumb)
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Die KLEINSTE eingebettete JPEG-Vorschau, deren kurze Kante noch
        ''' <paramref name="minShortSide"/> erreicht, oder Nothing (dann gilt der Weg ueber
        ''' <see cref="TryExtractThumbnail"/>).
        '''
        ''' WOZU. LibRaws einfache Abfrage liefert die GROESSTE Vorschau, bei heutigen Kameras das
        ''' ganze Bild als JPEG (33 bis 60 Megapixel). Fuer eine Kachel von 480 Punkten kostete
        ''' allein dessen Dekodieren 60 bis 100 ms, auch in Achtelstufe. Viele Formate fuehren
        ''' daneben eine mittlere Vorschau (1616x1080 bei Sony, 1620x1080 bei Canon und Nikon), die
        ''' fuer die Kachel reicht und in wenigen Millisekunden dekodiert ist.
        '''
        ''' NUR MIT GLEICHEM SEITENVERHAELTNIS wie die groesste Vorschau: manche kleinen Vorschauen
        ''' tragen schwarze Balken oder ein anderes Format. Und nur JPEG; alles andere bleibt beim
        ''' alten Weg. Braucht libraw_unpack_thumb_ex (LibRaw ab 0.21); fehlt der Einstieg, Nothing.
        ''' </summary>
        Public Shared Function TryExtractSmallestThumbnail(path As String, minShortSide As Integer) As MemoryStream
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable OrElse _unpackThumbEx Is Nothing Then Return Nothing
            If IsLinearLightSource(path) Then Return Nothing
            If Not _reentrant Then
                SyncLock _nativeLock
                    Return ExtractSmallestThumbnailCore(path, minShortSide)
                End SyncLock
            End If
            Return ExtractSmallestThumbnailCore(path, minShortSide)
        End Function

        ''' <summary>So viele Vorschauen fuehrt LibRaw hoechstens je Datei (LIBRAW_THUMBNAIL_MAXCOUNT).</summary>
        Private Const MaxEmbeddedThumbnails As Integer = 8

        Private Shared Function ExtractSmallestThumbnailCore(path As String, minShortSide As Integer) As MemoryStream
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                Dim payloads As New List(Of Byte())()
                Dim sizes As New List(Of (Width As Integer, Height As Integer))()
                For index = 0 To MaxEmbeddedThumbnails - 1
                    If _unpackThumbEx(handle, index) <> 0 Then Continue For
                    Dim errc = 0
                    Dim thumb = _makeMemThumb(handle, errc)
                    If thumb = IntPtr.Zero Then Continue For
                    Try
                        If errc <> 0 OrElse Marshal.ReadInt32(thumb, 0) <> 1 Then Continue For
                        Dim dataSize = Marshal.ReadInt32(thumb, 12)
                        If dataSize <= 4 Then Continue For
                        Dim payload(dataSize - 1) As Byte
                        Marshal.Copy(thumb + 16, payload, 0, dataSize)
                        Dim size = JpegSize(payload)
                        If size.Width <= 0 OrElse size.Height <= 0 Then Continue For
                        payloads.Add(payload)
                        sizes.Add(size)
                    Finally
                        _clearMem.Invoke(thumb)
                    End Try
                Next
                If payloads.Count < 2 Then Return Nothing
                Dim largest = 0
                For i = 1 To sizes.Count - 1
                    If CLng(sizes(i).Width) * sizes(i).Height > CLng(sizes(largest).Width) * sizes(largest).Height Then largest = i
                Next
                Dim largestRatio = Math.Max(sizes(largest).Width, sizes(largest).Height) / CDbl(Math.Min(sizes(largest).Width, sizes(largest).Height))
                Dim best = -1
                For i = 0 To sizes.Count - 1
                    If i = largest Then Continue For
                    Dim shortSide = Math.Min(sizes(i).Width, sizes(i).Height)
                    If shortSide < minShortSide Then Continue For
                    Dim ratio = Math.Max(sizes(i).Width, sizes(i).Height) / CDbl(shortSide)
                    If Math.Abs(ratio - largestRatio) > largestRatio * 0.015 Then Continue For
                    If best < 0 OrElse CLng(sizes(i).Width) * sizes(i).Height < CLng(sizes(best).Width) * sizes(best).Height Then best = i
                Next
                If best < 0 Then Return Nothing
                Return New MemoryStream(payloads(best))
            Catch
                Return Nothing
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Breite und Hoehe aus dem Kopf einer JPEG-Datei (erster SOF-Abschnitt), ohne
        ''' sie zu dekodieren. (0, 0), wenn die Bytes kein lesbares JPEG sind.</summary>
        Friend Shared Function JpegSize(data As Byte()) As (Width As Integer, Height As Integer)
            If data Is Nothing OrElse data.Length < 4 OrElse data(0) <> &HFF OrElse data(1) <> &HD8 Then Return (0, 0)
            Dim position = 2
            While position + 9 < data.Length
                If data(position) <> &HFF Then Return (0, 0)
                Dim marker = data(position + 1)
                ' Fuellbytes vor einem Marker.
                If marker = &HFF Then
                    position += 1
                    Continue While
                End If
                ' Marker ohne Laenge.
                If marker = &HD8 OrElse marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then
                    position += 2
                    Continue While
                End If
                If marker = &HD9 OrElse marker = &HDA Then Return (0, 0)
                Dim length = (CInt(data(position + 2)) << 8) Or data(position + 3)
                If length < 2 Then Return (0, 0)
                Dim isFrame = marker >= &HC0 AndAlso marker <= &HCF AndAlso marker <> &HC4 AndAlso marker <> &HC8 AndAlso marker <> &HCC
                If isFrame Then
                    Dim height = (CInt(data(position + 5)) << 8) Or data(position + 6)
                    Dim width = (CInt(data(position + 7)) << 8) Or data(position + 8)
                    Return (width, height)
                End If
                position += 2 + length
            End While
            Return (0, 0)
        End Function

        Private Shared Function EncodeRgbToPng(rgb As Byte(), width As Integer, height As Integer) As MemoryStream
            Dim pixelCount = CheckedPixelCount(width, height)
            If pixelCount <= 0 OrElse pixelCount > Integer.MaxValue \ 4 Then Return Nothing
            Using bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque))
                Dim pixels(CInt(pixelCount * 4L - 1)) As Byte
                For i = 0 To CInt(pixelCount - 1)
                    pixels(i * 4) = rgb(i * 3 + 2)      ' B
                    pixels(i * 4 + 1) = rgb(i * 3 + 1)  ' G
                    pixels(i * 4 + 2) = rgb(i * 3)      ' R
                    pixels(i * 4 + 3) = 255
                Next
                Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length)
                Return PngEncoder.EncodeToStream(bitmap, PngPurpose.Transient)
            End Using
        End Function

        ''' <summary>Kleinste Kantenlaenge, ab der die halbe Entwicklung als Anzeige-Vorschau
        ''' taugt. Dieselbe Grenze wie fuer eine eingebettete Vorschau (RawPreviewService); darunter
        ''' wird voll entwickelt, sonst zoege der Betrachter ein kleines Bild auf Fenstergroesse.</summary>
        Private Const MinReducedPreviewEdge As Integer = 1024

        ''' <summary>Letzter Ausweg fuer Dateien OHNE brauchbare eingebettete Vorschau (Leica
        ''' Digilux 2, CHDK-DNGs mit 128x96): entwickelt das Bild und gibt es als JPEG heraus, also
        ''' in derselben Form wie eine eingebettete Vorschau. Nur aufrufen, wenn Scanner UND
        ''' Thumbnail-API nichts geliefert haben.
        '''
        ''' Entwickelt wird ueber half_size. Voll aufgeloest mit PNG kostete das an einer 20-MP-DNG
        ''' rund drei Sekunden, zwei davon allein im PNG-Kodieren (Skia kennt dort keine schnellere
        ''' Stufe); halb mit JPEG 95 sind es rund 250 ms. Voll wird nur noch entwickelt, wenn die
        ''' halbe Fassung unter MinReducedPreviewEdge bleibt (Sensoren mit wenigen Megapixeln).
        ''' Der halbe Weg beruehrt den MRU-Cache des Editors nicht; ein Oeffnen im Editor
        ''' dekodiert also selbst.</summary>
        Public Shared Function TryRenderPreviewJpeg(path As String) As MemoryStream
            Using developed = TryRenderPreviewBitmap(path)
                If developed Is Nothing Then Return Nothing
                ' Die Werte sind schon sRGB, und das JPEG sagt es auch: ein Strom ohne jede Angabe gilt
                ' als Vorschau der Kamera, und fuer die wird die RAW nach dem Farbraum gefragt
                ' (ColorManagementService.EffectivePreviewProfile). Das Bild wuerde dann ein zweites
                ' Mal gewandelt.
                Using srgb = SKColorSpace.CreateSrgb(),
                      pixels = New SKPixmap(developed.Info.WithColorSpace(srgb), developed.GetPixels(), developed.RowBytes),
                      data = pixels.Encode(SKEncodedImageFormat.Jpeg, 95)
                    If data Is Nothing Then Return Nothing
                    Dim ms As New MemoryStream()
                    data.SaveTo(ms)
                    ms.Position = 0
                    Return ms
                End Using
            End Using
        End Function

        ''' <summary>Dieselbe Entwicklung wie <see cref="TryRenderPreviewJpeg"/>, aber als Bild statt
        ''' als JPEG: aufrecht, ohne Farbprofil (die Werte sind schon sRGB). Fuer die Kachel, die das
        ''' Bild ohnehin gleich verkleinert. Der Weg ueber JPEG kodierte rund 5 MP mit Qualitaet 95,
        ''' nur damit der Kachelweg sie sofort wieder dekodiert.
        '''
        ''' Ohne Rezept, also eine CHDK-DNG in der aktuellen Fassung (ImageAdjustments.
        ''' ChdkDevelopmentVersion), und fuer sie MIT dem BaselineExposure der Datei in der RAW-Stufe,
        ''' wie im Betrachter ohne Rezept (ImageAdjustments.ForUneditedRaw). Ihre eingebettete
        ''' Vorschau misst 128x96, ihre Kachel kommt also immer von hier; ohne die Belichtung stuende
        ''' sie eine halbe Stufe heller in der Galerie als das Bild im Betrachter. Ebenso eine
        ''' Telefon-DNG (<see cref="IsPhoneDngFile"/>), falls ihre eingebettete Vorschau fehlt: ohne
        ''' ihre zwei bis drei Stufen waere die Kachel fast schwarz. Fuer jede andere Datei bleibt es
        ''' bei der Entwicklung ohne Belichtung.</summary>
        Public Shared Function TryRenderPreviewBitmap(path As String) As SKBitmap
            Dim exposureEv = If(HasDevelopmentVersion(path), BaselineExposureStops(path), 0.0)
            Dim developed = TryDecodeThumbnail(path, exposureEv:=exposureEv)
            If developed IsNot Nothing AndAlso Math.Max(developed.Width, developed.Height) < MinReducedPreviewEdge Then
                developed.Dispose()
                developed = Nothing
            End If
            If developed Is Nothing Then developed = TryDecode(path, exposureEv:=exposureEv)
            Return developed
        End Function

        ' ── Dekodieren mit MRU-1-Cache ───────────────────────────────────────────

        ''' <summary>Schuetzt jeden Satz Zwischenspeicher (Cache, RawDecodeServiceParallelMeasurement.vb)
        ''' und das Ergebnis des Modell-Entrauschens.</summary>
        Private Shared ReadOnly _cacheLock As New Object()
        ' Der 8-Bit-Speicher, das fertige Bild und die 16-Bit-Daten stehen in DecodeCacheSet
        ' (RawDecodeServiceParallelMeasurement.vb); die Anwendung hat genau einen Satz davon.

        ''' <summary>Entwickelt ein RAW: voll aufgelöster, fertig entwickelter Decode (Besitz beim
        ''' Aufrufer) oder Nothing. Orientierung ist bereits angewandt (libraw dreht nach dem
        ''' Kamera-Flip).
        '''
        ''' Laeuft in der Anwendung immer nur EINMAL gleichzeitig - siehe <see cref="DecodeGate"/>. Der
        ''' Zwischenspeicher wird INNERHALB der Schleuse gefragt: wer hinter einem laufenden Decode
        ''' wartet, bekommt danach dessen Ergebnis, statt denselben Lauf ein zweites Mal anzuwerfen.</summary>
        ''' <param name="lensChoice">Nothing = die Einstellung entscheidet fuer alle drei
        ''' Korrekturen; sonst uebersteuert sie jede einzeln fuer dieses eine Bild (die Schalter im
        ''' Werkzeug).</param>
        ''' <param name="knee">Die Staerke der Lichterrettung, siehe
        ''' <see cref="HighlightRecoveryKnee"/>. Die Anwendung laesst sie weg; angeben tut sie nur
        ''' die Messung, die den Wert ueberhaupt erst bestimmt hat.</param>
        ''' <param name="exposureEv">Belichtung in Blendenstufen, die zur Grundbelichtung in die
        ''' Rampe kommt (ImageAdjustments.RawExposureEv). Sie steht damit auch im
        ''' Schluessel des Zwischenspeichers, und ein neuer Wert wird aus den 16-Bit-Daten umgesetzt,
        ''' ohne LibRaw erneut laufen zu lassen.</param>
        Public Shared Function TryDecode(path As String,
                                         Optional lensChoice As LensDataService.Wahl = Nothing,
                                         Optional recoverHighlights As Boolean = True,
                                         Optional knee As Double = HighlightRecoveryKnee,
                                         Optional exposureEv As Double = 0.0) As SKBitmap
            ' Lineares Licht braucht seinen Leser, nicht LibRaw (CanDevelop).
            If Not CanDevelop(path) Then Return Nothing
            ' Wie lange vor dem Tor gewartet wurde (ein anderer Decode lief), steht mit den
            ' Schritten von DecodeIntern in einer Zeile "RawDecodeService.Zeiten".
            Dim requested = Stopwatch.GetTimestamp()
            Return DecodeGate.Run(Function() DecodeIntern(path, lensChoice, recoverHighlights, knee, exposureEv,
                                                          Stopwatch.GetElapsedTime(requested).TotalMilliseconds))
        End Function

        ''' <summary>Reduzierter RAW-Decode ausschliesslich fuer kleine Vorschauen. LibRaw kann nur
        ''' halbe Kantenlaenge liefern; das spart Demosaic und FBDD, bevor die Kachel auf ihre
        ''' Zielgroesse skaliert wird. Dieser Weg beruehrt bewusst weder den Editor-MRU-Cache noch
        ''' dessen Schluessel: ein 1/2-Decode darf niemals als Arbeitsbild wieder herauskommen.</summary>
        Friend Shared Function TryDecodeThumbnail(path As String,
                                                   Optional lensChoice As LensDataService.Wahl = Nothing,
                                                   Optional recoverHighlights As Boolean = True,
                                                   Optional exposureEv As Double = 0.0,
                                                   Optional knee As Double = HighlightRecoveryKnee) As SKBitmap
            If Not CanDevelop(path) Then Return Nothing
            Return DecodeGate.Run(Function() DecodeThumbnailIntern(path, lensChoice, recoverHighlights, exposureEv, knee))
        End Function

        Private Shared Function DecodeThumbnailIntern(path As String,
                                                       lensChoice As LensDataService.Wahl,
                                                       recoverHighlights As Boolean,
                                                       exposureEv As Double,
                                                       knee As Double) As SKBitmap
            Try
                ' Die Fassung der CHDK-Entwicklung reist an der Wahl (ImageAdjustments.ChdkDevelopmentVersion).
                Dim chdkVersion = ChdkVersionOf(lensChoice)
                Dim colorVersion = HighlightColorVersionOf(lensChoice)
                Dim baseEv = BaseExposureForDevelopment(path, chdkVersion) + exposureEv
                Dim lens = LensCorrectionForFile(path, lensChoice)
                Dim profile = CameraProfileStageOf(lensChoice, path)
                Dim decoded As SKBitmap
                If _reentrant Then
                    decoded = DecodeCore(path, baseEv, lens, useHalfSize:=True, recoverHighlights:=recoverHighlights, knee:=knee, sliderEv:=exposureEv,
                                         chdkVersion:=chdkVersion, highlightColorVersion:=colorVersion, cameraProfile:=profile)
                Else
                    SyncLock _nativeLock
                        decoded = DecodeCore(path, baseEv, lens, useHalfSize:=True, recoverHighlights:=recoverHighlights, knee:=knee, sliderEv:=exposureEv,
                                             chdkVersion:=chdkVersion, highlightColorVersion:=colorVersion, cameraProfile:=profile)
                    End SyncLock
                End If
                Return WithDistortion(WithSensorEdgeCrop(decoded, path, lensChoice, halfSize:=True), lens)
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function DecodeIntern(path As String,
                                             lensChoice As LensDataService.Wahl,
                                             recoverHighlights As Boolean,
                                             knee As Double,
                                             exposureEv As Double,
                                             Optional gateWaitMs As Double = 0.0) As SKBitmap
            Dim clock = Stopwatch.StartNew()
            Try
                Dim request = DecodeRequestFor(path, lensChoice, recoverHighlights, knee, exposureEv)
                Dim lens = request.Lens
                ' Der Sensorrand wird AUSSERHALB der Sperre abgeschnitten: das Nachschlagen
                ' oeffnet die Datei ueber LibRaw und nimmt dabei gegebenenfalls _nativeLock.
                ' Mit Verzeichnung und ohne Sensorrand liest die Verzeichnung die Bildpunkte direkt
                ' aus dem Zwischenspeicher (TakeCached): eine Bitmap-Kopie davor waere eine zweite
                ' Vollbildkopie, gemessen rund 300 ms bei 33 Megapixeln.
                Dim directDistortion = lens IsNot Nothing AndAlso lens.HasDistortion AndAlso
                                       Not (lensChoice IsNot Nothing AndAlso (lensChoice.CropSensorEdge OrElse lensChoice.CropCameraAspect))
                Dim hit As SKBitmap = Nothing
                Dim pixels As CachedPixels = Nothing
                ' Das fertige Bild hinter Sensorrand und Verzeichnung (RawDecodeServiceFinishedCache.vb).
                Dim finishedKey = FinishedKeyFor(request, lensChoice, lens)
                Dim finished As SKBitmap = Nothing
                SyncLock _cacheLock
                    If CacheHoldsLocked(request) Then
                        finished = TakeFinishedLocked(finishedKey)
                        If finished Is Nothing Then hit = TakeCached(directDistortion, pixels)
                    End If
                End SyncLock
                If finished IsNot Nothing Then Return LogFinishedHit(finished, path, gateWaitMs, clock.Elapsed.TotalMilliseconds)
                If hit IsNot Nothing OrElse pixels IsNot Nothing Then
                    Return RememberFinished(request, finishedKey,
                        FinishDecode(hit, pixels, path, lensChoice, lens, gateWaitMs, "8-Bit-Treffer", clock.Elapsed.TotalMilliseconds, 0.0))
                End If

                Dim decoded = DecodeCoreFor(request, exposureEv)
                If decoded Is Nothing Then Return Nothing
                Dim coreMs = clock.Elapsed.TotalMilliseconds

                SyncLock _cacheLock
                    StoreCachedLocked(request, decoded)
                    hit = TakeCached(directDistortion, pixels)
                End SyncLock
                Return RememberFinished(request, finishedKey,
                    FinishDecode(hit, pixels, path, lensChoice, lens, gateWaitMs, "Decode", coreMs,
                                 clock.Elapsed.TotalMilliseconds - coreMs))
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Decode zu dieser Anfrage aus LibRaw oder dem 16-Bit-Speicher, VOR Sensorrand
        ''' und Verzeichnung: das Bild fuer den 8-Bit-Zwischenspeicher. <paramref name="exposureEv"/>
        ''' ist die Belichtung des Reglers, die in request.BaseEv schon mitgezaehlt ist.</summary>
        Private Shared Function DecodeCoreFor(request As DecodeRequest, exposureEv As Double) As SKBitmap
            ' Verlangt die Ausgabe 16 Bit, nimmt das Umsetzen das tiefe Bild gleich mit
            ' (RawDecodeServiceDeep.vb); hier steht, woher die linearen Daten kommen.
            Using ArmDeepCapture(request.Path, request.WriteTime, request.Demosaic, request.ModelDenoise, request.ModelDenoiseMethod)
                ' Ohne reentrante libraw laufen die nativen Aufrufe nacheinander - die
                ' Thumbnail-Erzeugung ruft aus mehreren Threads hier herein (Parallel.For).
                If _reentrant Then
                    Return DecodeCore(request.Path, request.BaseEv, request.Lens, recoverHighlights:=request.RecoverHighlights,
                                      knee:=request.Knee, sliderEv:=exposureEv, modelDenoise:=request.ModelDenoise, modelDenoiseMethod:=request.ModelDenoiseMethod,
                                      chdkVersion:=request.ChdkVersion, highlightColorVersion:=request.HighlightColorVersion,
                                      cameraProfile:=request.CameraProfile)
                End If
                SyncLock _nativeLock
                    Return DecodeCore(request.Path, request.BaseEv, request.Lens, recoverHighlights:=request.RecoverHighlights,
                                      knee:=request.Knee, sliderEv:=exposureEv, modelDenoise:=request.ModelDenoise, modelDenoiseMethod:=request.ModelDenoiseMethod,
                                      chdkVersion:=request.ChdkVersion, highlightColorVersion:=request.HighlightColorVersion,
                                      cameraProfile:=request.CameraProfile)
                End SyncLock
            End Using
        End Function

        ''' <summary>Legt <paramref name="decoded"/> als 8-Bit-Zwischenspeicher zu dieser Anfrage ab
        ''' (Besitz geht an den Speicher); das fertige Bild der vorigen Entwicklung faellt mit. Nur
        ''' unter _cacheLock.</summary>
        Private Shared Sub StoreCachedLocked(request As DecodeRequest, decoded As SKBitmap)
            DropFinishedLocked()
            Cache.Bitmap?.Dispose()
            Cache.Bitmap = decoded
            Cache.Path = request.Path
            Cache.BaseEv = request.BaseEv
            Cache.LensKeyText = request.LensKeyText
            Cache.Demosaic = request.Demosaic
            Cache.Unclip = request.Unclip
            Cache.RecoverHighlights = request.RecoverHighlights
            Cache.Knee = request.Knee
            Cache.ModelDenoise = request.ModelDenoise
            Cache.ModelDenoiseMethod = request.ModelDenoiseMethod
            Cache.LegacyChdk = request.LegacyChdk
            Cache.HighlightColorVersion = request.HighlightColorVersion
            Cache.CameraProfileKey = request.CameraProfileKey
            Cache.WriteTime = request.WriteTime
        End Sub

        ''' <summary>Fuellt NUR den 8-Bit-Zwischenspeicher mit dem Decode zu diesen Angaben, ohne ein
        ''' Bild herauszugeben: keine Kopie, kein Sensorrand, keine Verzeichnung, kein fertiges Bild.
        ''' Fuer die Automatik der Farbsaeume beim Oeffnen (EditorViewModel): sie misst an genau
        ''' diesem Speicher und braucht das erste Bild nur, wenn sie nichts findet; dann holt ein
        ''' gewoehnlicher Decode es als Treffer, Byte fuer Byte wie aus dem Decode selbst (beide Wege
        ''' kopieren denselben Speicher und rechnen dieselben zwei Stufen). Vorher wurde das erste
        ''' Bild immer fertiggestellt und bei gefundenem Saum verworfen, je Oeffnen eine Kopie und
        ''' eine Verzeichnung zu viel.
        '''
        ''' Haelt die Schleuse (DecodeGate). True, wenn der Speicher danach diese Entwicklung haelt.</summary>
        Friend Shared Function FillDecodeCache(path As String,
                                               lensChoice As LensDataService.Wahl,
                                               recoverHighlights As Boolean,
                                               knee As Double,
                                               exposureEv As Double) As Boolean
            If Not CanDevelop(path) Then Return False
            Return DecodeGate.Run(
                Function() As Boolean
                    Try
                        Dim request = DecodeRequestFor(path, lensChoice, recoverHighlights, knee, exposureEv)
                        SyncLock _cacheLock
                            If CacheHoldsLocked(request) Then Return True
                        End SyncLock
                        Dim decoded = DecodeCoreFor(request, exposureEv)
                        If decoded Is Nothing Then Return False
                        SyncLock _cacheLock
                            StoreCachedLocked(request, decoded)
                        End SyncLock
                        Return True
                    Catch
                        Return False
                    End Try
                End Function)
        End Function

        ''' <summary>Alles, was ueber einen Treffer im 8-Bit-Zwischenspeicher entscheidet, fuer einen
        ''' Decode mit diesen Angaben. EINE Stelle fuer <see cref="DecodeIntern"/> und die Messung der
        ''' Farbsaeume (RawDecodeServiceChromaticEstimate.vb): rechnete jede ihren Schluessel selbst,
        ''' maesse die Schaetzung irgendwann ein anderes Bild als das, das der Editor zeigt.</summary>
        Private NotInheritable Class DecodeRequest
            Public Path As String
            Public WriteTime As DateTime
            Public ChdkVersion As Integer
            Public LegacyChdk As Boolean
            Public BaseEv As Double
            Public Lens As LensDataService.Korrektur
            Public LensKeyText As String
            Public Demosaic As Integer
            Public Unclip As Boolean
            Public RecoverHighlights As Boolean
            Public Knee As Double
            Public ModelDenoise As Double
            ''' Das Verfahren dazu; der leere Wert, wenn keines darin steckt.
            Public ModelDenoiseMethod As RawDenoiseMethod
            ''' Fassung der Farbe heller Flaechen (ImageAdjustments.HighlightColorVersion).
            Public HighlightColorVersion As Integer
            ''' Das Kameraprofil (RawDecodeServiceCameraProfile.vb) und sein Schluessel, leer ohne.
            Public CameraProfile As CameraProfileStage
            Public CameraProfileKey As String = ""

            ''' <summary>Dieselben Groessen als eine Zeichenkette, fuer Zwischenspeicher ausserhalb
            ''' dieser Klasse.</summary>
            Public Function KeyText() As String
                ' Ohne Profil und ohne Entrauschen auf dem Mosaik derselbe Text wie vorher.
                Return String.Format(Globalization.CultureInfo.InvariantCulture,
                    "{0}|{1}|{2}|{3:R}|{4}|{5}|{6}|{7}|{8:R}|{9:R}|{10}|{11}",
                    Path, WriteTime.Ticks, LegacyChdk, BaseEv, Demosaic, Unclip, RecoverHighlights,
                    LensKeyText, Knee, ModelDenoise, ChdkVersion, HighlightColorVersion) &
                    If(CameraProfileKey.Length = 0, "", "|dcp" & CameraProfileKey) &
                    If(ModelDenoiseMethod.IsTreeNet, "", "|dn" & ModelDenoiseMethod.KeyText)
            End Function
        End Class

        Private Shared Function DecodeRequestFor(path As String, lensChoice As LensDataService.Wahl,
                                                 recoverHighlights As Boolean, knee As Double,
                                                 exposureEv As Double) As DecodeRequest
            Dim request = New DecodeRequest With {
                .Path = path,
                .WriteTime = File.GetLastWriteTimeUtc(path),
                .RecoverHighlights = recoverHighlights,
                .Knee = knee}
            ' Die Fassung der CHDK-Entwicklung aus dem Rezept (ImageAdjustments.
            ' ChdkDevelopmentVersion). Sie entscheidet ueber den Weg und die Grundbelichtung und
            ' steht deshalb im Schluessel, als "alter Weg ja oder nein": fuer jede andere Datei
            ' aendert sie nichts und darf keinen Treffer verhindern.
            request.ChdkVersion = ChdkVersionOf(lensChoice)
            request.LegacyChdk = ChdkOnLegacyPath(path, request.ChdkVersion)
            ' Die Fassung der Farbe heller Flaechen wirkt erst beim Umsetzen (Convert16Rows), steht
            ' also im Schluessel des 8-Bit-Zwischenspeichers, nicht in dem der linearen Daten.
            request.HighlightColorVersion = HighlightColorVersionOf(lensChoice)
            ' Das Kameraprofil wirkt ebenfalls erst beim Umsetzen; sein Fingerabdruck steht im
            ' Schluessel, ein fehlendes Profil zaehlt wie keines.
            request.CameraProfile = CameraProfileStageOf(lensChoice, path)
            request.CameraProfileKey = CameraProfileKeyOf(request.CameraProfile)
            ' Grundbelichtung der Kamera plus die Belichtung des Reglers: beides
            ' ist dieselbe Rampe, und als Summe steht es im Schluessel des Zwischenspeichers.
            request.BaseEv = BaseExposureForDevelopment(path, request.ChdkVersion) + exposureEv
            request.Lens = LensCorrectionForFile(path, lensChoice)
            ' Der Schluessel MUSS jede Groesse tragen, die das Ergebnis veraendert. Fehlt eine,
            ' liefert der Cache das Bild der vorigen Einstellung zurueck, und der Schalter
            ' sieht aus, als tue er nichts.
            ' Die VERZEICHNUNG steht bewusst NICHT im Schluessel: sie ist eine eigene Stufe
            ' hinter dem Decode, und im Zwischenspeicher liegt das Bild VOR ihr. Sonst warf ihr
            ' Ein- und Ausschalten den ganzen Decode weg und liess libraw erneut laufen -
            ' Sekunden fuer eine Umrechnung, die selbst Millisekunden braucht.
            request.LensKeyText = LensKey(request.Lens)
            request.Demosaic = ConfiguredDemosaic()
            request.Unclip = ConfiguredHighlightUnclip()
            ' Das Entrauschen mit Modell zaehlt nur, wenn sein Ergebnis bereitliegt; der Decode
            ' rechnet es nie selbst (RawDecodeServiceModelDenoise.vb).
            request.ModelDenoise = If(lensChoice IsNot Nothing AndAlso lensChoice.ModelDenoiseStrength >= 0 AndAlso
                                      HasModelDenoised(path, lensChoice.ModelDenoiseMethod), lensChoice.ModelDenoiseStrength, -1.0)
            If request.ModelDenoise >= 0 Then request.ModelDenoiseMethod = lensChoice.ModelDenoiseMethod
            Return request
        End Function

        ''' <summary>Haelt der 8-Bit-Zwischenspeicher das Bild zu dieser Anfrage? Nur unter
        ''' _cacheLock.</summary>
        Private Shared Function CacheHoldsLocked(request As DecodeRequest) As Boolean
            Return Cache.Bitmap IsNot Nothing AndAlso
                   String.Equals(Cache.Path, request.Path, StringComparison.Ordinal) AndAlso
                   Cache.WriteTime = request.WriteTime AndAlso
                   Cache.BaseEv = request.BaseEv AndAlso
                   Cache.Demosaic = request.Demosaic AndAlso
                   Cache.Unclip = request.Unclip AndAlso
                   Cache.RecoverHighlights = request.RecoverHighlights AndAlso
                   Cache.Knee = request.Knee AndAlso
                   Cache.ModelDenoise = request.ModelDenoise AndAlso
                   Cache.ModelDenoiseMethod = request.ModelDenoiseMethod AndAlso
                   Cache.LegacyChdk = request.LegacyChdk AndAlso
                   Cache.HighlightColorVersion = request.HighlightColorVersion AndAlso
                   String.Equals(Cache.CameraProfileKey, request.CameraProfileKey, StringComparison.Ordinal) AndAlso
                   String.Equals(Cache.LensKeyText, request.LensKeyText, StringComparison.Ordinal)
        End Function

        ''' <summary>Die Bildpunkte des 8-Bit-Zwischenspeichers, wie die Verzeichnung sie liest.</summary>
        Private NotInheritable Class CachedPixels
            Public Bytes As Byte()
            Public Stride As Integer
            Public Width As Integer
            Public Height As Integer
            Public Info As SKImageInfo
        End Class

        ''' <summary>Was der Aufrufer aus dem Zwischenspeicher bekommt; nur unter _cacheLock. Mit
        ''' <paramref name="pixelsOnly"/> die Bildpunkte als Puffer fuer die Verzeichnung (Rueckgabe
        ''' Nothing), sonst eine eigene Kopie der Bitmap.</summary>
        Private Shared Function TakeCached(pixelsOnly As Boolean, ByRef pixels As CachedPixels) As SKBitmap
            pixels = Nothing
            If Not pixelsOnly Then Return ImageProcessor.CopyBitmap(Cache.Bitmap)
            Dim stride = Cache.Bitmap.RowBytes
            Dim bytes = BulkCopy.ToArray(Cache.Bitmap.GetPixels(), stride * Cache.Bitmap.Height)
            pixels = New CachedPixels With {.Bytes = bytes, .Stride = stride, .Width = Cache.Bitmap.Width,
                                            .Height = Cache.Bitmap.Height, .Info = Cache.Bitmap.Info}
            Return Nothing
        End Function

        ''' <summary>Sensorrand und Verzeichnung hinter dem Decode, mit den Zeiten aller Schritte in
        ''' einer Zeile "RawDecodeService.Zeiten" (in Millisekunden): Warten vor dem Tor, der Decode
        ''' selbst (<paramref name="coreKind"/>: aus LibRaw oder dem 16-Bit-Speicher, das sagt die
        ''' Zeile "RawCache" davor, oder ein Treffer im 8-Bit-Speicher), die Kopie fuer den
        ''' Zwischenspeicher, Sensorrand, Verzeichnung. Kommt statt der Bitmap
        ''' <paramref name="pixels"/>, liest die Verzeichnung direkt daraus (TakeCached).</summary>
        Private Shared Function FinishDecode(image As SKBitmap, pixels As CachedPixels, path As String,
                                             lensChoice As LensDataService.Wahl,
                                             lens As LensDataService.Korrektur, gateWaitMs As Double,
                                             coreKind As String, coreMs As Double, copyMs As Double) As SKBitmap
            Dim clock = Stopwatch.StartNew()
            Dim result As SKBitmap
            Dim edgeMs = 0.0
            If pixels IsNot Nothing Then
                result = RemoveDistortionFromPixels(pixels.Bytes, pixels.Stride, pixels.Width, pixels.Height,
                                                    pixels.Info.AlphaType, lens)
                ' Kein Ergebnis (keine Bildmasse fuer die Kennlinie): das Bild unentzerrt, wie
                ' WithDistortion es dann zurueckgibt.
                If result Is Nothing Then result = BitmapFromPixels(pixels)
            Else
                Dim cropped = WithSensorEdgeCrop(image, path, lensChoice)
                edgeMs = clock.Elapsed.TotalMilliseconds
                result = WithDistortion(cropped, lens)
            End If
            Dim distortionMs = clock.Elapsed.TotalMilliseconds - edgeMs
            DiagnosticLogService.LogAlways("RawDecodeService.Zeiten", String.Format(Globalization.CultureInfo.InvariantCulture,
                "file={0}; size={1}x{2}; warten={3:F0}; {4}={5:F0}; kopie={6:F0}; rand={7:F0}; verzeichnung={8:F0}",
                IO.Path.GetFileName(path), If(result?.Width, 0), If(result?.Height, 0), gateWaitMs, coreKind, coreMs, copyMs,
                edgeMs, distortionMs))
            Return result
        End Function

        Private Shared Function BitmapFromPixels(pixels As CachedPixels) As SKBitmap
            Dim bitmap = New SKBitmap(pixels.Info)
            Dim target = bitmap.GetPixels()
            For y = 0 To pixels.Height - 1
                Marshal.Copy(pixels.Bytes, y * pixels.Stride, IntPtr.Add(target, y * bitmap.RowBytes), pixels.Width * 4)
            Next
            Return bitmap
        End Function

        Private Shared ReadOnly _sensorEdgeLock As New Object()
        Private Shared _sensorEdgePath As String
        Private Shared _sensorEdgeWriteTime As DateTime
        Private Shared _sensorEdge As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?
        Private Shared _cameraAspectEdge As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?
        ''' Die Masse des ganzen entwickelten Bildes derselben Datei, 0 wenn unbekannt.
        Private Shared _sensorEdgeFullWidth As Integer
        Private Shared _sensorEdgeFullHeight As Integer

        ''' <summary>So weit muss das Seitenverhaeltnis des Kamera-Ausschnitts von dem des ganzen
        ''' Bildes abweichen, damit er als gewaehltes Format gilt (3:2, 16:9 oder 1:1 auf einem
        ''' 4:3-Sensor, 4:3 auf einem 3:2-Sensor). Darunter ist er nur der Sensorrand, und den
        ''' regelt die Tabelle: Fujis 3:2-Ausschnitt weicht um 0,3 Prozent ab, ein anderes Format
        ''' um mindestens 11 Prozent.</summary>
        Private Const CameraAspectMinDeviation As Double = 0.02

        ''' <summary>Der Sensorrand dieser Datei in der GEDREHTEN Lage, so wie der Decode das Bild
        ''' ausgibt, oder Nothing, wenn fuer Kamera und Bildgroesse nichts bekannt ist.
        '''
        ''' Die Tabelle zaehlt in der Lage des Sensors. Umgerechnet wird wie in LibRaws Ausgabe
        ''' (flip_index): Bit 4 vertauscht die Achsen, Bit 2 kehrt die Zeilen um, Bit 1 die
        ''' Spalten. Ein Bild mit nicht quadratischen Bildpunkten wird gestreckt; dort stimmen die
        ''' Pixel nicht mehr, und es gibt keinen Beschnitt.
        '''
        ''' Nur open_file, kein Decode; das Ergebnis der letzten Datei wird gemerkt, weil jeder
        ''' Treffer im Zwischenspeicher hier vorbeikommt.</summary>
        Public Shared Function SensorEdgeFor(path As String) As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?
            Return EdgesFor(path).Sensor
        End Function

        ''' <summary>Der Rand, den das in der Kamera gewaehlte Seitenverhaeltnis abschneidet, in der
        ''' GEDREHTEN Lage wie <see cref="SensorEdgeFor"/>, oder Nothing, wenn die Datei keinen
        ''' Ausschnitt traegt oder er dem ganzen Bild entspricht (siehe
        ''' <see cref="CameraAspectMinDeviation"/>). Er schliesst den Sensorrand ein.</summary>
        Public Shared Function CameraAspectEdgeFor(path As String) As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?
            Return EdgesFor(path).CameraAspect
        End Function

        ''' <summary>Die Masse des Bildes, das der Decode mit dem Seitenverhaeltnis der Kamera ausgibt,
        ''' in der gedrehten Lage, oder Nothing, wenn die Datei kein abweichendes Format traegt. Aus
        ''' demselben open_file wie <see cref="CameraAspectEdgeFor"/>.</summary>
        Friend Shared Function CameraAspectSizeFor(path As String) As (Width As Integer, Height As Integer)?
            Dim edges = EdgesFor(path)
            If Not edges.CameraAspect.HasValue Then Return Nothing
            Dim e = edges.CameraAspect.Value
            Return (edges.FullWidth - e.Left - e.Right, edges.FullHeight - e.Top - e.Bottom)
        End Function

        ''' <summary>Traegt die Datei den Namen einer RAW von Olympus oder OM System? Nur der Name,
        ''' ohne sie zu oeffnen: der billige Vorfilter dort, wo das Seitenverhaeltnis dieser Kameras
        ''' anders behandelt wird als das der uebrigen.</summary>
        Friend Shared Function HasOlympusRawName(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Return path.EndsWith(".orf", StringComparison.OrdinalIgnoreCase) OrElse
                   path.EndsWith(".ori", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Wo das Bild, das der Decode mit dieser Wahl ausgibt, in der Bezugsflaeche des
        ''' Referenzprogramms liegt: seine vier Kanten als Anteil ihrer Breite und Hoehe (0 und 1,
        ''' wenn beide deckungsgleich sind). Nothing, wenn beide deckungsgleich sind oder die
        ''' Masse der Datei nicht bekannt sind.
        '''
        ''' Die Zuschnittfelder einer Beistelldatei zaehlen von dieser Bezugsflaeche: dem ganzen
        ''' Sensorbild ohne Rand. Ein Seitenverhaeltnis aus dem Kameramenue ist dort nur ein
        ''' vorbelegter Zuschnitt darauf; unser Bild mit dem Schalter dafuer ist dieser Ausschnitt
        ''' selbst. Gemessen an einer 16:9-Aufnahme auf einem 4:3-Sensor: unser Bild liegt bei
        ''' 0,1245 bis 0,8755 der Hoehe.
        '''
        ''' Der Rand der Bezugsflaeche ist der Sensorrand der Tabelle. Kennt sie die Kamera nicht,
        ''' gilt der schmalste Rand des Kamera-Ausschnitts ringsum: an der gemessenen Kamera laesst
        ''' der Ausschnitt quer zu seinem Format genau den Sensorrand stehen.</summary>
        Public Shared Function ShownFrameInReferenceArea(path As String, cropSensorEdge As Boolean, cropCameraAspect As Boolean) As (Left As Double, Top As Double, Right As Double, Bottom As Double)?
            ' Die Masse aus derselben Antwort und nicht aus dem gemerkten Feld: ein Ordnerlauf daneben
            ' kann dort schon die naechste Datei eingetragen haben.
            Dim edges = EdgesFor(path)
            Return ShownFrameInReferenceArea(edges.FullWidth, edges.FullHeight, edges.Sensor, edges.CameraAspect, cropSensorEdge, cropCameraAspect)
        End Function

        ''' <summary>Die Rechnung von <see cref="ShownFrameInReferenceArea(String, Boolean, Boolean)"/>
        ''' ohne Datei: Masse des ganzen entwickelten Bildes und die beiden Raender in seiner Lage.</summary>
        Public Shared Function ShownFrameInReferenceArea(fullWidth As Integer, fullHeight As Integer,
                                                         sensor As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?,
                                                         cameraAspect As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?,
                                                         cropSensorEdge As Boolean, cropCameraAspect As Boolean) As (Left As Double, Top As Double, Right As Double, Bottom As Double)?
            If fullWidth <= 0 OrElse fullHeight <= 0 Then Return Nothing
            Dim none = (Left:=0, Top:=0, Right:=0, Bottom:=0)
            Dim reference = none
            If sensor.HasValue Then
                reference = sensor.Value
            ElseIf cameraAspect.HasValue Then
                Dim a = cameraAspect.Value
                Dim narrowest = Math.Min(Math.Min(a.Left, a.Right), Math.Min(a.Top, a.Bottom))
                reference = (narrowest, narrowest, narrowest, narrowest)
            End If
            Dim shown = If(cropCameraAspect AndAlso cameraAspect.HasValue, cameraAspect.Value,
                           If(cropSensorEdge AndAlso sensor.HasValue, sensor.Value, none))
            Dim referenceWidth = fullWidth - reference.Left - reference.Right
            Dim referenceHeight = fullHeight - reference.Top - reference.Bottom
            If referenceWidth < 16 OrElse referenceHeight < 16 Then Return Nothing
            Dim left = (shown.Left - reference.Left) / CDbl(referenceWidth)
            Dim top = (shown.Top - reference.Top) / CDbl(referenceHeight)
            Dim right = (fullWidth - shown.Right - reference.Left) / CDbl(referenceWidth)
            Dim bottom = (fullHeight - shown.Bottom - reference.Top) / CDbl(referenceHeight)
            If right - left < 0.01 OrElse bottom - top < 0.01 Then Return Nothing
            Const Same As Double = 0.000001
            If Math.Abs(left) < Same AndAlso Math.Abs(top) < Same AndAlso
               Math.Abs(right - 1) < Same AndAlso Math.Abs(bottom - 1) < Same Then Return Nothing
            Return (left, top, right, bottom)
        End Function

        ''' <summary>Beide Raender und die Masse des ganzen entwickelten Bildes aus einem einzigen
        ''' open_file, fuer die letzte Datei gemerkt.</summary>
        Private Shared Function EdgesFor(path As String) As (Sensor As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?,
                                                             CameraAspect As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?,
                                                             FullWidth As Integer, FullHeight As Integer)
            If String.IsNullOrWhiteSpace(path) Then Return (Nothing, Nothing, 0, 0)
            ' Lineares Licht (EXR, Radiance, TIFF mit Gleitkomma) hat keinen Sensor und keine Kamera.
            If IsLinearLightSource(path) Then Return (Nothing, Nothing, 0, 0)
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return (Nothing, Nothing, 0, 0)
            End Try
            SyncLock _sensorEdgeLock
                If String.Equals(_sensorEdgePath, path, StringComparison.Ordinal) AndAlso _sensorEdgeWriteTime = writeTime Then
                    Return (_sensorEdge, _cameraAspectEdge, _sensorEdgeFullWidth, _sensorEdgeFullHeight)
                End If
            End SyncLock

            Dim sensorResult As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)? = Nothing
            Dim aspectResult As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)? = Nothing
            Dim fullWidth = 0, fullHeight = 0
            Dim facts = ReadFileMetadata(path)
            If facts IsNot Nothing AndAlso facts.Flip >= 0 Then
                fullWidth = facts.OrientedWidth
                fullHeight = facts.OrientedHeight
                Dim squarePixels =(facts.OrientedWidth = facts.Width AndAlso facts.OrientedHeight = facts.Height) OrElse
                                   (facts.OrientedWidth = facts.Height AndAlso facts.OrientedHeight = facts.Width)
                If squarePixels Then
                    Dim sensor = CameraSensorCropTable.Lookup(facts.NormalizedMake, facts.NormalizedModel, facts.Width, facts.Height)
                    If sensor.HasValue Then sensorResult = OrientEdge(sensor.Value, facts.Flip)
                    If facts.CameraCrop.HasValue Then
                        Dim c = facts.CameraCrop.Value
                        Dim whole = facts.Width / CDbl(facts.Height)
                        Dim chosen = c.Width / CDbl(c.Height)
                        If Math.Abs(chosen - whole) / whole > CameraAspectMinDeviation Then
                            aspectResult = OrientEdge((c.Left, c.Top, facts.Width - c.Left - c.Width, facts.Height - c.Top - c.Height),
                                                      facts.Flip)
                        End If
                    End If
                End If
            End If

            SyncLock _sensorEdgeLock
                _sensorEdgePath = path
                _sensorEdgeWriteTime = writeTime
                _sensorEdge = sensorResult
                _cameraAspectEdge = aspectResult
                _sensorEdgeFullWidth = fullWidth
                _sensorEdgeFullHeight = fullHeight
            End SyncLock
            Return (sensorResult, aspectResult, fullWidth, fullHeight)
        End Function

        ''' <summary>Ein Rand in der Lage des Sensors, gedreht und gespiegelt wie die Ausgabe.</summary>
        Private Shared Function OrientEdge(s As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer),
                                           flip As Integer) As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)
            ' Zeilen (oben, unten) und Spalten (links, rechts) des Sensors, gespiegelt wie die Ausgabe.
            Dim rows = If((flip And 2) <> 0, (First:=s.Bottom, Last:=s.Top), (First:=s.Top, Last:=s.Bottom))
            Dim cols = If((flip And 1) <> 0, (First:=s.Right, Last:=s.Left), (First:=s.Left, Last:=s.Right))
            If (flip And 4) <> 0 Then Return (rows.First, cols.First, rows.Last, cols.Last)
            Return (cols.First, rows.First, cols.Last, rows.Last)
        End Function

        ''' <summary>Der Rand, den die Entwicklung nach <paramref name="wahl"/> vor jeder Geometrie
        ''' abschneidet (Sensorrand oder Format der Kamera), in Punkten des vollen Bildes; Nothing ohne.
        ''' Dieselbe Wahl wie <see cref="WithSensorEdgeCrop"/>, fuer Rechnungen, die Punkte des vollen
        ''' Bildes in Prozente des beschnittenen umrechnen (Zuschnitt auf den gemeinsamen Bereich beim
        ''' Zusammenfuegen).</summary>
        Friend Shared Function SensorEdgeCropFor(path As String, wahl As LensDataService.Wahl) As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)?
            If wahl Is Nothing OrElse Not (wahl.CropSensorEdge OrElse wahl.CropCameraAspect) Then Return Nothing
            ' Das Format der Kamera schliesst den Sensorrand ein und geht ihm deshalb vor; ohne
            ' gewaehltes Format bleibt es beim Rand der Tabelle.
            Dim edges = EdgesFor(path)
            Return If(wahl.CropCameraAspect AndAlso edges.CameraAspect.HasValue, edges.CameraAspect,
                      If(wahl.CropSensorEdge, edges.Sensor, Nothing))
        End Function

        ''' <summary>Schneidet den Sensorrand ab, wenn die Wahl es verlangt und die Kamera bekannt
        ''' ist, oder das in der Kamera gewaehlte Seitenverhaeltnis (CropCameraAspect). Laeuft HINTER dem Zwischenspeicher und VOR der Verzeichnung: der Zwischenspeicher
        ''' haelt das volle Bild, das Umschalten kostet also keinen neuen Decode, und die
        ''' Verzeichnung rechnet um die Mitte des beschnittenen Bildes, wie bei Adobe.
        '''
        ''' Eine beschnittene LibRaw-Entwicklung ist Pixel fuer Pixel der passende Ausschnitt der
        ''' vollen (gemessen an der D7000, auch bei ungeradem Versatz), deshalb genuegt es, nach
        ''' dem Decode zu schneiden, statt LibRaws cropbox zu setzen.
        '''
        ''' Bei halber Kantenlaenge (Kachel) wird der Rand halbiert und aufgerundet; ein Pixel mehr
        ''' in einer Vorschau ist besser als ein Rest des Streifens. Besitz geht an den Aufrufer;
        ''' das uebergebene Bild wird verbraucht.</summary>
        Private Shared Function WithSensorEdgeCrop(image As SKBitmap, path As String,
                                                   wahl As LensDataService.Wahl,
                                                   Optional halfSize As Boolean = False) As SKBitmap
            If image Is Nothing OrElse wahl Is Nothing OrElse Not (wahl.CropSensorEdge OrElse wahl.CropCameraAspect) Then Return image
            Dim edge = SensorEdgeCropFor(path, wahl)
            If Not edge.HasValue Then Return image
            Dim e = edge.Value
            ' Nur halbieren, was wirklich halb gross kam: Daten ohne Farbmuster (lineare DNG) liefert
            ' der Decode auch auf Anfrage in voller Groesse.
            Dim isHalf = halfSize AndAlso CLng(image.Width) * 4 < CLng(EdgesFor(path).FullWidth) * 3
            Dim scale = Function(v As Integer) If(isHalf, (v + 1) \ 2, v)
            Dim left = scale(e.Left)
            Dim top = scale(e.Top)
            Dim right = image.Width - scale(e.Right)
            Dim bottom = image.Height - scale(e.Bottom)
            If right - left < 16 OrElse bottom - top < 16 Then Return image
            Dim cropped = New SKBitmap(New SKImageInfo(right - left, bottom - top, image.ColorType, image.AlphaType, image.ColorSpace))
            If Not image.ExtractSubset(cropped, New SKRectI(left, top, right, bottom)) Then
                cropped.Dispose()
                Return image
            End If
            ' ExtractSubset teilt sich die Pixel mit dem Original; eine eigene Kopie, damit das
            ' Original freigegeben werden kann.
            Dim own = ImageProcessor.CopyBitmap(cropped)
            cropped.Dispose()
            If own Is Nothing Then Return image
            image.Dispose()
            Return own
        End Function

        ''' <summary>Die Verzeichnungsstufe auf ein frisch aus dem Zwischenspeicher geholtes Bild.
        ''' Besitz geht an den Aufrufer; das uebergebene Bild wird verbraucht.</summary>
        Private Shared Function WithDistortion(image As SKBitmap,
                                                lens As LensDataService.Korrektur) As SKBitmap
            If image Is Nothing Then Return Nothing
            If lens Is Nothing OrElse Not lens.HasDistortion Then Return image
            Dim entzerrt As SKBitmap
            Try
                entzerrt = RemoveDistortion(image, lens)
            Catch
                ' Auch beim Abbruch (RunWhileWanted) ist das uebergebene Bild verbraucht.
                image.Dispose()
                Throw
            End Try
            If entzerrt Is Nothing Then Return image
            image.Dispose()
            Return entzerrt
        End Function

        ''' <summary>Alles, was am Ergebnis der Objektivkorrektur haengt UND schon im Decode steckt,
        ''' in einer Zeichenkette - fuer den Decode-Zwischenspeicher. Die Verzeichnung fehlt hier
        ''' absichtlich: sie laeuft erst danach, siehe MitVerzeichnung.</summary>
        Private Shared Function LensKey(k As LensDataService.Korrektur) As String
            If k Is Nothing Then Return ""
            Return String.Format(Globalization.CultureInfo.InvariantCulture,
                "{0}|{1}|{2:R}|{3:R}|{4:R}|{5:R}|{6:R}|{7:R}|{8:R}|{9:R}|{10:R}|{11:R}|{12:R}|{13:R}|{14}|{15}|{16}|{17:R}|{18:R}|{19}",
                k.HasChromaticAberration, k.HasVignetting,
                k.TcaBr, k.TcaCr, k.TcaVr, k.TcaBb, k.TcaCb, k.TcaVb,
                k.NormScale, k.Vk1 + k.Vk2 * 3 + k.Vk3 * 7,
                k.ChromaticAberrationStrength, k.VignettingStrength,
                k.TcaRedFine, k.TcaBlueFine,
                KnotsKey(k.TcaRedKnots), KnotsKey(k.TcaBlueKnots),
                KnotsKey(k.VignettingKnots), k.CornerScale, k.KnotAxisScale,
                If(k.GainMaps Is Nothing, "", k.GainMaps.Key))
        End Function

        ''' <summary>Stuetzwerte des Farbquerfehlers als Teil des Schluessels: zwei Dateien mit
        ''' gleicher Formel, aber anderen Stuetzwerten, duerfen sich den Zwischenspeicher nicht teilen.</summary>
        Private Shared Function KnotsKey(knots As Double()) As String
            If knots Is Nothing Then Return ""
            Return String.Join(";", knots.Select(Function(v) v.ToString("R", Globalization.CultureInfo.InvariantCulture)))
        End Function

        ''' <summary>Die Kennlinien fuer diese Datei, sofern die Korrektur gilt. Die Verzeichnung
        ''' bleibt hier aussen vor - sie ist eine eigene Stufe hinter dem Decode.</summary>
        Private Shared Function LensCorrectionForFile(path As String,
                                                           wahl As LensDataService.Wahl) As LensDataService.Korrektur
            ' Lineares Licht kommt ohne Kamera und Objektiv; ein Profil gehoerte zu keinen Daten.
            If IsLinearLightSource(path) Then Return Nothing
            ' Eine eigene lineare DNG mit eingerechneter Korrektur: ein Profil korrigierte doppelt.
            If OwnLinearDngLensCorrected(path) Then Return Nothing
            Try
                Dim vorgabe = AppSettingsService.Load().LensCorrectionEnabled
                Dim modell = If(wahl IsNot Nothing, wahl.LensModel, "")
                Return LensDataService.Filtere(
                    LensDataService.FindCorrectionForFile(path, modell, wahl IsNot Nothing AndAlso wahl.CameraVignettingVersion <= 0,
                                                          wahl IsNot Nothing AndAlso wahl.CameraVignettingVersion < ImageAdjustments.CropModeLensVersion),
                    wahl, vorgabe)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Verzeichnung entfernen: das Bild wird so umgerechnet, dass gerade Linien wieder
        ''' gerade sind.
        '''
        ''' BEWUSST EINE EIGENE STUFE hinter dem Decode und nicht im Umsetzungsschritt: der
        ''' Farbquerfehler verschiebt Bruchteile eines Pixels und kommt mit dem dortigen Zeilenring
        ''' aus, die Verzeichnung dagegen um Dutzende Zeilen. Sie dort einzubauen hiesse, den
        ''' delikatesten Teil des Decodes umzubauen. Der Preis ist eine Interpolation im 8-Bit-Bild
        ''' statt im linearen Rohbild; bei einer reinen Geometrie-Umsetzung ist das der uebliche Weg.
        ''' Interpoliert wird nach Lanczos-3 (<see cref="SampleLanczos3"/>), nicht bilinear: das
        ''' kostete sichtbar Schaerfe.
        '''
        ''' Die Bildgroesse bleibt gleich. Das ist eine Entscheidung, keine Vereinfachung: die
        ''' Alternative waere, auf den gueltigen Bereich zu beschneiden und damit die Bildmasse zu
        ''' aendern - dann muessten Beschnitt, Masken, Objekte und Rezepte mitwandern. Genau das
        ''' soll nicht passieren, weil die Korrektur eine Anfangs-Entscheidung ist und die
        ''' Bearbeitung danach kommt. Wo die Korrektur ueber den Rand hinaus laese, wird das Bild
        ''' stattdessen gerade so weit vergroessert, dass jede Abtastung im Bild liegt
        ''' (<see cref="DistortionFillScale"/>); die Bildmasse bleiben dabei dieselben. Nur wenn eine
        ''' Kennlinie mehr als das Doppelte verlangte, greift noch das Klemmen auf den Rand.</summary>
        Public Shared Function RemoveDistortion(source As SKBitmap,
                                                    k As LensDataService.Korrektur) As SKBitmap
            If source Is Nothing OrElse k Is Nothing OrElse Not k.HasDistortion Then Return Nothing
            Dim width = source.Width, height = source.Height
            If width < 2 OrElse height < 2 Then Return Nothing
            ' VB kann keinen Span als Parameter fuehren, deshalb eine Kopie der Quelle. Bei 20 MP
            ' sind das 80 MB fuer die Dauer der Umrechnung - vertretbar, weil die Stufe nur laeuft,
            ' wenn fuer dieses Objektiv wirklich Messwerte vorliegen.
            Dim sourceStride = source.RowBytes
            Dim sourcePixels = BulkCopy.ToArray(source.GetPixels(), sourceStride * height)
            Return RemoveDistortionFromPixels(sourcePixels, sourceStride, width, height, source.AlphaType, k)
        End Function

        ''' <summary>Wie <see cref="RemoveDistortion"/>, aus einem Puffer der Quelle. Der Decode
        ''' fuellt ihn direkt aus seinem Zwischenspeicher (TakeCached). Geschrieben wird Zeile fuer
        ''' Zeile ins Ziel, ohne Ausgabepuffer von Bildgroesse.</summary>
        Private Shared Function RemoveDistortionFromPixels(sourcePixels As Byte(), sourceStride As Integer,
                                                           width As Integer, height As Integer,
                                                           alphaType As SKAlphaType,
                                                           k As LensDataService.Korrektur) As SKBitmap
            If k Is Nothing OrElse Not k.HasDistortion OrElse width < 2 OrElse height < 2 Then Return Nothing
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            ' Die Kennlinie rechnet im normierten System (r = 1 an der Mitte der langen Kante), die
            ' Bildpunkte in Pixeln - der Faktor bringt beide zusammen. Er wird mit den Massen DIESES
            ' Bildes geholt und nicht aus dem Abgleich uebernommen: der halbe Decode der Kachelbilder
            ' und jede Datei ohne Bildmasse in den Aufnahmedaten haetten dort einen Faktor daneben.
            Dim norm = LensDataService.NormScaleFor(k, width, height)
            If norm <= 0.0 Then Return Nothing
            ' Wo die Korrektur ueber den Rand hinaus liest, gibt es keine Bildpunkte. Das Bild wird
            ' deshalb gerade so weit vergroessert, dass jeder Punkt aus dem Bild kommt, wie bei den
            ' ueblichen Entwicklern. Vorher wurde dort der Rand wiederholt, und an einem
            ' kissenfoermig korrigierenden Objektiv lagen in den Ecken breite Streifen.
            Dim zoom = DistortionFillScale(k, width, height, norm)
            ' Zuerst die Karte: dieselbe Rechnung als ein Shader-Durchgang (ImageProcessor.
            ' TryRemoveDistortionOnGpu, dort steht, wie weit sie abweicht). Ohne Karte, bei einer
            ' Kennlinie, die der Shader nicht kann, oder wenn der Lauf scheitert, wie bisher hier.
            Dim inset = If(width > 4 * DistortionEdgeInset AndAlso height > 4 * DistortionEdgeInset, DistortionEdgeInset, 0)
            Dim onGpu = ImageProcessor.TryRemoveDistortionOnGpu(sourcePixels, sourceStride,
                ImageProcessor.BuildDistortionShaderValues(k, width, height, alphaType, norm, zoom, inset))
            If onGpu IsNot Nothing Then Return onGpu
            Dim target = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, alphaType))
            Dim targetPointer = target.GetPixels()
            Dim targetStride = target.RowBytes

            ' ZEILENWEISE PARALLEL. Jede Zeile schreibt ausschliesslich in ihre eigene Zeile des
            ' Ziels und liest nur aus der unveraenderlichen Quellkopie - die Zeilen sind
            ' voneinander unabhaengig, es braucht keine Sperre. Der Grund: die Schleife rechnet je
            ' Pixel eine Wurzel und ein Polynom, und bei 45 MP dauerte sie auf einem Kern so lange,
            ' dass ein Objektivwechsel spuerbar stand.
            Dim stillWanted = _stillWanted
            Dim finished = Parallel.For(0, height,
                Function() New Byte(width * 4 - 1) {},
                Function(y As Integer, state As ParallelLoopState, output As Byte()) As Byte()
                    If (y And 31) = 0 AndAlso Not StillNeeded(stillWanted) Then
                        state.Stop()
                        Return output
                    End If
                    Dim dy = (y - cy) / zoom
                    Dim z = 0
                    For x = 0 To width - 1
                        Dim dx = (x - cx) / zoom
                        Dim rPix = Math.Sqrt(dx * dx + dy * dy)
                        Dim sx = cx, sy = cy
                        If rPix > 0.0 Then
                            ' Die Kennlinie bildet den KORRIGIERTEN Radius auf den VERZEICHNETEN ab.
                            ' Das sieht verkehrt herum aus, ist aber genau richtig: gerechnet wird vom
                            ' fertigen Zielbild rueckwaerts, um in der Quelle nachzuschlagen.
                            Dim rNorm = rPix * norm
                            Dim rVerz = LensDataService.DistortionRadius(k, rNorm)
                            Dim factor = rVerz / rNorm
                            sx = cx + dx * factor
                            sy = cy + dy * factor
                        End If
                        SampleLanczos3(sourcePixels, width, height, sourceStride, sx, sy, output, z)
                        z += 4
                    Next
                    Marshal.Copy(output, 0, IntPtr.Add(targetPointer, y * targetStride), output.Length)
                    Return output
                End Function,
                Sub(output As Byte())
                End Sub)
            If Not finished.IsCompleted Then
                target.Dispose()
                Throw New OperationCanceledException()
            End If
            Return target
        End Function

        ''' <summary>Der Faktor (mindestens 1), um den das entzerrte Bild vergroessert werden muss,
        ''' damit keine Abtastung ausserhalb der Quelle landet.
        '''
        ''' Gemessen wird am Rand des Zielbilds, dort liegen die weitesten Abtastungen: je Kante 256
        ''' Punkte, die Ecken eingeschlossen. Fuer einen Probefaktor wird jeder Randpunkt so
        ''' zurueckgerechnet wie in der Umrechnung selbst; liegt einer ausserhalb, ist der Faktor zu
        ''' klein. Die Abbildung ist entlang jedes Strahls monoton, also findet eine Halbierungssuche
        ''' den kleinsten passenden Faktor. Eine tonnenfoermige Korrektur liest ohnehin innen und
        ''' bleibt bei 1. Gedeckelt bei 2: mehr waere eine kaputte Kennlinie, kein Rand.</summary>
        Friend Shared Function DistortionFillScale(k As LensDataService.Korrektur, width As Integer, height As Integer,
                                                   norm As Double) As Double
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            Dim inset = If(width > 4 * DistortionEdgeInset AndAlso height > 4 * DistortionEdgeInset, DistortionEdgeInset, 0)
            Dim minX = CDbl(inset), maxX = width - 1.001 - inset
            Dim minY = CDbl(inset), maxY = height - 1.001 - inset

            Const Steps As Integer = 256
            Dim border As New List(Of (X As Double, Y As Double))()
            For i = 0 To Steps
                Dim t = i / CDbl(Steps)
                border.Add((t * (width - 1), 0.0))
                border.Add((t * (width - 1), height - 1.0))
                border.Add((0.0, t * (height - 1)))
                border.Add((width - 1.0, t * (height - 1)))
            Next

            Dim fits = Function(zoom As Double) As Boolean
                           For Each p In border
                               Dim dx = (p.X - cx) / zoom, dy = (p.Y - cy) / zoom
                               Dim rPix = Math.Sqrt(dx * dx + dy * dy)
                               If rPix <= 0.0 Then Continue For
                               Dim rNorm = rPix * norm
                               Dim factor = LensDataService.DistortionRadius(k, rNorm) / rNorm
                               Dim sx = cx + dx * factor, sy = cy + dy * factor
                               If sx < minX OrElse sx > maxX OrElse sy < minY OrElse sy > maxY Then Return False
                           Next
                           Return True
                       End Function

            If fits(1.0) Then Return 1.0
            Const MaxZoom As Double = 2.0
            If Not fits(MaxZoom) Then Return 1.0
            Dim lo = 1.0, hi = MaxZoom
            For iteration = 1 To 40
                Dim mid = (lo + hi) / 2.0
                If fits(mid) Then hi = mid Else lo = mid
            Next
            Return hi
        End Function

        ''' <summary>Wie weit innerhalb des Bildes die Abtastung der Verzeichnung spaetestens
        ''' haengen bleibt. Der AEUSSERSTE Ring eines entwickelten RAW ist unzuverlaessig: dort
        ''' fehlt dem Demosaic die Nachbarschaft, und libraw liefert am Bildeck einzelne
        ''' Ausfallpixel (an einem Fuji-RAW gemessen reines Gruen in 0,0). Beim Klemmen wird genau
        ''' dieser Punkt ueber die ganze Ecke verteilt - am gemessenen Bild ein gruener Block von
        ''' rund 90 x 60 Pixeln. Zwei Pixel weiter innen ist der Wert brauchbar, und die zwei
        ''' Pixel fehlen an einer 6000 Pixel breiten Kante nirgends.</summary>
        Private Const DistortionEdgeInset As Integer = 2

        ''' <summary>Ein Bgra-Pixel aus der Quelle ziehen, nach Lanczos-3 (6 x 6 Punkte). Ausserhalb
        ''' wird auf den Rand geklemmt. Das ist nur noch die Absicherung: DistortionFillScale
        ''' vergroessert das Bild so, dass keine Abtastung mehr hinausgeht. Greift sie nicht
        ''' (Kennlinie jenseits des Deckels), ist ein geklemmter Streifen unauffaelliger als ein
        ''' schwarzer.
        '''
        ''' NICHT BILINEAR: die Entzerrung vergroessert das ganze Bild um ein, zwei Prozent, fast
        ''' jeder Punkt landet also zwischen den Quellpunkten, und dort entscheidet der Interpolator
        ''' ueber die feinste Zeichnung. Bilinear haelt ueber 70 % der Nyquist-Frequenz rechnerisch
        ''' 38 % der Leistung, Catmull-Rom 56 %, Lanczos-3 65 %; zwischen 50 und 70 % sind es 57, 80
        ''' und 97 %. An einer R6 mit RF-Objektiv waren Haare bilinear sichtbar weich. Lanczos
        ''' schwingt an harten Kanten leicht ueber: geklemmt wird auf 0 bis 255, die Farbe bei
        ''' vormultipliziertem Alpha zusaetzlich auf die Deckung.</summary>
        Private Shared Sub SampleLanczos3(source As Byte(), width As Integer, height As Integer,
                                          stride As Integer, sx As Double, sy As Double,
                                          target As Byte(), targetOffset As Integer)
            ' Der Rand wird um DistortionEdgeInset nach innen gezogen, solange das Bild dafuer
            ' gross genug ist - bei einem winzigen Bild bleibt es beim Bildrand selbst.
            Dim inset = If(width > 4 * DistortionEdgeInset AndAlso height > 4 * DistortionEdgeInset,
                           DistortionEdgeInset, 0)
            If sx < inset Then sx = inset
            If sy < inset Then sy = inset
            If sx > width - 1.001 - inset Then sx = width - 1.001 - inset
            If sy > height - 1.001 - inset Then sy = height - 1.001 - inset
            ' Die Stuetzpunkte reichen zwei Punkte vor und drei hinter die Abtastung, also auch in
            ' den aeussersten Ring, den der Einzug fernhalten soll. Sie werden deshalb selbst
            ' geklemmt: mit Einzug auf den zweiten Ring, sonst auf den Bildrand.
            Dim ring = If(inset > 0, 1, 0)
            Dim maxX = width - 1 - ring, maxY = height - 1 - ring
            Dim x0 = CInt(Math.Floor(sx)), y0 = CInt(Math.Floor(sy))
            Dim tableX = CInt(Math.Round((sx - x0) * LanczosSteps)) * 6
            Dim tableY = CInt(Math.Round((sy - y0) * LanczosSteps)) * 6
            Dim weights = LanczosWeights
            Dim b = 0.0, g = 0.0, r = 0.0, a = 0.0
            For j = 0 To 5
                Dim yy = Math.Min(maxY, Math.Max(ring, y0 - 2 + j))
                Dim row = yy * stride
                Dim wy = weights(tableY + j)
                For i = 0 To 5
                    Dim xx = Math.Min(maxX, Math.Max(ring, x0 - 2 + i))
                    Dim o = row + xx * 4
                    Dim w = wy * weights(tableX + i)
                    b += source(o) * w
                    g += source(o + 1) * w
                    r += source(o + 2) * w
                    a += source(o + 3) * w
                Next
            Next
            ' Vormultipliziert darf keine Farbe ueber der Deckung liegen; deckend ist das 255 und
            ' aendert nichts.
            a = Math.Min(255.0, Math.Max(0.0, a))
            target(targetOffset) = CByte(Math.Round(Math.Min(a, Math.Max(0.0, b))))
            target(targetOffset + 1) = CByte(Math.Round(Math.Min(a, Math.Max(0.0, g))))
            target(targetOffset + 2) = CByte(Math.Round(Math.Min(a, Math.Max(0.0, r))))
            target(targetOffset + 3) = CByte(Math.Round(a))
        End Sub

        ''' <summary>Stufen je Bildpunkt, in denen die Gewichte von Lanczos-3 vorliegen. Ein 1024stel
        ''' Bildpunkt Lagefehler ist unsichtbar und erspart je Abtastung zwoelf Sinuswerte.</summary>
        Private Const LanczosSteps As Integer = 1024

        ''' <summary>Die sechs Gewichte von Lanczos-3 je Stufe des Bruchteils t (0 bis 1), fuer die
        ''' Stuetzpunkte t+2, t+1, t, t-1, t-2, t-3 Bildpunkte vor der Abtastung, auf die Summe 1
        ''' gebracht: (LanczosSteps + 1) mal 6 Werte, Stufe s bei Index s * 6.</summary>
        Private Shared ReadOnly LanczosWeights As Double() = BuildLanczosWeights()

        Private Shared Function BuildLanczosWeights() As Double()
            Dim table = New Double((LanczosSteps + 1) * 6 - 1) {}
            For s = 0 To LanczosSteps
                Dim t = s / CDbl(LanczosSteps)
                Dim sum = 0.0
                For i = 0 To 5
                    Dim d = Math.Abs(t - (i - 2))
                    Dim w = 0.0
                    If d < 0.000001 Then
                        w = 1.0
                    ElseIf d < 3.0 Then
                        Dim px = Math.PI * d
                        w = 3.0 * Math.Sin(px) * Math.Sin(px / 3.0) / (px * px)
                    End If
                    table(s * 6 + i) = w
                    sum += w
                Next
                For i = 0 To 5
                    table(s * 6 + i) /= sum
                Next
            Next
            Return table
        End Function

        ''' <summary>Maße des fertigen Decodes - nur wenn der Cache sie schon kennt (kein Demosaic
        ''' nur für eine Größenabfrage; die billigen Pfade bleiben billig und fallen sonst auf die
        ''' eingebettete Vorschau zurück, deren Maße bei modernen Kameras übereinstimmen).</summary>
        Public Shared Function TryGetCachedSize(path As String) As (Width As Integer, Height As Integer)
            If String.IsNullOrWhiteSpace(path) Then Return (0, 0)
            Try
                SyncLock _cacheLock
                    If Cache.Bitmap IsNot Nothing AndAlso
                       String.Equals(Cache.Path, path, StringComparison.Ordinal) AndAlso
                       Cache.WriteTime = File.GetLastWriteTimeUtc(path) Then
                        Return (Cache.Bitmap.Width, Cache.Bitmap.Height)
                    End If
                End SyncLock
            Catch
            End Try
            Return (0, 0)
        End Function

        ''' <summary>Die Aufnahmedaten, die LibRaw beim Oeffnen selbst aus der Datei liest. Alle
        ''' Felder sind leer oder null, wenn die Datei sie nicht traegt.</summary>
        Public NotInheritable Class FileMetadata
            Public Property Make As String = ""
            Public Property Model As String = ""
            ''' <summary>Hersteller und Modell, wie LibRaw sie selbst vereinheitlicht. Sie stehen
            ''' naeher an der Schreibweise der Modellliste als die Felder aus der Datei: dort steht
            ''' bei Nikon "NIKON CORPORATION" und bei Kodak "EASTMAN KODAK COMPANY". Leer, wenn die
            ''' Fassung der Bibliothek sie nicht traegt.</summary>
            Public Property NormalizedMake As String = ""
            Public Property NormalizedModel As String = ""
            Public Property Taken As DateTime?
            Public Property Iso As Double
            Public Property Aperture As Double
            Public Property ShutterSeconds As Double
            Public Property FocalLengthMm As Double
            ''' Die Masse des SICHTBAREN Bildes.
            Public Property Width As Integer
            Public Property Height As Integer
            ''' Die Masse des ganzen Sensorrahmens, also einschliesslich des abgedeckten Randes.
            ''' Sie sind immer groesser als die des sichtbaren Bildes; gebraucht werden sie, um eine
            ''' als Vorschau ausgegebene Sensoraufnahme zu erkennen (siehe RawPreviewService).
            Public Property RawFrameWidth As Integer
            Public Property RawFrameHeight As Integer
            ''' Die Masse des fertig entwickelten Bildes: sichtbares Bild, gedreht nach dem
            ''' Kamera-Flip und gestreckt nach dem Seitenverhaeltnis der Bildpunkte, so wie der
            ''' Decode es ausgibt. 0, wenn sich der Aufbau der Struktur nicht bestaetigen liess.
            Public Property OrientedWidth As Integer
            Public Property OrientedHeight As Integer
            ''' LibRaws Flip (0 bis 7, Bit 4 vertauscht die Achsen), -1 wenn sich der Aufbau der
            ''' Struktur nicht bestaetigen liess. Gebraucht fuer den Sensorrand, der in der
            ''' ungedrehten Lage zaehlt.
            Public Property Flip As Integer = -1
            ''' Der Ausschnitt, den die Kamera selbst in die Datei schreibt (LibRaws
            ''' raw_inset_crops[0]), in der ungedrehten Lage und bezogen auf das sichtbare Bild.
            ''' Panasonic schreibt dort das gewaehlte Seitenverhaeltnis (3:2, 16:9, 1:1 auf dem
            ''' 4:3-Sensor), Fujifilm und Olympus auf eigenem Weg (ReadCameraCrop). Nothing, wenn
            ''' die Datei keinen traegt oder sich der Aufbau der Struktur nicht bestaetigen liess.
            Public Property CameraCrop As (Left As Integer, Top As Integer, Width As Integer, Height As Integer)?
            ''' Der Dekoder, den LibRaw fuer die Datei gewaehlt hat, ohne die Klammern
            ''' ("nikon_he_load_raw"). Leer, wenn die Bibliothek ihn nicht nennt.
            Public Property DecoderName As String = ""
            ''' LibRaw kennt die Datei, hat fuer ihre Rohdaten aber keinen Dekoder
            ''' (LIBRAW_DECODER_UNSUPPORTED_FORMAT): unpack scheitert, es bleibt die Vorschau.
            Public Property DecoderUnsupported As Boolean
        End Class

        ''' <summary>LIBRAW_DECODER_UNSUPPORTED_FORMAT aus libraw_const.h.</summary>
        Private Const LibRawDecoderUnsupportedFormat As UInteger = 1UI << 14

        ''' <summary>Eine NEF in Nikons Format High Efficiency (HE oder HE*), deren Rohdaten die
        ''' geladene LibRaw nicht entwickelt.
        '''
        ''' FerrumPix liefert LibRaw ohne den Dekoder fuer dieses Format aus, solange die Patentlage
        ''' ungeklaert ist (nikon-he-off.patch im Build-Repo). LibRaw erkennt die Datei weiter, waehlt
        ''' nikon_he_load_raw und meldet ihn als nicht unterstuetzt; unpack liefert
        ''' LIBRAW_FILE_UNSUPPORTED, und der Decode faellt auf die eingebettete Vorschau zurueck. Diese
        ''' Abfrage sagt dem Editor, dass er dazu erklaeren soll, warum. Eine LibRaw mit Dekoder
        ''' liefert False.
        '''
        ''' ZWEI WEGE. Waehlt LibRaw nikon_he_load_raw, entscheidet ihr Merkmal. Sonst zaehlt Nikons
        ''' eigene Angabe NEFCompression (Makernote 0x0093, 13 HE, 14 HE*): LibRaw erkennt HE nur an
        ''' einer festen Modellliste, die Z5_2C fehlt dort, und eine aeltere LibRaw kennt das Format
        ''' gar nicht. Beide nehmen dann nikon_load_raw, melden einen Datenfehler, und der Decode
        ''' zeigt ebenfalls die Vorschau (UnpackChecked).</summary>
        Public Shared Function IsUndecodableNikonHighEfficiency(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            If Not String.Equals(System.IO.Path.GetExtension(path), ".nef", StringComparison.OrdinalIgnoreCase) AndAlso
               Not String.Equals(System.IO.Path.GetExtension(path), ".nrw", StringComparison.OrdinalIgnoreCase) Then Return False
            Dim facts = ReadFileMetadata(path)
            If facts IsNot Nothing AndAlso String.Equals(facts.DecoderName, "nikon_he_load_raw", StringComparison.Ordinal) Then
                Return facts.DecoderUnsupported
            End If
            Dim compression = NikonNefCompression(path)
            Return compression = 13 OrElse compression = 14
        End Function

        ''' <summary>Nikons Makernote-Feld NEFCompression (0x0093), 0 wenn die Datei es nicht traegt
        ''' oder nicht lesbar ist.</summary>
        Private Shared Function NikonNefCompression(path As String) As Integer
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path)
                Dim nikon = directories.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.NikonType2MakernoteDirectory)().FirstOrDefault()
                Dim value As Integer
                If nikon IsNot Nothing AndAlso MetadataExtractor.DirectoryExtensions.TryGetInt32(nikon, &H93, value) Then Return value
            Catch
            End Try
            Return 0
        End Function

        ' Der Aufbau der beiden Strukturen, gegen libraw_types.h. Gelesen wird an festen Versaetzen,
        ' weil die C-Schnittstelle nur einen Zeiger auf die Struktur herausgibt und keine
        ' Einzelabfragen dafuer kennt.
        '
        '   libraw_iparams_t:   guard[4] make[64] model[64] software[64] normalized_make[64] ...
        '   libraw_imgother_t:  iso_speed shutter aperture focal_len (je Single), timestamp (time_t)
        Private Const IparamsMakeOffset As Integer = 4
        Private Const IparamsModelOffset As Integer = 68
        Private Const IparamsNormalizedMakeOffset As Integer = 196
        Private Const IparamsNormalizedModelOffset As Integer = 260
        Private Const IparamsTextLength As Integer = 64
        Private Const ImgOtherIsoOffset As Integer = 0
        Private Const ImgOtherShutterOffset As Integer = 4
        Private Const ImgOtherApertureOffset As Integer = 8
        Private Const ImgOtherFocalOffset As Integer = 12
        Private Const ImgOtherTimestampOffset As Integer = 16

        ''' <summary>Aufnahmedaten aus der RAW-Datei, gelesen von LibRaw selbst.
        '''
        ''' WOFUER: fuenf Containerarten bringen unserem Metadatenleser gar nichts bei - CIFF von
        ''' Canon (.crw), Minoltas .mrw, die alten .raw von Leica, Panasonic und Kodak sowie .mos
        ''' von Leaf. Gemessen an einem Bestand von 464 RAW-Dateien betrifft das 71 Dateien: ohne
        ''' Kamera, ohne Aufnahmezeit und ohne Bildmasse fallen sie aus Zeitleiste, Sortierung und
        ''' jedem Filter heraus. LibRaw liest all das beim Oeffnen ohnehin.
        '''
        ''' KEIN Decode, nur open_file - dieselbe Groessenordnung wie ReadCameraColorFacts, unter
        ''' einer Millisekunde je Datei, ohne den Decode-Zwischenspeicher anzufassen.
        '''
        ''' WARUM DAS TROTZ DER FESTEN VERSAETZE VERTRETBAR IST: die Werte lassen sich PRUEFEN. Ein
        ''' Herstellername ist druckbarer Text, ein Zeitstempel liegt zwischen 1990 und heute, ein
        ''' ISO-Wert in einem bekannten Bereich. Zusaetzlich wird ein ZWEITES Textfeld 192 Byte
        ''' weiter gelesen (normalized_make); ein verschobener Aufbau liefert nicht an beiden
        ''' Stellen zufaellig plausiblen Text. Schlaegt die Pruefung fehl, gibt es Nothing und es
        ''' bleibt bei dem, was aus den Aufnahmedaten kommt - kein falscher Wert, sondern keiner.
        ''' Genau daran scheitert der Schwarzpunkt (siehe OFFENE_PUNKTE.md): den koennte man nicht
        ''' pruefen, ein verschobener Aufbau schriebe dort still einen falschen Wert ins Bild.</summary>
        Public Shared Function ReadFileMetadata(path As String) As FileMetadata
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            ' Lineares Licht: nur die Masse aus dem eigenen Leser, keine Kamera (LibRaw kennt das
            ' Format nicht und soll die Datei gar nicht erst oeffnen).
            If IsLinearLightSource(path) Then Return LinearLightMetadata(path)
            If Not IsAvailable Then Return Nothing
            If _getIparams Is Nothing OrElse _getImgOther Is Nothing Then Return Nothing
            Dim result As FileMetadata
            If Not _reentrant Then
                SyncLock _nativeLock
                    result = ReadFileMetadataCore(path)
                End SyncLock
            Else
                result = ReadFileMetadataCore(path)
            End If
            CompleteIso(result, path)
            Return result
        End Function

        ''' <summary>LibRaw liest die vier Byte breiten ISO-Felder nur bei einigen Herstellern; bei den
        ''' uebrigen bleibt es an der Obergrenze des gewohnten Felds stehen (ExifService.ReadExtendedIso).</summary>
        Private Shared Sub CompleteIso(facts As FileMetadata, path As String)
            If facts Is Nothing OrElse facts.Iso <> ExifService.IsoFieldLimit Then Return
            Try
                Dim extended = ExifService.ReadExtendedIso(ExifService.ReadMetadataDirectories(path))
                If extended.Value > 0 Then facts.Iso = extended.Value
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.CompleteIso", ex)
            End Try
        End Sub

        Private Shared Function ReadFileMetadataCore(path As String) As FileMetadata
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                ApplyOwnLinearDngCamera(handle, path)

                Dim iparams = _getIparams(handle)
                If iparams = IntPtr.Zero Then Return Nothing
                Dim make = FixedText(iparams, IparamsMakeOffset)
                Dim model = FixedText(iparams, IparamsModelOffset)
                ' Die Aufbaupruefung: zwei Textfelder, 192 Byte auseinander.
                Dim normalizedMake = FixedText(iparams, IparamsNormalizedMakeOffset)
                If Not IsPlausibleText(make) OrElse Not IsPlausibleText(normalizedMake) Then
                    DiagnosticLogService.LogAlways("RawDecodeService.ReadFileMetadata",
                        "Die Aufnahmedaten von libraw sehen nicht wie Text aus - der Aufbau der " &
                        "Struktur passt nicht zu dieser Fassung. Es bleibt beim Metadatenleser.")
                    Return Nothing
                End If

                Dim normalizedModel = FixedText(iparams, IparamsNormalizedModelOffset)
                Dim result = New FileMetadata With {
                    .Make = make,
                    .Model = If(IsPlausibleText(model), model, ""),
                    .NormalizedMake = normalizedMake,
                    .NormalizedModel = If(IsPlausibleText(normalizedModel), normalizedModel, "")
                }

                Dim other = _getImgOther(handle)
                If other <> IntPtr.Zero Then
                    result.Iso = InRange(ReadSingle(other, ImgOtherIsoOffset), 1.0, 10000000.0)
                    result.ShutterSeconds = InRange(ReadSingle(other, ImgOtherShutterOffset), 0.000001, 7200.0)
                    result.Aperture = InRange(ReadSingle(other, ImgOtherApertureOffset), 0.4, 99.0)
                    result.FocalLengthMm = InRange(ReadSingle(other, ImgOtherFocalOffset), 0.5, 3000.0)
                    result.Taken = PlausibleTimestamp(Marshal.ReadInt64(other, ImgOtherTimestampOffset))
                End If

                ' Die Bildmasse stehen nach open_file bereit und sind die des SICHTBAREN Bildes,
                ' ungedreht - dieselbe Zaehlweise, die auch die Aufnahmedaten anderer Formate
                ' melden.
                If _getIwidth IsNot Nothing AndAlso _getIheight IsNot Nothing Then
                    Dim width = _getIwidth(handle)
                    Dim height = _getIheight(handle)
                    If width > 1 AndAlso height > 1 AndAlso width < 200000 AndAlso height < 200000 Then
                        result.Width = width
                        result.Height = height
                    End If
                End If
                If _getRawWidth IsNot Nothing AndAlso _getRawHeight IsNot Nothing Then
                    Dim frameWidth = _getRawWidth(handle)
                    Dim frameHeight = _getRawHeight(handle)
                    If frameWidth > 1 AndAlso frameHeight > 1 AndAlso
                       frameWidth < 200000 AndAlso frameHeight < 200000 Then
                        result.RawFrameWidth = frameWidth
                        result.RawFrameHeight = frameHeight
                    End If
                End If
                Dim oriented = ReadOrientedSize(handle, result, path)
                result.OrientedWidth = oriented.Width
                result.OrientedHeight = oriented.Height

                ' Der gewaehlte Dekoder und ob LibRaw ihn als nicht unterstuetzt fuehrt
                ' (IsUndecodableNikonHighEfficiency). Fehlt der Export, bleiben beide leer.
                If _getDecoderInfo IsNot Nothing Then
                    Dim info As DecoderInfo
                    If _getDecoderInfo(handle, info) = 0 AndAlso info.Name <> IntPtr.Zero Then
                        Dim decoder = If(Marshal.PtrToStringAnsi(info.Name), "").Trim()
                        If decoder.EndsWith("()", StringComparison.Ordinal) Then decoder = decoder.Substring(0, decoder.Length - 2)
                        If IsPlausibleText(decoder) Then result.DecoderName = decoder
                        result.DecoderUnsupported = (info.Flags And LibRawDecoderUnsupportedFormat) <> 0UI
                    End If
                End If

                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.ReadFileMetadata", ex)
                Return Nothing
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Die Masse, die der Decode ausgeben wird, ohne ihn laufen zu lassen.
        '''
        ''' WOFUER: Infopanel und Betrachter brauchen die Masse eines RAWs sofort. Ohne fertigen
        ''' Decode kamen sie aus der eingebetteten Vorschau, und die ist bei vielen Kameras kleiner
        ''' (ARW: 1616 x 1080). Beim schnellen Blaettern stand deshalb mal die eine, mal die andere
        ''' Groesse im Panel, und der Betrachter schrieb sie in den Katalog.
        '''
        ''' Drehung und Streckung stehen nur in der Struktur, die C-Schnittstelle hat keinen Getter
        ''' dafuer. Gelesen wird an festen Versaetzen, aber erst, nachdem vier Felder desselben
        ''' Blocks mit den Gettern der Bibliothek uebereinstimmen. Passt das nicht, kommt (0, 0) und
        ''' der Aufrufer bleibt bei seinem bisherigen Weg - keine falsche Groesse, sondern keine.</summary>
        Private Shared Function ReadOrientedSize(handle As IntPtr, facts As FileMetadata, path As String) As (Width As Integer, Height As Integer)
            If facts.Width <= 1 OrElse facts.Height <= 1 OrElse facts.RawFrameWidth <= 1 Then Return (0, 0)
            ' Fujis SuperCCD liegt um 45 Grad gedreht auf dem Sensor; der Decode dreht ihn zurueck,
            ' und die Masse dafuer stehen nur in LibRaws Innerem (fuji_width). Erkennbar ist er am
            ' fast quadratischen Rahmen (S5000: 2500 x 2499, entwickelt 2012 x 1521). Dort keine
            ' Angabe statt einer falschen.
            If facts.Make.StartsWith("FUJI", StringComparison.OrdinalIgnoreCase) AndAlso
               Math.Abs(facts.Width - facts.Height) < Math.Max(facts.Width, facts.Height) \ 10 Then
                Return (0, 0)
            End If
            If (Marshal.ReadInt16(handle, SizesIwidthOffset) And &HFFFF) <> facts.Width OrElse
               (Marshal.ReadInt16(handle, SizesIheightOffset) And &HFFFF) <> facts.Height OrElse
               (Marshal.ReadInt16(handle, SizesRawWidthOffset) And &HFFFF) <> facts.RawFrameWidth OrElse
               (Marshal.ReadInt16(handle, SizesRawHeightOffset) And &HFFFF) <> facts.RawFrameHeight Then
                Return (0, 0)
            End If

            Dim width As Double = facts.Width
            Dim height As Double = facts.Height
            ' Dieselbe Streckung wie LibRaws stretch(): unter 1 wird die Hoehe groesser, sonst die Breite.
            Dim aspect = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(handle, SizesPixelAspectOffset))
            If Double.IsNaN(aspect) OrElse aspect < 0.25 OrElse aspect > 4.0 Then Return (0, 0)
            If Math.Abs(aspect - 1.0) > 0.000001 Then
                If aspect < 1.0 Then height = Math.Floor(height / aspect + 0.5) Else width = Math.Floor(width * aspect + 0.5)
            End If
            Dim flip = Marshal.ReadInt32(handle, SizesFlipOffset)
            If flip < 0 OrElse flip > 7 Then Return (0, 0)
            facts.Flip = flip
            facts.CameraCrop = ReadCameraCrop(handle, facts.Width, facts.Height, path, facts.Make)
            ' Bit 4 ist das Vertauschen der Achsen: 5 und 6 sind die Hochkant-Drehungen.
            If (flip And 4) <> 0 Then Return (CInt(height), CInt(width))
            Return (CInt(width), CInt(height))
        End Function

        ''' <summary>Der Ausschnitt der Kamera, oder Nothing. Gelesen erst, nachdem ReadOrientedSize
        ''' den Aufbau des Blocks gegen die Getter bestaetigt hat, und nur angenommen, wenn er ganz
        ''' im sichtbaren Bild liegt und nicht winzig ist.
        '''
        ''' Ausser bei Fujifilm und Olympus ist das raw_inset_crops[0], so wie es dasteht (Panasonic schreibt
        ''' dort das gewaehlte Format). Bei einer RAF steht in [0] immer der 3:2-Rahmen
        ''' (RawImageCropTopLeft, RawImageCroppedSize); das gewaehlte Format traegt die Datei nur
        ''' als Verhaeltnis in RawImageAspectRatio (0x115). LibRaw schneidet daraus [1] mittig in
        ''' [0], kennt aber nur 3:2, 4:3, 16:9 und 1:1. Deshalb gilt bei einer RAF [1], wenn
        ''' gesetzt, sonst der Ausschnitt, den <see cref="CenteredAspectCrop"/> nach derselben
        ''' Regel aus 0x115 schneidet (5:4 der X-T50). Beide zaehlen im Rahmen der Rohdaten,
        ''' nicht im sichtbaren Bild: der Rand der Rohdaten (top_margin, left_margin) wird
        ''' abgezogen (X-T50: [0] beginnt bei Zeile 24 der Rohdaten, sichtbar bei 18).
        '''
        ''' Bei einer ORF steht in [0] ebenfalls immer der ganze Rahmen, hier 4:3 (Herstellerfelder
        ''' 0x0612 bis 0x0615); das gewaehlte Format traegt 0x1112, und LibRaw schneidet daraus [1].
        ''' Deshalb gilt dort [1], wenn gesetzt, sonst [0]. Ohne Abzug: die Raender der Rohdaten sind
        ''' bei jeder ORF des Bestands 0, und das eingebettete JPEG (immer der ganze Rahmen) liegt
        ''' genau auf [0]. Die Kamera nennt das Format auch als AspectFrame (0x1113), um bis zu sieben
        ''' Zeilen hoeher als [1]; die Vorschau zeigt das Format nicht und kann das nicht entscheiden.
        '''
        ''' Bei den anderen Herstellern bleibt es bewusst beim bisherigen Weg ohne Abzug; am
        ''' Bestand aendert sich dadurch nur das Ergebnis der RAFs mit anderem Format.</summary>
        Private Shared Function ReadCameraCrop(handle As IntPtr, width As Integer, height As Integer, path As String, make As String) As (Left As Integer, Top As Integer, Width As Integer, Height As Integer)?
            Dim chosen = ReadInsetCrop(handle, 0)
            Dim fujifilmAspect As Double
            If IsFujifilmRaw(path, fujifilmAspect) Then
                Dim second = ReadInsetCrop(handle, 1)
                If second.HasValue Then
                    chosen = second
                ElseIf chosen.HasValue AndAlso fujifilmAspect > 0 Then
                    chosen = CenteredAspectCrop(chosen.Value, fujifilmAspect)
                End If
                If Not chosen.HasValue Then Return Nothing
                Dim topMargin = Marshal.ReadInt16(handle, SizesTopMarginOffset) And &HFFFF
                Dim leftMargin = Marshal.ReadInt16(handle, SizesLeftMarginOffset) And &HFFFF
                Dim c = chosen.Value
                chosen = (c.Left - leftMargin, c.Top - topMargin, c.Width, c.Height)
            ElseIf IsOlympusRaw(path, make) Then
                Dim second = ReadInsetCrop(handle, 1)
                If second.HasValue Then chosen = second
            End If
            If Not chosen.HasValue Then Return Nothing
            Dim crop = chosen.Value
            If crop.Left < 0 OrElse crop.Top < 0 Then Return Nothing
            If crop.Width < width \ 4 OrElse crop.Height < height \ 4 Then Return Nothing
            If crop.Left + crop.Width > width OrElse crop.Top + crop.Height > height Then Return Nothing
            Return crop
        End Function

        ''' <summary>Eine ORF von Olympus oder OM System, nach Name und Hersteller. Beides, damit genau
        ''' die Dateien das gewaehlte Format bekommen, deren aeltere Rezepte beim Lesen geschuetzt
        ''' sind (RawSidecarService.KeepFullFrameOfEarlierRecipe fragt nach dem Namen).</summary>
        Private Shared Function IsOlympusRaw(path As String, make As String) As Boolean
            If Not HasOlympusRawName(path) OrElse make Is Nothing Then Return False
            Return make.StartsWith("OLYMPUS", StringComparison.OrdinalIgnoreCase) OrElse
                   make.StartsWith("OM Digital", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>raw_inset_crops[index] im Rahmen der Rohdaten, oder Nothing, wenn LibRaw ihn
        ''' nicht gesetzt hat (0xFFFF als Lage, wie nach dem Start) oder er leer ist.</summary>
        Private Shared Function ReadInsetCrop(handle As IntPtr, index As Integer) As (Left As Integer, Top As Integer, Width As Integer, Height As Integer)?
            Dim offset = SizesInsetCropOffset + index * SizesInsetCropSize
            Dim left = Marshal.ReadInt16(handle, offset) And &HFFFF
            Dim top = Marshal.ReadInt16(handle, offset + 2) And &HFFFF
            Dim cropWidth = Marshal.ReadInt16(handle, offset + 4) And &HFFFF
            Dim cropHeight = Marshal.ReadInt16(handle, offset + 6) And &HFFFF
            If left = &HFFFF OrElse top = &HFFFF OrElse cropWidth = 0 OrElse cropHeight = 0 Then Return Nothing
            Return (left, top, cropWidth, cropHeight)
        End Function

        ''' <summary>Der Ausschnitt im Verhaeltnis aspect (Breite durch Hoehe), mittig in frame, nach
        ''' LibRaws Regel fuer raw_inset_crops[1] (utils/open.cpp): weicht frame um nicht mehr als
        ''' 2 Prozent ab, bleibt frame; ist das Format breiter, fallen oben und unten gleich viele
        ''' Zeilen weg, sonst links und rechts gleich viele Spalten.</summary>
        Private Shared Function CenteredAspectCrop(frame As (Left As Integer, Top As Integer, Width As Integer, Height As Integer),
                                                   aspect As Double) As (Left As Integer, Top As Integer, Width As Integer, Height As Integer)
            Dim frameAspect = frame.Width / CDbl(frame.Height)
            Dim ratio = frameAspect / aspect
            If ratio >= 0.98 AndAlso ratio <= 1.02 Then Return frame
            If aspect > frameAspect Then
                Dim newHeight = CInt(Math.Floor(frame.Width / aspect))
                Return (frame.Left, frame.Top + (frame.Height - newHeight) \ 2, frame.Width, newHeight)
            End If
            Dim newWidth = CInt(Math.Floor(frame.Height * aspect))
            Return (frame.Left + (frame.Width - newWidth) \ 2, frame.Top, newWidth, frame.Height)
        End Function

        ''' <summary>True bei einer RAF; aspect ist dann das gewaehlte Format aus RawImageAspectRatio
        ''' (0x115 im Verzeichnis des RAF-Kopfes, Hoehe vor Breite) als Breite durch Hoehe, auf
        ''' Tausendstel abgeschnitten wie LibRaws raw_aspect, oder 0, wenn das Feld fehlt.</summary>
        Private Shared Function IsFujifilmRaw(path As String, ByRef aspect As Double) As Boolean
            aspect = 0
            Dim value As Byte() = Nothing
            If Not TryReadRafHeaderEntry(path, RafAspectRatioTag, value) Then Return False
            If value IsNot Nothing AndAlso value.Length >= 4 Then
                Dim h = (CInt(value(0)) << 8) Or CInt(value(1))
                Dim w = (CInt(value(2)) << 8) Or CInt(value(3))
                If h > 0 AndAlso w > 0 Then aspect = ((1000 * w) \ h) / 1000.0
            End If
            Return True
        End Function

        ''' <summary>Ein Eintrag aus dem Verzeichnis des RAF-Kopfes. True bei einer RAF; value ist dann der
        ''' Inhalt des Feldes, oder Nothing, wenn es fehlt oder das Verzeichnis nicht lesbar ist.
        ''' Das Verzeichnis beginnt an dem Versatz, der bei Byte 92 des Kopfes steht (big endian);
        ''' jeder Eintrag ist Feld, Laenge und Daten.</summary>
        Private Shared Function TryReadRafHeaderEntry(path As String, wantedTag As Integer, ByRef value As Byte()) As Boolean
            value = Nothing
            If String.IsNullOrEmpty(path) Then Return False
            Try
                Using stream = New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                    Dim head(95) As Byte
                    If stream.Read(head, 0, head.Length) <> head.Length Then Return False
                    If Text.Encoding.ASCII.GetString(head, 0, 16) <> "FUJIFILMCCD-RAW " Then Return False
                    Dim directory = (CLng(head(92)) << 24) Or (CLng(head(93)) << 16) Or (CLng(head(94)) << 8) Or CLng(head(95))
                    If directory <= 0 OrElse directory >= stream.Length Then Return True
                    stream.Position = directory
                    Dim entry(3) As Byte
                    If stream.Read(entry, 0, 4) <> 4 Then Return True
                    Dim count = (CLng(entry(0)) << 24) Or (CLng(entry(1)) << 16) Or (CLng(entry(2)) << 8) Or CLng(entry(3))
                    For i = 1L To Math.Min(count, 256L)
                        If stream.Read(entry, 0, 4) <> 4 Then Return True
                        Dim tag = (CInt(entry(0)) << 8) Or CInt(entry(1))
                        Dim size = (CInt(entry(2)) << 8) Or CInt(entry(3))
                        If tag = wantedTag Then
                            Dim content(Math.Max(0, size) - 1) As Byte
                            If stream.Read(content, 0, size) = size Then value = content
                            Return True
                        End If
                        stream.Position += size
                    Next
                End Using
                Return True
            Catch ex As IOException
                Return False
            Catch ex As UnauthorizedAccessException
                Return False
            End Try
        End Function

        ''' <summary>Ein Textfeld fester Laenge aus einer nativen Struktur. Gelesen wird bis zum
        ''' ersten Nullbyte, hoechstens aber die Feldlaenge - ein nicht abgeschlossenes Feld darf
        ''' nicht in die naechste Struktur hineinlesen.</summary>
        Private Shared Function FixedText(structPtr As IntPtr, offset As Integer) As String
            Dim raw(IparamsTextLength - 1) As Byte
            Marshal.Copy(IntPtr.Add(structPtr, offset), raw, 0, raw.Length)
            Dim length = Array.IndexOf(raw, CByte(0))
            If length < 0 Then length = raw.Length
            If length = 0 Then Return ""
            Return Text.Encoding.UTF8.GetString(raw, 0, length).Trim()
        End Function

        ''' <summary>Sieht das nach einem Hersteller- oder Modellnamen aus? Verlangt wird druckbarer
        ''' Text mit mindestens einem Buchstaben - genau das liefert ein verschobener Strukturaufbau
        ''' nicht.</summary>
        Private Shared Function IsPlausibleText(value As String) As Boolean
            If String.IsNullOrWhiteSpace(value) Then Return False
            Dim hasLetter = False
            For Each c In value
                If Char.IsLetter(c) Then hasLetter = True
                If Char.IsControl(c) OrElse AscW(c) > 126 Then Return False
            Next
            Return hasLetter
        End Function

        Private Shared Function ReadSingle(structPtr As IntPtr, offset As Integer) As Double
            Return BitConverter.Int32BitsToSingle(Marshal.ReadInt32(structPtr, offset))
        End Function

        ' ── Die Modellliste der Bibliothek ───────────────────────────────────────

        Private Shared _knownCameras As Dictionary(Of String, HashSet(Of String))

        ''' <summary>Nur Buchstaben und Ziffern, gross. Punkte, Striche und Leerzeichen schreibt
        ''' jeder Hersteller anders, und die Liste schreibt sie wieder anders als die Datei.</summary>
        Private Shared Function AlphanumericUpper(value As String) As String
            If String.IsNullOrEmpty(value) Then Return ""
            Dim sb As New Text.StringBuilder(value.Length)
            For Each c In value.ToUpperInvariant()
                If (c >= "A"c AndAlso c <= "Z"c) OrElse (c >= "0"c AndAlso c <= "9"c) Then sb.Append(c)
            Next
            Return sb.ToString()
        End Function

        ''' <summary>Marke und Modell getrennt: die Marke ist das erste Wort, das Modell der Rest -
        ''' und wenn der Rest die Marke wiederholt (Canon schreibt "Canon EOS M50"), faellt sie dort
        ''' weg. Erst dadurch sind Datei und Liste vergleichbar: die Datei nennt bei Nikon
        ''' "NIKON CORPORATION" und "D90", die Liste "Nikon D90".</summary>
        Private Shared Function SplitCameraName(make As String, model As String) As (Maker As String, Model As String)
            Dim maker = AlphanumericUpper(If(make, "").Trim().Split(" "c)(0))
            Dim m = CanonicalModel(model)
            If maker.Length > 0 AndAlso m.Length > maker.Length AndAlso m.StartsWith(maker, StringComparison.Ordinal) Then
                m = m.Substring(maker.Length)
            End If
            Return (maker, m)
        End Function

        ''' <summary>Ein Modellname in einer Form, in der Datei und Liste dasselbe schreiben.
        '''
        ''' WOZU (Issue #81): die Z6II schreibt "NIKON Z 6_2", LibRaws Liste "Nikon Z 6 II"; die
        ''' Datei der S5II "DC-S5M2", die Liste "DC-S5 MkII"; die K-3 II "K-3 II", die Liste
        ''' "K-3 Mark II". Und die Liste haengt Erlaeuterungen in Klammern an ("Nikon Z 8 (HE/HE*
        ''' formats are not supported yet)", "Sony ILCE-1 (A1)"). Ohne diese Form galten am Bestand
        ''' 48 von 635 Kameras als unbekannt, und der Hinweis "LibRaw kennt die Kamera nicht" stand
        ''' bei Bildern, die LibRaw einwandfrei entwickelt.
        '''
        ''' Die Generation wird zu "M" und einer Ziffer: "_2", "Mark II", "MkII", "M2" und ein
        ''' nachgestelltes "II" ergeben alle "M2". Das gilt fuer beide Seiten gleich; ein Name, der
        ''' dadurch einem anderen gleich wird, ist in der Richtung des Irrtums, die hier gewollt ist
        ''' (lieber still als ein falscher Hinweis).</summary>
        Friend Shared Function CanonicalModel(model As String) As String
            Dim cleaned = If(model, "")
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, "\([^)]*\)", " ")
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, "_(\d)\b", "M$1")
            Dim m = AlphanumericUpper(cleaned)
            m = m.Replace("MARK", "M").Replace("MK", "M")
            m = m.Replace("MIII", "M3").Replace("MII", "M2")
            If m.EndsWith("III", StringComparison.Ordinal) Then
                m = m.Substring(0, m.Length - 3) & "M3"
            ElseIf m.EndsWith("II", StringComparison.Ordinal) Then
                m = m.Substring(0, m.Length - 2) & "M2"
            End If
            Return m
        End Function

        ''' <summary>Die Modelle, die DIESE Fassung von LibRaw kennt: je Marke die Menge ihrer
        ''' Modellnamen. Einmal gelesen und behalten - es sind rund 1300 Eintraege, und sie aendern
        ''' sich zur Laufzeit nicht.
        '''
        ''' <para>EIN EINTRAG KANN ZWEI KAMERAS SEIN. Die Liste fuehrt Zweitnamen mit Schraegstrich
        ''' ("Canon EOS M50 / Kiss M"), und die Testdatei einer M50 nennt sich nur "Canon EOS M50" -
        ''' ueber den ganzen Eintrag verglichen galt sie als unbekannt. Jeder Teil wird deshalb
        ''' einzeln abgelegt, und die Marke des ERSTEN Teils gilt fuer alle.</para>
        '''
        ''' <para>Nothing heisst "keine Auskunft" - die Bibliothek bringt die Exporte nicht mit,
        ''' oder die Liste sieht nicht nach einer Liste aus. Eine geratene Auskunft waere hier
        ''' schlimmer als keine: an ihr haengt ein Hinweis an den Nutzer.</para></summary>
        Private Shared Function KnownCameras() As Dictionary(Of String, HashSet(Of String))
            EnsureLoaded()
            If _knownCameras IsNot Nothing Then Return _knownCameras
            If _cameraList Is Nothing OrElse _cameraCount Is Nothing Then Return Nothing
            Try
                Dim count = _cameraCount.Invoke()
                ' Eine Zahl weit jenseits des Plausiblen heisst: der Export ist nicht der, fuer den
                ' wir ihn halten. Dieselbe Regel wie bei den Strukturversaetzen.
                If count <= 0 OrElse count > 100000 Then Return Nothing
                Dim listPtr = _cameraList.Invoke()
                If listPtr = IntPtr.Zero Then Return Nothing
                Dim byMaker As New Dictionary(Of String, HashSet(Of String))(StringComparer.Ordinal)
                For i = 0 To count - 1
                    Dim entryPtr = Marshal.ReadIntPtr(listPtr, i * IntPtr.Size)
                    If entryPtr = IntPtr.Zero Then Continue For
                    Dim name = Marshal.PtrToStringUTF8(entryPtr)
                    If String.IsNullOrWhiteSpace(name) Then Continue For
                    ' Klammern VOR dem Trennen weg: "Nikon Z 8 (HE/HE* formats are not supported
                    ' yet)" traegt selbst einen Schraegstrich, und getrennt blieb vom Modell
                    ' "Z 8 (HE" uebrig, das keiner Datei mehr glich.
                    name = System.Text.RegularExpressions.Regex.Replace(name, "\([^)]*\)", " ")
                    Dim parts = name.Split("/"c)
                    Dim maker = AlphanumericUpper(parts(0).Trim().Split(" "c)(0))
                    If maker.Length = 0 Then Continue For
                    Dim models As HashSet(Of String) = Nothing
                    If Not byMaker.TryGetValue(maker, models) Then
                        models = New HashSet(Of String)(StringComparer.Ordinal)
                        byMaker(maker) = models
                    End If
                    For Each part In parts
                        Dim split = SplitCameraName(maker, part)
                        If split.Model.Length > 0 Then models.Add(split.Model)
                    Next
                Next
                If byMaker.Count = 0 Then Return Nothing
                _knownCameras = byMaker
                Return _knownCameras
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.KnownCameras", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Kennt die Liste diese Marke mit diesem Modell? Verglichen wird erst genau; erst
        ''' wenn das misslingt, gilt auch ein Teilstueck - "EOSKISSM" aus der Datei gegen "KISSM"
        ''' aus dem Zweitnamen der Liste. Kurze Namen sind davon ausgenommen, sonst faende "D90"
        ''' sich in jedem zweiten Eintrag wieder.</summary>
        Private Shared Function MatchesKnownCamera(known As Dictionary(Of String, HashSet(Of String)),
                                                   maker As String, model As String) As Boolean
            If maker.Length = 0 OrElse model.Length = 0 Then Return False
            ' Dieselbe Marke unter zwei Namen: fruehe OM-1 schreiben "OLYMPUS", die Liste fuehrt sie
            ' unter "OM Digital Solutions"; Phase One heisst in der Datei "Phase One", in der Liste
            ' "PhaseOne".
            Dim alias_ As String = Nothing
            If MakerAliases.TryGetValue(maker, alias_) AndAlso MatchesKnownCameraOfMaker(known, alias_, model) Then Return True
            Return MatchesKnownCameraOfMaker(known, maker, model)
        End Function

        Private Shared ReadOnly MakerAliases As New Dictionary(Of String, String)(StringComparer.Ordinal) From {
            {"OLYMPUS", "OM"}, {"OM", "OLYMPUS"}, {"PHASE", "PHASEONE"}, {"PHASEONE", "PHASE"}
        }

        Private Shared Function MatchesKnownCameraOfMaker(known As Dictionary(Of String, HashSet(Of String)),
                                                          maker As String, model As String) As Boolean
            Dim models As HashSet(Of String) = Nothing
            If Not known.TryGetValue(maker, models) Then Return False
            If models.Contains(model) Then Return True
            ' Die Liste kann den ganzen Firmennamen vor das Modell stellen ("OM Digital Solutions
            ' OM-1"), die Marke ist dort nur das erste Wort; das Modell steht dann am ENDE.
            If model.Length >= 3 AndAlso models.Any(Function(c) c.EndsWith(model, StringComparison.Ordinal)) Then Return True
            If model.Length < 5 Then Return False
            For Each candidate In models
                If candidate.Length >= 5 AndAlso
                   (candidate.Contains(model) OrElse model.Contains(candidate)) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Steht die Kamera dieser Datei in der Modellliste der geladenen LibRaw?
        ''' True, False, oder NOTHING fuer "laesst sich nicht sagen".
        '''
        ''' <para>WOZU. Ein fehlender Kameraeintrag ist die gemeinsame Wurzel zweier Fehlerbilder,
        ''' die voellig verschieden aussehen und beide nach einem Fehler der Anwendung aussehen:
        ''' ohne Farbmatrix wird das Bild FLAU, ohne Schwarzpunkt MAGENTA (gemessen, siehe
        ''' OFFENE_PUNKTE.md). Beheben koennen wir keines von beiden - die C-Schnittstelle hat
        ''' weder einen Setzer fuer den Schwarzpunkt noch einen Leser fuer die Rohwerte. Sagen
        ''' koennen wir es.</para>
        '''
        ''' <para>ZWEI SCHLUESSEL, und es genuegt, wenn EINER trifft: der aus den Feldern der Datei
        ''' und der aus LibRaws eigener Vereinheitlichung. Die Liste schreibt "Kodak DCS Pro 14n",
        ''' die Datei sagt Hersteller "EASTMAN KODAK COMPANY" - ueber das Dateifeld allein liefe
        ''' das auf ein falsches "unbekannt" hinaus. Die Richtung des Irrtums ist mit Absicht
        ''' einseitig: lieber eine Kamera zu viel als bekannt durchgehen lassen (dann bleibt es
        ''' still) als einen Hinweis an jemanden, dessen Bild in Ordnung ist.</para></summary>
        Public Shared Function CameraIsKnown(path As String) As Boolean?
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return Nothing
            ' Eine DNG bringt Farbmatrix und Pegel selbst mit, LibRaw entwickelt sie ohne Eintrag
            ' in der Kameraliste. Am Bestand galten sonst alle Telefone als unbekannt.
            If String.Equals(System.IO.Path.GetExtension(path), ".dng", StringComparison.OrdinalIgnoreCase) Then Return True
            Dim known = KnownCameras()
            If known Is Nothing Then Return Nothing
            Dim facts = ReadFileMetadata(path)
            If facts Is Nothing Then Return Nothing
            Dim fromFile = SplitCameraName(facts.Make, facts.Model)
            Dim fromLibRaw = SplitCameraName(facts.NormalizedMake, facts.NormalizedModel)
            ' Ohne Modellnamen gibt es nichts zu vergleichen - das ist keine unbekannte Kamera,
            ' sondern eine Datei, die ihr Modell nicht nennt.
            If fromFile.Model.Length = 0 AndAlso fromLibRaw.Model.Length = 0 Then Return Nothing
            If MatchesKnownCamera(known, fromFile.Maker, fromFile.Model) Then Return True
            If MatchesKnownCamera(known, fromLibRaw.Maker, fromLibRaw.Model) Then Return True
            ' Fehlt sie in LibRaws Liste, setzt FerrumPix aber Schwarz- und Weisspunkt selbst
            ' (LevelOverrides), wird sie richtig entwickelt, und der Hinweis waere falsch.
            Dim camera = If(facts.NormalizedMake, "").Trim() & "|" & If(facts.NormalizedModel, "").Trim()
            If LevelOverrides.ContainsKey(camera) Then Return True
            ' Dasselbe fuer die Farbmatrix: steht die Kamera in der eigenen Tabelle, kommt sie nicht
            ' mehr flau heraus (OwnCameraMatrix).
            If CameraColorMatrixTable.Matrices.ContainsKey(camera) Then Return True
            Return False
        End Function

        ''' <summary>Der Name der Kamera fuer den Hinweistext: was LibRaw vereinheitlicht hat, sonst
        ''' was in der Datei steht. Leer, wenn die Datei kein Modell nennt.</summary>
        Public Shared Function CameraDisplayName(path As String) As String
            Dim facts = ReadFileMetadata(path)
            If facts Is Nothing Then Return ""
            Dim make = If(facts.NormalizedMake, "").Trim()
            Dim model = If(facts.NormalizedModel, "").Trim()
            If model.Length = 0 Then
                make = If(facts.Make, "").Trim()
                model = If(facts.Model, "").Trim()
            End If
            If model.Length = 0 Then Return ""
            ' Nikon schreibt das Modell ohne Marke, Canon mit - doppelt soll sie nicht dastehen.
            If make.Length > 0 AndAlso Not model.StartsWith(make.Split(" "c)(0), StringComparison.OrdinalIgnoreCase) Then
                Return (make.Split(" "c)(0) & " " & model).Trim()
            End If
            Return model
        End Function

        ''' <summary>Null, wenn der Wert ausserhalb des Erwarteten liegt. Ein unbelegtes Feld traegt
        ''' bei LibRaw eine Null, ein falsch gelesenes irgendetwas.</summary>
        Private Shared Function InRange(value As Double, minimum As Double, maximum As Double) As Double
            If Double.IsNaN(value) OrElse value < minimum OrElse value > maximum Then Return 0
            Return value
        End Function

        ''' <summary>Der Zeitstempel als Unix-Sekunden, sofern er in einem Bereich liegt, in dem es
        ''' Digitalkameras gibt. Nothing bei null (Datei traegt keine Zeit) und bei allem, was nach
        ''' einem Fehlgriff aussieht.
        '''
        ''' ORTSZEIT, nicht UTC. Eine Aufnahmezeit im Bild hat keine Zeitzone - sie ist die Zeit,
        ''' die die Kamera anzeigte. LibRaw rechnet sie mit der Zeitzone DIESES Rechners in einen
        ''' Zeitstempel um; sie mit derselben Zeitzone zurueckzurechnen holt genau die Uhrzeit
        ''' wieder heraus, die in der Datei steht - unabhaengig davon, wo das Bild entstanden ist.
        ''' Ueber UTC gerechnet waeren es je nach Jahreszeit ein oder zwei Stunden daneben.</summary>
        Private Shared Function PlausibleTimestamp(unixSeconds As Long) As DateTime?
            If unixSeconds <= 0 Then Return Nothing
            Try
                Dim stamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime
                If stamp.Year < 1990 OrElse stamp > DateTime.Now.AddDays(2) Then Return Nothing
                Return stamp
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Farbdaten der Kamera zu einer RAW-Datei: die Multiplikatoren der AUFNAHME
        ''' (cam_mul), die der Referenzbeleuchtung der Kamera (pre_mul) und die Matrix vom
        ''' Kameraraum nach sRGB (rgb_cam). Aus diesen drei Größen rechnet
        ''' <see cref="CaptureWhiteBalanceService"/> den Aufnahme-Weißabgleich in Kelvin.
        '''
        ''' KEIN Decode: im Regelfall nur open_file, also nicht einmal entpackte Sensordaten, und
        ''' damit kein Demosaic, keine Tonabbildung und kein Puffer in Bildgröße. Gemessen unter
        ''' einer Millisekunde je Datei. Der Decode-Zwischenspeicher wird nicht angefasst und nicht
        ''' entwertet. Dieser schnelle Weg läuft ohne <see cref="DecodeGate"/>, wie die anderen
        ''' Leser, die nur open_file brauchen: er startet keine parallele Region und legt keinen
        ''' Puffer in Bildgröße an (Kopf von RawDecodeServiceComputeThread.vb).
        '''
        ''' ENTPACKT wird nur, wenn open_file keine brauchbaren Multiplikatoren liefert (X3F, CRW,
        ''' Monochrom- und Scanner-DNG, einige ältere Formate), und dann UNTER DER SCHLEUSE wie ein
        ''' Decode: in der Anwendung läuft nie mehr als eine LibRaw-Arbeit zugleich. Dieser Aufruf
        ''' kann deshalb hinter einem laufenden Decode warten und gehört nicht auf den Anzeigefaden;
        ''' dort bereitet <see cref="PrepareCameraColorFactsAsync"/> die Fakten im Hintergrund vor,
        ''' danach liefert dieser Aufruf sie ohne Warten (RawDecodeServiceColorFacts.vb).
        '''
        ''' <paramref name="includeProcessed"/> hängt einen vollen <c>dcraw_process</c> an, nur um
        ''' rgb_cam ein ZWEITES Mal zu lesen. Das ist teuer und ausschließlich für die Messung
        ''' gedacht: es ist offen, ob LibRaw die Matrix schon nach unpack füllt oder erst dort. Er
        ''' läuft ganz unter der Schleuse und wird nicht gemerkt.
        ''' Nothing, wenn die Datei nicht lesbar ist oder die Bibliothek die beiden optionalen
        ''' Exporte nicht mitbringt.</summary>
        Public Shared Function ReadCameraColorFacts(path As String,
                                                    Optional includeProcessed As Boolean = False,
                                                    Optional chdkVersion As Integer = ImageAdjustments.CurrentChdkDevelopmentVersion) As CameraColorFacts
            If Not CanReadCameraColorFacts(path) Then Return Nothing
            If includeProcessed Then Return ReadCameraColorFactsUnderGate(path, True, chdkVersion)
            If Not _reentrant Then
                ' Ohne reentrante Bibliothek wartet schon der schnelle Weg an _nativeLock hinter
                ' einem laufenden Decode. Deshalb wird hier jede Antwort gemerkt, und das Vorbereiten
                ' (PrepareCameraColorFactsAsync) liest sie im Hintergrund, bevor der Anzeigefaden fragt.
                Dim lockedStamp = ColorFactsStamp(path, chdkVersion)
                Dim lockedRemembered As CameraColorFacts = Nothing
                If TryGetRememberedColorFacts(path, lockedStamp, lockedRemembered) Then Return lockedRemembered
                Dim lockedQuick = ReadCameraColorFactsQuick(path, chdkVersion)
                Dim lockedFacts = If(lockedQuick.NeedsUnpack,
                                     ReadCameraColorFactsUnderGate(path, False, chdkVersion),
                                     lockedQuick.Facts)
                RememberColorFacts(path, lockedStamp, lockedFacts)
                Return lockedFacts
            End If
            Dim quick = ReadCameraColorFactsQuick(path, chdkVersion)
            If Not quick.NeedsUnpack Then Return quick.Facts
            Dim stamp = ColorFactsStamp(path, chdkVersion)
            Dim remembered As CameraColorFacts = Nothing
            If TryGetRememberedColorFacts(path, stamp, remembered) Then Return remembered
            ' Ein Weg auf dem Anzeigefaden, der vorher nicht vorbereitet hat, wartet hier an der
            ' Schleuse. Das soll es nicht geben; das Protokoll nennt ihn.
            If Avalonia.Application.Current IsNot Nothing AndAlso Avalonia.Threading.Dispatcher.UIThread.CheckAccess() Then
                DiagnosticLogService.LogAlways("RawDecodeService.ColorFacts",
                    $"Farbfakten auf dem Anzeigefaden ohne Vorbereitung entpackt: {IO.Path.GetFileName(path)}")
            End If
            Dim facts = ReadCameraColorFactsUnderGate(path, False, chdkVersion)
            RememberColorFacts(path, stamp, facts)
            Return facts
        End Function

        ''' <summary>Gibt es für diese Datei überhaupt Farbfakten zu lesen? Dieselben Vorfragen für
        ''' den Leser und für das Vorbereiten.</summary>
        Private Shared Function CanReadCameraColorFacts(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return False
            If IsLinearLightSource(path) Then Return False
            Return _getPreMul IsNot Nothing AndAlso _getRgbCam IsNot Nothing
        End Function

        ''' <summary>Nur open_file, ohne Schleuse. NeedsUnpack heißt: die Multiplikatoren taugen
        ''' nicht, die Antwort steht erst nach dem Entpacken fest.</summary>
        Private Shared Function ReadCameraColorFactsQuick(path As String, chdkVersion As Integer) As (Facts As CameraColorFacts, NeedsUnpack As Boolean)
            If Not _reentrant Then
                SyncLock _nativeLock
                    Return ReadCameraColorFactsCore(path, False, True, chdkVersion)
                End SyncLock
            End If
            Return ReadCameraColorFactsCore(path, False, True, chdkVersion)
        End Function

        ''' <summary>Der ganze Weg mit Entpacken, unter der Schleuse wie ein Decode. Erst die Schleuse,
        ''' dann _nativeLock, in derselben Reihenfolge wie die Decodes.</summary>
        Private Shared Function ReadCameraColorFactsUnderGate(path As String, includeProcessed As Boolean,
                                                              chdkVersion As Integer) As CameraColorFacts
            Return DecodeGate.Run(Function()
                                      If Not _reentrant Then
                                          SyncLock _nativeLock
                                              Return ReadCameraColorFactsCore(path, includeProcessed, False, chdkVersion).Facts
                                          End SyncLock
                                      End If
                                      Return ReadCameraColorFactsCore(path, includeProcessed, False, chdkVersion).Facts
                                  End Function)
        End Function

        ''' <param name="quickOnly">Nicht entpacken: liefert open_file keine brauchbaren
        ''' Multiplikatoren, kommt NeedsUnpack zurück und der Aufrufer geht unter die Schleuse.</param>
        Private Shared Function ReadCameraColorFactsCore(path As String, includeProcessed As Boolean,
                                                         quickOnly As Boolean, chdkVersion As Integer) As (Facts As CameraColorFacts, NeedsUnpack As Boolean)
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return (Nothing, False)
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return (Nothing, False)
                ApplyOwnLinearDngCamera(handle, path)

                ' GELESEN WIRD NACH open_file, NICHT NACH unpack. LibRaw hat die drei Groessen
                ' schon beim Erkennen der Datei gefuellt. Gemessen an 14 RAWs aus zehn Kameras
                ' (ARW, CR2, CR3, DNG, NEF, PEF, RW2): die Werte sind identisch mit denen nach
                ' unpack, die Lesezeit faellt von 31 bis 126 ms auf unter eine Millisekunde. Das
                ' ist der Unterschied zwischen "der Preset-Import holt die Zahl nebenbei" und
                ' "er braucht dafuer einen Zwischenspeicher".
                Dim facts = ReadColorFactsFromHandle(handle, path, chdkVersion)

                ' SICHERHEITSNETZ fuer Formate, die bei der Messung nicht auf dem Tisch lagen
                ' (RAF, ORF): liefert der schnelle Weg keine brauchbaren Multiplikatoren, wird
                ' doch entpackt und noch einmal gelesen. Ohne das Netz waere der Rueckfall still -
                ' die Farbtemperatur fehlte einfach, ohne dass etwas darauf hindeutet.
                ' Entpackt wird nur unter der Schleuse (ReadCameraColorFactsUnderGate), auf dem
                ' festen Rechenfaden wie jeder Decode.
                Dim unpacked = False
                If Not HasUsableMultipliers(facts) Then
                    If quickOnly Then Return (facts, True)
                    unpacked = NativeUnpack(handle) = 0
                    If unpacked Then facts = ReadColorFactsFromHandle(handle, path, chdkVersion)
                End If

                If includeProcessed Then
                    ' rgb_cam hängt am AUSGABEFARBRAUM. Wer die Matrix nach dem Prozess liest, muss
                    ' denselben setzen wie der echte Decode, sonst vergleicht die Messung zwei
                    ' verschiedene Dinge. Und dcraw_process braucht entpackte Daten - deshalb die
                    ' Marke: ob ein zweiter unpack-Aufruf gutgeht, ist nicht zugesagt, also wird er
                    ' nicht gemacht.
                    _setOutputBps.Invoke(handle, DecodeOutputBits)
                    _setOutputColor.Invoke(handle, 1) ' sRGB
                    If unpacked OrElse NativeUnpack(handle) = 0 Then
                        If NativeProcess(handle) = 0 Then facts.RgbCamAfterProcess = If(OwnCameraMatrix(handle)?.RgbFromCamera, ReadRgbCamMatrix(handle))
                    End If
                End If

                Return (facts, False)
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.ReadCameraColorFacts", ex)
                Return (Nothing, False)
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Schwarzpunkt und Tonumfang, die FerrumPix beim Entwickeln dieser Datei STATT
        ''' LibRaws Werten setzt (<see cref="TryApplyLevelOverride"/>: Eintrag in levelOverrides,
        ''' Canons ColorData, gemessener Rand). Nothing, wenn nichts gesetzt wird, dann gelten LibRaws
        ''' eigene Werte. -1 in einem Feld heißt ebenso: dieses bleibt bei LibRaw. Der Tonumfang
        ''' zählt ÜBER dem Schwarzpunkt, der rohe Weißpunkt ist also Schwarz plus Umfang.
        '''
        ''' FÜR DEN PEGELABGLEICH gegen Adobe (Diagnostics/Grundbelichtung). Der verglich LibRaw mit
        ''' Adobe und meldete deshalb bei jeder Canon mit erfasster ColorData Abweichungen, die
        ''' FerrumPix gar nicht hat. Gelesen wird zurück, was der Decode-Weg selbst geschrieben hat,
        ''' nicht nachgerechnet: eine zweite Fassung der Regel liefe irgendwann auseinander.</summary>
        Public Shared Function AppliedLevelOverride(path As String) As (Black As Integer, Range As Integer)?
            If String.IsNullOrWhiteSpace(path) OrElse Not IsAvailable Then Return Nothing
            If IsLinearLightSource(path) Then Return Nothing
            Return DecodeGate.Run(Function()
                                      If Not _reentrant Then
                                          SyncLock _nativeLock
                                              Return AppliedLevelOverrideCore(path)
                                          End SyncLock
                                      End If
                                      Return AppliedLevelOverrideCore(path)
                                  End Function)
        End Function

        Private Shared Function AppliedLevelOverrideCore(path As String) As (Black As Integer, Range As Integer)?
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                If NativeUnpack(handle) <> 0 Then Return Nothing
                If Not TryApplyLevelOverride(handle, path) Then Return Nothing
                Dim base = FindParamsBase(handle)
                If base < 0 Then Return Nothing
                Return (Marshal.ReadInt32(handle, base + UserBlackOffset), Marshal.ReadInt32(handle, base + UserSatOffset))
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.AppliedLevelOverride", ex)
                Return Nothing
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Die drei Größen am offenen Handle abgreifen. Eigene Funktion, weil der
        ''' Rückfall sie ein zweites Mal liest.
        '''
        ''' Hat LibRaw keine Matrix für die Kamera, aber die eigene Tabelle eine
        ''' (<see cref="OwnCameraMatrix"/>), kommen Matrix UND Tageslicht-Multiplikatoren von dort:
        ''' LibRaw bildet pre_mul aus derselben fehlenden Matrix und meldet dann 1/1/1. Mit nur
        ''' einem der beiden ersetzt wäre die Farbtemperatur falsch statt fehlend.</summary>
        Private Shared Function ReadColorFactsFromHandle(handle As IntPtr, path As String, chdkVersion As Integer) As CameraColorFacts
            Dim own = OwnCameraMatrix(handle)
            ' Derselbe Weissabgleich wie im Decode (AsShotMultipliers), sonst passten Kelvin-Zahl
            ' und Bild bei einer Canon ohne LibRaw-Weissabgleich nicht zueinander.
            Dim camMul = AsShotMultipliers(handle, path)
            ' Mit zwei Matrizen kommt das Aufnahmeweiss aus derselben Rechnung, mit der der Decode
            ' das Bild entwickelt; sonst passten Kelvin-Zahl und Bild nicht zueinander.
            Dim illuminant = If(IlluminantMatricesEnabled AndAlso AreUsableMultipliers(camMul),
                                IlluminantSolution(handle, SceneMultipliers(camMul, path, chdkVersion)), Nothing)
            ' Eine Schwarzweisskamera hat weder Matrix noch Tageslicht (RawDecodeServiceMonochrome.vb).
            Dim monochrome = IsMonochromeInVersion(path, chdkVersion)
            Return New CameraColorFacts With {
                .CamMul = camMul,
                .SceneMul = SceneMultipliers(camMul, path, chdkVersion),
                .PreMul = If(monochrome, New Single() {1.0F, 1.0F, 1.0F, 1.0F}, If(own?.DaylightMultipliers, ReadFourMultipliers(_getPreMul, handle))),
                .RgbCam = If(monochrome, New Single() {1.0F, 0.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F, 0.0F, 1.0F}, If(own?.RgbFromCamera, ReadRgbCamMatrix(handle))),
                .IlluminantWhite = If(illuminant Is Nothing, Nothing, New Double() {illuminant.WhiteX, illuminant.WhiteY}),
                .IlluminantCamera = If(illuminant Is Nothing, Nothing, IlluminantCameraKey(handle)),
                .BakedGains = If(SonyBakedWhiteBalanceGains(handle, path), ConvertedBakedGains(path, chdkVersion))
            }
        End Function

        ''' <summary>Die eigene Farbmatrix für die Kamera dieses Handles, oder Nothing.
        '''
        ''' NUR WENN LIBRAW KEINE EIGENE HAT, also rgb_cam die Einheitsmatrix ist. Das ist die
        ''' Absicherung dafür, dass die Tabelle nie gegen LibRaw arbeitet: lernt eine spätere
        ''' Fassung die Kamera, meldet sie eine echte Matrix, und der Eintrag schweigt. Eine DNG
        ''' derselben Kamera bringt ihre Matrix selbst mit und bleibt aus demselben Grund
        ''' unberührt. Fehlt der Leser für rgb_cam, lässt sich das nicht prüfen, und es bleibt bei
        ''' LibRaw.
        '''
        ''' Gültig nach open_file; LibRaw füllt rgb_cam beim Erkennen der Datei (siehe
        ''' ReadCameraColorFactsCore).</summary>
        Private Shared Function OwnCameraMatrix(handle As IntPtr) As CameraColorMatrixTable.CameraMatrix
            If handle = IntPtr.Zero OrElse _getIparams Is Nothing OrElse _getRgbCam Is Nothing Then Return Nothing
            If CameraColorMatrixTable.Matrices.Count = 0 Then Return Nothing
            Dim iparams = _getIparams(handle)
            If iparams = IntPtr.Zero Then Return Nothing
            Dim make = FixedText(iparams, IparamsNormalizedMakeOffset)
            Dim model = FixedText(iparams, IparamsNormalizedModelOffset)
            If Not IsPlausibleText(make) OrElse Not IsPlausibleText(model) Then Return Nothing
            Dim matrix As CameraColorMatrixTable.CameraMatrix = Nothing
            If Not CameraColorMatrixTable.Matrices.TryGetValue(make.Trim() & "|" & model.Trim(), matrix) Then Return Nothing
            Dim libRaw = ReadRgbCamMatrix(handle)
            For i = 0 To 8
                Dim expected = If(i Mod 4 = 0, 1.0F, 0.0F)
                If Math.Abs(libRaw(i) - expected) > 0.000001F Then Return Nothing
            Next
            Return matrix
        End Function

        ''' <summary>Die Umrechnung mit zwei Kameramatrizen fuer die Kamera dieses Handles und diese
        ''' Multiplikatoren, oder Nothing, wenn die Tabelle die Kamera nicht kennt. Nachgeschlagen
        ''' wird unter LibRaws vereinheitlichtem Namen, wie bei der eigenen D65-Tabelle. Gueltig nach
        ''' open_file.</summary>
        Private Shared Function IlluminantSolution(handle As IntPtr, camMul As Single()) As CameraIlluminantMatrixTable.Solution
            Dim key = IlluminantCameraKey(handle)
            If key Is Nothing Then Return Nothing
            Return CameraIlluminantMatrixTable.Solve(CameraIlluminantMatrixTable.Entries(key), camMul)
        End Function

        ''' <summary>Der Schluessel der Kamera dieses Handles in der Tabelle mit zwei Kameramatrizen
        ''' ("Marke|Modell" unter LibRaws vereinheitlichtem Namen), oder Nothing, wenn die Tabelle
        ''' sie nicht kennt. Gueltig nach open_file.</summary>
        Private Shared Function IlluminantCameraKey(handle As IntPtr) As String
            If handle = IntPtr.Zero OrElse _getIparams Is Nothing Then Return Nothing
            If CameraIlluminantMatrixTable.Entries.Count = 0 Then Return Nothing
            Dim iparams = _getIparams(handle)
            If iparams = IntPtr.Zero Then Return Nothing
            Dim make = FixedText(iparams, IparamsNormalizedMakeOffset)
            Dim model = FixedText(iparams, IparamsNormalizedModelOffset)
            If Not IsPlausibleText(make) OrElse Not IsPlausibleText(model) Then Return Nothing
            Dim key = make.Trim() & "|" & model.Trim()
            Return If(CameraIlluminantMatrixTable.Entries.ContainsKey(key), key, Nothing)
        End Function

        ''' <summary>Wendet rgb_cam auf LibRaws lineare 16-Bit-Ausgabe an, an Ort und Stelle.
        '''
        ''' WARUM DAS DASSELBE IST WIE BEI LIBRAW. Mit der Einheitsmatrix und sRGB als Ausgabe
        ''' rechnet LibRaws convert_to_rgb nichts um; heraus kommt das Kamera-RGB mit angewandtem
        ''' Weißabgleich, bei Gamma 1/1 und ohne Aufhellung also genau die Werte, auf die LibRaw
        ''' seine Matrix angewandt hätte. Beschnitten wird wie dort auf 0 bis 65535.
        '''
        ''' Nur für den linearen 16-Bit-Weg. Die 8-Bit-Ausgabe ist gamma-kodiert, eine lineare
        ''' Matrix darauf wäre falsch gerechnet; sie entsteht nur ohne die Schalter für lineare
        ''' Ausgabe oder bei einer fertig gerenderten RGB-Datei, und die braucht keine.</summary>
        Public Shared Sub ApplyCameraMatrix(data As IntPtr, width As Integer, height As Integer, rgbFromCamera As Single())
            Dim m = rgbFromCamera
            Dim compression = If(GamutCompressionEnabled, GamutCompressionFor(m), Nothing)
            If compression IsNot Nothing Then
                ApplyCameraMatrixCompressed(data, width, height, m, compression)
                Return
            End If
            Dim rowValues = width * 3
            ' Versatz in Integer, siehe Convert16Rows: die Schranke des Aufrufers ist auf 6 Byte je
            ' Pixel bemessen, also auf genau diese Schrittweite.
            Dim rowBytes = width * 6
            Const BandRows = 64
            Dim bandCount = (height + BandRows - 1) \ BandRows
            Parallel.For(0, bandCount,
                Sub(band As Integer)
                    Dim row(rowValues - 1) As Short
                    Dim lastRow = Math.Min(height, (band + 1) * BandRows) - 1
                    For y = band * BandRows To lastRow
                        Dim rowPtr = data + y * rowBytes
                        Marshal.Copy(rowPtr, row, 0, rowValues)
                        For x = 0 To rowValues - 1 Step 3
                            Dim r = CInt(row(x)) And &HFFFF
                            Dim g = CInt(row(x + 1)) And &HFFFF
                            Dim b = CInt(row(x + 2)) And &HFFFF
                            row(x) = ToUInt16Bits(m(0) * r + m(1) * g + m(2) * b)
                            row(x + 1) = ToUInt16Bits(m(3) * r + m(4) * g + m(5) * b)
                            row(x + 2) = ToUInt16Bits(m(6) * r + m(7) * g + m(8) * b)
                        Next
                        Marshal.Copy(row, 0, rowPtr, rowValues)
                    Next
                End Sub)
        End Sub

        ''' <summary>MESSSCHALTER, ab Werk aus: Farben, die nach der Kameramatrix ausserhalb von sRGB
        ''' liegen (ein Kanal unter null), zur Unbuntachse stauchen statt den Kanal abzuschneiden.
        ''' Gesetzt per Reflexion (FARBE_GAMUT=1, REGLER_GAMUT=1).</summary>
        Friend Shared GamutCompressionEnabled As Boolean = False

        ''' <summary>Ab diesem Abstand zur Unbuntachse wird gestaucht; darunter bleibt jede Farbe,
        ''' wie sie ist. Abstand heisst (max - Kanal) / max, also 1 bei einem Kanal auf null.</summary>
        ''' Messschalter (GamutThresholdValue): ab Werk 0,8.
        Friend Shared GamutThresholdValue As Double = 0.8
        Private Shared ReadOnly Property GamutThreshold As Single
            Get
                Return CSng(GamutThresholdValue)
            End Get
        End Property
        Private Const GamutPower As Single = 1.2F

        ''' <summary>Je Ausgabekanal die Stauchung, oder Nothing, wenn kein Kanal unter null fallen
        ''' kann. Wie weit ein Kanal hoechstens faellt, sagen die Spalten der Matrix: jede ist die
        ''' Farbe eines reinen Kamerakanals, und ihr Abstand zur Unbuntachse ist die Grenze, die
        ''' auf 1 abgebildet wird. Die Kurve ist die der Gamut-Kompression aus ACES:
        ''' d' = s + e / (1 + (e / k)^p)^(1/p) mit e = d - s, k so gewaehlt, dass die Grenze auf 1
        ''' faellt.</summary>
        Private Shared Function GamutCompressionFor(m As Single()) As Single()
            Dim limits(2) As Single
            For column = 0 To 2
                Dim r = m(column), g = m(3 + column), b = m(6 + column)
                Dim peak = Math.Max(r, Math.Max(g, b))
                If peak <= 0.0F Then Continue For
                limits(0) = Math.Max(limits(0), (peak - r) / peak)
                limits(1) = Math.Max(limits(1), (peak - g) / peak)
                limits(2) = Math.Max(limits(2), (peak - b) / peak)
            Next
            Dim scales(2) As Single
            Dim any = False
            For c = 0 To 2
                If limits(c) <= 1.0F Then
                    scales(c) = 0.0F
                    Continue For
                End If
                Dim span = limits(c) - GamutThreshold
                scales(c) = CSng(span / Math.Pow(Math.Pow((1.0 - GamutThreshold) / span, -GamutPower) - 1.0, 1.0 / GamutPower))
                any = True
            Next
            Return If(any, scales, Nothing)
        End Function

        Private Shared Function CompressDistance(distance As Single, scale As Single) As Single
            If scale <= 0.0F OrElse distance <= GamutThreshold Then Return distance
            Dim excess = distance - GamutThreshold
            Return GamutThreshold + CSng(excess / Math.Pow(1.0 + Math.Pow(excess / scale, GamutPower), 1.0 / GamutPower))
        End Function

        ''' <summary>Wie <see cref="ApplyCameraMatrix"/>, mit der Stauchung vor dem Beschneiden.</summary>
        Private Shared Sub ApplyCameraMatrixCompressed(data As IntPtr, width As Integer, height As Integer,
                                                       m As Single(), scales As Single())
            Dim rowValues = width * 3
            Dim rowBytes = width * 6
            Const BandRows = 64
            Dim bandCount = (height + BandRows - 1) \ BandRows
            Parallel.For(0, bandCount,
                Sub(band As Integer)
                    Dim row(rowValues - 1) As Short
                    Dim rgb(2) As Single
                    Dim lastRow = Math.Min(height, (band + 1) * BandRows) - 1
                    For y = band * BandRows To lastRow
                        Dim rowPtr = data + y * rowBytes
                        Marshal.Copy(rowPtr, row, 0, rowValues)
                        For x = 0 To rowValues - 1 Step 3
                            Dim r = CInt(row(x)) And &HFFFF
                            Dim g = CInt(row(x + 1)) And &HFFFF
                            Dim b = CInt(row(x + 2)) And &HFFFF
                            rgb(0) = m(0) * r + m(1) * g + m(2) * b
                            rgb(1) = m(3) * r + m(4) * g + m(5) * b
                            rgb(2) = m(6) * r + m(7) * g + m(8) * b
                            Dim achromatic = Math.Max(rgb(0), Math.Max(rgb(1), rgb(2)))
                            If achromatic > 0.0F Then
                                For c = 0 To 2
                                    Dim distance = (achromatic - rgb(c)) / achromatic
                                    If distance > GamutThreshold Then
                                        rgb(c) = achromatic - CompressDistance(distance, scales(c)) * achromatic
                                    End If
                                Next
                            End If
                            row(x) = ToUInt16Bits(rgb(0))
                            row(x + 1) = ToUInt16Bits(rgb(1))
                            row(x + 2) = ToUInt16Bits(rgb(2))
                        Next
                        Marshal.Copy(row, 0, rowPtr, rowValues)
                    Next
                End Sub)
        End Sub

        ''' <summary>Ein Wert von 0 bis 65535, gerundet und beschnitten, als Bitmuster in einem
        ''' Short. Marshal.Copy kennt kein UShort, und CShort wirft oberhalb von 32767.</summary>
        Private Shared Function ToUInt16Bits(value As Single) As Short
            Dim v = CInt(Math.Floor(Math.Min(65535.0F, Math.Max(0.0F, value)) + 0.5F))
            If v > 65535 Then v = 65535
            Return CShort(If(v > 32767, v - 65536, v))
        End Function

        ''' <summary>Tragen die gelesenen Multiplikatoren überhaupt eine Aussage? Nur die ersten
        ''' drei Kanäle zählen; der vierte ist das zweite Grün und darf 0 sein.
        '''
        ''' Ein sauberes Nein gibt es wirklich: eine als DNG verpackte, bereits fertig gerenderte
        ''' RGB-Datei hat cam_mul auf 0 stehen. Für sie bleibt es beim Nein, auch nach dem
        ''' Entpacken - sie hat keinen Aufnahme-Weißabgleich, und ein erfundener wäre schlimmer als
        ''' keiner.</summary>
        Private Shared Function HasUsableMultipliers(facts As CameraColorFacts) As Boolean
            If facts Is Nothing Then Return False
            Return AreUsableMultipliers(facts.CamMul) AndAlso AreUsableMultipliers(facts.PreMul)
        End Function

        ''' <summary>Der Aufnahme-Weissabgleich: LibRaws cam_mul, und wo LibRaw keinen kennt, bei einer
        ''' Canon der aus ihrer ColorData (CameraBaselineTable.CanonColorDataWhiteBalance). Die EOS R8
        ''' Mark II meldet mit LibRaw 0.22.2 nur den Platzhalter 0/1/0; entwickelt wurde sie dann mit
        ''' Tageslicht und lag an vier Aufnahmen bei 5 bis 7 dE gegen die Referenz. Ohne beides bleibt
        ''' es bei LibRaws Wert, und der Aufrufer prueft ihn wie bisher.</summary>
        Private Shared Function AsShotMultipliers(handle As IntPtr, path As String) As Single()
            Dim camMul = ReadFourMultipliers(_getCamMul, handle)
            If AreUsableMultipliers(camMul) OrElse String.IsNullOrEmpty(path) Then Return camMul
            If CameraBaselineTable.CanonColorDataWhiteBalance.Count = 0 OrElse _getIparams Is Nothing Then Return camMul
            Dim iparams = _getIparams(handle)
            If iparams = IntPtr.Zero Then Return camMul
            If Not String.Equals(FixedText(iparams, IparamsNormalizedMakeOffset).Trim(), "Canon", StringComparison.OrdinalIgnoreCase) Then Return camMul
            Dim words = CanonColorData.ReadColorData(path)
            If words Is Nothing OrElse words.Length = 0 Then Return camMul
            Dim word As Integer
            Dim layoutKey = words(0).ToString(Globalization.CultureInfo.InvariantCulture) & "|" & words.Length.ToString(Globalization.CultureInfo.InvariantCulture)
            If Not CameraBaselineTable.CanonColorDataWhiteBalance.TryGetValue(layoutKey, word) Then Return camMul
            Return If(CanonColorData.WhiteBalanceFromWords(words, word), camMul)
        End Function

        ''' Die Dekoder, deren Daten den Aufnahme-Weissabgleich schon tragen. LibRaw setzt fuer sie
        ''' immer as_shot_wb_applied (open.cpp), eine Abfrage dafuer hat die C-API nicht. Sonys
        ''' verlustfreie ARW in den Groessen M und S sind schon
        ''' Farbwerte aus YCbCr, Nikons sRAW ebenso.
        Private Shared ReadOnly DecodersWithBakedWhiteBalance As String() = {"sony_ycbcr_load_raw", "nikon_load_sraw"}

        ''' <summary>Traegt die Datei den Aufnahme-Weissabgleich schon in ihren Daten? Dann rechnet
        ''' LibRaw mit anderen Multiplikatoren, als FerrumPix ihr gibt.
        '''
        ''' WAS LIBRAW DANN TUT (scale_colors): die ersten drei Werte von user_mul werden durch
        ''' cam_mul geteilt (bei Sony noch mit einer Korrektur aus der Datei malgenommen), der
        ''' vierte bleibt, wie er ist. Mit user_mul = cam_mul stehen also 1/1/1 und daneben der rohe
        ''' vierte Wert, bei Sony 1024. Ab Lichtermodus 1 teilt LibRaw durch das Maximum, und das
        ''' Bild lag um zehn Blendenstufen tiefer: es kam schwarz heraus. Bei Nikons sRAW (cam_mul
        ''' 2/1/1/1) teilte LibRaw durch nichts, der Ausgleich der Rampe hob das Bild trotzdem um
        ''' den Faktor 2 an.
        '''
        ''' DER DECODE setzt deshalb fuer solche Daten den vierten Wert auf 0 (LibRaw nimmt dann den
        ''' Gruenwert) und rechnet mit 1/1/1/1 als Multiplikatoren: kein Ausgleich, Lichtermodus 0.
        ''' Unter Beschnitt teilt LibRaw durch das Minimum, und das ist bei beiden Fassungen 1, mit
        ''' und ohne Sonys Korrektur (sie ist auf ihr Minimum normiert).</summary>
        Private Shared Function HasBakedWhiteBalance(handle As IntPtr) As Boolean
            If _getDecoderInfo Is Nothing Then Return False
            Try
                Dim info As DecoderInfo
                If _getDecoderInfo(handle, info) <> 0 OrElse info.Name = IntPtr.Zero Then Return False
                Dim decoder = If(Marshal.PtrToStringAnsi(info.Name), "")
                Return DecodersWithBakedWhiteBalance.Any(Function(d) decoder.StartsWith(d, StringComparison.Ordinal))
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Sonys Feld 0x7039 in der Rohdaten-IFD der Groessen M und S: je Kanal der Bruch
        ''' aus Aufnahme-Weissabgleich (0x7313) und dem Abgleich, den die Kamera in die YCbCr-Daten
        ''' gerechnet hat. Die NENNER sind dieser eingerechnete Abgleich mal 1024.</summary>
        Private Const SonyBakedBalanceTag As Integer = &H7039

        ''' <summary>Der Weissabgleich, den die Kamera schon in die Daten gerechnet hat, als
        ''' Verstaerkung je Kanal (Rot, Gruen, Blau, Gruen = 1), oder Nothing. Nur fuer Sonys
        ''' verlustfreie ARW in den Groessen M und S (Dekoder sony_ycbcr_load_raw): dort sind es die
        ''' Nenner von Tag 0x7039, also dieselben Zahlen, die eine DNG als AnalogBalance traegt.
        ''' Gebraucht fuer die Helligkeit bei eigenem Weissabgleich
        ''' (<see cref="CameraIlluminantMatrixTable.BakedBalanceGain"/>).</summary>
        Private Shared Function SonyBakedWhiteBalanceGains(handle As IntPtr, path As String) As Double()
            If _getDecoderInfo Is Nothing OrElse String.IsNullOrEmpty(path) Then Return Nothing
            Try
                Dim info As DecoderInfo
                If _getDecoderInfo(handle, info) <> 0 OrElse info.Name = IntPtr.Zero Then Return Nothing
                Dim decoder = If(Marshal.PtrToStringAnsi(info.Name), "")
                If Not decoder.StartsWith("sony_ycbcr_load_raw", StringComparison.Ordinal) Then Return Nothing
                Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                    Dim reader As New DngGainMapService.TiffReader(stream)
                    If Not reader.ReadHeader() Then Return Nothing
                    Dim denominators = reader.ReadDenominators(reader.FindEntry(SonyBakedBalanceTag))
                    If denominators Is Nothing OrElse denominators.Length < 3 OrElse denominators(1) <= 0 Then Return Nothing
                    Dim gains(2) As Double
                    For i = 0 To 2
                        If denominators(i) <= 0 Then Return Nothing
                        gains(i) = denominators(i) / CDbl(denominators(1))
                    Next
                    Return gains
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Tragen VIER gelesene Multiplikatoren eine Aussage? Die EINZIGE Stelle, an der
        ''' das entschieden wird - der Decode setzt seinen Weissabgleich nach derselben Regel wie
        ''' die Kamerafakten ihn lesen.
        '''
        ''' Nur die ersten drei Kanaele zaehlen: der vierte ist das zweite Gruen und ist bei den
        ''' meisten Sensoren 0.</summary>
        Private Shared Function AreUsableMultipliers(values As Single()) As Boolean
            If values Is Nothing OrElse values.Length < 3 Then Return False
            For i = 0 To 2
                If Not Single.IsFinite(values(i)) OrElse values(i) <= 0.0F Then Return False
            Next
            Return True
        End Function

        ''' <summary>Vier Multiplikatoren am Stück. Der vierte ist das zweite Grün und bei den
        ''' meisten Sensoren 0 - die Rechnung darf ihn deshalb nicht blind mitnehmen.</summary>
        Private Shared Function ReadFourMultipliers(reader As GetCamMulFn, handle As IntPtr) As Single()
            Dim values(3) As Single
            For i = 0 To 3
                values(i) = reader(handle, i)
            Next
            Return values
        End Function

        ''' <summary>rgb_cam als 3x3 zeilenweise. LibRaw führt die Matrix als 3x4 (das vierte
        ''' Element gehört zum zweiten Grün); für RGB-Sensoren sind die ersten drei Spalten die
        ''' ganze Abbildung.</summary>
        Private Shared Function ReadRgbCamMatrix(handle As IntPtr) As Single()
            Dim matrix(8) As Single
            For row = 0 To 2
                For column = 0 To 2
                    matrix(row * 3 + column) = _getRgbCam(handle, row, column)
                Next
            Next
            Return matrix
        End Function

        ''' <summary>Bildwechsel im Editor: der ~180-MB-Eintrag muss nicht auf den nächsten
        ''' RAW-Decode warten. Im Messbetrieb mit mehreren Decodes (CachePerThread) nur der Satz des
        ''' aufrufenden Fadens; das Ergebnis des Modells bleibt dann, es gehoert allen Faeden.</summary>
        Public Shared Sub ClearCache()
            SyncLock _cacheLock
                DropFinishedLocked()
                Cache.Bitmap?.Dispose()
                Cache.Bitmap = Nothing
                Cache.Path = ""
                Cache.BaseEv = Double.NaN
                _rampBlackShareByPath.Clear()
                DropRawBits()
                If Not CachePerThread Then DropModelDenoised()
            End SyncLock
        End Sub

        ' ── Der 16-Bit-Zwischenspeicher ──────────────────────────────────────────

        ' LibRaws Ausgabe VOR Convert16, also die linearen 16-Bit-Daten (die Felder Raw... in
        ' DecodeCacheSet, RawDecodeServiceParallelMeasurement.vb).
        '
        ' WOFUER. Alles, was die Belichtungsrampe steuert - Grundbelichtung, Lichterknie,
        ' Farbquerfehler und Vignettierung -, wird ERST in Convert16 angewandt. Ohne diesen
        ' Speicher muss dafuer trotzdem LibRaw neu laufen, weil der fertige 8-Bit-Stand im
        ' Zwischenspeicher liegt. Gemessen an einer 24-Megapixel-Datei: das Umschalten der
        ' Lichterrettung kostete 4034 Millisekunden, ein reiner Trefferfall 357.
        '
        ' WAS ER KOSTET, und das ist keine Kleinigkeit: sechs Byte je Bildpunkt, bei 24
        ' Megapixeln also rund 145 MB, und die liegen auf dem Haufen fuer grosse Objekte. Er
        ' haelt deshalb immer nur EINE Datei, wie der 8-Bit-Speicher daneben, und er wird mit
        ' ihm zusammen geleert.
        '
        ' DER 8-BIT-SPEICHER BLEIBT. Er allein bedient den haeufigen Fall "dieselbe Datei,
        ' dieselben Einstellungen" mit einer Bitmapkopie; liefe dafuer jedes Mal Convert16, waere
        ' der gewoehnliche Treffer langsamer als heute.

        ''' <summary>Wie oft ein Decode die linearen Daten aus dem Speicher nahm, statt LibRaw
        ''' laufen zu lassen. Fuer den Pruefstand: an der Zeit allein laesst sich ein Treffer unter
        ''' Last nicht erkennen (Vorwaermen und Treffer liegen bei einer kleinen RAW nah beieinander).</summary>
        Friend Shared RawCacheHits As Long

        ''' <summary>Messschalter: auch die halbe Kantenlaenge in den 16-Bit-Zwischenspeicher legen,
        ''' damit eine Messung (Diagnostics/Rohmessung) dieselbe Datei mit verschiedener
        ''' Grundbelichtung umsetzen kann, ohne LibRaw erneut laufen zu lassen. Ab Werk aus: in der
        ''' Anwendung verdraengte eine Kachel sonst die linearen Daten des offenen Bilds. Der
        ''' Schluessel unterscheidet beide Groessen, ein halbes Bild kommt nie als Arbeitsbild heraus.</summary>
        Friend Shared HalfSizeRawCacheForMeasurement As Boolean = False

        ''' <summary>Die Datei, deren halbe Kantenlaenge gerade in den 16-Bit-Zwischenspeicher darf
        ''' (<see cref="KeepHalfSizeData"/>), sonst Nothing.</summary>
        Private Shared _keepHalfSizePath As String

        ''' <summary>Bis zum Freigeben der Rueckgabe bleiben die linearen Daten halber Kantenlaenge
        ''' dieser einen Datei im Zwischenspeicher. Fuer das Probieren vieler Stellungen an ihr
        ''' (HdrAutoStart): Belichtung und Lichterknie wirken erst beim Umsetzen, LibRaw braucht also nur
        ''' einmal zu laufen, und die Bilder bleiben dieselben. Kacheln anderer Dateien verdraengen
        ''' weiterhin nichts.</summary>
        Friend Shared Function KeepHalfSizeData(path As String) As IDisposable
            Threading.Volatile.Write(_keepHalfSizePath, path)
            Return New HalfSizeScope()
        End Function

        Private NotInheritable Class HalfSizeScope
            Implements IDisposable

            Public Sub Dispose() Implements IDisposable.Dispose
                Threading.Volatile.Write(_keepHalfSizePath, Nothing)
            End Sub
        End Class

        ''' <summary>Die Schalter, die VOR dem Sichern der linearen Daten auf die Farbe wirken, als
        ''' eine Zahl fuer den Schluessel des Zwischenspeichers.</summary>
        Private Shared Function ColorPathState() As Integer
            Return If(IlluminantMatricesEnabled, 1, 0) Or If(GamutCompressionEnabled, 2, 0) Or If(WideToneStage, 4, 0)
        End Function

        ''' <summary>Die Tonstufe der RAW in Gleitkomma und in ProPhoto, AB WERK AN seit dem
        ''' 2026-10-27. Der Zwischenspeicher haelt die Daten im Kameraraum; erst beim Umsetzen
        ''' (<see cref="Convert16Rows"/>) geht jeder Bildpunkt in Gleitkomma durch die Kameramatrix
        ''' nach ProPhoto, durch Rampe, Schulter und ACR3-Kurve nach der RGBTone-Regel, und erst
        ''' danach nach sRGB, wo zum ersten Mal begrenzt wird - wie im DNG-SDK.
        '''
        ''' WARUM: vorher wandte der Decode die Matrix in 16 Bit ohne Vorzeichen an. Satte Farben
        ''' ausserhalb von sRGB verloren dort alles unter null und ueber dem Kopfraum, BEVOR die
        ''' Tonkurve sie sah. In rotem Buehnenlicht (R6, WID_4447) blieben Gruen und Blau deshalb
        ''' haengen, waehrend das Licht heller wurde, und sprangen an der Klemmgrenze: eine harte
        ''' Kante zwischen Rot und einer fahl orangen Flaeche, wo das Referenzprogramm weich nach
        ''' Weiss auslaeuft. Unbunte Bildpunkte rechnen in beiden Raeumen gleich.
        '''
        ''' Aus: der alte Weg, Matrix vor dem Sichern (Messschalter, Teil von
        ''' <see cref="ColorPathState"/>).</summary>
        Friend Shared WideToneStage As Boolean = True

        ''' <summary>Die Matrix vom Kameraraum (nach Weissabgleich) nach linearem sRGB fuer die Tonstufe;
        ''' ohne sie (LibRaw lieferte schon sRGB) die Einheitsmatrix. Nach ProPhoto geht es erst in
        ''' <see cref="Convert16Rows"/>, nach der Korrektur rosa Lichter, die in sRGB gemessen ist.</summary>
        Private Shared Function ToneStageMatrix(cameraToSrgb As Single()) As Single()
            If cameraToSrgb IsNot Nothing Then Return CType(cameraToSrgb.Clone(), Single())
            Return New Single() {1, 0, 0, 0, 1, 0, 0, 0, 1}
        End Function

        ''' <summary>Wie viele Bildpunkte die linearen Daten dieser Datei im 16-Bit-Zwischenspeicher
        ''' haben, 0 ohne passende Daten.</summary>
        Friend Shared Function RawCachePixelsFor(path As String) As Long
            If Not HasRawCacheFor(path) Then Return 0
            SyncLock _cacheLock
                If Not String.Equals(Cache.RawPath, path, StringComparison.Ordinal) Then Return 0
                Return CLng(Cache.RawWidth) * Cache.RawHeight
            End SyncLock
        End Function

        ''' <summary>Liegen die linearen Daten dieser Datei schon im 16-Bit-Zwischenspeicher, mit
        ''' derselben Aenderungszeit, demselben Demosaic, demselben Entklemmen und denselben
        ''' Kameramatrizen?</summary>
        Private Shared Function HasRawCacheFor(path As String) As Boolean
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return False
            End Try
            SyncLock _cacheLock
                Return Cache.RawBytes IsNot Nothing AndAlso
                       Not Cache.RawHalf AndAlso
                       String.Equals(Cache.RawPath, path, StringComparison.Ordinal) AndAlso
                       Cache.RawWriteTime = writeTime AndAlso
                       Cache.RawDemosaic = ConfiguredDemosaic() AndAlso
                       Cache.RawUnclip = ConfiguredHighlightUnclip() AndAlso
                       Cache.RawColorPath = ColorPathState()
            End SyncLock
        End Function

        ''' <summary>Fuellt den 16-Bit-Zwischenspeicher fuer <paramref name="path"/>, ohne ein Bild zu
        ''' bauen. Gedacht fuer den Betrachter: bleibt eine RAW dort stehen, findet der Editor beim
        ''' Oeffnen ihre linearen Daten schon vor und spart den LibRaw-Lauf (gemessen bei 33 MP:
        ''' 2037 ms ohne, 551 ms mit Treffer). Der Schluessel dieser Stufe haengt nur an der Datei
        ''' (Aenderungszeit, Demosaic, Entklemmen), nicht an Rezept, Belichtung oder Objektiv - darum
        ''' trifft der Editor sie, was immer im Rezept steht.
        '''
        ''' Durch <see cref="DecodeGate"/> wie jeder Decode. Unter der Schleuse wird zuerst
        ''' <paramref name="stillWanted"/> gefragt: ein inzwischen ueberholter Auftrag rechnet nicht.
        ''' Liegen die Daten schon da (etwa weil der Betrachter selbst in voller Groesse entwickelt
        ''' hat), laeuft nichts. Liefert True, wenn die Daten danach daliegen.</summary>
        Public Shared Function WarmRawCache(path As String, Optional stillWanted As Func(Of Boolean) = Nothing) As Boolean
            If Not CanDevelop(path) Then Return False
            Return DecodeGate.Run(
                Function()
                    If stillWanted IsNot Nothing AndAlso Not stillWanted() Then
                        DiagnosticLogService.LogAlways("RawDecodeService.Warm", $"ueberholt unter der Schleuse file={IO.Path.GetFileName(path)}")
                        Return False
                    End If
                    If HasRawCacheFor(path) Then
                        DiagnosticLogService.LogAlways("RawDecodeService.Warm", $"liegt schon da file={IO.Path.GetFileName(path)}")
                        Return True
                    End If
                    Try
                        Dim baseEv = BaseExposureForFile(path)
                        Dim lens = LensCorrectionForFile(path, Nothing)
                        ' Mit derselben Frage bricht auch ein schon laufender LibRaw-Lauf ab.
                        PerformanceTraceService.Measure("RAW: Zwischenspeicher vorwaermen",
                            Sub()
                                RunWhileWanted(stillWanted,
                                    Function() As Boolean
                                        If _reentrant Then
                                            DecodeCore(path, baseEv, lens, warmOnly:=True)
                                        Else
                                            SyncLock _nativeLock
                                                DecodeCore(path, baseEv, lens, warmOnly:=True)
                                            End SyncLock
                                        End If
                                        Return True
                                    End Function)
                            End Sub)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("RawDecodeService.Warm", ex)
                        Return False
                    End Try
                    Return HasRawCacheFor(path)
                End Function)
        End Function

        ''' <summary>Legt die linearen Daten eines LibRaw-Laufs in den 16-Bit-Zwischenspeicher. Der Inhalt von
        ''' <paramref name="bytes"/> darf sich danach nicht mehr aendern.</summary>
        Private Shared Sub StoreRawBits(path As String, bytes As Byte(), fraction As Byte(), width As Integer, height As Integer,
                                        normalization As Double, toneMatrix As Single(), writeTime As DateTime, demosaic As Integer,
                                        half As Boolean, cameraClip As Double(), pullClip As Double(), profileNeutral As Single(),
                                        Optional legacyMonochrome As Boolean = False)
            SyncLock _cacheLock
                Cache.RawBytes = bytes
                Cache.RawFraction = fraction
                FringePlane.Drop()
                Cache.RawWidth = width
                Cache.RawHeight = height
                Cache.RawNormalization = normalization
                Cache.RawToneMatrix = toneMatrix
                Cache.RawPath = path
                Cache.RawWriteTime = writeTime
                Cache.RawDemosaic = demosaic
                Cache.RawUnclip = ConfiguredHighlightUnclip()
                Cache.RawColorPath = ColorPathState()
                Cache.RawHalf = half
                Cache.RawLegacyMonochrome = legacyMonochrome
                Cache.RawCameraClip = cameraClip
                Cache.RawPullClip = pullClip
                Cache.RawProfileNeutral = profileNeutral
            End SyncLock
            DiagnosticLogService.LogAlways("RawDecodeService.RawCache", $"abgelegt, {bytes.Length \ (1024 * 1024)} MB")
        End Sub

        Private Shared Sub DropRawBits()
            Cache.RawBytes = Nothing
            Cache.RawFraction = Nothing
            FringePlane.Drop()
            Cache.RawPath = ""
            Cache.RawWidth = 0
            Cache.RawHeight = 0
            Cache.RawDemosaic = -1
            Cache.RawCameraClip = Nothing
            Cache.RawPullClip = Nothing
            Cache.RawProfileNeutral = Nothing
        End Sub

        ''' <summary>Der Vorrat des Farbquerfehlers: je Bildpunkt Rot und Blau in linearem sRGB,
        ''' an verschobener Stelle abgetastet und durch die Kameramatrix (zwei Gleitkommawerte).
        '''
        ''' WOZU. Beim Neuaufbau fuer Belichtung und Lichter aus dem 16-Bit-Zwischenspeicher war der
        ''' Farbquerfehler der groesste Posten: an 33 Megapixeln 1,0 bis 1,3 Sekunden, bei jedem
        ''' Schritt neu, obwohl er an Belichtung und Lichtern nicht haengt. Der erste Neuaufbau
        ''' rechnet wie bisher und merkt sich das Ergebnis, jeder weitere liest es.
        '''
        ''' DER PREIS: 8 Byte je Bildpunkt, an 33 Megapixeln 263 MB, solange dieselbe Datei im
        ''' 16-Bit-Zwischenspeicher liegt. Angelegt wird erst beim ERSTEN NEUAUFBAU, nicht beim
        ''' Oeffnen: wer nur blaettert, zahlt nichts. Es gibt genau einen Vorrat; er geht mit dem
        ''' Zwischenspeicher (<see cref="Drop"/>).
        '''
        ''' GUELTIG fuer genau diese Daten (dasselbe Feld), diese Masse, diese Kameramatrix und
        ''' diese Kennlinie des Farbquerfehlers samt Staerke und Feinkorrektur; alles steht im
        ''' Schluessel. Aendert sich etwas davon, wird im selben Feld neu gerechnet. Die Werte sind
        ''' die der Schleife selbst, das Bild also Bit fuer Bit dasselbe.</summary>
        Private NotInheritable Class FringePlane
            Private Sub New()
            End Sub

            Private Shared ReadOnly Gate As New Object()
            Private Shared _values As Single()
            Private Shared _owner As WeakReference(Of Object)
            Private Shared _key As String

            ''' <summary>Der Schluessel: alles, wovon die gemerkten Werte abhaengen, ausser den Daten.</summary>
            Friend Shared Function KeyFor(lens As LensDataService.Korrektur, width As Integer, height As Integer,
                                          normScale As Double, cameraToSrgb As Single()) As String
                Dim text = New System.Text.StringBuilder(256)
                Dim inv = Globalization.CultureInfo.InvariantCulture
                text.Append(width).Append("x"c).Append(height)
                For Each value In {normScale, lens.CornerScale, lens.KnotAxisScale, lens.ChromaticAberrationStrength,
                                   lens.TcaBr, lens.TcaCr, lens.TcaVr, lens.TcaBb, lens.TcaCb, lens.TcaVb,
                                   lens.TcaRedFine, lens.TcaBlueFine}
                    text.Append("|"c).Append(value.ToString("R", inv))
                Next
                For Each knots In {lens.TcaRedKnots, lens.TcaBlueKnots}
                    text.Append("|k")
                    If knots IsNot Nothing Then
                        For Each value In knots
                            text.Append(","c).Append(value.ToString("R", inv))
                        Next
                    End If
                Next
                text.Append("|m")
                For Each value In cameraToSrgb
                    text.Append(","c).Append(value.ToString("R", inv))
                Next
                Return text.ToString()
            End Function

            ''' <summary>Nimmt den Vorrat heraus: <paramref name="ready"/> ist gesetzt, wenn er zu
            ''' Daten und Schluessel passt, sonst <paramref name="toFill"/> als Feld zum Fuellen
            ''' (das alte, wenn die Groesse stimmt). Solange er draussen ist, hat ihn niemand sonst;
            ''' zurueck kommt er ueber <see cref="Put"/>. Beides Nothing: kein Vorrat (zu gross
            ''' oder kein Speicher).</summary>
            Friend Shared Sub Take(owner As Object, key As String, width As Integer, height As Integer,
                                   ByRef ready As Single(), ByRef toFill As Single())
                ready = Nothing
                toFill = Nothing
                Dim count = CLng(width) * height * 2
                If count <= 0 OrElse count > Integer.MaxValue - 64 Then Return
                Dim taken As Single() = Nothing
                SyncLock Gate
                    taken = _values
                    _values = Nothing
                    Dim current As Object = Nothing
                    If taken IsNot Nothing AndAlso taken.Length = count AndAlso _owner IsNot Nothing AndAlso
                       _owner.TryGetTarget(current) AndAlso current Is owner AndAlso String.Equals(_key, key, StringComparison.Ordinal) Then
                        ready = taken
                        Return
                    End If
                    _owner = Nothing
                    _key = Nothing
                End SyncLock
                If taken IsNot Nothing AndAlso taken.Length = count Then
                    toFill = taken
                    Return
                End If
                taken = Nothing
                Try
                    ' Ohne Nullen vorweg: die Bandschleife beschreibt jede Stelle, und nur ein
                    ' vollstaendig gefuellter Vorrat kommt ueber Put zurueck.
                    toFill = GC.AllocateUninitializedArray(Of Single)(CInt(count))
                Catch ex As OutOfMemoryException
                    toFill = Nothing
                End Try
            End Sub

            ''' <summary>Legt den Vorrat nach einem vollstaendigen Lauf zurueck.</summary>
            Friend Shared Sub Put(owner As Object, key As String, values As Single())
                If values Is Nothing OrElse owner Is Nothing Then Return
                SyncLock Gate
                    _values = values
                    _owner = New WeakReference(Of Object)(owner)
                    _key = key
                End SyncLock
            End Sub

            ''' <summary>Gibt den Vorrat frei; der 16-Bit-Zwischenspeicher ruft das, wenn er geht
            ''' oder eine andere Datei aufnimmt.</summary>
            Friend Shared Sub Drop()
                SyncLock Gate
                    _values = Nothing
                    _owner = Nothing
                    _key = Nothing
                End SyncLock
            End Sub

            ''' <summary>Belegte Bytes, fuer Messungen.</summary>
            Friend Shared ReadOnly Property Bytes As Long
                Get
                    SyncLock Gate
                        Return If(_values Is Nothing, 0L, CLng(_values.Length) * 4L)
                    End SyncLock
                End Get
            End Property
        End Class

        ''' <summary>Aus linearen 16-Bit-Daten eine fertige 8-Bit-Bitmap: Belichtungsrampe,
        ''' ACR3-Kurve, Objektivkorrektur, Dither.
        '''
        ''' EIGENE FUNKTION, weil der Zeiger aus zwei Quellen kommt: frisch aus LibRaws Puffer
        ''' oder aus dem 16-Bit-Zwischenspeicher. Beide Wege muessen dasselbe rechnen, sonst saehe
        ''' ein Bild nach dem Umschalten anders aus als nach dem Oeffnen.</summary>
        Private Shared Function BuildFrom16Bit(data As IntPtr, width As Integer, height As Integer,
                                               lens As LensDataService.Korrektur,
                                               baseEv As Double, normalization As Double,
                                               knee As Double, sliderEv As Double,
                                               shadowSaturation As Single(),
                                               toneMatrix As Single(),
                                               Optional fringeOwner As Object = Nothing,
                                               Optional magentaRecovery As Boolean = True,
                                               Optional brightColor As BrightColorRequest = Nothing,
                                               Optional cameraProfile As CameraProfileStage = Nothing,
                                               Optional profileNeutral As Single() = Nothing,
                                               Optional fraction As Byte() = Nothing) As SKBitmap
            ' <fraction>: der Rest zu <data> (RawDecodeServiceOwnFloatDng.vb), Nothing ohne.
            ' <cameraProfile>, <profileNeutral>: das Kameraprofil und die Multiplikatoren der Daten
            ' (RawDecodeServiceCameraProfile.vb). Ohne beides bitgleich wie vorher.
            Dim bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque))
            Dim deep As SKBitmap = Nothing
            Try
                ' ZEILENWEISE direkt in die Bitmap. Ein 8-Bit-Vollbildpuffer waere bei 45
                ' Megapixeln rund 180 MB auf dem Haufen fuer grosse Objekte und wuerde danach
                ' noch einmal komplett kopiert; die Bitmapzeile kann breiter sein als das Bild,
                ' deshalb laeuft der Versatz ueber RowBytes und nicht ueber die Breite.
                Dim targetPtr = bitmap.GetPixels()
                If targetPtr = IntPtr.Zero Then
                    bitmap.Dispose()
                    Return Nothing
                End If
                Dim targetStride = bitmap.RowBytes
                Dim rowLength = width * 4
                ' DIE RAMPE FOLGT DEM DATENBEREICH. Liegen dieselben Sensorwerte um den
                ' Normierungsfaktor tiefer, muessen Weisspunkt und Schwarzpunkt mit: eine
                ' Halbierung der Daten ist eine Blendenstufe auf der Grundbelichtung, und der
                ' Schwarzabzug ist ein Anteil des Bereichs. Mit diesem Ausgleich allein bleibt das
                ' Bild, was es war - die eigentliche Lichterrettung ist das Knie.
                ' Linear (Filmnegativ) ohne Grundbelichtung und ohne Daempfung der Tiefen.
                Dim linear = knee = LinearToneKnee
                Dim ramp = If(linear, LinearToneRampFor(normalization), ToneRampFor(baseEv, normalization, sliderEv))
                Dim profileRequest As ProfileToneRequest = Nothing
                Dim profileKey = ApplyCameraProfile(cameraProfile, profileNeutral, linear, toneMatrix, ramp, sliderEv, normalization, profileRequest)
                ' Verlangt die Ausgabe 16 Bit, nimmt derselbe Lauf das tiefe Bild mit
                ' (RawDecodeServiceDeep.vb, BeginDeepCapture); die 8-Bit-Zeilen bleiben dieselben.
                deep = StartDeepCapture(width, height, lens, baseEv, knee, sliderEv, shadowSaturation, magentaRecovery,
                                        If(brightColor Is Nothing, 0, brightColor.Version), profileKey)
                Dim deepPtr = If(deep Is Nothing, IntPtr.Zero, deep.GetPixels())
                Dim deepStride = If(deep Is Nothing, 0, deep.RowBytes)
                Convert16Rows(data, width, height,
                              Sub(y, row) Marshal.Copy(row, 0, IntPtr.Add(targetPtr, y * targetStride), rowLength),
                              lens, ramp.ExposureEv, ramp.BlackLevel, knee, If(linear, Nothing, shadowSaturation), toneMatrix,
                              If(deep Is Nothing, Nothing,
                                 Sub(y As Integer, row As Short()) Marshal.Copy(row, 0, IntPtr.Add(deepPtr, y * deepStride), rowLength)),
                              fringeOwner:=fringeOwner, magentaRecovery:=magentaRecovery, brightColor:=brightColor,
                              profileRequest:=profileRequest, fraction:=fraction)
                KeepCapturedDeep(deep)
                deep = Nothing
                Return bitmap
            Catch ex As OperationCanceledException
                ' Ergebnis nicht mehr gebraucht: kein Fehler, das halbe Bild geht weg.
                deep?.Dispose()
                bitmap.Dispose()
                Return Nothing
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.BuildFrom16Bit", ex)
                deep?.Dispose()
                bitmap.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary>Dieselbe Datei noch einmal umsetzen, ohne LibRaw zu bemuehen. Nothing, wenn
        ''' der Zwischenspeicher eine andere Datei haelt.</summary>
        Private Shared Function TryBuildFromCachedRaw(path As String, writeTime As DateTime, demosaic As Integer,
                                                      lens As LensDataService.Korrektur,
                                                      baseEv As Double, knee As Double, sliderEv As Double,
                                                      halfSize As Boolean,
                                                      Optional modelDenoise As Double = -1,
                                                      Optional deep As Boolean = False,
                                                      Optional highlightColorVersion As Integer = 0,
                                                      Optional cameraProfile As CameraProfileStage = Nothing,
                                                      Optional modelDenoiseMethod As RawDenoiseMethod = Nothing,
                                                      Optional legacyMonochrome As Boolean = False) As SKBitmap
            ' <legacyMonochrome>: die Fassung 0 einer Schwarzweisskamera (RawDecodeServiceMonochrome.vb);
            ' Normierung und Matrix der beiden Fassungen sind verschieden, fuer jede andere Datei immer False.
            ' <deep>: statt des 8-Bit-Bilds das tiefe fuer die 16-Bit-Ausgabe (RawDecodeServiceDeep.vb).
            ' <highlightColorVersion>: Fassung der Farbe heller Flaechen; sie wirkt beim Umsetzen, die
            ' gesicherten Daten sind fuer jede Fassung dieselben.
            Dim bytes As Byte() = Nothing
            Dim fraction As Byte() = Nothing
            Dim width = 0, height = 0
            Dim normalization = 1.0
            Dim toneMatrix As Single() = Nothing
            Dim cameraClip As Double() = Nothing
            Dim pullClip As Double() = Nothing
            Dim profileNeutral As Single() = Nothing
            SyncLock _cacheLock
                If Cache.RawBytes Is Nothing Then Return Nothing
                If Cache.RawHalf <> halfSize OrElse Cache.RawLegacyMonochrome <> legacyMonochrome Then Return Nothing
                If Not String.Equals(Cache.RawPath, path, StringComparison.Ordinal) Then Return Nothing
                If Cache.RawWriteTime <> writeTime OrElse Cache.RawDemosaic <> demosaic Then Return Nothing
                If Cache.RawUnclip <> ConfiguredHighlightUnclip() Then Return Nothing
                If Cache.RawColorPath <> ColorPathState() Then Return Nothing
                ' Die REFERENZ unter der Sperre nehmen, das Feld selbst danach nicht mehr
                ' anfassen: der Inhalt wird nach dem Fuellen nie wieder veraendert, nur das Feld
                ' zeigt irgendwann woandershin.
                bytes = Cache.RawBytes
                fraction = Cache.RawFraction
                width = Cache.RawWidth
                height = Cache.RawHeight
                normalization = Cache.RawNormalization
                toneMatrix = Cache.RawToneMatrix
                cameraClip = Cache.RawCameraClip
                pullClip = Cache.RawPullClip
                profileNeutral = Cache.RawProfileNeutral
            End SyncLock

            ' Lineares Licht ohne die Korrektur rosa Lichter (siehe Convert16Rows).
            Dim magenta = Not IsLinearLightSource(path)
            Dim pin = GCHandle.Alloc(bytes, GCHandleType.Pinned)
            Try
                ' Der Drehpunkt des Kontrasts, falls er seit dem Ablegen verloren ging; dieselben Daten,
                ' derselbe Wert (RawDecodeServiceContrastPivot.vb).
                If magenta AndAlso Not HasContrastPivot(path, halfSize) Then
                    NoteContrastPivot(path, halfSize, pin.AddrOfPinnedObject(), width, height, toneMatrix, normalization)
                End If
                ' Die gemessenen Klemmgrenzen fuer den Kanalzug der Fassung, einmal je gesicherten Daten
                ' (aus den verrauschten, auch wenn danach aus dem Entrauschten umgesetzt wird).
                If highlightColorVersion >= 1 AndAlso pullClip Is Nothing AndAlso cameraClip IsNot Nothing AndAlso magenta Then
                    pullClip = VersionPullClip(pin.AddrOfPinnedObject(), width, height, cameraClip)
                    SyncLock _cacheLock
                        If Cache.RawBytes Is bytes Then Cache.RawPullClip = pullClip
                    End SyncLock
                End If
                Dim brightColor = BrightColorFor(highlightColorVersion, pullClip)
                ' Mit Entrauschen aus dessen Ergebnis (RawDecodeServiceModelDenoise.vb).
                Dim denoisedSource = ModelDenoisedSource(path, pin.AddrOfPinnedObject(), width, height, modelDenoise, toneMatrix, modelDenoiseMethod)
                If denoisedSource IsNot Nothing Then
                    Dim denoisedPin = GCHandle.Alloc(denoisedSource, GCHandleType.Pinned)
                    Try
                        If deep Then
                            Return BuildDeepFrom16Bit(denoisedPin.AddrOfPinnedObject(), width, height, lens, baseEv, normalization,
                                                      knee, sliderEv, ShadowSaturationForFile(path), toneMatrix,
                                                      brightColor:=brightColor, cameraProfile:=cameraProfile, profileNeutral:=profileNeutral)
                        End If
                        Return BuildFrom16Bit(denoisedPin.AddrOfPinnedObject(), width, height, lens, baseEv, normalization,
                                              knee, sliderEv, ShadowSaturationForFile(path), toneMatrix, denoisedSource,
                                              brightColor:=brightColor, cameraProfile:=cameraProfile, profileNeutral:=profileNeutral)
                    Finally
                        denoisedPin.Free()
                    End Try
                End If
                If deep Then
                    Return BuildDeepFrom16Bit(pin.AddrOfPinnedObject(), width, height, lens, baseEv, normalization, knee, sliderEv,
                                              ShadowSaturationForFile(path), toneMatrix, magenta, brightColor,
                                              cameraProfile:=cameraProfile, profileNeutral:=profileNeutral, fraction:=fraction)
                End If
                Return BuildFrom16Bit(pin.AddrOfPinnedObject(), width, height, lens, baseEv, normalization, knee, sliderEv,
                                      ShadowSaturationForFile(path), toneMatrix, bytes, magenta, brightColor,
                                      cameraProfile:=cameraProfile, profileNeutral:=profileNeutral, fraction:=fraction)
            Finally
                pin.Free()
            End Try
        End Function

        ''' <summary>Ausgabetiefe, die von LibRaw angefordert wird. DERZEIT 16, und das ist
        ''' VORAUSSETZUNG, nicht Option: die Basisstufe rechnet linear, und lineare Daten in 8 Bit
        ''' haetten in den Tiefen nur eine Handvoll Stufen, bevor die Tonkurve sie hochzieht.
        ''' Die Abwaegung darunter stammt aus der Zeit, als die Stufe noch gamma-kodiert ankam;
        ''' sie steht als Begruendung der Kosten weiter da, nicht als offene Wahl.
        '''
        ''' Mit 16 dekodiert LibRaw mit voller Tiefe und Convert16 quantisiert mit
        ''' Bayer-Dither statt durch Abschneiden. Gemessen bringt das wenig: an der dunkelsten
        ''' 64x64-Kachel eines Konzert-RAW 481 statt 459 unterscheidbare Farbwerte (+5 %),
        ''' Chroma-Median unveraendert - Sensorrauschen dithert dort bereits selbst. Spuerbar
        ''' waere es nur auf rauscharmen dunklen Flaechen. Dagegen steht LibRaws doppelt so
        ''' grosser Zwischenpuffer (20 MP: 121 statt 60 MB, bei 45 MP 270 statt 135).
        '''
        ''' Der 16-Bit-Zweig in DecodeCore und Convert16 bleiben deshalb lauffaehig stehen; die
        ''' Diagnose ruft Convert16 direkt auf, damit er nicht unbemerkt verrottet. Umschalten
        ''' ist genau diese eine Zahl.</summary>
        Private Const DecodeOutputBits As Integer = 16

        ''' <summary>Behandlung der Lichter im Decode. 0 ist BESCHNITT, und das ist LibRaws eigene
        ''' Vorgabe - gesetzt wird sie trotzdem ausdruecklich, damit eine andere Fassung der
        ''' Bibliothek die Zahl nicht stillschweigend verschieben kann.
        '''
        ''' MODUS 2 (BLEND) IST GEMESSEN UND VERWORFEN, und zwar nicht wegen der Lichter, sondern
        ''' wegen der HELLIGKEIT: der Modus entscheidet in LibRaw auch die Normierung. Unter
        ''' Beschnitt ist der Bezug das MINIMUM der Referenzmultiplikatoren, unter Blend ihr
        ''' MAXIMUM - das ganze Bild wird also um deren Verhaeltnis dunkler. Gemessen an zwei
        ''' Motiven ueber dcraw_emu (linear, 16 Bit): Mittelwert 1389,8 auf 672,8 und 4083,8 auf
        ''' 2180,9, also Faktor 2,07 und 1,87, bei einem gerechneten max/min von 2,12. Der
        ''' Spitzenwert erreicht dabei nicht mehr den Vollausschlag (47955 bzw. 50074 von 65535).
        '''
        ''' Als Einstellung angeboten waere das eine Falle: es sieht aus wie eine Lichterrettung
        ''' und ist eine Blendenstufe. Wer es einbaut, muss die Basisstufe um genau diesen Faktor
        ''' gegenrechnen - der ist seit dem 06.09.2026 aus <c>pre_mul</c> auch bekannt - und die
        ''' Kennlinie danach neu messen. Nicht ohne das.
        '''
        ''' GENAU DAS IST SEIT DEM 21.09.2026 GEBAUT, siehe <see cref="HighlightRecoveryMode"/>
        ''' und <see cref="NormalizationFactor"/>. Dieser Modus hier bleibt die Vorgabe.</summary>
        Private Const HighlightMode As Integer = 0

        ''' <summary>Der Lichtermodus der LICHTERRETTUNG: 1, also ENTKLEMMEN.
        '''
        ''' WARUM NICHT DIE REKONSTRUKTION (Modi ab 3). Gemessen mit der Lichterprobe an zwei
        ''' Dateien mit ausgebranntem Himmel: die Modi 3, 5 und 9 unterscheiden sich vom blossen
        ''' Entklemmen um ein HUNDERTSTEL einer 8-Bit-Stufe. LibRaws "Rekonstruktion"
        ''' rekonstruiert nichts; was ein Umstieg bringt, ist allein die Kopffreiheit.
        '''
        ''' WARUM AUCH NICHT MODUS 2 (Blend). Er holt weniger: 70 statt 84 Prozent der teilweise
        ''' ausgefressenen Bildpunkte, und 0,43 statt 0,82 Blendenstufen Kopffreiheit.
        '''
        ''' DER PREIS, den <see cref="NormalizationFactor"/> gegenrechnet: ab Modus 1 normiert
        ''' LibRaw auf das MAXIMUM der Referenzmultiplikatoren statt auf ihr Minimum, das ganze
        ''' Bild liegt also um deren Verhaeltnis tiefer.</summary>
        Private Const HighlightRecoveryMode As Integer = 1

        ''' <summary>Das Knie der Lichterschulter, das die Lichterrettung benutzt. 1,0 waere kein
        ''' Ausrollen, also harter Beschnitt wie ohne Rettung.
        '''
        ''' <para>GEMESSEN, nicht gewaehlt (<c>rawsweep --knie</c>, zehn Dateien aus acht
        ''' Formaten). Der Anteil ausgefressener Stellen gegen den mittleren Verlust dort, wo
        ''' heute schon Zeichnung ist, in 8-Bit-Stufen:</para>
        '''
        ''' <code>
        ''' Knie    350D: aus / Verlust    LX3: aus / Verlust    ohne Lichter: Verlust
        ''' 1,00    0,946 %      0,00      42,2 %      -1,24     0,00 bis 0,01
        ''' 0,70    0,163 %      0,04      22,6 %      -0,52     0,00 bis 0,01
        ''' 0,60    0,040 %      0,11       9,9 %       0,17     0,00 bis 0,03
        ''' 0,50    0,015 %      0,28       4,6 %       1,11     0,00 bis 0,14
        ''' </code>
        '''
        ''' <para>0,45 ist bewusst die sichtbarere Vorgabe: Sie holt gegenueber 0,50 weitere
        ''' Zeichnung aus den Lichtern, kostet vorhandene Lichter aber mehr. Bei der DNG
        ''' RYN03000 sinkt der ausgefressene Anteil damit von 1,597 auf 1,437 Prozent; der
        ''' mittlere Verlust in schon gezeichneten Lichtern steigt von 0,53 auf 0,75 Stufen.
        ''' Dateien ohne ausgefressene Lichter bleiben unveraendert.</para>
        '''
        ''' <para>DASS DIE SCHULTER UEBERHAUPT ETWAS BRINGT, widerspricht der Messung von 2026-08
        ''' nur scheinbar: die lief mit Lichtermodus Beschnitt, also ohne irgendetwas oberhalb des
        ''' Weisspunktes, das die Schulter haette aufnehmen koennen. Erst das Entklemmen gibt ihr
        ''' etwas zu tun.</para></summary>
        Public Const HighlightRecoveryKnee As Double = 0.45

        ''' <summary>Das Knie bei Lichter -100. Der Lichter-Regler zieht es nach unten linear von
        ''' <see cref="HighlightRecoveryKnee"/> bis hierher (ImageAdjustments.RawHighlightKnee):
        ''' je weiter er steht, desto mehr der Reserve ueber Weiss rollt die Schulter ins Bild.
        '''
        ''' <para>GEMESSEN (2026-10-21, Reglereichung, Messschalter REGLER_LICHTER_KNIE und
        ''' REGLER_LICHTER_KNIE_START, dL je Band des eigenen Nullbilds). An 29 Bildern mit
        ''' ausgefressenen Lichtern wirkte Lichter -100 mit festem Knie nur etwa halb so stark wie
        ''' beim Referenzprogramm (L 95 bis 98: -6,8 gegen -11,7), mit 0,05 trifft es jedes Band
        ''' ab L 80 auf eine halbe Stufe (-11,3). An den 89 Eichbildern steigt es in L 80 bis 90
        ''' von -15,9 auf -18,4 (Referenz -19,9). Ein Knie bis 0,15 bleibt in beiden Saetzen
        ''' schwaecher und bessert Lichter -50 kaum.</para></summary>
        Public Const HighlightKneeAtFullLowering As Double = 0.05

        ''' <summary>KEIN Knie, sondern die Anweisung, linear zu entwickeln: ohne Grundbelichtung,
        ''' ohne ACR3-Kurve, ohne Lichterschulter und ohne Daempfung der Tiefen. Der Weisspunkt des
        ''' Sensors landet auf 1, das Ergebnis ist lineares Licht in sRGB-Kodierung. Gebraucht vom
        ''' Filmnegativ (ImageAdjustments.NegativeDevelopsLinear): die Umkehr rechnet
        ''' mit der Durchlaessigkeit des Films, und jede Kurve davor verbiegt das Verhaeltnis
        ''' zwischen Filmbasis und dichtem Bereich je Kanal anders.
        '''
        ''' <para>Als Wert des Knies, weil das Knie schon jeden Weg kennt, den die Entwicklung nehmen
        ''' muss: den Schluessel beider Zwischenspeicher, die Tontabellen, das tiefe Bild, den halben
        ''' Decode der Kacheln und den Neuaufbau des Arbeitsbilds im Editor. Ein Knie ist sonst
        ''' immer groesser als 0, der Wert ist also eindeutig.</para></summary>
        Public Const LinearToneKnee As Double = -1.0

        ''' <summary>Die Rampe der linearen Entwicklung (<see cref="LinearToneKnee"/>): nur der
        ''' Ausgleich des Datenbereichs (<see cref="ToneRampFor"/>), ohne Grundbelichtung und ohne
        ''' Schwarzabzug.</summary>
        Friend Shared Function LinearToneRampFor(normalization As Double) As ToneRamp
            If Not Double.IsFinite(normalization) OrElse normalization <= 1.0 Then Return New ToneRamp(0.0, 0.0)
            Return New ToneRamp(Math.Log(normalization, 2.0), 0.0)
        End Function

        ''' <summary>Um wie viel tiefer LibRaw dieselben Sensorwerte legt, sobald der Lichtermodus
        ''' nicht mehr Beschnitt ist: das Verhaeltnis von groesstem zu kleinstem
        ''' Referenzmultiplikator. Unter Beschnitt teilt LibRaw durch das Minimum, ab Modus 1 durch
        ''' das Maximum.
        '''
        ''' 1.0, wenn sich die Multiplikatoren nicht lesen lassen - dann bleibt die Rampe, wie sie
        ''' ist, und die Lichterrettung wirkt eben nicht. Ein GERATENER Faktor waere hier das
        ''' Schlimmste: er verschoebe die Grundhelligkeit, an der die ganze Kennlinie haengt.
        '''
        ''' Der vierte Multiplikator ist bei dreifarbigen Sensoren oft Null; LibRaw setzt ihn dann
        ''' auf den Gruenwert, und dasselbe tut diese Rechnung.</summary>
        Private Shared Function NormalizationFactor(preMul As Single()) As Double
            If preMul Is Nothing OrElse preMul.Length < 3 Then Return 1.0
            Dim values(3) As Double
            For i = 0 To 2
                values(i) = preMul(i)
            Next
            values(3) = If(preMul.Length > 3 AndAlso preMul(3) > 0.0F, CDbl(preMul(3)), values(1))

            Dim smallest = Double.MaxValue
            Dim largest = 0.0
            For i = 0 To 3
                If Not Double.IsFinite(values(i)) OrElse values(i) <= 0.0 Then Return 1.0
                smallest = Math.Min(smallest, values(i))
                largest = Math.Max(largest, values(i))
            Next
            If smallest <= 0.0 Then Return 1.0
            Dim factor = largest / smallest
            ' Eine Datei, deren Multiplikatoren praktisch gleich sind, hat keine Kopffreiheit zu
            ' verschenken; eine mit einem absurden Verhaeltnis ist kaputt gelesen.
            If Not Double.IsFinite(factor) OrElse factor < 1.0 OrElse factor > 8.0 Then Return 1.0
            Return factor
        End Function

        ''' <summary>Weisspunkt und Schwarzpunkt der Belichtungsrampe, als Paar.</summary>
        Friend Structure ToneRamp
            Public ReadOnly ExposureEv As Double
            Public ReadOnly BlackLevel As Double
            Public Sub New(exposureEv As Double, blackLevel As Double)
                Me.ExposureEv = exposureEv
                Me.BlackLevel = blackLevel
            End Sub
        End Structure

        ''' <summary>Die Rampe fuer einen um <paramref name="normalization"/> tiefer liegenden
        ''' Datenbereich - also der AUSGLEICH des Lichtermodus, noch ohne Lichterrettung.
        '''
        ''' <para>DIE RECHNUNG. Liegen dieselben Sensorwerte um den Faktor F tiefer, muss die
        ''' Rampe dasselbe Ergebnis liefern, wenn man sie um F mitzieht: aus dem Weisspunkt
        ''' <c>1/2^ev</c> wird <c>1/(F*2^ev)</c>, also <c>ev + log2(F)</c>, und der Schwarzabzug
        ''' ist ein ANTEIL des Bereichs und wird durch F geteilt. Beides zusammen laesst jeden
        ''' Bildpunkt unterhalb des alten Weisspunktes dort, wo er war - und genau das ist die
        ''' Aussage, die die Lichterprobe nachprueft.</para>
        '''
        ''' <para>WAS SIE NICHT TUT: die Lichter zurueckholen. Dafuer muss der Weisspunkt darunter
        ''' noch einmal angehoben werden, und das kostet Helligkeit - siehe die Aufrufstelle.</para></summary>
        ''' <param name="sliderEv">Der Teil von <paramref name="baseEv"/>, der vom Belichtungsregler
        ''' kommt (ImageAdjustments.RawExposureEv). Ist er positiv, schrumpft der
        ''' Schwarzabzug mit dem Weisspunkt der Rampe, um 2^sliderEv: mit festem Abzug lagen die
        ''' tiefsten Toene bei +1 rund 2 L, bei +2 rund 5 L unter dem Referenzprogramm, so geschrumpft
        ''' noch 0,1 und 1,0 (LIGHTROOM_ANGLEICH.md, „Zwei Varianten der RAW-Stufe"). Die
        ''' Grundbelichtung der Kamera bleibt aussen vor: auf ihr ist der Abzug geeicht. Bei 0 oder
        ''' darunter die Rampe wie bisher, bitgleich; negativ traf es schon.</param>
        Friend Shared Function ToneRampFor(baseEv As Double, normalization As Double,
                                           Optional sliderEv As Double = 0.0) As ToneRamp
            Dim black = BlackSubtraction
            If sliderEv > 0.0 Then black /= 2.0 ^ sliderEv
            If Not Double.IsFinite(normalization) OrElse normalization <= 1.0 Then
                Return New ToneRamp(baseEv, black)
            End If
            Return New ToneRamp(baseEv + Math.Log(normalization, 2.0), black / normalization)
        End Function

        ''' <summary>LibRaws Nachfuehrung des Weisspunkts, AUSGESCHALTET (0).
        '''
        ''' WAS SIE TUT: <c>adjust_maximum</c> senkt den angenommenen Maximalwert des Sensors auf
        ''' den GEMESSENEN Hoechstwert DIESER Aufnahme, sofern der zwischen Schwelle und
        ''' Datenblattwert liegt. Bei LibRaws Vorgabe 0,75 wird jedes Bild, dessen hellster Punkt
        ''' zwischen 75 und 100 Prozent liegt, um genau dieses Verhaeltnis heller gerechnet - bis
        ''' zum Faktor 1,33. Der Helligkeitsmassstab haengt damit am MOTIV: dieselbe Kamera,
        ''' dieselbe Belichtung, einmal mit und einmal ohne Glanzlicht im Bild, ergibt zwei
        ''' verschiedene Helligkeiten.
        '''
        ''' GENAU DAS WOLLEN WIR NICHT. Auto-Bright ist aus demselben Grund aus: die Basisstufe
        ''' soll eine feste, motivunabhaengige Grundentwicklung liefern, auf der die Regler
        ''' aufsetzen. Eine zweite Automatik daneben, die nur manchmal zuschlaegt, macht die
        ''' Wiedergabe unvorhersagbar.
        '''
        ''' GEMESSEN ueber dcraw_emu mit unseren Decode-Parametern (linear, 16 Bit, AHD, Beschnitt,
        ''' Kamera-Weissabgleich), Vorgabe 0,75 gegen 0, neun RAW-Dateien aus neun Formaten:
        ''' VIER blieben bitgleich (Canon CR3, Pentax PEF, Olympus ORF, ein DNG), bei den uebrigen
        ''' fuenf war die Vorgabe heller - Fuji RAF um 0,04 Prozent, Leica DNG 0,7, Nikon NEF 0,9,
        ''' Panasonic RW2 5,2, Sony ARW 6,9 (also bis zu 0,1 Blendenstufen). Es ist damit kein
        ''' theoretischer Punkt, sondern eine Verschiebung, die man sieht, und sie faellt je Datei
        ''' anders aus.
        '''
        ''' WAS DARAN OFFEN BLEIBT: die Eichung der Belichtungsrampe (Grundbelichtung, siehe
        ''' Convert16) und die Kameratabelle sind mit LibRaws Nachfuehrung gemessen worden. Fuer
        ''' die Ankerkamera ist das folgenlos, soweit belegbar - die Canon-Datei der Pruefstrecke
        ''' ist eine der vier bitgleichen. Fuer die betroffenen Modelle verschiebt sich die
        ''' Grundhelligkeit um den gemessenen Betrag; das Zurueckstellen waere diese eine
        ''' Zahl.</summary>
        Private Const AdjustMaximumThreshold As Single = 0.0F

        ''' <summary>LibRaws Nummer fuer das voreingestellte Verfahren. NACHGEMESSEN, nicht
        ''' angenommen: ein Decode ohne gesetztes Verfahren liefert bitgleich dieselben Bilddaten
        ''' wie <c>libraw_set_demosaic(3)</c>, also AHD. Die 0 daneben ist die lineare
        ''' Interpolation und waere ein sichtbarer Rueckschritt.</summary>
        Private Const DefaultDemosaic As Integer = 3

        ''' <summary>Der Name aus den Einstellungen als LibRaw-Nummer. Die Zuordnung steht NUR hier;
        ''' gespeichert wird der Name, damit eine verschobene Nummer in einer anderen
        ''' LibRaw-Fassung nicht stillschweigend ein anderes Verfahren waehlt.</summary>
        Private Shared Function DemosaicNumber(name As String) As Integer
            Select Case AppSettingsService.NormalizeRawDemosaicAlgorithm(name)
                Case "VNG" : Return 1
                Case "PPG" : Return 2
                Case "DCB" : Return 4
                Case "DHT" : Return 11
                Case Else : Return DefaultDemosaic ' AHD
            End Select
        End Function

        ''' <summary>LibRaws Nummer fuer die X-Trans-Interpolation mit der gewaehlten Zahl an
        ''' Durchgaengen. An einem X-Trans-Bild kennt LibRaw nur drei Wege (dcraw_process): 0 linear,
        ''' 1 VNG, 2 xtrans_interpolate(1), jede Nummer ab 3 xtrans_interpolate(3).</summary>
        Private Shared Function XTransDemosaicNumber(passes As Integer) As Integer
            Return If(AppSettingsService.NormalizeRawXTransPasses(passes) = 1, 2, 3)
        End Function

        ''' <summary>Woran die Zwischenspeicher das eingestellte Verfahren erkennen, oder die Vorgabe,
        ''' wenn die Einstellungen nicht lesbar sind. Der Decode darf daran nicht scheitern.
        '''
        ''' Das ist NICHT die Nummer fuer LibRaw (die setzt <see cref="DemosaicForHandle"/> erst
        ''' nach dem Oeffnen, wenn das Muster der Datei bekannt ist), sondern die Kennung beider
        ''' Wahlen, Bayer-Verfahren und X-Trans-Durchgaenge. Gebraucht wird sie VOR dem Oeffnen, in
        ''' den Schluesseln des Decode-, Roh- und Entrausch-Zwischenspeichers und im Kopf der .fpdnz.
        ''' Stehen die Durchgaenge so, wie LibRaw sie vorher aus dem Bayer-Verfahren ableitete
        ''' (AppSettingsService.LegacyRawXTransPasses), ist sie die alte Nummer: beide Dateiarten
        ''' ergeben dann dasselbe Bild wie zuvor, und vorhandene .fpdnz-Dateien gelten weiter. Jede
        ''' andere Paarung bekommt 100 je Durchgang dazu und ist damit eindeutig.</summary>
        Private Shared Function ConfiguredDemosaic() As Integer
            Try
                Dim settings = AppSettingsService.Load()
                Dim bayer = DemosaicNumber(settings.RawDemosaicAlgorithm)
                Dim passes = AppSettingsService.NormalizeRawXTransPasses(settings.RawXTransPasses)
                If passes = AppSettingsService.LegacyRawXTransPasses(settings.RawDemosaicAlgorithm) Then Return bayer
                Return bayer + 100 * passes
            Catch
                Return DefaultDemosaic
            End Try
        End Function

        ''' <summary>Die Nummer fuer libraw_set_demosaic an einer GEOEFFNETEN Datei: fuer X-Trans
        ''' (filters = 9) aus den X-Trans-Durchgaengen, sonst aus dem Bayer-Verfahren. So wirkt die
        ''' Bayer-Wahl an einer RAF nicht mehr mit und die X-Trans-Wahl nicht an einer Bayer-Datei.
        ''' Ohne lesbares Muster (Handle noch nicht geoeffnet, fehlender Einstieg) gilt das
        ''' Bayer-Verfahren; der Decode setzt die Nummer nach dem Oeffnen ohnehin noch einmal.</summary>
        Private Shared Function DemosaicForHandle(handle As IntPtr) As Integer
            Dim settings As AppSettings
            Try
                settings = AppSettingsService.Load()
            Catch
                Return DefaultDemosaic
            End Try
            If IsXTransHandle(handle) Then Return XTransDemosaicNumber(settings.RawXTransPasses)
            Return DemosaicNumber(settings.RawDemosaicAlgorithm)
        End Function

        ''' <summary>Traegt die geoeffnete Datei Fujis 6x6-Muster? Gelesen wird iparams.filters wie in
        ''' <see cref="ReadSensorPattern"/>; 9 ist dort X-Trans. Alles Unlesbare heisst nein.</summary>
        Private Shared Function IsXTransHandle(handle As IntPtr) As Boolean
            If handle = IntPtr.Zero OrElse _getIparams Is Nothing Then Return False
            Try
                Dim iparams = _getIparams(handle)
                If iparams = IntPtr.Zero Then Return False
                Return Marshal.ReadInt32(iparams, IparamsFiltersOffset) = 9
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Die Sensordaten werden immer unbeschnitten gelesen. Die fruehere Rueckfall-
        ''' Einstellung wurde entfernt: ein alter gespeicherter Wert darf den RAW-Decode nicht
        ''' mehr auf den historischen, beschnittenen Pfad schalten.</summary>
        Private Shared Function ConfiguredHighlightUnclip() As Boolean
            Return True
        End Function

        ' Offsets INNERHALB libraw_output_params_t. Die Basis dieses Feldes in libraw_data_t ist
        ' absichtlich nicht fest verdrahtet: sie liegt z.B. bei 5024 (LibRaw 0.21.4) bzw. 5232
        ' (0.22.2) und kann sich bei jeder Systembibliothek wieder verschieben.
        Private Const HalfSizeOffset As Integer = 136
        Private Const UseAutoWbOffset As Integer = 148
        Private Const OutputColorOffset As Integer = 160
        Private Const OutputBpsOffset As Integer = 200
        Private Const DemosaicOffset As Integer = 216
        Private Const UserBlackOffset As Integer = 220
        Private Const UserCblackOffset As Integer = 224
        Private Const UserSatOffset As Integer = 240
        Private Const ParamsSearchStart As Integer = 4096
        Private Const ParamsSearchEnd As Integer = 8192

        ''' <summary>Setzt params.half_size nur, wenn die params-Basis im nativen Handle eindeutig
        ''' belegt ist. Jede unbekannte LibRaw-Struktur bleibt damit beim sicheren Voll-Decode.</summary>
        Private Shared Function TryEnableHalfSize(handle As IntPtr) As Boolean
            Dim foundBase = FindParamsBase(handle)
            If foundBase < 0 Then Return False
            ' Ein frisch erzeugter LibRaw-Kontext hat half_size = 0. Das ist eine vierte,
            ' passive Plausibilitaetspruefung gegen zufaellige Treffermuster im Handle.
            If Marshal.ReadInt32(handle, foundBase + HalfSizeOffset) <> 0 Then Return False
            Marshal.WriteInt32(handle, foundBase + HalfSizeOffset, 1)
            Return True
        End Function

        ''' <summary>Setzt params.use_auto_wb: LibRaw rechnet den Weissabgleich aus dem Bild. Nur
        ''' fuer Dateien, deren Kamera auf Automatik stand und die den Wert nicht lesbar ablegen
        ''' (cam_mul[0] = -1, siehe DecodeCore). Wie bei half_size wird vorher geprueft, dass das
        ''' Feld seinen Vorgabewert 0 traegt.</summary>
        Private Shared Function TryEnableAutoWhiteBalance(handle As IntPtr) As Boolean
            Dim foundBase = FindParamsBase(handle)
            If foundBase < 0 Then Return False
            If Marshal.ReadInt32(handle, foundBase + UseAutoWbOffset) <> 0 Then Return False
            Marshal.WriteInt32(handle, foundBase + UseAutoWbOffset, 1)
            Return True
        End Function

        ''' <summary>Schwarz- und Weisspunkt fuer Kameras, bei denen LibRaw sie FALSCH liest.
        '''
        ''' DER FALL: die Canon EOS R6 Mark III (Issue #36). LibRaw 0.22.2 erkennt die Kamera, liest
        ''' aber Schwarzpunkt 0 und Kanalwerte 0/36/119/81, waehrend ihre Rohdaten auf einem Sockel
        ''' von 2048 stehen (abgedeckter Sensorrand: Median 2048). Jeder Bildpunkt behaelt den
        ''' Sockel, der Weissabgleich multipliziert ihn mit: das Bild kam flau und magenta heraus.
        '''
        ''' Die zweite Gruppe sind Canon-Weisspunkte je ISO: Canon legt den Weisspunkt je Datei ab,
        ''' und LibRaws Wert liegt bei einzelnen Modellen und ISO-Stufen daneben, zu tief (Lichter
        ''' brennen zu frueh aus) oder zu hoch (Ausgefressenes wird grau).
        '''
        ''' DIE WERTE STEHEN IN Resources/CameraBaselineTable.json, Abschnitt levelOverrides, je
        ''' Eintrag mit LibRaws eigenem Wert und der Herkunft daneben. Hier liegt nur der Verweis,
        ''' damit der Decode sie wie bisher
        ''' unter diesem Namen findet.
        '''
        ''' DER ZWEITE WERT IST DER TONUMFANG UEBER DEM SCHWARZPUNKT, nicht der rohe Weisspunkt.
        ''' LibRaw setzt params.user_sat erst NACH dem Abziehen des Schwarzpunkts als maximum ein
        ''' (dcraw_process.cpp); ein roher Weisspunkt laege um genau den Schwarzpunkt zu hoch, und
        ''' das Bild kaeme um diesen Anteil zu dunkel, die Lichter grau.
        '''
        ''' Schluessel sind Marke und Modell, wie LibRaw sie vereinheitlicht (normalized_make und
        ''' normalized_model), wahlweise mit der ISO dahinter; der Eintrag mit ISO geht vor. Ein
        ''' Eintrag mit ISO gilt NUR dort: an den uebrigen Stufen ist nichts gemessen, und dort
        ''' bleibt es bei LibRaw - ein geratener Wert waere schlimmer als ein gelegentlich falscher.
        ''' Statt der ISO darf auch der Name von LibRaws Dekoder dahinter stehen (ohne Klammern);
        ''' dieser Eintrag geht allen anderen vor. Schwarzpunkt -1 heisst: bei LibRaw lassen. Kennt
        ''' LibRaw eine Kamera eines Tages richtig, gehoert der Eintrag wieder heraus.
        '''
        ''' EIN EINTRAG OHNE WERTE (Schwarz -1, weder Umfang noch Weiss) haelt eine Canon bei LibRaws
        ''' Pegeln, statt sie ueber Canons ColorData laufen zu lassen. So die R-Serie (R5, R6, R7, R8,
        ''' R10, R50, R50 V): Canons SpecularWhiteLevel liegt dort 0,14 bis 0,52 Blendenstufen unter
        ''' dem Ende der Rohdaten, die gleichmaessig bis 16383 weiterlaufen; Adobe nimmt 16384 und
        ''' behaelt die Zeichnung darueber, LibRaws 16383 ebenso.</summary>
        Friend Shared ReadOnly LevelOverrides As Dictionary(Of String, (Black As Integer, Range As Integer, White As Integer)) = CameraBaselineTable.LevelOverrides

        ''' <summary>Der Name von LibRaws Dekoder fuer die offene Datei, ohne die Klammern, die LibRaw
        ''' anhaengt ("sony_arw6_load_raw"), oder leer. Gueltig nach open_file.
        '''
        ''' WOZU: die Sony ILCE-7M5 schreibt zwei Formate. Ihre verlustfrei komprimierten Dateien
        ''' laufen ueber sony_ljpeg_load_raw mit Schwarz 512 und Weiss 16383, und das stimmt. Die
        ''' Dateien im neuen komprimierten Format liest erst der Snapshot 202611, ueber
        ''' sony_arw6_load_raw, mit Schwarz 1024 und Weiss 39002; das Referenzprogramm nimmt in
        ''' derselben Skala 32800, das Bild kam rund 0,26 Blendenstufen zu dunkel. Modell und ISO
        ''' trennen die beiden Faelle nicht, der Dekoder tut es.</summary>
        Private Shared Function LevelDecoderName(handle As IntPtr) As String
            If _getDecoderInfo Is Nothing Then Return ""
            Try
                Dim info As DecoderInfo
                If _getDecoderInfo(handle, info) <> 0 OrElse info.Name = IntPtr.Zero Then Return ""
                Dim name = If(Marshal.PtrToStringAnsi(info.Name), "").Trim()
                If name.EndsWith("()", StringComparison.Ordinal) Then name = name.Substring(0, name.Length - 2)
                Return If(IsPlausibleText(name), name, "")
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Setzt Schwarz- und Weisspunkt aus <see cref="LevelOverrides"/>, falls die Kamera
        ''' dort steht. Muss nach open_file und vor dcraw_process laufen.
        '''
        ''' EINE C-SCHNITTSTELLE DAFUER GIBT ES NICHT, geschrieben wird in params.user_black,
        ''' user_cblack und user_sat. Die Basis findet <see cref="FindParamsBase"/> ueber drei
        ''' Landmarken; zusaetzlich muessen alle sechs Zielfelder noch LibRaws Vorgabe tragen
        ''' (user_black -1, user_cblack viermal -1000001, user_sat -1). Stimmt davon eines nicht,
        ''' passt der Aufbau nicht zu dieser Fassung, und es wird NICHTS geschrieben: dann
        ''' entwickelt LibRaw wie ohne Eintrag. Ein verschobener Aufbau kann so keinen falschen Wert
        ''' still ins Bild schreiben.</summary>
        Private Shared Function TryApplyLevelOverride(handle As IntPtr, path As String,
                                                     Optional chdkVersion As Integer = ImageAdjustments.CurrentChdkDevelopmentVersion) As Boolean
            If handle = IntPtr.Zero OrElse _getIparams Is Nothing Then Return False
            ' Eine eigene lineare DNG hat ihre Pegel schon; die der Kamera gelten nur fuer deren Rohwerte.
            If OwnLinearDngInfoOf(path).IsOwn Then Return False
            ' Ebenso eine umgewandelte lineare DNG; in der Fassung 0 bleibt es, wie es war.
            If ConvertedLinearFor(path, chdkVersion) IsNot Nothing Then Return False
            Dim iparams = _getIparams(handle)
            If iparams = IntPtr.Zero Then Return False
            Dim make = FixedText(iparams, IparamsNormalizedMakeOffset)
            Dim model = FixedText(iparams, IparamsNormalizedModelOffset)
            If Not IsPlausibleText(make) OrElse Not IsPlausibleText(model) Then Return False
            Dim camera = make.Trim() & "|" & model.Trim()
            Dim iso = 0.0
            If _getImgOther IsNot Nothing Then
                Dim other = _getImgOther(handle)
                If other <> IntPtr.Zero Then iso = InRange(ReadSingle(other, ImgOtherIsoOffset), 1.0, 10000000.0)
            End If
            Dim levels As (Black As Integer, Range As Integer, White As Integer)
            ' Ein Eintrag je Dekoder geht allen anderen vor: dieselbe Kamera schreibt je nach
            ' Aufnahmeformat verschiedene Pegel (siehe LevelDecoderName).
            Dim decoder = LevelDecoderName(handle)
            Dim entryKey = camera & "|" & decoder
            Dim found = decoder.Length > 0 AndAlso LevelOverrides.TryGetValue(entryKey, levels)
            If Not found Then
                entryKey = camera & "|" & CInt(Math.Round(iso)).ToString(Globalization.CultureInfo.InvariantCulture)
                found = iso > 0 AndAlso LevelOverrides.TryGetValue(entryKey, levels)
            End If
            Dim fromCanonLayout = False
            If Not found Then
                entryKey = camera
                If Not LevelOverrides.TryGetValue(camera, levels) Then
                    ' JEDE ANDERE CANON: Schwarz- und Weisspunkt aus Canons ColorData der Datei, wenn
                    ' die Fassung bekannt ist. LibRaw nimmt bei fast allen neueren Canons einen zu
                    ' hohen Weisspunkt (meist 16383 statt Canons SpecularWhiteLevel, den auch Adobe
                    ' uebernimmt): das Bild kam bis zu 0,8 Blendenstufen zu dunkel, und
                    ' Ausgefressenes wurde nie weiss. Gemessen an 96 Dateien von 40 Modellen.
                    ' Unbekannte Fassung: es bleibt bei LibRaw. Wo Adobe Canons Wert nicht nimmt
                    ' (R-Serie, 1D X Mark III), steht ein eigener Eintrag und dieser Weg greift nicht.
                    Dim canonLevels = CanonLevelsFromFile(handle, make, path)
                    If Not canonLevels.HasValue Then Return False
                    levels = (canonLevels.Value.Black, -1, canonLevels.Value.White)
                    fromCanonLayout = True
                End If
            End If
            ' Ein Eintrag ohne Werte haelt die Kamera bei LibRaw (siehe LevelOverrides): nichts wird
            ' geschrieben, und die Pegelabfrage meldet wie ohne Eintrag nichts.
            If levels.Black = -1 AndAlso levels.Range < 0 AndAlso levels.White < 0 Then Return False

            Dim base = FindParamsBase(handle)
            If base < 0 Then
                DiagnosticLogService.LogAlways("RawDecodeService.LevelOverride",
                    $"{make} {model}: Parameterstruktur nicht eindeutig gefunden - Schwarzpunkt bleibt bei LibRaw")
                Return False
            End If
            Const unsetCblack As Integer = -1000001
            If Marshal.ReadInt32(handle, base + UserBlackOffset) <> -1 OrElse
               Marshal.ReadInt32(handle, base + UserSatOffset) <> -1 Then Return False
            For i = 0 To 3
                If Marshal.ReadInt32(handle, base + UserCblackOffset + 4 * i) <> unsetCblack Then Return False
            Next

            ' Der Schwarzpunkt: fest aus dem Eintrag, aus Canons ColorData der Datei, oder je Datei
            ' aus dem abgedeckten Rand gemessen.
            Dim black = levels.Black
            Dim fromColorData = fromCanonLayout
            If black = ColorDataBlackMarker Then
                Dim layout As (Version As Integer, BlackWord As Integer, WhiteWord As Integer)
                Dim read As (Black As Integer, White As Integer)? = Nothing
                If CameraBaselineTable.LevelColorData.TryGetValue(entryKey, layout) Then
                    read = CanonColorData.TryReadLevels(path, layout.Version, layout.BlackWord, layout.WhiteWord)
                End If
                ' Ein Weisspunkt im Eintrag geht dem aus ColorData vor: beim EOS-1D X Mark III stimmt
                ' Canons Sockel mit Adobe, Canons SpecularWhiteLevel (14008) liegt aber 0,2
                ' Blendenstufen unter Adobes 16050 und schnitte Zeichnung ab.
                If read.HasValue Then
                    black = read.Value.Black
                    levels = (read.Value.Black, -1, If(levels.White >= 0, levels.White, read.Value.White))
                    fromColorData = True
                Else
                    ' Rueckfall: der Block ist nicht lesbar oder hat eine andere Fassung. Der Rand
                    ' liefert wenigstens den Sockel; der Weisspunkt bleibt dann bei LibRaw, sofern
                    ' der Eintrag keinen eigenen nennt.
                    DiagnosticLogService.LogAlways("RawDecodeService.LevelOverride",
                        $"{make} {model}, ISO {iso:F0}: ColorData nicht lesbar - Sockel aus dem Rand")
                    black = MeasuredBlackMarker
                    levels = (MeasuredBlackMarker, -1, levels.White)
                End If
            End If
            If black = MeasuredBlackMarker Then
                black = MeasureMaskedBlack(handle)
                If black < 0 Then
                    DiagnosticLogService.LogAlways("RawDecodeService.LevelOverride",
                        $"{make} {model}, ISO {iso:F0}: abgedeckter Rand nicht messbar - es bleibt bei LibRaw")
                    Return False
                End If
            End If
            ' Der Tonumfang ueber dem Schwarzpunkt, siehe LevelOverrides. Steht im Eintrag statt
            ' seiner der rohe Weisspunkt, ergibt er sich aus diesem, bei gemessenem Schwarzpunkt
            ' notfalls aus LibRaws eigenem Weisspunkt.
            Dim range = levels.Range
            If range < 0 AndAlso black >= 0 Then
                Dim white = levels.White
                If white < 0 AndAlso levels.Black = MeasuredBlackMarker AndAlso _getColorMaximum IsNot Nothing Then white = _getColorMaximum(handle)
                If white > black Then range = white - black
            End If

            If black >= 0 Then
                Marshal.WriteInt32(handle, base + UserBlackOffset, black)
                For i = 0 To 3
                    Marshal.WriteInt32(handle, base + UserCblackOffset + 4 * i, 0)
                Next
            End If
            If range > 0 Then Marshal.WriteInt32(handle, base + UserSatOffset, range)
            DiagnosticLogService.LogAlways("RawDecodeService.LevelOverride",
                $"{make} {model}, ISO {iso:F0}: " &
                If(black >= 0, $"Schwarzpunkt {black}{If(fromColorData, " (aus ColorData)", If(levels.Black = MeasuredBlackMarker, " (gemessen)", ""))}, ", "") &
                If(range > 0, $"Tonumfang {range} ", "") & "gesetzt (LibRaw liest ihn falsch)")
            Return True
        End Function

        ''' <summary>Schwarzpunkt im Eintrag: je Datei aus dem abgedeckten Sensorrand messen.
        '''
        ''' WARUM. Die EOS R6 Mark III traegt ihren Sockel nicht fest: die Datei aus Issue #36 (ISO
        ''' 1000) steht auf 2048, drei Dateien mit ISO 100 von raw.pixls.us auf 512. Ob das an der
        ''' ISO haengt oder an der Firmware, sagen vier Dateien nicht. Ein fester Wert von 2048 zog
        ''' bei den ISO-100-Dateien mehr ab, als ueberhaupt Licht darin war (Bildmitte um 800), und
        ''' entwickelte sie fast schwarz. Der abgedeckte Rand misst den Sockel der Datei selbst,
        ''' gleich woher er kommt.</summary>
        Public Const MeasuredBlackMarker As Integer = -2

        ''' <summary>Schwarzpunkt im Eintrag: Schwarz- und Weisspunkt aus Canons ColorData der Datei
        ''' lesen (CanonColorData), an der Stelle, die der Eintrag unter colorData nennt. Das sind
        ''' Canons eigene Werte je Aufnahme, also fuer jede ISO-Stufe richtig. Die R6 Mark III
        ''' schreibt bei ISO 100 Sockel 512 und SpecularWhiteLevel 13995, bei ISO 1000 2048 und
        ''' 14351 (Adobe: 14351). Ist der Block nicht lesbar, faellt der Weg auf die Randmessung
        ''' zurueck, der Weisspunkt bleibt dann bei LibRaw. Nennt der Eintrag selbst einen
        ''' Weisspunkt (white), gilt dieser in beiden Faellen statt Canons SpecularWhiteLevel.</summary>
        Public Const ColorDataBlackMarker As Integer = -3

        ' Aufbau des Anfangs von libraw_data_t (libraw_types.h): ein Zeiger, danach
        ' libraw_image_sizes_t. Diese Felder stehen vor jedem long der Struktur und liegen deshalb
        ' auf allen Plattformen gleich; geprueft wird trotzdem gegen die Getter.
        Private Const SizesRawHeightOffset As Integer = 8
        Private Const SizesRawWidthOffset As Integer = 10
        Private Const SizesHeightOffset As Integer = 12
        Private Const SizesWidthOffset As Integer = 14
        Private Const SizesTopMarginOffset As Integer = 16
        Private Const SizesLeftMarginOffset As Integer = 18
        Private Const SizesRawPitchOffset As Integer = 24
        ' Dahinter, fuer die Masse ohne Decode (ReadOrientedSize): iheight und iwidth, das
        ' Seitenverhaeltnis der Bildpunkte (double, auf acht Bytes ausgerichtet) und der Flip.
        Private Const SizesIheightOffset As Integer = 20
        Private Const SizesIwidthOffset As Integer = 22
        Private Const SizesPixelAspectOffset As Integer = 32
        Private Const SizesFlipOffset As Integer = 40
        ' Hinter dem Flip: mask[8][4] (128 Bytes), raw_aspect (ushort) bei 172, dann
        ' raw_inset_crops[2] mit je cleft, ctop, cwidth, cheight (ushort, 8 Bytes): [0] ab 174,
        ' [1] ab 182 (libraw_types.h des Snapshots, libraw_image_sizes_t).
        Private Const SizesInsetCropOffset As Integer = 174
        Private Const SizesInsetCropSize As Integer = 8
        ''' RawImageAspectRatio im Verzeichnis des RAF-Kopfes (Hoehe vor Breite, je ushort).
        Private Const RafAspectRatioTag As Integer = &H115
        ''' So weit wird nach libraw_rawdata_t gesucht. Unter Linux liegt es bei 193768, unter
        ''' Windows weiter vorn, weil long dort vier Bytes hat.
        Private Const RawdataSearchEnd As Integer = 400000

        ''' <summary>Der Sockel der Datei: Median des abgedeckten Sensorrands, oder -1.
        '''
        ''' DER ZEIGER AUF DIE ROHDATEN hat keinen Getter. Er steht in libraw_rawdata_t, und dort
        ''' direkt hinter neun Zeigern eine Kopie von libraw_iparams_t, die unpack anlegt. Gesucht
        ''' wird genau diese Kopie (Kennung, Marke, Modell, byteweise gleich dem Original, das
        ''' libraw_get_iparams liefert); sie muss EINDEUTIG sein, die Rohdaten muessen stehen und
        ''' die Farbpuffer daneben leer sein (ein Sensor mit Farbfilter). Sonst -1, und nichts wird
        ''' geschrieben.
        '''
        ''' GEMESSEN wird der Median ueber den oberen Rand (oder den linken, wenn oben keiner ist),
        ''' mit Abstand zum Bild, jede vierte Zeile und dritte Spalte. Plausibel ist er nur mit
        ''' genug Punkten, enger Streuung und weit unter dem Weisspunkt; ein Rand, der Licht
        ''' abbekommt, faellt damit heraus.</summary>
        Private Shared Function MeasureMaskedBlack(handle As IntPtr) As Integer
            Try
                If _getRawWidth Is Nothing OrElse _getRawHeight Is Nothing OrElse _getIparams Is Nothing Then Return -1
                Dim rawWidth = _getRawWidth(handle)
                Dim rawHeight = _getRawHeight(handle)
                If rawWidth <= 0 OrElse rawHeight <= 0 Then Return -1
                If (Marshal.ReadInt16(handle, SizesRawWidthOffset) And &HFFFF) <> rawWidth OrElse
                   (Marshal.ReadInt16(handle, SizesRawHeightOffset) And &HFFFF) <> rawHeight Then Return -1
                Dim height = Marshal.ReadInt16(handle, SizesHeightOffset) And &HFFFF
                Dim width = Marshal.ReadInt16(handle, SizesWidthOffset) And &HFFFF
                Dim top = Marshal.ReadInt16(handle, SizesTopMarginOffset) And &HFFFF
                Dim left = Marshal.ReadInt16(handle, SizesLeftMarginOffset) And &HFFFF
                Dim pitch = Marshal.ReadInt32(handle, SizesRawPitchOffset)
                If pitch < rawWidth * 2 OrElse top + height > rawHeight OrElse left + width > rawWidth Then Return -1

                Dim rawImage = FindRawImage(handle)
                If rawImage = IntPtr.Zero Then Return -1

                ' Oberer Rand, sonst linker, und davon nur die AEUSSERE HAELFTE. LibRaws Rand ist
                ' nicht verlaesslich: bei der R6 Mark III setzt es 108 Zeilen an, Licht liegt aber
                ' schon ab Zeile 94 (gemessen), und der Median ueber alle 108 streute bis 900.
                Dim x0, x1, y0, y1 As Integer
                If top > 8 Then
                    x0 = left : x1 = left + width : y0 = 0 : y1 = top \ 2
                ElseIf left > 8 Then
                    x0 = 0 : x1 = left \ 2 : y0 = top : y1 = top + height
                Else
                    Return -1
                End If
                Dim histogram(65535) As Integer
                Dim count = 0
                Dim row(rawWidth - 1) As Short
                For y = y0 To y1 - 1 Step 4
                    Marshal.Copy(IntPtr.Add(rawImage, y * pitch), row, 0, rawWidth)
                    For x = x0 To x1 - 1 Step 3
                        histogram(row(x) And &HFFFF) += 1
                        count += 1
                    Next
                Next
                If count < 1000 Then Return -1
                Dim Percentile = Function(q As Double) As Integer
                                     Dim target = CInt(q * count), seen = 0
                                     For v = 0 To 65535
                                         seen += histogram(v)
                                         If seen > target Then Return v
                                     Next
                                     Return 65535
                                 End Function
                Dim median = Percentile(0.5)
                Dim spread = Percentile(0.95) - Percentile(0.05)
                If spread > 256 OrElse median <= 0 OrElse median > 8192 Then Return -1
                Return median
            Catch
                Return -1
            End Try
        End Function

        ''' <summary>GainMaps aus OpcodeList2 auf den Rohpuffer, siehe DngGainMapService. Nur fuer
        ''' Rohdaten mit Farbfilter (FindRawImage verlangt das); sonst und ohne Karte bleibt alles,
        ''' wie LibRaw es gelesen hat.</summary>
        Private Shared Sub ApplyDngGainMaps(handle As IntPtr, path As String)
            Try
                Dim maps = DngGainMapService.ReadStage2GainMaps(path)
                If maps Is Nothing OrElse _getRawWidth Is Nothing OrElse _getRawHeight Is Nothing Then Return
                Dim rawWidth = _getRawWidth(handle)
                Dim rawHeight = _getRawHeight(handle)
                If rawWidth <= 0 OrElse rawHeight <= 0 Then Return
                If (Marshal.ReadInt16(handle, SizesRawWidthOffset) And &HFFFF) <> rawWidth OrElse
                   (Marshal.ReadInt16(handle, SizesRawHeightOffset) And &HFFFF) <> rawHeight Then Return
                Dim pitch = Marshal.ReadInt32(handle, SizesRawPitchOffset)
                Dim rawImage = FindRawImage(handle)
                If rawImage = IntPtr.Zero Then Return
                Dim clock = Diagnostics.Stopwatch.StartNew()
                Dim applied = DngGainMapService.ApplyToRaw(maps, rawImage, rawWidth, rawHeight, pitch)
                DiagnosticLogService.LogAlways("RawDecodeService.GainMap",
                    $"file={IO.Path.GetFileName(path)}; maps={maps.Maps.Count}; applied={applied}; {clock.ElapsedMilliseconds} ms")
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.GainMap", ex)
            End Try
        End Sub

        ''' <summary>Schwarz- und Weisspunkt einer Canon aus ihrer ColorData, oder Nothing.
        '''
        ''' Nur fuer Rohdaten mit Farbfilter: sRAW und mRAW tragen dieselbe ColorData, ihre Daten sind
        ''' aber schon Farbwerte (LibRaw legt sie in einen Farbpuffer statt in raw_image), und ein
        ''' Sockel dort abgezogen verfaelschte sie. FindRawImage verlangt genau das - Rohdaten und
        ''' leere Farbpuffer - und dient hier deshalb als Pruefung.</summary>
        Private Shared Function CanonLevelsFromFile(handle As IntPtr, make As String, path As String) As (Black As Integer, White As Integer)?
            If Not String.Equals(make.Trim(), "Canon", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim words = CanonColorData.ReadColorData(path)
            If words Is Nothing OrElse words.Length = 0 Then Return Nothing
            Dim blackWord As Integer
            Dim layoutKey = words(0).ToString(Globalization.CultureInfo.InvariantCulture) & "|" & words.Length.ToString(Globalization.CultureInfo.InvariantCulture)
            If Not CameraBaselineTable.CanonColorDataLayouts.TryGetValue(layoutKey, blackWord) Then Return Nothing
            If FindRawImage(handle) = IntPtr.Zero Then Return Nothing
            Return CanonColorData.LevelsFromWords(words, blackWord, blackWord + 5)
        End Function

        ''' <summary>rawdata.raw_image, gefunden ueber die Kopie von iparams dahinter; siehe
        ''' MeasureMaskedBlack. IntPtr.Zero, wenn nicht eindeutig.</summary>
        ''' <param name="copyOffset">Wo im Handle die Kopie von iparams steht. Dahinter folgen Masse und
        ''' Farbdaten der Rohdaten (RawDecodeServiceMosaicDenoise.vb).</param>
        Private Shared Function FindRawImage(handle As IntPtr, Optional ByRef copyOffset As Integer = 0) As IntPtr
            Dim iparams = _getIparams(handle)
            Dim iparamsOffset = CLng(iparams) - CLng(handle)
            If iparamsOffset <= 0 OrElse iparamsOffset > 4096 Then Return IntPtr.Zero
            ' Kennung (4), Marke (64), Modell (64) - der Teil von iparams, der sicher vor jedem
            ' Feld mit plattformabhaengiger Breite liegt.
            Const landmarkLength As Integer = 132
            Dim landmark(landmarkLength - 1) As Byte
            Marshal.Copy(iparams, landmark, 0, landmarkLength)
            If landmark.Skip(4).Take(64).All(Function(b) b = 0) Then Return IntPtr.Zero
            Dim memory(RawdataSearchEnd + landmarkLength - 1) As Byte
            Marshal.Copy(handle, memory, 0, memory.Length)

            Dim found As IntPtr = IntPtr.Zero
            For offset = CInt(iparamsOffset) + 8 To RawdataSearchEnd Step 8
                If memory(offset + 4) <> landmark(4) Then Continue For
                Dim same = True
                For i = 0 To landmarkLength - 1
                    If memory(offset + i) <> landmark(i) Then same = False : Exit For
                Next
                If Not same Then Continue For
                ' Davor neun Zeiger: raw_alloc, raw_image, dann sieben Farb- und Hilfspuffer.
                Dim rawAlloc = BitConverter.ToInt64(memory, offset - 72)
                Dim rawImage = BitConverter.ToInt64(memory, offset - 64)
                If rawAlloc = 0 OrElse rawImage = 0 Then Continue For
                Dim buffersEmpty = True
                For k = 1 To 5
                    If BitConverter.ToInt64(memory, offset - 64 + 8 * k) <> 0 Then buffersEmpty = False
                Next
                If Not buffersEmpty Then Continue For
                If found <> IntPtr.Zero Then Return IntPtr.Zero ' nicht eindeutig
                found = New IntPtr(rawImage)
                copyOffset = offset
            Next
            Return found
        End Function

        ''' <summary>Die Basis von libraw_output_params_t im nativen Handle, oder -1, wenn sie sich
        ''' nicht EINDEUTIG finden laesst. Drei Werte werden dafuer ueber die Setter als Landmarken
        ''' gesetzt, gesucht, und danach sofort auf die normalen FerrumPix-Werte zurueckgestellt. Wer
        ''' danach an der Basis schreibt, prueft vorher selbst, dass sein Feld den erwarteten
        ''' Vorgabewert traegt.</summary>
        Private Shared Function FindParamsBase(handle As IntPtr) As Integer
            If handle = IntPtr.Zero OrElse _setDemosaic Is Nothing Then Return -1

            Const markerOutputColor As Integer = 5
            Const markerOutputBps As Integer = 13
            Const markerDemosaic As Integer = 7
            Dim foundBase As Integer = -1
            Try
                _setOutputColor.Invoke(handle, markerOutputColor)
                _setOutputBps.Invoke(handle, markerOutputBps)
                _setDemosaic.Invoke(handle, markerDemosaic)

                For candidate = ParamsSearchStart To ParamsSearchEnd Step 4
                    If Marshal.ReadInt32(handle, candidate + OutputColorOffset) <> markerOutputColor Then Continue For
                    If Marshal.ReadInt32(handle, candidate + OutputBpsOffset) <> markerOutputBps Then Continue For
                    If Marshal.ReadInt32(handle, candidate + DemosaicOffset) <> markerDemosaic Then Continue For
                    If foundBase >= 0 Then Return -1 ' nicht eindeutig: nichts schreiben
                    foundBase = candidate
                Next
                Return foundBase
            Catch
                Return -1
            Finally
                ' DecodeCore setzt Bittiefe/Farbraum anschliessend ohnehin verbindlich. user_qual
                ' muss hier dagegen selbst zurueckgestellt werden, und zwar auf das EINGESTELLTE
                ' Verfahren.
                ' Hier stand eine 0, mit dem Kommentar, das sei LibRaws Vorgabe. Nachgemessen ist
                ' sie es nicht: ohne gesetztes Verfahren entwickelt LibRaw mit AHD (3), waehrend 0
                ' die lineare Interpolation ist. Wo die Suche nach der Feldbasis scheiterte und
                ' danach ein VOLLER Decode lief, wurde er also mit dem schwaechsten Verfahren
                ' gerechnet.
                Try
                    _setOutputColor.Invoke(handle, 1)
                    _setOutputBps.Invoke(handle, DecodeOutputBits)
                    _setDemosaic.Invoke(handle, DemosaicForHandle(handle))
                    ' Ausdruecklich, nicht auf die Vorgabe der Bibliothek verlassen (HighlightMode).
                    If _setHighlight IsNot Nothing Then _setHighlight.Invoke(handle, HighlightMode)
                    ' Dasselbe fuer die motivabhaengige Weisspunkt-Nachfuehrung, siehe
                    ' AdjustMaximumThreshold. Sie gehoert HIERHER wie in den vollen Decode: der
                    ' Halbbild-Weg entwickelt dieselben Daten, nur in halber Kantenlaenge.
                    If _setAdjustMaximumThr IsNot Nothing Then _setAdjustMaximumThr.Invoke(handle, AdjustMaximumThreshold)
                Catch
                End Try
            End Try
        End Function

        ''' <param name="warmOnly">Nur den 16-Bit-Zwischenspeicher fuellen und danach aufhoeren,
        ''' ohne das fertige Bild zu bauen (siehe <see cref="WarmRawCache"/>). Liefert dann immer
        ''' Nothing.</param>
        Private Shared Function DecodeCore(path As String, baseEv As Double,
                                           lens As LensDataService.Korrektur,
                                           Optional useHalfSize As Boolean = False,
                                           Optional recoverHighlights As Boolean = False,
                                           Optional knee As Double = HighlightRecoveryKnee,
                                           Optional sliderEv As Double = 0.0,
                                           Optional warmOnly As Boolean = False,
                                           Optional modelDenoise As Double = -1,
                                           Optional chdkVersion As Integer = ImageAdjustments.CurrentChdkDevelopmentVersion,
                                           Optional highlightColorVersion As Integer = 0,
                                           Optional cameraProfile As CameraProfileStage = Nothing,
                                           Optional modelDenoiseMethod As RawDenoiseMethod = Nothing,
                                           Optional mosaicStage As MosaicStage = Nothing) As SKBitmap
            ' <mosaicStage>: ein Durchgang fuer das Entrauschen auf dem Mosaik
            ' (RawDecodeServiceMosaicDenoise.vb). Er nimmt nichts aus dem Zwischenspeicher und legt
            ' dort nichts ab.
            ' <cameraProfile>: das gewaehlte Kameraprofil; es wirkt beim Umsetzen, die linearen
            ' Daten sind fuer jedes Profil dieselben (RawDecodeServiceCameraProfile.vb).
            ' Die linearen Daten des Zwischenspeichers gelten nur fuer den Weg durch die Stufe. Eine
            ' Telefon-DNG kann beides sein, je nach Fassung im Rezept (ImageAdjustments.
            ' ChdkDevelopmentVersion); liegen ihre Daten aus der aktuellen Fassung im Speicher, darf
            ' eine alte Bearbeitung sie nicht nehmen. Jede andere fertige DNG legt dort nie etwas ab,
            ' fuer sie bleibt die Frage, wie bisher, hinter dem Speicher (IsFinishedRgb unten).
            ' Bei einer verkleinerten Canon-RAW liegt der Unterschied der Fassungen allein in der
            ' Grundbelichtung; ihre linearen Daten sind dieselben.
            Dim legacyChdk = ChdkOnLegacyPath(path, chdkVersion) AndAlso Not IsCanonSmallRawWithLevels(path)
            ' Eine Schwarzweisskamera traegt am Speicher, zu welcher Fassung seine Daten gehoeren.
            Dim legacyMonochrome = IsMonochromeLegacy(path, chdkVersion)
            ' ZUERST DER 16-BIT-ZWISCHENSPEICHER. Alles, was die Rampe steuert, wird erst in
            ' Convert16 angewandt; liegen die linearen Daten noch da, ist ein LibRaw-Lauf
            ' vergeudet. Die halbe Kantenlaenge bleibt aussen vor: sie hat eine andere Groesse
            ' und darf nie als Arbeitsbild herauskommen (ausser unter KeepHalfSizeData und dem
            ' Messschalter HalfSizeRawCacheForMeasurement, dann mit eigenem Schluessel).
            ' sliderEv: der Anteil des Belichtungsreglers an baseEv (ToneRampFor).
            ' Die lineare Entwicklung (LinearToneKnee) ist kein Knie und bleibt auch ohne Lichterrettung.
            Dim wantedKnee = If(recoverHighlights OrElse knee = LinearToneKnee, knee, 1.0)
            DiagnosticLogService.LogAlways("RawDecodeService.HighlightRecovery",
                $"request file={IO.Path.GetFileName(path)}; enabled={recoverHighlights}; knee={wantedKnee:F2}; half={useHalfSize}")
            Dim writeTime As DateTime = Nothing
            Dim demosaic = ConfiguredDemosaic()
            Dim keepRaw = Not useHalfSize OrElse HalfSizeRawCacheForMeasurement OrElse
                          String.Equals(Threading.Volatile.Read(_keepHalfSizePath), path, StringComparison.Ordinal)
            If keepRaw AndAlso (Not legacyChdk OrElse legacyMonochrome) AndAlso mosaicStage Is Nothing Then
                Try
                    writeTime = File.GetLastWriteTimeUtc(path)
                    Dim reused = TryBuildFromCachedRaw(path, writeTime, demosaic, lens, baseEv, wantedKnee, sliderEv, useHalfSize,
                                                       If(useHalfSize, -1.0, modelDenoise),
                                                       highlightColorVersion:=highlightColorVersion, cameraProfile:=cameraProfile,
                                                       modelDenoiseMethod:=modelDenoiseMethod, legacyMonochrome:=legacyMonochrome)
                    If reused IsNot Nothing Then
                        Threading.Interlocked.Increment(RawCacheHits)
                        DiagnosticLogService.LogAlways("RawDecodeService.RawCache", "Treffer, LibRaw uebersprungen")
                        Return reused
                    End If
                    ' Abgebrochen beim Umsetzen, weil niemand das Bild mehr braucht: nicht von vorn beginnen.
                    If IsAbandoned() Then Return Nothing
                    DiagnosticLogService.LogAlways("RawDecodeService.RawCache", "kein Treffer, LibRaw laeuft")
                Catch
                    ' Nicht lesbare Aenderungszeit heisst nur: kein Treffer. Der Decode laeuft.
                End Try
            End If

            ' Lineares Licht (EXR, Radiance, TIFF mit Gleitkomma): derselbe Zwischenspeicher und
            ' dieselbe Umsetzung, nur kommen die Daten aus dem eigenen Leser statt aus LibRaw
            ' (RawDecodeServiceLinear.vb).
            If IsLinearLightSource(path) Then
                Return DecodeLinearCore(path, baseEv, useHalfSize, wantedKnee, sliderEv, warmOnly, keepRaw, writeTime, demosaic)
            End If

            ' Rohdaten in JPEG XL (DNG 1.7) kann LibRaw nicht dekodieren. Dann bekommt sie dieselbe
            ' Datei mit unkomprimierten Rohdaten aus dem Speicher (DngJxlRawService); fuer jedes
            ' andere DNG endet das nach den Verzeichnissen und es bleibt bei open_file.
            ' Eine eigene lineare DNG mit halber Gleitkommazahl liest der eigene Leser mit voller
            ' Feinheit (RawDecodeServiceOwnFloatDng.vb); LibRaw oeffnet sie nur fuer Weissabgleich und Matrix.
            Dim ownFloat = If(mosaicStage Is Nothing, TryReadOwnFloat(path), Nothing)
            Dim plainDng = If(_openBuffer IsNot Nothing, DngJxlRawService.TryBuildUncompressed(path), Nothing)
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return Nothing
            Dim pathPtr As IntPtr = IntPtr.Zero
            ' LibRaw liest aus dem Puffer bis zum Schliessen; so lange bleibt er angeheftet.
            Dim plainPin As GCHandle
            Dim image As IntPtr = IntPtr.Zero
            ' Bei einem einkanaligen Bild die auf drei Kanaele aufgefaecherte Kopie (siehe unten).
            Dim expanded As IntPtr = IntPtr.Zero
            ' LibRaw ist schon geschlossen (gleich nach make_mem_image).
            Dim handleClosed = False
            ' Die gesicherten linearen Daten dieses Laufs und ihre Heftung, solange aus ihnen
            ' umgesetzt wird.
            Dim kept As Byte() = Nothing
            Dim keptPin As GCHandle = Nothing
            Dim abortable = BeginAbortable(handle)
            Try
                If plainDng IsNot Nothing Then
                    plainPin = GCHandle.Alloc(plainDng, GCHandleType.Pinned)
                    If _openBuffer(handle, plainPin.AddrOfPinnedObject(), CType(CULng(plainDng.Length), UIntPtr)) <> 0 Then Return Nothing
                Else
                    ' UTF-8-Pfad: korrekt auf Linux/macOS; unter Windows scheitern Nicht-ASCII-Pfade
                    ' im ANSI-Marshalling der C-API - dort greift dann der Vorschau-Rückfall.
                    pathPtr = StringToUtf8(path)
                    If _openFile(handle, pathPtr) <> 0 Then Return Nothing
                    ApplyOwnLinearDngCamera(handle, path)
                End If
                ' Gemessen nur mit eingeschaltetem Diagnoseprotokoll: Auspacken und Entwickeln in
                ' LibRaw sind die beiden Schritte, deren Dauer an der Einzelkernleistung haengt.
                ' Mit Datenfehler-Pruefung: beschaedigte Rohdaten gelten als gescheitert, und der
                ' Rueckfall auf die eingebettete Vorschau greift (siehe UnpackChecked).
                If ownFloat Is Nothing AndAlso
                   NoteIfCancelled(PerformanceTraceService.Measure("RAW: auspacken", Function() UnpackChecked(handle, path)),
                                   path, "Auspacken") <> 0 Then Return Nothing
                If abortable AndAlso ownFloat IsNot Nothing AndAlso IsAbandoned() Then Return Nothing
                ' Die defekten Bildpunkte, die eine DNG in OpcodeList1 nennt, vor allem, was die
                ' Rohwerte liest (RawDecodeServiceBadPixels.vb).
                If ownFloat Is Nothing Then ApplyDngBadPixels(handle, path)

                ' Fuer eine Kachel reichen die 2x2-Bayer-Zellen von half_size. Einen C-API-Setter
                ' gibt es dafuer nicht. Der Zugriff ueber params ist von LibRaw vorgesehen, seine
                ' Basis in libraw_data_t aber versionsabhaengig. TryEnableHalfSize findet sie daher
                ' erst anhand dreier Setter-Landmarken und faellt bei jeder Unsicherheit auf den
                ' unveraenderten Voll-Decode zurueck.
                If useHalfSize Then TryEnableHalfSize(handle)
                ' Kameras, deren Schwarz- und Weisspunkt LibRaw falsch liest (LevelOverrides).
                If ownFloat Is Nothing Then TryApplyLevelOverride(handle, path, chdkVersion)
                ' Hier und nicht erst am Mosaik: das Lesen stellt Ausgabefarbraum und Lichtermodus zurueck.
                mosaicStage?.ReadUserLevels(handle)
                ' Kameras, fuer die LibRaw keine Farbmatrix hat (CameraColorMatrixTable). Angewandt
                ' wird sie nach dem Entwickeln auf die linearen Daten, siehe ApplyCameraMatrix.
                Dim ownMatrix = OwnCameraMatrix(handle)

                _setOutputBps.Invoke(handle, DecodeOutputBits)
                _setOutputColor.Invoke(handle, 1) ' sRGB
                ' LINEAR und OHNE Auto-Aufhellung dekodieren - die Tonabbildung macht Convert16.
                ' LibRaws Auto-Aufhellung ist ein Histogramm-Stretch: gemessen faellt sie an einem
                ' dunklen Motiv zu HELL und an einem hellen zu DUNKEL aus (P50 0,140 gegen die
                ' 0,086 bzw. 0,304 gegen 0,396). Motivabhaengig in beide Richtungen - kein
                ' Korrekturfaktor kann das beheben, deshalb ersetzt sie eine feste Wiedergabe.
                ' Fehlen die Schalter (exotische libraw), bleibt es beim alten Verhalten: dann
                ' liefert LibRaw gamma-kodierte Daten und die Tabellen unten passen nicht - darum
                ' faellt der Decode in diesem Fall auf 8 Bit zurueck.
                ' AUSNAHME: eine DNG-Huelle um ein bereits fertig gerendertes RGB-Bild. Solche
                ' Dateien entstehen beim Umwandeln aus JPEG oder aus manchen Scannern; sie tragen
                ' PhotometricInterpretation = 2 (RGB) statt eines Sensormusters. Ihre Werte sind
                ' schon tonwertkorrigiert - unsere Basisstufe legte eine ZWEITE Tonkurve darueber
                ' und riss das Bild auf: gemessen 0,7 Blendenstufen zu hell und 14 % ausgefressene
                ' Pixel gegen 0,4 % in der eingebetteten Vorschau. Fuer sie bleibt es bei LibRaws
                ' eigener Gamma-Ausgabe, nur ohne Histogramm-Stretch.
                Dim finishedRgb = IsFinishedRgb(path, chdkVersion)
                Dim linearMoeglich = Not finishedRgb AndAlso
                                     _setNoAutoBright IsNot Nothing AndAlso _setGamma IsNot Nothing
                If finishedRgb AndAlso _setNoAutoBright IsNot Nothing Then _setNoAutoBright.Invoke(handle, 1)
                If linearMoeglich Then
                    _setNoAutoBright.Invoke(handle, 1)
                    _setGamma.Invoke(handle, 0, 1.0F) ' Gamma-Kurve neutral: 1/1 = linear
                    _setGamma.Invoke(handle, 1, 1.0F)
                Else
                    _setOutputBps.Invoke(handle, 8)
                End If
                ' Rauschminderung VOR dem Demosaic. Sie greift an der einzigen Stelle, an der das
                ' Muster des Sensors noch bekannt ist - danach hat das Demosaic den Fehler bereits
                ' ueber die Nachbarschaft verteilt, und jede spaetere Glaettung muss ihn wieder
                ' einsammeln. Gemessen am dunklen Bildteil eines Konzert-RAW, durch die Basisstufe:
                ' Farbrauschen 2,47 -> 1,31, Luminanzrauschen 1,03 -> 0,85, Detail 0,66 -> 0,64.
                ' Kostet rund eine halbe Sekunde bei 20 MP.
                ' LEICHT (1), nicht VOLL (2): voll ist beim Farbrauschen gemessen SCHLECHTER
                ' (1,74 gegen 1,31) - hier gilt nicht "mehr ist besser".
                If _setFbdd IsNot Nothing Then _setFbdd.Invoke(handle, FbddRauschminderung)
                ' Das gewaehlte Demosaic-Verfahren. Fehlt der Setter (aeltere libraw), bleibt es bei
                ' LibRaws Vorgabe - die Auswahl ist dann wirkungslos, aber nichts geht kaputt.
                ' Die Datei ist hier schon geoeffnet, das Muster also bekannt: X-Trans bekommt seine
                ' eigene Wahl, alles andere das Bayer-Verfahren.
                If _setDemosaic IsNot Nothing Then _setDemosaic.Invoke(handle, DemosaicForHandle(handle))
                ' Kamera-Weißabgleich: die As-Shot-Multiplikatoren als user_mul setzen (die C-API
                ' hat keinen use_camera_wb-Setter). Ohne gültige cam_mul bleibt der Standard.
                '
                ' GEPRUEFT WIRD MIT DERSELBEN FUNKTION wie bei den Kamerafakten. Hier stand eine
                ' eigene, schwaechere Pruefung: nur der ERSTE Kanal auf endlich und groesser null.
                ' Eine Datei mit gueltigem Rot und einer Null oder einem NaN im Gruen kam damit
                ' durch, und alle vier Werte gingen trotzdem als Weissabgleich in den Decode.
                ' Zwei Begriffe von "gueltiger Weissabgleich" in einer Klasse sind einer zu viel.
                '
                ' STEHT VOR DEM LICHTERMODUS, seit der Normierungsfaktor daran haengt: dcraw
                ' ersetzt pre_mul durch user_mul und bildet erst danach Minimum und Maximum.
                Dim camMul = AsShotMultipliers(handle, path)
                Dim usingCamMul = AreUsableMultipliers(camMul)
                ' Daten mit schon angewandtem Weissabgleich (HasBakedWhiteBalance): der vierte Wert
                ' auf 0, sonst stuende er roh neben den von LibRaw geteilten drei.
                Dim bakedWhiteBalance = usingCamMul AndAlso HasBakedWhiteBalance(handle)
                If usingCamMul Then
                    For i = 0 To 3
                        _setUserMul.Invoke(handle, i, If(bakedWhiteBalance AndAlso i = 3, 0.0F, camMul(i)))
                    Next
                ElseIf ownMatrix IsNot Nothing Then
                    ' Ohne Aufnahme-Weissabgleich nimmt dcraw pre_mul, und das stuende bei einer
                    ' Kamera ohne LibRaw-Matrix auf 1/1/1: das Bild kaeme gruen. Die eigene Tabelle
                    ' liefert Tageslicht wie fuer eine bekannte Kamera.
                    camMul = ownMatrix.DaylightMultipliers
                    usingCamMul = True
                    For i = 0 To 3
                        _setUserMul.Invoke(handle, i, camMul(i))
                    Next
                ElseIf camMul(0) = -1.0F Then
                    ' -1 IST DCRAWS ZEICHEN FUER "KAMERA AUF AUTOMATIK": die Datei traegt den Wert,
                    ' den die Kamera ausgerechnet hat, nicht lesbar (Canons CRW der G3, G5, D30).
                    ' dcraw und LibRaw rechnen dann mit use_camera_wb einen automatischen Abgleich
                    ' aus dem Bild; ohne ihn bliebe es bei Tageslicht (pre_mul), und eine Aufnahme
                    ' unter Kunstlicht kam tief gelb heraus (bis 39 dE gegen die Referenz).
                    TryEnableAutoWhiteBalance(handle)
                End If

                ' DER NORMIERUNGSFAKTOR KOMMT AUS DEN MULTIPLIKATOREN, DIE DCRAW WIRKLICH NIMMT.
                ' Das sind die eben gesetzten AUFNAHME-Multiplikatoren, nicht die Referenzwerte.
                ' Aus pre_mul gerechnet kam am LX3 2,513 heraus, wirklich gemessen waren es 2,015
                ' - der Ausgleich hob das Bild damit um 0,36 Blendenstufen an und riss die Lichter
                ' auf. Nur ohne gueltige cam_mul gilt pre_mul, weil dcraw dann bei seinen eigenen
                ' Werten bleibt. Bei schon angewandtem Weissabgleich rechnet LibRaw mit 1/1/1/1
                ' (HasBakedWhiteBalance), und der Faktor ist 1.
                '
                ' EINE SCHWARZWEISSKAMERA hat nichts abzugleichen: LibRaws Farbmatrix und Multiplikatoren
                ' gehoeren zu einem Farbmodell mit aehnlichem Namen (RawDecodeServiceMonochrome.vb).
                Dim monochrome = IsMonochromeInVersion(path, chdkVersion)
                If monochrome Then
                    For i = 0 To 3
                        _setUserMul.Invoke(handle, i, 1.0F)
                    Next
                End If
                Dim scaling = If(bakedWhiteBalance OrElse monochrome, New Single() {1.0F, 1.0F, 1.0F, 1.0F},
                                 If(usingCamMul, camMul, ReadFourMultipliers(_getPreMul, handle)))
                Dim normalization = If(linearMoeglich AndAlso _setHighlight IsNot Nothing AndAlso
                                       ConfiguredHighlightUnclip(),
                                       NormalizationFactor(scaling), 1.0)
                Dim unclipping = normalization > 1.0

                ' ENTKLEMMT WIRD IMMER, nicht nur mit eingeschalteter Lichterrettung. Der Grund
                ' ist der 16-Bit-Zwischenspeicher: nur wenn der Lichtermodus NICHT vom Schalter
                ' abhaengt, taugt EIN gespeicherter Stand fuer beide Stellungen, und das
                ' Umschalten kostet dann Convert16 statt eines ganzen LibRaw-Laufs (gemessen 4034
                ' gegen 357 Millisekunden bei 24 Megapixeln).
                '
                ' DER PREIS, gemessen und bewusst in Kauf genommen: unterhalb der Lichter bleibt
                ' das Bild auf 0,000 bis 0,312 Tonwertstufen gleich, aber rund 0,01 Prozent der
                ' Bildpunkte aendern sich sichtbar - die mit einem geklemmten FARBKANAL. Unter
                ' Beschnitt lief der Kanal in LibRaws sRGB-Umrechnung an den Anschlag, jetzt
                ' traegt er seinen echten Wert. Beispiel aus der Messung: 118/119/14 wird zu
                ' 111/115/46. Das ist der richtigere Wert, aber es ist eine Aenderung.
                '
                ' OHNE brauchbaren Faktor bleibt es beim Beschnitt. Ein Ausgleich, der auf einer
                ' geratenen Zahl beruht, verschoebe die Grundhelligkeit - und an der haengt die
                ' ganze Kennlinie.
                If _setHighlight IsNot Nothing Then
                    _setHighlight.Invoke(handle, If(unclipping, HighlightRecoveryMode, HighlightMode))
                End If
                DiagnosticLogService.LogAlways("RawDecodeService.HighlightRecovery",
                    $"libraw file={IO.Path.GetFileName(path)}; enabled={recoverHighlights}; knee={wantedKnee:F2}; " &
                    $"unclip={unclipping}; normalization={normalization:F4}")
                ' Die motivabhaengige Weisspunkt-Nachfuehrung aus, siehe AdjustMaximumThreshold.
                If _setAdjustMaximumThr IsNot Nothing Then _setAdjustMaximumThr.Invoke(handle, AdjustMaximumThreshold)

                ' EIGENE LINEARE DNG (LinearDngWriterService): das Weiss der Bezugsaufnahme liegt um den
                ' Kopfraum unter dem Weiss der Datei. Er geht wie das Entklemmen in die Normierung, die
                ' Rampe hebt dann Belichtung UND Schwarzabzug passend an; ueber den Regler Belichtung
                ' schrumpfte der Schwarzabzug nur mit der halben Rate, und die Tiefen kamen dunkler. Erst
                ' hier, nach der Wahl des Lichtermodus; bei jeder anderen Datei ist der Kopfraum 0.
                Dim ownHeadroom = If(linearMoeglich, OwnLinearDngHeadroomStops(path), 0)
                If ownHeadroom > 0 Then normalization *= 2.0 ^ ownHeadroom

                ' IM KAMERARAUM ENTWICKELN, wenn die Lichter rekonstruiert werden sollen: nur dort ist
                ' noch zu erkennen, welcher Sensorkanal geklemmt hat (RawDecodeServiceHighlights.vb).
                ' Die Matrix nach sRGB wenden wir danach selbst an - dieselbe, die LibRaw sonst nahm
                ' (rgb_cam haengt nicht am Ausgabefarbraum, LibRaw liest sie beim Oeffnen). Eine
                ' Kamera mit eigener Matrix kommt ohnehin im Kameraraum an (LibRaw kennt fuer sie
                ' keine und rechnet mit der Einheitsmatrix).
                '
                ' ZWEI KAMERAMATRIZEN, gemischt nach dem Weissabgleich dieser Aufnahme
                ' (CameraIlluminantMatrixTable). Geht vor LibRaws Matrix und vor der eigenen
                ' D65-Tabelle; braucht die lineare Ausgabe, weil die Matrix dann hier angewandt wird.
                Dim illuminant = If(IlluminantMatricesEnabled AndAlso linearMoeglich AndAlso usingCamMul,
                                    IlluminantSolution(handle, SceneMultipliers(camMul, path, chdkVersion)), Nothing)
                Dim cameraMatrix As Single() = If(illuminant?.RgbFromCamera, ownMatrix?.RgbFromCamera)
                If illuminant IsNot Nothing Then
                    _setOutputColor.Invoke(handle, 0) ' Kameraraum
                    DiagnosticLogService.LogAlways("RawDecodeService.CameraMatrix",
                        $"zwei Matrizen: {illuminant.Kelvin:F0} K, Anteil der warmen {illuminant.Weight:F3}")
                End If
                ' LibRaws eigene Matrix ebenfalls selbst anwenden, wenn die Rekonstruktion oder die
                ' Tonstufe in ProPhoto die Daten im Kameraraum braucht.
                If cameraMatrix Is Nothing AndAlso Not monochrome AndAlso (HighlightReconstruction OrElse WideToneStage) AndAlso linearMoeglich AndAlso
                   _getRgbCam IsNot Nothing Then
                    Dim libRawMatrix = ReadRgbCamMatrix(handle)
                    If IsUsableCameraMatrix(libRawMatrix) Then
                        cameraMatrix = libRawMatrix
                        _setOutputColor.Invoke(handle, 0) ' Kameraraum
                    End If
                End If
                Dim clipLevels = If(HighlightReconstruction AndAlso HighlightReconstructionRebuild AndAlso
                                    unclipping AndAlso cameraMatrix IsNot Nothing,
                                    CameraClipLevels(scaling), Nothing)
                Dim libRawMatrixOwnedByUs = cameraMatrix IsNot Nothing AndAlso ownMatrix Is Nothing

                ' Die Abschattung aus OpcodeList2 einer DNG (Telefone, Sigma fp-L), auf den
                ' Sensordaten vor dem Demosaic, wo die Spezifikation sie vorsieht. LibRaw wendet sie
                ' nicht an, die Ecken kamen bis zu zwei Blenden zu dunkel (DngGainMapService).
                If ownFloat Is Nothing Then ApplyDngGainMaps(handle, path)

                ' Das Entrauschen auf dem Mosaik als LETZTER Schritt vor LibRaws Entwicklung: im ersten
                ' Durchgang lesen und aufhoeren, im zweiten das Mosaik ersetzen.
                If mosaicStage IsNot Nothing AndAlso Not mosaicStage.Exchange(handle) Then Return Nothing

                Dim ownGains As Double() = Nothing
                If ownFloat IsNot Nothing Then
                    ' Ohne lineare Ausgabe (exotische LibRaw) oder brauchbaren Abgleich kein Bild; der
                    ' Aufrufer faellt auf die eingebettete Vorschau zurueck.
                    ownGains = If(linearMoeglich, OwnFloatGains(scaling, unclipping), Nothing)
                    If ownGains Is Nothing OrElse cameraMatrix Is Nothing Then Return Nothing
                Else
                    If NoteIfCancelled(PerformanceTraceService.Measure("RAW: entwickeln (LibRaw)", Function() NativeProcess(handle)),
                                       path, "Entwickeln") <> 0 Then Return Nothing
                    Dim errc = 0
                    image = NativeMakeMemImage(handle, errc)
                    If image = IntPtr.Zero OrElse errc <> 0 Then Return Nothing
                End If

                ' LIBRAW HIER SCHON SCHLIESSEN. Das Bild aus make_mem_image ist ein eigener Block
                ' und haengt nicht mehr am Handle; in dem liegen aber noch die Sensordaten und
                ' LibRaws Arbeitsbild mit vier Werten zu 16 Bit je Bildpunkt (bei 45 Megapixeln
                ' rund 450 MB). Bis zum Ende dieser Funktion gehalten, lagen sie waehrend des
                ' Sicherns und des ganzen Umsetzens nach 8 Bit ungenutzt daneben.
                If abortable Then EndAbortable(handle)
                CloseHandle(handle)
                handleClosed = True

                ' libraw_processed_image_t: type(4) height(2) width(2) colors(2) bits(2) data_size(4) data.
                Dim imageType = 2, colors = 3, bits = 16
                Dim width, height, dataSize As Integer
                If ownFloat IsNot Nothing Then
                    width = ownFloat.Width
                    height = ownFloat.Height
                    dataSize = ownFloat.Values.Length * 2
                Else
                    imageType = Marshal.ReadInt32(image, 0)
                    height = CInt(CUShort(Marshal.ReadInt16(image, 4)))
                    width = CInt(CUShort(Marshal.ReadInt16(image, 6)))
                    colors = CInt(CUShort(Marshal.ReadInt16(image, 8)))
                    bits = CInt(CUShort(Marshal.ReadInt16(image, 10)))
                    dataSize = Marshal.ReadInt32(image, 12)
                End If
                ' 2 = Bitmap. Erwartet werden 16 Bit (output_bps oben); eine exotische libraw,
                ' die trotzdem 8 Bit liefert, wird unveraendert umgepackt.
                ' EIN KANAL ist ebenfalls gueltig: ein Schwarzweiss-Scan aus VueScan ("Linear Raw"
                ' mit einem Wert je Punkt, gesehen am Nikon LS-50) kommt so aus LibRaw. Vorher
                ' verwarf diese Zeile ihn, und die Datei tauchte in FerrumPix gar nicht auf
                ' (Forumsbefund). Er wird unten auf Grau in drei Kanaelen aufgefaechert; danach
                ' laeuft alles wie bei einem Farbbild.
                If imageType <> 2 OrElse (colors <> 3 AndAlso colors <> 1) OrElse (bits <> 8 AndAlso bits <> 16) Then Return Nothing
                Dim pixelCount = CheckedPixelCount(width, height)
                ' Die Schranke muss den GROESSTEN Schritt abdecken, der weiter unten gerechnet
                ' wird, nicht nur den des Zielpuffers. Der ist 4 Byte je Pixel, die 16-Bit-Quelle
                ' in Convert16 aber 6. Dort wird der Zeigerversatz (Zeile mal Schrittweite) fuer
                ' IntPtr.op_Addition auf Integer verengt - mit einer festen 4-Byte-Schranke lag
                ' der Ueberlaufpunkt INNERHALB des Erlaubten statt dahinter.
                Dim maxBytesProPixel = Math.Max(4, 3 * (bits \ 8))
                If pixelCount <= 0 OrElse pixelCount > Integer.MaxValue \ maxBytesProPixel Then Return Nothing
                If dataSize < pixelCount * colors * (bits \ 8) Then Return Nothing
                Dim pixels = image + 16
                If ownFloat IsNot Nothing Then
                    expanded = OwnFloatTo16Bit(ownFloat, ownGains)
                    pixels = expanded
                ElseIf colors = 1 Then
                    expanded = ExpandGrayToRgb(pixels, pixelCount, bits \ 8)
                    If expanded = IntPtr.Zero Then Return Nothing
                    pixels = expanded
                End If

                ' Objektivkorrektur: Farbquerfehler und Vignettierung kommen aus der
                ' mitgelieferten Sammlung von Messwerten. Die frueher hier stehende eigene
                ' SCHAETZUNG aus dem Bildinhalt ist stillgelegt - sie fand auf echten Fotos nur
                ' ein Neuntel des Farbsaums. Mit Messwerten aus der Sammlung sind es gemessen 30
                ' bis 45 Prozent (siehe RAW_UND_FARBE.md); damit lohnt die Stelle, an der die
                ' Korrektur sitzt, obwohl sie hinter dem Demosaic liegt.
                If bits = 16 Then
                    ' Die eigene Farbmatrix VOR dem Sichern: der Zwischenspeicher haelt dann schon
                    ' das richtige Bild, und das Umschalten der Lichterrettung braucht sie nicht
                    ' noch einmal.
                    ' Erst die Lichter im Kameraraum, dann die Matrix nach sRGB (siehe oben).
                    ' Fuer den Messschalter Lichterzug: die Grenzen nach dem Halbieren fuer den Kopfraum.
                    Dim rebuiltClip As Double() = Nothing
                    Dim ownScale = 1.0
                    If clipLevels IsNot Nothing AndAlso colors = 3 Then
                        Dim measured = MeasureClipLevels(pixels, width, height, clipLevels)
                        ' PLATZ UEBER DER GRENZE: der hellste Kanal klemmt nach dcraws Normierung genau
                        ' bei 65535, ein aufgebauter Wert darueber haette keinen Platz. Die Daten werden
                        ' deshalb um den Faktor geteilt, und die Normierung traegt ihn weiter - die
                        ' Rampe rechnet ungeklemmte Werte also wie vorher.
                        ScaleSamples(pixels, width, height, CSng(1.0 / ReconstructionHeadroom))
                        ownScale = 1.0 / ReconstructionHeadroom
                        For c = 0 To 2
                            measured(c) /= ReconstructionHeadroom
                        Next
                        rebuiltClip = CType(measured.Clone(), Double())
                        normalization *= ReconstructionHeadroom
                        Dim rebuilt = PerformanceTraceService.Measure("RAW: Lichter rekonstruieren",
                            Function() If(HighlightReconstructionMethod = 1,
                                          ReconstructOpposed(pixels, width, height, measured),
                                          ReconstructClippedHighlights(pixels, width, height, measured)))
                        DiagnosticLogService.LogAlways("RawDecodeService.HighlightReconstruction",
                            $"file={IO.Path.GetFileName(path)}; rebuilt={rebuilt}; " &
                            $"clip={measured(0):F0}/{measured(1):F0}/{measured(2):F0} (gerechnet {clipLevels(0):F0}/{clipLevels(1):F0}/{clipLevels(2):F0})")
                    End If
                    ' In der Tonstufe in ProPhoto bleiben die Daten im Kameraraum, die Matrix wirkt erst
                    ' beim Umsetzen (WideToneStage); sonst wie bisher hier, in 16 Bit.
                    Dim toneMatrix As Single() = If(WideToneStage AndAlso colors = 3, ToneStageMatrix(cameraMatrix), Nothing)
                    ' Fuer ein Kameraprofil beim Umsetzen: die Multiplikatoren, mit denen die Daten im
                    ' Kameraraum weissabgeglichen sind. Nothing, wo ein Profil nicht anwendbar ist
                    ' (keine Kameradaten, kein Aufnahme-Weissabgleich, Weissabgleich schon in den Daten).
                    Dim profileNeutral As Single() = If(toneMatrix IsNot Nothing AndAlso cameraMatrix IsNot Nothing AndAlso
                                                        usingCamMul AndAlso Not bakedWhiteBalance,
                                                        SceneMultipliers(camMul, path, chdkVersion), Nothing)
                    If cameraMatrix IsNot Nothing AndAlso toneMatrix Is Nothing Then
                        ApplyCameraMatrix(pixels, width, height, cameraMatrix)
                        If ownMatrix IsNot Nothing Then
                            DiagnosticLogService.LogAlways("RawDecodeService.CameraMatrix", "eigene Farbmatrix angewandt (LibRaw kennt die Kamera nicht)")
                        End If
                    End If
                    ' Die entwickelten Daten des entrauschten Mosaiks gehen an ihren Auftrag. Drehpunkt,
                    ' Klemmgrenzen und Zwischenspeicher bleiben die der verrauschten.
                    If mosaicStage IsNot Nothing Then
                        mosaicStage.TakeLinear(pixels, width, height, normalization)
                        Return Nothing
                    End If
                    ' Der Drehpunkt des Kontrasts haengt nur an diesen linearen Daten; einmal je Decode
                    ' (RawDecodeServiceContrastPivot.vb). Ein neuer LibRaw-Lauf rechnet ihn neu, falls
                    ' die Datei sich geaendert hat.
                    NoteContrastPivot(path, useHalfSize, pixels, width, height, toneMatrix, normalization)
                    ' Die Klemmgrenzen fuer den Kanalzug der Fassung der Farbe heller Flaechen: die
                    ' gerechneten immer (billig), die gemessenen nur, wenn diese Fassung sie braucht;
                    ' sonst misst sie ein spaeterer Umsatz aus dem Zwischenspeicher nach.
                    Dim cameraClipForVersion As Double() = Nothing
                    If unclipping AndAlso toneMatrix IsNot Nothing AndAlso Not IsLinearLightSource(path) Then
                        cameraClipForVersion = If(rebuiltClip, CameraClipLevels(scaling))
                    End If
                    Dim pullClipForVersion As Double() = Nothing
                    If highlightColorVersion >= 1 AndAlso cameraClipForVersion IsNot Nothing Then
                        pullClipForVersion = If(rebuiltClip, VersionPullClip(pixels, width, height, cameraClipForVersion))
                    End If
                    ' Messschalter Lichterzug (RawDecodeServiceHighlightPull.vb), ab Werk aus.
                    If HighlightPullRule <> 0 AndAlso unclipping AndAlso toneMatrix IsNot Nothing AndAlso
                       (clipLevels Is Nothing OrElse rebuiltClip IsNot Nothing) AndAlso Not IsLinearLightSource(path) Then
                        ' Nach der Rekonstruktion die dort gemessenen, halbierten Grenzen.
                        Dim pullClip = If(rebuiltClip, CameraClipLevels(scaling))
                        If pullClip IsNot Nothing Then
                            If HighlightPullRule = 1 AndAlso rebuiltClip Is Nothing Then pullClip = MeasureClipLevels(pixels, width, height, pullClip)
                            Dim pulled = ApplyHighlightPull(pixels, width, height, pullClip)
                            DiagnosticLogService.LogAlways("RawDecodeService.HighlightPull",
                                $"file={IO.Path.GetFileName(path)}; rule={HighlightPullRule}; pulled={pulled}; " &
                                $"clip={pullClip(0):F0}/{pullClip(1):F0}/{pullClip(2):F0}")
                        End If
                    End If
                    ' Der Rest auf den genauen Wert, nachdem alles gerechnet ist, was die Ganzzahlen aendert.
                    ' Nur auf dem Weg in ProPhoto: der alte wendet die Matrix schon auf die Ganzzahlen an.
                    Dim fraction As Byte() = If(ownFloat IsNot Nothing AndAlso toneMatrix IsNot Nothing,
                                                OwnFloatFraction(ownFloat, ownGains, ownScale, pixels), Nothing)
                    ownFloat = Nothing
                    ' DIE LINEAREN DATEN ZUERST SICHERN, dann daraus umsetzen. Der Umweg ueber
                    ' den eigenen Puffer kostet eine Kopie (bei 24 Megapixeln rund 145 MB) und
                    ' spart dafuer jeden weiteren LibRaw-Lauf, solange dieselbe Datei offen ist.
                    ' Die halbe Kantenlaenge wird NICHT abgelegt (ausser unter dem Messschalter).
                    If keepRaw Then
                        Try
                            Dim keep = BulkCopy.ToArray(pixels, CInt(pixelCount * 3L * 2L))
                            StoreRawBits(path, keep, fraction, width, height, normalization, toneMatrix, writeTime, demosaic,
                                         useHalfSize, cameraClipForVersion, pullClipForVersion, profileNeutral, legacyMonochrome)
                            kept = keep
                        Catch ex As OutOfMemoryException
                            ' Kein Speicher fuer den Zwischenspeicher ist kein Grund, den Decode
                            ' scheitern zu lassen - er kostet dann eben wieder einen vollen Lauf.
                            SyncLock _cacheLock
                                DropRawBits()
                            End SyncLock
                        End Try
                    End If
                    If warmOnly Then Return Nothing
                    ' Der Aufbau aus 16 Bit ist der teuerste Schritt nach LibRaw und hat keinen
                    ' Rueckruf; ein inzwischen ueberholter Lauf laesst ihn aus. Die linearen
                    ' Daten liegen dann schon im Zwischenspeicher.
                    If abortable AndAlso IsAbandoned() Then
                        DiagnosticLogService.LogAlways("RawDecodeService.Cancelled",
                            $"Aufbau aus 16 Bit ausgelassen, Ergebnis nicht mehr gebraucht: {IO.Path.GetFileName(path)}")
                        Return Nothing
                    End If
                    ' AUS DER EIGENEN KOPIE UMSETZEN, wenn es sie gibt, und LibRaws Bild vorher
                    ' freigeben: beide tragen dieselben Werte, und waehrend des Umsetzens laege
                    ' sonst das Bild ein zweites Mal im Speicher (bei 45 Megapixeln 270 MB). Der
                    ' Inhalt des Feldes aendert sich nach dem Sichern nicht mehr.
                    If kept IsNot Nothing Then
                        keptPin = GCHandle.Alloc(kept, GCHandleType.Pinned)
                        pixels = keptPin.AddrOfPinnedObject()
                        If expanded <> IntPtr.Zero Then
                            Marshal.FreeHGlobal(expanded)
                            expanded = IntPtr.Zero
                        End If
                        If image <> IntPtr.Zero Then _clearMem.Invoke(image)
                        image = IntPtr.Zero
                    End If
                    ' Mit Entrauschen aus dessen Ergebnis statt aus den verrauschten Daten.
                    Dim denoisedSource = If(keepRaw AndAlso Not useHalfSize,
                                            ModelDenoisedSource(path, pixels, width, height, modelDenoise, toneMatrix, modelDenoiseMethod), Nothing)
                    If denoisedSource IsNot Nothing Then
                        Dim denoisedPin = GCHandle.Alloc(denoisedSource, GCHandleType.Pinned)
                        Try
                            Return BuildFrom16Bit(denoisedPin.AddrOfPinnedObject(), width, height, lens, baseEv, normalization,
                                                  wantedKnee, sliderEv, ShadowSaturationForFile(path), toneMatrix,
                                                  brightColor:=BrightColorFor(highlightColorVersion, pullClipForVersion),
                                                  cameraProfile:=cameraProfile, profileNeutral:=profileNeutral)
                        Finally
                            denoisedPin.Free()
                        End Try
                    End If
                    Return BuildFrom16Bit(pixels, width, height, lens, baseEv, normalization, wantedKnee, sliderEv,
                                          ShadowSaturationForFile(path), toneMatrix,
                                          brightColor:=BrightColorFor(highlightColorVersion, pullClipForVersion),
                                          cameraProfile:=cameraProfile, profileNeutral:=profileNeutral, fraction:=fraction)
                End If
                ' Ohne lineare Daten gibt es nichts vorzuwaermen.
                If warmOnly Then Return Nothing
                ' Im Kameraraum angefordert, aber nicht in 16 Bit geliefert: die Farben stimmten nicht,
                ' und die Matrix fuer 8 Bit gibt es hier nicht. Lieber der Rueckfall des Aufrufers.
                If libRawMatrixOwnedByUs Then Return Nothing

                Dim bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque))
                Try
                    Dim targetPtr = bitmap.GetPixels()
                    If targetPtr = IntPtr.Zero Then
                        bitmap.Dispose()
                        Return Nothing
                    End If
                    Dim targetStride = bitmap.RowBytes
                    Dim rowLength = width * 4
                    Dim row(rowLength - 1) As Byte
                    ' NUR NOCH DER 8-BIT-FALL. Er entsteht, wenn LibRaw keine lineare Ausgabe
                    ' liefern kann (fehlende Schalter) oder die Datei eine RGB-Huelle ist; dann
                    ' gibt es keine Rampe, in die etwas gehoerte, und die Bildpunkte werden nur
                    ' umgepackt. Der 16-Bit-Weg steht darueber und kehrt dort zurueck.
                    Dim sourceStride = width * 3
                    Dim rgb(sourceStride - 1) As Byte
                    For y = 0 To height - 1
                        Marshal.Copy(pixels + y * sourceStride, rgb, 0, sourceStride)
                        Dim d = 0
                        For x = 0 To width - 1
                            row(d) = rgb(x * 3 + 2)      ' B
                            row(d + 1) = rgb(x * 3 + 1)  ' G
                            row(d + 2) = rgb(x * 3)      ' R
                            row(d + 3) = 255
                            d += 4
                        Next
                        Marshal.Copy(row, 0, IntPtr.Add(targetPtr, y * targetStride), rowLength)
                    Next
                    ' Reihenfolge: erst Vignettierung und Farbquerfehler (beide im Umsetzungsschritt
                    ' oben, auf den unveraenderten Bildpunkten gemessen), DANN die Verzeichnung.
                    ' Andersherum wuerden beide an verschobenen Stellen rechnen. Die Verzeichnung
                    ' laeuft aber nicht mehr hier, sondern hinter dem Zwischenspeicher
                    ' (MitVerzeichnung) - so wirft ihr Umschalten den Decode nicht weg. An der
                    ' Reihenfolge aendert das nichts: was hier zurueckkommt, ist genau das Bild vor
                    ' der Verzeichnung.
                    Return bitmap
                Catch
                    bitmap.Dispose()
                    Return Nothing
                End Try
            Catch
                Return Nothing
            Finally
                If keptPin.IsAllocated Then keptPin.Free()
                If expanded <> IntPtr.Zero Then Marshal.FreeHGlobal(expanded)
                If image <> IntPtr.Zero Then _clearMem.Invoke(image)
                ' VOR dem Schliessen austragen: danach kann ein neues Handle dieselbe Adresse
                ' bekommen, und das Austragen naehme ihm seine Frage weg. Nach einem gelungenen
                ' make_mem_image ist beides schon geschehen (handleClosed).
                If Not handleClosed Then
                    If abortable Then EndAbortable(handle)
                    CloseHandle(handle)
                End If
                ' Was LibRaw an kleineren Bloecken freigegeben hat, liegt noch im Haufen der
                ' C-Bibliothek; ans System geht es erst auf Anstoss (NativeHeap).
                NativeHeap.TrimSoon()
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
                If plainPin.IsAllocated Then plainPin.Free()
            End Try
        End Function

        ''' <summary>Faechert ein einkanaliges Bild (Graustufen, 1 oder 2 Byte je Wert) auf drei
        ''' gleiche Kanaele auf, in einen neuen nativen Puffer (Freigabe mit FreeHGlobal beim
        ''' Aufrufer), oder IntPtr.Zero. Grau bleibt so grau: jeder weitere Schritt rechnet mit drei
        ''' gleichen Werten und behandelt sie gleich. Zeilenweise ueber ein verwaltetes Feld, weil
        ''' VB keine Zeiger kennt.</summary>
        Private Shared Function ExpandGrayToRgb(source As IntPtr, pixelCount As Long, bytesPerSample As Integer) As IntPtr
            Dim total = pixelCount * 3L * bytesPerSample
            If total > Integer.MaxValue Then Return IntPtr.Zero
            Dim target = Marshal.AllocHGlobal(CInt(total))
            Const chunk As Integer = 65536
            Dim inBuf(chunk * bytesPerSample - 1) As Byte
            Dim outBuf(chunk * 3 * bytesPerSample - 1) As Byte
            Dim done As Long = 0
            While done < pixelCount
                Dim n = CInt(Math.Min(chunk, pixelCount - done))
                Marshal.Copy(source + CInt(done * bytesPerSample), inBuf, 0, n * bytesPerSample)
                Dim o = 0
                For i = 0 To n - 1
                    Dim s = i * bytesPerSample
                    For c = 0 To 2
                        For b = 0 To bytesPerSample - 1
                            outBuf(o) = inBuf(s + b)
                            o += 1
                        Next
                    Next
                Next
                Marshal.Copy(outBuf, 0, target + CInt(done * 3L * bytesPerSample), o)
                done += n
            End While
            Return target
        End Function


        ''' <summary>Dither-Schwellen fuer die 16-nach-8-Quantisierung: geordnete 8x8-Bayer-Matrix
        ''' (dieselbe rekursive Konstruktion wie in der Punktoperationskette, dort privat), als
        ''' Integer-Schwelle T skaliert, sodass out = (v*255 + T) \ 65535 mittelwerttreu
        ''' quantisiert. Positionsbasiert und damit deterministisch - derselbe Decode liefert
        ''' bitgleiche Ergebnisse, was der Vorschau-Cache voraussetzt.</summary>
        Private Shared ReadOnly DitherThresholds As Integer() = BuildDitherThresholds()

        ''' <summary>MESSSCHALTER, ab Werk an: das Dither beim Umsetzen nach 8 Bit. Aus wird gerundet
        ''' (REGLER_DITHER=0), damit sich messen laesst, wie stark die Kette auf eine halbe Stufe
        ''' am Eingang reagiert.</summary>
        Friend Shared DitherEnabled As Boolean = True

        Private Shared Function BuildDitherThresholds() As Integer()
            ' Rekursive Bayer-Konstruktion: M(2n) = [4M(n), 4M(n)+2; 4M(n)+3, 4M(n)+1]
            Dim m = New Integer() {0, 2, 3, 1}
            Dim size = 2
            While size < 8
                Dim n2 = size * 2
                Dim dst = New Integer(n2 * n2 - 1) {}
                For y = 0 To size - 1
                    For x = 0 To size - 1
                        Dim v = m(y * size + x) * 4
                        dst(y * n2 + x) = v
                        dst(y * n2 + (x + size)) = v + 2
                        dst((y + size) * n2 + x) = v + 3
                        dst((y + size) * n2 + (x + size)) = v + 1
                    Next
                Next
                m = dst
                size = n2
            End While
            Dim thresholds = New Integer(63) {}
            For i = 0 To 63
                ' T = ((2*m+1)/128) * 65535: Schwellenmitte je Zelle, Mittelwert exakt 0,5 LSB.
                thresholds(i) = ((2 * m(i) + 1) * 65535) \ 128
            Next
            Return thresholds
        End Function

        ''' <summary>Packt LibRaws 16-Bit-Ausgabe nach Bgra8888 und quantisiert dabei mit
        ''' Bayer-Dither statt durch Abschneiden.
        '''
        ''' DER REGELWEG jedes RAW-Decodes (DecodeOutputBits = 16). Die Diagnose ruft die Methode
        ''' zusaetzlich direkt auf, um die Quantisierung einzeln zu messen.
        '''
        ''' WARUM ueberhaupt: gemessen tragen dunkle Flaechen eines Konzertfotos nur 1-3 Byte
        ''' Kanalabstand. Beim direkten 8-Bit-Decode faellt dieser Rest beim Runden weg, BEVOR
        ''' irgendein Regler ihn anheben kann - eine Aufhellung der Tiefen zieht dann graue statt
        ''' farbiger Flaechen hoch. Mit Dither bleibt der Sub-Byte-Anteil als raeumliches Muster
        ''' erhalten; die ohnehin laufende Farbrauschreduzierung mittelt ihn wieder heraus.
        ''' Der Preis ist LibRaws doppelt so grosser Zwischenpuffer (45 MP: 270 statt 135 MB),
        ''' der unmittelbar nach dem Umpacken wieder freigegeben wird.
        '''
        ''' Zeilenweise aus dem nativen Puffer kopiert, damit kein zweiter Vollbild-Puffer
        ''' entsteht.</summary>

        ''' <summary>Adobes ACR-Standardtonkurve (dng_tone_curve_acr3_default aus dem oeffentlichen
        ''' DNG-SDK), auf 129 Stuetzstellen gerastert - linear ein, linear aus. Der Rasterfehler
        ''' gegen die 1025 Originalstuetzstellen liegt bei 0,107 von 255, also unter einem halben
        ''' Tonwert. Sie darf mitgeliefert werden; Adobes TABELLENdaten (HueSatMap, LookTable)
        ''' duerfen es NICHT.</summary>
        Private Shared ReadOnly Acr3Kurve As Double() = {
            0.000000, 0.006230, 0.014850, 0.026430, 0.040020, 0.054830, 0.070570, 0.087100,
            0.104330, 0.122180, 0.140610, 0.159560, 0.179010, 0.198930, 0.219290, 0.239630,
            0.259610, 0.279180, 0.298330, 0.317040, 0.335310, 0.353130, 0.370500, 0.387420,
            0.403890, 0.419930, 0.435540, 0.450730, 0.465510, 0.479890, 0.493870, 0.507470,
            0.520690, 0.533560, 0.546070, 0.558240, 0.570070, 0.581590, 0.592810, 0.603730,
            0.614360, 0.624720, 0.634820, 0.644660, 0.654260, 0.663620, 0.672750, 0.681650,
            0.690350, 0.698830, 0.707110, 0.715200, 0.723090, 0.730810, 0.738340, 0.745700,
            0.752890, 0.759920, 0.766790, 0.773500, 0.780060, 0.786470, 0.792740, 0.798870,
            0.804860, 0.810720, 0.816450, 0.822050, 0.827530, 0.832880, 0.838120, 0.843240,
            0.848250, 0.853150, 0.857940, 0.862620, 0.867200, 0.871680, 0.876060, 0.880340,
            0.884530, 0.888620, 0.892620, 0.896530, 0.900350, 0.904080, 0.907730, 0.911300,
            0.914780, 0.918180, 0.921500, 0.924750, 0.927920, 0.931010, 0.934030, 0.936980,
            0.939860, 0.942660, 0.945400, 0.948070, 0.950670, 0.953200, 0.955670, 0.958080,
            0.960420, 0.962710, 0.964930, 0.967090, 0.969190, 0.971230, 0.973220, 0.975150,
            0.977020, 0.978840, 0.980610, 0.982320, 0.983980, 0.985580, 0.987140, 0.988640,
            0.990090, 0.991500, 0.992850, 0.994160, 0.995420, 0.996640, 0.997800, 0.998920,
            1.000000
        }

        ''' <summary>FBDD-Stufe von LibRaw: 0 = aus, 1 = leicht, 2 = voll. Siehe Begruendung an der
        ''' Aufrufstelle - 2 ist beim Farbrauschen gemessen schlechter als 1.</summary>
        Private Const FbddRauschminderung As Integer = 1

        ''' <summary>Grundbelichtung in EV und Schwarzabzug der Belichtungsrampe.
        '''
        ''' Beides sind ECHTE Groessen aus Adobes Pipeline (BaselineExposure bzw. der Schwarzabzug
        ''' des DNG-SDK), keine freien Parameter. Gefittet gegen Referenz-Exporte OHNE Preset an
        ''' DREI Motiven mit angeglichener Geometrie; das Optimum liegt bei allen dreien auf
        ''' demselben Paar - also kamerafest, nicht motivabhaengig. Mittlerer |dRGB| zur Referenz:
        ''' Basis gegen Basis 13,1/15,0/25,1 (Auto-Aufhellung) auf 5,4/5,4/15,5; durch die
        ''' unveraenderte Preset-Kette 16,4/21,5/15,7 auf 11,8/12,7/13,7.
        '''
        ''' MESSHINWEIS: der Referenz-Export entzerrt standardmaessig mit dem Objektivprofil und skaliert
        ''' dabei um rund 2 %. Ohne Geometrie-Angleich misst ein Vergleich vor allem
        ''' Fehlregistrierung (WID_7643: 27,2 statt 15,9). FerrumPix baut die Objektivkorrektur
        ''' bewusst NICHT nach - siehe RAW_UND_FARBE.md.</summary>
        Friend Const BaseExposureEv As Double = 0.5
        Private Const BlackSubtraction As Double = 0.003

        ''' <summary>Tontabellen je Grundbelichtung. Frueher gab es genau EINE, weil die
        ''' Grundbelichtung eine Konstante war; mit den Kamera-Referenzwerten gibt es je Kamera eine.
        ''' Der Aufbau kostet 65536 Schritte, in der Praxis liegen aber nur eine Handvoll Werte an -
        ''' deshalb ein kleiner Speicher statt Neuaufbau je Bild.
        '''
        ''' BEGRENZT auf die zuletzt gebrauchten <see cref="ToneTableLimit"/>: der Schluessel traegt
        ''' auch die Reglerbelichtung und das Knie, und jede neue Stellung legte 256 KB dazu, die nie
        ''' wieder frei wurden. Daneben die Tabelle als Gleitkomma fuer die Tonstufe in ProPhoto
        ''' (<see cref="ToneTableFloatFor"/>), unter demselben Schluessel; sie entstand vorher bei
        ''' jeder Umsetzung neu, auf dem Haufen fuer grosse Objekte.</summary>
        Private Shared ReadOnly ToneTables As New Dictionary(Of String, Integer())
        Private Shared ReadOnly ToneTablesFloat As New Dictionary(Of String, Single())
        Private Shared ReadOnly ToneTableOrder As New LinkedList(Of String)
        Private Shared ReadOnly ToneTablesLock As New Object()
        Private Const ToneTableLimit As Integer = 16

        Private Shared Function ToneTableKey(ev As Double, blackLevel As Double, knee As Double) As String
            Return CInt(Math.Round(ev * 1000.0)).ToString(Globalization.CultureInfo.InvariantCulture) &
                   "/" & CInt(Math.Round(blackLevel * 1000000.0)).ToString(Globalization.CultureInfo.InvariantCulture) &
                   "/" & CInt(Math.Round(knee * 1000.0)).ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Merkt <paramref name="key"/> als zuletzt gebraucht und wirft die aeltesten
        ''' Tabellen hinaus, wenn mehr als <see cref="ToneTableLimit"/> da sind. Nur unter
        ''' <see cref="ToneTablesLock"/> aufrufen.</summary>
        Private Shared Sub TouchToneTable(key As String)
            ToneTableOrder.Remove(key)
            ToneTableOrder.AddFirst(key)
            While ToneTableOrder.Count > ToneTableLimit
                Dim oldest = ToneTableOrder.Last.Value
                ToneTableOrder.RemoveLast()
                ToneTables.Remove(oldest)
                ToneTablesFloat.Remove(oldest)
            End While
        End Sub

        ''' <summary>Die Tontabelle wie <see cref="ToneTableFor"/>, als Gleitkomma 0..1.</summary>
        Private Shared Function ToneTableFloatFor(ev As Double, blackLevel As Double, knee As Double,
                                                  Optional curve As Double() = Nothing, Optional curveKey As String = "") As Single()
            Dim table = ToneTableFor(ev, blackLevel, knee, curve, curveKey)
            Dim key = ToneTableKey(ev, blackLevel, knee) & curveKey
            SyncLock ToneTablesLock
                Dim existing As Single() = Nothing
                If ToneTablesFloat.TryGetValue(key, existing) Then Return existing
                Dim built(65535) As Single
                For i = 0 To 65535
                    built(i) = table(i) / 65535.0F
                Next
                ToneTablesFloat(key) = built
                ' Auch hier merken: haette ein anderer Faden den Schluessel zwischen den beiden
                ' Sperren verdraengt, bliebe die Gleitkommatabelle sonst fuer immer liegen.
                If Not ToneTables.ContainsKey(key) Then ToneTables(key) = table
                TouchToneTable(key)
                Return built
            End SyncLock
        End Function

        ''' <summary>Die Tontabelle zu einer Grundbelichtung und einem Schwarzabzug.
        '''
        ''' DER SCHWARZABZUG IST SEIT DEM 21.09.2026 EIN PARAMETER und keine Konstante mehr. Er
        ''' ist ein Anteil des Datenbereichs, und die Lichterrettung aendert genau diesen Bereich:
        ''' unter LibRaws Lichtermodus 1 liegen dieselben Sensorwerte um den Normierungsfaktor
        ''' tiefer, also muss der Schwarzpunkt mit. Bliebe er stehen, zoege die Rampe an einer
        ''' Stelle ab, die nicht mehr Schwarz ist.</summary>
        Friend Shared Function ToneTableFor(ev As Double,
                                            Optional blackLevel As Double = BlackSubtraction,
                                            Optional knee As Double = 1.0,
                                            Optional curve As Double() = Nothing,
                                            Optional curveKey As String = "") As Integer()
            ' <curve>, <curveKey>: die Tonkurve eines Kameraprofils statt der ACR3-Kurve
            ' (ProfileToneCurveTable) und ihr Teil des Schluessels; ohne beides wie vorher.
            Dim key = ToneTableKey(ev, blackLevel, knee) & curveKey
            SyncLock ToneTablesLock
                Dim existing As Integer() = Nothing
                If ToneTables.TryGetValue(key, existing) Then
                    TouchToneTable(key)
                    Return existing
                End If
                Dim built = BuildToneTable(ev, blackLevel, knee, curve)
                ToneTables(key) = built
                TouchToneTable(key)
                Return built
            End SyncLock
        End Function

        ''' <summary>Tabelle LINEAR (0..65535) -> sRGB-kodiert (0..65535). Getrennt von der
        ''' Tonkurve, weil der mittlere Kanal ZWISCHEN den beiden anderen interpoliert wird - und
        ''' zwar linear, vor der Gamma-Kodierung.</summary>
        Private Shared ReadOnly GammaTable As Integer() = BuildGammaTable()

        ''' <summary>Das Knie der Lichterschulter, in Einheiten der Rampe: 1,0 heisst KEINE
        ''' Schulter, also harter Beschnitt wie bisher. Darunter rollt die Rampe alles oberhalb
        ''' des Knies weich gegen 1 aus, statt es abzuschneiden.
        '''
        ''' <para>DIE FORM ist asymptotisch: <c>y = 1 - (1-k)*exp(-(v-k)/(1-k))</c>. Sie trifft am
        ''' Knie Wert UND Steigung der Geraden, laeuft monoton weiter und erreicht 1 nie ganz -
        ''' damit nimmt sie beliebig viel Kopffreiheit auf. Eine quadratische Schulter kann das
        ''' nicht: mit Steigung 1 am Knie faellt sie oberhalb von <c>2-k</c> wieder ab, und die
        ''' Kopffreiheit einer entklemmten Datei reicht gemessen bis fast zum Dreifachen.</para>
        '''
        ''' <para>DER PREIS steht in derselben Zeile: was heute bei 1,0 liegt, landet mit einem
        ''' Knie bei 0,8 auf 0,926. Die Lichter werden also dunkler, und genau das hat die
        ''' Messung von 2026-08 an der Schulter bemaengelt - damals allerdings OHNE entklemmten
        ''' Decode, also ohne irgendetwas, das die Schulter haette aufnehmen koennen.</para></summary>
        Friend Shared Function ShoulderAt(v As Double, knee As Double) As Double
            If knee >= 1.0 Then Return Math.Min(v, 1.0)
            If v <= knee Then Return v
            Dim span = 1.0 - knee
            Return 1.0 - span * Math.Exp(-(v - knee) / span)
        End Function

        ''' <summary>Umkehrung von <see cref="ShoulderAt"/>: welche Stelle der Rampe landet bei
        ''' <paramref name="knee"/> auf <paramref name="y"/>? Was am Anschlag liegt, kommt aus
        ''' 16 Bit nicht genauer zurueck: der Wert eine Stufe unter 1 steht fuer alles darueber.</summary>
        Friend Shared Function ShoulderInverse(y As Double, knee As Double) As Double
            If knee >= 1.0 OrElse y <= knee Then Return y
            Dim span = 1.0 - knee
            Dim rest = Math.Max(1.0 - y, 1.0 / 65535.0)
            Return knee - span * Math.Log(rest / span)
        End Function

        ''' <summary>Die Belichtungsrampe samt ACR3-Kurve als Tabelle: LINEAR (0..65535) hinein,
        ''' wieder linear in 0..65535 heraus. Einmal gebaut statt pro Pixel gerechnet: die Kurve wird
        ''' je Pixel ZWEIMAL gebraucht (hellster und dunkelster Kanal).
        '''
        ''' <paramref name="blackLevel"/> ist seit dem 21.09.2026 ein Parameter: er ist ein ANTEIL
        ''' des Datenbereichs, und LibRaws Lichtermodus 1 legt dieselben Sensorwerte um den
        ''' Normierungsfaktor tiefer. Bliebe der Schwarzpunkt fest, zoege die Rampe an einer
        ''' Stelle ab, die dann kein Schwarz mehr ist.</summary>
        Private Shared Function BuildToneTable(ev As Double, blackLevel As Double,
                                               Optional knee As Double = 1.0,
                                               Optional curve As Double() = Nothing) As Integer()
            Dim t(65535) As Integer
            Dim white = 1.0 / (2.0 ^ ev)
            Dim slope = 1.0 / (white - blackLevel)
            If knee = LinearToneKnee Then
                ' Linear (Filmnegativ): nur die Rampe, ohne Fuss, Schulter und Kurve.
                For i = 0 To 65535
                    t(i) = CInt(Math.Round(Math.Max(0.0, Math.Min(1.0, (i / 65535.0 - blackLevel) * slope)) * 65535.0))
                Next
                Return t
            End If
            ' Weicher Fuss wie im DNG-SDK: eine quadratische Anlaufstrecke um den Schwarzpunkt,
            ' sonst entstuende dort eine sichtbare Kante.
            Dim radius = Math.Min(0.5 * blackLevel, (1.0 / 16.0) / slope)
            Dim qScale = If(radius > 0, slope / (4.0 * radius), 0.0)
            For i = 0 To 65535
                Dim x = i / 65535.0
                Dim v As Double
                If x <= blackLevel - radius Then
                    v = 0.0
                ElseIf x >= blackLevel + radius Then
                    v = ShoulderAt((x - blackLevel) * slope, knee)
                Else
                    v = qScale * (x - (blackLevel - radius)) ^ 2
                End If
                t(i) = CInt(Math.Round(Math.Max(0.0, Math.Min(1.0, If(curve Is Nothing, Acr3CurveAt(v), CurveTableAt(curve, v)))) * 65535.0))
            Next
            Return t
        End Function

        ''' <summary>Was die Tonstufe fuer Werte UEBER dem Bereich der Tontabelle braucht: dieselbe Rampe
        ''' und Schulter wie <see cref="BuildToneTable"/>, nur einzeln gerechnet.</summary>
        Private Structure ToneBeyond
            Public Black As Double
            Public Slope As Double
            Public Knee As Double
            ''' Die Tonkurve eines Kameraprofils statt der ACR3-Kurve, sonst Nothing.
            Public Curve As Double()
        End Structure

        Private Shared Function ToneBeyondWhite(ev As Double, blackLevel As Double, knee As Double) As ToneBeyond
            Return New ToneBeyond With {.Black = blackLevel, .Slope = 1.0 / (1.0 / (2.0 ^ ev) - blackLevel), .Knee = knee}
        End Function

        ''' <summary>Die Tonstufe an einem linearen Wert in Gleitkomma (1 = Vollaussteuerung der
        ''' 16-Bit-Daten), Ergebnis linear 0..1. Bis 1 aus der Tontabelle, zwischen ihren Stufen
        ''' linear; darueber, wo nur die Tonstufe in ProPhoto hinkommt, Rampe, Schulter und ACR3-Kurve
        ''' wie beim Bau der Tabelle.</summary>
        <Runtime.CompilerServices.MethodImpl(Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)>
        Private Shared Function ToneAt(table As Single(), ByRef beyond As ToneBeyond, x As Single) As Single
            If x <= 0.0F Then Return table(0)
            If x < 1.0F Then
                Dim pos = x * 65535.0F
                ' Abschneiden statt Runden (Fix), und knapp unter 1 rundet Single die Stelle auf
                ' 65535 auf; der Nachbar fehlt dort.
                Dim i = Math.Min(65534, CInt(Fix(pos)))
                Dim f = pos - i
                Return table(i) + (table(i + 1) - table(i)) * f
            End If
            If beyond.Knee = LinearToneKnee Then Return CSng(Math.Max(0.0, Math.Min(1.0, (x - beyond.Black) * beyond.Slope)))
            Dim v = ShoulderAt((x - beyond.Black) * beyond.Slope, beyond.Knee)
            Return CSng(Math.Max(0.0, Math.Min(1.0, If(beyond.Curve Is Nothing, Acr3CurveAt(v), CurveTableAt(beyond.Curve, v)))))
        End Function

        ''' <summary>Die ACR3-Kurve an einer Stelle der Rampe (0..1), linear interpoliert zwischen
        ''' den 129 Stuetzstellen; das Ergebnis ist linear wie die Eingabe. Dieselbe Rechnung wie in
        ''' der Tontabelle, damit die Automatik die Wirkung der Belichtung in der RAW-Stufe mit genau
        ''' der Kurve vorhersagt, die der Decode rechnet.</summary>
        Friend Shared Function Acr3CurveAt(v As Double) As Double
            Dim pos = Math.Max(0.0, Math.Min(1.0, v)) * (Acr3Kurve.Length - 1)
            Dim idx = CInt(Math.Floor(pos))
            If idx > Acr3Kurve.Length - 2 Then idx = Acr3Kurve.Length - 2
            Dim f = pos - idx
            Return Acr3Kurve(idx) * (1.0 - f) + Acr3Kurve(idx + 1) * f
        End Function

        ''' <summary>Umkehrung von <see cref="Acr3CurveAt"/>: welche Stelle der Rampe landet auf dem
        ''' linearen Wert <paramref name="y"/>? Die Kurve steigt, also genuegt eine Halbierung.</summary>
        Friend Shared Function Acr3CurveInverse(y As Double) As Double
            If y <= Acr3CurveAt(0.0) Then Return 0.0
            If y >= Acr3CurveAt(1.0) Then Return 1.0
            Dim low = 0.0, high = 1.0
            For i = 1 To 40
                Dim mid = (low + high) / 2.0
                If Acr3CurveAt(mid) < y Then low = mid Else high = mid
            Next
            Return (low + high) / 2.0
        End Function

        Private Shared Function BuildGammaTable() As Integer()
            Dim t(65535) As Integer
            For i = 0 To 65535
                Dim v = i / 65535.0
                Dim sg = If(v <= 0.0031308, v * 12.92, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055)
                t(i) = CInt(Math.Round(Math.Max(0.0, Math.Min(1.0, sg)) * 65535.0))
            Next
            Return t
        End Function

        ''' <summary>Dieselbe Umsetzung in einen VOLLBILDPUFFER, als Huelle um
        ''' <see cref="Convert16Rows"/>.
        '''
        ''' KEIN Aufrufer in der Anwendung - der Decode schreibt zeilenweise. Sie steht fuer die
        ''' beiden Diagnosepruefungen „RAW-Decode 16→8: Dither ist mittelwerttreu und faerbt Grau
        ''' nicht ein" und „Der Decode wendet Vignettierung und Farbquerfehler wirklich an", die die
        ''' Umsetzung an einem Puffer mit bekanntem Inhalt messen und sie ueber Reflexion aufrufen.
        ''' Ein Puffer ist dort die brauchbare Form; entscheidend ist, dass beide Wege denselben Kern
        ''' nehmen, sodass das Gemessene nicht vom Ausgelieferten abweichen kann. Wer diese
        ''' Pruefungen entfernt, entfernt auch diese Huelle.</summary>
        Private Shared Sub Convert16(data As IntPtr, width As Integer, height As Integer, pixels As Byte(),
                                     Optional lens As LensDataService.Korrektur = Nothing,
                                     Optional exposureEv As Double = BaseExposureEv,
                                     Optional blackLevel As Double = BlackSubtraction,
                                     Optional knee As Double = 1.0)
            Dim rowBytes = width * 4
            Convert16Rows(data, width, height,
                          Sub(y, row) Array.Copy(row, 0, pixels, y * rowBytes, rowBytes),
                          lens, exposureEv, blackLevel, knee)
        End Sub

        ''' <summary>Die Puffer eines Fadens in <see cref="Convert16Rows"/>: der Ring der gelesenen
        ''' Zeilen, die Zeile aus dem Speicher und die Ausgabezeilen. Ein Band traegt nichts aus dem
        ''' vorigen weiter, der Ring faengt je Band leer an.</summary>
        Private NotInheritable Class BandBuffers
            Friend ReadOnly Ring As Single()()
            Friend ReadOnly RingRow As Integer()
            Friend ReadOnly Stored As Short()
            Friend ReadOnly RowBytes As Byte()
            Friend ReadOnly DeepRow As Short()

            Friend Sub New(width As Integer, ringSize As Integer, withDeepRow As Boolean)
                Ring = New Single(ringSize - 1)() {}
                For i = 0 To ringSize - 1
                    Ring(i) = New Single(width * 3 - 1) {}
                Next
                RingRow = New Integer(ringSize - 1) {}
                Stored = New Short(width * 3 - 1) {}
                RowBytes = New Byte(width * 4 - 1) {}
                If withDeepRow Then DeepRow = New Short(width * 4 - 1) {}
            End Sub
        End Class

        ''' <summary>16-Bit-LINEARE LibRaw-Ausgabe in 8-Bit-sRGB umsetzen: Belichtungsrampe,
        ''' ACR3-Tonkurve nach Adobes RGBTone-Regel, sRGB-Gamma, Bayer-Dither. Umgesetzt wird EINE
        ''' Zeile nach der anderen in <paramref name="rowBuffer"/>; wohin sie geht, entscheidet der
        ''' Aufrufer in <paramref name="onRow"/>.
        '''
        ''' RGBTone heisst: die Kurve laeuft auf dem HELLSTEN und dem DUNKELSTEN Kanal, der
        ''' mittlere wird zwischen den beiden Ergebnissen interpoliert. Kanalweise angewandt
        ''' verschoebe die Kurve den Farbton - genau der Fehler, der Lichter ausbleichen laesst.
        '''
        ''' Der Dither benutzt DIESELBE Schwelle fuer alle drei Kanaele eines Pixels: kanalweise
        ''' verschiedene Schwellen faerben neutrale Flaechen ein.
        '''
        ''' WARUM ZEILENWEISE: vorher entstand hier ein 8-Bit-Vollbildpuffer, der bei 45 Megapixeln
        ''' rund 180 MB gross ist, auf dem Haufen fuer grosse Objekte landet und danach noch einmal
        ''' vollstaendig in die Bitmap kopiert wurde. Eine Zeile ist ein paar Kilobyte, wird
        ''' wiederverwendet und geht direkt an ihr Ziel.</summary>
        Private Shared Sub Convert16Rows(data As IntPtr, width As Integer, height As Integer,
                                         onRow As Action(Of Integer, Byte()),
                                         Optional lens As LensDataService.Korrektur = Nothing,
                                         Optional exposureEv As Double = BaseExposureEv,
                                         Optional blackLevel As Double = BlackSubtraction,
                                         Optional knee As Double = 1.0,
                                         Optional shadowSaturation As Single() = Nothing,
                                         Optional toneMatrix As Single() = Nothing,
                                         Optional onDeepRow As Action(Of Integer, Short()) = Nothing,
                                         Optional fringeOwner As Object = Nothing,
                                         Optional magentaRecovery As Boolean = True,
                                         Optional brightColor As BrightColorRequest = Nothing,
                                         Optional profileRequest As ProfileToneRequest = Nothing,
                                         Optional fraction As Byte() = Nothing)
            ' <fraction>: je Wert der Rest auf den genauen Wert (RawDecodeServiceOwnFloatDng.vb), nur auf
            ' dem Weg in ProPhoto. Ohne ihn sind die Zeilen unten ganze Zahlen in Gleitkomma, und es wird
            ' gerechnet wie mit den Ganzzahlen selbst.
            ' <profileRequest>: die Tabellen eines Kameraprofils (RawDecodeServiceCameraProfile.vb),
            ' angewandt in linearem ProPhoto vor der Tonstufe; nur auf dem Weg in ProPhoto. Nothing
            ' rechnet bitgleich wie vorher.
            ' <brightColor>: die Fassung der Farbe heller Flaechen (ImageAdjustments.HighlightColorVersion)
            ' samt Klemmgrenzen fuer ihren Kanalzug; nur auf dem Weg in ProPhoto und nicht fuer
            ' lineares Licht. Nothing oder Fassung 0 rechnet bitgleich wie vorher.
            ' <onDeepRow>: dieselbe Zeile VOR dem Dither, 16 Bit je Kanal nach der Gammatabelle, vier
            ' Werte je Bildpunkt (Rot, Gruen, Blau, Alpha) fuer das tiefe Bild der 16-Bit-Ausgabe
            ' (ImageProcessorDeep.vb). Das 8-Bit-Bild ist genau diese Zeile mit Dither.
            ' <magentaRecovery>: False fuer lineares Licht (RawDecodeServiceLinear.vb). Die Korrektur
            ' rosa Lichter gilt Sensorkanaelen, die nach dem Weissabgleich einzeln klemmen; eine EXR
            ' oder ein Gleitkomma-TIFF kennt das nicht, dort waere ein helles Magenta echt.
            Dim thresholds = If(DitherEnabled, DitherThresholds, Enumerable.Repeat(32767, 64).ToArray())
            ' Mit der Tonkurve eines Kameraprofils deren Tabelle statt der ACR3-Kurve.
            Dim profileCurve = If(profileRequest IsNot Nothing AndAlso toneMatrix IsNot Nothing, profileRequest.ToneCurve, Nothing)
            Dim profileCurveKey = If(profileCurve Is Nothing, "", "|dcp" & profileRequest.ToneCurveKey)
            Dim ton = ToneTableFor(exposureEv, blackLevel, knee, profileCurve, profileCurveKey)
            ' Tonstufe in ProPhoto (WideToneStage): die Kameramatrix nach linearem sRGB, schon durch
            ' 65535 geteilt, von dort nach ProPhoto und der Rueckweg nach sRGB.
            Dim wide = toneMatrix IsNot Nothing
            Dim pm(8) As Single, sm(8) As Single, tp(8) As Single
            ' Die Tontabelle als Gleitkomma 0..1, aus dem Speicher der Tontabellen; der Schleife spart
            ' das die Umrechnung je Bildpunkt.
            Dim tonF As Single() = Nothing
            If wide Then
                For i = 0 To 8
                    pm(i) = toneMatrix(i) / 65535.0F
                    tp(i) = CSng(PointColorMath.SrgbToProPhoto(i))
                    sm(i) = CSng(PointColorMath.ProPhotoToSrgb(i))
                Next
                tonF = ToneTableFloatFor(exposureEv, blackLevel, knee, profileCurve, profileCurveKey)
            End If
            Dim beyond = ToneBeyondWhite(exposureEv, blackLevel, knee)
            beyond.Curve = profileCurve
            Dim profileTables = If(wide, profileRequest, Nothing)
            ' Fassung der Farbe heller Flaechen: Kanalzug (mit Klemmgrenzen) und gemeinsame Schulter.
            Dim brightVersion = If(wide AndAlso magentaRecovery AndAlso brightColor IsNot Nothing, brightColor.Version, 0)
            Dim pullOn = brightVersion >= 1 AndAlso brightColor.PullClip IsNot Nothing
            Dim pir = 0.0F, pig = 0.0F, pib = 0.0F
            If pullOn Then
                pir = CSng(1.0 / brightColor.PullClip(0)) : pig = CSng(1.0 / brightColor.PullClip(1)) : pib = CSng(1.0 / brightColor.PullClip(2))
            End If
            Dim pullLuminance = If(pullOn, PullLuminanceWeights(pm), Nothing)
            Dim versionShoulder = brightVersion >= 1 AndAlso ShoulderChromaPercent = 0
            Dim holdShoulderLuminance = ShoulderChromaPercent <> 0 AndAlso ShoulderChromaKeepLuminance <> 0
            ' Messschalter MagentaRecoveryIgnoresHeadroom: die Korrektur rosa Lichter sieht die Werte
            ' so, als waeren sie nicht fuer den Kopfraum der Rekonstruktion halbiert worden.
            Dim magentaScale = If(MagentaRecoveryIgnoresHeadroom AndAlso HighlightReconstruction AndAlso HighlightReconstructionRebuild,
                                  CSng(ReconstructionHeadroom), 1.0F)
            Dim shadowSteps = If(shadowSaturation Is Nothing, 0, shadowSaturation.Length - 1)
            Dim shadowScale = shadowSteps / 65535.0F
            Dim gamma = GammaTable
            Dim rowBytes = width * 6

            ' Farbquerfehler und Vignettierung werden BEIM UMSETZEN erledigt - ein eigener Durchgang
            ' ueber 20 MP waere ein zweites Mal Speicherbandbreite fuer nichts. Und beide gehoeren
            ' hierher, weil hier noch LINEARE 16-Bit-Werte anliegen: nach der Gamma-Kodierung zu
            ' interpolieren zieht Kanten schief, und eine Helligkeitskorrektur waere dort schlicht
            ' falsch gerechnet.
            '
            ' Die Verzeichnung sitzt BEWUSST NICHT hier: sie verschiebt Pixel um Dutzende Zeilen,
            ' waehrend der Zeilenring unten auf Bruchteile eines Pixels ausgelegt ist. Sie ist eine
            ' eigene Stufe hinter dem Decode.
            Dim korrigiertTca = lens IsNot Nothing AndAlso lens.HasChromaticAberration
            Dim korrigiertVignette = lens IsNot Nothing AndAlso lens.HasVignetting
            Dim korrigiert = korrigiertTca OrElse korrigiertVignette
            Dim cx = (width - 1) / 2.0, cy = (height - 1) / 2.0
            ' Der Faktor kommt mit den Massen DIESES Bildes, nicht aus dem Abgleich - siehe
            ' LensDataService.NormScaleFor.
            Dim normScale = LensDataService.NormScaleFor(lens, width, height)
            Dim cornerScale = If(lens IsNot Nothing, lens.CornerScale, 1.0)
            ' Die Verstaerkungskarten einer DNG (OpcodeList3) gehoeren zur Vignettierung und wirken
            ' je Ebene: auf dem Weg in ProPhoto auf die Kamerakanaele, wo die Spezifikation sie
            ' vorsieht, sonst naeherungsweise auf die sRGB-Kanaele.
            Dim planeGains = If(korrigiertVignette AndAlso lens.GainMaps IsNot Nothing,
                                lens.GainMaps.SamplerFor(width, height, lens.VignettingStrength), Nothing)

            ' Zeilenring: Gruen kommt aus der eigenen Zeile, Rot und Blau aus benachbarten. Die
            ' Verschiebung ist klein, deshalb reichen wenige Zeilen - und es bleibt bei EINER
            ' Kopie je Quellzeile statt einer je Zugriff.
            '
            ' WIE GROSS DER RING SEIN MUSS, folgt aus der groessten Verschiebung. Er stand fest auf
            ' acht Zeilen; mit Profil und Feinkorrektur am Anschlag verschiebt sich Rot oder Blau am
            ' Rand eines hohen Bildes aber um acht Zeilen und mehr. Dann faellt die gesuchte Zeile
            ' auf denselben Platz wie die gerade bearbeitete und ueberschreibt sie mitten in der
            ' Zeile. Der Ring muss also das ganze Fenster von der kleinsten bis zur groessten
            ' benoetigten Zeile fassen, mit einer Zeile Luft fuer die bilineare Abtastung.
            Dim ringSize = 8
            If korrigiertTca Then
                Dim maxShift = 0.0
                Dim rMax = Math.Sqrt(cx * cx + cy * cy)
                For stepIndex = 1 To 32
                    Dim rPix = rMax * stepIndex / 32.0
                    For Each isRed In {True, False}
                        Dim f = LensDataService.ChromaticAberrationFactor(lens, rPix * normScale, isRed)
                        maxShift = Math.Max(maxShift, Math.Abs(f - 1.0) * rPix)
                    Next
                Next
                ringSize = Math.Max(ringSize, 2 * CInt(Math.Ceiling(maxShift)) + 4)
            End If

            ' DER VORRAT DES FARBQUERFEHLERS (FringePlane): Rot und Blau jeder Stelle, abgetastet und
            ' durch die Kameramatrix, haengen nicht an Belichtung und Lichtern. Wer dieselben Daten
            ' ein zweites Mal umsetzt, liest sie, statt je Bildpunkt zweimal bilinear abzutasten.
            ' Nur auf dem Weg in ProPhoto und ohne Verstaerkungskarten (mit ihnen steckte die
            ' Staerke der Vignettierung in den Werten). Bricht der Lauf ab, geht der Vorrat verloren
            ' statt halb gefuellt zurueck.
            Dim fringe As Single() = Nothing
            Dim fringeFill As Single() = Nothing
            Dim fringeKey As String = Nothing
            If korrigiertTca AndAlso wide AndAlso planeGains Is Nothing AndAlso fringeOwner IsNot Nothing Then
                fringeKey = FringePlane.KeyFor(lens, width, height, normScale, pm)
                ' Mit dem Kanalzug der Fassung stehen gezogene Werte im Vorrat.
                If pullOn Then fringeKey &= "|zug" & brightVersion.ToString(Globalization.CultureInfo.InvariantCulture)
                FringePlane.Take(fringeOwner, fringeKey, width, height, fringe, fringeFill)
            End If

            ' IN BAENDERN AUF ALLEN KERNEN. Jede Ausgabezeile haengt nur von wenigen
            ' Nachbarzeilen ab, und das Dither nur von der Lage: aufgeteilt kommt Bit fuer Bit
            ' dasselbe Bild heraus. Vorher lief das auf einem Faden und kostete bei 32 Megapixeln
            ' mit Farbquerfehler und Vignettierung rund zwei Sekunden, bei JEDER Bewegung eines
            ' Reglers der Objektivkorrektur (Nutzerbefund). Jedes Band hat Ring und Zeilenpuffer
            ' fuer sich; onRow bekommt den Puffer mit und darf nur die eigene Zeile beschreiben.
            Const BandRows = 64
            Dim bandCount = (height + BandRows - 1) \ BandRows
            ' Die Puffer gehoeren dem Faden und gehen von Band zu Band weiter: je Band frisch angelegt
            ' waren es bei 40 Megapixeln rund 80 MB Speichermuell je Umsetzung.
            ' Braucht niemand mehr das Bild (RunWhileWanted), hoert der Lauf zwischen zwei Baendern auf.
            Dim stillWanted = _stillWanted
            Dim finished = Parallel.For(0, bandCount,
                Function() New BandBuffers(width, ringSize, onDeepRow IsNot Nothing),
                Function(band As Integer, state As ParallelLoopState, buffers As BandBuffers) As BandBuffers
                    If Not StillNeeded(stillWanted) Then
                        state.Stop()
                        Return buffers
                    End If
                    Dim ring = buffers.Ring
                    Dim stored = buffers.Stored
                    Dim ringRow = buffers.RingRow
                    Array.Fill(ringRow, -1)
                    Dim rowBuffer = buffers.RowBytes
                    Dim deepRow = buffers.DeepRow
                    ' MIT Typangabe: ohne sie ist das ein anonymer Delegattyp, und jede Uebergabe an
                    ' SampleBilinear(Rgb), die Func(Of Integer, Single()) erwarten, baute einen neuen
                    ' Delegaten samt Huelle, zwei je Bildpunkt mit Farbquerfehler (gemessen 3 bis 7,5 GB
                    ' angelegter Speicher und 117 bis 324 ms je Aufbau bei 24 bis 61 MP).
                    Dim FetchRow As Func(Of Integer, Single()) = Function(zy As Integer) As Single()
                                       Dim yy = Math.Min(Math.Max(zy, 0), height - 1)
                                       Dim slot = yy Mod ringSize
                                       If ringRow(slot) <> yy Then
                                           ' Versatz in Integer, siehe HeifDecodeService: IntPtr
                                           ' addiert nur Integer. Die Schranke des Aufrufers ist auf
                                           ' 6 Byte je Pixel bemessen, also auf genau diese Schrittweite.
                                           Marshal.Copy(data + yy * rowBytes, stored, 0, width * 3)
                                           ' And &HFFFF hebt die Short-Werte vorzeichenfrei an (VB hat kein
                                           ' UShort-Marshalling ueber Marshal.Copy).
                                           Dim line = ring(slot)
                                           If fraction Is Nothing Then
                                               For i = 0 To line.Length - 1
                                                   line(i) = stored(i) And &HFFFF
                                               Next
                                           Else
                                               Dim first = yy * width * 3
                                               For i = 0 To line.Length - 1
                                                   line(i) = Math.Max(0.0F, (stored(i) And &HFFFF) + FractionValue(fraction(first + i)))
                                               Next
                                           End If
                                           ringRow(slot) = yy
                                       End If
                                       Return ring(slot)
                                   End Function

                    For y = band * BandRows To Math.Min(height, (band + 1) * BandRows) - 1
                        Dim rowValues = FetchRow(y)
                        Dim d = 0
                        Dim ditherRow = (y And 7) << 3
                        Dim dyPix = y - cy
                        For x = 0 To width - 1
                            ' Auf dem Weg in ProPhoto die Werte der Zeile, sonst die Ganzzahlen daraus.
                            Dim cameraR = rowValues(x * 3), cameraG = rowValues(x * 3 + 1), cameraB = rowValues(x * 3 + 2)
                            Dim r = 0, g = 0, b = 0
                            If Not wide Then
                                r = CInt(cameraR) : g = CInt(cameraG) : b = CInt(cameraB)
                            End If
                            Dim vignetteGain = 1.0F
                            ' Farbquerfehler auf dem Weg in ProPhoto: Rot und Blau schon in linearem sRGB.
                            Dim tcaSrgb = False
                            Dim tcaRed = 0.0F, tcaBlue = 0.0F
                            Dim gainR = 1.0F, gainG = 1.0F, gainB = 1.0F
                            If korrigiert Then
                                If planeGains IsNot Nothing Then planeGains.GainsAt(x, y, gainR, gainG, gainB)
                                Dim dxPix = x - cx
                                ' EIN Radius fuer beide Korrekturen - die Wurzel ist der teuerste Anteil
                                ' dieser Schleife und wird nicht zweimal gezogen.
                                Dim rPix = Math.Sqrt(dxPix * dxPix + dyPix * dyPix)
                                Dim rNorm = rPix * normScale

                                If fringe IsNot Nothing Then
                                    ' Aus dem Vorrat (FringePlane): Rot und Blau dieser Stelle sind schon
                                    ' abgetastet und durch die Kameramatrix. NaN steht fuer die Bildmitte,
                                    ' an der es nichts zu verschieben gibt.
                                    Dim fi = (y * width + x) * 2
                                    tcaRed = fringe(fi)
                                    tcaBlue = fringe(fi + 1)
                                    tcaSrgb = Not Single.IsNaN(tcaRed)
                                ElseIf korrigiertTca AndAlso rPix > 0.0 Then
                                    ' ACHTUNG Konvention: der Faktor sagt, WIE WEIT AUSSEN der Kanal in der
                                    ' Aufnahme wirklich liegt (Rd = Ru * f, wie die Sammlung ihn definiert).
                                    ' Korrigiert wird deshalb, indem man ihn DORT abtastet, also mit dem
                                    ' Faktor MULTIPLIZIERT. Hier stand bis 0.9.54 das Teilen, mit dem
                                    ' Kommentar, Multiplizieren verdopple den Saum. Gemessen an echten Bildern
                                    ' ist es umgekehrt: an vier Objektiven mit deutlichem Querfehler im Profil
                                    ' (RF 24-240, AF-S DX 18-140, E 18-135, EF-S 18-55) wuchs der Rotversatz mit
                                    ' dem Teilen um den Profilwert und ging mit dem Multiplizieren fast auf null
                                    ' (Nutzerbefund Issue #66: "Farbsaeume korrigieren wirkt nicht").
                                    Dim fr = LensDataService.ChromaticAberrationFactor(lens, rNorm, True)
                                    Dim fb = LensDataService.ChromaticAberrationFactor(lens, rNorm, False)
                                    If wide Then
                                        ' Auf dem Weg in ProPhoto liegen hier noch Kameradaten. Verschoben
                                        ' wird aber ROT UND BLAU VON sRGB, wie auf dem alten Weg: die
                                        ' Profile und die Feinkorrektur von Hand sind daran geeicht. Mit
                                        ' Kamerakanaelen machte +35 von Hand den Saum doppelt so breit.
                                        Dim rx = cx + dxPix * fr, ry = cy + dyPix * fr
                                        Dim bx = cx + dxPix * fb, by = cy + dyPix * fb
                                        ' Alle drei Kamerakanaele einer Stelle in EINEM Zugriff
                                        ' (SampleBilinearRgb): dieselben Werte wie drei einzelne
                                        ' Abtastungen, aber Lage, Gewichte und die beiden Zeilen nur
                                        ' einmal. Je Kanal einzeln kostete der Farbquerfehler an 33
                                        ' Megapixeln 1,3 Sekunden des Umsetzens.
                                        Dim red0, red1, red2, blue0, blue1, blue2 As Single
                                        SampleBilinearRgb(FetchRow, width, height, rx, ry, fraction Is Nothing, red0, red1, red2)
                                        SampleBilinearRgb(FetchRow, width, height, bx, by, fraction Is Nothing, blue0, blue1, blue2)
                                        If pullOn Then
                                            ' Kanalzug der Fassung auch an den verschobenen Stellen,
                                            ' wie auf den Daten selbst.
                                            Dim ra As Single = red0, rb As Single = red1, rc As Single = red2
                                            Dim ba As Single = blue0, bb0 As Single = blue1, bc As Single = blue2
                                            VersionPullPixel(ra, rb, rc, pir, pig, pib, pullLuminance)
                                            VersionPullPixel(ba, bb0, bc, pir, pig, pib, pullLuminance)
                                            tcaRed = pm(0) * gainR * ra + pm(1) * gainG * rb + pm(2) * gainB * rc
                                            tcaBlue = pm(6) * gainR * ba + pm(7) * gainG * bb0 + pm(8) * gainB * bc
                                        ElseIf planeGains Is Nothing Then
                                            tcaRed = pm(0) * red0 +
                                                     pm(1) * red1 +
                                                     pm(2) * red2
                                            tcaBlue = pm(6) * blue0 +
                                                      pm(7) * blue1 +
                                                      pm(8) * blue2
                                        Else
                                            ' Die Karten gehoeren auf die Kamerakanaele VOR der Matrix;
                                            ' sie aendern sich ueber den Versatz des Saums nicht
                                            ' merklich, es gilt die Verstaerkung dieses Bildpunkts.
                                            tcaRed = pm(0) * gainR * red0 +
                                                     pm(1) * gainG * red1 +
                                                     pm(2) * gainB * red2
                                            tcaBlue = pm(6) * gainR * blue0 +
                                                      pm(7) * gainG * blue1 +
                                                      pm(8) * gainB * blue2
                                        End If
                                        tcaSrgb = True
                                        If fringeFill IsNot Nothing Then
                                            Dim fi = (y * width + x) * 2
                                            fringeFill(fi) = tcaRed
                                            fringeFill(fi + 1) = tcaBlue
                                        End If
                                    Else
                                        r = SampleBilinear(FetchRow, width, height, cx + dxPix * fr, cy + dyPix * fr, 0)
                                        b = SampleBilinear(FetchRow, width, height, cx + dxPix * fb, cy + dyPix * fb, 2)
                                    End If
                                Else
                                    If fringeFill IsNot Nothing Then
                                        Dim fi = (y * width + x) * 2
                                        fringeFill(fi) = Single.NaN
                                        fringeFill(fi + 1) = Single.NaN
                                    End If
                                End If

                                If korrigiertVignette Then
                                    ' Der gemessene Wert beschreibt den ABFALL, korrigiert wird durch
                                    ' Teilen. Und er rechnet mit r = 1 in der ECKE, nicht an der langen
                                    ' Kante wie der Farbquerfehler - daher die zweite Skala.
                                    Dim abfall = LensDataService.VignettingFactor(lens, rNorm * cornerScale)
                                    ' Sehr kleine Werte wuerden das Rauschen der Bildecke ins Unermessliche
                                    ' heben; drei Blendenstufen sind die Grenze des Sinnvollen.
                                    If abfall < 0.125 Then abfall = 0.125
                                    If wide Then
                                        ' Ohne Deckel: die Tonstufe in ProPhoto nimmt Werte ueber 1.
                                        ' Die Karten folgen unten je Kanal, ebenso ohne Deckel.
                                        vignetteGain = CSng(1.0 / abfall)
                                    ElseIf planeGains Is Nothing Then
                                        r = Math.Min(65535, CInt(r / abfall))
                                        g = Math.Min(65535, CInt(g / abfall))
                                        b = Math.Min(65535, CInt(b / abfall))
                                    Else
                                        r = Math.Min(65535, CInt(r * gainR / abfall))
                                        g = Math.Min(65535, CInt(g * gainG / abfall))
                                        b = Math.Min(65535, CInt(b * gainB / abfall))
                                    End If
                                End If
                            End If
                            ' Rosa Lichter entstehen auf BEIDEN Wegen. Mit Entklemmen holt LibRaw Rot
                            ' und Blau oberhalb des Weisspunkts, waehrend Gruen schon abgeschnitten
                            ' ist. Ohne Entklemmen (Lichtermodus Beschnitt) schneidet LibRaw jeden
                            ' Kamerakanal NACH dem Weissabgleich einzeln ab: Rot und Blau mit ihren
                            ' groesseren Faktoren erreichen die Grenze vor Gruen, ein heller, fast
                            ' neutraler Bereich kommt als 1,0 / 0,9 / 1,0 an, und die Farbmatrix
                            ' zieht im sRGB-Gruen Rot und Blau ab - aus dem kleinen Gruenmangel
                            ' wird deutliches Rosa, ganz ohne Sensorsaettigung (Leuchtstoffroehren
                            ' und Sonnenfleck einer RX100 II, Adobe zeigt beides weiss). Deshalb
                            ' laeuft die Korrektur immer. Gemessen an 60 Bestandsdateien ohne
                            ' Rettung: sichtbar mehr als 0,1 Prozent der Flaeche nur bei zweien,
                            ' beide rosa Lichter; echte Farben wie Petunien bleiben unberuehrt.
                            ' Auf dem Weg in ProPhoto laeuft sie erst nach der Kameramatrix (unten), wie
                            ' hier auf dem alten Weg: im Kameraraum zog die Matrix die Kanaele danach
                            ' wieder auseinander, und rosa Lichter blieben rosa.
                            If MagentaHighlightRecovery AndAlso magentaRecovery AndAlso Not wide Then RecoverMagentaHighlight(r, g, b)
                            ' DIESELBE Schwelle fuer alle drei Kanaele eines Pixels (wie in der
                            ' Punktoperationskette): kanalweise verschiedene Schwellen faerben neutrale
                            ' Flaechen ein. (v*255 + T) \ 65535 liegt fuer T < 65535 immer in 0..255,
                            ' CByte kann nicht ueberlaufen.
                            Dim rr As Integer, gg As Integer, bb As Integer
                            If wide Then
                                ' Kameraraum nach linearem sRGB, in Gleitkomma und unbegrenzt; dort die
                                ' Korrektur rosa Lichter, dann nach ProPhoto. Unter null wird auf null
                                ' gesetzt wie im DNG-SDK; ueber 1 bleibt, was es ist.
                                Dim fr = cameraR * vignetteGain, fg = cameraG * vignetteGain, fb = cameraB * vignetteGain
                                If pullOn Then
                                    ' Kanalzug der Fassung auf den Kamerawerten vor Vignettierung und
                                    ' Karten, wie auf den gesicherten Daten.
                                    Dim cr = cameraR, cg = cameraG, cb = cameraB
                                    VersionPullPixel(cr, cg, cb, pir, pig, pib, pullLuminance)
                                    fr = cr * vignetteGain : fg = cg * vignetteGain : fb = cb * vignetteGain
                                End If
                                If planeGains IsNot Nothing Then
                                    fr *= gainR : fg *= gainG : fb *= gainB
                                End If
                                Dim sr = If(tcaSrgb, tcaRed * vignetteGain, pm(0) * fr + pm(1) * fg + pm(2) * fb)
                                Dim sg = pm(3) * fr + pm(4) * fg + pm(5) * fb
                                Dim sb = If(tcaSrgb, tcaBlue * vignetteGain, pm(6) * fr + pm(7) * fg + pm(8) * fb)
                                If MagentaHighlightRecovery AndAlso magentaRecovery Then
                                    If magentaScale <> 1.0F Then
                                        sr *= magentaScale : sg *= magentaScale : sb *= magentaScale
                                        RecoverMagentaHighlightFloat(sr, sg, sb)
                                        sr /= magentaScale : sg /= magentaScale : sb /= magentaScale
                                    Else
                                        RecoverMagentaHighlightFloat(sr, sg, sb)
                                    End If
                                End If
                                Dim pr = Math.Max(0.0F, tp(0) * sr + tp(1) * sg + tp(2) * sb)
                                Dim pg = Math.Max(0.0F, tp(3) * sr + tp(4) * sg + tp(5) * sb)
                                Dim pb = Math.Max(0.0F, tp(6) * sr + tp(7) * sg + tp(8) * sb)
                                If profileTables IsNot Nothing Then ApplyProfileTables(pr, pg, pb, profileTables)
                                ' RGBTone: die Kurve auf dem hellsten und dem dunkelsten Kanal, der
                                ' mittlere zwischen beiden, im Verhaeltnis seiner Lage.
                                Dim hi = Math.Max(pr, Math.Max(pg, pb))
                                Dim lo = Math.Min(pr, Math.Min(pg, pb))
                                Dim th = ToneAt(tonF, beyond, hi)
                                Dim tl = ToneAt(tonF, beyond, lo)
                                Dim tlOwn = tl
                                If ShoulderChromaPercent <> 0 Then tl = SharedShoulderLow(beyond, hi, lo, tl)
                                Dim qr As Single, qg As Single, qb As Single
                                If hi - lo < 0.0000001F Then
                                    qr = th : qg = th : qb = th
                                Else
                                    Dim k = (th - tl) / (hi - lo)
                                    qr = tl + (pr - lo) * k
                                    qg = tl + (pg - lo) * k
                                    qb = tl + (pb - lo) * k
                                    If holdShoulderLuminance AndAlso tl <> tlOwn Then
                                        KeepShoulderLuminance(qr, qg, qb, pr, pg, pb, hi, lo, th, tlOwn)
                                    End If
                                    ' Fassung 1 der Farbe heller Flaechen: der Abstand der Kanaele von der
                                    ' Helligkeit waechst wie mit der gemeinsamen Schulter, die Helligkeit
                                    ' bleibt, und nur so weit, wie sRGB es fasst.
                                    If versionShoulder Then
                                        Dim tlJoint = VersionShoulderLow(beyond, hi, lo, tlOwn)
                                        If tlJoint <> tlOwn Then SpreadAroundLuminance(qr, qg, qb, th, tlOwn, tlJoint, sm)
                                    End If
                                End If
                                ' Erst jetzt nach sRGB, und erst hier wird begrenzt.
                                ' CInt rundet selbst; ein Zuschlag von 0,5 hobe die 1 auf 65536.
                                rr = CInt(Math.Max(0.0F, Math.Min(1.0F, sm(0) * qr + sm(1) * qg + sm(2) * qb)) * 65535.0F)
                                gg = CInt(Math.Max(0.0F, Math.Min(1.0F, sm(3) * qr + sm(4) * qg + sm(5) * qb)) * 65535.0F)
                                bb = CInt(Math.Max(0.0F, Math.Min(1.0F, sm(6) * qr + sm(7) * qg + sm(8) * qb)) * 65535.0F)
                            Else
                                Dim high = Math.Max(r, Math.Max(g, b))
                                Dim tief = Math.Min(r, Math.Min(g, b))
                                Dim tHoch = ton(high)
                                Dim tTief = ton(tief)
                                If high = tief Then
                                    rr = tHoch : gg = tHoch : bb = tHoch
                                Else
                                    Dim span = high - tief
                                    Dim delta = tHoch - tTief
                                    rr = tTief + CInt(CLng(delta) * (r - tief) \ span)
                                    gg = tTief + CInt(CLng(delta) * (g - tief) \ span)
                                    bb = tTief + CInt(CLng(delta) * (b - tief) \ span)
                                End If
                            End If
                            If shadowSaturation IsNot Nothing Then
                                ' Um die Helligkeit des Bildpunkts, linear: die Helligkeit bleibt,
                                ' nur der Abstand der Kanaele von ihr wird kleiner.
                                Dim yl = 0.2126F * rr + 0.7152F * gg + 0.0722F * bb
                                Dim f = shadowSaturation(Math.Min(shadowSteps, CInt(yl * shadowScale)))
                                rr = Math.Max(0, Math.Min(65535, CInt(yl + f * (rr - yl))))
                                gg = Math.Max(0, Math.Min(65535, CInt(yl + f * (gg - yl))))
                                bb = Math.Max(0, Math.Min(65535, CInt(yl + f * (bb - yl))))
                            End If
                            Dim t = thresholds(ditherRow Or (x And 7))
                            rowBuffer(d) = CByte((gamma(bb) * 255 + t) \ 65535)
                            rowBuffer(d + 1) = CByte((gamma(gg) * 255 + t) \ 65535)
                            rowBuffer(d + 2) = CByte((gamma(rr) * 255 + t) \ 65535)
                            rowBuffer(d + 3) = 255
                            If deepRow IsNot Nothing Then
                                deepRow(d) = ImageProcessor.ToDeepShort(gamma(rr))
                                deepRow(d + 1) = ImageProcessor.ToDeepShort(gamma(gg))
                                deepRow(d + 2) = ImageProcessor.ToDeepShort(gamma(bb))
                                deepRow(d + 3) = -1S
                            End If
                            d += 4
                        Next
                        onRow(y, rowBuffer)
                        If deepRow IsNot Nothing Then onDeepRow(y, deepRow)
                    Next
                    Return buffers
                End Function,
                Sub(buffers As BandBuffers)
                End Sub)
            If Not finished.IsCompleted Then Throw New OperationCanceledException()
            If fringeKey IsNot Nothing Then FringePlane.Put(fringeOwner, fringeKey, If(fringe, fringeFill))
        End Sub

        ''' <summary>MESSSCHALTER der Reglereichung, ab Werk an: die Korrektur rosa Lichter
        ''' (<see cref="RecoverMagentaHighlight"/>). Gesetzt per Reflexion (REGLER_MAGENTA=0).
        ''' Abgeschaltet werden die hellen Wolken der Eichbilder farbiger (Chroma der hellsten
        ''' Flaechen 2,9 auf 5,8), aber im falschen Farbton: rosa, wo das Referenzprogramm warm
        ''' zeigt, und auf 1,6 und 8,4 Prozent der Flaeche der beiden Bilder, fuer die die Korrektur
        ''' gebaut ist. Die Flaechen liegen ueber dem Weisspunkt des Sensors; eine Schwelle erst
        ''' kurz davor aenderte gemessen nichts.</summary>
        Friend Shared MagentaHighlightRecovery As Boolean = True

        ''' <summary>MESSSCHALTER, ab Werk AUS: die Korrektur rosa Lichter unabhaengig vom Kopfraum der
        ''' Lichterrekonstruktion. Mit eingeschalteter Rekonstruktion halbiert DecodeCore die Daten
        ''' (<see cref="ReconstructionHeadroom"/>); die Korrektur sieht in der Tonstufe in ProPhoto
        ''' Werte relativ zu 65535 der gespeicherten Daten und greift dann eine Blende spaeter. Das
        ''' machte die fleckige Grenze an WID_4447 (RAW_UND_FARBE.md, „Woher Kante und
        ''' Schleier kommen"). An hebt der Schalter die Werte fuer die Korrektur um den Kopfraum an,
        ''' wenn die Rekonstruktion an ist; ohne Rekonstruktion wirkt er nicht. Nur der Weg in ProPhoto
        ''' (WideToneStage). Gesetzt per Reflexion (Einzelbild, Reglereichung REGLER_SCHALTER).</summary>
        Friend Shared MagentaRecoveryIgnoresHeadroom As Boolean = False

        ''' <summary>MESSSCHALTER der Reglereichung, ab Werk AUS: die Daempfung der Tiefen nach der
        ''' Generation des Kameramodells (<see cref="ShadowSaturationForFile"/>). Die Kennlinie der
        ''' Generation 1 stammt aus 22 Bildern weniger, besonders satter Kameras; an 75 Bildern des
        ''' Bestands machte sie die Tiefen 15 bis 20 Prozent blasser als die Referenz (Farbabstand
        ''' 4,02 ohne, 5,30 mit). Gesetzt per Reflexion (REGLER_TIEFENSAETTIGUNG=1).</summary>
        Friend Shared ShadowSaturationEnabled As Boolean = False

        ''' <summary>MESSSCHALTER der Reglereichung, ab Werk an: die zwei Kameramatrizen, gemischt
        ''' nach dem Weissabgleich der Aufnahme (<see cref="CameraIlluminantMatrixTable"/>). Aus
        ''' entwickelt der Decode wie vorher mit LibRaws D65-Matrix. Gesetzt per Reflexion
        ''' (REGLER_ZWEI_MATRIZEN=0, FARBE_ZWEI_MATRIZEN=0). Teil des Schluessels des
        ''' 16-Bit-Zwischenspeichers (<see cref="ColorPathState"/>), weil die Matrix VOR dem Sichern
        ''' angewandt wird.</summary>
        Friend Shared IlluminantMatricesEnabled As Boolean = True

        Private Shared ReadOnly _shadowSaturationByPath As New Concurrent.ConcurrentDictionary(Of String, Single())(StringComparer.Ordinal)

        ''' <summary>Die Daempfung der Tiefen fuer DIESE Datei, oder Nothing. Nachgeschlagen wie die
        ''' Farbkalibrierung: LibRaws Name zuerst, die EXIF-Angaben als zweiter Anlauf. Je Datei
        ''' gemerkt, weil jeder Aufbau aus 16 Bit sie braucht und der Metadatenlauf das nicht soll.</summary>
        Friend Shared Function ShadowSaturationForFile(path As String) As Single()
            If Not ShadowSaturationEnabled OrElse String.IsNullOrEmpty(path) Then Return Nothing
            ' Die Kennlinie gehoert zu einer Kamerageneration; lineares Licht hat keine.
            If IsLinearLightSource(path) Then Return Nothing
            Return _shadowSaturationByPath.GetOrAdd(path,
                Function(p)
                    Try
                        Dim facts = ReadFileMetadata(p)
                        If facts IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(facts.NormalizedModel) Then
                            Return CameraBaselineTable.ShadowSaturationFor(facts.NormalizedMake, facts.NormalizedModel)
                        End If
                        Dim verzeichnisse = ExifService.ReadMetadataDirectories(p)
                        Dim ifd0 = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                        If ifd0 Is Nothing Then Return CameraBaselineTable.ShadowSaturationFor("", "")
                        Return CameraBaselineTable.ShadowSaturationFor(
                            ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                            ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel))
                    Catch
                        Return Nothing
                    End Try
                End Function)
        End Function

        ''' <summary>Ergaenzt fehlendes Gruen in teils ausgefressenen, hellen Lichtern.
        '''
        ''' Laeuft mit und ohne Entklemmung, siehe die Aufrufstelle. Die Staerke steigt weich ab der
        ''' halben linearen Aussteuerung; damit bleiben farbige Mitteltöne und nicht betroffene
        ''' helle Bildpunkte unveraendert. Der Zielwert liegt knapp unter dem kleineren der roten
        ''' und blauen Werte, damit nicht aus jedem warmen Licht reines Weiss wird.</summary>
        Private Shared Sub RecoverMagentaHighlight(ByRef r As Integer, ByRef g As Integer, ByRef b As Integer)
            Dim maximum = Math.Max(r, Math.Max(g, b))
            If maximum <= 32768 Then Return
            Dim magenta = Math.Min(r, b) - g
            If magenta <= 0 Then Return

            Dim t = Math.Min(1.0, (maximum - 32768) / 32767.0)
            Dim blend = t * t * (3.0 - 2.0 * t) ' smoothstep
            Dim target = Math.Min(r, b) * 0.8 + (r + b) * 0.1
            Dim correction = Math.Max(0.0, target - g) * blend
            g = Math.Min(65535, CInt(Math.Round(g + correction)))
        End Sub

        ''' <summary><see cref="RecoverMagentaHighlight"/> fuer die Tonstufe in Gleitkomma: dieselbe
        ''' Rechnung auf den auf 0..1 begrenzten Werten, wie sie der alte Weg in 16 Bit sah. Gruen wird
        ''' angehoben, und Rot und Blau gehen mit derselben Gewichtung auf den Anschlag zurueck, an dem
        ''' sie auf dem alten Weg standen: blieben sie ueber 1, hob die Tonstufe sie ueber das
        ''' angehobene Gruen, und das Licht blieb rosa (ausgefressene Haelfte der LX3-Pruefdatei, im
        ''' Mittel 44 statt 0,3 Tonwerte neben dem Anker). Wo die Korrektur nicht greift, bleibt alles
        ''' unbegrenzt.</summary>
        Private Shared Sub RecoverMagentaHighlightFloat(ByRef r As Single, ByRef g As Single, ByRef b As Single)
            Dim cr = Math.Max(0.0F, Math.Min(1.0F, r)), cg = Math.Max(0.0F, Math.Min(1.0F, g)), cb = Math.Max(0.0F, Math.Min(1.0F, b))
            Dim maximum = Math.Max(cr, Math.Max(cg, cb))
            If maximum <= 0.5F Then Return
            If Math.Min(cr, cb) - cg <= 0.0F Then Return
            Dim t = Math.Min(1.0F, (maximum - 0.5F) / 0.5F)
            Dim blend = t * t * (3.0F - 2.0F * t)
            Dim target = Math.Min(cr, cb) * 0.8F + (cr + cb) * 0.1F
            g += Math.Max(0.0F, target - cg) * blend
            r += (cr - r) * blend
            b += (cb - b) * blend
        End Sub

        ''' <summary>Einen Kanal bilinear an einer beliebigen Stelle abtasten. Die Raender werden
        ''' geklemmt statt gespiegelt - beim Farbquerfehler geht es um Bruchteile eines Pixels, da
        ''' ist Klemmen unsichtbar und billiger.</summary>
        Private Shared Function SampleBilinear(fetchRow As Func(Of Integer, Single()),
                                               width As Integer, height As Integer,
                                               sx As Double, sy As Double, channel As Integer) As Integer
            If sx < 0 Then sx = 0
            If sy < 0 Then sy = 0
            If sx > width - 1.001 Then sx = width - 1.001
            If sy > height - 1.001 Then sy = height - 1.001
            Dim x0 = CInt(Math.Floor(sx)), y0 = CInt(Math.Floor(sy))
            Dim fx = sx - x0, fy = sy - y0
            Dim x1 = Math.Min(x0 + 1, width - 1)
            Dim z0 = fetchRow(y0), z1 = fetchRow(y0 + 1)
            Dim o0 = x0 * 3 + channel, o1 = x1 * 3 + channel
            Dim top = z0(o0) * (1.0 - fx) + z0(o1) * fx
            Dim bottom = z1(o0) * (1.0 - fx) + z1(o1) * fx
            Dim v = top * (1.0 - fy) + bottom * fy
            Return CInt(Math.Min(Math.Max(v, 0.0), 65535.0))
        End Function

        ''' <summary>Wie <see cref="SampleBilinear"/> fuer alle drei Kanaele derselben Stelle: Lage,
        ''' Gewichte und die beiden Zeilen einmal, die Rechnung je Kanal Zeichen fuer Zeichen
        ''' dieselbe. Mit <paramref name="rounded"/> auf ganze Zahlen gerundet, dann die Ergebnisse der drei
        ''' einzelnen Aufrufe; ohne fuer Daten mit Rest (RawDecodeServiceOwnFloatDng.vb).</summary>
        Private Shared Sub SampleBilinearRgb(fetchRow As Func(Of Integer, Single()),
                                             width As Integer, height As Integer,
                                             sx As Double, sy As Double,
                                             rounded As Boolean,
                                             ByRef channel0 As Single, ByRef channel1 As Single, ByRef channel2 As Single)
            If sx < 0 Then sx = 0
            If sy < 0 Then sy = 0
            If sx > width - 1.001 Then sx = width - 1.001
            If sy > height - 1.001 Then sy = height - 1.001
            Dim x0 = CInt(Math.Floor(sx)), y0 = CInt(Math.Floor(sy))
            Dim fx = sx - x0, fy = sy - y0
            Dim x1 = Math.Min(x0 + 1, width - 1)
            Dim z0 = fetchRow(y0), z1 = fetchRow(y0 + 1)
            Dim o0 = x0 * 3, o1 = x1 * 3
            Dim top = z0(o0) * (1.0 - fx) + z0(o1) * fx
            Dim bottom = z1(o0) * (1.0 - fx) + z1(o1) * fx
            Dim v = top * (1.0 - fy) + bottom * fy
            v = Math.Min(Math.Max(v, 0.0), 65535.0)
            channel0 = CSng(If(rounded, CInt(v), v))
            top = z0(o0 + 1) * (1.0 - fx) + z0(o1 + 1) * fx
            bottom = z1(o0 + 1) * (1.0 - fx) + z1(o1 + 1) * fx
            v = top * (1.0 - fy) + bottom * fy
            v = Math.Min(Math.Max(v, 0.0), 65535.0)
            channel1 = CSng(If(rounded, CInt(v), v))
            top = z0(o0 + 2) * (1.0 - fx) + z0(o1 + 2) * fx
            bottom = z1(o0 + 2) * (1.0 - fx) + z1(o1 + 2) * fx
            v = top * (1.0 - fy) + bottom * fy
            v = Math.Min(Math.Max(v, 0.0), 65535.0)
            channel2 = CSng(If(rounded, CInt(v), v))
        End Sub

        ' Die frueher hier stehende SCHAETZUNG des Farbquerfehlers aus dem Bildinhalt ist
        ' entfernt. Sie fand auf echten Fotos nur ein Neuntel des Farbsaums, waehrend Messwerte
        ' aus der mitgelieferten Objektiv-Sammlung 30 bis 45 Prozent entfernen (gemessen, siehe
        ' RAW_UND_FARBE.md). Zwei Erklaerungsversuche fuer ihr Versagen sind
        ' widerlegt und stehen dort; wer sie wiederbeleben will, faengt nicht bei null an.


        ''' <summary>Stammt diese DNG von CHDK, der freien Zusatzfirmware fuer Canon-Kompaktkameras?
        ''' Erkannt am TIFF-Feld Software, das dort mit "CHDK" beginnt.
        '''
        ''' <para>GEMESSEN an acht Dateien aus sechs Kameras: alle tragen es, als "CHDK ver. 1.3.0"
        ''' oder in einem fremdsprachigen Bau als "CHDK_DE ver. 1.6.1". Keine der uebrigen DNGs des
        ''' Bestands traegt dort etwas mit CHDK. Das Feld schlaegt auch den Dateinamen: eine Datei
        ''' namens RAW_CANON_POWERSHOT_SX510HS.DNG heisst nicht nach CHDK und ist eine.</para></summary>
        Private Shared Function IsChdkDng(directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            If directories Is Nothing Then Return False
            For Each d In directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)()
                Dim software = d.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagSoftware)
                If Not String.IsNullOrEmpty(software) AndAlso
                   software.TrimStart().StartsWith("CHDK", StringComparison.OrdinalIgnoreCase) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Je DNG gemerkt, ob sie eine aus CHDK, eine Telefon-DNG, eine umgewandelte lineare
        ''' (RawDecodeServiceConvertedLinearDng.vb) oder die einer Schwarzweisskamera
        ''' (RawDecodeServiceMonochrome.vb, auch als PEF) ist, mit der
        ''' Aenderungszeit, unter der das galt. Gefragt wird bei jedem Decode und fuer jede Kachel einer
        ''' DNG; ein Metadatenlauf je Frage waere zu teuer, und alle Antworten kommen aus demselben.</summary>
        Private Shared ReadOnly _dngOriginByPath As New Concurrent.ConcurrentDictionary(Of String, (WriteTime As DateTime, IsChdk As Boolean, IsPhone As Boolean, Converted As ConvertedLinearDng, IsMonochrome As Boolean))(StringComparer.Ordinal)

        ''' <summary>Liest die Metadaten wie <see cref="IsFinishedRgb"/>, ohne den Rueckweg fuer leere
        ''' XMP-Eintraege, damit beide dieselbe Antwort geben; eine unlesbare Datei ist nichts
        ''' davon.</summary>
        Private Shared Function DngOriginOf(path As String) As (IsChdk As Boolean, IsPhone As Boolean, Converted As ConvertedLinearDng, IsMonochrome As Boolean)
            If String.IsNullOrEmpty(path) Then Return (False, False, Nothing, False)
            Dim isDng = path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase)
            If Not isDng AndAlso Not path.EndsWith(".pef", StringComparison.OrdinalIgnoreCase) Then Return (False, False, Nothing, False)
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return (False, False, Nothing, False)
            End Try
            Dim known As (WriteTime As DateTime, IsChdk As Boolean, IsPhone As Boolean, Converted As ConvertedLinearDng, IsMonochrome As Boolean) = Nothing
            If _dngOriginByPath.TryGetValue(path, known) AndAlso known.WriteTime = writeTime Then Return (known.IsChdk, known.IsPhone, known.Converted, known.IsMonochrome)
            Dim chdk = False
            Dim phone = False
            Dim converted As ConvertedLinearDng = Nothing
            Dim monochrome = False
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)
                chdk = isDng AndAlso IsChdkDng(directories)
                phone = isDng AndAlso Not chdk AndAlso IsPhoneDng(path, directories)
                If isDng AndAlso Not chdk AndAlso Not phone Then converted = ReadConvertedLinearDng(path, directories)
                If Not chdk AndAlso Not phone AndAlso converted Is Nothing Then monochrome = IsMonochromeRaw(path, directories)
            Catch
                chdk = False
                phone = False
                converted = Nothing
                monochrome = False
            End Try
            _dngOriginByPath(path) = (writeTime, chdk, phone, converted, monochrome)
            Return (chdk, phone, converted, monochrome)
        End Function

        ''' <summary>Ist diese Datei eine DNG aus CHDK (<see cref="IsChdkDng"/>)? Dann zaehlt die Fassung
        ''' ihrer Entwicklung (ImageAdjustments.ChdkDevelopmentVersion), siehe
        ''' <see cref="HasDevelopmentVersion"/>.</summary>
        Public Shared Function IsChdkDngFile(path As String) As Boolean
            Return DngOriginOf(path).IsChdk
        End Function

        ''' <summary>DNG-Feld ProfileGainTableMap (DNG 1.6): die oertliche Helligkeitskarte, mit der ein
        ''' Telefon seine Aufnahme aufhellt.</summary>
        Private Const ProfileGainTableMapTag As Integer = 52525

        ''' <summary>DNG-Feld ProfileGainTableMap2 (DNG 1.7), die neuere Fassung der Karte.</summary>
        Private Const ProfileGainTableMap2Tag As Integer = 52544

        ''' <summary>Sind das Sensorwerte aus der Kamera-App eines Samsung-Telefons: lineares Kameralicht
        ''' ohne Helligkeitskarte? Erkannt am Hersteller UND an drei Kanaelen mit 12 Bit und dem Weiss
        ''' 4095 im Vollbild. So stehen Werte da, wie der Sensor sie liefert; ein tonwertkorrigiertes
        ''' oder von einem Umwandler geschriebenes LinearRaw hat 8 oder 16 Bit, Expert RAW 14 oder 16. Im
        ''' Bestand trifft es genau die vier Dateien dieser Art (Diagnostics/LineareDng).</summary>
        Private Shared Function IsSamsungSensorDng(directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            Dim ifd0 = directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
            Dim make = If(ifd0?.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake), "").Trim()
            If Not String.Equals(make, "samsung", StringComparison.OrdinalIgnoreCase) Then Return False
            Dim raw = LinearRawDirectory(directories)
            If raw Is Nothing Then Return False
            Dim bits = DngNumbers(raw.GetObject(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagBitsPerSample))
            Dim white = DngNumbers(raw.GetObject(DngWhiteLevelTag))
            Return bits IsNot Nothing AndAlso bits.Length = 3 AndAlso bits.All(Function(v) v = 12.0) AndAlso
                   white IsNot Nothing AndAlso white.Length = 3 AndAlso white.All(Function(v) v = 4095.0)
        End Function

        ''' <summary>Hat ein Telefon diese DNG geschrieben, als lineares, schon demosaikiertes
        ''' Kameralicht (Samsung, Apple ProRAW)? Erkannt am Vollbild LinearRaw UND der
        ''' Helligkeitskarte des Telefons (ProfileGainTableMap), ohne Karte an den Sensorwerten
        ''' (<see cref="IsSamsungSensorDng"/>). Die Karte ist das Merkmal, das solche
        ''' Dateien von einem LinearRaw trennt, das schon ein tonwertkorrigiertes Bild ist
        ''' (<see cref="IsFinishedRgb"/>); gerechnet wird sie nicht, auch das Referenzprogramm wendet
        ''' sie nicht an.
        '''
        ''' <para>NICHT DABEI: eine aus einer anderen DNG umgewandelte Datei (OriginalRawFileName), sie
        ''' sagt ihre Grundbelichtung nicht selbst (<see cref="BaselineExposureStops"/>) und kaeme zwei
        ''' bis drei Stufen zu dunkel heraus, und eine mit Rohdaten in JPEG XL, die schon laenger durch
        ''' die Basisstufe laeuft. Fuer beides fehlt eine Datei zum Messen.</para></summary>
        Private Shared Function IsPhoneDng(path As String, directories As IEnumerable(Of MetadataExtractor.Directory)) As Boolean
            If directories Is Nothing Then Return False
            If MainImageInterpretation(directories) <> LinearRawInterpretation Then Return False
            If Not directories.OfType(Of MetadataExtractor.Formats.Exif.ExifDirectoryBase)().
                   Any(Function(d) d.ContainsTag(ProfileGainTableMapTag) OrElse d.ContainsTag(ProfileGainTableMap2Tag)) AndAlso
               Not IsSamsungSensorDng(directories) Then Return False
            If directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().
                   Any(Function(d) d.ContainsTag(OriginalRawFileNameTag)) Then Return False
            Return Not DngJxlRawService.HasJxlRawData(path)
        End Function

        ''' <summary>Ist diese Datei eine Telefon-DNG (<see cref="IsPhoneDng"/>)?</summary>
        Public Shared Function IsPhoneDngFile(path As String) As Boolean
            Return DngOriginOf(path).IsPhone
        End Function

        ''' <summary>Steht bei dieser Datei die Fassung ihrer Entwicklung im Rezept
        ''' (ImageAdjustments.ChdkDevelopmentVersion)? Bei einer CHDK-DNG und bei einer Telefon-DNG: beide
        ''' liefen frueher an der Basisstufe vorbei und laufen heute hindurch. Und bei einer verkleinerten
        ''' Canon-RAW (sRAW, mRAW) eines bekannten Modells: sie entwickelt seit der Fassung 1 mit ihrem
        ''' eigenen Weisspunkt (RawDecodeServiceCanonSmallRaw.vb). Ebenso bei einer umgewandelten linearen
        ''' DNG (RawDecodeServiceConvertedLinearDng.vb), die vorher als fertiges Bild galt, und bei der RAW
        ''' einer Schwarzweisskamera (RawDecodeServiceMonochrome.vb). Bei jeder anderen
        ''' Datei ist die Zahl ohne Bedeutung.</summary>
        Public Shared Function HasDevelopmentVersion(path As String) As Boolean
            Dim origin = DngOriginOf(path)
            Return origin.IsChdk OrElse origin.IsPhone OrElse origin.Converted IsNot Nothing OrElse origin.IsMonochrome OrElse IsCanonSmallRawWithLevels(path)
        End Function

        ''' <summary>Entwickelt diese Datei in dieser Fassung (ImageAdjustments.ChdkDevelopmentVersion 0)
        ''' auf dem alten Weg: eine Telefon-DNG oder umgewandelte lineare DNG an der Basisstufe vorbei, eine verkleinerte
        ''' Canon-RAW mit LibRaws Hoechstwert? Fuer jede andere Datei False, auch fuer eine CHDK-DNG:
        ''' dort aendert die Fassung nichts, und ein Schluessel, der sie truege, verfehlte grundlos.</summary>
        Friend Shared Function ChdkOnLegacyPath(path As String, chdkVersion As Integer) As Boolean
            Return chdkVersion < ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso HasDevelopmentVersion(path) AndAlso
                   Not IsChdkDngFile(path)
        End Function

        ''' <summary>Die Fassung der CHDK-Entwicklung, die eine Wahl traegt; ohne Wahl die aktuelle,
        ''' denn ohne Wahl entwickelt, wer kein Rezept hat.</summary>
        Friend Shared Function ChdkVersionOf(choice As LensDataService.Wahl) As Integer
            Return If(choice Is Nothing, ImageAdjustments.CurrentChdkDevelopmentVersion, choice.ChdkDevelopmentVersion)
        End Function

        ''' <summary>Laeuft diese Datei durch die RAW-Stufe, also durch Rampe, Schulter und
        ''' ACR3-Kurve? Nur dann kommen Belichtung und Knie dort an. Eine DNG-Huelle um ein fertiges
        ''' Bild (<see cref="IsFinishedRgb"/>) und eine LibRaw ohne lineare Ausgabe liefern 8 Bit,
        ''' die nur umgepackt werden; dort muss die Kette die Belichtung rechnen. Ohne Rezept gefragt,
        ''' also fuer eine CHDK-DNG in der aktuellen Fassung (<see cref="DevelopsThroughRawStageFor"/>).</summary>
        Friend Shared Function DevelopsThroughRawStage(path As String) As Boolean
            Return DevelopsThroughRawStageFor(path, Nothing)
        End Function

        ''' <summary>Dasselbe fuer einen Decode mit dieser Wahl: sie traegt die Fassung der
        ''' CHDK-Entwicklung aus dem Rezept (ImageAdjustments.ChdkDevelopmentVersion). Eigener Name
        ''' statt einer zweiten Fassung: Pruefstand und Messwerkzeuge holen
        ''' <see cref="DevelopsThroughRawStage"/> per Reflexion ueber den Namen.</summary>
        Friend Shared Function DevelopsThroughRawStageFor(path As String, choice As LensDataService.Wahl) As Boolean
            ' Lineares Licht geht durch die Stufe, ohne LibRaw, sobald sein Leser da ist
            ' (RawDecodeServiceLinear.vb).
            If IsLinearLightSource(path) Then Return LinearLightReaderAvailable(path)
            Return IsAvailable AndAlso _setNoAutoBright IsNot Nothing AndAlso _setGamma IsNot Nothing AndAlso
                   Not IsFinishedRgb(path, ChdkVersionOf(choice))
        End Function

        ''' <summary>Ist diese DNG-Datei nur eine Huelle um ein bereits fertig gerendertes
        ''' RGB-Bild? Dann bleibt es bei LibRaws eigener Gammaausgabe, weil unsere Basisstufe
        ''' sonst eine ZWEITE Tonkurve darueberlegte.
        '''
        ''' <para>GEFRAGT WIRD NUR DAS VOLLBILD, und das ist der Kern. Bis zum 21.09.2026 lief die
        ''' Pruefung ueber ALLE Verzeichnisse und meldete "fertig gerendert", sobald irgendwo eine
        ''' 2 stand. Im normalen DNG-Aufbau steht sie aber in IFD0, und das ist die eingebettete
        ''' VORSCHAU; die Sensordaten liegen in einem SubIFD. Damit galt praktisch JEDE DNG-Datei
        ''' als RGB-Huelle: der Decode fiel auf 8 Bit zurueck, und die ganze Basisstufe mit
        ''' Belichtungsrampe und ACR3-Kurve lief fuer sie gar nicht. Nachgelesen an den beiden
        ''' Pruefdateien - Leica M8: 2 (Vorschau) und 32803 (Sensormuster); die zweite: 2
        ''' (Vorschau) und 34892 (LinearRaw). Beide sind echte RAW-Dateien.</para>
        '''
        ''' <para>DAS VOLLBILD ist das Verzeichnis mit <c>NewSubFileType = 0</c>. Gibt es mehrere,
        ''' gilt das groesste; gibt es gar keines (aeltere Dateien lassen das Feld weg), gilt
        ''' ersatzweise das groesste ueberhaupt. Ohne jede lesbare Angabe bleibt es beim normalen
        ''' RAW-Weg, also beim bisherigen Verhalten - nie geraten.</para>
        '''
        ''' <para>NUR EIN SENSORMUSTER (32803) GILT SICHER ALS ROH. LinearRaw (34892) ist
        ''' zweideutig: die Daten sind schon demosaikiert, und ob sie ausserdem tonwertkorrigiert
        ''' sind, sagt das Feld nicht. Gemessen an `boyechik_paris_1.dng` sind sie es - durch
        ''' unsere Basisstufe geschickt wird die Datei 44 Stufen heller als die eingebettete
        ''' Wiedergabe und 15 Prozent des Bildes fressen aus. Solche Dateien behalten deshalb
        ''' LibRaws eigene Gammaausgabe, genau wie bisher. Das ist eine bewusste Vorsicht und
        ''' keine Erkenntnis: ein echtes lineares DNG waere damit ebenfalls zu flau entwickelt,
        ''' und um die beiden zu trennen fehlt eine Datei, an der man es zeigen koennte.</para>
        '''
        ''' <para><paramref name="chdkVersion"/>: die Fassung der Entwicklung einer Telefon-DNG
        ''' (ImageAdjustments.ChdkDevelopmentVersion, <see cref="IsPhoneDng"/>). Nur in der Fassung 0
        ''' gilt sie als fertiges Bild; fuer jede andere Datei ist die Zahl ohne Bedeutung.</para></summary>
        Private Shared Function IsFinishedRgb(path As String, chdkVersion As Integer) As Boolean
            Try
                ' DIESE ZEILE TRAEGT DIE RICHTIGKEIT, sie ist keine Abkuerzung zum Zeitsparen.
                '
                ' Die Frage unten ist NUR fuer DNG sinnvoll. Gemessen ueber den Bestand melden 60
                ' von 60 Canon CR2 als Vollbild "RGB (2)" - in einer CR2 liegt in IFD0 eine
                ' grosse RGB-Vorschau, und die Sensordaten stehen in einem Verzeichnis, das
                ' MetadataExtractor hier gar nicht als solches anbietet. Ohne diese Zeile gaelte
                ' also JEDE Canon-Datei als fertiges Bild und liefe an der Basisstufe vorbei.
                ' Dasselbe bei Olympus ORF (Graustufen 1), Sony SRF, Kodak KDC und Leaf MOS.
                ' Nur bei DNG steht im Vollbild verlaesslich, was es ist.
                If Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return False
                ' OHNE den Rueckweg fuer leere XMP-Eintraege: eine solche Datei warf hier bisher, galt
                ' damit als roh und lief durch die Basisstufe. So ist sie veroeffentlicht und so soll
                ' sie aussehen. Die Leica M Monochrom (Typ 246) traegt ein LinearRaw-Vollbild mit
                ' einem Kanal und galt so als RAW; ueber den Rueckweg gelesen waere sie ein fertiges
                ' Bild wie die Pentax K-3 III Monochrome, mit LibRaws Gammaausgabe und dem Bildmodell
                ' statt TreeNet. Ohne Bearbeitung laufen beide durch die Basisstufe
                ' (RawDecodeServiceMonochrome.vb); an gespeicherten Bearbeitungen der Leica haengt es noch.
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)

                ' EINE CHDK-DNG IST EIN SENSORMUSTER WIE JEDE ANDERE KAMERA-DNG: die Pegel, die die
                ' Zusatzfirmware schreibt, sind richtig, zu hell wurde sie nur mit der festen
                ' Grundbelichtung. Den Ausgleich traegt der Versatz (ChdkBaseExposureShiftEv).
                Dim decisive = MainImageInterpretation(directories)
                If decisive < 0 Then Return False
                ' Sensormuster heisst roh; alles andere behaelt LibRaws Gammaausgabe.
                If decisive = ColorFilterArrayInterpretation Then Return False

                ' AUSNAHME FUER DIE EIGENEN LINEAREN DNGs (LinearDngWriterService): lineares Kamera-RGB
                ' mit Matrix und Aufnahmeweiss, erkannt am eigenen Herkunftsfeld, das fremde Dateien nicht
                ' tragen. Bis zu diesem Schreiber gab es keine solche Datei, ein bestehendes Aussehen
                ' aendert sich also nicht.
                If decisive = LinearRawInterpretation AndAlso LinearDngWriterService.IsOwnLinearDng(directories) Then
                    DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                        $"{IO.Path.GetFileName(path)}: eigene lineare DNG, laeuft durch die Basisstufe")
                    Return False
                End If

                ' AUSNAHME FUER TELEFON-DNGS: LinearRaw mit der Helligkeitskarte des Telefons ist
                ' lineares Kameralicht und kein fertiges Bild. An der Gammaausgabe kamen die sechs
                ' Samsung-DNGs des Bestands im Mittel 2,0 EV unter dem Referenzprogramm heraus, die vom
                ' iPhone 1,2 EV; durch die Basisstufe ohne feste Grundbelichtung
                ' (BaseExposureForDevelopment) treffen alle sieben es auf 0,05 EV
                ' (Diagnostics/Telefonkarte). Eine gespeicherte Bearbeitung von vorher (Fassung 0)
                ' behaelt den alten Weg.
                If chdkVersion >= ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso IsPhoneDng(path, directories) Then
                    DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                        $"{IO.Path.GetFileName(path)}: Telefon-DNG in Fassung {chdkVersion}, laeuft durch die Basisstufe")
                    Return False
                End If

                ' AUSNAHME FUER UMGEWANDELTE LINEARE DNGs (sRAW, mRAW, Pixel Shift, X3F): lineares
                ' Kameralicht, siehe RawDecodeServiceConvertedLinearDng.vb. Eine gespeicherte Bearbeitung
                ' von vorher (Fassung 0) behaelt den alten Weg.
                If ConvertedLinearFor(path, chdkVersion) IsNot Nothing Then
                    DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                        $"{IO.Path.GetFileName(path)}: umgewandelte lineare DNG in Fassung {chdkVersion}, laeuft durch die Basisstufe")
                    Return False
                End If

                ' AUSNAHME FUER SCHWARZWEISSKAMERAS: ein Kanal heisst, dass nichts demosaikiert wurde. Siehe
                ' RawDecodeServiceMonochrome.vb; eine gespeicherte Bearbeitung von vorher (Fassung 0) behaelt
                ' den alten Weg.
                If IsMonochromeInVersion(path, chdkVersion) Then
                    DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                        $"{IO.Path.GetFileName(path)}: Schwarzweisskamera in Fassung {chdkVersion}, laeuft durch die Basisstufe")
                    Return False
                End If

                ' AUSNAHME FUER JPEG-XL-ROHDATEN (DNG 1.7, Kompression 52546). Sie sind sicher
                ' lineares Kameralicht und kein vorab abgestimmtes Bild: der verlustbehaftete Export
                ' des Referenzprogramms traegt dafuer eigens ein MapPolynomial, das die Kurve vor der
                ' Kompression zuruecknimmt (DngJxlRawService), und das Telefon schreibt sie mit
                ' linearer Kennlinie. Entwickelt wurden solche Dateien bis 2026-11-09 gar nicht, ein
                ' bestehender Look aendert sich also nicht. An der Gammaausgabe kamen sie gemessen
                ' 0,6 bis 0,8 Stufen (im sRGB-Wert) dunkler heraus als die eingebettete Vorschau.
                If DngJxlRawService.HasJxlRawData(path) Then
                    DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                        $"{IO.Path.GetFileName(path)}: LinearRaw mit JPEG XL, laeuft als lineare Rohdaten durch die Basisstufe")
                    Return False
                End If

                ' PROTOKOLLIERT, weil es eine VORSICHT ist und keine Erkenntnis. LinearRaw (34892)
                ' kann ein bereits tonwertkorrigiertes Bild sein - gemessen ist genau das der Fall
                ' gewesen - oder ein echtes lineares DNG, das hier zu flau herauskommt. Wer eine
                ' DNG-Datei flau findet, soll im Protokoll sehen, WARUM sie an der Basisstufe
                ' vorbeigelaufen ist, statt danach zu suchen.
                DiagnosticLogService.LogAlways("RawDecodeService.IsFinishedRgb",
                    $"{IO.Path.GetFileName(path)}: Vollbild traegt PhotometricInterpretation " &
                    decisive.ToString(Globalization.CultureInfo.InvariantCulture) &
                    ", gilt als fertiges RGB - die Basisstufe laeuft dafuer nicht")
                Return True
            Catch
                Return False
            End Try
        End Function

        ''' <summary>PhotometricInterpretation eines Sensormusters (CFA) im DNG-Standard.</summary>
        Private Const ColorFilterArrayInterpretation As Integer = 32803

        ''' <summary>PhotometricInterpretation LinearRaw: demosaikierte, lineare Daten (DNG).</summary>
        Private Const LinearRawInterpretation As Integer = 34892

        ''' <summary>PhotometricInterpretation des Vollbilds einer DNG: das groesste Verzeichnis mit
        ''' NewSubFileType 0, ersatzweise das groesste ueberhaupt; -1, wenn keines es angibt.</summary>
        Private Shared Function MainImageInterpretation(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer
            Dim mainArea As Long = -1
            Dim mainInterpretation = -1
            Dim largestArea As Long = -1
            Dim largestInterpretation = -1

            For Each d In directories.OfType(Of MetadataExtractor.Formats.Exif.ExifDirectoryBase)()
                ' Ausgeschrieben, weil MetadataExtractor das als Erweiterungsmethode anbietet
                ' und diese Datei den Namensraum nicht importiert.
                Dim interpretation As Integer
                If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(
                       d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagPhotometricInterpretation,
                       interpretation) Then Continue For

                Dim width, height As Integer
                Dim area As Long = 0
                If MetadataExtractor.DirectoryExtensions.TryGetInt32(
                       d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagImageWidth, width) AndAlso
                   MetadataExtractor.DirectoryExtensions.TryGetInt32(
                       d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagImageHeight, height) Then
                    area = CLng(width) * height
                End If

                Dim subfileType As Integer
                If MetadataExtractor.DirectoryExtensions.TryGetInt32(
                       d, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagNewSubfileType, subfileType) AndAlso
                   subfileType = 0 AndAlso area > mainArea Then
                    mainArea = area
                    mainInterpretation = interpretation
                End If

                If area > largestArea Then
                    largestArea = area
                    largestInterpretation = interpretation
                End If
            Next

            Return If(mainInterpretation >= 0, mainInterpretation, largestInterpretation)
        End Function

        Private Shared ReadOnly _rampBlackShareByPath As New Concurrent.ConcurrentDictionary(Of String, Double)(StringComparer.Ordinal)

        ''' <summary>Der Schwarzabzug der Rampe als Anteil ihres Weisspunkts, bei Reglerbelichtung 0:
        ''' <c>BlackSubtraction * 2^Grundbelichtung</c>. Unabhaengig von der Normierung der
        ''' Lichterrettung, die Abzug und Weisspunkt gleich teilt. Die Kette braucht ihn, um dem
        ''' Neuaufbau mit positiver Belichtung vorzugreifen, bei der der Abzug mit dem Weisspunkt
        ''' schrumpft (<see cref="ToneRampFor"/>); ohne ihn lag der Vorgriff in den Tiefen sichtbar
        ''' zu dunkel, und das Bild sprang beim Neuaufbau. Je Datei gemerkt, weil die Grundbelichtung
        ''' die Metadaten liest; der Schluessel traegt die Einstellung zur Kameratabelle mit, denn sie
        ''' entscheidet, welche Grundbelichtung der Decode nimmt (<see cref="BaseExposureForFile"/>).
        ''' Ohne sie rechnete die Vorschau nach dem Umschalten mit dem alten Abzug. Ohne Rezept gefragt
        ''' (<see cref="RampBlackShareForDevelopment"/>); Pruefstand und Messwerkzeuge holen diese
        ''' Funktion per Reflexion ueber den Namen.</summary>
        Friend Shared Function RampBlackShareForFile(path As String) As Double
            Return RampBlackShareForDevelopment(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
        End Function

        ''' <summary>Dasselbe fuer ein Rezept in der Fassung <paramref name="chdkVersion"/>
        ''' (ImageAdjustments.ChdkDevelopmentVersion): bei einer verkleinerten Canon-RAW haengt die
        ''' Grundbelichtung daran.</summary>
        Friend Shared Function RampBlackShareForDevelopment(path As String, chdkVersion As Integer) As Double
            If String.IsNullOrEmpty(path) Then Return BlackSubtraction * 2.0 ^ BaseExposureEv
            ' Die Fassung der Entwicklung nur, wo sie die Grundbelichtung aendert (ChdkOnLegacyPath).
            Dim key = If(AppSettingsService.Load().UseCameraBaselineTable, "T|", "F|") & If(ChdkOnLegacyPath(path, chdkVersion), "0|", "") & path
            Return _rampBlackShareByPath.GetOrAdd(key, Function(k) BlackSubtraction * 2.0 ^ BaseExposureForDevelopment(path, chdkVersion))
        End Function

        ''' <summary>Die Grundbelichtung fuer DIESE Datei. Ohne die Einstellung bleibt es beim
        ''' festen Wert; mit ihr entscheidet das Kameramodell aus den EXIF-Daten. Eine Kamera ohne
        ''' Eintrag bekommt den Rueckfall der Tabelle (<see cref="CameraBaselineTable.FallbackBaseExposureFor"/>,
        ''' der Median ihrer Marke), ausser sie schreibt selbst DNG: dort sagt die Datei mit ihrer
        ''' eigenen Grundbelichtung, wie hell sie gemeint ist, und die Tabelle rechnet solche Kameras
        ''' bewusst nicht ein. Eine unlesbare Datei fuehrt IMMER auf den festen Wert zurueck.
        ''' Ohne Rezept gefragt, also fuer eine CHDK-DNG in der aktuellen Fassung
        ''' (<see cref="BaseExposureForDevelopment"/>); Pruefstand und Messwerkzeuge holen diese
        ''' Funktion per Reflexion ueber den Namen.</summary>
        Private Shared Function BaseExposureForFile(path As String) As Double
            Return BaseExposureForDevelopment(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
        End Function

        ''' <summary>Der Versatz der Grundbelichtung fuer CHDK-DNGs, in Stufen
        ''' relativ zum Anker der Kameratabelle wie deren Eintraege (abgezogen von
        ''' <see cref="BaseExposureEv"/>, siehe CameraBaselineTable.BaseExposureFor).
        '''
        ''' <para>GEMESSEN am 2026-11-30 gegen das Referenzprogramm (Diagnostics/Grundbelichtung/
        ''' chdk_gegenprobe.sh): an allen elf CHDK-DNGs des Bestands mit Vorschau des
        ''' Referenzprogramms, acht Modelle von CHDK 0.9.7 bis 1.6.1, braucht die Basisstufe mit dem
        ''' BaselineExposure der Datei einen Versatz von 0,53 bis 0,62 (Median je Modell 0,57, Mittel
        ''' ueber die Dateien 0,58, mit der Datei aus Issue 173 0,57). Ein Wert fuer CHDK und nicht je
        ''' Modell: das Referenzprogramm nimmt fuer jede CHDK-DNG das BaselineExposure der Datei statt
        ''' seines Modellwerts, und der Tabelleneintrag der G1 X (aus CR2 gemessen) laege fuer ihre
        ''' CHDK-DNG 0,53 EV daneben. Er steht deshalb VOR den Eintraegen der Tabelle.</para>
        '''
        ''' <para>Ein Wert der Fassung 1 und deshalb eine Konstante; eine Messung setzt per Reflexion
        ''' nur ausdruecklich <see cref="ChdkBaseExposureShiftOverride"/> (MESSSCHALTER, ab Werk NaN).</para></summary>
        Private Const ChdkBaseExposureShiftValue As Double = 0.57
        Friend Shared ChdkBaseExposureShiftOverride As Double = Double.NaN
        Friend Shared ReadOnly Property ChdkBaseExposureShiftEv As Double
            Get
                Return If(Double.IsNaN(ChdkBaseExposureShiftOverride), ChdkBaseExposureShiftValue, ChdkBaseExposureShiftOverride)
            End Get
        End Property

        ''' <summary>Die Grundbelichtung einer Telefon-DNG in der Fassung 1 (<see cref="IsPhoneDng"/>),
        ''' gemessen am 2026-12-13 gegen das Referenzprogramm (Diagnostics/Telefonkarte).</summary>
        Private Const PhoneDngBaseExposureEv As Double = 0.0

        ''' <summary>Die Grundbelichtung fuer diese Datei, entwickelt in der Fassung
        ''' <paramref name="chdkVersion"/> (ImageAdjustments.ChdkDevelopmentVersion). Bei einer
        ''' verkleinerten Canon-RAW kommt in der Fassung 1 dazu, was LibRaws Hoechstwert an ihrem
        ''' Weisspunkt verfehlt (<see cref="CanonSmallRawLevelEv"/>), unabhaengig von der Einstellung zur
        ''' Kameratabelle: das behebt einen Pegel und gleicht keine Kamera an.</summary>
        Private Shared Function BaseExposureForDevelopment(path As String, chdkVersion As Integer) As Double
            Return CameraBaseExposureForDevelopment(path, chdkVersion) + SourceLevelEvFor(path, chdkVersion)
        End Function

        ''' <summary>Der Pegelabgleich einer Datei in Stufen: bei einer verkleinerten Canon-RAW aus ihrem
        ''' Weisspunkt (ab der Fassung 1), ebenso bei der aus ihr umgewandelten DNG, bei einer eigenen linearen DNG der ihrer Bezugsaufnahme aus dem
        ''' Herkunftsfeld. An der Fassung haengt er bei der DNG nicht: eine ohne die Angabe hat
        ''' keinen und entwickelt mit 0, wie sie immer entwickelt hat.</summary>
        Private Shared Function SourceLevelEvFor(path As String, chdkVersion As Integer) As Double
            Dim own = OwnLinearDngInfoOf(path)
            If own.IsOwn Then Return own.SourceLevelEv
            Dim converted = ConvertedLinearFor(path, chdkVersion)
            If converted IsNot Nothing Then Return converted.LevelEv
            Return If(chdkVersion >= ImageAdjustments.CurrentChdkDevelopmentVersion, CanonSmallRawLevelEv(path), 0.0)
        End Function

        ''' <summary>Der Anteil von <see cref="BaseExposureForDevelopment"/>, der an der Kamera haengt.
        ''' Mit <paramref name="assumeTable"/> gerechnet, als waere die Kameratabelle eingeschaltet,
        ''' gleich wie die Einstellung steht: fuer das Herkunftsfeld einer linearen DNG, das unabhaengig
        ''' von der Einstellung beim Schreiben stimmen muss.</summary>
        Private Shared Function CameraBaseExposureForDevelopment(path As String, chdkVersion As Integer,
                                                                 Optional assumeTable As Boolean = False) As Double
            ' Lineares Licht: keine Grundbelichtung, weder die feste noch eine je Kamera (siehe
            ' LinearBaseExposureEv).
            If IsLinearLightSource(path) Then Return LinearBaseExposureEv
            ' Eine eigene lineare DNG: die Grundbelichtung ihrer Bezugsaufnahme, wie diese sie aus der
            ' Kameratabelle bekam. Ueber Marke und Modell allein bekaeme sie bei einer Kamera ohne
            ' Eintrag den Wert einer Kamera-DNG, gemessen an einer 500D 0,26 EV daneben.
            Dim own = OwnLinearDngInfoOf(path)
            If own.HasCameraBaseOffset Then
                Return If(assumeTable OrElse AppSettingsService.Load().UseCameraBaselineTable, BaseExposureEv + own.CameraBaseOffset, BaseExposureEv)
            End If
            ' Telefon-DNG in der Fassung 1: auch keine. Wie hell sie gemeint ist, steht ganz in ihrem
            ' BaselineExposure, und das liegt im Regler; mit der festen Grundbelichtung dazu lagen die
            ' sieben Dateien des Bestands 0,4 bis 0,6 EV ueber dem Referenzprogramm. Haengt nicht an der
            ' Einstellung zur Kameratabelle: der Wert kommt aus der Datei, nicht vom Kameramodell.
            If chdkVersion >= ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso IsPhoneDngFile(path) Then
                Return PhoneDngBaseExposureEv
            End If
            Try
                If Not assumeTable AndAlso Not AppSettingsService.Load().UseCameraBaselineTable Then Return BaseExposureEv
                ' CHDK: ein Wert fuer alle Modelle, vor der Tabelle (siehe
                ' ChdkBaseExposureShiftEv). Ohne Tabelle bleibt es wie bei jeder Kamera beim festen
                ' Wert; der Schalter gilt der ganzen Grundbelichtung.
                If IsChdkDngFile(path) Then
                    Return BaseExposureEv - ChdkBaseExposureShiftEv
                End If
                ' ZUERST LIBRAWS NAMEN: die Tabelle ist nach ihnen geschluesselt, und nur sie reichen
                ' an alle Formate heran. Bei Canon CRW, Minolta MRW, Panasonic RAW und Leaf findet der
                ' Metadatenleser Marke und Modell gar nicht (36 Modelle im Pruefbestand); die Tabelle
                ' griffe dort nie. Die EXIF-Angaben bleiben der zweite Anlauf fuer aeltere Eintraege.
                ' Erst wenn KEINER der beiden Namen einen Eintrag hat, gilt der Rueckfall; die Kameras
                ' mit Eintrag rechnen damit genau wie vorher.
                Dim hasEntry = False
                Dim fallbackMaker As String = Nothing
                Dim facts = ReadFileMetadata(path)
                If facts IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(facts.NormalizedModel) Then
                    If CameraBaselineTable.HasBaseExposureEntry(facts.NormalizedMake, facts.NormalizedModel) Then
                        hasEntry = True
                        Dim viaLibRaw = CameraBaselineTable.BaseExposureFor(facts.NormalizedMake, facts.NormalizedModel, BaseExposureEv)
                        If viaLibRaw <> BaseExposureEv Then Return viaLibRaw
                    End If
                    fallbackMaker = facts.NormalizedMake
                End If
                Dim verzeichnisse = ExifService.ReadMetadataDirectories(path)
                Dim ifd0 = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                Dim exifMake As String = Nothing
                If ifd0 IsNot Nothing Then
                    exifMake = ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake)
                    Dim exifModel = ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel)
                    If CameraBaselineTable.HasBaseExposureEntry(exifMake, exifModel) Then
                        Return CameraBaselineTable.BaseExposureFor(exifMake, exifModel, BaseExposureEv)
                    End If
                End If
                ' Ein Eintrag, der genau auf dem Anker liegt, ergibt den festen Wert; er ist trotzdem
                ' ein Eintrag und kein Fall fuer den Rueckfall.
                If hasEntry Then Return BaseExposureEv
                If IsCameraWrittenDng(path, ifd0) Then Return BaseExposureEv
                If String.IsNullOrWhiteSpace(fallbackMaker) Then fallbackMaker = exifMake
                Return CameraBaselineTable.FallbackBaseExposureFor(fallbackMaker, BaseExposureEv)
            Catch
                Return BaseExposureEv
            End Try
        End Function

        ''' <summary>Eine DNG, die die Kamera (oder ihre Firmware) selbst geschrieben hat, also keine
        ''' aus einer anderen RAW umgewandelte (OriginalRawFileName fehlt). Sie traegt ihre eigene
        ''' Grundbelichtung (<see cref="BaselineExposureStops"/>); eine umgewandelte entwickelt wie
        ''' ihr Original und bekommt deshalb auch dessen Rueckfall.</summary>
        Private Shared Function IsCameraWrittenDng(path As String,
                                                   ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory) As Boolean
            If Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return False
            Return ifd0 Is Nothing OrElse Not ifd0.ContainsTag(OriginalRawFileNameTag)
        End Function

        ''' <summary>Die Farbkalibrierung fuer DIESE Datei: der Eintrag ihres Kameramodells, sonst
        ''' der Standard der Kameratabelle, sonst Nothing. Die Eintraege sind nach LibRaws Namen
        ''' gebildet (Diagnostics/Farbmessung); kennt LibRaw die Kamera, entscheidet deshalb dieser
        ''' Name allein, und der volle Metadatenlauf entfaellt. Nur ohne ihn sind die EXIF-Angaben
        ''' der zweite Anlauf. Die Einstellung prueft der Aufrufer.</summary>
        Public Shared Function ColorCalibrationForFile(path As String) As CameraBaselineTable.ColorCalibration
            ' Die Kalibrierung gilt einer Kamera; lineares Licht hat keine.
            If IsLinearLightSource(path) Then Return Nothing
            Try
                Dim facts = ReadFileMetadata(path)
                If facts IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(facts.NormalizedModel) Then
                    Return CameraBaselineTable.ColorCalibrationFor(facts.NormalizedMake, facts.NormalizedModel)
                End If
                Dim verzeichnisse = ExifService.ReadMetadataDirectories(path)
                Dim ifd0 = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                If ifd0 Is Nothing Then Return CameraBaselineTable.DefaultColorCalibration
                Return CameraBaselineTable.ColorCalibrationFor(
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel))
            Catch
                Return CameraBaselineTable.DefaultColorCalibration
            End Try
        End Function

        ''' <summary>DNG-Feld BaselineExposure (0xC62A) im Verzeichnis IFD0.</summary>
        Private Const BaselineExposureTag As Integer = &HC62A

        ''' <summary>DNG-Feld OriginalRawFileName (0xC68B) im Verzeichnis IFD0: die Datei ist aus einer
        ''' anderen RAW umgewandelt (DNG-Konverter, Lightroom, MLVFS).</summary>
        Private Const OriginalRawFileNameTag As Integer = &HC68B

        ''' <summary>Aeusserste Grenze, in Blendenstufen: so weit reicht der Regler.</summary>
        Private Const BaselineExposureLimit As Double = 5.0

        Private Shared ReadOnly BaselineExposures As New Dictionary(Of String, Double)(StringComparer.Ordinal)
        Private Shared ReadOnly BaselineExposuresLock As New Object()

        ''' <summary>Die Stufe einer Sony-Aufnahme aus ihren verschluesselten Bloecken, ohne sie die der vier
        ''' aelteren Alpha. <paramref name="directories"/> traegt die Aufnahmedaten mit der ISO.</summary>
        Private Shared Function SonyFileStops(model As String, tag9416 As Byte(), tag9405 As Byte(), tag2010 As Byte(),
                                              directories As IEnumerable(Of MetadataExtractor.Directory)) As Double
            Dim aboveBase = SonyStopsAboveBaseIso(model, tag9416, tag9405, tag2010)
            ' Nur UNTER der Grund-ISO: darueber ist die Stufe die gewoehnliche Verstaerkung,
            ' die das Referenzprogramm nicht ausgleicht.
            If aboveBase.HasValue Then Return If(aboveBase.Value < -SonyBelowBaseMinimum, aboveBase.Value, 0.0)
            Return -SonyAlphaLowIsoStops(model, CaptureIso(directories))
        End Function

        ''' <summary>Die ISO der Aufnahme, 0 ohne Angabe. Aus dem Aufnahme-Verzeichnis und nicht dem ersten:
        ''' davor steht bei einer ARW das der Rohdaten.</summary>
        Private Shared Function CaptureIso(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer
            Dim capture = directories.OfType(Of MetadataExtractor.Formats.Exif.ExifSubIfdDirectory)().
                FirstOrDefault(Function(d) d.ContainsTag(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagIsoEquivalent))
            Dim iso As Integer
            If capture Is Nothing OrElse
               Not MetadataExtractor.DirectoryExtensions.TryGetInt32(capture, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagIsoEquivalent, iso) Then Return 0
            Return iso
        End Function

        ''' <summary>Was die DATEI SELBST zu ihrer Grundhelligkeit sagt, in Blendenstufen. 0, wenn sie
        ''' nichts sagt - und das ist der Normalfall.
        '''
        ''' <para>Drei Quellen. Bei einer DNG das Feld BaselineExposure, eingetragen vom Schreiber der
        ''' Datei: der Kamera oder einer Firmware wie CHDK; eine aus einer anderen RAW umgewandelte
        ''' DNG (OriginalRawFileName) entwickelt wie ihr Original und bekommt dessen Stufe aus den
        ''' mitgenommenen Herstellerdaten (<see cref="ConvertedDngStops"/>). Der Bestandslauf über 462
        ''' RAW-Dateien fand 21 DNGs, davon 17 mit dem Feld und 16 mit einem Wert ungleich null:
        ''' alle negativ zwischen -0,2 und -1,0 Stufen. Dasselbe Feld tragen die 3FR und FFF neuerer
        ''' Hasselblads (siehe <see cref="DeclaredBaselineExposure"/>). Bei einer Fujifilm-RAF der
        ''' Versatz ihrer Rohdaten (siehe <see cref="FujiRawExposureStops"/>), bei Modellen ohne Grundwert
        ''' der DR-Modus (siehe <see cref="FujiDynamicRangePercent"/>), bei einer Canon-CR2 oder -CR3 die
        ''' Tonwertpriorität (siehe <see cref="CanonHighlightTonePriority"/>) und dazu die Stufe ihres
        ''' Weisspegels (siehe <see cref="CanonWhiteLevelStops"/>), bei einer Pentax-PEF
        ''' die Lichterkorrektur (siehe <see cref="PentaxHighlightCorrection"/>), bei einer Nikon-NEF
        ''' oder -NRW eine Lo-Stufe unter der Grund-ISO (siehe <see cref="NikonLowIsoStops"/>), bei Canon,
        ''' Pentax, Nikon und Samsung dazu die Stufe nach der ISO (siehe <see cref="IsoStepStops"/>), bei
        ''' einer Sony-ARW die Stufen unter der Grund-ISO (siehe <see cref="SonyStopsAboveBaseIso"/>,
        ''' bei vier aelteren Alpha <see cref="SonyAlphaLowIsoStops"/>)
        ''' und bei einer Olympus- oder OM-ORF die Einstellung Low (siehe
        ''' <see cref="OlympusLowIsoStops"/>), alle drei negativ. Alle uebrigen Formate sagen
        ''' nichts.</para>
        '''
        ''' <para>WOFUER ES GEBRAUCHT WIRD: unsere Basisstufe entwickelt mit einer FESTEN
        ''' Grundbelichtung, gefittet an einer Kamera. Eine Datei, die ausdruecklich eine halbe Stufe
        ''' weniger verlangt, kam bisher genau um diese halbe Stufe zu hell heraus, und niemand konnte
        ''' sehen, warum. Der Wert landet deshalb im Regler Belichtung einer unbearbeiteten RAW
        ''' (ImageAdjustments.ForUneditedRaw) - SICHTBAR und rueckstellbar, statt still im Decode.</para>
        '''
        ''' <para>Gelesen wird EINMAL je Pfad. Der Betrachter fragt beim Blaettern fuer jedes Bild,
        ''' und ein Metadatenlauf ueber eine 30-MB-Datei ist zu teuer, um ihn zu wiederholen.</para>
        '''
        ''' <para><paramref name="chdkVersion"/>: die Fassung der Entwicklung einer Telefon-DNG oder
        ''' verkleinerten Canon-RAW (ImageAdjustments.ChdkDevelopmentVersion). Vorgabe ist die aktuelle, die einer Datei ohne Rezept.</para></summary>
        Public Shared Function BaselineExposureStops(path As String,
                                                     Optional chdkVersion As Integer = ImageAdjustments.CurrentChdkDevelopmentVersion) As Double
            If String.IsNullOrEmpty(path) Then Return 0.0
            ' Nur DNG, RAF, Canons CR2/CR3, Pentax' PEF, Nikons NEF/NRW, Sonys ARW, Olympus' ORF,
            ' Hasselblads 3FR/FFF und Samsungs SRW sagen etwas. Die Abkuerzung spart den Metadatenlauf fuer alle anderen Formate.
            Dim isRaf = path.EndsWith(".raf", StringComparison.OrdinalIgnoreCase)
            Dim isCanon = path.EndsWith(".cr2", StringComparison.OrdinalIgnoreCase) OrElse
                          path.EndsWith(".cr3", StringComparison.OrdinalIgnoreCase)
            Dim isPef = path.EndsWith(".pef", StringComparison.OrdinalIgnoreCase)
            Dim isNikon = path.EndsWith(".nef", StringComparison.OrdinalIgnoreCase) OrElse
                          path.EndsWith(".nrw", StringComparison.OrdinalIgnoreCase)
            Dim isArw = path.EndsWith(".arw", StringComparison.OrdinalIgnoreCase)
            Dim isOrf = path.EndsWith(".orf", StringComparison.OrdinalIgnoreCase)
            Dim isHasselblad = path.EndsWith(".3fr", StringComparison.OrdinalIgnoreCase) OrElse
                               path.EndsWith(".fff", StringComparison.OrdinalIgnoreCase)
            Dim isSrw = path.EndsWith(".srw", StringComparison.OrdinalIgnoreCase)
            If Not isRaf AndAlso Not isCanon AndAlso Not isPef AndAlso Not isNikon AndAlso Not isArw AndAlso Not isOrf AndAlso Not isHasselblad AndAlso Not isSrw AndAlso
               Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return 0.0

            ' Die alte Fassung hat einen eigenen Eintrag, aber nur wo sie etwas aendert: fuer jede
            ' andere Datei ist die Zahl bedeutungslos, und ein zweiter Eintrag kostete einen zweiten
            ' Metadatenlauf.
            Dim legacyChdk = ChdkOnLegacyPath(path, chdkVersion)
            Dim cacheKey = If(legacyChdk, path & "|chdk0", path)

            SyncLock BaselineExposuresLock
                Dim bekannt As Double
                If BaselineExposures.TryGetValue(cacheKey, bekannt) Then Return bekannt
            End SyncLock

            Dim stops As Double = 0.0
            Try
                Dim verzeichnisse = ExifService.ReadMetadataDirectories(path)
                If isRaf Then
                    Dim ifd0Raf = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                    Dim model = ifd0Raf?.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel)
                    Dim fromBias = FujiRawExposureStops(
                        ReadFujiRawExposureBias(path),
                        CameraBaselineTable.FujiRawExposureBaseFor(ifd0Raf?.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake), model))
                    If fromBias.HasValue Then
                        stops = fromBias.Value
                    Else
                        Dim percent = FujiDynamicRangePercent(model, FujiDynamicRangeTags(verzeichnisse))
                        stops = If(percent > 100, Math.Log(percent / 100.0, 2.0), 0.0)
                    End If
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isCanon Then
                    Dim canon = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.CanonMakernoteDirectory)().FirstOrDefault()
                    Dim priority = CanonHighlightTonePriority(IntegerArray(canon?.GetObject(CanonLightingOptTag)),
                                                              IntegerArray(canon?.GetObject(CanonCustomFunctions2Tag)))
                    Dim ifd0Canon = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                    ' Die Stufen zaehlen zusammen: eine Aufnahme mit Tonwertprioritaet traegt auch den
                    ' tieferen Weisspegel (60D und 550D bei ISO 200: Adobe +0,66, eine Stufe ueber den
                    ' -0,34 der Aufnahmen mit demselben Pegel).
                    stops = If(priority >= 1, 1.0, 0.0) + CanonFileWhiteLevelStops(path, canon, ifd0Canon) +
                            If(IsCanonSmallRaw(canon), 0.0, IsoStepStops(path, ifd0Canon, CaptureIso(verzeichnisse), priority))
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isPef Then
                    stops = If(PentaxHighlightCorrection(PentaxDynamicRangeExpansion(verzeichnisse)) = 1, 1.0, 0.0) +
                            IsoStepStops(path, verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault(), CaptureIso(verzeichnisse))
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isNikon Then
                    Dim nikon = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.NikonType2MakernoteDirectory)().FirstOrDefault()
                    stops = -NikonLowIsoStops(ByteArray(nikon?.GetObject(NikonIsoInfoTag))) +
                            IsoStepStops(path, verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault(), CaptureIso(verzeichnisse))
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isArw Then
                    Dim ifd0Arw = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                    Dim sony = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.SonyType1MakernoteDirectory)().FirstOrDefault()
                    stops = SonyFileStops(ifd0Arw?.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel),
                                          ByteArray(sony?.GetObject(SonyTag9416)),
                                          ByteArray(sony?.GetObject(SonyTag9405)),
                                          ByteArray(sony?.GetObject(SonyTag2010)), verzeichnisse) +
                            IsoStepStops(path, ifd0Arw, CaptureIso(verzeichnisse))
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isOrf Then
                    Dim equipment = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.OlympusEquipmentMakernoteDirectory)().FirstOrDefault()
                    Dim processing = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.OlympusImageProcessingMakernoteDirectory)().FirstOrDefault()
                    Dim subIfd = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifSubIfdDirectory)().FirstOrDefault()
                    Dim diagonal As Double
                    If equipment Is Nothing OrElse
                       Not MetadataExtractor.DirectoryExtensions.TryGetDouble(equipment, OlympusFocalPlaneDiagonalTag, diagonal) Then diagonal = 0.0
                    Dim iso As Integer
                    If subIfd Is Nothing OrElse
                       Not MetadataExtractor.DirectoryExtensions.TryGetInt32(subIfd, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagIsoEquivalent, iso) Then iso = 0
                    stops = -OlympusLowIsoStops(diagonal,
                                                processing IsNot Nothing AndAlso processing.ContainsTag(OlympusSensorCalibrationTag),
                                                iso)
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isSrw Then
                    stops = IsoStepStops(path, verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault(), CaptureIso(verzeichnisse))
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                If isHasselblad Then
                    ' Auf Hundertstel: die Kamera rechnet das Feld mit Rundungsresten (0,000352, 0,004923,
                    ' 0,999458, 1,000061), das Referenzprogramm nimmt 0 und 1.
                    stops = Math.Round(DeclaredBaselineExposure(
                        verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()), 2)
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                ' DIE NOTIZ GILT DER ENTWICKLUNG. Eine Datei, die an der Basisstufe vorbeilaeuft
                ' (siehe IsFinishedRgb), traegt bereits ein tonwertkorrigiertes Bild; die
                ' Grundbelichtung der Datei ein zweites Mal daraufzulegen macht sie schlicht
                ' dunkler, als die Kamera sie gemeint hat. Gemessen an CRW_2101: ohne diese Regel
                ' 92,9 statt der 110,0, die bis 0.9.47 herauskamen.
                '
                ' AUSGENOMMEN IST LINEARRAW. Dort schreibt die Kamera selbst die lineare Szene und
                ' sagt mit dem Feld, wie hell sie gemeint ist; ein Telefon zieht dafuer die Belichtung
                ' bewusst um 2 bis 3 Stufen herunter, um die Lichter zu schonen. Ohne das Feld kamen
                ' Samsung-DNGs mit +2 und +3 rund 2 bis 4 Stufen (im sRGB-Wert) dunkler heraus als
                ' ihre Vorschau, mit ihm 1,5 bis 2,4 Stufen bzw. bis auf 0,1 Stufen heran; den Rest
                ' traegt ihre ProfileGainTableMap, die nicht ausgewertet wird. Die Monochrome der
                ' Pentax K-3 III (-0,5) rueckt von +0,33 auf +0,10 Stufen. Gemessen am 2026-11-09 mit
                ' Diagnostics/DngJxlProbe --messen --grundbelichtung; fuer die Pentax gilt das nur noch in der
                ' Fassung 0 (RawDecodeServiceMonochrome.vb).
                '
                ' Eine CHDK-DNG laeuft durch die Basisstufe, und ihr Feld gilt wie bei jeder anderen
                ' Kamera-DNG.
                If IsFinishedRgb(path, chdkVersion) AndAlso
                   MainImageInterpretation(verzeichnisse) <> LinearRawInterpretation Then
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = 0.0
                    End SyncLock
                    Return 0.0
                End If
                Dim ifd0 = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
                ' EINE UMGEWANDELTE DNG entwickelt wie ihr Original. Der Umwandler schreibt seinen
                ' Wert fuer das Kameramodell hinein, und genau der steckt schon im Eintrag der
                ' Kameratabelle; die Original-RAW bekommt ihn nicht. Mit ihm kam eine aus
                ' einer ARW umgewandelte DNG der A7 IV um 0,35 Stufen heller heraus als die ARW
                ' selbst und als das Referenzprogramm. Kamera-eigene DNGs tragen das Feld nicht.
                ' Was sie wie ihr Original bekommt, ist die Stufe der einzelnen Aufnahme, aus den
                ' mitgenommenen Herstellerdaten (RawDecodeServiceConvertedDng.vb). Eine lineare
                ' umgewandelte DNG, die an der Basisstufe vorbeilaeuft, bleibt bei 0; aus einer X3F gilt
                ' das Feld doch (RawDecodeServiceConvertedLinearDng.vb).
                If ifd0 IsNot Nothing AndAlso ifd0.ContainsTag(OriginalRawFileNameTag) Then
                    Dim linear = ConvertedLinearFor(path, chdkVersion)
                    If linear IsNot Nothing AndAlso linear.SourceExtension = ".x3f" Then
                        stops = DeclaredBaselineExposure(ifd0)
                    ElseIf linear Is Nothing AndAlso Not IsMonochromeInVersion(path, chdkVersion) AndAlso
                           MainImageInterpretation(verzeichnisse) = LinearRawInterpretation Then
                        stops = 0.0
                    Else
                        stops = ConvertedDngStops(path, verzeichnisse, ifd0)
                    End If
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = stops
                    End SyncLock
                    Return stops
                End If
                ' EINE SCHWARZWEISSKAMERA MIT TABELLENEINTRAG: das Feld ist der Wert des Modells, und der
                ' steckt schon im Eintrag. Die DNG aus der Kamera entwickelt so wie die PEF derselben Kamera.
                If IsMonochromeInVersion(path, chdkVersion) AndAlso HasBaselineEntry(path, ifd0) Then
                    SyncLock BaselineExposuresLock
                        BaselineExposures(cacheKey) = 0.0
                    End SyncLock
                    Return 0.0
                End If
                ' EINE EIGENE LINEARE DNG (LinearDngWriterService) traegt im Feld auch ihren Kopfraum.
                ' Den rechnet der Decode ueber die Normierung (OwnLinearDngHeadroomStops); in den Regler
                ' gehoert nur die Stufe der Bezugsaufnahme. Ebenso den Anteil der Kamera, den das
                ' Herkunftsfeld nennt: ihn rechnet die Grundbelichtung (BaseExposureForDevelopment).
                stops = DeclaredBaselineExposure(ifd0, LinearDngWriterService.HeadroomStopsOf(verzeichnisse),
                                                 LinearDngWriterService.BaselineCameraBaseOf(verzeichnisse))
            Catch
                ' Eine unlesbare Datei sagt nichts - dann sagt sie eben nichts. Nie raten.
                stops = 0.0
            End Try

            SyncLock BaselineExposuresLock
                BaselineExposures(cacheKey) = stops
            End SyncLock
            Return stops
        End Function

        ''' <summary>Das Feld BaselineExposure (0xC62A) aus IFD0, begrenzt auf den Regler; 0, wenn es fehlt
        ''' oder keine Zahl ist.
        '''
        ''' <para>AUCH HASSELBLAD (3FR, FFF): die X2D II 100C schreibt das Feld selbst, je Aufnahme. Am
        ''' Bestand fuenf Dateien: zwei mit 1,00, die das Referenzprogramm genau eine Stufe ueber die
        ''' uebrigen setzt, drei mit 0. Die 3FR und FFF aelterer Gehaeuse (20 im Bestand) tragen das Feld
        ''' nicht. Bei ISO 50 sagt die Datei 0, das Referenzprogramm setzt -0,25; eine Aufnahme, nicht
        ''' ausgeglichen.</para>
        '''
        ''' <para><paramref name="headroomStops"/>: der Kopfraum einer eigenen linearen DNG, abgezogen vor
        ''' der Begrenzung; bei jeder anderen Datei 0.</para>
        '''
        ''' <para><paramref name="cameraBase"/>: der Anteil der Kamera, den eine eigene lineare DNG im Feld
        ''' mitfuehrt, ebenso abgezogen; 0 bei jeder anderen Datei und bei einer eigenen, deren Herkunftsfeld
        ''' ihn nicht nennt. Gerundet auf die sechs Stellen der Datei: heraus kommt genau die Stufe, die
        ''' ohne den Anteil im Feld stuende.</para></summary>
        Private Shared Function DeclaredBaselineExposure(ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory,
                                                         Optional headroomStops As Integer = 0,
                                                         Optional cameraBase As Double = 0.0) As Double
            Dim value As Single
            If ifd0 Is Nothing OrElse
               Not MetadataExtractor.DirectoryExtensions.TryGetSingle(ifd0, BaselineExposureTag, value) OrElse
               Single.IsNaN(value) OrElse Single.IsInfinity(value) Then Return 0.0
            If cameraBase <> 0.0 Then
                Dim exact As Double
                If Not MetadataExtractor.DirectoryExtensions.TryGetDouble(ifd0, BaselineExposureTag, exact) Then exact = value
                value = CSng(Math.Round(exact - cameraBase, 6))
            End If
            Return Math.Max(-BaselineExposureLimit, Math.Min(BaselineExposureLimit, CDbl(value) - Math.Max(0, headroomStops)))
        End Function

        ''' RawExposureBias im Verzeichnis des RAF-Kopfes: zwei vorzeichenbehaftete ushort, Zaehler und
        ''' Nenner (immer 100).
        Private Const RafRawExposureBiasTag As Integer = &H9650

        ''' <summary>RawExposureBias einer RAF in Stufen, Nothing, wenn die Datei es nicht traegt: um wie
        ''' viel die Kamera die Rohdaten gegen ihr eigenes JPEG verschoben hat, negativ heisst knapper
        ''' belichtet.</summary>
        Public Shared Function ReadFujiRawExposureBias(path As String) As Double?
            Dim value As Byte() = Nothing
            If Not TryReadRafHeaderEntry(path, RafRawExposureBiasTag, value) Then Return Nothing
            Return FujiRawExposureBiasFrom(value)
        End Function

        ''' <summary>Der Versatz aus dem Inhalt des Feldes RawExposureBias, Nothing, wenn er nicht passt.</summary>
        Private Shared Function FujiRawExposureBiasFrom(value As Byte()) As Double?
            If value Is Nothing OrElse value.Length < 4 Then Return Nothing
            Dim numerator = (CInt(value(0)) << 8) Or CInt(value(1))
            If numerator > 32767 Then numerator -= 65536
            Dim denominator = (CInt(value(2)) << 8) Or CInt(value(3))
            If denominator = 0 OrElse denominator > 32767 Then Return Nothing
            Return numerator / CDbl(denominator)
        End Function

        ''' <summary>Die Stufe einer Fujifilm-Aufnahme aus dem Versatz ihrer Rohdaten: minus
        ''' RawExposureBias minus Grundwert des Modells, auf Hundertstel; Nothing, wenn einer der beiden
        ''' fehlt (dann gilt <see cref="FujiDynamicRangePercent"/>).
        '''
        ''' <para>WAS DAS FELD SAGT: wie weit die Kamera die Rohdaten gegen ihr JPEG verschoben hat, und
        ''' zwar aus jedem Grund: DR200 und DR400 (eine und zwei Stufen knapper), D-Range Priority in
        ''' jeder Staerke, die Zwischenstufen hoher ISO, die erweiterte ISO 100 (eine Stufe reichlicher).
        ''' Das Referenzprogramm gleicht es im BaselineExposure aus: BaselineExposure plus
        ''' RawExposureBias ist je Modell fest, an 176 RAFs aus 59 Modellen mit vier Ausnahmen auf
        ''' Hundertstel (X-T5 -0,70, X-H1 -0,60 bei -0,82, -1,02 und -2,72). Der DR-Modus allein kannte nur
        ''' ganze Stufen: die X-T30 bei ISO 100 kam eine Blende zu hell, die X70 bei ISO 6400 gut
        ''' anderthalb zu dunkel.</para>
        '''
        ''' <para>WO ES NICHT AUFGEHT. Aeltere Modelle (X-E2, X-E2S, X-T1, X-T2, X70, X100T) liest das
        ''' Referenzprogramm nach DR-Modus und ISO statt nach dem Feld; bei ISO 3200 liegt die Stufe
        ''' deshalb 0,05 zu hoch (X-E2S), bei ISO 6400 0,06 (X70) und 0,16 (X-T1). Eine X-T2 mit
        ''' AUTOMATISCHEM DR200 oder DR400 hebt es gar nicht an, von Hand gewaehlt schon; hier bekommt
        ''' sie die Stufe, die ihre Kamera nennt, wie jedes andere Modell.</para>
        '''
        ''' <para>DER GRUNDWERT ist das Feld einer gewoehnlichen Aufnahme bei DR100, je Modell in der
        ''' Kameratabelle (fujiRawExposureBases). SuperCCD und EXR stehen dort nicht.</para></summary>
        Public Shared Function FujiRawExposureStops(bias As Double?, modelBase As Double?) As Double?
            If Not bias.HasValue OrElse Not modelBase.HasValue Then Return Nothing
            Dim stops = Math.Round(-bias.Value - modelBase.Value, 2)
            Return Math.Max(-BaselineExposureLimit, Math.Min(BaselineExposureLimit, stops))
        End Function

        ''' <summary>Die Felder aus Fujifilms Herstellerblock, nach denen
        ''' <see cref="FujiDynamicRangePercent"/> entscheidet: DynamicRange (0x1400),
        ''' DynamicRangeSetting (0x1402), DevelopmentDynamicRange (0x1403), AutoDynamicRange (0x140B),
        ''' DRangePriority (0x1443), die Stufe bei fester Wahl (0x1444) und bei automatischer (0x1445).
        ''' Die Nummern der beiden Stufen sind an den Dateien abgelesen (X-E5 fest: 0x1444, X-H2S
        ''' automatisch: 0x1445), nicht aus den Namen, die Werkzeuge ihnen geben.</summary>
        Public Shared ReadOnly FujiDynamicRangeTagIds As Integer() =
            {&H1400, &H1402, &H1403, &H140B, &H1443, &H1444, &H1445}

        ''' <summary>Die DR-Felder einer RAF, soweit vorhanden.</summary>
        Private Shared Function FujiDynamicRangeTags(verzeichnisse As IEnumerable(Of MetadataExtractor.Directory)) As Dictionary(Of Integer, Integer)
            Dim tags As New Dictionary(Of Integer, Integer)
            Dim maker = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.FujifilmMakernoteDirectory)().FirstOrDefault()
            If maker Is Nothing Then Return tags
            For Each id In FujiDynamicRangeTagIds
                Dim value As Integer
                If MetadataExtractor.DirectoryExtensions.TryGetInt32(maker, id, value) Then tags(id) = value
            Next
            Return tags
        End Function

        ''' <summary>Der DR-Modus einer Fujifilm-Aufnahme in Prozent (100, 200 oder 400), 0, wenn die
        ''' Datei nichts Belastbares sagt. Gefragt nur bei Modellen ohne Grundwert fuer
        ''' <see cref="FujiRawExposureStops"/>.
        '''
        ''' <para>WAS DER MODUS TUT: Bei DR200 belichtet die Kamera die Rohdaten eine Stufe knapper,
        ''' bei DR400 zwei, und hebt ihr eigenes JPEG entsprechend an. Adobe gleicht das je Datei im
        ''' BaselineExposure der DNG aus: Modellanteil plus log2(DR/100), an 149 RAFs von 80 Modellen
        ''' ohne Ausnahme (X-T5 0,02 / 1,02 / 2,02, X-E3 0,15 / 1,15 / 2,15). Ohne den Ausgleich kam
        ''' eine DR400-Aufnahme bei uns zwei Stufen zu dunkel, und die Kameratabelle, die nur einen
        ''' Wert je Modell kennt, mittelte ueber zufaellig gemischte Einstellungen.</para>
        '''
        ''' <para>WOHER DER WERT KOMMT: Bei DynamicRangeSetting 1 (von Hand) aus
        ''' DevelopmentDynamicRange, bei 0 (automatisch) aus AutoDynamicRange. Neuere Kameras (X-E5,
        ''' X-H2S) schreiben statt dessen D-Range Priority; dort ist nur die Stufe SCHWACH belegt, ob
        ''' von Hand oder automatisch, und Adobe setzt sie DR200 gleich. Fuer die Stufe STARK gibt es
        ''' im Bestand keine Aufnahme; sie bleibt deshalb bei 0, statt einen Wert zu raten. Eine X-S10
        ''' mit Fixed 3 behandelt Adobe wie DR100.</para>
        '''
        ''' <para>AUSGENOMMEN: SuperCCD (DynamicRange ungleich 1, S3 Pro, S5 Pro) und die EXR-Modelle.
        ''' Beide erweitern den Umfang ueber eigene Sensorpixel statt ueber knappere Belichtung; Adobes
        ''' Werte folgen dort keiner Regel (S200EXR bei DR400 0,0, F600EXR 3,0).</para>
        '''
        ''' <para><paramref name="tags"/> traegt die Felder aus <see cref="FujiDynamicRangeTagIds"/>;
        ''' ein fehlendes Feld fehlt einfach.</para></summary>
        Public Shared Function FujiDynamicRangePercent(model As String, tags As IReadOnlyDictionary(Of Integer, Integer)) As Integer
            If tags Is Nothing Then Return 0
            If model IsNot Nothing AndAlso model.IndexOf("EXR", StringComparison.OrdinalIgnoreCase) >= 0 Then Return 0
            Dim number = Function(id As Integer) As Integer
                             Dim value As Integer
                             Return If(tags.TryGetValue(id, value), value, -1)
                         End Function
            If number(&H1400) <> 1 Then Return 0
            Dim percent As Integer
            Select Case number(&H1402)
                Case 0 : percent = number(&H140B)
                Case 1 : percent = number(&H1403)
                Case Else
                    ' Ohne DynamicRangeSetting: D-Range Priority, nur die belegte Stufe SCHWACH.
                    Select Case number(&H1443)
                        Case 0 : percent = If(number(&H1445) = 1, 200, 0)
                        Case 1 : percent = If(number(&H1444) = 1, 200, 0)
                        Case Else : percent = 0
                    End Select
            End Select
            Return If(percent = 100 OrElse percent = 200 OrElse percent = 400, percent, 0)
        End Function

        ''' <summary>Canons LightingOpt (0x4018) und Custom Functions 2 (0x0099) im Herstellerblock.</summary>
        Private Const CanonLightingOptTag As Integer = &H4018
        Private Const CanonCustomFunctions2Tag As Integer = &H99

        ''' <summary>Die Tonwertpriorität einer Canon-Aufnahme: 0 aus, 1 an, 2 verstärkt (D+2), -1,
        ''' wenn die Datei nichts dazu sagt.
        '''
        ''' <para>WAS SIE TUT: Die Kamera belichtet die Rohdaten eine Stufe knapper, um die Lichter zu
        ''' schonen, und hebt ihr eigenes JPEG wieder an. Adobe gleicht das je Datei im BaselineExposure
        ''' der DNG aus, eine Stufe über den übrigen Aufnahmen des Modells: am Bestand +0,93 bis +1,00
        ''' (R8, R5 Mark II), an der 60D +0,80 gegen einen Median, der dort auch ohne sie schwankt. Ohne
        ''' den Ausgleich kam jede solche Aufnahme bei uns eine Stufe zu dunkel, und die Kameratabelle
        ''' mittelte darüber: die R8 stand mit drei solchen Messbildern eine Stufe daneben.</para>
        '''
        ''' <para>WOHER DER WERT KOMMT: bei neueren Kameras Eintrag 3 von LightingOpt (Eintrag 0 ist die
        ''' Länge in Byte), bei älteren, deren LightingOpt kürzer ist, Eintrag 0x0203 der Custom
        ''' Functions 2. Die sind in Gruppen abgelegt: Länge, Gruppenzahl, dann je Gruppe Nummer, Länge
        ''' und Zahl der Einträge, und je Eintrag Nummer, Wertzahl und die Werte. Die Stufe 2 wird
        ''' ebenso um eine Blende ausgeglichen: an der einen Aufnahme im Bestand (EOS RP) steht das
        ''' BaselineExposure bei 1,32, an den beiden anderen des Modells bei 0,30 und 0,32.</para></summary>
        Public Shared Function CanonHighlightTonePriority(lightingOpt As Long(), customFunctions2 As Long()) As Integer
            If lightingOpt IsNot Nothing AndAlso lightingOpt.Length >= 4 AndAlso lightingOpt(3) >= 0 AndAlso lightingOpt(3) <= 2 Then
                Return CInt(lightingOpt(3))
            End If
            If customFunctions2 Is Nothing OrElse customFunctions2.Length < 2 Then Return -1
            Dim groups = customFunctions2(1)
            Dim i = 2
            For group = 0L To groups - 1
                If i + 2 >= customFunctions2.Length Then Exit For
                Dim count = customFunctions2(i + 2)
                i += 3
                For entry = 0L To count - 1
                    If i + 1 >= customFunctions2.Length Then Return -1
                    Dim tag = customFunctions2(i)
                    Dim valueCount = customFunctions2(i + 1)
                    If valueCount < 0 OrElse valueCount > customFunctions2.Length Then Return -1
                    If tag = &H203 AndAlso valueCount >= 1 AndAlso i + 2 < customFunctions2.Length Then
                        Dim value = customFunctions2(i + 2)
                        Return If(value >= 0 AndAlso value <= 2, CInt(value), -1)
                    End If
                    i += 2 + CInt(valueCount)
                Next
            Next
            Return -1
        End Function

        ''' <summary>SRAWQuality: Eintrag 46 der CameraSettings (0x0001) im Herstellerblock von Canon,
        ''' wie MetadataExtractor sie einzeln ablegt (ab 0xC100). 0 oder fehlend bei Rohdaten mit
        ''' Farbfilter, 1 mRAW, 2 sRAW (exiftool Canon.pm).</summary>
        Private Const CanonSRawQualityTag As Integer = &HC100 + 46

        ''' <summary>Die Stufe, um die das Referenzprogramm eine Canon-Aufnahme wegen ihres
        ''' Weisspegels absenkt: log2(NormalWhiteLevel der Datei / Bezug des Modells), 0, wenn
        ''' einer der beiden fehlt.
        '''
        ''' <para>WAS DER PEGEL SAGT: Canon schreibt je Aufnahme in ColorData, wo das Bild der Kamera
        ''' weiss wird (NormalWhiteLevel). Bei den gezogenen Zwischenstufen (ISO 160, 320, 640, 1250,
        ''' 5000) und oft bei der Grund-ISO liegt er tiefer, die Rohdaten sind dort knapper
        ''' ausgesteuert. Das Referenzprogramm senkt das BaselineExposure dieser Aufnahmen um
        ''' ungefaehr das Verhaeltnis der Pegel: 1100D ISO 160 (10710) -0,50 gegen 0 bei ISO 200
        ''' (14582), 60D ISO 100 (11767) -0,34 gegen 0 bei ISO 400, 90D ISO 160 (10435) -0,12 gegen
        ''' +0,20 bei ISO 400 (13135). Am Bestand 59 Aufnahmen aus 23 Modellen, die mehr als 0,1 vom
        ''' Wert ihres Modells abweichen; nach dem Pegel vorhergesagt im Mittel 0,04 daneben. Ohne den
        ''' Ausgleich kamen sie bei uns um diesen Anteil zu hell.</para>
        '''
        ''' <para>DER BEZUG ist der Pegel, bei dem das Referenzprogramm das Modell nicht absenkt, je
        ''' Modell in der Kameratabelle (canonNormalWhiteLevels, gebaut mit
        ''' Diagnostics/Grundbelichtung/canon_weisspegel.py). Er legt nur fest, welche Aufnahmen 0 im
        ''' Regler zeigen; der Eintrag des Modells in offsets ist mit derselben Regel gesetzt. Den
        ''' Sprung einiger Modelle ab einer ISO-Schwelle bei gleichem Pegel deckt
        ''' <see cref="IsoStepStops"/>.</para></summary>
        Public Shared Function CanonWhiteLevelStops(normalWhiteLevel As Integer, reference As Integer) As Double
            If normalWhiteLevel <= 0 OrElse reference <= 0 Then Return 0.0
            Return Math.Log(normalWhiteLevel / CDbl(reference), 2.0)
        End Function

        ''' <summary>NormalWhiteLevel einer Canon-Aufnahme aus ihrer ColorData (CR2 im Herstellerblock,
        ''' CR3 in der CTMD-Spur), an der Stelle, die canonColorDataLayouts fuer ihre Fassung nennt.
        ''' Nothing bei unbekannter Fassung oder unplausiblen Worten.</summary>
        Public Shared Function CanonNormalWhiteLevel(path As String) As Integer?
            Return CanonNormalWhiteLevelFromWords(CanonColorData.ReadColorData(path))
        End Function

        ''' <summary>Wie <see cref="CanonNormalWhiteLevel"/>, aus schon gelesener ColorData.</summary>
        Private Shared Function CanonNormalWhiteLevelFromWords(words As UShort()) As Integer?
            If words Is Nothing OrElse words.Length = 0 Then Return Nothing
            Dim layoutKey = words(0).ToString(Globalization.CultureInfo.InvariantCulture) & "|" & words.Length.ToString(Globalization.CultureInfo.InvariantCulture)
            Dim blackWord As Integer
            If Not CameraBaselineTable.CanonColorDataLayouts.TryGetValue(layoutKey, blackWord) Then Return Nothing
            Return CanonColorData.NormalWhiteLevelFromWords(words, blackWord)
        End Function

        ''' <summary>Die Stufe des Weisspegels fuer diese Datei (<see cref="CanonWhiteLevelStops"/>).
        ''' 0 bei sRAW und mRAW: deren Daten sind schon Farbwerte, und ihr Weisspunkt steht in der
        ''' Grundbelichtung (RawDecodeServiceCanonSmallRaw.vb). Der Bezug kommt ueber LibRaws
        ''' Namen, sonst ueber die EXIF-Angaben, wie die Eintraege der Kameratabelle.</summary>
        Private Shared Function CanonFileWhiteLevelStops(path As String,
                                                         canon As MetadataExtractor.Formats.Exif.Makernotes.CanonMakernoteDirectory,
                                                         ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory) As Double
            If IsCanonSmallRaw(canon) Then Return 0.0
            Return CanonWhiteLevelStopsFor(path, ifd0, CanonNormalWhiteLevel(path))
        End Function

        ''' <summary>Ist es eine sRAW oder mRAW? Bei ihr gelten weder Weisspegel noch ISO-Stufe: ihr
        ''' Weisspunkt je Modell gleicht beides schon aus (RawDecodeServiceCanonSmallRaw.vb).</summary>
        Private Shared Function IsCanonSmallRaw(canon As MetadataExtractor.Formats.Exif.Makernotes.CanonMakernoteDirectory) As Boolean
            Dim quality As Integer
            Return canon IsNot Nothing AndAlso MetadataExtractor.DirectoryExtensions.TryGetInt32(canon, CanonSRawQualityTag, quality) AndAlso quality <> 0
        End Function

        ''' <summary>Die Stufe zu einem schon gelesenen Weisspegel, gegen den Bezug des Modells.</summary>
        Private Shared Function CanonWhiteLevelStopsFor(path As String,
                                                        ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory,
                                                        normal As Integer?) As Double
            If Not normal.HasValue Then Return 0.0
            Dim reference = 0
            Dim facts = ReadFileMetadata(path)
            If facts IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(facts.NormalizedModel) Then
                reference = CameraBaselineTable.CanonNormalWhiteLevelFor(facts.NormalizedMake, facts.NormalizedModel)
            End If
            If reference <= 0 AndAlso ifd0 IsNot Nothing Then
                reference = CameraBaselineTable.CanonNormalWhiteLevelFor(
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                    ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel))
            End If
            Return CanonWhiteLevelStops(normal.Value, reference)
        End Function

        ''' <summary>Die Stufe, um die das Referenzprogramm dieses Modell bei der ISO dieser Aufnahme anders
        ''' aufhellt als im Mittel, bei gleichem Weisspegel; 0 ohne Eintrag in der Kameratabelle
        ''' (isoExposureSteps) und ohne ISO-Angabe. Kommt zu den uebrigen Stufen der Datei dazu.
        '''
        ''' <para>WOFUER: die R6 senkt es ab ISO 250 um eine Viertelstufe, die Pentax KP ab 4000 um eine
        ''' Drittel- und ab 32000 um eine ganze Stufe, andere hebt es an. Ein Wert je Modell traf nur eine
        ''' Seite; die R6 kam unter ISO 250 rund 0,2 Stufen zu dunkel heraus. Die Stufen stehen RELATIV zum
        ''' Eintrag des Modells in offsets, der bleibt, wie er ist: ein gespeichertes Rezept entwickelt
        ''' damit unveraendert.</para>
        '''
        ''' <para>MIT CANONS TONWERTPRIORITAET (<paramref name="priority"/> ab 1) zaehlt die halbe ISO. Die
        ''' Kamera nimmt eine Stufe knapper auf, als sie angibt, und das Referenzprogramm schaltet dort eine
        ''' Stufe spaeter: R5 Mark II bei 800 statt 400, RP bei 12800 statt 6400 (Kopien mit geaenderter
        ''' EXIF-ISO). Pentax' Lichterkorrektur verschiebt die Schwelle nicht (KP, ebenso gemessen).</para>
        '''
        ''' <para>DIE EOS 40D gleicht hier aus, dass ihr eigener WEISSPUNKT springt: sie klemmt bei ISO 100
        ''' und 200 bei 13825, bei ISO 400 bei 16224. Beides steht richtig da und bleibt.</para>
        '''
        ''' <para>DIE A7R IV gleicht hier aus, dass der WEISSPUNKT des Referenzprogramms bei ISO 160 springt.
        ''' Unserer bleibt: ob der Sensor dort frueher klemmt, zeigt keine Aufnahme, und ein tieferer koennte
        ''' Zeichnung abschneiden. Eine umgewandelte DNG bringt den Weisspunkt des Referenzprogramms schon mit; wo das etwas
        ''' aendert, gelten fuer sie (<paramref name="converted"/>) eigene Stufen.</para></summary>
        Private Shared Function IsoStepStops(path As String,
                                             ifd0 As MetadataExtractor.Formats.Exif.ExifIfd0Directory,
                                             iso As Integer,
                                             Optional priority As Integer = 0,
                                             Optional converted As Boolean = False) As Double
            If iso <= 0 Then Return 0.0
            Dim effectiveIso = If(priority >= 1, iso / 2.0, CDbl(iso))
            Dim facts = ReadFileMetadata(path)
            If facts IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(facts.NormalizedModel) Then
                Return CameraBaselineTable.IsoExposureStepFor(facts.NormalizedMake, facts.NormalizedModel, effectiveIso, converted)
            End If
            If ifd0 Is Nothing Then Return 0.0
            Return CameraBaselineTable.IsoExposureStepFor(
                ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake),
                ifd0.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagModel), effectiveIso, converted)
        End Function

        ''' <summary>FocalPlaneDiagonal (0x0103) im Verzeichnis Equipment des Olympus-Herstellerblocks,
        ''' in Millimetern.</summary>
        Private Const OlympusFocalPlaneDiagonalTag As Integer = &H103
        ''' <summary>SensorCalibration (0x0805) im Verzeichnis ImageProcessing des Olympus-Herstellerblocks.</summary>
        Private Const OlympusSensorCalibrationTag As Integer = &H805
        ''' <summary>Ab dieser Bilddiagonale ist es ein Four-Thirds-Sensor (21,6 mm); die Kompakten
        ''' im Bestand liegen bei 7,2 bis 11,1 mm.</summary>
        Private Const OlympusSystemDiagonalMinimum As Double = 15.0
        ''' <summary>Die Grund-ISO der Systemkameras mit SensorCalibration.</summary>
        Private Const OlympusBaseIso As Integer = 200

        ''' <summary>Wie viele Stufen eine Olympus- oder OM-Aufnahme UNTER der Grund-ISO liegt
        ''' (Einstellung Low): 1 bei einer Systemkamera unter ISO 200, sonst 0.
        '''
        ''' <para>WAS DIE STUFE TUT: Unter der Grund-ISO belichtet die Kamera die Rohdaten reichlicher
        ''' und zieht ihr eigenes JPEG wieder herunter. Das Referenzprogramm senkt das BaselineExposure
        ''' dieser Dateien, es folgt dabei dem zweiten Wert von SensorCalibration, der sich bei Low
        ''' verdoppelt: E-5 ISO 100 -0,84 gegen +0,17 bei ISO 200, E-P2 -0,83 gegen +0,16, E-M5 Mark II
        ''' -0,50 gegen +0,50, E-M10 Mark IV -0,50 gegen +0,32. Ein Sprung von -0,82 bis -1,01, genommen
        ''' als eine Stufe. Ohne den Ausgleich kamen diese Aufnahmen bis eine Stufe zu hell.</para>
        '''
        ''' <para>WER GEMEINT IST: eine Systemkamera (Four-Thirds-Sensor, FocalPlaneDiagonal ab 15 mm)
        ''' MIT SensorCalibration. Am Bestand sind das genau die sechs Aufnahmen bei ISO 100 (E-5, E-600,
        ''' E-P2, E-M5 Mark II, E-M10 Mark III und Mark IV). Die aelteren E-Modelle ohne das Feld (E-1,
        ''' E-3, E-300, E-330, E-410, E-420, E-510) haben ihre Grund-ISO bei 100, das Referenzprogramm
        ''' gibt ihnen dort denselben Wert wie bei ISO 200 und 400. Die Kompakten (XZ, TG, Stylus 1,
        ''' SH-2) tragen das Feld, haben aber Grund-ISO 100 und kein Low. Fuer ISO 64 und 80 (Low
        ''' einiger neuerer Gehaeuse) gibt es keine Aufnahme im Bestand; sie bekommen dieselbe eine
        ''' Stufe.</para></summary>
        Public Shared Function OlympusLowIsoStops(focalPlaneDiagonal As Double, hasSensorCalibration As Boolean, iso As Integer) As Double
            If focalPlaneDiagonal < OlympusSystemDiagonalMinimum OrElse Not hasSensorCalibration Then Return 0.0
            If iso <= 0 OrElse iso >= OlympusBaseIso Then Return 0.0
            Return 1.0
        End Function

        ''' <summary>DynamicRangeExpansion (0x0069) im Herstellerblock von Pentax.</summary>
        Private Const PentaxDynamicRangeExpansionTag As Integer = &H69

        ''' <summary>Das Feld DynamicRangeExpansion einer Pentax-Aufnahme, Nothing, wenn die Datei
        ''' keines traegt. Nur bei Marke PENTAX oder RICOH IMAGING: MetadataExtractor legt den Block
        ''' aelterer Gehaeuse (Kopf "AOC") unter Casio ab, neuere (Kopf "PENTAX") unter
        ''' PentaxType2; dieselbe Feldnummer bedeutet bei einer echten Casio etwas anderes.</summary>
        Private Shared Function PentaxDynamicRangeExpansion(verzeichnisse As IEnumerable(Of MetadataExtractor.Directory)) As Long()
            Dim ifd0 = verzeichnisse.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().FirstOrDefault()
            Dim make = If(ifd0?.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagMake), "").Trim()
            If Not (make.StartsWith("PENTAX", StringComparison.OrdinalIgnoreCase) OrElse
                    make.StartsWith("RICOH IMAGING", StringComparison.OrdinalIgnoreCase)) Then Return Nothing
            For Each directory In verzeichnisse
                If Not (directory.Name.Contains("Pentax", StringComparison.OrdinalIgnoreCase) OrElse
                        TypeOf directory Is MetadataExtractor.Formats.Exif.Makernotes.CasioType1MakernoteDirectory OrElse
                        TypeOf directory Is MetadataExtractor.Formats.Exif.Makernotes.CasioType2MakernoteDirectory) Then Continue For
                If Not directory.ContainsTag(PentaxDynamicRangeExpansionTag) Then Continue For
                Return IntegerArray(directory.GetObject(PentaxDynamicRangeExpansionTag))
            Next
            Return Nothing
        End Function

        ''' <summary>Die Lichterkorrektur einer Pentax-Aufnahme: 1 an, 0 aus, -1, wenn die Datei
        ''' nichts dazu sagt.
        '''
        ''' <para>WAS SIE TUT: Die Kamera belichtet die Rohdaten eine Stufe knapper, um die Lichter zu
        ''' schonen, und hebt ihr eigenes JPEG wieder an. Das Referenzprogramm gleicht das je Datei im
        ''' BaselineExposure der DNG aus, genau eine Stufe ueber den uebrigen Aufnahmen des Modells:
        ''' am Bestand (55 PEF aus 30 Modellen) tragen alle 13 Dateien mit eingeschalteter Korrektur
        ''' +0,5 (K-3 Mark III +0,7), alle 42 uebrigen -0,5 (K-3 Mark III -0,3), ohne Ausnahme. Die
        ''' kamera-eigene DNG schreibt denselben Wert selbst ins Feld BaselineExposure (K-1 Mark II
        ''' mit Korrektur +0,49).</para>
        '''
        ''' <para>WOHER DER WERT KOMMT: Eintrag 0 von DynamicRangeExpansion (0x0069), 0 aus, 1 an;
        ''' Eintrag 1 sagt nur, ob von Hand oder automatisch (2), und spielt keine Rolle: die K-3
        ''' Mark III traegt 1,2 und 0,2 und liegt genau eine Stufe auseinander. Die Gehaeuse bis zur
        ''' K10D tragen das Feld nicht. Andere Werte als 0 und 1 kommen im Bestand nicht vor und
        ''' werden deshalb nicht ausgeglichen, statt einen Wert zu raten.</para></summary>
        Public Shared Function PentaxHighlightCorrection(dynamicRangeExpansion As Long()) As Integer
            If dynamicRangeExpansion Is Nothing OrElse dynamicRangeExpansion.Length < 1 Then Return -1
            Dim value = dynamicRangeExpansion(0)
            Return If(value = 0 OrElse value = 1, CInt(value), -1)
        End Function

        ''' <summary>ISOInfo (0x0025) im Herstellerblock von Nikon (Typ 2).</summary>
        Private Const NikonIsoInfoTag As Integer = &H25

        ''' <summary>Wie viele Stufen eine Nikon-Aufnahme UNTER der Grund-ISO liegt (Lo 0.3 bis
        ''' Lo 1.0), 0 bei jeder anderen Einstellung und wenn die Datei nichts dazu sagt.
        '''
        ''' <para>WAS DIE STUFE TUT: Unter der Grund-ISO belichtet die Kamera die Rohdaten reichlicher,
        ''' als die eingestellte Empfindlichkeit sagt, und zieht ihr eigenes JPEG wieder herunter.
        ''' Das Referenzprogramm gleicht das je Datei im BaselineExposure der DNG aus, genau um die
        ''' Stufe tiefer als die uebrigen Aufnahmen des Modells: am Bestand alle 13 Dateien mit Lo 1.0
        ''' (D800 ISO 50: -0,65 gegen +0,35 bei allen neun mit ISO 100; D700 -0,5 gegen +0,5; D300
        ''' -0,5 gegen +0,5; D300S, D90). Ohne den Ausgleich kamen sie eine Stufe zu hell, und die
        ''' Kameratabelle trug die Stufe bei Modellen, deren Messbilder fast nur solche waren (D700,
        ''' D90). Die Erweiterung nach oben (Hi 0.3 bis Hi 5.0) gleicht es nicht aus (D7000 Hi 1.0,
        ''' Z fc Hi 2.0 im Bestand unauffaellig); sie bleibt 0.</para>
        '''
        ''' <para>WOHER DER WERT KOMMT: die Bytes 4 und 5 von ISOInfo, ISOExpansion, immer grosses
        ''' Ende voran (exiftool Nikon.pm): 0x0201 Lo 0.3, 0x0202 Lo 0.5, 0x0203 Lo 0.7, 0x0204
        ''' Lo 1.0, 0x01xx die Hi-Stufen, 0 aus. Die zweite Angabe derselben Art (Bytes 10 und 11,
        ''' ISOExpansion2) gilt NICHT: die Z 5 bei ISO 360 und die Z 8 bei ISO 3200 tragen dort Lo 1.0
        ''' bei ausgeschalteter Erweiterung. Im Bestand belegt ist nur Lo 1.0; Lo 0.3, 0.5 und 0.7 sind
        ''' als Drittel- und halbe Stufe genommen, wie das Referenzprogramm eine Sony mit -0,66 Stufen
        ''' um 0,65 senkt. Andere Werte werden nicht ausgeglichen, statt einen Wert zu raten.</para></summary>
        Public Shared Function NikonLowIsoStops(isoInfo As Byte()) As Double
            If isoInfo Is Nothing OrElse isoInfo.Length < 6 Then Return 0.0
            Select Case (CInt(isoInfo(4)) << 8) Or isoInfo(5)
                Case &H201 : Return 1.0 / 3.0
                Case &H202 : Return 0.5
                Case &H203 : Return 2.0 / 3.0
                Case &H204 : Return 1.0
                Case Else : Return 0.0
            End Select
        End Function

        ''' <summary>Sonys verschluesselte Bloecke im Herstellerblock, die StopsAboveBaseISO tragen.</summary>
        Private Const SonyTag9416 As Integer = &H9416
        Private Const SonyTag9405 As Integer = &H9405
        Private Const SonyTag2010 As Integer = &H2010

        ''' <summary>Ab welchem Abstand unter der Grund-ISO der Wert gilt, in Stufen. Die Felder zaehlen
        ''' in 1/256 Stufe; der kleinste Schritt der Kameras ist eine Drittelstufe.</summary>
        Private Const SonyBelowBaseMinimum As Double = 0.05

        ''' <summary>Sonys Verschluesselung der Bloecke 0x94xx und 0x2010: jedes Byte b unter 249 steht
        ''' als b hoch 3 modulo 249 in der Datei, die Bytes 249 bis 255 unveraendert (exiftool Sony.pm,
        ''' Decipher). Die Abbildung ist umkehrbar; die Tafel geht vom gespeicherten zum echten Byte.</summary>
        Private Shared ReadOnly SonyDecipherTable As Byte() = BuildSonyDecipherTable()

        Private Shared Function BuildSonyDecipherTable() As Byte()
            Dim table(255) As Byte
            For value = 0 To 255
                table(value) = CByte(value)
            Next
            For plain = 0 To 248
                table(CInt((CLng(plain) * plain * plain) Mod 249)) = CByte(plain)
            Next
            Return table
        End Function

        ''' <summary>Die Fassungen von 0x2010 nach Modell und die Lage von StopsAboveBaseISO darin
        ''' (exiftool Sony.pm, Tag2010a bis Tag2010i). Ohne die Kompaktkameras, die kein RAW
        ''' schreiben (Tag2010d, die HX/TX/WX-Modelle in Tag2010e).</summary>
        Private Shared ReadOnly Sony2010Layouts As (Pattern As System.Text.RegularExpressions.Regex, Offset As Integer)() = {
            (New System.Text.RegularExpressions.Regex("^NEX-5N$"), &H113E),
            (New System.Text.RegularExpressions.Regex("^(SLT-A(65|77)V?|NEX-(7|VG20E)|Lunar)$"), &H113E),
            (New System.Text.RegularExpressions.Regex("^(SLT-A(37|57)|NEX-F3)$"), &H111A),
            (New System.Text.RegularExpressions.Regex("^(SLT-A99V?|HV|SLT-A58|ILCE-(3000|3500)|NEX-(3N|5R|5T|6|VG900|VG30E)|DSC-(RX100|RX1|RX1R)|Stellar)$"), &H1172),
            (New System.Text.RegularExpressions.Regex("^(DSC-(RX100M2|QX10|QX100))$"), &H102A),
            (New System.Text.RegularExpressions.Regex("^(DSC-(QX30|RX10|RX100M3|HX60V|HX350|HX400V|WX220|WX350)|ILCE-(7(R|S|M2)?|[56]000|5100|QX1)|ILCA-(68|77M2))\b"), &H222),
            (New System.Text.RegularExpressions.Regex("^(DSC-(RX0|RX1RM2|RX10M2|RX10M3|RX100M4|RX100M5|HX80|HX90V?|WX500)|ILCE-(6300|6500|7RM2|7SM2)|ILCA-99M2)\b"), &H222),
            (New System.Text.RegularExpressions.Regex("^(ILCE-(6100A?|6400A?|6600|7C|7M3|7RM3A?|7RM4A?|9|9M2)|DSC-(RX10M4|RX100M6|RX100M5A|RX100M7A?|HX95|HX99|RX0M2)|ZV-(1[AF]?|1M2|E10))\b"), &H217)
        }

        ''' <summary>StopsAboveBaseISO einer Sony-Aufnahme: wie viele Stufen die Empfindlichkeit ueber
        ''' (positiv) oder unter (negativ) der Grund-ISO liegt; Nothing, wenn die Datei nichts dazu
        ''' sagt.
        '''
        ''' <para>WAS DER WERT TUT: Unter der Grund-ISO (bei den meisten Modellen 100, ISO 50 ist
        ''' -1) belichtet die Kamera die Rohdaten reichlicher und zieht ihr eigenes JPEG wieder
        ''' herunter. Das Referenzprogramm senkt das BaselineExposure dieser Dateien um genau den Wert:
        ''' A7R IV, A7 II und A7R bei ISO 50 auf -0,65 gegen +0,35 der uebrigen, die RX100 II (Grund-ISO
        ''' 160) bei ISO 100 mit -0,66 Stufen auf -0,9 gegen -0,25. Darueber gleicht es nichts aus.</para>
        '''
        ''' <para>WOHER DER WERT KOMMT: in der Reihenfolge der neueren Kameras zuerst 0x9416 an Stelle 6
        ''' (bei ILCE-7M5 und ILCE-7RM6 an Stelle 10), dann 0x9405 in der Fassung, die exiftool an ihrem
        ''' ersten gespeicherten Byte erkennt (Tag9405b), an Stelle 10, sonst 0x2010 an der Stelle,
        ''' die das Modell vorgibt (<see cref="Sony2010Layouts"/>). Alle drei Bloecke sind verschluesselt
        ''' (<see cref="SonyDecipherTable"/>), die Zahl steht mit kleinem Ende voran als 16 - n/256.
        ''' Im Bestand stimmt der Wert an allen ARW, die exiftool liest, mit dessen StopsAboveBaseISO
        ''' ueberein.</para></summary>
        Public Shared Function SonyStopsAboveBaseIso(model As String, tag9416 As Byte(), tag9405 As Byte(), tag2010 As Byte()) As Double?
            Dim name = If(model, "").Trim()
            If tag9416 IsNot Nothing Then
                Dim shifted = System.Text.RegularExpressions.Regex.IsMatch(name, "^ILCE-(7M5|7RM6)")
                Dim value = SonyGain(tag9416, If(shifted, 10, 6))
                If value.HasValue Then Return value
            End If
            If tag9405 IsNot Nothing AndAlso tag9405.Length > 0 AndAlso
               Array.IndexOf(New Byte() {&H3A, &HB3, &H7E, &H9A, &H25, &HE1, &H76, &H8B}, tag9405(0)) >= 0 Then
                Dim value = SonyGain(tag9405, &HA)
                If value.HasValue Then Return value
            End If
            If tag2010 IsNot Nothing Then
                For Each layout In Sony2010Layouts
                    If layout.Pattern.IsMatch(name) Then Return SonyGain(tag2010, layout.Offset)
                Next
            End If
            Return Nothing
        End Function

        ''' Die Alpha mit Grund-ISO 200, deren Aufnahmen darunter das Referenzprogramm absenkt.
        Private Shared ReadOnly SonyAlphaBaseIso200 As String() = {"DSLR-A550", "DSLR-A560", "DSLR-A850", "DSLR-A900"}
        Private Const SonyAlphaLowIsoShift As Double = 0.7

        ''' <summary>Wie viele Stufen eine Aufnahme der aelteren Alpha unter ISO 200 zurueckgenommen wird:
        ''' 0,7 bei A550, A560, A850 und A900, sonst 0. Gefragt nur, wenn
        ''' <see cref="SonyStopsAboveBaseIso"/> nichts sagt: diese Modelle schreiben die Bloecke nicht.
        '''
        ''' <para>WOHER DER WERT KOMMT: das Referenzprogramm setzt das BaselineExposure dieser vier Modelle
        ''' unter ISO 200 auf -0,35 statt +0,35. Im Bestand belegt an EINER Aufnahme (A900 bei ISO 100);
        ''' die uebrigen drei und die Schwelle zeigt sein Umwandler an Kopien mit geaenderter EXIF-ISO (50
        ''' bis 6400, je Modell 13 Stufen). A100 bis A380, A580, A700, SLT-A35, A37, A55, A58 und A65
        ''' bleiben dort bei jeder ISO gleich.</para></summary>
        Public Shared Function SonyAlphaLowIsoStops(model As String, iso As Integer) As Double
            If iso <= 0 OrElse iso >= 200 Then Return 0.0
            Return If(Array.IndexOf(SonyAlphaBaseIso200, If(model, "").Trim()) >= 0, SonyAlphaLowIsoShift, 0.0)
        End Function

        ''' <summary>Ein Wert StopsAboveBaseISO aus einem verschluesselten Sony-Block: zwei Bytes an
        ''' <paramref name="offset"/>, entschluesselt, kleines Ende voran, als 16 - n/256.</summary>
        Private Shared Function SonyGain(block As Byte(), offset As Integer) As Double?
            If block Is Nothing OrElse offset < 0 OrElse offset + 1 >= block.Length Then Return Nothing
            Dim raw = CInt(SonyDecipherTable(block(offset))) Or (CInt(SonyDecipherTable(block(offset + 1))) << 8)
            Return 16.0 - raw / 256.0
        End Function

        ''' <summary>Ein Feld aus dem Herstellerblock als Byte(), gleich ob MetadataExtractor es als
        ''' Bytes oder als Zahlenreihe abgelegt hat; Nothing, wenn es keines ist.</summary>
        Private Shared Function ByteArray(value As Object) As Byte()
            Dim bytes = TryCast(value, Byte())
            If bytes IsNot Nothing Then Return bytes
            Dim numbers = IntegerArray(value)
            If numbers Is Nothing Then Return Nothing
            Dim result(numbers.Length - 1) As Byte
            For index = 0 To numbers.Length - 1
                If numbers(index) < 0 OrElse numbers(index) > 255 Then Return Nothing
                result(index) = CByte(numbers(index))
            Next
            Return result
        End Function

        ''' <summary>Ein Zahlenfeld aus dem Herstellerblock als Long(), gleich welchen Zahlentyp
        ''' MetadataExtractor dafür gewählt hat; Nothing, wenn es keines ist.</summary>
        Private Shared Function IntegerArray(value As Object) As Long()
            Dim items = TryCast(value, Array)
            If items Is Nothing Then Return Nothing
            Dim result(items.Length - 1) As Long
            For index = 0 To items.Length - 1
                Try
                    result(index) = Convert.ToInt64(items.GetValue(index), Globalization.CultureInfo.InvariantCulture)
                Catch
                    Return Nothing
                End Try
            Next
            Return result
        End Function

        Private Shared Function CheckedPixelCount(width As Integer, height As Integer) As Long
            If width <= 0 OrElse height <= 0 Then Return 0
            Dim pixelCount = CLng(width) * CLng(height)
            If pixelCount > Integer.MaxValue Then Return 0
            Return pixelCount
        End Function

        Private Shared Function StringToUtf8(value As String) As IntPtr
            Dim bytes = Text.Encoding.UTF8.GetBytes(value)
            Dim ptr = Marshal.AllocCoTaskMem(bytes.Length + 1)
            Marshal.Copy(bytes, 0, ptr, bytes.Length)
            Marshal.WriteByte(ptr, bytes.Length, 0)
            Return ptr
        End Function

    End Class

End Namespace
