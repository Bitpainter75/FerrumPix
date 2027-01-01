Imports System
Imports System.Collections.Concurrent
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Media.Imaging
Imports SkiaSharp

Namespace Services

    Public Class ThumbnailCacheFolderInfo
        Public Property CacheId As String
        Public Property FolderPath As String
        Public Property ThumbnailCount As Integer
        Public Property SizeBytes As Long
        Public Property Exists As Boolean

        Public ReadOnly Property DisplayName As String
            Get
                If String.IsNullOrEmpty(FolderPath) Then Return String.Format(LocalizationService.T("Unbekannter Ordner ({0})"), CacheId)
                Return FolderPath
            End Get
        End Property

        ''' <summary>Wie viele Katalogzeilen dieser Ordner hat. Sie sind das ZWEITE, was FerrumPix
        ''' ueber einen Ordner weiss - Aufnahmedaten, Bewertungen, Stichworte, gefundene Gesichter.
        ''' Deshalb steht ein Ordner auch dann in der Liste, wenn er gar keine Vorschaubilder mehr
        ''' hat: zum Aufraeumen gehoert beides.</summary>
        Public Property CatalogCount As Integer

        Public ReadOnly Property DetailText As String
            Get
                Dim status = If(Exists, LocalizationService.T("vorhanden"), LocalizationService.T("Ordner fehlt"))
                Return String.Format(LocalizationService.T("{0} Vorschaubilder · {1} · {2} Katalogeinträge · {3}"),
                                     ThumbnailCount.ToString("N0"), FormatBytes(SizeBytes),
                                     CatalogCount.ToString("N0"), status)
            End Get
        End Property

        ''' <summary>Ein Ordner verschwindet erst aus der Liste, wenn BEIDES weg ist.</summary>
        Public ReadOnly Property HasAnything As Boolean
            Get
                Return ThumbnailCount > 0 OrElse CatalogCount > 0
            End Get
        End Property

        Private Shared Function FormatBytes(bytes As Long) As String
            If bytes < 1024 Then Return $"{bytes:N0} B"
            Dim kb = bytes / 1024.0
            If kb < 1024 Then Return $"{kb:N1} KB"
            Dim mb = kb / 1024.0
            If mb < 1024 Then Return $"{mb:N1} MB"
            Return $"{mb / 1024.0:N1} GB"
        End Function
    End Class

    ''' <summary>Der Kachelspeicher der Galerie. Ort, Umzug und Hoechstgroesse stehen in
    ''' ThumbnailCacheStorage.vb.</summary>
    Partial Public NotInheritable Class ThumbnailCacheService
        Private Sub New()
        End Sub

        Private Const StandardCacheWidth As Integer = 480
        ''' Mit dem Schalter "hohe Aufloesung": die groesste Kachel ist 640 Punkte breit, bei einer
        ''' Skalierung von 150 Prozent also 960 Pixel.
        Private Const HighResolutionCacheWidth As Integer = 960
        ''' Mindestbreite der Kachel einer RAW, die dafuer entwickelt werden muss (siehe
        ''' WriteDevelopedRawTile). Die Bilderkennung liest sie statt neu zu entwickeln.
        Private Const DevelopedRawTileWidth As Integer = 960

        ''' <summary>Die Breite der Vorschaubilder im Zwischenspeicher. Sie steht im Dateinamen
        ''' (<see cref="BuildCacheFileName"/>); ein Umschalten erzeugt die Vorschaubilder also neu, und
        ''' bis dahin steht das alte da.
        '''
        ''' Jeder Vorgang liest sie EINMAL am Anfang und reicht sie an Name, Decode und Schreiben
        ''' durch. Laese jeder Schritt selbst nach, koennte ein Umschalten mitten im Vorgang eine
        ''' 480er-Kachel unter einem 960er-Namen ablegen, und die galte danach als passend.</summary>
        Private Shared Function CurrentCacheWidth() As Integer
            Dim e As Boolean, q As Integer
            GetCachedSettings(e, q)
            Return If(_cachedHighResolution, HighResolutionCacheWidth, StandardCacheWidth)
        End Function

        ''' Entspricht der abgekündigten Stufe SKFilterQuality.Medium (linear mit Mipmaps).
        Private Shared ReadOnly SamplingMedium As New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)
        Private Const IndexFileName As String = "index.json"

        ' Bei jeder Änderung, die den Pixelinhalt der Cache-Datei betrifft, ohne dass sich
        ' lastWriteTime/fileSize/quality/width ändern (z.B. die EXIF-Orientierungskorrektur),
        ' muss diese Version erhöht werden, damit alte Cache-Dateien automatisch als veraltet
        ' erkannt und neu erzeugt werden (siehe DeleteStaleCacheFiles/FindAnyCachedThumbnail).
        ' 3 seit dem Farbmanagement: Kacheln werden jetzt nach sRGB gewandelt. Die zuvor
        ' geschriebenen tragen die Bildpunkte ihres Aufnahmefarbraums und saehen in der Galerie
        ' weiter flau oder verschoben aus, waehrend dasselbe Bild geoeffnet richtig steht - und
        ' das ohne Ablaufdatum, denn ihr Name hing an Aenderungszeit und Groesse der Datei.
        ' 4 seit dem halbaufgeloesten LibRaw-Weg fuer entwickelte RAW-Kacheln.
        Private Const CacheFormatVersion As Integer = 4

        ' Der Ort (CacheRoot, RootIndexPath) steht in ThumbnailCacheStorage.vb: er ist einstellbar.
        Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {.WriteIndented = True}

        ' Zwischenspeicher der Einstellungen: erspart es, fuer JEDE Kachel die
        ' Einstellungsdatei von der Platte zu lesen.
        Private Shared _cachedEnabled As Boolean = True
        Private Shared _cachedQuality As Integer = 80
        Private Shared _cachedDevelopRawThumbnails As Boolean = False
        Private Shared _cachedHighResolution As Boolean = False
        Private Shared _settingsCacheExpiry As Long = 0   ' Environment.TickCount64

        ' Einmal je Sitzung: jeder Zwischenspeicher-Bereich wird hoechstens einmal im
        ' Wurzelverzeichnis eingetragen.
        Private Shared ReadOnly _registeredFolderIds As New ConcurrentDictionary(Of String, Boolean)()

        ''' <summary>
        ''' Die Dateinamen eines Cache-Ordners, nach dem Bild-Hash gruppiert - einmal je Ordner und Sitzung
        ''' eingelesen. Ohne das durchliefen <see cref="DeleteStaleCacheFiles"/> und
        ''' <see cref="FindAnyCachedThumbnail"/> den Ordner je Vorschaubild einmal komplett. Beim ersten
        ''' Befüllen wächst er dabei mit, was den Aufbau eines Ordners quadratisch machte: 5.000 Bilder
        ''' bedeuteten 5.000 Verzeichnisdurchläufe über bis zu 5.000 Einträge.
        '''
        ''' Das Verzeichnis ist eine Beschleunigung, keine Wahrheit. Fehlt ihm ein Eintrag, bleibt
        ''' höchstens eine veraltete Datei liegen oder ein brauchbares Vorschaubild wird neu erzeugt -
        ''' nie entsteht ein falsches Bild. Ob eine Cache-Datei wirklich da ist, entscheidet weiterhin
        ''' File.Exists in LoadCached.
        ''' </summary>
        Private NotInheritable Class FolderFileIndex
            ' Mehrere Vorschaubild-Worker arbeiten gleichzeitig am selben Ordner.
            Private ReadOnly _lock As New Object()
            Private ReadOnly _byImageHash As New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
            Private _loaded As Boolean

            ''' Alle Dateinamen zu einem Bild-Hash (in aller Regel null oder einer).
            Public Function GetNames(folderCachePath As String, imageHash As String) As List(Of String)
                SyncLock _lock
                    EnsureLoadedLocked(folderCachePath)
                    Dim names As List(Of String) = Nothing
                    If Not _byImageHash.TryGetValue(imageHash, names) Then Return New List(Of String)()
                    Return New List(Of String)(names)
                End SyncLock
            End Function

            Public Sub Add(folderCachePath As String, imageHash As String, fileName As String)
                SyncLock _lock
                    EnsureLoadedLocked(folderCachePath)
                    Dim names As List(Of String) = Nothing
                    If Not _byImageHash.TryGetValue(imageHash, names) Then
                        names = New List(Of String)()
                        _byImageHash(imageHash) = names
                    End If
                    If Not names.Contains(fileName, StringComparer.OrdinalIgnoreCase) Then names.Add(fileName)
                End SyncLock
            End Sub

            Public Sub Remove(imageHash As String, fileName As String)
                SyncLock _lock
                    Dim names As List(Of String) = Nothing
                    If Not _byImageHash.TryGetValue(imageHash, names) Then Return
                    names.RemoveAll(Function(n) String.Equals(n, fileName, StringComparison.OrdinalIgnoreCase))
                    If names.Count = 0 Then _byImageHash.Remove(imageHash)
                End SyncLock
            End Sub

            Private Sub EnsureLoadedLocked(folderCachePath As String)
                If _loaded Then Return
                _loaded = True
                If Not Directory.Exists(folderCachePath) Then Return
                Try
                    For Each path In Directory.EnumerateFiles(folderCachePath, "*.jpg", SearchOption.TopDirectoryOnly)
                        Dim fileName = IO.Path.GetFileName(path)
                        ' Der Bild-Hash steht vor dem ersten "_" (siehe cacheFileName in CreateOrUpdate).
                        Dim separator = fileName.IndexOf("_"c)
                        If separator <= 0 Then Continue For
                        Dim hash = fileName.Substring(0, separator)
                        Dim names As List(Of String) = Nothing
                        If Not _byImageHash.TryGetValue(hash, names) Then
                            names = New List(Of String)()
                            _byImageHash(hash) = names
                        End If
                        names.Add(fileName)
                    Next
                Catch ex As Exception
                    ' Ein unvollständiges Verzeichnis kostet höchstens ein paar liegengebliebene Dateien.
                    DiagnosticLogService.LogException("ThumbnailCache.IndexFolder", ex)
                End Try
            End Sub
        End Class

        Private Shared ReadOnly _folderFileIndexes As New ConcurrentDictionary(Of String, FolderFileIndex)()

        ' Ein Ordner mit 5.000 Vorschaubildern kostet gut ein Megabyte an Dateinamen. Wer sich durch ein
        ' ganzes Archiv klickt, sammelt sie sonst bis zum Programmende an. Beim Überschreiten wird
        ' pauschal geleert statt verdrängt: ein weggeworfenes Verzeichnis wird beim nächsten Bedarf neu
        ' eingelesen, mehr passiert nicht.
        Private Const MaxCachedFolderIndexes As Integer = 32

        Private Shared Function GetFolderFileIndex(folderId As String) As FolderFileIndex
            If _folderFileIndexes.Count >= MaxCachedFolderIndexes AndAlso Not _folderFileIndexes.ContainsKey(folderId) Then
                _folderFileIndexes.Clear()
            End If
            Return _folderFileIndexes.GetOrAdd(folderId, Function(id) New FolderFileIndex())
        End Function

        ' Der Wurzel-Index wird aus mehreren Threads fortgeschrieben: Vorschaubild-Threads melden neue
        ' Ordner an, während GetFolderCaches im Hintergrund die Kennzahlen nachträgt. Jedes
        ' Lesen-Ändern-Schreiben läuft deshalb unter diesem Schloss.
        Private Shared ReadOnly _rootIndexLock As New Object()

        Private Class ThumbnailCacheRootIndex
            Public Property Folders As New List(Of ThumbnailCacheFolderIndexEntry)()
        End Class

        Private Class ThumbnailCacheFolderIndexEntry
            Public Property Id As String
            Public Property FolderPath As String
            Public Property LastSeenUtc As DateTime

            ''' Zwischengespeicherte Kennzahlen des Cache-Ordners. StatsStampUtc hält den
            ''' Änderungszeitpunkt des Ordners fest, zu dem sie ermittelt wurden: solange er sich nicht
            ''' bewegt hat, wurde keine Datei angelegt oder gelöscht und die Zahlen gelten weiter.
            ''' Ein einziger Verzeichnis-Stat ersetzt so das Abklappern jeder Vorschaudatei.
            Public Property ThumbnailCount As Integer = -1
            Public Property SizeBytes As Long = 0
            Public Property StatsStampUtc As DateTime = DateTime.MinValue
        End Class

        Private Shared Sub GetCachedSettings(ByRef enabled As Boolean, ByRef quality As Integer)
            If Environment.TickCount64 > Volatile.Read(_settingsCacheExpiry) Then
                Dim s = AppSettingsService.Load()
                _cachedEnabled = s.ThumbnailCacheEnabled
                _cachedQuality = AppSettingsService.NormalizeThumbnailQuality(s.ThumbnailQuality)
                _cachedDevelopRawThumbnails = s.DevelopRawThumbnails
                _cachedHighResolution = s.ThumbnailHighResolution
                Volatile.Write(_cachedLimitBytes, LimitBytesFromGigabytes(s.ThumbnailCacheLimitGigabytes))
                Volatile.Write(_settingsCacheExpiry, Environment.TickCount64 + 10_000L)
            End If
            enabled = _cachedEnabled
            quality = _cachedQuality
        End Sub

        ''' <summary>Ob entwickelte RAW-Thumbnails aktiv sind (gecacht wie enabled/quality).</summary>
        Private Shared Function DevelopRawThumbnailsActive() As Boolean
            Dim e As Boolean, q As Integer
            GetCachedSettings(e, q)
            Return _cachedDevelopRawThumbnails
        End Function

        ''' <summary>Wird die Kachel DIESER Datei entwickelt? Ja, wenn die Einstellung an ist, oder
        ''' wenn die .fpxmp es verlangt (RawSidecarService.ShowsDevelopedThumbnail): sie fuehrt die
        ''' Datei als bearbeitet, oder sie traegt den Vermerk, den der Stapel "Anpassungen anwenden"
        ''' setzt. Eine Bearbeitung soll in der Galerie zu sehen sein, nicht die Vorschau der
        ''' Kamera. Dieselbe Frage fuer Schluessel und Schreibweg, sonst suchte der Leser eine
        ''' Kachel, die der Schreiber nie anlegt.</summary>
        Private Shared Function DevelopsThumbnail(filePath As String) As Boolean
            ' Eine zusaetzliche Variante wird immer entwickelt gezeigt: die Vorschau der Kamera
            ' saehe fuer alle Varianten einer Aufnahme gleich aus.
            If AmbientVariantId.Length > 0 Then Return True
            Return DevelopRawThumbnailsActive() OrElse RawSidecarService.ShowsDevelopedThumbnail(filePath)
        End Function

        ''' <summary>Fassung der RAW-Basisstufe fuer entwickelte Kacheln. Erhoehen, wenn sich die
        ''' Entwicklung einer RAW aendert, ohne dass Datei oder Rezept sich aendern; nur die
        ''' entwickelten RAW-Kacheln werden dann neu gerechnet, nicht der ganze Bestand wie bei
        ''' CacheFormatVersion. 2 seit der Daempfung der Tiefen nach Kameragenerationen, 3 seit den
        ''' zwei Kameramatrizen.</summary>
        Private Const DevelopedRawBaseVersion As Integer = 3

        ''' <summary>Wird die Kachel dieser Datei aus Quelle und Rezept GERECHNET, obwohl sie keine RAW
        ''' ist? Ja fuer jedes andere Rezeptformat (JPG, PNG, TIFF, HEIC, PSD ...) mit einer .fpxmp
        ''' daneben, ohne Einstellung: das Rezept ist die Bearbeitung, und ohne sie zeigte die Kachel
        ''' ein anderes Bild als Betrachter und Editor.</summary>
        Private Shared Function RendersRecipeTile(filePath As String) As Boolean
            If _knownWithoutRecipe Then Return False
            Return Not RawPreviewService.IsSupportedRaw(filePath) AndAlso RawSidecarService.HasRecipeBeside(filePath)
        End Function

        ''' <summary>Die Kachel einer Nicht-RAW mit Rezept als fertiges Bild: die Quelle in
        ''' Kachelgroesse, dann durch die Kette (ImageProcessor.RenderPreviewBitmap). Voll orientiert
        ''' und mit der Geometrie des Rezepts, also wie die entwickelte RAW-Kachel ohne erneute Drehung
        ''' zu schreiben. Besitz beim Aufrufer. Nothing, wenn das Rezept nicht lesbar ist: dann gilt
        ''' der gewoehnliche Weg.
        '''
        ''' DERSELBE WEG WIE DIE VORSCHAU DER MOBILEN SEITE: JPEG und WebP kommen gleich im Decoder
        ''' verkleinert (DecodeOrientedReduced, mindestens auf die Arbeitsgroesse), das Ergebnis geht
        ''' als Bitmap weiter. Vorher wurde die Datei ganz dekodiert, das Ergebnis als PNG kodiert und
        ''' sofort wieder gelesen; bei einem Foto mit 40 Megapixeln war das ein Vielfaches der Zeit
        ''' und des Speichers. Der Kachelname blieb dabei gleich: so entstandene Kacheln gelten
        ''' weiter, neue weichen von ihnen nur im feinen Detail ab, weil der Decoder anders
        ''' verkleinert als der volle Weg.</summary>
        Private Shared Function TryRenderRecipeSource(filePath As String, width As Integer) As SKBitmap
            Dim adj = RawSidecarService.TryRead(filePath)
            If adj Is Nothing Then Return Nothing
            Try
                Return ImageProcessor.RenderPreviewBitmap(filePath, adj, width)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Teil des Cache-Dateinamens für die ENTWICKELTE RAW-Vorschau: leer, solange die Option
        ''' aus ist oder keine .fpxmp existiert (dann gilt der eingebettete-JPG-Schlüssel unverändert).
        ''' Sonst der Zeitstempel der .fpxmp - so baut jede Bearbeitung (die die .fpxmp neu schreibt) die
        ''' Kachel neu, ohne alte Kacheln zu entwerten. Die Fassung des Objektivabgleichs
        ''' (LensDataService.MatchingRevision) gehoert dazu: eine neue Regel kann einer Datei ein
        ''' anderes Profil geben, ohne dass Datei oder Rezept sich aendern.</summary>
        Private Shared Function DevelopedThumbnailSuffix(filePath As String) As String
            If _knownWithoutRecipe Then Return ""
            If RendersRecipeTile(filePath) Then
                ' Nicht-RAW mit Rezept: immer gerechnet, eine Kameravorschau gibt es dort nicht. Der
                ' Zeitstempel der .fpxmp gehoert in den Namen, sonst bliebe die Kachel nach einer
                ' Aenderung am Rezept stehen; die Datei selbst aendert sich dabei ja nicht.
                Try
                    Return "_rec" & File.GetLastWriteTimeUtc(RawSidecarService.SidecarPathFor(filePath)).Ticks.ToString(Globalization.CultureInfo.InvariantCulture)
                Catch
                    Return ""
                End Try
            End If
            If Not RawPreviewService.IsSupportedRaw(filePath) OrElse Not RawSidecarService.Exists(filePath) Then Return ""
            If Not DevelopsThumbnail(filePath) Then Return ""
            Try
                Return "_dev" & File.GetLastWriteTimeUtc(RawSidecarService.SidecarPathFor(filePath)).Ticks.ToString(Globalization.CultureInfo.InvariantCulture) &
                       If(DevelopedRawBaseVersion = 1, "", $"_b{DevelopedRawBaseVersion}") &
                       If(LensDataService.MatchingRevision = 0, "", $"_m{LensDataService.MatchingRevision}") &
                       If(AmbientVariantId.Length = 0, "", "_ver" & AmbientVariantId)
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Entwickelte RAW-Vorschau als fertiges Bild (halb aufgeloester LibRaw-Decode +
        ''' .fpxmp-Rezept, auf Kachelbreite herunterskaliert). Besitz beim Aufrufer. Nothing, wenn die
        ''' Option aus ist, keine .fpxmp existiert oder die Datei nicht entwickelt werden kann
        ''' (RawDecodeService.CanDevelop: LibRaw fehlt, bei linearem Licht dessen Leser) - dann gilt
        ''' der eingebettete-JPG-Weg. Das Ergebnis ist bereits voll orientiert und trägt die
        ''' Rezept-Geometrie; es darf NICHT über DecodeCorrectedAndResize erneut gedreht werden.
        '''
        ''' Dieselben Bildpunkte wie der fruehere Weg ueber einen PNG-Strom (RenderPngStream, danach
        ''' gelesen), nur ohne ihn: siehe <see cref="AsAfterPngRoundTrip"/>.</summary>
        Private Shared Function TryRenderDevelopedRawSource(filePath As String, width As Integer) As SKBitmap
            If RendersRecipeTile(filePath) Then Return TryRenderRecipeSource(filePath, width)
            If Not RawPreviewService.IsSupportedRaw(filePath) OrElse Not RawDecodeService.CanDevelop(filePath) Then Return Nothing
            If Not DevelopsThumbnail(filePath) Then Return Nothing
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            If adj Is Nothing Then Return Nothing
            Try
                Dim developed = AsAfterPngRoundTrip(
                    ImageProcessor.RenderPreviewBitmap(filePath, adj, width, preferReducedRawDecode:=True))
                If developed IsNot Nothing Then NoteRawSource(RawSourceDevelopedWithRecipe)
                Return developed
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Das Bild so, wie es aus einem PNG-Rundweg (kodieren mit PngPurpose.Stored, mit
        ''' Skia wieder lesen) zurueckkaeme. Uebernimmt den Besitz von <paramref name="bitmap"/>.
        '''
        ''' DER RUNDWEG LAEUFT NUR, WO ER ETWAS AENDERT. Ein deckendes Bild in 8 Bit kommt aus ihm mit
        ''' denselben Werten zurueck und geht deshalb direkt weiter; das ist der Normalfall einer
        ''' entwickelten RAW. Mit Durchsichtigem wandelt PNG vormultipliziert nach gerade und zurueck,
        ''' einzelne Werte koennen dabei um eine Stufe wandern, und eine andere Tiefe kaeme in einem
        ''' anderen Farbtyp zurueck: dort laeuft er wie bisher. Wie RenderForLayeredExport im
        ''' Ebenen-Export, nur dass hier die Deckung gezaehlt wird statt der Alpha-Art: die Kette
        ''' liefert auch ein deckendes Bild meist als vormultipliziert.</summary>
        Private Shared Function AsAfterPngRoundTrip(bitmap As SKBitmap) As SKBitmap
            If bitmap Is Nothing Then Return Nothing
            If bitmap.ColorType = SKColorType.Bgra8888 OrElse bitmap.ColorType = SKColorType.Rgba8888 Then
                Dim transparent = True
                If bitmap.AlphaType = SKAlphaType.Opaque Then
                    transparent = False
                Else
                    Using pixmap = bitmap.PeekPixels()
                        If pixmap IsNot Nothing Then transparent = StripEncoding.HasTransparency(pixmap, deep:=False)
                    End Using
                End If
                If Not transparent Then Return bitmap
            End If
            Try
                Using stream = PngEncoder.EncodeToStream(bitmap, PngPurpose.Stored)
                    If stream Is Nothing Then Return Nothing
                    Return SKBitmap.Decode(stream)
                End Using
            Finally
                bitmap.Dispose()
            End Try
        End Function

        ' Woher das Bild einer RAW zuletzt kam, je Faden. Nur fuer das Diagnoseprotokoll des
        ' Katalogindex (siehe CatalogIndexTimings): eine eingebettete Vorschau kostet Millisekunden,
        ' eine Entwicklung ein Vielfaches, und von aussen sieht man den Unterschied nicht. JE FADEN,
        ' weil Galerie und Index gleichzeitig Kacheln anlegen koennen; der Index laeuft auf einem
        ' einzigen Faden, und Schleuse wie Bilderkennung bleiben auf dem des Aufrufers.
        <ThreadStatic> Private Shared _lastRawSource As String

        Friend Const RawSourceEmbeddedLibRaw As String = "embedded (LibRaw)"
        Friend Const RawSourceEmbeddedScanner As String = "embedded (scan)"
        Friend Const RawSourceDevelopedWithRecipe As String = "developed with recipe"
        Friend Const RawSourceSmallPreview As String = "small preview"
        ''' Die Bilderkennung las die schon vorhandene Kachel einer entwickelten RAW.
        Friend Const RawSourceDevelopedTile As String = "developed tile"

        Private Shared Sub NoteRawSource(source As String)
            _lastRawSource = source
        End Sub

        ''' <summary>Warum die dritte Stufe entwickeln musste, aus der groessten Vorschau der beiden
        ''' ersten Stufen (-1 keine, 0 nicht lesbar). Die zu kleine Vorschau mit ihrer laengeren
        ''' Kante: die ist je Kameramodell fest, im Protokoll entsteht also eine Gruppe je Modell.</summary>
        Private Shared Function DevelopedReason(longSide As Integer) As String
            If longSide < 0 Then Return "developed, no preview"
            If longSide = 0 Then Return "developed, preview not readable"
            Return $"developed, preview too small ({longSide} px)"
        End Function

        ''' <summary>Woher das Bild der letzten RAW auf diesem Faden kam, und vergisst es. Nothing,
        ''' wenn seit dem letzten Aufruf keine RAW gelesen wurde.</summary>
        Friend Shared Function TakeLastRawSource() As String
            Dim source = _lastRawSource
            _lastRawSource = Nothing
            Return source
        End Function

        ''' <summary>Schreibt ein bereits entwickeltes und orientiertes Bild als JPEG-Kachel - OHNE
        ''' weitere Orientierung/Sidecar-Drehung (die steckt schon im Rezept). Das Bild ist schon sRGB.
        ''' Besitz bleibt beim Aufrufer.</summary>
        Private Shared Function WriteDevelopedCacheFile(developed As SKBitmap, cachePath As String, quality As Integer, width As Integer, isStillWanted As Func(Of Boolean)) As Boolean
            If isStillWanted IsNot Nothing AndAlso Not isStillWanted() Then Return False
            Return WriteCacheBitmap(developed, Nothing, cachePath, quality, width)
        End Function

        ''' <summary>Verkleinert ein schon aufrechtes Bild auf Kachelbreite und legt es als JPEG ab.
        ''' Mit <paramref name="sourceProfile"/> wird die Kachel nach sRGB gewandelt (Nothing: das
        ''' Bild ist schon sRGB, die Wandlung entfaellt).</summary>
        Private Shared Function WriteCacheBitmap(bmp As SKBitmap, sourceProfile As SKColorSpace, cachePath As String, quality As Integer, width As Integer) As Boolean
            Dim targetWidth = Math.Min(width, bmp.Width)
            Dim scale = targetWidth / CDbl(bmp.Width)
            Dim targetHeight = Math.Max(1, CInt(Math.Round(bmp.Height * scale)))
            Using resized = ImageProcessor.ResizeFast(bmp, New SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul), SamplingMedium)
                If resized Is Nothing Then Return False
                ' Die verkleinerte Fassung traegt kein Profil mehr, deshalb wird es mitgegeben.
                Dim managed = ColorManagementService.ToSrgb(resized, sourceProfile)
                Try
                    Using image = SKImage.FromBitmap(managed)
                        Using data = image.Encode(SKEncodedImageFormat.Jpeg, quality)
                            If data Is Nothing Then Return False
                            WriteTileAtomic(data, cachePath)
                        End Using
                    End Using
                Finally
                    If Not Object.ReferenceEquals(managed, resized) Then managed.Dispose()
                End Try
            End Using
            Return True
        End Function

        Public Shared Sub InvalidateSettingsCache()
            Volatile.Write(_settingsCacheExpiry, 0L)
        End Sub

        Public Shared Function LoadOrCreate(filePath As String, lastWriteTime As DateTime, fileSize As Long, Optional cancellationToken As CancellationToken = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing) As Bitmap
            Dim isExact As Boolean = False
            Dim cached = LoadCached(filePath, lastWriteTime, fileSize, False, isExact, cancellationToken, cacheScopeId, cacheScopeName)
            If cached IsNot Nothing Then Return cached
            Return CreateOrUpdate(filePath, lastWriteTime, fileSize, cancellationToken, cacheScopeId, cacheScopeName)
        End Function

        ''' <summary>Die Kennung der zusaetzlichen Variante, deren Kachel dieser Faden gerade liest
        ''' oder schreibt; leer fuer die Standardvariante. Die Einstiege <see cref="LoadCached"/> und
        ''' <see cref="CreateOrUpdate"/> nehmen statt eines Pfades auch den Schluessel einer Variante
        ''' (VariantKey) und merken sie hier, solange ihr Aufruf laeuft: alle Wege darunter rechnen
        ''' auf demselben Faden und fragen an drei Stellen danach (Name der Kachel, Drehung, Rezept),
        ''' statt dass jede Funktion dazwischen einen weiteren Parameter durchreicht.</summary>
        <ThreadStatic>
        Private Shared _ambientVariantId As String

        Private Shared ReadOnly Property AmbientVariantId As String
            Get
                Return If(_ambientVariantId, "")
            End Get
        End Property

        ''' <summary>Der Aufrufer weiss schon, dass neben der Datei keine .fpxmp liegt: der Name der
        ''' Kachel wird dann ohne Blick auf die Platte gebildet. Je Faden und nur waehrend
        ''' <see cref="LoadCached"/> und <see cref="CurrentTileName"/>. NIE BEIM SCHREIBEN: dort wird
        ''' immer gefragt.</summary>
        <ThreadStatic>
        Private Shared _knownWithoutRecipe As Boolean

        ''' <summary>Der Name der Kachel, die der letzte Aufruf von <see cref="LoadCached"/> oder
        ''' <see cref="CreateOrUpdate"/> auf diesem Faden geliefert hat. Nothing, wenn das Bild keine
        ''' gueltige Kachel ist (veraltet, ohne Speicher gerechnet).</summary>
        <ThreadStatic>
        Private Shared _lastTileName As String

        ''' <summary>Liefert <see cref="_lastTileName"/> und vergisst ihn.</summary>
        Friend Shared Function TakeLastTileName() As String
            Dim name = _lastTileName
            _lastTileName = Nothing
            Return name
        End Function

        ''' <summary>Der Name, den die Kachel dieser Datei JETZT haben muss, oder "", wenn es fuer sie
        ''' keine gibt. Wer ein Bild behalten hat, vergleicht damit, ob es noch gilt: im Namen steckt
        ''' alles, was darueber entscheidet (<see cref="BuildCacheFileName"/>).</summary>
        Friend Shared Function CurrentTileName(key As String, lastWriteTime As DateTime, fileSize As Long,
                                               knownWithoutRecipe As Boolean) As String
            Dim previousKnown = _knownWithoutRecipe
            _knownWithoutRecipe = knownWithoutRecipe
            Try
                Return WithVariantOf(key,
                    Function(file)
                        If String.IsNullOrEmpty(file) OrElse ShouldSkipCache(file) Then Return ""
                        Dim enabled As Boolean
                        Dim quality As Integer
                        GetCachedSettings(enabled, quality)
                        If Not enabled Then Return ""
                        Return BuildCacheFileName(file, ImageHashFor(file), lastWriteTime, fileSize, quality, CurrentCacheWidth())
                    End Function)
            Finally
                _knownWithoutRecipe = previousKnown
            End Try
        End Function

        ''' <summary>Muss die Kachel dieser Datei erst gerechnet werden, oder liegt sie schon im
        ''' Speicher? Nur fuer die Anzeige, wie viele noch entstehen: gefragt wird allein das
        ''' Namensverzeichnis des oertlichen Cache-Ordners, nie die Quelle oder ihre Begleitdatei. Eine
        ''' Kachel, die nur wegen ihres Rezepts veraltet ist, gilt hier deshalb als vorhanden; das
        ''' merkt erst der Lader. <paramref name="lastWriteTime"/> ohne Wert: Dateidaten unbekannt,
        ''' dann zaehlt jede Kachel des Bildes.</summary>
        Friend Shared Function NeedsBuild(key As String, lastWriteTime As DateTime?, fileSize As Long,
                                          cacheScopeId As String) As Boolean
            Return WithVariantOf(key,
                Function(file)
                    If String.IsNullOrEmpty(file) Then Return False
                    If ShouldSkipCache(file) Then Return True
                    Dim enabled As Boolean
                    Dim quality As Integer
                    GetCachedSettings(enabled, quality)
                    If Not enabled Then Return True
                    Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(file), cacheScopeId)
                    Dim imageHash = ImageHashFor(file)
                    Dim names = GetFolderFileIndex(folderId).GetNames(GetFolderCachePathById(folderId), imageHash)
                    If Not lastWriteTime.HasValue Then Return names.Count = 0
                    Dim start = $"{imageHash}_{lastWriteTime.Value.ToUniversalTime().Ticks}_{fileSize}_q{quality}_w{CurrentCacheWidth()}_"
                    Dim ending = $"_v{CacheFormatVersion}.jpg"
                    Return Not names.Any(Function(n) n.StartsWith(start, StringComparison.OrdinalIgnoreCase) AndAlso
                                                     n.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
                End Function)
        End Function

        ''' <summary>Der Namensanfang aller Kacheln eines Bildes. Fuer eine zusaetzliche Variante ein
        ''' eigener: sonst raeumte die Kachel der einen Variante die der anderen als veraltet weg,
        ''' und eine noch fehlende zeigte solange die der Nachbarvariante.</summary>
        Private Shared Function ImageHashFor(filePath As String) As String
            Return HashText(VariantKey.Make(NormalizePath(filePath), AmbientVariantId))
        End Function

        ''' <summary>Die Kachel aus dem Speicher; <paramref name="filePath"/> darf der Schluessel
        ''' einer zusaetzlichen Variante sein. <paramref name="knownWithoutRecipe"/>: der Aufrufer
        ''' weiss, dass keine .fpxmp daneben liegt.</summary>
        Public Shared Function LoadCached(filePath As String,
                                          lastWriteTime As DateTime,
                                          fileSize As Long,
                                          allowStale As Boolean,
                                          ByRef isExact As Boolean,
                                          Optional cancellationToken As CancellationToken = Nothing,
                                          Optional cacheScopeId As String = Nothing,
                                          Optional cacheScopeName As String = Nothing,
                                          Optional knownWithoutRecipe As Boolean = False) As Bitmap
            Dim previous = _ambientVariantId
            Dim previousKnown = _knownWithoutRecipe
            _lastTileName = Nothing
            Try
                Dim variantId As String = Nothing
                Dim file = VariantKey.Split(filePath, variantId)
                _ambientVariantId = variantId
                _knownWithoutRecipe = knownWithoutRecipe
                Return LoadCachedCore(file, lastWriteTime, fileSize, allowStale, isExact, cancellationToken, cacheScopeId, cacheScopeName)
            Finally
                _ambientVariantId = previous
                _knownWithoutRecipe = previousKnown
            End Try
        End Function

        ''' <summary>Die Kachel neu rechnen und ablegen; <paramref name="filePath"/> darf der
        ''' Schluessel einer zusaetzlichen Variante sein.</summary>
        Public Shared Function CreateOrUpdate(filePath As String, lastWriteTime As DateTime, fileSize As Long, Optional cancellationToken As CancellationToken = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional isStillWanted As Func(Of Boolean) = Nothing) As Bitmap
            Dim previous = _ambientVariantId
            _lastTileName = Nothing
            Try
                Dim variantId As String = Nothing
                Dim file = VariantKey.Split(filePath, variantId)
                _ambientVariantId = variantId
                Return CreateOrUpdateCore(file, lastWriteTime, fileSize, cancellationToken, cacheScopeId, cacheScopeName, isStillWanted)
            Finally
                _ambientVariantId = previous
            End Try
        End Function

        ' SVG/GIF/ICO-Quelldateien sind selbst schon winzig - das Dekodieren kostet kaum mehr als
        ' der Cache-Datei-Zugriff, daher lohnt sich für sie kein Thumbnail-Cache-Eintrag.
        Private Shared ReadOnly UncachedExtensions As String() = {".svg", ".gif", ".ico", ".cur", ".wbmp"}

        ''' <summary>Das Systemtemp-Verzeichnis, einmal kanonisch aufgeloest.</summary>
        Private Shared ReadOnly TempRoot As String = PathIdentity.Normalize(IO.Path.GetTempPath())

        ''' <summary>Liegt die Datei im Temp-Verzeichnis? Dann ist sie fluechtig, und ein Cache auf
        ''' der Platte waere per Definition Muell: die Datei ist beim naechsten Start weg, der
        ''' Cache-Ordner bleibt.
        '''
        ''' Konkreter Anlass: jedes NEUE Bild im Editor legt sich unter
        ''' "/tmp/FerrumPix/NewDocument/&lt;guid&gt;" an - also ein eigener Ordner je Bild. Der
        ''' Thumbnail-Cache registrierte jeden davon, und die Einstellungen fuellten sich mit
        ''' Cache-Ordnern, die auf laengst geloeschte Verzeichnisse zeigen. Betrifft genauso die
        ''' entpackten .fpx-Buendel, die Immich-Stapelkopien und die Druck-Zwischendateien.</summary>
        Private Shared Function IsTemporaryPath(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) OrElse TempRoot.Length = 0 Then Return False
            Return PathIdentity.IsAncestorOrSelf(TempRoot, filePath)
        End Function

        Private Shared Function ShouldSkipCache(filePath As String) As Boolean
            If UncachedExtensions.Contains(IO.Path.GetExtension(filePath).ToLowerInvariant()) Then Return True
            ' Nie eine Kachel von einer Kachel: was im Datenordner liegt, auch im Speicher selbst,
            ' bekommt keinen Eintrag (FileOperationPolicy.IsInDataFolder). Sonst wuechse der
            ' Speicher mit jedem Blick auf sich selbst um einen Ordner.
            If FileOperationPolicy.IsInDataFolder(filePath) Then Return True
            Return IsTemporaryPath(filePath)
        End Function

        ''' <summary>Der Dateiname einer zwischengespeicherten Kachel.
        '''
        ''' EINE Stelle fuer alle drei Wege - Lesen, Schreiben und das Vorabsichern des Index. Der
        ''' Name IST der Gueltigkeitsvergleich: Aenderungszeit, Groesse, Qualitaet, Breite, Drehung
        ''' aus der Beistelldatei, entwickelte RAW-Fassung und die Fassung des Cache-Formats stecken
        ''' alle darin. Zwei Fassungen davon haetten Kacheln erzeugt, die der Leser nie findet -
        ''' der Index haette dann bei jedem Lauf alles neu geschrieben, und die Galerie haette
        ''' trotzdem nichts davon gehabt.</summary>
        Private Shared Function BuildCacheFileName(filePath As String, imageHash As String,
                                                   lastWriteTime As DateTime, fileSize As Long,
                                                   quality As Integer, width As Integer) As String
            Dim lastWriteTicksUtc = lastWriteTime.ToUniversalTime().Ticks
            Dim developedSuffix = DevelopedThumbnailSuffix(filePath)
            Return $"{imageHash}_{lastWriteTicksUtc}_{fileSize}_q{quality}_w{width}" &
                   $"{SidecarRotationSuffix(filePath)}{developedSuffix}{ChdkTileSuffix(filePath, developedSuffix)}" &
                   $"{HighlightColorTileSuffix(filePath, developedSuffix)}{CameraVignettingTileSuffix(filePath, developedSuffix)}{CameraProfileTileSuffix(filePath, developedSuffix)}{SaturationTileSuffix(filePath, developedSuffix)}{StructureTileSuffix(filePath, developedSuffix)}" &
                   $"{LiftedRecipeTileSuffix(filePath, developedSuffix)}" &
                   $"{StartValuesTileSuffix(filePath, developedSuffix)}" &
                   $"{CameraAspectTileSuffix(filePath, developedSuffix)}" &
                   $"{DemosaicSuffix(filePath)}{TiffTileSuffix(filePath)}{HdrStillTileSuffix(filePath)}{VideoTileSuffix(filePath)}_v{CacheFormatVersion}.jpg"
        End Function

        ''' <summary>Teil des Namens nur fuer ein TIFF, das gestuerzt in der Datei steht oder
        ''' Transparenz nennt: seine Kachel lag gespiegelt statt gedreht bzw. hatte dunkle Raender,
        ''' solange der Leser beides nicht aufloeste, und an der Datei aendert sich dadurch nichts.
        ''' Ohne diesen Teil bliebe die alte Kachel stehen. Jedes andere TIFF behaelt seinen Namen.</summary>
        Private Shared Function TiffTileSuffix(filePath As String) As String
            Return If(TiffPreviewService.HasTurnedPageOrAlpha(filePath), "_tif1", "")
        End Function

        ''' <summary>Teil des Namens nur fuer ein HEIF, AVIF oder JPEG XL mit PQ- oder HLG-Kurve, dessen Kachel
        ''' gewandelt entsteht (HdrStillToneMapping): ohne Bearbeitung oder mit einer in der aktuellen Fassung
        ''' (ImageAdjustments.HdrStillVersion). An der Datei hat sich nichts geaendert, ohne diesen Teil bliebe die
        ''' flache Kachel stehen. Eine Bearbeitung von vorher und jede andere Datei behalten ihren Namen.</summary>
        Private Shared Function HdrStillTileSuffix(filePath As String) As String
            If Not HdrStillToneMapping.IsHdrStill(filePath) Then Return ""
            If RendersRecipeTile(filePath) Then
                Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
                If adj IsNot Nothing AndAlso adj.HdrStillVersion = ImageAdjustments.SupersededHdrStillVersion Then Return ""
            End If
            Return "_hdr" & ImageAdjustments.CurrentHdrStillVersion.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Teil des Namens nur fuer eine CHDK-DNG oder Telefon-DNG, deren Kachel in der aktuellen Fassung
        ''' ihrer Entwicklung entsteht (ImageAdjustments.CurrentChdkDevelopmentVersion): OHNE Rezept
        ''' (die eingebettete Vorschau misst 128x96, die Kachel wird also entwickelt,
        ''' RawDecodeService.TryRenderPreviewBitmap) oder mit einem Rezept, das gelesen die aktuelle
        ''' Fassung traegt. Das gilt auch fuer eine Begleitdatei von vorher, die nur Sterne oder
        ''' Stichwoerter traegt (RawSidecarService.ApplyChdkVersionOnRead): ihr Zeitstempel im Namen
        ''' aendert sich dabei nicht, ohne diesen Teil bliebe ihre alte Kachel stehen. Die Bearbeitung einer Telefon-DNG
        ''' in der alten Fassung und jede andere Datei behalten ihren Namen.</summary>
        Private Shared Function ChdkTileSuffix(filePath As String, developedSuffix As String) As String
            If Not RawPreviewService.IsSupportedRaw(filePath) OrElse Not RawDecodeService.HasDevelopmentVersion(filePath) Then Return ""
            If Not String.IsNullOrEmpty(developedSuffix) Then
                Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
                If adj Is Nothing OrElse adj.ChdkDevelopmentVersion < ImageAdjustments.CurrentChdkDevelopmentVersion Then Return ""
            End If
            Return "_chdk" & ImageAdjustments.CurrentChdkDevelopmentVersion.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Teil des Namens fuer eine entwickelte Kachel einer RAW, deren Rezept die Farbe
        ''' heller Flaechen in einer Fassung ueber 0 traegt (ImageAdjustments.HighlightColorVersion).
        ''' Eine Begleitdatei ohne Bearbeitung bekommt beim Lesen die aktuelle Fassung, ohne dass sich
        ''' ihr Zeitstempel aendert; ohne diesen Teil bliebe ihre alte Kachel stehen. Fassung 0 und
        ''' jede nicht entwickelte Kachel behalten ihren Namen.</summary>
        Private Shared Function HighlightColorTileSuffix(filePath As String, developedSuffix As String) As String
            ' Ohne aktuelle Fassung ueber 0 kann keine Begleitdatei beim Lesen eine bekommen; dann
            ' unterscheidet der Zeitstempel im Namen schon jede gespeicherte.
            If ImageAdjustments.CurrentHighlightColorVersion <= 0 Then Return ""
            If String.IsNullOrEmpty(developedSuffix) OrElse Not RawPreviewService.IsSupportedRaw(filePath) Then Return ""
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            If adj Is Nothing OrElse adj.HighlightColorVersion <= 0 Then Return ""
            Return "_hc" & adj.HighlightColorVersion.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Teil des Namens fuer eine entwickelte Kachel einer CR3, deren Rezept den Randabfall aus
        ''' den Kameradaten nimmt, oder eines Telefons, dessen Rezept den heutigen Objektivabgleich
        ''' nimmt, oder einer Aufnahme im Crop-Modus (ImageAdjustments.CameraVignettingVersion), aus demselben Grund wie
        ''' <see cref="HighlightColorTileSuffix"/>. Jede andere Kachel behaelt ihren Namen.</summary>
        Private Shared Function CameraVignettingTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) Then Return ""
            ' Erst das Rezept: steht dort 0, muss die Aufnahme nicht gelesen werden.
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            If adj Is Nothing OrElse adj.CameraVignettingVersion <= 0 Then Return ""
            If ImageAdjustments.CameraVignettingVersionForNewRecipe(filePath) = 0 Then Return ""
            Return "_cv" & adj.CameraVignettingVersion.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Teil des Namens fuer eine gerechnete Kachel, deren Rezept beim Lesen aus einer
        ''' abgeloesten Fassung gehoben wird (ImageAdjustments.LiftSupersededVersions). Der Zeitstempel
        ''' der Begleitdatei aendert sich dabei nicht; ohne diesen Teil bliebe die Kachel der alten
        ''' Rechnung stehen. Jedes andere Rezept behaelt seinen Namen, ebenso das gehobene, sobald es neu
        ''' gespeichert ist.</summary>
        Private Shared Function LiftedRecipeTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) Then Return ""
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            Return If(adj IsNot Nothing AndAlso adj.SupersededVersionLifted, "_lift1", "")
        End Function

        ''' <summary>Teil des Namens fuer eine entwickelte Kachel einer RAW, deren Begleitdatei kein Rezept
        ''' traegt, nur Sterne oder andere Metadaten (RawSidecarService.DevelopsWithStartValues): ein
        ''' Fingerabdruck der Startwerte, mit denen sie entwickelt wird. Die kommen aus Kameratabelle und
        ''' Einstellungen und aendern sich, ohne dass sich der Zeitstempel der Begleitdatei aendert; ohne
        ''' diesen Teil bliebe die alte Kachel stehen. Jede Kachel mit Rezept behaelt ihren Namen.</summary>
        Private Shared Function StartValuesTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) Then Return ""
            Dim key = VariantKey.Make(filePath, AmbientVariantId)
            If Not RawSidecarService.DevelopsWithStartValues(key) Then Return ""
            Dim adj = RawSidecarService.TryRead(key)
            If adj Is Nothing Then Return ""
            Dim digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(FpxService.SerializeAdjustments(adj)))
            Return "_sv" & Convert.ToHexString(digest, 0, 4).ToLowerInvariant()
        End Function

        ''' <summary>Teil des Namens fuer eine entwickelte Kachel einer RAW, deren Rezept ein
        ''' Kameraprofil traegt: der Fingerabdruck des Profils, mit dem sie entwickelt wird, oder
        ''' "fehlt". Kommt ein fehlendes Profil in den Ordner oder aendert es sich, aendert sich der
        ''' Zeitstempel der Begleitdatei nicht; ohne diesen Teil bliebe die alte Kachel stehen. Ohne
        ''' Profil bleibt der Name, wie er war.</summary>
        Private Shared Function CameraProfileTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) OrElse Not RawPreviewService.IsSupportedRaw(filePath) Then Return ""
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            If adj Is Nothing OrElse String.IsNullOrWhiteSpace(adj.CameraProfile) Then Return ""
            Dim stage = RawDecodeService.CameraProfileStageOf(ImageProcessor.LensChoiceFrom(adj), filePath)
            If stage Is Nothing OrElse stage.Digest.Length < 12 Then Return "_dcpmissing"
            ' Eine fremde Entwicklung bekommt die aktuelle Fassung der Farbtabellen beim Lesen
            ' (ImageAdjustments.ProfileTableOrderVersion), ohne dass sich ein Zeitstempel aendert.
            Dim order = If(adj.EffectiveProfileTableOrder(), 0)
            Return "_dcp" & stage.Digest.Substring(0, 12) &
                   If(order > 0, "_pt" & order.ToString(Globalization.CultureInfo.InvariantCulture), "")
        End Function

        ''' <summary>Teil des Namens fuer eine aus dem Rezept gerechnete Kachel, RAW oder fertiges Bild,
        ''' deren Saettigung in einer Fassung ueber 0 rechnet (ImageAdjustments.SaturationVersion): eine
        ''' fremde Entwicklung bekommt die aktuelle beim Lesen, ohne dass sich ein Zeitstempel aendert.
        ''' Jede andere Kachel behaelt ihren Namen.</summary>
        Private Shared Function SaturationTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) Then Return ""
            Dim version = If(ImageAdjustments.SaturationVersionOfImage(RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))), 0)
            Return If(version > 0, "_sat" & version.ToString(Globalization.CultureInfo.InvariantCulture), "")
        End Function

        ''' <summary>Dasselbe fuer die Struktur (ImageAdjustments.StructureVersion).</summary>
        Private Shared Function StructureTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) OrElse Not RawPreviewService.IsSupportedRaw(filePath) Then Return ""
            Dim version = If(ImageAdjustments.StructureVersionOfImage(RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))), 0)
            Return If(version > 0, "_str" & version.ToString(Globalization.CultureInfo.InvariantCulture), "")
        End Function

        ''' <summary>Teil des Namens fuer eine entwickelte Kachel einer ORF, die auf das Seitenverhaeltnis
        ''' der Kamera geschnitten wird. Bis dieses Format bei Olympus gelesen wurde, zeigte sie den
        ''' ganzen Sensor, und weder Datei noch Begleitdatei aendern sich dadurch; ohne diesen Teil
        ''' bliebe die alte Kachel stehen. Ein Rezept, das seinen ganzen Rahmen behaelt
        ''' (RawSidecarService.KeepFullFrameOfEarlierRecipe), und jede Aufnahme im Format des Sensors
        ''' behalten ihren Namen.</summary>
        Private Shared Function CameraAspectTileSuffix(filePath As String, developedSuffix As String) As String
            If String.IsNullOrEmpty(developedSuffix) OrElse Not RawDecodeService.HasOlympusRawName(filePath) Then Return ""
            Dim adj = RawSidecarService.TryRead(VariantKey.Make(filePath, AmbientVariantId))
            If adj Is Nothing OrElse Not adj.RawCameraAspectCrop Then Return ""
            Return If(RawSidecarService.ShowsCameraAspect(filePath), "_asp1", "")
        End Function

        ''' <summary>Teil des Namens nur fuer Videos: die Fassung des Standbilds
        ''' (<see cref="VideoPreviewService.TileVersion"/>). Aendert sich, welches Bild eines Films
        ''' die Kachel zeigt, werden so nur die Video-Kacheln neu gerechnet; Fotos behalten ihren
        ''' Namen. Die alte Kachel gilt danach als veraltet, die Galerie zeigt sie bis zum Ersatz
        ''' und <see cref="DeleteStaleCacheFiles"/> raeumt sie beim Schreiben weg.</summary>
        Private Shared Function VideoTileSuffix(filePath As String) As String
            If Not VideoPreviewService.IsSupportedVideo(filePath) Then Return ""
            Return "_vid" & VideoPreviewService.TileVersion.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Was ein Lauf von <see cref="EnsureCached"/> ergeben hat.</summary>
        Public Enum ThumbnailCacheOutcome
            ''' <summary>Hier gibt es nichts zwischenzuspeichern: Cache abgeschaltet, fluechtiger
            ''' Pfad, oder ein Format, das ohnehin nicht gecacht wird.</summary>
            Skipped
            ''' <summary>Lag schon da und war aktuell.</summary>
            AlreadyThere
            ''' <summary>Neu geschrieben.</summary>
            Written
            ''' <summary>Nicht lesbar.</summary>
            Failed
        End Enum

        ''' <summary>Sorgt dafuer, dass die Kachel auf der Platte liegt - OHNE sie zu laden.
        '''
        ''' Fuer den Katalogindex: er geht ueber Tausende Dateien und braucht das Bild nicht, er
        ''' will es nur bereitgelegt haben. <see cref="CreateOrUpdate"/> gibt am Ende ein
        ''' Avalonia-Bitmap zurueck, das hier sofort wieder wegzuwerfen waere - ueber einen grossen
        ''' Bestand ist das Dekodieren der gerade geschriebenen JPEG-Datei reine Arbeit fuer nichts.
        '''
        ''' Es wird auch NICHT auf DecodeDirect ausgewichen, wenn kein Cache entsteht: ein Bild
        ''' vollstaendig zu dekodieren und dann wegzuwerfen ist genau das, was der Index nicht tun
        ''' soll.
        '''
        ''' NUR DAS SCHREIBEN geht durch die Decode-Schleuse, das Nachsehen nicht. Bei einem
        ''' unveraenderten Bestand liegt fast jede Kachel schon da; hielte schon der Blick danach
        ''' die Schleuse, stuende das Bild im Betrachter bei jedem Start hinter Tausenden solcher
        ''' Blicke an.</summary>
        Public Shared Function EnsureCached(filePath As String,
                                            lastWriteTime As DateTime,
                                            fileSize As Long,
                                            Optional cancellationToken As CancellationToken = Nothing) As ThumbnailCacheOutcome
            Return WithVariantOf(filePath, Function(file) EnsureCachedCore(file, lastWriteTime, fileSize, cancellationToken))
        End Function

        ''' <summary>Ruft <paramref name="work"/> mit dem Pfad der Datei hinter einem Schluessel und
        ''' merkt die Kennung der Variante fuer diesen Aufruf (siehe <see cref="AmbientVariantId"/>).
        ''' Ein gewoehnlicher Pfad geht unveraendert durch.</summary>
        Private Shared Function WithVariantOf(Of T)(key As String, work As Func(Of String, T)) As T
            Dim previous = _ambientVariantId
            Try
                Dim variantId As String = Nothing
                Dim file = VariantKey.Split(key, variantId)
                _ambientVariantId = variantId
                Return work(file)
            Finally
                _ambientVariantId = previous
            End Try
        End Function

        Private Shared Function EnsureCachedCore(filePath As String,
                                                 lastWriteTime As DateTime,
                                                 fileSize As Long,
                                                 cancellationToken As CancellationToken) As ThumbnailCacheOutcome
            cancellationToken.ThrowIfCancellationRequested()
            ' Ob es die Quelle gibt, fragt erst der Schreibweg unten: Aenderungszeit und Groesse hat
            ' der Aufrufer gerade gelesen, und sie stecken im Namen der Kachel. Ein zweiter Blick auf
            ' die Quelle waere auf einer Netzfreigabe je Bild ein weiterer Weg zum Server.
            If String.IsNullOrEmpty(filePath) Then Return ThumbnailCacheOutcome.Skipped
            If ShouldSkipCache(filePath) Then Return ThumbnailCacheOutcome.Skipped

            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            Dim width = CurrentCacheWidth()
            If Not enabled Then Return ThumbnailCacheOutcome.Skipped

            Dim folderDisplayPath = ResolveCacheDisplayPath(filePath, Nothing, Nothing)
            Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), Nothing)
            Dim folderCachePath = GetFolderCachePathById(folderId)
            Dim imageHash = ImageHashFor(filePath)
            Dim unreadableBefore = RawSidecarService.UnreadableReads
            Dim cacheFileName = BuildCacheFileName(filePath, imageHash, lastWriteTime, fileSize, quality, width)
            Dim cachePath = IO.Path.Combine(folderCachePath, cacheFileName)

            Try
                ' Zuerst nachsehen. Der Index laeuft ueber Ordner, die der Benutzer laengst besucht
                ' hat - dort liegt fast alles schon da, und ein Dateisystem-Blick kostet nichts
                ' gegen einen Decode.
                If File.Exists(cachePath) Then Return ThumbnailCacheOutcome.AlreadyThere
                If Not File.Exists(filePath) Then Return ThumbnailCacheOutcome.Skipped
                If RawSidecarService.UnreadableReads <> unreadableBefore Then Return ThumbnailCacheOutcome.Failed

                If Not TryBeginTileWrite(cachePath) Then Return ThumbnailCacheOutcome.Skipped
                Dim written = False
                Try
                    Directory.CreateDirectory(folderCachePath)
                    EnsureFolderRegistered(folderId, folderDisplayPath)
                    DeleteStaleCacheFiles(folderId, folderCachePath, imageHash, cacheFileName)
                    cancellationToken.ThrowIfCancellationRequested()

                    If DecodeGate.Run(Function() TryWriteCacheFile(filePath, cachePath, quality, width)) AndAlso File.Exists(cachePath) Then
                        GetFolderFileIndex(folderId).Add(folderCachePath, imageHash, cacheFileName)
                        written = True
                        Return ThumbnailCacheOutcome.Written
                    End If
                Finally
                    EndTileWrite(cachePath, written)
                End Try
            Catch ex As OperationCanceledException
                Throw
            Catch
            End Try

            Return ThumbnailCacheOutcome.Failed
        End Function

        ''' <summary>Der Pfad der Kachel auf der Platte, wenn sie fuer genau diesen Stand der Datei
        ''' schon da ist, sonst "". Liest nichts und legt nichts an; fuer Wege, die nur ein kleines
        ''' Bild brauchen (SimilarityService). Derselbe Name wie in LoadCached, ohne Suchlisten-Bereich.
        ''' <paramref name="filePath"/> darf der Schluessel einer zusaetzlichen Variante sein.</summary>
        Friend Shared Function FindExactCachedThumbnail(filePath As String, lastWriteTime As DateTime, fileSize As Long) As String
            Return WithVariantOf(filePath, Function(file) FindExactCachedThumbnailCore(file, lastWriteTime, fileSize))
        End Function

        Private Shared Function FindExactCachedThumbnailCore(filePath As String, lastWriteTime As DateTime, fileSize As Long) As String
            If String.IsNullOrEmpty(filePath) OrElse ShouldSkipCache(filePath) Then Return ""
            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            Dim width = CurrentCacheWidth()
            If Not enabled Then Return ""
            Try
                Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), Nothing)
                Dim imageHash = ImageHashFor(filePath)
                Dim cachePath = IO.Path.Combine(GetFolderCachePathById(folderId),
                                                BuildCacheFileName(filePath, imageHash, lastWriteTime, fileSize, quality, width))
                Return If(File.Exists(cachePath), cachePath, "")
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Wie <see cref="FindExactCachedThumbnail"/>, nimmt aber auch eine Kachel
        ''' DESSELBEN Dateistands, die unter einer anderen Qualitaet, Breite, Fassung des
        ''' Speicherformats oder des Video-Standbilds abgelegt wurde. Die Galerie zeigt eine solche
        ''' Kachel ebenso (LoadCached mit allowStale) und rechnet sie erst neu, wenn sie sie selbst
        ''' anzeigt. Aenderungszeit, Groesse, Drehung und Rezeptstand muessen dagegen stimmen: sonst
        ''' zeigte die Kachel ein anderes Bild als die Datei. <paramref name="isExact"/> sagt, ob es
        ''' der genaue Name war. <paramref name="filePath"/> darf der Schluessel einer zusaetzlichen
        ''' Variante sein.</summary>
        Friend Shared Function FindReusableCachedThumbnail(filePath As String, lastWriteTime As DateTime, fileSize As Long, ByRef isExact As Boolean) As String
            Dim exact = False
            Dim found = WithVariantOf(filePath, Function(file) FindReusableCachedThumbnailCore(file, lastWriteTime, fileSize, exact))
            isExact = exact
            Return found
        End Function

        Private Shared Function FindReusableCachedThumbnailCore(filePath As String, lastWriteTime As DateTime, fileSize As Long, ByRef isExact As Boolean) As String
            isExact = False
            If String.IsNullOrEmpty(filePath) OrElse ShouldSkipCache(filePath) Then Return ""
            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            Dim width = CurrentCacheWidth()
            If Not enabled Then Return ""
            Try
                Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), Nothing)
                Dim folderCachePath = GetFolderCachePathById(folderId)
                Dim imageHash = ImageHashFor(filePath)
                Dim wanted = BuildCacheFileName(filePath, imageHash, lastWriteTime, fileSize, quality, width)
                Dim exactPath = IO.Path.Combine(folderCachePath, wanted)
                If File.Exists(exactPath) Then
                    isExact = True
                    Return exactPath
                End If
                Dim key = ReusableTileKey(wanted)
                For Each name In GetFolderFileIndex(folderId).GetNames(folderCachePath, imageHash)
                    If Not String.Equals(ReusableTileKey(name), key, StringComparison.Ordinal) Then Continue For
                    Dim candidate = IO.Path.Combine(folderCachePath, name)
                    If File.Exists(candidate) Then Return candidate
                Next
            Catch
            End Try
            Return ""
        End Function

        ''' <summary>Der Name einer Kachel ohne die Teile, die nur die Ablage betreffen und nicht den
        ''' Stand des Bildes: Qualitaet und Breite, Fassung des Video-Standbilds und des Formats.</summary>
        Private Shared Function ReusableTileKey(name As String) As String
            Return System.Text.RegularExpressions.Regex.Replace(name, "_q\d+_w\d+|_vid\d+|_v\d+\.jpg$", "")
        End Function

        Private Shared Function LoadCachedCore(filePath As String,
                                          lastWriteTime As DateTime,
                                          fileSize As Long,
                                          allowStale As Boolean,
                                          ByRef isExact As Boolean,
                                          Optional cancellationToken As CancellationToken = Nothing,
                                          Optional cacheScopeId As String = Nothing,
                                          Optional cacheScopeName As String = Nothing) As Bitmap
            isExact = False
            cancellationToken.ThrowIfCancellationRequested()
            If String.IsNullOrEmpty(filePath) OrElse Not File.Exists(filePath) Then Return Nothing
            If ShouldSkipCache(filePath) Then Return Nothing

            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            Dim width = CurrentCacheWidth()
            If Not enabled Then Return Nothing

            cancellationToken.ThrowIfCancellationRequested()

            Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), cacheScopeId)
            Dim folderCachePath = GetFolderCachePathById(folderId)
            Dim imageHash = ImageHashFor(filePath)
            Dim cacheFileName = BuildCacheFileName(filePath, imageHash, lastWriteTime, fileSize, quality, width)
            Dim cachePath = IO.Path.Combine(folderCachePath, cacheFileName)

            Try
                If File.Exists(cachePath) Then
                    cancellationToken.ThrowIfCancellationRequested()
                    isExact = True
                    TouchForEviction(cachePath)
                    Dim tile = OpenTileBitmap(cachePath, width)
                    _lastTileName = cacheFileName
                    Return tile
                End If

                If Not allowStale Then Return Nothing
                Dim staleCachePath = FindAnyCachedThumbnail(folderId, folderCachePath, imageHash)
                If Not String.IsNullOrEmpty(staleCachePath) Then
                    cancellationToken.ThrowIfCancellationRequested()
                    Return OpenTileBitmap(staleCachePath, width)
                End If
            Catch ex As OperationCanceledException
                Throw
            Catch
            End Try

            Return Nothing
        End Function

        ''' <summary>Die Kachel einer Datei, deren Laufwerk gerade nicht erreichbar ist (Galerie
        ''' offline, siehe OfflineVolumes).
        '''
        ''' Der genaue Name aus <see cref="BuildCacheFileName"/> laesst sich dann nicht bilden: er
        ''' traegt Aenderungszeit und Groesse der Datei, dazu Teile aus der Beistelldatei (Drehung,
        ''' Stand des Rezepts einer entwickelten RAW), und Datei wie Beistelldatei liegen auf dem
        ''' Laufwerk, das fehlt. Gesucht wird deshalb nur ueber den Hash des Pfads im Namensverzeichnis
        ''' des Ordners, wie beim veralteten Treffer in <see cref="LoadCached"/>; liegen mehrere da,
        ''' gewinnt die zuletzt geschriebene. Im Regelfall ist es genau eine, denn beim Schreiben
        ''' raeumt <see cref="DeleteStaleCacheFiles"/> die uebrigen weg.
        '''
        ''' Fasst die Quelle NICHT an, auch nicht mit File.Exists: genau dieser Blick haengt auf
        ''' einer getrennten Freigabe. Nothing, wenn keine Kachel da ist; dann bleibt die Kachel leer,
        ''' denn ohne Laufwerk laesst sich keine neue rechnen.</summary>
        Public Shared Function LoadCachedOffline(filePath As String,
                                                 Optional cancellationToken As CancellationToken = Nothing,
                                                 Optional cacheScopeId As String = Nothing) As Bitmap
            cancellationToken.ThrowIfCancellationRequested()
            Dim cachePath = FindCachedTileOffline(filePath, cacheScopeId)
            If String.IsNullOrEmpty(cachePath) Then Return Nothing
            Try
                cancellationToken.ThrowIfCancellationRequested()
                Return OpenTileBitmap(cachePath, CurrentCacheWidth())
            Catch ex As OperationCanceledException
                Throw
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Pfad der Kachel, die <see cref="LoadCachedOffline"/> laden wuerde, oder "".
        ''' Getrennt, damit der Pruefstand die Wahl messen kann, ohne ein Bitmap zu bauen.</summary>
        Friend Shared Function FindCachedTileOffline(filePath As String, Optional cacheScopeId As String = Nothing) As String
            Return WithVariantOf(filePath, Function(file) FindCachedTileOfflineCore(file, cacheScopeId))
        End Function

        Private Shared Function FindCachedTileOfflineCore(filePath As String, cacheScopeId As String) As String
            If String.IsNullOrEmpty(filePath) OrElse ShouldSkipCache(filePath) Then Return ""
            Try
                Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), cacheScopeId)
                Dim folderCachePath = GetFolderCachePathById(folderId)
                Dim imageHash = ImageHashFor(filePath)
                Return If(FindAnyCachedThumbnail(folderId, folderCachePath, imageHash), "")
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Eine Kachel von der Platte, hoechstens <paramref name="width"/> breit. Breiter
        ''' liegen die Kacheln entwickelter RAWs (<see cref="WriteDevelopedRawTile"/>) und alte aus
        ''' der hohen Aufloesung; voll geladen hielte die Galerie fuer jede davon bis zum Vierfachen
        ''' an Speicher. Der JPEG-Kodierer verkleinert beim Dekodieren selbst, das kostet nichts.</summary>
        Private Shared Function OpenTileBitmap(tilePath As String, width As Integer) As Bitmap
            Dim bytes = File.ReadAllBytes(tilePath)
            Dim tileWidth = 0
            Using data = SKData.CreateCopy(bytes)
                Using codec = SKCodec.Create(data)
                    If codec IsNot Nothing Then tileWidth = codec.Info.Width
                End Using
            End Using
            Using stream As New MemoryStream(bytes, writable:=False)
                If tileWidth > width Then Return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality)
                Return New Bitmap(stream)
            End Using
        End Function

        ''' <summary>Fuer die Bilderkennung: dieselben Bildpunkte wie <see cref="OpenThumbnailSource"/>,
        ''' nur bei einer RAW ohne brauchbare Vorschau die Kachel statt einer neuen Entwicklung.
        '''
        ''' Diese Kachel ist mindestens <see cref="DevelopedRawTileWidth"/> breit und aufrecht,
        ''' einschliesslich der Drehung aus der Beistelldatei. Der Katalogindex legt die Kachel vor
        ''' der Bilderkennung an; fehlt sie trotzdem oder ist sie noch eine alte 480er, wird hier
        ''' entwickelt wie zuvor und die Kachel dabei gleich geschrieben. Ohne Kachelspeicher oder bei
        ''' einer Kachel aus dem Rezept (die zeigt die Bearbeitung, nicht das Foto) bleibt es beim
        ''' Weg ueber die Entwicklung.</summary>
        Friend Shared Function OpenAnalysisSource(filePath As String) As Stream
            If Not RawPreviewService.IsSupportedRaw(filePath) Then Return OpenThumbnailSource(filePath)
            Dim width = CurrentCacheWidth()
            Dim previewSide As Integer
            Dim embedded = OpenEmbeddedRawPreview(filePath, width, previewSide)
            If embedded IsNot Nothing Then Return embedded
            Dim tile = OpenDevelopedRawTile(filePath, width)
            If tile IsNot Nothing Then Return tile
            Return OpenRawThumbnailSource(filePath, width)
        End Function

        ''' <summary>Die Kachel einer entwickelten RAW als Strom, bei Bedarf erst geschrieben.
        ''' Nothing, wenn es dafuer keine Kachel gibt (siehe <see cref="OpenAnalysisSource"/>).</summary>
        Private Shared Function OpenDevelopedRawTile(filePath As String, width As Integer) As Stream
            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            If Not enabled OrElse ShouldSkipCache(filePath) Then Return Nothing
            If DevelopedThumbnailSuffix(filePath).Length > 0 Then Return Nothing
            Try
                Dim info As New FileInfo(filePath)
                If Not info.Exists Then Return Nothing
                Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), Nothing)
                Dim folderCachePath = GetFolderCachePathById(folderId)
                Dim imageHash = ImageHashFor(filePath)
                Dim unreadableBefore = RawSidecarService.UnreadableReads
                Dim cacheFileName = BuildCacheFileName(filePath, imageHash, info.LastWriteTime, info.Length, quality, width)
                Dim cachePath = IO.Path.Combine(folderCachePath, cacheFileName)

                If Not IsDevelopedRawTile(cachePath, width) Then
                    If RawSidecarService.UnreadableReads <> unreadableBefore Then Return Nothing
                    If Not TryBeginTileWrite(cachePath) Then Return Nothing
                    Dim written = False
                    Try
                        Directory.CreateDirectory(folderCachePath)
                        EnsureFolderRegistered(folderId, ResolveCacheDisplayPath(filePath, Nothing, Nothing))
                        DeleteStaleCacheFiles(folderId, folderCachePath, imageHash, cacheFileName)
                        If Not DecodeGate.Run(Function() TryWriteCacheFile(filePath, cachePath, quality, width)) Then Return Nothing
                        If Not File.Exists(cachePath) Then Return Nothing
                        GetFolderFileIndex(folderId).Add(folderCachePath, imageHash, cacheFileName)
                        written = True
                    Finally
                        EndTileWrite(cachePath, written)
                    End Try
                Else
                    NoteRawSource(RawSourceDevelopedTile)
                End If
                Return New MemoryStream(File.ReadAllBytes(cachePath), writable:=False)
            Catch ex As OperationCanceledException
                Throw
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Liegt dort schon die breite Kachel einer entwickelten RAW? Eine Kachel nicht
        ''' breiter als die eingestellte stammt von vor dem breiten Weg; bei hoher Aufloesung sind
        ''' beide gleich breit, dort genuegt jede.</summary>
        Private Shared Function IsDevelopedRawTile(cachePath As String, width As Integer) As Boolean
            If Not File.Exists(cachePath) Then Return False
            If width >= DevelopedRawTileWidth Then Return True
            Using data = SKData.Create(cachePath)
                If data Is Nothing Then Return False
                Using codec = SKCodec.Create(data)
                    Return codec IsNot Nothing AndAlso codec.Info.Width > width
                End Using
            End Using
        End Function

        ''' <summary>isStillWanted: optionaler günstiger Check, der VOR dem teuren Resize/Encode
        ''' abgefragt wird (z.B. "wurde das Element inzwischen weggescrollt?") - erlaubt einem
        ''' Worker, eine bereits nicht mehr benötigte Regenerierung früh und billig abzubrechen,
        ''' statt den vollen Decode+Resize+Encode-Durchlauf zu Ende zu bringen.</summary>
        Private Shared Function CreateOrUpdateCore(filePath As String, lastWriteTime As DateTime, fileSize As Long, Optional cancellationToken As CancellationToken = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional isStillWanted As Func(Of Boolean) = Nothing) As Bitmap
            cancellationToken.ThrowIfCancellationRequested()
            If String.IsNullOrEmpty(filePath) OrElse Not File.Exists(filePath) Then Return Nothing
            If ShouldSkipCache(filePath) Then Return DecodeDirect(filePath, cancellationToken)

            Dim enabled As Boolean
            Dim quality As Integer
            GetCachedSettings(enabled, quality)
            Dim width = CurrentCacheWidth()
            If Not enabled Then Return DecodeDirect(filePath, cancellationToken)

            Dim folderDisplayPath = ResolveCacheDisplayPath(filePath, cacheScopeId, cacheScopeName)
            Dim folderId = ResolveCacheId(IO.Path.GetDirectoryName(filePath), cacheScopeId)
            Dim folderCachePath = GetFolderCachePathById(folderId)
            Dim imageHash = ImageHashFor(filePath)
            Dim unreadableBefore = RawSidecarService.UnreadableReads
            Dim cacheFileName = BuildCacheFileName(filePath, imageHash, lastWriteTime, fileSize, quality, width)
            Dim cachePath = IO.Path.Combine(folderCachePath, cacheFileName)

            Try
                ' Eine Kachel ausserhalb des Kachelspeichers wird nur angezeigt, nicht abgelegt
                ' (DecodeDirect unten); ebenso eine, deren Bearbeitung sich gerade nicht lesen laesst.
                If RawSidecarService.UnreadableReads = unreadableBefore AndAlso TryBeginTileWrite(cachePath) Then
                    Dim written = False
                    Try
                        Directory.CreateDirectory(folderCachePath)
                        ' Den Ordner einmal je Sitzung im Wurzelverzeichnis eintragen, nicht je Kachel.
                        EnsureFolderRegistered(folderId, folderDisplayPath)
                        DeleteStaleCacheFiles(folderId, folderCachePath, imageHash, cacheFileName)
                        cancellationToken.ThrowIfCancellationRequested()

                        If TryWriteCacheFile(filePath, cachePath, quality, width, isStillWanted) AndAlso File.Exists(cachePath) Then
                            GetFolderFileIndex(folderId).Add(folderCachePath, imageHash, cacheFileName)
                            written = True
                        End If
                    Finally
                        EndTileWrite(cachePath, written)
                    End Try
                    If written Then
                        cancellationToken.ThrowIfCancellationRequested()
                        Dim tile = OpenTileBitmap(cachePath, width)
                        _lastTileName = cacheFileName
                        Return tile
                    End If
                End If
            Catch ex As OperationCanceledException
                Throw
            Catch
            End Try

            If isStillWanted IsNot Nothing AndAlso Not isStillWanted() Then Return Nothing
            Return DecodeDirect(filePath, cancellationToken)
        End Function

        Public Shared Function DeleteAllCaches() As Integer
            _registeredFolderIds.Clear()
            _folderFileIndexes.Clear()
            InvalidateSettingsCache()
            Models.ImageItem.ForgetAllRetainedThumbnails()
            Dim root = CacheRoot
            If Not Directory.Exists(root) Then Return 0
            Try
                Dim count = Directory.GetFiles(root, "*.jpg", SearchOption.AllDirectories).Length
                Directory.Delete(root, True)
                Return count
            Catch
                Return 0
            End Try
        End Function

        Public Shared Function DeleteFolderCache(folderPath As String) As Integer
            If String.IsNullOrEmpty(folderPath) Then Return 0
            Return DeleteFolderCacheById(GetFolderCacheId(folderPath))
        End Function

        Public Shared Function DeleteFolderCacheById(cacheId As String) As Integer
            If String.IsNullOrEmpty(cacheId) OrElse cacheId <> IO.Path.GetFileName(cacheId) Then Return 0
            ' Alle: welche Bilder zu dem Ordner gehoeren, sagt seine Kennung nicht.
            Models.ImageItem.ForgetAllRetainedThumbnails()
            Dim folderCachePath = IO.Path.Combine(CacheRoot, cacheId)
            If Not Directory.Exists(folderCachePath) Then Return 0

            Try
                Dim count = Directory.GetFiles(folderCachePath, "*.jpg", SearchOption.TopDirectoryOnly).Length
                Directory.Delete(folderCachePath, True)
                RemoveFolderFromRootIndex(cacheId)
                _registeredFolderIds.TryRemove(cacheId, Nothing)
                ' Sonst zeigte das Namensverzeichnis auf Dateien, die es nicht mehr gibt.
                _folderFileIndexes.TryRemove(cacheId, Nothing)
                Return count
            Catch
                Return 0
            End Try
        End Function

        ''' <summary>Entfernt die Kacheln eines Ordners SAMT ALLER UNTERORDNER. Jeder Ordner hat sein
        ''' eigenes Verzeichnis im Zwischenspeicher (benannt nach dem Hash seines Pfads); welche es
        ''' unter einem Ordner gibt, sagt das Wurzelverzeichnis mit seinen Ordnerpfaden. Dort steht
        ''' jeder Ordner, fuer den je eine Kachel geschrieben wurde (EnsureFolderRegistered).
        '''
        ''' Fasst nur den Zwischenspeicher an, nie den Ordner selbst. Gibt die Zahl der entfernten
        ''' Kacheln zurueck.</summary>
        Public Shared Function DeleteFolderCachesUnder(folderPath As String) As Integer
            If String.IsNullOrWhiteSpace(folderPath) Then Return 0
            Dim ids As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            ids.Add(GetFolderCacheId(folderPath))
            Try
                SyncLock _rootIndexLock
                    For Each entry In LoadRootIndex().Folders
                        If entry Is Nothing OrElse String.IsNullOrEmpty(entry.Id) OrElse String.IsNullOrEmpty(entry.FolderPath) Then Continue For
                        If PathIdentity.IsAncestorOrSelf(folderPath, entry.FolderPath) Then ids.Add(entry.Id)
                    Next
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("ThumbnailCache.DeleteFolderCachesUnder", ex)
            End Try
            Dim removed = 0
            For Each id In ids
                removed += DeleteFolderCacheById(id)
            Next
            Return removed
        End Function

        ''' <summary>Entfernt die Kacheln jedes Ordners, auf den <paramref name="folderMatches"/>
        ''' zutrifft, jeden fuer sich (nicht samt Unterordnern). Welche es gibt, sagt das
        ''' Wurzelverzeichnis; ein Verzeichnis ohne bekannten Ordnerpfad bleibt stehen. Fasst nur den
        ''' Zwischenspeicher an. Gibt die Zahl der entfernten Kacheln zurueck.</summary>
        Public Shared Function DeleteFolderCachesWhere(folderMatches As Func(Of String, Boolean)) As Integer
            If folderMatches Is Nothing Then Return 0
            ' Unter der Sperre nur abschreiben: die Frage kann auf die Platte gehen, und solange
            ' wartet sonst jede neue Kachel.
            Dim known As New List(Of (Id As String, FolderPath As String))()
            Try
                SyncLock _rootIndexLock
                    For Each entry In LoadRootIndex().Folders
                        If entry Is Nothing OrElse String.IsNullOrEmpty(entry.Id) OrElse String.IsNullOrEmpty(entry.FolderPath) Then Continue For
                        known.Add((entry.Id, entry.FolderPath))
                    Next
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("ThumbnailCache.DeleteFolderCachesWhere", ex)
            End Try
            Dim removed = 0
            For Each entry In known
                If folderMatches(entry.FolderPath) Then removed += DeleteFolderCacheById(entry.Id)
            Next
            Return removed
        End Function

        Public Shared Function DeleteSearchListCache(searchListId As String) As Integer
            If String.IsNullOrWhiteSpace(searchListId) Then Return 0
            Return DeleteFolderCacheById("searchlist_" & searchListId)
        End Function

        ''' <summary>
        ''' Kennzahlen aller Cache-Ordner. Gezählt wird nur, wenn sich ein Ordner seit der letzten
        ''' Erhebung verändert hat - erkennbar an seinem Änderungszeitpunkt, den das Dateisystem
        ''' fortschreibt, sobald ein Eintrag hinzukommt oder verschwindet. Im Normalfall kostet die
        ''' Abfrage damit einen Stat je Ordner statt einen je Vorschaubild.
        '''
        ''' Läuft potenziell lange (beim ersten Mal oder nach vielen neuen Vorschaubildern) und gehört
        ''' deshalb nicht auf den UI-Thread - siehe GetFolderCachesAsync.
        ''' </summary>
        Public Shared Function GetFolderCaches() As List(Of ThumbnailCacheFolderInfo)
            Dim result As New List(Of ThumbnailCacheFolderInfo)()
            If Not Directory.Exists(CacheRoot) Then Return result

            ' Bekannte Ordner aus dem Index, dazu alle Verzeichnisse auf der Platte, die (noch) nicht
            ' darin stehen. Der Index wird hier nur gelesen; geschrieben wird erst am Ende, gesammelt.
            Dim rootIndex = LoadRootIndex()
            Dim entries = rootIndex.Folders.
                Where(Function(f) f IsNot Nothing AndAlso Not String.IsNullOrEmpty(f.Id)).
                ToDictionary(Function(f) f.Id, Function(f) f, StringComparer.OrdinalIgnoreCase)

            For Each folderCachePath In Directory.GetDirectories(CacheRoot)
                Dim folderId = IO.Path.GetFileName(folderCachePath)
                If Not entries.ContainsKey(folderId) Then
                    entries(folderId) = New ThumbnailCacheFolderIndexEntry With {
                        .Id = folderId,
                        .FolderPath = "",
                        .LastSeenUtc = DateTime.UtcNow
                    }
                End If
            Next

            Dim freshStats As New Dictionary(Of String, (Count As Integer, SizeBytes As Long, StampUtc As DateTime))(StringComparer.OrdinalIgnoreCase)
            Dim removedTempIds As New List(Of String)()

            For Each folder In entries.Values
                Try
                    Dim folderCachePath = IO.Path.Combine(CacheRoot, folder.Id)
                    If Not Directory.Exists(folderCachePath) Then Continue For

                    ' Altlast aufraeumen: frueher legte JEDES neue Bild im Editor einen
                    ' Cache-Ordner fuer sein Temp-Verzeichnis an (/tmp/FerrumPix/NewDocument/<guid>).
                    ' Solche Eintraege zeigen auf laengst geloeschte Ordner und sind nur Muell in der
                    ' Liste - sie werden hier still entfernt, statt den Nutzer aufraeumen zu lassen.
                    ' Neue entstehen nicht mehr (siehe IsTemporaryPath/ShouldSkipCache).
                    If IsTemporaryPath(folder.FolderPath) AndAlso Not Directory.Exists(folder.FolderPath) Then
                        Try
                            Directory.Delete(folderCachePath, True)
                            removedTempIds.Add(folder.Id)
                        Catch
                        End Try
                        Continue For
                    End If

                    Dim stamp = Directory.GetLastWriteTimeUtc(folderCachePath)
                    If folder.ThumbnailCount < 0 OrElse folder.StatsStampUtc <> stamp Then
                        Dim count = 0
                        Dim sizeBytes = 0L
                        ' EnumerateFiles statt GetFiles + New FileInfo(pfad): die zurückgegebenen
                        ' FileInfo-Objekte sind bereits aus dem Verzeichniseintrag befüllt, die Größe
                        ' kostet also keinen zweiten Zugriff je Datei.
                        For Each file In New DirectoryInfo(folderCachePath).EnumerateFiles("*.jpg", SearchOption.TopDirectoryOnly)
                            count += 1
                            Try
                                sizeBytes += file.Length
                            Catch
                            End Try
                        Next
                        folder.ThumbnailCount = count
                        folder.SizeBytes = sizeBytes
                        folder.StatsStampUtc = stamp
                        freshStats(folder.Id) = (count, sizeBytes, stamp)
                    End If

                    result.Add(New ThumbnailCacheFolderInfo With {
                        .CacheId = folder.Id,
                        .FolderPath = folder.FolderPath,
                        .ThumbnailCount = folder.ThumbnailCount,
                        .SizeBytes = folder.SizeBytes,
                        .Exists = Not String.IsNullOrEmpty(folder.FolderPath) AndAlso Directory.Exists(folder.FolderPath)
                    })
                Catch
                End Try
            Next

            MergeFolderStats(freshStats)
            If removedTempIds.Count > 0 Then RemoveFoldersFromRootIndex(removedTempIds)

            Return result.
                OrderByDescending(Function(i) i.SizeBytes).
                ThenBy(Function(i) i.DisplayName, StringComparer.CurrentCultureIgnoreCase).
                ToList()
        End Function

        Public Shared Function GetFolderCachesAsync() As Task(Of List(Of ThumbnailCacheFolderInfo))
            Return Task.Run(Function() GetFolderCaches())
        End Function

        Private Shared Function TryWriteCacheFile(filePath As String, cachePath As String, quality As Integer, width As Integer, Optional isStillWanted As Func(Of Boolean) = Nothing) As Boolean
            ' Entwickelte RAW-Kachel (nur bei aktiver Option + vorhandener .fpxmp) oder gerechnete Kachel
            ' eines anderen Formats mit Rezept: bereits orientiert und mit Rezept-Geometrie - deshalb
            ' ein eigener Schreibweg OHNE erneute Drehung.
            '
            ' LAESST SICH DIE BEARBEITUNG NICHT LESEN, WIRD NICHTS GESPEICHERT. Der Name der Kachel haengt
            ' an der Zeit der .fpxmp, nicht daran, ob sie lesbar war: ein Aussetzer des Netzlaufwerks
            ' liesse das unbearbeitete Bild sonst dauerhaft als Kachel stehen. Angezeigt wird es
            ' trotzdem (DecodeDirect), beim naechsten Mal wird neu gelesen.
            Dim unreadableBefore = RawSidecarService.UnreadableReads
            Dim developed = TryRenderDevelopedRawSource(filePath, width)
            If RawSidecarService.UnreadableReads <> unreadableBefore Then
                developed?.Dispose()
                Return False
            End If
            If developed IsNot Nothing Then
                Using developed
                    Return WriteDevelopedCacheFile(developed, cachePath, quality, width, isStillWanted)
                End Using
            End If

            ' Formate mit eigenem Leser: das Bild direkt, ohne PNG-Strom dazwischen. Die Leser
            ' liefern es schon aufrecht; dazu kommt nur die Drehung aus der Beistelldatei (PSD).
            If ForeignImageDecoder.CanDecode(filePath) Then
                ' JPEG 2000 verkleinert: OpenJPEG laesst die feineren Aufloesungsstufen weg, solange
                ' die kuerzere Kante die Kachelbreite noch erreicht. Bei .kra und .ora die Kachel aus
                ' dem Gesamtbild, und nur wenn die Datei keines traegt, aus ihrer kleinen Vorschau.
                Dim foreign As SKBitmap
                If Jpeg2000DecodeService.IsSupportedJpeg2000(filePath) Then
                    foreign = ForeignImageDecoder.ToDecodedFormOrNothing(Jpeg2000DecodeService.TryDecodeReduced(filePath, width))
                ElseIf LayeredArchivePreviewService.IsSupportedLayeredArchive(filePath) Then
                    foreign = ForeignImageDecoder.ToDecodedFormOrNothing(LayeredArchivePreviewService.TryDecodeForTile(filePath))
                Else
                    foreign = ForeignImageDecoder.TryDecode(filePath)
                End If
                If foreign Is Nothing Then Return False
                Using foreign
                    If isStillWanted IsNot Nothing AndAlso Not isStillWanted() Then Return False
                    Dim turned = ImageOrientationService.ApplyQuarterRotation(foreign, SidecarRotationFor(filePath))
                    Try
                        Return WriteCacheBitmap(turned, foreign.ColorSpace, cachePath, quality, width)
                    Finally
                        If Not Object.ReferenceEquals(turned, foreign) Then turned.Dispose()
                    End Try
                End Using
            End If

            ' RAW ohne brauchbare Vorschau: das entwickelte Bild direkt, ohne JPEG-Strom dazwischen.
            Dim tileSource As Stream
            If RawPreviewService.IsSupportedRaw(filePath) Then
                Dim previewSide As Integer
                tileSource = OpenEmbeddedRawPreview(filePath, width, previewSide)
                If tileSource Is Nothing Then
                    Using rawImage = RawDecodeService.TryRenderPreviewBitmap(filePath)
                        If rawImage IsNot Nothing Then
                            NoteRawSource(DevelopedReason(previewSide))
                            Return WriteDevelopedRawTile(filePath, rawImage, cachePath, quality, width, isStillWanted)
                        End If
                    End Using
                    ' Nichts hat die Zielgroesse erreicht - dann lieber eine kleine Vorschau als gar keine.
                    NoteRawSource(RawSourceSmallPreview)
                    tileSource = RawPreviewService.ExtractPreviewWithFallback(filePath)
                End If
            Else
                tileSource = OpenThumbnailSource(filePath, width)
            End If

            Using source = tileSource
                If source Is Nothing Then Return False

                Using codec = SKCodec.Create(source)
                    If codec Is Nothing Then Return False

                    ' Bei RAW traegt die eingebettete Vorschau oft kein eigenes Orientation-Tag -
                    ' dann gilt das des Containers, sonst steht die Kachel quer zum Editor.
                    Dim origin = PreviewOriginFor(filePath, codec.EncodedOrigin, codec.Info.Width, codec.Info.Height)
                    Dim sidecarTurn = SidecarRotationFor(filePath)

                    Using original = DecodeScaledOriented(codec, width, SwapsAxes(origin, sidecarTurn))
                        If original Is Nothing Then Return False

                        ' Billiger Ausstieg VOR dem teuren Resize/Encode - falls das Element
                        ' inzwischen weggescrollt wurde, lohnt sich der Rest der Arbeit nicht mehr.
                        If isStillWanted IsNot Nothing AndAlso Not isStillWanted() Then Return False

                        Dim corrected = ImageOrientationService.ApplyOrientation(original, origin)
                        ' Eine im Viewer gedrehte RAW-Datei bleibt auf der Platte unveraendert - ihre
                        ' Drehung steht im Sidecar und muss hier oben drauf, sonst zeigt die Kachel
                        ' weiter die ungedrehte eingebettete Vorschau.
                        Dim oriented = ImageOrientationService.ApplyQuarterRotation(corrected, sidecarTurn)
                        Try
                            ' Zieldimensionen aus dem KORRIGIERTEN Bitmap berechnen, nicht aus
                            ' info.Width/Height - sonst bekommt ein gedrehtes Hochkantfoto ein
                            ' falsches (vertauschtes) Seitenverhältnis.
                            Dim targetWidth = Math.Min(width, oriented.Width)
                            Dim scale = targetWidth / CDbl(oriented.Width)
                            Dim targetHeight = Math.Max(1, CInt(Math.Round(oriented.Height * scale)))

                            Using resized = ImageProcessor.ResizeFast(oriented, New SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul), SamplingMedium)
                                If resized Is Nothing Then Return False
                                ' Die Kachel wird auf die Platte geschrieben und dort wiedergefunden.
                                ' Bliebe sie unverwaltet, waere der Farbfehler nicht nur sichtbar,
                                ' sondern haltbar: er ueberlebte jeden Neustart, bis jemand den
                                ' Kachelspeicher von Hand leert.
                                Dim managed = ColorManagementService.ToSrgb(
                                    resized, ColorManagementService.EffectivePreviewProfile(codec.Info.ColorSpace, source, filePath))
                                Try
                                    Using image = SKImage.FromBitmap(managed)
                                        Using data = image.Encode(SKEncodedImageFormat.Jpeg, quality)
                                            If data Is Nothing Then Return False
                                            WriteTileAtomic(data, cachePath)
                                        End Using
                                    End Using
                                Finally
                                    If Not Object.ReferenceEquals(managed, resized) Then managed.Dispose()
                                End Try
                            End Using
                        Finally
                            If Not Object.ReferenceEquals(oriented, corrected) Then oriented.Dispose()
                            If Not Object.ReferenceEquals(corrected, original) Then corrected.Dispose()
                        End Try
                    End Using
                End Using
            End Using

            Return True
        End Function

        ''' <summary>Dekodiert direkt in einer für targetWidth passenden verkleinerten Auflösung,
        ''' statt zuerst das komplette Originalbild in voller Auflösung zu dekodieren und es DANACH
        ''' herunterzuskalieren. Bei Kamerafotos/eingebetteten RAW-Vorschauen (i.d.R. JPEG) nutzt
        ''' SkiaSharp dafür das im Decoder eingebaute DCT-Scaling, was um ein Vielfaches günstiger
        ''' ist als Volldecode+Resize - das war beim erstmaligen Aufbau des Thumbnail-Caches für
        ''' einen ganzen (noch ungecachten) Ordner der Haupttreiber für minutenlange 100%-CPU-Last.
        ''' Formate ohne Skalierungsunterstützung liefern über GetScaledDimensions einfach die
        ''' Originalgröße zurück - dort ändert sich am Verhalten nichts.
        '''
        ''' NIE KLEINER ALS DIE KACHEL. JPEG kennt nur Achtelstufen, und Skia waehlt die NAECHSTE,
        ''' auch nach unten: ein Hochformat mit 3024 Punkten Breite kam bei Faktor 0,159 auf ein
        ''' Achtel und damit auf 378 statt 480 Punkte, ein Bild mit 2736 auf 341. Die Kachel blieb
        ''' dann so schmal, denn hochgerechnet wird danach nicht. Deshalb die kleinste Stufe, die
        ''' die Breite noch erreicht. <paramref name="swapsAxes"/>: das Bild wird danach um 90 Grad
        ''' gedreht, die Kachelbreite liegt also auf der Hoehe der Datei.</summary>
        Private Shared Function DecodeScaledOriented(codec As SKCodec, targetWidth As Integer, Optional swapsAxes As Boolean = False) As SKBitmap
            Dim info = codec.Info
            If info.Width <= 0 OrElse info.Height <= 0 Then Return Nothing

            Dim sourceEdge = If(swapsAxes, info.Height, info.Width)
            Dim decodeInfo As SKImageInfo
            If targetWidth >= sourceEdge Then
                decodeInfo = New SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Else
                Dim desiredScale = targetWidth / CDbl(sourceEdge)
                Dim scaledSize = codec.GetScaledDimensions(CSng(desiredScale))
                Dim eighths = CInt(Math.Ceiling(desiredScale * 8))
                While If(swapsAxes, scaledSize.Height, scaledSize.Width) < targetWidth AndAlso eighths <= 8
                    scaledSize = codec.GetScaledDimensions(eighths / 8.0F)
                    eighths += 1
                End While
                If If(swapsAxes, scaledSize.Height, scaledSize.Width) < targetWidth Then scaledSize = New SKSizeI(info.Width, info.Height)
                decodeInfo = New SKImageInfo(Math.Max(1, scaledSize.Width), Math.Max(1, scaledSize.Height), SKColorType.Bgra8888, SKAlphaType.Premul)
            End If

            Dim bmp = New SKBitmap(decodeInfo)
            Dim result = codec.GetPixels(decodeInfo, bmp.GetPixels())
            If result <> SKCodecResult.Success AndAlso result <> SKCodecResult.IncompleteInput Then
                bmp.Dispose()
                Return Nothing
            End If
            Return bmp
        End Function

        ''' <summary>Vorschaubild einer RAW-Datei in ZWEI Stufen: erst LibRaws eigene Thumbnail-API
        ''' (formatkundig - sie weiss, wo die Vorschau liegt; kein Demosaic, daher schnell), sonst
        ''' unser eigener JPEG-Scanner, der die Datei nach Signaturen durchsucht. Der Scanner bleibt
        ''' als Rueckfall unverzichtbar: ohne installiertes LibRaw ist er der einzige Weg, und bei
        ''' JPEG-XL-/H265-Vorschauen neuerer Kameras liefert LibRaw etwas, das SkiaSharp nicht
        ''' dekodieren kann.</summary>
        Private Shared Function OpenRawThumbnailSource(filePath As String, width As Integer) As Stream
            Dim previewSide As Integer
            Dim embedded = OpenEmbeddedRawPreview(filePath, width, previewSide)
            If embedded IsNot Nothing Then Return embedded

            ' Stufe 3: wirklich entwickeln. Fuer Dateien ohne jede eingebettete Vorschau (Leica
            ' Digilux 2) und fuer zu kleine Vorschauen (Leica M8 fuehrt nur 320x240, was auf einer
            ' 480er Kachel sichtbar matschig waere). Der Decode laeuft ueber half_size. Die Kachel
            ' selbst nimmt diesen Strom nicht, sie verkleinert das entwickelte Bild direkt (siehe
            ' TryWriteCacheFile); hier landen nur noch Wege ohne Kachelspeicher.
            Dim developed = RawDecodeService.TryRenderPreviewJpeg(filePath)
            If developed IsNot Nothing AndAlso developed.Length > 0 Then
                NoteRawSource(DevelopedReason(previewSide))
                Return developed
            End If
            developed?.Dispose()

            ' Nichts hat die Zielgroesse erreicht - dann lieber eine kleine Vorschau als gar keine.
            NoteRawSource(RawSourceSmallPreview)
            Return RawPreviewService.ExtractPreviewWithFallback(filePath)
        End Function

        ''' <summary>Die ersten beiden Stufen von <see cref="OpenRawThumbnailSource"/>: die
        ''' eingebettete Vorschau, wenn sie fuer eine Kachel dieser Breite taugt, sonst Nothing.
        ''' <paramref name="previewSide"/> nennt die laengere Kante der groessten gefundenen Vorschau
        ''' (-1 keine, 0 nicht lesbar), fuer den Vermerk der Quelle.</summary>
        Private Shared Function OpenEmbeddedRawPreview(filePath As String, width As Integer, ByRef previewSide As Integer) As MemoryStream
            ' Stufe 1: LibRaws Thumbnail-API - formatkundig und schnell (bei einer 50-MP-.arw
            ' 2 ms gegen 26 ms des Scanners, der bis zu 16 MB nach JPEG-Signaturen durchsucht).
            ' Davor: die KLEINSTE Vorschau, die fuer die Kachel reicht. Die einfache Abfrage liefert
            ' die groesste, und deren Dekodieren war der groesste Teil der Kachelzeit
            ' (RawDecodeService.TryExtractSmallestThumbnail).
            Dim smallest = RawDecodeService.TryExtractSmallestThumbnail(filePath, width)
            Dim smallestSide As Integer
            If IsBigEnoughForTile(smallest, width, smallestSide) Then
                NoteRawSource(RawSourceEmbeddedLibRaw)
                previewSide = smallestSide
                Return smallest
            End If
            smallest?.Dispose()

            Dim viaLibRaw = RawDecodeService.TryExtractThumbnail(filePath)
            Dim libRawSide As Integer
            If IsBigEnoughForTile(viaLibRaw, width, libRawSide) Then
                NoteRawSource(RawSourceEmbeddedLibRaw)
                previewSide = libRawSide
                Return viaLibRaw
            End If
            viaLibRaw?.Dispose()

            ' Stufe 2: eigener Scanner - er nimmt das GROESSTE eingebettete JPEG und ist damit die
            ' Rettung, wenn die Kamera nur ein Mini-Thumbnail als primaere Vorschau fuehrt.
            Dim scanned = RawPreviewService.ExtractPreview(filePath)
            Dim scannedSide As Integer
            If IsBigEnoughForTile(scanned, width, scannedSide) Then
                NoteRawSource(RawSourceEmbeddedScanner)
                previewSide = scannedSide
                Return scanned
            End If
            scanned?.Dispose()

            previewSide = Math.Max(libRawSide, scannedSide)
            Return Nothing
        End Function

        ''' <summary>Die Kachel einer RAW, die fuer ihre Kachel entwickelt werden musste: das
        ''' entwickelte Bild direkt verkleinert, ohne JPEG dazwischen, und mindestens
        ''' <see cref="DevelopedRawTileWidth"/> breit.
        '''
        ''' Warum breiter als die uebrigen Kacheln: die Bilderkennung liest bei genau diesen RAWs die
        ''' Kachel statt neu zu entwickeln (<see cref="OpenAnalysisSource"/>), und aus einer 480er
        ''' Kachel wichen die Begriffe deutlich staerker von denen aus der Datei ab als aus einer
        ''' 960er. Die halbe Entwicklung liefert ohnehin weit mehr als 960 Punkte; die groessere
        ''' Kachel kostet beim Schreiben nur das Verkleinern auf die andere Groesse. Die Galerie
        ''' laedt sie auf ihre Kachelbreite herunter (<see cref="OpenTileBitmap"/>).</summary>
        Private Shared Function WriteDevelopedRawTile(filePath As String, developed As SKBitmap, cachePath As String,
                                                      quality As Integer, width As Integer,
                                                      isStillWanted As Func(Of Boolean)) As Boolean
            If isStillWanted IsNot Nothing AndAlso Not isStillWanted() Then Return False
            ' Dieselbe Drehung wie bisher ueber den JPEG-Strom: der trug kein eigenes Tag, es galt
            ' also das des Containers, sofern LibRaw das Bild nicht schon aufgerichtet hat.
            Dim origin = PreviewOriginFor(filePath, SKEncodedOrigin.TopLeft, developed.Width, developed.Height)
            Dim corrected = ImageOrientationService.ApplyOrientation(developed, origin)
            Dim oriented = ImageOrientationService.ApplyQuarterRotation(corrected, SidecarRotationFor(filePath))
            Try
                ' Kein Farbprofil: die Entwicklung liefert sRGB-Werte, und der JPEG-Strom trug auch keins.
                Return WriteCacheBitmap(oriented, Nothing, cachePath, quality, Math.Max(width, DevelopedRawTileWidth))
            Finally
                If Not Object.ReferenceEquals(oriented, corrected) Then oriented.Dispose()
                If Not Object.ReferenceEquals(corrected, developed) Then corrected.Dispose()
            End Try
        End Function

        ''' <summary>Taugt diese Vorschau fuer eine Kachel, oder muesste sie hochskaliert (und damit
        ''' unscharf) werden? Liest NUR den Kopf ueber SKCodec - kein voller Decode.</summary>
        Private Shared Function IsBigEnoughForTile(stream As MemoryStream, width As Integer) As Boolean
            Dim unusedLongSide As Integer
            Return IsBigEnoughForTile(stream, width, unusedLongSide)
        End Function

        ''' <summary>Wie oben, nennt dazu die laengere Kante der Vorschau: -1 heisst keine Vorschau,
        ''' 0 eine, die sich nicht lesen laesst. Fuer den Vermerk der RAW-Quelle (siehe
        ''' <see cref="TakeLastRawSource"/>).</summary>
        Private Shared Function IsBigEnoughForTile(stream As MemoryStream, width As Integer, ByRef longSide As Integer) As Boolean
            longSide = -1
            If stream Is Nothing OrElse stream.Length = 0 Then Return False
            longSide = 0
            Try
                ' NICHT SKCodec.Create(Stream): der uebernimmt den Strom und schliesst ihn - der
                ' Aufrufer braucht ihn danach aber noch zum Dekodieren (dieselbe Falle wie in
                ' ImageProcessor.DecodeOriented). Deshalb ueber eine Kopie der Bytes; bei einer
                ' Vorschau sind das wenige hundert KB.
                stream.Position = 0
                Using data = SKData.CreateCopy(stream.ToArray())
                    Using codec = SKCodec.Create(data)
                        If codec Is Nothing Then Return False
                        Dim info = codec.Info
                        ' Kachelbreite mit etwas Toleranz: eine 460-px-Vorschau auf 480 zu strecken
                        ' faellt nicht auf, ein 320-px-Bild schon.
                        longSide = Math.Max(info.Width, info.Height)
                        Return longSide >= width * 0.9
                    End Using
                End Using
            Catch
                Return False
            Finally
                Try
                    stream.Position = 0
                Catch
                End Try
            End Try
        End Function

        ''' <summary>Ein dekodierbarer Strom fuer JEDE Datei, die die Anwendung anzeigt - RAW ueber
        ''' die eingebettete Vorschau, dazu SVG, ICO, PSD, HEIF, TIFF, .fpx und Videos.
        '''
        ''' FRIEND, nicht privat: die Kachel ist nicht der einzige Weg, der Bildpunkte aus einer
        ''' beliebigen Datei braucht (siehe <see cref="ImageTaggingService"/>). Ein zweiter Auszug
        ''' dieser Fallunterscheidung wuerde von dieser hier abdriften - derselbe Grund, aus dem die
        ''' Endungen in <see cref="MediaFileTypes"/> nur einmal stehen.</summary>
        Friend Shared Function OpenThumbnailSource(filePath As String, Optional width As Integer = 0) As Stream
            If width <= 0 Then width = CurrentCacheWidth()
            If RawPreviewService.IsSupportedRaw(filePath) Then
                Return OpenRawThumbnailSource(filePath, width)
            End If
            If SvgPreviewService.IsSupportedSvg(filePath) Then
                Return SvgPreviewService.ExtractPreview(filePath, width)
            End If
            If IcoPreviewService.IsSupportedIco(filePath) Then
                Return IcoPreviewService.ExtractPreview(filePath)
            End If
            If PsdPreviewService.IsSupportedPsd(filePath) Then
                Return PsdPreviewService.ExtractPreview(filePath)
            End If
            ' Ohne Dekoder das eingebettete JPEG-Vorschaubild, wenn die Datei eins traegt.
            If HeifDecodeService.CanRead(filePath) Then
                Dim heif = HeifDecodeService.ExtractPreview(filePath)
                If heif IsNot Nothing Then Return heif
            End If
            If JxlDecodeService.IsSupportedJxl(filePath) AndAlso JxlDecodeService.IsAvailable Then
                Dim jxl = JxlDecodeService.ExtractPreview(filePath)
                If jxl IsNot Nothing Then Return jxl
            End If
            If TiffPreviewService.IsSupportedTiff(filePath) Then
                Dim tiff = TiffPreviewService.ExtractPreview(filePath)
                If tiff IsNot Nothing Then Return tiff
            End If
            ' JPEG 2000 verkleinert gelesen: nur die Aufloesungsstufen, die die Kachel braucht.
            If Jpeg2000DecodeService.IsSupportedJpeg2000(filePath) AndAlso Jpeg2000DecodeService.IsAvailable Then
                Dim jp2 = Jpeg2000DecodeService.ExtractPreview(filePath, width)
                If jp2 IsNot Nothing Then Return jp2
            End If
            If LayeredArchivePreviewService.IsSupportedLayeredArchive(filePath) Then
                Return LayeredArchivePreviewService.ExtractPreview(filePath, forTile:=True)
            End If
            ' Affinity: die eingebettete Vorschau; ohne sie keine Kachel, nie der Dateistrom.
            If AffinityPreviewService.IsSupportedAffinity(filePath) Then
                Return AffinityPreviewService.ExtractPreview(filePath)
            End If
            If FpxService.IsFpx(filePath) Then
                Return FpxService.ExtractComposite(filePath)
            End If
            If VideoPreviewService.IsSupportedVideo(filePath) Then
                Return VideoPreviewService.ExtractPreview(filePath, width)
            End If

            Return File.OpenRead(filePath)
        End Function

        ' Dekodiert per SKCodec, korrigiert die EXIF-Orientierung und skaliert auf maxWidth.
        ' Fällt bei jedem SKCodec-Fehler auf das bisherige Bitmap.DecodeToWidth zurück.
        ''' <summary>Ein schneller PLATZHALTER fuer die Kachel, solange das scharfe Bild noch nicht
        ''' im Zwischenspeicher liegt: das eingebettete Vorschaubild einer HEIC, oder Nothing. Bei
        ''' Telefonen ist es kleiner als eine Kachel (gesehen 240x320 und 384x512), bei Fujifilm
        ''' 1600x1200; es wird weder abgelegt noch behalten, ImageItem tauscht es gegen das scharfe
        ''' Bild, sobald die Hintergrund-Schlange dazu kommt.
        '''
        ''' Die Lage ist die des Hauptbilds: die Drehung aus dem Container legt
        ''' HeifDecodeService.TryDecodeEmbeddedThumbnail auf, auch wenn das Vorschaubild sie nicht
        ''' selbst traegt (libheif dreht es nur nach seinen eigenen Angaben). Liegt neben der Datei ein
        ''' Rezept (RendersRecipeTile), gibt es keinen Platzhalter: das Vorschaubild zeigte das Bild
        ''' ohne dessen Drehung und Zuschnitt, die scharfe Kachel danach mit, und die Kachel sprange.</summary>
        Public Shared Function TryLoadEmbeddedPreview(filePath As String) As Bitmap
            If String.IsNullOrEmpty(filePath) OrElse Not HeifDecodeService.IsSupportedHeif(filePath) OrElse
               Not HeifDecodeService.IsAvailable Then Return Nothing
            If RendersRecipeTile(filePath) Then Return Nothing
            Try
                Using raw = HeifDecodeService.TryDecodeEmbeddedThumbnail(filePath)
                    If raw Is Nothing Then Return Nothing
                    Using shaped = ForeignImageDecoder.ToDecodedForm(raw)
                        If shaped Is Nothing Then Return Nothing
                        Return ImageOrientationService.ToAvaloniaBitmapFast(shaped)
                    End Using
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein schon dekodiertes Bild als Kachel: drehen, auf die Kachelbreite verkleinern
        ''' (nie vergroessern), anzeigen. Derselbe Weg wie der gedrehte Zweig von
        ''' DecodeCorrectedAndResize; Farbe und Orientierung hat der Leser schon erledigt.</summary>
        Private Shared Function ResizeDecodedForTile(decoded As SKBitmap, maxWidth As Integer,
                                                     extraRotationDegrees As Integer) As Bitmap
            Dim oriented = ImageOrientationService.ApplyQuarterRotation(decoded, extraRotationDegrees)
            Try
                Dim targetWidth = Math.Min(maxWidth, oriented.Width)
                Dim scale = targetWidth / CDbl(oriented.Width)
                Dim targetHeight = Math.Max(1, CInt(Math.Round(oriented.Height * scale)))
                If targetWidth = oriented.Width Then Return ImageOrientationService.ToAvaloniaBitmapFast(oriented)
                Using resized = ImageProcessor.ResizeFast(oriented, New SKImageInfo(targetWidth, targetHeight, oriented.ColorType, oriented.AlphaType), SamplingMedium)
                    Return ImageOrientationService.ToAvaloniaBitmapFast(If(resized, oriented))
                End Using
            Finally
                If Not Object.ReferenceEquals(oriented, decoded) Then oriented.Dispose()
            End Try
        End Function

        Private Shared Function DecodeCorrectedAndResize(stream As Stream, maxWidth As Integer,
                                                        Optional extraRotationDegrees As Integer = 0,
                                                        Optional rawContainerPath As String = Nothing) As Bitmap
            Dim rotation = ImageOrientationService.NormalizeQuarterTurn(extraRotationDegrees)
            ' NICHT SKCodec.Create(Stream): der uebernimmt den Strom, und der WebP-Codec schliesst ihn
            ' (dieselbe Falle wie in ImageProcessor.DecodeOriented). Danach brauchen Farbprofil und
            ' Avalonia-Decoder den Strom aber noch; ohne die Kopie blieb eine WebP ohne Kachel,
            ' sobald sie nicht ueber den Kachelspeicher lief (Temp-Ordner, Speicher aus).
            stream.Seek(0, SeekOrigin.Begin)
            Using data = SKData.Create(stream)
            stream.Seek(0, SeekOrigin.Begin)
            Using codec = If(data Is Nothing, Nothing, SKCodec.Create(data))
                If data IsNot Nothing AndAlso ImageProcessor.IsImplausibleJpegFrame(codec, data.Size) Then Return Nothing
                If codec Is Nothing Then
                    stream.Seek(0, SeekOrigin.Begin)
                    Return Bitmap.DecodeToWidth(stream, maxWidth)
                End If
                Dim origin = PreviewOriginFor(rawContainerPath, codec.EncodedOrigin, codec.Info.Width, codec.Info.Height)
                ' Wie im Anzeigeweg: ein abweichendes Farbprofil schliesst den schnellen
                ' Avalonia-Decoder aus, sonst steht die Kachel anders da als das geoeffnete Bild.
                Dim sourceProfile = ColorManagementService.EffectivePreviewProfile(codec.Info.ColorSpace, stream, rawContainerPath)
                Dim needsColorConversion = ColorManagementService.NeedsConversion(sourceProfile)
                If origin = SKEncodedOrigin.TopLeft AndAlso rotation = 0 AndAlso Not needsColorConversion Then
                    stream.Seek(0, SeekOrigin.Begin)
                    Return Bitmap.DecodeToWidth(stream, maxWidth)
                End If

                Using original = DecodeScaledOriented(codec, maxWidth, SwapsAxes(origin, rotation))
                    If original Is Nothing Then
                        stream.Seek(0, SeekOrigin.Begin)
                        Return Bitmap.DecodeToWidth(stream, maxWidth)
                    End If

                    Dim corrected = ImageOrientationService.ApplyOrientation(original, origin)
                    Dim oriented = ImageOrientationService.ApplyQuarterRotation(corrected, rotation)
                    Try
                        Dim targetWidth = Math.Min(maxWidth, oriented.Width)
                        Dim scale = targetWidth / CDbl(oriented.Width)
                        Dim targetHeight = Math.Max(1, CInt(Math.Round(oriented.Height * scale)))
                        Using resized = ImageProcessor.ResizeFast(oriented, New SKImageInfo(targetWidth, targetHeight, oriented.ColorType, oriented.AlphaType), SamplingMedium)
                            ' Erst verkleinern, dann wandeln: die Wandlung laeuft damit ueber die
                            ' Kachelgroesse statt ueber das volle Bild.
                            Dim scaled = If(resized, oriented)
                            Dim managed = ColorManagementService.ToSrgb(scaled, sourceProfile)
                            Try
                                Return ImageOrientationService.ToAvaloniaBitmapFast(managed)
                            Finally
                                If Not Object.ReferenceEquals(managed, scaled) Then managed.Dispose()
                            End Try
                        End Using
                    Finally
                        If Not Object.ReferenceEquals(oriented, corrected) Then oriented.Dispose()
                        If Not Object.ReferenceEquals(corrected, original) Then corrected.Dispose()
                    End Try
                End Using
            End Using
            End Using
        End Function

        ''' <summary>Orientierung, die auf eine gerade dekodierte Vorschau anzuwenden ist. Bei RAW
        ''' zaehlt der Container, wenn die Vorschau selbst kein Tag traegt (siehe RawPreviewOrigin);
        ''' fuer alle anderen Formate bleibt es beim Tag der Datei.</summary>
        Private Shared Function PreviewOriginFor(filePath As String, codecOrigin As SKEncodedOrigin,
                                                 width As Integer, height As Integer) As SKEncodedOrigin
            If String.IsNullOrWhiteSpace(filePath) OrElse Not RawPreviewService.IsSupportedRaw(filePath) Then Return codecOrigin
            Return ImageOrientationService.RawPreviewOrigin(filePath, codecOrigin, width, height)
        End Function

        ''' <summary>Tauschen Orientierung und Vierteldrehung zusammen Breite und Hoehe? Fuer
        ''' <see cref="DecodeScaledOriented"/>, das die Kachelbreite auf der richtigen Achse der
        ''' Datei treffen muss.</summary>
        Private Shared Function SwapsAxes(origin As SKEncodedOrigin, quarterTurnDegrees As Integer) As Boolean
            Dim byOrigin = origin = SKEncodedOrigin.LeftTop OrElse origin = SKEncodedOrigin.RightTop OrElse
                           origin = SKEncodedOrigin.RightBottom OrElse origin = SKEncodedOrigin.LeftBottom
            Dim byTurn = ImageOrientationService.NormalizeQuarterTurn(quarterTurnDegrees) Mod 180 <> 0
            Return byOrigin Xor byTurn
        End Function

        ''' <summary>Drehung aus dem RAW-Sidecar (0 fuer alle anderen Formate). Die Vorschau in der
        ''' RAW-Datei bleibt beim Drehen im Viewer unangetastet - die Drehung liegt daneben. Jedes
        ''' andere Format mit Rezept wird ganz gerechnet (RendersRecipeTile) und kommt hier nicht an.</summary>
        Private Shared Function SidecarRotationFor(filePath As String) As Integer
            If _knownWithoutRecipe OrElse Not RawSidecarService.IsReadOnlyFormat(filePath) Then Return 0
            Return RawSidecarService.ReadRotationDegrees(VariantKey.Make(filePath, AmbientVariantId))
        End Function

        ''' <summary>Teil des Cache-Dateinamens, der die Sidecar-Drehung abbildet ("" bei 0 Grad,
        ''' damit die Namen aller nicht gedrehten Bilder unveraendert bleiben und kein Cache-Bestand
        ''' entwertet wird).
        '''
        ''' Warum der WINKEL und nicht der Zeitstempel der Begleitdatei: eine Drehung im Viewer fasst
        ''' die RAW-Datei nicht an, der bisherige Schluessel (mtime+Groesse) bliebe also gleich und
        ''' die Kachel haenge fuer immer auf dem ungedrehten Stand. Ein Sidecar-Zeitstempel wuerde das
        ''' zwar auch aufloesen, haengt aber an der Zeitaufloesung des Dateisystems - und wuerde die
        ''' Kachel bei JEDER Rezeptaenderung neu bauen, obwohl von allen Reglern nur die Drehung
        ''' ueberhaupt in der Vorschau sichtbar ist.</summary>
        Private Shared Function SidecarRotationSuffix(filePath As String) As String
            Dim rotation = SidecarRotationFor(filePath)
            Return If(rotation = 0, "", $"_r{rotation}")
        End Function

        ''' <summary>Teil des Cache-Dateinamens fuer das gewaehlte Demosaic-Verfahren, und zwar NUR
        ''' bei RAW-Dateien und NUR abweichend von der Vorgabe.
        '''
        ''' Die Wahl aendert die Pixel, ohne die Datei anzufassen - ohne sie im Namen bliebe eine
        ''' Kachel auf dem alten Verfahren stehen, waehrend das Bild daneben im Editor anders
        ''' aussieht. Dieselbe Ueberlegung wie bei der Drehung aus der Beistelldatei: bei der
        ''' Vorgabe bleibt der Name unveraendert, damit kein vorhandener Cache-Bestand entwertet
        ''' wird. Ein JPEG hat kein Demosaic, dort waere das Suffix nur Ballast.
        '''
        ''' Die X-Trans-Durchgaenge stehen als _x1 oder _x3 dabei, aber nur, wenn sie von dem
        ''' abweichen, was LibRaw vorher aus dem Bayer-Verfahren ableitete
        ''' (AppSettingsService.LegacyRawXTransPasses). Bei dieser Paarung entsteht dasselbe Bild
        ''' wie vor der eigenen Einstellung, und die Kachel heisst wie damals. Ob die Datei X-Trans
        ''' traegt, ist am Namen nicht zu sehen; eine Bayer-Kachel wird deshalb nach einem Wechsel
        ''' der Durchgaenge einmal unnoetig neu gebaut, nie aber eine alte stehen gelassen.</summary>
        Private Shared Function DemosaicSuffix(filePath As String) As String
            If Not RawPreviewService.IsSupportedRaw(filePath) Then Return ""
            Dim algorithm As String
            Dim passes As Integer
            Try
                Dim settings = AppSettingsService.Load()
                algorithm = AppSettingsService.NormalizeRawDemosaicAlgorithm(settings.RawDemosaicAlgorithm)
                passes = AppSettingsService.NormalizeRawXTransPasses(settings.RawXTransPasses)
            Catch
                Return ""
            End Try
            Dim suffix = If(algorithm = AppSettingsService.RawDemosaicDefault, "", $"_d{algorithm}")
            If passes <> AppSettingsService.LegacyRawXTransPasses(algorithm) Then suffix &= $"_x{passes}"
            Return suffix
        End Function

        ''' <summary>Die Kachel, wie die Galerie sie ohne Kachelspeicher zeigt (SVG, ICO, fluechtige
        ''' Pfade, Speicher abgeschaltet oder Schreiben gescheitert): gerechnet, nicht abgelegt.
        ''' <paramref name="filePath"/> darf der Schluessel einer zusaetzlichen Variante sein.
        ''' Nothing, wenn die Datei nicht lesbar ist.</summary>
        Friend Shared Function RenderTileWithoutCache(filePath As String) As Bitmap
            If String.IsNullOrEmpty(filePath) Then Return Nothing
            Return WithVariantOf(filePath, Function(source) If(File.Exists(source), DecodeDirect(source, CancellationToken.None), Nothing))
        End Function

        Private Shared Function DecodeDirect(filePath As String, cancellationToken As CancellationToken) As Bitmap
            Dim width = CurrentCacheWidth()
            Try
                cancellationToken.ThrowIfCancellationRequested()
                If RendersRecipeTile(filePath) Then
                    ' Nicht-RAW mit Rezept: gerechnet wie im Kachelspeicher (TryWriteCacheFile).
                    Dim rendered = TryRenderRecipeSource(filePath, width)
                    If rendered IsNot Nothing Then
                        Using rendered
                            cancellationToken.ThrowIfCancellationRequested()
                            Return ImageProcessor.ToAvaloniaBitmap(rendered)
                        End Using
                    End If
                End If
                If RawPreviewService.IsSupportedRaw(filePath) Then
                    ' Entwickelte RAW-Vorschau (bereits orientiert + Rezept-Geometrie) hat Vorrang.
                    Dim developed = TryRenderDevelopedRawSource(filePath, width)
                    If developed IsNot Nothing Then
                        Using developed
                            cancellationToken.ThrowIfCancellationRequested()
                            Return ImageProcessor.ToAvaloniaBitmap(developed)
                        End Using
                    End If
                    Using preview = OpenRawThumbnailSource(filePath, width)
                        cancellationToken.ThrowIfCancellationRequested()
                        If preview IsNot Nothing Then Return DecodeCorrectedAndResize(preview, width, SidecarRotationFor(filePath), rawContainerPath:=filePath)
                    End Using
                ElseIf SvgPreviewService.IsSupportedSvg(filePath) Then
                    Using preview = SvgPreviewService.ExtractPreview(filePath, width)
                        cancellationToken.ThrowIfCancellationRequested()
                        If preview IsNot Nothing Then Return Bitmap.DecodeToWidth(preview, width)
                    End Using
                ElseIf LayeredArchivePreviewService.IsSupportedLayeredArchive(filePath) Then
                    ' .kra und .ora wie im Kachelspeicher: das Gesamtbild, fehlt es, die kleine Vorschau.
                    Using decoded = ForeignImageDecoder.ToDecodedFormOrNothing(LayeredArchivePreviewService.TryDecodeForTile(filePath))
                        cancellationToken.ThrowIfCancellationRequested()
                        If decoded IsNot Nothing Then Return ResizeDecodedForTile(decoded, width, 0)
                    End Using
                ElseIf ForeignImageDecoder.CanDecode(filePath) Then
                    ' ICO, PSD, TIFF, HEIF und JPEG XL: der Leser dreht selbst (Orientierungs-Tag,
                    ' Container), keine zweite Korrektur - nur die Drehung aus der Beistelldatei,
                    ' die allein PSD kennt. Das Bitmap direkt, ohne PNG dazwischen.
                    Using decoded = ForeignImageDecoder.TryDecode(filePath)
                        cancellationToken.ThrowIfCancellationRequested()
                        If decoded IsNot Nothing Then Return ResizeDecodedForTile(decoded, width, SidecarRotationFor(filePath))
                    End Using
                ElseIf AffinityPreviewService.IsSupportedAffinity(filePath) Then
                    Using preview = AffinityPreviewService.ExtractPreview(filePath)
                        cancellationToken.ThrowIfCancellationRequested()
                        If preview IsNot Nothing Then Return DecodeCorrectedAndResize(preview, width)
                    End Using
                ElseIf FpxService.IsFpx(filePath) Then
                    Using preview = FpxService.ExtractComposite(filePath)
                        cancellationToken.ThrowIfCancellationRequested()
                        If preview IsNot Nothing Then Return DecodeCorrectedAndResize(preview, width)
                    End Using
                ElseIf VideoPreviewService.IsSupportedVideo(filePath) Then
                    Using preview = VideoPreviewService.ExtractPreview(filePath, width)
                        cancellationToken.ThrowIfCancellationRequested()
                        If preview IsNot Nothing Then Return Bitmap.DecodeToWidth(preview, width)
                    End Using
                Else
                    Using stream = File.OpenRead(filePath)
                        cancellationToken.ThrowIfCancellationRequested()
                        Return DecodeCorrectedAndResize(stream, width)
                    End Using
                End If
            Catch ex As OperationCanceledException
                Throw
            Catch
            End Try

            Return Nothing
        End Function

        ''' Löscht die Vorschaubilder desselben Originals, die zu einem anderen Änderungszeitpunkt, einer
        ''' anderen Größe oder Qualität gehören. Beim erstmaligen Befüllen eines Ordners - dem Fall, der
        ''' früher quadratisch war - findet das Verzeichnis nichts und es passiert kein Dateizugriff.
        Private Shared Sub DeleteStaleCacheFiles(folderId As String, folderCachePath As String, imageHash As String, currentCacheFileName As String)
            Dim index = GetFolderFileIndex(folderId)
            For Each staleName In index.GetNames(folderCachePath, imageHash)
                If String.Equals(staleName, currentCacheFileName, StringComparison.OrdinalIgnoreCase) Then Continue For
                Try
                    File.Delete(IO.Path.Combine(folderCachePath, staleName))
                Catch ex As Exception
                    DiagnosticLogService.LogException("ThumbnailCache.DeleteStale", ex)
                End Try
                index.Remove(imageHash, staleName)
            Next
        End Sub

        ''' Irgendein vorhandenes Vorschaubild desselben Originals - veraltet, aber sofort anzeigbar,
        ''' während im Hintergrund das aktuelle erzeugt wird. Gestattet werden nur die wenigen Kandidaten
        ''' aus dem Namensverzeichnis, nicht der ganze Ordner.
        Private Shared Function FindAnyCachedThumbnail(folderId As String, folderCachePath As String, imageHash As String) As String
            Dim names = GetFolderFileIndex(folderId).GetNames(folderCachePath, imageHash)
            If names.Count = 0 Then Return Nothing

            Return names.
                Select(Function(n) IO.Path.Combine(folderCachePath, n)).
                Where(Function(p) File.Exists(p)).
                OrderByDescending(Function(p)
                                      Try
                                          Return File.GetLastWriteTimeUtc(p)
                                      Catch
                                          Return DateTime.MinValue
                                      End Try
                                  End Function).
                FirstOrDefault()
        End Function

        Private Shared Function GetFolderCachePathById(folderId As String) As String
            Return IO.Path.Combine(CacheRoot, folderId)
        End Function

        Private Shared Function GetFolderCacheId(folderPath As String) As String
            Return HashText(NormalizePath(folderPath))
        End Function

        Private Shared Function ResolveCacheId(sourceFolderPath As String, cacheScopeId As String) As String
            If Not String.IsNullOrWhiteSpace(cacheScopeId) Then
                Dim safeScope = cacheScopeId.Trim()
                If safeScope = IO.Path.GetFileName(safeScope) Then Return safeScope
            End If
            Return GetFolderCacheId(sourceFolderPath)
        End Function

        Private Shared Function ResolveCacheDisplayPath(filePath As String, cacheScopeId As String, cacheScopeName As String) As String
            If Not String.IsNullOrWhiteSpace(cacheScopeId) Then
                Return If(String.IsNullOrWhiteSpace(cacheScopeName), cacheScopeId, cacheScopeName)
            End If
            Return IO.Path.GetDirectoryName(filePath)
        End Function

        ' Traegt den Ordner einmal je Sitzung und je Zwischenspeicher-Bereich im Wurzelverzeichnis ein.
        Private Shared Sub EnsureFolderRegistered(folderId As String, folderPath As String)
            If String.IsNullOrEmpty(folderId) OrElse String.IsNullOrEmpty(folderPath) Then Return
            If Not _registeredFolderIds.TryAdd(folderId, True) Then Return
            RegisterFolder(folderId, folderPath)
        End Sub

        Private Shared Sub RegisterFolder(folderId As String, folderPath As String)
            If String.IsNullOrEmpty(folderId) OrElse String.IsNullOrEmpty(folderPath) Then Return
            Try
                Directory.CreateDirectory(CacheRoot)
                SyncLock _rootIndexLock
                    Dim rootIndex = LoadRootIndex()
                    Dim entry = rootIndex.Folders.FirstOrDefault(Function(i) String.Equals(i.Id, folderId, StringComparison.OrdinalIgnoreCase))
                    If entry Is Nothing Then
                        rootIndex.Folders.Add(New ThumbnailCacheFolderIndexEntry With {
                            .Id = folderId,
                            .FolderPath = folderPath,
                            .LastSeenUtc = DateTime.UtcNow
                        })
                    Else
                        entry.FolderPath = folderPath
                        entry.LastSeenUtc = DateTime.UtcNow
                    End If
                    SaveRootIndex(rootIndex)
                End SyncLock
            Catch
            End Try
        End Sub

        Private Shared Sub RemoveFolderFromRootIndex(folderId As String)
            Try
                SyncLock _rootIndexLock
                    Dim rootIndex = LoadRootIndex()
                    rootIndex.Folders = rootIndex.Folders.
                        Where(Function(i) Not String.Equals(i.Id, folderId, StringComparison.OrdinalIgnoreCase)).
                        ToList()
                    SaveRootIndex(rootIndex)
                End SyncLock
            Catch
            End Try
        End Sub

        ''' <summary>Streicht Ordner endgueltig aus dem Wurzelverzeichnis - fuer aufgeraeumte
        ''' Temp-Altlasten. Bleibt der Eintrag stehen, taucht der Ordner in den Einstellungen
        ''' weiter als "Ordner fehlt" auf, obwohl nichts mehr da ist.</summary>
        Private Shared Sub RemoveFoldersFromRootIndex(ids As List(Of String))
            If ids Is Nothing OrElse ids.Count = 0 Then Return
            Try
                SyncLock _rootIndexLock
                    Dim rootIndex = LoadRootIndex()
                    Dim before = rootIndex.Folders.Count
                    rootIndex.Folders.RemoveAll(Function(f) f IsNot Nothing AndAlso
                                                            ids.Contains(f.Id, StringComparer.OrdinalIgnoreCase))
                    If rootIndex.Folders.Count <> before Then SaveRootIndex(rootIndex)
                End SyncLock
                For Each id In ids
                    _registeredFolderIds.TryRemove(id, Nothing)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("ThumbnailCache.RemoveTempFolders", ex)
            End Try
        End Sub

        ''' <summary>Trägt die frisch gezählten Kennzahlen nach. Bewusst getrennt vom Zählen selbst:
        ''' der Index wird nur für den kurzen Lesen-Ändern-Schreiben-Abschnitt gesperrt, nicht für
        ''' den langen Verzeichnisdurchlauf.</summary>
        Private Shared Sub MergeFolderStats(stats As Dictionary(Of String, (Count As Integer, SizeBytes As Long, StampUtc As DateTime)))
            If stats Is Nothing OrElse stats.Count = 0 Then Return
            Try
                Directory.CreateDirectory(CacheRoot)
                SyncLock _rootIndexLock
                    Dim rootIndex = LoadRootIndex()
                    For Each pair In stats
                        Dim entry = rootIndex.Folders.FirstOrDefault(Function(i) String.Equals(i.Id, pair.Key, StringComparison.OrdinalIgnoreCase))
                        If entry Is Nothing Then
                            entry = New ThumbnailCacheFolderIndexEntry With {.Id = pair.Key, .FolderPath = "", .LastSeenUtc = DateTime.UtcNow}
                            rootIndex.Folders.Add(entry)
                        End If
                        entry.ThumbnailCount = pair.Value.Count
                        entry.SizeBytes = pair.Value.SizeBytes
                        entry.StatsStampUtc = pair.Value.StampUtc
                    Next
                    SaveRootIndex(rootIndex)
                End SyncLock
            Catch
            End Try
        End Sub

        Private Shared Function LoadRootIndex() As ThumbnailCacheRootIndex
            Try
                If File.Exists(RootIndexPath) Then
                    Dim loaded = JsonSerializer.Deserialize(Of ThumbnailCacheRootIndex)(File.ReadAllText(RootIndexPath, Encoding.UTF8))
                    If loaded IsNot Nothing AndAlso loaded.Folders IsNot Nothing Then Return loaded
                End If
            Catch
            End Try
            Return New ThumbnailCacheRootIndex()
        End Function

        ''' Erst vollständig danebenschreiben, dann ersetzen: ein Abbruch mitten im Schreiben ließe
        ''' sonst eine abgeschnittene Indexdatei zurück, die LoadRootIndex verwerfen müsste - womit
        ''' sämtliche Ordnerzuordnungen verloren wären.
        Private Shared Sub SaveRootIndex(rootIndex As ThumbnailCacheRootIndex)
            Try
                Directory.CreateDirectory(CacheRoot)
                Dim tempPath = RootIndexPath & ".tmp"
                File.WriteAllText(tempPath, JsonSerializer.Serialize(rootIndex, JsonOptions), Encoding.UTF8)
                File.Move(tempPath, RootIndexPath, overwrite:=True)
            Catch
            End Try
        End Sub

        ''' <summary>Pfad-Schluessel fuer den Cache-Hash. Frueher wurde hier IMMER uppercased -
        ''' auf Linux bekamen damit /Bilder/RAW und /Bilder/raw denselben Cache-Ordner und
        ''' vermischten ihre Thumbnails. PathIdentity ebnet die Schreibweise nur unter Windows ein.
        ''' NEBENWIRKUNG: auf Linux/macOS aendert sich dadurch der Hash bestehender Caches. Sie
        ''' werden einmalig neu aufgebaut; die alten Ordner sind verwaist und lassen sich ueber
        ''' Einstellungen -> Cache leeren entfernen.</summary>
        Private Shared Function NormalizePath(path As String) As String
            Return PathIdentity.Normalize(path)
        End Function

        Private Shared Function HashText(value As String) As String
            Using sha = SHA1.Create()
                Dim bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(If(value, "")))
                Return String.Concat(bytes.Select(Function(b) b.ToString("x2")))
            End Using
        End Function

        ''' <summary>Nimmt die abgelegten Kacheln mit, wenn eine Datei oder ein ganzer Ordner an einen
        ''' anderen Ort gewandert ist. Gibt zurück, wie viele Kacheln umbenannt wurden.
        '''
        ''' WARUM ÜBERHAUPT: Im Namen jeder Kachel steckt der Hash des vollen QUELLPFADES
        ''' (<see cref="HashText"/> über den normalisierten Pfad), und der Ordner darüber trägt den
        ''' Hash des Ordnerpfades. Ein Umzug macht damit jede Kachel des Baumes unauffindbar: sie
        ''' würden alle neu gerechnet und die alten blieben als Müll liegen. Bei einem großen Ordner
        ''' sind das Minuten Arbeit und hunderte Megabyte für nichts.
        '''
        ''' GEGANGEN WIRD ÜBER DIE ECHTEN DATEIEN AM ZIEL, nicht über den Zwischenspeicher. Aus dem
        ''' Namen einer Kachel lässt sich der Pfad nicht zurückrechnen - ein Hash ist einwegig. Für
        ''' jede Datei, die jetzt am Ziel liegt, ist der alte Pfad dagegen bekannt: Zielpfad mit
        ''' zurückgetauschtem Präfix. Nebenbei zieht so nur um, was es wirklich gibt.
        '''
        ''' UNTERORDNER HABEN EIGENE VERZEICHNISSE, je eines je Ordnerpfad. Deshalb steigt der Weg
        ''' rekursiv und behandelt jeden Ordner für sich - ein einzelnes Umbenennen des obersten
        ''' Verzeichnisses ließe alles darunter zurück.</summary>
        Public Shared Function MoveCachedThumbnails(oldPath As String, newPath As String) As Integer
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) Then Return 0
            ' Die Wurzel wird abgewiesen, wie beim Katalog: von dort aus wuerde der Weg ueber JEDEN
            ' Ordner des Datentraegers steigen (siehe LibraryService.MoveCatalogEntries).
            If PathIdentity.IsFilesystemRoot(oldPath) OrElse PathIdentity.IsFilesystemRoot(newPath) Then Return 0
            Dim source = oldPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Dim target = newPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            If source.Length = 0 OrElse target.Length = 0 Then Return 0
            If String.Equals(source, target, StringComparison.Ordinal) Then Return 0
            Models.ImageItem.ForgetRetainedThumbnails(source)
            Models.ImageItem.ForgetRetainedThumbnails(target)

            Try
                If File.Exists(target) Then
                    ' Eine EINZELNE Datei nimmt nur ihre eigenen Kacheln mit. Der Umzug des ganzen
                    ' Verzeichnisses naehme die aller Nachbarn mit, im selben Ordner loeschte er sie.
                    Return MoveOneFileCache(source, target)
                End If
                If Not Directory.Exists(target) Then Return 0

                Return MoveFolderCaches(source, target, target)
            Catch ex As Exception
                DiagnosticLogService.LogException("Thumbnails.Umzug", ex)
                Return 0
            End Try
        End Function

        ''' <summary>Wie <see cref="MoveCachedThumbnails"/>, fuer das Stapel-Umbenennen: dort liegen die
        ''' Dateien schon alle unter ihrem neuen Namen (<paramref name="actualPath"/>), waehrend die
        ''' Kacheln bei einem Tausch erst auf einen Zwischennamen gehen. Unter
        ''' <paramref name="newPath"/> muss deshalb nichts liegen.</summary>
        Friend Shared Function MoveCachedThumbnailsForBatch(oldPath As String, newPath As String, actualPath As String,
                                                            isFolder As Boolean) As Integer
            Models.ImageItem.ForgetRetainedThumbnails(oldPath)
            Models.ImageItem.ForgetRetainedThumbnails(newPath)
            Try
                If isFolder Then Return MoveFolderCaches(oldPath, newPath, actualPath)
                Return MoveOneFileCache(oldPath, newPath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Thumbnails.Umzug", ex)
                Return 0
            End Try
        End Function

        ''' <summary>Der Umzug eines Ordners samt allem darunter. <paramref name="actual"/> ist der Ort,
        ''' an dem er auf der Platte liegt: dort steht, welche Dateien und Unterordner es gibt.</summary>
        Private Shared Function MoveFolderCaches(source As String, target As String, actual As String) As Integer
            Dim moved = 0
            For Each actualFolder In EnumerateFoldersForCacheMove(actual)
                ' Der alte und der neue Ordnerpfad dazu: Praefix tauschen.
                Dim rest = actualFolder.Substring(actual.Length).TrimStart(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                Dim sourceFolder = If(rest.Length = 0, source, IO.Path.Combine(source, rest))
                Dim targetFolder = If(rest.Length = 0, target, IO.Path.Combine(target, rest))
                Dim files As String()
                Try
                    files = Directory.GetFiles(actualFolder)
                Catch
                    Continue For
                End Try
                moved += MoveOneFolderCache(sourceFolder, targetFolder,
                                            files.Select(Function(f) IO.Path.Combine(targetFolder, IO.Path.GetFileName(f))).ToArray())
            Next
            Return moved
        End Function

        ''' <summary>Die Zielordner eines Umzugs: der Ordner selbst und alles darunter. Selbst
        ''' gestiegen und nicht über AllDirectories - ein einziger unlesbarer Unterordner bräche den
        ''' ganzen Umzug ab, und dann wäre die Hälfte umgezogen (siehe CatalogIndexRunner).</summary>
        Private Shared Iterator Function EnumerateFoldersForCacheMove(root As String) As IEnumerable(Of String)
            Dim pending As New Queue(Of String)()
            pending.Enqueue(root)
            While pending.Count > 0
                Dim current = pending.Dequeue()
                Yield current
                Dim children As String()
                Try
                    children = Directory.GetDirectories(current)
                Catch
                    Continue While
                End Try
                For Each child In children
                    pending.Enqueue(child)
                Next
            End While
        End Function

        ''' <summary>Der Umzug EINER Datei: nur ihre Kacheln, in das Verzeichnis ihres neuen Ordners
        ''' und unter ihren neuen Namen.</summary>
        Private Shared Function MoveOneFileCache(source As String, target As String) As Integer
            Dim sourceFolder = IO.Path.GetDirectoryName(source), targetFolder = IO.Path.GetDirectoryName(target)
            If String.IsNullOrEmpty(sourceFolder) OrElse String.IsNullOrEmpty(targetFolder) Then Return 0
            Dim oldFolderId = GetFolderCacheId(sourceFolder), newFolderId = GetFolderCacheId(targetFolder)
            Dim oldCacheDir = GetFolderCachePathById(oldFolderId), newCacheDir = GetFolderCachePathById(newFolderId)
            If Not Directory.Exists(oldCacheDir) Then Return 0
            Dim oldHash = HashText(NormalizePath(source)), newHash = HashText(NormalizePath(target))
            ' Unter Windows aendert ein Umbenennen nur der Schreibweise den Schluessel nicht.
            If String.Equals(oldHash, newHash, StringComparison.Ordinal) Then Return 0
            Dim cachedFiles = Directory.GetFiles(oldCacheDir, oldHash & "_*")
            If cachedFiles.Length = 0 Then Return 0
            Directory.CreateDirectory(newCacheDir)
            Dim moved = 0
            For Each cached In cachedFiles
                Try
                    File.Move(cached, IO.Path.Combine(newCacheDir, newHash & IO.Path.GetFileName(cached).Substring(oldHash.Length)), overwrite:=True)
                    moved += 1
                Catch
                End Try
            Next
            RegisterFolder(newFolderId, targetFolder)
            _folderFileIndexes.TryRemove(oldFolderId, Nothing)
            _folderFileIndexes.TryRemove(newFolderId, Nothing)
            Return moved
        End Function

        ''' <summary>Der Umzug EINES Ordners: jede Kachel auf ihren neuen Namen, danach das
        ''' Verzeichnis selbst auf seine neue Kennung.</summary>
        Private Shared Function MoveOneFolderCache(sourceFolder As String, targetFolder As String,
                                                   targetFiles As IEnumerable(Of String)) As Integer
            If String.IsNullOrEmpty(sourceFolder) OrElse String.IsNullOrEmpty(targetFolder) Then Return 0
            Dim oldFolderId = GetFolderCacheId(sourceFolder)
            Dim newFolderId = GetFolderCacheId(targetFolder)
            ' Dieselbe Kennung (unter Windows bei einem Umbenennen nur der Schreibweise): das
            ' Verzeichnis ist schon das richtige, und das Zusammenlegen unten loeschte es.
            If String.Equals(oldFolderId, newFolderId, StringComparison.Ordinal) Then
                RegisterFolder(newFolderId, targetFolder)
                Return 0
            End If
            Dim oldCacheDir = GetFolderCachePathById(oldFolderId)
            If Not Directory.Exists(oldCacheDir) Then Return 0
            Dim newCacheDir = GetFolderCachePathById(newFolderId)

            ' ZUERST das Verzeichnis, dann die Dateien darin: andersherum lägen die neu benannten
            ' Kacheln kurzzeitig im alten Verzeichnis, und ein Abbruch dazwischen liesse sie dort
            ' unauffindbar zurück.
            Try
                If Directory.Exists(newCacheDir) Then
                    ' Am Ziel liegt schon ein Zwischenspeicher. Zusammenlegen statt ersetzen: was
                    ' dort steht, gehoert zu Dateien, die es am Ziel gab, bevor unsere kamen.
                    For Each cached In Directory.GetFiles(oldCacheDir)
                        Dim ziel = IO.Path.Combine(newCacheDir, IO.Path.GetFileName(cached))
                        Try
                            File.Move(cached, ziel, overwrite:=True)
                        Catch
                        End Try
                    Next
                    Try
                        Directory.Delete(oldCacheDir, recursive:=True)
                    Catch
                    End Try
                Else
                    Directory.Move(oldCacheDir, newCacheDir)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Thumbnails.UmzugVerzeichnis", ex)
                Return 0
            End Try

            Dim moved = 0
            For Each targetFile In If(targetFiles, Enumerable.Empty(Of String)())
                Dim fileName = IO.Path.GetFileName(targetFile)
                If String.IsNullOrEmpty(fileName) Then Continue For
                Dim oldFilePath = IO.Path.Combine(sourceFolder, fileName)
                Dim oldHash = HashText(NormalizePath(oldFilePath))
                Dim newHash = HashText(NormalizePath(targetFile))
                If String.Equals(oldHash, newHash, StringComparison.Ordinal) Then Continue For
                Dim treffer As String()
                Try
                    treffer = Directory.GetFiles(newCacheDir, oldHash & "_*")
                Catch
                    Continue For
                End Try
                For Each cached In treffer
                    Try
                        Dim renamed = newHash & IO.Path.GetFileName(cached).Substring(oldHash.Length)
                        File.Move(cached, IO.Path.Combine(newCacheDir, renamed), overwrite:=True)
                        moved += 1
                    Catch
                    End Try
                Next
            Next

            ' Der Wurzelindex fuehrt Kennung und Anzeigepfad, der Datei-Index je Ordner liegt nur im
            ' Speicher - der wird verworfen, nicht umgeschrieben.
            RegisterFolder(newFolderId, targetFolder)
            RemoveFolderFromRootIndex(oldFolderId)
            _registeredFolderIds.TryRemove(oldFolderId, Nothing)
            _folderFileIndexes.TryRemove(oldFolderId, Nothing)
            _folderFileIndexes.TryRemove(newFolderId, Nothing)
            Return moved
        End Function

    End Class

End Namespace
