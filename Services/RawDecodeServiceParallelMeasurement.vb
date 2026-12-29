Imports System
Imports System.Threading
Imports SkiaSharp

Namespace Services

    ' ── Die Zwischenspeicher eines Decodes und der Messbetrieb mit mehreren Decodes ──
    '
    ' Der 8-Bit-Speicher, das fertige Bild dahinter und die linearen 16-Bit-Daten halten je EINE
    ' Entwicklung (Begruendung an den Feldern unten). In der Anwendung gibt es genau einen Satz
    ' davon, und es laeuft genau ein Decode zur Zeit (DecodeGate). Daran aendert diese Datei nichts:
    ' ohne den Messschalter liefert Cache immer denselben einen Satz, geschuetzt wie bisher durch
    ' _cacheLock.
    '
    ' MESSBETRIEB (EnableParallelDecodesForMeasurement, NUR fuer Messprogramme, per Reflexion): die
    ' Schleuse laesst dann N Decodes gleichzeitig zu, LibRaw rechnet auf N festen Faeden
    ' (EnsureComputeThreads, also hoechstens N OpenMP-Teams), und JEDER FADEN bekommt seinen eigenen
    ' Satz Zwischenspeicher. Ohne eigenen Satz verdraengte ein Decode auf einem Faden das Bild, das
    ' ein anderer gerade zwischen zwei Schritten erwartet: die Automatik der Farbsaeume beim Oeffnen
    ' fuellt den 8-Bit-Speicher und misst danach an genau diesem (EditorViewModel.
    ' DecodeMeasuringChromaticAberrationLocked, ReducedImageForChromaticEstimate), das Vorwaermen
    ' legt die linearen Daten ab, die der naechste Decode desselben Fadens trifft. In der Anwendung
    ' haelt die Schleuse diese Folgen zusammen; im Messbetrieb haelt sie der eigene Satz je Faden,
    ' und jeder Faden rechnet dieselben Schritte mit denselben Treffern wie allein.
    '
    ' WAS GETEILT BLEIBT, ist durch eigene Sperren oder nebenlaeufige Woerterbuecher geschuetzt und
    ' haengt nur an der Datei, nicht an der Reihenfolge: das Ergebnis des Modell-Entrauschens
    ' (_denoised..., unter _cacheLock, je Datei), der Vorrat des Farbquerfehlers (FringePlane, je
    ' Daten), Sensorrand, Tontabellen, Grundbelichtungen, Drehpunkte des Kontrasts
    ' (NoteContrastPivot: ein voller Decode bleibt vor einem halben, auch wenn beide gleichzeitig
    ' fertig werden), Datenfehler und Abbruch je Handle, die Zaehlung der offenen Handles fuer das
    ' Prozessende. Die Frage nach dem Abbruch (_stillWanted) und das mitgenommene tiefe Bild
    ' (_deepCapture) gehoeren ohnehin dem Faden.
    '
    ' REGELN FUER DAS MESSPROGRAMM: den Schalter vor dem ersten Decode setzen (danach wirft er);
    ' jede Datei auf genau einem Faden rechnen (der Drehpunkt des Kontrasts haengt davon ab, ob die
    ' Datei schon einmal voll entwickelt war); ClearCache leert nur den Satz des eigenen Fadens und
    ' laesst das Ergebnis des Modells stehen. Die gemeinsame Hilfe dafuer steht in
    ' FerrumBuild/FerrumPix/Diagnostics/ParalleleDecodes.
    '
    ' Ohne reentrante LibRaw bleibt es bei einem Decode: _nativeLock reihte die Laeufe ohnehin
    ' hintereinander, und die nicht reentrante Bibliothek darf nie von zwei Faeden zugleich rechnen.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Ein Satz Zwischenspeicher: der 8-Bit-Speicher mit seinem Schluessel, das fertige
        ''' Bild dahinter (RawDecodeServiceFinishedCache.vb) und die linearen 16-Bit-Daten. Jedes Feld
        ''' nur unter _cacheLock lesen oder schreiben.</summary>
        Private NotInheritable Class DecodeCacheSet
            ' ── Der 8-Bit-Speicher: das Bild VOR Sensorrand und Verzeichnung ──
            Public Path As String = ""
            Public WriteTime As DateTime
            ''' <summary>Die Grundbelichtung, mit der der zwischengespeicherte Decode gerechnet wurde.
            ''' Sie gehoert in den Schluessel: schaltet der Nutzer die Kamera-Referenzwerte um, ist der
            ''' alte Decode veraltet, obwohl Pfad und Aenderungszeit gleich bleiben.</summary>
            Public BaseEv As Double = Double.NaN
            Public LensKeyText As String = ""
            ''' <summary>Das Demosaic-Verfahren des zwischengespeicherten Decodes. Es gehoert aus
            ''' demselben Grund in den Schluessel wie die Grundbelichtung: die Wahl aendert die Pixel,
            ''' waehrend Pfad und Aenderungszeit gleich bleiben.</summary>
            Public Demosaic As Integer = -1
            ''' <summary>Stand des Schalters, mit dem dieses Bild entstanden ist. Ohne ihn im
            ''' Schluessel bliebe nach dem Umlegen das alte Bild stehen.</summary>
            Public Unclip As Boolean = True
            ''' <summary>Ob der zwischengespeicherte Decode mit Lichterrettung gerechnet wurde. Aus
            ''' demselben Grund im Schluessel wie die beiden darueber: der Schalter aendert die Pixel,
            ''' waehrend Pfad und Aenderungszeit gleich bleiben. Fehlte er, saehe der Schalter aus, als
            ''' tue er nichts.</summary>
            Public RecoverHighlights As Boolean = False
            ''' <summary>Die Staerke der Lichterrettung des zwischengespeicherten Decodes. Sie steht
            ''' aus demselben Grund im Schluessel wie der Schalter selbst - die Messung faehrt sie
            ''' durch, und ohne sie laege beim zweiten Wert das Bild des ersten im Speicher.</summary>
            Public Knee As Double = Double.NaN
            ''' <summary>Mit welcher Staerke das Entrauschen mit Modell im zwischengespeicherten Decode
            ''' steckt, -1 fuer keines. Gilt, was WIRKLICH darin steckt: ein Decode, fuer den das Ergebnis
            ''' des Modells noch fehlte, traegt -1, auch wenn es verlangt war.</summary>
            Public ModelDenoise As Double = -1
            ''' <summary>Das Verfahren dieses Entrauschens; ohne Bedeutung, wenn keines darin steckt.</summary>
            Public ModelDenoiseMethod As RawDenoiseMethod
            ''' <summary>Ob der zwischengespeicherte Decode eine CHDK-DNG auf dem alten Weg an der
            ''' Basisstufe vorbei ist (ChdkOnLegacyPath). Dieselbe Datei kann je nach Fassung im Rezept
            ''' beide Wege nehmen; die Grundbelichtung im Schluessel trennt sie nicht sicher.</summary>
            Public LegacyChdk As Boolean = False
            ''' Fassung der Farbe heller Flaechen des 8-Bit-Zwischenspeichers (ImageAdjustments.HighlightColorVersion).
            Public HighlightColorVersion As Integer = 0
            ''' Fingerabdruck des Kameraprofils des 8-Bit-Zwischenspeichers, leer ohne (RawDecodeServiceCameraProfile.vb).
            Public CameraProfileKey As String = ""
            Public Bitmap As SKBitmap

            ' ── Das fertige Bild hinter Sensorrand und Verzeichnung (RawDecodeServiceFinishedCache.vb) ──
            Public FinishedBitmap As SKBitmap
            Public FinishedKey As String

            ' ── Die linearen 16-Bit-Daten (siehe "Der 16-Bit-Zwischenspeicher" in RawDecodeService.vb) ──
            Public RawBytes As Byte()
            ''' <summary>Je Wert von <see cref="RawBytes"/> der Rest auf den genauen Wert, nur bei einer eigenen
            ''' linearen DNG mit halber Gleitkommazahl (RawDecodeServiceOwnFloatDng.vb), sonst Nothing.</summary>
            Public RawFraction As Byte()
            Public RawWidth As Integer
            Public RawHeight As Integer
            Public RawNormalization As Double = 1.0
            ''' Die Matrix der Tonstufe in ProPhoto zu den Daten im Zwischenspeicher, oder Nothing (alter Weg).
            Public RawToneMatrix As Single()
            Public RawPath As String = ""
            ''' Die Daten gehoeren zur Fassung 0 einer Schwarzweisskamera (RawDecodeServiceMonochrome.vb).
            Public RawLegacyMonochrome As Boolean = False
            Public RawWriteTime As DateTime
            Public RawDemosaic As Integer = -1
            Public RawUnclip As Boolean = True
            Public RawColorPath As Integer = -1
            ''' <summary>Fuer den Kanalzug der Fassung der Farbe heller Flaechen: die aus den
            ''' Multiplikatoren gerechneten Klemmgrenzen der gesicherten Daten (Nothing, wenn kein Zug
            ''' moeglich ist) und die daraus in den Daten gemessenen, sobald eine Fassung sie brauchte.</summary>
            Public RawCameraClip As Double()
            Public RawPullClip As Double()
            ''' <summary>Die Multiplikatoren, mit denen die gesicherten Daten im Kameraraum
            ''' weissabgeglichen sind, fuer ein Kameraprofil beim Umsetzen; Nothing, wo keines
            ''' anwendbar ist.</summary>
            Public RawProfileNeutral As Single()
            ''' <summary>Haelt der Speicher die halbe Kantenlaenge? Nur unter
            ''' <see cref="HalfSizeRawCacheForMeasurement"/>, sonst immer False.</summary>
            Public RawHalf As Boolean
        End Class

        ''' <summary>Der eine Satz der Anwendung.</summary>
        Private Shared ReadOnly _sharedCache As New DecodeCacheSet()
        ''' <summary>Im Messbetrieb der Satz dieses Fadens, beim ersten Zugriff angelegt.</summary>
        <ThreadStatic> Private Shared _threadCache As DecodeCacheSet
        ''' <summary>True im Messbetrieb mit mehreren Decodes; in der Anwendung nie.</summary>
        Private Shared _cachePerThread As Boolean

        ''' <summary>Der Satz Zwischenspeicher fuer den aufrufenden Faden: in der Anwendung immer
        ''' derselbe eine, im Messbetrieb der des Fadens. Seine Felder nur unter _cacheLock.</summary>
        Private Shared ReadOnly Property Cache As DecodeCacheSet
            Get
                If Not Volatile.Read(_cachePerThread) Then Return _sharedCache
                Dim own = _threadCache
                If own Is Nothing Then
                    own = New DecodeCacheSet()
                    _threadCache = own
                End If
                Return own
            End Get
        End Property

        ''' <summary>NUR FUER MESSPROGRAMME (per Reflexion, nie aus der Anwendung): laesst in diesem
        ''' Prozess bis zu <paramref name="count"/> Decodes gleichzeitig zu, mit ebenso vielen festen
        ''' Rechenfaeden fuer LibRaw und einem eigenen Satz Zwischenspeicher je Faden (siehe Kopf der
        ''' Datei). Vor dem ersten Decode aufrufen; ein zweiter Aufruf mit anderer Zahl wirft.
        ''' Liefert die wirksame Zahl: 1 ohne geladene oder ohne reentrante LibRaw.</summary>
        Friend Shared Function EnableParallelDecodesForMeasurement(count As Integer) As Integer
            If count < 1 Then Throw New ArgumentOutOfRangeException(NameOf(count))
            EnsureLoaded()
            If count = 1 OrElse _library = IntPtr.Zero OrElse Not _reentrant Then Return 1
            EnsureComputeThreads(count)
            DecodeGate.OpenForMeasurement(count)
            Volatile.Write(_cachePerThread, True)
            DiagnosticLogService.LogAlways("RawDecodeService.Parallel",
                $"Messbetrieb: {count} Decodes gleichzeitig, {ComputeThreadCount} feste Rechenfaeden, Zwischenspeicher je Faden")
            Return count
        End Function

        ''' <summary>Hat jeder Faden seinen eigenen Satz Zwischenspeicher (Messbetrieb)? Fuer den
        ''' Pruefstand.</summary>
        Friend Shared ReadOnly Property CachePerThread As Boolean
            Get
                Return Volatile.Read(_cachePerThread)
            End Get
        End Property

    End Class

End Namespace
