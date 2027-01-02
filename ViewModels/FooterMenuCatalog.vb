Imports System
Imports System.Collections.Generic
Imports System.Windows.Input
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports Avalonia.Controls

Namespace ViewModels

    ''' <summary>
    ''' Beschriftung und Symbol jeder Fussmenue-Aktion, an EINER Stelle.
    '''
    ''' Der Bereich stellt seine Liste selbst zusammen und uebergibt nur die Kommandos - was er
    ''' nicht aufnimmt, gibt es dort nicht. So steht der Text einmal, das Symbol einmal, und die
    ''' Uebersetzung geht durch einen einzigen Aufruf.
    '''
    ''' Hier steht nur, WIE ein Eintrag heisst und aussieht. WANN er erscheint, entscheidet
    ''' <see cref="ContextMenuBuilder"/> aus Aufrufort und Auswahl - die Regeln dazu stehen in
    ''' KONTEXTMENUE.md.
    ''' </summary>
    Public NotInheritable Class FooterMenuCatalog

        Private Sub New()
        End Sub

        ''' <summary>Ein Trenner. Avalonia nimmt ein Separator-Objekt aus der Liste direkt als
        ''' Behaelter, es braucht also keine Sondermarke im Modell. Jeder Aufruf liefert ein
        ''' EIGENES - ein Steuerelement kann nur an genau einer Stelle im Baum haengen.</summary>
        Public Shared Function Divider() As Object
            Return New Separator()
        End Function

        Private Shared Function Build(text As String, iconName As String, command As ICommand) As AppAction
            Return New AppAction(LocalizationService.T(text), iconName, command)
        End Function

        Public Shared Function NewImage(c As ICommand) As AppAction
            Return Build("Neues Bild", "image", c)
        End Function

        Public Shared Function Fullscreen(c As ICommand) As AppAction
            Return Build("Vollbild", "arrows-out", c)
        End Function

        Public Shared Function Adjust(c As ICommand) As AppAction
            Return Build("Anpassen", "plus-minus", c)
        End Function

        Public Shared Function Save(c As ICommand) As AppAction
            Return Build("Speichern", "floppy-disk", c)
        End Function

        Public Shared Function SaveAs(c As ICommand) As AppAction
            Return Build("Speichern unter", "export", c)
        End Function

        Public Shared Function PinImage(c As ICommand) As AppAction
            Return Build("Bild anheften", "push-pin", c)
        End Function

        ' Bewertung, Favorit und Etikett stehen NICHT hier: sie sind keine Beschriftungen mit
        ' Symbol, sondern eigene Zeilen aus Sternen, Herz und Farbkreisen. Siehe MenuWidgets.

        Public Shared Function OpenInEditor(c As ICommand) As AppAction
            Return Build("Im Editor öffnen", "image-square", c)
        End Function

        Public Shared Function InsertAsLayer(c As ICommand) As AppAction
            Return Build("Als Ebene einfügen", "image", c)
        End Function

        Public Shared Function ShowImage(c As ICommand) As AppAction
            Return Build("Anzeigen", "eye", c)
        End Function

        Public Shared Function Compare(c As ICommand) As AppAction
            Return Build("Vergleichen", "columns", c)
        End Function

        Public Shared Function NewFolder(c As ICommand) As AppAction
            Return Build("Neuer Ordner", "folder-plus", c)
        End Function

        Public Shared Function Copy(c As ICommand) As AppAction
            Return Build("Kopieren", "copy", c)
        End Function

        Public Shared Function Cut(c As ICommand) As AppAction
            Return Build("Ausschneiden", "scissors", c)
        End Function

        Public Shared Function Paste(c As ICommand) As AppAction
            Return Build("Einfügen", "clipboard", c)
        End Function

        Public Shared Function Duplicate(c As ICommand) As AppAction
            Return Build("Duplizieren", "copy", c)
        End Function

        Public Shared Function RemoveMetadata(c As ICommand) As AppAction
            Return Build("Metadaten entfernen", "eraser", c)
        End Function

        Public Shared Function CreateCollage(c As ICommand) As AppAction
            Return Build("Collage erstellen", "grid-four", c)
        End Function

        ''' Das Untermenue: HDR, Fokusstapel, Panorama, mehrere Reihen, Ergebnis wieder oeffnen.
        Public Shared Function Merging(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Zusammenfügen"), "stack", Nothing, Nothing, children)
        End Function

        Public Shared Function MergeToHdr(c As ICommand) As AppAction
            Return Build("Zu HDR zusammenfügen", "circle-half", c)
        End Function

        Public Shared Function MergeToFocusStack(c As ICommand) As AppAction
            Return Build("Zu Fokusstapel zusammenfügen", "stack", c)
        End Function

        Public Shared Function MergeToPanorama(c As ICommand) As AppAction
            Return Build("Zu Panorama zusammenfügen", "panorama", c)
        End Function

        Public Shared Function OpenInMerge(c As ICommand) As AppAction
            Return Build("Im Zusammenfügen öffnen", "stack", c)
        End Function

        Public Shared Function MergeSeries(c As ICommand) As AppAction
            Return Build("Mehrere Reihen zusammenfügen", "files", c)
        End Function

        Public Shared Function Rename(c As ICommand) As AppAction
            Return Build("Umbenennen", "cursor-text", c)
        End Function

        Public Shared Function ResizeImage(c As ICommand) As AppAction
            Return Build("Bildgröße ändern", "resize", c)
        End Function

        Public Shared Function ApplyWatermark(c As ICommand) As AppAction
            Return Build("Wasserzeichen anwenden", "drop", c)
        End Function

        ''' <summary>Die Wasserzeichen-Vorlagen pflegen, mit dem Symbol des Werkzeugs im Editor.</summary>
        Public Shared Function ManageWatermarks(c As ICommand) As AppAction
            Return Build("Wasserzeichen verwalten", "copyright", c)
        End Function

        Public Shared Function ApplyFilter(c As ICommand) As AppAction
            Return Build("Anpassungen anwenden", "palette", c)
        End Function

        ''' <summary>Das Untermenue "Anpassungen": was eine Bearbeitung auf die Bilder legt, also
        ''' Anwenden, Kopieren, Einfügen und das Wasserzeichen samt seinen Vorlagen.</summary>
        Public Shared Function Adjustments(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Anpassungen"), "sliders-horizontal", Nothing, Nothing, children)
        End Function

        Public Shared Function CopyAdjustments(c As ICommand) As AppAction
            Return Build("Anpassungen kopieren", "files", c)
        End Function

        Public Shared Function PasteAdjustments(c As ICommand) As AppAction
            Return Build("Anpassungen einfügen", "clipboard-text", c)
        End Function

        Public Shared Function PasteAdjustmentsWithChoice(c As ICommand) As AppAction
            Return Build("Einfügen mit Auswahl", "list-checks", c)
        End Function

        ''' <summary>Das Untermenue "Varianten": die Varianten der Aufnahme, darunter Anlegen,
        ''' Umbenennen und Loeschen.</summary>
        Public Shared Function Variants(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Varianten"), "stack", Nothing, Nothing, children)
        End Function

        ''' <summary>Eine Variante der Aufnahme im Menue von Betrachter und Editor. Der Name stammt
        ''' vom Nutzer und wird nicht uebersetzt; die gezeigte traegt den Haken, die anderen kein
        ''' Symbol. Der Parameter ist die Kennung der Variante, leer fuer die Standardvariante.</summary>
        Public Shared Function VariantEntry(name As String, isShown As Boolean, c As ICommand, variantId As String) As AppAction
            Return New AppAction(name, If(isShown, "check", ""), c, If(variantId, ""))
        End Function

        Public Shared Function NewVariant(c As ICommand) As AppAction
            Return Build("Neue Variante", "plus", c)
        End Function

        Public Shared Function NewVariantFromStartValues(c As ICommand) As AppAction
            Return Build("Neue Variante ohne Anpassungen", "image", c)
        End Function

        Public Shared Function RenameVariant(c As ICommand) As AppAction
            Return Build("Variante umbenennen", "pencil-simple", c)
        End Function

        Public Shared Function DeleteVariant(c As ICommand) As AppAction
            Return Build("Variante löschen", "trash", c)
        End Function

        Public Shared Function ConvertTo(c As ICommand) As AppAction
            Return Build("Konvertieren nach", "swap", c)
        End Function

        Public Shared Function ExportTo(c As ICommand) As AppAction
            Return Build("Exportieren nach", "upload", c)
        End Function

        Public Shared Function Print(c As ICommand) As AppAction
            Return Build("Drucken", "printer", c)
        End Function

        Public Shared Function ReanalyzeAiTags(c As ICommand) As AppAction
            Return Build("KI-Stichwörter neu analysieren", "scan", c)
        End Function

        Public Shared Function RemoveAiTags(c As ICommand) As AppAction
            Return Build("KI-Stichwörter entfernen", "eraser", c)
        End Function

        Public Shared Function ScanFaces(c As ICommand) As AppAction
            Return Build("Gesichter suchen", "user-focus", c)
        End Function

        Public Shared Function RemoveFaces(c As ICommand) As AppAction
            Return Build("Personen entfernen", "user-minus", c)
        End Function

        Public Shared Function RotateLeft(c As ICommand) As AppAction
            Return Build("Nach links drehen", "arrow-counter-clockwise", c)
        End Function

        Public Shared Function RotateRight(c As ICommand) As AppAction
            Return Build("Nach rechts drehen", "arrow-clockwise", c)
        End Function

        ''' <summary>Das Untermenue "Metadaten" mit allem, was an den Angaben ZUR Aufnahme arbeitet:
        ''' Aufnahmeort setzen und Metadaten entfernen. Sie gehoeren zusammen und waeren einzeln im
        ''' Hauptmenue vier weitere Zeilen in einer Liste, die schon lang ist.</summary>
        Public Shared Function Metadata(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Metadaten"), "info", Nothing, Nothing, children)
        End Function

        Public Shared Function CopyPlace(c As ICommand) As AppAction
            Return Build("Aufnahmeort kopieren", "copy-simple", c)
        End Function

        ''' <summary>Der gemerkte Ort steht MIT im Text ("Aufnahmeort einfügen: München"). Ohne ihn
        ''' muesste man sich merken, was man vor drei Klicks kopiert hat.</summary>
        Public Shared Function PastePlace(c As ICommand, label As String) As AppAction
            Dim text = LocalizationService.T("Aufnahmeort einfügen")
            If Not String.IsNullOrWhiteSpace(label) Then text &= ": " & label.Trim()
            Return New AppAction(text, "map-pin-plus", c)
        End Function

        ''' <summary>Der Urheberrechtshinweis. Steht im Metadaten-Untermenue neben dem Aufnahmeort,
        ''' weil beide dasselbe tun: eine Angabe ZUR Aufnahme an die Datei schreiben.</summary>
        Public Shared Function SetCopyright(c As ICommand) As AppAction
            Return Build("Copyright setzen", "copyright", c)
        End Function

        Public Shared Function SetCaptureDate(c As ICommand) As AppAction
            Return Build("Aufnahmedatum setzen", "calendar", c)
        End Function

        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe in einem Dialog.
        ''' Steht beim Urheberrechtshinweis: beide beschreiben das Bild, nicht die Aufnahme.</summary>
        Public Shared Function SetDescription(c As ICommand) As AppAction
            Return Build("Titel und Beschreibung", "article", c)
        End Function

        ''' <summary>Datei und Katalog fuer EIN Bild nebeneinander, mit Kopieren und Loeschen je
        ''' Angabe.</summary>
        Public Shared Function CompareMetadata(c As ICommand) As AppAction
            Return Build("Metadaten vergleichen", "arrows-left-right", c)
        End Function

        Public Shared Function ImportMetadataToCatalog(c As ICommand) As AppAction
            Return Build("Metadaten in den Katalog übernehmen", "tray-arrow-down", c)
        End Function

        Public Shared Function WriteCatalogToFiles(c As ICommand) As AppAction
            Return Build("Katalogdaten in die Dateien schreiben", "tray-arrow-up", c)
        End Function

        Public Shared Function WriteKeywordsToFiles(c As ICommand) As AppAction
            Return Build("Stichwörter in die Bilddatei schreiben", "tray-arrow-up", c)
        End Function

        Public Shared Function WriteAiTagsToFiles(c As ICommand) As AppAction
            Return Build("KI-Stichwörter in die Bilddatei schreiben", "tray-arrow-up", c)
        End Function

        Public Shared Function SetPlace(c As ICommand) As AppAction
            ' Ohne Auslassungspunkte, wie die uebrigen Eintraege, die einen Dialog oeffnen
            ' ("Größe ändern", "Exportieren nach").
            Return Build("Aufnahmeort setzen", "map-pin-area", c)
        End Function

        ''' <summary>Der Weg ueber die Aufnahmezeit. Die Beschriftung nennt die Aufzeichnung und
        ''' nicht das Dateiformat: wer einen Weg mitgeschnitten hat, weiss, dass das eine GPX-Datei
        ''' ist - wer nicht, dem sagt das Kuerzel ohnehin nichts.</summary>
        Public Shared Function SetPlaceFromTrack(c As ICommand) As AppAction
            Return Build("Aufnahmeort aus Aufzeichnung", "path", c)
        End Function

        Public Shared Function RemovePlace(c As ICommand) As AppAction
            Return Build("Aufnahmeort löschen", "eraser", c)
        End Function

        Public Shared Function OpenPlaceInOsm(c As ICommand) As AppAction
            Return Build("Aufnahmeort in OpenStreetMap öffnen", "map-trifold", c)
        End Function

        Public Shared Function CopyPath(c As ICommand) As AppAction
            Return Build("Pfad kopieren", "copy", c)
        End Function

        Public Shared Function ShowInFileManager(c As ICommand) As AppAction
            Return Build("Im Dateimanager zeigen", "folder-open", c)
        End Function

        ''' <summary>Nur im Browser: die Dateien auf den Rechner des Browsers.</summary>
        Public Shared Function Download(c As ICommand) As AppAction
            Return Build("Herunterladen", "download-simple", c)
        End Function

        ''' <summary>Nur im Browser: eine Freigabe per Link fuer Auswahl oder Ordner.</summary>
        Public Shared Function ShareLink(c As ICommand) As AppAction
            Return Build("Link zum Teilen erstellen", "link", c)
        End Function

        ''' <summary>Das Untermenue "Öffnen mit", je eingetragenem Programm ein Eintrag.</summary>
        Public Shared Function OpenWith(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Öffnen mit"), "arrow-square-out", Nothing, Nothing, children)
        End Function

        ''' <summary>Ein Programm im Untermenue. Der Name stammt vom Nutzer und bleibt, wie er ist;
        ''' der Parameter ist die Kennung des Eintrags.</summary>
        Public Shared Function OpenWithProgram(c As ICommand, program As OpenWithProgramSettings) As AppAction
            Return New AppAction(OpenWithService.DisplayName(program), "app-window", c, program?.Id)
        End Function

        Public Shared Function EditWithGmic(c As ICommand) As AppAction
            Return Build("In G'MIC bearbeiten", "paw-print", c)
        End Function

        Public Shared Function RemovePhotoBackground(c As ICommand) As AppAction
            Return Build("Hintergrund des Fotos nach Randfarbe entfernen", "drop-slash", c)
        End Function

        Public Shared Function Delete(c As ICommand) As AppAction
            Return Build("Löschen", "trash", c)
        End Function

        ''' <summary>Derselbe Befehl wie Löschen, aber in einem Serveralbum: dort nimmt er das Bild nur
        ''' aus dem Album (siehe GalleryViewModel.DeleteSelected). Eigener Name, damit niemand
        ''' „Löschen" liest und das Bild in der Bibliothek für verloren hält.</summary>
        Public Shared Function RemoveFromAlbum(c As ICommand) As AppAction
            Return Build("Aus dem Album nehmen", "image-broken", c)
        End Function

        ''' <summary>An der Kachel eines Ordners, den es nicht mehr gibt: der einzige Eintrag, derselbe
        ''' Weg wie im Ordnerbaum (GalleryViewModel.ConfirmRemoveFolderFromCatalogAsync).</summary>
        Public Shared Function RemoveFolderFromCatalog(c As ICommand) As AppAction
            Return Build("Aus dem Katalog entfernen", "folder-minus", c)
        End Function

        ''' <summary>Die Zeile, die in der Galerie offline sagt, warum nichts geht. Nicht waehlbar:
        ''' ihr Kommando kann nie ausfuehren, die Zeile steht deshalb ausgegraut da.</summary>
        Public Shared Function DriveUnreachable() As AppAction
            Return Build("Laufwerk nicht erreichbar", "plugs", New DelegateCommand(Sub(ignored As Object)
                                                                                   End Sub, Function() False))
        End Function

        ''' <summary>Wie <see cref="DriveUnreachable"/>, wenn der Ordner auf einem erreichbaren
        ''' Laufwerk nicht mehr vorhanden ist und nur noch der Katalog ihn kennt.</summary>
        Public Shared Function FolderMissing() As AppAction
            Return Build("Ordner nicht mehr vorhanden", "folder-dashed", New DelegateCommand(Sub(ignored As Object)
                                                                                         End Sub, Function() False))
        End Function

        ''' <summary>Die einzige Geste im Papierkorb einer Serverquelle. Der Server legt die Datei
        ''' dorthin zurueck, wo sie herkam.</summary>
        Public Shared Function RestoreFromTrash(c As ICommand) As AppAction
            Return Build("Wiederherstellen", "arrow-counter-clockwise", c)
        End Function

        ''' <summary>Das Untermenue "Aussortieren": Verwerfen samt Serie und Stapel.</summary>
        Public Shared Function Culling(children As IReadOnlyList(Of Object)) As AppAction
            Return New AppAction(LocalizationService.T("Aussortieren"), "flag", Nothing, Nothing, children)
        End Function

        Public Shared Function RejectRestOfStack(c As ICommand) As AppAction
            Return Build("Rest der Serie verwerfen", "stack-minus", c)
        End Function

        Public Shared Function UndoMarks(c As ICommand) As AppAction
            Return Build("Letzte Markierung zurücknehmen", "arrow-counter-clockwise", c)
        End Function

        Public Shared Function OpenSeries(c As ICommand) As AppAction
            Return Build("Serie öffnen", "stack", c)
        End Function

        Public Shared Function CloseSeries(c As ICommand) As AppAction
            Return Build("Serie schließen", "arrow-u-up-left", c)
        End Function

        Public Shared Function ExpandStack(c As ICommand) As AppAction
            Return Build("Stapel aufklappen", "stack", c)
        End Function

        Public Shared Function CollapseStack(c As ICommand) As AppAction
            Return Build("Stapel zuklappen", "stack", c)
        End Function

    End Class

End Namespace
