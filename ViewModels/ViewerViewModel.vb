Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports System.Timers
Imports System.Windows.Input
Imports ReactiveUI
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Controls
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    Public Class ViewerViewModel
        Inherits ViewModelBase

        ''' Weniger Schalter als im Editor - „Diashow starten" und „Anpassen" oben,
        ''' „Einpassen" in der Fußzeile.
        Protected Overrides ReadOnly Property ToolbarLabelWidthThreshold As Double
            Get
                Return 1150
            End Get
        End Property

        ' Bewusst die schmale Sicht (siehe IViewerHost) und nicht das MainWindowViewModel: nur so
        ' laesst sich der Betrachter ohne den Anwendungsrumpf bauen und der Bildvergleich messen.
        Private ReadOnly _mainVm As IViewerHost
        Private _currentImagePath As String = ""
        Private _bitmapLoadToken As Integer = 0
        Private _isBitmapLoading As Boolean = False
        ' Immich-Sitzung: _folderPaths enthält dann die Immich-Pseudo-Pfade (immich://{assetId}/{name})
        ' für Filmstreifen/Zähler, während _currentImagePath weiterhin der reale (heruntergeladene)
        ' Temp-Pfad des aktuell angezeigten Bildes ist - so bleibt der ganze Datei-/Anzeigecode gleich.
        Private _isImmichSession As Boolean = False
        Private _currentImmichAssetId As String = Nothing

        ''' <summary>True, solange der Viewer eine Immich-Album-Sitzung zeigt (Filmstreifen = Album).
        ''' Der Editor braucht das, um beim Zurückschalten die noch lebende Sitzung nicht durch eine
        ''' Ein-Bild-Sitzung des lokalen Temp-Pfads zu ersetzen.</summary>
        Public ReadOnly Property IsImmichSession As Boolean
            Get
                Return _isImmichSession
            End Get
        End Property
        Private _immichSourceAlbumId As String = Nothing
        Private _immichNavToken As Integer = 0
        ' Metadaten (Favorit/Rating/Stichwörter) je Album-Position - aus den Galerie-Items durchgereicht,
        ' da die reinen Pseudo-Pfade sie nicht tragen.
        Private _immichSessionItems As New List(Of ImageItem)()

        ''' <summary>Das Element der Serversitzung, zu dem die Datei in _currentImagePath gehoert.
        ''' Beim Blaettern wechseln Stelle, Name und Kennung sofort, die Datei erst nach dem
        ''' Herunterladen, und nach einem gescheiterten Download gar nicht.</summary>
        Private _shownServerItem As ImageItem

        ''' <summary>Gehoert die gezeigte Datei zum aktuellen Element? Ausserhalb einer Serversitzung
        ''' immer. In einer Serversitzung falsch, solange noch geladen wird und nach einem
        ''' gescheiterten Download: das vorige Bild steht dann weiter da, und eine Handlung braechte
        ''' dessen Datei mit dem Serverbild der neuen Stelle zusammen (der Editor ersetzte B durch A,
        ''' ENTF loeschte B, waehrend A zu sehen ist).</summary>
        Friend ReadOnly Property ShownFileBelongsToCurrentItem As Boolean
            Get
                If Not _isImmichSession Then Return True
                If _shownServerItem Is Nothing OrElse _currentIndex < 0 OrElse _currentIndex >= _immichSessionItems.Count Then Return False
                Return Object.ReferenceEquals(_shownServerItem, _immichSessionItems(_currentIndex))
            End Get
        End Property

        ''' <summary>Zieht die Knoepfe nach, die an <see cref="ShownFileBelongsToCurrentItem"/> haengen.</summary>
        Private Sub RaiseShownFileState()
            Me.RaisePropertyChanged(NameOf(CanEdit))
            RaiseBatchButtons()
            Me.RaisePropertyChanged(NameOf(CanDeleteCurrent))
        End Sub
        Private _currentImage As Bitmap
        Private _zoomLevel As Double = 1.0
        Private _zoomText As String = "100%"
        Private _currentIndex As Integer = -1
        Private _statusInfo As String = ""
        Private _mousePositionText As String = ""
        Private _imageWidth As Integer
        Private _imageHeight As Integer
        Private _currentFileName As String = ""
        Private _rotationAngle As Double = 0
        Private _hasPendingRotationSave As Boolean = False
        Private _suppressRotationDirty As Boolean = False
        Private _scaleX As Double = 1.0
        Private _isSlideshowPlaying As Boolean = False
        Private _slideshowTimer As Timer
        Private _slideshowIntervalMs As Double = 3000
        ''' <summary>Zählt jeden Neustart der Pause. Ein Tick des Zeitgebers merkt sich den Stand auf
        ''' seinem eigenen Faden; kommt er auf dem UI-Faden an, nachdem inzwischen ein Bildwechsel die
        ''' Pause neu gestartet hat, ist er veraltet und blättert nicht.</summary>
        Private _slideshowCountdown As Integer
        ''' <summary>Seit dem Start der Diashow bis zum Verlassen des Vollbilds. Anhalten beendet sie
        ''' nicht, siehe IsSlideshowPaused.</summary>
        Private _slideshowSession As Boolean
        ''' <summary>Noch nicht gezeigte Bilder der Diashow in zufälliger Reihenfolge. Gemerkt werden
        ''' Pfade statt Stellen, weil sich die Ordnerliste während der Diashow ändern kann.</summary>
        Private ReadOnly _slideshowShuffleQueue As New Queue(Of String)()
        Private _folderPaths As New List(Of String)()

        ' Welche Variante des gezeigten Bildes zu sehen ist. Die Liste oben und _currentImagePath
        ' fuehren DATEIEN; die Kennung einer zusaetzlichen Variante steht daneben und gilt nur,
        ' solange die Datei dieselbe ist. Jeder Wechsel zu einer anderen Datei zeigt deshalb von
        ' selbst wieder die Standardvariante, ohne dass jede Stelle, die den Pfad setzt, daran
        ' denken muss.
        Private _variantOfPath As String = ""
        Private _variantId As String = ""

        ''' <summary>Die Kennung der zusaetzlichen Variante, die gerade gezeigt wird; leer fuer die
        ''' Standardvariante.</summary>
        Private ReadOnly Property CurrentVariantId As String
            Get
                If _variantId.Length = 0 OrElse Not String.Equals(_variantOfPath, _currentImagePath, PathIdentity.Comparison) Then Return ""
                Return _variantId
            End Get
        End Property

        ''' <summary>Das gezeigte Bild samt Variante: der Pfad, bei einer zusaetzlichen Variante ihr
        ''' Schluessel (Services.VariantKey). Was Rezept oder Katalogdaten des gezeigten Bildes
        ''' meint, nimmt diesen Wert; was die Datei anfasst, <see cref="CurrentImagePath"/>.</summary>
        Public ReadOnly Property CurrentItemPath As String
            Get
                Return VariantKey.Make(_currentImagePath, CurrentVariantId)
            End Get
        End Property

        ' EINTRAEGE. Die Liste des Betrachters (_folderPaths), das angeheftete Bild und die beiden
        ' Flaechen des Vergleichs fuehren EINTRAEGE: den Pfad einer Datei oder den Schluessel einer
        ' zusaetzlichen Variante (Services.VariantKey). So ist jede Variante im Filmstreifen, beim
        ' Blaettern, im Vollbild und im Vergleich ein eigenes Bild. Ein Eintrag ist kein Pfad auf
        ' der Platte: wer die Datei anfasst, nimmt VariantKey.FileOf; Katalog und Begleitdatei
        ' verstehen den Eintrag selbst. _currentImagePath bleibt die DATEI des gezeigten Eintrags.

        ''' <summary>Gibt es, was dieser Eintrag meint: die Datei, bei einer zusaetzlichen Variante
        ''' auch diese? Fuer einen gewoehnlichen Pfad dasselbe wie File.Exists.</summary>
        Private Shared Function EntryExists(entry As String) As Boolean
            Return RawSidecarService.VariantExists(entry)
        End Function

        ''' <summary>Der Name eines Eintrags, wie er angezeigt wird: der der Datei, dahinter in
        ''' Klammern die Variante, sobald die Datei mehr als eine hat.</summary>
        Private Shared Function EntryName(entry As String) As String
            If String.IsNullOrEmpty(entry) Then Return ""
            Return ImageItem.VariantFileName(IO.Path.GetFileName(VariantKey.FileOf(entry)), GalleryViewModel.VariantTitle(entry))
        End Function

        ''' <summary>Macht einen Eintrag zum gezeigten Bild: die Datei als aktueller Pfad, die
        ''' Variante daneben. Die EINE Stelle dafuer, damit Pfad und Variante nie auseinanderlaufen.</summary>
        Private Sub SetCurrentEntry(entry As String)
            Dim variantId As String = Nothing
            Dim file = VariantKey.Split(entry, variantId)
            _currentImagePath = file
            _variantOfPath = file
            _variantId = If(variantId, "")
            CurrentImagePath = file
            CurrentFileName = IO.Path.GetFileName(If(file, ""))
        End Sub

        ''' <summary>Loescht, was ein Eintrag meint. Eine Datei ohne zusaetzliche Variante geht den
        ''' gewoehnlichen Weg (Papierkorb, Rueckfrage), bei einem zugeklappten RAW+JPEG-Paar samt der
        ''' verborgenen Datei wie in der Galerie; die Rueckfrage nennt dann beide. Sonst wird die VARIANTE geloescht, mit dem
        ''' Ablauf der Galerie: die Datei bleibt, und war es die Standardvariante, rueckt die erste
        ''' zusaetzliche auf. <paramref name="afterDelete"/> kommt in jedem Fall, auch nach einem
        ''' Abbruch; ob der Eintrag noch da ist, sagt danach <see cref="EntryExists"/>.</summary>
        Private Sub DeleteEntry(entry As String, afterDelete As Action)
            Dim file = VariantKey.FileOf(entry)
            If Not VariantKey.IsVariant(entry) AndAlso RawSidecarService.ReadVariants(file).Count = 0 Then
                Dim paths = New List(Of String) From {file}
                paths.AddRange(GalleryViewModel.HiddenPairImages(CollapsedPairTile(file)).Select(Function(i) i.FilePath))
                _mainVm.RequestDeletePaths(paths, afterDelete, listFileNames:=paths.Count > 1)
                Return
            End If
            Dim ignored = DeleteVariantEntryAsync(entry, afterDelete)
        End Sub

        Private Async Function DeleteVariantEntryAsync(entry As String, afterDelete As Action) As Task
            Try
                Dim gallery = _mainVm?.Gallery
                If gallery Is Nothing Then Return
                Dim refused As String = Nothing
                Dim before = RawSidecarService.ReadVariants(VariantKey.FileOf(entry)).Select(Function(v) v.Id).ToList()
                Dim affected = Await gallery.ChangeVariantForImageItemAsync(New ImageItem(entry), GalleryViewModel.VariantAction.Delete,
                                                                           Sub(text) refused = text)
                If refused IsNot Nothing Then Await _mainVm.ShowMessageAsync(LocalizationService.T("Varianten"), refused)
                If affected Is Nothing Then Return
                ' Eintraege, die es nicht mehr gibt, fallen aus der Liste: der geloeschte, oder
                ' nach dem Loeschen der Standardvariante der der aufgerueckten.
                Dim standardDeleted = Not VariantKey.IsVariant(entry)
                If standardDeleted Then
                    Dim stillThere = RawSidecarService.ReadVariants(VariantKey.FileOf(entry)).Select(Function(v) v.Id).ToList()
                    Dim promotedId = before.FirstOrDefault(Function(id) Not stillThere.Contains(id))
                    If promotedId IsNot Nothing Then AfterStandardVariantDeleted(entry, VariantKey.Make(entry, promotedId))
                    Return
                End If
                afterDelete?.Invoke()
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.Variants", ex)
            End Try
        End Function

        ''' <summary>Die Standardvariante einer Datei wurde geloescht und eine zusaetzliche ist
        ''' aufgerueckt: ihr bisheriger Eintrag faellt weg, und was den Eintrag der Datei zeigt,
        ''' laedt neu, denn dort steht jetzt ein anderes Bild.</summary>
        Private Sub AfterStandardVariantDeleted(fileEntry As String, promotedEntry As String)
            Dim sameAs = Function(a As String, b As String) String.Equals(a, b, PathIdentity.Comparison)
            Dim shownWasPromoted = sameAs(CurrentItemPath, promotedEntry)
            _folderPaths.RemoveAll(Function(p) sameAs(p, promotedEntry))
            If _isCompareMode Then
                _compareSet.RemoveAll(Function(p) sameAs(p, promotedEntry))
                Dim shownTwice = False
                For Each pane In VisibleComparePanes()
                    If Not sameAs(pane.Path, promotedEntry) Then Continue For
                    ' Standard und die aufgerueckte standen nebeneinander: jetzt ist es dasselbe Bild.
                    If VisibleComparePanes().Any(Function(other) other IsNot pane AndAlso sameAs(other.Path, fileEntry)) Then shownTwice = True
                    SetPaneEntry(pane, fileEntry)
                Next
                If sameAs(_pinnedPath, promotedEntry) Then _pinnedPath = fileEntry
                If shownTwice Then
                    ExitCompare(zurueckZumFokus:=False)
                    OpenImage(fileEntry, _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
                    Return
                End If
                LoadFilmstrip(reuseItems:=True)
                SetPinnedPath(_pinnedPath)
                ImageItem.ReloadThumbnailsFor(FilmstripItems, fileEntry)
                ' Der Eintrag der Datei zeigt jetzt ein anderes Bild: was dort steht, laedt neu.
                For Each pane In VisibleComparePanes()
                    If sameAs(pane.Path, fileEntry) Then pane.SetLoadedImage(Nothing, "", False)
                Next
                LoadCompareMarkers()
                LoadCompareImages()
                ShowDataOfFocusedPane()
                For Each n In {NameOf(PinnedFileName), NameOf(PositionText)}
                    Me.RaisePropertyChanged(n)
                Next
                Return
            End If
            If shownWasPromoted OrElse sameAs(CurrentItemPath, fileEntry) Then
                _variantId = "?"   ' erzwingt das Neuladen in OpenImage: dieselbe Datei, anderes Bild
                OpenImage(fileEntry, _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
            Else
                LoadFilmstrip(reuseItems:=True)
            End If
        End Sub

        ''' <summary>Der Katalog- und Rezeptschluessel zu einem Pfad: fuer das gezeigte Bild der
        ''' seiner Variante, fuer jedes andere der Pfad selbst.</summary>
        Private Function ItemPathFor(path As String) As String
            If CurrentVariantId.Length > 0 AndAlso String.Equals(path, _currentImagePath, PathIdentity.Comparison) Then Return CurrentItemPath
            Return path
        End Function

        ''' <summary>Die Katalogzeilen, an die eine Angabe zum gezeigten Bild geht: bei einer
        ''' zusaetzlichen Variante nur ihre eigene, sonst die Datei samt dem Partner ihres Stapels.</summary>
        Private Function CatalogTargets() As List(Of String)
            If CurrentVariantId.Length > 0 Then Return New List(Of String) From {CurrentItemPath}
            Return WithGalleryPartners(_currentImagePath)
        End Function
        ''' <summary>Bindet einen NACHGEREICHTEN Ordnerkontext an das Bild, für das er gesucht wurde.
        ''' Der Zähler steigt bei jedem Öffnen; trifft ein Suchergebnis mit altem Stand ein, wird es
        ''' verworfen, statt die inzwischen gültige Liste zu überschreiben.</summary>
        Private _folderContextToken As Integer = 0
        ' Cache-Scope für die Filmstreifen-Thumbnails (bei Suchlisten die Suchlisten-Scope, sonst Nothing),
        ' damit nicht je Ursprungsordner der Treffer ein eigener Cache-Ordner entsteht.
        Private _thumbCacheScopeId As String = Nothing
        Private _thumbCacheScopeName As String = Nothing
        Private ReadOnly _navDebouncer As FilmstripNavigationDebouncer
        Private _isFitToWindow As Boolean = True
        Private _activeZoomPreset As ZoomPresetMode = ZoomPresetMode.Fit
        Private _imageViewportWidth As Double
        Private _imageViewportHeight As Double

        Private _mediaPlayer As MpvPlayer
        Private _isVideoPlaying As Boolean = False
        Private _videoPositionSeconds As Double = 0
        Private _videoDurationSeconds As Double = 0
        Private _isVideoMuted As Boolean = False
        ' Gezogen wird an der Suchleiste: solange darf die laufende Wiedergabe die Stelle nicht
        ' ueberschreiben, sonst wandert der Griff unter dem Zeiger weg. Gesetzt von der Ansicht
        ' (BeginVideoScrub, EndVideoScrub), gelesen auf dem Anzeigefaden.
        Private _isVideoScrubbing As Boolean = False
        Private _ignoreVideoTimeUpdatesUntilUtc As DateTime = DateTime.MinValue
        ' Wann der Spieler zuletzt einen Film geladen hat, fuer ein Ende, das noch vom vorigen stammt.
        Private _videoLoadedAtUtc As DateTime = DateTime.MinValue
        Private _videoPlaybackRuntimeFailed As Boolean = False
        Private _slideshowVideoEndSequence As Integer = 0

        Public Property FilmstripItems As BulkObservableCollection(Of ImageItem)

        ''' <summary>Die Info-Leiste. Sie ist EIN Steuerelement fuer Galerie, Betrachter und Editor,
        ''' und ihr Zustand liegt seit dem 2026-08-06 auch nur noch an EINER Stelle: Reiter,
        ''' Farbetikett, Bewertung, Herz, Stichwoerter, Personen und Ort trug vorher jede der drei
        ''' Ansichten selbst, wortgleich und je rund 250 Zeilen.
        '''
        ''' Was der Betrachter behaelt, ist sein LADEWEG (siehe LoadInfoPanelData): dreistufig,
        ''' mit Immich-Download und Ruecklauf in den Katalog. Deshalb steht das Panel hier auf
        ''' <see cref="InfoPanelViewModel.OwnerLoadsDetails"/>.</summary>
        Public ReadOnly Property InfoPanel As New InfoPanelViewModel()

        Public ReadOnly Property IsInfoSidebarVisible As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso _mainVm.Settings.ViewerInfoSidebarExpanded
            End Get
        End Property

        ''' <summary>Das Infopanel im Vollbild: ein eigener Schalter (Einstellung
        ''' FullscreenInfoSidebarExpanded, ab Werk aus), umzulegen ueber den Knopf der Bedienleiste,
        ''' I im Vollbild oder die Einstellungen. Er ist bewusst NICHT derselbe wie im Fenster: wer
        ''' dort die Leiste offen hat, will das Vollbild trotzdem frei sehen.</summary>
        Private ReadOnly Property IsFullscreenInfoRequested As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso _mainVm.Settings.FullscreenInfoSidebarExpanded
            End Get
        End Property

        ''' <summary>Steht das Infopanel gerade im Vollbild? Nur im Vollbild und nur mit dem Schalter.</summary>
        Public ReadOnly Property ShowsFullscreenInfo As Boolean
            Get
                Return IsFullscreenMode AndAlso IsFullscreenInfoRequested
            End Get
        End Property

        ''' <summary>Steht der Filmstreifen im Vollbild dauerhaft (Einstellung, ab Werk aus)? Die
        ''' Ansicht zeigt oder verbirgt ihn danach; ueber den Rand geholt geht er wie bisher wieder.</summary>
        Public ReadOnly Property FullscreenFilmstripPinned As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso _mainVm.Settings.FullscreenFilmstripPinned
            End Get
        End Property

        ''' <summary>Steht die Bewertungsleiste oben im Vollbild (Einstellung, ab Werk an)?</summary>
        Public ReadOnly Property FullscreenRatingBarVisible As Boolean
            Get
                Return _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing OrElse _mainVm.Settings.FullscreenRatingBarVisible
            End Get
        End Property

        Public Sub RefreshFullscreenRatingBar()
            Me.RaisePropertyChanged(NameOf(FullscreenRatingBarVisible))
        End Sub

        Public Sub RefreshFullscreenFilmstripPinned()
            Me.RaisePropertyChanged(NameOf(FullscreenFilmstripPinned))
        End Sub

        ''' <summary>Die Einstellung wurde von aussen umgelegt (Einstellungsseite).</summary>
        Public Sub RefreshFullscreenInfo()
            SyncInfoPanelVisibility()
        End Sub

        ''' <summary>Zeigt irgendeine Stelle das Infopanel: im Fenster die Leiste, im Vollbild der
        ''' eigene Schalter. Das Panel rechnet Histogramm und Analysebild nur dann.</summary>
        Private ReadOnly Property IsInfoShownAnywhere As Boolean
            Get
                Return If(IsFullscreenMode, ShowsFullscreenInfo, IsInfoSidebarVisible)
            End Get
        End Property

        Public ReadOnly Property ToggleFullscreenInfoCommand As ICommand

        Private Sub ToggleFullscreenInfo()
            If _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing Then Return
            ' Der Setter der Einstellung meldet sich ueber RefreshFullscreenInfo zurueck.
            _mainVm.Settings.FullscreenInfoSidebarExpanded = Not _mainVm.Settings.FullscreenInfoSidebarExpanded
        End Sub

        ''' <summary>Meldet den neuen Stand an View und Panel, nach dem Schalter und beim Wechsel
        ''' ins oder aus dem Vollbild.</summary>
        Private Sub SyncInfoPanelVisibility()
            Me.RaisePropertyChanged(NameOf(ShowsFullscreenInfo))
            InfoPanel.IsInfoSidebarVisible = IsInfoShownAnywhere
            If IsInfoShownAnywhere Then EnsureHistogramLoaded()
        End Sub

        ''' <summary>Ob das Analysebild ueberhaupt jemand sieht: es ist fuer die Leiste eingeschaltet,
        ''' das Infopanel steht offen (im Fenster oder im Vollbild) UND der Betrachter ist die Ansicht
        ''' auf dem Schirm. Der Betrachter besteht die ganze Sitzung ueber und merkt sich seinen
        ''' Ausklappzustand - ohne die letzte Bedingung rechnete er auch dann, wenn Galerie oder
        ''' Editor vorne stehen.</summary>
        Private ReadOnly Property IsScopeLive As Boolean
            Get
                Return ScopeSelectionViewModel.ShowInInfoSidebar AndAlso IsInfoShownAnywhere AndAlso
                       _mainVm IsNot Nothing AndAlso _mainVm.CurrentMode = AppMode.Viewer
            End Get
        End Property

        ''' <summary>Der Ort des Analysebildes wurde umgestellt. Im Betrachter gibt es nur den
        ''' einen - also entweder nachrechnen oder das vorhandene Bild loswerden.
        '''
        ''' NICHT ueber InfoPanel.Refresh: der Betrachter bringt seinen eigenen Ladeweg mit
        ''' (OwnerLoadsDetails), und Refresh kehrt genau dafuer sofort zurueck - der Kasten bliebe
        ''' beim Einschalten leer, bis das Bild wechselt.
        '''
        ''' Der Merker muss in BEIDEN Faellen weg, nicht nur beim Nachrechnen: er sagt, fuer welchen
        ''' Pfad zuletzt gerechnet wurde. Beim Abschalten wird das Bild verworfen, und ohne das
        ''' Leeren hielte der Nachladeweg sich danach fuer fertig. Gleiche Stelle und gleicher Grund
        ''' wie beim Wechsel der Darstellung (siehe InfoPanel.ScopeRefresh in SetUpInfoPanel).</summary>
        Friend Sub RefreshScopeAfterPlacementChange()
            _histogramLoadedForPath = ""
            If ScopeSelectionViewModel.ShowInInfoSidebar Then
                EnsureHistogramLoaded()
            Else
                InfoPanel.ScopeImage = Nothing
            End If
        End Sub

        ''' <summary>Meldet den Wechsel der Ansicht. Beim Betreten holt der Betrachter nach, was in
        ''' der Zwischenzeit ausgefallen ist.</summary>
        Friend Sub SetViewActive(active As Boolean)
            SetNeighborPrefetchViewActive(active)
            SetDiskWatchViewActive(active)
            InfoPanel.IsOwnerViewActive = active
            ' Die Ansicht bleibt im Baum und wird nur ausgeblendet: ohne das stuende der Rahmen bei
            ' der Rueckkehr noch da.
            If Not active Then EndCrop()
            If active Then EnsureHistogramLoaded()
        End Sub

        Public ReadOnly Property IsFullscreenMode As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.IsFullscreen
            End Get
        End Property

        Public Property CurrentImagePath As String
            Get
                Return _currentImagePath
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_currentImagePath, value)
                Me.RaisePropertyChanged(NameOf(TransparencyBackgroundBrush))
                Me.RaisePropertyChanged(NameOf(CanPinForCompare))
                ' Der Ladehinweis hängt auch vom Dateityp ab. Beim Wechsel darf der alte
                ' Zustand nicht kurz für eine XMP/FPXMP-Begleitdatei weitergelten.
                Me.RaisePropertyChanged(NameOf(ShowBitmapLoading))
                Me.RaisePropertyChanged(NameOf(HasNoMedia))
                ' Der Histogramm-Block der Info-Leiste haengt am Dateityp: er verschwindet beim
                ' Wechsel auf ein Video und kommt beim naechsten Bild wieder. Das Panel erfaehrt
                ' den Pfad hier schon, die Aufnahmedaten laufen erst danach nach.
                InfoPanel.SetOwnedPath(value)
            End Set
        End Property

        ''' Hintergrund hinter transparenten Bildbereichen (Schachbrettmuster oder Volltonfarbe je
        ''' nach Einstellung) - wird bei Änderung in den Settings über
        ''' MainWindowViewModel.RefreshDisplayBindings aktualisiert.
        Public ReadOnly Property TransparencyBackgroundBrush As Avalonia.Media.IBrush
            Get
                ' Formate ohne Alphakanal-Unterstützung (z.B. JPEG) können strukturell nie
                ' transparente Bereiche haben - Schachbrett/Volltonfarbe wäre dort nur an
                ' Letterbox-/Rundungsrändern fälschlich sichtbar, nie inhaltlich sinnvoll.
                ' Der Alpha-Scan läuft im HINTERGRUND (früher: Volldekode im Binding-Getter =
                ' UI-Hänger bei grossen PNGs); solange unbekannt, erst mal kein Schachbrett -
                ' der Callback zieht den Brush nach, sobald das Ergebnis vorliegt.
                Dim hasTransparency As Boolean = False
                If Not TransparencyBrushService.TryGetTransparency(_currentImagePath, hasTransparency,
                        Sub() Me.RaisePropertyChanged(NameOf(TransparencyBackgroundBrush))) Then
                    Return Avalonia.Media.Brushes.Transparent
                End If
                If Not hasTransparency Then
                    Return Avalonia.Media.Brushes.Transparent
                End If
                ' Im Vollbildmodus soll die tatsächliche Transparenz durchscheinen statt des
                ' Schachbrett-/Volltonfarbe-Hintergrunds, der im Fenstermodus als Bearbeitungshilfe
                ' dient - im Vollbild geht es um ungestörtes Betrachten, nicht um Transparenz-Analyse.
                If IsFullscreenMode Then Return Avalonia.Media.Brushes.Transparent
                Dim settings = AppSettingsService.Load()
                Return TransparencyBrushService.GetBrush(settings.TransparencyBackgroundMode, settings.TransparencyBackgroundColor)
            End Get
        End Property

        ''' Löst das alte Bitmap erst einen Dispatcher-Tick später auf (statt im selben Aufruf) -
        ''' MainImage/FullscreenImage (siehe ViewerView.axaml) könnten die alte Quelle sonst noch
        ''' kurz zum Kompositieren/Rendern brauchen, obwohl die Bindung bereits auf das neue Bild
        ''' umgestellt wurde.
        Private Shared Sub DisposeDeferred(bitmap As Bitmap)
            If bitmap Is Nothing Then Return
            Dispatcher.UIThread.Post(Sub() bitmap.Dispose(), DispatcherPriority.Background)
        End Sub

        Private _transitionImage As Bitmap

        ''' <summary>Die Galerie-Kachel, die die Flaeche fuellt, solange ein Bild noch entwickelt
        ''' wird (<see cref="SeedTransitionFromTile"/>). Bewusst NICHT <see cref="CurrentImage"/>:
        ''' alles, was am gezeigten Bild haengt, soll die Kachel nie fuer das Bild halten.</summary>
        Public Property TransitionImage As Bitmap
            Get
                Return _transitionImage
            End Get
            Private Set(value As Bitmap)
                Dim previous = _transitionImage
                If Object.ReferenceEquals(previous, value) Then Return
                Me.RaiseAndSetIfChanged(_transitionImage, value)
                Me.RaisePropertyChanged(NameOf(ShowTransitionImage))
                Me.RaisePropertyChanged(NameOf(ShowBitmapLoading))
                DisposeDeferred(previous)
            End Set
        End Property

        ''' <summary>Die Kachel ist nur zu sehen, solange das Bild selbst noch fehlt.</summary>
        Public ReadOnly Property ShowTransitionImage As Boolean
            Get
                Return _transitionImage IsNot Nothing AndAlso _currentImage Is Nothing AndAlso
                       Not _isCompareMode AndAlso Not IsVideoFile
            End Get
        End Property

        Public Property CurrentImage As Bitmap
            Get
                Return _currentImage
            End Get
            Set(value As Bitmap)
                Dim previous = _currentImage
                Me.RaiseAndSetIfChanged(_currentImage, value)
                ' Ohne Vergleich ist es auch das Bild der Vollbildflaeche.
                If Not _isCompareMode Then RaiseFullscreenImageChanged()
                Me.RaisePropertyChanged(NameOf(HasNoMedia))
                Me.RaisePropertyChanged(NameOf(IsSingleImageVisible))
                Me.RaisePropertyChanged(NameOf(ShowBitmapLoading))
                Me.RaisePropertyChanged(NameOf(ShowTransitionImage))
                Me.RaisePropertyChanged(NameOf(CanCrop))
                RaiseBatchButtons()
                RaiseRecipeNotice()
                If Not Object.ReferenceEquals(previous, value) Then
                    ' Die Akzentfarbe des Titels haengt am gezeigten Bild (IsRawDeveloped).
                    Me.RaisePropertyChanged(NameOf(IsRawDeveloped))
                    _mainVm?.RefreshWindowTitle()
                End If
                ' Vor dem Freigeben des alten Bildes: das Peaking kopiert das neue sofort.
                If Not Object.ReferenceEquals(previous, value) Then RefreshFocusPeaking()
                ' Gesichtsrahmen und Fokusfelder einen Takt spaeter: wer das Bild setzt, setzt danach
                ' im selben Lauf, ob es eine entwickelte RAW ist (RunBitmapLoad), und davon haengt
                ' die Geometrie ab.
                If Not Object.ReferenceEquals(previous, value) Then
                    ' Ein angefangenes Rechteck gehoert zum vorigen Bild. Nur bei einem ANDEREN Bild:
                    ' dasselbe kommt oft zweimal (erst die Vorschau, dann die Entwicklung).
                    If Not String.Equals(_faceMarkingPath, _currentImagePath, StringComparison.Ordinal) Then CancelFaceMarking()
                    FaceFrames.Clear()
                    FocusFrames.Clear()
                    _announceFocusPointStatus = False
                    FocusPointNotice = ""
                    Dispatcher.UIThread.Post(Sub() RefreshImageMarkGeometry(), DispatcherPriority.Background)
                End If
                If previous IsNot Nothing AndAlso Not Object.ReferenceEquals(previous, value) Then
                    ' Ein Bild, das an den Vorlauf der Nachbarbilder ging, gehoert jetzt ihm
                    ' (OfferShownToNeighborPrefetch); er gibt es frei, wenn er es verwirft.
                    If Object.ReferenceEquals(previous, _handedToNeighborPrefetch) Then
                        _handedToNeighborPrefetch = Nothing
                    Else
                        DisposeDeferred(previous)
                    End If
                End If
            End Set
        End Property

        ' ── Fokus-Peaking ─────────────────────────────────────────────────────────
        '
        ' Eine durchsichtige Ebene ueber dem Bild, scharfe Kanten rot (FocusPeakingService). Sie
        ' steht in DERSELBEN Rahmenhuelle wie das Bild (ViewerView, MainImageBackgroundBorder) und
        ' streckt sich wie dieses: Zoom, Spiegeln und Drehen treffen beide gleich. Gerechnet wird im
        ' Hintergrund; die Pixel werden auf dem Anzeigefaden kopiert, weil das gezeigte Bild nach
        ' einem Wechsel verzoegert freigegeben wird.

        Private _isFocusPeakingEnabled As Boolean = AppSettingsService.Load().ViewerFocusPeaking
        Private _focusPeakingImage As Bitmap
        Private _focusPeakingToken As Integer = 0

        ''' <summary>Fokus-Peaking an? Gemerkt in den Einstellungen.</summary>
        Public Property IsFocusPeakingEnabled As Boolean
            Get
                Return _isFocusPeakingEnabled
            End Get
            Set(value As Boolean)
                If _isFocusPeakingEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_isFocusPeakingEnabled, value)
                AppSettingsService.Update(Sub(s) s.ViewerFocusPeaking = value)
                RefreshFocusPeaking()
                RefreshCompareFocusPeaking()
            End Set
        End Property

        ''' <summary>Die Markierungsebene zum gezeigten Bild, Nothing solange aus oder in Arbeit.</summary>
        Public ReadOnly Property FocusPeakingImage As Bitmap
            Get
                Return _focusPeakingImage
            End Get
        End Property

        Private _toggleFocusPeakingCommand As ICommand

        Public ReadOnly Property ToggleFocusPeakingCommand As ICommand
            Get
                If _toggleFocusPeakingCommand Is Nothing Then
                    _toggleFocusPeakingCommand = ReactiveCommand.Create(Sub() IsFocusPeakingEnabled = Not IsFocusPeakingEnabled)
                End If
                Return _toggleFocusPeakingCommand
            End Get
        End Property

        Private Sub SetFocusPeakingImage(value As Bitmap)
            Dim previous = _focusPeakingImage
            If Object.ReferenceEquals(previous, value) Then Return
            _focusPeakingImage = value
            Me.RaisePropertyChanged(NameOf(FocusPeakingImage))
            If previous IsNot Nothing Then DisposeDeferred(previous)
        End Sub

        ''' <summary>Rechnet die Ebene zum gezeigten Bild neu, oder nimmt sie weg. Ein neuerer Aufruf
        ''' ueberholt einen laufenden (Token), sein Ergebnis wird verworfen.</summary>
        Private Sub RefreshFocusPeaking()
            Dim token = System.Threading.Interlocked.Increment(_focusPeakingToken)
            SetFocusPeakingImage(Nothing)
            If Not _isFocusPeakingEnabled OrElse _currentImage Is Nothing Then Return
            Dim copy As SkiaSharp.SKBitmap
            Try
                copy = ImageOrientationService.ToSkBitmap(_currentImage)
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.FocusPeaking", ex)
                Return
            End Try
            If copy Is Nothing Then Return
            Dim work = Task.Run(
                Function() As SkiaSharp.SKBitmap
                    Using copy
                        Return FocusPeakingService.Build(copy)
                    End Using
                End Function)
            work.ContinueWith(
                Sub(done)
                    Dispatcher.UIThread.Post(
                        Sub()
                            Dim overlay = If(done.IsCompletedSuccessfully, done.Result, Nothing)
                            Try
                                If overlay Is Nothing OrElse token <> _focusPeakingToken OrElse Not _isFocusPeakingEnabled Then Return
                                SetFocusPeakingImage(ImageOrientationService.ToAvaloniaBitmapFast(overlay))
                            Catch ex As Exception
                                DiagnosticLogService.LogException("Viewer.FocusPeaking", ex)
                            Finally
                                overlay?.Dispose()
                            End Try
                        End Sub)
                End Sub, TaskScheduler.Default)
        End Sub

        ' ── Gesichtsrahmen ────────────────────────────────────────────────────────
        '
        ' Rahmen mit Namen ueber den erkannten Gesichtern, ein- und ausgeschaltet in der Fusszeile.
        ' Die Gesichter sind dieselben Zeilen wie im Personen-Reiter der Leiste (InfoPanel.People),
        ' es gibt also keine zweite Abfrage. Die Lage rechnet FaceFrameLayout in Anteile des
        ' GEZEIGTEN Bildes um; die Ansicht legt sie ueber das Bild und folgt Zoom, Verschiebung und
        ' der noch nicht gespeicherten Drehung des Betrachters.
        '
        ' Bezugsgroesse und Geometrie haengen nur am gezeigten Bild und werden einmal je Bild im
        ' Hintergrund geholt (Kopfdaten, Beistelldatei). Namen und Bestaetigung aendern danach nur
        ' noch die Beschriftung und kosten nichts.

        Private _showFaceFrames As Boolean = AppSettingsService.Load().ViewerFaceFrames
        Private _faceFrameToken As Integer
        Private _faceFrameReference As (Width As Integer, Height As Integer)
        Private _faceFrameGeometry As ImageAdjustments
        Private _faceFrameQuarterTurn As Integer
        Private _faceFrameReady As Boolean
        Private ReadOnly _faceFrameWatched As New List(Of PersonFaceEntry)()

        ''' <summary>Die Rahmen zum gezeigten Bild, leer bei ausgeschaltetem Schalter.</summary>
        Public ReadOnly Property FaceFrames As New ObservableCollection(Of FaceFrame)()

        ''' <summary>Gesichtsrahmen mit Namen ueber dem Bild. Gemerkt in den Einstellungen
        ''' (ViewerFaceFrames). Gedrueckt (Akzent) heisst an.</summary>
        Public Property ShowFaceFrames As Boolean
            Get
                Return _showFaceFrames
            End Get
            Set(value As Boolean)
                If _showFaceFrames = value Then Return
                Me.RaiseAndSetIfChanged(_showFaceFrames, value)
                AppSettingsService.Update(Sub(s) s.ViewerFaceFrames = value)
                Me.RaisePropertyChanged(NameOf(ShowImageMarks))
                RefreshImageMarkGeometry()
            End Set
        End Property

        Private _toggleFaceFramesCommand As ICommand

        Public ReadOnly Property ToggleFaceFramesCommand As ICommand
            Get
                If _toggleFaceFramesCommand Is Nothing Then
                    _toggleFaceFramesCommand = ReactiveCommand.Create(Sub() ShowFaceFrames = Not ShowFaceFrames)
                End If
                Return _toggleFaceFramesCommand
            End Get
        End Property

        ''' <summary>Haengt die Rahmen an die Gesichterliste der Leiste: neue Zeilen beim Bildwechsel,
        ''' neue Namen beim Benennen.</summary>
        Private Sub HookFaceFrameSources()
            AddHandler InfoPanel.People.CollectionChanged, Sub(s, e) WatchFaceEntries()
        End Sub

        Private Sub WatchFaceEntries()
            For Each entry In _faceFrameWatched
                RemoveHandler entry.PropertyChanged, AddressOf OnFaceEntryChanged
            Next
            _faceFrameWatched.Clear()
            For Each entry In InfoPanel.People
                AddHandler entry.PropertyChanged, AddressOf OnFaceEntryChanged
                _faceFrameWatched.Add(entry)
            Next
            RebuildFaceFrames()
        End Sub

        Private Sub OnFaceEntryChanged(sender As Object, e As System.ComponentModel.PropertyChangedEventArgs)
            ' Der Ausschnitt kommt im Hintergrund nach und aendert am Rahmen nichts.
            If e.PropertyName = NameOf(PersonFaceEntry.Thumbnail) Then Return
            RebuildFaceFrames()
        End Sub

        ''' <summary>Die Ebene der Markierungen ueber dem Bild ist an, sobald einer der beiden
        ''' Schalter (Gesichtsrahmen, Fokusfelder) an ist.</summary>
        Public ReadOnly Property ShowImageMarks As Boolean
            Get
                Return _showFaceFrames OrElse _showFocusPoints OrElse _isMarkingFace
            End Get
        End Property

        ''' <summary>Holt Bezugsgroesse und Geometrie zum gezeigten Bild, fuer Gesichtsrahmen und
        ''' Fokusfelder gemeinsam, und bei eingeschalteten Fokusfeldern deren Lage aus den
        ''' Aufnahmedaten. Nach dem Setzen des Bildes gerufen, und zwar einen Takt spaeter: ob eine
        ''' RAW entwickelt gezeigt wird (<see cref="IsRawDeveloped"/>), steht erst nach der
        ''' Zuweisung fest.</summary>
        Private Sub RefreshImageMarkGeometry()
            Dim token = System.Threading.Interlocked.Increment(_faceFrameToken)
            _faceFrameReady = False
            _focusPointReading = Nothing
            FaceFrames.Clear()
            FocusFrames.Clear()
            Dim path = _currentImagePath
            ' Im Vergleich ist das Einzelbild verborgen, und sein Pfad ist der der aktiven Flaeche,
            ' sein Bild aber noch das alte. Die Fokusfelder fuehrt dort jede Flaeche selbst
            ' (RefreshPaneFocusFrames), Gesichtsrahmen gibt es im Vergleich nicht.
            If _isCompareMode Then Return
            If Not ShowImageMarks OrElse _currentImage Is Nothing OrElse String.IsNullOrWhiteSpace(path) Then
                SetFocusPointStatus(FocusPointStatus.Off)
                Return
            End If
            Dim recipeKey = ItemPathFor(path)
            Dim developed = IsRawDeveloped
            Dim readFocus = _showFocusPoints
            Dim applied = RawPreviewGeometry.AppliedTo(_currentImage)
            Task.Run(Function()
                         Dim geometry = ReadFaceFrameGeometry(path, recipeKey, developed, applied)
                         Dim reading = If(readFocus, FocusPointService.ReadFile(VariantKey.FileOf(path)), Nothing)
                         Return (Geometry:=geometry, Reading:=reading)
                     End Function).ContinueWith(
                Sub(done)
                    Dispatcher.UIThread.Post(
                        Sub()
                            If token <> _faceFrameToken OrElse Not done.IsCompletedSuccessfully Then Return
                            Dim result = done.Result.Geometry
                            _faceFrameReference = result.Reference
                            _faceFrameGeometry = result.Geometry
                            _faceFrameQuarterTurn = result.QuarterTurn
                            _focusPointReading = done.Result.Reading
                            _faceFrameReady = True
                            RebuildFaceFrames()
                            RebuildFocusFrames()
                        End Sub)
                End Sub, TaskScheduler.Default)
        End Sub

        ''' <summary>Auf welchem Weg das gezeigte Bild entstand, als Geometrie. Dieselbe Verzweigung
        ''' wie <see cref="DecodeViewerBitmapWithState"/> und <see cref="DecodeNonRawViewerBitmap"/>:
        ''' eine entwickelte RAW und ein Bild mit Rezept durchlaufen die Geometrie des Rezepts, die
        ''' eingebettete Vorschau einer RAW und eine PSD nur ihre gespeicherte Vierteldrehung, alles
        ''' andere wird gezeigt, wie es in der Datei steht. Traegt die Vorschau auch den Zuschnitt,
        ''' sagt <paramref name="applied"/> es (RawPreviewGeometry.AppliedTo des gezeigten Bildes).</summary>
        Private Shared Function ReadFaceFrameGeometry(path As String, recipeKey As String, developed As Boolean,
                                                      applied As ImageAdjustments) As (Reference As (Width As Integer, Height As Integer), Geometry As ImageAdjustments, QuarterTurn As Integer)
            Dim reference = (0, 0)
            Dim geometry As ImageAdjustments = Nothing
            Dim quarterTurn = 0
            Try
                Dim file = VariantKey.FileOf(path)
                reference = XmpFaceRegionService.ReadOrientedPixelSize(file)
                If RawPreviewService.IsSupportedRaw(file) Then
                    If developed Then
                        geometry = If(RawSidecarService.Exists(file), RawSidecarService.TryRead(recipeKey), Nothing)
                        If geometry Is Nothing Then geometry = ImageAdjustments.ForUneditedRaw(file)
                    ElseIf applied IsNot Nothing Then
                        geometry = applied
                    Else
                        quarterTurn = RawSidecarService.ReadRotationDegrees(recipeKey)
                    End If
                ElseIf Not SvgPreviewService.IsSupportedSvg(file) AndAlso RawSidecarService.HasRecipeBeside(If(recipeKey, file)) Then
                    geometry = RawSidecarService.TryRead(If(recipeKey, file))
                ElseIf PsdPreviewService.IsSupportedPsd(file) Then
                    quarterTurn = RawSidecarService.ReadRotationDegrees(If(recipeKey, file))
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.FaceFrames", ex)
            End Try
            Return (reference, geometry, quarterTurn)
        End Function

        ''' <summary>Baut die Rahmen aus den Zeilen der Leiste und der gemerkten Geometrie.</summary>
        Private Sub RebuildFaceFrames()
            FaceFrames.Clear()
            ' Beim Markieren auch ohne Schalter: man sieht, welche Gesichter schon dastehen, und
            ' zieht das fehlende nicht ueber ein vorhandenes.
            If Not (_showFaceFrames OrElse _isMarkingFace) OrElse Not _faceFrameReady OrElse _currentImage Is Nothing Then Return
            For Each entry In InfoPanel.People
                Dim box = FaceFrameLayout.MapBox(entry.BoxX, entry.BoxY, entry.BoxWidth, entry.BoxHeight,
                                                 _faceFrameReference.Width, _faceFrameReference.Height,
                                                 _faceFrameGeometry, _faceFrameQuarterTurn)
                If Not box.HasValue Then Continue For
                FaceFrames.Add(New FaceFrame(box.Value.Left, box.Value.Top, box.Value.Right, box.Value.Bottom,
                                             entry.Name, FaceFrameLayout.KindOf(entry.Name, entry.IsManual)))
            Next
        End Sub

        ' ── Gesicht von Hand markieren ────────────────────────────────────────────
        '
        ' Der Knopf steht im Personen-Reiter der Leiste (InfoPanel.MarkFaceCommand), aufgezogen
        ' wird hier im Bild: ein Zug mit der linken Taste, ESC bricht ab. Die Ansicht meldet das
        ' Rechteck in Anteilen des GEZEIGTEN Bildes, wie die Gesichtsrahmen; zurueck in den Raum
        ' der Suchquelle rechnet FaceFrameLayout.UnmapBox ueber dieselbe Geometrie, aus der die
        ' Rahmen entstehen. Damit liegt ein markiertes Gesicht nach Zuschnitt, Drehung und
        ' Begradigung so wie jedes erkannte.

        Private _isMarkingFace As Boolean
        Private _isSavingMarkedFace As Boolean
        Private _faceMarkingPath As String = ""

        ''' <summary>Wird gerade ein Gesicht aufgezogen? Dann gehoert der linke Zug im Bild dem
        ''' Rechteck, nicht dem Verschieben oder dem Zuschnitt.</summary>
        Public ReadOnly Property IsMarkingFace As Boolean
            Get
                Return _isMarkingFace
            End Get
        End Property

        ''' <summary>Startet das Aufziehen. Nicht im Vergleich, nicht bei einem Video und nur, wo die
        ''' Leiste den Knopf anbietet (eingeschaltete Erkennung, lokales Bild).</summary>
        Public Sub BeginFaceMarking()
            If _isMarkingFace OrElse _isSavingMarkedFace OrElse _isCompareMode OrElse _currentImage Is Nothing Then Return
            If Not ShownFileBelongsToCurrentItem Then Return
            If Not InfoPanel.CanMarkFace Then Return
            _isMarkingFace = True
            _faceMarkingPath = _currentImagePath
            Me.RaisePropertyChanged(NameOf(IsMarkingFace))
            Me.RaisePropertyChanged(NameOf(ShowImageMarks))
            InfoPanel.FaceMarkStatus = LocalizationService.T("Im Bild ein Rechteck um das Gesicht aufziehen. ESC bricht ab.")
            ' Bezugsgroesse und Geometrie werden sonst nur bei eingeschalteten Rahmen geholt.
            RefreshImageMarkGeometry()
        End Sub

        ''' <summary>Bricht das Aufziehen ab, ohne etwas einzutragen (ESC, Bildwechsel).</summary>
        Public Sub CancelFaceMarking()
            If Not _isMarkingFace Then Return
            EndFaceMarking()
            InfoPanel.FaceMarkStatus = ""
        End Sub

        Private Sub EndFaceMarking()
            _isMarkingFace = False
            Me.RaisePropertyChanged(NameOf(IsMarkingFace))
            Me.RaisePropertyChanged(NameOf(ShowImageMarks))
            RebuildFaceFrames()
        End Sub

        ''' <summary>Das aufgezogene Rechteck, in Anteilen des gezeigten Bildes (0 bis 1, vor der
        ''' Drehung und Spiegelung des Betrachters). Traegt das Gesicht ein und gibt das Namensfeld
        ''' frei. Ein zu kleiner Zug zaehlt nicht und laesst das Aufziehen offen.</summary>
        Public Async Function CommitFaceMarkingAsync(left As Double, top As Double, right As Double, bottom As Double) As Task
            If Not _isMarkingFace Then Return
            Dim path = _currentImagePath
            If Not _faceFrameReady OrElse String.IsNullOrWhiteSpace(path) Then
                ' Bezugsgroesse und Geometrie sind noch unterwegs: das Markieren bleibt offen, und
                ' der Hinweis sagt weiter, was zu tun ist.
                InfoPanel.FaceMarkStatus = LocalizationService.T("Im Bild ein Rechteck um das Gesicht aufziehen. ESC bricht ab.")
                Return
            End If
            Dim box = FaceFrameLayout.UnmapBox(left, top, right, bottom,
                                               _faceFrameReference.Width, _faceFrameReference.Height,
                                               _faceFrameGeometry, _faceFrameQuarterTurn)
            If Not box.HasValue OrElse box.Value.Width < 8 OrElse box.Value.Height < 8 Then
                InfoPanel.FaceMarkStatus = LocalizationService.T("Das Rechteck ist zu klein. Bitte größer um das Gesicht aufziehen.")
                Return
            End If
            EndFaceMarking()
            _isSavingMarkedFace = True
            InfoPanel.FaceMarkStatus = ""
            Dim file = VariantKey.FileOf(path)
            Dim reference = _faceFrameReference
            Dim result As (Outcome As LibraryService.MarkedFaceOutcome, FaceId As String, HasEmbedding As Boolean) =
                (LibraryService.MarkedFaceOutcome.Invalid, Nothing, False)
            Try
                result = Await Task.Run(Function() FaceScanRunner.AddMarkedFace(file, box.Value, reference.Width, reference.Height, Nothing))
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.MarkFace", ex)
            Finally
                _isSavingMarkedFace = False
            End Try
            ' Inzwischen ein anderes Bild: dort gilt nichts von hier.
            If Not String.Equals(_currentImagePath, path, StringComparison.Ordinal) Then Return
            Select Case result.Outcome
                Case LibraryService.MarkedFaceOutcome.Added
                    InfoPanel.ShowMarkedFace(result.FaceId)
                    InfoPanel.FaceMarkStatus = If(result.HasEmbedding,
                        LocalizationService.T("Gesicht eingetragen. Der Name kommt in das Feld darüber."),
                        LocalizationService.T("Gesicht eingetragen. Das Modell konnte es nicht ausrichten; es trägt den Namen, macht aber keine Vorschläge für andere Bilder."))
                Case LibraryService.MarkedFaceOutcome.Occupied
                    InfoPanel.FaceMarkStatus = LocalizationService.T("An dieser Stelle steht schon ein Gesicht.")
                Case Else
                    InfoPanel.FaceMarkStatus = LocalizationService.T("Das Gesicht ließ sich nicht eintragen.")
            End Select
        End Function

        ' ── Fokusfelder ───────────────────────────────────────────────────────────
        '
        ' Wo die Kamera scharfgestellt hat, aus ihren eigenen Aufnahmedaten (FocusPointService),
        ' ein- und ausgeschaltet in der Fusszeile. Der Knopf ist immer da: die Angabe fehlt bei
        ' vielen Aufnahmen, und wer einschaltet und nichts sieht, soll den Grund lesen koennen
        ' (FocusPointHint am Knopf, beim Einschalten einmal in der Statuszeile).
        '
        ' Bezugsgroesse und Geometrie sind dieselben wie bei den Gesichtsrahmen und werden mit
        ' ihnen zusammen geholt (RefreshImageMarkGeometry); die Lage auf dem gezeigten Bild
        ' rechnet FocusPointLayout.Place.

        Private _showFocusPoints As Boolean = AppSettingsService.Load().ViewerFocusPoints
        Private _focusPointReading As FocusPointReading
        Private _focusPointStatus As FocusPointStatus = FocusPointStatus.Off
        Private _announceFocusPointStatus As Boolean

        ''' <summary>Die Fokusfelder zum gezeigten Bild, leer bei ausgeschaltetem Schalter und
        ''' wenn die Aufnahme keine Lage hergibt.</summary>
        Public ReadOnly Property FocusFrames As New ObservableCollection(Of FocusFrame)()

        ''' <summary>Fokusfelder ueber dem Bild. Gemerkt in den Einstellungen (ViewerFocusPoints),
        ''' unabhaengig von den Gesichtsrahmen. Gedrueckt (Akzent) heisst an.</summary>
        Public Property ShowFocusPoints As Boolean
            Get
                Return _showFocusPoints
            End Get
            Set(value As Boolean)
                If _showFocusPoints = value Then Return
                Me.RaiseAndSetIfChanged(_showFocusPoints, value)
                AppSettingsService.Update(Sub(s) s.ViewerFocusPoints = value)
                Me.RaisePropertyChanged(NameOf(ShowImageMarks))
                ' Nur das Einschalten von Hand meldet den Grund rechts in der Fussleiste
                ' (FocusPointNotice); beim Blaettern stuende er sonst bei jedem Bild ohne Angabe da.
                _announceFocusPointStatus = value
                FocusPointNotice = ""
                RefreshImageMarkGeometry()
                RefreshCompareFocusFrames()
            End Set
        End Property

        Private _toggleFocusPointsCommand As ICommand

        Public ReadOnly Property ToggleFocusPointsCommand As ICommand
            Get
                If _toggleFocusPointsCommand Is Nothing Then
                    _toggleFocusPointsCommand = ReactiveCommand.Create(Sub() ShowFocusPoints = Not ShowFocusPoints)
                End If
                Return _toggleFocusPointsCommand
            End Get
        End Property

        ''' <summary>Was zu den Fokusfeldern des gezeigten Bildes zu sagen ist.</summary>
        Public ReadOnly Property FocusPointDisplayStatus As FocusPointStatus
            Get
                Return _focusPointStatus
            End Get
        End Property

        ''' <summary>Der Hinweistext des Knopfs: was er tut, und in der zweiten Zeile der Grund,
        ''' wenn er an ist und das Bild trotzdem keine Felder zeigt.</summary>
        Public ReadOnly Property FocusPointHint As String
            Get
                Dim hint = LocalizationService.T("Fokusfelder ein/aus")
                Dim reason = FocusPointReason(_focusPointStatus)
                Return If(reason.Length = 0, hint, hint & vbLf & reason)
            End Get
        End Property

        Private Shared Function FocusPointReason(status As FocusPointStatus) As String
            Select Case status
                Case FocusPointStatus.NoData
                    Return LocalizationService.T("Diese Aufnahme enthält keine Fokusangabe")
                Case FocusPointStatus.Empty
                    Return LocalizationService.T("Die Kamera hat für diese Aufnahme kein Fokusfeld gemeldet")
                Case FocusPointStatus.IndexOnly
                    Return LocalizationService.T("Die Fokusangabe dieser Kamera nennt keine Lage im Bild")
                Case FocusPointStatus.Mismatch
                    Return LocalizationService.T("Die Fokusangabe passt nicht zum gezeigten Bildformat")
                Case FocusPointStatus.OutsideCrop
                    Return LocalizationService.T("Das Fokusfeld liegt außerhalb des gezeigten Ausschnitts")
                Case Else
                    Return ""
            End Select
        End Function

        Private Sub SetFocusPointStatus(value As FocusPointStatus)
            If _focusPointStatus = value Then Return
            _focusPointStatus = value
            Me.RaisePropertyChanged(NameOf(FocusPointDisplayStatus))
            Me.RaisePropertyChanged(NameOf(FocusPointHint))
        End Sub

        ''' <summary>Baut die Felder aus der Lesung und der gemerkten Geometrie.</summary>
        Private Sub RebuildFocusFrames()
            FocusFrames.Clear()
            If Not _showFocusPoints OrElse Not _faceFrameReady OrElse _currentImage Is Nothing Then
                SetFocusPointStatus(FocusPointStatus.Off)
                Return
            End If
            Dim frames As List(Of FocusFrame) = Nothing
            Dim shown = _currentImage.PixelSize
            Dim status = FocusPointLayout.Place(_focusPointReading, _faceFrameReference.Width, _faceFrameReference.Height,
                                                _faceFrameGeometry, _faceFrameQuarterTurn, shown.Width, shown.Height, frames)
            For Each frame In frames
                FocusFrames.Add(frame)
            Next
            SetFocusPointStatus(status)
            If _announceFocusPointStatus Then
                _announceFocusPointStatus = False
                Dim reason = FocusPointReason(status)
                FocusPointNotice = reason
            End If
        End Sub

        Private _focusPointNotice As String = ""

        ''' <summary>Der Grund, warum nach dem Einschalten von Hand keine Fokusfelder zu sehen
        ''' sind, fuer den RECHTEN Teil der Fussleiste, wo auch die Zeigerposition steht. Bewusst
        ''' nicht StatusInfo: dort stehen Bildgroesse und Dateigroesse, und die soll die Meldung
        ''' nicht verdraengen. Leer, sobald das Bild wechselt oder die Felder ausgeschaltet sind.</summary>
        Public Property FocusPointNotice As String
            Get
                Return _focusPointNotice
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_focusPointNotice, If(value, ""))
                RaiseRecipeNotice()
            End Set
        End Property

        ' ── Fokusfelder und Fokus-Peaking im Vergleich ────────────────────────────
        '
        ' Dieselben Schalter der Fussleiste wie in der Einzelansicht, aber je Flaeche: jede liest
        ' die Lage aus der Datei hinter ihrem Eintrag und legt sie auf IHR Bild, und das Peaking
        ' wird je Flaeche auf ihrem Bild gerechnet. Der Hinweis am Knopf nennt den Grund der
        ' aktiven Flaeche. Gesichtsrahmen gibt es im Vergleich nicht: die Personen haengen am
        ' Infopanel des einen gezeigten Bildes.

        ''' <summary>Liest die Fokusfelder einer Flaeche und legt sie auf ihr Bild; nimmt sie weg,
        ''' wenn der Schalter aus ist oder das Bild des Eintrags noch fehlt. Ein neuerer Aufruf
        ''' ueberholt einen laufenden (Zaehler der Flaeche).</summary>
        Private Sub RefreshPaneFocusFrames(pane As ComparePaneViewModel)
            Dim token = System.Threading.Interlocked.Increment(pane.FocusToken)
            pane.SetFocusFrames(Nothing, FocusPointStatus.Off)
            If pane.Index = _focusedComparePane AndAlso _isCompareMode Then SetFocusPointStatus(FocusPointStatus.Off)
            If Not _showFocusPoints OrElse Not _isCompareMode OrElse Not pane.HasCurrentImage Then Return
            Dim entry = pane.Path
            Dim developed = pane.IsRawDeveloped
            Dim shown = pane.Image.PixelSize
            Dim applied = RawPreviewGeometry.AppliedTo(pane.Image)
            Task.Run(Function()
                         Dim geometry = ReadFaceFrameGeometry(entry, entry, developed, applied)
                         Dim reading = FocusPointService.ReadFile(VariantKey.FileOf(entry))
                         Return (Geometry:=geometry, Reading:=reading)
                     End Function).ContinueWith(
                Sub(done)
                    Dispatcher.UIThread.Post(
                        Sub()
                            If token <> pane.FocusToken OrElse Not done.IsCompletedSuccessfully Then Return
                            Dim result = done.Result.Geometry
                            Dim frames As List(Of FocusFrame) = Nothing
                            Dim status = FocusPointLayout.Place(done.Result.Reading, result.Reference.Width, result.Reference.Height,
                                                                result.Geometry, result.QuarterTurn, shown.Width, shown.Height, frames)
                            pane.SetFocusFrames(frames, status)
                            If pane.Index = _focusedComparePane Then ShowFocusStatusOfFocusedPane()
                        End Sub)
                End Sub, TaskScheduler.Default)
        End Sub

        ''' <summary>Alle sichtbaren Flaechen: nach dem Umlegen des Schalters.</summary>
        Private Sub RefreshCompareFocusFrames()
            If Not _isCompareMode Then Return
            For Each pane In VisibleComparePanes()
                RefreshPaneFocusFrames(pane)
            Next
        End Sub

        ''' <summary>Der Hinweis am Knopf der Fokusfelder folgt im Vergleich der aktiven Flaeche;
        ''' nach dem Einschalten von Hand steht ihr Grund einmal rechts in der Fussleiste.</summary>
        Private Sub ShowFocusStatusOfFocusedPane()
            If Not _isCompareMode Then Return
            Dim status = _comparePanes(_focusedComparePane).FocusPointDisplayStatus
            SetFocusPointStatus(status)
            If _announceFocusPointStatus AndAlso status <> FocusPointStatus.Off Then
                _announceFocusPointStatus = False
                FocusPointNotice = FocusPointReason(status)
            End If
        End Sub

        ''' <summary>Rechnet die Peaking-Ebene einer Flaeche zu ihrem Bild neu, oder nimmt sie weg.
        ''' Kopiert wird auf dem Anzeigefaden, gerechnet im Hintergrund, wie in der Einzelansicht.</summary>
        Private Sub RefreshPaneFocusPeaking(pane As ComparePaneViewModel)
            Dim token = System.Threading.Interlocked.Increment(pane.PeakingToken)
            pane.SetFocusPeakingImage(Nothing)
            Dim source = pane.Image
            If Not _isFocusPeakingEnabled OrElse Not _isCompareMode OrElse source Is Nothing Then Return
            Dim copy As SkiaSharp.SKBitmap
            Try
                copy = ImageOrientationService.ToSkBitmap(source)
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.FocusPeaking", ex)
                Return
            End Try
            If copy Is Nothing Then Return
            Dim work = Task.Run(
                Function() As SkiaSharp.SKBitmap
                    Using copy
                        Return FocusPeakingService.Build(copy)
                    End Using
                End Function)
            work.ContinueWith(
                Sub(done)
                    Dispatcher.UIThread.Post(
                        Sub()
                            Dim overlay = If(done.IsCompletedSuccessfully, done.Result, Nothing)
                            Try
                                If overlay Is Nothing OrElse token <> pane.PeakingToken OrElse Not _isFocusPeakingEnabled OrElse
                                   Not Object.ReferenceEquals(pane.Image, source) Then Return
                                pane.SetFocusPeakingImage(ImageOrientationService.ToAvaloniaBitmapFast(overlay))
                            Catch ex As Exception
                                DiagnosticLogService.LogException("Viewer.FocusPeaking", ex)
                            Finally
                                overlay?.Dispose()
                            End Try
                        End Sub)
                End Sub, TaskScheduler.Default)
        End Sub

        Private Sub RefreshCompareFocusPeaking()
            If Not _isCompareMode Then Return
            For Each pane In VisibleComparePanes()
                RefreshPaneFocusPeaking(pane)
            Next
        End Sub

        ''' <summary>Was an einer Flaeche fehlt, nachholen: nach einem Tausch oder Nachruecken sind
        ''' laufende Lesungen und Rechnungen verworfen (der Inhalt ist gewandert), fertige sind
        ''' mitgewandert.</summary>
        Private Sub CompleteComparePaneOverlays()
            If Not _isCompareMode Then Return
            For Each pane In VisibleComparePanes()
                If Not pane.HasCurrentImage Then Continue For
                If _isFocusPeakingEnabled AndAlso pane.FocusPeakingImage Is Nothing Then RefreshPaneFocusPeaking(pane)
                If _showFocusPoints AndAlso pane.FocusPointDisplayStatus = FocusPointStatus.Off Then RefreshPaneFocusFrames(pane)
            Next
        End Sub

        ''' <summary>Die Stelle, auf die Z zoomt, wenn Fokusfelder zu sehen sind: die Mitte des
        ''' Felds, das der Bildmitte am naechsten liegt, in Anteilen des gezeigten Bildes. Im
        ''' Vergleich das Feld der AKTIVEN Flaeche; weil der Ausschnitt gekoppelt ist, folgen die
        ''' anderen. Nothing ohne sichtbare Felder.</summary>
        Public ReadOnly Property FocusZoomAnchor As (X As Double, Y As Double)?
            Get
                If Not _showFocusPoints Then Return Nothing
                If _isCompareMode Then
                    Dim paneFrame = FocusPointLayout.NearestToCenter(_comparePanes(_focusedComparePane).FocusFrames)
                    If paneFrame Is Nothing Then Return Nothing
                    Return (paneFrame.CenterX, paneFrame.CenterY)
                End If
                Dim frame = FocusPointLayout.NearestToCenter(FocusFrames)
                If frame Is Nothing Then Return Nothing
                Return (frame.CenterX, frame.CenterY)
            End Get
        End Property

        ' Das Bild, das LibRaw fuer die Anzeige entwickelt hat. Nur eine Referenz zum Vergleich mit
        ' CurrentImage: jedes andere Bild (eingebettete Vorschau, FPX-Komposit, leer) loest sie ab.
        Private _rawDevelopedImage As Bitmap

        ''' <summary>True, wenn das gezeigte Bild WIRKLICH ueber LibRaw entwickelt wurde und nicht
        ''' die eingebettete Kamera-Vorschau ist. Der Dateiname in der Fensterleiste steht dann in
        ''' der Akzentfarbe, wie im Editor.</summary>
        Public ReadOnly Property IsRawDeveloped As Boolean
            Get
                Return _currentImage IsNot Nothing AndAlso Object.ReferenceEquals(_currentImage, _rawDevelopedImage)
            End Get
        End Property

        ''' True nur, wenn weder ein Bild noch ein Video geladen ist - steuert den
        ''' "Kein Bild geöffnet"-Leerzustand im Viewer (der bei Videos nicht erscheinen darf,
        ''' obwohl CurrentImage dort bewusst Nothing bleibt).
        Public ReadOnly Property HasNoMedia As Boolean
            Get
                ' Im Vergleich zeigen die beiden Flaechen die Bilder, das versteckte Einzelbild ist
                ' dabei belanglos. Ohne diese Bedingung erschien "Kein Bild geoeffnet" mitten in der
                ' laufenden Vergleichsansicht - ein Platzhalter, der dem widerspricht, was zu sehen
                ' ist.
                If _isCompareMode Then Return False
                Return _currentImage Is Nothing AndAlso Not IsVideoFile AndAlso Not _isBitmapLoading
            End Get
        End Property

        ''' <summary>Zeigt den korrekten Zwischenzustand, solange ein Bild erstmals dekodiert oder
        ''' ein RAW-/FPX-Ergebnis gerendert wird. Ein bereits sichtbares altes Vorschaubild bleibt
        ''' beim Blaettern wie bisher stehen und braucht keinen zusaetzlichen Platzhalter.</summary>
        Public ReadOnly Property ShowBitmapLoading As Boolean
            Get
                ' Steht die Galerie-Kachel als Uebergangsbild, entfaellt die Anzeige: wer den
                ' Schalter dafuer einschaltet, will die Kachel sehen und keinen Balken darueber.
                Return _isBitmapLoading AndAlso _currentImage Is Nothing AndAlso
                       _transitionImage Is Nothing AndAlso
                       IsRenderableImagePath(_currentImagePath) AndAlso Not IsVideoFile
            End Get
        End Property

        ''' <summary>Der Render-Ladezustand ist nur bei Formaten sichtbar, deren Anzeige wirklich
        ''' rendern/entwickeln kann (RAW, PSD, FPX), sowie bei Bildern mit einem Sidecar. Normale
        ''' JPG/PNG/GIF-Bilder erscheinen direkt und sollen beim Blättern nicht flackern.</summary>
        Private Shared Function IsRenderableImagePath(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Dim extension = IO.Path.GetExtension(path)
            If String.Equals(extension, ".xmp", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(extension, RawSidecarService.Extension, StringComparison.OrdinalIgnoreCase) Then
                Return False
            End If

            ' Dieselbe Liste wie im Editor, und zwar buchstaeblich dieselbe: sie stand hier und
            ' dort getrennt, und die dortige war enger - beim Wechsel aus dem Filmstreifen auf ein
            ' TIFF fehlte deshalb das Ladezeichen.
            If ImageProcessor.IsSlowToOpen(path) Then Return True

            ' XMP wird in beiden verbreiteten Namensformen gesucht (foto.xmp und foto.jpg.xmp).
            Return XmpSidecarService.FindSidecar(path) IsNot Nothing OrElse
                   RawSidecarService.Exists(path)
        End Function

        Private Sub SetBitmapLoading(value As Boolean)
            ' Mit dem Ende des Ladens geht auch die Kachel, die es ueberbrueckt hat.
            If Not value Then TransitionImage = Nothing
            If _isBitmapLoading = value Then Return
            _isBitmapLoading = value
            Me.RaisePropertyChanged(NameOf(ShowBitmapLoading))
            Me.RaisePropertyChanged(NameOf(HasNoMedia))
        End Sub

        Public Property ZoomLevel As Double
            Get
                Return _zoomLevel
            End Get
            Set(value As Double)
                Dim clamped = Math.Max(0.05, Math.Min(20.0, value))
                Me.RaiseAndSetIfChanged(_zoomLevel, clamped)
                ZoomText = $"{CInt(clamped * 100)}%"
                Me.RaisePropertyChanged(NameOf(ZoomSliderValue))
            End Set
        End Property

        Private Const ZoomSliderMinPercent As Double = 5.0
        Private Const ZoomSliderMaxPercent As Double = 2000.0

        ''' <summary>Rundregler-Wert (0-100, log-skaliert) für den Zoom-Regler in der Topbar -
        ''' bildet denselben 0-100-Bereich wie der Editor-Zoom-Regler auf den (breiteren) Viewer-
        ''' Zoombereich von 5%-2000% ab (ZoomLevel-Setter clamped bereits auf 0.05-20.0).</summary>
        Public Property ZoomSliderValue As Double
            Get
                Dim pct = Math.Max(ZoomSliderMinPercent, Math.Min(ZoomSliderMaxPercent, ZoomLevel * 100.0))
                Return Math.Max(0, Math.Min(100, Math.Log(pct / ZoomSliderMinPercent) / Math.Log(ZoomSliderMaxPercent / ZoomSliderMinPercent) * 100.0))
            End Get
            Set(value As Double)
                Dim clampedSlider = Math.Max(0, Math.Min(100, value))
                Dim pct = ZoomSliderMinPercent * Math.Pow(ZoomSliderMaxPercent / ZoomSliderMinPercent, clampedSlider / 100.0)
                ActiveZoomPreset = ZoomPresetMode.Manual
                IsFitToWindow = False
                ZoomLevel = pct / 100.0
            End Set
        End Property

        Public Property IsFitToWindow As Boolean
            Get
                Return _isFitToWindow
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isFitToWindow, value)
                ZoomText = $"{CInt(_zoomLevel * 100)}%"
            End Set
        End Property

        ''' <summary>Zuletzt bewusst gewählter Zoom-Modus (Fit/Actual/Manual) - bleibt über einen
        ''' Bildwechsel hinweg erhalten (siehe LoadPathAt), nur eine manuelle Zoomänderung setzt ihn
        ''' auf Manual zurück. Dient außerdem den Classes.active-Bindings der Fit/100%-Buttons.</summary>
        Public Property ActiveZoomPreset As ZoomPresetMode
            Get
                Return _activeZoomPreset
            End Get
            Set(value As ZoomPresetMode)
                Me.RaiseAndSetIfChanged(_activeZoomPreset, value)
                Me.RaisePropertyChanged(NameOf(IsZoomFitActive))
                Me.RaisePropertyChanged(NameOf(IsZoomActualActive))
            End Set
        End Property

        Public ReadOnly Property IsZoomFitActive As Boolean
            Get
                Return _activeZoomPreset = ZoomPresetMode.Fit
            End Get
        End Property

        Public ReadOnly Property IsZoomActualActive As Boolean
            Get
                Return _activeZoomPreset = ZoomPresetMode.Actual
            End Get
        End Property

        Public Property ZoomText As String
            Get
                Return _zoomText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_zoomText, value)
            End Set
        End Property

        Public Property CurrentIndex As Integer
            Get
                Return _currentIndex
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_currentIndex, value)
                Me.RaisePropertyChanged(NameOf(PositionText))
                Me.RaisePropertyChanged(NameOf(CurrentFilmstripIndex))
                MarkCurrentFilmstripItem()
            End Set
        End Property

        Public Property StatusInfo As String
            Get
                Return _statusInfo
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_statusInfo, value)
            End Set
        End Property

        ''' <summary>Bildpixel-Koordinate der Maus über dem Bild, für die Fußleiste - leer, wenn die
        ''' Maus das Bild nicht berührt.</summary>
        Public Property MousePositionText As String
            Get
                Return _mousePositionText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_mousePositionText, value)
            End Set
        End Property

        Public Property ImageWidth As Integer
            Get
                Return _imageWidth
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_imageWidth, value)
            End Set
        End Property

        Public Property ImageHeight As Integer
            Get
                Return _imageHeight
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_imageHeight, value)
            End Set
        End Property

        Public Property CurrentFileName As String
            Get
                Return _currentFileName
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_currentFileName, value)
            End Set
        End Property

        Public Property RotationAngle As Double
            Get
                Return _rotationAngle
            End Get
            Set(value As Double)
                Dim normalized = NormalizeRotationAngle(value)
                ' RaiseAndSetIfChanged liefert den WERT, nicht "hat sich geaendert" - als Bedingung
                ' gelesen war der Zweig bei 0 Grad (=False) tot und warf bei anderen Typen sogar
                ' (siehe Bildgroessen-Dialog). Deshalb explizit vergleichen.
                Dim geaendert = _rotationAngle <> normalized
                Me.RaiseAndSetIfChanged(_rotationAngle, normalized)
                If geaendert AndAlso
                   Not _suppressRotationDirty AndAlso
                   Not _isImmichSession AndAlso
                   Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                   EntryExists(_currentImagePath) Then
                    _hasPendingRotationSave = normalized <> 0
                End If
                If _isFitToWindow Then
                    UpdateFitZoom()
                End If
            End Set
        End Property

        Public Property ScaleX As Double
            Get
                Return _scaleX
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_scaleX, value)
                Me.RaisePropertyChanged(NameOf(CanCrop))
            End Set
        End Property

        ''' <summary>Die Sterne in der FUSSLEISTE. Die Bewertung selbst haelt das Panel; hier steht
        ''' nur ihre Darstellung, und sie wird gemeldet, sobald das Panel den Wert aendert.</summary>
        Public ReadOnly Property RatingText As String
            Get
                Dim stars = Math.Max(0, Math.Min(5, InfoPanel.Rating))
                Return New String("★"c, stars) & New String("☆"c, 5 - stars)
            End Get
        End Property

        ''' <summary>Das Farbetikett des gezeigten Bildes. Gehalten wird es im Panel; hier steht nur
        ''' noch, was die FUSSLEISTE davon braucht - der Punkt vor dem Dateinamen und der
        ''' Fenstertitel. Geaendert wird es ueber die Leiste, und der Ruecklauf kommt ueber
        ''' <see cref="InfoPanelViewModel.PersistColorLabel"/> hier an.</summary>
        Public ReadOnly Property HasColorLabel As Boolean
            Get
                Return Not String.IsNullOrEmpty(InfoPanel.ColorLabel)
            End Get
        End Property

        ''' Punkt in der Fussleiste vor dem Dateinamen (gleiche Darstellung wie die Galerie-Kachel).
        Public ReadOnly Property ColorLabelBrush As Avalonia.Media.IBrush
            Get
                If String.IsNullOrEmpty(InfoPanel.ColorLabel) Then Return Avalonia.Media.Brushes.Transparent
                Try
                    Return New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(InfoPanel.ColorLabel))
                Catch
                    Return Avalonia.Media.Brushes.Transparent
                End Try
            End Get
        End Property

        ''' <summary>Was die Fussleiste am Farbetikett haengen hat. Laeuft, sobald das Panel eines
        ''' setzt.</summary>
        Private Sub RaiseFooterColorLabelState()
            Me.RaisePropertyChanged(NameOf(HasColorLabel))
            Me.RaisePropertyChanged(NameOf(ColorLabelBrush))
            _mainVm?.RefreshWindowTitle()
        End Sub

        Public Property IsSlideshowPlaying As Boolean
            Get
                Return _isSlideshowPlaying
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isSlideshowPlaying, value)
                Me.RaisePropertyChanged(NameOf(SlideshowButtonText))
                Me.RaisePropertyChanged(NameOf(IsSlideshowPaused))
            End Set
        End Property

        ''' <summary>Die Diashow ist angehalten, laeuft aber noch: das Vollbild steht, die
        ''' Bedienleiste bleibt sichtbar, und die Leertaste oder der Knopf setzen sie fort. Beendet
        ''' ist sie erst mit dem Verlassen des Vollbilds (StopSlideshow).</summary>
        Public ReadOnly Property IsSlideshowPaused As Boolean
            Get
                Return _slideshowSession AndAlso Not _isSlideshowPlaying
            End Get
        End Property

        ''' <summary>Die Stufen der Pause, die die Bedienleiste im Vollbild anbietet. Die Einstellung
        ''' selbst nimmt jede ganze Zahl von 1 bis 30; steht dort ein Wert zwischen zwei Stufen, geht
        ''' der erste Schritt auf die naechste Stufe in seiner Richtung.</summary>
        Private Shared ReadOnly SlideshowIntervalSteps As Integer() = {1, 2, 3, 4, 5, 7, 10, 15, 20, 30}

        Public ReadOnly Property SlideshowIntervalSeconds As Integer
            Get
                Return If(_mainVm?.Settings IsNot Nothing, _mainVm.Settings.ViewerSlideshowIntervalSeconds, 3)
            End Get
        End Property

        ''' <summary>Die Pause als Anzeige in der Bedienleiste, etwa "5 s".</summary>
        Public ReadOnly Property SlideshowIntervalText As String
            Get
                Return SlideshowIntervalSeconds.ToString(Globalization.CultureInfo.CurrentCulture) & " s"
            End Get
        End Property

        ''' <summary>Setzt die Pause der Diashow, dieselbe Einstellung wie in den Einstellungen. Laeuft
        ''' die Diashow, gilt sie sofort: die laufende Pause beginnt mit der neuen Laenge von vorn.</summary>
        Public Sub SetSlideshowIntervalSeconds(seconds As Integer)
            If _mainVm?.Settings Is Nothing Then Return
            _mainVm.Settings.ViewerSlideshowIntervalSeconds = seconds
            Dim applied = _mainVm.Settings.ViewerSlideshowIntervalSeconds
            _slideshowIntervalMs = Math.Max(1, applied) * 1000.0
            If _slideshowTimer IsNot Nothing Then
                _slideshowTimer.Interval = _slideshowIntervalMs
                RestartSlideshowCountdown()
            End If
            RaiseSlideshowIntervalChanged()
        End Sub

        Friend Sub RaiseSlideshowIntervalChanged()
            Me.RaisePropertyChanged(NameOf(SlideshowIntervalSeconds))
            Me.RaisePropertyChanged(NameOf(SlideshowIntervalText))
        End Sub

        Private Sub StepSlideshowInterval(longer As Boolean)
            Dim current = SlideshowIntervalSeconds
            Dim target = If(longer,
                            SlideshowIntervalSteps.Where(Function(s) s > current).DefaultIfEmpty(SlideshowIntervalSteps.Last()).First(),
                            SlideshowIntervalSteps.Where(Function(s) s < current).DefaultIfEmpty(SlideshowIntervalSteps.First()).Last())
            If target <> current Then SetSlideshowIntervalSeconds(target)
        End Sub

        ''' <summary>Die Zufallsreihenfolge der Diashow, dieselbe Einstellung wie in den
        ''' Einstellungen (ViewerSlideshowShuffle). Umschalten wirkt ab dem naechsten Bild:
        ''' AdvanceSlideshow liest sie bei jedem Schritt.</summary>
        Public Property IsSlideshowShuffle As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso _mainVm.Settings.ViewerSlideshowShuffle
            End Get
            Set(value As Boolean)
                If _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing OrElse _mainVm.Settings.ViewerSlideshowShuffle = value Then Return
                _mainVm.Settings.ViewerSlideshowShuffle = value
                Me.RaisePropertyChanged(NameOf(IsSlideshowShuffle))
            End Set
        End Property

        Public ReadOnly Property SlideshowButtonText As String
            Get
                Return If(_isSlideshowPlaying, "Stop", LocalizationService.T("Diashow"))
            End Get
        End Property

        Public ReadOnly Property IsRawFile As Boolean
            Get
                Return Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                       RawPreviewService.IsSupportedRaw(_currentImagePath)
            End Get
        End Property

        Public ReadOnly Property IsVideoFile As Boolean
            Get
                Return Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                       VideoPreviewService.IsSupportedVideo(_currentImagePath)
            End Get
        End Property

        ''' Ob die Inline-Videowiedergabe im Viewer verfügbar ist. Für den Viewer wird libmpv
        ''' verwendet; fehlt die Bibliothek, zeigt die View stattdessen einen Hinweis.
        Public ReadOnly Property IsVideoPlaybackAvailable As Boolean
            Get
                Return App.IsInlineVideoPlaybackAvailable AndAlso Not _videoPlaybackRuntimeFailed
            End Get
        End Property

        Public ReadOnly Property ShowVideoUnavailableNotice As Boolean
            Get
                Return IsVideoFile AndAlso Not IsVideoPlaybackAvailable
            End Get
        End Property

        Private _isVideoEnded As Boolean = False

        ''' Nach dem Videoende wird die native Ausgabefläche ausgeblendet. Sie behält sonst den zuletzt
        ''' gezeichneten Frame - ein X11-Fenster wird nicht von selbst geleert -, und da keine neuen
        ''' Frames mehr kommen, steht dieser Frame nach einem Vollbild-Wechsel in der alten Skalierung
        ''' im Bild. Ausgeblendet zerstört Avalonia das Kindfenster, und der schwarze Hintergrund des
        ''' VideoOverlay-Grids bleibt in der richtigen Größe zurück.
        Public ReadOnly Property ShowVideoSurface As Boolean
            Get
                Return IsVideoPlaybackAvailable AndAlso Not _isVideoEnded
            End Get
        End Property

        ''' <summary>Laesst sich das gezeigte Bild im Editor oeffnen? Nicht bei Video, SVG und den
        ''' Bildern aus Malprogrammen (.kra, .ora), die nur zum Ansehen da sind.</summary>
        Public ReadOnly Property CanEdit As Boolean
            Get
                Return Not IsVideoFile AndAlso ShownFileBelongsToCurrentItem AndAlso
                       Not SvgPreviewService.IsSupportedSvg(_currentImagePath) AndAlso
                       Not LayeredArchivePreviewService.IsSupportedLayeredArchive(_currentImagePath)
            End Get
        End Property

        Public Property IsVideoPlaying As Boolean
            Get
                Return _isVideoPlaying
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isVideoPlaying, value)
            End Set
        End Property

        Public Property VideoPositionSeconds As Double
            Get
                Return _videoPositionSeconds
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_videoPositionSeconds, value)
                Me.RaisePropertyChanged(NameOf(VideoTimeText))
            End Set
        End Property

        Public Property VideoDurationSeconds As Double
            Get
                Return _videoDurationSeconds
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_videoDurationSeconds, value)
                Me.RaisePropertyChanged(NameOf(VideoTimeText))
            End Set
        End Property

        Public Property IsVideoMuted As Boolean
            Get
                Return _isVideoMuted
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isVideoMuted, value)
                If _mediaPlayer IsNot Nothing Then _mediaPlayer.SetMuted(value)
            End Set
        End Property

        Public ReadOnly Property VideoTimeText As String
            Get
                Return $"{FormatSeconds(_videoPositionSeconds)} / {FormatSeconds(_videoDurationSeconds)}"
            End Get
        End Property

        Private Shared Function FormatSeconds(totalSeconds As Double) As String
            If totalSeconds < 0 OrElse Double.IsNaN(totalSeconds) OrElse Double.IsInfinity(totalSeconds) Then totalSeconds = 0
            Dim t = TimeSpan.FromSeconds(totalSeconds)
            If t.TotalHours >= 1 Then Return t.ToString("h\:mm\:ss")
            Return t.ToString("m\:ss")
        End Function

        Public ReadOnly Property PositionText As String
            Get
                If _folderPaths.Count = 0 Then Return ""
                Return $"{_currentIndex + 1} / {_folderPaths.Count}"
            End Get
        End Property

        Public ReadOnly Property CurrentFilmstripIndex As Integer
            Get
                Return _currentIndex
            End Get
        End Property

        Public ReadOnly Property ShowFilmstrip As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso _mainVm.Settings.ViewerShowFilmstrip
            End Get
        End Property

        Public ReadOnly Property ShowFilmstripItemBadges As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       _mainVm.Settings.FilmstripItemBadgesVisible
            End Get
        End Property

        ''' <summary>Die Pillen fuer behalten und verworfen oben auf den Kacheln des
        ''' Filmstreifens, genau wie an der Galeriekachel (eigene Einstellung, ab Werk an).</summary>
        Public ReadOnly Property ShowFilmstripPickBadge As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       _mainVm.Settings.FilmstripPickBadge
            End Get
        End Property

        ''' <summary>Das Zeichen "bearbeitet" auf den Kacheln des Filmstreifens.</summary>
        Public ReadOnly Property ShowFilmstripEditedBadge As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       _mainVm.Settings.FilmstripEditedBadgeVisible
            End Get
        End Property

        ''' <summary>Das gewählte Bild steht im Filmstreifen immer in der Mitte.</summary>
        Public ReadOnly Property FilmstripKeepSelectionCentered As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       _mainVm.Settings.FilmstripKeepSelectionCentered
            End Get
        End Property

        ''' <summary>Seite des Filmstreifens aus der Einstellung (FilmstripPlacement).</summary>
        Public ReadOnly Property FilmstripPosition As String
            Get
                If _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing Then Return FilmstripPlacement.PositionBottom
                Return _mainVm.Settings.ViewerFilmstripPosition
            End Get
        End Property

        ''' <summary>Seite des Filmstreifens im Vollbild und in der Diashow (eigene Einstellung).</summary>
        Public ReadOnly Property FullscreenFilmstripPosition As String
            Get
                If _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing Then Return FilmstripPlacement.PositionBottom
                Return _mainVm.Settings.FullscreenFilmstripPosition
            End Get
        End Property

        ''' <summary>Links oder rechts laeuft der Streifen senkrecht; die Kacheln stehen dann in der
        ''' festen Breite, damit eine breite Kachel nicht ueber den Streifen hinausragt.</summary>
        Public ReadOnly Property IsFilmstripVertical As Boolean
            Get
                Return FilmstripPlacement.IsVertical(If(_isFullscreenFilmstripShown, FullscreenFilmstripPosition, FilmstripPosition))
            End Get
        End Property

        Private _isFullscreenFilmstripShown As Boolean
        ''' <summary>Der Filmstreifen steht gerade im Vollbild (die Ansicht setzt das). Dann gilt fuer
        ''' Lage und Kacheln die Seite des Vollbilds, nicht die des Fensters.</summary>
        Public Property IsFullscreenFilmstripShown As Boolean
            Get
                Return _isFullscreenFilmstripShown
            End Get
            Set(value As Boolean)
                If _isFullscreenFilmstripShown = value Then Return
                Me.RaiseAndSetIfChanged(_isFullscreenFilmstripShown, value)
                Me.RaisePropertyChanged(NameOf(IsFilmstripVertical))
                Me.RaisePropertyChanged(NameOf(FilmstripTileMargin))
            End Set
        End Property

        ''' <summary>Aussenrand einer Filmstreifen-Kachel: der halbe eingestellte Abstand links und
        ''' rechts, oben und unten fest 5 wie im Stil der thumb-card (die Hoehe des Streifens steht).
        ''' Steht der Streifen seitlich, liegt der Abstand zwischen den Kacheln, also oben und unten.</summary>
        Public ReadOnly Property FilmstripTileMargin As Avalonia.Thickness
            Get
                Dim gap = If(_mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing,
                             _mainVm.Settings.FilmstripTileGap, 10)
                If IsFilmstripVertical Then Return New Avalonia.Thickness(5, gap / 2.0, 5, gap / 2.0)
                Return New Avalonia.Thickness(gap / 2.0, 5, gap / 2.0, 5)
            End Get
        End Property

        ''' <summary>Schalter aus den Einstellungen: Breite der Filmstreifen-Kachel nach dem
        ''' Seitenverhaeltnis des Bildes (FilmstripTileWidthConverter).</summary>
        Public ReadOnly Property FilmstripTilesKeepAspect As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       _mainVm.Settings.FilmstripTilesKeepAspect
            End Get
        End Property

        ''' <summary>Kachel des Filmstreifens ohne runde Ecken und ohne ruhenden Rahmen
        ''' (Einstellung). Der Akzentrahmen der Auswahl bleibt und wird nur eckig - im Filmstreifen
        ''' ist er sogar wichtiger als in der Galerie, weil er das AKTUELLE Bild zeigt.</summary>
        Public ReadOnly Property FilmstripTilesAreFlat As Boolean
            Get
                Return _mainVm IsNot Nothing AndAlso _mainVm.Settings IsNot Nothing AndAlso
                       Not _mainVm.Settings.FilmstripTileFrame
            End Get
        End Property

        ''' <summary>Die Ecken der Bildflaeche im Filmstreifen, passend zum Schalter darueber.</summary>
        Public ReadOnly Property FilmstripImageCornerRadius As Avalonia.CornerRadius
            Get
                Return If(FilmstripTilesAreFlat, New Avalonia.CornerRadius(0), New Avalonia.CornerRadius(6))
            End Get
        End Property

        ''' <summary>Der Knopf in der Fusszeile: das Mausrad hat ueber dem Bild des Betrachters keine
        ''' Wirkung. Ein eigener Stand je Ansicht, gemerkt in den Einstellungen (Services.ImageWheelLock).</summary>
        Public Property IsImageWheelDisabled As Boolean
            Get
                Return ImageWheelLock.IsViewerDisabled
            End Get
            Set(value As Boolean)
                If ImageWheelLock.IsViewerDisabled = value Then Return
                ImageWheelLock.IsViewerDisabled = value
                Me.RaisePropertyChanged()
            End Set
        End Property

        ''' <summary>Ob die Fusszeile sichtbar ist: die Leiste mit Bildangaben, Zoom und Bewertung.
        ''' NICHT der Filmstreifen darueber - der hat seinen eigenen Schalter und bleibt stehen.
        ''' Ausgeblendet bleiben Blaettern, Zoomen und Bewerten ueber Tastatur, Mausrad und
        ''' Kontextmenue erreichbar.</summary>
        Public ReadOnly Property ShowFooter As Boolean
            Get
                Return _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing OrElse
                       _mainVm.Settings.ViewerShowFooter
            End Get
        End Property

        ''' <summary>Ob der untere Rand ueberhaupt noch etwas zu zeigen hat. Der Rahmen traegt Linie
        ''' und Polsterung; blieben beide stehen, waere ein leerer Streifen zu sehen, obwohl nichts
        ''' mehr darin ist.</summary>
        Public ReadOnly Property IsBottomBarVisible As Boolean
            Get
                ' Der Streifen zaehlt nur, wenn er unten steht; oben und seitlich hat er seinen
                ' eigenen Rahmen ueber der Bildflaeche.
                Return (ShowFilmstrip AndAlso FilmstripPosition = FilmstripPlacement.PositionBottom) OrElse ShowFooter
            End Get
        End Property

        ' Commands
        Public ReadOnly Property PreviousCommand As ICommand
        Public ReadOnly Property NextCommand As ICommand
        Public ReadOnly Property PrintCommand As ICommand
        Public ReadOnly Property ZoomInCommand As ICommand
        Public ReadOnly Property ZoomOutCommand As ICommand
        Public ReadOnly Property ZoomFitCommand As ICommand
        Public ReadOnly Property ZoomActualCommand As ICommand
        Public ReadOnly Property EditCommand As ICommand
        Public ReadOnly Property ToggleInfoSidebarCommand As ICommand
        Public ReadOnly Property OpenTagSearchCommand As ICommand
        Public ReadOnly Property RotateLeftCommand As ICommand
        Public ReadOnly Property RotateRightCommand As ICommand
        Public ReadOnly Property FlipHorizontalCommand As ICommand
        Public ReadOnly Property BackToGalleryCommand As ICommand
        Public ReadOnly Property DeleteCurrentCommand As ICommand
        Public ReadOnly Property ResizeCurrentCommand As ICommand
        Public ReadOnly Property ToggleFullscreenCommand As ICommand
        Public ReadOnly Property TogglePinCommand As ICommand
        Public ReadOnly Property ApplyWatermarkCurrentCommand As ICommand
        Public ReadOnly Property ManageWatermarksCommand As ICommand

        ''' <summary>Wo das Kontextmenue zuletzt geoeffnet wurde und welche Elemente es meint.
        ''' Beides setzt die View, bevor sie oeffnet.</summary>
        Public Property ContextSite As MenuSite = MenuSite.ViewerFooter
        Public Property ContextItems As IList(Of ImageItem)
            Get
                Return _contextItems
            End Get
            Set(value As IList(Of ImageItem))
                _contextItems = value
                _openMenuFollowsShownItem = False
            End Set
        End Property
        Private _contextItems As IList(Of ImageItem) = New List(Of ImageItem)()

        ''' <summary>Die Eintraege des Kontextmenues. Wird bei jedem Oeffnen neu gelesen, damit
        ''' Aufrufort, Auswahl und Sprache ankommen - der Aufbau ist billig.</summary>
        Public ReadOnly Property ContextActions As IReadOnlyList(Of Object)
            Get
                Return ContextMenuBuilder.Build(ContextSite, ContextItems,
                                                isVirtual:=False, canPaste:=False,
                                                commands:=New MenuCommands With {
                                                    .NewImage = NewDocumentCommand,
                                                    .Fullscreen = ToggleFullscreenCommand,
                                                    .Adjust = EditCommand,
                                                    .PinImage = TogglePinCommand,
                                                    .Rename = RenameCurrentCommand,
                                                    .ResizeImage = ResizeCurrentCommand,
                                                    .ApplyWatermark = ApplyWatermarkCurrentCommand,
                                                    .ManageWatermarks = ManageWatermarksCommand,
                                                    .ApplyFilter = ApplyFilterCurrentCommand,
                                                    .CopyAdjustments = CopyAdjustmentsCurrentCommand,
                                                    .PasteAdjustments = PasteAdjustmentsCurrentCommand,
                                                    .PasteAdjustmentsWithChoice = PasteAdjustmentsWithChoiceCurrentCommand,
                                                    .SwitchVariant = SwitchVariantCurrentCommand,
                                                    .NewVariant = NewVariantCurrentCommand,
                                                    .NewVariantFromStartValues = NewVariantFromStartValuesCurrentCommand,
                                                    .RenameVariant = RenameVariantCurrentCommand,
                                                    .DeleteVariant = DeleteVariantCurrentCommand,
                                                    .ConvertTo = ConvertCurrentCommand,
                                                    .ExportTo = ExportCurrentCommand,
                                                    .Print = PrintCommand,
                                                    .RotateLeft = RotateLeftCommand,
                                                    .RotateRight = RotateRightCommand,
                                                    .Favorite = ToggleFavoriteCommand,
                                                    .Rating = SetRatingCommand,
                                                    .ColorLabel = SetColorLabelCommand,
                                                    .PickState = New DelegateCommand(Sub(p) SetPickStateFromMenu(p)),
                                                    .ShownPickState = AddressOf PickStateForOpenMenu,
                                                    .CopyPlace = CopyPlaceCommand,
                                                    .OpenPlaceInOsm = OpenPlaceInOsmCommand,
                                                    .PastePlace = PastePlaceCommand,
                                                    .SetPlace = SetPlaceCommand,
                                                    .SetPlaceFromTrack = SetPlaceFromTrackCommand,
                                                    .SetCopyright = SetCopyrightCommand,
                                                    .SetCaptureDate = SetCaptureDateCommand,
                                                    .SetDescription = SetDescriptionCommand,
                                                    .ImportMetadataToCatalog = ImportMetadataToCatalogCommand,
                                                    .WriteCatalogToFiles = WriteCatalogToFilesCommand,
                                                    .WriteKeywordsToFiles = WriteKeywordsToFilesCommand,
                                                    .WriteAiTagsToFiles = WriteAiTagsToFilesCommand,
                                                    .CompareMetadata = CompareMetadataCommand,
                                                    .ReanalyzeAiTags = ReanalyzeAiTagsCommand,
                                                    .RemoveAiTags = RemoveAiTagsCommand,
                                                    .ScanFaces = ScanFacesCommand,
                                                    .RemoveFaces = RemoveFacesCommand,
                                                    .RemovePlace = RemovePlaceCommand,
                                                    .RemoveMetadata = RemoveMetadataCommand,
                                                    .CopyPath = CopyPathCommand,
                                                    .ShowInFileManager = OpenFileManagerCommand,
                                                    .Download = MenuCommands.BrowserDownload(
                                                        Function() ContextItems.Where(AddressOf ContextMenuBuilder.IsDownloadable).Select(Function(i) i.FilePath)),
                                                    .OpenWith = OpenWithCommand,
                                                    .OpenWithPrograms = OpenWithService.ConfiguredPrograms(),
                                                    .Delete = DeleteCurrentCommand})
            End Get
        End Property

        Public Sub RefreshContextActions()
            Me.RaisePropertyChanged(NameOf(ContextActions))
        End Sub
        Public ReadOnly Property NewDocumentCommand As ICommand
        Public ReadOnly Property ConvertCurrentCommand As ICommand
        Public ReadOnly Property ExportCurrentCommand As ICommand
        Public ReadOnly Property ApplyFilterCurrentCommand As ICommand
        ''' <summary>Anpassungen des gezeigten Bildes kopieren und die kopierten darauf einfügen:
        ''' dieselbe Ablage und derselbe Ablauf wie in der Galerie, für das Bild auf der Bühne.</summary>
        Public ReadOnly Property CopyAdjustmentsCurrentCommand As ICommand
        Public ReadOnly Property PasteAdjustmentsCurrentCommand As ICommand
        ''' Die Ablage auf das gezeigte Bild einfuegen, vorher waehlen, welche Regler.
        Public ReadOnly Property PasteAdjustmentsWithChoiceCurrentCommand As ICommand
        ''' <summary>Die Varianten des gezeigten Bildes, über denselben Ablauf wie in der Galerie.</summary>
        Public ReadOnly Property SwitchVariantCurrentCommand As ICommand
        Public ReadOnly Property NewVariantCurrentCommand As ICommand
        Public ReadOnly Property NewVariantFromStartValuesCurrentCommand As ICommand
        Public ReadOnly Property RenameVariantCurrentCommand As ICommand
        Public ReadOnly Property DeleteVariantCurrentCommand As ICommand
        Public ReadOnly Property RenameCurrentCommand As ICommand
        Public ReadOnly Property CopyPathCommand As ICommand
        Public ReadOnly Property OpenFileManagerCommand As ICommand

        ''' <summary>"Öffnen mit": gibt die Originaldatei des gemeinten Bildes an das Programm mit
        ''' dieser Kennung - ohne Bearbeitungen, siehe OpenWithService.</summary>
        Public ReadOnly Property OpenWithCommand As ICommand = ReactiveCommand.Create(Of Object)(
            Sub(programId)
                Dim program = OpenWithService.FindProgram(If(programId, "").ToString())
                Dim path = TargetPath()
                If program Is Nothing OrElse String.IsNullOrWhiteSpace(path) Then Return
                If Not OpenWithService.Launch(program, {path}, "Viewer.OpenWith",
                                              Sub(code) Dispatcher.UIThread.Post(
                                                  Sub() StatusInfo = OpenWithService.EarlyExitMessage(program, code))) Then
                    StatusInfo = OpenWithService.LaunchFailureMessage(program)
                    Return
                End If
                ' Gestartet heisst nicht gelesen: ein Snap bekommt eine Datei auf der Speicherkarte nicht.
                Dim hint = OpenWithService.AccessHint(program, {path})
                If hint.Length > 0 Then StatusInfo = hint
            End Sub)

        ''' <summary>Das Untermenue "Metadaten" fuer das angezeigte Bild. Dieselben Ablaeufe wie in
        ''' der Galerie, nur auf einem Bild statt auf einer Auswahl.</summary>
        Public ReadOnly Property CopyPlaceCommand As ICommand
        Public ReadOnly Property OpenPlaceInOsmCommand As ICommand
        Public ReadOnly Property PastePlaceCommand As ICommand
        Public ReadOnly Property SetPlaceCommand As ICommand
        Public ReadOnly Property SetPlaceFromTrackCommand As ICommand
        Public ReadOnly Property SetCopyrightCommand As ICommand
        Public ReadOnly Property SetCaptureDateCommand As ICommand
        Public ReadOnly Property SetDescriptionCommand As ICommand
        Public ReadOnly Property ImportMetadataToCatalogCommand As ICommand
        Public ReadOnly Property WriteCatalogToFilesCommand As ICommand
        Public ReadOnly Property WriteKeywordsToFilesCommand As ICommand
        Public ReadOnly Property WriteAiTagsToFilesCommand As ICommand
        Public ReadOnly Property CompareMetadataCommand As ICommand
        Public ReadOnly Property ReanalyzeAiTagsCommand As ICommand
        Public ReadOnly Property RemoveAiTagsCommand As ICommand
        Public ReadOnly Property ScanFacesCommand As ICommand
        Public ReadOnly Property RemoveFacesCommand As ICommand
        Public ReadOnly Property RemovePlaceCommand As ICommand
        Public ReadOnly Property RemoveMetadataCommand As ICommand
        Public ReadOnly Property SetRatingCommand As ICommand
        Public ReadOnly Property ToggleFavoriteCommand As ICommand
        Public ReadOnly Property SetColorLabelCommand As ICommand
        Public ReadOnly Property ToggleSlideshowCommand As ICommand
        Public ReadOnly Property ToggleSlideshowShuffleCommand As ICommand
        Public ReadOnly Property FasterSlideshowCommand As ICommand
        Public ReadOnly Property SlowerSlideshowCommand As ICommand
        Public ReadOnly Property PlayPauseVideoCommand As ICommand
        Public ReadOnly Property SeekVideoCommand As ICommand
        Public ReadOnly Property ToggleVideoMuteCommand As ICommand

        Public Sub New(mainVm As IViewerHost)
            _mainVm = mainVm
            FilmstripItems = New BulkObservableCollection(Of ImageItem)()
            HookFaceFrameSources()

            _navDebouncer = New FilmstripNavigationDebouncer(wrapAround:=True,
                                                               getCurrentIndex:=Function() _currentIndex,
                                                               getCount:=Function() _folderPaths.Count,
                                                               commit:=AddressOf CommitNavigateAsync,
                                                               getGapIndex:=AddressOf RejectedGapIndex)

            ' In einer gemischten Diashow folgen Weiter und Zurueck deren Reihenfolge; sonst der Reihe
            ' nach (NavigateNextInSlideshowOrder).
            PreviousCommand = ReactiveCommand.Create(Sub() NavigatePreviousInSlideshowOrder())
            NextCommand = ReactiveCommand.Create(Sub() NavigateNextInSlideshowOrder())
            ' Parameterlos: an ein ReactiveCommand.Create(Of T) gebundene Tastenkürzel wären mit
            ' Execute(Nothing) ein stiller No-Op.
            PrintCommand = ReactiveCommand.Create(Sub() PrintCurrent())
            ZoomInCommand = ReactiveCommand.Create(Sub() ZoomIn())
            ZoomOutCommand = ReactiveCommand.Create(Sub() ZoomOut())
            ZoomFitCommand = ReactiveCommand.Create(Sub()
                                                        ActiveZoomPreset = ZoomPresetMode.Fit
                                                        IsFitToWindow = True
                                                        UpdateFitZoom()
                                                    End Sub)
            ZoomActualCommand = ReactiveCommand.Create(Sub()
                                                           ' Um die Mitte, siehe CenteredZoomRequested: aus
                                                           ' dem Einpassen heraus ist das die Bildmitte.
                                                           ' Nur Z bei sichtbaren Fokusfeldern und
                                                           ' der Doppelklick geben stattdessen eine
                                                           ' Stelle im Bild mit.
                                                           Dim anchor As EventArgs = _pendingZoomAnchor
                                                           _pendingZoomAnchor = Nothing
                                                           RaiseEvent CenteredZoomRequested(Me, If(anchor, EventArgs.Empty))
                                                           ActiveZoomPreset = ZoomPresetMode.Actual
                                                           IsFitToWindow = False
                                                           ZoomLevel = 1.0
                                                       End Sub)
            EditCommand = ReactiveCommand.CreateFromTask(Function() OpenCurrentInEditorAsync())
            ToggleFullscreenInfoCommand = ReactiveCommand.Create(AddressOf ToggleFullscreenInfo)
            ToggleInfoSidebarCommand = ReactiveCommand.Create(Sub()
                                                                   ' Im Vollbild schalten I und STRG+I das Panel dort,
                                                                   ' nicht die Leiste des Fensters.
                                                                   If IsFullscreenMode Then
                                                                       ToggleFullscreenInfo()
                                                                       Return
                                                                   End If
                                                                   If _mainVm Is Nothing OrElse _mainVm.Settings Is Nothing Then Return
                                                                   _mainVm.Settings.ViewerInfoSidebarExpanded = Not _mainVm.Settings.ViewerInfoSidebarExpanded
                                                                   Me.RaisePropertyChanged(NameOf(IsInfoSidebarVisible))
                                                                   ' Das Panel muss es auch wissen: die Leiste bindet ihre
                                                                   ' Innenteile an SEINEN Zustand, nicht an den des Betrachters.
                                                                   InfoPanel.IsInfoSidebarVisible = IsInfoSidebarVisible
                                                                   If IsInfoSidebarVisible Then EnsureHistogramLoaded()
                                                               End Sub)
            SetUpInfoPanel()
            OpenTagSearchCommand = ReactiveCommand.Create(Of String)(Sub(tag) _mainVm?.OpenTagSearchInGallery(tag))
            RotateLeftCommand = ReactiveCommand.Create(Sub()
                                                           If ShownFileBelongsToCurrentItem AndAlso Not _isCropping Then RotationAngle = RotationAngle - 90
                                                       End Sub)
            RotateRightCommand = ReactiveCommand.Create(Sub()
                                                            If ShownFileBelongsToCurrentItem AndAlso Not _isCropping Then RotationAngle = RotationAngle + 90
                                                        End Sub)
            FlipHorizontalCommand = ReactiveCommand.Create(Sub()
                                                               If Not _isCropping Then ScaleX = ScaleX * -1
                                                           End Sub)
            SetUpCropCommands()
            BackToGalleryCommand = ReactiveCommand.Create(Sub() _mainVm.BackToGallery(CurrentItemPath))
            DeleteCurrentCommand = ReactiveCommand.Create(Sub() DeleteCurrent())
            ' CreateFromTask: der Befehl bleibt bis zum Ende des Laufs gesperrt (siehe ResizeCurrentAsync).
            ResizeCurrentCommand = ReactiveCommand.CreateFromTask(Function() ResizeCurrentAsync())
            ToggleFullscreenCommand = ReactiveCommand.Create(Sub() _mainVm?.ToggleFullscreen())
            TogglePinCommand = ReactiveCommand.Create(Sub() TogglePin())
            ManageWatermarksCommand = ReactiveCommand.Create(Sub() _mainVm?.ShowWatermarkManager())
            ApplyWatermarkCurrentCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.ApplyWatermarkToImageItems(i)))
            NewDocumentCommand = ReactiveCommand.Create(Sub() _mainVm?.ShowNewDocumentDialog())
            ConvertCurrentCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.ConvertImageItems(i)))
            ExportCurrentCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.ExportImageItems(i)))
            ApplyFilterCurrentCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.ApplyFilterToImageItems(i)))
            CopyAdjustmentsCurrentCommand = ReactiveCommand.CreateFromTask(Function() CopyAdjustmentsCurrentAsync())
            PasteAdjustmentsCurrentCommand = ReactiveCommand.CreateFromTask(Function() PasteAdjustmentsCurrentAsync())
            PasteAdjustmentsWithChoiceCurrentCommand = ReactiveCommand.CreateFromTask(Function() PasteAdjustmentsCurrentAsync(chooseEntries:=True))
            SwitchVariantCurrentCommand = ReactiveCommand.Create(Of Object)(Sub(parameter) ShowVariant(TryCast(parameter, String)))
            NewVariantCurrentCommand = ReactiveCommand.CreateFromTask(Function() ChangeVariantCurrentAsync(GalleryViewModel.VariantAction.AddFromCurrent))
            NewVariantFromStartValuesCurrentCommand = ReactiveCommand.CreateFromTask(Function() ChangeVariantCurrentAsync(GalleryViewModel.VariantAction.AddFromStartValues))
            RenameVariantCurrentCommand = ReactiveCommand.CreateFromTask(Function() ChangeVariantCurrentAsync(GalleryViewModel.VariantAction.Rename))
            DeleteVariantCurrentCommand = ReactiveCommand.CreateFromTask(Function() ChangeVariantCurrentAsync(GalleryViewModel.VariantAction.Delete))
            RenameCurrentCommand = ReactiveCommand.Create(Sub() RenameCurrent())
            ' Metadaten: dieselben Ablaeufe wie in der Galerie, angewandt auf das angezeigte Bild.
            ' Die schreibenden bleiben als CreateFromTask bis zum Ende gesperrt.
            CopyPlaceCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.CopyPlaceFromImageItems(i)))
            OpenPlaceInOsmCommand = ReactiveCommand.Create(Sub() WithCurrentImage(Sub(g, i) g.OpenPlaceInOsmForImageItems(i)))
            PastePlaceCommand = ReactiveCommand.Create(Sub()
                                                           WithCurrentImage(Sub(g, i) g.PastePlaceToImageItems(i), wholeShot:=True)
                                                           AfterPlaceChanged()
                                                       End Sub)
            SetPlaceCommand = ReactiveCommand.CreateFromTask(Function() SetPlaceCurrentAsync())
            SetPlaceFromTrackCommand = ReactiveCommand.CreateFromTask(Function() SetPlaceFromTrackCurrentAsync())
            SetCopyrightCommand = ReactiveCommand.CreateFromTask(Function() SetCopyrightCurrentAsync())
            SetCaptureDateCommand = ReactiveCommand.CreateFromTask(Function() SetCaptureDateCurrentAsync())
            SetDescriptionCommand = ReactiveCommand.CreateFromTask(Function() SetDescriptionCurrentAsync())
            ImportMetadataToCatalogCommand = ReactiveCommand.CreateFromTask(Function() TransferCatalogCurrentAsync(toCatalog:=True))
            WriteCatalogToFilesCommand = ReactiveCommand.CreateFromTask(Function() TransferCatalogCurrentAsync(toCatalog:=False))
            WriteKeywordsToFilesCommand = ReactiveCommand.CreateFromTask(Function() WriteKeywordsToFilesCurrentAsync(aiWords:=False))
            WriteAiTagsToFilesCommand = ReactiveCommand.CreateFromTask(Function() WriteKeywordsToFilesCurrentAsync(aiWords:=True))
            CompareMetadataCommand = ReactiveCommand.CreateFromTask(Function() CompareMetadataCurrentAsync())
            ReanalyzeAiTagsCommand = ReactiveCommand.CreateFromTask(Function() ReanalyzeAiTagsCurrentAsync())
            RemoveAiTagsCommand = ReactiveCommand.CreateFromTask(Function() RemoveAiTagsCurrentAsync())
            ScanFacesCommand = ReactiveCommand.CreateFromTask(Function() ScanFacesCurrentAsync())
            RemoveFacesCommand = ReactiveCommand.CreateFromTask(Function() RemoveFacesCurrentAsync())
            RemovePlaceCommand = ReactiveCommand.CreateFromTask(Function() RemovePlaceCurrentAsync())
            RemoveMetadataCommand = ReactiveCommand.CreateFromTask(Function() RemoveMetadataCurrentAsync())
            CopyPathCommand = ReactiveCommand.Create(Sub() CopyToClipboard())
            OpenFileManagerCommand = ReactiveCommand.Create(Sub() OpenInFileManager())
            ' Dieselben drei Befehle bedienen das Kontextmenue und die Fusszeile. Sie wirken auf das
            ' Panel, damit Leiste und Menue denselben Stand zeigen - vorher lagen die Werte zweimal.
            ' Weiter zum naechsten Bild (AdvanceAfterMark) nur, wenn eine Bewertung gesetzt wurde:
            ' dieselbe Ziffer noch einmal nimmt sie weg, und wer korrigiert, will auf dem Bild bleiben.
            SetRatingCommand = ReactiveCommand.Create(Of String)(Sub(r)
                                                                     Dim v As Integer
                                                                     If Not Integer.TryParse(r, v) Then Return
                                                                     Dim newValue = If(InfoPanel.Rating = v, 0, v)
                                                                     InfoPanel.Rating = newValue
                                                                     If newValue > 0 Then AdvanceAfterMark()
                                                                 End Sub)
            ToggleFavoriteCommand = ReactiveCommand.Create(Sub() InfoPanel.IsFavorite = Not InfoPanel.IsFavorite)
            ' Gleiche Farbe erneut = Etikett entfernen (wie im Galerie-Kontextmenü).
            SetColorLabelCommand = ReactiveCommand.Create(Of String)(
                Sub(hex) InfoPanel.ColorLabel = If(String.Equals(InfoPanel.ColorLabel, If(hex, ""), StringComparison.OrdinalIgnoreCase), "", If(hex, "")))
            ToggleSlideshowCommand = ReactiveCommand.Create(Sub()
                                                                If _isSlideshowPlaying Then
                                                                    PauseSlideshow()
                                                                Else
                                                                    StartSlideshow()
                                                                End If
                                                            End Sub)
            ToggleSlideshowShuffleCommand = ReactiveCommand.Create(Sub() IsSlideshowShuffle = Not IsSlideshowShuffle)
            TogglePickedCommand = ReactiveCommand.Create(Sub() TogglePickState(1))
            ToggleRejectedCommand = ReactiveCommand.Create(Sub() TogglePickState(-1))
            FasterSlideshowCommand = ReactiveCommand.Create(Sub() StepSlideshowInterval(longer:=False))
            SlowerSlideshowCommand = ReactiveCommand.Create(Sub() StepSlideshowInterval(longer:=True))
            PlayPauseVideoCommand = ReactiveCommand.Create(Sub() ToggleVideoPlayPause())
            SeekVideoCommand = ReactiveCommand.Create(Of Double)(Sub(seconds) SeekVideo(seconds))
            ToggleVideoMuteCommand = ReactiveCommand.Create(Sub() IsVideoMuted = Not IsVideoMuted)
        End Sub

        ''' <summary>Haengt das Panel an den Betrachter.
        '''
        ''' Zwei Dinge gehoeren dem Besitzer, nicht dem Panel: WIE eine Aenderung dauerhaft wird
        ''' (hier je nach Sitzung an den Immich-Server oder in den Katalog, und beim Server
        ''' zusaetzlich ins Sitzungs-Element, sonst springt der Wert beim Zuruecknavigieren) und
        ''' WOHER die Aufnahmedaten kommen (siehe OwnerLoadsDetails).</summary>
        Private Sub SetUpInfoPanel()
            InfoPanel.OwnerLoadsDetails = True
            InfoPanel.IsInfoSidebarVisible = IsInfoSidebarVisible
            InfoPanel.OpenTagSearch = Sub(tag) _mainVm?.OpenTagSearchInGallery(tag)
            InfoPanel.NavigateImage = Sub(delta)
                                          If delta > 0 Then NavigateNext() Else NavigatePrevious()
                                      End Sub
            ' Gesicht von Hand markieren: aufgezogen wird hier im Bild.
            InfoPanel.BeginMarkFace = Sub() BeginFaceMarking()
            AddHandler InfoPanel.PropertyChanged,
                Sub(sender, e)
                    If e.PropertyName = NameOf(InfoPanel.Rating) OrElse
                       e.PropertyName = NameOf(InfoPanel.IsFavorite) OrElse
                       e.PropertyName = NameOf(InfoPanel.ColorLabel) Then
                        SyncCurrentFilmstripItemBadges()
                    End If
                End Sub
            ' Wechselt die Darstellung (Histogramm, Waveform, Parade), muss das Bild neu entstehen.
            ' Der Merker wird zurueckgesetzt, weil der Nachladeweg sonst meint, er sei fertig.
            InfoPanel.ScopeRefresh = Sub()
                                         _histogramLoadedForPath = ""
                                         EnsureHistogramLoaded()
                                     End Sub

            InfoPanel.PersistRating = Sub(items, value)
                                     Me.RaisePropertyChanged(NameOf(RatingText))
                                     If _isImmichSession AndAlso Not String.IsNullOrEmpty(_currentImmichAssetId) Then
                                         ' Den BISHERIGEN Wert festhalten, bevor er ueberschrieben
                                         ' wird: die Ruecknahme laese ihn sonst schon in der neuen
                                         ' Fassung und setzte auf denselben Wert zurueck, also auf
                                         ' nichts. Nothing heisst "nicht bekannt" - dann bleibt es
                                         ' bei der Meldung, ohne die Sterne zu verstellen.
                                         Dim previous As Integer? = Nothing
                                         ' Das Sitzungs-Element mitschreiben: LoadImmichAt liest beim
                                         ' Zuruecknavigieren aus dem Meta, sonst steht dort der alte Wert.
                                         If _currentIndex >= 0 AndAlso _currentIndex < _immichSessionItems.Count Then
                                             previous = _immichSessionItems(_currentIndex).Rating
                                             _immichSessionItems(_currentIndex).Rating = value
                                         End If
                                         Dim ignored = SetImmichRatingAsync(_currentImmichAssetId, value, _currentIndex, previous)
                                     ElseIf Not String.IsNullOrEmpty(_currentImagePath) Then
                                         Dim targets = CatalogTargets()
                                         CatalogInputQueue.RunBehind(
                                             Sub()
                                                 For Each target In targets
                                                     LibraryService.Instance.SetRating(target, value, syncToXmp:=True)
                                                 Next
                                                 ' Im Vergleich stehen die Sterne auch AUF dem Feld.
                                                 If _isCompareMode Then LoadCompareMarkers()
                                             End Sub)
                                     End If
                                 End Sub

            InfoPanel.PersistFavorite = Sub(items, value)
                                       If _isImmichSession AndAlso Not String.IsNullOrEmpty(_currentImmichAssetId) Then
                                           If _currentIndex >= 0 AndAlso _currentIndex < _immichSessionItems.Count Then
                                               _immichSessionItems(_currentIndex).IsFavorite = value
                                           End If
                                           Dim ignored = SetImmichFavoriteAsync(_currentImmichAssetId, value, _currentIndex)
                                       ElseIf CurrentNextcloudItem() IsNot Nothing Then
                                           ' Nextcloud kennt den Favoriten als Eigenschaft AN DER DATEI.
                                           ' Ohne diesen Zweig landete er im lokalen Katalog unter dem
                                           ' Temp-Pfad der geholten Kopie - und war beim nächsten
                                           ' Öffnen weg.
                                           Dim item = CurrentNextcloudItem()
                                           item.IsFavorite = value
                                           Dim ignored = SetNextcloudFavoriteAsync(item, value)
                                       ElseIf Not String.IsNullOrEmpty(_currentImagePath) Then
                                           Dim targets = CatalogTargets()
                                           CatalogInputQueue.RunBehind(
                                               Sub()
                                                   For Each target In targets
                                                       LibraryService.Instance.SetFavorite(target, value)
                                                   Next
                                                   If _isCompareMode Then LoadCompareMarkers()
                                               End Sub)
                                       End If
                                   End Sub

            InfoPanel.PersistPickState = Sub(items, value) SetPickStateOf(items, value, advance:=False)

            InfoPanel.PersistColorLabel = Sub(items, value)
                                         RaiseFooterColorLabelState()
                                         If _isImmichSession Then
                                             If _currentIndex >= 0 AndAlso _currentIndex < _immichSessionItems.Count Then
                                                 Dim meta = _immichSessionItems(_currentIndex)
                                                 meta.ColorLabel = value
                                                 LibraryService.Instance.SetColorLabelForMany({meta.FilePath}, value)
                                             End If
                                         ElseIf Not String.IsNullOrEmpty(_currentImagePath) Then
                                             Dim targets = CatalogTargets()
                                             CatalogInputQueue.RunBehind(
                                                 Sub()
                                                     LibraryService.Instance.SetColorLabelForMany(targets, value, syncToXmp:=True)
                                                     If _isCompareMode Then LoadCompareMarkers()
                                                 End Sub)
                                         End If
                                     End Sub

            ' Gezielt DAS EINE Stichwort setzen oder entfernen, auf dem Server wie im Katalog: der
            ' angezeigten Liste koennen Woerter fehlen, die gerade aus der Datei uebernommen wurden.
            InfoPanel.PersistTag = Sub(items, tag, gesetzt)
                                  If _isImmichSession AndAlso Not String.IsNullOrEmpty(_currentImmichAssetId) Then
                                      Dim ignored = SetServerTagAsync(tag, gesetzt, immich:=True)
                                  ElseIf CurrentNextcloudFileId() IsNot Nothing Then
                                      ' Auf diesem Server sind Stichwoerter System-Tags des Kerns.
                                      ' Ohne diesen Zweig liefe das Schreiben in den lokalen Katalog
                                      ' unter dem TEMP-Pfad der geholten Kopie - also ins Leere.
                                      Dim ignored = SetServerTagAsync(tag, gesetzt, immich:=False)
                                  ElseIf Not String.IsNullOrEmpty(_currentImagePath) Then
                                      Dim targets = CatalogTargets()
                                      Dim shown = CurrentItemPath
                                      Dim shownTags = InfoPanel.Tags.ToList()
                                      CatalogInputQueue.RunBehind(
                                          Sub()
                                              For Each target In targets
                                                  ' Die gezeigte Liste beschreibt nur das gezeigte Bild.
                                                  LibraryService.Instance.ChangeTag(target, tag, gesetzt,
                                                                                    If(PathIdentity.AreSame(target, shown), shownTags, Nothing))
                                              Next
                                          End Sub)
                                  End If
                              End Sub
        End Sub

        ''' <summary>Die Dateikennung des gerade gezeigten Bildes, wenn es von Nextcloud stammt -
        ''' sonst Nothing. In einer Serversitzung traegt das Element seine Herkunft selbst; ohne diese
        ''' Frage liefe jeder Schreibweg in den Immich-Zweig oder in den lokalen Katalog.</summary>
        Private Function CurrentNextcloudFileId() As String
            Return CurrentNextcloudItem()?.NextcloudFileId
        End Function

        ' ── Wer darf zuruecknehmen: nur der LETZTE Schreibvorgang DIESES Bildes ──
        '
        ' Drei Klicks auf die Sterne (3, 4, 5) sind drei Anfragen, und sie kommen nicht
        ' zwangslaeufig in der Reihenfolge zurueck, in der sie losgeschickt wurden. Nimmt eine
        ' spaet eintreffende, fehlgeschlagene ERSTE Anfrage die Anzeige auf ihren alten Stand
        ' zurueck, steht dort die 3, waehrend der Server die 5 hat, die inzwischen angekommen ist.
        '
        ' Deshalb zieht jeder Schreibvorgang eine Nummer und darf nur zuruecknehmen, wenn er noch
        ' der letzte ist. Gezaehlt wird JE BILD UND JE ANGABE:
        '
        ' - je ANGABE, weil Bewertung und Favorit voneinander unabhaengig sind und einander nicht
        '   fuer ueberholt erklaeren duerfen;
        ' - je BILD, weil eine einzige Zahl fuer alle Bilder den Fehlschlag am vorigen Bild
        '   verschluckt, sobald am naechsten geschrieben wurde. Dessen Sitzungs-Element behielte
        '   dann den Wert, den der Server nie angenommen hat, und beim Zurueckblaettern staende er
        '   wieder da.
        '
        ' Die Tabellen wachsen mit der Zahl der BERUEHRTEN Bilder einer Sitzung, je Eintrag eine
        ' Zahl - das faellt neben den Vorschaubildern nicht ins Gewicht.
        Private ReadOnly _ratingWriteRuns As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
        Private ReadOnly _favoriteWriteRuns As New Dictionary(Of String, Integer)(StringComparer.Ordinal)

        ''' <summary>Die naechste Nummer fuer dieses Bild und diese Angabe.</summary>
        Private Shared Function NextWriteRun(runs As Dictionary(Of String, Integer), key As String) As Integer
            Dim wanted = If(key, "")
            Dim current = 0
            runs.TryGetValue(wanted, current)
            current += 1
            runs(wanted) = current
            Return current
        End Function

        ''' <summary>Ist dieser Schreibvorgang noch der letzte fuer sein Bild und seine Angabe?</summary>
        Private Shared Function IsLatestWriteRun(runs As Dictionary(Of String, Integer), key As String, run As Integer) As Boolean
            Dim current = 0
            runs.TryGetValue(If(key, ""), current)
            Return current = run
        End Function

        ''' <summary>Setzt den Favoriten auf dem Nextcloud-Server. Der Weg braucht den Pfad im
        ''' Dateibaum; steht er am Element noch nicht, wird er hier nachgeholt. Schlägt es fehl,
        ''' bleibt die Anzeige nicht auf einem Stand stehen, den der Server nicht kennt.</summary>
        Private Async Function SetNextcloudFavoriteAsync(item As ImageItem, value As Boolean) As Task
            Dim run = NextWriteRun(_favoriteWriteRuns, item.NextcloudFileId)
            Try
                Dim pathInTree = item.NextcloudPath
                If String.IsNullOrEmpty(pathInTree) Then
                    Dim info = Await NextcloudService.GetInfoAsync(item.NextcloudFileId)
                    If info IsNot Nothing Then
                        item.ApplyNextcloudMetadata(info)
                        pathInTree = item.NextcloudPath
                    End If
                End If
                If String.IsNullOrEmpty(pathInTree) OrElse Not Await NextcloudService.SetFavoriteAsync(pathInTree, value) Then
                    ' Ein spaeter Fehlschlag darf einen inzwischen gelungenen Klick nicht umwerfen.
                    If Not IsLatestWriteRun(_favoriteWriteRuns, item.NextcloudFileId, run) Then Return
                    ' ZURUECKNEHMEN, OHNE ZU SCHREIBEN. Der Setter des Panels ruft IMMER den
                    ' Speicherweg - eine Ruecknahme ueber ihn loeste sofort die Gegenanfrage aus,
                    ' und schluege auch die fehl, pendelte der Wert endlos zwischen den beiden hin
                    ' und her. Schlimmer noch bei einer Zeitueberschreitung: die zweite Anfrage
                    ' naehme eine Aenderung zurueck, die der Server doch angenommen hat.
                    item.IsFavorite = Not value
                    InfoPanel.ApplyOwnedState(InfoPanel.Rating, Not value, InfoPanel.ColorLabel)
                    StatusInfo = If(String.IsNullOrEmpty(NextcloudService.LastError),
                                    LocalizationService.T("Favorit konnte nicht gespeichert werden"), NextcloudService.LastError)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.NextcloudFavorite", ex)
            End Try
        End Function

        ''' <summary>Bewertung an Immich schreiben - und die Anzeige zuruecknehmen, wenn der Server
        ''' sie nicht annimmt.
        '''
        ''' Vorher lief der Aufruf als <c>Dim ignored = …Async(…)</c> ins Nichts: die Sterne standen
        ''' danach da, als waeren sie gespeichert, und ein Serverfehler blieb unsichtbar. Beim
        ''' Nextcloud-Favoriten war derselbe Weg schon abgesichert (siehe oben), hier nicht.
        '''
        ''' Zurueckgenommen wird nur, wenn dieser Schreibvorgang noch der letzte fuer DIESES Bild ist
        ''' (siehe <see cref="_ratingWriteRuns"/>), und die ANZEIGE nur dann, wenn das Bild auch noch
        ''' zu sehen ist - die Antwort kann nach einem Blaettern eintreffen. Das Sitzungs-Element
        ''' gehoert dagegen dem Bild und wird auch dann geradegerueckt, wenn man weitergeblaettert
        ''' hat: sonst staende beim Zurueckblaettern ein Wert, den der Server nie bekommen hat.</summary>
        ''' <param name="previous">Der Wert VOR der Aenderung, vom Aufrufer festgehalten. Hier
        ''' nachzulesen ginge nicht: der Aufrufer hat das Sitzungs-Element zu dem Zeitpunkt schon auf
        ''' den neuen Wert gesetzt, und die Ruecknahme setzte damit auf sich selbst zurueck.
        ''' Nothing heisst "nicht bekannt" - dann bleibt es bei der Meldung.</param>
        Private Async Function SetImmichRatingAsync(assetId As String, value As Integer, index As Integer,
                                                    previous As Integer?) As Task
            Dim run = NextWriteRun(_ratingWriteRuns, assetId)
            Try
                If Await ImmichService.SetRatingAsync(assetId, value) Then Return
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.ImmichRating", ex)
            End Try
            ' Ueberholt: fuer DIESES Bild ist inzwischen eine neuere Bewertung unterwegs oder schon
            ' angekommen. Die haelt ihren eigenen alten Stand fest und raeumt selbst auf, wenn sie
            ' scheitert.
            If Not IsLatestWriteRun(_ratingWriteRuns, assetId, run) Then
                DiagnosticLogService.LogAlways("Viewer.ImmichRating",
                    $"Fehlschlag von Lauf {run} verworfen - fuer dieses Bild ist ein neuerer unterwegs")
                Return
            End If
            If previous.HasValue AndAlso index >= 0 AndAlso index < _immichSessionItems.Count Then
                _immichSessionItems(index).Rating = previous.Value
            End If
            If Not String.Equals(assetId, _currentImmichAssetId, StringComparison.Ordinal) Then Return
            ' ZURUECKNEHMEN, OHNE ZU SCHREIBEN - siehe SetNextcloudFavoriteAsync.
            If previous.HasValue Then
                InfoPanel.ApplyOwnedState(previous.Value, InfoPanel.IsFavorite, InfoPanel.ColorLabel)
                Me.RaisePropertyChanged(NameOf(RatingText))
            End If
            StatusInfo = If(String.IsNullOrEmpty(ImmichService.LastError),
                            LocalizationService.T("Bewertung konnte nicht gespeichert werden"), ImmichService.LastError)
        End Function

        ''' <summary>Favorit an Immich schreiben, mit derselben Ruecknahme wie bei der
        ''' Bewertung - und derselben Frage, ob dieser Schreibvorgang noch der letzte ist.</summary>
        Private Async Function SetImmichFavoriteAsync(assetId As String, value As Boolean, index As Integer) As Task
            Dim run = NextWriteRun(_favoriteWriteRuns, assetId)
            Try
                If Await ImmichService.SetFavoriteAsync(assetId, value) Then Return
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.ImmichFavorite", ex)
            End Try
            If Not IsLatestWriteRun(_favoriteWriteRuns, assetId, run) Then
                DiagnosticLogService.LogAlways("Viewer.ImmichFavorite",
                    $"Fehlschlag von Lauf {run} verworfen - fuer dieses Bild ist ein neuerer unterwegs")
                Return
            End If
            If index >= 0 AndAlso index < _immichSessionItems.Count Then _immichSessionItems(index).IsFavorite = Not value
            If Not String.Equals(assetId, _currentImmichAssetId, StringComparison.Ordinal) Then Return
            InfoPanel.ApplyOwnedState(InfoPanel.Rating, Not value, InfoPanel.ColorLabel)
            StatusInfo = If(String.IsNullOrEmpty(ImmichService.LastError),
                            LocalizationService.T("Favorit konnte nicht gespeichert werden"), ImmichService.LastError)
        End Function

        ''' <summary>Ein Stichwort auf dem Server setzen oder entfernen. Schlaegt es fehl, verschwindet
        ''' es wieder aus der angezeigten Liste - stehen zu bleiben hiesse, dem Nutzer ein Stichwort
        ''' zu zeigen, das der Server nicht kennt.
        '''
        ''' Das ZIEL wird beim Eintritt festgehalten und danach gegen das gerade gezeigte Bild
        ''' geprueft: die Antwort kann nach einem Blaettern eintreffen, und eine Ruecknahme an der
        ''' dann sichtbaren Liste naehme dem NAECHSTEN Bild ein Stichwort weg oder haengte ihm eines
        ''' an - dieselbe Falle wie bei Bewertung und Favorit.</summary>
        Private Async Function SetServerTagAsync(tag As String, add As Boolean, immich As Boolean) As Task
            Dim assetId = _currentImmichAssetId
            Dim fileId = CurrentNextcloudFileId()
            Dim ok = False
            Dim lastError As String = Nothing
            Try
                If immich Then
                    ok = If(add,
                            Await ImmichService.AddTagToAssetAsync(assetId, tag),
                            Await ImmichService.RemoveTagFromAssetAsync(assetId, tag))
                    lastError = ImmichService.LastError
                Else
                    ok = If(add,
                            Await NextcloudService.AddTagAsync(fileId, tag),
                            Await NextcloudService.RemoveTagAsync(fileId, tag))
                    lastError = NextcloudService.LastError
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.ServerTag", ex)
            End Try
            If ok Then Return

            ' Steht inzwischen ein anderes Bild da, gehoert weder die Ruecknahme noch die Meldung
            ' hierher. Das Stichwort bleibt dann am gewechselten Bild falsch angezeigt, bis es neu
            ' geladen wird - besser, als am naechsten Bild etwas zu verstellen.
            Dim stillCurrent = If(immich,
                                  String.Equals(assetId, _currentImmichAssetId, StringComparison.Ordinal),
                                  String.Equals(fileId, CurrentNextcloudFileId(), StringComparison.Ordinal))
            If Not stillCurrent Then
                DiagnosticLogService.LogAlways("Viewer.ServerTag",
                    $"Fehlschlag traf ein anderes Bild als das jetzt gezeigte - Stichwort '{tag}' bleibt stehen")
                Return
            End If

            ' Und zeigt die Liste die eigene Aenderung gar nicht mehr, hat sie jemand inzwischen
            ' wieder umgedreht - dann gehoert die Ruecknahme dem NEUEREN Vorgang, nicht diesem.
            ' Bei Stichwoertern braucht es dafuer keine Nummer wie bei Bewertung und Favorit: der
            ' Zustand sagt es selbst, und zwei verschiedene Stichwoerter duerfen nebeneinander
            ' unterwegs sein, ohne sich gegenseitig fuer ueberholt zu erklaeren.
            Dim wanted = InfoPanel.Tags.ToList()
            Dim shown = wanted.Any(Function(t) String.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
            If shown <> add Then
                DiagnosticLogService.LogAlways("Viewer.ServerTag",
                    $"Fehlschlag verworfen - Stichwort '{tag}' steht inzwischen anders")
                Return
            End If

            ' Die Liste zurueckdrehen, ohne den Speicherweg erneut anzustossen (ApplyOwnedTags).
            If add Then
                wanted.RemoveAll(Function(t) String.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
            Else
                wanted.Add(tag)
            End If
            InfoPanel.ApplyOwnedTags(wanted)
            StatusInfo = If(String.IsNullOrEmpty(lastError),
                            LocalizationService.T("Stichwort konnte nicht geschrieben werden"), lastError)
        End Function

        ''' <summary>Das gerade gezeigte Element, wenn es von Nextcloud stammt - sonst Nothing.
        '''
        ''' EINE Frage für alle Wege, die die Quelle unterscheiden müssen. Ohne sie liefen Favorit,
        ''' Löschen und der Weg in den Editor allesamt in den Immich-Zweig: dort ist die Asset-Kennung
        ''' leer, und die Aktion endete wortlos.</summary>
        Private Function CurrentNextcloudItem() As ImageItem
            If Not _isImmichSession Then Return Nothing
            If _currentIndex < 0 OrElse _currentIndex >= _immichSessionItems.Count Then Return Nothing
            Dim item = _immichSessionItems(_currentIndex)
            If item Is Nothing OrElse Not item.IsNextcloudAsset Then Return Nothing
            Return item
        End Function

        ''' <summary>Öffnet das angezeigte Bild im Editor - mit der HERKUNFT, wenn es von Nextcloud
        ''' kommt. Ohne den Pfad im Dateibaum kennt der Editor keinen Rückweg und behandelt das Bild
        ''' wie ein Immich-Bild: kein Rezept neben dem Original, kein Ersetzen, nur „Speichern
        ''' unter". Der Etag kommt mit, damit das Ersetzen eine fremde Änderung bemerkt.</summary>
        ''' <returns>False, wenn nichts geöffnet wurde.</returns>
        Private Async Function OpenCurrentInEditorAsync() As Task(Of Boolean)
            Await WaitForCropSaveAsync()
            If String.IsNullOrEmpty(_currentImagePath) OrElse _mainVm Is Nothing Then Return False
            If Not ShownFileBelongsToCurrentItem Then Return False
            EndCrop()
            Dim shownPath = _currentImagePath
            Dim shownItem = _shownServerItem
            Dim nextcloudItem = CurrentNextcloudItem()
            If nextcloudItem IsNot Nothing AndAlso String.IsNullOrEmpty(nextcloudItem.NextcloudPath) Then
                ' Der Pfad steht am Element erst mit den Einzelheiten; hier wird er gebraucht.
                Dim info = Await NextcloudService.GetInfoAsync(nextcloudItem.NextcloudFileId)
                If info IsNot Nothing Then nextcloudItem.ApplyNextcloudMetadata(info)
                ' Waehrend der Anfrage weitergeblaettert: der Befehl galt dem vorigen Bild.
                If Not ShownFileBelongsToCurrentItem OrElse Not Object.ReferenceEquals(shownItem, _shownServerItem) OrElse
                   Not String.Equals(shownPath, _currentImagePath, PathIdentity.Comparison) Then Return False
            End If
            Dim origin = NextcloudOrigin.FromItem(nextcloudItem)
            ' Der Zwang zu "Speichern unter" gilt für Immich - und für Nextcloud nur so lange, wie
            ' die Herkunft unbekannt ist.
            Dim saveAsOnly = _isImmichSession AndAlso (origin Is Nothing OrElse Not origin.IsKnown)
            ' In einer Serversitzung zeigt der Betrachter den Namen vom Server (CurrentFileName),
            ' waehrend _currentImagePath auf die Arbeitskopie zeigt. Der Editor bekommt denselben
            ' Namen, sonst hiesse dasselbe Bild dort ploetzlich anders.
            Await _mainVm.OpenImageInEditor(CurrentItemPath, EditorFilmstripPaths(), _thumbCacheScopeId, _thumbCacheScopeName,
                                            forceSaveAsOnly:=saveAsOnly,
                                            immichAlbumId:=_immichSourceAlbumId,
                                            nextcloudSource:=origin,
                                            displayFileName:=If(_isImmichSession, CurrentFileName, Nothing))
            Return True
        End Function

        ''' <summary>Öffnet eine Immich-Sitzung: der Filmstreifen zeigt das ganze Album (Pseudo-Pfade),
        ''' das jeweils angezeigte Original wird on-demand heruntergeladen. Reibt sich nicht mit dem
        ''' lokalen Pfad-Fluss (alles Immich-spezifische ist über _isImmichSession gekapselt).</summary>
        Public Sub OpenImmichSession(startPseudoPath As String, sessionItems As List(Of ImageItem), Optional immichAlbumId As String = Nothing)
            If sessionItems Is Nothing OrElse sessionItems.Count = 0 Then Return
            ' Wie beim lokalen Öffnen: ein noch laufender, nachgereichter Ordnerkontext darf die
            ' Sitzungsliste nicht nachträglich überschreiben.
            _folderContextToken += 1
            ' Ebenso wie dort endet ein laufender Vergleich, sonst stuende das Serverbild hinter
            ' dessen alten Flaechen.
            ExitCompare(zurueckZumFokus:=False)
            _isImmichSession = True
            _immichSourceAlbumId = immichAlbumId
            _thumbCacheScopeId = Nothing
            _thumbCacheScopeName = Nothing
            StopVideoPlayback()
            ' Gilt fuer JEDE Serverquelle: der Filmstreifen zeigt Pseudo-Pfade, das angezeigte
            ' Original wird bei Bedarf geholt. Welcher Server, entscheidet das Element selbst.
            _immichSessionItems = sessionItems.Where(Function(i) i IsNot Nothing AndAlso i.IsRemoteAsset).ToList()
            _folderPaths = _immichSessionItems.Select(Function(i) i.FilePath).ToList()
            NoteListOrigin("", False)
            _currentIndex = _folderPaths.FindIndex(Function(p) String.Equals(p, startPseudoPath, PathIdentity.Comparison))
            If _currentIndex < 0 Then _currentIndex = 0
            LoadFilmstrip()
            LoadImmichAt(_currentIndex)
        End Sub

        ''' <summary>Lädt das Immich-Bild an Position idx: Original in Temp holen, dann anzeigen. Der
        ''' Navigations-Token verwirft ein spät eintreffendes Download-Ergebnis, falls der Nutzer
        ''' inzwischen weitergeblättert hat.</summary>
        Private Async Sub LoadImmichAt(idx As Integer)
            Try
                If idx < 0 OrElse idx >= _folderPaths.Count Then Return
                Dim pseudo = _folderPaths(idx)
                Dim sessionItem = If(idx < _immichSessionItems.Count, _immichSessionItems(idx), Nothing)
                If sessionItem Is Nothing OrElse Not sessionItem.IsRemoteAsset Then Return
                ' Vor dem Herunterladen entschieden: danach ist das Element schon das gezeigte. Aus der
                ' Galerie geoeffnet zaehlt auch das zuletzt gezeigte als neues Bild.
                Dim startsFitted = StartsNextImageFitted(
                    _shownServerItem IsNot Nothing AndAlso
                    String.Equals(_shownServerItem.FilePath, pseudo, PathIdentity.Comparison) AndAlso
                    (_mainVm Is Nothing OrElse _mainVm.CurrentMode <> AppMode.Gallery))
                ' Ein Serverbild laesst sich nicht behalten oder verwerfen (CanSetPickState).
                _currentPickState = 0
                RaisePickState()
                ' Die Asset-Kennung gilt nur fuer Immich - an ihr haengen die Rueckschreibwege
                ' (Bewertung, Favorit, Stichwoerter). Bei einer anderen Quelle bleibt sie leer,
                ' und damit bleiben diese Wege von selbst zu.
                Dim assetId As String = sessionItem.ImmichAssetId
                Dim fileName As String = sessionItem.FileName

                Dim token = System.Threading.Interlocked.Increment(_immichNavToken)
                _currentIndex = idx
                CurrentIndex = idx
                MarkCurrentFilmstripItem()
                CurrentFileName = fileName
                _currentImmichAssetId = assetId
                StatusInfo = LocalizationService.T("Lade…")
                ' Bis die Datei da ist, steht das vorige Bild: die Handlungen daran sind gesperrt.
                ' Ist die Datei schon geholt, laeuft alles bis zur Freigabe unten ohne Pause durch.
                RaiseShownFileState()

                ' Infopanel SOFORT auf das neue Asset umschalten (Minimalstand): während des
                ' Original-Downloads (Sekunden) stand sonst das komplette Panel des vorherigen
                ' Bildes da (Filmstrip-Wechsel). Der volle EXIF-Stand kommt
                ' nach dem Download über LoadInfoPanelData mit der Temp-Kopie.
                BeginInfoPanelSwitch(pseudo, New ExifData With {
                    .FileName = If(fileName, ""),
                    .FileType = IO.Path.GetExtension(If(fileName, "")).TrimStart("."c).ToUpperInvariant()
                })

                ' Favorit/Rating/Stichwörter aus dem durchgereichten Galerie-Item übernehmen - über
                ' ApplyOwnedState, damit die Setter nicht sofort wieder an den Server zurückschreiben.
                ' Etikett ist lokal (Bibliotheks-DB, Pseudo-Pfad) - das Galerie-Item traegt es schon.
                If idx < _immichSessionItems.Count Then
                    Dim meta = _immichSessionItems(idx)
                    InfoPanel.ApplyOwnedState(meta.Rating, meta.IsFavorite, If(meta.ColorLabel, ""))
                    InfoPanel.ApplyOwnedTags(meta.Tags)
                    Me.RaisePropertyChanged(NameOf(RatingText))
                    RaiseFooterColorLabelState()
                End If

                Dim localPath = Await sessionItem.EnsureLocalOriginalAsync()
                ' Zwischenzeitlich weitergeblättert oder Sitzung verlassen? Dann Ergebnis verwerfen.
                If token <> System.Threading.Volatile.Read(_immichNavToken) OrElse Not _isImmichSession Then Return
                If String.IsNullOrEmpty(localPath) Then
                    StatusInfo = LocalizationService.T("Bild konnte nicht aus Immich geladen werden")
                    Return
                End If

                _currentImagePath = localPath
                _shownServerItem = sessionItem
                CurrentImagePath = localPath
                ResetViewerRotation()
                ScaleX = 1.0
                ApplyZoomForNextImage(startsFitted)
                LoadBitmap()
                If _isFitToWindow Then UpdateFitZoom()
                UpdateStatus()
                ' Die heruntergeladene Temp-Kopie ist das Original - EXIF/IPTC/XMP direkt daraus lesen.
                LoadInfoPanelData(_currentImagePath, preserveExistingTags:=True)
                Me.RaisePropertyChanged(NameOf(IsRawFile))
                Me.RaisePropertyChanged(NameOf(IsVideoFile))
                Me.RaisePropertyChanged(NameOf(ShowVideoUnavailableNotice))
                Me.RaisePropertyChanged(NameOf(HasNoMedia))
                RaiseShownFileState()
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.LoadImmichAt", ex)
            End Try
        End Sub

        ' ── Anheften: erst ein Bild festhalten, das naechste kommt daneben ───────

        Private _pinnedPath As String = ""

        ''' <summary>Ist ein Bild angeheftet? Solange das gilt, oeffnet das NAECHSTE angesteuerte Bild
        ''' den Vergleich - angeheftet links, neu rechts. Der bequeme Weg neben dem Kontextmenue der
        ''' Galerie: man sieht ein Bild, haelt es fest und blaettert weiter.</summary>
        Public ReadOnly Property IsImagePinned As Boolean
            Get
                Return Not String.IsNullOrEmpty(_pinnedPath)
            End Get
        End Property

        ''' <summary>Anheften geht nur bei ECHTEN Dateien. Immich-Elemente sind Pseudo-Pfade und
        ''' laden ueber einen eigenen Weg - der Vergleich kann sie (noch) nicht, also darf der Knopf
        ''' auch nicht so tun. Ein Klick, der nichts tut, ist schlimmer als ein grauer Knopf.</summary>
        Public ReadOnly Property CanPinForCompare As Boolean
            Get
                ' Nicht nur das Sitzungsmerkmal pruefen: in einer GEMISCHTEN Suchliste (lokale und
                ' Immich-Elemente nebeneinander) steht es auf lokal, waehrend gerade ein
                ' Immich-Element angezeigt wird. Die Existenz der Datei ist das ehrliche Kriterium -
                ' der Vergleich laedt genau darueber.
                If _isImmichSession Then Return False
                If String.IsNullOrEmpty(_currentImagePath) Then Return False
                Return EntryExists(_currentImagePath)
            End Get
        End Property

        ''' <summary>Die EINE Stelle, die die Heftung setzt. Sie zieht die Markierung im Filmstreifen
        ''' mit (ImageItem.IsCompareAnchor): das angeheftete Bild ist dort gedimmt und nicht
        ''' anwaehlbar, weil es rechts neben sich selbst stuende.</summary>
        Private Sub SetPinnedPath(path As String)
            _pinnedPath = If(path, "")
            For Each item In FilmstripItems
                item.IsCompareAnchor = _pinnedPath.Length > 0 AndAlso
                                       String.Equals(item.ItemPath, _pinnedPath, PathIdentity.Comparison)
            Next
        End Sub

        ''' <summary>Steht der Pfad als angeheftetes Bild im Vergleich?</summary>
        Private Function IsCompareAnchorPath(path As String) As Boolean
            Return _isCompareMode AndAlso Not String.IsNullOrEmpty(path) AndAlso
                   String.Equals(path, _comparePanes(0).Path, PathIdentity.Comparison)
        End Function

        Public ReadOnly Property PinnedFileName As String
            Get
                Return EntryName(_pinnedPath)
            End Get
        End Property

        ''' <summary>Anheften ein- und ausschalten. Ausschalten beendet einen laufenden Vergleich -
        ''' sonst bliebe eine Buehne stehen, deren Bezugsbild niemand mehr festhaelt.</summary>
        Public Sub TogglePin()
            If _isSavingCrop Then
                RunAfterCropSave(AddressOf TogglePin)
                Return
            End If
            If IsImagePinned Then
                ' ExitCompare loest die Heftung mit; laeuft ausnahmsweise kein Vergleich (etwa nach
                ' einem Fehlschlag beim Laden), bleibt sie sonst haengen - deshalb beides.
                SetPinnedPath("")
                ExitCompare()
            Else
                Dim path = If(_isCompareMode, _comparePanes(0).Path, CurrentItemPath)
                If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
                ' Das angeheftete Bild bleibt in Feld 1; daneben stehen sofort die naechsten
                ' Kandidaten der aktuellen Reihe, so viele, wie die gemerkte Feldzahl verlangt. Zwei
                ' gleiche Bilder nebeneinander zeigen keinen Unterschied und zwangen bisher erst zu
                ' einem weiteren Tastendruck. Gibt es keinen zweiten Eintrag, bleibt der bisherige
                ' sichtbare Anheft-Zustand als Rueckfall erhalten.
                Dim fields = RememberedCompareFieldCount()
                Dim entries As New List(Of String) From {path}
                entries.AddRange(NextCompareCandidates(_currentIndex + 1, entries, fields - 1))
                If entries.Count >= 2 Then
                    ActivateCompare(entries, fields, Nothing)
                    Return
                End If
                ' Kein zweites Bild: KEIN Vergleich mit sich selbst. Zweimal dasselbe Bild
                ' nebeneinander zeigt nichts, und wer auf einer Seite loescht, loescht das Bild, das
                ' er auf der anderen behalten wollte. Die Heftung bleibt, und das naechste
                ' angesteuerte Bild oeffnet den Vergleich (LoadPathAt).
                SetPinnedPath(path)
            End If
            Me.RaisePropertyChanged(NameOf(IsImagePinned))
            Me.RaisePropertyChanged(NameOf(PinnedFileName))
        End Sub

        ' ── Vergleichsmodus ──────────────────────────────────────────────────────

        Private _isCompareMode As Boolean
        Private _focusedComparePane As Integer
        Private _compareFieldCount As Integer = 2
        Private _comparePanes As ComparePaneViewModel() = CreateComparePanes()

        ''' Die Auswahl, mit der der Vergleich geoeffnet wurde und durch die geblaettert wird. Leer
        ''' heisst: durch die ganze Reihe des Betrachters.
        Private ReadOnly _compareSet As New List(Of String)()

        Private Function CreateComparePanes() As ComparePaneViewModel()
            Dim panes = {New ComparePaneViewModel(Me, 0), New ComparePaneViewModel(Me, 1),
                         New ComparePaneViewModel(Me, 2), New ComparePaneViewModel(Me, 3)}
            ' Die Vollbildflaeche zeigt im Vergleich das Bild des aktiven Felds und muss hoeren,
            ' wenn es ankommt (ViewerViewModelFullscreen.vb).
            For Each pane In panes
                AddHandler pane.PropertyChanged, AddressOf OnComparePaneChangedForFullscreen
            Next
            Return panes
        End Function

        ''' <summary>Die vier Flaechen des Vergleichs. Sichtbar sind die ersten zwei oder alle vier
        ''' (<see cref="CompareFieldCount"/>); Flaeche 0 ist das angeheftete Bezugsbild.</summary>
        Public ReadOnly Property ComparePanes As IReadOnlyList(Of ComparePaneViewModel)
            Get
                Return _comparePanes
            End Get
        End Property

        ''' <summary>Die Flaechen, die zur Buehne gehoeren, in ihrer Reihenfolge.</summary>
        Private Function VisibleComparePanes() As IEnumerable(Of ComparePaneViewModel)
            Return _comparePanes.Take(_compareFieldCount)
        End Function

        ''' <summary>Wie viele Felder der Vergleich zeigt: 2 nebeneinander oder 4 als 2 mal 2.</summary>
        Public ReadOnly Property CompareFieldCount As Integer
            Get
                Return _compareFieldCount
            End Get
        End Property

        Public ReadOnly Property IsCompareFourFields As Boolean
            Get
                Return _compareFieldCount = 4
            End Get
        End Property

        ''' <summary>Laeuft der Vergleich mit zwei bzw. mit vier Feldern? Fuer das Symbol des
        ''' Umschalters und die Ziffer an der Stecknadel.</summary>
        Public ReadOnly Property IsCompareWithTwoFields As Boolean
            Get
                Return _isCompareMode AndAlso _compareFieldCount = 2
            End Get
        End Property

        Public ReadOnly Property IsCompareWithFourFields As Boolean
            Get
                Return _isCompareMode AndAlso _compareFieldCount = 4
            End Get
        End Property

        ''' <summary>Die Ziffer an der Stecknadel, solange der Vergleich laeuft, sonst leer.</summary>
        Public ReadOnly Property CompareFieldCountBadge As String
            Get
                Return If(_isCompareMode, _compareFieldCount.ToString(Globalization.CultureInfo.InvariantCulture), "")
            End Get
        End Property

        ''' <summary>Die gemerkte Feldzahl (AppSettings.CompareFieldCount), nur 2 oder 4. Sie gilt
        ''' beim Anheften; beim Oeffnen aus der Galerie bestimmt die Zahl der gewaehlten Bilder.</summary>
        Private Shared Function RememberedCompareFieldCount() As Integer
            Return If(AppSettingsService.Load().CompareFieldCount = 4, 4, 2)
        End Function

        Private Sub RaiseCompareFieldCountChanged()
            For Each n In {NameOf(CompareFieldCount), NameOf(IsCompareFourFields),
                           NameOf(IsCompareWithTwoFields), NameOf(IsCompareWithFourFields),
                           NameOf(CompareFieldCountBadge)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ''' <summary>Sichtbarkeit, Fokus und Feldzahl auf die Flaechen uebertragen.</summary>
        Private Sub SyncComparePaneState()
            For Each pane In _comparePanes
                pane.IsVisible = _isCompareMode AndAlso pane.Index < _compareFieldCount
                pane.IsFocused = _isCompareMode AndAlso pane.Index = _focusedComparePane
                pane.IsFolderComparePane = IsFolderCompare
            Next
        End Sub

        ''' <summary>Einen Eintrag in eine Flaeche setzen: Name, Kachel aus dem Filmstreifen fuer
        ''' die Ladezeit. Das Bild selbst laedt <see cref="LoadCompareImages"/>.</summary>
        Private Sub SetPaneEntry(pane As ComparePaneViewModel, entry As String)
            entry = If(entry, "")
            pane.FocusToken += 1
            ' Die Peaking-Ebene gehoerte zum vorigen Bild: weg, bis das neue entwickelt ist, und
            ' eine noch laufende Rechnung fuer das alte landet nicht mehr.
            pane.PeakingToken += 1
            pane.SetFocusPeakingImage(Nothing)
            pane.SetEntry(entry, ComparePaneDisplayName(pane.Index, entry))
            Dim tile As Bitmap = Nothing
            If entry.Length > 0 Then
                tile = FilmstripItems.FirstOrDefault(Function(i) i IsNot Nothing AndAlso
                           String.Equals(i.ItemPath, entry, PathIdentity.Comparison))?.Thumbnail
            End If
            pane.SetTile(tile)
            pane.SetFocusFrames(Nothing, FocusPointStatus.Off)
        End Sub

        ''' <summary>Darf dieser Eintrag in ein Feld des Vergleichs? Kein Video, und wenn mit einer
        ''' Auswahl geoeffnet wurde, nur aus ihr.</summary>
        Private Function IsCompareCandidate(entry As String) As Boolean
            If String.IsNullOrEmpty(entry) Then Return False
            If VideoPreviewService.IsSupportedVideo(VariantKey.FileOf(entry)) Then Return False
            If _compareSet.Count > 0 AndAlso
               Not _compareSet.Any(Function(p) String.Equals(p, entry, PathIdentity.Comparison)) Then Return False
            Return True
        End Function

        ''' <summary>Steht der Eintrag schon in einem sichtbaren Feld, ausser in
        ''' <paramref name="exceptPane"/>? Verglichen wird der EINTRAG, nicht die Datei: zwei
        ''' Varianten derselben RAW duerfen nebeneinander stehen.</summary>
        Private Function IsShownInOtherPane(entry As String, exceptPane As Integer) As Boolean
            Return VisibleComparePanes().Any(Function(p) p.Index <> exceptPane AndAlso
                                                         String.Equals(p.Path, entry, PathIdentity.Comparison))
        End Function

        ''' <summary>Die naechsten Eintraege der Reihe ab <paramref name="start"/>, die in den
        ''' Vergleich duerfen und noch nicht vergeben sind, hoechstens <paramref name="wanted"/>.
        ''' Am Ende der Reihe geht es vorne weiter.</summary>
        Private Function NextCompareCandidates(start As Integer, taken As IEnumerable(Of String), wanted As Integer) As List(Of String)
            Dim result As New List(Of String)()
            Dim count = _folderPaths.Count
            If count = 0 OrElse wanted <= 0 Then Return result
            Dim first = Math.Max(0, Math.Min(start, count - 1))
            For i = 0 To count - 1
                Dim entry = _folderPaths((first + i) Mod count)
                If Not IsCompareCandidate(entry) Then Continue For
                If taken.Any(Function(p) String.Equals(p, entry, PathIdentity.Comparison)) OrElse
                   result.Any(Function(p) String.Equals(p, entry, PathIdentity.Comparison)) Then Continue For
                If Not EntryExists(entry) Then Continue For
                result.Add(entry)
                If result.Count = wanted Then Exit For
            Next
            Return result
        End Function

        ''' <summary>Zwei oder vier Bilder nebeneinander mit GETEILTEM Zoom und gespiegeltem
        ''' Ausschnitt. Die Flaechen haengen an eigenen Objekten (<see cref="ComparePanes"/>) und
        ''' NICHT an CurrentImage: sonst wuerde ein Fokuswechsel die Bilder vertauschen, statt nur
        ''' die Daten im Infopanel umzuschalten. Der Filmstreifen bleibt bedienbar: ein Klick
        ''' darauf setzt das Feld, das blaettert, so haelt man in Feld 1 einen Bezug fest und
        ''' blaettert daneben durch die Kandidaten.</summary>
        Public Property IsCompareMode As Boolean
            Get
                Return _isCompareMode
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isCompareMode, value)
                If value Then EndCrop()
                Me.RaisePropertyChanged(NameOf(CanCrop))
                Me.RaisePropertyChanged(NameOf(CanRotateView))
                Me.RaisePropertyChanged(NameOf(IsSingleImageMode))
                Me.RaisePropertyChanged(NameOf(IsSingleImageVisible))
                RaiseCompareFieldCountChanged()
                SyncComparePaneState()
                RaiseFolderCompareState()
                RaiseFullscreenImageChanged()
                RaiseRecipeNotice()
            End Set
        End Property

        ''' <summary>True im normalen Einzelbild-Betrieb - die vorhandene, einzelne Bildflaeche
        ''' haengt daran.</summary>
        Public ReadOnly Property IsSingleImageMode As Boolean
            Get
                Return Not _isCompareMode
            End Get
        End Property

        ''' <summary>Sichtbarkeit der EINZELNEN Bildflaeche: nur ohne Vergleich und nur mit Bild.
        ''' Als eigene Eigenschaft, weil eine Bindung zwei Bedingungen nicht ohne Umweg verknuepft.</summary>
        Public ReadOnly Property IsSingleImageVisible As Boolean
            Get
                Return Not _isCompareMode AndAlso _currentImage IsNot Nothing
            End Get
        End Property

        ' Die Namen mit Left und Right sind WEITERLEITUNGEN auf Flaeche 0 und 1 aus der Zeit, als
        ' der Vergleich genau zwei Flaechen hatte. Die Oberflaeche haengt an ComparePanes; die
        ' alten Namen bleiben, solange Pruefungen sie lesen.

        Public ReadOnly Property CompareLeftImage As Bitmap
            Get
                Return _comparePanes(0).Image
            End Get
        End Property

        Public ReadOnly Property CompareRightImage As Bitmap
            Get
                Return _comparePanes(1).Image
            End Get
        End Property

        Public ReadOnly Property CompareLeftFileName As String
            Get
                Return _comparePanes(0).FileName
            End Get
        End Property

        Public ReadOnly Property CompareRightFileName As String
            Get
                Return _comparePanes(1).FileName
            End Get
        End Property

        Private _isCompareViewportLinked As Boolean = True

        ''' <summary>Gekoppelt (Vorgabe) spiegelt die eine Flaeche ihren Ausschnitt in die andere -
        ''' dafuer ist der Vergleich bei zwei Aufnahmen DERSELBEN Szene da. Entkoppelt scrollt jede
        ''' fuer sich, was bei unterschiedlich gerahmten Aufnahmen der einzig brauchbare Weg ist.
        '''
        ''' Bewusst ein EIGENER Schalter und keine dritte Stufe am Anheften: das Anheften beantwortet
        ''' "welches Bild halte ich fest", der hier "wie bewegen sich die Flaechen". Zwei Fragen an
        ''' einem Knopf waeren nicht ablesbar.
        '''
        ''' Der ZOOM bleibt in beiden Faellen gemeinsam - sonst vergliche man zwei Vergroesserungen
        ''' statt zweier Bilder.</summary>
        Public Property IsCompareViewportLinked As Boolean
            Get
                Return _isCompareViewportLinked
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isCompareViewportLinked, value)
            End Set
        End Property

        ''' <summary>Welche Flaeche den Fokus hat (0 bis 3, 0 ist das Bezugsbild). Der Rahmen haengt
        ''' daran, das Infopanel zeigt die Daten GENAU dieser Flaeche, und bei vier Feldern ist sie
        ''' die, die blaettert. Eine leere oder nicht sichtbare Flaeche bekommt den Fokus nicht.</summary>
        Public Property FocusedComparePane As Integer
            Get
                Return _focusedComparePane
            End Get
            Set(value As Integer)
                If value < 0 OrElse value >= _compareFieldCount Then Return
                If _comparePanes(value).IsEmpty Then Return
                If _focusedComparePane = value Then Return
                ' Gemeldet wird in AfterComparePaneFocusChanged, wie bei jedem anderen Wechsel.
                _focusedComparePane = value
                AfterComparePaneFocusChanged()
                ShowDataOfFocusedPane()
            End Set
        End Property

        ''' <summary>TAB: das naechste belegte Feld wird das aktive, rueckwaerts das vorige; am Ende
        ''' geht es vorne weiter. Leere Felder werden uebergangen.</summary>
        Public Sub FocusNextComparePane(Optional backward As Boolean = False)
            If Not _isCompareMode Then Return
            Dim stepBy = If(backward, -1, 1)
            Dim candidate = _focusedComparePane
            For i = 1 To _compareFieldCount - 1
                candidate = ((candidate + stepBy) Mod _compareFieldCount + _compareFieldCount) Mod _compareFieldCount
                If _comparePanes(candidate).HasEntry Then
                    FocusedComparePane = candidate
                    Return
                End If
            Next
        End Sub

        ''' <summary>Der Fokus steht auf einer anderen Flaeche: Rahmen, Tauschen und, bei vier
        ''' Feldern, die Stelle im Filmstreifen ziehen mit (dort blaettert die aktive Flaeche).</summary>
        Private Sub AfterComparePaneFocusChanged()
            SyncComparePaneState()
            ' Auch die Wege, die das Feld direkt setzen (Feldzahl umschalten, Loeschen, Tauschen),
            ' melden den Wechsel; sonst hielte die Ansicht den alten Index.
            Me.RaisePropertyChanged(NameOf(FocusedComparePane))
            Me.RaisePropertyChanged(NameOf(IsCompareLeftFocused))
            Me.RaisePropertyChanged(NameOf(IsCompareRightFocused))
            Me.RaisePropertyChanged(NameOf(CanSwapComparePanes))
            SyncIndexToBrowsePane()
            ShowFocusStatusOfFocusedPane()
            RaiseFullscreenImageChanged()
        End Sub

        ''' <summary>Die Flaeche, in die das Blaettern das naechste Bild setzt: bei zwei Feldern
        ''' immer die rechte, bei vier die aktive. -1, wenn die aktive das Bezugsbild ist: Feld 1
        ''' blaettert nicht. IM VOLLBILD ist nur das aktive Feld zu sehen (FullscreenImage), also
        ''' blaettert auch bei zwei Feldern nur dieses: stuende dort das Bezugsbild und wechselte
        ''' dahinter das rechte Feld, liefen Zaehler und Filmstreifen weiter, das Bild aber nicht.
        ''' Mit aktivem Bezugsbild macht der erste Blaetterschritt dort stattdessen das naechste
        ''' belegte Feld aktiv (LoadPathAt, FullscreenTakeoverPane).</summary>
        Private Function BrowsePaneIndex() As Integer
            If _compareFieldCount = 2 AndAlso Not IsFullscreenMode Then Return 1
            Return If(_focusedComparePane > 0, _focusedComparePane, -1)
        End Function

        ''' <summary>Die Stelle in der Reihe (Zaehler, Filmstreifen) folgt dem Bild der Flaeche, die
        ''' blaettert. Von dort aus rechnet der naechste Tastendruck weiter.</summary>
        Private Sub SyncIndexToBrowsePane()
            If Not _isCompareMode OrElse IsFolderCompare Then Return
            Dim browse = BrowsePaneIndex()
            If browse < 0 Then Return
            Dim entry = _comparePanes(browse).Path
            If entry.Length = 0 Then Return
            Dim idx = _folderPaths.FindIndex(Function(p) String.Equals(p, entry, PathIdentity.Comparison))
            If idx < 0 OrElse idx = _currentIndex Then Return
            _currentIndex = idx
            Me.RaisePropertyChanged(NameOf(PositionText))
            Me.RaisePropertyChanged(NameOf(CurrentFilmstripIndex))
            MarkCurrentFilmstripItem()
        End Sub

        Public ReadOnly Property IsCompareLeftFocused As Boolean
            Get
                Return _focusedComparePane = 0
            End Get
        End Property

        Public ReadOnly Property IsCompareRightFocused As Boolean
            Get
                Return _focusedComparePane = 1
            End Get
        End Property

        ''' <summary>Infopanel, Dateiname und Pfad auf die fokussierte Flaeche umstellen - ohne die
        ''' Flaechen selbst anzufassen. BeginInfoPanelSwitch ist dafuer die einzige Stelle; wer hier
        ''' stattdessen das Bild neu laedt, vertauscht die Flaechen.</summary>
        Private Sub ShowDataOfFocusedPane()
            Dim path = _comparePanes(_focusedComparePane).Path
            If String.IsNullOrEmpty(path) Then Return
            SetCurrentEntry(path)
            BeginInfoPanelSwitch(_currentImagePath)
            ' Der Dateiname allein reicht nicht: Sterne, Herz und Farbetikett in der Fusszeile
            ' gehoeren zum SELBEN Bild wie der Name daneben. Ohne das zeigte die Fusszeile die
            ' Bewertung der zuletzt in der Einzelansicht geoeffneten Datei, waehrend links der
            ' Name der fokussierten Flaeche stand - und ein Klick auf einen Stern haette sie dem
            ' falschen Bild gegeben.
            '
            ' ERST das Panel auf das Bild stellen, DANN die Katalogwerte setzen - wie im Oeffnen-
            ' und im Blaettern-Weg. Andersherum raeumte LoadInfoPanelData sie gleich wieder ab: es
            ' geht ueber InfoPanel.ShowItem, und das setzt beim Pfadwechsel alles auf Anfang. Vor
            ' dem gemeinsamen Panel hielt der Betrachter diese Werte selbst, da war die Reihenfolge
            ' noch gleichgueltig.
            LoadInfoPanelData(path)
            ApplyCatalogAttributes(path)
            Me.RaisePropertyChanged(NameOf(CanEdit))
            RaiseBatchButtons()
        End Sub

        ''' <summary>Bewertung, Favorit oder Farbetikett haben sich im Katalog geaendert, etwa in der
        ''' Galerie oder im Editor. Betrifft es das gezeigte Bild, liest der Betrachter sie neu.</summary>
        ''' <param name="tagsChanged">Auch die Stichwoerter sind neu, etwa aus der Datei uebernommen,
        ''' nachdem das Panel sie schon gezeigt hatte.</param>
        Friend Sub RefreshCatalogState(changedPaths As IReadOnlyCollection(Of String), Optional tagsChanged As Boolean = False)
            ' Im Vergleich traegt jedes Feld seine Marken AUF dem Bild; eine Aenderung von aussen
            ' (Kontextmenue, Galerie, Editor) kann jedes davon treffen, nicht nur das aktive.
            If _isCompareMode AndAlso changedPaths IsNot Nothing Then LoadCompareMarkers()
            If _isImmichSession OrElse String.IsNullOrEmpty(_currentImagePath) OrElse changedPaths Is Nothing Then Return
            ' Die Pfade duerfen Schluessel zusaetzlicher Varianten sein; gefragt ist, ob die DATEI betroffen ist.
            If Not changedPaths.Any(Function(p) String.Equals(VariantKey.FileOf(p), _currentImagePath, PathIdentity.Comparison)) Then Return
            ApplyCatalogAttributes(_currentImagePath)
            If tagsChanged Then InfoPanel.ApplyOwnedTags(LibraryService.Instance.GetTags(ItemPathFor(_currentImagePath)))
        End Sub

        ''' <summary>Bewertung, Favorit und Farbetikett des Bildes aus dem Katalog in Panel und
        ''' Fusszeile uebernehmen. Die EINE Stelle dafuer: sie lag vorher zweimal wortgleich im
        ''' Oeffnen- und im Blaettern-Weg, und der Vergleich hatte sie gar nicht.
        '''
        ''' Ueber ApplyOwnedState, nicht ueber die Eigenschaften: die Werte kommen gerade aus dem
        ''' Katalog, und der Weg ueber die Setter schriebe sie sofort wieder dorthin zurueck.</summary>
        Private Sub ApplyCatalogAttributes(imagePath As String)
            imagePath = ItemPathFor(imagePath)
            _currentPickState = LibraryService.Instance.GetPickState(imagePath)
            InfoPanel.ApplyOwnedState(LibraryService.Instance.GetRating(imagePath),
                                      LibraryService.Instance.GetFavorite(imagePath),
                                      LibraryService.Instance.GetColorLabel(imagePath),
                                      _currentPickState)
            RaisePickState()
            Me.RaisePropertyChanged(NameOf(RatingText))
            RaiseFooterColorLabelState()
        End Sub

        ' ── Behalten und Verwerfen ───────────────────────────────────────────────
        '
        ' Dieselbe Markierung wie in der Galerie (ImageItem.PickState: 1 behalten, 0 keine, -1
        ' verworfen), gesetzt aus der Bewertungsleiste des Vollbilds. Nur fuer lokale Bilder, aus
        ' demselben Grund wie dort: sie lebt im lokalen Katalog und in der Beistelldatei, ein
        ' Serverbild bekaeme sie unter seinem Pseudo-Pfad, und der Server erfuehre nichts davon.

        Private _currentPickState As Integer

        Public ReadOnly Property IsCurrentPicked As Boolean
            Get
                Return _currentPickState > 0
            End Get
        End Property

        Public ReadOnly Property IsCurrentRejected As Boolean
            Get
                Return _currentPickState < 0
            End Get
        End Property

        ''' <summary>Laesst sich das gezeigte Bild behalten oder verwerfen? Nur ein lokales Bild,
        ''' kein Video und nichts aus Immich oder Nextcloud.</summary>
        Public ReadOnly Property CanSetPickState As Boolean
            Get
                Return Not _isImmichSession AndAlso Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                       Not VideoPreviewService.IsSupportedVideo(_currentImagePath) AndAlso
                       CurrentNextcloudItem() Is Nothing
            End Get
        End Property

        Public ReadOnly Property TogglePickedCommand As ICommand
        Public ReadOnly Property ToggleRejectedCommand As ICommand

        ''' <summary>Setzt die Markierung des gezeigten Bildes; derselbe Zustand noch einmal nimmt sie
        ''' zurueck. Der Katalog meldet die Aenderung, Galerie und Filmstreifen ziehen darueber nach
        ''' (MainWindowViewModel.ApplyCatalogAttributesToItems).</summary>
        Private Sub TogglePickState(state As Integer)
            If Not CanSetPickState Then Return
            SetCurrentPickState(If(_currentPickState = state, 0, state))
        End Sub

        ''' <summary>Der gemeinsame Weg von Bewertungsleiste, Kontextmenue und Info-Leiste fuer das gezeigte
        ''' Bild, samt RAW+JPEG-Partner (<see cref="CatalogTargets"/>); <paramref name="target"/> ist der
        ''' Zielwert.</summary>
        ''' <param name="advance">Darf danach weitergeblaettert werden? Die Info-Leiste tut es nie, auch
        ''' nicht nach Sternen.</param>
        Private Sub SetCurrentPickState(target As Integer, Optional advance As Boolean = True)
            _currentPickState = target
            RaisePickState()
            WritePickState(CatalogTargets(), target)
            If advance AndAlso target <> 0 Then AdvanceAfterMark()
        End Sub

        Private Sub WritePickState(paths As List(Of String), target As Integer)
            CatalogInputQueue.RunBehind(
                Sub()
                    LibraryService.Instance.SetPickStateForMany(paths, target, syncToXmp:=True)
                    If _isCompareMode Then LoadCompareMarkers()
                End Sub)
        End Sub

        ''' <summary>Mit der Einstellung "Nach dem Bewerten zum naechsten Bild" weiterblaettern, auf
        ''' demselben Weg wie die Pfeiltaste. Gerufen nach Sternen, Behalten und Verwerfen, aber nur,
        ''' wenn etwas GESETZT wurde; nach dem Zuruecknehmen bleibt das Bild stehen.</summary>
        Private Sub AdvanceAfterMark()
            If _mainVm?.Settings Is Nothing OrElse Not _mainVm.Settings.ViewerAdvanceAfterRating Then Return
            _openMenuFollowsShownItem = True
            NavigateNext()
        End Sub

        ''' <summary>Das Kontextmenue bleibt nach einem Klick auf Stern oder Daumen offen. Ist der
        ''' Betrachter seither weitergeblaettert, meinen Behalten und Verwerfen darin das gezeigte
        ''' Bild, wie die Sterne, und nicht mehr das, fuer das es geoeffnet wurde.</summary>
        Private _openMenuFollowsShownItem As Boolean

        Private Function PickItemsOfOpenMenu() As IList(Of ImageItem)
            If Not _openMenuFollowsShownItem Then Return ContextItems
            Dim shown = If(CanSetPickState, StageItem(), Nothing)
            Return If(shown Is Nothing, New List(Of ImageItem)(), New List(Of ImageItem) From {shown})
        End Function

        ''' <summary>Die Markierung, von der die Menuezeile ausgeht; Nothing, solange das Menue noch
        ''' das Bild meint, fuer das es geoeffnet wurde.</summary>
        Private Function PickStateForOpenMenu() As Integer?
            If Not _openMenuFollowsShownItem Then Return Nothing
            Return _currentPickState
        End Function

        ''' <summary>Behalten und Verwerfen aus dem Kontextmenue; der Parameter ist der Zielwert.</summary>
        Private Sub SetPickStateFromMenu(parameter As Object)
            SetPickStateOf(PickItemsOfOpenMenu(), MenuCommands.PickStateFrom(parameter), advance:=True)
        End Sub

        ''' <summary>Behalten und Verwerfen fuer die Bilder, die Kontextmenue oder Info-Leiste meinen. Ist
        ''' es nicht das gezeigte Bild (im Vergleich die Kachel eines anderen Felds), wird nur markiert und
        ''' nie weitergeblaettert.</summary>
        Private Sub SetPickStateOf(meant As IList(Of ImageItem), target As Integer, advance As Boolean)
            If meant Is Nothing OrElse meant.Count = 0 Then Return
            If CanSetPickState AndAlso meant.Count = 1 AndAlso meant(0) IsNot Nothing AndAlso
               PathIdentity.AreSame(meant(0).ItemPath, CurrentItemPath) Then
                SetCurrentPickState(target, advance)
                Return
            End If
            Dim paths = meant.Where(Function(i) i IsNot Nothing AndAlso i.IsImage AndAlso Not i.IsRemoteAsset AndAlso
                                                Not String.IsNullOrEmpty(i.FilePath)).
                              SelectMany(Function(i) WithGalleryPartners(i.ItemPath)).ToList()
            If paths.Count > 0 Then WritePickState(paths, target)
        End Sub

        ''' <summary>Der Pfad samt seinem RAW+JPEG-Partner, sobald in der Galerie Stapel eingeschaltet
        ''' sind (<see cref="GalleryViewModel.PathWithHiddenPartners"/>). Der Partner kommt aus dem
        ''' UNGEFILTERTEN Bestand, also auch bei Suche, "Nur RAW" oder aufgeklapptem Stapel. Der
        ''' Betrachter zeigt das Paar als EIN Bild, also gilt eine Markierung hier fuer beide Dateien. BEFUND (Nutzer, Karte
        ''' mit RAW+JPEG): im Betrachter behalten, "Nur behaltene" kopiert, und nur die RAWs kamen
        ''' an, weil das JPEG nie markiert war.</summary>
        Private Function WithGalleryPartners(path As String) As List(Of String)
            Dim gallery = _mainVm?.Gallery
            If gallery Is Nothing Then Return New List(Of String) From {path}
            Return gallery.PathWithHiddenPartners(path)
        End Function

        ''' <summary>Die Galeriekachel zu einem Bild des Betrachters, wenn es dort fuer ein zugeklapptes
        ''' RAW+JPEG-Paar steht, sonst Nothing. Fuer alles, was die Aufnahme meint und nicht nur die
        ''' gezeigte Datei: Loeschen, Umbenennen, Ort und Metadaten. Fuehrt der Streifen die andere Datei
        ''' als eigenen Eintrag, gilt die Aktion nur der gezeigten.</summary>
        Private Function CollapsedPairTile(path As String) As ImageItem
            If _isImmichSession OrElse VariantKey.IsVariant(path) Then Return Nothing
            Dim tile = _mainVm?.Gallery?.CollapsedPairTile(path)
            If tile Is Nothing Then Return Nothing
            Dim hidden = GalleryViewModel.HiddenPairImages(tile)
            If _folderPaths.Any(Function(p) hidden.Any(Function(h) PathIdentity.AreSame(h.FilePath, VariantKey.FileOf(p)))) Then Return Nothing
            Return tile
        End Function

        Private Sub RaisePickState()
            Me.RaisePropertyChanged(NameOf(IsCurrentPicked))
            Me.RaisePropertyChanged(NameOf(IsCurrentRejected))
            Me.RaisePropertyChanged(NameOf(CanSetPickState))
        End Sub

        ''' <summary>Doppelklick auf eine Vergleichsflaeche: erst den Fokus dorthin, dann das Bild
        ''' DIESER Flaeche im Editor oeffnen - genauso, wie ein Doppelklick in der Einzelansicht das
        ''' angezeigte Bild oeffnet. Der Fokuswechsel zieht Pfad und Fusszeile mit, deshalb trifft
        ''' der Editor danach das richtige Bild.</summary>
        Public Sub OpenComparePaneInEditor(pane As Integer)
            If Not _isCompareMode Then Return
            FocusedComparePane = pane
            If _focusedComparePane <> pane Then Return
            Dim path = _comparePanes(_focusedComparePane).Path
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            If Not CanEdit Then Return
            EditCommand.Execute(Nothing)
        End Sub

        ''' <summary>Bilder zum Vergleich oeffnen, aus der Galerie. Das ERSTE gilt als das aktuelle
        ''' und als Bezugsbild; Ordnerkontext und Infopanel bauen darauf auf wie beim normalen
        ''' Oeffnen. Die Zahl der Bilder bestimmt die Feldzahl, ohne die gemerkte Einstellung zu
        ''' aendern: zwei Bilder stehen nebeneinander, ab drei sind es vier Felder (bei drei
        ''' bleibt das vierte leer). Bei mehr als vier wird durch die Auswahl geblaettert, sonst
        ''' durch die ganze Reihe. Videos und Eintraege, die es nicht gibt, fallen heraus.</summary>
        Public Sub OpenCompare(entries As IReadOnlyList(Of String),
                               Optional allPaths As List(Of String) = Nothing,
                               Optional cacheScopeId As String = Nothing,
                               Optional cacheScopeName As String = Nothing)
            If entries Is Nothing Then Return
            Dim usable = entries.
                Where(Function(p) Not String.IsNullOrWhiteSpace(p) AndAlso
                                  Not VideoPreviewService.IsSupportedVideo(VariantKey.FileOf(p))).
                Distinct(PathIdentity.Comparer).
                Where(Function(p) EntryExists(p)).
                ToList()
            If usable.Count < 2 Then Return

            WithZoomOfCompare(Sub() OpenImage(usable(0), allPaths, cacheScopeId, cacheScopeName))
            Dim fields = If(usable.Count > 2, 4, 2)
            ActivateCompare(usable.Take(fields).ToList(), fields, If(usable.Count > 4, usable, Nothing))
        End Sub

        ''' <summary>Den Vergleich einschalten, ohne das Bild neu zu oeffnen. Der erste Eintrag gilt
        ''' dabei als angeheftet, gleich ob der Vergleich ueber den Knopf oder ueber die Galerie
        ''' begann. So ist der Knopf der EINE sichtbare Zustand fuer "Vergleich laeuft", und Loesen
        ''' fuehrt in beiden Faellen zurueck zur Einzelansicht.</summary>
        ''' <param name="selection">Die Auswahl, durch die geblaettert wird; Nothing fuer die ganze
        ''' Reihe.</param>
        Private Sub ActivateCompare(entries As IReadOnlyList(Of String), fieldCount As Integer,
                                    selection As IReadOnlyList(Of String))
            _compareSet.Clear()
            If selection IsNot Nothing Then _compareSet.AddRange(selection)
            _compareFieldCount = If(fieldCount = 4, 4, 2)
            For Each pane In _comparePanes
                Dim entry = If(pane.Index < _compareFieldCount AndAlso pane.Index < entries.Count, entries(pane.Index), "")
                If entry.Length = 0 Then
                    pane.Clear()
                Else
                    SetPaneEntry(pane, entry)
                End If
            Next
            _focusedComparePane = 0
            SetPinnedPath(entries(0))
            IsCompareMode = True
            ' Der Vergleich laedt seine Flaechen selbst; der Vorlauf der Nachbarbilder gibt Platz frei.
            _neighborPrefetch?.Clear()
            SyncComparePaneState()
            RaiseCompareFieldCountChanged()
            LoadCompareMarkers()
            For Each n In {NameOf(FocusedComparePane), NameOf(IsCompareLeftFocused), NameOf(IsCompareRightFocused),
                           NameOf(IsImagePinned), NameOf(PinnedFileName),
                           NameOf(CanDeleteCurrent), NameOf(CanSwapComparePanes),
                           NameOf(HasNoMedia)}
                Me.RaisePropertyChanged(n)
            Next
            SyncIndexToBrowsePane()
            LoadCompareImages()
        End Sub

        ''' <summary>Zwischen zwei und vier Feldern umschalten; die Wahl wird gemerkt
        ''' (AppSettings.CompareFieldCount). Feld 1 und das aktive Bild bleiben stehen: von vier
        ''' auf zwei rueckt das aktive Bild neben das Bezugsbild, von zwei auf vier kommen die
        ''' naechsten Bilder der Reihe in die neuen Felder. Geladen wird nur, was neu dasteht.</summary>
        Public Sub ToggleCompareFieldCount()
            If Not _isCompareMode OrElse IsFolderCompare Then Return
            Dim target = If(_compareFieldCount = 4, 2, 4)
            _compareLoadCounter += 1
            If target = 2 Then
                ' Das aktive Bild wandert samt seinem geladenen Bild in Feld 2.
                If _focusedComparePane > 1 Then
                    _comparePanes(1).SwapContentWith(_comparePanes(_focusedComparePane))
                    _focusedComparePane = 1
                ElseIf _comparePanes(1).IsEmpty Then
                    Dim other = _comparePanes.Skip(2).FirstOrDefault(Function(p) p.HasEntry)
                    If other IsNot Nothing Then _comparePanes(1).SwapContentWith(other)
                End If
                _comparePanes(2).Clear()
                _comparePanes(3).Clear()
                _compareFieldCount = 2
            Else
                _compareFieldCount = 4
                Dim taken = _comparePanes.Where(Function(p) p.HasEntry).Select(Function(p) p.Path).ToList()
                Dim after = _folderPaths.FindIndex(Function(p) String.Equals(p, _comparePanes(1).Path, PathIdentity.Comparison))
                Dim more = NextCompareCandidates(after + 1, taken, 2)
                For i = 0 To more.Count - 1
                    SetPaneEntry(_comparePanes(2 + i), more(i))
                Next
            End If
            AppSettingsService.Update(Sub(s) s.CompareFieldCount = target)
            SyncComparePaneState()
            RaiseCompareFieldCountChanged()
            LoadCompareMarkers()
            AfterComparePaneFocusChanged()
            ShowDataOfFocusedPane()
            If _isFitToWindow Then UpdateFitZoom()
            LoadCompareImages()
        End Sub

        Private _toggleCompareFieldCountCommand As ICommand

        Public ReadOnly Property ToggleCompareFieldCountCommand As ICommand
            Get
                If _toggleCompareFieldCountCommand Is Nothing Then
                    _toggleCompareFieldCountCommand = ReactiveCommand.Create(Sub() ToggleCompareFieldCount())
                End If
                Return _toggleCompareFieldCountCommand
            End Get
        End Property

        ' ── Marken auf den Vergleichsflaechen ───────────────────────────────────
        '
        ' Wie auf der Galerie-Kachel: Sterne, Herz, Anpassen und Loeschen liegen AUF dem Bild, zu
        ' dem sie gehoeren. Das ist auch der Grund, warum sie hier ueberhaupt sind - der Knopf in
        ' der Werkzeugleiste kann im Vergleich nicht sagen, welches der Bilder er meint, und
        ' bei einer nicht umkehrbaren Aktion ist das zu wenig.
        '
        ' Die Werte fuehrt jede Flaeche selbst (ComparePaneViewModel); die acht Namen hier leiten
        ' fuer die alten Eigenschaften mit Left und Right auf Flaeche 0 und 1 weiter.

        Private ReadOnly Property _compareLeftRating As Integer
            Get
                Return _comparePanes(0).Rating
            End Get
        End Property

        Private ReadOnly Property _compareRightRating As Integer
            Get
                Return _comparePanes(1).Rating
            End Get
        End Property

        Private ReadOnly Property _compareLeftFavorite As Boolean
            Get
                Return _comparePanes(0).IsFavorite
            End Get
        End Property

        Private ReadOnly Property _compareRightFavorite As Boolean
            Get
                Return _comparePanes(1).IsFavorite
            End Get
        End Property

        Private ReadOnly Property _compareLeftColorLabel As String
            Get
                Return _comparePanes(0).ColorLabel
            End Get
        End Property

        Private ReadOnly Property _compareRightColorLabel As String
            Get
                Return _comparePanes(1).ColorLabel
            End Get
        End Property

        Private ReadOnly Property _compareLeftPick As Integer
            Get
                Return _comparePanes(0).PickState
            End Get
        End Property

        Private ReadOnly Property _compareRightPick As Integer
            Get
                Return _comparePanes(1).PickState
            End Get
        End Property

        ''' <summary>Behalten und Verwerfen der beiden Vergleichsflaechen, wie neben dem Herz in der
        ''' Info-Leiste.</summary>
        Public ReadOnly Property IsCompareLeftPicked As Boolean
            Get
                Return _compareLeftPick > 0
            End Get
        End Property

        Public ReadOnly Property IsCompareLeftRejected As Boolean
            Get
                Return _compareLeftPick < 0
            End Get
        End Property

        Public ReadOnly Property IsCompareRightPicked As Boolean
            Get
                Return _compareRightPick > 0
            End Get
        End Property

        Public ReadOnly Property IsCompareRightRejected As Boolean
            Get
                Return _compareRightPick < 0
            End Get
        End Property

        Public ReadOnly Property CompareLeftRating As Integer
            Get
                Return _compareLeftRating
            End Get
        End Property

        Public ReadOnly Property CompareRightRating As Integer
            Get
                Return _compareRightRating
            End Get
        End Property

        Public ReadOnly Property CompareLeftIsFavorite As Boolean
            Get
                Return _compareLeftFavorite
            End Get
        End Property

        Public ReadOnly Property CompareRightIsFavorite As Boolean
            Get
                Return _compareRightFavorite
            End Get
        End Property

        ''' <summary>Farbetiketten der Vergleichsbilder fuer die beiden direkten Auswahlen.</summary>
        Public ReadOnly Property CompareLeftColorLabel As String
            Get
                Return _compareLeftColorLabel
            End Get
        End Property

        Public ReadOnly Property CompareRightColorLabel As String
            Get
                Return _compareRightColorLabel
            End Get
        End Property

        Public ReadOnly Property IsCompareLeftColorLabelOrange As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#F08A1A", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelRed As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#E74C3C", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelPink As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#F03B88", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelPurple As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#8B5CF6", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelBlue As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#3B82F6", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelCyan As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#0891B2", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelTeal As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#0F766E", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelGreen As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#22C55E", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        Public ReadOnly Property IsCompareLeftColorLabelYellow As Boolean
            Get
                Return String.Equals(_compareLeftColorLabel, "#FACC15", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelOrange As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#F08A1A", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelRed As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#E74C3C", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelPink As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#F03B88", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelPurple As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#8B5CF6", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelBlue As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#3B82F6", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelCyan As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#0891B2", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelTeal As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#0F766E", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelGreen As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#22C55E", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsCompareRightColorLabelYellow As Boolean
            Get
                Return String.Equals(_compareRightColorLabel, "#FACC15", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Bewertung und Favorit beider Flaechen aus dem Katalog nachziehen. Jede Stelle,
        ''' die einen der beiden Pfade aendert, ruft das - sonst zeigen die Marken die Werte des
        ''' vorherigen Bildes.</summary>
        Private Sub LoadCompareMarkers()
            Dim library = LibraryService.Instance
            For Each pane In _comparePanes
                Dim entry = pane.Path
                If entry.Length = 0 Then
                    pane.SetMarkers(0, False, "", 0)
                Else
                    pane.SetMarkers(library.GetRating(entry), library.GetFavorite(entry),
                                    library.GetColorLabel(entry), library.GetPickState(entry))
                End If
            Next
        End Sub

        ''' <summary>Der Eintrag einer Flaeche; leer fuer eine Stelle ausserhalb der Buehne.</summary>
        Private Function PathOfPane(pane As Integer) As String
            If pane < 0 OrElse pane >= _compareFieldCount Then Return ""
            Return _comparePanes(pane).Path
        End Function

        ''' <summary>Sterne setzen. Derselbe Stern nochmal loescht die Bewertung - genauso wie auf
        ''' der Galerie-Kachel.</summary>
        Public Sub SetCompareRating(pane As Integer, sterne As Integer)
            Dim path = PathOfPane(pane)
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            WriteCompareMark(pane, path,
                Sub(library)
                    Dim newValue = If(library.GetRating(path) = sterne, 0, Math.Max(0, Math.Min(5, sterne)))
                    For Each target In WithGalleryPartners(path)
                        library.SetRating(target, newValue)
                    Next
                End Sub)
        End Sub

        ''' <summary>Schreibt eine Angabe zu einer Vergleichsflaeche, hinter Angaben, die noch warten. Den
        ''' bisherigen Stand liest <paramref name="write"/> deshalb erst dann, und aus dem Katalog.</summary>
        Private Sub WriteCompareMark(pane As Integer, path As String, write As Action(Of LibraryService))
            CatalogInputQueue.RunBehind(
                Sub()
                    write(LibraryService.Instance)
                    LoadCompareMarkers()
                    ' Die Fusszeile zeigt die fokussierte Flaeche - sie muss mit, wenn genau die gemeint war.
                    If pane = _focusedComparePane AndAlso PathOfPane(pane) = path Then ApplyCatalogAttributes(path)
                End Sub)
        End Sub

        ''' <summary>Behalten (1) oder Verwerfen (-1) fuer eine Vergleichsflaeche; derselbe Zustand
        ''' noch einmal nimmt die Markierung zurueck.</summary>
        Public Sub ToggleComparePickState(pane As Integer, state As Integer)
            Dim path = PathOfPane(pane)
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            WriteCompareMark(pane, path,
                Sub(library) library.SetPickStateForMany(WithGalleryPartners(path), If(library.GetPickState(path) = state, 0, state), syncToXmp:=True))
        End Sub

        Public Sub ToggleCompareFavorite(pane As Integer)
            Dim path = PathOfPane(pane)
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            WriteCompareMark(pane, path,
                Sub(library)
                    Dim value = Not library.GetFavorite(path)
                    For Each target In WithGalleryPartners(path)
                        library.SetFavorite(target, value)
                    Next
                End Sub)
        End Sub

        ''' <summary>Farbetikett einer Flaeche setzen; die bereits gewaehlte Farbe entfernt es
        ''' wieder, genau wie im Infopanel.</summary>
        Public Sub SetCompareColorLabel(pane As Integer, hex As String)
            Dim path = PathOfPane(pane)
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            Dim wanted = If(hex, "")
            WriteCompareMark(pane, path,
                Sub(library)
                    Dim value = If(String.Equals(library.GetColorLabel(path), wanted, StringComparison.OrdinalIgnoreCase), "", wanted)
                    library.SetColorLabelForMany(WithGalleryPartners(path), value, syncToXmp:=True)
                End Sub)
        End Sub

        Public Sub SetCompareRightColorLabel(hex As String)
            SetCompareColorLabel(1, hex)
        End Sub

        Public Sub SetCompareLeftColorLabel(hex As String)
            SetCompareColorLabel(0, hex)
        End Sub

        ''' <summary>Eine Flaeche loeschen. Danach rueckt nach: bei der RECHTEN kommt das naechste
        ''' Bild dorthin, bei der LINKEN wandert die rechte nach links (samt ihrer bereits geladenen
        ''' Bitmap) und rechts kommt das naechste. So bleibt immer ein Bezugsbild stehen und eine
        ''' Serie laesst sich in einem Zug durchsehen.</summary>
        Public Sub DeleteComparePane(pane As Integer)
            If Not _isCompareMode Then Return
            Dim path = PathOfPane(pane)
            If String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return
            ' Im Ordnervergleich steht eine Flaeche fuer die Datei, nicht fuer eine Variante: dort
            ' geht die Datei samt ihren Varianten, wie bei "Behalten, uebrige loeschen". Der Weg
            ' ueber DeleteEntry loeschte bei einer Datei mit Varianten nur die Standardvariante,
            ' die Datei bliebe und die Gruppe mit ihr.
            If IsFolderCompare Then
                _mainVm.RequestDeletePaths({VariantKey.FileOf(path)}, Sub() AfterDeleteInCompare(pane, path))
                Return
            End If
            DeleteEntry(path, Sub() AfterDeleteInCompare(pane, path))
        End Sub

        Private Sub AfterDeleteInCompare(pane As Integer, geloescht As String)
            ' Liess sich die Datei nicht loeschen, bleibt alles stehen: der Rueckruf kommt auch nach
            ' einem Fehlschlag, und die Flaechen zeigten sonst ein Nachruecken fuer ein Bild, das
            ' weiter auf der Platte liegt.
            If EntryExists(geloescht) Then Return
            ' Im Ordnervergleich ist die Gruppe damit unvollstaendig und faellt heraus
            ' (ViewerViewModelFolderCompare.vb); dort rueckt kein anderes Bild nach.
            If IsFolderCompare Then
                AfterDeleteInFolderCompare()
                Return
            End If
            ' Die Stelle in der Liste MERKEN, bevor der Pfad herausfaellt - "das naechste Bild" ist
            ' genau das, was danach an dieser Stelle steht.
            Dim stelle = _folderPaths.FindIndex(Function(p) String.Equals(p, geloescht, PathIdentity.Comparison))
            ' Mit einer Datei gehen auch die Eintraege ihrer zusaetzlichen Varianten.
            _folderPaths.RemoveAll(Function(p) String.Equals(p, geloescht, PathIdentity.Comparison) OrElse Not EntryExists(p) AndAlso
                                               String.Equals(VariantKey.FileOf(p), VariantKey.FileOf(geloescht), PathIdentity.Comparison))
            _compareSet.RemoveAll(Function(p) Not _folderPaths.Any(Function(f) String.Equals(f, p, PathIdentity.Comparison)))
            LoadFilmstrip(reuseItems:=True)

            If _folderPaths.Count = 0 Then
                ExitCompare(zurueckZumFokus:=False)
                InvalidatePendingBitmapLoad()
                CurrentImage = Nothing
                CurrentImagePath = ""
                CurrentFileName = ""
                _mainVm.BackToGallery(IO.Path.GetDirectoryName(geloescht))
                Return
            End If

            ' Der Inhalt der geloeschten Flaeche faellt weg, die anderen bleiben stehen, wo sie
            ' sind. War es das Bezugsbild, wandert das Bild aus Feld 2 SAMT seinem schon geladenen
            ' Bild in Feld 1 und ist das neue angeheftete (ein zweiter Decode fuer ein Bild, das
            ' schon da ist, waere bei RAW Sekunden); frei ist dann Feld 2.
            _compareLoadCounter += 1
            _comparePanes(pane).Clear()
            Dim hole = _comparePanes(pane)
            If pane = 0 Then
                Dim successor = VisibleComparePanes().Skip(1).FirstOrDefault(Function(p) p.HasEntry)
                If successor IsNot Nothing Then
                    _comparePanes(0).SwapContentWith(successor)
                    hole = successor
                End If
            End If
            ' Flaechen, die einen inzwischen geloeschten Eintrag zeigen (die Varianten der Datei).
            For Each shown In VisibleComparePanes().Where(Function(p) p.HasEntry AndAlso
                         Not _folderPaths.Any(Function(f) String.Equals(f, p.Path, PathIdentity.Comparison))).ToList()
                shown.Clear()
            Next

            ' In die frei gewordene Stelle kommt das Bild, das jetzt an der Stelle des geloeschten
            ' steht. Nie eines, das schon in einem anderen Feld zu sehen ist. Gibt es keines mehr,
            ' ruecken die belegten Flaechen auf, und die leere steht hinten.
            Dim taken = VisibleComparePanes().Where(Function(p) p.HasEntry).Select(Function(p) p.Path).ToList()
            Dim nextEntry = NextCompareCandidates(stelle, taken, 1).FirstOrDefault()
            If nextEntry IsNot Nothing Then SetPaneEntry(hole, nextEntry)
            CompactComparePanes()

            Dim remaining = VisibleComparePanes().Where(Function(p) p.HasEntry).ToList()
            If remaining.Count < 2 Then
                ' Nur noch EIN Bild uebrig - ein Vergleich mit sich selbst hat keinen Sinn.
                Dim bleibt = If(remaining.Count = 1, remaining(0).Path, NextPathFrom(stelle, ""))
                ExitCompare(zurueckZumFokus:=False)
                Dim idx = _folderPaths.FindIndex(Function(p) String.Equals(p, bleibt, PathIdentity.Comparison))
                If idx >= 0 Then WithZoomOfCompare(Sub() LoadPathAt(idx))
                Return
            End If

            SetPinnedPath(_comparePanes(0).Path)
            ' Bei zwei Feldern steht der Fokus danach auf dem Bezugsbild, wie bisher. Bei vier
            ' bleibt er auf der Stelle, an der geloescht wurde, damit eine Serie in einem Zug
            ' durchgesehen werden kann; ist sie leer geblieben, geht er auf das Bezugsbild.
            _focusedComparePane = If(_compareFieldCount = 4 AndAlso pane > 0 AndAlso _comparePanes(pane).HasEntry, pane, 0)
            LoadCompareMarkers()
            AfterComparePaneFocusChanged()
            LoadCompareImages()
            ShowDataOfFocusedPane()
            For Each n In {NameOf(IsImagePinned), NameOf(PinnedFileName),
                           NameOf(PositionText), NameOf(CurrentFilmstripIndex)}
                Me.RaisePropertyChanged(n)
            Next
            MarkCurrentFilmstripItem()
        End Sub

        ''' <summary>Leere Stellen ans Ende: die belegten Flaechen ruecken in ihrer Reihenfolge
        ''' auf. Feld 1 ist danach wieder belegt, solange es ueberhaupt ein Bild gibt.</summary>
        Private Sub CompactComparePanes()
            For i = 0 To _compareFieldCount - 2
                If _comparePanes(i).HasEntry Then Continue For
                Dim later = VisibleComparePanes().Skip(i + 1).FirstOrDefault(Function(p) p.HasEntry)
                If later Is Nothing Then Exit For
                _comparePanes(i).SwapContentWith(later)
            Next
        End Sub

        ''' <summary>Das Bild, das nach dem Loeschen an dieser Stelle steht. Ist die Liste dort zu
        ''' Ende, wird vorne weitergesucht - sonst endete eine Serie am letzten Bild in einer leeren
        ''' Flaeche.</summary>
        Private Function NextPathFrom(stelle As Integer, ausser As String) As String
            If _folderPaths.Count = 0 Then Return ""
            Dim start = Math.Max(0, Math.Min(stelle, _folderPaths.Count - 1))
            For i = 0 To _folderPaths.Count - 1
                Dim k = (start + i) Mod _folderPaths.Count
                If Not String.Equals(_folderPaths(k), ausser, PathIdentity.Comparison) Then Return _folderPaths(k)
            Next
            Return ""
        End Function

        ''' <summary>Die Flaeche, mit der das Bezugsbild tauscht: bei zwei Feldern die rechte, bei
        ''' vier die aktive. -1, wenn die aktive das Bezugsbild selbst ist.</summary>
        Private Function SwapPartnerIndex() As Integer
            If _compareFieldCount = 2 Then Return 1
            Return If(_focusedComparePane > 0, _focusedComparePane, -1)
        End Function

        ''' <summary>Tauschbar, sobald im Bezugsfeld und im Tauschfeld zwei VERSCHIEDENE Bilder
        ''' stehen. Bei vier Feldern ist das Tauschfeld das aktive; ist das Bezugsbild selbst
        ''' aktiv, gibt es nichts zu tauschen.</summary>
        Public ReadOnly Property CanSwapComparePanes As Boolean
            Get
                If Not _isCompareMode OrElse IsFolderCompare Then Return False
                Dim partner = SwapPartnerIndex()
                If partner < 0 Then Return False
                Dim anchor = _comparePanes(0).Path, other = _comparePanes(partner).Path
                Return anchor.Length > 0 AndAlso other.Length > 0 AndAlso
                       Not String.Equals(anchor, other, PathIdentity.Comparison)
            End Get
        End Property

        ''' <summary>Das Bezugsbild wechseln: bei zwei Feldern wird das rechte Bild das neue
        ''' angeheftete und wandert nach links, bei vier das Bild des aktiven Felds in Feld 1; das
        ''' bisher angeheftete kommt an dessen Stelle. Der Weg, wenn man beim Blaettern ein
        ''' besseres Bezugsbild findet.
        '''
        ''' Die Bilder wandern MIT, es wird nichts neu geladen - bei zwei entwickelten RAWs waeren
        ''' das sonst zwei volle Decodes fuer einen Tausch. Der Ladezaehler muss trotzdem hoch:
        ''' laeuft gerade ein Ladevorgang, faellt sein Ergebnis sonst in die inzwischen getauschte
        ''' Flaeche. Was dabei noch fehlte, laedt danach neu.</summary>
        Public Sub SwapComparePanes()
            If Not CanSwapComparePanes Then Return
            Dim partner = SwapPartnerIndex()
            _compareLoadCounter += 1
            _comparePanes(0).SwapContentWith(_comparePanes(partner))

            SetPinnedPath(_comparePanes(0).Path)
            _focusedComparePane = 0
            LoadCompareMarkers()
            ' Das Weiterblaettern haengt bei zwei Feldern am Index der RECHTEN Flaeche - er muss
            ' dem getauschten Bild folgen, sonst springt der naechste Tastendruck an eine fremde
            ' Stelle im Ordner.
            AfterComparePaneFocusChanged()

            ShowDataOfFocusedPane()
            For Each n In {NameOf(IsImagePinned), NameOf(PinnedFileName),
                           NameOf(PositionText), NameOf(CurrentFilmstripIndex)}
                Me.RaisePropertyChanged(n)
            Next
            MarkCurrentFilmstripItem()
            LoadCompareImages()
        End Sub

        ''' <summary>Die rechte Flaeche auf ein anderes Bild setzen. Die linke bleibt stehen, damit
        ''' sie als Bezug taugt.</summary>
        Public Sub SetCompareRight(path As String)
            SetComparePane(1, path)
        End Sub

        ''' <summary>Eine Flaeche auf ein anderes Bild setzen: der Weg des Blaetterns und des
        ''' Filmstreifens. Alle anderen Flaechen bleiben stehen, und geladen wird nur dieses eine
        ''' Bild. Ein Bild, das schon in einem anderen Feld steht, wird nicht gesetzt.</summary>
        Public Sub SetComparePane(pane As Integer, path As String)
            If Not _isCompareMode OrElse IsFolderCompare OrElse String.IsNullOrWhiteSpace(path) Then Return
            If pane < 0 OrElse pane >= _compareFieldCount Then Return
            If Not EntryExists(path) Then Return
            Dim target = _comparePanes(pane)
            If String.Equals(path, target.Path, PathIdentity.Comparison) Then Return
            If IsShownInOtherPane(path, pane) Then Return
            SetPaneEntry(target, path)
            If pane = 0 Then SetPinnedPath(path)
            Me.RaisePropertyChanged(NameOf(CanSwapComparePanes))
            LoadCompareMarkers()
            LoadCompareImages()
            ' Steht der Fokus auf dieser Flaeche, muss auch das Infopanel mit.
            If _focusedComparePane = pane Then ShowDataOfFocusedPane()
        End Sub

        ''' <summary>Vergleich beenden. Standardmaessig springt die Einzelansicht auf das Bild, das
        ''' gerade den Fokus hatte - man schaute es an, also soll es stehen bleiben. Beim normalen
        ''' Oeffnen eines anderen Bildes entfaellt das, sonst laedt der Betrachter zwei nacheinander.</summary>
        Public Sub ExitCompare(Optional zurueckZumFokus As Boolean = True)
            If Not _isCompareMode Then Return
            Dim focusPath = _comparePanes(_focusedComparePane).Path
            ' Der Ordnervergleich endet mit: seine Liste besteht aus den Gruppen, nicht aus einem
            ' Ordner, und das Bild des aktiven Felds steht meist gar nicht darin.
            Dim wasFolderCompare = _folderCompareFolders IsNot Nothing
            _folderCompareFolders = Nothing
            _folderCompareGroups = New List(Of String())()
            _compareLoadCounter += 1
            IsCompareMode = False
            For Each pane In _comparePanes
                pane.Clear()
            Next
            _compareSet.Clear()
            _focusedComparePane = 0
            SyncComparePaneState()
            ' Die Heftung MUSS hier mit fallen: sie ist derselbe Zustand wie der Vergleich, nur
            ' sichtbar gemacht. Blieb sie stehen, sprang der naechste Bildwechsel unvermittelt
            ' zurueck in den Vergleich - und zwar mit dem Ordner des alten angehefteten Bildes,
            ' weil dessen Neuoeffnen den Filmstreifen mitzieht.
            SetPinnedPath("")
            For Each n In {NameOf(FocusedComparePane), NameOf(IsCompareLeftFocused), NameOf(IsCompareRightFocused),
                           NameOf(IsImagePinned), NameOf(PinnedFileName),
                           NameOf(CanDeleteCurrent), NameOf(CanSwapComparePanes),
                           NameOf(HasNoMedia)}
                Me.RaisePropertyChanged(n)
            Next
            If Not zurueckZumFokus OrElse String.IsNullOrEmpty(focusPath) Then Return
            If wasFolderCompare Then
                ' Das Bild des aktiven Felds bleibt stehen, in der Reihe SEINES Ordners.
                If EntryExists(focusPath) Then WithZoomOfCompare(Sub() OpenImage(focusPath))
                Return
            End If
            Dim idx = _folderPaths.FindIndex(Function(pf) String.Equals(pf, focusPath, PathIdentity.Comparison))
            If idx >= 0 Then
                WithZoomOfCompare(Sub() LoadPathAt(idx))
            ElseIf _rejectedPlaces.ContainsKey(focusPath) AndAlso EntryExists(focusPath) Then
                ' Gerade verworfen und deshalb nicht mehr in der Liste: es bleibt trotzdem stehen.
                WithZoomOfCompare(Sub() OpenImage(focusPath, _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName))
            End If
        End Sub

        ''' <summary>Zaehler gegen ueberholte Ladevorgaenge: jede Aenderung an dem, was in den
        ''' Flaechen steht, zaehlt ihn hoch. Ein Auftrag, der danach noch wartet oder rechnet, gibt
        ''' auf, und sein Ergebnis wird verworfen.</summary>
        Private _compareLoadCounter As Integer

        ''' <summary>Laedt, was in den sichtbaren Flaechen noch fehlt: das aktive Feld zuerst, dann
        ''' die uebrigen der Reihe nach, NIE zwei zugleich. Eine Flaeche, deren Bild schon dasteht
        ''' (das Bezugsbild beim Blaettern, ein gewandertes Bild nach Tauschen oder Loeschen), wird
        ''' nicht noch einmal geladen: bei einer RAW waere das je Tastendruck ein zweiter Decode.
        '''
        ''' Eine RAW wird im Vergleich immer entwickelt und geht dafuer durch das Tor, durch das
        ''' jeder Decode der Anwendung geht (DecodeGate). Ueberholt ein neuerer Auftrag diesen,
        ''' bricht auch der laufende LibRaw-Lauf ab (RawDecodeService.RunWhileWanted), statt das
        ''' naechste Bild warten zu lassen. Alles andere ist schnell genug und soll nicht hinter
        ''' Hintergrundarbeit an diesem Tor warten.</summary>
        Private Async Sub LoadCompareImages()
            Dim token = System.Threading.Interlocked.Increment(_compareLoadCounter)
            ' Bei jedem Laden neu gelesen, damit ein umgelegter Schalter beim naechsten Bild wirkt.
            Dim reduced = Not AppSettingsService.Load().CompareRawFullResolution
            Try
                Dim order = VisibleComparePanes().OrderBy(Function(p) If(p.Index = _focusedComparePane, 0, 1)).ToList()
                For Each pane In order
                    Dim entry = pane.Path
                    If entry.Length = 0 OrElse pane.HasCurrentImage Then Continue For
                    Dim loaded As (Bitmap As Bitmap, RawDeveloped As Boolean)
                    If Not RawPreviewService.IsSupportedRaw(VariantKey.FileOf(entry)) Then
                        loaded = Await Task.Run(Function() DecodeViewerBitmapWithState(entry, alwaysDevelop:=True, reducedRawDecode:=reduced))
                    Else
                        loaded = Await Task.Run(
                            Function() DecodeGate.Run(
                                Function() As (Bitmap As Bitmap, RawDeveloped As Boolean)
                                    If token <> System.Threading.Volatile.Read(_compareLoadCounter) Then Return (Nothing, False)
                                    Return RawDecodeService.RunWhileWanted(
                                        Function() token = System.Threading.Volatile.Read(_compareLoadCounter),
                                        Function() DecodeViewerBitmapWithState(entry, alwaysDevelop:=True, reducedRawDecode:=reduced))
                                End Function))
                    End If
                    If Not _isCompareMode OrElse token <> _compareLoadCounter Then
                        loaded.Bitmap?.Dispose()
                        Return
                    End If
                    pane.SetLoadedImage(loaded.Bitmap, entry, loaded.RawDeveloped)
                    If loaded.Bitmap Is Nothing Then pane.MarkLoadFailed()
                    RefreshPaneFocusPeaking(pane)
                    RefreshPaneFocusFrames(pane)
                    ' Beim Ueberfahren kann das Infopanel schon auf diese Flaeche zeigen, waehrend
                    ' ihr Bitmap noch unterwegs ist. Der erste Versuch fand dann bewusst kein Bild
                    ' und kehrte zurueck; sobald es da ist, muss der Versuch nachgeholt werden.
                    If pane.Index = _focusedComparePane Then EnsureHistogramLoaded()
                    If _isFitToWindow Then UpdateFitZoom()
                Next
                CompleteComparePaneOverlays()
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.Vergleich", ex)
            End Try
        End Sub

        ''' <summary>Zeigt ein Bild an. <paramref name="deferFolderContext"/> reicht die Nachbarbilder
        ''' und den Filmstreifen NACH, statt das Bild darauf warten zu lassen - gedacht für den
        ''' Programmstart mit einer Bilddatei, siehe LoadFolderContextDeferred. Wirkt nur ohne
        ''' übergebene Pfadliste: eine mitgelieferte Liste kostet ohnehin keinen Ordnerzugriff.</summary>
        Public Sub OpenImage(imagePath As String, Optional allPaths As List(Of String) = Nothing, Optional cacheScopeId As String = Nothing, Optional cacheScopeName As String = Nothing, Optional deferFolderContext As Boolean = False)
            _isImmichSession = False
            _shownServerItem = Nothing
            _immichSourceAlbumId = Nothing
            RaiseShownFileState()
            ' Der Schluessel einer zusaetzlichen Variante (Services.VariantKey): die Datei wird
            ' geoeffnet, die Variante daneben gemerkt. In der Liste ist jede Variante ein eigener
            ' Eintrag.
            Dim openEntry = imagePath
            Dim openVariantId As String = Nothing
            imagePath = VariantKey.Split(imagePath, openVariantId)
            If Not EntryExists(imagePath) Then Return
            Dim sameVariant = String.Equals(imagePath, _currentImagePath, PathIdentity.Comparison) AndAlso
                              String.Equals(openVariantId, CurrentVariantId, StringComparison.OrdinalIgnoreCase)
            ' Jedes Öffnen entwertet einen noch laufenden, nachgereichten Ordnerkontext.
            _folderContextToken += 1
            EndCrop(imageReplaced:=True)
            ' Ein normales Oeffnen beendet einen laufenden Vergleich - sonst zeigt der Betrachter
            ' beim naechsten Bild aus der Galerie weiter die alten zwei Flaechen. OpenCompare ruft
            ' diese Methode zuerst und setzt den Modus danach wieder.
            ExitCompare(zurueckZumFokus:=False)

            ' Scope nur wirksam, wenn eine explizite Pfadliste (z.B. Suchliste) übergeben wurde; beim
            ' Öffnen aus einem echten Ordner (allPaths=Nothing) gilt der normale ordnerbasierte Cache.
            _thumbCacheScopeId = If(allPaths IsNot Nothing, cacheScopeId, Nothing)
            _thumbCacheScopeName = If(allPaths IsNot Nothing, cacheScopeName, Nothing)
            _currentImagePath = imagePath
            _variantOfPath = imagePath
            _variantId = If(openVariantId, "")
            CurrentImagePath = imagePath
            CurrentFileName = IO.Path.GetFileName(imagePath)
            ResetViewerRotation()
            ScaleX = 1.0
            ApplyZoomForOpenedImage(sameVariant)

            If allPaths IsNot Nothing Then
                _folderPaths = allPaths.
                    Where(Function(p) Not String.IsNullOrEmpty(p)).
                    Distinct(PathIdentity.Comparer).
                    ToList()
                ' Genau die Liste der Galerie in einem Ordner: dann folgt sie deren Abgleich mit der Platte.
                NoteListOrigin("", MatchesGalleryList(_folderPaths))
                _currentIndex = _folderPaths.FindIndex(Function(p) String.Equals(p, openEntry, PathIdentity.Comparison))
                ' Eine Variante, die die Liste nicht fuehrt (gerade angelegt): hinter ihre Datei.
                If _currentIndex < 0 AndAlso VariantKey.IsVariant(openEntry) Then
                    Dim last = _folderPaths.FindLastIndex(Function(p) String.Equals(VariantKey.FileOf(p), imagePath, PathIdentity.Comparison))
                    If last >= 0 Then
                        _folderPaths.Insert(last + 1, openEntry)
                        _currentIndex = last + 1
                    End If
                End If
                ' Ein verworfenes Bild, das noch gezeigt wird (Rueckweg aus dem Editor).
                If _currentIndex < 0 AndAlso RejectedGapIndex() >= 0 Then
                    _currentIndex = Math.Max(0, Math.Min(RejectedGapIndex(), _folderPaths.Count - 1))
                End If
                LoadFilmstrip()
            ElseIf deferFolderContext Then
                ' Leer starten, damit das Bild sofort kommt - die Liste trifft gleich ein.
                NoteListOrigin("", False)
                _folderPaths = New List(Of String)()
                _currentIndex = 0
                LoadFilmstrip()
                LoadFolderContextDeferred(IO.Path.GetDirectoryName(imagePath), openEntry, _folderContextToken)
            Else
                Dim folder = IO.Path.GetDirectoryName(imagePath)
                LoadFolderContext(folder, openEntry)
            End If

            If Not sameVariant OrElse Not IsShowingUnchanged(imagePath) Then LoadBitmap()
            If _isFitToWindow Then UpdateFitZoom()
            UpdateStatus()
            LoadInfoPanelData(imagePath)

            ApplyCatalogAttributes(imagePath)
            Me.RaisePropertyChanged(NameOf(IsRawFile))
            Me.RaisePropertyChanged(NameOf(IsVideoFile))
            Me.RaisePropertyChanged(NameOf(ShowVideoUnavailableNotice))
            Me.RaisePropertyChanged(NameOf(HasNoMedia))
            RaiseShownFileState()

            CurrentIndex = _currentIndex
            ' Von aussen geoeffnet, waehrend eine Diashow laeuft: auch dieses Bild steht die volle Pause.
            RestartSlideshowCountdown()
        End Sub

        ''' <summary>Die Kachel des aktuellen Bildes im Filmstreifen neu holen, ohne das Bild selbst
        ''' neu zu laden: nach dem Speichern im Editor zeigt sie sonst den alten Stand.</summary>
        Friend Sub RefreshCurrentFilmstripThumbnail()
            For Each filmItem In FilmstripItems.Where(Function(i) i IsNot Nothing AndAlso String.Equals(i.FilePath, _currentImagePath, PathIdentity.Comparison))
                filmItem.RefreshFileInfo()
                filmItem.ClearThumbnail()
            Next
        End Sub

        ''' <summary>Fuer den Rueckweg aus dem Editor: zeigt der Betrachter dieses Bild noch, und ist
        ''' die Datei unveraendert? Siehe <see cref="IsShowingUnchanged"/>.</summary>
        Friend Function ShowsUnchanged(path As String) As Boolean
            Return IsShowingUnchanged(path)
        End Function

        Public Sub ReloadCurrentImageFromDisk(Optional evictCurrentThumbnail As Boolean = True)
            If String.IsNullOrEmpty(_currentImagePath) OrElse Not EntryExists(_currentImagePath) Then Return

            If evictCurrentThumbnail Then RefreshCurrentFilmstripThumbnail()

            LoadBitmap()
            If _isFitToWindow Then UpdateFitZoom()
            UpdateStatus()
            LoadInfoPanelData(_currentImagePath)
            Me.RaisePropertyChanged(NameOf(IsRawFile))
            Me.RaisePropertyChanged(NameOf(IsVideoFile))
            Me.RaisePropertyChanged(NameOf(ShowVideoUnavailableNotice))
            Me.RaisePropertyChanged(NameOf(HasNoMedia))
            Me.RaisePropertyChanged(NameOf(CanEdit))
            RaiseBatchButtons()
        End Sub

        ''' <summary>Öffnet eine unabhängige, noch nicht gespeicherte Editor-Vorschau im Viewer.
        ''' OpenImage richtet dabei weiterhin Titel, Informationen und den üblichen Viewer-Zustand
        ''' ein; unmittelbar danach wird sein asynchroner Platten-Ladevorgang ungültig gemacht.
        ''' Sonst würde dessen Ergebnis den aktuellen Editorstand Sekunden später wieder durch die
        ''' Originaldatei ersetzen.</summary>
        Public Sub OpenEditorPreview(imagePath As String, preview As Bitmap)
            If preview Is Nothing Then
                OpenImage(imagePath)
                Return
            End If

            OpenImage(imagePath)
            InvalidatePendingBitmapLoad()
            CurrentImage = preview
            ImageWidth = CInt(preview.Size.Width)
            ImageHeight = CInt(preview.Size.Height)
            If _isFitToWindow Then UpdateFitZoom()
            UpdateStatus()
        End Sub

        ' Öffnet das Bild im Editor mit aktivem Zuschneiden-Werkzeug und übernimmt den im
        ' Viewer per Ziehgeste ausgewählten Bildausschnitt als Vorschlag.
        ''' <summary>Filmstreifen-Pfade für den Editor: in einer Serversitzung nur das aktuelle
        ''' (heruntergeladene) Bild, da _folderPaths dort Pseudo-Pfade enthält, die der Editor nicht
        ''' laden kann. Der Merker heißt aus der Entstehungszeit heraus nach Immich, gilt aber für
        ''' JEDE Serverquelle - Nextcloud eingeschlossen.</summary>
        Private Function EditorFilmstripPaths() As List(Of String)
            If _isImmichSession Then Return New List(Of String) From {_currentImagePath}
            Return _folderPaths.ToList()
        End Function

        Public Async Sub OpenCropInEditor(cropLeft As Double, cropTop As Double, cropRight As Double, cropBottom As Double)
            Try
                If String.IsNullOrEmpty(_currentImagePath) OrElse _mainVm Is Nothing Then Return
                If Not Await OpenCurrentInEditorAsync() Then Return
                If _mainVm.Editor Is Nothing OrElse Not String.Equals(_mainVm.Editor.CurrentImagePath, _currentImagePath, PathIdentity.Comparison) Then Return
                _mainVm.Editor.CurrentTool = EditorTool.Transform
                _mainVm.Editor.SetCropPercentages(cropLeft, cropTop, cropRight, cropBottom)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.OpenCropInEditor", ex)
            End Try
        End Sub

        ''' <summary>Startet das Laden des aktuellen Bildes. Der DECODE laeuft im HINTERGRUND
        ''' (Analyse: vorher synchron auf dem UI-Thread - jeder Bildwechsel fror den
        ''' Viewer fuer die Dekodier-Dauer ein, bei grossen JPEGs/RAWs deutlich spuerbar). Das
        ''' bisherige Bild wird beim Start des neuen Loads entfernt, damit waehrend des
        ''' Dekodierens/Renderns nicht kurz der vorherige Inhalt als aktuelles Bild erscheint;
        ''' ueberholte Ergebnisse verwirft der Lade-Token (schnelles Blaettern startet mehrere Loads, nur der juengste
        ''' gewinnt). Nach der Uebernahme werden Fit-Zoom und Statuszeile NACHGEZOGEN - die
        ''' Aufrufer haben sie direkt nach LoadBitmap nur fuer das noch angezeigte alte Bild
        ''' aktualisiert.</summary>
        ''' <param name="keepShownUntilReady">Neuladen derselben Datei nach einer Aenderung auf der
        ''' Platte (ViewerViewModelDiskWatch.vb): das alte Bild bleibt stehen, bis das neue fertig ist,
        ''' und geht nicht als altes Bild an den Vorlauf.</param>
        Private Sub LoadBitmap(Optional keepShownUntilReady As Boolean = False)
            ' Ein Zuschneiderahmen gehoert zu dem Bild, das gerade ersetzt wird.
            EndCrop(imageReplaced:=True)
            ' Der Beobachter folgt dem Ordner des gezeigten Bildes.
            EnsureDiskWatch()
            ' Bewegtbild: ein laufender Film gehoert zum vorigen Bild, und fuer das neue wird
            ' nachgesehen, ob es eines mit Film ist (ViewerViewModelMotion.vb).
            OnMotionImageChanged()
            ' Das verlassene entwickelte Bild ist beim Weiterblaettern das eine zurueck: es geht an
            ' den Vorlauf der Nachbarbilder, bevor CurrentImage es unten freigaebe.
            If Not keepShownUntilReady Then OfferShownToNeighborPrefetch(_currentImagePath)
            If VideoPreviewService.IsSupportedVideo(_currentImagePath) Then
                ' Laufende Bild-Loads (inkl. FPX-Vollaufloesung) verwerfen - sonst wuerde ein spaet
                ' eintreffendes Bitmap das Video-Layout ueberschreiben.
                InvalidatePendingBitmapLoad()
                CurrentImage = Nothing
                ImageWidth = 0
                ImageHeight = 0
                ' HIER STEHT KEIN RIEGEL MEHR gegen das zweite Laden. Er stand hier, hing an einem
                ' eigenen Merker im Betrachter - und den leert StopVideoPlayback, das der
                ' NICHT-Video-Zweig weiter unten selbst ruft. Ein Element aus Immich oder Nextcloud
                ' laeuft durch BEIDE Zweige, weil es erst nach dem Herunterladen eine Datei ist; der
                ' Merker war beim zweiten Durchlauf also wieder leer, und geladen wurde erneut. So
                ' kam der Absturz an 0.9.42 zurueck, mit zwei gleichen "geladen"-Zeilen im Protokoll.
                '
                ' Die Frage gehoert dorthin, wo die Antwort nicht veralten kann: an den Spieler
                ' selbst (MpvPlayer.LoadCore). Dieser Weg darf deshalb gefahrlos so oft laufen, wie
                ' seine sieben Aufrufer ihn rufen.
                '
                ' Ein erster Ladeauftrag, der mangels Ausgabeflaeche liegen blieb, geht weiterhin
                ' nicht verloren: den holt LoadPending nach (StartPendingVideoAutoplay).
                '
                ' Bis der Film laeuft, steht seine Kachel ueber der Flaeche: sonst zeigte sie das
                ' erste Bild, und das ist bei vielen Filmen schwarz (ViewerViewModelVideoPoster.vb).
                BeginVideoPoster(_currentImagePath)
                LoadVideo(_currentImagePath)
                Return
            End If

            StopVideoPlayback()
            Dim token = System.Threading.Interlocked.Increment(_bitmapLoadToken)
            _keepShownLoadToken = If(keepShownUntilReady, token, -1)
            Dim path = _currentImagePath
            SetBitmapLoading(True)
            ' Die Kachel des vorigen Bildes geht mit ihm: lief dessen Laden noch, hat der Aufruf
            ' oben nichts geaendert und sie stuende sonst unter dem neuen Bild.
            TransitionImage = Nothing
            ' Bildwechsel atomar anzeigen: das alte Bitmap darf nicht waehrend des neuen
            ' Decode-/Render-Vorgangs als scheinbar aktuelles Bild stehen bleiben. Der Ladezustand
            ' wird erst sichtbar, wenn CurrentImage Nothing ist (ShowBitmapLoading).
            ' IN DER DIASHOW GILT DAS NICHT: dort stand sonst zwischen zwei RAWs eine schwarze
            ' Flaeche, solange LibRaw entwickelte. Das alte Bild bleibt stehen, bis das neue da ist;
            ' ApplyLoadedBitmap tauscht es dann in einem Schritt aus.
            If Not _slideshowSession AndAlso Not keepShownUntilReady Then
                CurrentImage = Nothing
                ImageWidth = 0
                ImageHeight = 0
            End If
            RunBitmapLoad(path, token, FpxService.IsFpx(path))
        End Sub

        ''' Verwirft ein eventuell laufendes asynchrones Bild-Laden (Bildwechsel auf Video,
        ''' Loeschen/Freigeben der Datei) - ohne das koennte ein spaetes Decode-Ergebnis ein
        ''' bewusst geleertes CurrentImage wieder "auferstehen" lassen.
        Private Sub InvalidatePendingBitmapLoad()
            System.Threading.Interlocked.Increment(_bitmapLoadToken)
            SetBitmapLoading(False)
        End Sub

        Private Async Sub RunBitmapLoad(path As String, token As Integer, isFpx As Boolean)
            Dim bmp As Bitmap = Nothing
            Dim rawDeveloped = False
            Dim reduced = True
            Dim shownKey As Task(Of String) = Nothing
            ' Die Aenderungszeit VOR dem Decode: aendert sich die Datei waehrenddessen, passt das Bild
            ' nicht mehr zu ihr, und die Uebergabe an den Editor verwirft es.
            Dim writeTime = DateTime.MinValue
            Dim fileLength = -1L
            Try
                Dim info As New FileInfo(path)
                writeTime = info.LastWriteTimeUtc
                If info.Exists Then fileLength = info.Length
            Catch
            End Try
            Try
                ' Bei jedem Laden neu gelesen, damit ein umgelegter Schalter beim naechsten Bild wirkt.
                reduced = Not AppSettingsService.Load().ViewerRawFullResolution
                ' In der Diashow ist das naechste Bild womoeglich schon entwickelt, oder es wird
                ' gerade entwickelt (StartSlideshowPrefetch): dann dieses Ergebnis, kein zweiter Lauf.
                Dim prefetched = TakeSlideshowPrefetch(path, reduced)
                If prefetched IsNot Nothing Then
                    Dim early = Await prefetched
                    ' Ohne seine Bearbeitung vorentwickelt (nicht lesbar): neu, vielleicht geht es jetzt.
                    If early.Bitmap IsNot Nothing AndAlso early.WriteTime = writeTime AndAlso Not LacksUnreadableRecipe(early.Bitmap) Then
                        bmp = early.Bitmap
                        rawDeveloped = early.RawDeveloped
                    Else
                        early.Bitmap?.Dispose()
                    End If
                End If
                ' Beim Blaettern von Hand: das Bild ist womoeglich schon vorentwickelt oder laeuft
                ' gerade vor (ViewerNeighborPrefetch). Der Schluessel, unter dem das Ergebnis gilt,
                ' entsteht neben dem Decode und geht beim Weiterblaettern mit dem Bild an den Vorlauf.
                shownKey = Nothing
                If _neighborPrefetch IsNot Nothing AndAlso bmp Is Nothing AndAlso Not VariantKey.IsVariant(ItemPathFor(path)) Then
                    Dim taken = Await _neighborPrefetch.TakeAsync(path, reduced)
                    If LacksUnreadableRecipe(taken.Bitmap) Then
                        taken.Bitmap.Dispose()
                    ElseIf taken.Bitmap IsNot Nothing Then
                        bmp = taken.Bitmap
                        rawDeveloped = taken.RawDeveloped
                        shownKey = Task.FromResult(taken.Key)
                    End If
                End If
                If bmp Is Nothing AndAlso IsNeighborPrefetchAllowed() AndAlso Not VariantKey.IsVariant(ItemPathFor(path)) AndAlso
                   RawPreviewService.IsSupportedRaw(path) Then
                    Dim generation = AppSettingsService.Generation
                    shownKey = Task.Run(Function() ViewerNeighborPrefetch.KeyFor(path, reduced, generation))
                End If
                If bmp Is Nothing Then
                    Dim recipeKey = ItemPathFor(path)
                    ' Bei einer Entwicklung dauert der Decode unten noch; solange bleibt die
                    ' Flaeche leer. SeedTransitionFromTile holt bis dahin die fertige
                    ' Galerie-Kachel als Uebergangsbild herein, ohne auf sie zu warten.
                    SeedTransitionFromTile(path, recipeKey, token, writeTime)
                    Dim decoded = Await Task.Run(Function() DecodeViewerBitmapUnlessStale(path, reduced, token, recipeKey))
                    bmp = decoded.Bitmap
                    rawDeveloped = decoded.RawDeveloped
                End If
            Catch
                bmp = Nothing
            End Try

            ' Ein Neuladen nach einer Aenderung auf der Platte, das scheitert (die Datei war doch noch
            ' nicht fertig geschrieben): das alte Bild bleibt stehen statt einer leeren Flaeche, und
            ' es wird spaeter noch einmal versucht (ViewerViewModelDiskWatch.vb).
            If bmp Is Nothing AndAlso token = _keepShownLoadToken AndAlso _currentImage IsNot Nothing AndAlso
               token = System.Threading.Volatile.Read(_bitmapLoadToken) Then
                SetBitmapLoading(False)
                OnKeptDiskReloadFailed()
                Return
            End If
            If Not ApplyLoadedBitmap(token, bmp) Then Return
            ' Ein Rahmen, der noch auf dem stehen gebliebenen oder vorlaeufigen Bild begann.
            EndCrop(imageReplaced:=True)
            If token = _keepShownLoadToken Then _diskReloadRetries = 0
            NoteShownFileStamp(path, writeTime, fileLength)
            _rawDevelopedImage = If(rawDeveloped, bmp, Nothing)
            Me.RaisePropertyChanged(NameOf(IsRawDeveloped))
            _mainVm?.RefreshWindowTitle()
            _editorHandoffSource = If(QualifiesForEditorHandoff(path), bmp, Nothing)
            _editorHandoffPath = path
            _editorHandoffWriteTimeUtc = writeTime
            _shownBitmapPath = path
            SetBitmapLoading(False)
            RefreshCropSupport(path, token)
            ' Das Analysebild entsteht aus dem Bild, das jetzt angezeigt wird (siehe
            ' EnsureHistogramLoaded) - es wartet also auf genau diesen Moment.
            EnsureHistogramLoaded()
            ' FPX: das schnelle Komposit steht - die volle, nun identische Szenenfassung zieht mit
            ' demselben Token nach.
            If isFpx AndAlso bmp IsNot Nothing Then LoadFpxFullResolutionBitmapAsync(path, token)
            ' In der Diashow geht niemand in den Editor; das Vorwaermen dafuer stuende dem
            ' Entwickeln des naechsten Bildes nur im Weg (ein Decode zur Zeit, DecodeGate).
            ' Mit dem Vorlauf der Nachbarbilder in voller Aufloesung waermt dieser nach seinen Zielen vor.
            If RawPreviewService.IsSupportedRaw(path) AndAlso Not _slideshowSession AndAlso
               Not NeighborPrefetchWarmsEditor(reduced) Then WarmRawCacheAfterDwellAsync(path, token)
            If _isSlideshowPlaying AndAlso bmp IsNot Nothing Then StartSlideshowPrefetch()
            ' Die Nachbarbilder vorentwickeln, jetzt, wo dieses Bild steht.
            _shownPrefetchKey = If(rawDeveloped AndAlso Not LacksUnreadableRecipe(bmp), shownKey, Nothing)
            _shownPrefetchReduced = reduced
            ScheduleNeighborPrefetch(path, reduced, bmp)
        End Sub

        ' ── Das naechste Bild der Diashow vorab entwickeln ───────────────────────
        '
        ' Zwischen zwei RAWs stand die Flaeche schwarz, solange LibRaw entwickelte. Steht ein Bild der
        ' Diashow, beginnt deshalb schon der Decode des naechsten - ueber dasselbe Tor (DecodeGate),
        ' also nie neben einem anderen Decode. Kommt der Wechsel, nimmt RunBitmapLoad das fertige
        ' oder noch laufende Ergebnis (TakeSlideshowPrefetch). Blaettert man woanders hin oder endet
        ' die Diashow, wird es verworfen; ein laufender LibRaw-Lauf bricht dann ab
        ' (RawDecodeService.RunWhileWanted ueber _slideshowPrefetchToken).

        Private _slideshowPrefetchToken As Integer
        Private _slideshowPrefetchPath As String
        Private _slideshowPrefetchReduced As Boolean
        Private _slideshowPrefetchTask As Task(Of (Bitmap As Bitmap, RawDeveloped As Boolean, WriteTime As DateTime))

        ''' <summary>Das Bild, das die Diashow als naechstes zeigt, ohne die Runde weiterzudrehen:
        ''' der Reihe nach das folgende (der Streifen laeuft ringsum), gemischt der Kopf der Runde.
        ''' Nothing fuer ein Video, eine fehlende Datei oder wenn es nur ein Bild gibt.</summary>
        Private Function PeekNextSlideshowPath() As String
            If _folderPaths.Count < 2 OrElse _currentIndex < 0 OrElse _currentIndex >= _folderPaths.Count Then Return Nothing
            Dim gapIndex = RejectedGapIndex()
            Dim currentPath = If(gapIndex >= 0, CurrentItemPath, _folderPaths(_currentIndex))
            Dim nextPath As String = Nothing
            If IsSlideshowShuffle Then
                If _slideshowShuffleQueue.Count = 0 Then RefillSlideshowShuffleQueue(currentPath)
                nextPath = _slideshowShuffleQueue.FirstOrDefault(
                    Function(p) Not String.Equals(p, currentPath, PathIdentity.Comparison) AndAlso
                                _folderPaths.Exists(Function(f) String.Equals(f, p, PathIdentity.Comparison)))
            Else
                nextPath = _folderPaths(If(gapIndex >= 0, gapIndex, _currentIndex + 1) Mod _folderPaths.Count)
            End If
            If String.IsNullOrEmpty(nextPath) OrElse VideoPreviewService.IsSupportedVideo(nextPath) OrElse Not EntryExists(nextPath) Then Return Nothing
            ' Eine zusaetzliche Variante wird nicht vorgeladen: das Vorgeladene haengt am Pfad der Datei.
            If VariantKey.IsVariant(nextPath) Then Return Nothing
            Return nextPath
        End Function

        Private Sub StartSlideshowPrefetch()
            If _isCompareMode OrElse _isImmichSession Then Return
            Dim nextPath = PeekNextSlideshowPath()
            If nextPath Is Nothing Then Return
            Dim reduced = Not AppSettingsService.Load().ViewerRawFullResolution
            If _slideshowPrefetchTask IsNot Nothing AndAlso reduced = _slideshowPrefetchReduced AndAlso
               String.Equals(nextPath, _slideshowPrefetchPath, PathIdentity.Comparison) Then Return
            DiscardSlideshowPrefetch()
            Dim token = System.Threading.Interlocked.Increment(_slideshowPrefetchToken)
            _slideshowPrefetchPath = nextPath
            _slideshowPrefetchReduced = reduced
            Dim wanted = Function() token = System.Threading.Volatile.Read(_slideshowPrefetchToken)
            _slideshowPrefetchTask = Task.Run(
                Function() As (Bitmap As Bitmap, RawDeveloped As Boolean, WriteTime As DateTime)
                    Try
                        Dim writeTime = File.GetLastWriteTimeUtc(nextPath)
                        If Not WillDevelopRawInViewer(nextPath) Then
                            Dim quick = DecodeViewerBitmapWithState(nextPath, reducedRawDecode:=reduced)
                            Return (quick.Bitmap, quick.RawDeveloped, writeTime)
                        End If
                        Dim developed = DecodeGate.Run(
                            Function() As (Bitmap As Bitmap, RawDeveloped As Boolean)
                                If Not wanted() Then Return (Nothing, False)
                                Return RawDecodeService.RunWhileWanted(
                                    wanted, Function() DecodeViewerBitmapWithState(nextPath, reducedRawDecode:=reduced))
                            End Function)
                        Return (developed.Bitmap, developed.RawDeveloped, writeTime)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Viewer.SlideshowPrefetch", ex)
                        Return (Nothing, False, DateTime.MinValue)
                    End Try
                End Function)
        End Sub

        ''' <summary>Gibt den Vorab-Decode fuer <paramref name="path"/> heraus, fertig oder noch
        ''' laufend, oder Nothing. Ein Vorab-Decode fuer ein anderes Bild wird dabei verworfen. Der
        ''' Token bleibt beim Herausgeben stehen, sonst braeche der laufende Decode ab.</summary>
        Private Function TakeSlideshowPrefetch(path As String, reduced As Boolean) As Task(Of (Bitmap As Bitmap, RawDeveloped As Boolean, WriteTime As DateTime))
            If _slideshowPrefetchTask IsNot Nothing AndAlso reduced = _slideshowPrefetchReduced AndAlso
               String.Equals(path, _slideshowPrefetchPath, PathIdentity.Comparison) Then
                Dim taken = _slideshowPrefetchTask
                _slideshowPrefetchTask = Nothing
                _slideshowPrefetchPath = Nothing
                Return taken
            End If
            DiscardSlideshowPrefetch()
            Return Nothing
        End Function

        ''' <summary>Verwirft den Vorab-Decode: ein laufender LibRaw-Lauf bricht ab, ein fertiges
        ''' Bild wird freigegeben, sobald es da ist.</summary>
        Private Sub DiscardSlideshowPrefetch()
            System.Threading.Interlocked.Increment(_slideshowPrefetchToken)
            Dim pending = _slideshowPrefetchTask
            _slideshowPrefetchTask = Nothing
            _slideshowPrefetchPath = Nothing
            If pending IsNot Nothing Then
                pending.ContinueWith(Sub(t)
                                         If t.Status = TaskStatus.RanToCompletion Then t.Result.Bitmap?.Dispose()
                                     End Sub, TaskScheduler.Default)
            End If
        End Sub

        ''' <summary>Wie lange eine RAW im Betrachter stehen muss, bevor ihr Decode fuer den Editor
        ''' vorgewaermt wird. Kuerzer hiesse beim Blaettern staendig vorwaermen und den
        ''' Zwischenspeicher (er haelt nur ein Bild) staendig umwerfen.</summary>
        Private Const RawWarmDwellMs As Integer = 1500

        ''' <summary>Bleibt eine RAW stehen, fuellt ein Decode im Hintergrund den 16-Bit-
        ''' Zwischenspeicher, damit der Wechsel in den Editor ihn trifft (gemessen bei 33 MP: das
        ''' Oeffnen spart rund 1,5 s). Der Betrachter zeigt ab Werk die eingebettete Vorschau oder
        ''' entwickelt in halber Groesse, und beides fuellt diesen Speicher nicht.
        '''
        ''' Ein Bildwechsel ueberholt den Auftrag: vor der Wartezeit, danach und noch einmal unter
        ''' der Schleuse wird der Token gefragt. Laeuft LibRaw schon, bricht es beim naechsten
        ''' Fortschrittsrueckruf ab (RawDecodeService.RunWhileWanted). Wer gleich in den Editor
        ''' wechselt, behaelt denselben Token, wartet auf denselben Lauf und bekommt dessen Daten.</summary>
        Private Async Sub WarmRawCacheAfterDwellAsync(path As String, token As Integer)
            ' Derselbe Weg wie aus der Galerie (EditorRawWarm). Als Arbeit, die weicht: das
            ' Vorwaermen bringt den Vorlauf der Nachbarbilder nicht zum Abbruch, beide stehen
            ' nacheinander in der Schleuse. Ueberholt nur durch einen Bildwechsel; wer gleich in
            ' den Editor wechselt, behaelt den Token und bekommt dessen Daten.
            Try
                Await EditorRawWarm.WarmAfterDwellAsync(path, RawWarmDwellMs,
                    Function() token = System.Threading.Volatile.Read(_bitmapLoadToken),
                    yieldToWaiting:=False, logSource:="Viewer.RawWarm",
                    describe:=Function() $"token={token}; jetzt={System.Threading.Volatile.Read(_bitmapLoadToken)}")
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.WarmRawCache", ex)
            End Try
        End Sub

        ' Zu welcher Datei das angezeigte Bild gehoert. Waehrend des Ladens steht hier noch die
        ' vorige; das Analysebild wartet deshalb, bis beide uebereinstimmen.
        Private _shownBitmapPath As String

        ' Das zuletzt geladene Bild, wenn es sich zur Uebergabe an den Editor eignet (siehe
        ' TakeFullSizeSourceForEditor). Nur eine Referenz auf CurrentImage, keine Kopie.
        Private _editorHandoffSource As Bitmap
        Private _editorHandoffPath As String
        Private _editorHandoffWriteTimeUtc As DateTime

        ''' <summary>Zeigt der Betrachter dieses Bild schon, und ist die Datei seitdem unveraendert?
        ''' Dann braucht ein erneutes Oeffnen nicht neu zu dekodieren. Der Fall ist die Rueckkehr
        ''' aus dem Editor ohne Speichern: vorher las der Betrachter die Datei dann noch einmal, bei
        ''' einer HEIC eine halbe Sekunde (Nutzerbefund).
        '''
        ''' Nur fuer Bilder, die der Betrachter ohne Rezept zeigt (<see cref="QualifiesForEditorHandoff"/>):
        ''' bei einem RAW, einem Buendel oder einer gedrehten PSD haengt das gezeigte Bild an der
        ''' Beistelldatei, und die kann der Editor geaendert haben, ohne die Datei selbst anzufassen.
        ''' Hat er gespeichert, ist die Aenderungszeit eine andere, und es wird neu geladen.</summary>
        Private Function IsShowingUnchanged(path As String) As Boolean
            If CurrentImage Is Nothing OrElse _isBitmapLoading Then Return False
            If Not Object.ReferenceEquals(CurrentImage, _editorHandoffSource) Then Return False
            If Not String.Equals(path, _shownBitmapPath, StringComparison.Ordinal) OrElse
               Not String.Equals(path, _editorHandoffPath, StringComparison.Ordinal) Then Return False
            If Not QualifiesForEditorHandoff(path) Then Return False
            Try
                Return File.GetLastWriteTimeUtc(path) = _editorHandoffWriteTimeUtc
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Ist das Bild, das der Betrachter fuer diese Datei dekodiert, dasselbe, das der
        ''' Editor selbst dekodieren wuerde, und zwar in voller Groesse?
        '''
        ''' NEIN fuer RAW: dort zeigt der Betrachter die eingebettete Vorschau oder das fertig
        ''' entwickelte Bild samt Rezept, je nach Einstellung auch halb so gross (half_size); seine
        ''' volle Entwicklung erreicht den Editor ohnehin ueber den Zwischenspeicher von
        ''' RawDecodeService. NEIN fuer ein Buendel (gezeigt wird das Komposit), fuer SVG (gerendert
        ''' in Anzeigegroesse) und fuer jedes Bild mit Rezept daneben (der Betrachter zeigt es fertig
        ''' gerechnet, der Editor rechnet das Rezept selbst auf die Quelle). Alles andere dekodiert
        ''' der Betrachter voll, ohne Rezept und ohne Verkleinerung.</summary>
        Friend Shared Function QualifiesForEditorHandoff(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            If RawPreviewService.IsSupportedRaw(path) OrElse FpxService.IsFpx(path) OrElse
               SvgPreviewService.IsSupportedSvg(path) OrElse VideoPreviewService.IsSupportedVideo(path) Then Return False
            ' Affinity: der Editor arbeitet auf einem eigenen Grundbild, nicht auf dieser Datei,
            ' und aus ihr selbst gibt ImageProcessor kein Bild.
            If AffinityPreviewService.IsSupportedAffinity(path) Then Return False
            If RawSidecarService.HasRecipeBeside(path) Then Return False
            Return True
        End Function

        ''' <summary>Das Analysebild zu einer Datei, die gerade NICHT angezeigt wird (Galerie): aus
        ''' dem Bild, das der Betrachter fuer sie zeigen wuerde, also bei einem RAW mit Rezept und
        ''' in der Groesse seiner Einstellung (siehe EnsureHistogramLoaded). Wo der Betrachter nichts
        ''' anderes zeigt als den Decode der Datei (QualifiesForEditorHandoff), wird direkt dekodiert;
        ''' das ist nachweislich dasselbe Bild. Frueher war die Quelle hier immer der volle Decode
        ''' ohne Rezept, bei einem RAW also die volle Entwicklung.</summary>
        Friend Shared Function BuildScopeImageAsShown(path As String, width As Integer, height As Integer) As Bitmap
            Dim settings = AppSettingsService.Load()
            Dim reduced = Not settings.ViewerRawFullResolution
            Dim sidecarTicks = 0L
            Try
                Dim sidecar = RawSidecarService.SidecarPathFor(path)
                If Not String.IsNullOrEmpty(sidecar) AndAlso EntryExists(sidecar) Then sidecarTicks = File.GetLastWriteTimeUtc(sidecar).Ticks
            Catch
            End Try
            ' Alles, was das gezeigte Bild veraendert: Datei, Rezept, Groesse der RAW-Entwicklung und
            ' ob ueberhaupt entwickelt wird.
            Dim key = $"shownfile:{ScopeImageCache.FileSourceKey(path)}|{sidecarTicks}|{reduced}|{settings.DevelopRawInViewer}|{settings.DevelopRawInViewerWithoutRecipe}"
            Return ImageProcessor.BuildScopeImage(key,
                Function() As SkiaSharp.SKBitmap
                    If QualifiesForEditorHandoff(path) Then Return ImageProcessor.DecodeWorkingImage(path)
                    Using shown = DecodeViewerBitmap(path, reducedRawDecode:=reduced)
                        Return If(shown Is Nothing, Nothing, ImageOrientationService.ToSkBitmap(shown))
                    End Using
                End Function, width, height)
        End Function

        ''' <summary>Das gerade gezeigte Bild als Skia-Bitmap fuer den Editor (Besitz beim Aufrufer),
        ''' wenn es zu <paramref name="path"/> gehoert und sich eignet, sonst Nothing. Die Pixel
        ''' werden kopiert (ImageOrientationService.ToSkBitmap); der Betrachter behaelt sein Bild.
        ''' Ob es wirklich voll aufgeloest ist, prueft der Uebergabeplatz noch einmal am Dateikopf
        ''' (DecodedImageHandoff).</summary>
        Friend Function TakeFullSizeSourceForEditor(path As String) As (Bitmap As SkiaSharp.SKBitmap, WriteTimeUtc As DateTime)
            Dim source = _editorHandoffSource
            If source Is Nothing OrElse Not Object.ReferenceEquals(source, CurrentImage) Then Return (Nothing, DateTime.MinValue)
            If Not String.Equals(path, _editorHandoffPath, StringComparison.Ordinal) Then Return (Nothing, DateTime.MinValue)
            Try
                Return (ImageOrientationService.ToSkBitmap(source), _editorHandoffWriteTimeUtc)
            Catch
                Return (Nothing, DateTime.MinValue)
            End Try
        End Function

        ''' <summary>Uebernimmt ein fertig dekodiertes Bitmap, WENN der Token noch aktuell ist -
        ''' sonst wird es verworfen (False). Zieht Fit-Zoom und Status nach.</summary>
        Private Function ApplyLoadedBitmap(token As Integer, bmp As Bitmap) As Boolean
            If token <> System.Threading.Volatile.Read(_bitmapLoadToken) Then
                bmp?.Dispose()
                Return False
            End If

            If bmp Is Nothing Then
                CurrentImage = Nothing
                ImageWidth = 0
                ImageHeight = 0
            Else
                CurrentImage = bmp
                ImageWidth = CInt(bmp.Size.Width)
                ImageHeight = CInt(bmp.Size.Height)
            End If
            If _isFitToWindow Then UpdateFitZoom()
            UpdateStatus()
            Return True
        End Function

        ''' <summary>Legt die schon fertige Galerie-Kachel eines Bildes als Uebergangsbild auf,
        ''' solange seine Entwicklung noch rechnet, statt die Flaeche in der Zwischenzeit leer zu
        ''' lassen.
        '''
        ''' Zwischen LoadBitmap (leere Flaeche) und dem fertigen Decode vergeht bei einer Entwicklung
        ''' - RAW, RAW-Variante oder Nicht-RAW mit Rezept daneben - spuerbar Zeit. Liegt die Kachel
        ''' fuer genau dieses Bild schon im Cache, ueberbrueckt sie die Wartezeit: dieselbe Aufnahme,
        ''' nur in Kachelgroesse.
        '''
        ''' DIE KACHEL IST NICHT DAS BILD. Sie liegt in <see cref="TransitionImage"/> und nicht in
        ''' <see cref="CurrentImage"/>: Masse in der Statuszeile, Zoom, Histogramm, Peaking,
        ''' Gesichtsrahmen und die Uebergabe an den Editor haengen am gezeigten Bild und sollen die
        ''' Kachel nie fuer es halten. Die Ladeanzeige weicht ihr (<see cref="ShowBitmapLoading"/>):
        ''' das Uebergangsbild ist eine bewusst eingeschaltete Einstellung
        ''' (AppSettings.ViewerTransitionTile, ab Werk aus). Weg ist die Kachel, sobald das Laden endet (<see cref="SetBitmapLoading"/>)
        ''' oder ein anderes Bild beginnt (<see cref="LoadBitmap"/>).
        '''
        ''' Gelesen wird im HINTERGRUND: die Frage nach Datei und Beistelldatei und das Lesen der
        ''' Kachel sind Plattenzugriffe, und auf einer Netzfreigabe hielten sie sonst bei jedem
        ''' Blaettern die Oberflaeche an. Die Entwicklung wartet nicht darauf; kommt die Kachel
        ''' erst nach ihr, wird sie verworfen.
        '''
        ''' Nur die GENAUE Kachel zaehlt, keine veraltete: nach einer Bearbeitung stuende sonst
        ''' kurz der alte Stand da. Und nur bei "Einpassen": die Kachel fuellt die Flaeche, bei
        ''' einem festen Zoom spraenge das Bild beim Wechsel auf das volle Ergebnis.
        '''
        ''' Schnell geladene Bilder (eingebettete Vorschau, normales JPEG) bleiben bewusst aussen vor:
        ''' ein Uebergangsbild waere dort beim Blaettern nur ein Flackern.</summary>
        ''' <param name="path">Datei des Bildes.</param>
        ''' <param name="recipeKey">Pfad oder Varianten-Schluessel; nach genau diesem Schluessel
        ''' legt die Galerie ihre Kachel an, nach der sie hier sucht.</param>
        ''' <param name="token">Der Lade-Token des Bildes, fuer das hier gesetzt wird.</param>
        ''' <param name="writeTime">Aenderungszeit der Datei, wie schon vor dem Decode gelesen.</param>
        Private Async Sub SeedTransitionFromTile(path As String, recipeKey As String,
                                                 token As Integer, writeTime As DateTime)
            If _slideshowSession OrElse Not _isFitToWindow Then Return

            Dim scopeId = _thumbCacheScopeId
            Dim scopeName = _thumbCacheScopeName
            Dim tile As Bitmap = Nothing
            Try
                tile = Await Task.Run(Function() LoadExactTileOfDevelopedImage(path, recipeKey, writeTime, scopeId, scopeName))
            Catch
                tile = Nothing
            End Try
            If tile Is Nothing Then Return

            ' Wer inzwischen weitergeblaettert hat oder das volle Bild schon sieht, braucht die
            ' Kachel nicht mehr.
            If token <> System.Threading.Volatile.Read(_bitmapLoadToken) OrElse
               Not _isBitmapLoading OrElse _currentImage IsNot Nothing Then
                tile.Dispose()
                Return
            End If
            TransitionImage = tile
        End Sub

        ''' <summary>Die genaue Galerie-Kachel eines Bildes, das der Betrachter gleich entwickelt,
        ''' sonst Nothing. Fasst Datei und Beistelldatei an und gehoert deshalb nicht auf den
        ''' Oberflaechenfaden.
        '''
        ''' Nur fuer Bilder, die entwickelt werden: fuer sie legt die Galerie ihre Kachel aus der
        ''' Entwicklung an, darum zeigt sie in der Regel dasselbe wie das Ergebnis. Die Ausnahme ist
        ''' eine unbearbeitete RAW, die nur der Betrachter entwickelt und die Galerie nicht: ihre
        ''' genaue Kachel ist die Vorschau der Kamera, es steht also kurz deren Darstellung da.</summary>
        Friend Shared Function LoadExactTileOfDevelopedImage(path As String, recipeKey As String,
                                                             writeTime As DateTime,
                                                             scopeId As String, scopeName As String) As Bitmap
            ' Ab Werk aus: dann bleibt die Flaeche wie bisher leer, bis das Bild fertig ist. Hier
            ' gelesen und nicht beim Aufrufer, damit ein umgelegter Schalter beim naechsten Bild wirkt.
            If Not AppSettingsService.Load().ViewerTransitionTile Then Return Nothing
            Dim key = If(recipeKey, path)
            Dim willDevelop = VariantKey.IsVariant(key) OrElse WillDevelopRawInViewer(path) OrElse
                              (Not RawPreviewService.IsSupportedRaw(path) AndAlso RawSidecarService.HasRecipeBeside(key))
            If Not willDevelop Then Return Nothing

            Dim fileSize As Long = 0
            Try
                fileSize = New FileInfo(path).Length
            Catch
            End Try

            Dim isExact As Boolean = False
            Dim tile = ThumbnailCacheService.LoadCached(key, writeTime, fileSize,
                                                        False, isExact, Nothing, scopeId, scopeName)
            If tile IsNot Nothing AndAlso Not isExact Then
                tile.Dispose()
                Return Nothing
            End If
            Return tile
        End Function

        ''' <summary>Wie <see cref="DecodeViewerBitmap"/>, aber ein Auftrag, den ein Bildwechsel
        ''' schon ueberholt hat, rechnet nicht mehr.
        '''
        ''' Beim Blaettern stellt jedes Bild einen Auftrag an <see cref="DecodeGate"/>, und vorher
        ''' rechnete jeder davon seine ganze RAW-Entwicklung, bevor der naechste drankam - der
        ''' Betrachter verwarf das Ergebnis erst danach (<see cref="ApplyLoadedBitmap"/>). Wer schnell
        ''' durch fuenf RAWs blaetterte, wartete auf vier Entwicklungen, die niemand mehr sah.
        ''' Jetzt wartet der Auftrag SELBST an der Schleuse und fragt danach seinen Token; ist er
        ''' ueberholt, gibt er sie sofort wieder frei. Die Aufrufe darin kommen durch, weil die
        ''' Schleuse denselben Faden wieder hineinlaesst.
        '''
        ''' Nur fuer eine RAW, die entwickelt wird: alles andere ist schnell genug, und eine
        ''' eingebettete Vorschau soll nicht hinter Hintergrundarbeit (Gesichter, Kacheln) an der
        ''' Schleuse warten.</summary>
        Private Function DecodeViewerBitmapUnlessStale(path As String, reduced As Boolean, token As Integer,
                                                       Optional recipeKey As String = Nothing) As (Bitmap As Bitmap, RawDeveloped As Boolean)
            ' Eine zusaetzliche Variante wird immer entwickelt: die Vorschau der Kamera zeigte fuer
            ' jede Variante dasselbe Bild.
            Dim isVariant = VariantKey.IsVariant(recipeKey)
            If Not isVariant AndAlso Not WillDevelopRawInViewer(path) Then Return DecodeViewerBitmapWithState(path, reducedRawDecode:=reduced)
            If isVariant AndAlso Not RawPreviewService.IsSupportedRaw(path) Then
                Return DecodeViewerBitmapWithState(path, reducedRawDecode:=reduced, recipeKey:=recipeKey)
            End If
            Return DecodeGate.Run(
                Function() As (Bitmap As Bitmap, RawDeveloped As Boolean)
                    If token <> System.Threading.Volatile.Read(_bitmapLoadToken) Then
                        DiagnosticLogService.LogAlways("Viewer.StaleDecode", $"uebersprungen file={IO.Path.GetFileName(path)}")
                        Return (Nothing, False)
                    End If
                    ' Wird waehrend der Entwicklung weitergeblaettert, bricht auch der LibRaw-Lauf ab
                    ' (RawDecodeService.RunWhileWanted), statt das naechste Bild warten zu lassen.
                    Return RawDecodeService.RunWhileWanted(
                        Function() token = System.Threading.Volatile.Read(_bitmapLoadToken),
                        Function() DecodeViewerBitmapWithState(path, alwaysDevelop:=isVariant, reducedRawDecode:=reduced, recipeKey:=recipeKey))
                End Function)
        End Function

        ''' <summary>Entwickelt <see cref="DecodeViewerBitmap"/> diese Datei als RAW? Dieselbe
        ''' Entscheidung wie dort, ohne Bildvergleich.</summary>
        Private Shared Function WillDevelopRawInViewer(path As String) As Boolean
            If Not RawPreviewService.IsSupportedRaw(path) Then Return False
            Dim settings = AppSettingsService.Load()
            Return ShouldDevelopRaw(False, RawDecodeService.CanDevelop(path),
                                    settings.DevelopRawInViewer,
                                    RawSidecarService.Exists(path),
                                    settings.DevelopRawInViewerWithoutRecipe)
        End Function

        ''' <summary>Die Entscheidung, ob ein RAW entwickelt oder als eingebettete Kamera-Vorschau
        ''' gezeigt wird - bewusst eine reine Funktion ohne Anwendungszustand und keine Eigenschaft,
        ''' damit sie ohne Anwendung, ohne Einstellungen und ohne LibRaw geprueft werden kann.
        '''
        ''' Im Vergleich gilt sie IMMER: dort ist die Kamera-Vorschau die falsche Quelle. Sonst
        ''' entweder bei eingeschalteter Einstellung UND vorhandener Begleitdatei, oder wenn die
        ''' zweite Einstellung das Rezept gar nicht zur Bedingung macht - dann wird auch ein
        ''' unbearbeitetes RAW entwickelt, was je Bild einen vollen Decode kostet.
        '''
        ''' <paramref name="canDevelop"/> ist RawDecodeService.CanDevelop der Datei: LibRaw, bei
        ''' linearem Licht dessen eigener Leser.</summary>
        Friend Shared Function ShouldDevelopRaw(alwaysDevelop As Boolean, canDevelop As Boolean,
                                                settingEnabled As Boolean, sidecarExists As Boolean,
                                                developWithoutRecipe As Boolean) As Boolean
            If Not canDevelop Then Return False
            If alwaysDevelop OrElse developWithoutRecipe Then Return True
            Return settingEnabled AndAlso sidecarExists
        End Function

        ''' <summary>Reiner Decode ohne ViewModel-Zustand - laeuft im Task.Run-Worker.</summary>
        ''' <param name="alwaysDevelop">Im Bildvergleich gesetzt. Dort ist die eingebettete
        ''' Kamera-Vorschau die falsche Quelle: sie zeigt die Wiedergabe der KAMERA, nicht unsere -
        ''' zwei RAWs nebeneinander waeren damit nach der Kamera beurteilt statt nach der eigenen
        ''' Entwicklung, und ein RAW neben einem JPEG vergliche zwei verschiedene Pipelines. Kostet
        ''' den vollen Decode je Bild; das linke Bild bleibt deshalb stehen und wird beim
        ''' Weiterblaettern nicht neu geladen (siehe LadeVergleichsbilder).</param>
        ''' <param name="reducedRawDecode">Das RAW ueber half_size entwickeln: rund siebenmal
        ''' schneller, halbe Kantenlaenge. Vergleich und Betrachter setzen es, solange ihre
        ''' Einstellung fuer volle Aufloesung aus ist; die Schnellvorschau setzt es immer.</param>
        Friend Shared Function DecodeViewerBitmap(path As String, Optional alwaysDevelop As Boolean = False,
                                                  Optional reducedRawDecode As Boolean = False) As Bitmap
            Return DecodeViewerBitmapWithState(path, alwaysDevelop, reducedRawDecode).Bitmap
        End Function

        ''' <summary>Wie <see cref="DecodeViewerBitmap"/>, sagt aber dazu, ob LibRaw das Bild
        ''' entwickelt hat. Faellt die Entwicklung aus, kommt die eingebettete Vorschau und damit
        ''' False - die Einstellung allein belegt die Entwicklung nicht.</summary>
        ''' <param name="recipeKey">Woher Rezept und Drehung kommen, wenn nicht aus der
        ''' Standardvariante der Datei: der Schluessel einer zusaetzlichen Variante.</param>
        Friend Shared Function DecodeViewerBitmapWithState(path As String, Optional alwaysDevelop As Boolean = False,
                                                           Optional reducedRawDecode As Boolean = False,
                                                           Optional recipeKey As String = Nothing) As (Bitmap As Bitmap, RawDeveloped As Boolean)
            Dim readsBefore = RawSidecarService.UnreadableReads
            Dim decoded = DecodeViewerBitmapCore(path, alwaysDevelop, reducedRawDecode, recipeKey)
            MarkIfRecipeUnreadable(decoded.Bitmap, If(String.IsNullOrEmpty(recipeKey), path, recipeKey), readsBefore)
            Return decoded
        End Function

        Private Shared Function DecodeViewerBitmapCore(path As String, alwaysDevelop As Boolean, reducedRawDecode As Boolean,
                                                       recipeKey As String) As (Bitmap As Bitmap, RawDeveloped As Boolean)
            ' Der Pfad darf selbst der Schluessel einer zusaetzlichen Variante sein (die Flaechen
            ' des Vergleichs reichen ihre Eintraege herein): dann ist er die Quelle des Rezepts,
            ' gelesen wird die Datei dahinter, und entwickelt wird immer.
            If String.IsNullOrEmpty(recipeKey) Then recipeKey = path
            path = VariantKey.FileOf(path)
            ' Eine fremde Entwicklung (XMP-Beistelldatei, Katalog des Referenzprogramms) wird VOR dem
            ' Lesen des Rezepts einmalig in eine .fpxmp uebernommen, sonst zeigte das erste Oeffnen
            ' einer RAW, die die Galerie noch nicht gelesen hat, sie unbearbeitet. Ein vorhandenes
            ' Rezept wird nie ersetzt; ohne fremde Entwicklung bleiben es ein paar Dateiabfragen.
            FileCatalogImportService.ImportForeignDevelopment(path)
            If VariantKey.IsVariant(recipeKey) Then alwaysDevelop = True
            If Not RawPreviewService.IsSupportedRaw(path) Then Return (DecodeNonRawViewerBitmap(path, recipeKey), False)
            ' Entwickelte Vorschau statt der schnellen eingebetteten: im Vergleich immer, sonst
            ' bei aktiver Einstellung und vorhandener .fpxmp - oder bei der zweiten Einstellung
            ' auch ohne Rezept. ApplyAdjustments liefert bereits orientiert + mit
            ' Rezept-Geometrie. Einmal laden genuegt, beide Schalter stehen in derselben Datei.
            Dim settings = AppSettingsService.Load()
            If ShouldDevelopRaw(alwaysDevelop, RawDecodeService.CanDevelop(path),
                                settings.DevelopRawInViewer,
                                RawSidecarService.Exists(path),
                                settings.DevelopRawInViewerWithoutRecipe) Then
                ' Ohne Begleitdatei die Vorgabewerte: entwickelt wird trotzdem, nur eben ohne
                ' Rezept. Genau das ist im Vergleich und beim Schalter fuer unbearbeitete
                ' RAWs gewollt.
                Dim adj = If(RawSidecarService.Exists(path), RawSidecarService.TryRead(recipeKey), Nothing)
                If adj Is Nothing Then adj = ImageAdjustments.ForUneditedRaw(path)
                ' Die Automatik der Farbsaeume wie im Editor, nur fuer eine Datei ohne Bearbeitung und
                ' nur im Speicher. Der halbgrosse Decode laeuft am Zwischenspeicher des vollen vorbei;
                ' dort gilt nur, was ohne eigenen vollen Decode bekannt ist (aus dem Editor oder einem
                ' frueheren vollen Decode derselben Datei).
                If Not VariantKey.IsVariant(recipeKey) Then
                    ChromaticAberrationAutomatic.ApplyOnOpen(path, adj, ChromaticAberrationAutomatic.IsUneditedFile(path),
                                                             allowDecode:=Not reducedRawDecode)
                End If
                Try
                    Dim developed = ImageProcessor.ApplyAdjustments(path, adj, preferReducedRawDecode:=reducedRawDecode)
                    If developed IsNot Nothing Then Return (developed, True)
                Catch
                    ' Faellt die Entwicklung aus (fehlendes LibRaw, defekte Datei), lieber die
                    ' eingebettete Vorschau als eine leere Flaeche.
                End Try
                ' Abgebrochen, weil weitergeblaettert wurde: die Vorschau braucht dann auch keiner.
                If RawDecodeService.IsAbandoned() Then Return (Nothing, False)
            End If
            Using preview = RawPreviewService.ExtractPreviewWithFallback(path)
                ' Gedrehte und zugeschnittene RAWs tragen beides im Sidecar (die Datei selbst wird
                ' nie neu geschrieben) - beim Anzeigen also wieder drauflegen.
                Return (If(preview IsNot Nothing,
                           ImageOrientationService.LoadOrientedAvaloniaBitmap(preview, RawSidecarService.ReadRotationDegrees(recipeKey), rawContainerPath:=path,
                                                                              previewGeometry:=RawPreviewGeometry.ForFile(path, recipeKey)),
                           Nothing), False)
            End Using
        End Function

        Private Shared Function DecodeNonRawViewerBitmap(path As String, Optional recipeKey As String = Nothing) As Bitmap
            If SvgPreviewService.IsSupportedSvg(path) Then
                Using preview = SvgPreviewService.ExtractPreview(path)
                    Return If(preview IsNot Nothing, New Bitmap(preview), Nothing)
                End Using
            End If
            ' Ein Rezept daneben (JPG, PNG, TIFF, HEIC, PSD ...): der Betrachter zeigt das Bild, wie
            ' Editor und Kachel es zeigen, also durch die ganze Kette gerechnet. Vorher zeigte er bei
            ' diesen Formaten die unbearbeitete Datei, bei einer PSD nur mit ihrer Drehung.
            If RawSidecarService.HasRecipeBeside(If(recipeKey, path)) Then
                Dim recipe = RawSidecarService.TryRead(If(recipeKey, path))
                If recipe IsNot Nothing Then
                    Try
                        Dim rendered = ImageProcessor.ApplyAdjustments(path, recipe)
                        If rendered IsNot Nothing Then Return rendered
                    Catch ex As Exception
                        ' Faellt die Kette aus, lieber die Datei selbst als eine leere Flaeche.
                        DiagnosticLogService.LogException("Viewer.RecipeDecode", ex)
                    End Try
                End If
            End If
            If PsdPreviewService.IsSupportedPsd(path) Then
                ' Wie RAW: eine gedrehte PSD traegt ihre Drehung im Sidecar, nicht in den Pixeln.
                Return ImageOrientationService.ForeignToAvaloniaBitmap(path, RawSidecarService.ReadRotationDegrees(If(recipeKey, path)))
            End If
            ' ICO, TIFF, HEIF und JPEG XL kennt SkiaSharp nicht; der Rueckfall unten lieferte deshalb
            ' nichts, und der Betrachter blieb leer, waehrend Galerie und Editor das Bild zeigten
            ' (Nutzermeldung zu TIFF, vorher genauso bei HEIF). Die Leser legen die Drehung aus der
            ' Datei selbst auf, und keines der Formate fuehrt eine Beistelldatei - keine zweite
            ' Korrektur. Direkt aus dem Bitmap, ohne PNG dazwischen (ForeignImageDecoder). Bei .kra
            ' und .ora ist es das Gesamtbild in voller Groesse; fehlt es, bleibt der Betrachter leer.
            If IcoPreviewService.IsSupportedIco(path) OrElse TiffPreviewService.IsSupportedTiff(path) OrElse
               HeifDecodeService.IsSupportedHeif(path) OrElse JxlDecodeService.IsSupportedJxl(path) OrElse
               Jpeg2000DecodeService.IsSupportedJpeg2000(path) OrElse
               LayeredArchivePreviewService.IsSupportedLayeredArchive(path) Then
                Return ImageOrientationService.ForeignToAvaloniaBitmap(path, 0)
            End If
            ' Affinity: die eingebettete kleine Vorschau; die Fusszeile nennt sie so (UpdateStatus).
            If AffinityPreviewService.IsSupportedAffinity(path) Then Return ImageOrientationService.AffinityToAvaloniaBitmap(path)
            If FpxService.IsFpx(path) Then
                Using preview = FpxService.ExtractComposite(path)
                    Return If(preview IsNot Nothing, New Bitmap(preview), Nothing)
                End Using
            End If
            Return ImageOrientationService.LoadOrientedAvaloniaBitmap(path)
        End Function

        Private Async Sub LoadFpxFullResolutionBitmapAsync(path As String, token As Integer)
            If String.IsNullOrWhiteSpace(path) Then Return
            Try
                Dim full = Await Task.Run(Function() ImageProcessor.RenderFpxFullResolutionBitmap(path))
                If token <> System.Threading.Volatile.Read(_bitmapLoadToken) Then
                    full?.Dispose()
                    Return
                End If
                If Not String.Equals(path, _currentImagePath, PathIdentity.Comparison) Then
                    full?.Dispose()
                    Return
                End If
                If full Is Nothing Then Return
                ' Das volle Bild loest das kleinere Komposit ab. Bei 100 Prozent wird es dadurch auf der
                ' Buehne groesser; die Stelle in der Mitte des Sichtfensters bleibt dabei stehen.
                If Not _isFitToWindow AndAlso Not _isCompareMode Then RaiseEvent CenteredZoomRequested(Me, EventArgs.Empty)
                CurrentImage = full
                ImageWidth = CInt(full.Size.Width)
                ImageHeight = CInt(full.Size.Height)
                If _isFitToWindow Then UpdateFitZoom()
                UpdateStatus()
            Catch
            End Try
        End Sub

        Private Sub EnsureMediaPlayer()
            If _mediaPlayer IsNot Nothing Then Return
            If Not IsVideoPlaybackAvailable Then Return
            IsVideoOutputConfigured = False
            Try
                _mediaPlayer = New MpvPlayer(AppSettingsService.Load().VideoHardwareAcceleration)
                _mediaPlayer.SetMuted(_isVideoMuted)
                _playerSubscription = New PlayerSubscription(Me, _mediaPlayer)
                ' ERST JETZT anstoßen: der Aufbau läuft auf einem eigenen Faden und kann scheitern,
                ' bevor diese Zeile erreicht ist. Im Konstruktor angestoßen, ginge die Meldung
                ' darüber an niemanden.
                _mediaPlayer.Start()
            Catch ex As Exception
                DiagnosticLogService.LogException("VideoPlayback.EnsureMediaPlayer", ex)
                _mediaPlayer = Nothing
            End Try
        End Sub

        ''' Der von der View gemeinsam genutzte libmpv-Player für Fenster- und Vollbild-VideoView -
        ''' beide Controls sind fest verankert, es wird jeweils nur zugewiesen, welches gerade die
        ''' Player-Property gesetzt bekommt (siehe ViewerView.axaml.vb, UpdateActiveVideoView).
        Public ReadOnly Property VideoMediaPlayer As MpvPlayer
            Get
                Return _mediaPlayer
            End Get
        End Property

        Private _pendingVideoAutoplay As Boolean = False

        ''' <summary>Der Film, der zu Ende ist oder sich nicht abspielen liess; die Diashow wartet auf
        ''' ihn nicht mehr. Leer, sobald etwas anderes verlangt oder neu geladen wird. Der Pfad und
        ''' nicht nur ein Merker: <see cref="_isVideoEnded"/> gilt bis zum Laden des naechsten Films
        ''' weiter, und die Diashow uebersprang diesen sonst, waehrend er noch laedt.</summary>
        Private _finishedVideoPath As String = ""
        Private _requestedVideoPath As String = ""

        ''' <summary>Ein Video in den Spieler geben.
        '''
        ''' <paramref name="force"/> laedt auch dann neu, wenn genau dieser Film schon laeuft - das
        ''' WIEDERHOLEN nach dem Ende, wo das erneute Laden der ganze Zweck ist.
        '''
        ''' KEIN Stop() mehr davor. "loadfile ... replace" ersetzt den laufenden Film ohnehin; das
        ''' Stop davor loeschte nur den gemerkten Pfad im Spieler - also genau die Auskunft, an der
        ''' der Riegel gegen das doppelte Laden haengt. Es war der Grund, warum der Riegel frueher
        ''' nicht im Spieler stehen konnte.
        '''
        ''' HIER WIRD NICHTS ABGEFRAGT UND NICHTS ZURUECKGESETZT. Beides stand einmal hier, und
        ''' beides war falsch am Platz:
        '''
        ''' Der ABGLEICH mit dem geladenen Pfad las einen Wert, den der Befehlsfaden fuehrt, auf dem
        ''' Anzeigefaden. StopVideoPlayback reiht seinen Stop nur EIN. Wer von Video A auf ein Bild
        ''' und sofort zurueck auf A wechselte, bekam deshalb noch A gemeldet, stieg hier aus - und
        ''' danach lief der laengst eingereihte Stop. A blieb gestoppt, obwohl es wieder ausgewaehlt
        ''' war. Der Schutz vor dem doppelten Laden steht ausschliesslich im Befehlsfaden
        ''' (MpvPlayer.LoadCore), wo der Wert nicht veralten kann.
        '''
        ''' Das ZURUECKSETZEN der Anzeige - Stelle, Laufzeit, Endemerker - haengt jetzt am Ereignis
        ''' FileLoaded des Spielers. Es darf nur geschehen, wenn wirklich geladen wurde; blind
        ''' zurueckgesetzt spraenge die Anzeige auf null, waehrend der Film weiterlaeuft, und die
        ''' Laufzeit bliebe dort stehen, weil mpv einen unveraenderten Wert nicht neu meldet.</summary>
        Private Sub LoadVideo(path As String, Optional force As Boolean = False)
            If force OrElse Not String.Equals(path, _requestedVideoPath, PathIdentity.Comparison) Then _finishedVideoPath = ""
            _requestedVideoPath = path
            EnsureMediaPlayer()
            If _mediaPlayer Is Nothing Then Return
            Try
                _mediaPlayer.Load(path, force)
                _pendingVideoAutoplay = True
            Catch ex As Exception
                DiagnosticLogService.LogException("VideoPlayback.LoadVideo", ex)
            End Try
        End Sub

        ''' <summary>Der Spieler hat wirklich geladen: die Anzeige faengt von vorn an.</summary>
        Private Sub OnVideoFileLoaded(player As MpvPlayer, path As String)
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         VideoPositionSeconds = 0
                                         VideoDurationSeconds = 0
                                         ' Der STAND des Spielers, nicht "pausiert": er hebt die Pause
                                         ' gleich nach dem Laden wieder auf, und mpv meldet das nicht
                                         ' immer (MpvPlayer.IsPlaying). Fest auf Falsch gesetzt zeigte
                                         ' der Knopf "Abspielen", waehrend der Film lief.
                                         IsVideoPlaying = player.IsPlaying
                                         _isVideoEnded = False
                                         _finishedVideoPath = ""
                                         _videoLoadedAtUtc = DateTime.UtcNow
                                         ' Zeitmeldungen des vorigen Films koennen noch unterwegs sein.
                                         _ignoreVideoTimeUpdatesUntilUtc = _videoLoadedAtUtc.AddMilliseconds(250)
                                         Me.RaisePropertyChanged(NameOf(ShowVideoSurface))
                                     End Sub)
        End Sub

        ''' <summary>Gehoert eine eingereihte Meldung noch zum Spieler, der jetzt gilt? Die Meldungen
        ''' kommen von mpvs Faeden und werden auf den Anzeigefaden gestellt; bis sie dort laufen,
        ''' kann der Spieler weggeworfen und ersetzt sein. Das Abmelden der Ereignisse hilft gegen
        ''' schon Eingereihtes nicht. Wer der Absender ist, sagt <see cref="PlayerSubscription"/>.</summary>
        Private Function IsCurrentPlayer(player As MpvPlayer) As Boolean
            Return player IsNot Nothing AndAlso Object.ReferenceEquals(player, _mediaPlayer)
        End Function

        ''' <summary>Wird gerade an der Suchleiste gezogen?</summary>
        Public ReadOnly Property IsVideoScrubbing As Boolean
            Get
                Return _isVideoScrubbing
            End Get
        End Property

        ''' <summary>Die Ansicht meldet, dass an der Suchleiste gezogen wird.</summary>
        Public Sub BeginVideoScrub()
            _isVideoScrubbing = True
        End Sub

        ''' <summary>Der Zug an der Suchleiste ist zu Ende (losgelassen oder Fang verloren).</summary>
        Public Sub EndVideoScrub()
            _isVideoScrubbing = False
        End Sub

        Public Sub StartPendingVideoAutoplay()
            If Not _pendingVideoAutoplay Then Return
            _pendingVideoAutoplay = False
            Try
                _mediaPlayer?.LoadPending()
                _mediaPlayer?.Play()
            Catch ex As Exception
                DiagnosticLogService.LogException("VideoPlayback.StartPendingVideoAutoplay", ex)
            End Try
        End Sub

        Public Sub StopVideoPlayback()
            ' Wer den Spieler anhaelt, beendet auch ein laufendes Bewegtbild: sonst bliebe die
            ' Videoflaeche ueber dem Standbild stehen, ohne dass noch etwas laeuft.
            EndMotionPlayback(stopPlayer:=False)
            ' Der Film verlaesst die Flaeche; zeigt man ihn wieder, beginnt sein Standbild neu.
            ClearVideoPoster()
            _finishedVideoPath = ""
            _requestedVideoPath = ""
            If _mediaPlayer Is Nothing Then Return
            Try
                _mediaPlayer.Stop()
            Catch ex As Exception
                DiagnosticLogService.LogException("VideoPlayback.StopVideoPlayback", ex)
            End Try
            IsVideoPlaying = False
        End Sub

        Public Sub ShutdownVideo()
            ' Kein eigener Merker mehr zu raeumen: was geladen ist, weiss der Spieler, und mit ihm
            ' faellt auch die Auskunft. Ein weggeworfener Spieler kann deshalb nichts Falsches mehr
            ' behaupten - der Fall, der frueher dazu fuehrte, dass sich genau dieses Video nie
            ' wieder abspielen liess.
            If _mediaPlayer IsNot Nothing Then
                DetachMediaPlayerHandlers(_mediaPlayer)
                _mediaPlayer.Dispose()
                _mediaPlayer = Nothing
            End If
            IsVideoOutputConfigured = False
        End Sub

        Private Sub DetachMediaPlayerHandlers(player As MpvPlayer)
            If player Is Nothing Then Return
            Dim subscription = _playerSubscription
            If subscription Is Nothing OrElse Not Object.ReferenceEquals(subscription.Player, player) Then Return
            subscription.Detach()
            _playerSubscription = Nothing
        End Sub

        Private _playerSubscription As PlayerSubscription

        ''' <summary>Die Abos an EINEM Spieler. Die Ereignisse des Spielers nennen ihren Absender
        ''' nicht; hier steht er fest daneben und geht mit jeder Meldung an den Betrachter. Lese der
        ''' Betrachter stattdessen beim Eintreffen sein Feld, bekaeme eine Meldung, die der alte
        ''' Spieler gerade noch ausloest, waehrend er schon ersetzt ist, den NEUEN als Absender, und
        ''' ein altes Ende beendete den neuen Film.</summary>
        Private NotInheritable Class PlayerSubscription
            Private ReadOnly _owner As ViewerViewModel
            Public ReadOnly Player As MpvPlayer

            Public Sub New(owner As ViewerViewModel, player As MpvPlayer)
                _owner = owner
                Me.Player = player
                AddHandler player.TimeChanged, AddressOf OnTime
                AddHandler player.DurationChanged, AddressOf OnDuration
                AddHandler player.EndReached, AddressOf OnEnd
                AddHandler player.FileLoaded, AddressOf OnLoaded
                AddHandler player.PauseChanged, AddressOf OnPause
                AddHandler player.MuteChanged, AddressOf OnMute
                AddHandler player.InitializationFailed, AddressOf OnFailed
                AddHandler player.PlaybackTerminated, AddressOf OnTerminated
                AddHandler player.VideoOutputConfiguredChanged, AddressOf OnVideoOutputConfigured
            End Sub

            Public Sub Detach()
                RemoveHandler Player.TimeChanged, AddressOf OnTime
                RemoveHandler Player.DurationChanged, AddressOf OnDuration
                RemoveHandler Player.EndReached, AddressOf OnEnd
                RemoveHandler Player.FileLoaded, AddressOf OnLoaded
                RemoveHandler Player.PauseChanged, AddressOf OnPause
                RemoveHandler Player.MuteChanged, AddressOf OnMute
                RemoveHandler Player.InitializationFailed, AddressOf OnFailed
                RemoveHandler Player.PlaybackTerminated, AddressOf OnTerminated
                RemoveHandler Player.VideoOutputConfiguredChanged, AddressOf OnVideoOutputConfigured
            End Sub

            Private Sub OnVideoOutputConfigured(configured As Boolean)
                _owner.OnVideoOutputConfiguredChanged(Player, configured)
            End Sub

            Private Sub OnTime(seconds As Double)
                _owner.OnVideoTimeChanged(Player, seconds)
            End Sub

            Private Sub OnDuration(seconds As Double)
                _owner.OnVideoLengthChanged(Player, seconds)
            End Sub

            Private Sub OnEnd(reason As Integer, [error] As Integer)
                _owner.OnVideoEndReached(Player, reason, [error])
            End Sub

            Private Sub OnLoaded(path As String)
                _owner.OnVideoFileLoaded(Player, path)
            End Sub

            Private Sub OnPause(isPaused As Boolean)
                _owner.OnVideoPauseChanged(Player, isPaused)
            End Sub

            Private Sub OnMute(isMuted As Boolean)
                _owner.OnVideoMuteChanged(Player, isMuted)
            End Sub

            Private Sub OnFailed(ex As Exception)
                _owner.OnVideoInitializationFailed(Player, ex)
            End Sub

            Private Sub OnTerminated()
                _owner.OnVideoPlaybackTerminated(Player)
            End Sub
        End Class

        Private Sub ToggleVideoPlayPause()
            If _mediaPlayer Is Nothing Then Return

            If _isVideoEnded Then
                If String.IsNullOrEmpty(_currentImagePath) Then Return
                ' ERZWUNGEN: derselbe Film noch einmal, und genau das ist hier gemeint. Ohne den
                ' Zwang faengt der Riegel gegen das doppelte Laden diesen Fall mit ab, und der
                ' Wiederholen-Knopf taete nichts.
                LoadVideo(_currentImagePath, force:=True)
                Return
            End If

            _mediaPlayer.TogglePause()
        End Sub

        Private Sub SeekVideo(seconds As Double)
            If _mediaPlayer Is Nothing Then Return
            ' Keine Stelle ausserhalb des Films und keine, die keine Zahl ist.
            If Double.IsNaN(seconds) OrElse Double.IsInfinity(seconds) Then Return
            Dim target = Math.Max(0.0, seconds)
            If _videoDurationSeconds > 0 Then target = Math.Min(target, _videoDurationSeconds)
            _ignoreVideoTimeUpdatesUntilUtc = DateTime.UtcNow.AddMilliseconds(250)
            _mediaPlayer.Seek(target)
            ' Wer springt, will die Stelle sehen und nicht mehr das Standbild.
            EndVideoPoster()
            VideoPositionSeconds = target
        End Sub

        Private Sub OnVideoTimeChanged(player As MpvPlayer, seconds As Double)
            ' Geprueft wird BEIM AUSFUEHREN auf dem Anzeigefaden, nicht beim Einreihen: zwischen
            ' beidem kann ein Sprung, ein Zug an der Suchleiste oder ein anderer Film liegen.
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         If _isVideoScrubbing Then Return
                                         If DateTime.UtcNow < _ignoreVideoTimeUpdatesUntilUtc Then Return
                                         VideoPositionSeconds = seconds
                                         NoteVideoPlaybackProgress(seconds, player.IsPlaying)
                                     End Sub)
        End Sub

        Private Sub OnVideoInitializationFailed(player As MpvPlayer, ex As Exception)
            Dispatcher.UIThread.Post(Sub()
                                          DiagnosticLogService.LogException("VideoPlayback.Initialize", ex)
                                          ' Ein laengst ersetzter Spieler, dessen Aufbau spaet scheitert,
                                          ' nimmt dem jetzigen nichts weg.
                                          If Not IsCurrentPlayer(player) Then Return
                                          _videoPlaybackRuntimeFailed = True
                                          EndVideoPoster()
                                          _pendingVideoAutoplay = False
                                          IsVideoPlaying = False
                                          _isVideoEnded = False

                                          Dim failedPlayer = player
                                          If failedPlayer IsNot Nothing Then
                                              DetachMediaPlayerHandlers(failedPlayer)
                                              failedPlayer.Dispose()
                                              If Object.ReferenceEquals(_mediaPlayer, failedPlayer) Then _mediaPlayer = Nothing
                                          End If

                                          Me.RaisePropertyChanged(NameOf(IsVideoPlaybackAvailable))
                                          Me.RaisePropertyChanged(NameOf(ShowVideoUnavailableNotice))
                                          Me.RaisePropertyChanged(NameOf(ShowVideoSurface))
                                      End Sub)
        End Sub

        ''' <summary>mpv hat sich selbst beendet. Der Spieler ist danach tot; Befehle an ihn
        ''' verpuffen, und ohne diesen Weg bliebe eine Oberfläche stehen, die weiter ein laufendes
        ''' Video anzeigt. Weggeworfen wird er hier, das nächste Video legt einen neuen an.</summary>
        Private Sub OnVideoPlaybackTerminated(player As MpvPlayer)
            Dispatcher.UIThread.Post(Sub()
                                          DiagnosticLogService.LogAlways("VideoPlayback", "mpv hat sich beendet")
                                          If Not IsCurrentPlayer(player) Then Return
                                          _pendingVideoAutoplay = False
                                          IsVideoPlaying = False
                                          _isVideoEnded = True
                                          _finishedVideoPath = _currentImagePath
                                          EndVideoPoster()
                                          ShutdownVideo()
                                          Me.RaisePropertyChanged(NameOf(ShowVideoSurface))
                                      End Sub)
        End Sub

        Private Sub OnVideoLengthChanged(player As MpvPlayer, seconds As Double)
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         VideoDurationSeconds = Math.Max(0, seconds)
                                     End Sub)
        End Sub

        ''' <summary>Frist nach dem Laden, in der ein gemeldetes Ende ohne bekannte Laufzeit noch dem
        ''' vorigen Film gehoert.</summary>
        Private Const StaleVideoEndMilliseconds As Double = 500

        Private Sub OnVideoEndReached(player As MpvPlayer, reason As Integer, [error] As Integer)
            Dispatcher.UIThread.Post(Sub()
                                          If Not IsCurrentPlayer(player) Then Return
                                          If reason <> CInt(MpvInterop.MpvEndFileReason.Eof) Then
                                              ' Bewegtbild: ein Fehler beim Laden fuehrt in den Rueckfall
                                              ' oder zurueck zum Standbild (HandleMotionEndFile).
                                              If reason = CInt(MpvInterop.MpvEndFileReason.Error) AndAlso
                                                 HandleMotionEndFile(reason) Then Return
                                              ' Ein Film wurde ersetzt oder gestoppt. Das Ende des
                                              ' ERSETZTEN kommt oft erst an, wenn der naechste schon
                                              ' laeuft; deshalb der Stand des Spielers statt "steht".
                                              ' Nur ein STOP kann so ein Nachzuegler sein; ein Fehler oder
                                              ' das Beenden heisst wirklich, dass nichts mehr laeuft.
                                              If reason = CInt(MpvInterop.MpvEndFileReason.Error) Then _finishedVideoPath = _currentImagePath
                                              IsVideoPlaying = reason = CInt(MpvInterop.MpvEndFileReason.Stop) AndAlso
                                                               player.IsPlaying AndAlso Not _isVideoEnded
                                              Return
                                          End If
                                          ' Ein natuerliches Ende, das kurz nach dem Laden des naechsten
                                          ' Films eintrifft, bevor der seine Laufzeit gemeldet hat,
                                          ' stammt vom vorigen. Ohne diese Frage galt der neue Film als
                                          ' zu Ende, und seine Flaeche verschwand.
                                          If _videoDurationSeconds <= 0 AndAlso
                                             (DateTime.UtcNow - _videoLoadedAtUtc).TotalMilliseconds < StaleVideoEndMilliseconds Then
                                              IsVideoPlaying = player.IsPlaying
                                              Return
                                          End If
                                          ' Bewegtbild: abgespielt wird EINMAL, danach steht wieder
                                          ' das Standbild.
                                          If HandleMotionEndFile(reason) Then Return
                                          _finishedVideoPath = _currentImagePath
                                          If _isSlideshowPlaying Then
                                              IsVideoPlaying = False
                                              VideoPositionSeconds = VideoDurationSeconds
                                              _slideshowVideoEndSequence += 1
                                              ContinueSlideshowAfterVideoEndAsync(_slideshowVideoEndSequence)
                                              Return
                                          End If
                                          _isVideoEnded = True
                                          EndVideoPoster()
                                          Me.RaisePropertyChanged(NameOf(ShowVideoSurface))
                                          IsVideoPlaying = False
                                          VideoPositionSeconds = VideoDurationSeconds
                                      End Sub)
        End Sub

        Private Sub OnVideoPauseChanged(player As MpvPlayer, isPaused As Boolean)
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         IsVideoPlaying = Not isPaused AndAlso Not _isVideoEnded
                                     End Sub)
        End Sub

        Private _isVideoOutputConfigured As Boolean = False

        ''' <summary>Steht die Bildausgabe des aktuellen Spielers (mpvs <c>vo-configured</c>)? Erst
        ''' dann darf die Ansicht die native Flaeche fuer das Standbild aus dem Fenster schieben
        ''' (ViewerView.UpdateVideoPosterCover, MpvPlayer.VideoOutputConfiguredChanged). Falsch mit
        ''' jedem neuen oder weggeworfenen Spieler.</summary>
        Public Property IsVideoOutputConfigured As Boolean
            Get
                Return _isVideoOutputConfigured
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isVideoOutputConfigured, value)
            End Set
        End Property

        Private Sub OnVideoOutputConfiguredChanged(player As MpvPlayer, configured As Boolean)
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         IsVideoOutputConfigured = configured
                                     End Sub)
        End Sub

        Private Sub OnVideoMuteChanged(player As MpvPlayer, isMuted As Boolean)
            Dispatcher.UIThread.Post(Sub()
                                         If Not IsCurrentPlayer(player) Then Return
                                         IsVideoMuted = isMuted
                                     End Sub)
        End Sub

        Private Async Sub ContinueSlideshowAfterVideoEndAsync(sequence As Integer)
            Try
                Await Task.Delay(1000)
                If Not _isSlideshowPlaying OrElse sequence <> _slideshowVideoEndSequence Then Return
                If Not IsVideoFile Then Return
                AdvanceSlideshow()
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.ContinueSlideshowAfterVideoEndAsync", ex)
            End Try
        End Sub

        ''' <summary>Stellt hinter jede Datei die Eintraege ihrer zusaetzlichen Varianten, wie die
        ''' Galerie es mit den Kacheln tut. Gelesen werden nur Begleitdateien, die es gibt.</summary>
        Friend Shared Function WithVariantEntries(paths As List(Of String)) As List(Of String)
            If paths Is Nothing OrElse paths.Count = 0 Then Return paths
            Dim result As New List(Of String)(paths.Count)
            For Each path In paths
                result.Add(path)
                If Not RawPreviewService.IsSupportedRaw(path) Then Continue For
                For Each sidecarVariant In RawSidecarService.ReadVariants(path)
                    result.Add(VariantKey.Make(path, sidecarVariant.Id))
                Next
            Next
            Return result
        End Function

        ''' <summary>Liest die blätterbaren Dateien eines Ordners. Reines Lesen ohne Zustand, damit
        ''' derselbe Aufruf sowohl sofort als auch auf einem Hintergrund-Thread laufen kann.</summary>
        Private Shared Function ScanFolderImagePaths(folder As String) As List(Of String)
            ' Dieselbe Liste wie die Galerie. Hier stand eine eigene Kopie, und die war schon
            ' auseinandergelaufen: .heif und .hif fehlten in beiden, eine neue Endung haette nur eine
            ' der beiden bekommen.
            Return Directory.GetFiles(folder).
                Where(Function(f) MediaFileTypes.IsDisplayable(f) AndAlso Not TemporaryNames.IsOwn(f)).
                OrderBy(Function(f) IO.Path.GetFileName(f), FileNameOrder.Current).
                ToList()
        End Function

        Private Sub LoadFolderContext(folder As String, currentPath As String)
            Try
                _folderPaths = WithVariantEntries(ScanFolderImagePaths(folder))
                NoteListOrigin(folder, False)
                _currentIndex = _folderPaths.FindIndex(Function(p) String.Equals(p, currentPath, PathIdentity.Comparison))
                If _currentIndex < 0 Then _currentIndex = 0
                LoadFilmstrip()
            Catch
                NoteListOrigin("", False)
                _folderPaths = New List(Of String)()
                _currentIndex = 0
            End Try
        End Sub

        ''' <summary>Denselben Ordnerkontext NACHREICHEN, statt ihn vor dem Bild zu bilden.
        '''
        ''' Gebraucht beim Programmstart mit einer Bilddatei: Ordner lesen und Filmstreifen bauen
        ''' kostet in einem grossen Fotoordner spürbar Zeit, und diese Zeit lag bisher VOR dem
        ''' Anzeigen des Bildes, um das es dem Nutzer geht. Das Verzeichnis wird deshalb auf einem
        ''' Hintergrund-Thread gelesen; die Liste und der Filmstreifen erscheinen, sobald sie da sind.
        '''
        ''' Bis dahin ist die Liste leer: die Positionsangabe der Fusszeile bleibt leer und Blättern
        ''' bewirkt nichts. Beides holt sich hier von selbst nach. Der Zähler verwirft ein Ergebnis,
        ''' das ein inzwischen anderes Bild beträfe.</summary>
        Private Async Sub LoadFolderContextDeferred(folder As String, currentPath As String, token As Integer)
            Try
                If String.IsNullOrEmpty(folder) OrElse Not Directory.Exists(folder) Then Return
                Dim paths = Await Task.Run(Function() WithVariantEntries(ScanFolderImagePaths(folder)))
                If token <> _folderContextToken Then Return

                _folderPaths = paths
                NoteListOrigin(folder, False)
                Dim index = _folderPaths.FindIndex(Function(p) String.Equals(p, currentPath, PathIdentity.Comparison))
                If index < 0 Then index = 0
                _currentIndex = index
                LoadFilmstrip()
                ' Von Hand melden statt über CurrentIndex: der Wert kann derselbe sein wie vorher,
                ' und RaiseAndSetIfChanged schwiege dann - die Fusszeile bliebe ohne Position.
                Me.RaisePropertyChanged(NameOf(CurrentIndex))
                Me.RaisePropertyChanged(NameOf(CurrentFilmstripIndex))
                Me.RaisePropertyChanged(NameOf(PositionText))
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.LoadFolderContextDeferred", ex)
            End Try
        End Sub

        ''' <summary>Baut den Filmstreifen aus <see cref="_folderPaths"/>.
        '''
        ''' Kacheln, die danach nicht mehr im Streifen stehen, geben ihr Vorschaubild SOFORT frei
        ''' (ClearThumbnail). Vorher wurden sie nur aus der Liste genommen und blieben in der
        ''' globalen Vorschau-LRU stehen, bis sie verdraengt wurden, die zuletzt sichtbaren gar nicht.
        '''
        ''' <paramref name="reuseItems"/> behaelt die Kacheln der Pfade, die schon im Streifen
        ''' stehen, samt fertigem Vorschaubild. Fuer das Loeschen im selben Ordner: dort aendert sich
        ''' nur ein Pfad, und ein Neuaufbau lud jedes Mal die Vorschaubilder des ganzen Ordners neu
        ''' (im Log einer Nutzermeldung 450 bis 890 Kacheln je geloeschtem Bild, dazu der Speicher,
        ''' den die alten Kacheln weiter hielten). Ohne den Schalter entsteht der Streifen neu, damit
        ''' ein Oeffnen auch Dateien neu liest, die sich ausserhalb geaendert haben.</summary>
        Private Sub LoadFilmstrip(Optional reuseItems As Boolean = False)
            Dim previous = FilmstripItems.ToList()
            Dim reusable As New Dictionary(Of String, ImageItem)(StringComparer.Ordinal)
            If reuseItems Then
                For Each filmItem In previous
                    If filmItem IsNot Nothing AndAlso Not String.IsNullOrEmpty(filmItem.FilePath) Then reusable.TryAdd(filmItem.ItemPath, filmItem)
                Next
            End If
            Dim kept As New HashSet(Of ImageItem)()
            Dim fresh As New List(Of ImageItem)()
            For Each p In _folderPaths
                If String.IsNullOrEmpty(p) Then Continue For
                Dim existing As ImageItem = Nothing
                If reusable.Remove(p, existing) Then
                    kept.Add(existing)
                    fresh.Add(existing)
                Else
                    fresh.Add(CreateFilmstripItem(p))
                End If
            Next
            FilmstripItems.ReplaceAll(fresh)
            For Each filmItem In previous
                If filmItem IsNot Nothing AndAlso Not kept.Contains(filmItem) Then filmItem.ReleaseThumbnail()
            Next
            RefreshFilmstripItemBadges()
            ' Neue Kacheln kennen die Heftung noch nicht.
            SetPinnedPath(_pinnedPath)
            MarkCurrentFilmstripItem()
            Dim itemsSnapshot = FilmstripItems.ToList()
            Dispatcher.UIThread.Post(Sub() ImageItem.QueueBackgroundThumbnails(itemsSnapshot), DispatcherPriority.Background)
        End Sub

        ''' <summary>Baut einen Filmstreifen-Eintrag: für den Pseudo-Pfad einer Serverquelle ein
        ''' Serverelement (Vorschaubild über die Kennung), sonst ein lokales Lightweight-Item.
        '''
        ''' BEIDE Server gehören hierher. Vorher stand hier nur Immich, und eine Nextcloud-Aufnahme
        ''' fiel in den lokalen Zweig: der Vorschaubild-Cache suchte dann eine Datei namens
        ''' "nextcloud://123/Bild.jpg", fand keine, und der Streifen blieb wortlos leer. Die Sitzung
        ''' selbst ist längst quellneutral (siehe OpenImmichSession) - nur diese eine Stelle kannte
        ''' den Unterschied. Gegenstück zu GalleryViewModel.CreateServerItemFromPseudoPath.</summary>
        Private Function CreateFilmstripItem(pseudoOrPath As String) As ImageItem
            Dim id As String = Nothing, fileName As String = Nothing
            If ImmichService.TryParsePseudoPath(pseudoOrPath, id, fileName) Then
                Return ImageItem.CreateImmichItem(New ImmichAsset With {.Id = id, .FileName = fileName}, Nothing)
            End If
            If NextcloudService.TryParsePseudoPath(pseudoOrPath, id, fileName) Then
                Return ImageItem.CreateNextcloudSearchItem(New NextcloudService.NextcloudSearchHit With {
                                                               .FileId = id, .FileName = fileName}, Nothing)
            End If
            Return ImageItem.CreateLightweight(pseudoOrPath, Nothing, _thumbCacheScopeId, _thumbCacheScopeName)
        End Function

        ''' <summary>Die Filmstrip-Kacheln sind absichtlich schlanke neue ImageItems und bringen
        ''' deshalb keine Katalogwerte mit. Die optionalen Badges laden sie gesammelt in EINER
        ''' Abfrage nach; pro Kachel drei Datenbankzugriffe würden bei großen Ordnern ruckeln.</summary>
        Public Sub RefreshFilmstripItemBadges()
            ' Die Pillen fuer behalten und verworfen haengen an einer EIGENEN Einstellung. Wer nur
            ' sie will, laesst die Markierreihe aus; ohne diesen Oder-Zweig waeren die Daumen auf
            ' dem Streifen nie zu sehen, weil ihr Wert hier gar nicht erst geladen wuerde.
            If Not (ShowFilmstripItemBadges OrElse ShowFilmstripPickBadge) OrElse
               FilmstripItems Is Nothing Then Return

            Dim localPaths = FilmstripItems.
                Where(Function(item) item IsNot Nothing AndAlso Not item.IsRemoteAsset).
                Select(Function(item) item.ItemPath).
                ToList()
            ' Nach dem Schluessel der Kachel: eine zusaetzliche Variante traegt eigene Katalogdaten.
            Dim catalog = LibraryService.Instance.GetMetaForPaths(localPaths)

            For index = 0 To FilmstripItems.Count - 1
                Dim item = FilmstripItems(index)
                If item Is Nothing Then Continue For

                If item.IsRemoteAsset AndAlso _isImmichSession AndAlso index < _immichSessionItems.Count Then
                    Dim source = _immichSessionItems(index)
                    item.Rating = source.Rating
                    item.IsFavorite = source.IsFavorite
                    item.ColorLabel = source.ColorLabel
                    item.PickState = source.PickState
                    Continue For
                End If

                Dim meta As LibraryImageMeta = Nothing
                catalog.TryGetValue(item.ItemPath, meta)
                ' Eine zusaetzliche Variante ohne Katalogzeile (ihre Kachel stand noch in keiner
                ' Galerie): ihre Angaben stehen in der Begleitdatei und kommen von dort.
                If meta Is Nothing AndAlso item.IsVariant Then
                    LibraryService.Instance.ImportFpxmpAndReconcileXmpMarks(item.ItemPath)
                    LibraryService.Instance.GetMetaForPaths({item.ItemPath}).TryGetValue(item.ItemPath, meta)
                End If
                If meta IsNot Nothing Then
                    item.Rating = meta.Rating
                    item.IsFavorite = meta.IsFavorite
                    item.ColorLabel = meta.ColorLabel
                    item.PickState = meta.PickState
                End If
            Next
        End Sub

        ''' <summary>Die Werte werden im Infopanel auch über Tastatur und Kontextmenü geändert.
        ''' Der Filmstrip hat eigene, schlanke Items und muss deshalb das aktuelle davon sofort
        ''' nachziehen, statt erst beim nächsten Öffnen des Bildes.</summary>
        Private Sub SyncCurrentFilmstripItemBadges()
            If _currentIndex < 0 OrElse _currentIndex >= FilmstripItems.Count OrElse RejectedGapIndex() >= 0 Then Return
            Dim item = FilmstripItems(_currentIndex)
            If item Is Nothing Then Return
            item.Rating = InfoPanel.Rating
            item.IsFavorite = InfoPanel.IsFavorite
            item.ColorLabel = InfoPanel.ColorLabel
        End Sub

        Private Sub UpdateStatus()
            Try
                Dim info = New FileInfo(_currentImagePath)
                Dim kb = info.Length / 1024.0
                Dim sizeStr = If(kb < 1024, $"{kb:F0} KB", $"{kb / 1024:F1} MB")
                StatusInfo = $"{ImageWidth} × {ImageHeight}  •  {sizeStr}"
                ' Eine Affinity-Datei zeigt nur ihre kleine Vorschau; die Masse davor sind also nicht
                ' die des Dokuments. Ohne Vorschau bleibt die Flaeche leer, und die Zeile sagt warum.
                If AffinityPreviewService.IsSupportedAffinity(_currentImagePath) Then
                    StatusInfo = If(ImageWidth > 0,
                                    StatusInfo & "  •  " & LocalizationService.T("Nur eingebettete Vorschau"),
                                    LocalizationService.T("Keine lesbare Vorschau in der Datei") & "  •  " & sizeStr)
                End If
            Catch
                StatusInfo = ""
            End Try
        End Sub

        ' Erhöht sich bei jedem LoadInfoPanelData-Aufruf - läuft der Nutzer währenddessen zum
        ' nächsten Bild weiter, verwirft der Dispatcher.UIThread.Post-Rücksprung unten das dann
        ' veraltete Ergebnis, statt EXIF/Histogramm eines längst verlassenen Bildes anzuzeigen.
        Private _infoPanelLoadToken As Integer = 0

        ' Pfad, dessen Daten das Infopanel gerade zeigt (auch provisorisch) - verhindert beim
        ' Neuladen DESSELBEN Bildes (Tag-Edit, Sidebar-Toggle) das kurze Zurückfallen auf den
        ' provisorischen Katalog-Stand.
        Private _infoPanelShownForPath As String = ""

        ' Pfad, für den ScopeImage zuletzt tatsächlich berechnet wurde - erlaubt
        ' EnsureHistogramLoaded, beim Einblenden der Info-Leiste zu erkennen, ob für das aktuelle
        ' Bild noch nachgeladen werden muss (siehe unten).
        Private _histogramLoadedForPath As String = ""

        ' EXIF-Lesen und v.a. die Histogramm-Berechnung (kompletter Re-Decode des Bildes von der
        ' Platte, siehe ImageProcessor.BuildScopeImage) sind zu teuer, um sie wie zuvor
        ' synchron im UI-Thread bei jedem Bildwechsel auszuführen - das ließ den Viewer bei jeder
        ' Navigation kurz einfrieren. Läuft jetzt komplett im Hintergrund; nur die Zuweisung der
        ' fertigen Ergebnisse an die gebundenen Properties passiert per Dispatcher wieder im UI-Thread.
        ' Das Histogramm wird zusätzlich nur berechnet, wenn die Info-Leiste gerade sichtbar ist -
        ' andernfalls wäre die Arbeit für ein unsichtbares Panel verschwendet (siehe EnsureHistogramLoaded,
        ' das beim Einblenden für das dann aktuelle Bild nachlädt).
        Private Sub LoadInfoPanelData(imagePath As String, Optional preserveExistingTags As Boolean = False)
            Dim token = System.Threading.Interlocked.Increment(_infoPanelLoadToken)
            Dim capturedWidth = _imageWidth
            Dim capturedHeight = _imageHeight
            ' JETZT festhalten, nicht im Hintergrundlauf: bis der zurueckkommt, kann laengst
            ' weitergeblaettert worden sein, und dann traege der Name des naechsten Bildes.
            Dim sessionDisplayName As String = Nothing
            If _isImmichSession AndAlso _currentIndex >= 0 AndAlso _currentIndex < _immichSessionItems.Count Then
                sessionDisplayName = _immichSessionItems(_currentIndex).DisplayFileName
            End If
            ' Videos bleiben aussen vor: der Histogramm-Lauf dekodiert die Datei komplett neu, und
            ' fuer ein Video gibt es dabei nichts zu holen.
            Dim loadHistogram = IsScopeLive AndAlso Not VideoPreviewService.IsSupportedVideo(imagePath)

            ' Eine vorhandene .fpxmp ist fuer RAW/PSD die portable Katalogquelle. Vor dem Laden der
            ' UI-Felder importieren, damit auch ein direkt im Viewer geoeffnetes Bild (ohne vorherigen
            ' Galerie-Scan) sofort Bewertung, Favorit, Etikett und Stichwoerter zeigt. Mit dem Abgleich
            ' der XMP-Beistelldatei, sonst stuende eine dort draussen geaenderte Bewertung erst nach
            ' dem Einlesen der Aufnahmedaten im Panel (LibraryService.ImportFpxmpAndReconcileXmpMarks).
            If Not _isImmichSession Then LibraryService.Instance.ImportFpxmpAndReconcileXmpMarks(imagePath)

            ' Das Panel auf dieses Bild stellen. Personen und Ort holt es selbst; beim SELBEN Bild
            ' kehrt es sofort zurueck, und genau daran haengt preserveExistingTags - ein
            ' Stichwort-Edit soll die eben geaenderte Liste nicht wieder einlesen.
            InfoPanel.ShowItem(EnsureInfoItem(imagePath))

            If Not preserveExistingTags Then
                InfoPanel.ApplyOwnedTags(LibraryService.Instance.GetTags(ItemPathFor(imagePath)))
            End If

            If Not loadHistogram Then
                _histogramLoadedForPath = ""
                InfoPanel.ScopeImage = Nothing
            End If

            ' NUTZER-BEFUND (2. Runde): Beim schnellen Blättern blieb das KOMPLETTE Panel
            ' auf dem vorherigen Bild stehen - ExifInfo wurde erst nach der gesamten Hintergrund-
            ' Arbeit ersetzt, und dazu gehörte auch der Histogramm-Volldecode. Deshalb jetzt
            ' dreistufig: (1) SOFORT auf einen Stand des NEUEN Bildes wechseln - aus dem Katalog,
            ' wenn er das Bild schon kennt (Nutzervorschlag), sonst leeren; (2) das EXIF-Ergebnis
            ' posten, SOBALD es gelesen ist; (3) das Histogramm separat nachschieben, ohne das
            ' EXIF-Update dahinter aufzuhalten.
            If Not String.Equals(_infoPanelShownForPath, imagePath, PathIdentity.Comparison) Then
                SetProvisionalInfoPanelForPath(imagePath)
            End If

            Task.Run(Sub()
                         ' Maße aus dem DATEI-Header statt aus dem VM-Zustand: seit der Viewer
                         ' asynchron lädt, hielt _imageWidth beim Aufruf noch das VORHERIGE Bild -
                         ' MP/Seitenverhältnis/Maße im Infopanel blieben bei schnellem Blättern
                         ' auf dem alten Stand.
                         Dim headerSize = ImageProcessor.GetOrientedImageSize(imagePath)
                         Dim infoWidth = If(headerSize.Width > 0, headerSize.Width, capturedWidth)
                         Dim infoHeight = If(headerSize.Height > 0, headerSize.Height, capturedHeight)
                         ' Affinity nennt keine Masse: lieber keine als die der Vorschau.
                         If AffinityPreviewService.IsSupportedAffinity(imagePath) Then
                             infoWidth = 0
                             infoHeight = 0
                         End If
                         Dim info = ImageInfoService.BuildImageInfo(imagePath, infoWidth, infoHeight)
                         ' In einer Immich-Sitzung sind Größe und Zeitstempel die der Temp-Kopie -
                         ' keines davon beschreibt das Asset, das der Nutzer sieht. Das gilt auch
                         ' für ihren NAMEN: sie heißt nach der Asset-Kennung ({uuid}.jpg), damit
                         ' der Rückweg zum Asset daran hängt. In der Leiste stand deshalb eine
                         ' Kennung statt des Fotonamens (Nutzerbefund); der richtige
                         ' Name kommt vom Sitzungs-Element, der Temp-Ordner geht niemanden an.
                         If _isImmichSession Then
                             info.FileCreated = ""
                             info.FileModified = ""
                             info.FolderPath = ""
                             Dim displayName = If(sessionDisplayName, "")
                             If Not String.IsNullOrEmpty(displayName) Then info.FileName = displayName
                         End If
                         Dispatcher.UIThread.Post(Sub()
                                                       If token <> _infoPanelLoadToken Then Return
                                                       InfoPanel.ExifInfo = info
                                                       _infoPanelShownForPath = imagePath
                                                   End Sub)

                         Dim exifForSearch = ExifService.ExtractSearchFields(info, imagePath)
                         ' Mit Titel, Ort und Gesichtsregionen aus fremden Quellen wie im Ordnerlauf
                         ' der Galerie, sonst kaemen sie bei einem zuerst hier geoeffneten Foto nie an.
                         LibraryService.Instance.SyncExifData(imagePath, exifForSearch, ExifService.BuildCatalogSummary(info, exifForSearch),
                                                              importForeignSidecarData:=Not _isImmichSession)

                         If loadHistogram Then
                             ' Das Analysebild kommt aus dem angezeigten Bild, nicht mehr aus einem
                             ' eigenen Decode der Datei (siehe EnsureHistogramLoaded). Steht das
                             ' Bild noch nicht, holt das Ende des Ladens es nach.
                             Dispatcher.UIThread.Post(Sub()
                                                           If token = _infoPanelLoadToken Then EnsureHistogramLoaded()
                                                       End Sub)
                         End If
                     End Sub)
        End Sub

        ''' <summary>Das Element, das dem Panel das aktuelle Bild beschreibt.
        '''
        ''' Es wird nur bei einem echten Bildwechsel neu gebaut: das Panel erkennt an DIESER
        ''' Instanz, dass es dasselbe Bild ist, und laesst seinen Stand dann stehen. Ein frisches
        ''' Element je Aufruf wuerde bei jedem Neuladen Personen, Ort und Stichwoerter neu holen.
        ''' In einer Immich-Sitzung ist es das Element des Albums, damit Bewertung und Etikett
        ''' dieselbe Instanz treffen wie beim Zuruecknavigieren.</summary>
        Private Function EnsureInfoItem(imagePath As String) As ImageItem
            If _isImmichSession AndAlso _currentIndex >= 0 AndAlso _currentIndex < _immichSessionItems.Count Then
                _infoItem = _immichSessionItems(_currentIndex)
                Return _infoItem
            End If
            ' Mit der Variante, die zu sehen ist: das Panel schreibt Markierung und Stichwoerter
            ' ueber dieses Element, und die gehoeren der Variante, nicht der Datei.
            Dim infoPath = ItemPathFor(imagePath)
            If _infoItem Is Nothing OrElse
               Not String.Equals(_infoItem.ItemPath, infoPath, PathIdentity.Comparison) Then
                _infoItem = ImageItem.CreateLightweight(infoPath)
            End If
            Return _infoItem
        End Function

        Private _infoItem As ImageItem

        ''' <summary>Startet einen Bildwechsel fürs Infopanel sofort: alte Hintergrund-Posts werden per
        ''' Token ungültig, das Panel bekommt ein neues ExifData-Objekt und das alte Histogramm wird
        ''' entfernt. Das passiert bewusst VOR dem eigentlichen Bitmap-/EXIF-Decode, damit schnelle
        ''' Filmstrip-Klicks nie sichtbare Daten des vorherigen Bildes stehen lassen.</summary>
        Private Function BeginInfoPanelSwitch(imagePath As String, Optional provisionalInfo As ExifData = Nothing) As Integer
            Dim token = System.Threading.Interlocked.Increment(_infoPanelLoadToken)
            SetProvisionalInfoPanelForPath(imagePath, provisionalInfo)
            Return token
        End Function

        Private Sub SetProvisionalInfoPanelForPath(imagePath As String, Optional provisionalInfo As ExifData = Nothing)
            InfoPanel.ExifInfo = If(provisionalInfo, ImageInfoService.BuildProvisionalFromCatalog(imagePath))
            _infoPanelShownForPath = imagePath
            ' Das Histogramm des alten Bildes ebenfalls sofort raus - es käme sonst als letztes
            ' Relikt des vorherigen Bildes erst mit dem Nachschub-Post weg.
            _histogramLoadedForPath = ""
            InfoPanel.ScopeImage = Nothing
        End Sub

        ''' Lädt das Analysebild für das aktuell offene Bild nach, falls es (weil die Info-Leiste
        ''' beim letzten LoadInfoPanelData-Aufruf ausgeblendet oder der Betrachter im Hintergrund
        ''' war) noch nicht berechnet wurde - aufgerufen beim Einblenden der Leiste, beim Wechsel in
        ''' den Betrachter und nach einem Wechsel der Darstellung.
        '''
        ''' AUS DEM ANGEZEIGTEN BILD, wie in Lightroom: das Analysebild beschreibt, was man sieht.
        ''' Bei einem RAW also die Entwicklung samt Rezept (oder die Kamera-Vorschau, wenn der
        ''' Betrachter nicht entwickelt), bei allen anderen Formaten genau das dekodierte Bild. Frueher
        ''' dekodierte dieser Weg die Datei ein zweites Mal - bei einem RAW die volle Entwicklung ohne
        ''' Rezept, 0,7 bis 1,8 s, waehrend Kacheln und Anzeige am selben Decode-Tor warteten. Jetzt
        ''' kostet er das Kopieren der Pixel (ToSkBitmap, auf dem UI-Faden, weil das angezeigte Bild
        ''' beim Weiterblaettern freigegeben wird) und das Zeichnen im Hintergrund.
        Private Sub EnsureHistogramLoaded()
            ' Sieht es niemand, wird auch nichts gerechnet.
            If Not IsScopeLive Then Return
            If String.IsNullOrEmpty(_currentImagePath) Then Return
            ' Fuer ein Video gibt es keines - auch nicht beim nachtraeglichen Einblenden der Leiste.
            If VideoPreviewService.IsSupportedVideo(_currentImagePath) Then Return
            ' Während eines Immich-Wechsels zeigt das Infopanel bereits den neuen Pseudo-Pfad,
            ' _currentImagePath verweist aber bis zum Downloadende noch auf die alte Temp-Datei.
            ' In dieser Zwischenzeit kein Histogramm nachladen, sonst erscheint wieder das alte Bild.
            If Not String.Equals(_infoPanelShownForPath, _currentImagePath, PathIdentity.Comparison) Then Return
            If String.Equals(_histogramLoadedForPath, _currentImagePath, PathIdentity.Comparison) Then Return

            Dim imagePath = _currentImagePath
            ' Auch hier gilt der Stand der Darstellung beim START: wer zweimal schnell umschaltet,
            ' bekommt sonst das Ergebnis des ersten Laufs zu sehen, und der Merker unten sperrt
            ' jeden weiteren Versuch (siehe ScopeSelectionViewModel.Generation).
            Dim scopeGeneration = ScopeSelectionViewModel.Generation
            ' Im Vergleich ist CurrentImage die ausgeblendete Einzelansicht. Das Scope muss deshalb
            ' aus dem Bitmap der aktuell ueberfahrenen Vergleichsflaeche entstehen. Ist sie noch
            ' nicht geladen, holt LoadCompareImages diesen Aufruf nach dem Einsetzen nach.
            Dim shown As Bitmap
            Dim scopeSource As String
            If _isCompareMode Then
                Dim pane = _comparePanes(_focusedComparePane)
                If Not pane.HasCurrentImage Then Return
                shown = pane.Image
                scopeSource = "compare"
            Else
                ' Das angezeigte Bild muss zu dieser Datei gehoeren; waehrend des Ladens steht noch
                ' das vorige da, dann holt RunBitmapLoad den Aufruf nach.
                shown = CurrentImage
                If shown Is Nothing OrElse Not String.Equals(_shownBitmapPath, imagePath, StringComparison.Ordinal) Then Return
                scopeSource = "shown"
            End If
            Dim pixels As SkiaSharp.SKBitmap
            Try
                pixels = ImageOrientationService.ToSkBitmap(shown)
            Catch
                Return
            End Try
            If pixels Is Nothing Then Return
            ' Der Schluessel ist das angezeigte Bild selbst: jedes neu geladene ist ein neues Objekt,
            ' und das Umschalten zwischen Histogramm, Waveform und Parade an DEMSELBEN trifft den
            ' Zwischenspeicher.
            Dim scopeKey = $"{scopeSource}:{imagePath}|{Runtime.CompilerServices.RuntimeHelpers.GetHashCode(shown)}"
            Task.Run(Sub()
                         Dim histogram As Bitmap
                         Using pixels
                             histogram = ImageProcessor.BuildScopeImage(pixels, 600, 300, scopeKey)
                         End Using
                         Dispatcher.UIThread.Post(Sub()
                                                       If Not String.Equals(_currentImagePath, imagePath, PathIdentity.Comparison) OrElse
                                                          Not String.Equals(_infoPanelShownForPath, imagePath, PathIdentity.Comparison) OrElse
                                                          scopeGeneration <> ScopeSelectionViewModel.Generation Then
                                                           histogram?.Dispose()
                                                           Return
                                                       End If
                                                       InfoPanel.ScopeImage = histogram
                                                       _histogramLoadedForPath = imagePath
                                                   End Sub)
                     End Sub)
        End Sub

        Public Sub RefreshLocalization()
            Me.RaisePropertyChanged(NameOf(SlideshowButtonText))
            Me.RaisePropertyChanged(NameOf(PositionText))
        End Sub

        Private Shared Function NormalizeRotationAngle(value As Double) As Double
            Dim rounded = CInt(Math.Round(value / 90.0)) * 90
            Return ((rounded Mod 360) + 360) Mod 360
        End Function

        Private Sub ResetViewerRotation()
            _suppressRotationDirty = True
            Try
                RotationAngle = 0
            Finally
                _suppressRotationDirty = False
            End Try
            _hasPendingRotationSave = False
        End Sub

        ''' <summary>Kann die Drehung dieses Bildes überhaupt dauerhaft werden - gebacken oder als
        ''' Rezept neben der Datei? Gebacken wird nur, wo ImageProcessor.CanReplaceOriginal es
        ''' erlaubt (JPEG, PNG, WebP): die Speicherroutine kann nur diese Formate an Ort und Stelle
        ''' erzeugen. Ins Rezept geht sie, wo RawSidecarService.WritesRecipe es sagt: RAW und PSD,
        ''' die nicht schreibbaren Rasterformate (TIFF, HEIC, JPEG XL ...), JPG, PNG und WebP mit der
        ''' Einstellung "neben dem Bild speichern" und jedes Bild, das schon ein Rezept hat (sonst
        ''' verrutschte dessen Zuschnitt auf den gedrehten Pixeln).
        '''
        ''' Die Arbeitskopie eines Serverbildes (Immich, Nextcloud) nie: weder die gedrehten Pixel
        ''' noch ein Rezept daneben gehen von hier zum Server, und beim naechsten Aufraeumen des
        ''' Temp-Ordners waere die Drehung fort. Dort bleibt sie reine Ansicht, wie bei PSD oder SVG.</summary>
        Private Shared Function CanPersistRotation(path As String) As Boolean
            If LibraryService.IsServerTempPath(path) Then Return False
            Return ImageProcessor.CanReplaceOriginal(path) OrElse RawSidecarService.WritesRecipe(path)
        End Function

        ''' <summary>Steht eine Drehung an, nach der <see cref="ConfirmPendingRotationAsync"/> fragen
        ''' koennte? Eher zu oft als zu selten: fuer ein Format, das die Drehung nicht behalten
        ''' kann, faellt die Frage dort spaeter still weg.</summary>
        Public ReadOnly Property HasPendingRotationQuestion As Boolean
            Get
                Return _hasPendingRotationSave AndAlso NormalizeRotationAngle(_rotationAngle) <> 0 AndAlso
                       Not String.IsNullOrEmpty(_currentImagePath)
            End Get
        End Property

        Public Async Function ConfirmPendingRotationAsync(actionDescription As String) As Task(Of Boolean)
            ' Jeder Weg aus dem Betrachter fragt hier, auch das Schliessen des Fensters: ein
            ' laufendes Speichern des Zuschnitts wird erst fertig.
            Await WaitForCropSaveAsync()
            If Not _hasPendingRotationSave OrElse NormalizeRotationAngle(_rotationAngle) = 0 Then Return True
            If String.IsNullOrEmpty(_currentImagePath) OrElse Not EntryExists(_currentImagePath) Then
                ResetViewerRotation()
                Return True
            End If

            ' Nur-lesbare Formate (PSD, SVG, ICO, Video, .fpx): gar nicht erst zum Speichern
            ' auffordern - die Drehung bleibt reine Ansicht und wird beim Wechsel verworfen.
            If Not CanPersistRotation(_currentImagePath) Then
                ResetViewerRotation()
                Return True
            End If

            Dim save = Await _mainVm.ShowConfirmAsync(
                LocalizationService.T("Drehung speichern?"),
                String.Format(
                    LocalizationService.T("Soll die Drehung von {0} gespeichert werden, bevor du {1}?"),
                    IO.Path.GetFileName(_currentImagePath),
                    LocalizationService.T(actionDescription)),
                LocalizationService.T("Speichern"),
                LocalizationService.T("Verwerfen"))
            If save Then
                If Not Await SavePendingRotationAsync() Then Return False
            Else
                ResetViewerRotation()
            End If

            Return True
        End Function

        Private Async Function SavePendingRotationAsync() As Task(Of Boolean)
            Dim angle = CInt(NormalizeRotationAngle(_rotationAngle))
            If angle = 0 Then
                ResetViewerRotation()
                Return True
            End If

            Return Await SaveGeometryAsync(Sub(adj) AppendRotationStep(adj, angle),
                                           LocalizationService.T("Drehung speichern"),
                                           LocalizationService.T("Drehung konnte nicht gespeichert werden"))
        End Function

        ''' <summary>Speichert Geometrieschritte am gezeigten Bild: ins Rezept daneben oder in die
        ''' Datei. Gemeinsam fuer das Drehen und das Zuschneiden im Betrachter.</summary>
        ''' <param name="appendSteps">Haengt die Schritte an das Rezept an.</param>
        ''' <param name="dialogTitle">Titel der Meldung, wenn es nicht gelingt, schon uebersetzt.</param>
        ''' <param name="recipeFailedText">Meldung, wenn das Rezept nicht geschrieben wurde, schon uebersetzt.</param>
        ''' <param name="shownStamp">Groesse und Aenderungszeit der Datei, aus der das gezeigte Bild
        ''' stammt; ohne Angabe gilt der Stand beim Beginn. Traegt sie beim Ersetzen einen anderen,
        ''' wird nichts ueberschrieben.</param>
        Private Async Function SaveGeometryAsync(appendSteps As Action(Of ImageAdjustments), dialogTitle As String,
                                                 recipeFailedText As String,
                                                 Optional shownStamp As (WriteUtc As DateTime, Length As Long)? = Nothing) As Task(Of Boolean)
            Dim source = _currentImagePath
            ' Die Variante, die zu sehen ist; nach dem Warten koennte ein anderes Bild stehen.
            Dim recipeTarget = ItemPathFor(source)

            ' RAW und PSD werden NIE neu geschrieben - wir könnten die Formate gar nicht erzeugen
            ' und würden die Datei durch ihre eigene eingebettete Vorschau ersetzen. Die Drehung geht
            ' stattdessen nicht-destruktiv in die Rezept-Begleitdatei (foto.cr2.fpxmp), genau wie
            ' beim Editor. Viewer, Filmstreifen und Kacheln lesen sie beim Anzeigen wieder aus.
            ' Dasselbe fuer jedes Bild, dessen Bearbeitung neben ihm liegt oder liegen soll
            ' (RawSidecarService.WritesRecipe), auch fuer ein JPG.
            If RawSidecarService.WritesRecipe(source) AndAlso Not LibraryService.IsServerTempPath(source) Then
                Return Await SaveGeometryToSidecarAsync(source, recipeTarget, appendSteps, dialogTitle, recipeFailedText)
            End If

            ' Die Nachbardatei geht danach ueber das Original, und SaveImage sieht nur die
            ' Nachbardatei. Ob das Original ersetzt werden darf, fragt deshalb dieser Weg selbst,
            ' bevor er etwas rechnet; abgewiesen heisst nicht gespeichert, mit derselben Meldung.
            If Not ImageProcessor.CanReplaceOriginal(source) Then
                DiagnosticLogService.LogAlways("Viewer.RotationSave",
                    $"refused: Original darf nicht ersetzt werden source={IO.Path.GetFileName(source)}")
                Await _mainVm.ShowMessageAsync(dialogTitle, LocalizationService.T("Bild konnte nicht gespeichert werden"))
                Return False
            End If
            ' CanReplaceOriginal fragt nach dem Film zuerst den Katalog. Traegt die Datei selbst
            ' doch einen (der Katalog irrte), geht die Drehung wie bei jedem Bild mit Film ins
            ' Rezept daneben, statt das Original samt Film zu ersetzen.
            If Await Task.Run(Function() ImageProcessor.OriginalCarriesAttachment(source)) Then
                Return Await SaveGeometryToSidecarAsync(source, recipeTarget, appendSteps, dialogTitle, recipeFailedText)
            End If

            Dim ext = IO.Path.GetExtension(source)
            Dim temp = IO.Path.Combine(IO.Path.GetDirectoryName(source), $"{TemporaryNames.StartFor(IO.Path.GetFileNameWithoutExtension(source))}.ferrumpix-rotate-{Guid.NewGuid():N}{ext}")
            Dim preserveMetadata = If(_mainVm?.Settings IsNot Nothing, _mainVm.Settings.PreserveMetadataOnSave, AppSettingsService.Load().PreserveMetadataOnSave)
            Dim ok = False
            Dim changedOutside = False
            Dim errorMessage As String = Nothing

            Try
                ok = Await Task.Run(Function()
                                        Dim expected = If(shownStamp, ReadFileStamp(source))
                                        If Not expected.HasValue Then Return False
                                        ' Die Geometrie als SCHRITT: die Geometriekette wertet die
                                        ' oberen Felder nicht mehr aus, dort steht sie wirkungslos.
                                        Dim adj As New ImageAdjustments()
                                        appendSteps(adj)
                                        ' Die Nachbardatei geht danach UEBER das Original: fehlt die
                                        ' Quelle, wird nicht ohne Aufnahmedaten gespeichert, sondern gar nicht.
                                        If Not ImageProcessor.SaveImage(source, temp, adj, 95, preserveMetadata,
                                                                        missingSource:=ImageProcessor.MissingSourceMetadata.Fail) Then Return False
                                        If Not EntryExists(temp) Then Return False
                                        ' NUR UEBER DEN STAND, DER ZU SEHEN WAR. Eine inzwischen
                                        ' geloeschte oder umbenannte Datei entstuende sonst neu, eine
                                        ' von aussen ersetzte ginge verloren.
                                        BeforeGeometryOverwrite?.Invoke(source)
                                        Dim found = ReadFileStamp(source)
                                        If Not found.HasValue Then Return False
                                        If found.Value.WriteUtc <> expected.Value.WriteUtc OrElse found.Value.Length <> expected.Value.Length Then
                                            changedOutside = True
                                            Return False
                                        End If
                                        ' Ueber das Original, und zwar hier auf dem Arbeitsfaden: der
                                        ' Schritt wartet, wenn gerade jemand die Datei liest (das
                                        ' Bild ist eben erst geoeffnet, siehe CopyOverOriginal).
                                        ImageProcessor.CopyOverOriginal(temp, source)
                                        Return True
                                    End Function)
                If ok Then
                    ExifService.Invalidate(source)
                    ShowSavedGeometry(source, recipeTarget)
                    Return True
                End If
                errorMessage = LocalizationService.T(If(changedOutside, "Datei wurde inzwischen geändert", "Bild konnte nicht gespeichert werden"))
                ' Damit ein zweiter Versuch von der neuen Fassung ausgeht.
                If changedOutside AndAlso String.Equals(source, _currentImagePath, PathIdentity.Comparison) Then ScheduleDiskReload()
            Catch ex As Exception
                errorMessage = ex.Message
            Finally
                Try
                    If EntryExists(temp) Then File.Delete(temp)
                Catch
                End Try
            End Try

            Await _mainVm.ShowMessageAsync(dialogTitle, If(errorMessage, LocalizationService.T("Bild konnte nicht gespeichert werden")))
            Return False
        End Function

        ''' <summary>Fuer den Pruefstand: laeuft auf dem Arbeitsfaden, wenn die neue Fassung fertig ist und
        ''' bevor sie das Original ersetzt.</summary>
        Friend Shared BeforeGeometryOverwrite As Action(Of String)

        ''' <summary>Laedt das Bild nach dem Speichern der Geometrie neu und setzt die Drehung der Ansicht
        ''' zurueck, aber nur, wenn es noch dasselbe Bild ist. Das Analysebild merkt sich nur den Pfad und
        ''' hielte sich sonst fuer aktuell.</summary>
        Private Sub ShowSavedGeometry(source As String, savedEntry As String)
            If Not String.Equals(source, _currentImagePath, PathIdentity.Comparison) OrElse
               Not String.Equals(savedEntry, ItemPathFor(source), PathIdentity.Comparison) Then Return
            _histogramLoadedForPath = ""
            LoadBitmap()
            ResetViewerRotation()
            UpdateStatus()
        End Sub

        ''' <summary>Haengt eine Vierteldrehung als Geometrieschritt an.
        '''
        ''' NICHT als oberes Feld: die Geometriekette liest ausschliesslich die Schrittliste, ein
        ''' dort abgelegter Winkel bliebe wirkungslos. Ist der LETZTE Schritt schon eine reine
        ''' Drehung, waechst deren Winkel - sonst sammelte jedes Drehen einen weiteren Schritt an,
        ''' und viermal drehen ergaebe vier Schritte statt keinem.</summary>
        Private Shared Sub AppendRotationStep(adj As ImageAdjustments, angle As Integer)
            If adj Is Nothing Then Return
            Dim quarter = ImageGeometryMapper.NormalizeQuarterTurn(angle)
            If quarter = 0 Then Return
            If adj.GeometryOperations Is Nothing Then adj.GeometryOperations = New List(Of GeometryOperation)()
            Dim last = adj.GeometryOperations.LastOrDefault()
            If last IsNot Nothing AndAlso last.Adjustments IsNot Nothing AndAlso
               String.Equals(last.Kind, "transform", StringComparison.OrdinalIgnoreCase) AndAlso
               Math.Abs(last.Adjustments.StraightenDegrees) < 0.0001F AndAlso
               Not last.Adjustments.FlipHorizontal AndAlso Not last.Adjustments.FlipVertical Then
                Dim combined = ImageGeometryMapper.NormalizeQuarterTurn(last.Adjustments.RotationDegrees + quarter)
                If combined = 0 Then
                    adj.GeometryOperations.Remove(last)
                Else
                    last.Adjustments.RotationDegrees = combined
                End If
                Return
            End If
            adj.GeometryOperations.Add(New GeometryOperation With {
                .Kind = "transform",
                .Adjustments = New ImageAdjustments With {.RotationDegrees = quarter}})
        End Sub

        ''' <summary>Legt Drehung und Zuschnitt einer RAW-Datei im Rezept-Sidecar ab (foto.cr2.fpxmp)
        ''' statt sie in Pixel zu backen. Ein schon vorhandenes Rezept (aus dem Editor) bleibt
        ''' vollständig erhalten - es kommen nur die Schritte dazu.</summary>
        Private Async Function SaveGeometryToSidecarAsync(source As String, recipeTarget As String, appendSteps As Action(Of ImageAdjustments),
                                                          dialogTitle As String, recipeFailedText As String) As Task(Of Boolean)
            Dim ok = False
            Dim errorMessage As String = Nothing
            Try
                ok = Await Task.Run(Function()
                                        ' Kein Rezept neben einer Datei, die es nicht mehr gibt.
                                        If Not File.Exists(source) Then Return False
                                        ' Ohne Rezept die Startwerte einer unbearbeiteten RAW: die neue
                                        ' Beistelldatei macht die Datei sonst zu einer bearbeiteten mit
                                        ' anderen Werten als vor dem Drehen.
                                        ' Eine VORHANDENE, aber nicht lesbare Beistelldatei bleibt
                                        ' liegen, wie sie ist: sie zu ersetzen hiesse, die Entwicklung
                                        ' darin fuer einen Schritt wegzuwerfen. Lesen, Anhaengen und
                                        ' Schreiben laufen unter einer Sperre (TryModifyRecipe).
                                        ' Der Startwert vorab und NUR OHNE Rezept: ForUneditedRaw oeffnet
                                        ' LibRaw, und das soll weder unter der Sperre laufen, an der alle
                                        ' Schreiber warten, noch bei jedem Drehen einer schon bearbeiteten
                                        ' Datei. Die Vorfrage ist nur eine Abkuerzung: verschwindet die
                                        ' Datei bis zur Sperre doch noch, wird der Startwert dort gerechnet.
                                        Dim isRaw = RawPreviewService.IsSupportedRaw(source)
                                        Dim makeStartValues = Function() If(isRaw, ImageAdjustments.ForUneditedRaw(source), New ImageAdjustments())
                                        Dim startValues = If(RawSidecarService.Exists(source), Nothing, makeStartValues())
                                        ' Gedreht oder zugeschnitten ist bearbeitet (RawSidecarService.IsEditedFile).
                                        Return RawSidecarService.TryModifyRecipe(
                                            recipeTarget,
                                            Function() If(startValues, makeStartValues()),
                                            appendSteps,
                                            edited:=True)
                                    End Function)
                If ok Then
                    ' Das Original ist unverändert - nur der Sidecar ist neu. Der Disk-Cache merkt das
                    ' von selbst (der Drehwinkel steckt im Cache-Dateinamen), aber die bereits
                    ' geladenen Bitmaps im Speicher muessen neu geladen werden, sonst bleibt die
                    ' Kachel im Filmstreifen und in der Gallery ungedreht stehen.
                    _mainVm?.ReloadThumbnailsForFile(source)
                    ShowSavedGeometry(source, recipeTarget)
                    Return True
                End If
                errorMessage = recipeFailedText
            Catch ex As Exception
                errorMessage = ex.Message
            End Try

            Await _mainVm.ShowMessageAsync(dialogTitle, If(errorMessage, recipeFailedText))
            Return False
        End Function

        Public Sub NavigatePrevious()
            _navDebouncer.QueuePrevious()
        End Sub

        Public Sub NavigateNext()
            _navDebouncer.QueueNext()
        End Sub

        ''' Für Mausrad-Navigation im Filmstrip/Viewer - normalisiert per Delta-Magnitude statt
        ''' pro Event einen vollen Schritt auszulösen (siehe FilmstripNavigationDebouncer.QueueWheelDelta).
        Public Sub NavigateByWheel(deltaY As Double)
            ' In einer gemischten Diashow folgt auch das Rad deren Reihenfolge. Ein Touchpad liefert
            ' dabei viele kleine Schuebe; mehr als ein Schritt je Viertelsekunde zaehlt nicht.
            If _slideshowSession AndAlso IsSlideshowShuffle AndAlso Not _isCompareMode Then
                If deltaY = 0 OrElse WheelDeltaGuard.IsImplausible(deltaY) OrElse
                   Environment.TickCount64 - _lastShuffleWheelStep < 250 Then Return
                _lastShuffleWheelStep = Environment.TickCount64
                If deltaY < 0 Then NavigateNextInSlideshowOrder() Else NavigatePreviousInSlideshowOrder()
                Return
            End If
            _navDebouncer.QueueWheelDelta(deltaY)
        End Sub

        Private Async Function CommitNavigateAsync(idx As Integer) As Task
            Await TryCommitNavigateAsync(idx)
        End Function

        ''' <summary>Bleibt der Betrachter gerade bei seinem Bild? So im Vollbild ueber ungespeicherten
        ''' Aenderungen des Editors und solange der Zuschneiderahmen steht. Der Grund steht dann in der
        ''' Fusszeile. Gilt fuers Blaettern und fuer eine Datei von aussen.</summary>
        Friend Function RefusesOtherImage() As Boolean
            If _mainVm?.IsFullscreenNavigationLocked Then
                StatusInfo = LocalizationService.T("Bildwechsel ist bei ungespeicherten Änderungen im Vollbild nicht möglich")
                Return True
            End If
            Return RefusesWhileCropping()
        End Function

        ''' <summary>Wechselt zu <paramref name="idx"/>; False, wenn nicht gewechselt wurde (gesperrt im
        ''' Vollbild bei ungespeicherten Aenderungen, oder die Rueckfrage zu einer Drehung abgebrochen).
        ''' Wer daneben eigenen Zustand fuehrt (der Weg einer gemischten Diashow), aendert ihn erst
        ''' nach einem True.</summary>
        Private Async Function TryCommitNavigateAsync(idx As Integer) As Task(Of Boolean)
            If RefusesOtherImage() Then Return False
            If Not Await ConfirmPendingRotationAsync("zu einem anderen Bild wechselst") Then Return False
            LoadPathAt(idx)
            RestartSlideshowCountdown()
            Return True
        End Function

        Private Sub LoadPathAt(idx As Integer)
            If idx < 0 OrElse idx >= _folderPaths.Count Then Return
            ' Im Vergleich setzt JEDE Navigation das naechste Bild in EIN Feld - Pfeiltasten, Mausrad
            ' und Filmstreifen laufen alle hier durch. Ohne diese Weiche wechselte nur das versteckte
            ' Einzelbild samt Infopanel, waehrend die sichtbaren Flaechen stehen blieben.
            ' Angeheftet, aber noch kein Vergleich: das naechste Bild oeffnet ihn - angeheftet in
            ' Feld 1, neu daneben. Dasselbe Bild nochmal anzusteuern tut nichts, und ein Video
            ' oeffnet keinen Vergleich.
            If Not _isCompareMode AndAlso IsImagePinned AndAlso
               Not String.Equals(_folderPaths(idx), _pinnedPath, PathIdentity.Comparison) AndAlso
               Not VideoPreviewService.IsSupportedVideo(VariantKey.FileOf(_folderPaths(idx))) Then
                OpenCompareFromPin(_folderPaths(idx))
                Return
            End If
            If IsFolderCompare Then
                ' Im Ordnervergleich wechseln alle Flaechen gemeinsam auf die Gruppe dieser Stelle.
                ShowFolderCompareGroupAt(idx)
                Return
            End If
            If _isCompareMode Then
                ' Bei zwei Feldern blaettert die rechte Flaeche, bei vier die aktive; ist das
                ' Bezugsbild aktiv, bleibt alles stehen (Feld 1 blaettert nicht).
                Dim browse = BrowsePaneIndex()
                If browse < 0 Then
                    ' IM VOLLBILD ist nur das aktive Feld zu sehen. Steht dort das Bezugsbild,
                    ' macht der erste Blaetterschritt das naechste belegte Feld aktiv und blaettert
                    ' es in der Richtung des Schritts weiter; das Bezugsbild bleibt, wie es ist.
                    ' Die Richtung wird VOR dem Wechsel abgelesen: danach steht die Stelle in der
                    ' Reihe auf dem Bild des neuen Felds.
                    Dim takeover = FullscreenTakeoverPane()
                    If takeover < 0 Then Return
                    Dim count = _folderPaths.Count
                    Dim forward = ((idx - _currentIndex) Mod count + count) Mod count
                    Dim direction = If(forward = 0 OrElse forward <= count \ 2, 1, -1)
                    FocusedComparePane = takeover
                    browse = BrowsePaneIndex()
                    If browse < 0 Then Return
                    idx = ((_currentIndex + direction) Mod count + count) Mod count
                End If
                ' Ein Bild kommt nie neben sich selbst, und Videos und Bilder ausserhalb der
                ' Auswahl bleiben aussen vor: Blaettern geht in derselben Richtung daran vorbei;
                ' gibt es kein anderes Bild, bleibt alles stehen.
                If Not IsBrowseTarget(_folderPaths(idx), browse) Then
                    idx = SkipToBrowseTarget(idx, browse)
                    If idx < 0 Then Return
                End If
                SetComparePane(browse, _folderPaths(idx))
                _currentIndex = idx
                Me.RaisePropertyChanged(NameOf(PositionText))
                Me.RaisePropertyChanged(NameOf(CurrentFilmstripIndex))
                Return
            End If
            If _isImmichSession Then
                LoadImmichAt(idx)
                Return
            End If
            ' Ein EINTRAG: der Pfad einer Datei oder der Schluessel einer zusaetzlichen Variante.
            Dim nextPath = _folderPaths(idx)
            If String.IsNullOrEmpty(nextPath) OrElse Not EntryExists(nextPath) Then
                _folderPaths.RemoveAll(Function(p) String.Equals(p, nextPath, PathIdentity.Comparison))
                If _folderPaths.Count = 0 Then
                    InvalidatePendingBitmapLoad() : CurrentImage = Nothing
                    CurrentImagePath = ""
                    CurrentFileName = ""
                    Return
                End If
                If idx >= _folderPaths.Count Then idx = _folderPaths.Count - 1
                nextPath = _folderPaths(idx)
                If String.IsNullOrEmpty(nextPath) OrElse Not EntryExists(nextPath) Then Return
            End If

            ' Die Laufrichtung des Vorlaufs der Nachbarbilder folgt den Schritten.
            NoteNeighborPrefetchStep(_currentIndex, idx)
            Dim startsFitted = StartsNextImageFitted(String.Equals(nextPath, CurrentItemPath, PathIdentity.Comparison))
            SetCurrentEntry(nextPath)
            CurrentIndex = idx
            BeginInfoPanelSwitch(_currentImagePath)
            ResetViewerRotation()
            ScaleX = 1.0
            ApplyZoomForNextImage(startsFitted)
            LoadBitmap()
            If _isFitToWindow Then UpdateFitZoom()
            UpdateStatus()
            LoadInfoPanelData(_currentImagePath)
            ApplyCatalogAttributes(_currentImagePath)
            Me.RaisePropertyChanged(NameOf(IsRawFile))
            Me.RaisePropertyChanged(NameOf(IsVideoFile))
            Me.RaisePropertyChanged(NameOf(ShowVideoUnavailableNotice))
            Me.RaisePropertyChanged(NameOf(HasNoMedia))
            Me.RaisePropertyChanged(NameOf(CanEdit))
            RaiseBatchButtons()
        End Sub

        ' ── Der Zoom beim Bildwechsel ────────────────────────────────────────────
        '
        ' Ab Werk bleibt die zuletzt gewaehlte Zoomart ueber einen Bildwechsel hinweg stehen (siehe
        ' ActiveZoomPreset). Ist "Zoom beim Blaettern behalten" aus, beginnt jedes ANDERE Bild
        ' eingepasst; dasselbe Bild, neu geladen, behaelt seinen Zoom. Der Vergleich ist davon
        ' ausgenommen: sein Zoom gilt fuer alle Flaechen und beim Verlassen weiter.

        Private _usesZoomOfCompare As Boolean

        ''' <summary>Oeffnet oder verlaesst einen Vergleich: die Einstellung zum Zoom beim Blaettern
        ''' gilt fuer das dabei geladene Bild nicht.</summary>
        Private Sub WithZoomOfCompare(load As Action)
            _usesZoomOfCompare = True
            Try
                load()
            Finally
                _usesZoomOfCompare = False
            End Try
        End Sub

        Private ReadOnly Property KeepsZoomWhileBrowsing As Boolean
            Get
                Return _usesZoomOfCompare OrElse _mainVm?.Settings Is Nothing OrElse _mainVm.Settings.ViewerKeepZoom
            End Get
        End Property

        ''' <summary>Beginnt das naechste Bild eingepasst? Vor dem Wechsel zu fragen, solange das
        ''' bisherige noch das gezeigte ist.</summary>
        Private Function StartsNextImageFitted(isSameImage As Boolean) As Boolean
            Return Not isSameImage AndAlso Not KeepsZoomWhileBrowsing
        End Function

        ''' <summary>Der Zoom beim Blaettern: eingepasst oder in der zuletzt gewaehlten Zoomart; bei
        ''' einem freien Zoom bleibt dessen Wert stehen.</summary>
        Private Sub ApplyZoomForNextImage(startsFitted As Boolean)
            If startsFitted Then ActiveZoomPreset = ZoomPresetMode.Fit
            Select Case _activeZoomPreset
                Case ZoomPresetMode.Fit
                    IsFitToWindow = True
                Case ZoomPresetMode.Actual
                    IsFitToWindow = False
                    ZoomLevel = 1.0
                Case Else
                    IsFitToWindow = False
            End Select
        End Sub

        ''' <summary>Der Zoom beim Oeffnen (<see cref="OpenImage"/>): wie in den Einstellungen gewaehlt
        ''' eingepasst oder 100 Prozent. Kommt das Bild im Betrachter an die Stelle eines anderen
        ''' (abgelegte Datei), ist das ein Bildwechsel und folgt der Einstellung zum Blaettern; wird
        ''' dabei dasselbe Bild neu geladen, bleibt der Zoom dann stehen.</summary>
        Private Sub ApplyZoomForOpenedImage(isSameImage As Boolean)
            If Not KeepsZoomWhileBrowsing Then
                Dim mode = _mainVm.CurrentMode
                If isSameImage AndAlso (mode = AppMode.Viewer OrElse mode = AppMode.Editor) Then Return
                If Not isSameImage AndAlso mode = AppMode.Viewer Then
                    ApplyZoomForNextImage(startsFitted:=True)
                    Return
                End If
            End If
            IsFitToWindow = If(_mainVm?.Settings IsNot Nothing, _mainVm.Settings.ViewerOpenFitToWindow, True)
            ActiveZoomPreset = If(_isFitToWindow, ZoomPresetMode.Fit, ZoomPresetMode.Actual)
        End Sub

        ''' <summary>Angeheftet, aber noch kein Vergleich: das angesteuerte Bild oeffnet ihn, mit der
        ''' gemerkten Feldzahl. Bei vier Feldern kommen die naechsten Bilder der Reihe dazu.</summary>
        Private Sub OpenCompareFromPin(target As String)
            Dim pinned = _pinnedPath
            If String.IsNullOrWhiteSpace(pinned) OrElse String.IsNullOrWhiteSpace(target) Then Return
            If Not EntryExists(pinned) OrElse Not EntryExists(target) Then Return
            WithZoomOfCompare(Sub() OpenImage(pinned))
            Dim fields = RememberedCompareFieldCount()
            Dim entries As New List(Of String) From {pinned, target}
            Dim after = _folderPaths.FindIndex(Function(p) String.Equals(p, target, PathIdentity.Comparison))
            entries.AddRange(NextCompareCandidates(after + 1, entries, fields - 2))
            ActivateCompare(entries, fields, Nothing)
        End Sub

        ''' <summary>Darf dieser Eintrag beim Blaettern in die Flaeche <paramref name="pane"/>? Ein
        ''' Bild des Vergleichs (kein Video, in der Auswahl), das in keinem anderen Feld steht.</summary>
        Private Function IsBrowseTarget(entry As String, pane As Integer) As Boolean
            Return IsCompareCandidate(entry) AndAlso Not IsShownInOtherPane(entry, pane)
        End Function

        ''' <summary>Der naechste Index in Blaetterrichtung, der in die Flaeche darf; -1, wenn es
        ''' keinen gibt. Die Richtung kommt aus dem kuerzeren Weg vom aktuellen Bild her, weil der
        ''' Filmstreifen ringsum laeuft; am Ende der Reihe geht es vorne weiter.</summary>
        Private Function SkipToBrowseTarget(idx As Integer, pane As Integer) As Integer
            Dim count = _folderPaths.Count
            If count < 2 Then Return -1
            Dim forward = ((idx - _currentIndex) Mod count + count) Mod count
            Dim direction = If(forward = 0 OrElse forward <= count \ 2, 1, -1)
            Dim candidate = idx
            For i = 1 To count - 1
                candidate = ((candidate + direction) Mod count + count) Mod count
                If IsBrowseTarget(_folderPaths(candidate), pane) Then Return candidate
            Next
            Return -1
        End Function

        ''' <summary>Im Vergleich: laesst sich dieser Eintrag ansteuern? Nein, wenn das Bezugsbild
        ''' aktiv ist (Feld 1 blaettert nicht) oder der Eintrag nicht in das Feld darf, das
        ''' blaettert.</summary>
        Private Function IsBlockedInCompare(entry As String) As Boolean
            If Not _isCompareMode Then Return False
            ' Im Ordnervergleich ist jede Stelle eine Gruppe, und jede laesst sich ansteuern.
            If IsFolderCompare Then Return False
            Dim browse = BrowsePaneIndex()
            Return browse < 0 OrElse Not IsBrowseTarget(entry, browse)
        End Function

        ''' <summary>POS1 und ENDE: zum ersten bzw. letzten Bild des Ordners, in Betrachter und
        ''' Vollbild. Immer in der Reihenfolge des Ordners, auch in einer gemischten Diashow: der
        ''' Rand einer Zufallsfolge waere kein festes Bild. Im Vergleich wird das angeheftete Bild
        ''' uebersprungen, wie beim Blaettern.</summary>
        Public Async Sub NavigateToEdge(toLast As Boolean)
            Try
                Dim count = _folderPaths.Count
                If count = 0 Then Return
                Dim direction = If(toLast, -1, 1)
                Dim idx = If(toLast, count - 1, 0)
                While idx >= 0 AndAlso idx < count AndAlso IsBlockedInCompare(_folderPaths(idx))
                    idx += direction
                End While
                If idx < 0 OrElse idx >= count OrElse (idx = _currentIndex AndAlso RejectedGapIndex() < 0) Then Return
                Await CommitNavigateAsync(idx)
            Catch ex As Exception
                DiagnosticLogService.LogException("ViewerViewModel.NavigateToEdge", ex)
            End Try
        End Sub

        Public Async Sub NavigateToItem(item As ImageItem)
            Try
                If item Is Nothing Then Return
                ' Ein Klick auf das angeheftete Bild im Filmstreifen tut nichts: es ist gedimmt, weil
                ' es im Vergleich nicht neben sich selbst stehen kann. Dasselbe gilt fuer ein Bild,
                ' das schon in einem anderen Feld steht, fuer ein Video und solange das Bezugsbild
                ' aktiv ist.
                If IsCompareAnchorPath(item.ItemPath) OrElse IsBlockedInCompare(item.ItemPath) Then Return
                Dim idx = _folderPaths.FindIndex(Function(p) String.Equals(p, item.ItemPath, PathIdentity.Comparison))
                If idx >= 0 Then Await CommitNavigateAsync(idx)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.NavigateToItem", ex)
            End Try
        End Sub

        ''' <summary>Loeschen ist im Vergleich gesperrt. Dort stehen ZWEI Bilder nebeneinander, und
        ''' welches der Knopf traefe, waere nicht ablesbar - der Fokus ist eine feine Markierung, kein
        ''' Sicherheitsmerkmal fuer eine nicht umkehrbare Aktion. Wer loeschen will, verlaesst den
        ''' Vergleich; dann ist eindeutig, was gemeint ist.</summary>
        Public ReadOnly Property CanDeleteCurrent As Boolean
            Get
                Return Not _isCompareMode AndAlso Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                       ShownFileBelongsToCurrentItem
            End Get
        End Property

        Private Async Sub DeleteCurrent()
            Try
                Await DeleteCurrentAsync()
            Catch ex As Exception
                ' Async Sub: eine Ausnahme landete sonst beim Dispatcher.
                DiagnosticLogService.LogException("ViewerViewModel.DeleteCurrent", ex)
            End Try
        End Sub

        Private Async Function DeleteCurrentAsync() As Task
            If _isSavingCrop Then
                Dim savingPath = _currentImagePath
                Await WaitForCropSaveAsync()
                If Not String.Equals(savingPath, _currentImagePath, PathIdentity.Comparison) Then Return
            End If
            If Not CanDeleteCurrent Then Return
            ' In einer Serversitzung ist _currentImagePath nur die heruntergeladene Temp-Kopie - die zu
            ' löschen wäre wirkungslos (sie wäre beim nächsten Blättern wieder da). Gemeint ist das
            ' Element auf dem Server, und WELCHER Server sagt das Element selbst: bei Nextcloud ist
            ' die Immich-Kennung leer, und der Weg endete dort wortlos.
            ' Aus einem Serveralbum geöffnet: Löschen nimmt das Bild nur aus dem Album, wie in der
            ' Galerie (GalleryViewModel.DeleteSelected).
            If CurrentAlbumItem() IsNot Nothing Then
                Dim ignoredAlbum = RemoveCurrentFromAlbumAsync()
                Return
            End If
            If CurrentNextcloudItem() IsNot Nothing Then
                Dim ignoredNextcloud = DeleteCurrentNextcloudFileAsync()
                Return
            End If
            If _isImmichSession Then
                Dim ignored = DeleteCurrentImmichAssetAsync()
                Return
            End If
            If String.IsNullOrEmpty(_currentImagePath) Then Return
            ' Geloescht wird der gezeigte EINTRAG: eine Variante, solange die Datei mehrere hat,
            ' sonst die Datei (DeleteEntry).
            Dim deletedPath = CurrentItemPath
            ' Live Photo: die andere Haelfte geht mit (MainWindowViewModel.RequestDeletePaths). Steht
            ' sie als eigener Eintrag im Streifen, faellt sie unten mit heraus. Gesucht wird sie im
            ' Hintergrund, fuer den festgehaltenen Pfad.
            Dim livePartner = Await LivePartnerOfCurrentAsync()
            ' Waehrend der Suche ein anderes Bild gezeigt: der Befehl galt dem vorigen, geloescht
            ' wird dann nichts.
            If Not String.Equals(CurrentItemPath, deletedPath, PathIdentity.Comparison) Then Return
            DeleteEntry(deletedPath, Sub()
                                                           ' Der Rueckruf kommt auch, wenn das Loeschen
                                                           ' scheiterte (Papierkorb nicht erreichbar,
                                                           ' keine Rechte). Dann ist die Datei noch da:
                                                           ' sie bleibt im Streifen und wird neu geladen,
                                                           ' denn vor dem Loeschen wurde ihr Bild freigegeben.
                                                           If EntryExists(deletedPath) Then
                                                               Dim stillAt = _folderPaths.FindIndex(Function(p) String.Equals(p, deletedPath, PathIdentity.Comparison))
                                                               If stillAt >= 0 AndAlso String.Equals(CurrentItemPath, deletedPath, PathIdentity.Comparison) Then LoadPathAt(stillAt)
                                                               Return
                                                           End If
                                                           _folderPaths.RemoveAll(Function(p) String.Equals(p, deletedPath, PathIdentity.Comparison) OrElse Not EntryExists(p) AndAlso
                                                                                              String.Equals(VariantKey.FileOf(p), VariantKey.FileOf(deletedPath), PathIdentity.Comparison))
                                                           DropDeletedLivePartner(livePartner)
                                                           If _currentIndex >= _folderPaths.Count Then _currentIndex = _folderPaths.Count - 1
                                                           If _currentIndex >= 0 Then
                                                               LoadFilmstrip(reuseItems:=True)
                                                               LoadPathAt(_currentIndex)
                                                           Else
                                                               InvalidatePendingBitmapLoad() : CurrentImage = Nothing
                                                               CurrentImagePath = ""
                                                               CurrentFileName = ""
                                                               _mainVm.BackToGallery(IO.Path.GetDirectoryName(deletedPath))
                                                           End If
                                                       End Sub)
        End Function

        ''' <summary>Das angezeigte Serverbild, wenn es aus einem Album stammt (ImageItem.ServerAlbumId).</summary>
        Private Function CurrentAlbumItem() As ImageItem
            If Not _isImmichSession Then Return Nothing
            If _currentIndex < 0 OrElse _currentIndex >= _immichSessionItems.Count Then Return Nothing
            Dim item = _immichSessionItems(_currentIndex)
            If item Is Nothing OrElse Not item.IsRemoteAsset OrElse String.IsNullOrEmpty(item.ServerAlbumId) Then Return Nothing
            Return item
        End Function

        ''' <summary>Nimmt das angezeigte Bild aus seinem Serveralbum. Auf dem Server bleibt es
        ''' erhalten, deshalb braucht es keinen der Schalter für das Löschen. Danach rückt der
        ''' Betrachter weiter wie nach dem Löschen.</summary>
        Private Async Function RemoveCurrentFromAlbumAsync() As Task
            Dim item = CurrentAlbumItem()
            If item Is Nothing OrElse _currentIndex >= _folderPaths.Count Then Return

            If Not AppSettingsService.Load().DeleteSkipConfirmation Then
                Dim question = String.Format(LocalizationService.T("{0} Bild(er) aus dem Album nehmen? Sie bleiben auf dem Server erhalten."), 1)
                If Not Await _mainVm.ShowConfirmAsync(LocalizationService.T("Aus dem Album nehmen"), question,
                                                      LocalizationService.T("Aus dem Album nehmen"),
                                                      LocalizationService.T("Abbrechen")) Then Return
            End If

            Dim ok As Boolean
            If item.IsImmichAsset Then
                Dim done = Await ImmichService.RemoveAssetsFromAlbumAsync(item.ServerAlbumId, {item.ImmichAssetId})
                ok = done IsNot Nothing AndAlso done.Count > 0
            Else
                Dim name = If(String.IsNullOrEmpty(item.NextcloudPath), item.FileName, item.NextcloudPath)
                ok = Await NextcloudService.RemoveFromAlbumAsync(item.ServerAlbumId, item.NextcloudFileId, name)
            End If
            If Not ok Then
                StatusInfo = LocalizationService.T("Nicht aus dem Album genommen")
                Return
            End If

            If item.IsImmichAsset Then
                _mainVm.Gallery?.RemoveImmichItems({item.ImmichAssetId})
            Else
                _mainVm.Gallery?.RemovePathsFromCurrentView({item.FilePath})
            End If
            RemoveFromServerSession(item)
        End Function

        ''' <summary>Nimmt ein auf dem Server geloeschtes oder aus dem Album genommenes Element aus der
        ''' Sitzung und rueckt weiter. Gesucht wird das ELEMENT, nicht die Stelle von jetzt: waehrend
        ''' der Rueckfrage und der Anfrage kann weitergeblaettert worden sein, und dann fiele das
        ''' falsche Bild aus der Reihe.</summary>
        Private Sub RemoveFromServerSession(item As ImageItem)
            If Not _isImmichSession Then Return
            Dim idx = _immichSessionItems.IndexOf(item)
            If idx < 0 OrElse idx >= _folderPaths.Count Then Return
            Dim wasCurrent = idx = _currentIndex
            _folderPaths.RemoveAt(idx)
            _immichSessionItems.RemoveAt(idx)

            If _folderPaths.Count = 0 Then
                InvalidatePendingBitmapLoad() : CurrentImage = Nothing
                CurrentImagePath = ""
                CurrentFileName = ""
                _mainVm.CurrentMode = AppMode.Gallery
                Return
            End If

            If Not wasCurrent Then
                If idx < _currentIndex Then _currentIndex -= 1
                LoadFilmstrip()
                ' Auch ohne neue Stelle melden: die Gesamtzahl hat sich geaendert.
                CurrentIndex = _currentIndex
                Return
            End If
            If idx >= _folderPaths.Count Then idx = _folderPaths.Count - 1
            LoadFilmstrip()
            LoadImmichAt(idx)
        End Sub

        ''' <summary>Löscht die gerade gezeigte Nextcloud-Datei auf dem Server. Gegenstück zum
        ''' Immich-Weg darunter, mit denselben zwei Schaltern: erlaubt sein muss es, und „endgültig"
        ''' geht am Papierkorb vorbei. Danach rückt der Betrachter weiter.</summary>
        Private Async Function DeleteCurrentNextcloudFileAsync() As Task
            Dim item = CurrentNextcloudItem()
            If item Is Nothing OrElse _currentIndex < 0 OrElse _currentIndex >= _folderPaths.Count Then Return

            Dim settings = AppSettingsService.Load()
            If Not settings.NextcloudAllowDelete Then
                StatusInfo = LocalizationService.T("Löschen in Nextcloud ist nicht erlaubt")
                Return
            End If

            Dim pathInTree = item.NextcloudPath
            If String.IsNullOrEmpty(pathInTree) Then
                Dim info = Await NextcloudService.GetInfoAsync(item.NextcloudFileId)
                If info IsNot Nothing Then
                    item.ApplyNextcloudMetadata(info)
                    pathInTree = item.NextcloudPath
                End If
            End If
            If String.IsNullOrEmpty(pathInTree) Then
                StatusInfo = LocalizationService.T("Löschen fehlgeschlagen")
                Return
            End If

            Dim permanent = settings.NextcloudDeletePermanently
            If Not settings.DeleteSkipConfirmation Then
                Dim question = If(permanent,
                                  String.Format(LocalizationService.T("{0} Bild(er) endgültig vom Server löschen? Der Papierkorb hilft danach nicht mehr."), 1),
                                  String.Format(LocalizationService.T("{0} Bild(er) auf dem Server löschen?"), 1))
                If Not Await _mainVm.ShowDeleteConfirmAsync(LocalizationService.T("Löschen"), question, permanent) Then Return
            End If

            Dim ok = If(permanent,
                        Await NextcloudService.DeleteFilePermanentlyAsync(pathInTree),
                        Await NextcloudService.DeleteFileAsync(pathInTree))
            If Not ok Then
                StatusInfo = If(String.IsNullOrEmpty(NextcloudService.LastError),
                                LocalizationService.T("Löschen fehlgeschlagen"), NextcloudService.LastError)
                Return
            End If

            _mainVm.Gallery?.RemovePathsFromCurrentView({item.FilePath})
            RemoveFromServerSession(item)
        End Function

        ''' <summary>Löscht das gerade gezeigte Immich-Asset auf dem Server. Erfordert die Einstellung
        ''' "Löschen in Immich erlauben"; "Endgültig löschen" umgeht den Immich-Papierkorb. Danach rückt der
        ''' Betrachter im Album weiter (bzw. zurück in die Galerie, wenn nichts mehr übrig ist).</summary>
        Private Async Function DeleteCurrentImmichAssetAsync() As Task
            Dim assetId = _currentImmichAssetId
            If String.IsNullOrEmpty(assetId) OrElse _currentIndex < 0 OrElse _currentIndex >= _immichSessionItems.Count Then Return
            Dim item = _immichSessionItems(_currentIndex)

            Dim settings = AppSettingsService.Load()
            If Not settings.ImmichAllowDelete Then
                StatusInfo = LocalizationService.T("Löschen in Immich ist in den Einstellungen nicht erlaubt")
                Return
            End If

            Dim permanent = settings.ImmichDeletePermanently
            If Not settings.DeleteSkipConfirmation Then
                Dim verb = If(permanent,
                              LocalizationService.T("endgültig aus Immich löschen"),
                              LocalizationService.T("in den Immich-Papierkorb verschieben"))
                Dim confirmText = If(permanent, LocalizationService.T("Löschen"), LocalizationService.T("In den Papierkorb"))
                If Not Await _mainVm.ShowDeleteConfirmAsync(LocalizationService.T("Aus Immich löschen"),
                                                      $"{CurrentFileName} {verb}?",
                                                      permanent,
                                                      confirmText,
                                                      LocalizationService.T("Abbrechen")) Then Return
            End If

            If Not Await ImmichService.DeleteAssetsAsync({assetId}, force:=permanent) Then
                StatusInfo = LocalizationService.T("Löschen in Immich fehlgeschlagen")
                Return
            End If

            _mainVm.Gallery?.RemoveImmichItems({assetId})
            RemoveFromServerSession(item)
        End Function

        ''' <summary>Auf WELCHES Bild sich die naechste Menueaktion bezieht. Leer heisst: das
        ''' auf der Buehne. Gesetzt wird es beim Oeffnen des Kontextmenues, wenn der Klick auf
        ''' einer Filmstreifen-Kachel lag - dann meint der Nutzer diese und nicht die Buehne.</summary>
        Public Property ContextTargetPath As String = ""

        ''' <summary>Ist das Ziel ein Video? Dann faellt alles weg, was auf Bildpixeln arbeitet.
        ''' Gefragt wird ueber ImageItem, damit dieselbe Erkennung gilt wie in der Galerie.</summary>
        Private Function TargetIsVideo() As Boolean
            Dim path = TargetPath()
            If String.IsNullOrWhiteSpace(path) Then Return False
            Return New ImageItem(path).IsVideoFile
        End Function

        ''' <summary>Das gezeigte Bild als Element, im Vergleich das des aktiven Feldes. Eine zusaetzliche
        ''' Variante ist ihr eigenes Element, der Filmstreifen fuehrt Dateien.</summary>
        Friend Function StageItem() As ImageItem
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return Nothing
            If Not VariantKey.IsVariant(CurrentItemPath) Then
                Dim shown = FilmstripItems.FirstOrDefault(Function(i) i IsNot Nothing AndAlso
                                                              PathIdentity.AreSame(i.FilePath, _currentImagePath))
                If shown IsNot Nothing Then Return shown
            End If
            If Not IO.File.Exists(_currentImagePath) Then Return Nothing
            Return New ImageItem(CurrentItemPath)
        End Function

        ''' <summary>Der Knopf "Bildgröße ändern" in der Leiste: dieselbe Regel wie der Menueeintrag. Beim
        ''' Zuschneiden ruht er, denn dort gibt es auch das Menue nicht.</summary>
        Public ReadOnly Property CanResizeCurrent As Boolean
            Get
                Return Not _isCropping AndAlso ShownFileBelongsToCurrentItem AndAlso ContextMenuBuilder.OffersResize({StageItem()})
            End Get
        End Property

        ''' <summary>Die Knoepfe "Konvertieren nach" und "Exportieren nach", ebenso.</summary>
        Public ReadOnly Property CanExportCurrent As Boolean
            Get
                Return Not _isCropping AndAlso ShownFileBelongsToCurrentItem AndAlso ContextMenuBuilder.OffersExport({StageItem()})
            End Get
        End Property

        Private Sub RaiseBatchButtons()
            Me.RaisePropertyChanged(NameOf(CanResizeCurrent))
            Me.RaisePropertyChanged(NameOf(CanExportCurrent))
        End Sub

        ''' <summary>Der Pfad, auf den sich eine Menueaktion bezieht. Leer, solange die gezeigte Datei
        ''' nicht zum aktuellen Serverbild gehoert: dann tut die Aktion nichts.</summary>
        Private Function TargetPath() As String
            Dim target = If(ContextTargetPath, "")
            If target <> "" AndAlso EntryExists(target) Then Return target
            If Not ShownFileBelongsToCurrentItem Then Return ""
            Return _currentImagePath
        End Function

        ''' <summary>Reicht das ANGEZEIGTE Bild an einen Stapel-Ablauf der Galerie weiter.
        ''' Konvertieren, Exportieren und Filter unterscheiden sich nur in der Zeile, die sie
        ''' aufrufen - der Weg zum Element ist derselbe wie bei ResizeCurrent.</summary>
        ''' <param name="wholeShot">Die Aktion meint die Aufnahme: steht das Bild in der Galerie fuer ein
        ''' zugeklapptes RAW+JPEG-Paar, geht ihre Kachel weiter, und die Galerie nimmt das verborgene
        ''' JPEG dazu (<see cref="CollapsedPairTile"/>).</param>
        Private Sub WithCurrentImage(ablauf As Action(Of GalleryViewModel, IList(Of ImageItem)), Optional wholeShot As Boolean = False)
            Try
                Dim path = TargetPath()
                If String.IsNullOrWhiteSpace(path) Then Return
                Dim gallery = _mainVm?.Gallery
                If gallery Is Nothing Then Return

                ' Der Filmstreifen fuehrt Dateien. Wird eine zusaetzliche Variante gezeigt, ist sie
                ' gemeint und bekommt ihr eigenes Element.
                Dim itemPath = ItemPathFor(path)
                Dim item = If(wholeShot, CollapsedPairTile(itemPath), Nothing)
                If item Is Nothing AndAlso Not VariantKey.IsVariant(itemPath) Then
                    item = FilmstripItems.FirstOrDefault(Function(i) i IsNot Nothing AndAlso
                                                             PathIdentity.AreSame(i.FilePath, path))
                End If
                If item Is Nothing Then
                    If Not EntryExists(path) Then Return
                    item = New ImageItem(itemPath)
                End If
                If Not item.IsImage Then Return

                ablauf(gallery, New List(Of ImageItem) From {item})
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.StapelAblauf", ex)
            End Try
        End Sub

        ''' <summary>Dasselbe fuer einen Ablauf, der einen Task liefert - und der Task wird ERWARTET.
        ''' Das Try/Catch der Fassung darueber endet sonst am ersten Await, und was danach schief
        ''' geht, steht in keinem Protokoll: der Nutzer klickt, und nichts geschieht.</summary>
        Private Async Function WithCurrentImageAsync(ablauf As Func(Of GalleryViewModel, IList(Of ImageItem), Task),
                                                     Optional wholeShot As Boolean = False) As Task
            Try
                Dim path = TargetPath()
                If String.IsNullOrWhiteSpace(path) Then Return
                Dim gallery = _mainVm?.Gallery
                If gallery Is Nothing Then Return

                ' Der Filmstreifen fuehrt Dateien. Wird eine zusaetzliche Variante gezeigt, ist sie
                ' gemeint und bekommt ihr eigenes Element.
                Dim itemPath = ItemPathFor(path)
                Dim item = If(wholeShot, CollapsedPairTile(itemPath), Nothing)
                If item Is Nothing AndAlso Not VariantKey.IsVariant(itemPath) Then
                    item = FilmstripItems.FirstOrDefault(Function(i) i IsNot Nothing AndAlso
                                                             PathIdentity.AreSame(i.FilePath, path))
                End If
                If item Is Nothing Then
                    If Not EntryExists(path) Then Return
                    item = New ImageItem(itemPath)
                End If
                If Not item.IsImage Then Return

                Await ablauf(gallery, New List(Of ImageItem) From {item})
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.StapelAblauf", ex)
                StatusInfo = LocalizationService.T("Aktion fehlgeschlagen")
            End Try
        End Function

        ''' <summary>Nach einer Ortsaenderung: die Ortszeile der Infoleiste zeigt sonst weiter den
        ''' alten Stand, und "Aufnahmeort einfügen" nennt im Menue noch den vorherigen Ort.</summary>
        Private Sub AfterPlaceChanged()
            InfoPanel.RefreshPlace()
            RefreshContextActions()
        End Sub

        ''' <summary>Kopiert die Anpassungen des gezeigten Bildes in die gemeinsame Ablage. Der
        ''' Betrachter hat keine Statuszeile: geht es nicht (über die Tasten kommt man auch dann
        ''' hierher, wenn das Menü den Befehl nicht anböte), sagt eine Meldung warum.</summary>
        Private Async Function CopyAdjustmentsCurrentAsync() As Task
            Dim refused As String = Nothing
            WithCurrentImage(Sub(g, i)
                                 If Not GalleryViewModel.HasCopyableAdjustments(i(0)) Then
                                     refused = LocalizationService.T("Anpassungen lassen sich nur von einem einzelnen Bild kopieren, dessen Bearbeitung in einer Begleitdatei liegt")
                                     Return
                                 End If
                                 g.CopyAdjustmentsFromImageItems(i)
                             End Sub)
            RefreshContextActions()
            If refused IsNot Nothing AndAlso _mainVm IsNot Nothing Then
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Anpassungen kopieren"), refused)
            End If
        End Function

        ''' <summary>Fügt die kopierten Anpassungen auf das gezeigte Bild ein, mit denselben Regeln
        ''' wie in der Galerie (ein JPG, PNG oder WebP erst nach Rückfrage), und lädt es danach neu.</summary>
        ''' <param name="chooseEntries">"Einfügen mit Auswahl": vorher fragen, welche Regler.</param>
        Private Async Function PasteAdjustmentsCurrentAsync(Optional chooseEntries As Boolean = False) As Task
            Dim refused As String = Nothing
            Dim pasted = False
            Await WithCurrentImageAsync(Async Function(g, i)
                                            If Not GalleryViewModel.HasCopiedAdjustments Then
                                                refused = LocalizationService.T("Es sind keine Anpassungen kopiert")
                                                Return
                                            End If
                                            If Not GalleryViewModel.CanPasteAdjustments(i(0)) Then
                                                refused = LocalizationService.T("Auf diese Bilder lassen sich keine Anpassungen einfügen.")
                                                Return
                                            End If
                                            Await g.PasteAdjustmentsToImageItemsAsync(i, chooseEntries:=chooseEntries)
                                            pasted = True
                                        End Function)
            If pasted Then ReloadCurrentImageFromDisk()
            If refused IsNot Nothing AndAlso _mainVm IsNot Nothing Then
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Anpassungen einfügen"), refused)
            End If
        End Function

        ''' <summary>Zeigt eine andere Variante der gezeigten Datei: die mit dieser Kennung, leer
        ''' fuer die Standardvariante. Geschrieben wird dabei nichts.</summary>
        Private Sub ShowVariant(variantId As String)
            If String.IsNullOrEmpty(_currentImagePath) OrElse Not EntryExists(_currentImagePath) Then Return
            If Not ShownFileBelongsToCurrentItem Then Return
            variantId = If(variantId, "")
            If String.Equals(variantId, CurrentVariantId, StringComparison.OrdinalIgnoreCase) Then Return
            OpenImage(VariantKey.Make(_currentImagePath, variantId), _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
            RefreshContextActions()
        End Sub

        ''' <summary>Legt neben dem gezeigten Bild eine Variante an, benennt die gezeigte um oder
        ''' löscht sie, mit dem Ablauf der Galerie. Danach zeigt der Betrachter die Variante, um
        ''' die es ging: die neue, die umbenannte, nach dem Löschen die Standardvariante. Eine
        ''' Ablehnung kommt als Meldung, weil der Betrachter keine Statuszeile hat.</summary>
        Private Async Function ChangeVariantCurrentAsync(change As GalleryViewModel.VariantAction) As Task
            ' Loeschen ist EIN Weg, ob ueber das Menue oder ueber ENTF: er nimmt den Eintrag aus der
            ' Liste und blaettert weiter (DeleteCurrent, DeleteEntry).
            If change = GalleryViewModel.VariantAction.Delete Then
                DeleteCurrent()
                Return
            End If
            Dim refused As String = Nothing
            Dim affected As String = Nothing
            Await WithCurrentImageAsync(Async Function(g, i)
                                            affected = Await g.ChangeVariantForImageItemAsync(i(0), change,
                                                                                              Sub(text) refused = text)
                                        End Function)
            If affected IsNot Nothing AndAlso PathIdentity.AreSame(VariantKey.FileOf(affected), _currentImagePath) Then
                ' Auch nach dem Umbenennen: der Name steht in der Titelzeile. Die gemerkte Kennung
                ' faellt vorher weg, damit das Oeffnen das Bild sicher neu laedt.
                _variantId = ""
                OpenImage(affected, _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
                ' Eine neue Variante legt man an, um sie zu bearbeiten: es geht gleich mit ihr in
                ' den Editor.
                If change <> GalleryViewModel.VariantAction.Rename AndAlso _mainVm IsNot Nothing Then
                    Await _mainVm.OpenImageInEditor(affected, EditorFilmstripPaths(), _thumbCacheScopeId, _thumbCacheScopeName)
                End If
            End If
            RefreshContextActions()
            If refused IsNot Nothing AndAlso _mainVm IsNot Nothing Then
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Varianten"), refused)
            End If
        End Function

        Private Async Function SetPlaceCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.SetPlaceForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            AfterPlaceChanged()
        End Function

        ''' <summary>Der Ort aus einer Aufzeichnung, fuer das angezeigte Bild. Lohnt auch fuer ein
        ''' einzelnes: die Aufnahmezeit steht schon da, die Koordinate muss niemand abtippen.</summary>
        Private Async Function SetPlaceFromTrackCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.SetPlaceFromTrackForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            AfterPlaceChanged()
        End Function

        ''' <summary>Der Urheberrechtshinweis fuer das angezeigte Bild - derselbe Weg wie beim
        ''' Aufnahmeort, damit Galerie, Betrachter und Editor dieselbe Regel und dieselbe
        ''' Rueckmeldung haben.</summary>
        Private Async Function SetCopyrightCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.SetCopyrightForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            ' Refresh und nicht ShowItem: der Pfad hat sich nicht geaendert, nur sein Inhalt - und
            ' bei gleichem Pfad steigt das Panel sofort wieder aus, ohne neu zu lesen.
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>Die Aufnahmezeit fuer das angezeigte Bild, auf demselben Weg wie der
        ''' Urheberrechtshinweis darueber.</summary>
        Private Async Function SetCaptureDateCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.SetCaptureDateForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>Datei und Katalog fuer das angezeigte Bild vergleichen, ueber die Galerie.</summary>
        Private Async Function CompareMetadataCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.CompareMetadataForImageItemsAsync(i)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>Katalog und Datei fuer das angezeigte Bild abgleichen, ueber die Galerie.</summary>
        Private Async Function TransferCatalogCurrentAsync(toCatalog As Boolean) As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.TransferCatalogForImageItemsAsync(i, toCatalog)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>Die Stichwoerter des angezeigten Bildes in seine Datei, ueber die Galerie.</summary>
        Private Async Function WriteKeywordsToFilesCurrentAsync(aiWords As Boolean) As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.WriteKeywordsToFilesForImageItemsAsync(i, aiWords)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>Titel und Beschreibung fuer das angezeigte Bild, auf demselben Weg wie der
        ''' Urheberrechtshinweis darueber.</summary>
        Private Async Function SetDescriptionCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.SetDescriptionForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        Private Async Function ReanalyzeAiTagsCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.ReanalyzeAiTagsForImageItemsAsync(i)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        ''' <summary>KI-Stichwoerter entfernen, Gesichter suchen und Personen entfernen fuer das
        ''' angezeigte Bild, auf denselben Wegen wie die Galerie.</summary>
        Private Async Function RemoveAiTagsCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.RemoveAiTagsFromImageItemsAsync(i)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        Private Async Function ScanFacesCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.ScanFacesForImageItemsAsync(i)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        Private Async Function RemoveFacesCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.RemoveFacesFromImageItemsAsync(i)
                                        End Function)
            InfoPanel.Refresh()
            RefreshContextActions()
        End Function

        Private Async Function RemovePlaceCurrentAsync() As Task
            Await WithCurrentImageAsync(Async Function(g, i)
                                            Await g.RemovePlaceFromImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            AfterPlaceChanged()
        End Function

        ''' <summary>"Metadaten entfernen" fuer das angezeigte Bild. Die Datei wird AN ORT UND STELLE
        ''' neu geschrieben; mit den Aufnahmedaten faellt auch die EXIF-Drehung weg, deshalb wird
        ''' danach neu geladen - sonst laege auf der Buehne weiter das Bild von vorher.
        '''
        ''' Nur, wenn tatsaechlich geschrieben wurde: nach einem Abbruch in der Rueckfrage waere der
        ''' Neuaufbau ein sichtbares Flackern ohne Grund.</summary>
        Private Async Function RemoveMetadataCurrentAsync() As Task
            Dim path = TargetPath()
            Dim changedCount = 0
            Await WithCurrentImageAsync(Async Function(g, i)
                                            changedCount = Await g.RemoveMetadataForImageItemsAsync(i)
                                        End Function, wholeShot:=True)
            ' Die Leiste des Betrachters ist eine eigene; sie liest nach dem Neuladen zwar neu, nach
            ' einem Abbruch oder einem gescheiterten Schreiben aber nicht.
            InfoPanel.Refresh()
            RefreshContextActions()
            If changedCount = 0 OrElse String.IsNullOrWhiteSpace(path) OrElse Not EntryExists(path) Then Return

            Dim item = FilmstripItems.FirstOrDefault(Function(i) i IsNot Nothing AndAlso
                                                         PathIdentity.AreSame(i.FilePath, path))
            item?.EvictThumbnail()
            OpenImage(ItemPathFor(path), _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
        End Function

        ''' <summary>Strg+R im Betrachter: derselbe "Bildgröße ändern"-Ablauf wie in der Galerie, nur für
        ''' das angezeigte Bild. Bewusst über die Galerie-Umsetzung, damit Dialog, Überschreiben/Kopie und
        ''' der Immich-Weg an EINER Stelle stehen. Danach wird das Bild neu geladen - beim Überschreiben
        ''' liegt auf dem Pfad jetzt eine andere Datei.
        '''
        ''' Function statt Sub, damit der Befehl als CreateFromTask darauf warten kann und
        ''' bis zum Ende gesperrt bleibt - sonst startet ein zweites STRG+R mitten im Schreiblauf
        ''' einen zweiten Durchgang über dieselbe Datei.</summary>
        Private Async Function ResizeCurrentAsync() As Task
            Try
                If String.IsNullOrWhiteSpace(_currentImagePath) OrElse Not ShownFileBelongsToCurrentItem Then Return
                Dim gallery = _mainVm?.Gallery
                If gallery Is Nothing Then Return

                ' Dasselbe Element, nach dem sich der Knopf richtet: bei einer zusaetzlichen Variante sie.
                Dim item = StageItem()
                If item Is Nothing OrElse Not item.IsImage Then Return

                Await gallery.ResizeImageItemsAsync(New List(Of ImageItem) From {item})

                If EntryExists(_currentImagePath) Then
                    item.EvictThumbnail()
                    OpenImage(CurrentItemPath, _folderPaths, _thumbCacheScopeId, _thumbCacheScopeName)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("ViewerViewModel.ResizeCurrent", ex)
                StatusInfo = LocalizationService.T("Aktion fehlgeschlagen")
            End Try
        End Function

        Private Async Sub RenameCurrent()
            Try
                Await RenameCurrentAsync()
            Catch ex As Exception
                ' Async Sub: eine Ausnahme landete sonst beim Dispatcher.
                DiagnosticLogService.LogException("ViewerViewModel.RenameCurrent", ex)
            End Try
        End Sub

        Private Async Function RenameCurrentAsync() As Task
            If String.IsNullOrEmpty(_currentImagePath) OrElse Not ShownFileBelongsToCurrentItem Then Return
            ' Eine zusaetzliche Variante hat ihren eigenen Namen; der der Datei gehoert allen.
            If CurrentVariantId.Length > 0 Then
                RenameVariantCurrentCommand.Execute(Nothing)
                Return
            End If
            Dim oldPath = _currentImagePath
            ' Live Photo: die andere Haelfte bekommt denselben Stamm (MainWindowViewModel.RequestRenamePath).
            ' Gesucht wird sie im Hintergrund, fuer den festgehaltenen Pfad; zeigt der Betrachter
            ' danach ein anderes Bild, galt der Befehl dem vorigen und entfaellt.
            Dim livePartner = Await LivePartnerOfCurrentAsync()
            If Not String.Equals(_currentImagePath, oldPath, PathIdentity.Comparison) Then Return
            _mainVm.RequestRenamePath(oldPath, Sub(newPath)
                                                   FollowRenamedLivePartner(livePartner, newPath)
                                                   ' Alle Eintraege der Datei ziehen um, auch die ihrer
                                                   ' zusaetzlichen Varianten.
                                                   For idx = 0 To _folderPaths.Count - 1
                                                       Dim entryId As String = Nothing
                                                       If String.Equals(VariantKey.Split(_folderPaths(idx), entryId), oldPath, PathIdentity.Comparison) Then
                                                           _folderPaths(idx) = VariantKey.Make(newPath, entryId)
                                                       End If
                                                   Next
                                                   LoadFilmstrip()
                                                   OpenImage(newPath, _folderPaths)
                                               End Sub,
                                      pairPartner:=GalleryViewModel.HiddenPairImages(CollapsedPairTile(oldPath)).FirstOrDefault()?.FilePath)
        End Function

        Public Sub ReleaseCurrentImageIfAny(paths As IEnumerable(Of String))
            If String.IsNullOrEmpty(_currentImagePath) OrElse paths Is Nothing Then Return
            If paths.Any(Function(p) String.Equals(p, _currentImagePath, PathIdentity.Comparison)) Then
                InvalidatePendingBitmapLoad()
                CurrentImage = Nothing
            End If
        End Sub

        ''' <summary>Ein Umbenennen ist gescheitert: das dafuer freigegebene Bild kommt wieder.</summary>
        Friend Sub ShowReleasedImageAgain()
            If Not _diskWatchViewActive OrElse _currentImage IsNot Nothing OrElse Not EntryExists(_currentImagePath) Then Return
            LoadBitmap()
        End Sub

        ''' <summary>Die Zwischenablage haengt am TopLevel und ist nur von der View aus
        ''' erreichbar. Frueher stand hier ein LEERER Rumpf mit genau diesem Hinweis - das Kommando
        ''' gab es, es tat nur nichts, und ein Menueeintrag darauf waere still wirkungslos gewesen.
        ''' Die View setzt den Haken beim Anhaengen.</summary>
        Public Property CopyPathToClipboard As Action(Of String)

        Private Sub CopyToClipboard()
            Dim path = TargetPath()
            If String.IsNullOrEmpty(path) Then Return
            CopyPathToClipboard?.Invoke(path)
        End Sub

        ''' <summary>Druckt das gerade angezeigte Bild. Der Betrachter arbeitet auf Pfaden - bei
        ''' einem Immich-Asset ist _currentImagePath bereits die lokale Temp-Kopie, es braucht also
        ''' keine gesonderte Auflösung wie in der Galerie.</summary>
        Private Sub PrintCurrent()
            If String.IsNullOrEmpty(_currentImagePath) OrElse Not EntryExists(_currentImagePath) Then Return
            If Not ShownFileBelongsToCurrentItem Then Return
            ' Ausserhalb des Editors gibt es nur die kleine Vorschau; das Blatt bliebe leer.
            If AffinityPreviewService.IsSupportedAffinity(_currentImagePath) Then
                StatusInfo = LocalizationService.T("Affinity-Dateien lassen sich nur aus dem Editor drucken oder exportieren.")
                Return
            End If
            _mainVm?.ShowPrintDialog(New List(Of String) From {_currentImagePath})
        End Sub

        Private Sub OpenInFileManager()
            Dim path = TargetPath()
            If String.IsNullOrEmpty(path) Then Return
            Dim folder = IO.Path.GetDirectoryName(path)
            ShellOpenService.Open(folder, "Viewer.OpenInFileManager")
        End Sub

        ''' <summary>Kommt VOR jeder Zoomaenderung, die um die Mitte des Sichtfensters gehen soll:
        ''' Plus und Minus (Taste wie Knopf), der Sprung auf 100 Prozent und Z. Die View merkt sich
        ''' dabei, welche Stelle des Bildes gerade in der Mitte steht, und rueckt sie nach dem
        ''' Neu-Vermessen wieder dorthin. Ohne das blieb der Ausschnitt oben links stehen, und 100
        ''' Prozent zeigten die obere Ecke statt der Bildmitte (Nutzerbefund). Das Mausrad verankert
        ''' am Zeiger und geht nicht hier durch.</summary>
        Public Event CenteredZoomRequested As EventHandler

        Public Sub ZoomIn()
            RaiseEvent CenteredZoomRequested(Me, EventArgs.Empty)
            ActiveZoomPreset = ZoomPresetMode.Manual
            IsFitToWindow = False
            ZoomLevel = ZoomLevel * 1.25
        End Sub

        Public Sub ZoomOut()
            RaiseEvent CenteredZoomRequested(Me, EventArgs.Empty)
            ActiveZoomPreset = ZoomPresetMode.Manual
            IsFitToWindow = False
            ZoomLevel = ZoomLevel / 1.25
        End Sub

        ' Die Stelle, um die der naechste Sprung auf 100 Prozent gehen soll. Nur von ToggleActualZoom
        ' und ToggleActualZoomAt gesetzt und vom Kommando sofort verbraucht.
        Private _pendingZoomAnchor As ZoomAnchorEventArgs

        ''' <summary>Z: zwischen 100 Prozent und Einpassen wechseln. Aus einem freien Zoom geht es
        ''' auf 100 Prozent, erst das zweite Z passt wieder ein. Sind Fokusfelder zu sehen, geht
        ''' der Sprung auf 100 Prozent auf das Feld (<see cref="FocusZoomAnchor"/>) statt auf die
        ''' Mitte des Sichtfensters: dafuer blendet man sie ein, um dort die Schaerfe zu pruefen.
        ''' Der Knopf fuer 100 Prozent bleibt bei der Mitte.</summary>
        Public Sub ToggleActualZoom()
            Dim focus = FocusZoomAnchor
            ToggleActualZoomAround(If(focus.HasValue, New ZoomAnchorEventArgs(focus.Value.X, focus.Value.Y), Nothing))
        End Sub

        ''' <summary>Dasselbe per Doppelklick: der Sprung auf 100 Prozent laesst die Stelle
        ''' (<paramref name="x"/>, <paramref name="y"/>; Anteile des gezeigten Bildes) am Punkt
        ''' <paramref name="viewportPoint"/> des Sichtfensters stehen, auch bei sichtbaren
        ''' Fokusfeldern: gezeigt hat man auf sie. Im Vergleich gilt sie fuer die aktive Flaeche.</summary>
        Public Sub ToggleActualZoomAt(x As Double, y As Double, viewportPoint As Avalonia.Point)
            ToggleActualZoomAround(New ZoomAnchorEventArgs(x, y, viewportPoint))
        End Sub

        Private Sub ToggleActualZoomAround(anchor As ZoomAnchorEventArgs)
            If ActiveZoomPreset = ZoomPresetMode.Actual Then
                ZoomFitCommand.Execute(Nothing)
            Else
                _pendingZoomAnchor = anchor
                ZoomActualCommand.Execute(Nothing)
                _pendingZoomAnchor = Nothing
            End If
        End Sub

        Public Sub SetImageViewportSize(width As Double, height As Double)
            _imageViewportWidth = Math.Max(0, width)
            _imageViewportHeight = Math.Max(0, height)
            If _isFitToWindow Then
                UpdateFitZoom()
            End If
        End Sub

        Private Sub UpdateFitZoom()
            If Not _isFitToWindow Then Return

            Dim fitZoom = CalculateFitZoom()
            ZoomLevel = fitZoom
        End Sub

        Private _compareViewportWidth As Double
        Private _compareViewportHeight As Double

        ''' <summary>Die Groesse EINER Vergleichsflaeche. Der Vergleich braucht eine eigene, weil die
        ''' einzelne Bildflaeche waehrenddessen ausgeblendet ist und damit Groesse null meldet - das
        ''' Einpassen rechnete sonst mit einer Flaeche von null und lieferte stumpf 100 %.</summary>
        Public Sub SetCompareViewportSize(width As Double, height As Double)
            _compareViewportWidth = Math.Max(0, width)
            _compareViewportHeight = Math.Max(0, height)
            If _isCompareMode AndAlso _isFitToWindow Then UpdateFitZoom()
        End Sub

        Private Function CalculateFitZoom() As Double
            ' Im Vergleich zaehlt das Bild IN DER FLAECHE, nicht das versteckte Einzelbild. Bei RAW
            ' sind das zwei verschiedene Groessen: die Flaechen zeigen die volle Entwicklung, das
            ' Einzelbild die kleine eingebettete Vorschau. Mit deren Groesse gerechnet fiel das
            ' Einpassen um den Faktor zwischen beiden daneben.
            If _isCompareMode Then
                ' Das Bild des aktiven Felds; solange es noch laedt, das erste, das schon da ist.
                Dim source = If(_comparePanes(_focusedComparePane).Image,
                                VisibleComparePanes().Select(Function(p) p.Image).FirstOrDefault(Function(b) b IsNot Nothing))
                If source Is Nothing OrElse _compareViewportWidth <= 0 OrElse _compareViewportHeight <= 0 Then Return 1.0
                Return FitFactor(source.Size.Width, source.Size.Height,
                                       _compareViewportWidth, _compareViewportHeight)
            End If

            If CurrentImage Is Nothing OrElse _imageViewportWidth <= 0 OrElse _imageViewportHeight <= 0 Then
                Return 1.0
            End If

            Dim imageWidth = CurrentImage.Size.Width
            Dim imageHeight = CurrentImage.Size.Height
            Dim angle = CInt(Math.Round(RotationAngle))
            angle = ((angle Mod 360) + 360) Mod 360
            If angle = 90 OrElse angle = 270 Then
                Dim tmp = imageWidth
                imageWidth = imageHeight
                imageHeight = tmp
            End If

            If imageWidth <= 0 OrElse imageHeight <= 0 Then
                Return 1.0
            End If

            ' Beim Zuschneiden bleibt ringsum Platz fuer die Griffe, die ueber den Bildrand hinausragen.
            Dim border = If(_isCropping, 2 * CropHandleRoom, 0.0)
            Return FitFactor(imageWidth, imageHeight, _imageViewportWidth - border, _imageViewportHeight - border)
        End Function

        ''' <summary>Die EINE Einpassen-Rechnung fuer Einzelbild und Vergleich. Vorher stand sie nur
        ''' im Einzelbild-Weg; der Vergleich hatte gar keine.</summary>
        Private Function FitFactor(imageWidth As Double, imageHeight As Double,
                                         flaecheBreite As Double, flaecheHoehe As Double) As Double
            If imageWidth <= 0 OrElse imageHeight <= 0 OrElse flaecheBreite <= 0 OrElse flaecheHoehe <= 0 Then Return 1.0
            Dim fitScale = Math.Max(0.05, Math.Min(flaecheBreite / imageWidth, flaecheHoehe / imageHeight))

            ' "Nur wenn größer": kleinere Bilder nicht auf die Darstellungsfläche hochskalieren,
            ' sondern in Originalgröße (100%) zeigen - "Immer einpassen" (Default) skaliert dagegen
            ' auch kleinere Bilder auf die volle Fläche.
            If String.Equals(_mainVm?.Settings?.ViewerFitBehavior, "OnlyWhenLarger", StringComparison.OrdinalIgnoreCase) Then
                Return Math.Min(fitScale, 1.0)
            End If
            Return fitScale
        End Function

        Public Sub RaiseFullscreenChanged()
            Me.RaisePropertyChanged(NameOf(IsFullscreenMode))
            Me.RaisePropertyChanged(NameOf(TransparencyBackgroundBrush))
            SyncInfoPanelVisibility()
        End Sub

        Private Sub MarkCurrentFilmstripItem()
            If FilmstripItems Is Nothing Then Return
            ' Ein verworfenes, noch gezeigtes Bild hat keine Kachel mehr; sein Nachbar ist nicht gemeint.
            Dim markedIndex = If(RejectedGapIndex() >= 0, -1, _currentIndex)
            For i = 0 To FilmstripItems.Count - 1
                FilmstripItems(i).IsSelected = (i = markedIndex)
            Next
        End Sub

        Private Sub StartSlideshow()
            If _folderPaths.Count < 2 OrElse RefusesWhileCropping() Then Return
            ' Im Vollbild aus dem Editor mit ungespeicherten Aenderungen ist das Blaettern gesperrt;
            ' eine Diashow scheiterte dort an jedem Takt mit derselben Meldung.
            If _mainVm?.IsFullscreenNavigationLocked Then
                StatusInfo = LocalizationService.T("Bildwechsel ist bei ungespeicherten Änderungen im Vollbild nicht möglich")
                Return
            End If
            _mainVm.EnterFullscreen()
            ' Fortsetzen nach dem Anhalten behaelt die gemischte Runde: sonst kaemen nach jeder
            ' Pause Bilder doppelt, die in dieser Runde schon zu sehen waren.
            If Not _slideshowSession Then _slideshowShuffleQueue.Clear()
            _slideshowSession = True
            IsSlideshowPlaying = True
            ' Die laufende Diashow entwickelt ihr naechstes Bild selbst vor.
            _neighborPrefetch?.Clear()
            Dim intervalSeconds = If(_mainVm?.Settings IsNot Nothing, _mainVm.Settings.ViewerSlideshowIntervalSeconds, 3)
            _slideshowIntervalMs = Math.Max(1, intervalSeconds) * 1000.0
            _slideshowTimer = New Timer(_slideshowIntervalMs)
            AddHandler _slideshowTimer.Elapsed, AddressOf OnSlideshowTick
            _slideshowTimer.AutoReset = True
            _slideshowTimer.Start()
            ' Das erste Bild steht schon; das naechste nicht erst beim ersten Wechsel entwickeln.
            If _currentImage IsNot Nothing Then StartSlideshowPrefetch()
        End Sub

        ''' <summary>Haelt die Diashow an, ohne sie zu beenden: das Vollbild bleibt, und das Bild
        ''' laesst sich zoomen und verschieben. Fortgesetzt wird mit der Leertaste oder dem Knopf
        ''' der Bedienleiste, dann mit der vollen Pause.</summary>
        Public Sub PauseSlideshow()
            If Not _isSlideshowPlaying Then Return
            StopSlideshowTimer()
        End Sub

        ''' <summary>Das Vollbild ohne laufende Diashow verhaelt sich wie eine angehaltene: die
        ''' Sitzung beginnt, der Takt steht. Bedienleiste, die Anzeige "Angehalten", das Zoomen
        ''' mit dem Rad und das Fortsetzen haengen alle an IsSlideshowPaused. Eine schon
        ''' laufende Sitzung bleibt, wie sie ist.</summary>
        Public Sub EnterPausedSlideshowSession()
            If _slideshowSession Then Return
            _slideshowShuffleQueue.Clear()
            _slideshowSession = True
            Me.RaisePropertyChanged(NameOf(IsSlideshowPaused))
        End Sub

        ''' <summary>Beendet die Diashow ganz; das Vollbild verlassen ruft das.</summary>
        Public Sub StopSlideshow()
            StopSlideshowTimer()
            _slideshowSession = False
            _slideshowShuffleHistory.Clear()
            DiscardSlideshowPrefetch()
            Me.RaisePropertyChanged(NameOf(IsSlideshowPaused))
        End Sub

        Private Sub StopSlideshowTimer()
            IsSlideshowPlaying = False
            _slideshowVideoEndSequence += 1
            ' Ein Tick, der beim Anhalten schon auf dem Weg zum UI-Faden ist, blättert nicht mehr.
            System.Threading.Interlocked.Increment(_slideshowCountdown)
            If _slideshowTimer IsNot Nothing Then
                _slideshowTimer.Stop()
                RemoveHandler _slideshowTimer.Elapsed, AddressOf OnSlideshowTick
                _slideshowTimer.Dispose()
                _slideshowTimer = Nothing
            End If
        End Sub

        ''' <summary>Jeder Bildwechsel während der Diashow startet die Pause von vorn, auch einer von
        ''' Hand: sonst kam das nächste Bild nach der RESTZEIT der alten Pause, bei langer Pause und
        ''' Weiterschalten von Hand also viel zu früh. Alle Wege (Tasten, Rad, Filmstreifen und die
        ''' Diashow selbst) laufen durch CommitNavigateAsync.</summary>
        Private Sub RestartSlideshowCountdown()
            If Not _isSlideshowPlaying OrElse _slideshowTimer Is Nothing Then Return
            System.Threading.Interlocked.Increment(_slideshowCountdown)
            _slideshowTimer.Stop()
            _slideshowTimer.Start()
        End Sub

        Private Sub OnSlideshowTick(sender As Object, e As ElapsedEventArgs)
            Dim countdown = System.Threading.Volatile.Read(_slideshowCountdown)
            Dispatcher.UIThread.InvokeAsync(Sub()
                If countdown <> _slideshowCountdown Then Return
                If _folderPaths.Count = 0 Then Return
                If IsVideoFile Then
                    If Not SlideshowSkipsVideo() Then
                        If Not IsVideoPlaying Then StartPendingVideoAutoplay()
                        Return
                    End If
                    ' Der Schritt nach einem natuerlichen Ende (ContinueSlideshowAfterVideoEndAsync)
                    ' kaeme sonst noch dazu und uebersprang ein Bild.
                    _slideshowVideoEndSequence += 1
                End If
                AdvanceSlideshow()
            End Sub)
        End Sub

        ''' <summary>Hat es keinen Sinn, dass die Diashow auf das gezeigte Video wartet? So bei fehlender
        ''' Wiedergabe, einem gescheiterten Laden und einem Film, der schon zu Ende ist. Ein laufender,
        ''' ein noch ladender und ein angehaltener Film werden abgewartet.</summary>
        Private Function SlideshowSkipsVideo() As Boolean
            If IsVideoPlaying Then Return False
            If Not IsVideoPlaybackAvailable OrElse _mediaPlayer Is Nothing Then Return True
            Return _finishedVideoPath.Length > 0 AndAlso
                   String.Equals(_finishedVideoPath, _currentImagePath, PathIdentity.Comparison)
        End Function

        ''' <summary>Der nächste Schritt der Diashow: der Reihe nach, oder mit „Zufällige Reihenfolge"
        ''' das nächste Bild aus einer gemischten Runde. Jedes Bild kommt einmal dran, bevor neu
        ''' gemischt wird; das gerade gezeigte steht in der neuen Runde nicht vorn.</summary>
        Private Async Sub AdvanceSlideshow()
            Try
                If _mainVm?.Settings Is Nothing OrElse Not _mainVm.Settings.ViewerSlideshowShuffle OrElse _folderPaths.Count < 2 Then
                    NavigateNext()
                    Return
                End If
                ' Laeuft schon ein gemischter Wechsel (etwa mit offener Rueckfrage zu einer Drehung),
                ' tut ein zweiter nichts: beide saehen denselben Kopf der Runde, wechselten nach der
                ' Bestaetigung zweimal dorthin und trugen den Weg doppelt ein.
                If _slideshowShuffleStepRunning Then Return
                _slideshowShuffleStepRunning = True
                Try
                    Await AdvanceShuffledAsync()
                Finally
                    _slideshowShuffleStepRunning = False
                End Try
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.AdvanceSlideshow", ex)
            End Try
        End Sub

        ''' <summary>Sperre fuer einen laufenden gemischten Wechsel, vorwaerts wie zurueck: beide
        ''' aendern Runde und Weg und warten unterwegs womoeglich auf eine Rueckfrage.</summary>
        Private _slideshowShuffleStepRunning As Boolean

        Private Async Function AdvanceShuffledAsync() As Task
            Dim currentPath = If(RejectedGapIndex() >= 0, CurrentItemPath,
                                 If(_currentIndex >= 0 AndAlso _currentIndex < _folderPaths.Count, _folderPaths(_currentIndex), Nothing))
            For pass = 1 To 2
                If _slideshowShuffleQueue.Count = 0 Then RefillSlideshowShuffleQueue(currentPath)
                While _slideshowShuffleQueue.Count > 0
                    ' Gelesen, nicht entnommen: das Bild verlaesst die Runde erst mit einem Wechsel,
                    ' der wirklich stattfand. Bricht die Rueckfrage zu einer Drehung ab oder ist das
                    ' Blaettern gesperrt, bleibt es vorn und kommt beim naechsten Versuch dran.
                    Dim nextPath = _slideshowShuffleQueue.Peek()
                    Dim idx = If(String.Equals(nextPath, currentPath, PathIdentity.Comparison), -1,
                                 _folderPaths.FindIndex(Function(p) String.Equals(p, nextPath, PathIdentity.Comparison)))
                    If idx < 0 Then
                        ' Das aktuelle Bild oder eines, das es nicht mehr gibt: verwerfen.
                        _slideshowShuffleQueue.Dequeue()
                        Continue While
                    End If
                    If Not Await TryCommitNavigateAsync(idx) Then Return
                    If _slideshowShuffleQueue.Count > 0 AndAlso
                       String.Equals(_slideshowShuffleQueue.Peek(), nextPath, PathIdentity.Comparison) Then
                        _slideshowShuffleQueue.Dequeue()
                    End If
                    ' Fuer "Zurueck": der gemischte Weg laesst sich nicht aus den Stellen ablesen.
                    ' Eingetragen wird ebenfalls erst nach dem Wechsel.
                    If currentPath IsNot Nothing Then _slideshowShuffleHistory.Push(currentPath)
                    Return
                End While
            Next
        End Function

        ''' <summary>Die in dieser Diashow gemischt gezeigten Bilder, das zuletzt verlassene oben.
        ''' "Zurueck" geht diesen Weg zurueck; das Ende der Diashow leert ihn.</summary>
        Private ReadOnly _slideshowShuffleHistory As New Stack(Of String)()
        Private _lastShuffleWheelStep As Long

        ''' <summary>Weiter waehrend einer Diashow mit Zufallsreihenfolge: das naechste Bild der
        ''' gemischten Runde, wie beim automatischen Weiterschalten. Sonst, und ausserhalb einer
        ''' Diashow, der Reihe nach. Vorher blaetterten Pfeiltasten und Knoepfe auch in einer
        ''' gemischten Diashow immer der Reihe nach; wer bei langer Pause von Hand weiterschaltet,
        ''' sah vom Zufall so nie etwas.</summary>
        Private Sub NavigateNextInSlideshowOrder()
            If _slideshowSession AndAlso IsSlideshowShuffle AndAlso Not _isCompareMode Then
                AdvanceSlideshow()
            Else
                NavigateNext()
            End If
        End Sub

        ''' <summary>Zurueck waehrend einer gemischten Diashow: das zuvor gezeigte Bild dieser Diashow.
        ''' Ist der Weg leer (am Anfang), oder ausserhalb einer gemischten Diashow, der Reihe nach.</summary>
        Private Async Sub NavigatePreviousInSlideshowOrder()
            Try
                If _slideshowSession AndAlso IsSlideshowShuffle AndAlso Not _isCompareMode Then
                    ' Dieselbe Sperre wie vorwaerts (AdvanceSlideshow): ein zweiter Schritt, waehrend
                    ' einer auf eine Rueckfrage wartet, nahme denselben Eintrag ein zweites Mal.
                    If _slideshowShuffleStepRunning Then Return
                    _slideshowShuffleStepRunning = True
                    Try
                        While _slideshowShuffleHistory.Count > 0
                            Dim back = _slideshowShuffleHistory.Peek()
                            Dim idx = _folderPaths.FindIndex(Function(p) String.Equals(p, back, PathIdentity.Comparison))
                            If idx < 0 Then
                                ' Das Bild gibt es nicht mehr: aus dem Weg nehmen und das davor versuchen.
                                _slideshowShuffleHistory.Pop()
                                Continue While
                            End If
                            ' Erst nach dem Wechsel aus dem Weg nehmen: wird die Rueckfrage zu einer
                            ' Drehung abgebrochen oder ist das Blaettern gesperrt, bleibt der Weg, wie er war.
                            If Await TryCommitNavigateAsync(idx) Then _slideshowShuffleHistory.Pop()
                            Return
                        End While
                    Finally
                        _slideshowShuffleStepRunning = False
                    End Try
                End If
                NavigatePrevious()
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerViewModel.NavigatePreviousInSlideshowOrder", ex)
            End Try
        End Sub

        Private Sub RefillSlideshowShuffleQueue(currentPath As String)
            Dim order = _folderPaths.Where(Function(p) Not String.Equals(p, currentPath, PathIdentity.Comparison)).ToArray()
            Random.Shared.Shuffle(order)
            For Each path In order
                _slideshowShuffleQueue.Enqueue(path)
            Next
        End Sub
    End Class

End Namespace
