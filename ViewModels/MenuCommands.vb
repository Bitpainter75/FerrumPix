Imports System
Imports System.Collections.Generic
Imports System.Windows.Input

Namespace ViewModels

    ''' <summary>
    ''' Die Kommandos, die ein Bereich fuer sein Kontextmenue anbietet. Nicht gesetzte bleiben
    ''' Nothing - der Bauplan laesst den zugehoerigen Eintrag dann weg.
    '''
    ''' Warum ein Buendel und keine Schnittstelle je ViewModel: Galerie, Betrachter und Editor
    ''' benennen dieselbe Sache verschieden (ResizeSelectedCommand gegen ResizeCurrentCommand), und
    ''' nicht jeder kann alles. Ein Buendel macht diese Zuordnung an EINER Stelle sichtbar, statt
    ''' sie ueber drei ViewModels zu verteilen.
    ''' </summary>
    Public NotInheritable Class MenuCommands

        ' Immer da, unabhaengig vom Bild
        Public Property NewImage As ICommand
        Public Property Fullscreen As ICommand

        ' Oeffnen und Vergleichen
        Public Property ShowImage As ICommand
        Public Property Adjust As ICommand
        Public Property Compare As ICommand
        Public Property PinImage As ICommand

        ''' <summary>Nur im Filmstreifen des Editors, auf einer Kachel, die nicht geoeffnet ist
        ''' (MenuSite.EditorFilmstripOther): diese Kachel oeffnen bzw. als Ebene einsetzen.</summary>
        Public Property OpenInEditor As ICommand
        Public Property InsertAsLayer As ICommand

        ' Speichern (nur Editor)
        Public Property Save As ICommand
        Public Property SaveAs As ICommand

        ' Dateiarbeit
        Public Property NewFolder As ICommand
        Public Property Rename As ICommand
        Public Property Copy As ICommand
        Public Property Cut As ICommand
        Public Property Paste As ICommand
        Public Property Duplicate As ICommand
        Public Property Delete As ICommand

        ''' <summary>Einen Ordner, den es nicht mehr gibt, aus dem Katalog nehmen. Nur die Galerie
        ''' bietet es an, an der Kachel eines solchen Ordners.</summary>
        Public Property RemoveFolderFromCatalog As ICommand

        ''' <summary>Zurueck aus dem Papierkorb einer Serverquelle. Nur die Galerie bietet es an, und
        ''' auch dort nur in der Papierkorbansicht.</summary>
        Public Property RestoreFromTrash As ICommand

        ''' <summary>Aussortieren: in einer Serie den Rest verwerfen, einen Stapel auf- oder
        ''' zuklappen. Nur die Galerie bietet sie an - Serien und Stapel gibt es nur dort. Behalten
        ''' und Verwerfen selbst sind keine Eintraege mehr, sondern Knoepfe neben dem Herz
        ''' (<see cref="PickState"/>).</summary>
        Public Property RejectRestOfStack As ICommand
        ''' <summary>Nimmt die letzte Markierung der Galerie zurueck; nur gesetzt, wenn es eine gibt.</summary>
        Public Property UndoMarks As ICommand
        Public Property ToggleStack As ICommand

        ' Stapelarbeit am Bild
        Public Property ResizeImage As ICommand
        Public Property ApplyWatermark As ICommand
        ''' <summary>Die Vorlagen anlegen und pflegen. Arbeitet an keinem Bild.</summary>
        Public Property ManageWatermarks As ICommand
        Public Property ApplyFilter As ICommand
        ''' <summary>Bildanpassungen EINES Bildes in die gemeinsame Ablage, die Ablage auf die
        ''' Auswahl. Galerie, Betrachter und Editor bieten beide an, über dieselbe Ablage.</summary>
        Public Property CopyAdjustments As ICommand
        Public Property PasteAdjustments As ICommand
        ''' <summary>Die Ablage einfuegen, vorher waehlen, welche Regler. Steht neben
        ''' <see cref="PasteAdjustments"/>, das unveraendert alles einfuegt.</summary>
        Public Property PasteAdjustmentsWithChoice As ICommand
        ''' <summary>Der Editor kopiert aus dem GEÖFFNETEN Stand und fügt in ihn ein, nicht aus und
        ''' in die Datei: Kopieren gibt es dort auch ohne gespeichertes Rezept, Einfügen in jedes
        ''' geöffnete Bild und ohne Rückfrage, weil es sich zurücknehmen lässt.</summary>
        Public Property AdjustmentsFromOpenDocument As Boolean
        ''' <summary>Die Varianten EINER Aufnahme (RAW oder PSD), alle in ihrer Begleitdatei:
        ''' daneben eine anlegen (aus dem Stand des Bildes oder ohne Anpassungen), die Variante des
        ''' Bildes umbenennen oder löschen. Galerie, Betrachter und Editor bieten sie an.
        ''' SwitchVariant nur Betrachter und Editor: dort ist ein Bild zu sehen, und das Menü
        ''' wechselt, welche Variante davon (Parameter: ihre Kennung, leer für die Standardvariante).
        ''' In der Galerie ist jede Variante eine eigene Kachel.</summary>
        Public Property SwitchVariant As ICommand
        Public Property NewVariant As ICommand
        Public Property NewVariantFromStartValues As ICommand
        Public Property RenameVariant As ICommand
        Public Property DeleteVariant As ICommand
        Public Property ConvertTo As ICommand
        Public Property ExportTo As ICommand
        Public Property RemoveMetadata As ICommand
        Public Property CreateCollage As ICommand
        ''' <summary>Zu HDR zusammenfuegen (HdrMergeService); nur die Galerie setzt es.</summary>
        Public Property MergeToHdr As ICommand
        ''' <summary>Zu Fokusstapel zusammenfuegen (FocusStackService); nur die Galerie setzt es.</summary>
        Public Property MergeToFocusStack As ICommand
        ''' <summary>Zu Panorama zusammenfuegen (PanoramaService); nur die Galerie setzt es.</summary>
        Public Property MergeToPanorama As ICommand
        ''' <summary>Ein gespeichertes Ergebnis wieder in der Arbeitsflaeche oeffnen (MergeSessionFile); nur die Galerie setzt es.</summary>
        Public Property OpenInMerge As ICommand
        ''' <summary>Mehrere Reihen zusammenfuegen (MergeSeriesSplitter); nur die Galerie setzt es.</summary>
        Public Property MergeSeries As ICommand
        Public Property Print As ICommand

        ''' <summary>Ersetzt die automatisch ermittelten Stichwörter der betroffenen lokalen
        ''' Bilder durch einen neuen Lauf des installierten KI-Modells.</summary>
        Public Property ReanalyzeAiTags As ICommand
        ''' <summary>Entfernt die KI-Stichwoerter der lokalen Bilder aus dem Katalog.</summary>
        Public Property RemoveAiTags As ICommand
        ''' <summary>Sucht Gesichter auf den betroffenen lokalen Bildern.</summary>
        Public Property ScanFaces As ICommand
        ''' <summary>Entfernt Gesichter und Personen der lokalen Bilder aus dem Katalog.</summary>
        Public Property RemoveFaces As ICommand

        ' Bild drehen (Betrachter und Editor)
        Public Property RotateLeft As ICommand
        Public Property RotateRight As ICommand

        ' Bewertung, Favorit, Etikett
        Public Property Favorite As ICommand
        Public Property Rating As ICommand
        Public Property ColorLabel As ICommand

        ''' <summary>Behalten oder Verwerfen setzen: der Parameter ist der ZIELwert (1 behalten,
        ''' -1 verworfen, 0 keiner). Das Umschalten, derselbe Knopf noch einmal nimmt es zurueck,
        ''' rechnet die Menuezeile aus, die den gemeinsamen Stand kennt.</summary>
        Public Property PickState As ICommand
        ''' <summary>Die Markierung des Bildes, das <see cref="PickState"/> als Naechstes trifft, falls
        ''' die Ansicht bei offenem Menue weitergeblaettert ist; sonst Nothing, und die Menuezeile zaehlt
        ''' selbst. Nur der Betrachter setzt das.</summary>
        Public Property ShownPickState As Func(Of Integer?)

        ''' <summary>Der Zielwert aus dem Parameter von <see cref="PickState"/>.</summary>
        Public Shared Function PickStateFrom(parameter As Object) As Integer
            Dim value As Integer
            If parameter Is Nothing OrElse Not Integer.TryParse(Convert.ToString(parameter, Globalization.CultureInfo.InvariantCulture),
                                                              Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture, value) Then Return 0
            Return Services.LibraryService.NormalizePickState(value)
        End Function

        ''' <summary><see cref="WritePickState"/> fuer den Editor, hinter Angaben, die noch
        ''' warten (<see cref="CatalogInputQueue"/>).</summary>
        Friend Shared Sub ApplyPickState(items As IEnumerable(Of Models.ImageItem), parameter As Object, refresh As Action(Of List(Of String)))
            Dim meant = If(items, Enumerable.Empty(Of Models.ImageItem)()).ToList()
            Dim state = PickStateFrom(parameter)
            CatalogInputQueue.RunBehind(Sub() refresh(WritePickState(meant, state)))
        End Sub

        ''' <summary>Behalten oder Verwerfen fuer die gemeinten Bilder schreiben, fuer den
        ''' Editor. Nur LOKALE Bilder: die Markierung lebt im lokalen Katalog. Gibt die Pfade zurueck,
        ''' damit der Aufrufer sein offenes Bild nachziehen kann.</summary>
        Public Shared Function WritePickState(items As IEnumerable(Of Models.ImageItem), state As Integer) As List(Of String)
            Dim locals = If(items, Enumerable.Empty(Of Models.ImageItem)()).
                Where(Function(i) i IsNot Nothing AndAlso i.IsImage AndAlso Not i.IsRemoteAsset AndAlso
                                  Not String.IsNullOrEmpty(i.FilePath)).ToList()
            For Each item In locals
                item.PickState = state
            Next
            Dim paths = locals.Select(Function(i) i.ItemPath).ToList()
            Using Services.CatalogFileBatch.Collect()
                If paths.Count > 0 Then Services.LibraryService.Instance.SetPickStateForMany(paths, state, syncToXmp:=True)
            End Using
            Return paths
        End Function

        ''' <summary>Aufnahmeort: den eines Bildes merken, den gemerkten auf eine Auswahl anwenden,
        ''' oder einen im Dialog bestimmen. Kopieren gilt fuer EIN Bild, Einfuegen und Setzen fuer
        ''' die ganze Auswahl - der Regelfall ist eine Reihe Aufnahmen vom selben Ort.</summary>
        Public Property CopyPlace As ICommand
        Public Property PastePlace As ICommand
        Public Property SetPlace As ICommand
        ''' <summary>Den Ort aus einer GPS-Aufzeichnung holen, ueber die Aufnahmezeit. Steht neben
        ''' "Setzen", weil es dieselbe Frage beantwortet - nur fuer eine ganze Reihe Bilder auf
        ''' einmal und mit je eigener Koordinate.</summary>
        Public Property SetPlaceFromTrack As ICommand
        Public Property RemovePlace As ICommand
        Public Property SetCopyright As ICommand
        Public Property SetCaptureDate As ICommand
        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe.</summary>
        Public Property SetDescription As ICommand
        ''' <summary>Bewertung, Etikett, Markierung und Stichwoerter aus Datei und Beistelldatei in
        ''' den Katalog.</summary>
        Public Property ImportMetadataToCatalog As ICommand
        ''' <summary>Dieselben Angaben aus dem Katalog in Datei bzw. Beistelldatei.</summary>
        Public Property WriteCatalogToFiles As ICommand
        ''' <summary>Die eigenen Stichwoerter in die Bilddatei, unabhaengig von den Schaltern.</summary>
        Public Property WriteKeywordsToFiles As ICommand
        ''' <summary>Dasselbe fuer die KI-Stichwoerter; Vorhandenes in der Datei bleibt.</summary>
        Public Property WriteAiTagsToFiles As ICommand
        ''' <summary>Datei und Katalog fuer EIN Bild nebeneinander.</summary>
        Public Property CompareMetadata As ICommand
        Public Property OpenPlaceInOsm As ICommand

        ' Wege nach draussen
        Public Property CopyPath As ICommand
        Public Property ShowInFileManager As ICommand

        ''' <summary>Die Dateien auf den Rechner des Browsers holen. Nur gesetzt, wenn die Anwendung im
        ''' Browser laeuft (<see cref="BrowserDownload"/>); auf dem Desktop gibt es nichts
        ''' herunterzuladen, und der Eintrag faellt weg.</summary>
        Public Property Download As ICommand

        ''' <summary>Das Kommando fuer "Herunterladen", oder Nothing ausserhalb des Browsers. Die
        ''' Pfade werden erst beim Klick gelesen, damit sie die Auswahl dieses Menues meinen.
        ''' <paramref name="folder"/> (nur die Galerie) kommt vorher dran und liefert True, wenn das
        ''' Menue an einer Ordnerkachel stand und der Ordner als ZIP geht.</summary>
        Public Shared Function BrowserDownload(paths As Func(Of IEnumerable(Of String)),
                                               Optional folder As Func(Of Boolean) = Nothing) As ICommand
            If Not Services.BrowserBridge.IsActive OrElse paths Is Nothing Then Return Nothing
            Return New DelegateCommand(Sub()
                                           If folder IsNot Nothing AndAlso folder() Then Return
                                           Services.BrowserBridge.OfferDownload(paths(), startNow:=True)
                                       End Sub)
        End Function

        ''' <summary>Einen Link zum Teilen erstellen (Freigabe per Link, BrowserBridgeShares.vb). Nur
        ''' die Galerie setzt es, und nur im Browser: ein Link nuetzt nur, wenn die Seite erreichbar
        ''' ist.</summary>
        Public Property ShareLink As ICommand

        ''' <summary>"Öffnen mit": das Kommando bekommt die Kennung des Programms als Parameter.
        ''' Die Programme stehen daneben, damit der Bauplan ohne Blick in die Einstellungen
        ''' auskommt. Keine Programme heisst: das Untermenue faellt weg.</summary>
        Public Property OpenWith As ICommand
        Public Property OpenWithPrograms As IReadOnlyList(Of Services.OpenWithProgramSettings)

        ''' <summary>Das gerenderte Bild an G'MIC geben und das Ergebnis als Ebene zurueckholen.
        ''' Nur der Editor setzt es, und nur, wenn G'MIC gefunden wurde.</summary>
        Public Property EditWithGmic As ICommand

        ''' <summary>Den einfarbigen Hintergrund des Fotos entfernen, das Ergebnis als Ebene darueber.
        ''' Nur der Editor setzt es.</summary>
        Public Property RemovePhotoBackground As ICommand

    End Class

End Namespace
