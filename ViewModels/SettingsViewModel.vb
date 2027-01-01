Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.Collections.ObjectModel
Imports System.Threading.Tasks
Imports System.Globalization
Imports System.Linq
Imports System.Reflection
Imports System.IO
Imports System.Windows.Input
Imports Avalonia
Imports Avalonia.Media
Imports Avalonia.Styling
Imports Avalonia.Themes.Fluent
Imports ReactiveUI
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    Public Class SettingsViewModel
        Inherits ViewModelBase

        Private ReadOnly _mainVm As MainWindowViewModel
        Private ReadOnly _appSettings As AppSettings

        ''' <summary>Der Stand, den diese Ansicht kennt: beim Anlegen gelesen und mit jedem eigenen
        ''' Schreiben nachgezogen. Die Gruppen, die mehrere Felder auf einmal schreiben, gehen ueber
        ''' <see cref="UpdateChangedSettings"/> und schreiben damit nur, was sich gegenueber diesem
        ''' Stand geaendert hat. Frueher schrieb jede Aenderung die ganze Gruppe aus den Feldern
        ''' dieser Ansicht zurueck, und was inzwischen woanders umgestellt worden war (Leisten,
        ''' Breiten, Schalter der Galerie), fiel still auf den Stand beim Start zurueck.</summary>
        Private ReadOnly _knownSettings As AppSettings = AppSettingsService.Snapshot()

        Private _themeMode As String = "Dark"
        Private _windowButtonsSide As String = WindowButtonSideService.SideSystem
        Private _accentColor As String = "#F08A1A"
        Private _accentStrength As Integer = 75
        Private _thumbnailQuality As Integer = 82
        Private _thumbnailHighResolution As Boolean = False
        Private _thumbnailMemoryCacheCapacity As Integer = 1000
        Private _jpgSaveQuality As Integer = 90
        Private _preserveMetadataOnSave As Boolean = True
        Private _syncCatalogToXmp As Boolean = False
        Private _readPp3Sidecars As Boolean = False
        Private _showCaptureTimeInLocalZone As Boolean = True
        Private _createXmpSidecarIfMissing As Boolean = False
        Private _writeKeywordsToFileXmp As Boolean = False
        Private _writeKeywordsToFileIptc As Boolean = False
        Private _writeMarksToFile As Boolean = False
        Private _developRawThumbnails As Boolean = False
        Private _developRawInViewer As Boolean = False
        Private _developRawInViewerWithoutRecipe As Boolean = False
        Private _viewerTransitionTile As Boolean = False
        Private _compareRawFullResolution As Boolean = False
        Private _viewerRawFullResolution As Boolean = False
        Private _prefetchNeighborsInViewer As Boolean = True
        Private _warmEditorFromGallery As Boolean = True
        Private _developRawInBatch As Boolean = True
        Private _thumbnailCacheEnabled As Boolean = True
        Private _viewerOpenFitToWindow As Boolean = True
        Private _viewerKeepZoom As Boolean = True
        Private _viewerDoubleClickTarget As String = "Editor"
        Private _editorHomeTarget As String = "Back"
        Private _viewerFitBehavior As String = "Always"
        Private _editorFitBehavior As String = "Always"
        Private _editorFitMargin As Integer = 0
        Private _defaultSaveFormat As String = "JPG"
        Private _showHiddenFolders As Boolean = False
        Private _galleryShowCatalogOnlyFolders As Boolean = True
        Private _followLinkedFolders As Boolean = False
        Private _allowFileOperationsOutsideHome As Boolean = False
        Private _deleteSkipTrash As Boolean = False
        Private _deleteSkipConfirmation As Boolean = False
        Private _galleryShowFolders As Boolean = True
        Private _galleryShowFolderThumbnails As Boolean = False
        Private _galleryShowParentFolder As Boolean = True
        Private _tileMarks As Dictionary(Of String, String) = TileMarks.Read(New AppSettings())
        Private _galleryStacks As Boolean = False
        Private _galleryIncludeSubfolders As Boolean = False
        Private _galleryViewMode As String = "Grid"
        Private _galleryStartupFolderMode As String = "Pictures"
        Private _galleryTimelineMode As String = "All"
        Private _galleryStartupCustomFolder As String = ""
        Private _viewerShowFilmstrip As Boolean = True
        Private _viewerFilmstripPosition As String = "Bottom"
        Private _editorFilmstripPosition As String = "Bottom"
        Private _fullscreenFilmstripPosition As String = "Bottom"
        Private _filmstripItemBadgesVisible As Boolean = False
        Private _filmstripPickBadge As Boolean = True
        Private _filmstripEditedBadgeVisible As Boolean = False
        Private _filmstripKeepSelectionCentered As Boolean = False
        Private _galleryTileFrame As Boolean = True
        Private _galleryWallBadgesOnHover As Boolean = True
        Private _galleryTileCaptionLeft As String = TileCaptionSettings.DefaultLeft
        Private _galleryTileCaptionRight As String = TileCaptionSettings.DefaultRight
        Private _filmstripTileFrame As Boolean = True
        Private _filmstripTilesKeepAspect As Boolean = False
        Private _galleryTilesKeepAspect As Boolean = False
        Private _galleryTileGap As Integer = 10
        Private _filmstripTileGap As Integer = 10
        Private _editorSaveAsOpensTarget As Boolean = False
        Private _editorAutoSaveOnLeave As Boolean = False
        Private _saveEditsBesideOriginal As Boolean = False
        Private _galleryShowFooter As Boolean = True
        Private _viewerShowFooter As Boolean = True
        Private _editorShowFooter As Boolean = True
        Private _viewerSlideshowIntervalSeconds As Integer = 3
        Private _viewerSlideshowShuffle As Boolean = False
        Private _viewerAdvanceAfterRating As Boolean = False
        Private _editorShowFilmstrip As Boolean = True
        Private _editorGridSize As Integer = 50
        Private _editorShowRulers As Boolean = False
        Private _editorShowGrid As Boolean = False
        Private _editorInfoSidebarExpanded As Boolean = True
        ''' <summary>Wo das Analysebild steht. Siehe AppSettings.ScopeInInfoSidebar.</summary>
        Private _scopeInInfoSidebar As Boolean = True
        Private _scopeInAdjustmentPanels As Boolean = False
        Private _editorLayersPanelExpanded As Boolean = False
        Private _editorLayerThumbnails As Boolean = True
        Private _editorToolSidebarCollapsed As Boolean = True
        Private _editorToolSelectorAuto As Boolean = False
        Private _editorToolSelectorSide As String = AppSettingsService.ToolSelectorSideDefault
        Private _editorAdjustmentsPanelWidth As Double = EditorViewModel.AdjustmentsPanelDefaultWidth
        Private _editorSaveAsNamePattern As String = "{name}_fx"
        Private _editorDenoiseStrength As Double = EditorViewModel.DefaultDenoiseStrength
        Private _savedEditorDenoiseStrength As Double = EditorViewModel.DefaultDenoiseStrength
        ' ACHT WEITERE, die dasselbe brauchten: sie werden vom Zuruecksetzen gesetzt, waren aber
        ' weder gesichert noch zurueckgespielt - ein Abbrechen danach liess die Vorgabe stehen.
        Private _savedEditorLayerThumbnails As Boolean = True
        Private _savedPsdTextImport As String = "Ask"
        Private _savedHiddenAdjustmentGroups As String = ""
        Private _savedGpuAccelerationEnabled As Boolean = False
        Private _savedGpuImageProcessing As Boolean = False
        Private _savedGpuDragDisplay As Boolean = True
        Private _savedModelThreadCount As Integer = 0
        ' Heisst wie die EIGENSCHAFT und nicht wie das Feld dahinter, damit der Waechter ihn ohne
        ' Sonderregel findet; sein Inhalt ist der Schluessel der Karte, kein Listeneintrag.
        Private _savedSelectedGpuDevice As String = ""
        ''' Die Modellsperren der Grafikkarte beim Oeffnen: "Sperren aufheben" wirkt sofort, ein
        ''' Abbrechen traegt die aufgehobenen wieder ein (GpuModelBlockService.RestoreMissing).
        Private _savedGpuModelBlocks As IReadOnlyList(Of GpuModelBlockService.BlockEntry) =
            Array.Empty(Of GpuModelBlockService.BlockEntry)()
        Private _savedFaceRecognitionEnabled As Boolean = False
        Private _savedFaceMinimumSizePercent As Double = 0
        Private _savedPhotoMapEnabled As Boolean = False
        Private _editorAdjustmentsPanelOnLeft As Boolean = False
        Private _editorAdjustmentsScrollBarAlwaysVisible As Boolean = False
        Private _editorToolSwitcher As Boolean = True
        Private _coloredSliders As Boolean = True
        Private _editorCompactAdjustments As Boolean = False
        Private _editorCompactAutoCollapse As Boolean = True
        Private _editorCompactGroupOrder As String = ""
        Private _editorStartupTool As String = "Adjust"
        Private _psdTextImport As String = "Ask"
        Private _editorToolGroupOrder As String = "Adjust,Transform,Tools"
        Private _versteckteAnpassungsgruppen As String = ""
        Private _viewerInfoSidebarExpanded As Boolean = True
        Private _fullscreenInfoSidebarExpanded As Boolean = False
        Private _fullscreenFilmstripPinned As Boolean = False
        Private _fullscreenRatingBarVisible As Boolean = True
        Private _galleryInfoSidebarExpanded As Boolean = False
        Private _startupImageMode As String = "Viewer"
        Private _startupNoImageMode As String = "Gallery"
        Private _languageMode As String = "System"
        Private _dateFormatMode As String = "System"
        Private _fontSizeOffset As Integer = 0
        ''' <summary>Was beim Start tatsaechlich galt - der rohe Inhalt der Umgebungsvariable.
        ''' Damit laesst sich sagen, ob eine Aenderung einen Neustart braucht.</summary>
        Private _runningScaleFactors As String = ""
        Private ReadOnly _applicationScaleItems As New ObservableCollection(Of ScreenScaleItem)()
        Private _availableVersion As String = ""
        Private _updateCheckDone As Boolean = False
        Private _updateCheckRunning As Boolean = False
        Private _cleanupResultMessage As String = ""
        Private _thumbnailCacheResultMessage As String = ""
        Private _videoHardwareAcceleration As Boolean = False
        Private _faceRecognitionEnabled As Boolean = False
        Private _photoMapEnabled As Boolean = False
        Private _faceMinimumSizePercent As Double = 0
        Private _transparencyBackgroundMode As String = "Checkerboard"
        Private _transparencyBackgroundColor As String = "#FFFFFFFF"
        Private _enableDiagnosticLogging As Boolean = False
        Private _tabletMode As Boolean = False
        Private _penPressureSize As Boolean = True
        Private _trackpadMode As Boolean = False
        Private _viewerWheelAction As String = AppSettings.WheelActionNavigate
        Private _fullscreenWheelAction As String = AppSettings.WheelActionNavigate
        Private _viewerCropDrag As Boolean = False
        Private _isThumbnailCacheRefreshing As Boolean = False
        Private _isThumbnailCacheRefreshQueued As Boolean = False
        Private _immichEnabled As Boolean = False
        Private _immichServerUrl As String = ""
        Private _immichApiKey As String = ""
        ''' Der gespeicherte Schluessel samt seinem Server; _immichApiKey ist, was davon fuer die
        ''' jetzige Adresse gilt und im Feld steht.
        Private _immichCredential As ServerCredential = ServerCredential.Entered("", "")
        Private _immichStoreRatingInDescription As Boolean = False
        Private _immichStoreTagsInDescription As Boolean = False
        Private _immichUpdateExistingAssets As Boolean = False
        Private _immichAllowDelete As Boolean = False
        Private _immichDeletePermanently As Boolean = False
        Private _immichWritePeopleTags As Boolean = False
        Private _immichConnectionMessage As String = ""
        Private _immichCacheMessage As String = ""
        Private _immichIsTesting As Boolean = False
        Private _nextcloudEnabled As Boolean = False
        Private _nextcloudServerUrl As String = ""
        Private _nextcloudUserName As String = ""
        Private _nextcloudAppPassword As String = ""
        ''' Wie _immichCredential, fuer das App-Passwort.
        Private _nextcloudCredential As ServerCredential = ServerCredential.Entered("", "")
        Private _nextcloudAllowDelete As Boolean = False
        Private _nextcloudCacheMessage As String = ""
        Private _nextcloudConnectionMessage As String = ""
        Private _nextcloudIsTesting As Boolean = False
        Private _savedNextcloudEnabled As Boolean = False
        Private _savedNextcloudServerUrl As String = ""
        Private _savedNextcloudUserName As String = ""
        Private _savedNextcloudCredential As ServerCredential = _nextcloudCredential
        Private _savedNextcloudAllowDelete As Boolean = False
        Private _nextcloudUploadFolder As String = "/Photos"
        Private _nextcloudReplaceOriginal As Boolean = False
        Private _savedNextcloudUploadFolder As String = "/Photos"
        Private _savedNextcloudReplaceOriginal As Boolean = False
        Private _nextcloudDeletePermanently As Boolean = False
        Private _savedNextcloudDeletePermanently As Boolean = False
        Private _savedImmichEnabled As Boolean = False
        Private _savedImmichServerUrl As String = ""
        Private _savedImmichCredential As ServerCredential = _immichCredential
        Private _savedImmichStoreRatingInDescription As Boolean = False
        Private _savedImmichStoreTagsInDescription As Boolean = False
        Private _savedImmichUpdateExistingAssets As Boolean = False
        Private _savedImmichAllowDelete As Boolean = False
        Private _savedImmichDeletePermanently As Boolean = False
        Private _savedImmichWritePeopleTags As Boolean = False

        Private _savedThemeMode As String = "Dark"
        Private _savedWindowButtonsSide As String = WindowButtonSideService.SideSystem
        Private _savedAccentColor As String = "#F08A1A"
        Private _savedAccentStrength As Integer = 75
        Private _savedUseCameraColorTable As Boolean = True
        Private _savedViewerOpenFitToWindow As Boolean = True
        Private _savedViewerKeepZoom As Boolean = True
        Private _savedViewerDoubleClickTarget As String = "Editor"
        Private _savedEditorHomeTarget As String = "Back"
        Private _savedViewerFitBehavior As String = "Always"
        Private _savedEditorFitBehavior As String = "Always"
        Private _savedEditorFitMargin As Integer = 0
        Private _savedEditorStartupTool As String = "Adjust"
        Private _savedEditorToolSidebarCollapsed As Boolean = True
        Private _savedEditorToolSelectorAuto As Boolean = False
        Private _savedEditorToolSelectorSide As String = AppSettingsService.ToolSelectorSideDefault
        Private _savedEditorAdjustmentsPanelOnLeft As Boolean = False
        Private _savedEditorAdjustmentsScrollBarAlwaysVisible As Boolean = False
        Private _savedEditorToolSwitcher As Boolean = True
        Private _savedColoredSliders As Boolean = True
        Private _savedPickerReadout As String = AppSettingsService.PickerReadoutDefault
        Private _savedEditorCompactAdjustments As Boolean = False
        Private _savedEditorCompactAutoCollapse As Boolean = True
        Private _savedEditorCompactGroupOrder As String = ""
        Private _savedEditorToolGroupOrder As String = "Adjust,Transform,Tools"
        Private _savedDefaultSaveFormat As String = "JPG"
        Private _savedEditorSaveAsNamePattern As String = "{name}_fx"
        Private _savedThumbnailQuality As Integer = 82
        Private _savedThumbnailHighResolution As Boolean = False
        Private _savedThumbnailMemoryCacheCapacity As Integer = 1000
        Private _savedJpgSaveQuality As Integer = 90
        Private _savedPreserveMetadataOnSave As Boolean = True
        Private _savedSyncCatalogToXmp As Boolean = False
        Private _savedReadPp3Sidecars As Boolean = False
        Private _savedShowCaptureTimeInLocalZone As Boolean = True
        Private _savedCreateXmpSidecarIfMissing As Boolean = False
        Private _savedWriteKeywordsToFileXmp As Boolean = False
        Private _savedWriteKeywordsToFileIptc As Boolean = False
        Private _savedWriteMarksToFile As Boolean = False
        Private _savedDevelopRawThumbnails As Boolean = False
        Private _savedDevelopRawInViewer As Boolean = False
        Private _savedDevelopRawInViewerWithoutRecipe As Boolean = False
        Private _savedViewerTransitionTile As Boolean = False
        Private _savedCompareRawFullResolution As Boolean = False
        Private _savedViewerRawFullResolution As Boolean = False
        Private _savedPrefetchNeighborsInViewer As Boolean = True
        Private _savedWarmEditorFromGallery As Boolean = True
        Private _savedThumbnailCacheEnabled As Boolean = True
        Private _savedShowHiddenFolders As Boolean = False
        Private _savedGalleryShowCatalogOnlyFolders As Boolean = True
        Private _savedFollowLinkedFolders As Boolean = False
        Private _savedAllowFileOperationsOutsideHome As Boolean = False
        Private _savedDeleteSkipTrash As Boolean = False
        Private _savedDeleteSkipConfirmation As Boolean = False
        Private _savedGalleryShowFolders As Boolean = True
        Private _savedGalleryShowFolderThumbnails As Boolean = False
        Private _savedGalleryShowParentFolder As Boolean = True
        Private _savedTileMarks As Dictionary(Of String, String) = TileMarks.Read(New AppSettings())
        Private _savedGalleryStacks As Boolean = False
        Private _savedGalleryIncludeSubfolders As Boolean = False
        Private _savedGallerySubfolderSortScope As String = FolderSortScope.None
        Private _savedGalleryViewMode As String = "Grid"
        Private _savedGalleryStartupFolderMode As String = "Pictures"
        Private _savedGalleryTimelineMode As String = "All"
        Private _savedGalleryStartupCustomFolder As String = ""
        Private _catalogIndexOnStartup As Boolean = False
        Private _aiTaggingEnabled As Boolean = False
        Private _aiTaggingMaximumTags As Integer = 15
        Private _aiTaggingMinimumConfidence As Integer = 70
        Private _writeAiTagsToXmp As Boolean = False
        Private _writeAiTagsToFileXmp As Boolean = False
        Private _writeAiTagsToFileIptc As Boolean = False
        Private _aiTagsXmpLanguage As String = ""
        Private _aiTagsXmpSyncMessage As String = ""
        Private _aiTagsXmpSyncRunning As Boolean = False
        Private _savedViewerShowFilmstrip As Boolean = True
        Private _savedViewerFilmstripPosition As String = "Bottom"
        Private _savedEditorFilmstripPosition As String = "Bottom"
        Private _savedFullscreenFilmstripPosition As String = "Bottom"
        Private _savedFilmstripItemBadgesVisible As Boolean = False
        Private _savedFilmstripPickBadge As Boolean = True
        Private _savedFilmstripEditedBadgeVisible As Boolean = False
        Private _savedFilmstripKeepSelectionCentered As Boolean = False
        Private _savedGalleryTileFrame As Boolean = True
        Private _savedGalleryWallBadgesOnHover As Boolean = True
        Private _savedWindowTitleFacts As New List(Of InfoPanelRow)()
        Private _savedInfoPanelRows As New List(Of InfoPanelRow)()
        Private _savedScopeInInfoSidebar As Boolean = True
        Private _savedScopeInAdjustmentPanels As Boolean = True
        Private _savedGalleryTileCaptionLeft As String = TileCaptionSettings.DefaultLeft
        Private _savedGalleryTileCaptionRight As String = TileCaptionSettings.DefaultRight
        Private _savedFilmstripTileFrame As Boolean = True
        Private _savedFilmstripTilesKeepAspect As Boolean = False
        Private _savedGalleryTilesKeepAspect As Boolean = False
        Private _savedGalleryTileGap As Integer = 10
        Private _savedFilmstripTileGap As Integer = 10
        Private _savedEditorSaveAsOpensTarget As Boolean = False
        Private _savedEditorAutoSaveOnLeave As Boolean = False
        Private _savedSaveEditsBesideOriginal As Boolean = False
        Private _savedGalleryShowFooter As Boolean = True
        Private _savedViewerShowFooter As Boolean = True
        Private _savedEditorShowFooter As Boolean = True
        Private _savedViewerSlideshowIntervalSeconds As Integer = 3
        Private _savedViewerSlideshowShuffle As Boolean = False
        Private _savedViewerAdvanceAfterRating As Boolean = False
        Private _savedEditorShowFilmstrip As Boolean = True
        Private _savedEditorGridSize As Integer = 50
        Private _savedEditorShowRulers As Boolean = False
        Private _savedEditorShowGrid As Boolean = False
        Private _savedEditorInfoSidebarExpanded As Boolean = True
        Private _savedEditorLayersPanelExpanded As Boolean = False
        Private _savedViewerInfoSidebarExpanded As Boolean = True
        Private _savedFullscreenInfoSidebarExpanded As Boolean = False
        Private _savedFullscreenFilmstripPinned As Boolean = False
        Private _savedFullscreenRatingBarVisible As Boolean = True
        Private _savedGalleryInfoSidebarExpanded As Boolean = False
        Private _savedStartupImageMode As String = "Viewer"
        Private _savedGalleryOpenTarget As String = "Viewer"
        Private _galleryOpenTarget As String = "Viewer"
        Private _savedStartupNoImageMode As String = "Gallery"
        Private _savedLanguageMode As String = "System"
        Private _savedDateFormatMode As String = "System"
        Private _savedFontSizeOffset As Integer = 0
        ''' <summary>Die Faktoren beim Oeffnen des Dialogs - fuer Abbrechen.</summary>
        Private _savedScaleFactors As New List(Of ScreenScaleSetting)()
        Private _savedVideoHardwareAcceleration As Boolean = False
        ' Ohne Merker fuer das Abbrechen: diese Schalter werden beim Umlegen sofort geschrieben und
        ' vom Abbrechen bewusst nicht mehr zurueckgedreht (siehe RestoreSnapshot).
        Private _gpuAccelerationEnabled As Boolean = False
        Private _keepModelDenoiseFiles As Boolean = False
        Private _gpuAccelerationDevice As String = ""
        Private _gpuAccelerationBusy As Boolean = False
        Private _gpuImageProcessing As Boolean = False
        Private _gpuDragDisplay As Boolean = True
        ''' Wie gemerkt: 0 heisst Vorgabe (die Haelfte der Kerne).
        Private _modelThreadCount As Integer = 0
        Private _gpuImageCheckBusy As Boolean = False
        Private _savedTransparencyBackgroundMode As String = "Checkerboard"
        Private _savedTransparencyBackgroundColor As String = "#FFFFFFFF"

        Public Property ThemeMode As String
            Get
                Return _themeMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeThemeMode(value)
                If _themeMode = value Then Return
                Me.RaiseAndSetIfChanged(_themeMode, value)
                RaiseThemeModeProperties()
                ApplyTheme(_themeMode, _accentColor, _accentStrength)
                _mainVm?.RefreshThemeBindings()
                SaveAppearanceSettings()
            End Set
        End Property

        ''' <summary>Auf welcher Seite die Fensterknoepfe sitzen: rechts, links oder wie der
        ''' Arbeitsplatz es vorgibt. Wirkt sofort - das Fenster setzt sie um, sobald der Wert
        ''' gemeldet ist.</summary>
        Public Property WindowButtonsSide As String
            Get
                Return _windowButtonsSide
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeWindowButtonsSide(value)
                If _windowButtonsSide = value Then Return
                Me.RaiseAndSetIfChanged(_windowButtonsSide, value)
                RaiseWindowButtonsSideProperties()
                ' Erst schreiben, dann melden: das Fenster liest die Einstellung, nicht dieses
                ' ViewModel - in der anderen Reihenfolge setzte es die alte Seite noch einmal.
                SaveWindowButtonsSettings()
                _mainVm?.RefreshWindowButtonsSide()
            End Set
        End Property

        ''' <summary>Die Wahl hat nur dort einen Sinn, wo FerrumPix die Titelleiste selbst zeichnet.
        ''' Auf macOS haengen die drei Knoepfe am nativen Rahmen und sitzen immer links.</summary>
        Public ReadOnly Property IsWindowButtonsSideSelectable As Boolean
            Get
                Return Not OperatingSystem.IsMacOS()
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsSystem As Boolean
            Get
                Return _windowButtonsSide = WindowButtonSideService.SideSystem
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsLeft As Boolean
            Get
                Return _windowButtonsSide = WindowButtonSideService.SideLeft
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsRight As Boolean
            Get
                Return _windowButtonsSide = WindowButtonSideService.SideRight
            End Get
        End Property

        Public Property AccentColor As String
            Get
                Return _accentColor
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeAccentColor(value)
                If _accentColor = value Then Return
                Me.RaiseAndSetIfChanged(_accentColor, value)
                RaiseAccentProperties()
                ApplyTheme(_themeMode, _accentColor, _accentStrength)
                SaveAppearanceSettings()
            End Set
        End Property

        ' Kommt aus -p:InformationalVersion, das FerrumBuild/FerrumPix/package.sh aus der Datei VERSION speist.
        Public ReadOnly Property DisplayVersion As String
            Get
                Dim asm = Assembly.GetExecutingAssembly()
                Dim informational = asm.GetCustomAttribute(Of AssemblyInformationalVersionAttribute)()?.InformationalVersion
                If String.IsNullOrWhiteSpace(informational) Then
                    Return If(asm.GetName().Version?.ToString(3), "?")
                End If
                ' Ohne gesetzte InformationalVersion hängt der Compiler "+<commit-sha>" an.
                Dim plus = informational.IndexOf("+"c)
                Return If(plus >= 0, informational.Substring(0, plus), informational)
            End Get
        End Property

        ''' <summary>Die veröffentlichte Nummer, wenn sie sich von der laufenden unterscheidet -
        ''' sonst leer.</summary>
        Public ReadOnly Property AvailableVersion As String
            Get
                Return _availableVersion
            End Get
        End Property

        ''' <summary>Steuert den Hinweis neben der Versionsangabe und in der Fensterleiste.
        ''' Auch eine neue Paketfassung derselben Fassung (0.9.67-4 auf 0.9.67-5) zählt hier.</summary>
        Public ReadOnly Property IsUpdateAvailable As Boolean
            Get
                Return _availableVersion.Length > 0
            End Get
        End Property

        ''' <summary>Fragt beim Start der Anwendung einmal nach, welche Fassung veröffentlicht ist
        ''' (Aufruf in App.OnFrameworkInitializationCompleted). Weicht sie von der laufenden ab,
        ''' erscheint der Hinweis neben dem Logo in der Fensterleiste und neben der Versionsangabe
        ''' der Einstellungen; beide lesen dasselbe Ergebnis.
        '''
        ''' Genau EIN Versuch je Sitzung, auch wenn er scheitert: das Öffnen der Einstellungen fragt
        ''' nicht noch einmal nach. Gescheitert wird still - es gibt nichts anzuzeigen und nichts zu
        ''' melden.</summary>
        Public Async Sub BeginUpdateCheck()
            If _updateCheckDone OrElse _updateCheckRunning Then Return
            _updateCheckRunning = True
            _updateCheckDone = True
            Try
                If Not UpdateCheckService.IsEnabled Then Return
                UpdateCheckStarts += 1
                Dim fetch = If(UpdateFetchForTests, Function() UpdateCheckService.FetchLatestVersionAsync())
                Dim published = Await fetch()
                ' Leer heißt: keine brauchbare Antwort. Dann bleibt der Hinweis aus.
                If published.Length = 0 Then Return
                Dim other = If(UpdateCheckService.IsDifferent(published, DisplayVersion), published, "")
                If String.Equals(other, _availableVersion, StringComparison.Ordinal) Then Return
                _availableVersion = other
                Me.RaisePropertyChanged(NameOf(AvailableVersion))
                Me.RaisePropertyChanged(NameOf(IsUpdateAvailable))
            Catch ex As Exception
                ' Ein Async Sub reicht Ausnahmen an niemanden weiter - unbehandelt beendet das die App.
                DiagnosticLogService.LogException("SettingsViewModel.BeginUpdateCheck", ex)
            Finally
                _updateCheckRunning = False
            End Try
        End Sub

        ''' <summary>Wie oft in dieser Sitzung wirklich nachgefragt wurde (nur mit
        ''' UpdateCheckService.IsEnabled). Fuer den Pruefstand.</summary>
        Friend Property UpdateCheckStarts As Integer

        ''' <summary>Statt der Abfrage im Netz, fuer den Pruefstand; Nothing heisst die echte.</summary>
        Friend Shared Property UpdateFetchForTests As Func(Of Task(Of String))

        ''' <summary>Fragt nach dem ENTSPERREN im Browser noch einmal nach (MainWindowViewModel,
        ''' SyncLockScreen). Eine Anwendung im Browser laeuft oft wochenlang auf einem Server; die
        ''' eine Abfrage beim Start ist dann laengst veraltet, und wer sich anmeldet, sieht den
        ''' Hinweis in der Fensterleiste. Dieselben Regeln wie beim Start: ohne
        ''' UpdateCheckService.IsEnabled (Flatpak, Store) keine Abfrage, eine laufende wird nicht
        ''' verdoppelt, ein Fehlschlag bleibt still.</summary>
        Friend Sub RepeatUpdateCheck()
            If _updateCheckRunning OrElse Not UpdateCheckService.IsEnabled Then Return
            _updateCheckDone = False
            BeginUpdateCheck()
        End Sub

        Public ReadOnly Property IsDarkThemeMode As Boolean
            Get
                Return _themeMode = "Dark"
            End Get
        End Property

        Public ReadOnly Property IsLightThemeMode As Boolean
            Get
                Return _themeMode = "Light"
            End Get
        End Property

        Public ReadOnly Property IsGrayDarkThemeMode As Boolean
            Get
                Return _themeMode = "GrayDark"
            End Get
        End Property

        Public ReadOnly Property IsGrayLightThemeMode As Boolean
            Get
                Return _themeMode = "GrayLight"
            End Get
        End Property

        ''' <summary>Das dunkle Blaugrau: dunkel wie Grau Dunkel, die Flaechen mit einem kuehlen
        ''' Blauanteil.</summary>
        Public ReadOnly Property IsBlueGrayThemeMode As Boolean
            Get
                Return _themeMode = "BlueGray"
            End Get
        End Property

        Public ReadOnly Property IsLightOrGrayLightThemeMode As Boolean
            Get
                Return _themeMode = "Light"
            End Get
        End Property

        Public ReadOnly Property IsDarkOrGrayDarkThemeMode As Boolean
            Get
                Return Not IsLightOrGrayLightThemeMode
            End Get
        End Property

        ''' <summary>Wie kräftig die Akzentfarbe wirkt, in fünf Stufen von 100 bis 0.
        '''
        ''' Sie steht NEBEN der Farbwahl und ersetzt sie nicht: welche Farbe hervorhebt, ist eine
        ''' andere Frage als wie laut sie das tut. Bei 0 bleibt die Hervorhebung als Helligkeit
        ''' bestehen, nur die Farbigkeit ist weg - siehe WithAccentStrength.</summary>
        Public Property AccentStrength As Integer
            Get
                Return _accentStrength
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeAccentStrength(value)
                If _accentStrength = value Then Return
                Me.RaiseAndSetIfChanged(_accentStrength, value)
                RaiseAccentStrengthProperties()
                ApplyTheme(_themeMode, _accentColor, _accentStrength)
                SaveAppearanceSettings()
            End Set
        End Property

        Public ReadOnly Property IsAccentStrength100 As Boolean
            Get
                Return _accentStrength = 100
            End Get
        End Property

        Public ReadOnly Property IsAccentStrength75 As Boolean
            Get
                Return _accentStrength = 75
            End Get
        End Property

        Public ReadOnly Property IsAccentStrength50 As Boolean
            Get
                Return _accentStrength = 50
            End Get
        End Property

        Public ReadOnly Property IsAccentStrength25 As Boolean
            Get
                Return _accentStrength = 25
            End Get
        End Property

        Public ReadOnly Property IsAccentStrength0 As Boolean
            Get
                Return _accentStrength = 0
            End Get
        End Property

        Private Sub RaiseAccentStrengthProperties()
            For Each name In {NameOf(IsAccentStrength100), NameOf(IsAccentStrength75),
                              NameOf(IsAccentStrength50), NameOf(IsAccentStrength25),
                              NameOf(IsAccentStrength0)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        Public ReadOnly Property IsOrangeAccent As Boolean
            Get
                Return _accentColor = "#F08A1A"
            End Get
        End Property

        Public ReadOnly Property IsRedAccent As Boolean
            Get
                Return _accentColor = "#E74C3C"
            End Get
        End Property

        Public ReadOnly Property IsPinkAccent As Boolean
            Get
                Return _accentColor = "#F03B88"
            End Get
        End Property

        Public ReadOnly Property IsPurpleAccent As Boolean
            Get
                Return _accentColor = "#8B5CF6"
            End Get
        End Property

        Public ReadOnly Property IsBlueAccent As Boolean
            Get
                Return _accentColor = "#3B82F6"
            End Get
        End Property

        Public ReadOnly Property IsCyanAccent As Boolean
            Get
                Return _accentColor = "#0891B2"
            End Get
        End Property

        Public ReadOnly Property IsTealAccent As Boolean
            Get
                Return _accentColor = "#0F766E"
            End Get
        End Property

        Public ReadOnly Property IsGreenAccent As Boolean
            Get
                Return _accentColor = "#22C55E"
            End Get
        End Property

        Public ReadOnly Property IsYellowAccent As Boolean
            Get
                Return _accentColor = "#FACC15"
            End Get
        End Property

        Public Property ThumbnailQuality As Integer
            Get
                Return _thumbnailQuality
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeThumbnailQuality(value)
                If _thumbnailQuality = value Then Return
                Me.RaiseAndSetIfChanged(_thumbnailQuality, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Vorschaubilder doppelt so breit zwischenspeichern (Standard AUS).</summary>
        Public Property ThumbnailHighResolution As Boolean
            Get
                Return _thumbnailHighResolution
            End Get
            Set(value As Boolean)
                If _thumbnailHighResolution = value Then Return
                Me.RaiseAndSetIfChanged(_thumbnailHighResolution, value)
                Me.RaisePropertyChanged(NameOf(ThumbnailMemoryCacheMaximum))
                ' Ein Vorschau-Speicher über der neuen Obergrenze wird gleich mit herabgesetzt (und
                ' gespeichert), sonst hielte er bis zum nächsten Start viermal so große Bilder.
                Dim capacity = AppSettingsService.NormalizeGalleryThumbnailMemoryCacheCapacity(_thumbnailMemoryCacheCapacity, value)
                If capacity <> _thumbnailMemoryCacheCapacity Then
                    Me.RaiseAndSetIfChanged(_thumbnailMemoryCacheCapacity, capacity, NameOf(ThumbnailMemoryCacheCapacity))
                    ImageItem.MaxResidentThumbnails = capacity
                End If
                SavePerformanceSettings()
                ThumbnailCacheService.InvalidateSettingsCache()
                ImageItem.ReloadAllResidentThumbnails()
            End Set
        End Property

        Public Property ThumbnailCacheEnabled As Boolean
            Get
                Return _thumbnailCacheEnabled
            End Get
            Set(value As Boolean)
                If _thumbnailCacheEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_thumbnailCacheEnabled, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Stichwoerter, Bewertung und Farbetikett aus der .pp3, .arp oder .rrdata neben dem
        ''' Bild lesen (Standard AUS, siehe Pp3SidecarService und RrdataSidecarService).</summary>
        Public Property ReadPp3Sidecars As Boolean
            Get
                Return _readPp3Sidecars
            End Get
            Set(value As Boolean)
                If _readPp3Sidecars = value Then Return
                Me.RaiseAndSetIfChanged(_readPp3Sidecars, value)
                SavePerformanceSettings()
                RefreshForeignCatalogStatus()
            End Set
        End Property

        ''' <summary>Die Aufnahmezeit eines Bildes mit bekannter Zeitzone in der Zone dieses Rechners
        ''' anzeigen (Standard AN, siehe ExifService.ToDisplayTime). Wirkt beim naechsten Anzeigen
        ''' eines Bildes; Sortierung und Katalog bleiben bei der Uhrzeit vor Ort.</summary>
        Public Property ShowCaptureTimeInLocalZone As Boolean
            Get
                Return _showCaptureTimeInLocalZone
            End Get
            Set(value As Boolean)
                If _showCaptureTimeInLocalZone = value Then Return
                Me.RaiseAndSetIfChanged(_showCaptureTimeInLocalZone, value)
                SavePerformanceSettings()
                ' Die Zeiten unter den Kacheln sofort neu, nicht erst beim naechsten Ordnerwechsel.
                TileCaptionSettings.NotifyValuesChanged()
            End Set
        End Property

        ''' <summary>Der Katalog des Referenzprogramms, der mit dem Schalter darueber mitgelesen wird
        ''' (ForeignCatalogService). Gespeichert wird sofort, wie beim Pfad von gmic_qt.</summary>
        Public Property ForeignCatalogPath As String
            Get
                Return ForeignCatalogService.ConfiguredPath
            End Get
            Set(value As String)
                Dim cleaned = If(value, "").Trim()
                If cleaned = ForeignCatalogPath Then Return
                AppSettingsService.Update(Sub(s) s.ForeignCatalogPath = cleaned)
                Me.RaisePropertyChanged(NameOf(ForeignCatalogPath))
                Me.RaisePropertyChanged(NameOf(HasForeignCatalog))
                RefreshForeignCatalogStatus()
            End Set
        End Property

        Public ReadOnly Property HasForeignCatalog As Boolean
            Get
                Return ForeignCatalogPath.Length > 0
            End Get
        End Property

        Public ReadOnly Property ClearForeignCatalogCommand As ICommand = ReactiveCommand.Create(
            Sub() ForeignCatalogPath = "")

        Private _foreignCatalogStatus As String = ""
        Private _foreignCatalogStatusRequested As Boolean

        ''' <summary>Was mit dem Katalog los ist. Beim ersten Lesen wird er im Hintergrund
        ''' eingelesen, das kann bei grossen Katalogen einige Sekunden dauern; bis dahin steht hier
        ''' nichts.</summary>
        Public ReadOnly Property ForeignCatalogStatus As String
            Get
                If Not _foreignCatalogStatusRequested Then RefreshForeignCatalogStatus()
                Return _foreignCatalogStatus
            End Get
        End Property

        Private Sub RefreshForeignCatalogStatus()
            _foreignCatalogStatusRequested = True
            Dim path = ForeignCatalogPath
            If path.Length = 0 Then
                SetForeignCatalogStatus("")
                Return
            End If
            If Not _readPp3Sidecars Then
                SetForeignCatalogStatus(LocalizationService.T("Wird erst mit dem Schalter darüber gelesen."))
                Return
            End If
            SetForeignCatalogStatus(LocalizationService.T("Katalog wird gelesen…"))
            Task.Run(Sub()
                         Dim count = 0
                         Dim problem = ""
                         Dim state = ForeignCatalogService.Describe(count, problem)
                         Dim text As String
                         Select Case state
                             Case ForeignCatalogService.CatalogState.Read
                                 text = String.Format(LocalizationService.T("{0} Fotos im Katalog."), count.ToString("N0", Globalization.CultureInfo.CurrentCulture))
                             Case ForeignCatalogService.CatalogState.Locked
                                 text = If(count > 0,
                                           String.Format(LocalizationService.T("Lightroom hat den Katalog gerade geöffnet. Bis es beendet ist, gilt der zuletzt gelesene Stand mit {0} Fotos."), count.ToString("N0", Globalization.CultureInfo.CurrentCulture)),
                                           LocalizationService.T("Lightroom hat den Katalog gerade geöffnet. Gelesen wird, sobald es beendet ist."))
                             Case ForeignCatalogService.CatalogState.Missing
                                 text = LocalizationService.T("Die Datei gibt es nicht.")
                             Case ForeignCatalogService.CatalogState.NotACatalog
                                 text = LocalizationService.T("Das ist kein Lightroom-Katalog.")
                             Case ForeignCatalogService.CatalogState.Unreadable
                                 text = String.Format(LocalizationService.T("Der Katalog lässt sich nicht lesen: {0}"), problem)
                             Case Else
                                 text = ""
                         End Select
                         Avalonia.Threading.Dispatcher.UIThread.Post(Sub()
                                                                         ' Nur, wenn inzwischen kein anderer Katalog gewaehlt ist.
                                                                         If String.Equals(ForeignCatalogPath, path, StringComparison.Ordinal) Then SetForeignCatalogStatus(text)
                                                                     End Sub)
                     End Sub)
        End Sub

        Private Sub SetForeignCatalogStatus(text As String)
            If String.Equals(_foreignCatalogStatus, text, StringComparison.Ordinal) Then Return
            _foreignCatalogStatus = text
            Me.RaisePropertyChanged(NameOf(ForeignCatalogStatus))
        End Sub

        ''' <summary>Rating/Farb-Label/Stichworte zusätzlich in ein XMP-Sidecar schreiben (Standard AUS).</summary>
        Public Property SyncCatalogToXmp As Boolean
            Get
                Return _syncCatalogToXmp
            End Get
            Set(value As Boolean)
                If _syncCatalogToXmp = value Then Return
                Me.RaiseAndSetIfChanged(_syncCatalogToXmp, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Beim XMP-Katalog-Sync auch fehlende .xmp neu anlegen (Standard AUS).</summary>
        Public Property CreateXmpSidecarIfMissing As Boolean
            Get
                Return _createXmpSidecarIfMissing
            End Get
            Set(value As Boolean)
                If _createXmpSidecarIfMissing = value Then Return
                Me.RaiseAndSetIfChanged(_createXmpSidecarIfMissing, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Manuelle Stichwoerter auch als XMP IN die Bilddatei (JPEG, PNG, WebP), siehe
        ''' KeywordFileWriter. Standard AUS.</summary>
        Public Property WriteKeywordsToFileXmp As Boolean
            Get
                Return _writeKeywordsToFileXmp
            End Get
            Set(value As Boolean)
                If _writeKeywordsToFileXmp = value Then Return
                Me.RaiseAndSetIfChanged(_writeKeywordsToFileXmp, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Manuelle Stichwoerter auch als IPTC IN die Bilddatei (nur JPEG). Standard AUS.</summary>
        Public Property WriteKeywordsToFileIptc As Boolean
            Get
                Return _writeKeywordsToFileIptc
            End Get
            Set(value As Boolean)
                If _writeKeywordsToFileIptc = value Then Return
                Me.RaiseAndSetIfChanged(_writeKeywordsToFileIptc, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Bewertung, Farbetikett und Markierung bei jeder Aenderung auch IN die Bilddatei
        ''' (JPEG, PNG, WebP), siehe CatalogMarkFileWriter. Standard AUS.</summary>
        Public Property WriteMarksToFile As Boolean
            Get
                Return _writeMarksToFile
            End Get
            Set(value As Boolean)
                If _writeMarksToFile = value Then Return
                Me.RaiseAndSetIfChanged(_writeMarksToFile, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Entwickelte RAW-Vorschau für Galerie-Thumbnails (Standard AUS, nur bei .fpxmp).</summary>
        Public Property DevelopRawThumbnails As Boolean
            Get
                Return _developRawThumbnails
            End Get
            Set(value As Boolean)
                If _developRawThumbnails = value Then Return
                Me.RaiseAndSetIfChanged(_developRawThumbnails, value)
                SavePerformanceSettings()
                ThumbnailCacheService.InvalidateSettingsCache()
            End Set
        End Property

        ''' <summary>Entwickelte RAW-Vorschau im Viewer (Standard AUS, nur bei .fpxmp).</summary>
        Public Property DevelopRawInViewer As Boolean
            Get
                Return _developRawInViewer
            End Get
            Set(value As Boolean)
                If _developRawInViewer = value Then Return
                Me.RaiseAndSetIfChanged(_developRawInViewer, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Auch RAWs OHNE .fpxmp-Rezept in Viewer und Vollbild entwickeln (Standard AUS).
        ''' Wirkt unabhaengig vom Schalter darueber und kostet je Bild einen vollen Decode.</summary>
        Public Property DevelopRawInViewerWithoutRecipe As Boolean
            Get
                Return _developRawInViewerWithoutRecipe
            End Get
            Set(value As Boolean)
                If _developRawInViewerWithoutRecipe = value Then Return
                Me.RaiseAndSetIfChanged(_developRawInViewerWithoutRecipe, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Solange der Betrachter entwickelt, die Galerie-Kachel als Uebergangsbild
        ''' zeigen (Standard AUS). Wirkt beim naechsten Bild.</summary>
        Public Property ViewerTransitionTile As Boolean
            Get
                Return _viewerTransitionTile
            End Get
            Set(value As Boolean)
                If _viewerTransitionTile = value Then Return
                Me.RaiseAndSetIfChanged(_viewerTransitionTile, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>RAWs im Bildvergleich in voller Sensoraufloesung entwickeln (Standard AUS, dann
        ''' half_size). Wirkt beim naechsten Laden einer Vergleichsflaeche; ein schon gezeigtes Bild
        ''' bleibt stehen.</summary>
        Public Property CompareRawFullResolution As Boolean
            Get
                Return _compareRawFullResolution
            End Get
            Set(value As Boolean)
                If _compareRawFullResolution = value Then Return
                Me.RaiseAndSetIfChanged(_compareRawFullResolution, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>RAWs in Betrachter und Vollbild in voller Sensoraufloesung entwickeln (Standard
        ''' AUS, dann half_size). Wirkt nur, wo der Betrachter entwickelt, und beim naechsten
        ''' Bild.</summary>
        Public Property ViewerRawFullResolution As Boolean
            Get
                Return _viewerRawFullResolution
            End Get
            Set(value As Boolean)
                If _viewerRawFullResolution = value Then Return
                Me.RaiseAndSetIfChanged(_viewerRawFullResolution, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Die Nachbarbilder im Betrachter im Leerlauf vorentwickeln (Standard AN). Wirkt nur,
        ''' wo der Betrachter entwickelt, und ab dem naechsten Bild.</summary>
        Public Property PrefetchNeighborsInViewer As Boolean
            Get
                Return _prefetchNeighborsInViewer
            End Get
            Set(value As Boolean)
                If _prefetchNeighborsInViewer = value Then Return
                Me.RaiseAndSetIfChanged(_prefetchNeighborsInViewer, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Eine RAW, die in der Galerie allein markiert stehen bleibt, fuer den Editor
        ''' vorwaermen (Standard AN). Wirkt ab der naechsten Auswahl.</summary>
        Public Property WarmEditorFromGallery As Boolean
            Get
                Return _warmEditorFromGallery
            End Get
            Set(value As Boolean)
                If _warmEditorFromGallery = value Then Return
                Me.RaiseAndSetIfChanged(_warmEditorFromGallery, value)
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>RAWs OHNE .fpxmp-Rezept auch in den Stapelfunktionen voll entwickeln. Mit
        ''' Rezept wird immer entwickelt - dort waere die eingebettete Vorschau das falsche Bild.
        ''' Der Schalter wirkt beim naechsten Stapellauf; laufende Ablaeufe lesen ihn nicht neu.</summary>
        Public Property DevelopRawInBatch As Boolean
            Get
                Return _developRawInBatch
            End Get
            Set(value As Boolean)
                If _developRawInBatch = value Then Return
                Me.RaiseAndSetIfChanged(_developRawInBatch, value)
                AppSettingsService.Update(Sub(s) s.DevelopRawInBatch = value)
            End Set
        End Property

        ''' <summary>Kamera-Referenzwerte fuer die RAW-Grundhelligkeit benutzen. Wirkt beim naechsten
        ''' Oeffnen bzw. Neuaufbau einer Vorschau - der Decode-Zwischenspeicher traegt den Wert im
        ''' Schluessel und faellt beim Umschalten von selbst weg.</summary>
        Public Property UseCameraBaselineTable As Boolean
            Get
                Return _useCameraBaselineTable
            End Get
            Set(value As Boolean)
                If _useCameraBaselineTable = value Then Return
                Me.RaiseAndSetIfChanged(_useCameraBaselineTable, value)
                AppSettingsService.Update(Sub(s) s.UseCameraBaselineTable = value)
            End Set
        End Property
        Private _useCameraBaselineTable As Boolean

        ''' <summary>Kamerakalibrierung aus der Kameratabelle als Startwert unbearbeiteter RAWs.
        ''' Wirkt beim naechsten Oeffnen; ein Bild mit Rezept behaelt seine Regler.</summary>
        Public Property UseCameraColorTable As Boolean
            Get
                Return _useCameraColorTable
            End Get
            Set(value As Boolean)
                If _useCameraColorTable = value Then Return
                Me.RaiseAndSetIfChanged(_useCameraColorTable, value)
                AppSettingsService.Update(Sub(s) s.UseCameraColorTable = value)
            End Set
        End Property
        Private _useCameraColorTable As Boolean

        ''' <summary>Objektivkorrektur als VORGABE. Wirkt wie die Kamera-Referenzwerte beim
        ''' naechsten Oeffnen; pro Bild ist sie im Werkzeug uebersteuerbar.</summary>
        Public Property LensCorrectionEnabled As Boolean
            Get
                Return _lensCorrectionEnabled
            End Get
            Set(value As Boolean)
                If _lensCorrectionEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_lensCorrectionEnabled, value)
                AppSettingsService.Update(Sub(s) s.LensCorrectionEnabled = value)
            End Set
        End Property
        Private _lensCorrectionEnabled As Boolean

        ''' <summary>Farbsaeume beim ersten Oeffnen einer unbearbeiteten RAW messen und die beiden
        ''' Regler danach stellen (AppSettings.AutoChromaticAberrationOnOpen). Wirkt beim naechsten
        ''' Oeffnen, nicht auf schon bearbeitete Bilder.</summary>
        Public Property AutoChromaticAberrationOnOpen As Boolean
            Get
                Return _autoChromaticAberrationOnOpen
            End Get
            Set(value As Boolean)
                If _autoChromaticAberrationOnOpen = value Then Return
                Me.RaiseAndSetIfChanged(_autoChromaticAberrationOnOpen, value)
                AppSettingsService.Update(Sub(s) s.AutoChromaticAberrationOnOpen = value)
            End Set
        End Property
        Private _autoChromaticAberrationOnOpen As Boolean

        ''' <summary>Startwert "Farbe" der Rauschreduzierung fuer eine RAW ohne Rezept, 0 bis 100, 0 = aus. Wirkt
        ''' beim naechsten Oeffnen eines unbearbeiteten RAWs, nicht auf schon bearbeitete.</summary>
        Public Property UneditedRawColorNoise As Integer
            Get
                Return _uneditedRawColorNoise
            End Get
            Set(value As Integer)
                value = Math.Max(0, Math.Min(100, value))
                If _uneditedRawColorNoise = value Then Return
                Me.RaiseAndSetIfChanged(_uneditedRawColorNoise, value)
                AppSettingsService.Update(Sub(s) s.UneditedRawColorNoise = value)
            End Set
        End Property
        Private _uneditedRawColorNoise As Integer

        ''' <summary>Startwert "Staerke" beim Schaerfen fuer eine RAW ohne Rezept, 0 bis 150, 0 = aus. Wirkt beim
        ''' naechsten Oeffnen eines unbearbeiteten RAWs, nicht auf schon bearbeitete.</summary>
        Public Property UneditedRawSharpness As Integer
            Get
                Return _uneditedRawSharpness
            End Get
            Set(value As Integer)
                value = Math.Max(0, Math.Min(150, value))
                If _uneditedRawSharpness = value Then Return
                Me.RaiseAndSetIfChanged(_uneditedRawSharpness, value)
                AppSettingsService.Update(Sub(s) s.UneditedRawSharpness = value)
            End Set
        End Property
        Private _uneditedRawSharpness As Integer

        ''' <summary>Startwert "Luminanz" der Rauschreduzierung fuer eine RAW ohne Rezept, 0 bis 100, 0 = aus.</summary>
        Public Property UneditedRawNoiseReduction As Integer
            Get
                Return _uneditedRawNoiseReduction
            End Get
            Set(value As Integer)
                value = Math.Max(0, Math.Min(100, value))
                If _uneditedRawNoiseReduction = value Then Return
                Me.RaiseAndSetIfChanged(_uneditedRawNoiseReduction, value)
                AppSettingsService.Update(Sub(s) s.UneditedRawNoiseReduction = value)
            End Set
        End Property
        Private _uneditedRawNoiseReduction As Integer


        ''' <summary>Nur unter macOS sichtbar, und der Grund ist NICHT, dass es das Problem
        ''' anderswo nicht gäbe.
        '''
        ''' Übersättigt wird eine sRGB-Ausgabe auf jedem Bildschirm mit weitem Farbumfang, auch
        ''' unter Windows und Linux. Verschieden ist, was das System daraus macht: macOS rechnet
        ''' selbst um, sobald die Zeichenfläche einen Farbraum trägt - deshalb genügt dort das
        ''' Aufprägen. Windows rechnet für gewöhnliche Fenster gar nicht um (erst Windows 11 tut es
        ''' mit eingeschalteter automatischer Farbverwaltung), und unter X11 gibt es nichts
        ''' dergleichen. Dort hilft kein Farbraum an der Fläche, sondern nur eine eigene Umrechnung
        ''' auf das Bildschirmprofil: <see cref="DisplayProfileService"/> mit den Bildschirmprofilen
        ''' unten.</summary>
        Public ReadOnly Property IsWindowColorSpaceFixSupported As Boolean
            Get
                Return OperatingSystem.IsMacOS()
            End Get
        End Property

        ''' <summary>Bildschirmprofile je erkanntem Bildschirm, nur Windows und Linux.</summary>
        Public ReadOnly Property IsDisplayProfileSupported As Boolean
            Get
                Return DisplayProfileService.IsSupported
            End Get
        End Property

        Public ReadOnly Property DisplayProfileRows As New ObservableCollection(Of DisplayProfileRow)()

        Public ReadOnly Property HasNoDetectedScreens As Boolean
            Get
                Return DisplayProfileRows.Count = 0
            End Get
        End Property

        ''' <summary>Baut die Liste der Bildschirme neu auf: beim Zeigen der Seite, nach einer Wahl und
        ''' wenn ein Bildschirm dazukommt oder das Fenster hinüberwandert. Ein Bildschirm, der
        ''' gerade nicht angeschlossen ist, steht nicht in der Liste; sein Profil bleibt gespeichert
        ''' und gilt wieder, sobald er zurück ist.</summary>
        Public Sub RefreshDisplayProfiles()
            If Not DisplayProfileService.IsSupported Then Return
            Dim profiles = AppSettingsService.Load().DisplayProfiles
            Dim current = DisplayProfileService.CurrentScreenKey
            DisplayProfileRows.Clear()
            For Each screen In DisplayProfileService.DetectedScreens()
                Dim key = DisplayProfileService.ScreenKey(screen)
                Dim path As String = Nothing
                If profiles IsNot Nothing Then profiles.TryGetValue(key, path)
                DisplayProfileRows.Add(New DisplayProfileRow(key, DisplayProfileService.HasSystemName(screen), screen.Bounds.Width, screen.Bounds.Height, screen.IsPrimary,
                                                             String.Equals(key, current, StringComparison.Ordinal), path,
                                                             Sub(row) SetDisplayProfile(row.ScreenKey, Nothing)))
            Next
            Me.RaisePropertyChanged(NameOf(HasNoDetectedScreens))
        End Sub

        ''' <summary>Setzt das Profil eines Bildschirms (leer nimmt es heraus) und wendet es sofort an.</summary>
        Public Sub SetDisplayProfile(screenKey As String, profilePath As String)
            AppSettingsService.SaveDisplayProfile(screenKey, profilePath)
            DisplayProfileService.Refresh()
            RefreshDisplayProfiles()
        End Sub

        ''' <summary>Farben an den Bildschirm anpassen, als EIN Schalter für gewöhnliche Anwender.
        '''
        ''' Dahinter steht die Wahl des Verfahrens: eingeschaltet heißt „Fenster und Ebene zusammen",
        ''' das ist die haltbare Kombination (am Gerät gemessen, siehe OFFENE_PUNKTE). Wer über die
        ''' technischen Felder ein anderes Verfahren gewählt hat, sieht den Schalter an - jedes
        ''' Verfahren außer „Aus" ist ein Ja zur Anpassung.</summary>
        Public Property MacWindowColorSpaceEnabled As Boolean
            Get
                Return MacWindowColorSpaceService.NormalizeMethod(_windowColorSpaceMethod) <>
                       MacWindowColorSpaceService.MethodOff
            End Get
            Set(value As Boolean)
                If value = MacWindowColorSpaceEnabled Then Return
                SelectedWindowColorSpaceMethod = WindowColorSpaceMethodOptions.FirstOrDefault(
                    Function(o) o.Key = If(value, MacWindowColorSpaceService.MethodWindowAndLayer,
                                                  MacWindowColorSpaceService.MethodOff))
                Me.RaisePropertyChanged(NameOf(MacWindowColorSpaceEnabled))
            End Set
        End Property

        ''' <summary>Die technischen Felder darunter zeigen sich nur bei eingeschaltetem
        ''' Diagnoseprotokoll. Sie sind für eine Rückfrage gebaut, nicht für den Alltag: welches
        ''' Verfahren greift und welchen Zeichenweg das Toolkit nimmt, interessiert niemanden, dessen
        ''' Farben stimmen.</summary>
        Public ReadOnly Property IsWindowColorSpaceDetailVisible As Boolean
            Get
                Return OperatingSystem.IsMacOS() AndAlso _enableDiagnosticLogging
            End Get
        End Property

        ''' <summary>Die Verfahren, mit denen der Farbraum aufgeprägt werden kann.
        '''
        ''' MEHRERE ZUR WAHL, weil das erste gemessen nicht trägt und niemand hier ein Gerät mit
        ''' weitem Farbumfang hat, an dem sich das nächste prüfen ließe. Wer eines hat, probiert sie
        ''' durch und liest unter der Auswahl ab, was passiert ist; die Begründung zu jedem einzelnen
        ''' steht an MacWindowColorSpaceService.
        '''
        ''' Die Namen stehen absichtlich technisch da und laufen NICHT durch T(): sie sind für eine
        ''' Rückfrage gedacht und verschwinden wieder, sobald der Weg gefunden ist.</summary>
        Public ReadOnly Property WindowColorSpaceMethodOptions As New ObservableCollection(Of GraphicsPathOption)(
            MacWindowColorSpaceService.Methods.Select(
                Function(key) New GraphicsPathOption With {.Key = key, .Name = WindowColorSpaceMethodName(key)}))

        Private Shared Function WindowColorSpaceMethodName(key As String) As String
            Select Case key
                Case MacWindowColorSpaceService.MethodViewLayer : Return "Ebene der Ansicht (mit wantsLayer)"
                Case MacWindowColorSpaceService.MethodViewLayerNoWantsLayer : Return "Ebene der Ansicht (ohne wantsLayer)"
                Case MacWindowColorSpaceService.MethodLayerTree : Return "Erste Ebene im Baum, die einen Farbraum annimmt"
                Case MacWindowColorSpaceService.MethodContentViewLayer : Return "Ebene der Inhaltsansicht des Fensters"
                Case MacWindowColorSpaceService.MethodWindow : Return "Farbraum des Fensters (NSWindow)"
                Case MacWindowColorSpaceService.MethodWindowAndLayer : Return "Fenster und Ebene zusammen"
                Case Else : Return "Aus"
            End Select
        End Function

        Public Property SelectedWindowColorSpaceMethod As GraphicsPathOption
            Get
                Dim key = MacWindowColorSpaceService.NormalizeMethod(_windowColorSpaceMethod)
                Return If(WindowColorSpaceMethodOptions.FirstOrDefault(Function(o) o.Key = key),
                          WindowColorSpaceMethodOptions.FirstOrDefault())
            End Get
            Set(value As GraphicsPathOption)
                If value Is Nothing Then Return
                Dim key = MacWindowColorSpaceService.NormalizeMethod(value.Key)
                If String.Equals(key, _windowColorSpaceMethod, StringComparison.Ordinal) Then Return
                _windowColorSpaceMethod = key
                AppSettingsService.Update(Sub(s) s.MacWindowColorSpaceMethod = key)
                Me.RaisePropertyChanged(NameOf(SelectedWindowColorSpaceMethod))
                ' Das Hauptfenster hängt daran und versucht es sofort - für alles außer dem
                ' Zeichenweg braucht es dazu keinen Neustart.
                MacWindowColorSpaceService.NotifyMethodChanged()
                Me.RaisePropertyChanged(NameOf(WindowColorSpaceStatusText))
                Me.RaisePropertyChanged(NameOf(MacWindowColorSpaceEnabled))
            End Set
        End Property
        Private _windowColorSpaceMethod As String = MacWindowColorSpaceService.MethodOff

        ''' <summary>Der Zeichenweg, den Avalonia nehmen soll. Er entscheidet mit, ob überhaupt eine
        ''' Ebene entsteht, die einen Farbraum tragen kann: nur der Metal-Weg legt eine solche an.
        ''' Wirkt erst beim nächsten Start, weil die Wahl vor dem Aufbau des Toolkits gilt.</summary>
        Public ReadOnly Property MacRenderingModeOptions As New ObservableCollection(Of GraphicsPathOption)(
            AppSettingsService.MacRenderingModeChoices.Select(
                Function(key) New GraphicsPathOption With {.Key = key, .Name = MacRenderingModeName(key)}))

        Private Shared Function MacRenderingModeName(key As String) As String
            Select Case key
                Case "Metal" : Return "Metal bevorzugen"
                Case "OpenGl" : Return "OpenGL, ohne Metal"
                Case "Software" : Return "Software"
                ' KEINE Reihenfolge in der Beschriftung: Avalonia 12.1.2 nimmt im Code Metal,
                ' OpenGL, Software, der Kommentar an derselben Eigenschaft nennt aber OpenGL,
                ' Software. Welche der beiden Angaben in der naechsten Fassung gilt, weiss hier
                ' niemand - und die Statuszeile sagt ohnehin, welcher Weg wirklich laeuft.
                Case Else : Return "Automatisch (Reihenfolge des Toolkits)"
            End Select
        End Function

        Public Property SelectedMacRenderingMode As GraphicsPathOption
            Get
                Dim key = AppSettingsService.NormalizeMacRenderingMode(_macRenderingMode)
                Return If(MacRenderingModeOptions.FirstOrDefault(Function(o) o.Key = key),
                          MacRenderingModeOptions.FirstOrDefault())
            End Get
            Set(value As GraphicsPathOption)
                If value Is Nothing Then Return
                Dim key = AppSettingsService.NormalizeMacRenderingMode(value.Key)
                If String.Equals(key, _macRenderingMode, StringComparison.Ordinal) Then Return
                _macRenderingMode = key
                AppSettingsService.Update(Sub(s) s.MacRenderingMode = key)
                Me.RaisePropertyChanged(NameOf(SelectedMacRenderingMode))
            End Set
        End Property
        Private _macRenderingMode As String = AppSettingsService.MacRenderingModeDefault

        ''' <summary>Was der letzte Versuch ergeben hat UND was dabei vorgefunden wurde. Ohne diese
        ''' Zeile bliebe dem Nutzer nur "es sieht anders aus" oder "es sieht gleich aus" - und uns
        ''' bei einer Rückfrage nichts, woran wir erkennen könnten, ob die Ebene den Farbraum
        ''' überhaupt angenommen hat.
        '''
        ''' Der zweite Teil ist der wichtigere: er nennt den tatsächlich benutzten Zeichenweg und
        ''' den Baum aus Ansichten und Ebenen mit ihren Klassennamen. Erst daran lässt sich sehen,
        ''' ob es überhaupt eine Ebene gibt, die einen Farbraum annehmen würde.</summary>
        Public ReadOnly Property WindowColorSpaceStatusText As String
            Get
                If Not OperatingSystem.IsMacOS() Then Return ""
                Dim result = MacWindowColorSpaceService.LastResult
                ' NICHT "environment" nennen: VB unterscheidet keine Gross- und Kleinschreibung, und
                ' der Name verdeckte dann den Typ System.Environment eine Zeile weiter.
                Dim surroundings = MacWindowColorSpaceService.LastEnvironment
                If String.IsNullOrWhiteSpace(result) Then
                    result = LocalizationService.T("Wirkt nach einem Neustart.")
                Else
                    result = LocalizationService.T("Letzter Versuch") & ": " & result
                End If
                If String.IsNullOrWhiteSpace(surroundings) Then Return result
                Return result & Environment.NewLine & surroundings
            End Get
        End Property

        ''' <summary>Die Verfahren, mit denen aus den Sensordaten ein Farbbild wird.</summary>
        Public ReadOnly Property RawDemosaicOptions As New ObservableCollection(Of RawDemosaicOption)(
            AppSettingsService.RawDemosaicChoices.Select(
                Function(k) New RawDemosaicOption With {.Key = k, .Name = k}))

        ''' <summary>Das gewaehlte Verfahren. Es wirkt auf JEDEN neuen Decode; bereits gebaute
        ''' Kacheln tragen die Wahl in ihrem Namen und werden dadurch von selbst neu erzeugt.</summary>
        Public Property SelectedRawDemosaic As RawDemosaicOption
            Get
                Dim key = AppSettingsService.NormalizeRawDemosaicAlgorithm(_rawDemosaicAlgorithm)
                Return If(RawDemosaicOptions.FirstOrDefault(Function(o) o.Key = key),
                          RawDemosaicOptions.FirstOrDefault())
            End Get
            Set(value As RawDemosaicOption)
                If value Is Nothing Then Return
                Dim key = AppSettingsService.NormalizeRawDemosaicAlgorithm(value.Key)
                If _rawDemosaicAlgorithm = key Then Return
                _rawDemosaicAlgorithm = key
                AppSettingsService.Update(Sub(s) s.RawDemosaicAlgorithm = key)
                Me.RaisePropertyChanged(NameOf(SelectedRawDemosaic))
                Me.RaisePropertyChanged(NameOf(RawDemosaicDescription))
            End Set
        End Property
        Private _rawDemosaicAlgorithm As String = AppSettingsService.RawDemosaicDefault

        ''' <summary>Was das gewaehlte Verfahren ausmacht - die Zeile unter der Auswahl. Die Angaben
        ''' sind gemessen, nicht aus der Literatur uebernommen.</summary>
        Public ReadOnly Property RawDemosaicDescription As String
            Get
                ' EIN Literal je Aufruf, bewusst nicht ueber "&" verkettet: das Lokalisierungs-Audit
                ' sammelt die Texte aus dem Quelltext, und ein zusammengesetzter Text faellt dort
                ' durch - er waere zur Laufzeit ein anderer Schluessel als der gefundene.
                Select Case AppSettingsService.NormalizeRawDemosaicAlgorithm(_rawDemosaicAlgorithm)
                    Case "DHT"
                        Return LocalizationService.T("An feinen roten und grünen Mustern weniger Falschfarben, an gewöhnlichen Fotos kaum ein Unterschied. Etwa so schnell wie die Vorgabe.")
                    Case "DCB"
                        Return LocalizationService.T("Etwas weicher als die Vorgabe, mit mehr Farbrauschen und an dunklen Kanten vor hellem Himmel mitunter grünen Säumen. Braucht ein Mehrfaches der Zeit.")
                    Case "PPG"
                        Return LocalizationService.T("Etwa ein Fünftel schneller als die Vorgabe.")
                    Case Else
                        Return LocalizationService.T("Die Vorgabe: ausgewogen zwischen Zeichnung und Zeit.")
                End Select
            End Get
        End Property

        ''' <summary>Die Durchgaenge der X-Trans-Interpolation. Die Eintraege tragen die Zahl als Key
        ''' und den UEBERSETZTEN Namen; nach einem Sprachwechsel zieht RefreshLocalization die Namen
        ''' am selben Eintrag nach.</summary>
        Public ReadOnly Property RawXTransPassesOptions As New ObservableCollection(Of RawXTransPassesOption)()

        Private Sub BuildRawXTransPassesOptions()
            For Each key In AppSettingsService.RawXTransPassesChoices
                Dim name = If(key = 1, LocalizationService.T("Ein Durchgang"), LocalizationService.T("Drei Durchgänge"))
                Dim existing = RawXTransPassesOptions.FirstOrDefault(Function(o) o.Key = key)
                If existing Is Nothing Then
                    RawXTransPassesOptions.Add(New RawXTransPassesOption With {.Key = key, .Name = name})
                Else
                    existing.Name = name
                End If
            Next
            Me.RaisePropertyChanged(NameOf(SelectedRawXTransPasses))
        End Sub

        ''' <summary>Die gewaehlten Durchgaenge. Sie wirken nur auf Dateien mit X-Trans-Muster, und
        ''' dort allein; das Bayer-Verfahren darueber gilt fuer sie nicht. Kacheln tragen die Wahl
        ''' im Namen, wenn sie das Bild aendert, und werden dann von selbst neu erzeugt.</summary>
        Public Property SelectedRawXTransPasses As RawXTransPassesOption
            Get
                Dim key = AppSettingsService.NormalizeRawXTransPasses(_rawXTransPasses)
                Return If(RawXTransPassesOptions.FirstOrDefault(Function(o) o.Key = key),
                          RawXTransPassesOptions.FirstOrDefault())
            End Get
            Set(value As RawXTransPassesOption)
                If value Is Nothing Then Return
                Dim key = AppSettingsService.NormalizeRawXTransPasses(value.Key)
                If _rawXTransPasses = key Then Return
                _rawXTransPasses = key
                AppSettingsService.Update(Sub(s) s.RawXTransPasses = key)
                Me.RaisePropertyChanged(NameOf(SelectedRawXTransPasses))
            End Set
        End Property
        Private _rawXTransPasses As Integer = AppSettingsService.RawXTransPassesDefault

        ''' <summary>Wie viele Objektive die mitgelieferte Sammlung kennt - fuer den Beschreibungstext
        ''' unter dem Schalter.</summary>
        Public ReadOnly Property LensDatabaseInfo As String
            Get
                Dim b = LensDataService.Inventory()
                Return LocalizationService.T("Mitgelieferte Messwerte") & ": " & b.Objektive & " " &
                       LocalizationService.T("Objektive")
            End Get
        End Property

        ''' Wie viele bereits geladene Vorschaubilder maximal dauerhaft im Arbeitsspeicher gehalten
        ''' werden (siehe ImageItem.MaxResidentThumbnails) - wirkt sofort, auch ohne "Übernehmen".
        Public Property ThumbnailMemoryCacheCapacity As Integer
            Get
                Return _thumbnailMemoryCacheCapacity
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeGalleryThumbnailMemoryCacheCapacity(value, _thumbnailHighResolution)
                If _thumbnailMemoryCacheCapacity = value Then Return
                Me.RaiseAndSetIfChanged(_thumbnailMemoryCacheCapacity, value)
                ImageItem.MaxResidentThumbnails = value
                SavePerformanceSettings()
            End Set
        End Property

        ''' <summary>Obergrenze des Reglers: 5000 bei hochauflösenden Vorschaubildern, sonst 10 000
        ''' (AppSettingsService.GalleryThumbnailMemoryCacheMaximum).</summary>
        Public ReadOnly Property ThumbnailMemoryCacheMaximum As Integer
            Get
                Return AppSettingsService.GalleryThumbnailMemoryCacheMaximum(_thumbnailHighResolution)
            End Get
        End Property

        Public Property JpgSaveQuality As Integer
            Get
                Return _jpgSaveQuality
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeJpgSaveQuality(value)
                If _jpgSaveQuality = value Then Return
                Me.RaiseAndSetIfChanged(_jpgSaveQuality, value)
                SavePerformanceSettings()
            End Set
        End Property

        Public Property PreserveMetadataOnSave As Boolean
            Get
                Return _preserveMetadataOnSave
            End Get
            Set(value As Boolean)
                If _preserveMetadataOnSave = value Then Return
                Me.RaiseAndSetIfChanged(_preserveMetadataOnSave, value)
                SavePerformanceSettings()
            End Set
        End Property

        Public Property ViewerOpenFitToWindow As Boolean
            Get
                Return _viewerOpenFitToWindow
            End Get
            Set(value As Boolean)
                If _viewerOpenFitToWindow = value Then Return
                Me.RaiseAndSetIfChanged(_viewerOpenFitToWindow, value)
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Zoom beim Blaettern behalten, siehe <see cref="AppSettings.ViewerKeepZoom"/>.</summary>
        Public Property ViewerKeepZoom As Boolean
            Get
                Return _viewerKeepZoom
            End Get
            Set(value As Boolean)
                If _viewerKeepZoom = value Then Return
                Me.RaiseAndSetIfChanged(_viewerKeepZoom, value)
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Legt fest, ob der Doppelklick im Viewer in den Editor wechselt, zum aktuell
        ''' geöffneten Bild in die Galerie zurückkehrt oder zwischen 100 Prozent und Einpassen
        ''' umschaltet.</summary>
        Public Property ViewerDoubleClickTarget As String
            Get
                Return _viewerDoubleClickTarget
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeViewerDoubleClickTarget(value)
                If _viewerDoubleClickTarget = value Then Return
                Me.RaiseAndSetIfChanged(_viewerDoubleClickTarget, value)
                Me.RaisePropertyChanged(NameOf(IsViewerDoubleClickEditor))
                Me.RaisePropertyChanged(NameOf(IsViewerDoubleClickGallery))
                Me.RaisePropertyChanged(NameOf(IsViewerDoubleClickZoom))
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsViewerDoubleClickEditor As Boolean
            Get
                Return _viewerDoubleClickTarget = "Editor"
            End Get
        End Property

        Public ReadOnly Property IsViewerDoubleClickGallery As Boolean
            Get
                Return _viewerDoubleClickTarget = "Gallery"
            End Get
        End Property

        Public ReadOnly Property IsViewerDoubleClickZoom As Boolean
            Get
                Return _viewerDoubleClickTarget = "Zoom"
            End Get
        End Property

        ''' <summary>Wohin der Haus-Knopf im Editor fuehrt: "Back" dorthin, woher der Editor geoeffnet
        ''' wurde, "Gallery" immer in die Galerie.</summary>
        Public Property EditorHomeTarget As String
            Get
                Return _editorHomeTarget
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeEditorHomeTarget(value)
                If _editorHomeTarget = value Then Return
                Me.RaiseAndSetIfChanged(_editorHomeTarget, value)
                Me.RaisePropertyChanged(NameOf(IsEditorHomeBack))
                Me.RaisePropertyChanged(NameOf(IsEditorHomeGallery))
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsEditorHomeBack As Boolean
            Get
                Return _editorHomeTarget = "Back"
            End Get
        End Property

        Public ReadOnly Property IsEditorHomeGallery As Boolean
            Get
                Return _editorHomeTarget = "Gallery"
            End Get
        End Property

        ''' <summary>"Always" (immer einpassen) oder "OnlyWhenLarger" (nur einpassen, wenn das Bild
        ''' größer als die Darstellungsfläche ist, sonst 100%) - gilt einheitlich für Viewer und
        ''' Editor.</summary>
        Public Property ViewerFitBehavior As String
            Get
                Return _viewerFitBehavior
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeViewerFitBehavior(value)
                If _viewerFitBehavior = value Then Return
                Me.RaiseAndSetIfChanged(_viewerFitBehavior, value)
                Me.RaisePropertyChanged(NameOf(IsViewerFitBehaviorAlways))
                Me.RaisePropertyChanged(NameOf(IsViewerFitBehaviorOnlyWhenLarger))
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsViewerFitBehaviorAlways As Boolean
            Get
                Return String.Equals(_viewerFitBehavior, "Always", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsViewerFitBehaviorOnlyWhenLarger As Boolean
            Get
                Return String.Equals(_viewerFitBehavior, "OnlyWhenLarger", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Welches Zielformat in „Speichern unter", „Konvertieren nach" und „Exportieren
        ''' nach" vorgewählt ist. FPX ist nur beim Speichern unter eine echte Wahl - die übrigen
        ''' Dialoge schreiben Bilddateien und fallen dort auf JPG zurück.</summary>
        Public Property DefaultSaveFormat As String
            Get
                Return _defaultSaveFormat
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeDefaultSaveFormat(value)
                If _defaultSaveFormat = value Then Return
                Me.RaiseAndSetIfChanged(_defaultSaveFormat, value)
                For Each name In {NameOf(IsDefaultSaveFormatJpg), NameOf(IsDefaultSaveFormatPng),
                                  NameOf(IsDefaultSaveFormatWebp), NameOf(IsDefaultSaveFormatJxl),
                                  NameOf(IsDefaultSaveFormatTiff),
                                  NameOf(IsDefaultSaveFormatPdf), NameOf(IsDefaultSaveFormatFpx)}
                    Me.RaisePropertyChanged(name)
                Next
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Vorlage fuer den vorgeschlagenen Namen in „Speichern unter". Der Inhalt wird
        ''' erst dort ausgefuehrt, damit er immer die Metadaten des gerade offenen Bildes benutzt.</summary>
        Public Property EditorSaveAsNamePattern As String
            Get
                Return _editorSaveAsNamePattern
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeEditorSaveAsNamePattern(value)
                If _editorSaveAsNamePattern = value Then Return
                Me.RaiseAndSetIfChanged(_editorSaveAsNamePattern, value)
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsDefaultSaveFormatJpg As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "JPG", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatPng As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "PNG", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatWebp As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "WEBP", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatTiff As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "TIFF", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ' --- Externe Programme: "Öffnen mit" und G'MIC -----------------------------------------

        Private _openWithRows As ObservableCollection(Of OpenWithProgramRow)

        ''' <summary>Die Zeilen der Liste "Öffnen mit", beim ersten Zugriff aus den Einstellungen
        ''' gelesen. Das Menue liest bei jedem Oeffnen neu, eine Aenderung wirkt also sofort.</summary>
        Public ReadOnly Property OpenWithRows As ObservableCollection(Of OpenWithProgramRow)
            Get
                If _openWithRows Is Nothing Then
                    _openWithRows = New ObservableCollection(Of OpenWithProgramRow)()
                    Dim stored = If(AppSettingsService.Load().OpenWithPrograms, New List(Of OpenWithProgramSettings)())
                    For Each program In stored
                        If program Is Nothing Then Continue For
                        _openWithRows.Add(New OpenWithProgramRow(program, AddressOf SaveOpenWithPrograms, AddressOf RemoveOpenWithRow))
                    Next
                End If
                Return _openWithRows
            End Get
        End Property

        ''' <summary>Legt eine leere Zeile an. Das Programm kommt ueber "Auswählen" oder von Hand -
        ''' ein Befehl wie "gimp" aus dem Suchpfad genuegt.</summary>
        Public ReadOnly Property AddOpenWithProgramCommand As ICommand = ReactiveCommand.Create(
            Sub()
                OpenWithRows.Add(New OpenWithProgramRow(New OpenWithProgramSettings(), AddressOf SaveOpenWithPrograms,
                                                        AddressOf RemoveOpenWithRow))
                SaveOpenWithPrograms()
            End Sub)

        Private Sub RemoveOpenWithRow(row As OpenWithProgramRow)
            If row Is Nothing OrElse Not OpenWithRows.Remove(row) Then Return
            SaveOpenWithPrograms()
        End Sub

        Private Sub SaveOpenWithPrograms()
            Dim programs = OpenWithRows.Select(Function(r) r.ToSettings()).ToList()
            AppSettingsService.Update(Sub(s) s.OpenWithPrograms = programs)
        End Sub

        ' --- Zielordner fuer den Import ---------------------------------------------------------

        Private _importTargetRows As ObservableCollection(Of ImportTargetRow)

        ''' <summary>Die Zielordner, die der Einlesen-Dialog zur Auswahl anbietet, mit Platzhaltern
        ''' (CardImportService.ExpandTargetTemplate). Der Dialog liest bei jedem Oeffnen neu.</summary>
        Public ReadOnly Property ImportTargetRows As ObservableCollection(Of ImportTargetRow)
            Get
                If _importTargetRows Is Nothing Then
                    _importTargetRows = New ObservableCollection(Of ImportTargetRow)()
                    For Each target In If(AppSettingsService.Load().ImportTargets, New List(Of ImportTargetSettings)())
                        If target Is Nothing Then Continue For
                        _importTargetRows.Add(New ImportTargetRow(target, AddressOf SaveImportTargets, AddressOf RemoveImportTargetRow))
                    Next
                End If
                Return _importTargetRows
            End Get
        End Property

        Public ReadOnly Property AddImportTargetCommand As ICommand = ReactiveCommand.Create(
            Sub()
                ImportTargetRows.Add(New ImportTargetRow(
                    New ImportTargetSettings With {.Template = "{pictures}/{datetaken:yyyy}/{datetaken:yyyy-MM-dd}"},
                    AddressOf SaveImportTargets, AddressOf RemoveImportTargetRow))
                SaveImportTargets()
            End Sub)

        Private Sub RemoveImportTargetRow(row As ImportTargetRow)
            If row Is Nothing OrElse Not ImportTargetRows.Remove(row) Then Return
            SaveImportTargets()
        End Sub

        Private Sub SaveImportTargets()
            Dim targets = ImportTargetRows.Select(Function(r) r.ToSettings()).ToList()
            AppSettingsService.Update(Sub(s) s.ImportTargets = targets)
        End Sub

        ' --- Dateinamen fuer den Import ---------------------------------------------------------

        Private _importNameRows As ObservableCollection(Of ImportTargetRow)

        ''' <summary>Die Muster fuer Dateinamen, die der Einlesen-Dialog neben dem Namen der Quelle
        ''' anbietet (CardImportService.TargetFileNameFor). Wie die Zielordner liest der Dialog sie
        ''' bei jedem Oeffnen neu.</summary>
        Public ReadOnly Property ImportNameRows As ObservableCollection(Of ImportTargetRow)
            Get
                If _importNameRows Is Nothing Then
                    _importNameRows = New ObservableCollection(Of ImportTargetRow)()
                    For Each template In If(AppSettingsService.Load().ImportNameTemplates, New List(Of ImportTargetSettings)())
                        If template Is Nothing Then Continue For
                        _importNameRows.Add(New ImportTargetRow(template, AddressOf SaveImportNames, AddressOf RemoveImportNameRow, isFileName:=True))
                    Next
                End If
                Return _importNameRows
            End Get
        End Property

        Public ReadOnly Property AddImportNameCommand As ICommand = ReactiveCommand.Create(
            Sub()
                ImportNameRows.Add(New ImportTargetRow(
                    New ImportTargetSettings With {.Template = "{datetaken:yyyy-MM-dd}_{name}"},
                    AddressOf SaveImportNames, AddressOf RemoveImportNameRow, isFileName:=True))
                SaveImportNames()
            End Sub)

        Private Sub RemoveImportNameRow(row As ImportTargetRow)
            If row Is Nothing OrElse Not ImportNameRows.Remove(row) Then Return
            SaveImportNames()
        End Sub

        Private Sub SaveImportNames()
            Dim templates = ImportNameRows.Select(Function(r) r.ToSettings()).ToList()
            AppSettingsService.Update(Sub(s) s.ImportNameTemplates = templates)
        End Sub

        ' --- Zielordner und Dateinamen fuer Speichern unter und Exportieren (GitHub #102) --------

        ''' <summary>Der Ordner, den das Beispiel unter einer Zeile fuer {folder} einsetzt.</summary>
        Private Shared ReadOnly Property SaveAsSampleFolder As String
            Get
                Return IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "2026-05-17")
            End Get
        End Property

        Private _saveAsFolderRows As ObservableCollection(Of ImportTargetRow)

        ''' <summary>Die Zielordner, die Speichern unter und die Stapelfunktionen neben dem aktuellen
        ''' und dem zuletzt benutzten Ordner anbieten (MainWindowViewModel.FillDialogSaveAsFolderChoices),
        ''' mit Platzhaltern, aufgeloest je Bild (ExpandTargetFolderTemplate).</summary>
        Public ReadOnly Property SaveAsFolderRows As ObservableCollection(Of ImportTargetRow)
            Get
                If _saveAsFolderRows Is Nothing Then
                    _saveAsFolderRows = New ObservableCollection(Of ImportTargetRow)()
                    For Each target In If(AppSettingsService.Load().SaveAsFolderTemplates, New List(Of ImportTargetSettings)())
                        If target Is Nothing Then Continue For
                        _saveAsFolderRows.Add(New ImportTargetRow(target, AddressOf SaveSaveAsFolders, AddressOf RemoveSaveAsFolderRow,
                                                                  sampleFolder:=SaveAsSampleFolder))
                    Next
                End If
                Return _saveAsFolderRows
            End Get
        End Property

        Public ReadOnly Property AddSaveAsFolderCommand As ICommand = ReactiveCommand.Create(
            Sub()
                SaveAsFolderRows.Add(New ImportTargetRow(
                    New ImportTargetSettings With {.Template = "{folder}/export"},
                    AddressOf SaveSaveAsFolders, AddressOf RemoveSaveAsFolderRow, sampleFolder:=SaveAsSampleFolder))
                SaveSaveAsFolders()
            End Sub)

        Private Sub RemoveSaveAsFolderRow(row As ImportTargetRow)
            If row Is Nothing OrElse Not SaveAsFolderRows.Remove(row) Then Return
            SaveSaveAsFolders()
        End Sub

        Private Sub SaveSaveAsFolders()
            Dim targets = SaveAsFolderRows.Select(Function(r) r.ToSettings()).ToList()
            AppSettingsService.Update(Sub(s) s.SaveAsFolderTemplates = targets)
        End Sub

        Private _saveAsNameRows As ObservableCollection(Of ImportTargetRow)

        ''' <summary>Die Dateinamen, die dieselben Dialoge zur Auswahl anbieten, mit den Platzhaltern
        ''' des Stapel-Umbenennens.</summary>
        Public ReadOnly Property SaveAsNameRows As ObservableCollection(Of ImportTargetRow)
            Get
                If _saveAsNameRows Is Nothing Then
                    _saveAsNameRows = New ObservableCollection(Of ImportTargetRow)()
                    For Each template In If(AppSettingsService.Load().SaveAsNameTemplates, New List(Of ImportTargetSettings)())
                        If template Is Nothing Then Continue For
                        _saveAsNameRows.Add(New ImportTargetRow(template, AddressOf SaveSaveAsNames, AddressOf RemoveSaveAsNameRow,
                                                                isFileName:=True, sampleFolder:=SaveAsSampleFolder))
                    Next
                End If
                Return _saveAsNameRows
            End Get
        End Property

        Public ReadOnly Property AddSaveAsNameCommand As ICommand = ReactiveCommand.Create(
            Sub()
                SaveAsNameRows.Add(New ImportTargetRow(
                    New ImportTargetSettings With {.Template = "{name}_{datetaken:yyyy-MM-dd}"},
                    AddressOf SaveSaveAsNames, AddressOf RemoveSaveAsNameRow, isFileName:=True, sampleFolder:=SaveAsSampleFolder))
                SaveSaveAsNames()
            End Sub)

        Private Sub RemoveSaveAsNameRow(row As ImportTargetRow)
            If row Is Nothing OrElse Not SaveAsNameRows.Remove(row) Then Return
            SaveSaveAsNames()
        End Sub

        Private Sub SaveSaveAsNames()
            Dim templates = SaveAsNameRows.Select(Function(r) r.ToSettings()).ToList()
            AppSettingsService.Update(Sub(s) s.SaveAsNameTemplates = templates)
        End Sub

        ''' <summary>Wo gmic_qt liegt. Leer heisst: im Suchpfad suchen.</summary>
        Public Property GmicQtPath As String
            Get
                Return If(AppSettingsService.Load().GmicQtPath, "")
            End Get
            Set(value As String)
                Dim cleaned = If(value, "").Trim()
                If cleaned = GmicQtPath Then Return
                AppSettingsService.Update(Sub(s) s.GmicQtPath = cleaned)
                GmicService.Refresh()
                Me.RaisePropertyChanged(NameOf(GmicQtPath))
                Me.RaisePropertyChanged(NameOf(GmicStatusText))
            End Set
        End Property

        ''' <summary>Ob und wo gmic_qt gefunden wurde. Jedes Lesen sucht neu: wer G'MIC bei laufender
        ''' Anwendung installiert, sieht es beim naechsten Oeffnen der Seite, und der Editor bekommt
        ''' seinen Eintrag ohne Neustart.</summary>
        Public ReadOnly Property GmicStatusText As String
            Get
                GmicService.Refresh()
                Dim found = GmicService.FindGmicQt()
                If Not String.IsNullOrEmpty(found) Then
                    Return String.Format(LocalizationService.T("Gefunden: {0}"), found)
                End If
                If GmicQtPath.Length > 0 Then
                    Return LocalizationService.T("Unter diesem Pfad liegt kein ausführbares gmic_qt.")
                End If
                Return LocalizationService.T("G'MIC wurde nicht gefunden. Nach der Installation erscheint der Eintrag im Editor von selbst.")
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatJxl As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "JXL", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Der Knopf fuer JPEG XL erscheint nur, wenn libjxl mit Encoder geladen ist.</summary>
        Public ReadOnly Property IsJxlEncodeAvailable As Boolean
            Get
                Return JxlEncodeService.IsAvailable
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatPdf As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "PDF", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsDefaultSaveFormatFpx As Boolean
            Get
                Return String.Equals(_defaultSaveFormat, "FPX", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Dasselbe für den Editor - bewusst eine EIGENE Einstellung: beim Betrachten will
        ''' man ein kleines Bild oft formatfüllend sehen, beim Bearbeiten dagegen in Originalgröße.
        ''' Bis zur Trennung galt der Viewer-Wert für beide; er wird beim ersten Laden übernommen.</summary>
        Public Property EditorFitBehavior As String
            Get
                Return _editorFitBehavior
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeViewerFitBehavior(value)
                If _editorFitBehavior = value Then Return
                Me.RaiseAndSetIfChanged(_editorFitBehavior, value)
                Me.RaisePropertyChanged(NameOf(IsEditorFitBehaviorAlways))
                Me.RaisePropertyChanged(NameOf(IsEditorFitBehaviorOnlyWhenLarger))
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsEditorFitBehaviorAlways As Boolean
            Get
                Return String.Equals(_editorFitBehavior, "Always", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsEditorFitBehaviorOnlyWhenLarger As Boolean
            Get
                Return String.Equals(_editorFitBehavior, "OnlyWhenLarger", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Abstand zwischen dem eingepassten Bild und dem Rand der Bearbeitungsfläche, in
        ''' Layout-Punkten. 0 = bündig, das bisherige Verhalten.</summary>
        Public Property EditorFitMargin As Integer
            Get
                Return _editorFitMargin
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeEditorFitMargin(value)
                If _editorFitMargin = value Then Return
                Me.RaiseAndSetIfChanged(_editorFitMargin, value)
                SaveLayoutSettings()
            End Set
        End Property

        Public Property StartupImageMode As String
            Get
                Return _startupImageMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeStartupImageMode(value)
                If _startupImageMode = value Then Return
                Me.RaiseAndSetIfChanged(_startupImageMode, value)
                RaiseStartupImageModeProperties()
                SaveStartupSettings()
            End Set
        End Property

        ''' <summary>Was ohne Bildparameter erscheint - Gegenstueck zu StartupImageMode.</summary>
        Public Property StartupNoImageMode As String
            Get
                Return _startupNoImageMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeStartupNoImageMode(value)
                If _startupNoImageMode = value Then Return
                Me.RaiseAndSetIfChanged(_startupNoImageMode, value)
                RaiseStartupNoImageModeProperties()
                SaveStartupSettings()
            End Set
        End Property

        ''' <summary>Die Auswahlliste der Sprachen. Der Systemeintrag traegt seinen Namen aus der
        ''' Uebersetzung, alle anderen ihren eigenen Namen in ihrer eigenen Sprache.</summary>
        Public ReadOnly Property LanguageOptions As New ObservableCollection(Of LanguageOption)()

        Public Property SelectedLanguage As LanguageOption
            Get
                Return LanguageOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, _languageMode, StringComparison.Ordinal))
            End Get
            Set(value As LanguageOption)
                If value Is Nothing Then Return
                LanguageMode = value.Key
            End Set
        End Property

        ''' <summary>Baut die Liste EINMAL und zieht danach nur die Namen nach. Der Neuaufbau nach
        ''' einem Sprachwechsel laeuft, waehrend die Auswahlliste ihre Wahl gerade hierher
        ''' schreibt: ein Leeren der Liste nahm ihr dabei den gewaehlten Eintrag, und die Meldung
        ''' danach kam mitten im eigenen Schreiben nicht mehr an - das Feld stand leer da.</summary>
        Private Sub BuildLanguageOptions()
            For Each sp In LocalizationService.Languages
                Dim key = sp.Key
                Dim name = If(key = "System", LocalizationService.T("Systemsprache"), sp.Name)
                Dim existing = LanguageOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, key, StringComparison.Ordinal))
                If existing Is Nothing Then
                    LanguageOptions.Add(New LanguageOption With {.Key = key, .Name = name})
                Else
                    existing.Name = name
                End If
            Next
            Me.RaisePropertyChanged(NameOf(SelectedLanguage))
        End Sub

        ''' <summary>Die Auswahlliste der Datumsformate. Jeder Eintrag zeigt sein Muster an einem
        ''' Beispieldatum, das liest sich in jeder Sprache ohne Erklaerung.</summary>
        Public ReadOnly Property DateFormatOptions As New ObservableCollection(Of DateFormatOption)()

        Public Property SelectedDateFormat As DateFormatOption
            Get
                Return DateFormatOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, _dateFormatMode, StringComparison.Ordinal))
            End Get
            Set(value As DateFormatOption)
                If value Is Nothing Then Return
                DateFormatMode = value.Key
            End Set
        End Property

        Private Sub BuildDateFormatOptions()
            ' Am selben Eintrag nachziehen statt leeren, aus demselben Grund wie bei den Sprachen:
            ' die Wahl eines Formats ruft diesen Aufbau, waehrend die Liste ihre Wahl schreibt.
            ' Der 31. als Beispiel: Tag und Monat sind daran nicht zu verwechseln.
            Dim sample As New DateTime(2026, 12, 31, 18, 30, 0)
            Dim current = LocalizationService.DateFormatMode
            Try
                For Each mode In LocalizationService.DateFormatModes
                    LocalizationService.DateFormatMode = mode
                    Dim example = LocalizationService.FormatDateTime(sample)
                    Dim key = mode
                    Dim name = If(mode = "System",
                                  String.Format(LocalizationService.T("Wie im System ({0})"), example),
                                  example)
                    Dim existing = DateFormatOptions.FirstOrDefault(
                        Function(o) String.Equals(o.Key, key, StringComparison.Ordinal))
                    If existing Is Nothing Then
                        DateFormatOptions.Add(New DateFormatOption With {.Key = key, .Name = name})
                    Else
                        existing.Name = name
                    End If
                Next
            Finally
                LocalizationService.DateFormatMode = current
            End Try
            Me.RaisePropertyChanged(NameOf(SelectedDateFormat))
        End Sub

        Public Property DateFormatMode As String
            Get
                Return _dateFormatMode
            End Get
            Set(value As String)
                value = LocalizationService.NormalizeDateFormatMode(value)
                If _dateFormatMode = value Then Return
                Me.RaiseAndSetIfChanged(_dateFormatMode, value)
                Me.RaisePropertyChanged(NameOf(SelectedDateFormat))
                LocalizationService.DateFormatMode = value
                SaveDateFormatSettings()
                _mainVm?.RefreshLocalization()
            End Set
        End Property

        Public Property LanguageMode As String
            Get
                Return _languageMode
            End Get
            Set(value As String)
                value = LocalizationService.NormalizeLanguageMode(value)
                If _languageMode = value Then Return
                Me.RaiseAndSetIfChanged(_languageMode, value)
                Me.RaisePropertyChanged(NameOf(SelectedLanguage))
                LocalizationService.LanguageMode = value
                SaveLanguageSettings()
                _mainVm?.RefreshLocalization()
            End Set
        End Property

        ''' <summary>Verschiebt alle Text-Schriftgrößen der Oberfläche um ganze Stufen. Wirkt sofort und
        ''' ohne Neustart, weil FontScaleService die FP.Font.*-Ressourcen zur Laufzeit austauscht - anders
        ''' als die Anwendungsskalierung je Bildschirm, die die gesamte Oberfläche skaliert und ein X11-Backend sowie
        ''' einen Neustart braucht.</summary>
        Public Property FontSizeOffset As Integer
            Get
                Return _fontSizeOffset
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeFontSizeOffset(value)
                If _fontSizeOffset = value Then Return
                Me.RaiseAndSetIfChanged(_fontSizeOffset, value)
                RefreshFontSizeOffsetOptions()
                FontScaleService.Apply(value)
                ' Die Breite der ausgeklappten Werkzeugleiste haengt an der Schriftgroesse: sie ist
                ' 190 Bildpunkte plus 10 fuer jede Stufe. Ohne diese Meldung behielt die Leiste den
                ' alten Wert und der laengste Eintrag waere wieder abgeschnitten.
                _mainVm?.RefreshLayoutBindings()
                SaveAppearanceSettings()
            End Set
        End Property

        ''' <summary>Eine der acht Stufen des Schriftgrads, als eigene Schaltfläche.
        '''
        ''' WARUM SCHALTFLÄCHEN UND KEIN REGLER (Nutzerbefund mit Video): Der Regler
        ''' hatte zwei Fehler auf einmal. Er rechnete eine Stufe je Bildpunkt Mausweg, alle acht
        ''' Stufen lagen also auf acht Bildpunkten. Und er misst den Zug RELATIV ZU SICH SELBST -
        ''' während die Schrift wächst, verschiebt er sich im Layout, der gemessene Abstand ändert
        ''' sich ohne Mausbewegung, und der Wert läuft davon. Bei acht Werten ist ein Regler ohnehin
        ''' das falsche Werkzeug: sein einziger Vorteil wäre feines Dosieren, und das gibt es hier
        ''' nicht zu tun.
        '''
        ''' Jede Schaltfläche trägt ihre eigene Schriftgröße, damit man SIEHT, was man wählt.</summary>
        Public NotInheritable Class FontSizeOffsetOption
            Inherits ReactiveObject

            Private _isActive As Boolean

            Public Sub New(offset As Integer, previewFontSize As Double, label As String, isActive As Boolean)
                Me.Offset = offset
                Me.PreviewFontSize = previewFontSize
                Me.Label = label
                _isActive = isActive
            End Sub

            Public ReadOnly Property Offset As Integer
            ''' Die Größe, die diese Stufe ergibt - die Schaltfläche zeigt ihren Text darin.
            Public ReadOnly Property PreviewFontSize As Double
            ''' "Standard", "+1", "-1" - steht im Tooltip, nicht auf der Fläche.
            Public ReadOnly Property Label As String

            Public Property IsActive As Boolean
                Get
                    Return _isActive
                End Get
                Set(value As Boolean)
                    Me.RaiseAndSetIfChanged(_isActive, value)
                End Set
            End Property
        End Class

        Private _fontSizeOffsetOptions As IReadOnlyList(Of FontSizeOffsetOption)

        Public ReadOnly Property FontSizeOffsetOptions As IReadOnlyList(Of FontSizeOffsetOption)
            Get
                If _fontSizeOffsetOptions Is Nothing Then
                    ' Die Ausgangsgröße kommt aus dem Theme, nicht aus einer zweiten Zahl hier.
                    ' Liefert es nichts - etwa in einem Prüflauf ohne geladene Ressourcen -, dient
                    ' der Textgrad als Ersatz, damit die Liste trotzdem entsteht.
                    Dim baseSize = FontScaleService.BaseSize("FP.Font.Body")
                    If baseSize <= 0 Then baseSize = 12
                    Dim liste As New List(Of FontSizeOffsetOption)()
                    For offset = CInt(FontSizeOffsetMinimum) To CInt(FontSizeOffsetMaximum)
                        liste.Add(New FontSizeOffsetOption(offset, baseSize + offset,
                                                           FontSizeOffsetLabel(offset),
                                                           offset = _fontSizeOffset))
                    Next
                    _fontSizeOffsetOptions = liste
                End If
                Return _fontSizeOffsetOptions
            End Get
        End Property

        Private Shared Function FontSizeOffsetLabel(offset As Integer) As String
            If offset = 0 Then Return LocalizationService.T("Standard")
            If offset > 0 Then Return $"+{offset}"
            Return offset.ToString(CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Hebt die Schaltfläche der gewählten Stufe hervor. Ohne das bliebe der Akzent
        ''' auf der zuvor gewählten stehen - die Liste entsteht nur einmal.</summary>
        Private Sub RefreshFontSizeOffsetOptions()
            If _fontSizeOffsetOptions Is Nothing Then Return
            ' NICHT "option" als Name: das ist in VB ein Schluesselwort (Option Compare/Strict),
            ' und der Compiler bricht mitten in der Schleife ab.
            For Each entry In _fontSizeOffsetOptions
                entry.IsActive = (entry.Offset = _fontSizeOffset)
            Next
        End Sub

        Public ReadOnly Property FontSizeOffsetMinimum As Double
            Get
                Return AppSettingsService.NormalizeFontSizeOffset(Integer.MinValue)
            End Get
        End Property

        Public ReadOnly Property FontSizeOffsetMaximum As Double
            Get
                Return AppSettingsService.NormalizeFontSizeOffset(Integer.MaxValue)
            End Get
        End Property

        ''' <summary>Ein Eintrag je Bildschirm, jeder mit eigenem Regler.
        '''
        ''' Vorher gab es EINEN Faktor und daneben die Auswahl, fuer welchen Bildschirm er gelten
        ''' soll. Wer zwei Bildschirme mit verschiedener Punktdichte hatte, musste sich fuer einen
        ''' entscheiden; auf dem anderen war die Oberflaeche dann zu klein oder zu gross.</summary>
        Public ReadOnly Property ApplicationScaleItems As ObservableCollection(Of ScreenScaleItem)
            Get
                Return _applicationScaleItems
            End Get
        End Property

        ' Die manuelle Skalierungs-Einstellung wirkt nur auf Avalonias X11-Backend (siehe
        ' AppSettingsService.ApplyApplicationScaleEnvironment) und ist unter Windows/macOS wirkungslos,
        ' da diese Plattformen nativ pro Monitor skalieren.
        Public ReadOnly Property IsApplicationScaleSupported As Boolean
            Get
                Return OperatingSystem.IsLinux()
            End Get
        End Property

        Public ReadOnly Property ApplicationScaleScreenStatusText As String
            Get
                If _applicationScaleItems Is Nothing OrElse _applicationScaleItems.Count = 0 Then
                    Return LocalizationService.T("Keine Bildschirme erkannt.")
                End If
                Dim missing = _applicationScaleItems.Where(Function(i) Not i.IsConnected).ToList()
                If missing.Count = 0 Then Return ""
                Return String.Format(LocalizationService.T("Nicht angeschlossen: {0}"),
                                     String.Join(", ", missing.Select(Function(i) i.ScreenName)))
            End Get
        End Property

        ''' <summary>Vergleicht, was die Einstellung ERGEBEN wuerde, mit dem, was beim Start
        ''' tatsaechlich galt. Frueher wurden Faktor und Bildschirmname einzeln verglichen; mit
        ''' mehreren Bildschirmen ist die fertige Zeichenkette der ehrlichere Massstab - sie ist
        ''' genau das, was Avalonia beim naechsten Start liest.</summary>
        Public ReadOnly Property IsApplicationScaleRestartRequired As Boolean
            Get
                Return Not String.Equals(CurrentScaleFactors(), _runningScaleFactors, StringComparison.Ordinal)
            End Get
        End Property

        Private Function CurrentScaleFactors() As String
            Return AppSettingsService.BuildScreenScaleFactors(
                _applicationScaleItems.Select(Function(i) New ScreenScaleSetting With {
                    .ScreenName = i.ScreenName, .Scale = i.Scale}))
        End Function

        ' Fuer die Sprache gibt es KEINE Eigenschaft je Sprache mehr. Die Auswahl haengt an
        ' LanguageOptions; eine solche Liste haette bei jeder neuen Sprache ergaenzt werden
        ' muessen und waere still unvollstaendig geblieben.

        Public ReadOnly Property IsStartupGalleryMode As Boolean
            Get
                Return _startupImageMode = "Gallery"
            End Get
        End Property

        Public ReadOnly Property IsStartupViewerMode As Boolean
            Get
                Return _startupImageMode = "Viewer"
            End Get
        End Property

        ''' <summary>Womit ein Bild aus der Galerie geoeffnet wird: Doppelklick UND Eingabetaste.
        ''' Videos gehen unabhaengig davon in den Betrachter, der Editor kann sie nicht.</summary>
        Public Property GalleryOpenTarget As String
            Get
                Return _galleryOpenTarget
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeGalleryOpenTarget(value)
                If _galleryOpenTarget = value Then Return
                Me.RaiseAndSetIfChanged(_galleryOpenTarget, value)
                Me.RaisePropertyChanged(NameOf(IsGalleryOpenViewer))
                Me.RaisePropertyChanged(NameOf(IsGalleryOpenEditor))
                ' SaveStartupSettings, nicht SaveFileBrowserSettings: nur dort wird GalleryOpenTarget
                ' auch wirklich in die Datei uebernommen. Der Knopf schaltete zwar sichtbar um, die
                ' Einstellung landete aber nie auf der Platte - der Doppelklick in der Galerie las
                ' danach weiter den alten Wert und oeffnete den Betrachter.
                SaveStartupSettings()
            End Set
        End Property

        Public ReadOnly Property IsGalleryOpenViewer As Boolean
            Get
                Return _galleryOpenTarget = "Viewer"
            End Get
        End Property

        Public ReadOnly Property IsGalleryOpenEditor As Boolean
            Get
                Return _galleryOpenTarget = "Editor"
            End Get
        End Property

        Public ReadOnly Property IsStartupEditorMode As Boolean
            Get
                Return _startupImageMode = "Editor"
            End Get
        End Property

        Public ReadOnly Property IsStartupFullscreenMode As Boolean
            Get
                Return _startupImageMode = "Fullscreen"
            End Get
        End Property

        Public ReadOnly Property IsStartupNoImageGalleryMode As Boolean
            Get
                Return _startupNoImageMode = "Gallery"
            End Get
        End Property

        Public ReadOnly Property IsStartupNoImageViewerMode As Boolean
            Get
                Return _startupNoImageMode = "Viewer"
            End Get
        End Property

        Public ReadOnly Property IsStartupNoImageEditorMode As Boolean
            Get
                Return _startupNoImageMode = "Editor"
            End Get
        End Property

        Public Property GalleryStartupFolderMode As String
            Get
                Return _galleryStartupFolderMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeGalleryStartupFolderMode(value)
                If _galleryStartupFolderMode = value Then Return
                Me.RaiseAndSetIfChanged(_galleryStartupFolderMode, value)
                RaiseGalleryStartupFolderModeProperties()
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' Ob die Zeitleiste am rechten Galerierand erscheint: "All" (an) oder "Off" (aus). Die
        ''' frueheren Werte nach Bildherkunft sind entfallen.
        Public Property GalleryTimelineMode As String
            Get
                Return _galleryTimelineMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeGalleryTimelineMode(value)
                If _galleryTimelineMode = value Then Return
                Me.RaiseAndSetIfChanged(_galleryTimelineMode, value)
                RaiseGalleryTimelineModeProperties()
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' <summary>Der Schalter selbst. Setzen schreibt den Modus, damit der bestehende Weg samt
        ''' Speichern und Zuruecknehmen unveraendert bleibt.</summary>
        Public Property GalleryTimelineEnabled As Boolean
            Get
                Return Not String.Equals(_galleryTimelineMode, "Off", StringComparison.Ordinal)
            End Get
            Set(value As Boolean)
                GalleryTimelineMode = If(value, "All", "Off")
            End Set
        End Property

        Public ReadOnly Property IsGalleryStartupPicturesFolder As Boolean
            Get
                Return _galleryStartupFolderMode = "Pictures"
            End Get
        End Property

        Public ReadOnly Property IsGalleryStartupLastFolder As Boolean
            Get
                Return _galleryStartupFolderMode = "Last"
            End Get
        End Property

        Public ReadOnly Property IsGalleryStartupCustomFolder As Boolean
            Get
                Return _galleryStartupFolderMode = "Custom"
            End Get
        End Property

        Public ReadOnly Property IsGalleryStartupImmich As Boolean
            Get
                Return _galleryStartupFolderMode = "Immich"
            End Get
        End Property

        ''' Die Immich-Startoption ergibt nur mit eingerichteter Verbindung Sinn - ohne sie
        ''' bleibt der Knopf ausgeblendet (der Start fällt ohnehin auf den Bilder-Ordner zurück).
        Public ReadOnly Property IsGalleryStartupImmichAvailable As Boolean
            Get
                Return ImmichService.IsConfigured
            End Get
        End Property

        Public ReadOnly Property IsGalleryStartupNextcloud As Boolean
            Get
                Return _galleryStartupFolderMode = "Nextcloud"
            End Get
        End Property

        ''' Wie bei Immich: die Option ergibt nur mit eingerichteter Verbindung Sinn.
        Public ReadOnly Property IsGalleryStartupNextcloudAvailable As Boolean
            Get
                Return NextcloudService.IsConfigured
            End Get
        End Property

        Public Property GalleryStartupCustomFolder As String
            Get
                Return _galleryStartupCustomFolder
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeFolderPath(value)
                If _galleryStartupCustomFolder = value Then Return
                Me.RaiseAndSetIfChanged(_galleryStartupCustomFolder, value)
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' <summary>Löschen ohne Papierkorb (dauerhaft). Wird von MainWindowViewModel.RequestDeletePaths und
        ''' vom Immich-Löschen gelesen.</summary>
        Public Property DeleteSkipTrash As Boolean
            Get
                Return _deleteSkipTrash
            End Get
            Set(value As Boolean)
                If _deleteSkipTrash = value Then Return
                Me.RaiseAndSetIfChanged(_deleteSkipTrash, value)
                SaveDeleteSettings()
            End Set
        End Property

        ''' <summary>Löschen ohne Rückfrage.</summary>
        Public Property DeleteSkipConfirmation As Boolean
            Get
                Return _deleteSkipConfirmation
            End Get
            Set(value As Boolean)
                If _deleteSkipConfirmation = value Then Return
                Me.RaiseAndSetIfChanged(_deleteSkipConfirmation, value)
                SaveDeleteSettings()
            End Set
        End Property

        Public Property ShowHiddenFolders As Boolean
            Get
                Return _showHiddenFolders
            End Get
            Set(value As Boolean)
                If _showHiddenFolders = value Then Return
                Me.RaiseAndSetIfChanged(_showHiddenFolders, value)
                FolderNode.ShowHiddenFolders = value
                SaveFileBrowserSettings()
                _mainVm?.Gallery?.LoadCurrentFolder()
                ' Die Ordnerliste des Katalogs folgt demselben Schalter.
                RebuildFolderRows()
            End Set
        End Property

        ''' <summary>Ordner, die es gerade nur im Katalog gibt (Laufwerk nicht erreichbar, ausserhalb
        ''' der Anwendung geloescht), in Baum, Ordnerkacheln und gemischten Listen zeigen und aus
        ''' dem Katalog oeffnen. Wirkt sofort: Baum und Ansicht werden neu gelesen
        ''' (GalleryViewModel.ApplyCatalogOnlyFolderSetting). Die Riegel gegen Dateiarbeit auf
        ''' einem fehlenden Laufwerk haengen nicht daran.</summary>
        Public Property GalleryShowCatalogOnlyFolders As Boolean
            Get
                Return _galleryShowCatalogOnlyFolders
            End Get
            Set(value As Boolean)
                If _galleryShowCatalogOnlyFolders = value Then Return
                Me.RaiseAndSetIfChanged(_galleryShowCatalogOnlyFolders, value)
                FolderListing.ShowCatalogOnlyFolders = value
                SaveFileBrowserSettings()
                _mainVm?.Gallery?.ApplyCatalogOnlyFolderSetting()
            End Set
        End Property

        ''' <summary>Ob Dateiarbeit einem Verweis folgen darf, der aus dem Benutzerordner
        ''' hinausfuehrt. Betrifft NUR Kopieren, Verschieben, Umbenennen und Loeschen - Ansehen
        ''' und Bearbeiten gehen ohnehin ueberall.</summary>
        Public Property FollowLinkedFolders As Boolean
            Get
                Return _followLinkedFolders
            End Get
            Set(value As Boolean)
                If _followLinkedFolders = value Then Return
                Me.RaiseAndSetIfChanged(_followLinkedFolders, value)
                FileOperationPolicy.FollowLinkedFolders = value
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' <summary>Dateiarbeit auch ausserhalb des Benutzerordners; Systemordner bleiben gesperrt
        ''' (siehe FileOperationPolicy.AllowOutsidePersonalFolder).</summary>
        Public Property AllowFileOperationsOutsideHome As Boolean
            Get
                Return _allowFileOperationsOutsideHome
            End Get
            Set(value As Boolean)
                If _allowFileOperationsOutsideHome = value Then Return
                Me.RaiseAndSetIfChanged(_allowFileOperationsOutsideHome, value)
                FileOperationPolicy.AllowOutsidePersonalFolder = value
                _mainVm?.Gallery?.RefreshFileOperationFlags()
                SaveFileBrowserSettings()
            End Set
        End Property

        Public Property GalleryShowFolders As Boolean
            Get
                Return _galleryShowFolders
            End Get
            Set(value As Boolean)
                If _galleryShowFolders = value Then Return
                Me.RaiseAndSetIfChanged(_galleryShowFolders, value)
                If _mainVm?.Gallery IsNot Nothing Then
                    _mainVm.Gallery.ShowFolders = value
                End If
                SaveFileBrowserSettings()
            End Set
        End Property

        Public Property GalleryShowFolderThumbnails As Boolean
            Get
                Return _galleryShowFolderThumbnails
            End Get
            Set(value As Boolean)
                If _galleryShowFolderThumbnails = value Then Return
                Me.RaiseAndSetIfChanged(_galleryShowFolderThumbnails, value)
                If _mainVm?.Gallery IsNot Nothing Then
                    _mainVm.Gallery.ShowFolderThumbnails = value
                End If
                SaveFileBrowserSettings()
            End Set
        End Property

        Public Property GalleryShowParentFolder As Boolean
            Get
                Return _galleryShowParentFolder
            End Get
            Set(value As Boolean)
                If _galleryShowParentFolder = value Then Return
                Me.RaiseAndSetIfChanged(_galleryShowParentFolder, value)
                If _mainVm?.Gallery IsNot Nothing Then
                    _mainVm.Gallery.ShowParentFolder = value
                End If
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' <summary>Serien und RAW+JPEG-Paare in der Galerie als Stapel. Ab Werk aus.</summary>
        Public Property GalleryStacks As Boolean
            Get
                Return _galleryStacks
            End Get
            Set(value As Boolean)
                If _galleryStacks = value Then Return
                Me.RaiseAndSetIfChanged(_galleryStacks, value)
                If _mainVm?.Gallery IsNot Nothing Then _mainVm.Gallery.StacksEnabled = value
                SaveFileBrowserSettings()
            End Set
        End Property

        ''' <summary>Die Galerie zeigt zu einem Ordner auch die Bilder aus allen Unterordnern.
        ''' Ab Werk aus. Derselbe Stand wie der Schalter in der Fusszeile der Galerie.</summary>
        Public Property GalleryIncludeSubfolders As Boolean
            Get
                Return _galleryIncludeSubfolders
            End Get
            Set(value As Boolean)
                If _galleryIncludeSubfolders = value Then Return
                Me.RaiseAndSetIfChanged(_galleryIncludeSubfolders, value)
                If _mainVm?.Gallery IsNot Nothing Then _mainVm.Gallery.IncludeSubfolders = value
                SaveFileBrowserSettings()
            End Set
        End Property

        Public Property GalleryViewMode As String
            Get
                Return _galleryViewMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeGalleryViewMode(value)
                If _galleryViewMode = value Then Return
                Me.RaiseAndSetIfChanged(_galleryViewMode, value)
                RaiseGalleryViewModeProperties()
                If _mainVm?.Gallery IsNot Nothing Then
                    _mainVm.Gallery.ViewMode = value
                End If
                SaveFileBrowserSettings()
            End Set
        End Property

        Public ReadOnly Property IsGalleryViewModeGrid As Boolean
            Get
                Return _galleryViewMode = "Grid"
            End Get
        End Property

        Public ReadOnly Property IsGalleryViewModeList As Boolean
            Get
                Return _galleryViewMode = "List"
            End Get
        End Property

        Public ReadOnly Property IsGalleryViewModeGroup As Boolean
            Get
                Return _galleryViewMode = "Group"
            End Get
        End Property

        Public ReadOnly Property IsGalleryViewModeWall As Boolean
            Get
                Return _galleryViewMode = "Wall"
            End Get
        End Property

        ' Wird von der Galerie gerufen, wenn die Ansichtsart ueber ihre eigene Werkzeugleiste
        ' gewechselt wird - so zeigt der Einstellungsdialog denselben Stand, ohne dass der Wert
        ' zwischen beiden hin und her geschoben wird.
        Public Sub SyncGalleryViewMode(value As String)
            value = AppSettingsService.NormalizeGalleryViewMode(value)
            If _galleryViewMode = value Then Return
            Me.RaiseAndSetIfChanged(_galleryViewMode, value)
            RaiseGalleryViewModeProperties()
        End Sub

        ' Wird von der Galerie gerufen, wenn die Stapel ueber den Schalter in ihrer Fusszeile
        ' umgelegt werden. Gespeichert hat die Galerie schon, hier wird nur der Stand nachgezogen.
        Public Sub SyncGalleryStacks(value As Boolean)
            If _galleryStacks = value Then Return
            _galleryStacks = value
            Me.RaisePropertyChanged(NameOf(GalleryStacks))
        End Sub

        ' Wird von der Galerie gerufen, wenn die Unterordner ueber den Schalter in ihrer Fusszeile
        ' umgelegt werden. Gespeichert hat die Galerie schon, hier wird nur der Stand nachgezogen.
        ' Auch in der Vergleichsgrundlage: sonst hielte das naechste Schreiben einer anderen
        ' Einstellung den Schalter fuer hier geaendert und schriebe ihn ohne den Merker der
        ' Sortierung (AppSettings.GalleryFolderSortScope) ueber den Stand einer zweiten Instanz.
        Public Sub SyncGalleryIncludeSubfolders(value As Boolean)
            SyncLock _knownSettings
                _knownSettings.GalleryIncludeSubfolders = value
            End SyncLock
            If _galleryIncludeSubfolders = value Then Return
            _galleryIncludeSubfolders = value
            Me.RaisePropertyChanged(NameOf(GalleryIncludeSubfolders))
        End Sub

        Private Sub RaiseGalleryViewModeProperties()
            Me.RaisePropertyChanged(NameOf(IsGalleryViewModeGrid))
            Me.RaisePropertyChanged(NameOf(IsGalleryViewModeList))
            Me.RaisePropertyChanged(NameOf(IsGalleryViewModeGroup))
            Me.RaisePropertyChanged(NameOf(IsGalleryViewModeWall))
        End Sub

        Public Property ViewerShowFilmstrip As Boolean
            Get
                Return _viewerShowFilmstrip
            End Get
            Set(value As Boolean)
                If _viewerShowFilmstrip = value Then Return
                Me.RaiseAndSetIfChanged(_viewerShowFilmstrip, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Sterne, Favorit und Farbetikett direkt auf den kleinen Filmstrip-Kacheln.
        ''' Standardmäßig aus, weil die Vorschaufläche dort wichtiger ist als Metadaten.</summary>
        Public Property FilmstripItemBadgesVisible As Boolean
            Get
                Return _filmstripItemBadgesVisible
            End Get
            Set(value As Boolean)
                If _filmstripItemBadgesVisible = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripItemBadgesVisible, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Die Pillen für behalten und verworfen oben auf den Kacheln des Filmstreifens,
        ''' wie an der Galeriekachel. Standardmäßig an. Derselbe Weg wie bei den anderen
        ''' Filmstreifen-Einstellungen: der Setter meldet über RefreshLayoutBindings die gelesene
        ''' Eigenschaft allen drei Ansichten neu.</summary>
        Public Property FilmstripPickBadge As Boolean
            Get
                Return _filmstripPickBadge
            End Get
            Set(value As Boolean)
                If _filmstripPickBadge = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripPickBadge, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Das Zeichen "bearbeitet" der Galeriekachel auch auf den Kacheln des
        ''' Filmstreifens. Standardmäßig aus, wie die Markierungen.</summary>
        Public Property FilmstripEditedBadgeVisible As Boolean
            Get
                Return _filmstripEditedBadgeVisible
            End Get
            Set(value As Boolean)
                If _filmstripEditedBadgeVisible = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripEditedBadgeVisible, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Das gewählte Bild steht im Filmstreifen immer in der Mitte, der Streifen läuft
        ''' darunter weiter. Standardmäßig aus.</summary>
        Public Property FilmstripKeepSelectionCentered As Boolean
            Get
                Return _filmstripKeepSelectionCentered
            End Get
            Set(value As Boolean)
                If _filmstripKeepSelectionCentered = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripKeepSelectionCentered, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Runde Ecken und ruhender Rahmen an den Kacheln der GALERIE, in allen vier
        ''' Ansichten. Aus heisst eckig und ohne Rahmen; der Akzentrahmen der Auswahl bleibt, wird
        ''' aber ebenfalls eckig.</summary>
        Public Property GalleryTileFrame As Boolean
            Get
                Return _galleryTileFrame
            End Get
            Set(value As Boolean)
                If _galleryTileFrame = value Then Return
                Me.RaiseAndSetIfChanged(_galleryTileFrame, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Im Raster der Galerie das ganze Bild in der Kachel zeigen, hochkant oder quer,
        ''' statt es auf die Kachelflaeche zuzuschneiden (GalleryViewModel.TileImageStretch). Die
        ''' Fotowand zeigt es ohnehin ganz.</summary>
        Public Property GalleryTilesKeepAspect As Boolean
            Get
                Return _galleryTilesKeepAspect
            End Get
            Set(value As Boolean)
                If _galleryTilesKeepAspect = value Then Return
                Me.RaiseAndSetIfChanged(_galleryTilesKeepAspect, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>In der Fotowand alle Aufsaetze der Kachel erst beim Ueberfahren zeigen, auch
        ''' die, die fuer die Galerie auf "immer anzeigen" stehen. Raster, Liste und Gruppen
        ''' bleiben davon unberuehrt.</summary>
        Public Property GalleryWallBadgesOnHover As Boolean
            Get
                Return _galleryWallBadgesOnHover
            End Get
            Set(value As Boolean)
                If _galleryWallBadgesOnHover = value Then Return
                Me.RaiseAndSetIfChanged(_galleryWallBadgesOnHover, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ' ZEICHEN AUF DER KACHEL: je Zeichen "Always", "Hover" oder "Never" (Services.TileMarks).
        Public ReadOnly Property GalleryRatingStarsVisibility As String
            Get
                Return _tileMarks(TileMarks.RatingStars)
            End Get
        End Property

        Public ReadOnly Property GalleryFavoriteButtonVisibility As String
            Get
                Return _tileMarks(TileMarks.FavoriteButton)
            End Get
        End Property

        Public ReadOnly Property GalleryQuickActionsVisibility As String
            Get
                Return _tileMarks(TileMarks.QuickActions)
            End Get
        End Property

        Public ReadOnly Property GalleryDeleteButtonVisibility As String
            Get
                Return _tileMarks(TileMarks.DeleteButton)
            End Get
        End Property

        Public ReadOnly Property GalleryMetadataBadgesVisibility As String
            Get
                Return _tileMarks(TileMarks.MetadataBadges)
            End Get
        End Property

        Public ReadOnly Property GalleryEditedBadgeVisibility As String
            Get
                Return _tileMarks(TileMarks.EditedBadge)
            End Get
        End Property

        Public ReadOnly Property GalleryPickBadgeVisibility As String
            Get
                Return _tileMarks(TileMarks.PickBadge)
            End Get
        End Property

        ''' <summary>Setzt die Stufe eines Zeichens; der Parameter nennt beides, etwa
        ''' "RatingStars:Never".</summary>
        Friend Sub SetTileMark(choice As String)
            Dim parts = If(choice, "").Split(":"c)
            If parts.Length <> 2 OrElse Not _tileMarks.ContainsKey(parts(0)) Then Return
            If parts(1) <> TileMarks.Always AndAlso parts(1) <> TileMarks.Hover AndAlso parts(1) <> TileMarks.Never Then Return
            Dim levels As New Dictionary(Of String, String)(_tileMarks, StringComparer.Ordinal)
            levels(parts(0)) = parts(1)
            ApplyTileMarks(levels)
        End Sub

        ''' <summary>Uebernimmt einen ganzen Satz Stufen, auch beim Verwerfen und beim Zuruecksetzen,
        ''' und gibt ihn an die Galerie weiter.</summary>
        Private Sub ApplyTileMarks(levels As Dictionary(Of String, String))
            If TileMarks.All.All(Function(mark) _tileMarks(mark) = levels(mark)) Then Return
            _tileMarks = New Dictionary(Of String, String)(levels, StringComparer.Ordinal)
            Me.RaisePropertyChanged(NameOf(GalleryRatingStarsVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryFavoriteButtonVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryQuickActionsVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryDeleteButtonVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryMetadataBadgesVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryEditedBadgeVisibility))
            Me.RaisePropertyChanged(NameOf(GalleryPickBadgeVisibility))
            _mainVm?.Gallery?.ApplyTileMarks(_tileMarks)
            SaveFileBrowserSettings()
        End Sub

        ''' <summary>Die Auswahllisten fuer die Angaben unter einer Kachel: drei Zeilen, je eine
        ''' Auswahl links und rechts, so angeordnet wie unter der Kachel.</summary>
        Public ReadOnly Property TileCaptionRows As New ObservableCollection(Of TileCaptionRow)()

        ''' <summary>Baut Auswahl und Zeilen neu auf, mit uebersetzten Namen. Die Namen stecken in
        ''' DATEN; der Sprach-Baumlauf erreicht sie nicht, deshalb auch nach einem Sprachwechsel.</summary>
        Private Sub BuildTileCaptionSlots()
            Dim options = TileCaptionSettings.AllFields.
                Select(Function(f) New TileCaptionOption With {.Field = f, .Name = TileCaptionFieldLabel(f)}).
                ToList()
            Dim left = TileCaptionSettings.Parse(_galleryTileCaptionLeft)
            Dim right = TileCaptionSettings.Parse(_galleryTileCaptionRight)
            TileCaptionRows.Clear()
            For i = 0 To TileCaptionSettings.RowCount - 1
                TileCaptionRows.Add(New TileCaptionRow With {
                    .Left = New TileCaptionSlot(options, left(i), AddressOf ApplyTileCaptionSlots),
                    .Right = New TileCaptionSlot(options, right(i), AddressOf ApplyTileCaptionSlots)})
            Next
        End Sub

        Private Function ShownTileCaptionLeft() As String
            Return TileCaptionSettings.Format(TileCaptionRows.Select(Function(r) r.Left.Field))
        End Function

        Private Function ShownTileCaptionRight() As String
            Return TileCaptionSettings.Format(TileCaptionRows.Select(Function(r) r.Right.Field))
        End Function

        Private Sub ApplyTileCaptionSlots()
            SetGalleryTileCaption(ShownTileCaptionLeft(), ShownTileCaptionRight())
        End Sub

        ''' <summary>Setzt beide Seiten, laesst die Kacheln neu zeichnen und speichert. Kommt der
        ''' Wert nicht aus den Auswahllisten selbst (Abbrechen, Werkseinstellung), werden die neu
        ''' aufgebaut, damit sie den Stand zeigen.</summary>
        Private Sub SetGalleryTileCaption(left As String, right As String)
            left = TileCaptionSettings.Format(TileCaptionSettings.Parse(left))
            right = TileCaptionSettings.Format(TileCaptionSettings.Parse(right))
            If left = _galleryTileCaptionLeft AndAlso right = _galleryTileCaptionRight Then Return
            _galleryTileCaptionLeft = left
            _galleryTileCaptionRight = right
            If ShownTileCaptionLeft() <> left OrElse ShownTileCaptionRight() <> right Then BuildTileCaptionSlots()
            TileCaptionSettings.Apply(left, right)
            SaveFileBrowserSettings()
        End Sub

        ''' <summary>Die Namen der Angaben, wortgleich mit denen der Info-Leiste und der Sortierung,
        ''' damit man im Dialog wiederfindet, was man dort sieht. "Erstellt (Datei)" und "Geaendert
        ''' (Datei)" wie in der Sortierung: unter der Kachel steht kein Wort davor, das sie vom
        ''' Aufnahmedatum unterschiede.</summary>
        Private Shared Function TileCaptionFieldLabel(field As TileCaptionField) As String
            Select Case field
                Case TileCaptionField.DateTaken : Return LocalizationService.T("Aufnahmedatum")
                Case TileCaptionField.FileModified : Return LocalizationService.T("Geändert (Datei)")
                Case TileCaptionField.FileCreated : Return LocalizationService.T("Erstellt (Datei)")
                Case TileCaptionField.Dimensions : Return LocalizationService.T("Abmessungen")
                Case TileCaptionField.Megapixels : Return LocalizationService.T("Megapixel")
                Case TileCaptionField.FileSize : Return LocalizationService.T("Dateigröße")
                Case TileCaptionField.FileType : Return LocalizationService.T("Dateityp")
                Case TileCaptionField.Camera : Return LocalizationService.T("Kamera")
                Case TileCaptionField.Lens : Return LocalizationService.T("Objektiv")
                Case TileCaptionField.FocalLength : Return LocalizationService.T("Brennweite")
                Case TileCaptionField.Aperture : Return LocalizationService.T("Blende")
                Case TileCaptionField.ShutterSpeed : Return LocalizationService.T("Belichtungszeit")
                Case TileCaptionField.Iso : Return "ISO"
                Case TileCaptionField.Place : Return LocalizationService.T("Ort")
                Case Else : Return LocalizationService.T("Keine")
            End Select
        End Function

        ''' <summary>Ob „Speichern unter" die geschriebene Datei in den Editor holt. Ab Werk aus: die
        ''' Arbeit geht am Ausgangsbild weiter. Auf dieselbe Datei zu speichern laedt sie weiterhin
        ''' immer neu - dort sind die Regler danach in den Bildpunkten.</summary>
        Public Property EditorSaveAsOpensTarget As Boolean
            Get
                Return _editorSaveAsOpensTarget
            End Get
            Set(value As Boolean)
                If _editorSaveAsOpensTarget = value Then Return
                Me.RaiseAndSetIfChanged(_editorSaveAsOpensTarget, value)
                SaveEditorBehaviourSettings()
            End Set
        End Property

        ''' <summary>Beim Verlassen eines Bildes ohne Rueckfrage speichern. Ab Werk aus: ein Regler ist
        ''' schnell versehentlich bewegt, und ohne Frage merkte man das erst an der gespeicherten
        ''' Datei.</summary>
        Public Property EditorAutoSaveOnLeave As Boolean
            Get
                Return _editorAutoSaveOnLeave
            End Get
            Set(value As Boolean)
                If _editorAutoSaveOnLeave = value Then Return
                Me.RaiseAndSetIfChanged(_editorAutoSaveOnLeave, value)
                SaveEditorBehaviourSettings()
            End Set
        End Property

        ''' <summary>"Speichern" bei JPEG, PNG und WebP legt die Bearbeitung neben das Bild, statt die
        ''' Datei zu ueberschreiben (AppSettings.SaveEditsBesideOriginal). Ein offenes Bild im Editor
        ''' muss das sofort mitbekommen: der Speichern-Knopf geht dann einen anderen Weg.</summary>
        Public Property SaveEditsBesideOriginal As Boolean
            Get
                Return _saveEditsBesideOriginal
            End Get
            Set(value As Boolean)
                If _saveEditsBesideOriginal = value Then Return
                Me.RaiseAndSetIfChanged(_saveEditsBesideOriginal, value)
                SaveEditorBehaviourSettings()
                _mainVm?.Editor?.RefreshImmichSaveState()
            End Set
        End Property

        ''' <summary>Abstand zwischen zwei Kacheln der Galerie, in allen Kachelansichten. Die Liste
        ''' bleibt aussen vor - eine Zeile ist keine Kachel.</summary>
        Public Property GalleryTileGap As Integer
            Get
                Return _galleryTileGap
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeGalleryTileGap(value)
                If _galleryTileGap = value Then Return
                Me.RaiseAndSetIfChanged(_galleryTileGap, value)
                ' NUR HIER, nicht ueber RefreshLayoutBindings: der Aufruf baut die Kacheltabelle der
                ' Fotowand neu, und das gehoert an DIESE Einstellung und an keine andere.
                _mainVm?.Gallery?.RefreshTileSpacing()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Dasselbe fuer die Kacheln des FILMSTREIFENS in Betrachter und Editor. Eigener
        ''' Schalter, weil der Filmstreifen ein Band dicht an dicht ist und die Galerie eine Flaeche
        ''' mit Abstand - was dort ruhig wirkt, kann hier unruhig sein.</summary>
        Public Property FilmstripTileFrame As Boolean
            Get
                Return _filmstripTileFrame
            End Get
            Set(value As Boolean)
                If _filmstripTileFrame = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripTileFrame, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Abstand zwischen zwei Kacheln des Filmstreifens, wie GalleryTileGap fuer die
        ''' Galerie. Geht ueber RefreshLayoutBindings: anders als in der Fotowand haengt hier keine
        ''' Tabelle daran, die neu gebaut werden muesste.</summary>
        Public Property FilmstripTileGap As Integer
            Get
                Return _filmstripTileGap
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeFilmstripTileGap(value)
                If _filmstripTileGap = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripTileGap, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Kacheln des Filmstreifens im Seitenverhaeltnis des Bildes: gleiche Hoehe,
        ''' hochkant schmal, quer breit. Aus stehen alle gleich breit und werden zugeschnitten.
        ''' Die Breite rechnet Converters.FilmstripTileWidthConverter.</summary>
        Public Property FilmstripTilesKeepAspect As Boolean
            Get
                Return _filmstripTilesKeepAspect
            End Get
            Set(value As Boolean)
                If _filmstripTilesKeepAspect = value Then Return
                Me.RaiseAndSetIfChanged(_filmstripTilesKeepAspect, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Fusszeile je Bereich. Getrennt, weil sie in jedem Bereich etwas anderes traegt:
        ''' in der Galerie Auswahl und Zaehler, im Betrachter zusaetzlich Filmstreifen und Zoom, im
        ''' Editor die Werkzeugangaben. Wer sie im Betrachter loswerden will, braucht sie in der
        ''' Galerie womoeglich weiter.</summary>
        Public Property GalleryShowFooter As Boolean
            Get
                Return _galleryShowFooter
            End Get
            Set(value As Boolean)
                If _galleryShowFooter = value Then Return
                Me.RaiseAndSetIfChanged(_galleryShowFooter, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property ViewerShowFooter As Boolean
            Get
                Return _viewerShowFooter
            End Get
            Set(value As Boolean)
                If _viewerShowFooter = value Then Return
                Me.RaiseAndSetIfChanged(_viewerShowFooter, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property EditorShowFooter As Boolean
            Get
                Return _editorShowFooter
            End Get
            Set(value As Boolean)
                If _editorShowFooter = value Then Return
                Me.RaiseAndSetIfChanged(_editorShowFooter, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property ViewerSlideshowIntervalSeconds As Integer
            Get
                Return _viewerSlideshowIntervalSeconds
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeViewerSlideshowIntervalSeconds(value)
                If _viewerSlideshowIntervalSeconds = value Then Return
                Me.RaiseAndSetIfChanged(_viewerSlideshowIntervalSeconds, value)
                ' Die Bedienleiste des Vollbilds zeigt die Pause an.
                _mainVm?.Viewer?.RaiseSlideshowIntervalChanged()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property ViewerSlideshowShuffle As Boolean
            Get
                Return _viewerSlideshowShuffle
            End Get
            Set(value As Boolean)
                If _viewerSlideshowShuffle = value Then Return
                Me.RaiseAndSetIfChanged(_viewerSlideshowShuffle, value)
                ' Der Schalter in der Bedienleiste des Vollbilds zeigt denselben Wert.
                _mainVm?.Viewer?.RaisePropertyChanged(NameOf(ViewerViewModel.IsSlideshowShuffle))
                SaveLayoutSettings()
            End Set
        End Property

        Public Property ViewerAdvanceAfterRating As Boolean
            Get
                Return _viewerAdvanceAfterRating
            End Get
            Set(value As Boolean)
                If _viewerAdvanceAfterRating = value Then Return
                Me.RaiseAndSetIfChanged(_viewerAdvanceAfterRating, value)
                SaveLayoutSettings()
            End Set
        End Property

        Public Property EditorShowFilmstrip As Boolean
            Get
                Return _editorShowFilmstrip
            End Get
            Set(value As Boolean)
                If _editorShowFilmstrip = value Then Return
                Me.RaiseAndSetIfChanged(_editorShowFilmstrip, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Seite des Filmstreifens im Betrachter: "Bottom", "Top", "Left" oder "Right".
        ''' Betrachter und Editor getrennt, weil der Editor links und rechts schon Werkzeugleiste und
        ''' Panels traegt.</summary>
        Public Property ViewerFilmstripPosition As String
            Get
                Return _viewerFilmstripPosition
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeFilmstripPosition(value)
                If _viewerFilmstripPosition = value Then Return
                Me.RaiseAndSetIfChanged(_viewerFilmstripPosition, value)
                Me.RaisePropertyChanged(NameOf(IsViewerFilmstripBottom))
                Me.RaisePropertyChanged(NameOf(IsViewerFilmstripTop))
                Me.RaisePropertyChanged(NameOf(IsViewerFilmstripLeft))
                Me.RaisePropertyChanged(NameOf(IsViewerFilmstripRight))
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsViewerFilmstripBottom As Boolean
            Get
                Return _viewerFilmstripPosition = "Bottom"
            End Get
        End Property

        Public ReadOnly Property IsViewerFilmstripTop As Boolean
            Get
                Return _viewerFilmstripPosition = "Top"
            End Get
        End Property

        Public ReadOnly Property IsViewerFilmstripLeft As Boolean
            Get
                Return _viewerFilmstripPosition = "Left"
            End Get
        End Property

        Public ReadOnly Property IsViewerFilmstripRight As Boolean
            Get
                Return _viewerFilmstripPosition = "Right"
            End Get
        End Property

        Public Property EditorFilmstripPosition As String
            Get
                Return _editorFilmstripPosition
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeFilmstripPosition(value)
                If _editorFilmstripPosition = value Then Return
                Me.RaiseAndSetIfChanged(_editorFilmstripPosition, value)
                Me.RaisePropertyChanged(NameOf(IsEditorFilmstripBottom))
                Me.RaisePropertyChanged(NameOf(IsEditorFilmstripTop))
                Me.RaisePropertyChanged(NameOf(IsEditorFilmstripLeft))
                Me.RaisePropertyChanged(NameOf(IsEditorFilmstripRight))
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsEditorFilmstripBottom As Boolean
            Get
                Return _editorFilmstripPosition = "Bottom"
            End Get
        End Property

        Public ReadOnly Property IsEditorFilmstripTop As Boolean
            Get
                Return _editorFilmstripPosition = "Top"
            End Get
        End Property

        Public ReadOnly Property IsEditorFilmstripLeft As Boolean
            Get
                Return _editorFilmstripPosition = "Left"
            End Get
        End Property

        Public ReadOnly Property IsEditorFilmstripRight As Boolean
            Get
                Return _editorFilmstripPosition = "Right"
            End Get
        End Property

        ''' <summary>Seite des Filmstreifens im Vollbild und in der Diashow. Eigene Einstellung, weil
        ''' der Streifen dort ueber dem Bild liegt und erst ueber den Rand oder den Knopf der
        ''' Bedienleiste erscheint.</summary>
        Public Property FullscreenFilmstripPosition As String
            Get
                Return _fullscreenFilmstripPosition
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeFilmstripPosition(value)
                If _fullscreenFilmstripPosition = value Then Return
                Me.RaiseAndSetIfChanged(_fullscreenFilmstripPosition, value)
                Me.RaisePropertyChanged(NameOf(IsFullscreenFilmstripBottom))
                Me.RaisePropertyChanged(NameOf(IsFullscreenFilmstripTop))
                Me.RaisePropertyChanged(NameOf(IsFullscreenFilmstripLeft))
                Me.RaisePropertyChanged(NameOf(IsFullscreenFilmstripRight))
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsFullscreenFilmstripBottom As Boolean
            Get
                Return _fullscreenFilmstripPosition = "Bottom"
            End Get
        End Property

        Public ReadOnly Property IsFullscreenFilmstripTop As Boolean
            Get
                Return _fullscreenFilmstripPosition = "Top"
            End Get
        End Property

        Public ReadOnly Property IsFullscreenFilmstripLeft As Boolean
            Get
                Return _fullscreenFilmstripPosition = "Left"
            End Get
        End Property

        Public ReadOnly Property IsFullscreenFilmstripRight As Boolean
            Get
                Return _fullscreenFilmstripPosition = "Right"
            End Get
        End Property

        ''' Kantenlänge einer Rasterzelle im Editor, in Bildpixeln.
        Public Property EditorGridSize As Integer
            Get
                Return _editorGridSize
            End Get
            Set(value As Integer)
                value = AppSettingsService.NormalizeEditorGridSize(value)
                If _editorGridSize = value Then Return
                Me.RaiseAndSetIfChanged(_editorGridSize, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property EditorShowRulers As Boolean
            Get
                Return _editorShowRulers
            End Get
            Set(value As Boolean)
                If _editorShowRulers = value Then Return
                Me.RaiseAndSetIfChanged(_editorShowRulers, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property EditorShowGrid As Boolean
            Get
                Return _editorShowGrid
            End Get
            Set(value As Boolean)
                If _editorShowGrid = value Then Return
                Me.RaiseAndSetIfChanged(_editorShowGrid, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property EditorInfoSidebarExpanded As Boolean
            Get
                Return _editorInfoSidebarExpanded
            End Get
            Set(value As Boolean)
                If _editorInfoSidebarExpanded = value Then Return
                Me.RaiseAndSetIfChanged(_editorInfoSidebarExpanded, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Analysebild in der Infoleiste. Beide Orte sind unabhaengig; sind beide aus,
        ''' wird es auch nicht mehr gerechnet.</summary>
        Public Property ScopeInInfoSidebar As Boolean
            Get
                Return _scopeInInfoSidebar
            End Get
            Set(value As Boolean)
                If _scopeInInfoSidebar = value Then Return
                Me.RaiseAndSetIfChanged(_scopeInInfoSidebar, value)
                SaveScopePlacement()
            End Set
        End Property

        ''' <summary>Analysebild zusaetzlich in den Anpassungspanels des Editors.</summary>
        Public Property ScopeInAdjustmentPanels As Boolean
            Get
                Return _scopeInAdjustmentPanels
            End Get
            Set(value As Boolean)
                If _scopeInAdjustmentPanels = value Then Return
                Me.RaiseAndSetIfChanged(_scopeInAdjustmentPanels, value)
                SaveScopePlacement()
            End Set
        End Property

        ''' <summary>Den Ort des Analysebildes speichern und anwenden. Geschrieben wird nur der
        ''' umgelegte Schalter, der andere kann inzwischen woanders umgestellt worden sein.</summary>
        Private Sub SaveScopePlacement()
            UpdateChangedSettings(Sub(s)
                                      s.ScopeInInfoSidebar = _scopeInInfoSidebar
                                      s.ScopeInAdjustmentPanels = _scopeInAdjustmentPanels
                                  End Sub)
            ScopeSelectionViewModel.ApplyPlacement(_scopeInInfoSidebar, _scopeInAdjustmentPanels)
            _mainVm?.RefreshScopePlacement()
        End Sub

        Public Property EditorLayersPanelExpanded As Boolean
            Get
                Return _editorLayersPanelExpanded
            End Get
            Set(value As Boolean)
                If _editorLayersPanelExpanded = value Then Return
                Me.RaiseAndSetIfChanged(_editorLayersPanelExpanded, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Zeigen die Zeilen des Ebenenpanels eine Miniatur ihres Inhalts? Aus heisst:
        ''' wieder das Typsymbol des Werkzeugs, wie vor den Miniaturen.</summary>
        Public Property EditorLayerThumbnails As Boolean
            Get
                Return _editorLayerThumbnails
            End Get
            Set(value As Boolean)
                If _editorLayerThumbnails = value Then Return
                Me.RaiseAndSetIfChanged(_editorLayerThumbnails, value)
                AppSettingsService.SaveEditorLayerThumbnails(value)
                _mainVm?.RefreshLayoutBindings()
            End Set
        End Property

        ''' <summary>Werkzeugleiste des Editors eingeklappt (nur Symbole). Gemerkter Bedienzustand wie
        ''' Info-Leiste/Ebenen-Panel, umgeschaltet ueber den Knopf in der Fusszeile; der Dialog setzt
        ''' ihn ueber den Modus "Nur Symbole" bzw. "Mit Text" (EditorToolSelectorMode).</summary>
        Public Property EditorToolSidebarCollapsed As Boolean
            Get
                Return _editorToolSidebarCollapsed
            End Get
            Set(value As Boolean)
                If _editorToolSidebarCollapsed = value Then Return
                Me.RaiseAndSetIfChanged(_editorToolSidebarCollapsed, value)
                RaiseToolSelectorModeChanged()
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Die Werkzeugleiste klappt unter dem Zeiger automatisch auf. Ab Werk aus.</summary>
        Public Property EditorToolSelectorAuto As Boolean
            Get
                Return _editorToolSelectorAuto
            End Get
            Set(value As Boolean)
                If _editorToolSelectorAuto = value Then Return
                Me.RaiseAndSetIfChanged(_editorToolSelectorAuto, value)
                RaiseToolSelectorModeChanged()
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Wie der Editor seine Werkzeugleiste zeigt: automatisch, nur Symbole oder immer mit
        ''' Text. NUR EINE SICHT auf zwei gespeicherte Werte, den Klappzustand des Knopfes und die
        ''' Automatik; gespeichert wird der Modus selbst nicht. So ueberlebt der gemerkte Klappzustand
        ''' jedes Update, und der Knopf in der Fusszeile bleibt der Weg, die Leiste festzulegen.
        '''
        ''' Setzen: "Auto" schaltet nur die Automatik ein und laesst den Klappzustand stehen.
        ''' "Compact" und "Expanded" schalten sie aus und setzen den Klappzustand. Ein unbekannter
        ''' Wert aendert nichts.</summary>
        Public Property EditorToolSelectorMode As String
            Get
                Return AppSettingsService.ToolSelectorModeOf(_editorToolSelectorAuto, _editorToolSidebarCollapsed)
            End Get
            Set(value As String)
                Dim mode = If(value, "").Trim()
                If String.Equals(mode, AppSettingsService.ToolSelectorModeAuto, StringComparison.OrdinalIgnoreCase) Then
                    EditorToolSelectorAuto = True
                ElseIf String.Equals(mode, AppSettingsService.ToolSelectorModeCompact, StringComparison.OrdinalIgnoreCase) Then
                    EditorToolSelectorAuto = False
                    EditorToolSidebarCollapsed = True
                ElseIf String.Equals(mode, AppSettingsService.ToolSelectorModeExpanded, StringComparison.OrdinalIgnoreCase) Then
                    EditorToolSelectorAuto = False
                    EditorToolSidebarCollapsed = False
                End If
            End Set
        End Property

        Private Sub RaiseToolSelectorModeChanged()
            Me.RaisePropertyChanged(NameOf(EditorToolSelectorMode))
            Me.RaisePropertyChanged(NameOf(IsToolSelectorAuto))
            Me.RaisePropertyChanged(NameOf(IsToolSelectorCompact))
            Me.RaisePropertyChanged(NameOf(IsToolSelectorExpanded))
        End Sub

        ''' <summary>Die drei Knoepfe des Schalters leuchten nach demselben Muster wie die der
        ''' Panelseite: einer von dreien, keiner laesst sich abschalten.</summary>
        Public ReadOnly Property IsToolSelectorAuto As Boolean
            Get
                Return String.Equals(EditorToolSelectorMode, AppSettingsService.ToolSelectorModeAuto, StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property IsToolSelectorCompact As Boolean
            Get
                Return String.Equals(EditorToolSelectorMode, AppSettingsService.ToolSelectorModeCompact, StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property IsToolSelectorExpanded As Boolean
            Get
                Return String.Equals(EditorToolSelectorMode, AppSettingsService.ToolSelectorModeExpanded, StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Wo der Editor seine Werkzeugleiste hinsetzt: immer links, immer rechts, oder auf
        ''' der Seite des Anpassungspanels. Aus dem Einstellungsdialog; ein unlesbarer Wert faellt auf
        ''' die Vorgabe.
        '''
        ''' Auch das ist ein Schalter im Dialog und kein Umschalter in der Leiste selbst: ein Knopf mit
        ''' zwei Stellungen kann drei Seiten nicht darstellen. Der Wechsel laesst den ausgewaehlten
        ''' Knopf, seine Werte und den Stand des Bildlaufes unveraendert; nur ein ausstehender
        ''' Zeigerlauf wird verworfen.</summary>
        Public Property EditorToolSelectorSide As String
            Get
                Return _editorToolSelectorSide
            End Get
            Set(value As String)
                Dim normal = AppSettingsService.NormalizeToolSelectorSide(value)
                If String.Equals(_editorToolSelectorSide, normal, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_editorToolSelectorSide, normal)
                Me.RaisePropertyChanged(NameOf(IsToolSelectorSideLeft))
                Me.RaisePropertyChanged(NameOf(IsToolSelectorSideWithAdjustments))
                Me.RaisePropertyChanged(NameOf(IsToolSelectorSideRight))
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Die drei Knoepfe desselben Schalters: einer von dreien, keiner laesst sich
        ''' abschalten - dasselbe Muster wie bei der Seite des Anpassungspanels.</summary>
        Public ReadOnly Property IsToolSelectorSideLeft As Boolean
            Get
                Return String.Equals(_editorToolSelectorSide, AppSettingsService.ToolSelectorSideLeft, StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property IsToolSelectorSideWithAdjustments As Boolean
            Get
                Return String.Equals(_editorToolSelectorSide, AppSettingsService.ToolSelectorSideWithAdjustments, StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property IsToolSelectorSideRight As Boolean
            Get
                Return String.Equals(_editorToolSelectorSide, AppSettingsService.ToolSelectorSideRight, StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Zuletzt benutzte Staerke des Entrauschens. Gemerkter Bedienzustand, kein
        ''' Schalter im Dialog - gesetzt wird sie am Regler im Rauschen-Panel.</summary>
        Public Property EditorDenoiseStrength As Double
            Get
                Return _editorDenoiseStrength
            End Get
            Set(value As Double)
                Dim geklemmt = EditorViewModel.ClampDenoiseStrength(value)
                If Math.Abs(_editorDenoiseStrength - geklemmt) < 0.0001 Then Return
                Me.RaiseAndSetIfChanged(_editorDenoiseStrength, geklemmt)
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Breite des Anpassungspanels, gezogen am Rand des Panels. Gemerkter
        ''' Bedienzustand wie die eingeklappte Werkzeugleiste, kein Schalter im Dialog.
        '''
        ''' KEIN RefreshLayoutBindings: die Ansicht setzt ihre Spalte beim Ziehen selbst, und ein
        ''' Neuaufbau des Layouts mitten im Zug ruckelte sichtbar.</summary>
        Public Property EditorAdjustmentsPanelWidth As Double
            Get
                Return _editorAdjustmentsPanelWidth
            End Get
            Set(value As Double)
                Dim geklemmt = EditorViewModel.ClampAdjustmentsPanelWidth(value)
                If Math.Abs(_editorAdjustmentsPanelWidth - geklemmt) < 0.5 Then Return
                Me.RaiseAndSetIfChanged(_editorAdjustmentsPanelWidth, geklemmt)
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Seite des Anpassungspanels im Editor: links neben der Werkzeugleiste oder rechts
        ''' neben der Bühne. Ab Werk rechts.</summary>
        Public Property EditorAdjustmentsPanelOnLeft As Boolean
            Get
                Return _editorAdjustmentsPanelOnLeft
            End Get
            Set(value As Boolean)
                If _editorAdjustmentsPanelOnLeft = value Then Return
                Me.RaiseAndSetIfChanged(_editorAdjustmentsPanelOnLeft, value)
                Me.RaisePropertyChanged(NameOf(IsEditorAdjustmentsPanelRight))
                Me.RaisePropertyChanged(NameOf(IsEditorAdjustmentsPanelLeft))
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsEditorAdjustmentsPanelRight As Boolean
            Get
                Return Not _editorAdjustmentsPanelOnLeft
            End Get
        End Property

        Public ReadOnly Property IsEditorAdjustmentsPanelLeft As Boolean
            Get
                Return _editorAdjustmentsPanelOnLeft
            End Get
        End Property

        ''' <summary>Senkrechte Bildlaufleiste des Anpassungspanels immer eingeblendet statt
        ''' automatisch. Ab Werk automatisch.</summary>
        Public Property EditorAdjustmentsScrollBarAlwaysVisible As Boolean
            Get
                Return _editorAdjustmentsScrollBarAlwaysVisible
            End Get
            Set(value As Boolean)
                If _editorAdjustmentsScrollBarAlwaysVisible = value Then Return
                Me.RaiseAndSetIfChanged(_editorAdjustmentsScrollBarAlwaysVisible, value)
                Me.RaisePropertyChanged(NameOf(IsEditorAdjustmentsScrollBarAuto))
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        Public ReadOnly Property IsEditorAdjustmentsScrollBarAuto As Boolean
            Get
                Return Not _editorAdjustmentsScrollBarAlwaysVisible
            End Get
        End Property

        ''' <summary>Wechselleiste unten im Anpassungspanel: zum vorigen und naechsten
        ''' Anpassungswerkzeug. Ab Werk aus.</summary>
        Public Property EditorToolSwitcher As Boolean
            Get
                Return _editorToolSwitcher
            End Get
            Set(value As Boolean)
                If _editorToolSwitcher = value Then Return
                Me.RaiseAndSetIfChanged(_editorToolSwitcher, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Farbige Regler: Regler mit Farbbedeutung zeigen ihre Wirkung als Farbverlauf.
        ''' Ab Werk aus. Wirkt sofort auf alle Regler (RoundSlider.ColoredTracks).</summary>
        Public Property ColoredSliders As Boolean
            Get
                Return _coloredSliders
            End Get
            Set(value As Boolean)
                If _coloredSliders = value Then Return
                Me.RaiseAndSetIfChanged(_coloredSliders, value)
                Controls.RoundSlider.ColoredTracks = value
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Was die Anzeige neben der Pipette nennt (AppSettings.PickerReadout). Die
        ''' Eintraege tragen den gespeicherten Wert als Key und den UEBERSETZTEN Namen; nach einem
        ''' Sprachwechsel zieht RefreshLocalization die Namen am selben Eintrag nach.</summary>
        Public ReadOnly Property PickerReadoutOptions As New ObservableCollection(Of PickerReadoutOption)()

        Public Property PickerReadout As String
            Get
                Return _pickerReadout
            End Get
            Set(value As String)
                Dim key = AppSettingsService.NormalizePickerReadout(value)
                If String.Equals(key, _pickerReadout, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_pickerReadout, key)
                Me.RaisePropertyChanged(NameOf(SelectedPickerReadout))
                ' Der Editor liest den Wert bei jeder Bewegung der Pipette aus dem
                ' zwischengespeicherten Stand; er sieht die Wahl also sofort.
                AppSettingsService.Update(Sub(s) s.PickerReadout = key)
            End Set
        End Property
        Private _pickerReadout As String = AppSettingsService.PickerReadoutDefault

        Public Property SelectedPickerReadout As PickerReadoutOption
            Get
                Return If(PickerReadoutOptions.FirstOrDefault(
                              Function(o) String.Equals(o.Key, _pickerReadout, StringComparison.Ordinal)),
                          PickerReadoutOptions.FirstOrDefault())
            End Get
            Set(value As PickerReadoutOption)
                If value Is Nothing Then Return
                PickerReadout = value.Key
            End Set
        End Property

        ''' <summary>Baut die Auswahl oder zieht ihre Namen nach. Jeder Name steht als Literal in
        ''' T(), damit der Sammler des Pruefstands ihn findet; am selben Eintrag nachziehen statt
        ''' leeren, sonst verliert die offene Liste ihre Wahl.</summary>
        Private Sub BuildPickerReadoutOptions()
            For Each key In AppSettingsService.PickerReadoutChoices
                Dim name As String
                Select Case key
                    Case "Hex" : name = LocalizationService.T("Hex-Wert")
                    Case "Rgb" : name = LocalizationService.T("R G B einzeln")
                    Case Else : name = LocalizationService.T("Hex-Wert und R G B")
                End Select
                Dim existing = PickerReadoutOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, key, StringComparison.Ordinal))
                If existing Is Nothing Then
                    PickerReadoutOptions.Add(New PickerReadoutOption With {.Key = key, .Name = name})
                Else
                    existing.Name = name
                End If
            Next
            Me.RaisePropertyChanged(NameOf(SelectedPickerReadout))
        End Sub

        ''' <summary>Kompaktmodus der Anpassungen: ein Werkzeug "Anpassungen" statt der fuenf. Ab Werk
        ''' aus. Der Editor stellt Leiste und Werkzeug sofort um
        ''' (EditorViewModel.RefreshCompactAdjustments).</summary>
        Public Property EditorCompactAdjustments As Boolean
            Get
                Return _editorCompactAdjustments
            End Get
            Set(value As Boolean)
                If _editorCompactAdjustments = value Then Return
                Me.RaiseAndSetIfChanged(_editorCompactAdjustments, value)
                _mainVm?.Editor?.RefreshCompactAdjustments()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Klappt das Oeffnen einer Gruppe im Kompaktwerkzeug die anderen zu? Ab Werk an.
        ''' Aus: jede Gruppe klappt nur auf Klick, und das Kompaktwerkzeug merkt sich ihren Stand.
        ''' Gilt sofort, auch wenn das Werkzeug gerade offen ist.</summary>
        Public Property EditorCompactAutoCollapse As Boolean
            Get
                Return _editorCompactAutoCollapse
            End Get
            Set(value As Boolean)
                If _editorCompactAutoCollapse = value Then Return
                Me.RaiseAndSetIfChanged(_editorCompactAutoCollapse, value)
                ' Erst speichern, dann umstellen: die Ansicht liest die Regel aus den Einstellungen.
                SaveLayoutSettings()
                _mainVm?.Editor?.RefreshCompactAdjustments()
            End Set
        End Property

        ''' <summary>Reihenfolge der Bloecke im Kompaktwerkzeug (AppSettingsService.CompactGroupBlocks).
        ''' Immer vollstaendig; leer gesetzt heisst: wie im Panel. Gilt sofort, auch bei offenem
        ''' Werkzeug.</summary>
        Public Property EditorCompactGroupOrder As String
            Get
                Return _editorCompactGroupOrder
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeEditorCompactGroupOrder(value)
                If _editorCompactGroupOrder = value Then Return
                Me.RaiseAndSetIfChanged(_editorCompactGroupOrder, value)
                RebuildCompactGroupOrderItems()
                ' Erst speichern, dann umstellen: die Ansicht liest die Reihenfolge aus den Einstellungen.
                SaveLayoutSettings()
                _mainVm?.Editor?.RefreshCompactAdjustments()
            End Set
        End Property

        Public ReadOnly Property CompactGroupOrderItems As New ObservableCollection(Of CompactGroupItem)()

        ''' <summary>Die Anzeigeliste neu aufbauen, mit uebersetzten Beschriftungen (siehe
        ''' RebuildEditorToolGroupItems). Ein Block mit zwei Gruppen nennt beide.</summary>
        Private Sub RebuildCompactGroupOrderItems()
            CompactGroupOrderItems.Clear()
            Dim labels = AppSettingsService.HideableAdjustmentGroups.ToDictionary(Function(g) g.Key, Function(g) g.Bezeichnung)
            For Each id In AppSettingsService.NormalizeEditorCompactGroupOrder(_editorCompactGroupOrder).Split(","c)
                Dim block = AppSettingsService.CompactGroupBlocks.First(Function(b) b(0) = id)
                Dim label = String.Join(", ", block.Select(Function(k) LocalizationService.T(If(labels.ContainsKey(k), labels(k), k))))
                CompactGroupOrderItems.Add(New CompactGroupItem With {.Key = id, .Label = label, .IsShown = IsCompactBlockShown(block)})
            Next
        End Sub

        ''' <summary>Sichtbar, solange wenigstens eine Gruppe des Blocks nicht ausgeblendet ist.</summary>
        Private Function IsCompactBlockShown(block As String()) As Boolean
            Dim hidden = HiddenAdjustmentGroups.Split(","c).Select(Function(k) k.Trim()).ToList()
            Return block.Any(Function(k) Not hidden.Contains(k, StringComparer.OrdinalIgnoreCase))
        End Function

        ''' <summary>Das Auge einer Zeile: alle Gruppen des Blocks aus- oder einblenden, ueber dieselbe
        ''' Einstellung wie die Haken darunter. Die Haken werden nachgezogen.</summary>
        Private Sub ToggleCompactGroupVisibility(id As String)
            Dim block = AppSettingsService.CompactGroupBlocks.FirstOrDefault(Function(b) b(0) = id)
            If block Is Nothing Then Return
            Dim hidden = HiddenAdjustmentGroups.Split(","c).Select(Function(k) k.Trim()).Where(Function(k) k.Length > 0).ToList()
            If IsCompactBlockShown(block) Then
                For Each k In block
                    If Not hidden.Contains(k, StringComparer.OrdinalIgnoreCase) Then hidden.Add(k)
                Next
            Else
                hidden.RemoveAll(Function(k) block.Contains(k, StringComparer.OrdinalIgnoreCase))
            End If
            HiddenAdjustmentGroups = String.Join(",", hidden)
            For Each item In AdjustmentGroupItems
                item.SetVisible(Not hidden.Contains(item.Key, StringComparer.OrdinalIgnoreCase))
            Next
        End Sub

        ''' <summary>Die Augen der Kompakt-Liste nach der Einstellung stellen, etwa nachdem ein Haken
        ''' unter "Sichtbare Anpassungsgruppen" umgelegt wurde.</summary>
        Private Sub RefreshCompactGroupVisibility()
            For Each item In CompactGroupOrderItems
                Dim block = AppSettingsService.CompactGroupBlocks.FirstOrDefault(Function(b) b(0) = item.Key)
                If block IsNot Nothing Then item.IsShown = IsCompactBlockShown(block)
            Next
        End Sub

        ''' <param name="direction">-1 = nach oben, +1 = nach unten.</param>
        Private Sub MoveCompactGroup(id As String, direction As Integer)
            Dim ids = AppSettingsService.NormalizeEditorCompactGroupOrder(_editorCompactGroupOrder).Split(","c).ToList()
            Dim index = ids.IndexOf(id)
            If index < 0 Then Return
            Dim target = index + direction
            If target < 0 OrElse target >= ids.Count Then Return
            Dim moved = ids(index)
            ids(index) = ids(target)
            ids(target) = moved
            EditorCompactGroupOrder = String.Join(",", ids)
        End Sub

        ''' <summary>Werkzeug, das beim Betreten des Editors aktiv ist. Zur Wahl stehen die beiden
        ''' Einstiege, mit denen man tatsächlich anfängt: „Auswahl" (bisheriges Verhalten) und
        ''' „Anpassen".</summary>
        Public Property EditorStartupTool As String
            Get
                Return _editorStartupTool
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeEditorStartupTool(value)
                If _editorStartupTool = value Then Return
                Me.RaiseAndSetIfChanged(_editorStartupTool, value)
                Me.RaisePropertyChanged(NameOf(IsEditorStartupToolSelection))
                Me.RaisePropertyChanged(NameOf(IsEditorStartupToolAdjust))
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Was mit den Textebenen einer fremden Photoshop-Datei geschieht: „Ask", „Text"
        ''' oder „Image". Ab Werk wird gefragt - beide Antworten sind vertretbar, und welche man will,
        ''' hängt am Vorhaben. Wer immer dasselbe tut, stellt es hier einmal ein, statt die Frage bei
        ''' jedem Bild wegzuklicken.</summary>
        Public Property PsdTextImport As String
            Get
                Return _psdTextImport
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizePsdTextImport(value)
                If _psdTextImport = value Then Return
                Me.RaiseAndSetIfChanged(_psdTextImport, value)
                Me.RaisePropertyChanged(NameOf(IsPsdTextImportAsk))
                Me.RaisePropertyChanged(NameOf(IsPsdTextImportText))
                Me.RaisePropertyChanged(NameOf(IsPsdTextImportImage))
                AppSettingsService.SavePsdTextImport(value)
            End Set
        End Property

        Public ReadOnly Property IsPsdTextImportAsk As Boolean
            Get
                Return String.Equals(_psdTextImport, "Ask", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsPsdTextImportText As Boolean
            Get
                Return String.Equals(_psdTextImport, "Text", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsPsdTextImportImage As Boolean
            Get
                Return String.Equals(_psdTextImport, "Image", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsEditorStartupToolSelection As Boolean
            Get
                Return String.Equals(_editorStartupTool, "Selection", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property IsEditorStartupToolAdjust As Boolean
            Get
                Return String.Equals(_editorStartupTool, "Adjust", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>Reihenfolge der drei Werkzeuggruppen in der linken Editor-Leiste, von oben nach
        ''' unten - als Komma-Liste der Gruppennamen. Die Liste daneben (EditorToolGroupItems) ist
        ''' die Anzeigeform davon; geändert wird sie nur über die Verschiebe-Befehle, damit die
        ''' Reihenfolge eine vollständige Permutation bleibt.</summary>
        Public Property EditorToolGroupOrder As String
            Get
                Return _editorToolGroupOrder
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeEditorToolGroupOrder(value)
                If _editorToolGroupOrder = value Then Return
                Me.RaiseAndSetIfChanged(_editorToolGroupOrder, value)
                RebuildEditorToolGroupItems()
                SaveLayoutSettings()
                _mainVm?.Editor?.RefreshToolGroupOrder()
            End Set
        End Property

        ''' <summary>Welche Anpassungsgruppen im Editor NICHT erscheinen. Nur die Anzeige ist
        ''' betroffen: eingestellte Werte bleiben erhalten und wirken weiter.</summary>
        Public Property HiddenAdjustmentGroups As String
            Get
                Return _versteckteAnpassungsgruppen
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeHiddenAdjustmentGroups(value)
                If _versteckteAnpassungsgruppen = value Then Return
                Me.RaiseAndSetIfChanged(_versteckteAnpassungsgruppen, value)
                SaveLayoutSettings()
                _mainVm?.Editor?.RefreshHiddenAdjustmentGroups()
                RefreshCompactGroupVisibility()
            End Set
        End Property

        Public ReadOnly Property AdjustmentGroupItems As New ObservableCollection(Of AdjustmentGroupItem)()

        Private Sub BuildAdjustmentGroupItems()
            AdjustmentGroupItems.Clear()
            For Each g In AppSettingsService.HideableAdjustmentGroups
                Dim item = New AdjustmentGroupItem With {
                    .Key = g.Key,
                    .Label = LocalizationService.T(g.Bezeichnung)}
                item.SetVisible(Not HiddenAdjustmentGroups.Split(","c).Any(
                    Function(k) String.Equals(k.Trim(), g.Key, StringComparison.OrdinalIgnoreCase)))
                AddHandler item.VisibilityChanged, AddressOf ApplyAdjustmentGroups
                AdjustmentGroupItems.Add(item)
            Next
        End Sub

        Private Sub ApplyAdjustmentGroups(sender As Object, e As EventArgs)
            HiddenAdjustmentGroups = String.Join(",",
                AdjustmentGroupItems.Where(Function(i) Not i.IsVisibleEntry).Select(Function(i) i.Key))
        End Sub

        ''' <summary>Die Zeilen des Reiters "Allgemein" in der Info-Leiste, als Haken zum Anwaehlen.
        ''' Reihenfolge und Bestand kommen aus <see cref="InfoPanelRowSettings.AllRows"/> - dieselbe
        ''' Abfolge, in der die Leiste sie zeichnet.</summary>
        Public ReadOnly Property InfoPanelRowItems As New ObservableCollection(Of InfoPanelRowItem)()

        ''' <summary>Die BEREICHE der Leiste - Bewertung, Etikett, Stichwoerter. Eigene Liste, weil
        ''' sie etwas anderes sind als die Zeilen: Bedienung statt Angabe, und sie gelten auch bei
        ''' mehreren markierten Bildern.</summary>
        Public ReadOnly Property InfoPanelSectionItems As New ObservableCollection(Of InfoPanelRowItem)()

        ''' <summary>Die Aufnahmedaten hinter dem Dateinamen in der Fensterleiste, als Haken zum
        ''' Anwaehlen, in der Reihenfolge der Leiste (<see cref="WindowTitleFacts.AllRows"/>).</summary>
        Public ReadOnly Property WindowTitleFactItems As New ObservableCollection(Of InfoPanelRowItem)()

        ''' <summary>Baut die Hakenliste neu auf. Die Beschriftungen kommen ÜBERSETZT aus dem
        ''' ViewModel: der Sprach-Baumlauf sieht nur, was beim Wechsel schon im Baum steht - was eine
        ''' Liste erst danach erzeugt, bliebe deutsch.</summary>
        Private Sub BuildInfoPanelRowItems()
            InfoPanelRowItems.Clear()
            For Each row In InfoPanelRowSettings.AllRows
                InfoPanelRowItems.Add(NewInfoPanelRowItem(row))
            Next
            InfoPanelSectionItems.Clear()
            For Each row In InfoPanelRowSettings.AllSections
                InfoPanelSectionItems.Add(NewInfoPanelRowItem(row))
            Next
            WindowTitleFactItems.Clear()
            For Each row In WindowTitleFacts.AllRows
                Dim item = New InfoPanelRowItem With {
                    .Row = row,
                    .Label = InfoPanelRowLabel(row),
                    .Store = AddressOf WindowTitleFacts.SetVisible}
                item.SetVisible(WindowTitleFacts.IsVisible(row))
                WindowTitleFactItems.Add(item)
            Next
        End Sub

        Private Shared Function NewInfoPanelRowItem(row As InfoPanelRow) As InfoPanelRowItem
            Dim item = New InfoPanelRowItem With {
                .Row = row,
                .Label = InfoPanelRowLabel(row)}
            ' Ueber SetVisible und nicht ueber die Eigenschaft: die schriebe schon beim Fuellen der
            ' Liste jeden Eintrag in die Einstellungen zurueck.
            item.SetVisible(InfoPanelRowSettings.IsVisible(row))
            Return item
        End Function

        ''' <summary>Die Beschriftung einer Zeile - wortgleich mit der in der Leiste, sonst sucht
        ''' man im Dialog nach dem, was man dort gesehen hat. "ISO" bleibt "ISO": eine Abkuerzung,
        ''' die in jeder Sprache so heisst.</summary>
        Private Shared Function InfoPanelRowLabel(row As InfoPanelRow) As String
            Select Case row
                Case InfoPanelRow.DateTaken : Return LocalizationService.T("Aufnahmedatum")
                Case InfoPanelRow.Camera : Return LocalizationService.T("Kamera")
                Case InfoPanelRow.Lens : Return LocalizationService.T("Objektiv")
                Case InfoPanelRow.Aperture : Return LocalizationService.T("Blende")
                Case InfoPanelRow.ShutterSpeed : Return LocalizationService.T("Belichtungszeit")
                Case InfoPanelRow.Iso : Return "ISO"
                Case InfoPanelRow.ExposureCompensation : Return LocalizationService.T("Belichtungskorrektur")
                Case InfoPanelRow.FocalLength : Return LocalizationService.T("Brennweite")
                Case InfoPanelRow.Dimensions : Return LocalizationService.T("Abmessungen")
                Case InfoPanelRow.Megapixels : Return LocalizationService.T("Megapixel")
                Case InfoPanelRow.AspectRatio : Return LocalizationService.T("Seitenverhältnis")
                Case InfoPanelRow.ColorSpace : Return LocalizationService.T("Farbraum")
                Case InfoPanelRow.FileSize : Return LocalizationService.T("Dateigröße")
                Case InfoPanelRow.FileCreated : Return LocalizationService.T("Erstellt")
                Case InfoPanelRow.FileModified : Return LocalizationService.T("Geändert")
                Case InfoPanelRow.FolderPath : Return LocalizationService.T("Ordner")
                Case InfoPanelRow.Place : Return LocalizationService.T("Ort")
                Case InfoPanelRow.Copyright : Return LocalizationService.T("Copyright")
                Case InfoPanelRow.Title : Return LocalizationService.T("Titel")
                Case InfoPanelRow.Headline : Return LocalizationService.T("Überschrift")
                Case InfoPanelRow.Description : Return LocalizationService.T("Beschreibung")
                Case InfoPanelRow.Creator : Return LocalizationService.T("Urheber")
                Case InfoPanelRow.Credit : Return LocalizationService.T("Quellenangabe")
                ' Das Herz sitzt neben den Sternen und in derselben Zeile - ein eigener Haken dafuer
                ' liesse eine Zeile mit einem einzigen Knopf uebrig.
                Case InfoPanelRow.Rating : Return LocalizationService.T("Bewertung und Favorit")
                Case InfoPanelRow.ColorLabel : Return LocalizationService.T("Etikett")
                Case InfoPanelRow.AiTags : Return LocalizationService.T("KI-Stichwörter")
                Case Else : Return LocalizationService.T("Stichwörter")
            End Select
        End Function

        Public ReadOnly Property EditorToolGroupItems As New ObservableCollection(Of EditorToolGroupItem)()

        ''' <summary>Baut die Anzeigeliste neu auf. Die Beschriftungen kommen ÜBERSETZT aus dem
        ''' ViewModel: der Sprach-Baumlauf sieht nur den Baum, den es beim Wechsel schon gibt -
        ''' Zeilen, die eine Liste später erzeugt, blieben sonst deutsch.</summary>
        Private Sub RebuildEditorToolGroupItems()
            EditorToolGroupItems.Clear()
            For Each name In AppSettingsService.NormalizeEditorToolGroupOrder(_editorToolGroupOrder).Split(","c)
                EditorToolGroupItems.Add(New EditorToolGroupItem With {
                    .Key = name,
                    .Label = EditorToolGroupLabel(name)
                })
            Next
        End Sub

        Private Shared Function EditorToolGroupLabel(key As String) As String
            Select Case If(key, "").Trim()
                Case "Transform" : Return LocalizationService.T("Transformieren")
                Case "Tools" : Return LocalizationService.T("Werkzeuge")
                Case Else : Return LocalizationService.T("Anpassungen")
            End Select
        End Function

        ''' <param name="direction">-1 = nach oben, +1 = nach unten.</param>
        Private Sub MoveEditorToolGroup(key As String, direction As Integer)
            Dim namen = AppSettingsService.NormalizeEditorToolGroupOrder(_editorToolGroupOrder).Split(","c).ToList()
            Dim index = namen.FindIndex(Function(n) String.Equals(n, key, StringComparison.OrdinalIgnoreCase))
            If index < 0 Then Return
            Dim target = index + direction
            If target < 0 OrElse target >= namen.Count Then Return

            Dim gemerkt = namen(index)
            namen(index) = namen(target)
            namen(target) = gemerkt
            EditorToolGroupOrder = String.Join(",", namen)
        End Sub

        Private _editorSnapMarginPercent As Integer = 4

        ''' Abstand der Einrast-Linien (Sicherheitsabstand) zu den Bildrändern (0 = deaktiviert).
        Public Property EditorSnapMarginPercent As Integer
            Get
                Return _editorSnapMarginPercent
            End Get
            Set(value As Integer)
                Dim clamped = Math.Max(0, Math.Min(20, value))
                If _editorSnapMarginPercent = clamped Then Return
                Me.RaiseAndSetIfChanged(_editorSnapMarginPercent, clamped)
                AppSettingsService.SaveEditorSnapMarginPercent(clamped)
            End Set
        End Property

        Public Property ViewerInfoSidebarExpanded As Boolean
            Get
                Return _viewerInfoSidebarExpanded
            End Get
            Set(value As Boolean)
                If _viewerInfoSidebarExpanded = value Then Return
                Me.RaiseAndSetIfChanged(_viewerInfoSidebarExpanded, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Die Info-Leiste im Vollbild (ab Werk aus). Derselbe Wert, den der Info-Knopf
        ''' der Bedienleiste und I im Vollbild umlegen; getrennt von der Leiste im Fenster, damit
        ''' eine dort offene Leiste das Vollbild nicht zustellt.</summary>
        Public Property FullscreenInfoSidebarExpanded As Boolean
            Get
                Return _fullscreenInfoSidebarExpanded
            End Get
            Set(value As Boolean)
                If _fullscreenInfoSidebarExpanded = value Then Return
                Me.RaiseAndSetIfChanged(_fullscreenInfoSidebarExpanded, value)
                _mainVm?.Viewer?.RefreshFullscreenInfo()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Der Filmstreifen im Vollbild steht dauerhaft (ab Werk aus). Derselbe Wert, den
        ''' sein Knopf in der Bedienleiste umlegt. Aus, erscheint er nur ueber den Rand.</summary>
        Public Property FullscreenFilmstripPinned As Boolean
            Get
                Return _fullscreenFilmstripPinned
            End Get
            Set(value As Boolean)
                If _fullscreenFilmstripPinned = value Then Return
                Me.RaiseAndSetIfChanged(_fullscreenFilmstripPinned, value)
                _mainVm?.Viewer?.RefreshFullscreenFilmstripPinned()
                SaveLayoutSettings()
            End Set
        End Property

        ''' <summary>Die Bewertungsleiste oben im Vollbild und in der Diashow (ab Werk an). Aus, steht
        ''' dort nur noch die Bedienleiste unten.</summary>
        Public Property FullscreenRatingBarVisible As Boolean
            Get
                Return _fullscreenRatingBarVisible
            End Get
            Set(value As Boolean)
                If _fullscreenRatingBarVisible = value Then Return
                Me.RaiseAndSetIfChanged(_fullscreenRatingBarVisible, value)
                _mainVm?.Viewer?.RefreshFullscreenRatingBar()
                SaveLayoutSettings()
            End Set
        End Property

        Public Property GalleryInfoSidebarExpanded As Boolean
            Get
                Return _galleryInfoSidebarExpanded
            End Get
            Set(value As Boolean)
                If _galleryInfoSidebarExpanded = value Then Return
                Me.RaiseAndSetIfChanged(_galleryInfoSidebarExpanded, value)
                _mainVm?.RefreshLayoutBindings()
                SaveLayoutSettings()
            End Set
        End Property

        ''' Steuert, ob libmpv bei der Videowiedergabe Hardware-Decoder (VDPAU/VAAPI/DXVA2) oder
        ''' erzwungenes Software-Decoding verwendet - siehe ViewerViewModel.EnsureMediaPlayer.
        Public Property VideoHardwareAcceleration As Boolean
            Get
                Return _videoHardwareAcceleration
            End Get
            Set(value As Boolean)
                If _videoHardwareAcceleration = value Then Return
                Me.RaiseAndSetIfChanged(_videoHardwareAcceleration, value)
                SavePlaybackSettings()
            End Set
        End Property

        Public ReadOnly Property PreferredRawDenoiseOptions As IReadOnlyList(Of String)
            Get
                Return RawDenoiseMethod.Labels
            End Get
        End Property

        ''' <summary>Das Verfahren fuer ein neu eingeschaltetes Entrauschen von RAWs
        ''' (AppSettings.PreferredRawDenoise), als Beschriftung der Auswahlliste. Sofort geschrieben, und
        ''' der Editor prueft neu, ob das Modell fuer ein offenes Bild ohne Entrauschen da ist.</summary>
        Public Property PreferredRawDenoiseLabel As String
            Get
                Return New RawDenoiseMethod(_preferredRawDenoise, RawDenoiseMethod.CurrentMosaicNetwork).Label
            End Get
            Set(value As String)
                If Not RawDenoiseMethod.Labels.Contains(value) Then Return
                Dim key = If(RawDenoiseMethod.FromLabel(value).IsTreeNet, RawDenoiseMethod.TreeNetName, RawDenoiseMethod.MosaicName)
                If String.Equals(_preferredRawDenoise, key, StringComparison.Ordinal) Then Return
                _preferredRawDenoise = key
                AppSettingsService.Update(Sub(s) s.PreferredRawDenoise = key)
                Me.RaisePropertyChanged(NameOf(PreferredRawDenoiseLabel))
                _mainVm?.Editor?.RefreshModelAvailability()
            End Set
        End Property
        Private _preferredRawDenoise As String = RawDenoiseMethod.MosaicName

        ''' <summary>Das Ergebnis des Entrauschens mit Modell als .fpdnz neben der RAW behalten
        ''' (ModelDenoiseFileService). Sofort geschrieben wie die Grafikkarte: Editor und Export
        ''' lesen die Einstellung selbst. Ausschalten laesst vorhandene Dateien liegen: sie werden
        ''' weiter gelesen, nur keine neuen geschrieben.</summary>
        Public Property KeepModelDenoiseFiles As Boolean
            Get
                Return _keepModelDenoiseFiles
            End Get
            Set(value As Boolean)
                If _keepModelDenoiseFiles = value Then Return
                Me.RaiseAndSetIfChanged(_keepModelDenoiseFiles, value)
                AppSettingsService.Update(Sub(s) s.KeepModelDenoiseFiles = _keepModelDenoiseFiles)
            End Set
        End Property

        ''' Lässt die gelernten Modelle auf der Grafikkarte rechnen statt auf dem Prozessor. Wirkt
        ''' auf ALLE Modelle gleichermaßen, weil alle durch dieselbe Stelle geladen werden
        ''' (AiModelService.Session). Eine bereits geladene Sitzung wird beim nächsten Zugriff neu
        ''' aufgebaut, die Umstellung braucht also keinen Neustart.
        Public Property GpuAccelerationEnabled As Boolean
            Get
                Return _gpuAccelerationEnabled
            End Get
            Set(value As Boolean)
                If _gpuAccelerationEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_gpuAccelerationEnabled, value)
                SaveGpuAccelerationSettings()
                Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
                ' Beim Einschalten gleich wirklich nachsehen. Gefunden zu werden heißt nicht, dass
                ' ein Modell darauf anläuft - und wer den Schalter umlegt, will genau das wissen,
                ' und nicht erst beim nächsten Entrauschen. Hier wird die Grafikkarte zum ersten
                ' Mal abgefragt, falls das noch niemand getan hat: im Hintergrund, die Probe tut es.
                If value AndAlso Not _restoringSnapshot AndAlso (Not GpuAccelerationService.IsChecked OrElse
                                  (GpuAccelerationService.Available AndAlso
                                   GpuAccelerationService.ProbeState = GpuAccelerationService.ProbeResult.Untested)) Then
                    Dim ignored = CheckGpuAccelerationAsync()
                End If
            End Set
        End Property

        ''' <summary>Die Karten wurden abgefragt (GpuAccelerationService.Checked): Liste bauen und
        ''' alles neu melden, was daran hängt. Auf dem Anzeigefaden.</summary>
        Private Sub OnGpuDevicesChecked()
            BuildGpuDeviceOptions()
            For Each n In {NameOf(GpuAccelerationAvailable), NameOf(GpuAccelerationStatusText)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ''' <summary>Gibt es überhaupt eine Karte, die die Laufzeit ansprechen kann? Ohne sie bleibt
        ''' der Schalter unbedienbar - ein Schalter, der nichts tut, ist schlechter als keiner.
        ''' Solange die Karten nicht abgefragt sind, entscheidet die Laufzeit allein: der Schalter
        ''' und der Knopf Prüfen sind genau der Weg, auf dem sie abgefragt werden.</summary>
        Public ReadOnly Property GpuAccelerationAvailable As Boolean
            Get
                If Not GpuAccelerationService.IsChecked Then Return AiModelService.RuntimeAvailable
                Return GpuAccelerationService.Available
            End Get
        End Property

        ''' <summary>Ist eine Karte erkannt? Dann steht die Liste da, auch bei einer einzigen: so sieht man, dass
        ''' sie gefunden wurde. Sonst sagt <see cref="GpuDeviceMissingText"/>, warum keine dasteht.</summary>
        Public ReadOnly Property HasGpuDevices As Boolean
            Get
                RequestSystemCards()
                Return GpuDeviceOptions.Count > 0
            End Get
        End Property

        ''' <summary>Was statt der Liste dasteht. Leer, solange das System noch gefragt wird. Unter macOS nennt erst
        ''' die Laufzeit der Modelle die Karte.</summary>
        Public ReadOnly Property GpuDeviceMissingText As String
            Get
                If HasGpuDevices Then Return ""
                If OperatingSystem.IsMacOS() AndAlso Not GpuAccelerationService.IsChecked Then Return LocalizationService.T("Wird beim Einschalten der Modelle erkannt")
                If Not _systemCardsRead Then Return ""
                Return LocalizationService.T("Keine Grafikkarte erkannt")
            End Get
        End Property

        ''' <summary>Die Karten, die das System nennt; leer, bis sie im Hintergrund gelesen sind.</summary>
        Private _systemCards As IReadOnlyList(Of GpuAccelerationService.GpuDeviceInfo) = Array.Empty(Of GpuAccelerationService.GpuDeviceInfo)()
        Private _systemCardsRequested As Boolean
        Private _systemCardsRead As Boolean

        ''' <summary>Die Auswahl gilt auch fuer die Bildbearbeitung, also erscheint sie ohne die Laufzeit der
        ''' Modelle: gefragt wird das System (GraphicsAdapterService), sobald jemand die Auswahl sehen will.</summary>
        Private Sub RequestSystemCards()
            If _systemCardsRequested Then Return
            _systemCardsRequested = True
            Task.Run(Function() GraphicsAdapterService.SystemCards()).ContinueWith(
                Sub(done) Avalonia.Threading.Dispatcher.UIThread.Post(
                    Sub()
                        _systemCards = done.Result
                        _systemCardsRead = True
                        OnGpuDevicesChecked()
                    End Sub), TaskContinuationOptions.OnlyOnRanToCompletion)
        End Sub

        ''' <summary>Die Karten der Laufzeit, falls schon abgefragt, und dazu die des Systems, die ihr fehlen.</summary>
        Private Function KnownCards() As List(Of GpuAccelerationService.GpuDeviceInfo)
            Dim cards As New List(Of GpuAccelerationService.GpuDeviceInfo)()
            If GpuAccelerationService.IsChecked Then cards.AddRange(GpuAccelerationService.Devices)
            For Each card In _systemCards
                If GraphicsAdapterService.IndexOfKey(cards.Select(Function(c) c.Key).ToList(), card.Key) < 0 Then cards.Add(card)
            Next
            Return cards
        End Function

        ''' <summary>Der Eintrag zu einem gespeicherten Schluessel, auch wenn er aus der anderen Quelle stammt.</summary>
        Friend Function FindGpuDeviceOption(key As String) As GpuDeviceOption
            Dim index = GraphicsAdapterService.IndexOfKey(GpuDeviceOptions.Select(Function(o) o.Key).ToList(), key)
            Return If(index < 0, GpuDeviceOptions.FirstOrDefault(), GpuDeviceOptions(index))
        End Function

        ''' <summary>Die Auswahlliste der gefundenen Karten, mit "Automatisch" an erster Stelle. Eine einzige Karte
        ''' steht allein da und ist selbst der Eintrag fuer "Automatisch" (leerer Schluessel): gespeichert wird nichts
        ''' anderes, und ein spaeterer Kartenwechsel stoert nicht.</summary>
        Public ReadOnly Property GpuDeviceOptions As New ObservableCollection(Of GpuDeviceOption)()

        ''' <summary>Wofuer die Auswahl gilt. Unter macOS gibt das System die Karte fuer das Fenster vor.</summary>
        Public ReadOnly Property GpuDeviceHintText As String
            Get
                If OperatingSystem.IsMacOS() Then Return LocalizationService.T("Gilt nur für die Modelle. Die Bildbearbeitung nutzt die Karte, die macOS vorgibt.")
                If GpuDeviceOptions.Count = 1 Then Return LocalizationService.T("Gilt für Modelle, Bildbearbeitung und Fokusstapel.")
                Return LocalizationService.T("Gilt für Modelle, Bildbearbeitung und Fokusstapel. Bildbearbeitung und Fokusstapel wechseln erst nach einem Neustart, und das Fenster wird dann ebenfalls auf dieser Karte gezeichnet.")
            End Get
        End Property

        Public Property SelectedGpuDevice As GpuDeviceOption
            Get
                ' Zeigt die gespeicherte Wahl ins Leere - Karte ausgebaut, Rechner gewechselt -,
                ' steht die Liste auf "Automatisch", und genau das passiert dann auch.
                Return FindGpuDeviceOption(_gpuAccelerationDevice)
            End Get
            Set(value As GpuDeviceOption)
                If value Is Nothing Then Return
                ' Der Eintrag, der ohnehin dasteht, ist keine neue Wahl: der gespeicherte Schluessel bleibt, wie er
                ' ist, auch wenn seine Karte gerade fehlt und deshalb "Automatisch" dasteht.
                If value.Key = _gpuAccelerationDevice OrElse value Is SelectedGpuDevice Then Return
                SetGpuDeviceKey(value.Key)
            End Set
        End Property

        ''' <summary>Der gespeicherte Schluessel selbst. Fehlt seine Karte gerade, zeigt
        ''' <see cref="SelectedGpuDevice"/> einen anderen Eintrag.</summary>
        Friend ReadOnly Property SavedGpuDeviceKey As String
            Get
                Return _gpuAccelerationDevice
            End Get
        End Property

        ''' <summary>Setzt den gespeicherten Schluessel, auch einen, zu dem gerade kein Eintrag in der Liste
        ''' steht.</summary>
        Friend Sub SetGpuDeviceKey(key As String)
            If String.Equals(If(key, ""), _gpuAccelerationDevice) Then Return
            _gpuAccelerationDevice = If(key, "")
            Me.RaisePropertyChanged(NameOf(SelectedGpuDevice))
            SaveGpuAccelerationSettings()
            ' Die Karte hat gewechselt: was über die alte bekannt war, gilt nicht mehr.
            Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
            If _gpuAccelerationEnabled AndAlso GpuAccelerationService.Available Then
                Dim ignored = CheckGpuAccelerationAsync()
            End If
        End Sub

        Private Sub BuildGpuDeviceOptions()
            GpuDeviceOptions.Clear()
            Dim devices = KnownCards()
            If devices.Count = 1 Then
                GpuDeviceOptions.Add(New GpuDeviceOption With {.Key = "", .Name = LabelFor(devices(0))})
            ElseIf devices.Count > 1 Then
                GpuDeviceOptions.Add(New GpuDeviceOption With {
                    .Key = "", .Name = LocalizationService.T("Automatisch")})
                For Each device In devices
                    GpuDeviceOptions.Add(New GpuDeviceOption With {.Key = device.Key, .Name = LabelFor(device)})
                Next
            End If
            For Each n In {NameOf(SelectedGpuDevice), NameOf(HasGpuDevices), NameOf(GpuDeviceMissingText), NameOf(GpuDeviceHintText)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ''' <summary>Die Beschriftung einer Karte: ihr Name (GpuAccelerationService.DisplayNameOf)
        ''' und die Bauart. Ohne Modellnamen tritt die Gerätenummer an seine Stelle.</summary>
        Private Shared Function LabelFor(device As GpuAccelerationService.GpuDeviceInfo) As String
            ' Das System nennt die Bauart nicht immer; dann steht nur der Name da.
            If Not device.IsKindKnown AndAlso Not (GpuAccelerationService.IsChecked AndAlso GpuAccelerationService.Devices.Contains(device)) Then Return CardNameFor(device)
            Return $"{CardNameFor(device)} ({GpuKindText(device.IsKindKnown, device.IsDiscrete)})"
        End Function

        ''' <summary>Der Name einer Karte für die Anzeige; ohne Hersteller und Namen der Text für
        ''' den unbekannten Hersteller samt Nummer.</summary>
        Private Shared Function CardNameFor(device As GpuAccelerationService.GpuDeviceInfo) As String
            If device Is Nothing Then Return LocalizationService.T("unbekannter Hersteller")
            If String.IsNullOrWhiteSpace(device.VendorName) AndAlso String.IsNullOrWhiteSpace(device.DeviceName) Then
                Return $"{LocalizationService.T("unbekannter Hersteller")} {device.DeviceIdText}".Trim()
            End If
            Return GpuAccelerationService.DisplayNameOf(device)
        End Function

        ''' <summary>Die Bauart als Text. Ist sie unbekannt, steht das so da und NICHT
        ''' "Grafikkarte": das las sich wie eine eigene Karte, auch bei der Grafik im Prozessor,
        ''' und verleitete dazu, sie in der Auswahl zu nehmen.</summary>
        Friend Shared Function GpuKindText(isKindKnown As Boolean, isDiscrete As Boolean) As String
            If Not isKindKnown Then Return LocalizationService.T("Bauart unbekannt")
            If isDiscrete Then Return LocalizationService.T("eigene Grafikkarte")
            Return LocalizationService.T("eingebaute Grafikeinheit")
        End Function

        ''' <summary>Was über die Grafikkarte bekannt ist: was gefunden wurde, worüber sie
        ''' angesprochen wird und ob wirklich ein Modell darauf anläuft.</summary>
        Public ReadOnly Property GpuAccelerationStatusText As String
            Get
                If _gpuAccelerationBusy Then Return LocalizationService.T("Die Grafikkarte wird geprüft")
                ' Der Startschutz (NativeStartGuard): das soll man lesen koennen, sonst sucht niemand
                ' nach dem Grund. HasCrashMarker ist ein Dateiblick und laedt nichts.
                If NativeStartGuard.HasCrashMarker(NativeStartGuard.ModelRuntime) Then
                    Return LocalizationService.T("Die Laufzeit für gelernte Modelle ist beim letzten Start abgestürzt. Sie bleibt aus, bis eine neue Programmfassung installiert ist; alles andere arbeitet wie gewohnt.")
                End If
                If Not AiModelService.RuntimeAvailable Then
                    Return LocalizationService.T("Die Laufzeit für gelernte Modelle steht auf diesem Gerät nicht zur Verfügung.")
                End If
                If NativeStartGuard.HasCrashMarker(NativeStartGuard.GpuDevices) Then
                    Return LocalizationService.T("Die Grafikbeschleunigung ist beim letzten Start abgestürzt. Sie bleibt aus, bis eine neue Programmfassung installiert ist; die Modelle rechnen auf dem Prozessor.")
                End If
                ' Das Anzeigen darf die Karten nicht abfragen: das laedt Laufzeit und Grafiktreiber.
                ' Alles darunter fragt sie ab, deshalb steht diese Zeile davor.
                If Not GpuAccelerationService.IsChecked Then
                    Return LocalizationService.T("Die Grafikkarte ist noch nicht geprüft. Das geschieht beim Einschalten, mit Prüfen oder wenn ein Modell auf ihr rechnen soll.")
                End If
                If GpuAccelerationService.LibraryMissing Then
                    Return LocalizationService.T("Für diese Programmfassung ist keine Grafikbeschleunigung dabei. Die Modelle rechnen auf dem Prozessor.")
                End If
                If Not String.IsNullOrEmpty(GpuAccelerationService.SetupError) Then
                    Return String.Format(LocalizationService.T("Die Grafikbeschleunigung lässt sich nicht laden: {0}"),
                                         GpuAccelerationService.SetupError)
                End If
                If Not GpuAccelerationService.Available Then
                    Return LocalizationService.T("Keine geeignete Grafikkarte gefunden. Die Modelle rechnen auf dem Prozessor.")
                End If

                Dim active = GpuAccelerationService.ActiveDevice
                Dim kind = GpuKindText(GpuAccelerationService.IsKindKnown, GpuAccelerationService.IsDiscrete)
                ' Steht der Modellname zur Verfügung, dann er - sonst die Nummer der Karte. Beides
                ' an derselben Stelle im Satz, damit es nur EINEN übersetzbaren Text gibt.
                Dim foundText = String.Format(
                    LocalizationService.T("Gefunden: {0}, {1}, angesprochen über {2}."),
                    CardNameFor(active), kind, GpuAccelerationService.BackendName)

                ' Blieb die LETZTE Probe ohne Ergebnis, steht das dahinter: der Stand davor gilt weiter,
                ' sonst laese man nach einem erneuten Pruefen ein altes "laeuft" als neues Ergebnis.
                Dim note = GpuAccelerationService.ProbeNote
                If Not String.IsNullOrEmpty(note) Then foundText = foundText & " " & note
                Select Case GpuAccelerationService.ProbeState
                    Case GpuAccelerationService.ProbeResult.Works
                        Return foundText & " " & LocalizationService.T("Geprüft: ein Modell läuft darauf.")
                    Case GpuAccelerationService.ProbeResult.Failed
                        If String.IsNullOrEmpty(GpuAccelerationService.ProbeError) Then
                            Return foundText & " " & LocalizationService.T("Geprüft: es läuft kein Modell darauf.")
                        End If
                        Return foundText & " " & String.Format(
                            LocalizationService.T("Geprüft: es läuft kein Modell darauf ({0})."),
                            GpuAccelerationService.ProbeError)
                    Case Else
                        Return foundText & " " & LocalizationService.T("Noch nicht geprüft.")
                End Select
            End Get
        End Property

        ''' <summary>Gibt es Modelle, die auf einer Karte gesperrt sind? Nur dann erscheint die Zeile.</summary>
        Public ReadOnly Property HasGpuModelBlocks As Boolean
            Get
                Return GpuModelBlockService.Entries().Count > 0
            End Get
        End Property

        ''' <summary>Welches Modell auf welcher Karte gesperrt ist, nach einem Absturz oder einem
        ''' Fehler, und wie lange. Ein Dateiblick, laedt weder Laufzeit noch Treiber.</summary>
        Public ReadOnly Property GpuModelBlocksText As String
            Get
                Dim entries = GpuModelBlockService.Entries()
                If entries.Count = 0 Then Return ""
                Dim lines As New List(Of String)()
                For Each entry In entries
                    Dim card = If(String.IsNullOrWhiteSpace(entry.DeviceLabel), entry.Device, entry.DeviceLabel)
                    Dim pattern = If(entry.Reason = GpuModelBlockService.ReasonCrash,
                                     LocalizationService.T("Nach einem Absturz gesperrt: {0} auf {1}."),
                                     LocalizationService.T("Nach einem Fehler gesperrt: {0} auf {1}."))
                    lines.Add(String.Format(pattern, entry.Model, card))
                Next
                lines.Add(LocalizationService.T("Gesperrte Modelle rechnen dort auf dem Prozessor, bis ein neuer Grafiktreiber oder eine neue Programmfassung kommt."))
                Return String.Join(Environment.NewLine, lines)
            End Get
        End Property

        Private Sub RaiseGpuModelBlocksChanged()
            Me.RaisePropertyChanged(NameOf(HasGpuModelBlocks))
            Me.RaisePropertyChanged(NameOf(GpuModelBlocksText))
        End Sub

        ''' <summary>Alle Modellsperren aufheben. Wirkt sofort; Abbrechen traegt sie wieder ein.</summary>
        Public ReadOnly Property ClearGpuModelBlocksCommand As ICommand = ReactiveCommand.Create(
            Sub() GpuModelBlockService.ClearAll())

        ''' <summary>Wurde waehrend einer laufenden Prüfung eine neue verlangt, etwa weil eine
        ''' andere Karte gewaehlt wurde? Dann laeuft sie danach, statt still zu verfallen.</summary>
        Private _gpuAccelerationRecheck As Boolean

        ''' <summary>Wirklich ein Modell auf der Karte laden und sofort wieder schließen. Das ist
        ''' der einzige ehrliche Weg zu der Frage, ob die Beschleunigung auf diesem Rechner
        ''' funktioniert: die Geräteliste meldet eine Karte auch dann, wenn kein brauchbarer Treiber
        ''' dahintersteht.</summary>
        Public Async Function CheckGpuAccelerationAsync() As Task
            If _gpuAccelerationBusy Then
                ' NICHT verwerfen: die Karte kann inzwischen eine andere sein, und die bliebe sonst
                ' ungeprueft, obwohl die Beschleunigung eingeschaltet ist.
                _gpuAccelerationRecheck = True
                Return
            End If
            ' Die Pruefung ist eine KI-Funktion wie jede andere: erst die Laufzeit, und geht die
            ' nicht, Meldung, Schalter aus, keine Probe.
            Dim featureName = LocalizationService.T("Grafikkarte für gelernte Modelle nutzen")
            If Not Await EnsureModelRuntimeAsync(featureName) Then
                If _gpuAccelerationEnabled Then GpuAccelerationEnabled = False
                Return
            End If
            _gpuAccelerationBusy = True
            Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
            Try
                Do
                    _gpuAccelerationRecheck = False
                    Await Task.Run(Sub() GpuAccelerationService.Probe())
                Loop While _gpuAccelerationRecheck
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.CheckGpuAcceleration", ex)
            Finally
                _gpuAccelerationBusy = False
                Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
            End Try
            ' Ist das Abfragen der Karten beim letzten Start abgestuerzt, bleibt es aus: sagen und
            ' den Schalter wieder umlegen, statt still auf dem Prozessor zu rechnen.
            If NativeStartGuard.IsBlocked(NativeStartGuard.GpuDevices) Then
                If _gpuAccelerationEnabled Then GpuAccelerationEnabled = False
                If _mainVm IsNot Nothing Then
                    Await _mainVm.ShowMessageAsync(featureName,
                        LocalizationService.T("Die Grafikbeschleunigung ist beim letzten Start abgestürzt. Sie bleibt aus, bis eine neue Programmfassung installiert ist; die Modelle rechnen auf dem Prozessor."))
                End If
            End If
        End Function

        ''' <summary>Farbe und Tonwerte auf der Grafikkarte rechnen (Vorschau, Export, Stapel).
        ''' Wirkt sofort, ohne Neustart: der Schalter setzt nur den Merker, den die Pixelkette vor
        ''' jedem Bild liest. Beim Einschalten laeuft gleich die Selbstpruefung, damit der
        ''' Statustext sagt, ob die Karte wirklich rechnet.</summary>
        Public Property GpuImageProcessing As Boolean
            Get
                Return _gpuImageProcessing
            End Get
            Set(value As Boolean)
                If _gpuImageProcessing = value Then Return
                Me.RaiseAndSetIfChanged(_gpuImageProcessing, value)
                If value Then GpuImageService.ResetAfterSwitch()
                GpuImageService.Enabled = value
                AppSettingsService.Update(Sub(s) s.GpuImageProcessing = _gpuImageProcessing)
                If value Then Controls.GpuDragDisplay.PrepareCheckWhenQuiet()
                Me.RaisePropertyChanged(NameOf(GpuImageProcessingStatusText))
                If value AndAlso ImageProcessor.LastGpuCheck.State = ImageProcessor.GpuCheckState.Untested Then
                    Dim ignored = CheckGpuImageProcessingAsync()
                End If
            End Set
        End Property

        ''' <summary>Den Reglerzug an Licht und Farbe direkt auf der Grafikkarte des Fensters zeigen
        ''' (Controls.GpuDragDisplay). Wirkt beim naechsten Zug. Wer ihn wieder einschaltet, gibt
        ''' dem Weg eine neue Chance: eine liegengebliebene Marke und die Sperre der Sitzung fallen.</summary>
        Public Property GpuDragDisplay As Boolean
            Get
                Return _gpuDragDisplay
            End Get
            Set(value As Boolean)
                If _gpuDragDisplay = value Then Return
                Me.RaiseAndSetIfChanged(_gpuDragDisplay, value)
                AppSettingsService.Update(Sub(s) s.GpuDragDisplay = _gpuDragDisplay)
                If value Then
                    Controls.GpuDragDisplay.ResetAfterSwitch()
                    Controls.GpuDragDisplay.PrepareCheckWhenQuiet()
                End If
                Me.RaisePropertyChanged(NameOf(GpuDragDisplayStatusText))
                Me.RaisePropertyChanged(NameOf(HasGpuDragDisplayStatus))
            End Set
        End Property

        ''' <summary>Nur unter Linux: unter Windows und macOS ist der Weg am Geraet nicht geprueft.</summary>
        Public ReadOnly Property GpuDragDisplayAvailable As Boolean
            Get
                Return Controls.GpuDragDisplay.PlatformSupported
            End Get
        End Property

        ''' <summary>Warum der Weg in dieser Sitzung aus ist; leer, wenn nichts dagegen spricht.</summary>
        Public ReadOnly Property GpuDragDisplayStatusText As String
            Get
                If Not _gpuDragDisplay Then Return ""
                If Controls.GpuDragDisplay.SwitchedOffAfterCrash Then
                    Return LocalizationService.T("FerrumPix wurde beim letzten Mal während der Anzeige auf der Grafikkarte beendet. Der Weg bleibt aus, bis der Schalter einmal aus- und wieder eingeschaltet wird.") & " " &
                           LocalizationService.T("Eine neue Fassung von FerrumPix oder ein neuer Grafiktreiber hebt die Sperre ebenfalls auf.")
                End If
                If Controls.GpuDragDisplay.SwitchedOff Then
                    Return LocalizationService.T("In dieser Sitzung zeigt der Reglerzug wieder über den Prozessor, weil die Grafikkarte des Fensters fehlt, die Selbstprüfung nicht bestanden hat oder zu langsam war.")
                End If
                Return ""
            End Get
        End Property

        Public ReadOnly Property HasGpuDragDisplayStatus As Boolean
            Get
                Return Not String.IsNullOrEmpty(GpuDragDisplayStatusText)
            End Get
        End Property

        ''' <summary>Mit wie vielen Faeden des Prozessors die Modelle rechnen. Wirkt ohne Neustart:
        ''' die naechste Modellnutzung baut ihre Sitzung mit der neuen Zahl (AiModelService). Steht
        ''' der Regler auf der Vorgabe, wird 0 gemerkt, damit die Einstellungen auf einem anderen
        ''' Rechner wieder dessen Haelfte nehmen.</summary>
        Public Property ModelThreads As Integer
            Get
                Return AppSettingsService.EffectiveModelThreadCount(_modelThreadCount)
            End Get
            Set(value As Integer)
                value = Math.Max(1, Math.Min(ModelThreadsMaximum, value))
                Dim stored = If(value = AppSettingsService.DefaultModelThreadCount(), 0, value)
                If _modelThreadCount = stored Then Return
                _modelThreadCount = stored
                Me.RaisePropertyChanged(NameOf(ModelThreads))
                Me.RaisePropertyChanged(NameOf(ModelThreadsText))
                AppSettingsService.Update(Sub(s) s.ModelThreadCount = stored)
            End Set
        End Property

        Public ReadOnly Property ModelThreadsMaximum As Integer
            Get
                Return Math.Max(1, Environment.ProcessorCount)
            End Get
        End Property

        Public ReadOnly Property ModelThreadsDefault As Integer
            Get
                Return AppSettingsService.DefaultModelThreadCount()
            End Get
        End Property

        Public ReadOnly Property ModelThreadsText As String
            Get
                Return $"{ModelThreads} / {ModelThreadsMaximum}"
            End Get
        End Property

        Private _requestedEntryId As String = ""

        ''' <summary>Die Seite soll eine bestimmte Einstellung zeigen (<see cref="TakeRequestedEntry"/>).
        ''' Gibt es die Ansicht noch nicht, holt sie sich den Wunsch, sobald sie entsteht.</summary>
        Friend Event EntryRequested As EventHandler

        ''' <param name="entryId">Kennung aus dem Verzeichnis der Einstellungen (SettingsCatalog).</param>
        Friend Sub RequestEntry(entryId As String)
            _requestedEntryId = If(entryId, "")
            If _requestedEntryId.Length > 0 Then RaiseEvent EntryRequested(Me, EventArgs.Empty)
        End Sub

        ''' <summary>Der offene Wunsch, genau einmal; leer ohne.</summary>
        Friend Function TakeRequestedEntry() As String
            Dim entryId = _requestedEntryId
            _requestedEntryId = ""
            Return entryId
        End Function

        ''' <summary>Was ueber die Karte fuer die Bildbearbeitung bekannt ist.</summary>
        Public ReadOnly Property GpuImageProcessingStatusText As String
            Get
                If _gpuImageCheckBusy Then Return LocalizationService.T("Die Grafikkarte wird geprüft")
                If GpuImageService.SwitchedOffAfterCrash AndAlso _gpuImageProcessing Then
                    Return LocalizationService.T("FerrumPix wurde wiederholt mitten in der Arbeit der Grafikkarte beendet. Die Bildbearbeitung rechnet auf dem Prozessor, bis der Schalter einmal aus- und wieder eingeschaltet wird.") & " " &
                           LocalizationService.T("Eine neue Fassung von FerrumPix oder ein neuer Grafiktreiber hebt die Sperre ebenfalls auf.")
                End If
                Dim check = ImageProcessor.LastGpuCheck
                Select Case check.State
                    Case ImageProcessor.GpuCheckState.Works
                        ' "Rechnet wie der Prozessor" wurde als "rechnet AUF dem Prozessor" gelesen.
                        ' Deshalb steht ausdruecklich dabei, wer die Bildbearbeitung uebernimmt.
                        If _gpuImageProcessing Then
                            Return String.Format(LocalizationService.T("Geprüft: {0} liefert dasselbe Ergebnis wie der Prozessor. Die Bildbearbeitung nutzt die Grafikkarte."), check.Renderer)
                        End If
                        Return String.Format(LocalizationService.T("Geprüft: {0} liefert dasselbe Ergebnis wie der Prozessor. Eingeschaltet nutzt die Bildbearbeitung die Grafikkarte."), check.Renderer)
                    Case ImageProcessor.GpuCheckState.Slower
                        Return String.Format(LocalizationService.T("Geprüft: {0} rechnet wie der Prozessor, aber langsamer ({1} ms gegen {2} ms). Die Bildbearbeitung rechnet auf dem Prozessor."),
                                             check.Renderer, check.GpuMilliseconds, check.CpuMilliseconds)
                    Case ImageProcessor.GpuCheckState.Deviates
                        Return String.Format(LocalizationService.T("Geprüft: {0} weicht um {1} Tonstufen vom Prozessor ab. Die Bildbearbeitung rechnet auf dem Prozessor."),
                                             check.Renderer, check.MaxDeviation)
                    Case ImageProcessor.GpuCheckState.Unavailable
                        Return String.Format(LocalizationService.T("Die Grafikkarte ist hier nicht nutzbar ({0}). Die Bildbearbeitung rechnet auf dem Prozessor."),
                                             GpuFailureText(check.Failure))
                    Case Else
                        Return LocalizationService.T("Noch nicht geprüft.")
                End Select
            End Get
        End Property

        ''' <summary>Der Grund, warum die Karte nicht nutzbar ist, als uebersetzter Kurztext. Der
        ''' ausfuehrliche Grund (GpuImageService.FailureReason) ist deutsch und steht in der
        ''' Fehlerdatei; in der Oberflaeche stand er frueher woertlich, mitten im uebersetzten Satz.</summary>
        Friend Shared Function GpuFailureText(failure As GpuImageService.GpuFailure) As String
            Select Case failure
                Case GpuImageService.GpuFailure.NoPlatformGraphics
                    Return LocalizationService.T("die Oberfläche zeichnet ohne Grafikbeschleunigung")
                Case GpuImageService.GpuFailure.UnsupportedGraphics
                    Return LocalizationService.T("die Grafikschnittstelle dieses Systems wird nicht unterstützt")
                Case GpuImageService.GpuFailure.NoSkiaContext
                    Return LocalizationService.T("auf der Grafikkarte lässt sich kein Zeichenkontext anlegen")
                Case GpuImageService.GpuFailure.SoftwareRenderer
                    Return String.Format(LocalizationService.T("{0} rechnet in Software auf dem Prozessor"), GpuImageService.Renderer)
                Case GpuImageService.GpuFailure.DriverHang
                    Return LocalizationService.T("der Grafiktreiber antwortet nicht")
                Case GpuImageService.GpuFailure.DeviceLost
                    Return LocalizationService.T("das Grafikgerät ist verloren gegangen")
                Case GpuImageService.GpuFailure.Unusable
                    Return LocalizationService.T("die Selbstprüfung ist nicht bestanden")
                Case Else
                    Return LocalizationService.T("ein Probeshader lässt sich auf der Karte nicht ausführen")
            End Select
        End Function

        ''' <summary>Rechnet die Pruefflaeche auf Karte und Prozessor und vergleicht (siehe
        ''' ImageProcessor.CheckGpuImageProcessing). Laeuft auch bei ausgeschaltetem Schalter: wer
        ''' vor dem Einschalten wissen will, ob es geht, soll es erfahren.</summary>
        Public Async Function CheckGpuImageProcessingAsync() As Task
            If _gpuImageCheckBusy Then Return
            _gpuImageCheckBusy = True
            Me.RaisePropertyChanged(NameOf(GpuImageProcessingStatusText))
            Try
                Await Task.Run(Sub() ImageProcessor.CheckGpuImageProcessing(measureSpeed:=True))
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.CheckGpuImageProcessing", ex)
            Finally
                _gpuImageCheckBusy = False
                Me.RaisePropertyChanged(NameOf(GpuImageProcessingStatusText))
            End Try
        End Function

        ''' Gesichter im eigenen Bestand suchen und zu Personen zusammenfassen. AB WERK AUS - die
        ''' Erkennung liest den ganzen Bestand durch und legt biometrische Merkmale in der Bibliothek
        ''' ab, und das ist etwas anderes als ein Stichwort. Ohne die beiden Modelldateien bleibt der
        ''' Schalter wirkungslos; ob sie da sind, entscheidet AiModelService.
        Public Property FaceRecognitionEnabled As Boolean
            Get
                Return _faceRecognitionEnabled
            End Get
            Set(value As Boolean)
                If _faceRecognitionEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_faceRecognitionEnabled, value)
                SaveFeatureSettings()
                If value Then
                    Dim ignoriert = OfferModelsForSwitchAsync(LocalizationService.T("Personen"),
                        {FaceDetectionService.DetectorKey, FaceDetectionService.RecognizerKey},
                        Sub() FaceRecognitionEnabled = False)
                End If
                ' Der Knopf "Gesichter suchen" bei den überwachten Ordnern hängt daran. Ohne diese
                ' Meldung bliebe er grau, bis die Einstellungen einmal neu aufgebaut werden - und
                ' der Satz daneben nennte weiter den Grund, den es nicht mehr gibt.
                FaceIndex?.RefreshCanStart()
            End Set
        End Property

        ''' <summary>Wie gross ein Gesicht mindestens sein muss, um aufgenommen zu werden - in
        ''' Prozent der kuerzeren Bildkante.
        '''
        ''' Relativ und nicht in Bildpunkten: 80 Punkte sind auf einem 24-Megapixel-Foto ein Kopf in
        ''' der dritten Reihe und auf einem Handyschnappschuss ein Portraet. Ab Werk 3, gemessen
        ''' (siehe AppSettingsService). Auf 0 gestellt bleibt alles, was die Erkennung findet.
        '''
        ''' Nach oben ist bei 10 Schluss - derselbe Anschlag wie am Regler und in AppSettingsService.
        ''' Darueber faellt schon mehr als die Haelfte aller gefundenen Gesichter weg.</summary>
        Public Property FaceMinimumSizePercent As Double
            Get
                Return _faceMinimumSizePercent
            End Get
            Set(value As Double)
                Dim clean = Math.Max(0, Math.Min(10, Math.Round(value)))
                If _faceMinimumSizePercent = clean Then Return
                Me.RaiseAndSetIfChanged(_faceMinimumSizePercent, clean)
                Me.RaisePropertyChanged(NameOf(FaceMinimumSizeText))
                SaveFeatureSettings()
            End Set
        End Property

        ''' <summary>Was am Regler steht - und bei 0 der Grund, warum dort keine Zahl steht.</summary>
        Public ReadOnly Property FaceMinimumSizeText As String
            Get
                If _faceMinimumSizePercent <= 0 Then Return LocalizationService.T("alle")
                Return $"{_faceMinimumSizePercent:0} %"
            End Get
        End Property

        ''' Aufnahmeorte BENENNEN, aus der Ortstabelle auf diesem Geraet. AB WERK AUS. Mit der
        ''' Kartenansicht hat der Schalter trotz seines Namens nichts zu tun, siehe MapViewEnabled.
        Public Property PhotoMapEnabled As Boolean
            Get
                Return _photoMapEnabled
            End Get
            Set(value As Boolean)
                If _photoMapEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_photoMapEnabled, value)
                SaveFeatureSettings()
                If value Then
                    Dim ignoriert = OfferModelsForSwitchAsync(LocalizationService.T("Aufnahmeorte benennen"),
                        {PlaceLookupService.PlaceFileKey}, Sub() PhotoMapEnabled = False)
                End If
            End Set
        End Property

        ''' Bestimmt, wie der Bereich hinter transparenten Bildbereichen in Viewer und Editor
        ''' dargestellt wird: "Checkerboard" (Standard) zeigt das übliche Schachbrettmuster,
        ''' "None" zeigt gar keinen Hintergrund (echt durchsichtig, kein Muster), "Solid" eine per
        ''' Farbpicker gewählte Volltonfarbe (TransparencyBackgroundColor).
        Public Property TransparencyBackgroundMode As String
            Get
                Return _transparencyBackgroundMode
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeTransparencyBackgroundMode(value)
                If _transparencyBackgroundMode = value Then Return
                Me.RaiseAndSetIfChanged(_transparencyBackgroundMode, value)
                Me.RaisePropertyChanged(NameOf(IsTransparencyCheckerboardMode))
                Me.RaisePropertyChanged(NameOf(IsTransparencyNoneMode))
                Me.RaisePropertyChanged(NameOf(IsTransparencySolidMode))
                SaveDisplaySettings()
            End Set
        End Property

        Public ReadOnly Property IsTransparencyCheckerboardMode As Boolean
            Get
                Return _transparencyBackgroundMode = "Checkerboard"
            End Get
        End Property

        Public ReadOnly Property IsTransparencyNoneMode As Boolean
            Get
                Return _transparencyBackgroundMode = "None"
            End Get
        End Property

        Public ReadOnly Property IsTransparencySolidMode As Boolean
            Get
                Return _transparencyBackgroundMode = "Solid"
            End Get
        End Property

        Public Property TransparencyBackgroundColor As String
            Get
                Return _transparencyBackgroundColor
            End Get
            Set(value As String)
                value = AppSettingsService.NormalizeHexColor(value, "#FFFFFFFF")
                If _transparencyBackgroundColor = value Then Return
                Me.RaiseAndSetIfChanged(_transparencyBackgroundColor, value)
                Me.RaisePropertyChanged(NameOf(TransparencyBackgroundColorValue))
                Me.RaisePropertyChanged(NameOf(TransparencyBackgroundColorBrush))
                SaveDisplaySettings()
            End Set
        End Property

        Public Property TransparencyBackgroundColorValue As Avalonia.Media.Color
            Get
                Try
                    Return Avalonia.Media.Color.Parse(_transparencyBackgroundColor)
                Catch
                    Return Avalonia.Media.Colors.White
                End Try
            End Get
            Set(value As Avalonia.Media.Color)
                TransparencyBackgroundColor = ColorToHex(value)
            End Set
        End Property

        Public ReadOnly Property TransparencyBackgroundColorBrush As Avalonia.Media.IBrush
            Get
                Return New Avalonia.Media.SolidColorBrush(TransparencyBackgroundColorValue)
            End Get
        End Property

        Public Property CleanupResultMessage As String
            Get
                Return _cleanupResultMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_cleanupResultMessage, value)
            End Set
        End Property

        Public Property ThumbnailCacheResultMessage As String
            Get
                Return _thumbnailCacheResultMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_thumbnailCacheResultMessage, value)
            End Set
        End Property

        ''' <summary>Immich-Anbindung ein/aus. Schaltet den Immich-Zweig im Galerie-Navigationsbaum
        ''' frei bzw. entfernt ihn sofort.</summary>
        Public Property ImmichEnabled As Boolean
            Get
                Return _immichEnabled
            End Get
            Set(value As Boolean)
                If _immichEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_immichEnabled, value)
                PersistImmichSettings()
                _mainVm?.Gallery?.ReinitializeImmich()
            End Set
        End Property

        ''' <summary>Basis-URL des Immich-Servers (z.B. http://nas:2283). Wird beim Speichern normalisiert
        ''' (ohne "/api", ohne Schrägstrich am Ende). Kein Netzabruf beim Tippen - erst beim Verbindungstest
        ''' bzw. beim Aktivieren. Zeigt die Adresse auf einen anderen Server, gilt der Schlüssel dort
        ''' nicht (<see cref="ServerCredential"/>).</summary>
        Public Property ImmichServerUrl As String
            Get
                Return _immichServerUrl
            End Get
            Set(value As String)
                If String.Equals(_immichServerUrl, value, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_immichServerUrl, If(value, ""))
                ApplyImmichCredential(_immichCredential.WithAddress(_immichServerUrl))
                PersistImmichSettings()
                If _immichEnabled Then _mainVm?.Gallery?.ReinitializeImmich()
            End Set
        End Property

        ''' <summary>Immich-API-Key (Konto → API-Keys im Immich-Webinterface).</summary>
        Public Property ImmichApiKey As String
            Get
                Return _immichApiKey
            End Get
            Set(value As String)
                If String.Equals(_immichApiKey, value, StringComparison.Ordinal) Then Return
                ApplyImmichCredential(ServerCredential.Entered(value, _immichServerUrl))
                PersistImmichSettings()
                If _immichEnabled Then _mainVm?.Gallery?.ReinitializeImmich()
            End Set
        End Property

        ''' <summary>Übernimmt Schlüssel und zugehörigen Server und zeigt im Feld, was davon für die
        ''' jetzige Adresse gilt. Speichert nicht.</summary>
        Private Sub ApplyImmichCredential(credential As ServerCredential)
            _immichCredential = credential
            Me.RaiseAndSetIfChanged(_immichApiKey, credential.ValueFor(_immichServerUrl), NameOf(ImmichApiKey))
            ShowImmichKeyNotice()
        End Sub

        Private _immichKeyNoticeShown As Boolean

        ''' <summary>Sagt neben dem Verbindungstest, warum das Schlüsselfeld leer ist, und nimmt den
        ''' Hinweis wieder weg, sobald der Schlüssel gilt.</summary>
        Private Sub ShowImmichKeyNotice()
            Dim heldBack = _immichCredential.IsHeldBack(_immichServerUrl)
            If heldBack Then
                ImmichConnectionMessage = String.Format(LocalizationService.T("Der gespeicherte API-Key gehört zu {0} und wird an diese Adresse nicht gesendet. Bitte den API-Key für diesen Server eintragen oder zur bisherigen Adresse zurückkehren."), _immichCredential.Server)
            ElseIf _immichKeyNoticeShown Then
                ImmichConnectionMessage = ""
            End If
            _immichKeyNoticeShown = heldBack
        End Sub

        Public Property ImmichStoreRatingInDescription As Boolean
            Get
                Return _immichStoreRatingInDescription
            End Get
            Set(value As Boolean)
                If _immichStoreRatingInDescription = value Then Return
                Me.RaiseAndSetIfChanged(_immichStoreRatingInDescription, value)
                PersistImmichSettings()
            End Set
        End Property

        Public Property ImmichStoreTagsInDescription As Boolean
            Get
                Return _immichStoreTagsInDescription
            End Get
            Set(value As Boolean)
                If _immichStoreTagsInDescription = value Then Return
                Me.RaiseAndSetIfChanged(_immichStoreTagsInDescription, value)
                PersistImmichSettings()
            End Set
        End Property

        ''' <summary>Bearbeitungen ersetzen das Quell-Asset, statt ein zweites anzulegen. Schaltet im Editor
        ''' zugleich „Speichern" für Immich-Bilder frei (siehe EditorViewModel.CanSaveInPlace).</summary>
        Public Property ImmichUpdateExistingAssets As Boolean
            Get
                Return _immichUpdateExistingAssets
            End Get
            Set(value As Boolean)
                If _immichUpdateExistingAssets = value Then Return
                Me.RaiseAndSetIfChanged(_immichUpdateExistingAssets, value)
                PersistImmichSettings()
                _mainVm?.Editor?.RefreshImmichSaveState()
            End Set
        End Property

        ''' <summary>Erlaubt der Galerie/dem Betrachter, Assets auf dem Immich-Server zu löschen. Ohne
        ''' diesen Schalter bleibt Löschen bei Immich-Bildern wirkungslos.</summary>
        Public Property ImmichAllowDelete As Boolean
            Get
                Return _immichAllowDelete
            End Get
            Set(value As Boolean)
                If _immichAllowDelete = value Then Return
                Me.RaiseAndSetIfChanged(_immichAllowDelete, value)
                ImageItem.ImmichDeleteAllowed = value
                PersistImmichSettings()
                ' Die Kontextmenüs/Kachel-Knöpfe der offenen Galerie zeigen Löschen je nach Berechtigung.
                _mainVm?.Gallery?.RefreshImmichDeletePermission()
            End Set
        End Property

        ''' <summary>True = am Immich-Papierkorb vorbei endgültig löschen.</summary>
        Public Property ImmichDeletePermanently As Boolean
            Get
                Return _immichDeletePermanently
            End Get
            Set(value As Boolean)
                If _immichDeletePermanently = value Then Return
                Me.RaiseAndSetIfChanged(_immichDeletePermanently, value)
                PersistImmichSettings()
            End Set
        End Property

        ''' <summary>Erkannte Personen als Stichworte zurueck auf den Server schreiben.
        '''
        ''' AB WERK AUS. Der Server gehoert dem Benutzer, und wer dort etwas hinschreibt, aendert
        ''' Daten ausserhalb dieses Programms. Wer wen auf einem Foto erkannt hat, ist ausserdem eine
        ''' Angabe fuer sich - sie soll nicht als Nebenwirkung eines Suchlaufs den Rechner verlassen.
        ''' Geschrieben werden nur BENANNTE Gruppen; eine namenlose waere als Stichwort wertlos und
        ''' liesse sich auf dem Server nur von Hand wieder loswerden.</summary>
        Public Property ImmichWritePeopleTags As Boolean
            Get
                Return _immichWritePeopleTags
            End Get
            Set(value As Boolean)
                If _immichWritePeopleTags = value Then Return
                Me.RaiseAndSetIfChanged(_immichWritePeopleTags, value)
                PersistImmichSettings()
            End Set
        End Property

        Public Property ImmichConnectionMessage As String
            Get
                Return _immichConnectionMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_immichConnectionMessage, value)
            End Set
        End Property

        Public Property NextcloudEnabled As Boolean
            Get
                Return _nextcloudEnabled
            End Get
            Set(value As Boolean)
                If _nextcloudEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_nextcloudEnabled, value)
                PersistNextcloudSettings()
                _mainVm?.Gallery?.ReinitializeNextcloud()
            End Set
        End Property

        ''' <summary>Adresse der Nextcloud (z.B. https://wolke.example.de). Wird beim Speichern
        ''' normalisiert; kein Netzabruf beim Tippen.</summary>
        Public Property NextcloudServerUrl As String
            Get
                Return _nextcloudServerUrl
            End Get
            Set(value As String)
                If String.Equals(_nextcloudServerUrl, value, StringComparison.Ordinal) Then Return
                Dim wasHeldBack = _nextcloudCredential.IsHeldBack(_nextcloudServerUrl)
                Me.RaiseAndSetIfChanged(_nextcloudServerUrl, If(value, ""))
                ApplyNextcloudCredential(_nextcloudCredential.WithAddress(_nextcloudServerUrl))
                PersistNextcloudSettings()
                ' Der Nextcloud-Bereich der Galerie verschwindet mit dem Passwort und kommt mit ihm wieder.
                If _nextcloudEnabled AndAlso wasHeldBack <> _nextcloudCredential.IsHeldBack(_nextcloudServerUrl) Then _mainVm?.Gallery?.ReinitializeNextcloud()
            End Set
        End Property

        Public Property NextcloudUserName As String
            Get
                Return _nextcloudUserName
            End Get
            Set(value As String)
                If String.Equals(_nextcloudUserName, value, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_nextcloudUserName, If(value, ""))
                PersistNextcloudSettings()
            End Set
        End Property

        ''' <summary>App-Passwort, nicht das Kontopasswort (Einstellungen, Sicherheit in
        ''' Nextcloud).</summary>
        Public Property NextcloudAppPassword As String
            Get
                Return _nextcloudAppPassword
            End Get
            Set(value As String)
                If String.Equals(_nextcloudAppPassword, value, StringComparison.Ordinal) Then Return
                Dim wasHeldBack = _nextcloudCredential.IsHeldBack(_nextcloudServerUrl)
                ApplyNextcloudCredential(ServerCredential.Entered(value, _nextcloudServerUrl))
                PersistNextcloudSettings()
                If _nextcloudEnabled AndAlso wasHeldBack Then _mainVm?.Gallery?.ReinitializeNextcloud()
            End Set
        End Property

        ''' <summary>Wie <see cref="ApplyImmichCredential"/>, für das App-Passwort.</summary>
        Private Sub ApplyNextcloudCredential(credential As ServerCredential)
            _nextcloudCredential = credential
            Me.RaiseAndSetIfChanged(_nextcloudAppPassword, credential.ValueFor(_nextcloudServerUrl), NameOf(NextcloudAppPassword))
            ShowNextcloudPasswordNotice()
        End Sub

        Private _nextcloudPasswordNoticeShown As Boolean

        ''' <summary>Wie <see cref="ShowImmichKeyNotice"/>, für das App-Passwort.</summary>
        Private Sub ShowNextcloudPasswordNotice()
            Dim heldBack = _nextcloudCredential.IsHeldBack(_nextcloudServerUrl)
            If heldBack Then
                NextcloudConnectionMessage = String.Format(LocalizationService.T("Das gespeicherte App-Passwort gehört zu {0} und wird an diese Adresse nicht gesendet. Bitte das App-Passwort für diesen Server eintragen oder zur bisherigen Adresse zurückkehren."), _nextcloudCredential.Server)
            ElseIf _nextcloudPasswordNoticeShown Then
                NextcloudConnectionMessage = ""
            End If
            _nextcloudPasswordNoticeShown = heldBack
        End Sub

        Public Property NextcloudAllowDelete As Boolean
            Get
                Return _nextcloudAllowDelete
            End Get
            Set(value As Boolean)
                If _nextcloudAllowDelete = value Then Return
                Me.RaiseAndSetIfChanged(_nextcloudAllowDelete, value)
                ' Der Spiegel am Element muss sofort mitziehen: die Kachel fragt ihn je Element ab.
                ImageItem.NextcloudDeleteAllowed = value
                PersistNextcloudSettings()
            End Set
        End Property

        ''' <summary>Löschen umgeht den Nextcloud-Papierkorb. Wirkt nur zusammen mit „Löschen in
        ''' Nextcloud erlauben" - erst das Erlauben, dann die Frage, wie endgültig.</summary>
        Public Property NextcloudDeletePermanently As Boolean
            Get
                Return _nextcloudDeletePermanently
            End Get
            Set(value As Boolean)
                If _nextcloudDeletePermanently = value Then Return
                Me.RaiseAndSetIfChanged(_nextcloudDeletePermanently, value)
                PersistNextcloudSettings()
            End Set
        End Property

        ''' <summary>Zielordner im Dateibaum für hochgeladene Bilder. Bei Immich gibt es die Frage
        ''' nicht, hier braucht ein Upload ein Ziel - die Wurzel des Benutzerordners wäre ein Griff in
        ''' fremde Ordnung. Leer heißt Vorgabe (/Photos).</summary>
        Public Property NextcloudUploadFolder As String
            Get
                Return _nextcloudUploadFolder
            End Get
            Set(value As String)
                If String.Equals(_nextcloudUploadFolder, value, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_nextcloudUploadFolder, If(value, ""))
                PersistNextcloudSettings()
            End Set
        End Property

        ''' <summary>„Speichern" ersetzt das Original auf dem Server, statt nur ein Rezept
        ''' danebenzulegen. Wird sie bei offenem Bild umgelegt, muss der Editor seinen
        ''' Speichern-Knopf neu bewerten - genau wie bei der gleichnamigen Immich-Einstellung.</summary>
        Public Property NextcloudReplaceOriginal As Boolean
            Get
                Return _nextcloudReplaceOriginal
            End Get
            Set(value As Boolean)
                If _nextcloudReplaceOriginal = value Then Return
                Me.RaiseAndSetIfChanged(_nextcloudReplaceOriginal, value)
                PersistNextcloudSettings()
                _mainVm?.Editor?.RefreshImmichSaveState()
            End Set
        End Property

        Public Property NextcloudCacheMessage As String
            Get
                Return _nextcloudCacheMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_nextcloudCacheMessage, value)
            End Set
        End Property

        Public ReadOnly Property ClearNextcloudCacheCommand As ICommand

        Public Property NextcloudConnectionMessage As String
            Get
                Return _nextcloudConnectionMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_nextcloudConnectionMessage, value)
            End Set
        End Property

        Public Property NextcloudIsTesting As Boolean
            Get
                Return _nextcloudIsTesting
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_nextcloudIsTesting, value)
            End Set
        End Property

        Public ReadOnly Property TestNextcloudConnectionCommand As ICommand

        Public Property ImmichCacheMessage As String
            Get
                Return _immichCacheMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_immichCacheMessage, value)
            End Set
        End Property

        Public ReadOnly Property ClearImmichCacheCommand As ICommand

        ' ── Serverdurchlauf und Aufräumen, je Server ─────────────────────────────────────────────
        '
        ' HIER und nicht im Katalog-Abschnitt: der Katalog beschreibt, was FerrumPix ueber die
        ' EIGENEN Ordner weiss. Was ein Server liefert, gehoert zu diesem Server - wer seine
        ' Zugangsdaten einstellt, findet daneben auch, was davon lokal liegt und wie man es loswird.
        '
        ' DER DURCHLAUF LAEUFT NUR AUF ANSAGE und raeumt NICHTS auf; das Aufraeumen ist ein eigener
        ' Knopf. Warum beides getrennt ist, steht in ServerIndexRunner.
        Public ReadOnly Property ScanImmichMetadataCommand As ICommand
        Public ReadOnly Property ScanNextcloudMetadataCommand As ICommand
        Public ReadOnly Property ScanImmichAiTagsCommand As ICommand
        Public ReadOnly Property ScanNextcloudAiTagsCommand As ICommand
        Public ReadOnly Property SyncNextcloudCatalogToXmpCommand As ICommand
        Public ReadOnly Property SyncLocalAiTagsToXmpCommand As ICommand
        Public ReadOnly Property CancelServerScanCommand As ICommand
        Public ReadOnly Property CleanImmichCatalogCommand As ICommand
        Public ReadOnly Property CleanNextcloudCatalogCommand As ICommand

        Private _serverScanCancellation As System.Threading.CancellationTokenSource
        Private _serverScanMessage As String = ""
        Private _serverScanRunning As Boolean = False

        ''' <summary>Der Fortschritt des laufenden Serverdurchlaufs, als fertiger Satz. EIN Text fuer
        ''' beide Server: es laeuft ohnehin immer nur einer.</summary>
        Public Property ServerScanMessage As String
            Get
                Return _serverScanMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_serverScanMessage, If(value, ""))
            End Set
        End Property

        Public Property ServerScanRunning As Boolean
            Get
                Return _serverScanRunning
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_serverScanRunning, value)
                Me.RaisePropertyChanged(NameOf(CanSyncLocalAiTagsToXmp))
            End Set
        End Property

        ''' <summary>Holt die Einzelheiten aller Aufnahmen eines Servers in den lokalen Index.</summary>
        Private Async Function RunServerScanAsync(immich As Boolean) As Task
            If ServerScanRunning Then Return
            ServerScanRunning = True
            _serverScanCancellation?.Dispose()
            _serverScanCancellation = New System.Threading.CancellationTokenSource()
            Dim token = _serverScanCancellation.Token
            Try
                ' Gedrosselt gemeldet: der Lauf meldet nach jeder Aufnahme, und bei zehntausenden
                ' waere das zehntausend Mal ein Wechsel auf den Bedienfaden.
                Dim last = 0L
                Dim melder As New Progress(Of ServerIndexProgress)(
                    Sub(p)
                        Dim now = Environment.TickCount64
                        If p.Done < p.Total AndAlso now - last < 100 Then Return
                        last = now
                        ServerScanMessage = String.Format(
                            LocalizationService.T("{0} von {1} Aufnahmen"), p.Done, p.Total)
                    End Sub)

                Dim result = If(immich,
                                Await ServerIndexRunner.RunImmichAsync(melder, token),
                                Await ServerIndexRunner.RunNextcloudAsync(melder, token))

                If result.Cancelled Then
                    ServerScanMessage = LocalizationService.T("Abgebrochen")
                ElseIf result.ServerSilent Then
                    ' AUSDRUECKLICH als eigener Fall. "0 Aufnahmen" saehe aus wie "alles erledigt",
                    ' und dann wuerde jemand anschliessend beruhigt aufraeumen.
                    ServerScanMessage = If(String.IsNullOrWhiteSpace(result.ErrorMessage),
                                           LocalizationService.T("Der Server hat keine Aufnahmen genannt. Es wurde nichts geändert."),
                                           result.ErrorMessage)
                Else
                    ServerScanMessage = String.Format(
                        LocalizationService.T("{0} geladen, {1} waren aktuell, {2} fehlgeschlagen"),
                        result.Indexed, result.Unchanged, result.Failed)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ServerScan", ex)
                ServerScanMessage = ex.Message
            Finally
                ServerScanRunning = False
            End Try
        End Function

        Private Async Function RunServerAiTaggingAsync(immich As Boolean) As Task
            If ServerScanRunning Then Return
            ' Der Download ist modal: danach steht alles noch so, wie es beim Klick war.
            If Not Await RequestModelsAsync(LocalizationService.T("Automatische Stichwörter"),
                    {ImageTaggingService.ModelKey, ImageTaggingService.TagsKey, ImageTaggingService.ThresholdsKey}) Then Return
            ServerScanRunning = True
            _serverScanCancellation?.Dispose()
            _serverScanCancellation = New System.Threading.CancellationTokenSource()
            Try
                Dim progress As New Progress(Of ServerIndexProgress)(Sub(p)
                                                                          ServerScanMessage = String.Format(LocalizationService.T("KI-Stichwörter: {0} von {1} Bildern"), p.Done, p.Total)
                                                                      End Sub)
                Dim result = If(immich,
                                Await ServerAiTagRunner.RunImmichAsync(progress, _serverScanCancellation.Token),
                                Await ServerAiTagRunner.RunNextcloudAsync(progress, _serverScanCancellation.Token))
                ServerScanMessage = If(result.Cancelled, LocalizationService.T("Abgebrochen"),
                                       String.Format(LocalizationService.T("{0} Bilder mit KI-Stichwörtern aktualisiert, {1} fehlgeschlagen"), result.Indexed, result.Failed))
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ServerAiTags", ex)
                ServerScanMessage = ex.Message
            Finally
                ServerScanRunning = False
            End Try
        End Function

        ''' <summary>Was der XMP-Lauf fuer ein Serverbild schriebe, und ob der letzte Lauf das schon getan hat.
        ''' Die KI-Begriffe in der Sprache, die fuer XMP gewaehlt ist (wie lokal).</summary>
        Private Shared Function NextcloudXmpSource(photo As NextcloudService.NextcloudPhoto, pseudoPath As String) _
                                                   As (Keywords As List(Of String), Signature As String, NeedsSync As Boolean)
            Dim library = LibraryService.Instance
            Dim keywords = library.GetXmpSubjectKeywords(pseudoPath, library.GetTags(pseudoPath), withAiTags:=True).OrderBy(Function(t) t, StringComparer.OrdinalIgnoreCase).ToList()
            ' Bewusst geleert (dann nicht Nothing) ist etwas anderes als nie gesetzt: nur das eine nimmt den
            ' Wert aus der Datei.
            Dim marks = library.GetSidecarCatalogData(pseudoPath)
            Dim rating = If(marks.Rating.HasValue AndAlso marks.Rating.Value = 0, "0!", marks.Rating.GetValueOrDefault().ToString(CultureInfo.InvariantCulture))
            Dim label = If(marks.ColorLabel Is Nothing, "", If(marks.ColorLabel.Length = 0, "!", marks.ColorLabel))
            Dim signature = String.Join("|", {photo.ETag, rating, label, String.Join(",", keywords)})
            Return (keywords, signature, NextcloudIndexService.Instance.XmpSidecarNeedsSync(NextcloudService.ServerKey, photo.FileId.ToString(CultureInfo.InvariantCulture), signature) OrElse
                    library.GetRemovedKeywords(pseudoPath).Words(KeywordSource.Sidecar).Any())
        End Function

        ''' <summary>Schreibt bewusst den FerrumPix-Katalog nach Nextcloud-XMP. Anders als der
        ''' normale Katalogsync läuft das nie nebenbei: jede Datei bedeutet mehrere Anfragen. Vorhandenes XMP
        ''' wird zuerst geholt und von ExifService nur ergänzt, das Bild selbst nicht heruntergeladen. Was
        ''' nicht gelang, zählt in der Schlussmeldung, gilt nicht als abgeglichen und kommt beim nächsten
        ''' Lauf wieder dran.</summary>
        Private Async Function SyncNextcloudCatalogToXmpAsync() As Task
            If ServerScanRunning OrElse Not NextcloudService.IsConfigured Then Return
            ImageTaggingService.ClearAbandonedWorkCopies()
            ServerScanRunning = True
            _serverScanCancellation?.Dispose()
            _serverScanCancellation = New System.Threading.CancellationTokenSource()
            Dim token = _serverScanCancellation.Token
            Try
                Dim photos As New List(Of NextcloudService.NextcloudPhoto)()
                Dim seen As New HashSet(Of Long)()
                For Each dayEntry In Await NextcloudService.GetDaysAsync(token)
                    For Each photo In Await NextcloudService.GetDayAsync(dayEntry.DayId, token)
                        If photo IsNot Nothing AndAlso seen.Add(photo.FileId) Then photos.Add(photo)
                    Next
                Next
                Dim done = 0, written = 0, failed = 0, conflicts = 0
                Dim paths As New Dictionary(Of Long, String)()
                For index = 0 To photos.Count - 1
                    Dim photo = photos(index)
                    token.ThrowIfCancellationRequested()
                    done += 1
                    ServerScanMessage = String.Format(LocalizationService.T("XMP-Sidecars: {0} von {1}"), done, photos.Count)
                    Dim pseudoPath = NextcloudService.MakePseudoPath(photo.FileId.ToString(CultureInfo.InvariantCulture), photo.DisplayName)
                    Dim source = NextcloudXmpSource(photo, pseudoPath)
                    If Not source.NeedsSync Then Continue For
                    Dim keywords = source.Keywords
                    Dim sourceSignature = source.Signature
                    ' Mit Memories nennt die Liste keinen Pfad. Gefragt wird fuer die naechsten Bilder, die
                    ' geschrieben werden, zusammen; nur was die Suche nicht findet, einzeln.
                    Dim remotePath = photo.FileName
                    If String.IsNullOrWhiteSpace(remotePath) AndAlso Not paths.TryGetValue(photo.FileId, remotePath) Then
                        Dim first = index
                        Dim wanted = Await Task.Run(
                            Function() photos.Skip(first).Where(
                                Function(p) String.IsNullOrWhiteSpace(p.FileName) AndAlso
                                    NextcloudXmpSource(p, NextcloudService.MakePseudoPath(p.FileId.ToString(CultureInfo.InvariantCulture), p.DisplayName)).NeedsSync).
                                Take(NextcloudService.PathBatchSize).Select(Function(p) p.FileId).ToList())
                        Dim found = Await NextcloudService.PathsOfAsync(wanted, token)
                        For Each id In wanted
                            Dim foundPath As String = Nothing
                            paths(id) = If(found.TryGetValue(id, foundPath), foundPath, "")
                        Next
                        paths.TryGetValue(photo.FileId, remotePath)
                    End If
                    If String.IsNullOrWhiteSpace(remotePath) Then
                        remotePath = (Await NextcloudService.GetInfoAsync(photo.FileId.ToString(CultureInfo.InvariantCulture), token))?.FileName
                    End If
                    If String.IsNullOrWhiteSpace(remotePath) Then
                        failed += 1
                        Continue For
                    End If
                    Dim localPath As String = Nothing
                    Try
                        localPath = NextcloudService.NewWorkPath(photo.FileId.ToString(CultureInfo.InvariantCulture), photo.DisplayName)
                        Dim localXmp = localPath & ".xmp"
                        ' Gefunden, nicht gefunden und Fehler getrennt (NextcloudService.FetchXmpSidecarAsync).
                        ' Nach einem Fehler wird NICHTS geschrieben: ein vorhandenes XMP, das gerade
                        ' nicht zu lesen war, ginge sonst mit seinen fremden Feldern verloren.
                        Dim fetched = Await NextcloudService.FetchXmpSidecarAsync(remotePath, localXmp, token)
                        If fetched.State = NextcloudService.SidecarFetchState.Failed Then
                            failed += 1
                            Continue For
                        End If
                        Dim createIfMissing = AppSettingsService.Load().CreateXmpSidecarIfMissing
                        ' Was andere dort an Stichwörtern vergeben haben, bleibt stehen.
                        Dim merged = LibraryService.Instance.MergeServerXmpKeywords(pseudoPath, keywords, KeywordImportService.ReadSidecarKeywords(localPath),
                            NextcloudIndexService.Instance.GetXmpSidecarOwnKeywords(NextcloudService.ServerKey, photo.FileId.ToString(CultureInfo.InvariantCulture)))
                        ' Ohne eigene Bewertung bleibt die der Beistelldatei stehen.
                        If Not ExifService.WriteXmpCatalogSidecar(localPath, LibraryService.Instance.GetSidecarCatalogData(pseudoPath).Rating, XmpSidecarService.LabelToXmpWord(LibraryService.Instance.GetColorLabel(pseudoPath)), merged.All, createIfMissing:=createIfMissing,
                                                                  removedKeywords:=merged.Removed,
                                                                  ownKeywords:=LibraryService.Instance.GetTags(pseudoPath), formerKeywords:=merged.Former,
                                                                  labelScope:=LibraryService.Instance.XmpLabelScopeOf(pseudoPath, Nothing, labelChanged:=False)) Then
                            ' Ohne Beistelldatei und ohne den Schalter zum Anlegen ist nichts zu schreiben.
                            If fetched.State = NextcloudService.SidecarFetchState.Found OrElse createIfMissing Then failed += 1
                            Continue For
                        End If
                        Dim xmpPath = XmpSidecarService.FindSidecar(localPath)
                        If String.IsNullOrWhiteSpace(xmpPath) Then
                            failed += 1
                            Continue For
                        End If
                        ' Zurück nur mit Bedingung: unter dem gefundenen Namen auf denselben Stand,
                        ' neu nur, wo inzwischen nichts liegt. Ein Konflikt zählt nicht als
                        ' abgeglichen, der nächste Lauf versucht es mit frischem Stand.
                        ' Der Pfad wurde vorher erfragt: liegt dort inzwischen ein anderes Bild, gehoert die
                        ' XMP daneben ihm.
                        Dim idThere = Await NextcloudService.GetFileIdAsync(remotePath, token)
                        If Not String.Equals(idThere, photo.FileId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) Then
                            If String.IsNullOrEmpty(idThere) Then failed += 1 Else conflicts += 1
                            Continue For
                        End If
                        Dim put = Await NextcloudService.PutXmpSidecarAsync(xmpPath, remotePath, fetched, token)
                        If put.Ok Then
                            NextcloudIndexService.Instance.MarkXmpSidecarSynced(NextcloudService.ServerKey, photo.FileId.ToString(CultureInfo.InvariantCulture), sourceSignature, merged.Ours)
                            LibraryService.Instance.ForgetRemovedServerXmpKeywords(pseudoPath)
                            written += 1
                        ElseIf put.Conflict Then
                            conflicts += 1
                        Else
                            failed += 1
                        End If
                    Finally
                        Try
                            If Not String.IsNullOrWhiteSpace(localPath) AndAlso File.Exists(localPath) Then File.Delete(localPath)
                            If Not String.IsNullOrWhiteSpace(localPath) AndAlso File.Exists(localPath & ".xmp") Then File.Delete(localPath & ".xmp")
                            If Not String.IsNullOrWhiteSpace(localPath) AndAlso File.Exists(Path.ChangeExtension(localPath, ".xmp")) Then File.Delete(Path.ChangeExtension(localPath, ".xmp"))
                        Catch ex As Exception
                            DiagnosticLogService.LogException("Settings.NextcloudXmpTempAufräumen", ex)
                        End Try
                    End Try
                Next
                ServerScanMessage = If(failed + conflicts = 0,
                    String.Format(LocalizationService.T("{0} XMP-Sidecars synchronisiert"), written),
                    String.Format(LocalizationService.T("{0} XMP-Sidecars synchronisiert, {1} nicht lesbar oder nicht schreibbar, {2} inzwischen auf dem Server geändert"),
                                  written, failed, conflicts))
            Catch ex As OperationCanceledException
                ServerScanMessage = LocalizationService.T("Abgebrochen")
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.NextcloudXmp", ex)
                ServerScanMessage = ex.Message
            Finally
                ServerScanRunning = False
            End Try
        End Function

        ''' <summary>Schreibt bereits vorliegende lokale KI-Tags nach den Schaltern in Beistelldatei
        ''' und Bilddatei, ohne das Modell erneut zu starten. Der Knopf ist das Gegenstück zum
        ''' Nextcloud-Sync für den Fall, dass ein Schalter erst nach einem Kataloglauf eingeschaltet
        ''' wurde, und nach einem Wechsel der Sprache der Weg, die Dateien neu zu schreiben. Fortschritt und
        ''' Ergebnis stehen auf der Seite Katalog (<see cref="AiTagsXmpSyncMessage"/>); gesperrt
        ''' wird über denselben Merker wie die Serverläufe.</summary>
        Private Async Function SyncLocalAiTagsToXmpAsync() As Task
            If ServerScanRunning OrElse Not WritesAiTagsToAnyFile Then Return
            ServerScanRunning = True
            AiTagsXmpSyncRunning = True
            _serverScanCancellation?.Dispose()
            _serverScanCancellation = New System.Threading.CancellationTokenSource()
            Dim token = _serverScanCancellation.Token
            Try
                AiTagsXmpSyncMessage = LocalizationService.T("KI-Stichwörter werden geschrieben…")
                ' Gedrosselt wie beim Serverlauf: gemeldet wird nach jedem Bild.
                Dim last = 0L
                Dim reporter As New Progress(Of ServerIndexProgress)(
                    Sub(p)
                        Dim now = Environment.TickCount64
                        If p.Done < p.Total AndAlso now - last < 100 Then Return
                        last = now
                        AiTagsXmpSyncMessage = String.Format(LocalizationService.T("KI-Stichwörter: {0} von {1} Bildern"), p.Done, p.Total)
                    End Sub)
                Dim synced = Await Task.Run(Function() LibraryService.Instance.SyncAllAiTagsToXmp(token, reporter), token)
                AiTagsXmpSyncMessage = String.Format(LocalizationService.T("{0} Bilder mit KI-Stichwörtern synchronisiert"), synced)
            Catch ex As OperationCanceledException
                AiTagsXmpSyncMessage = LocalizationService.T("Abgebrochen")
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.LocalAiTagsXmp", ex)
                AiTagsXmpSyncMessage = ex.Message
            Finally
                AiTagsXmpSyncRunning = False
                ServerScanRunning = False
            End Try
        End Function

        ''' <summary>Entfernt die lokalen Katalogdaten der Bilder EINES Servers und leert seinen
        ''' Metadaten-Index. Bewusst getrennt vom Durchlauf - siehe
        ''' LibraryService.DeleteServerCatalogData.</summary>
        Private Sub CleanServerCatalog(immich As Boolean)
            Dim removed = LibraryService.Instance.DeleteServerCatalogData(
                If(immich, "immich://", NextcloudService.PseudoScheme))
            Dim indexEntries = If(immich,
                                  ImmichIndexService.Instance.Clear(),
                                  NextcloudIndexService.Instance.Clear())
            Dim text = String.Format(
                LocalizationService.T("{0} Katalogeinträge und {1} Indexeinträge entfernt"),
                removed, indexEntries)
            If immich Then ImmichCacheMessage = text Else NextcloudCacheMessage = text
        End Sub

        Public Property ImmichIsTesting As Boolean
            Get
                Return _immichIsTesting
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_immichIsTesting, value)
            End Set
        End Property

        Public ReadOnly Property TestImmichConnectionCommand As ICommand

        Public ReadOnly Property FetchModelCommand As ICommand
        Public ReadOnly Property CancelModelDownloadCommand As ICommand
        Public ReadOnly Property ResetCommand As ICommand
        Public ReadOnly Property ApplyCommand As ICommand
        Public ReadOnly Property CancelCommand As ICommand
        Public ReadOnly Property SetThemeModeCommand As ICommand
        Public ReadOnly Property SetWindowButtonsSideCommand As ICommand
        Public ReadOnly Property SetAccentColorCommand As ICommand
        Public ReadOnly Property SetAccentStrengthCommand As ICommand
        Public ReadOnly Property SetStartupImageModeCommand As ICommand
        Public ReadOnly Property SetFontSizeOffsetCommand As ICommand
        Public ReadOnly Property SetGalleryOpenTargetCommand As ICommand
        Public ReadOnly Property SetStartupNoImageModeCommand As ICommand
        Public ReadOnly Property SetGalleryViewModeCommand As ICommand
        Public ReadOnly Property SetTileMarkCommand As ICommand
        Public ReadOnly Property SetGalleryTimelineModeCommand As ICommand
        Public ReadOnly Property SetGalleryStartupFolderModeCommand As ICommand
        Public ReadOnly Property SetViewerFitBehaviorCommand As ICommand
        Public ReadOnly Property SetViewerFilmstripPositionCommand As ICommand
        Public ReadOnly Property SetEditorFilmstripPositionCommand As ICommand
        Public ReadOnly Property SetFullscreenFilmstripPositionCommand As ICommand
        Public ReadOnly Property SetViewerDoubleClickTargetCommand As ICommand
        Public ReadOnly Property SetEditorHomeTargetCommand As ICommand
        Public ReadOnly Property SetEditorFitBehaviorCommand As ICommand
        Public ReadOnly Property SetDefaultSaveFormatCommand As ICommand
        Public ReadOnly Property SetEditorStartupToolCommand As ICommand
        Public ReadOnly Property SetEditorToolSelectorModeCommand As ICommand
        Public ReadOnly Property SetEditorToolSelectorSideCommand As ICommand
        Public ReadOnly Property SetEditorAdjustmentsPanelSideCommand As ICommand
        Public ReadOnly Property SetEditorAdjustmentsScrollBarCommand As ICommand
        Public ReadOnly Property SetPsdTextImportCommand As ICommand
        Public ReadOnly Property MoveEditorToolGroupUpCommand As ICommand
        Public ReadOnly Property MoveEditorToolGroupDownCommand As ICommand
        Public ReadOnly Property MoveCompactGroupUpCommand As ICommand
        Public ReadOnly Property MoveCompactGroupDownCommand As ICommand
        Public ReadOnly Property ResetCompactGroupOrderCommand As ICommand
        Public ReadOnly Property ToggleCompactGroupVisibilityCommand As ICommand
        Public ReadOnly Property SetLanguageModeCommand As ICommand
        Public ReadOnly Property SetTransparencyBackgroundModeCommand As ICommand
        Public ReadOnly Property CheckGpuAccelerationCommand As ICommand
        Public ReadOnly Property CheckGpuImageProcessingCommand As ICommand
        Public ReadOnly Property RemoveModelCommand As ICommand
        Public ReadOnly Property CleanupDatabaseCommand As ICommand
        Public ReadOnly Property RefreshThumbnailCacheCommand As ICommand

        ''' <summary>Zustand und Fortschritt der beiden Aufraeumwege - „Datenbank bereinigen" und das
        ''' Aufraeumen gewaehlter Ordner. Eigenes Objekt und keine Handvoll Eigenschaften hier:
        ''' Drossel und Dispatcher-Wechsel stehen damit an derselben Stelle wie beim Katalogindex und
        ''' bei der Gesichtssuche.</summary>
        Public ReadOnly Property Cleanup As New CatalogCleanupViewModel()

        ''' <summary>Sichern und Wiederherstellen; die Dialoge stehen im Hauptfenster.</summary>
        Public ReadOnly Property BackupCommand As ICommand = ReactiveCommand.CreateFromTask(
            Function() If(_mainVm Is Nothing, Task.CompletedTask, _mainVm.ShowBackupDialogAsync()))

        Public ReadOnly Property RestoreCommand As ICommand = ReactiveCommand.CreateFromTask(
            Function() If(_mainVm Is Nothing, Task.CompletedTask, _mainVm.ShowRestoreDialogAsync()))

        ''' <summary>Die Wege der gruppierten Ordnerliste: je Zeile aufraeumen, ueberwachen an und
        ''' aus, aufklappen, und dieselben drei Aufraeum-Wege ueber die ganze gefilterte Menge.</summary>
        Public ReadOnly Property CleanRowCatalogCommand As ICommand
        Public ReadOnly Property CleanRowThumbnailsCommand As ICommand
        Public ReadOnly Property CleanRowBothCommand As ICommand
        Public ReadOnly Property ToggleFolderRowCommand As ICommand
        Public ReadOnly Property WatchFolderRowCommand As ICommand
        Public ReadOnly Property UnwatchFolderRowCommand As ICommand
        Public ReadOnly Property CleanFilteredCatalogCommand As ICommand
        Public ReadOnly Property CleanFilteredThumbnailsCommand As ICommand
        Public ReadOnly Property CleanFilteredBothCommand As ICommand
        Public ReadOnly Property ClearFolderFilterCommand As ICommand

        ''' <summary>Gesichter suchen - fuer eine Zeile und fuer die gefilterte Menge.</summary>
        Public ReadOnly Property ScanFacesRowCommand As ICommand
        Public ReadOnly Property RunAiTaggingRowCommand As ICommand
        Public ReadOnly Property ScanFacesFilteredCommand As ICommand

        Public Property ThumbnailCacheFolders As ObservableCollection(Of ThumbnailCacheFolderInfo)

        ' --- Die Ordnerliste ---------------------------------------------------------------------
        '
        ' EINE Liste fuer beides: die ueberwachten Ordner und die, zu denen Daten abgelegt sind.
        ' Vorher standen sie in zwei Abschnitten, und dieselbe Frage - "was weiss FerrumPix ueber
        ' diesen Ordner" - war an zwei Stellen zu beantworten.
        '
        ' GRUPPIERT nach ueberwachter Wurzel, weil ein Fotobestand vierstellig viele Ordner hat
        ' (gemessen 1800 bei einem Nutzer). Flach waeren das 1800 Zeilen, in denen die paar Wurzeln
        ' untergehen. Die Wurzel traegt die Summe, aufklappen zeigt die einzelnen.

        ''' <summary>Die Zeilen, die gerade zu sehen sind - gefiltert und mit den aufgeklappten
        ''' Gruppen. Die Liste in der Ansicht virtualisiert; hier steht trotzdem nur, was sichtbar
        ''' sein soll, denn eine zugeklappte Gruppe hat keine sichtbaren Kinder.</summary>
        Public ReadOnly Property FolderRows As New ObservableCollection(Of CatalogFolderRow)()

        Private _folderFilter As String = ""
        Private _folderRowsAreStale As Boolean

        ''' <summary>Der Filter ueber die Ordnerliste. Verglichen wird der GANZE Pfad, ohne Gross-
        ''' und Kleinschreibung: "nas" soll /mnt/nas/Fotos finden, und der Ordnername allein steht
        ''' bei einem Jahresordner ohnehin nur als Zahl da.</summary>
        Public Property FolderFilter As String
            Get
                Return _folderFilter
            End Get
            Set(value As String)
                Dim wanted = If(value, "")
                If String.Equals(_folderFilter, wanted, StringComparison.Ordinal) Then Return
                Me.RaiseAndSetIfChanged(_folderFilter, wanted)
                RebuildFolderRows()
            End Set
        End Property

        Public ReadOnly Property HasFolderFilter As Boolean
            Get
                Return _folderFilter.Trim().Length > 0
            End Get
        End Property

        ''' <summary>Die ECHTEN Ordner hinter den gerade sichtbaren Zeilen - ohne Ueberschriften und
        ''' ohne Doppelte. Auf genau diese Menge wirken die Sammelaktionen.
        '''
        ''' Ueber die MITGLIEDER und nicht ueber die sichtbaren Zeilen: eine zugeklappte Wurzel ist
        ''' EINE Zeile und meint trotzdem alle Ordner darunter. Wer nach "2024" filtert und dann
        ''' aufraeumt, meint alle Treffer und nicht die drei, die er gerade sieht.</summary>
        Private Function FilteredFolderTargets() As List(Of ThumbnailCacheFolderInfo)
            Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim result As New List(Of ThumbnailCacheFolderInfo)()
            For Each row In FolderRows
                For Each member In row.Members
                    If member Is Nothing OrElse String.IsNullOrEmpty(member.FolderPath) Then Continue For
                    If seen.Add(member.FolderPath) Then result.Add(member)
                Next
            Next
            Return result
        End Function

        ''' <summary>Wie viele Ordner eine Sammelaktion gerade traefe. Steht im Knopf und in der
        ''' Rueckfrage - "alles" ist keine Zahl, mit der man abwaegen kann.</summary>
        Public ReadOnly Property FilteredFolderCount As Integer
            Get
                Return FilteredFolderTargets().Count
            End Get
        End Property

        ''' <summary>Was ueber der Liste steht: wie viele Ordner sie zeigt und was sie belegen.</summary>
        Public ReadOnly Property FolderSummaryText As String
            Get
                If _isThumbnailCacheRefreshing Then Return LocalizationService.T("Ordner werden ermittelt...")
                Dim targets = FilteredFolderTargets()
                If targets.Count = 0 Then
                    Return If(HasFolderFilter,
                              LocalizationService.T("Kein Ordner passt zur Suche"),
                              LocalizationService.T("FerrumPix hat zu keinem Ordner Daten abgelegt."))
                End If
                Return String.Format(LocalizationService.T("{0} Ordner · {1} Vorschaubilder · {2} · {3} Katalogeinträge"),
                                     targets.Count.ToString("N0"),
                                     targets.Sum(Function(t) t.ThumbnailCount).ToString("N0"),
                                     FormatBytes(targets.Sum(Function(t) CLng(t.SizeBytes))),
                                     targets.Sum(Function(t) t.CatalogCount).ToString("N0"))
            End Get
        End Property

        ''' <summary>Baut die sichtbaren Zeilen neu.
        '''
        ''' Der Aufklappzustand ueberlebt das: er haengt am PFAD und nicht am Zeilenobjekt, denn nach
        ''' jedem Aufraeumen entstehen die Zeilen neu, und eine Gruppe, die sich dabei von selbst
        ''' wieder zuklappt, waere beim Durchsehen einer langen Liste unbrauchbar.</summary>
        Private _expandedPaths As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

        Private Sub RebuildFolderRows()
            Dim filter = _folderFilter.Trim()
            Dim passt = Function(path As String) filter.Length = 0 OrElse
                                                 If(path, "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0

            ' Die ueberwachten Wurzeln, laengste zuerst: liegt eine Wurzel unter einer anderen,
            ' gehoert ein Ordner der ENGEREN. Normalisiert kommt das zwar nicht vor, aber die Liste
            ' der Einstellungen kann von Hand bearbeitet worden sein.
            Dim roots = CatalogWatchFolders.
                        Where(Function(f) Not String.IsNullOrWhiteSpace(f)).
                        OrderByDescending(Function(f) f.Length).ToList()

            Dim byRoot As New Dictionary(Of String, List(Of ThumbnailCacheFolderInfo))(StringComparer.OrdinalIgnoreCase)
            For Each root In roots
                byRoot(root) = New List(Of ThumbnailCacheFolderInfo)()
            Next
            Dim others As New List(Of ThumbnailCacheFolderInfo)()

            For Each info In ThumbnailCacheFolders
                If info Is Nothing Then Continue For
                ' Der Papierkorb gehoert nicht in diese Liste. Neu kommt seit dem Riegel in
                ' SetExifData nichts mehr hinein; was aus der Zeit davor noch im Katalog steht,
                ' raeumt "Datenbank bereinigen" weg (siehe PurgeOrphanedRecords). Die
                ' Systemordner von NAS und Betriebssystem ("@eaDir", "#snapshot") ebenso.
                If FileOperationPolicy.IsTrashOrSystemFolder(info.FolderPath) Then Continue For
                ' Versteckte Ordner ebenso, solange "Versteckte Ordner anzeigen" aus ist. Was dort
                ' noch steht, raeumt der Start weg (HiddenFolderCleanup); Eintraege mit eigenen
                ' Angaben bleiben dabei im Katalog, sollen hier aber nicht auftauchen.
                If Not _showHiddenFolders AndAlso FileOperationPolicy.IsHiddenFolderChain(info.FolderPath) Then Continue For
                Dim root = roots.FirstOrDefault(Function(r) PathIdentity.IsAncestorOrSelf(r, info.FolderPath))
                If root Is Nothing Then others.Add(info) Else byRoot(root).Add(info)
            Next

            FolderRows.Clear()

            ' Die Wurzeln nach dem Ordnernamen wie in der Galerie (SyncExtraFolderRoots) und auf der
            ' mobilen Seite, bei gleichem Namen nach dem Pfad. Die Reihenfolge des Eintragens sagt
            ' nichts, und bei vielen Ordnern sucht man sonst. Die gespeicherte Liste bleibt
            ' unberuehrt, sortiert wird nur die Anzeige.
            For Each root In CatalogWatchFolders.Where(Function(f) Not String.IsNullOrWhiteSpace(f)).
                                                 OrderBy(Function(f) WatchRootLabel(f), FileNameOrder.Current).
                                                 ThenBy(Function(f) f, FileNameOrder.Current)
                Dim members = If(byRoot.ContainsKey(root), byRoot(root), New List(Of ThumbnailCacheFolderInfo)())
                Dim treffer = members.Where(Function(m) passt(m.FolderPath)).ToList()
                ' Eine Wurzel bleibt stehen, wenn SIE passt - auch ohne passende Unterordner. Sonst
                ' verschwaende ein eingetragener Ordner aus der Liste, sobald man nach ihm sucht.
                Dim rootPasst = passt(root)
                If Not rootPasst AndAlso treffer.Count = 0 Then Continue For
                If rootPasst Then treffer = members

                Dim row As New CatalogFolderRow With {
                    .Actions = Me,
                    .Kind = CatalogFolderRowKind.WatchedRoot,
                    .Path = root,
                    .Depth = 0,
                    .ThumbnailCount = treffer.Sum(Function(m) m.ThumbnailCount),
                    .SizeBytes = treffer.Sum(Function(m) CLng(m.SizeBytes)),
                    .CatalogCount = treffer.Sum(Function(m) m.CatalogCount),
                    .ChildCount = treffer.Count,
                    .Exists = IO.Directory.Exists(root),
                    .Members = treffer}
                ' Wer gefiltert hat, will die Treffer SEHEN und nicht erst aufklappen.
                row.IsExpanded = _expandedPaths.Contains(root) OrElse (filter.Length > 0 AndAlso treffer.Count > 0)
                FolderRows.Add(row)
                If row.IsExpanded Then AddChildRows(treffer)
            Next

            Dim othersTreffer = others.Where(Function(m) passt(m.FolderPath)).ToList()
            If othersTreffer.Count > 0 Then
                Dim header As New CatalogFolderRow With {
                    .Actions = Me,
                    .Kind = CatalogFolderRowKind.OtherHeader,
                    .Depth = 0,
                    .ThumbnailCount = othersTreffer.Sum(Function(m) m.ThumbnailCount),
                    .SizeBytes = othersTreffer.Sum(Function(m) CLng(m.SizeBytes)),
                    .CatalogCount = othersTreffer.Sum(Function(m) m.CatalogCount),
                    .ChildCount = othersTreffer.Count,
                    .Members = othersTreffer}
                header.IsExpanded = _expandedPaths.Contains(OtherHeaderKey) OrElse filter.Length > 0
                FolderRows.Add(header)
                If header.IsExpanded Then AddChildRows(othersTreffer)
            End If

            RaiseFolderListChanged()
        End Sub

        ''' <summary>Der Platzhalter-Schluessel der Ueberschrift im Aufklapp-Gedaechtnis. Sie hat
        ''' keinen Pfad, braucht aber denselben Merker wie die Wurzeln.</summary>
        Private Const OtherHeaderKey As String = ":weitere:"

        ''' <summary>Der Name, nach dem eine ueberwachte Wurzel steht: der Ordnername ohne
        ''' Schlusstrenner, fuer eine Laufwerkswurzel der ganze Pfad (wie SyncExtraFolderRoots).</summary>
        Private Shared Function WatchRootLabel(path As String) As String
            Dim trimmed = If(path, "").TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Dim name = IO.Path.GetFileName(trimmed)
            Return If(String.IsNullOrWhiteSpace(name), If(path, ""), name)
        End Function

        Private Sub AddChildRows(members As IEnumerable(Of ThumbnailCacheFolderInfo))
            ' Mit derselben Ordnung wie Galerie und Wurzeln (FileNameOrder: Zahlen nach ihrem Wert).
            For Each member In members.OrderBy(Function(m) m.FolderPath, FileNameOrder.Current)
                FolderRows.Add(New CatalogFolderRow With {
                    .Actions = Me,
                    .Kind = CatalogFolderRowKind.Folder,
                    .Path = member.FolderPath,
                    .Depth = 1,
                    .ThumbnailCount = member.ThumbnailCount,
                    .SizeBytes = member.SizeBytes,
                    .CatalogCount = member.CatalogCount,
                    .Exists = member.Exists,
                    .Members = New List(Of ThumbnailCacheFolderInfo) From {member}})
            Next
        End Sub

        Private Sub RaiseFolderListChanged()
            Me.RaisePropertyChanged(NameOf(FolderSummaryText))
            Me.RaisePropertyChanged(NameOf(FilteredFolderCount))
            Me.RaisePropertyChanged(NameOf(HasFolderFilter))
            Me.RaisePropertyChanged(NameOf(HasFolderRows))
            Me.RaisePropertyChanged(NameOf(IsFolderSurveyRunning))
            Me.RaisePropertyChanged(NameOf(CanRunFolderActions))
        End Sub

        Public ReadOnly Property HasFolderRows As Boolean
            Get
                Return FolderRows.Count > 0
            End Get
        End Property

        ''' <summary>Wird gerade erhoben, was FerrumPix ueber die Ordner weiss?
        '''
        ''' NUTZERBEFUND: bei 1800 Ordnern dauert die Erhebung spuerbar, und bis dahin zeigt die
        ''' Liste den Stand von davor - beim ersten Oeffnen also fast nichts. Die Aktionen waren
        ''' trotzdem bedienbar, und ein Klick auf "Beides" raeumte damit auf einer HALBEN Liste auf;
        ''' danach tauchten die uebrigen Ordner auf, als waeren sie neu dazugekommen.
        '''
        ''' Gesperrt statt nur beschriftet: der Text darueber sagt zwar "Ordner werden ermittelt",
        ''' aber wer auf einen Knopf zielt, liest ihn nicht.</summary>
        Public ReadOnly Property IsFolderSurveyRunning As Boolean
            Get
                Return _isThumbnailCacheRefreshing
            End Get
        End Property

        ''' <summary>Sind die Aktionen bedienbar? Nur mit fertiger Erhebung, mit Zeilen und solange
        ''' kein Aufraeumen laeuft.
        '''
        ''' Der letzte Punkt ist nicht Kosmetik: es darf ohnehin nur EINES laufen, ein zweiter
        ''' Anlauf wird vom Riegel abgewiesen - aber still. Ein Knopf, der sich druecken laesst und
        ''' nichts tut, ist schlimmer als ein grauer.</summary>
        Public ReadOnly Property CanRunFolderActions As Boolean
            Get
                Return Not _isThumbnailCacheRefreshing AndAlso FolderRows.Count > 0 AndAlso Not Cleanup.IsRunning
            End Get
        End Property

        ''' <summary>Eine Gruppe auf- oder zuklappen. Der Zustand liegt am PFAD, damit er den
        ''' Neuaufbau nach einem Aufraeumen ueberlebt.</summary>
        Public Sub ToggleFolderRow(row As CatalogFolderRow)
            If row Is Nothing OrElse Not row.CanExpand Then Return
            Dim key = If(row.Kind = CatalogFolderRowKind.OtherHeader, OtherHeaderKey, row.Path)
            If _expandedPaths.Contains(key) Then _expandedPaths.Remove(key) Else _expandedPaths.Add(key)
            RebuildFolderRows()
        End Sub

        ''' <summary>Der Katalogindex - dasselbe Objekt, das auch die Fusszeile der Galerie zeigt.
        ''' Fortschritt und Knoepfe haengen daran.</summary>
        Public ReadOnly Property CatalogIndex As CatalogIndexViewModel
            Get
                Dim index = _mainVm?.CatalogIndex
                ' Beim ERSTEN Zugriff anhaengen, nicht im Konstruktor: dieses ViewModel entsteht als
                ' erstes im Hauptfenster, der Katalogindex erst danach. Ohne das Abo bliebe der
                ' Menueeintrag fuer die Ordner-Nachanalyse waehrend eines laufenden Index klickbar
                ' (siehe CanRunAiTagging).
                If index IsNot Nothing AndAlso Not _catalogIndexObserved Then
                    _catalogIndexObserved = True
                    AddHandler index.PropertyChanged, AddressOf OnCatalogIndexChanged
                End If
                Return index
            End Get
        End Property

        Private _catalogIndexObserved As Boolean

        Private Sub OnCatalogIndexChanged(sender As Object, e As ComponentModel.PropertyChangedEventArgs)
            If e.PropertyName = NameOf(CatalogIndexViewModel.IsRunning) Then
                Me.RaisePropertyChanged(NameOf(CanRunAiTagging))
            End If
        End Sub

        ''' <summary>Die Gesichtssuche ueber dieselben Ordner - eigener Lauf, eigene Knoepfe.</summary>
        Public ReadOnly Property FaceIndex As FaceIndexViewModel
            Get
                Return _mainVm?.FaceIndex
            End Get
        End Property

        ''' <summary>Die Ordner, die der Katalogindex durchgeht - samt Unterordnern.</summary>
        Public ReadOnly Property CatalogWatchFolders As ObservableCollection(Of String)

        ''' <summary>Kurz nach dem Start von selbst indizieren.</summary>
        Public Property CatalogIndexOnStartup As Boolean
            Get
                Return _catalogIndexOnStartup
            End Get
            Set(value As Boolean)
                If _catalogIndexOnStartup = value Then Return
                Me.RaiseAndSetIfChanged(_catalogIndexOnStartup, value)
                SaveCatalogIndexSettings()
            End Set
        End Property

        Private _catalogIndexIntervalOptions As IReadOnlyList(Of CatalogIndexIntervalOption)

        ''' <summary>Die Stufen des regelmaessigen Index fuer die Auswahl. Ihr Name wird beim Lesen
        ''' uebersetzt; nach einem Sprachwechsel entsteht die Liste neu (RefreshLocalization), sonst
        ''' behielte die offene Auswahl die alte Sprache.</summary>
        Public ReadOnly Property CatalogIndexIntervalOptions As IReadOnlyList(Of CatalogIndexIntervalOption)
            Get
                If _catalogIndexIntervalOptions Is Nothing Then
                    _catalogIndexIntervalOptions = AppSettingsService.CatalogIndexIntervalChoices.
                        Select(Function(m) New CatalogIndexIntervalOption With {.Minutes = m}).ToList()
                End If
                Return _catalogIndexIntervalOptions
            End Get
        End Property

        ''' <summary>Den Index in festem Abstand erneut laufen lassen. Wie der Schalter darueber
        ''' sofort gespeichert und deshalb weder im Schnappschuss fuers Abbrechen noch in "Auf
        ''' Standard zuruecksetzen": ein Zuruecksetzen schriebe ihn sofort, ein Abbrechen danach
        ''' holte ihn nicht zurueck.</summary>
        Public Property SelectedCatalogIndexInterval As CatalogIndexIntervalOption
            Get
                Return CatalogIndexIntervalOptions.FirstOrDefault(Function(o) o.Minutes = _catalogIndexIntervalMinutes)
            End Get
            Set(value As CatalogIndexIntervalOption)
                If value Is Nothing OrElse value.Minutes = _catalogIndexIntervalMinutes Then Return
                _catalogIndexIntervalMinutes = value.Minutes
                Me.RaisePropertyChanged(NameOf(SelectedCatalogIndexInterval))
                SaveCatalogIndexSettings()
                CatalogIndex?.ApplyRepeatInterval()
            End Set
        End Property

        Private _catalogIndexIntervalMinutes As Integer

        ''' <summary>Schaltet die lokale Bildanalyse für den Katalog ein. Das Modell allein reicht
        ''' nicht: der Bestand wird erst auf diese ausdrückliche Entscheidung hin analysiert.</summary>
        Public Property AiTaggingEnabled As Boolean
            Get
                Return _aiTaggingEnabled
            End Get
            Set(value As Boolean)
                If _aiTaggingEnabled = value Then Return
                Me.RaiseAndSetIfChanged(_aiTaggingEnabled, value)
                Me.RaisePropertyChanged(NameOf(CanRunAiTagging))
                SaveCatalogIndexSettings()
                ' Beim Einschalten die Laufzeit laden und melden, wenn sie nicht geht; dann geht der
                ' Schalter wieder aus. Nicht beim Zuruecknehmen der Einstellungen.
                If value AndAlso Not _restoringSnapshot Then
                    Dim ignoriert = SwitchOffUnlessRuntimeAsync(LocalizationService.T("Automatische KI-Stichwörter"),
                                                                Sub() AiTaggingEnabled = False)
                End If
            End Set
        End Property

        ''' <summary>Gezieltes Nachholen läuft nur, wenn die automatische Bildanalyse wirklich
        ''' aktiviert und das Modell installiert ist. Sonst wäre der Menüeintrag ein Knopf ohne
        ''' Ergebnis.</summary>
        Public ReadOnly Property CanRunAiTagging As Boolean
            Get
                Return ImageTaggingService.Enabled AndAlso CatalogIndex IsNot Nothing AndAlso Not CatalogIndex.IsRunning
            End Get
        End Property

        Public Property AiTaggingMaximumTags As Integer
            Get
                Return _aiTaggingMaximumTags
            End Get
            Set(value As Integer)
                value = Math.Max(1, Math.Min(50, value))
                If _aiTaggingMaximumTags = value Then Return
                Me.RaiseAndSetIfChanged(_aiTaggingMaximumTags, value)
                SaveCatalogIndexSettings()
            End Set
        End Property

        Public Property AiTaggingMinimumConfidence As Integer
            Get
                Return _aiTaggingMinimumConfidence
            End Get
            Set(value As Integer)
                value = Math.Max(0, Math.Min(100, value))
                If _aiTaggingMinimumConfidence = value Then Return
                Me.RaiseAndSetIfChanged(_aiTaggingMinimumConfidence, value)
                SaveCatalogIndexSettings()
            End Set
        End Property

        Public Property WriteAiTagsToXmp As Boolean
            Get
                Return _writeAiTagsToXmp
            End Get
            Set(value As Boolean)
                If _writeAiTagsToXmp = value Then Return
                Me.RaiseAndSetIfChanged(_writeAiTagsToXmp, value)
                RaiseAiTagFileSwitches()
                SaveCatalogIndexSettings()
            End Set
        End Property

        ''' <summary>KI-Stichwörter als XMP in die Bilddatei (JPEG, PNG, WebP).</summary>
        Public Property WriteAiTagsToFileXmp As Boolean
            Get
                Return _writeAiTagsToFileXmp
            End Get
            Set(value As Boolean)
                If _writeAiTagsToFileXmp = value Then Return
                Me.RaiseAndSetIfChanged(_writeAiTagsToFileXmp, value)
                RaiseAiTagFileSwitches()
                SaveCatalogIndexSettings()
            End Set
        End Property

        ''' <summary>KI-Stichwörter als IPTC in die Bilddatei, nur JPEG.</summary>
        Public Property WriteAiTagsToFileIptc As Boolean
            Get
                Return _writeAiTagsToFileIptc
            End Get
            Set(value As Boolean)
                If _writeAiTagsToFileIptc = value Then Return
                Me.RaiseAndSetIfChanged(_writeAiTagsToFileIptc, value)
                RaiseAiTagFileSwitches()
                SaveCatalogIndexSettings()
            End Set
        End Property

        ''' <summary>Gehen KI-Stichwörter überhaupt in eine Datei, neben das Bild oder hinein? Davon
        ''' hängen die Sprachwahl und das Nachtragen ab.</summary>
        Public ReadOnly Property WritesAiTagsToAnyFile As Boolean
            Get
                Return _writeAiTagsToXmp OrElse _writeAiTagsToFileXmp OrElse _writeAiTagsToFileIptc
            End Get
        End Property

        Private Sub RaiseAiTagFileSwitches()
            Me.RaisePropertyChanged(NameOf(WritesAiTagsToAnyFile))
            Me.RaisePropertyChanged(NameOf(CanSyncLocalAiTagsToXmp))
        End Sub

        ''' <summary>KI-Stichwörter in der Sprache der Oberfläche anzeigen. Aus zeigt sie englisch;
        ''' die Suche findet weiter beide Sprachen, die Sprache in den Dateien bleibt eigene Wahl.</summary>
        Public Property TranslateAiTags As Boolean
            Get
                Return _translateAiTags
            End Get
            Set(value As Boolean)
                If _translateAiTags = value Then Return
                Me.RaiseAndSetIfChanged(_translateAiTags, value)
                SaveCatalogIndexSettings()
                AiTagLocalizationService.RaiseDisplayChanged()
            End Set
        End Property

        Private _translateAiTags As Boolean = True

        Public ReadOnly Property CanSyncLocalAiTagsToXmp As Boolean
            Get
                Return WritesAiTagsToAnyFile AndAlso Not ServerScanRunning
            End Get
        End Property

        ''' <summary>Die Auswahl der Sprache für KI-Stichwörter in Dateien: Englisch und jede Sprache mit
        ''' Wörterbuch (AiTagLocalizationService.LanguageCodes), die Namen in der Sprache der
        ''' Oberfläche. Gebaut wie <see cref="LanguageOptions"/>: einmal, danach nur die Namen.</summary>
        Public ReadOnly Property AiTagsXmpLanguageOptions As New ObservableCollection(Of LanguageOption)()

        Public Property SelectedAiTagsXmpLanguage As LanguageOption
            Get
                Dim code = AiTagLocalizationService.NormalizeXmpLanguage(_aiTagsXmpLanguage)
                Return AiTagsXmpLanguageOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, code, StringComparison.Ordinal))
            End Get
            Set(value As LanguageOption)
                If value Is Nothing Then Return
                Dim code = AiTagLocalizationService.NormalizeXmpLanguage(value.Key)
                If String.Equals(code, AiTagLocalizationService.NormalizeXmpLanguage(_aiTagsXmpLanguage), StringComparison.Ordinal) Then Return
                _aiTagsXmpLanguage = code
                Me.RaisePropertyChanged(NameOf(SelectedAiTagsXmpLanguage))
                SaveCatalogIndexSettings()
                ' Vorhandene Dateien tragen noch die alte Sprache. Neu geschrieben werden sie
                ' nur auf Zustimmung, nie still im Hintergrund.
                If WritesAiTagsToAnyFile AndAlso Not ServerScanRunning AndAlso _mainVm IsNot Nothing Then
                    Avalonia.Threading.Dispatcher.UIThread.Post(Sub()
                                                                    Dim ignored = OfferAiTagsXmpRewriteAsync()
                                                                End Sub)
                End If
            End Set
        End Property

        ''' <summary>Der Name einer Sprache mit Wörterbuch, übersetzt wie die übrigen Texte. Jedes
        ''' Kürzel steht hier als eigenes T(): der Sammler der Übersetzungen sieht nur Literale. Ein
        ''' neues Wörterbuch ohne Eintrag hier zeigt seinen Namen in der eigenen Sprache, die Prüfung
        ''' meldet das.</summary>
        Public Shared Function AiTagLanguageName(code As String) As String
            Select Case If(code, "")
                Case "" : Return LocalizationService.T("Englisch")
                Case "de" : Return LocalizationService.T("Deutsch")
                Case "nl" : Return LocalizationService.T("Niederländisch")
                Case "fr" : Return LocalizationService.T("Französisch")
                Case "es" : Return LocalizationService.T("Spanisch")
                Case "it" : Return LocalizationService.T("Italienisch")
                Case "pt" : Return LocalizationService.T("Portugiesisch")
                Case "sv" : Return LocalizationService.T("Schwedisch")
                Case "da" : Return LocalizationService.T("Dänisch")
                Case "nb" : Return LocalizationService.T("Norwegisch")
                Case "fi" : Return LocalizationService.T("Finnisch")
                Case "pl" : Return LocalizationService.T("Polnisch")
                Case "cs" : Return LocalizationService.T("Tschechisch")
                Case "ru" : Return LocalizationService.T("Russisch")
                Case "zh" : Return LocalizationService.T("Chinesisch")
                Case "ja" : Return LocalizationService.T("Japanisch")
                Case "ko" : Return LocalizationService.T("Koreanisch")
                Case "id" : Return LocalizationService.T("Indonesisch")
                Case "tr" : Return LocalizationService.T("Türkisch")
                Case "th" : Return LocalizationService.T("Thailändisch")
                Case "hi" : Return LocalizationService.T("Hindi")
                Case Else
                    Try
                        Return CultureInfo.GetCultureInfo(code).NativeName
                    Catch
                        Return code
                    End Try
            End Select
        End Function

        Private Sub BuildAiTagsXmpLanguageOptions()
            Dim wanted As New List(Of (Key As String, Name As String)) From {("", AiTagLanguageName(""))}
            wanted.AddRange(AiTagLocalizationService.LanguageCodes.
                            Select(Function(c) (c, AiTagLanguageName(c))).
                            OrderBy(Function(o) o.Item2, StringComparer.CurrentCultureIgnoreCase))
            For Each entry In wanted
                Dim key = entry.Key
                Dim existing = AiTagsXmpLanguageOptions.FirstOrDefault(
                    Function(o) String.Equals(o.Key, key, StringComparison.Ordinal))
                If existing Is Nothing Then
                    AiTagsXmpLanguageOptions.Add(New LanguageOption With {.Key = key, .Name = entry.Name})
                Else
                    existing.Name = entry.Name
                End If
            Next
            Me.RaisePropertyChanged(NameOf(SelectedAiTagsXmpLanguage))
        End Sub

        ''' <summary>Fortschritt und Ergebnis des Nachschreibens auf der Seite Katalog. Eigener Text
        ''' neben dem der Server: die Meldung eines Nextcloud-Laufs gehört nicht hierher.</summary>
        Public Property AiTagsXmpSyncMessage As String
            Get
                Return _aiTagsXmpSyncMessage
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_aiTagsXmpSyncMessage, If(value, ""))
            End Set
        End Property

        Public Property AiTagsXmpSyncRunning As Boolean
            Get
                Return _aiTagsXmpSyncRunning
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_aiTagsXmpSyncRunning, value)
            End Set
        End Property

        ''' <summary>Nach einem Wechsel der Sprache: fragt, ob die vorhandenen Dateien
        ''' jetzt neu geschrieben werden. Ohne KI-Stichwörter im Katalog gibt es nichts zu fragen.
        ''' Abgelehnt bleibt "Jetzt synchronisieren" für später.</summary>
        Private Async Function OfferAiTagsXmpRewriteAsync() As Task
            Try
                If Not Await Task.Run(Function() LibraryService.Instance.HasAnyAiTags()) Then Return
                Dim rewrite = Await _mainVm.ShowConfirmAsync(
                    LocalizationService.T("Sprache der KI-Stichwörter in Dateien"),
                    LocalizationService.T("Die vorhandenen Dateien tragen die KI-Stichwörter noch in der bisherigen Sprache. Sollen sie jetzt in der neuen Sprache neu geschrieben werden?"),
                    LocalizationService.T("Jetzt neu schreiben"),
                    LocalizationService.T("Später"))
                If rewrite Then Await SyncLocalAiTagsToXmpAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.AiTagsXmpLanguage", ex)
            End Try
        End Function

        ''' <summary>Nimmt einen Ordner in die Liste. Doppelte und solche, die bereits unter einem
        ''' eingetragenen liegen, fallen dabei weg - der Lauf geht ohnehin rekursiv, ein enthaltener
        ''' Ordner waere schlicht die doppelte Laufzeit (siehe NormalizeCatalogWatchFolders).</summary>
        Public Sub AddCatalogWatchFolder(folderPath As String)
            ' Im Flatpak ein Ordner, den die Sandbox nicht dauerhaft sieht: dort laege nur, was in
            ' diesem Lauf entstanden ist, und auch Beistelldateien dort waeren nach dem Beenden weg
            ' (GitHub #166). Was die Ordnerauswahl liefert, ist immer sichtbar.
            If FlatpakSandbox.GetAccess(folderPath) = SandboxAccess.NotShared Then
                If _mainVm IsNot Nothing Then
                    Dim ignored = _mainVm.ShowMessageAsync(LocalizationService.T("Ort nicht verwendbar"), FlatpakSandbox.WriteDenial(folderPath))
                End If
                Return
            End If
            Dim wanted = AppSettingsService.NormalizeCatalogWatchFolders(
                CatalogWatchFolders.Concat({folderPath}).ToList())
            ReplaceCatalogWatchFolders(wanted)
        End Sub

        ''' <summary>Trägt alles, was FerrumPix zu einem Ordner weiß, auf einen neuen Ort um -
        ''' Katalogzeilen, Kacheln und, wenn er überwacht wird, den Eintrag in der Ordnerliste.
        '''
        ''' WOFÜR: Wer einen Ordner AUSSERHALB von FerrumPix umbenennt oder auf eine andere Platte
        ''' verschiebt, verlor bisher alles daran - Bewertung, Etikett, Stichwörter und die
        ''' Personenzuordnungen hängen am Pfad. Innerhalb der Anwendung zieht das Umbenennen die
        ''' Daten inzwischen selbst mit (siehe LibraryService.MoveEverythingForPath); von außen
        ''' angestoßen braucht es diesen Weg, weil niemand sonst weiß, welcher neue Ordner der alte
        ''' ist. Beide gehen durch dieselbe Stelle.</summary>
        ''' <returns>Umgeschriebene Katalogzeilen und umbenannte Kacheln.</returns>
        Public Function RelocateCatalogFolder(oldPath As String, newPath As String) As (CatalogRows As Integer, Thumbnails As Integer)
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) Then Return (0, 0)
            If PathIdentity.AreSame(oldPath, newPath) Then Return (0, 0)

            Dim moved = LibraryService.Instance.MoveEverythingForPath(oldPath, newPath)

            ' War der alte Ordner überwacht, wandert auch sein Eintrag mit. Sonst liefe der Index
            ' weiter gegen einen Ordner, den es nicht mehr gibt, und der neue bliebe unbeachtet.
            If CatalogWatchFolders.Any(Function(f) PathIdentity.AreSame(f, oldPath)) Then
                ReplaceCatalogWatchFolders(AppSettingsService.NormalizeCatalogWatchFolders(
                    CatalogWatchFolders.
                        Where(Function(f) Not PathIdentity.AreSame(f, oldPath)).
                        Concat({newPath}).ToList()))
            End If

            RebuildFolderRows()
            Return moved
        End Function

        Public Sub RemoveCatalogWatchFolder(folderPath As String)
            If String.IsNullOrEmpty(folderPath) Then Return
            ReplaceCatalogWatchFolders(CatalogWatchFolders.
                                       Where(Function(f) Not PathIdentity.AreSame(f, folderPath)).ToList())
        End Sub

        ''' <summary>Setzt die Liste neu und meldet alles, was daran haengt - auch den Knopf "Jetzt
        ''' indizieren", der ohne Ordner nichts zu tun haette.</summary>
        Private Sub ReplaceCatalogWatchFolders(folders As IList(Of String))
            CatalogWatchFolders.Clear()
            For Each folder In folders
                CatalogWatchFolders.Add(folder)
            Next
            SaveCatalogIndexSettings()
            CatalogIndex?.RefreshCanStart()
            ' Die Gesichtssuche haengt an derselben Liste - ohne Ordner hat auch sie nichts zu tun.
            FaceIndex?.RefreshCanStart()
            ' Und die Gruppierung der Ordnerliste ebenso: aus einer neuen Wurzel wird eine Gruppe,
            ' aus einer entfernten fallen ihre Ordner nach "Weitere Ordner" zurueck.
            RebuildFolderRows()
        End Sub

        Private Sub SaveCatalogIndexSettings()
            UpdateChangedSettings(Sub(s)
                                          s.CatalogWatchFolders = CatalogWatchFolders.ToList()
                                          s.CatalogIndexOnStartup = _catalogIndexOnStartup
                                          s.CatalogIndexIntervalMinutes = _catalogIndexIntervalMinutes
                                          s.AiTaggingEnabled = _aiTaggingEnabled
                                          s.AiTaggingMaximumTags = _aiTaggingMaximumTags
                                          s.AiTaggingMinimumConfidence = _aiTaggingMinimumConfidence
                                          s.WriteAiTagsToXmp = _writeAiTagsToXmp
                                          s.WriteAiTagsToFileXmp = _writeAiTagsToFileXmp
                                          s.WriteAiTagsToFileIptc = _writeAiTagsToFileIptc
                                          s.AiTagsXmpLanguage = _aiTagsXmpLanguage
                                          s.TranslateAiTags = _translateAiTags
                                      End Sub)
        End Sub

        Public Sub New(mainVm As MainWindowViewModel)
            _mainVm = mainVm
            ' Solange ein Aufraeumen laeuft, sind die Ordneraktionen grau - dafuer muss die
            ' Ordnerliste vom Lauf erfahren.
            AddHandler Cleanup.PropertyChanged,
                Sub(s, e)
                    If e.PropertyName = NameOf(CatalogCleanupViewModel.IsRunning) Then RaiseFolderListChanged()
                End Sub
            ' Je nicht erreichbarem Laufwerk eine Frage; ab Werk bleiben seine Eintraege stehen.
            Cleanup.ConfirmUnreachable =
                Function(root, count)
                    If _mainVm Is Nothing Then Return Task.FromResult(False)
                    Return _mainVm.ShowConfirmAsync(
                        LocalizationService.T("Laufwerk nicht erreichbar"),
                        String.Format(LocalizationService.T("{0} ist gerade nicht erreichbar, vielleicht nicht angeschlossen. Für {1} Bilder dort fehlen die Dateien. Sollen ihre Einträge mit Bewertungen, Stichwörtern und Personen trotzdem entfernt werden?"),
                                      root, count),
                        LocalizationService.T("Trotzdem entfernen"),
                        LocalizationService.T("Stehen lassen"))
                End Function
            _appSettings = AppSettingsService.Load()
            ThumbnailCacheFolders = New ObservableCollection(Of ThumbnailCacheFolderInfo)()
            CatalogWatchFolders = New ObservableCollection(Of String)(
                AppSettingsService.NormalizeCatalogWatchFolders(_appSettings.CatalogWatchFolders))
            _catalogIndexOnStartup = _appSettings.CatalogIndexOnStartup
            _catalogIndexIntervalMinutes = AppSettingsService.NormalizeCatalogIndexIntervalMinutes(_appSettings.CatalogIndexIntervalMinutes)
            _aiTaggingEnabled = _appSettings.AiTaggingEnabled
            _aiTaggingMaximumTags = Math.Max(1, Math.Min(50, _appSettings.AiTaggingMaximumTags))
            _aiTaggingMinimumConfidence = Math.Max(0, Math.Min(100, _appSettings.AiTaggingMinimumConfidence))
            _writeAiTagsToXmp = _appSettings.WriteAiTagsToXmp
            _writeAiTagsToFileXmp = _appSettings.WriteAiTagsToFileXmp
            _writeAiTagsToFileIptc = _appSettings.WriteAiTagsToFileIptc
            _translateAiTags = _appSettings.TranslateAiTags
            ' Gespeichert wie gelesen, auch ein Kürzel, das diese Fassung nicht kennt: es bliebe sonst
            ' beim nächsten Schreiben der Katalogeinstellungen nicht erhalten. Angezeigt und
            ' geschrieben wird dafür Englisch (SelectedAiTagsXmpLanguage, XmpWord).
            _aiTagsXmpLanguage = If(_appSettings.AiTagsXmpLanguage, "")
            _themeMode = _appSettings.ThemeMode
            _windowButtonsSide = AppSettingsService.NormalizeWindowButtonsSide(_appSettings.WindowButtonsSide)
            _accentColor = _appSettings.AccentColor
            _accentStrength = AppSettingsService.NormalizeAccentStrength(_appSettings.AccentStrength)
            _startupImageMode = _appSettings.StartupImageMode
            _galleryOpenTarget = _appSettings.GalleryOpenTarget
            _startupNoImageMode = _appSettings.StartupNoImageMode
            _languageMode = _appSettings.LanguageMode
            _dateFormatMode = LocalizationService.NormalizeDateFormatMode(_appSettings.DateFormatMode)
            _fontSizeOffset = AppSettingsService.NormalizeFontSizeOffset(_appSettings.FontSizeOffset)
            _runningScaleFactors = ReadRunningScaleFactors()
            _syncCatalogToXmp = _appSettings.SyncCatalogToXmp
            _readPp3Sidecars = _appSettings.ReadPp3Sidecars
            _showCaptureTimeInLocalZone = _appSettings.ShowCaptureTimeInLocalZone
            _createXmpSidecarIfMissing = _appSettings.CreateXmpSidecarIfMissing
            _writeKeywordsToFileXmp = _appSettings.WriteKeywordsToFileXmp
            _writeKeywordsToFileIptc = _appSettings.WriteKeywordsToFileIptc
            _writeMarksToFile = _appSettings.WriteMarksToFile
            _developRawThumbnails = _appSettings.DevelopRawThumbnails
            _developRawInViewer = _appSettings.DevelopRawInViewer
            _developRawInViewerWithoutRecipe = _appSettings.DevelopRawInViewerWithoutRecipe
            _viewerTransitionTile = _appSettings.ViewerTransitionTile
            _compareRawFullResolution = _appSettings.CompareRawFullResolution
            _viewerRawFullResolution = _appSettings.ViewerRawFullResolution
            _prefetchNeighborsInViewer = _appSettings.PrefetchNeighborsInViewer
            _warmEditorFromGallery = _appSettings.WarmEditorFromGallery
            _developRawInBatch = _appSettings.DevelopRawInBatch
            _useCameraBaselineTable = _appSettings.UseCameraBaselineTable
            _useCameraColorTable = _appSettings.UseCameraColorTable
            _lensCorrectionEnabled = _appSettings.LensCorrectionEnabled
            _autoChromaticAberrationOnOpen = _appSettings.AutoChromaticAberrationOnOpen
            _uneditedRawColorNoise = Math.Max(0, Math.Min(100, _appSettings.UneditedRawColorNoise))
            _uneditedRawSharpness = Math.Max(0, Math.Min(150, _appSettings.UneditedRawSharpness))
            _uneditedRawNoiseReduction = Math.Max(0, Math.Min(100, _appSettings.UneditedRawNoiseReduction))
            _rawDemosaicAlgorithm = AppSettingsService.NormalizeRawDemosaicAlgorithm(_appSettings.RawDemosaicAlgorithm)
            _rawXTransPasses = AppSettingsService.NormalizeRawXTransPasses(_appSettings.RawXTransPasses)
            _windowColorSpaceMethod = MacWindowColorSpaceService.NormalizeMethod(_appSettings.MacWindowColorSpaceMethod)
            _macRenderingMode = AppSettingsService.NormalizeMacRenderingMode(_appSettings.MacRenderingMode)
            _thumbnailCacheEnabled = _appSettings.ThumbnailCacheEnabled
            _thumbnailQuality = _appSettings.ThumbnailQuality
            _thumbnailHighResolution = _appSettings.ThumbnailHighResolution
            _thumbnailMemoryCacheCapacity = AppSettingsService.NormalizeGalleryThumbnailMemoryCacheCapacity(_appSettings.GalleryThumbnailMemoryCacheCapacity, _thumbnailHighResolution)
            ImageItem.MaxResidentThumbnails = _thumbnailMemoryCacheCapacity
            _jpgSaveQuality = _appSettings.JpgSaveQuality
            _preserveMetadataOnSave = _appSettings.PreserveMetadataOnSave
            _showHiddenFolders = _appSettings.ShowHiddenFolders
            _galleryShowCatalogOnlyFolders = _appSettings.GalleryShowCatalogOnlyFolders
            _followLinkedFolders = _appSettings.FollowLinkedFolders
            _allowFileOperationsOutsideHome = _appSettings.AllowFileOperationsOutsideHome
            _deleteSkipTrash = _appSettings.DeleteSkipTrash
            _deleteSkipConfirmation = _appSettings.DeleteSkipConfirmation
            _galleryShowFolders = _appSettings.GalleryShowFolders
            _galleryShowFolderThumbnails = _appSettings.GalleryShowFolderThumbnails
            _galleryShowParentFolder = _appSettings.GalleryShowParentFolder
            _tileMarks = TileMarks.Read(_appSettings)
            _galleryStacks = _appSettings.GalleryStacks
            _galleryIncludeSubfolders = _appSettings.GalleryIncludeSubfolders
            _galleryViewMode = AppSettingsService.NormalizeGalleryViewMode(_appSettings.GalleryViewMode)
            _galleryStartupFolderMode = _appSettings.GalleryStartupFolderMode
            _galleryTimelineMode = AppSettingsService.NormalizeGalleryTimelineMode(_appSettings.GalleryTimelineMode)
            _galleryStartupCustomFolder = AppSettingsService.NormalizeFolderPath(_appSettings.GalleryStartupCustomFolder)
            _viewerShowFilmstrip = _appSettings.ViewerShowFilmstrip
            _viewerFilmstripPosition = AppSettingsService.NormalizeFilmstripPosition(_appSettings.ViewerFilmstripPosition)
            _editorFilmstripPosition = AppSettingsService.NormalizeFilmstripPosition(_appSettings.EditorFilmstripPosition)
            _fullscreenFilmstripPosition = AppSettingsService.NormalizeFilmstripPosition(_appSettings.FullscreenFilmstripPosition)
            _filmstripItemBadgesVisible = _appSettings.FilmstripItemBadgesVisible
            _filmstripPickBadge = _appSettings.FilmstripPickBadge
            _filmstripEditedBadgeVisible = _appSettings.FilmstripEditedBadgeVisible
            _filmstripKeepSelectionCentered = _appSettings.FilmstripKeepSelectionCentered
            _galleryTileFrame = _appSettings.GalleryTileFrame
            _galleryWallBadgesOnHover = _appSettings.GalleryWallBadgesOnHover
            _galleryTileCaptionLeft = TileCaptionSettings.Format(TileCaptionSettings.Parse(_appSettings.GalleryTileCaptionLeft))
            _galleryTileCaptionRight = TileCaptionSettings.Format(TileCaptionSettings.Parse(_appSettings.GalleryTileCaptionRight))
            _filmstripTileFrame = _appSettings.FilmstripTileFrame
            _filmstripTilesKeepAspect = _appSettings.FilmstripTilesKeepAspect
            _galleryTilesKeepAspect = _appSettings.GalleryTilesKeepAspect
            _galleryTileGap = AppSettingsService.NormalizeGalleryTileGap(_appSettings.GalleryTileGap)
            _filmstripTileGap = AppSettingsService.NormalizeFilmstripTileGap(_appSettings.FilmstripTileGap)
            _editorSaveAsOpensTarget = _appSettings.EditorSaveAsOpensTarget
            _editorAutoSaveOnLeave = _appSettings.EditorAutoSaveOnLeave
            _saveEditsBesideOriginal = _appSettings.SaveEditsBesideOriginal
            _galleryShowFooter = _appSettings.GalleryShowFooter
            _viewerShowFooter = _appSettings.ViewerShowFooter
            _editorShowFooter = _appSettings.EditorShowFooter
            _viewerSlideshowIntervalSeconds = _appSettings.ViewerSlideshowIntervalSeconds
            _viewerSlideshowShuffle = _appSettings.ViewerSlideshowShuffle
            _viewerAdvanceAfterRating = _appSettings.ViewerAdvanceAfterRating
            _viewerOpenFitToWindow = _appSettings.ViewerOpenFitToWindow
            _viewerKeepZoom = _appSettings.ViewerKeepZoom
            _viewerDoubleClickTarget = AppSettingsService.NormalizeViewerDoubleClickTarget(_appSettings.ViewerDoubleClickTarget)
            _editorHomeTarget = AppSettingsService.NormalizeEditorHomeTarget(_appSettings.EditorHomeTarget)
            _viewerFitBehavior = AppSettingsService.NormalizeViewerFitBehavior(_appSettings.ViewerFitBehavior)
            _editorFitBehavior = AppSettingsService.NormalizeViewerFitBehavior(_appSettings.EditorFitBehavior)
            _editorFitMargin = AppSettingsService.NormalizeEditorFitMargin(_appSettings.EditorFitMargin)
            _defaultSaveFormat = AppSettingsService.NormalizeDefaultSaveFormat(_appSettings.DefaultSaveFormat)
            _editorSaveAsNamePattern = AppSettingsService.NormalizeEditorSaveAsNamePattern(_appSettings.EditorSaveAsNamePattern)
            _editorShowFilmstrip = _appSettings.EditorShowFilmstrip
            _editorGridSize = AppSettingsService.NormalizeEditorGridSize(_appSettings.EditorGridSize)
            _editorShowRulers = _appSettings.EditorShowRulers
            _editorShowGrid = _appSettings.EditorShowGrid
            _editorInfoSidebarExpanded = _appSettings.EditorInfoSidebarExpanded
            _scopeInInfoSidebar = _appSettings.ScopeInInfoSidebar
            _scopeInAdjustmentPanels = _appSettings.ScopeInAdjustmentPanels
            _editorLayersPanelExpanded = _appSettings.EditorLayersPanelExpanded
            _editorLayerThumbnails = _appSettings.EditorLayerThumbnails
            _editorToolSidebarCollapsed = _appSettings.EditorToolSidebarCollapsed
            _editorToolSelectorAuto = _appSettings.EditorToolSelectorAuto
            _editorToolSelectorSide = AppSettingsService.NormalizeToolSelectorSide(_appSettings.EditorToolSelectorSide)
            _editorAdjustmentsPanelWidth = EditorViewModel.ClampAdjustmentsPanelWidth(_appSettings.EditorAdjustmentsPanelWidth)
            _editorDenoiseStrength = EditorViewModel.ClampDenoiseStrength(_appSettings.EditorDenoiseStrength)
            _editorAdjustmentsPanelOnLeft = _appSettings.EditorAdjustmentsPanelOnLeft
            _editorAdjustmentsScrollBarAlwaysVisible = _appSettings.EditorAdjustmentsScrollBarAlwaysVisible
            _editorToolSwitcher = _appSettings.EditorToolSwitcher
            _coloredSliders = _appSettings.ColoredSliders
            Controls.RoundSlider.ColoredTracks = _coloredSliders
            _pickerReadout = AppSettingsService.NormalizePickerReadout(_appSettings.PickerReadout)
            _editorCompactAdjustments = _appSettings.EditorCompactAdjustments
            _editorCompactAutoCollapse = _appSettings.EditorCompactAutoCollapse
            _editorCompactGroupOrder = AppSettingsService.NormalizeEditorCompactGroupOrder(_appSettings.EditorCompactGroupOrder)
            RebuildCompactGroupOrderItems()
            _editorStartupTool = AppSettingsService.NormalizeEditorStartupTool(_appSettings.EditorStartupTool)
            _psdTextImport = AppSettingsService.NormalizePsdTextImport(_appSettings.PsdTextImport)
            _editorToolGroupOrder = AppSettingsService.NormalizeEditorToolGroupOrder(_appSettings.EditorToolGroupOrder)
            _versteckteAnpassungsgruppen = AppSettingsService.NormalizeHiddenAdjustmentGroups(_appSettings.HiddenAdjustmentGroups)
            ' Die Kompakt-Liste steht schon, ihre Augen kennen die Sichtbarkeit erst ab hier.
            RefreshCompactGroupVisibility()
            RebuildEditorToolGroupItems()
            _editorSnapMarginPercent = Math.Max(0, Math.Min(20, _appSettings.EditorSnapMarginPercent))
            _viewerInfoSidebarExpanded = _appSettings.ViewerInfoSidebarExpanded
            _fullscreenInfoSidebarExpanded = _appSettings.FullscreenInfoSidebarExpanded
            _fullscreenFilmstripPinned = _appSettings.FullscreenFilmstripPinned
            _fullscreenRatingBarVisible = _appSettings.FullscreenRatingBarVisible
            _galleryInfoSidebarExpanded = _appSettings.GalleryInfoSidebarExpanded
            _videoHardwareAcceleration = _appSettings.VideoHardwareAcceleration
            _gpuAccelerationEnabled = _appSettings.GpuAccelerationEnabled
            _keepModelDenoiseFiles = _appSettings.KeepModelDenoiseFiles
            _preferredRawDenoise = AppSettingsService.NormalizePreferredRawDenoise(_appSettings.PreferredRawDenoise)
            _gpuImageProcessing = _appSettings.GpuImageProcessing
            _gpuDragDisplay = _appSettings.GpuDragDisplay
            _modelThreadCount = AppSettingsService.NormalizeModelThreadCount(_appSettings.ModelThreadCount)
            ' Der Tempovergleich der Karte kommt nach der Selbstpruefung im Hintergrund.
            AddHandler ImageProcessor.GpuCheckChanged,
                Sub(sender As Object, e As EventArgs)
                    Avalonia.Threading.Dispatcher.UIThread.Post(Sub() Me.RaisePropertyChanged(NameOf(GpuImageProcessingStatusText)))
                End Sub
            _gpuAccelerationDevice = If(_appSettings.GpuAccelerationDevice, "")
            _faceRecognitionEnabled = _appSettings.FaceRecognitionEnabled
            _photoMapEnabled = _appSettings.PhotoMapEnabled
            LoadMapSettings(_appSettings)
            LoadThumbnailCacheStorageSettings(_appSettings)
            _faceMinimumSizePercent = _appSettings.FaceMinimumSizePercent
            _transparencyBackgroundMode = AppSettingsService.NormalizeTransparencyBackgroundMode(_appSettings.TransparencyBackgroundMode)
            _transparencyBackgroundColor = AppSettingsService.NormalizeHexColor(_appSettings.TransparencyBackgroundColor, "#FFFFFFFF")
            _enableDiagnosticLogging = _appSettings.EnableDiagnosticLogging
            _tabletMode = _appSettings.TabletMode
            _penPressureSize = _appSettings.PenPressureSize
            _trackpadMode = _appSettings.TrackpadMode
            _viewerWheelAction = NormalizeWheelAction(_appSettings.ViewerWheelAction)
            _fullscreenWheelAction = NormalizeWheelAction(_appSettings.FullscreenWheelAction)
            _viewerCropDrag = _appSettings.ViewerCropDrag
            _immichEnabled = _appSettings.ImmichEnabled
            _immichServerUrl = _appSettings.ImmichServerUrl
            _immichCredential = ServerCredential.FromSettings(_appSettings.ImmichApiKey, _appSettings.ImmichApiKeyServer, _immichServerUrl)
            _immichApiKey = _immichCredential.ValueFor(_immichServerUrl)
            _immichStoreRatingInDescription = _appSettings.ImmichStoreRatingInDescription
            _immichStoreTagsInDescription = _appSettings.ImmichStoreTagsInDescription
            _immichUpdateExistingAssets = _appSettings.ImmichUpdateExistingAssets
            _immichAllowDelete = _appSettings.ImmichAllowDelete
            _immichDeletePermanently = _appSettings.ImmichDeletePermanently
            _immichWritePeopleTags = _appSettings.ImmichWritePeopleTags
            _nextcloudEnabled = _appSettings.NextcloudEnabled
            _nextcloudServerUrl = _appSettings.NextcloudServerUrl
            _nextcloudUserName = _appSettings.NextcloudUserName
            _nextcloudCredential = ServerCredential.FromSettings(_appSettings.NextcloudAppPassword, _appSettings.NextcloudAppPasswordServer, _nextcloudServerUrl)
            _nextcloudAppPassword = _nextcloudCredential.ValueFor(_nextcloudServerUrl)
            _nextcloudAllowDelete = _appSettings.NextcloudAllowDelete
            _nextcloudUploadFolder = _appSettings.NextcloudUploadFolder
            _nextcloudReplaceOriginal = _appSettings.NextcloudReplaceOriginal
            _nextcloudDeletePermanently = _appSettings.NextcloudDeletePermanently
            ImageItem.NextcloudDeleteAllowed = _nextcloudAllowDelete
            FolderNode.ShowHiddenFolders = _showHiddenFolders
            FolderListing.ShowCatalogOnlyFolders = _galleryShowCatalogOnlyFolders
            FileOperationPolicy.FollowLinkedFolders = _followLinkedFolders
            FileOperationPolicy.AllowOutsidePersonalFolder = _allowFileOperationsOutsideHome
            ImageItem.ImmichDeleteAllowed = _immichAllowDelete
            BuildModelGroups()
            BuildAdjustmentGroupItems()
            BuildInfoPanelRowItems()
            BuildTileCaptionSlots()
            BuildLanguageOptions()
            BuildAiTagsXmpLanguageOptions()
            ' DIE KARTENLISTE NICHT BEIM START: die Abfrage laedt Laufzeit und Grafiktreiber (siehe
            ' GpuAccelerationService.IsChecked). Sie entsteht, sobald jemand die Karten abfragt.
            If GpuAccelerationService.IsChecked Then BuildGpuDeviceOptions()
            AddHandler GpuAccelerationService.Checked,
                Sub(sender, e) Avalonia.Threading.Dispatcher.UIThread.Post(AddressOf OnGpuDevicesChecked)
            ' Sperren kommen aus jedem Faden (Modellaufbau, Probe, Treiberwechsel) und gehen mit dem
            ' Knopf; die Zeile folgt beidem.
            AddHandler GpuModelBlockService.Changed,
                Sub(sender, e) Avalonia.Threading.Dispatcher.UIThread.Post(AddressOf RaiseGpuModelBlocksChanged)
            FetchModelCommand = ReactiveCommand.Create(Of ModelGroup)(
                Sub(g)
                    Dim ignored = FetchModelGroupAsync(g)
                End Sub)
            CancelModelDownloadCommand = ReactiveCommand.Create(Of ModelGroup)(Sub(g) CancelModelGroupDownload(g))
            RemoveModelCommand = ReactiveCommand.Create(Of ModelGroup)(
                Sub(g)
                    Dim ignored = RemoveModelGroupAsync(g)
                End Sub)
            CheckGpuAccelerationCommand = ReactiveCommand.Create(
                Sub()
                    Dim ignored = CheckGpuAccelerationAsync()
                End Sub)
            CheckGpuImageProcessingCommand = ReactiveCommand.Create(
                Sub()
                    Dim ignored = CheckGpuImageProcessingAsync()
                End Sub)
            ResetCommand = ReactiveCommand.Create(Sub() ResetToDefaults())
            ' ERST fragen, ob geschlossen werden darf, DANN Stand sichern oder zuruecknehmen. Umgekehrt
            ' war der gespeicherte Ausgangsstand schon veraendert, wenn das Schliessen an einem
            ' laufenden Download scheiterte, und ein spaeteres Abbrechen stellte nicht mehr den Stand
            ' vom Oeffnen her.
            '
            ' OHNE laufenden Download wirken beide SOFORT, wie immer: ein Befehl, der erst nach einer
            ' Rueckfrage zurueckkommt, liess "Abbrechen" die Einstellungen spaeter zuruecknehmen als
            ' im Moment des Klicks. Nur waehrend eines Downloads wird erst gefragt.
            '
            ' "Speichern" mit einem Entwurf am Zugang wartet erst auf dessen Uebernahme
            ' (SaveSettingsAsync); ohne Entwurf laeuft es ohne ein Await durch und wirkt ebenso sofort.
            ApplyCommand = ReactiveCommand.Create(
                Sub()
                    Dim ignored = SaveSettingsAsync()
                End Sub)
            StartSetupAssistantCommand = ReactiveCommand.CreateFromTask(AddressOf StartSetupAssistantAsync)
            CancelCommand = ReactiveCommand.Create(Sub() LeaveSettings(keepChanges:=False))
            SetThemeModeCommand = ReactiveCommand.Create(Of String)(Sub(m) ThemeMode = m)
            SetWindowButtonsSideCommand = ReactiveCommand.Create(Of String)(Sub(m) WindowButtonsSide = m)
            SetAccentColorCommand = ReactiveCommand.Create(Of String)(Sub(c) AccentColor = c)
            ' Der Parameter kommt als Zeichenkette aus dem AXAML, wie bei den uebrigen
            ' Auswahl-Befehlen; was sich nicht lesen laesst, laesst den Stand, wie er ist.
            SetAccentStrengthCommand = ReactiveCommand.Create(Of String)(
                Sub(v)
                    Dim parsed As Integer
                    If Integer.TryParse(v, parsed) Then AccentStrength = parsed
                End Sub)
            SetStartupImageModeCommand = ReactiveCommand.Create(Of String)(Sub(m) StartupImageMode = m)
            ' Der Parameter kommt als Zeichenkette aus dem AXAML, wie bei den uebrigen
            ' Auswahl-Befehlen auch; eine unlesbare Angabe laesst den Stand, wie er ist.
            ' Of Object, NICHT Of String: gebunden wird die Zahl der Stufe, und Avalonia reicht
            ' sie weiter, wie sie ist. Ein Befehl Of String bekaeme einen Integer und liefe in
            ' eine Umwandlungsausnahme - der Knopf taete dann einfach nichts.
            SetFontSizeOffsetCommand = ReactiveCommand.Create(Of Object)(
                Sub(wert)
                    If TypeOf wert Is Integer Then
                        FontSizeOffset = CInt(wert)
                        Return
                    End If
                    Dim offset As Integer
                    If Integer.TryParse(Convert.ToString(wert, CultureInfo.InvariantCulture),
                                        NumberStyles.Integer, CultureInfo.InvariantCulture, offset) Then
                        FontSizeOffset = offset
                    End If
                End Sub)
            SetGalleryOpenTargetCommand = ReactiveCommand.Create(Of String)(Sub(m) GalleryOpenTarget = m)
            SetStartupNoImageModeCommand = ReactiveCommand.Create(Of String)(Sub(m) StartupNoImageMode = m)
            SetGalleryViewModeCommand = ReactiveCommand.Create(Of String)(Sub(m) GalleryViewMode = m)
            SetTileMarkCommand = ReactiveCommand.Create(Of String)(Sub(choice) SetTileMark(choice))
            SetGalleryStartupFolderModeCommand = ReactiveCommand.Create(Of String)(Sub(m) GalleryStartupFolderMode = m)
            SetGalleryTimelineModeCommand = ReactiveCommand.Create(Of String)(Sub(m) GalleryTimelineMode = m)
            SetViewerFitBehaviorCommand = ReactiveCommand.Create(Of String)(Sub(m) ViewerFitBehavior = m)
            SetViewerFilmstripPositionCommand = ReactiveCommand.Create(Of String)(Sub(p) ViewerFilmstripPosition = p)
            SetEditorFilmstripPositionCommand = ReactiveCommand.Create(Of String)(Sub(p) EditorFilmstripPosition = p)
            SetFullscreenFilmstripPositionCommand = ReactiveCommand.Create(Of String)(Sub(p) FullscreenFilmstripPosition = p)
            SetViewerWheelActionCommand = ReactiveCommand.Create(Of String)(Sub(p) ViewerWheelAction = p)
            SetFullscreenWheelActionCommand = ReactiveCommand.Create(Of String)(Sub(p) FullscreenWheelAction = p)
            SetViewerDoubleClickTargetCommand = ReactiveCommand.Create(Of String)(Sub(m) ViewerDoubleClickTarget = m)
            SetEditorHomeTargetCommand = ReactiveCommand.Create(Of String)(Sub(m) EditorHomeTarget = m)
            SetEditorFitBehaviorCommand = ReactiveCommand.Create(Of String)(Sub(m) EditorFitBehavior = m)
            SetDefaultSaveFormatCommand = ReactiveCommand.Create(Of String)(Sub(m) DefaultSaveFormat = m)
            SetEditorStartupToolCommand = ReactiveCommand.Create(Of String)(Sub(m) EditorStartupTool = m)
            ' Der Modus kommt als Name aus dem AXAML. EditorToolSelectorMode setzt daraus Automatik und
            ' Klappzustand; ein unbekannter Name aendert nichts.
            SetEditorToolSelectorModeCommand = ReactiveCommand.Create(Of String)(Sub(m) EditorToolSelectorMode = m)
            SetEditorToolSelectorSideCommand = ReactiveCommand.Create(Of String)(Sub(m) EditorToolSelectorSide = m)
            ' Zwei Knoepfe wie sonst auch, der Wert selbst ist aber ein Ja/Nein: alles ausser "Left"
            ' bedeutet rechts, damit ein unbekannter Parameter nicht auf der linken Seite landet.
            SetEditorAdjustmentsPanelSideCommand = ReactiveCommand.Create(Of String)(
                Sub(m) EditorAdjustmentsPanelOnLeft = String.Equals(m, "Left", StringComparison.OrdinalIgnoreCase))
            ' Nur "Always" blendet dauerhaft ein; alles andere ist automatisch, wie ab Werk.
            SetEditorAdjustmentsScrollBarCommand = ReactiveCommand.Create(Of String)(
                Sub(m) EditorAdjustmentsScrollBarAlwaysVisible = String.Equals(m, "Always", StringComparison.OrdinalIgnoreCase))
            SetPsdTextImportCommand = ReactiveCommand.Create(Of String)(Sub(m) PsdTextImport = m)
            MoveEditorToolGroupUpCommand = ReactiveCommand.Create(Of String)(Sub(k) MoveEditorToolGroup(k, -1))
            MoveEditorToolGroupDownCommand = ReactiveCommand.Create(Of String)(Sub(k) MoveEditorToolGroup(k, 1))
            MoveCompactGroupUpCommand = ReactiveCommand.Create(Of String)(Sub(k) MoveCompactGroup(k, -1))
            MoveCompactGroupDownCommand = ReactiveCommand.Create(Of String)(Sub(k) MoveCompactGroup(k, 1))
            ResetCompactGroupOrderCommand = ReactiveCommand.Create(Sub() EditorCompactGroupOrder = "")
            ToggleCompactGroupVisibilityCommand = ReactiveCommand.Create(Of String)(Sub(k) ToggleCompactGroupVisibility(k))
            SetLanguageModeCommand = ReactiveCommand.Create(Of String)(Sub(m) LanguageMode = m)
            SetTransparencyBackgroundModeCommand = ReactiveCommand.Create(Of String)(Sub(m) TransparencyBackgroundMode = m)
            ' Das Aufraeumen ist ein Hintergrundlauf mit Anzeige (siehe CatalogCleanupViewModel):
            ' es arbeitet je Katalogzeile ein File.Exists ab, und bei einem Bestand auf einem
            ' Netzlaufwerk sind das Minuten. Auf dem Anzeigefaden stand die Anwendung dabei still,
            ' ohne zu sagen warum (Nutzerbefund).
            CleanupDatabaseCommand = Cleanup.StartCommand
            RefreshThumbnailCacheCommand = ReactiveCommand.Create(Sub() RefreshThumbnailCacheFolders())

            ' Die gruppierte Ordnerliste: je Zeile und ueber die ganze gefilterte Menge.
            CleanRowCatalogCommand = ReactiveCommand.CreateFromTask(Of CatalogFolderRow)(Function(r) CleanFolderRowAsync(r, catalog:=True, thumbnails:=False))
            CleanRowThumbnailsCommand = ReactiveCommand.CreateFromTask(Of CatalogFolderRow)(Function(r) CleanFolderRowAsync(r, catalog:=False, thumbnails:=True))
            CleanRowBothCommand = ReactiveCommand.CreateFromTask(Of CatalogFolderRow)(Function(r) CleanFolderRowAsync(r, catalog:=True, thumbnails:=True))
            RunAiTaggingRowCommand = ReactiveCommand.CreateFromTask(Of CatalogFolderRow)(
                Function(r) RunAiTaggingForFoldersAsync(FolderPathsOf(r)))
            ToggleFolderRowCommand = ReactiveCommand.Create(Of CatalogFolderRow)(Sub(r) ToggleFolderRow(r))
            WatchFolderRowCommand = ReactiveCommand.Create(Of CatalogFolderRow)(Sub(r) AddCatalogWatchFolder(If(r?.Path, "")))
            UnwatchFolderRowCommand = ReactiveCommand.Create(Of CatalogFolderRow)(Sub(r) RemoveCatalogWatchFolder(If(r?.Path, "")))
            CleanFilteredCatalogCommand = ReactiveCommand.CreateFromTask(Function() CleanFilteredAsync(catalog:=True, thumbnails:=False))
            CleanFilteredThumbnailsCommand = ReactiveCommand.CreateFromTask(Function() CleanFilteredAsync(catalog:=False, thumbnails:=True))
            CleanFilteredBothCommand = ReactiveCommand.CreateFromTask(Function() CleanFilteredAsync(catalog:=True, thumbnails:=True))
            ClearFolderFilterCommand = ReactiveCommand.Create(Sub() FolderFilter = "")
            ' Gesichter GEZIELT: fuer eine Zeile oder fuer die gefilterte Menge. Ueber den ganzen
            ' Bestand laeuft die Suche Stunden - wer nur wissen will, wer auf den Bildern einer
            ' Reise ist, soll nicht alles anwerfen muessen.
            ScanFacesRowCommand = ReactiveCommand.CreateFromTask(Of CatalogFolderRow)(
                Function(r) ScanFacesForFoldersAsync(FolderPathsOf(r)))
            ScanFacesFilteredCommand = ReactiveCommand.CreateFromTask(
                Function() ScanFacesForFoldersAsync(FilteredFolderTargets().
                                                    Select(Function(t) t.FolderPath).ToList()))
            TestImmichConnectionCommand = ReactiveCommand.CreateFromTask(Function() TestImmichConnectionAsync())
            TestNextcloudConnectionCommand = ReactiveCommand.CreateFromTask(Function() TestNextcloudConnectionAsync())
            ClearNextcloudCacheCommand = ReactiveCommand.Create(
                Sub()
                    Dim n = NextcloudService.ClearCache()
                    NextcloudCacheMessage = String.Format(LocalizationService.T("{0} Datei(en) entfernt"), n)
                End Sub)
            ClearImmichCacheCommand = ReactiveCommand.CreateFromTask(Function() ClearImmichCacheAsync())
            ScanImmichMetadataCommand = ReactiveCommand.CreateFromTask(Function() RunServerScanAsync(immich:=True))
            ScanNextcloudMetadataCommand = ReactiveCommand.CreateFromTask(Function() RunServerScanAsync(immich:=False))
            ScanImmichAiTagsCommand = ReactiveCommand.CreateFromTask(Function() RunServerAiTaggingAsync(immich:=True))
            ScanNextcloudAiTagsCommand = ReactiveCommand.CreateFromTask(Function() RunServerAiTaggingAsync(immich:=False))
            SyncNextcloudCatalogToXmpCommand = ReactiveCommand.CreateFromTask(Function() SyncNextcloudCatalogToXmpAsync())
            SyncLocalAiTagsToXmpCommand = ReactiveCommand.CreateFromTask(Function() SyncLocalAiTagsToXmpAsync())
            CancelServerScanCommand = ReactiveCommand.Create(Sub() _serverScanCancellation?.Cancel())
            CleanImmichCatalogCommand = ReactiveCommand.Create(Sub() CleanServerCatalog(immich:=True))
            CleanNextcloudCatalogCommand = ReactiveCommand.Create(Sub() CleanServerCatalog(immich:=False))
            ApplyTheme(_themeMode, _accentColor, _accentStrength)
            FontScaleService.Apply(_fontSizeOffset)
            LocalizationService.LanguageMode = _languageMode
            LocalizationService.DateFormatMode = _dateFormatMode
            BuildDateFormatOptions()
            BuildPickerReadoutOptions()
            BuildRawXTransPassesOptions()
            ' Die Zeilen der Skalierung gleich aus den gespeicherten Faktoren, nicht erst, wenn die
            ' Seite geladen ist: sonst kennt der Schnappschuss sie nicht. Die angeschlossenen
            ' Bildschirme kommen beim Laden der Seite dazu (SettingsView.HandleLoaded).
            RefreshApplicationScaleScreens(Nothing)
            SnapshotSettings()
        End Sub

        ''' <summary>Leert nur die lokal zwischengespeicherten Immich-Thumbnail-Dateien. Der Metadaten-Index
        ''' bleibt bewusst erhalten (er ist teuer neu aufzubauen und über updatedAt selbst-invalidierend).</summary>
        Private Async Function ClearImmichCacheAsync() As Task
            ImmichCacheMessage = LocalizationService.T("Wird geleert…")
            Dim removed = Await Task.Run(Function() ImmichService.ClearCache())
            ImmichCacheMessage = String.Format(LocalizationService.T("{0} Vorschaubilder gelöscht"), removed)
            _mainVm?.Gallery?.LoadCurrentFolder()
        End Function

        Private Sub PersistImmichSettings()
            AppSettingsService.Update(Sub(s)
                                          s.ImmichEnabled = _immichEnabled
                                          s.ImmichServerUrl = ImmichService.NormalizeServerUrl(_immichServerUrl)
                                          s.ImmichApiKey = _immichCredential.Secret.Trim()
                                          s.ImmichApiKeyServer = _immichCredential.StoredServerFor(_immichServerUrl)
                                          s.ImmichStoreRatingInDescription = _immichStoreRatingInDescription
                                          s.ImmichStoreTagsInDescription = _immichStoreTagsInDescription
                                          s.ImmichUpdateExistingAssets = _immichUpdateExistingAssets
                                          s.ImmichAllowDelete = _immichAllowDelete
                                          s.ImmichDeletePermanently = _immichDeletePermanently
                                          s.ImmichWritePeopleTags = _immichWritePeopleTags
                                      End Sub)
        End Sub

        Private Sub PersistNextcloudSettings()
            AppSettingsService.Update(Sub(s)
                                          s.NextcloudEnabled = _nextcloudEnabled
                                          s.NextcloudServerUrl = NextcloudService.NormalizeServerUrl(_nextcloudServerUrl)
                                          s.NextcloudUserName = If(_nextcloudUserName, "").Trim()
                                          s.NextcloudAppPassword = _nextcloudCredential.Secret.Trim()
                                          s.NextcloudAppPasswordServer = _nextcloudCredential.StoredServerFor(_nextcloudServerUrl)
                                          s.NextcloudAllowDelete = _nextcloudAllowDelete
                                          s.NextcloudUploadFolder = If(_nextcloudUploadFolder, "").Trim()
                                          s.NextcloudReplaceOriginal = _nextcloudReplaceOriginal
                                          s.NextcloudDeletePermanently = _nextcloudDeletePermanently
                                      End Sub)
        End Sub

        ''' <summary>Prüft die Zugangsdaten. Die Meldung ist bewusst ausführlich: der Test beantwortet
        ''' zugleich, ob die Anmeldung die Routen trägt und ob WebDAV steht - beides entscheidet über
        ''' den weiteren Ausbau und lässt sich ohne echten Server nicht klären.</summary>
        Private Async Function TestNextcloudConnectionAsync() As Task
            If NextcloudIsTesting Then Return
            PersistNextcloudSettings()
            If _nextcloudCredential.IsHeldBack(_nextcloudServerUrl) Then
                ShowNextcloudPasswordNotice()
                Return
            End If
            NextcloudIsTesting = True
            NextcloudConnectionMessage = LocalizationService.T("Teste Verbindung…")
            Try
                Dim result = Await NextcloudService.TestConnectionAsync(_nextcloudServerUrl, _nextcloudUserName, _nextcloudAppPassword)
                NextcloudConnectionMessage = result.Message
                ' Ein geglückter Test ist die klare Absicht, die Quelle zu nutzen - wie bei Immich.
                ' Das Setzen von NextcloudEnabled baut den Galeriebaum selbst neu auf; steht der
                ' Schalter schon, muss der Neuaufbau hier angestoßen werden, sonst bleibt der Baum
                ' auf dem Stand der alten Zugangsdaten.
                If result.Ok Then
                    If Not _nextcloudEnabled Then
                        NextcloudEnabled = True
                    Else
                        _mainVm?.Gallery?.ReinitializeNextcloud()
                    End If
                End If
            Catch ex As Exception
                NextcloudConnectionMessage = ex.Message
            Finally
                NextcloudIsTesting = False
            End Try
        End Function

        ''' <summary>Prüft URL + API-Key gegen den Server. Bei Erfolg wird der Galerie-Immich-Zweig neu
        ''' aufgebaut, damit die Alben mit den bestätigten Zugangsdaten erscheinen.</summary>
        Private Async Function TestImmichConnectionAsync() As Task
            If ImmichIsTesting Then Return
            PersistImmichSettings()
            If _immichCredential.IsHeldBack(_immichServerUrl) Then
                ShowImmichKeyNotice()
                Return
            End If
            ImmichIsTesting = True
            ImmichConnectionMessage = LocalizationService.T("Teste Verbindung…")
            Try
                Dim result = Await ImmichService.TestConnectionAsync(_immichServerUrl, _immichApiKey)
                If Not result.Ok Then
                    ImmichConnectionMessage = result.Message
                    Return
                End If
                ' Erfolgreicher Test = klare Absicht, Immich zu nutzen: aktivieren (falls noch nicht) und
                ' den Galeriebaum aufbauen. Das Setzen von ImmichEnabled löst Persist + Reinit selbst aus.
                If Not _immichEnabled Then
                    ImmichEnabled = True
                Else
                    _mainVm?.Gallery?.ReinitializeImmich()
                End If
                Dim albums = Await ImmichService.GetAlbumsAsync()
                ImmichConnectionMessage = $"{result.Message} · {albums.Count} {LocalizationService.T("Alben")}"
            Catch ex As Exception
                ImmichConnectionMessage = ex.Message
            Finally
                ImmichIsTesting = False
            End Try
        End Function

        Public Sub New()
            Me.New(Nothing)
        End Sub

        ''' Muss beim Öffnen des Dialogs aufgerufen werden. Alle Setter schreiben sofort durch, und
        ''' "Abbrechen" spielt den Schnappschuss über genau diese Setter zurück. Ohne ein Neu-Erfassen
        ''' beim Öffnen stammt der Schnappschuss noch vom Programmstart bzw. vom letzten "Speichern" -
        ''' Abbrechen würde dann auch alles zurückdrehen, was zwischenzeitlich außerhalb des Dialogs
        ''' verstellt wurde (Info-Leiste in Viewer/Editor, Ansichtsmodus der Galerie usw.).
        Public Sub BeginEditSession()
            SnapshotSettings()
            ' Der Zugang hat keinen Schnappschuss, er wirkt nur mit "Anwenden" oder "Speichern": was
            ' davon beim letzten Mal vorgemerkt und nicht uebernommen wurde (Abbrechen), faellt hier weg.
            DiscardAccessDraft()
            ' Nach einem Neustart steht der Grund fuer ein leeres Schluesselfeld sonst nirgends.
            ShowImmichKeyNotice()
            ShowNextcloudPasswordNotice()
        End Sub

        Private Sub SnapshotSettings()
            ' Die Staerke des Entrauschens wird im Dialog nur EINEN Weg veraendert: ueber
            ' "Auf Standardeinstellungen zuruecksetzen". Genau deshalb gehoert sie hierher - ohne
            ' den Schnappschuss bliebe die Vorgabe stehen, auch wenn danach Abbrechen gedrueckt
            ' wird, und ein Abbrechen, das etwas veraendert, ist schlimmer als kein Abbrechen.
            _savedEditorDenoiseStrength = _editorDenoiseStrength
            _savedEditorLayerThumbnails = _editorLayerThumbnails
            _savedPsdTextImport = _psdTextImport
            _savedHiddenAdjustmentGroups = _versteckteAnpassungsgruppen
            _savedGpuAccelerationEnabled = _gpuAccelerationEnabled
            _savedGpuImageProcessing = _gpuImageProcessing
            _savedGpuDragDisplay = _gpuDragDisplay
            _savedModelThreadCount = _modelThreadCount
            _savedSelectedGpuDevice = _gpuAccelerationDevice
            _savedGpuModelBlocks = GpuModelBlockService.Entries()
            _savedFaceRecognitionEnabled = _faceRecognitionEnabled
            _savedFaceMinimumSizePercent = _faceMinimumSizePercent
            _savedPhotoMapEnabled = _photoMapEnabled
            SnapshotMapSettings()
            SnapshotThumbnailCacheStorageSettings()
            _savedThemeMode = _themeMode
            _savedWindowButtonsSide = _windowButtonsSide
            _savedAccentColor = _accentColor
            _savedAccentStrength = _accentStrength
            _savedUseCameraColorTable = _useCameraColorTable
            _savedViewerOpenFitToWindow = _viewerOpenFitToWindow
            _savedViewerKeepZoom = _viewerKeepZoom
            _savedViewerDoubleClickTarget = _viewerDoubleClickTarget
            _savedEditorHomeTarget = _editorHomeTarget
            _savedViewerFitBehavior = _viewerFitBehavior
            _savedEditorFitBehavior = _editorFitBehavior
            _savedEditorFitMargin = _editorFitMargin
            _savedEditorStartupTool = _editorStartupTool
            _savedEditorToolSidebarCollapsed = _editorToolSidebarCollapsed
            _savedEditorToolSelectorAuto = _editorToolSelectorAuto
            _savedEditorToolSelectorSide = _editorToolSelectorSide
            _savedEditorAdjustmentsPanelOnLeft = _editorAdjustmentsPanelOnLeft
            _savedEditorAdjustmentsScrollBarAlwaysVisible = _editorAdjustmentsScrollBarAlwaysVisible
            _savedEditorToolSwitcher = _editorToolSwitcher
            _savedColoredSliders = _coloredSliders
            _savedPickerReadout = _pickerReadout
            _savedEditorCompactAdjustments = _editorCompactAdjustments
            _savedEditorCompactAutoCollapse = _editorCompactAutoCollapse
            _savedEditorCompactGroupOrder = _editorCompactGroupOrder
            _savedEditorToolGroupOrder = _editorToolGroupOrder
            _savedDefaultSaveFormat = _defaultSaveFormat
            _savedEditorSaveAsNamePattern = _editorSaveAsNamePattern
            _savedThumbnailQuality = _thumbnailQuality
            _savedThumbnailHighResolution = _thumbnailHighResolution
            _savedThumbnailMemoryCacheCapacity = _thumbnailMemoryCacheCapacity
            _savedJpgSaveQuality = _jpgSaveQuality
            _savedPreserveMetadataOnSave = _preserveMetadataOnSave
            _savedSyncCatalogToXmp = _syncCatalogToXmp
            _savedReadPp3Sidecars = _readPp3Sidecars
            _savedShowCaptureTimeInLocalZone = _showCaptureTimeInLocalZone
            _savedCreateXmpSidecarIfMissing = _createXmpSidecarIfMissing
            _savedWriteKeywordsToFileXmp = _writeKeywordsToFileXmp
            _savedWriteKeywordsToFileIptc = _writeKeywordsToFileIptc
            _savedWriteMarksToFile = _writeMarksToFile
            _savedDevelopRawThumbnails = _developRawThumbnails
            _savedDevelopRawInViewer = _developRawInViewer
            _savedDevelopRawInViewerWithoutRecipe = _developRawInViewerWithoutRecipe
            _savedViewerTransitionTile = _viewerTransitionTile
            _savedCompareRawFullResolution = _compareRawFullResolution
            _savedViewerRawFullResolution = _viewerRawFullResolution
            _savedPrefetchNeighborsInViewer = _prefetchNeighborsInViewer
            _savedWarmEditorFromGallery = _warmEditorFromGallery
            _savedThumbnailCacheEnabled = _thumbnailCacheEnabled
            _savedImmichEnabled = _immichEnabled
            _savedImmichServerUrl = _immichServerUrl
            _savedImmichCredential = _immichCredential
            _savedImmichStoreRatingInDescription = _immichStoreRatingInDescription
            _savedImmichStoreTagsInDescription = _immichStoreTagsInDescription
            _savedImmichUpdateExistingAssets = _immichUpdateExistingAssets
            _savedImmichAllowDelete = _immichAllowDelete
            _savedImmichDeletePermanently = _immichDeletePermanently
            _savedImmichWritePeopleTags = _immichWritePeopleTags
            _savedNextcloudEnabled = _nextcloudEnabled
            _savedNextcloudServerUrl = _nextcloudServerUrl
            _savedNextcloudUserName = _nextcloudUserName
            _savedNextcloudCredential = _nextcloudCredential
            _savedNextcloudAllowDelete = _nextcloudAllowDelete
            _savedNextcloudUploadFolder = _nextcloudUploadFolder
            _savedNextcloudReplaceOriginal = _nextcloudReplaceOriginal
            _savedNextcloudDeletePermanently = _nextcloudDeletePermanently
            _savedShowHiddenFolders = _showHiddenFolders
            _savedGalleryShowCatalogOnlyFolders = _galleryShowCatalogOnlyFolders
            _savedFollowLinkedFolders = _followLinkedFolders
            _savedAllowFileOperationsOutsideHome = _allowFileOperationsOutsideHome
            _savedDeleteSkipTrash = _deleteSkipTrash
            _savedDeleteSkipConfirmation = _deleteSkipConfirmation
            _savedGalleryShowFolders = _galleryShowFolders
            _savedGalleryShowFolderThumbnails = _galleryShowFolderThumbnails
            _savedGalleryShowParentFolder = _galleryShowParentFolder
            _savedTileMarks = New Dictionary(Of String, String)(_tileMarks, StringComparer.Ordinal)
            _savedGalleryStacks = _galleryStacks
            _savedGalleryIncludeSubfolders = _galleryIncludeSubfolders
            _savedGallerySubfolderSortScope = If(_mainVm?.Gallery?.SubfolderSortScope, FolderSortScope.None)
            _savedGalleryViewMode = _galleryViewMode
            _savedGalleryStartupFolderMode = _galleryStartupFolderMode
            _savedGalleryTimelineMode = _galleryTimelineMode
            _savedGalleryStartupCustomFolder = _galleryStartupCustomFolder
            _savedViewerShowFilmstrip = _viewerShowFilmstrip
            _savedViewerFilmstripPosition = _viewerFilmstripPosition
            _savedEditorFilmstripPosition = _editorFilmstripPosition
            _savedFullscreenFilmstripPosition = _fullscreenFilmstripPosition
            _savedFilmstripItemBadgesVisible = _filmstripItemBadgesVisible
            _savedFilmstripPickBadge = _filmstripPickBadge
            _savedFilmstripEditedBadgeVisible = _filmstripEditedBadgeVisible
            _savedFilmstripKeepSelectionCentered = _filmstripKeepSelectionCentered
            _savedGalleryTileFrame = _galleryTileFrame
            _savedGalleryWallBadgesOnHover = _galleryWallBadgesOnHover
            _savedWindowTitleFacts = WindowTitleFacts.AllRows.Where(AddressOf WindowTitleFacts.IsVisible).ToList()
            _savedInfoPanelRows = InfoPanelRowSettings.AllEntries.Where(AddressOf InfoPanelRowSettings.IsVisible).ToList()
            _savedScopeInInfoSidebar = _scopeInInfoSidebar
            _savedScopeInAdjustmentPanels = _scopeInAdjustmentPanels
            _savedGalleryTileCaptionLeft = _galleryTileCaptionLeft
            _savedGalleryTileCaptionRight = _galleryTileCaptionRight
            _savedFilmstripTileFrame = _filmstripTileFrame
            _savedFilmstripTilesKeepAspect = _filmstripTilesKeepAspect
            _savedGalleryTilesKeepAspect = _galleryTilesKeepAspect
            _savedGalleryTileGap = _galleryTileGap
            _savedFilmstripTileGap = _filmstripTileGap
            _savedEditorSaveAsOpensTarget = _editorSaveAsOpensTarget
            _savedEditorAutoSaveOnLeave = _editorAutoSaveOnLeave
            _savedSaveEditsBesideOriginal = _saveEditsBesideOriginal
            _savedGalleryShowFooter = _galleryShowFooter
            _savedViewerShowFooter = _viewerShowFooter
            _savedEditorShowFooter = _editorShowFooter
            _savedViewerSlideshowIntervalSeconds = _viewerSlideshowIntervalSeconds
            _savedViewerSlideshowShuffle = _viewerSlideshowShuffle
            _savedViewerAdvanceAfterRating = _viewerAdvanceAfterRating
            _savedEditorShowFilmstrip = _editorShowFilmstrip
            _savedEditorGridSize = _editorGridSize
            _savedEditorShowRulers = _editorShowRulers
            _savedEditorShowGrid = _editorShowGrid
            _savedEditorInfoSidebarExpanded = _editorInfoSidebarExpanded
            _savedEditorLayersPanelExpanded = _editorLayersPanelExpanded
            _savedViewerInfoSidebarExpanded = _viewerInfoSidebarExpanded
            _savedFullscreenInfoSidebarExpanded = _fullscreenInfoSidebarExpanded
            _savedFullscreenFilmstripPinned = _fullscreenFilmstripPinned
            _savedFullscreenRatingBarVisible = _fullscreenRatingBarVisible
            _savedGalleryInfoSidebarExpanded = _galleryInfoSidebarExpanded
            _savedStartupImageMode = _startupImageMode
            _savedGalleryOpenTarget = _galleryOpenTarget
            _savedStartupNoImageMode = _startupNoImageMode
            _savedLanguageMode = _languageMode
            _savedDateFormatMode = _dateFormatMode
            _savedVideoHardwareAcceleration = _videoHardwareAcceleration
            _savedTransparencyBackgroundMode = _transparencyBackgroundMode
            _savedTransparencyBackgroundColor = _transparencyBackgroundColor
            _savedFontSizeOffset = _fontSizeOffset
            _savedScaleFactors = _applicationScaleItems.
                Select(Function(i) New ScreenScaleSetting With {
                    .ScreenName = i.ScreenName, .Scale = i.Scale}).ToList()
        End Sub

        ''' <summary>Speichern oder Abbrechen. Laeuft gerade ein Download aus den Einstellungen, wird
        ''' erst gefragt (MainWindowViewModel.ConfirmLeaveSettingsAsync), und gesichert oder
        ''' zurueckgenommen wird erst danach.</summary>
        Private Sub LeaveSettings(keepChanges As Boolean)
            If _mainVm IsNot Nothing AndAlso ModelDownloadService.AnyRunning Then
                Dim ignoriert = LeaveSettingsAfterConfirmAsync(keepChanges)
                Return
            End If
            FinishLeavingSettings(keepChanges)
        End Sub

        ''' <summary>Was "Speichern" tut: erst eine vorgemerkte Aenderung am Zugang uebernehmen
        ''' (<see cref="ApplyAccessDraftForSaveAsync"/>), dann die Einstellungen wie bisher
        ''' verlassen. Scheitert der Zugang, bleibt alles offen: kein neuer Schnappschuss, kein
        ''' Schliessen, ein spaeteres "Abbrechen" nimmt weiter alles zurueck. Gibt True zurueck,
        ''' wenn das Verlassen angestossen wurde (mit laufendem Download fragt es danach noch).</summary>
        Public Async Function SaveSettingsAsync() As Task(Of Boolean)
            Try
                If Not Await ApplyAccessDraftForSaveAsync() Then Return False
                LeaveSettings(keepChanges:=True)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.Save", ex)
                Return False
            End Try
        End Function

        Private Async Function LeaveSettingsAfterConfirmAsync(keepChanges As Boolean) As Task
            Try
                If Not Await _mainVm.ConfirmLeaveSettingsAsync() Then Return
                FinishLeavingSettings(keepChanges)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.LeaveSettings", ex)
            End Try
        End Function

        ''' <summary>"Einrichtung erneut starten": verlaesst die Einstellungen wie "Fertig" und zeigt
        ''' dann den Einrichtungsassistenten. Erst verlassen, weil der Assistent die Einstellungen
        ''' direkt aendert und ein spaeteres "Abbrechen" hier sie sonst wieder zuruecknaehme.</summary>
        Public ReadOnly Property StartSetupAssistantCommand As ICommand

        Private Async Function StartSetupAssistantAsync() As Task
            Try
                If _mainVm Is Nothing Then Return
                If Not Await _mainVm.ConfirmLeaveSettingsAsync() Then Return
                FinishLeavingSettings(keepChanges:=True)
                _mainVm.ShowSetupAssistant()
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.StartSetupAssistant", ex)
            End Try
        End Function

        Private Sub FinishLeavingSettings(keepChanges As Boolean)
            If keepChanges Then
                SnapshotSettings()
            Else
                RestoreSnapshot()
            End If
            _mainVm?.CloseSettings()
        End Sub

        Private _restoringSnapshot As Boolean

        ''' <summary>Ein Schalter, der eine KI-Funktion einschaltet, ohne selbst ein Modell zu
        ''' verlangen: die Laufzeit laden, und geht sie nicht, Meldung und Schalter wieder aus.</summary>
        Private Async Function SwitchOffUnlessRuntimeAsync(featureName As String, switchOff As Action) As Task
            If _mainVm Is Nothing Then Return
            If Not Await EnsureModelRuntimeAsync(featureName) Then switchOff()
        End Function

        ''' <summary>Ein Schalter, dessen Funktion ein Modell braucht: beim Einschalten nach dem
        ''' Download fragen, wenn es fehlt. Ein Nein legt den Schalter wieder um, denn ohne Modell
        ''' taete er nichts. Beim Zuruecknehmen der Einstellungen wird nicht gefragt: dort kommt nur
        ''' ein frueherer Stand zurueck, eingeschaltet hat niemand etwas.</summary>
        Private Async Function OfferModelsForSwitchAsync(featureName As String, keys As String(), switchOff As Action) As Task
            If _restoringSnapshot OrElse _mainVm Is Nothing Then Return
            ' Auch wenn alle Dateien da sind: RequestModelsAsync laedt dabei die Laufzeit und meldet,
            ' wenn sie nicht geht. Das Einschalten ist der Moment, in dem sich das zeigen soll. Die
            ' Ortstabelle braucht keine Laufzeit und laedt auch keine.
            If Not Await RequestModelsAsync(featureName, keys) Then
                switchOff()
                Return
            End If
            _mainVm.Gallery?.RefreshModelFeatures()
            FaceIndex?.RefreshCanStart()
        End Function

        Private Sub RestoreSnapshot()
            _restoringSnapshot = True
            Try
                RestoreSnapshotCore()
            Finally
                _restoringSnapshot = False
            End Try
        End Sub

        Private Sub RestoreSnapshotCore()
            EditorDenoiseStrength = _savedEditorDenoiseStrength
            EditorLayerThumbnails = _savedEditorLayerThumbnails
            PsdTextImport = _savedPsdTextImport
            ' UEBER DIE EIGENSCHAFT, nicht ueber das Feld: an ihr haengt der Neuaufbau der
            ' Ankreuzliste. Das Feld allein zurueckzusetzen liesse die Haken stehen, waehrend
            ' nichts mehr ausgeblendet ist - derselbe Fall, den das Zuruecksetzen schon einmal
            ' hatte.
            HiddenAdjustmentGroups = _savedHiddenAdjustmentGroups
            GpuAccelerationEnabled = _savedGpuAccelerationEnabled
            GpuImageProcessing = _savedGpuImageProcessing
            GpuDragDisplay = _savedGpuDragDisplay
            ModelThreads = AppSettingsService.EffectiveModelThreadCount(_savedModelThreadCount)
            SetGpuDeviceKey(_savedSelectedGpuDevice)
            ' Aufgehobene Modellsperren zurueck; was seither dazukam, bleibt.
            GpuModelBlockService.RestoreMissing(_savedGpuModelBlocks)
            RaiseGpuModelBlocksChanged()
            FaceRecognitionEnabled = _savedFaceRecognitionEnabled
            FaceMinimumSizePercent = _savedFaceMinimumSizePercent
            PhotoMapEnabled = _savedPhotoMapEnabled
            RestoreMapSettings()
            RestoreThumbnailCacheStorageSettings()
            ThemeMode = _savedThemeMode
            ' Die Seite der Fensterknoepfe wirkt sofort beim Antippen, genau wie das Thema - ein
            ' Abbrechen muss sie deshalb ebenso zuruecknehmen.
            WindowButtonsSide = _savedWindowButtonsSide
            AccentColor = _savedAccentColor
            ' Auch die Staerke zurueck: sie wirkt sofort beim Antippen, ein Abbrechen muss sie
            ' genauso zuruecknehmen wie die Farbe selbst.
            AccentStrength = _savedAccentStrength
            ' Die Farben nach Kameramodell setzt "Vorgaben wiederherstellen" ebenfalls zurueck, und
            ' der Schalter schreibt sofort; Abbrechen holt ihn deshalb wie die Staerke zurueck.
            UseCameraColorTable = _savedUseCameraColorTable
            ViewerOpenFitToWindow = _savedViewerOpenFitToWindow
            ViewerKeepZoom = _savedViewerKeepZoom
            ViewerDoubleClickTarget = _savedViewerDoubleClickTarget
            EditorHomeTarget = _savedEditorHomeTarget
            ViewerFitBehavior = _savedViewerFitBehavior
            EditorFitBehavior = _savedEditorFitBehavior
            EditorFitMargin = _savedEditorFitMargin
            EditorStartupTool = _savedEditorStartupTool
            ' Der Klappzustand gehoert dazu, weil der Modus im Dialog ihn setzt: Abbrechen nimmt das
            ' mit zurueck.
            EditorToolSidebarCollapsed = _savedEditorToolSidebarCollapsed
            EditorToolSelectorAuto = _savedEditorToolSelectorAuto
            EditorToolSelectorSide = _savedEditorToolSelectorSide
            EditorAdjustmentsPanelOnLeft = _savedEditorAdjustmentsPanelOnLeft
            EditorAdjustmentsScrollBarAlwaysVisible = _savedEditorAdjustmentsScrollBarAlwaysVisible
            EditorToolSwitcher = _savedEditorToolSwitcher
            ColoredSliders = _savedColoredSliders
            PickerReadout = _savedPickerReadout
            EditorCompactAdjustments = _savedEditorCompactAdjustments
            EditorCompactAutoCollapse = _savedEditorCompactAutoCollapse
            EditorCompactGroupOrder = _savedEditorCompactGroupOrder
            EditorToolGroupOrder = _savedEditorToolGroupOrder
            DefaultSaveFormat = _savedDefaultSaveFormat
            EditorSaveAsNamePattern = _savedEditorSaveAsNamePattern
            ThumbnailQuality = _savedThumbnailQuality
            ThumbnailHighResolution = _savedThumbnailHighResolution
            ThumbnailMemoryCacheCapacity = _savedThumbnailMemoryCacheCapacity
            JpgSaveQuality = _savedJpgSaveQuality
            PreserveMetadataOnSave = _savedPreserveMetadataOnSave
            SyncCatalogToXmp = _savedSyncCatalogToXmp
            ReadPp3Sidecars = _savedReadPp3Sidecars
            ShowCaptureTimeInLocalZone = _savedShowCaptureTimeInLocalZone
            CreateXmpSidecarIfMissing = _savedCreateXmpSidecarIfMissing
            WriteKeywordsToFileXmp = _savedWriteKeywordsToFileXmp
            WriteKeywordsToFileIptc = _savedWriteKeywordsToFileIptc
            WriteMarksToFile = _savedWriteMarksToFile
            DevelopRawThumbnails = _savedDevelopRawThumbnails
            DevelopRawInViewer = _savedDevelopRawInViewer
            DevelopRawInViewerWithoutRecipe = _savedDevelopRawInViewerWithoutRecipe
            ViewerTransitionTile = _savedViewerTransitionTile
            CompareRawFullResolution = _savedCompareRawFullResolution
            ViewerRawFullResolution = _savedViewerRawFullResolution
            PrefetchNeighborsInViewer = _savedPrefetchNeighborsInViewer
            WarmEditorFromGallery = _savedWarmEditorFromGallery
            ThumbnailCacheEnabled = _savedThumbnailCacheEnabled
            ImmichServerUrl = _savedImmichServerUrl
            ' Der Schluessel samt seinem Server, nicht ueber das Feld: dort steht ein zurueckgehaltener
            ' nicht, und ein neu eingetragener ersetzte ihn sonst fuer immer.
            If _immichCredential IsNot _savedImmichCredential Then
                ApplyImmichCredential(_savedImmichCredential)
                PersistImmichSettings()
                If _immichEnabled Then _mainVm?.Gallery?.ReinitializeImmich()
            End If
            ImmichStoreRatingInDescription = _savedImmichStoreRatingInDescription
            ImmichStoreTagsInDescription = _savedImmichStoreTagsInDescription
            ImmichUpdateExistingAssets = _savedImmichUpdateExistingAssets
            ImmichAllowDelete = _savedImmichAllowDelete
            ImmichDeletePermanently = _savedImmichDeletePermanently
            ImmichWritePeopleTags = _savedImmichWritePeopleTags
            ImmichEnabled = _savedImmichEnabled
            ' Wie bei Immich zuletzt der Schalter: die Adressfelder sollen beim Zurückspielen schon
            ' stehen, bevor das Einschalten wirkt.
            NextcloudServerUrl = _savedNextcloudServerUrl
            NextcloudUserName = _savedNextcloudUserName
            If _nextcloudCredential IsNot _savedNextcloudCredential Then
                ApplyNextcloudCredential(_savedNextcloudCredential)
                PersistNextcloudSettings()
                If _nextcloudEnabled Then _mainVm?.Gallery?.ReinitializeNextcloud()
            End If
            NextcloudAllowDelete = _savedNextcloudAllowDelete
            NextcloudUploadFolder = _savedNextcloudUploadFolder
            NextcloudReplaceOriginal = _savedNextcloudReplaceOriginal
            NextcloudDeletePermanently = _savedNextcloudDeletePermanently
            NextcloudEnabled = _savedNextcloudEnabled
            ShowHiddenFolders = _savedShowHiddenFolders
            GalleryShowCatalogOnlyFolders = _savedGalleryShowCatalogOnlyFolders
            FollowLinkedFolders = _savedFollowLinkedFolders
            AllowFileOperationsOutsideHome = _savedAllowFileOperationsOutsideHome
            DeleteSkipTrash = _savedDeleteSkipTrash
            DeleteSkipConfirmation = _savedDeleteSkipConfirmation
            GalleryShowFolders = _savedGalleryShowFolders
            GalleryShowFolderThumbnails = _savedGalleryShowFolderThumbnails
            GalleryShowParentFolder = _savedGalleryShowParentFolder
            ApplyTileMarks(_savedTileMarks)
            GalleryStacks = _savedGalleryStacks
            If _mainVm?.Gallery IsNot Nothing Then
                ' Mit dem Merker der Sortierung; den Schalter hier zieht SyncGalleryIncludeSubfolders nach.
                _mainVm.Gallery.RestoreSubfolders(_savedGalleryIncludeSubfolders, _savedGallerySubfolderSortScope)
            Else
                GalleryIncludeSubfolders = _savedGalleryIncludeSubfolders
            End If
            GalleryViewMode = _savedGalleryViewMode
            GalleryStartupFolderMode = _savedGalleryStartupFolderMode
            GalleryTimelineMode = _savedGalleryTimelineMode
            GalleryStartupCustomFolder = _savedGalleryStartupCustomFolder
            ViewerShowFilmstrip = _savedViewerShowFilmstrip
            ViewerFilmstripPosition = _savedViewerFilmstripPosition
            EditorFilmstripPosition = _savedEditorFilmstripPosition
            FullscreenFilmstripPosition = _savedFullscreenFilmstripPosition
            FilmstripItemBadgesVisible = _savedFilmstripItemBadgesVisible
            FilmstripPickBadge = _savedFilmstripPickBadge
            FilmstripEditedBadgeVisible = _savedFilmstripEditedBadgeVisible
            FilmstripKeepSelectionCentered = _savedFilmstripKeepSelectionCentered
            GalleryTileFrame = _savedGalleryTileFrame
            GalleryWallBadgesOnHover = _savedGalleryWallBadgesOnHover
            SelectWindowTitleFacts(_savedWindowTitleFacts)
            SelectInfoPanelRows(_savedInfoPanelRows)
            ScopeInInfoSidebar = _savedScopeInInfoSidebar
            ScopeInAdjustmentPanels = _savedScopeInAdjustmentPanels
            SetGalleryTileCaption(_savedGalleryTileCaptionLeft, _savedGalleryTileCaptionRight)
            FilmstripTileFrame = _savedFilmstripTileFrame
            FilmstripTilesKeepAspect = _savedFilmstripTilesKeepAspect
            GalleryTilesKeepAspect = _savedGalleryTilesKeepAspect
            GalleryTileGap = _savedGalleryTileGap
            FilmstripTileGap = _savedFilmstripTileGap
            EditorSaveAsOpensTarget = _savedEditorSaveAsOpensTarget
            EditorAutoSaveOnLeave = _savedEditorAutoSaveOnLeave
            SaveEditsBesideOriginal = _savedSaveEditsBesideOriginal
            GalleryShowFooter = _savedGalleryShowFooter
            ViewerShowFooter = _savedViewerShowFooter
            EditorShowFooter = _savedEditorShowFooter
            ViewerSlideshowIntervalSeconds = _savedViewerSlideshowIntervalSeconds
            ViewerSlideshowShuffle = _savedViewerSlideshowShuffle
            ViewerAdvanceAfterRating = _savedViewerAdvanceAfterRating
            EditorShowFilmstrip = _savedEditorShowFilmstrip
            EditorGridSize = _savedEditorGridSize
            EditorShowRulers = _savedEditorShowRulers
            EditorShowGrid = _savedEditorShowGrid
            EditorInfoSidebarExpanded = _savedEditorInfoSidebarExpanded
            EditorLayersPanelExpanded = _savedEditorLayersPanelExpanded
            ViewerInfoSidebarExpanded = _savedViewerInfoSidebarExpanded
            FullscreenInfoSidebarExpanded = _savedFullscreenInfoSidebarExpanded
            FullscreenFilmstripPinned = _savedFullscreenFilmstripPinned
            FullscreenRatingBarVisible = _savedFullscreenRatingBarVisible
            GalleryInfoSidebarExpanded = _savedGalleryInfoSidebarExpanded
            StartupImageMode = _savedStartupImageMode
            GalleryOpenTarget = _savedGalleryOpenTarget
            StartupNoImageMode = _savedStartupNoImageMode
            LanguageMode = _savedLanguageMode
            DateFormatMode = _savedDateFormatMode
            VideoHardwareAcceleration = _savedVideoHardwareAcceleration
            ' SOFORT GESPEICHERTE SCHALTER STEHEN HIER NICHT. Grafikbeschleunigung, Personenerkennung
            ' und Fotokarte werden beim Umlegen geschrieben, weil die Dienste dahinter die
            ' Einstellung selbst lesen und nicht auf das Uebernehmen warten. Sie hier
            ' zurueckzudrehen hiesse, einen bereits wirksamen Schalter beim Abbrechen wieder
            ' umzulegen - bei der Personenerkennung sogar mitsamt dem, was der Suchlauf seither
            ' gefunden hat.
            TransparencyBackgroundMode = _savedTransparencyBackgroundMode
            TransparencyBackgroundColor = _savedTransparencyBackgroundColor
            FontSizeOffset = _savedFontSizeOffset
            ' Die Skalierung Zeile fuer Zeile zurueck: der Regler jeder Zeile speichert selbst,
            ' deshalb genuegt es, die Werte zu setzen. NUR Zeilen, die der Schnappschuss kennt: eine
            ' Zeile ohne Eintrag dort hat niemand in dieser Sitzung verstellt. Frueher fiel sie auf
            ' 100 Prozent, und weil die Zeilen beim ersten Oeffnen erst NACH dem Schnappschuss
            ' entstanden, setzte jedes Abbrechen (auch ESC) die Skalierung zurueck.
            For Each item In _applicationScaleItems
                Dim stored = _savedScaleFactors.FirstOrDefault(
                    Function(f) String.Equals(f.ScreenName, item.ScreenName, StringComparison.Ordinal))
                If stored Is Nothing Then Continue For
                item.ScalePercent = Math.Round(stored.Scale * 100.0)
            Next
        End Sub

        ''' <summary>Baut die Liste aus den GERADE angeschlossenen Bildschirmen und den gespeicherten
        ''' Faktoren. Ein gespeicherter Bildschirm, der nicht angeschlossen ist, bleibt in der Liste
        ''' und ist als solcher gekennzeichnet: sein Faktor soll beim naechsten Anstecken noch da
        ''' sein, statt still verloren zu gehen.</summary>
        Public Sub RefreshApplicationScaleScreens(screenNames As IEnumerable(Of String))
            Dim connected = If(screenNames, Enumerable.Empty(Of String)()).
                Where(Function(s) Not String.IsNullOrWhiteSpace(s)).
                Select(Function(s) AppSettingsService.NormalizeApplicationScaleScreen(s)).
                Distinct(StringComparer.Ordinal).
                OrderBy(Function(s) s, StringComparer.OrdinalIgnoreCase).
                ToList()

            Dim saved = AppSettingsService.NormalizeScreenScaleFactors(AppSettingsService.Load())
            Dim names = connected.Concat(saved.Select(Function(f) f.ScreenName)).
                Distinct(StringComparer.Ordinal).ToList()

            _applicationScaleItems.Clear()
            For Each name In names
                Dim stored = saved.FirstOrDefault(Function(f) String.Equals(f.ScreenName, name, StringComparison.Ordinal))
                Dim percent = If(stored Is Nothing, 100.0, Math.Round(stored.Scale * 100.0))
                _applicationScaleItems.Add(New ScreenScaleItem(name, percent,
                                                               connected.Contains(name, StringComparer.Ordinal),
                                                               AddressOf SaveApplicationScaleSettings))
            Next

            ' Eine Zeile, die der Schnappschuss noch nicht kennt (ein gerade angesteckter Bildschirm,
            ' oder die Liste entsteht erst nach dem Oeffnen), kommt mit ihrem jetzigen Wert hinein:
            ' ein Abbrechen holt dann genau den zurueck.
            For Each item In _applicationScaleItems
                If _savedScaleFactors.Any(Function(f) String.Equals(f.ScreenName, item.ScreenName, StringComparison.Ordinal)) Then Continue For
                _savedScaleFactors.Add(New ScreenScaleSetting With {.ScreenName = item.ScreenName, .Scale = item.Scale})
            Next

            Me.RaisePropertyChanged(NameOf(ApplicationScaleScreenStatusText))
            Me.RaisePropertyChanged(NameOf(IsApplicationScaleRestartRequired))
        End Sub

        ''' <summary>Genau diese Aufnahmedaten in der Fensterleiste, ueber die Haken: so stehen Liste,
        ''' Einstellungsdatei und Leiste gleich.</summary>
        Private Sub SelectWindowTitleFacts(rows As IEnumerable(Of InfoPanelRow))
            For Each item In WindowTitleFactItems
                item.IsVisibleEntry = rows.Contains(item.Row)
            Next
        End Sub

        ''' <summary>Genau diese Zeilen und Bereiche in der Info-Leiste, ebenfalls ueber die Haken.</summary>
        Private Sub SelectInfoPanelRows(rows As IEnumerable(Of InfoPanelRow))
            For Each item In InfoPanelRowItems.Concat(InfoPanelSectionItems)
                item.IsVisibleEntry = rows.Contains(item.Row)
            Next
        End Sub

        ''' <summary>"Auf Standardeinstellungen zurücksetzen" ist durch, alle Werte sind gesetzt.</summary>
        Public Event DefaultsRestored As EventHandler

        Private Sub ResetToDefaults()
            ' Die Staerke des Entrauschens gehoert dazu: sie hat eine Vorgabe, und "auf
            ' Standardeinstellungen zuruecksetzen" soll sie wiederherstellen. Die Panelbreite und
            ' der Klappzustand der Werkzeugleiste bleiben ausgenommen - beides ist gemerkte
            ' Bedienung ohne Vorgabe, die jemand gewaehlt haette. Die Automatik der Leiste und ihre
            ' Seite gehoeren dazu: das sind Schalter des Dialogs mit klarer Vorgabe.
            EditorDenoiseStrength = EditorViewModel.DefaultDenoiseStrength
            ThemeMode = "Dark"
            WindowButtonsSide = WindowButtonSideService.SideSystem
            AccentColor = "#F08A1A"
            AccentStrength = New AppSettings().AccentStrength
            UseCameraColorTable = New AppSettings().UseCameraColorTable
            ViewerOpenFitToWindow = True
            ViewerKeepZoom = True
            ViewerDoubleClickTarget = "Editor"
            EditorHomeTarget = "Back"
            ViewerFitBehavior = "Always"
            EditorFitBehavior = "Always"
            EditorFitMargin = 0
            EditorStartupTool = "Adjust"
            EditorToolSelectorAuto = False
            EditorToolSelectorSide = AppSettingsService.ToolSelectorSideDefault
            EditorAdjustmentsPanelOnLeft = False
            EditorAdjustmentsScrollBarAlwaysVisible = False
            EditorToolSwitcher = True
            ColoredSliders = True
            PickerReadout = AppSettingsService.PickerReadoutDefault
            EditorCompactAdjustments = False
            EditorCompactAutoCollapse = True
            EditorCompactGroupOrder = ""
            EditorToolGroupOrder = "Adjust,Transform,Tools"
            DefaultSaveFormat = "JPG"
            EditorSaveAsNamePattern = "{name}_fx"
            StartupImageMode = "Viewer"
            GalleryOpenTarget = "Viewer"
            StartupNoImageMode = "Gallery"
            SyncCatalogToXmp = False
            ReadPp3Sidecars = False
            ShowCaptureTimeInLocalZone = True
            CreateXmpSidecarIfMissing = False
            WriteKeywordsToFileXmp = False
            WriteKeywordsToFileIptc = False
            WriteMarksToFile = False
            DevelopRawThumbnails = False
            DevelopRawInViewer = False
            DevelopRawInViewerWithoutRecipe = False
            ViewerTransitionTile = False
            CompareRawFullResolution = False
            ViewerRawFullResolution = False
            PrefetchNeighborsInViewer = True
            WarmEditorFromGallery = True
            ThumbnailCacheEnabled = True
            ThumbnailQuality = 82
            ThumbnailHighResolution = New AppSettings().ThumbnailHighResolution
            ' NICHT die Zahl hier pflegen: der Werkswert steht in AppSettings, und eine zweite
            ' Fassung an dieser Stelle lief prompt auseinander - "Standard wiederherstellen" setzte
            ' weiter 250, obwohl der Werkswert längst 500 ist.
            ThumbnailMemoryCacheCapacity = New AppSettings().GalleryThumbnailMemoryCacheCapacity
            JpgSaveQuality = 90
            PreserveMetadataOnSave = True
            ImmichStoreRatingInDescription = False
            ImmichStoreTagsInDescription = False
            ImmichUpdateExistingAssets = False
            ImmichAllowDelete = False
            ImmichDeletePermanently = False
            ImmichWritePeopleTags = False
            ShowHiddenFolders = False
            GalleryShowCatalogOnlyFolders = True
            FollowLinkedFolders = False
            AllowFileOperationsOutsideHome = False
            DeleteSkipTrash = False
            DeleteSkipConfirmation = False
            GalleryShowFolders = True
            GalleryShowFolderThumbnails = False
            GalleryShowParentFolder = True
            ApplyTileMarks(TileMarks.Read(New AppSettings()))
            GalleryStacks = False
            GalleryIncludeSubfolders = False
            GalleryViewMode = "Grid"
            GalleryStartupFolderMode = "Pictures"
            GalleryStartupCustomFolder = ""
            ViewerShowFilmstrip = True
            ViewerFilmstripPosition = "Bottom"
            EditorFilmstripPosition = "Bottom"
            FullscreenFilmstripPosition = "Bottom"
            FilmstripItemBadgesVisible = False
            FilmstripPickBadge = True
            FilmstripEditedBadgeVisible = False
            FilmstripKeepSelectionCentered = False
            GalleryTileFrame = True
            GalleryWallBadgesOnHover = True
            SelectWindowTitleFacts(Array.Empty(Of InfoPanelRow)())
            SelectInfoPanelRows(InfoPanelRowSettings.DefaultEntries())
            ScopeInInfoSidebar = New AppSettings().ScopeInInfoSidebar
            ScopeInAdjustmentPanels = New AppSettings().ScopeInAdjustmentPanels
            SetGalleryTileCaption(TileCaptionSettings.DefaultLeft, TileCaptionSettings.DefaultRight)
            FilmstripTileFrame = True
            FilmstripTilesKeepAspect = False
            GalleryTilesKeepAspect = False
            GalleryTileGap = 10
            FilmstripTileGap = 10
            EditorSaveAsOpensTarget = False
            EditorAutoSaveOnLeave = False
            SaveEditsBesideOriginal = False
            GalleryShowFooter = True
            ViewerShowFooter = True
            EditorShowFooter = True
            ViewerSlideshowIntervalSeconds = 3
            ViewerSlideshowShuffle = False
            ViewerAdvanceAfterRating = False
            EditorShowFilmstrip = True
            EditorGridSize = 50
            EditorShowRulers = False
            EditorShowGrid = False
            EditorInfoSidebarExpanded = True
            EditorLayersPanelExpanded = False
            EditorLayerThumbnails = True
            PsdTextImport = "Ask"
            ' Der Setzer allein genuegt hier NICHT: die Ankreuzliste im Dialog entsteht einmal aus
            ' diesem Wert (BuildAdjustmentGroupItems) und wird sonst nur von sich aus geaendert. Ohne
            ' den Neuaufbau staenden die Haken weiter auf dem alten Stand, waehrend der Wert leer ist.
            HiddenAdjustmentGroups = ""
            BuildAdjustmentGroupItems()
            ViewerInfoSidebarExpanded = True
            FullscreenInfoSidebarExpanded = False
            FullscreenFilmstripPinned = False
            FullscreenRatingBarVisible = True
            GalleryInfoSidebarExpanded = False
            LanguageMode = "System"
            DateFormatMode = "System"
            VideoHardwareAcceleration = False
            GpuAccelerationEnabled = False
            SetGpuDeviceKey("")
            ' Derselbe Werkswert wie in AppSettings, nicht eine zweite Zahl daneben.
            GpuImageProcessing = New AppSettings().GpuImageProcessing
            GpuDragDisplay = True
            ModelThreads = AppSettingsService.DefaultModelThreadCount()
            ' Das Ausschalten der Erkennung loescht hier NICHTS im Stillen: der Schalter fragt vor
            ' dem Entfernen der gefundenen Gesichter nach (siehe SaveFeatureSettings).
            FaceRecognitionEnabled = False
            FaceMinimumSizePercent = 3
            PhotoMapEnabled = False
            ResetMapSettings()
            ResetThumbnailCacheStorageSettings()
            TransparencyBackgroundMode = "Checkerboard"
            TransparencyBackgroundColor = "#FFFFFFFF"
            FontSizeOffset = 0
            ' Zuruecksetzen heisst hier: jeder Bildschirm wieder auf 100 Prozent.
            For Each item In _applicationScaleItems
                item.ScalePercent = 100.0
            Next
            RaiseEvent DefaultsRestored(Me, EventArgs.Empty)
        End Sub

        ''' <summary>Schreibt aus einer Gruppe nur die Felder, die sich gegenueber dem bekannten
        ''' Stand geaendert haben (<see cref="_knownSettings"/>).</summary>
        Private Sub UpdateChangedSettings(mutate As Action(Of AppSettings))
            AppSettingsService.UpdateChanged(_knownSettings, mutate)
        End Sub

        Private Sub SaveAppearanceSettings()
            UpdateChangedSettings(Sub(s)
                                          s.ThemeMode = _themeMode
                                          s.AccentColor = _accentColor
                                          s.AccentStrength = _accentStrength
                                          s.FontSizeOffset = _fontSizeOffset
                                      End Sub)
        End Sub

        Private Sub SaveWindowButtonsSettings()
            AppSettingsService.Update(Sub(s) s.WindowButtonsSide = _windowButtonsSide)
        End Sub

        Private Sub SaveLanguageSettings()
            AppSettingsService.Update(Sub(s) s.LanguageMode = _languageMode)
        End Sub

        Private Sub SaveDateFormatSettings()
            AppSettingsService.Update(Sub(s) s.DateFormatMode = _dateFormatMode)
        End Sub

        Private Sub SavePlaybackSettings()
            AppSettingsService.Update(Sub(s) s.VideoHardwareAcceleration = _videoHardwareAcceleration)
        End Sub

        ''' Sofort geschrieben und nicht erst beim Übernehmen: der Dienst, der die Modelle lädt,
        ''' liest die Einstellung direkt und nicht über diese Ansicht.
        Private Sub SaveGpuAccelerationSettings()
            UpdateChangedSettings(Sub(s)
                                          s.GpuAccelerationEnabled = _gpuAccelerationEnabled
                                          s.GpuAccelerationDevice = _gpuAccelerationDevice
                                      End Sub)
        End Sub

        ''' Die beiden Funktionen, die der Benutzer erst freischalten muss. Sofort geschrieben wie die
        ''' Wiedergabe-Einstellung: wer einen solchen Schalter umlegt, erwartet, dass er umgelegt ist -
        ''' und nicht, dass er es beim Abbrechen des Dialogs wieder verliert.
        Private Sub SaveFeatureSettings()
            ' Der ALTE Stand wird vor dem Schreiben gebraucht (siehe unten: das Ausschalten wirft die
            ' Merkmale weg) - deshalb erst lesen, dann schreiben.
            Dim faceWasOn = AppSettingsService.Load().FaceRecognitionEnabled
            Dim placesWereOn = AppSettingsService.Load().PhotoMapEnabled
            UpdateChangedSettings(Sub(s)
                                          s.FaceRecognitionEnabled = _faceRecognitionEnabled
                                          s.PhotoMapEnabled = _photoMapEnabled
                                          s.FaceMinimumSizePercent = _faceMinimumSizePercent
                                      End Sub)
            ' Die Filterknoepfe der Galerie haengen an den beiden Schaltern. NUR bei einer
            ' Aenderung: derselbe Weg laeuft bei jedem Schritt des Reglers fuer die Mindestgroesse,
            ' und die Auffrischung fragt den Katalog ab.
            If faceWasOn <> _faceRecognitionEnabled OrElse placesWereOn <> _photoMapEnabled Then
                _mainVm?.Gallery?.RefreshModelFeatures()
            End If

            ' AUSSCHALTEN WIRFT DIE MERKMALE WEG - aber erst nach einer Rueckfrage. Biometrische
            ' Merkmale entstehen nur auf ausdrueckliche Ansage, und sie sollen auch nur solange
            ' liegenbleiben. Was daran haengt, ist aber mehr als das Gefundene: die von Hand
            ' vergebenen Namen und Zuordnungen sind Handarbeit und kommen von keinem Suchlauf
            ' zurueck. Deshalb wird gefragt, und die Frage nennt die Zahl der benannten Personen.
            If faceWasOn AndAlso Not _faceRecognitionEnabled Then
                Dim ignored = AskAndClearFacesAsync()
            End If
        End Sub

        ''' <summary>Nach dem Ausschalten der Personenerkennung: fragen, ob das Gefundene weg soll,
        ''' und nur bei einem Ja loeschen.
        '''
        ''' Bei einem Nein bleibt alles liegen und die Erkennung bleibt trotzdem aus - das ist der
        ''' Weg fuer den, der den Schalter versehentlich umgelegt hat. Wer die Gruppierung von Grund
        ''' auf neu aufbauen will, geht denselben Weg mit Ja: aus, loeschen, ein, neu suchen.
        '''
        ''' Gezaehlt werden die BENANNTEN Personen. Gefundene Gesichter stellt ein neuer Suchlauf
        ''' wieder her, Namen nicht - deshalb ist das die Zahl, an der die Entscheidung haengt.
        '''
        ''' Ein LAUFENDER Suchlauf wird vorher angehalten. Sonst schreibt er nach dem Leeren weiter,
        ''' und die Tabellen sind hinterher nicht leer, sondern halb gefuellt.</summary>
        Private Async Function AskAndClearFacesAsync() As Task
            Try
                Dim namedCount = 0
                Try
                    namedCount = Await Task.Run(Function() LibraryService.Instance.GetPersonNames().Count)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Settings.CountNamedPeople", ex)
                End Try

                If _mainVm IsNot Nothing Then
                    Dim detail As String
                    If namedCount = 1 Then
                        detail = LocalizationService.T("Eine Person hast du selbst benannt. Der Name und seine Zuordnung sind danach weg und kommen durch einen neuen Suchlauf nicht zurück.")
                    ElseIf namedCount > 1 Then
                        detail = String.Format(LocalizationService.T("{0} Personen hast du selbst benannt. Die Namen und ihre Zuordnungen sind danach weg und kommen durch einen neuen Suchlauf nicht zurück."), namedCount)
                    Else
                        detail = LocalizationService.T("Benannt hast du bisher niemanden. Ein neuer Suchlauf findet die Gesichter wieder, dauert aber so lange wie beim ersten Mal.")
                    End If

                    Dim goAhead = Await _mainVm.ShowDeleteConfirmAsync(
                        LocalizationService.T("Gefundene Gesichter entfernen?"),
                        LocalizationService.T("Die Personenerkennung ist jetzt aus. Sollen die gefundenen Gesichter und Personen aus der Bibliothek entfernt werden?") &
                            vbLf & vbLf & detail,
                        True, "Entfernen", "Behalten")
                    If Not goAhead Then Return
                End If

                ' Im Hintergrund, weil das Anhalten des Suchlaufs den Faden blockiert, auf dem es
                ' laeuft - und das darf nicht die Oberflaeche sein. Das Anhalten macht
                ' ClearAllFaces selbst; hier NICHT vorher noch einmal anhalten, sonst entscheidet
                ' der erste Versuch ueber den Rueckgabewert des zweiten und die Meldung unten
                ' passt nicht mehr zu dem, was wirklich passiert ist.
                Dim cleared = Await Task.Run(Function() LibraryService.Instance.ClearAllFaces())

                _mainVm?.People?.RefreshPeople()

                If Not cleared AndAlso _mainVm IsNot Nothing Then
                    Await _mainVm.ShowMessageAsync(
                        LocalizationService.T("Suchlauf läuft noch"),
                        LocalizationService.T("Der laufende Suchlauf ließ sich nicht rechtzeitig anhalten. Die gefundenen Gesichter stehen noch in der Bibliothek. Warte, bis der Suchlauf fertig ist, und schalte die Erkennung dann noch einmal aus."))
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ClearAllFaces", ex)
            End Try
        End Function

        ''' Schaltet die AUSFÜHRLICHE Ablaufspur in DiagnosticLogService ein/aus (schreibt nach
        ''' %LocalAppData%/FerrumPix/logs/diagnostics.log): gezielt instrumentierte Stellen wie
        ''' Editor-Vorschau, Renderzeiten, Video-Wiedergabe und Immich-Antworten. Standardmäßig aus,
        ''' damit im Normalbetrieb keine Logdatei anwächst - nur zur gezielten Fehlersuche einschalten.
        '''
        ''' AUSNAHMEN hängen NICHT an diesem Schalter: sie gehen immer nach logs/errors.log (auf 1 MB
        ''' gedeckelt, eine Vorgängerfassung). Seit die Async-Einstiegspunkte ihre Ausnahmen abfangen,
        ''' beendet ein Fehler die App nicht mehr - ohne diese Datei wäre er dafür spurlos weg.
        Private _showDiagnosticLogCommand As ICommand
        Private _openDiagnosticLogFolderCommand As ICommand

        ''' <summary>Wo die Protokolle auf diesem System liegen.</summary>
        Public ReadOnly Property DiagnosticLogFolder As String
            Get
                Return DiagnosticLogService.LogFolder
            End Get
        End Property

        ''' <summary>Zeigt das Ende des Protokolls in einem Dialog (MainWindowViewModelDiagnosticLog).</summary>
        Public ReadOnly Property ShowDiagnosticLogCommand As ICommand
            Get
                If _showDiagnosticLogCommand Is Nothing Then
                    _showDiagnosticLogCommand = ReactiveCommand.CreateFromTask(
                        Function() If(_mainVm Is Nothing, Task.CompletedTask, _mainVm.ShowDiagnosticLogDialogAsync()))
                End If
                Return _showDiagnosticLogCommand
            End Get
        End Property

        Public ReadOnly Property OpenDiagnosticLogFolderCommand As ICommand
            Get
                If _openDiagnosticLogFolderCommand Is Nothing Then
                    _openDiagnosticLogFolderCommand = ReactiveCommand.Create(Sub() MainWindowViewModel.OpenDiagnosticLogFolder())
                End If
                Return _openDiagnosticLogFolderCommand
            End Get
        End Property

        Public Property EnableDiagnosticLogging As Boolean
            Get
                Return _enableDiagnosticLogging
            End Get
            Set(value As Boolean)
                If _enableDiagnosticLogging = value Then Return
                Me.RaiseAndSetIfChanged(_enableDiagnosticLogging, value)
                AppSettingsService.Update(Sub(s) s.EnableDiagnosticLogging = value)
                ' Der Protokolldienst merkt sich den Schalter, statt ihn bei jeder Zeile aus der
                ' Einstellungsdatei zu lesen - also muss ihm das Umlegen gesagt werden.
                DiagnosticLogService.RefreshEnabled(value)
                ' Und die Messpunkte hängen am selben Schalter: einschalten heißt messen, ausschalten
                ' heißt aufhören und das Gesammelte noch wegschreiben.
                If value Then
                    PerformanceTraceService.StartUiThreadWatchdog()
                Else
                    PerformanceTraceService.StopUiThreadWatchdog()
                End If
                ' An diesem Schalter hängt auch, wer die technischen Felder zum Fensterfarbraum
                ' sieht: sie gehören zu einer Rückfrage, nicht in eine gewöhnliche Einstellung.
                Me.RaisePropertyChanged(NameOf(IsWindowColorSpaceDetailVisible))
            End Set
        End Property

        ''' <summary>Zeichentablett: alles löst beim Drücken aus statt beim Loslassen. Die Begründung
        ''' und der Preis stehen in <see cref="TabletInputService"/>. Sofort wirksam, damit sich das
        ''' Umlegen im selben Dialog gleich ausprobieren lässt.</summary>
        Public Property TabletMode As Boolean
            Get
                Return _tabletMode
            End Get
            Set(value As Boolean)
                If _tabletMode = value Then Return
                Me.RaiseAndSetIfChanged(_tabletMode, value)
                AppSettingsService.Update(Sub(s) s.TabletMode = value)
                TabletInputService.Apply(value)
            End Set
        End Property

        ''' <summary>Stiftdruck steuert die Pinselgröße. Gelesen wird die Einstellung bei jedem
        ''' neuen Zug, sie wirkt also sofort, auch mitten in einer Sitzung.</summary>
        Public Property PenPressureSize As Boolean
            Get
                Return _penPressureSize
            End Get
            Set(value As Boolean)
                If _penPressureSize = value Then Return
                Me.RaiseAndSetIfChanged(_penPressureSize, value)
                AppSettingsService.Update(Sub(s) s.PenPressureSize = value)
            End Set
        End Property

        ''' <summary>Schaltet eine bewusst eigene Trackpad-Belegung ein, ohne die Maus-Standardwege
        ''' für alle anderen Nutzer zu verändern.</summary>
        Public Property TrackpadMode As Boolean
            Get
                Return _trackpadMode
            End Get
            Set(value As Boolean)
                If _trackpadMode = value Then Return
                Me.RaiseAndSetIfChanged(_trackpadMode, value)
                AppSettingsService.Update(Sub(s) s.TrackpadMode = value)
            End Set
        End Property

        Private Shared Function NormalizeWheelAction(value As String) As String
            Return If(String.Equals(value, AppSettings.WheelActionZoom, StringComparison.OrdinalIgnoreCase),
                      AppSettings.WheelActionZoom, AppSettings.WheelActionNavigate)
        End Function

        ''' <summary>Was das blanke Mausrad im Viewer tut, siehe <see cref="AppSettings.ViewerWheelAction"/>.</summary>
        Public Property ViewerWheelAction As String
            Get
                Return _viewerWheelAction
            End Get
            Set(value As String)
                Dim target = NormalizeWheelAction(value)
                If _viewerWheelAction = target Then Return
                Me.RaiseAndSetIfChanged(_viewerWheelAction, target)
                Me.RaisePropertyChanged(NameOf(IsViewerWheelNavigate))
                Me.RaisePropertyChanged(NameOf(IsViewerWheelZoom))
                AppSettingsService.Update(Sub(s) s.ViewerWheelAction = target)
            End Set
        End Property

        Public ReadOnly Property IsViewerWheelNavigate As Boolean
            Get
                Return _viewerWheelAction = AppSettings.WheelActionNavigate
            End Get
        End Property

        Public ReadOnly Property IsViewerWheelZoom As Boolean
            Get
                Return _viewerWheelAction = AppSettings.WheelActionZoom
            End Get
        End Property

        ''' <summary>Dasselbe fuer Vollbild und Diashow.</summary>
        Public Property FullscreenWheelAction As String
            Get
                Return _fullscreenWheelAction
            End Get
            Set(value As String)
                Dim target = NormalizeWheelAction(value)
                If _fullscreenWheelAction = target Then Return
                Me.RaiseAndSetIfChanged(_fullscreenWheelAction, target)
                Me.RaisePropertyChanged(NameOf(IsFullscreenWheelNavigate))
                Me.RaisePropertyChanged(NameOf(IsFullscreenWheelZoom))
                AppSettingsService.Update(Sub(s) s.FullscreenWheelAction = target)
            End Set
        End Property

        Public ReadOnly Property IsFullscreenWheelNavigate As Boolean
            Get
                Return _fullscreenWheelAction = AppSettings.WheelActionNavigate
            End Get
        End Property

        Public ReadOnly Property IsFullscreenWheelZoom As Boolean
            Get
                Return _fullscreenWheelAction = AppSettings.WheelActionZoom
            End Get
        End Property

        Public ReadOnly Property SetViewerWheelActionCommand As ICommand
        Public ReadOnly Property SetFullscreenWheelActionCommand As ICommand

        ''' <summary>Zuschnittrahmen per Zug im Viewer, siehe <see cref="AppSettings.ViewerCropDrag"/>.</summary>
        Public Property ViewerCropDrag As Boolean
            Get
                Return _viewerCropDrag
            End Get
            Set(value As Boolean)
                If _viewerCropDrag = value Then Return
                Me.RaiseAndSetIfChanged(_viewerCropDrag, value)
                AppSettingsService.Update(Sub(s) s.ViewerCropDrag = value)
            End Set
        End Property

        ''' <summary>Was der Editor NACH dem Speichern tut. Eine eigene kleine Gruppe, weil es weder
        ''' Anordnung noch Anzeige ist und die anderen Gruppen Nebenwirkungen haben.</summary>
        Private Sub SaveEditorBehaviourSettings()
            UpdateChangedSettings(Sub(s)
                                          s.EditorSaveAsOpensTarget = _editorSaveAsOpensTarget
                                          s.EditorAutoSaveOnLeave = _editorAutoSaveOnLeave
                                          s.SaveEditsBesideOriginal = _saveEditsBesideOriginal
                                      End Sub)
        End Sub

        Private Sub SaveDisplaySettings()

            UpdateChangedSettings(Sub(s)
                                          s.TransparencyBackgroundMode = _transparencyBackgroundMode
                                          s.TransparencyBackgroundColor = _transparencyBackgroundColor
                                      End Sub)
            _mainVm?.RefreshDisplayBindings()
        End Sub

        ''' <summary>Schreibt den Faktor GENAU DIESES Bildschirms in den gespeicherten Stand; die
        ''' Eintraege der uebrigen bleiben, wie sie in der Datei stehen. Frueher ging die ganze Liste
        ''' der Zeilen zurueck, und jede Zeile, die nicht den gespeicherten Wert trug, ueberschrieb ihn.</summary>
        Private Sub SaveApplicationScaleSettings(item As ScreenScaleItem)
            If item Is Nothing Then Return
            Dim name = AppSettingsService.NormalizeApplicationScaleScreen(item.ScreenName)
            Dim scale = item.Scale
            AppSettingsService.Update(
                Sub(s)
                    Dim factors = AppSettingsService.NormalizeScreenScaleFactors(s)
                    Dim index = factors.FindIndex(Function(f) String.Equals(f.ScreenName, name, StringComparison.Ordinal))
                    Dim entry As New ScreenScaleSetting With {.ScreenName = name, .Scale = scale}
                    If index >= 0 Then
                        factors(index) = entry
                    Else
                        factors.Add(entry)
                    End If
                    s.ApplicationScaleFactors = factors
                End Sub)
            Me.RaisePropertyChanged(NameOf(IsApplicationScaleRestartRequired))
        End Sub

        Private Sub SaveStartupSettings()
            UpdateChangedSettings(Sub(s)
                                          s.StartupImageMode = _startupImageMode
                                          s.GalleryOpenTarget = _galleryOpenTarget
                                          s.StartupNoImageMode = _startupNoImageMode
                                      End Sub)
        End Sub

        Private Sub SaveDeleteSettings()
            UpdateChangedSettings(Sub(s)
                                          s.DeleteSkipTrash = _deleteSkipTrash
                                          s.DeleteSkipConfirmation = _deleteSkipConfirmation
                                      End Sub)
        End Sub

        Private Sub SaveFileBrowserSettings()
            UpdateChangedSettings(Sub(s)
                                          s.ShowHiddenFolders = _showHiddenFolders
                                          s.GalleryShowCatalogOnlyFolders = _galleryShowCatalogOnlyFolders
                                          s.FollowLinkedFolders = _followLinkedFolders
                                          s.AllowFileOperationsOutsideHome = _allowFileOperationsOutsideHome
                                          s.GalleryShowFolders = _galleryShowFolders
                                          s.GalleryShowFolderThumbnails = _galleryShowFolderThumbnails
                                          s.GalleryShowParentFolder = _galleryShowParentFolder
                                          TileMarks.Write(s, _tileMarks)
                                          s.GalleryStacks = _galleryStacks
                                          s.GalleryIncludeSubfolders = _galleryIncludeSubfolders
                                          s.GalleryViewMode = _galleryViewMode
                                          s.GalleryStartupFolderMode = _galleryStartupFolderMode
                                          s.GalleryStartupCustomFolder = _galleryStartupCustomFolder
                                          s.GalleryTimelineMode = _galleryTimelineMode
                                          s.GalleryTileCaptionLeft = _galleryTileCaptionLeft
                                          s.GalleryTileCaptionRight = _galleryTileCaptionRight
                                      End Sub)
        End Sub

        Private Sub SaveLayoutSettings()
            UpdateChangedSettings(Sub(s)
                                          s.ViewerShowFilmstrip = _viewerShowFilmstrip
                                          s.ViewerFilmstripPosition = _viewerFilmstripPosition
                                          s.EditorFilmstripPosition = _editorFilmstripPosition
                                          s.FullscreenFilmstripPosition = _fullscreenFilmstripPosition
                                          s.FilmstripItemBadgesVisible = _filmstripItemBadgesVisible
                                          s.FilmstripPickBadge = _filmstripPickBadge
                                          s.FilmstripEditedBadgeVisible = _filmstripEditedBadgeVisible
                                          s.FilmstripKeepSelectionCentered = _filmstripKeepSelectionCentered
                                          s.GalleryTileFrame = _galleryTileFrame
                                          s.GalleryWallBadgesOnHover = _galleryWallBadgesOnHover
                                          s.FilmstripTileFrame = _filmstripTileFrame
                                          s.FilmstripTilesKeepAspect = _filmstripTilesKeepAspect
                                          s.GalleryTilesKeepAspect = _galleryTilesKeepAspect
                                          s.GalleryTileGap = _galleryTileGap
                                          s.FilmstripTileGap = _filmstripTileGap
                                          s.GalleryShowFooter = _galleryShowFooter
                                          s.ViewerShowFooter = _viewerShowFooter
                                          s.EditorShowFooter = _editorShowFooter
                                          s.ViewerSlideshowIntervalSeconds = _viewerSlideshowIntervalSeconds
                                          s.ViewerSlideshowShuffle = _viewerSlideshowShuffle
                                          s.ViewerAdvanceAfterRating = _viewerAdvanceAfterRating
                                          s.ViewerOpenFitToWindow = _viewerOpenFitToWindow
                                          s.ViewerKeepZoom = _viewerKeepZoom
                                          s.ViewerDoubleClickTarget = _viewerDoubleClickTarget
                                          s.EditorHomeTarget = _editorHomeTarget
                                          s.ViewerFitBehavior = _viewerFitBehavior
                                          s.EditorFitBehavior = _editorFitBehavior
                                          s.EditorFitMargin = _editorFitMargin
                                          s.EditorShowFilmstrip = _editorShowFilmstrip
                                          s.EditorGridSize = _editorGridSize
                                          s.EditorShowRulers = _editorShowRulers
                                          s.EditorShowGrid = _editorShowGrid
                                          s.EditorInfoSidebarExpanded = _editorInfoSidebarExpanded
                                          s.EditorLayersPanelExpanded = _editorLayersPanelExpanded
                                          s.EditorLayerThumbnails = _editorLayerThumbnails
                                          s.EditorToolSidebarCollapsed = _editorToolSidebarCollapsed
                                          s.EditorToolSelectorAuto = _editorToolSelectorAuto
                                          s.EditorToolSelectorSide = _editorToolSelectorSide
                                          s.EditorAdjustmentsPanelWidth = _editorAdjustmentsPanelWidth
                                          s.EditorDenoiseStrength = _editorDenoiseStrength
                                          s.EditorAdjustmentsPanelOnLeft = _editorAdjustmentsPanelOnLeft
                                          s.EditorAdjustmentsScrollBarAlwaysVisible = _editorAdjustmentsScrollBarAlwaysVisible
                                          s.EditorToolSwitcher = _editorToolSwitcher
                                          s.ColoredSliders = _coloredSliders
                                          s.EditorCompactAdjustments = _editorCompactAdjustments
                                          s.EditorCompactAutoCollapse = _editorCompactAutoCollapse
                                          s.EditorCompactGroupOrder = _editorCompactGroupOrder
                                          s.EditorStartupTool = _editorStartupTool
                                          s.PsdTextImport = _psdTextImport
                                          s.EditorToolGroupOrder = _editorToolGroupOrder
                                          s.HiddenAdjustmentGroups = _versteckteAnpassungsgruppen
                                          s.DefaultSaveFormat = _defaultSaveFormat
                                          s.EditorSaveAsNamePattern = _editorSaveAsNamePattern
                                          s.ViewerInfoSidebarExpanded = _viewerInfoSidebarExpanded
                                          s.FullscreenInfoSidebarExpanded = _fullscreenInfoSidebarExpanded
                                          s.FullscreenFilmstripPinned = _fullscreenFilmstripPinned
                                          s.FullscreenRatingBarVisible = _fullscreenRatingBarVisible
                                          s.GalleryInfoSidebarExpanded = _galleryInfoSidebarExpanded
                                      End Sub)
        End Sub

        Private Sub SavePerformanceSettings()
            UpdateChangedSettings(Sub(s)
                                          s.ThumbnailCacheEnabled = _thumbnailCacheEnabled
                                          s.ThumbnailQuality = _thumbnailQuality
                                          s.ThumbnailHighResolution = _thumbnailHighResolution
                                          s.GalleryThumbnailMemoryCacheCapacity = _thumbnailMemoryCacheCapacity
                                          s.JpgSaveQuality = _jpgSaveQuality
                                          s.PreserveMetadataOnSave = _preserveMetadataOnSave
                                          s.SyncCatalogToXmp = _syncCatalogToXmp
                                          s.ReadPp3Sidecars = _readPp3Sidecars
                                          s.ShowCaptureTimeInLocalZone = _showCaptureTimeInLocalZone
                                          s.CreateXmpSidecarIfMissing = _createXmpSidecarIfMissing
                                          s.WriteKeywordsToFileXmp = _writeKeywordsToFileXmp
                                          s.WriteKeywordsToFileIptc = _writeKeywordsToFileIptc
                                          s.WriteMarksToFile = _writeMarksToFile
                                          s.DevelopRawThumbnails = _developRawThumbnails
                                          s.DevelopRawInViewer = _developRawInViewer
                                          s.DevelopRawInViewerWithoutRecipe = _developRawInViewerWithoutRecipe
                                          s.ViewerTransitionTile = _viewerTransitionTile
                                          s.CompareRawFullResolution = _compareRawFullResolution
                                          s.ViewerRawFullResolution = _viewerRawFullResolution
                                          s.PrefetchNeighborsInViewer = _prefetchNeighborsInViewer
                                          s.WarmEditorFromGallery = _warmEditorFromGallery
                                      End Sub)
        End Sub



        Public Async Sub RefreshThumbnailCacheFolders()
            ' Läuft schon eine Erhebung, wird die neue Anforderung vorgemerkt statt verworfen: sonst
            ' zeigte die Liste nach dem Löschen eines Ordners noch das Ergebnis von davor.
            If _isThumbnailCacheRefreshing Then
                _isThumbnailCacheRefreshQueued = True
                Return
            End If

            _isThumbnailCacheRefreshing = True
            RaiseFolderListChanged()
            ' Den belegten Platz der Vorschaubilder und den Datenordner gleich mit nachsehen.
            RefreshThumbnailCacheStorage()
            RaiseDataFolderChanged()
            Try
                Do
                    _isThumbnailCacheRefreshQueued = False
                    Dim folders = Await Services.ThumbnailCacheService.GetFolderCachesAsync()

                    ' Die Katalogzahlen dazu - und Ordner, die NUR im Katalog stehen. Zum Aufraeumen
                    ' gehoert beides, und eine Zeile verschwindet erst, wenn nichts mehr da ist.
                    Dim katalog = Await Task.Run(Function() Services.LibraryService.Instance.GetCatalogFolderCounts())
                    Dim bekannt As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                    For Each item In folders
                        If String.IsNullOrEmpty(item.FolderPath) Then Continue For
                        bekannt.Add(item.FolderPath)
                        Dim anzahl = 0
                        katalog.TryGetValue(item.FolderPath, anzahl)
                        item.CatalogCount = anzahl
                    Next
                    Dim nurKatalog = katalog.Where(Function(kv) Not bekannt.Contains(kv.Key)).
                                             Select(Function(kv) New Services.ThumbnailCacheFolderInfo With {
                                                 .CacheId = "",
                                                 .FolderPath = kv.Key,
                                                 .ThumbnailCount = 0,
                                                 .SizeBytes = 0,
                                                 .CatalogCount = kv.Value,
                                                 .Exists = IO.Directory.Exists(kv.Key)})

                    ThumbnailCacheFolders.Clear()
                    For Each item In folders.Concat(nurKatalog).
                                             Where(Function(f) f.HasAnything).
                                             OrderBy(Function(f) f.DisplayName, StringComparer.OrdinalIgnoreCase)
                        ThumbnailCacheFolders.Add(item)
                    Next
                    ' Die gruppierte Anzeige haengt daran und muss mit - sonst zeigt sie nach dem
                    ' Aufraeumen weiter die Zahlen von davor.
                    RebuildFolderRows()
                Loop While _isThumbnailCacheRefreshQueued
            Catch
                ' Ein Async Sub reicht Ausnahmen an niemanden weiter - unbehandelt beendet das die App.
                ThumbnailCacheFolders.Clear()
                RebuildFolderRows()
            Finally
                _isThumbnailCacheRefreshing = False
                RaiseFolderListChanged()
            End Try
        End Sub

        ''' <summary>Die Ordner, die eine Zeile als STARTPUNKTE fuer einen rekursiven Lauf meint.
        '''
        ''' Bei einer WURZEL ist das die Wurzel ALLEIN und nicht zusaetzlich ihre bekannten
        ''' Unterordner: der Lauf steigt ohnehin rekursiv, und jeder mitgegebene Unterordner liefe
        ''' ein zweites Mal durch dieselben Dateien. Bei einem grossen Baum steht dann ein
        ''' Vielfaches in der Zielliste, der Fortschritt zaehlt zu hoch, und jede Datei wird
        ''' mehrfach geprueft. Die Wurzel deckt auch den Fall ab, dass zu ihr noch gar nichts
        ''' abgelegt ist - dann hat sie keine Mitglieder und waere sonst leer ausgegangen.
        '''
        ''' Bei der UEBERSCHRIFT die Mitglieder, aber aufgeraeumt: sie liegen unter keiner Wurzel,
        ''' koennen aber untereinander verschachtelt sein.</summary>
        Private Shared Function FolderPathsOf(row As CatalogFolderRow) As List(Of String)
            If row Is Nothing Then Return New List(Of String)()
            If row.Kind = CatalogFolderRowKind.WatchedRoot Then
                Return If(row.Path.Length > 0, New List(Of String) From {row.Path}, New List(Of String)())
            End If
            Dim paths = row.Members.Where(Function(m) m IsNot Nothing AndAlso Not String.IsNullOrEmpty(m.FolderPath)).
                                    Select(Function(m) m.FolderPath).ToList()
            Return AppSettingsService.NormalizeCatalogWatchFolders(paths)
        End Function

        ''' <summary>Startet die Gesichtssuche fuer eine Ordnermenge. Ohne Ordner geschieht nichts;
        ''' die Meldung dazu steht am Lauf selbst.</summary>
        Private Function ScanFacesForFoldersAsync(folders As IList(Of String)) As Task
            Dim list = If(folders, New List(Of String)()).Where(Function(f) Not String.IsNullOrWhiteSpace(f)).ToList()
            If list.Count = 0 OrElse FaceIndex Is Nothing Then Return Task.CompletedTask
            Return FaceIndex.StartForFoldersAsync(list)
        End Function

        ''' <summary>Nur die gewählte Wurzel (bei Gruppenköpfen deren zusammengefasste Ordner)
        ''' durchgehen. Der Kataloglauf erkennt unveränderte Dateien und führt darauf lediglich
        ''' die fehlende KI-Analyse aus, statt Metadaten unnötig neu einzulesen.</summary>
        Private Function RunAiTaggingForFoldersAsync(folders As IList(Of String)) As Task
            Dim list = If(folders, New List(Of String)()).Where(Function(f) Not String.IsNullOrWhiteSpace(f)).ToList()
            If list.Count = 0 OrElse Not ImageTaggingService.Enabled OrElse CatalogIndex Is Nothing Then Return Task.CompletedTask
            Return CatalogIndex.StartForFoldersAsync(list)
        End Function

        ''' <summary>Raeumt eine Zeile auf - bei einer Wurzel samt allem, was sie zusammenfasst.
        '''
        ''' MIT RUECKFRAGE, genau wie die Sammelaktion. Eine Zeile sieht nach "diesem einen Ordner"
        ''' aus, ist bei einer Wurzel aber der ganze Baum darunter - hunderte Ordner hinter einem
        ''' Klick. Und eine Reihe, in der nur manche Wege nachfragen, erzieht dazu, die Frage
        ''' wegzuklicken.</summary>
        Private Function CleanFolderRowAsync(row As CatalogFolderRow, catalog As Boolean, thumbnails As Boolean) As Task
            If row Is Nothing Then Return Task.CompletedTask
            Return ConfirmAndCleanAsync(row.Members, catalog, thumbnails)
        End Function

        ''' <summary>Der Satz, wenn die Sperre der Hintergrundlaeufe belegt ist. An EINER Stelle,
        ''' weil ihn mehrere Aufraeumwege brauchen und zwei Fassungen desselben Satzes zwei
        ''' Uebersetzungen waeren.</summary>
        Private Shared ReadOnly Property OtherWindowBusyMessage As String
            Get
                Return LocalizationService.T("In einem anderen Fenster läuft gerade ein Hintergrundlauf. Bitte danach noch einmal versuchen.")
            End Get
        End Property

        ''' <summary>Der gemeinsame Weg fuer eine Zeile und fuer die ganze gefilterte Menge.
        '''
        ''' EIN Neuaufbau am Ende und nicht je Ordner: bei tausend Ordnern waeren das tausend
        ''' Erhebungen ueber Cache und Katalog, und die Liste flackerte dabei durch.
        '''
        ''' HAELT DIE SPERRE DER HINTERGRUNDLAEUFE, solange geraeumt wird. Das Aufraeumen ist ein
        ''' SCHREIBLAUF wie der Katalogindex: es loescht Katalogzeilen und schreibt das
        ''' Ordnerverzeichnis des Vorschau-Zwischenspeichers neu. Ohne die Sperre konnte im zweiten
        ''' Fenster ein Indexlauf genau daran arbeiten, waehrend hier geloescht wird - der eine
        ''' schreibt seine Fassung der index.json zurueck, und die Eintraege des anderen sind weg
        ''' oder tauchen wieder auf. Die Laeufe IM EIGENEN Fenster halten die beiden Loeschwege
        ''' selbst an (siehe LibraryService.StopBackgroundWriters); diese Sperre ist die zweite
        ''' Haelfte davon, gegen das andere Fenster.
        '''
        ''' GEHOLT WIRD SIE ueber die Aufraeumklammer, nicht ueber TryAcquire: DeleteFolderCatalogData
        ''' nimmt je Ordner dieselbe Sperre, und ein zweiter echter Erwerb scheitert an der eigenen
        ''' Datei. Mit der Rohsperre flogen die Vorschaubilder, die Katalogzeilen aber blieben stehen
        ''' und die Meldung zaehlte wortlos null.
        '''
        ''' Raeumt die gewaehlten Ordner auf - ALS HINTERGRUNDLAUF mit Anzeige.
        '''
        ''' Es lief einmal geradeheraus auf dem Anzeigefaden. Bei 1800 Ordnern loescht die Schleife
        ''' je Ordner einen Vorschau-Zwischenspeicher und die Katalogzeilen darunter; die Anwendung
        ''' stand dabei still und sagte kein Wort - beim LOESCHENDEN Weg der schlechteste Moment
        ''' dafuer. Derselbe Fehler wie beim Knopf „Datenbank bereinigen", eine Ebene tiefer.
        '''
        ''' Der Abbruch wirkt ZWISCHEN den Ordnern: was bis dahin weg ist, bleibt weg, und der
        ''' Abschlusssatz nennt die Zahlen. Ein Ordner mittendrin wird nicht halb geraeumt.</summary>
        Private Async Function CleanFolderSetAsync(targets As IEnumerable(Of ThumbnailCacheFolderInfo),
                                                   catalog As Boolean, thumbnails As Boolean) As Task
            Dim list = If(targets, Enumerable.Empty(Of ThumbnailCacheFolderInfo)()).
                       Where(Function(t) t IsNot Nothing).ToList()
            If list.Count = 0 Then
                ThumbnailCacheResultMessage = LocalizationService.T("Nichts zu entfernen.")
                Return
            End If

            Dim thumbsRemoved = 0
            Dim catalogRemoved = 0
            Dim summary = Await Cleanup.StartFolderCleanupAsync(
                Function(report, token)
                    Dim done = 0
                    report(0, list.Count)
                    For Each item In list
                        If token.IsCancellationRequested Then Exit For
                        Try
                            If thumbnails AndAlso Not String.IsNullOrEmpty(item.CacheId) Then
                                thumbsRemoved += Services.ThumbnailCacheService.DeleteFolderCacheById(item.CacheId)
                            End If
                            If catalog AndAlso Not String.IsNullOrEmpty(item.FolderPath) Then
                                catalogRemoved += Services.LibraryService.Instance.DeleteFolderCatalogData(item.FolderPath)
                            End If
                        Catch ex As Exception
                            ' Ein einzelner Ordner, der klemmt, darf die uebrigen nicht aufhalten.
                            DiagnosticLogService.LogException("Settings.CleanFolderSet", ex)
                        End Try
                        done += 1
                        report(done, list.Count)
                    Next
                    Return SummarizeFolderCleanup(thumbsRemoved, catalogRemoved, catalog, thumbnails,
                                                  token.IsCancellationRequested)
                End Function)

            ' DAS ERGEBNIS GEHOERT UNTER DIE LISTE. Die Laufanzeige darueber ist nur sichtbar,
            ' solange gearbeitet wird - stuende die Abschlussmeldung nur dort, waere sie im selben
            ' Augenblick weg, in dem sie entsteht, und hier bliebe die Meldung der VORIGEN Aktion
            ' stehen. Leer heisst: es lief gar nicht, dann bleibt stehen, was steht.
            If Not String.IsNullOrEmpty(summary) Then ThumbnailCacheResultMessage = summary

            RefreshThumbnailCacheFolders()
            ' Die Personenwand liegt woanders: mit den Katalogdaten gehen auch Gesichter, und eine
            ' Gruppe, deren Bilder es nicht mehr gibt, darf dort nicht stehenbleiben.
            _mainVm?.People?.RefreshPeople()
            _mainVm?.Gallery?.LoadCurrentFolder()
        End Function

        Private Shared Function SummarizeFolderCleanup(thumbsRemoved As Integer, catalogRemoved As Integer,
                                                       catalog As Boolean, thumbnails As Boolean,
                                                       cancelled As Boolean) As String
            Dim parts As New List(Of String)()
            If thumbnails Then parts.Add(String.Format(LocalizationService.T("{0} Vorschaubilder"), thumbsRemoved))
            If catalog Then parts.Add(String.Format(LocalizationService.T("{0} Katalogeinträge"), catalogRemoved))
            If parts.Count = 0 Then Return LocalizationService.T("Nichts zu entfernen.")
            Dim text = String.Join(", ", parts) & " " & LocalizationService.T("entfernt.")
            ' Nach einem Abbruch gehoert dazu, dass es NICHT alles war - sonst liest sich die Zahl
            ' wie ein vollstaendiger Lauf.
            If cancelled Then text &= " " & LocalizationService.T("Abgebrochen.")
            Return text
        End Function

        ''' <summary>Dieselben drei Wege ueber ALLE gerade gefilterten Ordner.</summary>
        Private Function CleanFilteredAsync(catalog As Boolean, thumbnails As Boolean) As Task
            Return ConfirmAndCleanAsync(FilteredFolderTargets(), catalog, thumbnails)
        End Function

        ''' <summary>Fragt nach und raeumt dann auf - DER EINE Weg fuer jede Aufraeum-Aktion.
        '''
        ''' Die Rueckfrage nennt die Anzahl: bei 1800 Ordnern ist der Unterschied zwischen "die drei
        ''' Treffer" und "der ganze Bestand" genau das, was man vorher wissen will. Auch der
        ''' harmlose Fall - nur Vorschaubilder - wird gefragt: eine Reihe, in der nur zwei von drei
        ''' Wegen nachfragen, erzieht dazu, die Frage wegzuklicken.</summary>
        Private Async Function ConfirmAndCleanAsync(folders As IEnumerable(Of ThumbnailCacheFolderInfo),
                                                    catalog As Boolean, thumbnails As Boolean) As Task
            Dim targets = If(folders, Enumerable.Empty(Of ThumbnailCacheFolderInfo)()).
                          Where(Function(t) t IsNot Nothing).ToList()
            If targets.Count = 0 Then
                ThumbnailCacheResultMessage = LocalizationService.T("Nichts zu entfernen.")
                Return
            End If

            Dim titleText As String, question As String
            If catalog AndAlso thumbnails Then
                titleText = LocalizationService.T("Alles entfernen")
                question = LocalizationService.T("Katalogdaten und Vorschaubilder dieser Ordner entfernen?")
            ElseIf catalog Then
                titleText = LocalizationService.T("Katalogdaten entfernen")
                question = LocalizationService.T("Katalogdaten dieser Ordner entfernen?")
            Else
                titleText = LocalizationService.T("Vorschaubilder löschen")
                question = LocalizationService.T("Vorschaubilder dieser Ordner löschen?")
            End If

            Dim detail = String.Format(LocalizationService.T("Betroffen sind {0} Ordner."), targets.Count.ToString("N0"))
            If catalog Then
                detail &= " " & String.Format(
                    LocalizationService.T("Darin stehen {0} Katalogeinträge mit Bewertung, Etikett, Stichwörtern und gefundenen Personen. Die Bilddateien selbst bleiben unverändert."),
                    targets.Sum(Function(t) t.CatalogCount).ToString("N0"))
            Else
                detail &= " " & LocalizationService.T("Die Vorschaubilder entstehen beim nächsten Ansehen von selbst wieder. Katalogdaten bleiben unberührt.")
            End If

            If _mainVm IsNot Nothing Then
                If Not Await _mainVm.ShowConfirmAsync(titleText, question & " " & detail,
                                                      LocalizationService.T("Entfernen"),
                                                      LocalizationService.T("Abbrechen")) Then Return
            End If
            Await CleanFolderSetAsync(targets, catalog, thumbnails)
        End Function

        Private Shared Function FormatBytes(bytes As Long) As String
            If bytes < 1024 Then Return $"{bytes:N0} B"
            Dim kb = bytes / 1024.0
            If kb < 1024 Then Return $"{kb:N1} KB"
            Dim mb = kb / 1024.0
            If mb < 1024 Then Return $"{mb:N1} MB"
            Return $"{mb / 1024.0:N1} GB"
        End Function

        ''' <summary>Was beim Start galt. Gelesen wird die Umgebungsvariable und danach durch
        ''' dieselbe Aufbereitung geschickt wie die Einstellung selbst - sonst verglichen sich
        ''' "HDMI-A-1=1.25" und "HDMI-A-1=1,25" als verschieden, und die Anwendung verlangte einen
        ''' Neustart, der nichts aendern wuerde.</summary>
        Private Shared Function ReadRunningScaleFactors() As String
            Dim value = Environment.GetEnvironmentVariable("AVALONIA_SCREEN_SCALE_FACTORS")
            If String.IsNullOrWhiteSpace(value) Then Return ""

            Dim parsed As New List(Of ScreenScaleSetting)()
            For Each entry In value.Split(";"c)
                If String.IsNullOrWhiteSpace(entry) Then Continue For
                Dim parts = entry.Split({"="c}, 2)
                If parts.Length <> 2 Then Continue For
                Dim scale As Double
                If Not Double.TryParse(parts(1), NumberStyles.Float, CultureInfo.InvariantCulture, scale) Then Continue For
                parsed.Add(New ScreenScaleSetting With {
                    .ScreenName = parts(0), .Scale = scale})
            Next
            Return AppSettingsService.BuildScreenScaleFactors(parsed)
        End Function

        Private Sub RaiseStartupImageModeProperties()
            Me.RaisePropertyChanged(NameOf(IsStartupGalleryMode))
            Me.RaisePropertyChanged(NameOf(IsStartupViewerMode))
            Me.RaisePropertyChanged(NameOf(IsStartupEditorMode))
            Me.RaisePropertyChanged(NameOf(IsStartupFullscreenMode))
        End Sub

        Private Sub RaiseStartupNoImageModeProperties()
            Me.RaisePropertyChanged(NameOf(IsStartupNoImageGalleryMode))
            Me.RaisePropertyChanged(NameOf(IsStartupNoImageViewerMode))
            Me.RaisePropertyChanged(NameOf(IsStartupNoImageEditorMode))
        End Sub

        Private Sub RaiseGalleryStartupFolderModeProperties()
            Me.RaisePropertyChanged(NameOf(IsGalleryStartupPicturesFolder))
            Me.RaisePropertyChanged(NameOf(IsGalleryStartupLastFolder))
            Me.RaisePropertyChanged(NameOf(IsGalleryStartupCustomFolder))
            Me.RaisePropertyChanged(NameOf(IsGalleryStartupImmich))
            Me.RaisePropertyChanged(NameOf(IsGalleryStartupNextcloud))
        End Sub

        Private Sub RaiseGalleryTimelineModeProperties()
            Me.RaisePropertyChanged(NameOf(GalleryTimelineEnabled))
        End Sub

        Private Sub RaiseWindowButtonsSideProperties()
            Me.RaisePropertyChanged(NameOf(IsWindowButtonsSystem))
            Me.RaisePropertyChanged(NameOf(IsWindowButtonsLeft))
            Me.RaisePropertyChanged(NameOf(IsWindowButtonsRight))
        End Sub

        Private Sub RaiseThemeModeProperties()
            Me.RaisePropertyChanged(NameOf(IsDarkThemeMode))
            Me.RaisePropertyChanged(NameOf(IsLightThemeMode))
            Me.RaisePropertyChanged(NameOf(IsGrayDarkThemeMode))
            Me.RaisePropertyChanged(NameOf(IsGrayLightThemeMode))
            Me.RaisePropertyChanged(NameOf(IsBlueGrayThemeMode))
            Me.RaisePropertyChanged(NameOf(IsLightOrGrayLightThemeMode))
            Me.RaisePropertyChanged(NameOf(IsDarkOrGrayDarkThemeMode))
        End Sub

        Private Sub RaiseAccentProperties()
            Me.RaisePropertyChanged(NameOf(IsOrangeAccent))
            Me.RaisePropertyChanged(NameOf(IsRedAccent))
            Me.RaisePropertyChanged(NameOf(IsPinkAccent))
            Me.RaisePropertyChanged(NameOf(IsPurpleAccent))
            Me.RaisePropertyChanged(NameOf(IsBlueAccent))
            Me.RaisePropertyChanged(NameOf(IsCyanAccent))
            Me.RaisePropertyChanged(NameOf(IsTealAccent))
            Me.RaisePropertyChanged(NameOf(IsGreenAccent))
            Me.RaisePropertyChanged(NameOf(IsYellowAccent))
        End Sub

        ''' <summary>Nach einem Sprachwechsel. Der Baumdurchlauf ueber das Fenster erreicht nur
        ''' LITERALE in der Anzeige - alles, was aus DATEN kommt, muss hier nachgezogen werden:
        ''' Sammlungen, die ihren Text in sich tragen, werden neu gebaut, berechnete Texte neu
        ''' gemeldet. Ohne das stand die halbe Einstellungsseite weiter in der alten Sprache.</summary>
        Public Sub RefreshLocalization()
            BuildAdjustmentGroupItems()
            BuildInfoPanelRowItems()
            BuildTileCaptionSlots()
            BuildModelGroups()
            BuildLanguageOptions()
            BuildAiTagsXmpLanguageOptions()
            BuildDateFormatOptions()
            BuildPickerReadoutOptions()
            BuildRawXTransPassesOptions()
            ' Die Kartennamen tragen ihre Bauart als übersetztes Wort in sich - sie stünden nach
            ' einem Sprachwechsel sonst in der alten Sprache da. Nur, wenn schon abgefragt.
            If KnownCards().Count > 0 Then BuildGpuDeviceOptions()
            Me.RaisePropertyChanged(NameOf(GpuDeviceMissingText))
            For Each n In {NameOf(FolderSummaryText),
                           NameOf(LensDatabaseInfo), NameOf(AdjustmentGroupItems),
                           NameOf(InfoPanelRowItems), NameOf(InfoPanelSectionItems), NameOf(WindowTitleFactItems),
                           NameOf(ModelGroups), NameOf(ShownModelGroups), NameOf(GpuAccelerationStatusText),
                           NameOf(CameraProfileCountText)}
                Me.RaisePropertyChanged(n)
            Next
            ' Die Zeilen tragen ihre Texte selbst (Titel, Zahlen, "Ordner fehlt") und lesen sie beim
            ' Bauen - nach einem Sprachwechsel muessen sie deshalb neu entstehen.
            RebuildFolderRows()
            ' Dasselbe fuer die Stufen des Schriftgrads: ihr Tooltip traegt "Standard" als
            ' uebersetztes Wort, und die Liste entsteht nur einmal.
            _fontSizeOffsetOptions = Nothing
            Me.RaisePropertyChanged(NameOf(FontSizeOffsetOptions))
            ' Ebenso die Stufen des regelmaessigen Index: neue Eintraege, damit die Auswahl ihren
            ' Namen neu liest, und die Wahl zeigt danach auf den neuen Eintrag derselben Stufe.
            _catalogIndexIntervalOptions = Nothing
            Me.RaisePropertyChanged(NameOf(CatalogIndexIntervalOptions))
            Me.RaisePropertyChanged(NameOf(SelectedCatalogIndexInterval))
        End Sub

        Private Shared Sub ApplyTheme(themeMode As String, accentColor As String, accentStrength As Integer)
            Dim app = Application.Current
            If app Is Nothing Then Return

            themeMode = AppSettingsService.NormalizeThemeMode(themeMode)
            accentColor = AppSettingsService.NormalizeAccentColor(accentColor)
            ' EINMAL hier, nicht an jeder Verwendung: unter dieser Zeile ist "accentColor" die Farbe,
            ' wie sie wirken soll, und alles Abgeleitete (Text.Accent und die vier Akzentpinsel)
            ' erbt die Abschwaechung von selbst. Eine zweite Stelle waere eine, die man vergisst.
            accentColor = ToHex(DerivedAccentColor(accentColor, accentStrength))

            Select Case themeMode
                Case "Light"
                    app.RequestedThemeVariant = ThemeVariant.Light
                Case Else
                    app.RequestedThemeVariant = ThemeVariant.Dark
            End Select

            Dim isDark = themeMode <> "Light"

            ' ALLE PINSEL IN EINEM ZUG. Jede einzelne Zuweisung an app.Resources meldet "Ressourcen
            ' geaendert", und jede Meldung laeuft durch den ganzen Baum jedes Fensters; mit gut
            ' neunzig Pinseln je Wechsel dauerte ein Klick auf ein Design im Einrichtungsassistenten
            ' so lange, dass die Anwendung abgestuerzt schien (Nutzerbefund). Gesammelt und mit
            ' SetItems gesetzt ist es eine Meldung; die Werte sind dieselben.
            Dim pending As New Dictionary(Of Object, Object)()
            _pendingThemeResources = pending
            Try
                ApplyThemeBrushes(themeMode, accentColor, isDark)
                SetAccentBrushes(accentColor, isDark)
                MirrorAppearanceBrushes()
                ' "Pix" im Logo der Fensterleiste folgt dem Akzent, samt Staerke (siehe oben).
                pending("FP.Logo.Dark") = AccentLogoService.GetTintedLogo(AccentLogoService.DarkLogoUri, accentColor)
                pending("FP.Logo.Light") = AccentLogoService.GetTintedLogo(AccentLogoService.LightLogoUri, accentColor)
            Finally
                _pendingThemeResources = Nothing
            End Try
            Dim resources = TryCast(app.Resources, Avalonia.Controls.ResourceDictionary)
            If resources IsNot Nothing Then
                resources.SetItems(pending)
            Else
                For Each entry In pending
                    app.Resources(entry.Key) = entry.Value
                Next
            End If
            ApplyFluentAccentPalette(accentColor)
        End Sub

        ''' <summary>Pinsel, die ApplyTheme sammelt, bevor es sie in einem Zug setzt; ausserhalb
        ''' von ApplyTheme Nothing. Nur auf dem Anzeigefaden benutzt.</summary>
        Private Shared _pendingThemeResources As Dictionary(Of Object, Object)

        ''' <summary>Die Flaechen-, Schrift-, Rahmen- und Auswahlfarben des Designs.</summary>
        Private Shared Sub ApplyThemeBrushes(themeMode As String, accentColor As String, isDark As Boolean)
            If themeMode = "GrayDark" Then
                SetBrush("FP.Bg.Root", "#1B1F20")
                SetBrush("FP.Bg.Dark", "#1E2021")
                SetBrush("FP.Bg.Panel", "#232628")
                SetBrush("FP.Bg.Content", "#202426")
                SetBrush("FP.Bg.Elevated", "#2C3030")
                SetBrush("FP.Bg.Hover", "#323536")
                SetBrush("FP.Bg.Input", "#1F2122")
                SetBrush("FP.Bg.Active", "#323536")
                SetBrush("FP.Text.Primary", "#F1F2F2")
                SetBrush("FP.Text.Secondary", "#D0D3D4")
                SetBrush("FP.Text.Muted", "#9A9FA1")
                SetBrush("FP.Text.Accent", accentColor)
                SetBrush("FP.Border.Subtle", "#2A2D2F")
                SetBrush("FP.Border.Normal", "#3A3E40")
                SetBrush("FP.Border.Strong", "#555A5C")
                SetBrush("FP.Sel.Bg", "#323536")
                SetBrush("FP.Sel.Hover", "#3A3E40")
            ElseIf themeMode = "BlueGray" Then
                ' Dunkles Blaugrau: Blau liegt durchgehend etwa acht bis elf Stufen ueber Rot. Die
                ' tiefste Flaeche (Root) traegt das Bild, Seitenleisten und Kopf liegen eine Stufe,
                ' Menues zwei Stufen darueber; Felder sind etwas blauer als ihre Umgebung.
                SetBrush("FP.Bg.Root", "#161920")
                SetBrush("FP.Bg.Dark", "#191C24")
                SetBrush("FP.Bg.Panel", "#1E222A")
                SetBrush("FP.Bg.Content", "#20242D")
                SetBrush("FP.Bg.Elevated", "#252A35")
                SetBrush("FP.Bg.Hover", "#2E333E")
                SetBrush("FP.Bg.Input", "#181E2B")
                SetBrush("FP.Bg.Active", "#3C414D")
                SetBrush("FP.Text.Primary", "#E8EAEE")
                SetBrush("FP.Text.Secondary", "#BCC1C9")
                SetBrush("FP.Text.Muted", "#878D98")
                SetBrush("FP.Text.Accent", accentColor)
                SetBrush("FP.Border.Subtle", "#272C36")
                SetBrush("FP.Border.Normal", "#353A46")
                SetBrush("FP.Border.Strong", "#5E636E")
                SetBrush("FP.Sel.Bg", "#3C414D")
                SetBrush("FP.Sel.Hover", "#454A57")
            ElseIf themeMode = "GrayLight" Then
                SetBrush("FP.Bg.Root", "#33383B")
                SetBrush("FP.Bg.Dark", "#1E2021")
                SetBrush("FP.Bg.Panel", "#4A5057")
                SetBrush("FP.Bg.Content", "#464B50")
                SetBrush("FP.Bg.Elevated", "#404649")
                SetBrush("FP.Bg.Hover", "#5A6065")
                ' Die Feldflaeche liegt deutlich unter der Menueflaeche (Elevated): mit #3E4348
                ' lag ein Suchfeld im Aufklapper fast auf dessen Farbe und wirkte gesperrt
                ' (Nutzerbefund). Abstand jetzt wie in den anderen Themen eine klare Stufe.
                SetBrush("FP.Bg.Input", "#2A2E32")
                SetBrush("FP.Bg.Active", "#5A6065")
                SetBrush("FP.Text.Primary", "#F1F2F2")
                SetBrush("FP.Text.Secondary", "#D7D9DB")
                SetBrush("FP.Text.Muted", "#C7CACA")
                SetBrush("FP.Text.Accent", accentColor)
                SetBrush("FP.Border.Subtle", "#4E545A")
                SetBrush("FP.Border.Normal", "#5A5F63")
                SetBrush("FP.Border.Strong", "#747A7F")
                SetBrush("FP.Sel.Bg", "#5A6065")
                SetBrush("FP.Sel.Hover", "#62686D")
            ElseIf isDark Then
                SetBrush("FP.Bg.Root", "#0B0E11")
                SetBrush("FP.Bg.Dark", "#0E1216")
                SetBrush("FP.Bg.Panel", "#11161B")
                SetBrush("FP.Bg.Content", "#141A20")
                SetBrush("FP.Bg.Elevated", "#192128")
                SetBrush("FP.Bg.Hover", "#1F2830")
                SetBrush("FP.Bg.Input", "#10161B")
                SetBrush("FP.Bg.Active", "#24303A")
                SetBrush("FP.Text.Primary", "#E7ECF0")
                SetBrush("FP.Text.Secondary", "#A6AFB7")
                SetBrush("FP.Text.Muted", "#6C7780")
                SetBrush("FP.Text.Accent", accentColor)
                SetBrush("FP.Border.Subtle", "#182028")
                SetBrush("FP.Border.Normal", "#26313B")
                SetBrush("FP.Border.Strong", "#34414C")
                SetBrush("FP.Sel.Bg", "#24303A")
                SetBrush("FP.Sel.Hover", "#2A3742")
            Else
                SetBrush("FP.Bg.Root", "#FCFCFC")
                SetBrush("FP.Bg.Dark", "#F7F7F8")
                SetBrush("FP.Bg.Panel", "#FAFAFA")
                SetBrush("FP.Bg.Content", "#FFFFFF")
                SetBrush("FP.Bg.Elevated", "#F6F6F7")
                SetBrush("FP.Bg.Hover", "#F0F1F3")
                SetBrush("FP.Bg.Input", "#FFFFFF")
                SetBrush("FP.Bg.Active", "#E8EDF2")
                SetBrush("FP.Text.Primary", "#111827")
                SetBrush("FP.Text.Secondary", "#2F3A48")
                SetBrush("FP.Text.Muted", "#5F6B7A")
                SetBrush("FP.Text.Accent", accentColor)
                SetBrush("FP.Border.Subtle", "#EBEBED")
                SetBrush("FP.Border.Normal", "#DADDE2")
                SetBrush("FP.Border.Strong", "#A8B0BB")
                SetBrush("FP.Sel.Bg", "#E8EDF2")
                SetBrush("FP.Sel.Hover", "#DCE4EC")
            End If
        End Sub

        ''' <summary>Checkboxen und Standard-ToggleSwitches kommen aus Fluent und lesen ihre
        ''' Akzentfarbe direkt aus dessen Palette, nicht aus unseren FP.*-Pinseln. Ohne dieses
        ''' Nachziehen folgten eigene Knöpfe der eingestellten Akzentstärke, die Häkchen aber
        ''' weiterhin der vollen Ausgangsfarbe.</summary>
        Private Shared Sub ApplyFluentAccentPalette(accentColor As String)
            Dim app = Application.Current
            If app Is Nothing Then Return

            Dim accent As Avalonia.Media.Color = Avalonia.Media.Color.Parse(accentColor)
            For Each theme In app.Styles.OfType(Of FluentTheme)()
                For Each themeVariant As ThemeVariant In New ThemeVariant() {ThemeVariant.Light, ThemeVariant.Dark}
                    Dim palette As ColorPaletteResources = Nothing
                    If theme.Palettes.TryGetValue(themeVariant, palette) AndAlso palette IsNot Nothing Then
                        palette.Accent = accent
                    End If
                Next
            Next
        End Sub

        ''' <summary>Schluessel des Standarderscheinungsbilds, die eine FerrumPix-Farbe abbilden.
        ''' Links steht der Schluessel, den eine Standardvorlage liest, rechts die Farbe, die er
        ''' haben soll.
        '''
        ''' Die letzten neun sind Haekchen und Punkt auf der Akzentflaeche eines angehakten
        ''' Kaestchens und eines gewaehlten Optionsfelds, auch beim Darueberfahren und Druecken:
        ''' das Standarderscheinungsbild setzt sie fest weiss, auf einem gelben Akzent kaum zu
        ''' sehen.</summary>
        Private Shared ReadOnly MirroredBrushKeys As (Target As String, Source As String)() = {
            ("MenuFlyoutPresenterBackground", "FP.Bg.Elevated"),
            ("MenuFlyoutPresenterBorderBrush", "FP.Border.Normal"),
            ("ComboBoxDropDownBackground", "FP.Bg.Elevated"),
            ("ComboBoxDropDownBorderBrush", "FP.Border.Normal"),
            ("ComboBoxItemBackgroundPointerOver", "FP.Bg.Hover"),
            ("ComboBoxItemBackgroundPressed", "FP.Sel.Bg"),
            ("ComboBoxItemBackgroundSelected", "FP.Sel.Bg"),
            ("ComboBoxItemBackgroundSelectedPointerOver", "FP.Sel.Hover"),
            ("ComboBoxItemBackgroundSelectedPressed", "FP.Sel.Hover"),
            ("ComboBoxItemForeground", "FP.Text.Primary"),
            ("ComboBoxItemForegroundPointerOver", "FP.Text.Primary"),
            ("ComboBoxItemForegroundSelected", "FP.Text.Primary"),
            ("ComboBoxItemForegroundSelectedPointerOver", "FP.Text.Primary"),
            ("ComboBoxItemForegroundSelectedPressed", "FP.Text.Primary"),
            ("ComboBoxItemRevealBackgroundPointerOver", "FP.Bg.Hover"),
            ("ComboBoxItemRevealBackgroundPressed", "FP.Sel.Bg"),
            ("ComboBoxItemRevealBackgroundSelected", "FP.Sel.Bg"),
            ("ComboBoxItemRevealBackgroundSelectedPointerOver", "FP.Sel.Hover"),
            ("ComboBoxItemRevealBackgroundSelectedPressed", "FP.Sel.Hover"),
            ("ComboBoxItemRevealBorderBrushPointerOver", "FP.Border.Strong"),
            ("ComboBoxItemRevealBorderBrushPressed", "FP.Border.Strong"),
            ("ComboBoxItemRevealBorderBrushSelected", "FP.Border.Strong"),
            ("ComboBoxItemRevealBorderBrushSelectedPointerOver", "FP.Border.Strong"),
            ("ComboBoxItemRevealBorderBrushSelectedPressed", "FP.Border.Strong"),
            ("ListBoxItemBackgroundPointerOver", "FP.Bg.Hover"),
            ("ListBoxItemBackgroundPressed", "FP.Sel.Bg"),
            ("ListBoxItemBackgroundSelected", "FP.Sel.Bg"),
            ("ListBoxItemBackgroundSelectedPointerOver", "FP.Sel.Hover"),
            ("ListBoxItemBackgroundSelectedPressed", "FP.Sel.Hover"),
            ("ListBoxItemForeground", "FP.Text.Primary"),
            ("ListBoxItemForegroundPointerOver", "FP.Text.Primary"),
            ("ListBoxItemForegroundSelected", "FP.Text.Primary"),
            ("ListBoxItemForegroundSelectedPointerOver", "FP.Text.Primary"),
            ("ListBoxItemForegroundSelectedPressed", "FP.Text.Primary"),
            ("SystemControlHighlightAccentBrush", "FP.Accent"),
            ("SystemControlHighlightAltLowBrush", "FP.Sel.Bg"),
            ("SystemControlHighlightAltMediumBrush", "FP.Sel.Hover"),
            ("SystemControlHighlightAltHighBrush", "FP.Border.Strong"),
            ("SystemControlHighlightListAccentLowBrush", "FP.Sel.Bg"),
            ("SystemControlHighlightListAccentMediumBrush", "FP.Sel.Hover"),
            ("SystemControlHighlightListAccentHighBrush", "FP.Border.Strong"),
            ("SystemControlHighlightListLowBrush", "FP.Bg.Hover"),
            ("SystemControlHighlightListMediumBrush", "FP.Sel.Bg"),
            ("SystemControlHighlightListHighBrush", "FP.Sel.Hover"),
            ("DatePickerFlyoutPresenterBackground", "FP.Bg.Elevated"),
            ("DatePickerFlyoutPresenterBorderBrush", "FP.Border.Normal"),
            ("DatePickerFlyoutPresenterHighlightFill", "FP.Sel.Bg"),
            ("DatePickerFlyoutPresenterSpacerFill", "FP.Border.Normal"),
            ("DateTimePickerFlyoutButtonBackgroundPointerOver", "FP.Bg.Hover"),
            ("DateTimePickerFlyoutButtonBackgroundPressed", "FP.Sel.Bg"),
            ("DateTimePickerFlyoutButtonBorderBrush", "FP.Border.Normal"),
            ("DateTimePickerFlyoutButtonBorderBrushPointerOver", "FP.Border.Strong"),
            ("DateTimePickerFlyoutButtonBorderBrushPressed", "FP.Border.Strong"),
            ("DateTimePickerFlyoutButtonForegroundPointerOver", "FP.Text.Primary"),
            ("DateTimePickerFlyoutButtonForegroundPressed", "FP.Text.Primary"),
            ("CheckBoxCheckGlyphForegroundChecked", "FP.OnAccent"),
            ("CheckBoxCheckGlyphForegroundCheckedPointerOver", "FP.OnAccent"),
            ("CheckBoxCheckGlyphForegroundCheckedPressed", "FP.OnAccent"),
            ("CheckBoxCheckGlyphForegroundIndeterminate", "FP.OnAccent"),
            ("CheckBoxCheckGlyphForegroundIndeterminatePointerOver", "FP.OnAccent"),
            ("CheckBoxCheckGlyphForegroundIndeterminatePressed", "FP.OnAccent"),
            ("RadioButtonCheckGlyphFill", "FP.OnAccent"),
            ("RadioButtonCheckGlyphFillPointerOver", "FP.OnAccent"),
            ("RadioButtonCheckGlyphFillPressed", "FP.OnAccent")
        }

        ''' <summary>DAS UNTERMENUE IST EIN EIGENES POPUP und holt sein Aussehen nicht aus unseren
        ''' Regeln, sondern aus den Schluesseln des Standarderscheinungsbilds (siehe den Kommentar
        ''' dazu in FerrumPixTheme.axaml). Dort stehen feste Farben, und die passen nur zum dunklen
        ''' Standardthema: nach einem Wechsel auf Grau oder Hell stand das Untermenue weiter
        ''' dunkelblau da, waehrend das Menue darueber die neue Farbe hatte (Nutzerbefund).
        ''' Dasselbe gilt fuer die Aufklappliste einer Auswahl und fuer die Zeilen einer Liste.
        '''
        ''' Deshalb werden diese Schluessel nach jedem Themenwechsel aus den FerrumPix-Farben
        ''' nachgezogen. Im AXAML bleiben sie stehen: sie gelten, bevor ein Thema angewandt ist.</summary>
        Private Shared Sub MirrorAppearanceBrushes()
            Dim app = Application.Current
            If app Is Nothing Then Return

            ' Waehrend ApplyTheme stehen die neuen Quellpinsel erst in der Sammlung, nicht in
            ' app.Resources: von dort lesen, sonst kaemen die Farben des vorigen Designs.
            Dim pending = _pendingThemeResources
            For Each pair In MirroredBrushKeys
                Dim value As Object = Nothing
                If pending Is Nothing OrElse Not pending.TryGetValue(pair.Source, value) Then
                    If Not app.TryGetResource(pair.Source, app.ActualThemeVariant, value) Then value = Nothing
                End If
                If value Is Nothing Then Continue For
                If pending IsNot Nothing Then pending(pair.Target) = value Else app.Resources(pair.Target) = value
            Next
        End Sub

        Private Shared Sub SetBrush(key As String, hexColor As String)
            Dim app = Application.Current
            If app Is Nothing Then Return
            Dim brush As New SolidColorBrush(Color.Parse(hexColor))
            If _pendingThemeResources IsNot Nothing Then _pendingThemeResources(key) = brush Else app.Resources(key) = brush
        End Sub

        Private Shared Sub SetAccentBrushes(accentColor As String, isDark As Boolean)
            Dim baseColor As Color = Color.Parse(accentColor)
            SetBrush("FP.Accent", accentColor)
            SetBrush("FP.Accent.Light", ToHex(Mix(baseColor, Colors.White, If(isDark, 0.18, 0.12))))
            SetBrush("FP.Accent.Dark", ToHex(Mix(baseColor, Colors.Black, If(isDark, 0.24, 0.18))))
            SetBrush("FP.Accent.Dim", ToHex(Mix(baseColor, If(isDark, Color.Parse("#0B0E11"), Color.Parse("#E9EDF2")), If(isDark, 0.78, 0.82))))
            ' Der Einzelvergleich eines Reglers braucht eine Farbe, die sich von JEDEM Akzent abhebt:
            ' der Gegenton auf dem Farbkreis, bei gleicher Sättigung und Helligkeit.
            Dim hsl = baseColor.ToHsl()
            Dim compareColor = HslColor.ToRgb((hsl.H + 180.0) Mod 360.0, hsl.S, hsl.L)
            SetBrush("FP.Compare", ToHex(compareColor))
            SetBrush("FP.Compare.Dim", ToHex(Mix(compareColor, If(isDark, Color.Parse("#0B0E11"), Color.Parse("#E9EDF2")), If(isDark, 0.78, 0.82))))
            ' Schrift auf der Akzentflaeche: fest Weiss war auf einem gelben Akzent kaum zu lesen
            ' (Nutzerbefund aus dem Forum, markierte Ebene im Ebenenpanel).
            Dim onAccent = OnAccentColor(baseColor)
            ' ToHex laesst die Deckkraft fallen, die beiden gedaempften Stufen tragen sie deshalb selbst.
            SetBrush("FP.OnAccent", ToHex(onAccent))
            SetBrush("FP.OnAccent.Soft", "#CC" & ToHex(onAccent).Substring(1))
            SetBrush("FP.OnAccent.Dim", "#99" & ToHex(onAccent).Substring(1))
        End Sub

        ''' <summary>Weiss oder Dunkel fuer Schrift auf einer Flaeche in der Akzentfarbe, nach dem
        ''' Kontrastverhaeltnis der WCAG (relative Leuchtdichte im Linearlicht).
        '''
        ''' Weiss bleibt, solange es mindestens 2,2 : 1 erreicht. Das haelt den Orange-Akzent ab Werk
        ''' (2,5 : 1) bei Weiss, wie er gestaltet ist; Gelb (etwa 1,6 : 1), helles Gruen oder helles
        ''' Blau bekommen die dunkle Schrift, die dort ein Vielfaches an Kontrast hat. Ein strenger
        ''' Vergleich "was hebt sich mehr ab" haette schon das Orange umgestellt.</summary>
        Friend Shared Function OnAccentColor(accent As Color) As Color
            Dim toLinear = Function(channel As Byte) As Double
                               Dim c = channel / 255.0
                               Return If(c <= 0.04045, c / 12.92, Math.Pow((c + 0.055) / 1.055, 2.4))
                           End Function
            Dim luminance = 0.2126 * toLinear(accent.R) + 0.7152 * toLinear(accent.G) + 0.0722 * toLinear(accent.B)
            Dim contrastWhite = 1.05 / (luminance + 0.05)
            Return If(contrastWhite >= 2.2, Colors.White, Color.Parse("#0B0E11"))
        End Function

        ''' <summary>Der Akzent, wie er bei dieser Farbstärke wirkt: gewählte Farbe und Stärke
        ''' normalisiert, dann <see cref="WithAccentStrength"/>. ApplyTheme setzt FP.Accent genau
        ''' daraus, und die Farbproben der Auswahl (AccentStrengthPicker) rechnen mit derselben
        ''' Funktion; eine eigene Rechnung dort liefe irgendwann neben dem echten Akzent her.</summary>
        Friend Shared Function DerivedAccentColor(accentColor As String, accentStrength As Integer) As Color
            Dim baseColor = Color.Parse(AppSettingsService.NormalizeAccentColor(accentColor))
            Return WithAccentStrength(baseColor, AppSettingsService.NormalizeAccentStrength(accentStrength))
        End Function

        ''' <summary>Nimmt einer Farbe die Farbigkeit, ohne ihre HELLIGKEIT anzutasten. 100 lässt sie,
        ''' wie sie ist, 0 macht ein Grau daraus.
        '''
        ''' Gemischt wird gegen das Grau DERSELBEN Helligkeit und nicht gegen den Hintergrund: nur so
        ''' bleibt der Kontrast erhalten. Wer die Farbe zurücknimmt, will eine ruhigere Oberfläche -
        ''' nicht eine, auf der die Hervorhebung verschwindet.
        '''
        ''' Die Gewichte sind die der wahrgenommenen Helligkeit (Rec. 601). Ein einfacher Mittelwert
        ''' der drei Kanäle macht Blau zu hell und Grün zu dunkel, und ein blauer Akzent bei 0 sähe
        ''' dann heller aus als der orange daneben.</summary>
        Private Shared Function WithAccentStrength(color As Color, strength As Integer) As Color
            Dim amount = Math.Max(0, Math.Min(100, strength)) / 100.0
            If amount >= 1.0 Then Return color
            Dim luminance = CByte(Math.Round(Math.Max(0, Math.Min(255,
                0.299 * color.R + 0.587 * color.G + 0.114 * color.B))))
            Dim gray = Color.FromArgb(color.A, luminance, luminance, luminance)
            ' Von GRAU in Richtung Farbe: bei amount = 0 bleibt das Grau stehen.
            Return Mix(gray, color, amount)
        End Function

        Private Shared Function Mix(color As Color, target As Color, amount As Double) As Color
            amount = Math.Max(0, Math.Min(1, amount))
            Return Color.FromArgb(
                color.A,
                MixChannel(color.R, target.R, amount),
                MixChannel(color.G, target.G, amount),
                MixChannel(color.B, target.B, amount))
        End Function

        Private Shared Function MixChannel(value As Byte, target As Byte, amount As Double) As Byte
            Dim mixed = CDbl(value) + (CDbl(target) - CDbl(value)) * amount
            mixed = Math.Max(0, Math.Min(255, mixed))
            Return CByte(Math.Round(mixed))
        End Function

        Private Shared Function ToHex(color As Color) As String
            Return $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        End Function
        ' ── Modelle ─────────────────────────────────────────────────────────────
        '
        ' Eine Zeile je Baustein, nicht je Datei: fuer den Nutzer ist "Objektauswahl" die Einheit,
        ' nicht die Frage, ob das aus zwei Dateien besteht. Fehlt eine davon, fehlt der Baustein.

        ''' <summary>Ein Baustein aus einer oder mehreren Modelldateien.</summary>
        Public Class ModelGroup
            Inherits ViewModelBase

            Public Property Name As String = ""
            Public Property Description As String = ""
            Public Property Files As New List(Of AiModelService.ModelEntry)()

            Private _progress As Double = 0
            Private _running As Boolean = False
            Private _message As String = ""

            ''' <summary>Was zusammen geholt werden muesste, in MiB.</summary>
            Public ReadOnly Property SizeText As String
                Get
                    Dim bytesTotal = Files.Sum(Function(d) d.Bytes)
                    Return (bytesTotal / 1048576.0).ToString("F0", Globalization.CultureInfo.CurrentCulture) & " MiB"
                End Get
            End Property

            ''' <summary>Alle Dateien in einer benutzbaren Fassung vorhanden?</summary>
            Public ReadOnly Property IsComplete As Boolean
                Get
                    Return Files.All(Function(d) Not String.IsNullOrEmpty(AiModelService.BestFile(d.Key)))
                End Get
            End Property

            ''' <summary>Wie viele Dateien der Gruppe schon dasind.
            '''
            ''' Gebraucht, seit eine Gruppe mehrere WAHLMOEGLICHKEITEN buendeln kann statt der
            ''' Bausteine einer einzigen Funktion: beim Hochskalieren ist jedes der fuenf Modelle
            ''' fuer sich benutzbar, und wer drei davon geholt hat, hat drei davon. "Nicht
            ''' vorhanden" waere dort schlicht falsch.</summary>
            ''' <remarks>Ueber <c>Where</c> und nicht ueber <c>Count(Bedingung)</c>: bei einer Liste
            ''' ist <c>Count</c> eine EIGENSCHAFT, und die verdeckt die gleichnamige
            ''' LINQ-Erweiterung. Der Uebersetzer meldet dann, der Rueckgabetyp lasse sich nicht
            ''' indizieren - eine Meldung, die von der Ursache wegfuehrt.</remarks>
            Public ReadOnly Property PresentCount As Integer
                Get
                    Return Files.Where(Function(d) Not String.IsNullOrEmpty(AiModelService.BestFile(d.Key))).Count()
                End Get
            End Property

            ''' <summary>Läuft mindestens eine Datei in einer AELTEREN Fassung? Dann gibt es etwas
            ''' zu aktualisieren - und bis dahin arbeitet alles weiter.</summary>
            Public ReadOnly Property IsUpdatable As Boolean
                Get
                    If IsComplete Then Return Files.Any(Function(d) AiModelService.IsUpdatable(d.Key))
                    ' Eine Datei kam der Gruppe NEU hinzu, und der Nutzer hat die Funktion schon
                    ' (eine andere Datei der Gruppe oder eine, die die neue abloest): das ist fuer
                    ' ihn eine Aktualisierung, kein Teilstand (ModelEntry.NewInGroup).
                    Dim missing = Files.Where(Function(d) String.IsNullOrEmpty(AiModelService.BestFile(d.Key))).ToList()
                    If missing.Count = 0 OrElse Not missing.All(Function(d) d.NewInGroup) Then Return False
                    Return PresentCount > 0 OrElse missing.Any(Function(d) AiModelService.HasReplacedFile(d.Key))
                End Get
            End Property

            Public ReadOnly Property StatusText As String
                Get
                    If _running Then Return LocalizationService.T("Wird geladen…")
                    If Not String.IsNullOrEmpty(_message) Then Return _message
                    If IsUpdatable Then Return LocalizationService.T("Eine neuere Version liegt bereit")
                    If IsComplete Then Return LocalizationService.T("Vorhanden")
                    ' Ein Teilstand ist eine eigene Auskunft. Bei einer Gruppe aus lauter
                    ' Wahlmoeglichkeiten (Hochskalieren) ist er sogar der Normalfall.
                    Dim present = PresentCount
                    If present > 0 Then
                        Return String.Format(LocalizationService.T("{0} von {1} vorhanden"), present, Files.Count)
                    End If
                    Return LocalizationService.T("Nicht vorhanden")
                End Get
            End Property

            ''' <summary>Beschriftung des Knopfes: Herunterladen, Aktualisieren oder nichts. Eigener Schluessel,
            ''' weil "Aktualisieren" allein das Neuladen von Ordnern meint (englisch Refresh).</summary>
            Public ReadOnly Property ButtonText As String
                Get
                    If IsUpdatable Then Return LocalizationService.T("Modell aktualisieren")
                    Return LocalizationService.T("Herunterladen")
                End Get
            End Property

            Public ReadOnly Property ButtonVisible As Boolean
                Get
                    Return Not _running AndAlso (Not IsComplete OrElse IsUpdatable)
                End Get
            End Property

            ''' <summary>Abbrechen gibt es, solange die Gruppe laedt.</summary>
            Public ReadOnly Property CancelButtonVisible As Boolean
                Get
                    Return _running
                End Get
            End Property

            Public ReadOnly Property CancelButtonText As String
                Get
                    Return LocalizationService.T("Abbrechen")
                End Get
            End Property

            Public ReadOnly Property RemoveButtonVisible As Boolean
                Get
                    Return Not _running AndAlso Files.Any(Function(d) AiModelService.CanRemoveUserModel(d.Key))
                End Get
            End Property

            Public ReadOnly Property RemoveButtonText As String
                Get
                    Return LocalizationService.T("Entfernen")
                End Get
            End Property

            Public Property Progress As Double
                Get
                    Return _progress
                End Get
                Set(value As Double)
                    Me.RaiseAndSetIfChanged(_progress, value)
                End Set
            End Property

            Public Property Running As Boolean
                Get
                    Return _running
                End Get
                Set(value As Boolean)
                    Me.RaiseAndSetIfChanged(_running, value)
                    RaiseStateChanged()
                End Set
            End Property

            Public Property Message As String
                Get
                    Return _message
                End Get
                Set(value As String)
                    Me.RaiseAndSetIfChanged(_message, value)
                    Me.RaisePropertyChanged(NameOf(StatusText))
                End Set
            End Property

            Public Sub RaiseStateChanged()
                For Each n In {NameOf(IsComplete), NameOf(IsUpdatable), NameOf(StatusText),
                               NameOf(ButtonText), NameOf(ButtonVisible), NameOf(RemoveButtonVisible),
                               NameOf(CancelButtonVisible), NameOf(CancelButtonText),
                               NameOf(RemoveButtonText)}
                    Me.RaisePropertyChanged(n)
                Next
            End Sub
        End Class

        Public ReadOnly Property ModelGroups As ObservableCollection(Of ModelGroup) =
            New ObservableCollection(Of ModelGroup)()

        ''' <summary>Die Gruppen, die dieses Geraet benutzen kann: ohne die Laufzeit fuer gelernte Modelle nur
        ''' die Ortstabelle, ein Modell waere vergeblich geladen (ModelEntry.NeedsRuntime).</summary>
        Public ReadOnly Property ShownModelGroups As IEnumerable(Of ModelGroup)
            Get
                If ModelRuntimeAvailable Then Return ModelGroups
                Return ModelGroups.Where(Function(g) Not g.Files.Any(Function(f) f.NeedsRuntime)).ToList()
            End Get
        End Property

        Public ReadOnly Property ModelFolder As String
            Get
                Return AiModelService.ModelFolder
            End Get
        End Property

        ''' <summary>Steht die Laufzeit ueberhaupt zur Verfuegung? Ohne sie waeren die Knoepfe
        ''' sinnlos - die Dateien liessen sich holen und nichts koennte sie ausfuehren.</summary>
        Public ReadOnly Property ModelRuntimeAvailable As Boolean
            Get
                Return AiModelService.RuntimeAvailable
            End Get
        End Property

        ''' <summary>Entfernt selbst geladene Dateien einer Modellgruppe nach Rueckfrage.
        ''' System- und Paketdateien sind von diesem Weg ausgeschlossen.</summary>
        Public Async Function RemoveModelGroupAsync(group As ModelGroup) As Task
            If group Is Nothing OrElse group.Running OrElse Not group.RemoveButtonVisible OrElse _mainVm Is Nothing Then Return
            Dim confirmed = Await _mainVm.ShowConfirmAsync(LocalizationService.T("Entfernen"), group.Name,
                                                            LocalizationService.T("Entfernen"), LocalizationService.T("Abbrechen"))
            If Not confirmed Then Return

            group.Running = True
            Try
                If Not AiModelService.RemoveUserModels(group.Files.Select(Function(file) file.Key)) Then
                    group.Message = LocalizationService.T("Entfernen fehlgeschlagen")
                Else
                    group.Message = ""
                End If
            Finally
                group.Running = False
                group.RaiseStateChanged()
            End Try
        End Function

        Private Sub BuildModelGroups()
            ModelGroups.Clear()
            For Each name In AiModelService.KnownEntries.Select(Function(e) e.Group).Distinct()
                Dim files = AiModelService.KnownEntries.Where(Function(e) e.Group = name).ToList()
                Dim description As String
                ' JEDE Gruppe braucht hier einen eigenen Zweig. Ein "Case Else", das alles Unbekannte
                ' zur Objektauswahl erklaert, hat genau das getan, als die Gruppen "Personen" und
                ' "Orte" dazukamen: sie standen im Dialog unter fremdem Namen mit fremder
                ' Beschreibung. Deshalb faellt der Rest jetzt auf den ROHNAMEN zurueck - lieber
                ' unuebersetzt und richtig als uebersetzt und falsch.
                Select Case name
                    Case "Tiefe"
                        description = LocalizationService.T("Maske nach Entfernung und Tiefen-Unschärfe")
                    Case "Motiv"
                        description = LocalizationService.T("Das Hauptmotiv oder den Hintergrund mit einem Klick als Maske auswählen, fein genug für Haare und Zweige")
                    Case "Objekt entfernen"
                        description = LocalizationService.T("Markiertes verschwinden lassen, der Hintergrund wird fortgesetzt")
                    Case "Personen"
                        ' Der Lizenzhinweis gehoert HIERHER und nicht nur in den Technologie-Abschnitt:
                        ' hier steht der Knopf, der die Datei holt. Danach ist sie da.
                        description = LocalizationService.T("Gesichter finden und dieselbe Person zusammenfassen. Das Modell zum Vergleichen kommt aus dem ONNX Model Zoo auf Hugging Face und ist nur für nicht-kommerzielle Forschung freigegeben.")
                    Case "Geschlossene Augen"
                        description = LocalizationService.T("Zeigt beim Durchsehen einer Serie, auf welchen Aufnahmen jemand die Augen zu hat, und stellt die schärfste mit offenen Augen nach vorn")
                    Case "Orte"
                        description = LocalizationService.T("Ortsnamen zu den Koordinaten im Bild, ohne Abfrage im Netz")
                    Case "Entrauschen"
                        description = LocalizationService.T("Entrauscht RAW-Dateien mit FerrumDenoise, schnell und für Bayer- wie X-Trans-Sensoren, Sonderformate mit TreeNet und fertige Bilder mit einem eigenen Modell.")
                    Case "Hochskalieren"
                        description = LocalizationService.T("Ein Foto zwei- oder vierfach vergrößern, mit neu gesetzten Kanten statt gemittelter Bildpunkte. Fünf Modelle für Fotos und Zeichnungen.")
                    Case "Automatische Stichwörter"
                        description = LocalizationService.T("Erkennt lokale Bildinhalte und speichert sie getrennt von eigenen Stichwörtern. Der Download ist groß, weil das Modell vollständig auf diesem Gerät läuft.")
                    Case Else
                        description = LocalizationService.T("Objekt im Bild anklicken, Maske entsteht von selbst")
                End Select
                Dim anzeigeName As String
                Select Case name
                    Case "Tiefe" : anzeigeName = LocalizationService.T("Tiefe")
                    Case "Motiv" : anzeigeName = LocalizationService.T("Motiv auswählen")
                    Case "Objekt entfernen" : anzeigeName = LocalizationService.T("Objekt entfernen")
                    Case "Personen" : anzeigeName = LocalizationService.T("Personen")
                    Case "Geschlossene Augen" : anzeigeName = LocalizationService.T("Geschlossene Augen")
                    Case "Orte" : anzeigeName = LocalizationService.T("Orte")
                    Case "Entrauschen" : anzeigeName = LocalizationService.T("Entrauschen")
                    Case "Hochskalieren" : anzeigeName = LocalizationService.T("Hochskalieren")
                    Case "Automatische Stichwörter" : anzeigeName = LocalizationService.T("Automatische Stichwörter")
                    Case "Objektauswahl" : anzeigeName = LocalizationService.T("Objektauswahl")
                    Case Else : anzeigeName = name
                End Select
                Dim built = New ModelGroup With {
                    .Name = anzeigeName,
                    .Description = description,
                    .Files = files}
                ' Laeuft fuer die Gruppe gerade ein Download (Sprachwechsel mittendrin), zeigt auch die
                ' neu gebaute ihn an; FetchModelGroupAsync findet sie ueber die Dateien wieder.
                If files.Any(Function(f) ModelDownloadService.IsRunning(f)) Then built.Running = True
                ModelGroups.Add(built)
            Next
        End Sub

        ''' <summary>Die Abbruchmarken der laufenden Downloads aus den Einstellungen, je Gruppe ueber
        ''' ihre Dateien. Ueber die Dateien und nicht das Gruppenobjekt: ein Sprachwechsel baut die
        ''' Gruppen neu auf, der Abbrechen-Knopf haengt dann an einem anderen Objekt.</summary>
        Private ReadOnly _groupDownloads As New Dictionary(Of String, System.Threading.CancellationTokenSource)()

        Private Shared Function GroupDownloadKey(group As ModelGroup) As String
            Return String.Join("|", group.Files.Select(Function(f) f.Key))
        End Function

        Private Sub CancelModelGroupDownload(group As ModelGroup)
            If group Is Nothing Then Return
            Dim cts As System.Threading.CancellationTokenSource = Nothing
            If _groupDownloads.TryGetValue(GroupDownloadKey(group), cts) Then cts.Cancel()
        End Sub

        ''' <summary>Alle Downloads aus den Einstellungen abbrechen und warten, bis sie wirklich
        ''' stehen. Gerufen, wenn jemand die Einstellungen verlassen will und dafuer abbricht.</summary>
        Public Async Function CancelModelGroupDownloadsAsync() As Task
            For Each cts In _groupDownloads.Values.ToList()
                cts.Cancel()
            Next
            ' Der Abbruch greift beim naechsten Lesen aus dem Netz; laenger als ein paar Sekunden
            ' haengt das nur, wenn die Verbindung selbst haengt, und dann soll man nicht ewig warten.
            Dim deadline = DateTime.UtcNow.AddSeconds(10)
            While ModelDownloadService.AnyRunning AndAlso DateTime.UtcNow < deadline
                Await Task.Delay(50)
            End While
        End Function

        ''' <summary>Holt alle Dateien einer Gruppe, auf den Knopf in den Einstellungen hin. Der
        ''' einzige andere Weg ist <see cref="RequestModelsAsync"/>, ebenfalls nur nach Rueckfrage.</summary>
        Public Async Function FetchModelGroupAsync(group As ModelGroup) As Task
            If group Is Nothing OrElse group.Running Then Return

            ' EINE RUECKFRAGE VOR DEM HOLEN, wenn in der Gruppe ein Modell mit fremder Bedingung
            ' steckt. Ein Hinweis im Einstellungsdialog steht neben dem Knopf und wird ueberlesen;
            ' die Bedingung trifft aber den, der gerade klickt. Gefragt wird VOR dem Zug ins Netz,
            ' nicht danach - hinterher liegt die Datei schon da.
            '
            ' Der Text NENNT ArcFace, weil es das einzige solche Modell ist und eine Bedingung ohne
            ' Namen nichts wert waere. Kommt ein zweites dazu, braucht es hier seinen eigenen Text.
            Dim needsConsent = group.Files.Any(Function(d) d.NonCommercialOnly)
            If needsConsent Then
                ' OHNE GEGENUEBER WIRD NICHT GEHOLT. Sonst haette die Rueckfrage eine Luecke: ein
                ' Weg, auf dem die Einstellungen ohne Fenster dastehen, holte die Datei
                ' stillschweigend - und die Zustimmung waere eine Verzierung.
                If _mainVm Is Nothing Then
                    group.Message = LocalizationService.T("Zum Herunterladen muss die Bedingung bestätigt werden.")
                    Return
                End If
                Dim goAhead = Await _mainVm.ShowConfirmAsync(
                    LocalizationService.T("Nur für nicht-kommerzielle Forschung"),
                    LocalizationService.T("ArcFace ResNet100 wird aus dem ONNX Model Zoo auf Hugging Face heruntergeladen. Die vortrainierten Gewichte stammen laut InsightFace aus Daten, die nur für nicht-kommerzielle Forschung freigegeben sind. Bei kommerzieller Nutzung von FerrumPix darf das Modell nicht heruntergeladen oder verwendet werden; die übrigen Funktionen bleiben verfügbar."),
                    "Herunterladen", "Abbrechen")
                If Not goAhead Then Return
            End If

            group.Message = ""
            group.Running = True
            group.Progress = 0
            Dim downloadKey = GroupDownloadKey(group)
            Dim cancellation = New System.Threading.CancellationTokenSource()
            _groupDownloads(downloadKey) = cancellation
            ' Die Gruppe wird bei JEDER Meldung neu gesucht: ein Sprachwechsel baut die Gruppen neu
            ' auf (RefreshLocalization), und die sichtbare ist dann ein anderes Objekt als diese.
            Dim live = Function() As ModelGroup
                           Return If(ModelGroups.FirstOrDefault(Function(g) g.Files.SequenceEqual(group.Files)), group)
                       End Function
            Try
                Dim total = group.Files.Sum(Function(d) d.Bytes)
                Dim fertig As Long = 0
                For Each file In group.Files
                    Dim thisFile = file
                    Dim bisher = fertig
                    Dim notifier = New Progress(Of Double)(
                        Sub(share)
                            If total > 0 Then
                                live().Progress = Math.Min(1.0, (bisher + share * thisFile.Bytes) / total)
                            End If
                        End Sub)
                    Dim result = Await ModelDownloadService.FetchAsync(thisFile, notifier, cancellation.Token)
                    Select Case result
                        Case ModelDownloadService.Result.Done, ModelDownloadService.Result.AlreadyPresent
                            fertig += thisFile.Bytes
                        Case ModelDownloadService.Result.ChecksumMismatch
                            live().Message = LocalizationService.T("Die geladene Datei stimmt nicht mit der erwarteten überein und wurde verworfen")
                            Return
                        Case ModelDownloadService.Result.AlreadyRunning
                            live().Message = LocalizationService.T("Diese Datei wird gerade schon heruntergeladen")
                            Return
                        Case ModelDownloadService.Result.Cancelled
                            live().Message = LocalizationService.T("Abgebrochen")
                            Return
                        Case Else
                            live().Message = LocalizationService.T("Das Herunterladen ist fehlgeschlagen")
                            Return
                    End Select
                Next
                live().Progress = 1
            Finally
                _groupDownloads.Remove(downloadKey)
                cancellation.Dispose()
                group.Running = False
                group.RaiseStateChanged()
                Dim current = live()
                current.Running = False
                current.RaiseStateChanged()
            End Try
        End Function

        Private _modelRequestRunning As Boolean

        ''' <summary>Die Laufzeit fuer gelernte Modelle laden, falls noch nicht geschehen, und
        ''' melden, wenn sie nicht geht. Der Weg fuer alles, was eine KI-Funktion startet oder
        ''' einschaltet. False heisst: abbrechen, die Meldung ist schon gezeigt.
        '''
        ''' Ist sie wegen eines frueheren Absturzes gesperrt (NativeStartGuard), sagt die Meldung
        ''' genau das; sonst die allgemeine, dass sie auf diesem Geraet nicht bereitsteht.</summary>
        ''' <param name="featureName">Die Funktion, schon uebersetzt, als Titel der Meldung.</param>
        Friend Async Function EnsureModelRuntimeAsync(featureName As String) As Task(Of Boolean)
            Dim ready = AiModelService.RuntimeReady
            If Not ready Then ready = Await Task.Run(Function() AiModelService.EnsureRuntime())
            Me.RaisePropertyChanged(NameOf(ModelRuntimeAvailable))
            Me.RaisePropertyChanged(NameOf(ShownModelGroups))
            Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
            If ready Then Return True
            If _mainVm IsNot Nothing Then
                Dim text = If(NativeStartGuard.IsBlocked(NativeStartGuard.ModelRuntime),
                              LocalizationService.T("Die Laufzeit für gelernte Modelle ist beim letzten Start abgestürzt. Sie bleibt aus, bis eine neue Programmfassung installiert ist; alles andere arbeitet wie gewohnt."),
                              LocalizationService.T("Die Laufzeit für die Modelle steht auf diesem Gerät nicht bereit. Die Funktion lässt sich deshalb nicht verwenden."))
                Await _mainVm.ShowMessageAsync(featureName, text)
            End If
            Return False
        End Function

        ''' <summary>Der zweite Weg zum Herunterladen: aus der Funktion heraus, die das Modell
        ''' braucht. Fehlt eine der Dateien, wird GEFRAGT, und nur auf ein Ja hin geholt. Es gilt
        ''' dieselbe Zusage wie beim Knopf in den Einstellungen: nichts kommt von selbst aus dem Netz.
        '''
        ''' Geholt wird nur, was die Funktion braucht, nicht die ganze Gruppe. Beim Hochskalieren
        ''' waeren das sonst fuenf Modelle fuer eines, beim Entrauschen zwei Wege fuer einen.
        '''
        ''' DER DOWNLOAD IST MODAL, und darauf baut alles danach. Frage, Grafikkarte, Fortschritt
        ''' und Ergebnis stehen in EINEM Dialog, der bis zum Ergebnis offen bleibt
        ''' (MainWindowViewModel.ShowModelDownloadDialogAsync): er faengt die Maus, der Tastenhandler
        ''' laesst nur ESC und RETURN zu ihm durch, und kein anderer Dialog verdraengt ihn. Waehrend
        ''' des Downloads aendert sich also nichts, und der Aufrufer darf danach einfach weitermachen. Ein frueherer Entwurf liess die Anwendung bedienbar; jede
        ''' Durchsicht fand dann einen neuen Zustand, der sich unterwegs verschieben konnte (Bild,
        ''' Auswahl, Dialogfelder, ein zweiter Stapel, die Gruppen nach einem Sprachwechsel).
        '''
        ''' Der Knopf in den Einstellungen bleibt dagegen nicht modal (FetchModelGroupAsync); dafuer
        ''' lassen sich die Einstellungen nicht verlassen, solange er laedt
        ''' (MainWindowViewModel.CurrentMode).</summary>
        ''' <param name="featureName">Die Funktion, schon uebersetzt.</param>
        ''' <param name="keys">Die Schluessel der benoetigten Dateien (AiModelService.KnownEntries).</param>
        ''' <returns>True, wenn danach alle Dateien vorliegen.</returns>
        Public Async Function RequestModelsAsync(featureName As String, keys As IEnumerable(Of String)) As Task(Of Boolean)
            ' ERST DIE LAUFZEIT. Hier will jemand eine KI-Funktion, also wird sie hier geladen,
            ' falls noch nicht geschehen; beim Start laedt sie nicht (AiModelService.RuntimeAvailable).
            ' Geht es nicht, kommt eine Meldung und die Funktion startet nicht, auch kein Download.
            ' Die Ortstabelle braucht sie nicht (ModelEntry.NeedsRuntime).
            Dim wanted = keys.Distinct().ToList()
            Dim needsRuntime = wanted.Any(Function(k)
                                              Dim entry = AiModelService.EntryFor(k)
                                              Return entry Is Nothing OrElse entry.NeedsRuntime
                                          End Function)
            If needsRuntime AndAlso Not Await EnsureModelRuntimeAsync(featureName) Then Return False
            Dim missing = wanted.
                Where(Function(k) String.IsNullOrEmpty(AiModelService.BestFile(k))).
                Select(Function(k) AiModelService.EntryFor(k)).ToList()
            If missing.Count = 0 Then Return True
            If _mainVm Is Nothing Then Return False
            ' Kann nicht vorkommen, solange Frage und Download modal sind; die Sperre bleibt als Netz.
            If _modelRequestRunning Then Return False
            ' Laeuft dieselbe Datei schon ueber den Knopf in den Einstellungen, gar nicht erst fragen.
            If missing.Any(Function(e) e IsNot Nothing AndAlso ModelDownloadService.IsRunning(e)) Then
                Await _mainVm.ShowMessageAsync(featureName, LocalizationService.T("Diese Datei wird gerade schon heruntergeladen"))
                Return False
            End If
            ' Eine unbekannte Datei laesst sich nicht holen.
            If missing.Any(Function(e) e Is Nothing) Then
                Await _mainVm.ShowMessageAsync(featureName,
                    LocalizationService.T("Die Laufzeit für die Modelle steht auf diesem Gerät nicht bereit. Die Funktion lässt sich deshalb nicht verwenden."))
                Return False
            End If

            _modelRequestRunning = True
            Try
                Dim bytesTotal = missing.Sum(Function(e) e.Bytes)
                Dim sizeText = (bytesTotal / 1048576.0).ToString("F0", Globalization.CultureInfo.CurrentCulture) & " MiB"
                Dim message = String.Format(
                    LocalizationService.T("{0} braucht eine Modelldatei, die noch nicht heruntergeladen ist ({1}). Soll sie jetzt heruntergeladen werden?"),
                    featureName, sizeText)
                ' Die Bedingung des Gesichtsvergleichs gehoert in DIESELBE Frage, aus demselben Grund
                ' wie bei FetchModelGroupAsync: gefragt wird vor dem Zug ins Netz.
                If missing.Any(Function(e) e.NonCommercialOnly) Then
                    message &= Environment.NewLine & Environment.NewLine &
                        LocalizationService.T("ArcFace ResNet100 wird aus dem ONNX Model Zoo auf Hugging Face heruntergeladen. Die vortrainierten Gewichte stammen laut InsightFace aus Daten, die nur für nicht-kommerzielle Forschung freigegeben sind. Bei kommerzieller Nutzung von FerrumPix darf das Modell nicht heruntergeladen oder verwendet werden; die übrigen Funktionen bleiben verfügbar.")
                End If
                ' Frage, Grafikkarte, Fortschritt und Ergebnis stehen in EINEM Dialog, der bis zum
                ' Ende offen bleibt (MainWindowViewModel.ShowModelDownloadDialogAsync). Er ist modal:
                ' waehrenddessen aendert sich nichts, und der Aufrufer darf danach weitermachen.
                If Not Await _mainVm.ShowModelDownloadDialogAsync(featureName, message, missing) Then Return False
                Return missing.All(Function(e) Not String.IsNullOrEmpty(AiModelService.BestFile(e.Key)))
            Finally
                _modelRequestRunning = False
            End Try
        End Function

        ''' <summary>Holt die Dateien fuer den Dialog "Modell herunterladen". Liefert Nothing bei
        ''' Erfolg, sonst den Grund, schon uebersetzt.</summary>
        ''' <param name="progress">Bekommt den Gesamtanteil von 0 bis 1.</param>
        Public Async Function DownloadModelEntriesAsync(entries As IList(Of AiModelService.ModelEntry),
                                                        progress As Action(Of Double),
                                                        cancel As System.Threading.CancellationToken) As Task(Of String)
            Dim bytesTotal = entries.Sum(Function(e) e.Bytes)
            Dim failure As String = Nothing
            Try
                Dim done As Long = 0
                For Each entry In entries
                    Dim thisEntry = entry
                    Dim before = done
                    Dim notifier = New Progress(Of Double)(
                        Sub(share)
                            If bytesTotal > 0 Then progress?.Invoke(Math.Min(1.0, (before + share * thisEntry.Bytes) / bytesTotal))
                        End Sub)
                    Dim result = Await ModelDownloadService.FetchAsync(thisEntry, notifier, cancel)
                    Select Case result
                        Case ModelDownloadService.Result.Done, ModelDownloadService.Result.AlreadyPresent
                            done += thisEntry.Bytes
                        Case ModelDownloadService.Result.ChecksumMismatch
                            failure = LocalizationService.T("Die geladene Datei stimmt nicht mit der erwarteten überein und wurde verworfen")
                        Case ModelDownloadService.Result.Cancelled
                            failure = LocalizationService.T("Abgebrochen")
                        Case ModelDownloadService.Result.AlreadyRunning
                            failure = LocalizationService.T("Diese Datei wird gerade schon heruntergeladen")
                        Case Else
                            failure = LocalizationService.T("Das Herunterladen ist fehlgeschlagen")
                    End Select
                    If failure IsNot Nothing Then Exit For
                Next
            Finally
                ' Den Bestand in den Einstellungen nachziehen. Gesucht wird erst JETZT: nach einem
                ' Sprachwechsel waeren es andere Gruppenobjekte als vorher.
                For Each g In ModelGroups
                    g.RaiseStateChanged()
                Next
            End Try
            Return failure
        End Function

        ''' <summary>Die Grafikbeschleunigung einschalten, nachdem der Dialog "Modell herunterladen"
        ''' sie geprueft hat. Ueber die Eigenschaft, damit Schalter und Statustext folgen; die Probe
        ''' ist dann schon gelaufen, und der Schalter stoesst keine zweite an.</summary>
        Public Sub EnableGpuAccelerationAfterProbe()
            GpuAccelerationEnabled = True
            Me.RaisePropertyChanged(NameOf(GpuAccelerationStatusText))
        End Sub

    End Class

    ''' <summary>Ein Eintrag in der Sprachauswahl.</summary>
    Public Class LanguageOption
        Inherits ReactiveObject

        Private _name As String = ""

        Public Property Key As String = ""

        ''' <summary>Meldet seine Aenderung: der Systemeintrag traegt seinen Namen aus der
        ''' Uebersetzung und wird nach einem Sprachwechsel am selben Eintrag umbenannt.</summary>
        Public Property Name As String
            Get
                Return _name
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_name, If(value, ""))
            End Set
        End Property

        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Eintrag in der Auswahl der Datumsformate.</summary>
    Public Class DateFormatOption
        Inherits ReactiveObject

        Private _name As String = ""

        Public Property Key As String = ""

        ''' <summary>Meldet seine Aenderung: das Beispiel im Namen haengt an Sprache und Format und
        ''' wird am selben Eintrag nachgezogen.</summary>
        Public Property Name As String
            Get
                Return _name
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_name, If(value, ""))
            End Set
        End Property

        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Eintrag in der Auswahl, was die Anzeige neben der Pipette nennt. Key ist der
    ''' gespeicherte Wert, Name der uebersetzte Anzeigetext.</summary>
    Public Class PickerReadoutOption
        Inherits ReactiveObject

        Private _name As String = ""

        Public Property Key As String = ""

        ''' <summary>Meldet seine Aenderung: nach einem Sprachwechsel wird der Name am selben
        ''' Eintrag nachgezogen.</summary>
        Public Property Name As String
            Get
                Return _name
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_name, If(value, ""))
            End Set
        End Property

        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Eintrag in der Auswahl der X-Trans-Durchgaenge. Key ist die gespeicherte Zahl,
    ''' Name der uebersetzte Anzeigetext.</summary>
    Public Class RawXTransPassesOption
        Inherits ReactiveObject

        Private _name As String = ""

        Public Property Key As Integer = AppSettingsService.RawXTransPassesDefault

        ''' <summary>Meldet seine Aenderung: nach einem Sprachwechsel wird der Name am selben
        ''' Eintrag nachgezogen.</summary>
        Public Property Name As String
            Get
                Return _name
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_name, If(value, ""))
            End Set
        End Property

        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Eintrag in der Auswahl einer Angabe unter der Kachel.</summary>
    Public Class TileCaptionOption
        Public Property Field As TileCaptionField
        Public Property Name As String = ""
        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Eine Zeile der Angaben unter der Kachel: die Auswahl am linken und am rechten Rand.</summary>
    Public Class TileCaptionRow
        Public Property Left As TileCaptionSlot
        Public Property Right As TileCaptionSlot
    End Class

    ''' <summary>Eine Angabe unter der Kachel, als Auswahlliste im Dialog. Die
    ''' Auswahl meldet sich ueber den Rueckruf beim Dialog, der beide Seiten zusammensetzt und
    ''' speichert.</summary>
    Public Class TileCaptionSlot
        Inherits ReactiveObject

        Private ReadOnly _changed As Action
        Private _selected As TileCaptionOption

        Public Sub New(options As IReadOnlyList(Of TileCaptionOption), field As TileCaptionField, changed As Action)
            Me.Options = options
            _changed = changed
            _selected = options.FirstOrDefault(Function(o) o.Field = field)
            If _selected Is Nothing Then _selected = options.First()
        End Sub

        Public ReadOnly Property Options As IReadOnlyList(Of TileCaptionOption)

        Public ReadOnly Property Field As TileCaptionField
            Get
                Return _selected.Field
            End Get
        End Property

        ''' Nothing kommt, wenn die Liste beim Neuaufbau ihre Eintraege verliert; das ist keine
        ''' Wahl und wird uebergangen.
        Public Property SelectedOption As TileCaptionOption
            Get
                Return _selected
            End Get
            Set(value As TileCaptionOption)
                If value Is Nothing OrElse value Is _selected Then Return
                Me.RaiseAndSetIfChanged(_selected, value)
                _changed?.Invoke()
            End Set
        End Property
    End Class

    ''' <summary>Ein Eintrag in der Auswahl der Grafikkarten. Der leere Schlüssel ist die
    ''' Vorauswahl: dann sucht die Anwendung selbst eine aus.</summary>
    Public Class GpuDeviceOption
        Public Property Key As String = ""
        Public Property Name As String = ""
        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Bildschirm mit seinem Skalierungsfaktor - eine Zeile in den Einstellungen.
    '''
    ''' Eigene Klasse mit eigener Benachrichtigung, weil die Zeilen aus einer Liste kommen: ein
    ''' Regler je Bildschirm, und jeder muss seinen Wert selbst melden. Gespeichert wird ueber den
    ''' Rueckruf, damit das ViewModel entscheidet, WIE gespeichert wird, und die Zeile nur weiss,
    ''' DASS sich etwas geaendert hat.</summary>
    Public Class ScreenScaleItem
        Implements INotifyPropertyChanged

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged

        Private ReadOnly _onChanged As Action(Of ScreenScaleItem)
        Private _scalePercent As Double = 100

        Public Sub New(screenName As String, scalePercent As Double, connected As Boolean, onChanged As Action(Of ScreenScaleItem))
            Me.ScreenName = screenName
            _scalePercent = scalePercent
            Me.IsConnected = connected
            _onChanged = onChanged
        End Sub

        Public ReadOnly Property ScreenName As String

        ''' <summary>Ob dieser Bildschirm gerade angeschlossen ist. Ein gespeicherter Faktor fuer
        ''' einen abgezogenen Bildschirm bleibt sichtbar statt zu verschwinden - sonst waere er
        ''' beim naechsten Anstecken weg, ohne dass jemand ihn geloescht haette.</summary>
        Public ReadOnly Property IsConnected As Boolean

        Public Property ScalePercent As Double
            Get
                Return _scalePercent
            End Get
            Set(value As Double)
                Dim rounded = Math.Round(Math.Max(100, Math.Min(250, value)))
                If Math.Abs(_scalePercent - rounded) < 0.001 Then Return
                _scalePercent = rounded
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(ScalePercent)))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(ScaleText)))
                _onChanged?.Invoke(Me)
            End Set
        End Property

        Public ReadOnly Property ScaleText As String
            Get
                Return $"{CInt(Math.Round(_scalePercent))}%"
            End Get
        End Property

        Public ReadOnly Property Scale As Double
            Get
                Return _scalePercent / 100.0
            End Get
        End Property
    End Class

    ''' <summary>Ein Demosaic-Verfahren in der Auswahlliste. Der Schluessel wird gespeichert, der
    ''' Name steht im Feld - er traegt die Abkuerzung, weil genau die in der Fachwelt gebraucht
    ''' wird; die Erklaerung steht in der Zeile darunter.</summary>
    Public Class RawDemosaicOption
        Public Property Key As String = ""
        Public Property Name As String = ""
        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Ein Eintrag in den beiden Auswahllisten rund um den Zeichenweg (Verfahren fuer den
    ''' Farbraum, Zeichenweg selbst). Der Schluessel liegt in der settings.json, der Name steht in
    ''' der Liste.</summary>
    Public Class GraphicsPathOption
        Public Property Key As String = ""
        Public Property Name As String = ""
        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ''' <summary>Eine Zeile der Werkzeuggruppen-Reihenfolge auf der Einstellungsseite: der stabile
    ''' Name (Key) geht an die Verschiebe-Befehle, die Beschriftung ist bereits übersetzt.</summary>
    Public Class EditorToolGroupItem
        Public Property Key As String = ""
        Public Property Label As String = ""

    End Class

    ''' <summary>Ein Block der Kompakt-Reihenfolge: Beschriftung, Pfeile und das Auge. Das Auge
    ''' schaltet dieselbe Sichtbarkeit wie "Sichtbare Anpassungsgruppen" (HiddenAdjustmentGroups),
    ''' fuer alle Gruppen des Blocks zusammen.</summary>
    Public Class CompactGroupItem
        Inherits ReactiveObject

        Public Property Key As String = ""
        Public Property Label As String = ""

        Private _isShown As Boolean = True
        Public Property IsShown As Boolean
            Get
                Return _isShown
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isShown, value)
            End Set
        End Property
    End Class

    ''' <summary>Eine Anpassungsgruppe im Einstellungsdialog: Beschriftung und Haken.</summary>
    Public Class AdjustmentGroupItem
        Inherits ReactiveObject

        Public Event VisibilityChanged As EventHandler

        Public Property Key As String = ""
        Public Property Label As String = ""

        Private _istSichtbar As Boolean = True
        Public Property IsVisibleEntry As Boolean
            Get
                Return _istSichtbar
            End Get
            Set(value As Boolean)
                If _istSichtbar = value Then Return
                Me.RaiseAndSetIfChanged(_istSichtbar, value)
                RaiseEvent VisibilityChanged(Me, EventArgs.Empty)
            End Set
        End Property

        ''' <summary>Setzen OHNE das Ereignis - fuer den Aufbau der Liste. Sonst schriebe schon das
        ''' Fuellen die Einstellung zurueck, und zwar Eintrag fuer Eintrag.</summary>
        Public Sub SetVisible(value As Boolean)
            _istSichtbar = value
            Me.RaisePropertyChanged(NameOf(IsVisibleEntry))
        End Sub
    End Class

    ''' <summary>Ein Haken fuer eine Zeile des Reiters "Allgemein" der Info-Leiste. Schreibt
    ''' unmittelbar durch: die Einstellungen kennen kein "Uebernehmen", und die Leiste steht
    ''' waehrenddessen sichtbar daneben.</summary>
    Public Class InfoPanelRowItem
        Inherits ReactiveObject

        Public Property Row As InfoPanelRow
        Public Property Label As String = ""

        ''' <summary>Wohin der Haken schreibt. Ab Werk die Zeilen der Info-Leiste; die Angaben der
        ''' Fensterleiste (<see cref="WindowTitleFacts"/>) setzen hier ihren eigenen Weg ein.</summary>
        Public Property Store As Action(Of InfoPanelRow, Boolean) = AddressOf InfoPanelRowSettings.SetVisible

        Private _istSichtbar As Boolean = True
        Public Property IsVisibleEntry As Boolean
            Get
                Return _istSichtbar
            End Get
            Set(value As Boolean)
                If _istSichtbar = value Then Return
                Me.RaiseAndSetIfChanged(_istSichtbar, value)
                Store.Invoke(Row, value)
            End Set
        End Property

        ''' <summary>Setzen OHNE Rueckschreiben - fuer den Aufbau der Liste (siehe
        ''' <see cref="AdjustmentGroupItem.SetVisible"/>, dieselbe Falle).</summary>
        Public Sub SetVisible(value As Boolean)
            _istSichtbar = value
            Me.RaisePropertyChanged(NameOf(IsVisibleEntry))
        End Sub
    End Class

End Namespace
