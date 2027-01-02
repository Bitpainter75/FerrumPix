Imports System.Reflection
Imports System.Text.Json

Namespace Services

    ''' <summary>Verzeichnis der Einstellungen fuer die beiden Sammelansichten der
    ''' Einstellungsseite: "Geänderte Einstellungen" und "Nach Aufgaben".
    '''
    ''' <para>KEINE ZWEITE OBERFLAECHE. Jede Einstellung hat genau einen Ort, ihre Zeile in einem
    ''' Abschnitt (Views/Settings). Die Sammelansichten zeigen nur Verweise dorthin: Name der
    ''' Einstellung und ein Sprung zu ihrer Zeile. Ein Bedienelement kann in Avalonia nur einen
    ''' Elternteil haben; eine Aufgabenansicht mit echten Schaltern muesste jede Zeile ein zweites
    ''' Mal bauen und mit dem Ort gleich halten.</para>
    '''
    ''' <para>EIN EINTRAG kennt seinen Abschnitt (Name des Rahmens in SettingsView.axaml), die
    ''' Bezeichnung seiner Zeile im deutschen Wortlaut der Oberflaeche (sie wird ueber T()
    ''' uebersetzt und in der gebauten Seite gesucht) und die Felder von <see cref="AppSettings"/>,
    ''' die er einstellt. Ohne Felder taucht er nur in den Aufgaben auf. Kommt eine Bezeichnung in
    ''' einem Abschnitt mehrfach vor, sagt <see cref="Entry.Occurrence"/>, die wievielte gemeint ist.</para>
    '''
    ''' <para>"GEÄNDERT" heisst: das Feld weicht vom Wert einer frischen <see cref="AppSettings"/>
    ''' ab, verglichen wird mit dem Stand, der gerade gilt (<see cref="AppSettingsService.Load"/>).
    ''' Die Seite schreibt jede Aenderung sofort dorthin, der Vergleich sieht also auch, was noch
    ''' nicht mit Speichern bestaetigt ist. Eine Ausnahme ist der Zugang: ein neues Kennwort gilt
    ''' erst nach Speichern.</para>
    '''
    ''' <para>Die Bezeichnungen stehen hier ein zweites Mal, als Verweis auf die Zeile. Wer eine
    ''' Bezeichnung in den Abschnitten aendert, muss sie hier nachziehen; findet der Sprung sie
    ''' nicht, landet er am Anfang des Abschnitts und der Eintrag fehlt in den Listen.</para></summary>
    Public NotInheritable Class SettingsCatalog

        Private Sub New()
        End Sub

        ''' <summary>Eine Einstellung mit ihrem festen Ort.</summary>
        Public NotInheritable Class Entry
            Public ReadOnly Property Id As String
            ''' <summary>Name des Rahmens in SettingsView.axaml.</summary>
            Public ReadOnly Property Section As String
            ''' <summary>Bezeichnung der Zeile, schon uebersetzt.</summary>
            Public ReadOnly Property Label As String
            ''' <summary>Felder von AppSettings; ein Stern am Ende steht fuer alle mit diesem Anfang.</summary>
            Public ReadOnly Property Keys As String()
            ''' <summary>Die wievielte Zeile dieser Bezeichnung im Abschnitt, ab 0.</summary>
            Public ReadOnly Property Occurrence As Integer
            ''' <summary>Weitere Werte, die als Vorgabe gelten (alte Schreibweisen, gerechnete
            ''' Vorgaben).</summary>
            Public ReadOnly Property ExtraDefaults As Object()
            ''' <summary>Gilt nur, wenn FerrumPix im Browser laeuft (BrowserBridge.IsActive); am
            ''' Rechner fehlt der Eintrag in den Listen.</summary>
            Public ReadOnly Property BrowserOnly As Boolean

            Public Sub New(id As String, section As String, label As String, keys As String(),
                           Optional occurrence As Integer = 0, Optional extraDefaults As Object() = Nothing,
                           Optional browserOnly As Boolean = False)
                Me.Id = id
                Me.BrowserOnly = browserOnly
                Me.Section = section
                Me.Label = label
                Me.Keys = If(keys, Array.Empty(Of String)())
                Me.Occurrence = occurrence
                Me.ExtraDefaults = If(extraDefaults, Array.Empty(Of Object)())
            End Sub
        End Class

        ''' <summary>Eine Aufgabe: Titel, ein Satz dazu und die Einstellungen, die dazu gehoeren,
        ''' in der Reihenfolge, in der man sie braucht.</summary>
        Public NotInheritable Class TaskView
            Public ReadOnly Property Title As String
            Public ReadOnly Property Description As String
            Public ReadOnly Property EntryIds As String()

            Public Sub New(title As String, description As String, ParamArray entryIds As String())
                Me.Title = title
                Me.Description = description
                Me.EntryIds = entryIds
            End Sub
        End Class

        Private Shared Function E(id As String, section As String, label As String, ParamArray keys As String()) As Entry
            Return New Entry(id, section, label, keys)
        End Function

        ''' <summary>Alle Eintraege in der Reihenfolge der Seite, mit Bezeichnungen in der Sprache
        ''' von jetzt. Bei jedem Aufbau der Sammelansichten neu, damit ein Sprachwechsel greift.</summary>
        Public Shared Function Entries() As List(Of Entry)
            ' Die Bezeichnung traegt typografische Anfuehrungszeichen; das schliessende ist in VB
            ' zugleich ein Anfuehrungszeichen und steht deshalb als Zeichen da.
            Dim saveAsOpens = "Nach „Speichern unter" & ChrW(&H201C) & " die neue Datei öffnen"
            ' Die beiden Zeilen der fremden Programme tragen deren Namen in der Bezeichnung. Im
            ' Quelltext stehen keine fremden Namen; ihr Verweis (catalog.foreign) zeigt deshalb auf
            ' die Ueberschrift ihrer Unterkategorie, direkt darueber.
            Return New List(Of Entry) From {
                E("startup.image", "GeneralSection", LocalizationService.T("Start mit Bilddatei"), "StartupImageMode"),
                E("startup.noimage", "GeneralSection", LocalizationService.T("Start ohne Bilddatei"), "StartupNoImageMode"),
                E("startup.folder", "GeneralSection", LocalizationService.T("Startordner der Galerie"), "GalleryStartupFolderMode", "GalleryStartupCustomFolder"),
                E("language", "GeneralSection", LocalizationService.T("Sprache"), "LanguageMode"),
                E("dateformat", "GeneralSection", LocalizationService.T("Datumsformat"), "DateFormatMode"),
                E("timezone", "GeneralSection", LocalizationService.T("Aufnahmezeit in meiner Zeitzone anzeigen"), "ShowCaptureTimeInLocalZone"),
                E("delete.trash", "GeneralSection", LocalizationService.T("Papierkorb überspringen"), "DeleteSkipTrash"),
                E("delete.confirm", "GeneralSection", LocalizationService.T("Sicherheitsabfrage beim Löschen überspringen"), "DeleteSkipConfirmation"),
                E("files.links", "GeneralSection", LocalizationService.T("Verweisen aus dem persönlichen Ordner folgen"), "FollowLinkedFolders"),
                E("files.outside", "GeneralSection", LocalizationService.T("Dateioperationen außerhalb des persönlichen Ordners erlauben"), "AllowFileOperationsOutsideHome"),
                E("access.password", "UsersSection", LocalizationService.T("Mit Kennwort schützen"), "AppLockPasswordHash"),
                New Entry("access.browserpassword", "UsersSection", LocalizationService.T("Zugang"), {"BrowserOwnerPasswordHash"}, browserOnly:=True),
                E("access.lock", "UsersSection", LocalizationService.T("Sperren nach Inaktivität"), "AppLockIdleMinutes"),
                E("access.address", "UsersSection", LocalizationService.T("Adresse von FerrumPix im Browser"), "BrowserPublicAddress"),
                E("access.users", "UsersSection", LocalizationService.T("Benutzer")),
                E("access.mail", "UsersSection", LocalizationService.T("E-Mail für vergessene Kennwörter"), "MailSmtp*", "MailSenderAddress"),
                E("theme", "AppearanceSection", LocalizationService.T("Design und Farben"), "ThemeMode"),
                E("window.buttons", "AppearanceSection", LocalizationService.T("Fensterknöpfe"), "WindowButtonsSide"),
                E("accent", "AppearanceSection", LocalizationService.T("Akzentfarbe"), "AccentColor"),
                E("accent.strength", "AppearanceSection", LocalizationService.T("Farbstärke"), "AccentStrength"),
                E("transparency", "AppearanceSection", LocalizationService.T("Transparenz-Hintergrund"), "TransparencyBackgroundMode", "TransparencyBackgroundColor"),
                E("font.size", "AppearanceSection", LocalizationService.T("Schriftgröße"), "FontSizeOffset"),
                E("scale", "AppearanceSection", LocalizationService.T("Anwendungsskalierung je Bildschirm"), "ApplicationScaleFactors"),
                E("input.tablet", "InputSection", LocalizationService.T("Zeichentablett"), "TabletMode"),
                E("input.pen", "InputSection", LocalizationService.T("Stiftdruck steuert die Pinselgröße"), "PenPressureSize"),
                E("input.trackpad", "InputSection", LocalizationService.T("Trackpad-Modus"), "TrackpadMode"),
                E("editor.home", "EditorSection", LocalizationService.T("Haus-Knopf im Editor"), "EditorHomeTarget"),
                New Entry("editor.fit", "EditorSection", LocalizationService.T("Einpassen-Verhalten"), {"EditorFitBehavior"}, extraDefaults:={"Always"}),
                E("editor.fitmargin", "EditorSection", LocalizationService.T("Rand beim Einpassen"), "EditorFitMargin"),
                E("editor.rulers", "EditorSection", LocalizationService.T("Lineale im Editor anzeigen"), "EditorShowRulers"),
                E("editor.grid", "EditorSection", LocalizationService.T("Raster im Editor anzeigen"), "EditorShowGrid"),
                E("editor.gridsize", "EditorSection", LocalizationService.T("Rastergröße"), "EditorGridSize"),
                E("editor.snap", "EditorSection", LocalizationService.T("Einrast-Abstand zum Bildrand"), "EditorSnapMarginPercent"),
                E("editor.starttool", "EditorSection", LocalizationService.T("Werkzeug beim Öffnen"), "EditorStartupTool"),
                E("editor.toolorder", "EditorSection", LocalizationService.T("Reihenfolge der Werkzeuggruppen"), "EditorToolGroupOrder"),
                E("editor.toolswitcher", "EditorSection", LocalizationService.T("Werkzeugwechsel im Anpassungspanel"), "EditorToolSwitcher"),
                E("editor.coloredsliders", "EditorSection", LocalizationService.T("Farbige Regler"), "ColoredSliders"),
                E("editor.picker", "EditorSection", LocalizationService.T("Farbwert an der Pipette"), "PickerReadout"),
                E("editor.toolbar", "EditorSection", LocalizationService.T("Werkzeugleiste"), "EditorToolSelectorAuto"),
                E("editor.toolbarside", "EditorSection", LocalizationService.T("Seite der Werkzeugleiste"), "EditorToolSelectorSide"),
                E("editor.panelside", "EditorSection", LocalizationService.T("Seite des Anpassungspanels"), "EditorAdjustmentsPanelOnLeft"),
                E("editor.scrollbar", "EditorSection", LocalizationService.T("Bildlaufleiste des Anpassungspanels"), "EditorAdjustmentsScrollBarAlwaysVisible"),
                E("editor.groups", "EditorSection", LocalizationService.T("Sichtbare Anpassungsgruppen"), "HiddenAdjustmentGroups"),
                New Entry("editor.compact", "EditorSection", LocalizationService.T("Kompakter Anpassungsmodus"), {"EditorCompactAdjustments"}, occurrence:=1),
                E("editor.autocollapse", "EditorSection", LocalizationService.T("Andere Gruppen automatisch zuklappen"), "EditorCompactAutoCollapse"),
                New Entry("editor.compactorder", "EditorSection", LocalizationService.T("Reihenfolge im kompakten Anpassungsmodus"), {"EditorCompactGroupOrder"},
                          extraDefaults:={AppSettingsService.NormalizeEditorCompactGroupOrder("")}),
                E("editor.footer", "EditorSection", LocalizationService.T("Fußzeile im Editor"), "EditorShowFooter"),
                E("editor.layers", "EditorSection", LocalizationService.T("Ebenen-Seitenleiste im Editor anzeigen"), "EditorLayersPanelExpanded"),
                E("editor.layerthumbs", "EditorSection", LocalizationService.T("Miniaturen im Ebenen-Panel"), "EditorLayerThumbnails"),
                E("filmstrip.viewer", "FilmstripSection", LocalizationService.T("Filmstreifen im Viewer anzeigen"), "ViewerShowFilmstrip"),
                E("filmstrip.viewerposition", "FilmstripSection", LocalizationService.T("Position des Filmstreifens"), "ViewerFilmstripPosition"),
                E("filmstrip.fullscreenposition", "FilmstripSection", LocalizationService.T("Position des Filmstreifens im Vollbild"), "FullscreenFilmstripPosition"),
                E("filmstrip.fullscreen", "FilmstripSection", LocalizationService.T("Filmstreifen im Vollbild"), "FullscreenFilmstripPinned"),
                E("filmstrip.markers", "FilmstripSection", LocalizationService.T("Markierungen im Filmstreifen anzeigen"), "FilmstripItemBadgesVisible"),
                E("filmstrip.pick", "FilmstripSection", LocalizationService.T("Behalten und Verworfen im Filmstreifen kennzeichnen"), "FilmstripPickBadge"),
                E("filmstrip.edited", "FilmstripSection", LocalizationService.T("Bearbeitete Bilder im Filmstreifen kennzeichnen"), "FilmstripEditedBadgeVisible"),
                E("filmstrip.centered", "FilmstripSection", LocalizationService.T("Aktuelles Bild im Filmstreifen mittig halten"), "FilmstripKeepSelectionCentered"),
                E("filmstrip.frame", "FilmstripSection", LocalizationService.T("Runde Ecken und Rahmen im Filmstreifen"), "FilmstripTileFrame"),
                E("filmstrip.aspect", "FilmstripSection", LocalizationService.T("Kacheln im Filmstreifen im Seitenverhältnis des Bildes"), "FilmstripTilesKeepAspect"),
                E("filmstrip.gap", "FilmstripSection", LocalizationService.T("Abstand zwischen den Kacheln im Filmstreifen"), "FilmstripTileGap"),
                E("filmstrip.editor", "FilmstripSection", LocalizationService.T("Filmstreifen im Editor anzeigen"), "EditorShowFilmstrip"),
                New Entry("filmstrip.editorposition", "FilmstripSection", LocalizationService.T("Position des Filmstreifens"), {"EditorFilmstripPosition"}, occurrence:=1),
                E("titlebar.facts", "TitleBarSection", LocalizationService.T("Aufnahmedaten in der Titelleiste"), "WindowTitleShow*"),
                E("info.gallery", "InfoPanelSection", LocalizationService.T("Info-Leiste in der Galerie"), "GalleryInfoSidebarExpanded"),
                E("info.viewer", "InfoPanelSection", LocalizationService.T("Info-Leiste im Viewer"), "ViewerInfoSidebarExpanded"),
                E("info.fullscreen", "InfoPanelSection", LocalizationService.T("Info-Leiste im Vollbild"), "FullscreenInfoSidebarExpanded"),
                E("info.editor", "InfoPanelSection", LocalizationService.T("Info-Leiste im Editor"), "EditorInfoSidebarExpanded"),
                E("info.histogram", "InfoPanelSection", LocalizationService.T("Histogramm in der Info-Leiste"), "ScopeInInfoSidebar"),
                E("info.histogramsliders", "InfoPanelSection", LocalizationService.T("Histogramm bei den Reglern im Editor"), "ScopeInAdjustmentPanels"),
                E("info.entries", "InfoPanelSection", LocalizationService.T("Angaben im Reiter Allgemein"),
                  "InfoPanelShowFolderPath", "InfoPanelShowDateTaken", "InfoPanelShowCamera", "InfoPanelShowLens",
                  "InfoPanelShowAperture", "InfoPanelShowShutterSpeed", "InfoPanelShowIso", "InfoPanelShowExposureCompensation",
                  "InfoPanelShowFocalLength", "InfoPanelShowDimensions", "InfoPanelShowMegapixels", "InfoPanelShowAspectRatio",
                  "InfoPanelShowColorSpace", "InfoPanelShowFileSize", "InfoPanelShowFileCreated", "InfoPanelShowFileModified",
                  "InfoPanelShowTitle", "InfoPanelShowHeadline", "InfoPanelShowDescription", "InfoPanelShowCreator",
                  "InfoPanelShowCredit", "InfoPanelShowPlace", "InfoPanelShowCopyright"),
                E("info.sections", "InfoPanelSection", LocalizationService.T("Bereiche der Leiste"),
                  "InfoPanelShowRating", "InfoPanelShowColorLabel", "InfoPanelShowTags", "InfoPanelShowAiTags"),
                E("gallery.hidden", "GallerySection", LocalizationService.T("Versteckte Ordner anzeigen"), "ShowHiddenFolders"),
                E("gallery.unreachable", "GallerySection", LocalizationService.T("Ordner auf nicht erreichbaren Laufwerken aus dem Katalog anzeigen"), "GalleryShowCatalogOnlyFolders"),
                E("gallery.folders", "GallerySection", LocalizationService.T("Ordner in der Galerie anzeigen"), "GalleryShowFolders"),
                E("gallery.folder_thumbnails", "GallerySection", LocalizationService.T("Vorschaubilder auf Ordnern anzeigen"), "GalleryShowFolderThumbnails"),
                E("gallery.parent", "GallerySection", LocalizationService.T("Übergeordnete Ordner anzeigen"), "GalleryShowParentFolder"),
                E("gallery.subfolders", "GallerySection", LocalizationService.T("Bilder aus Unterordnern zeigen"), "GalleryIncludeSubfolders"),
                E("gallery.footer", "GallerySection", LocalizationService.T("Fußzeile in der Galerie"), "GalleryShowFooter"),
                E("gallery.view", "GallerySection", LocalizationService.T("Ansicht"), "GalleryViewMode"),
                E("gallery.gap", "GallerySection", LocalizationService.T("Abstand zwischen den Kacheln"), "GalleryTileGap"),
                E("gallery.frame", "GallerySection", LocalizationService.T("Runde Ecken und Rahmen an den Kacheln"), "GalleryTileFrame"),
                E("gallery.aspect", "GallerySection", LocalizationService.T("Ganzes Bild in der Rasteransicht"), "GalleryTilesKeepAspect"),
                E("gallery.captions", "GallerySection", LocalizationService.T("Angaben unter den Kacheln"), "GalleryTileCaptionLeft", "GalleryTileCaptionRight"),
                E("gallery.timeline", "GallerySection", LocalizationService.T("Zeitleiste am rechten Rand"), "GalleryTimelineMode"),
                E("gallery.stars", "GallerySection", LocalizationService.T("Bewertungssterne auf der Kachel"), "GalleryRatingBadgesAlwaysVisible", "GalleryShowRatingStars"),
                E("gallery.heart", "GallerySection", LocalizationService.T("Favoriten-Herz auf der Kachel"), "GalleryFavoriteBadgeAlwaysVisible", "GalleryShowFavoriteButton"),
                E("gallery.quickactions", "GallerySection", LocalizationService.T("Schnellaktionen auf der Kachel"), "GalleryQuickActionsAlwaysVisible", "GalleryShowQuickActions"),
                E("gallery.deletebutton", "GallerySection", LocalizationService.T("Löschen-Knopf auf der Kachel"), "GalleryDeleteButtonAlwaysVisible", "GalleryShowDeleteButton"),
                E("gallery.metadata", "GallerySection", LocalizationService.T("Metadaten-Symbole auf der Kachel"), "GalleryMetadataBadgesAlwaysVisible", "GalleryShowMetadataBadges"),
                E("gallery.edited", "GallerySection", LocalizationService.T("Bearbeitete Bilder kennzeichnen"), "GalleryEditedBadge", "GalleryEditedBadgeAlwaysVisible"),
                E("gallery.pick", "GallerySection", LocalizationService.T("Behalten und Verworfen kennzeichnen"), "GalleryPickBadge", "GalleryPickBadgeAlwaysVisible"),
                E("gallery.wallhover", "GallerySection", LocalizationService.T("Symbole der Fotowand nur beim Überfahren"), "GalleryWallBadgesOnHover"),
                E("viewer.opengallery", "ViewerSection", LocalizationService.T("Bild aus der Galerie öffnen mit"), "GalleryOpenTarget"),
                E("viewer.fitwindow", "ViewerSection", LocalizationService.T("Bilder an Fenstergröße anpassen"), "ViewerOpenFitToWindow"),
                E("viewer.keepzoom", "ViewerSection", LocalizationService.T("Zoom beim Blättern behalten"), "ViewerKeepZoom"),
                E("viewer.doubleclick", "ViewerSection", LocalizationService.T("Beim Doppelklick auf das Bild"), "ViewerDoubleClickTarget"),
                E("viewer.cropdrag", "ViewerSection", LocalizationService.T("Zuschneiden durch Ziehen"), "ViewerCropDrag"),
                E("viewer.fit", "ViewerSection", LocalizationService.T("Einpassen-Verhalten"), "ViewerFitBehavior"),
                E("viewer.footer", "ViewerSection", LocalizationService.T("Fußzeile im Viewer"), "ViewerShowFooter"),
                E("viewer.wheel", "ViewerSection", LocalizationService.T("Mausrad im Viewer"), "ViewerWheelAction"),
                E("viewer.wheelfullscreen", "ViewerSection", LocalizationService.T("Mausrad im Vollbild und in der Diashow"), "FullscreenWheelAction"),
                E("viewer.stacks", "ViewerSection", LocalizationService.T("Serien und RAW+JPEG stapeln"), "GalleryStacks"),
                E("viewer.advance", "ViewerSection", LocalizationService.T("Nach dem Bewerten zum nächsten Bild"), "ViewerAdvanceAfterRating"),
                E("viewer.ratingbar", "ViewerSection", LocalizationService.T("Bewertungsleiste im Vollbild und in der Diashow"), "FullscreenRatingBarVisible"),
                E("slideshow.duration", "ViewerSection", LocalizationService.T("Diashow-Dauer"), "ViewerSlideshowIntervalSeconds"),
                E("slideshow.shuffle", "ViewerSection", LocalizationService.T("Diashow in zufälliger Reihenfolge"), "ViewerSlideshowShuffle"),
                E("raw.thumbnails", "RawSection", LocalizationService.T("Bearbeitete RAWs als Thumbnail entwickeln"), "DevelopRawThumbnails"),
                E("raw.viewer", "RawSection", LocalizationService.T("Bearbeitete RAWs im Viewer entwickeln"), "DevelopRawInViewer"),
                E("raw.viewerunedited", "RawSection", LocalizationService.T("Auch unbearbeitete RAWs im Viewer entwickeln"), "DevelopRawInViewerWithoutRecipe"),
                E("raw.transitiontile", "RawSection", LocalizationService.T("Galerie-Kachel zeigen, solange im Viewer entwickelt wird"), "ViewerTransitionTile"),
                E("raw.comparefull", "RawSection", LocalizationService.T("RAWs im Vergleich in voller Auflösung entwickeln"), "CompareRawFullResolution"),
                E("raw.viewerfull", "RawSection", LocalizationService.T("RAWs im Viewer in voller Auflösung entwickeln"), "ViewerRawFullResolution"),
                E("raw.prefetch", "RawSection", LocalizationService.T("Nachbarbilder im Viewer vorentwickeln"), "PrefetchNeighborsInViewer"),
                E("raw.warmeditor", "RawSection", LocalizationService.T("RAWs in der Galerie für den Editor vorentwickeln"), "WarmEditorFromGallery"),
                E("raw.baseline", "RawSection", LocalizationService.T("Grundhelligkeit an das Kameramodell anpassen"), "UseCameraBaselineTable"),
                E("raw.colortable", "RawSection", LocalizationService.T("Farben an das Kameramodell anpassen"), "UseCameraColorTable"),
                E("raw.profiles", "RawSection", LocalizationService.T("Kameraprofile"), "CameraProfileFolder"),
                E("raw.lens", "RawSection", LocalizationService.T("Objektivfehler korrigieren"), "LensCorrectionEnabled"),
                E("raw.chromatic", "RawSection", LocalizationService.T("Farbsäume beim Öffnen automatisch korrigieren"), "AutoChromaticAberrationOnOpen"),
                E("raw.sharpness", "RawSection", LocalizationService.T("Schärfen bei unbearbeiteten RAWs"), "UneditedRawSharpness"),
                E("raw.noise", "RawSection", LocalizationService.T("Luminanz-Rauschreduzierung bei unbearbeiteten RAWs"), "UneditedRawNoiseReduction"),
                E("raw.colornoise", "RawSection", LocalizationService.T("Farb-Rauschreduzierung bei unbearbeiteten RAWs"), "UneditedRawColorNoise"),
                E("raw.denoise", "RawSection", LocalizationService.T("RAW-Dateien mit Modell entrauschen"), "PreferredRawDenoise"),
                E("raw.keepdenoised", "RawSection", LocalizationService.T("Entrauschte RAW-Dateien behalten"), "KeepModelDenoiseFiles"),
                E("raw.demosaic", "RawSection", LocalizationService.T("Verfahren zum Entwickeln der Sensordaten"), "RawDemosaicAlgorithm"),
                E("raw.xtrans", "RawSection", LocalizationService.T("Durchgänge für X-Trans-Sensoren"), "RawXTransPasses"),
                E("display.adapt", "DisplayColorSection", LocalizationService.T("Farben an den Bildschirm anpassen"), "MacWindowColorSpaceMethod"),
                E("display.renderer", "DisplayColorSection", LocalizationService.T("Zeichenweg (Versuch)"), "MacRenderingMode"),
                E("display.profiles", "DisplayColorSection", LocalizationService.T("Bildschirmprofile"), "DisplayProfiles"),
                E("import.targets", "OutputSection", LocalizationService.T("Zielordner für den Import"), "ImportTargets"),
                E("import.names", "OutputSection", LocalizationService.T("Dateinamen für den Import"), "ImportNameTemplates"),
                E("output.format", "OutputSection", LocalizationService.T("Standardformat"), "DefaultSaveFormat"),
                E("output.jpgquality", "OutputSection", LocalizationService.T("JPG-Qualität"), "JpgSaveQuality"),
                E("output.metadata", "OutputSection", LocalizationService.T("Metadaten beim Speichern übernehmen"), "PreserveMetadataOnSave"),
                E("output.batchraw", "OutputSection", LocalizationService.T("RAWs ohne Bearbeitung im Stapel entwickeln"), "DevelopRawInBatch"),
                E("output.beside", "OutputSection", LocalizationService.T("Bei JPEG, PNG und WebP neben dem Bild speichern"), "SaveEditsBesideOriginal"),
                E("output.autosave", "OutputSection", LocalizationService.T("Beim Verlassen automatisch speichern"), "EditorAutoSaveOnLeave"),
                E("output.openafter", "OutputSection", LocalizationService.T(saveAsOpens), "EditorSaveAsOpensTarget"),
                E("output.folders", "OutputSection", LocalizationService.T("Zielordner für Speichern unter und Exportieren"), "SaveAsFolderTemplates"),
                E("output.nametemplate", "OutputSection", LocalizationService.T("Namensvorlage für Speichern unter"), "EditorSaveAsNamePattern"),
                E("output.names", "OutputSection", LocalizationService.T("Dateinamen für Speichern unter und Exportieren"), "SaveAsNameTemplates"),
                E("output.psdtext", "OutputSection", LocalizationService.T("Textebenen aus Photoshop-Dateien"), "PsdTextImport"),
                E("catalog.watch", "CatalogSection", LocalizationService.T("Ordner überwachen"), "CatalogWatchFolders"),
                E("catalog.startup", "CatalogSection", LocalizationService.T("Kurz nach dem Start indizieren"), "CatalogIndexOnStartup"),
                E("catalog.interval", "CatalogSection", LocalizationService.T("Regelmäßig indizieren"), "CatalogIndexIntervalMinutes"),
                E("catalog.indexnow", "CatalogSection", LocalizationService.T("Jetzt indizieren")),
                E("catalog.xmpsync", "CatalogSection", LocalizationService.T("XMP-Katalogdaten synchronisieren"), "SyncCatalogToXmp"),
                E("catalog.sidecars", "CatalogSection", LocalizationService.T("Fehlende XMP-Sidecars anlegen"), "CreateXmpSidecarIfMissing"),
                E("catalog.keywordsxmp", "CatalogSection", LocalizationService.T("Stichwörter als XMP in die Bilddatei schreiben"), "WriteKeywordsToFileXmp"),
                E("catalog.keywordsiptc", "CatalogSection", LocalizationService.T("Stichwörter als IPTC in die Bilddatei schreiben"), "WriteKeywordsToFileIptc"),
                E("catalog.marks", "CatalogSection", LocalizationService.T("Bewertung, Farbetikett und Markierung in die Bilddatei schreiben"), "WriteMarksToFile"),
                E("catalog.foreign", "CatalogSection", LocalizationService.T("Andere Fotoprogramme"), "ReadPp3Sidecars", "ForeignCatalogPath"),
                E("catalog.cleanup", "CatalogSection", LocalizationService.T("Datenbank bereinigen")),
                E("catalog.backup", "CatalogSection", LocalizationService.T("Sicherung")),
                E("models", "ModelsSection", LocalizationService.T("Modelle")),
                E("extensions", "ExtensionsSection", LocalizationService.T("Erweiterungen")),
                E("extensions.order", "ExtensionsSection", LocalizationService.T("Reihenfolge im Werkzeug Erweiterungen"), "ExtensionOrder", "HiddenExtensions", "ShownExtensions"),
                E("map.places", "MapSection", LocalizationService.T("Aufnahmeorte benennen"), "PhotoMapEnabled"),
                E("map.view", "MapSection", LocalizationService.T("Kartenansicht"), "MapViewEnabled"),
                E("map.tiles", "MapSection", LocalizationService.T("Kachelserver"), "MapTileUrl"),
                E("map.cache", "MapSection", LocalizationService.T("Kartenspeicher")),
                E("people.recognize", "PeopleSection", LocalizationService.T("Personen erkennen"), "FaceRecognitionEnabled"),
                E("people.minsize", "PeopleSection", LocalizationService.T("Kleinste erkannte Person"), "FaceMinimumSizePercent"),
                E("people.manage", "PeopleSection", LocalizationService.T("Personen verwalten")),
                E("ai.enabled", "AutoKeywordsSection", LocalizationService.T("Bildinhalte beim Indizieren erkennen"), "AiTaggingEnabled"),
                E("ai.maximum", "AutoKeywordsSection", LocalizationService.T("Maximale KI-Stichwörter je Bild"), "AiTaggingMaximumTags"),
                E("ai.confidence", "AutoKeywordsSection", LocalizationService.T("Mindestwahrscheinlichkeit"), "AiTaggingMinimumConfidence"),
                E("ai.translate", "AutoKeywordsSection", LocalizationService.T("KI-Stichwörter in der Sprache der Oberfläche anzeigen"), "TranslateAiTags"),
                E("ai.xmp", "AutoKeywordsSection", LocalizationService.T("KI-Stichwörter in XMP schreiben"), "WriteAiTagsToXmp"),
                E("ai.filexmp", "AutoKeywordsSection", LocalizationService.T("KI-Stichwörter als XMP in die Bilddatei schreiben"), "WriteAiTagsToFileXmp"),
                E("ai.fileiptc", "AutoKeywordsSection", LocalizationService.T("KI-Stichwörter als IPTC in die Bilddatei schreiben"), "WriteAiTagsToFileIptc"),
                E("ai.xmplanguage", "AutoKeywordsSection", LocalizationService.T("Sprache der KI-Stichwörter in Dateien"), "AiTagsXmpLanguage"),
                E("resources.fonts", "ResourcesSection", LocalizationService.T("Eigene Schriften")),
                E("resources.presets", "ResourcesSection", LocalizationService.T("Ordner für Anpassungen")),
                E("external.openwith", "ExternalProgramsSection", LocalizationService.T("Öffnen mit"), "OpenWithPrograms"),
                E("external.gmic", "ExternalProgramsSection", LocalizationService.T("G'MIC"), "GmicQtPath"),
                E("immich.enabled", "ImmichSection", LocalizationService.T("Immich aktivieren"), "ImmichEnabled"),
                E("immich.url", "ImmichSection", LocalizationService.T("Server-URL"), "ImmichServerUrl"),
                E("immich.key", "ImmichSection", LocalizationService.T("API-Key"), "ImmichApiKey"),
                E("immich.stars", "ImmichSection", LocalizationService.T("Sterne in Beschreibung speichern"), "ImmichStoreRatingInDescription"),
                E("immich.keywords", "ImmichSection", LocalizationService.T("Stichwörter in Beschreibung speichern"), "ImmichStoreTagsInDescription"),
                E("immich.people", "ImmichSection", LocalizationService.T("Erkannte Personen nach Immich schreiben"), "ImmichWritePeopleTags"),
                E("immich.update", "ImmichSection", LocalizationService.T("Vorhandene Assets aktualisieren"), "ImmichUpdateExistingAssets"),
                E("immich.delete", "ImmichSection", LocalizationService.T("Löschen in Immich erlauben"), "ImmichAllowDelete"),
                E("immich.deletepermanently", "ImmichSection", LocalizationService.T("Endgültig löschen"), "ImmichDeletePermanently"),
                E("immich.cache", "ImmichSection", LocalizationService.T("Immich-Cache leeren")),
                E("immich.shotdata", "ImmichSection", LocalizationService.T("Aufnahmedaten vollständig laden")),
                E("immich.aikeywords", "ImmichSection", LocalizationService.T("KI-Stichwörter indizieren")),
                E("nextcloud.enabled", "NextcloudSection", LocalizationService.T("Nextcloud aktivieren"), "NextcloudEnabled"),
                E("nextcloud.url", "NextcloudSection", LocalizationService.T("Server-URL"), "NextcloudServerUrl"),
                E("nextcloud.user", "NextcloudSection", LocalizationService.T("Benutzername"), "NextcloudUserName"),
                E("nextcloud.password", "NextcloudSection", LocalizationService.T("App-Passwort"), "NextcloudAppPassword"),
                E("nextcloud.delete", "NextcloudSection", LocalizationService.T("Löschen in Nextcloud erlauben"), "NextcloudAllowDelete"),
                E("nextcloud.deletepermanently", "NextcloudSection", LocalizationService.T("Endgültig löschen"), "NextcloudDeletePermanently"),
                E("nextcloud.replace", "NextcloudSection", LocalizationService.T("Originale auf dem Server ersetzen"), "NextcloudReplaceOriginal"),
                E("nextcloud.upload", "NextcloudSection", LocalizationService.T("Zielordner für Uploads"), "NextcloudUploadFolder"),
                E("nextcloud.cache", "NextcloudSection", LocalizationService.T("Nextcloud-Cache leeren")),
                E("nextcloud.shotdata", "NextcloudSection", LocalizationService.T("Aufnahmedaten vollständig laden")),
                E("nextcloud.aikeywords", "NextcloudSection", LocalizationService.T("KI-Stichwörter indizieren")),
                E("nextcloud.sidecars", "NextcloudSection", LocalizationService.T("Katalogdaten als XMP-Sidecars ablegen")),
                E("cache.enabled", "PerformanceSection", LocalizationService.T("Vorschaubilder zwischenspeichern"), "ThumbnailCacheEnabled"),
                E("cache.limit", "PerformanceSection", LocalizationService.T("Höchstgröße der Vorschaubilder"), "ThumbnailCacheLimitGigabytes"),
                E("cache.quality", "PerformanceSection", LocalizationService.T("Vorschaubild-Qualität"), "ThumbnailQuality"),
                E("cache.highres", "PerformanceSection", LocalizationService.T("Vorschaubilder in hoher Auflösung"), "ThumbnailHighResolution"),
                E("cache.memory", "PerformanceSection", LocalizationService.T("Vorschaubild-Speichercache"), "GalleryThumbnailMemoryCacheCapacity"),
                E("gpu.device", "PerformanceSection", LocalizationService.T("Verwendete Grafikkarte"), "GpuAccelerationDevice"),
                E("gpu.imaging", "PerformanceSection", LocalizationService.T("Grafikkarte für die Bildbearbeitung nutzen"), "GpuImageProcessing"),
                E("gpu.drag", "PerformanceSection", LocalizationService.T("Reglerzug direkt auf der Grafikkarte zeigen"), "GpuDragDisplay"),
                E("gpu.models", "PerformanceSection", LocalizationService.T("Grafikkarte für gelernte Modelle nutzen"), "GpuAccelerationEnabled"),
                E("gpu.blocked", "PerformanceSection", LocalizationService.T("Auf der Grafikkarte gesperrte Modelle")),
                E("video.hardware", "PerformanceSection", LocalizationService.T("Hardwarebeschleunigung für Videowiedergabe"), "VideoHardwareAcceleration"),
                New Entry("cpu.threads", "PerformanceSection", LocalizationService.T("Prozessorkerne für Modelle"), {"ModelThreadCount"},
                          extraDefaults:={AppSettingsService.DefaultModelThreadCount()}),
                E("data.folder", "PerformanceSection", LocalizationService.T("Datenordner")),
                E("diagnostics.log", "PerformanceSection", LocalizationService.T("Fehlerdiagnose-Protokoll"), "EnableDiagnosticLogging")
            }
        End Function

        ''' <summary>Die Aufgaben. Jede nennt nur Einstellungen, die an ihrem Ort bleiben; ein
        ''' Klick fuehrt dorthin.</summary>
        Public Shared Function Tasks() As List(Of TaskView)
            Return New List(Of TaskView) From {
                New TaskView(LocalizationService.T("Schnell aussortieren"),
                             LocalizationService.T("Eine große Aufnahmeserie durchsehen: blättern, bewerten, stapeln, Vorschauen."),
                             "viewer.advance", "viewer.ratingbar", "viewer.stacks", "gallery.pick", "filmstrip.pick", "filmstrip.centered",
                             "raw.viewer", "raw.viewerunedited", "raw.transitiontile", "raw.prefetch", "cache.enabled", "viewer.wheel", "viewer.wheelfullscreen"),
                New TaskView(LocalizationService.T("Genaue Vorschau"),
                             LocalizationService.T("RAW-Entwicklung, Schärfe, zwischengespeicherte Vorschaubilder und Bildschirmfarben."),
                             "raw.thumbnails", "raw.viewer", "raw.viewerunedited", "raw.comparefull", "raw.viewerfull",
                             "display.adapt", "display.profiles", "cache.quality", "cache.highres"),
                New TaskView(LocalizationService.T("Den Editor einrichten"),
                             LocalizationService.T("Arbeitsfläche, Werkzeuge, Panels, Ebenen und der Filmstreifen im Editor."),
                             "editor.home", "editor.fit", "editor.rulers", "editor.grid", "editor.starttool", "editor.toolorder",
                             "editor.toolbar", "editor.panelside", "editor.groups", "editor.compact", "editor.layers",
                             "filmstrip.editor", "filmstrip.editorposition", "info.editor", "info.histogramsliders"),
                New TaskView(LocalizationService.T("Durchsehen anpassen"),
                             LocalizationService.T("Kacheln, Angaben, Info-Leiste und Filmstreifen der Galerie und des Viewers."),
                             "gallery.view", "gallery.gap", "gallery.frame", "gallery.aspect", "gallery.captions", "gallery.stars",
                             "gallery.edited", "gallery.timeline", "gallery.footer", "info.gallery", "info.viewer", "filmstrip.viewer", "filmstrip.viewerposition"),
                New TaskView(LocalizationService.T("Import und Ausgabe"),
                             LocalizationService.T("Namen beim Import, Ziele beim Speichern und Exportieren, Qualität und Metadaten."),
                             "import.targets", "import.names", "output.format", "output.jpgquality", "output.metadata",
                             "output.folders", "output.nametemplate", "output.names", "output.beside", "output.autosave", "output.openafter", "output.psdtext"),
                New TaskView(LocalizationService.T("Ausgangspunkt für RAWs"),
                             LocalizationService.T("Vorgaben je Kamera, Objektivkorrektur, Schärfe und Rauschen, Decoder und entrauschte Dateien."),
                             "raw.baseline", "raw.colortable", "raw.profiles", "raw.lens", "raw.chromatic", "raw.sharpness",
                             "raw.noise", "raw.colornoise", "raw.denoise", "raw.keepdenoised", "raw.demosaic", "output.batchraw", "models"),
                New TaskView(LocalizationService.T("Mit anderen Programmen arbeiten"),
                             LocalizationService.T("Bewertungen, Stichwörter, Beistelldateien und Daten aus anderen Fotoprogrammen."),
                             "catalog.xmpsync", "catalog.sidecars", "catalog.keywordsxmp", "catalog.keywordsiptc", "catalog.marks",
                             "catalog.foreign", "ai.xmp", "ai.filexmp", "ai.fileiptc", "output.metadata", "nextcloud.sidecars", "external.openwith", "external.gmic"),
                New TaskView(LocalizationService.T("Originale und Daten schützen"),
                             LocalizationService.T("Löschen hier und auf Servern, Speichern, Zugang und Sicherung."),
                             "delete.trash", "delete.confirm", "files.links", "files.outside", "output.beside",
                             "access.password", "access.lock", "immich.delete", "immich.deletepermanently",
                             "nextcloud.delete", "nextcloud.deletepermanently", "nextcloud.replace", "catalog.backup"),
                New TaskView(LocalizationService.T("Personen und KI-Stichwörter"),
                             LocalizationService.T("Erkennung auf diesem Gerät, Modelle, Indizierung und was davon in Dateien geht."),
                             "people.recognize", "people.minsize", "people.manage", "ai.enabled", "ai.maximum", "ai.confidence",
                             "ai.xmp", "ai.filexmp", "ai.fileiptc", "models", "catalog.startup", "catalog.indexnow", "immich.people"),
                New TaskView(LocalizationService.T("Tempo und Speicherplatz"),
                             LocalizationService.T("Vorschaubilder, Grafikkarte, Prozessor, Datenordner und Indizierung im Hintergrund."),
                             "data.folder", "cache.enabled", "cache.limit", "cache.quality", "cache.highres", "cache.memory",
                             "gpu.device", "gpu.imaging", "gpu.models", "video.hardware", "cpu.threads", "catalog.startup", "catalog.interval"),
                New TaskView(LocalizationService.T("Eigener Fotoserver"),
                             LocalizationService.T("Immich oder Nextcloud verbinden, abgleichen, hochladen und pflegen."),
                             "immich.enabled", "immich.url", "immich.key", "immich.stars", "immich.keywords", "immich.update",
                             "immich.cache", "immich.shotdata", "nextcloud.enabled", "nextcloud.url", "nextcloud.user",
                             "nextcloud.password", "nextcloud.upload", "nextcloud.cache", "nextcloud.shotdata", "startup.folder"),
                New TaskView(LocalizationService.T("Karten und Aufnahmeorte"),
                             LocalizationService.T("Kartenkacheln aus dem Netz, Ortsnamen auf diesem Gerät und was in Dateien geht."),
                             "map.view", "map.tiles", "map.cache", "map.places", "output.metadata")
            }
        End Function

        ''' <summary>Weicht eine der Einstellungen dieses Eintrags vom Werkswert ab?</summary>
        Public Shared Function IsChanged(entry As Entry, current As AppSettings, defaults As AppSettings) As Boolean
            If entry Is Nothing OrElse current Is Nothing OrElse defaults Is Nothing Then Return False
            For Each key In entry.Keys
                For Each prop In PropertiesFor(key)
                    Dim value = prop.GetValue(current)
                    If SameValue(value, prop.GetValue(defaults), prop.PropertyType) Then Continue For
                    If entry.ExtraDefaults.Any(Function(d) SameValue(value, d, prop.PropertyType)) Then Continue For
                    Return True
                Next
            Next
            Return False
        End Function

        Private Shared ReadOnly PropertyCache As New Dictionary(Of String, PropertyInfo())(StringComparer.Ordinal)

        ''' <summary>Die Felder zu einem Schluessel; ein Stern am Ende steht fuer alle mit diesem
        ''' Anfang. Ein unbekannter Name ergibt nichts, statt zu werfen: das Verzeichnis soll eine
        ''' umbenannte Einstellung nicht zum Absturz der Seite machen.</summary>
        Private Shared Function PropertiesFor(key As String) As PropertyInfo()
            SyncLock PropertyCache
                Dim found As PropertyInfo() = Nothing
                If PropertyCache.TryGetValue(key, found) Then Return found
                Dim all = GetType(AppSettings).GetProperties(BindingFlags.Public Or BindingFlags.Instance).
                    Where(Function(p) p.CanRead AndAlso p.GetIndexParameters().Length = 0)
                If key.EndsWith("*", StringComparison.Ordinal) Then
                    Dim prefix = key.Substring(0, key.Length - 1)
                    found = all.Where(Function(p) p.Name.StartsWith(prefix, StringComparison.Ordinal)).ToArray()
                Else
                    found = all.Where(Function(p) String.Equals(p.Name, key, StringComparison.Ordinal)).ToArray()
                End If
                If found.Length = 0 Then DiagnosticLogService.LogAlways("Settings.Catalog", $"Unbekannte Einstellung: {key}")
                PropertyCache(key) = found
                Return found
            End SyncLock
        End Function

        ''' <summary>Gleich im Sinn der Einstellungen: leer und Nothing sind dasselbe, Listen und
        ''' Woerterbuecher werden ueber ihre JSON-Form verglichen, ohne das, was keine Einstellung
        ''' ist (<see cref="ComparableForm"/>).</summary>
        Private Shared Function SameValue(a As Object, b As Object, type As Type) As Boolean
            a = ComparableForm(a)
            b = ComparableForm(b)
            If IsEmpty(a) AndAlso IsEmpty(b) Then Return True
            If a Is Nothing OrElse b Is Nothing Then Return False
            If type.IsPrimitive OrElse type Is GetType(String) OrElse type Is GetType(Decimal) Then
                Return a.Equals(Convert.ChangeType(b, type, Globalization.CultureInfo.InvariantCulture))
            End If
            Try
                Return String.Equals(JsonSerializer.Serialize(a, a.GetType()), JsonSerializer.Serialize(b, b.GetType()), StringComparison.Ordinal)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Der Wert ohne das, was beim Vergleich keine Abweichung ist: die Kennung der Ziele
        ''' und Namensmuster wird bei jedem neuen Objekt gewuerfelt, auch bei den Vorgaben; und ein
        ''' Bildschirm auf 100 Prozent ist dasselbe wie ein Bildschirm ohne Eintrag.</summary>
        Private Shared Function ComparableForm(value As Object) As Object
            Dim targets = TryCast(value, IEnumerable(Of ImportTargetSettings))
            If targets IsNot Nothing Then
                Return targets.Select(Function(t) New String() {If(t?.Name, ""), If(t?.Template, "")}).ToList()
            End If
            Dim scales = TryCast(value, IEnumerable(Of ScreenScaleSetting))
            If scales IsNot Nothing Then Return AppSettingsService.BuildScreenScaleFactors(scales)
            Return value
        End Function

        Private Shared Function IsEmpty(value As Object) As Boolean
            If value Is Nothing Then Return True
            Dim text = TryCast(value, String)
            If text IsNot Nothing Then Return text.Length = 0
            Dim collection = TryCast(value, ICollection)
            Return collection IsNot Nothing AndAlso collection.Count = 0
        End Function

    End Class

End Namespace
