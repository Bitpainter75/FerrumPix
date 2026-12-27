Imports System
Imports System.ComponentModel
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace Models

    Public Class ImageItem
        Implements INotifyPropertyChanged

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged

        Protected Sub RaisePropertyChanged(<CallerMemberName> Optional name As String = "")
            RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(name))
            ' Die Angabenzeile unter der Kachel setzt sich aus diesen Werten zusammen. An EINER
            ' Stelle nachgezogen statt in jedem Setter: sonst fehlte die Meldung genau bei dem
            ' Wert, an den beim Schreiben niemand gedacht hat.
            If CaptionSources.Contains(name) Then RaiseCaptionChanged()
            ' Das Seitenverhaeltnis ist abgeleitet; gebunden wird es von den Filmstreifen, deren
            ' Kachelbreite ihm folgen kann.
            If name = NameOf(Thumbnail) OrElse name = NameOf(ImageWidth) OrElse name = NameOf(ImageHeight) Then
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(DisplayAspectRatio)))
            End If
        End Sub

        Private Shared ReadOnly CaptionSources As New HashSet(Of String)(StringComparer.Ordinal) From {
            NameOf(DateText), NameOf(DateFileCreatedText), NameOf(DateExifTakenText),
            NameOf(DimensionsText), NameOf(FileSizeText), NameOf(ExifCamera), NameOf(ExifLens),
            NameOf(ExifFocalLength), NameOf(ExifAperture), NameOf(ExifShutterSpeed), NameOf(ExifIso),
            NameOf(PlaceCity), NameOf(PlaceCountry), NameOf(CatalogPlace)}

        ''' <summary>Laesst Kachel und Listenzeile ihre Angaben neu lesen - nach einer geaenderten
        ''' Wahl in den Einstellungen oder einem neuen Datumsformat.</summary>
        Public Sub RaiseCaptionChanged()
            For Each captionName In CaptionNames
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(captionName))
            Next
        End Sub

        Private Shared ReadOnly CaptionNames As String() = {
            NameOf(CaptionRow1Left), NameOf(CaptionRow1Right), NameOf(CaptionRow2Left),
            NameOf(CaptionRow2Right), NameOf(CaptionRow3Left), NameOf(CaptionRow3Right),
            NameOf(HasCaptionRow1), NameOf(HasCaptionRow2), NameOf(HasCaptionRow3)}

        Private Const BackgroundThumbnailPriority As Integer = 0
        Private Const ViewportThumbnailPriority As Integer = 100

        ''' <summary>Mit welcher Dringlichkeit die Oberflaeche erfaehrt, dass eine Kachel fertig ist
        ''' oder verdraengt wurde.
        '''
        ''' EINE Stelle fuer alle sechs Meldungen, und das ist der ganze Zweck dieser Zeile: die
        ''' Stufe stand vorher sechsmal einzeln im Quelltext, viermal davon in derselben
        ''' wiederholten Zeile. Wer sie beurteilen oder aendern will, soll sie an einer Stelle
        ''' finden und nicht an sechsen suchen muessen.
        '''
        ''' <para>Background heisst: die Meldung kommt dran, wenn sonst nichts mehr ansteht - beim
        ''' Start also nach Aufbau, Layout und Uebersetzung aller Kacheln. Input statt Background
        ''' war ausprobiert und brachte an der laufenden Anwendung nichts; die Stufe ist damit eine
        ''' offene Entscheidung und kein Fehler. Bei der VERDRAENGUNG kommt ein zweiter Grund dazu:
        ''' dort wird das Bitmap nach der Meldung entsorgt, und das darf nicht mitten in einem
        ''' Layoutdurchlauf geschehen.</para></summary>
        Private Shared ReadOnly ThumbnailReadyPriority As DispatcherPriority = DispatcherPriority.Background
        Private Const MaxParallelThumbnailJobs As Integer = 4
        ' Immich-Thumbnails sind NETZ-Abrufe (Latenz statt CPU/Platte): mit der lokalen
        ' Decode-Parallelitaet von 4 fuellte sich der Viewport eines 30k-Albums sekundenlang
        ' (40+ Kacheln x Latenz / 4). Hoehere Parallelitaet kostet hier fast nichts - die
        ' Worker warten auf den Server, der geteilte HttpClient poolt die Verbindungen.
        Private Const MaxParallelImmichThumbnailJobs As Integer = 12
        ' Ein Worker, der gerade eine Hintergrund-Regenerierung (voller Decode+Resize+Encode)
        ' begonnen hat, prüft die Warteschlange erst wieder, wenn diese fertig ist - er kann also
        ' nicht "unterbrochen" werden, sobald neue Viewport-Anfragen eintreffen. Deshalb wird
        ' Hintergrundarbeit auf einen einzelnen Worker gedeckelt, damit immer genug freie Kapazität
        ' bleibt, um frisch sichtbare Bilder sofort (mit einem neuen Worker) zu bedienen, statt auf
        ' einen bereits blockierten Worker warten zu müssen, und damit die Whole-Folder-Vorladung
        ' nicht mehrere CPU-Kerne gleichzeitig auslastet.
        Private Const MaxConcurrentBackgroundJobs As Integer = 1
        Private Shared ReadOnly _thumbnailQueueLock As New Object()
        ' Zwei getrennte Warteschlangen: was im sichtbaren Bereich liegt, und der Rest. Die
        ' Arbeiter nehmen IMMER zuerst aus der sichtbaren, innerhalb einer Schlange das zuletzt
        ' Eingereihte zuerst - beim Scrollen ist das die Zeile, die gerade ins Bild kommt.
        Private Shared ReadOnly _viewportQueue As New List(Of ImageItem)()
        Private Shared ReadOnly _backgroundQueue As New List(Of ImageItem)()
        Private Shared _runningThumbnailWorkers As Integer = 0
        Private Shared _runningBackgroundWorkers As Integer = 0

        ''' Was die Lader gerade in Arbeit haben. Unter _thumbnailQueueLock.
        Private Shared ReadOnly _loadingItems As New HashSet(Of ImageItem)()

        ''' <summary>Wie viele Vorschaubilder noch ausstehen - sichtbare und vorsorgliche zusammen,
        ''' auch die, die nur von der Platte zu holen sind. Sagt anderer Arbeit an Bildern, dass die
        ''' Galerie beschaeftigt ist; die Fusszeile nimmt <see cref="CountThumbnailsToBuild"/>.</summary>
        Public Shared ReadOnly Property PendingThumbnails As Integer
            Get
                SyncLock _thumbnailQueueLock
                    Return _viewportQueue.Count + _backgroundQueue.Count + _runningThumbnailWorkers
                End SyncLock
            End Get
        End Property

        Private Const BuildNeedUnknown As Integer = 0
        Private Const BuildNeedYes As Integer = 1
        Private Const BuildNeedNo As Integer = 2

        ''' <summary>Muss die Kachel dieses Elements gerechnet werden (eines der drei Zeichen oben)?
        ''' Unter _thumbnailQueueLock.</summary>
        Private _buildNeed As Integer = BuildNeedUnknown
        Private Shared _buildNeedLookupRunning As Boolean = False
        Private Shared _lastBuildCount As Integer = 0

        ''' <summary>Wie viele der ausstehenden Vorschaubilder wirklich ERST ENTSTEHEN muessen, fuer
        ''' die Fusszeile der Galerie. Fertige Kacheln, die nur zu laden sind, zaehlen nicht.
        '''
        ''' Neu Eingereihtes klaert ein einzelner Hintergrundlauf (<see cref="LookUpBuildNeed"/>).
        ''' Solange das meiste ungeklaert ist, bleibt die letzte Zahl stehen: sonst stuende nach dem
        ''' Oeffnen eines Ordners kurz eine 1 da und dann erst die richtige.</summary>
        Public Shared Function CountThumbnailsToBuild() As Integer
            Dim unknown As New List(Of ImageItem)()
            Dim count = 0
            SyncLock _thumbnailQueueLock
                Dim waiting = _loadingItems.Where(Function(i) Not i._inViewportQueue AndAlso Not i._inBackgroundQueue)
                For Each item In _viewportQueue.Concat(_backgroundQueue).Concat(waiting)
                    If item._buildNeed = BuildNeedYes Then count += 1
                    If item._buildNeed = BuildNeedUnknown Then unknown.Add(item)
                Next
                If unknown.Count > count Then count = _lastBuildCount
                _lastBuildCount = count
                If unknown.Count = 0 OrElse _buildNeedLookupRunning Then Return count
                _buildNeedLookupRunning = True
            End SyncLock
            Task.Run(Sub() LookUpBuildNeed(unknown))
            Return count
        End Function

        ''' <summary>Klaert fuer eingereihte Elemente, ob ihre Kachel schon daliegt. Nur oertliche
        ''' Ablagen, nie die Freigabe oder der Server. Ordner fuer Ordner, damit deren
        ''' Namensverzeichnisse nicht mehrfach gelesen werden, und erst am Ende eingetragen: sonst
        ''' zaehlte die Fusszeile waehrenddessen hoch.</summary>
        Private Shared Sub LookUpBuildNeed(items As List(Of ImageItem))
            Dim found As New List(Of KeyValuePair(Of ImageItem, Integer))(items.Count)
            Try
                For Each item In items.OrderBy(Function(i) Path.GetDirectoryName(i._filePath), StringComparer.Ordinal)
                    found.Add(New KeyValuePair(Of ImageItem, Integer)(item, If(item.LacksStoredThumbnail(), BuildNeedYes, BuildNeedNo)))
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Thumbnail.BuildNeed", ex)
            Finally
                SyncLock _thumbnailQueueLock
                    For Each entry In found
                        ' Der Lader weiss es inzwischen vielleicht genauer.
                        If entry.Key._buildNeed = BuildNeedUnknown Then entry.Key._buildNeed = entry.Value
                    Next
                    _buildNeedLookupRunning = False
                End SyncLock
            End Try
        End Sub

        Private Function LacksStoredThumbnail() As Boolean
            If _immichAssetId IsNot Nothing Then Return Not ImmichService.HasCachedThumbnail(_immichAssetId, _immichUpdatedAt)
            If _nextcloudFileId IsNot Nothing Then Return Not NextcloudService.HasCachedThumbnail(_nextcloudFileId, _nextcloudETag)
            ' Ohne Laufwerk entsteht nichts.
            If IsOffline Then Return False
            Dim modified As DateTime? = Nothing
            If _fileInfoLoaded Then modified = DateModified
            Return ThumbnailCacheService.NeedsBuild(ItemPath, modified, FileSize, _thumbnailCacheScopeId)
        End Function

        Private Sub SetBuildNeed(value As Integer, generation As Integer)
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration = generation Then _buildNeed = value
            End SyncLock
        End Sub

        Private _filePath As String
        Public Property FilePath As String
            Get
                Return _filePath
            End Get
            Set(value As String)
                If String.Equals(_filePath, value, StringComparison.Ordinal) Then Return
                _filePath = value
                _extensionLower = Nothing
                RaisePropertyChanged()
            End Set
        End Property

        Private _variantId As String = ""
        Private _variantName As String = Nothing

        ''' <summary>Die Kennung der zusaetzlichen Variante, die diese Kachel zeigt; leer fuer die
        ''' Standardvariante, also die Datei selbst. <see cref="FilePath"/> ist in beiden Faellen der
        ''' Pfad der Datei.</summary>
        Public ReadOnly Property VariantId As String
            Get
                Return _variantId
            End Get
        End Property

        Public ReadOnly Property IsVariant As Boolean
            Get
                Return _variantId.Length > 0
            End Get
        End Property

        ''' <summary>Woran dieses Element zu erkennen ist: der Pfad der Datei, bei einer
        ''' zusaetzlichen Variante ihr Schluessel (Services.VariantKey). Das ist die Zeichenkette, die
        ''' an Betrachter, Editor, Katalog, Begleitdatei und Kachelspeicher geht, wenn DIESE Kachel
        ''' gemeint ist und nicht bloss ihre Datei.</summary>
        Public ReadOnly Property ItemPath As String
            Get
                Return Services.VariantKey.Make(_filePath, _variantId)
            End Get
        End Property

        ''' <summary>Der Name der zusaetzlichen Variante; leer fuer die Standardvariante.</summary>
        Public Property VariantName As String
            Get
                If _variantName Is Nothing Then
                    _variantName = If(_variantId.Length = 0, "", Services.RawSidecarService.VariantName(ItemPath))
                End If
                Return _variantName
            End Get
            Set(value As String)
                _variantName = If(value, "")
                If _variantId.Length > 0 Then FileName = VariantFileName(IO.Path.GetFileName(_filePath), _variantName)
            End Set
        End Property

        ''' <summary>Der Name unter der Kachel einer zusaetzlichen Variante: der der Datei, dahinter
        ''' der der Variante in Klammern. So steht sie in jeder Sortierung nach Namen direkt hinter
        ''' ihrer Datei.</summary>
        Public Shared Function VariantFileName(fileName As String, variantName As String) As String
            Return If(String.IsNullOrEmpty(variantName), fileName, fileName & " (" & variantName & ")")
        End Function

        Private _extensionLower As String = Nothing

        ''' <summary>Die Dateiendung, einmal kleingeschrieben. Der RAW-Filter der Galerie rief sonst
        ''' `IO.Path.GetExtension(...).ToLowerInvariant` pro Element bei jedem Filterlauf - also bei jedem
        ''' Tastendruck in der Suche, über den ganzen Ordner.</summary>
        Public ReadOnly Property ExtensionLower As String
            Get
                If _extensionLower Is Nothing Then
                    _extensionLower = If(_filePath Is Nothing, "", IO.Path.GetExtension(_filePath).ToLowerInvariant())
                End If
                Return _extensionLower
            End Get
        End Property

        Private _fileName As String
        Public Property FileName As String
            Get
                Return _fileName
            End Get
            Set(value As String)
                If String.Equals(_fileName, value, StringComparison.Ordinal) Then Return
                _fileName = value
                RaisePropertyChanged()
                InvalidateSearchText()
            End Set
        End Property

        Public Property FileSize As Long
        Public Property DateModified As DateTime
        Public Property IsFolder As Boolean
        Public Property IsParentFolderEntry As Boolean
        Private _tags As New List(Of String)()
        Public Property Tags As List(Of String)
            Get
                Return _tags
            End Get
            Set(value As List(Of String))
                _tags = If(value, New List(Of String)())
                RaisePropertyChanged()
                InvalidateSearchText()
            End Set
        End Property

        Private _catalogSearchText As String = ""
        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber, Quellenangabe und
        ''' Urheberrechtshinweis aus dem Katalog als EIN Text (LibraryImageMeta.CatalogSearchText).
        ''' Nur fuer die Suche der Galerie; die Werte selbst stehen in der Datei und im Katalog. Der
        ''' Ort kommt NICHT hierher, er steht schon am Element (SetCatalogPlace).</summary>
        Public Property CatalogSearchText As String
            Get
                Return _catalogSearchText
            End Get
            Set(value As String)
                value = If(value, "")
                If String.Equals(_catalogSearchText, value, StringComparison.Ordinal) Then Return
                _catalogSearchText = value
                InvalidateSearchText()
            End Set
        End Property

        ''' <summary>Kopfzeile einer Gruppe in der Gruppenansicht. Ein solcher Eintrag steht NUR im
        ''' Anzeigefenster der Ansicht, nie in Items oder im Gesamtbestand - er hat keine Datei, keine
        ''' Auswahl und kein Vorschaubild. Aufgebaut wird er ueber CreateGroupHeader.</summary>
        Public Property IsGroupHeader As Boolean

        ''' <summary>Beschriftung der Gruppenkopfzeile, etwa "Dienstag, 12. August 2026".</summary>
        Public Property GroupTitle As String

        ''' <summary>Zweite Zeile der Gruppenkopfzeile, etwa "24 Bilder".</summary>
        Public Property GroupCountText As String

        Public ReadOnly Property IsSelectableEntry As Boolean
            Get
                Return Not IsParentFolderEntry AndAlso Not IsGroupHeader
            End Get
        End Property

        Public ReadOnly Property IsImage As Boolean
            Get
                Return Not IsFolder AndAlso Not IsGroupHeader
            End Get
        End Property

        ''' <summary>True, wenn dieses Item ein Immich-Asset repräsentiert (kein lokaler Dateipfad).
        ''' FilePath trägt dann nur den Original-Dateinamen zur Endungserkennung.</summary>
        Public ReadOnly Property IsImmichAsset As Boolean
            Get
                Return _immichAssetId IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property ImmichAssetId As String
            Get
                Return _immichAssetId
            End Get
        End Property

        ''' <summary>True, wenn dieses Element auf einem Nextcloud-Server liegt.</summary>
        Public ReadOnly Property IsNextcloudAsset As Boolean
            Get
                Return _nextcloudFileId IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property NextcloudFileId As String
            Get
                Return _nextcloudFileId
            End Get
        End Property

        Public ReadOnly Property NextcloudPath As String
            Get
                Return _nextcloudPath
            End Get
        End Property

        ''' <summary>Was beim Holen der Rezeptdatei (.fpxmp) vom Server herauskam; Nothing, solange
        ''' nicht geholt wurde. Der Editor schreibt danach nur mit passender Bedingung zurück
        ''' (NextcloudService.PutSidecarAsync), und ein gescheiterter Abruf wird beim nächsten
        ''' EnsureLocalOriginalAsync nachgeholt.</summary>
        Public Property NextcloudSidecarState As NextcloudService.SidecarFetchState?
        ''' <summary>ETag der Rezeptdatei auf dem Server, aus derselben Antwort. Nicht der des Bildes.</summary>
        Public Property NextcloudSidecarETag As String = ""

        ''' <summary>Der Stand der Datei auf dem Server, wie er beim Laden der Kachel galt. Er
        ''' entwertet nicht nur die zwischengespeicherte Kachel: wer das Original ersetzt, schickt ihn
        ''' als Bedingung mit, damit eine zwischenzeitliche Aenderung von woanders nicht lautlos
        ''' ueberschrieben wird.</summary>
        Public ReadOnly Property NextcloudETag As String
            Get
                Return _nextcloudETag
            End Get
        End Property

        Private _nextcloudLocalPath As String = ""

        ''' <summary>Der lokale Temp-Pfad des zuletzt geholten Originals, gleich von welchem Server.
        ''' EINE Eigenschaft fuer beide Quellen, damit Infopanel, Stapel und Betrachter nicht je
        ''' Quelle einen eigenen Zweig brauchen.</summary>
        Public Property RemoteLocalPath As String
            Get
                Return If(IsNextcloudAsset, _nextcloudLocalPath, ImmichLocalPath)
            End Get
            Set(value As String)
                If IsNextcloudAsset Then
                    _nextcloudLocalPath = If(value, "")
                Else
                    ImmichLocalPath = value
                End If
            End Set
        End Property

        ''' <summary>Stellt sicher, dass das Original als lokale Datei vorliegt, und liefert deren
        ''' Pfad. Fuer lokale Elemente ist das der eigene Pfad, fuer Serverelemente eine Temp-Kopie.
        '''
        ''' Der EINE Weg fuer alle Aufrufer, die eine Datei brauchen (Aufnahmedaten, Histogramm,
        ''' Stapelverarbeitung): eine schon geholte Kopie wird wiederverwendet, statt sie ein
        ''' zweites Mal ueber die Leitung zu ziehen.</summary>
        Public Async Function EnsureLocalOriginalAsync() As Task(Of String)
            If Not IsRemoteAsset Then Return FilePath
            Dim vorhanden = RemoteLocalPath
            If Not String.IsNullOrEmpty(vorhanden) AndAlso IO.File.Exists(vorhanden) Then
                ' Das Original ist schon da. Ist die Rezeptdatei beim ersten Mal nicht zu holen
                ' gewesen, jetzt nachholen: sonst bliebe der Stand für immer unbekannt, und der
                ' Editor könnte das Rezept nie speichern.
                If IsNextcloudAsset AndAlso NextcloudSidecarState.HasValue AndAlso
                   NextcloudSidecarState.Value = NextcloudService.SidecarFetchState.Failed Then
                    Await FetchNextcloudSidecarAsync(vorhanden, keepExistingLocal:=True).ConfigureAwait(False)
                End If
                Return vorhanden
            End If

            ' ConfigureAwait(False) ist hier PFLICHT: ohne es haengt die Fortsetzung am aufrufenden
            ' Kontext. Wer die Funktion von einem Faden mit Avalonia-Kontext aus abwartet, statt sie
            ' durchzureichen, steht dann fuer immer - beobachtet im Pruefstand, der einen solchen
            ' Kontext hat, aber keine laufende Schleife. Es gibt hier nichts, was auf den UI-Faden
            ' gehoert; die Aufrufer melden ihre Anzeige selbst.
            Dim geholt As String = Nothing
            If IsNextcloudAsset Then
                ' Im Papierkorb kennt Memories die Datei nicht mehr - der Weg ueber api/stream liefe
                ' ins Leere. Geholt wird sie dort direkt vom Eintrag im Papierkorb-Baum.
                geholt = If(IsTrashed AndAlso Not String.IsNullOrEmpty(NextcloudTrashUrl),
                            Await NextcloudService.DownloadTrashOriginalToTempAsync(NextcloudTrashUrl, FileName).ConfigureAwait(False),
                            Await NextcloudService.DownloadOriginalToTempAsync(_nextcloudFileId, FileName).ConfigureAwait(False))
            Else
                geholt = Await ImmichService.DownloadOriginalToTempAsync(_immichAssetId, _immichOriginalFileName).ConfigureAwait(False)
            End If
            If Not String.IsNullOrEmpty(geholt) Then RemoteLocalPath = geholt

            ' Die Begleitdatei gleich mitnehmen und NEBEN die Temp-Kopie legen. Damit findet die
            ' vorhandene Kette sie von selbst - es braucht keinen eigenen Zweig fuer "Rezept vom
            ' Server". Ohne das waere ein gespeichertes Rezept beim naechsten Oeffnen unsichtbar,
            ' und Speichern haette keinen Sinn.
            If IsNextcloudAsset AndAlso Not String.IsNullOrEmpty(geholt) Then
                Await FetchNextcloudSidecarAsync(geholt, keepExistingLocal:=False).ConfigureAwait(False)
            End If
            Return geholt
        End Function

        ''' <summary>Holt die Rezeptdatei neben die Temp-Kopie <paramref name="localCopy"/> und merkt
        ''' sich Stand und ETag (<see cref="NextcloudSidecarState"/>). Nur für Formate mit
        ''' Begleitdatei (RAW, PSD).</summary>
        Private Async Function FetchNextcloudSidecarAsync(localCopy As String, keepExistingLocal As Boolean) As Task
            If Not RawSidecarService.IsReadOnlyFormat(localCopy) Then Return
            Try
                ' Der Pfad im Dateibaum kommt erst mit den Einzelheiten; hier wird er gebraucht,
                ' also notfalls jetzt geholt.
                If String.IsNullOrEmpty(_nextcloudPath) Then
                    Dim info = Await NextcloudService.GetInfoAsync(_nextcloudFileId).ConfigureAwait(False)
                    If info IsNot Nothing AndAlso Not String.IsNullOrEmpty(info.FileName) Then _nextcloudPath = info.FileName
                End If
                If String.IsNullOrEmpty(_nextcloudPath) Then
                    NextcloudSidecarState = NextcloudService.SidecarFetchState.Failed
                    Return
                End If
                Dim fetched = Await NextcloudService.FetchSidecarAsync(_nextcloudPath, RawSidecarService.SidecarPathFor(localCopy),
                                                                       keepExistingLocal:=keepExistingLocal).ConfigureAwait(False)
                NextcloudSidecarState = fetched.State
                NextcloudSidecarETag = fetched.ETag
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageItem.NextcloudRezept", ex)
                NextcloudSidecarState = NextcloudService.SidecarFetchState.Failed
            End Try
        End Function

        ''' <summary>True, wenn die Datei auf einem Laufwerk liegt, das gerade nicht erreichbar ist,
        ''' oder in einem Ordner, den es nicht mehr gibt (<see cref="IsFolderMissing"/>), und das
        ''' Element deshalb allein aus dem Katalog stammt (Galerie offline, siehe FolderListing).
        ''' Gesetzt beim Bauen, bevor irgendetwas bindet.
        '''
        ''' Ein solches Element fasst die Datei NIE an: keine Dateidaten (sie kommen aus dem
        ''' Katalog), keine Beistelldatei, die Kachel nur aus dem Zwischenspeicher, und jede
        ''' Dateioperation ist aus. Auf einer haengenden Freigabe kostete schon der Blick darauf
        ''' Sekunden je Kachel.
        '''
        ''' NUR FUER LOKALE DATEIEN. Ein Serverbild (Immich, Nextcloud) ist nie offline in diesem
        ''' Sinn: wie es sich bei einem nicht erreichbaren Server verhaelt, regeln seine eigenen
        ''' Wege, und daran aendert dieser Vermerk nichts. Gesetzt auf einem Serverbild bleibt er
        ''' deshalb wirkungslos.</summary>
        Public Property IsOffline As Boolean
            Get
                Return _isOffline AndAlso Not IsRemoteAsset
            End Get
            Set(value As Boolean)
                If _isOffline = value Then Return
                _isOffline = value
                RaiseOfflineStateChanged()
            End Set
        End Property
        Private _isOffline As Boolean

        ''' <summary>Gesetzt wird der Vermerk meist vor dem Binden. Kommt er spaeter (eine
        ''' Trefferliste erfaehrt erst am Ende des Laufs, welche Treffer in einem geloeschten Ordner
        ''' liegen), folgen Zeichen, Hinweis und Knoepfe der Kachel.</summary>
        Private Sub RaiseOfflineStateChanged()
            For Each propertyName In {NameOf(IsOffline), NameOf(IsFolderMissing), NameOf(IsDriveOffline), NameOf(OfflineTip),
                                      NameOf(ShowViewerTileAction), NameOf(ShowEditorTileAction)}
                RaisePropertyChanged(propertyName)
            Next
        End Sub

        ''' <summary>Der Grund fuer <see cref="IsOffline"/> ist kein fehlendes Laufwerk, sondern ein
        ''' Ordner, den es auf einem erreichbaren Laufwerk nicht mehr gibt (ausserhalb der Anwendung
        ''' geloescht, siehe FolderListing). Fuer einen Ordner gilt das von ihm selbst, fuer eine
        ''' Datei von ihrem Ordner. Gesetzt beim Bauen; wirkt nur zusammen mit IsOffline.</summary>
        Public Property IsFolderMissing As Boolean
            Get
                Return _isFolderMissing AndAlso IsOffline
            End Get
            Set(value As Boolean)
                If _isFolderMissing = value Then Return
                _isFolderMissing = value
                RaiseOfflineStateChanged()
            End Set
        End Property
        Private _isFolderMissing As Boolean

        ''' <summary>Nur zum Ansehen, weil das Laufwerk fehlt: dann steht der Stecker da.</summary>
        Public ReadOnly Property IsDriveOffline As Boolean
            Get
                Return IsOffline AndAlso Not _isFolderMissing
            End Get
        End Property

        ''' <summary>Der Grund als Hinweis an den gesperrten Knoepfen der Kachel (Sterne, Herz),
        ''' solange <see cref="IsOffline"/> gilt; sonst Nothing, also kein Hinweis.</summary>
        Public ReadOnly Property OfflineTip As String
            Get
                Return If(IsOffline, FolderListing.ReasonText(_isFolderMissing), Nothing)
            End Get
        End Property

        ''' <summary>True, wenn dieses Element im Papierkorb seines Servers liegt. Es ist damit KEIN
        ''' gewoehnliches Element mehr: gelesen wird es ueber eigene Wege (bei Nextcloud liegt es in
        ''' einem anderen WebDAV-Baum), und alles Schreibende ist zu.</summary>
        Public Property IsTrashed As Boolean

        ''' <summary>Adresse des Eintrags im Nextcloud-Papierkorb. Sie ist dort die Identitaet -
        ''' Wiederherstellen und Holen der Datei laufen ueber sie, nicht ueber die Dateikennung.</summary>
        Public Property NextcloudTrashUrl As String = ""

        ''' <summary>Wo die Datei vor dem Loeschen lag. Steht im Papierkorb unter dem Namen, sonst
        ''' wuesste niemand, welches der drei DSC_0001.JPG das ist.</summary>
        Public Property TrashOriginalLocation As String = ""

        ''' <summary>Ob das Original auf dem Server ersetzt werden darf. Vor dem Nachladen der
        ''' Einzelheiten steht hier False - im Zweifel also NICHT ersetzen.</summary>
        Public ReadOnly Property NextcloudCanReplaceOriginal As Boolean
            Get
                Return IsNextcloudAsset AndAlso _nextcloudPermissions.Contains("U"c)
            End Get
        End Property

        ''' <summary>True, wenn dieses Element ueberhaupt auf einem Server liegt, gleich welchem.
        ''' Gemeint ist damit immer "es gibt keinen lokalen Dateipfad" - genau daran haengen die
        ''' Dateioperationen und das Entfernen von Metadaten.</summary>
        Public ReadOnly Property IsRemoteAsset As Boolean
            Get
                Return IsImmichAsset OrElse IsNextcloudAsset
            End Get
        End Property

        Public ReadOnly Property ImmichOriginalFileName As String
            Get
                Return _immichOriginalFileName
            End Get
        End Property

        ''' <summary>Der Name, unter dem der Nutzer dieses Bild kennt.
        '''
        ''' Bei einem Serverbild ist das NICHT der Name der Datei, mit der gearbeitet wird: die
        ''' Temp-Kopie eines Immich-Assets heisst nach dessen Kennung ({uuid}.jpg), damit der
        ''' Rueckweg zum Asset daran haengen kann. Wer den Dateinamen aus dem Arbeitspfad zieht,
        ''' zeigt dem Nutzer deshalb eine Kennung statt seines Fotos - genau das stand in der
        ''' Info-Leiste (Nutzerbefund).</summary>
        Public ReadOnly Property DisplayFileName As String
            Get
                If Not String.IsNullOrEmpty(_immichOriginalFileName) Then Return _immichOriginalFileName
                If Not String.IsNullOrEmpty(_fileName) Then Return _fileName
                Return If(String.IsNullOrEmpty(_filePath), "", IO.Path.GetFileName(_filePath))
            End Get
        End Property

        ''' <summary>Lokaler Temp-Pfad des zuletzt heruntergeladenen Originals (für Viewer/Editor).
        ''' Erlaubt der Galerie, das Item beim Rückweg aus dem Viewer wiederzufinden, obwohl FilePath
        ''' ein Immich-Pseudo-Pfad ist.</summary>
        Public Property ImmichLocalPath As String

        Private Shared ReadOnly _videoFormats As String() = {".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v"}

        ''' <summary>Eine Kameradatei (RAW-Endung). Lineares Licht (EXR, Radiance, TIFF mit
        ''' Gleitkomma) geht zwar den RAW-Weg, ist aber kein RAW zu einem Kamera-JPEG daneben; die
        ''' Stapel aus RAW und JPEG fragen genau das.</summary>
        Public ReadOnly Property IsRawFile As Boolean
            Get
                Return Not IsFolder AndAlso RawPreviewService.IsCameraRaw(FilePath)
            End Get
        End Property

        ''' SVG ist ein Vektorformat - Galerie/Viewer zeigen es (gerastert), der Pixel-Editor
        ''' (Belichtung/Kurven/Filter usw.) ergibt dafür konzeptionell keinen Sinn.
        Public ReadOnly Property IsVectorFile As Boolean
            Get
                Return Not IsFolder AndAlso SvgPreviewService.IsSupportedSvg(FilePath)
            End Get
        End Property

        Public ReadOnly Property IsVideoFile As Boolean
            Get
                Return Not IsFolder AndAlso _videoFormats.Contains(IO.Path.GetExtension(FilePath).ToLowerInvariant())
            End Get
        End Property

        ''' <summary>Laesst sich die Datei im Editor oeffnen? Nicht bei Ordnern, SVG, Video und den
        ''' Bildern aus Malprogrammen (.kra, .ora), die nur zum Ansehen da sind.</summary>
        Public ReadOnly Property CanEditFile As Boolean
            Get
                Return Not IsFolder AndAlso Not IsVectorFile AndAlso Not IsVideoFile AndAlso
                       Not LayeredArchivePreviewService.IsSupportedLayeredArchive(FilePath)
            End Get
        End Property

        Public ReadOnly Property CanRemoveMetadata As Boolean
            Get
                ' Gefragt ist hier "gibt es eine lokale Datei", nicht "ist das Immich" - deshalb
                ' ueber IsRemoteAsset. Vorher stand hier IsImmichAsset, und ein Serverbild einer
                ' zweiten Quelle waere durchgerutscht.
                Return Not IsRemoteAsset AndAlso Not IsOffline AndAlso CanEditFile
            End Get
        End Property

        Public ReadOnly Property CanFileOperationCopy As Boolean
            Get
                Return Not IsParentFolderEntry AndAlso Not IsOffline AndAlso FileOperationPolicy.CanCopy(FilePath)
            End Get
        End Property

        ''' <summary>Laesst sich das Element im Browser herunterladen? Eine lokale Datei, kein
        ''' Ordner, kein Serverelement, nicht im Papierkorb, und FileOperationPolicy.CanDownload
        ''' laesst sie zu. Das ist NICHT die Erlaubnis zum Kopieren: Herunterladen liest nur und
        ''' haengt deshalb nicht am Benutzerordner (im Behaelter liegen die Fotos ausserhalb).
        ''' Dieselbe Regel fuer "Herunterladen" im Kontextmenue (ContextMenuBuilder.IsDownloadable)
        ''' und das Abzeichen auf der Kachel; gefragt wird sie nur im Browser.</summary>
        Public ReadOnly Property IsDownloadable As Boolean
            Get
                Return Not IsFolder AndAlso Not IsParentFolderEntry AndAlso Not IsGroupHeader AndAlso
                       Not IsRemoteAsset AndAlso Not IsTrashed AndAlso Not IsOffline AndAlso
                       Not String.IsNullOrEmpty(FilePath) AndAlso FileOperationPolicy.CanDownload(FilePath)
            End Get
        End Property

        ''' <summary>Laesst sich der Ordner dieser Kachel im Browser als ZIP herunterladen? Ein
        ''' echter Ordner auf der Platte (kein Elterneintrag, kein Serverordner, nicht aus dem
        ''' Katalog allein), den Services.BrowserBridge.CanDownloadFolder zulaesst. Dieselbe Regel
        ''' fuer das Abzeichen und "Herunterladen" im Kontextmenue; gefragt wird sie nur im
        ''' Browser.</summary>
        Public ReadOnly Property IsFolderDownloadable As Boolean
            Get
                Return IsFolder AndAlso Not IsParentFolderEntry AndAlso Not IsGroupHeader AndAlso
                       Not IsRemoteAsset AndAlso Not IsTrashed AndAlso Not IsOffline AndAlso
                       BrowserBridge.CanDownloadFolder(FilePath)
            End Get
        End Property

        Public ReadOnly Property CanFileOperationRename As Boolean
            Get
                Return Not IsParentFolderEntry AndAlso Not IsOffline AndAlso FileOperationPolicy.CanRename(FilePath)
            End Get
        End Property

        ''' <summary>Das Serveralbum, aus dem dieses Element geladen wurde; leer außerhalb eines Albums.
        ''' Gesetzt von den Ladewegen der Galerie für Immich- und Nextcloud-Alben. Daran hängt, dass
        ''' Löschen im Album das Element nur aus dem Album nimmt, statt es auf dem Server zu löschen.</summary>
        Public Property ServerAlbumId As String = ""

        ''' <summary>Spiegel der Einstellung „Löschen in Immich erlauben" (siehe SettingsViewModel). Als
        ''' statisches Feld, weil die Kachel-Bindung CanFileOperationDelete je Element ausgewertet wird und
        ''' AppSettingsService.Load dafür zu teuer wäre.</summary>
        Public Shared Property ImmichDeleteAllowed As Boolean = False

        ''' <summary>Spiegel der Einstellung „Löschen in Nextcloud erlauben", aus demselben Grund
        ''' statisch wie bei Immich: die Kachel-Bindung wird je Element ausgewertet.</summary>
        Public Shared Property NextcloudDeleteAllowed As Boolean = False

        ''' <summary>Immich-Assets haben keinen Dateipfad, für sie greift die Pfad-Policy nicht: über sie
        ''' entscheidet die Einstellung „Löschen in Immich erlauben" - gelöscht wird dann auf dem Server
        ''' (GalleryViewModel.DeleteImmichAssetsAsync), nicht im Dateisystem.</summary>
        Public ReadOnly Property CanFileOperationDelete As Boolean
            Get
                If IsParentFolderEntry Then Return False
                ' Ohne erreichbares Laufwerk gibt es nichts zu loeschen; die Datei ist gar nicht da.
                If IsOffline Then Return False
                ' Was schon im Papierkorb liegt, wird hier nicht noch einmal geloescht: das waere das
                ' endgueltige Loeschen, und dafuer gibt es keine Geste - der Papierkorb kennt genau
                ' eine Richtung, zurueck.
                If IsTrashed Then Return False
                ' Im Album heißt Löschen „aus dem Album nehmen" (siehe ServerAlbumId). Dabei geht
                ' nichts verloren, deshalb braucht es den Schalter für das Löschen auf dem Server nicht.
                If IsRemoteAsset AndAlso Not String.IsNullOrEmpty(ServerAlbumId) Then Return True
                If IsImmichAsset Then Return ImmichDeleteAllowed
                ' Nextcloud: wie bei Immich entscheidet ein eigener Schalter. Die Pfad-Policy greift
                ' hier nicht, es gibt ja keinen lokalen Pfad.
                If IsNextcloudAsset Then Return NextcloudDeleteAllowed
                Return FileOperationPolicy.CanDelete(FilePath)
            End Get
        End Property

        ''' <summary>Meldet der Oberfläche, dass sich die Löschberechtigung geändert hat (Einstellung
        ''' umgelegt, während die Galerie offen ist).</summary>
        Public Sub RefreshFileOperationFlags()
            RaisePropertyChanged(NameOf(CanFileOperationDelete))
            RaisePropertyChanged(NameOf(CanDeleteFromTile))
        End Sub

        ''' <summary>Der Knopf "Anzeigen" auf Kachel und Zeile. Nicht an einem Element aus dem
        ''' Katalog (<see cref="IsOffline"/>: Laufwerk nicht erreichbar, Ordner nicht mehr
        ''' vorhanden): der Betrachter oeffnet dort nichts, der Knopf fehlt deshalb ganz, statt
        ''' nur gesperrt dazustehen.</summary>
        Public ReadOnly Property ShowViewerTileAction As Boolean
            Get
                Return IsImage AndAlso Not IsOffline
            End Get
        End Property

        ''' <summary>Der Knopf "Anpassen" auf Kachel und Zeile, wie <see cref="ShowViewerTileAction"/>
        ''' fuer den Editor. Das Bearbeitet-Zeichen bleibt; es zeigt den Stand der Datei.</summary>
        Public ReadOnly Property ShowEditorTileAction As Boolean
            Get
                Return CanEditFile AndAlso Not IsOffline
            End Get
        End Property

        ''' <summary>Der Loeschknopf auf Kachel und Zeile: wie <see cref="CanFileOperationDelete"/>,
        ''' aber nicht an einer zugeklappten Serie (siehe <see cref="IsCollapsedBurst"/>).</summary>
        Public ReadOnly Property CanDeleteFromTile As Boolean
            Get
                Return CanFileOperationDelete AndAlso Not IsCollapsedBurst
            End Get
        End Property

        Public ReadOnly Property CanFileOperationPasteInto As Boolean
            Get
                If IsOffline Then Return False
                Return If(IsFolder, FileOperationPolicy.CanPasteInto(FilePath), FileOperationPolicy.CanPasteInto(IO.Path.GetDirectoryName(FilePath)))
            End Get
        End Property

        Private _searchTextCache As String = Nothing

        ''' <summary>Der Text, gegen den die Galerie-Suche filtert. Gecacht, weil er sonst bei JEDEM Zugriff
        ''' neu gebaut würde - eine String-Interpolation, ein `New String("★"c, n)` und ein `String.Join` über
        ''' die Stichwörter, pro Element, pro Tastendruck. Bei ein paar tausend Fotos im Ordner ist das der
        ''' Hauptteil der Arbeit beim Tippen.
        ''' Der Cache verfällt über <see cref="InvalidateSearchText"/> bei jeder Änderung an Dateiname,
        ''' Bewertung, Favorit, Stichwörtern, Ort oder den Katalogtexten (Titel, Beschreibung,
        ''' Copyright ...) - die sechs Quellen, aus denen er sich speist. Die
        ''' Stichwortliste wird nirgends an Ort und Stelle verändert, sondern immer komplett zugewiesen;
        ''' sonst müsste sie eine beobachtbare Sammlung sein.</summary>
        Public ReadOnly Property SearchText As String
            Get
                If _searchTextCache Is Nothing Then
                    ' Bewertung, Favorit und Ort aus derselben Stelle wie bei jedem anderen Suchweg
                    ' (SearchVocabulary); KI-Begriffe und Personen haengt die Galerie beim Filtern an.
                    Dim ratingWords = SearchVocabulary.RatingWords(Rating, IsFavorite)
                    If Tags Is Nothing OrElse Tags.Count = 0 Then
                        _searchTextCache = FileName & " " & ratingWords
                    Else
                        _searchTextCache = FileName & " " & String.Join(" ", Tags) & " " & ratingWords
                    End If
                    If _catalogSearchText.Length > 0 Then _searchTextCache &= " " & _catalogSearchText
                    Dim place = SearchVocabulary.PlaceWords(_catalogCity, _catalogCountry, _catalogCountryCode)
                    If place.Length > 0 Then _searchTextCache &= " " & place
                End If
                Return _searchTextCache
            End Get
        End Property

        Private Sub InvalidateSearchText()
            _searchTextCache = Nothing
            RaisePropertyChanged(NameOf(SearchText))
        End Sub

        Private _rating As Integer
        Public Property Rating As Integer
            Get
                Return _rating
            End Get
            Set(value As Integer)
                If _rating = value Then Return
                _rating = value
                RaisePropertyChanged()
                InvalidateSearchText()
            End Set
        End Property

        Private _colorLabel As String = ""
        ''' Farbetikett fürs Culling: der HEX-Wert einer Farbe aus der Akzentfarben-Palette der
        ''' Einstellungen (z.B. "#E74C3C"), "" = kein Etikett. Lokal in library.db, unabhängig von
        ''' Sternen und Favorit.
        Public Property ColorLabel As String
            Get
                Return _colorLabel
            End Get
            Set(value As String)
                value = If(value, "")
                If _colorLabel = value Then Return
                _colorLabel = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasColorLabel))
                RaisePropertyChanged(NameOf(ColorLabelBrush))
            End Set
        End Property

        Public ReadOnly Property HasColorLabel As Boolean
            Get
                Return Not String.IsNullOrEmpty(_colorLabel)
            End Get
        End Property

        ' Brush-Cache je Hex-Wert: die Badges teilen sich die Instanzen über alle Items.
        Private Shared ReadOnly _colorLabelBrushes As New Dictionary(Of String, Avalonia.Media.IBrush)(StringComparer.OrdinalIgnoreCase)

        ''' Anzeige-Pinsel des Farbetiketts (Kachel-/Listen-Badge) - direkt aus dem Hex-Wert.
        Public ReadOnly Property ColorLabelBrush As Avalonia.Media.IBrush
            Get
                If String.IsNullOrEmpty(_colorLabel) Then Return Avalonia.Media.Brushes.Transparent
                SyncLock _colorLabelBrushes
                    Dim brush As Avalonia.Media.IBrush = Nothing
                    If _colorLabelBrushes.TryGetValue(_colorLabel, brush) Then Return brush
                    Try
                        brush = New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(_colorLabel))
                    Catch
                        brush = Avalonia.Media.Brushes.Transparent
                    End Try
                    _colorLabelBrushes(_colorLabel) = brush
                    Return brush
                End SyncLock
            End Get
        End Property

        Private _isFavorite As Boolean
        Public Property IsFavorite As Boolean
            Get
                Return _isFavorite
            End Get
            Set(value As Boolean)
                If _isFavorite = value Then Return
                _isFavorite = value
                RaisePropertyChanged()
                InvalidateSearchText()
            End Set
        End Property

        Private _isCompareAnchor As Boolean
        ''' <summary>Im Vergleich des Betrachters das angeheftete Bild: im Filmstreifen gedimmt und
        ''' nicht anwaehlbar (ViewerViewModel.SetPinnedPath).</summary>
        Public Property IsCompareAnchor As Boolean
            Get
                Return _isCompareAnchor
            End Get
            Set(value As Boolean)
                If _isCompareAnchor = value Then Return
                _isCompareAnchor = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _pickState As Integer
        ''' <summary>Markierung beim Aussortieren: -1 verworfen, 0 keine, 1 behalten. Lokal im
        ''' Katalog, gespiegelt in .fpxmp und XMP (xmpDM:good).</summary>
        Public Property PickState As Integer
            Get
                Return _pickState
            End Get
            Set(value As Integer)
                value = Math.Max(-1, Math.Min(1, value))
                If _pickState = value Then Return
                _pickState = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(IsRejected))
                RaisePropertyChanged(NameOf(IsPicked))
            End Set
        End Property

        Public ReadOnly Property IsRejected As Boolean
            Get
                Return _pickState < 0
            End Get
        End Property

        ''' Nothing, solange noch nicht bestimmt (RawSidecarService.IsEditedFile).
        Private _isEdited As Boolean?

        ''' <summary>Ist die Datei bearbeitet (Abzeichen an der Kachel)? Bestimmt im Hintergrund beim
        ''' Laden der Kachel und dort neu, wo die Kachel neu geladen wird (nach jedem Speichern);
        ''' bis dahin False. Wer den Wert sicher braucht, nimmt <see cref="ResolveIsEdited"/>.</summary>
        Public ReadOnly Property IsEdited As Boolean
            Get
                Return _isEdited.GetValueOrDefault()
            End Get
        End Property

        ''' <summary>Wie <see cref="IsEdited"/>, fragt aber JEDES MAL die Begleitdatei
        ''' (RawSidecarService.IsEditedFile, dort nach ihrem Zeitstempel gemerkt und damit billig)
        ''' statt den gemerkten Wert der Kachel zu nehmen: der Filter sieht so auch die Bilder, die er
        ''' gerade ausblendet und deren Kachel nach dem Speichern nicht neu geladen wurde. Nur fuer
        ''' lokale Dateien; Server-Eintraege gelten als unbearbeitet.</summary>
        Public Function ResolveIsEdited() As Boolean
            ' Offline liegt die Beistelldatei auf dem Laufwerk, das fehlt: dort wird nicht gefragt.
            Dim value = _immichAssetId Is Nothing AndAlso _nextcloudFileId Is Nothing AndAlso Not IsOffline AndAlso
                        Services.RawSidecarService.IsEditedFile(ItemPath)
            SetIsEdited(value)
            Return value
        End Function

        Private Sub SetIsEdited(value As Boolean)
            If Not _isEdited.HasValue OrElse _isEdited.Value <> value Then
                _isEdited = value
                If Dispatcher.UIThread.CheckAccess() Then
                    RaisePropertyChanged(NameOf(IsEdited))
                Else
                    Dispatcher.UIThread.Post(Sub() RaisePropertyChanged(NameOf(IsEdited)))
                End If
            End If
        End Sub

        ''' <summary>Bestimmt den Vermerk neu (Hintergrund) und meldet eine Aenderung auf dem
        ''' Anzeigefaden. <paramref name="withoutRecipe"/>: es liegt sicher keine .fpxmp daneben
        ''' (<see cref="IsTileWithoutRecipe"/>), dann ist nur ein Projektbuendel bearbeitet.</summary>
        Private Sub RefreshEditedState(withoutRecipe As Boolean)
            Try
                If withoutRecipe Then
                    SetIsEdited(FpxService.IsFpx(_filePath))
                Else
                    ResolveIsEdited()
                End If
            Catch
            End Try
        End Sub

        ''' <summary>Liegt neben der Datei dieser Kachel sicher keine .fpxmp? EINE Antwort fuer alles,
        ''' was beim Laden der Kachel danach fragt, wenn moeglich aus der Auflistung des Ordners. Ein
        ''' schon einmal verworfenes Vorschaubild fragt immer die Platte: es wurde verworfen, weil sich
        ''' etwas geaendert hat.</summary>
        Private Function IsTileWithoutRecipe(generation As Integer) As Boolean
            If _variantId.Length > 0 Then Return False
            If Not RawSidecarService.IsRecipeFormat(_filePath) Then Return True
            If generation = 0 AndAlso FolderRecipeListing.KnownWithoutRecipe(_filePath, Sub() ReloadAfterLateRecipe(generation)) Then Return True
            Return Not RawSidecarService.Exists(_filePath)
        End Function

        ''' <summary>Die Auflistung war ueberholt, neben der Datei liegt inzwischen eine .fpxmp: die
        ''' Kachel neu laden, wenn sie seither nicht ohnehin verworfen oder verdraengt wurde.</summary>
        Private Sub ReloadAfterLateRecipe(generation As Integer)
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation OrElse _thumbState = 0 OrElse
                   _thumbnailCancellationToken.IsCancellationRequested Then Return
            End SyncLock
            ReloadThumbnail()
        End Sub

        Public ReadOnly Property IsPicked As Boolean
            Get
                Return _pickState > 0
            End Get
        End Property

        ' Stapel: Serie und RAW+JPEG-Paar. Die Galerie setzt das bei jedem Filterlauf neu
        ' (GalleryViewModel.ApplyStacks); am Element steht nur, was die Kachel zum Zeichnen braucht.

        ''' <summary>Der Stapel, zu dem die Datei gehoert, oder Nothing.</summary>
        Public Property Stack As ImageStack

        ''' <summary>Die Dateien derselben Aufnahme, die hinter dieser Kachel verborgen sind (beim
        ''' zugeklappten Paar das JPEG). Bewertung, Etikett, Favorit, Stichwort und Loeschen gehen
        ''' an sie mit.</summary>
        Public Property HiddenPartners As IReadOnlyList(Of ImageItem) = Array.Empty(Of ImageItem)()

        Private _stackBadgeText As String = ""
        ''' <summary>Text des Stapel-Abzeichens, nur an der Kachel, die den Stapel traegt; sonst leer.</summary>
        Public Property StackBadgeText As String
            Get
                Return _stackBadgeText
            End Get
            Set(value As String)
                value = If(value, "")
                If _stackBadgeText = value Then Return
                _stackBadgeText = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasStackBadge))
                RaisePropertyChanged(NameOf(IsCollapsedBurst))
                RaisePropertyChanged(NameOf(CanDeleteFromTile))
            End Set
        End Property

        Public ReadOnly Property HasStackBadge As Boolean
            Get
                Return _stackBadgeText.Length > 0
            End Get
        End Property

        Private _isStackExpanded As Boolean
        Public Property IsStackExpanded As Boolean
            Get
                Return _isStackExpanded
            End Get
            Set(value As Boolean)
                If _isStackExpanded = value Then Return
                _isStackExpanded = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(IsCollapsedBurst))
                RaisePropertyChanged(NameOf(CanDeleteFromTile))
            End Set
        End Property

        Private _isInStackFocus As Boolean
        ''' <summary>Steht in der geoeffneten Serienansicht (GalleryViewModel.OpenOrCloseStack).</summary>
        Public Property IsInStackFocus As Boolean
            Get
                Return _isInStackFocus
            End Get
            Set(value As Boolean)
                If _isInStackFocus = value Then Return
                _isInStackFocus = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasShotWeakness))
                RaisePropertyChanged(NameOf(HasSharpnessBar))
                RaisePropertyChanged(NameOf(IsCollapsedBurst))
                RaisePropertyChanged(NameOf(CanDeleteFromTile))
            End Set
        End Property

        ''' <summary>Die Kachel steht fuer eine ZUGEKLAPPTE Serie: sie traegt das Abzeichen, und
        ''' hinter ihr liegen weitere Aufnahmen. Geloescht wird so etwas nicht - erst in der
        ''' Serienansicht, Bild fuer Bild.</summary>
        Public ReadOnly Property IsCollapsedBurst As Boolean
            Get
                Return Stack IsNot Nothing AndAlso Stack.IsBurst AndAlso HasStackBadge AndAlso
                       Not IsStackExpanded AndAlso Not IsInStackFocus
            End Get
        End Property

        Private _isStackMember As Boolean
        ''' <summary>Steht als Teil eines AUFGEKLAPPTEN Stapels im Raster (nicht dessen erste Kachel).</summary>
        Public Property IsStackMember As Boolean
            Get
                Return _isStackMember
            End Get
            Set(value As Boolean)
                If _isStackMember = value Then Return
                _isStackMember = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _sharpness As Double?
        ''' <summary>Schaerfewert aus SharpnessService, Nothing = noch nicht gemessen.</summary>
        Public Property Sharpness As Double?
            Get
                Return _sharpness
            End Get
            Set(value As Double?)
                If Nullable.Equals(_sharpness, value) Then Return
                _sharpness = value
                RaisePropertyChanged()
            End Set
        End Property

        ''' <summary>Was an den Augen gemessen wurde (EyeStateService), Nothing = noch nicht
        ''' gemessen.</summary>
        Public Property Eyes As EyeReading

        Private _shotWeakness As ShotWeakness
        ''' <summary>Was gegen die beste Aufnahme der Serie spricht (SeriesJudgementService).</summary>
        Public Property ShotWeakness As ShotWeakness
            Get
                Return _shotWeakness
            End Get
            Set(value As ShotWeakness)
                If _shotWeakness = value Then Return
                _shotWeakness = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(ShotWeaknessText))
                RaisePropertyChanged(NameOf(HasShotWeakness))
            End Set
        End Property

        Public ReadOnly Property ShotWeaknessText As String
            Get
                Select Case _shotWeakness
                    Case ShotWeakness.EyesClosed : Return LocalizationService.T("Augen zu")
                    Case ShotWeakness.Softer : Return LocalizationService.T("Weicher")
                    Case Else : Return ""
                End Select
            End Get
        End Property

        ''' <summary>Wie der Schaerfebalken nur dort, wo eine Gruppe durchgesehen wird.</summary>
        Public ReadOnly Property HasShotWeakness As Boolean
            Get
                Return _shotWeakness <> ShotWeakness.None AndAlso (_isInStackFocus OrElse _isInSimilarView)
            End Get
        End Property

        Public Const SharpnessBarTrackWidth As Double = 72

        Private _sharpnessShare As Double = -1
        ''' <summary>Schaerfe im Verhaeltnis zur schaerfsten Aufnahme der Serie, 0 bis 1; -1 heisst
        ''' kein Balken (kein Serienmitglied oder noch nicht alles gemessen).</summary>
        Public Property SharpnessShare As Double
            Get
                Return _sharpnessShare
            End Get
            Set(value As Double)
                If _sharpnessShare = value Then Return
                _sharpnessShare = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasSharpnessBar))
                RaisePropertyChanged(NameOf(SharpnessBarWidth))
            End Set
        End Property

        ''' <summary>Den Balken gibt es nur in der Serien- und der Aehnlichkeitsansicht: dort wird eine
        ''' Gruppe Aufnahme fuer Aufnahme durchgesehen. Im Ordner steht von einer Serie ohnehin nur
        ''' die schaerfste vorn.</summary>
        Public ReadOnly Property HasSharpnessBar As Boolean
            Get
                Return _sharpnessShare >= 0 AndAlso (_isInStackFocus OrElse _isInSimilarView)
            End Get
        End Property

        Private _isInSimilarView As Boolean
        ''' <summary>Steht in der Ansicht "Aehnliche Bilder" (GalleryViewModel.OpenSimilarViewAsync).</summary>
        Public Property IsInSimilarView As Boolean
            Get
                Return _isInSimilarView
            End Get
            Set(value As Boolean)
                If _isInSimilarView = value Then Return
                _isInSimilarView = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasShotWeakness))
                RaisePropertyChanged(NameOf(HasSharpnessBar))
            End Set
        End Property

        Public ReadOnly Property SharpnessBarWidth As Double
            Get
                Return Math.Max(2.0, Math.Max(0.0, Math.Min(1.0, _sharpnessShare)) * SharpnessBarTrackWidth)
            End Get
        End Property

        Private _isSharpestInStack As Boolean
        Public Property IsSharpestInStack As Boolean
            Get
                Return _isSharpestInStack
            End Get
            Set(value As Boolean)
                If _isSharpestInStack = value Then Return
                _isSharpestInStack = value
                RaisePropertyChanged()
            End Set
        End Property

        ' 0 = noch nicht geladen (Kachel zeigt in dem Fall nichts an, siehe DimensionsText)
        Private _imageWidth As Integer = 0
        Public Property ImageWidth As Integer
            Get
                Return _imageWidth
            End Get
            Set(value As Integer)
                If _imageWidth = value Then Return
                _imageWidth = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DimensionsText))
            End Set
        End Property

        Private _imageHeight As Integer = 0
        Public Property ImageHeight As Integer
            Get
                Return _imageHeight
            End Get
            Set(value As Integer)
                If _imageHeight = value Then Return
                _imageHeight = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DimensionsText))
            End Set
        End Property

        Public ReadOnly Property DimensionsText As String
            Get
                If _imageWidth <= 0 OrElse _imageHeight <= 0 Then Return ""
                Return $"{_imageWidth}×{_imageHeight}"
            End Get
        End Property

        Private _fileCreatedAt As DateTime = DateTime.MinValue
        Public Property FileCreatedAt As DateTime
            Get
                Return _fileCreatedAt
            End Get
            Set(value As DateTime)
                If _fileCreatedAt = value Then Return
                _fileCreatedAt = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DateFileCreatedText))
            End Set
        End Property

        ''' <summary>Die Dateidaten aus dem KATALOG uebernehmen, ohne die Datei anzufassen.
        '''
        ''' <para>Elemente, die aus einer Suche oder einem Katalogtreffer entstehen, kommen ohne
        ''' Dateiangaben auf die Welt: die holt <see cref="EnsureFileInfoLoaded"/> erst, wenn eine
        ''' Kachel sie ANZEIGT. Zeitleiste und Sortierung lesen die Felder aber roh, und beide standen
        ''' deshalb bei einer Suche auf Anfang - die Zeitleiste meldete "Ohne Datum", und "Erstellt
        ''' (Datei)" sortierte in Wahrheit nach nichts (Nutzerbefund).</para>
        '''
        ''' <para>Der Katalog kennt beide Werte seit dem Scan. Sie hier zu setzen kostet keinen
        ''' Plattenzugriff - und der Merker <c>_fileInfoLoaded</c> bleibt bewusst OFFEN: die
        ''' Dateigroesse fehlt weiterhin, und sobald die Kachel sichtbar wird, holt der uebliche Weg
        ''' die echten Werte nach.</para></summary>
        Public Sub ApplyCatalogFileDates(createdIso As String, modifiedIso As String)
            Dim parsed As DateTime
            If Not String.IsNullOrEmpty(createdIso) AndAlso
               DateTime.TryParse(createdIso, Globalization.CultureInfo.InvariantCulture,
                                 Globalization.DateTimeStyles.RoundtripKind, parsed) Then
                FileCreatedAt = parsed
            End If
            If Not String.IsNullOrEmpty(modifiedIso) AndAlso
               DateTime.TryParse(modifiedIso, Globalization.CultureInfo.InvariantCulture,
                                 Globalization.DateTimeStyles.RoundtripKind, parsed) Then
                DateModified = parsed
            End If
        End Sub

        ''' <summary>Legt die Aufnahmedaten der Katalogzeile an das Element: Aufnahmezeit, Kamera,
        ''' Objektiv, Brennweite, ISO, Blende, Belichtungszeit.
        '''
        ''' <para>Fuer die Treffer einer Suche. Die Elemente einer Trefferliste entstehen aus der
        ''' Katalogzeile und nicht aus dem Ordnerlauf; ohne diese Werte stand die rechte Spalte des
        ''' Filters (Kamera, Objektiv, Brennweite, ISO) dort leer, ein gewaehlter Wert liess kein Bild
        ''' mehr durch, und der Zeitraum des Aufnahmedatums ebenso (Nutzerbefund: Kamera und
        ''' Objektiv liessen sich nicht zusammen mit einem Suchwort filtern). Kein Plattenzugriff.</para></summary>
        Public Sub ApplyCatalogCaptureData(meta As LibraryImageMeta)
            If meta Is Nothing Then Return
            ExifDateTaken = ExifService.ParseExifDateTime(meta.DateTaken)
            ExifDateTakenOffset = meta.DateTakenOffset
            ExifDateModified = ExifService.ParseExifDateTime(meta.DateModifiedExif)
            ExifCamera = meta.Camera
            CaptureMode = meta.CaptureMode
            ExifIso = meta.Iso
            ExifAperture = meta.Aperture
            ExifLens = meta.Lens
            ExifFocalLength = meta.FocalLengthMm
            ExifShutterSpeed = meta.ShutterSpeed
        End Sub

        ''' <summary>Uebernimmt den Stand, den der Dateisystemlauf fuer DIESELBE Datei ermittelt hat.
        '''
        ''' <para>Gedacht fuer den Ordnerwechsel: dort steht zuerst eine Kachel aus dem Katalog auf
        ''' dem Schirm, und kurz darauf kommt der geprüfte Stand von der Platte. Wuerde dabei das
        ''' ganze Element getauscht, baute die Anzeige jede Kachel neu auf - sichtbar als Flackern,
        ''' obwohl sich an keinem Bild etwas geaendert hat (Nutzerbefund). Stattdessen
        ''' behaelt das vorhandene Element seine Identitaet und sein bereits geladenes Vorschaubild
        ''' und bekommt nur die Werte; die gebundenen Sammlungen enthalten danach dieselben Objekte
        ''' in derselben Reihenfolge, und die Anzeige merkt gar nichts.</para>
        '''
        ''' <para>Das Vorschaubild wird BEWUSST nicht angefasst: der frisch gebaute Eintrag hat
        ''' keines, und es zu uebernehmen hiesse, das vorhandene wegzuwerfen.</para>
        '''
        ''' <para>NUR AUF DEM ANZEIGEFADEN aufrufen. Das Element haengt zu diesem Zeitpunkt bereits
        ''' an einer Kachel, und jede dieser Zuweisungen meldet eine Aenderung.</para></summary>
        Public Sub AdoptScannedState(scanned As ImageItem)
            If scanned Is Nothing OrElse scanned Is Me Then Return

            ' FileSize und DateModified sind Auto-Properties und melden NICHTS - auch nicht unter
            ' ihrem eigenen Namen. Bei einem frisch gebauten Element faellt das nie auf, weil dort
            ' noch keine Kachel haengt; hier haengt eine, und ohne die Meldung stuenden Groesse und
            ' Datum sichtbar veraltet auf ihr. Genau deshalb meldet RefreshFileInfo dieselben beiden
            ' von Hand nach.
            '
            ' NUR BEI ECHTER AENDERUNG. Der Regelfall dieses Aufrufs ist, dass sich NICHTS
            ' geaendert hat - der Katalog stimmte ja. Eine feste Meldung je Element waeren bei einem
            ' grossen Ordner Tausende Ereignisse auf dem Anzeigefaden fuer nichts. Alle uebrigen
            ' Zuweisungen weiter unten haben echte Setter, die sich selbst gegen den gleichen Wert
            ' schuetzen; nur diese beiden und Tags brauchen den Vergleich hier.
            If FileSize <> scanned.FileSize Then
                FileSize = scanned.FileSize
                RaisePropertyChanged(NameOf(FileSizeText))
            End If
            If DateModified <> scanned.DateModified Then
                DateModified = scanned.DateModified
                RaisePropertyChanged(NameOf(DateText))
            End If
            ' Eigener Setter: meldet DateFileCreatedText selbst und nur bei Aenderung.
            FileCreatedAt = scanned.FileCreatedAt
            _fileInfoLoaded = True

            IsFavorite = scanned.IsFavorite
            Rating = scanned.Rating
            PickState = scanned.PickState
            ColorLabel = scanned.ColorLabel
            ' Der Tags-Setter meldet IMMER, und er verwirft zusaetzlich den Suchtext. Deshalb hier
            ' der Vergleich statt dort: eine unveraenderte Stichwortliste soll nichts ausloesen.
            If Not SameTags(Tags, scanned.Tags) Then Tags = If(scanned.Tags, New List(Of String)())

            ' Diese Werte traegt der Lauf nur, wenn die Katalogzeile zur Datei auf der Platte passt.
            ' Passte sie nicht, stehen sie hier leer - und genau das ist richtig: die Kachel zeigt
            ' dann nichts statt etwas Veraltetem, bis der Metadaten-Nachlauf sie fuellt.
            ImageWidth = scanned.ImageWidth
            ImageHeight = scanned.ImageHeight
            ExifDateTaken = scanned.ExifDateTaken
            ExifDateTakenOffset = scanned.ExifDateTakenOffset
            ExifDateModified = scanned.ExifDateModified
            ExifCamera = scanned.ExifCamera
            CaptureMode = scanned.CaptureMode
            SetMotion(scanned.MotionKind, scanned.MotionId)
            ExifIso = scanned.ExifIso
            ExifAperture = scanned.ExifAperture
            ExifLens = scanned.ExifLens
            ExifFocalLength = scanned.ExifFocalLength
            ExifShutterSpeed = scanned.ExifShutterSpeed
            SetCatalogPlace(scanned._catalogCity, scanned._catalogCountry, scanned._catalogCountryCode)
            CatalogSearchText = scanned.CatalogSearchText
            HasExifMetadata = scanned.HasExifMetadata
            HasIptcMetadata = scanned.HasIptcMetadata
            HasXmpMetadata = scanned.HasXmpMetadata
            HasIccProfile = scanned.HasIccProfile
            ExifMetadataSummary = scanned.ExifMetadataSummary
            IptcMetadataSummary = scanned.IptcMetadataSummary
            XmpMetadataSummary = scanned.XmpMetadataSummary
            IccMetadataSummary = scanned.IccMetadataSummary
        End Sub

        ''' <summary>Stehen neben dieser Datei Kacheln zusaetzlicher Varianten? Gesetzt beim Anlegen
        ''' einer solchen Kachel. Wer die Dateiangaben dieser Kachel nachtraegt, weiss daran, dass er
        ''' sie an weitere Kacheln weitergeben muss, ohne dafuer die ganze Liste abzusuchen.</summary>
        Public Property HasVariantItems As Boolean

        ''' <summary>Gibt die Angaben der DATEI (Groesse, Daten, Aufnahmedaten, Ort) an die Kachel
        ''' einer zusaetzlichen Variante weiter. Bewertung, Favorit, Etikett, Markierung und
        ''' Stichwoerter gehoeren der Variante und bleiben, wie sie dort stehen.</summary>
        Public Sub CopyFileDataTo(target As ImageItem)
            If target Is Nothing OrElse target Is Me Then Return
            Dim favorite = target.IsFavorite
            Dim rating = target.Rating
            Dim pick = target.PickState
            Dim label = target.ColorLabel
            Dim tags = target.Tags
            target.AdoptScannedState(Me)
            target.IsFavorite = favorite
            target.Rating = rating
            target.PickState = pick
            target.ColorLabel = label
            If Not SameTags(target.Tags, tags) Then target.Tags = If(tags, New List(Of String)())
        End Sub

        ''' <summary>Die Kachel einer zusaetzlichen Variante: die Dateiangaben der Datei, dazu die
        ''' eigenen Katalogdaten der Variante. Die stehen in der Begleitdatei und werden von dort in
        ''' den Katalog uebernommen (LibraryService.ImportFpxmpCatalogData), wie bei der Datei selbst.
        ''' Liest die Begleitdatei, gehoert also in den Hintergrund.</summary>
        Public Shared Function CreateVariantOf(fileItem As ImageItem, variantId As String, variantName As String,
                                               thumbnailCancellationToken As CancellationToken) As ImageItem
            Dim item = New ImageItem()
            item._variantName = If(variantName, "")
            item.InitializePath(Services.VariantKey.Make(fileItem.FilePath, variantId), False)
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._thumbnailCacheScopeId = fileItem._thumbnailCacheScopeId
            item._thumbnailCacheScopeName = fileItem._thumbnailCacheScopeName
            item.AdoptScannedState(fileItem)
            Try
                Dim key = item.ItemPath
                LibraryService.Instance.ImportFpxmpCatalogData(key)
                item.Rating = LibraryService.Instance.GetRating(key)
                item.IsFavorite = LibraryService.Instance.GetFavorite(key)
                item.ColorLabel = LibraryService.Instance.GetColorLabel(key)
                item.PickState = LibraryService.Instance.GetPickState(key)
                item.Tags = LibraryService.Instance.GetTags(key)
            Catch
                ' Katalog nicht erreichbar: die Kachel steht dann ohne eigene Angaben da.
            End Try
            fileItem.HasVariantItems = True
            Return item
        End Function

        ''' <summary>Tragen beide Listen dieselben Stichwoerter in derselben Reihenfolge? Ohne
        ''' Zwischenliste, weil das je Bild eines Ordners gefragt wird. Nothing gilt als leer.</summary>
        Private Shared Function SameTags(a As List(Of String), b As List(Of String)) As Boolean
            Dim leftCount = If(a Is Nothing, 0, a.Count)
            Dim rightCount = If(b Is Nothing, 0, b.Count)
            If leftCount <> rightCount Then Return False
            For i = 0 To leftCount - 1
                If Not String.Equals(a(i), b(i), StringComparison.Ordinal) Then Return False
            Next
            Return True
        End Function

        ' EXIF DateTimeOriginal - unterscheidet sich vom Dateisystem-Erstellungsdatum, da EXIF beim
        ' Kopieren/Synchronisieren der Datei erhalten bleibt, das Dateisystem-Datum aber nicht.
        Private _exifDateTaken As DateTime?
        Public Property ExifDateTaken As DateTime?
            Get
                Return _exifDateTaken
            End Get
            Set(value As DateTime?)
                If Nullable.Equals(_exifDateTaken, value) Then Return
                _exifDateTaken = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DateExifTakenText))
            End Set
        End Property

        ''' <summary>Die Zone der Aufnahmezeit ("+02:00"), leer ohne. ExifDateTaken bleibt die Uhrzeit
        ''' vor Ort und ordnet die Galerie; nur der angezeigte Text rechnet um
        ''' (ExifService.ToDisplayTime).</summary>
        Private _exifDateTakenOffset As String = ""
        Public Property ExifDateTakenOffset As String
            Get
                Return _exifDateTakenOffset
            End Get
            Set(value As String)
                Dim normalized = If(value, "")
                If String.Equals(_exifDateTakenOffset, normalized, StringComparison.Ordinal) Then Return
                _exifDateTakenOffset = normalized
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DateExifTakenText))
            End Set
        End Property

        ' EXIF IFD0 TagDateTime - vom Aufnahmegerät/der Bearbeitungssoftware gesetztes "geändert"-Datum,
        ' unabhängig vom Dateisystem-Änderungsdatum.
        Private _exifDateModified As DateTime?
        Public Property ExifDateModified As DateTime?
            Get
                Return _exifDateModified
            End Get
            Set(value As DateTime?)
                If Nullable.Equals(_exifDateModified, value) Then Return
                _exifDateModified = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(DateExifModifiedText))
            End Set
        End Property

        ''' <summary>Einzelbild oder Serie laut Kamera, aus dem Katalog gespiegelt. Nur fuer das
        ''' Bilden der Stapel (ImageStackService); keine Anzeige, deshalb ohne Benachrichtigung.</summary>
        Public Property CaptureMode As Services.CaptureMode

        Private _motionKind As Services.MotionKind
        ''' <summary>Motion Photo, Bild oder Film eines Live Photos, aus dem Katalog gespiegelt
        ''' (LivePhotoService.Identify). Gesetzt ueber <see cref="SetMotion"/>.</summary>
        Public ReadOnly Property MotionKind As Services.MotionKind
            Get
                Return _motionKind
            End Get
        End Property

        Private _motionId As String = ""
        ''' <summary>Die Kennung eines Live Photos, an der Bild und Film zusammengehoeren; leer bei
        ''' allem anderen.</summary>
        Public ReadOnly Property MotionId As String
            Get
                Return _motionId
            End Get
        End Property

        ''' <summary>Art und Kennung des Bewegtbilds, wie Katalog oder EXIF-Lauf sie liefern.</summary>
        Public Sub SetMotion(kind As Services.MotionKind, motionId As String)
            motionId = If(motionId, "")
            If _motionKind = kind AndAlso String.Equals(_motionId, motionId, StringComparison.Ordinal) Then Return
            _motionKind = kind
            _motionId = motionId
            RaiseMotionChanged()
        End Sub

        Private _livePartner As ImageItem
        ''' <summary>Die andere Haelfte eines Live Photos (zum Bild der Film, zum Film das Bild),
        ''' oder Nothing. Die Galerie setzt das bei jedem Filterlauf aus dem ungefilterten Bestand
        ''' (GalleryViewModel.ApplyLivePairs), unabhaengig davon, ob Stapel eingeschaltet sind:
        ''' Loeschen, Verschieben und Kopieren nehmen sie immer mit.</summary>
        Public Property LivePartner As ImageItem
            Get
                Return _livePartner
            End Get
            Set(value As ImageItem)
                If _livePartner Is value Then Return
                _livePartner = value
                RaiseMotionChanged()
            End Set
        End Property

        Private Sub RaiseMotionChanged()
            RaisePropertyChanged(NameOf(HasMotionBadge))
            RaisePropertyChanged(NameOf(MotionBadgeTip))
            RaisePropertyChanged(NameOf(ShowsMotionPlayBadge))
        End Sub

        ''' <summary>Der grosse Abspielknopf mitten auf der Kachel eines Bewegtbilds, wie beim
        ''' Video. Der Film eines Live Photos traegt als Video schon den Knopf des Videos; dort
        ''' kein zweiter.</summary>
        Public ReadOnly Property ShowsMotionPlayBadge As Boolean
            Get
                Return HasMotionBadge AndAlso Not IsVideoFile
            End Get
        End Property

        ''' <summary>Traegt die Kachel das Abzeichen fuer ein Bewegtbild? Ein Motion Photo immer
        ''' (der Film haengt an der Datei), Bild und Film eines Live Photos nur, wenn die andere
        ''' Haelfte daneben liegt: ein Bild, dessen Film fehlt, ist ein gewoehnliches Bild.</summary>
        Public ReadOnly Property HasMotionBadge As Boolean
            Get
                Return _motionKind = Services.MotionKind.MotionPhoto OrElse _livePartner IsNot Nothing
            End Get
        End Property

        ''' <summary>Der Hinweis am Abzeichen, in der Sprache der Oberflaeche; Nothing ohne Abzeichen.</summary>
        Public ReadOnly Property MotionBadgeTip As String
            Get
                If Not HasMotionBadge Then Return Nothing
                Select Case _motionKind
                    Case Services.MotionKind.MotionPhoto
                        Return LocalizationService.T("Motion Photo: an diesem Bild hängt ein kurzer Film")
                    Case Services.MotionKind.LivePhotoVideo
                        Return LocalizationService.T("Live Photo: der Film zu einem Bild")
                    Case Else
                        Return LocalizationService.T("Live Photo: zu diesem Bild gehört ein kurzer Film")
                End Select
            End Get
        End Property

        ' Schlanke EXIF-Sortierfelder, aus dem Katalog gespiegelt (siehe GalleryViewModel.LoadFolderImages/
        ' QueueBackgroundMetaRefresh) - vermeidet DB-Zugriffe live während des Sortierens.
        Private _exifCamera As String = ""
        Public Property ExifCamera As String
            Get
                Return _exifCamera
            End Get
            Set(value As String)
                value = If(value, "")
                If _exifCamera = value Then Return
                _exifCamera = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _exifIso As Integer?
        Public Property ExifIso As Integer?
            Get
                Return _exifIso
            End Get
            Set(value As Integer?)
                If Nullable.Equals(_exifIso, value) Then Return
                _exifIso = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _exifAperture As Double?
        Public Property ExifAperture As Double?
            Get
                Return _exifAperture
            End Get
            Set(value As Double?)
                If Nullable.Equals(_exifAperture, value) Then Return
                _exifAperture = value
                RaisePropertyChanged()
            End Set
        End Property

        ' Objektiv, Brennweite und Belichtungszeit braucht nur die Angabenzeile unter der Kachel;
        ' sie kommen auf denselben Wegen aus dem Katalog wie Kamera, ISO und Blende.
        Private _exifLens As String = ""
        Public Property ExifLens As String
            Get
                Return _exifLens
            End Get
            Set(value As String)
                value = If(value, "")
                If _exifLens = value Then Return
                _exifLens = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _exifFocalLength As Double?
        Public Property ExifFocalLength As Double?
            Get
                Return _exifFocalLength
            End Get
            Set(value As Double?)
                If Nullable.Equals(_exifFocalLength, value) Then Return
                _exifFocalLength = value
                RaisePropertyChanged()
            End Set
        End Property

        ''' Schon fertig formatiert ("1/250 s"), so wie der Katalog sie fuehrt.
        Private _exifShutterSpeed As String = ""
        Public Property ExifShutterSpeed As String
            Get
                Return _exifShutterSpeed
            End Get
            Set(value As String)
                value = If(value, "")
                If _exifShutterSpeed = value Then Return
                _exifShutterSpeed = value
                RaisePropertyChanged()
            End Set
        End Property

        ''' <summary>Der Ort eines LOKALEN Bildes, so wie der Katalog ihn fuehrt. Getrennt von
        ''' <see cref="PlaceCity"/>, das nur ein Immich-Asset traegt: an dessen Leere erkennt die
        ''' Info-Leiste, dass sie den Katalog fragen muss. Der Landesname wird erst beim LESEN
        ''' uebersetzt, damit ein Sprachwechsel ihn mitnimmt; der Ortsname ebenso
        ''' (PlaceLookupService.DisplayCity).</summary>
        Public ReadOnly Property CatalogPlace As String
            Get
                Return PlacePanelService.Compose(PlaceLookupService.DisplayCity(_catalogCity, _catalogCountryCode),
                    PlaceLookupService.LocalizedCountry(_catalogCountryCode, _catalogCountry))
            End Get
        End Property
        Private _catalogCity As String = ""
        Private _catalogCountry As String = ""
        Private _catalogCountryCode As String = ""

        Public Sub SetCatalogPlace(city As String, country As String, countryCode As String)
            city = If(city, "").Trim()
            country = If(country, "").Trim()
            countryCode = If(countryCode, "").Trim()
            If _catalogCity = city AndAlso _catalogCountry = country AndAlso _catalogCountryCode = countryCode Then Return
            _catalogCity = city
            _catalogCountry = country
            _catalogCountryCode = countryCode
            RaisePropertyChanged(NameOf(CatalogPlace))
            ' Der Ort steht im Suchtext der Galerie, also verfaellt der mit.
            InvalidateSearchText()
        End Sub

        ''' <summary>Aufnahmeort eines IMMICH-Assets, so wie ihn der Server benannt hat.
        '''
        ''' Nur dort: ein lokales Bild holt seinen Ortsnamen aus dem Katalog, der am Dateipfad
        ''' haengt. Ein Immich-Asset hat keinen - sein Pseudo-Pfad steht in keinem Katalog, und die
        ''' eigene Ortstabelle bekaeme dafuer auch keine Koordinaten zu sehen. Der Server hat den
        ''' Namen aber laengst und liefert ihn mit den uebrigen Aufnahmedaten.
        '''
        ''' MELDET SEINE AENDERUNG: die Aufnahmedaten eines Serverbildes koennen NACH dem Anzeigen
        ''' eintreffen (der Detail-Abruf haengt am Sichtbereich). Ohne Meldung staende die Leiste
        ''' dann bei dem Stand, den das Element beim Anklicken gerade hatte.</summary>
        Public Property PlaceCity As String
            Get
                Return _placeCity
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_placeCity, wanted, StringComparison.Ordinal) Then Return
                _placeCity = wanted
                RaisePropertyChanged()
            End Set
        End Property
        Private _placeCity As String = ""

        ''' Landesname des Servers, englisch und ohne Kuerzel (siehe PlacePanelService).
        Public Property PlaceCountry As String
            Get
                Return _placeCountry
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_placeCountry, wanted, StringComparison.Ordinal) Then Return
                _placeCountry = wanted
                RaisePropertyChanged()
            End Set
        End Property
        Private _placeCountry As String = ""

        ''' <summary>Koordinaten eines SERVERBILDES, so wie der Server sie gemeldet hat.
        '''
        ''' Nur dort, aus demselben Grund wie <see cref="PlaceCity"/>: ein lokales Bild hat seine
        ''' Koordinaten im Katalog, ein Serverbild steht in keinem. Die Kartenansicht liest sie hier.
        ''' Gesetzt wird nur als PAAR (<see cref="SetServerCoordinates"/>); eine halbe Koordinate
        ''' zeigt auf den Nullmeridian und damit auf einen Ort, den es nicht gibt.</summary>
        Public ReadOnly Property ServerLatitude As Double?
            Get
                Return _serverLatitude
            End Get
        End Property

        Public ReadOnly Property ServerLongitude As Double?
            Get
                Return _serverLongitude
            End Get
        End Property

        Private _serverLatitude As Double?
        Private _serverLongitude As Double?

        ''' <summary>Setzt beide Koordinaten oder keine. Fehlt eine, bleibt ein schon bekanntes Paar
        ''' stehen: eine Antwort ohne Koordinaten (aelterer Server, Liste ohne EXIF) heisst nicht,
        ''' dass das Bild keinen Ort hat.</summary>
        Public Sub SetServerCoordinates(latitude As Double?, longitude As Double?)
            If Not latitude.HasValue OrElse Not longitude.HasValue Then Return
            _serverLatitude = latitude
            _serverLongitude = longitude
        End Sub

        ''' <summary>Uebernimmt eine BESTAETIGTE Antwort des Servers zum Ort, anders als
        ''' <see cref="SetServerCoordinates"/> auch "kein Ort": dann faellt ein bekanntes Paar weg,
        ''' weil der Ort auf dem Server entfernt wurde. Nur fuer Antworten, die ausdruecklich nach
        ''' dem Ort gefragt haben (NextcloudService.GetCoordinatesAsync). True, wenn sich etwas
        ''' geaendert hat.</summary>
        Public Function ApplyConfirmedServerLocation(hasLocation As Boolean, latitude As Double, longitude As Double) As Boolean
            Dim lat As Double? = If(hasLocation, latitude, CType(Nothing, Double?))
            Dim lon As Double? = If(hasLocation, longitude, CType(Nothing, Double?))
            If Nullable.Equals(_serverLatitude, lat) AndAlso Nullable.Equals(_serverLongitude, lon) Then Return False
            _serverLatitude = lat
            _serverLongitude = lon
            Return True
        End Function

        Private _hasExifMetadata As Boolean
        Public Property HasExifMetadata As Boolean
            Get
                Return _hasExifMetadata
            End Get
            Set(value As Boolean)
                If _hasExifMetadata = value Then Return
                _hasExifMetadata = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _hasIptcMetadata As Boolean
        Public Property HasIptcMetadata As Boolean
            Get
                Return _hasIptcMetadata
            End Get
            Set(value As Boolean)
                If _hasIptcMetadata = value Then Return
                _hasIptcMetadata = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _hasXmpMetadata As Boolean
        Public Property HasXmpMetadata As Boolean
            Get
                Return _hasXmpMetadata
            End Get
            Set(value As Boolean)
                If _hasXmpMetadata = value Then Return
                _hasXmpMetadata = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _hasIccProfile As Boolean
        Public Property HasIccProfile As Boolean
            Get
                Return _hasIccProfile
            End Get
            Set(value As Boolean)
                If _hasIccProfile = value Then Return
                _hasIccProfile = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _exifMetadataSummary As String = ""
        Public Property ExifMetadataSummary As String
            Get
                Return _exifMetadataSummary
            End Get
            Set(value As String)
                value = If(value, "")
                If _exifMetadataSummary = value Then Return
                _exifMetadataSummary = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayText))
            End Set
        End Property

        Private _iptcMetadataSummary As String = ""
        Public Property IptcMetadataSummary As String
            Get
                Return _iptcMetadataSummary
            End Get
            Set(value As String)
                value = If(value, "")
                If _iptcMetadataSummary = value Then Return
                _iptcMetadataSummary = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayText))
            End Set
        End Property

        Private _xmpMetadataSummary As String = ""
        Public Property XmpMetadataSummary As String
            Get
                Return _xmpMetadataSummary
            End Get
            Set(value As String)
                value = If(value, "")
                If _xmpMetadataSummary = value Then Return
                _xmpMetadataSummary = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayText))
            End Set
        End Property

        Private _iccMetadataSummary As String = ""
        Public Property IccMetadataSummary As String
            Get
                Return _iccMetadataSummary
            End Get
            Set(value As String)
                value = If(value, "")
                If _iccMetadataSummary = value Then Return
                _iccMetadataSummary = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayText))
            End Set
        End Property

        Private _hoveredMetadataKind As String = ""
        Public Property HoveredMetadataKind As String
            Get
                Return _hoveredMetadataKind
            End Get
            Set(value As String)
                value = If(value, "")
                If _hoveredMetadataKind = value Then Return
                _hoveredMetadataKind = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayTitle))
                RaisePropertyChanged(NameOf(CurrentMetadataOverlayText))
            End Set
        End Property

        Public ReadOnly Property CurrentMetadataOverlayTitle As String
            Get
                Select Case HoveredMetadataKind
                    Case "Exif" : Return "EXIF"
                    Case "Iptc" : Return "IPTC"
                    Case "Xmp" : Return "XMP"
                    Case "Icc" : Return "ICC"
                    Case Else : Return ""
                End Select
            End Get
        End Property

        Public ReadOnly Property CurrentMetadataOverlayText As String
            Get
                Select Case HoveredMetadataKind
                    Case "Exif" : Return ExifMetadataSummary
                    Case "Iptc" : Return IptcMetadataSummary
                    Case "Xmp" : Return XmpMetadataSummary
                    Case "Icc" : Return IccMetadataSummary
                    Case Else : Return ""
                End Select
            End Get
        End Property

        Private _isSelected As Boolean
        Private _isNavigationSelected As Boolean

        Public Property IsSelected As Boolean
            Get
                Return _isSelected
            End Get
            Set(value As Boolean)
                If _isSelected = value Then Return
                _isSelected = value
                RaisePropertyChanged()
            End Set
        End Property

        Public Property IsNavigationSelected As Boolean
            Get
                Return _isNavigationSelected
            End Get
            Set(value As Boolean)
                If _isNavigationSelected = value Then Return
                _isNavigationSelected = value
                RaisePropertyChanged()
            End Set
        End Property

        Private _thumbnail As Bitmap
        ''' <summary>Der Name der Kachel, aus der <see cref="_thumbnail"/> stammt; Nothing bei einem
        ''' Platzhalter, einer veralteten Kachel, ohne Kachelspeicher, offline und vom Server. Nur mit
        ''' Namen laesst sich spaeter sagen, ob das Bild noch gilt, und nur dann wird es behalten
        ''' (<see cref="ParkThumbnails"/>). Unter _thumbnailQueueLock.</summary>
        Private _thumbnailTileName As String = Nothing
        ' Seitenverhaeltnis des zuletzt geladenen Vorschaubildes, siehe DisplayAspectRatio.
        Private _thumbnailAspectRatio As Double = 0
        Private _thumbState As Integer = 0       ' 0=unloaded, 1=queued/loading, 2=done
        ' Zählt jedes ausdrückliche Verwerfen (ClearThumbnail). Ein Worker merkt sich den Stand beim
        ' Ausreihen und darf sein Ergebnis nur einhängen, wenn er unverändert ist. Ohne das konnte
        ' ReloadThumbnail (gedrehte RAW) einen bereits laufenden Ladevorgang zwar abmelden, dessen
        ' Ergebnis landete danach aber trotzdem im Feld - die Kachel blieb ungedreht stehen, und das
        ' Bitmap des zweiten, inzwischen gestarteten Workers ging verloren.
        Private _thumbnailGeneration As Integer = 0
        ' Ein kurz nicht lesbarer Cache-Eintrag oder eine gleichzeitig geschriebene Datei darf nicht
        ' eine Kachel dauerhaft leer lassen. Mehr als drei Versuche waeren bei einer wirklich
        ' defekten Datei nur eine Endlosschleife; ClearThumbnail (Größenwechsel, Ordnerwechsel,
        ' explizites Neuladen) setzt den Zaehler wieder zurück.
        Private Const MaxLocalThumbnailLoadAttempts As Integer = 3
        Private _localThumbnailLoadFailures As Integer = 0
        Private _inViewportQueue As Boolean = False
        Private _inBackgroundQueue As Boolean = False
        Private _isThumbnailLoading As Boolean = False
        ' Die Kachel zeigt einen Platzhalter (das eingebettete Vorschaubild einer HEIC) und steht
        ' fuer das scharfe Bild in der HINTERGRUND-Schlange. Sie wird beim Scrollen bewusst nicht
        ' in die sichtbare hochgestuft: sie hat ja schon ein Bild, und die sichtbaren ohne Bild
        ' sollen zuerst drankommen (siehe LoadThumbnailAsync).
        Private _needsSharpThumbnail As Boolean = False
        Private _evictThumbnailAfterLoad As Boolean = False
        Private _thumbnailCancellationToken As CancellationToken = CancellationToken.None
        Private _thumbnailCacheScopeId As String = Nothing
        Private _thumbnailCacheScopeName As String = Nothing
        ' Gesetzt (Asset-UUID) nur für Immich-Items. Diese laden ihr Thumbnail über den Immich-Zweig
        ' (ImmichService, eigener Netz-/Diskcache) statt über den dateipfad-basierten
        ' ThumbnailCacheService - die gesamte übrige Warteschlangen-/LRU-/Dispose-Logik gilt unverändert.
        Private _immichAssetId As String = Nothing
        ''' <summary>Dateikennung auf einem Nextcloud-Server; Nothing bei allem anderen. Getrennt vom
        ''' Immich-Feld gehalten und NICHT zu einer gemeinsamen "Serverkennung" zusammengelegt: an
        ''' der Kennung haengt, WELCHER Dienst gefragt wird, und die beiden koennen Verschiedenes.</summary>
        Private _nextcloudFileId As String = Nothing
        ''' <summary>Pfad der Datei im Dateibaum des Nextcloud-Benutzers (z.B. /Photos/Bild.jpg).
        ''' Kommt erst mit den Einzelheiten und wird fuer das Ersetzen des Originals und fuer eine
        ''' Begleitdatei gebraucht.</summary>
        Private _nextcloudPath As String = ""
        Private _immichOriginalFileName As String = Nothing
        Private _immichUpdatedAt As String = ""      ' Immichs updatedAt - Invalidierung des Metadaten-Index
        Private _immichDetailState As Integer = 0   ' 0=noch nicht, 1=läuft/erledigt (je Item einmal)
        Private _nextcloudDetailState As Integer = 0
        ''' <summary>Etag der Datei auf dem Server. Er steckt im Namen der zwischengespeicherten
        ''' Kachel und entwertet sie damit von selbst, sobald sich das Foto aendert.</summary>
        Private _nextcloudETag As String = ""
        ''' <summary>Rechte des Servers als Buchstaben (C/R/U/D/S). Das U entscheidet, ob das
        ''' Original ersetzt werden darf, und wird je Element gelesen statt angenommen.</summary>
        Private _nextcloudPermissions As String = ""
        Private _fileInfoLoaded As Boolean = False
        Private _residentLruNode As LinkedListNode(Of ImageItem)
        Private _isPinnedVisible As Boolean = False
        ''' <summary>Wie viele Kacheln einer Galerieansicht dieses Element gerade zeigen, gezaehlt
        ''' vom Repeater selbst (ElementPrepared und ElementClearing, siehe
        ''' <see cref="RealizedTileThumbnails"/>). Unter _thumbnailQueueLock lesen und schreiben.
        '''
        ''' DAS IST DIE WAHRHEIT UEBER DAS SICHTBARE. <see cref="_isPinnedVisible"/> setzt der
        ''' ViewportThumbnailTracker aus einem GERECHNETEN Bereich (Rollversatz durch Zeilenhoehe,
        ''' Tabellen der Fotowand und Gruppenansicht). Lag die Rechnung daneben, waren die wirklich
        ''' gezeigten Kacheln weder angefragt noch vor der Verdraengung geschuetzt; sobald der
        ''' Speicher voll war, bekamen sie gar kein Bild mehr (Nutzerbefund: 25 000 Bilder
        ''' rekursiv, Speicher 1000, nur die ersten Kacheln mit Bild).</summary>
        Private _realizedTileCount As Integer = 0

        ''' <summary>Vor der Verdraengung geschuetzt: gerechnet sichtbar ODER als Kachel aufgebaut.
        ''' Unter _thumbnailQueueLock aufrufen.</summary>
        Private Function IsProtectedFromEvictionLocked() As Boolean
            Return _isPinnedVisible OrElse _realizedTileCount > 0
        End Function

        ''' <summary>Eine Kachel zeigt jetzt dieses Element: schuetzen und sofort mit dem Vorrang
        ''' des Sichtbaren anfragen. Ein schon geladenes Bild wird nur als zuletzt genutzt
        ''' vermerkt.</summary>
        Public Sub MarkTileRealized()
            SyncLock _thumbnailQueueLock
                _realizedTileCount += 1
            End SyncLock
            If IsImage Then QueueThumbnail(ViewportThumbnailPriority)
        End Sub

        ''' <summary>Eine Kachel zeigt dieses Element nicht mehr. Das Bild bleibt im Speicher und
        ''' faellt nur noch ueber die normale Verdraengung.</summary>
        Public Sub MarkTileCleared()
            SyncLock _thumbnailQueueLock
                If _realizedTileCount > 0 Then _realizedTileCount -= 1
            End SyncLock
        End Sub

        ''' <summary>Zeigt gerade mindestens eine Kachel dieses Element?</summary>
        Public ReadOnly Property IsRealizedAsTile As Boolean
            Get
                SyncLock _thumbnailQueueLock
                    Return _realizedTileCount > 0
                End SyncLock
            End Get
        End Property

        ' Ein bei ~480px Cache-Breite dekodiertes Thumbnail liegt typischerweise bei ca. 400-700KB
        ' (Bgra8888). Der Cap bindet die dauerhaft im Speicher gehaltenen, bereits gesehenen
        ' Thumbnails auf ca. 400-700MB bei Standardeinstellung (1000), unabhängig davon, wie weit
        ' der Nutzer inzwischen weitergescrollt ist - deutlich mehr als der alte, an die
        ' Sichtfenster-Position gekoppelte Keep-Alive-Puffer, damit Hin- und Herscrollen im selben
        ' Bereich keinen Re-Decode mehr auslöst (siehe TouchResident). Über die Einstellungen
        ' (Vorschaubild-Speichercache-Regler) vom Nutzer einstellbar, siehe MaxResidentThumbnails.
        Private Const DefaultMaxResidentThumbnails As Integer = 1000
        Private Shared _maxResidentThumbnails As Integer = DefaultMaxResidentThumbnails
        Private Shared ReadOnly _residentLru As New LinkedList(Of ImageItem)()

        ''' <summary>Von den Einstellungen aus gesetzte Obergrenze für dauerhaft im Speicher
        ''' gehaltene Thumbnails (siehe AppSettingsService.GalleryThumbnailMemoryCacheCapacity).
        ''' Ein Herabsetzen verdrängt sofort überzählige, nicht aktuell sichtbare Elemente, statt
        ''' erst beim nächsten TouchResident-Aufruf.</summary>
        Public Shared Property MaxResidentThumbnails As Integer
            Get
                Return Volatile.Read(_maxResidentThumbnails)
            End Get
            Set(value As Integer)
                Dim evicted As List(Of KeyValuePair(Of ImageItem, Bitmap)) = Nothing
                SyncLock _thumbnailQueueLock
                    _maxResidentThumbnails = Math.Max(0, value)
                    evicted = EvictExcessLocked()
                End SyncLock
                DisposeEvictedThumbnails(evicted)
            End Set
        End Property

        ''' <summary>Als aktuell sichtbar markierte Elemente überleben die LRU-Verdrängung in
        ''' TouchResident immer, unabhängig von ihrer Position in der Warteschlange - sonst kann
        ''' eine parallel laufende Hintergrund-Vorladung des ganzen Ordners (QueueBackgroundThumbnails)
        ''' die gerade erst angezeigten Thumbnails wieder verdrängen, weil diese als erste "berührt"
        ''' wurden und damit die ältesten LRU-Einträge sind. Wird von ViewportThumbnailTracker anhand
        ''' des tatsächlich sichtbaren Bereichs gesetzt/gelöscht.</summary>
        Public Sub SetPinnedVisible(pinned As Boolean)
            SyncLock _thumbnailQueueLock
                _isPinnedVisible = pinned
            End SyncLock
        End Sub

        ''' <summary>Merkt ein bereits geladenes Thumbnail als zuletzt genutzt vor (MRU-Ende der
        ''' LRU-Liste) und verdrängt bei Überschreiten von MaxResidentThumbnails das am längsten
        ''' nicht mehr angefragte, nicht aktuell sichtbare Element. Muss unter _thumbnailQueueLock
        ''' aufgerufen werden (SyncLock ist pro Thread reentrant, daher auch von Aufrufern sicher,
        ''' die das Lock bereits halten).</summary>
        Private Shared Sub TouchResident(item As ImageItem)
            Dim evicted As List(Of KeyValuePair(Of ImageItem, Bitmap)) = Nothing
            SyncLock _thumbnailQueueLock
                If item._residentLruNode IsNot Nothing Then _residentLru.Remove(item._residentLruNode)
                item._residentLruNode = _residentLru.AddLast(item)
                evicted = EvictExcessLocked()
            End SyncLock
            DisposeEvictedThumbnails(evicted)
        End Sub

        ''' <summary>Verdrängt vom ältesten Ende der LRU-Liste, bis MaxResidentThumbnails erreicht
        ''' ist oder keine weiteren nicht aktuell sichtbaren Kandidaten mehr existieren. Muss unter
        ''' _thumbnailQueueLock aufgerufen werden.
        '''
        ''' Das Leeren von _thumbnail gehoert MIT unter das Lock - lag es frueher im
        ''' nachgelagerten Dispose-Schritt, konnte ein Worker sein Ergebnis dazwischen einhaengen und
        ''' die Verdraengung nullte es gleich wieder weg (bzw. umgekehrt). Herausgegeben wird deshalb
        ''' das abgeloeste Bitmap, nicht das Element.
        '''
        ''' Die Grenze gilt fuer alles zusammen: zuerst gehen die behaltenen Bilder verlassener Ordner,
        ''' aeltestes voran (Eintrag ohne Element), erst danach die des aktuellen.</summary>
        Private Shared Function EvictExcessLocked() As List(Of KeyValuePair(Of ImageItem, Bitmap))
            Dim evicted As List(Of KeyValuePair(Of ImageItem, Bitmap)) = Nothing
            If _retained.Count > 0 Then
                Dim dropped As New List(Of Bitmap)()
                _retained.Trim(Math.Max(0, _maxResidentThumbnails - _residentLru.Count), dropped)
                If dropped.Count > 0 Then
                    evicted = dropped.Select(Function(b) New KeyValuePair(Of ImageItem, Bitmap)(Nothing, b)).ToList()
                End If
            End If
            Dim node = _residentLru.First
            While _residentLru.Count > _maxResidentThumbnails AndAlso node IsNot Nothing
                Dim nextNode = node.Next
                Dim candidate = node.Value
                If Not candidate.IsProtectedFromEvictionLocked() Then
                    _residentLru.Remove(node)
                    candidate._residentLruNode = Nothing
                    candidate._thumbState = 0
                    Dim bmp = candidate._thumbnail
                    candidate._thumbnail = Nothing
                    If evicted Is Nothing Then evicted = New List(Of KeyValuePair(Of ImageItem, Bitmap))()
                    evicted.Add(New KeyValuePair(Of ImageItem, Bitmap)(candidate, bmp))
                End If
                node = nextNode
            End While
            Return evicted
        End Function

        ''' <summary>Ein per Binding an ein Image.Source gebundenes Bitmap darf erst disposed
        ''' werden, NACHDEM die UI per PropertyChanged benachrichtigt wurde und die Bindung
        ''' entfernt hat - sonst kann ein noch laufender Avalonia-Layoutdurchlauf (z.B. beim
        ''' Scrollen) auf ein bereits disposed Bitmap zugreifen und mit einer
        ''' NullReferenceException abstürzen (Image.ArrangeOverride). Das Umhängen von
        ''' Source=Nothing und das Dispose müssen daher auf dem UI-Thread und in dieser
        ''' Reihenfolge erfolgen.</summary>
        Private Shared Sub DisposeEvictedThumbnails(evicted As List(Of KeyValuePair(Of ImageItem, Bitmap)))
            If evicted IsNot Nothing Then
                For Each entry In evicted
                    Dim oldest = entry.Key
                    Dim bmp = entry.Value
                    If bmp IsNot Nothing Then
                        Dispatcher.UIThread.Post(Sub()
                                                      PerformanceTraceService.Measure("Kachel gibt ihr Bild ab",
                                                          Sub()
                                                              oldest?.RaisePropertyChanged(NameOf(Thumbnail))
                                                              bmp.Dispose()
                                                          End Sub)
                                                  End Sub, ThumbnailReadyPriority)
                    End If
                Next
            End If
        End Sub

        ' ── Vorschaubilder verlassener Ordner ───────────────────────────────────
        ' Ein Bitmap gehoert immer genau einem: einem Element oder diesem Bestand. Umgehaengt wird
        ' unter _thumbnailQueueLock.
        Private Shared ReadOnly _retained As New RetainedThumbnails()

        ''' <summary>Der Ordner dieser Elemente wird verlassen: ihre fertigen Vorschaubilder bleiben im
        ''' Speicher und stehen beim Zurueckkehren sofort da (<see cref="TryAdoptRetainedThumbnail"/>).
        ''' Was sich nicht pruefen liesse (<see cref="_thumbnailTileName"/>), wird freigegeben.</summary>
        Public Shared Sub ParkThumbnails(items As HashSet(Of ImageItem))
            If items Is Nothing Then Return
            FolderRecipeListing.DiscardAll()
            Dim dropped As New List(Of Bitmap)()
            Dim parked As New HashSet(Of ImageItem)()
            SyncLock _thumbnailQueueLock
                ' In der Reihenfolge der letzten Nutzung, damit auch hier das aelteste zuerst faellt.
                Dim node = _residentLru.First
                While node IsNot Nothing
                    Dim nextNode = node.Next
                    Dim item = node.Value
                    If item._thumbnail IsNot Nothing AndAlso Not String.IsNullOrEmpty(item._thumbnailTileName) AndAlso
                       items.Contains(item) Then
                        Dim tileName = item._thumbnailTileName
                        _retained.Add(item.ItemPath, tileName, item.DetachThumbnailLocked(), dropped)
                        parked.Add(item)
                        ' NOCH IM SCHLOSS einreihen: verdraengt gleich ein Lader dieses Bitmap, steht
                        ' seine Freigabe damit sicher hinter dieser Meldung.
                        Dispatcher.UIThread.Post(Sub() item.RaisePropertyChanged(NameOf(Thumbnail)), ThumbnailReadyPriority)
                    End If
                    node = nextNode
                End While
                _retained.Trim(Math.Max(0, _maxResidentThumbnails - _residentLru.Count), dropped)
            End SyncLock
            DisposeRetainedThumbnails(dropped)
            For Each item In items
                If Not parked.Contains(item) Then item.ReleaseThumbnail()
            Next
        End Sub

        ''' <summary>Uebernimmt das behaltene Vorschaubild dieses Elements, wenn es noch den Stand der
        ''' Datei zeigt: verglichen wird der Name, den die Kachel jetzt haette. Zeigt es einen anderen,
        ''' faellt es weg und die Kachel wird gewoehnlich geladen. <paramref name="previous"/> wie bei
        ''' <see cref="CommitThumbnail"/>.</summary>
        Private Function TryAdoptRetainedThumbnail(withoutRecipe As Boolean, generation As Integer, token As CancellationToken,
                                                   ByRef previous As Bitmap) As Boolean
            previous = Nothing
            Dim key = ItemPath
            SyncLock _thumbnailQueueLock
                If Not _retained.Contains(key) Then Return False
            End SyncLock
            ' Ausserhalb des Schlosses, der Name kann einen Blick auf die Begleitdatei kosten.
            Dim wanted = ThumbnailCacheService.CurrentTileName(key, DateModified, FileSize, withoutRecipe)
            Dim dropped As New List(Of Bitmap)()
            Dim adopted = False
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation OrElse token.IsCancellationRequested Then Return False
                Dim kept = _retained.Take(key, wanted, dropped)
                If kept IsNot Nothing Then
                    adopted = CommitThumbnail(kept, generation, previous)
                    _thumbnailTileName = wanted
                    _needsSharpThumbnail = False
                    _buildNeed = BuildNeedNo
                End If
            End SyncLock
            DisposeRetainedThumbnails(dropped)
            Return adopted
        End Function

        ''' <summary>Verwirft die behaltenen Vorschaubilder einer Datei samt ihren Varianten, bei einem
        ''' Ordner alle darunter. Fuer jeden Weg, der ein Bild aendert, verschiebt oder loescht.</summary>
        Public Shared Sub ForgetRetainedThumbnails(path As String)
            Dim dropped As New List(Of Bitmap)()
            SyncLock _thumbnailQueueLock
                If _retained.Count = 0 Then Return
                _retained.RemoveUnder(VariantKey.FileOf(path), dropped)
            End SyncLock
            DisposeRetainedThumbnails(dropped)
        End Sub

        ''' <summary>Verwirft alle behaltenen Vorschaubilder. Auch die gerade geladenen werden nicht
        ''' mehr behalten: ihre Kachel gibt es nicht mehr oder sie hat eine andere Breite.</summary>
        Public Shared Sub ForgetAllRetainedThumbnails()
            Dim dropped As New List(Of Bitmap)()
            SyncLock _thumbnailQueueLock
                _retained.Clear(dropped)
                For Each item In _residentLru
                    item._thumbnailTileName = Nothing
                Next
            End SyncLock
            DisposeRetainedThumbnails(dropped)
        End Sub

        ''' Freigeben auf dem Anzeigefaden, hinter der Meldung aus ParkThumbnails: bis dahin kann eine
        ''' alte Kachel noch auf das Bitmap zeigen (siehe DisposeEvictedThumbnails).
        Private Shared Sub DisposeRetainedThumbnails(dropped As List(Of Bitmap))
            If dropped.Count = 0 Then Return
            Dispatcher.UIThread.Post(Sub()
                                          For Each bmp In dropped
                                              bmp.Dispose()
                                          Next
                                      End Sub, ThumbnailReadyPriority)
        End Sub

        ''' <summary>Merkt den Namen der Kachel zu einem gerade eingehaengten Bild; ohne Namen bleibt es
        ''' unbekannt. Zugleich ist dann klar, dass sie daliegt.</summary>
        Private Sub RememberTileName(bmp As Bitmap, tileName As String, generation As Integer)
            If String.IsNullOrEmpty(tileName) Then Return
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation OrElse _thumbnail IsNot bmp Then Return
                _thumbnailTileName = tileName
                _buildNeed = BuildNeedNo
            End SyncLock
        End Sub

        Public Sub New(filePath As String)
            InitializePath(filePath, True)
        End Sub

        Private Sub InitializePath(filePath As String, loadFileInfo As Boolean)
            ' Der Schluessel einer zusaetzlichen Variante (Services.VariantKey) wird hier zerlegt:
            ' der Pfad bleibt der der Datei, die Kennung steht daneben. Betrachter und Editor bauen
            ' ihre Elemente aus Zeichenketten und kommen so ohne eigenen Weg zur richtigen Kachel.
            Dim variantId As String = Nothing
            filePath = Services.VariantKey.Split(filePath, variantId)
            _variantId = If(variantId, "")
            Me.FilePath = filePath
            FileName = If(_variantId.Length = 0, Path.GetFileName(filePath),
                          VariantFileName(Path.GetFileName(filePath), VariantName))
            If loadFileInfo Then EnsureFileInfoLoaded()
        End Sub

        Private Sub EnsureFileInfoLoaded()
            If _fileInfoLoaded OrElse IsFolder Then Return
            ' Offline gelten die Dateidaten aus dem Katalog (ApplyCatalogFileDates); die Groesse
            ' kennt er nicht und bleibt 0. Ein FileInfo haengt auf einer getrennten Freigabe.
            If IsOffline Then
                _fileInfoLoaded = True
                Return
            End If
            Try
                Dim info = New FileInfo(filePath)
                FileSize = info.Length
                DateModified = info.LastWriteTime
                FileCreatedAt = info.CreationTime
            Catch
                FileSize = 0
                DateModified = DateTime.MinValue
                FileCreatedAt = DateTime.MinValue
            End Try
            _fileInfoLoaded = True
        End Sub

        Public Sub RefreshFileInfo()
            If IsFolder OrElse IsOffline Then Return
            _fileInfoLoaded = False
            EnsureFileInfoLoaded()
            RaisePropertyChanged(NameOf(FileSizeText))
            RaisePropertyChanged(NameOf(DateText))
            RaisePropertyChanged(NameOf(DateFileCreatedText))
        End Sub

        Public Sub New(filePath As String, thumbnailCancellationToken As CancellationToken)
            Me.New(filePath)
            _thumbnailCancellationToken = thumbnailCancellationToken
        End Sub

        Public Sub New(filePath As String, thumbnailCancellationToken As CancellationToken, thumbnailCacheScopeId As String, thumbnailCacheScopeName As String)
            Me.New(filePath, thumbnailCancellationToken)
            _thumbnailCacheScopeId = thumbnailCacheScopeId
            _thumbnailCacheScopeName = thumbnailCacheScopeName
        End Sub

        ''' <summary>Wie der Konstruktor, nimmt Größe und Zeitstempel aber aus einem FileInfo, das der
        ''' Aufrufer bereits hat. DirectoryInfo.EnumerateFiles liefert diese Objekte fertig befüllt aus dem
        ''' Verzeichniseintrag - unter Windows direkt aus FindNextFile, unter Linux ohne zweite
        ''' Pfadauflösung. Der übliche Weg über New FileInfo(pfad) kostet dagegen einen zusätzlichen
        ''' Systemaufruf je Datei, und davon gibt es beim Öffnen eines Ordners so viele wie Bilder.</summary>
        Public Shared Function FromFileInfo(info As FileInfo, thumbnailCancellationToken As CancellationToken) As ImageItem
            Dim item = New ImageItem()
            item.InitializePath(info.FullName, False)
            Try
                item.FileSize = info.Length
                item.DateModified = info.LastWriteTime
                item.FileCreatedAt = info.CreationTime
            Catch
                item.FileSize = 0
                item.DateModified = DateTime.MinValue
                item.FileCreatedAt = DateTime.MinValue
            End Try
            item._fileInfoLoaded = True
            item._thumbnailCancellationToken = thumbnailCancellationToken
            Return item
        End Function

        Public Shared Function CreateLightweight(filePath As String,
                                                 Optional thumbnailCancellationToken As CancellationToken = Nothing,
                                                 Optional thumbnailCacheScopeId As String = Nothing,
                                                 Optional thumbnailCacheScopeName As String = Nothing) As ImageItem
            Dim item = New ImageItem()
            item.InitializePath(filePath, False)
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._thumbnailCacheScopeId = thumbnailCacheScopeId
            item._thumbnailCacheScopeName = thumbnailCacheScopeName
            Return item
        End Function

        ''' <summary>Baut ein Item für ein Immich-Asset. FilePath = Original-Dateiname (nur zur
        ''' endungsbasierten Format-/Editier-Erkennung, KEIN lokaler Pfad); die Metadaten kommen fertig
        ''' aus dem Immich-Album-Abruf, sodass keine FileInfo-/EXIF-Zugriffe auf Platte nötig sind.</summary>
        Public Shared Function CreateImmichItem(asset As ImmichAsset, Optional thumbnailCancellationToken As CancellationToken = Nothing) As ImageItem
            Dim item = New ImageItem()
            ' Eindeutiger Pseudo-Pfad: die Asset-UUID hält ihn kollisionsfrei (zwei Album-Bilder dürfen
            ' denselben Original-Namen tragen), während GetFileName/GetExtension weiterhin Anzeigename
            ' und Endung liefern - Letztere steuert Video-/RAW-/Editierbarkeits-Erkennung.
            Dim displayName = If(String.IsNullOrEmpty(asset.FileName), asset.Id, asset.FileName)
            item.InitializePath(Services.ImmichService.MakePseudoPath(asset.Id, asset.FileName), False)
            item.FileName = displayName
            item._immichAssetId = asset.Id
            item._immichOriginalFileName = asset.FileName
            item._immichUpdatedAt = asset.UpdatedAt
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._fileInfoLoaded = True
            item.IsFolder = False
            item.ImageWidth = asset.Width
            item.ImageHeight = asset.Height
            item.FileSize = asset.FileSizeBytes
            item.IsFavorite = asset.IsFavorite
            item.Rating = asset.Rating
            item.Tags = If(asset.Tags, New List(Of String)())
            item.ExifDateTaken = asset.ExifDateTaken
            item.ExifDateModified = asset.ExifDateModified
            item.ExifCamera = asset.Camera
            item.ExifIso = asset.Iso
            item.ExifAperture = asset.Aperture
            item.ExifLens = asset.Lens
            item.ExifFocalLength = asset.FocalLengthMm
            item.ExifShutterSpeed = asset.ShutterSpeed
            item.PlaceCity = If(asset.City, "")
            item.PlaceCountry = If(asset.Country, "")
            item.SetServerCoordinates(asset.GpsLatitude, asset.GpsLongitude)
            Dim created = If(asset.FileCreatedAt.HasValue, asset.FileCreatedAt.Value, DateTime.MinValue)
            item.FileCreatedAt = created
            item.DateModified = If(asset.FileModifiedAt.HasValue, asset.FileModifiedAt.Value, created)
            Return item
        End Function

        ''' <summary>Baut ein Element aus einer Nextcloud-Aufnahme. Gegenstueck zu
        ''' <see cref="CreateImmichItem"/>: der Pseudo-Pfad traegt die Dateikennung, damit zwei
        ''' gleichnamige Bilder aus verschiedenen Ordnern unterscheidbar bleiben, waehrend Endung und
        ''' Anzeigename weiter aus dem Namen kommen.</summary>
        Public Shared Function CreateNextcloudItem(photo As NextcloudService.NextcloudPhoto,
                                                   Optional thumbnailCancellationToken As CancellationToken = Nothing) As ImageItem
            Dim item = New ImageItem()
            If photo Is Nothing Then Return item
            Dim id = photo.FileId.ToString(Globalization.CultureInfo.InvariantCulture)
            Dim displayName = photo.DisplayName
            item.InitializePath(NextcloudService.MakePseudoPath(id, displayName), False)
            item.FileName = displayName
            item._nextcloudFileId = id
            item._nextcloudPath = If(photo.FileName, "")
            item._nextcloudETag = If(photo.ETag, "")
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._fileInfoLoaded = True
            item.IsFolder = False
            item.ImageWidth = photo.Width
            item.ImageHeight = photo.Height
            item.FileSize = photo.Size
            item.SetServerCoordinates(photo.Latitude, photo.Longitude)
            ' Die Aufnahmezeit kommt als Sekunden seit 1970. TakenEpoch waehlt zwischen den beiden
            ' Feldnamen, die der Server je nach Endpunkt benutzt.
            Dim taken = photo.TakenTime
            If taken.HasValue Then
                item.ExifDateTaken = taken
                item.FileCreatedAt = taken.Value
                item.DateModified = If(photo.Mtime > 0, DateTimeOffset.FromUnixTimeSeconds(photo.Mtime).LocalDateTime, taken.Value)
            End If
            Return item
        End Function

        ''' <summary>Baut ein Element aus einem Suchtreffer.
        '''
        ''' Der Treffer bringt Dateikennung UND Pfad im Dateibaum mit - beides zusammen ist alles,
        ''' was ein Element braucht: die Kennung traegt Vorschaubild und Original, der Pfad den
        ''' Rueckweg (Begleitdatei, Ersetzen, Album). Groesse und Aufnahmezeit fehlen und kommen mit
        ''' den Einzelheiten nach, sobald die Kachel sichtbar wird - genau wie in der Zeitachse.</summary>
        Public Shared Function CreateNextcloudSearchItem(hit As NextcloudService.NextcloudSearchHit,
                                                         Optional thumbnailCancellationToken As CancellationToken = Nothing) As ImageItem
            Dim item = New ImageItem()
            If hit Is Nothing OrElse String.IsNullOrEmpty(hit.FileId) Then Return item
            Dim displayName = If(String.IsNullOrWhiteSpace(hit.FileName), hit.FileId, hit.FileName)
            item.InitializePath(NextcloudService.MakePseudoPath(hit.FileId, displayName), False)
            item.FileName = displayName
            item._nextcloudFileId = hit.FileId
            item._nextcloudPath = If(hit.PathInTree, "")
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._fileInfoLoaded = True
            item.IsFolder = False
            Return item
        End Function

        ''' <summary>Baut ein Element aus einem Eintrag im Nextcloud-Papierkorb.
        '''
        ''' Der Pseudo-Pfad traegt weiterhin die Dateikennung - sie bleibt beim Loeschen erhalten und
        ''' ist der Schluessel fuer das Vorschaubild. Die ADRESSE des Eintrags kommt zusaetzlich mit:
        ''' im Papierkorb heisst die Datei "Bild.jpg.d1754812345", und nur ueber diese Adresse laesst
        ''' sie sich zurueckholen oder herunterladen.</summary>
        Public Shared Function CreateNextcloudTrashItem(entry As NextcloudService.NextcloudTrashEntry,
                                                        Optional thumbnailCancellationToken As CancellationToken = Nothing) As ImageItem
            Dim item = New ImageItem()
            If entry Is Nothing Then Return item
            Dim id = If(entry.FileId, "")
            Dim displayName = If(String.IsNullOrWhiteSpace(entry.DisplayName), id, entry.DisplayName)
            item.InitializePath(NextcloudService.MakePseudoPath(id, displayName), False)
            item.FileName = displayName
            item._nextcloudFileId = id
            item._thumbnailCancellationToken = thumbnailCancellationToken
            item._fileInfoLoaded = True
            item.IsFolder = False
            item.IsTrashed = True
            item.NextcloudTrashUrl = If(entry.Url, "")
            item.TrashOriginalLocation = If(entry.OriginalLocation, "")
            item.FileSize = entry.Size
            If entry.DeletedEpoch > 0 Then
                ' Als Aenderungsdatum steht der Zeitpunkt des Loeschens da - danach sortiert die
                ' Galerie, und im Papierkorb ist genau das die interessante Reihenfolge.
                Dim deletedAt = DateTimeOffset.FromUnixTimeSeconds(entry.DeletedEpoch).LocalDateTime
                item.DateModified = deletedAt
                item.FileCreatedAt = deletedAt
            End If
            Return item
        End Function

        ''' <summary>Übernimmt die vollständigen, sortierbaren Metadaten eines Immich-Assets. Derselbe
        ''' Weg aktualisiert sowohl den sofort angezeigten lokalen Katalog beim Server-Abgleich als auch
        ''' die später eintreffende Detailantwort eines sichtbaren Elements.</summary>
        Public Sub ApplyImmichMetadata(asset As ImmichAsset, Optional replaceMissingDates As Boolean = False)
            If Not IsImmichAsset OrElse asset Is Nothing Then Return
            FileSize = asset.FileSizeBytes
            RaisePropertyChanged(NameOf(FileSizeText))
            Me.Rating = asset.Rating
            Me.IsFavorite = asset.IsFavorite
            ImageWidth = asset.Width
            ImageHeight = asset.Height
            ExifCamera = asset.Camera
            ExifIso = asset.Iso
            ExifAperture = asset.Aperture
            ExifLens = asset.Lens
            ExifFocalLength = asset.FocalLengthMm
            ExifShutterSpeed = asset.ShutterSpeed
            PlaceCity = If(asset.City, "")
            PlaceCountry = If(asset.Country, "")
            SetServerCoordinates(asset.GpsLatitude, asset.GpsLongitude)
            If replaceMissingDates OrElse asset.ExifDateTaken.HasValue Then ExifDateTaken = asset.ExifDateTaken
            If replaceMissingDates OrElse asset.ExifDateModified.HasValue Then ExifDateModified = asset.ExifDateModified
            If asset.FileCreatedAt.HasValue Then
                FileCreatedAt = asset.FileCreatedAt.Value
            ElseIf replaceMissingDates Then
                FileCreatedAt = DateTime.MinValue
            End If
            If asset.FileModifiedAt.HasValue Then
                DateModified = asset.FileModifiedAt.Value
            ElseIf asset.FileCreatedAt.HasValue Then
                DateModified = asset.FileCreatedAt.Value
            ElseIf replaceMissingDates Then
                DateModified = DateTime.MinValue
            End If
            RaisePropertyChanged(NameOf(DateText))
            Me.Tags = If(asset.Tags, New List(Of String)())
            RaisePropertyChanged(NameOf(Tags))
            RaisePropertyChanged(NameOf(SearchText))
        End Sub

        ''' <param name="offline">Der Ordner liegt auf einem nicht erreichbaren Laufwerk und kommt
        ''' aus dem Katalog: kein Blick auf die Platte, das Element traegt <see cref="IsOffline"/>.</param>
        ''' <param name="missing">Mit <paramref name="offline"/>: der Grund ist ein Ordner, den es
        ''' nicht mehr gibt (<see cref="IsFolderMissing"/>), nicht das Laufwerk.</param>
        Public Shared Function FromFolder(folderPath As String, Optional offline As Boolean = False, Optional missing As Boolean = False) As ImageItem
            Dim item = New ImageItem()
            item.FilePath = folderPath
            item.FileName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            If String.IsNullOrEmpty(item.FileName) Then item.FileName = folderPath
            item.IsFolder = True
            If offline Then
                item.IsOffline = True
                item.IsFolderMissing = missing
                item.DateModified = DateTime.MinValue
                Return item
            End If

            Try
                Dim info = New DirectoryInfo(folderPath)
                item.DateModified = info.LastWriteTime
            Catch
                item.DateModified = DateTime.MinValue
            End Try

            Return item
        End Function

        Public Shared Function CreateParentFolderEntry(folderPath As String, Optional offline As Boolean = False, Optional missing As Boolean = False) As ImageItem
            Dim item = FromFolder(folderPath, offline, missing)
            item.IsParentFolderEntry = True
            item.FileName = ".."
            Return item
        End Function

        ''' <summary>Kopfzeile einer Gruppe fuer die Gruppenansicht. Bewusst OHNE Dateipfad: der
        ''' Eintrag darf nie in einen Weg geraten, der eine Datei erwartet.</summary>
        Public Shared Function CreateGroupHeader(title As String, countText As String) As ImageItem
            Dim item As New ImageItem()
            item.IsGroupHeader = True
            item.GroupTitle = If(title, "")
            item.GroupCountText = If(countText, "")
            item.FileName = If(title, "")
            Return item
        End Function

        Private Sub New()
        End Sub

        Public ReadOnly Property FileSizeText As String
            Get
                If IsFolder Then Return LocalizationService.T("Ordner")
                EnsureFileInfoLoaded()
                Dim kb = FileSize / 1024.0
                If FileSize < 1024 Then Return $"{FileSize} B"
                If kb < 1024 Then Return $"{kb:F0} KB"
                Return $"{kb / 1024:F1} MB"
            End Get
        End Property

        Public ReadOnly Property DateText As String
            Get
                ' Der Weg nach oben zeigt kein Datum, siehe CaptionText.
                If IsParentFolderEntry Then Return ""
                EnsureFileInfoLoaded()
                Return LocalizationService.FormatDateTime(DateModified)
            End Get
        End Property

        Public ReadOnly Property DateFileCreatedText As String
            Get
                If IsParentFolderEntry Then Return ""
                EnsureFileInfoLoaded()
                If FileCreatedAt = DateTime.MinValue Then Return ""
                Return LocalizationService.FormatDateTime(FileCreatedAt)
            End Get
        End Property

        Public ReadOnly Property DateExifTakenText As String
            Get
                If Not _exifDateTaken.HasValue Then Return ""
                Return LocalizationService.FormatDateTime(ExifService.ToDisplayTime(_exifDateTaken.Value, _exifDateTakenOffset))
            End Get
        End Property

        Public ReadOnly Property DateExifModifiedText As String
            Get
                If Not _exifDateModified.HasValue Then Return ""
                Return LocalizationService.FormatDateTime(_exifDateModified.Value)
            End Get
        End Property

        ' Die sechs Angaben unter der Kachel und in der Liste, drei Zeilen zu je links und rechts.
        ' Welche Angabe wo steht, bestimmt die Wahl in den Einstellungen (TileCaptionSettings).
        Public ReadOnly Property CaptionRow1Left As String
            Get
                Return CaptionText(TileCaptionSettings.LeftField(0))
            End Get
        End Property

        Public ReadOnly Property CaptionRow1Right As String
            Get
                Return CaptionText(TileCaptionSettings.RightField(0))
            End Get
        End Property

        Public ReadOnly Property CaptionRow2Left As String
            Get
                Return CaptionText(TileCaptionSettings.LeftField(1))
            End Get
        End Property

        Public ReadOnly Property CaptionRow2Right As String
            Get
                Return CaptionText(TileCaptionSettings.RightField(1))
            End Get
        End Property

        Public ReadOnly Property CaptionRow3Left As String
            Get
                Return CaptionText(TileCaptionSettings.LeftField(2))
            End Get
        End Property

        Public ReadOnly Property CaptionRow3Right As String
            Get
                Return CaptionText(TileCaptionSettings.RightField(2))
            End Get
        End Property

        ''' <summary>Der Text einer Angabe fuer die Zeilen unter der Kachel. Leer, wenn das Bild
        ''' den Wert nicht hat; die Zeile selbst bleibt dann trotzdem stehen (siehe
        ''' TileCaptionSettings, gleich hohe Kacheln).
        '''
        ''' <para>Das AUFNAHMEDATUM faellt auf das Aenderungsdatum der Datei zurueck, wenn es keines
        ''' gibt (Bildschirmfotos, PNG, manche Videos). Sonst stuende bei solchen Bildern gar kein
        ''' Datum unter der Kachel. Bis der Metadatenlauf ein Bild gelesen hat, steht deshalb
        ''' kurz das Dateidatum da.</para>
        '''
        ''' <para>Ein ORDNER hat nur ein Datum und keine Aufnahmedaten: jede Datumsangabe zeigt sein
        ''' Aenderungsdatum, die Dateigroesse das Wort "Ordner", alles andere bleibt leer.</para></summary>
        Private Function CaptionText(field As TileCaptionField) As String
            If IsFolder Then
                Select Case field
                    Case TileCaptionField.DateTaken, TileCaptionField.FileModified, TileCaptionField.FileCreated
                        ' Die Kachel ".." ist der Weg nach oben, kein Inhalt dieses Ordners: ihr
                        ' Aenderungsdatum stand fremd zwischen den Bildern (Forum, Beitrag zur Galerie).
                        If IsParentFolderEntry Then Return ""
                        Return FileDateText(DateModified)
                    Case TileCaptionField.FileSize
                        Return FileSizeText
                    Case Else
                        Return ""
                End Select
            End If
            Dim invariant = Globalization.CultureInfo.InvariantCulture
            Select Case field
                Case TileCaptionField.DateTaken
                    If _exifDateTaken.HasValue Then Return LocalizationService.FormatDateTime(ExifService.ToDisplayTime(_exifDateTaken.Value, _exifDateTakenOffset))
                    EnsureFileInfoLoaded()
                    Return FileDateText(DateModified)
                Case TileCaptionField.FileModified
                    EnsureFileInfoLoaded()
                    Return FileDateText(DateModified)
                Case TileCaptionField.FileCreated
                    EnsureFileInfoLoaded()
                    Return FileDateText(_fileCreatedAt)
                Case TileCaptionField.Dimensions
                    Return DimensionsText
                Case TileCaptionField.Megapixels
                    If _imageWidth <= 0 OrElse _imageHeight <= 0 Then Return ""
                    Return $"{_imageWidth * CDbl(_imageHeight) / 1_000_000.0:F1} MP"
                Case TileCaptionField.FileSize
                    Return FileSizeText
                Case TileCaptionField.FileType
                    ' Ueber den angezeigten Namen: ein Immich-Asset hat einen Pseudo-Pfad ohne Endung.
                    Return IO.Path.GetExtension(DisplayFileName).TrimStart("."c).ToUpperInvariant()
                Case TileCaptionField.Camera
                    Return ImageInfoService.DisplayCameraName(_exifCamera)
                Case TileCaptionField.Lens
                    Return _exifLens
                Case TileCaptionField.FocalLength
                    If Not _exifFocalLength.HasValue Then Return ""
                    Return _exifFocalLength.Value.ToString("0.#", invariant) & " mm"
                Case TileCaptionField.Aperture
                    If Not _exifAperture.HasValue Then Return ""
                    Return "f/" & _exifAperture.Value.ToString("0.#", invariant)
                Case TileCaptionField.ShutterSpeed
                    Return _exifShutterSpeed
                Case TileCaptionField.Iso
                    If Not _exifIso.HasValue Then Return ""
                    Return "ISO " & _exifIso.Value.ToString(invariant)
                Case TileCaptionField.Place
                    ' Ein Immich-Asset traegt den Ort des Servers, ein lokales Bild den des Katalogs.
                    If _placeCity.Length > 0 OrElse _placeCountry.Length > 0 Then Return PlacePanelService.TextFor(Me)
                    Return CatalogPlace
                Case Else
                    Return ""
            End Select
        End Function

        ' Ob eine Zeile im Tooltip des Filmstreifens etwas zeigt. Anders als unter der Kachel darf
        ' eine Zeile hier je Bild wegfallen: ein Tooltip steht allein, es gibt keine Nachbarn, mit
        ' denen er gleich hoch sein muesste.
        Public ReadOnly Property HasCaptionRow1 As Boolean
            Get
                Return CaptionRowHasText(CaptionRow1Left, CaptionRow1Right)
            End Get
        End Property

        Public ReadOnly Property HasCaptionRow2 As Boolean
            Get
                Return CaptionRowHasText(CaptionRow2Left, CaptionRow2Right)
            End Get
        End Property

        Public ReadOnly Property HasCaptionRow3 As Boolean
            Get
                Return CaptionRowHasText(CaptionRow3Left, CaptionRow3Right)
            End Get
        End Property

        Private Shared Function CaptionRowHasText(left As String, right As String) As Boolean
            Return Not String.IsNullOrEmpty(left) OrElse Not String.IsNullOrEmpty(right)
        End Function

        Private _catalogCaptionLoaded As Boolean

        ''' <summary>Holt die Katalogwerte, aus denen sich die Angaben zusammensetzen, fuer GENAU
        ''' dieses Element. Gedacht fuer die schlanken Eintraege des Filmstreifens: sie bringen
        ''' keine Katalogwerte mit, und sie alle beim Oeffnen eines Ordners nachzuladen hiesse eine
        ''' Abfrage ueber den ganzen Ordner fuer einen Tooltip, den man vielleicht nie oeffnet. Der
        ''' Tooltip ruft das beim Oeffnen, eine Zeile aus dem Katalog, einmal je Element.
        '''
        ''' Ein Serverbild hat keinen lokalen Katalogeintrag; dort bleibt es beim Namen und dem,
        ''' was das Element ohnehin traegt.</summary>
        Public Sub EnsureCatalogCaptionLoaded()
            If _catalogCaptionLoaded OrElse IsFolder OrElse IsRemoteAsset OrElse String.IsNullOrEmpty(_filePath) Then Return
            _catalogCaptionLoaded = True
            Dim meta As LibraryImageMeta = Nothing
            Try
                If Not LibraryService.Instance.GetMetaForPaths({_filePath}).TryGetValue(_filePath, meta) Then Return
            Catch
                ' Katalog nicht erreichbar: dann steht im Tooltip nur, was das Element schon weiss.
                Return
            End Try
            ImageWidth = meta.ImageWidth.GetValueOrDefault()
            ImageHeight = meta.ImageHeight.GetValueOrDefault()
            ExifDateTaken = ExifService.ParseExifDateTime(meta.DateTaken)
            ExifDateTakenOffset = meta.DateTakenOffset
            ExifDateModified = ExifService.ParseExifDateTime(meta.DateModifiedExif)
            ExifCamera = meta.Camera
            CaptureMode = meta.CaptureMode
            SetMotion(meta.MotionKind, meta.MotionId)
            ExifIso = meta.Iso
            ExifAperture = meta.Aperture
            ExifLens = meta.Lens
            ExifFocalLength = meta.FocalLengthMm
            ExifShutterSpeed = meta.ShutterSpeed
            SetCatalogPlace(meta.City, meta.Country, meta.CountryCode)
            CatalogSearchText = meta.CatalogSearchText
        End Sub

        ''' Ein Datum, das es nicht gibt (DateTime.MinValue), ist leer und nicht der 1. Januar 0001.
        Private Shared Function FileDateText(value As DateTime) As String
            If value = DateTime.MinValue Then Return ""
            Return LocalizationService.FormatDateTime(value)
        End Function

        Public ReadOnly Property Thumbnail As Bitmap
            Get
                If IsFolder Then Return Nothing
                Return _thumbnail
            End Get
        End Property

        Private _folderThumbnail As Bitmap

        ''' <summary>Vorschaubild eines Ordners (nur gesetzt, wenn die Einstellung
        ''' "Vorschaubilder auf Ordnern anzeigen" aktiv ist).</summary>
        Public ReadOnly Property FolderThumbnail As Bitmap
            Get
                If Not IsFolder Then Return Nothing
                Return _folderThumbnail
            End Get
        End Property

        Public ReadOnly Property HasFolderThumbnail As Boolean
            Get
                Return IsFolder AndAlso _folderThumbnail IsNot Nothing
            End Get
        End Property

        ''' <summary>Zeigt das grosse Ordnersymbol in der Kachelmitte, solange kein
        ''' Ordner-Vorschaubild gesetzt ist.</summary>
        Public ReadOnly Property ShowFolderIcon As Boolean
            Get
                Return IsFolder AndAlso _folderThumbnail Is Nothing
            End Get
        End Property

        ''' <summary>Setzt das Ordner-Vorschaubild und gibt ein etwaiges altes Bitmap nach der
        ''' UI-Benachrichtigung frei.</summary>
        Public Sub SetFolderThumbnail(bmp As Bitmap)
            If Not IsFolder Then
                bmp?.Dispose()
                Return
            End If
            Dim previous As Bitmap = Nothing
            SyncLock _thumbnailQueueLock
                previous = _folderThumbnail
                _folderThumbnail = bmp
            End SyncLock
            Dispatcher.UIThread.Post(Sub()
                                         RaisePropertyChanged(NameOf(FolderThumbnail))
                                         RaisePropertyChanged(NameOf(HasFolderThumbnail))
                                         RaisePropertyChanged(NameOf(ShowFolderIcon))
                                         If previous IsNot Nothing AndAlso Not Object.ReferenceEquals(previous, bmp) Then
                                             previous.Dispose()
                                         End If
                                     End Sub, ThumbnailReadyPriority)
        End Sub

        ''' <summary>Entfernt ein gesetztes Ordner-Vorschaubild und gibt dessen Bitmap frei.</summary>
        Public Sub ClearFolderThumbnail()
            Dim previous As Bitmap = Nothing
            SyncLock _thumbnailQueueLock
                previous = _folderThumbnail
                _folderThumbnail = Nothing
            End SyncLock
            If previous IsNot Nothing Then
                Dispatcher.UIThread.Post(Sub()
                                             RaisePropertyChanged(NameOf(FolderThumbnail))
                                             RaisePropertyChanged(NameOf(HasFolderThumbnail))
                                             RaisePropertyChanged(NameOf(ShowFolderIcon))
                                             previous.Dispose()
                                         End Sub, ThumbnailReadyPriority)
            End If
        End Sub

        ''' <summary>Breite geteilt durch Hoehe, oder 0, wenn es sich nicht sagen laesst.
        '''
        ''' <para>Gebraucht von der Fotowand, die jedem Bild seine echte Hoehe gibt. ZWEI Quellen,
        ''' und die Reihenfolge ist entscheidend.</para>
        '''
        ''' <para>ZUERST DAS VORSCHAUBILD, denn es ist die einzige Quelle, in der die DREHUNG schon
        ''' steckt: die Kachel wird beim Erzeugen ausgerichtet (siehe ThumbnailCacheService), und sie
        ''' ist auf feste Breite skaliert, ihr Verhaeltnis ist also das des fertigen Bildes.</para>
        '''
        ''' <para>DANN DER KATALOG, und der ist nur ein Anlauf. Er traegt die Masse, WIE SIE IN DER
        ''' DATEI STEHEN: eine Kamera, die hochkant aufnimmt und das ueber das Orientierungsmerkmal
        ''' vermerkt, legt 6000x4000 ab und meint 4000x6000. Solange kein Vorschaubild da ist, steht
        ''' so ein Bild deshalb quer in der Wand und rueckt sich zurecht, sobald die Kachel da ist
        ''' (Nutzerbefund 21.09.2026). Den Katalog trotzdem zu fragen ist richtig: er antwortet
        ''' sofort, und fuer die allermeisten Bilder stimmt es.</para>
        '''
        ''' <para>Fuer einen Ordner gibt es keines von beidem, er bekommt in der Wand ein festes
        ''' Mass.</para>
        '''
        ''' <para>DAS ZULETZT GEMESSENE VORSCHAUBILD GILT WEITER, wenn es aus dem Speicher faellt
        ''' (siehe DisposeEvictedThumbnails). Ohne das sprang eine Hochkant-Kachel beim
        ''' Zurueckrollen auf das ungedrehte Katalogmass und erst mit dem neuen Vorschaubild
        ''' wieder zurueck.</para></summary>
        Public ReadOnly Property DisplayAspectRatio As Double
            Get
                If IsFolder Then Return 0
                Dim thumb = _thumbnail
                If thumb IsNot Nothing AndAlso thumb.PixelSize.Width > 0 AndAlso thumb.PixelSize.Height > 0 Then
                    _thumbnailAspectRatio = thumb.PixelSize.Width / CDbl(thumb.PixelSize.Height)
                    Return _thumbnailAspectRatio
                End If
                If _thumbnailAspectRatio > 0 Then Return _thumbnailAspectRatio
                If _imageWidth > 0 AndAlso _imageHeight > 0 Then Return _imageWidth / CDbl(_imageHeight)
                Return 0
            End Get
        End Property

        ''' <summary>Reiht das Element mit niedrigster Priorität ein - wird erst abgearbeitet, wenn
        ''' die Viewport-Warteschlange leer ist (d.h. im "Ruhezustand", nicht während aktivem
        ''' Scrollen). No-op, falls das Element bereits geladen/geladen wird/schon eingereiht ist.</summary>
        Public Sub RequestBackgroundThumbnail()
            If IsFolder Then Return
            QueueThumbnail(BackgroundThumbnailPriority)
        End Sub

        ''' <summary>Reiht alle Bilder eines Ordners/Filmstreifens mit Hintergrund-Priorität ein,
        ''' damit sie im Ruhezustand nach und nach Thumbnails bekommen - auch solche, die nie in
        ''' die Nähe des sichtbaren Bereichs gescrollt wurden.</summary>
        Public Shared Sub QueueBackgroundThumbnails(items As IEnumerable(Of ImageItem))
            If items Is Nothing Then Return
            ' Rückwärts einreihen: die Hintergrund-Warteschlange ist LIFO, damit Elemente, die
            ' zuletzt weggescrollt wurden, bevorzugt behandelt werden. Für den initialen Füllvorgang
            ' eines ganzen Ordners soll aber vorne im Ordner begonnen werden, daher umgekehrt.
            For Each item In items.Reverse()
                item?.RequestBackgroundThumbnail()
            Next
        End Sub

        Private Sub QueueThumbnail(priority As Integer)
            Dim state = Volatile.Read(_thumbState)
            If state = 2 Then
                TouchResident(Me)
                Return
            End If
            ' Steht schon als Hintergrundarbeit in der Schlange und soll nicht hochgestuft
            ' werden - dann gar nicht erst sperren.
            If state = 1 AndAlso priority = BackgroundThumbnailPriority Then Return

            SyncLock _thumbnailQueueLock
                If _thumbState = 2 Then
                    TouchResident(Me)
                    Return
                End If
                _evictThumbnailAfterLoad = False
                If _thumbState = 0 Then
                    _thumbState = 1
                    If priority >= ViewportThumbnailPriority Then
                        _inViewportQueue = True
                        _inBackgroundQueue = False
                        _viewportQueue.Add(Me)
                    Else
                        _inViewportQueue = False
                        _inBackgroundQueue = True
                        _backgroundQueue.Add(Me)
                    End If
                ElseIf _thumbState = 1 AndAlso priority >= ViewportThumbnailPriority AndAlso _inBackgroundQueue AndAlso
                       Not (_needsSharpThumbnail AndAlso _thumbnail IsNot Nothing) Then
                    ' Aus der Hintergrundschlange in die sichtbare hochstufen. Nicht eine Kachel mit
                    ' Platzhalter: die hat schon ein Bild.
                    _backgroundQueue.Remove(Me)
                    _inViewportQueue = True
                    _inBackgroundQueue = False
                    _viewportQueue.Add(Me)
                ElseIf _thumbState = 1 AndAlso priority >= ViewportThumbnailPriority AndAlso _inViewportQueue Then
                    _viewportQueue.Remove(Me)
                    _viewportQueue.Add(Me)
                End If
                StartThumbnailWorkersLocked()
            End SyncLock
        End Sub

        Public Shared Sub SetViewportThumbnailRequests(items As IEnumerable(Of ImageItem))
            If items Is Nothing Then Return

            SyncLock _thumbnailQueueLock
                Dim requested = items.
                    Where(Function(i) i IsNot Nothing AndAlso i.IsImage).
                    Distinct().
                    ToList()
                Dim requestedSet = New HashSet(Of ImageItem)(requested)

                ' Aufgebaute Kacheln behalten ihren Platz in der sichtbaren Schlange, auch wenn der
                ' gerechnete Bereich sie nicht nennt (siehe _realizedTileCount).
                For Each queued In _viewportQueue.ToList()
                    If requestedSet.Contains(queued) OrElse queued._realizedTileCount > 0 Then Continue For
                    queued._inViewportQueue = False
                    If Not queued._inBackgroundQueue AndAlso Not queued._isThumbnailLoading AndAlso queued._thumbState = 1 Then
                        ' Nicht komplett aus jeder Warteschlange werfen (state=0) - das würde das
                        ' Element verwaisen lassen, bis es exakt wieder in den strikt sichtbaren
                        ' Bereich gescrollt wird. Stattdessen mit Hintergrund-Priorität weiterführen,
                        ' damit ein schnell wieder weggescrolltes Element garantiert irgendwann vom
                        ' Background-Worker abgearbeitet wird, statt dauerhaft eine Lücke zu bleiben.
                        queued._inBackgroundQueue = True
                        _backgroundQueue.Add(queued)
                    End If
                Next
                _viewportQueue.RemoveAll(Function(i) Not requestedSet.Contains(i) AndAlso i._realizedTileCount = 0)

                For Each item In requested
                    item._evictThumbnailAfterLoad = False
                    If item._thumbState = 2 OrElse item._isThumbnailLoading Then Continue For
                    ' Mit Platzhalter bleibt sie in der Hintergrund-Schlange (siehe _needsSharpThumbnail).
                    If item._needsSharpThumbnail AndAlso item._thumbnail IsNot Nothing Then Continue For

                    If item._inBackgroundQueue Then
                        _backgroundQueue.Remove(item)
                        item._inBackgroundQueue = False
                    End If

                    If item._inViewportQueue Then _viewportQueue.Remove(item)

                    item._thumbState = 1
                    item._inViewportQueue = True
                    _viewportQueue.Add(item)
                Next

                ' Erst nach der obigen Schleife anfassen, damit ein durch das Anfassen eines
                ' Items ausgelöster Verdrängungs-Durchlauf (siehe TouchResident) nicht versehentlich
                ' ein noch nicht durchlaufenes Item aus genau diesem Batch trifft.
                For Each item In requested
                    If item._thumbState = 2 Then TouchResident(item)
                Next

                StartThumbnailWorkersLocked()
            End SyncLock
        End Sub

        Private Shared Sub StartThumbnailWorkersLocked()
            While _runningThumbnailWorkers < CurrentThumbnailWorkerCap() AndAlso
                  (_viewportQueue.Count > 0 OrElse _backgroundQueue.Count > 0)
                _runningThumbnailWorkers += 1
                Task.Run(AddressOf RunThumbnailWorkerAsync)
            End While
        End Sub

        ''' Unter _thumbnailQueueLock aufrufen. Immich-Ansichten (Netz-Abrufe) bekommen mehr
        ''' parallele Worker als lokale Decodes - gemischte Warteschlangen kommen praktisch
        ''' nicht vor (eine Galerie-Ansicht ist lokal ODER Immich), deshalb reicht der Blick
        ''' auf die als naechstes anstehenden Viewport-Elemente (LIFO-Ende).
        Private Shared Function CurrentThumbnailWorkerCap() As Integer
            Dim localPath As String = Nothing
            For i = _viewportQueue.Count - 1 To Math.Max(0, _viewportQueue.Count - 4) Step -1
                If _viewportQueue(i)._immichAssetId IsNot Nothing Then Return MaxParallelImmichThumbnailJobs
                If localPath Is Nothing Then localPath = _viewportQueue(i)._filePath
            Next
            ' Vier ist die Obergrenze fuer LOKALE Kacheln. Auf einer drehenden Platte bringen vier
            ' gleichzeitige Leser weniger als zwei, und auf einem knappen Rechner kostet jeder Leser
            ' Speicher; beides beantwortet IoConcurrencyService. Der Netzweg oben bleibt unberuehrt,
            ' dort gibt es keine Kopfbewegung.
            Return Services.IoConcurrencyService.RecommendedReaders(localPath, MaxParallelThumbnailJobs)
        End Function

        Private Shared Async Function RunThumbnailWorkerAsync() As Task
            While True
                Dim item As ImageItem = Nothing
                Dim isBackgroundItem As Boolean = False
                ' Der Generationsstand wird beim AUSREIHEN genommen, nicht erst im Lader: sonst
                ' bliebe zwischen Ausreihen und Lesen ein Fenster, in dem ein ClearThumbnail
                ' unbemerkt bliebe und dieser Worker sein veraltetes Bild trotzdem einhaengt.
                Dim generation As Integer = 0
                SyncLock _thumbnailQueueLock
                    If _viewportQueue.Count > 0 Then
                        ' LIFO: most recently requested viewport item first
                        item = _viewportQueue(_viewportQueue.Count - 1)
                        _viewportQueue.RemoveAt(_viewportQueue.Count - 1)
                        item._inViewportQueue = False
                        item._isThumbnailLoading = True
                    ElseIf _backgroundQueue.Count > 0 AndAlso _runningBackgroundWorkers < MaxConcurrentBackgroundJobs AndAlso
                           TakeBackgroundItemsWhileRoomLocked() Then
                        ' LIFO: most recently accessed background item first
                        item = _backgroundQueue(_backgroundQueue.Count - 1)
                        _backgroundQueue.RemoveAt(_backgroundQueue.Count - 1)
                        item._inBackgroundQueue = False
                        item._isThumbnailLoading = True
                        isBackgroundItem = True
                        _runningBackgroundWorkers += 1
                    Else
                        ' Entweder ist nichts mehr zu tun, oder die Hintergrund-Kapazität ist
                        ' bereits ausgeschöpft - dieser Worker beendet sich, damit er nicht
                        ' unnötig Kapazität blockiert. StartThumbnailWorkersLocked startet bei
                        ' Bedarf sofort einen neuen, sobald wieder Viewport-Kapazität frei wird.
                        _runningThumbnailWorkers -= 1
                        Return
                    End If
                    generation = item._thumbnailGeneration
                    _loadingItems.Add(item)
                End SyncLock

                Try
                    Await item.LoadThumbnailAsync(generation)
                Catch
                End Try

                item.ApplyDeferredEviction()
                SyncLock _thumbnailQueueLock
                    item._isThumbnailLoading = False
                    _loadingItems.Remove(item)
                    If isBackgroundItem Then _runningBackgroundWorkers -= 1
                End SyncLock
            End While
        End Function

        ''' <summary>Raeumt die Hintergrund-Schlange auf, solange der Speicher der Vorschaubilder voll
        ''' ist, und sagt, ob danach noch ein Element zum Laden obenauf liegt. Unter
        ''' _thumbnailQueueLock aufrufen.
        '''
        ''' VORLADEN DARF NICHTS VERDRAENGEN. Die Hintergrund-Schlange nimmt ganze Ordner samt
        ''' Unterordnern auf, leicht mehrere tausend Bilder. Lud sie ueber die Grenze
        ''' (MaxResidentThumbnails) hinaus weiter, warf jedes neue Bild ein anderes, kurz vorher
        ''' geladenes wieder hinaus: ein Kreislauf aus Laden und Verwerfen ohne Ende, der die
        ''' sichtbaren Kacheln beim schnellen Rollen hinter sich warten liess und den Speicher
        ''' hochtrieb. Ist die Grenze erreicht, faellt ein noch nicht gehaltenes Element deshalb aus
        ''' der Schlange (Zustand 0); es kommt wieder dran, sobald es sichtbar wird. Ein Element,
        ''' das schon gehalten wird (Platzhalter, der sein scharfes Bild bekommt), ersetzt nur sein
        ''' eigenes Bild und bleibt. Ebenso bleibt ein als sichtbar gepinntes Element: ueber die
        ''' Hintergrund-Schlange laeuft auch der zweite Versuch nach einem Ladefehler
        ''' (RetryLocalThumbnailAfterFailure), und eine sichtbare Kachel, die hier herausfiele,
        ''' bliebe dunkel, bis wieder gerollt wird.</summary>
        Private Shared Function TakeBackgroundItemsWhileRoomLocked() As Boolean
            While _backgroundQueue.Count > 0
                Dim candidate = _backgroundQueue(_backgroundQueue.Count - 1)
                If candidate._residentLruNode IsNot Nothing OrElse candidate.IsProtectedFromEvictionLocked() OrElse
                   _residentLru.Count < _maxResidentThumbnails Then Return True
                _backgroundQueue.RemoveAt(_backgroundQueue.Count - 1)
                candidate._inBackgroundQueue = False
                If candidate._thumbState = 1 AndAlso Not candidate._inViewportQueue AndAlso Not candidate._isThumbnailLoading Then
                    candidate._thumbState = 0
                End If
            End While
            Return False
        End Function

        ' Günstiger, unsynchronisierter Best-Effort-Check (kein Lock nötig - im schlimmsten Fall
        ' wird einmal unnötig weitergearbeitet, nie fälschlich abgebrochen). Wird von
        ' ThumbnailCacheService kurz vor dem teuren Resize/Encode abgefragt, damit ein Worker eine
        ' Regenerierung für ein längst weggescrolltes Element nicht bis zum Ende durchzieht.
        Private Function IsStillWantedForThumbnail() As Boolean
            Return Not _evictThumbnailAfterLoad
        End Function

        ''' <summary>Haengt ein fertig geladenes Vorschaubild ein. Der Commit MUSS unter
        ''' _thumbnailQueueLock laufen: ClearThumbnail, EvictExcessLocked und
        ''' SetViewportThumbnailRequests mutieren dieselben Felder unter Lock, ein Schreibzugriff
        ''' des Workers daneben ueberschrieb sonst eine zwischenzeitliche Verwerfung.
        '''
        ''' Rueckgabe False = das Ergebnis ist nicht mehr gewollt (ClearThumbnail dazwischen); der
        ''' Aufrufer disposed sein Bitmap. Bei True steht in <paramref name="previous"/> das
        ''' abgeloeste Bitmap, das ERST NACH der UI-Benachrichtigung disposed werden darf - sonst
        ''' greift ein laufender Layoutdurchlauf auf ein totes Bitmap zu (siehe
        ''' DisposeEvictedThumbnails).
        '''
        ''' TouchResident laeuft bewusst im selben Lock: wurde das Element waehrend des Ladens
        ''' LRU-verdraengt, traegt es sich hier wieder ein. Ohne das haengt ein Bitmap im Feld, das
        ''' die Verdraengung nie wieder erreicht - der stetige Verbrauch beim langen Scrollen.</summary>
        Private Function CommitThumbnail(bmp As Bitmap, generation As Integer, ByRef previous As Bitmap) As Boolean
            previous = Nothing
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return False
                previous = _thumbnail
                _thumbnail = bmp
                _thumbnailTileName = Nothing
                _thumbState = 2
                If bmp IsNot Nothing Then
                    _localThumbnailLoadFailures = 0
                    TouchResident(Me)
                End If
            End SyncLock
            Return True
        End Function

        ''' <summary>Ein lokales Bild lieferte voruebergehend keine Kachel. Anders als ein
        ''' Serverbild bleibt es nicht sofort als „fertig, aber leer" stehen: der Cache kann gerade
        ''' geschrieben werden oder das Laufwerk einen einzelnen Leseversuch abweisen. Die kurze,
        ''' begrenzte Wiederholung läuft mit Hintergrundvorrang; sichtbare Kacheln stufen sich über
        ''' den normalen Viewportweg selbst wieder hoch.</summary>
        Private Sub RetryLocalThumbnailAfterFailure(generation As Integer)
            Dim attempt As Integer
            Dim token As CancellationToken
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                _localThumbnailLoadFailures += 1
                attempt = _localThumbnailLoadFailures
                If attempt >= MaxLocalThumbnailLoadAttempts Then
                    ' Absichtlich fertig: eine kaputte oder nicht unterstützte Datei darf nicht
                    ' unendlich Arbeit nachschieben. Ein explizites Neu-/Größenladen beginnt neu.
                    _thumbState = 2
                    Return
                End If
                _thumbState = 0
                token = _thumbnailCancellationToken
            End SyncLock

            Dim delayMilliseconds = 150 * attempt
            Dim ignored = Task.Run(
                Async Function()
                    Try
                        Await Task.Delay(delayMilliseconds, token).ConfigureAwait(False)
                    Catch ex As OperationCanceledException
                        Return
                    End Try
                    SyncLock _thumbnailQueueLock
                        If _thumbnailGeneration <> generation OrElse token.IsCancellationRequested OrElse _thumbState <> 0 Then Return
                    End SyncLock
                    QueueThumbnail(BackgroundThumbnailPriority)
                End Function)
        End Sub

        ''' <summary>Reiht eine Kachel, die gerade einen Platzhalter bekommen hat, fuer ihr scharfes
        ''' Bild in die Hintergrund-Schlange ein. Der Platzhalter bleibt so lange stehen. Gilt nur
        ''' fuer dieselbe Generation: wurde die Kachel inzwischen verworfen, faengt sie ohnehin neu
        ''' an.</summary>
        Private Sub QueueSharpThumbnail(generation As Integer)
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                _needsSharpThumbnail = True
                If _thumbState <> 2 Then Return
                _thumbState = 1
                If _inViewportQueue Then
                    _viewportQueue.Remove(Me)
                    _inViewportQueue = False
                End If
                If Not _inBackgroundQueue Then
                    _inBackgroundQueue = True
                    _backgroundQueue.Add(Me)
                End If
                StartThumbnailWorkersLocked()
            End SyncLock
        End Sub

        ''' <summary>Setzt den Ladezustand der Abbruch- und Fehlerwege - wie CommitThumbnail unter
        ''' Lock und mit Generationspruefung, damit ein abgebrochener Worker nicht den Zustand einer
        ''' bereits laufenden Neuanforderung zurueckdreht (das wuerde einen dritten Worker
        ''' einreihen).</summary>
        Private Sub SetThumbStateAfterLoad(state As Integer, generation As Integer)
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                _thumbState = state
            End SyncLock
        End Sub

        ''' <summary>Der Oberflaeche melden, dass diese Kachel jetzt ein Bild hat. Die Dringlichkeit
        ''' steht an EINER Stelle (<see cref="ThumbnailReadyPriority"/>) und nicht in jeder der vier
        ''' Meldungen einzeln - vorher stand hier viermal dieselbe Zeile.</summary>
        Private Async Function NotifyThumbnailReadyAsync() As Task
            ' Messpunkt: die Meldung selbst ist eine Zeile, aber sie loest das Zeichnen der Kachel
            ' aus - und das laeuft auf dem Anzeigefaden. Bei vierzig neuen Kacheln je Rollschritt
            ' summiert sich das, und genau danach wird gesucht.
            Await Dispatcher.UIThread.InvokeAsync(
                Sub()
                    If PerformanceTraceService.IsActive Then
                        PerformanceTraceService.Measure("Kachel bekommt ihr Bild",
                                                        Sub() RaisePropertyChanged(NameOf(Thumbnail)))
                    Else
                        RaisePropertyChanged(NameOf(Thumbnail))
                    End If
                End Sub, ThumbnailReadyPriority)
        End Function

        Private Async Function LoadThumbnailAsync(generation As Integer) As Task
            If Volatile.Read(_thumbState) = 2 Then Return
            Dim token = _thumbnailCancellationToken
            If token.IsCancellationRequested Then
                SetThumbStateAfterLoad(0, generation)
                Return
            End If

            ' Immich-Items umgehen den dateipfad-basierten Cache vollständig und holen ihr Thumbnail
            ' über den Immich-Netz-/Diskcache. State-, TouchResident- und UI-Benachrichtigungs-Ablauf
            ' sind identisch zum lokalen Zweig, damit LRU-Verdrängung und Dispose-Race-Schutz greifen.
            If _immichAssetId IsNot Nothing Then
                Await LoadImmichThumbnailAsync(token, generation)
                Return
            End If
            If _nextcloudFileId IsNot Nothing Then
                Await LoadNextcloudThumbnailAsync(token, generation)
                Return
            End If
            If IsOffline Then
                Await LoadOfflineThumbnailAsync(token, generation)
                Return
            End If

            Try
                Dim bmp As Bitmap = Nothing
                Dim cachedWasExact As Boolean = False
                Dim isPlaceholder As Boolean = False
                Dim tileName As String = Nothing
                Dim adopted As Boolean = False
                Dim beforeAdoption As Bitmap = Nothing
                Try
                    If token.IsCancellationRequested Then Return
                    EnsureFileInfoLoaded()
                    ' Der Vermerk "bearbeitet" mit jeder Kachel: dieselbe Begleitdatei liest der
                    ' Kachelweg ohnehin fuer die Drehung, und neu geladen wird nach jedem Speichern.
                    Dim withoutRecipe = IsTileWithoutRecipe(generation)
                    RefreshEditedState(withoutRecipe)
                    adopted = TryAdoptRetainedThumbnail(withoutRecipe, generation, token, beforeAdoption)
                    Dim isExact As Boolean = False
                    If Not adopted Then
                        bmp = ThumbnailCacheService.LoadCached(ItemPath, DateModified, FileSize, True, isExact, token, _thumbnailCacheScopeId, _thumbnailCacheScopeName, withoutRecipe)
                        tileName = ThumbnailCacheService.TakeLastTileName()
                    End If
                    cachedWasExact = isExact
                    ' Noch nichts im Speicher, und die Datei traegt ein eigenes Vorschaubild (HEIC
                    ' vom Telefon): das sofort als Platzhalter, das scharfe Bild spaeter im
                    ' Hintergrund. Ein voller Decode kostete dort 130 bis 460 ms, das Vorschaubild
                    ' einige Millisekunden - und die sichtbaren Kacheln warteten sonst alle
                    ' nacheinander am Decode-Tor. Beim zweiten Durchlauf (_needsSharpThumbnail)
                    ' geht es direkt zum scharfen Bild.
                    If bmp Is Nothing AndAlso Not adopted Then SetBuildNeed(BuildNeedYes, generation)
                    If bmp Is Nothing AndAlso Not adopted AndAlso Not _needsSharpThumbnail Then
                        bmp = ThumbnailCacheService.TryLoadEmbeddedPreview(FilePath)
                        isPlaceholder = bmp IsNot Nothing
                    End If
                    If bmp Is Nothing AndAlso Not adopted Then
                        bmp = ThumbnailCacheService.CreateOrUpdate(ItemPath, DateModified, FileSize, token, _thumbnailCacheScopeId, _thumbnailCacheScopeName, AddressOf IsStillWantedForThumbnail)
                        tileName = ThumbnailCacheService.TakeLastTileName()
                        cachedWasExact = True
                    End If
                Catch ex As OperationCanceledException
                    Throw
                Catch ex As Exception
                    DiagnosticLogService.LogException("Thumbnail.LocalLoad", ex)
                End Try

                If adopted Then
                    Await NotifyThumbnailReadyAsync()
                    beforeAdoption?.Dispose()
                    Return
                End If

                If token.IsCancellationRequested Then
                    bmp?.Dispose()
                    SetThumbStateAfterLoad(0, generation)
                    Return
                End If

                ' Vorher lief CommitThumbnail auch mit Nothing: der Zustand wurde 2 und die
                ' Galerie fragte diese leere Kachel nie wieder an, bis ein Größenwechsel zufällig
                ' alles neu aufbaute. Lokale Fehler bekommen stattdessen zwei kurze Nachversuche.
                If bmp Is Nothing Then
                    ' Leer zurueck kommt auch eine Kachel, die waehrend des Ladens das Sichtfenster
                    ' verlassen hat: der Cache bricht dann ueber IsStillWantedForThumbnail bewusst
                    ' vor dem teuren Teil ab. Das ist kein Lesefehler. Sie faellt auf "nicht
                    ' geladen" zurueck und kommt erst wieder dran, wenn sie erneut sichtbar wird;
                    ' eine Wiederholung schoebe sonst fuer jede uebersprungene Kachel einen Decode
                    ' in die Hintergrund-Schlange.
                    If Not IsStillWantedForThumbnail() Then
                        SetThumbStateAfterLoad(0, generation)
                        Return
                    End If
                    RetryLocalThumbnailAfterFailure(generation)
                    Return
                End If

                Dim abgeloest As Bitmap = Nothing
                If Not CommitThumbnail(bmp, generation, abgeloest) Then
                    bmp?.Dispose()
                    Return
                End If
                RememberTileName(bmp, tileName, generation)
                Await NotifyThumbnailReadyAsync()
                If Not Object.ReferenceEquals(abgeloest, bmp) Then abgeloest?.Dispose()

                If isPlaceholder Then
                    ' Das scharfe Bild NICHT hier, sondern ueber die Hintergrund-Schlange: dieser
                    ' Lader ist damit sofort frei fuer die naechste sichtbare Kachel.
                    QueueSharpThumbnail(generation)
                    Return
                End If
                If _needsSharpThumbnail AndAlso cachedWasExact Then
                    SyncLock _thumbnailQueueLock
                        If _thumbnailGeneration = generation Then _needsSharpThumbnail = False
                    End SyncLock
                End If

                If bmp IsNot Nothing AndAlso Not cachedWasExact Then
                    Dim replacement As Bitmap = Nothing
                    Try
                        If token.IsCancellationRequested Then Return
                        SetBuildNeed(BuildNeedYes, generation)
                        replacement = ThumbnailCacheService.CreateOrUpdate(ItemPath, DateModified, FileSize, token, _thumbnailCacheScopeId, _thumbnailCacheScopeName, AddressOf IsStillWantedForThumbnail)
                        tileName = ThumbnailCacheService.TakeLastTileName()
                    Catch ex As OperationCanceledException
                        Throw
                    Catch
                    End Try

                    Dim ersetzt As Bitmap = Nothing
                    If replacement IsNot Nothing AndAlso Not token.IsCancellationRequested AndAlso
                       CommitThumbnail(replacement, generation, ersetzt) Then
                        RememberTileName(replacement, tileName, generation)
                        Await NotifyThumbnailReadyAsync()
                        If Not Object.ReferenceEquals(ersetzt, replacement) Then ersetzt?.Dispose()
                    Else
                        replacement?.Dispose()
                    End If
                End If
            Catch ex As OperationCanceledException
                SetThumbStateAfterLoad(0, generation)
            Catch
                SetThumbStateAfterLoad(2, generation)
            End Try
        End Function

        ''' <summary>Lädt das Thumbnail eines Immich-Assets. Netz-/Diskcache und Dekodierung erledigt
        ''' der ImmichService; hier läuft nur der zu <see cref="LoadThumbnailAsync"/> identische State-/
        ''' Benachrichtigungs-Ablauf, damit das Ergebnis genauso resident/verdrängbar ist wie ein
        ''' lokales Thumbnail. Ein Nothing-Ergebnis (Server nicht erreichbar) zählt bewusst als
        ''' "fertig" (State 2), um Wiederhol-Stürme gegen einen ausgefallenen Server zu vermeiden.</summary>
        Private Async Function LoadImmichThumbnailAsync(token As CancellationToken, generation As Integer) As Task
            Try
                ' MIT der Fassung des Assets: ohne sie behielt eine anderswo bearbeitete Aufnahme
                ' ihre alte Kachel, weil die abgelegte Datei denselben Namen trug.
                Dim bmp = Await ImmichService.LoadThumbnailBitmapAsync(_immichAssetId, ImmichService.ThumbnailSize,
                                                                       token, _immichUpdatedAt)
                If token.IsCancellationRequested Then
                    bmp?.Dispose()
                    SetThumbStateAfterLoad(0, generation)
                    Return
                End If
                Dim abgeloest As Bitmap = Nothing
                If Not CommitThumbnail(bmp, generation, abgeloest) Then
                    bmp?.Dispose()
                    Return
                End If
                Await NotifyThumbnailReadyAsync()
                If Not Object.ReferenceEquals(abgeloest, bmp) Then abgeloest?.Dispose()
            Catch ex As OperationCanceledException
                SetThumbStateAfterLoad(0, generation)
            Catch
                SetThumbStateAfterLoad(2, generation)
            End Try
            ' An den (viewport-priorisierten) Thumbnail-Ladeweg gekoppelt: sichtbare Bilder bekommen ihre
            ' Detaildaten (Dateigröße/Rating/Kamera/Tags) zuerst, statt eager 25.000 Assets auf einmal.
            RequestImmichDetailOnce()
        End Function

        ''' <summary>Die Kachel eines Elements auf einem nicht erreichbaren Laufwerk: NUR aus dem
        ''' Zwischenspeicher (ThumbnailCacheService.LoadCachedOffline), ohne Dateidaten, ohne
        ''' Beistelldatei und ohne Decode. Fehlt sie dort, bleibt die Kachel leer und gilt trotzdem
        ''' als fertig (Zustand 2): ohne Laufwerk kaeme auch ein zweiter Versuch zu nichts, und die
        ''' Nachversuche des lokalen Zweigs liefen ins Leere.</summary>
        Private Async Function LoadOfflineThumbnailAsync(token As CancellationToken, generation As Integer) As Task
            Try
                Dim scopeId = _thumbnailCacheScopeId
                Dim bmp = Await Task.Run(Function() ThumbnailCacheService.LoadCachedOffline(FilePath, token, scopeId), token)
                If token.IsCancellationRequested Then
                    bmp?.Dispose()
                    SetThumbStateAfterLoad(0, generation)
                    Return
                End If
                Dim replaced As Bitmap = Nothing
                If Not CommitThumbnail(bmp, generation, replaced) Then
                    bmp?.Dispose()
                    Return
                End If
                Await NotifyThumbnailReadyAsync()
                If Not Object.ReferenceEquals(replaced, bmp) Then replaced?.Dispose()
            Catch ex As OperationCanceledException
                SetThumbStateAfterLoad(0, generation)
            Catch
                SetThumbStateAfterLoad(2, generation)
            End Try
        End Function

        ''' <summary>Laedt das Vorschaubild einer Nextcloud-Aufnahme. Derselbe Zustands- und
        ''' Benachrichtigungsablauf wie beim lokalen und beim Immich-Zweig, damit das Ergebnis
        ''' genauso verdraengbar ist. Kein Bild zaehlt bewusst als "fertig" (Zustand 2), sonst
        ''' liefe gegen einen ausgefallenen Server ein Wiederholsturm.</summary>
        Private Async Function LoadNextcloudThumbnailAsync(token As CancellationToken, generation As Integer) As Task
            Try
                ' Im Papierkorb hat Memories kein Vorschaubild mehr; die Papierkorb-App des Kerns
                ' schon. Ohne diesen Zweig waere die Papierkorbansicht eine Wand grauer Kacheln.
                Dim bmp = If(IsTrashed,
                             Await NextcloudService.LoadTrashThumbnailBitmapAsync(_nextcloudFileId, NextcloudService.ThumbnailSize, token),
                             Await NextcloudService.LoadThumbnailBitmapAsync(_nextcloudFileId, NextcloudService.ThumbnailSize, token, _nextcloudETag))
                If token.IsCancellationRequested Then
                    bmp?.Dispose()
                    SetThumbStateAfterLoad(0, generation)
                    Return
                End If
                Dim abgeloest As Bitmap = Nothing
                If Not CommitThumbnail(bmp, generation, abgeloest) Then
                    bmp?.Dispose()
                    Return
                End If
                Await NotifyThumbnailReadyAsync()
                If Not Object.ReferenceEquals(abgeloest, bmp) Then abgeloest?.Dispose()
            Catch ex As OperationCanceledException
                SetThumbStateAfterLoad(0, generation)
            Catch
                SetThumbStateAfterLoad(2, generation)
            End Try
            ' Wie beim Immich-Zweig an den sichtbaren Bereich gekoppelt: erst die Kacheln, die man
            ' sieht, holen ihre Groesse und Stichwoerter nach.
            RequestNextcloudDetailOnce()
        End Function

        ''' <summary>Holt einmalig die Einzelheiten der Nextcloud-Aufnahme nach. Je Element nur
        ''' einmal (dasselbe Tor wie beim Immich-Weg) und in einem eigenen Task, damit der
        ''' Thumbnail-Arbeiter frei bleibt.</summary>
        Private Sub RequestNextcloudDetailOnce()
            If _nextcloudFileId Is Nothing Then Return
            ' Zu einem geloeschten Foto gibt es keine Einzelheiten mehr - jede Anfrage waere ein 404
            ' je Kachel. Was der Papierkorb weiss, steht bereits am Element.
            If IsTrashed Then Return
            If Interlocked.CompareExchange(_nextcloudDetailState, 1, 0) <> 0 Then Return
            Dim token = _thumbnailCancellationToken
            Dim fileId = _nextcloudFileId
            ' MIT dem Etag: er entscheidet, ob der gespeicherte Stand noch gilt. Es ist derselbe
            ' Wert, der schon den Namen der abgelegten Kachel bestimmt.
            Dim etag = _nextcloudETag
            Dim ignored = Task.Run(Async Function()
                                       Try
                                           If token.IsCancellationRequested Then Return
                                           Dim detail = Await NextcloudService.GetInfoCachedAsync(fileId, etag, token).ConfigureAwait(False)
                                           If detail Is Nothing OrElse token.IsCancellationRequested Then Return
                                           Await Dispatcher.UIThread.InvokeAsync(Sub() ApplyNextcloudMetadata(detail))
                                       Catch
                                       End Try
                                   End Function)
        End Sub

        ''' <summary>Übernimmt die Einzelheiten einer Nextcloud-Aufnahme.
        '''
        ''' Kamera, ISO und Blende stehen hier BEWUSST NICHT: der EXIF-Index des Servers ist je nach
        ''' Einrichtung fast leer, und die Aufnahmedaten liest das Infopanel ohnehin aus der geholten
        ''' Originaldatei. Was hier ankommt, ist das, was der Server sicher weiss.</summary>
        Public Sub ApplyNextcloudMetadata(photo As NextcloudService.NextcloudPhoto)
            If Not IsNextcloudAsset OrElse photo Is Nothing Then Return
            If photo.Size > 0 Then
                FileSize = photo.Size
                RaisePropertyChanged(NameOf(FileSizeText))
            End If
            If Not String.IsNullOrEmpty(photo.FileName) Then _nextcloudPath = photo.FileName
            _nextcloudPermissions = If(photo.Permissions, "")
            SetServerCoordinates(photo.Latitude, photo.Longitude)
            Dim stichworte = photo.Tags
            If stichworte.Count > 0 Then Me.Tags = stichworte
            ' HasValue, kein Vergleich mit DateTime.MinValue: der ergibt bei einem fehlenden Datum
            ' Nothing und gilt als falsch, ein Suchtreffer bliebe also gerade dann ohne Datum.
            If Not ExifDateTaken.HasValue Then ExifDateTaken = photo.TakenTime
        End Sub

        ''' <summary>Holt einmalig die Detail-Metadaten des Immich-Assets nach (GET /api/assets/{id}) und
        ''' überträgt sie auf das Item. Nicht blockierend (eigener Task, damit der Thumbnail-Worker frei
        ''' bleibt) und je Item nur einmal (CompareExchange-Gate).</summary>
        Private Sub RequestImmichDetailOnce()
            If _immichAssetId Is Nothing Then Return
            If Interlocked.CompareExchange(_immichDetailState, 1, 0) <> 0 Then Return
            Dim token = _thumbnailCancellationToken
            Dim assetId = _immichAssetId
            Dim updatedAt = _immichUpdatedAt
            Dim ignored = Task.Run(Async Function()
                                       Try
                                           If token.IsCancellationRequested Then Return
                                           Dim detail = Await ImmichService.GetAssetDetailCachedAsync(assetId, updatedAt, token).ConfigureAwait(False)
                                           If detail Is Nothing OrElse token.IsCancellationRequested Then Return
                                           Await Dispatcher.UIThread.InvokeAsync(
                                               Sub() ApplyImmichMetadata(detail))
                                       Catch
                                       End Try
                                   End Function)
        End Sub

        ''' Ein Item, das während des Ladens den Sichtbereich verlassen hat (_evictThumbnailAfterLoad),
        ''' wird nach Abschluss nicht mehr verworfen, sondern - wie jedes andere fertig geladene
        ''' Thumbnail - einfach resident (siehe TouchResident/MaxResidentThumbnails). Die UI wurde
        ''' bereits beim Setzen von _thumbState=2 in LoadThumbnailAsync benachrichtigt, ein erneutes
        ''' RaisePropertyChanged ist hier daher nicht mehr nötig.
        Private Sub ApplyDeferredEviction()
            Dim becameResident As Boolean = False
            SyncLock _thumbnailQueueLock
                If _evictThumbnailAfterLoad AndAlso _thumbState = 2 Then becameResident = True
                _evictThumbnailAfterLoad = False
            End SyncLock
            If becameResident Then TouchResident(Me)
        End Sub

        ''' Storniert bei Verlassen des Sichtfensters nur noch angeforderte, aber noch nicht fertig
        ''' geladene Elemente - ein bereits geladenes Thumbnail (_thumbState=2) bleibt resident und
        ''' wird ausschließlich über den globalen LRU-Cache (TouchResident/MaxResidentThumbnails)
        ''' verdrängt, damit erneutes Scrollen zu bereits gesehenen Bildern keinen Re-Decode mehr
        ''' auslöst. Safe to call concurrently — does not touch viewport-queue items.
        Public Sub EvictThumbnail()
            SyncLock _thumbnailQueueLock
                ' Eine aufgebaute Kachel bleibt angefragt, auch wenn der gerechnete Bereich sie
                ' verlassen hat: der Repeater zeigt sie, also wird ihr Bild gebraucht.
                If _realizedTileCount > 0 Then Return
                If _thumbState = 1 AndAlso _inBackgroundQueue Then
                    _backgroundQueue.Remove(Me)
                    _inBackgroundQueue = False
                    _thumbState = 0
                ElseIf _thumbState = 1 AndAlso _inViewportQueue Then
                    _viewportQueue.Remove(Me)
                    _inViewportQueue = False
                    _thumbState = 0
                ElseIf _thumbState = 1 AndAlso _isThumbnailLoading Then
                    _evictThumbnailAfterLoad = True
                End If
            End SyncLock
        End Sub

        ''' <summary>Verwirft das Vorschaubild und fordert SOFORT ein neues an - fuer Aenderungen,
        ''' die das angezeigte Bild betreffen, ohne dass die Kachel neu aufgebaut wird (Drehung
        ''' einer RAW/PSD ueber den .fpxmp-Sidecar).
        '''
        ''' Warum nicht EvictThumbnail: das storniert nur ANGEFORDERTE, noch nicht fertige Ladungen
        ''' (_thumbState = 1) und ist bei einem bereits geladenen Bild (_thumbState = 2 - der
        ''' Normalfall fuer das Bild, das man gerade ansieht) ein No-Op. Genau daran blieb die
        ''' gedrehte RAW in Filmstreifen und Galerie ungedreht stehen.
        ''' Und ClearThumbnail allein reicht auch nicht: es leert nur, niemand laedt danach nach -
        ''' die Kachel bliebe leer, bis sie zufaellig erneut ins Sichtfenster geriete.</summary>
        Public Sub ReloadThumbnail()
            If IsFolder Then Return
            ClearThumbnail()
            QueueThumbnail(ViewportThumbnailPriority)
        End Sub

        ''' <summary>ReloadThumbnail fuer alle Eintraege einer Liste, die auf denselben Pfad zeigen.
        ''' Nimmt Nothing als Liste an (eine Ansicht, die es gerade nicht gibt).</summary>
        Public Shared Sub ReloadThumbnailsFor(items As IEnumerable(Of ImageItem), path As String)
            If String.IsNullOrWhiteSpace(path) Then Return
            ForgetRetainedThumbnails(path)
            If items Is Nothing Then Return
            For Each item In items.ToList()
                If item IsNot Nothing AndAlso PathIdentity.AreSame(item.FilePath, path) Then item.ReloadThumbnail()
            Next
        End Sub

        ''' <summary>Wirft alle gehaltenen Vorschaubilder weg, wenn sich ihre Breite im Zwischenspeicher
        ''' geaendert hat. Die gerade sichtbaren laden sofort neu, die uebrigen erst, wenn sie wieder ins
        ''' Bild kommen. Ohne das blieben bis zu MaxResidentThumbnails alte Kacheln stehen, denn die
        ''' Verdraengung behaelt fertige Kacheln ausdruecklich.</summary>
        Public Shared Sub ReloadAllResidentThumbnails()
            ForgetAllRetainedThumbnails()
            Dim visible As New List(Of ImageItem)()
            Dim released As New List(Of KeyValuePair(Of ImageItem, Bitmap))()
            SyncLock _thumbnailQueueLock
                Dim node = _residentLru.First
                While node IsNot Nothing
                    Dim nextNode = node.Next
                    Dim candidate = node.Value
                    If candidate.IsProtectedFromEvictionLocked() Then
                        visible.Add(candidate)
                    Else
                        _residentLru.Remove(node)
                        candidate._residentLruNode = Nothing
                        candidate._thumbState = 0
                        released.Add(New KeyValuePair(Of ImageItem, Bitmap)(candidate, candidate._thumbnail))
                        candidate._thumbnail = Nothing
                    End If
                    node = nextNode
                End While
            End SyncLock
            DisposeEvictedThumbnails(released)
            For Each item In visible
                item.ReloadThumbnail()
            Next
        End Sub

        ''' <summary>Verwirft das Vorschaubild, weil es nicht mehr stimmt, auch ein aus einem frueheren
        ''' Besuch des Ordners behaltenes. Wer nur den Speicher hergeben will, nimmt
        ''' <see cref="ReleaseThumbnail"/>.</summary>
        Public Sub ClearThumbnail()
            Dim key = ItemPath
            If Not String.IsNullOrEmpty(key) Then
                Dim dropped As New List(Of Bitmap)()
                SyncLock _thumbnailQueueLock
                    _retained.Remove(key, dropped)
                End SyncLock
                DisposeRetainedThumbnails(dropped)
            End If
            ReleaseThumbnail()
        End Sub

        ''' <summary>Loest das Vorschaubild vom Element und meldet laufende Anforderungen ab. Der
        ''' Besitz am Bitmap geht an den Aufrufer. Unter _thumbnailQueueLock.</summary>
        Private Function DetachThumbnailLocked() As Bitmap
            Dim bmp = _thumbnail
            _thumbnail = Nothing
            _thumbnailTileName = Nothing
            _buildNeed = BuildNeedUnknown
            ' Ausdruecklich verworfen heisst: das Bild hat sich geaendert (gedreht, beschnitten).
            ' Das alte Verhaeltnis gilt dann nicht mehr.
            _thumbnailAspectRatio = 0
            If _inViewportQueue Then _viewportQueue.Remove(Me)
            If _inBackgroundQueue Then _backgroundQueue.Remove(Me)
            _inViewportQueue = False
            _inBackgroundQueue = False
            _isThumbnailLoading = False
            _evictThumbnailAfterLoad = False
            _isPinnedVisible = False
            _needsSharpThumbnail = False
            _thumbState = 0
            _localThumbnailLoadFailures = 0
            ' Meldet einen etwa noch laufenden Ladevorgang ab: dessen Commit prallt danach ab
            ' und disposed sein Bitmap selbst. _isThumbnailLoading = False allein reicht nicht -
            ' es beendet den Worker nicht, es macht das Element nur wieder anforderbar.
            _thumbnailGeneration += 1
            If _residentLruNode IsNot Nothing Then
                _residentLru.Remove(_residentLruNode)
                _residentLruNode = Nothing
            End If
            Return bmp
        End Function

        ''' <summary>Gibt das Vorschaubild frei, weil das Element nicht mehr gezeigt wird.</summary>
        Public Sub ReleaseThumbnail()
            Dim bmp As Bitmap = Nothing
            Dim folderBmp As Bitmap = Nothing
            SyncLock _thumbnailQueueLock
                bmp = DetachThumbnailLocked()
                folderBmp = _folderThumbnail
                _folderThumbnail = Nothing
            End SyncLock
            ' Siehe TouchResident: Dispose erst nach der UI-Benachrichtigung, damit ein noch an
            ' dieses Bitmap gebundenes Image.Source nicht während eines Layoutdurchlaufs auf ein
            ' bereits disposed Bitmap zugreift.
            If bmp IsNot Nothing OrElse folderBmp IsNot Nothing Then
                Dispatcher.UIThread.Post(Sub()
                                             If bmp IsNot Nothing Then
                                                 RaisePropertyChanged(NameOf(Thumbnail))
                                                 bmp.Dispose()
                                             End If
                                             If folderBmp IsNot Nothing Then
                                                 RaisePropertyChanged(NameOf(FolderThumbnail))
                                                 RaisePropertyChanged(NameOf(HasFolderThumbnail))
                                                 RaisePropertyChanged(NameOf(ShowFolderIcon))
                                                 folderBmp.Dispose()
                                             End If
                                         End Sub, ThumbnailReadyPriority)
            End If
        End Sub
    End Class

End Namespace
